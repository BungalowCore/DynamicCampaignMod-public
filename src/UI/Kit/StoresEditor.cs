using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // (Custom weapons) What a port holds of a row's weapon, as the Refits tab colours it: plain, enough for what is added (good),
    // or short of it.
    public enum StoresHold
    {
        Plain,
        Good,
        Short,
    }

    // (Custom weapons) A weapon's row of the editor: the amber dot when it differs from the start, the game's reference (i),
    // its name and year of service, its price a round, the stepper − n + with the most that fits in brackets (under ON MOUNT for a launcher
    // without a magazine, IN MAGAZINE for a magazine, whose count holds the rounds on its launchers too: one number a pool), the room it takes,
    // what the port holds (Refits only) and R to put it back. Kept while its weapon is listed, its figures filled again in place.
    public sealed class StoresRow : Observable
    {
        internal string Weapon;
        internal StoresPoolGroup Group;
        private string _rounds = "", _most = "", _room = "", _port = "";
        private bool _differs;
        private StoresHold _hold;
        public string Name { get; internal set; } = "";
        public string Year { get; internal set; } = "";
        public string Price { get; internal set; } = "";
        // ((Custom weapons, prices as the game's, P6) On the amount's line, in amber: "x2 above 22" (or x4)
        // for a weapon not yet in full production, 22 her standard rounds of it, beyond which a round costs that many times ("x2 above 0" for one
        // she has none of as standard); its tooltip the game's sentence; "" for none.)
        public string Premium { get; internal set; } = "";
        public string PremiumTip { get; internal set; } = "";
        public Visibility PremiumVisibility => Premium.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // The stepper's column: 2 ON MOUNT, 3 IN MAGAZINE.
        public int StepColumn { get; internal set; }
        // (The surcharge's place: the amount cell the row leaves empty. A magazine's row: ON MOUNT (2), right against the
        // amount and before it; a mount without a magazine: IN MAGAZINE (3), after it. No column of its own: at the narrowest window that took
        // the name's place.)
        public int SurchargeColumn => StepColumn == 3 ? 2 : 3;
        public HorizontalAlignment SurchargeAlignment => StepColumn == 3 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        public Thickness SurchargeMargin => StepColumn == 3 ? new Thickness(0, 1, 8, 0) : new Thickness(4, 1, 0, 0);
        public GridLength PortColumn { get; internal set; }
        public GridLength RoomColumn { get; internal set; } = new GridLength(StoresEditor.RoomWidth);
        public GridLength PriceColumn { get; internal set; } = new GridLength(StoresEditor.PriceWidth);
        public GridLength NameColumn { get; internal set; } = new GridLength(1, GridUnitType.Star);
        // ((An added ammunition type can be removed) A weapon that is neither standard in its pool nor
        // aboard at the start (one added from the drop-down, at any count): the cross in R's place takes it off and out of the list.)
        private bool _removable;
        public bool Removable
        {
            get => _removable;
            internal set
            {
                if (Set(ref _removable, value))
                {
                    OnChanged(nameof(RemoveVisibility));
                    OnChanged(nameof(RevertVisibility));
                }
            }
        }
        public Visibility RemoveVisibility => _removable ? Visibility.Visible : Visibility.Collapsed;
        public ICommand RemoveCommand { get; internal set; }
        public string Rounds { get => _rounds; internal set => Set(ref _rounds, value); }
        public string Most { get => _most; internal set => Set(ref _most, value); }
        public string Room { get => _room; internal set => Set(ref _room, value); }
        public string Port { get => _port; internal set => Set(ref _port, value); }
        public StoresHold Hold { get => _hold; internal set => Set(ref _hold, value); }
        public bool Differs
        {
            get => _differs;
            internal set
            {
                if (Set(ref _differs, value))
                {
                    OnChanged(nameof(DotVisibility));
                    OnChanged(nameof(RevertVisibility));
                }
            }
        }
        public Visibility DotVisibility => _differs ? Visibility.Visible : Visibility.Hidden;
        public Visibility RevertVisibility => _removable ? Visibility.Collapsed : _differs ? Visibility.Visible : Visibility.Hidden;
        public Visibility InfoVisibility { get; internal set; } = Visibility.Collapsed;
        public string Tip { get; internal set; } = "";
        public ICommand MinusCommand { get; internal set; }
        public ICommand PlusCommand { get; internal set; }
        public ICommand RevertCommand { get; internal set; }
        public ICommand InfoCommand { get; internal set; }
    }

    // A weapon the pool may take besides those listed: the Add ammunition type drop-down's line (name · year, price a round).
    public sealed class StoresAddChoice
    {
        internal string Weapon;
        public string Name { get; internal set; } = "";
        public string Price { get; internal set; } = "";
    }

    // (Custom weapons) A pool's group: the chevron (folds it), the amber dot when it differs from the start, its name, what it is
    // and how full ("one magazine · 40 of 40 cells", "2 mounts · 8 of 8 rounds"), Fill / Empty / Revert (Revert only when it differs); its rows;
    // under them Add ammunition type and its +.
    public sealed class StoresPoolGroup : Observable
    {
        internal string PoolId;
        private string _summary = "";
        private bool _differs, _expanded = true;
        private StoresAddChoice _selectedAdd;
        public string Title { get; internal set; } = "";
        public string Summary { get => _summary; internal set => Set(ref _summary, value); }
        public bool Differs
        {
            get => _differs;
            internal set
            {
                if (Set(ref _differs, value))
                {
                    OnChanged(nameof(DotVisibility));
                    OnChanged(nameof(RevertVisibility));
                }
            }
        }
        public Visibility DotVisibility => _differs ? Visibility.Visible : Visibility.Hidden;
        public Visibility RevertVisibility => _differs ? Visibility.Visible : Visibility.Collapsed;
        public bool Expanded
        {
            get => _expanded;
            internal set
            {
                if (Set(ref _expanded, value))
                {
                    OnChanged(nameof(RowsVisibility));
                    OnChanged(nameof(AddVisibility));
                }
            }
        }
        public Visibility RowsVisibility => _expanded ? Visibility.Visible : Visibility.Collapsed;
        public ObservableCollection<StoresRow> Rows { get; } = new ObservableCollection<StoresRow>();
        public ObservableCollection<StoresAddChoice> AddChoices { get; } = new ObservableCollection<StoresAddChoice>();
        public Visibility AddVisibility => _expanded && AddChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        internal void AddChoicesChanged() => OnChanged(nameof(AddVisibility));
        // The drop-down's pick (null: none, its "Add ammunition type…" shown).
        public StoresAddChoice SelectedAdd
        {
            get => _selectedAdd;
            set
            {
                if (Set(ref _selectedAdd, value))
                    OnChanged(nameof(PlaceholderVisibility));
            }
        }
        public Visibility PlaceholderVisibility => _selectedAdd == null ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ToggleCommand { get; internal set; }
        public ICommand FillCommand { get; internal set; }
        public ICommand EmptyCommand { get; internal set; }
        public ICommand RevertCommand { get; internal set; }
        public ICommand AddCommand { get; internal set; }
    }

    // (Custom weapons) A named fit as a choice of the Fit row (a segment): its name and year, the rank that unlocks it
    // ("at Admiral", greyed, its click doing nothing), chosen in the mod's orange; its tooltip.
    public sealed class FitChoice : Observable
    {
        private bool _on;
        public string Name { get; internal set; } = "";
        public string Lock { get; internal set; } = "";
        public bool Unlocked { get; internal set; } = true;
        public float Opacity => Unlocked ? 1f : 0.5f;
        public Visibility LockVisibility => Lock.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Tip { get; internal set; } = "";
        public bool On { get => _on; internal set => Set(ref _on, value); }
        public ICommand Command { get; internal set; }
    }

    // (Custom weapons) A weapon on the card's one line: "RGM-84A Harpoon × 12", its change against the standard in green
    // ("+6") or grey ("−6"), a " · " after it but the last.
    public sealed class StoresWeaponRun
    {
        public string Text { get; internal set; } = "";
        public string Delta { get; internal set; } = "";
        public bool Plus { get; internal set; }
        public bool Last { get; internal set; }
        public Visibility DeltaVisibility => Delta.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SeparatorVisibility => Last ? Visibility.Collapsed : Visibility.Visible;
    }

    // (Custom weapons, CS-rules R1-R4) The weapons editor the Shipyard, the base's Refits tab and
    // the Career builder share: the base game's stores editor's layout (MissionEditorStoresViewModel) in our windows, Kit/StoresEditor.xaml its look
    // (the StoresEditor template; a host puts that dictionary into an element inside the one holding StripStyles.xaml and shows the editor with
    // <ContentControl Content="{Binding Editor}" ContentTemplate="{StaticResource StoresEditor}"/>).
    // - One class in one named loadout: Load (its fit as it starts and the fit Revert and the amber dots compare with; null: the standard one).
    // - Every number and every refusal is Sim/Fits's: a change Fits refuses is not made, its sentence in Status for StatusSeconds (and Refused,
    //   for a host that shows it in its own status place), the rows as they were.
    // - + and − step by 1, by ShiftStep with Shift (ShiftHeld: the game's keyboard, set by CampaignUI), the wheel over the number the same (Wheel,
    //   Kit/StoresWheel). Fill, Empty and Revert a pool; Standard, EmptyShip and RevertShip the whole ship (the host's buttons).
    // - Options for the later hosts: PortHolds (the Refits tab's "Port holds" column, its text and good / short per row) and SpendMost with
    //   SpendRefusal (the Career builder's budget: a change that would make her weapons worth more than it allows is refused, and the most that
    //   fits in brackets is what the points buy).
    // ((Performance) Nothing per frame: the rows are made on Load and filled again in place on a change, nothing else; Refresh only reads the
    // clock while a refusal shows.)
    public sealed class StoresEditor : ViewModel
    {
        // (The game's keyboard: Shift held. CampaignUI sets it; the tests set it themselves.)
        public static Func<bool> ShiftHeld = () => false;
        public const int ShiftStep = 10;
        public const double StatusSeconds = 4;
        // (Real time: a refusal shows a few seconds, paused or not. The tests set it.)
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;
        public const string FreeText = "Guns, CIWS, chaff and noisemakers keep their standard load. They cost nothing and aren't edited here.";

        private readonly IUnitCatalog _catalog;
        private ShipSpec _spec;
        private string _loadout;
        private ShipFit _fit, _baseline, _revertTo;
        // The weapons added at 0 with Add, per pool, listed until the next Load.
        private readonly Dictionary<string, List<string>> _added = new Dictionary<string, List<string>>();
        private readonly Dictionary<string, bool> _folded = new Dictionary<string, bool>();
        private DateTime _statusUntil;
        private string _status = "";

        internal StoresEditor(IUnitCatalog catalog) => _catalog = catalog;

        // ---- Options ----

        // (Refits) What the port holds of a weapon: the "Port holds" column, shown when set.
        internal Func<string, (string Text, StoresHold State)> PortHolds;
        // (Career) The most her weapons may be worth in points, and the sentence for a change over it (the fit's value, the most).
        internal Func<int> SpendMost;
        internal Func<int, int, string> SpendRefusal;
        // The game's reference on a weapon, where the mod can open it (else the (i) is hidden).
        internal Func<string, bool> HasReference;
        internal Action<string> OpenReference;
        public Visibility PortVisibility => PortHolds != null ? Visibility.Visible : Visibility.Collapsed;
        // ((Custom weapons, the Refits tab) With Port holds the base window is narrower than the Shipyard's list: PORT HOLDS 108 and ROOM 56 (72 without),
        // so the weapon's name keeps "RIM-66B Standard" and its year at the narrowest base window.)
        public const float PortWidth = 108, RoomWidth = 72, RoomWidthWithPort = 56;
        public GridLength PortColumn => new GridLength(PortHolds != null ? PortWidth : 0);
        public GridLength RoomColumn => new GridLength(PortHolds != null ? RoomWidthWithPort : RoomWidth);
        // ((Custom weapons, prices as the game's, P6) PER ROUND: 72 wide, always, a class with a premium
        // too: its amber words are no longer after the price but beside the amount (StoresRow.SurchargeColumn), so the name keeps its place.)
        public const float PriceWidth = 72;
        public GridLength NameColumn => new GridLength(1, GridUnitType.Star);
        public GridLength PriceColumn => new GridLength(NoPrices ? 0 : PriceWidth);
        // ((The player chooses without points) The Career builder's submarine start,
        // where weapons cost nothing: no PER ROUND column (0 wide, its head hidden), no surcharge words beside the amount, no price in the Add
        // ammunition type drop-down. Off by default: the Shipyard and the Refits tab keep both. Set before Load (the rows take it when made).)
        private bool _noPrices;
        internal bool NoPrices
        {
            get => _noPrices;
            set
            {
                if (_noPrices == value)
                    return;
                _noPrices = value;
                OnChanged(nameof(PriceColumn));
                OnChanged(nameof(PriceHeadVisibility));
            }
        }
        public Visibility PriceHeadVisibility => NoPrices ? Visibility.Collapsed : Visibility.Visible;

        // ---- What it shows ----

        public ObservableCollection<StoresPoolGroup> Groups { get; } = new ObservableCollection<StoresPoolGroup>();
        public string FreeLine => FreeText;
        public string Status
        {
            get => _status;
            private set
            {
                if (Set(ref _status, value ?? ""))
                    OnChanged(nameof(StatusVisibility));
            }
        }
        // ((The Shipyard) The editor's own status place, at its top and outside the host's scroll (the StoresStatus template): its
        // height kept while empty (Hidden), so a refusal appearing moves no row.)
        public Visibility StatusVisibility => _status.Length > 0 ? Visibility.Visible : Visibility.Hidden;
        // The most her weapons may be worth (SpendMost), else int.MaxValue.
        private int Most => SpendMost?.Invoke() ?? int.MaxValue;

        // The fit as edited (every pool of the loadout in it), its value, and as it would be stored (null: the standard one, Fits.Normalise).
        internal ShipFit Fit => _fit;
        internal string Loadout => _loadout;
        internal ShipSpec Spec => _spec;
        internal int Value => _spec == null ? 0 : Fits.Value(_spec, _loadout, _fit);
        internal ShipFit Stored => _spec == null ? null : Fits.Normalise(_spec, _loadout, _fit);
        internal bool Loaded => _spec != null;

        // A change made (the fit is another one): the host's prices and lines follow.
        internal event Action Changed;
        // A change refused, with Fits's sentence.
        internal event Action<string> Refused;

        // ---- Load ----

        // The class in `loadout`, starting from `fit` (null: the loadout's standard one), Revert and the dots against `baseline` (null: the standard).
        internal void Load(ShipSpec spec, string loadout, ShipFit fit, ShipFit baseline) => Load(spec, loadout, fit, baseline, baseline);

        // ((Custom weapons, the Career builder) The same with the ship's Revert apart: the dots and the rows' and pools' Revert against
        // `baseline`, Revert ship to `revertTo` (null: the standard). The Career builder marks against the standard and reverts to her weapons as chosen.)
        internal void Load(ShipSpec spec, string loadout, ShipFit fit, ShipFit baseline, ShipFit revertTo)
        {
            _spec = spec;
            _loadout = loadout;
            _baseline = baseline?.Copy();
            _revertTo = revertTo?.Copy();
            _fit = fit != null ? fit.Copy() : Fits.Standard(spec, loadout);
            _added.Clear();
            Status = "";
            Groups.Clear();
            foreach (StorePool pool in spec.PoolsFor(loadout))
                Groups.Add(MakeGroup(pool));
            Fill();
            OnChanged(nameof(PortVisibility));
            OnChanged(nameof(PortColumn));
            OnChanged(nameof(RoomColumn));
        }

        // ((Custom weapons) The rows' figures read again in place, the fit as it is (the Refits tab's Port holds after the port's stock changed).)
        internal void Refill()
        {
            if (_spec != null)
                Fill();
        }

        // Nothing loaded (a host's editor put away).
        internal void Clear()
        {
            _spec = null;
            _fit = _baseline = _revertTo = null;
            _added.Clear();
            Groups.Clear();
            Status = "";
        }

        // ---- The whole ship (R4: Standard, Empty and Revert on the ship) ----

        internal bool Standard() => Apply(null, Fits.Standard(_spec, _loadout));
        internal bool EmptyShip() => Apply(null, Fits.Empty(_spec, _loadout));
        internal bool RevertShip() => Apply(null, _revertTo?.Copy() ?? Fits.Standard(_spec, _loadout));

        // ---- Changes (R4) ----

        // A pool's weapon stepped by `by`: ±1 strict, refused as Fits.Set refuses it; ((the Shipyard) a Shift step (±ShiftStep)
        // clamped to what fits: up to the most that fits (Fits.Room, and Fits.Affordable under a spending limit), down to 0; refused, with the
        // plain step's sentence, only when it would change nothing.)
        internal bool Step(string poolId, string weapon, int by)
        {
            StorePool pool = Fits.Pool(_spec, _loadout, poolId);
            if (pool == null)
                return false;
            Dictionary<string, int> contents = Fits.Contents(pool, _fit);
            int rounds = contents.TryGetValue(weapon, out int n) ? n : 0;
            int target = rounds + by;
            if (by > 1)
                target = Math.Min(target, Math.Max(rounds, MostOf(pool, contents, weapon)));
            else if (by < -1)
                target = Math.Max(0, target);
            if (target == rounds)
                target = rounds + Math.Sign(by);
            return SetRounds(poolId, weapon, target);
        }

        // The most rounds of a weapon that fit its pool now, and under a spending limit what the points buy (Fits's, both).
        private int MostOf(StorePool pool, Dictionary<string, int> contents, string weapon)
        {
            int room = Fits.Room(pool, contents, weapon);
            return SpendMost == null ? room : Math.Min(room, Fits.Affordable(_spec, _loadout, _fit, pool.Id, weapon, Most));
        }

        internal bool SetRounds(string poolId, string weapon, int rounds)
        {
            string refused = Fits.Set(_spec, _loadout, _fit, poolId, weapon, rounds, out ShipFit next, _catalog);
            return Apply(refused, refused == null ? next : null);
        }

        // The wheel over a row's number: up adds, down takes off, by ShiftStep with Shift.
        internal bool Wheel(StoresRow row, bool up) => Step(row.Group.PoolId, row.Weapon, (up ? 1 : -1) * (ShiftHeld() ? ShiftStep : 1));

        internal bool FillPool(string poolId) => Apply(null, Fits.FillPool(_spec, _loadout, _fit, poolId));
        internal bool EmptyPool(string poolId) => Apply(null, Fits.EmptyPool(_spec, _loadout, _fit, poolId));
        internal bool RevertPool(string poolId) => Apply(null, Fits.RevertPool(_spec, _loadout, _fit, poolId, _baseline));

        // A row put back to what it held at the start (its pool's other weapons as they are), refused as Set refuses it.
        internal bool RevertRow(string poolId, string weapon)
        {
            StorePool pool = Fits.Pool(_spec, _loadout, poolId);
            int was = pool != null && Fits.Contents(pool, _baseline).TryGetValue(weapon, out int n) ? n : 0;
            return SetRounds(poolId, weapon, was);
        }

        // A weapon of the drop-down listed in its pool at 0 rounds.
        internal bool AddType(string poolId, string weapon)
        {
            StorePool pool = Fits.Pool(_spec, _loadout, poolId);
            if (pool == null || weapon == null)
                return false;
            if (!pool.Allows(weapon))
                return Apply(Fits.NotAllowedText(_catalog, pool, weapon), null);
            if (!Fits.Priced(_spec, _loadout, pool, weapon))
                return Apply(Fits.NoPriceText(_catalog, weapon), null);
            if (!_added.TryGetValue(poolId, out List<string> added))
                _added[poolId] = added = new List<string>();
            if (!added.Contains(weapon))
                added.Add(weapon);
            Fill();
            return true;
        }

        // ((An added ammunition type can be removed) A weapon taken out of its pool's list: its rounds
        // off (refused as any change is: nothing changes then), and no longer listed as added. A standard weapon, or one aboard at the start, stays
        // listed at 0 as before (Fill): only a Removable row has the cross.
        internal bool RemoveType(string poolId, string weapon)
        {
            StorePool pool = Fits.Pool(_spec, _loadout, poolId);
            if (pool == null || weapon == null)
                return false;
            if (Count(Fits.Contents(pool, _fit), weapon) > 0 && !SetRounds(poolId, weapon, 0))
                return false;
            if (_added.TryGetValue(poolId, out List<string> added))
                added.Remove(weapon);
            Fill();
            return true;
        }

        // A change made, or refused with its sentence (and then nothing changes). A change over the spending limit that raises her weapons' value
        // is refused with the host's sentence.
        private bool Apply(string refused, ShipFit next)
        {
            if (_spec == null)
                return false;
            if (refused == null && next != null && SpendMost != null)
            {
                int value = Fits.Value(_spec, _loadout, next), most = SpendMost();
                if (value > most && value > Value)
                    refused = SpendRefusal?.Invoke(value, most) ?? $"Not enough points: {value} needed, {most} to spend";
            }
            if (refused != null)
            {
                Status = refused;
                _statusUntil = Clock().AddSeconds(StatusSeconds);
                Refused?.Invoke(refused);
                return false;
            }
            if (next == null)
                return false;
            _fit = next;
            Fill();
            Changed?.Invoke();
            return true;
        }

        // The refusal put away once its seconds are up (a host's Refresh; true when it went).
        public override void Refresh() => Expire();

        internal bool Expire()
        {
            if (_status.Length == 0 || Clock() < _statusUntil)
                return false;
            Status = "";
            return true;
        }

        // ---- The rows ----

        private StoresPoolGroup MakeGroup(StorePool pool)
        {
            string id = pool.Id;
            var group = new StoresPoolGroup { PoolId = id, Title = pool.System, Expanded = !_folded.TryGetValue(id, out bool folded) || !folded };
            group.ToggleCommand = Command("Fold the launcher", () =>
            {
                group.Expanded = !group.Expanded;
                _folded[id] = !group.Expanded;
            });
            group.FillCommand = Command("Fill", () => FillPool(id));
            group.EmptyCommand = Command("Empty", () => EmptyPool(id));
            group.RevertCommand = Command("Revert", () => RevertPool(id));
            group.AddCommand = Command("Add ammunition type", () =>
            {
                StoresAddChoice choice = group.SelectedAdd;
                if (choice != null && AddType(id, choice.Weapon))
                    group.SelectedAdd = null;
            });
            return group;
        }

        // Every group and row filled again from the fit (rows added or dropped in place: RowSync).
        private void Fill()
        {
            foreach (StoresPoolGroup group in Groups)
            {
                StorePool pool = Fits.Pool(_spec, _loadout, group.PoolId);
                Dictionary<string, int> contents = Fits.Contents(pool, _fit), start = Fits.Contents(pool, _baseline);
                var shown = new List<string>();
                foreach (string w in pool.Weapons())
                    if (pool.StandardOf(w) > 0 || Count(contents, w) > 0 || Count(start, w) > 0 || (_added.TryGetValue(pool.Id, out List<string> added) && added.Contains(w)))
                        shown.Add(w);
                // (A weapon aboard that the pool no longer allows, an older save's: listed too, so it can be taken off.)
                foreach (KeyValuePair<string, int> e in contents)
                    if (e.Value > 0 && !shown.Contains(e.Key))
                        shown.Add(e.Key);
                StorePool p = pool;
                RowSync.Sync(group.Rows, shown, r => r.Weapon, w => w, w => MakeRow(group, p, w), null);
                bool differs = false;
                foreach (StoresRow row in group.Rows)
                {
                    FillRow(row, pool, contents, start, group.Rows.Count);
                    differs |= row.Differs;
                }
                group.Differs = differs;
                int used = Fits.CellsUsed(pool, contents);
                group.Summary = pool.Kind == PoolKind.Magazine
                    ? $"one magazine · {used} of {pool.Cells} cells"
                    : $"{pool.Sections.Count} mount{(pool.Sections.Count == 1 ? "" : "s")} · {used} of {pool.Cells} rounds";
                var choices = new List<string>();
                foreach (string w in pool.Weapons())
                    if (!shown.Contains(w) && Fits.Priced(_spec, _loadout, pool, w))
                        choices.Add(w);
                if (RowSync.Sync(group.AddChoices, choices, c => c.Weapon, w => w, w => new StoresAddChoice { Weapon = w, Name = NameAndYear(w), Price = NoPrices ? "" : PriceOf(w) }, null))
                    group.AddChoicesChanged();
                if (group.SelectedAdd != null && !group.AddChoices.Contains(group.SelectedAdd))
                    group.SelectedAdd = null;
            }
        }

        private static int Count(Dictionary<string, int> contents, string weapon) => contents.TryGetValue(weapon, out int n) ? n : 0;

        private StoresRow MakeRow(StoresPoolGroup group, StorePool pool, string weapon)
        {
            string id = pool.Id;
            bool reference = HasReference?.Invoke(weapon) == true && OpenReference != null;
            return new StoresRow
            {
                Weapon = weapon,
                Group = group,
                Name = _catalog.AmmoName(weapon),
                Year = StoreLayout.YearOf(_catalog, weapon) is int year && year > 0 ? year.ToString(CultureInfo.InvariantCulture) : "",
                Price = NoPrices ? "" : PriceOf(weapon),
                Premium = NoPrices ? "" : PremiumText(_spec, _loadout, weapon),
                PremiumTip = NoPrices ? "" : PremiumTipText(_spec, _loadout, weapon),
                StepColumn = pool.Kind == PoolKind.Magazine ? 3 : 2,
                PortColumn = PortColumn,
                RoomColumn = RoomColumn,
                PriceColumn = PriceColumn,
                NameColumn = NameColumn,
                RemoveCommand = Command("Remove the ammunition type", () => RemoveType(id, weapon)),
                Tip = $"{_catalog.AmmoName(weapon)}: + and − change it by 1, by {ShiftStep} with Shift; the wheel over the number too",
                InfoVisibility = reference ? Visibility.Visible : Visibility.Collapsed,
                InfoCommand = reference ? Command("Weapon reference", () => OpenReference(weapon)) : null,
                MinusCommand = Command("Fewer rounds", () => Step(id, weapon, -(ShiftHeld() ? ShiftStep : 1))),
                PlusCommand = Command("More rounds", () => Step(id, weapon, ShiftHeld() ? ShiftStep : 1)),
                RevertCommand = Command("Revert the row", () => RevertRow(id, weapon)),
            };
        }

        // ((The Shipyard) The room, written as:"—" for none; a launcher without a magazine "8 of 8" (rounds of its
        // rails); a magazine's only weapon "16 of 16" (rounds of the most that fits); a weapon sharing a magazine "12 cells".)
        private void FillRow(StoresRow row, StorePool pool, Dictionary<string, int> contents, Dictionary<string, int> start, int listed)
        {
            int rounds = Count(contents, row.Weapon);
            // (The most that fits, and under a spending limit what the points buy: Fits.Room and Fits.Affordable.)
            int room = MostOf(pool, contents, row.Weapon);
            row.Rounds = rounds.ToString(CultureInfo.InvariantCulture);
            row.Most = $"({Math.Max(rounds, room).ToString(CultureInfo.InvariantCulture)})";
            row.Differs = rounds != Count(start, row.Weapon);
            row.Removable = pool.StandardOf(row.Weapon) == 0 && Count(start, row.Weapon) == 0;
            int cells = rounds <= 0 ? 0 : (rounds + pool.DensityOf(row.Weapon) - 1) / pool.DensityOf(row.Weapon);
            row.Room = rounds <= 0 ? "—"
                : pool.Kind == PoolKind.Launcher ? $"{rounds} of {pool.Cells}"
                : listed == 1 ? $"{rounds} of {Fits.Room(pool, contents, row.Weapon)}"
                : $"{cells} cell{(cells == 1 ? "" : "s")}";
            if (PortHolds != null)
            {
                var (text, state) = PortHolds(row.Weapon);
                row.Port = text ?? "";
                row.Hold = state;
            }
        }

        // ((Custom weapons, prices as the game's, P3-P5) The price a round in the loaded loadout.)
        private string PriceOf(string weapon) => Fits.Price(_spec, _loadout, weapon).ToString("0.0", CultureInfo.InvariantCulture);

        // ((Custom weapons, prices as the game's, P6; shows from which amount the ammunition starts to cost more) "x2 above 22"
        // (or x4) for a priced weapon with a premium, 22 her standard rounds of it over the whole ship (Fits.StandardTotal: what P6 counts beyond);
        // "x2 above 0" for one she has none of as standard (every round of it, in the same words); else "". Its tooltip, the game's own sentence adapted (its
        // StoresScarcityPremiumTooltip).)
        internal static string PremiumText(ShipSpec spec, string loadout, string weapon)
        {
            if (!(Fits.Price(spec, loadout, weapon) > 0 && Fits.PremiumOf(spec, weapon) is double m && m > 1))
                return "";
            int standard = Fits.StandardTotal(spec, loadout, weapon);
            return $"x{Times(m)} above {standard.ToString(CultureInfo.InvariantCulture)}";
        }

        internal static string PremiumTipText(ShipSpec spec, string loadout, string weapon)
        {
            if (PremiumText(spec, loadout, weapon).Length == 0)
                return "";
            int standard = Fits.StandardTotal(spec, loadout, weapon);
            string times = Times(Fits.PremiumOf(spec, weapon));
            return standard > 0 ? $"Not yet in full production: each round beyond her standard {standard.ToString(CultureInfo.InvariantCulture)} costs {times} times as much."
                : $"Not yet in full production, and none of it in her standard load: every round costs {times} times as much.";
        }

        private static string Times(double m) => m.ToString("0.#", CultureInfo.InvariantCulture);

        private string NameAndYear(string weapon) =>
            StoreLayout.YearOf(_catalog, weapon) is int year && year > 0 ? $"{_catalog.AmmoName(weapon)} · {year}" : _catalog.AmmoName(weapon);

        // ---- The card's line (the host's) ----

        // Her pools' weapons as the card lists them, by name × rounds in the pools' order, each one's change against the
        // standard of the loadout when the fit is not it (a weapon at 0 that the standard carries listed with its loss).
        internal static List<StoresWeaponRun> Runs(IUnitCatalog catalog, ShipSpec spec, string loadout, ShipFit fit)
        {
            Dictionary<string, int> rounds = Fits.PoolRounds(spec, loadout, fit), standard = Fits.PoolRounds(spec, loadout, null);
            bool custom = fit != null && !Fits.Same(spec, loadout, fit, null);
            var order = new List<string>();
            foreach (StorePool pool in spec.PoolsFor(loadout))
            {
                foreach (string w in pool.Weapons())
                    if (!order.Contains(w) && (Count(rounds, w) > 0 || (custom && Count(standard, w) > 0)))
                        order.Add(w);
                foreach (KeyValuePair<string, int> e in Fits.Contents(pool, fit))
                    if (e.Value > 0 && !order.Contains(e.Key))
                        order.Add(e.Key);
            }
            var runs = new List<StoresWeaponRun>();
            foreach (string w in order)
            {
                int n = Count(rounds, w), delta = n - Count(standard, w);
                runs.Add(new StoresWeaponRun
                {
                    Text = $"{catalog.AmmoName(w)} × {n}",
                    Delta = !custom || delta == 0 ? "" : delta > 0 ? $"+{delta}" : $"−{-delta}",
                    Plus = delta > 0,
                });
            }
            if (runs.Count == 0)
                runs.Add(new StoresWeaponRun { Text = "no missiles, rockets or torpedoes" });
            runs[runs.Count - 1].Last = true;
            return runs;
        }
    }

    // (Custom weapons) The wheel over an editor row's number steps it as + and − do (Shift: by ten, clamped), on the window that
    // hosts an editor (an element named "StoresEditorPlace": Attach does nothing on another). ((The Shipyard) Never by accident:
    // - only a number of the window's own tree (the element named "StoresRounds", Kit/StoresEditor.xaml): a wheel over an open drop-down's list
    //   (a popup: not the window's tree) is left to it;
    // - only a gesture that began on a number: a wheel turned after a pause of GesturePauseMs or more starts a gesture; one that started on the
    //   list scrolls the list to its end, even as a number passes under the cursor; one that started on a number steps it.)
    internal static class StoresWheel
    {
        public const int GesturePauseMs = 400;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object> Attached =
            new System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, object>();
        private static int _lastWheel = int.MinValue / 2;
        private static bool _onNumber;

        public static void Attach(FrameworkElement view)
        {
            if (view == null || view.FindName("StoresEditorPlace") == null || Attached.TryGetValue(view, out _))
                return;
            Attached.Add(view, view);
            view.PreviewMouseWheel += (sender, args) =>
            {
                var source = args.Source as DependencyObject;
                FrameworkElement number = InWindow(source, view) && !InOpenList(source) ? NumberAt(view, args.GetPosition(view)) : null;
                if (!Steps(number != null, Environment.TickCount))
                    return;
                if (number.DataContext is StoresRow row && row.Group != null && Owner(number) is StoresEditor editor)
                    editor.Wheel(row, args.Delta > 0);
                args.Handled = true;
            };
        }

        // Whether this wheel turn steps a number: a new gesture (after a pause) takes where it began; within a gesture, only one begun on a number,
        // and only while the cursor is on one.
        internal static bool Steps(bool onNumber, int nowMs)
        {
            if (unchecked(nowMs - _lastWheel) >= GesturePauseMs)
                _onNumber = onNumber;
            _lastWheel = nowMs;
            return _onNumber && onNumber;
        }

        // (Tests: a fresh start.)
        internal static void Reset()
        {
            _lastWheel = int.MinValue / 2;
            _onNumber = false;
        }

        // An element of the window's own tree (a popup's is not: its root is the popup's).
        private static bool InWindow(DependencyObject at, FrameworkElement view)
        {
            for (; at != null; at = VisualTreeHelper.GetParent(at))
                if (ReferenceEquals(at, view))
                    return true;
            return false;
        }

        // ((The Shipyard) A wheel the game hands us as coming from an open drop-down itself (the ComboBox is in the window's tree, its
        // list is not): left to the list, so a number lying under the list never steps.)
        private static bool InOpenList(DependencyObject at)
        {
            for (; at != null; at = VisualTreeHelper.GetParent(at))
                if (at is ComboBox box && box.IsDropDownOpen)
                    return true;
            return false;
        }

        // The editor's number under a point of the window, hit-tested; null when none.
        private static FrameworkElement NumberAt(FrameworkElement view, Point at)
        {
            for (DependencyObject e = VisualTreeHelper.HitTest(view, at).VisualHit; e != null; e = VisualTreeHelper.GetParent(e))
                if (e is FrameworkElement element && element.Name == "StoresRounds")
                    return element;
            return null;
        }

        // The editor a row's element sits in: the nearest DataContext that is one.
        private static StoresEditor Owner(FrameworkElement element)
        {
            for (DependencyObject at = element; at != null; at = VisualTreeHelper.GetParent(at))
                if (at is FrameworkElement e && e.DataContext is StoresEditor editor)
                    return editor;
            return null;
        }
    }
}