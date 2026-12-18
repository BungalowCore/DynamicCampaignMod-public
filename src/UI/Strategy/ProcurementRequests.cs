using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;

namespace DynamicCampaignMod.UI.Strategy
{
    // (Rework G6: only the theatre commander buys, any post below asks)
    // The Shipyard window in Career below the theatre post: the same class rows, nation switch and detail pane, listing what he
    // can ask for (Admiralty.RequestList: the tiers his points have earned; above them greyed with the points they need; ((1.0.1 package 5, item 17)
    // carriers and battleships, and what a Captain's task force can't have, greyed too with the post that gets them: RequestClass.Barred),
    // prices in today's points, REQUEST for ORDER, no Join at, an ARRIVES line, the Requests in place of the requisitions, and the post's tabs
    // (a task force Ships; an air base Aircraft; a task group Ships and Amphibious; a sector and up all three). The superior's answer on G5's card
    // (PlanAnswer, the same look over the detail pane), at once: approved, delayed, refused, or a counter-offer with ACCEPT THE <class> and NO THANKS.
    // The theatre post and Theatre Commander never come here. Every part behind its integer signature, as the rest of the window: RequestList and
    // the record's points read only when what they depend on changed, an idle tick makes nothing.
    public sealed partial class ProcurementViewModel
    {
        private const float DimmedClass = 0.55f;
        private static readonly Brush Sand = new SolidColorBrush(Color.FromArgb(255, 0xD5, 0xA8, 0x76)),
            CarefulTrait = new SolidColorBrush(Color.FromArgb(255, 0x6F, 0xA8, 0xDC)), BoldTrait = new SolidColorBrush(Color.FromArgb(255, 0xE0, 0x70, 0x50));

        private bool _asks, _nationsLocked;
        // The class selected (by unit: RequestList makes new objects), and what it was built into: _selected its catalogue entry or a stand-in's.
        private string _askUnit;
        private RequestClass _asked;
        private int _askStamp;
        private readonly Dictionary<string, CatalogueEntry> _standIns = new Dictionary<string, CatalogueEntry>();
        // (The record, read when it changes; the request under way; the tab's classes as listed; the portraits for the answer.)
        private int _postId, _promo, _earned, _recordHash, _tabOpen, _tabTotal;
        private BuildOrder _request;
        private string _requestName;
        private readonly IAdmiraltyPictures _portraits;
        private readonly ViewSignature _recordSignature = new ViewSignature(), _postSignature = new ViewSignature(), _askCatalogueSignature = new ViewSignature(),
            _askDetailSignature = new ViewSignature(), _askOrderSignature = new ViewSignature(), _askHeaderSignature = new ViewSignature();

        // (For the tests: what is listed and asked for now.)
        internal RequestClass AskedNow => _asked;

        // ---- What the window says, by who is using it ----

        public string BuildHead => _asks ? "ARRIVES" : "BUILD";
        public string UnlockedTip => _asks ? "Hide the classes your record has not opened yet" : "Hide the classes your rank doesn't unlock yet";
        public string RequestsTitle => _asks ? "Requests" : "Requisitions";
        public Visibility CancelNoteVisibility => _asks ? Visibility.Collapsed : Visibility.Visible;
        public string NothingText => _asks ? "Nothing asked for." : "Nothing on order.";
        public Visibility NothingInfoVisibility => _asks ? Visibility.Collapsed : Visibility.Visible;

        private string HintWhileAsking => "Choose a class; what is above your record is shown greyed with the promotion points it needs.";
        private const string RequestRule = "What your superior grants is paid from your points as he grants it and cannot be cancelled. She arrives by herself and is yours to order: send her to your group with Merge with a group (MISSION, Move), or keep her apart. A Captain's sails to join his task force.";

        // For a class his superior can only refuse or offer something for (full, or dearer than his points) the button on the game's plain look, the words
        // the same: pressing it still asks him (refusals and offers "for a real reason").
        private bool _orderPlain;
        public bool OrderPlain { get => _orderPlain; private set => Set(ref _orderPlain, value); }

        // ---- The superior's answer ----

        private PlanAnswer _answer;
        private RequestResult _offer;
        private ICommand _acceptOffer, _noThanks;
        private string _acceptText = "", _acceptTip = "";
        private Visibility _offerVisibility = Visibility.Collapsed;
        public PlanAnswer SuperiorAnswer => _answer ??= new PlanAnswer();
        public Visibility OfferVisibility { get => _offerVisibility; private set => Set(ref _offerVisibility, value); }
        public string AcceptText { get => _acceptText; private set => Set(ref _acceptText, value); }
        public string AcceptTip { get => _acceptTip; private set => Set(ref _acceptTip, value); }
        public ICommand AcceptOfferCommand => _acceptOffer ??= Command("Accept the offer", AcceptOffer);
        public ICommand NoThanksCommand => _noThanks ??= Command("Decline the offer", HideRequestAnswer);

        private ICommand NationCommand(int index)
        {
            ICommand choose = Command("Shipyard nation", () => ChooseNation(index));
            return new DelegateCommand(_ => !_nationsLocked || index == _nation, _ => choose.Execute(null));
        }

        private static string NationTip(string nation) => nation == null ? "Every nation's classes" : $"{CareerRecord.NationName(nation)}'s classes only";

        // ---- The refresh ----

        // Whether he asks now (the window then done): Career below the theatre post; the mode switched as a promotion or a relief crosses it.
        private bool RefreshAsking(CampaignState state)
        {
            bool asks = Career.Asks(state);
            if (asks != _asks)
            {
                _asks = asks;
                ModeChanged();
            }
            if (!asks)
                return false;
            ReadRecord(state);
            RefreshPost(state);
            RefreshAskCatalogue(state);
            RefreshAskDetail(state);
            RefreshAskOrder(state);
            RefreshAskHeader(state);
            RefreshAskRequests(state);
            return true;
        }

        // The window taken over from the other mode: nothing of what it showed is kept.
        private void ModeChanged()
        {
            foreach (ViewSignature signature in new[] { _worldSignature, _catalogueSignature, _detailSignature, _orderSignature, _headerSignature, _buildingSignature,
                         _recordSignature, _postSignature, _askCatalogueSignature, _askDetailSignature, _askOrderSignature, _askHeaderSignature })
                signature.Reset();
            _selected = null;
            _asked = null;
            _askUnit = null;
            Groups.Clear();
            Building.Clear();
            Message = "";
            HideRequestAnswer();
            NoDepot = "";
            OrderPlain = false;
            // ((Custom weapons) Asking, he buys nothing: the standard weapons, no editor, COST alone.)
            DropCustom();
            ClearCustomLines();
            PriceHeadsChanged();
            if (!_asks)
            {
                _nationsLocked = false;
                for (int i = 0; i < _nations.Count; i++)
                    Nations[i].Tip = NationTip(_nations[i]);
                SetNation(0);
                for (int t = 0; t < _tabs.Length; t++)
                {
                    Tabs[t].Hidden = false;
                    Tabs[t].Count = $"{_tabs[t].Count}";
                }
                Header.Context = "New ships and aircraft · paid when ordered, they join where JOIN AT says";
            }
            foreach (string name in new[] { nameof(BuildHead), nameof(UnlockedTip), nameof(RequestsTitle), nameof(CancelNoteVisibility), nameof(NothingText), nameof(NothingInfoVisibility),
                         nameof(TabHint), nameof(RequisitionRule) })
                OnChanged(name);
        }

        // His post, his points (the awards' sum made only when the record changed: no walk on an idle tick), the request under way.
        private void ReadRecord(CampaignState state)
        {
            _postId = state.Command?.PlayerNodeId ?? 0;
            CareerState career = state.CareerProgress;
            ServiceRecord service = state.Service;
            _recordHash = unchecked((((career?.PointsForfeited ?? 0) * 31 + (career?.Rank ?? 0)) * 31 + (service?.Awards.Count ?? 0)) * 31 + (service?.Events.Count ?? 0));
            if (_recordSignature.Begin().Add(_recordHash).Changed())
            {
                _promo = Promotions.Points(state);
                _earned = _sim.Admiralty.EarnedRank();
            }
            BuildOrder request = null;
            List<BuildOrder> orders = state.BuildOrders;
            for (int i = 0; i < orders.Count && request == null; i++)
                if (orders[i].Requested && orders[i].SideId == _sideId)
                    request = orders[i];
            _request = request;
        }

        // The tabs his post has and the nation lock (below a sector his own navy's classes): as he takes a post.
        private void RefreshPost(CampaignState state)
        {
            if (_postSignature.Begin().Add(_postId).Changed())
                BuildPost(state);
        }

        private void BuildPost(CampaignState state)
        {
            Built("post");
            CommandNode post = Career.PlayerNode(state);
            bool ships = post == null || Admiralty.PostAsksShips(post), aircraft = Admiralty.PostAsksAircraft(post);
            // (A Captain's task force asks for neither amphibious ships nor oilers: the list has none, so the tab goes.)
            bool amphibious = post != null && ships && _sim.Admiralty.RequestList(false).Any(c => InAskTab(c, Tab.Ground));
            Tabs[(int)Tab.Ships].Hidden = !ships;
            Tabs[(int)Tab.Aircraft].Hidden = !aircraft;
            Tabs[(int)Tab.Ground].Hidden = !amphibious;
            if (Tabs[(int)_tab].Hidden)
            {
                PanelTab first = Tabs.Items.First(t => !t.Hidden);
                // (Chosen without its callback: it would refresh from inside this refresh.)
                Action chosen = Tabs.Chosen;
                Tabs.Chosen = null;
                Tabs.Choose(first);
                Tabs.Chosen = chosen;
                _tab = (Tab)Tabs.Items.IndexOf(first);
                _askUnit = null;
                TabChosen?.Invoke();
            }
            _nationsLocked = !(Admiralty.OrdersLevel(post) is CommandLevel.Sector or CommandLevel.Fleet or CommandLevel.Theatre);
            string own = state.CareerNation ?? PlayerCommander.Of(state)?.Nation;
            int index = _nationsLocked ? Math.Max(0, _nations.IndexOf(own)) : 0;
            NavyDefinition navy = PlayerCommander.NavyOf(state, PlayerCommander.Of(state));
            string opens = PlayerCommander.RankName(state.Definition, navy, _sideId, 2, Commanders.Year(state));
            SetNation(index);
            for (int i = 0; i < _nations.Count; i++)
                Nations[i].Tip = _nationsLocked && i != index ? $"Other navies' classes open at {opens}" : NationTip(_nations[i]);
            OnChanged(nameof(TabHint));
        }

        private void SetNation(int index)
        {
            _nation = index;
            for (int i = 0; i < Nations.Count; i++)
            {
                Nations[i].On = i == index;
                (Nations[i].Command as DelegateCommand)?.RaiseCanExecuteChanged();
            }
        }

        private bool InAskTab(RequestClass c, Tab tab) =>
            tab == Tab.Aircraft ? c.Aircraft : !c.Aircraft && (tab == Tab.Ground) == (_sim.Invasions.LiftOf(new Hull { UnitIni = c.Unit }) > 0);

        // ---- The catalogue: RequestList's classes ----

        private void RefreshAskCatalogue(CampaignState state)
        {
            if (_askCatalogueSignature.Begin().Add(_postId).Add((int)_tab).Add(_nation).Add(_unlockedOnly).Add((int)_sort).Add(_ascending).Add(_earned).Add(_shipsHash).Add(_ordersHash).Changed())
                BuildAskCatalogue(state);
        }

        private sealed class AskType
        {
            public string Key, Title;
            public int Classes, Open;
            public bool Expanded;
            public List<RequestClass> Rows;
            public string Opens;
        }

        private void BuildAskCatalogue(CampaignState state)
        {
            Built("catalogue");
            var limits = new ClassLimits.Tally(state, _sim.Catalog, _sideId);
            List<RequestClass> ships = _sim.Admiralty.RequestList(false), aircraft = _sim.Admiralty.RequestList(true);
            string nation = _nations[_nation];
            bool Shown(RequestClass c) => nation == null || c.Nation == nation;
            Tabs[(int)Tab.Ships].Count = $"{ships.Count(c => InAskTab(c, Tab.Ships) && Shown(c))}";
            Tabs[(int)Tab.Ground].Count = $"{ships.Count(c => InAskTab(c, Tab.Ground) && Shown(c))}";
            Tabs[(int)Tab.Aircraft].Count = $"{aircraft.Count(Shown)}";
            List<RequestClass> shown = (_tab == Tab.Aircraft ? aircraft : ships).Where(c => InAskTab(c, _tab) && Shown(c)).ToList();
            _tabTotal = shown.Count;
            _tabOpen = shown.Count(c => c.Open);
            var groups = new List<AskType>();
            foreach (IGrouping<string, RequestClass> type in shown.GroupBy(c => c.Entry != null && _types.TryGetValue(c.Entry, out string role) ? role : c.Role).OrderBy(g => UnitCategories.OrderOf(g.Key)))
            {
                string key = $"{_tab}|{type.Key}";
                int open = type.Count(c => c.Open);
                bool expanded = _expanded.TryGetValue(key, out bool chosen) ? chosen : open > 0;
                List<RequestClass> rows = type.Where(c => !_unlockedOnly || c.Open).ToList();
                if (rows.Count == 0)
                    continue;
                // Open first, then by the head sorted on (ties by name), as the theatre's.
                rows.Sort((a, b) =>
                {
                    int first = b.Open.CompareTo(a.Open);
                    if (first != 0)
                        return first;
                    int by = _sort switch
                    {
                        SortBy.Cost => a.Cost.CompareTo(b.Cost),
                        SortBy.Service => (a.Entry?.Limit != null ? limits.InServiceOf(a.Entry) : -1).CompareTo(b.Entry?.Limit != null ? limits.InServiceOf(b.Entry) : -1),
                        _ => 0,
                    };
                    if (!_ascending)
                        by = -by;
                    if (by == 0)
                        by = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) * (_sort == SortBy.Class && !_ascending ? -1 : 1);
                    return by;
                });
                // ((Item 17) None open: what opens the first (the points it needs, or the post that gets it).)
                RequestClass first = open > 0 ? null : type.OrderBy(c => c.Barred != null ? 1 : 0).ThenBy(c => c.NeedsPoints).ThenBy(c => c.Unit, StringComparer.Ordinal).First();
                string opens = first == null ? null : first.Barred ?? $"{first.NeedsRank} opens the first";
                groups.Add(new AskType { Key = key, Title = type.Key, Classes = type.Count(), Open = open, Expanded = expanded, Rows = rows, Opens = opens });
            }
            RowSync.Sync(Groups, groups, g => g.Key, t => t.Key, t => MakeAskGroup(t, limits), (g, t) => FillAskGroup(g, t, limits));
            NoClass = groups.Count > 0 ? "" : _unlockedOnly ? "No class open to you here yet." : "No class to ask for here.";
            List<RequestClass> visible = groups.SelectMany(g => g.Rows).ToList();
            _asked = visible.FirstOrDefault(c => c.Unit == _askUnit)
                     ?? groups.Select(g => g.Rows.Where(c => c.Open).OrderBy(c => c.Cost).FirstOrDefault()).FirstOrDefault(c => c != null) ?? visible.FirstOrDefault();
            if (_asked?.Unit != _askUnit)
                _askStamp++;
            _askUnit = _asked?.Unit;
            _selected = _asked == null ? null : _asked.Entry ?? StandIn(_asked);
            MarkSelected();
            foreach (string name in new[] { nameof(NoClass), nameof(NoClassVisibility) })
                OnChanged(name);
        }

        // A class with no catalogue entry (Hold the Gap's navies' stand-ins): one made up for the pane's lines, kept by unit.
        private CatalogueEntry StandIn(RequestClass c)
        {
            if (_standIns.TryGetValue(c.Unit, out CatalogueEntry entry))
                return entry;
            entry = new CatalogueEntry { unit = c.Unit, side = _sideId, nation = c.Nation };
            _types[entry] = c.Role;
            return _standIns[c.Unit] = entry;
        }

        private ShipyardGroup MakeAskGroup(AskType line, ClassLimits.Tally limits)
        {
            var group = new ShipyardGroup { Key = line.Key, Title = line.Title };
            group.ToggleCommand = Command("Open or close", () =>
            {
                _expanded[group.Key] = !group.Expanded;
                group.Expanded = !group.Expanded;
                MarkSelected();
            });
            FillAskGroup(group, line, limits);
            return group;
        }

        private void FillAskGroup(ShipyardGroup group, AskType line, ClassLimits.Tally limits)
        {
            group.Classes = line.Classes;
            group.Unlocked = line.Open;
            group.Opens = line.Opens;
            group.Expanded = line.Expanded;
            RowSync.Sync(group.Rows, line.Rows, r => r.Asked.Unit, c => c.Unit, c => AskRow(c, limits), (row, c) => FillAskRow(row, c, limits));
        }

        private ShipyardRow AskRow(RequestClass c, ClassLimits.Tally limits)
        {
            string unit = c.Unit;
            var row = new ShipyardRow
            {
                Asked = c,
                Entry = c.Entry,
                Profile = _pictures.Profile(c.Unit),
                Flag = _pictures.Flag(c.Nation),
                // ((1.0.5 fix, a game not in English) The code SHOWN is the game's own, in the player's language (TypeOf); ShipSpec.TypeAbbr
                // is the English one, for the rules. Here and in this panel's other placeholders.)
                Placeholder = c.Aircraft ? "AIR" : _pictures.TypeOf(c.Unit).Abbreviation,
                SelectCommand = Command("Select class", () => SelectAsked(unit)),
            };
            FillAskRow(row, c, limits);
            return row;
        }

        private void FillAskRow(ShipyardRow row, RequestClass c, ClassLimits.Tally limits)
        {
            row.Asked = c;
            row.Entry = c.Entry;
            var (abbreviation, type, _) = _pictures.TypeOf(c.Unit);
            string kind = string.IsNullOrEmpty(type) ? !string.IsNullOrEmpty(abbreviation) ? abbreviation : c.Role
                : c.Aircraft || string.IsNullOrEmpty(abbreviation) ? type : $"{type} ({abbreviation})";
            string service = c.Entry?.Limit is int limit ? $"{limits.InServiceOf(c.Entry)} / {limit}" : "";
            row.Name = c.Name;
            row.Type = kind;
            // ((1.0.1 package 5, item 17: every unit shows, even one the player cannot buy yet) A class his post never
            // asks for: greyed as one above his points, with its reason.)
            row.Lock = c.Open ? "" : c.Barred != null ? $" · {c.Barred}" : $" · needs {c.NeedsRank}";
            row.Cost = c.Aircraft ? $"{c.Cost / Math.Max(1, c.Count):N0} each" : $"{c.Cost:N0}";
            row.Days = $"{Admiralty.ApprovedHours} h";
            row.Service = service;
            row.ServiceFull = c.Entry != null && limits.Full(c.Entry);
            row.Tip = c.Open ? "Select it" : c.Barred != null ? $"{c.Barred}: not to be asked for at your post"
                : $"Opens at {c.NeedsRank} ({c.NeedsPoints:N0} promotion points), even if you decline the promotion; you have {_promo:N0}";
            row.Opacity = c.Open ? 1f : DimmedClass;
        }

        private void SelectAsked(string unit)
        {
            if (_askUnit == unit)
                return;
            _askUnit = unit;
            _askStamp++;
            HideRequestAnswer();
            Message = "";
            foreach (ShipyardGroup group in Groups)
                foreach (ShipyardRow row in group.Rows)
                    if (row.Asked.Unit == unit)
                        _asked = row.Asked;
            _selected = _asked.Entry ?? StandIn(_asked);
            MarkSelected();
            Refresh();
        }

        // ---- The detail pane ----

        private void RefreshAskDetail(CampaignState state)
        {
            if (_askDetailSignature.Begin().Add(_askStamp).Add(_picks).Add(_earned).Add(_shipsHash).Add(_ordersHash).Add(_basesHash).Add(_hour).Add(_postId).Add(_promo).Changed())
                BuildAskDetail(state);
        }

        private void BuildAskDetail(CampaignState state)
        {
            Built("detail");
            CatalogueEntry entry = _selected;
            RequestClass asked = _asked;
            DetailVisibility = asked != null ? Visibility.Visible : Visibility.Collapsed;
            DetailLines.Clear();
            Loadouts.Clear();
            LoadoutsVisibility = Visibility.Collapsed;
            ClearCustomLines();
            Counts.Clear();
            YardChoices.Clear();
            _yardChoicesKey = null;
            _yardChoiceIds.Clear();
            _selectedYardChoice = null;
            SquadronChoices.Clear();
            YardChoicesVisibility = SquadronChoicesVisibility = CountsVisibility = Visibility.Collapsed;
            if (asked == null)
            {
                _cost = 0;
                _unlocked = _full = _joins = false;
                ReferenceVisibility = Visibility.Collapsed;
                return;
            }
            Shipyards yards = _sim.Shipyards;
            var limits = new ClassLimits.Tally(state, _sim.Catalog, _sideId);
            int count = CountOf(entry);
            RequestClass now = _sim.Admiralty.RequestOf(asked, count);
            BaseDefinition port = _sim.Admiralty.RequestPort(asked.Aircraft);
            _cost = now.Cost;
            _unlocked = asked.Open;
            _full = asked.Entry != null && !asked.Aircraft && limits.Full(asked.Entry);
            _joins = port != null;
            DetailName = asked.Aircraft ? $"{count} × {asked.Name}" : asked.Name;
            DetailCost = $"{_cost:N0} pts";
            DetailType = TypeLine(entry);
            DetailProfile = _pictures.Profile(asked.Unit);
            DetailPlaceholder = asked.Aircraft ? "AIR" : _pictures.TypeOf(asked.Unit).Abbreviation;
            DetailFlag = _pictures.Flag(asked.Nation);
            ReferenceVisibility = _pictures.HasReference(asked.Unit) ? Visibility.Visible : Visibility.Collapsed;

            void Line(string label, string value, bool warn = false) => DetailLines.Add(new DetailLine { Label = label, Value = value, Warn = warn });
            if (asked.Barred != null)
                Line("NOT AT YOUR POST", asked.Barred, warn: true);
            else if (!asked.Open)
                Line("NOT YET", $"opens at {asked.NeedsRank} ({asked.NeedsPoints:N0} promotion points); you have {_promo:N0}", warn: true);
            string where = _sim.Admiralty.ArrivesAt(asked.Aircraft, port);
            Line("ARRIVES", where != null ? $"In {Admiralty.ApprovedHours} h at {where}" : "No port of ours is left to deliver her to", warn: where == null);
            if (asked.Entry?.Limit is int limit)
            {
                int ordered = limits.OrderedOf(asked.Entry);
                Line("IN SERVICE", _full ? $"All {limit} of her class are in service" + (ordered > 0 ? $", {ordered} on order" : "")
                        : $"{limits.InServiceOf(asked.Entry)} of {limit} allowed" + (ordered > 0 ? $", {ordered} on order" : "")
                          + ClassLimits.PoolClause(state.Definition, asked.Entry),
                    warn: _full);
            }
            var (troopTemplate, troops) = yards.TroopsOf(entry);
            if (troops > 0)
                Line("TROOPS", $"{troops} × {troopTemplate.name} (strength {troopTemplate.strength:0} each), aboard when commissioned; {troops * yards.BattalionCost(troopTemplate)} of the points");
            if (asked.Aircraft)
                AircraftLines(asked.Unit, Line);
            else
                ShipLines(entry, asked.Open, null, Line);
            if (asked.Aircraft)
                foreach (int n in Shipyards.AircraftCounts)
                {
                    int chosen = n;
                    Counts.Add(new SwitchChoice($"{n}", Command("Aircraft count", () =>
                    {
                        _counts[asked.Unit] = chosen;
                        Picked();
                    }), $"Ask for {n} at once", on: n == count));
                }
            CountsVisibility = asked.Aircraft ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- REQUEST ----

        private void RefreshAskOrder(CampaignState state)
        {
            if (_askOrderSignature.Begin().Add(_points).Add(_cost).Add(_unlocked).Add(_full).Add(_askStamp).Add(_request?.Id ?? 0).Add(_picks).Add(_earned).Changed())
                BuildAskOrder(state);
        }

        private void BuildAskOrder(CampaignState state)
        {
            Built("order");
            RequestClass asked = _asked;
            if (asked == null)
            {
                CanOrder = false;
                OrderText = "REQUEST";
                OrderTip = "Select a class to ask for";
                OrderPlain = false;
                return;
            }
            bool busy = _request != null, poor = _points < _cost, anyway = _unlocked && !busy && (_full || poor);
            CanOrder = _unlocked && !busy;
            OrderText = asked.Barred != null ? asked.Barred.ToUpperInvariant()
                : !_unlocked ? $"NEEDS {(asked.NeedsRank ?? "").ToUpperInvariant()}"
                : _full ? $"ALL {asked.Entry.Limit} IN SERVICE"
                : busy ? "ONE REQUEST AT A TIME"
                : poor ? $"NOT ENOUGH POINTS ({_cost:N0} needed)"
                : $"REQUEST · {_cost:N0} pts";
            string superior = Career.SuperiorName(state);
            OrderTip = busy ? _sim.Admiralty.RequestRefused() : anyway ? $"Asked of {superior}: he answers at once, and may offer you another class" : $"Asked of {superior}: he answers at once";
            OrderPlain = anyway;
        }

        private void AskSelected()
        {
            if (_asked == null)
                return;
            RequestClass asked = _sim.Admiralty.RequestOf(_asked, CountOf(_selected));
            Answered(_sim.Admiralty.Ask(asked), asked);
            Refresh();
        }

        private void AcceptOffer()
        {
            RequestResult offered = _offer;
            if (offered?.Offer == null)
                return;
            _askUnit = offered.Offer.Unit;
            _askStamp++;
            _askCatalogueSignature.Reset();
            Answered(_sim.Admiralty.AcceptOffer(offered), offered.Offer);
            Refresh();
        }

        // A rule's refusal (no superior's words) under the pane; else his answer on the card.
        private void Answered(RequestResult result, RequestClass asked)
        {
            Message = "";
            if (result.Refused != null)
            {
                HideRequestAnswer();
                Message = result.Refused;
                return;
            }
            ShowRequestAnswer(result, asked);
        }

        private void HideRequestAnswer()
        {
            _offer = null;
            OfferVisibility = Visibility.Collapsed;
            if (_answer != null)
                _answer.Visibility = Visibility.Collapsed;
        }

        // His answer in the card, G5's (AdmiraltyViewModel.ShowAnswer): the person above his post, else a staff with its flag; the verdict; his words as
        // a naval message.
        private void ShowRequestAnswer(RequestResult result, RequestClass asked)
        {
            CampaignState state = _sim.State;
            PlanAnswer a = SuperiorAnswer;
            CommandNode node = Career.SuperiorNode(state);
            CommanderPerson person = Commanders.PersonOf(state, node);
            string post = AdmiraltyViewModel.SuperiorPost(state);
            a.Head = $"{post.ToUpperInvariant()}'S ANSWER";
            (a.Verdict, a.VerdictBrush) = result.Answer switch
            {
                RequestAnswer.Approved => ("APPROVED", AdmiraltyViewModel.Good),
                RequestAnswer.Delayed => ("DELAYED", AdmiraltyViewModel.Strained),
                RequestAnswer.CounterOffer => ("COUNTER-OFFER", Sand),
                _ => ("NOT APPROVED", AdmiraltyViewModel.WarnText),
            };
            a.When = $"at once, {TimeText.Clock(state.Now)}";
            if (person != null)
            {
                a.Picture.Show(state, person, _portraits);
                a.PictureVisibility = Visibility.Visible;
                a.FlagVisibility = Visibility.Collapsed;
                a.Name = Commanders.Title(state, person);
                a.Post = node.Commander + (node.Level == CommandLevel.Sector ? " sector" : "");
                string trait = Admiralty.TemperTrait(person);
                a.Trait = trait == null ? "" : CommanderView.Line(Commanders.Book(state), trait).Name;
                a.TraitBrush = trait == "cautious" || trait == "hesitant" ? CarefulTrait : trait == "caustic" ? AdmiraltyViewModel.Strained : BoldTrait;
                a.TraitVisibility = trait == null ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                string nation = state.Definition.Side(state.PlayerSideId)?.nations.FirstOrDefault();
                a.Flag = nation == null ? null : _pictures.Flag(nation);
                a.FlagVisibility = a.Flag != null ? Visibility.Visible : Visibility.Collapsed;
                a.Picture.Show(state, null, _portraits);
                a.PictureVisibility = a.Flag != null ? Visibility.Collapsed : Visibility.Visible;
                a.Name = Career.SuperiorName(state) ?? post;
                a.Post = "The fleet's headquarters";
                a.Trait = "";
                a.TraitVisibility = Visibility.Collapsed;
            }
            (string From, string To)? heading = Career.OrderHeading(state);
            a.Priority = $"P {state.Now.ToString("ddHHmm", CultureInfo.InvariantCulture)}Z {state.Now.ToString("MMM yy", CultureInfo.InvariantCulture).ToUpperInvariant()}";
            a.From = (heading?.From ?? post).ToUpperInvariant();
            a.To = (heading?.To ?? "").ToUpperInvariant();
            a.Subject = asked.Aircraft ? $"YOUR REQUEST FOR {asked.Count} {Bare(asked.Name)}" : $"YOUR REQUEST FOR {("AEIOU".IndexOf(Bare(asked.Name).FirstOrDefault()) >= 0 ? "AN" : "A")} {Bare(asked.Name)}";
            a.Lines = AdmiraltyViewModel.Sentences(result.Reply);
            a.Visibility = Visibility.Visible;
            _offer = result.Answer == RequestAnswer.CounterOffer ? result : null;
            OfferVisibility = _offer != null ? Visibility.Visible : Visibility.Collapsed;
            if (_offer != null)
            {
                AcceptText = $"ACCEPT THE {Bare(_offer.Offer.Name)} · {_offer.Offer.Cost:N0} pts";
                AcceptTip = $"Take the {_offer.Offer.Name}: paid from your points, it arrives like any other grant";
            }
        }

        // A class as a message names it: "KNOX" ("Knox class", "Adams-class (Mk-13)": "ADAMS (MK-13)").
        private static string Bare(string name) => (name ?? "").Replace("-class", "").Replace(" class", "").ToUpperInvariant();

        // ---- The header ----

        private void RefreshAskHeader(CampaignState state)
        {
            int due = _request?.Due is DateTime when ? ShipyardList.InKey(ShipyardList.MinutesTo(state.Now, when)) : -1;
            if (_askHeaderSignature.Begin().Add(_points).Add(_cost).Add(_request?.Id ?? 0).Add(due).Add(_tabOpen).Add(_tabTotal).Add(_earned).Add(_hour).Add(_postId).Add(_promo).Changed())
                BuildAskHeader(state);
        }

        private void BuildAskHeader(CampaignState state)
        {
            Built("header");
            Header.Context = $"New ships and aircraft · asked of {Career.SuperiorName(state)}, who answers at once; granted, they arrive in {Admiralty.ApprovedHours} or {Admiralty.DelayedHours} hours";
            int income = _sim.Economy.IncomePerDay(_sideId);
            string a = $"· +{income} a day";
            if (_request != null)
            {
                Header[0].Fill("After the request", ShipyardList.Points(_points), $"of {_points + _request.Cost:N0} {a}", tip: "The points left now that it is granted: what your superior grants is paid as he grants it");
                string name = RequestName(_request);
                string left = _request.Due is DateTime due ? ShipyardList.In(ShipyardList.MinutesTo(state.Now, due)) : "";
                Header[1].Fill("Asked for", "1", $"{name} {left}", tip: $"{name}, at {state.Base(_request.YardId)?.name}");
            }
            else
            {
                int after = _points - _cost;
                Header[0].Fill("After this request", ShipyardList.Points(after), $"of {_points:N0} {a}", warn: after < 0,
                               tip: after < 0 ? $"{_cost:N0} points needed, {_points:N0} in hand" : $"{_points:N0} points in hand, less {_cost:N0} for {DetailName}");
                Header[1].Fill("Asked for", "0", "none under way", tip: "One request at a time: what you ask for and are granted shows here until she arrives");
            }
            int[] needs = Awards.PromotionPoints;
            int next = Math.Min(_earned + 1, needs.Length - 1);
            Header[2].Fill("Open to you", $"{_tabOpen} of {_tabTotal}", _earned >= needs.Length - 1 ? "everything your record can open" : $"more at {Promotions.Threshold(_sim.State, next):N0} promotion pts",
                           tip: "The classes this tab lists that your promotion points have earned, even if you declined the promotion; carriers and battleships are not asked for");
        }

        // ---- The requests ----

        private void RefreshAskRequests(CampaignState state)
        {
            if (_buildingSignature.Begin().Add(_ordersHash).Add(_minute).Add(_request?.Id ?? 0).Changed())
                BuildAskRequests(state);
        }

        private void BuildAskRequests(CampaignState state)
        {
            Built("requisitions");
            var open = new List<BuildOrder>(1);
            foreach (BuildOrder order in state.BuildOrders)
                if (order.Requested && order.SideId == _sideId)
                    open.Add(order);
            RowSync.Sync(Building, open, r => r.OrderId, o => o.Id, RequestRow, FillRequest);
            NothingVisibility = Building.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private BuildRow RequestRow(BuildOrder order)
        {
            var row = new BuildRow
            {
                OrderId = order.Id,
                Name = RequestName(order),
                Profile = _pictures.Profile(order.UnitIni),
                Placeholder = order.Aircraft ? "AIR" : _pictures.TypeOf(order.UnitIni).Abbreviation,
                CancelVisibility = Visibility.Collapsed,
            };
            FillRequest(row, order);
            return row;
        }

        private void FillRequest(BuildRow row, BuildOrder order)
        {
            DateTime now = _sim.State.Now;
            string at = _sim.State.Base(order.YardId)?.name;
            row.Status = order.Due is DateTime due ? $"due {ShipyardList.In(ShipyardList.MinutesTo(now, due))}" + (at != null ? $" at {at}" : "") : "";
            row.Done = order.Started is DateTime started && order.Days > 0 ? Math.Max(0, Math.Min(1, (now - started).TotalDays / order.Days)) : 0;
            row.CancelVisibility = Visibility.Collapsed;
        }

        // "USS Knox" (the name she will take), "4 × F-4E Phantom II": asked once for each request.
        private string RequestName(BuildOrder order)
        {
            if (_requestName != null && _requestNameOf == order.Id)
                return _requestName;
            string name = _sim.Shipyards.Describe(order);
            if (!order.Aircraft)
            {
                var next = new Hull { UnitIni = order.UnitIni };
                Shipyards.NameHull(_sim.State, _sim.Catalog, next, _sideId, preview: true);
                if (!string.IsNullOrEmpty(next.Name))
                    name = Hull.ShortName(next.Name);
            }
            _requestNameOf = order.Id;
            return _requestName = name;
        }

        private int _requestNameOf;
    }
}
