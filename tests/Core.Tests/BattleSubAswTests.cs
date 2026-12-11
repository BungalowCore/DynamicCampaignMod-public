using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using AirMission = DynamicCampaignMod.Core.BattleAI.AirMission;

// (0.25, Battle AI overhaul, package D: submarines and ASW) The submarine and ASW commanders on
// built pictures (Core/BattleAI/SubCommander, AswCommander): an approach leading a moving target on intercept geometry, the sprint-and-
// drift cadence by doctrine and propulsion, the attack range by weapon and the shot only on a live track its own sonar has identified,
// evading after firing and when hunted, a diesel boat leaving on a flat battery, an SSGN closing to its missiles' reach, ambushes, hunts
// that assign ships, helicopters and patrol aircraft within caps and the convoy's leash, no duplicated launches, hunts given up, torpedo
// datums, no cheating (the side's own track, a stale one led along its course, then searched), and the doctrines' differences. (The
// levers: in-game checks. The classic mission: BattleAiTests.TheClassicMissionIsWrittenAsBefore, unchanged.)
internal static class BattleSubAswTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    // (Victors, a Kilo and a Soviet diesel surfaced and did nothing) A waypoint the commander gives
    // a boat left WaypointData._heightState at its default, Number, with the height 0 of GameGeo.Position: the game's GoToWaypointTask then orders
    // depth 0, every move. The game can't run here, so this reads the one place the commander's ways are built: a boat's keeps its depth.
    public static void ACommandedBoatsWaysKeepItsDepth()
    {
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game", "Battle", "BattleSession.cs")).Replace("\r\n", "\n");
        int from = source.IndexOf("private static void SetWay(", StringComparison.Ordinal);
        Assert.True(from > 0, "(SetWay found)");
        string body = source.Substring(from, source.IndexOf("\n        }\n", from, StringComparison.Ordinal) - from);
        Assert.True(body.Contains("is Submarine") && body.Contains("_heightState") && body.Contains("WaypointHeightState.NoChange"), $"a boat's waypoint keeps its depth:\n{body}");
    }

    // A boat at `at`: nuclear (no battery) or diesel (`battery`), its torpedo reaching `torpedoNm`, best speed `maxKn`; `missileNm`: an SSGN's.
    private static UnitPicture Boat(string tag, string nation, GeoPoint? at = null, double? battery = null, double torpedoNm = 20, double maxKn = 30, int torpedoes = 12,
        double missileNm = 0)
    {
        var boat = new UnitPicture
        {
            Tag = tag, Name = tag, UnitIni = "sub", Nation = nation, Position = at ?? Here, CourseDeg = 0, SpeedKn = 5, MaxSpeedKn = maxKn, Battery = battery,
            Rating = new AutoResolve.Rating(0, 4, 4, 0), Role = ContactRole.Combatant, Intent = BattleIntent.Hold, PlanHold = at ?? Here,
        };
        boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = torpedoNm, Rounds = torpedoes, Full = torpedoes });
        if (missileNm > 0)
            boat.Weapons.Add(new WeaponPicture { Ammo = "ssn-19", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = missileNm, Rounds = 24, Full = 24 });
        return boat;
    }

    // A contact `nm` off Here on `bearing`: a ship (identified as `role` when given) or a submarine, on `course` at `speed`, `age` min stale.
    private static ContactPicture Ship(string key, double nm, double bearing = 90, ContactRole? role = ContactRole.Combatant, double course = 0, double speed = 0, double age = 0,
        TrackKind kind = TrackKind.Surface) =>
        new ContactPicture
        {
            Key = key, Kind = kind, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = role != null, Role = role ?? ContactRole.Unknown,
            Name = key, CourseDeg = speed > 0 ? course : (double?)null, SpeedKn = speed, AgeMinutes = age,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<UnitPicture> boats, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Submarines.AddRange(boats);
        picture.Contacts.AddRange(contacts);
        return picture;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static SubPosture? PostureOf(IEnumerable<CommandOrder> orders, string tag) =>
        orders.OfType<SubPostureOrder>().Where(o => o.Tag == tag).Select(o => (SubPosture?)o.To).LastOrDefault();

    // (The plan: "approach on intercept geometry") Intercept itself: a target 30 nm east making 10 kn north, a boat making 15 kn: the
    // point where both arrive together, north of the target (it leads), and none for a slower boat behind a faster target. On the
    // commander: a US SSN 40 nm from a carrier running north at 12 kn approaches its intercept point, north of where its side has it.
    public static void AnApproachLeadsAMovingTarget()
    {
        GeoPoint target = GeoPoint.Offset(Here, 90, 30);
        var (aim, minutes) = SubCommander.Intercept(Here, 15, target, 0, 10).Value;
        Assert.InRange(GeoPoint.DistanceNm(Here, aim) / 15, GeoPoint.DistanceNm(target, aim) / 10 - 0.02, GeoPoint.DistanceNm(target, aim) / 10 + 0.02, "both arrive together (hours)");
        Assert.True(aim.Lat > target.Lat + 0.1 && Math.Abs(GeoPoint.DistanceNm(target, aim) - 10 * minutes / 60) < 0.2, $"it leads the target north ({aim}, {minutes:0} min)");
        Assert.True(SubCommander.Intercept(Here, 8, GeoPoint.Offset(Here, 180, 20), 180, 20) == null, "a slower boat behind a faster target can't catch it");

        UnitPicture ssn = Boat("ssn", "US");
        IReadOnlyList<CommandOrder> orders = SubCommander.Plan(Picture(10, new[] { ssn }, Ship("cv", 40, role: ContactRole.Carrier, course: 0, speed: 12)), new CommanderMemory());
        SubOrder move = orders.OfType<SubOrder>().Single(o => o.Moves);
        Assert.True(PostureOf(orders, "ssn") == SubPosture.Approach && move.To is GeoPoint to && to.Lat > GeoPoint.Offset(Here, 90, 40).Lat + 0.1,
                    $"approaches the carrier's intercept point ahead of it ({Said(orders)})");
    }

    // (The plan: "sprint and drift") A US SSN on an approach sprints 10 min at Ahead Full, then drifts 4 at Ahead Slow to listen, and again;
    // a diesel boat of the same doctrine sprints 6 min at Ahead Standard and drifts 12; a flat battery (45 %) keeps its sprint at Ahead Half.
    public static void TheSprintAndDriftCadenceFollowsTheDoctrine()
    {
        int?[] Cadence(UnitPicture boat, int looks)
        {
            var memory = new CommanderMemory();
            var sprints = new int?[looks];
            for (int minute = 0; minute < looks; minute++)
            {
                SubCommander.Plan(Picture(minute, new[] { boat }, Ship("cv", 25, role: ContactRole.Carrier)), memory);
                sprints[minute] = memory.SubOf(boat.Tag).Sprint;
            }
            return sprints;
        }
        int?[] ssn = Cadence(Boat("ssn", "US"), 30);
        Assert.True(ssn.Take(10).All(s => s == BattleOrders.AheadFull) && ssn.Skip(10).Take(4).All(s => s == BattleOrders.AheadSlow) && ssn[14] == BattleOrders.AheadFull,
                    $"SSN: 10 min sprint, 4 drift, sprint again ({string.Join(",", ssn)})");
        int?[] diesel = Cadence(Boat("ss", "US", battery: 0.9, maxKn: 20), 30);
        Assert.True(diesel.Take(6).All(s => s == BattleOrders.AheadStandard) && diesel.Skip(6).Take(12).All(s => s == BattleOrders.AheadSlow) && diesel[18] == BattleOrders.AheadStandard,
                    $"diesel: 6 min sprint, 12 drift ({string.Join(",", diesel)})");
        int?[] flat = Cadence(Boat("ss2", "US", battery: 0.45, maxKn: 20), 3);
        Assert.True(flat[0] == BattleOrders.AheadHalf, $"a battery at 45 %: sprints at Ahead Half ({string.Join(",", flat)})");
    }

    // (1.0.1 subsprint: no sprint legs near known enemy ASW; evade quieter) A US SSN approaching a carrier 25 nm off sprints at
    // Ahead Full; with a destroyer of the screen classified 8 nm off it (not closing: no hunter), its sprint leg is at Ahead Slow; 12 nm off,
    // it sprints; an ASW helicopter 8 nm off: no sprint. Hunted by one 4 nm off and never shot at, it evades at Ahead Standard; a torpedo
    // seen coming, at Ahead Full.
    public static void NoSprintNearItsAswAndAQuieterEvasionUntilShotAt()
    {
        ContactPicture cv = Ship("cv", 25, role: ContactRole.Carrier);
        int? SprintWith(ContactPicture near)
        {
            var memory = new CommanderMemory();
            SubCommander.Plan(Picture(0, new[] { Boat("ssn", "US") }, cv, near), memory);
            return memory.SubOf("ssn").Sprint;
        }
        Assert.True(SprintWith(Ship("dd", 8, bearing: 270)) == BattleOrders.AheadSlow, "a destroyer 8 nm off: no sprint");
        Assert.True(SprintWith(Ship("dd", 12, bearing: 270)) == BattleOrders.AheadFull, "12 nm off: it sprints");
        ContactPicture Helo(double nm) =>
            new ContactPicture { Key = "sh3", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 0, nm), Classified = true, Identified = true, AirAsw = true, Name = "sh3" };
        Assert.True(SprintWith(Helo(8)) == BattleOrders.AheadSlow, "an ASW helicopter 8 nm off (not hunting it): no sprint");
        ContactPicture air = Helo(4);

        UnitPicture hunted = Boat("ss", "US");
        IReadOnlyList<CommandOrder> quiet = SubCommander.Plan(Picture(10, new[] { hunted }, cv, air), new CommanderMemory());
        SubOrder evade = quiet.OfType<SubOrder>().Single(o => o.Moves);
        Assert.True(PostureOf(quiet, "ss") == SubPosture.Evade && evade.Sprint == BattleOrders.AheadStandard, $"hunted, not shot at: evades at Ahead Standard ({Said(quiet)})");
        UnitPicture shotAt = Boat("ss2", "US");
        shotAt.Inbound = 1;
        IReadOnlyList<CommandOrder> run = SubCommander.Plan(Picture(10, new[] { shotAt }, cv, air), new CommanderMemory());
        Assert.True(run.OfType<SubOrder>().Single(o => o.Moves).Sprint == BattleOrders.AheadFull, $"a torpedo coming: at Ahead Full ({Said(run)})");
    }

    // (The plan: "attack depth and range by weapon, fire") Its torpedo reaching 20 nm, a US boat fires within half that (10 nm), two at a
    // destroyer, three at a carrier, only on a live track its own sonar has identified; at 12 nm it closes (Attack) without firing; a stale
    // track or one not yet identified gets no shot; the Soviets fire within 60 % (12 nm), four at a carrier.
    public static void TheAttackFiresByWeaponRangeOnALiveIdentifiedTrack()
    {
        (IReadOnlyList<CommandOrder> Orders, TorpedoOrder Shot) Look(string nation, double nm, ContactRole role = ContactRole.Combatant, double age = 0, bool identified = true)
        {
            UnitPicture boat = Boat("ss", nation);
            if (identified)
                boat.OwnIdentified.Add("dd");
            IReadOnlyList<CommandOrder> orders = SubCommander.Plan(Picture(10, new[] { boat }, Ship("dd", nm, role: role, age: age)), new CommanderMemory());
            return (orders, orders.OfType<TorpedoOrder>().SingleOrDefault());
        }
        var close = Look("US", 9);
        Assert.True(close.Shot != null && close.Shot.Shots == 2 && close.Shot.Ammo == "torp" && PostureOf(close.Orders, "ss") == SubPosture.Attack, $"9 nm: two fired ({Said(close.Orders)})");
        Assert.True(Look("US", 9, ContactRole.Carrier).Shot?.Shots == 3, "three at a carrier");
        var far = Look("US", 12);
        Assert.True(far.Shot == null && PostureOf(far.Orders, "ss") == SubPosture.Attack, $"12 nm: closes, no shot ({Said(far.Orders)})");
        Assert.True(Look("US", 9, age: 3).Shot == null, "a stale track: no shot");
        Assert.True(Look("US", 9, identified: false).Shot == null, "not identified by its own sonar: no shot");
        Assert.True(Look("Soviet", 12, ContactRole.Carrier).Shot?.Shots == 4, "Soviet: within 60 % of its reach, four at a carrier");
        Assert.True(PostureOf(Look("US", 30).Orders, "ss") == SubPosture.Approach, "30 nm: still approaching");
    }

    // (The plan: "then evade and clear datum") After its shot, the next look clears the datum: away from where it fired, deep (preset 5),
    // at Ahead Full, for its doctrine's 6 min; then back on the target. A diesel boat evades at Ahead Standard.
    public static void ItEvadesAfterFiring()
    {
        UnitPicture boat = Boat("ss", "US");
        boat.OwnIdentified.Add("dd");
        var memory = new CommanderMemory();
        ContactPicture dd = Ship("dd", 8);
        Assert.True(SubCommander.Plan(Picture(10, new[] { boat }, dd), memory).OfType<TorpedoOrder>().Any(), "fires");
        IReadOnlyList<CommandOrder> after = SubCommander.Plan(Picture(11, new[] { boat }, dd), memory);
        SubOrder evade = after.OfType<SubOrder>().Single(o => o.Moves);
        Assert.True(PostureOf(after, "ss") == SubPosture.Evade && evade.Depth == SubCommander.Deep && evade.Sprint == BattleOrders.AheadFull
                    && GeoPoint.DistanceNm(evade.To.Value, dd.Position) > GeoPoint.DistanceNm(Here, dd.Position), $"evades away from it, deep and fast ({Said(after)})");
        Assert.True(PostureOf(SubCommander.Plan(Picture(17.5, new[] { boat }, dd), memory), "ss") == SubPosture.Attack, "after 6 min, back on its target");
        UnitPicture diesel = Boat("ss2", "US", battery: 0.9);
        diesel.OwnIdentified.Add("dd");
        var dieselMemory = new CommanderMemory();
        SubCommander.Plan(Picture(10, new[] { diesel }, dd), dieselMemory);
        Assert.True(SubCommander.Plan(Picture(11, new[] { diesel }, dd), dieselMemory).OfType<SubOrder>().Single().Sprint == BattleOrders.AheadStandard, "a diesel boat evades at Ahead Standard");
    }

    // (The task: "battery low for diesel boats -> snorkel safely away") A diesel boat at 25 % leaves (its doctrine at 30 %), away from what it
    // knows, slowly (Ahead Slow), shallow (preset 2) for the game's snorkelling; back once charged past 50 %; a nuclear boat ignores it.
    public static void ADieselBoatWithdrawsOnALowBattery()
    {
        var memory = new CommanderMemory();
        UnitPicture boat = Boat("ss", "Soviet", battery: 0.25);
        ContactPicture dd = Ship("dd", 15);
        IReadOnlyList<CommandOrder> orders = SubCommander.Plan(Picture(10, new[] { boat }, dd), memory);
        SubOrder leave = orders.OfType<SubOrder>().Single(o => o.Moves);
        Assert.True(PostureOf(orders, "ss") == SubPosture.Withdraw && leave.Sprint == BattleOrders.AheadSlow && leave.Depth == SubCommander.Shallow
                    && GeoPoint.DistanceNm(leave.To.Value, dd.Position) > 100, $"leaves away, slowly, shallow ({Said(orders)})");
        boat.Battery = 0.4;
        Assert.True(memory.SubOf("ss").Posture == SubPosture.Withdraw && PostureOf(SubCommander.Plan(Picture(30, new[] { boat }, dd), memory), "ss") == null,
                    "at 40 %: still away, charging");
        boat.Battery = 0.6;
        Assert.True(PostureOf(SubCommander.Plan(Picture(60, new[] { boat }, dd), memory), "ss") == SubPosture.Attack, "charged: back at its target (15 nm: closing to fire)");
        Assert.True(PostureOf(SubCommander.Plan(Picture(10, new[] { Boat("ssn", "Soviet") }, dd), new CommanderMemory()), "ssn") == SubPosture.Attack, "a nuclear boat: no battery to mind");
    }

    // (No cheating: "approach uses the side's track, stale -> searches datum") A track 10 min old on course 000 at 15 kn is led 2.5 nm north
    // of where its side last held it (not where the ship really is: the picture holds nothing else); one older than SubStaleMinutes is no
    // target: the boat searches where it was last held, for SubSearchMinutes, then goes back to its patrol. Its own table counts (a track
    // its side's lacks).
    public static void TheApproachUsesItsSidesTrackAndSearchesAStaleOne()
    {
        var memory = new CommanderMemory();
        UnitPicture boat = Boat("ssn", "US");
        ContactPicture stale = Ship("cv", 40, role: ContactRole.Carrier, course: 0, speed: 15, age: 10);
        SubCommander.Plan(Picture(10, new[] { boat }, stale), memory);
        GeoPoint led = GeoPoint.Offset(stale.Position, 0, 2.5);
        Assert.True(memory.SubOf("ssn").TargetAt is GeoPoint at && GeoPoint.DistanceNm(at, led) < 0.1, "its target where its side's track leads it");
        ContactPicture old = Ship("cv", 40, role: ContactRole.Carrier, age: 25);
        IReadOnlyList<CommandOrder> searching = SubCommander.Plan(Picture(25, new[] { boat }, old), memory);
        SubOrder search = searching.OfType<SubOrder>().LastOrDefault(o => o.Moves);
        Assert.True(memory.SubOf("ssn").Posture == SubPosture.Approach && (search == null || GeoPoint.DistanceNm(search.To.Value, led) < 3), $"searches its last place ({Said(searching)})");
        Assert.True(PostureOf(SubCommander.Plan(Picture(60, new[] { boat }, old), memory), "ssn") == SubPosture.Patrol, "after its search: back to its patrol");
        UnitPicture hearing = Boat("ss", "US");
        hearing.OwnContacts.Add(Ship("dd", 30));
        Assert.True(PostureOf(SubCommander.Plan(Picture(10, new[] { hearing }), new CommanderMemory()), "ss") == SubPosture.Approach, "its own table's contact: approached");
    }

    // (The task's doctrine) Soviet boats press an attack within range when hunted (a frigate 1.5 nm off); US boats evade it. A PLAN diesel boat
    // can't catch a 20-knot convoy: it lies in ambush where the convoy's track passes nearest; a US SSN catches it. US SSNs hunt submarine
    // contacts; Soviet boats leave them.
    public static void DoctrinesDiffer()
    {
        (IReadOnlyList<CommandOrder> Orders, SubPosture? Posture) Hunted(string nation)
        {
            UnitPicture boat = Boat("ss", nation);
            boat.OwnIdentified.Add("cv");
            IReadOnlyList<CommandOrder> orders = SubCommander.Plan(Picture(10, new[] { boat }, Ship("cv", 11.5, role: ContactRole.Carrier), Ship("ff", 1.5, bearing: 0, course: 180, speed: 15)),
                new CommanderMemory());
            return (orders, PostureOf(orders, "ss"));
        }
        // (The carrier 11.5 nm off: within the Soviets' 12 nm firing range, beyond the US Navy's 10; a frigate closing 1.5 nm off: a quiet boat counts only ships that near.)
        var soviet = Hunted("Soviet");
        Assert.True(soviet.Posture == SubPosture.Attack && soviet.Orders.OfType<TorpedoOrder>().Any(), $"Soviet: presses the attack ({Said(soviet.Orders)})");
        Assert.True(Hunted("US").Posture == SubPosture.Evade, "US: no shot ready, evades the frigate closing on it");

        ContactPicture convoy = Ship("ap", 14, bearing: 0, role: ContactRole.Merchant, course: 90, speed: 20);
        convoy.Position = GeoPoint.Offset(GeoPoint.Offset(Here, 270, 24), 0, 5);
        IReadOnlyList<CommandOrder> plan = SubCommander.Plan(Picture(10, new[] { Boat("ss", "China", battery: 0.9, maxKn: 15) }, convoy), new CommanderMemory());
        SubOrder ambush = plan.OfType<SubOrder>().Single(o => o.Moves);
        Assert.True(PostureOf(plan, "ss") == SubPosture.Approach && plan.OfType<SubPostureOrder>().Last().Reason.Contains("ambush")
                    && GeoPoint.DistanceNm(ambush.To.Value, GeoPoint.Offset(Here, 0, 3)) < 0.2,
                    $"PLAN: an ambush 2 nm off the convoy's track, on its own side, for a beam shot ({Said(plan)})");
        Assert.True(PostureOf(SubCommander.Plan(Picture(10, new[] { Boat("ssn", "US") }, convoy), new CommanderMemory()), "ssn") == SubPosture.Approach, "a US SSN closes it");
        ContactPicture boatContact = Ship("theirs", 30, role: null, kind: TrackKind.Submarine);
        Assert.True(PostureOf(SubCommander.Plan(Picture(10, new[] { Boat("ssn", "US") }, boatContact), new CommanderMemory()), "ssn") == SubPosture.Approach, "US SSN: hunts a submarine");
        Assert.True(PostureOf(SubCommander.Plan(Picture(10, new[] { Boat("ssn", "Soviet") }, boatContact), new CommanderMemory()), "ssn") == SubPosture.Approach, "Soviet (package E: its Victors hunt submarines): hunts it");
        Assert.True(PostureOf(SubCommander.Plan(Picture(10, new[] { Boat("ssn", "Generic") }, boatContact), new CommanderMemory()), "ssn") != SubPosture.Approach, "generic: leaves it");
    }

    // (The plan: "SSGNs join B's salvos") An Oscar (SS-N-19, 300 nm) 280 nm from a carrier closes to 240 nm (80 % of its reach), then holds
    // there quietly, its fire the salvo planner's: no torpedo shot, no further approach.
    public static void AnSsgnClosesToItsMissilesReachAndHolds()
    {
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> far = SubCommander.Plan(Picture(10, new[] { Boat("oscar", "Soviet", missileNm: 300) }, Ship("cv", 280, role: ContactRole.Carrier)), memory);
        SubOrder close = far.OfType<SubOrder>().Single(o => o.Moves);
        Assert.InRange(GeoPoint.DistanceNm(close.To.Value, GeoPoint.Offset(Here, 90, 280)), 238, 242, "closes to 80 % of its reach");
        IReadOnlyList<CommandOrder> near = SubCommander.Plan(Picture(20, new[] { Boat("oscar", "Soviet", missileNm: 300) }, Ship("cv", 230, role: ContactRole.Carrier)), memory);
        Assert.True(memory.SubOf("oscar").Posture == SubPosture.Attack && near.OfType<SubOrder>().Any(o => o.Hold) && !near.OfType<TorpedoOrder>().Any(),
                    $"in reach: holds, quiet ({Said(near)})");
        // (No flip-flop: the carrier opening to 260 nm leaves it holding (a tenth of its reach of slack); past 271 it closes again.)
        IReadOnlyList<CommandOrder> opened = SubCommander.Plan(Picture(25, new[] { Boat("oscar", "Soviet", missileNm: 300) }, Ship("cv", 260, role: ContactRole.Carrier)), memory);
        Assert.True(memory.SubOf("oscar").Posture == SubPosture.Attack && !opened.OfType<SubOrder>().Any(o => o.Moves), $"260 nm: still holding ({Said(opened)})");
        SubCommander.Plan(Picture(40, new[] { Boat("oscar", "Soviet", missileNm: 300) }, Ship("cv", 275, role: ContactRole.Carrier)), memory);
        Assert.True(memory.SubOf("oscar").Posture == SubPosture.Approach, "275 nm: closes again");
    }

    // An ASW side: its groups (an ASW SAG near the datum, another beyond reach, a carrier group with ASW escorts, a convoy's escort), a
    // destroyer with two ASW helicopters and a field with P-3s.
    private static GroupPicture AswGroup(int id, double nm, double bearing, BattleIntent intent = BattleIntent.Hold, ContactRole role = ContactRole.Combatant)
    {
        var ship = new UnitPicture
        {
            Tag = $"g{id}", Name = $"g{id}", Position = GeoPoint.Offset(Here, bearing, nm), MaxSpeedKn = 30, Rating = new AutoResolve.Rating(3, 3, role == ContactRole.Carrier ? 0 : 4, 0),
            Role = role, Sonar = true,
        };
        var group = new GroupPicture { Id = id, Name = $"Group {id}", Nation = "US", Intent = intent, Commanded = true, HoldsAt = ship.Position, PlanTelegraph = BattleOrders.AheadStandard };
        group.Units.Add(ship);
        return group;
    }

    private static DeckPicture AswDeck(string tag, double nm, double bearing, bool helo, int ready, DeckKind kind = DeckKind.Cvs)
    {
        var deck = new DeckPicture { Tag = tag, Name = tag, Nation = "US", Kind = kind, Position = GeoPoint.Offset(Here, bearing, nm) };
        var type = new AboardPicture { Type = helo ? "sh-60" : "p-3", Count = ready, Helicopter = helo };
        type.Loadouts.Add(new LoadoutPicture { Name = "ASW", Ready = ready, Role = AirRole.Asw, RadiusNm = helo ? 100 : 1200 });
        deck.Aboard.Add(type);
        return deck;
    }

    // (The plan: "a detected sub is hunted together by helicopters, patrol aircraft and ships (the game assigns only ships)") A submarine
    // contact Here: hunt 1. The US Navy sends its two nearest ASW groups (HuntGroups 2): the SAG 10 nm off (to the datum) and the convoy's
    // escort (its aim kept on its 12 nm leash), not the carrier's group (its escorts stay with it), nor the SAG 60 nm off (beyond its 30);
    // a helicopter from the destroyer and a P-3 from the field launch, one each this look; the next look, the first two still on their decks
    // (pending), the second of each (two of each a hunt); once two helicopters are up and two P-3s coming, none. The surface commander sails the SAG at it (Hunt), Ahead Half and active sonars on
    // within 8 nm.
    public static void AHuntAssignsShipsHelicoptersAndPatrolAircraftWithinCapsAndLeash()
    {
        var memory = new CommanderMemory();
        GroupPicture sag = AswGroup(1, 10, 90), far = AswGroup(2, 60, 90), carrier = AswGroup(3, 5, 0, role: ContactRole.Carrier), escort = AswGroup(4, 20, 270, BattleIntent.Escort);
        escort.GuardAt = GeoPoint.Offset(Here, 270, 15);
        BattlePicture Asw(double minutes)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Groups.AddRange(new[] { sag, far, carrier, escort });
            picture.Contacts.Add(Ship("ssn", 0, kind: TrackKind.Submarine, role: null));
            picture.AswDecks.Add(AswDeck("dd", 30, 180, helo: true, ready: 2));
            picture.AswDecks.Add(AswDeck("field", 400, 300, helo: false, ready: 4, kind: DeckKind.Airfield));
            return picture;
        }
        BattlePicture first = Asw(10);
        IReadOnlyList<CommandOrder> notes = AswCommander.Hunts(first, memory, Doctrine.UsNavy);
        Assert.True(notes.OfType<HuntNote>().Single().Text.Contains("hunt 1") && memory.Asw.GroupHunts.Keys.OrderBy(k => k).SequenceEqual(new[] { 1, 4 }),
                    $"the SAG and the escort ({Said(notes)}; {string.Join(",", memory.Asw.GroupHunts.Keys)})");
        Assert.True(GeoPoint.DistanceNm(memory.Asw.GroupHunts[4].Aim, escort.GuardAt.Value) <= ConvoyHelm.LeashNm + 0.01, "the escort on its leash");
        IReadOnlyList<CommandOrder> air = AswCommander.Air(first, memory, Doctrine.UsNavy);
        Assert.True(air.OfType<AswLaunchOrder>().Count(l => l.Helo && l.DeckTag == "dd") == 1 && air.OfType<AswLaunchOrder>().Count(l => !l.Helo && l.DeckTag == "field") == 1,
                    $"a helicopter and a P-3, one each ({Said(air)})");
        BattlePicture second = Asw(11);
        second.AswPending.Add((1, true));
        second.AswPending.Add((1, false));
        IReadOnlyList<CommandOrder> again = AswCommander.Air(second, memory, Doctrine.UsNavy);
        Assert.True(again.OfType<AswLaunchOrder>().Count(l => l.Helo) == 1 && again.OfType<AswLaunchOrder>().Count(l => !l.Helo) == 1, $"pending counted: the second of each ({Said(again)})");
        BattlePicture third = Asw(12);
        third.AswPending.Add((1, false));
        third.AswPending.Add((1, false));
        third.AswAir.Add(new AswAircraftPicture { Key = "h1", Helicopter = true, Hunt = 1, Position = GeoPoint.Offset(Here, 180, 20), Weapons = 2, Mission = AirMission.Hunt });
        third.AswAir.Add(new AswAircraftPicture { Key = "h2", Helicopter = true, Hunt = 1, Position = GeoPoint.Offset(Here, 180, 25), Weapons = 2, Mission = AirMission.Hunt });
        IReadOnlyList<CommandOrder> up = AswCommander.Air(third, memory, Doctrine.UsNavy);
        Assert.True(!up.OfType<AswLaunchOrder>().Any() && up.OfType<AswPatternOrder>().Count(p => p.Helo && p.Points.Count == 4) == 2,
                    $"two up, a P-3 coming: no launch; each helicopter's four dips ({Said(up)})");

        IReadOnlyList<CommandOrder> sail = BattleCommander.Plan(first, null, memory);
        MoveOrder to = sail.OfType<MoveOrder>().Single(o => o.GroupId == 1);
        Assert.True(sail.OfType<PostureOrder>().Any(o => o.GroupId == 1 && o.To == Posture.Hunt) && to.Telegraph == BattleOrders.AheadFull
                    && !sail.OfType<SonarOrder>().Any(o => o.GroupId == 1), $"the SAG to the datum at Ahead Full, sonars off still ({Said(sail)})");
        sag.Units[0].Position = GeoPoint.Offset(Here, 90, 5);
        IReadOnlyList<CommandOrder> near = BattleCommander.Plan(Asw(13), null, memory);
        Assert.True(near.OfType<TelegraphOrder>().Any(o => o.GroupId == 1 && o.Telegraph == BattleOrders.AheadHalf) && near.OfType<SonarOrder>().Single(o => o.GroupId == 1).Active,
                    $"5 nm off: Ahead Half, active sonars on ({Said(near)})");
        Assert.True(!sail.Any(o => o.GroupId == 3 && CommandOrders.Moves(o)), "the carrier group stays");
    }

    // (1.0.1 aswflank; Levenna: "ASW ships at flank a few nm off a submarine", "no sonobuoys") A hunt's ships are held in the game's own
    // chase to their hunt's telegraph (AswCommander.ChaseCap: Ahead Full 10 nm off, Ahead Half within 8 nm; none for a group not hunting);
    // a helicopter with no dipping sonar (an SH-2F) lays a sonobuoy line across the escape instead of dips, and goes home with neither
    // buoys nor weapons left; one that dips still dips.
    public static void AHuntsShipsAreHeldInTheChaseAndABuoyHelicopterLaysBuoys()
    {
        var memory = new CommanderMemory();
        GroupPicture sag = AswGroup(1, 10, 90), idle = AswGroup(2, 60, 90);
        BattlePicture Asw(double minutes)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Groups.AddRange(new[] { sag, idle });
            picture.Contacts.Add(Ship("ssn", 0, kind: TrackKind.Submarine, role: null));
            return picture;
        }
        BattlePicture first = Asw(10);
        AswCommander.Hunts(first, memory, Doctrine.UsNavy);
        BattleCommander.Plan(first, null, memory);
        Assert.True(AswCommander.ChaseCap(memory.Of(1)) == BattleOrders.AheadFull && AswCommander.ChaseCap(memory.Of(2)) == null,
                    $"10 nm off: held to Ahead Full, the group not hunting the game's own ({AswCommander.ChaseCap(memory.Of(1))}, {AswCommander.ChaseCap(memory.Of(2))})");
        sag.Units[0].Position = GeoPoint.Offset(Here, 90, 5);
        BattlePicture second = Asw(11);
        AswCommander.Hunts(second, memory, Doctrine.UsNavy);
        BattleCommander.Plan(second, null, memory);
        Assert.True(AswCommander.ChaseCap(memory.Of(1)) == BattleOrders.AheadHalf, $"5 nm off: held to Ahead Half ({AswCommander.ChaseCap(memory.Of(1))})");

        BattlePicture air = Asw(12);
        air.AswAir.Add(new AswAircraftPicture { Key = "sh2", Helicopter = true, Dips = false, Hunt = 1, Position = GeoPoint.Offset(Here, 180, 5), Buoys = 15, Mission = AirMission.Hunt });
        air.AswAir.Add(new AswAircraftPicture { Key = "sh2dry", Helicopter = true, Dips = false, Hunt = 1, Position = GeoPoint.Offset(Here, 180, 6), Mission = AirMission.Hunt });
        air.AswAir.Add(new AswAircraftPicture { Key = "sh3", Helicopter = true, Hunt = 1, Position = GeoPoint.Offset(Here, 180, 7), Mission = AirMission.Hunt });
        IReadOnlyList<CommandOrder> orders = AswCommander.Air(air, memory, Doctrine.UsNavy);
        AswPatternOrder buoys = orders.OfType<AswPatternOrder>().SingleOrDefault(p => p.Key == "sh2");
        Assert.True(buoys != null && buoys.Buoys && !buoys.Helo && buoys.Points.Count == Math.Min(15, Doctrine.UsNavy.BuoysPerLine),
                    $"the SH-2F lays a sonobuoy line ({Said(orders)})");
        Assert.True(orders.OfType<AswHomeOrder>().Any(o => o.Key == "sh2dry") && !orders.OfType<AswPatternOrder>().Any(p => p.Key == "sh2dry"),
                    $"one with neither buoys nor weapons goes home ({Said(orders)})");
        Assert.True(orders.OfType<AswPatternOrder>().Any(p => p.Key == "sh3" && p.Helo), $"one with a dipping sonar dips ({Said(orders)})");
    }

    // (The plan: "hunts give up after a doctrine time") The submarine's track gone stale: the hunt goes on till its doctrine gives it up (the
    // PLAN after 25 min), its datum widening; then over, its aircraft home and its group back to its task, its sonars off.
    public static void AHuntGivesUp()
    {
        var memory = new CommanderMemory();
        GroupPicture sag = AswGroup(1, 5, 90);
        sag.Nation = "China";
        BattlePicture Look(double minutes, double age)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = minutes };
            picture.Groups.Add(sag);
            picture.Contacts.Add(Ship("ssn", 0, kind: TrackKind.Submarine, role: null, age: age));
            picture.AswAir.Add(new AswAircraftPicture { Key = "h1", Helicopter = true, Hunt = 1, Position = Here, Weapons = 1, Mission = AirMission.Hunt });
            return picture;
        }
        AswCommander.Hunts(Look(10, 0), memory);
        BattleCommander.Plan(Look(10, 0), null, memory);
        Assert.True(memory.Of(1).Posture == Posture.Hunt && memory.Of(1).Sonar == true, "hunting, sonars on");
        AswCommander.Hunts(Look(30, 20), memory);
        Assert.True(memory.Asw.Active.Count() == 1 && AswCommander.Radius(memory.Asw.Hunts[1], Doctrine.Chinese, 30) > 2.5, "20 min stale: still on, the datum widening");
        IReadOnlyList<CommandOrder> over = AswCommander.Hunts(Look(36, 26), memory);
        Assert.True(over.OfType<HuntNote>().Any(n => n.Text.Contains("over") && n.Reason.Contains("25")) && !memory.Asw.Active.Any() && memory.Asw.GroupHunts.Count == 0,
                    $"given up after 25 min ({Said(over)})");
        IReadOnlyList<CommandOrder> home = AswCommander.Air(Look(36, 26), memory);
        Assert.True(home.OfType<AswHomeOrder>().Single().Key == "h1" && !AswCommander.Air(Look(37, 27), memory).Any(), "its helicopter home, once");
        IReadOnlyList<CommandOrder> back = BattleCommander.Plan(Look(36, 26), null, memory);
        Assert.True(back.OfType<ReturnOrder>().Any(o => o.GroupId == 1) && back.OfType<SonarOrder>().Single().Active == false, $"back to its task, sonars off ({Said(back)})");
    }

    // A torpedo datum (its side's first sight of a torpedo with none of ours near) is hunted; a submarine contact showing up near it takes
    // the hunt over; a second datum near it refreshes it; past MaxHunts (the PLAN's 1) another subject isn't hunted, said once.
    public static void TorpedoDatumsAreHuntedAndMerged()
    {
        var memory = new CommanderMemory();
        BattlePicture Look(double minutes, params ContactPicture[] contacts)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = minutes };
            picture.SubDatums.Add(new ContactPicture { Key = "torpedo:1", Kind = TrackKind.Submarine, Position = Here, Classified = true, AgeMinutes = minutes - 10, Name = "torpedo datum" });
            picture.Contacts.AddRange(contacts);
            return picture;
        }
        IReadOnlyList<CommandOrder> begun = AswCommander.Hunts(Look(10), memory, Doctrine.Chinese);
        Assert.True(begun.OfType<HuntNote>().Single().Text.Contains("torpedo datum") && memory.Asw.Hunts[1].FromDatum, $"the datum hunted ({Said(begun)})");
        IReadOnlyList<CommandOrder> taken = AswCommander.Hunts(Look(12, Ship("ssn", 2, kind: TrackKind.Submarine, role: null)), memory, Doctrine.Chinese);
        Assert.True(memory.Asw.Hunts[1].Key == "ssn" && !memory.Asw.Hunts[1].FromDatum && memory.Asw.Active.Count() == 1, $"the contact takes it over ({Said(taken)})");
        IReadOnlyList<CommandOrder> other = AswCommander.Hunts(Look(13, Ship("ssn", 2, kind: TrackKind.Submarine, role: null), Ship("ss2", 40, kind: TrackKind.Submarine, role: null)), memory, Doctrine.Chinese);
        Assert.True(memory.Asw.Active.Count() == 1 && other.OfType<HuntNote>().Single().Text.Contains("not hunted")
                    && !AswCommander.Hunts(Look(14, Ship("ssn", 2, kind: TrackKind.Submarine, role: null), Ship("ss2", 40, kind: TrackKind.Submarine, role: null)), memory, Doctrine.Chinese).Any(),
                    $"the PLAN's one hunt: the second not hunted, said once ({Said(other)})");
    }

    // (The plan: "C's scouting MPA may be pulled into a hunt"; no runaway launches) An air commander's search 50 nm from the datum with
    // sonobuoys is pulled in rather than a P-3 launched; it lays a line of six buoys across the submarine's course; an attack once its side
    // holds the submarine live within 30 nm, not again within its doctrine's 4 min; a search with no buoys nor weapons isn't pulled.
    public static void ASearchIsPulledInAndLaysBuoysThenAttacks()
    {
        var memory = new CommanderMemory();
        BattlePicture Look(double minutes, double age, AswAircraftPicture search)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = minutes };
            picture.Contacts.Add(Ship("ssn", 0, kind: TrackKind.Submarine, role: null, course: 90, speed: 6, age: age));
            picture.AswDecks.Add(AswDeck("field", 300, 0, helo: false, ready: 4, kind: DeckKind.Airfield));
            picture.AswAir.Add(search);
            return picture;
        }
        var p3 = new AswAircraftPicture { Key = "p3", Mission = AirMission.Search, Position = GeoPoint.Offset(Here, 0, 50), Buoys = 20, Weapons = 4 };
        AswCommander.Hunts(Look(10, 2, p3), memory, Doctrine.Generic);
        IReadOnlyList<CommandOrder> pulled = AswCommander.Air(Look(10, 2, p3), memory, Doctrine.Generic);
        AswPatternOrder line = pulled.OfType<AswPatternOrder>().Single();
        Assert.True(pulled.OfType<AswPullOrder>().Single().Key == "p3" && !pulled.OfType<AswLaunchOrder>().Any() && line.Buoys && line.Points.Count == 6,
                    $"pulled in, six buoys ({Said(pulled)})");
        double first = GeoPoint.BearingDeg(line.Points[0], line.Points[5]);
        Assert.True(Math.Abs(((first - 0) % 360 + 360) % 360) < 1 || Math.Abs(first - 180) < 1, $"across its course 090 ({first:0})");
        p3.Hunt = 1;
        p3.Mission = AirMission.Hunt;
        p3.Position = GeoPoint.Offset(Here, 0, 20);
        IReadOnlyList<CommandOrder> attack = AswCommander.Air(Look(12, 0, p3), memory, Doctrine.Generic);
        Assert.True(attack.OfType<AswAttackOrder>().Single().TargetKey == "ssn", $"attacks the live track ({Said(attack)})");
        Assert.True(!AswCommander.Air(Look(13, 0, p3), memory, Doctrine.Generic).OfType<AswAttackOrder>().Any(), "not again within 4 min");
        var empty = new AswAircraftPicture { Key = "f14", Mission = AirMission.Search, Position = GeoPoint.Offset(Here, 0, 20) };
        var fresh = new CommanderMemory();
        AswCommander.Hunts(Look(10, 0, empty), fresh, Doctrine.Generic);
        IReadOnlyList<CommandOrder> launched = AswCommander.Air(Look(10, 0, empty), fresh, Doctrine.Generic);
        Assert.True(!launched.OfType<AswPullOrder>().Any() && launched.OfType<AswLaunchOrder>().Single().DeckTag == "field", $"no stores: a P-3 launched instead ({Said(launched)})");
    }

    // (No runaway launches, no double tasking with the air commander) A deck's last helicopter launched for one
    // hunt isn't launched again for a second at the same look; the air commander's picture of the same deck loses it too.
    public static void ADecksLastHelicopterIsTaskedOnce()
    {
        var memory = new CommanderMemory();
        var picture = new BattlePicture { SideId = "red", Minutes = 10 };
        picture.Contacts.Add(Ship("a", 0, kind: TrackKind.Submarine, role: null));
        picture.Contacts.Add(Ship("b", 20, kind: TrackKind.Submarine, role: null));
        picture.AswDecks.Add(AswDeck("kiev", 10, 180, helo: true, ready: 1));
        picture.Decks.Add(AswDeck("kiev", 10, 180, helo: true, ready: 1));
        AswCommander.Hunts(picture, memory, Doctrine.Soviet);
        IReadOnlyList<CommandOrder> air = AswCommander.Air(picture, memory, Doctrine.Soviet);
        Assert.True(air.OfType<AswLaunchOrder>().Count() == 1 && picture.Decks[0].Aboard[0].Loadouts[0].Ready == 0, $"one launch, both pictures down to none ({Said(air)})");
    }

    // (Fire, then evade) A US boat 9 nm from a carrier its sonar has identified, a destroyer of the screen closing 5 nm
    // off and a CAP fighter overhead, no torpedo coming: it fires first (a shot ready goes before the evasion), then clears its datum; with
    // the destroyer only holding station (not closing) and the fighter, it isn't hunted at all; an ASW helicopter 4 nm off with no shot ready
    // is a hunter.
    public static void ABoatFiresThroughTheScreenThenEvades()
    {
        UnitPicture boat = Boat("ssn", "US");
        boat.OwnIdentified.Add("cv");
        ContactPicture cv = Ship("cv", 9, role: ContactRole.Carrier), closing = Ship("dd", 5, bearing: 0, course: 180, speed: 18), station = Ship("dd", 5, bearing: 0, course: 90, speed: 15);
        var fighter = new ContactPicture { Key = "f14", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 45, 3), Classified = true, Identified = true, AirFighter = true, Name = "F-14" };
        var memory = new CommanderMemory();
        BattlePicture first = Picture(10, new[] { boat }, cv, closing);
        first.AirTracks.Add(fighter);
        IReadOnlyList<CommandOrder> fire = SubCommander.Plan(first, memory);
        Assert.True(fire.OfType<TorpedoOrder>().SingleOrDefault()?.TargetKey == "cv", $"fires at the carrier through its screen ({Said(fire)})");
        Assert.True(PostureOf(SubCommander.Plan(Picture(11, new[] { boat }, cv, closing), memory), "ssn") == SubPosture.Evade, "then clears its datum");
        UnitPicture quiet = Boat("ss2", "US");
        BattlePicture screen = Picture(10, new[] { quiet }, Ship("cv", 12, role: ContactRole.Carrier), station);
        screen.AirTracks.Add(fighter);
        Assert.True(PostureOf(SubCommander.Plan(screen, new CommanderMemory()), "ss2") == SubPosture.Attack, "a screen on station and a CAP fighter don't hunt it: closes");
        BattlePicture helo = Picture(10, new[] { Boat("ss3", "US") }, Ship("cv", 12, role: ContactRole.Carrier));
        helo.AirTracks.Add(new ContactPicture { Key = "sh60", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 45, 4), Classified = true, Identified = true, AirAsw = true, Name = "SH-60" });
        Assert.True(PostureOf(SubCommander.Plan(helo, new CommanderMemory()), "ss3") == SubPosture.Evade, "an ASW helicopter 4 nm off: evades");
    }

    // (No double salvo, no shot never fired) A boat whose own torpedo runs at the target (the game's auto-attack between
    // two looks) fires none of its own and clears its datum as after a shot; one whose side's other boat has a torpedo on it holds its fire
    // and doesn't evade; a shot the Game layer couldn't fire is forgotten (SubMemory.Refused): no evasion for it, a shot again next look.
    public static void NoDoubleSalvoAndARefusedShotIsForgotten()
    {
        UnitPicture boat = Boat("ss", "US");
        boat.OwnIdentified.Add("dd");
        boat.Engaging.Add("dd");
        var memory = new CommanderMemory();
        ContactPicture dd = Ship("dd", 8);
        IReadOnlyList<CommandOrder> own = SubCommander.Plan(Picture(10, new[] { boat }, dd), memory);
        Assert.True(!own.OfType<TorpedoOrder>().Any() && PostureOf(SubCommander.Plan(Picture(11, new[] { boat }, dd), memory), "ss") == SubPosture.Evade,
                    $"its own torpedo running: none fired, then evades ({Said(own)})");
        UnitPicture other = Boat("ss2", "US");
        other.OwnIdentified.Add("dd");
        other.Covered.Add("dd");
        var otherMemory = new CommanderMemory();
        IReadOnlyList<CommandOrder> covered = SubCommander.Plan(Picture(10, new[] { other }, dd), otherMemory);
        Assert.True(!covered.OfType<TorpedoOrder>().Any() && PostureOf(SubCommander.Plan(Picture(11, new[] { other }, dd), otherMemory), "ss2") == null,
                    $"its side's torpedo on it: holds its fire, no evasion ({Said(covered)})");
        UnitPicture refused = Boat("ss3", "US");
        refused.OwnIdentified.Add("dd");
        var refusedMemory = new CommanderMemory();
        Assert.True(SubCommander.Plan(Picture(10, new[] { refused }, dd), refusedMemory).OfType<TorpedoOrder>().Any(), "fires");
        refusedMemory.SubOf("ss3").Refused();
        IReadOnlyList<CommandOrder> again = SubCommander.Plan(Picture(11, new[] { refused }, dd), refusedMemory);
        Assert.True(again.OfType<TorpedoOrder>().Any() && refusedMemory.SubOf("ss3").Posture == SubPosture.Attack, $"refused: no evasion, fires again ({Said(again)})");
    }

    // A PLAN diesel boat lying in ambush 2 nm off a carrier's track: an escort 5 nm ahead of it steaming the
    // formation's course down that track at 18 kn (heading within 45° of the boat) is the screen, not a hunter: it keeps lying in wait; the
    // escort turning toward it 1.8 nm off hunts it: it evades.
    public static void AnAmbushHoldsAgainstTheScreenOnTheTrack()
    {
        var memory = new CommanderMemory();
        UnitPicture boat = Boat("ss", "China", battery: 0.9, maxKn: 15);
        ContactPicture cv = Ship("cv", 24, role: ContactRole.Carrier, course: 90, speed: 20);
        cv.Position = GeoPoint.Offset(GeoPoint.Offset(Here, 270, 24), 0, 2);
        ContactPicture screen = Ship("dd", 5, course: 90, speed: 18);
        screen.Position = GeoPoint.Offset(GeoPoint.Offset(Here, 270, 5), 0, 2);
        IReadOnlyList<CommandOrder> waiting = SubCommander.Plan(Picture(10, new[] { boat }, cv, screen), memory);
        Assert.True(PostureOf(waiting, "ss") == SubPosture.Approach && waiting.OfType<SubOrder>().Any(o => o.Hold) && waiting.OfType<SubPostureOrder>().Last().Reason.Contains("ambush"),
                    $"lies in ambush, the screen coming down the track ({Said(waiting)})");
        IReadOnlyList<CommandOrder> still = SubCommander.Plan(Picture(11, new[] { boat }, cv, screen), memory);
        Assert.True(memory.SubOf("ss").Posture == SubPosture.Approach && PostureOf(still, "ss") == null, $"still waiting ({Said(still)})");
        ContactPicture turning = Ship("dd", 1.8, bearing: 300, course: 120, speed: 18);
        IReadOnlyList<CommandOrder> hunted = SubCommander.Plan(Picture(12, new[] { boat }, cv, turning), memory);
        Assert.True(PostureOf(hunted, "ss") == SubPosture.Evade, $"the escort turning on it 1.8 nm off: evades ({Said(hunted)})");
    }

    // A quiet boat (a Soviet boat stalking a merchant 20 nm off, nothing seen of it yet): a frigate 3.5 nm off
    // heading straight for it, off any formation's course, hunts it: it evades; the same frigate steaming with a group-mate 3 nm from it on
    // much its course (the mate not itself closing) moves with its group: no evasion; a carrier's screen 3.5 nm off coming down the carrier's
    // track (its course the carrier's) doesn't either.
    public static void AQuietBoatEvadesOnlyAShipClosingOffItsFormation()
    {
        ContactPicture merchant = Ship("ap", 20, role: ContactRole.Merchant), frigate = Ship("ff", 3.5, bearing: 0, course: 180, speed: 15);
        IReadOnlyList<CommandOrder> alone = SubCommander.Plan(Picture(10, new[] { Boat("ss", "Soviet") }, merchant, frigate), new CommanderMemory());
        Assert.True(PostureOf(alone, "ss") == SubPosture.Evade, $"a frigate closing on it 3.5 nm off: evades ({Said(alone)})");
        ContactPicture mate = Ship("ff2", 3.5, bearing: 0, course: 200, speed: 15);
        mate.Position = GeoPoint.Offset(GeoPoint.Offset(Here, 0, 3.5), 270, 3);
        IReadOnlyList<CommandOrder> grouped = SubCommander.Plan(Picture(10, new[] { Boat("ss", "Soviet") }, merchant, frigate, mate), new CommanderMemory());
        Assert.True(PostureOf(grouped, "ss") != SubPosture.Evade, $"with its group-mate on its course: no evasion ({Said(grouped)})");
        ContactPicture cv = Ship("cv", 20, role: ContactRole.Carrier, course: 270, speed: 20), screen = Ship("dd", 3.5, course: 270, speed: 18);
        IReadOnlyList<CommandOrder> track = SubCommander.Plan(Picture(10, new[] { Boat("ss", "Soviet") }, cv, screen), new CommanderMemory());
        Assert.True(PostureOf(track, "ss") != SubPosture.Evade, $"the screen on the carrier's course: no evasion ({Said(track)})");
    }

    // An aircraft's attack isn't wiped a look later by a pattern laid over it: while its attack run is flown (its way not
    // idle) or the game has it busy, no pattern; once its run is flown, its pattern again.
    public static void AnAttackIsNotWipedByAPattern()
    {
        var memory = new CommanderMemory();
        var helo = new AswAircraftPicture { Key = "h1", Helicopter = true, Hunt = 1, Position = GeoPoint.Offset(Here, 0, 3), Weapons = 2, Mission = AirMission.Hunt };
        BattlePicture Look(double minutes, double age)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = minutes };
            picture.Contacts.Add(Ship("ssn", 0, kind: TrackKind.Submarine, role: null, course: 90, speed: 6, age: age));
            picture.AswAir.Add(helo);
            return picture;
        }
        AswCommander.Hunts(Look(10, 0), memory, Doctrine.UsNavy);
        Assert.True(AswCommander.Air(Look(10, 0), memory, Doctrine.UsNavy).OfType<AswAttackOrder>().Any(), "attacks");
        IReadOnlyList<CommandOrder> next = AswCommander.Air(Look(11, 1), memory, Doctrine.UsNavy);
        Assert.True(!next.Any(), $"its run under way: no pattern over it ({Said(next)})");
        helo.Busy = true;
        Assert.True(!AswCommander.Air(Look(15, 5), memory, Doctrine.UsNavy).Any(), "busy with the game's own drop: nothing");
        helo.Busy = false;
        helo.Idle = true;
        Assert.True(AswCommander.Air(Look(16, 6), memory, Doctrine.UsNavy).OfType<AswPatternOrder>().Any(), "its run flown: its dips again");
    }
}
