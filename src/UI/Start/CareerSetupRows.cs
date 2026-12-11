using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using DelegateCommand = SeaPower.DelegateCommand;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework M1g-1: "vanilla++") The Career setup screen's inks for what its rows draw in code: the game's palette (the greys,
    // its sand emphasis, green, blue: Kit/GameTheme, the game's own brush where its theme has the key) and the mod's orange for the chosen row;
    // the game's red is left to the hover, drawn by the XAML's triggers.
    internal static class SetupInk
    {
        private static SolidColorBrush B(Color c, byte a = 255) => new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));

        public static readonly Brush Orange = B(GameTheme.Orange), Sand = B(GameTheme.Sand), Green = B(GameTheme.Green), Blue = B(GameTheme.Blue),
            Red = B(GameTheme.SeaPowerRed), Text = B(GameTheme.HighlightWhite), Muted = B(GameTheme.IconGrey), Dim = B(Color.FromArgb(255, 0x6f, 0x74, 0x7b)),
            Line = B(GameTheme.LinesGrey), Button = B(GameTheme.ButtonGrey), Panel = B(GameTheme.ContrastGrey), Header = B(GameTheme.HeaderGrey),
            White = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)), Clear = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            // ((Custom weapons) The warning colour, the strip windows' Brush.Strained: a ship with no weapons.)
            Strained = new SolidColorBrush(Color.FromArgb(255, 0xD8, 0xA0, 0x3A));
    }

    // ((Rework M1d; M1f-2) One portrait of the picker: a mod portrait or one of the player's own pictures; no picture, an
    // empty dark frame, NO PHOTO. ((Rework M1g-1)A tile of the game's look: a 1 px LinesGrey frame, 2 px orange when chosen, its
    // label on a dark strip, orange when chosen.) Also the portrait of the citation, the Career panel and the top bar.
    public sealed class PortraitTile : Observable
    {
        internal string Key;
        private TextureSource _picture;
        private string _tip, _label;
        public TextureSource Picture
        {
            get => _picture;
            internal set
            {
                if (Set(ref _picture, value))
                {
                    OnChanged(nameof(NoPhotoVisibility));
                    OnChanged(nameof(PictureVisibility));
                }
            }
        }
        public Visibility NoPhotoVisibility => Picture == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PictureVisibility => Picture != null ? Visibility.Visible : Visibility.Collapsed;
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public ICommand Command { get; internal set; }
        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    OnChanged(nameof(Edge));
                    OnChanged(nameof(EdgeThickness));
                    OnChanged(nameof(LabelInk));
                }
            }
        }
        public Brush Edge => Selected ? SetupInk.Orange : PlainEdge;
        public Thickness EdgeThickness => new Thickness(Selected ? 2 : 1);
        public Brush LabelInk => Selected ? SetupInk.Orange : SetupInk.Muted;
        internal static readonly Brush PlainEdge = SetupInk.Line;
    }

    // ((Rework M1g-1:the left column's steps as the game's campaign list rows) One step: its number, name and line; the current one
    // filled orange with the game's dark ink, a done one's number green and ticked, each clickable.
    public sealed class StepTab : Observable
    {
        internal int Index;
        public string Number { get; internal set; }
        public string Name { get; internal set; }
        public string Sub { get; internal set; }
        public ICommand Command { get; internal set; }
        private int _state;
        // (-1 done, 0 current, 1 to come.)
        internal int State
        {
            get => _state;
            set
            {
                if (Set(ref _state, value))
                    foreach (string p in new[] { nameof(Fill), nameof(NumberInk), nameof(NameInk), nameof(SubInk), nameof(NameWeight), nameof(DoneVisibility), nameof(DoneInk), nameof(CrumbInk) })
                        OnChanged(p);
            }
        }
        public Brush Fill => _state == 0 ? SetupInk.Orange : SetupInk.Clear;
        public Brush NumberInk => _state == 0 ? SetupInk.Header : _state < 0 ? SetupInk.Green : SetupInk.Muted;
        public Brush NameInk => _state == 0 ? SetupInk.Header : SetupInk.Text;
        public Brush SubInk => _state == 0 ? SetupInk.Header : SetupInk.Muted;
        public FontWeight NameWeight => _state == 0 ? FontWeights.Bold : FontWeights.Normal;
        public Visibility DoneVisibility => _state < 0 ? Visibility.Visible : Visibility.Collapsed;
        public Brush DoneInk => SetupInk.Green;
        // (The builder window's title strip: "01 Officer ✓ · 02 Orders ✓ · 03 Force", done green, the current one orange.)
        public Brush CrumbInk => _state == 0 ? SetupInk.Orange : _state < 0 ? SetupInk.Green : SetupInk.Muted;
    }

    // A tile of the game's nation-tile look (its campaign setup's 225 x 132 nation buttons): a branch with its insignia, its crew bonus and what
    // it suits; or a navy with its flag. ButtonGrey, a 1 px frame; chosen: a 2 px orange frame and its name orange and bold.
    public sealed class BranchCard : Observable
    {
        internal string Id;
        public string Name { get; internal set; }
        public string Effect { get; internal set; }
        public string Tip { get; internal set; }
        public Geometry InsigniaFill { get; internal set; }
        public Geometry InsigniaStroke { get; internal set; }
        public ICommand Command { get; internal set; }
        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                    foreach (string p in new[] { nameof(Edge), nameof(EdgeThickness), nameof(NameInk), nameof(NameWeight) })
                        OnChanged(p);
            }
        }
        public Brush Edge => Selected ? SetupInk.Orange : SetupInk.Line;
        public Thickness EdgeThickness => new Thickness(Selected ? 2 : 1);
        public Brush NameInk => Selected ? SetupInk.Orange : SetupInk.Text;
        public FontWeight NameWeight => Selected ? FontWeights.Bold : FontWeights.Normal;
    }

    public sealed class NavyTile : Observable
    {
        internal string Id;
        public string Name { get; internal set; }
        public TextureSource Flag { get; internal set; }
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Tip { get; internal set; }
        public ICommand Command { get; internal set; }
        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                    foreach (string p in new[] { nameof(Edge), nameof(EdgeThickness), nameof(NameInk), nameof(NameWeight) })
                        OnChanged(p);
            }
        }
        public Brush Edge => Selected ? SetupInk.Orange : SetupInk.Line;
        public Thickness EdgeThickness => new Thickness(Selected ? 2 : 1);
        public Brush NameInk => Selected ? SetupInk.Orange : SetupInk.Text;
        public FontWeight NameWeight => Selected ? FontWeights.Bold : FontWeights.Normal;
    }

    // ((Rework M1g-1:the game's tree rows, its TreeView chevron) A folding group of rows: the Character lists' groups (Command,
    // Temper...), the starts by kind, the catalogue's types (Cruisers, Destroyers...). The chevron points right folded, down unfolded.
    public sealed class FoldGroup<T> : Observable
    {
        public string Name { get; internal set; }
        public string Count { get; internal set; }
        public List<T> Items { get; internal set; } = new List<T>();
        public ICommand ToggleCommand { get; internal set; }
        private bool _expanded = true;
        public bool Expanded
        {
            get => _expanded;
            internal set
            {
                if (Set(ref _expanded, value))
                {
                    OnChanged(nameof(ItemsVisibility));
                    OnChanged(nameof(ArrowAngle));
                    OnChanged(nameof(ArrowInk));
                }
            }
        }
        public Visibility ItemsVisibility => _expanded ? Visibility.Visible : Visibility.Collapsed;
        public double ArrowAngle => _expanded ? 90 : 0;
        public Brush ArrowInk => _expanded ? SetupInk.Text : SetupInk.Muted;
        public float Opacity { get; internal set; } = 1f;

        internal FoldGroup()
        {
            ToggleCommand = new DelegateCommand(_ => Expanded = !Expanded);
        }
    }

    // One row of a folding list: a trait (its name and short tag) or a start (its stars, name and line); chosen: the row filled orange, its ink
    // the game's dark grey and bold (the mod's orange for selected).
    public sealed class PickRow : Observable
    {
        internal string Id;
        public string Name { get; internal set; }
        public string Tag { get; internal set; }
        public string Sub { get; internal set; }
        public Visibility SubVisibility => string.IsNullOrEmpty(Sub) ? Visibility.Collapsed : Visibility.Visible;
        private string _tip;
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        // (A flaw the chosen strength excludes: greyed, saying why.)
        private bool _enabled = true;
        public bool Enabled { get => _enabled; internal set => Set(ref _enabled, value); }
        public ICommand Command { get; internal set; }
        // A start's difficulty: the game's stars, StarsMost of them, the earned ones sand.
        internal int StarCount;
        public List<Brush> Stars => StarBrushes(StarCount, _selected);
        public Visibility StarsVisibility => StarCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                    foreach (string p in new[] { nameof(Fill), nameof(NameInk), nameof(SubInk), nameof(TagInk), nameof(NameWeight), nameof(Stars) })
                        OnChanged(p);
            }
        }
        public Brush Fill => Selected ? SetupInk.Orange : SetupInk.Clear;
        public Brush NameInk => Selected ? SetupInk.Header : SetupInk.Text;
        public Brush SubInk => Selected ? SetupInk.Header : SetupInk.Muted;
        public Brush TagInk => Selected ? SetupInk.Header : SetupInk.Dim;
        public FontWeight NameWeight => Selected ? FontWeights.Bold : FontWeights.Normal;

        // (The game's stars: earned sand on a plain row, the game's dark grey on the chosen orange one; the rest LinesGrey.)
        internal static List<Brush> StarBrushes(int stars, bool onOrange)
        {
            var list = new List<Brush>();
            for (int i = 0; i < Core.Sim.CareerRecord.StarsMost; i++)
                list.Add(i < stars ? (onOrange ? SetupInk.Header : SetupInk.Sand) : (onOrange ? new SolidColorBrush(Color.FromArgb(110, 0x1e, 0x1f, 0x22)) : SetupInk.Line));
            return list;
        }
    }

    // ((Rework M1d; M1g-1) One start on the chart: its shape by kind (a circle a task force, a triangle a submarine start, a square
    // an air base); the chosen one orange, ringed and named, the others grey.
    public sealed class StartPin : Observable
    {
        internal string Id;
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public Geometry Shape { get; internal set; }
        public string Name { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand Command { get; internal set; }
        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    OnChanged(nameof(RingVisibility));
                    OnChanged(nameof(Fill));
                }
            }
        }
        public Visibility RingVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;
        public Brush Fill => Selected ? SetupInk.Orange : SetupInk.Muted;
    }

    // ((The fog rule: areas only) A rough area enemy groups are reported in near the chosen start
    // (Core/Sim/CareerBrief.Area): a hatched red zone, labelled only by kind ("surface group", "submarines"), no name, not centred on any group.
    public sealed class EnemyArea
    {
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public double Size { get; internal set; }
        public string Kind { get; internal set; }
    }

    // ((Rework M1g-1)A base of his side on the chart: a small blue square, named.
    public sealed class ChartBase
    {
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public string Name { get; internal set; }
    }

    // One label and value: the briefing's intel, the unit details' facts.
    public sealed class FactCell
    {
        public string Label { get; internal set; }
        public string Value { get; internal set; }
        public Brush Ink { get; internal set; } = SetupInk.Text;
    }

    // ((Rework M1g-1:the game's task force builder, its class rows) One class (or aircraft type) of the catalogue: [Add], its flag,
    // the class bold, the helipad and flight deck badges, the game's profile picture 96 x 38, its year, its prices. Chosen: a 2 px orange frame.
    // ((The class list's version rows and Unit details' Fit box were the same choice twice: the version rows removed) A class is one row, for every kind of start:
    // no versions under it, no chevron; its Add takes her in her fit of the year, as the fit of the year's version's Add did; another fit is
    // chosen in Unit details only.)
    public sealed class ClassRow : Observable
    {
        internal string Unit;
        internal int Price;
        internal string Category;
        internal bool Submarine;
        public string Name { get; internal set; }
        internal string DisplayName;
        internal string Abbr;
        public TextureSource Flag { get; internal set; }
        public TextureSource Profile { get; internal set; }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlaceholderVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
        public string Placeholder { get; internal set; }
        public string PriceText { get; internal set; }
        // ((Custom weapons) Under the list's header Class / Year / Empty / Standard: the year in a column of its
        // own; a class with pools EMPTY in sand and bold, then the standard price plain; a class without pools, an aircraft type: the price as
        // before under Standard (Price), EMPTY blank. The profile's column follows the screen's narrow rule (CareerSetupViewModel.ClassProfileWidth).)
        public string Year { get; internal set; } = "";
        private GridLength _profileWidth = new GridLength(96);
        public GridLength ProfileWidth { get => _profileWidth; internal set => Set(ref _profileWidth, value); }
        // ((Class and year only) EMPTY and STANDARD's columns, 44 and 64 wide; none in a submarine
        // start, where the year ends the row (CareerSetupViewModel.EmptyColumnWidth, PriceColumnWidth).)
        public GridLength EmptyColumnWidth { get; internal set; } = new GridLength(44);
        public GridLength PriceColumnWidth { get; internal set; } = new GridLength(64);
        public string EmptyText { get; internal set; } = "";
        internal bool TwoPrices => EmptyText.Length > 0;
        public Brush PriceInk => TwoPrices ? SetupInk.Muted : SetupInk.Text;
        public FontWeight PriceWeight => TwoPrices ? FontWeights.Normal : FontWeights.Bold;
        public Visibility HelipadVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility DeckVisibility { get; internal set; } = Visibility.Collapsed;
        public ICommand AddCommand { get; internal set; }
        public ICommand SelectCommand { get; internal set; }
        private bool _canAdd = true, _selected;
        private string _addTip;
        public bool CanAdd
        {
            get => _canAdd;
            internal set
            {
                if (Set(ref _canAdd, value))
                    OnChanged(nameof(RowOpacity));
            }
        }
        public float RowOpacity => _canAdd ? 1f : 0.5f;
        public string AddTip { get => _addTip; internal set => Set(ref _addTip, value); }
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    OnChanged(nameof(Edge));
                    OnChanged(nameof(NameInk));
                }
            }
        }
        public Brush Edge => Selected ? SetupInk.Orange : SetupInk.Clear;
        public Brush NameInk => Selected ? SetupInk.Text : SetupInk.Muted;
    }

    // One loadout in the unit details: its name, its main weapons, its year and price; the class's fit of the year framed orange, a fit of a
    // later year greyed.
    // ((Custom weapons, Career fit choice) A ship's fit is a choice: the round mark (drawn, never a glyph) and the
    // orange edge on the one picked, its name bold and white; "fit of the year" beside that one's name; the weapons under the name; one not open greyed
    // with why in the year's place ("from 1986", "at Captain"). An aircraft's loadouts (Mark false) are read only, as before.)
    public sealed class LoadoutRow
    {
        public string Name { get; internal set; }
        public string Tag { get; internal set; } = "";
        public string Weapons { get; internal set; }
        public string Year { get; internal set; }
        public string PriceText { get; internal set; }
        public bool On { get; internal set; }
        public bool Unlocked { get; internal set; } = true;
        public bool Mark { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand ChooseCommand { get; internal set; }
        public Brush Edge => On && Mark ? SetupInk.Orange : SetupInk.Clear;
        public FontWeight Weight => On ? FontWeights.Bold : FontWeights.Normal;
        // (The name's and price's ink is the XAML's FitInk: the game's highlight, white on the one picked.) A ship's fit row FitRowHeight high, so
        // the list (CareerSetupViewModel.LoadoutsMaxHeight) shows whole rows; an aircraft's loadout its one-line row of before (AirVisibility).
        public const double FitRowHeight = 44;
        public double RowHeight => FitRowHeight;
        public Visibility AirVisibility => Mark ? Visibility.Collapsed : Visibility.Visible;
        public float Opacity => Unlocked ? 1f : 0.5f;
        public Visibility MarkVisibility => Mark ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DotVisibility => On && Mark ? Visibility.Visible : Visibility.Hidden;
        public Visibility TagVisibility => Tag.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // One tab of the game's tab strip: the roster's Ships / Submarines / Aircraft; the chosen one orange with the game's dark ink.
    public sealed class TabRow : Observable
    {
        internal string Id;
        public string Name { get; internal set; }
        public ICommand Command { get; internal set; }
        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                    foreach (string p in new[] { nameof(Fill), nameof(Ink), nameof(Weight) })
                        OnChanged(p);
            }
        }
        public Brush Fill => Selected ? SetupInk.Orange : SetupInk.Button;
        public Brush Ink => Selected ? SetupInk.Header : SetupInk.Muted;
        public FontWeight Weight => Selected ? FontWeights.Bold : FontWeights.Normal;
    }

    // ((Rework M1g-1:the builder's Current task force) One row: its flag, name and line, its price, the FLAG tag on the flagship (a
    // task force's first ship), and remove; an embarked aircraft's row under its ship, indented, free.
    public sealed class CartRow
    {
        public TextureSource Flag { get; internal set; }
        public Visibility FlagImageVisibility => Flag != null ? Visibility.Visible : Visibility.Hidden;
        public string Name { get; internal set; }
        public string Note { get; internal set; }
        public string PriceText { get; internal set; }
        public Visibility FlagshipVisibility { get; internal set; } = Visibility.Collapsed;
        public Brush Fill { get; internal set; } = SetupInk.Clear;
        public Thickness Indent { get; internal set; } = new Thickness(0);
        public ICommand RemoveCommand { get; internal set; }
        public Visibility RemoveVisibility => RemoveCommand != null ? Visibility.Visible : Visibility.Hidden;
        // ((Custom weapons) Under her price: "hull 86 · weapons 56 of 86", "none" in the warning colour (CareerWeapons.Split); nothing
        // for a ship without pools, an aircraft or a squadron.)
        public string SplitHead { get; internal set; } = "";
        public string SplitTail { get; internal set; } = "";
        public Brush SplitInk { get; internal set; } = SetupInk.Muted;
        public Visibility SplitVisibility => SplitHead.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((M1g-1: the game's flat bars) One area of the group's balance: AAW, ASW, Surface; three segments, filled as
    // Core/Sim/CareerForce.Balance rates the group, and the word for it.
    public sealed class BalanceRow
    {
        public string Label { get; internal set; }
        public List<Brush> Dots { get; internal set; } = new List<Brush>();
        public string Word { get; internal set; }
        public string Tip { get; internal set; }
    }
}
