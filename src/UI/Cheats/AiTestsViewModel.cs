using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Battle;
using DynamicCampaignMod.UI.Kit;

namespace DynamicCampaignMod.UI.Cheats
{
    // A canned battle of the list: what it is, what it puts to work, where this campaign would fight it (or why it can't), and its
    // Day and Night buttons.
    public sealed class AiTestRow
    {
        public string Title { get; internal set; }
        public string Exercises { get; internal set; }
        public string Where { get; internal set; }
        public bool Available { get; internal set; }
        public string Why { get; internal set; }
        public ICommand DayCommand { get; internal set; }
        public ICommand NightCommand { get; internal set; }
    }

    // (0.25, Battle AI overhaul, package G) The Battle AI tests (the Options panel's developer tool, ModOptions.AiTestBattles): the canned
    // battles of Core/Sim/TestBattles, each resolved against the campaign as it stands, launched by day or night (CampaignUI.RunAiTest:
    // Game/Battle/AiTestBattles builds it on a copy of the campaign and plays it as any battle). Bound by AiTests.xaml.
    public sealed class AiTestsViewModel : ViewModel
    {
        // ((0.26, auto-resolve test menu: a second tab next to the AI dev battles in the same cheats/test panel) Two tabs: BATTLE
        // AI (these, played) and AUTO-RESOLVE (`autoResolve`: ResolveTestsViewModel), `resolveTab` the one shown first.)
        internal AiTestsViewModel(CampaignSim sim, Func<TestScenario, bool, string> run, Action close, ResolveTestsViewModel autoResolve = null, bool resolveTab = false)
        {
            Tabs = new TabStrip(("BATTLE AI", "The canned battles for the battle AI, played"), ("AUTO-RESOLVE", "Auto-resolve test battles: the benchmarks, the AI dev battles and big battles, watched or run 1,000 times"));
            if (resolveTab)
                Tabs.Choose(Tabs[1]);
            AutoResolve = autoResolve;
            CloseCommand = Command("Close the Battle AI tests", close);
            // ((0.25.0, the battle AI's first test) The battle AI unable to run with this game version: said at the top, its buttons off and
            // no test started (AiTestBattles.Blocked).)
            Warning = AiTestBattles.Unavailable();
            Rows = TestBattles.Scenarios.Concat(TestBattles.Specials).Select(s =>
            {
                TestSetup setup = TestBattles.Resolve(sim.State, sim.Nav, s);
                // ((Package L2) A scenario played from the other side lists its sides as the test has them.)
                string side(bool player) => string.Join(", ", s.Groups.Where(g => TestBattles.PlayerOf(sim.State, s, g.Side) == player).Select(g => g.Name)
                    .Concat(s.Fields.Where(f => TestBattles.PlayerOf(sim.State, s, f.Side) == player && setup.Fields.ContainsKey(f)).Select(f => $"{f.Name} at {setup.Fields[f].Field.name}")));
                return new AiTestRow
                {
                    Title = s.Title,
                    Exercises = $"{TestBattles.TextsFor(sim.State, s).Exercises} Watch: {TestBattles.TextsFor(sim.State, s).Watch}",
                    Available = setup.Refused == null && Warning == null,
                    Why = Warning ?? (setup.Refused == null ? "Fought on a copy of the campaign; nothing of it reaches the campaign" : $"Not in this campaign: {setup.Refused}"),
                    Where = setup.Refused == null ? $"At {TestBattles.Where(setup.Anchor)}. Yours: {side(true)}. The computer's: {side(false)}." : $"Not in this campaign: {setup.Refused}.",
                    DayCommand = Command($"Battle AI test {s.Id} by day", () => Say(run(s, false))),
                    NightCommand = Command($"Battle AI test {s.Id} at night", () => Say(run(s, true))),
                };
            }).ToList();
            Message = AiTestBattles.Blocked() ?? "Each battle is fought on a copy of the campaign: no losses, renown or stocks come back. After its debrief's Exit, a report of the battle AI's decisions opens here on the map.";
        }

        public TabStrip Tabs { get; }
        public PanelTab AiTab => Tabs[0];
        public PanelTab ResolveTab => Tabs[1];
        public ResolveTestsViewModel AutoResolve { get; }
        public List<AiTestRow> Rows { get; }
        public ICommand CloseCommand { get; }
        public string Warning { get; }
        public Noesis.Visibility WarningVisibility => Warning != null ? Noesis.Visibility.Visible : Noesis.Visibility.Collapsed;

        private string _message;
        public string Message { get => _message; private set => Set(ref _message, value); }

        private void Say(string text)
        {
            if (text != null)
                Message = text;
        }

        public override void Refresh()
        {
        }
    }
}
