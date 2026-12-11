using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.23: ships kept from running aground in the first place, submarines too) A ship or submarine
// the AI steers evading a torpedo (Sim/EvasionHelm): the course the game turns it for is looked along 0.7 nm; water there under
// 15 m (30 m for a submarine), and it steers the clear course nearest that one instead, or, none clear, the farthest at Ahead Slow.
internal static class EvasionHelmTests
{
    private static readonly GeoPoint At = new GeoPoint(30, 130);

    // A straight coast running north and south `nm` east of the ship (west when below 0): `beyond` metres of water past it, 100 this side.
    private static Func<GeoPoint, double?> Coast(double nm, double beyond = 5)
    {
        double lon = GeoPoint.Offset(At, nm >= 0 ? 90 : 270, Math.Abs(nm)).Lon;
        return p => (nm >= 0 ? p.Lon >= lon : p.Lon <= lon) ? beyond : 100;
    }

    // Degrees between two courses (0-180).
    private static double Apart(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

    private static bool Near(double a, double b) => Apart(a, b) < 1e-6;

    // The course it turns for (its heading plus the game's rudder, up to 25°) is looked along 0.7 nm, no farther: the coast 0.6 nm
    // dead ahead, steered; 0.8 nm, left to the game. Its turn clear, it is left to the game, though its heading isn't (it is turning
    // away already); a turn of 25° toward a coast 0.25 nm abeam meets it within 0.7 nm, one of 10° doesn't.
    public static void TheCourseItTurnsForIsLookedAlong()
    {
        Assert.True(EvasionHelm.Steer(Coast(0.6), At, 90, 0, false) != null, "the coast 0.6 nm dead ahead: steered");
        Assert.True(EvasionHelm.Steer(Coast(0.8), At, 90, 0, false) == null, "0.8 nm ahead: beyond its look, left to the game");
        Assert.True(EvasionHelm.ShallowsNm(Coast(0.5), At, 60, EvasionHelm.ShipDepthM) != null && EvasionHelm.Steer(Coast(0.5), At, 60, -25, false) == null,
                    "heading for the coast, turning away from it (its turn, 035, clear): left to the game");
        Assert.True(EvasionHelm.Steer(Coast(0.25), At, 0, 25, false) != null, "turning 25° toward a coast 0.25 nm off: steered");
        Assert.True(EvasionHelm.Steer(Coast(0.25), At, 0, 10, false) == null && EvasionHelm.Steer(Coast(0.25), At, 0, -25, false) == null,
                    "turning 10° toward it, or away from it: left to the game");
        EvasionSteer hardOver = EvasionHelm.Steer(Coast(0.25), At, 0, 1000, false);
        Assert.True(hardOver != null && Near(hardOver.Turn, 25) && Math.Abs(GeoPoint.BearingDeg(At, hardOver.Shallow) - 25) < 0.5
                    && GeoPoint.DistanceNm(At, hardOver.Shallow) <= EvasionHelm.LookNm + 1e-6,
                    "the game's rudder taken at 25° at most (its 'hard over' 1000): the shallows met on 025, within 0.7 nm");
    }

    // Turning toward the shallows, it steers the clear course nearest the game's, the smaller turn first: a coast 0.25 nm to
    // starboard, the game's turn 25° to starboard, steered 010 (its rudder 10°, not 25°); the coast to port, the turn to port,
    // 350. Its speed is the evasion's own.
    public static void ItTurnsAwayFromTheShallowSide()
    {
        EvasionSteer starboard = EvasionHelm.Steer(Coast(0.25), At, 0, 25, false);
        Assert.True(starboard != null && Near(starboard.Course, 10) && starboard.Telegraph == null, $"the coast to starboard: 010 at its own speed ({starboard?.Course:000})");
        Assert.True(EvasionHelm.Rudder(0, starboard.Course) == 10, "its rudder 10° to starboard, not the game's 25°");
        EvasionSteer port = EvasionHelm.Steer(Coast(-0.25), At, 0, -25, false);
        Assert.True(port != null && Near(port.Course, 350) && port.Telegraph == null && EvasionHelm.Rudder(0, port.Course) == -10,
                    $"the coast to port: 350, its rudder 10° to port ({port?.Course:000})");
        // (The coast 0.45 nm dead ahead: 60° either way is the nearest clear course.)
        EvasionSteer ahead = EvasionHelm.Steer(Coast(0.45), At, 90, 0, false);
        Assert.True(ahead != null && (Near(ahead.Course, 30) || Near(ahead.Course, 150))
                    && EvasionHelm.ShallowsNm(Coast(0.45), At, ahead.Course, EvasionHelm.ShipDepthM) == null
                    && EvasionHelm.ShallowsNm(Coast(0.45), At, 45, EvasionHelm.ShipDepthM) != null && EvasionHelm.ShallowsNm(Coast(0.45), At, 135, EvasionHelm.ShipDepthM) != null,
                    $"the coast dead ahead: the nearest clear course, 60° off ({ahead?.Course:000})");
    }

    // Shallows are under 15 m for a ship (a carrier draws 11-12 m), under 30 m for a submarine; land is shallows.
    public static void ShallowsAreUnder15mForAShipAnd30mForASubmarine()
    {
        Assert.True(EvasionHelm.ShipDepthM == 15 && EvasionHelm.SubmarineDepthM == 30 && EvasionHelm.DepthOf(true) == 30 && EvasionHelm.DepthOf(false) == 15, "15 m and 30 m");
        Assert.True(EvasionHelm.Steer(Coast(0.5, 14), At, 90, 0, false) != null && EvasionHelm.Steer(Coast(0.5, 15), At, 90, 0, false) == null, "a ship: 14 m steered clear of, 15 m not");
        Assert.True(EvasionHelm.Steer(Coast(0.5, 20), At, 90, 0, false) == null && EvasionHelm.Steer(Coast(0.5, 20), At, 90, 0, true) != null,
                    "20 m: deep enough for a ship, not for a submarine");
        Assert.True(EvasionHelm.Steer(Coast(0.5, 29), At, 90, 0, true) != null && EvasionHelm.Steer(Coast(0.5, 30), At, 90, 0, true) == null, "a submarine: 29 m steered clear of, 30 m not");
        Assert.True(EvasionHelm.Steer(Coast(0.5, -10), At, 90, 0, false) != null, "land: steered clear of");
    }

    // Where the water isn't known (the game's terrain not loaded there), it is no shallows: left to the game.
    public static void WaterNotKnownIsNoShallows()
    {
        Assert.True(EvasionHelm.Steer(_ => null, At, 90, 25, false) == null && EvasionHelm.Steer(_ => null, At, 90, 25, true) == null, "nothing known: left to the game");
    }

    // In a pool of deep water with shallows all round within 0.7 nm (0.45 nm round a point 0.2 nm north of it): no course clear,
    // it steers the one whose shallows are farthest (north-about), of those the nearest the game's turn, at Ahead Slow.
    public static void WithNoCourseClearItTakesTheFarthestAtAheadSlow()
    {
        GeoPoint centre = GeoPoint.Offset(At, 0, 0.2);
        Func<GeoPoint, double?> pool = p => GeoPoint.DistanceNm(p, centre) < 0.45 ? 100 : 5;
        double?[] all = Enumerable.Range(0, 24).Select(k => EvasionHelm.ShallowsNm(pool, At, k * 15, EvasionHelm.ShipDepthM)).ToArray();
        Assert.True(all.All(nm => nm != null) && all[0] == all.Max() && all[6] < all.Max(), "(shallows within 0.7 nm every way, farthest north)");
        EvasionSteer steer = EvasionHelm.Steer(pool, At, 90, 0, false);
        Assert.True(steer != null && steer.Telegraph == BattleOrders.AheadSlow, "at Ahead Slow");
        double nearest = Enumerable.Range(0, 24).Where(k => all[k] == all.Max()).Min(k => Apart(k * 15, 90));
        Assert.True(EvasionHelm.ShallowsNm(pool, At, steer.Course, EvasionHelm.ShipDepthM) == all.Max() && Math.Abs(Apart(steer.Course, 90) - nearest) < 1e-6
                    && Apart(steer.Course, 0) <= 45,
                    $"the course whose shallows are farthest, the nearest the game's turn to 090 of those ({steer.Course:000})");
    }

    // Its rudder for the course steered, as the game's evasion sets its own: a degree for each degree off, 25° at most, a whole one
    // under 1° (from 0.25°), across north.
    public static void TheRudderIsSetAsTheGameSetsItsOwn()
    {
        Assert.True(EvasionHelm.Rudder(0, 10) == 10 && EvasionHelm.Rudder(350, 10) == 20 && EvasionHelm.Rudder(10, 350) == -20, "a degree for each degree off, across north");
        Assert.True(EvasionHelm.Rudder(0, 100) == 25 && EvasionHelm.Rudder(0, 200) == -25, "25° at most, the shorter way");
        Assert.True(EvasionHelm.Rudder(0, 0.5) == 1 && EvasionHelm.Rudder(0, 359.5) == -1 && Math.Abs(EvasionHelm.Rudder(0, 0.1) - 0.1) < 1e-9, "a whole degree from 0.25°");
    }
}
