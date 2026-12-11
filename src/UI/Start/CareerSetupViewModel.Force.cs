using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Units;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using DelegateCommand = SeaPower.DelegateCommand;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework M1g-1: the ship selection has the game's task force builder's exact look, in our code) Step 03 as the game's
    // TASK FORCE BUILDER window, element by element: the group's name box with Random, the orders box, the points left and the force value;
    // its BUILDER tab; Available units with the navy and its tabs (Ships / Submarines / Aircraft, those the start takes), the type groups
    // folding under the game's chevrons, the class rows (Add, flag, "Class (year)", the helipad and flight deck badges, the game's profile
    // picture 96 x 38, the price; (no versions under them any more); Unit details (the hulls of the class to step
    // through, the large profile with its price badge, flag and title, the class and type line, what it embarks, its loadouts, its figures, the
    // game's description and its role in the group, "Add to task force" and the game's "Unit reference"); Current task force with the FLAG tag
    // on the flagship and the aircraft its ships embark; then our budget bar with the group's AAW / ASW / surface balance
    // (Core/Sim/CareerForce), the submarine start's cap and the air start's squadrons (Core/Sim/CareerStarts: rules unchanged), TAKE COMMAND
    // only when CareerStarts.Refused has nothing against the pick. The game's files give no crew: none is shown.
    // ((Custom weapons, CS-rules R8) Hulls bought empty: a class with pools shows its empty price
    // beside its standard one, the details its fits' standard weapons, "Add to task force · N" (her standard weapons) beside "Add empty · N"; each
    // ship of the task force her price split into hull and weapons; the budget in hulls and weapons; the WEAPONS tab beside BUILDER (a sea start's)
    // loads them with the shared weapons editor. The ships and their fits, and every figure of them, are CareerWeapons' (game-free, tested in
    // tests/UI.Tests); the start receives Pick.Ships only.
    // ((Custom weapons, Career fit choice) Unit details' fits a choice: the one picked (her fit of the year when the
    // class is opened) prices the pill, the totals and both Add buttons, and the ship joins in it; the task force's rows name each ship's fit.)
    // ((The version rows removed) The one place a fit is chosen; the class list's Add takes her fit of the year.)
    public sealed partial class CareerSetupViewModel
    {
        public ObservableCollection<TabRow> RosterTabs { get; } = new ObservableCollection<TabRow>();
        public ObservableCollection<FoldGroup<ClassRow>> TypeGroups { get; } = new ObservableCollection<FoldGroup<ClassRow>>();
        public ObservableCollection<CartRow> Lineup { get; } = new ObservableCollection<CartRow>();
        public ObservableCollection<FactCell> DetailFacts { get; } = new ObservableCollection<FactCell>();
        public ObservableCollection<LoadoutRow> Loadouts { get; } = new ObservableCollection<LoadoutRow>();
        public ObservableCollection<BalanceRow> Balance { get; } = new ObservableCollection<BalanceRow>();
        private readonly List<ClassRow> _rows = new List<ClassRow>();
        private readonly Dictionary<string, bool> _folded = new Dictionary<string, bool>();
        // ((Custom weapons, CS-rules R8) A sea start's ships are the pick's ships with their fits (Weapons.Ships); an air start's squadrons these.)
        private readonly List<string> _squadrons = new List<string>();
        private List<CareerStarts.StartClass> _offered = new List<CareerStarts.StartClass>();
        private string _tab, _selectedUnit;
        private int _hullIndex;
        private const string ShipsTab = "ships", SubsTab = "subs", AirTab = "air";

        // ((Custom weapons) The ships picked with their weapons, their prices split into hull and weapons, and the WEAPONS
        // tab with the shared weapons editor: CareerWeapons, game-free; its changes count the pick again.)
        private CareerWeapons _weapons;
        public CareerWeapons Weapons
        {
            get
            {
                if (_weapons == null)
                {
                    _weapons = new CareerWeapons(() => Catalog, UnitImages.Profile, u => _rows.FirstOrDefault(r => r.Unit == u)?.DisplayName ?? Catalog.DisplayName(u));
                    // (A click in the editor counts only what the WEAPONS tab shows; the BUILDER tab's lists as it shows again.)
                    _weapons.Changed += () => Tally(full: false);
                    // ((1.0.1 rq-encyc)Each weapon row's (i): the game's weapon page through the screen's own window host (ReferenceFrom,
                    // Kit/UnitReference.Host), as Unit reference opens a class's; none while the host is missing. Looked up once a weapon.)
                    _weapons.Editor.HasReference = WeaponHasReference;
                    _weapons.Editor.OpenReference = weapon =>
                    {
                        if (_reference == null || !_reference(weapon, null))
                            Problem = "The unit reference isn't available here.";
                    };
                }
                return _weapons;
            }
        }

        private readonly Dictionary<string, bool> _weaponReferences = new Dictionary<string, bool>();

        private bool WeaponHasReference(string weapon)
        {
            if (_reference == null || ReferenceUnavailable != null || weapon == null)
                return false;
            if (!_weaponReferences.TryGetValue(weapon, out bool has))
                _weaponReferences[weapon] = has = UnitReference.Available(weapon);
            return has;
        }

        // (The screen's tick, a few times a second: the editor's refusal put away once its seconds are up. Nothing else.)
        internal void Tick() => _weapons?.Refresh();

        public int Budget => CareerStarts.Budget(_campaign);
        public string PointsLeft { get; private set; } = "";
        public Brush PointsLeftInk { get; private set; } = SetupInk.White;
        public string ForceValue { get; private set; } = "";
        public string BudgetPoints { get; private set; } = "";
        public string BudgetOf { get; private set; } = "";
        // ((Custom weapons) The bar in two colours: the hulls (orange, red over the budget) and the weapons (blue), the rest the track;
        // under it Hulls, empty / Weapons / Left (a sea start's).)
        public Brush BudgetBrush { get; private set; } = SetupInk.Orange;
        public GridLength BudgetHullsWidth { get; private set; } = new GridLength(0, GridUnitType.Star);
        public GridLength BudgetWeaponsWidth { get; private set; } = new GridLength(0, GridUnitType.Star);
        public GridLength BudgetRestWidth { get; private set; } = new GridLength(1, GridUnitType.Star);
        public string BudgetHulls { get; private set; } = "";
        public string BudgetWeapons { get; private set; } = "";
        public string BudgetLeft { get; private set; } = "";
        public Visibility BudgetLinesVisibility => AirStart || FreeStart ? Visibility.Collapsed : Visibility.Visible;
        // ((The player chooses without points and starts the campaign with 0 points) A submarine start's
        // Budget box: its head, bar and lines gone, one sentence in their place; the strength bars and their
        // note stay.)
        public Visibility BudgetBoxVisibility => FreeStart ? Visibility.Collapsed : Visibility.Visible;
        public Visibility FreeBudgetVisibility => FreeStart ? Visibility.Visible : Visibility.Collapsed;
        public string FreeBudgetText => CareerWeapons.FreeBudgetText;
        // ((Custom weapons) Under the task force: the ships with no weapons, pointing to the WEAPONS tab.)
        public string EmptyWarning { get; private set; } = "";
        public Visibility EmptyWarningVisibility => string.IsNullOrEmpty(EmptyWarning) ? Visibility.Collapsed : Visibility.Visible;

        // --- The builder's tabs: BUILDER and (a sea start's) WEAPONS (Custom weapons) ---------------------------------------------

        private bool _weaponsTab;
        public Visibility BuilderVisibility => _weaponsTab ? Visibility.Collapsed : Visibility.Visible;
        public Visibility WeaponsVisibility => _weaponsTab ? Visibility.Visible : Visibility.Collapsed;
        public Visibility WeaponsTabVisibility => Weapons.HasWeaponsTab ? Visibility.Visible : Visibility.Collapsed;
        // ((At 150 %) The right column a little narrower on the WEAPONS tab (.62), so the editor keeps the Shipyard's
        // room for a weapon's name.)
        public GridLength RightColumnWidth => new GridLength(_weaponsTab ? 0.6f : 0.75f, GridUnitType.Star);
        public Brush BuilderTabFill => _weaponsTab ? SetupInk.Button : SetupInk.Orange;
        public Brush BuilderTabInk => _weaponsTab ? SetupInk.Muted : SetupInk.Header;
        public Brush WeaponsTabFill => _weaponsTab ? SetupInk.Orange : SetupInk.Button;
        public Brush WeaponsTabInk => _weaponsTab ? SetupInk.Header : SetupInk.Muted;
        private ICommand _builderTabCommand, _weaponsTabCommand;
        public ICommand BuilderTabCommand => _builderTabCommand ??= new DelegateCommand(_ => ShowTab(false));
        public ICommand WeaponsTabCommand => _weaponsTabCommand ??= new DelegateCommand(_ => ShowTab(true));

        // The WEAPONS tab opens on the ship chosen there before (or the first with launchers); an air start has none.
        private void ShowTab(bool weapons)
        {
            bool was = _weaponsTab;
            _weaponsTab = weapons && Weapons.HasWeaponsTab;
            if (_weaponsTab)
                Weapons.Open();
            // (Back on BUILDER: its lists counted again, the WEAPONS tab's clicks having counted only what that tab shows.)
            else if (was)
                Count();
            foreach (string p in new[] { nameof(BuilderVisibility), nameof(WeaponsVisibility), nameof(WeaponsTabVisibility), nameof(BuilderTabFill), nameof(BuilderTabInk),
                                         nameof(WeaponsTabFill), nameof(WeaponsTabInk), nameof(RightColumnWidth) })
                OnChanged(p);
        }
        public string BalanceNote { get; private set; }
        public Visibility BalanceVisibility => AirStart ? Visibility.Collapsed : Visibility.Visible;
        public string Refused { get; private set; }
        public Visibility RefusedVisibility => string.IsNullOrEmpty(Refused) ? Visibility.Collapsed : Visibility.Visible;
        public string CatalogueNote { get; private set; }
        public Visibility CatalogueNoteVisibility => string.IsNullOrEmpty(CatalogueNote) ? Visibility.Collapsed : Visibility.Visible;
        public string TabNote { get; private set; } = "";
        public Visibility TabNoteVisibility => string.IsNullOrEmpty(TabNote) ? Visibility.Collapsed : Visibility.Visible;
        public string AddSlotText => AirStart ? "Add a squadron" : _startDef?.kind == CareerStartKind.Sub ? "Add a submarine" : "Add a ship";
        public string AddSlotNote { get; private set; } = "";
        // (A submarine start's slot has no points note: no empty line left under its words.)
        public Visibility AddSlotNoteVisibility => string.IsNullOrEmpty(AddSlotNote) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility AddSlotVisibility => _rows.Any(c => c.CanAdd) ? Visibility.Visible : Visibility.Collapsed;
        // The rail's force line.
        public string ForceSummary { get; private set; } = "step 03";
        public Brush ForceInk => (AirStart ? _squadrons.Count : Weapons.Ships.Count) > 0 ? SetupInk.Text : SetupInk.Dim;
        public string NavyChip => Navy?.name ?? StartScreenViewModel.NationName(_nation);
        public TextureSource NavyFlag => UnitImages.Flag(_nation);
        public string AlliedNote => "Rear Admiral and up: allied classes too";
        public string OrdersSummary { get; private set; } = "";

        // --- The group's name (the builder's name box) ----------------------------------------------------------------------------

        // ((The name box and Random) The name his group sails under: a navy-style suggestion (CareerStarts.SuggestedName) until he
        // types one; an air start's field's name, not his to change. Into the start with the pick (CareerStarts.Pick.Name).
        private string _forceName = "";
        private bool _forceNameTyped;
        public string ForceName
        {
            get => _forceName;
            set
            {
                if (Set(ref _forceName, value ?? ""))
                {
                    _forceNameTyped = true;
                    OnChanged(nameof(ForceNameNote));
                    OnChanged(nameof(ForceNameNoteVisibility));
                }
            }
        }

        // ((M1g-1) A name one of his side's groups starts the campaign under (case aside, CareerStarts.TakenNames): said
        // under the box; the navy names the group then.
        public string ForceNameNote => !AirStart && CareerStarts.CleanGroupName(_forceName) is string name && CareerStarts.TakenNames(_campaign, SideId).Contains(name)
            ? $"{name} is already a group of your side's: the navy will name yours." : "";
        public Visibility ForceNameNoteVisibility => string.IsNullOrEmpty(ForceNameNote) ? Visibility.Collapsed : Visibility.Visible;
        public bool ForceNameReadOnly => AirStart;
        public Visibility RandomNameVisibility => AirStart ? Visibility.Collapsed : Visibility.Visible;
        public ICommand RandomForceNameCommand { get; }

        private void SuggestForceName(bool kindChanged)
        {
            if (_startDef == null)
                return;
            if (AirStart)
                SetForceName(_campaign.Base(_startDef.@base ?? "")?.name ?? _startDef.name);
            else if (kindChanged || !_forceNameTyped)
                SetForceName(CareerStarts.SuggestedName(_campaign, _nation, _startDef.kind == CareerStartKind.Sub, (int)(Commanders.Roll($"forcename/{_nation}/{_startDef.id}") * 0x7fffffff) & 0x7fffffff));
            OnChanged(nameof(ForceNameReadOnly));
            OnChanged(nameof(RandomNameVisibility));
        }

        private void DrawForceName()
        {
            if (_startDef == null || AirStart)
                return;
            SetForceName(CareerStarts.SuggestedName(_campaign, _nation, _startDef.kind == CareerStartKind.Sub, _random.Next() & 0x7fffffff));
            _forceNameTyped = true;
        }

        private void SetForceName(string name)
        {
            _forceName = name ?? "";
            _forceNameTyped = false;
            OnChanged(nameof(ForceName));
            OnChanged(nameof(ForceNameNote));
            OnChanged(nameof(ForceNameNoteVisibility));
        }

        // --- The catalogue ------------------------------------------------------------------------------------------------------

        private bool AirStart => _startDef?.kind == CareerStartKind.Air;
        private bool TaskForceStart => _startDef?.kind == CareerStartKind.Tf;
        // ((Rather than a larger budget, as the player has only one submarine, as in Cold Waters: the player chooses without points and
        // starts the campaign with 0 points) The one switch for a submarine start,
        // as AirStart is for an air start: no point figure anywhere in the builder (the header, the class list, Unit details, the one button "Take
        // this boat", the task force's lines, the Budget box, the WEAPONS tab), nothing refused or greyed for its cost (CareerWeapons.Free, Core's
        // CareerStarts.Free). A task force and an air start exactly as before.
        private bool FreeStart => CareerStarts.Free(_startDef);

        // (A class's ratings, computed once for the screen: the rows, the details and the balance all ask.)
        private readonly Dictionary<string, (int Aaw, int Asuw, int Asw)> _ratings = new Dictionary<string, (int Aaw, int Asuw, int Asw)>();

        private (int Aaw, int Asuw, int Asw) RatingsOf(string unit) => _ratings.TryGetValue(unit, out var r) ? r : _ratings[unit] = CareerForce.Ratings(Catalog, unit);

        // ((Custom weapons, Career fit choice) In a named fit picked in Unit details (null: her fit of the year, RatingsOf(unit)).)
        private (int Aaw, int Asuw, int Asw) RatingsOf(string unit, string loadout) =>
            loadout == null ? RatingsOf(unit) : _ratings.TryGetValue($"{unit}|{loadout}", out var r) ? r : _ratings[$"{unit}|{loadout}"] = CareerForce.Ratings(Catalog, unit, null, loadout);

        // ((M1f-2) The rows made once per nation and start kind (an air start's per field too): another start of the same
        // kind only counts again.
        private string _rowsKey;

        private void FillCatalogue()
        {
            string key = _startDef == null ? null : $"{_nation}|{_startDef.kind}|{(AirStart ? _startDef.@base : "")}";
            OrdersSummary = _startDef == null ? "" : $"{_startDef.name} · {CommandLine} from the {NavyChip} · {KindRule()}";
            OnChanged(nameof(OrdersSummary));
            if (key != null && key == _rowsKey)
            {
                Offer();
                OnChanged(nameof(AddSlotText));
                Count();
                return;
            }
            _rowsKey = key;
            _rows.Clear();
            _offered = new List<CareerStarts.StartClass>();
            CatalogueNote = "";
            if (_startDef != null && _nation != null)
            {
                try
                {
                    _offered = AirStart ? CareerStarts.AirTypes(_campaign, Catalog, _startDef, _nation)
                        : CareerStarts.Catalogue(_campaign, Catalog, _nation).Where(c => _startDef.kind != CareerStartKind.Sub || c.Submarine).ToList();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Career setup: the catalogue of {_nation} can't be read: {e}");
                    CatalogueNote = "The catalogue can't be read: see the log.";
                }
            }
            // (What may no longer be picked dropped: another field's types.)
            Offer();
            _squadrons.RemoveAll(u => _offered.All(c => c.Unit != u));
            foreach (CareerStarts.StartClass c in _offered)
            {
                try
                {
                    _rows.Add(AirStart ? AircraftRow(c) : ShipRow(c));
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Career setup: the row of {c.Unit} can't be made: {e.Message}");
                }
            }
            if (_offered.Count == 0 && CatalogueNote.Length == 0 && _startDef != null)
                CatalogueNote = $"{StartScreenViewModel.NationName(_nation)} has nothing to pick for this start.";
            // (The game's roster tabs: those the start takes.)
            RosterTabs.Clear();
            foreach ((string id, string name) in new[] { (ShipsTab, "Ships"), (SubsTab, "Submarines"), (AirTab, "Aircraft") })
                if (_rows.Any(r => TabOf(r) == id))
                {
                    string t = id;
                    RosterTabs.Add(new TabRow { Id = t, Name = name, Command = new DelegateCommand(_ => ChooseTab(t)) });
                }
            if (RosterTabs.All(t => t.Id != _tab))
                _tab = RosterTabs.FirstOrDefault()?.Id;
            if (_selectedUnit == null || _rows.All(c => c.Unit != _selectedUnit))
                _selectedUnit = _rows.FirstOrDefault(r => TabOf(r) == _tab)?.Unit;
            OnChanged(nameof(CatalogueNote));
            OnChanged(nameof(CatalogueNoteVisibility));
            OnChanged(nameof(AddSlotText));
            OnChanged(nameof(BalanceVisibility));
            OnChanged(nameof(BudgetBoxVisibility));
            OnChanged(nameof(FreeBudgetVisibility));
            OnChanged(nameof(AddToForceVisibility));
            OnChanged(nameof(TakeBoatVisibility));
            OnChanged(nameof(NavyChip));
            OnChanged(nameof(NavyFlag));
            ChooseTab(_tab);
            Count();
        }

        // ((Custom weapons) The ships' offer: a sea start's classes, the budget, the flagship first in a task force; an air start none, and the
        // BUILDER tab, the only one it has.)
        private void Offer()
        {
            // ((Career fit choice) The fits open at the rank a Career starts at, the one Core takes the start at: CareerStarts.StartRank.)
            Weapons.Offer(_campaign, _startDef, _nation, _offered, CareerStarts.StartRank);
            if (_weaponsTab && !Weapons.HasWeaponsTab)
                ShowTab(false);
            else
                OnChanged(nameof(WeaponsTabVisibility));
            OnChanged(nameof(EmptyHead));
            OnChanged(nameof(PriceHead));
            OnChanged(nameof(EmptyColumnWidth));
            OnChanged(nameof(PriceColumnWidth));
        }

        private string TabOf(ClassRow row) => AirStart ? AirTab : row.Submarine ? SubsTab : ShipsTab;

        private string KindRule()
        {
            int subs = CareerStarts.SubsMost(_campaign);
            return _startDef?.kind switch
            {
                CareerStartKind.Air => $"each squadron {CareerStarts.SquadronSize} aircraft, half price, heavy bombers full",
                CareerStartKind.Sub => subs == 1 ? "a submarine start takes one boat only" : $"a submarine start takes 1 to {subs} boats",
                _ => "at least one surface ship; submarines may sail with it",
            };
        }

        // A ship's or submarine's row: "Class (year)" (the game's class name and first year in service), its badges, the game's profile picture,
        // its price. (No versions under it: her fits are chosen in Unit details.)
        private ClassRow ShipRow(CareerStarts.StartClass c)
        {
            ShipSpec spec = Catalog.Ship(c.Unit);
            (string abbr, string type, string cls) = UnitCatalog.TypeOf(c.Unit);
            int year = UnitCatalog.ServiceYear(c.Unit);
            string name = string.IsNullOrWhiteSpace(cls) || cls == c.Unit ? Catalog.DisplayName(c.Unit) : cls.Trim();
            bool helicopter = spec.AirGroup.Any(g => g.Count > 0 && Catalog.Aircraft(g.Aircraft)?.Helicopter == true);
            bool deck = spec.AirGroup.Any(g => g.Count > 0 && Catalog.Aircraft(g.Aircraft) is AircraftSpec a && !a.Helicopter);
            // ((1.0.5 fix, a game not in English) Its category by the English code (ShipSpec.TypeAbbr: UnitCatalog.EnglishType), the code shown
            // the game's own in the player's language (TypeOf): in a Russian game every class had fallen under "Other ships".)
            var row = new ClassRow
            {
                Unit = c.Unit, Price = c.Price, Submarine = c.Submarine, Category = UnitCategories.OfShip(c.Unit, spec.TypeAbbr, false), Abbr = abbr, DisplayName = name,
                // ((Custom weapons) Under the list's header Class / Year / Empty / Standard: the year a column of its own, the empty
                // price beside the standard one when it has pools, the numbers alone.)
                Name = name, Year = year > 0 ? $"{year}" : "", Flag = UnitImages.Flag(_nation), Profile = UnitImages.Profile(c.Unit), ProfileWidth = ClassProfileWidth,
                // (A submarine start's rows: no price, and no column for one.)
                EmptyColumnWidth = EmptyColumnWidth, PriceColumnWidth = PriceColumnWidth,
                Placeholder = string.IsNullOrEmpty(abbr) ? "SHIP" : abbr, PriceText = FreeStart ? "" : $"{c.Price}", EmptyText = Weapons.EmptyPriceText(c),
                HelipadVisibility = helicopter ? Visibility.Visible : Visibility.Collapsed, DeckVisibility = deck ? Visibility.Visible : Visibility.Collapsed,
            };
            // (Her fit of the year: the list's Add.)
            row.AddCommand = new DelegateCommand(_ => Add(c));
            row.SelectCommand = new DelegateCommand(_ => Select(c.Unit));
            return row;
        }

        // An aircraft type's row, a squadron of CareerStarts.SquadronSize: its picture when the game has one, the squadron's price.
        private ClassRow AircraftRow(CareerStarts.StartClass c)
        {
            AircraftSpec spec = Catalog.Aircraft(c.Unit);
            int year = UnitCatalog.ServiceYear(c.Unit);
            string name = Catalog.DisplayName(c.Unit).Trim();
            var row = new ClassRow
            {
                Unit = c.Unit, Price = c.Price, Category = UnitCategories.OfAircraft(spec?.Roles), DisplayName = name, Abbr = UnitCatalog.TypeOf(c.Unit).Abbreviation,
                Name = name, Year = year > 0 ? $"{year}" : "", Flag = UnitImages.Flag(_nation), Profile = UnitImages.Profile(c.Unit), Placeholder = "AIR", ProfileWidth = ClassProfileWidth,
                PriceText = $"{c.Price}", HelipadVisibility = spec?.Helicopter == true ? Visibility.Visible : Visibility.Collapsed,
            };
            row.AddCommand = new DelegateCommand(_ => Add(c));
            row.SelectCommand = new DelegateCommand(_ => Select(c.Unit));
            return row;
        }

        // "Default", "AntiShip" spaced: CareerWeapons.FitLabel, the one name of a fit everywhere on this screen. (The list's
        // versions called the game's Default fit "Standard", the Fit box "Default": "Default" now, the versions gone.)
        private static string LoadoutName(string loadout) => CareerWeapons.FitLabel(loadout);

        // ((Custom weapons) The class list's header over its rows' columns: Class / Year / Empty / Standard (an air start's
        // squadrons: Price, no Empty); the profile's column narrower when narrow, so the class keeps room for its name.)
        // (A submarine start's: CLASS and YEAR only.)
        public string EmptyHead => AirStart || FreeStart ? "" : "EMPTY";
        public string PriceHead => AirStart ? "PRICE" : FreeStart ? "" : "STANDARD";
        // ((Class and year only)The two price columns of the class list, head and rows alike: 44 and
        // 64 wide, none in a submarine start, so nothing empty is left after the year.)
        public GridLength EmptyColumnWidth => new GridLength(FreeStart ? 0 : 44);
        public GridLength PriceColumnWidth => new GridLength(FreeStart ? 0 : 64);
        public GridLength ClassProfileWidth => new GridLength(_narrow ? 64 : 96);

        // The tab's rows in their type groups (the Shipyard's order), each folding; a group folded stays folded.
        private void ChooseTab(string tab)
        {
            _tab = tab;
            foreach (TabRow t in RosterTabs)
                t.Selected = t.Id == tab;
            TypeGroups.Clear();
            foreach (var g in _rows.Where(r => TabOf(r) == tab).GroupBy(r => r.Category).OrderBy(g => UnitCategories.OrderOf(g.Key)))
            {
                string name = g.Key;
                var group = new FoldGroup<ClassRow> { Name = name, Count = $"{g.Count()}", Items = g.OrderBy(r => r.Price).ThenBy(r => r.Name, StringComparer.Ordinal).ToList() };
                group.Expanded = !_folded.TryGetValue($"{tab}|{name}", out bool folded) || !folded;
                group.ToggleCommand = new DelegateCommand(_ =>
                {
                    group.Expanded = !group.Expanded;
                    _folded[$"{tab}|{name}"] = !group.Expanded;
                });
                TypeGroups.Add(group);
            }
            int subs = CareerStarts.SubsMost(_campaign);
            TabNote = tab == SubsTab ? (_startDef?.kind == CareerStartKind.Sub ? (subs == 1 ? "A submarine start takes one boat only." : $"A submarine start takes 1 to {subs} boats.")
                                                                              : "Submarines may sail with your task force; submarines alone are a submarine start.")
                : tab == AirTab ? $"Each squadron is {CareerStarts.SquadronSize} aircraft at {_campaign.Base(_startDef?.@base ?? "")?.name ?? "your field"}, at half price (heavy bombers full)."
                : "";
            OnChanged(nameof(TabNote));
            OnChanged(nameof(TabNoteVisibility));
            if (_rows.FirstOrDefault(r => r.Unit == _selectedUnit) is ClassRow chosen && TabOf(chosen) != tab)
                _selectedUnit = _rows.FirstOrDefault(r => TabOf(r) == tab)?.Unit ?? _selectedUnit;
            Select(_selectedUnit);
        }

        private void Select(string unit)
        {
            if (unit != _selectedUnit)
            {
                _hullIndex = 0;
                // ((Custom weapons, Career fit choice) A class opened: her fit of the year picked, so that ignoring the choice
                // changes nothing.)
                _detailLoadout = null;
                // ((M1g-1) A reference that couldn't open on the class before: its line gone with the next class.)
                Problem = "";
            }
            _selectedUnit = unit;
            foreach (ClassRow row in _rows)
                row.Selected = row.Unit == unit;
            ShowDetails();
        }

        // --- Unit details -------------------------------------------------------------------------------------------------------

        public TextureSource DetailFlag { get; private set; }
        public string DetailClass { get; private set; } = "";
        public string DetailYear { get; private set; } = "";
        public string DetailTitle { get; private set; } = "";
        public string DetailSub { get; private set; } = "";
        public string HullLine { get; private set; } = "";
        public Visibility HullArrowsVisibility { get; private set; } = Visibility.Collapsed;
        public ICommand HullBackCommand { get; }
        public ICommand HullOnCommand { get; }
        public TextureSource DetailProfile { get; private set; }
        public Visibility DetailProfileVisibility => DetailProfile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DetailPlaceholderVisibility => DetailProfile == null ? Visibility.Visible : Visibility.Collapsed;
        public string DetailPlaceholder { get; private set; } = "";
        public string DetailPrice { get; private set; } = "";
        // (The pill gone with its price: a submarine start's.)
        public Visibility DetailPriceVisibility => DetailPrice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string DeckLine { get; private set; } = "";
        public string DeckNote { get; private set; } = "";
        // ((Custom weapons) A class with pools: "Fits · standard weapons", each fit its standard weapons' points.)
        public string LoadoutsHeader => AirStart ? "Loadouts (each carried)" : _selectedUnit == null ? "Loadouts" : Weapons.LoadoutsHeader(_selectedUnit);
        // ((Custom weapons) "Hull, empty 86" and "With her standard weapons 172" (one line when narrow); "Add to task force · 172"
        // beside "Add empty · 86". A class without pools, an aircraft type: the one Add button as before.)
        public string DetailHull { get; private set; } = "";
        public string DetailWithWeapons { get; private set; } = "";
        // ((Custom weapons, Career fit choice) "Hull, empty, in the Default fit" for a class of several fits.)
        public string DetailHullLabel { get; private set; } = "Hull, empty";
        public string HullCompact => $"{DetailHullLabel} {DetailHull} · with her standard weapons {DetailWithWeapons}";
        // ((Custom weapons, Career fit choice) The fit picked in Unit details (null: her fit of the year): the price
        // pill, the totals and both Add buttons follow it; the ship joins in it.)
        private string _detailLoadout;
        // (A submarine start's fits carry no price.)
        public string LoadoutsNote => AirStart ? "" : FreeStart ? "standard weapons" : "standard weapons · price";
        private bool _detailPooled;
        public Visibility HullWideVisibility => _detailPooled && !_narrow ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HullNarrowVisibility => _detailPooled && _narrow ? Visibility.Visible : Visibility.Collapsed;
        public string AddPriceText { get; private set; } = "";
        public string AddEmptyText { get; private set; } = "";
        // (A submarine start's one button, "Take this boat", in place of "Add to task force · N" (Add empty is
        // never offered there: CareerWeapons.OffersEmpty).)
        public Visibility AddToForceVisibility => FreeStart ? Visibility.Collapsed : Visibility.Visible;
        public Visibility TakeBoatVisibility => FreeStart ? Visibility.Visible : Visibility.Collapsed;
        public string TakeBoatText => CareerWeapons.TakeBoatText;
        public Visibility AddEmptyVisibility => _detailPooled ? Visibility.Visible : Visibility.Collapsed;
        public GridLength AddEmptyColumn => _detailPooled ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        public GridLength AddEmptyGap => new GridLength(_detailPooled ? 8 : 0);
        public ICommand AddEmptyCommand { get; }
        // (Whether Add empty is offered and allowed, and its tip: CareerWeapons'.)
        private CareerStarts.StartClass SelectedClass => _offered.FirstOrDefault(o => o.Unit == _selectedUnit);
        public bool CanAddEmpty => Weapons.CanAddEmpty(SelectedClass, _detailLoadout);
        public string AddEmptyTip => Weapons.AddEmptyTip(SelectedClass, _detailLoadout);
        public Visibility LoadoutsVisibility => Loadouts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string DetailText { get; private set; } = "";
        public Visibility DetailsVisibility => _selectedUnit != null ? Visibility.Visible : Visibility.Collapsed;
        public ICommand AddSelectedCommand { get; }
        // ((Custom weapons, Career fit choice) A ship in the fit picked (a squadron as before: its class row's).)
        public bool CanAddSelected => AirStart || _detailLoadout == null ? _rows.FirstOrDefault(r => r.Unit == _selectedUnit)?.CanAdd == true : Weapons.CanAdd(SelectedClass, _detailLoadout);
        public string AddSelectedTip => AirStart || _detailLoadout == null ? _rows.FirstOrDefault(r => r.Unit == _selectedUnit)?.AddTip ?? "Choose a class."
            : SelectedClass == null ? "Choose a class." : Weapons.AddTip(SelectedClass, _detailLoadout);
        public ICommand ReferenceCommand { get; }
        public bool CanReference => _selectedUnit != null && _reference != null && ReferenceUnavailable == null && UnitReference.Available(_selectedUnit);
        public string ReferenceTip => ReferenceUnavailable ?? (CanReference ? "Opens the game's reference on this class" : "The unit reference isn't available here.");

        // (("Unit reference" opens the game's reference window) Set by the screen (UI/Start/StartScreen): the game's reference opened
        // from the screen's own window host; or why it can't open here (the button greyed with it).
        private Func<string, string, bool> _reference;
        internal string ReferenceUnavailable { get; private set; }

        internal void ReferenceFrom(Func<string, string, bool> open, string unavailable)
        {
            _reference = open;
            ReferenceUnavailable = unavailable;
            OnChanged(nameof(CanReference));
            OnChanged(nameof(ReferenceTip));
        }

        private void OpenReference()
        {
            if (!CanReference)
                return;
            string loadout = AirStart ? null : _detailLoadout ?? Catalog.Ship(_selectedUnit)?.DefaultLoadout;
            if (!_reference(_selectedUnit, loadout))
                Problem = "The unit reference isn't available here.";
        }

        // ((The pick honoured, shown in the row) The arrows step through the hulls the start can give (Weapons.HullsOf: the
        // campaign's list for the class, else the game's hulls in service); the one shown is the one Add takes.)
        private void StepHull(int by)
        {
            if (AirStart || _selectedUnit == null || Weapons.HullsOf(_selectedUnit).Count < 2)
                return;
            _hullIndex = Weapons.StepHull(_selectedUnit, _hullIndex, by);
            ShowDetails();
        }

        // (The chosen class's details: the hulls, the large profile and its price, the title, the class line, what it embarks, its
        // loadouts, four figures, the game's description and its role in the group.)
        private void ShowDetails()
        {
            DetailFacts.Clear();
            Loadouts.Clear();
            ClassRow row = _rows.FirstOrDefault(r => r.Unit == _selectedUnit);
            DetailFlag = row?.Flag;
            DetailClass = row?.DisplayName ?? "";
            int year = row == null ? 0 : UnitCatalog.ServiceYear(row.Unit);
            DetailYear = year > 0 ? $"{year}" : "";
            DetailTitle = row?.DisplayName ?? "";
            DetailSub = "";
            HullLine = "";
            HullArrowsVisibility = Visibility.Collapsed;
            DetailProfile = row?.Profile;
            DetailPlaceholder = row?.Placeholder ?? "";
            CareerStarts.StartClass offered = row == null ? null : _offered.FirstOrDefault(o => o.Unit == row.Unit);
            // ((Custom weapons, Career fit choice) Everything below in the fit picked (one no longer of her class: her fit of the year).)
            ShipSpec fitted = row == null || AirStart ? null : Catalog.Ship(row.Unit);
            string loadout = _detailLoadout = Weapons.DetailFit(offered, _detailLoadout);
            _detailPooled = Weapons.OffersEmpty(offered, loadout);
            DetailPrice = row == null ? "" : AirStart || offered == null ? $"{row.Price} pts" : Weapons.DetailPrice(offered, loadout);
            DetailHull = _detailPooled ? $"{Weapons.EmptyPriceOf(offered, loadout):N0}" : "";
            DetailWithWeapons = _detailPooled ? $"{Weapons.StandardPriceOf(offered, loadout):N0}" : "";
            DetailHullLabel = fitted != null && fitted.Loadouts.Count > 1 ? $"Hull, empty, in the {CareerWeapons.FitLabel(loadout ?? fitted.DefaultLoadout)} fit" : "Hull, empty";
            AddPriceText = AirStart ? "" : Weapons.AddPriceText(offered, loadout);
            AddEmptyText = _detailPooled ? Weapons.AddEmptyText(offered, loadout) : "";
            DeckLine = "";
            DeckNote = "";
            DetailText = "";
            if (row != null)
            {
                try
                {
                    if (AirStart)
                        AircraftDetails(row);
                    else
                        ShipDetails(row);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Career setup: the details of {row.Unit} can't be read: {e.Message}");
                }
            }
            foreach (string p in new[] { nameof(DetailFlag), nameof(DetailClass), nameof(DetailYear), nameof(DetailTitle), nameof(DetailSub), nameof(HullLine), nameof(HullArrowsVisibility),
                                         nameof(DetailProfile), nameof(DetailProfileVisibility), nameof(DetailPlaceholderVisibility), nameof(DetailPlaceholder), nameof(DetailPrice), nameof(DetailPriceVisibility),
                                         nameof(DeckLine), nameof(DeckNote), nameof(LoadoutsHeader), nameof(LoadoutsVisibility), nameof(DetailText), nameof(DetailsVisibility),
                                         nameof(CanAddSelected), nameof(AddSelectedTip), nameof(CanReference), nameof(ReferenceTip), nameof(DetailHull), nameof(DetailWithWeapons),
                                         nameof(HullCompact), nameof(HullWideVisibility), nameof(HullNarrowVisibility), nameof(AddPriceText), nameof(AddEmptyText),
                                         nameof(AddEmptyVisibility), nameof(AddEmptyColumn), nameof(AddEmptyGap), nameof(CanAddEmpty), nameof(AddEmptyTip),
                                         nameof(DetailHullLabel), nameof(LoadoutsNote), nameof(LoadoutsMaxHeight) })
                OnChanged(p);
        }

        // ((Custom weapons, Career fit choice) A fit row clicked: that fit picked for the next ship added (one not open
        // to him does nothing: CareerWeapons.PickDetailFit, tested there); the details shown again in it.)
        private void PickDetailFit(string loadout)
        {
            string picked = Weapons.PickDetailFit(SelectedClass, _detailLoadout, loadout);
            if (picked == _detailLoadout)
                return;
            _detailLoadout = picked;
            ShowDetails();
        }

        private void ShipDetails(ClassRow row)
        {
            ShipSpec spec = Catalog.Ship(row.Unit);
            (string abbr, string type, _) = UnitCatalog.TypeOf(row.Unit);
            List<string> names = Weapons.HullsOf(row.Unit);
            int hulls = names.Count;
            if (hulls > 0)
            {
                _hullIndex = Math.Max(0, Math.Min(hulls - 1, _hullIndex));
                DetailTitle = names[_hullIndex];
                HullLine = hulls == 1 ? $"the one hull of the class in {_year}" : $"hull {_hullIndex + 1} of {hulls} in {_year}";
                HullArrowsVisibility = hulls > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            DetailSub = $"{row.DisplayName} class - {(string.IsNullOrWhiteSpace(type) ? abbr : type.Trim())}";
            // What it embarks: its helicopters or its air wing.
            var air = spec.AirGroup.Where(g => g.Count > 0).Select(g => (Name: Catalog.Aircraft(g.Aircraft)?.DisplayName?.Trim() ?? g.Aircraft, g.Count, Helicopter: Catalog.Aircraft(g.Aircraft)?.Helicopter == true)).ToList();
            if (air.Count == 0)
            {
                DeckLine = "Aircraft: none";
                DeckNote = "no aircraft embarked";
            }
            else
            {
                DeckLine = air.All(a => a.Helicopter) ? "Helicopters embarked" : "Air wing embarked";
                DeckNote = string.Join(", ", air.Take(4).Select(a => $"{a.Name} x{a.Count}")) + (air.Count > 4 ? $" and {air.Count - 4} more" : "") + ", free with the ship";
            }
            // The loadouts (the class's one fit when it has a single one).
            IEnumerable<ShipLoadout> fits = spec.Loadouts.Count > 0 ? spec.Loadouts.OrderBy(l => l.Year) : new[] { new ShipLoadout { Name = spec.DefaultLoadout, Ammo = spec.Ammo } };
            CareerStarts.StartClass offered = _offered.FirstOrDefault(o => o.Unit == row.Unit);
            // ((Custom weapons, Career fit choice) The fits a choice: a click picks one (the round mark and the orange
            // edge), her fit of the year picked when the class is opened; each priced as the ship in it with its standard weapons (172 / 208 for a 1985
            // Perry's Default and Late); one not open to him greyed with why ("from 1986", "at Captain": Core's FitLock), its click doing nothing.)
            string picked = _detailLoadout ?? spec.DefaultLoadout;
            foreach (ShipLoadout fit in fits)
            {
                string name = fit.Name;
                bool yearFit = name == spec.DefaultLoadout, on = name == picked;
                string locked = offered == null ? null : this.Weapons.FitLock(offered, name);
                Loadouts.Add(new LoadoutRow
                {
                    Name = Refits.LoadoutName(name), Tag = yearFit && spec.Loadouts.Count > 1 ? "fit of the year" : "", Weapons = WeaponNames(fit.Ammo),
                    Year = locked ?? (fit.Year > 0 ? $"{fit.Year}" : ""),
                    PriceText = FreeStart ? "" : offered == null ? $"{row.Price} pts" : this.Weapons.LoadoutPrice(offered, name),
                    On = on, Unlocked = locked == null, Mark = offered != null,
                    Tip = locked != null ? $"The {Refits.LoadoutName(name)} fit can't be bought: {locked}."
                        : (yearFit ? $"The fit your ships sail with in {_year}" : fit.Year > 0 ? $"An earlier fit of the class, from {fit.Year}" : "A fit of the class")
                          + (on ? ": picked." : ": click to pick it for the next ship you add."),
                    ChooseCommand = new DelegateCommand(_ => PickDetailFit(name)),
                });
            }
            double flank = UnitCatalog.FlankKnots(row.Unit);
            // ((Custom weapons, Career fit choice) Rated in the fit picked: once per class and fit.)
            var r = RatingsOf(row.Unit, _detailLoadout);
            DetailFacts.Add(new FactCell { Label = "Displacement", Value = $"{spec.DisplacementT:#,0} t" });
            DetailFacts.Add(new FactCell { Label = "Speed / range", Value = (flank > 0 ? $"{flank:0} kn · " : "") + (spec.Nuclear ? "nuclear" : $"{spec.EnduranceNm:#,0} nm") });
            DetailFacts.Add(new FactCell { Label = "Ratings (0-9)", Value = $"AAW {r.Aaw} · ASW {r.Asw} · ASuW {r.Asuw}" });
            List<string> sensors = (spec.Facts?.Sensors ?? new List<SensorFact>()).Where(s => s.Kind == "Radar" || s.Kind == "Sonar").Select(s => s.Name?.Trim()).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Take(3).ToList();
            DetailFacts.Add(new FactCell { Label = "Sensors", Value = sensors.Count > 0 ? string.Join(", ", sensors) : "—" });
            string description = UnitCatalog.Description(row.Unit);
            string role = CareerForce.RoleInGroup(row.Category, row.Submarine, r);
            string hullsNote = hulls > 1 ? $" {hulls} named hulls of the class in {_year}: the one shown above is the one you add, unless a ship of your side already bears the name." : "";
            DetailText = $"{description}{(description.Length > 0 ? "\n\n" : "")}In your group: {char.ToLowerInvariant(role[0])}{role.Substring(1)}.{hullsNote}";
        }

        private void AircraftDetails(ClassRow row)
        {
            AircraftSpec spec = Catalog.Aircraft(row.Unit);
            DetailSub = $"{row.Category} · a squadron of {CareerStarts.SquadronSize}{(CareerStarts.IsBomber(Catalog, row.Unit) ? " · heavy bomber, full price" : "")}";
            DeckLine = $"Based at {_campaign.Base(_startDef?.@base ?? "")?.name ?? "your field"}";
            DeckNote = $"{CareerStarts.SquadronSize} aircraft for {row.Price} pts";
            foreach (LoadoutSpec loadout in (spec?.Loadouts ?? new List<LoadoutSpec>()).Where(l => !string.IsNullOrWhiteSpace(l.Name)).GroupBy(l => l.Name).Select(g => g.First()).Take(5))
                Loadouts.Add(new LoadoutRow { Name = LoadoutName(loadout.Name), Weapons = WeaponNames(loadout.Weapons), Tip = "Carried by the squadron: chosen for each mission." });
            List<string> sensors = (spec?.Sensors ?? new List<SensorFact>()).Select(s => s.Name?.Trim()).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Take(3).ToList();
            DetailFacts.Add(new FactCell { Label = "Cruise / range", Value = $"{spec?.CruiseKnots ?? 0:0} kn · {spec?.CruiseRangeNm ?? 0:#,0} nm" });
            DetailFacts.Add(new FactCell { Label = "Squadron", Value = $"{CareerStarts.SquadronSize} aircraft" });
            DetailFacts.Add(new FactCell { Label = "Sensors", Value = sensors.Count > 0 ? string.Join(", ", sensors) : "—" });
            DetailFacts.Add(new FactCell { Label = "Price", Value = $"{row.Price} pts the squadron" });
            string description = UnitCatalog.Description(row.Unit);
            string role = CareerForce.RoleInSquadrons(row.Category);
            DetailText = $"{description}{(description.Length > 0 ? "\n\n" : "")}At your field: {char.ToLowerInvariant(role[0])}{role.Substring(1)}.";
        }

        // A fit's main weapons, the game's names: "Tartar SAM (42) - ASROC (8) - Mk 46 (12)" (no countermeasures nor sonobuoys).
        private string WeaponNames(Dictionary<string, int> ammo) =>
            string.Join(" - ", (ammo ?? new Dictionary<string, int>()).Where(a => a.Value > 0 && Catalog.AmmoCategory(a.Key) != AmmoCategory.Countermeasure && Catalog.AmmoCategory(a.Key) != AmmoCategory.Sonobuoy)
                .OrderByDescending(a => Catalog.AmmoCategory(a.Key) == AmmoCategory.Missile).ThenByDescending(a => a.Value).Take(3)
                .Select(a => $"{Catalog.AmmoName(a.Key)?.Trim()} ({a.Value})"));

        // --- The pick -------------------------------------------------------------------------------------------------------------

        // ((Custom weapons, CS-rules R8) A ship added with her standard weapons ("Add to task force", the class row's Add: no fit of
        // her own, her standard price) or empty ("Add empty": Fits.Empty, her empty price; loaded on the WEAPONS tab); a squadron as before. Whether
        // each may be added: CareerWeapons' (the last count's points left, a submarine start's boats).)
        // ((Custom weapons, Career fit choice) Unit details' buttons in the fit picked there (`loadout`); the class list's Add in her fit of the year.)
        // ((The pick honoured, shown in the row) Unit details' buttons with the hull the arrows show (`hull`; null: the class
        // list's Add, none picked); the arrows then on the next hull not in the task force.)
        private void Add(CareerStarts.StartClass c, bool empty = false, string loadout = null, string hull = null)
        {
            if (empty ? !Weapons.CanAddEmpty(c, loadout) : !Weapons.CanAdd(c, loadout))
                return;
            if (AirStart)
                _squadrons.Add(c.Unit);
            else
            {
                Weapons.Add(c, empty, loadout, hull);
                if (hull != null && c.Unit == _selectedUnit)
                    _hullIndex = Weapons.NextHull(c.Unit, _hullIndex);
            }
            Select(c.Unit);
            Count();
        }

        private void AddSelected(bool empty = false)
        {
            if (SelectedClass is CareerStarts.StartClass c)
                Add(c, empty, AirStart ? null : _detailLoadout, AirStart ? null : Weapons.ShownHull(c.Unit, _hullIndex));
        }

        // (A ship taken out takes her fit with her: Weapons.RemoveAt.)
        private void Remove(int index)
        {
            if (AirStart)
            {
                if (index >= 0 && index < _squadrons.Count)
                    _squadrons.RemoveAt(index);
            }
            else
                Weapons.RemoveAt(index);
            Count();
        }

        // ((Custom weapons, CS-rules R8) The pick: a sea start's ships with their fits (Pick.Ships only, never Units), or an air start's squadrons: CareerWeapons.Pick.)
        private CareerStarts.Pick Pick() => Weapons.Pick(_squadrons, _forceName);

        private void Count() => Tally(full: true);

        // (The live counter: the pick's cost (CareerStarts.CostOf, from the cached lists), the bar, what is against it (Refused); each
        // Add greyed with why when it would go over the budget or past a submarine start's boats. The current task force: the FLAG tag
        // on a task force's first ship, the aircraft its ships embark under them, free; the group's balance as the game's flat bars.
        // ((Custom weapons) The counting is CareerWeapons' (Count, CanAdd, Lineup, Dots: tested without the game); each ship at
        // her price with "hull N · weapons N of M" under it, the ships with no rounds said under the list in Core's words; the bar in hulls and
        // weapons; the balance with each ship's weapons. (`full` false, a click in the WEAPONS tab's editor: only what that tab
        // shows (the points at the top, the budget panel, the balance, TAKE COMMAND, the tab itself); the BUILDER tab's lists as it shows again.)
        private void Tally(bool full)
        {
            Weapons.Count(_squadrons, _forceName);
            int cost = Weapons.Spent, budget = Budget, left = Weapons.Left;
            bool subsFull = Weapons.SubsFull;
            List<string> list = AirStart ? _squadrons : Weapons.Ships.Select(s => s.Unit).ToList();
            if (full)
            {
                Lineup.Clear();
                if (AirStart)
                    for (int i = 0; i < list.Count; i++)
                    {
                        int index = i;
                        ClassRow row = _rows.FirstOrDefault(o => o.Unit == list[i]);
                        Lineup.Add(new CartRow
                        {
                            Flag = row?.Flag, Name = row?.DisplayName ?? Catalog.DisplayName(list[i]), Note = $"{CareerStarts.SquadronSize} aircraft · {row?.Category}",
                            PriceText = $"{_offered.FirstOrDefault(o => o.Unit == list[i])?.Price ?? 0} pts", RemoveCommand = new DelegateCommand(_ => Remove(index)),
                        });
                    }
                else
                    foreach (CareerWeapons.LineupEntry entry in Weapons.Lineup())
                    {
                        int index = entry.Index;
                        string unit = entry.Ship.Unit;
                        ClassRow row = _rows.FirstOrDefault(o => o.Unit == unit);
                        // ((The pick shown in the row) Her hull picked in her row's name, her class then leading the note: "Talbot FFG-4",
                        // "Brooke · FFG · Default fit"; none picked, as before (CareerWeapons.Lineup).)
                        string name = entry.Name;
                        Lineup.Add(new CartRow
                        {
                            // ((Custom weapons, Career fit choice) Her fit, by the game's name: "FFG · Default fit".) (A
                            // submarine start's boat her weapons in words after it, "SSN · Default fit · standard weapons", and no
                            // points (entry.PriceText and the split empty: CareerWeapons).)
                            Flag = row?.Flag, Name = name, Note = $"{entry.NoteLead}{row?.Abbr}{(Weapons.FitLoadout(entry.Ship) is string fit ? $" · {CareerWeapons.FitLabel(fit)} fit" : "")}"
                                                                  + (FreeStart ? $" · {Weapons.WeaponsWords(entry.Ship)}" : ""),
                            PriceText = entry.PriceText, FlagshipVisibility = entry.Flagship ? Visibility.Visible : Visibility.Collapsed, Fill = entry.Flagship ? SetupInk.Button : SetupInk.Clear,
                            RemoveCommand = new DelegateCommand(_ => Remove(index)), SplitHead = entry.SplitHead, SplitTail = entry.SplitTail, SplitInk = entry.None ? SetupInk.Strained : SetupInk.Muted,
                        });
                        foreach (var g in (Catalog.Ship(unit)?.AirGroup ?? new List<(string Aircraft, int Count)>()).Where(g => g.Count > 0).Take(3))
                            Lineup.Add(new CartRow
                            {
                                Name = $"{Catalog.Aircraft(g.Aircraft)?.DisplayName?.Trim() ?? g.Aircraft} x{g.Count}", Note = $"with the {name}", PriceText = "free",
                                Indent = new Thickness(18, 0, 0, 0),
                            });
                    }
                foreach (ClassRow row in _rows)
                {
                    // (The class list's Add: her fit of the year.)
                    CareerStarts.StartClass c = _offered.FirstOrDefault(o => o.Unit == row.Unit);
                    row.CanAdd = Weapons.CanAdd(c);
                    row.AddTip = c == null ? "" : Weapons.AddTip(c);
                }
                EmptyWarning = AirStart ? "" : Weapons.EmptyWarning();
            }
            // ((Custom weapons) The hulls (a ship's empty price; a class without pools, a squadron its whole price) and the weapons.)
            int hulls = Weapons.BudgetHulls, weapons = Weapons.BudgetWeapons;
            BudgetHullsWidth = new GridLength(Math.Max(0, hulls), GridUnitType.Star);
            BudgetWeaponsWidth = new GridLength(Math.Max(0, weapons), GridUnitType.Star);
            BudgetRestWidth = new GridLength(Math.Max(0, left), GridUnitType.Star);
            BudgetHulls = $"{hulls:N0}";
            BudgetWeapons = $"{weapons:N0}";
            BudgetLeft = $"{left:N0}";
            BudgetBrush = cost > budget ? SetupInk.Red : SetupInk.Orange;
            BudgetPoints = $"{cost}";
            BudgetOf = $"/ {budget} pts";
            PointsLeft = $"{left} pts left";
            PointsLeftInk = left < 0 ? SetupInk.Red : SetupInk.White;
            ForceValue = $"Force value {cost} / {budget}";
            // (A submarine start: "No budget" over "You start the campaign with 0 points", never red.)
            if (FreeStart)
            {
                BudgetBrush = SetupInk.Orange;
                PointsLeft = CareerWeapons.NoBudgetText;
                PointsLeftInk = SetupInk.White;
                ForceValue = CareerWeapons.ZeroPointsText;
            }
            // (The group's AAW/ASW/surface balance, derived from the classes' roles and weapons: CareerForce.Balance.)
            Balance.Clear();
            BalanceNote = "";
            ClassRow cheapest = _rows.Where(r => Weapons.CanAdd(_offered.FirstOrDefault(o => o.Unit == r.Unit))).OrderBy(r => r.Price).FirstOrDefault();
            if (!AirStart)
            {
                // ((Custom weapons) Each ship rated with her own weapons: an empty group reads zero.)
                var dots = Weapons.Dots;
                foreach ((string label, int n, string tip) in new[] { ("AAW", dots.Aaw, "air defence"), ("ASW", dots.Asw, "submarine defence"), ("Surface", dots.Surface, "anti-ship punch") })
                    Balance.Add(new BalanceRow
                    {
                        Label = label, Dots = Enumerable.Range(0, 3).Select(i => i < n ? SetupInk.Text : SetupInk.Button).ToList(), Word = n switch { 0 => "none", 1 => "low", 2 => "fair", _ => "good" },
                        Tip = $"The group's {tip}: the sum of its ships' {label} ratings (0-9 each); {CareerForce.OneDot}+ low, {CareerForce.TwoDots}+ fair, {CareerForce.ThreeDots}+ good.",
                    });
                // (A submarine start's note: what the group lacks, nothing of points.)
                BalanceNote = CareerForce.BalanceNote(dots, Weapons.Ships.Count, left, cheapest == null ? null : $"{CareerRecord.Article(cheapest.DisplayName)} {cheapest.DisplayName} ({cheapest.Price})", FreeStart);
            }
            else
                BalanceNote = list.Count == 0 ? "Nothing picked yet: add a squadron." : cheapest == null ? "The budget takes no more squadrons." : $"The points left still buy {CareerRecord.Article(cheapest.DisplayName)} {cheapest.DisplayName} squadron ({cheapest.Price}).";
            // (A submarine start: no budget to speak of under the boats.)
            AddSlotNote = subsFull ? "the start's boats are all picked" : FreeStart ? "" : cheapest == null ? "the budget takes no more" : $"{left} pts left: {CareerRecord.Article(cheapest.DisplayName)} {cheapest.DisplayName} still fits";
            Refused = Weapons.Refusal;
            int units = list.Count;
            ForceSummary = units == 0 ? "step 03"
                : string.Join(", ", list.Select((u, i) => (_rows.FirstOrDefault(r => r.Unit == u)?.DisplayName ?? Catalog.DisplayName(u)) + (TaskForceStart && i == 0 ? " (flag)" : "")).Take(4))
                  + (units > 4 ? $" and {units - 4} more" : "") + (FreeStart ? "" : $" · {cost} / {budget}");
            if (!AirStart)
                Weapons.Refill();
            foreach (string p in new[] { nameof(BudgetBrush), nameof(BudgetPoints), nameof(BudgetOf), nameof(PointsLeft), nameof(PointsLeftInk),
                                         nameof(ForceValue), nameof(BalanceNote), nameof(Refused), nameof(RefusedVisibility), nameof(CanStart), nameof(StartTip), nameof(ForceSummary),
                                         nameof(ForceInk), nameof(AddSlotVisibility), nameof(AddSlotNote), nameof(AddSlotNoteVisibility), nameof(CanAddSelected), nameof(AddSelectedTip), nameof(BudgetHullsWidth),
                                         nameof(BudgetWeaponsWidth), nameof(BudgetRestWidth), nameof(BudgetHulls), nameof(BudgetWeapons), nameof(BudgetLeft), nameof(BudgetLinesVisibility),
                                         nameof(EmptyWarning), nameof(EmptyWarningVisibility), nameof(CanAddEmpty), nameof(AddEmptyTip) })
                OnChanged(p);
        }
    }
}
