using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using AirMission = DynamicCampaignMod.Core.BattleAI.AirMission;

// (0.25, Battle AI overhaul, package F: the carrier ops commander) The decks' plans on built
// pictures (Core/BattleAI/DeckCommander, through AirCommander.Plan as the Game layer runs it): the stations, alert and reserve by doctrine
// and threat (quiet, the enemy known, a raid), the scramble from deck alert first, reliefs launched to be on station before the aircraft
// they relieve reach bingo and those sent home once relieved, the commander's launches still on deck counted (no runaway launches), one
// owner of each deck's aircraft (what the plan holds is not the strikes', searches' or hunts'), scouts backing off from fighters closing
// (its side's live tracks only) and going back, spotters replaced, the fighters of a doctrine that keeps its scouts under its CAP going
// for those closing on them, and nothing of it without the carrier ops (the release, the classic battle). (The levers: in-game checks.)
internal static class BattleDeckOpsTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static LoadoutPicture Lo(string name, AirRole role, int ready, int aam = 0, double radius = 500, double readyUp = 15, bool nightAir = true) =>
        new LoadoutPicture { Name = name, Role = role, Ready = ready, StrikeReady = ready, CapReady = ready, AirToAir = aam, RadiusNm = radius, ReadyUpMinutes = readyUp, NightAir = nightAir, Night = nightAir };

    private static AboardPicture Type(string type, int count, bool fighter, string role, params LoadoutPicture[] loadouts)
    {
        var a = new AboardPicture { Type = type, Count = count, Fighter = fighter, Large = !fighter };
        if (role != null)
            a.Roles.Add(role);
        a.Loadouts.AddRange(loadouts);
        return a;
    }

    private static AboardPicture Tomcats(int n, bool nightAir = true) => Type("usn_f-14a", n, true, null, Lo("AirToAir", AirRole.AirSuperiority, n, aam: 6, nightAir: nightAir));
    private static AboardPicture Hawkeyes(int n) => Type("usn_e-2c", n, false, "AEW", Lo("AEW", AirRole.Support, n, readyUp: 30));
    private static AboardPicture Vikings(int n) => Type("usn_s-3a", n, false, "MPA", Lo("ASW", AirRole.Asw, n, readyUp: 30));

    private static DeckPicture Deck(string tag, string nation, DeckKind kind, GeoPoint at, params AboardPicture[] aboard)
    {
        var deck = new DeckPicture { Tag = tag, Name = tag, Nation = nation, Kind = kind, Position = at, Planned = true };
        deck.Aboard.AddRange(aboard);
        return deck;
    }

    private static DeckPicture Kitty() => Deck("cv", "US", DeckKind.Carrier, Here, Tomcats(12), Hawkeyes(4), Vikings(6));

    private static ContactPicture Ship(string key, double nm, double bearing = 90) =>
        new ContactPicture { Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Role = ContactRole.Unknown, Name = key, ReachNm = 65 };

    // An air contact its table holds, `nm` off `from` on `bearing`, flying `course` at `speed` (null: not known); identified as a fighter or a
    // striker, or not identified.
    private static ContactPicture Air(string key, GeoPoint from, double nm, double bearing, bool identified = true, bool fighter = true, bool striker = false,
        double? course = null, double? speed = null, double age = 0) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Air, Position = GeoPoint.Offset(from, bearing, nm), Classified = true, Identified = identified, AirFighter = identified && fighter,
            AirStriker = identified && striker, Name = key, AgeMinutes = age, CourseDeg = course, SpeedKn = speed,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<DeckPicture> decks, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes, DeckOps = true };
        picture.Decks.AddRange(decks);
        picture.Contacts.AddRange(contacts.Where(c => c.Kind != TrackKind.Air));
        picture.AirTracks.AddRange(contacts.Where(c => c.Kind == TrackKind.Air));
        return picture;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static int Launched(IEnumerable<CommandOrder> orders, DeckTask task) => orders.OfType<DeckLaunchOrder>().Where(o => o.Task == task).Sum(o => o.Count);

    // (The plan: "AEW, CAP stations and numbers by doctrine and threat level") A US carrier, nothing of the enemy known: an E-2C up, the
    // F-14s' two pairs, an S-3, two Tomcats on deck alert and two kept aboard; the enemy known (a surface contact on its plot): two E-2Cs, three
    // pairs, four on deck alert. A Kiev: no AEW at sea, its Yak-38s on deck alert and up only once the enemy is known.
    public static void TheStandingPlanFollowsTheDoctrineAndTheThreat()
    {
        DeckPicture cv = Kitty();
        IReadOnlyList<CommandOrder> quiet = AirCommander.Plan(Picture(5, new[] { cv }), new CommanderMemory());
        Assert.True(Launched(quiet, DeckTask.Aew) == 1 && Launched(quiet, DeckTask.Cap) == 4 && Launched(quiet, DeckTask.Mpa) == 1 && Launched(quiet, DeckTask.Alert) == 2,
                    $"quiet: 1 AEW, 4 CAP, 1 S-3, 2 on alert ({Said(quiet)})");
        Assert.True(cv.Holds.TryGetValue("usn_f-14a", out int kept) && kept == 2 && cv.Aboard.First(a => a.Type == "usn_f-14a").Count == 4,
                    $"two Tomcats kept aboard, four left free of twelve ({string.Join(", ", cv.Holds.Select(h => $"{h.Key} {h.Value}"))})");
        Assert.True(quiet.OfType<AirNote>().Any(n => n.Text.StartsWith("deck plan: cv: quiet", StringComparison.Ordinal)), "the deck's plan logged");
        Assert.True(quiet.OfType<DeckLaunchOrder>().All(o => o.Type != "usn_f-14a" || o.Loadout == "AirToAir") && quiet.OfType<DeckLaunchOrder>().Single(o => o.Task == DeckTask.Aew).Type == "usn_e-2c"
                    && quiet.OfType<DeckLaunchOrder>().Single(o => o.Task == DeckTask.Mpa).Type == "usn_s-3a", "each station by its type");

        IReadOnlyList<CommandOrder> threat = AirCommander.Plan(Picture(5, new[] { Kitty() }, Ship("sc", 300)), new CommanderMemory());
        Assert.True(Launched(threat, DeckTask.Aew) == 2 && Launched(threat, DeckTask.Cap) == 6 && Launched(threat, DeckTask.Alert) == 4,
                    $"the enemy known: 2 E-2Cs, 6 CAP, 4 on alert, the last 2 kept aboard ({Said(threat)})");

        DeckPicture kiev = Deck("kiev", "Soviet", DeckKind.Cvs, Here, Type("wp_yak-38", 12, true, null, Lo("AirToAir", AirRole.AirSuperiority, 12, aam: 2, radius: 120)));
        IReadOnlyList<CommandOrder> sovietQuiet = AirCommander.Plan(Picture(5, new[] { kiev }), new CommanderMemory());
        Assert.True(Launched(sovietQuiet, DeckTask.Cap) == 0 && Launched(sovietQuiet, DeckTask.Aew) == 0 && Launched(sovietQuiet, DeckTask.Alert) == 2,
                    $"a Kiev, quiet: two Yak-38s on deck alert, none up ({Said(sovietQuiet)})");
        IReadOnlyList<CommandOrder> sovietThreat = AirCommander.Plan(Picture(5, new[] { Deck("kiev", "Soviet", DeckKind.Cvs, Here, Type("wp_yak-38", 12, true, null, Lo("AirToAir", AirRole.AirSuperiority, 12, aam: 2, radius: 120))) },
            Ship("sc", 300)), new CommanderMemory());
        Assert.True(Launched(sovietThreat, DeckTask.Cap) == 2, $"the enemy known: a pair up ({Said(sovietThreat)})");
    }

    // (Everything launched against one lone destroyer; now just an appropriate response) A ship identified as one that can't reach the
    // deck (its weapons and aircraft, an hour's steaming allowed: DeckCommander.ReachMarginNm) leaves it at its quiet posture; within that, or a carrier whose aircraft reach it,
    // the threat posture. One not identified still raises it (TheStandingPlanFollowsTheDoctrineAndTheThreat): the deck can't tell what it is.
    public static void ADeckAnswersOnlyWhatCanReachIt()
    {
        ContactPicture Known(double nm, double reach)
        {
            ContactPicture ship = Ship("dd", nm);
            ship.Identified = true;
            ship.Role = ContactRole.Combatant;
            ship.ReachNm = reach;
            return ship;
        }
        IReadOnlyList<CommandOrder> far = AirCommander.Plan(Picture(5, new[] { Kitty() }, Known(300, 65)), new CommanderMemory());
        Assert.True(Launched(far, DeckTask.Aew) == 1 && Launched(far, DeckTask.Cap) == 4 && Launched(far, DeckTask.Alert) == 2, $"a lone destroyer 300 nm off: quiet posture ({Said(far)})");
        IReadOnlyList<CommandOrder> beyond = AirCommander.Plan(Picture(5, new[] { Kitty() }, Known(96, 65)), new CommanderMemory());
        Assert.True(Launched(beyond, DeckTask.Cap) == 4, $"just beyond its reach and the margin ({Said(beyond)})");
        IReadOnlyList<CommandOrder> near = AirCommander.Plan(Picture(5, new[] { Kitty() }, Known(90, 65)), new CommanderMemory());
        Assert.True(Launched(near, DeckTask.Aew) == 2 && Launched(near, DeckTask.Cap) == 6 && Launched(near, DeckTask.Alert) == 4, $"close enough to reach it soon: threat ({Said(near)})");
        IReadOnlyList<CommandOrder> carrier = AirCommander.Plan(Picture(5, new[] { Kitty() }, Known(300, 500)), new CommanderMemory());
        Assert.True(Launched(carrier, DeckTask.Cap) == 6, $"a carrier whose aircraft reach it: threat ({Said(carrier)})");

        // (Deck by deck: a ship near one deck leaves another, 360 nm from it, at its quiet posture. An enemy
        // aircraft seen recently raises a deck only within DeckCommander.StaleAirFactor x the doctrine's InterceptNm of it: 600 nm off, the far deck stays quiet.)
        DeckPicture FarDeck() => Deck("far", "US", DeckKind.Carrier, GeoPoint.Offset(Here, 270, 300), Tomcats(12), Hawkeyes(4), Vikings(6));
        IReadOnlyList<CommandOrder> two = AirCommander.Plan(Picture(5, new[] { Kitty(), FarDeck() }, Known(60, 65)), new CommanderMemory());
        int Cap(IReadOnlyList<CommandOrder> orders, string tag) => orders.OfType<DeckLaunchOrder>().Where(o => o.Task == DeckTask.Cap && o.DeckTag == tag).Sum(o => o.Count);
        Assert.True(Cap(two, "cv") == 6 && Cap(two, "far") == 4, $"the near deck up, the far one quiet ({Cap(two, "cv")}, {Cap(two, "far")})");
        IReadOnlyList<CommandOrder> seen = AirCommander.Plan(Picture(5, new[] { Kitty(), FarDeck() }, Known(60, 65), Air("mig", Here, 300, 90, age: 1)), new CommanderMemory());
        Assert.True(Cap(seen, "far") == 4 && Cap(seen, "cv") == 6, $"an enemy aircraft seen lately 600 nm from the far one leaves it quiet ({Cap(seen, "far")}, {Cap(seen, "cv")})");
        IReadOnlyList<CommandOrder> nearFar = AirCommander.Plan(Picture(5, new[] { Kitty(), FarDeck() }, Known(60, 65), Air("mig", Here, 300, 270, age: 1)), new CommanderMemory());
        Assert.True(Cap(nearFar, "far") == 6, $"one over the far deck raises it ({Cap(nearFar, "far")})");
    }

    // (The AI formed a flight of several Hawkeyes in formation) Every AEW aircraft of a deck was placed on one bearing and range, so two and a relief
    // flew as one. Each keeps a station of its own, a free slot taken as it comes up and given back as it goes: the axis, then 60 degrees either side. With no threat
    // axis the first keeps the game's station and the others stand off it. The game can't run here, so the source is read for the last link.
    public static void EachHawkeyeHasAStationOfItsOwn()
    {
        Assert.True(StationPlacing.FreeSlot(new int[0]) == 0 && StationPlacing.FreeSlot(new[] { 0 }) == 1 && StationPlacing.FreeSlot(new[] { 0, 1 }) == 2 && StationPlacing.FreeSlot(new[] { 1 }) == 0,
            "the lowest slot free");
        double Slot(double main, int slot) => StationPlacing.AewSlotBearing(main, slot);
        Assert.True(Slot(300, 0) == 300 && Slot(300, 1) == 0 && Slot(300, 2) == 240 && Slot(300, 3) == 60 && Slot(300, 4) == 180, $"round the axis ({Slot(300, 1)}, {Slot(300, 2)}, {Slot(300, 3)}, {Slot(300, 4)})");
        var at = Enumerable.Range(0, 3).Select(s => StationPlacing.Vector(Slot(300, s), 1000, false)).ToList();
        for (int i = 0; i < at.Count; i++)
            for (int j = i + 1; j < at.Count; j++)
                Assert.True(Math.Sqrt(Math.Pow(at[i].X - at[j].X, 2) + Math.Pow(at[i].Z - at[j].Z, 2)) > 900, $"slots {i} and {j} apart");
        Assert.True(Slot(1000, 0) == 1000 && Slot(1000, 1) == 60 && Slot(1000, 2) == 300, "no axis: the first as the game has it, the others off it");
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game", "Battle", "BattleSession.AirOps.cs"));
        int aew = source.IndexOf("case StationRole.AEW:", source.IndexOf("private static void PlaceAirStations", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(aew > 0 && source.Substring(aew, source.IndexOf("break;", aew, StringComparison.Ordinal) - aew).Contains("AewSlotBearing"), "PlaceAirStations gives each its slot");
    }

    // (The plan: "alert posture"; "count pending/readying/launching aircraft") The commander's launches still on the deck count: a CAP
    // launch readying covers its station, two Tomcats held on deck alert are its alert; nothing launched again at the next look.
    public static void LaunchesStillOnDeckCountAndNothingRunsAway()
    {
        DeckPicture cv = Kitty();
        cv.Tasks.AddRange(Enumerable.Range(0, 4).Select(_ => new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAir", Task = DeckTask.Cap, ReadyInMinutes = 10 }));
        cv.Tasks.Add(new DeckTaskPicture { Type = "usn_e-2c", Loadout = "AEW", Task = DeckTask.Aew, ReadyInMinutes = 20 });
        cv.Tasks.Add(new DeckTaskPicture { Type = "usn_s-3a", Loadout = "ASW", Task = DeckTask.Mpa });
        cv.Tasks.AddRange(Enumerable.Range(0, 2).Select(_ => new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAir", Task = DeckTask.Alert, Held = true }));
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(Picture(6, new[] { cv }), new CommanderMemory());
        Assert.True(!orders.OfType<DeckLaunchOrder>().Any(), $"its launches on deck cover its stations and alert ({Said(orders)})");
    }

    // (The plan: "relief on station before fuel runs out (the relief airborne and on station before the one it replaces leaves)") A US
    // carrier quiet, its four CAP up (its CAP 30 nm out with no threat known: 6 min to fly there, its F-14s' 15 min to ready, 5 to launch:
    // 26 min, on station 10 min before): one with 35 min to bingo is due, one with 37 not; its relief is launched now, no second one while it
    // readies, and the one relieved is sent home once its relief has been up its transit's time, not before.
    public static void ReliefsAreOnStationBeforeBingo()
    {
        var memory = new CommanderMemory();
        BattlePicture Look(double minutes, IEnumerable<AircraftPicture> up, IEnumerable<DeckTaskPicture> tasks)
        {
            DeckPicture cv = Kitty();
            cv.Tasks.Add(new DeckTaskPicture { Type = "usn_e-2c", Loadout = "AEW", Task = DeckTask.Aew });
            cv.Tasks.Add(new DeckTaskPicture { Type = "usn_s-3a", Loadout = "ASW", Task = DeckTask.Mpa });
            cv.Tasks.AddRange(Enumerable.Range(0, 2).Select(_ => new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAir", Task = DeckTask.Alert, Held = true }));
            cv.Tasks.AddRange(tasks);
            BattlePicture p = Picture(minutes, new[] { cv });
            p.Aircraft.AddRange(up);
            return p;
        }
        AircraftPicture Cap(string key, double bingo) =>
            new AircraftPicture { Key = key, Type = "usn_f-14a", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 90, 30), BingoMinutes = bingo, PairKey = key };
        var four = new List<AircraftPicture> { Cap("a", 35), Cap("b", 37), Cap("c", 90), Cap("d", 90) };
        IReadOnlyList<CommandOrder> first = AirCommander.Plan(Look(10, four, new DeckTaskPicture[0]), memory);
        DeckLaunchOrder relief = first.OfType<DeckLaunchOrder>().Single(o => o.Task == DeckTask.Cap);
        Assert.True(relief.Count == 1 && relief.Relieves.Single() == "a" && relief.Reason.Contains("26 min"), $"one relief, for the one due ({Said(first)})");
        Assert.True(!first.OfType<DeckRecallOrder>().Any(), "nobody sent home before its relief is up");
        Assert.True(Math.Abs(DeckCommander.LeadMinutes(15, 30) - 26) < 1e-9, "the lead: ready-up, launch, transit");

        var readying = new[] { new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAir", Task = DeckTask.Cap, ReadyInMinutes = 12 } };
        IReadOnlyList<CommandOrder> second = AirCommander.Plan(Look(11, four, readying), memory);
        Assert.True(!second.OfType<DeckLaunchOrder>().Any(o => o.Task == DeckTask.Cap), $"its relief readying counts: no second launch ({Said(second)})");

        var five = four.Select(a => Cap(a.Key, a.BingoMinutes - 15)).Concat(new[] { Cap("e", 110) }).ToList();
        IReadOnlyList<CommandOrder> up = AirCommander.Plan(Look(25, five, new DeckTaskPicture[0]), memory);
        Assert.True(!up.OfType<DeckRecallOrder>().Any(), $"its relief just up: the one due stays on station ({Said(up)})");
        DeckLaunchOrder next = up.OfType<DeckLaunchOrder>().SingleOrDefault(o => o.Task == DeckTask.Cap);
        Assert.True(next != null && next.Relieves.Single() == "b", $"the next due (b, now 22 min) gets its relief in turn ({Said(up)})");
        var on = five.Select(a => Cap(a.Key, a.BingoMinutes - 7)).ToList();
        IReadOnlyList<CommandOrder> later = AirCommander.Plan(Look(32, on, new[] { new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAir", Task = DeckTask.Cap } }), memory);
        Assert.True(later.OfType<DeckRecallOrder>().Any(o => o.Key == "a") && later.OfType<DeckRecallOrder>().All(o => o.Key == "a"),
                    $"a sent home once its relief has been up 7 min (its transit 6), b kept until its own relief is up ({Said(later)})");
        Assert.True(!AirCommander.Plan(Look(33, on, new[] { new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAir", Task = DeckTask.Cap } }), memory).OfType<DeckRecallOrder>().Any(),
                    "sent home once");
    }

    // (The plan: "fighters on deck alert"; interceptors) A raid of three strikers the US carrier's table holds 100 nm off: one interceptor
    // a raider (the US Navy's), its two Tomcats on deck alert scrambled first, one more readied beyond its reserve; the alert made up again.
    // A raid gone 10 min: its interceptors not on an intercept sent home, once.
    public static void ARaidScramblesTheDeckAlertFirst()
    {
        DeckPicture cv = Kitty();
        cv.Tasks.AddRange(Enumerable.Range(0, 2).Select(_ => new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAir", Task = DeckTask.Alert, Held = true }));
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> raid = AirCommander.Plan(Picture(20, new[] { cv }, Air("r1", Here, 100, 45, striker: true, fighter: false), Air("r2", Here, 102, 47, striker: true, fighter: false),
            Air("r3", Here, 104, 43, striker: true, fighter: false)), memory);
        ScrambleOrder scramble = raid.OfType<ScrambleOrder>().Single();
        Assert.True(scramble.Count == 2 && Launched(raid, DeckTask.Intercept) == 1, $"two scrambled from deck alert, one more readied ({Said(raid)})");
        Assert.True(Launched(raid, DeckTask.Alert) > 0, $"its alert made up again ({Said(raid)})");
        Assert.True(raid.OfType<AirNote>().Any(n => n.Text.Contains("a raid")), "a raid in its plan");

        var after = new List<AircraftPicture>
        {
            new AircraftPicture { Key = "i1", Type = "usn_f-14a", HomeTag = "cv", Mission = AirMission.Intercept, Fighter = true, Position = Here, PairKey = "i1" },
            new AircraftPicture { Key = "i2", Type = "usn_f-14a", HomeTag = "cv", Mission = AirMission.Intercept, Fighter = true, Position = Here, PairKey = "i2", Busy = true },
        };
        BattlePicture soon = Picture(25, new[] { Kitty() });
        soon.Aircraft.AddRange(after);
        Assert.True(!AirCommander.Plan(soon, memory).OfType<DeckRecallOrder>().Any(), "5 min after the raid: its interceptors stay up");
        BattlePicture gone = Picture(31, new[] { Kitty() });
        gone.Aircraft.AddRange(after);
        List<DeckRecallOrder> home = AirCommander.Plan(gone, memory).OfType<DeckRecallOrder>().ToList();
        Assert.True(home.Count == 1 && home[0].Key == "i1", $"11 min after: the one not engaged sent home ({string.Join(", ", home.Select(h => h.Key))})");
        BattlePicture again = Picture(32, new[] { Kitty() });
        again.Aircraft.AddRange(after);
        Assert.True(!AirCommander.Plan(again, memory).OfType<DeckRecallOrder>().Any(o => o.Key == "i1"), "once");
    }

    // (The plan: "no double booking between CAP/strike/hunt/scout"; "reserves") A field with eight fighters able to strike as well: its plan
    // takes its CAP pair, its two on deck alert, and keeps none more (Generic); its strike's escorts and searches see only what is left; the
    // ASW commander's read of the same deck loses what the plan holds aboard, once.
    public static void EachAircraftHasOneOwner()
    {
        AboardPicture hornets = Type("usn_fa-18a", 8, true, null, Lo("AirToAir", AirRole.AirSuperiority, 8, aam: 4), Lo("Strike", AirRole.Strike, 8));
        DeckPicture field = Deck("f", "Generic", DeckKind.Airfield, Here, hornets);
        BattlePicture picture = Picture(5, new[] { field }, Ship("sc", 200));
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(picture, new CommanderMemory());
        int stations = orders.OfType<DeckLaunchOrder>().Sum(o => o.Count);
        int aboard = field.Aboard.Single().Count, held = field.Holds.Values.Sum();
        Assert.True(Launched(orders, DeckTask.Cap) == 4 && Launched(orders, DeckTask.Alert) == 2 && aboard == 2, $"4 CAP and 2 on alert of 8, 2 left ({Said(orders)})");
        Assert.True(field.Aboard.Single().Loadouts.All(l => l.Ready <= aboard && l.CapReady <= aboard && l.StrikeReady <= aboard), "every loadout's count at most what is left");
        int c = orders.OfType<ScoutOrder>().Sum(o => o.Count) + orders.OfType<StrikeOrder>().Sum(o => o.Strikers + o.Escorts.Sum(e => e.Count));
        Assert.True(stations + held + c <= 8, $"no aircraft booked twice: {stations} launched by the plan, {held} held, {c} for searches and strikes");

        var asw = new BattlePicture { SideId = "red", Minutes = 5, DeckOps = true };
        DeckPicture viking = Deck("cv", "US", DeckKind.Carrier, Here, Vikings(4));
        viking.Holds["usn_s-3a"] = 1;
        asw.Decks.Add(viking);
        DeckPicture read = Deck("cv", "US", DeckKind.Carrier, Here, Vikings(4));
        asw.AswDecks.Add(read);
        DeckCommander.ApplyHolds(asw);
        DeckCommander.ApplyHolds(asw);
        Assert.True(read.Aboard.Single().Count == 3 && read.Aboard.Single().Loadouts.Single().Ready == 3, "the S-3 kept aboard for its station's relief is not the hunts' (taken off once)");
    }

    // (The plan: "Night: respect night-capable sensors as the game does") At night a deck whose fighters see no air targets in the dark puts
    // none up nor on alert (the game's own CheckCAPLaunch sends such a CAP home), and says so once; its CAP up without night sight doesn't
    // count.
    public static void AtNightOnlyFightersSeeingInTheDark()
    {
        var memory = new CommanderMemory();
        DeckPicture cv = Deck("cv", "US", DeckKind.Carrier, Here, Tomcats(12, nightAir: false));
        BattlePicture dark = Picture(5, new[] { cv });
        dark.Night = true;
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(dark, memory);
        Assert.True(Launched(orders, DeckTask.Cap) == 0 && Launched(orders, DeckTask.Alert) == 0, $"none able at night ({Said(orders)})");
        Assert.True(orders.OfType<AirNote>().Count(n => n.Text.Contains("no aircraft able to fly its CAP")) == 1, "said once");
        BattlePicture again = Picture(6, new[] { Deck("cv", "US", DeckKind.Carrier, Here, Tomcats(12, nightAir: false)) });
        again.Night = true;
        Assert.True(!AirCommander.Plan(again, memory).OfType<AirNote>().Any(n => n.Text.Contains("no aircraft able")), "not again");

        DeckPicture lit = Deck("cv", "US", DeckKind.Carrier, Here, Tomcats(12));
        BattlePicture night = Picture(5, new[] { lit });
        night.Night = true;
        night.Aircraft.Add(new AircraftPicture { Key = "blind", Type = "usn_f-14a", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = Here, NightAir = false, PairKey = "blind" });
        Assert.True(Launched(AirCommander.Plan(night, new CommanderMemory()), DeckTask.Cap) == 4, "a CAP fighter blind at night doesn't count: four launched");
    }

    // (The plan: "Scout survival") A Soviet Bear-D spotter (a campaign flight orbiting the US group) sees an identified F-14 closing 50 nm
    // off: it backs off 60 nm straight away from it; not again while the way out holds; the fighter gone 3 min: back to its orbit. A fighter
    // heading away, a stale track, a slow unidentified contact: nothing; an unidentified fast mover closing: it backs off.
    public static void AScoutBacksOffFromFightersClosingAndGoesBack()
    {
        var memory = new CommanderMemory();
        GeoPoint at = GeoPoint.Offset(Here, 0, 200);
        var orbit = new List<GeoPoint> { GeoPoint.Offset(at, 45, 11), GeoPoint.Offset(at, 135, 11), GeoPoint.Offset(at, 225, 11), GeoPoint.Offset(at, 315, 11) };
        AircraftPicture bear = new AircraftPicture { Key = "bear", Type = "wp_tu-95rt", Campaign = true, Scout = true, Position = at, Orbit = orbit, PairKey = "bear" };
        BattlePicture Look(double minutes, params ContactPicture[] air)
        {
            BattlePicture p = Picture(minutes, new DeckPicture[0], air);
            p.Aircraft.Add(bear);
            return p;
        }
        Doctrine soviet = Doctrine.Soviet;
        ScoutEvadeOrder evade = DeckCommander.Plan(Look(10, Air("f14", at, 50, 180, course: 0, speed: 500)), memory.Air, soviet).OfType<ScoutEvadeOrder>().Single();
        Assert.True(Math.Abs(GeoPoint.DistanceNm(at, evade.To) - 60) < 0.5 && Math.Abs(GeoPoint.BearingDeg(at, evade.To) - 0) < 1 && !evade.Station,
                    $"60 nm straight away from it ({evade.Describe()})");
        Assert.True(!DeckCommander.Plan(Look(11, Air("f14", at, 45, 182, course: 2, speed: 500)), memory.Air, soviet).OfType<ScoutEvadeOrder>().Any(), "not again on the same way out");
        Assert.True(!DeckCommander.Plan(Look(12), memory.Air, soviet).OfType<ScoutReturnOrder>().Any(), "1 min clear: still out");
        ScoutReturnOrder back = DeckCommander.Plan(Look(15), memory.Air, soviet).OfType<ScoutReturnOrder>().Single();
        Assert.True(back.Orbit == orbit, $"3 min clear: back to its orbit ({back.Describe()})");

        var calm = new CommanderMemory();
        Assert.True(!DeckCommander.Plan(Look(10, Air("away", at, 50, 180, course: 180, speed: 500), Air("old", at, 30, 90, course: 270, speed: 500, age: 2),
                                             Air("slow", at, 30, 270, identified: false, course: 90, speed: 200)), calm.Air, soviet).OfType<ScoutEvadeOrder>().Any(),
                    "heading away, stale, slow and unidentified: nothing");
        Assert.True(DeckCommander.Plan(Look(10, Air("fast", at, 50, 270, identified: false, course: 90, speed: 600)), calm.Air, soviet).OfType<ScoutEvadeOrder>().Count() == 1,
                    "an unidentified fast mover closing: it backs off");
    }

    // (The plan: "USN/NATO keep E-2/S-3 inside the CAP umbrella ... and intercept fighters heading for them") A US carrier's E-2C on its
    // station 100 nm out north, a MiG closing on it from the north-west: it runs home towards the carrier (under its CAP); its patrol
    // station is kept inside the CAP's radius; and the JMSDF's fighters up go for a fighter closing on its E-2C, 150 nm from its ships (beyond
    // the 80 nm it meets raids at); the Soviets' don't (no such doctrine).
    public static void ScoutsUnderTheCapRunHomeAndTheFightersGoForThoseClosing()
    {
        GeoPoint station = GeoPoint.Offset(Here, 0, 100);
        AircraftPicture e2 = new AircraftPicture { Key = "e2", Type = "usn_e-2c", HomeTag = "cv", Mission = AirMission.Aew, Scout = true, Position = station, PairKey = "e2" };
        BattlePicture p = Picture(10, new[] { Kitty() }, Air("mig", station, 40, 330, course: 150, speed: 550));
        p.Aircraft.Add(e2);
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(p, new CommanderMemory());
        ScoutEvadeOrder evade = orders.OfType<ScoutEvadeOrder>().Single();
        Assert.True(evade.Station && Math.Abs(GeoPoint.BearingDeg(station, evade.To) - 180) < 1 && evade.Reason.Contains("under its CAP"), $"home under its CAP ({evade.Describe()})");
        CapOrder cap = orders.OfType<CapOrder>().Single();
        Assert.True(cap.MpaRadiusNm is double mpa && mpa <= cap.RadiusNm + 1e-9, $"its patrol station inside its CAP ({cap.Describe()}, {cap.MpaRadiusNm})");

        foreach (var (doctrine, nation, goes) in new[] { (Doctrine.Japanese, "Japan", true), (Doctrine.Soviet, "Soviet", false) })
        {
            DeckPicture field = Deck("f", nation, DeckKind.Airfield, Here, Tomcats(6));
            BattlePicture q = Picture(10, new[] { field }, Air("mig", GeoPoint.Offset(Here, 0, 120), 30, 0, course: 180, speed: 550));
            q.Aircraft.Add(new AircraftPicture { Key = "e2", Type = "usn_e-2c", HomeTag = "f", Mission = AirMission.Aew, Scout = true, Position = GeoPoint.Offset(Here, 0, 120), PairKey = "e2" });
            q.Aircraft.Add(new AircraftPicture { Key = "cap1", Type = "usn_f-14a", HomeTag = "f", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 0, 40), PairKey = "cap1" });
            IReadOnlyList<CommandOrder> fight = AirCommander.Plan(q, new CommanderMemory(), doctrine);
            InterceptOrder intercept = fight.OfType<InterceptOrder>().SingleOrDefault();
            Assert.True(goes ? intercept != null && intercept.TargetKey == "mig" && intercept.Reason.Contains("closing on one of its scouts") : intercept == null,
                        $"{doctrine.Name}: {(goes ? "a pair on the fighter closing on its E-2C" : "no intercept 150 nm out")} ({Said(fight)})");
        }
    }

    // (The plan: "a lost or leaving scout is replaced (from a deck/field in the battle if one has it; campaign spotters can't be replaced
    // unless a deck has the type)"; "every scout is relieved on station before it leaves") The Bear-D spotter shot down: a Tu-95RT from the
    // field takes its orbit (laps of it, then home), once; due (its bingo within its relief's lead) it is replaced before it leaves; with no
    // deck holding a scout, said once.
    public static void ALostOrLeavingSpotterIsReplaced()
    {
        GeoPoint at = GeoPoint.Offset(Here, 90, 300);
        var orbit = new List<GeoPoint> { GeoPoint.Offset(at, 45, 11), GeoPoint.Offset(at, 135, 11), GeoPoint.Offset(at, 225, 11), GeoPoint.Offset(at, 315, 11) };
        AircraftPicture Bear(double bingo) => new AircraftPicture { Key = "bear", Type = "wp_tu-95rt", Campaign = true, Scout = true, Position = at, Orbit = orbit, PairKey = "bear", BingoMinutes = bingo };
        DeckPicture Field() => Deck("field", "Soviet", DeckKind.Airfield, Here, Type("wp_tu-95rt", 2, false, "Recon", Lo("Recon", AirRole.Recon, 2, radius: 3000, readyUp: 60)));
        Doctrine soviet = Doctrine.Soviet;

        var memory = new CommanderMemory();
        BattlePicture seen = Picture(10, new[] { Field() });
        seen.Aircraft.Add(Bear(600));
        Assert.True(!DeckCommander.Plan(seen, memory.Air, soviet).OfType<ScoutOrder>().Any(), "on station with fuel: nothing");
        IReadOnlyList<CommandOrder> lost = DeckCommander.Plan(Picture(11, new[] { Field() }), memory.Air, soviet);
        ScoutOrder replace = lost.OfType<ScoutOrder>().Single();
        Assert.True(replace.Type == "wp_tu-95rt" && replace.Orbit == orbit && replace.Replaces == "bear" && replace.Way.Count > orbit.Count && GeoPoint.DistanceNm(replace.Way.Last(), Here) < 0.1,
                    $"a Tu-95RT takes its orbit, laps of it, then home ({replace.Describe()})");
        Assert.True(!DeckCommander.Plan(Picture(12, new[] { Field() }), memory.Air, soviet).OfType<ScoutOrder>().Any(), "once");

        var due = new CommanderMemory();
        BattlePicture fuel = Picture(10, new[] { Field() });
        fuel.Aircraft.Add(Bear(100));
        double lead = DeckCommander.LeadMinutes(60, GeoPoint.DistanceNm(Here, GeoPoint.Offset(at, 0, 0)));
        Assert.True(100 <= lead + soviet.ReliefMarginMinutes, "the test's bingo within the lead");
        Assert.True(DeckCommander.Plan(fuel, due.Air, soviet).OfType<ScoutOrder>().Single().Reason.Contains("bingo"), "replaced before it must leave");

        var none = new CommanderMemory();
        BattlePicture alone = Picture(10, new DeckPicture[0]);
        alone.Aircraft.Add(Bear(600));
        DeckCommander.Plan(alone, none.Air, soviet);
        IReadOnlyList<CommandOrder> said = DeckCommander.Plan(Picture(11, new DeckPicture[0]), none.Air, soviet);
        Assert.True(said.OfType<AirNote>().Count(n => n.Text.Contains("no deck in the battle holds a scout")) == 1 && !said.OfType<ScoutOrder>().Any(), $"no deck has one: said ({Said(said)})");
    }

    // (The release; the classic battle) Without the carrier ops (DeckOps off: its lever failed, the air given back, classic), no deck plan,
    // no scout orders, the air commander's reserve as package C's, the CAP's patrol radius the game's.
    public static void NothingOfItWithoutTheCarrierOps()
    {
        DeckPicture cv = Kitty();
        cv.Planned = false;
        BattlePicture p = Picture(10, new[] { cv }, Air("mig", GeoPoint.Offset(Here, 0, 100), 30, 0, course: 180, speed: 550));
        p.DeckOps = false;
        p.Aircraft.Add(new AircraftPicture { Key = "e2", Type = "usn_e-2c", HomeTag = "cv", Mission = AirMission.Aew, Scout = true, Position = GeoPoint.Offset(Here, 0, 100), PairKey = "e2" });
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(p, new CommanderMemory());
        Assert.True(!orders.Any(o => o is DeckLaunchOrder || o is ScrambleOrder || o is DeckRecallOrder || o is ScoutEvadeOrder || o is ScoutReturnOrder)
                    && !orders.OfType<AirNote>().Any(n => n.Text.StartsWith("deck plan", StringComparison.Ordinal)), $"none of the carrier ops' ({Said(orders)})");
        Assert.True(orders.OfType<CapOrder>().All(c => c.MpaRadiusNm == null) && AirCommander.Reserve(Doctrine.UsNavy, cv) == Doctrine.UsNavy.CapReserve, "package C's own");
        Assert.True(cv.Holds.Count == 0 && cv.Aboard.First(a => a.Type == "usn_f-14a").Count == 12, "nothing held");
    }

    // (Night alerts) At nightfall two Tomcats held on deck alert in a fit blind at night are stood down and two seeing
    // at night readied instead; a raid at night scrambles none of the blind ones.
    public static void AtNightfallBlindAlertsStandDown()
    {
        DeckTaskPicture Blind() => new DeckTaskPicture { Type = "usn_f-14a", Loadout = "AirToAirDay", Task = DeckTask.Alert, Held = true, NightAir = false };
        DeckPicture cv = Kitty();
        cv.Tasks.AddRange(new[] { Blind(), Blind() });
        BattlePicture dark = Picture(5, new[] { cv });
        dark.Night = true;
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(dark, new CommanderMemory());
        AlertStandDownOrder down = orders.OfType<AlertStandDownOrder>().Single();
        Assert.True(down.Count == 2 && down.Loadout == "AirToAirDay" && Launched(orders, DeckTask.Alert) == 2, $"two stood down, two seeing at night readied ({Said(orders)})");

        DeckPicture raided = Kitty();
        raided.Tasks.AddRange(new[] { Blind(), Blind() });
        BattlePicture raid = Picture(5, new[] { raided }, Air("r1", Here, 100, 45, striker: true, fighter: false));
        raid.Night = true;
        IReadOnlyList<CommandOrder> night = AirCommander.Plan(raid, new CommanderMemory());
        Assert.True(!night.OfType<ScrambleOrder>().Any() && Launched(night, DeckTask.Intercept) == 1, $"no blind alert scrambled: an interceptor seeing at night readied ({Said(night)})");
    }

    // (Which loadouts are readied: the strike / CAP / ASW mix by doctrine and threat) A US carrier with ten A-6s,
    // four S-3s and six SH-3s: quiet, no A-6 readied to strike, an SH-3 and an S-3 kept for the hunts; an enemy ship known, three quarters of
    // its A-6s (8) readied in their strike loadout and its strike drawn from those alone; a submarine known, two of each kept for the hunts;
    // the hunts' own read of the deck loses the A-6s readied to strike, not those kept for them. A Soviet field readies all its Tu-22Ms.
    public static void TheLoadoutMixFollowsDoctrineAndThreat()
    {
        AboardPicture Helos() { var h = new AboardPicture { Type = "usn_sh-3h", Count = 6, Helicopter = true }; h.Loadouts.Add(Lo("ASW", AirRole.Asw, 6, radius: 150)); return h; }
        DeckPicture Carrier() => Deck("cv", "US", DeckKind.Carrier, Here, Tomcats(12), Hawkeyes(4), Vikings(4),
            Type("usn_a-6e", 10, false, null, new LoadoutPicture { Name = "Strike", Role = AirRole.Strike, Ready = 10, StrikeReady = 10, Bombs = 6, RadiusNm = 500, ReadyUpMinutes = 30 }),
            Helos());

        DeckPicture quietDeck = Carrier();
        AirCommander.Plan(Picture(5, new[] { quietDeck }), new CommanderMemory());
        Assert.True(!quietDeck.Readied.Any(r => r.Strike) && quietDeck.Readied.Single(r => r.Type == "usn_sh-3h").Count == 1 && quietDeck.Readied.Single(r => r.Type == "usn_s-3a").Count == 1,
                    $"quiet: nothing readied to strike, an SH-3 and an S-3 for the hunts ({string.Join(", ", quietDeck.Readied.Select(r => $"{r.Count} {r.Type}"))})");

        // ((1.0.1 clean-up: stale since 1.0.1 d2-loadouts, not a bug) Bombers no longer go at a surface force not yet identified (its
        // stand-in's SAM ring, AirCommander.BombsRefused): the readied A-6s' strike is made at an identified ship (no SAMs known), and at the same
        // ship unidentified none is.)
        DeckPicture blindDeck = Carrier();
        IReadOnlyList<CommandOrder> blind = AirCommander.Plan(Picture(5, new[] { blindDeck }, Ship("sc", 200)), new CommanderMemory());
        Assert.True(!blind.OfType<StrikeOrder>().Any(), $"unidentified: no bombers sent ({Said(blind)})");
        DeckPicture threatDeck = Carrier();
        ContactPicture seen = Ship("sc", 200);
        seen.Identified = true;
        BattlePicture threat = Picture(5, new[] { threatDeck }, seen);
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(threat, new CommanderMemory());
        DeckReady strike = threatDeck.Readied.Single(r => r.Strike);
        Assert.True(strike.Type == "usn_a-6e" && strike.Loadout == "Strike" && strike.Count == 8, $"8 A-6s readied to strike ({Said(orders)})");
        Assert.True(orders.OfType<DeckReadyOrder>().Count() == 1, "the mix told");
        StrikeOrder made = orders.OfType<StrikeOrder>().SingleOrDefault();
        Assert.True(made != null && made.Types.Single() == "usn_a-6e" && made.Strikers <= 8, $"its strike from the readied alone ({Said(orders)})");

        DeckPicture subDeck = Carrier();
        BattlePicture sub = Picture(5, new[] { subDeck });
        sub.SubDatums.Add(new ContactPicture { Key = "datum", Kind = TrackKind.Submarine, Position = GeoPoint.Offset(Here, 0, 30), Classified = true });
        AirCommander.Plan(sub, new CommanderMemory());
        Assert.True(subDeck.Readied.Single(r => r.Type == "usn_sh-3h").Count == 2 && subDeck.Readied.Single(r => r.Type == "usn_s-3a").Count == 2, "a submarine known: two of each for the hunts");

        threat.AswDecks.Add(Deck("cv", "US", DeckKind.Carrier, Here, Type("usn_a-6e", 10, false, null, Lo("Strike", AirRole.Strike, 10)), Helos()));
        DeckCommander.ApplyHolds(threat);
        Assert.True(threat.AswDecks[0].Aboard.Single(a => a.Type == "usn_a-6e").Count == 2 && threat.AswDecks[0].Aboard.Single(a => a.Type == "usn_sh-3h").Count == 6,
                    "the hunts' read: the A-6s readied to strike off, the SH-3s kept for the hunts theirs");

        DeckPicture field = Deck("f", "Soviet", DeckKind.Airfield, Here,
            Type("wp_tu-22m", 12, false, null, new LoadoutPicture { Name = "AntiShip", Role = AirRole.AntiShip, Ready = 12, StrikeReady = 12, RadiusNm = 1000, ReadyUpMinutes = 60,
                AntiShip = new WeaponPicture { Ammo = "asm", Rounds = 2, Full = 2, RangeNm = 60, SpeedKn = 540 } }));
        AirCommander.Plan(Picture(5, new[] { field }, Ship("sc", 300)), new CommanderMemory());
        Assert.True(field.Readied.Single(r => r.Strike).Count == 12, "the Soviets: every Tu-22M readied to strike");
    }

    // A helicopter AEW (a Sea King AEW) flies its deck's AEW on a short station; the game's readying of a computer
    // side's deck (its active time off each ready-up) shortens a relief's lead; a patrol station's lead from the deck's own radius.
    public static void HelicopterAewActiveTimeAndPatrolRadius()
    {
        var king = new AboardPicture { Type = "rn_sea_king_aew", Count = 3, Helicopter = true };
        king.Roles.Add("AEW");
        king.Loadouts.Add(Lo("AEW", AirRole.Support, 3, radius: 150, readyUp: 20));
        DeckPicture invincible = Deck("cvs", "UK", DeckKind.Cvs, Here, king);
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(Picture(5, new[] { invincible }), new CommanderMemory());
        Assert.True(orders.OfType<DeckLaunchOrder>().Single(o => o.Task == DeckTask.Aew).Type == "rn_sea_king_aew", $"the Sea King AEW up ({Said(orders)})");

        Assert.True(Math.Abs(DeckCommander.ReadyUpOf(new DeckPicture { ActiveMinutes = 40 }, 15)) < 1e-9 && Math.Abs(DeckCommander.ReadyUpOf(new DeckPicture { ActiveMinutes = 10 }, 15) - 5) < 1e-9,
                    "the game's AI ready-up less the deck's active time");
        DeckPicture cv = Kitty();
        cv.ActiveMinutes = 60;
        cv.Tasks.Add(new DeckTaskPicture { Type = "usn_e-2c", Loadout = "AEW", Task = DeckTask.Aew });
        cv.Tasks.Add(new DeckTaskPicture { Type = "usn_s-3a", Loadout = "ASW", Task = DeckTask.Mpa });
        BattlePicture p = Picture(70, new[] { cv });
        foreach (var (key, bingo) in new[] { ("a", 20.0), ("b", 25.0), ("c", 90.0), ("d", 90.0) })
            p.Aircraft.Add(new AircraftPicture { Key = key, Type = "usn_f-14a", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = Here, BingoMinutes = bingo, PairKey = key });
        DeckLaunchOrder relief = AirCommander.Plan(p, new CommanderMemory()).OfType<DeckLaunchOrder>().Single(o => o.Task == DeckTask.Cap);
        Assert.True(relief.Relieves.Single() == "a", $"its lead 11 min (ready-up done, launch, transit): a (20 min) due, b (25) not ({relief.Describe()})");

        Assert.True(Math.Abs(DeckCommander.StationNm(new DeckPicture { Tag = "x", MpaRadiusNm = 150 }, new AirMemory(), Doctrine.Generic, DeckTask.Mpa) - 150) < 1e-9
                    && Math.Abs(DeckCommander.MpaRadius(Doctrine.UsNavy, 100, 150) - 80) < 1e-9, "the patrol station: the deck's own radius, inside the CAP under it");
    }

    private static ContactPicture Known(string key, double nm, int aaw, ContactRole role = ContactRole.Combatant, int carrierFighters = 0) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, nm), Classified = true, Identified = true, Role = role, Name = key, ReachNm = 65,
            Rating = new DynamicCampaignMod.Core.Sim.AutoResolve.Rating(aaw, 6, 3, 0), CarrierFighters = carrierFighters,
        };

    // A strike against a target needing more aircraft than the deck holds launches as it did before the plan
    // (the aircraft kept back join the readied): a US field's 20 A-6s against a cruiser rated 16 (24 wanted, 18 at least): all 20; a JMSDF
    // field's 12 F-1-type strikers against one rated 16 (16 wanted, 8 at least): all 12.
    public static void AStrikeNeedingMoreThanIsReadiedStillLaunches()
    {
        foreach (var (nation, count) in new[] { ("US", 20), ("Japan", 12) })
        {
            DeckPicture field = Deck("f", nation, DeckKind.Airfield, Here,
                Type("a-6", count, false, null, new LoadoutPicture { Name = "Strike", Role = AirRole.Strike, Ready = count, StrikeReady = count, Bombs = 6, RadiusNm = 500, ReadyUpMinutes = 30 }));
            IReadOnlyList<CommandOrder> orders = AirCommander.Plan(Picture(5, new[] { field }, Known("cg", 200, 16)), new CommanderMemory());
            StrikeOrder strike = orders.OfType<StrikeOrder>().SingleOrDefault();
            Assert.True(strike != null && strike.Strikers == count && field.Readied.Single(r => r.Strike).Count < count,
                        $"{nation}: all {count} go though only a share was readied ({Said(orders)})");
        }
    }

    // A type with two strike loadouts: the plan readies its Harpoon one (missiles first), out of reach of a
    // cruiser 200 nm off; the strike falls back on its bombs and still takes all 20 A-6s, as before the plan (every loadout's counts given
    // back as they were).
    public static void AnotherLoadoutOfAReadiedTypeKeepsItsCounts()
    {
        DeckPicture field = Deck("f", "US", DeckKind.Airfield, Here,
            Type("a-6", 20, false, null,
                 new LoadoutPicture { Name = "AntiShip", Role = AirRole.AntiShip, Ready = 20, StrikeReady = 20, RadiusNm = 150, ReadyUpMinutes = 30,
                     AntiShip = new WeaponPicture { Ammo = "harpoon", Rounds = 2, Full = 2, RangeNm = 60, SpeedKn = 500 } },
                 new LoadoutPicture { Name = "Strike", Role = AirRole.Strike, Ready = 20, StrikeReady = 20, Bombs = 6, RadiusNm = 500, ReadyUpMinutes = 30 }));
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(Picture(5, new[] { field }, Known("cg", 200, 16)), new CommanderMemory());
        Assert.True(field.Readied.Single(r => r.Strike).Loadout == "AntiShip", "the Harpoon loadout readied");
        StrikeOrder strike = orders.OfType<StrikeOrder>().SingleOrDefault();
        Assert.True(strike != null && strike.Loadout == "Strike" && strike.Strikers == 20, $"the bombs, all 20 ({Said(orders)})");
    }

    // A fighter that also carries bombs (a MiG-23) is not readied to strike: a Soviet field's MiG-23s and
    // Tu-22Ms against an identified carrier: all the Tu-22Ms readied and striking, MiG-23s escorting them at the Soviet escort ratio.
    public static void FightersAreNotReadiedToStrikeAndStillEscort()
    {
        DeckPicture field = Deck("f", "Soviet", DeckKind.Airfield, Here,
            Type("wp_mig-23mld", 12, true, null, Lo("AirToAir", AirRole.AirSuperiority, 12, aam: 2, radius: 500),
                 new LoadoutPicture { Name = "Strike", Role = AirRole.Strike, Ready = 12, StrikeReady = 12, Bombs = 4, RadiusNm = 400, ReadyUpMinutes = 30 }),
            Type("wp_tu-22m", 12, false, null, new LoadoutPicture { Name = "AntiShip", Role = AirRole.AntiShip, Ready = 12, StrikeReady = 12, RadiusNm = 1000, ReadyUpMinutes = 60,
                AntiShip = new WeaponPicture { Ammo = "asm", Rounds = 2, Full = 2, RangeNm = 60, SpeedKn = 540 } }));
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(Picture(5, new[] { field }, Known("cv", 300, 5, ContactRole.Carrier, carrierFighters: 16)), new CommanderMemory());
        Assert.True(field.Readied.Where(r => r.Strike).All(r => r.Type == "wp_tu-22m"), "only the Tu-22Ms readied to strike");
        StrikeOrder strike = orders.OfType<StrikeOrder>().Single();
        int escorts = strike.Escorts.Sum(e => e.Count);
        // (Its package 8 Tu-22Ms by the missiles needed, all 12 for the carrier: a quarter of the 8 as escorts, as package C sizes them.)
        Assert.True(strike.Types.Single() == "wp_tu-22m" && escorts == (int)Math.Ceiling(Doctrine.Soviet.EscortRatio * 8 - 1e-9) && strike.Escorts.All(e => e.Type == "wp_mig-23mld"),
                    $"MiG-23s escort at the Soviet ratio ({strike.Describe()})");
    }
}
