using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // One class a Career player may ask for (Admiralty.RequestList): a catalogue entry of his, or (Hold the Gap's navies) a stand-in of the start
    // catalogue, its role (the Shipyard's category), its price in today's points, the catalogue tier it needs, Open when his points have earned
    // that tier, and for one not open the points that earn it.
    internal sealed class RequestClass
    {
        public string Unit, Nation, Role, Name;
        public CatalogueEntry Entry;
        public bool Aircraft;
        public int Tier, Cost, Count = 1, NeedsPoints;
        // ((1.0.1: the shop names the rank, not the promotion points) The rank whose points open it.)
        public string NeedsRank;
        public bool Open;
        // ((1.0.1 package 5, item 17: all of the units show even if the player can not buy them yet) A class his post
        // can never ask for (carriers and battleships, bought at the theatre post; amphibious ships and oilers below a task group): listed, closed,
        // with the reason ("Asked for from Admiral)"); null for any other.
        public string Barred;
    }

    internal enum RequestAnswer
    {
        Approved,
        Delayed,
        Refused,
        CounterOffer,
    }

    // What the superior answered: his words; a counter-offer's class; a grant's order.
    internal sealed class RequestResult
    {
        public RequestAnswer Answer;
        public string Reply;
        public RequestClass Offer;
        public BuildOrder Order;
        public BaseDefinition Port;
        // Not his to ask at all (no reply from a superior: a rule's refusal).
        public string Refused;
        public bool Granted => Answer == RequestAnswer.Approved || Answer == RequestAnswer.Delayed;
    }

    // (Rework G6) Asking for ships and aircraft in Career, the rest of M2. Only the theatre commander can buy
    // and anything lower can ask: below the theatre post the player asks his direct superior (Career.SuperiorName), at the shipyard's prices in
    // today's points (the side has none of its own: Career buys nothing until package P):
    // - what his post can have: a task force or a task group ships, an air base aircraft, a sector or a fleet both ("a player captain commanding a
    //   tf can not buy a plane since he has no airfield under his command, same for an airbase commander");
    // - the list (RequestList): the catalogue's tiers up to the rank his points have earned, even one he declined (EarnedRank), no carriers or
    //   battleships; his own nation's classes until a sector, then any of his side's; a navy with no classes of its own its stand-ins;
    // - the answer, at once and in the superior's voice (Ask): refused (no port, or the class full or his points short with nothing like it to
    //   offer); a counter-offer, a cheaper class of the same role, for those reasons or now and then by the superior's character (careful or
    //   sharp 1 time in 4, bold rarely), which he takes (AcceptOffer) or leaves; delayed, DelayedHours, with a known enemy near the port; else approved, ApprovedHours;
    // - a new hull, one request open at a time, delivered at the nearest friendly port (a fleet's: its main base; aircraft at his field) and his
    //   to order (RequestPort; Shipyards delivers it, RequestDelivered puts it under his post).
    // Air cover (AskAirCover) from Captain up, free: 12 hours over a group of his, even with no threat known. And, unasked, now and then "a possible
    // extra temporary reinforcement for an order or operation, relevant ... only 1 ship, and not at every order" (MaybeLend, LoansBack).
    // Theatre Commander: none of this.
    internal sealed partial class Admiralty
    {
        // Set by CampaignSim: the shipyards the requests go through.
        public Shipyards Yards;
        // Set by CampaignSim: whether the bases' commanders could fly fighters over a group now (the test they fly by: CampaignAI.CanCover).
        public Func<TaskForce, bool> CanCover;
        // (For tests: the chance a ship is lent, and a superior's unprompted counter-offer forced off.)
        internal double LendOdds { get; set; } = LendChance;
        internal bool NoCounterRoll { get; set; }

        // (16 hours at most.)
        public const int ApprovedHours = 8, DelayedHours = 16;
        public const double AirCoverHours = 12, LendChance = 0.25;
        // A superior's unprompted counter-offer, by character (careful or sharp about 1 time in 4, bold rarely).
        public const double CounterSharp = 0.25, CounterBold = 0.05, CounterPlain = 0.12;

        // --- Who, and what ------------------------------------------------------------------------------------------------------

        // The Shipyard window's words about a request. The ARRIVES line's place, as his post has it.
        public string ArrivesAt(bool aircraft, BaseDefinition port)
        {
            if (port == null)
                return null;
            CommandLevel? level = CareerPost?.Level;
            if (level == CommandLevel.Fleet)
                return aircraft ? $"your fleet's main airfield: {port.name}" : $"your fleet's main base: {port.name}";
            if (level == CommandLevel.Base && aircraft)
                return $"your airfield: {port.name}";
            if (aircraft)
                return $"the nearest friendly airfield: {port.name}";
            // (A ship's: his fleet's nearest port (RequestPort), said so.)
            bool fleets = _state.Command is CommandTree tree && tree.FleetOf(CareerPost) is CommandNode own
                          && tree.FleetOf(tree.SectorAt(_state, _state.Position(port)))?.Id == own.Id;
            return fleets ? $"your fleet's nearest port: {port.name}" : $"the nearest friendly port: {port.name}";
        }

        // His superior as the panels name him: "RADM T. J. Keogh", else the post's or staff's name.
        public string SuperiorTitle() =>
            Commanders.PersonOf(_state, Career.SuperiorNode(_state)) is CommanderPerson person ? Commanders.Title(_state, person) : Career.SuperiorName(_state);

        // `asked` for `count` aircraft (the Shipyard's HOW MANY), its price with it; a ship's unchanged.
        public RequestClass RequestOf(RequestClass asked, int count)
        {
            if (asked == null || !asked.Aircraft || asked.Entry == null || Yards == null || count == asked.Count)
                return asked;
            return new RequestClass
            {
                Unit = asked.Unit, Nation = asked.Nation, Role = asked.Role, Name = asked.Name, Entry = asked.Entry, Aircraft = true, Tier = asked.Tier,
                Cost = Yards.OrderCostOf(asked.Entry, null, count), Count = count, NeedsPoints = asked.NeedsPoints, Open = asked.Open,
            };
        }

        // The ship card's line under a TEMPORARY tag: "until Operation GRANITE ends, then back to the sector's reserve"; null for a ship not lent.
        public string LoanLine(Hull hull)
        {
            if (hull == null || hull.LoanedFor == 0)
                return null;
            string what = _state.Operations.FirstOrDefault(o => o.Id == hull.LoanedFor) is AdmiraltyOperation operation ? $"Operation {operation.Name}"
                : _state.AdmiraltyOrders.FirstOrDefault(o => o.Id == hull.LoanedFor) is AdmiraltyOrder order ? $"the order to {char.ToLowerInvariant(order.Title[0])}{order.Title.Substring(1)}"
                : "this order";
            string whose = Career.SuperiorNode(_state)?.Level switch
            {
                CommandLevel.Sector => "the sector's",
                CommandLevel.Fleet => "the fleet's",
                _ => "the theatre's",
            };
            return $"until {what} ends, then back to {whose} reserve";
        }

        // Why he can't ask now (null: he can): outside Career, no post, the theatre (he buys), a request already open.
        public string RequestRefused()
        {
            if (!InCareer || !(CareerPost is CommandNode post))
                return "Only a Career commander asks for ships.";
            if (OrdersLevel(post) == CommandLevel.Theatre)
                return "The theatre commander buys: the shipyard is yours.";
            return _state.BuildOrders.FirstOrDefault(o => o.Requested && _state.IsPlayerSide(o.SideId)) is BuildOrder open
                ? $"One request at a time: {Yards.Describe(open)} is on its way." : null;
        }

        // What his post can have: a task force's or task group's ships, an air base's aircraft, a sector's and a fleet's both.
        public static bool PostAsksShips(CommandNode post) => post != null && post.Level != CommandLevel.Base;
        public static bool PostAsksAircraft(CommandNode post) => post != null && post.Level is CommandLevel.Base or CommandLevel.Sector or CommandLevel.Fleet;

        // The rank his promotion points have earned, even one he declined; never below the rank he holds.
        public int EarnedRank()
        {
            int points = Promotions.Points(_state), earned = _state.CareerProgress?.Rank ?? 0;
            for (int r = 0; r < Awards.PromotionPoints.Length; r++)
                if (points >= Awards.PromotionPoints[r])
                    earned = Math.Max(earned, r);
            return earned;
        }

        // The classes of `aircraft` kind his post can ask for, cheapest first, those his points have not earned too (Open false, NeedsPoints).
        // ((Rework G7, stage A) `carriers`: fleet carriers too, for a ship lent for a land strike only (DeliversStrike): the list he can ask from has none.)
        public List<RequestClass> RequestList(bool aircraft, bool carriers = false)
        {
            var list = new List<RequestClass>();
            CommandNode post = CareerPost;
            if (post == null || Yards == null || (aircraft ? !PostAsksAircraft(post) : !PostAsksShips(post)))
                return list;
            string side = _state.PlayerSideId, nation = _state.CareerNation ?? PlayerCommander.Of(_state)?.Nation;
            bool anyNation = OrdersLevel(post) is CommandLevel.Sector or CommandLevel.Fleet or CommandLevel.Theatre;
            int earned = EarnedRank();
            foreach (CatalogueEntry e in Yards.CatalogueOf(side).Where(e => e.aircraft == aircraft && !e.ground && (anyNation || e.nation == nation)))
            {
                // ((Item 17) A class his post can never ask for: listed all the same, closed, with its reason (not for a ship lent for a strike).)
                string barred = !aircraft && Barred(e.unit) && !(carriers && RoleOf(e.unit, false) == "Carriers") ? BarredReason(e.unit, e.tier) : null;
                // ((1.0.1: no amphibious ship in the wrong list) A barred landing ship
                // isn't listed among his ships: landing ships are the Amphibious tab's.)
                if (barred != null && RoleOf(e.unit, false) == "Amphibious")
                    continue;
                list.Add(new RequestClass
                {
                    Unit = e.unit, Nation = e.nation, Entry = e, Aircraft = aircraft, Role = RoleOf(e.unit, aircraft), Name = _catalog.DisplayName(e.unit),
                    // ((1.0.3, B6: a granted carrier at 30 % as before) At her price of before: GrantCostOf.)
                    Tier = e.tier, Cost = Yards.GrantCostOf(e, aircraft ? Shipyards.AircraftPerOrder : 0), Count = aircraft ? Shipyards.AircraftPerOrder : 1,
                    Open = barred == null && e.tier <= earned, Barred = barred,
                    NeedsPoints = Awards.PromotionPoints[Math.Max(0, Math.Min(e.tier, Awards.PromotionPoints.Length - 1))], NeedsRank = RankNameOf(e.tier),
                });
            }
            // (The stand-ins are the national catalogue: a navy with no classes of its own asks for those, tier 0.)
            if (!aircraft && nation != null && !list.Any(c => c.Nation == nation))
                foreach (CareerStarts.StartClass c in CareerStarts.Catalogue(_state.Definition, _catalog, nation).Where(c => c.StandIn && !Barred(c.Unit)))
                    list.Add(new RequestClass { Unit = c.Unit, Nation = nation, Role = RoleOf(c.Unit, false), Name = _catalog.DisplayName(c.Unit), Cost = c.Price, Open = true });
            return list.OrderBy(c => c.Cost).ThenBy(c => c.Unit, StringComparer.Ordinal).ToList();
        }

        // (Item 17) Why a barred class can't be asked for at his post: the post (and its rank) that gets it.
        // A tier's rank name ("Commodore", "Rear Admiral"): the rank its promotion points open.
        private string RankNameOf(int tier) =>
            PlayerCommander.RankName(_state.Definition, PlayerCommander.NavyOf(_state, PlayerCommander.Of(_state)), _state.PlayerSideId, Math.Max(0, tier), Commanders.Year(_state));

        private string BarredReason(string unit, int tier = 0)
        {
            string role = RoleOf(unit, false);
            bool capital = role is "Carriers" or "Battleships";
            int rank = capital ? Math.Max(CapitalShipsRank, tier) : Promotions.RankOfLevel(CommandLevel.TaskGroup);
            string name = PlayerCommander.RankName(_state.Definition, PlayerCommander.NavyOf(_state, PlayerCommander.Of(_state)), _state.PlayerSideId, rank, Commanders.Year(_state));
            return capital ? $"Asked for from {name}" : $"Asked for from a task group up ({name})";
        }

        // ((1.0.1: carriers all unlocked at the theatre post were not balanced; carriers and battleships by rank
        // from Vice Admiral) Carriers and battleships can be asked for from Vice Admiral (career rank 3),
        // each when his points have reached its tier, as any class (Open); below Vice Admiral none.
        public const int CapitalShipsRank = 3;

        // (No amphibious ships or oilers for a Captain's task force: from a task group up.)
        private bool Barred(string unit)
        {
            string role = RoleOf(unit, false);
            return role is "Carriers" or "Battleships" && (_state.CareerProgress?.Rank ?? 0) < CapitalShipsRank
                   || CareerPost?.Level == CommandLevel.TaskForce && (role == "Amphibious" || role == UnitCategories.Replenishment);
        }

        // A class's role: the Shipyard's category.
        private string RoleOf(string unit, bool aircraft)
        {
            if (aircraft)
                return UnitCategories.OfAircraft(_catalog.Aircraft(unit)?.Roles);
            return UnitCategories.OfShip(unit, _catalog.Ship(unit)?.TypeAbbr, _state.Definition.replenishment.ContainsKey(unit));
        }

        // Where a grant arrives: a fleet commander's ships at his fleet's main base; aircraft at his field (a sector's or fleet's at the one of
        // his command nearest him); else the friendly port nearest him. Null: none left.
        // ((A frigate for a group off Luzon spawned at Sasebo, out of the fleet area; it should have been Apra) A
        // ship's port: the nearest in his own fleet's area (its sectors, by the baked raster), so she joins him through his fleet's waters; the
        // nearest of all only when his fleet holds none.)
        public BaseDefinition RequestPort(bool aircraft)
        {
            CommandNode post = CareerPost;
            string side = _state.PlayerSideId;
            if (post == null)
                return null;
            if (post.Level == CommandLevel.Fleet && _state.Definition.Fleet(post.FleetId) is FleetDefinition fleet && SupplyChain.JoinOf(_state, side, fleet, aircraft) is BaseDefinition main)
                return main;
            GeoPoint at = Promotions.At(_state) ?? _state.CareerProgress?.LastAt ?? default;
            IEnumerable<BaseDefinition> ours = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == side && (b.kind == BaseKind.AirBase) == aircraft);
            if (aircraft)
                ours = ours.Where(b => Career.CommandsBase(_state, b.id));
            else if (_state.Command is CommandTree tree && tree.FleetOf(post) is CommandNode own)
            {
                List<BaseDefinition> inFleet = ours.Where(b => tree.FleetOf(tree.SectorAt(_state, _state.Position(b)))?.Id == own.Id).ToList();
                if (inFleet.Count > 0)
                    ours = inFleet;
            }
            return ours.OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // --- The answer -----------------------------------------------------------------------------------------------------

        // He asks for `asked`: refused, a counter-offer, delayed or approved, at once, in his superior's voice. `accepting`: a counter-offer taken,
        // no second thoughts of the superior's.
        public RequestResult Ask(RequestClass asked, bool accepting = false)
        {
            // ((Item 17) A class listed only to be seen: never asked for.)
            if (asked?.Barred != null)
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = $"{asked.Name}: {asked.Barred}." };
            if (RequestRefused() is string refused)
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = refused };
            if (asked == null || !asked.Open)
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = "Your record has not earned that class yet." };
            string side = _state.PlayerSideId;
            BaseDefinition port = RequestPort(asked.Aircraft);
            if (port == null)
                return Said(RequestAnswer.Refused, asked, null, null, "port");
            bool full = asked.Entry != null && !asked.Aircraft && ClassLimits.Full(_state, _catalog, asked.Entry);
            bool poor = _state.PointsOf(side) < asked.Cost;
            RequestClass cheaper = Cheaper(asked);
            if (full || poor)
                return cheaper != null ? Said(RequestAnswer.CounterOffer, asked, cheaper, port, poor ? "points" : "full") : Said(RequestAnswer.Refused, asked, null, port, poor ? "points" : "full");
            if (!accepting && cheaper != null && !NoCounterRoll && RollsCounter(asked))
                return Said(RequestAnswer.CounterOffer, asked, cheaper, port, "character");
            bool delayed = Yards.Threatened?.Invoke(side, _state.Position(port)) == true;
            int hours = delayed ? DelayedHours : ApprovedHours;
            var result = Said(delayed ? RequestAnswer.Delayed : RequestAnswer.Approved, asked, null, port, null);
            result.Order = Grant(asked, hours / 24.0, port);
            _state.Tell(side, $"{Career.SuperiorName(_state)}: {result.Reply}", MessageKind.Production, MessageLevel.Notice, _state.Position(port));
            return result;
        }

        // A counter-offer taken: the same request on the offered class, no more second thoughts.
        public RequestResult AcceptOffer(RequestResult answer) =>
            answer?.Answer == RequestAnswer.CounterOffer && answer.Offer != null ? Ask(answer.Offer, accepting: true) : new RequestResult { Answer = RequestAnswer.Refused, Refused = "No offer to take." };

        // A grant: a new hull on order, paid in his points, not cancellable.
        private BuildOrder Grant(RequestClass c, double days, BaseDefinition port)
        {
            string side = _state.PlayerSideId;
            _state.Points[side] = _state.PointsOf(side) - c.Cost;
            if (_state.CareerProgress != null)
                _state.CareerProgress.RequestPoints += c.Cost;
            var order = new BuildOrder
            {
                Id = _state.NextId(), SideId = side, UnitIni = c.Unit, Aircraft = c.Aircraft, Nation = c.Nation, YardId = port.id, Count = c.Count, Cost = c.Cost, Days = days,
                Ordered = _state.Now, Started = _state.Now, Requested = true,
                // ((1.0.3, B6: a granted carrier at 30 % as before) No Wing: a carrier granted
                // arrives with her helicopters and 30 % of each fixed-wing type (CarrierWings.JoinShort), at her price of before (Shipyards.GrantCostOf).
            };
            _state.BuildOrders.Add(order);
            return order;
        }

        // The class of the same role, open and affordable, not full, next below the one asked for; null when there is none.
        private RequestClass Cheaper(RequestClass asked) =>
            RequestList(asked.Aircraft).Select(c => RequestOf(c, asked.Count)).Where(c => c.Open && c.Unit != asked.Unit && c.Role == asked.Role && c.Cost < asked.Cost && _state.PointsOf(_state.PlayerSideId) >= c.Cost
                                                   && (c.Entry == null || c.Aircraft || !ClassLimits.Full(_state, _catalog, c.Entry)))
                .OrderByDescending(c => c.Cost).ThenBy(c => c.Unit, StringComparer.Ordinal).FirstOrDefault();

        // Whether his superior, by character, offers something else unprompted (seeded by the request and the hour: the same ask the same answer).
        private bool RollsCounter(RequestClass asked)
        {
            double chance = Temper() switch
            {
                "careful" or "sharp" => CounterSharp,
                "bold" => CounterBold,
                _ => CounterPlain,
            };
            return new Random(Story.Hash($"ask:{asked.Unit}:{_state.Now:yyyyMMddHH}:{_state.BuildOrders.Count}")).NextDouble() < chance;
        }

        // How a superior says the time: "eight hours" (in figures, should the constants change).
        private static string Spoken(int hours) => hours switch { 8 => "eight hours", 16 => "sixteen hours", _ => $"{hours} hours" };

        // The superior's words for an answer. `why`: "port", "points", "full", "character".
        private RequestResult Said(RequestAnswer answer, RequestClass asked, RequestClass offer, BaseDefinition port, string why)
        {
            var voice = new Voice("ask", Story.Hash($"{asked.Unit}:{_state.Now:yyyyMMddHH}:{answer}"));
            string temper = Temper(), name = asked.Name, other = offer?.Name, at = port?.name, rank = PlayerCommander.RankName(_state, true);
            string soon = Spoken(ApprovedHours), late = Spoken(DelayedHours), lateStart = char.ToUpperInvariant(late[0]) + late.Substring(1);
            string reply = answer switch
            {
                RequestAnswer.Approved => temper switch
                {
                    "bold" => voice.Pick("yes", $"Take the {name} and use her hard. She'll be at {at} in {soon}.", $"The {name} is yours. {at}, {soon}. Don't let her sit there."),
                    "careful" => voice.Pick("yes", $"Very well: a {name}, at {at} in {soon}. Look after her.", $"Granted. The {name} will be at {at} in {soon}; I want her back in one piece."),
                    "sharp" => voice.Pick("yes", $"One {name}, at {at}, in {soon}. Earn her.", $"You'll have your {name} at {at} in {soon}. Don't waste her."),
                    "staff" => voice.Pick("yes", $"Request approved: one {name}, available at {at} in {soon}.", $"Approved. A {name} joins you at {at} within {soon}."),
                    _ => voice.Pick("yes", $"Approved: a {name} at {at} in {soon}.", $"You can have the {name}. She'll be at {at} in {soon}."),
                },
                RequestAnswer.Delayed => temper switch
                {
                    "bold" => voice.Pick("late", $"The {name} is yours, but the enemy is close to {at}: {late}.", $"{lateStart} for the {name}: {at} is too hot to rush her in."),
                    "careful" => voice.Pick("late", $"Yes, but not before the waters off {at} settle: {late} for the {name}.", $"{lateStart}. I won't send a {name} into {at} with the enemy that near."),
                    "sharp" => voice.Pick("late", $"{lateStart} for the {name}. There's an enemy near {at}, in case you hadn't noticed.", $"You'll wait {late}. {at} isn't safe."),
                    "staff" => voice.Pick("late", $"Request approved with delay: one {name} at {at} in {late}, the enemy being near the port.", $"Approved: delivery at {at} in {late}."),
                    _ => voice.Pick("late", $"One leaves refit today: the {name} will be at {at} in {late}.", $"{lateStart} for the {name}, at {at}."),
                },
                RequestAnswer.CounterOffer => why == "points"
                    ? voice.Pick("offer", $"Not on your account: a {name} costs more than you have. I can let you have a {other}.", $"You can't pay for a {name}. A {other} is within your means.")
                    : why == "full"
                        ? voice.Pick("offer", $"There isn't a {name} to be had. I can let you have a {other}.", $"Every {name} is spoken for. Would a {other} do?")
                        : temper switch
                        {
                            "sharp" => voice.Pick("offer", $"No {name} for a {rank}, not this week. Take a {other}, or nothing.", $"A {name}? You'll do with a {other}."),
                            "careful" => voice.Pick("offer", $"I would rather not send a {name} where you are. A {other} would serve as well.", $"Not a {name}, I think. Let me give you a {other} instead."),
                            "bold" => voice.Pick("offer", $"You can do it with less than a {name}. Take a {other} and show me.", $"A {other} will do the job, {rank}."),
                            _ => voice.Pick("offer", $"No {name} for you, {rank}, but I can let you have a {other}.", $"The {name} goes elsewhere. I can give you a {other}."),
                        },
                _ => why == "port"
                    ? voice.Pick("no", "I have no port left to deliver to you.", "Nothing can reach you: we hold no port near you.")
                    : why == "points"
                        ? voice.Pick("no", $"You haven't the points for a {name}, and I've nothing cheaper of that kind.", $"Not on your account, {rank}. Come back when you can pay for her.")
                        : voice.Pick("no", $"Every {name} is spoken for, and I've nothing like her to give you.", $"There are no more {name}s to be had."),
            };
            return new RequestResult { Answer = answer, Reply = reply, Offer = offer, Port = port };
        }

        // Called by Shipyards as a requested unit arrives (and by MaybeLend for a ship lent): a ship's group put under his post as it is now, a
        // promotion since the grant included; a Captain's requested ship joins his task force (below).
        public void RequestDelivered(TaskForce group)
        {
            CommandTree tree = _state.Command;
            if (group == null || !(tree?.PlayerNode is CommandNode post))
                return;
            tree.Sync(_state);
            // ((For a captain, the ship is added to his task force so that he doesn't get two) A task force's post: no second task
            // force under him. His own in the port she arrives at: merged into it at once; else she sails to join it, her sector's, not his to
            // order, and merges as they meet (Reinforcements).)
            // (Not a ship lent for an order (MaybeLend): the rule is for a requested ship; a lent one stays his apart, as her briefing says.)
            if (post.Level == CommandLevel.TaskForce && !group.Ships.Any(h => h.LoanedFor != 0)
                && _state.TaskForces.FirstOrDefault(t => t.Id == post.MoverId && t.Ships.Count > 0) is TaskForce own && own != group)
            {
                if (!own.AtSea && !group.AtSea && own.PortId == group.PortId && MergeGroups?.Invoke(group, own) == null)
                    return;
                if (!tree.Reinforcing.Contains(group.Id))
                    tree.Reinforcing.Add(group.Id);
                _state.Tell(_state.PlayerSideId, $"{group.Name} sails from {_state.Base(group.PortId)?.name ?? "port"} to join {own.Name}; she merges into it as they meet.",
                    MessageKind.Fleet, MessageLevel.Routine, group.Position, group.Id);
                Reinforcements();
                return;
            }
            // (A fleet's stays where the tree puts it, in the sector of its fleet's main base: inside his command, and listed. So does a theatre
            // commander's; and an air base's post has no ships under it.)
            if (post.Level is CommandLevel.TaskForce or CommandLevel.TaskGroup or CommandLevel.Sector && tree.NodeOf(group.Id) is CommandNode node)
            {
                node.ParentId = post.Id;
                tree.Sync(_state);
            }
        }

        // Set by CampaignSim: two groups of ours merged whole (Orders.MergeAll: null when done, else why not), and a group given work by its sector
        // (AI/CampaignAI.SendToJoin).
        public Func<TaskForce, TaskForce, string> MergeGroups;
        public Func<TaskForce, GroupMission, string, string, bool> SendToJoin;
        public const string ReinforceJob = "reinforce:";

        // (Each step before the AI's (CampaignSim), at no cost with none: each ship sailing to join a Captain's task force
        // merged into it once they are together (one port, or at sea within Orders.MergeSlackNm); else kept on her way by her sector, a Follow
        // while his task force is at sea, its port while it is in one. His post no longer a task force (promoted, relieved, his task force gone):
        // she is delivered again to the post he holds now (RequestDelivered), her sector's work let go.
        public void Reinforcements()
        {
            CommandTree tree = _state.Command;
            if (tree == null || tree.Reinforcing.Count == 0)
                return;
            foreach (int id in tree.Reinforcing.ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == id && t.Ships.Count > 0);
                if (group == null)
                {
                    tree.Reinforcing.Remove(id);
                    continue;
                }
                CommandNode node = tree.NodeOf(group.Id);
                TaskForce own = InCareer && tree.PlayerNode is CommandNode post && post.Level == CommandLevel.TaskForce
                    ? _state.TaskForces.FirstOrDefault(t => t.Id == post.MoverId && t.Ships.Count > 0) : null;
                if (own == null || own == group)
                {
                    tree.Reinforcing.Remove(id);
                    if (node?.Job?.StartsWith(ReinforceJob) == true)
                        tree.Release(_state, node, group);
                    // (Her own group his post now, a relief's: nothing to join.)
                    if (own == null)
                        RequestDelivered(group);
                    continue;
                }
                bool together = own.AtSea ? group.AtSea && GeoPoint.DistanceNm(own.Position, group.Position) <= Orders.MergeSlackNm : !group.AtSea && group.PortId == own.PortId;
                if (together && MergeGroups?.Invoke(group, own) == null)
                {
                    tree.Reinforcing.Remove(id);
                    continue;
                }
                // (Chasing, or broken off for port: her sector's to finish first.)
                if (node == null || tree.Memory?.TaskOf(group.Id) != null)
                    continue;
                GroupMission work = node.Work;
                bool onWay = own.AtSea ? work?.Kind == MissionKind.Follow && work.TargetId == own.Id : work?.Kind == MissionKind.ReturnToPort && work.BaseId == own.PortId;
                // (In his port already, waiting for him to come in: nothing more to give.)
                if (onWay || !own.AtSea && !group.AtSea && group.PortId == own.PortId)
                    continue;
                GroupMission join = own.AtSea ? new GroupMission { Kind = MissionKind.Follow, TargetId = own.Id, Point = own.Position }
                    : new GroupMission { Kind = MissionKind.ReturnToPort, BaseId = own.PortId, Point = own.Position };
                SendToJoin?.Invoke(group, join, $"{ReinforceJob}{own.Id}", $"join {own.Name}");
            }
        }

        // --- Air cover ----------------------------------------------------------------------------------------------------------

        // (From Captain up, free, even with no threat known) AirCoverHours over a group of his, from the bases that can fly it (CanCover:
        // the test they fly by, so what he is promised is what comes); refused, in his superior's voice, when none can. Returns the reply.
        public RequestResult AskAirCover(TaskForce group)
        {
            if (!InCareer || CareerPost == null || group == null || !Career.Commands(_state, group))
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = "Not a group of yours." };
            if (group.AirCoverUntil > _state.Now)
                return new RequestResult { Answer = RequestAnswer.Refused, Refused = $"Air cover is already asked for until {TimeText.At(group.AirCoverUntil, _state.Now)}." };
            string side = _state.PlayerSideId, temper = Temper();
            var voice = new Voice("cover", Story.Hash($"{group.Id}:{_state.Now:yyyyMMddHH}"));
            string reply;
            if (CanCover?.Invoke(group) != true)
            {
                // (Words true of every refusal: out of their radius, no fighters ready or armed, a runway out.)
                reply = temper switch
                {
                    "sharp" => voice.Pick("no", "Nothing of ours can get to you out there. You sailed there; you look after yourself.", "With what? I have nothing that can get to you."),
                    "bold" => voice.Pick("no", "No fighters can get to you. Keep your eyes open and your missiles ready.", "I've no fighters to send you. You'll manage."),
                    "careful" => voice.Pick("no", "Nothing of ours can get to you there. I'd come back under the umbrella if I were you.", "I have no fighters that can get to you: stay alert."),
                    "staff" => voice.Pick("no", "Request denied: no fighters of ours are available for your position.", "Denied: no fighters available for your position."),
                    _ => voice.Pick("no", "Nothing of ours can get to you there.", "I have no fighters that can get to you."),
                };
                _state.Tell(side, $"{Career.SuperiorName(_state)}: {reply}", MessageKind.Admiralty, MessageLevel.Routine);
                return new RequestResult { Answer = RequestAnswer.Refused, Reply = reply };
            }
            group.AirCoverUntil = _state.Now.AddHours(AirCoverHours);
            string until = TimeText.At(group.AirCoverUntil, _state.Now);
            reply = temper switch
            {
                "sharp" => voice.Pick("yes", $"You'll have your umbrella until {until}. Don't get used to it.", $"Fighters over you until {until}. Then you're on your own again."),
                "bold" => voice.Pick("yes", $"Fighters over you until {until}. Now go and use them.", $"You've got cover until {until}. Press on."),
                "careful" => voice.Pick("yes", $"Fighters over {group.Name} until {until}. Sensible of you to ask.", $"Cover until {until}; keep inside it."),
                "staff" => voice.Pick("yes", $"Approved: air cover over {group.Name} until {until}.", $"Fighter cover arranged over {group.Name} until {until}."),
                _ => voice.Pick("yes", $"Fighters over {group.Name} until {until}.", $"You have air cover until {until}."),
            };
            _state.Tell(side, $"{Career.SuperiorName(_state)}: {reply}", MessageKind.Admiralty, MessageLevel.Routine);
            return new RequestResult { Answer = RequestAnswer.Approved, Reply = reply };
        }

        // Who flies the air cover asked for over `group` now, for the panel's Overview: "2 F-4E on station, from Andersen AFB"; null while none is up yet.
        public string AirCoverOnStation(TaskForce group)
        {
            // ((Rework G9) His bases' commanders fly it: their tasks are in the command tree's memory.)
            if (group == null || !(_state.Command?.Memory is AI.SideAiState ai))
                return null;
            var up = ai.Tasks.OfType<AI.AirMissionTask>().Where(t => t.Mission == AI.AirMission.Cover && t.TargetId == group.Id && t.MoverId != 0)
                .Select(t => _state.Flights.FirstOrDefault(f => f.Id == t.MoverId)).Where(f => f != null && !f.Returning).ToList();
            if (up.Count == 0)
                return null;
            Flight first = up[0];
            string from = _state.Squadron(first.SquadronId) is Squadron squadron ? _state.Base(squadron.BaseId)?.name : null;
            return $"{up.Sum(f => f.Airframes.Count)} {_catalog.Aircraft(first.UnitIni)?.DisplayName ?? first.UnitIni} on station" + (from != null ? $", from {from}" : "");
        }

        // --- The temporary reinforcement ------------------------------------------------------------------------------------

        // (A possible extra temporary reinforcement for an order or operation, relevant, so no carrier for a simple convoy raid, and
        // only 1 ship, and not at every order.) As an order or operation of his begins: LendChance of the time (seeded by the order), one ship of a
        // class that fits the work, from his own list, free, at the nearest friendly port under his post, told by his superior; she goes back
        // when it ends (LoansBack). Below fleet level only, never to an air base's post, nor with one already lent.
        private void MaybeLend(AdmiraltyOrder order)
        {
            // ((Rework G10) No ship helps an order flown by squadrons.)
            if (order.IsAirSupport || !CareerOrder(order.SideId) || Yards == null || !(CareerPost is CommandNode post) || post.Level == CommandLevel.Base
                || OrdersLevel(post) is CommandLevel.Fleet or CommandLevel.Theatre)
                return;
            if (_state.TaskForces.Any(t => t.Ships.Any(h => h.LoanedFor != 0)))
                return;
            int ownerId = order.OperationId != 0 ? order.OperationId : order.Id;
            var roll = new Random(Story.Hash($"lend:{ownerId}"));
            if (roll.NextDouble() >= LendOdds)
                return;
            string[] roles = RolesFor(order.Kind);
            // ((Rework G7, stage A: relevant) For a land strike only what can deliver one, or nothing: no gun destroyer.)
            bool strike = order.Kind == OrderKind.LandStrike;
            List<RequestClass> fits = RequestList(false, carriers: strike).Where(c => c.Open && (strike ? DeliversStrike(c.Unit) : roles.Contains(c.Role)) && (c.Entry == null || !ClassLimits.Full(_state, _catalog, c.Entry))).Take(3).ToList();
            BaseDefinition port = RequestPort(false);
            if (fits.Count == 0 || port == null)
                return;
            RequestClass lent = fits[roll.Next(fits.Count)];
            TaskForce group = Yards.Lend(lent.Unit, lent.Nation, port, ownerId);
            if (group == null)
                return;
            RequestDelivered(group);
            var voice = new Voice("lend", ownerId);
            string name = group.Ships[0].Name, temper = Temper();
            string reply = temper switch
            {
                "sharp" => voice.Pick("lend", $"You'll want {name} for this. She's at {port.name}. I want her back when it's over.", $"Take {name}, at {port.name}, for this one job. She is not a gift."),
                "bold" => voice.Pick("lend", $"{name} is at {port.name}. Take her and hit them hard; she goes back when it's done.", $"I can spare {name} for this: {port.name}. Make her count."),
                "careful" => voice.Pick("lend", $"I can spare you {name} for this one; she's at {port.name}, and she goes back when it is done.", $"{name} is at {port.name} for you, for this order only. Bring her back."),
                "staff" => voice.Pick("lend", $"{name} is assigned to you at {port.name} for the duration of this order.", $"Temporary assignment: {name}, at {port.name}, until this order ends."),
                _ => voice.Pick("lend", $"I can spare you {name} for this one. She's at {port.name}; she goes back when it is done.", $"{name} is yours at {port.name} until this is over."),
            };
            _state.Tell(order.SideId, $"{Career.SuperiorName(_state)}: {reply}", MessageKind.Admiralty, MessageLevel.Notice, _state.Position(port), group.Id);
        }

        // A class that can deliver a land strike: a ship with land-attack missiles (BaseStrikes.LandAttack), or a carrier whose air group has a strike loadout with weapons for
        // targets ashore (BaseStrikes.StrikeLoadout).
        private bool DeliversStrike(string unit)
        {
            ShipSpec spec = _catalog.Ship(unit);
            if (spec == null)
                return false;
            if (spec.Ammo.Any(e => e.Value > 0 && BaseStrikes.LandAttack(_catalog.Weapon(e.Key))))
                return true;
            return spec.AirGroup.Any(a => _catalog.Aircraft(a.Aircraft) is AircraftSpec air && air.Loadouts.Any(l => BaseStrikes.StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true)));
        }

        // The classes that fit an order's work: ships, never a carrier (Barred). (A land strike goes by what it carries: DeliversStrike.)
        private static string[] RolesFor(OrderKind kind) => kind switch
        {
            OrderKind.HuntSubmarine or OrderKind.ClearRoute or OrderKind.CoverConvoy or OrderKind.CoverLane => new[] { "Frigates and corvettes", "Destroyers" },
            OrderKind.Interdict => new[] { "Submarines", "Destroyers" },
            OrderKind.Intercept or OrderKind.FleetAction => new[] { "Cruisers", "Destroyers" },
            _ => new[] { "Destroyers", "Frigates and corvettes" },
        };

        // Each lent ship whose order or operation has ended goes back (at the watch's pace, not during a contact): told, gone.
        private void LoansBack()
        {
            if (_state.PendingEngagement != null)
                return;
            foreach (TaskForce group in _state.TaskForces.Where(t => t.Ships.Any(h => h.LoanedFor != 0)).ToList())
                foreach (Hull hull in group.Ships.Where(h => h.LoanedFor != 0).ToList())
                {
                    // ((Rework G7) A carrier lent for a land strike: the order is done as the strike lands, and her flight still up would have nowhere to come down: AirOperations.UpdateFlight.)
                    if (LoanRunning(hull.LoanedFor) || _state.Flights.Any(f => f.CarrierHullId == hull.Id))
                        continue;
                    group.Ships.Remove(hull);
                    _state.Tell(group.SideId, $"{hull.Name} returns to {Career.SuperiorName(_state) ?? "HQ"}: the order she was lent for is over.", MessageKind.Admiralty, MessageLevel.Routine);
                    if (group.Ships.Count == 0)
                        _state.TaskForces.Remove(group);
                    else
                        group.SpeedKnots = Logistics.SpeedOf(group, _catalog);
                }
        }

        private bool LoanRunning(int id) =>
            _state.Operations.Any(o => o.Id == id && Open(o.Status)) || _state.AdmiraltyOrders.Any(o => o.Id == id && Open(o.Status));
    }
}
