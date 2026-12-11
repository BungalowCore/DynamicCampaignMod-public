using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;

// (Bombers circled and never fired) A campaign raid at its point: radars on as it arrives, then after
// RaidWatch.FireAfterMinutes its missiles at the datum of a ship track its own side holds, no older than the doctrine allows and within the missile's reach;
// nothing to fire at by RaidWatch.GiveUpMinutes, home with its weapons. A raid on a base fires at the base. (The game's half, the missiles leaving the rails, shows
// only in game: in-game checks.)
internal static class BattleRaidTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static RaidPicture Raid(int missiles = 12, bool loitering = true, GeoPoint? waypoint = null, GeoPoint? atBase = null, bool busy = false, bool leaving = false)
    {
        var raid = new RaidPicture
        {
            Key = "raid", Name = "Backfire 1", Leader = Here, Waypoint = waypoint, Loitering = loitering, Base = atBase, Busy = busy, Leaving = leaving, Missiles = missiles,
            Missile = missiles > 0 ? new WeaponPicture { Ammo = "as-4", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 150, MinRangeNm = 30, SpeedKn = 1800, Rounds = missiles } : null,
        };
        raid.RadarsOff.Add(("b1", "tu-22m"));
        raid.RadarsOff.Add(("b2", "tu-22m"));
        return raid;
    }

    private static ContactPicture Ship(string key, double nm, double age = 0, bool classified = false) => new ContactPicture
    {
        Key = key, Name = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, nm), AgeMinutes = age, Classified = classified, CourseDeg = 0, SpeedKn = 0,
    };

    private static List<CommandOrder> Look(CommanderMemory memory, double minutes, RaidPicture raid, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Raids.Add(raid);
        picture.Contacts.AddRange(contacts);
        var orders = new List<CommandOrder>();
        RaidWatch.Look(picture, Doctrine.UsNavy, memory.Air, orders);
        return orders;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    // Silent on the way in; at its point the radars of those that have one come on, once.
    public static void ItsRadarComesOnAtItsPointOnce()
    {
        var memory = new CommanderMemory();
        List<CommandOrder> orders = Look(memory, 5, Raid(loitering: false, waypoint: GeoPoint.Offset(Here, 0, 100)));
        Assert.True(orders.Count == 0, $"on its way: silent ({Said(orders)})");
        orders = Look(memory, 10, Raid());
        Assert.True(orders.OfType<ScoutRadarOrder>().Select(o => o.Key).OrderBy(k => k).SequenceEqual(new[] { "b1", "b2" }) && orders.OfType<ScoutRadarOrder>().All(o => o.On),
            $"at its point, radars on ({Said(orders)})");
        orders = Look(memory, 11, Raid());
        Assert.True(!orders.OfType<ScoutRadarOrder>().Any(), $"once ({Said(orders)})");
        // Within RaidWatch.ArrivedNm of its point counts, even before the game has it loitering.
        var near = new CommanderMemory();
        orders = Look(near, 10, Raid(loitering: false, waypoint: GeoPoint.Offset(Here, 0, RaidWatch.ArrivedNm - 1)));
        Assert.True(orders.OfType<ScoutRadarOrder>().Any(), $"close enough to its point ({Said(orders)})");
    }

    // On station RaidWatch.FireAfterMinutes, it fires at the track's datum, once, and goes home RaidWatch.HomeAfterShotMinutes later.
    public static void ItFiresAtADatumAfterItsWaitThenGoesHome()
    {
        var memory = new CommanderMemory();
        ContactPicture ship = Ship("kitty hawk", 100, age: 4);
        Look(memory, 10, Raid(), ship);
        Assert.True(!Look(memory, 14.9, Raid(), ship).OfType<RaidDatumOrder>().Any(), "not before its wait");
        RaidDatumOrder shot = Look(memory, 15, Raid(), ship).OfType<RaidDatumOrder>().SingleOrDefault();
        Assert.True(shot != null && shot.RaidKey == "raid" && shot.Ammo == "as-4" && GeoPoint.DistanceNm(shot.Aim, ship.Position) < 0.1, $"at the datum ({shot?.Describe()})");
        Assert.True(!Look(memory, 16, Raid(), ship).OfType<RaidDatumOrder>().Any(), "once");
        Assert.True(!Look(memory, 17.9, Raid(), ship).OfType<RaidHomeOrder>().Any(), "its missiles have time to go");
        Assert.True(Look(memory, 18, Raid(), ship).OfType<RaidHomeOrder>().Count() == 1, "then home");
        Assert.True(Look(memory, 19, Raid(), ship).Count == 0, "and done");
    }

    // A moving track is led along its course to the missiles' arrival, as a carrier strike's datum is.
    public static void AMovingTrackIsLed()
    {
        var memory = new CommanderMemory();
        ContactPicture ship = Ship("moving", 100, age: 5);
        ship.CourseDeg = 0;
        ship.SpeedKn = 30;
        Look(memory, 10, Raid(), ship);
        RaidDatumOrder shot = Look(memory, 15, Raid(), ship).OfType<RaidDatumOrder>().Single();
        Assert.True(GeoPoint.DistanceNm(shot.Aim, ship.Position) > 2, $"led ahead of its last position ({GeoPoint.DistanceNm(shot.Aim, ship.Position):0.0} nm)");
    }

    // The nearest track its missile reaches; older than the doctrine allows (the US Navy's 30 min) or out of its reach, none.
    public static void OnlyAFreshTrackWithinItsReachIsFiredAt()
    {
        var memory = new CommanderMemory();
        ContactPicture stale = Ship("stale", 90, age: 31), far = Ship("far", 200), near = Ship("near", 10), good = Ship("good", 120, age: 30), next = Ship("next", 140);
        Look(memory, 10, Raid(), stale, far, near, good, next);
        RaidDatumOrder shot = Look(memory, 15, Raid(), stale, far, near, good, next).OfType<RaidDatumOrder>().Single();
        Assert.True(shot.TargetName == "good", $"the nearest in reach and fresh enough ({shot.Describe()})");

        memory = new CommanderMemory();
        Look(memory, 10, Raid(), stale, far, near);
        List<CommandOrder> orders = Look(memory, 24.9, Raid(), stale, far, near);
        Assert.True(orders.Count == 0, $"nothing to fire at, still waiting ({Said(orders)})");
        orders = Look(memory, 25, Raid(), stale, far, near);
        Assert.True(orders.Count == 1 && orders[0] is RaidHomeOrder, $"home after {RaidWatch.GiveUpMinutes:0} min ({Said(orders)})");
    }

    // ((A picket on the threat axis soaked a whole regiment) Its target by the doctrine's priority as its ships choose (a carrier
    // over a nearer unknown picket), the group it was sent at first, and as many missiles as the ships' salvo on that track would be (SalvoPlanner.SalvoSize), the
    // rest kept.
    public static void ARaidPicksByPriorityItsOwnTargetFirstAndSizesItsSalvo()
    {
        ContactPicture picket = Ship("picket", 60), carrier = Ship("carrier", 110), escort = Ship("escort", 130);
        carrier.Identified = carrier.Classified = true;
        carrier.Role = ContactRole.Carrier;
        carrier.Rating = new DynamicCampaignMod.Core.Sim.AutoResolve.Rating(2, 8, 2, 0);
        escort.Identified = escort.Classified = true;
        escort.Role = ContactRole.Combatant;
        escort.Rating = new DynamicCampaignMod.Core.Sim.AutoResolve.Rating(4, 6, 3, 0);

        var memory = new CommanderMemory();
        Look(memory, 10, Raid(missiles: 40), picket, carrier, escort);
        RaidDatumOrder shot = Look(memory, 15, Raid(missiles: 40), picket, carrier, escort).OfType<RaidDatumOrder>().Single();
        Assert.True(shot.TargetName == "carrier", $"the carrier by its doctrine's priority, not the nearer picket ({shot.Describe()})");
        var picture = new BattlePicture { SideId = "red", Minutes = 15 };
        picture.Contacts.AddRange(new[] { picket, carrier, escort });
        int size = SalvoPlanner.SalvoSize(picture, Doctrine.UsNavy, carrier, poorTrackAllowed: true);
        Assert.True(size < 40 && shot.Rounds == size, $"sized as its ships' salvo on it ({shot.Rounds} of 40, the ships' {size})");

        memory = new CommanderMemory();
        RaidPicture sent = Raid(missiles: 40);
        sent.TargetKeys.Add("escort");
        Look(memory, 10, sent, picket, carrier, escort);
        shot = Look(memory, 15, sent, picket, carrier, escort).OfType<RaidDatumOrder>().Single();
        Assert.True(shot.TargetName == "escort", $"the group it was sent at first ({shot.Describe()})");

        // Fewer aboard than the salvo: all it has.
        memory = new CommanderMemory();
        Look(memory, 10, Raid(missiles: 2), carrier);
        shot = Look(memory, 15, Raid(missiles: 2), carrier).OfType<RaidDatumOrder>().Single();
        Assert.True(shot.Rounds == System.Math.Min(2, size), $"no more than it has ({shot.Rounds})");
    }

    // A raid with bombs or rockets has no datum to fire at: it waits, then home.
    public static void ABomberWithNoMissileGoesHomeAfterItsLimit()
    {
        var memory = new CommanderMemory();
        ContactPicture ship = Ship("kitty hawk", 5);
        Look(memory, 10, Raid(missiles: 0), ship);
        Assert.True(Look(memory, 24.9, Raid(missiles: 0), ship).Count == 0, "still waiting");
        Assert.True(Look(memory, 25, Raid(missiles: 0), ship).OfType<RaidHomeOrder>().Count() == 1, "home");
    }

    // A raid on a base fires at the base itself, no track needed, from within its missile's reach; beyond it, home at its limit.
    public static void ABaseRaidFiresAtItsBase()
    {
        var memory = new CommanderMemory();
        GeoPoint field = GeoPoint.Offset(Here, 45, 120);
        Look(memory, 10, Raid(atBase: field));
        RaidDatumOrder shot = Look(memory, 15, Raid(atBase: field)).OfType<RaidDatumOrder>().SingleOrDefault();
        Assert.True(shot != null && GeoPoint.DistanceNm(shot.Aim, field) < 0.1, $"at its base ({shot?.Describe()})");

        memory = new CommanderMemory();
        GeoPoint beyond = GeoPoint.Offset(Here, 45, 400);
        Look(memory, 10, Raid(atBase: beyond));
        Assert.True(!Look(memory, 15, Raid(atBase: beyond)).OfType<RaidDatumOrder>().Any(), "out of reach, no shot");
        Assert.True(Look(memory, 25, Raid(atBase: beyond)).OfType<RaidHomeOrder>().Count() == 1, "home at its limit");
    }

    // One the game has engaged on something of its own is left to it; one going home too.
    public static void ABusyOrLeavingRaidIsLeftAlone()
    {
        var memory = new CommanderMemory();
        ContactPicture ship = Ship("kitty hawk", 100);
        Look(memory, 10, Raid(), ship);
        Assert.True(Look(memory, 15, Raid(busy: true), ship).Count == 0 && Look(memory, 30, Raid(busy: true), ship).Count == 0, "the game is firing");
        Assert.True(Look(memory, 31, Raid(), ship).OfType<RaidDatumOrder>().Any(), "once it isn't");

        memory = new CommanderMemory();
        Assert.True(Look(memory, 10, Raid(leaving: true), ship).Count == 0 && Look(memory, 40, Raid(leaving: true), ship).Count == 0, "going home already");
    }

    // Through the air commander's plan.
    public static void TheAirCommanderRunsIt()
    {
        var memory = new CommanderMemory();
        var picture = new BattlePicture { SideId = "red", Minutes = 10 };
        picture.Raids.Add(Raid());
        picture.Contacts.Add(Ship("kitty hawk", 100));
        Assert.True(AirCommander.Plan(picture, memory, Doctrine.Soviet).OfType<ScoutRadarOrder>().Any(), "radars on at its point");
        picture = new BattlePicture { SideId = "red", Minutes = 15 };
        picture.Raids.Add(Raid());
        picture.Contacts.Add(Ship("kitty hawk", 100));
        Assert.True(AirCommander.Plan(picture, memory, Doctrine.Soviet).OfType<RaidDatumOrder>().Any(), "and its shot");
    }

    // A side with raids and nothing else, no deck, no strike, no scout, is the very case reported, and BattleSession.PlanAirOps returned before its
    // plan for such a side. The game can't run here, so this reads the guard. And its doctrine is the raid's nation's, not the generic one a side with no group or deck gets.
    public static void ASideWithOnlyARaidIsStillPlanned()
    {
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game", "Battle", "BattleSession.AirOps.cs"));
        int guard = source.IndexOf("picture.Decks.Count == 0 && picture.Strikes.Count == 0", StringComparison.Ordinal);
        Assert.True(guard > 0 && source.Substring(guard, source.IndexOf('\n', guard) - guard).Contains("picture.Raids.Count == 0"), "the early return leaves a side with raids to its plan");
        string commander = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game", "Battle", "BattleSession.Commander.cs"));
        int sides = commander.IndexOf("IEnumerable<string> airSides", StringComparison.Ordinal);
        Assert.True(sides > 0 && commander.Substring(sides, commander.IndexOf(": Enumerable.Empty<string>()", sides, StringComparison.Ordinal) - sides).Contains("\"AntiShip\""), "a side with only a raid gets a look at all");
        var picture = new BattlePicture { SideId = "red", Minutes = 10 };
        RaidPicture raid = Raid();
        raid.Nation = "Soviet";
        picture.Raids.Add(raid);
        Assert.True(AirCommander.SideDoctrine(picture).Name == Doctrine.Soviet.Name, $"the raid's own doctrine ({AirCommander.SideDoctrine(picture).Name})");
    }

    // Its missile: for ships the anti-ship one it carries most of, for a base one for targets ashore; bombs and air-to-air missiles are none.
    public static void TheRaidsMissileIsTheOneForItsTarget()
    {
        var catalog = new FixedCatalog();
        WeaponPicture missile = RaidWatch.MissileOf(catalog, new Dictionary<string, int> { ["asm"] = 8, ["aam"] = 12, ["bomb"] = 20 }, atBase: false);
        Assert.True(missile?.Ammo == "asm" && missile.Rounds == 8 && missile.RangeNm == 60, $"the anti-ship missile ({missile?.Ammo})");
        Assert.True(RaidWatch.MissileOf(catalog, new Dictionary<string, int> { ["bomb"] = 20, ["aam"] = 2 }, atBase: false) == null, "no missile for ships");
        Assert.True(RaidWatch.MissileOf(catalog, new Dictionary<string, int> { ["tlam"] = 4 }, atBase: false) == null, "a land-attack missile can't fire at ships");
        Assert.True(RaidWatch.MissileOf(catalog, new Dictionary<string, int> { ["tlam"] = 4, ["asm"] = 2 }, atBase: true)?.Ammo == "tlam", "for a base, the one for targets ashore");
        Assert.True(RaidWatch.MissileOf(catalog, new Dictionary<string, int> { ["harm"] = 4 }, atBase: false) == null, "an anti-radiation missile is the SEAD's");
    }
}
