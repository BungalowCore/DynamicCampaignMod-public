using System;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.25, battle fixes item 1: the player's submarines start at Ahead Slow, at periscope depth, the merchants turn away
// as a group and the escort hunts the sub, on a leash but at 12 nm) The decisions of Core/Sim/ConvoyHelm that the
// battle's convoy watch (Game/Battle/BattleSession.Convoys) acts on, and the player's starting telegraph.
internal static class ConvoyHelmTests
{
    // The escort takes up and keeps a hunt only while it and the submarine are within 12 nm of the convoy's leader; one that dropped a
    // hunt takes up none till it is back within 4 nm (no yo-yo at the leash's end).
    public static void TheEscortHuntsOnATwelveMileLeash()
    {
        Assert.True(ConvoyHelm.LeashNm == 12, "the leash: 12 nm");
        Assert.True(ConvoyHelm.Hunts(escortNm: 2, contactNm: 11.9, returning: false), "a submarine 11.9 nm from the convoy: hunted");
        Assert.True(ConvoyHelm.Hunts(escortNm: 12, contactNm: 12, returning: false), "at the leash's end itself: still hunted");
        Assert.True(!ConvoyHelm.Hunts(escortNm: 2, contactNm: 12.1, returning: false), "a submarine 12.1 nm from the convoy: not hunted");
        Assert.True(!ConvoyHelm.Hunts(escortNm: 12.1, contactNm: 8, returning: false), "the escort 12.1 nm out: the hunt dropped, wherever the submarine");
        Assert.True(!ConvoyHelm.Hunts(escortNm: 6, contactNm: 3, returning: true), "on its way back, 6 nm out: no new hunt yet");
        Assert.True(ConvoyHelm.Hunts(escortNm: 3.9, contactNm: 3, returning: true), "back within 4 nm: it may hunt again");
        Assert.True(ConvoyHelm.StillReturning(true, 4.1) && !ConvoyHelm.StillReturning(true, 3.9) && !ConvoyHelm.StillReturning(false, 11),
                    "returning till within 4 nm; never when it dropped nothing");
    }

    // A turn of 30° or more is made together; a turn as a turn (-180 exclusive to 180).
    public static void ConvoysTurnTogetherFromThirtyDegrees()
    {
        Assert.True(ConvoyHelm.TurnsTogether(10, 190) && ConvoyHelm.TurnsTogether(0, 30) && ConvoyHelm.TurnsTogether(350, 300),
                    "a reversal, 30° to starboard, 50° to port: together");
        Assert.True(!ConvoyHelm.TurnsTogether(350, 10) && !ConvoyHelm.TurnsTogether(90, 70), "20°: the game's stations swing round it");
        Assert.True(ConvoyHelm.Off(190) == -170 && ConvoyHelm.Off(-190) == 170 && ConvoyHelm.Off(180) == 180 && ConvoyHelm.Off(-180) == 180
                    && ConvoyHelm.Off(540) == 180 && ConvoyHelm.Off(-30) == -30, "turns wrapped");
    }

    // Each station rotated back by the turn stays where it is in the world once the leader has turned, as the game places a station
    // that rotates with its leader (Station.GeoPosition: east = x cos h + z sin h, north = z cos h - x sin h); a reversal puts it on the
    // other side of the leader's course, its ship not moving.
    public static void StationsStayWhereTheirShipsAreThroughTheTurn()
    {
        (double East, double North) World(double heading, double right, double ahead)
        {
            double h = heading * Math.PI / 180;
            return (right * Math.Cos(h) + ahead * Math.Sin(h), ahead * Math.Cos(h) - right * Math.Sin(h));
        }
        foreach (double heading in new[] { 0.0, 37, 181, 300 })
        foreach (double turn in new[] { 180.0, -180, 90, -45, 135, -170 })
        foreach (var (right, ahead) in new[] { (1.0, 0.0), (0.0, -1.0), (1.0, -1.0), (0.5, 2.0) })
        {
            var (r, a) = ConvoyHelm.StationAfter(right, ahead, turn);
            var before = World(heading, right, ahead);
            var after = World(heading + turn, r, a);
            Assert.True(Math.Abs(before.East - after.East) < 1e-9 && Math.Abs(before.North - after.North) < 1e-9,
                        $"heading {heading}, turn {turn}, station ({right}, {ahead}): where it was ({before}), not {after}");
        }
        var (backRight, backAhead) = ConvoyHelm.StationAfter(1, -1, 180);
        Assert.True(Math.Abs(backRight + 1) < 1e-9 && Math.Abs(backAhead - 1) < 1e-9, $"reversed: the column behind on the right is ahead on the left ({backRight}, {backAhead})");
    }

    // A ship holds its leader's heading till both have turned; then, its station behind it and near (the game would back it at full
    // astern), it holds on slower; else, or after 10 minutes whatever, it is let go to keep its station.
    public static void AShipIsLetGoOnceItAndItsLeaderHaveTurned()
    {
        // Leader on 10 for 180: not turned.
        Assert.True(ConvoyHelm.Look(leaderHeading: 10, course: 180, heading: 10, stationBearing: 10, stationNm: 0.5, seconds: 30) == TurnHold.Hold, "the leader still turning: held");
        // Leader turned, the ship not yet.
        Assert.True(ConvoyHelm.Look(175, 180, 120, 180, 0.5, 60) == TurnHold.Hold, "the ship still turning: held");
        // Both turned, the station ahead: let go.
        Assert.True(ConvoyHelm.Look(178, 180, 185, 170, 0.5, 90) == TurnHold.LetGo, "both turned, its station ahead: let go");
        // Both turned, the station astern within the game's full-astern window: slower.
        Assert.True(ConvoyHelm.Look(178, 180, 185, 5, 0.4, 90) == TurnHold.Slow, "its station 0.4 nm astern: held on slower");
        // Astern but on it (under 0.1 nm) or far (1.5 nm and more): the game doesn't back it.
        Assert.True(ConvoyHelm.Look(178, 180, 185, 5, 0.05, 90) == TurnHold.LetGo && ConvoyHelm.Look(178, 180, 185, 5, 1.6, 90) == TurnHold.LetGo,
                    "on its station or far from it: let go");
        Assert.True(ConvoyHelm.Look(10, 180, 10, 10, 0.5, ConvoyHelm.TurnMostSeconds + 1) == TurnHold.LetGo, "after 10 minutes: let go whatever");
    }

    // Only a ship keeping its station that nothing else steers is held on its leader's heading (one on the keel
    // watch's course, or any course already set, keeps it); a turn is over, whatever its ships do, once its formation is disbanded,
    // its leader gone or changed, or after 10 minutes, so that no ship is left holding a heading for the rest of the battle.
    public static void ATurnHoldsOnlyFreeShipsAndAlwaysEnds()
    {
        Assert.True(ConvoyHelm.TakesIntoTurn(keeping: true, steered: false), "keeping its station, steered by no one: held");
        Assert.True(!ConvoyHelm.TakesIntoTurn(keeping: true, steered: true), "on the keel watch's course (or another): not held");
        Assert.True(!ConvoyHelm.TakesIntoTurn(keeping: false, steered: false), "away from its station (hunting, sprinting): not held");
        Assert.True(!ConvoyHelm.TurnEnds(formationGone: false, leaderGone: false, seconds: 120), "under way: on");
        Assert.True(ConvoyHelm.TurnEnds(true, false, 5) && ConvoyHelm.TurnEnds(false, true, 5), "formation disbanded, leader gone: over at once");
        Assert.True(ConvoyHelm.TurnEnds(false, false, ConvoyHelm.TurnMostSeconds + 1) && !ConvoyHelm.TurnEnds(false, false, ConvoyHelm.TurnMostSeconds),
                    "over after 10 minutes");
    }

    // The player's submarines start at Ahead Slow (the game's telegraph 1), the player's other units at Ahead Standard as before.
    public static void ThePlayersSubmarinesStartAtAheadSlow()
    {
        Assert.True(BattleOrders.PlayerTelegraphOf(BattleUnitKind.Submarine) == BattleOrders.AheadSlow && BattleOrders.AheadSlow == 1, "a submarine: Ahead Slow");
        Assert.True(BattleOrders.PlayerTelegraphOf(BattleUnitKind.Ship) == BattleOrders.AheadStandard, "a ship: Ahead Standard");
    }
}
