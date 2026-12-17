using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Path = System.IO.Path;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Command;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework M1g-1: "vanilla++") The Career setup screen in the game's own
    // design language, opened by the start screen's NEXT: steps 01 Officer and 02 Orders on the game's menu page (its 100 | 560 | * columns,
    // the dark left column with the header COMMISSION, the steps as the campaign list's rows and the record so far, Back and Next in its
    // button pane, the game's loading-screen backdrop behind), step 03 Force as the game's task force builder in a window of its own.
    // 01: the commander's name with Random, the navy (Career and Theatre Commander alike), his rank with the game's rank insignia and navy emblem where the game has
    // them (the mod's drawn board else), his navy's portraits and his own pictures as tiles, the chosen one in the record, left (read again whenever the step shows:
    // no folder to open, no path shown), the branches as the game's nation tiles with their crew bonus, character as two folding
    // lists (the game's tree chevrons), the chosen trait's description and the reputation line (Core/Sim/CareerRecord). 02 (the Orders part):
    // the starts as campaign-list rows with the game's difficulty stars grouped by kind, the chart (the enemy
    // as hatched areas only) and the briefing card (Core/Sim/CareerBrief). 03 (the Force part): the builder (Core/Sim/CareerForce,
    // CareerStarts: the budget, the submarine start's cap, the air starts' squadrons and Refused unchanged; a submarine
    // start free, its builder with no point figure: FreeStart in the Force part). Theatre Commander: step
    // 01 only, with the navy, START CAMPAIGN, the rank Admiral. A menu page for the game (IMenuSystemPage). Bound by CareerSetup.xaml.
    public sealed partial class CareerSetupViewModel : Observable, IMenuSystemPage
    {
        private readonly CampaignDefinition _campaign;
        private readonly StartOptions _options;
        private readonly Func<IUnitCatalog> _makeCatalog;
        private readonly Func<Heightmap> _heights;
        private readonly Action<StartOptions> _start;
        private readonly Action _back;
        private readonly string _modFolder, _mineFolder;
        private NavyDefinition _navy;
        private IUnitCatalog _catalog;
        private readonly int _year;
        private readonly Random _random = new Random();

        internal CareerSetupViewModel(CampaignDefinition campaign, StartOptions options, Func<IUnitCatalog> catalog, Func<Heightmap> heights, string modFolder,
                                      string mineFolder, Action<StartOptions> start, Action back, Action<Action> later = null, Func<bool> heightsReady = null)
        {
            _later = later ?? (act => act());
            _heightsReady = heightsReady ?? (() => true);
            _campaign = campaign;
            _options = options;
            _makeCatalog = catalog;
            _heights = heights;
            _modFolder = modFolder;
            _mineFolder = mineFolder;
            _start = start;
            _back = back;
            _year = campaign.start.Year;
            Career = options.Mode == CampaignMode.Career;
            // ((M1f) Without the "DCM " the Campaign menu shows before the name; the campaign's name as the right
            // pane's title, the date, side and mode beside it; COMMISSION the left column's header.)
            string name = CampaignDefinition.WithoutPrefix(campaign.name);
            Title = name;
            SideDefinition side = campaign.PlayerSide(options.PlayerSideId);
            SubTitle = $"{campaign.start:d MMMM yyyy} · {side.name} · {(Career ? "Career" : "Theatre Commander")}";
            CommissionLine = $"Commission · {name}";
            CommissionSub = $"{campaign.start:d MMMM yyyy} · {side.name} · war will decides the war";
            StartText = Career ? "TAKE COMMAND" : "START CAMPAIGN";
            // (Career: the side's nations that have starts. Theatre Commander (the nation for the title and portrait)
            // every nation of the side a navy lists.)
            List<string> nations = Career ? CareerStarts.Nations(campaign).Where(n => CareerStarts.SideOf(campaign, n)?.id == side.id).ToList()
                : side.nations.Where(n => (campaign.commanders ?? CommanderBook.Builtin).NavyOfNation(n) != null).ToList();
            if (nations.Count == 0)
                nations = side.nations.Take(1).ToList();
            foreach (string nation in nations.Where(n => n != null))
            {
                string n = nation;
                Nations.Add(new NavyTile { Id = n, Name = StartScreenViewModel.NationName(n), Flag = UnitImages.Flag(n), Tip = Book.NavyOfNation(n)?.name, Command = new DelegateCommand(_ => ChooseNation(n)) });
            }
            // (The game's nation tiles) The four branches, each with its drawn insignia (the game has none for them).
            foreach (PlayerCommander.Background background in PlayerCommander.Backgrounds)
            {
                PlayerCommander.Background b = background;
                (string fill, string stroke) = Insignia(b.Id);
                Branches.Add(new BranchCard
                {
                    Id = b.Id, Name = b.Branch, Effect = b.Effect, Tip = $"{b.Suits} {PlayerCrew.Modifier(b.Id)}",
                    InsigniaFill = CommanderCardViewModel.Parsed(fill), InsigniaStroke = CommanderCardViewModel.Parsed(stroke), Command = new DelegateCommand(_ => ChooseBackground(b.Id)),
                });
            }
            // ((One trait from F4's personality traits and flaws; two folding lists, each in its groups, CareerRecord.TraitGroup.)
            foreach (TraitDefinition trait in PlayerCommander.Traits(Book))
            {
                string id = trait.id;
                var row = new PickRow
                {
                    Id = id, Name = trait.name, Tag = CareerRecord.Tags.TryGetValue(id, out string tag) ? tag : "",
                    Tip = CareerRecord.TraitDescription(trait),
                    Command = new DelegateCommand(_ => ChooseTrait(id)),
                };
                _traitRows.Add(row);
            }
            Group(StrengthGroups, CareerRecord.StrengthGroups, PlayerCommander.Traits(Book).Where(t => t.kind != CommanderBook.Flaw));
            Group(FlawGroups, CareerRecord.FlawGroups, PlayerCommander.Traits(Book).Where(t => t.kind == CommanderBook.Flaw));
            // The steps: Career's three, Theatre Commander's one.
            string[][] steps = Career
                ? new[] { new[] { "01", "Officer", "who you are and your navy" }, new[] { "02", "Orders", "where you start" }, new[] { "03", "Force", "the ships you take to sea" } }
                : new[] { new[] { "01", "Officer", "who you are and your navy" } };
            for (int i = 0; i < steps.Length; i++)
            {
                int index = i + 1;
                Steps.Add(new StepTab { Index = index, Number = steps[i][0], Name = steps[i][1], Sub = steps[i][2], Command = new DelegateCommand(_ => GoTo(index)) });
            }
            ListMine();
            NewNameCommand = new DelegateCommand(_ => DrawName());
            StartCommand = new DelegateCommand(_ => Start());
            NextCommand = new DelegateCommand(_ => GoTo(_step + 1));
            BackCommand = new DelegateCommand(_ => { if (_step > 1) GoTo(_step - 1); else _back(); });
            RandomForceNameCommand = new DelegateCommand(_ => DrawForceName());
            AddSelectedCommand = new DelegateCommand(_ => AddSelected());
            // ((Custom weapons) "Add empty · 86": the hull alone, her weapons loaded on the WEAPONS tab.)
            AddEmptyCommand = new DelegateCommand(_ => AddSelected(true));
            ReferenceCommand = new DelegateCommand(_ => OpenReference());
            HullBackCommand = new DelegateCommand(_ => StepHull(-1));
            HullOnCommand = new DelegateCommand(_ => StepHull(1));
            // (Each chosen freely: the first background, the first trait, the navy's first portrait to begin with.)
            ChooseBackground(PlayerCommander.Backgrounds[0].Id);
            ChooseTrait(PlayerCommander.Traits(Book).FirstOrDefault(t => t.kind != CommanderBook.Flaw)?.id);
            ChooseNation(Nations.FirstOrDefault()?.Id);
            GoTo(1);
        }

        // (Run on the next frame, so a line said now is drawn first (the map's heightmap read on first open; "..." not the
        // ellipsis character, which the menu's font may lack); and whether the heightmap is read already.)
        private readonly Action<Action> _later;
        private readonly Func<bool> _heightsReady;

        private CommanderBook Book => _campaign.commanders ?? CommanderBook.Builtin;
        private IUnitCatalog Catalog => _catalog ??= _makeCatalog();

        public bool Career { get; }
        public string Title { get; }
        public string SubTitle { get; }
        public string CommissionLine { get; }
        public string CommissionSub { get; }
        public Visibility CareerVisibility => Career ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TheatreVisibility => Career ? Visibility.Collapsed : Visibility.Visible;

        // --- The steps ------------------------------------------------------------------------------------------------------------

        public List<StepTab> Steps { get; } = new List<StepTab>();
        private int _step = 1;
        private int LastStep => Steps.Count;
        public Visibility Step1Visibility => _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility Step2Visibility => _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility Step3Visibility => _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        // (The menu page for 01 and 02; 03 the builder's window over the backdrop.)
        public Visibility MenuVisibility => _step < 3 ? Visibility.Visible : Visibility.Collapsed;
        // (The menu page's button pane: Back and Next in Career; Back and START CAMPAIGN in Theatre Commander.)
        public Visibility NextVisibility => Career && _step < LastStep ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TheatreStartVisibility => Career ? Visibility.Collapsed : Visibility.Visible;
        public string NextText => _step == 1 ? "Next: Orders" : "Next: Force";
        public string BackText => _step == 1 ? "Back" : _step == 2 ? "Back: Officer" : "Back: Orders";
        public string Hint => _step >= 3
            ? "Your record, your orders and your ships go into the war."
            : _step == 1 ? (Career ? "Your record follows you through the war: rank, branch and character." : "Your record goes into the war; you command the whole side.")
            : "Pick a post: the list or the pins on the chart.";

        private void GoTo(int step)
        {
            _step = Math.Max(1, Math.Min(LastStep, step));
            foreach (StepTab tab in Steps)
                tab.State = tab.Index < _step ? -1 : tab.Index == _step ? 0 : 1;
            // ((No folder path line and no Explorer button; the refresh is automatic.) His own pictures read
            // again each time step 01 shows (MyPortraits keeps what it has read: only new or changed files are read).
            if (_step == 1 && _shown)
                ListMine();
            _shown = true;
            foreach (string p in new[] { nameof(Step1Visibility), nameof(Step2Visibility), nameof(Step3Visibility), nameof(MenuVisibility), nameof(NextVisibility),
                                         nameof(NextText), nameof(BackText), nameof(Hint) })
                OnChanged(p);
        }

        private bool _shown;

        // --- 01 Officer: the name -------------------------------------------------------------------------------------------------

        // (The name is one field: one box, what the state keeps (PlayerCommander.Make).)
        private string _name = "", _drawnName;

        public string Name
        {
            get => _name;
            set
            {
                if (Set(ref _name, value ?? ""))
                {
                    OnChanged(nameof(NameNote));
                    Record();
                }
            }
        }

        private bool FamilyFirst => Navy?.familyFirst == true;

        // (The longest name taken, said when it is cut.)
        public string NameNote => (_name ?? "").Trim().Length > PlayerCommander.NameMost ? $"At most {PlayerCommander.NameMost} letters: the rest is cut." : "";
        public ICommand NewNameCommand { get; }

        // ((M1g-1: at 125-150 % the name boxes were squeezed) Narrow: the screen's root less wide than NarrowBelow in
        // its own units (a large UI scale, a narrow screen): the navy and rank go under the names, Random under the boxes. Set by the screen
        // (UI/Start/StartScreen) as the root's size changes.
        public const double NarrowBelow = 1600;
        private bool _narrow;
        public int NameSpan => _narrow ? 2 : 1;
        public Thickness NameMargin => _narrow ? new Thickness(0) : new Thickness(0, 0, 16, 0);
        public int NavyColumn => _narrow ? 0 : 1;
        public int NavyRow => _narrow ? 1 : 0;
        public Thickness NavyEdge => _narrow ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        public Thickness NavyPadding => _narrow ? new Thickness(0, 10, 0, 0) : new Thickness(16, 0, 0, 0);
        public int RandomColumn => _narrow ? 0 : 2;
        public int RandomRow => _narrow ? 1 : 0;
        public int RandomSpan => _narrow ? 3 : 1;
        public Thickness RandomMargin => _narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        // ((Rework M1g-3, at 150 %) Narrow: the branch tiles two to a row (four squeezed their words), the loadouts' list held to
        // three rows (a ship of four fits or more pushed Add to task force and Unit reference off the panel).
        public int BranchColumns => _narrow ? 2 : 4;
        public Thickness BranchTileMargin => _narrow ? new Thickness(0, 0, 8, 8) : new Thickness(0, 0, 8, 0);
        // ((Custom weapons, Career fit choice) A ship's fit row is two lines now (its weapons under its name), each
        // LoadoutRow.FitRowHeight (44) high: whole rows, two narrow (88), three wide (132), the rest scrolled. An air start's loadouts as before.)
        public double LoadoutsMaxHeight => AirStart ? (_narrow ? 72 : 120) : (_narrow ? 2 : 3) * LoadoutRow.FitRowHeight;

        internal void Sized(double width)
        {
            bool narrow = width > 0 && width < NarrowBelow;
            if (narrow == _narrow)
                return;
            _narrow = narrow;
            // ((Custom weapons) Narrow: the unit details' two price lines on one, the WEAPONS tab's ships' column narrower.)
            // (And the class list's profile column narrower, its header with it.)
            Weapons.Narrow(narrow);
            foreach (ClassRow row in _rows)
                row.ProfileWidth = ClassProfileWidth;
            foreach (string p in new[] { nameof(NameSpan), nameof(NameMargin), nameof(NavyColumn), nameof(NavyRow), nameof(NavyEdge), nameof(NavyPadding), nameof(RandomColumn),
                                         nameof(RandomRow), nameof(RandomSpan), nameof(RandomMargin), nameof(BranchColumns), nameof(BranchTileMargin), nameof(LoadoutsMaxHeight), nameof(NationColumns),
                                         nameof(HullWideVisibility), nameof(HullNarrowVisibility), nameof(ClassProfileWidth) })
                OnChanged(p);
        }

        // His rank as the navy names it: Captain in Career, Admiral in Theatre Commander.
        private int RankIndex => Career ? 0 : PlayerCommander.AdmiralRank;
        public string RankTitle => PlayerCommander.RankName(_campaign, Navy, SideId, RankIndex, _year);
        private NavyDefinition Navy => _navy ??= PlayerCommander.NavyOf(_campaign, _nation);
        private string SideId => CareerStarts.SideOf(_campaign, _nation ?? "")?.id ?? _campaign.PlayerSide(_options.PlayerSideId).id;

        private void DrawName()
        {
            _drawnName = PlayerCommander.DrawName(Navy, $"setup/{_random.Next()}");
            Name = _drawnName;
        }

        // ((The game's rank insignia for the navy (fallback when the game has none: the mod's drawn board), the navy emblem.) The game's
        // pictures (Core/Sim/CareerRecord.InsigniaPath, EmblemPath) through its own loader, small and kept by it for the session.
        public TextureSource RankInsignia { get; private set; }
        public Visibility InsigniaVisibility => RankInsignia != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BoardVisibility => RankInsignia == null ? Visibility.Visible : Visibility.Collapsed;
        public Geometry BoardMarks { get; private set; }
        public TextureSource NavyEmblem { get; private set; }
        public Visibility EmblemVisibility => NavyEmblem != null ? Visibility.Visible : Visibility.Collapsed;
        public string NavyName => Navy?.name ?? "";

        private void NavyPictures()
        {
            RankInsignia = GamePicture(CareerRecord.InsigniaPath(Navy?.id, RankIndex));
            NavyEmblem = GamePicture(CareerRecord.EmblemPath(Navy?.id));
            BoardMarks = CommanderCardViewModel.Parsed(TopBarView.BoardMarks(RankIndex));
            foreach (string p in new[] { nameof(RankInsignia), nameof(InsigniaVisibility), nameof(BoardVisibility), nameof(BoardMarks), nameof(NavyEmblem), nameof(EmblemVisibility), nameof(NavyName) })
                OnChanged(p);
        }

        // ((Rework M1g-2) The loader shared with the Career panel: Kit/GamePictures.)
        private static TextureSource GamePicture(string path) => GamePictures.Load(path);

        // --- The service record (the left column) ---------------------------------------------------------------------------------

        // (("The record so far", as the campaign description sits under the game's campaign list) Name, rank, service,
        // branch, character and file number; the rank stamp kept for the record's own use.
        public string RecordName { get; private set; }
        public string RecordRank { get; private set; }
        public string RecordService { get; private set; }
        public string RecordBranch { get; private set; }
        public string RecordNote { get; private set; }
        public string RecordFile { get; private set; }
        public string Stamp { get; private set; }
        public string Reputation { get; private set; }

        private void Record()
        {
            string clean = PlayerCommander.CleanName(_name);
            RecordName = clean;
            RecordRank = CareerRecord.RankWithGrade(RankTitle, Navy?.id, RankIndex);
            RecordService = Navy?.name ?? "";
            RecordBranch = PlayerCommander.BackgroundOf(_background)?.Branch ?? "";
            RecordNote = string.Join(" · ", new[] { Book.Trait(_strength)?.name, Book.Trait(_flaw)?.name }.Where(s => !string.IsNullOrEmpty(s)));
            RecordFile = CareerRecord.FileNumber(clean, Navy?.id);
            Stamp = RankTitle.ToUpperInvariant();
            Reputation = CareerRecord.Reputation(PlayerCommander.RankName(_campaign, Navy, SideId, RankIndex, _year, true), clean, FamilyFirst, _background, Book.Trait(_strength), Book.Trait(_flaw));
            foreach (string p in new[] { nameof(RecordName), nameof(RecordRank), nameof(RecordService), nameof(RecordBranch), nameof(RecordNote), nameof(RecordFile), nameof(Stamp), nameof(Reputation) })
                OnChanged(p);
        }

        // --- 01 Officer: the portrait -------------------------------------------------------------------------------------------------

        // ((DCM Commission v2) His navy's portraits as one grid of tiles, his own pictures as another; the one chosen in the record, left.
        private readonly List<PortraitTile> _modTiles = new List<PortraitTile>(), _mineTiles = new List<PortraitTile>();
        public ObservableCollection<PortraitTile> PortraitGrid { get; } = new ObservableCollection<PortraitTile>();
        public ObservableCollection<PortraitTile> MineGrid { get; } = new ObservableCollection<PortraitTile>();
        private IEnumerable<PortraitTile> AllTiles => _modTiles.Concat(_mineTiles);
        public string PortraitsLine => PortraitGrid.Count > 16 ? $"{PortraitGrid.Count} · scroll for more" : $"{PortraitGrid.Count}";
        public Visibility PortraitsEmptyVisibility => _modTiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // (No folder, no path. How many, and a picture too large said plainly.)
        public string MineLine => (_mineTiles.Count == 0 ? "none yet" : $"{_mineTiles.Count}") + (_tooBig > 0 ? $" · {_tooBig} too large to use (over {MyPortraits.MaxBytes / (1024 * 1024)} MB)" : "");
        public Visibility MineEmptyVisibility => _mineTiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        private int _tooBig;
        public PortraitTile Preview { get; } = new PortraitTile();
        private string _portrait;

        // (His navy's portraits only, listed again when the navy changes: a mod portrait of the navy he left gives way to his
        // new navy's first; one of his own pictures stays.)
        private void ListModPortraits()
        {
            _modTiles.Clear();
            string navy = Navy?.id;
            foreach (PortraitEntry entry in (Book.portraits ?? new List<PortraitEntry>()).Where(p => p.navy == null || p.navy == navy).GroupBy(p => p.file).Select(g => g.First()))
            {
                string key = PlayerCommander.ModPrefix + entry.file;
                TextureSource picture = UnitImages.Portrait(PlayerCommander.PortraitPath(key, _modFolder, _mineFolder));
                if (picture != null)
                    _modTiles.Add(new PortraitTile { Key = key, Picture = picture, Label = $"Portrait {_modTiles.Count + 1}", Tip = "Portrait", Command = new DelegateCommand(_ => ChoosePortrait(key)) });
            }
            PortraitGrid.Clear();
            foreach (PortraitTile tile in _modTiles)
                PortraitGrid.Add(tile);
            OnChanged(nameof(PortraitsLine));
            OnChanged(nameof(PortraitsEmptyVisibility));
            if (AllTiles.All(t => t.Key != _portrait))
                _portrait = _modTiles.FirstOrDefault()?.Key;
            Mark();
        }

        // ((Any PNG or JPG put in a 'My portraits' folder next to the saves.) Read when the screen opens and whenever step 01 shows
        // again (MyPortraits: small textures, files over 4 MB skipped, those gone or changed freed); the folder made when missing. Their tiles
        // appear among the others: no path, no folder button.)
        private void ListMine()
        {
            _mineTiles.Clear();
            _tooBig = 0;
            var files = new List<string>();
            try
            {
                Directory.CreateDirectory(_mineFolder);
                files = Directory.GetFiles(_mineFolder).Where(PlayerCommander.IsPicture).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MineMost).ToList();
                MyPortraits.Prune(files);
                foreach (string file in files)
                {
                    string key = PlayerCommander.MinePrefix + Path.GetFileName(file);
                    TextureSource picture = MyPortraits.Load(file, out bool tooBig);
                    if (tooBig)
                        _tooBig++;
                    if (picture != null)
                        _mineTiles.Add(new PortraitTile { Key = key, Picture = picture, Label = Path.GetFileNameWithoutExtension(file), Tip = "Your picture", Command = new DelegateCommand(_ => ChoosePortrait(key)) });
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Career setup: your own pictures can't be read: {e.Message}");
            }
            if (_portrait != null && _portrait.StartsWith(PlayerCommander.MinePrefix) && _mineTiles.All(t => t.Key != _portrait))
                _portrait = _modTiles.FirstOrDefault()?.Key;
            MineGrid.Clear();
            foreach (PortraitTile tile in _mineTiles)
                MineGrid.Add(tile);
            OnChanged(nameof(MineLine));
            OnChanged(nameof(MineEmptyVisibility));
            Mark();
        }

        // (No more than this many of his own pictures listed.)
        private const int MineMost = 40;

        // ((The portrait is chosen freely, independent of background and trait.) One of his navy's or one of his own.)
        private void ChoosePortrait(string key)
        {
            _portrait = key;
            Mark();
        }

        private void Mark()
        {
            string key = _portrait;
            foreach (PortraitTile tile in AllTiles)
                tile.Selected = tile.Key == key;
            PortraitTile chosen = AllTiles.FirstOrDefault(t => t.Key == key);
            Preview.Picture = chosen?.Picture;
            Preview.Tip = chosen?.Tip;
            // ((Item 6) The tick's line follows the pictures there and the one he chose.)
            OnChanged(nameof(CanUseMine));
            OnChanged(nameof(UseMineForCommanders));
            OnChanged(nameof(UseMineLine));
        }

        // ((1.0.1 package 7, item 6; the choice stored in the save) Under Your
        // pictures, "Use my pictures for the other commanders": his side's commanders each get one of his pictures at random, never the one he
        // chose for himself (PlayerCharacter.PicturesForCommanders, Core/Sim/CommanderView.MinePicture); greyed with none to give.
        private bool _useMine;
        private int FreeMine => _mineTiles.Count(t => t.Key != _portrait);
        public bool CanUseMine => FreeMine > 0;
        public bool UseMineForCommanders
        {
            get => _useMine && CanUseMine;
            set
            {
                if (_useMine == value)
                    return;
                _useMine = value;
                OnChanged(nameof(UseMineForCommanders));
            }
        }
        // "4 pictures for 31 commanders: faces repeat." (the posts his side starts with: its groups, bases, fleets and sectors, less his own in Career).
        public string UseMineLine
        {
            get
            {
                if (!CanUseMine)
                    return "No picture of yours to give them yet: put PNG or JPG pictures in My portraits, beside your saves.";
                string side = SideId;
                int commanders = _campaign.forces.Count(f => f.side == side && f.type == ForceType.Surface) + _campaign.bases.Count(b => b.side == side)
                                 + _campaign.FleetsOf(side).Count() + (_campaign.sectors?.Count(s => s.FleetOf(side) != null) ?? 0) - (Career ? 1 : 0);
                int pictures = FreeMine;
                return "Your side's commanders get one of your pictures each, at random (never the one you chose for yourself), instead of your navy's portraits. "
                       + $"{pictures} picture{(pictures == 1 ? "" : "s")} for {Math.Max(1, commanders)} commanders{(pictures < commanders ? ": faces repeat" : "")}.";
            }
        }

        // --- 01 Officer: the branch ---------------------------------------------------------------------------------------------

        // ((A free choice with a player-only modifier, Sim/PlayerCrew; the game's nation tiles) The branch.
        public List<BranchCard> Branches { get; } = new List<BranchCard>();
        private string _background;

        public string BackgroundHint => PlayerCommander.BackgroundOf(_background) is PlayerCommander.Background b ? $"{b.Suits} {PlayerCrew.Modifier(b.Id)}" : "";

        private void ChooseBackground(string id)
        {
            _background = id;
            foreach (BranchCard card in Branches)
                card.Selected = card.Id == id;
            OnChanged(nameof(BackgroundHint));
            Record();
            BranchFit();
        }

        // (Drawn insignia: vector Paths, surface warfare star, aviator wings, submarine dolphins, sonar rings.) Each branch's insignia
        // in a 40 x 40 box: a filled path and a stroked one; drawn in the game's sand.
        private static (string Fill, string Stroke) Insignia(string id) => id switch
        {
            // Wings: two swept wings of four feathers each and the shield between them.
            "aviator" => ("M 20,15 L 23,17 L 23,23 Q 20,26 17,23 L 17,17 Z M 16,18 Q 9,14 1,15 Q 5,17 8,18 Q 4,18 2,19 Q 7,21 10,21 Q 7,22 5,23 Q 10,24 16,22 Z "
                          + "M 24,18 Q 31,14 39,15 Q 35,17 32,18 Q 36,18 38,19 Q 33,21 30,21 Q 33,22 35,23 Q 30,24 24,22 Z", null),
            // Dolphins: a submarine's bow on, its sail, and a dolphin each side.
            "submariner" => ("M 9,22 L 31,22 L 28,27 L 12,27 Z M 17,15 L 23,15 L 23,22 L 17,22 Z", "M 9,22 Q 3,20 4,13 Q 7,17 10,16 M 31,22 Q 37,20 36,13 Q 33,17 30,16"),
            // Sonar: rings round the transducer and the sweep line.
            "asw" => ("M 18,20 A 2,2 0 1 1 22,20 A 2,2 0 1 1 18,20 Z", "M 8,20 A 12,12 0 1 1 32,20 A 12,12 0 1 1 8,20 Z M 14,20 A 6,6 0 1 1 26,20 A 6,6 0 1 1 14,20 Z M 20,20 L 30,12"),
            // Surface warfare: a five-pointed star over a crossed anchor's stock.
            _ => ("M 20,4 L 24,15 L 35.5,15 L 26.3,22 L 29.8,33 L 20,26.4 L 10.2,33 L 13.7,22 L 4.5,15 L 16,15 Z", "M 8,36 L 32,36"),
        };

        // --- 01 Officer: the character ------------------------------------------------------------------------------------------

        // ((Strengths and Flaws as two folding lists in their groups; one strength and one optional flaw)
        // Role-play only: a strength always, a flaw if he wants one (clicking the chosen flaw again clears it); a trait the strength excludes
        // (traits.json "excludes") greyed.
        public List<FoldGroup<PickRow>> StrengthGroups { get; } = new List<FoldGroup<PickRow>>();
        public List<FoldGroup<PickRow>> FlawGroups { get; } = new List<FoldGroup<PickRow>>();
        private readonly List<PickRow> _traitRows = new List<PickRow>();
        private string _strength, _flaw;
        public string StrengthName => Book.Trait(_strength)?.name ?? "";
        // "Strength · Command", "Flaw · Staff work".
        public string StrengthKind => Book.Trait(_strength) is TraitDefinition t ? $"Strength · {CareerRecord.TraitGroup(t.id)}" : "";
        public string StrengthText => CareerRecord.TraitDescription(Book.Trait(_strength), "Choose a strength.");
        public string FlawName => Book.Trait(_flaw)?.name ?? "No flaw";
        public string FlawKind => Book.Trait(_flaw) is TraitDefinition t ? $"Flaw · {CareerRecord.TraitGroup(t.id)}" : "Optional";
        public string FlawText => CareerRecord.TraitDescription(Book.Trait(_flaw), "Select a flaw to add it. Select it again to remove it.");
        public string TraitHint => "Strengths and flaws have no gameplay effect on player-controlled commanders. The effects shown apply to AI officers in your fleet who have those traits.";

        // The traits of a list in its groups' order (a trait of no known group under Other, last).
        private void Group(List<FoldGroup<PickRow>> groups, IReadOnlyList<string> order, IEnumerable<TraitDefinition> traits)
        {
            foreach (var g in traits.GroupBy(t => CareerRecord.TraitGroup(t.id)).OrderBy(g => order.Contains(g.Key) ? order.ToList().IndexOf(g.Key) : order.Count))
            {
                List<PickRow> rows = g.Select(t => _traitRows.First(r => r.Id == t.id)).ToList();
                groups.Add(new FoldGroup<PickRow> { Name = g.Key, Count = $"{rows.Count}", Items = rows });
            }
            // (The lists' last group folded to begin with, so both lists fit at 1920 x 1080; unfolded when its trait is
            // chosen, ChooseTrait.)
            if (groups.Count > 2)
                groups[groups.Count - 1].Expanded = false;
        }

        private void ChooseTrait(string id)
        {
            TraitDefinition trait = Book.Trait(id);
            if (trait == null)
                return;
            if (trait.kind == CommanderBook.Flaw)
                _flaw = _flaw == id ? null : id;
            else
            {
                _strength = id;
                // (A flaw the new strength excludes dropped.)
                if (_flaw != null && Excludes(_strength, _flaw))
                    _flaw = null;
            }
            foreach (PickRow row in _traitRows)
            {
                row.Selected = row.Id == _strength || row.Id == _flaw;
                var option = Book.Trait(row.Id);
                bool barred = option?.kind == CommanderBook.Flaw && Excludes(_strength, row.Id);
                row.Enabled = !barred;
                row.Tip = barred ? $"Incompatible with {StrengthName}." : CareerRecord.TraitDescription(option);
            }
            // (The chosen ones' groups unfolded.)
            foreach (FoldGroup<PickRow> group in StrengthGroups.Concat(FlawGroups).Where(g => g.Items.Any(r => r.Id == _strength || r.Id == _flaw)))
                group.Expanded = true;
            foreach (string p in new[] { nameof(StrengthName), nameof(StrengthKind), nameof(StrengthText), nameof(FlawName), nameof(FlawKind), nameof(FlawText) })
                OnChanged(p);
            Record();
        }

        // Whether one trait excludes the other (traits.json "excludes", either way).
        private bool Excludes(string a, string b) =>
            a != null && b != null && (Book.Trait(a)?.excludes?.Contains(b) == true || Book.Trait(b)?.excludes?.Contains(a) == true);

        // --- The nation ---------------------------------------------------------------------------------------------------------

        public List<NavyTile> Nations { get; } = new List<NavyTile>();
        // (All on one row when there is room.)
        public int NationColumns => _narrow ? 6 : Math.Max(6, Nations.Count);
        private string _nation;
        public string NationNote => Career
            ? "your first ships come only from this navy; until Rear Admiral you request only its classes"
            : "your rank's title, your insignia and your cap";

        private void ChooseNation(string nation)
        {
            if (nation == null)
                return;
            bool redraw = _drawnName == null || _name == _drawnName;
            _nation = nation;
            _navy = null;
            foreach (NavyTile tile in Nations)
                tile.Selected = tile.Id == nation;
            if (redraw)
                DrawName();
            ListModPortraits();
            Record();
            NavyPictures();
            OnChanged(nameof(RankTitle));
            OnChanged(nameof(NationNote));
            if (Career)
                ShowStarts();
        }

        // --- The footer ---------------------------------------------------------------------------------------------------------

        public string StartText { get; }
        // (START CAREER enabled only when Refused is null; TAKE COMMAND) Theatre Commander: always.
        // ((Custom weapons) Career's from CareerWeapons' count: only when CareerStarts.Refused has nothing against the pick.)
        public bool CanStart => !Career || Weapons.CanStart;
        public string StartTip => Career ? Weapons.StartTip : "Start the war with this commander";
        public ICommand StartCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand BackCommand { get; }

        private string _problem = "";
        public string Problem { get => _problem; private set { if (Set(ref _problem, value)) OnChanged(nameof(ProblemVisibility)); } }
        public Visibility ProblemVisibility => string.IsNullOrEmpty(_problem) ? Visibility.Collapsed : Visibility.Visible;

        // IMenuSystemPage
        public object PreviousWindow { get; set; }
        public LanguageResourceHandler LanguageResourceHandler => Singleton<LanguageResourceHandler>.Instance;

        // ((Rework M1d) The choices into the start: the commander (State/PlayerCharacter), in Career the start, nation and pick (taken right after
        // the state is made: Sim/GameStart.Apply), Theatre Commander's preset as the start screen chose it.)
        internal StartOptions Options()
        {
            return new StartOptions
            {
                PlayerSideId = SideId, NewRules = true, Mode = _options.Mode, Preset = Career ? null : _options.Preset,
                // (The start screen's difficulty.)
                Difficulty = _options.Difficulty,
                Commander = WithPictures(PlayerCommander.Make(_campaign, _options.Mode, _nation, _name, _background, _strength, _portrait, _flaw)),
                CareerStartId = Career ? _startDef?.id : null, CareerNation = Career ? _nation : null, CareerPick = Career ? Pick() : null,
            };
        }

        // ((Item 6) The tick kept with the commander, in the save.)
        private PlayerCharacter WithPictures(PlayerCharacter commander)
        {
            commander.PicturesForCommanders = UseMineForCommanders;
            return commander;
        }

        private void Start()
        {
            if (!CanStart)
                return;
            try
            {
                Problem = "";
                // ((Audit L22) The campaign is made under the game's load screen: its map freed once it is made (StartScreen), else
                // StartRefused says why.)
                _start(Options());
            }
            catch (Exception e)
            {
                // (Shown, as the start screen did: units this game doesn't have, a start refused once the state exists.)
                Plugin.Log.LogError($"Starting the campaign: {e}");
                Problem = $"The campaign can't start: {e.Message}";
            }
        }

        // ((Audit L22) The start refused under the game's load screen (Game/Session/CampaignSession.Start): why, on this screen as it comes back.)
        internal void StartRefused(string why) => Problem = why ?? "";
    }
}
