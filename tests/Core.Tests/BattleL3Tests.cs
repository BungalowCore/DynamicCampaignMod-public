using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25, Battle AI package L3: enemy ships tried to follow an aircraft, and there was a
// significant freeze every game minute at time compression; the swapped-sides test's log) A surface group's lead always a ship
// (FormationLeaders: the ship that led it, else its carrier or landing ship, else its most valuable escort; the game's take-off hand-over
// refused from a ship's formation); intercepts only on threats, one pair a target, no runaway; a submarine's missile salvo its whole load,
// then its datum cleared and no salvo again before the result is looked at, held for a missile strike readying on the same target; no
// route asked for to where a group is; and the look's planners timed on a 40-ship, 80-aircraft picture (the fine seabed search the hot
// spot the helm now takes off the main thread).
internal static class BattleL3Tests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;
    private static readonly FixedCatalog Catalog = new FixedCatalog();

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static FormationLeaders.Member M(string tag, FormationLeaders.MemberKind kind, int index, bool gone = false, bool hvu = false, double value = 0) =>
        new FormationLeaders.Member { Tag = tag, Kind = kind, Index = index, Gone = gone, Hvu = hvu, Value = value };

    // 1. The Kiev's group led by its Yak-38 (the game's take-off hand-over): wrong; the Kiev, the ship that led it, leads again; the Kiev
    // sinking: the landing ship of most value before the escorts; no landing ship: the most valuable escort; a formation of aircraft alone
    // is the game's; a take-off hand-over refused from a ship's (or a boat's) formation, never from an air formation's.
    public static void AShipAlwaysLeadsASurfaceGroup()
    {
        var yak = M("yak", FormationLeaders.MemberKind.Aircraft, 7);
        List<FormationLeaders.Member> group = new[]
        {
            M("kiev", FormationLeaders.MemberKind.Ship, 0, hvu: true, value: 900), M("rogov", FormationLeaders.MemberKind.Ship, 1, hvu: true, value: 300),
            M("sdk55", FormationLeaders.MemberKind.Ship, 2, hvu: true, value: 120), M("udaloy", FormationLeaders.MemberKind.Ship, 3, value: 400),
            M("krivak", FormationLeaders.MemberKind.Ship, 4, value: 150), M("ka27", FormationLeaders.MemberKind.Helicopter, 5), yak,
        }.ToList();
        Assert.True(FormationLeaders.Wrong(yak, group), "an aircraft at the head of ships: wrong");
        Assert.True(FormationLeaders.Best(group, "kiev").Tag == "kiev", "the ship that led it leads again");
        group[0].Gone = true;
        Assert.True(FormationLeaders.Best(group, "kiev").Tag == "rogov", "the Kiev sinking: its landing ship of most value");
        foreach (FormationLeaders.Member m in group.Where(m => m.Hvu))
            m.Gone = true;
        Assert.True(FormationLeaders.Best(group, "kiev").Tag == "udaloy", "no carrier nor landing ship afloat: its most valuable escort");
        Assert.True(FormationLeaders.Best(group.Where(m => FormationLeaders.AirUnit(m.Kind)).ToList()) == null, "no ship: none");
        var flight = new List<FormationLeaders.Member> { yak, M("yak2", FormationLeaders.MemberKind.Aircraft, 1) };
        Assert.True(!FormationLeaders.Wrong(yak, flight), "a flight of aircraft is the game's");
        Assert.True(FormationLeaders.RefusesTakeoffSwap(FormationLeaders.MemberKind.Ship) && FormationLeaders.RefusesTakeoffSwap(FormationLeaders.MemberKind.Submarine)
                    && !FormationLeaders.RefusesTakeoffSwap(FormationLeaders.MemberKind.Aircraft), "the take-off's hand-over refused from a ship's formation only");
    }

    private static DeckPicture Deck(string tag, string nation, GeoPoint at, params (string Type, int Count)[] aboard)
    {
        var read = new AirPictures.DeckRead { Tag = tag, Name = tag, Nation = nation, Kind = DeckKind.Carrier, Position = at };
        foreach (var (type, count) in aboard)
        {
            var a = new AirPictures.AboardRead { Type = type, Count = count };
            foreach (var loadout in Catalog.Aircraft(type).Loadouts)
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = loadout.Name, Ready = count, StrikeReady = count, CapReady = count });
            read.Aboard.Add(a);
        }
        return AirPictures.Deck(Catalog, read);
    }

    private static ContactPicture Air(string key, double nm, double bearing, bool fighter = false, bool striker = false, bool asw = false, bool scout = false) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = true, AirFighter = fighter, AirStriker = striker,
            AirAsw = asw, AirScout = scout, Name = key,
        };

    private static UnitPicture Ship(string tag, GeoPoint at) =>
        new UnitPicture
        {
            Tag = tag, Name = tag, UnitIni = "test", Position = at, CourseDeg = 0, SpeedKn = 15, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(4, 6, 3, 0), Role = ContactRole.Combatant,
        };

    // 2. (The swapped test: a new US pair a minute at one Ka-27PL 105-110 nm off) Three CAP pairs of a US carrier: an ASW helicopter
    // 110 nm off is no target (nor a raider to scramble for); within 30 nm of one of its ships it is. A bomber 100 nm off: one pair, the
    // same pair kept on it, no second pair after it (a new pair up stays on its station); a scout goes on being a target wherever it is.
    public static void InterceptsGoForThreatsOnePairATarget()
    {
        DeckPicture cv = Deck("cv", "US", Here, ("usn_f-14", 10));
        var escort = new GroupPicture { Id = 1, Name = "Carrier group", Nation = "US", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
        escort.Units.Add(Ship("cg", GeoPoint.Offset(Here, 270, 2)));
        BattlePicture Up(double minutes, int pairs, params ContactPicture[] air)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Decks.Add(cv);
            picture.Groups.Add(escort);
            picture.AirTracks.AddRange(air);
            foreach (int p in Enumerable.Range(0, pairs))
                foreach (int w in Enumerable.Range(0, 2))
                    picture.Aircraft.Add(new AircraftPicture
                    {
                        Key = $"f{p}{w}", PairKey = $"pair{p}", Type = "usn_f-14", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 40 + 10 * p, 60),
                    });
            return picture;
        }
        ContactPicture helix = Air("helix", 110, 45, asw: true);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> far = AirCommander.Plan(Up(5, 3, helix), memory);
        Assert.True(!far.OfType<InterceptOrder>().Any(), $"an ASW helicopter 110 nm off: no intercept ({Said(far.OfType<InterceptOrder>())})");
        Assert.True(DeckCommander.Level(Up(5, 3, helix), Doctrine.Of("US")).Raiders.Count == 0, "nor a raider to scramble for");
        ContactPicture near = Air("helix2", 20, 270, asw: true);
        Assert.True(AirCommander.Plan(Up(5, 3, near), new CommanderMemory()).OfType<InterceptOrder>().Count() == 1, "one within 30 nm of its ships: met, by one pair");

        ContactPicture bomber = Air("bomber", 100, 45, striker: true);
        memory = new CommanderMemory();
        List<InterceptOrder> first = AirCommander.Plan(Up(10, 3, bomber, helix), memory).OfType<InterceptOrder>().ToList();
        Assert.True(first.Count == 1 && first[0].TargetKey == "bomber" && first[0].Fresh, $"one pair on the bomber, none on the helicopter ({Said(first)})");
        for (int minute = 11; minute <= 14; minute++)
        {
            List<InterceptOrder> next = AirCommander.Plan(Up(minute, 3 + minute - 10, bomber, helix), memory).OfType<InterceptOrder>().ToList();
            Assert.True(next.Count == 1 && next[0].PairKey == first[0].PairKey && !next[0].Fresh, $"{minute} min: the same pair kept on it, no new pair sent ({Said(next)})");
        }
        Assert.True(AirCommander.Plan(Up(10, 3, Air("may", 150, 45, asw: true, scout: true)), new CommanderMemory()).OfType<InterceptOrder>().Count() == 1,
                    "a patrol aircraft that scouts for missiles is a threat wherever it is");
    }

    private static UnitPicture Ssn(string tag, int harpoons, GeoPoint at)
    {
        var boat = new UnitPicture
        {
            Tag = tag, Name = tag, UnitIni = "sub", Nation = "US", Position = at, CourseDeg = 0, SpeedKn = 5, MaxSpeedKn = 32, Rating = new AutoResolve.Rating(0, 4, 4, 0),
            Role = ContactRole.Combatant, Intent = BattleIntent.Attack, PlanHold = at, MayFire = true,
        };
        boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 20, Full = 20 });
        boat.Weapons.Add(new WeaponPicture
        {
            Ammo = "ugm-84", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = harpoons, Full = harpoons, SpeedKn = 500, Launchers = 4, Loaded = 2,
            CycleSeconds = 5, ReloadSeconds = 60, DelaySeconds = 30,
        });
        return boat;
    }

    private static ContactPicture Surface(string key, double nm, double bearing) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = false, Role = ContactRole.Unknown, Name = key,
            CourseDeg = 0, SpeedKn = 0,
        };

    // (1.0.1 subharpoon; a player: "I love fishing for Harpoon strikes from submarines with a Udaloy, quick and easy ASW") An LA not yet
    // found keeps its Harpoons off a Udaloy 40 nm off (ASW 7: it could hunt it back), told once, and the game's own missile fire at it is
    // held (MissileHolds); it fires at a carrier with that Udaloy beside her (worth giving itself away for); hunted already, at the Udaloy
    // too; within its torpedoes' firing range (10 nm) it keeps its missiles even off a carrier: torpedoes. A force with no ASW to speak of
    // (a Nanuchka, ASW 0) it fires at.
    public static void ASubmarineKeepsItsMissilesOffAForceThatCanHuntItBack()
    {
        ContactPicture Ship(string key, double nm, double bearing, int asw, ContactRole role = ContactRole.Combatant) =>
            new ContactPicture
            {
                Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = true, Role = role, Name = key,
                Rating = new AutoResolve.Rating(4, 3, asw, 0), CourseDeg = 0, SpeedKn = 0,
            };
        BattlePicture Up(double minutes, params ContactPicture[] contacts)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Submarines.Add(Ssn("la", 6, Here));
            picture.Contacts.AddRange(contacts);
            return picture;
        }
        ContactPicture udaloy = Ship("udaloy", 40, 90, 7);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> held = SalvoPlanner.Plan(Up(10, udaloy), memory);
        Assert.True(!held.OfType<SalvoOrder>().Any() && held.OfType<SalvoNote>().Count(n => n.Text.StartsWith("la holds its missiles: the udaloy's force could hunt it back")) == 1,
                    $"no Harpoons at a Udaloy ({Said(held)})");
        Assert.True(!SalvoPlanner.Plan(Up(11, udaloy), memory).OfType<SalvoNote>().Any(n => n.Text.StartsWith("la holds")), "told once");
        Assert.True(SubCommander.MissileHolds(Up(11, udaloy), memory).SequenceEqual(new[] { ("la", "udaloy") }), "the game's own missile fire at it held too");

        ContactPicture carrier = Ship("cv", 41, 92, 0, ContactRole.Carrier);
        IReadOnlyList<CommandOrder> worth = SalvoPlanner.Plan(Up(10, udaloy, carrier), new CommanderMemory());
        Assert.True(worth.OfType<SalvoOrder>().SingleOrDefault()?.TargetKey == "cv", $"a carrier is worth it ({Said(worth)})");

        var hunted = new CommanderMemory();
        hunted.SubOf("la").HuntedAt = 9;
        Assert.True(SalvoPlanner.Plan(Up(10, udaloy), hunted).OfType<SalvoOrder>().Any(), "found already: it fires");

        IReadOnlyList<CommandOrder> close = SalvoPlanner.Plan(Up(10, Ship("cv", 8, 92, 0, ContactRole.Carrier)), new CommanderMemory());
        Assert.True(!close.OfType<SalvoOrder>().Any() && close.OfType<SalvoNote>().Any(n => n.Text.Contains("torpedoes, not missiles")), $"8 nm off: torpedoes ({Said(close)})");

        Assert.True(SalvoPlanner.Plan(Up(10, Ship("nanuchka", 40, 90, 0)), new CommanderMemory()).OfType<SalvoOrder>().Any(), "a force with no ASW: it fires");

        // (Its missiles held off a Udaloy 60 nm off, it doesn't stand off at its Harpoons' reach (an SSGN's 54 nm) all battle:
        // it goes in as a torpedo boat, its way toward its torpedoes' reach. A Nanuchka 60 nm off: an SSGN's stand-off, as before.)
        SubOrder Way(ContactPicture target) => SubCommander.Plan(Up(10, target), new CommanderMemory()).OfType<SubOrder>().Single(o => o.Tag == "la");
        SubOrder torpedoBoat = Way(Ship("udaloy", 60, 90, 7));
        Assert.True(!torpedoBoat.Hold && torpedoBoat.To is GeoPoint inTo && GeoPoint.DistanceNm(inTo, GeoPoint.Offset(Here, 90, 60)) < 20 && !torpedoBoat.Describe().Contains("SSGN"),
                    $"at a Udaloy: in toward its torpedoes' reach, no stand-off ({torpedoBoat.Describe()})");
        SubOrder ssgn = Way(Ship("nanuchka", 60, 90, 0));
        Assert.True(ssgn.Describe().Contains("an SSGN: closes to"), $"at a Nanuchka: an SSGN's stand-off ({ssgn.Describe()})");

        // (Only the force's ASW within the doctrine's SubHuntBackNm (60 nm) of the boat counts: an Oscar 150 nm off a Perry
        // (ASW 5) may fire its SS-N-19s; 40 nm off, it holds them.)
        UnitPicture oscar = Ssn("oscar", 6, Here);
        oscar.Nation = "Soviet";
        oscar.Weapons.RemoveAll(w => w.Kind == WeaponKind.AntiShip);
        oscar.Weapons.Add(new WeaponPicture { Ammo = "ss-n-19", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 300, Rounds = 24, Full = 24, SpeedKn = 1100 });
        BattlePicture Far(double nm) => new BattlePicture { SideId = "red", Minutes = 10 }.Also(p => p.Submarines.Add(oscar)).Also(p => p.Contacts.Add(Ship("perry", nm, 90, 5)));
        Assert.True(SubCommander.HoldsMissiles(Far(150), Doctrine.Soviet, oscar, null, Far(150).Contacts[0]) == null
                    && SubCommander.HoldsMissiles(Far(40), Doctrine.Soviet, oscar, null, Far(40).Contacts[0]) != null, "a Perry 150 nm off: it fires; 40 nm off: held");
    }

    // 3. (The swapped test: the LA fired two Harpoons a minute at one ship after another, then again 2 min after each arrival, closing all
    // the while) Alone in reach of two ships: one salvo of its whole load (nothing kept back) on one of them; at the next looks no salvo of
    // its on the other until that salvo's result is looked at (its arrival and the doctrine's AssessMinutes), then it may fire again; and it
    // clears its datum after its last round (its submarine commander's Evade), as after a torpedo shot.
    public static void ASubmarineFiresItsWholeSalvoThenClearsItsDatum()
    {
        UnitPicture la = Ssn("la", 6, Here);
        BattlePicture Up(double minutes)
        {
            // ((1.0.1 subharpoon) Their stand-in with no ASW: a force that can't hunt it back, so its missiles may go (SubCommander.HoldsMissiles).)
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes, UnknownSurface = new ContactEstimate { Rating = new AutoResolve.Rating(3, 4, 0, 0) } };
            picture.Submarines.Add(la);
            picture.Contacts.AddRange(new[] { Surface("kirov", 50, 90), Surface("udaloy", 52, 100) });
            return picture;
        }
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> first = SalvoPlanner.Plan(Up(10), memory);
        SalvoOrder salvo = first.OfType<SalvoOrder>().Single();
        Assert.True(salvo.Rounds == 6 && salvo.Shots.Single().ShooterTag == "la", $"its whole load at once ({Said(first)})");
        Doctrine us = Doctrine.Of("US");
        SubMemory sub = memory.Subs["la"];
        Assert.True(Math.Abs(sub.MissileAssessAt - (salvo.ArrivalMinutes + us.AssessMinutes)) < 1e-6, $"no salvo again before {salvo.ArrivalMinutes + us.AssessMinutes:0.0} min ({sub.MissileAssessAt:0.0})");
        SalvoShot shot = salvo.Shots.Single();
        Assert.True(Math.Abs(sub.LastShotAt - (shot.LaunchAtMinutes + shot.RippleSeconds / 60)) < 1e-6 && sub.ShotName == salvo.TargetName, "a shot, at its last round, for the datum it clears");
        memory.Launched(salvo.TargetKey, "la", fired: true);
        for (double minute = 11; minute < sub.MissileAssessAt - 1e-6; minute += 1)
        {
            IReadOnlyList<CommandOrder> again = SalvoPlanner.Plan(Up(minute), memory);
            Assert.True(!again.OfType<SalvoOrder>().Any(), $"{minute} min: no salvo before its result is looked at ({Said(again)})");
        }
        Assert.True(SalvoPlanner.Shooters(Up(Math.Ceiling(sub.MissileAssessAt) + 1), memory).Any(s => s.Tag == "la"), "a shooter again once its result is looked at");
        double after = sub.LastShotAt + SubCommander.EvadeDelayMinutes + 0.5;
        BattlePicture later = Up(after);
        later.Contacts.Clear();
        later.Contacts.Add(Surface("kirov", 50, 90));
        IReadOnlyList<CommandOrder> boat = SubCommander.Plan(later, memory);
        Assert.True(boat.OfType<SubPostureOrder>().Any(o => o.Tag == "la" && o.To == SubPosture.Evade) || memory.Subs["la"].Posture == SubPosture.Evade,
                    $"it clears its datum after firing ({Said(boat)})");
        // (Not fired after all (the Game layer couldn't): no datum, no wait.)
        var memory2 = new CommanderMemory();
        SalvoOrder refused = SalvoPlanner.Plan(Up(10), memory2).OfType<SalvoOrder>().Single();
        memory2.Launched(refused.TargetKey, "la", fired: false);
        Assert.True(double.IsNegativeInfinity(memory2.Subs["la"].MissileAssessAt) && double.IsNegativeInfinity(memory2.Subs["la"].LastShotAt), "a salvo not fired: forgotten");
    }

    // 4. (Tied into the carrier's air strike's time-on-target when one is planned) A missile strike readying for the same
    // target: the boat holds its missiles for it (said once); none: it fires; a strike for another target holds nothing.
    public static void ASubmarineHoldsForAStrikeOnItsTarget()
    {
        UnitPicture la = Ssn("la", 4, Here);
        BattlePicture Up(double minutes)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Submarines.Add(la);
            picture.Contacts.Add(Surface("kirov", 50, 90));
            return picture;
        }
        var memory = new CommanderMemory();
        memory.Air.Strikes[1] = new StrikeMemory { Number = 1, TargetKey = "kirov", TargetName = "kirov", Missile = true, Since = 9, ReadyUpMinutes = 30 };
        IReadOnlyList<CommandOrder> held = SalvoPlanner.Plan(Up(10), memory);
        Assert.True(!held.OfType<SalvoOrder>().Any() && held.OfType<SalvoNote>().Count(n => n.Text.Contains("for strike 1")) == 1, $"held for the strike ({Said(held)})");
        Assert.True(!SalvoPlanner.Plan(Up(11), memory).OfType<SalvoNote>().Any(n => n.Text.Contains("for strike 1")), "said once");
        memory.Air.Strikes[1].TargetKey = "other";
        Assert.True(SalvoPlanner.Plan(Up(12), memory).OfType<SalvoOrder>().Count() == 1, "a strike on another target holds nothing");
    }

    // 5. (The swapped test: "Carrier group: no deep way to X from X; it keeps its way (Close)") A move to where its group is already: no
    // route asked for (no grid needed), nothing said, the order dropped (it keeps its way).
    public static void NoRouteToWhereAGroupIs()
    {
        var group = new GroupPicture { Id = 3, Name = "Carrier group", Nation = "US", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
        group.Units.Add(Ship("cv", Here));
        var picture = new BattlePicture { SideId = "blue", Minutes = 1 };
        picture.Groups.Add(group);
        var dropped = new List<string>();
        List<CommandOrder> routed = BattleRoutes.Route(null, picture, new CommandOrder[] { new MoveOrder { GroupId = 3, GroupName = "Carrier group", To = GeoPoint.Offset(Here, 0, 0.2), Reason = "Close" } },
                                                       null, dropped);
        Assert.True(routed.Count == 0 && dropped.Count == 0, $"nothing routed, nothing said ({string.Join(" | ", dropped)})");
    }

    // 5b. The test report counts the new lines under their own heads: the slow looks timed, a group's lead kept from an aircraft.
    public static void TheReportCountsPerfAndLeaderLines()
    {
        var log = new AiTestLog();
        log.Add(AiLogLevel.Info, "Battle AI: 12 min: perf: the commander's look 31.0 ms over 5 frame(s) (the most in one 12.0 ms): routes 12.0, picture red 9.1.");
        log.Add(AiLogLevel.Info, "Battle AI: 13 min: Pacific Fleet Landing Group: led by Yak-38 (an aircraft at the head of a surface group); TAVKR Kiev leads it again, its way (6 points) and its stations as they were (each time, not logged again).");
        Assert.True(log.Count(AiTestLog.Other, "slow looks timed (perf)") == 1 && log.Count(AiTestLog.Other, "a group's lead kept or taken back from an aircraft") == 1,
                    "both counted under their own heads");
    }

    // 6. (The freeze every game minute) The look's planners on a 40-ship, 80-aircraft picture (five groups of eight, a carrier, its 80
    // aircraft up, 20 surface contacts, 40 air tracks), and its routes for five groups' moves through the islands of the Korea Strait: the
    // fine seabed search (SeaWays.Refine, on the main thread before L3) against the campaign grid's way alone (the helm then plans each on
    // the battle's grid off the main thread). Printed; the planners asserted to stay under 50 ms each, the routes without the fine search
    // under a quarter of those with it.
    private static NavGrid _nav;
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")).bounds, TestPaths.Heightmap),
        CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")).bounds);

    public static void TheLookStaysLight()
    {
        GeoPoint centre = new GeoPoint(33.9, 129.0);
        var picture = new BattlePicture { SideId = "red", Minutes = 30 };
        var rng = new Random(7);
        for (int g = 0; g < 5; g++)
        {
            GeoPoint at = GeoPoint.Offset(centre, 72 * g, 25);
            var group = new GroupPicture { Id = g + 1, Name = $"Group {g + 1}", Nation = "Soviet", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = at, PlanTelegraph = 3 };
            for (int s = 0; s < 8; s++)
            {
                UnitPicture ship = Ship($"g{g}s{s}", GeoPoint.Offset(at, 45 * s, s == 0 ? 0 : 3));
                ship.Nation = "Soviet";
                ship.MayFire = true;
                ship.Weapons.Add(new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 60, Rounds = 8, Full = 8, SpeedKn = 600, Launchers = 4, CycleSeconds = 3, DelaySeconds = 10 });
                ship.Weapons.Add(new WeaponPicture { Ammo = "sam", Kind = WeaponKind.AntiAir, AtShips = false, RangeNm = 25, Rounds = 40, Full = 40, SpeedKn = 1500 });
                group.Units.Add(ship);
            }
            picture.Groups.Add(group);
        }
        picture.Decks.Add(Deck("cv", "Soviet", picture.Groups[0].Position, ("usn_f-14", 20)));
        for (int a = 0; a < 80; a++)
            picture.Aircraft.Add(new AircraftPicture
            {
                Key = $"a{a}", PairKey = $"p{a / 2}", Type = "usn_f-14", HomeTag = "cv", Mission = a < 40 ? AirMission.Cap : AirMission.Other, Fighter = true,
                Position = GeoPoint.Offset(centre, rng.NextDouble() * 360, 20 + rng.NextDouble() * 60),
            });
        for (int c = 0; c < 20; c++)
            picture.Contacts.Add(new ContactPicture
            {
                Key = $"c{c}", Kind = TrackKind.Surface, Position = GeoPoint.Offset(centre, rng.NextDouble() * 360, 60 + rng.NextDouble() * 60), Classified = true, Identified = c % 2 == 0,
                Rating = c % 2 == 0 ? new AutoResolve.Rating(4, 6, 3, 0) : (AutoResolve.Rating?)null, Role = c % 2 == 0 ? ContactRole.Combatant : ContactRole.Unknown, Name = $"c{c}",
                ReachNm = 65, CourseDeg = 0, SpeedKn = 15,
            });
        for (int t = 0; t < 40; t++)
            picture.AirTracks.Add(Air($"t{t}", 50 + rng.NextDouble() * 150, rng.NextDouble() * 360, fighter: t % 2 == 0, striker: t % 2 == 1));
        picture.Water = p => 200;

        double Ms(Action action, int times, out long kb)
        {
            action();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < times; i++)
                action();
            kb = (GC.GetAllocatedBytesForCurrentThread() - before) / times / 1024;
            return clock.Elapsed.TotalMilliseconds / times;
        }
        double commander = Ms(() => BattleCommander.Plan(picture, null, new CommanderMemory()), 5, out long commanderKb);
        double air = Ms(() => AirCommander.Plan(picture, new CommanderMemory()), 5, out long airKb);
        double salvos = Ms(() => SalvoPlanner.Plan(picture, new CommanderMemory()), 5, out long salvosKb);
        double axes = Ms(() => ThreatAxes.Air(picture, Doctrine.Of("Soviet"), centre), 5, out long axesKb);

        // (The game's own DEM round the battle, as Battles.Seabed reads it; the campaign grid's ways warmed first, so that the difference is
        // the fine search alone.)
        NavGrid nav = Nav;
        Seabed dem = new SeabedFiles(System.IO.Path.GetDirectoryName(TestPaths.Heightmap), p => nav.DepthM(p)).Around(centre);
        Func<GeoPoint, double> seabed = dem != null ? dem.DepthM : (Func<GeoPoint, double>)(p => nav.DepthM(p));
        List<CommandOrder> Moves() => picture.Groups.Select(g => (CommandOrder)new MoveOrder
        {
            GroupId = g.Id, GroupName = g.Name, To = GeoPoint.Offset(new GeoPoint(34.6, 129.6), 72 * g.Id, 8), Telegraph = 3, Reason = "bench",
        }).ToList();
        int fineWays = 0, coarseWays = 0;
        // (Cold: the campaign grid's searches from where the groups are, never asked before, and the fine search.)
        var coldClock = Stopwatch.StartNew();
        BattleRoutes.Route(nav, picture, Moves(), seabed, null);
        double first = coldClock.Elapsed.TotalMilliseconds;
        // (Again from where the leaders have moved since, as at each look (its code compiled by now).)
        foreach (UnitPicture ship in picture.Groups.SelectMany(g => g.Units))
            ship.Position = GeoPoint.Offset(ship.Position, 0, 4);
        coldClock.Restart();
        BattleRoutes.Route(nav, picture, Moves(), seabed, null);
        double cold = coldClock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"        (the first look's routes, compiling: {first:0.0} ms)");
        // (L3: within the helm's window, each move its end alone, the helm routing it off the main thread; the leaders moved, as at each look.)
        foreach (UnitPicture ship in picture.Groups.SelectMany(g => g.Units))
            ship.Position = GeoPoint.Offset(ship.Position, 90, 4);
        var directClock = Stopwatch.StartNew();
        List<CommandOrder> direct = BattleRoutes.Route(nav, picture, Moves(), null, null, p => true);
        double directMs = directClock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"        (five moves' routes cold: the campaign grid's searches and the fine search {cold:0.0} ms before L3; within the helm's window {directMs:0.00} ms)");
        Assert.True(direct.Count == 5 && direct.OfType<MoveOrder>().All(m => m.Way.Count == 1) && directMs < 5, $"within the helm's window: its end alone ({directMs:0.00} ms)");
        double coarse = Ms(() => coarseWays = BattleRoutes.Route(nav, picture, Moves(), null, null).Count, 3, out long coarseKb);
        double fine = Ms(() => fineWays = BattleRoutes.Route(nav, picture, Moves(), seabed, null).Count, 3, out long fineKb);
        Console.WriteLine($"        (40 ships, 80 aircraft: commander {commander:0.0} ms {commanderKb} KB, air {air:0.0} ms {airKb} KB, salvos {salvos:0.0} ms {salvosKb} KB, "
                          + $"threat axes {axes:0.00} ms {axesKb} KB; five moves' routes {(dem != null ? "on the game's DEM" : "on the heightmap")}: with the fine search "
                          + $"{fine:0.0} ms {fineKb} KB ({fineWays} routed), on the campaign grid alone {coarse:0.0} ms {coarseKb} KB ({coarseWays} routed))");
        Assert.True(commander < 50 && air < 50 && salvos < 50, $"the planners stay light (commander {commander:0.0}, air {air:0.0}, salvos {salvos:0.0} ms)");
        Assert.True(coarse < Math.Max(1, fine / 4), $"the routes without the fine search: {coarse:0.0} ms, with it {fine:0.0} ms");
    }
}
