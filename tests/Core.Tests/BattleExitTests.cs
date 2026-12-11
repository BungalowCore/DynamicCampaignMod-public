using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class BattleExitTests
{
    // ((0.26, auto-resolve step 7) Whether a side broke off in the part auto-resolved (withdrew, scattered): the exchange then ends before
    // its bands are done, or fights a parting band or a pursuit (at most MaxPursuitBands) past them, BreakOffBands more at most.)
    private static bool BrokeOff(BattleExit.Result result) =>
        result.Log != null && result.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff || e.Kind == LogEventKind.Scattered);

    private const double BreakOffBands = 1 + WeaponExchange.MaxPursuitBands;

    // ARG Tarawa against the East Sea Fleet flotilla 60 nm off, as a battle plan.
    private static (CampaignSim Sim, BattlePlan Plan) Battle()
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
        Assert.True(plan.Units.Any(u => u.SideId == "blue") && plan.Units.Any(u => u.SideId == "red"), "(both sides in the battle)");
        return (sim, plan);
    }

    // Where every unit is at the exit: ours where they started, the enemy's `enemyNm` east of our first ship.
    private static Dictionary<string, GeoPoint> Alive(BattlePlan plan, double enemyNm, ICollection<string> destroyed = null)
    {
        GeoPoint ours = plan.Units.First(u => u.SideId == "blue").Position;
        return plan.Units.Where(u => destroyed == null || !destroyed.Contains(u.Tag))
            .ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(ours, 90, enemyNm));
    }

    // (0.23) What the battle reads back as it is left (BattleExit.Readback): `hours` in, each unit where `alive` has it, nothing
    // fired, the rest as given.
    private static BattleExit.Readback Read(double hours, Dictionary<string, GeoPoint> alive, ICollection<string> destroyed = null,
                                             List<BattleExit.Airborne> enemyAircraft = null, ICollection<string> outOfBattle = null, ICollection<string> contacts = null) =>
        new BattleExit.Readback { Hours = hours, Alive = alive, Destroyed = destroyed ?? new HashSet<string>(), EnemyAircraft = enemyAircraft,
                                  OutOfBattle = outOfBattle, Contacts = contacts };

    // (0.23, B2b) The enemy's aircraft in flight that aren't campaign units, one at each of `at`: Yak-38s of `carrierTag` (none
    // by default), each carrying `weapons` (two air-to-air missiles by default: against ships they strike nothing).
    private static List<BattleExit.Airborne> Aloft(IEnumerable<GeoPoint> at, Dictionary<string, int> weapons = null, string carrierTag = null) =>
        at.Select(p => new BattleExit.Airborne { Position = p, UnitIni = "sov_yak-38", CarrierTag = carrierTag, Weapons = weapons ?? new Dictionary<string, int> { ["aam"] = 2 } })
            .ToList();

    // The units of the groups that fight on.
    private static HashSet<string> Fighting(IEnumerable<BattleExit.Group> groups) => new HashSet<string>(groups.SelectMany(g => g.Tags));

    // Left in the first half hour with the enemy 30 nm off: the enemy isn't done with us, the units within 40 nm of each other (all
    // here) fight on, and take their time; the report says so (0.23: from where they are). ((1.0.1 package 5, item 18: only
    // what's close fights on) Was 80 nm, within the first half hour's 110: now only what is within 40 nm, or attacking us, fights on;
    // at 80 nm the leave is free.)
    public static void LeavingEarlyAutoResolvesTheRest()
    {
        var (sim, plan) = Battle();
        Assert.True(BattleExit.Verdict(plan, Read(0.2, Alive(plan, 80))).Free, "80 nm off 12 min in: free (item 18)");
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(0.2, Alive(plan, 30)));
        BattleExit.Result result = BattleExit.Settle(plan, Read(0.2, Alive(plan, 30)), sim.Catalog);
        Assert.True(verdict.OursFighting == 3 && result.Settled == "left after 12 min: 3 of ours fought on", $"settled: {result.Settled}");
        Assert.True(result.Hours > 0.2, $"the rest took its time: {result.Hours:0.0} h");
        BattleExit.Result again = BattleExit.Settle(plan, Read(0.2, Alive(plan, 30)), sim.Catalog);
        Assert.True(again.Destroyed.SetEquals(result.Destroyed), "the same every time (seeded)");
        BattleExit.Result atOnce = BattleExit.Settle(plan, Read(0, Alive(plan, 30)), sim.Catalog);
        Assert.True(atOnce.Settled == "left at once: 3 of ours fought on", $"settled: {atOnce.Settled}");
    }

    // Later, an enemy within 40 nm: those in reach fight one round more (0.23: 30 minutes; the report gives the distance only of
    // an enemy we hold a contact on); none in reach: the force leaves, nothing more happens.
    public static void LeavingLaterDependsOnTheEnemysReach()
    {
        var (sim, plan) = Battle();
        var fired = new Dictionary<string, Dictionary<string, int>> { [plan.Units[0].Tag] = new Dictionary<string, int> { ["sam"] = 2 } };
        Dictionary<string, GeoPoint> at25 = Alive(plan, 25);
        BattleExit.Result inReach = BattleExit.Settle(plan, new BattleExit.Readback { Hours = 2, Alive = at25, Fired = fired }, sim.Catalog);
        int ours = BattleExit.Verdict(plan, Read(2, at25)).OursFighting;
        Assert.True(ours > 0 && inReach.Settled == $"withdrew under fire: {ours} of ours fought one round" && System.Math.Abs(inReach.Hours - 2.5) < 1e-9,
                    $"in reach: {inReach.Settled}, {inReach.Hours:0.00} h");
        // (25 nm from our first ship, a little less from the nearest of the others.) Its distance told once we hold it.
        double closest = BattleExit.Closest(plan, at25).Value;
        var held = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        BattleExit.Result told = BattleExit.Settle(plan, new BattleExit.Readback { Hours = 2, Alive = at25, Fired = fired, Contacts = held }, sim.Catalog);
        Assert.True(closest <= 25 && told.Settled == $"withdrew under fire: {ours} of ours fought one round at {closest:0} nm", $"held, told: {told.Settled}");
        BattleUnit first = plan.Units[0];
        Assert.True(inReach.Destroyed.Contains(first.Tag) || (inReach.Fired.TryGetValue(first.Tag, out var rounds) && rounds["sam"] >= 2
                    && rounds["sam"] <= (first.Hull.Ammo.TryGetValue("sam", out int sam) ? sam : 0)),
                    "what was fired in the battle is kept, and no more is fired than was aboard");

        BattleExit.Result away = BattleExit.Settle(plan, new BattleExit.Readback { Hours = 2, Alive = Alive(plan, 60), Fired = fired }, sim.Catalog);
        Assert.True(away.Settled == null && away.Destroyed.Count == 0 && away.Hours == 2, "out of reach after 2 h: the force leaves as it is");
        Assert.True(away.Fired[plan.Units[0].Tag]["sam"] == 2, "its rounds as fired");
    }

    // ((1.0.4: in Career the player can exit the battle when he has nothing left to do in it, the AI doing the fighting;
    // also when out of it) One ship of his own command 200 nm from the fight, the rest of his side
    // under other commanders 20 nm from the enemy: the battle is the allies' (BattleExit.LeftToAllies). He is asked after the first half
    // hour, or before it once his ship has been in the fight, and at any time with nothing of his left; the Exit says so; leaving settles
    // it as left to the allied commanders, their group fighting on to close range, his ship not in it. With his ship in reach, with no
    // allies, or with nobody in reach, it is the leave as before.
    public static void ABattleIsLeftToTheAlliedCommanders()
    {
        (CampaignSim Sim, BattlePlan Plan, BattleUnit Mine, Dictionary<string, GeoPoint> Near, Dictionary<string, GeoPoint> Far) Scene(bool allies)
        {
            var (sim, plan) = Battle();
            BattleUnit mine = plan.Units.First(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship);
            Assert.True(plan.Units.Count(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship) >= 2, "(two ships of ours at least)");
            if (allies)
                foreach (BattleUnit other in plan.Units.Where(u => u.SideId == "blue" && u != mine))
                    other.Allied = true;
            Dictionary<string, GeoPoint> near = Alive(plan, 20), far = Alive(plan, 20);
            far[mine.Tag] = GeoPoint.Offset(mine.Position, 270, 200);
            return (sim, plan, mine, near, far);
        }

        var s = Scene(allies: true);
        BattleExit.Readback late = Read(2, s.Far);
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(s.Plan, late);
        Assert.True(!verdict.Free && verdict.ToAllies && BattleExit.LeftToAllies(s.Plan, verdict) && !BattleExit.OwnInTheFight(s.Plan, verdict)
                    && verdict.Groups.All(g => !g.Ours.Contains(s.Mine.Tag)) && verdict.OursFighting > 0, "his ship 200 nm off, the allies in reach: the battle is theirs");
        Assert.True(verdict.Groups.All(g => g.Bands == WeaponExchange.BandNm.Length - g.FirstBand), "their groups fight on to close range, not one round");
        Assert.True(BattleExit.LeaveToAllies(s.Plan, late, verdict, wasInTheFight: false) == BattleExit.AlliedLeave.OutOfTheFight, "after the first half hour: asked, out of the fight");
        string asked = ExitQuestion.Text(s.Plan, verdict, s.Sim.Catalog, tag => true, canGoBack: true).Replace("\n", " ");
        Assert.True(asked.StartsWith("Leave the battle to the allied commanders? Nothing of your command is in the fight.") && asked.Contains("Cancel, then Back, to stay."), $"the Exit says so: {asked}");
        Assert.True(ExitQuestion.Text(s.Plan, verdict, s.Sim.Catalog, tag => true, canGoBack: true).Split('\n').All(l => l.Length <= ExitQuestion.LineChars), "in lines that fit its box");
        BattleExit.Result result = BattleExit.Settle(s.Plan, late, s.Sim.Catalog);
        Assert.True(result.ToAllies && result.Settled != null && result.Settled.StartsWith($"left the battle to the allied commanders: {verdict.OursFighting} of theirs fought on")
                    && !result.Destroyed.Contains(s.Mine.Tag), $"settled as left to them, his ship not in it: {result.Settled}");
        Assert.True(BattleExit.Told(result).StartsWith("We left the battle to the allied commanders: "), BattleExit.Told(result));

        // In the first half hour: his to close in, unless his ship has been in the fight already; with nothing of his left, at any time.
        var early = Scene(allies: true);
        BattleExit.Readback soon = Read(0.2, early.Far);
        BattleExit.LeaveVerdict first = BattleExit.Verdict(early.Plan, soon);
        Assert.True(first.ToAllies && BattleExit.LeaveToAllies(early.Plan, soon, first, wasInTheFight: false) == BattleExit.AlliedLeave.No
                    && BattleExit.LeaveToAllies(early.Plan, soon, first, wasInTheFight: true) == BattleExit.AlliedLeave.OutOfTheFight, "12 minutes in: not asked, unless it has been in the fight");
        var sunk = new HashSet<string> { early.Mine.Tag };
        BattleExit.Readback gone = Read(0.2, Alive(early.Plan, 20, sunk), sunk);
        BattleExit.LeaveVerdict lost = BattleExit.Verdict(early.Plan, gone);
        Assert.True(lost.ToAllies && BattleExit.LeaveToAllies(early.Plan, gone, lost, wasInTheFight: false) == BattleExit.AlliedLeave.NothingLeft, "his ship sunk: asked at once, nothing left");

        // His ship in reach: his fight too. No allies: his own withdrawal, as before.
        BattleExit.LeaveVerdict inIt = BattleExit.Verdict(s.Plan, Read(2, s.Near));
        Assert.True(!inIt.Free && !inIt.ToAllies && BattleExit.OwnInTheFight(s.Plan, inIt)
                    && BattleExit.LeaveToAllies(s.Plan, Read(2, s.Near), inIt, wasInTheFight: true) == BattleExit.AlliedLeave.No, "his ship 20 nm from the enemy: not left to anyone");
        var alone = Scene(allies: false);
        BattleExit.LeaveVerdict own = BattleExit.Verdict(alone.Plan, Read(2, alone.Far));
        BattleExit.Result withdrew = BattleExit.Settle(alone.Plan, Read(2, alone.Far), alone.Sim.Catalog);
        Assert.True(!own.ToAllies && own.Groups.All(g => g.Bands == 1) && !withdrew.ToAllies && withdrew.Settled != null && withdrew.Settled.StartsWith("withdrew under fire"),
                    $"all of it his command: withdrew under fire, one round ({withdrew.Settled})");
        // Nobody in reach of anybody: the leave is free, nothing is left to anyone.
        BattleExit.LeaveVerdict free = BattleExit.Verdict(s.Plan, Read(2, Alive(s.Plan, 200)));
        Assert.True(free.Free && !free.ToAllies && !BattleExit.OwnInTheFight(s.Plan, free), "the enemy 200 nm off: free, as before");
    }

    // ((A salvo fired from 120 nm, settled at the exit, the leave free before the reply) After the first half hour with the enemy
    // 60 nm off: free as ever, unless one of ours is inside an identified enemy ship's weapon reach and the enemy tracks it; then held, the pair fights on, and
    // the Exit says why. Neither read: free. The helpers read both from the one contacts read.
    public static void TheLeaveIsHeldInsideAKnownWeaponReachWhileTracked()
    {
        var (sim, plan) = Battle();
        Dictionary<string, GeoPoint> at60 = Alive(plan, 60);
        var ours = new HashSet<string>(plan.Units.Where(u => u.SideId == "blue").Select(u => u.Tag));
        var reach = plan.Units.Where(u => u.SideId == "red").GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => (AtShipsNm: 100.0, AtAirNm: 30.0));
        BattleExit.Readback Held(ICollection<string> tracked, IReadOnlyDictionary<string, (double, double)> known) =>
            new BattleExit.Readback { Hours = 2, Alive = at60, TrackedByEnemy = tracked, KnownReach = known };

        // ((1.0.1 package 5, item 18: only what's close fights on) An enemy ship's known weapon reach no longer holds the leave: 60 nm
        // off, tracked and in its reach, it is free; only one attacking us (its group fired at us within FiredLatelyHours) holds it from there.)
        Assert.True(BattleExit.Verdict(plan, Read(2, at60)).Free, "nothing read: free, as before");
        Assert.True(BattleExit.Verdict(plan, Held(ours, reach)).Free, "tracked inside its known reach, 60 nm off: free now");
        BattleExit.Readback firing = Held(ours, reach);
        firing.LastFiredHours = plan.Units.Where(u => u.SideId == "red").Select(u => u.GroupId).Distinct().ToDictionary(g => g, g => 1.95);
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, firing);
        Assert.True(!held.Free && held.Attacking && held.InReach && held.OursFighting > 0 && held.CoverNm > BattleExit.ReachNm, $"attacking us from 60 nm: held ({held.CoverNm:0} nm, {held.OursFighting} of ours)");
        string asked = ExitQuestion.Text(plan, held, sim.Catalog, tag => true, canGoBack: true).Replace("\n", " ");
        Assert.True(asked.Contains(" nm off is attacking ") && asked.Contains("already attacking them fight on"), $"the Exit says why: {asked}");
        BattleExit.Result result = BattleExit.Settle(plan, firing, sim.Catalog);
        Assert.True(result.Settled != null && result.Settled.StartsWith("withdrew under fire"), $"the pair fights on: {result.Settled}");

        // From the contacts read: ours the enemy holds live (a stale track is lost); the enemy's ships ours holds identified, with their class's reach.
        BattleUnit our = plan.Units.First(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship), stale = plan.Units.Last(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship);
        List<BattleUnit> red = plan.Units.Where(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship).ToList();
        var sightings = new Dictionary<string, BattleExit.Sighting>
        {
            [our.Tag] = new BattleExit.Sighting { Held = true },
            [stale.Tag] = new BattleExit.Sighting { Held = true, Stale = true },
            [red[0].Tag] = new BattleExit.Sighting { Held = true, Identified = true },
            [red[1].Tag] = new BattleExit.Sighting { Held = true },
        };
        HashSet<string> tracked = BattleExit.TrackedByEnemy(plan, sim.Catalog, sightings);
        Assert.True(tracked.Contains(our.Tag) && (our == stale || !tracked.Contains(stale.Tag)), "ours tracked live only");
        var known = BattleExit.KnownReach(plan, sim.Catalog, sightings);
        Assert.True(known.ContainsKey(red[0].Tag) && !known.ContainsKey(red[1].Tag)
                    && known[red[0].Tag].AtShipsNm == DynamicCampaignMod.Core.BattleAI.BattlePictures.WeaponReachOf(sim.Catalog, red[0].UnitIni),
                    "the enemy's identified ships, by their class's weapon reach");
        Assert.True(BattleExit.TrackedByEnemy(plan, sim.Catalog, null) == null && BattleExit.KnownReach(plan, sim.Catalog, null) == null, "none read, none");
    }

    // The rest is fought with what is left: a ship that emptied its magazines in the battle rates lower and fires no
    // more than it carried; an aircraft that fired its load has nothing left to fight with.
    public static void TheRestIsFoughtWithWhatIsLeft()
    {
        var (sim, plan) = Battle();
        bool Heavy(string ammo) => sim.Catalog.AmmoCategory(ammo) is var c && (c == DynamicCampaignMod.Core.Data.AmmoCategory.Missile
            || c == DynamicCampaignMod.Core.Data.AmmoCategory.Torpedo || c == DynamicCampaignMod.Core.Data.AmmoCategory.AntiSubmarine);
        BattleUnit ship = plan.Units.Where(u => u.Hull != null).OrderByDescending(u => u.Hull.Ammo.Where(a => Heavy(a.Key)).Sum(a => a.Value)).First();
        var emptied = ship.Hull.Ammo.Where(a => Heavy(a.Key) && a.Value > 0).ToDictionary(a => a.Key, a => a.Value);
        Assert.True(emptied.Count > 0, $"(a ship with missiles: {ship.UnitIni})");
        var fresh = AutoResolve.RatingOf(sim.Catalog, ship);
        // ((0.26, own ratings) A rating stands until that weapon is gone: its guns' shells too, so it rates lower.)
        var spent = AutoResolve.RatingOf(sim.Catalog, ship, ship.Hull.Ammo.Where(a => a.Value > 0).ToDictionary(a => a.Key, a => a.Value));
        Assert.True(spent.Aaw + spent.Asuw + spent.Asw < fresh.Aaw + fresh.Asuw + fresh.Asw, $"rates lower once emptied ({spent.Aaw}/{spent.Asuw}/{spent.Asw} against {fresh.Aaw}/{fresh.Asuw}/{fresh.Asw})");

        var fired = new Dictionary<string, Dictionary<string, int>> { [ship.Tag] = emptied };
        BattleExit.Result result = BattleExit.Settle(plan, new BattleExit.Readback { Hours = 0.1, Alive = Alive(plan, 30), Fired = fired }, sim.Catalog);
        Assert.True(result.Settled != null, "(settled)");
        if (!result.Destroyed.Contains(ship.Tag))
            foreach (var ammo in emptied)
                Assert.True(result.Fired[ship.Tag][ammo.Key] == ammo.Value, $"{ammo.Key}: {result.Fired[ship.Tag][ammo.Key]} fired of {ammo.Value} aboard");

        var engagement = new Engagement { Id = 994, Point = plan.Engagement.Point, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = sim.State.Squadrons.First(s => s.Name == "18th TFW"), UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 1 });
        BattleUnit eagle = sim.Battles.Plan(engagement, deployment).Units.First(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == "blue");
        var load = sim.Catalog.Aircraft("usaf_f-15c").Loadout("AirToAir").Weapons.ToDictionary(w => w.Key, w => w.Value);
        var empty = AutoResolve.RatingOf(sim.Catalog, eagle, load);
        Assert.True(empty.Aaw + empty.Asuw + empty.Asw == 0 && AutoResolve.RatingOf(sim.Catalog, eagle).Aaw > 0, "an F-15 that fired its missiles fights no more");
    }

    // No enemy left: all sunk, or drawn off beyond GoneNm (110 nm) and beyond where they started (they start up to 120 nm off,
    // closing); an enemy in reach, or one only as far off as it started, is still there; no enemy ever in the battle, or
    // none of ours left, isn't "the enemy gone". Leaving then settles nothing, even early.
    // (0.23: where its ships started. Its fields' sorties started 459 nm off, which this took for the enemy's farthest start;
    // an aircraft's start now counts at most as the contact's farthest, CloseMaxNm: AFieldSortieCountsFromTheContactNotItsField.)
    public static void EnemyGoneWhenSunkOrDrawnOff()
    {
        var (sim, plan) = Battle();
        var none = new HashSet<string>();
        var enemies = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        double started = plan.Units.Where(u => u.SideId == "red" && u.Kind != BattleUnitKind.Aircraft)
            .Max(e => plan.Units.Where(u => u.SideId == "blue").Min(o => GeoPoint.DistanceNm(o.Position, e.Position)));
        Assert.True(BattleExit.EnemyGone(plan, Alive(plan, 30, enemies), enemies), "all sunk: gone");
        Assert.True(!BattleExit.EnemyGone(plan, Alive(plan, 30), none), "30 nm off: still there");
        Assert.True(!BattleExit.EnemyGone(plan, Alive(plan, BattleExit.GoneNm - 5), none), "within GoneNm: still there");
        Assert.True(!BattleExit.EnemyGone(plan, Alive(plan, System.Math.Max(BattleExit.GoneNm + 1, started)), none), $"as far off as it started ({started:0} nm): still there");
        Assert.True(BattleExit.EnemyGone(plan, Alive(plan, System.Math.Max(BattleExit.GoneNm + 1, started) + 40), none), "drawn off: gone");
        Dictionary<string, GeoPoint> oursOnly = Alive(plan, 30).Where(a => !enemies.Contains(a.Key)).ToDictionary(a => a.Key, a => a.Value);
        Assert.True(!BattleExit.EnemyGone(plan, oursOnly, none), "no enemy ever came into the battle: not 'gone'");
        var ours = new HashSet<string>(plan.Units.Where(u => u.SideId == "blue").Select(u => u.Tag));
        Assert.True(!BattleExit.EnemyGone(plan, Alive(plan, 200, ours), ours), "none of ours left: lost, not won");

        BattleExit.Result result = BattleExit.Settle(plan, Read(0.1, Alive(plan, System.Math.Max(BattleExit.GoneNm + 1, started) + 40)), sim.Catalog);
        Assert.True(result.Settled == null && result.Destroyed.Count == 0, "the enemy drawn off: nothing settled, however early");

        // One enemy sunk, another still 30 nm off: not gone.
        string first = enemies.First();
        Dictionary<string, GeoPoint> mixed = Alive(plan, 30, new[] { first });
        Assert.True(enemies.Count > 1 && !BattleExit.EnemyGone(plan, mixed, new HashSet<string> { first }), "one sunk, the rest in reach: still there");
    }

    // The range is judged from our units still in the battle: our picket 50 nm from the enemy sunk, the rest of ours 70 nm
    // off as they were from the start: the enemy hasn't drawn off (still where it started from them), not gone; nor past that
    // but within GoneNm. Once it opens the range past both, it is.
    public static void EnemyGoneIsJudgedFromOurSurvivors()
    {
        var (_, plan) = Battle();
        GeoPoint enemyAt = new GeoPoint(27.5, 124.0);
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList();
        List<BattleUnit> theirs = plan.Units.Where(u => u.SideId == "red").ToList();
        Assert.True(ours.Count > 1, "(a picket and a main body)");
        foreach (BattleUnit enemy in theirs)
            enemy.Position = enemyAt;
        BattleUnit picket = ours[0];
        picket.Position = GeoPoint.Offset(enemyAt, 90, 50);
        foreach (BattleUnit main in ours.Skip(1))
            main.Position = GeoPoint.Offset(enemyAt, 90, 70);
        var sunk = new HashSet<string> { picket.Tag };
        Dictionary<string, GeoPoint> alive = ours.Skip(1).ToDictionary(u => u.Tag, u => u.Position);
        foreach (BattleUnit enemy in theirs)
            alive[enemy.Tag] = enemyAt;
        Assert.True(!BattleExit.EnemyGone(plan, alive, sunk), "the picket sunk, the enemy where it was: still there");
        foreach (BattleUnit enemy in theirs)
            alive[enemy.Tag] = GeoPoint.Offset(enemyAt, 270, 30);
        Assert.True(!BattleExit.EnemyGone(plan, alive, sunk), "drawn off 30 nm more (100 nm, past 70 + 10 but within GoneNm): still there");
        foreach (BattleUnit enemy in theirs)
            alive[enemy.Tag] = GeoPoint.Offset(enemyAt, 270, 45);
        Assert.True(BattleExit.EnemyGone(plan, alive, sunk), "drawn off 45 nm more (115 nm, past 70 + 10 and GoneNm): gone");
    }

    // (Our weapons in flight and our carrier's own wing count) The "no enemy forces remain" question came up with our strike over
    // the enemy and our salvo in the air: it measured only from our campaign units. Aircraft going home stay ignored (the battle's OurWingAloft).
    public static void OurWeaponsAndWingHoldTheNoEnemyQuestion()
    {
        var (_, plan) = Battle();
        double started = plan.Units.Where(u => u.SideId == "red" && u.Kind != BattleUnitKind.Aircraft)
            .Max(e => plan.Units.Where(u => u.SideId == "blue").Min(o => GeoPoint.DistanceNm(o.Position, e.Position)));
        Dictionary<string, GeoPoint> alive = Alive(plan, System.Math.Max(BattleExit.GoneNm + 1, started) + 40);
        GeoPoint enemyAt = alive[plan.Units.First(u => u.SideId == "red").Tag];
        GeoPoint overThem = GeoPoint.Offset(enemyAt, 270, 30), overOurs = plan.Units.First(u => u.SideId == "blue").Position;

        Assert.True(BattleExit.EnemyGone(plan, Read(1, alive)), "(drawn off, nothing of ours near: gone)");
        BattleExit.Readback strike = Read(1, alive);
        strike.OurWing = new List<GeoPoint> { overThem };
        Assert.True(!BattleExit.EnemyGone(plan, strike), "our wing 30 nm from them: not gone");
        BattleExit.Readback cap = Read(1, alive);
        cap.OurWing = new List<GeoPoint> { overOurs };
        Assert.True(BattleExit.EnemyGone(plan, cap), "our CAP over our own ships: gone as before");

        BattleExit.Readback shots = Read(1, alive);
        shots.OurWeaponsAway = true;
        Assert.True(!BattleExit.EnemyGone(plan, shots), "our weapons in flight: not yet");
        var enemies = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        BattleExit.Readback last = Read(1, Alive(plan, 30, enemies), enemies);
        Assert.True(BattleExit.EnemyGone(plan, last), "(all sunk: gone)");
        last.OurWeaponsAway = true;
        Assert.True(!BattleExit.EnemyGone(plan, last), "the last one sunk, our salvo still in the air: not yet");

        // A holding group our strike is over has come within reach of ours, and an enemy fighter near only our wing is about.
        var overThemOnly = new List<GeoPoint> { overThem };
        Assert.True(BattleExit.GroupRanges(plan, alive, overThemOnly).Values.Min() <= 31 && BattleExit.GroupRanges(plan, alive).Values.Min() > 100,
            $"the group's range from our wing too ({BattleExit.GroupRanges(plan, alive, overThemOnly).Values.Min():0} nm, from our ships {BattleExit.GroupRanges(plan, alive).Values.Min():0} nm)");
        var fighter = new List<GeoPoint> { GeoPoint.Offset(enemyAt, 270, 20) };
        Assert.True(!BattleExit.AircraftAbout(plan, alive, fighter) && BattleExit.AircraftAbout(plan, alive, fighter, overThemOnly), "an enemy fighter 10 nm from our wing is about");

        // The game's half, which can't run here: only ours, in flight, no helicopters, none going home.
        string session = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game", "Battle", "BattleSession.cs"));
        Assert.True(session.Contains("OurWing = OurWingAloft()") && session.Contains("OurWeaponsAway = OurWeaponsInFlight()"), "the prompt reads both");
        int at = session.IndexOf("private static List<GeoPoint> OurWingAloft()", System.StringComparison.Ordinal);
        string body = at < 0 ? "" : session.Substring(at, 620);
        // ((Allied battle AI, package 1) Ours: the player's taskforce or the allies' (BattleSession.Sides: Ours), never the enemy's nor a neutral's.)
        Assert.True(body.Contains("Ours(aircraft._taskforce)") && body.Contains("string.IsNullOrEmpty(aircraft._campaignTag)") && body.Contains("AircraftCounts(")
                    && body.Contains("!GoingOut(aircraft)") && body.Contains("!LeaderGoingOut(aircraft)"), "only ours, flying, not going home, nor following a leader who is");
        int weapons = session.IndexOf("private static bool OurWeaponsInFlight()", System.StringComparison.Ordinal);
        string fired = weapons < 0 ? "" : session.Substring(weapons, 240);
        Assert.True(fired.Contains("IsShot(") && fired.Contains("Ours(w._taskforce)"), "only what we fired, no decoys");
        string sides = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game", "Battle", "BattleSession.Sides.cs"));
        Assert.True(sides.Contains("private static bool Ours(Taskforce taskforce) => taskforce != null && (taskforce == Globals._playerTaskforce || taskforce == AlliedSide());"),
                    "ours: the player's taskforce or the allied one");
        // The wing holds the question only while it is there: never kept in how near each group has come, which the leave reads too.
        Assert.True(session.Contains("BattleExit.GroupRanges(Plan, Positions()))") && !session.Contains("GroupRanges(Plan, Positions(), ") && System.Text.RegularExpressions.Regex.Matches(session, @"OurWing = ").Count == 1,
            "read at the prompt's look only");
    }

    // A holding group that has come no nearer than 58 nm is out of the fight after 30 minutes, but not while our carrier's wing is over it now; once the wing has gone, it is again.
    public static void OurWingOverAHoldingGroupHoldsTheQuestionOnlyWhileThere()
    {
        BattlePlan plan = Holders(9509, BattleIntent.Hold);
        BattleExit.Readback alone = Holding(plan, 35, 58);
        Assert.True(BattleExit.EnemyGone(plan, alone), "(holding off, nothing of ours near: gone)");
        GeoPoint enemyAt = alone.Alive["luda1"];
        BattleExit.Readback over = Holding(plan, 35, 58);
        over.OurWing = new List<GeoPoint> { GeoPoint.Offset(enemyAt, 270, 20) };
        Assert.True(!BattleExit.EnemyGone(plan, over), "our wing 20 nm from it: still there");
        Assert.True(BattleExit.EnemyGone(plan, Holding(plan, 35, 58)), "the wing gone: gone again");
    }

    // With one side gone from the battle there is nothing to settle, however early.
    public static void NothingToSettleWhenASideIsGone()
    {
        var (sim, plan) = Battle();
        var enemyGone = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        BattleExit.Result result = BattleExit.Settle(plan, Read(0.1, Alive(plan, 10, enemyGone), enemyGone), sim.Catalog);
        Assert.True(result.Settled == null && result.Destroyed.SetEquals(enemyGone), "the enemy sunk: the battle is simply over");
    }

    // Leaving puts the whole result into the campaign: the report (marked, with the battle's length) and a message saying
    // what fought on and what it cost. The campaign clock stays where it was (0.22: time doesn't change on the campaign
    // map during or after a battle). (0.23: the message said "the rest of the battle was auto-resolved", and the report's
    // line ", the rest auto-resolved", whatever fought; a report saved before reads as it did.) (0.23: like the report, per
    // side; it said "12 more units lost on both sides", every aircraft of a wing counted) What it cost, each side's.
    public static void LeavingTellsWhatFoughtOn()
    {
        var (sim, plan) = Battle();
        var start = sim.State.Now;
        // ((1.0.1 package 5, item 18) 30 nm, not 80: only what is within 40 nm fights on.)
        BattleExit.Result result = BattleExit.Leave(sim, plan, Read(0.1, Alive(plan, 30)));
        Assert.True(sim.State.Now == start, $"the clock stays: {sim.State.Now:HH:mm} (started {start:HH:mm})");
        BattleReport report = sim.State.Reports.Last();
        Assert.True(System.Math.Abs(report.Hours - result.Hours) < 0.01 && result.Hours > 0.1, $"the report keeps the battle's length: {report.Hours:0.00} h");
        Assert.True(report.Settled == "left after 6 min: 3 of ours fought on" && report.EngagementId == plan.Engagement.Id, $"the report says so: {report.Settled}");
        Assert.True(BattleExit.ReportLine(report.Settled) == report.Settled, $"its line as it is: {BattleExit.ReportLine(report.Settled)}");
        // (0.23: like the report, per side) Each side's losses counted as the report lists them (nothing was lost before).
        string losses = result.OursLost.Count + result.TheirsLost.Count == 0 ? ", with no further losses."
            : $"; we lost {result.OursLost}, the enemy {result.TheirsLost}.";
        Assert.True(sim.State.Messages.Any(m => m.Text == $"We left after 6 min: 3 of ours fought on{losses}"), $"and a message: {BattleExit.Told(result)}");
        Assert.True(report.Sides["blue"].Lost.Count == result.OursLost.Count && report.Sides["red"].Lost.Count == result.TheirsLost.Count,
                    $"as the report counts them: ours {result.OursLost} ({report.Sides["blue"].Lost.Count} on it), the enemy {result.TheirsLost} ({report.Sides["red"].Lost.Count})");
        Assert.True(sim.State.PendingEngagement == null, "the contact is over");

        Assert.True(BattleExit.ReportLine("left after 12 min") == "left after 12 min, the rest auto-resolved"
                    && BattleExit.ReportLine("left with the enemy 25 nm off") == "left with the enemy 25 nm off, the rest auto-resolved", "a report saved before 0.23");
        // (B2b: B2a's "held by enemy aircraft in reach; nothing more was fought." is gone, those aircraft fight.)
        var none = new BattleExit.Result { Settled = "withdrew under fire: 1 of ours fought one round" };
        var one = new BattleExit.Result { Settled = "withdrew under fire: 2 of ours fought one round at 34 nm" };
        one.OursLost.Ships = 1;
        one.TheirsLost.Aircraft = 7;
        Assert.True(BattleExit.Told(none) == "We withdrew under fire: 1 of ours fought one round, with no further losses."
                    && BattleExit.Told(one) == "We withdrew under fire: 2 of ours fought one round at 34 nm; we lost 1 ship, the enemy 7 aircraft.",
                    $"{BattleExit.Told(none)} / {BattleExit.Told(one)}");
        var all = new BattleExit.Result { Settled = "left after 12 min: 3 of ours fought on from 80 nm" };
        (all.OursLost.Aircraft, all.OursLost.Ships, all.OursLost.Land) = (11, 2, 1);
        Assert.True(BattleExit.Told(all) == "We left after 12 min: 3 of ours fought on from 80 nm; we lost 11 aircraft, 2 ships and 1 land unit, the enemy none.",
                    BattleExit.Told(all));
    }

    // (0.22: leaving a battle voided every enemy missile in flight) Left late with the enemy out of
    // reach, a salvo of the enemy's in the air still arrives: resolved against its target (its SAMs, CIWS and ECM first),
    // the hits kept; ours in the air at the enemy too. Seeded: the same every time. The report and a message say so.
    public static void WeaponsInFlightAreResolvedOnLeaving()
    {
        var (sim, plan) = Battle();
        BattleUnit target = plan.Units.First(u => u.SideId == "blue" && u.Hull != null);
        BattleUnit enemy = plan.Units.First(u => u.SideId == "red" && u.Hull != null);
        var salvo = Enumerable.Range(0, 10).Select(_ => ("ssm", target.Tag)).Concat(new[] { ("ssm", enemy.Tag), ("ssm", "no-such-unit") }).ToList();
        BattleExit.Readback Salvo() => new BattleExit.Readback { Hours = 2, Alive = Alive(plan, 60), InFlight = salvo };
        BattleExit.Result result = BattleExit.Settle(plan, Salvo(), sim.Catalog);
        Assert.True(result.EnemyInFlight == 10 && result.OursInFlight == 1, $"the enemy's 10 at us, our one at them (a weapon at no unit left out): {result.EnemyInFlight}/{result.OursInFlight}");
        Assert.True(result.EnemyHits > 0 && (result.Destroyed.Contains(target.Tag) || result.Damage.TryGetValue(target.Tag, out double d) && d > target.Hull.Damage),
                    $"the salvo hits ({result.EnemyHits} of 10)");
        Assert.True(result.Settled == null && result.Hours == 2, "out of reach after 2 h: nothing else settled");
        BattleExit.Result again = BattleExit.Settle(plan, Salvo(), sim.Catalog);
        Assert.True(again.EnemyHits == result.EnemyHits && again.Destroyed.SetEquals(result.Destroyed), "seeded");
        BattleExit.Result none = BattleExit.Settle(plan, Read(2, Alive(plan, 60)), sim.Catalog);
        Assert.True(none.Destroyed.Count == 0 && none.Damage.Count == 0, "without them, the force leaves as it is");

        BattleExit.Leave(sim, plan, Salvo());
        Assert.True(sim.State.Reports.Last().InFlight?.StartsWith("10 enemy weapons in flight") == true, $"on the report: {sim.State.Reports.Last().InFlight}");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("As we left the battle: 10 enemy weapons in flight")), "and told");
    }

    // (0.22) Units taken out of the battle (a land unit with no land under it) are neither lost nor in it:
    // left early with only such enemies left, nothing is settled.
    public static void UnitsTakenOutOfTheBattleDontFightOn()
    {
        var (sim, plan) = Battle();
        var enemies = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        BattleExit.Result result = BattleExit.Settle(plan, Read(0.1, Alive(plan, 20, enemies), outOfBattle: enemies), sim.Catalog);
        Assert.True(result.Settled == null && result.Destroyed.Count == 0, "the enemy all out of the battle: nothing settled, nothing lost");
    }

    // (0.22) The enemy's aircraft that aren't campaign units (an air wing's, a helicopter) count for the reach: its units 60 nm
    // off, one of its carrier's aircraft 20 nm off, and the leave is held. (0.23: the rest is no longer auto-resolved against
    // its ships 60 nm off, out of reach. B2a held the leave by that aircraft and fought nothing, "held by enemy aircraft in
    // reach; nothing more was fought"; B2b: it fights as itself, with ours within 40 nm of it, one round, and is told so.)
    public static void UntaggedEnemyAircraftCountAsInReach()
    {
        var (sim, plan) = Battle();
        GeoPoint ours = plan.Units.First(u => u.SideId == "blue").Position;
        List<BattleExit.Airborne> air = Aloft(new[] { GeoPoint.Offset(ours, 180, 20) });
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(2, Alive(plan, 60), enemyAircraft: air));
        BattleExit.Result result = BattleExit.Settle(plan, Read(2, Alive(plan, 60), enemyAircraft: air), sim.Catalog);
        BattleExit.Group group = verdict.Groups.SingleOrDefault();
        Assert.True(!verdict.Free && group != null && group.Theirs.Count == 0 && group.Aircraft.SequenceEqual(air) && group.EnemyTag == null
                    && group.Ours.Count > 0 && verdict.AircraftFighting == 1, $"held by it, a group with ours in reach of it ({verdict.Groups.Count} groups)");
        Assert.True(result.Settled == $"withdrew under fire: {verdict.OursFighting} of ours fought one round" && System.Math.Abs(result.Hours - 2.5) < 1e-9,
                    $"in reach: {result.Settled}, {result.Hours:0.00} h");
        Assert.True(Touched(result).IsSubsetOf(group.Ours), "its ships out of reach: not fought");
        BattleExit.Result far = BattleExit.Settle(plan, Read(2, Alive(plan, 60), enemyAircraft: Aloft(new[] { GeoPoint.Offset(ours, 180, 80) })), sim.Catalog);
        Assert.True(far.Settled == null, "one 80 nm off: out of reach");

        BattleExit.Leave(sim, plan, Read(2, Alive(plan, 60), enemyAircraft: air));
        string line = BattleExit.ReportLine(sim.State.Reports.Last().Settled);
        Assert.True(line == result.Settled && sim.State.Messages.Any(m => m.Text == $"We {result.Settled}, with no further losses."),
                    $"the report and the message say what fought ({line})");
    }

    // --- 0.23: leaving fights only what is in reach (players: "units lost on leaving when the enemy was out of range") ---------

    // The units a settle touched: those that fired, were lost or took damage in it.
    private static HashSet<string> Touched(BattleExit.Result result) =>
        new HashSet<string>(result.Fired.Keys.Concat(result.Destroyed).Concat(result.Damage.Keys));

    // The table of a Steam feedback report, ARG Tarawa against the East Sea flotilla 150
    // nm off: an hour in with nothing near, free; 12 minutes in, nothing within 110 nm, free now (all three of ours were lost);
    // an hour in with one of its aircraft that isn't a campaign unit 4 nm off, held, but its ships 150 nm off no longer fight
    // (all three of ours were lost; B2b: that aircraft fights, as itself, one round with ours in reach of it).
    public static void LeavingWithTheEnemyFarOffLosesNothing()
    {
        var (sim, plan) = Battle();
        Dictionary<string, GeoPoint> far = Alive(plan, 150);
        BattleExit.LeaveVerdict hour = BattleExit.Verdict(plan, Read(1, far));
        BattleExit.Result left = BattleExit.Settle(plan, Read(1, far), sim.Catalog);
        Assert.True(hour.Free && left.Settled == null && Touched(left).Count == 0, $"1 h in, nearest {hour.Nm:0} nm: free, left as it is");

        BattleExit.LeaveVerdict early = BattleExit.Verdict(plan, Read(0.2, far));
        BattleExit.Result leftEarly = BattleExit.Settle(plan, Read(0.2, far), sim.Catalog);
        Assert.True(early.Free && early.Early && early.Nm > BattleExit.GoneNm, $"12 min in, nearest {early.Nm:0} nm: free");
        Assert.True(leftEarly.Settled == null && Touched(leftEarly).Count == 0 && leftEarly.Hours == 0.2,
                    $"and left as it is ({leftEarly.Settled}, {leftEarly.Destroyed.Count} lost)");

        List<BattleExit.Airborne> aircraft = Aloft(new[] { GeoPoint.Offset(plan.Units.First(u => u.SideId == "blue").Position, 0, 4) });
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, Read(1, far, enemyAircraft: aircraft));
        BattleExit.Result heldLeft = BattleExit.Settle(plan, Read(1, far, enemyAircraft: aircraft), sim.Catalog);
        Assert.True(!held.Free && held.InReach && held.Nm < 4.5 && heldLeft.Settled == $"withdrew under fire: {held.OursFighting} of ours fought one round",
                    $"an aircraft 4 nm off: held, as the Exit says ({heldLeft.Settled})");
        Assert.True(Touched(heldLeft).IsSubsetOf(held.Groups.SelectMany(g => g.Ours)) && System.Math.Abs(heldLeft.Hours - 1.5) < 1e-9,
                    $"its ships 150 nm off don't fight, only that aircraft and ours near it, one round: {heldLeft.Destroyed.Count} lost, {heldLeft.Hours:0.00} h");
    }

    // (0.23, the audit's B2a) After the first half hour, one enemy ship 34 nm from one of ours, the
    // rest of the flotilla 150 nm off and the rest of ours 94 nm from that ship: only that pair fights, one round at its band (40
    // nm), 30 minutes. Before 0.23 every unit fought all four bands, two hours, the far ships firing their missiles; the first 0.23
    // leave rule still fought the pair through all four.
    public static void LeavingOnlyFightsWhatIsInReach()
    {
        var (sim, plan) = Battle();
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList();
        List<BattleUnit> ships = plan.Units.Where(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship).ToList();
        Assert.True(ours.Count == 3 && ships.Count >= 3, $"(three of ours, the flotilla's ships: {ours.Count}, {ships.Count})");
        GeoPoint main = ours[0].Position;
        BattleUnit one = ours[1], near = ships[0];
        Dictionary<string, GeoPoint> alive = Alive(plan, 150);
        alive[one.Tag] = GeoPoint.Offset(main, 270, 60);
        alive[ours[2].Tag] = main;
        alive[near.Tag] = GeoPoint.Offset(alive[one.Tag], 270, 34);
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(1, alive));
        BattleExit.Group group = verdict.Groups.FirstOrDefault();
        Assert.True(!verdict.Free && verdict.Groups.Count == 1 && group.Ours.SequenceEqual(new[] { one.Tag }) && group.Theirs.SequenceEqual(new[] { near.Tag })
                    && System.Math.Abs(group.Nm - 34) < 0.01 && group.FirstBand == 1 && group.Bands == 1,
                    $"one group, that pair, one band from 40 nm: {string.Join(", ", Fighting(verdict.Groups))} (band {group?.FirstBand}, {group?.Bands})");

        BattleExit.Result result = BattleExit.Settle(plan, Read(1, alive), sim.Catalog);
        HashSet<string> touched = Touched(result);
        Assert.True(touched.Count > 0 && touched.IsSubsetOf(new[] { one.Tag, near.Tag }),
                    $"only that pair fired ({string.Join(", ", touched.Where(t => t != one.Tag && t != near.Tag))} from out of reach)");
        Assert.True(System.Math.Abs(result.Hours - 1.5) < 1e-9 && result.Settled == "withdrew under fire: 1 of ours fought one round",
                    $"one round, 30 minutes: {result.Hours:0.00} h, {result.Settled}");
        BattleExit.Result again = BattleExit.Settle(plan, Read(1, alive), sim.Catalog);
        Assert.True(again.Destroyed.SetEquals(result.Destroyed) && again.Hours == result.Hours, "seeded");
    }

    // (0.23, the audit's B2a) In the first half hour a group fights from the band of its
    // nearest pair down to close range, 30 minutes a band: from 100 nm with the enemy 80 nm off (four bands), from 40 nm with it
    // 30 nm off (three), from 12 nm with it 10 nm off (two), close in with it 2 nm off (one). Before, every early leave fought all
    // four from 100 nm. The report gives the distance once we hold that enemy.
    public static void EarlyWithin110FightsFromItsBand()
    {
        var (sim, plan) = Battle();
        GeoPoint at = plan.Units.First(u => u.SideId == "blue").Position;
        var held = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        // ((0.26, auto-resolve step 6) Five bands since the 25 nm one: 10 nm is in the 12 nm band, the fourth; 2 nm in the fifth.)
        // ((1.0.1 package 5, item 18) Not 80 nm any more: beyond 40 nm nothing fights on, at any time.)
        Assert.True(BattleExit.Verdict(plan, Read(0.2, Alive(plan, 80))).Free, "80 nm: free (item 18)");
        foreach (var (nm, band) in new[] { (30.0, 1), (10.0, 3), (2.0, 4) })
        {
            // (Ours all on one spot, so that the nearest pair is `nm` apart.)
            Dictionary<string, GeoPoint> alive = Alive(plan, nm);
            foreach (BattleUnit our in plan.Units.Where(u => u.SideId == "blue"))
                alive[our.Tag] = at;
            BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(0.2, alive));
            int bands = WeaponExchange.BandNm.Length - band;
            BattleExit.Group group = verdict.Groups.FirstOrDefault();
            Assert.True(verdict.Groups.Count == 1 && group.FirstBand == band && group.Bands == bands && BattleExit.BandOf(nm) == band,
                        $"{nm:0} nm: from band {group?.FirstBand} ({WeaponExchange.BandNm[band]:0} nm expected), {group?.Bands} bands");
            BattleExit.Result result = BattleExit.Settle(plan, Read(0.2, alive, contacts: held), sim.Catalog);
            bool over = group.Ours.All(result.Destroyed.Contains) || group.Theirs.All(result.Destroyed.Contains) || BrokeOff(result);
            double hours = 0.2 + bands * AutoResolve.RoundHours;
            Assert.True(over ? result.Hours > 0.2 && result.Hours <= hours + (BrokeOff(result) ? BreakOffBands * AutoResolve.RoundHours : 0) + 1e-9
                             : System.Math.Abs(result.Hours - hours) < 1e-9,
                        $"{nm:0} nm: {result.Hours:0.00} h ({hours:0.00} h for {bands} bands{(over ? ", a side lost before" : "")})");
            Assert.True(result.Settled == $"left after 12 min: 3 of ours fought on from {nm:0} nm", $"{nm:0} nm: {result.Settled}");
        }
    }

    // (0.23, the audit's B2a) Pairs chain through the other side: ours A 30 nm from enemy E, and E 35 nm from ours B (65 nm from
    // A), fight as one group, from A and E's band; ours C 100 nm off sits out. A pair apart from them, C and another enemy ship 10
    // nm apart, is a group of its own, from 12 nm, with its own seed; every group fights its one round in the same 30 minutes.
    public static void ChainedPairsFightTogether()
    {
        var (sim, plan) = Battle();
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList();
        List<BattleUnit> ships = plan.Units.Where(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship).ToList();
        Assert.True(ours.Count == 3 && ships.Count >= 2, "(three of ours, two enemy ships at least)");
        BattleUnit a = ours[0], b = ours[1], c = ours[2], e = ships[0], other = ships[1];
        Dictionary<string, GeoPoint> alive = Alive(plan, 300);
        alive[e.Tag] = GeoPoint.Offset(alive[a.Tag], 90, 30);
        alive[b.Tag] = GeoPoint.Offset(alive[e.Tag], 90, 35);
        alive[c.Tag] = GeoPoint.Offset(alive[a.Tag], 270, 100);
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(1, alive));
        BattleExit.Group group = verdict.Groups.FirstOrDefault();
        Assert.True(verdict.Groups.Count == 1 && group.Ours.SequenceEqual(new[] { a.Tag, b.Tag }) && group.Theirs.SequenceEqual(new[] { e.Tag })
                    && group.OurTag == a.Tag && group.FirstBand == 1 && verdict.OursFighting == 2,
                    $"A and B through E, from A and E's band: {string.Join(", ", Fighting(verdict.Groups))}");
        BattleExit.Result result = BattleExit.Settle(plan, Read(1, alive), sim.Catalog);
        Assert.True(Touched(result).Count > 0 && Touched(result).IsSubsetOf(new[] { a.Tag, b.Tag, e.Tag }) && result.Settled == "withdrew under fire: 2 of ours fought one round",
                    $"they fought, C didn't ({result.Settled})");

        alive[other.Tag] = GeoPoint.Offset(alive[c.Tag], 270, 10);
        verdict = BattleExit.Verdict(plan, Read(1, alive));
        Assert.True(verdict.Groups.Count == 2 && verdict.Groups[1].Ours.SequenceEqual(new[] { c.Tag }) && verdict.Groups[1].Theirs.SequenceEqual(new[] { other.Tag })
                    && verdict.Groups[1].FirstBand == WeaponExchange.Band(12) && verdict.Groups[0].FirstBand == 1, $"two groups: {verdict.Groups.Count}");
        var held = new HashSet<string> { e.Tag, other.Tag };
        BattleExit.Result both = BattleExit.Settle(plan, Read(1, alive, contacts: held), sim.Catalog);
        Assert.True(Touched(both).IsSubsetOf(new[] { a.Tag, b.Tag, c.Tag, e.Tag, other.Tag }) && System.Math.Abs(both.Hours - 1.5) < 1e-9,
                    $"each group one round, the battle 30 minutes more: {both.Hours:0.00} h");
        Assert.True(both.Settled == "withdrew under fire: 3 of ours fought one round in 2 groups, the nearest at 10 nm", both.Settled);
    }

    // Units with no position in the battle (an enemy ship that never spawned; a campaign aircraft landed aboard a ship, here one
    // of ours) sit out what is left of it; before, they fought it with the rest. So does one taken out of the battle (neither
    // lost nor in it) whose position is still read, and it no longer holds the leave (the verdict counted it before). (0.23, H1)
    // Land units too: an enemy battery taken out of the battle (no land under it) still held the leave as shore
    // defences in reach, and one of ours taken out of it was still held by one.
    public static void UnitsWithNoPositionSitOut()
    {
        var (sim, plan) = Battle();
        BattleUnit unseen = plan.Units.First(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship);
        BattleUnit aboard = plan.Units.Where(u => u.SideId == "blue").Skip(1).First();
        Dictionary<string, GeoPoint> alive = Alive(plan, 25);
        alive.Remove(unseen.Tag);
        alive.Remove(aboard.Tag);
        HashSet<string> engaged = Fighting(BattleExit.Engaged(plan, Read(1, alive)));
        Assert.True(engaged.Count > 0 && !engaged.Contains(unseen.Tag) && !engaged.Contains(aboard.Tag), "not in reach of anything");
        BattleExit.Result result = BattleExit.Settle(plan, Read(1, alive), sim.Catalog);
        HashSet<string> touched = Touched(result);
        Assert.True(result.Settled != null && touched.Count > 0, "(the others fought)");
        Assert.True(!touched.Contains(unseen.Tag) && !touched.Contains(aboard.Tag), "neither fired, was hit nor lost");

        BattleUnit taken = plan.Units.Where(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship).Skip(1).First();
        var outOfBattle = new HashSet<string> { taken.Tag };
        Assert.True(alive.ContainsKey(taken.Tag) && !Fighting(BattleExit.Engaged(plan, Read(1, alive, outOfBattle: outOfBattle))).Contains(taken.Tag),
                    "out of the battle, 25 nm off: not in reach of anything");
        BattleExit.Result without = BattleExit.Settle(plan, Read(1, alive, outOfBattle: outOfBattle), sim.Catalog);
        Assert.True(without.Settled != null && !Touched(without).Contains(taken.Tag), "nor fought");
        Dictionary<string, GeoPoint> alone = Alive(plan, 150);
        alone[taken.Tag] = alive[taken.Tag];
        Assert.True(BattleExit.Verdict(plan, Read(1, alone, outOfBattle: outOfBattle)).Free, "alone 25 nm off, the rest 150 nm off: free");
        Assert.True(BattleExit.Verdict(plan, new BattleExit.Readback { Hours = 1, Alive = alone, Hidden = outOfBattle }).Free
                    && BattleExit.Engaged(plan, new BattleExit.Readback { Hours = 1, Alive = alive, Hidden = outOfBattle }).All(g => !g.Tags.Contains(taken.Tag)),
                    "nor one hidden (B2c: a submarine nobody holds)");

        // A missile battery (its reach 50 nm, at ships) 45 nm from our frigate, our P-3 100 nm from it, an enemy ship 200 nm off.
        GeoPoint battery = new GeoPoint(26, 119.6);
        BattlePlan shore = Plan(9208,
            new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(battery, 90, 45), GroupName = "DESRON 15" },
            new BattleUnit { Tag = "p3", SideId = "blue", UnitIni = "usn_p-3c", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(battery, 0, 100), GroupName = "Pelican 1" },
            new BattleUnit { Tag = "battery", SideId = "red", UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, Position = battery, GroupName = "Fuzhou defences" },
            new BattleUnit { Tag = "luda", SideId = "red", UnitIni = "plan_dd_luda1", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(battery, 180, 200), GroupName = "East Sea" });
        Dictionary<string, GeoPoint> at = shore.Units.ToDictionary(u => u.Tag, u => u.Position);
        BattleExit.LeaveVerdict held = BattleExit.Verdict(shore, Read(1, at));
        Assert.True(BattleExit.LandAtUs(shore, at) && !held.Free && held.ShoreTag == "knox" && Fighting(held.Groups).SetEquals(new[] { "knox", "battery" }),
                    "(the battery holds the frigate, and the two fight)");
        var batteryOut = new HashSet<string> { "battery" };
        BattleExit.LeaveVerdict noBattery = BattleExit.Verdict(shore, Read(1, at, outOfBattle: batteryOut));
        Assert.True(!BattleExit.LandAtUs(shore, at, batteryOut) && noBattery.Free && !noBattery.Shore && noBattery.ShoreTag == null,
                    "the battery out of the battle: it holds nothing");
        Assert.True(BattleExit.Settle(shore, Read(1, at, outOfBattle: batteryOut), new FixedCatalog()).Settled == null, "and nothing is settled");
        var knoxOut = new HashSet<string> { "knox" };
        BattleExit.LeaveVerdict noKnox = BattleExit.Verdict(shore, Read(1, at, outOfBattle: knoxOut));
        Assert.True(!BattleExit.LandAtUs(shore, at, knoxOut) && noKnox.Free && noKnox.ShoreTag == null, "the frigate out of it: nothing of ours in its reach");
    }

    // One rule: whatever the distances and the time, Settle settles exactly when the verdict isn't free (free with the enemy gone,
    // or with no group in reach of each other: as H1 had it, nothing within 110 nm in the first half hour, 40 nm after), and only
    // the groups fight, each from the band of its nearest pair for its bands. (0.23, H1a: with every enemy at one
    // distance the loop proved little; here ours and the enemy's are strung out, so groups split, chain and leave units out.
    // B2a-2: they never split; now the enemy's last unit is west of our westernmost, 0.8 × `nm` from it.)
    public static void VerdictAndSettleAgree()
    {
        var (sim, plan) = Battle();
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue").ToList(), theirs = plan.Units.Where(u => u.SideId == "red").ToList();
        GeoPoint origin = ours[0].Position;
        double[] west = { 0, 27, 73 };
        int split = 0, chained = 0, apart = 0, freed = 0;
        foreach (double hours in new[] { 0.1, 1 })
            foreach (double nm in new[] { 10.0, 35, 45, 100, 120, 150 })
            {
                // Ours strung out westward; the enemy's eastward from `nm`, 13 nm apart, every other one 17 nm north, but its last.
                var alive = new Dictionary<string, GeoPoint>();
                for (int i = 0; i < ours.Count; i++)
                    alive[ours[i].Tag] = GeoPoint.Offset(origin, 270, west[i % west.Length]);
                for (int i = 0; i < theirs.Count - 1; i++)
                    alive[theirs[i].Tag] = GeoPoint.Offset(GeoPoint.Offset(origin, 90, nm + 13 * i), 0, 17 * (i % 2));
                alive[theirs[theirs.Count - 1].Tag] = GeoPoint.Offset(alive[ours[ours.Count - 1].Tag], 270, 0.8 * nm);
                BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(hours, alive));
                BattleExit.Result result = BattleExit.Settle(plan, Read(hours, alive), sim.Catalog);
                // ((1.0.1 package 5, item 18) ReachNm at any time now: only what is close fights on.)
                double within = BattleExit.ReachNm;
                string at = $"{nm:0} nm, {hours} h (nearest {verdict.Nm:0})";
                Assert.True(verdict.Free == (verdict.EnemyGone || verdict.Nm > within) && verdict.WithinNm == within, $"{at}: free {verdict.Free}, as H1 had it");
                Assert.True(verdict.Free == (result.Settled == null) && verdict.Free == (verdict.Groups.Count == 0), $"{at}: Settle agrees ({result.Settled})");
                HashSet<string> fighting = Fighting(verdict.Groups);
                Assert.True(Touched(result).IsSubsetOf(fighting), $"{at}: only the groups fought");
                // Every pair within reach of each other is in one group; nothing in no group is within reach of the other side.
                foreach (BattleUnit our in ours)
                    foreach (BattleUnit enemy in theirs)
                    {
                        bool inReach = GeoPoint.DistanceNm(alive[our.Tag], alive[enemy.Tag]) <= within;
                        bool together = verdict.Groups.Any(g => g.Ours.Contains(our.Tag) && g.Theirs.Contains(enemy.Tag));
                        Assert.True(!inReach || together, $"{at}: {our.Tag} and {enemy.Tag} in reach, one group");
                        if (together && !inReach)
                            chained++;
                    }
                Assert.True(verdict.Groups.Sum(g => g.Ours.Count + g.Theirs.Count) == fighting.Count, $"{at}: no unit in two groups");
                if (!verdict.Free)
                    apart += ours.Count + theirs.Count - fighting.Count;
                if (verdict.Groups.Count > 1)
                    split++;
                foreach (BattleExit.Group group in verdict.Groups)
                {
                    double nearest = group.Ours.Min(o => group.Theirs.Min(t => GeoPoint.DistanceNm(alive[o], alive[t])));
                    Assert.True(System.Math.Abs(group.Nm - nearest) < 1e-9 && group.FirstBand == BattleExit.BandOf(nearest)
                                && group.Bands == (hours < BattleExit.EarlyHours ? WeaponExchange.BandNm.Length - group.FirstBand : 1),
                                $"{at}: a group from its nearest pair's band ({group.Nm:0} nm, band {group.FirstBand}, {group.Bands} bands)");
                }
                if (verdict.Free)
                {
                    freed++;
                    continue;
                }
                // As long as its longest group: its bands, fewer if a side of each was lost before, (0.23: going home when
                // done) or was of aircraft alone, which go home once there is nothing left for them to do; one band at least.
                double longest = verdict.Groups.Max(g => g.Bands) * AutoResolve.RoundHours;
                bool Air(IEnumerable<string> tags) => tags.All(t => plan.Units.First(u => u.Tag == t).Kind == BattleUnitKind.Aircraft);
                // ((0.26, auto-resolve step 6: ships sink by chance now, a group's ships can all be lost with its aircraft gone home) Or its
                // ships lost and the rest aircraft.)
                bool Gone(IEnumerable<string> tags) => tags.All(t => result.Destroyed.Contains(t) || plan.Units.First(u => u.Tag == t).Kind == BattleUnitKind.Aircraft);
                bool over = verdict.Groups.Any(g => g.Ours.All(result.Destroyed.Contains) || g.Theirs.All(result.Destroyed.Contains) || Air(g.Ours) || Air(g.Theirs)
                                                    || Gone(g.Ours) || Gone(g.Theirs)) || BrokeOff(result);
                Assert.True(result.Hours >= hours + AutoResolve.RoundHours - 1e-9 && result.Hours <= hours + longest + (BrokeOff(result) ? BreakOffBands * AutoResolve.RoundHours : 0) + 1e-9
                            && (over || System.Math.Abs(result.Hours - hours - longest) < 1e-9),
                            $"{at}: {result.Hours - hours:0.00} h more, {longest:0.00} for its longest group, one band at least");
            }
        Assert.True(chained > 0 && apart > 0 && split > 0 && freed > 0,
                    $"(groups chained {chained} times, units left out {apart} times, {split} times split, {freed} times free)");
    }

    // (0.23) An aircraft's start counts at most as the contact's farthest (CloseMaxNm, 120 nm in open
    // sea): a field's sortie starts at its field, 459 nm off here, and counted as there until beyond 469 nm. The flotilla's ships
    // and other aircraft lost, its sortie that came to 30 nm, now 140 nm off, is gone; 125 nm off it isn't yet, but leaving 12
    // minutes in is free, nothing being within 110 nm (a P-3 against fighters 130 nm off). (0.23: the trade of that
    // correction, a raid still inbound from its field counted as gone beyond 130 nm, ended) Only once it came that close
    // (Readback.ClosestNm): one still on its way, 200 or 140 nm off and never nearer, counts from its field. None read (the battle's
    // watch failed), every aircraft's start capped, as before.
    public static void AFieldSortieCountsFromTheContactNotItsField()
    {
        var (sim, plan) = Battle();
        List<BattleUnit> sorties = plan.Units.Where(u => u.SideId == "red" && u.FieldSortie).ToList();
        Assert.True(sorties.Count > 0, "(the enemy's fields send aircraft)");
        double from = sorties.Min(s => plan.Units.Where(u => u.SideId == "blue").Min(o => GeoPoint.DistanceNm(o.Position, s.Position)));
        Assert.True(from > 400 && plan.Engagement.Ranges.CloseMaxNm == 120, $"(they start at their field, {from:0} nm off)");
        var lost = new HashSet<string>(plan.Units.Where(u => u.SideId == "red" && !u.FieldSortie).Select(u => u.Tag));
        var came = sorties.Select(s => s.GroupId).Distinct().ToDictionary(g => g, g => 30.0);
        BattleExit.Readback At(double nm, Dictionary<int, double> closest) =>
            new BattleExit.Readback { Hours = 1, Alive = Alive(plan, nm, lost), Destroyed = lost, ClosestNm = closest, LastFiredHours = new Dictionary<int, double>() };
        Assert.True(BattleExit.EnemyGone(plan, At(140, came)), "its sortie came to 30 nm, 140 nm off now: gone");
        Assert.True(!BattleExit.EnemyGone(plan, At(125, came)), "125 nm off: not yet");
        BattleExit.LeaveVerdict early = BattleExit.Verdict(plan, Read(0.2, Alive(plan, 125, lost), lost));
        Assert.True(early.Free && !early.EnemyGone, $"12 min in, 125 nm off: free, nothing within 110 nm ({early.Nm:0} nm)");
        Assert.True(BattleExit.Settle(plan, Read(0.2, Alive(plan, 125, lost), lost), sim.Catalog).Settled == null, "and left as it is");
        Assert.True(!BattleExit.EnemyGone(plan, At(200, new Dictionary<int, double>())) && !BattleExit.EnemyGone(plan, At(140, new Dictionary<int, double>())),
                    "still inbound, 200 or 140 nm off and never nearer: still there");
        Assert.True(BattleExit.EnemyGone(plan, Alive(plan, 200, lost), lost) && BattleExit.EnemyGone(plan, At(140, null)), "none read: its start capped, gone");
    }

    // (0.23) The same for a campaign aircraft of the enemy's that isn't a field's sortie (a raid 300 nm off as the battle starts),
    // and in coastal waters, where the contact's farthest is 55 nm: gone beyond GoneNm there.
    public static void AnAircraftsStartCountsAtMostAsTheContacts()
    {
        var engagement = new Engagement { Id = 9203, Point = new GeoPoint(26, 125), PlayerSideId = "blue", EnemySideId = "red" };
        GeoPoint ours = engagement.Point;
        var plan = new BattlePlan { Engagement = engagement };
        plan.Units.Add(new BattleUnit { Tag = "ours", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = ours, GroupName = "us" });
        plan.Units.Add(new BattleUnit { Tag = "raid", SideId = "red", UnitIni = "wp_tu-22m2", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(ours, 90, 300),
                                        GroupName = "raid" });
        bool GoneAt(double nm) =>
            BattleExit.EnemyGone(plan, new Dictionary<string, GeoPoint> { ["ours"] = ours, ["raid"] = GeoPoint.Offset(ours, 90, nm) }, new HashSet<string>());
        Assert.True(!plan.Units[1].FieldSortie && GoneAt(140) && !GoneAt(125), "open sea: gone beyond 130 nm, not 310");
        engagement.Ranges = ContactRanges.Coastal;
        Assert.True(GoneAt(115) && !GoneAt(105), "coastal waters: gone beyond 110 nm");
    }

    // Our Knox, and an enemy group (GroupId 7) of two Ludas `nm` east of it doing `intent` (charging once it detects us, `charges`).
    private static BattlePlan Holders(int id, BattleIntent intent, bool charges = false, double nm = 60)
    {
        GeoPoint knox = new GeoPoint(26, 125), ludas = GeoPoint.Offset(knox, 90, nm);
        BattleUnit Luda(string tag, GeoPoint at) =>
            new BattleUnit { Tag = tag, SideId = "red", UnitIni = "plan_dd_luda1", Kind = BattleUnitKind.Ship, Position = at, GroupName = "East Sea", GroupId = 7, Intent = intent, Charges = charges };
        return Plan(id,
            new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = knox, GroupName = "DESRON 15", GroupId = 1,
                             Hull = new Hull { UnitIni = "usn_ff_knox_84", Name = "Knox FF-1052" } },
            Luda("luda1", ludas), Luda("luda2", GeoPoint.Offset(ludas, 0, 2)));
    }

    // What the battle read `minutes` in: each unit where `at` has it (where it started by default), the enemy group's closest
    // approach `closest` (null: not read) and when it last fired, `firedMinutes` in (null: it hasn't); `fireRead` false, its fire
    // not read.
    private static BattleExit.Readback Holding(BattlePlan plan, double minutes, double? closest, double? firedMinutes = null, bool fireRead = true,
                                                Dictionary<string, GeoPoint> at = null) =>
        new BattleExit.Readback
        {
            Hours = minutes / 60, Alive = at ?? plan.Units.ToDictionary(u => u.Tag, u => u.Position),
            ClosestNm = closest is double nm ? new Dictionary<int, double> { [7] = nm } : null,
            LastFiredHours = !fireRead ? null : firedMinutes is double fired ? new Dictionary<int, double> { [7] = fired / 60 } : new Dictionary<int, double>(),
        };

    // (The log's "holding off" list measures from our carrier's wing aloft too, as "enemy gone" does: a group
    // our strike is over is in the fight for both, never in the fight for one and holding off for the other.)
    public static void HoldingOffCountsOurWingAsTheEndDoes()
    {
        BattlePlan plan = Holders(9501, BattleIntent.Hold);
        Assert.True(BattleExit.HoldingOff(plan, Holding(plan, 35, 58)).SequenceEqual(new[] { "East Sea" }), "(holding off, nothing of ours near)");
        BattleUnit holder = plan.Units.First(u => u.SideId != plan.Engagement.PlayerSideId && u.GroupName == "East Sea");
        BattleExit.Readback over = Holding(plan, 35, 58);
        over.OurWing = new List<GeoPoint> { GeoPoint.Offset(holder.Position, 270, 5) };
        Assert.True(!BattleExit.EnemyGone(plan, over) && BattleExit.HoldingOff(plan, over).Count == 0,
                    $"our wing over it: in the fight for both ({string.Join(", ", BattleExit.HoldingOff(plan, over))})");
    }

    // (0.23: only holding groups that haven't fired in 10 minutes count as gone after 30 minutes)
    // An enemy group on station 60 nm from our Knox, never nearer than 58 nm, holding its fire: gone 35 minutes in, though within
    // 110 nm, so the battle can end and the Exit says so; not in the first half hour, nor with nothing read of how near it came or
    // of what it fired (the battle's watch failed). Leaving is free 35 minutes in either way (none within 40 nm), and held in the
    // first half hour either way (within 110 nm): only "gone" changes.
    public static void AHolderThatStaysOffIsGoneAfter30Min()
    {
        var catalog = new FixedCatalog();
        BattlePlan plan = Holders(9501, BattleIntent.Hold);
        Assert.True(BattleExit.EnemyGone(plan, Holding(plan, 35, 58)), "on station 60 nm off, never nearer than 58, no fire: gone 35 min in");
        Assert.True(!BattleExit.EnemyGone(plan, Holding(plan, 25, 58)), "25 min in: still there");
        Assert.True(!BattleExit.EnemyGone(plan, Holding(plan, 35, null)) && !BattleExit.EnemyGone(plan, Holding(plan, 35, 58, fireRead: false)),
                    "its approach or its fire not read: still there");
        Assert.True(BattleExit.HoldingOff(plan, Holding(plan, 35, 58)).SequenceEqual(new[] { "East Sea" }) && BattleExit.HoldingOff(plan, Holding(plan, 25, 58)).Count == 0,
                    "(named for the log)");
        BattleExit.LeaveVerdict late = BattleExit.Verdict(plan, Holding(plan, 35, 58)), lateUnread = BattleExit.Verdict(plan, Holding(plan, 35, null));
        Assert.True(late.Free && late.EnemyGone && Asked(plan, late, null) == "Leave the battle? The enemy is gone: it ends as it is.", Asked(plan, late, null));
        Assert.True(lateUnread.Free && !lateUnread.EnemyGone, "not read: free all the same, none within 40 nm");
        // ((1.0.1 package 5, item 18, "2. Only what's close fights on") 25 min in, 58 nm off and holding its fire: free too now (was held within
        // the first half hour's 110 nm), though not gone.)
        BattleExit.LeaveVerdict early = BattleExit.Verdict(plan, Holding(plan, 25, 58));
        Assert.True(early.Free && !early.EnemyGone, "25 min in, 58 nm off: free, not gone");
        Assert.True(BattleExit.Settle(plan, Holding(plan, 25, 58), catalog).Settled == null && BattleExit.Settle(plan, Holding(plan, 35, 58), catalog).Settled == null,
                    "left as it is either way");
    }

    // Only a group that holds where it is: the same group sent after us (Attack), landing, escorting, in transit or
    // breaking away, or holding on a blockade, a hunt or a port's approaches with its charge not read (it may have
    // charged), 60 nm off and never nearer, isn't gone. One sent after us closing from 100 nm, 80 nm off now, isn't either;
    // a holder there would be.
    public static void OnlyAHolderThatMayNotChargeIsGone()
    {
        foreach (BattleIntent intent in new[] { BattleIntent.Attack, BattleIntent.Land, BattleIntent.Escort, BattleIntent.Transit, BattleIntent.Withdraw })
        {
            BattlePlan other = Holders(9502, intent);
            Assert.True(!BattleExit.EnemyGone(other, Holding(other, 35, 58)), $"{intent}: still there");
        }
        BattlePlan blockade = Holders(9502, BattleIntent.Hold, charges: true);
        Assert.True(!BattleExit.EnemyGone(blockade, Holding(blockade, 35, 58)) && BattleExit.HoldingOff(blockade, Holding(blockade, 35, 58)).Count == 0,
                    "a blockade's, which may charge: still there");
        foreach (var (intent, gone) in new[] { (BattleIntent.Attack, false), (BattleIntent.Hold, true) })
        {
            BattlePlan closing = Holders(9503, intent, nm: 100);
            Dictionary<string, GeoPoint> at = closing.Units.ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(u.Position, 270, 20));
            Assert.True(BattleExit.EnemyGone(closing, Holding(closing, 35, 80, at: at)) == gone, $"{intent} from 100 nm, 80 nm off now: {(gone ? "gone" : "still there")}");
        }
    }

    // (0.23: blockade and hunt groups charge what they detect) A group on a blockade 60 nm off, never nearer than 58, holding
    // its fire, 35 minutes in: until it charges (its trigger read as not fired) it is a holding group, gone, named for the log, and the
    // Exit says the enemy is gone; once it has charged it is still there, as it is with its charge not read. Another group's charge is
    // its own. In the first half hour it is there either way.
    public static void AChargingGroupHoldsOffUntilItCharges()
    {
        BattlePlan blockade = Holders(9506, BattleIntent.Hold, charges: true);
        BattleExit.Readback Charged(double minutes, params int[] groups)
        {
            BattleExit.Readback read = Holding(blockade, minutes, 58);
            read.Charged = new HashSet<int>(groups);
            return read;
        }
        Assert.True(BattleExit.EnemyGone(blockade, Charged(35)) && BattleExit.HoldingOff(blockade, Charged(35)).SequenceEqual(new[] { "East Sea" }),
                    "not charged: holding off, gone");
        BattleExit.LeaveVerdict waiting = BattleExit.Verdict(blockade, Charged(35));
        Assert.True(waiting.Free && waiting.EnemyGone, "(the Exit: the enemy is gone)");
        Assert.True(!BattleExit.EnemyGone(blockade, Charged(35, 7)) && BattleExit.HoldingOff(blockade, Charged(35, 7)).Count == 0 && !BattleExit.Verdict(blockade, Charged(35, 7)).EnemyGone,
                    "charged: still there");
        Assert.True(!BattleExit.EnemyGone(blockade, Holding(blockade, 35, 58)), "its charge not read: still there");
        Assert.True(BattleExit.EnemyGone(blockade, Charged(35, 8)), "another group's charge: gone");
        Assert.True(!BattleExit.EnemyGone(blockade, Charged(25)) && !BattleExit.EnemyGone(blockade, Charged(25, 7)), "25 min in: still there either way");
    }

    // Never within 40 nm: a holder that came to 35 nm and opened to 60 again isn't gone; nor one 38 nm off now though the
    // battle's last read had it no nearer than 58 (where it is counts too: it holds the leave and fights, which a holder gone
    // couldn't). One that fired at us in the last 10 minutes isn't gone, one whose last fire was 15 minutes ago is; another
    // group's fire is its own.
    public static void AHolderThatCameInOrFiredIsStillThere()
    {
        BattlePlan plan = Holders(9504, BattleIntent.Hold);
        Assert.True(!BattleExit.EnemyGone(plan, Holding(plan, 35, 35)), "came to 35 nm, 60 nm off again: still there");
        Dictionary<string, GeoPoint> near = plan.Units.ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(u.Position, 270, 22));
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, Holding(plan, 35, 58, at: near));
        Assert.True(!held.Free && !held.EnemyGone && Fighting(held.Groups).SetEquals(new[] { "knox", "luda1", "luda2" }), $"38 nm off now: held, it fights ({held.Nm:0} nm)");
        Assert.True(!BattleExit.EnemyGone(plan, Holding(plan, 35, 58, firedMinutes: 28)), "fired 7 min ago: still there");
        Assert.True(BattleExit.EnemyGone(plan, Holding(plan, 35, 58, firedMinutes: 20)), "fired 15 min ago: gone");
        BattleExit.Readback another = Holding(plan, 35, 58);
        another.LastFiredHours = new Dictionary<int, double> { [8] = 34.0 / 60 };
        Assert.True(BattleExit.EnemyGone(plan, another), "another group's fire: gone");
    }

    // The free and early verdicts are as they were: over distances and times, with and without the holder's approach
    // and fire read (it came 2 nm nearer than it is), the leave is free, held and fought alike (Settle agreeing); only "gone"
    // changes, after the first half hour for a holder never within 40 nm (it never was, read or not: as far as it started).
    public static void HoldingOffChangesOnlyGone()
    {
        var catalog = new FixedCatalog();
        foreach (double nm in new[] { 30.0, 45, 60, 100, 120 })
        {
            BattlePlan plan = Holders(9505, BattleIntent.Hold, nm: nm);
            foreach (double minutes in new[] { 12.0, 25, 35, 60 })
            {
                BattleExit.Readback read = Holding(plan, minutes, nm - 2), unread = Holding(plan, minutes, null, fireRead: false);
                BattleExit.LeaveVerdict with = BattleExit.Verdict(plan, read), without = BattleExit.Verdict(plan, unread);
                string at = $"{nm:0} nm, {minutes:0} min";
                Assert.True(with.Free == without.Free && with.Groups.Count == without.Groups.Count && with.OursFighting == without.OursFighting, $"{at}: the leave as before");
                Assert.True(with.Free == (BattleExit.Settle(plan, read, catalog).Settled == null), $"{at}: Settle agrees");
                Assert.True(!without.EnemyGone && with.EnemyGone == (minutes >= 30 && nm - 2 > BattleExit.ReachNm), $"{at}: gone {with.EnemyGone}");
            }
        }
    }

    // (0.23) In the first half hour the leave is still held by what is within 110 nm: the enemy 80 nm off; one of its aircraft
    // that isn't a campaign unit 100 nm off, its units 120 nm off and not gone (held as the Exit says; B2b: that aircraft and ours
    // within 110 nm of it fight from 100 nm down to close range, its units don't; B2a fought nothing, and before B2b an
    // auto-resolve with only such aircraft on a side stopped after one band); and shore defences that can reach us (a missile
    // battery 45 nm off, its reach 50 nm), fought from where they are. One out of its reach doesn't.
    public static void TheEarlyLeaveIsHeldWithin110()
    {
        var (sim, plan) = Battle();
        var none = new HashSet<string>();
        // ((1.0.1 package 5, item 18, "2. Only what's close fights on") Free now beyond 40 nm, in the first half hour too.)
        Assert.True(BattleExit.Verdict(plan, Read(0.2, Alive(plan, 80))).Free, "the enemy 80 nm off: free (item 18)");
        List<BattleExit.Airborne> aircraft = Aloft(new[] { GeoPoint.Offset(plan.Units.First(u => u.SideId == "blue").Position, 0, 100) });
        Assert.True(!BattleExit.EnemyGone(plan, Alive(plan, 120), none), "(its units 120 nm off: not gone)");
        // ((Item 18) One of its aircraft 100 nm off: free too now; 30 nm off it holds and fights with ours in reach of it.)
        Assert.True(BattleExit.Verdict(plan, Read(0.2, Alive(plan, 120), enemyAircraft: aircraft)).Free, "one of its aircraft 100 nm off: free (item 18)");
        aircraft = Aloft(new[] { GeoPoint.Offset(plan.Units.First(u => u.SideId == "blue").Position, 0, 30) });
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, Read(0.2, Alive(plan, 120), enemyAircraft: aircraft));
        BattleExit.Result left = BattleExit.Settle(plan, Read(0.2, Alive(plan, 120), enemyAircraft: aircraft), sim.Catalog);
        BattleExit.Group group = held.Groups.SingleOrDefault();
        Assert.True(!held.Free && held.EnemyTag == null && group != null && group.Theirs.Count == 0
                    && left.Settled == $"left after 12 min: {held.OursFighting} of ours fought on" && Touched(left).IsSubsetOf(group.Ours),
                    $"one of its aircraft 30 nm off: held ({held.Nm:0} nm), it fights with ours in reach of it ({left.Settled})");

        var engagement = new Engagement { Id = 9202, Point = new GeoPoint(26, 120), PlayerSideId = "blue", EnemySideId = "red" };
        GeoPoint ours = new GeoPoint(26, 120.4);
        BattlePlan Shore(double nm)
        {
            var shore = new BattlePlan { Engagement = engagement };
            shore.Units.Add(new BattleUnit { Tag = "ours", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = ours, GroupName = "us" });
            shore.Units.Add(new BattleUnit { Tag = "battery", SideId = "red", UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, Position = GeoPoint.Offset(ours, 270, nm), GroupName = "Fuzhou defences" });
            return shore;
        }
        BattlePlan battery = Shore(45);
        Dictionary<string, GeoPoint> at = battery.Units.ToDictionary(u => u.Tag, u => u.Position);
        BattleExit.LeaveVerdict shoreHeld = BattleExit.Verdict(battery, Read(0.1, at));
        Assert.True(!shoreHeld.Free && shoreHeld.Shore && Fighting(BattleExit.Engaged(battery, Read(0.1, at))).SetEquals(new[] { "ours", "battery" }),
                    "a battery 45 nm off, its reach 50: held, the two in reach");
        // (Defences ashore are always known, AutoResolve.Known: their distance is told.)
        string settled = BattleExit.Settle(battery, Read(0.1, at), new FixedCatalog()).Settled;
        Assert.True(settled == "left after 6 min: 1 of ours fought on from 45 nm", $"and settled: {settled}");
        BattlePlan outOfReach = Shore(60);
        Assert.True(BattleExit.Verdict(outOfReach, Read(0.1, outOfReach.Units.ToDictionary(u => u.Tag, u => u.Position))).Free, "60 nm off, out of its reach: free");
    }

    // (0.23: a beach battle's objective, troops and tanks that can hurt nothing, sat out every held leave; before,
    // the rest auto-resolved them with everything else) At the beach (Landing.Beach) the target's own land units are what the
    // battle is for, as EnemyGone counts them: held by a battery 45 nm off, its troops 10 nm from our ship fight on with it;
    // another place's troops, or the same away from a beach, don't. (B2a) Its troops alone don't hold the leave.
    public static void AtTheBeachItsObjectiveFightsOn()
    {
        var engagement = new Engagement { Id = 9204, Point = new GeoPoint(26, 120), PlayerSideId = "blue", EnemySideId = "red",
                                          Landing = new Landing { BaseId = "fuzhou", AttackerSideId = "blue", Approach = true, Beach = true } };
        GeoPoint ours = new GeoPoint(26, 120.4);
        var plan = new BattlePlan { Engagement = engagement };
        BattleUnit Land(string tag, string unitIni, double bearing, double nm, bool objective) =>
            new BattleUnit { Tag = tag, SideId = "red", UnitIni = unitIni, Kind = BattleUnitKind.Land, Position = GeoPoint.Offset(ours, bearing, nm),
                             GroupName = "Fuzhou defences", Objective = objective };
        plan.Units.Add(new BattleUnit { Tag = "ours", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = ours, GroupName = "us" });
        plan.Units.Add(Land("battery", "pla_hy-2_launcher", 270, 45, true));
        plan.Units.Add(Land("troops", "pla_lt_type_63", 270, 10, true));
        plan.Units.Add(Land("elsewhere", "pla_lt_type_63", 0, 10, false));
        Dictionary<string, GeoPoint> at = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        Assert.True(!BattleExit.Verdict(plan, Read(1, at)).Free, "(held by the battery)");
        List<BattleExit.Group> groups = BattleExit.Engaged(plan, Read(1, at));
        // (B2a-2: the troops, holding nothing, set the band at 12 nm, and the frigate's guns reached the battery 45 nm
        // off.) The band is that of what holds: the battery's, at 40 nm.
        Assert.True(groups.Count == 1 && Fighting(groups).SetEquals(new[] { "ours", "battery", "troops" }) && groups[0].FirstBand == 1
                    && groups[0].EnemyTag == "battery" && System.Math.Abs(groups[0].Nm - 45) < 0.01,
                    $"the objective's troops fight on, from the battery's band; another place's don't: {string.Join(", ", Fighting(groups))} (band {groups.FirstOrDefault()?.FirstBand})");
        Assert.True(BattleExit.Settle(plan, Read(1, at), new FixedCatalog()).Settled != null, "(settled)");
        var gone = new HashSet<string> { "battery" };
        Dictionary<string, GeoPoint> troopsOnly = at.Where(a => a.Key != "battery").ToDictionary(a => a.Key, a => a.Value);
        Assert.True(BattleExit.Verdict(plan, Read(1, troopsOnly, gone)).Free && BattleExit.Engaged(plan, Read(1, troopsOnly, gone)).Count == 0,
                    "the battery sunk: the troops alone hold nothing");
        engagement.Landing.Beach = false;
        Assert.True(Fighting(BattleExit.Engaged(plan, Read(1, at))).SetEquals(new[] { "ours", "battery" }), "away from a beach, troops that can hurt nothing sit out");
    }

    // (0.23, B2a-2: a missile battery 45 nm off held the leave, then fought its round in the long band, 100 nm, where
    // its 50 nm missiles can't fire: nothing happened) A pair held by a land unit's reach fights in no band farther out than that
    // reach: the battery 45 nm from our frigate at 40 nm, and fires; a gun battery 13 nm off (its reach 14) at 12 nm, not 40, and
    // fires. In the first half hour the battery's group fights from 40 nm down, three bands.
    // ((0.26, auto-resolve step 3, report 3) The battery fires the missiles its file carries (WeaponExchange.BatteryMissiles; the test
    // catalogue's file for any unit: "ssm"), no longer "ground-ssm", made from its rating.)
    public static void ShoreDefencesFightWhereTheyCanFire()
    {
        GeoPoint knox = new GeoPoint(26, 120.4);
        // ((0.26, auto-resolve step 6) The gun battery's band the 12 nm one, the fourth of five.)
        foreach (var (unitIni, nm, band, ammo) in new[] { ("pla_hy-2_launcher", 45.0, 1, "ssm"), ("usa_spa_m110a1", 13.0, 3, "ground-gun") })
        {
            BattlePlan plan = Plan(9209,
                new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = knox, GroupName = "DESRON 15" },
                new BattleUnit { Tag = "shore", SideId = "red", UnitIni = unitIni, Kind = BattleUnitKind.Land, Position = GeoPoint.Offset(knox, 270, nm),
                                 GroupName = "Fuzhou defences" });
            Dictionary<string, GeoPoint> at = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
            List<BattleExit.Group> groups = BattleExit.Engaged(plan, Read(1, at));
            Assert.True(groups.Count == 1 && groups[0].FirstBand == band && groups[0].Bands == 1 && BattleExit.BandOf(nm) == band - 1,
                        $"{unitIni} {nm:0} nm off: one round at {WeaponExchange.BandNm[band]:0} nm (band {groups.FirstOrDefault()?.FirstBand})");
            BattleExit.Result result = BattleExit.Settle(plan, Read(1, at), new FixedCatalog());
            Assert.True(result.Fired.TryGetValue("shore", out Dictionary<string, int> rounds) && rounds.TryGetValue(ammo, out int n) && n > 0,
                        $"{unitIni} fired ({string.Join(", ", result.Fired.Select(f => $"{f.Key}: {string.Join("/", f.Value.Select(a => $"{a.Key} {a.Value}"))}"))})");
            Assert.True(result.Settled == $"withdrew under fire: 1 of ours fought one round at {nm:0} nm", result.Settled);
        }
        BattlePlan early = Plan(9209,
            new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = knox, GroupName = "DESRON 15" },
            new BattleUnit { Tag = "shore", SideId = "red", UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, Position = GeoPoint.Offset(knox, 270, 45),
                             GroupName = "Fuzhou defences" });
        BattleExit.Group first = BattleExit.Engaged(early, Read(0.1, early.Units.ToDictionary(u => u.Tag, u => u.Position))).Single();
        // ((0.26, step 6) From 40 nm down, four bands now: 40, 25, 12, 3.)
        Assert.True(first.FirstBand == 1 && first.Bands == 4, $"early: from 40 nm down (band {first.FirstBand}, {first.Bands} bands)");
    }

    // (0.23, B2a-2) Our own land units pair only with what they can reach, within R: our Nike Hercules site (its reach 70
    // nm, at aircraft) with an enemy ship 10 nm off and a Tu-95 60 nm off, an hour in: free, no group, the nearest pair counted the
    // Tu-95's 60 nm (the ship it can't hurt isn't "within 40 nm" of it). The Tu-95 30 nm off: those two fight, the ship sits out. Our
    // gun battery (its reach 14 nm, at ships) 20 nm from that ship pairs with nothing; 10 nm from it, the two are a group of their own.
    public static void OurLandUnitsPairOnlyInTheirReach()
    {
        GeoPoint nike = new GeoPoint(26, 120.4);
        BattlePlan plan = Plan(9210,
            new BattleUnit { Tag = "nike", SideId = "blue", UnitIni = "usa_sam_site_nike_hercules", Kind = BattleUnitKind.Land, Position = nike, GroupName = "Taipei defences" },
            new BattleUnit { Tag = "guns", SideId = "blue", UnitIni = "usa_spa_m110a1", Kind = BattleUnitKind.Land, Position = GeoPoint.Offset(nike, 90, 30), GroupName = "Taipei defences" },
            new BattleUnit { Tag = "bear", SideId = "red", UnitIni = "sov_tu-95rt", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(nike, 0, 60), GroupName = "Bear 1" },
            new BattleUnit { Tag = "luda", SideId = "red", UnitIni = "plan_dd_luda1", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(nike, 90, 10), GroupName = "East Sea" });
        Dictionary<string, GeoPoint> at = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        BattleExit.LeaveVerdict free = BattleExit.Verdict(plan, Read(1, at));
        Assert.True(free.Free && free.Groups.Count == 0 && System.Math.Abs(free.Nm.Value - 60) < 0.01 && free.EnemyTag == "bear" && free.OurTag == "nike",
                    $"free, nothing in reach of each other: nearest {free.Nm:0} nm ({free.OurTag}, {free.EnemyTag}), {free.Groups.Count} groups");
        at["bear"] = GeoPoint.Offset(nike, 0, 30);
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, Read(1, at));
        Assert.True(!held.Free && held.Groups.Count == 1 && Fighting(held.Groups).SetEquals(new[] { "nike", "bear" }) && held.Groups[0].FirstBand == 1,
                    $"the Tu-95 30 nm off: those two, from 40 nm ({string.Join(", ", Fighting(held.Groups))})");
        at["luda"] = GeoPoint.Offset(nike, 90, 40);
        List<BattleExit.Group> groups = BattleExit.Verdict(plan, Read(1, at)).Groups;
        Assert.True(groups.Count == 2 && groups[1].Ours.SequenceEqual(new[] { "guns" }) && groups[1].Theirs.SequenceEqual(new[] { "luda" }) && groups[1].FirstBand == WeaponExchange.Band(12),
                    $"the ship 10 nm from our guns: a group of their own ({string.Join(" / ", groups.Select(g => string.Join(", ", g.Tags)))})");
    }

    // ((1.0.1 package 5, item 18: only what's close fights on; a P-3C far out sank a flotilla with Harpoons after the player had
    // left) Our frigate, an enemy P-3C 90 nm off with Harpoons, an enemy destroyer 30 nm off, left in the first half hour: only the destroyer
    // fights on; the P-3C leaves with the battle. Once the P-3C's group has fired at us within FiredLatelyHours (its missiles in flight at
    // ours), it fights on too. The Exit's question says the rule.
    public static void OnlyWhatIsCloseFightsOn()
    {
        var ours = new GeoPoint(26, 125);
        BattlePlan plan = Plan(181,
            new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = ours, GroupName = "DESRON 15", GroupId = 1 },
            new BattleUnit { Tag = "p3", SideId = "red", UnitIni = "usn_p-3c", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(ours, 0, 90), GroupName = "Patrol", GroupId = 2 },
            new BattleUnit { Tag = "luda", SideId = "red", UnitIni = "plan_dd_luda1", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(ours, 90, 30), GroupName = "East Sea", GroupId = 3 });
        var alive = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        HashSet<string> fighting = Fighting(BattleExit.Engaged(plan, Read(0.25, alive)));
        Assert.True(fighting.Contains("luda") && fighting.Contains("knox") && !fighting.Contains("p3"), $"the destroyer at 30 nm fights on, the P-3C at 90 nm leaves: {string.Join(", ", fighting)}");
        BattleExit.Readback attacked = Read(1, alive);
        attacked.LastFiredHours = new Dictionary<int, double> { [2] = 0.95 };
        fighting = Fighting(BattleExit.Engaged(plan, attacked));
        Assert.True(fighting.Contains("p3"), $"its missiles in flight at us: it fights on ({string.Join(", ", fighting)})");
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(1, alive));
        string asked = Asked(plan, verdict, true);
        Assert.True(asked.Contains($"Only enemy units within {BattleExit.ReachNm:0} nm of yours or already attacking them fight on"), asked);
    }

    // ((1.0.1 package 5, item 16: warn) The Exit's question names the enemy's weapons in flight at our units, which
    // the leave plays out: two torpedoes at our first ship ("2 torpedoes are running at <it>: they will be played out"), with a missile at another
    // ("... and 1 more at other units"); none at ours (one at the enemy's own, or none): no line.
    public static void TheExitWarnsOfWeaponsInFlight()
    {
        var (sim, plan) = Battle();
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(2, Alive(plan, 60)));
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue" && u.Hull != null).ToList();
        string first = ExitQuestion.OurName(ours[0], sim.Catalog);
        var atUs = new List<(string, string)> { ("torp", ours[0].Tag), ("torp", ours[0].Tag) };
        string asked = ExitQuestion.Text(plan, verdict, sim.Catalog, _ => true, canGoBack: true, atUs);
        Assert.True(asked.Split('\n').All(l => l.Length <= ExitQuestion.LineChars) && asked.Replace("\n", " ").Contains($"2 torpedoes are running at {first}: they will be played out."), asked);
        if (ours.Count > 1)
        {
            atUs.Add(("ssm", ours[1].Tag));
            string more = ExitQuestion.Text(plan, verdict, sim.Catalog, _ => true, canGoBack: true, atUs).Replace("\n", " ");
            Assert.True(more.Contains($"2 torpedoes are running at {first} and 1 more at other units: they will be played out."), more);
        }
        string enemy = plan.Units.First(u => u.SideId == "red").Tag;
        string none = ExitQuestion.Text(plan, verdict, sim.Catalog, _ => true, canGoBack: true, new List<(string, string)> { ("ssm", enemy) });
        Assert.True(!none.Contains("played out") && ExitQuestion.Text(plan, verdict, sim.Catalog, _ => true, canGoBack: true) == ExitQuestion.Text(plan, verdict, sim.Catalog, _ => true, true, null), "none at ours: no line");
    }

    // --- 0.23: the Exit names our unit held there; only aircraft in flight hold the end of a battle --------------------------

    // The Exit's question (ExitQuestion.Text, `contact`: the player's on the enemy unit) as one line, each of its lines checked to
    // fit its box.
    private static string Asked(BattlePlan plan, BattleExit.LeaveVerdict verdict, bool? contact, bool canGoBack = true)
    {
        string text = ExitQuestion.Text(plan, verdict, new FixedCatalog(), _ => contact, canGoBack);
        Assert.True(text.Split('\n').All(l => l.Length <= ExitQuestion.LineChars), $"lines of at most {ExitQuestion.LineChars} characters:\n{text}");
        return text.Replace('\n', ' ');
    }

    // A plan of ours and the enemy's units, at engagement `id`.
    private static BattlePlan Plan(int id, params BattleUnit[] units)
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = id, Point = new GeoPoint(26, 120), PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.AddRange(units);
        return plan;
    }

    // (0.23, players asked what holds the exit; only our unit named) The Exit names our unit held there
    // whatever holds it: an enemy unit we hold no contact on, an unidentified contact, one of its aircraft that isn't a campaign
    // unit (0.22.1 said "within 40 nm of our forces" for each). An identified enemy by its name and range, as in 0.22.1; our
    // aircraft by type and flight, as the report lists them.
    public static void TheExitNamesOurUnitHeldThere()
    {
        var (_, plan) = Battle();
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(1, Alive(plan, 25)));
        Assert.True(!verdict.Free && verdict.EnemyTag != null && verdict.OurTag != null, "(held by an enemy unit 25 nm off)");
        string ours = ExitQuestion.OurName(plan.Units.First(u => u.Tag == verdict.OurTag), new FixedCatalog());
        string enemy = ExitQuestion.EnemyName(plan.Units.First(u => u.Tag == verdict.EnemyTag), new FixedCatalog());
        string unseen = Asked(plan, verdict, null), unidentified = Asked(plan, verdict, false), identified = Asked(plan, verdict, true);
        Assert.True(unseen.Contains($": an enemy unit within 40 nm of {ours}. ") && !unseen.Contains("our forces"), unseen);
        Assert.True(unidentified.Contains($": an unidentified contact within 40 nm of {ours}. "), unidentified);
        Assert.True(identified.Contains($": {enemy} {verdict.Nm:0} nm from {ours}. "), identified);
        Assert.True(unseen.StartsWith("Leaving now auto-resolves the rest of the battle: ")
                    && unseen.EndsWith(". Only enemy units within 40 nm of yours or already attacking them fight on; the rest leave with the battle. Cancel, then Back, to fight on."), unseen);
        Assert.True(!Asked(plan, verdict, null, canGoBack: false).Contains("Cancel"), "no Back to go to: none offered");

        BattlePlan air = Plan(9205,
            new BattleUnit { Tag = "p3", SideId = "blue", UnitIni = "usn_p-3c", Kind = BattleUnitKind.Aircraft, Position = new GeoPoint(26, 125), GroupName = "Pelican 1" },
            new BattleUnit { Tag = "kiev", SideId = "red", UnitIni = "sov_cvhg_kiev", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(new GeoPoint(26, 125), 90, 150),
                             GroupName = "Kiev group" });
        BattleExit.LeaveVerdict byAir = BattleExit.Verdict(air, Read(1, air.Units.ToDictionary(u => u.Tag, u => u.Position),
                                                                     enemyAircraft: Aloft(new[] { GeoPoint.Offset(new GeoPoint(26, 125), 0, 20) }, carrierTag: "kiev")));
        string asked = Asked(air, byAir, null);
        Assert.True(!byAir.Free && byAir.EnemyTag == null && asked.Contains(": enemy aircraft within 40 nm of usn_p-3c (Pelican 1). "), asked);
        Assert.True(ExitQuestion.OurName(new BattleUnit { UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, GroupName = "DESRON 15", Hull = new Hull { Name = "Knox FF-1052" } },
                                         new FixedCatalog()) == "Knox FF-1052", "a ship by its name");
    }

    // ((Rework G8) A SEAL insertion is always left freely, even held by an enemy 25 nm off: its Exit says how it stands, the team
    // away, the run in blown, or neither yet (the order then stays open). Never the auto-resolve line.)
    public static void AnInsertionsExitSaysHowItStands()
    {
        var (_, plan) = Battle();
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, Read(1, Alive(plan, 25)));
        Assert.True(!held.Free, "(held by an enemy unit 25 nm off)");
        var job = new Insertion { OrderId = 1, BaseId = "korsakov" };
        plan.Engagement.Insertion = job;
        string waiting = Asked(plan, held, true);
        Assert.True(waiting == "Leave the battle? It ends as it is. If the team has not gone, the order stays open.", waiting);
        job.Blown = true;
        string blown = Asked(plan, held, true);
        Assert.True(blown == "Leave the battle? The run in is blown: the order has failed.", blown);
        job.TeamAway = true;
        string away = Asked(plan, held, true);
        Assert.True(away == "Leave the battle? The team is away: it ends as it is.", $"the team away first, a detection after it changes nothing: {away}");
        // ((1.0.1 seal) The raft still on its way in, or lost: leaving fails the insertion, and the Exit says so.)
        job.RaftUnderway = true;
        string underway = Asked(plan, held, true);
        Assert.True(underway == "Leave the battle? The team's raft is still on its way in: leaving now fails the insertion.", underway);
        job.RaftUnderway = false;
        job.TeamLost = true;
        string lost = Asked(plan, held, true);
        Assert.True(lost == "Leave the battle? The team's raft was lost before the beach: the order has failed.", lost);
    }

    // (0.23) In the first half hour, held by what is within 110 nm: the Exit says so, with the minutes left, our unit named, and the
    // rule both ways. Free, it says why: nothing within 110 nm in the first half hour, 40 nm after (it said 40 nm in both).
    public static void TheEarlyExitSaysWhatIsWithin110()
    {
        var (_, plan) = Battle();
        // ((1.0.1 package 5, item 18: only what's close fights on) The first half hour no longer holds the leave by 110 nm: 80 nm off
        // 12 min in, free, the Exit says no enemy within 40 nm.)
        string early = Asked(plan, BattleExit.Verdict(plan, Read(0.2, Alive(plan, 80))), false);
        Assert.True(early == "Leave the battle? No enemy within 40 nm: it ends as it is.", early);
        string free = Asked(plan, BattleExit.Verdict(plan, Read(0.2, Alive(plan, 150))), null);
        Assert.True(free == "Leave the battle? No enemy within 40 nm: it ends as it is.", free);
        string later = Asked(plan, BattleExit.Verdict(plan, Read(1, Alive(plan, 60))), null);
        Assert.True(later == "Leave the battle? No enemy within 40 nm: it ends as it is.", later);
        var all = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        string gone = Asked(plan, BattleExit.Verdict(plan, Read(0.2, Alive(plan, 60, all), all)), null);
        Assert.True(gone == "Leave the battle? The enemy is gone: it ends as it is.", gone);
    }

    // (0.23) Held by shore defences, the Exit names the unit of ours they can reach, not merely our nearest: a missile battery (its
    // reach 50 nm, at ships) 48 nm from our frigate, our P-3 45 nm from it and out of its reach.
    public static void ShoreDefencesNameTheUnitTheyReach()
    {
        GeoPoint battery = new GeoPoint(26, 119.6);
        BattlePlan plan = Plan(9206,
            new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(battery, 90, 48),
                             GroupName = "DESRON 15", Hull = new Hull { UnitIni = "usn_ff_knox_84", Name = "Knox FF-1052" } },
            new BattleUnit { Tag = "p3", SideId = "blue", UnitIni = "usn_p-3c", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(battery, 0, 45), GroupName = "Pelican 1" },
            new BattleUnit { Tag = "battery", SideId = "red", UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, Position = battery, GroupName = "Fuzhou defences" });
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Read(1, plan.Units.ToDictionary(u => u.Tag, u => u.Position)));
        Assert.True(!verdict.Free && verdict.Shore && verdict.OurTag == "p3" && verdict.ShoreTag == "knox",
                    $"(held by the battery: our nearest {verdict.OurTag}, the one it reaches {verdict.ShoreTag})");
        string asked = Asked(plan, verdict, null);
        // ((1.0.1 package 5, item 18) The rule as it is now.)
        Assert.True(asked.Contains(": enemy shore defences can still reach Knox FF-1052. Only enemy units within 40 nm of yours or already attacking them fight on, with shore defences that can reach you; the rest leave with the battle. "), asked);
    }

    // (0.23, the audit: since 0.22.1 a Kiev flies its Yak-38s, and those parked or arming on its deck counted too; now only
    // flying ones, at 110 nm) The enemy's aircraft that aren't campaign units count only in flight, never helicopters. In
    // flight they hold "No enemy forces remain" within 110 nm of one of ours (40 nm only for leaving); not with none of ours
    // positioned.
    public static void OnlyAircraftInFlightHoldTheEndOfABattle()
    {
        Assert.True(BattleExit.AircraftCounts(inFlight: true, helicopter: false), "in flight: counts");
        Assert.True(!BattleExit.AircraftCounts(inFlight: false, helicopter: false), "parked, arming or landed: doesn't");
        Assert.True(!BattleExit.AircraftCounts(inFlight: true, helicopter: true), "a helicopter: doesn't (0.22.1)");
        GeoPoint ours = new GeoPoint(26, 125);
        BattlePlan plan = Plan(9207,
            new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = ours, GroupName = "DESRON 15" },
            new BattleUnit { Tag = "kiev", SideId = "red", UnitIni = "sov_cvhg_kiev", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(ours, 90, 100), GroupName = "Kiev group" });
        Dictionary<string, GeoPoint> at = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        at["kiev"] = GeoPoint.Offset(ours, 90, 200);
        bool About(double nm) => BattleExit.AircraftAbout(plan, at, new List<GeoPoint> { GeoPoint.Offset(ours, 0, nm) });
        Assert.True(BattleExit.EnemyGone(plan, at, new HashSet<string>()), "(its ships drawn off to 200 nm: gone)");
        Assert.True(About(30) && About(100) && !About(115), "its aircraft in flight within 110 nm of ours hold it, beyond don't");
        at.Remove("knox");
        Assert.True(!About(30), "none of ours positioned: nothing to hold");
    }

    // --- 0.23: enemy carrier aircraft in reach fight as themselves (the audit's B2b) ----------------------------------------

    // The fixed catalogue with a wing of 12 Yak-38s on the Kiev class (a CVS: the Minsk Group's) and a flight deck magazine of
    // 20,000 points, a bomb costing 100 of them; (B2b) the Yak-38 strikes ships with two bombs (a Strike loadout).
    private sealed class KievCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        public static readonly Dictionary<string, string> Lines = new Dictionary<string, string> { ["sov_yak-38"] = "Squadron1,12" };

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            if (unitIni == "sov_yak-38")
                spec.Loadouts.Add(new LoadoutSpec { Name = "Strike", ReadyUpMinutes = 30, CoolDownMinutes = 120, RangeFactor = 1, Weapons = { ["bomb"] = 2 }, FuelKg = 2000 });
            return spec;
        }

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            if (unitIni == "wp_takr_kiev")
            {
                spec.Roles.Add("CVS");
                spec.WingLines[""] = new Dictionary<string, string>(Lines);
                spec.AirGroup = AirWings.Counts(Lines);
                spec.Deck = new DeckMagazine { Points = 20000 };
            }
            return spec;
        }

        public WeaponSpec Weapon(string ammo)
        {
            WeaponSpec weapon = _fixed.Weapon(ammo);
            if (ammo == "bomb")
                weapon.AmmoPoints = 100;
            return weapon;
        }

        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // The Minsk Group (KievCatalog's wing) against DESRON 15 about MinskPoint, a battle of its own `id`: ours 3 nm apart eastward
    // from it ("ours-0" on it), the Minsk ("minsk") `minskNm` west of it and its escorts 3 nm apart beyond.
    private static readonly GeoPoint MinskPoint = new GeoPoint(38, 133);

    private static (CampaignSim Sim, KievCatalog Catalog, TaskForce Desron, Hull Carrier, System.Func<int, BattlePlan> Plan) MinskBattle(double minskNm = 150)
    {
        var catalog = new KievCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        TaskForce minsk = sim.State.TaskForces.First(t => t.Name == "Minsk Group"), desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Hull carrier = minsk.Ships.First(s => s.UnitIni == "wp_takr_kiev");
        BattlePlan Plan(int id)
        {
            var plan = new BattlePlan { Engagement = new Engagement { Id = id, Point = MinskPoint, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
            int n = 0;
            foreach (Hull ship in desron.Ships)
                plan.Units.Add(new BattleUnit { Tag = $"ours-{n}", SideId = "blue", UnitIni = ship.UnitIni, Kind = BattleUnitKind.Ship, TaskForce = desron, Hull = ship,
                                                GroupName = desron.Name, Position = GeoPoint.Offset(MinskPoint, 90, 3 * n++) });
            int j = 0;
            foreach (Hull ship in minsk.Ships.OrderBy(s => s != carrier))
                plan.Units.Add(new BattleUnit { Tag = ship == carrier ? "minsk" : $"escort-{j}", SideId = "red", UnitIni = ship.UnitIni, Kind = BattleUnitKind.Ship,
                                                TaskForce = minsk, Hull = ship, GroupName = minsk.Name, Position = GeoPoint.Offset(MinskPoint, 270, minskNm + 3 * j++) });
            return plan;
        }
        return (sim, catalog, desron, carrier, Plan);
    }

    // Four Yak-38s of the Minsk in flight, `nm` to `nm` + 3 west of `at` (MinskPoint by default), two bombs each.
    private static List<BattleExit.Airborne> MinskFour(double nm, GeoPoint? at = null) =>
        Aloft(Enumerable.Range(0, 4).Select(i => GeoPoint.Offset(at ?? MinskPoint, 270, nm + i)), new Dictionary<string, int> { ["bomb"] = 2 }, "minsk");

    // An hour in (or `hours`), every unit where the plan has it but those `destroyed`, these aircraft in flight.
    private static BattleExit.Readback Left(BattlePlan plan, List<BattleExit.Airborne> aircraft, ICollection<string> destroyed = null, double hours = 1) =>
        Read(hours, plan.Units.Where(u => destroyed?.Contains(u.Tag) != true).ToDictionary(u => u.Tag, u => u.Position), destroyed, aircraft);

    // (0.23, the audit's B2b: enemy carrier aircraft in reach fight as themselves) The Minsk 150 nm
    // off and four of its Yak-38s 20 nm from DESRON 15, two bombs each, an hour in: they hold the leave, and only those four fight our
    // ships, one round (30 min), as the Minsk's aircraft: those shot down come off its wing and what they drop off its magazine
    // (Battles.Apply), while the Minsk and its escorts neither fire nor are hit (before 0.23 every unit of both sides fought; B2a
    // held the leave by them and fought nothing). The Minsk's aircraft on its deck aren't read (not in flight: AircraftCounts):
    // without the four, the leave is free.
    public static void AirWingStrikeInReachFightsAsItself()
    {
        var (sim, catalog, desron, carrier, Plan) = MinskBattle();
        ShipSpec spec = catalog.Ship(carrier.UnitIni);
        Assert.True(CarrierWings.Tracked(spec, carrier) && CarrierWings.Aboard(spec, carrier).Single() == ("sov_yak-38", 12), "(the Minsk's wing of 12 Yak-38s, kept)");
        List<BattleExit.Airborne> four = MinskFour(20);

        var red = new HashSet<string>(Plan(9301).Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(Plan(9301), Left(Plan(9301), four));
        BattleExit.Group group = verdict.Groups.SingleOrDefault();
        Assert.True(!verdict.Free && group != null && group.Ours.Count == desron.Ships.Count && group.Theirs.Count == 0 && group.Aircraft.SequenceEqual(four)
                    && group.FirstBand == WeaponExchange.Band(25) && group.Bands == 1, $"held by the four, who fight our ships one round from 25 nm (20 nm off: the 25 nm band since 0.26), the Minsk out of it ({verdict.Groups.Count} groups)");

        // Over 20 battles: never the Minsk or its escorts, only the four of its wing lost; some shot down, some bombs dropped.
        int shotDown = 0, drawn = 0;
        BattlePlan lossy = null;
        BattleExit.Result lost = null;
        for (int id = 9301; id < 9321; id++)
        {
            BattlePlan plan = Plan(id);
            BattleExit.Result result = BattleExit.Settle(plan, Left(plan, four), catalog);
            Assert.True(!Touched(result).Overlaps(red) && System.Math.Abs(result.Hours - 1.5) < 1e-9,
                        $"battle {id}: the Minsk and its escorts 150 nm off untouched, one round ({result.Hours:0.00} h)");
            Assert.True(result.AirWingLost.Count <= 4 && result.AirWingLost.All(l => l == ("red", "minsk", "sov_yak-38")) && result.WingUsed.Keys.All(k => k == "minsk"),
                        $"battle {id}: only the four, the Minsk's ({string.Join(", ", result.AirWingLost)})");
            Assert.True(result.TheirsLost.Aircraft == result.AirWingLost.Count && result.TheirsLost.Ships == 0 && result.OursLost.Ships == result.Destroyed.Count,
                        $"battle {id}: the Yak-38s shot down told as the enemy's losses (ours {result.OursLost}, the enemy {result.TheirsLost})");
            shotDown += result.AirWingLost.Count;
            drawn += result.WingUsed.TryGetValue("minsk", out WingDraw used) ? (int)used.Points : 0;
            if (lost == null && result.AirWingLost.Count > 0)
                (lossy, lost) = (plan, result);
        }
        Assert.True(shotDown > 0 && drawn > 0 && lost != null, $"our ships shot some down ({shotDown}), and their bombs came off the Minsk's magazine ({drawn} points)");

        // Left: the losses come off its wing; (0.23: like the report, per side) the message tells each side's as the report
        // lists them.
        BattleExit.Result told = BattleExit.Leave(sim, lossy, Left(lossy, four));
        int left = CarrierWings.Aboard(spec, carrier).Single().Count;
        Assert.True(left == 12 - lost.AirWingLost.Count && CarrierWings.PointsOf(spec, carrier) < 20000, $"{lost.AirWingLost.Count} lost: {left} Yak-38s left aboard, its magazine drawn");
        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.Sides["red"].Lost.Count == told.TheirsLost.Count && told.TheirsLost.Aircraft == lost.AirWingLost.Count
                    && report.Sides["blue"].Lost.Count == told.OursLost.Count,
                    $"as the report: the enemy {told.TheirsLost} ({string.Join(", ", report.Sides["red"].Lost)}), ours {told.OursLost} ({report.Sides["blue"].Lost.Count})");
        Assert.True(sim.State.Messages.Any(m => m.Text == $"We {told.Settled}; we lost {told.OursLost}, the enemy {told.TheirsLost}."),
                    $"told so: {BattleExit.Told(told)}");

        // Its aircraft on its deck aren't in flight: not read, and without the four nothing holds the leave.
        Assert.True(!BattleExit.AircraftCounts(inFlight: false, helicopter: false), "on its deck: not counted");
        BattlePlan quiet = Plan(9330);
        Assert.True(BattleExit.Verdict(quiet, Left(quiet, null)).Free && BattleExit.Settle(quiet, Left(quiet, null), catalog).Settled == null,
                    "the Minsk 150 nm off, nothing of it in flight: free, nothing fought");
    }

    // (B2b) The four as above, the Minsk sunk (Readback.Destroyed): they fight as with it afloat, but nothing of them
    // is kept (no wing to take their losses, nor magazine their bombs). (0.23: like the report, per side) Those shot down
    // are told with the Minsk, as the report counts them: not again (they were "1 more unit lost" each, as of a carrier afloat;
    // the report doesn't list them). Ours lost are told as with it afloat.
    public static void AStrikeOfASunkCarrierStillFights()
    {
        var (sim, catalog, _, _, Plan) = MinskBattle();
        List<BattleExit.Airborne> four = MinskFour(20);
        var sunk = new HashSet<string> { "minsk" };
        int shotDown = 0, lossy = 0;
        for (int id = 9301; id < 9321; id++)
        {
            BattleExit.Result afloat = BattleExit.Settle(Plan(id), Left(Plan(id), four), catalog);
            BattleExit.Result lost = BattleExit.Settle(Plan(id), Left(Plan(id), four, sunk), catalog);
            Assert.True(lost.Settled == afloat.Settled && lost.Destroyed.SetEquals(afloat.Destroyed.Concat(sunk)),
                        $"battle {id}: they fight as with the Minsk afloat ({lost.Settled})");
            Assert.True(lost.AirWingLost.Count == 0 && lost.WingUsed.Count == 0, $"battle {id}: nothing kept ({lost.AirWingLost.Count} lost, {lost.WingUsed.Count} drawn on)");
            Assert.True(lost.TheirsLost.Count == 0 && lost.OursLost.ToString() == afloat.OursLost.ToString() && afloat.TheirsLost.Aircraft == afloat.AirWingLost.Count,
                        $"battle {id}: those shot down told with the Minsk (the enemy {lost.TheirsLost}; {afloat.TheirsLost} with it afloat), ours as afloat ({lost.OursLost})");
            shotDown += afloat.AirWingLost.Count;
            if (lossy == 0 && afloat.AirWingLost.Count > 0)
                lossy = id;
        }
        Assert.True(shotDown > 0, $"(some shot down: {shotDown})");

        // Left so: the report lists the Minsk alone of the enemy's (sunk in the battle played), and the message none more.
        BattleExit.Result told = BattleExit.Leave(sim, Plan(lossy), Left(Plan(lossy), four, sunk));
        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.Sides["red"].Lost.Count == 1 && report.Sides["blue"].Lost.Count == told.OursLost.Count
                    && sim.State.Messages.Any(m => m.Text == $"We {told.Settled}; we lost {told.OursLost}, the enemy none."
                                                   || told.OursLost.Count == 0 && m.Text == $"We {told.Settled}, with no further losses."),
                    $"the report: the enemy {string.Join(", ", report.Sides["red"].Lost)}; told: {BattleExit.Told(told)}");
    }

    // (B2b) The Minsk in reach of ours too (35 nm off), its four Yak-38s 2 nm from our ships, left in the first half hour
    // (12 min): its wing aloft stands for them (a quarter of its 12, AirWingShare), so they don't fight as themselves as well, nor
    // set the band (they had the group fight at close range, our guns reaching the Minsk 35 nm off). Nor with them 2 nm from a ship
    // of ours 100 nm off: that ship leaves as it is, rather than fight them while its wing fights the others. (0.23: only on
    // an early leave) An hour in, no wing flies (it stood for them, so they never fought): the four fight as themselves, in the
    // Minsk's group without setting its band (one round at 35 nm), and by the ship of ours 100 nm off, with it.
    public static void AStrikeWithItsCarrierInReachIsItsWing()
    {
        var (_, catalog, _, _, Plan) = MinskBattle(35);
        List<BattleExit.Airborne> four = MinskFour(2);
        BattlePlan Apart(int id)
        {
            BattlePlan plan = Plan(id);
            plan.Units.Single(u => u.Tag == "ours-2").Position = GeoPoint.Offset(MinskPoint, 90, 100);
            return plan;
        }
        List<BattleExit.Airborne> there = MinskFour(2, GeoPoint.Offset(MinskPoint, 90, 100));
        foreach (bool early in new[] { true, false })
        {
            double hours = early ? 0.2 : 1;
            string when = early ? "12 min" : "1 h";
            BattleExit.LeaveVerdict verdict = BattleExit.Verdict(Plan(9341), Left(Plan(9341), four, hours: hours));
            BattleExit.Group group = verdict.Groups.SingleOrDefault();
            Assert.True(group != null && group.Theirs.Contains("minsk") && group.Aircraft.Count == (early ? 0 : 4) && verdict.AircraftFighting == (early ? 0 : 4),
                        $"{when}: one group, the Minsk in it, {(early ? "not " : "")}the four ({verdict.Groups.Count} groups, {verdict.AircraftFighting} aircraft)");
            Assert.True(group.FirstBand == 1 && group.Bands == (early ? 4 : 1) && group.EnemyTag == "minsk" && System.Math.Abs(group.Nm - 35) < 0.1,
                        $"{when}: its band the Minsk's, 35 nm off (band {group.FirstBand}, {group.Bands} bands, {group.EnemyTag} {group.Nm:0.0} nm)");

            BattleExit.LeaveVerdict apart = BattleExit.Verdict(Apart(9341), Left(Apart(9341), there, hours: hours));
            BattleExit.Group alone = apart.Groups.FirstOrDefault(g => g.Ours.Contains("ours-2"));
            Assert.True(early ? apart.Groups.Count == 1 && apart.AircraftFighting == 0 && alone == null
                              : apart.Groups.Count == 2 && apart.AircraftFighting == 4 && alone != null && alone.Ours.Count == 1 && alone.Aircraft.Count == 4 && alone.Theirs.Count == 0,
                        $"{when}: them 2 nm from ours-2, 100 nm off: {(early ? "no group of their own" : "they fight it")} ({apart.Groups.Count} groups, {apart.AircraftFighting} aircraft)");

            // Over 20 battles each: at most its wing aloft lost, never the four on top (early); the four at most, no wing (an hour in).
            // ((0.26, auto-resolve 10d C) Early, its deck strike (a quarter of its 12: 3) launches in every battle instead of the four and
            // bombs only a ship of ours no SAM covers (WingMay); an hour in, only the four fly, in flight already: the rule isn't theirs.)
            int drawn = 0, touched = 0;
            for (int id = 9341; id < 9361; id++)
                foreach (bool split in new[] { false, true })
                {
                    BattlePlan plan = split ? Apart(id) : Plan(id);
                    BattleExit.Result result = BattleExit.Settle(plan, Left(plan, split ? there : four, hours: hours), catalog);
                    Assert.True(result.AirWingLost.Count <= (early ? 3 : 4) && result.AirWingLost.All(l => l == ("red", "minsk", "sov_yak-38")),
                                $"{when}, battle {id}{(split ? ", apart" : "")}: {result.AirWingLost.Count} of the Minsk's lost, {(early ? 3 : 4)} at most");
                    Assert.True(!early || !split || !Touched(result).Contains("ours-2"), $"{when}, battle {id}: ours-2 100 nm off left as it is");
                    touched += split && Touched(result).Contains("ours-2") ? 1 : 0;
                    drawn += result.WingUsed.TryGetValue("minsk", out WingDraw used) ? (int)used.Points : 0;
                    var (flown, _, covered) = DeckStrike(result, plan, catalog);
                    Assert.True(flown == (early ? 3 : 4) && (!early || covered == 0),
                                $"{when}, battle {id}{(split ? ", apart" : "")}: {flown} of the Minsk's aircraft flew (not {(early ? 3 : 4)}), {covered} bomb runs at a ship a SAM covered");
                }
            Assert.True(early || drawn > 0, $"{when}: (its aircraft struck: {drawn} points off its magazine)");
            Assert.True(early || touched > 0, $"an hour in: ours-2 fought the four ({touched} times hit or firing)");
        }
    }

    // (B2b) Their load unread (Airborne.Weapons null: the game's Count failed), the four are armed as the Minsk's wing
    // would be against our ships (AirWingLoadout: the Yak-38's two bombs), and strike: what they drop, or carry when shot down,
    // comes off its magazine. (0.23: only on an early leave) So with the Minsk in reach too (35 nm off, them 2 nm from our
    // ships), an hour in: no wing flies in their place, they fight as themselves, armed so.
    public static void AStrikeUnreadIsArmedAsItsWing()
    {
        foreach (double minskNm in new[] { 150.0, 35 })
        {
            var (_, catalog, _, _, Plan) = MinskBattle(minskNm);
            List<BattleExit.Airborne> unread = MinskFour(minskNm > 100 ? 20 : 2)
                .Select(a => new BattleExit.Airborne { Position = a.Position, UnitIni = a.UnitIni, CarrierTag = a.CarrierTag }).ToList();
            BattleExit.LeaveVerdict verdict = BattleExit.Verdict(Plan(9301), Left(Plan(9301), unread));
            Assert.True(verdict.AircraftFighting == 4, $"the Minsk {minskNm} nm off: the four fight ({verdict.AircraftFighting})");
            int drawn = 0, hit = 0;
            for (int id = 9301; id < 9321; id++)
            {
                BattleExit.Result result = BattleExit.Settle(Plan(id), Left(Plan(id), unread), catalog);
                drawn += result.WingUsed.TryGetValue("minsk", out WingDraw used) ? (int)used.Points : 0;
                hit += result.Damage.Count(d => d.Key.StartsWith("ours")) + result.Destroyed.Count(t => t.StartsWith("ours"));
            }
            Assert.True(drawn > 0 && hit > 0, $"the Minsk {minskNm} nm off: armed, bombs off its magazine ({drawn} points), ours damaged or sunk {hit} times");
        }
    }

    // (0.23: only on an early leave; a leave's one round launched a quarter of every carrier's aircraft aboard, armed for
    // strike: 11 of the Midway's lost) The Minsk 35 nm from DESRON 15, nothing of it in flight. Left an hour in, the Minsk fights
    // its round with what it carries: its wing stays aboard, nothing of it lost or drawn on. Left in the first half hour, its wing
    // flies as before (a quarter of its 12), striking our ships. ((0.26, auto-resolve 10d C) Its deck strike launches in every battle (3
    // Yak-38s, none an hour in), and its bombs go only at a ship of ours no SAM covers (WingMay: DESRON 15's SAM ships first gone).)
    public static void ALateLeaveLaunchesNoDeckStrike()
    {
        var (_, catalog, _, _, Plan) = MinskBattle(35);
        for (int id = 9361; id < 9381; id++)
        {
            BattleExit.Result late = BattleExit.Settle(Plan(id), Left(Plan(id), null), catalog);
            Assert.True(late.Settled != null && late.AirWingLost.Count == 0 && late.WingUsed.Count == 0 && late.TheirsLost.Aircraft == 0 && DeckStrike(late, Plan(id), catalog).Flown == 0,
                        $"battle {id}, an hour in: the Minsk fought ({late.Settled}), its wing aboard ({late.AirWingLost.Count} lost, {late.WingUsed.Count} drawn on)");
            BattleExit.Result early = BattleExit.Settle(Plan(id), Left(Plan(id), null, hours: 0.2), catalog);
            Assert.True(early.AirWingLost.Count <= 3, $"battle {id}, 12 min in: {early.AirWingLost.Count} of its wing lost, 3 at most");
            var (flown, _, covered) = DeckStrike(early, Plan(id), catalog);
            Assert.True(flown == 3 && covered == 0, $"battle {id}, 12 min in: its deck strike {flown} Yak-38s (3), {covered} bomb runs at a ship a SAM covered");
        }
    }

    // ((0.26, auto-resolve 10d C) A battle's Minsk aircraft in the log (Flown), their bomb runs at our ships (Bombed), and those made while
    // a ship of ours with a SAM reaching that ship (by the plan's places) was still afloat (Covered: WingMay forbids them).)
    private static (int Flown, int Bombed, int Covered) DeckStrike(BattleExit.Result result, BattlePlan plan, IUnitCatalog catalog)
    {
        ExchangeLog log = result.Log;
        if (log == null)
            return (0, 0, 0);
        int Index(int band) => log.Bands.IndexOf(band);
        double SamNm(BattleUnit u) => catalog.Ship(u.UnitIni).Ammo.Where(a => a.Value > 0 && catalog.Weapon(a.Key) is WeaponSpec w && w.Aaw && w.Missile && !w.AirLaunched)
            .Select(a => catalog.Weapon(a.Key).RangeNm).DefaultIfEmpty(0).Max();
        List<BattleUnit> ours = plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship).ToList();
        int flown = log.Units.Count(u => u.Virtual && u.CarrierTag == "minsk"), bombed = 0, covered = 0;
        foreach (LogSalvo s in log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && log.Units[s.Shooter].CarrierTag == "minsk" && s.Aim >= 0))
        {
            BattleUnit target = ours.FirstOrDefault(u => u.Tag == log.Units[s.Aim].Tag);
            if (target == null)
                continue;
            bombed++;
            if (ours.Any(d => SamNm(d) >= GeoPoint.DistanceNm(d.Position, target.Position) - 0.01
                              && !log.Events.Any(e => log.Units[e.Unit].Tag == d.Tag && e.Kind == LogEventKind.Lost && Index(e.Band) < Index(s.Band))))
                covered++;
        }
        return (flown, bombed, covered);
    }

    // (0.23, the audit's B2c) Our Dallas, a submarine, 25 nm from two enemy Ludas; our Knox 150 nm from them; with the enemy's
    // Kilo 25 nm from the Knox when `kilo`.
    private static BattlePlan SubmarineBattle(int id, bool kilo = false)
    {
        GeoPoint ludas = new GeoPoint(26, 123), knox = GeoPoint.Offset(ludas, 90, 150);
        var units = new List<BattleUnit>
        {
            new BattleUnit { Tag = "dallas", SideId = "blue", UnitIni = "usn_ssn_los_angeles", Kind = BattleUnitKind.Submarine, Position = GeoPoint.Offset(ludas, 270, 25),
                             GroupName = "SUBRON 7", Hull = new Hull { UnitIni = "usn_ssn_los_angeles", Name = "Dallas SSN-700" } },
            new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = knox,
                             GroupName = "DESRON 15", Hull = new Hull { UnitIni = "usn_ff_knox_84", Name = "Knox FF-1052" } },
            new BattleUnit { Tag = "luda1", SideId = "red", UnitIni = "plan_dd_luda1", Kind = BattleUnitKind.Ship, Position = ludas, GroupName = "East Sea" },
            new BattleUnit { Tag = "luda2", SideId = "red", UnitIni = "plan_dd_luda1", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(ludas, 0, 2), GroupName = "East Sea" },
        };
        if (kilo)
            units.Add(new BattleUnit { Tag = "kilo", SideId = "red", UnitIni = "wp_ss_kilo", Kind = BattleUnitKind.Submarine, Position = GeoPoint.Offset(knox, 0, 25), GroupName = "Kilo 1" });
        return Plan(id, units.ToArray());
    }

    // What each side's plotting table holds of every unit of `plan` (the game's contacts read): a live track, identified; but
    // `unseen` none, and `stale` one gone stale; `targeted` with a weapon going for them.
    private static Dictionary<string, BattleExit.Sighting> Sightings(BattlePlan plan, string[] unseen = null, string[] stale = null, string[] targeted = null) =>
        plan.Units.ToDictionary(u => u.Tag, u => new BattleExit.Sighting
        {
            Held = unseen?.Contains(u.Tag) != true, Identified = unseen?.Contains(u.Tag) != true, Stale = stale?.Contains(u.Tag) == true,
            Targeted = targeted?.Contains(u.Tag) == true,
        });

    private static BattleExit.Readback Hiding(BattlePlan plan, double hours, ICollection<string> hidden, Dictionary<string, GeoPoint> at = null) =>
        new BattleExit.Readback { Hours = hours, Alive = at ?? plan.Units.ToDictionary(u => u.Tag, u => u.Position), Hidden = hidden };

    // (0.23, the audit's B2c: a submarine the other side holds no contact on, with no weapon aimed
    // at it, sits out, for both sides) Our Dallas 25 nm from the Ludas, which hold no track on it: hidden, so the leave is free,
    // after the first half hour and in it (the Knox 150 nm off), nothing fights and nothing is lost, and the Exit says why: it
    // slips away (not "No enemy within 40 nm", untrue of it). Not hidden, the Dallas and the Ludas fought one round.
    public static void HiddenSubmarineSlipsAway()
    {
        BattlePlan plan = SubmarineBattle(9401);
        HashSet<string> hidden = BattleExit.Hidden(plan, new FixedCatalog(), Sightings(plan, unseen: new[] { "dallas" }));
        Assert.True(hidden != null && hidden.SetEquals(new[] { "dallas" }), $"the Dallas hidden: {string.Join(", ", hidden ?? new HashSet<string>())}");
        foreach (double hours in new[] { 1, 0.2 })
        {
            BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Hiding(plan, hours, hidden));
            Assert.True(verdict.Free && verdict.Groups.Count == 0 && !verdict.EnemyGone && verdict.SlippingAway.SequenceEqual(new[] { "dallas" }),
                        $"{hours} h: free, the Dallas slipping away ({verdict.Groups.Count} groups, {string.Join(", ", verdict.SlippingAway)})");
            BattleExit.Result left = BattleExit.Settle(plan, Hiding(plan, hours, hidden), new FixedCatalog());
            Assert.True(left.Settled == null && Touched(left).Count == 0 && left.Hours == hours, $"{hours} h: left as it is ({left.Settled})");
            string asked = Asked(plan, verdict, null);
            Assert.True(asked == $"Leave the battle? Dallas SSN-700 slips away undetected, and no enemy is within {verdict.WithinNm:0} nm of the rest: it ends as it is.", asked);
        }

        BattleExit.LeaveVerdict seen = BattleExit.Verdict(plan, Hiding(plan, 1, new HashSet<string>()));
        Assert.True(!seen.Free && seen.Groups.Count == 1 && Fighting(seen.Groups).SetEquals(new[] { "dallas", "luda1", "luda2" }) && seen.SlippingAway.Count == 0,
                    "not hidden: the Dallas and the Ludas fight on");
        BattleExit.Result fought = BattleExit.Settle(plan, Hiding(plan, 1, new HashSet<string>()), new FixedCatalog());
        Assert.True(fought.Settled == "withdrew under fire: 1 of ours fought one round" && System.Math.Abs(fought.Hours - 1.5) < 1e-9, $"one round: {fought.Settled}");

        // The Dallas alone in the battle (the Knox with no position in it): nothing else of ours to speak of.
        Dictionary<string, GeoPoint> alone = plan.Units.Where(u => u.Tag != "knox").ToDictionary(u => u.Tag, u => u.Position);
        string only = Asked(plan, BattleExit.Verdict(plan, Hiding(plan, 1, hidden, alone)), null);
        Assert.True(only == "Leave the battle? Dallas SSN-700 slips away undetected: it ends as it is.", only);
    }

    // (B2c) Hidden is a submarine the other side holds no live track on and no weapon goes for: one it tracks, or a torpedo is going
    // for, isn't (it holds the leave, and the Exit names it); a track gone stale (the game's "Track stale") is lost, so it is. Only
    // submarines: the Knox, untracked 25 nm from the Ludas, still holds the leave. One the read didn't find isn't hidden.
    public static void ATrackedSubmarineIsntHidden()
    {
        BattlePlan plan = SubmarineBattle(9402);
        var catalog = new FixedCatalog();
        HashSet<string> tracked = BattleExit.Hidden(plan, catalog, Sightings(plan));
        BattleExit.LeaveVerdict held = BattleExit.Verdict(plan, Hiding(plan, 1, tracked));
        Assert.True(tracked.Count == 0 && !held.Free && held.OurTag == "dallas" && Asked(plan, held, false).Contains("an unidentified contact within 40 nm of Dallas SSN-700"),
                    "tracked: not hidden, held, the Dallas named");
        Assert.True(BattleExit.Hidden(plan, catalog, Sightings(plan, unseen: new[] { "dallas" }, targeted: new[] { "dallas" })).Count == 0,
                    "no track, but a torpedo going for it: not hidden");
        Assert.True(BattleExit.Hidden(plan, catalog, Sightings(plan, stale: new[] { "dallas" })).SetEquals(new[] { "dallas" }), "a track gone stale: lost, hidden");
        Assert.True(!new BattleExit.Sighting { Held = true, Stale = true }.Tracked && new BattleExit.Sighting { Held = true }.Tracked, "(Tracked: held, not stale)");

        // (The Knox 25 nm from the Ludas; the Dallas with no position in the battle.)
        var near = plan.Units.Where(u => u.Tag != "dallas").ToDictionary(u => u.Tag, u => u.Position);
        near["knox"] = GeoPoint.Offset(near["luda1"], 90, 25);
        HashSet<string> ship = BattleExit.Hidden(plan, catalog, Sightings(plan, unseen: new[] { "knox" }));
        Assert.True(ship.Count == 0 && !BattleExit.Verdict(plan, Hiding(plan, 1, ship, near)).Free, "the Knox untracked: a ship, not hidden");
        Dictionary<string, BattleExit.Sighting> unread = Sightings(plan, unseen: new[] { "dallas" });
        unread.Remove("dallas");
        Assert.True(BattleExit.Hidden(plan, catalog, unread).Count == 0, "the Dallas not found by the read: not hidden");
    }

    // (B2c) The rule holds for the enemy's submarines: its Kilo 25 nm from our Knox, the Ludas 150 nm off, our side holding no
    // track on it: hidden, the leave free and nothing fought. The Exit tells nothing of it ("No enemy within 40 nm", what we can
    // know), and the enemy isn't gone (the Kilo still keeps the battle's "No enemy forces remain" away). Tracked, it holds the leave.
    public static void AnEnemySubmarineSlipsAwayToo()
    {
        BattlePlan plan = SubmarineBattle(9403, kilo: true);
        var catalog = new FixedCatalog();
        Dictionary<string, GeoPoint> at = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        at.Remove("dallas");
        HashSet<string> hidden = BattleExit.Hidden(plan, catalog, Sightings(plan, unseen: new[] { "kilo" }));
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Hiding(plan, 1, hidden, at));
        Assert.True(hidden.SetEquals(new[] { "kilo" }) && verdict.Free && verdict.Groups.Count == 0 && !verdict.EnemyGone && verdict.SlippingAway.Count == 0,
                    $"the Kilo hidden: free ({verdict.Groups.Count} groups)");
        Assert.True(Asked(plan, verdict, null) == "Leave the battle? No enemy within 40 nm: it ends as it is.", Asked(plan, verdict, null));
        BattleExit.Result left = BattleExit.Settle(plan, Hiding(plan, 1, hidden, at), catalog);
        Assert.True(left.Settled == null && Touched(left).Count == 0, $"nothing fought ({left.Settled})");

        BattleExit.LeaveVerdict tracked = BattleExit.Verdict(plan, Hiding(plan, 1, BattleExit.Hidden(plan, catalog, Sightings(plan)), at));
        Assert.True(!tracked.Free && Fighting(tracked.Groups).SetEquals(new[] { "knox", "kilo" }), "tracked: the Knox and the Kilo fight on");
    }

    // (B2c) No contacts read (the game's members missing, or the read failed): nothing hidden, as before 0.23. The Dallas 25 nm from
    // the Ludas holds the leave and fights.
    public static void NoContactsReadHidesNothing()
    {
        BattlePlan plan = SubmarineBattle(9404);
        HashSet<string> none = BattleExit.Hidden(plan, new FixedCatalog(), null);
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, Hiding(plan, 1, none));
        Assert.True(none == null && !verdict.Free && Fighting(verdict.Groups).Contains("dallas") && verdict.SlippingAway.Count == 0, "none read: held, the Dallas fights");
        Assert.True(BattleExit.Settle(plan, Hiding(plan, 1, none), new FixedCatalog()).Settled != null, "and is settled");
        Assert.True(BattleExit.Hidden(plan, null, Sightings(plan, unseen: new[] { "dallas" })).SetEquals(new[] { "dallas" }),
                    "no catalogue: a submarine by its kind");
        plan.Units.First(u => u.Tag == "dallas").Kind = BattleUnitKind.Ship;
        Assert.True(BattleExit.Hidden(plan, new FixedCatalog(), Sightings(plan, unseen: new[] { "dallas" })).SetEquals(new[] { "dallas" })
                    && BattleExit.Hidden(plan, null, Sightings(plan, unseen: new[] { "dallas" })).Count == 0,
                    "a ship the catalogue has as a submarine is one (as AutoResolve takes them)");
    }
}
