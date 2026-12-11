using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.UI.Map
{
    // ((1.0.4 contact rings, S4-S5: two half circles or a racetrack shape) The outline of a
    // ringed contact's areas on the map (EngagementLayer): every point `nm` from the stretch between its two ends (Battles.JoinArea: his group,
    // the enemy where the screen shows it), a closed line of two half circles joined by two straight sides. Pure, made once when the contact is
    // shown: the map's own transform moves it.
    internal static class ContactOutline
    {
        // A point every ArcStepDeg round each end, and along each side at least every SideStepNm.
        public const double ArcStepDeg = 5, SideStepNm = 10;
        // Ends closer than this: one circle round the first.
        public const double SameNm = 0.5;

        // The closed outline (its last point its first): the right-hand side from `a` to `b`, the half circle round `b`, the left-hand side
        // back, the half circle round `a`.
        public static List<GeoPoint> Racetrack(GeoPoint a, GeoPoint b, double nm)
        {
            var points = new List<GeoPoint>();
            double apart = GeoPoint.DistanceNm(a, b);
            int arc = (int)Math.Round(180 / ArcStepDeg);
            if (apart < SameNm)
            {
                for (int k = 0; k < 2 * arc; k++)
                    points.Add(GeoPoint.Offset(a, k * ArcStepDeg, nm));
                points.Add(points[0]);
                return points;
            }
            double atA = GeoPoint.BearingDeg(a, b), atB = GeoPoint.BearingDeg(b, a) + 180;
            int sides = Math.Max(1, (int)Math.Ceiling(apart / SideStepNm));
            // A point of the line between them and its bearing along it (towards `b`).
            (GeoPoint At, double Along) Line(int i) =>
                i <= 0 ? (a, atA) : i >= sides ? (b, atB) : (GeoPoint.Offset(a, atA, apart * i / sides), 0);
            double AlongAt((GeoPoint At, double Along) p, int i) => i <= 0 || i >= sides ? p.Along : GeoPoint.BearingDeg(p.At, b);
            for (int i = 0; i <= sides; i++)
            {
                var p = Line(i);
                points.Add(GeoPoint.Offset(p.At, AlongAt(p, i) + 90, nm));
            }
            for (int k = 1; k < arc; k++)
                points.Add(GeoPoint.Offset(b, atB + 90 - k * ArcStepDeg, nm));
            for (int i = sides; i >= 0; i--)
            {
                var p = Line(i);
                points.Add(GeoPoint.Offset(p.At, AlongAt(p, i) - 90, nm));
            }
            for (int k = 1; k < arc; k++)
                points.Add(GeoPoint.Offset(a, atA - 90 - k * ArcStepDeg, nm));
            points.Add(points[0]);
            return points;
        }

        // Its northernmost point (where its label goes, "labelled once at its northern top").
        public static GeoPoint Top(List<GeoPoint> points)
        {
            GeoPoint top = points[0];
            foreach (GeoPoint p in points)
                if (p.Lat > top.Lat)
                    top = p;
            return top;
        }

        // An outline's label: "Contact · 80 nm", "Ships can join · 160 nm", "Aircraft can join · 250 nm".
        public static string Label(string what, double nm) => $"{what} · {nm:0} nm";

        // The distance beside the dashed line between the two ends: "80 nm".
        public static string Apart(double nm) => $"{nm:0} nm";

        // ((The line stops 12 px short of each end's symbol) The dashed line's two ends. The design
        // draws 1 px a nm (its 80 nm ring 80 px from the centre), and the outline is made once, with no zoom known: so 12 nm short of each end,
        // at most ApartTrimShare of the distance between them (two groups close together keep a line between them).
        public const double ApartTrimNm = 12, ApartTrimShare = 0.15;

        public static (GeoPoint From, GeoPoint To) ApartLine(GeoPoint a, GeoPoint b)
        {
            double apart = GeoPoint.DistanceNm(a, b);
            if (apart < SameNm)
                return (a, b);
            double trim = Math.Min(ApartTrimNm, apart * ApartTrimShare);
            return (GeoPoint.Offset(a, GeoPoint.BearingDeg(a, b), trim), GeoPoint.Offset(b, GeoPoint.BearingDeg(b, a), trim));
        }

        // ((The distance beside the line's middle, on its upper side, clear of the symbols) The distance label's shift from
        // the line's middle in screen pixels, x right and y down, north up as the map shows a contact: ApartLabelPx to the side of the line, on its
        // upper side.)
        public const double ApartLabelPx = 16;

        public static (double X, double Y) ApartLabelShift(GeoPoint a, GeoPoint b)
        {
            if (GeoPoint.DistanceNm(a, b) < SameNm)
                return (0, -ApartLabelPx);
            double bearing = GeoPoint.BearingDeg(GeoPoint.Midpoint(a, b), b) * Math.PI / 180;
            double ux = Math.Sin(bearing), uy = -Math.Cos(bearing);
            double s = ux > 0 ? -1 : 1;
            return (-uy * s * ApartLabelPx, ux * s * ApartLabelPx);
        }
    }
}
