using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using AirMission = DynamicCampaignMod.Core.BattleAI.AirMission;

// (0.25, Battle AI overhaul, package E: the 1985 naval-doctrine tuning, the four new behaviours,
// the NATO and Coastal doctrines) On built pictures: the missile reserve
// kept below the withdraw line, the retuned numbers, the nations' doctrines, imperfect coordination (launch jitter, the Soviet SSGN trail
// and carrier inference), the missile-boat dash, kill the archer (scouts first, shadowers struck, the US Navy's CAP split), the defensive
// helm and the decoy picket, mixed-nation sides, and the integration fixes that live in Core (boats clearing a datum fire no salvo, boats
// sent at us, a way the routing drops given again no oftener than every 5 min, a strike's wait told once). (The levers: in-game checks.)
internal static class BattleDoctrineReviewTests
{
    private static readonly FixedCatalog Catalog = new FixedCatalog();
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static UnitPicture Ship(string tag, int aaw, int asuw, double reach = 65, int missiles = 8, GeoPoint? at = null, ContactRole role = ContactRole.Combatant,
        bool small = false, double course = 0, double speed = 15)
    {
        var unit = new UnitPicture
        {
            Tag = tag, UnitIni = "x_" + tag, Name = tag, Position = at ?? Here, CourseDeg = course, SpeedKn = speed, MaxSpeedKn = 30,
            Rating = new AutoResolve.Rating(aaw, asuw, 3, 0), Role = role, SmallCraft = small,
        };
        if (missiles > 0)
            unit.Weapons.Add(new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = reach, Rounds = missiles, Full = missiles });
        return unit;
    }

    private static GroupPicture Group(int id, string nation, BattleIntent intent, params UnitPicture[] ships)
    {
        var group = new GroupPicture
        {
            Id = id, Name = $"Group {id}", Nation = nation, Intent = intent, Commanded = true, HoldsAt = ships[0].Position, PlanTelegraph = BattleOrders.AheadStandard,
        };
        group.Units.AddRange(ships);
        return group;
    }

    private static ContactPicture Contact(string key, GeoPoint at, AutoResolve.Rating? rating, ContactRole role = ContactRole.Combatant, double reach = 65,
        double? course = null, double speed = 0, TrackKind kind = TrackKind.Surface, double age = 0) =>
        new ContactPicture
        {
            Key = key, Kind = kind, Position = at, Classified = true, Identified = rating != null, Rating = rating, ReachNm = rating != null ? reach : 0,
            WeaponReachNm = rating != null ? reach : 0, Role = rating != null ? role : ContactRole.Unknown, Name = rating != null ? key : "contact",
            CourseDeg = course, SpeedKn = speed, AgeMinutes = age,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<GroupPicture> groups, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Groups.AddRange(groups);
        picture.Contacts.AddRange(contacts.Where(c => c.Kind != TrackKind.Air));
        picture.AirTracks.AddRange(contacts.Where(c => c.Kind == TrackKind.Air));
        return picture;
    }

    private static DeckPicture Deck(string tag, string nation, DeckKind kind, params (string Type, int Count)[] aboard)
    {
        var read = new AirPictures.DeckRead { Tag = tag, Name = tag, Nation = nation, Kind = kind, Position = Here };
        foreach (var (type, count) in aboard)
        {
            var a = new AirPictures.AboardRead { Type = type, Count = count };
            foreach (var loadout in Catalog.Aircraft(type).Loadouts)
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = loadout.Name, Ready = count, StrikeReady = count, CapReady = count });
            read.Aboard.Add(a);
        }
        return AirPictures.Deck(Catalog, read);
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static Posture? PostureOf(IEnumerable<CommandOrder> orders, int group) =>
        orders.OfType<PostureOrder>().Where(o => o.GroupId == group).Select(o => (Posture?)o.To).LastOrDefault();

    // (T1: the missile reserve equalled the withdraw threshold, so a group withdrew right after its first salvo) Every
    // doctrine that keeps a reserve leaves below it; and the retuned numbers of T2-T9.
    public static void TheMissileReserveIsKeptBelowTheWithdrawLine()
    {
        foreach (Doctrine d in Doctrine.All.Where(d => d.SalvoReserve > 0))
            Assert.True(d.MissilesWithdraw < d.SalvoReserve - 1e-9, $"{d.Name}: leaves at {d.MissilesWithdraw:P0}, below the {d.SalvoReserve:P0} it keeps for a second salvo");
        Assert.True(Doctrine.UsNavy.MissilesWithdraw == 0.10 && Doctrine.Japanese.MissilesWithdraw == 0.10 && Doctrine.Australian.MissilesWithdraw == 0.15
                    && Doctrine.Generic.MissilesWithdraw == 0.10 && Doctrine.Soviet.MissilesWithdraw == 0 && Doctrine.Chinese.MissilesWithdraw == 0.2, "T1's withdraw lines");
        Doctrine p = Doctrine.Chinese, u = Doctrine.UsNavy, s = Doctrine.Soviet;
        Assert.True(p.CloseOdds == 1.25 && p.WithdrawOdds == 0.6 && p.OpportunityReachNm == 40 && p.MinStrikeShare == 0.8, "T2: the PLAN less timid");
        Assert.True(s.TotWindowSeconds == 120 && p.TotWindowSeconds == 120, "T3: two-minute windows");
        Assert.True(u.CapNm == 150 && u.InterceptNm == 220 && u.SilentUnseen && u.MinStrikeShare == 0.75 && u.RestrikeMinutes == 60 && u.BombersPerAaw == 1.5,
                    "T4-T6: the outer air battle, EMCON, alpha strikes");
        Assert.True(s.SubsHuntSubs && s.SubPriorityOfSubmarine == 2 && s.StrikeAbortStaleMinutes == 25 && s.DamageWithdraw == 0.5, "T7-T9: the VMF");
    }

    // (Section 4) The nations of the campaigns (mod/dynamic_campaigns/*/campaign.json) on their doctrines: NATO's blue-water navies, the
    // coastal ones, the rest generic; the two new tables as specified.
    public static void NationsMapToNatoAndCoastalDoctrines()
    {
        foreach (string nation in new[] { "UK", "Netherlands", "Canada", "France", "Italy", "Spain", "Portugal" })
            Assert.True(Doctrine.Of(nation) == Doctrine.Nato, $"{nation}: NATO");
        foreach (string nation in new[] { "Norway", "Denmark", "Germany", "Greece", "Turkey", "Poland", "DDR", "Bulgaria", "Romania", "Egypt", "Syria", "RoC", "South_Korea",
                                          "Indonesia", "Malaysia", "Singapore", "Philippines" })
            Assert.True(Doctrine.Of(nation) == Doctrine.Coastal, $"{nation}: coastal");
        Assert.True(Doctrine.Of("Iceland") == Doctrine.Generic && Doctrine.Of("US") == Doctrine.UsNavy, "Iceland generic, the US its own");
        Doctrine n = Doctrine.Nato, c = Doctrine.Coastal;
        Assert.True(n.SubsHuntSubs && n.MpaPerHunt == 2 && n.HuntGiveUpMinutes == 60 && n.CapNm == 60 && n.MissilesWithdraw == 0.15 && n.CloseOdds == Doctrine.Australian.CloseOdds,
                    "NATO: the RAN's tables, SSNs hunting, two MPA a hunt for an hour, a 60 nm CAP");
        Assert.True(c.NightOps && c.MissileBoatDash && c.CloseOdds == Doctrine.Chinese.CloseOdds && c.SalvoReserve == 0 && !Doctrine.Chinese.NightOps,
                    "Coastal: the PLAN's tables, night strikes, the dash");
        Assert.True(n.Priority != Doctrine.Australian.Priority && c.SubPriority != Doctrine.Chinese.SubPriority, "a copy's weight tables are its own");
    }

    // (N1) Imperfect coordination: each shooter's launch off the plan within half its doctrine's TotJitterSeconds, the same every time
    // (seeded), wider for the VMF than for the US Navy; a salvo's shots carry it and keep it when re-timed (LaunchAt).
    public static void ImperfectCoordinationJittersLaunchesByDoctrine()
    {
        var seeds = Enumerable.Range(0, 200).Select(i => $"s{i}|t|10").ToList();
        List<double> soviet = seeds.Select(Doctrine.Soviet.JitterSeconds).ToList(), us = seeds.Select(Doctrine.UsNavy.JitterSeconds).ToList();
        Assert.True(soviet.All(j => Math.Abs(j) <= 30 + 1e-9) && us.All(j => Math.Abs(j) <= 10 + 1e-9), "within half the doctrine's jitter either way");
        Assert.True(soviet.Max() - soviet.Min() > 50 && us.Max() - us.Min() < 20 && soviet.Any(j => j < 0) && soviet.Any(j => j > 0),
                    $"the VMF's spread ({soviet.Min():0}..{soviet.Max():0} s) wider than the US Navy's ({us.Min():0}..{us.Max():0} s)");
        Assert.True(Doctrine.Soviet.JitterSeconds("a") == Doctrine.Soviet.JitterSeconds("a"), "the same seed, the same error");

        ContactPicture cg = Contact("cg", GeoPoint.Offset(Here, 90, 80), new AutoResolve.Rating(4, 6, 3, 0), speed: 0);
        BattlePicture Of() => Picture(10, new[]
        {
            Group(1, "Soviet", BattleIntent.Attack, Ship("a", 3, 6, reach: 300, missiles: 12)),
            Group(2, "Soviet", BattleIntent.Attack, Ship("b", 3, 6, reach: 300, missiles: 12, at: GeoPoint.Offset(Here, 0, 40))),
        }, cg);
        SalvoOrder first = SalvoPlanner.Plan(Of(), new CommanderMemory(), canHold: false).OfType<SalvoOrder>().Single();
        SalvoOrder again = SalvoPlanner.Plan(Of(), new CommanderMemory(), canHold: false).OfType<SalvoOrder>().Single();
        Assert.True(first.Shots.All(s => Math.Abs(s.JitterSeconds) <= 30 + 1e-9) && first.Shots.Any(s => Math.Abs(s.JitterSeconds) >= 1)
                    && first.Shots.Select(s => s.LaunchAtMinutes).SequenceEqual(again.Shots.Select(s => s.LaunchAtMinutes)),
                    $"each launch off the plan, the same each time ({first.Describe()})");
        foreach (SalvoShot shot in first.Shots.Where(s => s.LaunchAtMinutes > 10 + 1e-9))
            Assert.True(Math.Abs(SalvoPlanner.LaunchAt(shot, first.ArrivalMinutes, shot.RangeNm) - shot.LaunchAtMinutes) < 1e-6, $"{shot.ShooterTag}: re-timed, its error kept");
        Assert.True(first.Describe().Contains("s off the plan"), "the log says so");
        // (Each ripple cut to the window less the jitter: the whole salvo still within its window.)
        Assert.True(first.Shots.Max(s => s.LastArrivalMinutes) - first.Shots.Min(s => s.FirstArrivalMinutes) <= Doctrine.Soviet.TotWindowSeconds / 60 + 1e-9
                    && first.Shots.All(s => s.RippleSeconds <= SalvoPlanner.RippleWindow(Doctrine.Soviet) + 1e-9), "every missile within the two-minute window");
        // (Every doctrine: its ripple cut plus its widest launch error within its window, every sampled error
        // within half its effective jitter (the PLAN's 90 s cut to 60 in its 120 s window).)
        foreach (Doctrine d in Doctrine.All)
        {
            List<double> errors = seeds.Select(d.JitterSeconds).ToList();
            Assert.True(SalvoPlanner.RippleWindow(d) + d.EffectiveJitterSeconds <= d.TotWindowSeconds + 1e-9 && errors.All(j => Math.Abs(j) <= d.EffectiveJitterSeconds / 2 + 1e-9)
                        && errors.Max() - errors.Min() <= d.EffectiveJitterSeconds + 1e-9, $"{d.Name}: ripple and jitter within its {d.TotWindowSeconds:0} s window");
        }
        Assert.True(Doctrine.Chinese.EffectiveJitterSeconds == 60 && Doctrine.Coastal.EffectiveJitterSeconds == 60 && Doctrine.UsNavy.EffectiveJitterSeconds == 20,
                    "the PLAN's and the coastal navies' jitter cut to half their window");
    }

    // (N1) The Soviet SSGN trail: an Oscar in its missiles' reach of a carrier under way keeps trailing it at that reach, at a telegraph
    // that keeps up, rather than hold a box; a generic SSGN holds.
    public static void ASovietSsgnTrailsACarrierUnderWay()
    {
        UnitPicture Boat(string nation)
        {
            UnitPicture boat = Ship("oscar", 0, 4, reach: 300, missiles: 24, course: 0, speed: 10);
            boat.Nation = nation;
            boat.Intent = BattleIntent.Hold;
            boat.PlanHold = Here;
            boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 12, Full = 12 });
            return boat;
        }
        ContactPicture carrier = Contact("cv", GeoPoint.Offset(Here, 90, 200), new AutoResolve.Rating(6, 8, 3, 0), ContactRole.Carrier, course: 0, speed: 12);
        BattlePicture Of(string nation)
        {
            BattlePicture picture = Picture(10, new GroupPicture[0], carrier);
            picture.Submarines.Add(Boat(nation));
            return picture;
        }
        IReadOnlyList<CommandOrder> soviet = SubCommander.Plan(Of("Soviet"), new CommanderMemory());
        SubOrder trail = soviet.OfType<SubOrder>().Single();
        GeoPoint ahead = SalvoPlanner.Predict(carrier, SubCommander.TrailLeadMinutes);
        Assert.True(trail.Posture == SubPosture.Attack && !trail.Hold && trail.Moves && trail.To is GeoPoint to
                    && Math.Abs(GeoPoint.DistanceNm(to, ahead) - 200) < 1 && trail.Sprint == BattleOrders.AheadStandard
                    && soviet.OfType<SubPostureOrder>().Last().Reason.Contains("trails"),
                    $"trails it toward where it will be, at a telegraph that keeps up with 12 kn ({Said(soviet)})");
        IReadOnlyList<CommandOrder> generic = SubCommander.Plan(Of("Generic"), new CommanderMemory());
        Assert.True(generic.OfType<SubOrder>().Single().Hold, $"a generic SSGN holds ({Said(generic)})");
    }

    // (N1) The Soviet inference: an unidentified ship at the middle of a formation its side has classified counts at 0.8 of a carrier's
    // weight; not for the US Navy, not a ship off its middle, not when the formation's carrier is identified.
    public static void TheSovietsInferTheCarrierAtAFormationsCentre()
    {
        ContactPicture centre = Contact("c", Here, null);
        ContactPicture[] screen = new[] { 0.0, 120, 240 }.Select((b, i) => Contact($"s{i}", GeoPoint.Offset(Here, b, 6), null)).ToArray();
        BattlePicture picture = Picture(10, new GroupPicture[0], screen.Concat(new[] { centre }).ToArray());
        Assert.True(Math.Abs(Doctrine.Soviet.PriorityOf(picture, centre) - 0.8 * Doctrine.Soviet.PriorityOf(ContactRole.Carrier)) < 1e-9,
                    $"Soviet: the centre at 0.8 of a carrier ({Doctrine.Soviet.PriorityOf(picture, centre):0.00})");
        Assert.True(Doctrine.Soviet.PriorityOf(picture, screen[0]) == Doctrine.Soviet.PriorityOf(ContactRole.Unknown), "a screen ship: unknown");
        Assert.True(Doctrine.UsNavy.PriorityOf(picture, centre) == Doctrine.UsNavy.PriorityOf(ContactRole.Unknown), "the US Navy infers nothing");
        Assert.True(Doctrine.Soviet.SubPriorityOf(centre, picture) > Doctrine.Soviet.SubPriorityOf(centre), "its submarines too");
        screen[1].Identified = true;
        screen[1].Role = ContactRole.Carrier;
        Assert.True(Doctrine.Soviet.PriorityOf(picture, centre) == Doctrine.Soviet.PriorityOf(ContactRole.Unknown), "the carrier identified: no inference");
    }

    // (N2) The missile-boat dash: coastal missile boats holding 50 nm from their port, at odds 1.17 against a corvette out-ranging them,
    // dash in at flank (not stand off), not held by the dwell; 300 nm from home, or frigates, they stand off as before.
    public static void MissileBoatsDashNearHome()
    {
        ContactPicture enemy = Contact("ff", GeoPoint.Offset(Here, 90, 50), new AutoResolve.Rating(4, 4, 3, 0), reach: 65);
        GroupPicture Boats(int id, double homeNm, bool small, string nation = "Norway")
        {
            GroupPicture group = Group(id, nation, BattleIntent.Hold, Ship($"{id}a", 1, 3, reach: 20, missiles: 4, small: small), Ship($"{id}b", 1, 3, reach: 20, missiles: 4, small: small));
            group.Home = GeoPoint.Offset(Here, 270, homeNm);
            return group;
        }
        IReadOnlyList<CommandOrder> dash = BattleCommander.Plan(Picture(10, new[] { Boats(1, 50, true) }, enemy), null, new CommanderMemory());
        Assert.True(PostureOf(dash, 1) == Posture.Close && dash.OfType<MoveOrder>().Single().Telegraph == BattleCommander.Flank
                    && dash.OfType<PostureOrder>().Last().Reason.Contains("dash"), $"Hauks 50 nm from home dash in at flank ({Said(dash)})");
        IReadOnlyList<CommandOrder> far = BattleCommander.Plan(Picture(10, new[] { Boats(2, 300, true) }, enemy), null, new CommanderMemory());
        IReadOnlyList<CommandOrder> frigates = BattleCommander.Plan(Picture(10, new[] { Boats(3, 50, false) }, enemy), null, new CommanderMemory());
        IReadOnlyList<CommandOrder> us = BattleCommander.Plan(Picture(10, new[] { Boats(4, 50, true, "US") }, enemy), null, new CommanderMemory());
        Assert.True(PostureOf(far, 2) != Posture.Close && PostureOf(frigates, 3) != Posture.Close && PostureOf(us, 4) != Posture.Close,
                    $"far from home, frigates, or a doctrine without the dash: no dash ({Said(far)} || {Said(frigates)} || {Said(us)})");
    }

    // (N3) Kill the archer: the US Navy's free pair takes the identified scout before the striker; the VMF the striker. A ship shadowing its
    // group is struck as a carrier by the US Navy.
    public static void TheUsNavyKillsTheArcherFirst()
    {
        DeckPicture Carrier(string nation) => Deck("cv", nation, DeckKind.Carrier, ("usn_f-14", 10));
        ContactPicture Raid(string key, double nm, bool scout, bool striker) =>
            new ContactPicture { Key = key, Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 45, nm), Classified = true, Identified = true, AirScout = scout, AirStriker = striker, Name = key };
        BattlePicture Up(string nation)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = 10 };
            picture.Decks.Add(Carrier(nation));
            picture.AirTracks.Add(Raid("bear", 60, scout: true, striker: false));
            picture.AirTracks.Add(Raid("badger", 50, scout: false, striker: true));
            foreach (var key in new[] { "a1", "a2" })
                picture.Aircraft.Add(new AircraftPicture
                {
                    Key = key, PairKey = "a", Type = "usn_f-14", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 45, 40),
                });
            return picture;
        }
        InterceptOrder us = AirCommander.Plan(Up("US"), new CommanderMemory()).OfType<InterceptOrder>().Single();
        InterceptOrder soviet = AirCommander.Plan(Up("Soviet"), new CommanderMemory()).OfType<InterceptOrder>().Single();
        Assert.True(us.TargetKey == "bear" && us.Reason.Contains("archer") && soviet.TargetKey == "badger", $"US: the scout ({us.Describe()}); Soviet: the striker ({soviet.Describe()})");

        GroupPicture own = Group(1, "US", BattleIntent.Transit, Ship("cg", 5, 6, course: 0, speed: 20));
        ContactPicture shadow = Contact("krivak", GeoPoint.Offset(Here, 90, 30), new AutoResolve.Rating(3, 4, 3, 0), course: 10, speed: 20);
        ContactPicture other = Contact("other", GeoPoint.Offset(Here, 270, 30), new AutoResolve.Rating(3, 4, 3, 0), course: 180, speed: 20);
        BattlePicture seen = Picture(10, new[] { own }, shadow, other);
        var decks = new[] { Carrier("US") };
        Assert.True(BattleOdds.Shadowing(seen, Doctrine.UsNavy, shadow) && !BattleOdds.Shadowing(seen, Doctrine.UsNavy, other), "the Krivak steaming with it shadows it; the other doesn't");
        Assert.True(AirCommander.Score(seen, Doctrine.UsNavy, shadow, decks) > 1.2 * AirCommander.Score(seen, Doctrine.UsNavy, other, decks)
                    && Math.Abs(AirCommander.Score(seen, Doctrine.Soviet, shadow, decks) - AirCommander.Score(seen, Doctrine.Soviet, other, decks)) < 1e-9,
                    "struck at a carrier's priority by the US Navy, not by the VMF");
    }

    // (N3) With no threat known the US Navy's CAP splits over the two likeliest axes: its nearest enemy bases (0 and 90 degrees), else its last
    // contacts; the VMF's keeps the game's rotating stations.
    public static void TheUsNavysCapSplitsOverTheLikeliestAxes()
    {
        CapOrder Cap(string nation, params GeoPoint[] bases)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = 10 };
            picture.Decks.Add(Deck("cv", nation, DeckKind.Carrier, ("usn_f-14", 10)));
            picture.EnemyBases.AddRange(bases);
            return AirCommander.Plan(picture, new CommanderMemory()).OfType<CapOrder>().Single();
        }
        CapOrder us = Cap("US", GeoPoint.Offset(Here, 0, 400), GeoPoint.Offset(Here, 90, 600), GeoPoint.Offset(Here, 5, 700));
        Assert.True(us.BearingDeg is double b && Math.Abs(b) < 1 && us.SplitBearingDeg is double s && Math.Abs(s - 90) < 1 && us.RadiusNm > AirCommander.NoThreatCapNm,
                    $"US: on 000 and 090, out on the barrier ({us.Describe()})");
        CapOrder one = Cap("US", GeoPoint.Offset(Here, 0, 400), GeoPoint.Offset(Here, 10, 600));
        Assert.True(one.BearingDeg != null && one.SplitBearingDeg == null, $"two bases on one axis: one axis ({one.Describe()})");
        CapOrder soviet = Cap("Soviet", GeoPoint.Offset(Here, 0, 400), GeoPoint.Offset(Here, 90, 600));
        Assert.True(soviet.BearingDeg == null && soviet.SplitBearingDeg == null, $"Soviet: the game's own ({soviet.Describe()})");
    }

    // (N4) The defensive helm: a missile seen coming from 090 of the leader (its bearing from the leader, though an escort 5 nm south sees
    // it), the leader heading 000 turns to 055 (the threat 35 deg off its bow, the lesser turn), not again while the bearing holds, and lets
    // go once none is seen coming; a turn of more than 90 deg is not made (the formation's swing).
    public static void TheDefensiveHelmUnmasksThePointDefence()
    {
        UnitPicture leader = Ship("dd", 4, 4, course: 0), escort = Ship("ff", 3, 3, at: GeoPoint.Offset(Here, 180, 5));
        GroupPicture group = Group(1, "Generic", BattleIntent.Hold, leader, escort);
        var memory = new CommanderMemory();
        escort.Inbound = 1;
        escort.InboundAt = GeoPoint.Offset(Here, 90, 10);
        IReadOnlyList<CommandOrder> first = BattleCommander.Plan(Picture(10, new[] { group }), null, memory);
        DefensiveTurnOrder turn = first.OfType<DefensiveTurnOrder>().Single();
        Assert.True(!turn.Release && Math.Abs(turn.CourseDeg - 55) < 0.5 && first.Last() == turn, $"turns to 055 by the bearing from the leader, last of its orders ({Said(first)})");
        Assert.True(!BattleCommander.Plan(Picture(11, new[] { group }), null, memory).OfType<DefensiveTurnOrder>().Any(), "not again while it holds");
        memory.Of(1).DefendRefused = true;
        Assert.True(BattleCommander.Plan(Picture(11.5, new[] { group }), null, memory).OfType<DefensiveTurnOrder>().Count() == 1 && !memory.Of(1).DefendRefused,
                    "refused by the Game layer (its leader busy): given again at the next look");
        escort.InboundAt = GeoPoint.Offset(Here, 120, 10);
        Assert.True(BattleCommander.Plan(Picture(12, new[] { group }), null, memory).OfType<DefensiveTurnOrder>().Single().CourseDeg is double c && Math.Abs(c - 85) < 0.5,
                    "the threat moved 30 deg: turned again");
        escort.Inbound = 0;
        escort.InboundAt = null;
        Assert.True(BattleCommander.Plan(Picture(13, new[] { group }), null, memory).OfType<DefensiveTurnOrder>().Single().Release, "none coming: back on its way");
        Assert.True(!BattleCommander.Plan(Picture(14, new[] { group }), null, memory).OfType<DefensiveTurnOrder>().Any(), "and nothing more");
        leader.Inbound = 1;
        leader.InboundAt = GeoPoint.Offset(Here, 180, 10);
        Assert.True(!BattleCommander.Plan(Picture(15, new[] { group }), null, memory).OfType<DefensiveTurnOrder>().Any(), "from astern: a 145 deg wheel, not made");
    }

    // (N4) Deception: a US carrier group whose side knows of a ship 200 nm off on 045 is silent but for its second air-defence escort (the
    // Ticonderoga stays with the carrier), sent 25 nm out on that bearing radiating; it re-stations for a 50 deg turn of the threat only
    // after 10 min; under attack, the decoy is called in (every radar on). No decoy with one air-defence escort, nor
    // with the threat within 50 nm; 0.45 of the threat's distance out at most; a surface threat sets the axis before a nearer air one. A
    // Soviet carrier group has none.
    public static void ACarrierHidesBehindARadiatingPicket()
    {
        GroupPicture Cvbg(string nation, bool escorts = true) => Group(1, nation, BattleIntent.Hold, new[] { Ship("cv", 5, 6, role: ContactRole.Carrier), Ship("cg", 6, 4), Ship("ff", 3, 2) }
                                                                      .Take(escorts ? 3 : 2).ToArray());
        ContactPicture At(double bearing, double nm) => Contact("sag", GeoPoint.Offset(Here, bearing, nm), new AutoResolve.Rating(8, 10, 3, 0));
        ContactPicture raid = new ContactPicture { Key = "raid", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 270, 80), Classified = true, Identified = true, Name = "raid" };
        var memory = new CommanderMemory();
        GroupPicture us = Cvbg("US");
        IReadOnlyList<CommandOrder> look = BattleCommander.Plan(Picture(10, new[] { us }, At(45, 200), raid), null, memory);
        DecoyOrder decoy = look.OfType<DecoyOrder>().Single();
        Assert.True(look.OfType<EmconOrder>().Single().Mode == Emcon.Silent && decoy.Active && decoy.PicketTag == "ff" && Math.Abs(decoy.BearingDeg - 45) < 1 && decoy.Nm == 25,
                    $"silent behind the frigate 25 nm out on 045 (the ship's axis, not the nearer raid's), the cruiser with the carrier ({Said(look)})");
        Assert.True(!BattleCommander.Plan(Picture(11, new[] { us }, At(45, 200)), null, memory).OfType<DecoyOrder>().Any(), "not again while it holds");
        Assert.True(!BattleCommander.Plan(Picture(12, new[] { us }, At(95, 200)), null, memory).OfType<DecoyOrder>().Any(), "a 50 deg turn within 10 min: kept where it is");
        Assert.True(BattleCommander.Plan(Picture(21, new[] { us }, At(95, 200)), null, memory).OfType<DecoyOrder>().Single().BearingDeg is double b && Math.Abs(b - 95) < 1,
                    "after 10 min: re-stationed");
        us.Units[2].Inbound = 1;
        IReadOnlyList<CommandOrder> attacked = BattleCommander.Plan(Picture(22, new[] { us }, At(95, 200)), null, memory);
        Assert.True(attacked.OfType<DecoyOrder>().Single() is DecoyOrder back && !back.Active && attacked.OfType<EmconOrder>().Single().Mode == Emcon.Radiate,
                    $"under attack: the picket back, every radar on ({Said(attacked)})");
        Assert.True(!BattleCommander.Plan(Picture(10, new[] { Cvbg("US") }, At(45, 40)), null, new CommanderMemory()).OfType<DecoyOrder>().Any(), "the threat 40 nm off: no decoy");
        Assert.True(BattleCommander.Plan(Picture(10, new[] { Cvbg("US") }, At(45, 52)), null, new CommanderMemory()).OfType<DecoyOrder>().Single().Nm is double nm && Math.Abs(nm - 0.45 * 52) < 0.1,
                    "52 nm off: the picket 23 nm out");
        Assert.True(!BattleCommander.Plan(Picture(10, new[] { Cvbg("US", escorts: false) }, At(45, 200)), null, new CommanderMemory()).OfType<DecoyOrder>().Any(),
                    "one air-defence escort: it stays with the carrier");
        Assert.True(!BattleCommander.Plan(Picture(10, new[] { Cvbg("Soviet") }, At(45, 200)), null, new CommanderMemory()).OfType<DecoyOrder>().Any(), "the VMF: no decoy");
    }

    // (Package E: the CAP split) Which axis each CAP fighter flies is sticky: two pairs split one each way, a pair launched
    // later to the axis with fewer, a wingman joining its leader's; the gone pruned; nobody moved.
    public static void CapFightersKeepTheirAxis()
    {
        var axis = new Dictionary<string, bool>();
        AirCommander.AssignCapAxes(axis, new (string, string)[] { ("a", null), ("b", null), ("c", null), ("d", null) });
        Assert.True(!axis["a"] && !axis["b"] && axis["c"] && axis["d"], "two pairs: one on each axis");
        AirCommander.AssignCapAxes(axis, new (string, string)[] { ("a", null), ("b", null), ("c", null), ("d", null), ("e", "c"), ("f", null), ("g", null) });
        Assert.True(axis["e"] && !axis["f"] && !axis["g"] && !axis["a"] && axis["c"], "a wingman joins its leader's axis; a new pair to the axis with fewer; nobody moved");
        AirCommander.AssignCapAxes(axis, new (string, string)[] { ("a", null), ("b", null), ("d", null), ("e", "c"), ("f", null), ("g", null) });
        Assert.True(!axis.ContainsKey("c") && axis.Count == 6 && axis["d"] && axis["e"] && !axis["f"], "one recovered: pruned, the rest where they were");

        // (The game's CAP has no flight: a lone newcomer waits a look for its wingman, then both go together; one still alone after
        // a look goes alone.)
        var waiting = new HashSet<string>();
        var four = new (string, string)[] { ("a", null), ("b", null), ("c", null), ("d", null) };
        var placed = new Dictionary<string, bool>();
        AirCommander.AssignCapAxes(placed, four, waiting);
        AirCommander.AssignCapAxes(placed, four.Append(("h", null)), waiting);
        Assert.True(!placed.ContainsKey("h") && waiting.Contains("h"), "h alone: waits a look");
        AirCommander.AssignCapAxes(placed, four.Append(("h", null)).Append(("i", null)), waiting);
        Assert.True(placed.ContainsKey("h") && placed.ContainsKey("i") && placed["h"] == placed["i"] && waiting.Count == 0, "its wingman launched a look later: together");
        AirCommander.AssignCapAxes(placed, four.Append(("h", null)).Append(("i", null)).Append(("j", null)), waiting);
        AirCommander.AssignCapAxes(placed, four.Append(("h", null)).Append(("i", null)).Append(("j", null)), waiting);
        Assert.True(placed.ContainsKey("j") && waiting.Count == 0, "still alone after a look: placed alone");
    }

    // (T11) A mixed-nation side: its air doctrine is the deck holding the most strike aircraft's (a JMSDF field of Q-5 stand-ins beside a US
    // carrier of fighters: JMSDF), not the first carrier's; a hunt's the nearest hunting group's.
    public static void AMixedSideFollowsTheNavyThatFightsIt()
    {
        var picture = new BattlePicture { SideId = "red", Minutes = 10 };
        picture.Decks.Add(Deck("cv", "US", DeckKind.Carrier, ("usn_f-14", 20)));
        picture.Decks.Add(Deck("field", "Japan", DeckKind.Airfield, ("x_q-5", 12)));
        Assert.True(AirCommander.SideDoctrine(picture) == Doctrine.Japanese, $"the strike deck's navy ({AirCommander.SideDoctrine(picture).Name})");

        UnitPicture Asw(string tag, GeoPoint at) => Ship(tag, 2, 2, missiles: 0, at: at).Also(u => u.Sonar = true);
        GroupPicture usn = Group(1, "US", BattleIntent.Hold, Asw("ff1", GeoPoint.Offset(Here, 0, 25)));
        GroupPicture jmsdf = Group(2, "Japan", BattleIntent.Hold, Asw("dd1", GeoPoint.Offset(Here, 180, 5)));
        BattlePicture hunted = Picture(10, new[] { usn, jmsdf }, Contact("sub", Here, null, kind: TrackKind.Submarine));
        IReadOnlyList<CommandOrder> notes = AswCommander.Hunts(hunted, new CommanderMemory());
        Assert.True(notes.OfType<HuntNote>().Single().Text.Contains("JMSDF"), $"the hunt the JMSDF's, its group the nearest ({Said(notes)})");
    }

    // (I3, I2) A boat clearing its datum or leaving is no salvo shooter unless a weapon is coming at it; a boat approaching, attacking or
    // clearing its datum after a shot is sent at us.
    public static void SubmarinesClearingADatumFireNoSalvo()
    {
        UnitPicture boat = Ship("oscar", 0, 4, reach: 300, missiles: 24);
        var picture = new BattlePicture { SideId = "red", Minutes = 10 };
        picture.Submarines.Add(boat);
        var memory = new CommanderMemory();
        Assert.True(SalvoPlanner.Shooters(picture, memory).Any(s => s.Tag == "oscar"), "a boat on patrol shoots");
        memory.SubOf("oscar").Posture = SubPosture.Evade;
        Assert.True(!SalvoPlanner.Shooters(picture, memory).Any(), "evading: no salvo (its launch depth would undo its evasion)");
        boat.Inbound = 1;
        Assert.True(SalvoPlanner.Shooters(picture, memory).Any(), "a weapon coming at it: it fires");
        memory.SubOf("oscar").Posture = SubPosture.Withdraw;
        boat.Inbound = 0;
        Assert.True(!SalvoPlanner.Shooters(picture, memory).Any(), "leaving: no salvo");

        var m = new SubMemory { Posture = SubPosture.Approach };
        Assert.True(SubCommander.SentAtUs(m), "approaching: sent at us");
        m.Posture = SubPosture.Evade;
        Assert.True(!SubCommander.SentAtUs(m), "evading, hunted only: not");
        m.LastShotAt = 9;
        Assert.True(SubCommander.SentAtUs(m), "clearing its datum after a shot: sent at us");
        m.Posture = SubPosture.Patrol;
        Assert.True(!SubCommander.SentAtUs(m), "on patrol: not");
    }

    // (I8) Log spam: a group whose way the routing keeps dropping (no way, short of its aim) is given it again every 5 min, not each look; a
    // strike's wait is told once while its ready counts change.
    public static void WaitsAreToldOnceAndDroppedWaysRetriedSlowly()
    {
        UnitPicture ship = Ship("cg", 4, 6);
        GroupPicture group = Group(1, "Generic", BattleIntent.Attack, ship);
        ContactPicture weak = Contact("pt", GeoPoint.Offset(Here, 90, 150), new AutoResolve.Rating(1, 1, 0, 0), reach: 10);
        var memory = new CommanderMemory();
        int Moves(double minutes) => BattleCommander.Plan(Picture(minutes, new[] { group }, weak), null, memory).OfType<MoveOrder>().Count();
        Assert.True(Moves(10) == 1, "sent at it");
        group.HasWay = false;
        Assert.True(Moves(11) == 0 && Moves(13) == 0, "its way dropped: not given again at each look");
        Assert.True(Moves(15) == 1, "again after 5 min");

        var air = new CommanderMemory();
        // ((1.0.1 a6share) Twelve aboard, `ready` of them ready: a wing of only `ready` would strike with all it has.)
        DeckPicture Field(int ready) =>
            Deck("field", "Soviet", DeckKind.Airfield, ("wp_tu-22m", 12)).Also(k => k.Aboard[0].Loadouts.ForEach(l => (l.Ready, l.StrikeReady) = (ready, ready)));
        int Waits(int ready) => AirCommander.Plan(Picture(10 + ready, new GroupPicture[0], Contact("cg", GeoPoint.Offset(Here, 90, 150), new AutoResolve.Rating(9, 6, 3, 0)))
                                                      .Also(p => p.Decks.Add(Field(ready))), air)
            .OfType<AirNote>().Count(n => n.Text.Contains("waits to strike"));
        Assert.True(Waits(2) == 1 && Waits(3) == 0, "the wait told once while more aircraft are readied");
    }
}
