using System.Collections.Generic;

namespace DynamicCampaignMod.Core.State
{
    // One of the campaign map's drawings (the game's drawing tools on it: UI/Map/DrawingTools), kept with the campaign
    // (0.19.1: map drawings are saved). What it is (Kind: Marker, RelativeMarker, Ruler, Ring, Polygon, Text), its
    // colour (the game's DrawingColorPreset, by name), where it is (Lat, Lon: the game's own coordinates; a relative
    // marker's or an anchored text's offset from its anchor, OffLat, OffLon), and the drawings it hangs on, by their index
    // in CampaignState.Drawings (a relative marker's or a text's anchor, RelTo; a ruler's ends, a ring's centre and edge,
    // A and B; a polygon's corners, Points), so that drawings sharing a point share it again once loaded.
    internal sealed class MapDrawing
    {
        public string Kind;
        public string Color;
        public double Lat, Lon, OffLat, OffLon;
        public int RelTo = -1, A = -1, B = -1;
        public readonly List<int> Points = new List<int>();
        // A text's.
        public string Text, HorizontalAnchor, VerticalAnchor, SizeMode, Font;
        public float FontSize, GeoFontSizeMeters;
        public bool Locked;
        // A ruler's.
        public bool ShowHeading, Splittable;
        public string DistanceLocation;
    }
}
