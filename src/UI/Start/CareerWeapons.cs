using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Start
{
    // (Custom weapons) One ship of the WEAPONS tab's list: the amber disc when her weapons differ from standard, the game's profile,
    // her place in the group ("Flagship", "Ship 2"), "<class> · weapons N of M" (or "none" in the warning colour); the chosen one framed orange. A
    // ship without launchers to load is listed greyed, not chosen.
    public sealed class WeaponShipRow : Observable
    {
        internal CareerStarts.PickedShip Ship;
        private string _name = "", _lineHead = "", _lineTail = "";
        private Brush _tailInk = SetupInk.Muted;
        private bool _differs, _selected;
        public TextureSource Profile { get; internal set; }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlaceholderVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
        public string Placeholder { get; internal set; } = "SHIP";
        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string LineHead { get => _lineHead; internal set => Set(ref _lineHead, value ?? ""); }
        public string LineTail { get => _lineTail; internal set => Set(ref _lineTail, value ?? ""); }
        public Brush TailInk { get => _tailInk; internal set => Set(ref _tailInk, value); }
        public bool Enabled { get; internal set; } = true;
        public string Tip { get; internal set; } = "";
        public ICommand SelectCommand { get; internal set; }
        public bool Differs
        {
            get => _differs;
            internal set
            {
                if (Set(ref _differs, value))
                    OnChanged(nameof(DiscVisibility));
            }
        }
        public Visibility DiscVisibility => _differs ? Visibility.Visible : Visibility.Hidden;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                {
                    OnChanged(nameof(Edge));
                    OnChanged(nameof(NameInk));
                }
            }
        }
        public Brush Edge => _selected ? SetupInk.Orange : SetupInk.Clear;
        public Brush NameInk => _selected ? SetupInk.Text : SetupInk.Muted;
    }

    // (Custom weapons) A weapon of the group's: its name, its rounds over the group's ships and their points (as the ships' fits value them).
    public sealed class WeaponTotalRow : Observable
    {
        internal string Weapon;
        private string _rounds = "", _points = "";
        public string Name { get; internal set; } = "";
        public string Rounds { get => _rounds; internal set => Set(ref _rounds, value); }
        public string Points { get => _points; internal set => Set(ref _points, value); }
    }

    // (Custom weapons, CS-rules R8) The Career builder's ships and
    // their weapons, game-free (the setup screen, CareerSetupViewModel.Force, holds one and shows what it says; tests/UI.Tests runs it without the game):
    // - the pick's ships, each with her fit (CareerStarts.PickedShip: null her standard weapons, "Add to task force"; Fits.Empty for "Add empty"; the
    //   weapons editor's fit, normalised, once edited): the only list the screen writes into the start (CareerStarts.Pick.Ships);
    // - every price and line of them from Core: a class's empty and standard prices (CareerStarts.StartClass), a ship's price (CareerStarts.ShipPriceOf),
    //   split into her hull (her empty price) and her weapons (the rest: Core's price less the hull, so the two always add up to it), her standard
    //   weapons' worth (her standard price less her empty price), the group's hulls and weapons, her ratings with her fit (CareerForce.Ratings);
    // - the WEAPONS tab: the ships' list, the chosen ship's title and fit line, the stores editor's budget bar (hulls / the other ships' weapons / this
    //   ship / what is left), the shared editor (Kit/StoresEditor) with the spending limit set to what the budget leaves her weapons (+ refused with
    //   Core's sentence, CareerStarts.OverBudgetText), Standard weapons / Empty ship / Revert ship, and the group's weapons by weapon.
    // ((Performance) Nothing per frame: the rows are kept and filled in place (RowSync) on a change only; a fit's ratings computed once per fit.)
    // ((Custom weapons, Career fit choice) Each ship in a named fit of her class (PickedShip.Loadout; none: her fit of the
    // year): picked in Unit details before she is added (Add's `loadout`), changed on the WEAPONS tab's Fit row (SwitchFit); every price, pool and
    // line of hers in that fit; the fits open to him Core's (CareerStarts.FitLock, at the rank he starts at).)
    public sealed class CareerWeapons : ViewModel
    {
        // ((Custom weapons, Career fit choice) Each ship's line names her fit.)
        public const string ExplainText = "Each ship's line names her fit. \"N of M\" is what she carries against her standard weapons, in points. The amber disc marks a ship that differs from standard.";
        // ((Rather than a larger budget, as the player has only one submarine, as in Cold Waters: the player chooses without points and
        // starts the campaign with 0 points) A submarine start's words, no point
        // figure anywhere (CareerStarts.Free): the header's two lines, the one sentence in the Budget box's place, the one Add button, the line under
        // the boats, each boat's weapons on her line.)
        public const string NoBudgetText = "No budget", ZeroPointsText = "You start the campaign with 0 points",
            FreeBudgetText = "A submarine start is free: choose your boat and her weapons. Your career begins with 0 points.",
            TakeBoatText = "Take this boat", FreeExplainText = "Each boat's line names her fit and her weapons. The amber disc marks a boat that differs from standard.",
            StandardWords = "standard weapons", OwnWords = "her own weapons", NoneWords = "weapons none";
        public const float ShipsWide = 330, ShipsNarrow = 240;

        private readonly Func<IUnitCatalog> _catalog;
        private readonly Func<string, TextureSource> _profile;
        private readonly Func<string, string> _className;
        private List<CareerStarts.StartClass> _offered = new List<CareerStarts.StartClass>();
        private int _budget;
        private bool _flagFirst, _narrow;
        private CareerStarts.PickedShip _chosen;
        private StoresEditor _editor;
        private readonly Dictionary<string, (int Aaw, int Asuw, int Asw)> _standardRatings = new Dictionary<string, (int Aaw, int Asuw, int Asw)>();
        private readonly Dictionary<CareerStarts.PickedShip, (ShipFit Fit, (int Aaw, int Asuw, int Asw) Ratings)> _fitRatings =
            new Dictionary<CareerStarts.PickedShip, (ShipFit Fit, (int Aaw, int Asuw, int Asw) Ratings)>();

        // The pick's ships, the first the flagship of a task force start.
        internal readonly List<CareerStarts.PickedShip> Ships = new List<CareerStarts.PickedShip>();

        // A change to a ship's weapons made in the editor: the screen counts the pick again (and then calls Refill).
        internal event Action Changed;

        internal CareerWeapons(Func<IUnitCatalog> catalog, Func<string, TextureSource> profile = null, Func<string, string> className = null)
        {
            _catalog = catalog;
            _profile = profile ?? (_ => null);
            _className = className;
            StandardCommand = Command("Standard weapons", () => Editor.Standard());
            EmptyCommand = Command("Empty ship", () => Editor.EmptyShip());
            RevertCommand = Command("Revert ship", () => Editor.RevertShip());
        }

        private IUnitCatalog Catalog => _catalog();

        // The shared weapons editor, its spending limit what the budget leaves the chosen ship's weapons.
        public StoresEditor Editor
        {
            get
            {
                if (_editor == null)
                {
                    _editor = new StoresEditor(Catalog);
                    PriceEditor();
                    _editor.Changed += EditorChanged;
                }
                return _editor;
            }
        }

        // (The editor's spending limit and its sentence the budget's; a submarine start's none, and no price shown in it (the
        // editor's NoPrices): + stops at the room in the magazine only.)
        private void PriceEditor()
        {
            if (_editor == null)
                return;
            bool free = Free;
            _editor.SpendMost = free ? null : (Func<int>)SpendMost;
            _editor.SpendRefusal = free ? null : (value, most) => CareerStarts.OverBudgetText(value + _budget - most, _budget);
            _editor.NoPrices = free;
        }

        // (A refusal's sentence put away once its seconds are up: the screen's tick, a few times a second.)
        public override void Refresh() => _editor?.Expire();

        // ---- The offer and the pick ----

        // The start chosen (null: none yet) for `nation`, and what it offers (the screen's catalogue, its order): the campaign's budget, the flagship
        // first in a task force start, a submarine start's boats; an air start no ships (its squadrons are the screen's); ships no longer offered dropped.
        // ((Custom weapons, Career fit choice) `rank`: the rank he starts at, which opens a special fit or not (FitLock).)
        internal void Offer(CampaignDefinition definition, CareerStartDefinition start, string nation, List<CareerStarts.StartClass> offered, int rank = CareerStarts.StartRank)
        {
            _definition = definition;
            _start = start;
            _nation = nation;
            _rank = rank;
            _sideId = definition == null || nation == null ? null : CareerStarts.SideOf(definition, nation)?.id;
            _offered = start == null || start.kind == CareerStartKind.Air ? new List<CareerStarts.StartClass>() : offered ?? new List<CareerStarts.StartClass>();
            _budget = CareerStarts.Budget(definition);
            _flagFirst = start?.kind == CareerStartKind.Tf;
            _subsMost = CareerStarts.SubsMost(definition);
            Ships.RemoveAll(s => _offered.All(c => c.Unit != s.Unit));
            if (_chosen != null && !Ships.Contains(_chosen))
                Unchoose();
            PriceEditor();
            OnChanged(nameof(Explain));
            OnChanged(nameof(StandardTip));
            OnChanged(nameof(EmptyShipTip));
        }

        private CampaignDefinition _definition;
        private CareerStartDefinition _start;
        private string _nation, _sideId;
        private int _subsMost = 1, _rank = CareerStarts.StartRank;
        private bool AirStart => _start?.kind == CareerStartKind.Air;
        // (A submarine start: no budget, nothing priced, every boat of the nation open whatever she costs (Core: CareerStarts.Free).)
        internal bool Free => CareerStarts.Free(_start);

        // Whether the start has a WEAPONS tab: a sea start's (a task force or a submarine start), not an air start's, not before a start.
        internal bool HasWeaponsTab => _start != null && !AirStart;

        // ---- The count (what the screen's live counter shows, from Core) ----

        // The last count: the pick's cost (CareerStarts.CostOf), what Core has against it (CareerStarts.Refused, "" for nothing), the points left,
        // whether a submarine start's boats are all picked.
        internal int Spent { get; private set; }
        internal int Left { get; private set; }
        internal bool SubsFull { get; private set; }
        internal string Refusal { get; private set; } = "Choose a start in step 02.";

        // ((CS-rules R8) The pick the start receives: a sea start's ships with their fits (Ships only, never Units), or an air start's squadrons.)
        internal CareerStarts.Pick Pick(IEnumerable<string> squadrons, string name) => new CareerStarts.Pick
        {
            Ships = AirStart ? new List<CareerStarts.PickedShip>() : Picked(), Squadrons = (squadrons ?? Enumerable.Empty<string>()).ToList(),
            Name = AirStart ? null : CareerStarts.CleanGroupName(name),
        };

        // The pick counted: its cost and what is against it, from Core.
        internal void Count(IEnumerable<string> squadrons, string name)
        {
            if (_start == null || _definition == null)
            {
                Spent = 0;
                Refusal = "Choose a start in step 02.";
            }
            else
            {
                CareerStarts.Pick pick = Pick(squadrons, name);
                Spent = CareerStarts.CostOf(_definition, Catalog, _start, _nation, pick);
                Refusal = CareerStarts.Refused(_definition, Catalog, _start, _nation, pick, rank: _rank) ?? "";
            }
            Left = _budget - Spent;
            SubsFull = _start?.kind == CareerStartKind.Sub && Ships.Count >= _subsMost;
        }

        // The budget's two parts: the hulls (a ship's empty price; a class without pools, a squadron its whole price) and the weapons.
        internal int BudgetHulls => AirStart ? Spent : Hulls;
        internal int BudgetWeapons => AirStart ? 0 : Weapons;

        internal string SubsFullText => _subsMost == 1 ? "A submarine start: one submarine." : $"A submarine start: at most {_subsMost} submarines.";

        // A class's (or a squadron's) Add, with her standard weapons: within what is left, a submarine start's boats not all picked.
        // ((Custom weapons, Career fit choice) In `loadout`, the fit picked in Unit details (null: her fit of the year, the class
        // list's): at that fit's price, a fit not open to him never (FitLock).)
        // (A submarine start: her price no bar, the tip without points.)
        internal bool CanAdd(CareerStarts.StartClass c, string loadout = null) => c != null && (Free || StandardPriceOf(c, loadout) <= Left) && !SubsFull && FitLock(c, loadout) == null;
        // ((The list's version rows removed) A class of several fits says which one its Add takes:
        // the list's, her fit of the year; Unit details', the one picked there. A class of one fit as before.)
        internal string AddTip(CareerStarts.StartClass c, string loadout = null) => SubsFull ? SubsFullText
            : FitLock(c, loadout) is string locked ? $"The {FitLabel(loadout)} fit: {locked}."
            : Free ? (FitOfSeveral(c, loadout) is string hers ? $"Take her in the {hers} fit, with her standard weapons." : "Take her, with her standard weapons.")
            : StandardPriceOf(c, loadout) > Left ? $"Over the budget: {Math.Max(0, Left)} pts left."
            : FitOfSeveral(c, loadout) is string fit ? $"Add her in the {fit} fit: {StandardPriceOf(c, loadout)} pts." : $"Add it: {StandardPriceOf(c, loadout)} pts.";

        // The fit an Add takes, by its name on the screen, for a class that has several (null: one fit only, an aircraft, no class).
        private string FitOfSeveral(CareerStarts.StartClass c, string loadout) =>
            c != null && SpecOf(c.Unit) is ShipSpec spec && spec.Loadouts.Count > 1 ? FitLabel(loadout ?? spec.DefaultLoadout) : null;

        // Add empty: offered for a class with pools only, within what is left at her empty price; why not, or what it does.
        // (Never in a submarine start: she comes with her standard weapons, "Take this boat" the one button.)
        internal bool OffersEmpty(CareerStarts.StartClass c, string loadout = null) => c != null && !AirStart && !Free && Pooled(c.Unit, loadout);
        internal bool CanAddEmpty(CareerStarts.StartClass c, string loadout = null) => OffersEmpty(c, loadout) && EmptyPriceOf(c, loadout) <= Left && !SubsFull && FitLock(c, loadout) == null;
        internal string AddEmptyTip(CareerStarts.StartClass c, string loadout = null) => !OffersEmpty(c, loadout) ? ""
            : SubsFull ? SubsFullText : FitLock(c, loadout) is string locked ? $"The {FitLabel(loadout)} fit: {locked}."
            : EmptyPriceOf(c, loadout) > Left ? $"Over the budget: {Math.Max(0, Left)} pts left." : $"Add her empty: {EmptyPriceOf(c, loadout)} pts; load her weapons on the WEAPONS tab.";

        // ((Custom weapons, Career fit choice) A class's price with her standard weapons in `loadout` (null: her fit of the year, her Price; a squadron its
        // Price), and empty: Core's (CareerStarts.ShipPriceOf, EmptyPriceOf).)
        internal int StandardPriceOf(CareerStarts.StartClass c, string loadout = null) =>
            c == null ? 0 : AirStart || loadout == null ? c.Price : CareerStarts.ShipPriceOf(Catalog, c, null, loadout);
        internal int EmptyPriceOf(CareerStarts.StartClass c, string loadout = null) =>
            c == null ? 0 : AirStart || loadout == null ? c.EmptyPrice : CareerStarts.EmptyPriceOf(Catalog, c, loadout);

        // ((Custom weapons, Career fit choice) Why she can't be bought in `loadout`, as the greyed fit says it ("from 1986", "at Captain"), or null: Core's
        // FitLock at the rank he starts at.)
        internal string FitLock(CareerStarts.StartClass c, string loadout) =>
            c == null || loadout == null || AirStart || _definition == null ? null : CareerStarts.FitLock(_definition, Catalog, c, _sideId, loadout, _rank);

        // A fit's name as the game writes it: "Default", "Late", "Anti Ship" (Refits.LoadoutName, as the Shipyard and the Refits tab).
        internal static string FitLabel(string loadout) => string.IsNullOrEmpty(loadout) ? "Default" : Refits.LoadoutName(loadout);

        // ((Custom weapons, Career fit choice; tested here, not in the screen) Unit details' pick: the fit
        // kept for `c` (`current`, null her fit of the year) as the details show it (one no longer of her class: her fit of the year), and the fit a row's
        // click leaves picked (one not open to him, or an air start's loadout: the pick unchanged; her fit of the year kept as null).
        internal string DetailFit(CareerStarts.StartClass c, string current) =>
            c == null || AirStart || !(SpecOf(c.Unit) is ShipSpec spec) || spec.Loadouts.All(l => l.Name != current) ? null : CareerStarts.OwnLoadout(spec, current);

        internal string PickDetailFit(CareerStarts.StartClass c, string current, string loadout) =>
            c == null || AirStart || !(SpecOf(c.Unit) is ShipSpec spec) || spec.Loadouts.All(l => l.Name != loadout) || FitLock(c, loadout) != null
                ? DetailFit(c, current) : CareerStarts.OwnLoadout(spec, loadout);

        // TAKE COMMAND only when Core has nothing against the pick, its tooltip Core's sentence else.
        internal bool CanStart => _start != null && Refusal.Length == 0;
        internal string StartTip => CanStart ? "Take command: start the war with this record, these orders and this force" : Refusal;

        // The group's balance, each ship rated with her weapons (an empty group reads zero).
        internal (int Aaw, int Asw, int Surface) Dots => CareerForce.Balance(Ships.Select(RatingsOf));

        // The task force's rows, one a ship in the pick's order: her place, whether the flagship, her price and its split.
        internal sealed class LineupEntry
        {
            public CareerStarts.PickedShip Ship;
            public int Index;
            public bool Flagship;
            public string PriceText, SplitHead, SplitTail;
            public bool None;
            // ((The pick shown in the row) The row's name, her hull picked ("Talbot FFG-4") or else her class as before; and what
            // her note line begins with: her class when the name is her hull's ("Brooke · "), else nothing.)
            public string Name, NoteLead;
        }

        internal List<LineupEntry> Lineup() => Ships.Select((s, i) =>
        {
            var split = Split(s);
            string cls = ClassName(s.Unit), hull = string.IsNullOrWhiteSpace(s.Hull) ? null : s.Hull.Trim();
            return new LineupEntry
            {
                Ship = s, Index = i, Flagship = _flagFirst && i == 0, PriceText = Free ? "" : $"{PriceOf(s)} pts", SplitHead = split.Head, SplitTail = split.Tail, None = split.None,
                Name = hull ?? cls, NoteLead = hull == null ? "" : $"{cls} · ",
            };
        }).ToList();

        // (A submarine start's boat: her weapons in words on her line, no points ("standard weapons", "her
        // own weapons" once edited, "weapons none" in the split's words for none).)
        internal string WeaponsWords(CareerStarts.PickedShip ship) => NoRounds(ship) ? NoneWords : ship.Fit == null ? StandardWords : OwnWords;

        // Every ship gone (another kind of start).
        internal void Clear()
        {
            Ships.Clear();
            Unchoose();
        }

        // "Add to task force": her standard weapons (no fit of her own); "Add empty": Fits.Empty, for a class with pools.
        // ((Custom weapons, Career fit choice) In `loadout`, the fit picked in Unit details (null: her fit of the year), kept
        // as Core keeps it (CareerStarts.OwnLoadout: none for her fit of the year).)
        // ((The pick honoured, shown in the row) And `hull`, the hull Unit details' arrows show (ShownHull; null, the class list's
        // Add: none picked), kept when it is one of the class's (HullsOf) and the class has two or more: she sails as it when it is free (Core).)
        internal CareerStarts.PickedShip Add(CareerStarts.StartClass c, bool empty, string loadout = null, string hull = null)
        {
            ShipSpec spec = SpecOf(c.Unit);
            string own = CareerStarts.OwnLoadout(spec, loadout);
            List<string> hulls = hull == null ? null : HullsOf(c.Unit);
            var ship = new CareerStarts.PickedShip { Unit = c.Unit, Loadout = own, Hull = hulls != null && hulls.Count > 1 && hulls.Contains(hull) ? hull : null };
            ship.Fit = empty && Pooled(ship) ? Fits.Empty(spec, FitLoadout(ship)) : null;
            Ships.Add(ship);
            return ship;
        }

        // A ship taken out, her fit with her; the flagship's place to the next.
        internal void RemoveAt(int index)
        {
            if (index < 0 || index >= Ships.Count)
                return;
            CareerStarts.PickedShip gone = Ships[index];
            Ships.RemoveAt(index);
            _fitRatings.Remove(gone);
            if (gone == _chosen)
                Unchoose();
        }

        // The ships as the start takes them: each with a copy of her fit.
        internal List<CareerStarts.PickedShip> Picked() => Ships.Select(s => new CareerStarts.PickedShip { Unit = s.Unit, Fit = s.Fit?.Copy(), Loadout = s.Loadout, Hull = s.Hull }).ToList();

        // ---- The hulls Unit details' arrows step through ----

        // The class's hulls as the start can give them (Core's CareerStarts.HullChoices: the campaign's list for the class, else the game's named hulls
        // in service that year); none for an air start or a class that can't be read.
        internal List<string> HullsOf(string unit)
        {
            if (unit == null || AirStart || _definition == null)
                return new List<string>();
            try
            {
                return CareerStarts.HullChoices(_definition, Catalog, _nation, unit);
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        // The arrows moved `by` from `index`, round the class's hulls (as it was for a class of fewer than two).
        internal int StepHull(string unit, int index, int by)
        {
            int n = HullsOf(unit).Count;
            return n < 2 ? index : ((index + by) % n + n) % n;
        }

        // The hull an Add takes at `index` (null: a class of one hull or none named, the start names her as before).
        internal string ShownHull(string unit, int index)
        {
            List<string> hulls = HullsOf(unit);
            return hulls.Count < 2 ? null : hulls[((index % hulls.Count) + hulls.Count) % hulls.Count];
        }

        // After an Add the arrows on the next hull after `index` not already in the task force (every one in it: simply the next).
        internal int NextHull(string unit, int index)
        {
            List<string> hulls = HullsOf(unit);
            int n = hulls.Count;
            if (n < 2)
                return index;
            for (int step = 1; step <= n; step++)
            {
                int i = ((index + step) % n + n) % n;
                if (!Ships.Any(s => s.Unit == unit && s.Hull == hulls[i]))
                    return i;
            }
            return ((index + 1) % n + n) % n;
        }

        // ---- Prices (Core's) ----

        internal CareerStarts.StartClass ClassOf(string unit) => _offered.FirstOrDefault(c => c.Unit == unit);

        private ShipSpec SpecOf(string unit)
        {
            try
            {
                return Catalog.Ship(unit);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // A class with pools in her default loadout (the one a Career start buys her in): her weapons are chosen.
        // ((Custom weapons, Career fit choice) Or in `loadout`, a fit picked (null: her fit of the year).)
        internal bool Pooled(string unit, string loadout = null) => SpecOf(unit) is ShipSpec spec && Fits.HasPools(spec, loadout ?? spec.DefaultLoadout);

        // ((Custom weapons, Career fit choice) A ship's named fit, her fit of the year when none was picked: what her pools, prices and weapons are of.)
        internal string FitLoadout(CareerStarts.PickedShip ship) => SpecOf(ship.Unit) is ShipSpec spec ? CareerStarts.OwnLoadout(spec, ship.Loadout) ?? spec.DefaultLoadout : null;
        internal bool Pooled(CareerStarts.PickedShip ship) => Pooled(ship.Unit, FitLoadout(ship));

        internal int PriceOf(CareerStarts.PickedShip ship) => ClassOf(ship.Unit) is CareerStarts.StartClass c ? CareerStarts.ShipPriceOf(Catalog, c, ship.Fit, ship.Loadout) : 0;
        internal int HullOf(CareerStarts.PickedShip ship) => ClassOf(ship.Unit) is CareerStarts.StartClass c ? (Pooled(ship) ? EmptyPriceOf(c, ship.Loadout) : StandardPriceOf(c, ship.Loadout)) : 0;
        internal int WeaponsOf(CareerStarts.PickedShip ship) => PriceOf(ship) - HullOf(ship);
        // ((Custom weapons, Career fit choice) Her standard weapons' worth in her fit: her price with them less her empty price there.)
        internal int StandardWeaponsOf(CareerStarts.PickedShip ship) =>
            ClassOf(ship.Unit) is CareerStarts.StartClass c && Pooled(ship) ? StandardPriceOf(c, ship.Loadout) - EmptyPriceOf(c, ship.Loadout) : 0;
        internal int Hulls => Ships.Sum(HullOf);
        internal int Weapons => Ships.Sum(WeaponsOf);
        internal int Cost => Hulls + Weapons;

        // Her pools without a round (CS-rules R8: TAKE COMMAND refused until she has some).
        internal bool NoRounds(CareerStarts.PickedShip ship) => SpecOf(ship.Unit) is ShipSpec spec && Fits.NoRounds(spec, FitLoadout(ship), ship.Fit);

        // ---- What the BUILDER tab says ----

        // The class row's EMPTY (blank for a class without pools: its price under Standard only). (The list's prices: her fit of the year's.)
        // (A submarine start: no price in the list, no pill, no fit's price, no price on the Add button.)
        internal string EmptyPriceText(CareerStarts.StartClass c) => !Free && Pooled(c.Unit) ? c.EmptyPrice.ToString("N0", CultureInfo.InvariantCulture) : "";
        // The profile's price pill. ((Career fit choice) In the fit picked in Unit details.)
        internal string DetailPrice(CareerStarts.StartClass c, string loadout = null) => Free ? ""
            : Pooled(c.Unit, loadout) ? $"{EmptyPriceOf(c, loadout):N0} pts empty" : $"{StandardPriceOf(c, loadout):N0} pts";
        // ((Custom weapons, Career fit choice) "Fit · choose one" over a class's fits (a class of one fit "Fit").)
        internal string LoadoutsHeader(string unit) => SpecOf(unit)?.Loadouts.Count > 1 ? "Fit · choose one" : "Fit";

        // ((Custom weapons, Career fit choice) A fit row's points: the ship's price in that fit with its standard weapons (172 /
        // 208 for a 1985 Perry's Default and Late), not the weapons alone.)
        internal string LoadoutPrice(CareerStarts.StartClass c, string loadout) => Free ? "" : $"{StandardPriceOf(c, loadout):N0} pts";

        // "Add to task force · 172" (a class without pools: "Add to task force" as before) and "Add empty · 86". ((Career fit choice) The fit picked.)
        internal string AddPriceText(CareerStarts.StartClass c, string loadout = null) => c != null && !Free && Pooled(c.Unit, loadout) ? $" · {StandardPriceOf(c, loadout):N0}" : "";
        internal string AddEmptyText(CareerStarts.StartClass c, string loadout = null) => c == null ? "" : $"Add empty · {EmptyPriceOf(c, loadout):N0}";

        // A task force row's second line: "hull 86 · weapons 56 of 86", "weapons none" in the warning colour; nothing for a ship without pools.
        internal (string Head, string Tail, bool None) Split(CareerStarts.PickedShip ship)
        {
            // (A submarine start: no hull nor weapons points; her weapons in words on her line, WeaponsWords.)
            if (Free || !Pooled(ship))
                return ("", "", false);
            bool none = NoRounds(ship);
            return ($"hull {HullOf(ship):N0} · weapons ", none ? "none" : $"{WeaponsOf(ship):N0} of {StandardWeaponsOf(ship):N0}", none);
        }

        // Under the task force: the ships with no rounds, in Core's words (TAKE COMMAND's refusal says the same of the first).
        internal string EmptyWarning()
        {
            List<string> none = Ships.Where(NoRounds).Select(s => s.Unit).ToList();
            return none.Count == 0 ? "" : CareerStarts.NoRoundsText(Catalog, none);
        }

        // Her ratings with her weapons (CareerForce.Ratings with her fit), each fit's once.
        // ((Custom weapons, Career fit choice) In her fit: the standard ones once per class and fit.)
        internal (int Aaw, int Asuw, int Asw) RatingsOf(CareerStarts.PickedShip ship)
        {
            if (ship.Fit == null)
            {
                string key = ship.Loadout == null ? ship.Unit : $"{ship.Unit}|{ship.Loadout}";
                return _standardRatings.TryGetValue(key, out var r) ? r : _standardRatings[key] = CareerForce.Ratings(Catalog, ship.Unit, null, ship.Loadout);
            }
            if (_fitRatings.TryGetValue(ship, out var had) && ReferenceEquals(had.Fit, ship.Fit))
                return had.Ratings;
            var ratings = CareerForce.Ratings(Catalog, ship.Unit, ship.Fit, ship.Loadout);
            _fitRatings[ship] = (ship.Fit, ratings);
            return ratings;
        }

        private string ClassName(string unit) => _className?.Invoke(unit) ?? Catalog.DisplayName(unit);

        // ---- The WEAPONS tab ----

        public ObservableCollection<WeaponShipRow> ShipRows { get; } = new ObservableCollection<WeaponShipRow>();
        public ObservableCollection<WeaponTotalRow> Totals { get; } = new ObservableCollection<WeaponTotalRow>();
        public string Explain => Free ? FreeExplainText : ExplainText;
        // (Standard weapons' and Empty ship's tooltips: a submarine start's without the budget's words.)
        public string StandardTip => Free ? "Her standard weapons" : "Her standard weapons, within the budget";
        public string EmptyShipTip => Free ? "Every round off" : "Every round off: the points come back";
        // (The stores editor's budget bar and its legend: none in a submarine start.)
        public Visibility BudgetBarVisibility => _chosen != null && !Free ? Visibility.Visible : Visibility.Collapsed;
        public string ChosenTitle { get; private set; } = "";
        public string ChosenFit { get; private set; } = "";
        // ((Custom weapons, Career fit choice) The Fit row above the editor, the Shipyard's and the Refits tab's
        // (Kit/StoresEditor.xaml StoresFitItem: a segment each, the closed ones greyed with why); beside it her fit of the year's prices while she is
        // in another ("Late: hull 116 · standard weapons 92"). Made when a ship is chosen or her fit changes, never on a count.)
        public ObservableCollection<FitChoice> FitChoices { get; } = new ObservableCollection<FitChoice>();
        public Visibility FitVisibility => _chosen != null && FitChoices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        public string FitNote { get; private set; } = "";
        public Visibility FitNoteVisibility => FitNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public GridLength BarHulls { get; private set; } = new GridLength(0, GridUnitType.Star);
        public GridLength BarOthers { get; private set; } = new GridLength(0, GridUnitType.Star);
        public GridLength BarShip { get; private set; } = new GridLength(0, GridUnitType.Star);
        public GridLength BarLeft { get; private set; } = new GridLength(1, GridUnitType.Star);
        public string AvailableText { get; private set; } = "";
        public string LegendHulls { get; private set; } = "";
        public string LegendOthers { get; private set; } = "";
        public string LegendShip { get; private set; } = "";
        public string LegendLeft { get; private set; } = "";
        public Visibility EditorVisibility => _chosen != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoShipVisibility => _chosen == null ? Visibility.Visible : Visibility.Collapsed;
        public string NoShipNote => Ships.Count == 0 ? "No ships yet: add them on the BUILDER tab." : "None of your ships has launchers to load: their guns keep their standard load.";
        public Visibility TotalsEmptyVisibility => Totals.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public ICommand StandardCommand { get; }
        public ICommand EmptyCommand { get; }
        public ICommand RevertCommand { get; }
        // ((At 125-150 % UI scale, CareerSetupViewModel.Sized) The ships' column narrower, so the editor keeps its columns.)
        public GridLength ShipsWidth => new GridLength(_narrow ? ShipsNarrow : ShipsWide);

        internal CareerStarts.PickedShip Chosen => _chosen;

        internal void Narrow(bool narrow)
        {
            if (narrow == _narrow)
                return;
            _narrow = narrow;
            OnChanged(nameof(ShipsWidth));
        }

        // The tab shown: the ship chosen before if she is still in the group, else the first with launchers to load; the editor loaded with her.
        internal void Open()
        {
            if (_chosen == null || !Ships.Contains(_chosen))
                Choose(Ships.FirstOrDefault(s => Pooled(s.Unit)));
            else
                Refill();
        }

        // A ship chosen (one with pools): the editor loaded with her fit, Revert and its marks against it (her weapons as they were when chosen).
        internal void Choose(CareerStarts.PickedShip ship)
        {
            if (ship == null || !Ships.Contains(ship) || !Pooled(ship))
            {
                if (ship == null)
                    Unchoose();
                Refill();
                return;
            }
            _chosen = ship;
            ShipSpec spec = SpecOf(ship.Unit);
            // (The editor's amber discs and its rows' and pools' Revert against her standard weapons, as the ships' list's disc; Revert ship to her
            // weapons as they were when chosen.) ((Career fit choice) In her fit.)
            Editor.Load(spec, FitLoadout(ship), ship.Fit, null, ship.Fit);
            FillFitChoices();
            Refill();
        }

        private void Unchoose()
        {
            _chosen = null;
            if (_editor != null && _editor.Loaded)
                _editor.Clear();
            FitChoices.Clear();
            FitNote = "";
            OnChanged(nameof(FitNote));
            OnChanged(nameof(FitNoteVisibility));
            OnChanged(nameof(FitVisibility));
        }

        // ((Custom weapons, Career fit choice) The chosen ship in another fit: her weapons that fit's standard ones
        // (her stored fit cleared: the edits to the old fit dropped), her hull that fit's empty price, the editor loaded with them (Revert ship to them).
        // Over the budget it is still taken: the bar and TAKE COMMAND say so, as for rounds. A fit not open to him (FitLock), or one with no launchers to
        // load (this tab edits launchers; the BUILDER tab buys such a fit), does nothing.
        internal void SwitchFit(string loadout)
        {
            if (_chosen == null || !(SpecOf(_chosen.Unit) is ShipSpec spec) || !(ClassOf(_chosen.Unit) is CareerStarts.StartClass c)
                || spec.Loadouts.All(l => l.Name != loadout) || FitLock(c, loadout) != null || !Fits.HasPools(spec, loadout))
                return;
            string own = CareerStarts.OwnLoadout(spec, loadout);
            if (own == CareerStarts.OwnLoadout(spec, _chosen.Loadout))
                return;
            _chosen.Loadout = own;
            _chosen.Fit = null;
            _fitRatings.Remove(_chosen);
            Editor.Load(spec, FitLoadout(_chosen), null, null, null);
            FillFitChoices();
            if (Changed != null)
                Changed();
            else
                Refill();
        }

        // The Fit row of the chosen ship: each named fit of her class (Refits.LoadoutsOf, the Shipyard's order) as "Late (1983)", hers chosen; one not
        // open greyed with why (FitLock: "from 1986", "at Captain"; or "no launchers to load"); its tip her prices in it.
        private void FillFitChoices()
        {
            FitChoices.Clear();
            FitNote = "";
            if (_chosen != null && SpecOf(_chosen.Unit) is ShipSpec spec && ClassOf(_chosen.Unit) is CareerStarts.StartClass c && spec.Loadouts.Count > 1)
            {
                string mine = FitLoadout(_chosen);
                foreach (ShipLoadout l in Refits.LoadoutsOf(spec))
                {
                    string name = l.Name;
                    string locked = FitLock(c, name) ?? (Fits.HasPools(spec, name) ? null : "no launchers to load");
                    int hull = EmptyPriceOf(c, name), standard = StandardPriceOf(c, name);
                    string year = name == spec.DefaultLoadout ? $", the fit of {_definition?.start.Year}" : "";
                    FitChoices.Add(new FitChoice
                    {
                        Name = Refits.TitleOf(l), Lock = locked ?? "", Unlocked = locked == null, On = name == mine,
                        Tip = locked != null ? $"{FitLabel(name)}: {locked}"
                            : Free ? $"{FitLabel(name)}{year}. Her weapons become its standard ones."
                            : $"{FitLabel(name)}{year}: hull {hull:N0} · standard weapons {standard - hull:N0} · {standard:N0} pts with them. Her weapons become its standard ones.",
                        Command = Command("Choose the fit", () => SwitchFit(name)),
                    });
                }
                if (mine != spec.DefaultLoadout && Fits.HasPools(spec, spec.DefaultLoadout) && !Free)
                {
                    int hull = EmptyPriceOf(c, spec.DefaultLoadout);
                    FitNote = $"{FitLabel(spec.DefaultLoadout)}: hull {hull:N0} · standard weapons {StandardPriceOf(c, spec.DefaultLoadout) - hull:N0}";
                }
            }
            OnChanged(nameof(FitNote));
            OnChanged(nameof(FitNoteVisibility));
            OnChanged(nameof(FitVisibility));
        }

        // The most her weapons may be worth: the budget less the hulls and the other ships' weapons.
        private int SpendMost() => _chosen == null ? int.MaxValue : _budget - (Cost - WeaponsOf(_chosen));

        // The editor's change kept as her fit (normalised: her standard weapons are no fit), then the screen counts again.
        private void EditorChanged()
        {
            if (_chosen == null)
                return;
            _chosen.Fit = Editor.Stored;
            // (The screen's count fills the tab again; alone, the tab fills itself.)
            if (Changed != null)
                Changed();
            else
                Refill();
        }

        // Her place in the group: the task force's flagship, else "Ship 2" ("Boat 2" for a submarine): the ships are named as they sail.
        internal string NameOf(CareerStarts.PickedShip ship)
        {
            int i = Ships.IndexOf(ship);
            if (i == 0 && _flagFirst)
                return "Flagship";
            return $"{(ClassOf(ship.Unit)?.Submarine == true ? "Boat" : "Ship")} {i + 1}";
        }

        // The tab's rows, title, bar and totals filled again from the pick (in place: RowSync).
        internal void Refill()
        {
            foreach (CareerStarts.PickedShip gone in _fitRatings.Keys.Where(k => !Ships.Contains(k)).ToList())
                _fitRatings.Remove(gone);
            RowSync.Sync(ShipRows, Ships, r => r.Ship, s => s, MakeRow, (row, s) => FillRow(row));
            foreach (WeaponShipRow row in ShipRows)
                FillRow(row);
            int hulls = Hulls, weapons = Weapons, cost = hulls + weapons, left = _budget - cost;
            int ship = _chosen == null ? 0 : WeaponsOf(_chosen);
            BarHulls = Star(hulls);
            BarOthers = Star(weapons - ship);
            BarShip = Star(ship);
            BarLeft = Star(Math.Max(0, left));
            // (A submarine start: the bar and its legend hidden (BudgetBarVisibility), and empty.)
            bool free = Free;
            AvailableText = free ? "" : $"{left:N0} available of {_budget:N0} pts";
            LegendHulls = free ? "" : $"Hulls {hulls:N0}";
            LegendOthers = free ? "" : $"Other ships' weapons {weapons - ship:N0}";
            LegendShip = _chosen == null || free ? "" : $"{NameOf(_chosen)} {ship:N0}";
            LegendLeft = free ? "" : $"Remaining {Math.Max(0, left):N0}";
            if (_chosen != null)
            {
                ChosenTitle = $"{NameOf(_chosen)} · {ClassName(_chosen.Unit)}";
                // (The fit by the game's own name here ("Default", as the Shipyard and the Refits tab write it): "fit Standard" beside
                // "standard 95" and the Standard weapons button read as three things.) ((Custom weapons, Career fit choice)
                // The Fit row names it now: the line her hull, weapons and standard weapons in it.) ((The WEAPONS
                // tab: "Skipjack SSN-585 · Default fit") A submarine start: her fit by name, no points.)
                ChosenFit = free ? $"{FitLabel(FitLoadout(_chosen))} fit" : $"hull {HullOf(_chosen):N0} · weapons {ship:N0} pts · standard {StandardWeaponsOf(_chosen):N0}";
            }
            else
            {
                ChosenTitle = "";
                ChosenFit = "";
            }
            FillTotals();
            foreach (string p in new[] { nameof(BarHulls), nameof(BarOthers), nameof(BarShip), nameof(BarLeft), nameof(AvailableText), nameof(LegendHulls), nameof(LegendOthers),
                                         nameof(LegendShip), nameof(LegendLeft), nameof(ChosenTitle), nameof(ChosenFit), nameof(EditorVisibility), nameof(NoShipVisibility),
                                         nameof(NoShipNote), nameof(TotalsEmptyVisibility), nameof(FitVisibility), nameof(BudgetBarVisibility) })
                OnChanged(p);
        }

        private static GridLength Star(int n) => new GridLength(Math.Max(0, n), GridUnitType.Star);

        // ((Career fit choice) Her fit's pools: a fit is changed on this tab only for a chosen ship, never to one without (SwitchFit), so this holds.)
        private WeaponShipRow MakeRow(CareerStarts.PickedShip ship)
        {
            bool pooled = Pooled(ship);
            var row = new WeaponShipRow
            {
                Ship = ship, Profile = _profile(ship.Unit), Enabled = pooled,
                Tip = pooled ? "Load her weapons" : "Her guns keep their standard load: nothing to choose",
            };
            row.SelectCommand = Command("Choose a ship", () => Choose(ship));
            return row;
        }

        private void FillRow(WeaponShipRow row)
        {
            CareerStarts.PickedShip ship = row.Ship;
            row.Name = NameOf(ship);
            row.Selected = ship == _chosen;
            // ((Custom weapons, Career fit choice) The line names her fit: "Perry · Default · 70 of 70".)
            string fit = FitLabel(FitLoadout(ship));
            if (!row.Enabled)
            {
                row.LineHead = $"{ClassName(ship.Unit)} · {fit} · no launchers to load";
                row.LineTail = "";
                row.Differs = false;
                return;
            }
            bool none = NoRounds(ship);
            row.LineHead = $"{ClassName(ship.Unit)} · {fit} · ";
            // (A submarine start: her weapons in words, no points.)
            row.LineTail = Free ? WeaponsWords(ship) : none ? "weapons none" : $"{WeaponsOf(ship):N0} of {StandardWeaponsOf(ship):N0}";
            row.TailInk = none ? SetupInk.Strained : SetupInk.Muted;
            // (A stored fit is never the standard one: Fits.Normalise.)
            row.Differs = ship.Fit != null;
        }

        // The group's weapons in its pools, by weapon in the order the ships carry them: rounds and points (Fits.WeaponValue, as her fit's value counts them).
        private void FillTotals()
        {
            var order = new List<string>();
            var rounds = new Dictionary<string, int>();
            var points = new Dictionary<string, double>();
            foreach (CareerStarts.PickedShip ship in Ships)
            {
                ShipSpec spec = SpecOf(ship.Unit);
                string loadout = FitLoadout(ship);
                if (spec == null || !Fits.HasPools(spec, loadout))
                    continue;
                foreach (KeyValuePair<string, int> e in Fits.PoolRounds(spec, loadout, ship.Fit))
                {
                    if (e.Value <= 0)
                        continue;
                    if (!rounds.ContainsKey(e.Key))
                    {
                        order.Add(e.Key);
                        rounds[e.Key] = 0;
                        points[e.Key] = 0;
                    }
                    rounds[e.Key] += e.Value;
                    points[e.Key] += Fits.WeaponValue(spec, loadout, e.Key, e.Value);
                }
            }
            RowSync.Sync(Totals, order, r => r.Weapon, w => w, w => new WeaponTotalRow { Weapon = w, Name = Catalog.AmmoName(w) ?? w }, null);
            foreach (WeaponTotalRow row in Totals)
            {
                row.Rounds = rounds[row.Weapon].ToString("N0", CultureInfo.InvariantCulture);
                // (A submarine start: rounds only.)
                row.Points = Free ? "" : points[row.Weapon].ToString("0.0", CultureInfo.InvariantCulture);
            }
        }
    }
}
