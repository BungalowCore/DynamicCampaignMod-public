using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using MapControl;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using GeoPosition = SeaPower.GeoPosition;
using NColor = Noesis.Color;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, package 2: outside the theatre darkened, with the edge line) The theatre's hairline on the globe,
    // stroked by the game's own GPU line renderer, the one that draws its latitude and longitude lines (MapGraticule: ctx.Polyline(64)). Not
    // in GlobeDrape's mesh: a line list is never culled and the map camera has no depth buffer,
    // so the edge's far half would cross the near side of the globe; the game's renderer clips at the horizon (OrthoPolylineProjectSystem),
    // draws great circles between points close enough to follow a parallel (EdgeRing, a point a degree), and keeps one pixel at every zoom.
    // the edge's colour, day and night the same. Its points never change: Render runs once, when the overlay first
    // collects it (a static source; never marked dirty again), so it costs nothing per frame or per pan.
    // DarkenByGame (GlobeDrape's switch, the fallback only): the world outside darkened by the game too, as the battle's play area
    // (PlayAreaViewModel: one inverted polygon, layer 64), in place of GlobeDrape's darkening and shadow (no inner shadow then).
    internal sealed class GlobeOutline : MapRenderable
    {
        private static readonly NColor Hairline = NColor.FromArgb(115, 0xC8, 0xD0, 0xD8), Beyond = NColor.FromArgb(140, 9, 12, 19);
        private readonly List<GeoPosition> _ring = new List<GeoPosition>();
        private readonly bool _darken;

        public GlobeOutline(GeoBounds theatre, bool darken)
        {
            _darken = darken;
            foreach (var (lat, lon) in SphereGrid.EdgeRing(theatre.latMin, theatre.latMax, theatre.lonMin, theatre.lonMax, 1))
                _ring.Add(new GeoPosition(lat, lon > 180 ? lon - 360 : lon));
            // (A polyline is open: closed back on its first point. The inverted polygon closes itself; the extra point is harmless there.)
            _ring.Add(_ring[0]);
        }

        public int Points => _ring.Count;

        protected override void Render(MapRenderContext ctx)
        {
            MapStroke stroke = MapStroke.From(Hairline, Hairline, 1f);
            if (_darken)
            {
                MapFill fill = MapFill.From(Beyond);
                fill.Invert = true;
                ctx.Polygon(64).Stroke(in stroke).Fill(in fill).Pickable(false).Vertices(_ring);
            }
            else
                ctx.Polyline(64).Stroke(in stroke).Pickable(false).Vertices(_ring);
        }
    }
}
