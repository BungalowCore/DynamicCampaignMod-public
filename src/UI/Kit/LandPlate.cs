using System;
using DynamicCampaignMod.Core.Sim;
using Noesis;
using Color = Noesis.Color;

namespace DynamicCampaignMod.UI.Kit
{
    // (Land unit plates) What a plate shows: whose, its echelon mark, its count (ours the formations in it, the enemy's a size
    // band; cut off, the hours), its type (CorpsLook's symbols), our organisation and strength (% of full; below 0: no bars), the name (army and
    // front plates only), the enemy's seen by recon only (a dashed diamond), cut off (every member: grey, dashed), selected (the ring).
    // ((Land unit plates, part 2) And its states: moving (a white chevron at its right end), attacking (a solid white
    // triangle on the edge towards the enemy: Attack +1 right, -1 left), withdrawing (a hollow triangle on its left, the rear), under attack
    // (a 2 px amber strip along the frame's top), low supply (the count in amber, a 4 px amber dot over the count box), in reserve (the frame
    // #5FA8C0). Ours only; the enemy's plates carry only what the old map showed of him (cut off).)
    // (Small: the SMALL size (Core/Sim/Fronts/PlateSizes); ShowCount: ours with two formations or more
    // (a lone division or brigade is its frame, mark and bars only); a name only where the layout found its line clear.)
    internal struct PlateLook
    {
        public bool Ours, Small, ShowCount, Spotted, Selected;
        public string Mark, Count, Name, Type;
        public double Organisation, Strength;
        public int CutOffHours;
        public bool Moving, Withdrawing, UnderAttack, LowSupply, Reserve;
        public int Attack;
    }

    // (Land unit plates; the Hearts of Iron IV feel and look for the divisions) One plate on the map, the one drawing
    // for every level from one division to a whole front, at 1:1 screen pixels and never scaled with the zoom: ours 40 x 30 (48 for a named army
    // plate), the mark 8 px over the frame, the dark count box (x 0-12) and the APP-6 rectangle (#80E0FF, black frame) side by side 14 px high
    // from y 10, then (two bars: organisation in green over strength) the organisation bar (y 25-27,
    // CorpsLook.Good) and the strength bar (y 28-30, light grey from 70 %, amber from 45 %, else red: the card's thresholds). The enemy's: the
    // count box 18 wide with its size band, the APP-6 diamond (18 x 18, #FF8080) beside it, hanging 2 px over and under, no bars. The type's
    // symbol fills the whole frame (the saltire corner to corner).
    // A named plate's name under it, 9 px medium caps. ONE element on the map (its Root: a fixed-size Grid), placed by the caller centred on
    // its point, the 30 px box's middle there (the layout's box: Core/Sim/Fronts/PlateClusters).
    // ((Plates neither too wide nor stretched, the enemy's large enough, NATO symbols) Every size
    // from Core/Sim/Fronts/PlateSizes, COMPACT or SMALL by the settled zoom: ours a 3:2 frame (24 x 16 or 18 x 12), its count box only for two
    // formations or more or cut off, the mark over it, two bars under it; the enemy's NATO diamond 22 or 17 across, his band in a box left of
    // it, vertically centred on it. The plate's point is its middle (lift: half its height). Every state mark placed from these sizes.)
    internal sealed class LandPlate
    {
        // The symbol drawn from path data already scaled to the frame
        // (CorpsLook.SymbolSized, DiamondSymbol: the plate's drawings, the stroke at its width); false (and, logged once, after any failure to
        // make one): the shared symbol with the Path's Stretch.Fill (the saltire the same, the armour track alone stretched to the whole frame).
        internal const bool SymbolPreScaled = true;

        private static readonly SolidColorBrush White = Solid(0xFF, 0xFF, 0xFF), Black = Solid(0, 0, 0), CountBack = Solid(0x15, 0x17, 0x1A),
            Track = Solid(0x2A, 0x2E, 0x33), Light = Solid(0xD8, 0xDE, 0xE2), Amber = Solid(0xF0, 0xA0, 0x30), Red = Solid(0xE0, 0x58, 0x4F),
            CutInk = Solid(0xF5, 0xD3, 0x4A), Clear = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), ReserveFill = Solid(0x5F, 0xA8, 0xC0);
        private static Geometry _chevronGeometry, _triangleGeometry;

        public readonly Grid Root;
        // (The caller's: what the plate stands for.)
        public object Tag;
        private readonly TextBlock _mark, _count, _name;
        private readonly Border _countBox, _ring, _orgFill, _strFill;
        private readonly Grid _orgTrack, _strTrack;
        private readonly Rectangle _frame;
        private readonly Path _symbol, _diamond, _diamondSymbol;
        // ((Part 2) The states' parts: the chevron (its dark halo and white stroke), the triangle, the strip, the dot.)
        private readonly Path _chevronHalo, _chevron, _triangle;
        private readonly Border _strip;
        private readonly Ellipse _dot;
        private readonly RotateTransform _triangleTurn = new RotateTransform { Angle = 0 };
        private string _shape;
        private double _width, _lift;
        private bool _animated;

        private static SolidColorBrush Solid(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));

        private static T Placed<T>(T element) where T : FrameworkElement
        {
            element.HorizontalAlignment = HorizontalAlignment.Left;
            element.VerticalAlignment = VerticalAlignment.Top;
            element.IsHitTestVisible = false;
            return element;
        }

        public LandPlate()
        {
            // (The ring and the mark stretched over margins reaching past the plate, never an explicit size: a child
            // larger than its slot in the fixed-size Root is cut by the layout clip.)
            _ring = Placed(new Border { BorderBrush = Amber, BorderThickness = new Thickness(1.5f), Visibility = Visibility.Collapsed });
            _ring.HorizontalAlignment = HorizontalAlignment.Stretch;
            _ring.VerticalAlignment = VerticalAlignment.Stretch;
            _mark = Placed(new TextBlock
            {
                FontSize = 8, FontWeight = FontWeight.Bold, Foreground = White, Stroke = Black, StrokeThickness = 2, CharacterSpacing = 100,
                TextAlignment = TextAlignment.Center, Height = 10,
            });
            _mark.HorizontalAlignment = HorizontalAlignment.Stretch;
            _count = new TextBlock { FontWeight = FontWeight.Bold, Foreground = White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _countBox = Placed(new Border { Background = CountBack, BorderBrush = Black, BorderThickness = new Thickness(1), Height = 14, Child = _count, Margin = new Thickness(0, 10, 0, 0) });
            _frame = Placed(new Rectangle { Stroke = Black, StrokeThickness = 1, Height = 14 });
            _symbol = Placed(new Path { Stroke = Black, StrokeThickness = 1.1f, Stretch = Stretch.None, Height = 12 });
            _diamond = Placed(new Path { Fill = CorpsLook.HostileFill, Stroke = Black, StrokeThickness = 1, Stretch = Stretch.None, Width = 18, Height = 18 });
            _diamondSymbol = Placed(new Path { Stroke = Black, StrokeThickness = 1.1f, Stretch = Stretch.None, Width = 18, Height = 18 });
            _orgFill = Placed(new Border { Background = CorpsLook.Good, Height = 2 });
            _strFill = Placed(new Border { Height = 2 });
            _orgTrack = Placed(new Grid { Background = Track, Height = 2, Margin = new Thickness(0, 25, 0, 0) });
            _orgTrack.Children.Add(_orgFill);
            _strTrack = Placed(new Grid { Background = Track, Height = 2, Margin = new Thickness(0, 28, 0, 0) });
            _strTrack.Children.Add(_strFill);
            // (Centred under the plate, its slot wider than the plate so a long name is never clipped.)
            _name = new TextBlock
            {
                FontSize = 9, FontWeight = FontWeight.Medium, CharacterSpacing = 25, Foreground = White, Stroke = Black, StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, TextAlignment = TextAlignment.Center, IsHitTestVisible = false,
            };
            // ((Part 2) The state marks: the chevron 6 x 8 at x w+2, y 13 (a 3 px dark stroke under a 1.5 px white one);
            // the triangle 6 x 8 at y 13, right of the plate (x w+1) or left of it (x -7, turned half round); the strip 2 px over the frame's
            // inside top; the dot 4 px at (4, 3) with a black edge. Those beyond the plate stand in slots stretched past it by negative margins
            // (a child beyond its slot in the fixed-size Root would be clipped).)
            _chevronGeometry ??= Geometry.Parse("M 0.8 0.8 L 5 4 L 0.8 7.2");
            _triangleGeometry ??= Geometry.Parse("M 0.5 0.5 L 5.5 4 L 0.5 7.5 Z");
            _chevronHalo = Placed(new Path { Data = _chevronGeometry, Stroke = Black, StrokeThickness = 3, Stretch = Stretch.None, Width = 6, Height = 8, Visibility = Visibility.Collapsed });
            _chevron = Placed(new Path { Data = _chevronGeometry, Stroke = White, StrokeThickness = 1.5f, Stretch = Stretch.None, Width = 6, Height = 8, Visibility = Visibility.Collapsed });
            _triangle = Placed(new Path
            {
                Data = _triangleGeometry, Stroke = Black, StrokeThickness = 0.9f, Stretch = Stretch.None, Width = 6, Height = 8, Visibility = Visibility.Collapsed,
                RenderTransformOrigin = new Point(0.5f, 0.5f), RenderTransform = _triangleTurn,
            });
            _strip = Placed(new Border { Background = Amber, Height = 2, Visibility = Visibility.Collapsed });
            _dot = Placed(new Ellipse { Fill = Amber, Stroke = Black, StrokeThickness = 1, Width = 6, Height = 6, Margin = new Thickness(3, 2, 0, 0), Visibility = Visibility.Collapsed });
            // (Its point the plate's middle: half its height over it (Show sets the lift), the width centred: MapPanel places a child by its
            // alignment.)
            Root = new Grid
            {
                Background = Clear, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform { Y = -16 },
            };
            foreach (UIElement part in new UIElement[] { _ring, _mark, _countBox, _frame, _symbol, _strip, _diamond, _diamondSymbol, _orgTrack, _strTrack, _name, _dot, _chevronHalo, _chevron, _triangle })
                Root.Children.Add(part);
        }

        // The plate as `look` says, its shape (sizes, symbol) set again only when its side, width, cut-off state, type or name changes.
        public void Show(in PlateLook look)
        {
            bool ours = look.Ours, cut = look.CutOffHours >= 0, small = look.Small, named = !string.IsNullOrEmpty(look.Name);
            // (Ours: the count box only for two formations or more, or the cut-off hours; the enemy's band always.)
            bool count = !ours || look.ShowCount || cut;
            var (w, h) = PlateSizes.Plate(ours, small, count, cut);
            double top = PlateSizes.BodyTop(small), fw = PlateSizes.Frame(small), fh = PlateSizes.FrameHeight(small), bar = PlateSizes.Bar(small);
            double cw = ours ? (count ? PlateSizes.CountWidth(small, cut) : 0) : PlateSizes.BandWidth(small), d = PlateSizes.Diamond(small);
            string type = look.Type, shape = $"{ours}|{small}|{count}|{cut}|{type}|{named}";
            if (shape != _shape)
            {
                _shape = shape;
                (_width, _lift) = (w, h / 2);
                Root.Width = (float)w;
                // (A named plate taller by its name's line and a pixel or two for its stroke; its point stays at the plate's middle.)
                double height = named ? h + PlateSizes.NameGap + PlateSizes.NameHeight + 2 : h;
                Root.Height = (float)height;
                ((TranslateTransform)Root.RenderTransform).Y = -(float)_lift;
                // (The ring 3 px outside the plate's body and bars, stretched, never clipped.)
                _ring.Margin = new Thickness(-3, (float)top - 3, -3, (float)(height - h - 3));
                // (The mark centred over the frame or the diamond, 10 px of slack each side so "XXXX" is never cut.)
                _mark.FontSize = small ? 7 : 8;
                _mark.Height = (float)PlateSizes.MarkHeight(small);
                _mark.Margin = new Thickness((float)(ours ? cw : cw + 1) - 10, 0, -10, 0);
                _countBox.Visibility = count ? Visibility.Visible : Visibility.Collapsed;
                _countBox.Width = (float)cw;
                _countBox.Height = (float)(ours ? fh : PlateSizes.BandHeight(small));
                _countBox.Margin = new Thickness(0, (float)(ours ? top : top + (d - PlateSizes.BandHeight(small)) / 2), 0, 0);
                Visibility frame = ours ? Visibility.Visible : Visibility.Collapsed, diamond = ours ? Visibility.Collapsed : Visibility.Visible;
                _frame.Visibility = _symbol.Visibility = _orgTrack.Visibility = _strTrack.Visibility = frame;
                _diamond.Visibility = _diamondSymbol.Visibility = diamond;
                // (The states' marks from these sizes: the chevron and the triangle at the frame's middle height, the dot over the count box (or
                // the frame's left), the strip along the frame's inside top.)
                float markY = (float)(top + (ours ? fh : d) / 2 - 4);
                _chevronHalo.Margin = _chevron.Margin = new Thickness((float)w + 2, markY, -10, 0);
                double dot = small ? 5 : 6;
                _dot.Width = _dot.Height = (float)dot;
                _dot.Margin = new Thickness((float)(count ? Math.Max(0, cw / 2 - dot / 2) : 1), (float)Math.Max(0, top - dot), 0, 0);
                if (ours)
                {
                    _frame.Width = (float)fw;
                    _frame.Height = (float)fh;
                    _frame.Margin = new Thickness((float)cw, (float)top, 0, 0);
                    _frame.StrokeDashArray = cut ? "3,2" : null;
                    _strip.Width = (float)(fw - 2);
                    _strip.Height = (float)(small ? 1.5 : 2);
                    _strip.Margin = new Thickness((float)cw + 1, (float)top + 1, 0, 0);
                    _symbol.Width = (float)(fw - 2);
                    _symbol.Height = (float)(fh - 2);
                    _symbol.Margin = new Thickness((float)cw + 1, (float)top + 1, 0, 0);
                    Symbol(_symbol, () => CorpsLook.SymbolSized(type, fw - 2, fh - 2), type);
                    _orgTrack.Width = _strTrack.Width = (float)w;
                    _orgTrack.Height = _strTrack.Height = _orgFill.Height = _strFill.Height = (float)bar;
                    _orgTrack.Margin = new Thickness(0, (float)(top + fh + 1), 0, 0);
                    _strTrack.Margin = new Thickness(0, (float)(top + fh + 1 + bar + 1), 0, 0);
                }
                else
                {
                    _diamond.Width = _diamond.Height = _diamondSymbol.Width = _diamondSymbol.Height = (float)d;
                    _diamond.Data = CorpsLook.DiamondFrame(d);
                    _diamond.Margin = _diamondSymbol.Margin = new Thickness((float)cw + 1, (float)top, 0, 0);
                    Symbol(_diamondSymbol, () => CorpsLook.DiamondSymbol(type, d), type, diamond: true);
                }
                _name.FontSize = small ? 8 : 9;
                _name.Visibility = named ? Visibility.Visible : Visibility.Collapsed;
                _name.Margin = new Thickness(-80, (float)(h + PlateSizes.NameGap), -80, 0);
            }
            _mark.Text = look.Mark ?? "";
            string text = cut ? $"{look.CutOffHours}h" : look.Count ?? "";
            _count.Text = text;
            // (A longer count in a smaller face so it fits its box, what it says unchanged: ours
            // 9 px (SMALL 8), 2 px smaller from two characters (the cut-off hours from four); the enemy's band 9 px (SMALL 8), 1.5 px smaller at
            // three characters, 2.5 at four or more.)
            double face = small ? 8 : 9;
            _count.FontSize = (float)(ours ? (text.Length >= (cut ? 4 : 2) ? face - 2 : face)
                                      : text.Length >= 4 ? face - 2.5 : text.Length == 3 ? face - 1.5 : face);
            _name.Text = named ? look.Name : "";
            // ((Part 2) The states, set at every Show (an hour, a layout), never per frame. The count's ink: amber when low on supply (the
            // plate's order), else the cut-off yellow, else white.)
            // ((Part 2) Not when cut off: a pocket's supply is about nil, the yellow hours say it.)
            bool low = ours && look.LowSupply && !cut;
            _count.Foreground = low ? Amber : cut ? CutInk : White;
            Show(_dot, low);
            Show(_strip, ours && look.UnderAttack);
            int attack = ours ? look.Attack : 0;
            bool withdraw = ours && attack == 0 && look.Withdrawing, triangle = attack != 0 || withdraw;
            Show(_triangle, triangle);
            if (triangle)
            {
                bool left = attack < 0 || withdraw;
                float markY = _chevron.Margin.Top;
                _triangle.Margin = left ? new Thickness(-7, markY, (float)_width, 0) : new Thickness((float)_width + 1, markY, -10, 0);
                _triangleTurn.Angle = left ? 180 : 0;
                _triangle.Fill = withdraw ? null : White;
            }
            // (The chevron at the right end, unless a triangle stands there.)
            bool chevron = ours && look.Moving && !(triangle && attack > 0);
            Show(_chevronHalo, chevron);
            Show(_chevron, chevron);
            if (ours)
                _frame.Fill = cut ? CorpsLook.CutFill : look.Reserve ? ReserveFill : CorpsLook.FriendlyFill;
            else
            {
                // (The enemy's cut off as the old map's corps counters drew it: grey and dashed.)
                _diamond.Fill = cut ? CorpsLook.CutFill : CorpsLook.HostileFill;
                _diamond.StrokeDashArray = look.Spotted || cut ? "3,2" : null;
            }
            if (ours)
            {
                bool bars = look.Strength >= 0;
                _orgTrack.Visibility = _strTrack.Visibility = bars ? Visibility.Visible : Visibility.Collapsed;
                if (bars)
                {
                    double organisation = Math.Max(0, Math.Min(100, look.Organisation)), strength = Math.Max(0, Math.Min(100, look.Strength));
                    _orgFill.Width = (float)Math.Round(organisation / 100 * w);
                    _strFill.Width = (float)Math.Round(strength / 100 * w);
                    _strFill.Background = strength >= CorpsLook.GoodFrom ? Light : strength >= CorpsLook.FairFrom ? Amber : Red;
                }
            }
            Selected = look.Selected;
        }

        // (A symbol set so Show never throws: built by `sized` (CorpsLook's scaled data), else, logged once, the shared
        // symbol stretched to the box (SymbolPreScaled off does that from the start). (The diamond keeps its own DSYM (no
        // stretched 22 x 13 drawing squeezed into it); after a failure it shows no symbol.)
        // (A flag for ours and one for the diamond: a failure in one never blanks the other.)
        private static bool _symbolFailed, _diamondFailed;

        private static void Symbol(Path path, Func<Geometry> sized, string type, bool diamond = false)
        {
            if (diamond ? !_diamondFailed : SymbolPreScaled && !_symbolFailed)
                try
                {
                    path.Data = sized();
                    path.Stretch = Stretch.None;
                    return;
                }
                catch (Exception e)
                {
                    if (diamond)
                        _diamondFailed = true;
                    else
                        _symbolFailed = true;
                    Plugin.Log.LogWarning($"Front plates: a sized {(diamond ? "diamond " : "")}symbol not made ({e.GetBaseException().Message}); "
                                          + (diamond ? "the enemy's diamonds drawn without a symbol from now on." : "the shared symbols stretched from now on."));
                }
            if (diamond)
            {
                path.Data = null;
                return;
            }
            try
            {
                path.Data = CorpsLook.SymbolOf(type);
                path.Stretch = Stretch.Fill;
            }
            catch (Exception)
            {
                path.Data = null;
            }
        }

        // ((Land unit plates, part 2; a quick slide and fade, about 0.2 s) The plate slid on its own transform (screen
        // pixels from where it is placed, its lift kept) and faded on its opacity, by Noesis animations started once: nothing of
        // ours runs while they play. `hold`: the end kept (a ghost fading out stays invisible until the caller collapses it); else the plate
        // falls back to its place and whole opacity when done.)
        // ((The first build animated nothing) Noesis' BeginAnimation (Noesis' Animatable and UIElement) only puts
        // the animation in a new Storyboard and begins it on the tree element, with no Storyboard.Target or TargetProperty on the animation: a
        // storyboard with nothing to drive (the log said the slides started, nothing moved). So one explicit Storyboard per plate, begun on its
        // Root (controllable, so it can be removed and asked IsPlaying), each animation given its target property as the game's own zoom
        // animation does (MapBase: Storyboard.SetTargetProperty with a PropertyPath, the element the storyboard is begun on as the target):
        // the opacity by UIElement.OpacityProperty, the shift by the XAML path "(UIElement.RenderTransform).(TranslateTransform.X)" (.Y).
        // ShiftByTarget (the one-constant fallback): the shift's animations given the TranslateTransform itself as their Storyboard.Target and
        // TranslateTransform.XProperty (.YProperty) as their path. Started, it returns whether the storyboard plays; one that does not is
        // removed at once and the plate stands still and whole (it fails visible: a fade from 0 never left at 0).
        internal const bool ShiftByTarget = false;
        private static readonly PropertyPath OpacityPath = new PropertyPath(UIElement.OpacityProperty);
        private static PropertyPath _xPath, _yPath;
        private Storyboard _story, _fade;
        private static bool _shiftFailed;

        public bool Slide(double fromX, double fromY, double toX, double toY, double fromOpacity, double toOpacity, double seconds, bool hold)
        {
            Still();
            var duration = new Duration(TimeSpan.FromSeconds(seconds));
            FillBehavior fill = hold ? FillBehavior.HoldEnd : FillBehavior.Stop;
            var shift = (TranslateTransform)Root.RenderTransform;
            _xPath ??= ShiftByTarget ? new PropertyPath(TranslateTransform.XProperty) : new PropertyPath("RenderTransform.(TranslateTransform.X)");
            _yPath ??= ShiftByTarget ? new PropertyPath(TranslateTransform.YProperty) : new PropertyPath("RenderTransform.(TranslateTransform.Y)");
            // (The fade in a storyboard of its own: should the shift's path into the transform not resolve in this Noesis, the fade still
            // plays. And neither is removed for not reading "playing" right after Begin: a storyboard may only start with the view's next
            // update, and one that never runs leaves the plate at its base values, whole and in place, all the same. The log's slide check
            // says what happened.)
            Storyboard story = null, fade = null;
            void Add(ref Storyboard into, DependencyObject target, PropertyPath path, double from, double to)
            {
                var animation = new DoubleAnimation { From = (float)from, To = (float)to, Duration = duration, FillBehavior = fill };
                if (target != null)
                    Storyboard.SetTarget(animation, target);
                Storyboard.SetTargetProperty(animation, path);
                (into ??= new Storyboard()).Children.Add(animation);
            }
            if (fromX != toX)
                Add(ref story, ShiftByTarget ? shift : null, _xPath, fromX, toX);
            if (fromY != toY)
                Add(ref story, ShiftByTarget ? shift : null, _yPath, fromY - _lift, toY - _lift);
            if (fromOpacity != toOpacity)
                Add(ref fade, null, OpacityPath, fromOpacity, toOpacity);
            if (story == null && fade == null)
                return true;
            (_story, _fade, _animated) = (story, fade, true);
            fade?.Begin(Root, HandoffBehavior.SnapshotAndReplace, true);
            // (The shift's path as Noesis' own code writes it (DragDropOverlayAdorner:
            // "RenderTransform.(TranslateTransform.X)"). Should its Begin throw all the same, the shift alone is dropped and said once in the
            // log: the fade, begun before it, plays on.)
            try
            {
                story?.Begin(Root, HandoffBehavior.SnapshotAndReplace, true);
            }
            catch (Exception e)
            {
                _story = null;
                if (!_shiftFailed)
                {
                    _shiftFailed = true;
                    Plugin.Log.LogWarning($"Front plates: a plate's slide not started ({e.GetBaseException().Message}); its fade plays alone.");
                }
            }
            return true;
        }

        // ((The self-check) What the plate shows now: its opacity, its shift less the lift, and whether its storyboard
        // plays (the animated values as Noesis reads them back; the base values if it gives those).)
        public (double Opacity, double X, double Y, bool Playing) Probe()
        {
            var shift = (TranslateTransform)Root.RenderTransform;
            return (Root.Opacity, shift.X, shift.Y + _lift, _story != null && _story.IsPlaying(Root) || _fade != null && _fade.IsPlaying(Root));
        }

        // Any slide or fade stopped and removed: the plate at its place, whole (the base values back).
        public void Still()
        {
            if (!_animated)
                return;
            _animated = false;
            _story?.Remove(Root);
            _fade?.Remove(Root);
            (_story, _fade) = (null, null);
        }

        private static void Show(UIElement element, bool shown)
        {
            Visibility wanted = shown ? Visibility.Visible : Visibility.Collapsed;
            if (element.Visibility != wanted)
                element.Visibility = wanted;
        }

        // The orange ring (today's selection), 2 px outside the plate.
        public bool Selected
        {
            get => _ring.Visibility == Visibility.Visible;
            set
            {
                Visibility wanted = value ? Visibility.Visible : Visibility.Collapsed;
                if (_ring.Visibility != wanted)
                    _ring.Visibility = wanted;
            }
        }
    }
}
