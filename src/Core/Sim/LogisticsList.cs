using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.3) The Logistics window's pure part (UI/Strategy/ConvoysViewModel): the Sea lanes
    // table's and the Bases list's orders, a base's fuel and weapons as a share of what it may hold (whole percent, "short" under
    // FleetList.ShortPercent as the Fleet's bars), its stocked level as five pips, the header's lane counts, a lane's threats in a few words
    // (its weakest segment's causes that lower it), and the selected lane's small chart: its segments projected into a box (the longitudes
    // unwrapped across the date line), each as one path in the map lanes' train-track look (the line and its ties). Plain loops: the shares and
    // the counts run on the panel's ticks.
    internal enum LaneSort
    {
        Quality,
        Name,
        Strain,
    }

    internal enum BaseSort
    {
        // As the lanes supply them (SupplyOrder.Fixed: by group, then by name; a priority changed moves nothing).
        Base,
        Stocked,
        Fuel,
        Weapons,
        Priority,
    }

    internal static class LogisticsList
    {
        public const int PipCount = 5;

        // A share 0-1 in whole percent as the panel writes it (FleetList.Percent); -1 stays -1 (nothing to hold).
        public static int Percent(double share) => share < 0 ? -1 : FleetList.Percent(share);

        // The stocked level (0-100 %) as pips out of five: 20 % each, rounded half up (48 % two, 50 % three).
        public static int Pips(int percent) => Math.Max(0, Math.Min(PipCount, (int)Math.Floor(percent / (100.0 / PipCount) + 0.5)));

        // Under FleetList.ShortPercent (as shown): amber. -1 (nothing to hold) never.
        public static bool IsShort(int percent) => percent >= 0 && percent < FleetList.ShortPercent;

        // Its weapons against what it may hold: the mean share of each weapon class the target holds, each at most 1 (as Logistics.Level
        // counts them); -1 when it should hold none.
        public static double WeaponsShare(BaseStock stock, BaseStock target)
        {
            double sum = 0;
            int n = 0;
            foreach (KeyValuePair<string, int> wanted in target.Ammo)
                if (wanted.Value > 0)
                {
                    sum += Math.Min(1.0, (double)stock.AmmoOf(wanted.Key) / wanted.Value);
                    n++;
                }
            return n == 0 ? -1 : sum / n;
        }

        // Its fuel (ship and aviation) against what it may hold, as Logistics.Level counts it; -1 when it should hold none.
        public static double FuelShare(BaseStock stock, BaseStock target)
        {
            double sum = 0;
            int n = 0;
            if (target.ShipFuelT > 0)
            {
                sum += Math.Min(1, stock.ShipFuelT / target.ShipFuelT);
                n++;
            }
            if (target.JetFuelT > 0)
            {
                sum += Math.Min(1, stock.JetFuelT / target.JetFuelT);
                n++;
            }
            return n == 0 ? -1 : sum / n;
        }

        // A stock line short: under ShortPercent of what the base should hold of it (nothing wanted: never).
        public static bool StockShort(int has, int wanted) => wanted > 0 && FleetList.Percent((double)has / wanted) < FleetList.ShortPercent;

        // The LANES box's sub line: "6 good · 2 strained · 1 cut" (secure, contested, interdicted: the map's colours).
        public static string LanesSub(int good, int strained, int cut) => $"{good} good · {strained} strained · {cut} cut";

        // What threatens a lane, from its weakest segment's causes as its side may see them: the texts of those that lower it, once each, in
        // their order ("Submarine contact, Enemy airfield (Kadena)"); "—" when nothing does.
        public static string Threats(IEnumerable<LaneCause> causes)
        {
            List<string> texts = null;
            if (causes != null)
                foreach (LaneCause cause in causes)
                {
                    if (cause.Points >= 0 || string.IsNullOrEmpty(cause.Text))
                        continue;
                    texts ??= new List<string>();
                    if (!texts.Contains(cause.Text))
                        texts.Add(cause.Text);
                }
            return texts == null ? "—" : string.Join(", ", texts);
        }

        // Whether a cause is a threat drawn on the chart (an enemy's presence or a sinking there, not our own escort or cover).
        public static bool IsThreat(LaneCause cause) => cause.Points < 0;

        // The Sea lanes table's order: by quality (the worst first ascending), strain (the most strained first ascending: no tonnage counts as
        // the most) or name; ties by name, then by key (never two orders for the same lanes).
        public static int CompareLanes(LaneSort sort, bool ascending, double qualityA, double strainA, string nameA, string keyA,
                                       double qualityB, double strainB, string nameB, string keyB)
        {
            int by = 0;
            switch (sort)
            {
                case LaneSort.Quality:
                    by = Math.Round(qualityA).CompareTo(Math.Round(qualityB));
                    break;
                case LaneSort.Strain:
                    by = StrainKey(strainB).CompareTo(StrainKey(strainA));
                    break;
                default:
                    by = string.Compare(nameA, nameB, StringComparison.OrdinalIgnoreCase);
                    break;
            }
            if (by != 0)
                return ascending ? by : -by;
            int byName = string.Compare(nameA, nameB, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : string.CompareOrdinal(keyA, keyB);
        }

        // (A strain as shown, whole percent; no tonnage above any.)
        private static double StrainKey(double strain) => double.IsInfinity(strain) || double.IsNaN(strain) ? double.MaxValue : Math.Round(strain * 100);

        // The Bases list's order: as the lanes supply them (`fixedA`/`fixedB`: SupplyOrder.Fixed's places), or by stocked level, fuel or
        // weapons (the emptiest first ascending; nothing to hold last), or priority (High first ascending); ties in the fixed order.
        public static int CompareBases(BaseSort sort, bool ascending, int fixedA, int stockedA, int fuelA, int weaponsA, SupplyPriority? priorityA,
                                       int fixedB, int stockedB, int fuelB, int weaponsB, SupplyPriority? priorityB)
        {
            int by;
            switch (sort)
            {
                case BaseSort.Stocked: by = stockedA.CompareTo(stockedB); break;
                case BaseSort.Fuel: by = Held(fuelA).CompareTo(Held(fuelB)); break;
                case BaseSort.Weapons: by = Held(weaponsA).CompareTo(Held(weaponsB)); break;
                case BaseSort.Priority: by = Rank(priorityA).CompareTo(Rank(priorityB)); break;
                default: by = fixedA.CompareTo(fixedB); break;
            }
            if (by != 0)
                return ascending ? by : -by;
            return fixedA.CompareTo(fixedB);
        }

        // (Nothing to hold sorts after a full one.)
        private static int Held(int percent) => percent < 0 ? 101 : percent;

        // (High 0, Medium 1, Low 2, none 3: High first.)
        private static int Rank(SupplyPriority? priority) => priority == SupplyPriority.High ? 0 : priority == SupplyPriority.Medium ? 1 : priority == SupplyPriority.Low ? 2 : 3;

        // --- The selected lane's chart ------------------------------------------------------------------------------------------------

        // Points projected into a box: longitudes unwrapped round the first point's (across the date line), an equirectangular projection at
        // the middle latitude, fitted into the box less its margin, north up, centred.
        internal readonly struct ChartFrame
        {
            private readonly double _lon0, _cos, _minX, _maxY, _scale, _offsetX, _offsetY;

            internal ChartFrame(double lon0, double cos, double minX, double maxY, double scale, double offsetX, double offsetY)
            {
                _lon0 = lon0;
                _cos = cos;
                _minX = minX;
                _maxY = maxY;
                _scale = scale;
                _offsetX = offsetX;
                _offsetY = offsetY;
            }

            public bool Valid => _scale > 0;

            public (double X, double Y) Map(GeoPoint p)
            {
                double x = Unwrap(p.Lon, _lon0) * _cos, y = p.Lat;
                return (_offsetX + (x - _minX) * _scale, _offsetY + (_maxY - y) * _scale);
            }
        }

        // A longitude within 180° of `reference`.
        public static double Unwrap(double lon, double reference)
        {
            while (lon - reference > 180)
                lon -= 360;
            while (lon - reference < -180)
                lon += 360;
            return lon;
        }

        // The frame that fits `lines` (each a list of points) into width x height less `margin` on each side; invalid with no point.
        public static ChartFrame Frame(IReadOnlyList<IReadOnlyList<GeoPoint>> lines, double width, double height, double margin)
        {
            double lon0 = 0, minLat = double.MaxValue, maxLat = double.MinValue;
            bool first = true;
            foreach (IReadOnlyList<GeoPoint> line in lines)
                foreach (GeoPoint p in line)
                {
                    if (first)
                    {
                        lon0 = p.Lon;
                        first = false;
                    }
                    minLat = Math.Min(minLat, p.Lat);
                    maxLat = Math.Max(maxLat, p.Lat);
                }
            if (first)
                return default;
            double cos = Math.Max(0.2, Math.Cos((minLat + maxLat) / 2 * Math.PI / 180));
            double minX = double.MaxValue, maxX = double.MinValue;
            foreach (IReadOnlyList<GeoPoint> line in lines)
                foreach (GeoPoint p in line)
                {
                    double x = Unwrap(p.Lon, lon0) * cos;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                }
            double spanX = Math.Max(1e-6, maxX - minX), spanY = Math.Max(1e-6, maxLat - minLat);
            double w = Math.Max(1, width - 2 * margin), h = Math.Max(1, height - 2 * margin);
            double scale = Math.Min(w / spanX, h / spanY);
            return new ChartFrame(lon0, cos, minX, maxLat, scale, margin + (w - spanX * scale) / 2, margin + (h - spanY * scale) / 2);
        }

        // A segment's path data in the map lanes' train-track look: its line, and a tie across it every `tieEvery` (box units, half `tieHalf`
        // each side). "" with fewer than two points.
        public static string TrackData(IReadOnlyList<GeoPoint> points, ChartFrame frame, double tieEvery, double tieHalf)
        {
            if (points == null || points.Count < 2 || !frame.Valid)
                return "";
            var data = new StringBuilder();
            (double X, double Y) last = frame.Map(points[0]);
            data.Append("M ").Append(N(last.X)).Append(',').Append(N(last.Y));
            var mapped = new List<(double X, double Y)>(points.Count) { last };
            for (int i = 1; i < points.Count; i++)
            {
                (double X, double Y) p = frame.Map(points[i]);
                mapped.Add(p);
                data.Append(" L ").Append(N(p.X)).Append(',').Append(N(p.Y));
            }
            // The ties: every tieEvery along the line, across it.
            double next = tieEvery / 2, travelled = 0;
            for (int i = 1; i < mapped.Count && tieEvery > 0; i++)
            {
                double dx = mapped[i].X - mapped[i - 1].X, dy = mapped[i].Y - mapped[i - 1].Y, length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1e-9)
                    continue;
                double ux = dx / length, uy = dy / length;
                for (; next <= travelled + length; next += tieEvery)
                {
                    double at = next - travelled, x = mapped[i - 1].X + ux * at, y = mapped[i - 1].Y + uy * at;
                    data.Append(" M ").Append(N(x - uy * tieHalf)).Append(',').Append(N(y + ux * tieHalf))
                        .Append(" L ").Append(N(x + uy * tieHalf)).Append(',').Append(N(y - ux * tieHalf));
                }
                travelled += length;
            }
            return data.ToString();
        }

        // A circle's path data (two arcs) round (x, y).
        public static string CircleData(double x, double y, double radius) =>
            $"M {N(x - radius)},{N(y)} A {N(radius)},{N(radius)} 0 1 1 {N(x + radius)},{N(y)} A {N(radius)},{N(radius)} 0 1 1 {N(x - radius)},{N(y)} Z";

        private static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    }
}
