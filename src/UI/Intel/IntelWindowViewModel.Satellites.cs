using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Intel
{
    // (Rework O6: SATELLITES, the timetable with it) The next 24 hours of passes, ours and the
    // enemy's: a timeline (ours above, the enemy's below, night shaded at the theatre's middle), the timetable (time, satellite and its kind,
    // what it overflies and sees, our groups under an enemy pass) ((Rework P8, package U: the EMCON hint and its buttons
    // gone: the game master knows where our groups are, so EMCON Off buys nothing on the map)); right, the pass tracks with their swaths on the theatre's chart (the map
    // layer's drawings: ours light blue, the enemy's hostile red), and what the last passes told. (A pass clicked is SELECTED:
    // highlighted and drawn on the window's chart; its Show centres the map on it and puts the window away.)
    // (The tracks' geometry made again only when the passes shown change (their keys, the track choice, the selection); our groups'
    // rings, which move, are their own list, set each 10-minute tick.)
    public sealed partial class IntelWindowViewModel
    {
        public ObservableCollection<PassRow> Passes { get; } = new ObservableCollection<PassRow>();
        public ObservableCollection<TimelineMark> TimelineMarks { get; } = new ObservableCollection<TimelineMark>();
        public ObservableCollection<ChartLine> NightBands { get; } = new ObservableCollection<ChartLine>();
        // (An ObservableCollection: a list given again by the same reference is never read again by the view.)
        public ObservableCollection<TimelineTick> TimelineTicks { get; } = new ObservableCollection<TimelineTick>();
        public ObservableCollection<ChartLine> TrackLines { get; } = new ObservableCollection<ChartLine>();
        public ObservableCollection<ChartMark> TrackMarks { get; } = new ObservableCollection<ChartMark>();
        public ObservableCollection<ChartMark> OurRings { get; } = new ObservableCollection<ChartMark>();
        public ObservableCollection<RecentRow> Recent { get; } = new ObservableCollection<RecentRow>();
        public List<IntelChoice> TrackChoices { get; } = new List<IntelChoice>();
        public const double TimelineWidth = 1000, TimelineHeight = 64;
        private string _trackChoice = "next3", _selectedPass, _tracksDrawn;
        // ((1.0.1 sat-globe) The pass tracks on a small globe centred on the theatre (Core/Geo/OrthoGlobe): its texture painted
        // once per theatre (IntelGlobe), its projection, the disc and the theatre's outline as the two copies' clips (the faint whole orbit, the
        // strong part over the theatre).
        public double GlobeWidth => OrthoGlobe.Width;
        public double GlobeHeight => OrthoGlobe.Height;
        private OrthoGlobe _globe;
        private TextureSource _globeTexture;
        public TextureSource Globe { get => _globeTexture; private set => Set(ref _globeTexture, value); }
        private Geometry _discClip, _theatreClip;
        public Geometry DiscClip { get => _discClip; private set => Set(ref _discClip, value); }
        public Geometry TheatreClip { get => _theatreClip; private set => Set(ref _theatreClip, value); }
        // (The strip's length: from the hour before now to the hour after now + 24 h, so the last pass listed sits on it: 24 or 25 hours.)
        private double _timelineHours = 24;

        private string _nowText, _passesNone;
        private double _nowLeft;
        public string NowText { get => _nowText; private set => Set(ref _nowText, value); }
        public double NowLeft { get => _nowLeft; private set => Set(ref _nowLeft, value); }
        public string PassesNone { get => _passesNone; private set { if (Set(ref _passesNone, value)) OnChanged(nameof(PassesNoneVisibility)); } }
        public Visibility PassesNoneVisibility => IntelInk.Shown(!string.IsNullOrEmpty(_passesNone));
        public Visibility RecentNoneVisibility => IntelInk.Shown(Recent.Count == 0);
        // (The KH-11 is the enemy's for a Soviet player: SatelliteOrbits.SetOf.)
        public string OrbitsNote => "orbits are worked out once a day · about 1-2 useful passes a day over an area per side; "
                                    + (SatelliteOrbits.Soviet(_sim.State.Definition.Side(_sim.State.PlayerSideId)) ? "their" : "our") + " one KH-11 is rarer";
        public Brush OursInk => IntelInk.Ours;
        public Brush EnemyInk => IntelInk.Hostile;
        public Brush FriendlyInk => IntelInk.Friendly;

        private void MakeSatellites()
        {
            foreach (var (key, name) in new[] { ("next3", "Next 3 passes"), ("day", "24 h"), ("ours", "Ours only") })
                TrackChoices.Add(new IntelChoice { Key = key, Name = name, On = key == _trackChoice, Command = Command($"INTEL tracks {name}", () => ChooseTracks(key)) });
        }

        private void ChooseTracks(string key)
        {
            _trackChoice = key;
            foreach (IntelChoice c in TrackChoices)
                c.On = c.Key == key;
            DrawTracks();
        }

        private long _timelineFor = -1;
        private string _marksDrawn;

        // The strip's hours from the hour before `now`: to the hour after now + 24 h (24 on the hour, else 25).
        internal static double TimelineHours(DateTime now)
        {
            DateTime start = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Kind);
            DateTime end = now.AddHours(24);
            DateTime top = new DateTime(end.Year, end.Month, end.Day, end.Hour, 0, 0, end.Kind);
            if (top < end)
                top = top.AddHours(1);
            return (top - start).TotalHours;
        }

        // `watch`: the watch's own list changed (a pass over, a new day): the last passes listed again; else only the 10-minute tick.
        private void SyncSatellites(bool watch)
        {
            CampaignState state = _sim.State;
            RowSync.Sync(Passes, _passLines, r => r.Key, p => p.Key, MakePass, FillPass);
            PassesNone = !state.Definition.fogOfWar ? "The fog of war is off: no satellite passes are worked out." : _passLines.Count == 0 ? "No pass in the next 24 hours." : "";
            if (_selectedPass != null && _passLines.All(p => p.Key != _selectedPass))
                _selectedPass = null;
            foreach (PassRow row in Passes)
                row.Selected = row.Key == _selectedPass;
            // (The timeline: its hour ticks and night once an hour of game time, its marks with the list.)
            DateTime start = new DateTime(state.Now.Year, state.Now.Month, state.Now.Day, state.Now.Hour, 0, 0);
            // ((1.0.1 sat-globe, the second small fix) To the hour after now + 24 h: the passes are listed to now + 24 h (IntelBoard.Passes).)
            double span = TimelineHours(state.Now);
            long hour = start.Ticks / TimeSpan.TicksPerHour * 2 + (span > 24 ? 1 : 0);
            if (hour != _timelineFor)
            {
                _timelineFor = hour;
                _timelineHours = span;
                TimelineTicks.Clear();
                for (int h = 0; h <= 24; h += 2)
                    TimelineTicks.Add(new TimelineTick { Left = h / span * TimelineWidth, Text = start.AddHours(h).ToString("HH:00", CultureInfo.InvariantCulture) });
                NightBands.Clear();
                if (state.Definition.bounds is Core.Data.GeoBounds b)
                {
                    var middle = new GeoPoint((b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2);
                    double from = -1;
                    int quarters = (int)Math.Round(span * 4);
                    for (int q = 0; q <= quarters; q++)
                    {
                        bool night = SatelliteOrbits.SunElevationDeg(middle, start.AddMinutes(q * 15)) < 0;
                        if (night && from < 0)
                            from = q;
                        if ((!night || q == quarters) && from >= 0)
                        {
                            double x0 = from / quarters * TimelineWidth, x1 = (double)q / quarters * TimelineWidth;
                            NightBands.Add(new ChartLine { Data = Geometry.Parse(string.Format(CultureInfo.InvariantCulture, "M {0:0.#},26 L {1:0.#},26 L {1:0.#},36 L {0:0.#},36 Z", x0, x1)), Fill = NightFill, Ink = IntelInk.None, Thickness = 0 });
                            from = -1;
                        }
                    }
                }
            }
            NowLeft = (state.Now - start).TotalHours / _timelineHours * TimelineWidth;
            NowText = $"now {TimeText.Clock(state.Now)}";
            // (The marks made again only when the passes listed or the timeline's hour changed, not at every 10-minute sync.)
            string marks = hour + "|" + string.Join(",", _passLines.Select(p => p.Key));
            if (marks != _marksDrawn)
            {
                _marksDrawn = marks;
                TimelineMarks.Clear();
                foreach (IntelBoard.PassLine p in _passLines)
                    TimelineMarks.Add(new TimelineMark { Left = (p.At - start).TotalHours / _timelineHours * TimelineWidth - 7, Top = p.Ours ? 14 : 24, Ink = p.Ours ? IntelInk.Ours : IntelInk.Hostile, Tip = $"{p.Name} {p.Time} · {p.KindName}" });
            }
            // (The last passes: listed again when the watch reported one, their ages every 10-minute tick.)
            Recent.Clear();
            if (_sim.Satellites != null)
                foreach (SatelliteWatch.RecentPass r in _sim.Satellites.Recent)
                {
                    int kind = (int)r.Pass.Satellite.Kind;
                    double hours = Math.Max(0, (state.Now - r.Pass.Time).TotalHours);
                    AgeStep step = hours < 2 ? AgeStep.Fresh : hours < 6 ? AgeStep.Stale : AgeStep.Old;
                    Recent.Add(new RecentRow
                    {
                        Name = $"{(r.Pass.Player ? "" : "Enemy ")}{r.Pass.Name} · {TimeText.At(r.Pass.Time, state.Now)}", NameInk = r.Pass.Player ? IntelInk.OursName : IntelInk.HostileName,
                        GlyphInk = r.Pass.Player ? IntelInk.Ours : IntelInk.Hostile, KindName = IntelBoard.KindName(r.Pass.Satellite.Kind), KindFill = IntelInk.KindFill[kind], KindInk = IntelInk.KindInk[kind],
                        Ago = $"{TimeText.Span(hours)} ago", AgoInk = AgeBrushes.For(step),
                        // ((Rework P8, package U) The pass's own words: the game master acts on what it knows, so no "does not act on it yet".)
                        Text = r.Text,
                    });
                }
            OnChanged(nameof(RecentNoneVisibility));
            // (The theatre's globe: painted when this tab is first shown, once a theatre; its projection and clips made once.)
            if (_globe == null && state.Definition.bounds is Core.Data.GeoBounds theatre)
            {
                _globe = OrthoGlobe.For(theatre);
                DiscClip = Geometry.Parse(_globe.Disc());
                TheatreClip = _globe.Outline() is string outline ? Geometry.Parse(outline) : DiscClip;
            }
            Globe ??= IntelGlobe.Of(_sim);
            DrawTracks();
            DrawRings();
        }

        private static readonly Brush NightFill = new SolidColorBrush(Color.FromArgb(255, 0x1B, 0x1D, 0x20));

        private PassRow MakePass(IntelBoard.PassLine p)
        {
            int kind = (int)p.Kind;
            var row = new PassRow
            {
                Key = p.Key, Label = p.Label, Time = p.Time, Name = p.Name, NameInk = p.Ours ? IntelInk.OursName : IntelInk.HostileName, GlyphInk = p.Ours ? IntelInk.Ours : IntelInk.Hostile,
                KindName = p.KindName, KindFill = IntelInk.KindFill[kind], KindInk = IntelInk.KindInk[kind], SwathLine = $"swath {p.Swath} · {(p.Ours ? "ours" : "enemy")}",
                Overflies = p.Overflies, Sees = p.Sees,
            };
            row.SelectCommand = Command("INTEL: select a pass", () =>
            {
                _selectedPass = row.Key == _selectedPass ? null : row.Key;
                foreach (PassRow r in Passes)
                    r.Selected = r.Key == _selectedPass;
                DrawTracks();
            });
            row.ShowCommand = Command("INTEL: show a pass", () => ShowOnMap(row.Label));
            FillPass(row, p);
            return row;
        }

        private static void FillPass(PassRow row, IntelBoard.PassLine p)
        {
            // ((1.0.1 sat-globe, the first small fix) The day on a line of its own: "to 00:38 · 2…" was cut in the 70-pixel column.)
            row.Until = $"to {p.Until}";
            row.Day = p.Day ?? "";
            row.In = p.In;
            row.Over = p.Over;
            row.OverNote = p.OverNote;
            row.Warn = p.Warn;
            row.Next = p.Next;
        }

        // The pass tracks on the globe: the chosen passes' swath bands (faint fill, dashed edges, dotted centre line), each along its orbit from
        // rim to rim (SatelliteOrbits.WholeOrbit: worked out here, for the drawing only), the window drawing them twice (faint whole, strong
        // clipped to the theatre); a label each, pushed down past the ones already placed (the selected pass's first); the selected one drawn
        // bolder, in the mod's orange. Only when what is shown changes (_tracksDrawn).
        private void DrawTracks()
        {
            if (_globe == null)
                return;
            IEnumerable<IntelBoard.PassLine> chosen = _trackChoice == "ours" ? _passLines.Where(p => p.Ours) : _trackChoice == "day" ? _passLines : _passLines.Take(3);
            List<IntelBoard.PassLine> shown = chosen.ToList();
            if (_selectedPass != null && _passLines.FirstOrDefault(p => p.Key == _selectedPass) is IntelBoard.PassLine picked && !shown.Contains(picked))
                shown.Add(picked);
            string drawn = _trackChoice + "|" + _selectedPass + "|" + string.Join(",", shown.Select(p => p.Key));
            if (drawn == _tracksDrawn)
                return;
            _tracksDrawn = drawn;
            TrackLines.Clear();
            TrackMarks.Clear();
            var track = new List<GeoPoint>();
            var left = new List<GeoPoint>();
            var right = new List<GeoPoint>();
            // (The selected pass drawn last, over the others.)
            foreach (IntelBoard.PassLine p in shown.Where(p => p.Key != _selectedPass).Concat(shown.Where(p => p.Key == _selectedPass)))
            {
                bool selected = p.Key == _selectedPass;
                Brush ink = selected ? IntelInk.Orange : p.Ours ? IntelInk.Ours : IntelInk.Hostile;
                SatelliteOrbits.WholeOrbit(p.Pass, SatelliteOrbits.GlobeHalfMinutes, track, left, right);
                Add(new ChartLine { Data = Parsed(_globe.Polygon(left, right)), Fill = selected ? SelectedFill : p.Ours ? OursFill : EnemyFill, Ink = IntelInk.None, Thickness = 0 });
                Add(new ChartLine { Data = Parsed(_globe.Polyline(left)), Ink = ink, Thickness = selected ? 2 : 1.2, Dashes = "6,4", Fade = selected ? 1 : 0.8 });
                Add(new ChartLine { Data = Parsed(_globe.Polyline(right)), Ink = ink, Thickness = selected ? 2 : 1.2, Dashes = "6,4", Fade = selected ? 1 : 0.8 });
                Add(new ChartLine { Data = Parsed(_globe.Polyline(track)), Ink = ink, Thickness = selected ? 2.2 : 1.6, Dashes = "1,3" });
            }
            // The labels: at each pass's middle over the theatre, pushed down 17 at a time past those placed (the selected pass's first).
            var placed = new List<(double X, double Y, double W)>();
            foreach (IntelBoard.PassLine p in shown.Where(p => p.Key == _selectedPass).Concat(shown.Where(p => p.Key != _selectedPass).Reverse()))
            {
                var (x, y, front) = _globe.Project(p.Pass.Label.Lat, p.Pass.Label.Lon);
                if (!front)
                    continue;
                bool selected = p.Key == _selectedPass;
                string text = $"{p.Name} {p.Time}";
                double w = 18 + text.Length * 7.3, at = y;
                for (int guard = 0; guard < 20 && placed.Any(b => x < b.X + b.W && b.X < x + w && at - 10 < b.Y + 7 && b.Y - 10 < at + 7); guard++)
                    at += 17;
                placed.Add((x, at, w));
                Brush name = selected ? IntelInk.Orange : p.Ours ? IntelInk.OursName : IntelInk.HostileName;
                FontWeight weight = selected ? FontWeights.Bold : FontWeights.Normal;
                if (Math.Abs(at - y) < 0.5)
                    TrackMarks.Add(new ChartMark { Left = x + 6, Top = y - 9, Text = text, Ink = name, Shape = Dot, Weight = weight });
                else
                {
                    // (Pushed: the dot stays on the pass, the name below the others.)
                    TrackMarks.Add(new ChartMark { Left = x + 6, Top = y - 9, Text = "", Ink = name, Shape = Dot });
                    TrackMarks.Add(new ChartMark { Left = x + 6, Top = at - 9, Text = text, Ink = name, Shape = null, Weight = weight });
                }
            }
        }

        private static Geometry Parsed(string data) => data == null ? null : Geometry.Parse(data);

        private void Add(ChartLine line)
        {
            if (line.Data != null)
                TrackLines.Add(line);
        }

        // Our groups at sea as friendly rings on the globe (ours: known), set again each tick: they move. One on the far side isn't drawn.
        private void DrawRings()
        {
            OurRings.Clear();
            if (_globe == null)
                return;
            foreach (TaskForce t in IntelBoard.OurGroups(_sim.State))
            {
                var (x, y, front) = _globe.Project(t.Position.Lat, t.Position.Lon);
                if (front)
                    OurRings.Add(new ChartMark { Left = x - 4, Top = y - 4, Text = "", Ink = IntelInk.Friendly, Shape = SmallRing });
            }
        }

        private static readonly Brush OursFill = new SolidColorBrush(Color.FromArgb(0x22, 0x7C, 0xC0, 0xFF));
        private static readonly Brush EnemyFill = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0x4B, 0x3E));
        private static readonly Brush SelectedFill = new SolidColorBrush(Color.FromArgb(0x33, 0xF0, 0xA0, 0x30));
        private static readonly Geometry Dot = Geometry.Parse("M 0,9 A 3,3 0 1 1 0.01,9 Z");
        private static readonly Geometry SmallRing = Geometry.Parse("M 4,0 A 4,4 0 1 1 3.99,0 Z");
    }
}
