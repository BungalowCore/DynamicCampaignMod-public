using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (F13 and F16, batch D) The map's names (Core/Data/MapNames, mod/map_names/*.json, drawn by UI/Map/NameLayer) and our
// map lines (UI/Map/BakedLine, not compiled here: their sources checked).
internal static class MapNamesTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", ".."));
    private static string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { Repo, "src" }.Concat(path).ToArray()));

    // Each playable campaign finds its theatre's file (two Pacific campaigns share one), which reads and validates; the kinds are known,
    // the names unique, the countries in capitals' worth of plain names (no regions).
    public static void EachCampaignHasItsTheatresNames()
    {
        foreach (var (campaign, theatre) in new[] { ("east_asia_1985", "pacific"), ("pacific_1985_red_tide", "pacific"), ("atlantic_1972_hold_the_gap", "atlantic") })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(campaign));
            Assert.True(definition.mapNames == theatre && WeatherTheatre.Of(definition).Id == theatre, $"{campaign}: opted into {theatre}");
            string file = MapNamesDefinition.FileFor(definition.FilePath, definition.mapNames);
            Assert.True(file != null && Path.GetFileName(file) == theatre + ".json", $"{campaign}: {file}");
            MapNamesDefinition names = MapNamesDefinition.Load(file);
            Assert.True(names.theatre == theatre && names.names.Count >= 30, $"{campaign}: {names.names.Count} names");
            Assert.True(names.names.Select(n => n.name).Distinct().Count() == names.names.Count, $"{theatre}: a name twice");
            Assert.True(names.names.Count(n => n.kind == "country") >= 10 && names.names.Count(n => n.kind == "ocean") >= 1, $"{theatre}: oceans and countries");
        }
        // (Another's campaign keeps its labels unless it opts in: never by the weather's theatre alone.)
        CampaignDefinition other = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        other.mapNames = null;
        Assert.True(MapNamesDefinition.For(other) == null, "a campaign in our folder without the key: none (its labels stay)");
        other.mapNames = "../pacific";
        Assert.True(MapNamesDefinition.For(other) == null, "only a plain theatre id");
        Assert.True(MapNamesDefinition.FileFor(TestPaths.Fixture, null) == null, "the tests' frozen fixture has none: its labels stay");
    }

    // ((Campaign editor on the globe) A player's own campaign, outside any mod's folder: its theatre's names from the mod's own
    // folder (CommanderBook.Fallback, which the game sets at start-up); its own map_names.json first; none without opting in.)
    public static void APlayersCampaignFindsTheModsNames()
    {
        string user = Path.Combine(Path.GetTempPath(), "dcm-tests", "names-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(user, "DynamicCampaignMod", "mine", "my_pacific", "campaign.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "{}");
            CommanderBook.Fallback = Path.Combine(Repo, "mod");
            string found = MapNamesDefinition.FileFor(file, "pacific");
            Assert.True(found != null && Path.GetFullPath(found) == Path.GetFullPath(Path.Combine(Repo, "mod", "map_names", "pacific.json")), $"the mod's pacific.json: {found}");
            Assert.True(MapNamesDefinition.FileFor(file, null) == null, "not opted in: none");
            Assert.True(MapNamesDefinition.FileFor(file, "../pacific") == null, "only a plain theatre id");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file), MapNamesDefinition.CampaignFile), "{}");
            Assert.True(MapNamesDefinition.FileFor(file, "pacific") == Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)), MapNamesDefinition.CampaignFile), "its own file first");
        }
        finally
        {
            try { Directory.Delete(user, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // Every water's name lies on water (the middle of its curve, by the game's heightmap; a strait's or bay's, narrow, at a quarter, the
    // middle and three quarters of it too), every country's on land.
    public static void NamesLieOnWaterOrLand()
    {
        foreach (string theatre in new[] { "pacific", "atlantic" })
        {
            MapNamesDefinition names = MapNamesDefinition.Load(Path.Combine(Repo, "mod", "map_names", theatre + ".json"));
            GeoBounds bounds = WeatherTheatre.ById(theatre).DefaultBounds;
            var wide = new GeoBounds { latMin = Math.Max(-89, bounds.latMin - 5), latMax = Math.Min(89, bounds.latMax + 5), lonMin = bounds.lonMin - 10, lonMax = bounds.lonMax + 10 };
            var nav = new NavGrid(Heightmap.Load(wide, TestPaths.Heightmap), wide);
            var wrong = new List<string>();
            foreach (MapName name in names.names)
            {
                var points = name.curve.Select(p => (X: p[1], Y: p[0])).ToList();
                List<(double X, double Y)> curve = MapNameStyle.Curve(points);
                var at = name.kind == "strait" || name.kind == "bay"
                    ? new[] { curve[curve.Count / 4], curve[curve.Count / 2], curve[curve.Count * 3 / 4] }
                    : new[] { curve[curve.Count / 2] };
                foreach (var p in at)
                    if (nav.IsWater(new GeoPoint(p.Y, p.X)) != name.IsWater)
                        wrong.Add($"{name.name} ({p.Y:0.00}, {p.X:0.00})");
            }
            Assert.True(wrong.Count == 0, $"{theatre}: on the wrong ground: {string.Join("; ", wrong)}");
        }
    }

    // Sized by the water's size; the zoom bands: an ocean gone close in, a strait only close in, a sea fading in only once it fits.
    public static void StylesAndZoomBands()
    {
        double Size(string kind) => MapNameStyle.Of(kind).Size;
        Assert.True(Size("ocean") > Size("sea") && Size("sea") > Size("gulf") && Size("gulf") > Size("bay") && Size("bay") == Size("strait"), "ocean > sea > gulf > bay, strait");
        var ocean = new MapName { name = "North Pacific Ocean", kind = "ocean" };
        var sea = new MapName { name = "Coral Sea", kind = "sea" };
        var strait = new MapName { name = "Bass Strait", kind = "strait" };
        var country = new MapName { name = "Japan", kind = "country" };
        Assert.True(MapNameStyle.Opacity(ocean, 22, 2) == 1 && MapNameStyle.Opacity(ocean, 60, 2) == 0, "an ocean: shown at the opening view, gone close in");
        Assert.True(MapNameStyle.Opacity(strait, 22, 2) == 0 && MapNameStyle.Opacity(strait, 24, 2) == 0 && MapNameStyle.Opacity(strait, 28, 2) > 0
                    && MapNameStyle.Opacity(strait, 60, 2) == 1, "a strait: hidden at the opening view (22), fading in from 24");
        Assert.True(MapNameStyle.Opacity(new MapName { name = "Bay of Biscay", kind = "bay" }, 22, 2) == 0, "a bay too");
        Assert.True(MapNameStyle.Opacity(sea, 22, 1.2) == 1 && MapNameStyle.Opacity(sea, 22, 0.5) == 0 && MapNameStyle.Opacity(sea, 22, 0.875) > 0.4,
                    "a sea: faded in as its text fits its water");
        Assert.True(MapNameStyle.Opacity(country, 22, 0) == 1, "a country: by the band alone");
        Assert.True(MapNameStyle.Opacity(new MapName { name = "Belgium", kind = "country", minPpd = 30 }, 22, 0) < 1, "a small country's own band");
    }

    // The letters laid along the curve: centred on it, left to right whichever way the points run, each turned with the curve.
    public static void LettersFollowTheCurve()
    {
        var level = new List<(double X, double Y)> { (0, 0), (100, 0) };
        List<(double X, double Y, double AngleDeg)> laid = MapNameStyle.Lay(MapNameStyle.Curve(level), new[] { 10.0, 10, 10 }, 5);
        // (30 px of letters and two 5 px gaps on a 100 px line: from 30 to 70.)
        Assert.True(Math.Abs(laid[0].X - 35) < 1e-6 && Math.Abs(laid[1].X - 50) < 1e-6 && Math.Abs(laid[2].X - 65) < 1e-6 && laid.All(l => Math.Abs(l.AngleDeg) < 1e-6),
                    $"centred: {string.Join(", ", laid.Select(l => $"{l.X:0.#}"))}");
        List<(double X, double Y, double AngleDeg)> back = MapNameStyle.Lay(MapNameStyle.Curve(new List<(double, double)> { (100, 0), (0, 0) }), new[] { 10.0, 10, 10 }, 5);
        Assert.True(back[0].X < back[2].X && Math.Abs(back[0].AngleDeg) < 1e-6, "read left to right when the points run right to left");
        // (An arch, y down: the letters climb then fall.)
        List<(double X, double Y)> arch = MapNameStyle.Curve(new List<(double, double)> { (0, 0), (100, -30), (200, 0) });
        Assert.True(arch.Any(p => Math.Abs(p.X - 100) < 1e-6 && Math.Abs(p.Y + 30) < 1e-6), "the curve passes through its points");
        List<(double X, double Y, double AngleDeg)> arched = MapNameStyle.Lay(arch, Enumerable.Repeat(12.0, 10).ToArray(), 4);
        Assert.True(arched[0].AngleDeg < -5 && arched[9].AngleDeg > 5, $"turned with the curve: {arched[0].AngleDeg:0} .. {arched[9].AngleDeg:0}");
        // (Longer than its curve: carried on past the ends.)
        List<(double X, double Y, double AngleDeg)> wide = MapNameStyle.Lay(MapNameStyle.Curve(level), Enumerable.Repeat(20.0, 8).ToArray(), 0);
        Assert.True(wide[0].X < 0 && wide[7].X > 100 && Math.Abs(wide[0].X + wide[7].X - 100) < 1e-6, "past both ends, still centred");
    }

    // The game's white labels are taken off only once our names are up (still written for the game); the lanes', weather's and typhoon
    // lines are BakedLines, never the game's Noesis MapPolylines; the drag is timed, its patches only with the developer tools (a Debug
    // build). ((Globe map, package 5) The flat map's baking went with it: a BakedLine only forwards its line to the game's renderer
    // (GlobeLines), follows no view change and draws nothing itself.)
    public static void LabelsGoAndLinesGoToTheGlobe()
    {
        Assert.True(!Source("Game", "Session", "TriassicCampaignFiles.cs").Contains("MapNames"), "the labels always written");
        string names = Source("UI", "Map", "NameLayer.cs");
        int attach = names.IndexOf("public void Attach()"), cleared = names.IndexOf("int labels = ClearGameLabels();");
        Assert.True(attach > 0 && cleared > names.IndexOf("ForegroundElements.Insert(", attach) && names.Contains("MapNamesDefinition.For(definition)"),
                    "taken off once ours are on the map, for a campaign that opted in");
        string perf = Source("UI", "Map", "MapPerf.cs");
        Assert.True(!perf.Contains("[HarmonyPatch]") && perf.Contains("if (_installed || !Game.Session.CampaignDriver.DevTools)"), "timing patches by hand, developer tools only");
        foreach (string layer in new[] { "LaneLayer.cs", "WeatherMapLayer.cs", "WaypointLayer.cs" })
            Assert.True(!Source("UI", "Map", layer).Contains("MapPolyline") && Source("UI", "Map", layer).Contains("BakedLine"), $"{layer}: our lines");
        string ui = Source("UI", "CampaignUI.cs");
        Assert.True(ui.Contains("MapPerf.Frame(frameMap);") && !ui.Contains("BakedLine.Settle") && ui.Contains("_names.Frame(_frameMap)") && ui.Contains("TickPart(\"Map names\", _namesFrame);"),
                    "timed and named each frame, nothing to settle");
        string baked = Source("UI", "Map", "BakedLine.cs");
        Assert.True(!baked.Contains("ViewportChanged") && !baked.Contains("OnRender") && baked.Contains("private void ToGlobe() => _group?.MarkDirty();"),
                    "a line follows no view change, draws nothing itself, marks its globe group");
    }

    // ((0.25.1 TEST G5) Far out, the base and group names fade, in steps of 0.05; set only when the step changes (UI/Map/LabelFade: each frame
    // the scale read and nothing else while it stands), the groups' names looked for in the tree only then. (Things appear only when zoomed
    // in further, a zoom step) Whole from 24 px a degree, 3/4 at the opening view's 22, gone at 16.)
    public static void FarOutTheLabelsFade()
    {
        Assert.True(MapLabelFade.Opacity(48) == 1 && MapLabelFade.Opacity(24) == 1 && MapLabelFade.Opacity(double.NaN) == 1, "whole a little past the opening view");
        Assert.True(Math.Abs(MapLabelFade.Opacity(22) - 0.75) < 1e-9 && Math.Abs(MapLabelFade.Opacity(20) - 0.5) < 1e-9, "fading from the opening view");
        Assert.True(MapLabelFade.Opacity(16) == 0 && MapLabelFade.Opacity(11) == 0, "gone at a far zoom");
        Assert.True(Enumerable.Range(0, 800).Select(i => MapLabelFade.Opacity(16 + i * 0.01)).Distinct().Count() <= 21, "in steps");
        string fade = Source("UI", "Map", "LabelFade.cs"), ui = Source("UI", "CampaignUI.cs");
        int frame = fade.IndexOf("public void Frame(MapBase map)");
        int early = fade.IndexOf("if (scale == _scale && !look)", frame), find = fade.IndexOf("FindGroupNames(map);", frame);
        Assert.True(frame > 0 && early > frame && find > early && fade.IndexOf("if (opacity == _opacity && !look)", frame) < find, "nothing set while the scale stands, the tree walked only on a change");
        Assert.True(ui.Contains("_labelFade.Frame(_frameMap)") && ui.Contains("TickPart(\"Label fade\", _labelFadeFrame);") && ui.Contains("new LabelFade(_baseLayer, mirror)"), "each frame, from the campaign screen");
    }

    // (Ports and airbases disappear with the zoom, small ones first) An airfield's and a minor port's marker whole down
    // to where the names are gone (16), none half a step on (11.3); a naval base's a zoom step after those (8, 5.7); in the names' steps; set on a
    // zoom from LabelFade, before its own early return for the names.
    public static void BaseMarkersFadeSmallOnesFirst()
    {
        Assert.True(BaseMarkerFade.Opacity(MapLabelFade.GonePpd, false) == 1 && BaseMarkerFade.Opacity(11.3, false) == 0, "a minor marker: 16 to 11.3");
        Assert.True(BaseMarkerFade.Opacity(8, true) == 1 && BaseMarkerFade.Opacity(5.65, true) == 0, "a naval base's: 8 to 5.7");
        Assert.True(BaseMarkerFade.Opacity(16, true) == 1 && BaseMarkerFade.Opacity(double.NaN, false) == 1, "whole when zoomed in");
        for (double ppd = 2; ppd < 30; ppd += 0.05)
        {
            double minor = BaseMarkerFade.Opacity(ppd, false), naval = BaseMarkerFade.Opacity(ppd, true);
            Assert.True(naval >= minor, $"a naval base never before a minor one ({ppd})");
            Assert.True(MapLabelFade.Opacity(ppd) == 0 || minor == 1, $"a marker whole while its name shows ({ppd})");
            Assert.True(Math.Abs(minor / MapLabelFade.Step - Math.Round(minor / MapLabelFade.Step)) < 1e-9, $"in steps ({ppd}: {minor})");
        }
        string fade = Source("UI", "Map", "LabelFade.cs");
        int frame = fade.IndexOf("public void Frame(MapBase map)"), markers = fade.IndexOf("_bases.FadeMarkers(", frame);
        Assert.True(markers > frame && markers < fade.IndexOf("if (opacity == _opacity && !look)", frame), "on every zoom, not only when the names' fade changes");
    }

    // ((Globe map, package 4: place names curved, as on the flat map) A name laid out on the globe
    // (MapNameStyle.LayOnGlobe: its own azimuthal equidistant plane about its middle, Lay as on the flat map, back onto the sphere). Ten letters
    // 10 px wide, 3 px apart, at 20 px a degree.
    private const double GlobePpd = 20, GlobePxPerRadian = GlobePpd * 180 / Math.PI;
    private static readonly double[] GlobeWidths = Enumerable.Repeat(10.0, 10).ToArray();

    // Along a great circle (the equator across the date line, in the files' continuous longitudes; a meridian) the letters' points are
    // spaced by (width + spacing) / pixels a radian along it, on it, reading east (bearing 90) and along the meridian.
    public static void GlobeNameLettersSpacedAlongTheGreatCircle()
    {
        var equator = new List<double[]> { new[] { 0.0, 150 }, new[] { 0.0, 160 }, new[] { 0.0, 170 }, new[] { 0.0, 182 } };
        var laid = MapNameStyle.LayOnGlobe(equator, GlobeWidths, 3, GlobePxPerRadian);
        Assert.True(laid.Count == 10, $"{laid.Count} letters");
        for (int i = 0; i < laid.Count; i++)
        {
            Assert.True(Math.Abs(laid[i].Lat) < 1e-9 && Math.Abs(laid[i].BearingDeg - 90) < 1e-6, $"letter {i} on the equator reading east ({laid[i].Lat}, {laid[i].BearingDeg})");
            if (i > 0)
            {
                double gap = GlobeFraming.Distance(laid[i - 1].Lat, laid[i - 1].Lon, laid[i].Lat, laid[i].Lon);
                Assert.True(Math.Abs(gap - 13 / GlobePxPerRadian) < 1e-9, $"letters {i - 1}-{i} {gap * GlobePxPerRadian:0.000} px apart");
            }
        }
        double middle = (laid[4].Lon + laid[5].Lon) / 2;
        Assert.True(Math.Abs(middle - 166) < 1e-6, $"centred on the curve's middle, past 180 kept continuous ({middle})");
        var meridian = new List<double[]> { new[] { 0.0, 140 }, new[] { 15.0, 140 }, new[] { 30.0, 140 } };
        laid = MapNameStyle.LayOnGlobe(meridian, GlobeWidths, 3, GlobePxPerRadian);
        for (int i = 1; i < laid.Count; i++)
        {
            double gap = GlobeFraming.Distance(laid[i - 1].Lat, laid[i - 1].Lon, laid[i].Lat, laid[i].Lon);
            // (Up or down the meridian: Lay reads a line with no width east to west either way.)
            Assert.True(Math.Abs(gap - 13 / GlobePxPerRadian) < 1e-9 && Math.Abs(laid[i].Lon - 140) < 1e-9 && Math.Abs(Math.Sin(laid[i].BearingDeg * Math.PI / 180)) < 1e-6,
                        $"meridian letter {i}: {gap * GlobePxPerRadian:0.000} px, lon {laid[i].Lon}, bearing {laid[i].BearingDeg}");
        }
    }

    // A name along the parallel at 60N: every letter on the parallel and reading due east (its baseline's own bearing, 90), where the great
    // circle from the first letter to the last would start some 3 degrees north of east (the reason a letter carries its own bearing).
    public static void GlobeNameBearingsAlongAParallelAt60N()
    {
        var parallel = new List<double[]> { new[] { 60.0, 0 }, new[] { 60.0, 10 }, new[] { 60.0, 20 }, new[] { 60.0, 30 }, new[] { 60.0, 40 } };
        var laid = MapNameStyle.LayOnGlobe(parallel, GlobeWidths, 3, GlobePxPerRadian);
        foreach (var (lat, lon, bearing) in laid)
            Assert.True(Math.Abs(lat - 60) < 0.05 && Math.Abs(bearing - 90) < 0.5, $"at {lat:0.000}/{lon:0.00}: bearing {bearing:0.00}");
        double chord = GlobeFraming.Bearing(laid[0].Lat, laid[0].Lon, laid[9].Lat, laid[9].Lon);
        Assert.True(chord < 89, $"the chord's own bearing {chord:0.00}, north of east");
    }

    // ((Package 4) The layout takes no camera centre, so nothing of a pan reaches it; and its continuous longitudes
    // hold: the same name a turn of the world away (its longitudes + 360) lands on the same places, a turn away, with the same bearings.
    public static void GlobeNameLayoutTheSameATurnAway()
    {
        var curve = new List<double[]> { new[] { 35.0, 128 }, new[] { 38.0, 133 }, new[] { 40.0, 139 } };
        var turned = curve.Select(p => new[] { p[0], p[1] + 360 }).ToList();
        var a = MapNameStyle.LayOnGlobe(curve, GlobeWidths, 3, GlobePxPerRadian);
        var b = MapNameStyle.LayOnGlobe(turned, GlobeWidths, 3, GlobePxPerRadian);
        for (int i = 0; i < a.Count; i++)
            Assert.True(Math.Abs(a[i].Lat - b[i].Lat) < 1e-9 && Math.Abs(a[i].Lon + 360 - b[i].Lon) < 1e-9 && Math.Abs(a[i].BearingDeg - b[i].BearingDeg) < 1e-9,
                        $"letter {i} the same a turn away");
    }

    // ((Package 4: "the globe names add work on every pan frame") NameLayer on the globe lays out only when not laid
    // out yet or once a zoom has settled (never from a pan), times the settle from the scale's last change, culls names out of view on a pan,
    // and places letters by the game's cached Latitude/Longitude properties, never by Location.
    public static void GlobeNamesLayOutOnlyAtSettleAndCullOnAPan()
    {
        string layer = Source("UI", "Map", "NameLayer.cs").Replace("\r\n", "\n");
        int start = layer.IndexOf("private void GlobeFrame(MapBase map)"), end = layer.IndexOf("private bool _offLogged", start);
        Assert.True(start > 0 && end > start, "GlobeFrame found");
        string frame = layer.Substring(start, end - start);
        int first = frame.IndexOf("LayGlobe(map);"), second = frame.IndexOf("LayGlobe(map);", first + 1), third = frame.IndexOf("LayGlobe(map);", second + 1);
        Assert.True(first > 0 && second > first && third < 0, "LayGlobe called twice in GlobeFrame");
        Assert.True(frame.LastIndexOf("if (!_globeLaid)", first) > 0 && frame.LastIndexOf("if (!_globeLaid)", first) > frame.LastIndexOf("LayGlobe", first - 1),
                    "the first: not laid out yet");
        // ((The re-score) A real hold: the scale unchanged for SettleSeconds, not one still frame between two notches of the wheel.)
        Assert.True(frame.IndexOf("else if (m.M11 != _seenScale)") > first && frame.IndexOf("else if (m.M11 != _seenScale)") < second, "a changed scale restarts the hold");
        string settle = "else if (now - _zoomSince >= SettleSeconds)";
        Assert.True(frame.IndexOf(settle) > first && frame.IndexOf(settle) < second && frame.IndexOf("\n", frame.IndexOf(settle)) < second
                    && frame.Substring(frame.IndexOf(settle) + settle.Length, second - frame.IndexOf(settle) - settle.Length).Trim().Length == 0, "the second: the zoom settled");
        Assert.True(frame.Contains("(_seenScale, _zoomSince) = (m.M11, now);"), "the settle timed from the scale's last change");
        Assert.True(frame.IndexOf("Cull(map, m, centre);") > 0 && frame.IndexOf("Cull(map, m, centre);") < first, "the cull before the matrix's early return");
        int lay = layer.IndexOf("private void LayGlobe(MapBase map)"), hide = layer.IndexOf("private static void HideGlobe", lay);
        string body = layer.Substring(lay, hide - lay);
        Assert.True(!body.Contains("SetLocation") && body.Contains("Place(") && layer.Contains("element.SetValue(MapPanel.LatitudeProperty, lat);"),
                    "letters placed by Latitude/Longitude");
    }
}
