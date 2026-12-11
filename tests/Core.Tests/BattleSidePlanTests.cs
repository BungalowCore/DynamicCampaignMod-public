using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.25, Battle AI overhaul, package H: the side plan and threat-axis formations)
// On built pictures: the roles by doctrine and picture (the main effort the best placed against the priority target, a screen between the
// enemy and the high-value group, a decoy only with a spare group), their hysteresis and dwell, a support's odds and its place behind its
// main effort, concentration (a rendezvous on deep water, joined, in company, nations), the escorts' threat-axis stations (AAW toward the
// air threat, ASW ahead or toward a submarine, the HVU in the centre, deep water), their hysteresis, none during a defensive turn, one
// picket owner with package E's decoy, the stations given back, and the test report's lines. (The levers: in-game checks.)
internal static class BattleSidePlanTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;
    private static readonly GeoPoint North = GeoPoint.Offset(Here, 0, 100);

    private static UnitPicture Ship(string tag, int aaw, int asuw, int asw = 3, GeoPoint? at = null, ContactRole role = ContactRole.Combatant, double course = 0, double speed = 15)
    {
        var unit = new UnitPicture
        {
            Tag = tag, UnitIni = "x_" + tag, Name = tag, Position = at ?? Here, CourseDeg = course, SpeedKn = speed, MaxSpeedKn = 30,
            Rating = new AutoResolve.Rating(aaw, asuw, asw, 0), Role = role,
        };
        unit.Weapons.Add(new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 8, Full = 8 });
        return unit;
    }

    private static GroupPicture Group(int id, string nation, BattleIntent intent, params UnitPicture[] ships)
    {
        var group = new GroupPicture { Id = id, Name = $"Group {id}", Nation = nation, Intent = intent, Commanded = true, HoldsAt = ships[0].Position, PlanTelegraph = BattleOrders.AheadStandard };
        group.Units.AddRange(ships);
        return group;
    }

    // A group of ships of ASuW `asuw` each, AAW 0 (its strength their sum), at `at`.
    private static GroupPicture Force(int id, string nation, BattleIntent intent, GeoPoint at, params int[] asuw) =>
        Group(id, nation, intent, asuw.Select((s, i) => Ship($"g{id}s{i}", 0, s, at: at)).ToArray());

    // The same with missiles reaching `reach`.
    private static GroupPicture Armed(int id, string nation, GeoPoint at, double reach, params int[] asuw)
    {
        GroupPicture group = Force(id, nation, BattleIntent.Attack, at, asuw);
        foreach (UnitPicture u in group.Units)
            u.Weapons[0].RangeNm = reach;
        return group;
    }

    private static ContactPicture Enemy(string key, GeoPoint at, int aaw = 6, int asuw = 8, TrackKind kind = TrackKind.Surface, ContactRole role = ContactRole.Combatant) =>
        new ContactPicture
        {
            Key = key, Kind = kind, Position = at, Classified = true, Identified = kind == TrackKind.Surface, Rating = kind == TrackKind.Surface ? new AutoResolve.Rating(aaw, asuw, 3, 0) : (AutoResolve.Rating?)null,
            ReachNm = kind == TrackKind.Surface ? 65 : 0, WeaponReachNm = kind == TrackKind.Surface ? 65 : 0, Role = role, Name = key,
        };

    // (The generic doctrine with no concentration: a support's own tests, no pair formed.)
    private static readonly Doctrine NoPairs = Doctrine.Generic.Copy(d => d.ConcentrateNm = 0);

    private static BattlePicture Picture(double minutes, IEnumerable<GroupPicture> groups, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Groups.AddRange(groups);
        picture.Contacts.AddRange(contacts.Where(c => c.Kind != TrackKind.Air));
        picture.AirTracks.AddRange(contacts.Where(c => c.Kind == TrackKind.Air));
        return picture;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static GroupRole Role(CommanderMemory memory, int id) => memory.Side.Of(id).Role;

    private static MoveOrder MoveOf(IEnumerable<CommandOrder> orders, int id) => orders.OfType<MoveOrder>().LastOrDefault(o => o.GroupId == id);

    // (1.) Roles by doctrine and picture: a Soviet side's strongest group, nearest the US surface group, is the main effort; its weakest
    // cheap group, spare (two others to support), feints 90 nm from the target 70 deg off the main axis, radiating; the third supports.
    // Under the generic doctrine (no feint) the cheap group supports too. Of two like groups, the nearer the target is the main effort.
    public static void RolesFollowTheDoctrineAndThePicture()
    {
        ContactPicture sag = Enemy("sag", North);
        GroupPicture[] Side(string nation) => new[]
        {
            Force(1, nation, BattleIntent.Attack, Here, 10, 10, 8),
            Force(2, nation, BattleIntent.Attack, GeoPoint.Offset(Here, 90, 30), 8, 8),
            Force(3, nation, BattleIntent.Attack, GeoPoint.Offset(Here, 270, 30), 5),
        };
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, Side("Soviet"), sag), null, memory);
        Assert.True(Role(memory, 1) == GroupRole.MainEffort && Role(memory, 2) == GroupRole.Support && Role(memory, 3) == GroupRole.Decoy,
                    $"Soviet: the main effort, a support, a decoy ({Said(look.OfType<RoleOrder>())})");
        GeoPoint feint = memory.Side.Of(3).Post.Value;
        double axis = GeoPoint.BearingDeg(North, Here), off = GeoPoint.BearingDeg(North, feint);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(North, feint) - 90) < 0.5 && Math.Abs(((off - axis) % 360 + 540) % 360 - 180 - 70) < 1,
                    $"its feint point 90 nm out, 70 deg off the main axis on its side ({axis:0} -> {off:0})");
        Assert.True(MoveOf(look, 3) is MoveOrder to && GeoPoint.DistanceNm(to.To, feint) < 0.5 && look.OfType<EmconOrder>().Single(o => o.GroupId == 3).Mode == Emcon.Radiate,
                    $"the decoy sails for it radiating ({Said(look.Where(o => o.GroupId == 3))})");
        Assert.True(look.OfType<RoleOrder>().Count() == 3 && !BattleCommander.Plan(Picture(11, Side("Soviet"), sag), null, memory).OfType<RoleOrder>().Any(), "each role told once");

        var generic = new CommanderMemory();
        BattleCommander.Plan(Picture(10, Side("Generic"), sag), null, generic);
        Assert.True(Role(generic, 1) == GroupRole.MainEffort && Role(generic, 3) == GroupRole.Support, "generic: no feint, the cheap group supports");

        var near = new CommanderMemory();
        BattleCommander.Plan(Picture(10, new[] { Force(1, "Generic", BattleIntent.Attack, Here, 10, 10), Force(2, "Generic", BattleIntent.Attack, GeoPoint.Offset(North, 180, 40), 10, 10) }, sag), null, near);
        Assert.True(Role(near, 2) == GroupRole.MainEffort && Role(near, 1) == GroupRole.Support, "of two like groups, the better placed leads");
    }

    // (1.) A US carrier group on hold, a surface group near it and a Soviet group 150 nm off on 045: the surface group screens it (its
    // doctrine screens first), posted 25 nm out on 045 from where the carrier will be, and sails there; it doesn't charge off.
    public static void AScreenStandsBetweenTheEnemyAndTheCarrier()
    {
        GroupPicture cvbg = Group(1, "US", BattleIntent.Hold, Ship("cv", 5, 6, role: ContactRole.Carrier), Ship("cg", 6, 4), Ship("ff", 3, 2));
        GroupPicture sag = Force(2, "US", BattleIntent.Hold, GeoPoint.Offset(Here, 180, 10), 6, 6);
        ContactPicture kirov = Enemy("kirov", GeoPoint.Offset(Here, 45, 150), 8, 10);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { cvbg, sag }, kirov), null, memory);
        RoleMemory screen = memory.Side.Of(2);
        GeoPoint ahead = GeoPoint.Offset(Here, 0, 15 * SidePlan.ScreenLeadMinutes / 60);
        Assert.True(screen.Role == GroupRole.Screen && screen.Of == 1 && Role(memory, 1) == GroupRole.None, $"the surface group screens the carrier's ({Said(look.OfType<RoleOrder>())})");
        Assert.True(Math.Abs(GeoPoint.DistanceNm(ahead, screen.Post.Value) - 25) < 0.3 && Math.Abs(GeoPoint.BearingDeg(ahead, screen.Post.Value) - GeoPoint.BearingDeg(ahead, kirov.Position)) < 1,
                    "its post 25 nm out toward the threat");
        Assert.True(MoveOf(look, 2) is MoveOrder move && GeoPoint.DistanceNm(move.To, screen.Post.Value) < 0.5, $"it sails there ({Said(look.Where(o => o.GroupId == 2))})");
        // (The Soviet side attacks first: its one group is the main effort, not a screen.)
        var red = new CommanderMemory();
        BattleCommander.Plan(Picture(10, new[] { Group(1, "Soviet", BattleIntent.Hold, Ship("kiev", 5, 6, role: ContactRole.Carrier), Ship("slava", 6, 8), Ship("kara", 4, 4)),
                                                 Force(2, "Soviet", BattleIntent.Attack, GeoPoint.Offset(Here, 180, 10), 6, 6) }, kirov), null, red);
        Assert.True(Role(red, 2) == GroupRole.MainEffort, "the VMF: its one fighting group is the main effort");
    }

    // (1.) Hysteresis and dwell: a group better placed by 1.3 times takes the main effort only after the doctrine's dwell; a role told once.
    public static void TheMainEffortIsStickyAndRolesDwell()
    {
        ContactPicture sag = Enemy("sag", North);
        GroupPicture a = Force(1, "Generic", BattleIntent.Attack, Here, 10, 10), b = Force(2, "Generic", BattleIntent.Attack, GeoPoint.Offset(Here, 90, 40), 10, 10);
        var memory = new CommanderMemory();
        BattleCommander.Plan(Picture(10, new[] { a, b }, sag), null, memory);
        Assert.True(Role(memory, 1) == GroupRole.MainEffort && Role(memory, 2) == GroupRole.Support, "the nearer one leads");
        foreach (UnitPicture u in b.Units)
            u.Position = GeoPoint.Offset(North, 180, 20);
        IReadOnlyList<CommandOrder> early = BattleCommander.Plan(Picture(15, new[] { a, b }, sag), null, memory);
        Assert.True(Role(memory, 1) == GroupRole.MainEffort && !early.OfType<RoleOrder>().Any(), $"within the dwell: kept ({Said(early.OfType<RoleOrder>())})");
        IReadOnlyList<CommandOrder> later = BattleCommander.Plan(Picture(23, new[] { a, b }, sag), null, memory);
        Assert.True(Role(memory, 2) == GroupRole.MainEffort && Role(memory, 1) == GroupRole.Support && later.OfType<RoleOrder>().Count() == 2,
                    $"after it: the better placed takes it, once told ({Said(later.OfType<RoleOrder>())})");
        foreach (UnitPicture u in a.Units)
            u.Position = GeoPoint.Offset(North, 180, 22);
        Assert.True(!BattleCommander.Plan(Picture(40, new[] { a, b }, sag), null, memory).OfType<RoleOrder>().Any(), "nearly as well placed: no flip-flop");
    }

    // (1.) A support adds to its main effort's odds (35 nm off: beyond SupportNm, within SupportRoleNm) so that it closes, and closes behind
    // it (no nearer the target than 5 nm inside the main effort's range); while its main effort doesn't close (held by its dwell), it waits.
    public static void ASupportFeedsTheOddsAndClosesBehindTheMainEffort()
    {
        ContactPicture sag = Enemy("sag", North);
        GroupPicture main = Force(1, "Generic", BattleIntent.Attack, GeoPoint.Offset(North, 180, 60), 7, 7);
        GroupPicture support = Force(2, "Generic", BattleIntent.Attack, GeoPoint.Offset(North, 180, 95), 8, 7);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { main, support }, sag), NoPairs, memory);
        Assert.True(Role(memory, 1) == GroupRole.MainEffort && Role(memory, 2) == GroupRole.Support && memory.Side.Pairs.Count == 0, "the main effort and its support (neither can close alone)");
        Assert.True(memory.Of(1).Posture == Posture.Close, $"the main effort closes at 29/11 with its support, 14/11 alone ({Said(look.Where(o => o.GroupId == 1))})");
        Assert.True(memory.Of(2).Posture == Posture.Close && MoveOf(look, 2) is MoveOrder move && GeoPoint.DistanceNm(move.To, North) >= 55 - 0.5,
                    $"the support closes behind it, no nearer than 55 nm ({Said(look.Where(o => o.GroupId == 2))})");

        var held = new CommanderMemory();
        held.Of(1).Posture = Posture.StandOff;
        held.Of(1).Since = 9.5;
        held.Of(1).TargetKey = "sag";
        IReadOnlyList<CommandOrder> waits = BattleCommander.Plan(Picture(10, new[] { main, support }, sag), NoPairs, held);
        Assert.True(held.Of(1).Posture == Posture.StandOff && held.Of(2).Posture == Posture.StandOff
                    && waits.OfType<PostureOrder>().Any(o => o.GroupId == 2 && o.Reason.Contains("isn't closing on it yet")),
                    $"its main effort held standing off, and 15/11 without it: it waits ({Said(waits.OfType<PostureOrder>())})");
    }

    // (1.) No deadlock: a main effort that can't close gives way at once to a group that can, however far; a support
    // strong enough without its main effort, which doesn't close, closes on its own and takes the main effort over at the next look; and the
    // main effort counts a support already closing whatever the distance.
    public static void ASupportNeverWaitsForAMainEffortThatCantClose()
    {
        ContactPicture sag = Enemy("sag", North, 6, 12);
        GroupPicture near = Force(1, "Soviet", BattleIntent.Attack, GeoPoint.Offset(North, 180, 20), 5, 5);
        GroupPicture far = Force(2, "Soviet", BattleIntent.Attack, GeoPoint.Offset(North, 180, 150), 10, 10);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { near, far }, sag), null, memory);
        Assert.True(Role(memory, 2) == GroupRole.MainEffort && memory.Of(2).Posture == Posture.Close,
                    $"10/15 near, 20/15 far: the far group is the main effort and closes ({Said(look.OfType<RoleOrder>())})");

        GroupPicture strong = Force(1, "Soviet", BattleIntent.Attack, GeoPoint.Offset(North, 180, 20), 10, 10);
        var held = new CommanderMemory();
        held.Of(1).Posture = Posture.StandOff;
        held.Of(1).Since = 9.5;
        held.Of(1).TargetKey = "sag";
        IReadOnlyList<CommandOrder> first = BattleCommander.Plan(Picture(10, new[] { strong, far }, sag), null, held);
        Assert.True(Role(held, 1) == GroupRole.MainEffort && held.Of(1).Posture == Posture.StandOff && held.Of(2).Posture == Posture.Close
                    && first.OfType<PostureOrder>().Any(o => o.GroupId == 2 && o.Reason.Contains("takes the main effort over")),
                    $"its main effort held standing off, 20/15 alone: the support closes on its own ({Said(first.OfType<PostureOrder>())})");
        IReadOnlyList<CommandOrder> next = BattleCommander.Plan(Picture(11, new[] { strong, far }, sag), null, held);
        Assert.True(Role(held, 2) == GroupRole.MainEffort && Role(held, 1) == GroupRole.Support, $"and is the main effort from the next look ({Said(next.OfType<RoleOrder>())})");
        Assert.True(!SidePlan.Coming(held, Doctrine.Soviet, far, strong) && SidePlan.Together(held, 1, 2), "130 nm off (beyond twice SupportRoleNm): not counted coming");
        GroupPicture nearer = Force(1, "Soviet", BattleIntent.Attack, GeoPoint.Offset(North, 180, 60), 10, 10);
        Assert.True(SidePlan.Coming(held, Doctrine.Soviet, far, nearer) == (held.Of(1).Posture == Posture.Close), "90 nm off and closing: counted coming");
        // (The group that lost it by the TakeOver doesn't take it back within twice the dwell while the new one
        // closes, though better placed; after it, it may.)
        BattleCommander.Plan(Picture(27, new[] { strong, far }, sag), null, held);
        Assert.True(Role(held, 2) == GroupRole.MainEffort && held.Of(2).Posture == Posture.Close, "within 30 min: kept");
        BattleCommander.Plan(Picture(42, new[] { strong, far }, sag), null, held);
        Assert.True(Role(held, 1) == GroupRole.MainEffort, "after 30 min: the better placed takes it back");
    }

    // (2.) A shorter-ranged support behind a long-ranged main effort: the Sovremenny trails the Kirov while it closes to
    // its Granits' range, then goes in to its own once the Kirov holds there (else it would stop 250 nm off and never fire).
    public static void AShortRangedSupportGoesInOnceItsMainEffortIsInRange()
    {
        ContactPicture cvbg = Enemy("cvbg", North);
        foreach (double kirovNm in new[] { 240.0, 300 })
        {
            GroupPicture kirov = Armed(1, "Soviet", GeoPoint.Offset(North, 180, kirovNm), 300, 10, 10);
            GroupPicture sovremenny = Armed(2, "Soviet", GeoPoint.Offset(North, 180, kirovNm + 20), 65, 4, 4, 4);
            var memory = new CommanderMemory();
            IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { kirov, sovremenny }, cvbg), null, memory);
            Assert.True(Role(memory, 1) == GroupRole.MainEffort && Role(memory, 2) == GroupRole.Support && memory.Of(1).Posture == Posture.Close && memory.Of(2).Posture == Posture.Close,
                        $"the Kirov leads and closes, the Sovremenny supports ({Said(look.OfType<PostureOrder>())})");
            double aim = GeoPoint.DistanceNm(MoveOf(look, 2).To, North);
            if (kirovNm < 255)
                Assert.True(Math.Abs(aim - 65 * 0.85) < 0.5, $"the Kirov in its range ({kirovNm} nm): the Sovremenny in to its own, {aim:0} nm");
            else
                Assert.True(aim >= kirovNm - SidePlan.SupportAbreastNm - 0.5, $"the Kirov still closing ({kirovNm} nm): the Sovremenny behind it, {aim:0} nm");
        }
    }

    // (3.) A support's target of opportunity in its own reach is fought as any group's: no waiting for its main effort,
    // which goes for the side's target (the carrier) elsewhere.
    public static void ASupportsTargetOfOpportunityIsNotHeldBack()
    {
        ContactPicture carrier = Enemy("cv", North, role: ContactRole.Carrier);
        GroupPicture main = Force(1, "Soviet", BattleIntent.Attack, Here, 10, 10, 10);
        GroupPicture support = Force(2, "Soviet", BattleIntent.Attack, GeoPoint.Offset(Here, 90, 40), 10, 10);
        ContactPicture frigate = Enemy("frigate", GeoPoint.Offset(support.Position, 90, 10), 1, 2);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { main, support }, carrier, frigate), null, memory);
        Assert.True(memory.Side.TargetKey == "cv" && Role(memory, 2) == GroupRole.Support && memory.Of(2).Posture == Posture.Close && memory.Of(2).TargetKey == "frigate"
                    && !look.OfType<PostureOrder>().Any(o => o.GroupId == 2 && o.Reason.Contains("waits")),
                    $"the support takes the frigate in its reach ({Said(look.OfType<PostureOrder>())})");
    }

    // (1.) A decoy only with a spare group: a main effort too weak alone with one other group keeps it as support (or pairs with it); a decoy
    // under attack leaves early, its feint spent for the battle.
    public static void ADecoyNeedsASpareGroupAndLeavesEarly()
    {
        ContactPicture sag = Enemy("sag", North);
        var memory = new CommanderMemory();
        BattleCommander.Plan(Picture(10, new[] { Force(1, "Soviet", BattleIntent.Attack, Here, 5, 5), Force(3, "Soviet", BattleIntent.Attack, GeoPoint.Offset(Here, 270, 30), 4) }, sag), null, memory);
        Assert.True(Role(memory, 3) != GroupRole.Decoy, $"no spare group: no decoy ({Role(memory, 3)})");

        GroupPicture decoy = Force(3, "Soviet", BattleIntent.Attack, GeoPoint.Offset(Here, 270, 30), 5);
        GroupPicture[] side = { Force(1, "Soviet", BattleIntent.Attack, Here, 10, 10, 8), decoy };
        var spare = new CommanderMemory();
        BattleCommander.Plan(Picture(10, side, sag), null, spare);
        Assert.True(Role(spare, 3) == GroupRole.Decoy, "the main effort strong enough alone: the cheap group is spare, it feints");
        decoy.Units[0].Inbound = 1;
        IReadOnlyList<CommandOrder> attacked = BattleCommander.Plan(Picture(12, side, sag), null, spare);
        Assert.True(spare.Of(3).Posture == Posture.Withdraw && spare.Side.Of(3).FeintSpent, $"under attack: it leaves early ({Said(attacked.Where(o => o.GroupId == 3))})");
        decoy.Units[0].Inbound = 0;
        BattleCommander.Plan(Picture(40, side, sag), null, spare);
        Assert.True(Role(spare, 3) != GroupRole.Decoy, "its feint spent: never again");

        // ((8.) A feint ends once its side's salvo is away; a decoy is never sent at us (it doesn't hold the battle open).)
        GroupPicture second = Force(3, "Soviet", BattleIntent.Attack, GeoPoint.Offset(Here, 270, 30), 5);
        GroupPicture[] again = { Force(1, "Soviet", BattleIntent.Attack, Here, 10, 10, 8), second };
        // (No decoy picked once a salvo on the target is away.)
        var late = new CommanderMemory();
        late.SalvoCount["sag"] = 2;
        BattleCommander.Plan(Picture(10, again, sag), null, late);
        Assert.True(Role(late, 3) != GroupRole.Decoy, "a salvo already away: no decoy");
        var salvo = new CommanderMemory();
        BattleCommander.Plan(Picture(10, again, sag), null, salvo);
        Assert.True(Role(salvo, 3) == GroupRole.Decoy && !salvo.Engaged.Contains(3), "feinting, not counted sent at us");
        salvo.SalvoCount["sag"] = 1;
        BattleCommander.Plan(Picture(11, again, sag), null, salvo);
        Assert.True(salvo.Side.Of(3).FeintSpent && salvo.Side.Of(3).SpentWhy.Contains("salvo is away"), "the salvo away: its feint over");
        IReadOnlyList<CommandOrder> after = BattleCommander.Plan(Picture(12, again, sag), null, salvo);
        Assert.True(Role(salvo, 3) != GroupRole.Decoy && after.OfType<RoleOrder>().Any(o => o.GroupId == 3 && o.Reason.Contains("salvo is away")),
                    $"its role ends, told why ({Said(after.OfType<RoleOrder>())})");
    }

    // (2.) Concentration: two weak groups 40 nm apart (0.91 and 0.73 alone, 1.64 together, generic close at 1.4) join at a rendezvous between
    // them on deep water (the middle is shallow), both sail there; within 3 nm they are joined and the partner takes its lead's decision,
    // 2 nm off its aim. Of two nations that may not join (the US and the Soviet Union), none; the Soviets and the PLAN may.
    public static void WeakGroupsConcentrateOnDeepWaterThenEngage()
    {
        ContactPicture sag = Enemy("sag", North);
        GroupPicture lead = Force(1, "Generic", BattleIntent.Attack, GeoPoint.Offset(Here, 270, 20), 5, 5);
        GroupPicture partner = Force(2, "Generic", BattleIntent.Attack, GeoPoint.Offset(Here, 90, 20), 4, 4);
        var memory = new CommanderMemory();
        BattlePicture Shallow(double minutes)
        {
            BattlePicture p = Picture(minutes, new[] { lead, partner }, sag);
            p.Water = at => GeoPoint.DistanceNm(at, Here) < 6 ? 8 : 200;
            return p;
        }
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Shallow(10), null, memory);
        PairMemory pair = memory.Side.Pairs.Single();
        Assert.True(pair.Lead == 1 && pair.Follower == 2 && !pair.Joined && look.OfType<PairOrder>().Count() == 1, $"a pair, the stronger leading ({Said(look.OfType<PairOrder>())})");
        Assert.True(GeoPoint.DistanceNm(pair.Rendezvous, Here) >= 6 + SidePlan.RoomNm && GeoPoint.DistanceNm(pair.Rendezvous, Here) <= 12, $"its rendezvous off the shallows, between them ({pair.Rendezvous})");
        Assert.True(MoveOf(look, 1) is MoveOrder a && MoveOf(look, 2) is MoveOrder b && GeoPoint.DistanceNm(a.To, pair.Rendezvous) < 0.1 && GeoPoint.DistanceNm(b.To, pair.Rendezvous) < 0.1,
                    $"both sail to it ({Said(look.OfType<MoveOrder>())})");
        foreach (UnitPicture u in lead.Units)
            u.Position = GeoPoint.Offset(pair.Rendezvous, 270, 1);
        foreach (UnitPicture u in partner.Units)
            u.Position = GeoPoint.Offset(pair.Rendezvous, 90, 1);
        IReadOnlyList<CommandOrder> joined = BattleCommander.Plan(Shallow(40), null, memory);
        Assert.True(pair.Joined && joined.OfType<PairOrder>().Any(o => o.Joined), "joined within 3 nm");
        Assert.True(memory.Of(1).Posture == Posture.Close && memory.Of(2).Posture == Posture.Close && MoveOf(joined, 1) is MoveOrder l && MoveOf(joined, 2) is MoveOrder f
                    && Math.Abs(GeoPoint.DistanceNm(l.To, f.To) - SidePlan.PairStationNm) < 0.1,
                    $"together they close, the partner 2 nm off its lead's aim ({Said(joined.Where(o => o.GroupId <= 2))})");
        // ((6.) Parted, the two aren't paired again for 20 min.)
        foreach (UnitPicture u in partner.Units)
            u.Position = GeoPoint.Offset(lead.Position, 90, 70);
        Assert.True(BattleCommander.Plan(Shallow(41), null, memory).OfType<PairOrder>().Any(o => o.Parted) && memory.Side.Pairs.Count == 0, "70 nm apart: they part");
        foreach (UnitPicture u in partner.Units)
            u.Position = GeoPoint.Offset(lead.Position, 90, 30);
        Assert.True(!BattleCommander.Plan(Shallow(42), null, memory).OfType<PairOrder>().Any() && memory.Side.Pairs.Count == 0, "back within reach a minute later: no pair yet");
        Assert.True(BattleCommander.Plan(Shallow(62), null, memory).OfType<PairOrder>().Any(o => !o.Parted) && memory.Side.Pairs.Count == 1, "20 min after: paired again");

        var mixed = new CommanderMemory();
        BattleCommander.Plan(Picture(10, new[] { Force(1, "US", BattleIntent.Attack, GeoPoint.Offset(Here, 270, 20), 5, 5), Force(2, "Soviet", BattleIntent.Attack, GeoPoint.Offset(Here, 90, 20), 4, 4) }, sag),
                             Doctrine.Generic, mixed);
        Assert.True(mixed.Side.Pairs.Count == 0, "the US and the Soviet Union: no pair");
        Assert.True(Doctrine.MayJoin("SOVIET", "CHINA") && Doctrine.MayJoin("UK", "NETHERLANDS") && !Doctrine.MayJoin("US", "JAPAN") && !Doctrine.MayJoin("US", "SOVIET"),
                    "the Soviets with the PLAN, NATO's navies together, not the US with the JMSDF");
        var landing = new GroupPicture { Id = 9, Name = "Landing", Nation = "Generic", Intent = BattleIntent.Transit, Landing = true, HoldsAt = Here };
        landing.Units.Add(Ship("lst", 1, 1, role: ContactRole.Amphibious));
        Assert.True(!SidePlan.Fighting(Picture(10, new[] { lead, landing }, sag), new CommanderMemory()).Contains(landing), "a landing is never one of its fighting groups");
    }

    private static GroupPicture Kiev() => Group(1, "Soviet", BattleIntent.Hold, Ship("kiev", 5, 6, role: ContactRole.Carrier), Ship("slava", 6, 8, 2), Ship("kara", 4, 4, 2),
                                                Ship("udaloy", 2, 2, 6), Ship("krivak", 1, 2, 4));

    // (3.) Threat-axis stations: a Kiev group with a raid 100 nm off on 090: its best AAW ship 3 nm out on 090, the next its picket 15 nm out
    // on it, the ASW ships 5 nm ahead (35 deg apart); a torpedo datum on 200: the ASW ships toward it. Over shallow water the picket is
    // pulled in.
    public static void EscortsStationOnTheThreatAxis()
    {
        ContactPicture raid = Enemy("raid", GeoPoint.Offset(Here, 90, 100), kind: TrackKind.Air);
        var memory = new CommanderMemory();
        StationOrder order = BattleCommander.Plan(Picture(10, new[] { Kiev() }, raid), null, memory).OfType<StationOrder>().Single();
        StationSlot Slot(StationOrder o, string tag) => o.Slots.Single(s => s.Tag == tag);
        Assert.True(Slot(order, "slava") is StationSlot inner && inner.TrueBearing && Math.Abs(inner.Deg - 90) < 1 && inner.Nm == 3 && inner.Job == "inner AAW"
                    && Slot(order, "kara") is StationSlot picket && picket.TrueBearing && Math.Abs(picket.Deg - 90) < 1 && picket.Nm == 15 && picket.Job == "AAW picket",
                    $"AAW toward the raid ({order.Describe()})");
        Assert.True(Slot(order, "udaloy") is StationSlot ahead && !ahead.TrueBearing && ahead.Deg < 0.5 && ahead.Nm == 5
                    && Slot(order, "krivak") is StationSlot wing && !wing.TrueBearing && Math.Abs(wing.Deg - 325) < 0.5 && order.Slots.All(s => s.Tag != "kiev"),
                    "ASW ahead on the course, the carrier the centre");

        BattlePicture subs = Picture(10, new[] { Kiev() }, raid);
        subs.SubDatums.Add(new ContactPicture { Key = "datum", Kind = TrackKind.Submarine, Position = GeoPoint.Offset(Here, 200, 20), Classified = true });
        StationOrder hunted = BattleCommander.Plan(subs, null, new CommanderMemory()).OfType<StationOrder>().Single();
        Assert.True(Slot(hunted, "udaloy") is StationSlot toward && toward.TrueBearing && Math.Abs(toward.Deg - 200) < 1 && Math.Abs(Slot(hunted, "krivak").Deg - 165) < 1,
                    $"ASW toward the submarine ({hunted.Describe()})");

        BattlePicture shoal = Picture(10, new[] { Kiev() }, raid);
        shoal.Water = p => GeoPoint.DistanceNm(p, Here) > 8 && GeoPoint.BearingDeg(Here, p) is double b && b > 45 && b < 135 ? 5 : 200;
        StationOrder pulled = BattleCommander.Plan(shoal, null, new CommanderMemory()).OfType<StationOrder>().Single();
        Assert.True(Slot(pulled, "kara").Nm <= 7.5 + 1e-9 && shoal.Deep(GeoPoint.Offset(Here, 90, Slot(pulled, "kara").Nm)), $"the picket pulled in off the shallows ({pulled.Describe()})");
    }

    // (3.) Their hysteresis: not again while the axis holds, nor for a 30 deg turn, nor for 60 deg within 10 min; after it, re-stationed. Never
    // during a defensive turn; given back once no threat is known.
    public static void StationsHoldThroughWobblesAndDefensiveTurns()
    {
        GroupPicture kiev = Kiev();
        var memory = new CommanderMemory();
        ContactPicture At(double bearing) => Enemy("raid", GeoPoint.Offset(Here, bearing, 100), kind: TrackKind.Air);
        IEnumerable<StationOrder> Look(double minutes, double? bearing) =>
            BattleCommander.Plan(bearing is double b ? Picture(minutes, new[] { kiev }, At(b)) : Picture(minutes, new[] { kiev }), null, memory).OfType<StationOrder>().ToList();
        Assert.True(Look(10, 90).Count() == 1 && !Look(11, 90).Any() && !Look(12, 120).Any() && !Look(13, 150).Any(), "the first; then not for 30 deg, nor 60 within 10 min");
        Assert.True(Look(21, 150).Single() is StationOrder again && Math.Abs(again.Slots.Single(s => s.Tag == "kara").Deg - 150) < 1, "after 10 min: on 150");
        kiev.Units[0].Inbound = 1;
        kiev.Units[0].InboundAt = GeoPoint.Offset(Here, 30, 10);
        Assert.True(!Look(40, 250).Any() && memory.Of(1).DefendCourseDeg != null, "a defensive turn held: not re-stationed");
        kiev.Units[0].Inbound = 0;
        kiev.Units[0].InboundAt = null;
        Assert.True(Look(41, 250).Single() is StationOrder after && !after.Release, "the turn let go: re-stationed");
        Assert.True(Look(70, null).Single() is StationOrder back && back.Release && memory.Of(1).Stations == null, "no threat known: the formation's stations given back");
    }

    // (3.) One picket owner: a US carrier group whose decoy picket (package E) is out has no AAW picket of its own and never stations the
    // decoy; its best AAW ship stays inner.
    public static void TheDecoyPicketHasOneOwner()
    {
        GroupPicture cvbg = Group(1, "US", BattleIntent.Hold, Ship("cv", 5, 6, role: ContactRole.Carrier), Ship("cg", 6, 4, 2), Ship("ddg", 4, 4, 2), Ship("dd", 1, 2, 5), Ship("ff", 1, 2, 4));
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { cvbg }, Enemy("raid", GeoPoint.Offset(Here, 90, 100), kind: TrackKind.Air)), null, new CommanderMemory());
        DecoyOrder decoy = look.OfType<DecoyOrder>().Single();
        StationOrder stations = look.OfType<StationOrder>().Single();
        Assert.True(decoy.PicketTag == "ddg" && stations.Slots.All(s => s.Tag != "ddg" && s.Job != "AAW picket") && stations.Slots.Any(s => s.Tag == "cg" && s.Job == "inner AAW" && s.Nm == 4),
                    $"the decoy is the picket; the cruiser inner, 4 nm ({stations.Describe()})");
    }

    // (6.) The test report counts the side plan's and the stations' lines in their own section.
    public static void TheTestReportCountsThePlansLines()
    {
        var log = new AiTestLog();
        foreach (CommandOrder order in new CommandOrder[]
                 {
                     new RoleOrder { GroupName = "Kirov group", From = GroupRole.None, To = GroupRole.MainEffort, Reason = "best placed" },
                     new RoleOrder { GroupName = "Udaloy group", From = GroupRole.None, To = GroupRole.Decoy, Reason = "spare" },
                     new PairOrder { LeadName = "A", FollowerName = "B", Rendezvous = Here, ApartNm = 40, Reason = "weak" },
                     new PairOrder { LeadName = "A", FollowerName = "B", Joined = true, Reason = "2 nm" },
                     new PairOrder { LeadName = "A", FollowerName = "B", Parted = true, Reason = "gone" },
                     new StationOrder { GroupName = "Kiev group", Slots = { new StationSlot { Name = "kara", Job = "AAW picket", Deg = 90, Nm = 15, TrueBearing = true } }, Reason = "raid" },
                     new StationOrder { GroupName = "Kiev group", Release = true, Reason = "none" },
                 })
            log.Add(AiLogLevel.Info, $"Battle AI: 12 min: {order.Describe()}");
        Assert.True(log.Count(AiTestLog.Plan, "main efforts named") == 1 && log.Count(AiTestLog.Plan, "decoys") == 1 && log.Count(AiTestLog.Plan, "pairs formed") == 1
                    && log.Count(AiTestLog.Plan, "pairs joined") == 1 && log.Count(AiTestLog.Plan, "pairs parted") == 1
                    && log.Count(AiTestLog.Plan, "escorts stationed on the threat axis") == 1 && log.Count(AiTestLog.Plan, "formation stations given back") == 1
                    && log.LinesOf(AiTestLog.Surface) == 0 && log.LinesOf(AiTestLog.Other) == 0, "in the side plan's section");
    }
}
