using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.25, Battle AI overhaul, package B: massed coordinated strikes) The salvo planner on built
// pictures (Core/BattleAI/SalvoPlanner): salvos sized to the target's air defence (identified or not), the doctrines' differences (the
// Soviet holds its fire to mass and goes all-in on a carrier; the US Navy fires when ready and keeps a reserve), time on target for
// shooters at different ranges with different missiles, under attack it fires what is ready now, a stale track gets no full salvo, a
// submarine joins, a re-strike waits for the result and a target sunk frees its shooters. (The classic mission: BattleAiTests.
// TheClassicMissionIsWrittenAsBefore, unchanged.)
internal static class BattleSalvoTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    // A shooter: `rounds` anti-ship missiles reaching `reach` nm at `speedKn`, from `launchers` launchers (a round each `cycle` s, the first
    // `delay` s after its task), and a SAM (never a salvo's).
    private static UnitPicture Shooter(string tag, int rounds, double reach, double speedKn, GeoPoint at, int launchers = 4, double cycle = 3, double delay = 10)
    {
        var unit = new UnitPicture
        {
            Tag = tag, UnitIni = "test", Name = tag, Position = at, CourseDeg = 90, SpeedKn = 15, MaxSpeedKn = 32,
            Rating = new AutoResolve.Rating(4, 6, 3, 0), Role = ContactRole.Combatant,
        };
        unit.Weapons.Add(new WeaponPicture
        {
            Ammo = $"{tag}-ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = reach, Rounds = rounds, Full = rounds, SpeedKn = speedKn,
            Launchers = launchers, CycleSeconds = cycle, DelaySeconds = delay,
        });
        unit.Weapons.Add(new WeaponPicture { Ammo = "sam", Kind = WeaponKind.AntiAir, AtShips = true, RangeNm = 25, Rounds = 40, Full = 40, SpeedKn = 1500 });
        return unit;
    }

    private static GroupPicture Group(int id, string nation, params UnitPicture[] ships)
    {
        var group = new GroupPicture { Id = id, Name = $"Group {id}", Nation = nation, Intent = BattleIntent.Attack, Commanded = true, HoldsAt = ships[0].Position };
        group.Units.AddRange(ships);
        return group;
    }

    // A contact `nm` off Here on `bearing`: identified when `rating` is given (as a `role`), else classified only; `age` minutes stale;
    // sailing `course` at `speed`.
    private static ContactPicture Contact(string key, double nm, AutoResolve.Rating? rating, ContactRole role = ContactRole.Combatant, double bearing = 90,
        double age = 0, double course = 270, double speed = 0) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = rating != null, Rating = rating,
            Role = rating != null ? role : ContactRole.Unknown, Name = key, ReachNm = 65, AgeMinutes = age, CourseDeg = course, SpeedKn = speed,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<GroupPicture> groups, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Groups.AddRange(groups);
        picture.Contacts.AddRange(contacts);
        return picture;
    }

    private static AutoResolve.Rating Aaw(int aaw) => new AutoResolve.Rating(aaw, 6, 3, 0);

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    // Two missiles a point of air defence (the generic doctrine): an identified cruiser rated AAW 5 alone gets 10; with a destroyer rated 4
    // 10 nm off it (its group-mate, at half: 7) 14; an unidentified contact is the median warship (AAW 3, the default stand-in) a quarter
    // stronger: 3.75, 8 missiles. Shared out between the two ships in reach (12 each with a quarter of their 16 kept back).
    public static void ASalvoIsSizedToTheTargetsAirDefence()
    {
        GroupPicture sag = Group(1, "Generic", Shooter("a", 16, 65, 540, Here), Shooter("b", 16, 65, 540, Here));
        SalvoOrder alone = SalvoPlanner.Plan(Picture(10, new[] { sag }, Contact("cg", 40, Aaw(5))), new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(alone.Needed == 10 && alone.Rounds == 10 && alone.Shots.Count == 2 && alone.Shots.All(s => s.Rounds == 5), $"AAW 5: 10 missiles, 5 a ship ({alone.Describe()})");
        Assert.True(alone.Shots.All(s => s.Ammo.EndsWith("-ssm")), "anti-ship missiles only, never the SAM's surface mode");

        IReadOnlyList<CommandOrder> grouped = SalvoPlanner.Plan(Picture(10, new[] { sag }, Contact("cg", 40, Aaw(5)), Contact("dd", 48, Aaw(4), bearing: 92)), new CommanderMemory());
        SalvoOrder withMate = grouped.OfType<SalvoOrder>().Single();
        Assert.True(withMate.TargetKey == "cg" && Math.Abs(withMate.Defence - 7) < 1e-9 && withMate.Rounds == 14, $"its group-mate's AAW at half: 7, 14 missiles ({Said(grouped)})");

        SalvoOrder unknown = SalvoPlanner.Plan(Picture(10, new[] { sag }, Contact("sc", 40, null)), new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(Math.Abs(unknown.Defence - 3.75) < 1e-9 && unknown.Needed == 8 && unknown.Rounds == 8 && unknown.Reason.Contains("unidentified"),
                    $"unidentified: the median warship x1.25, 8 missiles ({unknown.Describe()})");
    }

    // (The plan: "Soviet = hold fire to mass a full first salvo (wait for shooters still closing, up to a time cap) ... all-in on a carrier")
    // A Kirov (20 missiles) in reach of a carrier 200 nm off, a Slava (16) closing on it 8 min out of reach: the Soviet commander holds its
    // fire (the carrier and both ships held), then, the Slava in reach, fires everything, 36 missiles, nothing kept back. Its 20 min
    // waited out with the Slava still out of reach, the Kirov fires alone. Without the hold lever (the game's single shots can't be held)
    // it never waits.
    public static void TheSovietHoldsItsFireToMassAndGoesAllInOnACarrier()
    {
        ContactPicture cv = Contact("cv", 200, Aaw(5), ContactRole.Carrier);
        GroupPicture kirov = Group(1, "Soviet", Shooter("kirov", 20, 300, 1400, Here, launchers: 20));
        GroupPicture Slava(double westNm) => Group(2, "Soviet", Shooter("slava", 16, 270, 1200, GeoPoint.Offset(Here, 270, westNm), launchers: 8));
        CommanderMemory Closing()
        {
            var memory = new CommanderMemory();
            memory.Of(1).Posture = Posture.Close;
            memory.Of(1).TargetKey = "cv";
            memory.Of(2).Posture = Posture.Close;
            memory.Of(2).TargetKey = "cv";
            return memory;
        }
        CommanderMemory massing = Closing();
        IReadOnlyList<CommandOrder> first = SalvoPlanner.Plan(Picture(10, new[] { kirov, Slava(60) }, cv), massing);
        Assert.True(!first.OfType<SalvoOrder>().Any() && first.OfType<SalvoNote>().Single().Text.Contains("holds its fire on the cv to mass"), $"holds to mass ({Said(first)})");
        Assert.True(massing.Salvos["cv"].Phase == SalvoPhase.Massing && SalvoPlanner.HeldTargets(massing).Single() == "cv"
                    && SalvoPlanner.Holding(massing).OrderBy(t => t).SequenceEqual(new[] { "kirov", "slava" }), "the carrier held, both ships holding their fire");
        IReadOnlyList<CommandOrder> again = SalvoPlanner.Plan(Picture(11, new[] { kirov, Slava(58) }, cv), massing);
        Assert.True(again.Count == 0, $"still massing, nothing new to say ({Said(again)})");

        IReadOnlyList<CommandOrder> massed = SalvoPlanner.Plan(Picture(18, new[] { kirov, Slava(30) }, cv), massing);
        SalvoOrder salvo = massed.OfType<SalvoOrder>().Single();
        Assert.True(salvo.Rounds == 36 && salvo.Shots.Count == 2 && salvo.Reason.Contains("everything it has") && salvo.Reason.Contains("massed for 8 min"),
                    $"all-in: 36 missiles from both ({salvo.Describe()})");
        Assert.True(massing.Salvos["cv"].Phase == SalvoPhase.Committed, "committed");

        CommanderMemory capped = Closing();
        SalvoPlanner.Plan(Picture(10, new[] { kirov, Slava(64) }, cv), capped);
        Assert.True(capped.Salvos["cv"].Phase == SalvoPhase.Massing, "(massing, the Slava 15 min out)");
        SalvoOrder alone = SalvoPlanner.Plan(Picture(31, new[] { kirov, Slava(64) }, cv), capped).OfType<SalvoOrder>().Single();
        Assert.True(alone.Shots.Single().ShooterTag == "kirov" && alone.Rounds == 20, $"20 min waited: the Kirov fires alone, everything ({alone.Describe()})");

        SalvoOrder unheld = SalvoPlanner.Plan(Picture(10, new[] { kirov, Slava(60) }, cv), Closing(), canHold: false).OfType<SalvoOrder>().Single();
        Assert.True(unheld.Rounds == 20, "no hold lever: it fires what is ready, never waiting while the game would dribble");
    }

    // (The plan: "USN/JMSDF/RAN = Harpoon salvos sized to the target, fire when ready"; "keep a doctrine fraction for a second salvo unless
    // the target is a carrier") The same picture under the US Navy: a Ticonderoga with 8 Harpoons fires at once at a cruiser 50 nm off
    // (rated AAW 5: 10 needed), 6 of them, a quarter kept back, though a second group closes; at a carrier it keeps nothing: 8.
    public static void TheUsNavyFiresWhenReadyAndKeepsAReserve()
    {
        var memory = new CommanderMemory();
        memory.Of(2).Posture = Posture.Close;
        memory.Of(2).TargetKey = "cg";
        GroupPicture tico = Group(1, "US", Shooter("tico", 8, 65, 470, Here));
        GroupPicture closing = Group(2, "US", Shooter("spru", 8, 65, 470, GeoPoint.Offset(Here, 270, 40)));
        IReadOnlyList<CommandOrder> orders = SalvoPlanner.Plan(Picture(10, new[] { tico, closing }, Contact("cg", 50, Aaw(5))), memory);
        SalvoOrder salvo = orders.OfType<SalvoOrder>().Single();
        Assert.True(salvo.Doctrine == "US Navy" && salvo.Needed == 10 && salvo.Rounds == 6 && salvo.Shots.Single().ShooterTag == "tico" && !orders.OfType<SalvoNote>().Any(),
                    $"fires when ready: 6, 2 kept back, no waiting for the second group ({Said(orders)})");
        Assert.True(salvo.Reason.Contains("kept back") && salvo.Reason.Contains("all it has in reach (6 of 10)"), salvo.Reason);

        SalvoOrder carrier = SalvoPlanner.Plan(Picture(10, new[] { tico }, Contact("cv", 50, Aaw(5), ContactRole.Carrier)), new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(carrier.Rounds == 8 && carrier.Reason.Contains("nothing kept back"), $"a carrier: nothing kept back ({carrier.Describe()})");
    }

    // ((1.0.1 package 7, a player on 1.0: "Soviet ships fire their anti-ship missiles one at a time ... I think that warrants a full salvo") A
    // Soviet ship with three missiles, short of its doctrine's salvo of four and nothing else closing: they go together as one salvo (before it
    // gave the target up, and the game's own AI fired them one by one).
    public static void AShortSalvoGoesTogether()
    {
        GroupPicture boat = Group(1, "Soviet", Shooter("osa", 3, 25, 600, Here));
        IReadOnlyList<CommandOrder> orders = SalvoPlanner.Plan(Picture(10, new[] { boat }, Contact("ff", 20, Aaw(2))), new CommanderMemory());
        SalvoOrder salvo = orders.OfType<SalvoOrder>().SingleOrDefault();
        Assert.True(salvo != null && salvo.Rounds >= 2 && salvo.Shots.Single().ShooterTag == "osa" && salvo.Reason.Contains("fired together"),
                    $"its missiles in one salvo ({Said(orders)})");
    }

    // Time on target: a subsonic missile 60 nm off, a supersonic one from 85 nm off at another bearing, and a submarine's (its delay two
    // and a half minutes longer: rising to launch depth), at a cruiser sailing west at 20 kn. Each shooter's task is timed so that the
    // middle of its rounds arrives at the salvo's arrival, the target where it will be then and in each one's reach; the one with the
    // longest lead (the subsonic) is told first, 5 s after the look, the supersonic last; all its missiles arrive within the doctrine's 90 s.
    public static void TimeOnTargetMakesTheMissilesArriveTogether()
    {
        ContactPicture cg = Contact("cg", 60, Aaw(9), speed: 20);
        GroupPicture sag = Group(1, "Generic", Shooter("slow", 4, 100, 540, Here, launchers: 2, cycle: 4, delay: 8));
        GroupPicture fast = Group(2, "Generic", Shooter("fast", 8, 150, 1400, GeoPoint.Offset(Here, 0, 60), launchers: 1, cycle: 5, delay: 12));
        BattlePicture picture = Picture(10, new[] { sag, fast }, cg);
        UnitPicture boat = Shooter("ssgn", 8, 60, 600, GeoPoint.Offset(cg.Position, 225, 30), launchers: 4, cycle: 3, delay: 162);
        picture.Submarines.Add(boat);
        // ((Package E) The plan itself: the generic doctrine without its launch error, ImperfectCoordinationJittersLaunchesByDoctrine's.)
        SalvoOrder salvo = SalvoPlanner.Plan(picture, new CommanderMemory(), Doctrine.Generic.Copy(d => d.TotJitterSeconds = 0)).OfType<SalvoOrder>().Single();
        // ((Package L3) The boat keeps nothing back: its whole load, 8, within the window.)
        Assert.True(salvo.Shots.Count == 3 && salvo.Shots.Any(s => s.Kind == ShooterKind.Submarine) && salvo.Rounds == 3 + 6 + 8, $"all three, all they can ({salvo.Describe()})");
        GeoPoint at = SalvoPlanner.Predict(cg, salvo.ArrivalMinutes - 10);
        foreach (SalvoShot shot in salvo.Shots)
        {
            UnitPicture from = shot.ShooterTag == "ssgn" ? boat : picture.Groups.SelectMany(g => g.Units).Single(u => u.Tag == shot.ShooterTag);
            WeaponPicture weapon = from.Weapons.First();
            Assert.True(Math.Abs(shot.MidArrivalMinutes - shot.JitterSeconds / 60 - salvo.ArrivalMinutes) < 1e-6, $"{shot.ShooterTag}: its rounds' middle on the arrival, its launch error aside ({shot.MidArrivalMinutes:0.000} / {salvo.ArrivalMinutes:0.000})");
            Assert.True(Math.Abs(shot.RangeNm - GeoPoint.DistanceNm(from.Position, at)) < 1e-6 && shot.RangeNm <= weapon.RangeNm * SalvoPlanner.InRangeShare,
                        $"{shot.ShooterTag}: to where the target will be, in its reach ({shot.RangeNm:0.0} nm)");
            Assert.True(Math.Abs(shot.FlightSeconds - (SalvoPlanner.BoostSeconds + shot.RangeNm / weapon.SpeedKn * 3600)) < 1e-6, $"{shot.ShooterTag}: its flight at its speed");
            Assert.True(shot.LaunchAtMinutes >= 10 && shot.RippleSeconds <= Doctrine.Generic.TotWindowSeconds, $"{shot.ShooterTag}: told after the look, its ripple within the window");
        }
        Assert.True(Math.Abs(salvo.Shots.Min(s => s.LaunchAtMinutes - s.JitterSeconds / 60) - (10 + SalvoPlanner.IssueLeadSeconds / 60)) < 0.5 / 60, "the longest lead told 5 s after the look");
        Assert.True(salvo.Shots.Max(s => s.LastArrivalMinutes - s.JitterSeconds / 60) - salvo.Shots.Min(s => s.FirstArrivalMinutes - s.JitterSeconds / 60) <= Doctrine.Generic.TotWindowSeconds / 60 + 1e-9,
                    "every missile within the window");
        // (Leads: the subsonic 60 nm at 540 kn, 7 min; the submarine's 2.7 min delay and 30 nm at 600 kn, 6 min; the supersonic 85 nm at
        // 1,400 kn, 4 min.)
        SalvoShot slow = salvo.Shots.Single(s => s.ShooterTag == "slow"), quick = salvo.Shots.Single(s => s.ShooterTag == "fast"), sub = salvo.Shots.Single(s => s.ShooterTag == "ssgn");
        Assert.True(slow.LaunchAtMinutes < sub.LaunchAtMinutes && sub.LaunchAtMinutes < quick.LaunchAtMinutes && quick.LaunchAtMinutes - slow.LaunchAtMinutes > 2,
                    $"the subsonic first, the submarine (rising) next, the supersonic last ({slow.LaunchAtMinutes:0.00}, {sub.LaunchAtMinutes:0.00}, {quick.LaunchAtMinutes:0.00})");
        // (Its launchers' cycle: the supersonic's 6 rounds from its one launcher, a round each 5 s, ripple over 25 s, and its task is given
        // half that earlier; the subsonic's 3 from two launchers, 4 s.)
        Assert.True(quick.RippleSeconds == 25 && slow.RippleSeconds == 4 && sub.RippleSeconds == 3, "the ripples by launchers and cycle");
        // (A single launcher, 40 rounds a round each 5 s: within the Soviet's 120 s window less its 60 s launch jitter ((package E):
        // SalvoPlanner.RippleWindow) 13 go, the rest stay for the next salvo; reloads count beyond what is loaded.)
        var single = new WeaponPicture { Kind = WeaponKind.AntiShip, Rounds = 40, Launchers = 1, CycleSeconds = 5 };
        var shooter = new SalvoShooter { Tag = "x" };
        Assert.True(SalvoPlanner.Usable(shooter, single, Doctrine.Soviet, carrier: true, fireNow: false) == 13
                    && SalvoPlanner.Usable(shooter, single, Doctrine.Soviet, carrier: true, fireNow: true) == 40, "the window cuts a long ripple, not a salvo fired now");
        Assert.True(SalvoPlanner.Ripple(new WeaponPicture { Launchers = 2, Loaded = 2, CycleSeconds = 3, ReloadSeconds = 30 }, 4) == 3 + 30, "a reload beyond the rounds loaded");
    }

    // (The plan: "Under attack (UnderAttack / inbound observed) => fire what is ready now (don't hold to mass)") The Soviet Kirov massing
    // on a cruiser rated AAW 12 (24 needed: (1.0.1 salvosize) at most 2 a point at an identified ship; AAW 9, 27 needed, before), a missile
    // seen coming at it: it fires everything it has now (20, nothing kept back), no time on target, no massing.
    public static void UnderAttackItFiresWhatIsReadyNow()
    {
        var memory = new CommanderMemory();
        memory.Of(2).Posture = Posture.Close;
        memory.Of(2).TargetKey = "cg";
        GroupPicture kirov = Group(1, "Soviet", Shooter("kirov", 20, 300, 1400, Here, launchers: 20));
        GroupPicture slava = Group(2, "Soviet", Shooter("slava", 16, 270, 1200, GeoPoint.Offset(Here, 270, 60), launchers: 8));
        ContactPicture cg = Contact("cg", 200, Aaw(12));
        Assert.True(SalvoPlanner.Plan(Picture(10, new[] { kirov, slava }, cg), new CommanderMemory().Also(m => { m.Of(2).Posture = Posture.Close; m.Of(2).TargetKey = "cg"; }))
                        .OfType<SalvoOrder>().Count() == 0, "(not under attack: it masses)");
        kirov.Units[0].Inbound = 1;
        IReadOnlyList<CommandOrder> orders = SalvoPlanner.Plan(Picture(10, new[] { kirov, slava }, cg), memory);
        SalvoOrder salvo = orders.OfType<SalvoOrder>().Single();
        Assert.True(salvo.Now && salvo.Rounds == 20 && salvo.Shots.All(s => s.LaunchAtMinutes == 10) && salvo.Reason.Contains("fired now"),
                    $"under attack: everything ready, at once ({salvo.Describe()})");
        Assert.True(memory.Salvos["cg"].Phase == SalvoPhase.Committed, "no massing");
    }

    // (The plan: "a stale track should not get a full salvo") A US ship with 8 Harpoons at a frigate rated AAW 2 (4 needed): live, 4; its
    // track 2 min stale, half of that (Harpoon at a datum); 8 min stale, nothing. The Soviet, whose missiles need live targeting, fires
    // nothing at a track 2 min stale.
    public static void AStaleTrackGetsNoFullSalvo()
    {
        GroupPicture ship = Group(1, "US", Shooter("ffg", 8, 65, 470, Here));
        int Rounds(double age, GroupPicture g) =>
            SalvoPlanner.Plan(Picture(10, new[] { g }, Contact("ff", 40, Aaw(2), age: age)), new CommanderMemory()).OfType<SalvoOrder>().SingleOrDefault()?.Rounds ?? 0;
        Assert.True(Rounds(0, ship) == 4, "live: 4");
        SalvoOrder half = SalvoPlanner.Plan(Picture(10, new[] { ship }, Contact("ff", 40, Aaw(2), age: 2)), new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(half.Rounds == 2 && half.Reason.Contains("2 min stale"), $"2 min stale: half ({half.Describe()})");
        Assert.True(Rounds(8, ship) == 0, "8 min stale: nothing");
        // ((1.0.1 salvosize) At an identified ship at most 2 a point: 4 (its MinSalvo), 6 before.)
        Assert.True(Rounds(0, Group(2, "Soviet", Shooter("kr", 8, 65, 540, Here))) == 4 && Rounds(2, Group(2, "Soviet", Shooter("kr", 8, 65, 540, Here))) == 0,
                    "the Soviet: 4 on a live track, none on a stale one");
    }

    // (Missiles fly the game's two-speed profile) An SS-N-19 lofts at 1,525 kn out beyond 100 nm and skims at 1,100 kn
    // inside it (its terminal 30 nm at 1,100 too): from 200 nm, 9.4 min, not the 11.1 its skimming speed alone would give. Fired 200 nm off
    // with a subsonic Harpoon-like missile 60 nm off, the two salvos' middles still arrive together, the Kirov's task timed by its profile.
    public static void TheFlightFollowsTheMissilesProfile()
    {
        var granit = new WeaponPicture
        {
            Ammo = "wp_ss-n-19", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 270, Rounds = 20, Full = 20, SpeedKn = 1100, TerminalSpeedKn = 1100, TerminalNm = 30,
            LoftSpeedKn = 1525, LoftBeyondNm = 100, Launchers = 20,
        };
        Assert.True(Math.Abs(SalvoPlanner.Flight(granit, 200) - (SalvoPlanner.BoostSeconds + 3600 * (100 / 1100.0 + 100 / 1525.0))) < 1e-6
                    && Math.Abs(SalvoPlanner.Flight(granit, 80) - (SalvoPlanner.BoostSeconds + 3600 * 80 / 1100.0)) < 1e-6, "lofted beyond 100 nm, skimming inside");
        var sunburn = new WeaponPicture { Kind = WeaponKind.AntiShip, SpeedKn = 1555, TerminalSpeedKn = 1555, TerminalNm = 8, LoftSpeedKn = 2070, LoftBeyondNm = 50 };
        var slowTerminal = new WeaponPicture { Kind = WeaponKind.AntiShip, SpeedKn = 600, TerminalSpeedKn = 300, TerminalNm = 10 };
        Assert.True(Math.Abs(SalvoPlanner.Flight(sunburn, 40) - (SalvoPlanner.BoostSeconds + 3600 * 40 / 1555.0)) < 1e-6
                    && Math.Abs(SalvoPlanner.Flight(slowTerminal, 30) - (SalvoPlanner.BoostSeconds + 3600 * (10 / 300.0 + 20 / 600.0))) < 1e-6,
                    "inside its loft distance it never lofts; its terminal leg at its terminal speed");

        UnitPicture kirov = Shooter("kirov", 20, 270, 1100, Here, launchers: 20);
        kirov.Weapons[0] = granit;
        ContactPicture cg = Contact("cg", 200, Aaw(9));
        UnitPicture harpoon = Shooter("ddg", 8, 65, 470, GeoPoint.Offset(cg.Position, 270, 60));
        SalvoOrder salvo = SalvoPlanner.Plan(Picture(10, new[] { Group(1, "Generic", kirov), Group(2, "Generic", harpoon) }, cg), new CommanderMemory()).OfType<SalvoOrder>().Single();
        SalvoShot big = salvo.Shots.Single(s => s.ShooterTag == "kirov"), small = salvo.Shots.Single(s => s.ShooterTag == "ddg");
        Assert.True(Math.Abs(big.FlightSeconds - SalvoPlanner.Flight(granit, big.RangeNm)) < 1e-6 && big.FlightSeconds < big.RangeNm / 1100 * 3600 - 60,
                    $"the Kirov's flight by its profile ({big.FlightSeconds:0} s over {big.RangeNm:0} nm)");
        Assert.True(Math.Abs(big.MidArrivalMinutes - big.JitterSeconds / 60 - (small.MidArrivalMinutes - small.JitterSeconds / 60)) < 1e-6 && Math.Abs(big.MidArrivalMinutes - big.JitterSeconds / 60 - salvo.ArrivalMinutes) < 1e-6,
                    $"both arrive together ({big.MidArrivalMinutes:0.000}, {small.MidArrivalMinutes:0.000})");
        Assert.True(Math.Abs(SalvoPlanner.LaunchAt(big, salvo.ArrivalMinutes, big.RangeNm) - big.LaunchAtMinutes) < 1e-6
                    && SalvoPlanner.LaunchAt(big, salvo.ArrivalMinutes, big.RangeNm - 10) > big.LaunchAtMinutes, "re-timed from where its shooter is: nearer, later");
    }

    // (Fire control) A salvo planned on a stale track goes at its datum (the target's predicted position at the
    // arrival), the doctrine's share and stale window carried for the Game layer to fire it there (a position task, not one on the target);
    // one planned live carries them too, should its track go stale before it fires. A salvo none of whose shooters could fire is given up
    // at once, its target no longer held; one that fired is held until its result.
    public static void AStaleSalvoGoesAtTheDatumAndAnUnfiredOneHoldsNothing()
    {
        GroupPicture ship = Group(1, "US", Shooter("ffg", 8, 65, 470, Here));
        ContactPicture moving = Contact("ff", 40, Aaw(2), age: 2, speed: 18);
        var memory = new CommanderMemory();
        SalvoOrder stale = SalvoPlanner.Plan(Picture(10, new[] { ship }, moving), memory).OfType<SalvoOrder>().Single();
        Assert.True(stale.Datum && stale.StaleShare == 0.5 && stale.StaleMinutes == 5 && stale.Reason.Contains("datum"), $"at its datum ({stale.Describe()})");
        Assert.True(GeoPoint.DistanceNm(stale.Aim, SalvoPlanner.Predict(moving, stale.ArrivalMinutes - 10)) < 1e-6
                    && GeoPoint.DistanceNm(stale.Aim, moving.Position) > 1, "the datum: where its track puts the target at the arrival, not where it was");
        bool released = memory.Launched("ff", "ffg", fired: false);
        Assert.True(released && !memory.Salvos.ContainsKey("ff") && !SalvoPlanner.HeldTargets(memory).Any(), "no part fired: the salvo given up, its target not held");

        SalvoOrder live = SalvoPlanner.Plan(Picture(10, new[] { ship }, Contact("ff", 40, Aaw(2))), new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(!live.Datum && live.StaleShare == 0.5, "planned live: at the target, its stale share carried");
        var fired = new CommanderMemory();
        SalvoPlanner.Plan(Picture(10, new[] { ship }, Contact("ff", 40, Aaw(2))), fired);
        Assert.True(!fired.Launched("ff", "ffg") && fired.Salvos["ff"].Fired.Contains("ffg") && SalvoPlanner.HeldTargets(fired).Single() == "ff", "fired: held until its result");
    }

    // (Never hold against targets that threaten the shooter) The Soviet Kirov massing on a carrier with the Slava
    // closing; a frigate turns up 15 nm off it: the Kirov turns on the frigate first (logged once), out of the massing, which goes on for
    // the Slava; what threatens it (within 20 nm, or able to reach it) is never held.
    public static void AShooterTurnsOnWhatThreatensItBeforeMassing()
    {
        ContactPicture cv = Contact("cv", 200, Aaw(5), ContactRole.Carrier);
        ContactPicture ff = Contact("ff", 15, Aaw(2), bearing: 0).Also(c => c.ReachNm = 12);
        GroupPicture kirov = Group(1, "Soviet", Shooter("kirov", 20, 300, 1400, Here, launchers: 20));
        GroupPicture slava = Group(2, "Soviet", Shooter("slava", 16, 270, 1200, GeoPoint.Offset(Here, 270, 60), launchers: 8));
        var memory = new CommanderMemory();
        foreach (int g in new[] { 1, 2 })
        {
            memory.Of(g).Posture = Posture.Close;
            memory.Of(g).TargetKey = "cv";
        }
        SalvoPlanner.Plan(Picture(9, new[] { kirov, slava }, cv), memory);
        Assert.True(memory.Salvos["cv"].Shooters.Contains("kirov"), "(massing on the carrier, the Kirov holding)");
        IReadOnlyList<CommandOrder> orders = SalvoPlanner.Plan(Picture(10, new[] { kirov, slava }, cv, ff), memory);
        Assert.True(orders.OfType<SalvoNote>().Any(n => n.Text.Contains("kirov turns on the ff first") && n.Text.Contains("out of the massing on the cv")),
                    $"turned on the frigate, logged ({Said(orders)})");
        Assert.True(orders.OfType<SalvoOrder>().Single().TargetKey == "ff" && memory.Salvos["cv"].Phase == SalvoPhase.Massing && !memory.Salvos["cv"].Shooters.Contains("kirov"),
                    $"its salvo at the frigate; the massing on the carrier goes on without it ({Said(orders)})");
        BattlePicture alone = Picture(10, new[] { kirov }, cv, ff);
        Assert.True(SalvoPlanner.Threatening(alone, Doctrine.Soviet, SalvoPlanner.Shooters(alone, memory).Single()).Select(c => c.Key).SequenceEqual(new[] { "ff" }),
                    "the frigate threatens it (within 20 nm), the carrier 200 nm off doesn't");
        Assert.True(!SalvoPlanner.Plan(Picture(11, new[] { kirov, slava }, cv, ff), memory).OfType<SalvoNote>().Any(n => n.Text.Contains("turns on")), "logged once");
    }

    // A shooter that fired into the salvo on its group's own target, still under way, keeps its reserve at another
    // target, even a carrier (for the re-strike); one that didn't puts in everything at a carrier.
    public static void AShooterKeepsItsReserveForItsOwnTargetsReStrike()
    {
        var memory = new CommanderMemory();
        memory.Of(1).TargetKey = "ff";
        GroupPicture ship = Group(1, "US", Shooter("ddg", 8, 65, 470, Here));
        SalvoPlanner.Plan(Picture(10, new[] { ship }, Contact("ff", 40, Aaw(2))), memory);
        memory.Launched("ff", "ddg");
        ship.Units[0].Weapons[0].Rounds = 4;
        SalvoOrder second = SalvoPlanner.Plan(Picture(11, new[] { ship }, Contact("ff", 40, Aaw(2)), Contact("cv", 50, Aaw(5), ContactRole.Carrier, bearing: 100)), memory)
            .OfType<SalvoOrder>().Single();
        Assert.True(second.TargetKey == "cv" && second.Rounds == 3, $"at the carrier, 3 of its 4: one kept for the frigate's re-strike ({second.Describe()})");
        SalvoOrder fresh = SalvoPlanner.Plan(Picture(11, new[] { ship }, Contact("cv", 50, Aaw(5), ContactRole.Carrier, bearing: 100)), new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(fresh.Rounds == 4, "without a salvo of its own under way: everything at the carrier");
    }

    // (The plan: "DO include submarines already in the battle that carry anti-ship missiles (SSGNs ...; Kilo/Foxtrot do not) as shooters
    // when within range") A Charlie 30 nm from a cruiser joins the ship's salvo; a Kilo (torpedoes only) doesn't, nor an Echo II that may
    // not fire (hunted: the game's own SafeToFireCruiseMissile), nor a Charlie out of reach.
    public static void ASubmarineWithAntiShipMissilesJoinsTheSalvo()
    {
        ContactPicture cg = Contact("cg", 40, Aaw(6));
        BattlePicture picture = Picture(10, new[] { Group(1, "Soviet", Shooter("udaloy", 8, 65, 540, Here)) }, cg);
        UnitPicture charlie = Shooter("charlie", 8, 60, 600, GeoPoint.Offset(cg.Position, 180, 30)).Also(u => u.Nation = "Soviet");
        UnitPicture kilo = Shooter("kilo", 0, 60, 600, GeoPoint.Offset(cg.Position, 0, 10)).Also(u =>
        {
            u.Weapons.Clear();
            u.Weapons.Add(new WeaponPicture { Ammo = "53-65", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 10, Rounds = 18, Full = 18 });
        });
        UnitPicture echo = Shooter("echo", 8, 300, 1400, GeoPoint.Offset(cg.Position, 90, 100)).Also(u => u.MayFire = false);
        UnitPicture far = Shooter("charlie2", 8, 60, 600, GeoPoint.Offset(cg.Position, 0, 90));
        picture.Submarines.AddRange(new[] { charlie, kilo, echo, far });
        SalvoOrder salvo = SalvoPlanner.Plan(picture, new CommanderMemory()).OfType<SalvoOrder>().Single();
        Assert.True(salvo.Shots.Select(s => s.ShooterTag).OrderBy(t => t).SequenceEqual(new[] { "charlie", "udaloy" })
                    && salvo.Shots.Single(s => s.ShooterTag == "charlie").Kind == ShooterKind.Submarine,
                    $"the Charlie in reach joins; not the Kilo, the hunted Echo, the Charlie out of reach ({salvo.Describe()})");
        Assert.True(!SalvoPlanner.Shooters(picture, new CommanderMemory()).Any(s => s.Tag == "kilo"), "a torpedo boat is no salvo shooter");
    }

    // (The plan: "Re-strike: after a salvo, wait for the result (missiles' flight time + margin) before the next, re-target if the target is
    // sunk") A salvo at a frigate: none again while it flies and until 2 min after it arrives (the target held throughout); then a second
    // (its result looked at). A target gone from the plot (sunk) frees its shooters for another target at once.
    public static void AReStrikeWaitsForTheResult()
    {
        GroupPicture ship = Group(1, "US", Shooter("ddg", 16, 65, 470, Here));
        ContactPicture ff = Contact("ff", 40, Aaw(2));
        var memory = new CommanderMemory();
        SalvoOrder first = SalvoPlanner.Plan(Picture(10, new[] { ship }, ff), memory).OfType<SalvoOrder>().Single();
        Assert.True(first.Number == 1 && first.ArrivalMinutes > 10 + 4, $"the first ({first.Describe()})");
        memory.Launched("ff", "ddg");
        ship.Units[0].Weapons[0].Rounds = 12;
        IReadOnlyList<CommandOrder> flying = SalvoPlanner.Plan(Picture(11, new[] { ship }, ff), memory);
        Assert.True(flying.Count == 0 && SalvoPlanner.HeldTargets(memory).Single() == "ff" && !SalvoPlanner.Holding(memory).Any(),
                    $"in flight: nothing new, the target held, the ship (its part fired) not holding ({Said(flying)})");
        Assert.True(SalvoPlanner.Plan(Picture(first.ArrivalMinutes + 1.9, new[] { ship }, ff), memory).Count == 0, "not before its result is looked at");
        IReadOnlyList<CommandOrder> after = SalvoPlanner.Plan(Picture(first.ArrivalMinutes + 2.1, new[] { ship }, ff), memory);
        Assert.True(after.OfType<SalvoNote>().Single().Text.Contains("may be struck again") && after.OfType<SalvoOrder>().Single().Number == 2,
                    $"the result looked at: a second salvo ({Said(after)})");

        var sinking = new CommanderMemory();
        SalvoPlanner.Plan(Picture(10, new[] { ship }, ff), sinking);
        IReadOnlyList<CommandOrder> retarget = SalvoPlanner.Plan(Picture(11, new[] { ship }, Contact("ff2", 45, Aaw(2), bearing: 100)), sinking);
        Assert.True(retarget.OfType<SalvoNote>().Single().Text.Contains("gone from its side's plot") && retarget.OfType<SalvoOrder>().Single().TargetKey == "ff2",
                    $"its target sunk: its shooter (its part not even fired) re-targets at once ({Said(retarget)})");
    }

    // Re-timing: a shot whose first launcher was reloading (60 s left at the plan) is given later the more of
    // that reload has run down (30 s on, 30 s later); a submarine read deeper again than planned (90 s to rise) earlier; a shot without
    // its weapon keeps its planned time.
    public static void ReTimingCountsTheReloadRunDownAndTheRiseReadAgain()
    {
        var weapon = new WeaponPicture { Kind = WeaponKind.AntiShip, SpeedKn = 600, DelaySeconds = 10 + 60, ReloadWaitSeconds = 60 };
        var shot = new SalvoShot { Weapon = weapon, PlannedMinutes = 10, LaunchAtMinutes = 12 };
        double planned = SalvoPlanner.LaunchAt(shot, 20, 50);
        Assert.True(Math.Abs(SalvoPlanner.LaunchAt(shot, 20, 50, 10.5) - planned - 0.5) < 1e-9, "30 s of the reload run down: given 30 s later");
        Assert.True(Math.Abs(SalvoPlanner.LaunchAt(shot, 20, 50, 13) - planned - 1) < 1e-9, "the reload done: its whole minute");
        Assert.True(Math.Abs(SalvoPlanner.LaunchAt(shot, 20, 50, 10, riseSeconds: 90) - planned + 0.5) < 1e-9, "a rise of 90 s read again: 30 s earlier");
        Assert.True(SalvoPlanner.LaunchAt(new SalvoShot { LaunchAtMinutes = 12 }, 20, 50, 11) == 12, "no weapon: its planned time");
    }

    // (Sinking hulks) A ship of ours destroyed while its side's track on it is live (it watched it go) is no
    // contact, no target for groups or salvos; one destroyed while its track is stale is still a contact, the side's own uncertainty.
    public static void AShipWatchedGoingDownIsNoContact()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        DynamicCampaignMod.Core.State.TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", AiInBattleTests.FarOut);
        DynamicCampaignMod.Core.State.TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 90, 60));
        DynamicCampaignMod.Core.State.BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze), AiInBattleTests.Deploy(desron));
        List<DynamicCampaignMod.Core.State.BattleUnit> ours = plan.Units.Where(u => u.TaskForce == desron).ToList();
        var units = plan.Units.Where(u => u.TaskForce == frunze).ToDictionary(u => u.Tag, u => new BattlePictures.UnitRead { Position = u.Position, Leads = u.ShipIndex == 0 });
        var tracks = new Dictionary<string, BattlePictures.TrackRead>
        {
            [ours[0].Tag] = new BattlePictures.TrackRead { Position = ours[0].Position, Live = true, Classified = true, Identified = true, Destroyed = true },
            [ours[1].Tag] = new BattlePictures.TrackRead { Position = ours[1].Position, Live = false, SeenMinutes = 5, Classified = true, Destroyed = true },
        };
        BattlePicture picture = BattlePictures.Of(plan, sim.State, sim.Catalog, "red", 10, units, tracks, BattlePictures.Commanded(plan));
        Assert.True(picture.Contacts.Select(c => c.Key).SequenceEqual(new[] { ours[1].Tag }) && picture.Contacts[0].AgeMinutes == 5,
                    "the one watched going down gone; the one gone stale still a contact");
    }

    // The pull-out from a massing is narrower than the hold's exemption: a ship within 20 nm, or an identified
    // one whose own weapons reach the shooter; not a carrier whose aircraft reach it, nor an unidentified ship's assumed reach.
    public static void OnlyCloseThreatsPullAShooterOutOfItsMassing()
    {
        GroupPicture kirov = Group(1, "Soviet", Shooter("kirov", 20, 300, 1400, Here, launchers: 20));
        ContactPicture cv = Contact("cv", 150, Aaw(5), ContactRole.Carrier).Also(c => c.ReachNm = 300);
        ContactPicture unknown = Contact("sc", 40, null, bearing: 180);
        ContactPicture ff = Contact("ff", 50, Aaw(2), bearing: 0).Also(c => c.WeaponReachNm = 65);
        BattlePicture picture = Picture(10, new[] { kirov }, cv, unknown, ff);
        SalvoShooter shooter = SalvoPlanner.Shooters(picture, new CommanderMemory()).Single();
        Assert.True(SalvoPlanner.Threatening(picture, Doctrine.Soviet, shooter).Select(c => c.Key).OrderBy(k => k).SequenceEqual(new[] { "cv", "ff", "sc" }),
                    "all three never held (the hold's broad exemption)");
        Assert.True(!SalvoPlanner.PullsOut(shooter, cv) && !SalvoPlanner.PullsOut(shooter, unknown) && SalvoPlanner.PullsOut(shooter, ff),
                    "only the frigate whose own missiles reach it pulls it out");
    }

    // (Classic keeps the earlier behaviour, unchanged; convoys and groups with no business fighting keep theirs) Nothing but the commanded
    // groups' ships with business fighting and the side's submarines is a salvo shooter: a convoy's escort (not commanded) and a scout
    // leaving (BattleIntent.Withdraw) are left to the game's own fire, and with no shooter there is no order and nothing held.
    public static void OnlyTheCommandersShootersFireSalvos()
    {
        GroupPicture escort = Group(1, "US", Shooter("esc", 8, 65, 470, Here)).Also(g => g.Commanded = false);
        GroupPicture scout = Group(2, "US", Shooter("sc", 8, 65, 470, Here)).Also(g => g.Intent = BattleIntent.Withdraw);
        BattlePicture picture = Picture(10, new[] { escort, scout }, Contact("cg", 40, Aaw(5)));
        var memory = new CommanderMemory();
        Assert.True(SalvoPlanner.Shooters(picture, memory).Count == 0 && SalvoPlanner.Plan(picture, memory).Count == 0
                    && !SalvoPlanner.HeldTargets(memory).Any(), "no shooter: no salvo, nothing held");
    }
}
