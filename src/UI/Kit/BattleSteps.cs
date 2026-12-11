using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework Q3.4) The steps of the battle flow, in order.
    public enum BattleStepKind
    {
        None = -1,
        Contact,
        Deploy,
        Odds,
        Battle,
        Report,
    }

    // ((Rework Q3.4) One step of the strip: its number, its name, "Passed", "Current" or "Coming" (Kit/StepStrip.xaml's triggers).)
    public sealed class BattleStep : Observable
    {
        internal BattleStep(int number, string name, bool last)
        {
            Number = number.ToString();
            Name = name;
            NextVisibility = last ? Visibility.Collapsed : Visibility.Visible;
        }

        private string _state = BattleSteps.Coming;
        public string Number { get; }
        public string Name { get; }
        // (The chevron after every step but the last.)
        public Visibility NextVisibility { get; }
        public string State
        {
            get => _state;
            internal set
            {
                // (The constants' own strings: compared by reference, nothing allocated.)
                if (ReferenceEquals(_state, value))
                    return;
                _state = value;
                OnChanged(nameof(State));
                OnChanged(nameof(NumberVisibility));
                OnChanged(nameof(TickVisibility));
            }
        }
        // (A step passed shows its tick in place of its number.)
        public Visibility NumberVisibility => ReferenceEquals(_state, BattleSteps.Passed) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility TickVisibility => ReferenceEquals(_state, BattleSteps.Passed) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((Rework Q3.4) The step strip of the battle flow (Kit/StepStrip.xaml), the same on every step: where and when, the five steps, "clock held".
    // CampaignUI.UpdateSteps asks Of which step is up and tells it to Show each tick (4 times a second, paused or not): nothing is told and nothing
    // allocated unless the step, the line or the hold changed.
    public sealed class BattleSteps : Observable
    {
        // The strip's height (Kit/StepStrip.xaml) in the content's units: what the flow's windows leave for it (AutoResolveViewModel.StepRoom, the
        // contact's window its top margin, the report and the viewer in CampaignUI).
        public const double Height = 34;

        internal const string Passed = "Passed", Current = "Current", Coming = "Coming";

        public List<BattleStep> Steps { get; } = new List<BattleStep>(5)
        {
            new BattleStep(1, "CONTACT", false), new BattleStep(2, "DEPLOY", false), new BattleStep(3, "ODDS", false), new BattleStep(4, "BATTLE", false), new BattleStep(5, "REPORT", true),
        };

        private string _line = "";
        private bool _shown, _held;
        private BattleStepKind _step = BattleStepKind.None;

        public string Line { get => _line; private set => Set(ref _line, value ?? ""); }
        public Visibility Visibility => _shown ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HeldVisibility => _held ? Visibility.Visible : Visibility.Collapsed;
        // The step lit.
        public BattleStepKind Step => _step;

        // Which step is up: the viewer over all (its Report tab the Report step), then the report of this flow, the odds, then the contact's window
        // by its tab. None outside a battle flow (a report reopened from the history, a test battle watched: `viewer` false).
        public static BattleStepKind Of(bool viewer, bool viewerReport, bool report, bool odds, bool scene, bool deployTab) =>
            viewer ? (viewerReport ? BattleStepKind.Report : BattleStepKind.Battle)
            : report ? BattleStepKind.Report
            : odds ? BattleStepKind.Odds
            : scene ? (deployTab ? BattleStepKind.Deploy : BattleStepKind.Contact)
            : BattleStepKind.None;

        // "CONTACT OFF DANJO GUNTO · 7 JUN 13:48Z".
        public static string LineOf(string title, DateTime at) => $"{title} · {TimeText.At(at)}".ToUpperInvariant();

        // The line of a report that is the flow's last step: the contact's own while that contact is the one it reports ("LANDING AT SASEBO · ..."); of a
        // played battle back from the game, whose screen is gone, made from the report.
        internal static string ReportLine(BattleReport report, int flowEngagement, string contactLine) =>
            report.EngagementId == flowEngagement ? contactLine : LineOf($"Contact {report.Where}", report.At);

        // The line for the step up: the open report's on its window's Report step, whatever contact opened behind it; else the contact's.
        internal static string LineFor(BattleStepKind step, bool viewer, string reportLine, string contactLine) =>
            step == BattleStepKind.Report && !viewer ? reportLine : contactLine;

        // The strip as it is now.
        internal void Show(BattleStepKind step, string line, bool held)
        {
            if (!ReferenceEquals(_line, line))
                Line = line;
            if (held != _held)
            {
                _held = held;
                OnChanged(nameof(HeldVisibility));
            }
            if (step != _step)
            {
                _step = step;
                for (int i = 0; i < Steps.Count; i++)
                    Steps[i].State = i < (int)step ? Passed : i == (int)step ? Current : Coming;
            }
            bool shown = step != BattleStepKind.None;
            if (shown != _shown)
            {
                _shown = shown;
                OnChanged(nameof(Visibility));
            }
        }
    }
}
