using System;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A task force's formation: the leader (its first ship) and each escort's station relative to it, in nm to
    // starboard and ahead of the leader's course, as the task force mode's formation editor sets them. Escorts
    // without a station of their own form the default screen: evenly round the leader at ScreenNm.
    internal static class Formations
    {
        public const double ScreenNm = 2;
        public const double MaxNm = 30;

        public static Station StationOf(TaskForce taskForce, int index)
        {
            if (index <= 0 || index >= taskForce.Ships.Count)
                return default;
            return taskForce.Stations.TryGetValue(taskForce.Ships[index].Id, out Station station) ? station : Default(index, taskForce.Ships.Count);
        }

        // Escort `index` (1..count-1) of `count` ships: the first ahead, the others round the circle.
        public static Station Default(int index, int count)
        {
            int escorts = Math.Max(1, count - 1);
            double bearing = 2 * Math.PI * (index - 1) / escorts;
            return new Station { Right = Math.Round(ScreenNm * Math.Sin(bearing), 2), Ahead = Math.Round(ScreenNm * Math.Cos(bearing), 2) };
        }

        // Where a station is when the leader is at `leader` on `headingDeg`.
        public static GeoPoint Place(GeoPoint leader, double headingDeg, Station station)
        {
            double distance = Math.Sqrt(station.Right * station.Right + station.Ahead * station.Ahead);
            if (distance < 1e-6)
                return leader;
            double bearing = headingDeg + Math.Atan2(station.Right, station.Ahead) * 180 / Math.PI;
            return GeoPoint.Offset(leader, bearing, distance);
        }

        // Within MaxNm of the leader.
        public static Station Clamp(Station station)
        {
            double distance = Math.Sqrt(station.Right * station.Right + station.Ahead * station.Ahead);
            if (distance <= MaxNm)
                return station;
            double f = MaxNm / distance;
            return new Station { Right = station.Right * f, Ahead = station.Ahead * f };
        }
    }
}
