using System;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.23) What a ship evading a torpedo steers instead of the game's turn (EvasionHelm.Steer).
    internal sealed class EvasionSteer
    {
        // The course it steers (0-360).
        public double Course;
        // BattleOrders.AheadSlow when no course is clear; null: the evasion's own speed.
        public int? Telegraph;
        // The course the game turns it for, and where that meets the shallows.
        public double Turn;
        public GeoPoint Shallow;
    }

    // (0.23: ships should not run aground in the first place; submarines too, the same guard
    // with the submarine depth) The game's AI evades a torpedo with no look at the bottom: its evasion state puts the rudder over,
    // each physics step, by the degrees it is off the course that puts the torpedo some 100° off or astern, MaxRudderDeg at most
    // (VesselStates and SubmarineStates.TorpedoEvasion). Once every LookSeconds while it evades (Game/Battle/BattleSession.Evading),
    // the course it turns for (its heading plus that rudder) is looked along LookNm; water there shallower than ShipDepthM
    // (SubmarineDepthM for a submarine), and it steers the clear course nearest that one instead; none clear, the one whose
    // shallows are farthest, at Ahead Slow.
    internal static class EvasionHelm
    {
        // How often a ship evading is looked at (seconds of the battle's clock); how far along a course, every StepNm; the other
        // courses TurnStepDeg at a time either side.
        public const double LookSeconds = 1, LookNm = 0.7, StepNm = 0.1, TurnStepDeg = 15, MaxRudderDeg = 25;
        // Shallows: less water than a ship's ShipDepthM (a carrier draws 11-12 m) or a submarine's SubmarineDepthM (periscope depth
        // and a keel), as a battle's ships are checked afloat.
        public const int ShipDepthM = 15, SubmarineDepthM = 30;

        public static int DepthOf(bool submarine) => submarine ? SubmarineDepthM : ShipDepthM;

        // How far along `course` from `at`, every StepNm out to LookNm, the first point with less water than `depth` (`water`: metres
        // of water there, below 0 on land; null not known, as where the game's terrain isn't loaded: never shallows); null: none.
        public static double? ShallowsNm(Func<GeoPoint, double?> water, GeoPoint at, double course, int depth)
        {
            int steps = (int)Math.Round(LookNm / StepNm);
            for (int i = 1; i <= steps; i++)
            {
                double nm = LookNm * i / steps;
                if (water(GeoPoint.Offset(at, course, nm)) is double metres && metres < depth)
                    return nm;
            }
            return null;
        }

        // A ship (or `submarine`) at `at` on `heading`, the game's evasion holding `rudder` (degrees, + to starboard): null when the
        // course it turns for, `heading` + `rudder`, is clear for LookNm (the game's turn kept: one turning away from shallows
        // ahead is already doing what it should). Else the clear course nearest that one, TurnStepDeg at a time either side (at
        // each, the one nearer its heading first: the smaller turn); none clear, the one whose shallows are farthest, at Ahead Slow.
        public static EvasionSteer Steer(Func<GeoPoint, double?> water, GeoPoint at, double heading, double rudder, bool submarine)
        {
            int depth = DepthOf(submarine);
            double turn = Course(heading + Math.Max(-MaxRudderDeg, Math.Min(MaxRudderDeg, rudder)));
            if (!(ShallowsNm(water, at, turn, depth) is double shallowNm))
                return null;
            var steer = new EvasionSteer { Turn = turn, Shallow = GeoPoint.Offset(at, turn, shallowNm) };
            double farthest = shallowNm, deepest = turn;
            for (double off = TurnStepDeg; off <= 180 + 1e-9; off += TurnStepDeg)
            {
                double a = Course(turn + off), b = Course(turn - off);
                bool aFirst = Math.Abs(Off(a - heading)) <= Math.Abs(Off(b - heading));
                // ((0.23) At 180 the two are one course: looked along once.)
                foreach (double course in off >= 180 - 1e-9 ? new[] { a } : aFirst ? new[] { a, b } : new[] { b, a })
                {
                    if (!(ShallowsNm(water, at, course, depth) is double nm))
                    {
                        steer.Course = course;
                        return steer;
                    }
                    if (nm > farthest)
                    {
                        farthest = nm;
                        deepest = course;
                    }
                }
            }
            steer.Course = deepest;
            steer.Telegraph = BattleOrders.AheadSlow;
            return steer;
        }

        // The rudder for `course` from `heading`, as the game's evasion sets its own: a degree for each degree off, MaxRudderDeg at
        // most, a whole one under 1° (from 0.25°).
        public static double Rudder(double heading, double course)
        {
            double rudder = Math.Max(-MaxRudderDeg, Math.Min(MaxRudderDeg, Off(course - heading)));
            return Math.Abs(rudder) > 0.25 && Math.Abs(rudder) < 1 ? Math.Sign(rudder) : rudder;
        }

        // An angle as -180 to 180; a course as 0 to 360.
        private static double Off(double deg)
        {
            deg %= 360;
            return deg > 180 ? deg - 360 : deg < -180 ? deg + 360 : deg;
        }

        private static double Course(double deg) => (deg % 360 + 360) % 360;
    }
}
