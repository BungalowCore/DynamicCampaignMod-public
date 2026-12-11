using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using MapControl;
using NColor = Noesis.Color;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, package 3, second part) The sea lanes on the globe, drawn by the game's own line renderer: one
    // slot a piece of a stroke (a stretch of one lane's track in one state), from the strokes LaneLayer makes (Stroke), so the colours, widths, spacing and order stay the lanes' own. Built when LaneLayer hands them over: a new network
    // (Lanes.Version) or a stretch that changed state (Lanes.Revision), a few times a game hour; never on a zoom or a pan.
    // - Tracks that share water: each moved across its lane's way by its offset on the ground (Core/Sim/Lanes/LaneGeoTracks, the cosine of the
    //   latitude counted), GapNm apart (always 1 nm apart; nothing is
    //   redrawn on a zoom). Offsets false: every track on its centreline. Worked out once a stroke and kept on it (an unchanged
    //   lane keeps its stroke over a Revision).
    // - ((Package 3) Where tracks are collapsed onto one line (the water too narrow, or none), one lane's leg is drawn, ours first
    //   (LaneGeoTracks.DropShared), as the flat texture drew one: stacked, the dashes of several lanes made one solid, brighter line.)
    // - The dots: short dashes with today's spacing rule by state (close
    //   for secure, wider for contested, widest for interdicted): each dash was 1.6 line widths long, the gap between two the gap between
    //   the flat map's dots (the stroke's spacing less its dot; LaneGeoTracks.DashPx, removed). (Replaced by the globe's own look below:
    //   dashes 5 px, gaps 4, 8 and 16 px.) The
    //   dashes slide along a lane while panning (the game measures them in screen pixels from each visible run's start).
    //   Dashes false: solid lanes, the state shown by colour only, the cheapest look (the game draws a dash pattern dash by dash every
    //   frame).
    // - The enemy's under ours (EnemyLanesLayer 90, OurLanesLayer 91), both under the airlifts and the corridor band ("lanes-air", 92).
    // ((Packages 3 to 5: the rail and sea supply lines were far too thick; thin dashes, chosen at real
    // pixel size) The lanes' own look on the globe, in pixels ON SCREEN (GlobeShapes turns widths into what the game gets:
    // GlobeLines.WidthScale), no longer the flat map's widths and spacing (LaneLayer's 2.5 : 2 x SupplyChain.WidthShareOf, spacing 2, 3.5, 6
    // widths: a trunk 4 px handed over, about 7 px on screen with dashes about 10 long):
    // - about 2 px thick for our trunks (OurPx), the enemy's TheirPx; feeders FeederShare of that, other lanes OtherShare. Under the
    //   renderer's least width (1 handed over, about 1 / WidthScale on screen) a thinner lane is drawn at that least width with its alpha
    //   lowered to the same ink (GlobeLines.ThinAlpha): our feeders and the enemy's read thinner by being fainter;
    // - dashes DashPx long, the gaps by state as before (close secure, wider contested, widest interdicted): SecureGapPx, ContestedGapPx,
    //   InterdictedGapPx. Lengths along a line come out as handed (measured on in-game screenshots), so they go over as they are.
    internal static class GlobeLanes
    {
        public static readonly bool Dashes = true, Offsets = true;
        // The tracks' spacing on the ground (0.25.1 TEST 3, "look at Faslane": 1 nm).
        public static readonly double GapNm = 1;
        // (The look, screen pixels; the knobs for the lanes alone.)
        // (The shares lower, so trunk > plain > feeder still shows where the plain and the feeders fall to the
        // renderer's least width and the difference is carried by their alpha alone.)
        public static readonly double OurPx = 2.0, TheirPx = 1.6, FeederShare = 0.45, OtherShare = 0.7;
        public static readonly double DashPx = 5, SecureGapPx = 4, ContestedGapPx = 8, InterdictedGapPx = 16;
        private static int _logs;

        // A stroke's width on screen: its side's, times its role's share.
        public static double WidthPx(bool ours, LaneRole role) =>
            (ours ? OurPx : TheirPx) * (role == LaneRole.Trunk || role == LaneRole.TopUp ? 1 : role == LaneRole.Feeder ? FeederShare : OtherShare);

        private static int RoleRank(LaneRole role) => role == LaneRole.Trunk || role == LaneRole.TopUp ? 0 : role == LaneRole.Feeder ? 2 : 1;

        // The gap between two dashes by the stretch's state.
        public static double GapPx(LaneCondition condition) =>
            condition == LaneCondition.Secure ? SecureGapPx : condition == LaneCondition.Contested ? ContestedGapPx : InterdictedGapPx;

        // A stretch of a lane's track in one state: its centreline (continuous longitudes), each point's offset across the line in tracks (+ to
        // the left of its way) with the lane's way and the water either side there (Core/Sim/Lanes/LaneTracks; null: on the centreline), its
        // dashes' colour (straight alpha); its lane's role and its state (its width and gaps on the globe: WidthPx, GapPx); ours or the enemy's.
        public sealed class Stroke
        {
            public double[] Lat, Lon, Units, TanLon, TanLat, RoomLeft, RoomRight;
            public byte R, G, B, A;
            public LaneRole Role;
            public LaneCondition Condition;
            public bool Ours;
            // ((Globe map, package 3) Its track on the ground (LaneGeoTracks.OffsetFlagged), made once: an unchanged lane keeps its
            // stroke over a Revision, so only the changed lanes are worked out again.)
            internal double[] GeoLat, GeoLon;
            internal bool[] GeoCollapsed;
        }

        public static void Set(IEnumerable<Stroke> strokes, int revision)
        {
            // ((Package 3) Ours first: where collapsed tracks of one colour share a line, ours are kept.)
            var ordered = new List<Stroke>();
            var theirs = new List<Stroke>();
            foreach (Stroke stroke in strokes)
                if (stroke?.Lat != null && stroke.Lat.Length >= 2 && stroke.Lon?.Length == stroke.Lat.Length)
                    (stroke.Ours ? ordered : theirs).Add(stroke);
            // (Within each side the stronger first (trunks and top-ups, then plain lanes, then feeders; a stable sort),
            // so where tracks collapse onto one leg the stroke kept is the strongest.)
            ordered = ordered.OrderBy(s => RoleRank(s.Role)).ToList();
            ordered.AddRange(theirs.OrderBy(s => RoleRank(s.Role)));
            var tracks = new List<(double[] Lat, double[] Lon, bool[] Collapsed, uint Colour)>(ordered.Count);
            int given = 0;
            foreach (Stroke stroke in ordered)
            {
                if (stroke.GeoLat == null)
                {
                    if (Offsets && stroke.Units != null)
                        (stroke.GeoLat, stroke.GeoLon, stroke.GeoCollapsed) = LaneGeoTracks.OffsetFlagged(stroke.Lat, stroke.Lon, stroke.Units, stroke.TanLon, stroke.TanLat, stroke.RoomLeft, stroke.RoomRight, GapNm);
                    else
                        (stroke.GeoLat, stroke.GeoLon, stroke.GeoCollapsed) = (stroke.Lat, stroke.Lon, null);
                }
                uint colour = ((uint)stroke.A << 24) | ((uint)stroke.R << 16) | ((uint)stroke.G << 8) | stroke.B;
                tracks.Add((stroke.GeoLat, stroke.GeoLon, stroke.GeoCollapsed, colour));
                given += stroke.GeoLat.Length;
            }
            var shapes = new List<GlobeShape>();
            int points = 0, kept = 0;
            foreach (var (index, lat, lon) in LaneGeoTracks.DropShared(tracks))
            {
                Stroke stroke = ordered[index];
                // (Its width on screen; thinner than the renderer's least, fainter instead: GlobeLines.ThinAlpha.)
                double width = WidthPx(stroke.Ours, stroke.Role);
                NColor colour = NColor.FromArgb((byte)System.Math.Round(stroke.A * GlobeLines.ThinAlpha(width)), stroke.R, stroke.G, stroke.B);
                MapStroke look = MapStroke.From(colour, colour, (float)width);
                if (Dashes)
                    (look.DashLength, look.GapLength) = ((float)DashPx, (float)GapPx(stroke.Condition));
                var shape = new GlobeShape { Points = GlobeLines.Points(lat, lon), Stroke = look, Layer = stroke.Ours ? GlobeLines.OurLanesLayer : GlobeLines.EnemyLanesLayer };
                points += shape.Points.Count;
                kept += lat.Length;
                shapes.Add(shape);
            }
            GlobeLines.Lanes.Set(shapes);
            if (_logs++ < 6)
                Plugin.Log.LogInfo($"Globe lanes: {ordered.Count} strokes in {shapes.Count} pieces, {points.ToString("N0", CultureInfo.InvariantCulture)} points handed to the game "
                                   + $"(Revision {revision}; collapsed legs drawn once: {System.Math.Max(0, given - kept)} of {given} track points left out; "
                                   + $"our trunks {OurPx:0.#} px on screen (handed x{GlobeLines.WidthScale:0.##}), the enemy's {TheirPx:0.#}, feeders x{FeederShare:0.##}; "
                                   + $"{(Dashes ? $"dashes {DashPx:0.#} px, gaps {SecureGapPx:0.#}/{ContestedGapPx:0.#}/{InterdictedGapPx:0.#} px by state" : "SOLID")}, tracks {(Offsets ? $"{GapNm:0.#} nm apart" : "ON THEIR CENTRELINE")}).");
        }

        internal static void Forget() => _logs = 0;
    }
}
