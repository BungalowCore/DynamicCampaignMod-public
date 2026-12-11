using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.25, Battle AI package L5: "Your Soviet SAG vs a US carrier group", swapped sides) The CAP orders' frame spikes
// (station hysteresis, the patrol stations' "ahead" axis, a few placings a frame); strike 1 re-planned on every other ship of the SAG; its
// launch inside the SAM ring; a 21-aircraft iron-bomb strike with S-3s at a SAM ship; the SSN's hold and its re-aims every minute; the
// SEAD A-6s holding inside the Kirov's ring.
internal static class BattleL5Tests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;
    private const double UnitPerNm = 27.559496;

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static ContactPicture Ship(string key, GeoPoint at, double samNm = 0, bool identified = true, bool emitting = false) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = at, Classified = true, Identified = identified, Role = identified ? ContactRole.Combatant : ContactRole.Unknown,
            Name = key, Rating = identified ? new AutoResolve.Rating(4, 6, 3, 0) : (AutoResolve.Rating?)null, AawReachNm = samNm, ReachNm = 65, CourseDeg = 0, SpeedKn = 0,
            Emitting = emitting,
        };

    private static UnitPicture Ssn(string tag, GeoPoint at)
    {
        var boat = new UnitPicture
        {
            Tag = tag, Name = tag, UnitIni = "sub", Nation = "US", Position = at, CourseDeg = 0, SpeedKn = 5, MaxSpeedKn = 32, Rating = new AutoResolve.Rating(0, 4, 4, 0),
            Role = ContactRole.Combatant, Intent = BattleIntent.Attack, PlanHold = at, MayFire = true,
        };
        boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 20, Full = 20 });
        boat.Weapons.Add(new WeaponPicture
        {
            Ammo = "ugm-84", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 4, Full = 4, SpeedKn = 500, Launchers = 4, Loaded = 2,
            CycleSeconds = 5, ReloadSeconds = 60, DelaySeconds = 30,
        });
        return boat;
    }

    private static StrikePicture OnItsWay(string target, GeoPoint leader, StrikePhase phase = StrikePhase.Transit) => new StrikePicture
    {
        Number = 1, TargetKey = target, Phase = phase, Aircraft = 6, Missiles = 24, Leader = leader, LeaderSpeedKn = 420, LaunchNm = 65, Nation = "US",
        Weapon = new WeaponPicture { Ammo = "agm-84c", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, SpeedKn = 500 },
    };

    // 1. (Strike 1, ordered on the Kirov, the aircraft shooter of a new salvo on the Sovremennyy, the Krivak, the Udaloy at 30-32 min) A
    // strike on its way is the shooter of its own target's salvo alone: planned on the Kirov at 29 min, its shot given (Launched: the Kirov's
    // salvo committed, out of the targets), no salvo of it on any other ship at the looks after. An SSN in reach of the Udaloy alone fires
    // on it on its own (it was never the strike's).
    public static void AStrikeIsTheShooterOfItsOwnTargetsSalvoAlone()
    {
        GeoPoint kirov = GeoPoint.Offset(Here, 90, 100), udaloy = GeoPoint.Offset(Here, 0, 100);
        BattlePicture Up(double minutes)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Contacts.AddRange(new[] { Ship("kirov", kirov, 50), Ship("sovremenny", GeoPoint.Offset(kirov, 0, 5), 13), Ship("krivak", GeoPoint.Offset(kirov, 180, 5), 8),
                                              Ship("udaloy", udaloy, 8) });
            picture.Strikes.Add(OnItsWay("kirov", GeoPoint.Offset(kirov, 270, 150)));
            picture.Submarines.Add(Ssn("la", GeoPoint.Offset(Here, 0, 50)));
            return picture;
        }
        var memory = new CommanderMemory();
        BattlePicture first = Up(29);
        IReadOnlyList<CommandOrder> orders = SalvoPlanner.Plan(first, memory, Doctrine.UsNavy, AirCommander.Shooters(first));
        SalvoOrder onKirov = orders.OfType<SalvoOrder>().Single(s => s.TargetKey == "kirov");
        Assert.True(onKirov.Shots.Single().ShooterTag == "strike:1", $"the strike's salvo on the Kirov ({Said(orders)})");
        SalvoOrder boat = orders.OfType<SalvoOrder>().SingleOrDefault(s => s.TargetKey == "udaloy");
        Assert.True(boat != null && boat.Shots.Single().ShooterTag == "la", $"the SSN fires on the Udaloy, in its reach, on its own ({Said(orders)})");
        memory.Launched("kirov", "strike:1", fired: true);
        memory.Launched("udaloy", "la", fired: true);
        for (double minute = 30; minute <= 33; minute++)
        {
            BattlePicture later = Up(minute);
            IReadOnlyList<CommandOrder> again = SalvoPlanner.Plan(later, memory, Doctrine.UsNavy, AirCommander.Shooters(later));
            Assert.True(!again.OfType<SalvoOrder>().Any(s => s.Shots.Any(x => x.ShooterTag == "strike:1")),
                        $"{minute} min: strike 1 never re-planned on another ship ({Said(again)})");
        }
    }

    // 2. (The SSN held "for strike 1" and never fired) A boat holds its missiles for a missile strike on its target only while that strike
    // readies (its order's ready-up): with the strike on its way but no shooter (its launch range unread), retreating or over, it fires.
    public static void ABoatHoldsForAStrikeOnlyWhileItReadies()
    {
        GeoPoint kirov = GeoPoint.Offset(Here, 90, 50);
        BattlePicture Up(double minutes, StrikePhase? phase)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Submarines.Add(Ssn("la", Here));
            picture.Contacts.Add(Ship("kirov", kirov, 50, identified: false));
            if (phase is StrikePhase p)
            {
                StrikePicture strike = OnItsWay("kirov", GeoPoint.Offset(kirov, 270, 200), p);
                strike.LaunchNm = 0;
                picture.Strikes.Add(strike);
            }
            return picture;
        }
        CommanderMemory Readying() =>
            new CommanderMemory { Air = { Strikes = { [1] = new StrikeMemory { Number = 1, TargetKey = "kirov", TargetName = "kirov", Missile = true, Since = 9, ReadyUpMinutes = 30 } } } };
        IReadOnlyList<CommandOrder> held = SalvoPlanner.Plan(Up(10, StrikePhase.Preparing), Readying());
        Assert.True(!held.OfType<SalvoOrder>().Any() && held.OfType<SalvoNote>().Any(n => n.Text.Contains("for strike 1")), $"held while it readies ({Said(held)})");
        foreach (StrikePhase phase in new[] { StrikePhase.Transit, StrikePhase.Retreating, StrikePhase.Finished })
        {
            IReadOnlyList<CommandOrder> free = SalvoPlanner.Plan(Up(12, phase), Readying());
            Assert.True(free.OfType<SalvoOrder>().Count() == 1, $"{phase}: the boat fires on its own ({Said(free)})");
        }
    }

    // 3. (Strike 1's A-6s lost, "0 missiles fired"; they may fire on a poor track if it comes to it) The game's
    // MissileAttack launches at its weapon's range only on a track its side holds to 20 nm, else flies on at the target. A strike stalled
    // at its launch range fires at the target's datum (led along its track) while its side's track is within its doctrine's
    // DatumStrikeMinutes (the US Navy's 30), once; older, it is called back. Never recalled merely because the enemy's ring closed over it on
    // its transit; in the game's attack state, inside a ring, its track too old to fire at: called back (the last resort). And the report
    // counts an air strike's missiles, at its run or at its datum.
    public static void AStrikeOnAPoorTrackFiresAtItsDatumOrIsCalledBack()
    {
        GeoPoint kirov = GeoPoint.Offset(Here, 0, 120);
        CommanderMemory Memory() =>
            new CommanderMemory { Air = { Strikes = { [1] = new StrikeMemory { Number = 1, TargetKey = "kirov", TargetName = "kirov", Missile = true, Since = 1, ReadyUpMinutes = 30, Seen = true } } } };
        BattlePicture Up(double leaderNm, double age, bool inAttack, bool stalled)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = 44 };
            ContactPicture track = Ship("kirov", kirov, 50);
            (track.AgeMinutes, track.CourseDeg, track.SpeedKn) = (age, 90, 20);
            picture.Contacts.Add(track);
            StrikePicture strike = OnItsWay("kirov", GeoPoint.Offset(kirov, 180, leaderNm));
            (strike.InAttack, strike.Stalled) = (inAttack, stalled);
            picture.Strikes.Add(strike);
            return picture;
        }
        CommanderMemory memory = Memory();
        IReadOnlyList<CommandOrder> datum = AirCommander.Plan(Up(64, 10, true, true), memory, Doctrine.UsNavy);
        StrikeDatumOrder fire = datum.OfType<StrikeDatumOrder>().SingleOrDefault();
        Assert.True(fire != null && !datum.OfType<StrikeAbortOrder>().Any() && memory.Air.Strikes[1].DatumFired, $"stalled at 64 nm, its track 10 min old: fires at its datum ({Said(datum)})");
        Assert.True(GeoPoint.DistanceNm(fire.Aim, kirov) > 3 && fire.Aim.Lon > kirov.Lon, $"its datum led east along the track ({GeoPoint.DistanceNm(fire.Aim, kirov):0.0} nm)");
        Assert.True(!AirCommander.Plan(Up(60, 11, true, true), memory, Doctrine.UsNavy).OfType<StrikeDatumOrder>().Any(), "once");
        IReadOnlyList<CommandOrder> old = AirCommander.Plan(Up(64, 40, true, true), Memory(), Doctrine.UsNavy);
        Assert.True(old.OfType<StrikeAbortOrder>().SingleOrDefault()?.Reason.Contains("40 min old") == true && !old.OfType<StrikeDatumOrder>().Any(),
                    $"its track 40 min old (beyond 30): called back ({Said(old)})");
        Assert.True(!AirCommander.Plan(Up(45, 0, false, false), Memory(), Doctrine.UsNavy).OfType<StrikeAbortOrder>().Any(), "on its transit, the ring closing over it: left");
        IReadOnlyList<CommandOrder> last = AirCommander.Plan(Up(45, 40, true, false), Memory(), Doctrine.UsNavy);
        Assert.True(last.OfType<StrikeAbortOrder>().SingleOrDefault()?.Reason.Contains("inside the kirov's air defence (50 nm)") == true,
                    $"in its attack inside the ring, its track too old: called back ({Said(last)})");
        Assert.True(Doctrine.Soviet.DatumStrikeMinutes == 20 && Doctrine.Generic.DatumStrikeMinutes == 15 && Doctrine.Nato.DatumStrikeMinutes == 30, "the doctrines' datum limits");

        var report = new AiTestLog();
        report.Add(AiLogLevel.Info, "Battle AI: 46 min: salvo 1 on the Kirov-class: strike 1 fires 24 usn_agm-84c, its run begun 64 nm from its aim (the game's MissileAttack).");
        report.Add(AiLogLevel.Info, "Battle AI: 47 min: air: strike 2 fires 8 usn_agm-84c at its datum (track 10 min old), 2 aircraft, 64 nm from it (US Navy: ...).");
        Assert.True(report.MissilesFired == 32, $"an air strike's missiles counted, at its run and at its datum ({report.MissilesFired})");
    }

    // ((1.0.1 intentions) A strike's attack made is noted once, as it is made ("makes its run"), so the battle's Enemy
    // movements tell it even if the battle ends before it is over: in its run, or retreating after its attack state was seen; the game's own
    // Retreat before its attack state is none (its settle note "over, no attack made").)
    public static void AStrikesRunIsNotedOnceAsItIsMade()
    {
        GeoPoint kirov = GeoPoint.Offset(Here, 0, 120);
        CommanderMemory Memory() =>
            new CommanderMemory { Air = { Strikes = { [1] = new StrikeMemory { Number = 1, TargetKey = "kirov", TargetName = "the Kirov", Missile = true, Since = 1, ReadyUpMinutes = 30, Seen = true } } } };
        BattlePicture Up(double minutes, StrikePhase phase, bool inAttack = false)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Contacts.Add(Ship("kirov", kirov, 50));
            StrikePicture strike = OnItsWay("kirov", GeoPoint.Offset(kirov, 180, 40), phase);
            strike.InAttack = inAttack;
            picture.Strikes.Add(strike);
            return picture;
        }
        int Runs(IReadOnlyList<CommandOrder> orders) => orders.OfType<AirNote>().Count(n => n.Text == "strike 1 on the Kirov makes its run");
        CommanderMemory run = Memory();
        Assert.True(Runs(AirCommander.Plan(Up(40, StrikePhase.Transit), run, Doctrine.UsNavy)) == 0 && !run.Air.Strikes[1].Attacked, "on its way: not yet");
        IReadOnlyList<CommandOrder> making = AirCommander.Plan(Up(41, StrikePhase.Attacking), run, Doctrine.UsNavy);
        Assert.True(Runs(making) == 1 && run.Air.Strikes[1].Attacked, $"in its run: noted ({Said(making)})");
        Assert.True(Runs(AirCommander.Plan(Up(42, StrikePhase.Retreating), run, Doctrine.UsNavy)) == 0, "once");
        IReadOnlyList<CommandOrder> over = AirCommander.Plan(Up(50, StrikePhase.Finished), run, Doctrine.UsNavy);
        Assert.True(over.OfType<AirNote>().Any(n => n.Text.StartsWith("strike 1 on the Kirov over; ")), $"over, its attack made ({Said(over)})");

        CommanderMemory after = Memory();
        AirCommander.Plan(Up(40, StrikePhase.Transit, inAttack: true), after, Doctrine.UsNavy);
        Assert.True(Runs(AirCommander.Plan(Up(41, StrikePhase.Retreating), after, Doctrine.UsNavy)) == 1, "its run missed between looks, retreating after its attack state: noted");

        CommanderMemory home = Memory();
        AirCommander.Plan(Up(40, StrikePhase.Transit), home, Doctrine.UsNavy);
        Assert.True(Runs(AirCommander.Plan(Up(41, StrikePhase.Retreating), home, Doctrine.UsNavy)) == 0 && !home.Air.Strikes[1].Attacked, "the game's own Retreat before its attack state: none");
        IReadOnlyList<CommandOrder> none = AirCommander.Plan(Up(50, StrikePhase.Finished), home, Doctrine.UsNavy);
        Assert.True(none.OfType<AirNote>().Any(n => n.Text.StartsWith("strike 1 on the Kirov over, no attack made; ")), $"its settle note says so ({Said(none)})");
    }

    // 4. (Strike 3: "21 usn_fa-18a/usn_s-3a (CAS, bombs) on the Udaloy-class") Never an S-3 (patrol, ASW) as a striker; no bombs at a ship
    // whose known SAMs aren't suppressed (no SEAD aboard): it waits for its missile strikers to ready instead; bombs at a ship with no
    // SAMs; and no missile striker whose missiles fall short of the force's known SAM cover.
    public static void BombsAndPatrolAircraftStayOutOfStrikesIntoSams()
    {
        LoadoutPicture Lo(string name, AirRole role, int ready, int bombs = 0, WeaponPicture missile = null) =>
            new LoadoutPicture { Name = name, Role = role, Ready = ready, StrikeReady = ready, CapReady = ready, Bombs = bombs, AntiShip = missile, RadiusNm = 500, ReadyUpMinutes = 30 };
        AboardPicture Type(string type, int count, bool fighter, string role, params LoadoutPicture[] loadouts)
        {
            var a = new AboardPicture { Type = type, Count = count, Fighter = fighter, Large = !fighter };
            if (role != null)
                a.Roles.Add(role);
            a.Loadouts.AddRange(loadouts);
            return a;
        }
        WeaponPicture Harpoon(double nm) => new WeaponPicture { Ammo = "agm-84c", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = nm, Rounds = 2, SpeedKn = 500 };
        DeckPicture Deck(int harpoonsReady, double harpoonNm = 65)
        {
            var deck = new DeckPicture { Tag = "cv", Name = "cv", Nation = "US", Kind = DeckKind.Carrier, Position = Here, Planned = true };
            deck.Aboard.Add(Type("usn_s-3a", 4, false, "MPA", Lo("ASW", AirRole.Asw, 4), Lo("CAS", AirRole.Strike, 4, bombs: 4)));
            deck.Aboard.Add(Type("usn_fa-18a", 12, true, null, Lo("CAS", AirRole.Strike, 12, bombs: 4)));
            deck.Aboard.Add(Type("usn_a-6e", 10, false, null, Lo("AntiShipHeavy", AirRole.AntiShip, harpoonsReady, missile: Harpoon(harpoonNm))));
            return deck;
        }
        GeoPoint at = GeoPoint.Offset(Here, 0, 150);
        BattlePicture Up(ContactPicture target)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = 51 };
            picture.Contacts.Add(target);
            return picture;
        }
        ContactPicture udaloy = Ship("udaloy", at, 8);
        AirCommander.Package waits = AirCommander.PackageFor(Up(udaloy), Doctrine.UsNavy, new[] { Deck(0) }, udaloy);
        Assert.True(waits != null && waits.Wait != null && waits.Wait.Contains("no bombers into the udaloy's SAMs (8 nm)") && waits.Wait.Contains("AntiShipHeavy"),
                    $"no bombs at a SAM ship: it waits for its Harpoon A-6s ({waits?.Wait})");
        AirCommander.Package missiles = AirCommander.PackageFor(Up(udaloy), Doctrine.UsNavy, new[] { Deck(6) }, udaloy);
        Assert.True(missiles != null && missiles.Wait == null && missiles.Missile && missiles.Types.Single() == "usn_a-6e", $"its Harpoon A-6s ({missiles?.Why})");

        ContactPicture trawler = Ship("trawler", at, 0);
        AirCommander.Package bombs = AirCommander.PackageFor(Up(trawler), Doctrine.UsNavy, new[] { Deck(0) }, trawler);
        Assert.True(bombs != null && bombs.Wait == null && !bombs.Missile && !bombs.Types.Contains("usn_s-3a"), $"bombs at a ship with no SAMs, never the S-3s ({string.Join(",", bombs?.Types ?? new List<string>())})");
        // ((1.0.1 d2-loadouts; stug41: "A-7s with bombs at Udaloys") A ship not yet identified counts its stand-in's SAMs (the median
        // warship's, 25 nm unread): no bombers at it either.)
        ContactPicture unknown = Ship("contact", at, identified: false);
        AirCommander.Package notYet = AirCommander.PackageFor(Up(unknown), Doctrine.UsNavy, new[] { Deck(0) }, unknown);
        Assert.True(notYet == null || notYet.Wait != null && notYet.Wait.Contains("no bombers into"), $"no bombs at an unidentified ship ({notYet?.Wait ?? notYet?.Why})");

        ContactPicture kirov = Ship("kirov", at, 50);
        BattlePicture group = Up(kirov);
        AirCommander.Package shortOf = AirCommander.PackageFor(group, Doctrine.UsNavy, new[] { Deck(6, harpoonNm: 40) }, kirov);
        Assert.True(shortOf == null, "missiles reaching 40 nm against a 50 nm SAM ring: no strike (and no bombs either)");
        Assert.True(!AirCommander.Striker(Type("usn_e-2c", 4, false, "AEW")) && !AirCommander.Striker(Type("usn_s-3a", 4, false, "ASW"))
                    && AirCommander.Striker(Type("usn_fa-18a", 4, true, null)), "AEW, ASW and patrol types never strike");
    }

    // 5. (The SSN re-aimed every minute at telegraph 4) Its approach is re-aimed no oftener than ReaimMinutes while its target's track
    // jumps about.
    public static void AnApproachIsReAimedNoOftenerThanItsMinutes()
    {
        UnitPicture la = Ssn("la", Here);
        la.Weapons.RemoveAll(w => w.Kind == WeaponKind.AntiShip);
        la.HasWay = true;
        var memory = new CommanderMemory();
        var moves = new List<double>();
        for (int minute = 10; minute <= 22; minute++)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minute };
            picture.Submarines.Add(la);
            // (Its side's track on it 8 nm one way, then the other, each look.)
            picture.Contacts.Add(Ship("kirov", GeoPoint.Offset(GeoPoint.Offset(Here, 90, 80), minute % 2 == 0 ? 0 : 180, 8), 50));
            if (SubCommander.Plan(picture, memory).OfType<SubOrder>().Any(o => o.Moves && o.Tag == "la"))
                moves.Add(minute);
        }
        Console.WriteLine($"    [re-aims] {string.Join(", ", moves)}");
        // (Its first way, then every ReaimMinutes at most, and once when its cadence turns from sprint to drift.)
        Assert.True(moves.Count >= 2 && moves.Count <= 1 + (int)((22 - 10) / SubCommander.ReaimMinutes) + 1, $"re-aimed {moves.Count} times in 13 looks ({string.Join(", ", moves)})");
    }

    // 6. (The CAP order 358 -> 357: "air stations: 11 placed", 96-290 ms in one frame) A station within StationTurnDeg and StationStepNm
    // of where it should be is left; the placings due are given PerFrame a frame, one per station (the newest), in order.
    public static void StationsHaveHysteresisAndAFrameBudget()
    {
        (double X, double Z, bool Rotates) At(double bearing, double nm) => StationPlacing.Vector(bearing, nm * UnitPerNm, airfield: false);
        bool Needs((double X, double Z, bool Rotates) now, (double X, double Z, bool Rotates) want) => StationPlacing.Needs(now.X, now.Z, true, now.Rotates, want);
        Assert.True(!Needs(At(358, 48), At(357, 48)), "1 deg: left");
        Assert.True(!Needs(At(358, 48), At(352, 46)), "6 deg and 2 nm: left");
        Assert.True(Needs(At(358, 48), At(348, 48)), "10 deg: placed");
        Assert.True(Needs(At(358, 48), At(358, 54)) && Needs(At(358, 54), At(358, 49)), "5 nm out or in: placed");
        Assert.True(Needs(At(358, 48 * 0.6), At(358, 48)), "the game's launch placing at a fraction of the radius: placed");

        var queue = new PlacementQueue<string, string>();
        for (int i = 0; i < 11; i++)
            queue.Put($"s{i}", $"s{i}@1");
        queue.Put("s0", "s0@2");
        var frames = new List<List<string>>();
        while (queue.Count > 0)
            frames.Add(queue.Take());
        Assert.True(frames.Count == 4 && frames.All(f => f.Count <= PlacementQueue<string, string>.PerFrame) && frames[0][0] == "s0@2" && frames.SelectMany(f => f).Count() == 11,
                    $"11 placings over 4 frames, 3 at most a frame, the newest of a station kept in its place ({string.Join(" / ", frames.Select(f => string.Join(",", f)))})");
    }

    // 7. (The patrol stations "ahead along its course" on 073, 153, 178 as the carrier turned) Its patrol axis follows the carrier's course
    // only once it is AheadTurnDeg off: no CAP order for a turn of 30 deg, one for 60.
    public static void ThePatrolAxisAheadHasHysteresis()
    {
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> Look(double minutes, double course)
        {
            var deck = new DeckPicture { Tag = "cv", Name = "cv", Nation = "US", Kind = DeckKind.Carrier, Position = Here };
            var group = new GroupPicture { Id = 1, Name = "CVBG", Nation = "US", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
            group.Units.Add(new UnitPicture { Tag = "cv", Name = "cv", UnitIni = "cv", Nation = "US", Position = Here, CourseDeg = course, SpeedKn = 20, MaxSpeedKn = 30,
                                              Rating = new AutoResolve.Rating(4, 4, 4, 0), Role = ContactRole.Carrier });
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Decks.Add(deck);
            picture.Groups.Add(group);
            return AirCommander.Plan(picture, memory, Doctrine.UsNavy);
        }
        CapOrder first = Look(1, 0).OfType<CapOrder>().SingleOrDefault();
        Assert.True(first != null && first.MpaBearingDeg is double ahead && Math.Abs(ahead) < 1e-6, $"its first CAP order: patrol stations ahead ({first?.Describe()})");
        Assert.True(!Look(2, 30).OfType<CapOrder>().Any(), "turned 30 deg: no new order");
        CapOrder turned = Look(3, 60).OfType<CapOrder>().SingleOrDefault();
        Assert.True(turned != null && Math.Abs(turned.MpaBearingDeg.Value - 60) < 1e-6, $"turned 60 deg: its patrol stations ahead again ({turned?.Describe()})");
    }

    // 8. (The SEAD A-6s held 18 nm off the Udaloy, "outside its SAMs (8 nm)", inside the Kirov's 50 nm a few miles off) A hold outside
    // every SAM ring its side knows: Shrikes (22 nm) at the Udaloy beside a Kirov get no SEAD at all; HARMs (80 nm) hold outside the
    // Kirov's ring and its margin, within their reach of the Udaloy; alone, the Udaloy's Shrikes hold as before.
    public static void SeadHoldsOutsideEveryKnownSamRing()
    {
        GeoPoint udaloy = GeoPoint.Offset(Here, 0, 150), kirov = GeoPoint.Offset(udaloy, 90, 5);
        DeckPicture Deck(double armNm)
        {
            var deck = new DeckPicture { Tag = "cv", Name = "cv", Nation = "US", Kind = DeckKind.Carrier, Position = Here, Planned = true };
            var a6 = new AboardPicture { Type = "usn_a-6e", Count = 6, Large = true };
            a6.Loadouts.Add(new LoadoutPicture
            {
                Name = "SEAD", Role = AirRole.Sead, Ready = 6, StrikeReady = 6, RadiusNm = 500, ReadyUpMinutes = 30,
                Arm = new WeaponPicture { Ammo = "arm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = armNm, Rounds = 2, SpeedKn = 1200 },
            });
            deck.Aboard.Add(a6);
            return deck;
        }
        BattlePicture Up(bool withKirov)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = 30 };
            picture.Contacts.Add(Ship("udaloy", udaloy, 8, emitting: true));
            if (withKirov)
                picture.Contacts.Add(Ship("kirov", kirov, 50, emitting: false));
            return picture;
        }
        ContactPicture target = Up(true).Contacts[0];
        var (shrikes, why) = SeadPlanner.PackageFor(Up(true), Doctrine.UsNavy, new[] { Deck(21.5) }, Array.Empty<string>(), target);
        Assert.True(shrikes.Count == 0 && why != null && why.Contains("outside every SAM ring"), $"Shrikes beside a Kirov: no SEAD ({why})");
        BattlePicture both = Up(true);
        var (harms, _) = SeadPlanner.PackageFor(both, Doctrine.UsNavy, new[] { Deck(80) }, Array.Empty<string>(), both.Contacts[0]);
        Assert.True(harms.Count > 0 && harms.All(l => GeoPoint.DistanceNm(l.HoldAt, kirov) >= 50 + SeadPlanner.HoldMarginNm - 1e-6
                                                       && GeoPoint.DistanceNm(l.HoldAt, udaloy) <= 80 * SeadPlanner.InRangeShare + 1e-6),
                    $"HARMs hold outside the Kirov's ring ({string.Join(", ", harms.Select(l => $"{GeoPoint.DistanceNm(l.HoldAt, kirov):0} nm off the Kirov"))})");
        BattlePicture alone = Up(false);
        var (lone, _) = SeadPlanner.PackageFor(alone, Doctrine.UsNavy, new[] { Deck(21.5) }, Array.Empty<string>(), alone.Contacts[0]);
        Assert.True(lone.Count > 0 && Math.Abs(GeoPoint.DistanceNm(lone[0].HoldAt, udaloy) - 18) < 0.5, $"the Udaloy alone: its Shrikes 18 nm off it ({lone.Count})");

        // A shooter given its shot is called off within GuardMarginNm of a known ring, not before.
        var rings = SeadPlanner.Rings(both, Doctrine.UsNavy);
        Assert.True(SeadPlanner.GuardCallsOff(rings, GeoPoint.Offset(kirov, 180, 55)) == null && SeadPlanner.GuardCallsOff(rings, GeoPoint.Offset(kirov, 180, 52)) == 50,
                    "55 nm off the Kirov: on; 52 nm: called off (its 50 nm ring and 3 nm)");
    }

    // 9. (The A-6s may have been lost for flying too low) The SEAD hold at its doctrine's height, and
    // nearer when the game's kinematics give its ARMs less reach from there than the book: told once.
    public static void SeadHoldsHighAndWithinTheGamesKinematicReach()
    {
        GeoPoint udaloy = GeoPoint.Offset(Here, 0, 150);
        GeoPoint held = GeoPoint.Offset(udaloy, 180, 21.5 * SeadPlanner.InRangeShare);
        var air = new AirMemory();
        var strike = new StrikeMemory { Number = 1, TargetKey = "udaloy", TargetName = "udaloy", Missile = true, Since = 1, Seen = true };
        var group = new SeadMemory { EmitterKey = "udaloy", EmitterName = "the udaloy", Ammo = "agm-45", Type = "usn_a-6e", Count = 1, Rounds = 2, RangeNm = 21.5, SpeedKn = 1200,
                                     SamReachNm = 5, HoldAt = held };
        group.Keys.Add("a1");
        strike.Sead.Add(group);
        air.Strikes[1] = strike;
        BattlePicture Up(double kinematic)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = 30 };
            picture.Contacts.Add(Ship("udaloy", udaloy, 5, emitting: true));
            picture.Strikes.Add(OnItsWay("udaloy", GeoPoint.Offset(udaloy, 180, 200), StrikePhase.Preparing));
            picture.Aircraft.Add(new AircraftPicture { Key = "a1", Type = "usn_a-6e", Mission = DynamicCampaignMod.Core.BattleAI.AirMission.Sead, Strike = 1, Position = held, ArmKinematicNm = kinematic });
            return picture;
        }
        var orders = new List<CommandOrder>();
        SeadPlanner.Plan(Up(30), Doctrine.UsNavy, air, orders);
        Assert.True(!orders.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Hold) && !orders.OfType<AirNote>().Any(), $"its kinematic reach beyond the book's: its hold kept ({Said(orders)})");
        orders.Clear();
        SeadPlanner.Plan(Up(18), Doctrine.UsNavy, air, orders);
        SeadOrder hold = orders.OfType<SeadOrder>().SingleOrDefault(o => o.Step == SeadStep.Hold);
        Assert.True(hold != null && GeoPoint.DistanceNm(hold.To, udaloy) <= 18 * SeadPlanner.InRangeShare + 1e-6 && hold.AltitudeFt == Doctrine.UsNavy.SeadAltitudeFt
                    && orders.OfType<AirNote>().Count(n => n.Text.Contains("reaches 18 nm")) == 1, $"18 nm by the game's kinematics: held nearer, at 25,000 ft, told ({Said(orders)})");
    }
}
