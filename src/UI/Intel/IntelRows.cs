using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Intel
{
    // ((Rework O6) The INTELLIGENCE window's inks, one kept brush each: the map's hostile red for contacts, datums and the
    // enemy's satellites (the game's own TM_HostileColor when it has one), our satellite in the light blue of the game's lane lines, the grade
    // colours (A-B green, C sand, D-F grey-red), the mod's orange for selected, the age steps (Kit/AgeBrushes).
    internal static class IntelInk
    {
        private static SolidColorBrush B(byte r, byte g, byte b, byte a = 255) => new SolidColorBrush(Color.FromArgb(a, r, g, b));

        public static readonly SolidColorBrush Hostile = HostileBrush();
        public static readonly SolidColorBrush HostileName = B(0xF0, 0x8D, 0x84);
        public static readonly SolidColorBrush Ours = B(0x7C, 0xC0, 0xFF);
        public static readonly SolidColorBrush OursName = B(0xBF, 0xE0, 0xFF);
        public static readonly SolidColorBrush Friendly = B(0x3A, 0x5C, 0xFF);
        public static readonly SolidColorBrush Orange = new SolidColorBrush(GameTheme.Orange);
        public static readonly SolidColorBrush Selected = B(0xF0, 0xA0, 0x30, 0x1A);
        public static readonly SolidColorBrush None = B(0, 0, 0, 0);
        public static readonly SolidColorBrush Warn = B(0xC0, 0x4A, 0x3C, 0x21);
        public static readonly SolidColorBrush WarnEdge = new SolidColorBrush(GameTheme.SeaPowerRed);
        public static readonly SolidColorBrush Highlight = new SolidColorBrush(GameTheme.HighlightWhite);
        public static readonly SolidColorBrush Normal = new SolidColorBrush(GameTheme.IconGrey);
        public static readonly SolidColorBrush Faint = B(0x6F, 0x74, 0x7B);
        public static readonly SolidColorBrush Dark = new SolidColorBrush(GameTheme.HeaderGrey);
        public static readonly SolidColorBrush Sand = new SolidColorBrush(GameTheme.Sand);
        public static readonly SolidColorBrush BarOff = B(0x44, 0x47, 0x4D);
        public static readonly SolidColorBrush Unverified = B(0x9A, 0x9F, 0xA6);

        // The grade chip: its fill and its ink by band (GradeBand: 0 green, 1 sand, 2 grey-red with a light ink), the shared theme's
        // (GameTheme.Grade, also the away report's).
        public static readonly SolidColorBrush[] GradeFill = GameTheme.Grade.Fill;
        public static readonly SolidColorBrush[] GradeInk = GameTheme.Grade.Ink;
        public static readonly SolidColorBrush[] GradeEdge = { B(0, 0, 0, 0), B(0, 0, 0, 0), new SolidColorBrush(GameTheme.GradeLowEdge) };

        // A satellite kind's chip (CAMERA blue, RADAR red, ELINT sand).
        public static readonly SolidColorBrush[] KindFill = { B(0x2C, 0x3A, 0x4A), B(0x4A, 0x2C, 0x2C), B(0x3E, 0x3A, 0x2A) };
        public static readonly SolidColorBrush[] KindInk = { B(0xA9, 0xD0, 0xF3), B(0xF0, 0xB0, 0xA6), B(0xE3, 0xCF, 0x9A) };

        private static SolidColorBrush HostileBrush()
        {
            try
            {
                Color c = DynamicCampaignMod.UI.Kit.GameMapColors.Hostile;
                if (c.A > 0)
                    return new SolidColorBrush(Color.FromArgb(255, c.R, c.G, c.B));
            }
            catch (System.Exception)
            {
                // (The game's colour not there yet: our own red.)
            }
            return B(0xFF, 0x4B, 0x3E);
        }

        // The NTDS hostile symbols as the campaign map draws them, on a 20 x 20 box: surface a diamond, submarine the lower half, air the upper,
        // a convoy the diamond with a bar.
        public static readonly Geometry Surface = Geometry.Parse("M 10,2 L 18,10 L 10,18 L 2,10 Z");
        public static readonly Geometry Submarine = Geometry.Parse("M 2,7 L 10,15 L 18,7");
        public static readonly Geometry Air = Geometry.Parse("M 2,13 L 10,5 L 18,13");
        public static readonly Geometry Convoy = Geometry.Parse("M 10,2 L 18,10 L 10,18 L 2,10 Z M 6,10 L 14,10");
        // A radar datum's cone (dotted to the horizon, then the wedge) and an ESM bearing (dash-dot from the ear), 34 x 20.
        public static readonly Geometry Cone = Geometry.Parse("M 1,10 L 4,10 M 7,10 L 10,10 M 12,10 L 33,3 M 12,10 L 33,17 M 33,3 Q 35,10 33,17");
        public static readonly Geometry EsmCone = Geometry.Parse("M 2,10 L 33,6 M 2,10 L 33,14 M 1,10 A 1.5,1.5 0 1 1 4,10 A 1.5,1.5 0 1 1 1,10");
        // The satellite glyph (22 x 22).
        public static readonly Geometry Satellite = Geometry.Parse("M 11,7 L 15,11 L 11,15 L 7,11 Z M 8,8 L 3,3 L 1,5 L 6,10 Z M 14,14 L 19,19 L 21,17 L 16,12 Z M 13,9 L 16,6 M 15,4 C 17,5 18,6 18,8");
        // The window's eye (the strip's Intelligence glyph).
        public static readonly Geometry Eye = Geometry.Parse("M 1,11 C 5,4 17,4 21,11 C 17,18 5,18 1,11 Z M 11,8 A 3,3 0 1 1 11,14 A 3,3 0 1 1 11,8");
        // The tree's chevron (10 x 10) and a base's square (14 x 14: a naval base's anchor, an airfield's cross).
        public static readonly Geometry Chevron = Geometry.Parse("M 3,1 L 7,5 L 3,9");
        public static readonly Geometry NavalBase = Geometry.Parse("M 1,1 L 13,1 L 13,13 L 1,13 Z M 7,3 L 7,11 M 4,9 Q 7,12 10,9");
        public static readonly Geometry Airfield = Geometry.Parse("M 1,1 L 13,1 L 13,13 L 1,13 Z M 7,3 L 7,11 M 3,7 L 11,7");

        public static Geometry Symbol(ContactKind kind, bool convoy) => kind == ContactKind.Air ? Air : kind == ContactKind.Submarine ? Submarine : convoy ? Convoy : Surface;

        public static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
    }

    // A choice of the window (a tab, a filter, a sort, a grade floor, a mode): the game's button, the one on in the mod's orange.
    public sealed class IntelChoice : Observable
    {
        private bool _on;
        private string _count;
        public string Name { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand Command { get; internal set; }
        public bool On { get => _on; internal set => Set(ref _on, value); }
        public string Count { get => _count; internal set { if (Set(ref _count, value)) OnChanged(nameof(CountVisibility)); } }
        public Visibility CountVisibility => string.IsNullOrEmpty(_count) ? Visibility.Collapsed : Visibility.Visible;
        internal string Key;
    }

    // A tick of the REPORTS tab's Show panel: a report kind, its count, ticked or not.
    public sealed class IntelTick : Observable
    {
        private bool _on = true;
        private string _count;
        internal System.Action Changed;
        internal ReportKind? Kind;
        internal bool Prisoners;
        // ((Rework P7, package U, view 1) The "Warnings" tick: the peaks' and landings' warnings, whatever their kind.)
        internal bool Warnings;
        public string Name { get; internal set; }
        public string Count { get => _count; internal set => Set(ref _count, value); }
        public bool On
        {
            get => _on;
            set
            {
                if (Set(ref _on, value))
                    Changed?.Invoke();
            }
        }
    }

    // --- CONTACTS ------------------------------------------------------------------------------------------------------------------------------

    // A firm contact's row: the builder's class row turned on the enemy (symbol, the game's profile picture, the name and what it is, the units,
    // its age step, its source, its track, the nearest group of ours, Show). The symbol, picture and name fade by its age step, as on the map; an
    // unidentified contact gets a dashed box, never a picture.
    public sealed class ContactRow : Observable
    {
        internal string Key;
        internal GeoPoint At;
        private string _label, _name, _what, _units, _seen, _sourceHead, _sourceTail, _track, _nearest, _nearestGroup;
        private Geometry _symbol;
        private TextureSource _profile;
        private Brush _seenBrush, _trackBrush, _back, _edge;
        private double _opacity = 1;
        private bool _unconfirmed, _inSight, _selected;
        private FontWeight _weight = FontWeight.Normal;

        public string Label { get => _label; internal set => Set(ref _label, value); }
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string What { get => _what; internal set => Set(ref _what, value); }
        public string Units { get => _units; internal set => Set(ref _units, value); }
        public string Seen { get => _seen; internal set => Set(ref _seen, value); }
        public Brush SeenBrush { get => _seenBrush; internal set => Set(ref _seenBrush, value); }
        public string SourceHead { get => _sourceHead; internal set => Set(ref _sourceHead, value); }
        public string SourceTail { get => _sourceTail; internal set => Set(ref _sourceTail, value); }
        public string Track { get => _track; internal set => Set(ref _track, value); }
        public Brush TrackBrush { get => _trackBrush; internal set => Set(ref _trackBrush, value); }
        public string Nearest { get => _nearest; internal set => Set(ref _nearest, value); }
        public string NearestGroup { get => _nearestGroup; internal set => Set(ref _nearestGroup, value); }
        public Geometry Symbol { get => _symbol; internal set => Set(ref _symbol, value); }
        public double Fade { get => _opacity; internal set => Set(ref _opacity, value); }
        public TextureSource Profile
        {
            get => _profile;
            internal set
            {
                if (Set(ref _profile, value))
                {
                    OnChanged(nameof(ProfileVisibility));
                    OnChanged(nameof(NoProfileVisibility));
                }
            }
        }
        public Visibility ProfileVisibility => _profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoProfileVisibility => _profile == null ? Visibility.Visible : Visibility.Collapsed;
        public bool Unconfirmed { get => _unconfirmed; internal set { if (Set(ref _unconfirmed, value)) OnChanged(nameof(UnconfirmedVisibility)); } }
        public Visibility UnconfirmedVisibility => _unconfirmed ? Visibility.Visible : Visibility.Collapsed;
        public bool InSight { get => _inSight; internal set { if (Set(ref _inSight, value)) { OnChanged(nameof(DotVisibility)); OnChanged(nameof(RingVisibility)); } } }
        public Visibility DotVisibility => _inSight ? Visibility.Collapsed : Visibility.Visible;
        public Visibility RingVisibility => _inSight ? Visibility.Visible : Visibility.Collapsed;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    Back = value ? IntelInk.Selected : IntelInk.None;
                    Edge = value ? IntelInk.Orange : IntelInk.None;
                    Weight = value ? FontWeight.Bold : FontWeight.Normal;
                }
            }
        }
        public Brush Back { get => _back ?? IntelInk.None; private set => Set(ref _back, value); }
        public Brush Edge { get => _edge ?? IntelInk.None; private set => Set(ref _edge, value); }
        public FontWeight Weight { get => _weight; private set => Set(ref _weight, value); }
        public ICommand SelectCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
    }

    // A datum's row: its cone, its id, what it is, the sensor, the bearing and the band, its age, Show.
    public sealed class DatumRow : Observable
    {
        internal string Key;
        internal GeoPoint At;
        private string _label, _name, _sensorHead, _sensorTail, _bearing, _band, _seen;
        private Geometry _glyph;
        private Brush _seenBrush;
        private double _fade = 1;
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string SensorHead { get => _sensorHead; internal set => Set(ref _sensorHead, value); }
        public string SensorTail { get => _sensorTail; internal set => Set(ref _sensorTail, value); }
        public string Bearing { get => _bearing; internal set => Set(ref _bearing, value); }
        public string Band { get => _band; internal set => Set(ref _band, value); }
        public string Seen { get => _seen; internal set => Set(ref _seen, value); }
        public Brush SeenBrush { get => _seenBrush; internal set => Set(ref _seenBrush, value); }
        public Geometry Glyph { get => _glyph; internal set => Set(ref _glyph, value); }
        public double Fade { get => _fade; internal set => Set(ref _fade, value); }
        public ICommand ShowCommand { get; internal set; }
    }

    // A ship of the selected contact: its picture, its class, its unit reference.
    public sealed class ShipRow
    {
        public TextureSource Profile { get; internal set; }
        public string Name { get; internal set; }
        public string Line { get; internal set; }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoProfileVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ReferenceVisibility { get; internal set; }
        public ICommand ReferenceCommand { get; internal set; }
    }

    // A mark on a little chart (the selected contact's, the pass tracks'): where, its ink, its text.
    public sealed class ChartMark
    {
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public string Text { get; internal set; }
        public Brush Ink { get; internal set; }
        public Geometry Shape { get; internal set; }
        public double Fade { get; internal set; } = 1;
        // ((1.0.1 sat-globe) The selected pass's name bold.)
        public FontWeight Weight { get; internal set; } = FontWeights.Normal;
    }

    // A line drawn on a little chart (a reckoning arrow, a pass's edges and centre line): its geometry in the chart's pixels, its ink and dashes.
    public sealed class ChartLine
    {
        public Geometry Data { get; internal set; }
        public Brush Ink { get; internal set; }
        public Brush Fill { get; internal set; }
        public double Thickness { get; internal set; } = 1.4;
        public string Dashes { get; internal set; }
        public double Fade { get; internal set; } = 1;
    }

    // --- REPORTS -------------------------------------------------------------------------------------------------------------------------------

    // A report's card: the NATO grade chip, the time, the kind, the source, the text (grey and italic when unverified, with its stamp and a
    // dashed edge), its area (Show) or its commander (Dossier); the day's heading above the first of each day.
    public sealed class ReportRow : Observable
    {
        internal string Key;
        internal GeoPoint? At;
        internal int PersonId;
        private bool _selected;
        private string _day;
        private bool _unread;
        internal int Id;
        // (Not yet seen: a red dot by its source.)
        public bool Unread { get => _unread; internal set { if (Set(ref _unread, value)) OnChanged(nameof(UnreadVisibility)); } }
        public Visibility UnreadVisibility => _unread ? Visibility.Visible : Visibility.Collapsed;
        public string Grade { get; internal set; }
        public Brush GradeFill { get; internal set; }
        public Brush GradeInk { get; internal set; }
        public Brush GradeEdge { get; internal set; }
        public string When { get; internal set; }
        public string KindName { get; internal set; }
        public string SourceName { get; internal set; }
        public string Text { get; internal set; }
        public Brush TextInk { get; internal set; }
        public FontStyle TextStyle { get; internal set; }
        private string _areaLabel;
        // ((Front AI FA7) A land offensive's arrow: its age and strength follow the game's hours.)
        public string AreaLabel { get => _areaLabel; internal set => Set(ref _areaLabel, value); }
        private double _arrowOpacity;
        public double ArrowOpacity { get => _arrowOpacity; internal set { if (Set(ref _arrowOpacity, value)) OnChanged(nameof(ShowVisibility)); } }
        internal bool LandPlan;
        internal string PlotKey;
        public Visibility ArrowVisibility { get; internal set; } = Visibility.Collapsed;
        public string ArrowDashes { get; internal set; }
        public string ShowLabel { get; internal set; } = "Show";
        public Visibility KindPlainVisibility { get; internal set; } = Visibility.Visible;
        public Visibility KindWarnVisibility { get; internal set; } = Visibility.Collapsed;
        public bool Unverified { get; internal set; }
        public Visibility UnverifiedVisibility => Unverified ? Visibility.Visible : Visibility.Collapsed;
        public Visibility VerifiedVisibility => Unverified ? Visibility.Collapsed : Visibility.Visible;
        public Visibility PrisonerVisibility { get; internal set; }
        // ((Rework P7, package U) A warning's red WARNING tag, before its kind's.)
        public Visibility WarningVisibility { get; internal set; } = Visibility.Collapsed;
        // ((Front AI FA7) A land offensive's only while its arrow is on the map.)
        public Visibility ShowVisibility => At.HasValue && (!LandPlan || _arrowOpacity > 0) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DossierVisibility => PersonId != 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Day { get => _day; internal set { if (Set(ref _day, value)) OnChanged(nameof(DayVisibility)); } }
        public Visibility DayVisibility => string.IsNullOrEmpty(_day) ? Visibility.Collapsed : Visibility.Visible;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    OnChanged(nameof(Back));
                    OnChanged(nameof(Mark));
                }
            }
        }
        private static readonly Brush CardBack = new SolidColorBrush(GameTheme.ContrastGrey);
        private static readonly Brush CardEdge = new SolidColorBrush(GameTheme.LinesGrey);
        private static readonly Brush DashedEdge = new SolidColorBrush(Color.FromArgb(255, 0x4A, 0x4D, 0x53));
        public Brush Back => _selected ? IntelInk.Selected : CardBack;
        public Brush Edge => Unverified ? DashedEdge : CardEdge;
        public Brush Mark => _selected ? IntelInk.Orange : IntelInk.None;
        // (An unverified grade's card dashed.)
        public string EdgeDashes => Unverified ? "4,3" : null;
        public ICommand SelectCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        public ICommand DossierCommand { get; internal set; }
    }

    // A key line: a grade and its meaning.
    public sealed class KeyLine
    {
        public string Key { get; internal set; }
        public string Text { get; internal set; }
        public Brush Fill { get; internal set; }
        public Brush Ink { get; internal set; }
        public Brush Edge { get; internal set; }
    }

    // --- SATELLITES ----------------------------------------------------------------------------------------------------------------------------

    public sealed class PassRow : Observable
    {
        internal string Key;
        internal GeoPoint Label;
        private string _in, _overNote, _over;
        private bool _selected, _warn, _next;
        public string Time { get; internal set; }
        public string Until { get; internal set; }
        // ((1.0.1 sat-globe) A later day's date ("2 Jul") on its own line under Until; empty today.)
        public string Day { get; internal set; }
        public Visibility DayVisibility => string.IsNullOrEmpty(Day) ? Visibility.Collapsed : Visibility.Visible;
        public string Name { get; internal set; }
        public Brush NameInk { get; internal set; }
        public Brush GlyphInk { get; internal set; }
        public string KindName { get; internal set; }
        public Brush KindFill { get; internal set; }
        public Brush KindInk { get; internal set; }
        public string SwathLine { get; internal set; }
        public string Overflies { get; internal set; }
        public string Sees { get; internal set; }
        public string Over { get => _over; internal set { if (Set(ref _over, value)) OnChanged(nameof(OverVisibility)); } }
        public Visibility OverVisibility => string.IsNullOrEmpty(_over) ? Visibility.Collapsed : Visibility.Visible;
        public string OverNote { get => _overNote; internal set => Set(ref _overNote, value); }
        public string In { get => _in; internal set => Set(ref _in, value); }
        public bool Warn { get => _warn; internal set { if (Set(ref _warn, value)) Restyle(); } }
        public bool Next { get => _next; internal set { if (Set(ref _next, value)) Restyle(); } }
        public bool Selected { get => _selected; internal set { if (Set(ref _selected, value)) Restyle(); } }
        public Visibility WarnVisibility => _warn ? Visibility.Visible : Visibility.Collapsed;
        public Brush Back => _selected ? IntelInk.Selected : _warn ? IntelInk.Warn : IntelInk.None;
        public Brush Edge => _selected ? IntelInk.Orange : _warn ? IntelInk.WarnEdge : IntelInk.None;
        public Brush NoteInk => _next ? IntelInk.Orange : IntelInk.Normal;

        private void Restyle()
        {
            OnChanged(nameof(Back));
            OnChanged(nameof(Edge));
            OnChanged(nameof(WarnVisibility));
            OnChanged(nameof(NoteInk));
        }

        public ICommand SelectCommand { get; internal set; }
        // (Show centres the map on the pass and puts the window away; a click on the row only selects it.)
        public ICommand ShowCommand { get; internal set; }
    }

    // A pass on the 24-hour timeline: a diamond, ours above, the enemy's below.
    public sealed class TimelineMark
    {
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public Brush Ink { get; internal set; }
        public string Tip { get; internal set; }
    }

    public sealed class TimelineTick
    {
        public double Left { get; internal set; }
        public string Text { get; internal set; }
    }

    // A pass already over and what it told.
    public sealed class RecentRow
    {
        public string Name { get; internal set; }
        public Brush NameInk { get; internal set; }
        public Brush GlyphInk { get; internal set; }
        public string KindName { get; internal set; }
        public Brush KindFill { get; internal set; }
        public Brush KindInk { get; internal set; }
        public string Ago { get; internal set; }
        public Brush AgoInk { get; internal set; }
        public string Text { get; internal set; }
    }

    // --- ORDER OF BATTLE -----------------------------------------------------------------------------------------------------------------------

    // A line of the enemy's commands: a fleet or sector (its chevron), a task force (its symbol, faded by our contact's age), or our prisoner
    // (struck through, CAPTURED), or one lost with his flagship (struck through, LOST); its commander or "commander unknown"; the traits known as sand bars of four.
    public sealed class OrbatRow : Observable
    {
        internal string Key;
        internal int PersonId;
        internal GeoPoint? At;
        internal int Lit = -1;
        private bool _selected;
        private string _name, _line;
        private double _fade = 1;
        public double Indent { get; internal set; }
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Line { get => _line; internal set => Set(ref _line, value); }
        public double Fade { get => _fade; internal set => Set(ref _fade, value); }
        public double NameSize { get; internal set; } = 13;
        public Visibility ChevronVisibility { get; internal set; }
        // ((The order of battle list's arrows work) Its arrow, a button: down while what lies under
        // it is shown, right once folded away; none on a command with nothing under it (Fold).
        private Visibility _openArrow = Visibility.Collapsed, _foldedArrow = Visibility.Collapsed;
        public Visibility OpenArrowVisibility { get => _openArrow; private set => Set(ref _openArrow, value); }
        public Visibility FoldedArrowVisibility { get => _foldedArrow; private set => Set(ref _foldedArrow, value); }
        public System.Windows.Input.ICommand FoldCommand { get; internal set; }
        internal void Fold(bool parent, bool folded)
        {
            OpenArrowVisibility = IntelInk.Shown(parent && !folded);
            FoldedArrowVisibility = IntelInk.Shown(parent && folded);
        }
        public Visibility SymbolVisibility { get; internal set; }
        // ((Rework P8, package U) A commander captured (CAPTURED) or lost with his flagship (LOST): struck through, the tag
        // in place of his bars; told when they change, as one may be lost while the window is open.)
        private Visibility _captured = Visibility.Collapsed, _lost = Visibility.Collapsed, _struck = Visibility.Collapsed, _barsShown = Visibility.Collapsed;
        public Visibility CapturedVisibility { get => _captured; internal set => Set(ref _captured, value); }
        public Visibility LostVisibility { get => _lost; internal set => Set(ref _lost, value); }
        public Visibility StruckVisibility { get => _struck; internal set => Set(ref _struck, value); }
        public Visibility BarsVisibility { get => _barsShown; internal set => Set(ref _barsShown, value); }
        private List<Brush> _bars = new List<Brush>();
        public List<Brush> Bars { get => _bars; internal set => Set(ref _bars, value); }
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    OnChanged(nameof(Back));
                    OnChanged(nameof(Ink));
                    OnChanged(nameof(LineInk));
                    OnChanged(nameof(SymbolInk));
                }
            }
        }
        public Brush Back => _selected ? IntelInk.Orange : IntelInk.None;
        public Brush Ink => _selected ? IntelInk.Dark : IntelInk.Highlight;
        public Brush LineInk => _selected ? IntelInk.Dark : IntelInk.Normal;
        public Brush SymbolInk => _selected ? IntelInk.Dark : IntelInk.Hostile;
        public ICommand SelectCommand { get; internal set; }
    }

    // An enemy base in the list (BASES · AS LAST SEEN).
    public sealed class BaseRow : Observable
    {
        internal string Key;
        private bool _selected;
        public string Name { get; internal set; }
        public string Kind { get; internal set; }
        public Geometry Glyph { get; internal set; }
        public bool Selected { get => _selected; internal set { if (Set(ref _selected, value)) { OnChanged(nameof(Back)); OnChanged(nameof(Edge)); } } }
        public Brush Back => _selected ? new SolidColorBrush(GameTheme.ButtonGrey) : IntelInk.None;
        public Brush Edge => _selected ? IntelInk.Orange : IntelInk.None;
        public ICommand SelectCommand { get; internal set; }
    }

    // One part of a base as last seen: its name, what was seen, when (its age's colour) and by what.
    public sealed class BasePartRow
    {
        public string Name { get; internal set; }
        public string Text { get; internal set; }
        public string Seen { get; internal set; }
        public Brush SeenInk { get; internal set; }
        public string Source { get; internal set; }
        public Brush TextInk { get; internal set; }
    }

    // A trait card of the dossier: its name (or "?"), its kind, what it does, its evidence with grades.
    public sealed class TraitRow
    {
        public string Name { get; internal set; }
        public string Kind { get; internal set; }
        public string Text { get; internal set; }
        public double NameSize { get; internal set; }
        public Brush NameInk { get; internal set; }
        public Brush KindInk { get; internal set; }
        public Brush Back { get; internal set; }
        public Brush EdgeInk { get; internal set; }
        public string EdgeDashes { get; internal set; }
        public List<EvidenceRow> Evidence { get; internal set; }
    }

    public sealed class EvidenceRow
    {
        public string Grade { get; internal set; }
        public Brush GradeFill { get; internal set; }
        public Brush GradeInk { get; internal set; }
        public Brush GradeEdge { get; internal set; }
        public string What { get; internal set; }
        public string When { get; internal set; }
    }

    // A label and its figure (the dossier's record against us), as the service record's pairs.
    public sealed class FigureRow
    {
        public string Label { get; internal set; }
        public string Value { get; internal set; }
    }

    // A career line: when, what, its grade, its note.
    public sealed class CareerRow
    {
        public string When { get; internal set; }
        public string What { get; internal set; }
        public Brush WhatInk { get; internal set; }
        public string Note { get; internal set; }
    }

    internal static class Grades
    {
        public static EvidenceRow Evidence(string grade, string what, string when)
        {
            int band = IntelBoard.GradeBand(grade);
            return new EvidenceRow { Grade = grade, GradeFill = IntelInk.GradeFill[band], GradeInk = IntelInk.GradeInk[band], GradeEdge = IntelInk.GradeEdge[band], What = what, When = when };
        }

        public static KeyLine Key(string grade, string text)
        {
            int band = IntelBoard.GradeBand(grade);
            return new KeyLine { Key = grade, Text = text, Fill = IntelInk.GradeFill[band], Ink = IntelInk.GradeInk[band], Edge = IntelInk.GradeEdge[band] };
        }
    }
}
