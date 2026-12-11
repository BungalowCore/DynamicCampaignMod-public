using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.UI.Kit;

namespace DynamicCampaignMod.UI.Cheats
{
    // (0.25, Battle AI overhaul, package G) The report of a Battle AI test battle, on the campaign map once it is over (CampaignUI.ShowAiTestReport,
    // from Game/Battle/AiTestBattles.TakeReport): how it was set up and ended, each commander's decisions counted (Core/BattleAI/AiTestLog),
    // the last lines of the battle AI's log, and the file with the whole of it. Read-only. Bound by AiTestReport.xaml.
    public sealed class AiTestReportViewModel : ViewModel
    {
        internal AiTestReportViewModel(AiTestReport report, Action close)
        {
            Title = report.Title;
            // ((0.25.0, the battle AI's first test) A classic battle or a fallback, first and in red.)
            Alerts = report.Alerts.ToList();
            AlertsVisibility = Alerts.Count > 0 ? Noesis.Visibility.Visible : Noesis.Visibility.Collapsed;
            Header = report.Header.ToList();
            Sections = report.Sections.Select(s => new InspectionSection { Heading = s.Heading, Lines = s.Lines }).ToList();
            Sections.Add(new InspectionSection { Heading = $"The battle AI's last {report.Last.Count} lines", Lines = report.Last.Count > 0 ? report.Last : new List<string> { "none" } });
            FileText = report.FilePath != null ? $"The whole log of the test: {report.FilePath}" : $"The log file could not be written ({report.FileProblem ?? "unknown"}); the game's log has every line.";
            CloseCommand = Command("Close the Battle AI test report", close);
        }

        public string Title { get; }
        public List<string> Alerts { get; }
        public Noesis.Visibility AlertsVisibility { get; }
        public List<string> Header { get; }
        public List<InspectionSection> Sections { get; }
        public string FileText { get; }
        public ICommand CloseCommand { get; }

        public override void Refresh()
        {
        }
    }
}
