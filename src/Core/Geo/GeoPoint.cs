using System;

namespace DynamicCampaignMod.Core.Geo
{
    public readonly struct GeoPoint
    {
        public readonly double Lat;
        public readonly double Lon;

        public GeoPoint(double lat, double lon)
        {
            Lat = lat;
            Lon = lon;
        }

        public const double EarthRadiusNm = 3440.065;

        // Great-circle distance.
        public static double DistanceNm(GeoPoint a, GeoPoint b)
        {
            double lat1 = a.Lat * Math.PI / 180, lat2 = b.Lat * Math.PI / 180;
            double dLat = lat2 - lat1, dLon = (b.Lon - a.Lon) * Math.PI / 180;
            double h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                       + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
            return 2 * EarthRadiusNm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
        }

        // Initial great-circle bearing, degrees clockwise from north.
        public static double BearingDeg(GeoPoint from, GeoPoint to)
        {
            double lat1 = from.Lat * Math.PI / 180, lat2 = to.Lat * Math.PI / 180, dLon = (to.Lon - from.Lon) * Math.PI / 180;
            double y = Math.Sin(dLon) * Math.Cos(lat2);
            double x = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLon);
            return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        }

        // The point `distanceNm` away on `bearingDeg`.
        public static GeoPoint Offset(GeoPoint from, double bearingDeg, double distanceNm)
        {
            double d = distanceNm / EarthRadiusNm, b = bearingDeg * Math.PI / 180;
            double lat1 = from.Lat * Math.PI / 180, lon1 = from.Lon * Math.PI / 180;
            double lat2 = Math.Asin(Math.Sin(lat1) * Math.Cos(d) + Math.Cos(lat1) * Math.Sin(d) * Math.Cos(b));
            double lon2 = lon1 + Math.Atan2(Math.Sin(b) * Math.Sin(d) * Math.Cos(lat1), Math.Cos(d) - Math.Sin(lat1) * Math.Sin(lat2));
            return new GeoPoint(lat2 * 180 / Math.PI, lon2 * 180 / Math.PI);
        }

        public static GeoPoint Midpoint(GeoPoint a, GeoPoint b) => Offset(a, BearingDeg(a, b), DistanceNm(a, b) / 2);

        // The campaign's longitudes run on past 180 across the date line (Pearl Harbor at 202, not -158), so that
        // distances, routes and the grid stay continuous (Offset never wraps). The game and its map take
        // -180..180: what goes to them is normalised here, what comes back is put back in the theatre with
        // GeoBounds.Continuous.
        public static double Lon180(double lon)
        {
            lon %= 360;
            if (lon > 180)
                lon -= 360;
            else if (lon < -180)
                lon += 360;
            return lon;
        }

        // The whole number of turns k for which lon + 360k is nearest `centre` (to draw a map element on the side of the
        // date line the view is on).
        public static int TurnNearest(double lon, double centre) => (int)Math.Round((centre - lon) / 360.0);

        public override string ToString() => $"{Lat:0.000},{Lon:0.000}";
    }
}
