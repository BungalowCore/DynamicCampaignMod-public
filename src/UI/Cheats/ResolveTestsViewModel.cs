using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.Sim.Benchmarking;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Cheats
{
    // A choice of an option's list (ComboBox items): its words, and what it stands for.
    public sealed class ResolveTestChoice
    {
        public string Text { get; internal set; }
        internal object Value;

        public override string ToString() => Text;
    }

    // A scenario of the tab: its title, what it is, its approved ranges (a benchmark's, a line each), whether this campaign can fight it
    // (else why not) and its WATCH and RUN 1,000 TIMES buttons.
    public sealed class ResolveTestRow
    {
        public string Title { get; internal set; }
        public string Detail { get; internal set; }
        public string Ranges { get; internal set; } = "";
        public Visibility RangesVisibility => string.IsNullOrEmpty(Ranges) ? Visibility.Collapsed : Visibility.Visible;
        public bool Available { get; internal set; } = true;
        public string Why { get; internal set; }
        public ICommand WatchCommand { get; internal set; }
        public ICommand RunCommand { get; internal set; }
    }

    // (0.26, auto-resolve test menu) The test panel's second
    // tab, AUTO-RESOLVE (AiTests.xaml, beside the Battle AI tests): the options row (the side you command, the weather, the start, EMCON for
    // your ships; the scenario's own by default, kept while the game runs), then the scenarios in three lists (Core/Sim/Benchmarks/TestMenu):
    // the approved benchmarks with their ranges and pending marks, the AI dev battles auto-resolved instead of played (no Day / Night here:
    // auto-resolve has no hour), the big mixed battles. WATCH fights one random seed of 0-999 (shown) in the battle viewer with its action
    // report (CampaignUI.WatchTest); RUN 1,000 TIMES fights seeds 0-999 over frames into the statistics window (CampaignUI.RunTest,
    // ResolveTestStatsViewModel). Each test is prepared anew (TestMenu.Prepare): a benchmark on the game's own data for its year
    // (`yearCatalog`), an AI dev battle on a throwaway copy of the campaign, a big battle on a plan of its own; nothing reaches the campaign.
    public sealed class ResolveTestsViewModel : ViewModel
    {
        // The options last chosen (while the game runs): the tab opens on them again.
        private static TestOptions _last = new TestOptions();
        private static readonly Random Seeds = new Random();

        private readonly CampaignSim _sim;
        private readonly Func<int, IUnitCatalog> _yearCatalog;
        private readonly Func<PreparedTest, int, string> _watch;
        private readonly Func<PreparedTest, string> _run;

        internal ResolveTestsViewModel(CampaignSim sim, Func<int, IUnitCatalog> yearCatalog, Func<PreparedTest, int, string> watch, Func<PreparedTest, string> run)
        {
            _sim = sim;
            _yearCatalog = yearCatalog;
            _watch = watch;
            _run = run;
            string SideName(string id) => sim.State.Definition.Side(id)?.name is string name ? $"{name} ({id})" : id;
            Sides = new List<ResolveTestChoice> { new ResolveTestChoice { Text = "As the scenario" } }
                .Concat(sim.State.Definition.sides.Select(s => new ResolveTestChoice { Text = SideName(s.id), Value = s.id })).ToList();
            Weathers = Enum.GetValues(typeof(TestWeather)).Cast<TestWeather>().Select(w => new ResolveTestChoice { Text = TestMenu.Words(w), Value = w }).ToList();
            Starts = new List<ResolveTestChoice> { new ResolveTestChoice { Text = "As the scenario" } }
                .Concat(TestMenu.Starts.Select(nm => new ResolveTestChoice { Text = $"{nm:0} nm", Value = nm })).ToList();
            Emcons = Enum.GetValues(typeof(TestEmcon)).Cast<TestEmcon>().Select(e => new ResolveTestChoice { Text = TestMenu.Words(e), Value = e }).ToList();
            _side = Sides.FirstOrDefault(c => Equals(c.Value, _last.PlayerSide)) ?? Sides[0];
            _weather = Weathers.First(c => Equals(c.Value, _last.Weather));
            _start = Starts.FirstOrDefault(c => _last.StartNm is double nm && c.Value is double v && Math.Abs(v - nm) < 1e-9) ?? Starts[0];
            _emcon = Emcons.First(c => Equals(c.Value, _last.Emcon));

            var benchmarks = new List<ResolveTestRow>();
            var ai = new List<ResolveTestRow>();
            var big = new List<ResolveTestRow>();
            foreach (TestEntry entry in TestMenu.Entries())
            {
                var row = new ResolveTestRow { Title = entry.Title, Why = "Fought on a copy: nothing of it reaches the campaign" };
                switch (entry.Kind)
                {
                    case TestKind.Benchmark:
                        BenchCase c = entry.Case;
                        row.Title = $"{c.Id}  {entry.Bench.Title}";
                        row.Detail = $"{c.Title} · {(c.StartNm is double nm ? $"starts {nm:0} nm" : "from its own places (S1c: the raid 300 nm off)")} · the game's {c.Year} data{(c.Launch ? "" : " · no air group aloft")}";
                        row.Ranges = string.Join(Environment.NewLine, TestMenu.Ranges(c).Select(r => $"· {r}"));
                        row.Why = "The approved set-up on the game's own data for its year, as the scoreboard: nothing reaches the campaign";
                        benchmarks.Add(row);
                        break;
                    case TestKind.AiBattle:
                        TestSetup setup = TestBattles.Resolve(sim.State, sim.Nav, entry.Scenario);
                        row.Available = setup.Refused == null;
                        row.Detail = setup.Refused == null ? $"At {TestBattles.Where(setup.Anchor)}; staged on a copy of the campaign as for play, then auto-resolved." : $"Not in this campaign: {setup.Refused}.";
                        if (!row.Available)
                            row.Why = $"Not in this campaign: {setup.Refused}";
                        ai.Add(row);
                        break;
                    case TestKind.BigBattle:
                        BigBattles.Build(entry.Big, sim.State.Definition, sim.Catalog, sim.State.Now, out string refused);
                        row.Available = refused == null;
                        row.Detail = refused == null ? $"{entry.Detail} No approved ranges." : $"Not in this campaign: {refused}.";
                        if (!row.Available)
                            row.Why = $"Not in this campaign: {refused}";
                        big.Add(row);
                        break;
                }
                TestEntry chosen = entry;
                row.WatchCommand = Command($"Auto-resolve test {entry.Id}: watch", () => Say(Watch(chosen)));
                row.RunCommand = Command($"Auto-resolve test {entry.Id}: 1,000 runs", () => Say(Run(chosen)));
            }
            BenchmarkRows = benchmarks;
            AiRows = ai;
            BigRows = big;
            Message = "WATCH fights one random seed of 0-999 in the battle viewer, with its action report; RUN 1,000 TIMES fights seeds 0-999 (the scoreboard's) "
                      + "into a statistics window. The options are the scenario's own unless changed: a benchmark judged against its approved ranges only "
                      + "on its own set-up (the side you command may change), else its ranges are for reference.";
        }

        public List<ResolveTestChoice> Sides { get; }
        public List<ResolveTestChoice> Weathers { get; }
        public List<ResolveTestChoice> Starts { get; }
        public List<ResolveTestChoice> Emcons { get; }

        private ResolveTestChoice _side, _weather, _start, _emcon;
        public ResolveTestChoice Side { get => _side; set { if (value != null && Set(ref _side, value)) Remember(); } }
        public ResolveTestChoice Weather { get => _weather; set { if (value != null && Set(ref _weather, value)) Remember(); } }
        public ResolveTestChoice Start { get => _start; set { if (value != null && Set(ref _start, value)) Remember(); } }
        public ResolveTestChoice Emcon { get => _emcon; set { if (value != null && Set(ref _emcon, value)) Remember(); } }

        public List<ResolveTestRow> BenchmarkRows { get; }
        public List<ResolveTestRow> AiRows { get; }
        public List<ResolveTestRow> BigRows { get; }

        private string _message;
        public string Message { get => _message; private set => Set(ref _message, value); }

        internal TestOptions Options => new TestOptions
        {
            PlayerSide = _side?.Value as string,
            Weather = _weather?.Value is TestWeather w ? w : TestWeather.Scenario,
            StartNm = _start?.Value as double?,
            Emcon = _emcon?.Value is TestEmcon e ? e : TestEmcon.Scenario,
        };

        private void Remember() => _last = Options;

        private void Say(string text)
        {
            if (text != null)
                Message = text;
        }

        // The test prepared with the options, or why not (logged when it threw).
        private (PreparedTest Test, string Why) Prepare(TestEntry entry)
        {
            try
            {
                PreparedTest test = TestMenu.Prepare(entry, Options, _sim, _yearCatalog);
                if (test.Refused != null)
                    return (null, $"{entry.Title}: {test.Refused}.");
                foreach (string note in test.Notes)
                    Plugin.Log.LogInfo($"Auto-resolve test: {note}.");
                return (test, null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Auto-resolve test {entry.Id}: not prepared: {e}");
                return (null, $"The test could not be prepared ({e.Message}); the log has more.");
            }
        }

        private string Watch(TestEntry entry)
        {
            var (test, why) = Prepare(entry);
            if (test == null)
                return why;
            int seed = Seeds.Next(BenchmarkScoring.Runs);
            Plugin.Log.LogInfo($"Auto-resolve test {entry.Id}: watching seed {seed}{(test.Changes.Count > 0 ? $" ({string.Join("; ", test.Changes)})" : "")}.");
            return _watch(test, seed) ?? $"Watching {entry.Id}, seed {seed}.";
        }

        private string Run(TestEntry entry)
        {
            var (test, why) = Prepare(entry);
            if (test == null)
                return why;
            return _run(test) ?? $"Running {entry.Id} 1,000 times (its window shows the statistics).";
        }

        public override void Refresh()
        {
        }
    }
}
