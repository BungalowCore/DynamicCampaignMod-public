using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using Label = DynamicCampaignMod.Core.Sim.MapLabelPlacer.Label;
using Side = DynamicCampaignMod.Core.Sim.MapLabelPlacer.Side;

// ((Rework Q4.5) The map's labels: Core/Sim/MapLabelPlacer and MapLabelSet. (No label-overlap solving: a name pushed away from its
// place reads as another place) Every label beside its own symbol, never moved apart. The map's own elements:
// tests/UI.Tests/MapLabelLookTests.)
internal static class MapLabelTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", ".."));

    private static string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { Repo, "src" }.Concat(path).ToArray()));

    // A group's name over its symbol, centred, its foot GroupGapAbove over the symbol's square; a port's flags left of its icon, centred on it: at
    // every size, wherever anything else stands.
    public static void EveryLabelStaysBesideItsSymbol()
    {
        foreach (double w in new[] { 0.0, 20, 140 })
        {
            Label group = MapLabelSet.Group(w, 14, 16, 9);
            MapLabelPlacer.AtHome(group);
            Assert.True(group.Home == Side.Above && Math.Abs(group.Left + group.W / 2) < 1e-9, $"{w}: centred over the symbol");
            Assert.True(Math.Abs(group.Top + group.H + MapLabelSet.GroupSymbolHalf + MapLabelSet.GroupGapAbove) < 1e-9, $"{w}: its foot just over the symbol");
            Label row = MapLabelSet.FlagRow(15, 13.5, w + 10, 9);
            MapLabelPlacer.AtHome(row);
            Assert.True(row.Home == Side.Left && Math.Abs(row.Left + row.W + 15 + row.GapX) < 1e-9 && Math.Abs(row.Top + row.H / 2) < 1e-9, $"{w}: the flags left of the icon");
        }
    }

    // A flag a row holds: its size at the text's height, at every label size; four to a line.
    public static void FlagsFollowTheLabelSize()
    {
        foreach (CommandFlags.Kind kind in new[] { CommandFlags.Kind.Pennant, CommandFlags.Kind.BroadPennant, CommandFlags.Kind.StarFlag })
        {
            var (w, h, scale, _) = MapLabelSet.FlagSize(kind, 12);
            Assert.True(h <= 12 && h >= 5 && w >= 15 && w <= 22, $"{kind}: {w} x {h}");
            var (w2, h2, scale2, _) = MapLabelSet.FlagSize(kind, 15);
            Assert.True(Math.Abs(w2 / w - 1.25) < 1e-9 && Math.Abs(h2 / h - 1.25) < 1e-9 && Math.Abs(scale2 / scale - 1.25) < 1e-9, $"{kind} scales");
        }
        Assert.True(MapLabelSet.RowSize(1, 19, 9) == (19, 9) && MapLabelSet.RowSize(4, 19, 9) == (82, 9) && MapLabelSet.RowSize(5, 19, 9) == (82, 20), "rows");
        Assert.True(MapLabelSet.GroupBox(60, 14, 16, 9) == (79, 14) && MapLabelSet.GroupBox(0, 0, 16, 9) == (16, 9) && MapLabelSet.GroupBox(60, 14, 0, 0) == (60, 14), "flag before the name");
    }

    // What the map's code must keep: nothing moves a label apart; no staff; the flag at text height in the group's label; a new name found by its
    // container; nothing made or walked in a frame; the names at the label size.
    public static void TheMapsCodeKeepsTheRules()
    {
        string layer = Source("UI", "Map", "MapLabelLayer.cs"), markers = Source("UI", "Map", "CommandMarkerLayer.cs"), ui = Source("UI", "CampaignUI.cs"), names = Source("UI", "Map", "NameLayer.cs");
        foreach (string file in new[] { "MapLabelLayer.cs", "BaseLayer.cs", "FrontLayer.cs", "SectorLayer.cs", "NameLayer.cs", "CommandMarkerLayer.cs" })
            Assert.True(!Source("UI", "Map", file).Contains("Obstacle") && !Source("UI", "Map", file).Contains("PlacedLabel"), $"{file}: no label pushed off by another");
        Assert.True(!markers.Contains("Staff") && !Source("Core", "Sim", "CommandMarkers.cs").Contains("Staff("), "no staff on the map");
        Assert.True(markers.Contains("MapLabelSet.FlagSize(") && markers.Contains("Labels.OverOf(host)"), "the flag at text height, in the group's label");
        Assert.True(ui.Contains("_mapLabelsFrame = _mapLabels.Frame;") && ui.Contains("TickPart(\"Map labels\", _mapLabelsFrame);") && ui.Contains("_mapLabels.Detach"), "wired, taken down");
        Assert.True(layer.Contains("ItemContainerGenerator.ContainerFromItem"), "a new name found by its container, not by walking the map");
        int frame = layer.IndexOf("public void Frame()"), end = layer.IndexOf("private void NoteAdded()");
        string body = layer.Substring(frame, end - frame);
        Assert.True(!body.Contains("new ") && !body.Contains("foreach"), "nothing made or walked in a frame");
        // ((Globe map, package 5) The globe's letters, the flat ones gone.)
        Assert.True(names.Contains("FontSize = (float)(d.Size * _factor)") && names.Contains("double size = d.Size * _factor;") && names.Contains("size * style.Spacing"),
                    "the sea names at the label size, their spacing with them");
        foreach (string callout in new[] { "DatumLayer.cs", "SalvoLayer.cs", "EngagementLayer.cs", "SatelliteLayer.cs", "AdmiraltyLayer.cs", "WaypointLayer.cs" })
            Assert.True(Source("UI", "Map", callout).Contains("MapLabels.Sized("), $"{callout}: at the label size");
    }
}
