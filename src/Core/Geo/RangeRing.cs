using System;

namespace DynamicCampaignMod.Core.Geo
{
    // ((The range ring showed no circle on the globe) A range ring on the sphere, for the campaign globe: the points at the
    // great-circle distance from its centre to the point clicked, as every distance of the campaign is measured (GeoPoint). The game builds its
    // own ring's points in the battle grid of the last mission loaded (GeoPosition.GridCircle), which on the campaign globe is a circle
    // somewhere else, of another size, or none.
    // The first point is the point clicked itself (the bearing from the centre to it), so the ring passes through it exactly; the others go
    // round clockwise. Longitudes come back in -180..180, as the game's renderer takes them.
    public static class RangeRing
    {
        // As many as the game's own ring has (RingDrawing.Render: ctx.Polygon(128)).
        public const int Vertices = 128;

        // The ring's radius, centre to edge.
        public static double RadiusNm(GeoPoint centre, GeoPoint edge) => GeoPoint.DistanceNm(centre, edge);

        // Its point `i` of Vertices (0: the edge's own bearing). `radiusNm` and `firstBearingDeg` worked out once a ring by the caller
        // (RadiusNm, GeoPoint.BearingDeg).
        public static GeoPoint Vertex(GeoPoint centre, double radiusNm, double firstBearingDeg, int i)
        {
            GeoPoint at = GeoPoint.Offset(centre, firstBearingDeg + 360.0 * i / Vertices, radiusNm);
            return new GeoPoint(at.Lat, GeoPoint.Lon180(at.Lon));
        }
    }
}
