using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim.Benchmarking;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Cheats
{
    // A metric's row of the statistics: its status (coloured: green PASS / in range, red FAIL / out of range, amber PENDING, grey N/A), its
    // label, value, approved range and why.
    public sealed class ResolveStatRow
    {
        internal static readonly Brush Green = new SolidColorBrush(Color.FromArgb(255, 143, 209, 143)), Red = new SolidColorBrush(Color.FromArgb(255, 226, 96, 96)),
                                       Amber = new SolidColorBrush(Color.FromArgb(255, 240, 160, 48)), Grey = new SolidColorBrush(Color.FromArgb(255, 160, 166, 172));

        public string Status { get; internal set; }
        public Brush StatusBrush { get; internal set; }
        public string Label { get; internal set; }
        public string Value { get; internal set; }
        public string Range { get; internal set; }
        public string Note { get; internal set; }
        public Visibility NoteVisibility => string.IsNullOrEmpty(Note) ? Visibility.Collapsed : Visibility.Visible;
    }

    // A side's losses: its heading (ours in blue, theirs in orange, as the report) and its lines.
    public sealed class ResolveSideItem
    {
        public string Heading { get; internal set; }
        public Brush HeadingBrush { get; internal set; }
        public string Lines { get; internal set; }
    }

    // (0.26, auto-resolve test menu: a statistics screen like the scoreboard, 1,000 seeds spread over frames with a
    // "Running N/1000" line and Cancel) The statistics window of a test's 1,000 runs (ResolveTestStats.xaml): while they run, the progress line
    // and CANCEL; then the set-up, the banner "Set-up changed (...): ranges for reference" when it isn't the approved one, a benchmark's metrics
    // (status, label, value, approved range, why) and the summary, and each side's losses (Core/Sim/Benchmarks/TestMenu: TestRunWork,
    // TestStats). CampaignUI.TestRunFrame steps it every frame (Frame) while its window is open; closed, the work is dropped.
    public sealed class ResolveTestStatsViewModel : ViewModel
    {
        private readonly TestRunWork _work;
        private readonly Action _close;
        private bool _told;

        internal ResolveTestStatsViewModel(TestRunWork work, Action close)
        {
            _work = work;
            _close = close;
            Title = $"AUTO-RESOLVE TEST: {work.Test.Title.ToUpperInvariant()}";
            CloseCommand = Command("Close or cancel the auto-resolve test's runs", () =>
            {
                _work.Cancel();
                _close();
            });
            Show();
        }

        internal TestRunWork Work => _work;

        public string Title { get; }
        public string SetUp { get; private set; } = "";
        public string Banner { get; private set; } = "";
        public Visibility BannerVisibility => Banner.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Progress { get; private set; } = "";
        public Visibility ProgressVisibility => Progress.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Summary { get; private set; } = "";
        // (A scenario with no ranges: its summary under the sides' title instead.)
        public string FiguresOnly => Metrics.Count == 0 ? Summary : "";
        public List<ResolveStatRow> Metrics { get; private set; } = new List<ResolveStatRow>();
        public Visibility MetricsVisibility => Metrics.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<ResolveSideItem> Sides { get; private set; } = new List<ResolveSideItem>();
        public string CloseText => _work.Finished ? "CLOSE" : "CANCEL";
        public ICommand CloseCommand { get; }

        // A frame's work (about TestRunWork.FrameBudgetMs); the work once, as it ends (for the caller's log), else null.
        internal TestRunWork Frame()
        {
            if (_told)
                return null;
            _work.Step();
            Show();
            if (!_work.Finished)
                return null;
            _told = true;
            return _work;
        }

        internal void Cancel() => _work.Cancel();

        private static readonly Brush OurBrush = new SolidColorBrush(Color.FromArgb(255, 0x7F, 0xB2, 0xF0)), TheirBrush = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x60));

        private void Show()
        {
            if (!_work.Finished)
            {
                // (Only the progress line changes while the runs go on.)
                bool first = SetUp.Length == 0;
                Progress = $"{_work.Progress} …";
                SetUp = "Seeds 0-999, as the scoreboard; the statistics follow once every run is fought.";
                OnChanged(nameof(Progress));
                if (!first)
                    return;
            }
            else if (_work.Failed != null)
            {
                Progress = $"A run failed ({_work.Failed.Message}): no statistics (the log has why).";
                SetUp = "";
            }
            else if (_work.Stats is TestStats stats)
            {
                Progress = "";
                SetUp = $"{stats.SetUp} · {stats.Ms / 1000:0.0} s of work";
                Banner = stats.Banner ?? "";
                Summary = stats.Summary ?? "";
                Metrics = stats.Metrics.Select(m => new ResolveStatRow
                {
                    Status = m.Status, Label = m.Label, Value = m.Value, Range = $"approved {m.Range}", Note = m.Note,
                    StatusBrush = m.Mark == StatMark.Pass ? ResolveStatRow.Green : m.Mark == StatMark.Fail ? ResolveStatRow.Red
                        : m.Mark == StatMark.Pending ? ResolveStatRow.Amber : ResolveStatRow.Grey,
                }).ToList();
                Sides = stats.Sides.Select(s => new ResolveSideItem { Heading = s.Heading.ToUpperInvariant(), HeadingBrush = s.Ours ? OurBrush : TheirBrush, Lines = string.Join(Environment.NewLine, s.Lines) }).ToList();
            }
            else
                Progress = "Cancelled.";
            foreach (string name in new[] { nameof(Progress), nameof(ProgressVisibility), nameof(SetUp), nameof(Banner), nameof(BannerVisibility), nameof(Summary), nameof(FiguresOnly),
                                            nameof(Metrics), nameof(MetricsVisibility), nameof(Sides), nameof(CloseText) })
                OnChanged(name);
        }

        public override void Refresh()
        {
        }
    }
}
