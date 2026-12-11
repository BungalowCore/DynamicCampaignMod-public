using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // (Rework N6; (rework Q1.3) a row of the Sea lanes table) One of our sea lanes: its name, its weakest
    // segment's sea and what it brings a day, its quality (a number and a bar in the lane's colour: secure, contested, interdicted), its strain,
    // what threatens it (its weakest segment's causes, the whole lines in the tooltip), its escort level as one segmented switch (None, Light,
    // Strong: each choice's tooltip what it costs and does now) and Show (the map centred on its weakest segment). Clicked, it is the selected
    // lane (the chart and segments on the right). Kept in place while listed (Core/Sim/RowSync), its texts set again only when they change.
    public sealed class SeaLaneRow : Observable
    {
        // The quality bar's width at 100 %.
        public const double BarWidth = 56;

        internal string Key;
        internal LogisticsReadout.LaneLine Line;

        private string _name, _sub, _quality, _strain, _threats, _threatsTip;
        private Brush _qualityBrush, _strainBrush;
        private double _qualityWidth;
        private bool _selected;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        // "Bungo Channel · 1,800 t a day" (where its weakest segment is, what it brings a day).
        public string Sub { get => _sub; internal set => Set(ref _sub, value); }
        public string Quality { get => _quality; internal set => Set(ref _quality, value); }
        public Brush QualityBrush { get => _qualityBrush; internal set => Set(ref _qualityBrush, value); }
        public double QualityWidth { get => _qualityWidth; internal set => Set(ref _qualityWidth, value); }
        public string Strain { get => _strain; internal set => Set(ref _strain, value); }
        public Brush StrainBrush { get => _strainBrush; internal set => Set(ref _strainBrush, value); }
        public string Threats { get => _threats; internal set => Set(ref _threats, value); }
        public string ThreatsTip { get => _threatsTip; internal set => Set(ref _threatsTip, value); }
        // Interdicted (cut): its threats in the enemy's red.
        private bool _cut;
        public bool Cut { get => _cut; internal set => Set(ref _cut, value); }
        // None, Light, Strong (Kit/StripStyles.xaml's PreviewSegmentItem): the chosen one orange, ((1.0.3, B13) a picked one in the orange outline.)
        public List<SwitchChoice> Escorts { get; internal set; }
        // ((1.0.3, B13) "Set · 2" beside the switch, only while a level other than the one in force is picked:
        // it sets and pays it (LaneAttrition.SetEscortLevel); greyed with the refusal in its tip without the points.)
        private string _setText = "", _setTip;
        private bool _setEnabled;
        private Visibility _setVisibility = Visibility.Collapsed;
        public ICommand SetCommand { get; internal set; }
        public string SetText { get => _setText; internal set => Set(ref _setText, value); }
        public string SetTip { get => _setTip; internal set => Set(ref _setTip, value); }
        public bool SetEnabled { get => _setEnabled; internal set => Set(ref _setEnabled, value); }
        public Visibility SetVisibility { get => _setVisibility; internal set => Set(ref _setVisibility, value); }
        public ICommand ShowCommand { get; internal set; }
        public ICommand SelectCommand { get; internal set; }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
    }

    // A segment of the selected lane, from its depot: the sea it is in (or the nearest base's distance), its quality in its colour.
    public sealed class LaneSegmentLine
    {
        public string Place { get; internal set; }
        public string Quality { get; internal set; }
        public Brush QualityBrush { get; internal set; }
    }

    // A part of the selected lane's chart, drawn in a 400 x 220 box (the view's Viewbox scales it to the column): a segment's track in its
    // quality's colour, or a threat's red ring round a segment its causes lower.
    public sealed class ChartPart
    {
        public Geometry Data { get; internal set; }
        public Brush Stroke { get; internal set; }
        public Brush Fill { get; internal set; }
        public double Thickness { get; internal set; }
    }

    // A label on the chart (its two ends' bases) at its place in the box.
    public sealed class ChartLabel
    {
        public string Text { get; internal set; }
        public Thickness Margin { get; internal set; }
    }

    // The selected lane on the Sea lanes tab's right: its name, its chart (built when the selection or the network changes), its segments with
    // their quality, why it is held back (what limits it and its weakest segment's causes, as kept per lane: no advice of ours), what it feeds.
    public sealed class LaneDetail : Observable
    {
        public const double ChartWidth = 400, ChartHeight = 220;

        private string _name = "", _why = "", _feeds = "";
        private bool _shown;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public ObservableCollection<ChartPart> Chart { get; } = new ObservableCollection<ChartPart>();
        public ObservableCollection<ChartLabel> Labels { get; } = new ObservableCollection<ChartLabel>();
        public ObservableCollection<LaneSegmentLine> Segments { get; } = new ObservableCollection<LaneSegmentLine>();
        public string Why { get => _why; internal set => Set(ref _why, value); }
        public string Feeds { get => _feeds; internal set => Set(ref _feeds, value); }
        public double Width => ChartWidth;
        public double Height => ChartHeight;
        internal bool Shown
        {
            get => _shown;
            set
            {
                if (Set(ref _shown, value))
                {
                    OnChanged(nameof(Visibility));
                    OnChanged(nameof(NoneVisibility));
                }
            }
        }
        public Visibility Visibility => _shown ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoneVisibility => _shown ? Visibility.Collapsed : Visibility.Visible;
    }
}
