using System;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, battle fixes item 1) What a ship of an enemy convoy turning away together is told at a look (ConvoyHelm.Look): to hold
    // its leader's heading still, to hold it slower than its leader (its station behind it, near: the game would back it), or to be
    // let go to keep its station as the game has it.
    internal enum TurnHold
    {
        Hold,
        Slow,
        LetGo,
    }

    // (0.25, battle fixes item 1: the merchants turn away as a group and the escort hunts the sub, on a
    // leash at 12 nm) How an enemy convoy behaves in battle once it knows of us, where the game's formation AI scrambled it
    // (Game/Battle/BattleSession.Convoys, Patches/ConvoyEscortPatch):
    // - Turning away together. Its leader re-aimed away from what its side found (BattleOrders.RerouteOf, Withdraw) turns up to 180°;
    //   the formation's stations rotate with it (RotateStationsWithLeader), so each merchant's station jumps to the far side of the
    //   leader and the game's station keeping backs a ship whose station lies more than 90° off its bow within AsternFarNm at full
    //   astern (VesselStates.MovingInFormation). The game's own wheel (UnitFormation.PerformConsequetiveTurn) ends a ship's turn as
    //   soon as its station bears within 30° of its bow (and at once for the outer side), into the same scramble. Instead, for a turn
    //   of TogetherDeg or more, each station is rotated back by the turn (StationAfter: once the leader has turned, it lies where its
    //   ship already is) and each ship holds its leader's heading as it turns (a course of its own, which the game steers before any
    //   station keeping), until both have turned (Look), then keeps its station again: the convoy turns as one, its shape kept.
    // - The escort hunts on a leash. The game's formation AI sends a convoy's ASW escort at flank after any submarine its side holds
    //   within 30 nm (UnitFormation.CheckASWAssignment, VesselStates.ClassifySubmergedContact), however far that takes it from the
    //   merchants. It takes up, and keeps, a hunt only while both it and the submarine are within LeashNm of its convoy's leader;
    //   beyond, the hunt is dropped and it goes back to its station, taking no new one till it is within RehuntNm of the leader again
    //   (Hunts, StillReturning: no yo-yo at the leash's end).
    internal static class ConvoyHelm
    {
        // The leash (12 nm), and how near its convoy's leader an escort that dropped a hunt comes back before it may take
        // up another (its station is EscortAheadNm, 2 nm, ahead of the leader).
        public const double LeashNm = 12, RehuntNm = 4;

        // Whether an escort `escortNm` from its convoy's leader may take up, or keep, the hunt of a submarine `contactNm` from the
        // leader; `returning`: it dropped one and isn't yet back within RehuntNm.
        public static bool Hunts(double escortNm, double contactNm, bool returning) =>
            escortNm <= LeashNm && contactNm <= LeashNm && !StillReturning(returning, escortNm);

        // Whether an escort that dropped a hunt is still on its way back to its convoy.
        public static bool StillReturning(bool returning, double escortNm) => returning && escortNm > RehuntNm;

        // A turn of TogetherDeg or more is made together (smaller ones the game's stations swing round gently); a ship and its leader
        // have turned once within TurnedDeg of the course; the game's full-astern window (MovingInFormation: its station more than 90°
        // off its bow, AsternNearNm to AsternFarNm away); a ship held slower than its leader by SlowerKn there; let go after
        // TurnMostSeconds of the battle's clock whatever.
        public const double TogetherDeg = 30, TurnedDeg = 15, AsternNearNm = 0.1, AsternFarNm = 1.5, SlowerKn = 3, TurnMostSeconds = 600;

        // `deg` as a turn, -180 (exclusive) to 180.
        public static double Off(double deg)
        {
            double off = deg % 360;
            if (off <= -180)
                off += 360;
            else if (off > 180)
                off -= 360;
            return off;
        }

        // Whether a leader on `headingDeg` sent for `courseDeg` turns its convoy together.
        public static bool TurnsTogether(double headingDeg, double courseDeg) => Math.Abs(Off(courseDeg - headingDeg)) >= TogetherDeg - 1e-9;

        // A station (`right` and `ahead` of the leader, as the game's StationPosition: x right, z ahead, any unit) once the leader turns
        // by `turnDeg` (+ to starboard): rotated back by the turn, so that it stays where it is (the game turns a station with its
        // leader's heading, Station.GeoPosition: east = x cos h + z sin h, north = z cos h - x sin h).
        public static (double Right, double Ahead) StationAfter(double right, double ahead, double turnDeg)
        {
            double a = turnDeg * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
            return (right * cos - ahead * sin, right * sin + ahead * cos);
        }

        // (Whether a ship is held on its leader's heading as its convoy turns together: only one keeping its station
        // (`keeping`) that no one else steers (`steered`: a course already set, the keel watch's off shallows or the game's own); such
        // a ship has its station turned alone and keeps its own course.)
        public static bool TakesIntoTurn(bool keeping, bool steered) => keeping && !steered;

        // (Whether a turn under way is over whatever its ships do: its formation disbanded (its update, which looks
        // at the turn, no longer runs), its leader gone or changed (its heading is no one's to hold), or past TurnMostSeconds.)
        public static bool TurnEnds(bool formationGone, bool leaderGone, double seconds) => formationGone || leaderGone || seconds > TurnMostSeconds;

        // A ship of a convoy turning together, at a look: on `heading`, its leader on `leaderHeading` sent for `course`; its station
        // `stationNm` off on `stationBearing`; `seconds` since the turn began. It holds its leader's heading till both have turned;
        // then, its station within the game's full-astern window, it holds on slower (Slow: its station comes up from astern);
        // else it is let go.
        public static TurnHold Look(double leaderHeading, double course, double heading, double stationBearing, double stationNm, double seconds)
        {
            if (seconds > TurnMostSeconds)
                return TurnHold.LetGo;
            if (Math.Abs(Off(leaderHeading - course)) > TurnedDeg || Math.Abs(Off(heading - leaderHeading)) > TurnedDeg)
                return TurnHold.Hold;
            if (stationNm > AsternNearNm && stationNm < AsternFarNm && Math.Abs(Off(stationBearing - heading)) > 90)
                return TurnHold.Slow;
            return TurnHold.LetGo;
        }
    }
}
