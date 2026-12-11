using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Tutorial;
using Noesis;

// ((Tutorial lessons: a card) The lesson card over
// the real Black Sea tutorial: a page per lesson as Core/Sim/Lessons says it ("LESSON n OF N" counted from the data), its ticks filling in, the
// pips, Hide and Show kept in the save, the last page and its Free play ending the lessons; the card laid out at the smallest window
// (1280 x 720 at 150 %) for every page; the marks' signature (one int, the marks made again only when the lesson changes); the opening SITREP's
// foot line from the campaign and no "Open the Guide" while the lessons run.
internal static class LessonPanelViewModelTests
{
    private const string Tutorial = "black_sea_1985_tutorial";

    private sealed class Pictures : IPaperPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Paper() => _image;
        public ImageSource Emblem(string navyId) => _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public object KindIcon(char kind, bool ours) => null;
    }

    private static CampaignState NewTutorial(Action<CampaignDefinition> edit = null)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(Tutorial));
        edit?.Invoke(definition);
        CampaignState state = StateFactory.Create(definition, SnapshotCatalog.Load(1985), new StartOptions { PlayerSideId = "blue", NewRules = true });
        Assert.True(Lessons.Running(state) && state.Lesson.Step == 1, "(the tutorial's lessons run from lesson 1)");
        return state;
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Same(string actual, string expected, string what) => Assert.True(actual == expected, $"{what}: \"{actual}\", not \"{expected}\"");

    // A page per lesson: its header counted from the data, the campaign's short name, its title and sentences, the ticks (none done at first, the
    // first the one to do now), the pips (the lesson now orange, those before it sand); a tick done redraws the card, its line dimmed and the next
    // one now; the next lesson its own page. A lesson more in the data reads "OF 7" with no change in the code.
    public static void TheCardIsALessonPage()
    {
        CampaignState state = NewTutorial();
        int count = state.Definition.lessons.steps.Count;
        var model = new LessonPanelViewModel(state, () => "lifted", () => { });
        Same(model.Header, $"LESSON 1 OF {count}", "the header");
        Same(model.Name, "First Command", "the campaign's short name");
        Same(model.Title, "The map", "the title");
        Same(model.Text, state.Definition.lessons.steps[0].text, "the sentences");
        Assert.True(model.Ticks.Count == 2 && model.Ticks.All(t => !t.Done) && model.Ticks[0].Now && !model.Ticks[1].Now, "two ticks, none done, the first now");
        Assert.True(model.Pips.Count == count && model.Pips[0].Current && !model.Pips[0].Done && model.Pips.Skip(1).All(p => !p.Done && !p.Current), "the pips: the first now");
        Same(model.Pips[3].Tip, "Lesson 4: Orders at sea", "a pip's tip");
        Assert.True(model.CardVisibility == Visibility.Visible && model.FoldedVisibility == Visibility.Collapsed && model.FreePlayVisibility == Visibility.Collapsed
                    && model.BattleControlsVisibility == Visibility.Collapsed && model.EndingVisibility == Visibility.Collapsed, "open, no Free play, no battle lines, no ending");
        // (The map moved: its tick done, redrawn at the next refresh.)
        Lessons.Note(state, Lessons.MapMoved);
        Lessons.Check(state, null);
        model.Refresh();
        Assert.True(model.Ticks[0].Done && !model.Ticks[0].Now && !model.Ticks[1].Done && model.Ticks[1].Now, "the first done and dimmed, the second now");
        // (Nothing changed: nothing redrawn, the same lists.)
        List<LessonTick> ticks = model.Ticks;
        model.Refresh();
        Assert.True(ReferenceEquals(ticks, model.Ticks), "an idle refresh draws nothing");
        // (The SITREP read: lesson 2.)
        Lessons.Note(state, Lessons.SitrepClosed);
        Lessons.Check(state, null);
        model.Refresh();
        Same(model.Header, $"LESSON 2 OF {count}", "lesson 2's header");
        Same(model.Title, "Time", "lesson 2's title");
        Assert.True(model.Ticks.Count == 3 && model.Ticks[0].Now && model.Pips[0].Done && model.Pips[1].Current && !model.Pips[2].Done, "lesson 2's ticks and pips");
        // (Lesson 6: its four lines on Sea Power's battle controls.)
        state.Lesson.Step = 6;
        state.Lesson.Ticked.Clear();
        model.Refresh();
        Same(model.Title, "First battle", "lesson 6");
        Assert.True(model.BattleControls.Count == 4 && model.BattleControlsVisibility == Visibility.Visible, "lesson 6's battle lines");
        Assert.True(model.Pips.Take(5).All(p => p.Done) && model.Pips[5].Current, "five done, the sixth now");
        // (One lesson more in the data: one more in the count, no code changed.)
        CampaignState more = NewTutorial(d =>
        {
            LessonDefinition copy = d.lessons.steps[1];
            d.lessons.steps.Add(new LessonDefinition { id = "more", title = "More", text = "More.", @short = "more", tasks = copy.tasks.ToList() });
        });
        var seven = new LessonPanelViewModel(more, () => "", () => { });
        Assert.True(seven.Header == $"LESSON 1 OF {count + 1}" && seven.Pips.Count == count + 1, $"counted from the data: {seven.Header}");
        NothingLogged("the lesson pages");
    }

    // Hide folds the card to its one line ("LESSON n", the task in a few words, Show), kept in the save's lesson state; Show opens it again; a card
    // made over a save that was folded opens folded.
    public static void TheCardHidesToOneLine()
    {
        CampaignState state = NewTutorial();
        state.Lesson.Step = 4;
        var model = new LessonPanelViewModel(state, () => "", () => { });
        model.HideCommand.Execute(null);
        Assert.True(model.Hidden && state.Lesson.Hidden && model.CardVisibility == Visibility.Collapsed && model.FoldedVisibility == Visibility.Visible, "hidden, in the save");
        Same(model.FoldedHead, "LESSON 4", "the folded line's head");
        Same(model.Short, "Sail Surface Group Alpha into the orange ring", "the task in a few words, capitalised");
        var again = new LessonPanelViewModel(state, () => "", () => { });
        Assert.True(again.Hidden && again.FoldedVisibility == Visibility.Visible, "a card made over the folded save opens folded");
        model.ShowCommand.Execute(null);
        Assert.True(!model.Hidden && !state.Lesson.Hidden && model.CardVisibility == Visibility.Visible, "shown again");
        NothingLogged("hide and show");
    }

    // After the last lesson in the data: the last page (its title and text, every pip sand, no ticks) and Free play, which ends the lessons
    // (Lessons.Finish: the enemy's hold lifted, nothing locked) and closes the card; on a lesson's page Free play does nothing (no skip).
    public static void TheLastPagesFreePlayEndsTheLessons()
    {
        CampaignState state = NewTutorial();
        int ended = 0;
        var model = new LessonPanelViewModel(state, () => Lessons.Finish(state, null), () => ended++);
        model.FreePlayCommand.Execute(null);
        Assert.True(Lessons.Running(state) && ended == 0 && state.Hold == EnemyHold.Held, "no skip: Free play on a lesson's page does nothing");
        int count = state.Definition.lessons.steps.Count;
        state.Lesson.Step = count + 1;
        state.Lesson.Ticked.Clear();
        model.Refresh();
        LessonPageDefinition page = state.Definition.lessons.lastPage;
        Assert.True(model.LastPage && model.FreePlayVisibility == Visibility.Visible && model.Button == "Free play", "the last page, its Free play");
        Same(model.Title, page.title, "the last page's title");
        Same(model.Text, page.text, "its text");
        Same(model.FoldedHead, "LESSONS", "its folded head");
        Assert.True(model.Ticks.Count == 0 && model.TasksVisibility == Visibility.Collapsed && model.Pips.Count == count && model.Pips.All(p => p.Done && !p.Current), "no ticks, every pip done");
        model.FreePlayCommand.Execute(null);
        Assert.True(state.Lesson.Finished && !Lessons.Running(state) && state.Hold == EnemyHold.Lifted && ended == 1, "the lessons over: the hold lifted, the card closed");
        Assert.True(model.Lifted != null && model.Lifted.StartsWith("The enemy's hold is lifted"), $"what the lift did: {model.Lifted}");
        Assert.True(Lessons.Allows(state, "panel.shipyard") && Lessons.Allows(state, "clock.fastforward"), "nothing locked");
        NothingLogged("the last page");
    }

    // The card at the smallest window the mod measures (1280 x 720 at 150 %: 853 x 480, the host less the bottom bar 428) and at 1080p, every page and
    // the folded line: 452 wide, never taller than the screen leaves (the window service's ContentMaxHeight there: 428 less the top bar 74, the
    // frame 48 and 8), the body scrolling inside, its header and its Hide (Free play on the last page) whole and on screen, nothing cut.
    public static void TheCardFitsTheSmallestWindow()
    {
        foreach ((double width, double height) in new[] { (1280 / 1.5, 720 / 1.5 - 52), (1920.0, 1080.0 - 52) })
        {
            double most = Math.Max(200, height - 74 - 48 - 8);
            CampaignState state = NewTutorial();
            int count = state.Definition.lessons.steps.Count;
            for (int step = 1; step <= count + 2; step++)
            {
                bool folded = step == count + 2;
                state.Lesson.Step = Math.Min(step, count + 1);
                state.Lesson.Ticked.Clear();
                state.Lesson.Hidden = folded;
                // (A last ending and a part skipped, the longest card: lesson 6 after the search plane was lost.)
                if (step == 6)
                {
                    state.Lesson.LastLesson = "search";
                    state.Lesson.LastEnding = "planeLost";
                    state.Lesson.SkippedBefore.Add("VP-11 Detachment has been lost, so this part of the lesson is skipped.");
                }
                var model = new LessonPanelViewModel(state, () => "", () => { }) { MaxHeight = most };
                var root = (FrameworkElement)GUI.ParseXaml(ToolsViewModelTests.Xaml("LessonPanel.xaml"));
                root.DataContext = model;
                View view = GUI.CreateView(root);
                view.SetSize((int)Math.Ceiling(width), (int)Math.Ceiling(height));
                double time = 0;
                string at = $"{(folded ? "folded" : step > count ? "last page" : $"lesson {step}")} at {width:0} x {height:0}";
                Layout.Settle(view, root, ref time);
                if (!folded)
                    Layout.Check(root, at);
                Assert.True(root.Resources["BareWindow"] is ControlTemplate, $"{at}: the window without its frame (WindowLayout.Bare)");
                var card = (FrameworkElement)root.FindName(folded ? "Folded" : "Card");
                // ((A small movable window) Its drag handle, WindowService.DragBy's: the header strip, or the folded line.)
                var handle = root.FindName(folded ? "FoldedDragHandle" : "DragHandle") as Border;
                Assert.True(handle != null && Layout.Shown(handle) && handle.ActualHeight <= 30.5
                            && handle.TranslatePoint(new Point(0, 0), card).Y < 2.5,
                            $"{at}: dragged by its {(folded ? "folded line" : "header strip")} ({handle?.ActualHeight:0.#} high at {handle?.TranslatePoint(new Point(0, 0), card).Y:0.#})");
                Point corner = card.TranslatePoint(new Point(0, 0), root);
                Assert.True(Layout.Shown(card) && corner.X >= -0.5 && corner.Y >= -0.5 && corner.X + card.ActualWidth <= root.ActualWidth + 0.5 && corner.Y + card.ActualHeight <= root.ActualHeight + 0.5,
                            $"{at}: on screen ({corner.X:0},{corner.Y:0} {card.ActualWidth:0} x {card.ActualHeight:0} in {root.ActualWidth:0} x {root.ActualHeight:0})");
                Assert.True(folded ? card.ActualHeight == 30 && card.ActualWidth <= 452.5 : Math.Abs(card.ActualWidth - 452) < 0.5 && card.ActualHeight <= most + 0.5,
                            $"{at}: its size ({card.ActualWidth:0} x {card.ActualHeight:0}, at most {most:0})");
                // (Clear of the screen's right edge by 16 and the bottom bar by 12.)
                Assert.True(root.Margin.Right == 16 && root.Margin.Bottom == 12 && root.Margin.Left == 0 && root.Margin.Top == 0
                            && Math.Abs(root.ActualWidth - corner.X - card.ActualWidth) < 1 && Math.Abs(root.ActualHeight - corner.Y - card.ActualHeight) < 1, $"{at}: docked 16 and 12 from the corner");
                foreach (Button button in Layout.Descendants(card).OfType<Button>().Where(Layout.Shown))
                {
                    Point b = button.TranslatePoint(new Point(0, 0), root);
                    Assert.True(b.Y >= corner.Y && b.Y + button.ActualHeight <= corner.Y + card.ActualHeight + 0.5 && button.ActualHeight >= 21.5 && !button.Focusable,
                                $"{at}: {button.Content} whole, inside the card, never taking the focus");
                }
                List<string> buttons = Layout.Descendants(card).OfType<Button>().Where(Layout.Shown).Select(b => b.Content as string).ToList();
                Same(string.Join(",", buttons), folded ? "Show" : step > count ? "Free play,Hide" : "Hide", $"{at}: its buttons");
                if (!folded)
                {
                    TextBlock header = Layout.Descendants(card).OfType<TextBlock>().First(t => t.Text == model.Header);
                    Assert.True(Layout.Shown(header) && header.FontSize == 14 && header.TranslatePoint(new Point(0, 0), card).Y < 30, $"{at}: the header strip");
                    TextBlock title = Layout.Descendants(card).OfType<TextBlock>().First(t => t.Text == model.Title);
                    Assert.True(title.FontSize == 18, $"{at}: the title 18");
                    var scroll = (ScrollViewer)root.FindName("LessonScroll");
                    // (The body scrolls when the card is taller than the screen leaves, at the smallest size the long lessons.)
                    Assert.True(scroll.ScrollableHeight <= 0.5 || card.ActualHeight >= most - 1, $"{at}: a scroll only when the card is full height ({scroll.ScrollableHeight:0})");
                }
                NothingLogged(at);
            }
        }
    }

    // ((Tutorial fixes: the lesson card was not shown at all) The card hosted as
    // the game hosts a window, in a panel shaped like the game's (CampaignView.xaml, copied here: the view's Grid with rows *, 30 and columns *, 30;
    // the windows an ItemsControl with a plain Grid in cell 0,0, 30 narrower than the view the window service docks in), on the card's own
    // frameless template, Left and Top as the service makes it, at a 2048 x 1152 screen (the view 2048 x 1152: the log's host 2048 x 1100).
    // Placed round after round by the service's own arithmetic (WindowPlacement.Place by the window's size as laid out):
    // - by its Margin, as it was: the window loses 30 of width a round and ends with none, which is what showed (nothing), on the game's Noesis;
    // - by its own transform (Kit/BareWindowPlace, what WindowService.Place now calls): 468 wide every round, the card whole, its corner 16 from
    //   the view's right edge and 12 above the bottom bar, hit where it is drawn and not where its layout slot lies, moved by a drag and pulled
    //   back inside, left of the contact screen's panel by the gap, and docked again by its smaller size when folded to its line.
    // What this cannot show: the game's real view tree and theme round it, and the picture on the screen.
    public static void TheCardKeepsItsSizeWhereTheWindowServicePutsIt()
    {
        const float viewWidth = 2048, viewHeight = 1152, hostWidth = viewWidth, hostHeight = viewHeight - 52, top = 58;
        foreach (bool byMargin in new[] { true, false })
        {
            CampaignState state = NewTutorial();
            var model = new LessonPanelViewModel(state, () => "", () => { }) { MaxHeight = Math.Max(200, hostHeight - top - 48 - 8) };
            var root = (Grid)GUI.ParseXaml(
                "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
                + "<Grid.RowDefinitions><RowDefinition Height=\"*\"/><RowDefinition Height=\"30\"/></Grid.RowDefinitions>"
                + "<Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"30\"/></Grid.ColumnDefinitions>"
                + "<Border x:Name=\"Map\" Grid.Row=\"0\" Grid.ColumnSpan=\"2\" Background=\"#FF102030\"/>"
                + "<ItemsControl x:Name=\"Windows\"><ItemsControl.ItemsPanel><ItemsPanelTemplate><Grid/></ItemsPanelTemplate></ItemsControl.ItemsPanel>"
                + "<ItemsControl.ItemTemplate><DataTemplate><ContentControl Content=\"{Binding}\" VerticalAlignment=\"Stretch\" HorizontalAlignment=\"Stretch\"/></DataTemplate></ItemsControl.ItemTemplate>"
                + "</ItemsControl></Grid>");
            var content = (FrameworkElement)GUI.ParseXaml(ToolsViewModelTests.Xaml("LessonPanel.xaml"));
            content.DataContext = model;
            var window = new HeaderedContentControl
            {
                Template = (ControlTemplate)content.Resources["BareWindow"], Content = content,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            window.MaxWidth = WindowPlacement.Cap(float.PositiveInfinity, hostWidth);
            window.MaxHeight = WindowPlacement.Cap(float.PositiveInfinity, hostHeight - top);
            TranslateTransform move = byMargin ? null : DynamicCampaignMod.UI.Kit.BareWindowPlace.Attach(window);
            var windows = new System.Collections.ObjectModel.ObservableCollection<object> { window };
            ((ItemsControl)root.FindName("Windows")).ItemsSource = windows;
            View view = GUI.CreateView(root);
            view.SetSize((int)viewWidth, (int)viewHeight);
            double time = 0;
            Layout.Settle(view, root, ref time);
            string how = byMargin ? "by its margin (as it was)" : "by its transform";
            var panel = (FrameworkElement)VisualTreeHelper.GetParent(window);
            Assert.True(panel is Grid && Math.Abs(panel.ActualWidth - (viewWidth - 30)) < 0.5 && Math.Abs(panel.ActualHeight - (viewHeight - 30)) < 0.5,
                        $"{how}: (the window sits in the panel's Grid, 2018 x 1122: {panel.GetType().Name} {panel.ActualWidth:0} x {panel.ActualHeight:0})");
            float x = 0, y = 0;
            bool placed = false;
            // (The service's Place: by the window's size as laid out, docked until the player moves it, `gap` left of the right edge.)
            void Place(float gap = 0)
            {
                float width = window.ActualWidth, height = window.ActualHeight;
                if (width <= 0 || height <= 0)
                    return;
                var place = WindowPlacement.Place(x, y, width, height, hostWidth, hostHeight, autoDock: !placed, center: false, rightGap: gap, top: top);
                (x, y) = (place.X, place.Y);
                if (byMargin)
                    window.Margin = new Thickness(x, y, 0, 0);
                else
                    DynamicCampaignMod.UI.Kit.BareWindowPlace.Move(window, move, x, y);
            }
            var widths = new List<float>();
            for (int round = 0; round < 24; round++)
            {
                widths.Add(window.ActualWidth);
                Place();
                view.Update(time += 0.25);
            }
            widths.Add(window.ActualWidth);
            string seen = string.Join(" ", widths.Select(w => w.ToString("0")));
            if (byMargin)
            {
                // (The fault, outside the game: 468, 438, 408 ... and none; left so for good, Place having no size to place by.)
                Assert.True(widths[0] == 468 && widths[1] == 438 && widths[2] == 408 && widths[widths.Count - 1] == 0 && widths.Zip(widths.Skip(1), (a, b) => b <= a).All(s => s),
                            $"{how}: the window squeezed 30 a round to no width: {seen}");
                Assert.True(DynamicCampaignMod.UI.Kit.BareWindowPlace.Fault(x, y, window.ActualWidth, window.ActualHeight, hostWidth, hostHeight) == "has no size", $"{how}: what the log's warning would have said");
                continue;
            }
            Assert.True(widths.All(w => w == 468), $"{how}: 468 wide (the card's 452 and its 16) in every round: {seen}");
            var card = (FrameworkElement)content.FindName("Card");
            Point corner = card.TranslatePoint(new Point(0, 0), root);
            Assert.True(Layout.Shown(card) && Math.Abs(card.ActualWidth - 452) < 0.5 && card.ActualHeight > 150, $"{how}: the card whole ({card.ActualWidth:0} x {card.ActualHeight:0})");
            Assert.True(Math.Abs(corner.X - (hostWidth - 16 - 452)) < 0.5 && Math.Abs(corner.Y + card.ActualHeight - (hostHeight - 12)) < 0.5,
                        $"{how}: docked 16 from the right edge and 12 above the bottom bar: the card at {corner.X:0.#},{corner.Y:0.#}, {card.ActualWidth:0} x {card.ActualHeight:0}, in {hostWidth} x {hostHeight}");
            Point? drawn = DynamicCampaignMod.UI.Kit.BareWindowPlace.CornerIn(window, root);
            Assert.True(drawn is Point at && Math.Abs(at.X - x) < 0.5 && Math.Abs(at.Y - y) < 0.5 && window.Margin.Left == 0 && window.Margin.Top == 0,
                        $"{how}: drawn where the service put it ({drawn?.X:0.#},{drawn?.Y:0.#} for {x:0.#},{y:0.#}), no margin");
            Assert.True(DynamicCampaignMod.UI.Kit.BareWindowPlace.Fault(drawn.Value.X, drawn.Value.Y, window.ActualWidth, window.ActualHeight, hostWidth, hostHeight) == null,
                        $"{how}: inside the host, above the bottom bar");
            // (Hit where it is drawn: its header strip, the handle it is dragged by; and not at its layout slot, the panel's top-left corner, where
            // the map and the left strip keep their clicks.)
            bool InWindow(Point point)
            {
                for (DependencyObject hit = VisualTreeHelper.HitTest(root, point).VisualHit; hit != null; hit = VisualTreeHelper.GetParent(hit))
                    if (hit == window)
                        return true;
                return false;
            }
            var handle = (FrameworkElement)content.FindName("DragHandle");
            Point grip = handle.TranslatePoint(new Point(40, 15), root);
            Assert.True(InWindow(grip) && Math.Abs(grip.X - (corner.X + 41)) < 2 && Math.Abs(grip.Y - (corner.Y + 16)) < 2, $"{how}: its header strip takes the mouse where it is drawn ({grip.X:0},{grip.Y:0})");
            Assert.True(!InWindow(new Point(60, 120)) && !InWindow(new Point(300, 200)), $"{how}: its layout slot at the panel's corner takes no click");
            // (Its right end lies over the view's last 30, beyond the windows' panel: hit there too, as the game's framed windows are. The point is on
            // the card's black hairline, its outermost pixel: the tests' Noesis has no theme, so the card's theme-brushed fills take no hit here.)
            Assert.True(corner.X + card.ActualWidth > viewWidth - 30 + 10 && InWindow(new Point(corner.X + card.ActualWidth - 0.5f, corner.Y + 15)),
                        $"{how}: hit beyond the panel's right edge, at its own right edge ({corner.X + card.ActualWidth:0.#} past {viewWidth - 30})");
            Assert.True(!InWindow(new Point(viewWidth - 8, corner.Y + 15)) && !InWindow(new Point(corner.X - 8, corner.Y + 15)), $"{how}: its clear margin and the map beside it take no click");
            // (The log's line names what decides whether it is seen.)
            string line = DynamicCampaignMod.UI.Kit.BareWindowPlace.Describe(window, move, content, root, x, y, hostWidth, hostHeight, true, 1);
            Assert.True(line.StartsWith($"at {x:0.#},{y:0.#} by its transform {x:0.#},{y:0.#} (margin 0,0,0,0), size 468x") && line.Contains("host 2048x1100, panel Grid 2018x1122")
                        && line.Contains($"drawn at {x:0.#},{y:0.#} of the host") && line.Contains("Visibility Visible, shown True, loaded True, hosted True, in the visual tree True, card Visible 452x")
                        && line.Contains("folded Collapsed 0x0"), $"{how}: the log's line: {line}");
            // (Beside the contact screen's panel while it is up: that far left of the dock.)
            Place(560);
            view.Update(time += 0.25);
            corner = card.TranslatePoint(new Point(0, 0), root);
            Assert.True(Math.Abs(corner.X - (hostWidth - 560 - 16 - 452)) < 0.5 && window.ActualWidth == 468, $"{how}: left of the contact screen's panel ({corner.X:0.#})");
            // (Dragged by its header strip: as far as the mouse went; past the corner, pulled back inside, above the bottom bar.)
            placed = true;
            (x, y) = WindowPlacement.Dragged(x, y, -700, -300);
            float wantX = x, wantY = y;
            Place();
            view.Update(time += 0.25);
            drawn = DynamicCampaignMod.UI.Kit.BareWindowPlace.CornerIn(window, root);
            Assert.True(Math.Abs(drawn.Value.X - wantX) < 0.5 && Math.Abs(drawn.Value.Y - wantY) < 0.5 && window.ActualWidth == 468, $"{how}: dragged 700 left and 300 up ({drawn.Value.X:0.#},{drawn.Value.Y:0.#})");
            (x, y) = WindowPlacement.Dragged(x, y, 5000, 5000);
            Place();
            view.Update(time += 0.25);
            drawn = DynamicCampaignMod.UI.Kit.BareWindowPlace.CornerIn(window, root);
            Assert.True(Math.Abs(drawn.Value.X + window.ActualWidth - hostWidth) < 0.5 && Math.Abs(drawn.Value.Y + window.ActualHeight - hostHeight) < 0.5,
                        $"{how}: dragged past the corner, kept inside ({drawn.Value.X:0.#},{drawn.Value.Y:0.#})");
            (x, y) = WindowPlacement.Dragged(x, y, -5000, -5000);
            Place();
            view.Update(time += 0.25);
            drawn = DynamicCampaignMod.UI.Kit.BareWindowPlace.CornerIn(window, root);
            Assert.True(Math.Abs(drawn.Value.X) < 0.5 && Math.Abs(drawn.Value.Y - top) < 0.5, $"{how}: dragged past the top-left, kept under the top bar ({drawn.Value.X:0.#},{drawn.Value.Y:0.#})");
            // (Folded to its line, back in its dock: docked again by its smaller size, the line's right end where the card's was.)
            placed = false;
            model.HideCommand.Execute(null);
            for (int round = 0; round < 4; round++)
            {
                view.Update(time += 0.25);
                Place();
            }
            view.Update(time += 0.25);
            var folded = (FrameworkElement)content.FindName("Folded");
            Point line0 = folded.TranslatePoint(new Point(0, 0), root);
            Assert.True(Layout.Shown(folded) && folded.ActualHeight == 30 && folded.ActualWidth > 100 && Math.Abs(line0.X + folded.ActualWidth - (hostWidth - 16)) < 0.5
                        && Math.Abs(line0.Y + 30 - (hostHeight - 12)) < 0.5, $"{how}: folded, its line in the dock ({line0.X:0.#},{line0.Y:0.#}, {folded.ActualWidth:0} x {folded.ActualHeight:0})");
            NothingLogged(how);
        }
    }

    // The marks: the lesson's ring and bracketed bases from the data, one int (the lesson's number) as the signature, so the layer makes them again
    // only when the lesson changes; nothing on the last page, after Free play, or in a campaign with no lessons.
    public static void TheLessonMarksFollowTheLesson()
    {
        CampaignState state = NewTutorial();
        Assert.True(LessonMarks.Signature(state) == 1, "lesson 1's signature");
        LessonMarks one = LessonMarks.Of(state);
        Assert.True(one.Ring == null && one.Bases.SetEquals(new[] { "istanbul", "sinop" }), "lesson 1: no ring, Istanbul and Sinop bracketed");
        Lessons.Note(state, Lessons.MapMoved);
        Lessons.Check(state, null);
        Assert.True(LessonMarks.Signature(state) == 1, "a tick done: the same signature (nothing drawn again)");
        state.Lesson.Step = 4;
        LessonMarks four = LessonMarks.Of(state);
        Assert.True(LessonMarks.Signature(state) == 4 && four.Ring != null && four.Ring.lat == 41.75 && four.Ring.lon == 29.3 && four.Ring.nm == 15 && four.Ring.label == "SAIL HERE" && four.Bases.Count == 0,
                    "lesson 4: its ring north of the Bosporus");
        state.Lesson.Step = 5;
        LessonMarks five = LessonMarks.Of(state);
        Assert.True(five.Ring != null && five.Ring.label == "SEARCH HERE" && five.Bases.SetEquals(new[] { "sinop_field" }), "lesson 5: the search ring and Sinop Airfield");
        state.Lesson.Step = state.Definition.lessons.steps.Count + 1;
        Assert.True(LessonMarks.Signature(state) == state.Lesson.Step && LessonMarks.Of(state) == LessonMarks.None, "the last page: nothing marked");
        Lessons.Finish(state, null);
        Assert.True(LessonMarks.Signature(state) == 0 && LessonMarks.Of(state) == LessonMarks.None, "after Free play: nothing");
        CampaignState other = StateFactory.Create(CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")), SnapshotCatalog.Load(1985), new StartOptions { NewRules = true });
        Assert.True(LessonMarks.Signature(other) == 0 && LessonMarks.Of(other) == LessonMarks.None, "no lessons: nothing");
        NothingLogged("the marks");
    }

    // The opening SITREP in the tutorial: its foot line and (i) the campaign's (the lesson card walks him through), and ((the Guide never
    // locked) "Open the Guide" while the lessons run too; another campaign keeps the generic line (Pacific 1985 has the same words
    // as campaign texts); the paper as it was told keeps its own.
    public static void TheTutorialSitrepHandsOverToTheLessons()
    {
        CampaignState state = NewTutorial();
        Assert.True(Lessons.Running(state), "(the lessons run)");
        var pictures = new Pictures();
        Briefing paper = Story.Opening(state, SnapshotCatalog.Load(1985));
        int closed = 0, guide = 0;
        var sitrep = new SitrepViewModel(pictures, paper, "usn", SitrepViewModel.Kinds.Opening, () => closed++, () => guide++, state.Definition);
        Same(sitrep.Note, state.Definition.texts["sitrepNote"], "the tutorial's foot line");
        Assert.True(sitrep.Note.Contains("lesson card") && sitrep.NoteTip.Contains("UNDERSTOOD") && !sitrep.NoteTip.Contains("Guide"), $"it hands over to the lessons: {sitrep.NoteTip}");
        Assert.True(sitrep.SecondVisibility == Visibility.Visible && sitrep.MainText == "UNDERSTOOD", "Open the Guide while the lessons run, UNDERSTOOD stays");
        sitrep.MainCommand.Execute(null);
        Assert.True(closed == 1 && guide == 0, "UNDERSTOOD closes it");
        sitrep.SecondCommand.Execute(null);
        Assert.True(closed == 2 && guide == 1, "Open the Guide closes it and opens the Guide");
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        foreach (CampaignDefinition campaign in new[] { pacific, null })
        {
            var plain = new SitrepViewModel(pictures, paper, "usn", SitrepViewModel.Kinds.Opening, () => { }, () => { }, campaign);
            Assert.True(plain.Note == SitrepViewModel.OpeningNote && plain.NoteTip == SitrepViewModel.OpeningTip && plain.SecondVisibility == Visibility.Visible,
                        $"{campaign?.Id ?? "no campaign"}: the generic line and Open the Guide");
        }
        var told = new SitrepViewModel(pictures, paper, "usn", SitrepViewModel.Kinds.AsTold, () => { }, () => { }, state.Definition);
        Same(told.Note, "As it was sent", "as it was told: its own line");
        NothingLogged("the tutorial's SITREP");
    }
}
