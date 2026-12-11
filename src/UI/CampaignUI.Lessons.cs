using System;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Tutorial;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI
{
    // ((Tutorial lessons, the lessons as built) The lessons on
    // the campaign screen, at the UI's tick (about 4 a second; LessonsTick), never per frame:
    // - Core/Sim/Lessons.Check runs (a few saved fields read for the lesson's ticks), and what only the screen sees is noted (Lessons.Note): the
    //   clock paused, the map moved, a unit of ours selected, a base's window open, DEPLOY pressed, the SITREP closed (also by its own button:
    //   ShowSitrep); a speed picked is noted where it is picked (Game/Patches/TimeStepPatch);
    // - the lesson card (Lessons/LessonPanel, a card): opened while the lessons run, once the opening SITREP is up and not over
    //   a battle report, the end of the war, a peace paper or the away report (the waits the Admiralty's briefings keep, ShowBriefing); docked at
    //   the bottom right above the bottom bar, stepping left of the contact screen's panel while it is up (the away report's rule, AwayLeftCover:
    //   the screen's panel takes the right). (A small movable window) Dragged anywhere by its header strip
    //   (WindowService.DragBy, the card having no frame of the game's); it opens in the dock, and goes back to it while the contact screen is
    //   up (WindowService.Redock), staying there after. A loaded game still at lesson 1 with its SITREP unread opens the
    //   paper again (a new game's opens by itself, ShowOpening). Free play on its last page ends the lessons (Lessons.Finish) and it closes.
    //   ((Tutorial fixes: the card could be open and never seen) Put at its place by the window's own transform
    //   (Kit/BareWindowPlace: placed by its Margin, the game's narrower windows panel squeezed it to no width). The log says when it opens,
    //   where it is first placed and each new place after, each lesson as it begins with its marks, and warns once if it is open with no
    //   size or drawn outside the host (WindowService.Tell, Watch; TellLesson);
    // - the lesson's ring and the bases it brackets on the globe (Map/LessonLayer), made again only when the lesson changes.
    internal sealed partial class CampaignUI
    {
        private const string LessonWindow = "lesson";

        private LessonPanelViewModel _lessonCard;
        // (Opens docked bottom right, then the player's to drag; DockRightGap the contact screen's panel while it is up. Changed in place: the
        // window service places it again at its tick.)
        private readonly WindowLayout _lessonLayout = new WindowLayout { Docked = true, Bare = true };
        private LessonLayer _lessonLayer;
        // (What the notes compare against: the SITREP open at the last tick, the unit selected, the map's centre and zoom when the lesson began.)
        private bool _lessonSitrepOpen, _lessonPaperAgain, _lessonClockRan;
        private int _lessonSelected, _lessonViewStep, _lessonNotesStep, _lessonToldStep;
        private string _lessonBase;
        private double _lessonLat, _lessonLon, _lessonZoom;

        private void AttachLessons()
        {
            _lessonLayer = new LessonLayer(_baseLayer);
            _lessonLayer.Attach();
            // (A lesson's refused line, raised by any site as the game's alert, shown on the top bar's
            // LESSON strip instead (TopBarViewModel.TakeLesson; any other line, or with no lessons running, the game's alert as ever).
            Game.Session.GameAlerts.Intercept = text => _topBar.TakeLesson(text, UnityEngine.Time.unscaledTime);
            // ((Lesson 8) The Intelligence window's tab chosen and a base picked on ORDER OF BATTLE, noted for the lesson's ticks.)
            _strategy.Intel.Noted = what => Lessons.Note(_sim.State, what);
        }

        private void DetachLessons()
        {
            Game.Session.GameAlerts.Intercept = null;
            if (_strategy?.Intel != null)
                _strategy.Intel.Noted = null;
            _lessonLayer?.Detach();
            _lessonLayer = null;
            _lessonCard = null;
            _lessonToldStep = 0;
        }

        private void LessonsTick()
        {
            CampaignState state = _sim.State;
            if (_lessonLayer != null)
                _lessonLayer.Hidden = _scene != null;
            if (!Lessons.Running(state))
            {
                if (WindowService.IsOpen(LessonWindow))
                    WindowService.Close(LessonWindow);
                _lessonLayer?.Refresh(state);
                return;
            }
            Lessons.Check(_sim);
            NoteLessons(state);
            _lessonLayer?.Refresh(state);
            ShowLessonCard(state);
            TellLesson(state);
        }

        // ((Tutorial fixes: the log must say which lesson the player is in and what it marked) One line in the log
        // when the lesson is another than at the last tick (one int compared a tick; fourteen lines a game): its number and title, the ring and
        // the bases it marks on the globe, and whether its card is up.
        private void TellLesson(CampaignState state)
        {
            int step = state.Lesson.Step;
            if (step == _lessonToldStep)
                return;
            _lessonToldStep = step;
            LessonMarks marks = LessonMarks.Of(state);
            string marked = (marks.Ring != null ? $"a ring \"{marks.Ring.label}\" of {marks.Ring.nm:0} nm at {marks.Ring.lat:0.##} N {marks.Ring.lon:0.##} E" : "no ring")
                            + (marks.Bases.Count > 0 ? $", brackets on {string.Join(", ", marks.Bases)}" : ", no brackets");
            Plugin.Log.LogInfo(Lessons.Current(state) is Core.Data.LessonDefinition lesson
                ? $"Lesson {step} of {Lessons.Count(state)}, {lesson.title}: {marked}; the card is {(WindowService.IsOpen(LessonWindow) ? state.Lesson.Hidden ? "up, folded to its line" : "up" : "not up yet")}."
                : $"The lessons' last page: the card is {(WindowService.IsOpen(LessonWindow) ? "up" : "not up yet")}.");
        }

        // What only the screen sees, noted for the lesson's ticks (each a field or two read; Lessons.Note keeps each once).
        private void NoteLessons(CampaignState state)
        {
            LessonState lesson = state.Lesson;
            // (A new lesson forgets its notes, Lessons.Next: a unit still selected, a window still open, noted again for it.)
            if (_lessonNotesStep != lesson.Step)
            {
                _lessonNotesStep = lesson.Step;
                _lessonSelected = 0;
                _lessonBase = null;
            }
            // (Lesson 2: a pause counts once the clock ran and a speed was picked in the lesson, Lessons.Note.) (Noted once
            // as the clock stops, never at each tick while it stays paused: a speed picked while paused then waits for a new pause.)
            Lessons.NoteClock(state, GameTime.IsPaused(), ref _lessonClockRan);
            // (The SITREP gone by its X, or put away: read.)
            bool sitrep = WindowService.IsOpen(SitrepWindow);
            if (_lessonSitrepOpen && !sitrep)
                Lessons.Note(state, Lessons.SitrepClosed);
            _lessonSitrepOpen = sitrep;
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map?.Map;
            if (map != null && !lesson.Noted.Contains(Lessons.MapMoved))
            {
                // (Lesson 1's "Drag the map and zoom": the centre or the zoom moved since the lesson began, or since the screen came up.)
                if (_lessonViewStep != lesson.Step)
                {
                    _lessonViewStep = lesson.Step;
                    (_lessonLat, _lessonLon, _lessonZoom) = (map.Center.Latitude, map.Center.Longitude, map.Zoom);
                }
                else if (Math.Abs(map.Center.Latitude - _lessonLat) > 0.05 || Math.Abs(map.Center.Longitude - _lessonLon) > 0.05 || Math.Abs(map.Zoom - _lessonZoom) > 0.05)
                    Lessons.Note(state, Lessons.MapMoved);
            }
            int selected = map == null ? 0 : _mirror.MoverOf(Singleton<CampaignViewModel>.Instance.SelectedGroup)?.Id ?? 0;
            if (selected != _lessonSelected)
            {
                _lessonSelected = selected;
                if (selected != 0)
                    Lessons.Note(state, "select:" + selected);
            }
            // (A base's window open: its BASE window, or an airfield's AIR OPS; noted once a window, nothing made while it stays open.)
            string window = _baseScreen?.Base?.id ?? (_panelBase != null && WindowService.IsOpen(PanelWindow) ? _panelBase.id : null);
            if (window != _lessonBase)
            {
                _lessonBase = window;
                if (window != null)
                    Lessons.Note(state, "base:" + window);
            }
            if (_scene != null && _scene.DeployTab.Chosen)
                Lessons.Note(state, Lessons.DeployPressed);
            // ((Lesson 8) The Intelligence window open; its tab and a base picked on ORDER OF BATTLE are noted by the window itself
            // (IntelWindowViewModel.Noted, set at AttachLessons).)
            if (WindowService.IsOpen(IntelWindow))
                Lessons.Note(state, Lessons.IntelOpened);
            // ((Lessons 11 to 14) The strip's windows the lessons ask the player to read: Logistics (and the base its Bases tab shows),
            // Fronts, the Shipyard, Victory (its war-will page: the first tab under the war-will rules). A few fields read; Note keeps each once.)
            if (_strategy == null)
                return;
            if (_strategy.ConvoysOpen)
            {
                Lessons.Note(state, Lessons.LogisticsOpened);
                if (_strategy.Convoys.SupplyTab.Chosen && _strategy.Convoys.Base.BaseId != null)
                    Lessons.Note(state, Lessons.LogisticsBase + _strategy.Convoys.Base.BaseId);
            }
            if (_strategy.FrontsOpen)
                Lessons.Note(state, Lessons.FrontsOpened);
            if (_strategy.ShipyardOpen)
                Lessons.Note(state, Lessons.ShipyardOpened);
            if (_strategy.VictoryOpen)
            {
                Lessons.Note(state, Lessons.VictoryOpened);
                if (_strategy.Victory.WarWillVisibility == Noesis.Visibility.Visible)
                    Lessons.Note(state, Lessons.WarWillRead);
            }
        }

        private void ShowLessonCard(CampaignState state)
        {
            // (Beside the contact screen's panel while it is up, as the away report docks; in the corner otherwise.)
            _lessonLayout.DockRightGap = _scene != null ? (float)ScenePanelCover : 0;
            if (WindowService.IsOpen(LessonWindow))
            {
                // (Dragged elsewhere, it goes back to the dock while the contact screen is up: clear of the screen's panel.)
                if (_scene != null)
                    WindowService.Redock(LessonWindow);
                if (_lessonCard != null)
                    _lessonCard.MaxHeight = WindowService.ContentMaxHeight();
                return;
            }
            // (The waits the Admiralty's briefings keep: after the opening SITREP is up, never over a battle report, the end of the war, a peace
            // paper or the away report.)
            if (_opening || WindowService.IsOpen(ReportWindow) || WindowService.IsOpen(VictoryWindow) || WindowService.IsOpen(PeaceWindow) || WindowService.IsOpen(AwayWindow))
                return;
            _lessonCard ??= new LessonPanelViewModel(state, () => Lessons.Finish(_sim.State, _sim.Fronts), LessonsEnded);
            _lessonCard.MaxHeight = WindowService.ContentMaxHeight();
            WindowService.Show(LessonWindow, "Lesson", "LessonPanel.xaml", _lessonCard, _lessonLayout);
            GameTheme.Fallbacks(WindowService.ViewOf(LessonWindow), "lesson card");
            // ((Tutorial fixes: the log says where the card was opened) Once an opening; where it is put
            // follows in the window service's own lines ("Window 'lesson' ... first placed", then "placed again" at each new place).
            Plugin.Log.LogInfo($"Lesson card opened: lesson {Math.Min(state.Lesson.Step, Lessons.Count(state))} of {Lessons.Count(state)}{(Lessons.OnLastPage(state) ? " (the last page)" : "")}, "
                               + $"{(state.Lesson.Hidden ? "folded to its line" : "unfolded")}, at most {_lessonCard.MaxHeight:0} high, "
                               + (_scene != null ? $"beside the contact screen's panel ({_lessonLayout.DockRightGap:0} from the right)." : "in the bottom-right corner."));
            // (A loaded game at lesson 1, its SITREP unread: the paper again, once a screen.)
            if (!_lessonPaperAgain && state.Lesson.Step == 1 && !state.Lesson.SitrepRead && !WindowService.IsOpen(SitrepWindow) && _scene == null)
            {
                _lessonPaperAgain = true;
                ReadSitrep();
            }
        }

        // Free play pressed: the lessons over (Lessons.Finish lifted the hold), the card closed, the marks gone at the next tick.
        private void LessonsEnded()
        {
            Plugin.Log.LogInfo($"The lessons are over: {_lessonCard?.Lifted}");
            WindowService.Close(LessonWindow);
            _lessonLayer?.Refresh(_sim.State);
            // ((Tutorial) The Formation Manager back as the options say, shut while the lessons ran (UpdateForces).)
            UpdateForces();
        }

        // ((The lock in the UI: the openers asked, no gate in ViewModel.Command nor WindowService.Show, no
        // clock gate; a locked click is refused with one line that names the lesson that opens it and repeats the task (as Career
        // refuses an order outside the player's command)) A window or panel the lessons have not opened (`key`, Tutorial.LessonGates): their line
        // raised as Career's OutsideCommand raises its own (shown on the LESSON strip, GameAlerts.Intercept), and true (not opened). With no lessons running, false: every opener as before.
        private bool LessonRefuses(string key) => OutsideCommand(Lessons.Refused(_sim.State, key));
    }
}
