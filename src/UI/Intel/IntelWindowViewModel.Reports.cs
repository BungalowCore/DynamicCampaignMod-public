using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Intel
{
    // (Rework O6: REPORTS) The graded log, newest first: the NATO grade chip (A-B green, C sand, D-F grey-red),
    // the time, the kind, the source, the report; a low grade (D-F or 4-6) dashed, grey and italic with its UNVERIFIED stamp; a
    // prisoner's report marked. Left: what to show (the kinds, a grade floor, unverified hidden) and how reports are graded. Right: the selected
    // report as the naval message it came in, on the campaign's own message paper (Kit/PaperArt, Core/Sim/NavalMessage: IntelBoard.MessageOf),
    // and what it put on the map, Show. The reports' list is virtualised (only the cards on screen are made): up to 200 are kept.
    public sealed partial class IntelWindowViewModel
    {
        public ObservableCollection<ReportRow> Reports { get; } = new ObservableCollection<ReportRow>();
        public List<IntelTick> ReportKinds { get; } = new List<IntelTick>();
        public List<IntelChoice> GradeFloors { get; } = new List<IntelChoice>();
        public List<KeyLine> ReliabilityKey { get; } = new List<KeyLine>();
        public List<KeyLine> CredibilityKey { get; } = new List<KeyLine>();
        public List<KeyLine> GradeKey { get; } = new List<KeyLine>();
        private int _floor = 6;
        private bool _hideUnverified;
        private string _selectedReport;

        public bool HideUnverified
        {
            get => _hideUnverified;
            set
            {
                if (Set(ref _hideUnverified, value))
                    SyncReports();
            }
        }

        private string _reportsLine, _reportsNone;
        public string ReportsLine { get => _reportsLine; private set => Set(ref _reportsLine, value); }
        public string ReportsNone { get => _reportsNone; private set { if (Set(ref _reportsNone, value)) OnChanged(nameof(ReportsNoneVisibility)); } }
        public Visibility ReportsNoneVisibility => IntelInk.Shown(!string.IsNullOrEmpty(_reportsNone));
        public string GradingNote => "A report never gives a firm contact: a group at sea becomes a graded area on the map, a land offensive a graded arrow on the front. Any grade can be wrong, one in four at C3 and more below it, or a deception. Prisoners from search and rescue sometimes talk (rare).";

        private void MakeReports()
        {
            foreach (ReportKind kind in new[] { ReportKind.GroupAtSea, ReportKind.BaseActivity, ReportKind.LandOffensive, ReportKind.Dossier, ReportKind.Intention })
                ReportKinds.Add(new IntelTick { Name = IntelBoard.KindName(kind), Kind = kind, Changed = SyncReports });
            ReportKinds.Add(new IntelTick { Name = "Prisoners (SAR)", Prisoners = true, Changed = SyncReports });
            // ((Rework P7, package U) The peaks' and landings' warnings, a tick of their own, last.)
            ReportKinds.Add(new IntelTick { Name = "Warnings", Warnings = true, Changed = SyncReports });
            foreach (var (name, floor) in new[] { ("All", 6), ("B2", 1), ("C3", 2), ("D4", 3) })
                GradeFloors.Add(new IntelChoice { Name = name, Key = floor.ToString(), On = floor == _floor, Command = Command($"INTEL grade floor {name}", () => Floor(floor)),
                    Tip = floor == 6 ? "Every report" : $"Only reports graded {name} or better" });
            for (int i = 0; i < 6; i++)
            {
                ReliabilityKey.Add(new KeyLine { Key = ((char)('A' + i)).ToString(), Text = IntelBoard.ReliabilityWords[i] });
                CredibilityKey.Add(new KeyLine { Key = (i + 1).ToString(), Text = IntelBoard.CredibilityWords[i] });
            }
            GradeKey.Add(Grades.Key("B2", "A1 to B2: almost always right"));
            GradeKey.Add(Grades.Key("C3", "C3: about one in four is wrong"));
            GradeKey.Add(Grades.Key("D4", "D4 to F6: often wrong or vague"));
            MessageShowCommand = Command("INTEL: show the report's area", () =>
            {
                if (ReportLine(_selectedReport) is IntelBoard.ReportLine line && line.Area is GeoPoint at)
                {
                    ShowOnMap(at);
                    Light(line.Kind == ReportKind.LandOffensive, line.PlotKey);
                }
            });
            MarkAllReadCommand = Command("INTEL: mark all read", MarkAllRead);
            MessageDossierCommand = Command("INTEL: the report's commander", () =>
            {
                if (ReportLine(_selectedReport) is IntelBoard.ReportLine line && line.PersonId != 0)
                    OpenDossier(line.PersonId);
            });
            PaperImage = null;
        }

        private void Floor(int floor)
        {
            _floor = floor;
            foreach (IntelChoice c in GradeFloors)
                c.On = c.Key == floor.ToString();
            SyncReports();
        }

        private IntelBoard.ReportLine ReportLine(string key) => key == null ? null : _reportLines.FirstOrDefault(r => r.Key == key);

        private bool Shows(IntelBoard.ReportLine r)
        {
            IntelTick kind = r.Warning != WarningKind.None ? ReportKinds.First(t => t.Warnings)
                : r.Prisoner ? ReportKinds.First(t => t.Prisoners) : ReportKinds.FirstOrDefault(t => t.Kind == r.Kind);
            return (kind == null || kind.On) && r.Level <= _floor && !(_hideUnverified && r.Unverified);
        }

        private void SyncReports()
        {
            foreach (IntelTick t in ReportKinds)
                t.Count = (t.Warnings ? _reportLines.Count(r => r.Warning != WarningKind.None) : t.Prisoners ? _reportLines.Count(r => r.Prisoner)
                    : _reportLines.Count(r => r.Kind == t.Kind && !r.Prisoner && r.Warning == WarningKind.None)).ToString();
            List<IntelBoard.ReportLine> shown = _reportLines.Where(Shows).ToList();
            // ((Front AI FA7) A report never changes once made, but for a land offensive's arrow, read again each hour.)
            RowSync.Sync(Reports, shown, r => r.Key, r => r.Key, MakeReport, (row, r) =>
            {
                row.AreaLabel = r.AreaLabel ?? "";
                row.ArrowOpacity = r.ArrowOpacity;
            });
            // (The day's heading over the first card of each day, as listed.)
            string day = null;
            for (int i = 0; i < Reports.Count; i++)
            {
                string d = shown[i].Day;
                Reports[i].Day = d != day ? d : null;
                day = d;
            }
            int today = _reportLines.Count(r => r.At.Date == _sim.State.Now.Date);
            ReportsLine = $"newest first · {today} today · about 2-4 a day, more while the enemy is busy";
            ReportsNone = !_sim.State.Definition.fogOfWar ? "The fog of war is off: no intelligence reports."
                : _reportLines.Count == 0 ? "No report yet: about 2-4 come in a day." : shown.Count == 0 ? "No report matches." : "";
            if (_selectedReport == null || shown.All(r => r.Key != _selectedReport))
                _selectedReport = shown.FirstOrDefault()?.Key;
            foreach (ReportRow row in Reports)
            {
                row.Selected = row.Key == _selectedReport;
                row.Unread = row.Id > _markFrom;
            }
            FillMessage();
        }

        // ((Unread markers and Mark all read) The REPORTS tab shown: what was unread is marked (red dot) for as long as
        // the tab stays shown, and is read from now on (SideReports.ReadThrough, saved); Mark all read takes the markers off at once.
        private int _markFrom = int.MaxValue;

        private void SeeReports()
        {
            _markFrom = IntelBoard.ReadThrough(_sim.State);
            IntelBoard.MarkRead(_sim.State);
        }

        public ICommand MarkAllReadCommand { get; private set; }

        private void MarkAllRead()
        {
            IntelBoard.MarkRead(_sim.State);
            _markFrom = IntelBoard.ReadThrough(_sim.State);
            foreach (ReportRow row in Reports)
                row.Unread = false;
            Header(_sim.State);
        }

        // (A report never changes once made: its card is made once, kept by its id.)
        private ReportRow MakeReport(IntelBoard.ReportLine r)
        {
            int band = r.Band;
            bool land = r.Kind == ReportKind.LandOffensive;
            var row = new ReportRow
            {
                LandPlan = land, PlotKey = r.PlotKey, ArrowVisibility = IntelInk.Shown(land), ArrowOpacity = r.ArrowOpacity, ArrowDashes = land && r.Level >= 3 ? "2,4" : null, ShowLabel = land ? "Show on map" : "Show",
                KindPlainVisibility = IntelInk.Shown(!land), KindWarnVisibility = IntelInk.Shown(land),
                Key = r.Key, Id = r.Id, At = r.Area, PersonId = r.PersonId, Grade = r.Grade, GradeFill = IntelInk.GradeFill[band], GradeInk = IntelInk.GradeInk[band], GradeEdge = IntelInk.GradeEdge[band],
                When = r.When, KindName = r.KindName.ToUpperInvariant(), SourceName = r.SourceName, Text = r.Text, Unverified = r.Unverified,
                TextInk = r.Unverified ? IntelInk.Unverified : IntelInk.Highlight, TextStyle = r.Unverified ? FontStyle.Italic : FontStyle.Normal,
                AreaLabel = r.AreaLabel ?? "", PrisonerVisibility = IntelInk.Shown(r.Prisoner),
                // ((Rework P7, package U, view 1) A warning: the red WARNING tag before its kind's.)
                WarningVisibility = IntelInk.Shown(r.Warning != WarningKind.None),
            };
            row.SelectCommand = Command("INTEL: select a report", () => SelectReport(row.Key));
            row.ShowCommand = Command("INTEL: show a report's area", () =>
            {
                if (row.At is GeoPoint at)
                {
                    ShowOnMap(at);
                    Light(row.LandPlan, row.PlotKey);
                }
            });
            row.DossierCommand = Command("INTEL: a report's commander", () => OpenDossier(row.PersonId));
            return row;
        }

        // ((Front AI FA7, Show on map: the Map opened on its arrow) The arrow a report put on the map, lit there (CampaignUI.PickLandPlan).
        internal System.Action<string> PickArrow;

        private void Light(bool land, string key)
        {
            if (land)
                PickArrow?.Invoke(key);
        }

        // ((Front AI FA7) An arrow clicked: its report picked in the REPORTS tab, the window just opened (CampaignUI.OpenIntelReport).
        internal void OpenReport(int id)
        {
            _selectedReport = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _dirty = true;
            if (_tab != 1)
                ChooseTab(1);
            else
                Refresh();
        }

        private void SelectReport(string key)
        {
            _selectedReport = key;
            foreach (ReportRow row in Reports)
                row.Selected = row.Key == key;
            FillMessage();
        }

        // --- The selected report's naval message -------------------------------------------------------------------------------------------

        private string _messageFor;
        private bool _messageShown;
        private IntelBoard.Message _message;
        private TextureSource _paper;
        public TextureSource PaperImage { get => _paper; private set => Set(ref _paper, value); }
        public Visibility MessageVisibility => IntelInk.Shown(_messageShown);
        public Visibility NoMessageVisibility => IntelInk.Shown(!_messageShown);
        internal IntelBoard.Message Message { get => _message; private set => _message = value; }
        public string MsgDepartment => _message?.Department;
        public string MsgBanner => _message?.Banner;
        public string MsgPrecedence => _message?.Precedence;
        public string MsgPrecedenceLine => _message?.PrecedenceLine;
        public string MsgRouting => _message?.Routing;
        public string MsgFrom => _message?.From;
        public string MsgTo => _message?.To;
        public string MsgInfo => _message?.Info;
        public string MsgSubject => _message?.Subject;
        public string MsgClassification => _message?.Classification;
        public string MsgNumber => _message?.Number;
        public string MsgSender => _message?.Sender;
        public string MsgStamp => _message?.Stamp;
        public List<string> MsgParagraphs => _message?.Paragraphs;
        private string _msgFooter, _msgFooterNote, _msgSecond;
        private bool _msgCanShow, _msgCanDossier;
        public string MsgFooter { get => _msgFooter; private set => Set(ref _msgFooter, value); }
        public string MsgFooterNote { get => _msgFooterNote; private set => Set(ref _msgFooterNote, value); }
        public bool MsgCanShow { get => _msgCanShow; private set { if (Set(ref _msgCanShow, value)) OnChanged(nameof(MsgShowVisibility)); } }
        public Visibility MsgShowVisibility => IntelInk.Shown(_msgCanShow);
        public bool MsgCanDossier { get => _msgCanDossier; private set { if (Set(ref _msgCanDossier, value)) OnChanged(nameof(MsgDossierVisibility)); } }
        public Visibility MsgDossierVisibility => IntelInk.Shown(_msgCanDossier);
        public string MsgSecond { get => _msgSecond; private set => Set(ref _msgSecond, value); }
        private string _msgShowLabel = "Show";
        public string MsgShowLabel { get => _msgShowLabel; private set => Set(ref _msgShowLabel, value); }
        public ICommand MessageShowCommand { get; private set; }
        public ICommand MessageDossierCommand { get; private set; }

        private void FillMessage()
        {
            IntelBoard.ReportLine line = ReportLine(_selectedReport);
            bool shown = line != null;
            if (shown != _messageShown)
            {
                _messageShown = shown;
                OnChanged(nameof(MessageVisibility));
                OnChanged(nameof(NoMessageVisibility));
            }
            // ((Front AI FA7) Show on map only while the arrow is there: it can go while its message stands open.)
            bool canShow = line != null && line.Area.HasValue && (line.Kind != ReportKind.LandOffensive || line.ArrowOpacity > 0);
            if (line == null || line.Key == _messageFor)
            {
                MsgCanShow = canShow;
                return;
            }
            _messageFor = line.Key;
            // (The game's paper, read once and kept while the campaign screen is up: Kit/PaperArt.)
            PaperImage ??= PaperArt.Picture();
            Message = IntelBoard.MessageOf(_sim.State, line);
            foreach (string name in new[] { nameof(MsgDepartment), nameof(MsgBanner), nameof(MsgPrecedence), nameof(MsgPrecedenceLine), nameof(MsgRouting), nameof(MsgFrom), nameof(MsgTo),
                         nameof(MsgInfo), nameof(MsgSubject), nameof(MsgClassification), nameof(MsgNumber), nameof(MsgSender), nameof(MsgStamp), nameof(MsgParagraphs) })
                OnChanged(name);
            bool land = line.Kind == ReportKind.LandOffensive;
            // ((Rework P7, package U, view 1) A peak's warning: "On the map: the Norwegian Sea, graded C3", its note IntelBoard.PeakNote.)
            MsgFooter = line.Warning == WarningKind.Peak ? IntelBoard.PeakFooter(line)
                : land ? LandPlans.OnTheMap(line.LandPlan, line.Place, line.Grade, line.Unverified)
                : line.HasArea && line.AreaNm > 0 ? $"On the map: area {line.AreaName}, graded {line.Grade}" : line.HasArea ? $"On the map: {line.AreaLabel}" : line.Kind == ReportKind.Dossier ? "In the commander's dossier" : "Nothing on the map";
            // (("On the map: area R-1, graded E5" twice, one over the other) The note under it without the
            // line it repeats: "A 120 nm circle in its grade's colour for 12 h".
            string note = _message.Footer;
            if (note != null && MsgFooter != null && note.StartsWith(MsgFooter + ", ", System.StringComparison.Ordinal) && note.Length > MsgFooter.Length + 3)
                note = char.ToUpperInvariant(note[MsgFooter.Length + 2]) + note.Substring(MsgFooter.Length + 3);
            MsgFooterNote = note;
            MsgShowLabel = land ? "Show on map" : "Show";
            MsgCanShow = canShow;
            MsgCanDossier = line.PersonId != 0;
            MsgSecond = "Commander's dossier";
        }
    }
}
