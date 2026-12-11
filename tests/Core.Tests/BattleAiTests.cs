using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (0.25, Battle AI overhaul, package A) The commander's decisions on built pictures
// (Core/BattleAI): who closes, stands off, shadows or withdraws, and why; opportunistic attacks within reach and at good odds; convoys,
// landings and groups with no business fighting never attack; hysteresis and the dwell; unidentified contacts weighed conservatively;
// damage and missiles spent; the doctrines' differences on the same picture; deep-water ways; and the classic mission unchanged.
internal static class BattleAiTests
{
    // Open water in the Philippine Sea (AiInBattleTests.FarOut), our group there; the enemy east of it.
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    // A ship of ours: `aaw`/`asuw` its auto-resolve rating, `missiles` anti-ship missiles reaching `reach` nm (and a 12 nm gun).
    private static UnitPicture Ship(string tag, int aaw, int asuw, int missiles = 8, double reach = 65, GeoPoint? at = null)
    {
        var unit = new UnitPicture
        {
            Tag = tag, UnitIni = "wp_cg_kynda", Name = tag, Position = at ?? Here, CourseDeg = 90, SpeedKn = 15, MaxSpeedKn = 30,
            Rating = new AutoResolve.Rating(aaw, asuw, 3, 0), Role = ContactRole.Combatant,
        };
        if (missiles > 0)
            unit.Weapons.Add(new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = reach, Rounds = missiles, Full = missiles });
        unit.Weapons.Add(new WeaponPicture { Ammo = "shell", Kind = WeaponKind.Gun, AtShips = true, RangeNm = 12, Rounds = 600, Full = 600 });
        return unit;
    }

    private static GroupPicture Group(int id, BattleIntent intent, string nation = "Generic", params UnitPicture[] ships)
    {
        var group = new GroupPicture
        {
            Id = id, Name = $"Group {id}", Nation = nation, Intent = intent, Commanded = true, HoldsAt = ships.Length > 0 ? ships[0].Position : Here,
            PlanTelegraph = BattleOrders.AheadStandard,
        };
        group.HoldLoop.AddRange(new[] { GeoPoint.Offset(group.HoldsAt, 0, 6), GeoPoint.Offset(group.HoldsAt, 180, 6) });
        group.Units.AddRange(ships.Length > 0 ? ships : new[] { Ship($"g{id}a", 3, 4), Ship($"g{id}b", 3, 4) });
        return group;
    }

    // A contact `nm` east of Here: identified as a `role` rated `rating`, reaching `reach` nm; or unidentified (classified) when
    // `rating` is null.
    private static ContactPicture Contact(string key, double nm, AutoResolve.Rating? rating, double reach = 65, ContactRole role = ContactRole.Combatant, double bearing = 90)
    {
        bool known = rating != null;
        return new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = known,
            Rating = rating, ReachNm = known ? reach : 0, Role = known ? role : ContactRole.Unknown, Name = known ? key : "surface contact", CourseDeg = 270, SpeedKn = 0,
        };
    }

    private static BattlePicture Picture(double minutes, IEnumerable<GroupPicture> groups, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Groups.AddRange(groups);
        picture.Contacts.AddRange(contacts);
        return picture;
    }

    private static readonly AutoResolve.Rating Gunboat = new AutoResolve.Rating(1, 2, 0, 0), Escort = new AutoResolve.Rating(3, 4, 3, 0),
                                               Carrier = new AutoResolve.Rating(5, 8, 3, 0), Cruiser = new AutoResolve.Rating(5, 8, 3, 0);

    // The posture `group` is in after `orders` (its last posture order), or none.
    private static Posture? PostureOf(IEnumerable<CommandOrder> orders, int group) =>
        orders.OfType<PostureOrder>().Where(o => o.GroupId == group).Select(o => (Posture?)o.To).LastOrDefault();

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    // A weak SAG (two ships rated 3/4) 100 nm from a carrier group (a CV rated 5/8 reaching 250 nm with its aircraft, three escorts):
    // on station, odds 0.41 and inside the carrier's reach, it withdraws at flank speed, away from it, for good only if it must; on an
    // attack against the carrier and one escort (odds 0.69, between leaving and closing), out-ranged and the carrier identified, it
    // stands off: opens to beyond the carrier's reach (260 nm).
    public static void AWeakSagFacingACarrierGroupStandsOffOrWithdraws()
    {
        ContactPicture cv = Contact("cv", 100, Carrier, reach: 250, role: ContactRole.Carrier);
        ContactPicture[] escorts = Enumerable.Range(1, 3).Select(i => Contact($"dd{i}", 100 + i, Escort, bearing: 90 + i)).ToArray();
        GroupPicture sag = Group(1, BattleIntent.Hold);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(10, new[] { sag }, new[] { cv }.Concat(escorts).ToArray()), null, memory);
        Assert.True(PostureOf(orders, 1) == Posture.Withdraw, $"on station against a carrier group: withdraws ({Said(orders)})");
        WithdrawOrder away = orders.OfType<WithdrawOrder>().Single();
        Assert.True(away.Telegraph == BattleCommander.Flank && away.Threats.Count == 4, "at flank, away from the four contacts");
        Assert.True(!memory.Of(1).Final && memory.Engaged.Count == 0, "for the odds: not for good, and not sent at them");
        Assert.True(orders.OfType<EmconOrder>().Single().Mode == Emcon.AirSearch, "never blind as it leaves what it knows of: its air search on");
        Assert.True(orders.OfType<PostureOrder>().Last().Reason.Contains("odds 0.41"), orders.OfType<PostureOrder>().Last().Reason);

        GroupPicture attack = Group(2, BattleIntent.Attack);
        orders = BattleCommander.Plan(Picture(10, new[] { attack }, cv, escorts[0]), null, new CommanderMemory());
        Assert.True(PostureOf(orders, 2) == Posture.StandOff, $"on an attack at odds 0.69: stands off ({Said(orders)})");
        MoveOrder move = orders.OfType<MoveOrder>().Single();
        Assert.InRange(GeoPoint.DistanceNm(move.To, cv.Position), 255, 265, "opens to beyond the carrier's reach (nm)");
        Assert.True(orders.OfType<PostureOrder>().Last().Reason.Contains("opens to 260 nm"), orders.OfType<PostureOrder>().Last().Reason);
    }

    // A strong SAG (three ships rated 3/6) sent after a lone gunboat 120 nm off: odds 9, it closes at Ahead Full to 52 nm of it (its
    // 65 nm missiles' 0.8), on the line from it, radars on (the generic doctrine radiates to attack); and it is in the fight.
    public static void AStrongSagClosesOnAWeakContact()
    {
        GroupPicture sag = Group(1, BattleIntent.Attack, "Generic", Ship("a", 3, 6), Ship("b", 3, 6), Ship("c", 3, 6));
        ContactPicture gunboat = Contact("pg", 120, Gunboat, reach: 12);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { sag }, gunboat), null, memory);
        Assert.True(PostureOf(orders, 1) == Posture.Close, $"closes ({Said(orders)})");
        MoveOrder move = orders.OfType<MoveOrder>().Single();
        Assert.True(move.Telegraph == BattleOrders.AheadFull, "at Ahead Full");
        Assert.InRange(GeoPoint.DistanceNm(move.To, gunboat.Position), 51.5, 52.5, "to 52 nm of it (nm)");
        Assert.InRange(GeoPoint.DistanceNm(move.To, Here), 67, 69, "on the line between them (nm from the SAG)");
        Assert.True(orders.OfType<EmconOrder>().Single().Mode == Emcon.Radiate, "radars on to attack");
        Assert.True(memory.Engaged.Contains(1), "sent at us: in the fight (BattleExit.InTheFight)");

        // (The same look again: nothing new to order; the gunboat 15 nm further on: re-aimed.)
        orders = BattleCommander.Plan(Picture(6, new[] { sag }, gunboat), null, memory);
        Assert.True(orders.Count == 0, $"nothing new: no order ({Said(orders)})");
        orders = BattleCommander.Plan(Picture(7, new[] { sag }, Contact("pg", 135, Gunboat, reach: 12)), null, memory);
        Assert.True(orders.OfType<MoveOrder>().Count() == 1 && !orders.OfType<PostureOrder>().Any(), $"the target moved: re-aimed ({Said(orders)})");
    }

    // (A group keeps its campaign task but may drop it to attack when the odds are good) A group in transit (65 nm missiles,
    // the generic doctrine's 40 nm opportunity reach: 105 nm) pounces on a weak contact 90 nm off; not one 150 nm off; nor one 90 nm off
    // at odds 1.57, enough for an attack (1.4) but not for a target of opportunity (1.8): it keeps its task.
    public static void AGroupInTransitPouncesOnlyWithinReachAndAtGoodOdds()
    {
        GroupPicture transit = Group(1, BattleIntent.Transit);
        IReadOnlyList<CommandOrder> near = BattleCommander.Plan(Picture(5, new[] { transit }, Contact("pg", 90, Gunboat, reach: 12)), null, new CommanderMemory());
        Assert.True(PostureOf(near, 1) == Posture.Close, $"a weak contact 90 nm off: pounces ({Said(near)})");
        IReadOnlyList<CommandOrder> far = BattleCommander.Plan(Picture(5, new[] { transit }, Contact("pg", 150, Gunboat, reach: 12)), null, new CommanderMemory());
        Assert.True(PostureOf(far, 1) == Posture.Transit && !far.Any(CommandOrders.Moves), $"150 nm off: keeps its task ({Said(far)})");
        // (Its two ships 2 × 5.5 = 11 against 7: 1.57.)
        IReadOnlyList<CommandOrder> even = BattleCommander.Plan(Picture(5, new[] { transit }, Contact("dd", 90, new AutoResolve.Rating(2, 6, 0, 0), reach: 30)), null, new CommanderMemory());
        Assert.True(PostureOf(even, 1) == Posture.Transit && !even.Any(CommandOrders.Moves), $"odds 1.57: keeps its task ({Said(even)})");
        // (On an attack those odds close.)
        IReadOnlyList<CommandOrder> attack = BattleCommander.Plan(Picture(5, new[] { Group(2, BattleIntent.Attack) }, Contact("dd", 90, new AutoResolve.Rating(2, 6, 0, 0), reach: 30)), null, new CommanderMemory());
        Assert.True(PostureOf(attack, 2) == Posture.Close, $"on an attack: closes ({Said(attack)})");
    }

    // (Earlier rules, kept: convoys and landing ships never attack; a convoy's escort keeps its 12 nm leash) ((Package L2)
    // Convoys and landings are the commander's now (BattlePictures.Commands), with their own posture: a gunboat 30 nm off, weaker than
    // either, is never gone for: each presses on (no move, no target); a group it doesn't command gets no order whatever it sees.) A group
    // with no business fighting (a scout) never attacks: it leaves once its side knows of us. An escort group closes only within its
    // convoy's leash.
    public static void ConvoysAndLandingsNeverAttack()
    {
        var convoy = new TaskForce { Id = 31, Name = "Convoy", SideId = "red", Convoy = new Convoy() };
        var landing = new TaskForce { Id = 32, Name = "Landing", SideId = "red" };
        var sag = new TaskForce { Id = 33, Name = "SAG", SideId = "red" };
        BattleUnit Unit(TaskForce taskForce, BattleIntent intent, BattleUnitKind kind = BattleUnitKind.Ship) =>
            new BattleUnit { Tag = $"t{taskForce.Id}{kind}", SideId = "red", Kind = kind, TaskForce = taskForce, GroupId = taskForce.Id, Intent = intent, UnitIni = "wp_dd_kashin" };
        Assert.True(BattlePictures.Commands(Unit(convoy, BattleIntent.Withdraw)) && BattlePictures.Commands(Unit(landing, BattleIntent.Land)),
                    "(package L2) a convoy and a landing are the commander's");
        Assert.True(BattlePictures.Commands(Unit(sag, BattleIntent.Hold)) && !BattlePictures.Commands(Unit(sag, BattleIntent.Hold, BattleUnitKind.Submarine)),
                    "a surface group is; its submarines aren't (package D)");

        GroupPicture convoyGroup = Group(31, BattleIntent.Withdraw);
        convoyGroup.Convoy = true;
        convoyGroup.Objective = new GroupObjective { Kind = ObjectiveKind.Convoy, Position = GeoPoint.Offset(Here, 270, 200), Name = "Naha" };
        GroupPicture landingGroup = Group(32, BattleIntent.Land);
        landingGroup.Landing = true;
        landingGroup.Objective = new GroupObjective { Kind = ObjectiveKind.Landing, Position = GeoPoint.Offset(Here, 270, 60), Name = "Sasebo" };
        GroupPicture uncommanded = Group(36, BattleIntent.Hold);
        uncommanded.Commanded = false;
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { convoyGroup, landingGroup, uncommanded }, Contact("pg", 30, Gunboat, reach: 12)), null, new CommanderMemory());
        Assert.True(!orders.Any(o => CommandOrders.Moves(o)) && !orders.OfType<PostureOrder>().Any(o => o.To != Posture.Transit) && !orders.Any(o => o.GroupId == 36),
                    $"the convoy and the landing press on, never go for the gunboat 30 nm off; no order for a group not commanded ({Said(orders)})");

        GroupPicture scout = Group(34, BattleIntent.Withdraw);
        scout.Why = BreakAway.Scout;
        var memory = new CommanderMemory();
        orders = BattleCommander.Plan(Picture(5, new[] { scout }), null, memory);
        Assert.True(PostureOf(orders, 34) == Posture.Transit && !orders.Any(CommandOrders.Moves), "a scout, its side knowing of nothing: on its way out");
        Assert.True(orders.OfType<EmconOrder>().Single().Mode == Emcon.Silent, "silent while its side knows of nothing (the generic doctrine)");
        orders = BattleCommander.Plan(Picture(6, new[] { scout }, Contact("pg", 30, Gunboat, reach: 12)), null, memory);
        Assert.True(PostureOf(orders, 34) == Posture.Withdraw && orders.OfType<WithdrawOrder>().Single().Telegraph == BattleCommander.Flank && memory.Of(34).Final,
                    $"a gunboat found: it leaves at flank for good, never pounces ({Said(orders)})");

        // An escort group 5 nm east of its convoy: a gunboat 75 nm off the convoy (within its 12 nm leash and its 65 nm missiles) is gone
        // for, the aim (52 nm short of it, 23 nm from the convoy) pulled in to the leash; one 105 nm off the convoy isn't.
        GroupPicture escort = Group(35, BattleIntent.Escort, "Generic", Ship("e1", 3, 6), Ship("e2", 3, 6));
        escort.GuardAt = GeoPoint.Offset(Here, 270, 5);
        escort.Guards = 31;
        orders = BattleCommander.Plan(Picture(5, new[] { escort }, Contact("pg", 70, Gunboat, reach: 12)), null, new CommanderMemory());
        MoveOrder leash = orders.OfType<MoveOrder>().Single();
        Assert.True(PostureOf(orders, 35) == Posture.Close && Math.Abs(GeoPoint.DistanceNm(leash.To, escort.GuardAt.Value) - ConvoyHelm.LeashNm) < 0.1
                    && orders.OfType<PostureOrder>().Last().Reason.Contains("leash"),
                    $"the escort closes, on its convoy's 12 nm leash ({GeoPoint.DistanceNm(leash.To, escort.GuardAt.Value):0.0} nm)");
        orders = BattleCommander.Plan(Picture(5, new[] { escort }, Contact("pg", 100, Gunboat, reach: 12)), null, new CommanderMemory());
        Assert.True(PostureOf(orders, 35) == Posture.Hold && !orders.Any(CommandOrders.Moves), $"100 nm off: it stays with its convoy ({Said(orders)})");
    }

    // Hysteresis and the dwell (the generic doctrine: closes at 1.4, stays down to 1.25, dwell 8 min): a SAG closing at odds 2 (t 0)
    // still closes at t 2 with the odds at 1.1 (within the dwell); at t 20, odds 1.3, it still closes (hysteresis); at t 21, 1.1, it
    // stands off. Overwhelming odds against it (0.2) within the dwell: it leaves at once.
    public static void NoFlipFlopWithinTheDwell()
    {
        GroupPicture sag = Group(1, BattleIntent.Attack, "Generic", Ship("a", 3, 6), Ship("b", 3, 6));
        // (Its strength: 2 × 7.5 = 15. A contact of strength s: a rating s/1 ASuW with no AAW.)
        ContactPicture Of(double odds, double nm = 80) => Contact("dd", nm, new AutoResolve.Rating(0, (int)Math.Round(15 / odds), 0, 0), reach: 30);
        var memory = new CommanderMemory();
        Assert.True(PostureOf(BattleCommander.Plan(Picture(0, new[] { sag }, Of(2)), null, memory), 1) == Posture.Close, "t 0, odds 2: closes");
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(2, new[] { sag }, Of(15 / 14.0)), null, memory);
        Assert.True(memory.Of(1).Posture == Posture.Close && PostureOf(orders, 1) == null, $"t 2, odds 1.07: still closing, within its dwell ({Said(orders)})");
        orders = BattleCommander.Plan(Picture(20, new[] { sag }, Of(15 / 12.0)), null, memory);
        Assert.True(memory.Of(1).Posture == Posture.Close, $"t 20, odds 1.25: still closing (hysteresis down to 1.25) ({Said(orders)})");
        orders = BattleCommander.Plan(Picture(21, new[] { sag }, Of(15 / 14.0)), null, memory);
        Assert.True(memory.Of(1).Posture == Posture.StandOff, $"t 21, odds 1.07: stands off ({Said(orders)})");
        Assert.True(BattleCommander.Plan(Picture(22, new[] { sag }, Of(2)), null, memory).Count == 0 && memory.Of(1).Posture == Posture.StandOff,
                    "t 22, odds 2 again: held by the dwell, standing off");

        var urgent = new CommanderMemory();
        BattleCommander.Plan(Picture(0, new[] { sag }, Of(2)), null, urgent);
        orders = BattleCommander.Plan(Picture(1, new[] { sag }, Of(0.2, 40)), null, urgent);
        Assert.True(urgent.Of(1).Posture == Posture.Withdraw, $"t 1, odds 0.2: leaves at once, dwell or not ({Said(orders)})");
    }

    // A target lost (its track gone from the table) is searched for where it was last seen, for the doctrine's 30 minutes, then the group
    // goes back to its plan (its search box: a ReturnOrder to where it holds, round its loop). An escort group more than its
    // convoy's leash from the convoy sails for where the convoy is now; a breaking-away group that is hit leaves at once.
    public static void ALostTargetIsSearchedForThenTheTaskResumes()
    {
        GroupPicture sag = Group(1, BattleIntent.Attack, "Generic", Ship("a", 3, 6), Ship("b", 3, 6));
        var memory = new CommanderMemory();
        ContactPicture gunboat = Contact("pg", 80, Gunboat, reach: 12);
        BattleCommander.Plan(Picture(0, new[] { sag }, gunboat), null, memory);
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(2, new[] { sag }), null, memory);
        Assert.True(PostureOf(orders, 1) == Posture.Search && orders.OfType<MoveOrder>().Single().To.Equals(gunboat.Position),
                    $"lost: searched for where it was last seen ({Said(orders)})");
        Assert.True(BattleCommander.Plan(Picture(20, new[] { sag }), null, memory).Count == 0, "20 min on: still searching");
        orders = BattleCommander.Plan(Picture(33, new[] { sag }), null, memory);
        ReturnOrder back = orders.OfType<ReturnOrder>().SingleOrDefault();
        Assert.True(memory.Of(1).Posture == Posture.Search && back != null && back.Loop.SequenceEqual(sag.HoldLoop) && back.HoldsAt.Equals(sag.HoldsAt),
                    $"30 min on: back to its plan's box ({Said(orders)})");

        GroupPicture escort = Group(2, BattleIntent.Escort);
        escort.GuardAt = GeoPoint.Offset(Here, 0, 30);
        orders = BattleCommander.Plan(Picture(0, new[] { escort }), null, new CommanderMemory());
        Assert.True(PostureOf(orders, 2) == Posture.Hold && orders.OfType<MoveOrder>().Single().To.Equals(escort.GuardAt.Value)
                    && orders.OfType<MoveOrder>().Single().Telegraph == BattleOrders.AheadFull, $"30 nm from its convoy: sails for it ({Said(orders)})");
        // (The convoy sailing north at 12 kn: met where it will be, led along its course for as long as getting there takes, an hour at
        // 30 kn, LeadMinutes (30) at most: 6 nm ahead.)
        escort.GuardCourseDeg = 0;
        escort.GuardSpeedKn = 12;
        MoveOrder meet = BattleCommander.Plan(Picture(0, new[] { escort }), null, new CommanderMemory()).OfType<MoveOrder>().Single();
        Assert.InRange(GeoPoint.DistanceNm(meet.To, escort.GuardAt.Value), 5.9, 6.1, "led 30 min along its course (nm ahead of it)");
        Assert.True(Math.Abs(GeoPoint.BearingDeg(escort.GuardAt.Value, meet.To)) < 1 || Math.Abs(GeoPoint.BearingDeg(escort.GuardAt.Value, meet.To) - 360) < 1, "ahead of it, north");

        GroupPicture homeward = Group(3, BattleIntent.Withdraw);
        homeward.Why = BreakAway.HeadingHome;
        homeward.Units[0].BattleDamage = 0.1;
        orders = BattleCommander.Plan(Picture(0, new[] { homeward }), null, new CommanderMemory());
        Assert.True(PostureOf(orders, 3) == Posture.Withdraw && orders.OfType<PostureOrder>().Last().Reason.Contains("hit"), $"heading home, hit: leaves ({Said(orders)})");
    }

    // An unidentified surface contact is taken for the median class of its side (BattlePictures.Unknown) times the doctrine's
    // UnknownFactor, and reaches at least as far: never weaker than that, whatever it really is. A modest SAG that would close on an
    // identified gunboat shadows the same contact unidentified (to identify it). On the test campaign, blue's median warship stands in.
    public static void AnUnidentifiedContactIsWeighedConservatively()
    {
        var picture = Picture(5, new GroupPicture[0]);
        picture.UnknownSurface = new ContactEstimate { Rating = Escort, ReachNm = 65 };
        ContactPicture unknown = Contact("x", 50, null), gunboat = Contact("x", 50, Gunboat, reach: 12);
        Doctrine generic = Doctrine.Generic;
        Assert.True(BattleOdds.Strength(unknown, picture, generic) >= BattleOdds.Strength(Escort) * generic.UnknownFactor - 1e-9
                    && BattleOdds.Strength(unknown, picture, generic) > BattleOdds.Strength(gunboat, picture, generic), "weighed as the median class times 1.25, more than the gunboat it is");
        Assert.True(BattleOdds.Reach(unknown, picture) >= 65 && BattleOdds.Reach(gunboat, picture) == 12, "reaching as far as the median class");

        // (Its two ships 2 × 5.5 = 11: 3.1 against the gunboat, 1.6 against the stand-in times 1.25; an attack closes at 1.4 either way, a
        // hold's opportunity needs 1.8.)
        GroupPicture holder = Group(1, BattleIntent.Hold);
        picture.Groups.Add(holder);
        picture.Contacts.Add(gunboat);
        Assert.True(PostureOf(BattleCommander.Plan(picture, null, new CommanderMemory()), 1) == Posture.Close, "on station: closes on the identified gunboat");
        picture.Contacts.Clear();
        picture.Contacts.Add(unknown);
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(picture, null, new CommanderMemory());
        Assert.True(PostureOf(orders, 1) == Posture.Shadow, $"the same contact unidentified, inside its reach: shadows it to identify it ({Said(orders)})");
        Assert.InRange(GeoPoint.DistanceNm(orders.OfType<MoveOrder>().Single().To, unknown.Position), 24, 26, "25 nm off (nm)");

        // (The test campaign's catalogue given blue's three warship classes.)
        CampaignSim sim = TestWorld.NewSim(c => c.catalogue.AddRange(new[] { "usn_ff_knox_84", "usn_dd_spruance", "usn_cg_ticonderoga" }
                                                                         .Select(u => new DynamicCampaignMod.Core.Data.CatalogueEntry { unit = u, side = "blue", nation = "US" })));
        ContactEstimate stand = BattlePictures.Unknown(sim.State, sim.Catalog, "blue");
        Assert.True(stand.UnitIni != null && stand.UnitIni == AutoResolve.MedianClass(sim.State, sim.Catalog, "blue", BattleUnitKind.Ship) && stand.Rating.Asuw == 4 && stand.ReachNm >= 65,
                    $"blue's median warship stands in ({stand.UnitIni}, {stand.Rating.Aaw}/{stand.Rating.Asuw}, {stand.ReachNm:0} nm)");
        Assert.True(BattlePictures.Unknown(AiInBattleTests.Calm().State, sim.Catalog, "blue").UnitIni == null, "(none in its catalogue: the default stand-in)");
    }

    // Damage and missiles: a SAG with every odds in its favour leaves for good once its ships have taken the doctrine's share in this
    // battle (the generic 45 %), not for the damage it came in with (60 % carried: it fights); a ship sunk counts whole (a group of four
    // down to one intact ship has taken three quarters); a Soviet one when its last anti-ship missile is gone (not with one left); a US
    // one at a quarter left (its reserve).
    public static void DamageAndMissilesSpentSendAGroupHome()
    {
        ContactPicture gunboat = Contact("pg", 80, Gunboat, reach: 12);
        GroupPicture damaged = Group(1, BattleIntent.Attack, "Generic", Ship("a", 3, 6), Ship("b", 3, 6));
        damaged.Units.ForEach(u => u.Damage = u.BattleDamage = 0.5);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { damaged }, gunboat), null, memory);
        Assert.True(PostureOf(orders, 1) == Posture.Withdraw && memory.Of(1).Final && orders.OfType<PostureOrder>().Last().Reason.Contains("damaged"), Said(orders));
        GroupPicture carried = Group(6, BattleIntent.Attack, "Generic", Ship("c", 3, 6), Ship("d", 3, 6));
        carried.Units.ForEach(u => u.Damage = 0.6);
        Assert.True(PostureOf(BattleCommander.Plan(Picture(5, new[] { carried }, gunboat), null, new CommanderMemory()), 6) == Posture.Close,
                    "60 % carried in, none taken here: it fights");
        GroupPicture mauled = Group(7, BattleIntent.Attack, "Generic", Ship("e", 3, 6));
        mauled.Lost = 3;
        Assert.True(Math.Abs(mauled.Damage - 0.75) < 1e-9 && PostureOf(BattleCommander.Plan(Picture(5, new[] { mauled }, gunboat), null, new CommanderMemory()), 7) == Posture.Withdraw,
                    "three of four sunk, the last intact: 75 %, it leaves");

        GroupPicture Spent(int id, string nation, int left) => Group(id, BattleIntent.Attack, nation, Ship($"{id}a", 3, 6, missiles: 8), Ship($"{id}b", 3, 6, missiles: 8))
            .Also(g => g.Units.ForEach(u => u.Weapons.First(w => w.Kind == WeaponKind.AntiShip).Rounds = left / 2));
        Assert.True(PostureOf(BattleCommander.Plan(Picture(5, new[] { Spent(2, "Soviet", 0) }, gunboat), null, new CommanderMemory()), 2) == Posture.Withdraw,
                    "Soviet, its missiles gone: leaves");
        Assert.True(PostureOf(BattleCommander.Plan(Picture(5, new[] { Spent(3, "Soviet", 2) }, gunboat), null, new CommanderMemory()), 3) == Posture.Close,
                    "Soviet, 2 of 16 left: fights on");
        // ((Package E) The US Navy keeps a quarter back for a second salvo and leaves at a tenth: its reserve kept, it fights on.)
        Assert.True(PostureOf(BattleCommander.Plan(Picture(5, new[] { Spent(4, "US", 4) }, gunboat), null, new CommanderMemory()), 4) != Posture.Withdraw,
                    "US Navy, 4 of 16 left (its quarter in reserve, for a second salvo): fights on");
        Assert.True(PostureOf(BattleCommander.Plan(Picture(5, new[] { Spent(8, "US", 0) }, gunboat), null, new CommanderMemory()), 8) == Posture.Withdraw,
                    "US Navy, none left: leaves");
        Assert.True(PostureOf(BattleCommander.Plan(Picture(5, new[] { Spent(5, "US", 6) }, gunboat), null, new CommanderMemory()), 5) == Posture.Close,
                    "US Navy, 6 of 16 left: fights on");
    }

    // The doctrines on the same picture: an attack at odds 1.25 against an identified cruiser group that out-ranges it closes for the
    // Soviets (1.2) and not for the US Navy (1.3) or the PLAN (1.5); at odds 0.55 the Soviets don't leave (0.5): out-ranged, they trail it
    // as a tattletale, where the US Navy opens the range and the PLAN (0.7) leaves, falling back toward its coast when that isn't toward
    // the enemy. Each nation maps to its table, any other to the generic one.
    public static void DoctrinesDifferOnTheSamePicture()
    {
        // (Its two ships 2 × 5.5 = 11; a cruiser reaching 300 nm with its strength set for the odds.)
        ContactPicture CruiserAt(double odds) => Contact("cg", 120, new AutoResolve.Rating(0, (int)Math.Round(11 / odds), 0, 0), reach: 300);
        Posture? Decided(string nation, double odds, out IReadOnlyList<CommandOrder> orders, GeoPoint? home = null)
        {
            GroupPicture group = Group(1, BattleIntent.Attack, nation);
            group.Home = home;
            orders = BattleCommander.Plan(Picture(5, new[] { group }, CruiserAt(odds)), null, new CommanderMemory());
            return PostureOf(orders, 1);
        }
        Assert.True(Decided("Soviet", 11 / 9.0, out var soviet) == Posture.Close, $"Soviet at 1.22: closes ({Said(soviet)})");
        Assert.True(Decided("US", 11 / 9.0, out var us) == Posture.StandOff, $"US Navy at 1.22: opens the range ({Said(us)})");
        Assert.True(Decided("China", 11 / 9.0, out var plan) == Posture.StandOff, $"PLAN at 1.22: opens the range ({Said(plan)})");
        Assert.True(Decided("Soviet", 0.55, out soviet) == Posture.Shadow && soviet.OfType<PostureOrder>().Last().Reason.Contains("tattletale"),
                    $"Soviet at 0.55: trails it ({Said(soviet)})");
        Assert.True(Decided("US", 0.55, out us) == Posture.Withdraw, $"US Navy at 0.55 (leaves below 0.6): leaves ({Said(us)})");
        GeoPoint west = GeoPoint.Offset(Here, 270, 200);
        Assert.True(Decided("China", 0.55, out plan, west) == Posture.Withdraw && plan.OfType<WithdrawOrder>().Single().Home is GeoPoint going && going.Equals(west),
                    $"PLAN at 0.55: falls back toward its coast ({Said(plan)})");
        Assert.True(Doctrine.Of("Soviet") == Doctrine.Soviet && Doctrine.Of("China") == Doctrine.Chinese && Doctrine.Of("US") == Doctrine.UsNavy
                    && Doctrine.Of("Japan") == Doctrine.Japanese && Doctrine.Of("Australia") == Doctrine.Australian
                    && Doctrine.Of("UK") == Doctrine.Nato && Doctrine.Of("Norway") == Doctrine.Coastal && Doctrine.Of("Iceland") == Doctrine.Generic
                    && Doctrine.Of(null) == Doctrine.Generic, "each nation's table (package E: NATO's, the coastal navies'), the generic for any other");
        Assert.True(Doctrine.All.All(d => d.WithdrawOdds + d.Hysteresis < d.CloseOdds - d.Hysteresis && d.UnknownFactor >= 1), "every table: its bands apart, unknowns never under");
    }

    // The ways on deep water (BattleRoutes): a withdrawal from the Philippine Sea away from a contact to its west ends beyond where the
    // group counts as gone from it, deep all along; a move's way reaches its point on open water; with no threat known, a withdrawal sails
    // the plan's way out; a group back to its plan sails to its hold and round its loop.
    public static void WaysStayInDeepWater()
    {
        NavGrid nav = TestWorld.Nav;
        GroupPicture group = Group(1, BattleIntent.Hold);
        group.ExitAt = GeoPoint.Offset(Here, 0, 150);
        var picture = Picture(5, new[] { group });
        GeoPoint west = GeoPoint.Offset(Here, 270, 60);
        var orders = new List<CommandOrder>
        {
            new WithdrawOrder { GroupId = 1, GroupName = group.Name, Threats = { west }, Telegraph = BattleCommander.Flank, Reason = "test" },
        };
        var dropped = new List<string>();
        WithdrawOrder away = BattleRoutes.Route(nav, picture, orders, null, dropped).OfType<WithdrawOrder>().Single();
        GeoPoint end = away.Way.Last();
        Assert.True(GeoPoint.DistanceNm(end, west) >= BattleExit.GoneNm + BattleOrders.ClearNm - 0.01 && nav.IsOpenWater(end), $"out beyond gone from it ({GeoPoint.DistanceNm(end, west):0} nm)");
        AiInBattleTests.DeepAllAlong(new[] { Here }.Concat(away.Way).ToList(), "the way out");

        MoveOrder move = BattleRoutes.Route(nav, picture, new[] { new MoveOrder { GroupId = 1, GroupName = group.Name, To = GeoPoint.Offset(Here, 45, 50), Telegraph = 4, Reason = "test" } }, null, dropped)
            .OfType<MoveOrder>().Single();
        Assert.True(GeoPoint.DistanceNm(move.Way.Last(), move.To) < 1, "a move reaches its point");
        AiInBattleTests.DeepAllAlong(new[] { Here }.Concat(move.Way).ToList(), "the move");

        WithdrawOrder blind = BattleRoutes.Route(nav, picture, new[] { new WithdrawOrder { GroupId = 1, GroupName = group.Name, ExitAt = group.ExitAt, Telegraph = 5, Reason = "test" } }, null, dropped)
            .OfType<WithdrawOrder>().Single();
        Assert.True(GeoPoint.DistanceNm(blind.Way.Last(), group.ExitAt.Value) < 1, "none known: on its plan's way out");

        ReturnOrder back = BattleRoutes.Route(nav, picture, new[] { new ReturnOrder { GroupId = 1, GroupName = group.Name, HoldsAt = GeoPoint.Offset(Here, 180, 30), Loop = group.HoldLoop.ToList(), Telegraph = 3, Reason = "test" } },
                null, dropped).OfType<ReturnOrder>().Single();
        Assert.True(back.Way.Count >= BattleRoutes.Laps * 2 && back.Way.Skip(back.Way.Count - 2).SequenceEqual(group.HoldLoop), "to its hold, then round its loop");
        Assert.True(dropped.Count == 0, string.Join("; ", dropped));
    }

    // (The 0.23 rule, kept for a side whose ASW commander doesn't run (package D: its hunts take such groups then,
    // BattleSubAswTests): "blockade and hunt groups charge what they detect", our ships or submarines) A blockade with no surface contact charges a submarine its side has classified within 110 nm of where it holds, at
    // Ahead Full on where its table has it, without odds; not one 130 nm off; a group on station (no charge) leaves it to the game.
    public static void AChargingGroupStillChargesASubmarine()
    {
        ContactPicture Boat(double nm) => new ContactPicture
        {
            Key = "ssn", Kind = TrackKind.Submarine, Position = GeoPoint.Offset(Here, 90, nm), Classified = true, Name = "submarine contact", SpeedKn = 0,
        };
        GroupPicture blockade = Group(1, BattleIntent.Hold);
        blockade.Charges = true;
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { blockade }, Boat(60)), null, memory);
        MoveOrder charge = orders.OfType<MoveOrder>().SingleOrDefault();
        Assert.True(PostureOf(orders, 1) == Posture.Close && charge != null && GeoPoint.DistanceNm(charge.To, Boat(60).Position) < 0.1
                    && charge.Telegraph == BattleOrders.ChargeTelegraph && memory.Engaged.Contains(1), $"charges the submarine 60 nm off ({Said(orders)})");
        Assert.True(PostureOf(BattleCommander.Plan(Picture(5, new[] { Group(2, BattleIntent.Hold).Also(g => g.Charges = true) }, Boat(130)), null, new CommanderMemory()), 2)
                    == Posture.Hold, "130 nm from where it holds: holds");
        Assert.True(!BattleCommander.Plan(Picture(5, new[] { Group(3, BattleIntent.Hold) }, Boat(60)), null, new CommanderMemory()).Any(CommandOrders.Moves),
                    "on station, no charge: left to the game");
        // Its side knowing of nothing, a charging group is never silent (its task is to find us: the game's own
        // sweeps and sonars), where a group on station under the same (silent) generic doctrine is.
        IReadOnlyList<CommandOrder> quiet = BattleCommander.Plan(Picture(5, new[] { Group(4, BattleIntent.Hold).Also(g => g.Charges = true), Group(5, BattleIntent.Hold) }), null,
                                                                 new CommanderMemory());
        Assert.True(!quiet.OfType<EmconOrder>().Any(o => o.GroupId == 4) && quiet.OfType<EmconOrder>().Single(o => o.GroupId == 5).Mode == Emcon.Silent,
                    $"the blockade's radars left to the game, the station group silent ({Said(quiet)})");
    }

    // A withdrawing leader left with neither a way nor a course (its way dropped, the keel watch's course let go)
    // is given its way out again every 5 minutes, not every look.
    public static void AWithdrawalAdriftIsGivenAgain()
    {
        GroupPicture leaving = Group(1, BattleIntent.Withdraw);
        leaving.Why = BreakAway.HeadingHome;
        var memory = new CommanderMemory();
        ContactPicture pg = Contact("pg", 60, Gunboat, reach: 12);
        Assert.True(BattleCommander.Plan(Picture(0, new[] { leaving }, pg), null, memory).OfType<WithdrawOrder>().Count() == 1, "it leaves");
        leaving.HasWay = false;
        Assert.True(!BattleCommander.Plan(Picture(2, new[] { leaving }, pg), null, memory).OfType<WithdrawOrder>().Any(), "adrift 2 min on: not yet");
        Assert.True(BattleCommander.Plan(Picture(5, new[] { leaving }, pg), null, memory).OfType<WithdrawOrder>().Count() == 1, "5 min on: given again");
        Assert.True(!BattleCommander.Plan(Picture(6, new[] { leaving }, pg), null, memory).OfType<WithdrawOrder>().Any(), "and not again the minute after");
    }

    // Closing never opens the range: a group whose reach is 300 nm (its carrier's aircraft) 60 nm from a gunboat
    // holds the range there, at Ahead Standard, rather than sail out to 240 nm; 60 nm from a group reaching 100 nm it opens only to just
    // outside that (110 nm), still in its own. And a group with no weapon able to fire at a ship never "closes", whatever the odds.
    public static void ClosingNeverOpensTheRange()
    {
        GroupPicture carrier = Group(1, BattleIntent.Attack, "Generic", Ship("cv", 5, 8, missiles: 0).Also(u => u.AirStrikeNm = 300), Ship("dd", 3, 6));
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { carrier }, Contact("pg", 60, Gunboat, reach: 12)), null, new CommanderMemory());
        MoveOrder hold = orders.OfType<MoveOrder>().Single();
        Assert.True(PostureOf(orders, 1) == Posture.Close && Math.Abs(GeoPoint.DistanceNm(hold.To, Contact("pg", 60, Gunboat).Position) - 60) < 0.5
                    && hold.Telegraph == BattleOrders.AheadStandard && orders.OfType<PostureOrder>().Last().Reason.Contains("holds the range"), Said(orders));
        orders = BattleCommander.Plan(Picture(5, new[] { Group(2, BattleIntent.Attack, "Generic", Ship("cv2", 5, 8, missiles: 0).Also(u => u.AirStrikeNm = 300), Ship("dd2", 3, 6)) },
                                              Contact("cg", 60, new AutoResolve.Rating(0, 2, 0, 0), reach: 100)), null, new CommanderMemory());
        Assert.InRange(GeoPoint.DistanceNm(orders.OfType<MoveOrder>().Single().To, Contact("cg", 60, Gunboat).Position), 109.5, 110.5, "opens to just out of its reach (nm)");
        Assert.True(orders.OfType<PostureOrder>().Last().Reason.Contains("just out of their reach"), Said(orders));

        GroupPicture unarmed = Group(3, BattleIntent.Attack, "Generic", Ship("aux", 3, 6, missiles: 0).Also(u => u.Weapons.Clear()));
        orders = BattleCommander.Plan(Picture(5, new[] { unarmed }, Contact("pg", 60, Gunboat, reach: 12)), null, new CommanderMemory());
        Assert.True(BattleOdds.Reach(unarmed) == 0 && PostureOf(orders, 3) != Posture.Close, $"no weapon at ships: never closes ({Said(orders)})");
    }

    // The edges of a picture: a contact across the antimeridian (the campaign's longitudes run on past 180) is closed on like any other;
    // a new formation leader (the old one sunk) is given the way again; a track gone stale (older than 20 min) is no target, but is
    // what a group leaving runs from when it knows of nothing fresher; a group leaving with nothing known and no way out of its plan's
    // goes to its side's nearest port, whatever its doctrine.
    public static void ThePicturesEdges()
    {
        var west = new GeoPoint(20, 179.6);
        GroupPicture sag = Group(1, BattleIntent.Attack, "Generic", Ship("a", 3, 6, at: west), Ship("b", 3, 6, at: west));
        var across = new ContactPicture { Key = "pg", Kind = TrackKind.Surface, Position = new GeoPoint(20, 181.8), Classified = true, Identified = true, Rating = Gunboat, ReachNm = 12, Name = "pg" };
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { sag }, across), null, memory);
        MoveOrder move = orders.OfType<MoveOrder>().Single();
        double apart = GeoPoint.DistanceNm(west, across.Position);
        Assert.True(apart > 100 && apart < 150 && Math.Abs(GeoPoint.DistanceNm(move.To, across.Position) - 52) < 0.5
                    && Math.Abs(GeoPoint.DistanceNm(move.To, west) - (apart - 52)) < 0.5, $"across 180: closes on it, {apart:0} nm off, to 52 nm ({move.To})");

        sag.Units.Reverse();
        orders = BattleCommander.Plan(Picture(6, new[] { sag }, across), null, memory);
        Assert.True(orders.OfType<MoveOrder>().Count() == 1 && memory.Of(1).LeaderTag == "b", $"a new leader: the way given again ({Said(orders)})");

        GroupPicture holder = Group(2, BattleIntent.Hold);
        ContactPicture stale = Contact("pg", 50, Gunboat, reach: 12).Also(c => c.AgeMinutes = 25);
        orders = BattleCommander.Plan(Picture(30, new[] { holder }, stale), null, new CommanderMemory());
        Assert.True(PostureOf(orders, 2) == Posture.Hold && !orders.Any(CommandOrders.Moves), "a track 25 min stale: no target");
        holder.Units.ForEach(u => u.BattleDamage = 0.5);
        WithdrawOrder away = BattleCommander.Plan(Picture(31, new[] { holder }, stale), null, new CommanderMemory()).OfType<WithdrawOrder>().Single();
        Assert.True(away.Threats.Count == 1 && away.Threats[0].Equals(stale.Position), "leaving, damaged: away from where it was last seen");

        holder.Home = GeoPoint.Offset(Here, 315, 120);
        WithdrawOrder blind = BattleCommander.Plan(Picture(31, new[] { holder }), null, new CommanderMemory()).OfType<WithdrawOrder>().Single();
        Assert.True(blind.Threats.Count == 0 && blind.ExitAt == null && blind.Home == null && blind.Port.Equals(holder.Home), "nothing known, no way out of its plan's: its port");
        WithdrawOrder routed = BattleRoutes.Route(TestWorld.Nav, Picture(31, new[] { holder }), new[] { blind }, null, new List<string>()).OfType<WithdrawOrder>().Single();
        Assert.True(routed.Way?.Count > 0 && GeoPoint.DistanceNm(routed.Way.Last(), holder.Home.Value) < SeaWays.SnapNm + 1, "a deep way there");
    }

    // A carrier's reach is her aircraft's: half the range of an anti-ship loadout (a Tu-22M's 1,200 nm: 600, held to 300); a wing of
    // fighters only strikes nothing.
    public static void ACarriersReachIsHerAircrafts()
    {
        var catalog = new FixedCatalog();
        var strikers = new DynamicCampaignMod.Core.Data.ShipSpec { IniName = "test_cv" };
        strikers.AirGroup.Add(("wp_tu-22m3", 10));
        var fighters = new DynamicCampaignMod.Core.Data.ShipSpec { IniName = "test_cv" };
        fighters.AirGroup.Add(("usn_f-14a", 24));
        Assert.True(BattlePictures.AirStrikeNm(catalog, strikers, null) == BattlePictures.MaxAirStrikeNm && BattlePictures.AirStrikeNm(catalog, fighters, null) == 0,
                    "a strike wing reaches 300 nm, a fighter wing nothing");
        Assert.True(BattlePictures.ReachOf(catalog, "usn_cv_kitty_hawk") == 65, "the fixed catalogue's carrier, no wing: its missiles' 65 nm");
    }

    // (BattleExit.InTheFight) A group on station 60 nm off, never nearer, holding its fire, is gone 35 minutes in, as before; one the
    // commander has sent at us (Readback.SentAtUs) isn't.
    public static void AGroupSentAtUsIsInTheFight()
    {
        GeoPoint knox = new GeoPoint(26, 125), ludas = GeoPoint.Offset(knox, 90, 60);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9601, Point = knox, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = knox, GroupId = 1 });
        plan.Units.Add(new BattleUnit { Tag = "luda", SideId = "red", UnitIni = "plan_dd_luda1", Kind = BattleUnitKind.Ship, Position = ludas, GroupId = 7, Intent = BattleIntent.Hold });
        BattleExit.Readback Read(ICollection<int> sent) => new BattleExit.Readback
        {
            Hours = 35 / 60.0, Alive = plan.Units.ToDictionary(u => u.Tag, u => u.Position), ClosestNm = new Dictionary<int, double> { [7] = 58 },
            LastFiredHours = new Dictionary<int, double>(), SentAtUs = sent,
        };
        Assert.True(BattleExit.EnemyGone(plan, Read(null)) && BattleExit.EnemyGone(plan, Read(new HashSet<int>())), "holding off: gone, as before");
        Assert.True(!BattleExit.EnemyGone(plan, Read(new HashSet<int> { 7 })), "sent at us by its commander: in the fight");
    }

    // (Classic keeps the earlier behaviour, unchanged) With the battle AI off the mission is byte for byte what the writer wrote before
    // the battle AI (fixtures/battle_ai_classic.ini: written by the commit before it, HEAD's MissionWriter of that time compiled on its
    // own; written again only if the plan of this battle changes on purpose); with it on, the same mission with the commanded groups'
    // charge and withdrawal triggers disabled (Disabled=True, the commander's decisions; enabled again should it fail), nothing else.
    // ((0.25, package I) The fixture kept as it was: the classic mission now differs from it by its CrewSkill lines alone, proven line for
    // line, each unit's crew its navy's.)
    // ((1.0.1, the squadron rule for every side) Written again from today's writer, its CrewSkill lines put back as they were (Trained): the
    // frozen campaign's mixed Bear Regiment made two squadrons at its start moved every id by one, this battle's (dcm151 to dcm152) and with it
    // its neutral traffic's draw.)
    public static void TheClassicMissionIsWrittenAsBefore()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        TaskForce eastSea = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(AiInBattleTests.FarOut, 60, 50));
        AiInBattleTests.Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        AiInBattleTests.Tasked(sim, eastSea, new LaneTask { Kind = LaneTask.Scout });
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze, eastSea), AiInBattleTests.Deploy(desron));
        Assert.True(plan.Units.Any(u => u.TaskForce == frunze && u.Charge != null) && plan.Units.Any(u => u.TaskForce == eastSea && u.Retreats),
                    "(a blockade that charges, a scout that withdraws)");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "battle-ai");
        try
        {
            string Text(ICollection<int> commanded)
            {
                string path = MissionWriter.Write(plan, "Battle", folder, null, null, commanded);
                return File.ReadAllText(path);
            }
            string before = Text(null), classic = MissionWriter.Write(plan, "Battle", folder) is string path ? File.ReadAllText(path) : null;            // (Line ends aside: git may store the fixture's either way.)
            string golden = File.ReadAllText(Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "battle_ai_classic.ini")).Replace("\r\n", "\n");
            // ((0.25, package I: crew skill by nation and era always; the classic mission differs from before by its
            // CrewSkill lines only) Line for line the fixture's, but for CrewSkill lines that were Trained: the US destroyers' now Seasoned,
            // the PLAN's Green, the Soviets' Trained as before; every unit's its CrewOf.)
            List<string> now = classic.Replace("\r\n", "\n").Split('\n').ToList(), old = golden.Split('\n').ToList();
            List<int> differ = Enumerable.Range(0, Math.Min(now.Count, old.Count)).Where(i => now[i] != old[i]).ToList();
            // (A deck's wing line may differ by its squadrons' skill parts alone: the carrier's crew, AirWings.WithCrew.)
            string Unskilled(string line) => System.Text.RegularExpressions.Regex.Replace(line, ",(Green|Trained|Seasoned|Veterans|Ultra)(?=\\||$)", "");
            Assert.True(before == classic && now.Count == old.Count && differ.Count > 0
                        && differ.All(i => now[i].StartsWith("CrewSkill=") && old[i] == "CrewSkill=Trained" || !now[i].StartsWith("CrewSkill=") && Unskilled(now[i]) == Unskilled(old[i])),
                        $"the battle AI off: the mission as the writer wrote it before the battle AI, but its CrewSkill lines ({differ.Count} differ: "
                        + string.Join(", ", differ.Take(3).Select(i => $"line {i + 1}: {old[i]} -> {now[i]}")) + ")");
            Dictionary<string, Dictionary<string, string>> sections = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Battle", folder));
            List<(BattleUnit Unit, string Skill)> crews = plan.Units.Select(u => (u, sections.Values.FirstOrDefault(s => s.TryGetValue("CampaignTag", out string t) && t == u.Tag)))
                .Where(x => x.Item2 != null).Select(x => (x.u, x.Item2["CrewSkill"])).ToList();
            Assert.True(crews.Count > 0 && crews.All(c => c.Skill == CrewSkills.Key(MissionWriter.CrewOf(c.Unit)))
                        && crews.Where(c => c.Unit.TaskForce == desron).All(c => c.Skill == "Seasoned") && crews.Where(c => c.Unit.TaskForce == frunze).All(c => c.Skill == "Trained")
                        && crews.Where(c => c.Unit.TaskForce == eastSea).All(c => c.Skill == "Green"),
                        $"each unit's crew by its navy: {string.Join(", ", crews.Select(c => $"{c.Unit.Tag} {c.Unit.Nation} {c.Skill}"))}");
            Assert.True(before.Contains(MissionWriter.Charging) && before.Contains(MissionWriter.Withdrawing), "(classic: a charge, a withdrawal)");
            HashSet<int> commanded = BattlePictures.Commanded(plan);
            Assert.True(commanded.SetEquals(new[] { frunze.Id, eastSea.Id }), "both groups the commander's");
            string ai = Text(commanded);
            List<string> lines = ai.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            Assert.True(string.Join("\n", lines.Where(l => l != MissionWriter.DisabledKey)) == classic.Replace("\r\n", "\n"),
                        "the battle AI on: the classic mission but for its Disabled lines");
            // (Each Disabled line right after the name of one of the commanded groups' charges and withdrawals, and every one of them.)
            List<string> disabled = Enumerable.Range(1, lines.Count - 1).Where(i => lines[i] == MissionWriter.DisabledKey).Select(i => lines[i - 1]).ToList();
            List<string> decided = lines.Where(l => l.StartsWith("Name=") && (l.Contains(MissionWriter.Charging) || l.Contains(MissionWriter.Withdrawing))).ToList();
            Assert.True(disabled.Count == 5 && disabled.SequenceEqual(decided), $"the commanded charges and withdrawal disabled: {string.Join(" / ", disabled)}");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    // The picture of a played battle's side (BattlePictures.Of) on the test campaign: its groups with their plan (intent, charge, hold),
    // its ships rated as auto-resolve rates them with what they fired taken off, the other side only as its table holds it (a track not
    // read is no contact; an unidentified one has no class).
    public static void ThePictureIsWhatTheSideKnows()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        AiInBattleTests.Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
        List<BattleUnit> reds = plan.Units.Where(u => u.TaskForce == frunze).ToList();
        List<BattleUnit> ours = plan.Units.Where(u => u.TaskForce == desron).ToList();
        var units = reds.ToDictionary(u => u.Tag, u => new BattlePictures.UnitRead { Position = u.Position, Leads = u.ShipIndex == 0, Spent = u.ShipIndex == 0 ? new Dictionary<string, int> { ["ssm"] = 8, ["sam"] = 40, ["shell"] = 600 } : null });
        var tracks = new Dictionary<string, BattlePictures.TrackRead>
        {
            [ours[0].Tag] = new BattlePictures.TrackRead { Position = ours[0].Position, Live = true, Classified = true, Identified = true },
            [ours[1].Tag] = new BattlePictures.TrackRead { Position = ours[1].Position, Live = false, SeenMinutes = 2, Classified = true },
        };
        // (Its second ship came in with 30 % damage and has 40 % now: 10 % taken here; its last one sunk.)
        BattleUnit second = reds.First(u => u.ShipIndex == 1), last = reds.OrderBy(u => u.ShipIndex).Last();
        second.Hull.Damage = 0.3;
        units[second.Tag].Damage = 0.4;
        units.Remove(last.Tag);
        BattlePicture picture = BattlePictures.Of(plan, sim.State, sim.Catalog, "red", 10, units, tracks, BattlePictures.Commanded(plan), new HashSet<string> { last.Tag });
        GroupPicture group = picture.Groups.Single();
        Assert.True(group.Commanded && group.Intent == BattleIntent.Hold && group.Charges && group.HoldLoop.Count == 2 && group.Units.Count == reds.Count - 1
                    && group.Leader.Tag == reds.First(u => u.ShipIndex == 0).Tag, "its group, its plan, its leader first");
        Assert.True(Math.Abs(group.Units.Single(u => u.Tag == second.Tag).BattleDamage - 0.1) < 1e-9 && group.Lost == 1
                    && Math.Abs(group.Damage - 1.1 / reds.Count) < 1e-9, $"the damage taken here, the ship sunk whole ({group.Damage:P0})");
        UnitPicture leader = group.Leader;
        // ((0.26, own ratings) A rating stands until that weapon is gone: its anti-ship missiles, SAMs and shells all fired.)
        Assert.True(leader.Weapons.Single(w => w.Ammo == "ssm").Rounds == 0 && leader.Rating.Asuw < group.Units[1].Rating.Asuw,
                    $"its weapons fired: none left, its rating down ({leader.Rating.Asuw} against {group.Units[1].Rating.Asuw})");
        Assert.True(picture.Contacts.Count == 2 && picture.Contacts.All(c => c.Kind == TrackKind.Surface), "only the two ships its table holds");
        ContactPicture identified = picture.Contacts.Single(c => c.Identified), seen = picture.Contacts.Single(c => !c.Identified);
        Assert.True(identified.UnitIni == ours[0].UnitIni && identified.Rating?.Asuw == 4 && identified.ReachNm >= 65 && identified.AgeMinutes == 0,
                    "the identified one as its class");
        Assert.True(seen.UnitIni == null && seen.Rating == null && Math.Abs(seen.AgeMinutes - 8) < 1e-9, "the other unidentified, last live 8 min ago");
    }
}

internal static class BattleAiTestExtensions
{
    public static T Also<T>(this T value, Action<T> act)
    {
        act(value);
        return value;
    }
}
