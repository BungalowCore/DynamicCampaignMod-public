using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Command;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Start;
using Noesis;

namespace DynamicCampaignMod.UI.Honours
{
    // ((Rework M1g-2: the Career panel as the game's service record) The Career panel, opened
    // from the player's portrait and name in the top bar, laid out as the game's linear campaign's SERVICE RECORD: on the left his nation's
    // flag and his navy's emblem (the game's pictures: Kit/GamePictures), the nation and the navy, the campaign record (label and figure), the
    // posts held; at the top his large portrait (the mod's), "Commander" over his name, his character and reputation, his command, and on the
    // right his rank with the game's insignia (the mod's drawn board where the game has none), clearly the one he holds; under them the game's
    // ribbon rack (each ribbon in its slot, "x2" when held more than once, a click opens its citation); then the mod's additions: the service log
    // (every award, promotion, relief and post, newest first; an award's line opens its citation), the latest citation with its medal, the
    // promotions and reliefs, and CONTINUE. Career: the promotion points towards the next rank ("next: <rank>", the points to it, today's);
    // Theatre Commander: the awards' points alone, no next rank (as before). Read again when the record changes. Its medal and ribbon pictures
    // are its own (MedalArt, released when it closes). Bound by CareerPanel.xaml.
    public sealed class CareerPanelViewModel : ViewModel
    {
        public const string Owner = "careerPanel";
        // ((Rework M1f-3) The portrait at the Options' portrait size (Core/Sim/UiScaling), read as the panel opens.)
        // ((The Service Record made larger) 260 x 347 at the Admiralty window's size.)
        // (255 x 340 at the Admiralty window's full size, the ribbons 166 x 46, the bar 430: RecordSizes, by the window's width.)
        private readonly double _portraitFactor = UiScaling.PortraitFactor(Game.Session.ModOptions.Current.PortraitSize);
        private RecordSizes _sizes = new RecordSizes(Strategy.StripWindowViewModel.MostWidth, Strategy.StripWindowViewModel.MostHeight);
        public RecordSizes Sizes { get => _sizes; private set => Set(ref _sizes, value); }
        public const int LatestMedalSide = 240;

        // (The window's size: the strip windows' (the Admiralty's, INTEL's sizes), by the host each tick; not
        // the player's to resize (a remembered 1157 x 600 was the "too small" of the first Career test).
        private double _viewWidth = Strategy.StripWindowViewModel.MostWidth, _viewHeight = Strategy.StripWindowViewModel.MostHeight;
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        private readonly CampaignSim _sim;
        private readonly Action<Award> _open;
        private readonly string _modFolder, _mineFolder;
        private string _signature;

        internal CareerPanelViewModel(CampaignSim sim, Action<Award> openCitation, Action close, string modFolder, string mineFolder)
        {
            _sim = sim;
            _open = openCitation;
            _modFolder = modFolder;
            _mineFolder = mineFolder;
            ReadLatestCommand = Command("Read the latest citation (Career panel)", () =>
            {
                if (_sim.State.Service?.Awards.LastOrDefault() is Award latest)
                    _open(latest);
            });
            ContinueCommand = Command("Close the Career panel", close);
            // (At the Options' portrait size from the first look, should the host already give the full window.)
            _sizes = new RecordSizes(ViewWidth, ViewHeight, _portraitFactor);
            Refresh();
        }

        // --- The left column: nation and navy, the campaign record, the posts held ---
        public TextureSource NationFlag { get => _flag; private set => Set(ref _flag, value); }
        public TextureSource NavyEmblem { get => _emblem; private set { if (Set(ref _emblem, value)) OnChanged(nameof(EmblemVisibility)); } }
        public Visibility EmblemVisibility => NavyEmblem != null ? Visibility.Visible : Visibility.Collapsed;
        public string NationName { get => _nation; private set => Set(ref _nation, value); }
        public string NavyName { get => _navy; private set => Set(ref _navy, value); }
        public List<RecordLine> Figures { get => _figures; private set => Set(ref _figures, value); }
        public List<RecordLine> Posts { get => _posts; private set { if (Set(ref _posts, value)) OnChanged(nameof(NoPostsVisibility)); } }
        public Visibility NoPostsVisibility => Posts == null || Posts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // --- The header: portrait, name, character, command; the rank ---
        public PortraitTile Portrait { get; } = new PortraitTile();
        public string Name { get => _name; private set => Set(ref _name, value); }
        public string CharacterLine { get => _character; private set => Set(ref _character, value); }
        public string CharacterTip { get => _characterTip; private set => Set(ref _characterTip, value); }
        public string Reputation { get => _reputation; private set => Set(ref _reputation, value); }
        public string CommandLabel => "Command";
        public string CommandLine { get => _command; private set => Set(ref _command, value); }
        public string RankName { get => _rank; private set => Set(ref _rank, value); }
        public string RankTip { get => _rankTip; private set => Set(ref _rankTip, value); }
        public TextureSource RankInsignia { get => _insignia; private set { if (Set(ref _insignia, value)) { OnChanged(nameof(InsigniaVisibility)); OnChanged(nameof(BoardVisibility)); } } }
        public Visibility InsigniaVisibility => RankInsignia != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BoardVisibility => RankInsignia == null ? Visibility.Visible : Visibility.Collapsed;
        public Geometry BoardMarks { get => _board; private set => Set(ref _board, value); }

        // --- The points: towards the next rank (Career), the awards' record (Theatre Commander) ---
        public string PointsLabel => Career.On(_sim.State) ? "Promotion points" : "Points from awards";
        public string PointsValue { get => _pointsValue; private set => Set(ref _pointsValue, value); }
        public string PointsNeed { get => _pointsNeed; private set => Set(ref _pointsNeed, value); }
        public Visibility ProgressVisibility { get => _progressVisibility; private set => Set(ref _progressVisibility, value); }
        public double ProgressWidth { get => _progress; private set => Set(ref _progress, value); }
        public string NextRank { get => _nextRank; private set => Set(ref _nextRank, value); }
        public TextureSource NextInsignia { get => _nextInsignia; private set { if (Set(ref _nextInsignia, value)) OnChanged(nameof(NextInsigniaVisibility)); } }
        public Visibility NextInsigniaVisibility => NextInsignia != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NextVisibility { get => _nextVisibility; private set => Set(ref _nextVisibility, value); }
        public string Today { get => _today; private set => Set(ref _today, value); }
        public string NextLine { get => _nextLine; private set => Set(ref _nextLine, value); }
        public string ProgressNote { get => _note; private set => Set(ref _note, value); }
        // ((Time in the rank) "Not before 4 Jun: 3 days as Captain", while his days in the rank are not served.)
        public string WaitLine { get => _waitLine; private set { if (Set(ref _waitLine, value)) OnChanged(nameof(WaitVisibility)); } }
        public Visibility WaitVisibility => string.IsNullOrEmpty(WaitLine) ? Visibility.Collapsed : Visibility.Visible;

        // --- The ribbon rack ---
        public List<RibbonModel> Ribbons { get => _ribbons; private set { if (Set(ref _ribbons, value)) OnChanged(nameof(NoRibbonsVisibility)); } }
        public Visibility NoRibbonsVisibility => Ribbons == null || Ribbons.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string RackNote { get => _rackNote; private set => Set(ref _rackNote, value); }

        // --- The service log, the latest citation, promotions and reliefs ---
        public List<LogRow> Log { get => _log; private set { if (Set(ref _log, value)) OnChanged(nameof(NoLogVisibility)); } }
        public Visibility NoLogVisibility => Log == null || Log.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string LatestName { get => _latestName; private set { if (Set(ref _latestName, value)) { OnChanged(nameof(LatestVisibility)); OnChanged(nameof(NoLatestVisibility)); } } }
        public string LatestDate { get => _latestDate; private set => Set(ref _latestDate, value); }
        public string LatestDeed { get => _latestDeed; private set => Set(ref _latestDeed, value); }
        // Who signed it: his superior by name and office, else the office.
        public string LatestSigned { get => _latestSigned; private set => Set(ref _latestSigned, value); }
        public TextureSource LatestMedal { get => _latestMedal; private set { if (Set(ref _latestMedal, value)) OnChanged(nameof(LatestMedalVisibility)); } }
        public Visibility LatestMedalVisibility => LatestMedal != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LatestVisibility => LatestName != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoLatestVisibility => LatestName == null ? Visibility.Visible : Visibility.Collapsed;
        public List<RecordLine> Events { get => _events; private set { if (Set(ref _events, value)) OnChanged(nameof(EventsVisibility)); } }
        // The promotions and reliefs only once there is one: the citation has the box to itself until then.
        public Visibility EventsVisibility => Events != null && Events.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ReadLatestCommand { get; }
        public ICommand ContinueCommand { get; }

        private TextureSource _flag, _emblem, _insignia, _nextInsignia, _latestMedal;
        private string _nation, _navy, _name, _character, _characterTip, _reputation, _command, _rank, _rankTip, _pointsValue, _pointsNeed, _nextRank, _today,
            _nextLine, _note, _rackNote, _latestName, _latestDate, _latestDeed, _latestSigned, _waitLine;
        private Visibility _progressVisibility = Visibility.Visible, _nextVisibility = Visibility.Visible;
        private Geometry _board;
        private double _progress;
        private List<RecordLine> _figures, _posts, _events;
        private List<RibbonModel> _ribbons;
        private List<LogRow> _log;
        private int? _shipsPost;
        private long _shipsMinute = -1;
        private int _postShips;

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            // (The window's size by the host, as the strip windows': two numbers a tick.)
            var (viewWidth, viewHeight) = Strategy.StripWindowViewModel.Sizes(WindowService.HostSize().Width, WindowService.ContentMaxHeight(), UiScale.Factor);
            if (viewWidth != ViewWidth || viewHeight != ViewHeight)
            {
                ViewWidth = viewWidth;
                ViewHeight = viewHeight;
                Sizes = new RecordSizes(viewWidth, viewHeight, _portraitFactor);
            }
            ServiceRecord record = state.Service ?? new ServiceRecord();
            PlayerCharacter player = PlayerCommander.Of(state);
            int rank = PlayerCommander.RankIndex(state);
            CommandNode post = Career.PlayerNode(state);
            int today = Awards.PointsToday(state);
            // ((Rework M1g-3, M1g-2) With the post's ship count: the Command line's "4 ships" follows a loss or a reinforcement; counted
            // again only when the post changed or once a game minute (it walks the post's tree).)
            long minute = state.Now.Ticks / TimeSpan.TicksPerMinute;
            if (post?.Id != _shipsPost || minute != _shipsMinute)
            {
                _shipsPost = post?.Id;
                _shipsMinute = minute;
                _postShips = Career.PostShips(state, post);
            }
            string signature = $"{record.Awards.Count}|{record.Awards.Count(a => a.Shown)}|{record.Battles}|{record.ShipsSunk}|{record.ShipsLost}|{record.AircraftDowned}|{record.AircraftLost}"
                               + $"|{record.Posts.Count}|{record.Events.Count}|{rank}|{post?.Id}|{_postShips}|{player?.Name}|{player?.Portrait}"
                               + $"|{Promotions.Points(state)}|{state.CareerProgress?.Papers.Count}|{today}|{state.Now.Date:yyyyMMdd}"
                               + $"|{(Career.On(state) && Awards.Next(state) is var (waitRank, _) ? Promotions.WaitLine(state, waitRank) : null)}|{Sizes.Fit:0.###}";
            if (signature == _signature)
                return;
            _signature = signature;
            bool career = Career.On(state);

            // The left column: nation and navy (the game's flag and emblem), the record's figures, the posts held.
            NavyDefinition navy = PlayerCommander.NavyOf(state, player);
            NationFlag = UnitImages.Flag(player?.Nation);
            NavyEmblem = GamePictures.Load(CareerRecord.EmblemPath(navy?.id));
            NationName = CareerRecord.NationName(player?.Nation);
            NavyName = navy?.name ?? "The navy";
            Figures = new List<RecordLine>
            {
                new RecordLine("Days in command", $"{Awards.DaysInCommand(record, state.Now)}"),
                new RecordLine("Battles fought", $"{record.Battles}"),
                new RecordLine("Battles won", $"{record.Won}"),
                new RecordLine("Battles lost", $"{record.Lost}"),
                new RecordLine("Enemy ships sunk", $"{record.ShipsSunk}"),
                new RecordLine("Aircraft shot down", $"{record.AircraftDowned}"),
                new RecordLine("Ships lost", $"{record.ShipsLost}"),
                new RecordLine("Aircraft lost", $"{record.AircraftLost}"),
                new RecordLine("Awards", $"{record.Awards.Count}"),
            };
            Posts = record.Posts.AsEnumerable().Reverse()
                .Select(p => new RecordLine(p.Name, p.To is DateTime to ? $"{p.Rank} · {Awards.Date(p.From)} to {Awards.Date(to)}" : $"{p.Rank} · since {Awards.Date(p.From)}")).ToList();

            // The header: his portrait, his name, his character and reputation, his command.
            Name = player?.Name ?? PlayerCommander.Unnamed;
            CommanderBook traits = Commanders.Book(state);
            TraitDefinition strength = PlayerCommander.Strength(traits, player), flaw = PlayerCommander.Flaw(traits, player);
            // ((Rework M1g-1) His strength and his flaw, when he has one: role-play only.)
            CharacterLine = string.Join(" · ", new[] { PlayerCommander.BackgroundName(player?.Background), strength?.name, flaw?.name }.Where(s => !string.IsNullOrEmpty(s)));
            string characterTip = PlayerCrew.Modifier(player?.Background);
            if (strength != null || flaw != null)
            {
                string descriptions = string.Join("\n\n", new[] { strength, flaw }.Where(t => t != null)
                    .Select(t => $"{t.name}\n{CareerRecord.TraitDescription(t)}"));
                characterTip += $"\nCharacter (role-play only)\n\n{descriptions}";
            }
            CharacterTip = characterTip;
            Reputation = CareerRecord.Reputation(PlayerCommander.RankName(state, true), player?.Name, navy?.familyFirst == true, player?.Background, strength, flaw);
            // ("DESRON 12 · 4 ships · GIUK Gap sector"; Theatre Commander said once.)
            CommandLine = post != null ? Career.PostSummary(state, post) : career ? "No post at present" : "The theatre, as Theatre Commander";
            string file = PlayerCommander.PortraitPath(player?.Portrait, _modFolder, _mineFolder);
            Portrait.Picture = file == null ? null
                : player.Portrait.StartsWith(PlayerCommander.MinePrefix, StringComparison.Ordinal) ? MyPortraits.Load(file, out _) : UnitImages.Portrait(file);
            Portrait.Tip = PlayerCommander.Title(state);

            // His rank, the one he holds: the game's insignia, else the mod's drawn shoulder board.
            RankName = PlayerCommander.RankName(state);
            RankTip = $"Your rank: {CareerRecord.RankWithGrade(RankName, navy?.id, rank)}";
            RankInsignia = GamePictures.Load(CareerRecord.InsigniaPath(navy?.id, rank));
            BoardMarks = CommanderCardViewModel.Parsed(TopBarView.BoardMarks(rank));

            // ((Rework M1b) The promotion points by the real rule: his awards' less what a relief took back. Theatre Commander: the
            // awards' points alone, no next rank, no bar (M1e).)
            int points = career ? Promotions.Points(state) : record.Points;
            PointsValue = Promotions.Figure(points);
            ProgressVisibility = career ? Visibility.Visible : Visibility.Collapsed;
            Today = today > 0 ? $"+{today} today" : "";
            if (career && Awards.Next(state) is var (nextRank, table))
            {
                // ((1.0.1 package 5) The real next figure, as the line says: a promotion declined or taken late waits for
                // NextOfferAt (Promotions.Bar).)
                var (from, need) = Promotions.Bar(state, rank, nextRank, table);
                PointsNeed = $" / {Promotions.Figure(need)}";
                ProgressWidth = Sizes.RankWidth * Math.Max(0, Math.Min(1, (double)(points - from) / Math.Max(1, need - from)));
                NextRank = Promotions.RankName(state, nextRank);
                NextInsignia = GamePictures.Load(CareerRecord.InsigniaPath(navy?.id, nextRank));
                NextVisibility = Visibility.Visible;
                WaitLine = state.CareerProgress?.PendingOffer == null ? Promotions.WaitLine(state, nextRank) : null;
            }
            else
            {
                WaitLine = null;
                PointsNeed = "";
                ProgressWidth = career ? Sizes.RankWidth : 0;
                NextRank = null;
                NextInsignia = null;
                NextVisibility = Visibility.Collapsed;
            }
            NextLine = career ? Promotions.ProgressLine(state)
                : $"{record.Awards.Count} award{(record.Awards.Count == 1 ? "" : "s")}: your record. The catalogue's tiers still follow renown.";
            ProgressNote = career
                ? "Awards bring promotion points; at the next rank's, HQ offers you a command at that level. Relieved (your flagship sunk while you command a task "
                  + "force or a task group), you go one rank down and your points to its threshold; your awards stay."
                : "Theatre Commander: your awards are your record; the catalogue's tiers still follow renown.";

            // The game's rack: in order of precedence, each ribbon in its slot.
            // (Its name and date under it, a unit award's task forces with the date.)
            var rack = Awards.Rack(state).ToList();
            bool captions = Sizes.Captions(rack.Count);
            Ribbons = rack.Select(r => new RibbonModel(state, r.Definition.id, Owner, Sizes.RibbonWidthFor(rack.Count), Sizes.RibbonHeightFor(rack.Count), count: r.Count,
                tip: $"{r.Latest.Name}{(r.Count > 1 ? $" (x{r.Count})" : "")}\n{r.Latest.Deed}\nClick: its citation",
                open: Command("Open a citation (Career panel)", () => _open(r.Latest)))
            {
                CaptionVisibility = captions ? Visibility.Visible : Visibility.Collapsed,
                Name = r.Latest.Name,
                Line = Awards.ShortDate(r.Latest.At) + (r.Latest.Kind == AwardBook.Unit && !string.IsNullOrEmpty(r.Latest.UnitNames) ? $" · to {r.Latest.UnitNames}" : ""),
            }).ToList();
            RackNote = record.Awards.Count == 0 ? "" : $"{record.Awards.Count} award{(record.Awards.Count == 1 ? "" : "s")} · click a ribbon for its citation";

            // The service log: every award (its citation from its line), promotion, relief and post, newest first.
            // ((Rework G4) An order failed or refused costs points: shown too.)
            Log = Awards.Log(record).Select(e => new LogRow(Awards.ShortDate(e.At), e.Text, e.Points > 0 ? $"+{e.Points}" : e.Points < 0 ? $"{e.Points}" : "",
                e.Award != null ? $"{e.Award.Deed}\nClick: its citation" : Awards.Date(e.At),
                e.Award is Award a ? Command("Open a citation (Career panel)", () => _open(a)) : null)).ToList();
            // (His promotions and reliefs: the events of those kinds; none, the box is the citation's alone.)
            // (Not his orders' and rescues' lines, which are the service record's: they were listed here too.)
            Events = record.Events.AsEnumerable().Reverse().Where(e => e.Kind is "promotion" or "relief" or "reassigned" or "declined")
                .Select(e => new RecordLine(Awards.Date(e.At), e.Text)).ToList();

            // The latest citation: its medal (the game's art), name, date and deed.
            Award latest = record.Awards.LastOrDefault();
            AwardDefinition latestDefinition = latest == null ? null : Awards.Book(state).Award(latest.AwardId);
            LatestMedal = latestDefinition == null ? null : MedalArt.Load(Awards.Book(state), latestDefinition.medal, LatestMedalSide, Owner);
            LatestDate = latest == null ? null : $"{Awards.Date(latest.At)} · +{latest.Points} {(career ? "promotion points" : "points")}";
            LatestDeed = latest?.Deed;
            string office = latest == null ? null : latest.Signatory ?? Awards.Book(state).NavyOrGeneric(latest.NavyId).signatory;
            LatestSigned = latest == null ? null
                : latest.SignedBy != null ? $"Signed: {latest.SignedBy}{(string.IsNullOrEmpty(latest.SignedAs) ? "" : $", {latest.SignedAs}")}"
                : string.IsNullOrEmpty(office) ? null : $"Signed: {office}";
            LatestName = latest?.Name;
        }
    }

    // (Its rows, RecordLine and LogRow: with the ribbon's model, Honours/RibbonModel.cs, where the screens' tests can make them.)
}
