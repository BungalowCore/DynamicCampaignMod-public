using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Select the aircraft and let it fly automatically to another base) The
    // player's rebase order, given from AIR OPS at a field: ready aircraft of a type fly to another field of ours on their own, stopping for fuel.
    // - They fly unarmed: no weapons drawn, the type's longest-range fuel load (LoadoutOf), LegShare of its range the longest leg (LegNm).
    // - Their way (Ways): the fewest stops, then the shortest. A stop is a field of ours open to take off from, with jet fuel for a full load of
    //   the flight (StopOk); it takes StopHours and refuels them from its stock.
    // - The whole way is the flight's course (RoutePoint.Stop: Movement.Advance halts there), so the map draws it through the stops. It stays one
    //   Flight throughout, its aircraft joining no squadron until it lands at the end (AirOperations.Land: based there, as any flight landing at
    //   another field, its fly-away kit moved).
    // - A flight that took off to rebase makes no contact and joins no battle until it lands, whatever it is ordered to do after (Flight.Unarmed,
    //   AirOperations.Homebound; never met, but the warning is kept for immersion; a played battle would give it its loadout's weapons,
    //   aircraft having no way to fly short of it), and no landing counts it among the defenders. It sees nothing either (Detection.Sensors,
    //   Invasions.LookAtBases), so it is no safe shadow on a course of its own. The list's warning (Airlift.Danger) is the airlift's rule.
    // - Trouble on the way (Update): the next fields lost or closed, or a stop out of fuel: planned again from where it is, on the fuel it has; with
    //   no way on it lands at the nearest field of ours (Stranded).
    // - Any other order of the player's ends the rebase (Update: its course no longer the rebase's), and it flies on unarmed until it lands.
    // (Decks and fields: aircraft fly freely between the two) And from a carrier's deck, and to a carrier:
    // - from her AIR OPS (Send(Hull ...)): her fixed-wing aircraft (not her helicopters, not in port), the launches from her deck's hourly cycle,
    //   nothing drawn from her magazine; taking off they leave her wing for good (CarrierAir.LeaveDeck: her slots of the type open) and fly as a
    //   field's flight with no squadron, joining the squadron of their type at the field they land at (AirOperations.Land), or her wing aboard;
    // - to a carrier of ours at sea (Choice.Carrier, RebaseOrder.ToHullId), from a field or another deck: only into a type her class carries,
    //   up to her room for it (CarrierAir.Room), one leg, no stops; it steers for her and is aimed again as she sails (Steer); aboard, they join
    //   her wing (Board). She sunk, in port or out of its reach, or her room gone by the time it lands: the nearest field of ours, told (Stranded);
    // - each pool stays put: no kit flies with them, either way (no fly-away kit into a magazine, none out of one).
    // Player's side only: the AI has its own ferries (AI/AirMission.Ferry). A carrier's wing detachment ashore (the weather's) and the airlift
    // transports don't rebase.
    internal sealed class Rebases
    {
        public const double LegShare = 0.9, StopHours = 1;
        // Stocks there, in sorties of the type's best armed loadout counting the kit they bring: GoodSorties or more "good", none "none", else "low".
        public const int GoodSorties = 4;
        public const string Good = "good", Low = "low", None = "none";
        private const double SameNm = 0.5;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;
        private readonly Airlift _airlift;
        private readonly WeatherEffects _weather;

        public Rebases(CampaignState state, IUnitCatalog catalog, AirOperations air, Airlift airlift, WeatherEffects weather)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
            _airlift = airlift;
            _weather = weather;
        }

        // A field in the AIR OPS list: how far and by what way, the hours from now to landing there, a warning, why it can't be reached (NoWay),
        // and its stocks for the type (Good, Low, None).
        // ((Decks and fields) Or a carrier of ours at sea (Carrier; Field null): Way SteerForHer, Room her room for the type,
        // NoWay NotHerType, NoRoom or BeyondOneLeg; no stocks.)
        public sealed class Choice
        {
            public BaseDefinition Field;
            public Hull Carrier;
            // A carrier's room for the type; a field's limit (FieldLimits) and what's left of it, below 0 past the limit.
            public int Room, Limit;
            public double Nm, Hours;
            public List<string> Stops = new List<string>();
            public string Way, Danger, NoWay, Stocks;
            // Its key in the list and for Send: the field's id, "#<hull id>" for a carrier.
            public string Key => Carrier != null ? CarrierKey(Carrier) : Field.id;
            public string Name => Carrier != null ? Carrier.Name : Field.name;
        }

        public const string SteerForHer = "steer for her", NotHerType = "not her type", NoRoom = "no room", BeyondOneLeg = "beyond one leg";

        public static string CarrierKey(Hull hull) => "#" + hull.Id;

        // --- The type -------------------------------------------------------------------------------------------------------------------

        // The fuel load it flies: the longest-ranged loadout, of those the one with the fewest weapons, then the quickest to ready. ((Decks
        // and fields) Off a deck (`deck`), of those her launch points take: CarrierAir.Loadouts. ((1.0.1 loadouts) In service by the
        // campaign's date.)
        public LoadoutSpec LoadoutOf(string unitIni, Hull deck = null) =>
            (deck == null ? _catalog.Aircraft(unitIni).LoadoutsIn(_state.Now.Year) : CarrierAir.Loadouts(_catalog, unitIni, _catalog.Ship(deck.UnitIni), _state.Now.Year))
            .OrderByDescending(l => l.RangeFactor).ThenBy(l => l.Weapons.Sum(w => w.Value)).ThenBy(l => l.ReadyUpMinutes).FirstOrDefault();

        // (Off a deck: its range off her, CarrierAir.DeckRangeNm, a VTOL's shorter taking off vertically.)
        public double LegNm(string unitIni, Hull deck = null) =>
            _catalog.Aircraft(unitIni) is AircraftSpec spec && LoadoutOf(unitIni, deck) is LoadoutSpec loadout
                ? (deck != null && _air.Deck != null ? _air.Deck.DeckRangeNm(deck, unitIni, loadout) : spec.RangeNm(loadout)) * LegShare : 0;

        // Why a squadron's aircraft can't rebase, null when they can.
        public string Refused(Squadron squadron) =>
            squadron == null ? "Nothing ready to assign."
            : squadron.AirliftOf != null ? $"{squadron.Name} flies only as airlifts."
            : squadron.DetachedFromHullId != 0 ? $"{squadron.Name} are their carrier's: they fly back aboard her."
            : null;

        // ((Decks and fields) Why a carrier's aircraft of a type can't rebase from her deck now, null when they can: her deck's
        // own (CarrierAir.LaunchRefused: in port, "her aircraft launch at sea"), or a helicopter's, which fights in battles only.)
        public string Refused(Hull hull, string unitIni)
        {
            if (_air.Deck == null || hull == null)
                return "Nothing ready to assign.";
            if (_air.Deck.LaunchRefused(hull) is string refused)
                return refused;
            return CarrierAir.Eligible(_catalog, unitIni) ? null : $"{_catalog.DisplayName(unitIni)} stays aboard {hull.Name}: her helicopters fight in battles only.";
        }

        // --- The list -------------------------------------------------------------------------------------------------------------------

        // Every other field of ours for `count` of a type from a squadron's field: those reachable by distance, then those not. ((Decks
        // and fields) With every carrier of ours at sea.)
        public List<Choice> Choices(Squadron from, string unitIni, int count) =>
            Choices(from.SideId, _state.Position(_state.Base(from.BaseId)), from.BaseId, null, unitIni, count);

        // ((Decks and fields) The same from a carrier's deck: from her place, the fields with their stop-overs and every other
        // carrier of ours at sea; her loadouts and her range off her deck; no kit counted.)
        public List<Choice> Choices(Hull from, string unitIni, int count)
        {
            TaskForce group = _air.Deck?.GroupOf(from);
            return group == null ? new List<Choice>() : Choices(group.SideId, group.Position, null, from, unitIni, count);
        }

        private List<Choice> Choices(string sideId, GeoPoint start, string fromId, Hull fromHull, string unitIni, int count)
        {
            var choices = new List<Choice>();
            AircraftSpec spec = _catalog.Aircraft(unitIni);
            LoadoutSpec loadout = spec == null ? null : LoadoutOf(unitIni, fromHull);
            if (spec == null || loadout == null || count < 1)
                return choices;
            double leg = LegNm(unitIni, fromHull), fuelT = count * loadout.FuelKg / 1000;
            double prep = loadout.ReadyUpMinutes * (fromId != null ? BaseStrikes.TurnaroundFactor(_state, fromId) : 1) / 60;
            Dictionary<string, Way> ways = Ways(sideId, start, fromId, leg, leg, b => StopOk(b, fuelT));
            Dictionary<string, Way> anyStop = null;
            SideView view = null;
            Dictionary<string, int> based = FieldLimits.Based(_state, sideId);
            foreach (BaseDefinition field in Fields(sideId).Where(b => b.id != fromId))
            {
                var choice = new Choice { Field = field, Stocks = StocksFor(spec, fromId, field.id, count), Limit = FieldLimits.Of(field, _catalog) };
                choice.Room = choice.Limit - FieldLimits.Count(based, field.id);
                choices.Add(choice);
                if (ways.TryGetValue(field.id, out Way way) && !Closed(field.id))
                {
                    List<BaseDefinition> stops = StopsOf(way);
                    choice.Nm = way.Nm;
                    choice.Stops = stops.Select(s => s.id).ToList();
                    choice.Hours = prep + way.Nm / spec.CruiseKnots + stops.Count * StopHours;
                    choice.Way = stops.Count == 0 ? "direct" : "via " + string.Join(", ", stops.Select(s => Short(s.name)));
                    var legs = new List<(GeoPoint, GeoPoint)>();
                    GeoPoint at = start;
                    foreach (BaseDefinition next in stops.Append(field))
                    {
                        legs.Add((at, _state.Position(next)));
                        at = _state.Position(next);
                    }
                    view ??= _airlift.View(sideId);
                    choice.Danger = _airlift.Danger(view, legs);
                    continue;
                }
                choice.Nm = GeoPoint.DistanceNm(start, _state.Position(field));
                anyStop ??= Ways(sideId, start, fromId, leg, leg, _ => true);
                choice.NoWay = "no way: " + (Closed(field.id) ? ClosedName(field)
                    : anyStop.TryGetValue(field.id, out Way open) && StopsOf(open).FirstOrDefault(s => !StopOk(s, fuelT)) is BaseDefinition blocked ? WhyNot(blocked, fuelT)
                    : "beyond its reach");
            }
            // ((Decks and fields) Every other carrier of ours at sea: one leg, no stops; greyed when she doesn't carry the type, has
            // no room for it, or is beyond one leg. The leg to where it meets her, as Aim flies it: she sails on through its preparation
            // (CarrierAir.Intercept, from the start after `prep` at its cruise), its reserve kept (no further than its fuel less its reserve, and
            // a leg at most); Nm and Arrives that way's.)
            double reach = Math.Min(leg, leg / LegShare * (1 - AirOperations.ReserveFraction));
            if (_air.Deck != null)
                foreach (TaskForce group in _state.TaskForces)
                {
                    if (group.SideId != sideId || !group.AtSea)
                        continue;
                    GeoPoint meet = CarrierAir.Intercept(group, start, spec.CruiseKnots, prep);
                    foreach (Hull hull in _air.Deck.Carriers(group))
                    {
                        if (hull == fromHull)
                            continue;
                        var choice = new Choice { Carrier = hull, Nm = GeoPoint.DistanceNm(start, meet), Room = _air.Deck.Room(hull, unitIni), Way = SteerForHer };
                        choice.NoWay = !_air.Deck.Carries(hull, unitIni) ? NotHerType : choice.Room == 0 ? NoRoom : choice.Nm > reach ? BeyondOneLeg : null;
                        if (choice.NoWay == null)
                        {
                            choice.Hours = prep + choice.Nm / spec.CruiseKnots;
                            view ??= _airlift.View(sideId);
                            choice.Danger = _airlift.Danger(view, new List<(GeoPoint, GeoPoint)> { (start, meet) });
                        }
                        choices.Add(choice);
                    }
                }
            return choices.OrderBy(c => c.NoWay != null).ThenBy(c => c.Nm).ToList();
        }

        // "NAF Atsugi" -> "Atsugi", "Andersen AFB" -> "Andersen": the way's line has little room.
        public static string Short(string name)
        {
            foreach (string prefix in new[] { "NAF ", "NAS ", "RAAF ", "JASDF ", "MCAS " })
                if (name.StartsWith(prefix, StringComparison.Ordinal))
                    name = name.Substring(prefix.Length);
            foreach (string suffix in new[] { " AFB", " AB", " Island" })
                if (name.EndsWith(suffix, StringComparison.Ordinal))
                    name = name.Substring(0, name.Length - suffix.Length);
            return name;
        }

        // What the field can arm of the type on arrival, its fly-away kit counted (at most Logistics.KitSorties, what the field they leave can spare).
        // ((Decks and fields) Off a deck (`fromId` null): no kit, the field's stock alone.)
        public string StocksFor(AircraftSpec spec, string fromId, string fieldId, int count)
        {
            List<LoadoutSpec> armed = spec.Loadouts.Where(l => l.Weapons.Any(w => w.Value > 0)).ToList();
            BaseStock there = _state.StockOf(fieldId), origin = fromId == null ? null : _state.StockOf(fromId);
            int sorties = (armed.Count > 0 ? armed : spec.Loadouts)
                .Select(l => Logistics.CanArm(there, _catalog, l, count * 100) / count
                             + (origin == null ? 0 : Math.Min(Logistics.KitSorties, Logistics.CanArm(origin, _catalog, l, count * Logistics.KitSorties) / count)))
                .DefaultIfEmpty(0).Max();
            return sorties >= GoodSorties ? Good : sorties > 0 ? Low : None;
        }

        // --- The order ------------------------------------------------------------------------------------------------------------------

        // Prepare them: no weapons drawn, a full load of fuel, off when ready. Null, with the reason, when they can't go.
        public PendingFlight Send(Squadron from, string unitIni, int count, string callsign, string toId, out string refused)
        {
            refused = Refused(from);
            if (refused != null)
                return null;
            Choice choice = Choices(from, unitIni, count).FirstOrDefault(c => c.Key == toId);
            refused = Why(choice, unitIni, count);
            if (refused != null)
                return null;
            PendingFlight pending = _air.Prepare(from, unitIni, LoadoutOf(unitIni).Name, count, callsign, launchWhenReady: true, out refused, unarmed: true);
            // (Refused while the squadron is on a front: AirOperations.Prepare.)
            if (pending != null)
                pending.Rebase = Order(choice);
            return pending;
        }

        // ((1.0.1 package 7, item 3: only "Fly home" is allowed) The Fleet panel's Your command: a detachment ("<squadron> det.",
        // Squadron.ParentId) of one of his squadrons, wherever it landed (a field outside his command too: it stays that field's, but this one
        // order is his), sent back to its squadron's field: AIR OPS' REBASE with the field chosen, each type's ready aircraft (Send). On landing it
        // rejoins its squadron, as ever. Why not, else null.
        // ((1.0.3, A6: fly home only) Aircraft off the deck of a carrier of his kept apart at a field outside
        // his post (Squadron.LeftHullId): home is her deck, AIR OPS' REBASE to her (Choice.Carrier); her gone, nowhere.)
        public string FlyHome(Squadron detachment)
        {
            if (detachment != null && detachment.LeftHullId != 0)
            {
                Hull carrier = _air.Deck?.HullOf(detachment.LeftHullId, out _);
                return carrier == null ? "Their carrier is gone." : FlyHomeTo(detachment, CarrierKey(carrier));
            }
            Squadron parent = detachment == null || detachment.ParentId == 0 ? null : _state.Squadron(detachment.ParentId);
            if (parent == null)
                return "It has no squadron to fly home to.";
            return FlyHomeTo(detachment, parent.BaseId);
        }

        private string FlyHomeTo(Squadron detachment, string toId)
        {
            if (Refused(detachment) is string refused)
                return refused;
            var types = new List<string>();
            foreach (Airframe airframe in detachment.Airframes)
                if (airframe.Status == AirframeStatus.Ready && !types.Contains(airframe.UnitIni))
                    types.Add(airframe.UnitIni);
            if (types.Count == 0)
                return "No aircraft ready.";
            string why = null;
            int sent = 0;
            foreach (string type in types)
            {
                int count = detachment.Airframes.Count(a => a.UnitIni == type && a.Status == AirframeStatus.Ready);
                string callsign = Callsigns.Available(_state, detachment.SideId, 1).FirstOrDefault() ?? $"Flight {_state.NextId()}";
                if (Send(detachment, type, count, callsign, toId, out string not) != null)
                    sent++;
                else
                    why ??= not;
            }
            return sent > 0 ? null : why;
        }

        // ((Decks and fields) From a carrier's deck (`toId`: a Choice's Key): the launches from her deck's hourly cycle, nothing
        // drawn from her magazine (CarrierAir.Prepare, unarmed), off when ready.)
        public PendingFlight Send(Hull from, string unitIni, int count, string callsign, string toId, out string refused)
        {
            refused = Refused(from, unitIni);
            if (refused != null)
                return null;
            Choice choice = Choices(from, unitIni, count).FirstOrDefault(c => c.Key == toId);
            refused = Why(choice, unitIni, count);
            if (refused != null)
                return null;
            PendingFlight pending = _air.Deck.Prepare(from, unitIni, LoadoutOf(unitIni, from).Name, count, callsign, launchWhenReady: true, out refused, unarmed: true);
            if (pending != null)
                pending.Rebase = Order(choice);
            return pending;
        }

        // Why a choice can't be sent `count` of a type: none, no way; a carrier with less room than that ("USS Nimitz has room for 4 F/A-18A").
        private string Why(Choice choice, string unitIni, int count) =>
            choice == null ? "That field is not ours."
            : choice.NoWay != null ? (choice.Carrier != null ? $"{choice.Carrier.Name}: {choice.NoWay}." : choice.NoWay)
            : choice.Carrier != null && count > choice.Room ? RoomText(choice.Carrier, choice.Room, unitIni) : null;

        public string RoomText(Hull hull, int room, string unitIni) => $"{hull.Name} has room for {room} {_catalog.DisplayName(unitIni)}";

        private static RebaseOrder Order(Choice choice) =>
            choice.Carrier != null ? new RebaseOrder { ToHullId = choice.Carrier.Id, ToName = choice.Carrier.Name } : new RebaseOrder { ToId = choice.Field.id };

        // Taking off (AirOperations.TakeOff): unarmed, on its way as it stands now; back to its field if there is none any more.
        // ((Decks and fields) Off a deck (CarrierAir.TakeOff): out of her wing for good, a field's flight with no squadron yet
        // (CarrierAir.LeaveDeck), the nearest field of ours if there is no way.)
        public void TakeOff(Flight flight, RebaseOrder order)
        {
            foreach (string weapon in _catalog.Aircraft(flight.UnitIni).Loadout(flight.LoadoutName).Weapons.Keys)
                flight.Weapons[weapon] = 0;
            flight.Unarmed = true;
            flight.Rebase = order;
            string from = _state.Squadron(flight.SquadronId)?.BaseId;
            if (flight.CarrierHullId != 0 && _air.Deck != null)
            {
                _air.Deck.LeaveDeck(flight);
                from = null;
            }
            if (!Plot(flight, order, from))
                Stranded(flight, "no way there any more");
        }

        // --- On the way -----------------------------------------------------------------------------------------------------------------

        // Once a step, for a flight with a rebase (AirOperations.UpdateFlight). True when the flight's step is done here: on a stop, or sent on a new way.
        public bool Update(Flight flight)
        {
            RebaseOrder order = flight.Rebase;
            if (flight.Mission != null || flight.Returning || flight.BingoTankerId != 0 || flight.MeetingTankerId != 0 || !OnCourse(flight, order))
            {
                flight.Rebase = null;
                // (A course it keeps, as an appended one: no stop-overs any more.)
                foreach (RoutePoint point in flight.Route)
                    point.Stop = false;
                return false;
            }
            if (order.ToHullId != 0)
                return Steer(flight, order);
            return OnTheWay(flight, order);
        }

        // On a way with stops (a rebase's, or an airlift's: Hop): waiting on a stop until it is off again; the fields ahead lost or closed, planned again
        // from where it is (Replot); at its next stop, refuelled there (Stop). True when its step is done here.
        private bool OnTheWay(Flight flight, RebaseOrder order)
        {
            if (order.AtStopId != null)
            {
                if (_state.OwnerOf(order.AtStopId) != flight.SideId)
                    return Replot(flight, order, $"{_state.Base(order.AtStopId).name} fell to the enemy");
                // (A runway out or a typhoon holds it there, as any flight waiting to take off.)
                if (_state.Now >= order.OffAt && !BaseStrikes.RunwayOut(_state, order.AtStopId) && !Closed(order.AtStopId))
                    order.AtStopId = null;
                return true;
            }
            for (int i = 0; i <= order.Stops.Count; i++)
                if (Trouble(flight.SideId, i < order.Stops.Count ? order.Stops[i] : order.ToId) is string bad)
                    return Replot(flight, order, bad);
            if (AtNextStop(flight, order))
                return Stop(flight, order);
            return false;
        }

        // Whether it has just reached its next stop: that stop gone from its course, and the flight over it (a course of the player's straight to
        // the end field drops the stop too, far from it).
        private bool AtNextStop(Flight flight, RebaseOrder order) =>
            order.Stops.Count > 0 && flight.Route.Count == order.Stops.Count
            && GeoPoint.DistanceNm(flight.Position, _state.Position(_state.Base(order.Stops[0]))) <= SameNm;

        // Reached a stop: refuelled from its stock, off again in StopHours; short of fuel, another way from here.
        private bool Stop(Flight flight, RebaseOrder order)
        {
            string stop = order.Stops[0];
            BaseStock stock = _state.StockOf(stop);
            double burnt = FullT(flight) * (1 - flight.FuelNm / Math.Max(1, flight.MaxFuelNm));
            if (stock.JetFuelT < burnt || BaseStrikes.RunwayOut(_state, stop))
                return Replot(flight, order, stock.JetFuelT < burnt ? $"{_state.Base(stop).name} short of fuel" : $"{_state.Base(stop).name} runway out");
            stock.JetFuelT -= burnt;
            flight.FuelNm = flight.MaxFuelNm;
            order.Stops.RemoveAt(0);
            order.AtStopId = stop;
            order.OffAt = _state.Now.AddHours(StopHours * BaseStrikes.TurnaroundFactor(_state, stop));
            _state.Tell(flight.SideId, $"{flight.Name} stopped at {_state.Base(stop).name} for fuel: flies on to {_state.Base(order.ToId).name} at {TimeText.At(order.OffAt, _state.Now)}.",
                MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
            return true;
        }

        // The way planned again from where it is.
        private bool Replot(Flight flight, RebaseOrder order, string why)
        {
            string at = order.AtStopId;
            order.AtStopId = null;
            int ahead = order.Stops.Count;
            if (Plot(flight, order, at) && NoteStops(flight, order, ahead))
                _state.Tell(flight.SideId, $"{flight.Name}'s way to {_state.Base(order.ToId).name} changed ({why}): {WayText(order)}.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
            else if (order == flight.Hops)
                HomeByStops(flight, why, at);
            else
                Stranded(flight, why);
            return true;
        }

        // (An airlift out to its field planned again: its load's stops (AirliftLoad.Stops, Airlift.Unload's last stop) those
        // it has passed and the new ones ahead (`ahead`: how many were ahead before). Always true.
        private static bool NoteStops(Flight flight, RebaseOrder order, int ahead)
        {
            if (order != flight.Hops || flight.Returning || flight.Airlift is not AirliftLoad load || order.ToId != load.FieldId)
                return true;
            List<string> passed = load.Stops.Take(Math.Max(0, load.Stops.Count - ahead)).ToList();
            load.Stops.Clear();
            load.Stops.AddRange(passed);
            load.Stops.AddRange(order.Stops);
            return true;
        }

        // No way on: it lands at the nearest field of ours (AirOperations.Land: based there). (`lead`: the line's start, said otherwise.)
        private void Stranded(Flight flight, string why, string lead = null)
        {
            string to = ToName(flight.Rebase);
            flight.Rebase = null;
            flight.Route.Clear();
            string field = _air.NearestField(flight);
            _air.ReturnToBase(flight, why, field, quiet: true, diverted: true);
            if (flight.Returning)
                _state.Tell(flight.SideId, $"{lead ?? $"{flight.Name} can't reach {to} ({why})"}: landing at {_state.Base(flight.LandingBaseId).name}.",
                    MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
        }

        // --- To a carrier (decks and fields) -------------------------------------------------------------------------------------------

        // Once a step: aboard once within AirOperations.LandingNm of her (Board); aimed again at where it meets her every Missions.ReplanMinutes
        // and as soon as its course is run out (Aim, as her own flights coming home); she sunk or of another side, in port, out of its reach on the
        // fuel it has, or her deck closed by the weather as it gets there: the nearest field of ours (Stranded), told. True when its step is done.
        private bool Steer(Flight flight, RebaseOrder order)
        {
            TaskForce group = null;
            Hull hull = _air.Deck?.HullOf(order.ToHullId, out group);
            if (hull == null || group.SideId != flight.SideId)
            {
                Stranded(flight, $"{ToName(order)} is gone");
                return true;
            }
            if (!group.AtSea)
            {
                Stranded(flight, $"{hull.Name} went into port");
                return true;
            }
            if (GeoPoint.DistanceNm(flight.Position, group.Position) <= AirOperations.LandingNm)
            {
                if (_weather?.DeckClosed(group) == true)
                    Stranded(flight, $"{hull.Name}'s deck closed by the weather");
                else
                    Board(flight, hull);
                return true;
            }
            if ((flight.Route.Count == 0 || (_state.Now - flight.HomeAimedAt).TotalMinutes >= Missions.ReplanMinutes) && !Aim(flight, order, group))
            {
                Stranded(flight, $"{hull.Name} sailed out of its reach");
                return true;
            }
            return false;
        }

        // Its course for where it meets her (CarrierAir.Intercept). False, nothing changed, when that is beyond its fuel, its reserve kept.
        private bool Aim(Flight flight, RebaseOrder order, TaskForce group)
        {
            GeoPoint at = CarrierAir.Intercept(group, flight.Position, flight.SpeedKnots);
            if (GeoPoint.DistanceNm(flight.Position, at) > flight.FuelNm - AirOperations.ReserveNm(flight))
                return false;
            order.AimedAt = at;
            flight.HomeAimedAt = _state.Now;
            flight.Route.Clear();
            flight.Route.Add(new RoutePoint { Point = at, IsWaypoint = true });
            return true;
        }

        // Aboard her: as many as her room for the type holds now (CarrierAir.Room, its own aircraft not counted against it) join her wing
        // (CarrierWings.Give), cooling down as any landed aboard (Hull.Recovering), out of their squadron if they had one (its field's stores
        // target down for them); nothing else comes aboard (unarmed: no weapons; no kit). Any more than her room land at the nearest field of
        // ours, told.
        private void Board(Flight flight, Hull hull)
        {
            string type = flight.UnitIni, name = _catalog.DisplayName(type);
            int n = Math.Min(flight.Airframes.Count, _air.Deck.Room(hull, type, flight));
            if (n <= 0)
            {
                Stranded(flight, $"{hull.Name} has no room for the {name} any more");
                return;
            }
            bool all = n == flight.Airframes.Count;
            _air.Deck.Board(all ? flight : _air.SplitOff(flight, flight.Airframes.Skip(flight.Airframes.Count - n).ToList(), null), hull);
            _state.Tell(flight.SideId, $"{flight.Name} landed aboard {hull.Name}: {n} {name} join her wing.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
            if (!all)
                Stranded(flight, $"room aboard {hull.Name} for {n} only", $"{flight.Name}: no room aboard {hull.Name} for the other {flight.Airframes.Count} {name}");
        }

        // Where a rebase is bound, by name: the field's, or the carrier's (hers as she was named when sent, once she is gone).
        public string ToName(RebaseOrder order)
        {
            if (order == null)
                return "";
            if (order.ToHullId == 0)
                return _state.Base(order.ToId)?.name ?? order.ToId;
            return _air.Deck?.HullOf(order.ToHullId, out _)?.Name ?? order.ToName;
        }

        // Its course set for the best way from where it is (`fromId`: the field it is at, if any), the first leg on the fuel it has. False when there is none.
        // ((Decks and fields) To a carrier: aimed at where it meets her, one leg; false with her gone, in port or out of reach.)
        private bool Plot(Flight flight, RebaseOrder order, string fromId)
        {
            if (order.ToHullId != 0)
            {
                TaskForce group = null;
                Hull hull = _air.Deck?.HullOf(order.ToHullId, out group);
                return hull != null && group.SideId == flight.SideId && group.AtSea && Aim(flight, order, group);
            }
            double fuelT = FullT(flight), leg = LegNm(flight.UnitIni);
            if (_state.OwnerOf(order.ToId) != flight.SideId || Closed(order.ToId))
                return false;
            double firstLeg = Math.Min(leg, flight.FuelNm - AirOperations.ReserveNm(flight));
            // (An airlift's way (Flight.Hops: never its Rebase), its stops keeping their reserve: StopOk.)
            bool lift = order != flight.Rebase;
            Func<BaseDefinition, bool> stop = b => StopOk(b, fuelT, lift);
            Dictionary<string, Way> ways = Ways(flight.SideId, flight.Position, fromId, firstLeg, leg, stop);
            // (An airlift out to the field it serves: by a last stop from which the round trip fits, LiftWay.)
            List<BaseDefinition> stops = order != flight.Rebase && flight.Airlift != null && !flight.Returning && order.ToId == flight.Airlift.FieldId
                ? LiftWay(ways, flight.Position, _state.Base(order.ToId), firstLeg, leg, RoundNm(flight.UnitIni), stop)
                : ways.TryGetValue(order.ToId, out Way way) ? StopsOf(way) : null;
            if (stops == null)
                return false;
            order.Stops.Clear();
            order.Stops.AddRange(stops.Select(s => s.id));
            flight.Route.Clear();
            foreach (string id in order.Stops)
                flight.Route.Add(new RoutePoint { Point = _state.Position(_state.Base(id)), IsWaypoint = true, Stop = true });
            flight.Route.Add(new RoutePoint { Point = _state.Position(_state.Base(order.ToId)), IsWaypoint = true });
            return true;
        }

        // Whether its course is still the rebase's: the stops left and the field at the end, the next one perhaps just reached.
        private bool OnCourse(Flight flight, RebaseOrder order)
        {
            // ((Decks and fields) To a carrier: its last aim at her, or run out there: Steer aims it again.)
            if (order.ToHullId != 0)
                return flight.Route.Count == 0 || flight.Route.Count == 1 && order.AimedAt is GeoPoint aim && GeoPoint.DistanceNm(flight.Route[0].Point, aim) <= SameNm;
            int reached = order.Stops.Count + 1 - flight.Route.Count;
            if (reached < 0 || reached > 1 || reached == 1 && order.AtStopId != null || reached == 1 && order.Stops.Count > 0 && !AtNextStop(flight, order))
                return false;
            for (int i = 0; i < flight.Route.Count; i++)
            {
                string id = i + reached < order.Stops.Count ? order.Stops[i + reached] : order.ToId;
                if (GeoPoint.DistanceNm(flight.Route[i].Point, _state.Position(_state.Base(id))) > SameNm)
                    return false;
            }
            return true;
        }

        // Why a field on its way ahead can no longer be used; null when it can.
        private string Trouble(string sideId, string id) =>
            _state.OwnerOf(id) != sideId ? $"{_state.Base(id).name} fell to the enemy" : Closed(id) ? ClosedName(_state.Base(id)) : null;

        // --- An airlift's hops ---------------------------------------------------------------------------------------------------------
        // ((Airlifts base-hop like rebasing: in Atlantic 1972 transports could not
        // reach Europe otherwise) A transport flight (Sim/Airlift) beyond one leg of its field flies to the field it serves by a rebase's way, and home by one:
        // the same stops (Ways, StopOk), an hour refuelling at each from its stock (Stop), the same trouble on the way (Replot). Its way is
        // Flight.Hops, not Flight.Rebase: it stays an airlift, armed with its load, met as any (no Unarmed), never "rebasing".)

        // The ways `count` transports of a type fly from their field `fromId` by a rebase's rule (each leg within LegNm of the type's fuel load; a
        // stop a field of ours open to take off from, with jet fuel for a full load of the flight and a quarter of its own target (LiftKeepShare)
        // left after it, StopOk), worked out once at the call for every field (Sim/
        // Airlift: once a planning or a listing for each fleet's transports, never per step); for a field, the stops of the airlift's way (LiftWay;
        // none: direct), null when there is none.
        public Func<BaseDefinition, List<BaseDefinition>> HopsFrom(string sideId, string fromId, string unitIni, int count)
        {
            LoadoutSpec loadout = _catalog.Aircraft(unitIni) == null ? null : LoadoutOf(unitIni);
            if (loadout == null || count < 1 || _state.Base(fromId) is not BaseDefinition from)
                return _ => null;
            double leg = LegNm(unitIni), fuelT = count * loadout.FuelKg / 1000;
            GeoPoint start = _state.Position(from);
            Func<BaseDefinition, bool> stop = b => StopOk(b, fuelT, lift: true);
            Dictionary<string, Way> ways = Ways(sideId, start, fromId, leg, leg, stop);
            return field => LiftWay(ways, start, field, leg, leg, RoundNm(unitIni), stop);
        }

        // ((The way whose last stop makes the round trip fit is preferred) An airlift's way to `field` among `ways`: by a last stop
        // from which there and back fits its fuel (RoundNm: no fuel drawn at the field, Airlift.Unload; an aviation-fuel lift leaves all it brings),
        // the fewest stops then the fewest miles, that stop one it may take off from (`stop`); straight there if the field itself is that near
        // (`firstLegNm`: on the fuel it has). None such: REBASE's way (the fewest stops; Airlift.LegOk then asks the field for the fuel home). Null:
        // no way at all.
        private List<BaseDefinition> LiftWay(Dictionary<string, Way> ways, GeoPoint start, BaseDefinition field, double firstLegNm, double legNm, double roundNm,
                                             Func<BaseDefinition, bool> stop)
        {
            GeoPoint at = _state.Position(field);
            double last = Math.Min(legNm, roundNm);
            if (GeoPoint.DistanceNm(start, at) <= Math.Min(firstLegNm, last))
                return new List<BaseDefinition>();
            Way best = null;
            double bestNm = 0;
            foreach (Way way in ways.Values)
            {
                if (way.Field.id == field.id)
                    continue;
                double nm = GeoPoint.DistanceNm(_state.Position(way.Field), at);
                if (nm > last || !stop(way.Field))
                    continue;
                double total = way.Nm + nm;
                if (best == null || way.Legs < best.Legs || way.Legs == best.Legs && total < bestNm)
                {
                    best = way;
                    bestNm = total;
                }
            }
            if (best != null)
            {
                List<BaseDefinition> stops = StopsOf(best);
                stops.Add(best.Field);
                return stops;
            }
            return ways.TryGetValue(field.id, out Way plain) ? StopsOf(plain) : null;
        }

        // The longest last leg there and back on a full tank, its reserve kept (as Airlift.LegOk's round trip).
        private double RoundNm(string unitIni) =>
            _catalog.Aircraft(unitIni) is AircraftSpec spec && LoadoutOf(unitIni) is LoadoutSpec loadout ? spec.RangeNm(loadout) * (1 - AirOperations.ReserveFraction) / 2 : 0;

        // Taking off with its load (AirOperations.TakeOff), an airlift ordered by stops (AirliftLoad.Stops): its way out planned again as a rebase's
        // from its field on its full tank, the stops it takes noted on the load (Airlift.Unload: the fuel for its first leg home). Straight there now
        // (within one leg): as it was sent. (No way at all any more (a stop lost, drained or closed since the order): back to its
        // field at once, told it can't reach the field, its load landed there (AirOperations.Land), not off on a way it can't fly.)
        public void HopOut(Flight flight, string fromId)
        {
            AirliftLoad load = flight.Airlift;
            if (load == null || load.Stops.Count == 0)
                return;
            var order = new RebaseOrder { ToId = load.FieldId };
            if (!Plot(flight, order, fromId))
            {
                _air.ReturnToBase(flight, $"can't reach {_state.Base(load.FieldId).name} any more");
                return;
            }
            if (order.Stops.Count == 0)
                return;
            flight.Hops = order;
            load.Stops.Clear();
            load.Stops.AddRange(order.Stops);
        }

        // Turned home with its way by stops (AirOperations.ReturnToBase first: its load delivered at `fromId`, or its field lost on the way): home to
        // its own field (AirOperations.HomeOf) by stops, planned again from where it is on the fuel it has. True when it flies home so; false (no way
        // by stops: home within one leg, or none) leaves it as ReturnToBase sent it.
        public bool HopHome(Flight flight, string fromId)
        {
            string home = _air.HomeOf(flight)?.BaseId;
            if (!flight.Returning || flight.CarrierHullId != 0 || home == null || home == fromId)
                return false;
            var order = new RebaseOrder { ToId = home };
            var was = new List<RoutePoint>(flight.Route);
            if (!Plot(flight, order, fromId) || order.Stops.Count == 0)
            {
                flight.Route.Clear();
                flight.Route.AddRange(was);
                return false;
            }
            flight.Hops = order;
            flight.LandingBaseId = home;
            // (ReturnToBase found its field beyond its fuel and named a nearer one, ", diverted: <field> not usable": not so, by its stops.)
            int diverted = flight.ReturnReason?.IndexOf(", diverted: ", StringComparison.Ordinal) ?? -1;
            if (diverted >= 0)
                flight.ReturnReason = flight.ReturnReason.Substring(0, diverted);
            return true;
        }

        // Once a step, for a transport flight on its way by stops (AirOperations.UpdateFlight), out to the field it serves or home: its stops as a
        // rebase's (OnTheWay). A course set straight to its field (Battles.TakeUp, after it broke away from a battle): its way planned again from
        // where it is. Sent anywhere else (home on its field lost, while out): its way by stops is over, on the course it has. True when its step
        // is done here.
        public bool Hop(Flight flight)
        {
            RebaseOrder order = flight.Hops;
            string bound = flight.Returning ? flight.LandingBaseId : flight.Airlift?.FieldId;
            bool onWay = order.ToId == bound && flight.Mission == null && flight.BingoTankerId == 0 && flight.MeetingTankerId == 0;
            int ahead = order.Stops.Count;
            if (onWay && !OnCourse(flight, order))
                onWay = flight.Route.Count > 0 && order.AtStopId == null
                        && GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, _state.Position(_state.Base(order.ToId))) <= SameNm
                        && Plot(flight, order, null) && NoteStops(flight, order, ahead);
            if (!onWay)
            {
                flight.Hops = null;
                foreach (RoutePoint point in flight.Route)
                    point.Stop = false;
                return false;
            }
            return OnTheWay(flight, order);
        }

        // No way on by stops (Replot), or its field lost on the way out (Airlift.Update): home, by stops: ReturnToBase quietly
        // (its own field, else the nearest it can reach), its way home by stops from `at` (the stop it is on, already refuelled there: it leaves at
        // once) or from where it is (HopHome), then told as ReturnToBase tells it. Its load aboard if it had not delivered it (landed with it:
        // AirOperations.Land).
        public void HomeByStops(Flight flight, string why, string at)
        {
            flight.Hops = null;
            foreach (RoutePoint point in flight.Route)
                point.Stop = false;
            _air.ReturnToBase(flight, why, quiet: true);
            HopHome(flight, at);
            if (flight.Returning && flight.LandingBaseId != null)
                _state.Tell(flight.SideId, $"{flight.Name} returning to {_state.Base(flight.LandingBaseId).name} ({flight.ReturnReason}).", MessageKind.Air,
                    flight.ReturnReason?.Contains(", diverted: ") == true ? MessageLevel.Notice : MessageLevel.Routine, flight.Position, flight.Id);
        }

        // --- For the panels -------------------------------------------------------------------------------------------------------------

        // The flight line's and the panels' line: "to Hickam AFB · arrives 03:33Z", "to Hickam AFB · refuelling, off again 18:18Z".
        // ((Decks and fields) To a carrier: "to USS Nimitz · steering for her · arrives 14:51Z".)
        public string Line(Flight flight)
        {
            RebaseOrder order = flight.Rebase;
            string to = "to " + ToName(order) + (order.ToHullId != 0 ? " · steering for her" : "");
            if (order.AtStopId != null)
                return $"{to} · refuelling, off again {TimeText.At(order.OffAt, _state.Now)}";
            double[] hours = Movement.HoursToRoutePoints(flight);
            return hours.Length == 0 ? to : $"{to} · arrives {TimeText.At(_state.Now.AddHours(hours[hours.Length - 1]), _state.Now)}";
        }

        // A way's stops in words: "direct", "via Andersen AFB, Kwajalein".
        private string WayText(RebaseOrder order) =>
            order.Stops.Count == 0 ? "direct" : "via " + string.Join(", ", order.Stops.Select(s => _state.Base(s).name));

        // --- The ways -------------------------------------------------------------------------------------------------------------------

        private sealed class Way
        {
            public BaseDefinition Field;
            public Way Before;
            public int Legs;
            public double Nm;
        }

        private IEnumerable<BaseDefinition> Fields(string sideId) =>
            _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == sideId);

        // The best way to every field of the side from `from` (not by `fromId`, the field it is at): the fewest legs, then the fewest miles; the
        // first leg at most `firstLegNm`, the others `legNm`, on from a field only where `stop` allows. A click's or a replanning's work: a few dozen fields.
        private Dictionary<string, Way> Ways(string sideId, GeoPoint from, string fromId, double firstLegNm, double legNm, Func<BaseDefinition, bool> stop)
        {
            List<BaseDefinition> fields = Fields(sideId).Where(b => b.id != fromId).ToList();
            var best = new Dictionary<string, Way>();
            var done = new HashSet<string>();
            void Reach(Way before, GeoPoint at, double most)
            {
                foreach (BaseDefinition field in fields)
                {
                    double nm = GeoPoint.DistanceNm(at, _state.Position(field));
                    if (nm > most || done.Contains(field.id))
                        continue;
                    int legs = (before?.Legs ?? 0) + 1;
                    double total = (before?.Nm ?? 0) + nm;
                    if (!best.TryGetValue(field.id, out Way known) || legs < known.Legs || legs == known.Legs && total < known.Nm)
                        best[field.id] = new Way { Field = field, Before = before, Legs = legs, Nm = total };
                }
            }
            Reach(null, from, firstLegNm);
            while (true)
            {
                Way next = best.Values.Where(w => !done.Contains(w.Field.id)).OrderBy(w => w.Legs).ThenBy(w => w.Nm).FirstOrDefault();
                if (next == null)
                    return best;
                done.Add(next.Field.id);
                if (stop(next.Field))
                    Reach(next, _state.Position(next.Field), legNm);
            }
        }

        private static List<BaseDefinition> StopsOf(Way way)
        {
            var stops = new List<BaseDefinition>();
            for (Way w = way.Before; w != null; w = w.Before)
                stops.Insert(0, w.Field);
            return stops;
        }

        private double FullT(Flight flight) => flight.Airframes.Count * _catalog.Aircraft(flight.UnitIni).Loadout(flight.LoadoutName).FuelKg / 1000;

        private bool Closed(string id) => _weather?.FieldClosed(id) == true;

        private string ClosedName(BaseDefinition field) => $"{field.name} closed";

        // ((Stops were drained with no reserve) An airlift's stop (`lift`) keeps at least a quarter of its own aviation-fuel target
        // after a full load of the flight is drawn there (LiftKeepShare); a rebase's needs only the full load. (Not half: Hold
        // the Gap's fields start at 40 to 55 % of their targets, so half closed every stop at the start and Europe was out of reach again.)
        public const double LiftKeepShare = 0.25;

        private bool StopOk(BaseDefinition field, double fuelT, bool lift = false) =>
            !Closed(field.id) && !BaseStrikes.RunwayOut(_state, field.id)
            && _state.StockOf(field.id).JetFuelT - fuelT >= (lift ? LiftKeepShare * _state.TargetOf(field.id).JetFuelT : 0);

        private string WhyNot(BaseDefinition field, double fuelT) =>
            Closed(field.id) ? ClosedName(field) : BaseStrikes.RunwayOut(_state, field.id) ? $"{field.name} runway out" : $"{field.name} short of fuel";
    }
}
