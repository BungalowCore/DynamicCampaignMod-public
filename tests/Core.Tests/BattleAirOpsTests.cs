using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.25, Battle AI overhaul, package C: the air operations commander) The air commander on
// built pictures (Core/BattleAI/AirCommander): strike targets by doctrine priority (not the first contact), packages sized to the target's
// air defence and the enemy's fighters, escorts only against fighters its side knows, searches from the last known position fanning
// out, no duplicated launches (one strike a look, the doctrine's cap, a deck readying one busy, the start's search pairs counted), strikes
// called back when their target is lost and struck again after the re-strike time, CAP on the threat axis, intercepts strikers first, the
// doctrines' differences, and an air strike on its way joining package B's time on target. (The classic mission: BattleAiTests.
// TheClassicMissionIsWrittenAsBefore, unchanged.)
internal static class BattleAirOpsTests
{
    private static readonly FixedCatalog Catalog = new FixedCatalog();
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    // A deck at `at`, its types aboard with every loadout ready for a strike and a CAP (FixedCatalog: a Tu-16 or Tu-22M carries two "asm"
    // in AntiShip, 60 nm; any other type is a fighter with four "aam" in AirToAir; a Tu-95 or P-3 is a patrol aircraft).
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

    // A surface contact `nm` off Here on `bearing`: identified when `aaw` is given (as a `role`), else classified only; `age` minutes stale.
    private static ContactPicture Ship(string key, double nm, int? aaw, ContactRole role = ContactRole.Combatant, double bearing = 90, double age = 0,
        double course = 0, double speed = 0, int carrierFighters = 0) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = aaw != null,
            Rating = aaw is int a ? new AutoResolve.Rating(a, 6, 3, 0) : (AutoResolve.Rating?)null, Role = aaw != null ? role : ContactRole.Unknown, Name = key,
            ReachNm = 65, AgeMinutes = age, CourseDeg = course, SpeedKn = speed, CarrierFighters = carrierFighters,
        };

    // An aircraft its table holds that isn't a campaign unit, `nm` off Here on `bearing`, identified as a fighter or a striker.
    private static ContactPicture Air(string key, double nm, double bearing, bool fighter, bool striker = false, double age = 0) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = true, AirFighter = fighter, AirStriker = striker,
            Name = key, AgeMinutes = age,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<DeckPicture> decks, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Decks.AddRange(decks);
        picture.Contacts.AddRange(contacts.Where(c => c.Kind != TrackKind.Air));
        picture.AirTracks.AddRange(contacts.Where(c => c.Kind == TrackKind.Air));
        return picture;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    // (The plan: "target choice by doctrine priority, not the first contact") A Soviet regiment's field: a destroyer 120 nm north (the
    // nearer, the game's own first pick) and a carrier identified 250 nm east: the carrier, its air defence 5 x 2 = 10 missiles, and
    // everything ready (all-in on a carrier, live). The PLAN puts an amphibious ship first, even a farther one, before a carrier.
    public static void StrikesGoForTheDoctrinesFirstTargetNotTheFirstContact()
    {
        DeckPicture field = Deck("field", "Soviet", Here, DeckKind.Airfield, ("wp_tu-22m", 12));
        IReadOnlyList<CommandOrder> soviet = AirCommander.Plan(Picture(10, new[] { field }, Ship("dd", 120, 3, bearing: 0), Ship("cv", 250, 5, ContactRole.Carrier)), new CommanderMemory());
        StrikeOrder strike = soviet.OfType<StrikeOrder>().Single();
        // ((0.26, own ratings) StrikeFactor re-anchored to the mod's AAW: 5 x 3 x 214/230 = 13.95, 14 missiles; 15 before.)
        // ((1.0.1 salvosize) At most 2 a point at an identified ship: 5 x 2 x 214/230 = 9.3, 10 missiles; 14 before.)
        Assert.True(strike.TargetKey == "cv" && strike.Missile && strike.Loadout == "AntiShip" && strike.Needed == 10 && strike.Strikers == 12 && strike.Reason.Contains("everything ready"),
                    $"the carrier first, all-in ({Said(soviet)})");
        Assert.True(strike.Types.Single() == "wp_tu-22m" && strike.Decks.Single() == "field" && strike.Escorts.Count == 0, "Tu-22Ms from the field, no escort (no fighters known)");

        DeckPicture plan = Deck("field", "China", Here, DeckKind.Airfield, ("wp_h-6", 12));
        IReadOnlyList<CommandOrder> chinese = AirCommander.Plan(Picture(10, new[] { plan }, Ship("cv", 150, 5, ContactRole.Carrier), Ship("lst", 200, 1, ContactRole.Amphibious, bearing: 80)),
            new CommanderMemory());
        Assert.True(chinese.OfType<StrikeOrder>().Single().TargetKey == "lst", $"the PLAN: the landing ship first ({Said(chinese)})");
    }

    // (The plan: "strike package composition sized to the target's AAW and the enemy CAP") Generic: a cruiser rated AAW 5 alone needs 10
    // missiles, 5 Tu-22Ms; with a destroyer rated 4 10 nm off (its group-mate at half: 7) 14, 7 of them; with two enemy fighters seen over
    // it and no escort to give, 1 striker more (0.4 a fighter unmatched).
    public static void APackageIsSizedToTheTargetsAirDefenceAndItsFighters()
    {
        DeckPicture field = Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 20));
        StrikeOrder alone = AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 5)), new CommanderMemory()).OfType<StrikeOrder>().Single();
        Assert.True(alone.Needed == 10 && alone.Strikers == 5 && alone.Missiles == 10 && Math.Abs(alone.Defence - 5) < 1e-9, $"AAW 5: 10 missiles, 5 aircraft ({alone.Describe()})");

        StrikeOrder grouped = AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 5), Ship("dd", 160, 4)), new CommanderMemory()).OfType<StrikeOrder>().Single();
        Assert.True(grouped.TargetKey == "cg" && Math.Abs(grouped.Defence - 7) < 1e-9 && grouped.Needed == 14 && grouped.Strikers == 7, $"with its group-mate: 14, 7 aircraft ({grouped.Describe()})");

        StrikeOrder fought = AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 5), Air("mig1", 140, 90, fighter: true), Air("mig2", 145, 92, fighter: true)),
            new CommanderMemory()).OfType<StrikeOrder>().Single();
        Assert.True(fought.EnemyFighters == 2 && fought.Strikers == 6 && fought.Escorts.Count == 0, $"two fighters, no escort aboard: one more striker ({fought.Describe()})");
    }

    // (The plan: "escort fighters when the side has them and enemy fighters are known") US Navy: a carrier with Tu-16s for strikers and 10
    // fighters. A ship it hasn't identified: no fighters known, no escort. The enemy's carrier identified (16 fighters in its class's wing:
    // a quarter of them reckoned up, 4): half an escort a striker, 2, of the 6 fighters beyond the 4 it keeps for its CAP; the 2 enemy
    // fighters unmatched add a striker (0.3 each).
    public static void EscortsGoOnlyAgainstFightersItsSideKnows()
    {
        DeckPicture cv = Deck("cv", "US", Here, DeckKind.Carrier, ("wp_tu-16", 12), ("usn_f-14", 10));
        StrikeOrder blind = AirCommander.Plan(Picture(10, new[] { cv }, Ship("sc", 200, null)), new CommanderMemory()).OfType<StrikeOrder>().Single();
        Assert.True(blind.Escorts.Count == 0 && blind.EnemyFighters == 0 && blind.Reason.Contains("no escort"), $"no fighters known: no escort ({blind.Describe()})");

        StrikeOrder escorted = AirCommander.Plan(Picture(10, new[] { cv }, Ship("kuz", 200, 4, ContactRole.Carrier, carrierFighters: 16)), new CommanderMemory()).OfType<StrikeOrder>().Single();
        Assert.True(escorted.EnemyFighters == 4 && escorted.Escorts.Sum(e => e.Count) == 2 && escorted.Escorts.All(e => e.Type == "usn_f-14" && e.Loadout == "AirToAir"),
                    $"2 F-14s against the carrier's 4 reckoned ({escorted.Describe()})");
        Assert.True(escorted.Strikers == 5 && escorted.Needed == 8, $"8 missiles, 4 Tu-16s and one more for the 2 fighters unmatched ({escorted.Describe()})");
        EscortLaunch launch = escorted.Escorts[0];
        Assert.True(Math.Abs(GeoPoint.DistanceNm(Here, launch.HoldAt) - AirCommander.EscortHoldNm) < 0.5 && Math.Abs(GeoPoint.BearingDeg(Here, launch.HoldAt) - 90) < 1,
                    "the escorts hold 15 nm out towards the target until the strike is on its way");
    }

    // (The plan: "send search aircraft ... on sectors from the last known position / threat bearing") US Navy: no live track 20 min into the
    // battle, its carrier last seen 12 min ago 200 nm off on bearing 60, sailing east at 20 kn: a P-3 (a patrol aircraft first by its
    // doctrine) out towards where it will be now and 40 nm beyond, a leg across and back. Nothing more for 20 min; the next sortie (one
    // searcher up of the two it keeps) 20 degrees off the first. None with a live track; with none ever held, towards where its side
    // believed the enemy at the start.
    public static void SearchesFlySectorsFromTheLastKnownPosition()
    {
        DeckPicture field = Deck("field", "US", Here, DeckKind.Airfield, ("usn_p-3c", 4), ("usn_f-14", 10));
        ContactPicture lost = Ship("cv", 200, 5, ContactRole.Carrier, bearing: 60, age: 12, course: 90, speed: 20);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> first = AirCommander.Plan(Picture(20, new[] { field }, lost), memory);
        ScoutOrder search = first.OfType<ScoutOrder>().Single();
        GeoPoint datum = SalvoPlanner.Predict(lost, 0);
        Assert.True(search.Type == "usn_p-3c" && search.Count == 1 && search.Way.Count == 3 && GeoPoint.DistanceNm(search.Way[2], Here) < 0.1, $"a P-3 out and back ({Said(first)})");
        Assert.True(Math.Abs(GeoPoint.BearingDeg(Here, search.Way[0]) - GeoPoint.BearingDeg(Here, datum)) < 1
                    && Math.Abs(GeoPoint.DistanceNm(Here, search.Way[0]) - (GeoPoint.DistanceNm(Here, datum) + AirCommander.ScoutBeyondNm)) < 1,
                    $"towards the carrier's last place led along its course, 40 nm beyond ({search.Describe()})");
        Assert.True(!first.OfType<StrikeOrder>().Any(), "a track 12 min old: no strike on it (the US Navy's 10 min)");

        Assert.True(!AirCommander.Plan(Picture(21, new[] { field }, lost), memory).OfType<ScoutOrder>().Any(), "not again within 20 min");
        BattlePicture later = Picture(41, new[] { field }, lost);
        later.Aircraft.Add(new AircraftPicture { Key = "p3", Type = "usn_p-3c", HomeTag = "field", Mission = AirMission.Search, Position = search.Way[0] });
        ScoutOrder second = AirCommander.Plan(later, memory).OfType<ScoutOrder>().Single();
        double off = ((GeoPoint.BearingDeg(Here, second.Way[0]) - GeoPoint.BearingDeg(Here, search.Way[0])) % 360 + 540) % 360 - 180;
        Assert.True(Math.Abs(Math.Abs(off) - AirCommander.ScoutFanDeg) < 1, $"the next sortie 20 deg off the first ({second.Describe()})");

        Assert.True(!AirCommander.Plan(Picture(20, new[] { field }, Ship("cv", 200, 5, ContactRole.Carrier, bearing: 60)), new CommanderMemory()).OfType<ScoutOrder>().Any(),
                    "a live track: no search");
        BattlePicture none = Picture(20, new[] { field });
        none.Believed = GeoPoint.Offset(Here, 300, 150);
        ScoutOrder belief = AirCommander.Plan(none, new CommanderMemory()).OfType<ScoutOrder>().Single();
        Assert.True(Math.Abs(GeoPoint.BearingDeg(Here, belief.Way[0]) - 300) < 1, $"never a track: towards the belief ({belief.Describe()})");
    }

    // (The task: "no duplicated or runaway launches") One new strike a look; the doctrine's strikes under way at once (the generic one);
    // a deck still readying a strike takes no other; never a second on a target under strike; searchers up (the battle's start pair
    // among them) count against the doctrine's.
    public static void NoDuplicatedOrRunawayLaunches()
    {
        DeckPicture field = Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 30));
        ContactPicture a = Ship("a", 150, 3), b = Ship("b", 150, 3, bearing: 100);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> first = AirCommander.Plan(Picture(10, new[] { field }, a, b), memory);
        Assert.True(first.OfType<StrikeOrder>().Count() == 1, $"one strike a look ({Said(first)})");
        BattlePicture next = Picture(11, new[] { field }, a, b);
        next.Strikes.Add(new StrikePicture { Number = 1, TargetKey = first.OfType<StrikeOrder>().Single().TargetKey, Phase = StrikePhase.Preparing });
        Assert.True(!AirCommander.Plan(next, memory).OfType<StrikeOrder>().Any(), "the generic doctrine: one strike under way at a time");

        var navy = new CommanderMemory();
        IReadOnlyList<CommandOrder> one = AirCommander.Plan(Picture(10, new[] { field }, a, b), navy, Doctrine.UsNavy);
        string struck = one.OfType<StrikeOrder>().Single().TargetKey;
        BattlePicture readying = Picture(11, new[] { field }, a, b);
        readying.Strikes.Add(new StrikePicture { Number = 1, TargetKey = struck, Phase = StrikePhase.Preparing });
        Assert.True(!AirCommander.Plan(readying, navy, Doctrine.UsNavy).OfType<StrikeOrder>().Any(), "its only deck still readying the first: no second");
        BattlePicture away = Picture(12, new[] { field }, a, b);
        away.Strikes.Add(new StrikePicture { Number = 1, TargetKey = struck, Phase = StrikePhase.Transit, Leader = Here });
        StrikeOrder second = AirCommander.Plan(away, navy, Doctrine.UsNavy).OfType<StrikeOrder>().Single();
        Assert.True(second.TargetKey != struck, $"the US Navy's second strike, the first on its way, at the other target ({second.Describe()})");

        BattlePicture paired = Picture(20, new[] { Deck("cv", "US", Here, DeckKind.Carrier, ("usn_p-3c", 4)) });
        paired.Believed = GeoPoint.Offset(Here, 0, 150);
        paired.Aircraft.Add(new AircraftPicture { Key = "s1", Mission = AirMission.Search, HomeTag = "cv", Position = Here });
        paired.Aircraft.Add(new AircraftPicture { Key = "s2", Mission = AirMission.Search, HomeTag = "cv", Position = Here });
        Assert.True(!AirCommander.Plan(paired, new CommanderMemory(), Doctrine.UsNavy).OfType<ScoutOrder>().Any(), "the start's search pair up: no search launched beside it");
        paired.Aircraft.Clear();
        paired.PendingSearches = 2;
        Assert.True(!AirCommander.Plan(paired, new CommanderMemory(), Doctrine.UsNavy).OfType<ScoutOrder>().Any(), "two searches still readying on the deck: none more");
        paired.PendingSearches = 1;
        Assert.True(AirCommander.Plan(paired, new CommanderMemory(), Doctrine.UsNavy).OfType<ScoutOrder>().Count() == 1, "one readying: a second sortie");
    }

    // (The plan: "abort a strike when its target is sunk/lost"; "re-strikes after rearming") A strike on its way whose target is gone from
    // its side's plot is called back and its escorts sent home; one whose track has gone stale past the doctrine's time too. Once over, its
    // target may be struck again only after the doctrine's re-strike time (40 min, the generic one).
    public static void StrikesAreCalledBackAndTheTargetStruckAgainAfterRearming()
    {
        DeckPicture field = Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 20));
        var memory = new CommanderMemory();
        AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 3)), memory);
        BattlePicture lost = Picture(20, new[] { field });
        lost.Strikes.Add(new StrikePicture { Number = 1, TargetKey = "cg", Phase = StrikePhase.Transit, Leader = Here });
        lost.Aircraft.Add(new AircraftPicture { Key = "esc", Mission = AirMission.Escort, Strike = 1, Fighter = true, Position = Here });
        memory.Air.Strikes[1].Escorts = 1;
        IReadOnlyList<CommandOrder> back = AirCommander.Plan(lost, memory);
        Assert.True(back.OfType<StrikeAbortOrder>().Single().Number == 1 && back.OfType<StrikeAbortOrder>().Single().Reason.Contains("gone from its side's plot"),
                    $"its target gone: called back ({Said(back)})");
        Assert.True(back.OfType<EscortOrder>().Single().Home, "its escort home");

        var stale = new CommanderMemory();
        AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 3)), stale);
        BattlePicture old = Picture(40, new[] { field }, Ship("cg", 150, 3, age: 16));
        old.Strikes.Add(new StrikePicture { Number = 1, TargetKey = "cg", Phase = StrikePhase.Transit, Leader = Here });
        Assert.True(AirCommander.Plan(old, stale).OfType<StrikeAbortOrder>().Single().Reason.Contains("16 min stale"), "its track 16 min stale (15 the generic): called back");

        var again = new CommanderMemory();
        AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 3)), again);
        BattlePicture over = Picture(50, new[] { field }, Ship("cg", 150, 3));
        over.Strikes.Add(new StrikePicture { Number = 1, TargetKey = "cg", Phase = StrikePhase.Finished });
        IReadOnlyList<CommandOrder> done = AirCommander.Plan(over, again);
        Assert.True(done.OfType<AirNote>().Any(n => n.Text.Contains("strike 1 on the cg over")) && !done.OfType<StrikeOrder>().Any(), $"over; not struck again at once ({Said(done)})");
        Assert.True(!AirCommander.Plan(Picture(89, new[] { field }, Ship("cg", 150, 3)), again).OfType<StrikeOrder>().Any(), "not within 40 min");
        StrikeOrder restrike = AirCommander.Plan(Picture(90, new[] { field }, Ship("cg", 150, 3)), again).OfType<StrikeOrder>().Single();
        Assert.True(restrike.Number == 2 && restrike.TargetKey == "cg", $"40 min on, its aircraft rearmed: struck again ({restrike.Describe()})");
    }

    // (The plan: "CAP over the fleet on the threat axis ... doctrine (USN outer air battle: CAP far out on the threat axis with E-2C up;
    // Soviet: shorter, Yak-38 limits; PLAN: little)") A carrier with fighters (radius 750 nm): with a surface force known 300 nm off on bearing
    // 270, the US Navy's CAP goes 120 nm out on that bearing, the Soviets' 25, the PLAN's 15; with a raid 100 nm off on bearing 45, 80 nm out
    // towards it (four fifths of the way, not over it); with nothing known, its own stations round it. An unchanged CAP isn't ordered again.
    public static void CapStandsOnTheThreatAxisByDoctrine()
    {
        DeckPicture Carrier(string nation) => Deck("cv", nation, Here, DeckKind.Carrier, ("usn_f-14", 10));
        CapOrder Cap(string nation, params ContactPicture[] contacts) =>
            AirCommander.Plan(Picture(10, new[] { Carrier(nation) }, contacts), new CommanderMemory()).OfType<CapOrder>().Single();
        ContactPicture force = Ship("sag", 300, 3, bearing: 270);
        CapOrder usn = Cap("US", force), soviet = Cap("Soviet", force), plan = Cap("China", force);
        Assert.True(usn.BearingDeg is double b && Math.Abs(b - 270) < 1 && Math.Abs(usn.RadiusNm - 150) < 1e-6, $"the US Navy (package E: the outer air battle's 150): 150 nm out on bearing 270 ({usn.Describe()})");
        Assert.True(Math.Abs(soviet.RadiusNm - 25) < 1e-6 && Math.Abs(plan.RadiusNm - 15) < 1e-6, $"the Soviets 25, the PLAN 15 ({soviet.Describe()} | {plan.Describe()})");
        CapOrder raid = Cap("US", force, Air("raid", 100, 45, fighter: false, striker: true));
        Assert.True(raid.BearingDeg is double r && Math.Abs(r - 45) < 1 && Math.Abs(raid.RadiusNm - 80) < 0.5, $"a raid first: 80 nm towards it ({raid.Describe()})");
        CapOrder quiet = Cap("US");
        Assert.True(quiet.BearingDeg == null && Math.Abs(quiet.RadiusNm - AirCommander.NoThreatCapNm) < 1e-6, $"nothing known: its own rotating stations ({quiet.Describe()})");

        var memory = new CommanderMemory();
        AirCommander.Plan(Picture(10, new[] { Carrier("US") }, force), memory);
        Assert.True(!AirCommander.Plan(Picture(11, new[] { Carrier("US") }, Ship("sag", 298, 3, bearing: 272)), memory).OfType<CapOrder>().Any(), "unchanged: not ordered again");
    }

    // (The plan: "intercepts of identified raids") Two pairs of fighters on CAP and two raids identified within the US Navy's 150 nm: the
    // bomber first, one target a pair; the orders stand at the next look (not told again); the bomber gone, its pair is let go; a raid
    // beyond 150 nm isn't met; a pair the game has engaged on its own is left to it.
    public static void FightersInterceptIdentifiedRaidsStrikersFirst()
    {
        DeckPicture cv = Deck("cv", "US", Here, DeckKind.Carrier, ("usn_f-14", 10));
        BattlePicture Up(double minutes, bool busy, params ContactPicture[] raids)
        {
            BattlePicture picture = Picture(minutes, new[] { cv }, raids);
            foreach (var (key, pair, bearing) in new[] { ("a1", "a", 40.0), ("a2", "a", 40.0), ("b1", "b", 50.0), ("b2", "b", 50.0) })
                picture.Aircraft.Add(new AircraftPicture
                {
                    Key = key, PairKey = pair, Type = "usn_f-14", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Busy = busy && pair == "b",
                    Position = GeoPoint.Offset(Here, bearing, 60),
                });
            return picture;
        }
        ContactPicture bomber = Air("bomber", 120, 45, fighter: false, striker: true), escort = Air("mig", 100, 45, fighter: true);
        var memory = new CommanderMemory();
        List<InterceptOrder> first = AirCommander.Plan(Up(10, false, bomber, escort), memory).OfType<InterceptOrder>().ToList();
        Assert.True(first.Count == 2 && first.Select(o => o.TargetKey).OrderBy(k => k).SequenceEqual(new[] { "bomber", "mig" }) && first.All(o => o.Fresh && o.FighterKeys.Count == 2),
                    $"one raid a pair ({Said(first)})");
        Assert.True(first.First().TargetKey == "bomber", "the bomber taken first");
        List<InterceptOrder> standing = AirCommander.Plan(Up(11, false, bomber, escort), memory).OfType<InterceptOrder>().ToList();
        Assert.True(standing.Count == 2 && standing.All(o => !o.Fresh), "standing orders, not told again");
        IReadOnlyList<CommandOrder> gone = AirCommander.Plan(Up(12, false, escort), memory);
        Assert.True(gone.OfType<InterceptReleaseOrder>().Single().PairKey == first.First().PairKey, $"the bomber gone: its pair let go ({Said(gone)})");

        Assert.True(!AirCommander.Plan(Up(10, false, Air("far", 250, 45, fighter: false, striker: true)), new CommanderMemory()).OfType<InterceptOrder>().Any(), "beyond 220 nm (package E): not met");
        List<InterceptOrder> left = AirCommander.Plan(Up(10, true, bomber, escort), new CommanderMemory()).OfType<InterceptOrder>().ToList();
        Assert.True(left.Count == 1 && left.Single().PairKey == "a", $"the pair the game engaged left to it ({Said(left)})");
    }

    // (The task's doctrine list) The same field, a combatant whose track is 4 min old: the US Navy strikes (a track up to 10 min old), the
    // Soviets wait for a live one (live targeting: a Bear-D's). Three Tu-22Ms ready of the eight wanted (twelve aboard): the US Navy (half needed: 4) and
    // the Soviets (three quarters) both wait, saying so once; (1.0.1 a6share) a wing of only three strikes with them; (1.0.1 salvosize) at
    // an identified ship rated AAW 3 the Soviets want 6 missiles as the US Navy does (at most 2 a point), 3 a point only at one unidentified; at night the PLAN launches nothing, the US Navy only aircraft that see at night.
    public static void TheDoctrinesDifferInTheAir()
    {
        DeckPicture field = Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 12));
        ContactPicture stale = Ship("dd", 150, 4, age: 4);
        Assert.True(AirCommander.Plan(Picture(10, new[] { field }, stale), new CommanderMemory(), Doctrine.UsNavy).OfType<StrikeOrder>().Any(), "the US Navy strikes a track 4 min old");
        Assert.True(!AirCommander.Plan(Picture(10, new[] { field }, stale), new CommanderMemory(), Doctrine.Soviet).OfType<StrikeOrder>().Any(), "the Soviets wait for a live one");

        // ((1.0.1 a6share) Three ready of the twelve aboard: more can be readied, the share rule holds them back.)
        // (A fresh deck each plan: a strike takes its aircraft off the deck's counts.)
        DeckPicture Few() => Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 12)).Also(k => k.Aboard[0].Loadouts.ForEach(l => (l.Ready, l.StrikeReady) = (3, 3)));
        DeckPicture few = Few();
        ContactPicture cg = Ship("cg", 150, 8);
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> waits = AirCommander.Plan(Picture(10, new[] { few }, cg), memory, Doctrine.UsNavy);
        Assert.True(!waits.OfType<StrikeOrder>().Any() && waits.OfType<AirNote>().Single().Text.Contains("3 AntiShip aircraft ready of the 8"), $"the US Navy waits for 4 of 8 ({Said(waits)})");
        Assert.True(!AirCommander.Plan(Picture(11, new[] { few }, cg), memory, Doctrine.UsNavy).OfType<AirNote>().Any(), "said once");
        // ((1.0.1 a6share; the Midway with one A-6) A wing of three in all strikes with all three; not while six more of it are on their
        // way home to arm.)
        DeckPicture three = Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 3));
        IReadOnlyList<CommandOrder> allItHas = AirCommander.Plan(Picture(10, new[] { three }, cg), new CommanderMemory(), Doctrine.UsNavy);
        Assert.True(allItHas.OfType<StrikeOrder>().SingleOrDefault() is StrikeOrder last && last.Strikers == 3 && last.Reason.Contains("all it has"),
                    $"a wing of 3 strikes with all 3 ({Said(allItHas)})");
        BattlePicture comingBack = Picture(10, new[] { three }, cg);
        for (int i = 0; i < 6; i++)
            comingBack.Aircraft.Add(new AircraftPicture { Key = $"up{i}", Type = "wp_tu-22m", HomeTag = "field", Position = Here, Leaving = true });
        IReadOnlyList<CommandOrder> waitsForThem = AirCommander.Plan(comingBack, new CommanderMemory(), Doctrine.UsNavy);
        Assert.True(!waitsForThem.OfType<StrikeOrder>().Any(), $"six more of its wing on their way home: it waits for them ({Said(waitsForThem)})");
        // ((1.0.1 salvosize) At an identified ship the Soviets' 3 missiles a point is capped at 2 (SalvoPlanner.FactorOn): AAW 3 wants 6, the
        // 3 Tu-22Ms ready strike as the US Navy's do. At an unidentified one their 3 a point stands: more than the US Navy's 2.)
        IReadOnlyList<CommandOrder> sovietOnCg = AirCommander.Plan(Picture(10, new[] { Few() }, Ship("cg", 150, 3)), new CommanderMemory(), Doctrine.Soviet);
        Assert.True(sovietOnCg.OfType<StrikeOrder>().SingleOrDefault() is StrikeOrder capped && capped.Needed == 6 && capped.Strikers == 3,
                    $"the Soviets: a ship rated AAW 3 identified wants 6 missiles (9 before), the 3 ready strike ({Said(sovietOnCg)})");
        Assert.True(SalvoPlanner.FactorOn(Ship("cg", 150, null), Doctrine.Soviet.StrikeFactor) == 3 && SalvoPlanner.FactorOn(Ship("cg", 150, 3), Doctrine.Soviet.StrikeFactor) == 2
                    && SalvoPlanner.FactorOn(Ship("cg", 150, null), Doctrine.UsNavy.StrikeFactor) == 2, "unidentified: the Soviets' 3 a point stands");
        Assert.True(AirCommander.Plan(Picture(10, new[] { Few() }, Ship("cg", 150, 3)), new CommanderMemory(), Doctrine.UsNavy).OfType<StrikeOrder>().Single().Strikers == 3,
                    "the US Navy: 3 of the 3 it wants (6 missiles)");

        BattlePicture night = Picture(10, new[] { field }, Ship("cg", 150, 3));
        night.Night = true;
        Assert.True(!AirCommander.Plan(night, new CommanderMemory(), Doctrine.Chinese).OfType<StrikeOrder>().Any(), "the PLAN: no strikes at night");
        Assert.True(AirCommander.Plan(night, new CommanderMemory(), Doctrine.UsNavy).OfType<StrikeOrder>().Any(), "the US Navy: night strikes with aircraft that see at night");
        field.Aboard.Single().Loadouts.ForEach(l => l.Night = false);
        Assert.True(!AirCommander.Plan(night, new CommanderMemory(), Doctrine.UsNavy).OfType<StrikeOrder>().Any(), "none that see at night: no strike");
    }

    // (The plan: "join package B's time-on-target via SalvoPlanner's aircraft hook (missile-armed aircraft = shooters whose lead includes
    // their transit)") A strike of four aircraft with eight missiles on its way, its leader 150 nm from a cruiser rated AAW 6, its run
    // starting at 60 nm: its missiles set the salvo's arrival (its transit at 480 kn, the flight of its missiles); a destroyer 50 nm off
    // the cruiser is timed to arrive with them (fired later), one whose missiles would need longer than the strike is left out; the aircraft
    // put in all they carry, the ships the rest of the 12 needed. A massing doctrine fires with an air strike rather than hold for ships
    // still closing.
    public static void AnAirStrikeOnItsWayJoinsTheSalvosTimeOnTarget()
    {
        ContactPicture cg = Ship("cg", 0, 6);
        GeoPoint west = GeoPoint.Offset(cg.Position, 270, 50);
        UnitPicture Destroyer(string tag, GeoPoint at, double reach, double speed) => new UnitPicture
        {
            Tag = tag, UnitIni = "test", Name = tag, Position = at, CourseDeg = 90, SpeedKn = 15, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(4, 6, 3, 0),
            Role = ContactRole.Combatant,
            Weapons = { new WeaponPicture { Ammo = $"{tag}-ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = reach, Rounds = 8, Full = 8, SpeedKn = speed, Launchers = 8, CycleSeconds = 2 } },
        };
        var group = new GroupPicture { Id = 1, Name = "SAG", Nation = "Generic", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = west };
        group.Units.Add(Destroyer("ddg", west, 65, 540));
        group.Units.Add(Destroyer("slow", GeoPoint.Offset(cg.Position, 180, 280), 300, 300));
        BattlePicture picture = Picture(10, Enumerable.Empty<DeckPicture>(), cg);
        picture.Groups.Add(group);
        picture.Strikes.Add(new StrikePicture
        {
            Number = 1, TargetKey = "cg", Phase = StrikePhase.Transit, Aircraft = 4, Missiles = 8, Leader = GeoPoint.Offset(cg.Position, 0, 150), LeaderSpeedKn = 480,
            LaunchNm = 60, Nation = "Generic", Weapon = new WeaponPicture { Ammo = "asm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 60, SpeedKn = 540 },
        });
        List<SalvoShooter> aircraft = AirCommander.Shooters(picture);
        Assert.True(aircraft.Single().Kind == ShooterKind.Aircraft && aircraft.Single().Tag == "strike:1" && Math.Abs(aircraft.Single().ReadySeconds - (90.0 / 480 * 3600 + 5)) < 1,
                    "the strike a shooter at its launch point, ready once there (90 nm at 480 kn)");
        SalvoOrder salvo = SalvoPlanner.Plan(picture, new CommanderMemory(), null, aircraft).OfType<SalvoOrder>().Single();
        SalvoShot air = salvo.Shots.Single(s => s.Kind == ShooterKind.Aircraft), ship = salvo.Shots.Single(s => s.ShooterTag == "ddg");
        Assert.True(air.Rounds == 8 && ship.Rounds == 4 && salvo.Rounds == 12 && salvo.Shots.All(s => s.ShooterTag != "slow"),
                    $"8 from the aircraft, 4 from the destroyer, the slow one left out ({salvo.Describe()})");
        Assert.True(Math.Abs(air.LaunchAtMinutes - 10) < 1e-9 && ship.LaunchAtMinutes > 15 && Math.Abs(ship.MidArrivalMinutes - ship.JitterSeconds / 60 - salvo.ArrivalMinutes) < 0.05
                    && Math.Abs(air.MidArrivalMinutes - salvo.ArrivalMinutes) < 0.05, $"the destroyer fires later, both arriving together ({salvo.Describe()})");
        double expected = 10 + (90.0 / 480 * 3600 + 5 + 2 + SalvoPlanner.Flight(aircraft.Single().Weapons.Single(), 60) + SalvoPlanner.Ripple(aircraft.Single().Weapons.Single(), 8) / 2) / 60;
        Assert.True(Math.Abs(salvo.ArrivalMinutes - expected) < 0.05, $"the arrival the strike's ({salvo.ArrivalMinutes:0.00} vs {expected:0.00})");

        var closing = new CommanderMemory();
        closing.Of(1).Posture = Posture.Close;
        closing.Of(1).TargetKey = "cg";
        BattlePicture soviet = Picture(10, Enumerable.Empty<DeckPicture>(), cg);
        var far = new GroupPicture { Id = 1, Name = "SAG", Nation = "Soviet", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = west };
        far.Units.Add(Destroyer("ddg", GeoPoint.Offset(cg.Position, 270, 70), 65, 540));
        soviet.Groups.Add(far);
        soviet.Strikes.AddRange(picture.Strikes);
        IReadOnlyList<CommandOrder> without = SalvoPlanner.Plan(soviet, closing, Doctrine.Soviet);
        Assert.True(!without.OfType<SalvoOrder>().Any() && without.OfType<SalvoNote>().Single().Text.Contains("holds its fire"),
                    $"without the strike: it holds for the destroyer closing ({Said(without)})");
        var withAir = new CommanderMemory();
        withAir.Of(1).Posture = Posture.Close;
        withAir.Of(1).TargetKey = "cg";
        IReadOnlyList<CommandOrder> fired = SalvoPlanner.Plan(soviet, withAir, Doctrine.Soviet, AirCommander.Shooters(soviet));
        Assert.True(fired.OfType<SalvoOrder>().Single().Shots.Single().Kind == ShooterKind.Aircraft && !fired.OfType<SalvoNote>().Any(n => n.Text.Contains("holds its fire")),
                    $"the Soviets fire with the strike, no hold for the destroyer still closing ({Said(fired)})");
    }

    // (A strike stuck forming up) The game's AssembleAndDepart waits for every launch it counted and gives
    // up only once every deck is gone: a strike not on its way after its loadout's ready-up (30 min for the Tu-22M's AntiShip) and then 20 min
    // without a launch is called back. With no launch at all: left 49 min after its order, called back at 51. A big strike still launching
    // one aircraft after another (an aircraft more up, a launch fewer to come) is left: called back only 20 min after its last launch. One
    // on its way: left.
    public static void AStrikeThatCantFormUpIsCalledBack()
    {
        DeckPicture field = Deck("field", "Generic", Here, DeckKind.Airfield, ("wp_tu-22m", 20));
        BattlePicture At(double minutes, StrikePhase phase, int up = 0, int toLaunch = 0)
        {
            BattlePicture picture = Picture(minutes, new[] { field }, Ship("cg", 150, 3));
            picture.Strikes.Add(new StrikePicture { Number = 1, TargetKey = "cg", Phase = phase, Leader = Here, Aircraft = up, ToLaunch = toLaunch });
            return picture;
        }
        var memory = new CommanderMemory();
        AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 3)), memory);
        Assert.True(Math.Abs(memory.Air.Strikes[1].ReadyUpMinutes - 30) < 1e-9, "its loadout's ready-up kept: 30 min");
        Assert.True(!AirCommander.Plan(At(59, StrikePhase.Preparing), memory).OfType<StrikeAbortOrder>().Any(), "49 min after its order, no launch: left");
        StrikeAbortOrder late = AirCommander.Plan(At(61, StrikePhase.Preparing), memory).OfType<StrikeAbortOrder>().Single();
        Assert.True(late.Reason.Contains("not on its way 51 min after its order, no launch for 21 min"), $"51 min, no launch: called back ({late.Describe()})");

        var big = new CommanderMemory();
        AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 3)), big);
        Assert.True(!AirCommander.Plan(At(40, StrikePhase.Launching, up: 0, toLaunch: 12), big).OfType<StrikeAbortOrder>().Any(), "launching");
        Assert.True(!AirCommander.Plan(At(55, StrikePhase.Assembling, up: 4, toLaunch: 8), big).OfType<StrikeAbortOrder>().Any(), "four up, eight to come");
        Assert.True(!AirCommander.Plan(At(70, StrikePhase.Assembling, up: 9, toLaunch: 3), big).OfType<StrikeAbortOrder>().Any(), "nine up, 60 min after its order: left");
        Assert.True(!AirCommander.Plan(At(89, StrikePhase.Assembling, up: 9, toLaunch: 3), big).OfType<StrikeAbortOrder>().Any(), "19 min since its last launch: left");
        StrikeAbortOrder stuck = AirCommander.Plan(At(91, StrikePhase.Assembling, up: 9, toLaunch: 3), big).OfType<StrikeAbortOrder>().Single();
        Assert.True(stuck.Reason.Contains("no launch for 21 min"), $"21 min since its last launch (its last three never coming): called back ({stuck.Describe()})");

        var away = new CommanderMemory();
        AirCommander.Plan(Picture(10, new[] { field }, Ship("cg", 150, 3)), away);
        Assert.True(!AirCommander.Plan(At(61, StrikePhase.Transit), away).OfType<StrikeAbortOrder>().Any(), "on its way: left");
    }

    // (CAP inside the enemy's SAM cover; the game's own CalculateThreatBearing kept it short of the threat's
    // air defence ring) A Kirov identified 150 nm west (its SAMs reaching 65 nm): the US Navy's CAP stands 75 nm out, 10 nm outside them,
    // not 120; a surface contact not identified 100 nm off counts as the unknown stand-in's SAMs (25 nm): 65; one whose SAMs reach the fleet
    // leaves no room: a close-in CAP over it; a SAM ship 90 deg off the CAP's bearing doesn't hold back a CAP sent at a raid.
    public static void CapStaysOutsideTheEnemysAirDefence()
    {
        DeckPicture Carrier() => Deck("cv", "US", Here, DeckKind.Carrier, ("usn_f-14", 10));
        CapOrder Cap(params ContactPicture[] contacts) => AirCommander.Plan(Picture(10, new[] { Carrier() }, contacts), new CommanderMemory()).OfType<CapOrder>().Single();
        ContactPicture Kirov(double nm, double bearing)
        {
            ContactPicture kirov = Ship("kirov", nm, 5, bearing: bearing);
            kirov.AawReachNm = 65;
            return kirov;
        }
        CapOrder far = Cap(Kirov(150, 270));
        Assert.True(Math.Abs(far.RadiusNm - 75) < 1e-6 && far.BearingDeg is double b && Math.Abs(b - 270) < 1 && far.Reason.Contains("outside the kirov's air defence"),
                    $"75 nm: 10 outside the Kirov's 65 ({far.Describe()})");
        CapOrder unknown = Cap(Ship("sc", 100, null, bearing: 270));
        Assert.True(Math.Abs(unknown.RadiusNm - 65) < 1e-6, $"unidentified: the stand-in's 25 nm SAMs, 65 ({unknown.Describe()})");
        CapOrder close = Cap(Kirov(40, 270));
        Assert.True(Math.Abs(close.RadiusNm - AirCommander.LeastCapNm) < 1e-6 && close.Reason.Contains("close in over the fleet"), $"no room: close in ({close.Describe()})");
        CapOrder raid = Cap(Kirov(150, 0), Air("raid", 100, 90, fighter: false, striker: true));
        Assert.True(raid.BearingDeg is double r && Math.Abs(r - 90) < 1 && Math.Abs(raid.RadiusNm - 80) < 0.5, $"the Kirov 90 deg off the raid's bearing: not in the way ({raid.Describe()})");
    }

    // Escorts go no nearer the target than the SAMs of its force as their side knows them, and 10 nm:
    // a carrier identified, its class's SAMs reaching 50 nm: 10 nm ahead of the strike while it is far, held 60 nm off once it is nearer
    // than 70; at night only fighters that see air targets at night escort; a campaign flight up (a raid's escort) is never one of the
    // commander's intercepts.
    public static void EscortsHoldOutsideTheRunAndCampaignFlightsAreLeftAlone()
    {
        DeckPicture cv = Deck("cv", "US", Here, DeckKind.Carrier, ("wp_tu-16", 12), ("usn_f-14", 10));
        ContactPicture kuz = Ship("kuz", 200, 4, ContactRole.Carrier, carrierFighters: 16);
        kuz.AawReachNm = 50;
        var memory = new CommanderMemory();
        StrikeOrder strike = AirCommander.Plan(Picture(10, new[] { cv }, kuz), memory).OfType<StrikeOrder>().Single();
        Assert.True(strike.Escorts.Sum(e => e.Count) == 2, "two escorts");
        BattlePicture Flying(double minutes, double leaderNm)
        {
            BattlePicture picture = Picture(minutes, new[] { cv }, kuz);
            picture.Strikes.Add(new StrikePicture { Number = 1, TargetKey = "kuz", Phase = StrikePhase.Transit, Leader = GeoPoint.Offset(kuz.Position, 270, leaderNm) });
            picture.Aircraft.Add(new AircraftPicture { Key = "e1", Mission = AirMission.Escort, Strike = 1, Fighter = true, Position = Here, HomeTag = "cv" });
            return picture;
        }
        EscortOrder ahead = AirCommander.Plan(Flying(20, 150), memory).OfType<EscortOrder>().Single();
        Assert.True(Math.Abs(GeoPoint.DistanceNm(kuz.Position, ahead.To) - 140) < 0.5, $"10 nm ahead of the strike 150 nm out ({ahead.Describe()})");
        EscortOrder held = AirCommander.Plan(Flying(21, 65), memory).OfType<EscortOrder>().Single();
        Assert.True(Math.Abs(GeoPoint.DistanceNm(kuz.Position, held.To) - 60) < 0.5 && held.Reason.Contains("outside its force's air defence"), $"held 60 nm off, outside the carrier's 50 nm SAMs ({held.Describe()})");

        BattlePicture night = Picture(10, new[] { cv }, kuz);
        night.Night = true;
        cv.Aboard.Single(a => a.Type == "usn_f-14").Loadouts.ForEach(l => l.NightAir = false);
        StrikeOrder dark = AirCommander.Plan(night, new CommanderMemory()).OfType<StrikeOrder>().Single();
        Assert.True(dark.Escorts.Count == 0, $"at night no escort that can't see air targets ({dark.Describe()})");

        BattlePicture raid = Picture(10, new[] { Deck("cv", "US", Here, DeckKind.Carrier, ("usn_f-14", 10)) }, Air("bomber", 100, 45, fighter: false, striker: true));
        raid.Aircraft.Add(new AircraftPicture { Key = "raid-f4", PairKey = "raid-f4", HomeTag = "cv", Mission = AirMission.Other, Fighter = true, Campaign = true, Position = Here });
        Assert.True(!AirCommander.Plan(raid, new CommanderMemory()).OfType<InterceptOrder>().Any(), "a campaign flight is never sent on an intercept");
    }
}
