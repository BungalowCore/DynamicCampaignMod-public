using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Map;
using Path = System.IO.Path;

// ((1.0.4 contact rings) The screens' half of the contact rings outside the game:
// - the MISSION panel's CONTACT RING row: its three choices and their distances by the waters (a real group's Battles.RingOf over the live
//   East Asia 1985 campaign: open sea, by a coast), the amber line and the order of its words, the carrier's and submarine's grey lines
//   (Map/ContactRingTexts); in the view, the row between RULES OF ENGAGEMENT and EMCON in the same segmented control; the orders list's
//   entries a task force's only, never a flight's;
// - the LAYERS switch "Contact ring": off by default, after Convoys, its tip; the layer's label;
// - the pending contact's racetracks (Map/ContactOutline): closed, every point at its distance from the stretch between the two ends, the
//   label at the northernmost point, the same points for the same contact (made once: pure).
// The contact screen's two sections are in DeploymentViewModelTests (its real contact).
internal static class ContactRingScreensTests
{
    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Repo, "src" }.Concat(parts).ToArray()));

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(WeatherSample weather = default)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => weather;
        foreach (var ai in sim.State.AiSides.Values)
            ai.NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, GeoPoint at, string nation, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = "DESRON 15", SideId = "blue", Nation = nation, Position = at, SpeedKnots = 15 };
        foreach (string unit in units)
        {
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"Ship {group.Ships.Count + 1}", Nation = nation };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    // A point of the theatre's sea `open` (over OpenSeaNm from land) or by a coast (within CoastalNm, on water), found round the blue bases.
    private static GeoPoint Waters(CampaignSim sim, bool open)
    {
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue"))
            for (int nm = 10; nm <= 600; nm += 10)
                for (int bearing = 0; bearing < 360; bearing += 30)
                {
                    GeoPoint p = GeoPoint.Offset(sim.State.Position(b), bearing, nm);
                    double coast = sim.Nav.CoastDistanceNm(p);
                    if (sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && (open ? coast >= Battles.OpenSeaNm + 5 : coast > 3 && coast <= Battles.CoastalNm - 5))
                        return p;
                }
        throw new InvalidOperationException("no such waters");
    }

    // A day at `p` (Weather.IsNight false), or a night.
    private static void Clock(CampaignSim sim, GeoPoint p, bool night)
    {
        DateTime start = sim.State.Now;
        for (int h = 0; h < 24 && Weather.IsNight(p, sim.State.Now) != night; h++)
            sim.State.Now = start.AddHours(h + 1);
        Assert.True(Weather.IsNight(p, sim.State.Now) == night, "(the clock set to day or night there)");
    }

    // ((S1, S5, view 3) The row's three choices for the waters a group is in, the one in force lit as its setting, a click (SetRing) lighting
    // another; nothing shrinking it: no amber line. A US surface group starts on Medium (its navy's).
    public static void TheMissionRowShowsTheThreeDistancesForItsWaters()
    {
        CampaignSim sim = NewSim();
        GeoPoint open = Waters(sim, true), coast = Waters(sim, false);
        TaskForce group = Group(sim, open, "US", "usn_dd_spruance", "usn_ddg_kidd");
        Clock(sim, open, night: false);
        Battles.RingNow ring = sim.Battles.RingOf(group);
        string[] choices = ContactRingTexts.Settings.Select(s => ContactRingTexts.Choice(ring, s)).ToArray();
        Assert.True(choices.SequenceEqual(new[] { "Far 110 nm", "Medium 80 nm", "Close 50 nm" }), $"open sea: {string.Join(" / ", choices)}");
        Assert.True(ring.Setting == ContactRing.Medium && ring.Nm == 80 && ContactRingTexts.NowLine(ring) == null && ContactRingTexts.RefLine(ring) == null,
                    $"Medium lit, 80 nm in force, no line: {ring.Setting} {ring.Nm}");
        Assert.True(ContactRingTexts.LayerLabel(ring) == "Contact ring · Medium · 80 nm", ContactRingTexts.LayerLabel(ring));
        sim.Battles.SetRing(group, ContactRing.Far);
        ring = sim.Battles.RingOf(group);
        Assert.True(ring.Setting == ContactRing.Far && ring.Nm == 110 && group.Ring == ContactRing.Far, $"a click on Far: {ring.Setting} {ring.Nm}");
        group.Position = coast;
        Clock(sim, coast, night: false);
        ring = sim.Battles.RingOf(group);
        choices = ContactRingTexts.Settings.Select(s => ContactRingTexts.Choice(ring, s)).ToArray();
        Assert.True(choices.SequenceEqual(new[] { "Far 65 nm", "Medium 50 nm", "Close 40 nm" }), $"by a coast ({sim.Nav.CoastDistanceNm(coast):0} nm off): {string.Join(" / ", choices)}");
    }

    // ((S2, S5, views 2 and 3) Far at night in heavy rain: "Now 75 nm: night, heavy rain" (110 x 0.8 x 0.85), the words in their order; the
    // layer's label "Contact ring · Far · 75 nm · night, heavy rain". The floor at Close leaves a ring whole: then no line.
    public static void TheAmberLineSaysWhatShrinksTheRing()
    {
        CampaignSim sim = NewSim(new WeatherSample { HeavyRain = true });
        GeoPoint open = Waters(sim, true);
        TaskForce group = Group(sim, open, "US", "usn_dd_spruance", "usn_ddg_kidd");
        sim.Battles.SetRing(group, ContactRing.Far);
        Clock(sim, open, night: true);
        Battles.RingNow ring = sim.Battles.RingOf(group);
        Assert.True(ring.Nm == 75 && ring.Shrunk.SequenceEqual(new[] { "night", "heavy rain" }), $"{ring.Nm} nm: {string.Join(", ", ring.Shrunk)}");
        Assert.True(ContactRingTexts.NowLine(ring) == "Now 75 nm: night, heavy rain", ContactRingTexts.NowLine(ring));
        Assert.True(ContactRingTexts.LayerLabel(ring) == "Contact ring · Far · 75 nm · night, heavy rain", ContactRingTexts.LayerLabel(ring));
        // (The order of the words as Core gives them, whatever is set.)
        var all = new Battles.RingNow
        {
            Setting = ContactRing.Far, FarNm = 110, MediumNm = 80, CloseNm = 50, Nm = 50,
            Shrunk = new List<string> { "night", "heavy rain", "fog", "rough sea", "radars off", "above 12 kn" },
        };
        Assert.True(ContactRingTexts.NowLine(all) == "Now 50 nm: night, heavy rain, fog, rough sea, radars off, above 12 kn", ContactRingTexts.NowLine(all));
        // Close at night: 40, held at 50 by the floor: nothing said.
        sim.Battles.SetRing(group, ContactRing.Close);
        ring = sim.Battles.RingOf(group);
        Assert.True(ring.Nm == 50 && ContactRingTexts.NowLine(ring) == null && ContactRingTexts.LayerLabel(ring) == "Contact ring · Close · 50 nm",
                    $"held at Close: {ring.Nm}, {ContactRingTexts.NowLine(ring)}");
    }

    // ((S1, S5, view 3) A carrier group's grey line with her surface distances, shown with an aircraft up or not; a submarine group's
    // "Above 12 kn her ring halves"; any other group neither.
    public static void TheCarrierAndSubmarineLines()
    {
        var carrier = new Battles.RingNow { Setting = ContactRing.Far, FarNm = 130, MediumNm = 100, CloseNm = 70, Nm = 130, Carrier = true, AircraftUp = true, SurfaceFarNm = 110, SurfaceMediumNm = 80, SurfaceCloseNm = 50 };
        Assert.True(ContactRingTexts.RefLine(carrier) == "With no aircraft up: 110 / 80 / 50", ContactRingTexts.RefLine(carrier));
        Assert.True(ContactRingTexts.Settings.Select(s => ContactRingTexts.Choice(carrier, s)).SequenceEqual(new[] { "Far 130 nm", "Medium 100 nm", "Close 70 nm" }), "her choices");
        Assert.True(ContactRingTexts.NowLine(carrier) == null, "an aircraft up, nothing shrinking: no amber line");
        // ((1.0.4: the carrier group uses the same distances as a normal ship group) None up: her choices the
        // surface distances in force, as any ship group's there; the grey line her carrier row; the amber line only what shrinks it.)
        var none = new Battles.RingNow { Setting = ContactRing.Far, FarNm = 110, MediumNm = 80, CloseNm = 50, Nm = 88, Carrier = true, AircraftUp = false, SurfaceFarNm = 110, SurfaceMediumNm = 80, SurfaceCloseNm = 50, Shrunk = new List<string> { "night" } };
        Assert.True(ContactRingTexts.RefLine(none) == "With an aircraft up: 130 / 100 / 70", ContactRingTexts.RefLine(none));
        Assert.True(ContactRingTexts.Settings.Select(s => ContactRingTexts.Choice(none, s)).SequenceEqual(new[] { "Far 110 nm", "Medium 80 nm", "Close 50 nm" }), "her choices with none up");
        Assert.True(ContactRingTexts.NowLine(none) == "Now 88 nm: night" && ContactRingTexts.LayerLabel(none) == "Contact ring · Far · 88 nm · night",
                    $"{ContactRingTexts.NowLine(none)} / {ContactRingTexts.LayerLabel(none)}");
        var boat = new Battles.RingNow { Setting = ContactRing.Medium, FarNm = 30, MediumNm = 15, CloseNm = 8, Nm = 15, Submarine = true };
        Assert.True(ContactRingTexts.RefLine(boat) == "Above 12 kn her ring halves"
                    && ContactRingTexts.Settings.Select(s => ContactRingTexts.Choice(boat, s)).SequenceEqual(new[] { "Far 30 nm", "Medium 15 nm", "Close 8 nm" }), ContactRingTexts.RefLine(boat));
        // A real carrier group with nothing up: the surface Far in her choices and in force, nothing in amber, her carrier row in grey.
        CampaignSim sim = NewSim();
        GeoPoint open = Waters(sim, true);
        string cv = sim.State.Definition.catalogue.Where(e => !e.aircraft).Select(e => e.unit).First(u => sim.Catalog.Ship(u) is DynamicCampaignMod.Core.Data.ShipSpec s && s.HasRole("Carrier"));
        TaskForce group = Group(sim, open, "US", cv, "usn_ddg_kidd");
        Clock(sim, open, night: false);
        Battles.RingNow ring = sim.Battles.RingOf(group);
        Assert.True(ring.Carrier && !ring.AircraftUp && ring.Setting == ContactRing.Far && ContactRingTexts.Choice(ring, ContactRing.Far) == "Far 110 nm"
                    && ContactRingTexts.RefLine(ring) == "With an aircraft up: 130 / 100 / 70" && ContactRingTexts.NowLine(ring) == null
                    && ContactRingTexts.LayerLabel(ring) == "Contact ring · Far · 110 nm",
                    $"a carrier, nothing up: {ContactRingTexts.Choice(ring, ContactRing.Far)}, {ContactRingTexts.NowLine(ring)}, {ContactRingTexts.LayerLabel(ring)}");
    }

    // ((S5, view 3) In the view: CONTACT RING between RULES OF ENGAGEMENT and EMCON, the same segmented control (a one-row UniformGrid of
    // 24-high buttons, the one in force lit orange and bold), the amber line (#D8A03A, 11) and the grey italic one under it; the orders list's
    // ring entries a task force's (OrdersMenu.TaskForceEntries, kept out of the right-click menu's rules), none a flight's.
    public static void TheMissionRowSitsBetweenTheRulesAndEmcon()
    {
        string xaml = Source("UI", "Mission", "MissionPanel.xaml");
        // ((1.0.4: the mission panel was too tall) Three labelled rows, no
        // headings: Engagement, Contact ring, EMCON, each a grid with its label in a 92-wide column and the same segmented control beside it;
        // the ring's two lines side by side under its buttons.)
        int rules = xaml.IndexOf("Text=\"Engagement\"", StringComparison.Ordinal), ring = xaml.IndexOf("Text=\"Contact ring\"", StringComparison.Ordinal),
            emcon = xaml.IndexOf("Text=\"EMCON\"", StringComparison.Ordinal);
        Assert.True(rules > 0 && ring > rules && emcon > ring, $"the order: rules {rules}, ring {ring}, EMCON {emcon}");
        Assert.True(!xaml.Contains("Text=\"RULES OF ENGAGEMENT\"") && !xaml.Contains("Text=\"CONTACT RING\""), "no headings of their own any more");
        XDocument doc = XDocument.Parse(xaml);
        string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
        List<XElement> blocks = doc.Descendants().Where(e => e.Name.LocalName == "Grid" && Attr(e, "Visibility") is string v && (v == "{Binding RulesVisibility}" || v == "{Binding RingVisibility}" || v == "{Binding EmconVisibility}")).ToList();
        Assert.True(blocks.Count == 3, $"three rows: {blocks.Count}");
        string Shape(XElement block) => Regex.Replace(block.Descendants().First(e => e.Name.LocalName == "ItemsControl").ToString(), "ItemsSource=\"[^\"]*\"", "");
        Assert.True(Shape(blocks[1]) == Shape(blocks[0]) && Shape(blocks[1]) == Shape(blocks[2]), "the same segmented control as the rules and EMCON");
        Assert.True(blocks.All(b => b.Descendants().First(e => e.Name.LocalName == "ColumnDefinition").Attribute("Width")?.Value == "92"
                                     && b.Elements().First(e => e.Name.LocalName == "TextBlock") is XElement label && Attr(label, "FontSize") == "12" && Attr(label, "Foreground") == "#FF9AA0A6"),
                    "each row's label in the steering rows' 92-wide column");
        XElement now = blocks[1].Descendants().First(e => Attr(e, "Text") == "{Binding RingNow}"), reference = blocks[1].Descendants().First(e => Attr(e, "Text") == "{Binding RingRef}");
        Assert.True(Attr(now, "Foreground") == "#FFD8A03A" && Attr(now, "FontSize") == "11" && Attr(now, "Visibility") == "{Binding RingNowVisibility}"
                    && Attr(reference, "FontStyle") == "Italic" && Attr(reference, "Foreground") == "#FF9AA0A6" && Attr(reference, "Visibility") == "{Binding RingRefVisibility}"
                    && now.Parent == reference.Parent && now.Parent.Name.LocalName == "WrapPanel" && Attr(now.Parent, "Visibility") == "{Binding RingLinesVisibility}",
                    "the amber line and the grey italic one, side by side on one line");
        // (The steering folded under direct control: its heading, note and Show / Hide on one line, the rest in a body that can be collapsed.)
        XElement steering = doc.Descendants().First(e => Attr(e, "Visibility") == "{Binding SteeringVisibility}");
        XElement body = steering.Descendants().First(e => Attr(e, "Visibility") == "{Binding SteeringBodyVisibility}");
        Assert.True(steering.Descendants().Any(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding ToggleSteeringCommand}" && Attr(e, "Content") == "{Binding SteeringFoldText}"
                                                    && Attr(e, "Visibility") == "{Binding SteeringFoldVisibility}" && Attr(e, "Focusable") == "False" && !body.Descendants().Contains(e))
                    && body.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Stances}") && body.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Priorities}")
                    && body.Descendants().Any(e => Attr(e, "Command") == "{Binding DrawLimitCommand}") && body.Descendants().Any(e => Attr(e, "Text") == "{Binding CommanderTitle}")
                    && !body.Descendants().Any(e => Attr(e, "Text") == "COMMANDER'S STEERING" || Attr(e, "Text") == "Used when you release it."),
                    "the steering: heading, note and Show on one line; stance, priorities and limits in the body that folds");
        string model = Source("UI", "Mission", "MissionPanelViewModel.cs");
        Assert.True(model.Contains("SteeringBodyVisibility = automatic || _steeringOpened ? Visibility.Visible : Visibility.Collapsed;")
                    && model.Contains("SteeringFoldVisibility = automatic ? Visibility.Collapsed : Visibility.Visible;"),
                    "folded only under direct control, until Show");
        foreach (string member in new[] { "RingRows", "RingVisibility", "RingNow", "RingNowVisibility", "RingRef", "RingRefVisibility", "RingLinesVisibility", "RingTip",
                                          "SteeringBodyVisibility", "SteeringFoldVisibility", "SteeringFoldText", "ToggleSteeringCommand" })
            Assert.True(Regex.IsMatch(model, $@"public [\w<>\.]+ {member}\b"), $"the panel's {member}");
        Assert.True(model.Contains("entries.Where(e => e.Rule && !e.Emcon && !e.Ring)") && model.Contains("Mover is TaskForce && ring.Count > 0 ? ring[0].RingState : null")
                    && !model.Contains("RingOf("), "the rules without the ring; the ring a task force's, worked out once (the entries' own)");
        string menu = Source("UI", "Map", "OrdersMenu.cs");
        int taskForce = menu.IndexOf("private static void TaskForceEntries(", StringComparison.Ordinal), ringAt = menu.IndexOf("entry.Rule = entry.Ring = true;", StringComparison.Ordinal);
        int flight = menu.IndexOf("private static void FlightEntries(", StringComparison.Ordinal);
        int taskForceEnd = menu.IndexOf("internal static string SetEmcon(", StringComparison.Ordinal);
        Assert.True(flight > 0 && taskForce > 0 && ringAt > taskForce && ringAt < taskForceEnd && Regex.Matches(menu, @"\.Ring = true").Count == 1,
                    "the ring entries in a task force's list only (TaskForceEntries), never a flight's");
        Assert.True(menu.Contains("all.Where(e => e.Rule && !e.Emcon && !e.Ring)"), "not in the right-click menu's rules");
    }

    // ((S5) The LAYERS switch: after Convoys, before Day and night; its glyph; its tip; off by default (a new options file and an
    // older one alike: no initialiser), saved as the others.
    public static void TheLayerSwitchIsOffByDefaultAfterConvoys()
    {
        string layers = Source("UI", "Map", "IntelLayers.cs");
        int make = layers.IndexOf("public static List<IntelToggle> Make(Action changed)", StringComparison.Ordinal);
        List<string> names = Regex.Matches(layers.Substring(0, make), @"Toggle\((""[^""]+""|\w+),").Select(m => m.Groups[1].Value).ToList();
        int convoys = names.IndexOf("\"Convoys\"");
        Assert.True(convoys >= 0 && names[convoys + 1] == "ContactRing" && names[convoys + 2] == "DayNight", $"after Convoys: {string.Join(", ", names)}");
        Assert.True(layers.Contains("internal const string ContactRing = \"Contact ring\";")
                    && layers.Contains("Toggle(ContactRing, \"round the selected group of ours: how far off it opens a fight. Off by default.\",")
                    && layers.Contains("\"M 9,4 A 7,7 0 1 1 8.9,4 M 9,10 A 1,1 0 1 1 8.9,10 M 16,8 L 19,11 L 16,14 L 13,11 Z\", () => ModOptions.Current.ShowContactRing, v => ModOptions.Current.ShowContactRing = v)"),
                    "its name, tip, glyph and option");
        string options = Source("Game", "Session", "ModOptions.cs");
        Assert.True(options.Contains("public bool ShowContactRing;"), "off by default");
        string ui = Source("UI", "CampaignUI.cs");
        Assert.True(ui.Contains("_contactRing.Hidden = _scene != null || !Game.Session.ModOptions.Current.ShowContactRing;") && ui.Contains("_contactRing.Follow(Singleton<CampaignViewModel>.Instance.SelectedGroup);")
                    && ui.Contains("_contactRing.Detach") && ui.Contains("_contactRing.Attach"), "the layer wired as the horizon's");
        // (The layer itself needs the game's map: its cadence and look read from its source, whose ring it draws tested below.)
        string layer = Source("UI", "Map", "ContactRingLayer.cs");
        int follow = layer.IndexOf("public void Follow(", StringComparison.Ordinal), hide = layer.IndexOf("private void Hide()", StringComparison.Ordinal);
        string body = layer.Substring(follow, hide - follow);
        Assert.True(layer.Contains("RecomputeSeconds = 1") && body.Contains("if (!fresh && _clock.Elapsed.TotalSeconds < RecomputeSeconds)\r\n                return;".Replace("\r\n", layer.Contains("\r\n") ? "\r\n" : "\n"))
                    && !Regex.IsMatch(body, @"\.(Select|Where|ToList|ToArray)\(") && layer.Contains("ContactRingTexts.Shown(_sim.State, group)")
                    && layer.Contains("GlobeGroup = GlobeLines.Ring") && layer.Contains("StrokeThickness = 1.5f"), "nothing between two recomputes, no LINQ, whose ring by Shown, the game's line, 1.5 thick");
    }

    // ((S5) Whose ring the layer draws (ContactRingTexts.Shown): a task force of his side he commands, still in the campaign; never
    // an enemy's, a flight's, nor a group gone.
    public static void TheLayerDrawsOnlyHisOwnTaskForces()
    {
        CampaignSim sim = NewSim();
        GeoPoint open = Waters(sim, true);
        TaskForce ours = Group(sim, open, "US", "usn_dd_spruance", "usn_ddg_kidd");
        TaskForce theirs = Group(sim, open, "Soviet", "wp_rkr_slava");
        theirs.SideId = "red";
        Flight flight = sim.State.Flights.FirstOrDefault(f => f.SideId == "blue") ?? new Flight { Id = sim.State.NextId(), SideId = "blue", Position = open };
        if (!sim.State.Flights.Contains(flight))
            sim.State.Flights.Add(flight);
        Assert.True(ContactRingTexts.Shown(sim.State, ours) && Career.Commands(sim.State, ours), "his own task force");
        Assert.True(!ContactRingTexts.Shown(sim.State, theirs), "never an enemy's");
        Assert.True(!ContactRingTexts.Shown(sim.State, flight), "never a flight's");
        sim.State.TaskForces.Remove(ours);
        Assert.True(!ContactRingTexts.Shown(sim.State, ours), "nor a group gone");
        Assert.True(Source("UI", "Map", "ContactRingTexts.cs").Contains("&& Career.Commands(state, group)"), "(an allied commander's group in Career: Career.Commands)");
    }

    // ((S4-S5, views 4 and 5) A racetrack round two ends: closed, every point at its distance from the stretch between them (within 2 %: the
    // rule's own measure flattens the sphere on the point's latitude), its
    // label at its northernmost point, the same points for the same ends (pure: made once); ends together, a circle; the labels' words.
    public static void TheOutlineIsARacetrackRoundTheTwoEnds()
    {
        var cases = new[]
        {
            (A: new GeoPoint(26.0, 128.0), B: new GeoPoint(26.6, 129.0), Nm: 80.0),
            (A: new GeoPoint(26.0, 128.0), B: new GeoPoint(26.6, 129.0), Nm: 250.0),
            (A: new GeoPoint(60.0, -20.0), B: new GeoPoint(61.5, -21.0), Nm: 160.0),
            (A: new GeoPoint(30.0, 179.0), B: new GeoPoint(30.5, 181.5), Nm: 110.0),
            (A: new GeoPoint(30.0, 140.0), B: new GeoPoint(30.0, 140.0), Nm: 50.0),
        };
        foreach (var (a, b, nm) in cases)
        {
            List<GeoPoint> points = ContactOutline.Racetrack(a, b, nm);
            Assert.True(points.Count > 36 && points[0].Lat == points[points.Count - 1].Lat && points[0].Lon == points[points.Count - 1].Lon, $"closed ({points.Count} points)");
            foreach (GeoPoint p in points)
            {
                double off = ContactRings.ToSegmentNm(p, a, b);
                Assert.True(Math.Abs(off - nm) <= nm * 0.02, $"{a}-{b} at {nm} nm: a point {off:0.0} nm off the stretch");
            }
            GeoPoint top = ContactOutline.Top(points);
            Assert.True(points.All(p => p.Lat <= top.Lat) && points.Contains(top), "the label at the northernmost point");
            List<GeoPoint> again = ContactOutline.Racetrack(a, b, nm);
            Assert.True(again.Count == points.Count && again.Zip(points, (x, y) => x.Lat == y.Lat && x.Lon == y.Lon).All(s => s), "the same points again");
            // Round both ends: points at nm from each, beyond it along the line.
            Assert.True(points.Any(p => Math.Abs(GeoPoint.DistanceNm(p, a) - nm) < 0.01 * nm && GeoPoint.DistanceNm(p, b) > GeoPoint.DistanceNm(a, b))
                        && points.Any(p => Math.Abs(GeoPoint.DistanceNm(p, b) - nm) < 0.01 * nm && GeoPoint.DistanceNm(p, a) >= GeoPoint.DistanceNm(a, b)), "round both ends");
        }
        Assert.True(ContactOutline.Label("Contact", 80) == "Contact · 80 nm" && ContactOutline.Label("Ships can join", 160) == "Ships can join · 160 nm"
                    && ContactOutline.Label("Aircraft can join", 250) == "Aircraft can join · 250 nm" && ContactOutline.Apart(80.4) == "80 nm", "the labels");
        string layer = Source("UI", "Map", "EngagementLayer.cs");
        Assert.True(layer.Contains("if (!ReferenceEquals(engagement, _tracked))") && layer.Contains("var (his, theirs, shipsNm, aircraftNm) = sim.Battles.JoinArea(engagement);")
                    && !layer.Contains("TheirAt") && layer.Contains("ContactOutline.Apart(engagement.ApartNm)") && layer.Contains("Track(ApartColour, \"6,4\")"),
                    "made once a contact, round JoinArea's ends (never TheirAt), the dashed line with ApartNm");
        Assert.True(layer.Contains("ContactOutline.ApartLine(his, theirs)") && layer.Contains("ContactOutline.ApartLabelShift(his, theirs)"), "the line trimmed, its label shifted");
    }

    // (The dashed line stops short of each end: 12 nm, at most 15 % of
    // the distance; its label 16 px to the side of the middle, on the upper side.
    public static void TheDashedLineStopsShortAndItsLabelSitsBeside()
    {
        GeoPoint a = new GeoPoint(26.0, 128.0);
        foreach (var (apart, trim) in new[] { (80.0, 12.0), (20.0, 3.0), (200.0, 12.0) })
        {
            GeoPoint b = GeoPoint.Offset(a, 60, apart);
            var (from, to) = ContactOutline.ApartLine(a, b);
            Assert.True(Math.Abs(GeoPoint.DistanceNm(a, from) - trim) < 0.01 && Math.Abs(GeoPoint.DistanceNm(b, to) - trim) < 0.01
                        && Math.Abs(GeoPoint.DistanceNm(from, to) - (apart - 2 * trim)) < 0.05, $"{apart} nm apart: {trim} nm short of each end");
        }
        var east = ContactOutline.ApartLabelShift(a, GeoPoint.Offset(a, 90, 80));
        var north = ContactOutline.ApartLabelShift(a, GeoPoint.Offset(a, 0, 80));
        var northEast = ContactOutline.ApartLabelShift(a, GeoPoint.Offset(a, 45, 80));
        Assert.True(Math.Abs(east.X) < 0.5 && Math.Abs(east.Y + 16) < 0.5, $"a line east: above it ({east.X:0.0}, {east.Y:0.0})");
        Assert.True(Math.Abs(Math.Abs(north.X) - 16) < 0.5 && Math.Abs(north.Y) < 0.5, $"a line north: beside it ({north.X:0.0}, {north.Y:0.0})");
        Assert.True(northEast.Y < 0 && Math.Abs(Math.Sqrt(northEast.X * northEast.X + northEast.Y * northEast.Y) - 16) < 0.01, $"a line north-east: 16 px off, on its upper side ({northEast.X:0.0}, {northEast.Y:0.0})");
    }
}
