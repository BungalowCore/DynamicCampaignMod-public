using System;

namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, step 1: the game's new globe is the campaign map, a total conversion with no old map left)
    // (Only for a campaign with no opening view of its own: FramesTheatre.)
    // Where the campaign globe opens: centred on the theatre (campaign.json "bounds"), zoomed so the whole theatre fits the map's view, as the
    // game's orthographic projection draws it. On the flat map a zoom was a fixed number (4 at the start, CampaignSession); on the globe the
    // theatre's edges come in towards the limb, so its extent is measured on the sphere: points along the theatre's four edges projected
    // orthographically about its middle, the widest across and the tallest fitted into the view with a margin. A theatre that reaches past the
    // horizon from its middle (the Pacific's, over 110 degrees wide) gets the whole disc. Never above MaxZoom, never below the zoom where the
    // whole globe fits the shorter side (the game's own floor, OrthographicProjection.ConstrainViewport, which would raise it anyway).
    // Game-free: UI/Map/GlobeMap gives it the theatre and the view's size and sets the map's centre and zoom from it.
    public static class GlobeFraming
    {
        // The game's figures (MapControl.MapProjection.Wgs84EquatorialRadius, Wgs84MeterPerDegree; ViewTransform's 256-pixel tile).
        public const double EarthRadiusM = 6378137.0, MetresPerDegree = 111319.49079327358;
        // The share of the view the theatre may fill, and the zoom a view with no size yet gets (the flat map's opening zoom).
        public const double Margin = 0.9;
        public const float MaxZoom = 10f, FallbackZoom = 4f;
        // Points along each edge of the theatre (a parallel bulges on the globe: its widest point may lie between the corners).
        private const int Samples = 24;

        // ((Open where the flat map opened) Whether the globe frames the theatre as it is made: only at the campaign's
        // own opening (not back from a battle, where the battle area stays centred) and only for a campaign that gives no opening view of its
        // own (campaign.json "view": every shipped campaign does). Otherwise the globe opens at the centre and zoom CampaignSession set for the
        // flat map (the authored view at zoom 4), the game's own limits clamping it (OrthographicProjection.ConstrainViewport).
        public static bool FramesTheatre(bool backFromBattle, bool viewAuthored) => !backFromBattle && !viewAuthored;

        // The game's ViewTransform.ScaleToZoomLevel: view pixels a metre of the map to its zoom level.
        public static float ZoomOfScale(double pixelsPerMetre) => (float)Math.Log(pixelsPerMetre * 360.0 * MetresPerDegree / 256.0, 2.0);

        // The game's ViewTransform.ZoomLevelToScale, the other way.
        public static double ScaleOfZoom(float zoom) => 256.0 * Math.Pow(2.0, zoom) / (Math.PI * 2 * EarthRadiusM);

        // The zoom with the whole disc in the view's shorter side.
        public static float WholeGlobeZoom(double widthPx, double heightPx) => ZoomOfScale(Math.Min(widthPx, heightPx) / (2 * EarthRadiusM));

        // A point's place on the orthographic disc about (centreLat, centreLon), in Earth radii (x east, y north), and whether it is on the near
        // side. Longitudes may run past 180 (the campaign's continuous longitudes): only their difference counts.
        public static (double X, double Y, bool Near) Project(double lat, double lon, double centreLat, double centreLon)
        {
            double phi = lat * Math.PI / 180, phi0 = centreLat * Math.PI / 180, dLambda = (lon - centreLon) * Math.PI / 180;
            double x = Math.Cos(phi) * Math.Sin(dLambda);
            double y = Math.Cos(phi0) * Math.Sin(phi) - Math.Sin(phi0) * Math.Cos(phi) * Math.Cos(dLambda);
            double cosC = Math.Sin(phi0) * Math.Sin(phi) + Math.Cos(phi0) * Math.Cos(phi) * Math.Cos(dLambda);
            return (x, y, cosC >= 0);
        }

        // ((Globe map, package 4, S8: built on what exists) The same projection about a centre worked out once
        // (the wind's thousands of particles a frame: two sincos a point, not four), and its inverse. The game's formulas: MapGeoMath.GeoToViewFrame
        // (x, y in Earth radii; times EarthRadiusM, OrthoProject, they are the map's own coordinates about MapProjection.Center) and the inverse
        // of OrthographicProjection.Inverse (view frame back to the sphere), which fails off the disc (x² + y² > 1). Longitudes come back in the
        // centre's turn (continuous about it).
        public readonly struct Centre
        {
            public readonly double Lat, Lon, Sin, Cos;

            public Centre(double lat, double lon)
            {
                Lat = lat;
                Lon = lon;
                Sin = Math.Sin(lat * Math.PI / 180);
                Cos = Math.Cos(lat * Math.PI / 180);
            }
        }

        // A point on the disc about `c` (Earth radii, x east, y north); false behind the horizon (the game's IsAboveHorizon: z >= 0).
        public static bool Project(in Centre c, double lat, double lon, out double x, out double y)
        {
            double phi = lat * Math.PI / 180, dLambda = (lon - c.Lon) * Math.PI / 180;
            double sinPhi = Math.Sin(phi), cosPhi = Math.Cos(phi), sinL = Math.Sin(dLambda), cosL = Math.Cos(dLambda);
            x = cosPhi * sinL;
            y = c.Cos * sinPhi - c.Sin * cosPhi * cosL;
            return c.Sin * sinPhi + c.Cos * cosPhi * cosL >= 0;
        }

        // The place under a point of the disc about `c` (Earth radii); false (and NaN) off the disc.
        public static bool Unproject(in Centre c, double x, double y, out double lat, out double lon)
        {
            double rho2 = x * x + y * y;
            if (!(rho2 <= 1))
            {
                lat = lon = double.NaN;
                return false;
            }
            double z = Math.Sqrt(1 - rho2);
            lat = Math.Asin(Math.Max(-1, Math.Min(1, z * c.Sin + y * c.Cos))) * 180 / Math.PI;
            lon = c.Lon + Math.Atan2(x, z * c.Cos - y * c.Sin) * 180 / Math.PI;
            return true;
        }

        // ((Globe map, package 4: the names' cull on a pan, UI/Map/NameLayer) Whether something within `radius` (radians of
        // great circle) of a place is wholly out of view about centre `c`: past the horizon by more than its radius, or projected (Project, times
        // EarthRadiusM, then the view's matrix m11..offsetY: x = m11 mx + m21 my + offsetX, y = m12 mx + m22 my + offsetY) farther outside the
        // w × h view than its radius in pixels. Conservative: the orthographic projection never stretches a distance, so the radius in pixels
        // at the view's scale bounds its image; a middle behind the horizon but within its radius of it counts as in view.
        public static bool OutOfView(in Centre c, double lat, double lon, double radius, double m11, double m12, double m21, double m22,
                                     double offsetX, double offsetY, double w, double h)
        {
            double d = Distance(c.Lat, c.Lon, lat, lon);
            if (d > Math.PI / 2 + radius)
                return true;
            if (!Project(c, lat, lon, out double px, out double py))
                return false;
            double mx = px * EarthRadiusM, my = py * EarthRadiusM;
            double x = m11 * mx + m21 * my + offsetX, y = m12 * mx + m22 * my + offsetY;
            double r = radius * EarthRadiusM * Math.Sqrt(m11 * m11 + m12 * m12);
            return x < -r || y < -r || x > w + r || y > h + r;
        }

        // ((Globe map, package 4) The sphere's own measures, for the names laid out in their plane (Core/Data/MapNameStyle.PlaneCurve): the
        // great-circle distance (radians) and initial bearing (degrees clockwise from north) from one place to another, and the place a
        // distance along a bearing (the game's MapGeoMath.OffsetOnSphere). Longitudes may run past 180: only differences count; an offset's
        // longitude comes back in its start's turn.
        public static double Distance(double lat1, double lon1, double lat2, double lon2)
        {
            double p1 = lat1 * Math.PI / 180, p2 = lat2 * Math.PI / 180, dl = (lon2 - lon1) * Math.PI / 180;
            double a = Math.Cos(p2) * Math.Sin(dl), b = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
            return Math.Atan2(Math.Sqrt(a * a + b * b), Math.Sin(p1) * Math.Sin(p2) + Math.Cos(p1) * Math.Cos(p2) * Math.Cos(dl));
        }

        public static double Bearing(double lat1, double lon1, double lat2, double lon2)
        {
            double p1 = lat1 * Math.PI / 180, p2 = lat2 * Math.PI / 180, dl = (lon2 - lon1) * Math.PI / 180;
            return Math.Atan2(Math.Sin(dl) * Math.Cos(p2), Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl)) * 180 / Math.PI;
        }

        public static (double Lat, double Lon) Offset(double lat, double lon, double bearingDeg, double distanceRad)
        {
            double p1 = lat * Math.PI / 180, t = bearingDeg * Math.PI / 180;
            double sinP2 = Math.Sin(p1) * Math.Cos(distanceRad) + Math.Cos(p1) * Math.Sin(distanceRad) * Math.Cos(t);
            double p2 = Math.Asin(Math.Max(-1, Math.Min(1, sinP2)));
            double dl = Math.Atan2(Math.Sin(t) * Math.Sin(distanceRad) * Math.Cos(p1), Math.Cos(distanceRad) - Math.Sin(p1) * sinP2);
            return (p2 * 180 / Math.PI, lon + dl * 180 / Math.PI);
        }

        // The centre (longitude -180..180) and zoom that frame the theatre in a view of widthPx x heightPx.
        public static (double Lat, double Lon, float Zoom) Frame(double latMin, double latMax, double lonMin, double lonMax, double widthPx, double heightPx)
        {
            double centreLat = (latMin + latMax) / 2, centreLon = (lonMin + lonMax) / 2;
            double lon180 = GeoPoint.Lon180(centreLon);
            if (!(widthPx > 0) || !(heightPx > 0))
                return (centreLat, lon180, FallbackZoom);
            double maxX = 0, maxY = 0;
            for (int i = 0; i <= Samples; i++)
            {
                double t = (double)i / Samples, lat = latMin + t * (latMax - latMin), lon = lonMin + t * (lonMax - lonMin);
                foreach (var (pLat, pLon) in new[] { (latMin, lon), (latMax, lon), (lat, lonMin), (lat, lonMax) })
                {
                    var (x, y, near) = Project(pLat, pLon, centreLat, centreLon);
                    if (!near)
                        (x, y) = (1, 1);
                    maxX = Math.Max(maxX, Math.Abs(x));
                    maxY = Math.Max(maxY, Math.Abs(y));
                }
            }
            // (A theatre of no size: a few degrees round its middle.)
            maxX = Math.Max(maxX, 0.02);
            maxY = Math.Max(maxY, 0.02);
            double scale = Math.Min(widthPx * Margin / 2 / (maxX * EarthRadiusM), heightPx * Margin / 2 / (maxY * EarthRadiusM));
            float zoom = Math.Min(MaxZoom, Math.Max(WholeGlobeZoom(widthPx, heightPx), ZoomOfScale(scale)));
            return (centreLat, lon180, zoom);
        }
    }
}
