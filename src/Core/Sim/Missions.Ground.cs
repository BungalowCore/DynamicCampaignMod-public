using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.4: the mission is given while the flight is still on the ground, arming or already armed, and it flies it the
    // moment it is armed) A flight armed in AIR OPS (READY or LAUNCH) is given its mission from the MISSION panel while still on the ground,
    // through a stand-in (StandIn): a Flight that is never in CampaignState.Flights, at its field's place or its carrier's, on a full tank of
    // its loadout, with its aircraft and weapons, so that every check the panel and the missions make for a flight just off the ground counts
    // from there (reach, Transit, On station, a deck's rules, the refusals). The order is kept on the pending flight (PendingFlight.Order,
    // OrderRelieved): the flight then takes off by itself once armed (LaunchWhenReady), at once if it is armed already. As it takes off
    // (AirOperations.TakeOff, CarrierAir.TakeOff) the order is checked again with a fresh stand-in (OrderStillRefused): refused, the flight stays
    // armed and held, its order dropped, told once; else the order is given to the flight in the air through the same public order as the
    // panel's (FlyOrder), so its route, relief and refusals are the real ones.
    // The orders a flight on the ground takes (GroundKinds): a combat air patrol, a search, a lane's cover, a group's cover, a strike on a base, a
    // rail target or a land site, a tanker's station; never one for a pending flight that has its job already (GroundRefused).
    internal sealed partial class Missions
    {
        private static readonly MissionKind[] GroundKinds =
        {
            MissionKind.Cap, MissionKind.Search, MissionKind.Cover, MissionKind.StrikeBase, MissionKind.StrikeRail, MissionKind.StrikeSite, MissionKind.TankerStation,
        };

        // The stand-ins made, by their pending flight's id: one object while its flight is pending, so the MISSION panel and the map's pick keep
        // it by reference (MissionPick.Mover, DraftMover); dropped once the flight is gone.
        private readonly Dictionary<int, Flight> _standIns = new Dictionary<int, Flight>();
        // A take-off's check (OrderStillRefused): the order's own refusals asked, nothing stored, nothing launched.
        private bool _checking;
        // The order given to the flight just off the ground (FlyOrder): told as its take-off line, not as a line of its own.
        private bool _quiet;

        // The stand-in for a pending flight, made again from it now (its aircraft, weapons, place and order); null when it is gone or its field
        // or carrier is. (Made again only where it is used: the MISSION panel's rebuild, AIR OPS' timed build, an order given or checked;
        // never in a per-frame check (GroundRefused reads the pending flight itself).)
        public Flight StandIn(PendingFlight pending)
        {
            List<int> stale = null;
            foreach (KeyValuePair<int, Flight> kept in _standIns)
                if (!_state.PendingFlights.Contains(kept.Value.OnGround))
                    (stale ??= new List<int>()).Add(kept.Key);
            if (stale != null)
                foreach (int id in stale)
                    _standIns.Remove(id);
            if (pending == null || !_state.PendingFlights.Contains(pending))
                return null;
            if (!_standIns.TryGetValue(pending.Id, out Flight flight) || flight.OnGround != pending)
                _standIns[pending.Id] = flight = new Flight { Id = pending.Id, OnGround = pending };
            AircraftSpec aircraft = Catalog?.Aircraft(pending.UnitIni);
            LoadoutSpec loadout = aircraft?.Loadout(pending.LoadoutName);
            if (pending.CarrierHullId != 0)
            {
                CarrierAir deck = Air?.Deck;
                TaskForce carrier = null;
                Hull hull = deck?.HullOf(pending.CarrierHullId, out carrier);
                if (hull == null)
                    return null;
                flight.SideId = carrier.SideId;
                flight.Position = carrier.Position;
                flight.FuelNm = flight.MaxFuelNm = loadout == null ? 0 : deck.DeckRangeNm(hull, pending.UnitIni, loadout);
            }
            else
            {
                Squadron squadron = _state.Squadron(pending.SquadronId);
                BaseDefinition field = squadron == null ? null : _state.Base(squadron.BaseId);
                if (field == null)
                    return null;
                flight.SideId = squadron.SideId;
                flight.Position = _state.Position(field);
                flight.FuelNm = flight.MaxFuelNm = loadout == null ? 0 : aircraft.RangeNm(loadout);
            }
            flight.Name = pending.Callsign;
            flight.SquadronId = pending.SquadronId;
            flight.CarrierHullId = pending.CarrierHullId;
            flight.UnitIni = pending.UnitIni;
            flight.LoadoutName = pending.LoadoutName;
            flight.SpeedKnots = aircraft?.CruiseKnots ?? 0;
            flight.Airframes.Clear();
            flight.Airframes.AddRange(pending.Airframes);
            flight.AircraftAtTakeOff = pending.Airframes.Count;
            flight.Weapons.Clear();
            foreach (var weapon in pending.Weapons)
                flight.Weapons[weapon.Key] = weapon.Value;
            // (A tanker's load, as it will take it up: Tankers.TakeUp, without emptying its aircraft.)
            flight.TankerFuelT = pending.Airframes.Sum(a => a.TankerFuelT);
            flight.Mission = pending.Order;
            flight.Route.Clear();
            return flight;
        }

        // Why a pending flight can't be given an order on the ground (null: it can): one with its job already (a relief, an alert line's, a front
        // support's, a rebase, an airlift, one of his commanders'), not the player's, while the lessons run one AIR OPS wouldn't let him launch
        // (Lessons.RefusedGround, LAUNCH's own gate), or in Career one outside his post. (Asked each frame while a map pick runs for it
        // (OrdersMenu.CanTakeMission): it reads the pending flight itself and allocates nothing on the way to "it can"; the stand-in is not made.)
        public string GroundRefused(PendingFlight pending)
        {
            if (pending == null || !_state.PendingFlights.Contains(pending))
                return "That flight is no longer on the ground.";
            if (pending.StationId != 0 || pending.AlertLineId != 0 || pending.FrontSupportId != 0 || pending.Rebase != null || pending.Airlift != null || pending.Commanded)
                return $"{pending.Callsign} has its job already: it takes off on it by itself.";
            TaskForce carrier = null;
            Squadron squadron = null;
            if (pending.CarrierHullId != 0)
            {
                if (Air?.Deck == null || Air.Deck.HullOf(pending.CarrierHullId, out carrier) == null)
                    return "That flight is not ours.";
            }
            else if ((squadron = _state.Squadron(pending.SquadronId)) == null)
                return "That flight is not ours.";
            if (!_state.IsPlayerSide(carrier?.SideId ?? squadron.SideId))
                return "That flight is not ours.";
            if (Lessons.RefusedGround(_state, pending) is string locked)
                return locked;
            if (carrier != null ? !Career.Commands(_state, carrier) : !Career.CommandsSquadron(_state, squadron))
                return (carrier != null ? Career.OutsideText(_state, carrier) : Career.OutsideBaseText(_state, squadron.BaseId)) ?? $"{pending.Callsign} can't be given orders now.";
            return null;
        }

        // AssignFlight's way for a stand-in: the order kept on its pending flight, which takes off by itself once armed; at once when it is armed
        // already (a combat air patrol, search or cover once Relieved has its tick).
        private string OrderOnGround(Flight standIn, PendingFlight ground, GroupMission mission)
        {
            if (_checking)
                return null;
            if (GroundRefused(ground) is string refused)
                return refused;
            if (!GroundKinds.Contains(mission.Kind))
                return $"{standIn.Name} can be given that mission once it is airborne.";
            ground.Order = mission;
            ground.OrderRelieved = false;
            ground.LaunchWhenReady = true;
            standIn.Mission = mission;
            if (!Relievable(mission.Kind))
                TakeOffIfArmed(ground);
            return null;
        }

        // The kinds that come through Relieved (Cap, Search with a lane's cover, Cover).
        private static bool Relievable(MissionKind kind) => kind == MissionKind.Cap || kind == MissionKind.Search || kind == MissionKind.Cover;

        // (An armed, held flight given a mission takes off at once on it) Armed already: off now (AirOperations.Launch;
        // with its runway out or its deck closed it waits armed with its order, as LAUNCH does).
        private void TakeOffIfArmed(PendingFlight ground)
        {
            if (ground.ReadyAt <= _state.Now && _state.PendingFlights.Contains(ground))
                Air?.Launch(ground);
        }

        // The MISSION panel's "Clear the order": the flight waits armed on the ground for orders, as after READY.
        public void ClearOrder(Flight standIn)
        {
            if (!(standIn?.OnGround is PendingFlight ground))
                return;
            ground.Order = null;
            ground.OrderRelieved = false;
            ground.LaunchWhenReady = false;
            standIn.Mission = null;
        }

        // As it takes off: why its order can no longer be flown (the order's own refusal, as the panel would give it from its field or carrier
        // now), null when it can.
        // (Its post or the lessons changed since the order: asked first, in the Notice's own words.)
        public string OrderStillRefused(PendingFlight pending)
        {
            if (pending?.Order == null)
                return null;
            if (GroundRefused(pending) != null)
                return "you can no longer order its field or carrier";
            Flight standIn = StandIn(pending);
            if (standIn == null)
                return "its field or carrier is gone";
            _checking = true;
            try
            {
                return Give(standIn, pending.Order, pending.OrderRelieved);
            }
            finally
            {
                _checking = false;
            }
        }

        // The flight just off the ground given its order, through the panel's own public order: what it is doing now (Describe: its take-off
        // line names it; "" when it has none left, a strike over at once: the line then ends after its loadout), or null when it could not be given
        // (then it holds for orders as any other).
        public string FlyOrder(Flight flight, PendingFlight pending)
        {
            if (pending?.Order == null)
                return null;
            string refused;
            _quiet = true;
            try
            {
                refused = Give(flight, pending.Order, pending.OrderRelieved);
            }
            finally
            {
                _quiet = false;
            }
            return refused != null ? null : Describe(flight) ?? "";
        }

        // An order kept on a pending flight given again (to its stand-in for a check, to the flight once in the air).
        private string Give(Flight flight, GroupMission order, bool relieved)
        {
            switch (order.Kind)
            {
                case MissionKind.Cap:
                    return Cap(flight, order.Point, relieved, order.Area);
                // (A target gone or in port said plainly, for the Notice: AirOpsList.OrderDroppedText.)
                case MissionKind.Search when order.SegmentId != null:
                    return Lanes?.Network.Segment(order.SegmentId) == null ? "the lane it was to cover is gone" : CoverLane(flight, order.SegmentId, relieved);
                case MissionKind.Search:
                    return Search(flight, order.Point, order.AreaNm, relieved, order.Area);
                case MissionKind.Cover:
                    TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId);
                    return group == null || group.Ships.Count == 0 ? "the group it was to cover is gone" : !group.AtSea ? $"{group.Name} is in port" : Cover(flight, group, relieved);
                case MissionKind.StrikeBase:
                    return _state.Base(order.BaseId) is BaseDefinition target ? StrikeBase(flight, target) : "its target is gone";
                case MissionKind.StrikeRail:
                    return StrikeRail(flight, order.RailNodeId);
                case MissionKind.StrikeSite:
                    return StrikeSite(flight, order.SiteOrderId);
                case MissionKind.TankerStation:
                    return TankerStation(flight, order.Point);
                default:
                    return $"{flight.Name} can be given that mission once it is airborne.";
            }
        }
    }
}
