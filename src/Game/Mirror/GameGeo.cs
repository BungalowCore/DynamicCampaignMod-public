using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Game.Session;
using SeaPower;
using MapLocation = MapControl.Location;

namespace DynamicCampaignMod.Game.Mirror
{
    // Positions between the campaign and the game. The campaign's longitudes run on past 180 across the date line
    // (Pearl Harbor 202); the game, its map and its missions take -180..180 (GeoPoint.Lon180). The map places
    // each element within 180° of its centre (MapBase.ConstrainedLongitude), which only works from -180..180.
    // What the game hands back is put into the theatre again (GeoBounds.Continuous).
    internal static class GameGeo
    {
        public static GeoPosition Position(GeoPoint p) => new GeoPosition(p.Lat, GeoPoint.Lon180(p.Lon));

        public static MapLocation Location(GeoPoint p) => new MapLocation(p.Lat, GeoPoint.Lon180(p.Lon));

        // A point of a line drawn from `from` (the line's first point): in the game's longitudes, but counted on from
        // `from`'s so the line doesn't jump a full turn at the date line. The map draws a polyline shifted by its first
        // point's offset alone (MapPath.GetLongitudeOffset): from -163, a point at 115 must be given as -245 (Core RouteLine).
        // (0.22.1, the players' "the route from Pearl Harbor goes east") Built field by field: the
        // GeoPosition(lat, lon) constructor runs Utils.WrapAngle on the longitude, which folded -245 back to 115 and undid all
        // of this, so every leg across 180° was drawn the long way round. The map's Location(GeoPosition) takes _longitude as
        // it is. Never build a value that must stay unwrapped with that constructor.
        public static GeoPosition PositionAlong(GeoPoint from, GeoPoint p) => Unwrapped(p.Lat, RouteLine.LonAlong(from, p));

        // A GeoPosition with the longitude exactly as given (see PositionAlong).
        public static GeoPosition Unwrapped(double lat, double lon) => new GeoPosition { _latitude = lat, _longitude = lon };

        public static GeoPoint FromGame(double lat, double lon) =>
            new GeoPoint(lat, CampaignSession.Sim?.State.Definition.bounds.Continuous(lon) ?? lon);
    }
}
