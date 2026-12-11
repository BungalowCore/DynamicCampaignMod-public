using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Report
{
    // (Rework E3) The "While you were away" report (AwayReport.xaml), docked full height at the side as a fast-forward stops
    // (CampaignUI.FastForwardEnded, in place of the plain alert): Core/Sim/AwayReport read for the window. The headline in the tone of how bad
    // the stop is; each war will a bar with its start marked, its change; each section shown only when it has something; a quiet run, the stop
    // and one line. A battle's REPORT opens its full report (CampaignUI.OpenReport), greyed while a contact's screen is up (it waits for the
    // contact); Show on map centres the map on what stopped it; CLOSE.
    // ((Rework Q3.1: the away report on the paper too) As a naval message on the game's paper: NAVAL MESSAGE
    // and its precedence (IMMEDIATE for a bad stop or a warning), FM and the date-time group, SUBJ the span; what stopped it as a headline in
    // its ink; then its sections as the message's numbered paragraphs, numbered as they are shown: WAR WILL (the per-side bars, ours and theirs
    // in the shared brushes, drawn on the paper), BATTLES (n) with REPORT on each, LOSSES (each side's count and total, then each loss with the
    // game's symbol of its kind: the report's losses keep no unit type yet, Q3.2), BASES · SUPPLY · DELIVERIES; BT and its number. No colour of
    // its own (Kit/PaperStyles.xaml's inks and tones); the minus sign "−".
    public sealed class AwayReportViewModel : ViewModel
    {

        private readonly Func<bool> _contactOpen;
        private int _canOpen = -1;

        internal AwayReportViewModel(CampaignState state, IPaperPictures pictures, Strategy.IFleetPictures units, AwayReport report, Action<BattleReport> openReport, Func<bool> contactOpen,
                                     Action showOnMap, Action close)
        {
            _contactOpen = contactOpen;
            PaperImage = pictures?.Paper();
            // The message's head: the side's own (Core/Sim/OrderBriefing.Header), sent as it stopped.
            Briefing head = OrderBriefing.Header(state, state.PlayerSideId, "SITUATION", state.Now);
            bool urgent = report.StopSeverity == AwayReport.Severity.Bad || report.StopSeverity == AwayReport.Severity.Warning;
            Precedence = urgent ? NavalMessage.Immediate : NavalMessage.Priority;
            Department = head.Department ?? "";
            DepartmentVisibility = Shown(Department.Length > 0);
            FromLine = $"FM {head.From} · DTG {NavalMessage.Spaced(head.DateTimeGroup)}";
            Subject = $"SUBJ: SITUATION {report.Span} · FAST-FORWARD {report.Target}".ToUpperInvariant();
            Serial = $"#{NavalMessage.Serial($"away|{head.DateTimeGroup}|{report.StopHeadline}")}";
            StopHeadline = report.StopHeadline;
            Stop = report.Stop ?? "Stopped.";
            Tone = report.StopSeverity switch
            {
                AwayReport.Severity.Bad => "Bad",
                AwayReport.Severity.Good => "Good",
                AwayReport.Severity.Warning => "Warn",
                _ => "",
            };
            ShowCommand = Command("Away report: show on map", () => showOnMap?.Invoke());
            ShowVisibility = Shown(report.StopWhere != null);
            CloseCommand = Command("Away report: close", () => close?.Invoke());

            // The sections, numbered as they are shown.
            int section = 0;
            string Next(string title) => $"{++section}. {title}";

            WarWill = report.WarWill.Select(w =>
            {
                double delta = Math.Round(w.End - w.Start, 1);
                return new WillRow
                {
                    Side = (w.Ours ? $"{w.Side} (ours)" : w.Side).ToUpperInvariant(),
                    Ours = w.Ours,
                    Change = $"{Core.Sim.WarWill.Shown(w.Start)} → {Core.Sim.WarWill.Shown(w.End)}",
                    Delta = Minus(Core.Sim.WarWill.Signed(delta)),
                    // ((Q3.1) The bar takes the row's room left: its fill and its start mark as shares of it.)
                    FillShare = Share(w.EndShare), RestShare = Share(1 - Clamp(w.EndShare)),
                    MarkShare = Share(w.StartShare), MarkRest = Share(1 - Clamp(w.StartShare)),
                };
            }).ToList();
            WillCauses = report.WillCauses;
            WarWillVisibility = Shown(report.WarWillShown && WarWill.Count > 0);
            WarWillTitle = WarWillVisibility == Visibility.Visible ? Next("WAR WILL") : "";

            Battles = report.Battles.Select(b => new BattleRow
            {
                At = b.At,
                Line = b.Line,
                Consequences = string.Join("\n", b.Consequences.Select(c => "→ " + c)),
                ConsequencesVisibility = Shown(b.Consequences.Count > 0),
                OpenCommand = Command("Away report: open a battle report", () => openReport?.Invoke(b.Report)),
            }).ToList();
            // ((Rework M1a) In Career, the other commanders' battles in one line.)
            OthersLine = report.OthersLine;
            OthersVisibility = Shown(OthersLine != null);
            BattlesVisibility = Shown(Battles.Count > 0 || OthersLine != null);
            BattlesTitle = BattlesVisibility == Visibility.Visible ? Next($"BATTLES ({Battles.Count})") : "";

            OurLosses = report.OurCards.Select(l => Loss(pictures, units, l, true)).ToList();
            TheirLosses = report.TheirCards.Select(l => Loss(pictures, units, l, false)).ToList();
            OurLine = $"OURS: {report.OurCount}" + (string.IsNullOrEmpty(report.OurTotal) ? "" : $" · {report.OurTotal}");
            TheirLine = $"ENEMY, AS SEEN: {report.TheirCount}" + (string.IsNullOrEmpty(report.TheirTotal) ? "" : $" · {report.TheirTotal}");
            OurMore = report.OurMore > 0 ? $"and {report.OurMore} more (the battle reports)" : "";
            TheirMore = report.TheirMore > 0 ? $"and {report.TheirMore} more (the battle reports)" : "";
            OurMoreVisibility = Shown(OurMore.Length > 0);
            TheirMoreVisibility = Shown(TheirMore.Length > 0);
            LossesVisibility = Shown(report.OurCount + report.TheirCount > 0 || report.OurShippingT > 0 || report.TheirShippingT > 0);
            LossesTitle = LossesVisibility == Visibility.Visible ? Next("LOSSES") : "";

            Bases = report.Bases;
            BasesVisibility = Shown(Bases.Count > 0);
            Supply = report.Supply;
            SupplyVisibility = Shown(Supply.Count > 0);
            Deliveries = report.Deliveries;
            DeliveriesVisibility = Shown(Deliveries.Count > 0);
            RestVisibility = Shown(Bases.Count + Supply.Count + Deliveries.Count > 0);
            RestTitle = RestVisibility == Visibility.Visible ? Next("BASES · SUPPLY · DELIVERIES") : "";
            QuietVisibility = Shown(report.Quiet);
            QuietLine = report.Quiet ? Next("NO BATTLES, LOSSES, CAPTURES OR DELIVERIES.") : "";

            // ((Rework P7, package U) The last section: the run's reports, the warnings first, each with its grade chip and
            // date-time group; the rest counted.)
            IntelRows = report.Intel.Select(i => new IntelRow
            {
                Grade = i.Grade, Time = i.Time, Text = i.Text,
                GradeFill = ChipFill[Math.Max(0, Math.Min(2, i.Band))], GradeInk = ChipInk[Math.Max(0, Math.Min(2, i.Band))],
            }).ToList();
            IntelMore = report.IntelMore ?? "";
            IntelMoreVisibility = Shown(IntelMore.Length > 0);
            IntelVisibility = Shown(IntelRows.Count > 0);
            IntelTitle = IntelRows.Count > 0 ? Next($"INTELLIGENCE ({report.IntelCount})") : "";
            Refresh();
        }

        // ((Rework P7, package U) The grade chip's colours by band: the shared theme's, as the Intelligence window's (GameTheme.Grade: A-B
        // green, C sand, D-F grey-red), never a colour of its own.)
        private static Brush[] ChipFill => GameTheme.Grade.Fill;
        private static Brush[] ChipInk => GameTheme.Grade.Ink;

        private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

        private static double Clamp(double share) => Math.Max(0, Math.Min(1, share));

        // A share of a bar as a star column (a column of no share: none).
        private static GridLength Share(double share) => new GridLength((float)Clamp(share), GridUnitType.Star);

        // A figure's sign as the papers print it: the minus sign, not the hyphen.
        internal static string Minus(string signed) => signed != null && signed.StartsWith("-") ? "−" + signed.Substring(1) : signed;

        // ((Rework Q3.2, c6) The game's profile and flag where the loss's type is known, else the map's symbol of its kind.)
        private static LossRow Loss(IPaperPictures pictures, Strategy.IFleetPictures units, BattleLogs.LossCard card, bool ours)
        {
            ImageSource profile = card.UnitIni == null ? null : units?.Profile(card.UnitIni);
            return new LossRow
            {
                Profile = profile,
                Flag = card.Nation == null ? null : units?.Flag(card.Nation),
                Icon = profile == null ? pictures?.KindIcon(card.Kind, ours) : null,
                Line = string.IsNullOrEmpty(card.Class) || card.Class == card.Name ? card.Name : $"{card.Name}, {card.Class}",
            };
        }

        // The paper.
        public ImageSource PaperImage { get; }
        public string Precedence { get; }
        public string Department { get; }
        public Visibility DepartmentVisibility { get; }
        public string FromLine { get; }
        public string Subject { get; }
        public string Serial { get; }
        public string StopHeadline { get; }
        public string Stop { get; }
        // "Bad", "Good", "Warn" (Kit/PaperStyles.xaml's ToneInk); else the typewriter's black.
        public string Tone { get; }
        public ICommand ShowCommand { get; }
        public Visibility ShowVisibility { get; }
        public ICommand CloseCommand { get; }

        public string WarWillTitle { get; }
        public List<WillRow> WarWill { get; }
        public List<string> WillCauses { get; }
        public Visibility WarWillVisibility { get; }

        public string BattlesTitle { get; }
        public List<BattleRow> Battles { get; }
        public string OthersLine { get; }
        public Visibility OthersVisibility { get; }
        public Visibility BattlesVisibility { get; }

        public string LossesTitle { get; }
        public string OurLine { get; }
        public string TheirLine { get; }
        public List<LossRow> OurLosses { get; }
        public List<LossRow> TheirLosses { get; }
        public string OurMore { get; }
        public string TheirMore { get; }
        public Visibility OurMoreVisibility { get; }
        public Visibility TheirMoreVisibility { get; }
        public Visibility LossesVisibility { get; }

        public string RestTitle { get; }
        public Visibility RestVisibility { get; }
        public List<string> Bases { get; }
        public Visibility BasesVisibility { get; }
        public List<string> Supply { get; }
        public Visibility SupplyVisibility { get; }
        public List<string> Deliveries { get; }
        public Visibility DeliveriesVisibility { get; }
        public string QuietLine { get; }
        public Visibility QuietVisibility { get; }

        // ((Rework P7, package U) "5. INTELLIGENCE (n)".)
        public string IntelTitle { get; }
        public List<IntelRow> IntelRows { get; }
        public Visibility IntelVisibility { get; }
        public string IntelMore { get; }
        public Visibility IntelMoreVisibility { get; }

        // (For the tests: what a refresh made.)
        internal int Builds { get; private set; }

        // (A few times a second while open, WindowService.Tick.) The REPORT buttons greyed while a contact's screen is up: set only when that
        // changes.
        public override void Refresh()
        {
            int open = _contactOpen?.Invoke() == true ? 0 : 1;
            if (open == _canOpen)
                return;
            _canOpen = open;
            Builds++;
            for (int i = 0; i < Battles.Count; i++)
                Battles[i].CanOpen = open == 1;
        }

        public sealed class WillRow
        {
            public string Side { get; set; }
            public bool Ours { get; set; }
            public string Change { get; set; }
            public string Delta { get; set; }
            public GridLength FillShare { get; set; }
            public GridLength RestShare { get; set; }
            public GridLength MarkShare { get; set; }
            public GridLength MarkRest { get; set; }
        }

        public sealed class BattleRow : Observable
        {
            public string At { get; set; }
            public string Line { get; set; }
            public string Consequences { get; set; }
            public Visibility ConsequencesVisibility { get; set; }
            public ICommand OpenCommand { get; set; }

            private bool _canOpen = true;
            public bool CanOpen
            {
                get => _canOpen;
                set
                {
                    if (Set(ref _canOpen, value))
                        OnChanged(nameof(OpenTip));
                }
            }

            public string OpenTip => _canOpen ? "The full battle report" : "A contact's screen is open: settle the contact first, then open the report";
        }

        // ((Rework P7, package U) A report on the paper: its grade chip, its date-time group, its short text.)
        public sealed class IntelRow
        {
            public string Grade { get; set; }
            public Brush GradeFill { get; set; }
            public Brush GradeInk { get; set; }
            public string Time { get; set; }
            public string Text { get; set; }
        }

        // A loss on the paper: the game's symbol of its kind, its name and class.
        public sealed class LossRow
        {
            public object Icon { get; set; }
            public string Line { get; set; }
            public ImageSource Profile { get; set; }
            public ImageSource Flag { get; set; }
            public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
            public Visibility IconVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
            public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
