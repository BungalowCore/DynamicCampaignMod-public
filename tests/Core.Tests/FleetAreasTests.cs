using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (Coloured sectors by fleet on the map and a big name of the fleet, as a toggle in the map filters, for all
// campaigns) Core/Sim/FleetAreas in every campaign with sectors (Red Storm Rising has none), and (the ring north-east
// of Taiwan) no sector shut inside another as a small ring.
internal static class FleetAreasTests
{
    private static readonly string[] WithSectors = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial" };

    // Each fleet of the command side: a colour of its own, never the sides' blue nor red (hue far from 0 and 220); its name point on its own sea;
    // the texture the window's size, its sea in its fleet's wash, its land clear, row 0 the south edge.
    public static void EveryCampaignsFleetsHaveAColourAndANamePoint()
    {
        foreach (string folder in WithSectors)
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
            SectorMap map = SectorMap.For(definition);
            Assert.True(map != null, $"{folder}: sectors");
            List<string> fleets = FleetAreas.Fleets(definition, map);
            Assert.True(fleets.Count > 0 && fleets.Count <= 6, $"{folder}: {fleets.Count} fleets, each its own colour");
            var washes = fleets.Select((f, i) => FleetAreas.Wash(i)).ToList();
            Assert.True(washes.Distinct().Count() == fleets.Count, $"{folder}: no two fleets alike");
            foreach (var (r, g, b, a) in washes)
                Assert.True(a > 0 && !(r > g + 60 && r > b + 60) && !(b > r + 60 && b > g + 20), $"{folder}: a wash neither the sides' red nor blue ({r},{g},{b})");
            Dictionary<string, GeoPoint> names = FleetAreas.NamePoints(definition, map);
            foreach (string fleet in fleets)
            {
                Assert.True(names.TryGetValue(fleet, out GeoPoint at), $"{folder}: {fleet} has a name point");
                string sector = map.SectorAt(at);
                Assert.True(definition.sectors.First(s => s.id == sector).fleet == fleet, $"{folder}: {fleet}'s name in its own sector ({sector} at {at.Lat:0.0},{at.Lon:0.0})");
            }
            uint[] pixels = FleetAreas.Pixels(definition, map);
            Assert.True(pixels.Length == map.Cols * map.Rows, $"{folder}: the window's size");
            int sea = 0, land = 0;
            for (int r = 0; r < map.Rows; r += 7)
                for (int c = 0; c < map.Cols; c += 7)
                {
                    byte v = map.At(r, c);
                    uint p = pixels[(map.Rows - 1 - r) * map.Cols + c];
                    if (SectorMap.IsSea(v))
                    {
                        int fleet = fleets.IndexOf(definition.sectors.First(s => s.id == map.SectorIds[SectorMap.SectorOf(v)]).fleet);
                        Assert.True(p >> 24 == FleetAreas.Wash(fleet).A, $"{folder}: sea at row {r}, col {c} in its fleet's wash");
                        sea++;
                    }
                    else
                    {
                        Assert.True(p >> 24 == 0, $"{folder}: land clear at row {r}, col {c}");
                        land++;
                    }
                }
            Assert.True(sea > 0 && land > 0, $"{folder}: sea and land both seen ({sea}, {land})");
            var (south, north, west, east) = FleetAreas.Bounds(map);
            Assert.True(Math.Abs(north - south - map.Rows * SectorMap.PixelDeg) < 1e-9 && Math.Abs(east - west - map.Cols * SectorMap.PixelDeg) < 1e-9, $"{folder}: its bounds");
        }
    }

    // (The ring NE of Taiwan: a corner of no area went to the Philippine Sea, shut inside the East China Sea.) No border between two sectors closes
    // on itself within 3 degrees: a sector's sea is never a small ring inside another's.
    public static void NoSectorIsASmallRingInsideAnother()
    {
        foreach (string folder in WithSectors)
        {
            SectorMap map = SectorMap.For(CampaignDefinition.Load(TestPaths.Campaign(folder)));
            List<LandBorders.Line> rings = SectorMap.BordersOf(map).All.Where(l => l.Closed && Math.Max(l.MaxLat - l.MinLat, l.MaxLon - l.MinLon) < 3).ToList();
            Assert.True(rings.Count == 0, $"{folder}: no small ring ({string.Join("; ", rings.Select(l => $"{l.A}|{l.B} {l.MinLat:0.0}-{l.MaxLat:0.0}N {l.MinLon:0.0}-{l.MaxLon:0.0}E"))})");
        }
    }

    // ((Globe map, package 4; the fleet areas as a painted wash, as before) The globe's drape blends by the alpha itself:
    // its pixels straight, each sea pixel its fleet's wash colour whole at the wash's alpha; land clear. ((Package 5) The flat
    // map's premultiplied pixels it was compared with went with the flat map.)
    public static void FleetAreasStraightPixelsForTheGlobe()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        SectorMap map = SectorMap.For(definition);
        List<string> fleets = FleetAreas.Fleets(definition, map);
        uint[] straight = FleetAreas.Pixels(definition, map);
        int sea = 0;
        for (int r = 0; r < map.Rows; r += 11)
            for (int c = 0; c < map.Cols; c += 11)
            {
                byte v = map.At(r, c);
                int i = (map.Rows - 1 - r) * map.Cols + c;
                if (!SectorMap.IsSea(v))
                {
                    // ((Package 4) Straight: clear, though a pixel next to the wash carries its colour at alpha 0.)
                    Assert.True(straight[i] >> 24 == 0, $"land clear at row {r}, col {c}");
                    continue;
                }
                var (wr, wg, wb, wa) = FleetAreas.Wash(fleets.IndexOf(definition.sectors.First(s => s.id == map.SectorIds[SectorMap.SectorOf(v)]).fleet));
                var (sr, sg, sb, sa) = DrapeAlpha.Bytes(straight[i]);
                Assert.True(sr == wr && sg == wg && sb == wb && sa == wa, $"sea at row {r}, col {c}: straight {sr},{sg},{sb},{sa}");
                sea++;
            }
        Assert.True(sea > 0, "sea seen");
        // ((Package 4) The one-pixel dilation: clear pixels beside the wash carry a colour, never spreading past one pixel.)
        int rim = 0;
        for (int i = 0; i < straight.Length; i++)
            if (straight[i] != 0 && straight[i] >> 24 == 0)
            {
                rim++;
                int c = i % map.Cols;
                bool beside = c > 0 && straight[i - 1] >> 24 != 0 || c < map.Cols - 1 && straight[i + 1] >> 24 != 0
                              || i >= map.Cols && straight[i - map.Cols] >> 24 != 0 || i + map.Cols < straight.Length && straight[i + map.Cols] >> 24 != 0;
                Assert.True(beside, $"a coloured clear pixel at {i} beside the wash");
            }
        Assert.True(rim > 0, $"{rim} rim pixels carry the wash's colour");
    }
}
