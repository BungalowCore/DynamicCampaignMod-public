using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Standing orders the player gives a task force (its MISSION panel, the area clicked on the map), carried out every step
    // through the same orders as a course (Orders.SetCourse):
    // - Patrol: round a box its half side (AreaOf) each side of the point (its four corners, from the nearest), again and again; the box
    //   as large as the player chose (0.18.2: the MISSION panel's sizes, Sizes; AreaOf);
    // - Hunt: the same, but it sails for the nearest enemy group its side has seen lately within its reach of the point
    //   (HuntNm for the usual box, in proportion to the box: ReachOf)
    //   (Quarry: under its rules, AvoidContact hunts nothing; not an enemy it has just
    //   avoided; not one it didn't find where it went), re-aimed as that moves ReplotNm; back to patrolling once none is
    //   left;
    // - Escort: with a convoy of ours to its destination, keeping StationNm ahead of it on its course; over when the
    //   convoy has arrived or is gone.
    // - Follow (0.20: the right-click menu on another of our groups at sea): keeping FollowNm astern of it (on the
    //   side it is on while the other holds); over when it is in port or gone;
    // - Rendezvous: sailing to meet it (aimed where it will be, again as that moves), holding once within MeetNm;
    // - Invade (0.20: right-click the port to invade from the sea): sailing for an enemy port, then waiting
    //   within Invasions.InvadeNm of it while its battalions fight ashore (rework I4/G3b; an older hold under way finishes
    //   after InvadeHours: Invasions.Hold): it is ours once its defenders are down; over if the force falls short of the
    //   battalions it needs (ships sunk), or the port is ours already;
    // - Join: the same, then the two wait for the player to sort their ships out (CampaignState.PendingMerge, the clock
    //   stopped): merge all into the other (Orders.MergeAll), or move some each way (Orders.MoveShips).
    // - Replenish (0.22: replenishment ships give to fleets at sea, like merge/follow): a group with replenishment ships
    //   keeps AlongsideNm astern of another (as Follow); within MeetNm their loads give it what it lacks, hour by hour
    //   (Logistics.ReplenishAtSea), which ends it.
    // And a flight's (0.19.1: air patrol missions; 0.24: relieved when the player keeps them so, Sim/Reliefs):
    // - Cap: round a circle CapOrbitNm out from the point, again and again (combat air patrol);
    // - Cover: the same round one of our groups at sea, following it (re-centred once it has moved CoverReplotNm); over
    //   when it is in port or gone: home;
    // - Search: round a box, as a patrol (patrol and ASW aircraft: their sensors search it).
    //   Its legs are flown straight (not a course to a point, which near one of our fields would mean landing there).
    //   Over at bingo fuel or with its weapons spent (AirOperations sends it home: Returning).
    // And a tanker's (0.22 R5: the KC-10 works the same way as the supply ships, but only to refuel aircraft; Sim/Tankers):
    // - Refuel: flying to another flight of ours (aimed where it will be, again every step: flights fly straight) and, within
    //   Tankers.MeetNm, filling its tanks from its load (Tankers.Give); then holding there, or home once its load is given;
    // - TankerStation: round a circle CapOrbitNm out from the point (as Cap); on station, any flight of ours below
    //   Tankers.TopUpShare of its fuel within Tankers.ServeNm of the point tanks, the lowest first; home once its load is given.
    // (0.24: custom patrol routes) Patrol, Hunt, Cap and Search can go round an area the player drew (GroupMission.Area,
    // Sim/DrawnAreas) instead of the square: its corners in their order, from the nearest, again and again (a ship to the nearest
    // water for a corner on land); a hunt closes with enemies inside it or within DrawnAreas.MarginNm of its edge; its corners
    // can be dragged on the map (Redraw), a relieved patrol's relief flying the same area.
    // A plain course (a right-click on the map, a dragged waypoint) ends the mission (Cancel); End mission stops it (End).
    internal sealed partial class Missions
    {
        public const double AreaNm = 40, HuntNm = 120, ReplotNm = 10, StationNm = 2, CapOrbitNm = 15, CoverReplotNm = 10;
        public const double FollowNm = 5, MeetNm = 5;
        // The box sizes offered (half sides, nm: 40, 80, 160 and 300 nm across), AreaNm the usual one.
        public static readonly double[] Sizes = { 20, AreaNm, 80, 150 };

        public static double AreaOf(GroupMission m) => m.AreaNm > 0 ? m.AreaNm : AreaNm;

        public static double ReachOf(GroupMission m) => AreaOf(m) * HuntNm / AreaNm;
        // Hunting: a contact whose position may be off by more than FreshNm isn't chased; one gone to (within ArrivedNm)
        // and not found there isn't chased again for SearchedHours ((rework A) 1 h, 6 h before: groups sail 6x on the map,
        // Movement.ShipMapFactor).
        public const double FreshNm = 20, ArrivedNm = 3, SearchedHours = 6 / Movement.ShipMapFactor;

        private readonly CampaignState _state;
        private readonly Orders _orders;
        private readonly Func<string, SideView> _view;
        private readonly Invasions _invasions;

        public Missions(CampaignState state, Orders orders, Func<string, SideView> view, Invasions invasions)
        {
            _invasions = invasions;
            _state = state;
            _orders = orders;
            _view = view;
        }

        // (0.24: custom patrol routes) Given `area` (the corners of an area drawn on the map, DrawnAreas), the mission goes round
        // its edge, corner to corner, instead of the square round `point`: its point is then the area's centre, its AreaNm the half
        // side of a square of its size. Null `area`: the square.
        private static GroupMission Over(GroupMission mission, List<GeoPoint> area)
        {
            if (area != null)
            {
                List<GeoPoint> corners = DrawnAreas.Continuous(area);
                mission.Area = corners;
                mission.Point = DrawnAreas.Centre(corners);
                mission.AreaNm = DrawnAreas.HalfSideNm(corners);
            }
            return mission;
        }

        private static string AreaRefused(List<GeoPoint> area) => area == null ? null : DrawnAreas.Refused(area);

        public string Patrol(TaskForce taskForce, GeoPoint point, double areaNm = AreaNm, List<GeoPoint> area = null) =>
            AreaRefused(area) ?? Assign(taskForce, Over(new GroupMission { Kind = MissionKind.Patrol, Point = point, AreaNm = areaNm }, area));

        public string Hunt(TaskForce taskForce, GeoPoint point, double areaNm = AreaNm, List<GeoPoint> area = null) =>
            AreaRefused(area) ?? Assign(taskForce, Over(new GroupMission { Kind = MissionKind.Hunt, Point = point, AreaNm = areaNm }, area));

        // (0.24: auto air patrol) A Cap, Cover or Search given `relieved` (the MISSION panel's "Keep relieved") makes a station
        // (Sim/Reliefs; set by CampaignSim; none without it): its base arms an exact copy to take over as the flight turns home.
        public Reliefs Reliefs;

        // (0.24: the E-2C may Cover a group, Search an area, Fly here, but no CAP; 0.25: CAP for a type with an air-to-air loadout,
        // not the E-2C) What a carrier's flight may not fly: a combat air patrol, the E-2C's or a type's with no air-to-air
        // loadout (an A-6E, an S-3A: CarrierAir.MayCap). (A strike on a base, now allowed from a deck: BaseStrikes.Refused, as a field's.)
        private string DeckRefused(Flight flight, MissionKind kind)
        {
            if (flight.CarrierHullId == 0 || kind != MissionKind.Cap || Catalog == null || CarrierAir.MayCap(Catalog, flight.UnitIni))
                return null;
            AircraftSpec spec = Catalog.Aircraft(flight.UnitIni);
            if (spec != null && CarrierAir.IsAew(spec))
                return $"{flight.Name} is an early-warning aircraft: it covers a group or searches an area, no combat air patrol.";
            // (0.25, item 2) The strike named only for a type that has a strike loadout (BaseStrikes.StrikeLoadout: not an EA-6B).
            bool strikes = spec != null && spec.Loadouts.Any(l => BaseStrikes.StrikeLoadout(l.Name));
            return $"{flight.Name} ({Catalog.DisplayName(flight.UnitIni)}) has no air-to-air loadout: no combat air patrol from a deck. It covers a group or searches an area"
                   + (strikes ? "; armed to strike, it strikes a base." : ".");
        }

        private string Relieved(Flight flight, string refused, bool relieved)
        {
            // ((1.0.4, Missions.Ground) A flight still on the ground: the tick kept on its order, the station begun as it takes off; off now if armed.)
            if (refused == null && flight.OnGround is PendingFlight ground)
            {
                if (!_checking)
                {
                    ground.OrderRelieved = relieved;
                    TakeOffIfArmed(ground);
                }
                return null;
            }
            // ((1.0.4: one line) An order given on the ground flown at take-off: its station named in the take-off line instead.)
            if (refused == null && relieved)
                Reliefs?.Begin(flight, quiet: _quiet);
            return refused;
        }

        // (0.25, audit F18) Kept relieved, the patrol must be within a relief's reach of the flight's field or carrier (Reliefs.Unreachable):
        // else the order is refused, nothing changed (unticked, it flies it once).
        private string ReachRefused(Flight flight, GeoPoint point, bool relieved) =>
            relieved && Reliefs?.Unreachable(flight, point) is string why ? $"{flight.Name} can't be kept relieved there: {why}. Untick Keep relieved to fly it once." : null;

        // Where a patrol over `area` (or round `point`) is centred (Over).
        private static GeoPoint CentreOf(GeoPoint point, List<GeoPoint> area) => area == null ? point : DrawnAreas.Centre(DrawnAreas.Continuous(area));

        // The flight on a station, or its relief flying out to it, has the order of a relieved patrol (shown "(relieved)").
        public bool IsRelieved(Mover mover) =>
            mover?.Mission is GroupMission m && m.StationId != 0 && _state.ReliefStations.Any(s => s.Id == m.StationId);

        // (Rework N5) Why a Cover lane station ends when its segment is gone (Reliefs.End's "why": lower case, no stop).
        public const string LaneGone = "the lane it covered is gone";

        // A relief flight takes over its station's patrol: the same kind, point or area and group, carrying the station's tag.
        public string Relieve(Flight flight, ReliefStation station)
        {
            GroupMission template = station.Mission;
            // ((Rework N5, N4's leftover) A Cover lane station whose segment is gone (the lane redrawn, its base lost): refused, so the station
            // ends (Reliefs.Adopt) instead of launching reliefs at a lane that no longer exists.)
            if (template.SegmentId != null && Lanes != null && Lanes.Network.Segment(template.SegmentId) == null)
                return LaneGone;
            var mission = new GroupMission { Kind = template.Kind, Point = template.Point, AreaNm = template.AreaNm, TargetId = template.TargetId, StationId = station.Id,
                Area = template.Area?.ToList(), SegmentId = template.SegmentId };
            if (mission.Kind == MissionKind.Cover && _state.Mover(mission.TargetId) is TaskForce group)
                mission.Point = group.Position;
            return AssignFlight(flight, mission);
        }

        // (Its orbit drawn as a box of CapOrbitNm to the corners: AreaNm.)
        // (0.24) Over a drawn `area`, the fighters fly its edge (see Over).
        public string Cap(Flight flight, GeoPoint point, bool relieved = false, List<GeoPoint> area = null) =>
            AreaRefused(area) ?? DeckRefused(flight, MissionKind.Cap) ?? ReachRefused(flight, CentreOf(point, area), relieved)
            ?? Relieved(flight, AssignFlight(flight, Over(new GroupMission { Kind = MissionKind.Cap, Point = point, AreaNm = CapOrbitNm / Math.Sqrt(2) }, area)), relieved);

        public string Search(Flight flight, GeoPoint point, double areaNm = AreaNm, bool relieved = false, List<GeoPoint> area = null) =>
            AreaRefused(area) ?? ReachRefused(flight, CentreOf(point, area), relieved)
            ?? Relieved(flight, AssignFlight(flight, Over(new GroupMission { Kind = MissionKind.Search, Point = point, AreaNm = areaNm }, area)), relieved);

        // (0.24: custom patrol routes, whose corners can be dragged on the map to change the area) The area of a patrol, hunt,
        // combat air patrol or search of the player's that goes round a drawn area (or a square, which becomes one) changed to `area`:
        // the round plotted again at once. A relieved patrol's station and its other flight take the new area too, so that the relief
        // flies it. Null when done; else why not (nothing changed).
        public string Redraw(Mover mover, List<GeoPoint> area)
        {
            GroupMission m = mover?.Mission;
            if (m == null || m.Kind != MissionKind.Patrol && m.Kind != MissionKind.Hunt && m.Kind != MissionKind.Cap && m.Kind != MissionKind.Search)
                return "It has no area to change.";
            if (DrawnAreas.Refused(area) is string unfit)
                return unfit;
            GeoPoint point = m.Point;
            double areaNm = m.AreaNm;
            List<GeoPoint> before = m.Area;
            int target = m.TargetId;
            GeoPoint? aimed = m.AimedAt;
            List<RoutePoint> route = mover.Route.ToList();
            Over(m, area);
            m.TargetId = 0;
            m.AimedAt = null;
            mover.Route.Clear();
            string refused = mover is Flight flight ? CarryFlight(flight) : Carry((TaskForce)mover);
            if (refused != null)
            {
                m.Area = before;
                m.Point = point;
                m.AreaNm = areaNm;
                m.TargetId = target;
                m.AimedAt = aimed;
                mover.Route.Clear();
                mover.Route.AddRange(route);
                return refused;
            }
            if (m.StationId != 0)
            {
                ReliefStation station = _state.ReliefStations.FirstOrDefault(s => s.Id == m.StationId);
                if (station != null)
                    Over(station.Mission, area);
                foreach (Flight other in _state.Flights.Where(f => f != mover && f.Mission != null && f.Mission.StationId == m.StationId).ToList())
                {
                    Over(other.Mission, area);
                    other.Route.Clear();
                    CarryFlight(other);
                }
            }
            if (mover.Mission != null)
                _state.Tell(mover.SideId, $"{mover.Name}: {Describe(mover)}.", mover is Flight ? MessageKind.Air : MessageKind.Fleet, MessageLevel.Routine, mover.Position, mover.Id);
            return null;
        }

        // Air strikes on bases (0.22; set by CampaignSim; none without it).
        public BaseStrikes Strikes;

        // (0.22: airfield strikes, both sides, air bases and ports) A flight with a strike loadout at an enemy base within
        // its reach (BaseStrikes.Refused): it flies there and, over it, strikes it (BaseStrikes.Strike), then goes home. (0.23) With
        // stand-off missiles it lets them go from their release instead (BaseStrikes.Release).
        public string StrikeBase(Flight flight, BaseDefinition target)
        {
            if (Strikes == null)
                return "Strikes on bases aren't available.";
            if (Strikes.Refused(flight, target) is string refused)
                return refused;
            return AssignFlight(flight, new GroupMission { Kind = MissionKind.StrikeBase, BaseId = target.id, Point = _state.Position(target) });
        }

        // (Rework I3: junctions and depots are strike targets for both sides' air and missiles) A flight with a strike
        // loadout at an enemy rail target within its reach (BaseStrikes.RailRefused): it flies there and, over it (or within its stand-off
        // missiles' release), strikes it (BaseStrikes.StrikeRail: the node cut 24-48 h), then goes home.
        public string StrikeRail(Flight flight, string nodeId)
        {
            if (Strikes == null)
                return "Strikes on the rail aren't available.";
            if (Strikes.RailRefused(flight, nodeId) is string refused)
                return refused;
            return AssignFlight(flight, new GroupMission { Kind = MissionKind.StrikeRail, RailNodeId = nodeId, Point = Strikes.RailPlace(nodeId).Value });
        }

        // (Rework N5b) A task force or submarine group of ours fires `count` land-attack missiles at an enemy base in their reach
        // (BaseStrikes.Fire: out of its magazines, a salvo resolved over the base as a strike); null when fired, else why not. Its mission and
        // course are unchanged. ((Rework F3-2) `limit`: a fleet commander's, what it may fire by weapon (BaseStrikes.AiAllowance: the anti-ship
        // missiles' half kept for ships, as the side AI's); none for the player's own.)
        public string StrikeBase(TaskForce group, BaseDefinition target, int count, IReadOnlyDictionary<string, int> limit = null)
        {
            if (Strikes == null)
                return "Strikes on bases aren't available.";
            if (group != null && !_state.IsPlayerSide(group.SideId))
                return "That group is not ours.";
            return Strikes.Fire(group, target, count, out _, limit);
        }

        // ((Rework I3: ship and submarine land-attack missiles can strike rail junctions and depots too) The same at an
        // enemy rail target: BaseStrikes.FireRail.)
        public string StrikeRail(TaskForce group, string nodeId, int count)
        {
            if (Strikes == null)
                return "Strikes on the rail aren't available.";
            if (group != null && !_state.IsPlayerSide(group.SideId))
                return "That group is not ours.";
            return Strikes.FireRail(group, nodeId, count, out _);
        }

        // (0.22 R5) A tanker with fuel to give flies to another flight of ours in the air and fills its tanks (Sim/Tankers); null when
        // under way, else why not.
        public string Refuel(Flight tanker, Flight receiver)
        {
            if (Tankers.TankerRefused(_state, tanker) is string notTanker)
                return notTanker;
            if (Tankers.ReceiverRefused(_state, tanker, receiver) is string refused)
                return refused;
            if (Tankers.NeedT(Catalog, receiver) < Tankers.MinT)
                return $"{receiver.Name}'s tanks are full.";
            if (FlightRefused(tanker) is string busy)
                return busy;
            // (R5: a faster flight flying away was never caught.) A receiver free to (no mission of its own, not
            // breaking away from a contact) turns to meet the tanker; one on a mission keeps to it and the tanker flies to it.
            if (receiver.MeetingTankerId != 0 && receiver.MeetingTankerId != tanker.Id)
                EndMeeting(receiver, restore: StillMeeting(receiver));
            // (A flight at bingo turned to meet a tanker that never came ran dry.) Only if it could still get
            // home from the meeting point; else it keeps its course and the tanker catches it on it.
            bool free = CanMeet(receiver), tooShort = free && !SafeToMeet(receiver, MeetPoint(tanker, receiver));
            bool already = receiver.MeetingTankerId == tanker.Id, meets = already || free && !tooShort;
            if (meets && !already)
                StartMeeting(receiver, tanker);
            string refused2 = AssignFlight(tanker, new GroupMission { Kind = MissionKind.Refuel, TargetId = receiver.Id, Point = receiver.Position, MeetingStarted = meets || free });
            if (refused2 != null)
            {
                if (meets && !already)
                    EndMeeting(receiver, restore: true);
                return refused2;
            }
            if (tanker.Mission?.Kind == MissionKind.Refuel)
                _state.Tell(tanker.SideId, meets ? $"{receiver.Name} turns to meet {tanker.Name}."
                        : tooShort ? $"{receiver.Name} is too short of fuel to turn to meet {tanker.Name} and get home: it keeps its course, {tanker.Name} flies to it."
                        : receiver.Mission != null ? $"{receiver.Name} keeps to its mission ({Describe(receiver)}): {tanker.Name} flies to it."
                        : $"{receiver.Name} keeps its course, breaking away from a contact: {tanker.Name} flies to it.",
                    MessageKind.Air, MessageLevel.Routine, receiver.Position, receiver.Id);
            return null;
        }

        // (0.22 R5, merged with R4b's AirOperations.AfterBattle) A flight of ours out of a battle short of fuel for any field of ours,
        // on its way home to the nearest one (AfterBattle: LandingBaseId; a meeting under way is over): whether a tanker of ours will
        // refuel it (told). Never one of `inBattle` (the same battle's flights: their own fuel not settled yet). One already on a Refuel
        // for it, if it catches it on that way in time (below); one that can't is called off if another can. Else, the nearest way
        // first: one on station whose point it reaches with its reserve while the tanker can still stay there (its fuel, less its burn
        // until the flight is there and StationMarginHours more, at least its way home and its reserve), with load for it after what the
        // flights already sent by it will take (it flies by the station on its way home to the field nearest it, OnStation fills it
        // there); or one holding with no mission that catches it on its way home (Intercept) before it is down to its reserve and still
        // gets home itself from there with its own reserve: sent to it (Refuel). Either only if its load is enough for the flight to
        // reach the field it then lands at with its reserve. The AI has no tankers (Sim/Tankers): its flights so short are lost.
        // (0.23, B1b) By a station, it keeps the `reason` it went home for ("ordered home, by Shell 1's tanker station").
        // (0.23) A tanker sent so is on its round after the battle (GroupMission.AfterBattle): it takes the other flights
        // short of fuel after it too, in turn (GroupMission.Then), each if it catches it in time from where it meets the one before,
        // with load left for it after theirs and its own way home after all of them (Round).
        public const double StationMarginHours = 0.5;

        public bool TankerAfterBattle(Flight flight, ICollection<Flight> inBattle = null, string reason = BattleFuel.BingoReason)
        {
            if (flight.MeetingTankerId != 0)
                EndMeeting(flight, restore: false);
            double reserve = AirOperations.ReserveNm(flight), perNm = Catalog == null ? 0 : Tankers.TonnesPerNm(Catalog, flight);
            BaseDefinition bound = _state.Base(flight.LandingBaseId);
            if (perNm <= 0 || bound == null || !flight.Returning)
                return false;
            List<BaseDefinition> fields = _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == flight.SideId).ToList();
            double There(Flight f, GeoPoint at) => f.FuelNm - GeoPoint.DistanceNm(f.Position, at);
            // Met at `at` by a tanker with `loadT` to give: its reserve there, and, filled, the way from there to `field` and its reserve.
            bool Saved(GeoPoint at, double loadT, BaseDefinition field)
            {
                double there = There(flight, at);
                return there >= reserve && Math.Min(flight.MaxFuelNm, there + Math.Max(0, loadT) / perNm) >= GeoPoint.DistanceNm(at, _state.Position(field)) + reserve;
            }
            // The tanker, `burnNm` of its fuel gone, still has its way home from `at` and its reserve.
            bool TankerHome(Flight tanker, GeoPoint at, double burnNm) =>
                _orders.HomeOf(tanker) is Home home
                && tanker.FuelNm - burnNm >= home.DistanceNm(at) + AirOperations.ReserveNm(tanker);
            // Where it catches the flight on its way home in time, both safe; null when it can't.
            GeoPoint? Catches(Flight tanker) =>
                Intercept(tanker, flight) is GeoPoint at && Saved(at, tanker.TankerFuelT, bound) && TankerHome(tanker, at, GeoPoint.DistanceNm(tanker.Position, at))
                    ? at : (GeoPoint?)null;
            bool Usable(Flight t) => t.SideId == flight.SideId && (inBattle == null || !inBattle.Contains(t)) && Tankers.TankerRefused(_state, t) == null
                                     && Tankers.ReceiverRefused(_state, t, flight) == null && FlightRefused(t) == null;
            // (0.23) One on its round after a battle: where it catches this one once the round is done (Round), both safe, with the
            // load it has left then and its way home after it all.
            GeoPoint? CatchesAfter(Flight tanker)
            {
                var round = Round(tanker);
                var met = round == null ? null : Meets(tanker, round.Value.At, round.Value.Hours, flight);
                if (met == null)
                    return null;
                GeoPoint at = met.Value.At;
                return Saved(at, round.Value.LoadT, bound) && TankerHome(tanker, at, round.Value.FlownNm + GeoPoint.DistanceNm(round.Value.At, at)) ? at : (GeoPoint?)null;
            }

            Flight refuelling = _state.Flights.FirstOrDefault(t => t.SideId == flight.SideId && t.Mission?.Kind == MissionKind.Refuel && t.Mission.TargetId == flight.Id);
            if (refuelling != null && Usable(refuelling) && Catches(refuelling) != null)
            {
                // (0.23: on its round after the battle from now on, the other flights short of fuel taken after it.)
                refuelling.Mission.AfterBattle = true;
                _state.Tell(flight.SideId, $"{flight.Name} is short of fuel for any field after the battle: {refuelling.Name} is on its way to refuel it.",
                    MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                return true;
            }
            var ways = new List<(Flight Tanker, GeoPoint At, BaseDefinition Field)>();
            foreach (Flight tanker in _state.Flights.Where(t => t != refuelling && Usable(t)))
            {
                GroupMission m = tanker.Mission;
                if (m?.Kind == MissionKind.TankerStation)
                {
                    if (GeoPoint.DistanceNm(tanker.Position, m.Point) > CapOrbitNm + Tankers.MeetNm || Catalog == null)
                        continue;
                    double hours = GeoPoint.DistanceNm(flight.Position, m.Point) / Math.Max(1, flight.SpeedKnots) + StationMarginHours;
                    double burn = hours * Math.Max(tanker.SpeedKnots, Catalog.Aircraft(tanker.UnitIni).LoiterBurnNmPerHour);
                    // (What the flights already sent by it will take there: (0.25, audit F06) those flying to it at bingo too, KeepT.)
                    double promised = KeepT(tanker, m.Point, flight);
                    BaseDefinition field = fields.OrderBy(b => GeoPoint.DistanceNm(m.Point, _state.Position(b))).First();
                    if (TankerHome(tanker, m.Point, burn) && Saved(m.Point, tanker.TankerFuelT - promised, field))
                        ways.Add((tanker, m.Point, field));
                }
                else if (m == null && Catches(tanker) is GeoPoint at)
                    ways.Add((tanker, at, bound));
                // (0.23, a player: one KC-10 holding saved the first flight of a battle short of fuel, the second was lost) One already
                // on its way to refuel such flights after a battle takes this one too, after them, while its load and fuel last.
                else if (m?.Kind == MissionKind.Refuel && m.AfterBattle && CatchesAfter(tanker) is GeoPoint later)
                    ways.Add((tanker, later, bound));
            }
            foreach (var way in ways.OrderBy(w => GeoPoint.DistanceNm(flight.Position, w.At)))
            {
                bool station = way.Tanker.Mission?.Kind == MissionKind.TankerStation;
                GroupMission onRound = way.Tanker.Mission?.Kind == MissionKind.Refuel ? way.Tanker.Mission : null;
                string before = onRound == null ? null : Story.Join(new[] { onRound.TargetId }.Concat(onRound.Then).Select(id => _state.Mover(id)?.Name).Where(n => n != null));
                if (onRound != null)
                    onRound.Then.Add(flight.Id);
                else if (station)
                {
                    // By the station on its way home to the field of ours nearest it.
                    flight.Mission = null;
                    flight.Returning = true;
                    flight.LandingBaseId = way.Field.id;
                    flight.ReturnReason = $"{reason ?? BattleFuel.BingoReason}, by {way.Tanker.Name}'s tanker station";
                    flight.Route.Clear();
                    flight.Route.Add(new RoutePoint { Point = way.At, IsWaypoint = true });
                    flight.Route.Add(new RoutePoint { Point = _state.Position(way.Field), IsWaypoint = true });
                }
                else if (Refuel(way.Tanker, flight) != null)
                    continue;
                else if (way.Tanker.Mission?.Kind == MissionKind.Refuel && way.Tanker.Mission.TargetId == flight.Id)
                    way.Tanker.Mission.AfterBattle = true;
                // (One that couldn't catch it in time called off.)
                if (refuelling != null && refuelling.Mission?.Kind == MissionKind.Refuel && refuelling.Mission.TargetId == flight.Id)
                {
                    refuelling.Mission = null;
                    refuelling.Route.Clear();
                    _state.Tell(flight.SideId, $"{refuelling.Name} can't reach {flight.Name} in time: refuelling over, holding; {way.Tanker.Name} {(station ? "tanks it on station" : "refuels it")}.",
                        MessageKind.Air, MessageLevel.Notice, refuelling.Position, refuelling.Id);
                }
                _state.Tell(flight.SideId, station
                        ? $"{flight.Name} is short of fuel for any field after the battle: it flies by {way.Tanker.Name}'s tanker station to tank, then home to {way.Field.name}."
                        : onRound != null ? $"{flight.Name} is short of fuel for any field after the battle: {way.Tanker.Name} refuels it after {before}."
                        : $"{flight.Name} is short of fuel for any field after the battle: {way.Tanker.Name} flies to refuel it.",
                    MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                return true;
            }
            return false;
        }

        // (0.23) A tanker on its round after a battle: where it meets the last flight of the round (its target, then GroupMission.Then,
        // each caught flying on along its course from where it met the one before: Meets), the hours until then, the way it flies to
        // there and the load it has left once each is filled (as Tankers.Give); null when it can't catch one of them.
        private (GeoPoint At, double Hours, double FlownNm, double LoadT)? Round(Flight tanker)
        {
            GroupMission m = tanker.Mission;
            GeoPoint at = tanker.Position;
            double hours = 0, flown = 0, load = tanker.TankerFuelT;
            foreach (Flight receiver in new[] { m.TargetId }.Concat(m.Then).Select(id => _state.Mover(id) as Flight).Where(f => f != null && _state.Flights.Contains(f)))
            {
                var met = Meets(tanker, at, hours, receiver);
                if (met == null)
                    return null;
                flown += Math.Max(0, GeoPoint.DistanceNm(at, met.Value.At) - Tankers.MeetNm);
                hours += met.Value.Hours;
                at = met.Value.At;
                double there = receiver.FuelNm - GeoPoint.DistanceNm(receiver.Position, at);
                load -= Math.Min(load, Math.Max(0, receiver.MaxFuelNm - there) * Tankers.TonnesPerNm(Catalog, receiver));
            }
            return (at, hours, flown, load);
        }

        // Where a tanker at `from`, `hours` from now, catches `receiver` flying on along its course (Intercept), and in how many hours
        // more; null when it can't.
        private static (GeoPoint At, double Hours)? Meets(Flight tanker, GeoPoint from, double hours, Flight receiver)
        {
            var standIn = new Flight { Position = from, SpeedKnots = tanker.SpeedKnots };
            if (Intercept(standIn, Ahead(receiver, hours)) is not GeoPoint at)
                return null;
            return (at, Math.Max(0, GeoPoint.DistanceNm(from, at) - Tankers.MeetNm) / Math.Max(1, tanker.SpeedKnots));
        }

        // A stand-in for a flight `hours` on along its course (holding at its end): where it is then, and the rest of its course.
        private static Flight Ahead(Flight flight, double hours)
        {
            var ahead = new Flight { Position = flight.Position, SpeedKnots = flight.SpeedKnots };
            double nm = flight.SpeedKnots * hours;
            int next = 0;
            for (; next < flight.Route.Count; next++)
            {
                GeoPoint point = flight.Route[next].Point;
                double leg = GeoPoint.DistanceNm(ahead.Position, point);
                if (leg > nm)
                {
                    ahead.Position = GeoPoint.Offset(ahead.Position, GeoPoint.BearingDeg(ahead.Position, point), nm);
                    break;
                }
                nm -= leg;
                ahead.Position = point;
            }
            ahead.Route.AddRange(flight.Route.Skip(next));
            return ahead;
        }

        // (0.23) The next flight of a tanker's round after a battle (GroupMission.Then) it can still refuel, those before it it can't
        // (landed, lost, tanks full) dropped; null when none is left.
        private Flight NextOfRound(Flight tanker, GroupMission m)
        {
            while (m.Then.Count > 0)
            {
                if (_state.Mover(m.Then[0]) is Flight next && Tankers.ReceiverRefused(_state, tanker, next) == null && Tankers.NeedT(Catalog, next) >= Tankers.MinT)
                    return next;
                m.Then.RemoveAt(0);
            }
            return null;
        }

        // On to `next` (NextOfRound), the rest of the round after it, at once.
        private void OnTo(Flight tanker, GroupMission round, Flight next)
        {
            var m = new GroupMission { Kind = MissionKind.Refuel, TargetId = next.Id, Point = next.Position, MeetingStarted = true, AfterBattle = true };
            m.Then.AddRange(round.Then.Where(id => id != next.Id));
            tanker.Mission = m;
            Refuel(tanker, m);
        }

        // Why a flight can't be given a mission now (landed, going home, an airlift); null when it can.
        public string FlightRefused(Flight flight)
        {
            // ((1.0.4) Or the stand-in of one still on the ground: Missions.Ground.)
            if (!_state.LiveFlight(flight))
                return $"{flight.Name} has landed.";
            if (flight.Returning)
                return $"{flight.Name} is returning to base.";
            if (flight.Airlift != null || _state.Squadron(flight.SquadronId)?.AirliftOf != null)
                return $"{flight.Name} is an airlift: it flies its load.";
            // ((Sim/Rebases) It took off with no weapons, and is never met until it lands.)
            if (flight.Unarmed)
                return $"{flight.Name} is unarmed: it can only fly to a field or go home.";
            // ((Rework G10: the squadron can't be used for anything else while assigned) RTB and Recall are the ways out.)
            if (flight.Mission?.Kind == MissionKind.FrontSupport)
                return FrontSupports.Busy;
            return null;
        }

        // A tanker's Refuel is looked for up to InterceptHours ahead along the other's course (Intercept); beyond, it can't catch it.
        public const double InterceptHours = 3;

        // (0.22 R5: aimed along the other's course by the distance between them times its speed over the
        // tanker's, a tanker flew away from a flight coming head-on) Where the tanker, flying straight at its speed from where it
        // is, comes within Tankers.MeetNm of the other flying on along its course (holding at its end): the earliest such time in
        // InterceptHours, found by stepping ahead two minutes at a time and halving the step where the gap closes (a fixed-point
        // iteration t = distance / speed diverges for a faster flight coming head-on); null when there is none (a faster flight
        // opening).
        public static GeoPoint? Intercept(Flight tanker, Flight receiver)
        {
            double vt = tanker.SpeedKnots, vr = receiver.Route.Count > 0 ? receiver.SpeedKnots : 0;
            if (vt <= 0)
                return null;
            GeoPoint At(double hours) => vr > 0 ? Along(receiver, vr * hours).Point : receiver.Position;
            double Gap(double hours) => GeoPoint.DistanceNm(tanker.Position, At(hours)) - Tankers.MeetNm - vt * hours;
            if (Gap(0) <= 0)
                return receiver.Position;
            const double step = 2.0 / 60;
            double before = 0;
            for (double hours = step; hours <= InterceptHours + 1e-9; hours += step)
            {
                if (Gap(hours) <= 0)
                {
                    double a = before, b = hours;
                    for (int i = 0; i < 10; i++)
                    {
                        double mid = (a + b) / 2;
                        if (Gap(mid) <= 0)
                            b = mid;
                        else
                            a = mid;
                    }
                    return At(b);
                }
                before = hours;
            }
            return null;
        }

        // (0.24.3: at bingo, if one of the player's tankers can be reached with the reserve, the flight flies to it, refuels
        // and resumes its mission; home only when no tanker can help) A flight of the player's at bingo flies to a tanker of ours
        // that can be reached with its reserve and still has enough to give: one on station (to its point) or holding with no
        // mission (to where it holds). Its mission stays on it, held (Update leaves it be), and its plain course is kept
        // (Flight.BingoRoute); once tanked, the mission is carried on and the course given back (BingoStep). True when under way,
        // false when no tanker can help (the caller sends it home) or when one is on its way to refuel it already.
        public const double BingoFillShare = 0.5;
        // The air operations (set by CampaignSim): where a flight lands (AirOperations.DestinationOf).
        public AirOperations Air;

        public bool TankerAtBingo(Flight flight) => TankerAtBingo(flight, 0, null);

        // (0.25, audit F06) `notTankerId`: not that one (it has just failed it: EndBingo, `why`).
        private bool TankerAtBingo(Flight flight, int notTankerId, string why)
        {
            if (!_state.IsPlayerSide(flight.SideId) || Catalog == null || flight.Returning || flight.BingoTankerId != 0 || FlightRefused(flight) != null
                || Tankers.IsTanker(_state.Definition, flight.UnitIni) || Airlift.IsTransport(_state.Definition, flight.UnitIni))
                return false;
            double perNm = Tankers.TonnesPerNm(Catalog, flight), reserve = AirOperations.ReserveNm(flight);
            if (perNm <= 0 || Air?.DestinationOf(flight) is not Home home
                || _state.Flights.Any(t => t.SideId == flight.SideId && t.Mission?.Kind == MissionKind.Refuel && t.Mission.TargetId == flight.Id))
                return false;
            var ways = new List<(Flight Tanker, GeoPoint At)>();
            foreach (Flight tanker in _state.Flights.Where(t => t.SideId == flight.SideId && t != flight && t.Id != notTankerId))
            {
                if (Tankers.TankerRefused(_state, tanker) != null || Tankers.ReceiverRefused(_state, tanker, flight) != null || BingoPointOf(tanker) is not GeoPoint at)
                    continue;
                double way = GeoPoint.DistanceNm(flight.Position, at);
                // Reached with its reserve; the tanker's load, less what the flights already sent to it will take (0.25, audit F06: there,
                // with a margin, KeepT; and the flights routed by its station after a battle), fills it to the share worth resuming for and
                // gets it home from there; the tanker can stay and still get home itself.
                double promised = KeepT(tanker, at, flight);
                double there = flight.FuelNm - way, filled = Math.Min(flight.MaxFuelNm, there + Math.Max(0, tanker.TankerFuelT - promised) / perNm);
                double burn = way / Math.Max(1, flight.SpeedKnots) * Math.Max(tanker.SpeedKnots, Catalog.Aircraft(tanker.UnitIni).LoiterBurnNmPerHour);
                if (there >= reserve && filled >= BingoFillShare * flight.MaxFuelNm && filled >= home.DistanceNm(at) + reserve
                    && _orders.HomeOf(tanker) is Home tankerHome && tanker.FuelNm - burn >= tankerHome.DistanceNm(at) + AirOperations.ReserveNm(tanker))
                    ways.Add((tanker, at));
            }
            if (ways.Count == 0)
                return false;
            var best = ways.OrderBy(w => GeoPoint.DistanceNm(flight.Position, w.At)).First();
            if (flight.MeetingTankerId != 0)
                EndMeeting(flight, restore: false);
            flight.BingoTankerId = best.Tanker.Id;
            flight.BingoRoute.Clear();
            if (flight.Mission == null)
                flight.BingoRoute.AddRange(flight.Route);
            flight.Route.Clear();
            flight.Route.Add(new RoutePoint { Point = best.At, IsWaypoint = true });
            string then = flight.Mission != null ? $"resumes {Describe(flight)}" : "goes on";
            _state.Tell(flight.SideId, why == null ? $"{flight.Name} is at bingo fuel: it flies to {best.Tanker.Name} to tank, then {then}."
                    : $"{flight.Name}: {why}; at bingo fuel, it flies to {best.Tanker.Name} to tank instead, then {then}.",
                MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
            return true;
        }

        // (0.25, audit F06: F/A-18s sent home at bingo never reached a field, and the station
        // topping up passers-by emptied the tanker) What a tanker has promised: the flights sent to it that haven't tanked yet, those
        // flying to it at bingo (Flight.BingoTankerId) and, for one on station, those routed by its station on their way home after a
        // battle (TankerAfterBattle: their first route point its station's point). Its load was counted for them when they were sent; a
        // passer-by topped up on station, or another flight, took it before they came, and they found the tanker empty and gone home.
        private IEnumerable<Flight> Promised(Flight tanker) =>
            _state.Flights.Where(f => f != tanker && f.SideId == tanker.SideId
                                      && (f.BingoTankerId == tanker.Id
                                          || tanker.Mission?.Kind == MissionKind.TankerStation && f.Returning && f.Route.Count >= 2
                                          && GeoPoint.DistanceNm(f.Route[0].Point, tanker.Mission.Point) < 0.5));

        // The fuel (t) a flight takes to be filled at `at`: its tank less what it will have left once there.
        private double NeedAt(Flight flight, GeoPoint at) =>
            Math.Max(0, flight.MaxFuelNm - Math.Max(0, flight.FuelNm - GeoPoint.DistanceNm(flight.Position, at))) * Tankers.TonnesPerNm(Catalog, flight);

        // What a tanker met at `at` keeps back from `receiver` (Tankers.Give): the fills the other flights it has promised (Promised) will
        // take there, and Tankers.EmptyT on top while there is any, so that it is not taken for empty (Tankers.TankerRefused: "can't help
        // any more") nor sent home (OnStation, BingoStep) before the last of them has tanked. None for one it has promised nothing.
        internal double KeepT(Flight tanker, GeoPoint at, Flight receiver)
        {
            if (Catalog == null)
                return 0;
            double promised = Promised(tanker).Where(f => f != receiver).Sum(f => NeedAt(f, at));
            return promised >= Tankers.MinT ? promised + Tankers.EmptyT : 0;
        }

        // Where a tanker can be tanked at: its station's point while it is on station, where it holds with no mission; else null.
        private static GeoPoint? BingoPointOf(Flight tanker)
        {
            GroupMission m = tanker.Mission;
            if (m?.Kind == MissionKind.TankerStation)
                return GeoPoint.DistanceNm(tanker.Position, m.Point) <= CapOrbitNm + Tankers.MeetNm ? m.Point : (GeoPoint?)null;
            return m == null && !tanker.Returning && tanker.Route.Count == 0 ? tanker.Position : (GeoPoint?)null;
        }

        // Each step, a flight flying to a tanker at bingo (Flight.BingoTankerId): within reach of it, it tanks (Tankers.Give; a station
        // may have filled it already) and, filled to BingoFillShare of its tank, carries on with its mission or course; short of that,
        // or with the tanker gone, changed or out of reach, home.
        private void BingoStep(Flight flight)
        {
            if (flight.Returning)
            {
                flight.BingoTankerId = 0;
                flight.BingoRoute.Clear();
                return;
            }
            Flight tanker = _state.Mover(flight.BingoTankerId) as Flight;
            GeoPoint? at = tanker != null && _state.Flights.Contains(tanker) && Tankers.TankerRefused(_state, tanker) == null
                           && Tankers.ReceiverRefused(_state, tanker, flight) == null ? BingoPointOf(tanker) : null;
            if (at is not GeoPoint point)
            {
                EndBingo(flight, $"{tanker?.Name ?? "its tanker"} can't help any more");
                return;
            }
            double nm = GeoPoint.DistanceNm(flight.Position, point);
            bool station = tanker.Mission?.Kind == MissionKind.TankerStation;
            // (The player gave it another course or mission meanwhile: the detour is off, bingo looked at again.)
            if (flight.Route.Count == 0)
                flight.Route.Add(new RoutePoint { Point = point, IsWaypoint = true });
            if (flight.Route.Count != 1 || GeoPoint.DistanceNm(flight.Route[0].Point, point) >= 0.5)
            {
                flight.BingoTankerId = 0;
                flight.BingoRoute.Clear();
                return;
            }
            if (flight.FuelNm - nm < 0)
            {
                EndBingo(flight, $"short of fuel to reach {tanker.Name}");
                return;
            }
            if (nm > (station ? Tankers.ServeNm : Tankers.MeetNm))
                return;
            // (0.25, audit F06: what the tanker promised the others sent to it kept back, KeepT.)
            double given = Tankers.Give(Catalog, tanker, flight, KeepT(tanker, point, flight));
            if (flight.FuelNm < BingoFillShare * flight.MaxFuelNm)
            {
                EndBingo(flight, $"{tanker.Name} could not give enough");
                return;
            }
            string load = Tankers.Describe(tanker.TankerFuelT, Tankers.Capacity(_state.Definition, tanker.UnitIni));
            _state.Tell(flight.SideId, $"{flight.Name} tanked from {tanker.Name} at bingo{(given >= Tankers.MinT ? $": {given:N1} t" : "")}, its fuel {100 * flight.FuelNm / flight.MaxFuelNm:0} %; {(flight.Mission != null ? $"resuming {Describe(flight)}" : "on its way")}, {tanker.Name} {load}.",
                MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
            flight.BingoTankerId = 0;
            flight.Route.Clear();
            if (flight.Mission == null)
                flight.Route.AddRange(flight.BingoRoute);
            flight.BingoRoute.Clear();
            if (tanker.TankerFuelT < Tankers.EmptyT && !station)
                _orders.ReturnToBase(tanker, "its load given");
        }

        // (0.25, audit F06) The tanker it flew to can't fill it (gone, left its station, too little given): another tanker of ours that
        // can (TankerAtBingo, told), else home; one whose own field is out of its reach diverts to the nearest of ours it can reach
        // (AirOperations.ReturnToBase, ChooseField: told as a diversion).
        private void EndBingo(Flight flight, string why)
        {
            int failed = flight.BingoTankerId;
            flight.BingoTankerId = 0;
            // (Its own course back first: another tanker's detour keeps it, Flight.BingoRoute.)
            if (flight.Mission == null)
            {
                flight.Route.Clear();
                flight.Route.AddRange(flight.BingoRoute);
            }
            flight.BingoRoute.Clear();
            if (TankerAtBingo(flight, failed, why))
                return;
            _orders.ReturnToBase(flight, $"bingo fuel, {why}");
        }

        // A receiver free to turn to meet a tanker: no mission of its own, not breaking away from a contact, not meeting another.
        private bool CanMeet(Flight receiver) =>
            receiver.Mission == null && !Withdrawing(receiver) && receiver.Airlift == null && receiver.MeetingTankerId == 0;

        // Its course kept to be taken up again; the meeting point plotted by the tanker's Refuel.
        private static void StartMeeting(Flight receiver, Flight tanker)
        {
            receiver.MeetingTankerId = tanker.Id;
            receiver.MeetingRoute.Clear();
            receiver.MeetingRoute.AddRange(receiver.Route);
            receiver.MeetingAt = null;
        }

        // A receiver meeting a tanker (Flight.MeetingTankerId) still on the course the meeting gave it: to the meeting point, or
        // holding there. Changed meanwhile (a course of the player's, a mission, home at bingo), the meeting is off.
        // Where a tanker and a flight meet flying straight at each other at their speeds.
        private static GeoPoint MeetPoint(Flight tanker, Flight receiver)
        {
            double vt = Math.Max(1, tanker.SpeedKnots), vr = Math.Max(0, receiver.SpeedKnots);
            double nm = GeoPoint.DistanceNm(tanker.Position, receiver.Position);
            return GeoPoint.Offset(tanker.Position, GeoPoint.BearingDeg(tanker.Position, receiver.Position), nm * vt / (vt + vr));
        }

        // (0.22 R5) Whether a flight flying to `meet` could still get home from there with its reserve, the
        // tanker not coming: its fuel less the way there at least the way home from there plus AirOperations.ReserveNm.
        private bool SafeToMeet(Flight receiver, GeoPoint meet)
        {
            if (_orders.HomeOf(receiver) is not Home home)
                return false;
            return receiver.FuelNm - GeoPoint.DistanceNm(receiver.Position, meet) >= home.DistanceNm(meet) + AirOperations.ReserveNm(receiver);
        }

        // (Breaking away from a contact meanwhile: the meeting is off, its withdrawal course kept.)
        private bool StillMeeting(Flight receiver)
        {
            if (receiver.Mission != null || Withdrawing(receiver))
                return false;
            // (Not plotted yet: the order is being given.)
            if (receiver.MeetingAt is not GeoPoint at)
                return true;
            return receiver.Route.Count == 1 && GeoPoint.DistanceNm(receiver.Route[0].Point, at) < 0.5
                   || receiver.Route.Count == 0 && GeoPoint.DistanceNm(receiver.Position, at) < Tankers.MeetNm;
        }

        // The meeting over: the receiver back on its course (home, if it was going home), unless it was given another meanwhile.
        private void EndMeeting(Flight receiver, bool restore)
        {
            if (restore)
            {
                receiver.Route.Clear();
                // (0.24: a carrier flight going home goes to her place now.)
                if (receiver.Returning && (receiver.CarrierHullId != 0 || receiver.LandingBaseId != null) && _orders.HomeOf(receiver) is Home home)
                    receiver.Route.Add(new RoutePoint { Point = home.Point, IsWaypoint = true });
                else
                    receiver.Route.AddRange(receiver.MeetingRoute);
            }
            receiver.MeetingTankerId = 0;
            receiver.MeetingRoute.Clear();
            receiver.MeetingAt = null;
        }

        // Each step: a meeting whose tanker is no longer on its way to the receiver (landed, home at bingo, its mission ended or
        // changed) is over.
        private void EndStaleMeetings()
        {
            foreach (Flight receiver in _state.Flights.Where(f => f.MeetingTankerId != 0).ToList())
            {
                bool still = StillMeeting(receiver);
                Flight tanker = _state.Mover(receiver.MeetingTankerId) as Flight;
                if (still && tanker != null && _state.Flights.Contains(tanker) && tanker.Mission?.Kind == MissionKind.Refuel && tanker.Mission.TargetId == receiver.Id)
                    continue;
                EndMeeting(receiver, still);
            }
        }

        // (0.22 R5) A tanker with fuel to give orbits a point as a combat air patrol does, refuelling the flights of ours that pass.
        public string TankerStation(Flight tanker, GeoPoint point) =>
            Tankers.TankerRefused(_state, tanker)
            ?? AssignFlight(tanker, new GroupMission { Kind = MissionKind.TankerStation, Point = point, AreaNm = CapOrbitNm / Math.Sqrt(2) });

        public string Cover(Flight flight, TaskForce group, bool relieved = false)
        {
            if (group == null || group.SideId != flight.SideId || !group.AtSea || !_state.TaskForces.Contains(group))
                return $"{flight.Name}: only one of our groups at sea can be covered.";
            return ReachRefused(flight, group.Position, relieved)
                   ?? Relieved(flight, AssignFlight(flight, new GroupMission { Kind = MissionKind.Cover, TargetId = group.Id, Point = group.Position }), relieved);
        }

        // (Rework N4: a Cover lane order (task forces, patrol aircraft) makes them count fully) The supply
        // lanes (set by CampaignSim once they are drawn): the Cover lane order's segments.
        public Lanes Lanes;
        // A patrol aircraft's search round the segment's middle covering a lane: its box's half side, so that its round stays in the
        // corridor (Lanes.CorridorNm: the corners LaneSearchNm x 1.4 off the middle).
        public const double LaneSearchNm = 30;

        // Why a lane segment can't be covered by `mover`: none of its side's (null: it can).
        private string LaneRefused(Mover mover, string segmentId) =>
            Lanes?.Network.Segment(segmentId) is LaneSegment segment && segment.SideId == mover.SideId ? null : $"{mover.Name}: only a segment of one of our supply lanes can be covered.";

        // (Rework N4) A task force on station on one of our lane segments (MissionKind.CoverLane): it sails there and back and forth along
        // it; while in its corridor the segment counts it as a Cover lane order (Lanes.OnStation). Only a warship group (Lanes.Warship: no
        // convoy, landing force, replenishment ships alone nor submarines). Null when under way, else why not. (The AI's cover groups too:
        // AI/CoverLaneTask.)
        public string CoverLane(TaskForce taskForce, string segmentId)
        {
            if (LaneRefused(taskForce, segmentId) is string refused)
                return refused;
            if (taskForce.Convoy == null && !Lanes.Warship(taskForce))
                return $"{taskForce.Name}: only a group of warships covers a lane (not submarines, landing ships nor replenishment ships alone).";
            LaneSegment segment = Lanes.Network.Segment(segmentId);
            return Assign(taskForce, new GroupMission { Kind = MissionKind.CoverLane, SegmentId = segmentId, Point = segment.NearestPoint(taskForce.Position) });
        }

        // (Rework N4) A patrol aircraft (Lanes.PatrolAircraft: the MPA or ASW role) covering one of our lane segments: a search round its
        // middle, LaneSearchNm half side, carrying the segment (GroupMission.SegmentId), relieved as a search is when ticked.
        public string CoverLane(Flight flight, string segmentId, bool relieved = false)
        {
            if (LaneRefused(flight, segmentId) is string refused)
                return refused;
            if (Catalog != null && !Lanes.PatrolAircraft(Catalog, flight.UnitIni))
                return $"{flight.Name}: only patrol aircraft (maritime patrol or anti-submarine) cover a lane.";
            GeoPoint mid = Lanes.Network.Segment(segmentId).Mid;
            return ReachRefused(flight, mid, relieved)
                   ?? Relieved(flight, AssignFlight(flight, new GroupMission { Kind = MissionKind.Search, Point = mid, AreaNm = LaneSearchNm, SegmentId = segmentId }), relieved);
        }

        // "the Yokosuka–Chinhae lane", "the trunk of the Yokosuka–Chinhae lane and 2 others" (a segment's name in the missions' lines).
        public static string LaneName(LaneSegment segment) =>
            segment == null ? "a lane" : segment.Shared ? $"the trunk of the {segment.Lanes[0].Name} lane and {segment.Lanes.Count - 1} other{(segment.Lanes.Count == 2 ? "" : "s")}"
                : $"the {segment.Lanes[0].Name} lane";

        // A row of the MISSION panel's Cover a lane list: "The Yokosuka–Chinhae lane · 42 % · 180 nm"; ((the word in the
        // row's own text) the stretch an Admiralty order under way names: "ORDERED · The Yokosuka–Chinhae lane ...".)
        public static string CoverLaneRow(LaneSegment segment, double quality, double nm, bool ordered)
        {
            string name = LaneName(segment);
            return $"{(ordered ? "ORDERED · " : "")}{char.ToUpperInvariant(name[0])}{name.Substring(1)} · {quality:0} % · {nm:N0} nm";
        }

        public string Escort(TaskForce taskForce, TaskForce convoy)
        {
            if (convoy?.Convoy == null || convoy.SideId != taskForce.SideId)
                return $"{taskForce.Name}: only a convoy of ours can be escorted.";
            return Assign(taskForce, new GroupMission { Kind = MissionKind.Escort, TargetId = convoy.Id, Leg = convoy.Convoy.Phase });
        }

        // Another group of ours at sea (a convoy too, for Follow and Rendezvous): why not, else null.
        private string Partner(TaskForce taskForce, TaskForce other, bool convoy)
        {
            if (other == null || other == taskForce || other.SideId != taskForce.SideId || !_state.TaskForces.Contains(other))
                return $"{taskForce.Name}: only another group of ours.";
            if (!other.AtSea)
                return $"{other.Name} is in port.";
            if (other.Convoy != null && !convoy)
                return $"{other.Name} is a convoy: its ships stay with it (escort it instead).";
            return null;
        }

        public string Follow(TaskForce taskForce, TaskForce other) =>
            Partner(taskForce, other, convoy: true) ?? Assign(taskForce, new GroupMission { Kind = MissionKind.Follow, TargetId = other.Id, Point = other.Position });

        public string Rendezvous(TaskForce taskForce, TaskForce other) =>
            Partner(taskForce, other, convoy: true) ?? Assign(taskForce, new GroupMission { Kind = MissionKind.Rendezvous, TargetId = other.Id, Point = other.Position });

        // (0.22: replenishment ships give to fleets at sea, like merge/follow) A group with replenishment ships carrying
        // something sails alongside another of ours at sea (not a convoy: it carries its own) and gives it what its ships lack
        // (Sim/Replenishment; Logistics.ReplenishAtSea); null when under way, else why not. (0.22 R4: they replenish
        // from any replenishment ship at sea: a submarine group too, surfaced alongside, Intel/Detection.Surfaced; refused before.)
        public string Replenish(TaskForce taskForce, TaskForce other)
        {
            if (Partner(taskForce, other, convoy: false) is string refused)
                return refused;
            if (Sim.Replenishment.ShipsOf(_state.Definition, taskForce).Count == 0)
                return $"{taskForce.Name} has no replenishment ship (an AOE, AO or AE).";
            if (!Sim.Replenishment.Loaded(_state.Definition, taskForce))
                return $"{taskForce.Name}'s replenishment ships carry nothing: they load in a port of ours.";
            return Assign(taskForce, new GroupMission { Kind = MissionKind.Replenish, TargetId = other.Id, Point = other.Position });
        }

        // --- (Rework F1) Return to port, Cover a landing, Guard a base ------------------------------------------------------------------

        // A base held this near is guarded (the group holds within 50 nm of a base and fights what comes).
        public const double GuardNm = 50;
        // Return to port, "the nearest that can resupply it": of PortChoices nearest ports of ours (naval bases and lesser ports), the
        // nearest that makes good all it lacks (AI/AiTask.PortCover: its stock and the deliveries on their way), else the one that makes
        // good the most, nearest first.
        public const int PortChoices = 6;

        // Our ports a group may be sent into (not an airfield), nearest first.
        public List<BaseDefinition> PortsOf(TaskForce taskForce) =>
            _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == taskForce.SideId)
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), taskForce.Position)).ThenBy(b => b.id, StringComparer.Ordinal).ToList();

        // The port Return to port picks by itself (null: none of ours).
        public BaseDefinition ResupplyPort(TaskForce taskForce)
        {
            List<BaseDefinition> near = PortsOf(taskForce).Take(PortChoices).ToList();
            if (Catalog == null)
                return near.FirstOrDefault();
            return near.FirstOrDefault(b => AI.AiTask.PortCover(_state, Catalog, taskForce, b) >= 1)
                   ?? near.OrderByDescending(b => AI.AiTask.PortCover(_state, Catalog, taskForce, b)).FirstOrDefault();
        }

        // Into `port` (null: ResupplyPort); null when under way, else why not.
        public string ReturnToPort(TaskForce taskForce, BaseDefinition port = null)
        {
            port ??= ResupplyPort(taskForce);
            if (port == null)
                return $"{taskForce.Name}: we hold no port to return to.";
            if (port.kind == BaseKind.AirBase || _state.OwnerOf(port.id) != taskForce.SideId)
                return $"{taskForce.Name}: only a port of ours.";
            return Assign(taskForce, new GroupMission { Kind = MissionKind.ReturnToPort, BaseId = port.id, Point = _state.Position(port) });
        }

        // One of our landing groups at sea: troops aboard, or a landing ordered (Invade). For Cover a landing.
        public bool LandingGroup(TaskForce group) =>
            group != null && group.AtSea && group.Convoy == null && (group.Mission?.Kind == MissionKind.Invade || group.Mission?.Kind == MissionKind.LandBeach
                                                                     || _invasions != null && _invasions.Aboard(group).Count > 0);

        public string CoverLanding(TaskForce taskForce, TaskForce landing)
        {
            if (landing == null || landing == taskForce || landing.SideId != taskForce.SideId || !_state.TaskForces.Contains(landing))
                return $"{taskForce.Name}: only another group of ours.";
            if (!LandingGroup(landing))
                return $"{landing.Name} is no landing group at sea (troops aboard, or a landing ordered).";
            return Assign(taskForce, new GroupMission { Kind = MissionKind.CoverLanding, TargetId = landing.Id, Point = landing.Position });
        }

        // The water off a base its guard holds in (null: none within GuardNm, an airfield inland).
        // (Bases never move: each worked out once, the MISSION panel asking for all of ours at each refresh.)
        public GeoPoint? GuardPoint(BaseDefinition b)
        {
            if (_guardPoints.TryGetValue(b.id, out GeoPoint? known))
                return known;
            GeoPoint at = _state.Position(b);
            return _guardPoints[b.id] = _orders.Nav.TrySnapToSea(at, out GeoPoint sea) && GeoPoint.DistanceNm(sea, at) <= GuardNm ? sea : (GeoPoint?)null;
        }

        private readonly Dictionary<string, GeoPoint?> _guardPoints = new Dictionary<string, GeoPoint?>();

        public string GuardBase(TaskForce taskForce, BaseDefinition b)
        {
            if (b == null || _state.OwnerOf(b.id) != taskForce.SideId)
                return $"{taskForce.Name}: only a base of ours can be guarded.";
            if (!(GuardPoint(b) is GeoPoint sea))
                return $"{b.name} is too far from the sea to be guarded by ships.";
            // (AreaNm the smallest box: a quarry gone to and not found sends it round a box of that size off the base, Aim's PatrolRound,
            // within GuardNm.)
            return Assign(taskForce, new GroupMission { Kind = MissionKind.GuardBase, BaseId = b.id, Point = sea, AreaNm = Sizes.Min() });
        }

        // Return to port carried on: a course into it (once); over once in (Update drops it), or if the port is lost meanwhile.
        private string ReturnRound(TaskForce taskForce, GroupMission m)
        {
            BaseDefinition port = _state.Base(m.BaseId);
            if (port == null || _state.OwnerOf(port.id) != taskForce.SideId)
                return $"{port?.name ?? "the port"} is no longer ours";
            // (On its way, or arrived and waiting to go in, its carrier's flights landing: CarrierAir.WaitsForRecovery; plotted again at most
            // every ReplanMinutes.)
            if (taskForce.DestinationPortId == port.id && (taskForce.Route.Count > 0 || Replanned(m)))
                return null;
            m.AimedTime = _state.Now;
            string refused = _orders.SetCourse(taskForce, _state.Position(port), append: false);
            return refused ?? (taskForce.DestinationPortId == port.id ? null : $"it can't sail into {port.name}");
        }

        // Cover a landing carried on: StationNm ahead of it along its route, as an escort (Escort); over (told) once it is gone, in port, or
        // its landing over (no landing ordered, no troops aboard).
        // ((Rework F1) One of the player's groups run by its commander (CommandTree): its mission's end is its commander's to report.)
        private bool CommanderRun(TaskForce taskForce) => _state.Command?.Automatic(taskForce.Id) == true;

        // ((A group under direct control tells the player when its order ends or can't be carried out) A task force's order
        // over, told: under the player's direct control, a notice that is the "needs orders" stop (FastForwardStop.CommanderNeedsOrders); run by
        // its commander, a routine line (its commander tells the player, or its superior, only when it can't carry on: AI/PlayerCommand); the
        // AI's, as before (`level`).
        private SideMessage OrderOver(TaskForce taskForce, string text, MessageLevel level = MessageLevel.Notice)
        {
            bool direct = CommandTree.DirectlyCommanded(_state, taskForce);
            SideMessage told = _state.Tell(taskForce.SideId, text, MessageKind.Fleet, CommanderRun(taskForce) ? MessageLevel.Routine : level, taskForce.Position, taskForce.Id);
            return direct ? told.Stops(FastForwardStop.CommanderNeedsOrders) : told;
        }

        private string CoverLandingRound(TaskForce taskForce, GroupMission m)
        {
            TaskForce landing = _state.Mover(m.TargetId) as TaskForce;
            if (!LandingGroup(landing))
            {
                // (For a group run by its commander, routine: its "needs orders" tells the player once, AI/PlayerCommand.)
                OrderOver(taskForce, $"{taskForce.Name}: {(landing == null ? "the landing group is gone" : !landing.AtSea ? $"{landing.Name} is in port" : $"{landing.Name}'s landing is over")}, cover over.");
                taskForce.Mission = null;
                taskForce.Route.Clear();
                return null;
            }
            if (Heading(landing) == null || landing.LeavingPort(_state.Now))
                return KeepStation(taskForce, m, landing, landing.Position, null, landing.Position);
            var (station, course) = Along(landing, StationNm);
            return KeepStation(taskForce, m, landing, station, course, Along(landing, StationNm + LeadNm(landing)).Point);
        }

        // Guard a base carried on: the nearest enemy at sea its side knows of within GuardNm of the base, allowed by its rules (as a hunt's
        // quarry, Quarry), closed with; none: back to the water off it, holding there.
        private string GuardRound(TaskForce taskForce, GroupMission m)
        {
            BaseDefinition b = _state.Base(m.BaseId);
            if (b == null || _state.OwnerOf(b.id) != taskForce.SideId)
                return $"{b?.name ?? "the base"} is no longer ours";
            GeoPoint at = _state.Position(b);
            KnownEnemy quarry = Quarry(taskForce, m, View(taskForce.SideId).EnemiesWithin(at, GuardNm));
            if (quarry != null)
            {
                if (m.TargetId != quarry.MoverId)
                    m.AimedAt = null;
                m.TargetId = quarry.MoverId;
                return Aim(taskForce, m, quarry);
            }
            if (m.TargetId != 0)
            {
                m.TargetId = 0;
                m.AimedAt = null;
                taskForce.Route.Clear();
            }
            if (taskForce.Route.Count > 0 || GeoPoint.DistanceNm(taskForce.Position, m.Point) <= ArrivedNm || Replanned(m))
                return null;
            return Plot(taskForce, m, m.Point);
        }

        // The unit catalogue (set by CampaignSim).
        public IUnitCatalog Catalog;

        // How close a group replenishing another keeps (astern of it; the loads pass within MeetNm).
        public const double AlongsideNm = 1;

        // Taking an enemy port from the sea (out of port first): null when under way, else why not.
        public string Invade(TaskForce taskForce, BaseDefinition target)
        {
            if (_invasions.AssaultRefused(taskForce, target) is string refused)
                return refused;
            if (!taskForce.AtSea && _orders.Sortie(taskForce) is string stuck)
                return stuck;
            return Assign(taskForce, new GroupMission { Kind = MissionKind.Invade, BaseId = target.id, Point = _state.Position(target) });
        }

        // ((Rework I5: "Land on this beach") A landing on the beach of `cell` nearest `near` (Invasions.BeachOf; out of port
        // first): an enemy coastal cell's (the battle for it), or one of our beachheads' (a reinforcement). Null when under way, else why not
        // (Invasions.BeachRefused).
        public string LandBeach(TaskForce taskForce, LandCell cell, GeoPoint near)
        {
            if (_invasions.BeachRefused(taskForce, cell, near) is string refused)
                return refused;
            GeoPoint beach = _invasions.BeachOf(cell, near).Value.Beach;
            if (!taskForce.AtSea && _orders.Sortie(taskForce) is string stuck)
                return stuck;
            return Assign(taskForce, new GroupMission { Kind = MissionKind.LandBeach, CellId = cell.Id, Point = beach });
        }

        // ((Rework G9-5) The same by the cell's id: a commander's landing taken up again after a trip to port, AI/PlayerCommand.Retake.)
        public string LandBeach(TaskForce taskForce, string cellId, GeoPoint near) =>
            _invasions?.Fronts?.Map?.Cell(cellId) is LandCell cell ? LandBeach(taskForce, cell, near) : "the beach it was to land on is gone";

        // ((1.0.3, C4: a temporary supply port given as an order; player only; 200 points paid at the
        // order; a 48 h wait before a new floating harbour) A supply harbour off the nearest coast of ours whose troops are cut off
        // (Invasions.HarbourSite; out of port first): the points paid now and the side's wait begun (FrontState.HarbourWait, both undone if it is
        // broken off: Invasions.BreakOff), its record made (FrontState.Beachheads, Harbour), the mission given. Null when under way, else why not
        // (Invasions.HarbourRefused: the wait and the points too). Already setting one up: nothing to do.
        public string SupplyHarbour(TaskForce taskForce)
        {
            if (_invasions == null)
                return "No land war in this campaign.";
            if (taskForce.Mission?.Kind == MissionKind.SupplyHarbour && _invasions.HarbourOf(taskForce) != null)
                return null;
            var (cell, beach, siteRefused) = _invasions.HarbourSite(taskForce);
            if (_invasions.HarbourRefused(taskForce, siteRefused) is string refused)
                return refused;
            if (!taskForce.AtSea && _orders.Sortie(taskForce) is string stuck)
                return stuck;
            var head = new Beachhead
            {
                CellId = cell.Id, SideId = taskForce.SideId, Name = _invasions.BeachName(cell), LandedAt = _state.Now, HoldOnly = true,
                Harbour = true, HarbourGroupId = taskForce.Id, HarbourPaid = Invasions.HarbourPoints,
            };
            _state.Points[taskForce.SideId] = _state.PointsOf(taskForce.SideId) - Invasions.HarbourPoints;
            _state.Fronts.Beachheads.Add(head);
            string course = Assign(taskForce, new GroupMission { Kind = MissionKind.SupplyHarbour, CellId = cell.Id, Point = beach });
            if (course != null)
            {
                _state.Fronts.Beachheads.Remove(head);
                _state.Points[taskForce.SideId] = _state.PointsOf(taskForce.SideId) + Invasions.HarbourPoints;
            }
            // ((A 48 h wait) The next one for this side not before Invasions.HarbourWaitHours from now.)
            else
            {
                // (Kept on its record too: its refund clears the side's wait only while it is still this one's.)
                head.HarbourWaitUntil = _state.Now.AddHours(Invasions.HarbourWaitHours);
                _state.Fronts.HarbourWait[taskForce.SideId] = head.HarbourWaitUntil.Value;
            }
            return course;
        }

        // To merge with the other group: sailing to meet it, or, already within MeetNm, the two to sort out now (null:
        // under way or met; else why not).
        public string Join(TaskForce taskForce, TaskForce other)
        {
            if (Partner(taskForce, other, convoy: false) is string refused)
                return refused;
            if (taskForce.Convoy != null)
                return $"{taskForce.Name} is a convoy: its ships stay with it.";
            if (_state.PendingMerge != null)
                return "Another merge is waiting to be sorted out first.";
            if (!taskForce.AtSea)
                return $"{taskForce.Name} is in port. Sortie it first.";
            if (GeoPoint.DistanceNm(taskForce.Position, other.Position) <= MeetNm)
            {
                // (Its orders kept: they carry on if the player moves nothing, or only some ships.)
                _state.PendingMerge = new PendingMerge { FromId = taskForce.Id, IntoId = other.Id };
                return null;
            }
            return Assign(taskForce, new GroupMission { Kind = MissionKind.Join, TargetId = other.Id, Point = other.Position });
        }

        // (0.25, audit F21) A group merged into another (Orders.Sort, Transfer: `gone` emptied into `into`, all its ships there now): a
        // Cover, Follow, Rendezvous, Join, Replenish or (audit L42) CoverLanding of ours aimed at it is aimed at `into` (a group's course plotted again: AimedAt
        // dropped), and so is a relieved patrol's station (its relief covers `into`). They ended before ("the group it covered is gone, cover
        // over"; "the other group is gone"), though the same ships were all there. One of `into`'s own aimed at `gone` (it followed, met or
        // replenished the group now in it) has nothing left to do: over, told. (An escort's convoy never merges.)
        internal static void Regrouped(CampaignState state, TaskForce gone, TaskForce into)
        {
            bool Aimed(GroupMission m) => m != null && m.TargetId == gone.Id
                                          && (m.Kind == MissionKind.Cover || m.Kind == MissionKind.Follow || m.Kind == MissionKind.Rendezvous
                                              || m.Kind == MissionKind.Join || m.Kind == MissionKind.Replenish || m.Kind == MissionKind.CoverLanding);
            foreach (Mover mover in state.TaskForces.Cast<Mover>().Concat(state.Flights).Where(m => Aimed(m.Mission)).ToList())
            {
                if (mover == into)
                {
                    mover.Mission = null;
                    mover.Route.Clear();
                    state.Tell(into.SideId, $"{into.Name}: {gone.Name} merged into it, mission over.", MessageKind.Fleet, MessageLevel.Routine, into.Position, into.Id);
                    continue;
                }
                mover.Mission.TargetId = into.Id;
                mover.Mission.AimedAt = null;
                mover.Mission.AimedTime = default;
            }
            foreach (ReliefStation station in state.ReliefStations.Where(s => s.Mission?.Kind == MissionKind.Cover && s.Mission.TargetId == gone.Id))
                station.Mission.TargetId = into.Id;
            // ((1.0.4) And an order given to a flight still on the ground (PendingFlight.Order).)
            foreach (PendingFlight pending in state.PendingFlights.Where(p => p.Order?.Kind == MissionKind.Cover && p.Order.TargetId == gone.Id))
                pending.Order.TargetId = into.Id;
        }

        // ((1.0.1, package 3, S4) A group emptied by decommissioning (Shipyards.Decommission): no group took its ships, so a Cover,
        // Follow, Rendezvous, Join, Replenish or CoverLanding of ours aimed at it ends there and then, told, its course cleared (as Regrouped ends
        // one of `into`'s own); a relieved patrol's station on it is left to Reliefs, which ends a station whose group is gone.)
        // ((1.0.1, package 3) A flight's mission so ended sends it home (`home`: AirOperations.ReturnToBase, told there), not left
        // circling with no course.)
        internal static void Decommissioned(CampaignState state, TaskForce gone, Action<Flight, string> home = null)
        {
            bool Aimed(GroupMission m) => m != null && m.TargetId == gone.Id
                                          && (m.Kind == MissionKind.Cover || m.Kind == MissionKind.Follow || m.Kind == MissionKind.Rendezvous
                                              || m.Kind == MissionKind.Join || m.Kind == MissionKind.Replenish || m.Kind == MissionKind.CoverLanding);
            foreach (Mover mover in state.TaskForces.Cast<Mover>().Concat(state.Flights).Where(m => Aimed(m.Mission)).ToList())
            {
                mover.Mission = null;
                mover.Route.Clear();
                if (mover is Flight flight && home != null)
                    home(flight, $"{gone.Name} was decommissioned");
                else
                    state.Tell(mover.SideId, $"{mover.Name}: {gone.Name} was decommissioned, mission over.", MessageKind.Fleet, MessageLevel.Routine, mover.Position, mover.Id);
            }
        }

        // Its mission off (the player gave it a plain course).
        public void Cancel(Mover mover)
        {
            if (mover != null)
                mover.Mission = null;
        }

        // A course the player plots on the map (right-click; Shift: a waypoint more): it ends any mission. A group on a
        // mission sails the mission's own legs, not the player's, so a waypoint more starts a new course from where it
        // is (as the tactical map: the group goes there next). An airlift keeps its course (0.20: as a convoy; it can be
        // sent home). Null, or why it was refused.
        public string Course(Mover mover, GeoPoint at, bool append)
        {
            // ((Rework G10) Nor a sortie of a squadron on a front, out or sent home: RTB, or Recall.)
            if (_orders.CourseRefused(mover) is string held)
                return held;
            // (0.25, audit F48: nor a carrier flight's place off her, held for orders: AirOperations.HoldOverCarrier.)
            bool onMission = mover?.Mission != null || mover is Flight { HoldsOverCarrier: true };
            // (0.25, audit F22: a waypoint more after one that ended the course in a port of ours sails past that port,
            // Orders.AddWaypoint.)
            // ((Decks and fields) A course onto a carrier's deck may land it aboard: Orders.OntoDeck.)
            string refused = append && !onMission ? _orders.AddWaypoint(mover, at) : _orders.SetCourse(mover, at, append: false, toDeck: true);
            if (refused == null)
            {
                GroupMission was = mover.Mission;
                Cancel(mover);
                UnloadingCut(mover, was);
                // (His order: a firm quiet after a battle ends if it sends the group at the enemy it fought, Battles.Reordered.)
                Battles.Reordered(_state, mover);
                // (Its orders now: no longer holding off its carrier, which would keep it from landing there, AirOperations.Arrive.)
                if (mover is Flight flight)
                {
                    flight.HoldsOverCarrier = false;
                    flight.HoldAimedAt = null;
                }
                // ((Rework C3) A course into a typhoon within the forecast: the player warned, the order kept.)
                Weather?.WarnRoute(mover);
            }
            return refused;
        }

        // (Rework C3) The weather's rules (set by CampaignSim): the route warning.
        public WeatherEffects Weather;

        // (The flight panel's Land at...) At once, and its mission over, as a course onto a field: onto this field of ours, or aboard this carrier
        // by her name (Orders.LandAtField, LandAboard). A tanker it was flying to or meeting is off (its course is no longer theirs, and it would not land while on one:
        // AirOperations.Arrive). Null, or why it was refused.
        public string LandAtField(Flight flight, string fieldId) => Landing(flight, _orders.LandAtField(flight, fieldId));

        public string LandAboard(Flight flight, Hull hull) => Landing(flight, _orders.LandAboard(flight, hull));

        private string Landing(Flight flight, string refused)
        {
            if (refused != null)
                return refused;
            GroupMission was = flight.Mission;
            Cancel(flight);
            UnloadingCut(flight, was);
            flight.HoldsOverCarrier = false;
            flight.HoldAimedAt = null;
            flight.BingoTankerId = 0;
            flight.BingoRoute.Clear();
            if (flight.MeetingTankerId != 0)
                EndMeeting(flight, restore: false);
            TankersOff(flight);
            Weather?.WarnRoute(flight);
            return null;
        }

        // Any tanker ordered to it is off, told (a tanker still on its way would turn it round to meet it, its mission over: Refuel's MeetingStarted); on its round after a
        // battle it goes on to the next, this flight out of the round.
        private void TankersOff(Flight flight)
        {
            foreach (Flight tanker in _state.Flights)
            {
                GroupMission m = tanker.Mission;
                if (m == null || m.Kind != MissionKind.Refuel)
                    continue;
                m.Then.Remove(flight.Id);
                if (m.TargetId != flight.Id)
                    continue;
                Flight then = NextOfRound(tanker, m);
                _state.Tell(tanker.SideId, $"{tanker.Name}: {flight.Name} is sent to land, refuelling off; {(then != null ? $"on to {then.Name}" : "holding")}.",
                    MessageKind.Air, MessageLevel.Routine, tanker.Position, tanker.Id);
                tanker.Mission = null;
                tanker.Route.Clear();
                if (then != null)
                    OnTo(tanker, m, then);
            }
        }

        // Its mission ended from the MISSION panel: it stops where it is and waits for orders (a flight holds there).
        public void End(Mover mover)
        {
            if (mover?.Mission == null)
                return;
            GroupMission was = mover.Mission;
            mover.Mission = null;
            UnloadingCut(mover, was);
            mover.Route.Clear();
            if (mover is TaskForce taskForce)
                taskForce.DestinationPortId = null;
            _state.Tell(mover.SideId, $"{mover.Name}: mission ended, holding.", mover is Flight ? MessageKind.Air : MessageKind.Fleet, MessageLevel.Routine, mover.Position, mover.Id);
        }

        private string AssignFlight(Flight flight, GroupMission mission)
        {
            if (FlightRefused(flight) is string refusedNow)
                return refusedNow;
            // ((1.0.4) A flight still on the ground: the order kept on it, flown once it is armed (Missions.Ground). Nothing carried here: carrying
            // a strike or a tanker's station acts where the flight is.)
            if (flight.OnGround is PendingFlight ground)
                return OrderOnGround(flight, ground, mission);
            GroupMission before = flight.Mission;
            List<RoutePoint> route = flight.Route.ToList();
            flight.Mission = mission;
            flight.Route.Clear();
            string refused = CarryFlight(flight);
            if (refused == null)
            {
                // (Not when it is over at once: a strike over its base already, told so.) ((Rework G10) Nor a sortie on a front: told once, as it takes off, FrontSupports.TookOff.)
                // ((1.0.4) Nor an order given on the ground, told in its take-off line: FlyOrder.)
                if (flight.Mission != null && flight.Mission.Kind != MissionKind.FrontSupport && !_quiet)
                    _state.Tell(flight.SideId, $"{flight.Name}: {Describe(flight)}.", MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
                return null;
            }
            flight.Mission = before;
            flight.Route.Clear();
            flight.Route.AddRange(route);
            return refused;
        }

        // ((1.0.5, A1) An order given by `give` without its routine line (Assign's, a flight's); what it returns.)
        internal string Quietly(Func<string> give)
        {
            bool was = _quiet;
            _quiet = true;
            try
            {
                return give();
            }
            finally
            {
                _quiet = was;
            }
        }

        private string Assign(TaskForce taskForce, GroupMission mission)
        {
            if (!taskForce.AtSea)
                return $"{taskForce.Name} is in port. Sortie it first.";
            if (taskForce.Convoy != null)
                return $"{taskForce.Name} is a convoy: it sails for its port.";
            GroupMission before = taskForce.Mission;
            List<RoutePoint> route = taskForce.Route.ToList();
            taskForce.Mission = mission;
            taskForce.Route.Clear();
            string refused = Carry(taskForce);
            if (refused == null)
            {
                // (Not when it is over at once: met already, told so.)
                // ((Rework G9) In Career, not for a group outside the player's post: its orders are its own superior's to hear.)
                // ((1.0.5, A1) Nor an order one of his commanders gives quietly (Quietly): a hunt's box moved after its
                // enemy, a hunt given on a reported contact, whose report is its one line.)
                if (taskForce.Mission != null && !_quiet && !(_state.Command?.NodeOf(taskForce.Id) is CommandNode node && !_state.Command.Inside(node)))
                    _state.Tell(taskForce.SideId, $"{taskForce.Name}: {Describe(taskForce)}.", MessageKind.Fleet, MessageLevel.Routine, taskForce.Position, taskForce.Id);
                UnloadingCut(taskForce, before);
                // (The player's own mission for it (not one of his commanders'): a firm quiet ends if it sends it at the enemy it
                // fought, Battles.Reordered.)
                if (_state.IsPlayerSide(taskForce.SideId) && !(_state.Command?.Automatic(taskForce.Id) ?? false))
                    Battles.Reordered(_state, taskForce);
                return null;
            }
            taskForce.Mission = before;
            taskForce.Route.Clear();
            taskForce.Route.AddRange(route);
            return refused;
        }

        // (Rework I5: any new order silently cut the 8 h short) A landing group's unloading over a beach (`before`, its
        // LandBeach mission under way, HoldSince set) ended by another order: its player warned, an alert (the game's toast), what it costs: the
        // hours done lost, the beachhead not established (or not reinforced) until a landing unloads there in full.
        // (The alert: Invasions.TellUnloadingCut.)
        private void UnloadingCut(Mover mover, GroupMission before)
        {
            if (mover.Mission != before)
                _invasions?.TellUnloadingCut(mover, before);
        }

        // Each side's view of the enemy, built once a step (Update) when a hunt needs it.
        private readonly Dictionary<string, SideView> _views = new Dictionary<string, SideView>();

        private SideView View(string sideId) => _views.TryGetValue(sideId, out SideView view) ? view : _views[sideId] = _view(sideId);

        // Each step: every task force and flight with a mission carries it on (a flight going home has done with its own).
        public void Update()
        {
            _views.Clear();
            EndStaleMeetings();
            // (0.24.3) Flights at bingo flying to a tanker: tanked and on with their mission, or home.
            foreach (Flight bingo in _state.Flights.Where(f => f.BingoTankerId != 0).ToList())
                BingoStep(bingo);
            foreach (Flight flight in _state.Flights.Where(f => f.Mission != null && f.BingoTankerId == 0).ToList())
            {
                if (flight.Returning)
                {
                    flight.Mission = null;
                    continue;
                }
                if (Withdrawing(flight))
                    continue;
                string refused = CarryFlight(flight);
                if (refused != null)
                {
                    _state.Tell(flight.SideId, $"{flight.Name}: {Describe(flight)} given up ({refused})", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                    flight.Mission = null;
                }
            }
            foreach (TaskForce taskForce in _state.TaskForces.Where(t => t.Mission != null).ToList())
            {
                if (!taskForce.AtSea)
                {
                    // ((Arriving after Return to port included) In as ordered: under the player's direct control, told as the
                    // "needs orders" stop; run by its commander, its commander sees to it (AI/PlayerCommand: a ready reserve once refitted).)
                    if (taskForce.Mission.Kind == MissionKind.ReturnToPort && CommandTree.DirectlyCommanded(_state, taskForce))
                        OrderOver(taskForce, $"{taskForce.Name} is in {_state.Base(taskForce.PortId)?.name}, as ordered: it waits for orders.");
                    taskForce.Mission = null;
                    continue;
                }
                if (Withdrawing(taskForce))
                {
                    // (At its own speed: the pace was the mission's, 0.22.)
                    taskForce.Mission.PaceKnots = 0;
                    continue;
                }
                string refused = Carry(taskForce);
                if (refused != null)
                {
                    // (R2: a landing's mission line now carries its countdown, "invading X, ours 13:00Z (...)",
                    // which read oddly before "given up": its own words.)
                    string text = taskForce.Mission.Kind == MissionKind.Invade
                        ? $"{taskForce.Name} gives up the landing at {_state.Base(taskForce.Mission.BaseId)?.name ?? "the enemy port"}: {refused}"
                        : $"{taskForce.Name}: {Describe(taskForce)} given up ({refused})";
                    // ((Rework F1) A group run by its commander: routine, its "needs orders" telling the player once;
                    // one under his direct control: the "needs orders" stop. OrderOver.)
                    OrderOver(taskForce, text);
                    taskForce.Mission = null;
                }
            }
        }

        // Breaking away from an avoided contact, on its withdrawal course (Battles.Withdraw): the mission waits until that is
        // flown (0.22: a landing's hold, a follow or an escort plotted its course again at once, and an Avoid didn't move it).
        private bool Withdrawing(Mover mover) =>
            mover.Route.Count > 0 && _state.Disengaged.Any(d => d.WithdrawingId == mover.Id
                                                                && GeoPoint.DistanceNm(mover.Route[mover.Route.Count - 1].Point, d.WithdrawTo) <= 0.5);

        // A course aimed at something that moves (a follow's station, a meeting point, an escort's station, a cover's
        // group) is plotted again at most every ReplanMinutes of campaign time, however far it has moved (0.22: every mile
        // was a new sea route, each a search of the whole grid at high time compression), unless the course is done.
        public const double ReplanMinutes = 5;

        private bool Replanned(GroupMission m) => m.AimedTime != default && (_state.Now - m.AimedTime).TotalMinutes < ReplanMinutes;

        // Station keeping (a follow's, an escort's; 0.22). While the other holds, within
        // ArrivedOnStationNm it stops there; its course run out, it holds until the station has drifted StationSlackNm from it
        // (stopped within half a mile, half a mile off a step later, it plotted a new course every second or third step).
        // While the other sails on (its `course` at the station), it sails with it at its pace (Pace), on a course for `aim`:
        // where its station will be LeadMinutes on, along the other's route (Along), plotted again once that has moved a
        // mile from where it aimed or the course is done, at most every ReplanMinutes (it sprinted to its station, stopped
        // there and sprinted again, 40 % of the time stopped; and it waited at each of the other's turns).
        public const double ArrivedOnStationNm = 0.5, StationSlackNm = 2, LeadMinutes = 2 * ReplanMinutes, PaceGainKnots = 4;

        // How far along its route the other sails in LeadMinutes ((rework A) at its map speed, 6x its own: Movement.MapKnots. At its own
        // speed the aim lay 2 nm on, reached in a minute or two, and the escort stopped there until the next plot, ReplanMinutes on: the
        // 0.22 sprint and stop. 12 nm on for a 12 kn convoy now, the 6 nm it sails between two plots twice over.)
        private static double LeadNm(TaskForce other) => Movement.MapKnots(other) * LeadMinutes / 60;

        // (Rework A) The other's pace in our own knots: its map speed over our factor (Movement.MapFactor), its own speed while both sail at
        // 6x; a carrier's group held to its real speed for a slow flight coming home (TaskForce.AtRealSpeed) is a sixth of it to a group
        // still at 6x.
        private static double PaceOf(TaskForce taskForce, TaskForce other) => Movement.MapKnots(other) / Movement.MapFactor(taskForce);

        // The point `nm` on along a group's route from where it is, and the heading of its leg there (its last point, past
        // the end). (Rework A: also where a carrier's flight meets her, CarrierAir.Intercept.)
        public static (GeoPoint Point, double Bearing) Along(Mover other, double nm)
        {
            GeoPoint from = other.Position;
            double bearing = 0;
            foreach (RoutePoint next in other.Route)
            {
                double leg = GeoPoint.DistanceNm(from, next.Point);
                if (leg < 0.01)
                    continue;
                bearing = GeoPoint.BearingDeg(from, next.Point);
                if (leg >= nm)
                    return (GeoPoint.Offset(from, bearing, nm), bearing);
                nm -= leg;
                from = next.Point;
            }
            return (from, bearing);
        }

        private string KeepStation(TaskForce taskForce, GroupMission m, TaskForce other, GeoPoint station, double? heading, GeoPoint aim)
        {
            if (heading is not double course)
            {
                m.PaceKnots = 0;
                double off = GeoPoint.DistanceNm(taskForce.Position, station);
                if (off < ArrivedOnStationNm)
                {
                    taskForce.Route.Clear();
                    return null;
                }
                if (m.AimedAt != null && (taskForce.Route.Count > 0 ? GeoPoint.DistanceNm(m.AimedAt.Value, station) <= 1 || Replanned(m) : off <= StationSlackNm))
                    return null;
                return Plot(taskForce, m, station);
            }
            m.PaceKnots = Pace(taskForce, station, course, PaceOf(taskForce, other));
            if (m.AimedAt != null && (Replanned(m) || taskForce.Route.Count > 0 && GeoPoint.DistanceNm(m.AimedAt.Value, aim) <= 1))
                return null;
            return Plot(taskForce, m, aim);
        }

        // Its pace on station: the other's speed, faster when behind its station, slower when ahead of it (PaceGainKnots a mile
        // along the other's course). Off station (more than StationSlackNm from it, or OffTrackNm off its line) it sails at its
        // own speed (0) to get there: by the error along the course alone, a follower abeam of its station counted as on it,
        // or ahead, and closed 10 nm at 4 kn.
        // (Rework A) Ahead of it, it never sails at its own speed: well ahead (more than StationSlackNm along the other's course) it slows
        // to the least pace (1 kn) and lets its station come up; ahead within that and no more than StationSlackNm off its line (the
        // other's turn: its station swung round the corner), at the pace on station. At its own speed it sailed on to where it aimed
        // (LeadNm on, 12 nm at 6x) and stopped there until the next plot, then sprinted on again, the 0.22 sprint and stop (a group that
        // came out ahead, a convoy's turn, a convoy leaving port); behind or off to the side, its own speed as before.
        // ((A frigate from Sasebo joining a group off Taiwan that sailed towards her was travelling at 1 kn) Waiting for
        // its station is for a group just ahead of it, on its way: within WaitAheadNm along the other's course and no further off its line than
        // it is ahead. Further (800 nm up the other's course, which ends long before her), or off to the side, it sails at its own speed for
        // where it aimed, and waits only once that close.
        public const double OffTrackNm = 1, WaitAheadNm = 30;

        internal static double Pace(TaskForce taskForce, GeoPoint station, double course, double otherKnots)
        {
            double off = GeoPoint.DistanceNm(station, taskForce.Position);
            if (off < 0.01)
                return Math.Max(1, otherKnots);
            double angle = (GeoPoint.BearingDeg(station, taskForce.Position) - course) * Math.PI / 180;
            double along = off * Math.Cos(angle), across = off * Math.Sin(angle);
            if (along > StationSlackNm)
                return along <= WaitAheadNm && Math.Abs(across) <= along ? 1 : 0;
            bool ahead = along > 0 && Math.Abs(across) <= StationSlackNm;
            if (!ahead && (off > StationSlackNm || Math.Abs(across) > OffTrackNm))
                return 0;
            return Math.Max(1, otherKnots - PaceGainKnots * along);
        }

        // A course for a station (or where it will be), at sea even near a port of ours (Orders.SetCourse enterPort).
        private string Plot(TaskForce taskForce, GroupMission m, GeoPoint at)
        {
            m.AimedAt = at;
            m.AimedTime = _state.Now;
            string refused = _orders.SetCourse(taskForce, at, append: false, enterPort: false);
            taskForce.DestinationPortId = null;
            return refused;
        }

        // "patrolling 35°N 140°E", "hunting near 35°N 140°E", "escorting Convoy 3", "on combat air patrol over 35°N 140°E",
        // "covering DESRON 15", "searching round 35°N 140°E"
        public string Describe(Mover mover)
        {
            GroupMission m = mover?.Mission;
            if (m == null)
                return null;
            switch (m.Kind)
            {
                // (0.24) "patrolling a drawn area (5 corners)"
                case MissionKind.Patrol:
                    return DrawnAreas.Is(m) ? $"patrolling a drawn area ({m.Area.Count} corners)" : $"patrolling round {Where(m.Point)}, a box {AreaOf(m) * 2:0} nm across";
                case MissionKind.Hunt:
                    // ((1.0.5, A1: no MISSION panel text gives the exact place of an enemy his side does not hold) A region's
                    // hunt of a reported contact (AI.Commander.HuntsReported): its box's place unsaid, until his side holds the contact.)
                    // (Held only on a stale contact: named, without a place, AI.Commander.HuntWithoutPlace.)
                    if (AI.Commander.HuntWithoutPlace(_state, mover) is string unplaced)
                        return $"{unplaced}, a box {AreaOf(m) * 2:0} nm across";
                    if (DrawnAreas.Is(m))
                        return $"hunting in a drawn area ({m.Area.Count} corners)" + (m.TargetId != 0 ? ", closing with an enemy group" : "");
                    return m.TargetId != 0 ? $"hunting near {Where(m.Point)} (a box {AreaOf(m) * 2:0} nm across), closing with an enemy group"
                        : $"hunting near {Where(m.Point)}, a box {AreaOf(m) * 2:0} nm across";
                case MissionKind.Cap:
                    return (DrawnAreas.Is(m) ? $"on combat air patrol over a drawn area ({m.Area.Count} corners)" : $"on combat air patrol over {Where(m.Point)}")
                           + (IsRelieved(mover) ? ", relieved" : "");
                case MissionKind.Cover:
                    return $"covering {_state.Mover(m.TargetId)?.Name ?? "a group of ours"}" + (IsRelieved(mover) ? ", relieved" : "");
                case MissionKind.CoverLane:
                    return $"covering {LaneName(Lanes?.Network.Segment(m.SegmentId))}";
                case MissionKind.Search when m.SegmentId != null:
                    return $"covering {LaneName(Lanes?.Network.Segment(m.SegmentId))}, searching round {Where(m.Point)}" + (IsRelieved(mover) ? ", relieved" : "");
                case MissionKind.Search:
                    return (DrawnAreas.Is(m) ? $"searching a drawn area ({m.Area.Count} corners)" : $"searching round {Where(m.Point)}, a box {AreaOf(m) * 2:0} nm across")
                           + (IsRelieved(mover) ? ", relieved" : "");
                case MissionKind.Follow:
                    return $"following {_state.Mover(m.TargetId)?.Name ?? "a group of ours"}";
                case MissionKind.Rendezvous:
                    return $"sailing to meet {_state.Mover(m.TargetId)?.Name ?? "a group of ours"}";
                case MissionKind.Join:
                    return $"sailing to join {_state.Mover(m.TargetId)?.Name ?? "a group of ours"}";
                case MissionKind.Replenish:
                    return $"replenishing {_state.Mover(m.TargetId)?.Name ?? "a group of ours"}";
                case MissionKind.StrikeBase:
                    // (0.23) "flying to strike Longtian AB, launching its missiles 608 nm out" for stand-off missiles.
                    double release = mover is Flight striker && Strikes != null ? Strikes.ReleaseOf(striker).Release : 0;
                    return $"flying to strike {_state.Base(m.BaseId)?.name ?? "an enemy base"}" + (release > BaseStrikes.OverNm ? $", launching its missiles {release:N0} nm out" : "");
                case MissionKind.StrikeRail:
                    return $"flying to strike the rail at {Strikes?.Fronts?.Rail?.Node(m.RailNodeId)?.name ?? "an enemy junction"}";
                case MissionKind.StrikeSite:
                    return DescribeSite(mover, m);
                case MissionKind.FrontSupport:
                    return m.HoldSince != null ? $"over the {Support?.Phrase(m.FrontId)}, bombing" : $"flying to the {Support?.Phrase(m.FrontId)}, on front support";
                case MissionKind.Refuel:
                    // (0.23) "flying to refuel Ripper 1, then Ripper 2" on its round after a battle.
                    List<string> then = m.Then.Select(id => _state.Mover(id)?.Name).Where(n => n != null).ToList();
                    return $"flying to refuel {_state.Mover(m.TargetId)?.Name ?? "a flight of ours"}" + (then.Count > 0 ? $", then {Story.Join(then)}" : "");
                case MissionKind.TankerStation:
                    return $"on tanker station over {Where(m.Point)}";
                case MissionKind.ReturnToPort:
                    return $"returning to {_state.Base(m.BaseId)?.name ?? "port"}";
                case MissionKind.CoverLanding:
                    return $"covering the landing of {_state.Mover(m.TargetId)?.Name ?? "a group of ours"}";
                case MissionKind.GuardBase:
                    return $"guarding {_state.Base(m.BaseId)?.name ?? "a base of ours"}" + (m.TargetId != 0 ? ", closing with an enemy group" : "");
                case MissionKind.Invade:
                    string port = _state.Base(m.BaseId)?.name ?? "an enemy port";
                    // (Held back by its defences ashore, or its clock stopped by enemy warships near.)
                    switch (mover is TaskForce landing && _state.Base(m.BaseId) is BaseDefinition b ? _invasions.StateOf(landing, b, m.HoldSince) : Invasions.HoldState.Sailing)
                    {
                        case Invasions.HoldState.Running:
                            return $"invading {port}, ours {TimeText.Countdown(_state.Now, Invasions.HoursToGo(m.HoldSince.Value, _state.Now))}";
                        case Invasions.HoldState.Paused:
                            return $"invading {port}, {TimeText.Span(Invasions.HoursToGo(m.HoldSince.Value, _state.Now))} to go, stopped by enemy warships within {Invasions.InvadeNm:0} nm";
                        case Invasions.HoldState.Beach:
                            return $"off {port}: its defences ashore must all be destroyed before the hold can begin";
                        // ((Rework I4) The battle ashore decides it.)
                        // (Waiting out the InvadeHours since its approach's contact: "off Varna: its battalions go ashore at 14:00Z".)
                        case Invasions.HoldState.Ashore:
                            return _invasions.GoesAshoreAt(mover as TaskForce, _state.Base(m.BaseId)) is DateTime at
                                ? $"off {port}: its battalions go ashore at {TimeText.At(at, _state.Now)}"
                                : $"off {port}: the battle ashore takes it once every defender is destroyed";
                        default:
                            return $"sailing to invade {port}";
                    }
                // ((Rework I5) "unloading over the beach near Hamhung, done 14:00Z", "off the beach ...: the battle for it", "sailing to land ...".)
                case MissionKind.LandBeach:
                    LandCell beachCell = _invasions.Fronts?.Map?.Cell(m.CellId);
                    string beach = beachCell != null ? _invasions.BeachName(beachCell) : "a beach";
                    bool own = beachCell != null && _invasions.Fronts.OwnerOf(beachCell) == mover.SideId;
                    // ((1.0.3, C4, "2. Troops too") Troops landing through a supply harbour of ours: said so.)
                    bool harbourLanding = own && _invasions.BeachheadAt(beachCell, mover.SideId)?.Harbour == true;
                    string ourPlace = harbourLanding ? "our supply harbour" : "our beachhead";
                    if (m.HoldSince is DateTime unloading)
                        return $"unloading {(harbourLanding ? "at the supply harbour" : "over the beach")} {Invasions.At(beach)}, done {TimeText.Countdown(_state.Now, Math.Max(0, Invasions.BeachUnloadHours - (_state.Now - unloading).TotalHours))}";
                    if (mover is TaskForce lander && Invasions.InBeachReach(lander, m.Point))
                        return own ? $"off {ourPlace} {Invasions.At(beach)}" : $"off the beach {Invasions.At(beach)}: the battle for it";
                    return own ? (harbourLanding ? $"sailing to land troops at our supply harbour {Invasions.At(beach)}" : $"sailing to reinforce our beachhead {Invasions.At(beach)}")
                        : $"sailing to land on the beach {Invasions.At(beach)}";
                // ((1.0.3, C4, the design's card) "setting up a supply harbour near Incheon, done 21:40Z (5 h 20 min)", "sailing to set up ...".)
                case MissionKind.SupplyHarbour:
                    LandCell harbourCell = _invasions?.Fronts?.Map?.Cell(m.CellId);
                    string harbour = Invasions.At((harbourCell != null ? _invasions.BeachName(harbourCell) : null) ?? "a coast of ours");
                    return m.HoldSince is DateTime since
                        ? $"setting up a supply harbour {harbour}, done {TimeText.Countdown(_state.Now, Math.Max(0, Invasions.HarbourUnloadHours - (_state.Now - since).TotalHours))}"
                        : $"sailing to set up a supply harbour {harbour}";
                default:
                    return $"escorting {_state.Mover(m.TargetId)?.Name ?? "a convoy"}";
            }
        }

        // ((1.0.3, C4, the design's card, variant B) How far a supply harbour's unloading is, 0 to 1 (its bar under the Mission field);
        // null while it sails or for any other mission.
        public double? HarbourProgress(Mover mover) =>
            mover?.Mission?.Kind == MissionKind.SupplyHarbour && mover.Mission.HoldSince is DateTime since
                ? Math.Max(0, Math.Min(1, (_state.Now - since).TotalHours / Invasions.HarbourUnloadHours)) : (double?)null;

        // ((1.0.3, C4) A supply harbour's course: unloading (HoldSince set: Invasions.HarbourStep sets it up after HarbourUnloadHours), it holds
        // off its beach; over once its record is gone (broken off, Invasions.BreakOff, which tells it); within Invasions.BeachNm of its beach the
        // unloading begins (told, the record's LandedAt then: the map shows it from now); else a course for it, again once that ends.)
        private string HarbourRound(TaskForce taskForce, GroupMission m)
        {
            Beachhead head = _invasions?.HarbourOf(taskForce);
            if (head == null || head.CellId != m.CellId)
                return "the supply harbour it was to set up is gone";
            if (m.HoldSince != null)
            {
                taskForce.Route.Clear();
                return null;
            }
            if (Invasions.InBeachReach(taskForce, m.Point))
            {
                taskForce.Route.Clear();
                m.HoldSince = _state.Now;
                head.LandedAt = _state.Now;
                _state.Tell(taskForce.SideId, $"{taskForce.Name} unloads off the coast {Invasions.At(head.Name)}: the supply harbour is set up at "
                                              + $"{TimeText.At(_state.Now.AddHours(Invasions.HarbourUnloadHours), _state.Now)} ({Invasions.HarbourUnloadHours:0} h) if it stays.",
                            MessageKind.Landing, MessageLevel.Notice, taskForce.Position, taskForce.Id);
                return null;
            }
            if (taskForce.Route.Count > 0 && m.AimedAt != null)
                return null;
            m.AimedAt = m.Point;
            string course = _orders.SetCourse(taskForce, m.Point, append: false, enterPort: false);
            taskForce.DestinationPortId = null;
            return course;
        }

        private static string Where(GeoPoint p) =>
            $"{Math.Abs(p.Lat):0.0}°{(p.Lat >= 0 ? "N" : "S")} {Math.Abs(GeoPoint.Lon180(p.Lon)):0.0}°{(GeoPoint.Lon180(p.Lon) >= 0 ? "E" : "W")}";

        // The orders the mission needs now; a reason when it can't be carried on.
        private string Carry(TaskForce taskForce)
        {
            GroupMission m = taskForce.Mission;
            switch (m.Kind)
            {
                case MissionKind.Escort:
                    return Escort(taskForce, m);
                case MissionKind.Follow:
                case MissionKind.Replenish:
                    return Follow(taskForce, m);
                case MissionKind.Rendezvous:
                case MissionKind.Join:
                    return Meet(taskForce, m);
                case MissionKind.Invade:
                    return Invade(taskForce, m);
                // ((Rework I5) A landing on a beach.)
                case MissionKind.LandBeach:
                    return LandBeachRound(taskForce, m);
                // ((1.0.3, C4) A supply harbour.)
                case MissionKind.SupplyHarbour:
                    return HarbourRound(taskForce, m);
                case MissionKind.CoverLane:
                    return CoverLaneRound(taskForce, m);
                // ((Rework F1) The three new orders.)
                case MissionKind.ReturnToPort:
                    return ReturnRound(taskForce, m);
                case MissionKind.CoverLanding:
                    return CoverLandingRound(taskForce, m);
                case MissionKind.GuardBase:
                    return GuardRound(taskForce, m);
                case MissionKind.Hunt:
                    KnownEnemy quarry = Quarry(taskForce, m, View(taskForce.SideId));
                    if (quarry != null)
                    {
                        if (m.TargetId != quarry.MoverId)
                            m.AimedAt = null;
                        m.TargetId = quarry.MoverId;
                        return Aim(taskForce, m, quarry);
                    }
                    if (m.TargetId != 0)
                    {
                        // The quarry lost or gone: back to the area.
                        m.TargetId = 0;
                        m.AimedAt = null;
                        taskForce.Route.Clear();
                    }
                    return PatrolRound(taskForce, m);
                default:
                    return PatrolRound(taskForce, m);
            }
        }

        // A flight's mission: its legs when its last round is done (Cap, Search), the group followed (Cover); a reason when
        // it can't be carried on.
        private string CarryFlight(Flight flight)
        {
            GroupMission m = flight.Mission;
            switch (m.Kind)
            {
                case MissionKind.Cover:
                    TaskForce group = _state.Mover(m.TargetId) as TaskForce;
                    if (group == null || !group.AtSea)
                    {
                        _state.Tell(flight.SideId, $"{flight.Name}: {(group == null ? "the group it covered is gone" : $"{group.Name} is in port")}, cover over.",
                            MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                        flight.Mission = null;
                        _orders.ReturnToBase(flight);
                        return null;
                    }
                    if (flight.Route.Count > 0 && GeoPoint.DistanceNm(m.Point, group.Position) <= CoverReplotNm)
                        return null;
                    m.Point = group.Position;
                    Fly(flight, Orbit(m.Point, CapOrbitNm, flight.Position));
                    return null;
                case MissionKind.Search:
                    // ((Rework N4) A search covering a lane whose segment is gone (the lane redrawn over other water, its base taken): over.)
                    if (m.SegmentId != null && Lanes?.Network.Segment(m.SegmentId) == null)
                    {
                        _state.Tell(flight.SideId, $"{flight.Name}: the lane it covered is gone, cover over.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                        flight.Mission = null;
                        _orders.ReturnToBase(flight);
                        return null;
                    }
                    if (flight.Route.Count == 0)
                        Fly(flight, Legs(m, flight.Position));
                    return null;
                case MissionKind.StrikeBase:
                    // (Over it: the strike, and home. The base no longer the enemy's: over, home.)
                    BaseDefinition target = _state.Base(m.BaseId);
                    string owner = target == null ? null : _state.OwnerOf(target.id);
                    if (owner == null || owner == flight.SideId || Strikes == null)
                    {
                        _state.Tell(flight.SideId, $"{flight.Name}: {target?.name ?? "the base"} is no longer the enemy's, strike over.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                        flight.Mission = null;
                        _orders.ReturnToBase(flight);
                        return null;
                    }
                    // (0.23: strike from a distance where it can release its weapons) Stand-off missiles are let go
                    // from their release (BaseStrikes.ReleaseNm: about 90 % of their range, never inside their minimum) and fly on
                    // as salvos (Release); it flies to its launch point first (out again from inside its minimum). Bombs over it.
                    var (release, nearest) = Strikes.ReleaseOf(flight);
                    if (release > BaseStrikes.OverNm)
                    {
                        if (BaseStrikes.Releases(m.Point, flight.Position, release, nearest))
                        {
                            Strikes.Release(flight, target);
                            return null;
                        }
                        GeoPoint launch = BaseStrikes.LaunchPoint(m.Point, flight.Position, release, nearest);
                        if (flight.Route.Count == 0
                            || Math.Abs(GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, m.Point) - GeoPoint.DistanceNm(launch, m.Point)) > BaseStrikes.ReleaseSlackNm)
                            Fly(flight, new List<GeoPoint> { launch });
                        return null;
                    }
                    if (GeoPoint.DistanceNm(flight.Position, m.Point) <= BaseStrikes.OverNm)
                    {
                        Strikes.Strike(flight, target);
                        return null;
                    }
                    if (flight.Route.Count == 0)
                        Fly(flight, new List<GeoPoint> { m.Point });
                    return null;
                case MissionKind.StrikeRail:
                    // ((Rework I3) A rail node: over it, or within its stand-off missiles' release, the strike (BaseStrikes.
                    // StrikeRail: resolved at once); the node no longer the enemy's (taken, the land war gone), over, home.)
                    string holder = Strikes?.RailHolder(m.RailNodeId);
                    if (holder == null || holder == flight.SideId)
                    {
                        _state.Tell(flight.SideId, $"{flight.Name}: the rail at {Strikes?.Fronts?.Rail?.Node(m.RailNodeId)?.name ?? "its target"} is no longer the enemy's, strike over.",
                                    MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                        flight.Mission = null;
                        _orders.ReturnToBase(flight);
                        return null;
                    }
                    // ((Closed after a hit) Cut by another strike since this one was sent, so no
                    // target now: called off with its weapons aboard, as when the node changes hands, not flown on to strike nothing.)
                    if (Strikes.RailClosedWhy(m.RailNodeId) is string closed)
                    {
                        _state.Tell(flight.SideId, $"{flight.Name}: {closed} Strike over.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                        flight.Mission = null;
                        _orders.ReturnToBase(flight);
                        return null;
                    }
                    var (railRelease, railNearest) = Strikes.ReleaseOf(flight);
                    if (railRelease > BaseStrikes.OverNm ? BaseStrikes.Releases(m.Point, flight.Position, railRelease, railNearest)
                            : GeoPoint.DistanceNm(flight.Position, m.Point) <= BaseStrikes.OverNm)
                    {
                        Strikes.StrikeRail(flight, m.RailNodeId);
                        return null;
                    }
                    GeoPoint railAt = BaseStrikes.LaunchPoint(m.Point, flight.Position, railRelease, railNearest);
                    if (flight.Route.Count == 0
                        || Math.Abs(GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, m.Point) - GeoPoint.DistanceNm(railAt, m.Point)) > BaseStrikes.ReleaseSlackNm)
                        Fly(flight, new List<GeoPoint> { railAt });
                    return null;
                case MissionKind.StrikeSite:
                    CarrySite(flight, m);
                    return null;
                // ((Rework G10) A squadron on a front.)
                case MissionKind.FrontSupport:
                    CarryFront(flight, m);
                    return null;
                case MissionKind.Refuel:
                    Refuel(flight, m);
                    return null;
                case MissionKind.TankerStation:
                    if (flight.Route.Count == 0)
                        Fly(flight, Orbit(m.Point, CapOrbitNm, flight.Position));
                    OnStation(flight, m);
                    return null;
                default:
                    if (flight.Route.Count == 0)
                        Fly(flight, Legs(m, flight.Position));
                    return null;
            }
        }

        // (0.22 R5) A tanker's Refuel: the other flight landed or gone, over (told; holding). Within Tankers.MeetNm, its tanks
        // filled from the load (told), the mission over: holding there, or home once the load is given. Else a course for where the
        // other will be (along its course, as far as it flies while the tanker closes), every step.
        // (0.23) On its round after a battle, on to the next flight of it (NextOfRound), told.
        private void Refuel(Flight tanker, GroupMission m)
        {
            Flight receiver = _state.Mover(m.TargetId) as Flight;
            if (Tankers.ReceiverRefused(_state, tanker, receiver) != null)
            {
                Flight then = NextOfRound(tanker, m);
                _state.Tell(tanker.SideId, $"{tanker.Name}: {receiver?.Name ?? "the flight it was to refuel"} has landed or is gone, refuelling over; {(then != null ? $"on to {then.Name}" : "holding")}.",
                    MessageKind.Air, MessageLevel.Notice, tanker.Position, tanker.Id);
                tanker.Mission = null;
                tanker.Route.Clear();
                if (then != null)
                    OnTo(tanker, m, then);
                return;
            }
            double nm = GeoPoint.DistanceNm(tanker.Position, receiver.Position);
            if (nm <= Tankers.MeetNm)
            {
                double given = Tankers.Give(Catalog, tanker, receiver);
                tanker.Mission = null;
                tanker.Route.Clear();
                bool empty = tanker.TankerFuelT < Tankers.EmptyT;
                Flight next = empty ? null : NextOfRound(tanker, m);
                string load = Tankers.Describe(tanker.TankerFuelT, Tankers.Capacity(_state.Definition, tanker.UnitIni));
                string onward = next != null ? $"on to {next.Name}, {load} left" : $"holding, {load} left";
                _state.Tell(tanker.SideId, given >= Tankers.MinT
                        ? $"{tanker.Name} has refuelled {receiver.Name}: {given:N1} t given, its fuel {100 * receiver.FuelNm / receiver.MaxFuelNm:0} %; {tanker.Name} {(empty ? "has given its load, home" : onward)}."
                        : $"{tanker.Name} has met {receiver.Name}: its tanks are full, nothing given; {(next != null ? $"on to {next.Name}" : "holding")}.",
                    MessageKind.Air, MessageLevel.Notice, tanker.Position, tanker.Id);
                // (The receiver that turned to meet it back on its course, or home.)
                if (receiver.MeetingTankerId == tanker.Id)
                    EndMeeting(receiver, StillMeeting(receiver));
                if (empty)
                    _orders.ReturnToBase(tanker, "its load given");
                else if (next != null)
                    OnTo(tanker, m, next);
                return;
            }
            // One on a mission at first, free now (its mission over, home at bingo): it turns to meet the tanker, once an order (a course
            // the player gives it afterwards ends the meeting for good).
            // (Only if it could still get home from the meeting point.)
            if (!m.MeetingStarted && CanMeet(receiver))
            {
                m.MeetingStarted = true;
                if (SafeToMeet(receiver, MeetPoint(tanker, receiver)))
                {
                    StartMeeting(receiver, tanker);
                    _state.Tell(tanker.SideId, $"{receiver.Name} turns to meet {tanker.Name}.", MessageKind.Air, MessageLevel.Routine, receiver.Position, receiver.Id);
                }
                else
                    _state.Tell(tanker.SideId, $"{receiver.Name} is too short of fuel to turn to meet {tanker.Name} and get home: it keeps its course, {tanker.Name} flies to it.",
                        MessageKind.Air, MessageLevel.Routine, receiver.Position, receiver.Id);
            }
            // Meeting, but no longer able to get home from the meeting point were the tanker not to come (each step): back on its
            // course, home if it was going home (told); the tanker catches it there.
            if (receiver.MeetingTankerId == tanker.Id && StillMeeting(receiver) && !SafeToMeet(receiver, MeetPoint(tanker, receiver)))
            {
                EndMeeting(receiver, restore: true);
                _state.Tell(tanker.SideId, $"{receiver.Name} is too short of fuel to wait for {tanker.Name}: back on its course{(receiver.Returning ? " home" : "")}, {tanker.Name} flies to it.",
                    MessageKind.Air, MessageLevel.Notice, receiver.Position, receiver.Id);
            }
            GeoPoint target;
            if (receiver.MeetingTankerId == tanker.Id && StillMeeting(receiver))
            {
                // Meeting: each flies straight at the other, to the point where they meet at their speeds, plotted again each step.
                target = MeetPoint(tanker, receiver);
                receiver.Route.Clear();
                receiver.Route.Add(new RoutePoint { Point = target, IsWaypoint = true });
                receiver.MeetingAt = target;
            }
            else
            {
                if (receiver.MeetingTankerId == tanker.Id)
                    EndMeeting(receiver, restore: false);
                // On its own course: where the tanker can catch it; a faster flight opening can't be (told once): at it all the same.
                GeoPoint? intercept = Intercept(tanker, receiver);
                target = intercept ?? receiver.Position;
                if (intercept == null && !m.CantCatchTold)
                {
                    m.CantCatchTold = true;
                    _state.Tell(tanker.SideId, $"{tanker.Name} can't catch {receiver.Name}: faster and opening. Turn {receiver.Name} towards it, or give it a course to meet it.",
                        MessageKind.Air, MessageLevel.Notice, tanker.Position, tanker.Id);
                }
            }
            m.AimedAt = target;
            Fly(tanker, new List<GeoPoint> { target });
        }

        // (0.22 R5) A tanker on station (within CapOrbitNm + Tankers.MeetNm of its point): the flights of ours within Tankers.ServeNm
        // of the point below Tankers.TopUpShare of their fuel tank, the lowest first, each told; its load given, home. (0.25, audit F06)
        // What it has promised the flights sent to it is kept back from the others (KeepT): it stays on station, with their fuel, until
        // the last of them has tanked.
        private void OnStation(Flight tanker, GroupMission m)
        {
            if (GeoPoint.DistanceNm(tanker.Position, m.Point) > CapOrbitNm + Tankers.MeetNm)
                return;
            List<Flight> passing = _state.Flights
                .Where(f => f.SideId == tanker.SideId && f.MaxFuelNm > 0 && f.FuelNm < Tankers.TopUpShare * f.MaxFuelNm
                            && GeoPoint.DistanceNm(f.Position, m.Point) <= Tankers.ServeNm && Tankers.ReceiverRefused(_state, tanker, f) == null)
                .OrderBy(f => f.FuelNm / f.MaxFuelNm).ToList();
            foreach (Flight receiver in passing)
            {
                double given = Tankers.Give(Catalog, tanker, receiver, KeepT(tanker, m.Point, receiver));
                if (given >= Tankers.MinT)
                    _state.Tell(tanker.SideId, $"{receiver.Name} tanked from {tanker.Name} on station: {given:N1} t, its fuel {100 * receiver.FuelNm / receiver.MaxFuelNm:0} %.",
                        MessageKind.Air, MessageLevel.Routine, receiver.Position, receiver.Id);
                if (tanker.TankerFuelT < Tankers.EmptyT)
                    break;
            }
            if (tanker.TankerFuelT >= Tankers.EmptyT)
                return;
            tanker.Mission = null;
            _orders.ReturnToBase(tanker, "its load given");
        }

        // Four points round a centre (`radiusNm` out, north, east, south, west: a box's corners or a circle's quarters), from
        // the nearest to `from`.
        internal static List<GeoPoint> Orbit(GeoPoint center, double radiusNm, GeoPoint from)
        {
            List<GeoPoint> points = new[] { 0.0, 90, 180, 270 }.Select(b => GeoPoint.Offset(center, b, radiusNm)).ToList();
            int first = points.IndexOf(points.OrderBy(p => GeoPoint.DistanceNm(p, from)).First());
            return Enumerable.Range(0, points.Count).Select(i => points[(first + i) % points.Count]).ToList();
        }

        // A flight's round of an area: a drawn one's corners in their order (0.24), else the square's, from the nearest.
        private static List<GeoPoint> Legs(GroupMission m, GeoPoint from) =>
            DrawnAreas.Is(m) ? DrawnAreas.Round(m.Area, from) : Orbit(m.Point, AreaOf(m) * Math.Sqrt(2), from);

        // A flight's legs, flown straight.
        private static void Fly(Flight flight, List<GeoPoint> points)
        {
            flight.Route.Clear();
            foreach (GeoPoint p in points)
                flight.Route.Add(new RoutePoint { Point = p, IsWaypoint = true });
        }

        // (Rework N4) A Cover lane order's round: once its course is done, to the end of its segment further from it (the first time too:
        // from outside the corridor its course crosses into it on the way), and so back and forth along it; its segment gone (the lane
        // redrawn over other water, its base taken), over.
        private string CoverLaneRound(TaskForce taskForce, GroupMission m)
        {
            LaneSegment segment = Lanes?.Network.Segment(m.SegmentId);
            if (segment == null || segment.SideId != taskForce.SideId)
                return "the lane it covered is gone";
            // (Holding where it is since its last look, ReplanMinutes ago: no search of the sea every step.)
            if (taskForce.Route.Count > 0 || Replanned(m))
                return null;
            m.AimedTime = _state.Now;
            GeoPoint first = segment.Points[0], last = segment.Points[segment.Points.Count - 1];
            GeoPoint to = GeoPoint.DistanceNm(taskForce.Position, first) >= GeoPoint.DistanceNm(taskForce.Position, last) ? first : last;
            m.Point = to;
            string refused = _orders.SetCourse(taskForce, to, append: false, enterPort: false);
            taskForce.DestinationPortId = null;
            // (An end it can't sail to, another sea or a harbour: the middle of the segment; none: it holds there, on station all the same.)
            if (refused != null && _orders.SetCourse(taskForce, segment.Mid, append: false, enterPort: false) == null)
            {
                taskForce.DestinationPortId = null;
                return null;
            }
            return refused != null && segment.DistanceNm(taskForce.Position, Sim.Lanes.CorridorNm) > Sim.Lanes.CorridorNm ? refused : null;
        }

        // ((The AI checks whether its patrol's points are over land or too close to it) A square's
        // corner over land, in another sea than its middle (the far coast of an island or a peninsula: the course snapped it to the nearest
        // water, which could be the wrong side) or within PatrolCoastNm of a coast is pulled in towards the middle, a tenth of the way at a
        // time, to the first point at sea, in the middle's sea and clear of the coast; a corner with none is left out. Fewer than three clear
        // (narrow waters, a patrol off a harbour): the corners as they were, the course snapping them as before. Every square patrol of a
        // group, the commanders' and the player's; a drawn area's corners are the player's own and stay.
        public const double PatrolCoastNm = 10;

        internal static List<GeoPoint> SeaCorners(NavGrid nav, GeoPoint centre, List<GeoPoint> corners)
        {
            GeoPoint middle = nav.AtSea(centre);
            var clear = new List<GeoPoint>();
            foreach (GeoPoint corner in corners)
            {
                double bearing = GeoPoint.BearingDeg(corner, middle), nm = GeoPoint.DistanceNm(corner, middle);
                for (int step = 0; step < 10; step++)
                {
                    GeoPoint p = step == 0 ? corner : GeoPoint.Offset(corner, bearing, nm * step / 10);
                    if (!nav.IsNavigable(p) || nav.CoastDistanceNm(p) < PatrolCoastNm || !nav.SameSea(p, middle))
                        continue;
                    clear.Add(p);
                    break;
                }
            }
            // (One or two corners left are no round: a point to sit on, a line to shuttle along. The corners as they were then.)
            return clear.Count >= 3 ? clear : corners;
        }

        // Round the box's corners from the nearest, when the last round is done.
        private string PatrolRound(TaskForce taskForce, GroupMission m)
        {
            if (taskForce.Route.Count > 0)
                return null;
            // (0.24) A drawn area's corners in their order, from the nearest; the ship goes to the nearest water for one on land (the
            // course snaps to it), and at sea even near a port of ours. (0.25, audit F22) A square's corners too: a corner within
            // Orders.PortSnapNm of a port of ours was taken for an order into it, a carrier's flights recalled on every lap
            // (CarrierAir.PortOrdered) and the group sailing into the harbour and out again.
            bool drawn = DrawnAreas.Is(m);
            List<GeoPoint> corners = drawn ? DrawnAreas.Round(m.Area, taskForce.Position) : SeaCorners(_orders.Nav, m.Point, Orbit(m.Point, AreaOf(m) * Math.Sqrt(2), taskForce.Position));
            string refused = null;
            int plotted = 0;
            for (int i = 0; i < corners.Count; i++)
            {
                refused = _orders.SetCourse(taskForce, corners[i], append: plotted > 0, enterPort: false);
                if (refused == null)
                    plotted++;
            }
            // (None of its corners is a port of call.)
            taskForce.DestinationPortId = null;
            return plotted > 0 ? null : refused;
        }

        // The nearest enemy group (at sea: not aircraft) its side knows of within its reach (ReachOf) of the area, seen lately
        // (within FreshNm of where it was seen: a contact long lost isn't chased to an empty sea), a convoy as any other;
        // not one it has just broken away from (a quiet disengagement: an avoided contact), nor one it went
        // to and didn't find (Searched, for SearchedHours). Under Avoid contact it hunts nothing: it patrols. ((1.0.4) Warships only, which
        // passed convoys by, and Convoys only, which hunted them alone, are gone: State.Rules.)
        private KnownEnemy Quarry(TaskForce taskForce, GroupMission m, SideView view)
        {
            // (0.24) A drawn area: inside it, or within its margin of its edge (DrawnAreas.MarginNm).
            IEnumerable<KnownEnemy> near = DrawnAreas.Is(m)
                ? view.Enemies.Where(e => DrawnAreas.OutsideNm(m.Area, e.Position) <= DrawnAreas.MarginNm(m.Area))
                : view.EnemiesWithin(m.Point, ReachOf(m));
            return Quarry(taskForce, m, near);
        }

        // ((Rework F1) The same rules over the enemies `near`: a hunt's area, a guarded base's GuardNm.)
        private KnownEnemy Quarry(TaskForce taskForce, GroupMission m, IEnumerable<KnownEnemy> near)
        {
            if (taskForce.Rules == Rules.AvoidContact)
                return null;
            m.Searched.RemoveAll(s => _state.Now >= s.Until);
            return near
                .Where(e => e.Kind != ContactKind.Air && e.UncertaintyNm <= FreshNm)
                .Where(e => !_state.Disengaged.Any(d => d.Quiet && d.A == taskForce.Id && d.B == e.MoverId))
                .Where(e => !m.Searched.Any(s => s.MoverId == e.MoverId))
                .OrderBy(e => GeoPoint.DistanceNm(e.Position, taskForce.Position))
                .FirstOrDefault();
        }

        // A course for `target`, again once it has moved ReplotNm from where it was aimed at or the course is done.
        // Arrived where it was aimed and it isn't there (the contact was not fresh enough to be exact): given up for
        // SearchedHours, back to the area.
        private string Aim(TaskForce taskForce, GroupMission m, KnownEnemy quarry)
        {
            GeoPoint target = quarry.Position;
            if (taskForce.Route.Count == 0 && m.AimedAt != null && GeoPoint.DistanceNm(taskForce.Position, m.AimedAt.Value) <= ArrivedNm
                && GeoPoint.DistanceNm(m.AimedAt.Value, target) <= ReplotNm && quarry.UncertaintyNm > 0)
            {
                m.Searched.Add((quarry.MoverId, _state.Now.AddHours(SearchedHours)));
                m.TargetId = 0;
                m.AimedAt = null;
                return PatrolRound(taskForce, m);
            }
            if (m.AimedAt != null && taskForce.Route.Count > 0 && GeoPoint.DistanceNm(m.AimedAt.Value, target) <= ReplotNm)
                return null;
            if (GeoPoint.DistanceNm(taskForce.Position, target) <= ArrivedNm)
                return null;
            m.AimedAt = target;
            m.AimedTime = _state.Now;
            // (0.25, audit F47) At sea even near a port of ours (as Reaim and Plot): a quarry within Orders.PortSnapNm of one sent the group
            // to the port's quay, where it held, never within ArrivedNm of where it aimed (nor searched it), until the contact went stale;
            // a carrier recalled her flights (F22).
            string refused = _orders.SetCourse(taskForce, target, append: false, enterPort: false);
            taskForce.DestinationPortId = null;
            return refused;
        }

        // ((Rework I5, rounds I-2 and I-19) A landing on a beach: unloading (HoldSince set: FrontOutcomes.Beachheads frees it after
        // Invasions.BeachUnloadHours), it holds off the beach; else over once it can't land there any more (its reason: Invasions.BeachRefused);
        // within Invasions.BeachNm of its beach it holds there: the battle for an enemy beach comes (Invasions.BeachApproaches), and at one of
        // our beachheads its unloading begins (a reinforcement, its battalions ashore once done); else a course for it, again once that ends.)
        private string LandBeachRound(TaskForce taskForce, GroupMission m)
        {
            LandCell cell = _invasions.Fronts?.Map?.Cell(m.CellId);
            if (m.HoldSince != null)
            {
                taskForce.Route.Clear();
                return null;
            }
            if (_invasions.BeachRefused(taskForce, cell, m.Point, findBeach: false) is string refused)
                return refused;
            if (Invasions.InBeachReach(taskForce, m.Point))
            {
                taskForce.Route.Clear();
                if (_invasions.Fronts.OwnerOf(cell) == taskForce.SideId)
                {
                    m.HoldSince = _state.Now;
                    // ((1.0.3, C4) Through a supply harbour of ours: said so.)
                    bool harbour = _invasions.BeachheadAt(cell, taskForce.SideId)?.Harbour == true;
                    _state.Tell(taskForce.SideId, $"{taskForce.Name} unloads {(harbour ? "at the supply harbour" : "over the beach")} {Invasions.At(_invasions.BeachName(cell))}: "
                                                  + (_invasions.Battalions(taskForce) > 0 ? "its battalions are ashore at " : "the beachhead's stores are ashore at ")
                                                  + $"{TimeText.At(_state.Now.AddHours(Invasions.BeachUnloadHours), _state.Now)} ({Invasions.BeachUnloadHours:0} h) if it stays.",
                                MessageKind.Landing, MessageLevel.Notice, taskForce.Position, taskForce.Id);
                }
                return null;
            }
            if (taskForce.Route.Count > 0 && m.AimedAt != null)
                return null;
            m.AimedAt = m.Point;
            string course = _orders.SetCourse(taskForce, m.Point, append: false, enterPort: false);
            taskForce.DestinationPortId = null;
            return course;
        }

        // An invasion: over once the port is ours (told) or the force falls short (its reason); within reach it waits there for
        // the battle ashore (an older hold under way: Invasions.Hold, taken after InvadeHours); else a course for it, again once that ends.
        private string Invade(TaskForce taskForce, GroupMission m)
        {
            BaseDefinition target = _state.Base(m.BaseId);
            if (_state.OwnerOf(m.BaseId) == taskForce.SideId)
            {
                taskForce.Mission = null;
                return null;
            }
            if (_invasions.AssaultRefused(taskForce, target) is string refused)
                return refused;
            // ((Rework I4) The player's landing: no hold; within reach it waits there for the battle ashore,
            // which takes the port (Invasions.Approaches, Invasions.Ashore.cs). A hold already under way, an older
            // save's, finishes under the old rule.)
            bool ashore = _invasions.AshoreRules(taskForce) && m.HoldSince == null;
            if (ashore && _invasions.InReach(taskForce, target))
            {
                taskForce.Route.Clear();
                return null;
            }
            DateTime? since = ashore ? null : m.HoldSince;
            bool taken = !ashore && _invasions.Hold(taskForce, target, ref since);
            m.HoldSince = since;
            if (taken)
            {
                taskForce.Mission = null;
                taskForce.Route.Clear();
                return null;
            }
            // (Within reach with the base's land units standing: it holds there all the same, for the battle at
            // the beach, Invasions.Approaches.)
            if (since != null || _invasions.InReach(taskForce, target))
            {
                taskForce.Route.Clear();
                return null;
            }
            if (taskForce.Route.Count > 0 && m.AimedAt != null)
                return null;
            m.AimedAt = m.Point;
            // (0.25, audit F22: the enemy port's approaches, never a port of ours near it.)
            string course = _orders.SetCourse(taskForce, m.Point, append: false, enterPort: false);
            taskForce.DestinationPortId = null;
            return course;
        }

        // The other group of a Follow, Rendezvous or Join, if still ours at sea; else the mission is over (told): null.
        private TaskForce Other(TaskForce taskForce, GroupMission m)
        {
            TaskForce other = _state.Mover(m.TargetId) as TaskForce;
            if (other != null && _state.TaskForces.Contains(other) && other.AtSea)
                return other;
            string why = other == null || !_state.TaskForces.Contains(other) ? "the other group is gone" : $"{other.Name} is in port";
            OrderOver(taskForce, $"{taskForce.Name}: {why}, {Describe(taskForce)} over.");
            taskForce.Mission = null;
            taskForce.Route.Clear();
            return null;
        }

        // Where a group sailing on is heading (its next route point a little off): the bearing and how far; null while it
        // holds.
        private static (double Bearing, double Nm)? Heading(TaskForce other)
        {
            RoutePoint next = other.Route.FirstOrDefault(p => GeoPoint.DistanceNm(p.Point, other.Position) > 0.5);
            return next == null ? ((double, double)?)null : (GeoPoint.BearingDeg(other.Position, next.Point), GeoPoint.DistanceNm(other.Position, next.Point));
        }

        // FollowNm astern of it (while it holds, FollowNm off it on the side it is on), kept as KeepStation says; a replenishment
        // AlongsideNm (0.22).
        private string Follow(TaskForce taskForce, GroupMission m)
        {
            TaskForce other = Other(taskForce, m);
            if (other == null)
                return null;
            double astern = m.Kind == MissionKind.Replenish ? AlongsideNm : FollowNm;
            // ((Rework A) Held at its port's egress, the other holds: Escort.)
            var heading = other.LeavingPort(_state.Now) ? null : Heading(other);
            double bearing = heading is var (course, _) ? course + 180
                : GeoPoint.DistanceNm(other.Position, taskForce.Position) < 0.5 ? 180 : GeoPoint.BearingDeg(other.Position, taskForce.Position);
            GeoPoint station = GeoPoint.Offset(other.Position, bearing, astern);
            // (Where its station will be: `astern` short of where the other will be, LeadNm on along its route.)
            double lead = LeadNm(other);
            GeoPoint aim = lead > astern ? Along(other, lead - astern).Point : GeoPoint.Offset(other.Position, bearing, astern - lead);
            return KeepStation(taskForce, m, other, station, heading?.Bearing, aim);
        }

        // To meet it: within MeetNm, met (Rendezvous: holding; Join: the two to sort out, the clock stopped); else a course
        // for where it will be (along its heading, as far as it sails while ours closes, up to its next route point),
        // again once that has moved ReplotNm / 5 from where it aimed.
        private string Meet(TaskForce taskForce, GroupMission m)
        {
            TaskForce other = Other(taskForce, m);
            if (other == null)
                return null;
            double nm = GeoPoint.DistanceNm(taskForce.Position, other.Position);
            if (nm <= MeetNm)
            {
                bool join = m.Kind == MissionKind.Join;
                // (Another merge waiting: this one when that is sorted out.)
                if (join && _state.PendingMerge != null)
                    return null;
                taskForce.Mission = null;
                taskForce.Route.Clear();
                if (join)
                    _state.PendingMerge = new PendingMerge { FromId = taskForce.Id, IntoId = other.Id };
                // (A rendezvous met is an order done (OrderOver); a merge waits for the player anyway (the clock stops).)
                if (join)
                    _state.Tell(taskForce.SideId, $"{taskForce.Name} has met {other.Name}: sort out their ships.", MessageKind.Fleet, MessageLevel.Alert, taskForce.Position, taskForce.Id);
                else
                    OrderOver(taskForce, $"{taskForce.Name} has met {other.Name}.");
                return null;
            }
            GeoPoint target = other.Position;
            // ((Rework A) The two speeds on the map, Movement.MapFactor: the same ratio while both sail at 6x.)
            if (Heading(other) is var (heading, toNext) && taskForce.SpeedKnots > 0)
                target = GeoPoint.Offset(other.Position, heading, Math.Min(toNext, nm * other.SpeedKnots * Movement.MapFactor(other) / (taskForce.SpeedKnots * Movement.MapFactor(taskForce))));
            // (Its course run out short of it, not again within ReplanMinutes either: 0.22.)
            if (m.AimedAt != null && (Replanned(m) || taskForce.Route.Count > 0 && GeoPoint.DistanceNm(m.AimedAt.Value, target) <= ReplotNm / 5))
                return null;
            m.AimedAt = target;
            m.AimedTime = _state.Now;
            string refused = _orders.SetCourse(taskForce, target, append: false, enterPort: false);
            taskForce.DestinationPortId = null;
            return refused;
        }

        private string Escort(TaskForce taskForce, GroupMission m)
        {
            TaskForce convoy = _state.Mover(m.TargetId) as TaskForce;
            if (convoy?.Convoy == null || !convoy.AtSea || convoy.Convoy.Phase != m.Leg)
            {
                OrderOver(taskForce, $"{taskForce.Name}: {(convoy?.Convoy == null ? "the convoy is gone" : !convoy.AtSea ? $"{convoy.Name} is in port" : convoy.Convoy.Phase == ConvoyPhase.Returning ? $"{convoy.Name} has turned for home" : $"{convoy.Name} has changed course")}, escort over.");
                taskForce.Mission = null;
                taskForce.Route.Clear();
                return null;
            }
            // StationNm ahead of it along its route (on it while it holds), kept as KeepStation says. ((Rework A) Held at its port's egress
            // while it sails the way out, TaskForce.LeavingPort, it holds: paced on at 6x its speed the escort ran 12 nm ahead.)
            if (Heading(convoy) == null || convoy.LeavingPort(_state.Now))
                return KeepStation(taskForce, m, convoy, convoy.Position, null, convoy.Position);
            var (station, course) = Along(convoy, StationNm);
            return KeepStation(taskForce, m, convoy, station, course, Along(convoy, StationNm + LeadNm(convoy)).Point);
        }
    }
}
