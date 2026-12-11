using System;
using System.Collections.Generic;
using System.Globalization;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using MapControl;
using UnityEngine;
using NColor = Noesis.Color;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, package 3, second part) The land front on the globe, from what FrontLayer hands it (Set,
    // SetBorders), drawn by the game's own line renderer, and its glow draped on the sphere:
    // - the line's core, a thin dark line (CorePx), and either side of it a thin line in that side's colour, SideGapPx off it (plus a soft
    //   glow: the dark core, a thin blue line on our side and a thin red one on theirs, and the soft glow);
    //   the side lines kept SideGapPx off on the screen by being made again at each settled zoom step (GlobeLines.FadePpd), never during a zoom;
    // - the glow either side, painted on the globe (GlobeDrape.FrontGlow: a ribbon of vertex colours GlowDeg of arc wide, its side's colour
    //   fading out; Core/Geo/SphereGrid.LineRibbon): in degrees, so it gets wider as one zooms in. Made when the line
    //   changes (OwnerVersion, at most every 0.5 s real time as FrontLayer builds it), never on a zoom;
    // - where a side attacks across the line this hour, small arrowheads on its side pointing at the defender, only zoomed in
    //   (FrontCounters.Teeth, as the flat teeth), made again at each settled zoom step;
    // - the country borders as one-pixel lines, fainter, their
    //   alpha FrontCounters.BorderOpacity at the settled zoom times BorderFaint;
    // - the corps outlines redrawn on the globe as dashed outlines that follow the curve,
    //   their name tabs kept as they are (FrontLayer's: still opening the corps card); the flat hull is hidden on the globe.
    // Each part one GlobeShapes source (GlobeLines.Borders, Front (core and side lines), Heads (arrowheads), Brackets), hidden and shown with
    // the land war's layer (the corps outlines not by the test menu's front line switch).
    internal static class GlobeFront
    {
        // --- The switches ---
        public static readonly bool ShowBorders = true, Teeth = true, Outlines = true, Glow = true;
        // --- The looks ---
        public static readonly float CorePx = 1.2f, SidePx = 1f, BorderPx = 1f, OutlinePx = 1.6f;
        public static readonly double SideGapPx = 2.5, ToothSpacingPx = 14, ToothSizePx = 3.5, ToothGapPx = 4.5, BorderFaint = 0.8, GlowDeg = 0.12, GlowAlpha = 0.45;
        public static readonly int MostArrowheads = 600;
        // (The flat texture's core and borders' inks.)
        private static readonly NColor CoreInk = NColor.FromArgb(220, 0x10, 0x14, 0x18), BorderInk = NColor.FromArgb(255, 0x22, 0x24, 0x28);

        private static FrontLines _lines;
        private static Dictionary<long, byte> _attacks = new Dictionary<long, byte>();
        private static (byte R, byte G, byte B, byte A)[] _sides = new (byte, byte, byte, byte)[0];
        private static LandBorders.Lines _borders;
        private static bool _bordersShown = true, _hidden, _glowShown;
        private static double _ppd = double.NaN;
        // The core's shapes and each chain's thinned points (for its side lines), made with the line.
        private static readonly List<GlobeShape> _core = new List<GlobeShape>();
        private static readonly List<(double[] Lat, double[] Lon, bool Closed, byte Left, byte Right)> _thinned = new List<(double[], double[], bool, byte, byte)>();
        private static List<GlobeShape> _borderShapes = new List<GlobeShape>(), _bracketShapes = new List<GlobeShape>();
        private static List<(NColor Edge, NColor Hull)> _bracketBases = new List<(NColor, NColor)>();
        private static double _bracketFade = 1;
        private static int _logs;

        // (FrontLayer.Refresh) The line, the hour's attacks and each side's colour by side index.
        public static void Set(FrontLines lines, Dictionary<long, byte> attacks, (byte R, byte G, byte B, byte A)[] sides)
        {
            // (The hour's attacks alone: only the arrowheads made again, not the core nor the glow.)
            bool newLine = !ReferenceEquals(lines, _lines) || _core.Count == 0;
            _lines = lines;
            _attacks = attacks ?? new Dictionary<long, byte>();
            _sides = sides ?? new (byte, byte, byte, byte)[0];
            if (!newLine)
            {
                BuildHeads();
                return;
            }
            _core.Clear();
            _thinned.Clear();
            if (lines != null)
                foreach (FrontLines.Chain chain in lines.Chains)
                {
                    var (lat, lon) = GlobePath.Thin(chain.Lat, chain.Lon, GlobeLines.ThinDeg);
                    _thinned.Add((lat, lon, chain.Closed, chain.Left, chain.Right));
                    var (cLat, cLon) = Closed(lat, lon, chain.Closed);
                    MapStroke core = MapStroke.From(CoreInk, CoreInk, CorePx);
                    _core.Add(new GlobeShape { Points = GlobeLines.Points(cLat, cLon), Stroke = core, Layer = GlobeLines.FrontCoreLayer });
                }
            BuildSides();
            BuildHeads();
            BuildGlow();
        }

        // (FrontLayer.Refresh) The country borders; nothing done unless they or the switch changed.
        public static void SetBorders(LandBorders.Lines borders, bool shown)
        {
            if (ReferenceEquals(borders, _borders) && shown == _bordersShown)
                return;
            _borders = borders;
            _bordersShown = shown;
            var shapes = new List<GlobeShape>();
            if (borders != null && ShowBorders)
                foreach (LandBorders.Line line in borders.All)
                {
                    if (line.Lat.Length < 2)
                        continue;
                    var (lat, lon) = Closed(line.Lat, line.Lon, line.Closed);
                    shapes.Add(new GlobeShape { Points = GlobeLines.Points(lat, lon), Layer = GlobeLines.BordersLayer, Shown = shown });
                }
            _borderShapes = shapes;
            BorderLook(force: true);
            GlobeLines.Borders.Set(_borderShapes);
        }

        // (FrontLayer.Frame, every frame on the globe) The zoom the parts that follow it are made for (GlobeLines.FadePpd: it changes once after a
        // zoom has settled): the borders' alpha restyled, the side lines and arrowheads made again; else a compare.
        public static void Zoom(double ppd)
        {
            if (ppd == _ppd || !(ppd > 0))
                return;
            _ppd = ppd;
            // ((Package 3)The borders handed over again only when their alpha changed.)
            if (BorderLook())
                GlobeLines.Borders.Restyle();
            BuildSides();
            BuildHeads();
        }

        // The land war's layer hidden (the deployment scene: every part) or the test menu's front line switch (the line, its arrowheads, the
        // borders and the glow; the corps outlines are not the line's: package 3): their slots emptied, the glow off.
        public static void Hide(bool layerHidden, bool lineHidden)
        {
            bool hidden = layerHidden || lineHidden;
            GlobeLines.Brackets.Hidden = layerHidden;
            if (hidden == _hidden)
                return;
            _hidden = hidden;
            GlobeLines.Front.Hidden = GlobeLines.Heads.Hidden = GlobeLines.Borders.Hidden = hidden;
            ShowGlow();
        }

        // (FrontLayer.FillBrackets on the globe) The corps outlines: each a faint fill and a dashed edge in its side's colours, its hull's points
        // put back on the ground (the bracket's pixels at its own half-step scale, from its anchor: CorpsBracket.Ppd, x east, y down).
        public static void SetBrackets(List<CorpsBracket> brackets, NColor ourEdge, NColor enemyEdge, NColor ourHull, NColor enemyHull)
        {
            var shapes = new List<GlobeShape>();
            var bases = new List<(NColor Edge, NColor Hull)>();
            if (Outlines && brackets != null)
                foreach (CorpsBracket b in brackets)
                {
                    if (b.Outline.Count < 3 || !(b.Ppd > 0))
                        continue;
                    int n = b.Outline.Count;
                    var lat = new double[n + 1];
                    var lon = new double[n + 1];
                    for (int i = 0; i <= n; i++)
                    {
                        var (x, y) = b.Outline[i % n];
                        (lat[i], lon[i]) = (b.Anchor.Lat - y / b.Ppd, b.Anchor.Lon + x / b.Ppd);
                    }
                    var points = GlobeLines.Points(lat, lon);
                    NColor edge = b.Ours ? ourEdge : enemyEdge, hull = b.Ours ? ourHull : enemyHull;
                    shapes.Add(new GlobeShape { Points = points, Layer = GlobeLines.BracketsLayer });
                    shapes.Add(new GlobeShape { Points = points, Polygon = true, Layer = GlobeLines.BracketsLayer });
                    bases.Add((edge, hull));
                }
            _bracketShapes = shapes;
            _bracketBases = bases;
            BracketLook();
            GlobeLines.Brackets.Set(_bracketShapes);
        }

        // (FrontLayer, each frame) The outlines' alpha: whole, or 0 under the test menu's switch (since the land unit plates' part 2 only the
        // selected and hovered corps have one, at any zoom); restyled only when it changes.
        public static void BracketFade(double fade)
        {
            if (fade == _bracketFade)
                return;
            _bracketFade = fade;
            BracketLook();
            GlobeLines.Brackets.Restyle();
        }

        internal static void Forget()
        {
            (_lines, _borders, _ppd, _hidden, _bordersShown, _bracketFade, _logs) = (null, null, double.NaN, false, true, 1, 0);
            (_borderAlpha, _headLogs, _glowLogs) = (-1, 0, 0);
            _attacks = new Dictionary<long, byte>();
            _core.Clear();
            _thinned.Clear();
            _borderShapes = new List<GlobeShape>();
            _bracketShapes = new List<GlobeShape>();
            _bracketBases = new List<(NColor, NColor)>();
            GlobeDrape.FrontGlow(null, null, false);
            _glowShown = false;
        }

        // ---------------------------------------------------------------------------------------------------------------------------------

        // A closed line's points with its first again at the end (a polyline of the game's is open).
        private static (double[] Lat, double[] Lon) Closed(double[] lat, double[] lon, bool closed)
        {
            if (!closed || lat.Length < 3)
                return (lat, lon);
            var cLat = new double[lat.Length + 1];
            var cLon = new double[lon.Length + 1];
            Array.Copy(lat, cLat, lat.Length);
            Array.Copy(lon, cLon, lon.Length);
            (cLat[lat.Length], cLon[lon.Length]) = (lat[0], lon[0]);
            return (cLat, cLon);
        }

        private static NColor SideColour(byte side, out bool known)
        {
            known = side < _sides.Length;
            (byte R, byte G, byte B, byte A) c = known ? _sides[side] : ((byte)0, (byte)0, (byte)0, (byte)0);
            return NColor.FromArgb(c.A, c.R, c.G, c.B);
        }

        // The borders' look at the present zoom; whether their alpha changed.
        private static float _borderAlpha = -1;

        private static bool BorderLook(bool force = false)
        {
            double ppd = double.IsNaN(_ppd) ? FrontCounters.BorderFullPpd : _ppd;
            float alpha = (float)(FrontCounters.BorderOpacity(ppd) * BorderFaint);
            if (alpha == _borderAlpha && !force)
                return false;
            _borderAlpha = alpha;
            foreach (GlobeShape shape in _borderShapes)
            {
                MapStroke look = MapStroke.From(BorderInk, BorderInk, BorderPx);
                look.A = look.NightA = alpha;
                shape.Stroke = look;
            }
            return true;
        }

        // Each outline's edge (dashed "6,3" as the flat hull's) and fill in its side's colours times the fade.
        private static void BracketLook()
        {
            float fade = (float)Math.Max(0, Math.Min(1, _bracketFade));
            for (int k = 0; k + 1 < _bracketShapes.Count && k / 2 < _bracketBases.Count; k += 2)
            {
                var (edge, hull) = _bracketBases[k / 2];
                MapStroke dashed = MapStroke.From(edge, edge, OutlinePx, fade);
                (dashed.DashLength, dashed.GapLength) = GlobePath.DashPx("6,3", OutlinePx);
                _bracketShapes[k].Stroke = dashed;
                MapFill fill = MapFill.From(hull);
                fill.A *= fade;
                _bracketShapes[k + 1].Fill = fill;
            }
        }

        // The line's shapes at the present zoom: the core (made with the line) and the side lines SideGapPx off (made on a new line or a settled
        // zoom step). ((Package 3)Each chain thinned first to half a pixel at that zoom: the side lines' loops at tight bends cut,
        // and fewer points re-projected on every pan.)
        private static void BuildSides()
        {
            var shapes = new List<GlobeShape>(_core);
            double ppd = double.IsNaN(_ppd) ? FrontCounters.LineFullPpd : _ppd;
            double nmPerPx = 60 / ppd;
            int points = 0;
            foreach (GlobeShape core in _core)
                points += core.Points.Count;
            foreach (var (lat, lon, closed, left, right) in _thinned)
            {
                var (tLat, tLon) = GlobePath.Thin(lat, lon, Math.Max(GlobeLines.ThinDeg, 0.5 / ppd));
                foreach (var (side, sign) in new[] { (left, 1), (right, -1) })
                {
                    NColor colour = SideColour(side, out bool known);
                    if (!known)
                        continue;
                    var (sLat, sLon) = GlobePath.Beside(tLat, tLon, sign * SideGapPx * nmPerPx, closed);
                    (sLat, sLon) = Closed(sLat, sLon, closed);
                    var shape = new GlobeShape { Points = GlobeLines.Points(sLat, sLon), Stroke = MapStroke.From(colour, colour, SidePx), Layer = GlobeLines.FrontSideLayer };
                    points += shape.Points.Count;
                    shapes.Add(shape);
                }
            }
            GlobeLines.Front.Set(shapes);
            if (_logs++ < 6)
                Plugin.Log.LogInfo($"Globe front: {_core.Count} chains, {points.ToString("N0", CultureInfo.InvariantCulture)} points with the side lines, borders {_borderShapes.Count} lines; "
                                   + $"made for {ppd:0.#} px a degree.");
        }

        // The arrowheads at the present zoom (their own source, GlobeLines.Heads: made again with the hour's attacks without the line).
        // ((Package 3)The cap thins them evenly: the attacked length of every chain summed first, the spacing raised to
        // that length / MostArrowheads when the pixels' spacing would give more, for every chain alike; never more than the cap.)
        private static int _headLogs;

        private static void BuildHeads()
        {
            var shapes = new List<GlobeShape>();
            double ppd = double.IsNaN(_ppd) ? FrontCounters.LineFullPpd : _ppd;
            double nmPerPx = 60 / ppd;
            if (Teeth && _lines != null && _attacks.Count > 0 && FrontCounters.Teeth(ppd))
            {
                Func<int, int> AttackerOf(FrontLines.Chain chain) => s =>
                {
                    var (a, b) = _lines.Pairs[chain.Pair[Math.Min(s, chain.Pair.Length - 1)]];
                    if (!_attacks.TryGetValue(FrontLines.PairKey(a, b), out byte by))
                        return 0;
                    return by == chain.Left ? 1 : by == chain.Right ? -1 : 0;
                };
                double attacked = 0;
                int stretches = 0;
                foreach (FrontLines.Chain chain in _lines.Chains)
                {
                    Func<int, int> attacker = AttackerOf(chain);
                    attacked += GlobePath.AttackedNm(chain.Lat, chain.Lon, chain.Closed, attacker);
                    stretches += GlobePath.AttackedStretches(Math.Min(chain.Lat.Length, chain.Lon.Length), chain.Closed, attacker);
                }
                // (A head aside for each stretch: the count starts again after a gap, so each stretch may bring one more.)
                double spacing = Math.Max(ToothSpacingPx * nmPerPx, attacked / Math.Max(1, MostArrowheads - stretches));
                foreach (FrontLines.Chain chain in _lines.Chains)
                {
                    Func<int, int> attacker = AttackerOf(chain);
                    foreach (var (hLat, hLon, segment) in GlobePath.Arrowheads(chain.Lat, chain.Lon, chain.Closed, attacker, spacing,
                                                                              ToothSizePx * nmPerPx, ToothGapPx * nmPerPx, MostArrowheads - shapes.Count))
                    {
                        NColor colour = SideColour(attacker(segment) > 0 ? chain.Left : chain.Right, out _);
                        shapes.Add(new GlobeShape { Points = GlobeLines.Points(hLat, hLon), Stroke = MapStroke.From(colour, colour, 1.5f), Layer = GlobeLines.FrontTeethLayer });
                    }
                }
                if (_headLogs++ < 6)
                    Plugin.Log.LogInfo($"Globe front: {shapes.Count} arrowheads along {attacked:0} nm attacked, one every {spacing:0.0} nm"
                                       + $"{(spacing > ToothSpacingPx * nmPerPx + 1e-9 ? $" (raised from {ToothSpacingPx * nmPerPx:0.0} nm by the cap of {MostArrowheads})" : "")}.");
            }
            GlobeLines.Heads.Set(shapes);
        }

        // The glow's ribbons for the line (made with it, never on a zoom), handed to the drape.
        private static void BuildGlow()
        {
            if (!Glow || _lines == null)
            {
                GlobeDrape.FrontGlow(null, null, false);
                return;
            }
            var mesh = new SphereMesh();
            foreach (var (lat, lon, closed, left, right) in _thinned)
                foreach (var (side, sign) in new[] { (left, 1), (right, -1) })
                    if (side < _sides.Length && side < 127)
                        SphereGrid.LineRibbon(mesh, lat, lon, closed, GlowDeg, sign, (byte)(2 * side + 1), (byte)(2 * side));
            var colours = new Color32[Math.Min(255, 2 * _sides.Length)];
            for (int i = 0; i < colours.Length; i++)
            {
                var c = _sides[i / 2];
                colours[i] = new Color32(c.R, c.G, c.B, i % 2 == 1 ? (byte)Math.Round(c.A * GlowAlpha) : (byte)0);
            }
            _glowShown = true;
            if (_glowLogs++ < 3)
                Plugin.Log.LogInfo($"Globe front: the glow draped ({mesh.VertexCount} vertices, {mesh.Triangles.Count / 3} triangles, {GlowDeg:0.##} degrees wide).");
            GlobeDrape.FrontGlow(mesh, colours, !_hidden);
        }

        private static int _glowLogs;

        private static void ShowGlow() => GlobeDrape.FrontGlow(null, null, Glow && _glowShown && !_hidden, keep: true);
    }
}
