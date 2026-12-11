using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

// (The namespace is not the folder's: "Lessons" is Core/Sim's class, which every file of the UI names.)
namespace DynamicCampaignMod.UI.Tutorial
{
    // One tick of the card's YOUR TASK: its line, done (dimmed, its box orange with the game's check) or the one to do now (white).
    public sealed class LessonTick
    {
        public string Text { get; internal set; }
        public bool Done { get; internal set; }
        public bool Now { get; internal set; }
    }

    // One pip of the card's foot: a lesson done (the game's sand), the lesson now (the mod's orange), or one to come (the game's line grey).
    public sealed class LessonPip
    {
        public bool Done { get; internal set; }
        public bool Current { get; internal set; }
        public string Tip { get; internal set; }
    }

    // ((Tutorial lessons; a card) The lesson card
    // (UI/Lessons/LessonPanel.xaml), what Core/Sim/Lessons.Card says, redrawn only when the lesson, a tick, the hidden state or a part
    // skipped changed (Refresh, on the window service's tick: a few fields compared, nothing made otherwise):
    // - the header strip "LESSON n OF N" (counted from the data: "OF 14" once lessons 7 to 14 are in it) with the campaign's short name at its
    //   right ("First Command");
    // - what the last lesson's ending said and the parts skipped for a unit lost (that part is skipped with a sentence);
    // - the title, two or three sentences, YOUR TASK with the ticks filling in by themselves (done ones dimmed, the one to do now white);
    //   lesson 6's lines on Sea Power's own battle controls (no primer card);
    // - the pips (done sand, now orange) and Hide, which folds the card to its one line ("LESSON 4  Sail Alpha into the orange ring  Show"),
    //   kept in the save (Lessons.SetHidden);
    // - after the last lesson in the data the last page: the lessons are over, and "Free play" ends them (no skip; Lessons.Finish
    //   lifts the enemy's hold and nothing is locked from then on).
    // Nothing on it is animated. It holds no clock and takes no focus: its buttons are the kit's, never focusable.
    public sealed class LessonPanelViewModel : ViewModel
    {
        private readonly CampaignState _state;
        private readonly Func<string> _freePlay;
        private readonly Action _ended;
        // (What the card was last drawn from: the lesson, its ticks, hidden, the parts skipped, the last ending, the lessons over.)
        private int _step = -1, _ticked = -1, _skipped = -1;
        private bool _hidden, _finished;
        private string _lastLesson, _aside;

        // `freePlay`: the last page's button (Lessons.Finish with the land war; what it did, for the log); `ended`: the lessons over, the card to
        // close. (MaxHeight is the screen's to set: WindowService.ContentMaxHeight.)
        internal LessonPanelViewModel(CampaignState state, Func<string> freePlay, Action ended)
        {
            _state = state;
            _freePlay = freePlay;
            _ended = ended;
            HideCommand = Command("Hide the lesson card", () => SetHidden(true));
            ShowCommand = Command("Show the lesson card", () => SetHidden(false));
            FreePlayCommand = Command("Free play", FreePlay);
            Refresh();
        }

        // --- What the card shows ---

        private string _header = "", _name = "", _title = "", _text = "", _short = "", _foldedHead = "", _ending = "", _skippedText = "", _button = "";
        public string Header { get => _header; private set => Set(ref _header, value ?? ""); }
        public string Name { get => _name; private set => Set(ref _name, value ?? ""); }
        public string Title { get => _title; private set => Set(ref _title, value ?? ""); }
        public string Text { get => _text; private set => Set(ref _text, value ?? ""); }
        // The task in a few words, on the folded line.
        public string Short { get => _short; private set => Set(ref _short, value ?? ""); }
        // "LESSON 4" on the folded line ("LESSONS" on the last page).
        public string FoldedHead { get => _foldedHead; private set => Set(ref _foldedHead, value ?? ""); }
        public string Ending { get => _ending; private set { if (Set(ref _ending, value ?? "")) OnChanged(nameof(EndingVisibility)); } }
        public Visibility EndingVisibility => _ending.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string SkippedText { get => _skippedText; private set { if (Set(ref _skippedText, value ?? "")) OnChanged(nameof(SkippedVisibility)); } }
        public Visibility SkippedVisibility => _skippedText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        private List<LessonTick> _ticks = new List<LessonTick>();
        public List<LessonTick> Ticks { get => _ticks; private set { _ticks = value; OnChanged(nameof(Ticks)); OnChanged(nameof(TasksVisibility)); } }
        public Visibility TasksVisibility => _ticks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private List<string> _battleControls = new List<string>();
        public List<string> BattleControls { get => _battleControls; private set { _battleControls = value; OnChanged(nameof(BattleControls)); OnChanged(nameof(BattleControlsVisibility)); } }
        public Visibility BattleControlsVisibility => _battleControls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        private List<LessonPip> _pips = new List<LessonPip>();
        public List<LessonPip> Pips { get => _pips; private set { _pips = value; OnChanged(nameof(Pips)); } }

        // --- Hidden and shown ---

        private bool _folded;
        // Folded to its one line (the save's LessonState.Hidden).
        public bool Hidden
        {
            get => _folded;
            private set
            {
                if (Set(ref _folded, value))
                {
                    OnChanged(nameof(CardVisibility));
                    OnChanged(nameof(FoldedVisibility));
                }
            }
        }
        public Visibility CardVisibility => _folded ? Visibility.Collapsed : Visibility.Visible;
        public Visibility FoldedVisibility => _folded ? Visibility.Visible : Visibility.Collapsed;
        public ICommand HideCommand { get; }
        public ICommand ShowCommand { get; }

        private void SetHidden(bool hidden)
        {
            Lessons.SetHidden(_state, hidden);
            Refresh();
        }

        // --- The last page ---

        private bool _lastPage;
        public bool LastPage { get => _lastPage; private set { if (Set(ref _lastPage, value)) OnChanged(nameof(FreePlayVisibility)); } }
        public Visibility FreePlayVisibility => _lastPage ? Visibility.Visible : Visibility.Collapsed;
        // ("Free play", the data's word.)
        public string Button { get => _button; private set => Set(ref _button, value ?? ""); }
        public ICommand FreePlayCommand { get; }
        // What the last "Free play" did (the lift's line, for the log), or null.
        internal string Lifted { get; private set; }

        // (A Free play button ends the lessons and lifts the enemy's hold; only on the last page.)
        private void FreePlay()
        {
            if (!Lessons.OnLastPage(_state))
                return;
            Lifted = _freePlay();
            Refresh();
            if (!Lessons.Running(_state))
                _ended?.Invoke();
        }

        // --- Its size ---

        private double _maxHeight = double.PositiveInfinity;
        // The most the card may be tall (the content's units): the window host less the bars, at the smallest 1280 x 720 at 150 % about 300;
        // the body scrolls inside, the header strip and the foot (pips, Hide) always in view.
        public double MaxHeight { get => _maxHeight; internal set => Set(ref _maxHeight, value); }

        // The card's width (452).
        public const double CardWidth = 452;

        // --- Redrawn ---

        // Whether the card changed since it was drawn (a few fields compared; true: drawn again now).
        public override void Refresh()
        {
            LessonState lesson = _state?.Lesson;
            if (lesson == null)
                return;
            // ((Lessons 7 and 8) And the aside the card adds now.)
            if (lesson.Step == _step && lesson.Ticked.Count == _ticked && lesson.Hidden == _hidden && lesson.Finished == _finished
                && lesson.Skipped.Count + lesson.SkippedBefore.Count == _skipped && lesson.LastLesson == _lastLesson && lesson.Aside == _aside)
                return;
            _aside = lesson.Aside;
            _step = lesson.Step;
            _ticked = lesson.Ticked.Count;
            _hidden = lesson.Hidden;
            _finished = lesson.Finished;
            _skipped = lesson.Skipped.Count + lesson.SkippedBefore.Count;
            _lastLesson = lesson.LastLesson;
            Draw(Lessons.Card(_state));
        }

        private void Draw(LessonCard card)
        {
            if (card == null)
            {
                Ticks = new List<LessonTick>();
                BattleControls = new List<string>();
                LastPage = false;
                return;
            }
            Header = card.Header;
            Name = card.Name;
            Title = card.Title;
            Text = card.Text;
            // (On the folded line it opens the line: "Sail Surface Group Alpha into the orange ring".)
            Short = string.IsNullOrEmpty(card.Short) ? card.Short : char.ToUpperInvariant(card.Short[0]) + card.Short.Substring(1);
            FoldedHead = card.LastPage ? "LESSONS" : $"LESSON {card.Number}";
            Ending = card.Ending;
            SkippedText = string.Join(" ", card.Skipped);
            Button = card.Button;
            LastPage = card.LastPage;
            Hidden = card.Hidden;
            int now = card.Tasks.FindIndex(t => !t.Done);
            Ticks = card.Tasks.Select((t, i) => new LessonTick { Text = t.Text, Done = t.Done, Now = i == now }).ToList();
            BattleControls = card.BattleControls.ToList();
            var pips = new List<LessonPip>();
            for (int i = 1; i <= card.Count; i++)
                pips.Add(new LessonPip { Done = card.LastPage || i < card.Number, Current = !card.LastPage && i == card.Number, Tip = TipOf(i) });
            Pips = pips;
        }

        private string TipOf(int number) =>
            Lessons.Data(_state)?.steps is List<Core.Data.LessonDefinition> steps && number <= steps.Count ? $"Lesson {number}: {steps[number - 1].title}" : null;
    }
}
