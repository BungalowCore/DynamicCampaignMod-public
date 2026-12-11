using System;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C2, F3: fast without fewer particles, more if anything, like Windy) The wind particles' engine, Windy's way, with
    // nothing of the game in it: the particles in flat arrays, the wind read from a flat copy of the moment's grid (WindField, bilinear,
    // made once per frame of the overlay: once a game hour), the map's view an affine map of longitude and latitude (ViewAffine, fitted
    // once a frame from three of the map's own projections: the campaign map is equirectangular), and each particle's step of the frame
    // written out as one short strip (Positions, Colours: six vertices, a bright centre line between two transparent edges, so the edge is
    // smoothed) for one mesh drawn into a render texture whose last frames fade (UI/Map/WindStreaks): the trail is the texture's, each
    // particle a single curved streak following the flow with a fading tail. Nothing allocated a frame.
    internal sealed class WindParticles
    {
        // At most this many (a 1920 × 1080 view has AreaPerParticle's share: about 3500; the old arrows were 380 at most).
        public const int MaxCount = 6000, MinCount = 300, VerticesPer = 6, IndicesPer = 12;
        public const double AreaPerParticle = 600;
        // Born for 1.5-3.5 s, fading in over their first FadeInSeconds; drawn at BaseAlpha, a calm wind's fainter (down to CalmAlpha
        // under CalmKn).
        public const double LifeMin = 1.5, LifeSpread = 2, FadeInSeconds = 0.3, BaseAlpha = 0.9, CalmAlpha = 0.35, CalmKn = 10;

        private readonly double[] _lat = new double[MaxCount], _lon = new double[MaxCount], _prevLat = new double[MaxCount], _prevLon = new double[MaxCount];
        private readonly float[] _age = new float[MaxCount], _life = new float[MaxCount];
        private readonly bool[] _dead = new bool[MaxCount];
        private uint _random = 1985;
        // ((Globe map, package 4) Each particle's head as last projected, and the view it was projected with.)
        private readonly double[] _headX = new double[MaxCount], _headY = new double[MaxCount];
        private readonly bool[] _headOk = new bool[MaxCount];
        private ViewAffine _lastView;
        private bool _hasView;

        // The strips: per particle VerticesPer vertices (x, y, 0 in the view's units, y down), and their colours (premultiplied white,
        // RGBA bytes packed as Unity's Color32: the same byte four times).
        public readonly float[] Positions = new float[MaxCount * VerticesPer * 3];
        public readonly uint[] Colours = new uint[MaxCount * VerticesPer];

        // The particles alive (and the strips written) this frame.
        public int Count { get; private set; }

        // ((Globe map, package 4) Births tried, and those that fell off the globe's disc (tried again at the next step): the log.)
        public int Spawns, SpawnsOffDisc;

        // The particles a view this size has (view units squared, one per AreaPerParticle).
        public static int Wanted(double width, double height) => (int)Math.Max(MinCount, Math.Min(MaxCount, width * height / AreaPerParticle));

        // The triangles of the strips (made once: the same for every frame).
        public static int[] Indices()
        {
            var indices = new int[MaxCount * IndicesPer];
            for (int i = 0; i < MaxCount; i++)
            {
                int k = i * VerticesPer, j = i * IndicesPer;
                // (Tail L0 C0 R0, head L1 C1 R1: the two halves of the strip, each two triangles.)
                indices[j] = k; indices[j + 1] = k + 1; indices[j + 2] = k + 3;
                indices[j + 3] = k + 1; indices[j + 4] = k + 4; indices[j + 5] = k + 3;
                indices[j + 6] = k + 1; indices[j + 7] = k + 2; indices[j + 8] = k + 4;
                indices[j + 9] = k + 2; indices[j + 10] = k + 5; indices[j + 11] = k + 4;
            }
            return indices;
        }

        // Everything forgotten: born again in the view at the next step.
        public void Reset()
        {
            Count = 0;
            _hasView = false;
        }

        // One frame: `dt` seconds of drift at `pixelsPerKnotSecond` on screen whatever the zoom; the view `width` × `height` units with
        // `view` mapping places to it; strips `halfWidth` units each side of the line; born within the theatre's latitudes and the field.
        public void Step(WindField field, in ViewAffine view, double width, double height, double dt, double pixelsPerKnotSecond, double halfWidth,
            double latMin, double latMax)
        {
            int wanted = Wanted(width, height);
            for (int i = Count; i < wanted; i++)
                Spawn(i, field, view, width, height, latMin, latMax, true);
            Count = wanted;
            // (Screen pixels per degree east and north: a knot's drift the same on screen in both.)
            double east = Math.Sqrt(view.Ax * view.Ax + view.Ay * view.Ay), north = Math.Sqrt(view.Bx * view.Bx + view.By * view.By);
            // ((Globe map, package 4) On the globe the view's coefficients are pixels a metre of the map:
            // pixels a degree north at the centre for both, a degree east narrowed by each particle's own latitude (below), or streaks far north
            // or south of the centre race east and west.)
            if (view.Sphere)
                east = north = north * GlobeFraming.MetresPerDegree;
            if (east <= 0 || north <= 0)
                return;
            double k = pixelsPerKnotSecond * dt, margin = 8;
            // ((Globe map, package 4) The same view as the last step: the heads kept are this step's tails.)
            bool sameView = _hasView && view.Same(_lastView);
            (_lastView, _hasView) = (view, true);
            float[] pos = Positions;
            uint[] col = Colours;
            for (int i = 0; i < Count; i++)
            {
                _age[i] += (float)dt;
                if (_dead[i] || _age[i] > _life[i])
                {
                    Spawn(i, field, view, width, height, latMin, latMax, false);
                    Degenerate(i);
                    continue;
                }
                // (Longitudes kept in the view's turn: the date line.)
                double turn = 360.0 * Math.Round((_lon[i] - view.Lon0) / 360.0);
                if (turn != 0)
                {
                    _lon[i] -= turn;
                    _prevLon[i] -= turn;
                }
                if (!field.Sample(_lat[i], _lon[i], out float u, out float v))
                {
                    Spawn(i, field, view, width, height, latMin, latMax, false);
                    Degenerate(i);
                    continue;
                }
                _prevLat[i] = _lat[i];
                _prevLon[i] = _lon[i];
                _lat[i] += k * v / north;
                _lon[i] += view.Sphere ? k * u / (east * Math.Max(0.05, Math.Cos(_prevLat[i] * Math.PI / 180))) : k * u / east;
                // ((Globe map, package 4) The tail is last frame's head while the view is unchanged (one projection a particle,
                // not two: the sphere's trigonometry halved while the map stands still); else projected again.)
                double x0, y0;
                if (sameView && _headOk[i])
                    (x0, y0) = (_headX[i], _headY[i]);
                else
                    view.Project(_prevLat[i], _prevLon[i], out x0, out y0);
                view.Project(_lat[i], _lon[i], out double x1, out double y1);
                (_headX[i], _headY[i], _headOk[i]) = (x1, y1, true);
                // ((Globe map, package 4) Behind the globe's horizon a projection is NaN, which no comparison below catches: killed explicitly.)
                if (double.IsNaN(x0) || double.IsNaN(x1) || x1 < -margin || y1 < -margin || x1 > width + margin || y1 > height + margin)
                {
                    Spawn(i, field, view, width, height, latMin, latMax, false);
                    Degenerate(i);
                    continue;
                }
                double speed = Math.Sqrt(u * u + v * v);
                double alpha = BaseAlpha * Math.Min(1, _age[i] / FadeInSeconds) * (speed >= CalmKn ? 1 : CalmAlpha + (1 - CalmAlpha) * speed / CalmKn);
                uint b = (uint)Math.Max(0, Math.Min(255, alpha * 255 + 0.5));
                uint packed = b | (b << 8) | (b << 16) | (b << 24);
                // The strip: across the line by halfWidth (nothing across a step of no length: an empty strip).
                double dx = x1 - x0, dy = y1 - y0, len = Math.Sqrt(dx * dx + dy * dy);
                double nx = len > 1e-6 ? -dy / len * halfWidth : 0, ny = len > 1e-6 ? dx / len * halfWidth : 0;
                int p = i * VerticesPer * 3, c = i * VerticesPer;
                pos[p] = (float)(x0 + nx); pos[p + 1] = (float)(y0 + ny); pos[p + 2] = 0;
                pos[p + 3] = (float)x0; pos[p + 4] = (float)y0; pos[p + 5] = 0;
                pos[p + 6] = (float)(x0 - nx); pos[p + 7] = (float)(y0 - ny); pos[p + 8] = 0;
                pos[p + 9] = (float)(x1 + nx); pos[p + 10] = (float)(y1 + ny); pos[p + 11] = 0;
                pos[p + 12] = (float)x1; pos[p + 13] = (float)y1; pos[p + 14] = 0;
                pos[p + 15] = (float)(x1 - nx); pos[p + 16] = (float)(y1 - ny); pos[p + 17] = 0;
                col[c] = 0; col[c + 1] = packed; col[c + 2] = 0;
                col[c + 3] = 0; col[c + 4] = packed; col[c + 5] = 0;
            }
        }

        // A particle's strip drawn as nothing (all its vertices at one point, transparent).
        private void Degenerate(int i)
        {
            int p = i * VerticesPer * 3, c = i * VerticesPer;
            for (int j = 0; j < VerticesPer * 3; j++)
                Positions[p + j] = 0;
            for (int j = 0; j < VerticesPer; j++)
                Colours[c + j] = 0;
        }

        // Born at a random point of the view (Windy's way: evenly on screen), within the theatre's latitudes and the wind's field; else
        // dead, tried again at the next step. `anyAge`: at any point of its life (the first frame, so they don't all fade in together).
        private void Spawn(int i, WindField field, in ViewAffine view, double width, double height, double latMin, double latMax, bool anyAge)
        {
            view.Unproject(Next() * width, Next() * height, out double lat, out double lon);
            _life[i] = (float)(LifeMin + Next() * LifeSpread);
            _age[i] = anyAge ? (float)(Next() * _life[i]) : 0;
            _dead[i] = double.IsNaN(lat) || double.IsNaN(lon) || lat < latMin || lat > latMax || !field.Sample(lat, lon, out _, out _);
            // ((Globe map, package 4) Off the globe's disc the view gives NaN: dead, born again at the next step; counted for the log.)
            Spawns++;
            if (double.IsNaN(lat))
                SpawnsOffDisc++;
            if (_dead[i])
                lat = lon = 0;
            _lat[i] = _prevLat[i] = lat;
            _lon[i] = _prevLon[i] = lon;
            _headOk[i] = false;
            if (anyAge)
                Degenerate(i);
        }

        // (xorshift32: a frame's thousands of draws, cheaply.)
        private double Next()
        {
            uint x = _random;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _random = x;
            return (x & 0xFFFFFF) / (double)0x1000000;
        }
    }

    // A moment's wind on flat arrays (kn east and north, rows from LatMin north, columns from LonMin east, every Step degrees), read
    // bilinearly as WeatherFrame.WindAt; a longitude in any turn is read in the grid's.
    internal sealed class WindField
    {
        public readonly float[] U, V;
        public double LatMin { get; private set; }
        public double LonMin { get; private set; }
        public double Step { get; private set; }
        public readonly int Rows, Cols;

        public WindField(float[] u, float[] v, double latMin, double lonMin, double step, int rows, int cols)
        {
            U = u;
            V = v;
            LatMin = latMin;
            LonMin = lonMin;
            Step = step;
            Rows = rows;
            Cols = cols;
        }

        // A grid's wind; into `reuse`'s arrays when it is the same size (the overlay's grid every hour), else new ones.
        public static WindField Of(WeatherGrid g, WindField reuse = null)
        {
            int n = g.Rows * g.Cols;
            WindField field = reuse != null && reuse.Rows == g.Rows && reuse.Cols == g.Cols
                ? reuse
                : new WindField(new float[n], new float[n], g.LatMin, g.LonMin, g.StepDeg, g.Rows, g.Cols);
            field.LatMin = g.LatMin;
            field.LonMin = g.LonMin;
            field.Step = g.StepDeg;
            for (int i = 0; i < n; i++)
            {
                field.U[i] = (float)g.Samples[i].WindU;
                field.V[i] = (float)g.Samples[i].WindV;
            }
            return field;
        }

        public bool Sample(double lat, double lon, out float u, out float v)
        {
            double gr = (lat - LatMin) / Step;
            double turned = lon - 360.0 * Math.Floor((lon - LonMin) / 360.0);
            double gc = (turned - LonMin) / Step;
            if (gr < 0 || gc < 0 || gr > Rows - 1 || gc > Cols - 1 || Rows < 2 || Cols < 2)
            {
                u = v = 0;
                return false;
            }
            int r0 = Math.Min(Rows - 2, (int)gr), c0 = Math.Min(Cols - 2, (int)gc);
            float fr = (float)(gr - r0), fc = (float)(gc - c0);
            int a = r0 * Cols + c0, c = a + Cols;
            u = (U[a] * (1 - fc) + U[a + 1] * fc) * (1 - fr) + (U[c] * (1 - fc) + U[c + 1] * fc) * fr;
            v = (V[a] * (1 - fc) + V[a + 1] * fc) * (1 - fr) + (V[c] * (1 - fc) + V[c + 1] * fc) * fr;
            return true;
        }
    }

    // The map's view as an affine map of a place (latitude, longitude in degrees) to the view (x right, y down, in the view's units): fitted
    // from three of the map's own projections (Fit), so its zoom, centre and heading are whatever the map's are. Lon0 is the longitude the
    // fit was made round (a place is taken in its turn nearest it).
    // ((Globe map, package 4) Or, on the globe (Sphere), the exact orthographic view: a place projected
    // on the plane about the projection's centre (Core/Geo/GlobeFraming, the game's MapGeoMath formulas, times the Earth's radius: the map's
    // own metres) and then by the map's MapToViewMatrix, here the A, B, C coefficients (pixels a metre). No fit: on the globe that matrix
    // stays the same on a pan (only the centre moves). Behind the horizon Project gives NaN, off the disc Unproject does.
    internal readonly struct ViewAffine
    {
        public readonly double Ax, Bx, Cx, Ay, By, Cy, Lon0;
        public readonly bool Sphere;
        private readonly GlobeFraming.Centre _centre;

        // (On the globe: the projection centre's latitude; its longitude is Lon0.)
        public double CentreLat => _centre.Lat;

        // ((Globe map, package 4) Exactly the same view (every coefficient, the centre, the mode): what was projected with one holds for
        // the other.)
        public bool Same(in ViewAffine o) =>
            Sphere == o.Sphere && Ax == o.Ax && Bx == o.Bx && Cx == o.Cx && Ay == o.Ay && By == o.By && Cy == o.Cy && Lon0 == o.Lon0 && _centre.Lat == o._centre.Lat;

        public ViewAffine(double ax, double bx, double cx, double ay, double by, double cy, double lon0)
        {
            Ax = ax; Bx = bx; Cx = cx; Ay = ay; By = by; Cy = cy; Lon0 = lon0;
            Sphere = false;
            _centre = default;
        }

        private ViewAffine(double ax, double bx, double cx, double ay, double by, double cy, GlobeFraming.Centre centre)
        {
            Ax = ax; Bx = bx; Cx = cx; Ay = ay; By = by; Cy = cy; Lon0 = centre.Lon;
            Sphere = true;
            _centre = centre;
        }

        // ((Globe map, package 4) The globe's view: its projection's centre and its MapToViewMatrix (Noesis' M11, M12, M21, M22, OffsetX,
        // OffsetY: x = M11 mx + M21 my + OffsetX, y = M12 mx + M22 my + OffsetY).)
        public static ViewAffine OnSphere(double centreLat, double centreLon, double m11, double m12, double m21, double m22, double offsetX, double offsetY) =>
            new ViewAffine(m11, m21, offsetX, m12, m22, offsetY, new GlobeFraming.Centre(centreLat, centreLon));

        // From the view's points of (lat0, lon0), (lat0, lon0 + dLon) and (lat0 + dLat, lon0).
        public static ViewAffine Fit(double lat0, double lon0, double dLat, double dLon, (double X, double Y) at, (double X, double Y) east, (double X, double Y) north)
        {
            double ax = (east.X - at.X) / dLon, ay = (east.Y - at.Y) / dLon;
            double bx = (north.X - at.X) / dLat, by = (north.Y - at.Y) / dLat;
            return new ViewAffine(ax, bx, at.X - ax * lon0 - bx * lat0, ay, by, at.Y - ay * lon0 - by * lat0, lon0);
        }

        // The same map, Lon0 the longitude at the view's point (x, y).
        public ViewAffine CentredAt(double x, double y)
        {
            Unproject(x, y, out _, out double lon);
            return double.IsNaN(lon) ? this : new ViewAffine(Ax, Bx, Cx, Ay, By, Cy, lon);
        }

        public void Project(double lat, double lon, out double x, out double y)
        {
            if (Sphere)
            {
                if (!GlobeFraming.Project(_centre, lat, lon, out double px, out double py))
                {
                    x = y = double.NaN;
                    return;
                }
                (lon, lat) = (px * GlobeFraming.EarthRadiusM, py * GlobeFraming.EarthRadiusM);
            }
            x = Ax * lon + Bx * lat + Cx;
            y = Ay * lon + By * lat + Cy;
        }

        public void Unproject(double x, double y, out double lat, out double lon)
        {
            double det = Ax * By - Bx * Ay;
            // ((Globe map, package 4) On the globe the coefficients are pixels a metre, far smaller than the flat map's pixels a degree.)
            if (Math.Abs(det) < (Sphere ? 1e-24 : 1e-12))
            {
                lat = lon = double.NaN;
                return;
            }
            double px = x - Cx, py = y - Cy;
            lon = (By * px - Bx * py) / det;
            lat = (Ax * py - Ay * px) / det;
            if (Sphere)
                GlobeFraming.Unproject(_centre, lon / GlobeFraming.EarthRadiusM, lat / GlobeFraming.EarthRadiusM, out lat, out lon);
        }

        // The same zoom and heading (the view moved, if at all, only sideways). Within ScaleTolerance of the scale (the
        // largest coefficient): the fit's points come from the map's float maths, a hundredth of a pixel off from frame to frame.
        public const double ScaleTolerance = 1e-4;

        public bool SameScale(in ViewAffine o)
        {
            double scale = Math.Max(Math.Max(Math.Abs(Ax), Math.Abs(Bx)), Math.Max(Math.Abs(Ay), Math.Abs(By)));
            double tolerance = ScaleTolerance * Math.Max(1e-9, scale);
            return Math.Abs(Ax - o.Ax) <= tolerance && Math.Abs(Bx - o.Bx) <= tolerance && Math.Abs(Ay - o.Ay) <= tolerance && Math.Abs(By - o.By) <= tolerance;
        }

        // `linear`'s zoom and heading, with this map's place at the view's point (x, y) put there (Lon0 that place's longitude): the
        // same scale kept exactly across a pan, only the shift taken from the new fit.
        public ViewAffine WithLinearOf(in ViewAffine linear, double x, double y)
        {
            Unproject(x, y, out double lat, out double lon);
            if (double.IsNaN(lon))
                return this;
            return new ViewAffine(linear.Ax, linear.Bx, x - linear.Ax * lon - linear.Bx * lat, linear.Ay, linear.By, y - linear.Ay * lon - linear.By * lat, lon);
        }
    }
}
