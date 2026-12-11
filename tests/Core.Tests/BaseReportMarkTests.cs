using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

// (1.0.4; two 90 and 120 nm rings round Sasebo were unclear: no ring, the base
// marked) A landing report that names a base keeps its area for the rules (who holds whom) and is drawn as a label at the base, no
// ring: "Landing reported (C4)", the freshest report of a base only. A report on a group at sea, or a landing on a beach, keeps its ring.
internal static class BaseReportMarkTests
{
    public static void ALandingReportOnABaseIsALabelNotARing()
    {
        var at = new DateTime(1985, 6, 1, 1, 0, 0);
        Contact Area(int id, string grade, double nm, string baseId, DateTime seen) => new Contact
        {
            MoverId = -id, Kind = ContactKind.Surface, Source = grade, DatumOf = DatumKind.Report, DatumOuterNm = nm, DatumHalfAngleDeg = 180,
            LastSeen = seen, FixTime = seen, ReportBaseId = baseId,
        };
        Contact older = Area(1, "E5", 120, "sasebo", at), newer = Area(2, "C4", 90, "sasebo", at.AddHours(1)), other = Area(3, "B2", 40, "kure", at),
            atSea = Area(4, "C3", 60, null, at.AddHours(2));
        var datums = new List<Contact> { older, atSea, newer, other };
        HashSet<Contact> shown = ContactMarkers.BaseReportsShown(datums);
        Assert.True(shown != null && shown.Count == 2 && shown.Contains(newer) && shown.Contains(other) && !shown.Contains(older) && !shown.Contains(atSea),
                    $"one label a base, its freshest report's: {shown?.Count}");
        Assert.True(ContactMarkers.DatumName(newer) == "Landing reported (C4)" && ContactMarkers.DatumName(other) == "Landing reported (B2)", ContactMarkers.DatumName(newer));
        Assert.True(ContactMarkers.DatumName(atSea) == "Reported surface group (C3)", "a group at sea: as before");
        // (The area itself stands: the rules still read it.)
        Assert.True(datums.All(d => d.IsDatum && d.IsCircle) && older.DatumOuterNm == 120, "the areas kept as made");
        Assert.True(ContactMarkers.BaseReportsShown(new List<Contact> { atSea }) == null, "none names a base: nothing marked");
        // (The view: a report that names a base is drawn before any ring is made, and only when it is the one shown.)
        string layer = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI", "Map", "DatumLayer.cs"));
        int skip = layer.IndexOf("if (datum.DatumOf == DatumKind.Report && datum.ReportBaseId != null)", StringComparison.Ordinal),
            ring = layer.IndexOf("ContactMarkers.DatumOutline(datum", StringComparison.Ordinal);
        Assert.True(skip > 0 && ring > skip && layer.Substring(skip, ring - skip).Contains("continue;") && layer.Contains("ContactMarkers.BaseReportsShown(datums)"),
                    "DatumLayer: the base's report leaves the loop before the ring");
    }
}
