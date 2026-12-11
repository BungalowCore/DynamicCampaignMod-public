using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G4) The Admiralty in Career. Its orders come to the player's post as his direct
    // superior's (Career.SuperiorName: his sector's commander, a sector's fleet commander, a fleet's headquarters, the theatre's naval command),
    // by his post's level, not his rank:
    // - a task force or an air base: orders on their own, one at a time (OrderRoom), issued under way: no refusing (MayRefuse), his briefing
    //   only acknowledges;
    // - a task group: orders on their own, MaxIntelOrders at a time, each his to accept or decline;
    // - a sector: the same, and the counter to a landing on a base of his command (TakesCounters);
    // - a fleet or the theatre: the same, and the operations board, 1 operation at once as Vice Admiral, 2 as Admiral, 3 as Fleet Admiral
    //   (OperationsAtOnce).
    // An order comes only when a group of his command can be there in time (Fits: the operations' Reach on his groups; an air base's squadrons
    // by their range), and every one stops the fast-forward. It pays promotion points, never renown (CareerPoints, a service-log line read by
    // Promotions.Points): done +10 an order, +25 an operation; failed -10, -25; refused (declined, or left to lapse: a board as one) -2, -5;
    // withdrawn nothing. The side's points are paid as before. Only his command's groups, flights and battles count towards it (OnBattle,
    // Hold, Escort, CoverLanes, OnLaneAttack, OnLaneTrafficSunk), and one decided by its result alone (a convoy in, a base held or taken) is done
    // only when a group of his took part (TookPart, Complete). The war plan is the theatre post's; below it an objective come due brings an
    // order serving it (WarPlanSupport). A relief or a reassignment withdraws his orders at no cost, a promotion keeps them (CareerPostChanged).
    // Theatre Commander: none of this.
    internal sealed partial class Admiralty
    {
        // (A refusal costs 2 and 5 points.)
        public const int OrderPoints = 10, OperationPoints = 25, OrderRefusedPoints = 2, OperationRefusedPoints = 5;
        // A group of his within this of an order's area (or its own radius, when wider) has taken part in it.
        public const double TookPartNm = 30;
        // The hours a capture gives (Invasions.CaptureOffer's 10 days), for HisLanding before the order is written.
        public const double CaptureHours = 240;

        // --- The rules by post (static, for the panels and tests) --------------------------------------------------------------------

        // The level a post takes orders at: an air base's as a task force's.
        public static CommandLevel OrdersLevel(CommandNode post) => post == null || post.Level == CommandLevel.Base ? CommandLevel.TaskForce : post.Level;

        // Orders on their own a post may have at once, the urgent among them: one for a task force or an air base, MaxIntelOrders above.
        public static int OrderRoom(CommandNode post) => OrdersLevel(post) == CommandLevel.TaskForce ? 1 : MaxIntelOrders;

        // Whether a post may refuse an order: from a task group up.
        public static bool MayRefuse(CommandNode post) => OrdersLevel(post) != CommandLevel.TaskForce;

        // The counter to a landing: from a sector up, for a base of his command.
        public static bool TakesCounters(CommandNode post) => OrdersLevel(post) is CommandLevel.Sector or CommandLevel.Fleet or CommandLevel.Theatre;

        // Operations of the board under way at once: a fleet's or the theatre's, 1 as Vice Admiral (rank 3), 2 as Admiral, 3 as Fleet Admiral;
        // none below a fleet.
        public static int OperationsAtOnce(CommandNode post, int rank) =>
            OrdersLevel(post) is CommandLevel.Fleet or CommandLevel.Theatre ? Math.Max(1, Math.Min(3, rank - 2)) : 0;

        // What an order or an operation brings or costs him, for its briefing's ADMINISTRATION (OrderBriefing); the refusal's cost only while
        // `offered` and his post may refuse (a board's: once for the whole board).
        // (`counter`: the counter to a landing, refused on its own, not as a board.)
        public static string CareerTerms(CampaignState state, bool operation, bool offered, bool counter = false)
        {
            int done = operation ? OperationPoints : OrderPoints;
            string terms = $"Carried out: +{done} promotion points. Failed: -{done}.";
            if (!offered || !(Career.PlayerNode(state) is CommandNode post) || !MayRefuse(post))
                return terms;
            return !operation ? $"{terms} Declined or left to lapse ({OfferHours:0} h): -{OrderRefusedPoints}."
                : counter ? $"{terms} Declined or left to lapse ({OfferHours:0} h): -{OperationRefusedPoints}."
                : $"{terms} Refused (every operation offered declined, or left to lapse, {OfferHours:0} h): -{OperationRefusedPoints}, once.";
        }

        // --- Each step ----------------------------------------------------------------------------------------------------------------

        private bool InCareer => Career.On(_state);

        // An order of the player's side in Career.
        private bool CareerOrder(string sideId) => InCareer && _state.IsPlayerSide(sideId);

        // His post in Career (null: Theatre Commander, or none: he waits for one).
        private CommandNode CareerPost => Career.PlayerNode(_state);

        // His command's groups at sea or in port (convoys apart).
        private IEnumerable<TaskForce> Mine(string sideId) =>
            _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(_state, t));

        // A group that counts towards an order of `sideId`'s: any of his side's in Theatre Commander, his command's in Career.
        private bool Counts(string sideId, Mover mover) => mover != null && mover.SideId == sideId && (!CareerOrder(sideId) || Career.Commands(_state, mover));

        // A battle his command fought in (any battle in Theatre Commander).
        private bool HisBattle(string sideId, BattlePlan plan) => !CareerOrder(sideId) || plan.Units.Any(u => u.SideId == sideId && Awards.His(_state, u));

        // Room for another order on its own in Career: fewer standing than his post's room, the urgent counted (the war plan's apart). Always
        // outside Career.
        // ((No two orders at the same time, 4,000 nm apart, for one task force) A post with room for one (a task force's, an air base's)
        // has a cable tap in that room too: no order while a tap is open, no tap offered over an order (OfferCableTap).
        private bool CareerRoom(IEnumerable<AdmiraltyOrder> standing) =>
            !InCareer || CareerPost is CommandNode post && standing.Count(o => o.WarPlan == 0) + (OrderRoom(post) == 1 && TapsOpen.Any() ? 1 : 0) < OrderRoom(post);

        // ((No orders 800 or 2,000 nm away, out of the sector and the fleet) Where a Career post is sent: the theatre's anywhere; a
        // fleet's inside its fleet's area (its sectors); a sector's inside it; below (a task group, a task force, an air base) inside its own
        // sector ((1.0.1) within SectorNearNm, 500 nm, of a group of his there), or within NearNm of a group of his (an air base: of his field)
        // wherever it has sailed, and never outside his fleet's area. On
        // top of Fits' "can be there in time", which at the map's speed reaches most of the theatre in an order's days. Always true outside
        // Career, for another side, with no sectors baked, and for a start's first order (written for that start in campaign.json: FirstOrder).
        // ((1.0.1) A place in no sector, for every post below the theatre: within NearNm of a group of his only (NearHis). Every order path goes
        // through Fits or InHisArea: the board, handed and held phases, lanes, strikes, sites, air support, SEALs, the cable tap; the first order
        // and a rescue are exempt by design; operations he plans himself are his.)
        // ((Rescue exempt, as saving lives is a priority) A rescue is no part of it: a crew in the water
        // is asked of whoever of his command can be there in time (RescueReach), in his area or not (Fits).
        public const double NearNm = 300;
        private bool _writtenForStart;
        // (As Commanders.DrawTraits: off for the tests written before the rule, whose orders lie where their worlds put the enemy, set by the
        // test runners; its own tests turn it on.)
        internal static bool AreaRule = true;

        internal bool InHisArea(string sideId, GeoPoint at)
        {
            // (An order with no place of its own (0, 0: never set) has no area to be outside of.)
            if (!AreaRule || !CareerOrder(sideId) || _writtenForStart || at.Lat == 0 && at.Lon == 0)
                return true;
            CommandTree tree = _state.Command;
            if (!(CareerPost is CommandNode post) || tree == null || post.Level == CommandLevel.Theatre || _state.Sectors == null)
                return true;
            // ((1.0.1, a player: "Hunt the submarine 757 nm from Port Moresby", 2,200 nm from his command) A place in no sector (open ocean
            // beyond the baked sectors) was anywhere: for every post below the theatre it is his only within NearNm of a group of his (an air
            // base's: of its field), the hard limit.)
            if (!(tree.SectorAt(_state, at) is CommandNode sector))
                return NearHis(sideId, post, at);
            if (post.Level == CommandLevel.Fleet)
                return tree.FleetOf(sector)?.Id == post.Id;
            if (post.Level == CommandLevel.Sector)
                return sector.Id == post.Id;
            if (tree.FleetOf(post) is CommandNode fleet && tree.FleetOf(sector)?.Id != fleet.Id)
                return false;
            // ((1.0.1) Below a sector (a task group, a task force, an air base) his own sector too only within SectorNearNm of
            // a group of his (of the field); outside it, as before, within NearNm in his fleet's area: an order can be slightly outside the
            // sector, or it would feel like a prison.)
            if (tree.SectorOf(post)?.Id == sector.Id)
                return NearHis(sideId, post, at, SectorNearNm);
            return NearHis(sideId, post, at);
        }

        public const double SectorNearNm = 500;

        // Within `nm` (NearNm) of a group of his (an air base's post: of its field).
        private bool NearHis(string sideId, CommandNode post, GeoPoint at, double nm = NearNm) =>
            post.Level == CommandLevel.Base
                ? _state.Base(post.BaseId) is BaseDefinition field && GeoPoint.DistanceNm(_state.Position(field), at) <= nm
                : Mine(sideId).Any(t => GeoPoint.DistanceNm(t.Position, at) <= nm);

        // The post his orders were given for: a promotion (a higher rank) keeps those offered and under way; a relief, a
        // reassignment, or a post lost while he waits for one, withdraws them all at no cost. Returns his post.
        private CommandNode CareerPostChanged()
        {
            CommandNode post = CareerPost;
            CareerState career = _state.CareerProgress;
            if (career == null)
                return post;
            int id = post?.Id ?? 0;
            if (id == career.OrdersPostId)
            {
                // (A promotion on the same post (the rank alone; Admiral to Fleet Admiral) is a promotion all the same: a later
                // reassignment at that rank withdraws.)
                career.OrdersRank = career.Rank;
                return post;
            }
            bool keep = career.OrdersPostId == 0 || id != 0 && career.Rank > career.OrdersRank;
            career.OrdersPostId = id;
            career.OrdersRank = career.Rank;
            if (keep)
                return post;
            const string Why = "Your command changed: the order is withdrawn, nothing earned or lost.";
            _postChanged = true;
            try
            {
                foreach (AdmiraltyOrder order in Ours.Where(o => o.OperationId == 0 && Open(o.Status)).ToList())
                    End(order, OrderStatus.Cancelled, why: Why);
                foreach (AdmiraltyOperation operation in OurOperations.Where(o => Open(o.Status)).ToList())
                {
                    if (operation.Status == OrderStatus.Active)
                        foreach (AdmiraltyOrder phase in PhasesOf(operation).Where(p => p.Status == OrderStatus.Active))
                            phase.Status = OrderStatus.Cancelled;
                    EndOperation(operation, OrderStatus.Cancelled, Why);
                }
            }
            finally
            {
                _postChanged = false;
            }
            return post;
        }

        // While CareerPostChanged withdraws his orders: their messages say why (End, EndOperation).
        private bool _postChanged;

        // A group of his in an order's area (TookPartNm, or its radius when wider): he has taken part in it. (Offered and pending
        // ones too: an operation's capture taken early, a war-plan order still on offer, are done with his part in them.)
        private void CareerTookPart()
        {
            foreach (AdmiraltyOrder order in Ours.Where(o => (Open(o.Status) || o.Status == OrderStatus.Pending) && !o.TookPart && CareerOrder(o.SideId)))
            {
                GeoPoint at = order.Kind == OrderKind.CoverConvoy && _state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) is TaskForce convoy ? convoy.Position : order.Area;
                double nm = Math.Max(TookPartNm, order.Kind == OrderKind.CoverConvoy ? EscortNm : order.AreaNm);
                if (Mine(order.SideId).Any(t => t.AtSea && GeoPoint.DistanceNm(t.Position, at) <= nm))
                    order.TookPart = true;
            }
        }

        // (A base taken: a capture order of his is his part when a group of his is there (at sea or now in its port), whenever the
        // watch last looked.)
        private void CareerPartAt(AdmiraltyOrder order, BaseDefinition b)
        {
            if (!CareerOrder(order.SideId) || order.TookPart)
                return;
            GeoPoint at = _state.Position(b);
            double nm = Math.Max(TookPartNm, order.AreaNm);
            if (Mine(order.SideId).Any(t => t.PortId == b.id || GeoPoint.DistanceNm(t.Position, at) <= nm))
                order.TookPart = true;
        }

        // An order decided by its result alone: a convoy covered in, a base held against a landing, a base taken. In Career it is done only when
        // a group of his took part (TookPart); the others count only his units' work towards their progress.
        private static bool ResultOnly(AdmiraltyOrder order) =>
            order.Kind == OrderKind.CoverConvoy || order.Kind == OrderKind.DefendBase && order.TargetId != 0 || order.Kind == OrderKind.CapturePort;

        // Promotion points for an order, as a line of his service log (Promotions.Points sums them with his awards').
        private void CareerPoints(int points, string text)
        {
            if (points != 0)
                _state.Service?.Events.Add(new ServiceEvent { At = _state.Now, Kind = "order", Text = text, Points = points });
        }

        // What `order` (on its own) brings or costs him as it ends this way: done or failed +/-OrderPoints, declined or lapsed unanswered
        // (not moot) -OrderRefusedPoints, else nothing; paid and logged. 0 outside Career, or for a phase (its operation pays: EndOperation).
        private int CareerEnded(AdmiraltyOrder order, OrderStatus status, bool moot)
        {
            if (!CareerOrder(order.SideId) || order.OperationId != 0)
                return 0;
            // ((Rework G11, CSAR) A rescue only ever pays: +OrderPoints if saved, no penalty if not.)
            if (StandsApart(order) && status != OrderStatus.Completed)
                return 0;
            // ((Rework G8, open point 3 (a)) A SEAL insertion carried out in part (the boat lost): no pay, and promotion points are Career's pay.)
            if (order.Kind == OrderKind.SealInsertion && order.SealPart && status == OrderStatus.Completed && !SealPartPaysCareer)
                return 0;
            int points = status switch
            {
                OrderStatus.Completed => OrderPoints,
                OrderStatus.Failed => -OrderPoints,
                OrderStatus.Declined => -OrderRefusedPoints,
                OrderStatus.Lapsed when !moot => -OrderRefusedPoints,
                _ => 0,
            };
            CareerPoints(points, $"{(points > 0 ? "Order carried out" : status == OrderStatus.Failed ? "Order failed" : "Order refused")}: {order.Title}");
            return points;
        }

        // The same for an operation: done or failed +/-OperationPoints, lapsed unanswered (not moot; a board's first, the rest of the board
        // quiet) -OperationRefusedPoints. (Declined: Decline, once the whole board is refused.)
        private int CareerEnded(AdmiraltyOperation operation, OrderStatus status, bool moot, bool quiet)
        {
            if (!CareerOrder(operation.SideId))
                return 0;
            // ((Rework G11, Ivy Bells) A planned cable tap is the order's +10, and costs nothing.)
            if (operation.Template == OperationTemplate.CableTap)
            {
                int tap = status == OrderStatus.Completed ? OrderPoints : 0;
                CareerPoints(tap, $"Order carried out: {operation.Summary.TrimEnd('.')}");
                return tap;
            }
            // ((Rework G8, open point 3 (a)) A planned insertion carried out in part: no pay, as the order on its own.)
            if (status == OrderStatus.Completed && SealPartOf(operation) && !SealPartPaysCareer)
                return 0;
            int points = status switch
            {
                OrderStatus.Completed => OperationPoints,
                OrderStatus.Failed => -OperationPoints,
                OrderStatus.Lapsed when !moot && !quiet => -OperationRefusedPoints,
                _ => 0,
            };
            CareerPoints(points, $"Operation {operation.Name} {(points > 0 ? "accomplished" : status == OrderStatus.Failed ? "failed" : "refused")}");
            return points;
        }

        // The message an offer comes with: in Career his superior's words, a fast-forward stop always (in Career every offer stops
        // the fast-forward); else the Admiralty's, as before.
        private SideMessage Offered(string sideId, string admiralty, string career)
        {
            if (!CareerOrder(sideId))
                return _state.Tell(sideId, admiralty, MessageKind.Admiralty);
            return _state.Tell(sideId, career, MessageKind.Admiralty).Stops(FastForwardStop.Career);
        }

        // --- Fits: his command can carry it out ------------------------------------------------------------------------------------

        // Whether his command can carry `order` out in time (in Theatre Commander his side's groups; always for another side): enough of his groups reaching its area within its time, as
        // the operations' Reach (an area to hold: HoldWarships of his warships there with its hours left; a convoy to cover: a warship group of
        // his; a lane to cover: a warship group of his, or patrol aircraft; anything else, any group of his), else (an air base's post) one of
        // his squadrons whose aircraft reach it (half their cruise range): patrol aircraft for a submarine or a lane, any for an enemy group or a
        // landing; never an area to hold or a convoy.
        internal bool Fits(AdmiraltyOrder order)
        {
            // (In Career, only inside his area: InHisArea. Never a rescue's rule (saving lives is a priority): that
            // one goes by who can be there in time alone, below.)
            if (order.Kind != OrderKind.Rescue && !InHisArea(order.SideId, order.Area))
                return false;
            // ((Rework G7) A strike, in Theatre Commander too: what can really deliver it, CanStrike.)
            // ((Rework G10) Air support the same: squadrons with the front in reach.)
            if (order.Kind == OrderKind.LandStrike || order.IsAirSupport)
                return StrikeReachOf(order).Any;
            // ((Rework G11, CSAR) A rescue, in Theatre Commander too: something that can get there in time and stay.)
            if (order.Kind == OrderKind.Rescue)
                return RescueReach(order).Count > 0;
            // ((Rework G11, Ivy Bells) A submarine that can get there and hold: no boat, no order.)
            if (order.Kind == OrderKind.CableTap)
                return TapReach(order).Count > 0;
            // ((Rework G8) A group of submarines alone that can get there in time: no boat, no order.)
            if (order.Kind == OrderKind.SealInsertion)
                return SealReach(order).Count > 0;
            // ((Review COMMAND-12) The same reach test in Theatre Commander for the player's side: a lone order only when something of
            // his side can be there in time, as an operation. Other sides' orders as before.)
            if (!_state.IsPlayerSide(order.SideId))
                return true;
            if (InCareer && CareerPost == null)
                return false;
            bool hold = HoldsArea(order), escort = order.Kind == OrderKind.CoverConvoy, lane = order.Kind == OrderKind.CoverLane;
            double hours = Math.Max(1, order.DurationHours - (hold || lane ? order.Required : escort ? CoverSlackHours + EscortNeededHours : 0));
            // ((Review COMMAND-6) A post that can't refuse (a task force's) is not given what only a group low on fuel (under
            // LowFuel) or in port under repair could reach: those groups are left out.)
            bool fitOnly = InCareer && !MayRefuse(CareerPost);
            bool Fit(TaskForce t) => !fitOnly || Logistics.FuelLevel(t) >= LowFuel && (t.AtSea || t.Ships.All(s => s.Damage <= 0));
            // (A group already inside the area is in reach whatever its speed: in port, or stopped there. And whatever its state: it has
            // no trip to make, so the defence of the port a Captain lies in under repair is still his.)
            List<TaskForce> inReach = Mine(order.SideId).Where(t => GeoPoint.DistanceNm(t.Position, order.Area) <= order.AreaNm || Fit(t) && Arrives(t, order.Area, hours)).ToList();
            // ((Rework G4b) A start's first-order hold counts any ship of his: HoldShips.)
            int ships = lane ? inReach.Count(t => Lanes != null && Lanes.Warship(t))
                : hold && order.HoldShips > 0 ? inReach.Sum(t => t.Ships.Count)
                // ((1.0.1 aswOrder, players: "an ASW order with no ASW ships") A submarine to hunt: only ships that can hunt one, SubHunter.)
                : order.Kind == OrderKind.HuntSubmarine ? inReach.Sum(t => t.Ships.Count(SubHunter))
                : inReach.Sum(t => t.Ships.Count(s => !(hold || escort) || HoldingWarship(s) && (order.Kind != OrderKind.ClearRoute || Asw(s))));
            if (ships >= (hold ? HoldNeeded(order) : 1))
                return true;
            bool patrol = lane || order.Kind == OrderKind.HuntSubmarine;
            bool byAir = patrol || order.Kind == OrderKind.Intercept || order.Kind == OrderKind.DefendBase && order.TargetId != 0;
            return byAir && _state.Squadrons.Any(q => q.SideId == order.SideId && q.AirliftOf == null && Career.CommandsSquadron(_state, q) && AirReaches(q, order.Area, patrol, strike: !patrol));
        }

        // ((1.0.1 aswOrder) A ship that can hunt a submarine: an anti-submarine ship (Asw, or as a sector picks its hunters, Commander.AswShip in
        // AI/CommanderGroups), an attack submarine (TapBoat: not a missile boat), or one with an anti-submarine helicopter aboard.)
        private bool SubHunter(Hull ship) =>
            Asw(ship) || AI.Commander.AswShip(_catalog, ship) || TapBoat(_catalog, ship)
            || _catalog.Ship(ship.UnitIni) is ShipSpec spec
            && CarrierWings.Aboard(spec, ship).Any(g => g.Count > 0 && _catalog.Aircraft(g.Aircraft) is AircraftSpec a && a.Helicopter && a.HasRole("ASW"));

        // A squadron with aircraft reaching `to` from its base (half their cruise range): patrol aircraft when `patrol`; (aircraft
        // that can hit ships when `strike`, an enemy group or a landing to sink: their best anti-surface rating above 0).
        private bool AirReaches(Squadron squadron, GeoPoint to, bool patrol, bool strike = false)
        {
            if (!(_state.Base(squadron.BaseId) is BaseDefinition b))
                return false;
            double nm = GeoPoint.DistanceNm(_state.Position(b), to);
            // (The range first, the cheap test; the rating once a type: _hitsShips.)
            return squadron.Airframes.Any(a => RangeOf(a.UnitIni) / 2 >= nm && (!patrol || Lanes != null && Lanes.PatrolAircraft(_catalog, a.UnitIni))
                                               && (!strike || HitsShips(a.UnitIni)));
        }

        private readonly Dictionary<string, bool> _hitsShips = new Dictionary<string, bool>();

        private bool HitsShips(string unitIni)
        {
            if (unitIni == null)
                return false;
            if (_hitsShips.TryGetValue(unitIni, out bool known))
                return known;
            bool hits;
            try
            {
                hits = _catalog?.Aircraft(unitIni) is AircraftSpec spec && Ratings.BestAircraft(_catalog, spec).Asuw > 0;
            }
            catch (Exception)
            {
                hits = false;
            }
            return _hitsShips[unitIni] = hits;
        }

        private double RangeOf(string unitIni)
        {
            try
            {
                return _catalog?.Aircraft(unitIni)?.CruiseRangeNm ?? 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // --- The war plan below the theatre post ---------------------------------------------------------------------------------

        // (The war plan belongs to the theatre commander, so a captain does not interact with it unless it is part of an
        // order that came from above to fulfil the war plan objective.) Below the theatre post, each of the player's side's entries come due (as
        // WarPlan reads them: its hours passed, or the entry before fallen; its base still the enemy's) brings, once, an order serving its
        // objective, when his command can carry one out: a fleet's, the Amphibious operation on it (WarPlanOperation, with the board's room);
        // else the port blockaded (BlockadePhase), else a raid on the lanes into it, as orders on their own with his room. None fits yet: it is
        // looked at again. Taking the objective itself is the theatre's (its AI commander: package G9).
        private void WarPlanSupport(CommandNode post)
        {
            var plan = _state.Definition.warPlan;
            if (plan == null || plan.Count == 0)
                return;
            string player = _state.PlayerSideId;
            for (int i = 0; i < plan.Count; i++)
            {
                WarPlanEntry entry = plan[i];
                if (entry.side != player || _state.WarPlanSupported.Contains(entry.Key))
                    continue;
                int before = i - 1;
                while (before >= 0 && plan[before].side != player)
                    before--;
                bool fell = before >= 0 && _state.WarPlanSupported.Contains(plan[before].Key) && _state.OwnerOf(plan[before].target) == player;
                if (_state.Now < _state.Definition.start.AddHours(entry.hours) && !fell)
                    continue;
                BaseDefinition target = _state.Base(entry.target);
                if (target == null || _state.OwnerOf(target.id) == player || _state.OwnerOf(target.id) == null)
                {
                    _state.WarPlanSupported.Add(entry.Key);
                    continue;
                }
                // ((Rework G7) A strike order on it holds nothing back: it serves the same objective.)
                if (Ours.Any(o => o.Kind != OrderKind.LandStrike && (Open(o.Status) || o.Status == OrderStatus.Pending) && o.BaseId == target.id))
                    continue;
                string objective = string.IsNullOrWhiteSpace(entry.name) ? target.name : $"{entry.name.Trim()} ({target.name})";
                string why = $"The war plan's next objective is {objective}. ";
                // (A fleet waits for room on its board (none on offer, an operation slot free) rather than taking the single order for
                // good; the single order only when no landing of his can be planned.)
                if (OrdersLevel(post) is CommandLevel.Fleet)
                {
                    if (Board.Any() || OurOperations.Count(o => o.Status == OrderStatus.Active && o.Template != OperationTemplate.CounterLanding && !o.Planned)
                        >= OperationsAtOnce(post, _state.CareerProgress?.Rank ?? 0))
                        continue;
                    // ((Rework G9) No landing of his own on a base the theatre's landing is on (AdmiraltyHeld): the single order below serves it instead.)
                    bool theatreLanding = _state.Command != null && _state.Command.Held.Any(h => h.Phases.Any(p => p.BaseId == target.id && p.Kind == OrderKind.CapturePort));
                    if (!theatreLanding && WarPlanOperation(_view(player), target, why) is AdmiraltyOperation operation)
                    {
                        _state.WarPlanSupported.Add(entry.Key);
                        Propose(operation);
                        continue;
                    }
                }
                if (!CareerRoom(Standing.Where(o => o.SideId == player)))
                    return;
                AdmiraltyOrder blockade = BlockadePhase(target);
                blockade.SideId = player;
                blockade.Title = $"Blockade {target.name}";
                blockade.Briefing = why + blockade.Briefing;
                // ((1.0) The raid as any raid on its own: not while one is open or the wait runs, LaneRaidWaits.)
                AdmiraltyOrder raid = LaneRaidWaits(player) ? null : LaneRaidOn(target, why);
                if (raid != null)
                    raid.SideId = player;
                AdmiraltyOrder support = Fits(blockade) ? blockade : raid != null && Fits(raid) ? raid : null;
                if (support == null)
                    continue;
                _state.WarPlanSupported.Add(entry.Key);
                OfferOrder(support, player);
            }
        }

        // The Amphibious operation on the war plan's objective: the port blockaded, then taken (CaptureCandidate on that base alone), only with a
        // landing group of his command for it (HisLanding); null when there is none, or the blockade can't be reached in time (Reach).
        private AdmiraltyOperation WarPlanOperation(SideView view, BaseDefinition port, string why)
        {
            AdmiraltyOrder capture = CaptureCandidate?.Invoke(view, b => b.id == port.id);
            if (capture == null || !HisLanding(view.SideId, port, capture.DurationHours))
                return null;
            var phases = new List<AdmiraltyOrder> { BlockadePhase(port) };
            capture.Title = $"take {port.name}";
            capture.RewardPoints = 120;
            capture.RewardRenown = 80;
            capture.PenaltyRenown = 0;
            phases.Add(capture);
            var operation = new AdmiraltyOperation
            {
                Summary = $"{why}Take {port.name} from the sea: the port blockaded, then a landing.",
                BonusPoints = 120,
                BonusRenown = 90,
                PenaltyRenown = 50,
            };
            return Reach(view, operation, phases[0]) ? Register(operation, phases, view.SideId, OperationTemplate.Amphibious) : null;
        }

        // (A landing he can carry out (always outside Career): a group of his command with the battalions `port` needs
        // (Invasions.Required) reaching it within `hours`. Invasions.CaptureOffer counts the whole side's.
        private bool HisLanding(string sideId, BaseDefinition port, double hours)
        {
            if (!CareerOrder(sideId))
                return true;
            if (Landings == null)
                return false;
            GeoPoint at = _state.Position(port);
            int need = Landings.Required(sideId, port);
            return Mine(sideId).Any(t => Landings.Battalions(t) >= need && Arrives(t, at, Math.Max(1, hours)));
        }

        // A raid on the enemy's lanes into `port`, as OfferLaneRaid words one, its area the lane's point nearest a group of his; null with no lane
        // into it.
        private AdmiraltyOrder LaneRaidOn(BaseDefinition port, string why)
        {
            if (Lanes == null || Flow == null || !LaneInto(_state.PlayerSideId, port))
                return null;
            List<TaskForce> mine = Mine(_state.PlayerSideId).ToList();
            var best = Lanes.Network.Lanes.Where(l => l.SideId != _state.PlayerSideId && l.ToId == port.id)
                .SelectMany(l => l.Segments.SelectMany(s => mine.Select(t => (Lane: l, Segment: s, Nm: s.DistanceNm(t.Position), Group: t))))
                .OrderBy(x => x.Nm).FirstOrDefault();
            if (best.Lane == null)
                return null;
            int tonnes = LaneTonnesRequired(best.Lane.SideId);
            GeoPoint at = best.Segment.NearestPoint(best.Group.Position);
            return new AdmiraltyOrder
            {
                Kind = OrderKind.Interdict,
                OnLanes = true,
                Title = $"Raid the lanes into {port.name}",
                Briefing = $"{why}Sink about {Lanes.AboutTonnes(tonnes)} of the shipping on the enemy's lanes into {port.name} within {InterdictDays:0} days: submarines or "
                           + "surface groups on them attack their traffic, and the traffic met in battle there counts too.",
                DurationHours = InterdictDays * 24,
                BaseId = port.id,
                Area = at,
                AreaNm = Lanes.CorridorNm,
                Required = tonnes,
                RewardPoints = 50,
                RewardRenown = 40,
                PenaltyRenown = 15,
            };
        }
    }
}
