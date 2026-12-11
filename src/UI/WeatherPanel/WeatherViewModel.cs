using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.WeatherPanel
{
    // A layer tile of the weather panel: its name, a small preview of its colours (the scale's gradient), lit while chosen.
    public sealed class LayerTile : Observable
    {
        internal WeatherLayer Layer;
        private bool _selected;
        public string Name { get; internal set; }
        public string Tip { get; internal set; }
        public Brush Preview { get; internal set; }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand Command { get; internal set; }
    }

    // A line of the effect zones' legend: the zone's colour, what it means, C3's rule in the tooltip.
    public sealed class LegendItem
    {
        public string Text { get; internal set; }
        public string Tip { get; internal set; }
        public Brush Swatch { get; internal set; }
    }

    // A label placed along a bar (the colour scale's ticks, the timeline's days and hours): its text and its left margin.
    public sealed class PlacedLabel
    {
        public string Text { get; internal set; }
        public Thickness Margin { get; internal set; }
        public TextAlignment Alignment { get; internal set; }
        public float Width { get; internal set; }
    }

    // A storm card (category badge, name, wind kn, pressure hPa), lit while its track is drawn.
    public sealed class StormItem : Observable
    {
        internal string Id;
        private bool _selected;
        private string _figures, _category, _moving;
        public string Badge { get; internal set; }
        public Brush BadgeBrush { get; internal set; }
        public string Title { get; internal set; }
        public string Category { get => _category; internal set => Set(ref _category, value); }
        public string Figures { get => _figures; internal set => Set(ref _figures, value); }
        public string Moving { get => _moving; internal set => Set(ref _moving, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand Command { get; internal set; }
    }

    // A cell of the day timeline (every 3 h from now to +72 h): lit up to the moment shown, that one brightest; a day's first cell marked.
    public sealed class TimeCell : Observable
    {
        internal int Hours;
        private bool _lit, _current, _dayStart;
        private string _tip;
        public bool Lit { get => _lit; internal set => Set(ref _lit, value); }
        public bool Current { get => _current; internal set => Set(ref _current, value); }
        public bool DayStart { get => _dayStart; internal set => Set(ref _dayStart, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public ICommand Command { get; internal set; }
    }

    // (Rework C2, Windy-based) The weather panel: a game window on
    // the left, opened and closed from the bottom bar as the Formation Manager is (CampaignUI.SetWeatherOpen), its overlay on the map while
    // it is open (UI/Map/WeatherMapLayer reads this model). In it, as on Windy: the layer tiles (one main colour layer at a time, each tile
    // with a preview of its colours), the "show on map" switches (wind particles, isobars, effect zones, rain and fog symbols), the effect
    // zones' legend, the storm cards (a click draws that storm's track, its 72 h forecast and cone), the day timeline (play, Now, a cell
    // every 3 h to +72 h: the forecast is the model's true future; the map's units are never moved by it) and the colour scale of
    // the layer shown. The choices are kept in the options (the layer and the switches; the panel's open state as the Formation Manager's).
    public sealed class WeatherViewModel : ViewModel
    {
        // The timeline's and the scale's bars (the panel's width less its margins; WeatherPanel.xaml).
        internal const float BarWidth = 300;
        private const float CellWidth = BarWidth / 25;
        // A day's name over the timeline ("Wed 15" at 11 px).
        private const float DayLabelWidth = 38;

        private readonly CampaignSim _sim;
        internal readonly WeatherTimeline Timeline = new WeatherTimeline();

        public ObservableCollection<LayerTile> Tiles { get; } = new ObservableCollection<LayerTile>();
        public ObservableCollection<LegendItem> ZoneLegend { get; } = new ObservableCollection<LegendItem>();
        public ObservableCollection<StormItem> Storms { get; } = new ObservableCollection<StormItem>();
        public ObservableCollection<TimeCell> Cells { get; } = new ObservableCollection<TimeCell>();
        public ObservableCollection<PlacedLabel> DayLabels { get; } = new ObservableCollection<PlacedLabel>();
        public ObservableCollection<PlacedLabel> HourLabels { get; } = new ObservableCollection<PlacedLabel>();
        public ObservableCollection<PlacedLabel> ScaleTicks { get; } = new ObservableCollection<PlacedLabel>();

        public ICommand PlayCommand { get; }
        public ICommand NowCommand { get; }

        // Anything the map draws changed (a layer, a switch, a storm picked, the moment shown): the map layer redraws.
        internal event Action Changed;

        internal WeatherViewModel(CampaignSim sim)
        {
            _sim = sim;
            if (!Enum.TryParse(ModOptions.Current.WeatherLayer, out WeatherLayer layer))
                layer = WeatherLayer.Wind;
            _layer = layer;
            foreach (WeatherLayer l in WeatherRamps.Layers)
            {
                WeatherScale scale = WeatherRamps.Of(l);
                WeatherLayer chosen = l;
                Tiles.Add(new LayerTile
                {
                    Layer = l, Name = scale.ShortName, Tip = scale.Tip, Preview = GradientOf(scale), Selected = l == _layer,
                    Command = Command("Weather layer", () => Layer = chosen),
                });
            }
            foreach (var (text, colour, tip) in WeatherZones.Legend)
                ZoneLegend.Add(new LegendItem { Text = text, Tip = tip, Swatch = new SolidColorBrush(ColourOf(colour)) });
            for (int i = 0; i <= WeatherTimeline.MaxHours / WeatherTimeline.StepHours; i++)
            {
                int hours = i * WeatherTimeline.StepHours;
                Cells.Add(new TimeCell { Hours = hours, Command = Command("Weather timeline", () => SetOffset(hours)) });
            }
            foreach (int h in new[] { 0, 24, 48, 72 })
            {
                float x = h / WeatherTimeline.StepHours * CellWidth;
                HourLabels.Add(new PlacedLabel
                {
                    Text = h == 0 ? "now" : $"+{h} h", Width = 44, Alignment = h == 72 ? TextAlignment.Right : h == 0 ? TextAlignment.Left : TextAlignment.Center,
                    Margin = new Thickness(h == 72 ? BarWidth - 44 : h == 0 ? 0 : x + CellWidth / 2 - 22, 0, 0, 0),
                });
            }
            PlayCommand = Command("Weather play", () =>
            {
                Timeline.TogglePlay();
                RefreshTimeline();
                Changed?.Invoke();
            });
            NowCommand = Command("Weather now", () =>
            {
                Timeline.Now();
                RefreshTimeline();
                Changed?.Invoke();
            });
            RefreshScale();
        }

        // --- What the map reads -------------------------------------------------------------------------------------------------

        private WeatherLayer _layer;
        internal WeatherLayer Layer
        {
            get => _layer;
            set
            {
                if (_layer == value)
                    return;
                _layer = value;
                ModOptions.Current.WeatherLayer = value.ToString();
                ModOptions.Current.Save();
                foreach (LayerTile tile in Tiles)
                    tile.Selected = tile.Layer == value;
                RefreshScale();
                Changed?.Invoke();
            }
        }

        private bool Change(ref bool field, bool value, string name)
        {
            if (field == value)
                return false;
            field = value;
            ModOptions.Current.Save();
            OnChanged(name);
            Changed?.Invoke();
            return true;
        }

        public bool ShowParticles { get => ModOptions.Current.WeatherParticles; set => Change(ref ModOptions.Current.WeatherParticles, value, nameof(ShowParticles)); }
        public bool ShowIsobars { get => ModOptions.Current.WeatherIsobars; set => Change(ref ModOptions.Current.WeatherIsobars, value, nameof(ShowIsobars)); }
        public bool ShowZones
        {
            get => ModOptions.Current.WeatherZones;
            set
            {
                if (Change(ref ModOptions.Current.WeatherZones, value, nameof(ShowZones)))
                    OnChanged(nameof(LegendVisibility));
            }
        }
        public bool ShowSymbols { get => ModOptions.Current.WeatherSymbols; set => Change(ref ModOptions.Current.WeatherSymbols, value, nameof(ShowSymbols)); }
        public Visibility LegendVisibility => ShowZones ? Visibility.Visible : Visibility.Collapsed;

        // The storm whose track is drawn (a card clicked, or its symbol on the map), or null.
        private string _selectedStorm;
        internal string SelectedStorm => _selectedStorm;

        internal void SelectStorm(string id)
        {
            if (id != null && id != _selectedStorm && !HasCard(id))
                return;
            _selectedStorm = id == _selectedStorm ? null : id;
            foreach (StormItem item in Storms)
                item.Selected = item.Id == _selectedStorm;
            Changed?.Invoke();
        }

        // A storm with a card now (one seen on a forecast moment that forms after now has none: no track or forecast to draw yet).
        // ((F4) Asked of the model's storms at the game's hour, not of the strip's cards: the strip is refreshed with the windows'
        // tick, after the map had redrawn the new hour's storms, so a storm formed during the game was marked "forecast, forms after now"
        // and could not be clicked until the map's next redraw (a whole game hour later at 1×, never while paused). The strip itself is
        // refreshed at once when the map asks about a storm it does not have yet.)
        internal bool HasCard(string id)
        {
            if (id == null || !Model.Storms(NowHour).Any(s => s.Id == id))
                return false;
            if (Storms.All(s => s.Id != id))
            {
                _stormsFor = default;
                RefreshStorms();
            }
            return true;
        }

        // The game's hour now (the overlay changes once a game hour) and the moment shown (now or a forecast).
        internal DateTime NowHour => WeatherTimeline.HourOf(_sim.State.Now);
        internal DateTime ShownUtc => Timeline.Shown(_sim.State.Now);
        internal WeatherModel Model => WeatherModel.For(_sim.State);

        // --- The panel ----------------------------------------------------------------------------------------------------------

        private string _timeLabel, _scaleName, _stormsHint;
        private Brush _scaleBrush;
        private bool _forecast, _playing;
        public string TimeLabel { get => _timeLabel; private set => Set(ref _timeLabel, value); }
        // Not at now: the label in the game's orange, NOW lit to return, and the note that the units stay where they are.
        public bool Forecast { get => _forecast; private set { if (Set(ref _forecast, value)) OnChanged(nameof(ForecastVisibility)); } }
        public Visibility ForecastVisibility => _forecast ? Visibility.Visible : Visibility.Collapsed;
        public bool Playing
        {
            get => _playing;
            private set
            {
                if (Set(ref _playing, value))
                {
                    OnChanged(nameof(PlayVisibility));
                    OnChanged(nameof(PauseVisibility));
                }
            }
        }
        public Visibility PlayVisibility => _playing ? Visibility.Collapsed : Visibility.Visible;
        public Visibility PauseVisibility => _playing ? Visibility.Visible : Visibility.Collapsed;
        public string ScaleName { get => _scaleName; private set => Set(ref _scaleName, value); }
        public Brush ScaleBrush { get => _scaleBrush; private set => Set(ref _scaleBrush, value); }
        public string StormsHint { get => _stormsHint; private set => Set(ref _stormsHint, value); }
        private Visibility _noStorms = Visibility.Visible;
        public Visibility NoStormsVisibility { get => _noStorms; private set => Set(ref _noStorms, value); }

        private void SetOffset(int hours)
        {
            if (Timeline.Playing)
                Timeline.TogglePlay();
            Timeline.Set(hours);
            RefreshTimeline();
            Changed?.Invoke();
        }

        // A frame's real time while playing (CampaignUI.Frame through the map layer): the panel follows each step at once.
        internal void Advance(double realSeconds)
        {
            bool was = Timeline.Playing;
            if (Timeline.Advance(realSeconds) || was != Timeline.Playing)
            {
                RefreshTimeline();
                Changed?.Invoke();
            }
        }

        // ((Rework Q4.1) Called 4 times a second, paused or not: the timeline only when the game's hour, the offset or the play state moved, the
        // storms once a game hour: nothing made on an idle tick.)
        public override void Refresh()
        {
            if (NowHour != _timelineFor || Timeline.OffsetHours != _offsetFor || Timeline.Playing != _playingFor)
                RefreshTimeline();
            RefreshStorms();
        }

        private DateTime _cellsFor, _timelineFor;
        private int _offsetFor;
        private bool _playingFor;
        // A test's counts of what an idle tick did.
        internal int TimelineBuilds, StormBuilds;

        internal void RefreshTimeline()
        {
            TimelineBuilds++;
            DateTime now = _sim.State.Now;
            _timelineFor = WeatherTimeline.HourOf(now);
            _offsetFor = Timeline.OffsetHours;
            _playingFor = Timeline.Playing;
            TimeLabel = Timeline.Label(now);
            Forecast = !Timeline.AtNow;
            Playing = Timeline.Playing;
            DateTime hour = WeatherTimeline.HourOf(now);
            IReadOnlyList<(int Hours, DateTime Utc)> cells = WeatherTimeline.Cells(now);
            for (int i = 0; i < Cells.Count && i < cells.Count; i++)
            {
                TimeCell cell = Cells[i];
                cell.Lit = cell.Hours <= Timeline.OffsetHours;
                cell.Current = cell.Hours == Timeline.OffsetHours;
                if (hour != _cellsFor)
                {
                    DateTime at = cells[i].Utc;
                    cell.Tip = cell.Hours == 0 ? $"Now: {TimeText.At(at)}" : $"Forecast +{cell.Hours} h: {TimeText.At(at)}";
                    cell.DayStart = i > 0 && at.Date != at.AddHours(-WeatherTimeline.StepHours).Date;
                }
            }
            if (hour == _cellsFor)
                return;
            _cellsFor = hour;
            // The days' names over the cells where each begins ("Wed 5"), the first day over the first cell.
            DayLabels.Clear();
            for (int i = 0; i < cells.Count; i++)
            {
                DateTime at = cells[i].Utc;
                if (i != 0 && !Cells[i].DayStart)
                    continue;
                float x = i * CellWidth + (i == 0 ? 0 : 2);
                // (No room for the first day's name when the next day begins within three cells: that one alone. A
                // day beginning too near the end for its name is left unnamed rather than named off its cell.)
                if (i == 0 && Cells.Skip(1).Take(3).Any(c => c.DayStart) || x + DayLabelWidth > BarWidth)
                    continue;
                DayLabels.Add(new PlacedLabel
                {
                    Text = at.ToString("ddd d", System.Globalization.CultureInfo.InvariantCulture), Width = DayLabelWidth, Alignment = TextAlignment.Left,
                    Margin = new Thickness(x, 0, 0, 0),
                });
            }
        }

        private DateTime _stormsFor;

        private void RefreshStorms()
        {
            DateTime hour = NowHour;
            // (Once a game hour: the model's storms are kept per moment.)
            if (hour == _stormsFor)
                return;
            _stormsFor = hour;
            StormBuilds++;
            IReadOnlyList<StormReport> reports = Model.Storms(hour);
            var cards = reports.Select(StormCard.Of).ToList();
            // Kept in place when the same storms are tracked (the strip keeps its scroll), else rebuilt.
            if (!cards.Select(c => c.Id).SequenceEqual(Storms.Select(s => s.Id)))
            {
                Storms.Clear();
                foreach (StormCard card in cards)
                {
                    string id = card.Id;
                    Storms.Add(new StormItem
                    {
                        Id = id, Badge = card.Badge, BadgeBrush = new SolidColorBrush(ColourOf(card.Colour)), Title = card.Title,
                        Command = Command("Weather storm", () => SelectStorm(id)),
                    });
                }
            }
            for (int i = 0; i < cards.Count; i++)
            {
                StormItem item = Storms[i];
                item.Category = cards[i].Category;
                item.Figures = cards[i].Figures;
                item.Moving = cards[i].Moving ?? "just formed";
                item.Selected = item.Id == _selectedStorm;
            }
            // A storm gone (dissipated, out of the theatre): its track goes with it.
            if (_selectedStorm != null && cards.All(c => c.Id != _selectedStorm))
            {
                _selectedStorm = null;
                Changed?.Invoke();
            }
            NoStormsVisibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            StormsHint = cards.Count == 0 ? "No storms tracked in the theatre now" : $"{cards.Count} tracked · click one for its track and 72 h forecast";
        }

        private void RefreshScale()
        {
            WeatherScale scale = WeatherRamps.Of(_layer);
            ScaleName = string.IsNullOrEmpty(scale.Unit) ? scale.Name.ToUpperInvariant() : $"{scale.Name.ToUpperInvariant()} ({scale.Unit})";
            ScaleBrush = GradientOf(scale);
            ScaleTicks.Clear();
            const float width = 60;
            foreach (var (value, label) in scale.Ticks)
            {
                float x = (float)(scale.Offset(value) * BarWidth), left = x - width / 2;
                // (A label at an end of the bar flush with it, not centred off it.)
                TextAlignment alignment = left < 0 ? TextAlignment.Left : left > BarWidth - width ? TextAlignment.Right : TextAlignment.Center;
                ScaleTicks.Add(new PlacedLabel
                {
                    Text = label, Width = width, Alignment = alignment,
                    Margin = new Thickness(Math.Max(0, Math.Min(BarWidth - width, left)), 0, 0, 0),
                });
            }
        }

        internal static Color ColourOf(Rgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);

        // A scale's colours left to right (the tiles' previews, the scale bar).
        private static Brush GradientOf(WeatherScale scale)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5f), EndPoint = new Point(1, 0.5f) };
            foreach (var (offset, colour) in scale.Gradient())
                brush.GradientStops.Add(new GradientStop { Color = ColourOf(colour), Offset = (float)offset });
            return brush;
        }
    }
}
