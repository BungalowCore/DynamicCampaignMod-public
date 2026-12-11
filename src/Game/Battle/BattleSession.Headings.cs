using System;
using System.Runtime.CompilerServices;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    // (Game 0.9) True courses and the game's grid.
    //
    // Until 0.8.7 the battle world was a flat sheet of latitude and longitude, north straight up everywhere, and a unit's yaw
    // (transform.eulerAngles.y) was read as its course. Since 0.9 the battle world is a Lambert conformal conic projection made for the
    // mission: at the map's centre grid north is true north, and away from its meridian the two part by the grid convergence (the game's code,
    // 0.9.2, Utils.TrueHeadingToUnityYaw: yaw = true heading + LCC.GridConvergence(at)): two to three degrees 200 to 300 nm east or west of
    // the centre off Japan, nine to thirteen at the GIUK gap and the Kola. The game's own course orders are yaws: its states compare
    // CourseCommand.Value.GetDemandedCourse with transform.eulerAngles.y, and build theirs from it (SetCourse(transform.eulerAngles.y + 180)).
    //
    // The mod's geometry is true (GeoPoint.Offset, BearingDeg: Core never sees the game's grid). So, at the border between the two:
    // - a unit's course read for the mod's geometry is its yaw made true (TrueCourseOf, TrueCourse);
    // - a course the mod holds a ship to is kept true, as the mod reckons it, and made a yaw as the game asks for it, where the ship is
    //   then (TrueCourseHold in place of the game's SetCourse).
    // - a bearing the mod hands the game for a station (a deck's CAP, AEW and patrol stations, a north-up slot of a screen, a decoy
    //   picket) is made a grid angle where the deck or the leader is (GridCourse), the game turning the station by it in its grid; a
    //   slot off the bow, in its leader's frame, is in the grid already, and is made true only to look along the water on it.
    // The convergence where the station's leader is is used for the whole station, a screen being small beside the map.
    // With the game's Lambert world off (config.ini DisableLCC), or its conversion gone after an update, a yaw is taken as the course, as before.
    internal static partial class BattleSession
    {
        private static bool _headingsFailed;
        private static int _headingFailures;
        private const int HeadingFailuresMost = 20;

        // The unit's course, true, from its yaw.
        internal static double TrueCourseOf(ObjectBase unit) => TrueCourse(unit.transform.eulerAngles.y, unit._geoPosition);

        // A yaw of the game's (a unit's, a course order's) at `at`, as a true course.
        internal static double TrueCourse(double yawDeg, GeoPosition at)
        {
            if (_headingsFailed)
                return yawDeg;
            try
            {
                return YawToTrue((float)yawDeg, at);
            }
            catch (Exception e)
            {
                HeadingsFailed(e);
                return yawDeg;
            }
        }

        // A true course at `at`, as the yaw the game steers by.
        internal static float GridCourse(double trueDeg, GeoPosition at)
        {
            if (_headingsFailed)
                return (float)trueDeg;
            try
            {
                return TrueToYaw((float)trueDeg, at);
            }
            catch (Exception e)
            {
                HeadingsFailed(e);
                return (float)trueDeg;
            }
        }

        // (Each in a method of its own: one the game's update took a member from fails at its call, inside its caller's try.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float YawToTrue(float yaw, GeoPosition at) => Utils.UnityYawToTrueHeading(yaw, at);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float TrueToYaw(float course, GeoPosition at) => Utils.TrueHeadingToUnityYaw(course, at);

        // Off for the session only when the game's conversion itself is gone (a member an update took); anything else is that one read's
        // (a projection not yet set), which takes the yaw as it is and asks again the next time.
        private static void HeadingsFailed(Exception e)
        {
            // A failure of another kind that keeps coming would be thrown and caught at every physics step: off after a few.
            if (!(e is MissingMemberException || e is TypeLoadException) && ++_headingFailures < HeadingFailuresMost)
                return;
            _headingsFailed = true;
            Plugin.Log.LogWarning($"Battle: the game's grid convergence can't be read ({e.Message}); courses are taken as the units' yaws, a few degrees off away from the map's centre.");
        }
    }

    // A course the mod holds a ship to (the commander's, a defensive turn's, the keel watch's, the helm's on air operations): the game's
    // SetCourse, whose Course the mod reads and sets as a true course, as it always did, and which answers the game (GetDemandedCourse, a
    // call through ICourseCommand) with the yaw for that course where the ship is. A SetCourse still, for everything of the game's and the
    // mod's that asks whether a ship holds a set course.
    internal sealed class TrueCourseHold : SetCourse, ICourseCommand
    {
        public TrueCourseHold(float trueCourse) : base(trueCourse)
        {
        }

        float ICourseCommand.GetDemandedCourse(ObjectBase obj) =>
            (object)obj == null ? Course.Value : BattleSession.GridCourse(Course.Value, obj._geoPosition);
    }
}
