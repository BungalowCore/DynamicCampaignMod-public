using System;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C1) The weather model's random parts, all pure functions of the seed and the coordinates (no state, no stepping): the same
    // value at a point whether a battle asks, the overlay's grid samples it or a forecast looks ahead.
    internal static class WeatherNoise
    {
        // The fields drawn together at each place (one lattice, independent values per field): 0-1 the wind's random part east and
        // north, 2 moisture (rain, cloud, pressure), 3 fog and thunder (fog only without rain, thunder only with it), 4 the cold (snow).
        public const int Fields = 5;
        public const int WindEast = 0, WindNorth = 1, Moisture = 2, FogThunder = 3, Cold = 4;

        // The lattice spacing (degrees, about 300 nm), its evolution time (hours) and the flow noise's reset period (hours).
        public const double ScaleDeg = 5, EvolveHours = 30, CycleHours = 24;
        // The share of the steering flow the noise drifts with (WeatherModel.Steering): its features move east in the westerlies, west in
        // the trades. (Under 1: a pattern moving with a latitude-dependent flow shears; over a 24 h cycle this keeps it readable.)
        public const double Drift = 0.7;

        // 4096 standard-normal values (the exact quantiles, so their spread is exactly N(0,1)), picked by hash bits.
        private static readonly double[] Gauss = BuildGauss();

        private static double[] BuildGauss()
        {
            var g = new double[4096];
            for (int i = 0; i < g.Length; i++)
                g[i] = InvPhi((i + 0.5) / g.Length);
            return g;
        }

        // SplitMix64's finaliser.
        public static ulong Mix(ulong x)
        {
            unchecked
            {
                x += 0x9E3779B97F4A7C15UL;
                x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
                x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
                return x ^ (x >> 31);
            }
        }

        public static ulong Hash(ulong seed, long a, long b = 0, long c = 0, long d = 0)
        {
            unchecked
            {
                ulong h = Mix(seed ^ 0x5851F42D4C957F2DUL);
                h = Mix(h ^ (ulong)a);
                h = Mix(h ^ (ulong)b * 0x9E3779B97F4A7C15UL);
                h = Mix(h ^ (ulong)c * 0xC2B2AE3D27D4EB4FUL);
                return Mix(h ^ (ulong)d * 0x165667B19E3779F9UL);
            }
        }

        private static ulong Corner(ulong seed, long x, long y, long z)
        {
            unchecked
            {
                return Mix(seed ^ (ulong)x * 0x9E3779B97F4A7C15UL ^ (ulong)y * 0xC2B2AE3D27D4EB4FUL ^ (ulong)z * 0x165667B19E3779F9UL);
            }
        }

        private static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);

        // Value noise on a 3-D lattice (x, y, time), quintic interpolation, each corner's value standard-normal; divided by the root of
        // the sum of the squared weights, the result is exactly N(0,1) at every point (a weighted sum of independent normals), so a
        // chance p becomes a threshold on Phi(z) with no tuning: the long-run share of rainy moments is the table's.
        public static void Value(ulong seed, double x, double y, double z, Span<double> result)
        {
            N5 n = Value(seed, x, y, z);
            result[0] = n.A;
            result[1] = n.B;
            result[2] = n.C;
            result[3] = n.D;
            result[4] = n.E;
        }

        // The five fields' values at a point (unrolled: the overlay's grid samples this twice for each of its ~50,000 points).
        internal struct N5
        {
            public double A, B, C, D, E;
        }

        internal static N5 Value(ulong seed, double x, double y, double z)
        {
            double fx0 = Math.Floor(x), fy0 = Math.Floor(y), fz0 = Math.Floor(z);
            long ix = (long)fx0, iy = (long)fy0, iz = (long)fz0;
            double qx = Fade(x - fx0), qy = Fade(y - fy0), qz = Fade(z - fz0);
            double[] g = Gauss;
            double a = 0, b = 0, c = 0, d = 0, e = 0, sw2 = 0;
            for (int k = 0; k < 8; k++)
            {
                int bx = k & 1, by = (k >> 1) & 1, bz = k >> 2;
                double w = (bx == 1 ? qx : 1 - qx) * (by == 1 ? qy : 1 - qy) * (bz == 1 ? qz : 1 - qz);
                ulong h = Corner(seed, ix + bx, iy + by, iz + bz);
                sw2 += w * w;
                a += w * g[h & 4095];
                b += w * g[(h >> 12) & 4095];
                c += w * g[(h >> 24) & 4095];
                d += w * g[(h >> 36) & 4095];
                e += w * g[(h >> 48) & 4095];
            }
            double inv = 1 / Math.Sqrt(sw2);
            return new N5 { A = a * inv, B = b * inv, C = c * inv, D = d * inv, E = e * inv };
        }

        // The noise drifting with the flow (rework C1: it drifts with the prevailing winds and evolves over hours): two layers, each
        // advected by the local steering (su, sv kn, east and north) for up to a cycle and then reset, half a cycle apart, cross-faded so
        // each is weighed nothing at its reset (the usual flow-map trick): no jumps in time, features carried downwind by up to
        // Drift × steering × 24 h, a new pattern faded in each cycle and the lattice's own time axis evolving it meanwhile. Normalised
        // again by the weights' root sum of squares, still N(0,1).
        public static void Flow(ulong seed, double lat, double lon, double lonCentre, double hours, double su, double sv, Span<double> result) =>
            Flow(RowOf(seed, lat, hours, su, sv), lon, lonCentre, result);

        // What a latitude's samples share at a moment (the steering depends on the latitude only): each layer's advected latitude, its
        // cosine, its eastward shift, weight and pattern (the grid works out a row once, WeatherModel.Grid).
        internal struct FlowRow
        {
            public double Y0, Cos0, Shift0, W0, Y1, Cos1, Shift1, W1, Z, Inv;
            public ulong Seed0, Seed1;
        }

        internal static FlowRow RowOf(ulong seed, double lat, double hours, double su, double sv)
        {
            var row = new FlowRow { Z = hours / EvolveHours };
            for (int layer = 0; layer < 2; layer++)
            {
                double shifted = hours + layer * CycleHours / 2;
                double k = Math.Floor(shifted / CycleHours);
                double tau = shifted - k * CycleHours;
                double w = 1 - Math.Abs(2 * tau / CycleHours - 1);
                double la = lat - Drift * sv * tau / 60;
                double cos = Math.Max(0.15, Math.Cos(la * Math.PI / 180));
                double shift = Drift * su * tau / (60 * cos);
                ulong s = Hash(seed, 7919 + layer, (long)k);
                if (layer == 0)
                    (row.Y0, row.Cos0, row.Shift0, row.W0, row.Seed0) = (la / ScaleDeg, cos, shift, w, s);
                else
                    (row.Y1, row.Cos1, row.Shift1, row.W1, row.Seed1) = (la / ScaleDeg, cos, shift, w, s);
            }
            row.Inv = 1 / Math.Sqrt(row.W0 * row.W0 + row.W1 * row.W1);
            return row;
        }

        internal static void Flow(in FlowRow row, double lon, double lonCentre, Span<double> result)
        {
            N5 n = Flow(row, lon, lonCentre);
            result[0] = n.A;
            result[1] = n.B;
            result[2] = n.C;
            result[3] = n.D;
            result[4] = n.E;
        }

        internal static N5 Flow(in FlowRow row, double lon, double lonCentre)
        {
            N5 a = Value(row.Seed0, (lon - row.Shift0 - lonCentre) * row.Cos0 / ScaleDeg, row.Y0, row.Z);
            N5 b = Value(row.Seed1, (lon - row.Shift1 - lonCentre) * row.Cos1 / ScaleDeg, row.Y1, row.Z);
            double w0 = row.W0 * row.Inv, w1 = row.W1 * row.Inv;
            return new N5 { A = w0 * a.A + w1 * b.A, B = w0 * a.B + w1 * b.B, C = w0 * a.C + w1 * b.C, D = w0 * a.D + w1 * b.D, E = w0 * a.E + w1 * b.E };
        }

        // The standard normal distribution function (Abramowitz and Stegun 7.1.26, error under 1.5e-7).
        public static double Phi(double z)
        {
            double x = Math.Abs(z) / Math.Sqrt(2);
            double t = 1 / (1 + 0.3275911 * x);
            double erf = 1 - ((((1.061405429 * t - 1.453152027) * t + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x);
            return z >= 0 ? 0.5 * (1 + erf) : 0.5 * (1 - erf);
        }

        // Its inverse (Acklam's rational approximation, relative error under 1.2e-9).
        public static double InvPhi(double p)
        {
            double[] a = { -3.969683028665376e+01, 2.209460984245205e+02, -2.759285104469687e+02, 1.383577518672690e+02, -3.066479806614716e+01, 2.506628277459239e+00 };
            double[] b = { -5.447609879822406e+01, 1.615858368580409e+02, -1.556989798598866e+02, 6.680131188771972e+01, -1.328068155288572e+01 };
            double[] c = { -7.784894002430293e-03, -3.223964580411365e-01, -2.400758277161838e+00, -2.549732539343734e+00, 4.374664141464968e+00, 2.938163982698783e+00 };
            double[] d = { 7.784695709041462e-03, 3.224671290700398e-01, 2.445134137142996e+00, 3.754408661907416e+00 };
            const double low = 0.02425, high = 1 - low;
            if (p < low)
            {
                double q = Math.Sqrt(-2 * Math.Log(p));
                return (((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
            }
            if (p > high)
            {
                double q = Math.Sqrt(-2 * Math.Log(1 - p));
                return -(((((c[0] * q + c[1]) * q + c[2]) * q + c[3]) * q + c[4]) * q + c[5]) / ((((d[0] * q + d[1]) * q + d[2]) * q + d[3]) * q + 1);
            }
            double r = p - 0.5, s = r * r;
            return (((((a[0] * s + a[1]) * s + a[2]) * s + a[3]) * s + a[4]) * s + a[5]) * r / (((((b[0] * s + b[1]) * s + b[2]) * s + b[3]) * s + b[4]) * s + 1);
        }
    }

    // A small seeded generator for the systems' draws (SplitMix64 from a hash of the seed and the draw's key).
    internal struct WeatherDraw
    {
        private ulong _state;

        public WeatherDraw(ulong key) => _state = key;

        public double Next()
        {
            _state = unchecked(_state + 0x9E3779B97F4A7C15UL);
            return (WeatherNoise.Mix(_state) >> 11) * (1.0 / (1UL << 53));
        }

        public double Range(double min, double max) => min + (max - min) * Next();

        // Knuth's Poisson draw (the means here are small).
        public int Poisson(double mean)
        {
            if (mean <= 0)
                return 0;
            double l = Math.Exp(-mean), p = 1;
            int k = 0;
            do
            {
                k++;
                p *= Next();
            } while (p > l && k < 50);
            return k - 1;
        }
    }
}
