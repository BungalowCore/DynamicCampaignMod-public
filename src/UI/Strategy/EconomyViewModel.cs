using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A base's line in the Economy window's income: its kind as the map's glyph (anchor or plane), its name, a bar against the best earner (its
    // done and left parts as star widths: the column's width from the window), its income; under By amount its nation's flag too.
    public sealed class IncomeRow
    {
        public string Name { get; internal set; }
        public Geometry Icon { get; internal set; }
        public ImageSource Flag { get; internal set; }
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Income { get; internal set; }
        public GridLength Done { get; internal set; }
        public GridLength Left { get; internal set; }
        public string Tip { get; internal set; }
    }

    // A column of the income: a nation's bases under its flag with their total (By nation), or a part of the one list by income (By amount: the
    // first part headed "All nations", the others' heads left blank so the rows line up).
    public sealed class IncomeGroup
    {
        public string Nation { get; internal set; }
        public ImageSource Flag { get; internal set; }
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Total { get; internal set; }
        public List<IncomeRow> Rows { get; internal set; }
    }

    // A day's payment as a bar of the chart: its amount above it, the day of the war under it, its height against the best day; today's in sand.
    public sealed class PaymentBar
    {
        public string Day { get; internal set; }
        public string Amount { get; internal set; }
        public double Height { get; internal set; }
        public bool Today { get; internal set; }
        public string Tip { get; internal set; }
    }

    // The Economy window (0.21.1; (Rework Q1.6; the window's width to wider columns)). The header:
    // "Points and income · paid every day at 00:00Z" and its KPI boxes from the state: TREASURY (points in hand), INCOME (a day, the bases
    // paying), NEXT PAYMENT (in how long, on a new clock minute only), AT RISK (the daily income of our bases a land front threatens now: the
    // Fronts window's threats; left out while the land war doesn't run). The body: the payments of the last two weeks as a bar chart the
    // window's width (today's bar in sand, its note "+86 today" and what the bases lost cost us), then the income by base, By nation (a column
    // per nation under its flag) or By amount (one list by income), and at the foot the bases lost to the enemy with the income rule in the (i).
    // The cuts: the rank tile, the war-will tile (with its per-tick read of the last change), "What points buy"
    // and its two links, the income-rule paragraph, the 38 px treasury figure, the fixed 40-wide income column.
    // Refresh runs four times a second, paused or not: the bases and the threats walked with plain loops into integers (nothing made), each
    // part rebuilt only when the integer signature of what it shows changes (Core/Sim/ViewSignature).
    public sealed class EconomyViewModel : ViewModel, IStripPanel
    {
        // The chart's bars at most this high (the best day's), the amounts above them.
        public const double PlotHeight = 190;
        // The income's columns: at least three, a fourth for a fourth nation.
        public const int LeastColumns = 3, MostColumns = 4;

        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Economy", StripGlyphs.Chart, "Points and income · paid every day at 00:00Z"));

        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly string _sideId;
        private readonly ViewSignature _headerSignature = new ViewSignature(), _chartSignature = new ViewSignature(), _incomeSignature = new ViewSignature(),
            _lostSignature = new ViewSignature();
        private bool _byAmount;
        // (Each base's home side ours, from the definition: made once, again only if the bases change.)
        private bool[] _home;
        private int _basesSeen = -1;
        // (The walk's results: the bases held and lost, the threats.)
        private int _heldIncome, _earning, _heldHash, _lostIncome, _lostCount, _lostHash, _riskIncome, _riskCount, _riskHash;
        private bool _riskOn;
        // (How many parts were rebuilt: the tests' idle-tick check.)
        internal int Builds { get; private set; }

        internal EconomyViewModel(CampaignSim sim, IFleetPictures pictures)
        {
            _sim = sim;
            _pictures = pictures;
            _sideId = sim.State.PlayerSideId;
            ByNation = new SwitchChoice("By nation", Command("Income by nation", () => Sort(false)), "A column per nation, under its flag", on: true);
            ByAmount = new SwitchChoice("By amount", Command("Income by amount", () => Sort(true)), "One list, the richest base first");
            Switch = new List<SwitchChoice> { ByNation, ByAmount };
        }

        public SwitchChoice ByNation { get; }
        public SwitchChoice ByAmount { get; }
        public List<SwitchChoice> Switch { get; }

        public List<PaymentBar> Bars { get; private set; } = new List<PaymentBar>();
        public string ChartNote { get; private set; } = "";
        public string NoPayments { get; private set; } = "";
        public Visibility NoPaymentsVisibility => string.IsNullOrEmpty(NoPayments) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility BarsVisibility => Bars.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        public List<IncomeGroup> Groups { get; private set; } = new List<IncomeGroup>();
        public int Columns { get; private set; } = LeastColumns;
        public string NoIncome { get; private set; } = "";
        public Visibility NoIncomeVisibility => string.IsNullOrEmpty(NoIncome) ? Visibility.Collapsed : Visibility.Visible;

        public string LostNames { get; private set; } = "";
        public string LostAfter { get; private set; } = "";
        public string LostTip { get; private set; } = "";
        // (The income rule, in the foot's (i): the cut paragraph's words.) ((1.0.1, game master takeover, package 6, row 49) The enemy the game master
        // runs is paid nothing now (Sim/Economy.Pays): the line says what a lost base costs us: "lose one and
        // its income is lost to us".)
        public string IncomeRule => "Every base we hold pays its income every day at 00:00Z. Take a base and its income is ours; lose one and its income is lost to us. "
                                    + "Lost here: the bases that were ours at the war's start and the enemy holds now.";

        private void Sort(bool byAmount)
        {
            _byAmount = byAmount;
            ByNation.On = !byAmount;
            ByAmount.On = byAmount;
            _incomeSignature.Reset();
            Refresh();
        }

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            Walk(state);
            RefreshHeader(state);
            RefreshChart(state);
            RefreshIncome(state);
            RefreshLost(state);
        }

        // ---- The walk: plain loops, nothing made ----

        private void Walk(CampaignState state)
        {
            List<BaseDefinition> bases = state.Definition.bases;
            if (_home == null || _basesSeen != bases.Count)
            {
                _basesSeen = bases.Count;
                _home = new bool[bases.Count];
                for (int i = 0; i < bases.Count; i++)
                    _home[i] = WarWill.HomeSide(state, bases[i]) == _sideId;
            }
            int held = 0, earning = 0, heldHash = 17, lost = 0, lostCount = 0, lostHash = 17;
            for (int i = 0; i < bases.Count; i++)
            {
                BaseDefinition b = bases[i];
                string holder = state.OwnerOf(b.id);
                if (holder == _sideId)
                {
                    held += b.income;
                    if (b.income > 0)
                        earning++;
                    // (Its depot mark is in the row's tip: a depot works for the side campaign.json gives it.)
                    heldHash = unchecked(((heldHash * 31 + i) * 31 + b.income) * 2 + (b.depot && holder == b.side ? 1 : 0));
                }
                else if (holder != null && _home[i])
                {
                    lost += b.income;
                    lostCount++;
                    lostHash = unchecked((lostHash * 31 + i) * 31 + b.income);
                }
            }
            _heldIncome = held;
            _earning = earning;
            _heldHash = heldHash;
            _lostIncome = lost;
            _lostCount = lostCount;
            _lostHash = lostHash;
            // The threats to our bases still ours (their order, by deadline, is fixed by who they are: a sum of them is enough).
            _riskOn = state.Fronts?.Started == true;
            int risk = 0, riskCount = 0, riskHash = 0;
            if (_riskOn)
            {
                List<BaseThreat> threats = state.Fronts.Threats;
                for (int i = 0; i < threats.Count; i++)
                {
                    BaseThreat threat = threats[i];
                    if (threat.SideId != _sideId || state.OwnerOf(threat.BaseId) != _sideId)
                        continue;
                    int income = IncomeOf(bases, threat.BaseId);
                    risk += income;
                    riskCount++;
                    riskHash = unchecked(riskHash + RuntimeHelpers.GetHashCode(threat) * 7 + income);
                }
            }
            _riskIncome = risk;
            _riskCount = riskCount;
            _riskHash = riskHash;
        }

        private static int IncomeOf(List<BaseDefinition> bases, string id)
        {
            for (int i = 0; i < bases.Count; i++)
                if (bases[i].id == id)
                    return bases[i].income;
            return 0;
        }

        // (As Economy.IncomePerDay, without its lists.)
        // (In Career the player's is his command's bases': Economy's own figure.)
        private int IncomePerDay(CampaignState state) =>
            Career.OwnPoints(state, _sideId) ? _sim.Economy.IncomePerDay(_sideId) : (int)Math.Round(_heldIncome * state.IncomeFactor(_sideId));

        // ---- The header ----

        private void RefreshHeader(CampaignState state)
        {
            DateTime next = _sim.Economy.NextPayment;
            int points = state.PointsOf(_sideId), income = IncomePerDay(state), minutes = EconomyList.MinutesToPayment(state, next);
            if (!_headerSignature.Begin().Add(points).Add(income).Add(_earning).Add(minutes).Add(next.Ticks).Add(_riskOn).Add(_riskCount).Add(_riskIncome).Add(_riskHash).Changed())
                return;
            Builds++;
            PanelHeader header = Header;
            header[0].Fill("Treasury", $"{points:N0} pts", "", tip: "The points in hand: new ships and aircraft (Shipyard) and airlift flights (Logistics) are paid from them");
            // ((The +80 was the side's income, not the task force's) In Career his command's bases, said so: not the side's count.)
            if (Career.OwnPoints(state, _sideId))
            {
                int mine = 0;
                foreach (BaseDefinition b in state.Definition.bases)
                    if (b.income > 0 && state.OwnerOf(b.id) == _sideId && Career.CommandsBase(state, b.id))
                        mine++;
                header[1].Fill("Income", $"+{income:N0} / day", mine == 0 ? "no base under you" : mine == 1 ? "1 base under you" : $"{mine} bases under you",
                               tip: "The income of the bases under your command, paid every day at 00:00Z. A task force or a task group holds none: its points come from its battles and orders");
            }
            else
                header[1].Fill("Income", $"+{income:N0} / day", _earning == 1 ? "1 base" : $"{_earning} bases", tip: "Our bases' income together, paid every day at 00:00Z");
            header[2].Fill("Next payment", EconomyList.InText(minutes), "00:00Z", tip: $"+{income:N0} points at {TimeText.At(next)}, at today's income");
            if (!_riskOn)
            {
                header[3].Clear();
                return;
            }
            if (_riskCount == 0)
            {
                header[3].Fill("At risk", "none", "no base threatened", tip: "The daily income of our bases a land front threatens: none now");
                return;
            }
            var names = new List<BaseDefinition>(_riskCount);
            foreach (var (b, _) in EconomyList.AtRisk(state, _sideId))
                names.Add(b);
            var list = new System.Text.StringBuilder();
            foreach (BaseDefinition b in names)
                list.Append(list.Length > 0 ? ", " : "").Append(b.name);
            header[3].Fill("At risk", _riskIncome == 0 ? "0 / day" : $"−{_riskIncome:N0} / day", $"{list} threatened", warn: true,
                           tip: $"The daily income of our bases a land front threatens now: {EconomyList.Names(names)}. A threatened base falls if the enemy takes its ground and holds it to the deadline (the Fronts window)");
        }

        // ---- The chart ----

        private void RefreshChart(CampaignState state)
        {
            long today = state.Now.Date.Ticks / TimeSpan.TicksPerDay;
            if (!_chartSignature.Begin().Add(state.IncomeHistory.Count).Add(state.IncomePaidThrough.Ticks).Add(today).Add(_lostCount).Add(_lostIncome).Changed())
                return;
            Builds++;
            List<IncomeRecord> paid = EconomyList.Payments(state, _sideId);
            int most = 1;
            foreach (IncomeRecord r in paid)
                most = Math.Max(most, r.Amount);
            var bars = new List<PaymentBar>(paid.Count);
            IncomeRecord last = null;
            foreach (IncomeRecord r in paid)
            {
                bool isToday = r.Day.Date == state.Now.Date;
                string day = EconomyList.DayLabel(state, r.Day);
                bars.Add(new PaymentBar
                {
                    Day = day, Amount = $"+{r.Amount:N0}", Height = Math.Max(2, PlotHeight * Math.Max(0, r.Amount) / most), Today = isToday,
                    Tip = $"{TimeText.Day(r.Day)} 00:00Z ({day}): +{r.Amount:N0} points" + (isToday ? ", today" : ""),
                });
                last = r;
            }
            Bars = bars;
            NoPayments = paid.Count == 0 ? $"No payment yet: the first comes at 00:00Z, {TimeText.Day(_sim.Economy.NextPayment)}." : "";
            string paidNote = last == null ? "" : last.Day.Date == state.Now.Date ? $"+{last.Amount:N0} today" : $"+{last.Amount:N0} on {TimeText.Day(last.Day)}";
            string lostNote = _lostCount == 0 ? "" : $"the war has cost us {(_lostCount == 1 ? "1 base's" : $"{_lostCount} bases'")} income (−{_lostIncome:N0})";
            ChartNote = paidNote.Length > 0 && lostNote.Length > 0 ? $"{paidNote} · {lostNote}" : paidNote + lostNote;
            foreach (string name in new[] { nameof(Bars), nameof(BarsVisibility), nameof(NoPayments), nameof(NoPaymentsVisibility), nameof(ChartNote) })
                OnChanged(name);
        }

        // ---- The income by base ----

        private void RefreshIncome(CampaignState state)
        {
            if (!_incomeSignature.Begin().Add(_heldHash).Add(_byAmount).Changed())
                return;
            Builds++;
            var earning = new List<BaseDefinition>();
            foreach (BaseDefinition b in state.Definition.bases)
                if (b.income > 0 && state.OwnerOf(b.id) == _sideId)
                    earning.Add(b);
            earning.Sort(EconomyList.ByIncome);
            int best = earning.Count > 0 ? earning[0].income : 1;
            var groups = new List<IncomeGroup>();
            if (_byAmount)
            {
                int per = Math.Max(1, (earning.Count + LeastColumns - 1) / LeastColumns), total = 0;
                foreach (BaseDefinition b in earning)
                    total += b.income;
                for (int start = 0; start < earning.Count; start += per)
                {
                    var rows = new List<IncomeRow>();
                    for (int i = start; i < Math.Min(earning.Count, start + per); i++)
                        rows.Add(Row(state, earning[i], best, flag: true));
                    groups.Add(start == 0
                        ? new IncomeGroup { Nation = "All nations", Total = $"+{total:N0}", Rows = rows }
                        : new IncomeGroup { Nation = "", Total = "", Rows = rows });
                }
                Columns = LeastColumns;
            }
            else
            {
                var byNation = new Dictionary<string, List<BaseDefinition>>();
                var totals = new Dictionary<string, int>();
                var order = new List<string>();
                foreach (BaseDefinition b in earning)
                {
                    string nation = state.NationOf(_sideId, b.nation) ?? "";
                    if (!byNation.TryGetValue(nation, out List<BaseDefinition> bases))
                    {
                        byNation[nation] = bases = new List<BaseDefinition>();
                        totals[nation] = 0;
                        order.Add(nation);
                    }
                    bases.Add(b);
                    totals[nation] += b.income;
                }
                order.Sort((x, y) =>
                {
                    int byTotal = totals[y].CompareTo(totals[x]);
                    return byTotal != 0 ? byTotal : string.CompareOrdinal(x, y);
                });
                foreach (string nation in order)
                {
                    var rows = new List<IncomeRow>();
                    foreach (BaseDefinition b in byNation[nation])
                        rows.Add(Row(state, b, best, flag: false));
                    groups.Add(new IncomeGroup { Nation = CareerRecord.NationName(nation), Flag = _pictures.Flag(nation), Total = $"+{totals[nation]:N0}", Rows = rows });
                }
                Columns = Math.Max(LeastColumns, Math.Min(MostColumns, groups.Count));
            }
            Groups = groups;
            NoIncome = earning.Count == 0 ? "No base of ours earns income now." : "";
            foreach (string name in new[] { nameof(Groups), nameof(Columns), nameof(NoIncome), nameof(NoIncomeVisibility) })
                OnChanged(name);
        }

        private IncomeRow Row(CampaignState state, BaseDefinition b, int best, bool flag)
        {
            double share = Math.Max(0.02, Math.Min(1, b.income / (double)Math.Max(1, best)));
            string nation = state.NationOf(_sideId, b.nation);
            return new IncomeRow
            {
                Name = b.name, Icon = b.kind == BaseKind.AirBase ? BaseGlyphs.Plane : BaseGlyphs.Anchor, Flag = flag ? _pictures.Flag(nation) : null,
                Income = $"+{b.income:N0}",
                Done = new GridLength((float)share, GridUnitType.Star), Left = new GridLength((float)Math.Max(0.0001, 1 - share), GridUnitType.Star),
                Tip = $"{b.name}: {Kind(b)}{(state.IsDepot(b) ? ", a depot" : "")}{(flag ? $", {CareerRecord.NationName(nation)}" : "")} · +{b.income:N0} points a day",
            };
        }

        private static string Kind(BaseDefinition b) => b.kind switch
        {
            BaseKind.NavalBase => "naval base",
            BaseKind.AirBase => "airfield",
            _ => "port",
        };

        // ---- The foot: the bases lost to the enemy ----

        private void RefreshLost(CampaignState state)
        {
            if (!_lostSignature.Begin().Add(_lostHash).Add(_lostCount).Changed())
                return;
            Builds++;
            List<BaseDefinition> lost = EconomyList.Lost(state, _sideId);
            // (The names in the enemy's red; "none" in the line's own grey.)
            LostNames = lost.Count == 0 ? "" : EconomyList.Names(lost);
            LostAfter = lost.Count == 0 ? "none" : lost.Count == 1 ? " · it now pays the other side." : " · they now pay the other side.";
            LostTip = lost.Count == 0 ? "No base that was ours at the war's start is in the enemy's hands."
                : $"Lost to the enemy: {LostNames}, −{_lostIncome:N0} points a day{LostAfter}";
            foreach (string name in new[] { nameof(LostNames), nameof(LostAfter), nameof(LostTip) })
                OnChanged(name);
        }
    }
}
