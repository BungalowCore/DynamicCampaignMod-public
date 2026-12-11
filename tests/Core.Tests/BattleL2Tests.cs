using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (0.25, Battle AI overhaul, package L2: landings, convoys, context, identification)
// On built pictures: a landing's and a convoy's posture (press on, hold out of
// reach, turn home at its deadline or after heavy losses, never attack, a convoy no defensive wheel nor stations); its escorts' support; the
// campaign's intelligence seeded as stale datums (never a true position; the start search with no intelligence toward our bases and
// lanes); the danger-weighted threat axes (a reported carrier group outweighs a fighter pair from a small field); per-role air stations;
// identification by doctrine (fighters to unknown aircraft, a search's investigation and shadow); radar helicopters searching, put out for
// over-the-horizon targeting and held outside SAM rings, ASW helicopters on the submarine axis; no strike from a deck not leading or sinking,
// its CAP aimed afresh when it is planned again.
internal static class BattleL2Tests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;
    private static readonly FixedCatalog Catalog = new FixedCatalog();
    private static readonly AutoResolve.Rating Escort = new AutoResolve.Rating(3, 4, 3, 0), Cruiser = new AutoResolve.Rating(5, 8, 3, 0), Lst = new AutoResolve.Rating(1, 1, 0, 0);

    private static UnitPicture Ship(string tag, AutoResolve.Rating rating, ContactRole role = ContactRole.Combatant, double course = 90, double speed = 12, GeoPoint? at = null)
    {
        var unit = new UnitPicture
        {
            Tag = tag, UnitIni = "wp_dd_kashin", Name = tag, Position = at ?? Here, CourseDeg = course, SpeedKn = speed, MaxSpeedKn = 18, Rating = rating, Role = role,
        };
        unit.Weapons.Add(new WeaponPicture { Ammo = "shell", Kind = WeaponKind.Gun, AtShips = true, RangeNm = 12, Rounds = 600, Full = 600 });
        return unit;
    }

    // A landing of two escorts and two landing ships at Here, its beach 60 nm west, its deadline at 90 min.
    private static GroupPicture Landing()
    {
        var group = new GroupPicture
        {
            Id = 7, Name = "Landing group", Nation = "Generic", Intent = BattleIntent.Land, Commanded = true, Landing = true, HoldsAt = GeoPoint.Offset(Here, 270, 55),
            Objective = new GroupObjective { Kind = ObjectiveKind.Landing, Position = GeoPoint.Offset(Here, 270, 60), BaseId = "beach", Name = "Beach" },
            HoldOffMinutes = 60, ChargesAtStart = 2, ChargesLeft = 2, PlanTelegraph = BattleOrders.AheadStandard,
        };
        group.HoldLoop.AddRange(new[] { GeoPoint.Offset(group.HoldsAt, 0, 5), GeoPoint.Offset(group.HoldsAt, 180, 5) });
        group.Units.AddRange(new[] { Ship("dd1", Escort), Ship("dd2", Escort), Ship("lst1", Lst, ContactRole.Amphibious), Ship("lst2", Lst, ContactRole.Amphibious) });
        return group;
    }

    private static ContactPicture Surface(string key, double nm, AutoResolve.Rating? rating, double reach, double bearing = 90, ContactRole role = ContactRole.Combatant, double age = 0) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = rating != null, Rating = rating,
            ReachNm = rating != null ? reach : 0, Role = rating != null ? role : ContactRole.Unknown, Name = key, AgeMinutes = age, AawReachNm = rating != null ? 25 : 0,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<GroupPicture> groups, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Groups.AddRange(groups);
        picture.Contacts.AddRange(contacts.Where(c => c.Kind != TrackKind.Air));
        picture.AirTracks.AddRange(contacts.Where(c => c.Kind == TrackKind.Air));
        return picture;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static DeckPicture Deck(string tag, string nation, GeoPoint at, DeckKind kind, params (string Type, int Count)[] aboard)
    {
        var read = new AirPictures.DeckRead { Tag = tag, Name = tag, Nation = nation, Kind = kind, Position = at };
        foreach (var (type, count) in aboard)
        {
            var a = new AirPictures.AboardRead { Type = type, Count = count };
            foreach (var loadout in Catalog.Aircraft(type).Loadouts)
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = loadout.Name, Ready = count, StrikeReady = count, CapReady = count });
            read.Aboard.Add(a);
        }
        return AirPictures.Deck(Catalog, read);
    }

    // 1. A landing presses on while nothing strong can reach it; a cruiser group 50 nm east reaching 65 nm (odds 0.4): it holds out of reach
    // (75 nm off it, urgent: no dwell), waits there while the odds hold, turns home for good at its deadline (90 min), its way home; with only
    // a gunboat near it presses on again (back on its plan's hold and loop); half its landing ships lost: home at once. Never a target taken.
    public static void ALandingPressesOnHoldsOffAndTurnsHome()
    {
        GroupPicture landing = Landing();
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { landing }), null, memory);
        Assert.True(orders.OfType<PostureOrder>().Single().To == Posture.Transit && !orders.Any(CommandOrders.Moves), $"presses on, its plan's way ({Said(orders)})");

        ContactPicture[] cruisers = { Surface("cg1", 50, Cruiser, 65), Surface("cg2", 52, Cruiser, 65, bearing: 92) };
        orders = BattleCommander.Plan(Picture(6, new[] { landing }, cruisers), null, memory);
        MoveOrder off = orders.OfType<MoveOrder>().Single();
        Assert.True(orders.OfType<PostureOrder>().Single().To == Posture.Hold && GeoPoint.DistanceNm(off.To, cruisers[0].Position) >= 74.5 && memory.Of(7).HeldOffSince == 6,
                    $"holds out of reach, 75 nm off the cruisers ({Said(orders)})");
        Assert.True(!orders.OfType<PostureOrder>().Any(o => o.To == Posture.Close) && memory.Of(7).TargetKey == null && memory.Engaged.Count == 0, "never sent at them");

        // (Its doctrine's 60 min counted from when it was first held off (6 min), not from the battle's start.)
        orders = BattleCommander.Plan(Picture(60, new[] { landing }, cruisers), null, memory);
        Assert.True(!orders.OfType<PostureOrder>().Any() && !memory.Of(7).Final, $"still held off, 54 min of its 60 ({Said(orders)})");
        orders = BattleCommander.Plan(Picture(66, new[] { landing }, cruisers), null, memory);
        WithdrawOrder home = orders.OfType<WithdrawOrder>().Single();
        Assert.True(memory.Of(7).Final && orders.OfType<PostureOrder>().Single().Reason.Contains("for 60 min") && memory.Of(7).TurnedHome?.Contains("held off") == true,
                    $"held off 60 min: home for good, its campaign task to be told ({Said(orders)})");
        var late = new CommanderMemory();
        GroupPicture lateLanding = Landing();
        BattleCommander.Plan(Picture(200, new[] { lateLanding }, cruisers), null, late);
        Assert.True(!late.Of(7).Final && late.Of(7).HeldOffSince == 200, "first held off at 200 min of the battle: no one-look abort");

        GroupPicture again = Landing();
        var second = new CommanderMemory();
        BattleCommander.Plan(Picture(6, new[] { again }, cruisers), null, second);
        orders = BattleCommander.Plan(Picture(20, new[] { again }, Surface("pg", 40, new AutoResolve.Rating(1, 2, 0, 0), 12)), null, second);
        Assert.True(orders.OfType<PostureOrder>().Single().To == Posture.Transit && orders.OfType<ReturnOrder>().Single().HoldsAt is GeoPoint hold
                    && GeoPoint.DistanceNm(hold, again.HoldsAt) < 0.1 && second.Of(7).HeldOffSince == 6 && second.Of(7).HeldClearSince == 20,
                    $"the cruisers gone: presses on again, back on its hold, its hold-off clock kept while clear ({Said(orders)})");
        // (The clock let go only after 10 min clear in a row; a flicker back keeps the time held off since 6.)
        ContactPicture gunboat = Surface("pg", 40, new AutoResolve.Rating(1, 2, 0, 0), 12);
        BattleCommander.Plan(Picture(25, new[] { again }, cruisers), null, second);
        Assert.True(second.Of(7).HeldOffSince == 6 && second.Of(7).HeldClearSince == null, "held off again 5 min later: the same clock");
        BattleCommander.Plan(Picture(26, new[] { again }, gunboat), null, second);
        BattleCommander.Plan(Picture(36, new[] { again }, gunboat), null, second);
        Assert.True(second.Of(7).HeldOffSince == null, "10 min clear: the clock let go");

        GroupPicture hurt = Landing();
        hurt.ChargesLeft = 1;
        hurt.Lost = 1;
        orders = BattleCommander.Plan(Picture(10, new[] { hurt }), null, new CommanderMemory());
        Assert.True(orders.OfType<WithdrawOrder>().Count() == 1 && orders.OfType<PostureOrder>().Last().Reason.Contains("1 of its 2 landing ships lost"),
                    $"half its landing ships lost: home ({Said(orders)})");

        // (Package I with L2: one landing ship of two badly damaged goes home with an escort, the landing going on; not the whole group.)
        GroupPicture damaged = Landing();
        damaged.Units[2].BattleDamage = 0.5;
        var detach = new CommanderMemory();
        List<CommandOrder> sent = Detachments.Plan(Picture(10, new[] { damaged }), null, detach);
        Assert.True(sent.OfType<DetachOrder>().Single().CrippleTag == "lst1" && detach.Of(7).Covers == null, $"lst1 home with an escort, the landing goes on ({Said(sent)})");
    }

    // 2. A convoy (Withdraw: no business fighting) presses on rather than running at the first contact; held off a strong enemy, it gets a way
    // (its ships turned together by the Game layer) but never a defensive wheel nor threat-axis stations; its escorts count in a nearby
    // fighting group's odds (B's support), as a landing's do.
    public static void AConvoyIsCommandedWithoutAttackingAndSupportsItsNeighbours()
    {
        var convoy = new GroupPicture
        {
            Id = 8, Name = "Convoy", Nation = "Generic", Intent = BattleIntent.Withdraw, Why = BreakAway.Convoy, Commanded = true, Convoy = true, HoldsAt = Here,
            Objective = new GroupObjective { Kind = ObjectiveKind.Convoy, Position = GeoPoint.Offset(Here, 270, 300), Name = "Naha" }, HoldOffMinutes = 60, ChargesAtStart = 3, ChargesLeft = 3,
        };
        convoy.Units.AddRange(new[] { Ship("ff", Escort), Ship("m1", Lst, ContactRole.Merchant), Ship("m2", Lst, ContactRole.Merchant), Ship("m3", Lst, ContactRole.Merchant) });
        convoy.Units[1].Inbound = 1;
        convoy.Units[1].InboundAt = GeoPoint.Offset(Here, 90, 10);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(5, new[] { convoy }, Surface("dd", 40, Escort, 65)), null, memory);
        Assert.True(orders.OfType<PostureOrder>().First().To == Posture.Transit && !memory.Of(8).Final, $"one ship found: presses on, not running for good ({Said(orders)})");
        orders = BattleCommander.Plan(Picture(6, new[] { convoy }, Surface("cg1", 50, Cruiser, 65), Surface("cg2", 50, Cruiser, 65, bearing: 95)), null, memory);
        Assert.True(orders.OfType<MoveOrder>().Count() == 1 && !orders.OfType<DefensiveTurnOrder>().Any() && !orders.OfType<StationOrder>().Any(),
                    $"held off: a way, no defensive wheel, no stations ({Said(orders)})");

        GroupPicture sag = Landing();
        sag.Id = 9;
        sag.Landing = false;
        sag.Objective = null;
        sag.Intent = BattleIntent.Hold;
        double alone = BattleOdds.Ours(Picture(5, new[] { sag }), Doctrine.Generic, sag);
        double withConvoy = BattleOdds.Ours(Picture(5, new[] { sag, convoy }), Doctrine.Generic, sag);
        Assert.True(withConvoy > alone + 1, $"the convoy's escort supports it ({alone:0.0} -> {withConvoy:0.0})");
    }

    // 3. The side's campaign contacts within 400 nm of the battle, seen within 12 h, as stale datums: a carrier group reported 30 min ago
    // (identified: its carrier's strike reach), aged at this look, its uncertainty grown; not one the table holds a track of, not an air
    // contact, not one too old or too far; never in Contacts (no target, no salvo). ((Rework A) Reported 30 min ago: its campaign half hour at
    // its map speed, 6 x 25 kn, its battle half hour at 25 kn, 87.5 nm round; (F5) at 3 x 25 kn, 50 nm round.)
    public static void CampaignIntelligenceSeedsStaleDatums()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        var engagement = new Engagement { Id = 1, Point = Here, At = state.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var plan = new BattlePlan { Engagement = engagement };
        var held = new TaskForce { Id = 9002, Name = "Held", SideId = "blue" };
        plan.Units.Add(new BattleUnit { Tag = "b1", SideId = "blue", Kind = BattleUnitKind.Ship, TaskForce = held, UnitIni = "usn_dd_spruance", Position = Here });
        var intel = state.IntelOf("red");
        intel.Contacts[9001] = new Contact { MoverId = 9001, Kind = ContactKind.Surface, Position = GeoPoint.Offset(Here, 180, 150), LastSeen = state.Now.AddHours(-0.5), Count = 6, Identified = true, SideId = "blue", Name = "CVBG" };
        intel.Contacts[9001].Units.AddRange(new[] { "usn_cvn_nimitz", "usn_cg_ticonderoga" });
        intel.Contacts[9002] = new Contact { MoverId = 9002, Kind = ContactKind.Surface, Position = Here, LastSeen = state.Now.AddHours(-1), SideId = "blue" };
        intel.Contacts[9003] = new Contact { MoverId = 9003, Kind = ContactKind.Air, Position = Here, LastSeen = state.Now.AddHours(-1), SideId = "blue" };
        intel.Contacts[9004] = new Contact { MoverId = 9004, Kind = ContactKind.Surface, Position = Here, LastSeen = state.Now.AddHours(-20), SideId = "blue" };
        intel.Contacts[9005] = new Contact { MoverId = 9005, Kind = ContactKind.Surface, Position = GeoPoint.Offset(Here, 0, 600), LastSeen = state.Now.AddHours(-1), SideId = "blue" };
        var tracks = new Dictionary<string, BattlePictures.TrackRead> { ["b1"] = new BattlePictures.TrackRead { Position = Here, Live = true, Classified = true } };
        List<IntelDatum> datums = BattlePictures.Datums(plan, state, sim.Catalog, "red", 30, tracks, new ContactEstimate());
        IntelDatum cvbg = datums.Single();
        Assert.True(cvbg.MoverId == 9001 && cvbg.Carrier && Math.Abs(cvbg.AgeMinutes - 60) < 1e-6 && Math.Abs(cvbg.UncertaintyNm - (0.5 * 75 + 0.5 * 25)) < 1e-6 && cvbg.Value == BattlePictures.CarrierDatumValue,
                    $"the carrier group alone, 60 min old, 50 nm round ({cvbg.UncertaintyNm:0.0}) ({datums.Count}: {cvbg.Name} {cvbg.AgeMinutes:0} {cvbg.Carrier})");
    }

    // 4. The danger-weighted picture: an F-1 pair from a small field 80 nm east (identified fighters) and the field there against a carrier
    // group its side's intelligence reported 3 h ago 150 nm south: the CAP goes south (the carrier's value x reach outweighs them); with an
    // E-2C's sector the field's (east, unseen now) and the patrol stations ahead along the carrier's course.
    public static void AReportedCarrierOutweighsAFighterPairFromASmallField()
    {
        DeckPicture kiev = Deck("kiev", "Soviet", Here, DeckKind.Cvs, ("wp_yak-38", 12));
        var picture = Picture(10, new GroupPicture[0],
            new ContactPicture { Key = "f1a", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 90, 80), Classified = true, Identified = true, AirFighter = true, Name = "F-1" },
            new ContactPicture { Key = "f1b", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 91, 81), Classified = true, Identified = true, AirFighter = true, Name = "F-1" });
        picture.Decks.Add(kiev);
        picture.Bases.Add(new BasePicture { Track = new ContactPicture { Key = "tsuiki", Kind = TrackKind.Land, Position = GeoPoint.Offset(Here, 88, 90), Name = "Tsuiki" }, Name = "Tsuiki", AircraftSeen = 4 });
        picture.Datums.Add(new IntelDatum { MoverId = 1, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 180, 150), AgeMinutes = 180, UncertaintyNm = 75, Carrier = true, Identified = true,
                                            Value = BattlePictures.CarrierDatumValue, StrikeNm = 300, Ships = 5, Name = "CVBG" });
        List<ThreatAxis> axes = ThreatAxes.Air(picture, Doctrine.Soviet, Here);
        Assert.True(axes.Count == 2 && Math.Abs(axes[0].Bearing - 180) < 1 && axes[0].Score > axes[1].Score, $"south first ({string.Join("; ", axes.Select(a => $"{a.Bearing:0} {a.Score:0.00} {a.What}"))})");
        var (bearing, radius, why) = AirCommander.CapOf(picture, Doctrine.Soviet, kiev);
        Assert.True(bearing is double b && Math.Abs(b - 180) < 1 && why.Contains("intelligence"), $"its CAP south ({why})");
        var group = new GroupPicture { Id = 1, Commanded = true };
        group.Units.Add(Ship("kiev", Cruiser, ContactRole.Carrier, course: 300, speed: 14));
        picture.Groups.Add(group);
        var (aew, aewWhy, mpa, mpaWhy) = AirCommander.RoleAxes(picture, Doctrine.Soviet, kiev, bearing);
        Assert.True(aew == null && mpa is double m && Math.Abs(m - 300) < 1, $"AEW with the CAP south (the most dangerous sector it doesn't see: {aewWhy}), patrol ahead ({mpaWhy})");
        // (A cruiser group held live east: the CAP east on what it sees, the AEW south toward the carrier group it doesn't.)
        picture.Contacts.Add(Surface("cg", 60, Cruiser, 65));
        var (east, _, _) = AirCommander.CapOf(picture, Doctrine.Soviet, kiev);
        var (south, southWhy, _, _) = AirCommander.RoleAxes(picture, Doctrine.Soviet, kiev, east);
        Assert.True(east is double e && Math.Abs(e - 90) < 2 && south is double s && Math.Abs(s - 180) < 1, $"CAP east ({east:0}), AEW south ({southWhy})");
        picture.Contacts.Clear();
        picture.SubDatums.Add(new ContactPicture { Key = "torp", Kind = TrackKind.Submarine, Position = GeoPoint.Offset(Here, 30, 15), Classified = true });
        Assert.True(AirCommander.RoleAxes(picture, Doctrine.Soviet, kiev, bearing).Mpa is double sub && Math.Abs(sub - 30) < 1, "a torpedo datum: patrol stations on the submarine axis");
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(picture, new CommanderMemory());
        CapOrder cap = orders.OfType<CapOrder>().Single();
        Assert.True(cap.AewBearingDeg == null && cap.MpaBearingDeg != null && cap.Describe().Contains("patrol stations on 030"), $"one order with its roles' axes ({cap.Describe()})");
    }

    // 5. Identification: an unknown aircraft (not classified) 40 nm from the Kiev and a CAP pair up: the pair goes to identify it; once
    // classified it lets go (its intercept then the package C rules'). A search meeting an unknown ship 20 nm off it goes to identify it;
    // classified, it shadows it from outside its air defence (the unknown stand-in's 30 nm and the margin); once identified, home.
    public static void UnknownContactsAreIdentifiedByDoctrine()
    {
        DeckPicture kiev = Deck("kiev", "Soviet", Here, DeckKind.Cvs, ("wp_yak-38", 12));
        var unknown = new ContactPicture { Key = "air1", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 90, 40), Name = "air contact" };
        BattlePicture Look(double minutes, bool classified)
        {
            unknown.Classified = classified;
            BattlePicture p = Picture(minutes, new GroupPicture[0], unknown);
            p.Decks.Add(kiev);
            p.Aircraft.Add(new AircraftPicture { Key = "y1", PairKey = "y1", Type = "wp_yak-38", HomeTag = "kiev", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 0, 20) });
            p.Aircraft.Add(new AircraftPicture { Key = "y2", PairKey = "y1", Type = "wp_yak-38", HomeTag = "kiev", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 0, 21) });
            return p;
        }
        var memory = new CommanderMemory();
        IdentifyOrder go = AirCommander.Plan(Look(10, false), memory).OfType<IdentifyOrder>().Single();
        Assert.True(!go.Release && go.Air && go.TargetKey == "air1" && go.Keys.SequenceEqual(new[] { "y1", "y2" }), $"the CAP pair identifies it ({go.Describe()})");
        Assert.True(!AirCommander.Plan(Look(11, false), memory).OfType<IdentifyOrder>().Any(), "not again while it does");
        IdentifyOrder done = AirCommander.Plan(Look(12, true), memory).OfType<IdentifyOrder>().Single();
        Assert.True(done.Release && done.Reason.Contains("classified"), $"classified: let go ({done.Describe()})");

        var ship = new ContactPicture { Key = "sc", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 180, 120), Name = "surface contact" };
        var scout = new AircraftPicture { Key = "s1", Type = "wp_ka-25", HomeTag = "kiev", Mission = AirMission.Search, Scout = true, Position = GeoPoint.Offset(Here, 180, 100) };
        BattlePicture Sea(double minutes)
        {
            BattlePicture p = Picture(minutes, new GroupPicture[0], ship);
            p.Decks.Add(kiev);
            p.Aircraft.Add(scout);
            p.UnknownSurface.AawReachNm = 30;
            return p;
        }
        var air = new CommanderMemory();
        Assert.True(AirCommander.Plan(Sea(20), air).OfType<IdentifyOrder>().Single() is IdentifyOrder look && !look.Air && look.TargetKey == "sc", "the search stops and identifies it");
        ship.Classified = true;
        ShadowOrder shadow = AirCommander.Plan(Sea(21), air).OfType<ShadowOrder>().Single();
        Assert.True(Math.Abs(GeoPoint.DistanceNm(shadow.To, ship.Position) - (30 + AirCommander.CapSamMarginNm)) < 0.5, $"classified: shadows it outside its air defence ({shadow.Describe()})");
        ship.Identified = true;
        IdentifyOrder over = AirCommander.Plan(Sea(22), air).OfType<IdentifyOrder>().Single();
        Assert.True(over.Release && over.Home && over.Reason.Contains("identified"), $"identified: home ({over.Describe()})");
    }

    // 6. Helicopters: a Ka-25Ts (Targeting) searches before the Kiev's radarless Yak-38s, and before a fighter in the start pair's pick; with
    // no intelligence ever held the start search goes toward our nearest base in reach, never our start. A cruiser group with 300 nm missiles
    // holding a carrier only stale puts its Ka-25T out toward it, outside the carrier's air defence (its escorts' 25 nm and the margin).
    public static void RadarHelicoptersSearchAndTargetOverTheHorizon()
    {
        FixedCatalog.ExtraRoles = u => u.Contains("ka-25ts") ? new[] { "Targeting" } : new string[0];
        try
        {
            Assert.True(CarrierSearch.Pick(Catalog, new[] { ("wp_yak-38", 12), ("wp_ka-25ts", 2) })?.Type == "wp_ka-25ts", "the Ka-25Ts before the Yak-38s");
            Assert.True(CarrierSearch.Pick(Catalog, new[] { ("wp_yak-38", 12), ("wp_ka-27", 2) })?.Type == "wp_yak-38", "(a helicopter without a radar role: not a searcher)");
            DeckPicture kiev = Deck("kiev", "Soviet", Here, DeckKind.Cvs, ("wp_yak-38", 12), ("wp_ka-25ts", 2));
            BattlePicture picture = Picture(30, new GroupPicture[0]);
            picture.Decks.Add(kiev);
            picture.Believed = GeoPoint.Offset(Here, 90, 150);
            ScoutOrder search = AirCommander.Plan(picture, new CommanderMemory(), Doctrine.Soviet).OfType<ScoutOrder>().Single();
            Assert.True(search.Type == "wp_ka-25ts" && search.Helicopter, $"its search a Ka-25Ts ({search.Describe()})");

            var group = new GroupPicture { Id = 3, Name = "Kirov group", Nation = "Soviet", Commanded = true, Intent = BattleIntent.Attack, HoldsAt = Here };
            UnitPicture kirov = Ship("kirov", Cruiser);
            kirov.Weapons.Add(new WeaponPicture { Ammo = "granit", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 300, Rounds = 20, Full = 20 });
            group.Units.Add(kirov);
            BattlePicture oth = Picture(40, new[] { group }, Surface("cv", 150, Cruiser, 300, role: ContactRole.Carrier, age: 10));
            DeckPicture deck = Deck("kirov", "Soviet", Here, DeckKind.Cvs, ("wp_ka-25ts", 3));
            oth.AswDecks.Add(deck);
            ScoutOrder put = AirCommander.Plan(oth, new CommanderMemory(), Doctrine.Soviet).OfType<ScoutOrder>().Single(o => o.Orbit != null);
            double off = GeoPoint.DistanceNm(put.Orbit[0], oth.Contacts[0].Position);
            Assert.True(put.Helicopter && put.DeckTag == "kirov" && off >= 25 + Doctrine.Soviet.HeloSamMarginNm - 1.01 && off <= 25 + Doctrine.Soviet.HeloSamMarginNm + 1.01
                        && put.Reason.Contains("over-the-horizon"), $"its Ka-25T out toward the carrier, outside its air defence ({off:0} nm; {put.Describe()})");
        }
        finally
        {
            FixedCatalog.ExtraRoles = null;
        }
        CampaignSim sim = TestWorld.NewSim();
        GeoPoint carrier = GeoPoint.Offset(Here, 0, 0);
        var (at, why) = CarrierSearch.BelievedWithoutIntel(sim.State, "blue", carrier, 2000, Here);
        BaseDefinition nearest = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue").OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), carrier)).First();
        Assert.True(GeoPoint.DistanceNm(at, sim.State.Position(nearest)) < 1e-6 && why.Contains(nearest.name), $"toward our nearest base ({why})");
        var (far, farWhy) = CarrierSearch.BelievedWithoutIntel(sim.State, "blue", carrier, 40, Here);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(carrier, far) - 40) < 1 || farWhy.Contains("lane"), $"out of reach: 40 nm toward it, or a sea lane ({farWhy})");
    }

    // 7. Decks: no strike from a Kiev that no longer leads its formation (RunsAirOps false) or is sinking; its CAP forgotten while it doesn't
    // run its air operations, and aimed afresh the look it does again. ASW helicopters' stations on the submarine axis with the escorts'.
    public static void NoStrikeFromADeckNotLeadingOrSinkingAndItsCapAimedAgain()
    {
        FixedCatalog.ExtraLoadouts = null;
        DeckPicture kiev = Deck("kiev", "Soviet", Here, DeckKind.Cvs, ("wp_tu-22m", 12));
        ContactPicture cv = Surface("cv", 200, Cruiser, 300, role: ContactRole.Carrier);
        var memory = new CommanderMemory();
        BattlePicture Look(double minutes, bool runs, bool sinking)
        {
            DeckPicture d = Deck("kiev", "Soviet", Here, DeckKind.Cvs, ("wp_tu-22m", 12));
            d.RunsAirOps = runs;
            d.Sinking = sinking;
            BattlePicture p = Picture(minutes, new GroupPicture[0], cv);
            p.Decks.Add(d);
            return p;
        }
        IReadOnlyList<CommandOrder> first = AirCommander.Plan(Look(10, true, false), memory);
        Assert.True(first.OfType<CapOrder>().Count() == 1 && memory.Air.Caps.ContainsKey("kiev"), $"aimed ({Said(first)})");
        var notLeading = new CommanderMemory();
        Assert.True(!AirCommander.Plan(Look(10, false, false), notLeading).OfType<StrikeOrder>().Any(), "no strike from a CVS no longer leading");
        Assert.True(!AirCommander.Plan(Look(10, true, true), new CommanderMemory()).OfType<StrikeOrder>().Any(), "nor from one sinking");
        AirCommander.Plan(Look(12, false, false), memory);
        Assert.True(!memory.Air.Caps.ContainsKey("kiev"), "forgotten while it doesn't run its air operations");
        Assert.True(AirCommander.Plan(Look(14, true, false), memory).OfType<CapOrder>().Count() == 1, "aimed afresh once it runs them again");

        var group = new GroupPicture { Id = 5, Name = "ASW group", Nation = "Generic", Commanded = true, Intent = BattleIntent.Hold, HoldsAt = Here };
        group.Units.AddRange(new[] { Ship("a", new AutoResolve.Rating(3, 3, 5, 0)), Ship("b", new AutoResolve.Rating(3, 3, 5, 0)), Ship("c", new AutoResolve.Rating(3, 3, 5, 0)) });
        BattlePicture sea = Picture(20, new[] { group });
        sea.SubDatums.Add(new ContactPicture { Key = "t", Kind = TrackKind.Submarine, Position = GeoPoint.Offset(Here, 45, 10) });
        StationOrder stations = BattleCommander.Plan(sea, null, new CommanderMemory()).OfType<StationOrder>().Single();
        Assert.True(stations.HeloDeg is double h && Math.Abs(h - 45) < 1 && stations.HeloNm == ThreatStations.HeloScreenNm, $"its ASW helicopters on the submarine axis ({stations.Describe()})");
    }

    // 8. A hunt's helicopter whose bingo comes within its relief's lead (its deck's ready-up, the launch and the flight) and the margin is
    // relieved by a helicopter of its own deck and type (never a patrol aircraft), dipping on meanwhile, and sent home once its relief is up;
    // with a fighter closing within 40 nm a hunt helicopter draws back to its nearest ship, and three minutes clear its pattern is given again.
    public static void HuntHelicoptersAreRelievedAndDrawBackFromFighters()
    {
        FixedCatalog.ExtraLoadouts = u => u.Contains("ka-27") || u.Contains("p-3")
            ? new[] { new DynamicCampaignMod.Core.Data.LoadoutSpec { Name = "ASW", ReadyUpMinutes = 20, CoolDownMinutes = 60, RangeFactor = 0.3, Weapons = { ["mk46"] = 2 }, FuelKg = 2000 } }
            : new DynamicCampaignMod.Core.Data.LoadoutSpec[0];
        try
        {
            GeoPoint datum = GeoPoint.Offset(Here, 90, 10);
            var memory = new CommanderMemory();
            memory.Asw.Hunts[1] = new HuntMemory { Number = 1, Key = "sub", Name = "a submarine contact", Datum = datum, LastLive = 0, Since = 0 };
            var group = new GroupPicture { Id = 2, Name = "Udaloys", Nation = "Generic", Commanded = true, Intent = BattleIntent.Hold, HoldsAt = Here };
            group.Units.Add(Ship("dd", Escort));
            BattlePicture Look(double minutes, double bingo, params ContactPicture[] air)
            {
                BattlePicture p = Picture(minutes, new[] { group }, air);
                p.AswDecks.Add(Deck("dd", "Generic", Here, DeckKind.Cvs, ("wp_ka-27", 2), ("usn_p-3c", 2)));
                p.AswAir.Add(new AswAircraftPicture { Key = "h1", Type = "wp_ka-27", Hunt = 1, Helicopter = true, Mission = AirMission.Hunt, Position = datum, HomeTag = "dd", BingoMinutes = bingo, Weapons = 2 });
                p.AswAir.Add(new AswAircraftPicture { Key = "h2", Type = "wp_ka-27", Hunt = 1, Helicopter = true, Mission = AirMission.Hunt, Position = datum, HomeTag = "dd", Weapons = 2 });
                return p;
            }
            IReadOnlyList<CommandOrder> orders = AswCommander.Air(Look(10, 120), memory, Doctrine.Generic);
            Assert.True(!orders.OfType<AswLaunchOrder>().Any(o => o.Helo), $"fuel enough: no relief ({Said(orders)})");
            orders = AswCommander.Air(Look(11, 20), memory, Doctrine.Generic);
            AswLaunchOrder relief = orders.OfType<AswLaunchOrder>().Single(o => o.Helo);
            Assert.True(relief.DeckTag == "dd" && relief.Type == "wp_ka-27" && relief.Reason.Contains("relieves h1") && memory.Asw.AirOf("h1").Relieved,
                        $"relieved by a Ka-27 of its deck ({Said(orders)})");
            BattlePicture up = Look(20, 10);
            up.AswAir.Add(new AswAircraftPicture { Key = "h3", Type = "wp_ka-27", Hunt = 1, Helicopter = true, Mission = AirMission.Hunt, Position = datum, HomeTag = "dd", Weapons = 2 });
            Assert.True(AswCommander.Air(up, memory, Doctrine.Generic).OfType<AswHomeOrder>().Single().Key == "h1", "its relief up: home");

            var fighters = new CommanderMemory();
            fighters.Asw.Hunts[1] = memory.Asw.Hunts[1];
            var mig = new ContactPicture { Key = "mig", Kind = TrackKind.Air, Position = GeoPoint.Offset(datum, 90, 15), Classified = true, Identified = true, AirFighter = true, Name = "MiG-23", CourseDeg = 270, SpeedKn = 450 };
            orders = AswCommander.Air(Look(30, 120, mig), fighters, Doctrine.Generic);
            Assert.True(orders.OfType<AswWithdrawOrder>().Count() == 2 && orders.OfType<AswWithdrawOrder>().All(o => GeoPoint.DistanceNm(o.To, Here) < 0.1) && !orders.OfType<AswPatternOrder>().Any(),
                        $"a MiG closing: both draw back to their ship ({Said(orders)})");
            Assert.True(!AswCommander.Air(Look(31, 120), fighters, Doctrine.Generic).OfType<AswPatternOrder>().Any(), "not back at once");
            Assert.True(AswCommander.Air(Look(34.5, 120), fighters, Doctrine.Generic).OfType<AswPatternOrder>().Count() == 2, "three minutes clear: back on their dips");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // 9. A salvo on a stale track waits for the over-the-horizon helicopter put out for its group (OthWaitMinutes, 15), then falls back to its
    // stale rules (the US Navy: half a salvo at the datum); under attack it never waits.
    public static void AStaleSalvoWaitsForTheHelicoptersTrack()
    {
        UnitPicture ffg = Ship("ffg", Escort);
        ffg.Weapons.Add(new WeaponPicture { Ammo = "harpoon", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 8, Full = 8, SpeedKn = 470, Launchers = 4, CycleSeconds = 3, DelaySeconds = 10 });
        var group = new GroupPicture { Id = 1, Name = "Perry", Nation = "US", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
        group.Units.Add(ffg);
        ContactPicture ff = Surface("ff", 40, new AutoResolve.Rating(2, 6, 3, 0), 65, age: 2);
        var memory = new CommanderMemory();
        memory.Air.Oth[1] = (9, "ff", "ffg", "usn_sh-2f");
        IReadOnlyList<CommandOrder> orders = SalvoPlanner.Plan(Picture(10, new[] { group }, ff), memory);
        Assert.True(!orders.OfType<SalvoOrder>().Any() && orders.OfType<SalvoNote>().Any(n => n.Text.Contains("over-the-horizon")), $"holds for the helicopter's track ({Said(orders)})");
        ContactPicture later = Surface("ff", 40, new AutoResolve.Rating(2, 6, 3, 0), 65, age: 2);
        orders = SalvoPlanner.Plan(Picture(25, new[] { group }, later), memory);
        Assert.True(orders.OfType<SalvoOrder>().Single().Rounds == 2, $"waited 16 min: its stale rule, half a salvo ({Said(orders)})");
        var attacked = new CommanderMemory();
        attacked.Air.Oth[1] = (9, "ff", "ffg", "usn_sh-2f");
        ffg.Inbound = 1;
        Assert.True(SalvoPlanner.Plan(Picture(10, new[] { group }, ff), attacked).OfType<SalvoOrder>().Any(), "under attack: no wait");
    }

    // 10. (Press on unless seen) Campaign reports only shift the landing's route: a carrier group reported an hour ago
    // 100 nm east (its strike reach 300 nm, the landing inside it) never holds it off: it presses on. A surface group reported 100 nm west
    // across its 200 nm way, its 20 nm reach (30 with the margin): round it, its waypoint 35 nm off where it was seen, still for its beach;
    // a report four hours old, or one whose detour would cost more than half the way again (its beach just past it), no detour.
    public static void ReportsOnlyShiftTheLandingsRoute()
    {
        IntelDatum Report(double bearing, double nm, double age, bool carrier, double reach) => new IntelDatum
        {
            MoverId = 1, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), AgeMinutes = age, UncertaintyNm = 0, Carrier = carrier, Identified = true,
            Value = carrier ? BattlePictures.CarrierDatumValue : 2, StrikeNm = reach, Ships = 3, Name = "a surface group",
        };
        BattlePicture With(IntelDatum datum, double beachNm = 200, double minutes = 10, GeoPoint? at = null)
        {
            GroupPicture landing = Landing();
            landing.Objective.Position = GeoPoint.Offset(Here, 270, beachNm);
            landing.HoldsAt = GeoPoint.Offset(Here, 270, beachNm - 5);
            landing.HoldLoop.Clear();
            landing.HoldLoop.AddRange(new[] { GeoPoint.Offset(landing.HoldsAt, 0, 5), GeoPoint.Offset(landing.HoldsAt, 180, 5) });
            if (at is GeoPoint there)
                foreach (UnitPicture u in landing.Units)
                    u.Position = there;
            BattlePicture p = Picture(minutes, new[] { landing });
            p.Datums.Add(datum);
            return p;
        }
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(With(Report(90, 100, 60, carrier: true, reach: 300)), null, new CommanderMemory());
        Assert.True(!orders.Any(CommandOrders.Moves) && orders.OfType<PostureOrder>().Single().To == Posture.Transit, $"a reported carrier, not seen: presses on ({Said(orders)})");

        IntelDatum across = Report(270.5, 100, 60, carrier: false, reach: 20);
        orders = BattleCommander.Plan(With(across), null, new CommanderMemory());
        MoveOrder round = orders.OfType<MoveOrder>().Single();
        Assert.True(GeoPoint.DistanceNm(round.To, across.Position) >= 34.5 && orders.OfType<PostureOrder>().Last().Reason.Contains("round the 30 nm reach"),
                    $"round the reported group's reach ({GeoPoint.DistanceNm(round.To, across.Position):0} nm off it; {Said(orders)})");
        // (Kept round it: at its tangent point, on along the reach (the same side); past the far tangent, its way back
        // to its hold no longer crossing the reach, the detour over.)
        var memory = new CommanderMemory();
        BattleCommander.Plan(With(across), null, memory);
        double side = memory.Of(7).DetourSide;
        orders = BattleCommander.Plan(With(across, minutes: 20, at: round.To), null, memory);
        MoveOrder along = orders.OfType<MoveOrder>().Single();
        Assert.True(memory.Of(7).DetourOf == 1 && GeoPoint.DistanceNm(along.To, across.Position) >= 34.5 && memory.Of(7).DetourSide == side,
                    $"at its tangent point: on along the reach ({Said(orders)})");
        GeoPoint beyond = GeoPoint.Offset(across.Position, 270, 40);
        orders = BattleCommander.Plan(With(across, minutes: 40, at: beyond), null, memory);
        Assert.True(memory.Of(7).DetourOf == null && orders.OfType<ReturnOrder>().Count() == 1, $"past it: back on its way to its hold ({Said(orders)})");
        Assert.True(!BattleCommander.Plan(With(Report(270.5, 100, 240, carrier: false, reach: 20)), null, new CommanderMemory()).Any(CommandOrders.Moves),
                    "a report four hours old: straight on");
        Assert.True(!BattleCommander.Plan(With(Report(270.5, 170, 60, carrier: false, reach: 40), beachNm: 200), null, new CommanderMemory()).Any(CommandOrders.Moves),
                    "its beach inside the reach (no way round to it): straight on");
    }

    // 11. A scattered convoy (its scatter trigger fired: MissionWriter's "<group> scatters", the Game layer's
    // NoteScattered) gets no more orders, a strong enemy near or not.
    public static void AScatteredConvoyIsNeverSteered()
    {
        Assert.True(MissionWriter.RerouteOf("Convoy 3" + MissionWriter.Scattering) == TriggerReroute.Scatter, "(the scatter trigger known by its name)");
        var convoy = new GroupPicture
        {
            Id = 8, Name = "Convoy", Nation = "Generic", Intent = BattleIntent.Withdraw, Why = BreakAway.Convoy, Commanded = true, Convoy = true, HoldsAt = Here, Scattered = true,
            Objective = new GroupObjective { Kind = ObjectiveKind.Convoy, Position = GeoPoint.Offset(Here, 270, 300), Name = "Naha" }, HoldOffMinutes = 60, ChargesAtStart = 3, ChargesLeft = 3,
        };
        convoy.Units.AddRange(new[] { Ship("m1", Lst, ContactRole.Merchant), Ship("ff", Escort), Ship("m2", Lst, ContactRole.Merchant) });
        IReadOnlyList<CommandOrder> orders = BattleCommander.Plan(Picture(30, new[] { convoy }, Surface("cg", 30, Cruiser, 65)), null, new CommanderMemory());
        Assert.True(!orders.Any(o => o.GroupId == 8), $"scattered: no order ({Said(orders)})");
    }

    // 12. A deck with two CAP pairs sends one to identify an unknown aircraft, never the second (one stays on station);
    // a pair not done in 12 min goes back on its station. A landing turned home: its campaign task told (Battles.TurnBack).
    public static void OneCapPairStaysOnStationAndTheCampaignHearsOfATurnedLanding()
    {
        DeckPicture kiev = Deck("kiev", "Soviet", Here, DeckKind.Cvs, ("wp_yak-38", 12));
        BattlePicture Look(double minutes)
        {
            BattlePicture p = Picture(minutes, new GroupPicture[0],
                new ContactPicture { Key = "u1", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 90, 40), Name = "air contact" },
                new ContactPicture { Key = "u2", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 180, 40), Name = "air contact" });
            p.Decks.Add(kiev);
            foreach (var (key, pair, bearing) in new[] { ("y1", "y1", 90.0), ("y2", "y1", 90.0), ("y3", "y3", 180.0), ("y4", "y3", 180.0) })
                p.Aircraft.Add(new AircraftPicture { Key = key, PairKey = pair, Type = "wp_yak-38", HomeTag = "kiev", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, bearing, 20) });
            return p;
        }
        var memory = new CommanderMemory();
        List<IdentifyOrder> sent = AirCommander.Plan(Look(10), memory).OfType<IdentifyOrder>().ToList();
        Assert.True(sent.Count == 1 && !sent[0].Release, $"one pair of the two goes, the other stays on station ({string.Join(" | ", sent.Select(o => o.Describe()))})");
        IdentifyOrder back = AirCommander.Plan(Look(22), memory).OfType<IdentifyOrder>().First(o => o.Release);
        Assert.True(back.Reason.Contains("back on its station"), $"12 min without classifying it: back ({back.Describe()})");

        CampaignSim sim = TestWorld.NewSim();
        string ai = "red";
        sim.State.AiSides[ai] = new DynamicCampaignMod.Core.AI.SideAiState { SideId = ai };
        TaskForce landing = sim.State.TaskForces.First(t => t.SideId == ai);
        var task = new DynamicCampaignMod.Core.AI.InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "naha" };
        sim.State.AiSides[ai].Tasks.Add(task);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 1, Point = Here, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "l1", SideId = ai, Kind = BattleUnitKind.Ship, TaskForce = landing, GroupId = landing.Id, UnitIni = "wp_bdk_ropucha" });
        sim.Battles.TurnBack(plan, new Dictionary<int, string> { [landing.Id] = "held off by a stronger enemy for 60 min" });
        Assert.True(task.TurnedBackInBattle == "held off by a stronger enemy for 60 min", "its InvasionTask told: it gives the beach up at its next step");
    }
}
