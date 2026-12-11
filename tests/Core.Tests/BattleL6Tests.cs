using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.25, Battle AI package L6: "Your Soviet SAG vs a US carrier group", swapped sides) Strike 1 reckoned at its launch
// point 6 min after it set off, there 20 min later (the game's flank dogleg: AirStrike.BuildTransitionRoute), its salvo's time on target and
// its jammers off with it; the SSN that held its missiles for strike 1, left out of its salvo and never firing, the log silent on why.
internal static class BattleL6Tests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    // (`aaw` 16: the Kirov's as the sixth test's salvo had it, 32 missiles to swamp it.)
    private static ContactPicture Ship(string key, GeoPoint at, int aaw = 4) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = at, Classified = true, Identified = true, Role = ContactRole.Combatant, Name = key,
            Rating = new AutoResolve.Rating(aaw, 6, 3, 0), AawReachNm = 50, ReachNm = 65, CourseDeg = 0, SpeedKn = 0,
        };

    private static UnitPicture Ssn(string tag, GeoPoint at, double delaySeconds)
    {
        var boat = new UnitPicture
        {
            Tag = tag, Name = tag, UnitIni = "sub", Nation = "US", Position = at, CourseDeg = 0, SpeedKn = 5, MaxSpeedKn = 32, Rating = new AutoResolve.Rating(0, 4, 4, 0),
            Role = ContactRole.Combatant, Intent = BattleIntent.Attack, PlanHold = at, MayFire = true,
        };
        boat.Weapons.Add(new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 20, Full = 20 });
        boat.Weapons.Add(new WeaponPicture
        {
            Ammo = "ugm-84", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 4, Full = 4, SpeedKn = 500, Launchers = 4, Loaded = 4,
            CycleSeconds = 5, ReloadSeconds = 60, DelaySeconds = delaySeconds,
        });
        return boat;
    }

    private static StrikePicture Strike(string target, GeoPoint leader, StrikePhase phase = StrikePhase.Transit, List<GeoPoint> route = null) => new StrikePicture
    {
        Number = 1, TargetKey = target, Phase = phase, Aircraft = 6, Missiles = 24, Leader = leader, LeaderSpeedKn = 420, LaunchNm = 65, Nation = "US", Route = route,
        Weapon = new WeaponPicture { Ammo = "agm-84c", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, SpeedKn = 540 },
    };

    // The game's transition route (the game's AirStrike.BuildTransitionRoute, 0.8.6, `_useSimpleRoute`): its end `endNm` + 1 off the target on
    // its deck's bearing of it turned by the strike's offset (Launch: +90 or -90 nine times in ten); its start where the leader's way meets
    // the line through that end at the target, projected along it (num5 = the way to the end times the cosine between them).
    private static List<GeoPoint> GameRoute(GeoPoint leader, GeoPoint deck, GeoPoint target, double offsetDeg, double endNm)
    {
        GeoPoint end = GeoPoint.Offset(target, GeoPoint.BearingDeg(deck, target) + offsetDeg, endNm + 1);
        double inbound = GeoPoint.BearingDeg(end, target), toEnd = GeoPoint.DistanceNm(leader, end);
        double between = ((GeoPoint.BearingDeg(leader, end) - inbound) % 360 + 540) % 360 - 180;
        double along = toEnd * Math.Cos(between * Math.PI / 180);
        GeoPoint start = GeoPoint.Offset(leader, along >= 0 ? inbound : inbound + 180, Math.Abs(along));
        return new List<GeoPoint> { start, end };
    }

    // 1. (Strike 1: "29 min ... at 29.4 min (62 nm), all arriving at 42.7 min", its run begun at 49) A strike on its way is reckoned along
    // its route to where it first comes within its run's range, not straight in: the deck 110 nm south of the Kirov, the strike formed up
    // 10 nm east of it and on the game's +90 flank route, about 176 nm to fly where a straight line gives 45; its launch point on the Kirov's
    // east, at its run's range. With no route read: straight in, as before. A leg passing through the range: its launch point where it
    // enters it.
    public static void AStrikeIsReckonedAlongItsRoute()
    {
        GeoPoint kirov = GeoPoint.Offset(Here, 0, 100), deck = GeoPoint.Offset(kirov, 180, 110), formed = GeoPoint.Offset(deck, 90, 10);
        List<GeoPoint> route = GameRoute(formed, deck, kirov, 90, 65);
        var (flown, launch) = AirCommander.ToLaunch(Strike("kirov", formed, route: route), kirov);
        double straight = GeoPoint.DistanceNm(formed, kirov) - 65;
        Assert.True(flown > 3 * straight && flown > 160 && flown < 185, $"along the flank route: {flown:0} nm (straight in {straight:0})");
        double bearing = GeoPoint.BearingDeg(kirov, launch);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(launch, kirov) - 65) < 0.5 && bearing > 75 && bearing < 105,
                    $"its launch point at its run's range on the Kirov's east ({GeoPoint.DistanceNm(launch, kirov):0.0} nm, bearing {bearing:000})");
        var (direct, _) = AirCommander.ToLaunch(Strike("kirov", formed), kirov);
        Assert.True(Math.Abs(direct - straight) < 0.5, $"no route read: straight in ({direct:0.0} nm, {straight:0.0})");
        Assert.True(Math.Abs(AirCommander.EtaSeconds(Strike("kirov", formed, route: route), kirov) - (flown / 420 * 3600 + AirCommander.MissileAttackTickSeconds / 2)) < 1,
                    "its ETA along the route at its leader's speed");

        // (A leg that cuts through the range: launched where it enters, not at the leg's end beyond.)
        GeoPoint west = GeoPoint.Offset(kirov, 270, 100), across = GeoPoint.Offset(kirov, 90, 100);
        var (cut, entry) = AirCommander.ToLaunch(Strike("kirov", west, route: new List<GeoPoint> { across }), kirov);
        Assert.True(Math.Abs(cut - 35) < 0.5 && Math.Abs(GeoPoint.DistanceNm(entry, kirov) - 65) < 0.5, $"a leg through the range: in at 35 nm ({cut:0.0})");
        Assert.True(AirCommander.ToLaunch(Strike("kirov", GeoPoint.Offset(kirov, 180, 60), route: route), kirov).Nm == 0, "within its run's range: there");

        // (The salvo's shooter: ready when it gets there along the route, its launch point on the route.)
        var picture = new BattlePicture { SideId = "blue", Minutes = 29 };
        picture.Contacts.Add(Ship("kirov", kirov));
        picture.Strikes.Add(Strike("kirov", formed, route: route));
        SalvoShooter shooter = AirCommander.Shooters(picture).Single();
        Assert.True(shooter.ReadySeconds / 60 > 20 && GeoPoint.DistanceNm(shooter.Position, launch) < 0.5,
                    $"the strike as a shooter: {shooter.ReadySeconds / 60:0.0} min to its launch point on the flank");
    }

    // 2. (The SSN "holds its missiles on the Kirov-class for strike 1" at 1 min; the strike's salvo at 29 min without it; never fired) A boat
    // that held its missiles for a strike joins the strike's salvo once it is on its way: in time when it can, else at once, late; without
    // the hold it has no part in a salvo it can't make (as before). Not safe to fire by the game's own test: left out, the log saying why.
    // Either way it is let go, free for its own salvos.
    public static void ABoatThatHeldForAStrikeJoinsItsSalvoOrSaysWhyNot()
    {
        GeoPoint kirov = GeoPoint.Offset(Here, 0, 100), la = GeoPoint.Offset(kirov, 190, 50);
        BattlePicture Up(double minutes, StrikePhase phase, bool mayFire = true, int aaw = 16)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Contacts.Add(Ship("kirov", kirov, aaw));
            UnitPicture boat = Ssn("la", la, delaySeconds: 600);
            (boat.MayFire, boat.MayFireWhy) = (mayFire, mayFire ? null : "an enemy 9.5 nm off (the game's 15 nm)");
            picture.Submarines.Add(boat);
            // (At its run's range: it fires at once, its missiles there in 8 min; the boat's take 10 min to rise and 6 to fly.)
            picture.Strikes.Add(Strike("kirov", GeoPoint.Offset(kirov, 180, 64), phase));
            return picture;
        }
        CommanderMemory Readying() =>
            new CommanderMemory { Air = { Strikes = { [1] = new StrikeMemory { Number = 1, TargetKey = "kirov", TargetName = "kirov", Missile = true, Since = 1, ReadyUpMinutes = 30, Seen = true } } } };
        IReadOnlyList<CommandOrder> Look(BattlePicture picture, CommanderMemory memory) => SalvoPlanner.Plan(picture, memory, Doctrine.UsNavy, AirCommander.Shooters(picture));

        CommanderMemory unheld = Readying();
        IReadOnlyList<CommandOrder> without = Look(Up(29, StrikePhase.Transit), unheld);
        Assert.True(without.OfType<SalvoOrder>().Single().Shots.All(s => s.ShooterTag == "strike:1"), $"never held: no part in a salvo it can't make ({Said(without)})");

        CommanderMemory memory = Readying();
        IReadOnlyList<CommandOrder> held = Look(Up(10, StrikePhase.Preparing), memory);
        Assert.True(held.OfType<SalvoNote>().Any(n => n.Text.Contains("for strike 1")) && memory.Air.BoatsHeld.ContainsKey("la"), $"held while the strike readies ({Said(held)})");
        IReadOnlyList<CommandOrder> joined = Look(Up(29, StrikePhase.Transit), memory);
        SalvoOrder salvo = joined.OfType<SalvoOrder>().Single();
        SalvoShot boatShot = salvo.Shots.SingleOrDefault(s => s.ShooterTag == "la");
        Assert.True(boatShot != null && Math.Abs(boatShot.LaunchAtMinutes - 29) < 1e-6 && salvo.Reason.Contains("la") && salvo.Reason.Contains("behind it"),
                    $"held for it: in its salvo, firing at once, late ({Said(joined)})");
        Assert.True(memory.Air.BoatsHeld.Count == 0, "let go once the salvo is planned");

        CommanderMemory unsafeMemory = Readying();
        Look(Up(10, StrikePhase.Preparing), unsafeMemory);
        IReadOnlyList<CommandOrder> left = Look(Up(29, StrikePhase.Transit, mayFire: false), unsafeMemory);
        Assert.True(left.OfType<SalvoOrder>().Single().Shots.All(s => s.ShooterTag == "strike:1")
                    && left.OfType<SalvoNote>().Any(n => n.Text.Contains("left out of strike 1's salvo") && n.Text.Contains("not safe to fire") && n.Text.Contains("9.5 nm"))
                    && unsafeMemory.Air.BoatsHeld.Count == 0,
                    $"not safe to fire: left out, the log saying why ({Said(left)})");

        CommanderMemory weak = Readying();
        Look(Up(10, StrikePhase.Preparing, aaw: 6), weak);
        IReadOnlyList<CommandOrder> enough = Look(Up(29, StrikePhase.Transit, aaw: 6), weak);
        Assert.True(enough.OfType<SalvoOrder>().Single().Shots.All(s => s.ShooterTag == "strike:1")
                    && enough.OfType<SalvoNote>().Any(n => n.Text.Contains("not needed, the salvo's 24 missiles enough")) && weak.Air.BoatsHeld.Count == 0,
                    $"the strike's missiles enough alone: the boat kept for another, the log saying so ({Said(enough)})");

        CommanderMemory recalled = Readying();
        Look(Up(10, StrikePhase.Preparing), recalled);
        recalled.Air.Strikes[1].Aborted = true;
        IReadOnlyList<CommandOrder> free = Look(Up(12, StrikePhase.Retreating), recalled);
        Assert.True(free.OfType<SalvoOrder>().SingleOrDefault()?.Shots.Single().ShooterTag == "la" && recalled.Air.BoatsHeld.Count == 0,
                    $"the strike called back: let go, it fires on its own ({Said(free)})");
    }

    // 3. (The SSN "Approach, re-aimed" ten times in 55 min, its range never told) A boat's re-aim says its target and how far off it is.
    public static void ABoatsReaimSaysItsTargetAndRange()
    {
        GeoPoint la = Here;
        var memory = new CommanderMemory();
        BattlePicture Up(double minutes, double kirovNm)
        {
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
            picture.Contacts.Add(Ship("kirov", GeoPoint.Offset(la, 0, kirovNm)));
            picture.Submarines.Add(Ssn("la", la, delaySeconds: 30));
            return picture;
        }
        SubCommander.Plan(Up(1, 62), memory, Doctrine.UsNavy);
        IReadOnlyList<CommandOrder> again = SubCommander.Plan(Up(5, 75), memory, Doctrine.UsNavy);
        Assert.True(again.Any(o => o.Describe().Contains("re-aimed on the kirov 75 nm off")), $"its target and range in its re-aim ({Said(again)})");
    }
}
