using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.24, auto air patrol; the player's side only, the AI relieves its own patrols its own way: Commander.StandingPatrols)
    // Relieved patrols. A flight's Cap, Cover or Search given "Keep relieved" makes a station (ReliefStation): the order stays manned
    // until the player stops it. The flight's own base (the one source of a relief: Source; item 6 adds a carrier) arms an exact copy
    // (same type, same number, same loadout) so that it arrives as the flight on station turns home: it is armed held (a PendingFlight
    // tagged with the station: not a READY flight, not offered in a battle), launched at (the turn home - its transit) and flies the
    // station's mission (Missions.Relieve), becoming the flight on station when the old one turns home, lost or gone. The old flight
    // goes home as ever.
    // Timing: the flight turns home at bingo, as AirOperations.IsBingo has it: its fuel less the way home from the patrol and the
    // reserve, at its cruise (flying the orbit burns a mile a mile); at once if its weapons are known spent (a flight sent home by a
    // battle for them is met as it happens). Arming starts MarginMinutes before it must, for the loadout's ready-up. An exact copy that
    // can't be armed (no squadron with that many ready, a stock short) is told once a shortage; the station waits and tries again every
    // step, and a relief that comes late still takes over. The flight on station lost: the relief goes at once if one can be armed.
    // Ends: stopped by the player (the flight on station finishes; a relief arming is cancelled, weapons and fuel back; one flying out
    // flies on, without further relief), the field lost, a Cover's group gone or in port, the flight given other orders (any other
    // mission, a course, End mission, RTB); (0.25, audit F19) its carrier ordered into port; (0.25, audit F18) the patrol beyond a
    // relief's reach (Unreachable: a covered group sailed out of it; a patrol out of reach is refused "Keep relieved" from the start).
    internal sealed class Reliefs
    {
        // Arming starts this long before it must (campaign minutes).
        public const double MarginMinutes = 10;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;
        private readonly Missions _missions;

        public Reliefs(CampaignState state, IUnitCatalog catalog, AirOperations air, Missions missions)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
            _missions = missions;
            _air.SentHome += SentHome;
        }

        // ((1.0.1 relief, players: "flights keep auto-launching after RTB") A flight of a station's sent home by the player, the relief flying out
        // as the flight on station: the station ends there and then (Step's backstop below), no copy armed in its place.
        private void SentHome(Flight flight)
        {
            if (_state.ReliefStations.FirstOrDefault(s => s.FlightId == flight.Id || s.ReliefFlightId == flight.Id) is ReliefStation station)
                End(station, $"{flight.Name} was sent home", null);
        }

        // --- The source of a relief ------------------------------------------------------------------

        // The squadrons a relief is armed from: the flight's own field's, its own squadron first. A carrier's flight is relieved from
        // the same carrier (0.24: her deck, within her deck cycle: CarrierAir.Prepare), no squadron. The one place that decides where a
        // relief comes from.
        private List<Squadron> Source(ReliefStation station) =>
            _state.Squadrons.Where(s => s.BaseId == station.BaseId && s.SideId == _state.PlayerSideId && s.AirliftOf == null)
                .OrderBy(s => s.Id == station.SquadronId ? 0 : 1).ToList();

        // The carrier a station is relieved from, with her group (null: a field's, or she is gone).
        private Hull Carrier(ReliefStation station, out TaskForce group)
        {
            group = null;
            return station.CarrierHullId == 0 ? null : _air.Deck?.HullOf(station.CarrierHullId, out group);
        }

        private GeoPoint SourcePosition(ReliefStation station) =>
            station.CarrierHullId != 0 ? (Carrier(station, out TaskForce group) != null ? group.Position : PointOf(station)) : _state.Position(_state.Base(station.BaseId));

        private string SourceName(ReliefStation station) =>
            station.CarrierHullId != 0 ? Carrier(station, out _)?.Name ?? "The carrier" : _state.Base(station.BaseId)?.name ?? "The field";

        // --- Stations --------------------------------------------------------------------------------

        public ReliefStation StationOf(Mover mover) =>
            mover == null ? null : _state.ReliefStations.FirstOrDefault(s => s.FlightId == mover.Id || s.ReliefFlightId == mover.Id);

        // A station for the patrol the flight has just been given (Missions.Cap, Search, Cover with `relieved`), replacing any it was on.
        // None for what can't be relieved: a tanker, a transport, a flight with no field of its own.
        // ((1.0.4) `quiet`: an order given on the ground flown at take-off, whose take-off line names the station (StationText).)
        public ReliefStation Begin(Flight flight, bool quiet = false)
        {
            GroupMission mission = flight.Mission;
            Squadron squadron = _state.Squadron(flight.SquadronId);
            // (0.24: a carrier's flight has her deck for its base, no squadron.)
            if (mission == null || mission.Kind != MissionKind.Cap && mission.Kind != MissionKind.Cover && mission.Kind != MissionKind.Search
                || squadron == null && flight.CarrierHullId == 0 || squadron != null && squadron.AirliftOf != null || !_state.IsPlayerSide(flight.SideId)
                || Tankers.IsTanker(_state.Definition, flight.UnitIni) || Airlift.IsTransport(_state.Definition, flight.UnitIni))
                return null;
            if (StationOf(flight) is ReliefStation old)
                End(old, null, null);
            var station = new ReliefStation
            {
                Id = _state.NextId(), BaseId = squadron?.BaseId, SquadronId = squadron?.Id ?? 0, CarrierHullId = flight.CarrierHullId, UnitIni = flight.UnitIni, LoadoutName = flight.LoadoutName,
                Count = flight.Airframes.Count, FlightId = flight.Id,
                Mission = new GroupMission { Kind = mission.Kind, Point = mission.Point, AreaNm = mission.AreaNm, TargetId = mission.TargetId,
                    // (0.24) A drawn area is handed on to the relief as it is.
                    Area = mission.Area?.ToList(), SegmentId = mission.SegmentId },
            };
            mission.StationId = station.Id;
            _state.ReliefStations.Add(station);
            if (!quiet)
                _state.Tell(flight.SideId, $"{flight.Name}: kept relieved from {SourceName(station)} by {station.Count} {_catalog.DisplayName(station.UnitIni)} ({station.LoadoutName}).",
                MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
            return station;
        }

        // The player stops it: the flight on station finishes its patrol and goes home; no new relief, a relief arming is cancelled, one
        // flying out flies on.
        public void Stop(ReliefStation station) => End(station, null, "relief stopped");

        // `why`: told as a Notice ("relief ended (why)"); null with `said` null: replaced, not told.
        private void End(ReliefStation station, string why, string said)
        {
            if (!_state.ReliefStations.Contains(station))
                return;
            string label = Label(station);
            if (station.ReliefPendingId != 0 && _state.PendingFlights.FirstOrDefault(p => p.Id == station.ReliefPendingId) is PendingFlight pending)
                _air.Cancel(pending);
            foreach (int id in new[] { station.FlightId, station.ReliefFlightId })
                if (Find(id)?.Mission is GroupMission m && m.StationId == station.Id)
                    m.StationId = 0;
            _state.ReliefStations.Remove(station);
            if (said != null)
                _state.Tell(_state.PlayerSideId, $"{label}: {said}.", MessageKind.Air, MessageLevel.Routine, null, Find(station.FlightId)?.Id ?? 0);
            else if (why != null)
                _state.Tell(_state.PlayerSideId, $"{label}: relief ended ({why}).", MessageKind.Air, MessageLevel.Notice, null, Find(station.FlightId)?.Id ?? 0);
        }

        private string Label(ReliefStation station) => (Find(station.FlightId) ?? Find(station.ReliefFlightId))?.Name ?? "A relieved patrol";

        private Flight Find(int id) => id == 0 ? null : _state.Flights.FirstOrDefault(f => f.Id == id);

        // "CAP", "Cover DESRON 15", "Search".
        public string Name(ReliefStation station) => NameOf(_state, station);

        private static string NameOf(CampaignState state, ReliefStation station) => station.Mission.Kind switch
        {
            MissionKind.Cover => $"Cover {state.Mover(station.Mission.TargetId)?.Name ?? "a group"}",
            // ((Rework N4) A patrol aircraft's search covering a lane: Missions.CoverLane.)
            MissionKind.Search => station.Mission.SegmentId != null ? "Cover lane" : "Search",
            _ => "CAP",
        };

        // ((1.0.3, A3: every relief launch message names its station, "Keep relieved: CAP over Wake
        // Island") What a relief's launch line (AirOperations.TakeOff, CarrierAir.TakeOff) adds, by the station `stationId`: "Keep relieved:
        // CAP over Wake Island", "Keep relieved: Search 40 nm NE of Tsushima", "Keep relieved: Cover DESRON 15" (a group names itself); null
        // for a flight that is no relief.
        public static string StationText(CampaignState state, int stationId)
        {
            ReliefStation station = stationId == 0 ? null : state.ReliefStations.FirstOrDefault(s => s.Id == stationId);
            if (station == null)
                return null;
            string name = NameOf(state, station);
            if (station.Mission.Kind == MissionKind.Cover && state.Mover(station.Mission.TargetId) != null)
                return $"Keep relieved: {name}";
            GeoPoint at = station.Mission.Point;
            BaseDefinition nearest = state.Definition.bases.OrderBy(b => GeoPoint.DistanceNm(at, state.Position(b))).FirstOrDefault();
            string where = nearest != null && GeoPoint.DistanceNm(at, state.Position(nearest)) <= OverNm ? $"over {nearest.name}"
                : MissionPreview.WhereText(at, state.Definition.bases.Select(b => (b.name, state.Position(b))));
            // (WhereText's "38.5°N 131.0°E" far from any base: "at" it.)
            if (char.IsDigit(where[0]) && !where.Contains(" of "))
                where = "at " + where;
            return $"Keep relieved: {name} {where}";
        }

        // ((1.0.3, A3) A station this near a base is "over" it.)
        public const double OverNm = 60;

        // AIR OPS's line: the patrol, the flight on station and the relief's state.
        public string Describe(ReliefStation station)
        {
            Flight on = Find(station.FlightId);
            string relief = Find(station.ReliefFlightId) is Flight flying ? $"{flying.Name} on its way"
                : _state.PendingFlights.FirstOrDefault(p => p.Id == station.ReliefPendingId) is PendingFlight pending
                    ? (pending.LaunchWhenReady || pending.ReadyAt > _state.Now ? $"{pending.Callsign} arming" : _air.LaunchRefused(pending) is string held ? $"{pending.Callsign} armed, {(held.StartsWith("Runway") ? "runway out" : "held by the weather")}" : $"{pending.Callsign} armed, held")
                : station.Waiting ? "waiting for aircraft" : "not due yet";
            return $"{Name(station)} · {(on != null ? on.Name + " on station" : "no flight on station")} · relief: {relief}";
        }

        // --- Each step -------------------------------------------------------------------------------

        public void Update()
        {
            if (_state.PlayerSideId == null || _state.ReliefStations.Count == 0)
                return;
            foreach (ReliefStation station in _state.ReliefStations.ToList())
                Step(station);
        }

        private TaskForce Group(ReliefStation station) =>
            _state.Mover(station.Mission.TargetId) is TaskForce group && _state.TaskForces.Contains(group) && group.AtSea ? group : null;

        // Where the patrol is now (a covered group moves).
        private GeoPoint PointOf(ReliefStation station) =>
            station.Mission.Kind == MissionKind.Cover && Group(station) is TaskForce group ? group.Position : station.Mission.Point;

        private void Step(ReliefStation station)
        {
            if (station.CarrierHullId != 0)
            {
                // (0.24: her deck launches at sea only; sunk, or in port, the station ends.)
                if (Carrier(station, out TaskForce carrierGroup) == null || !carrierGroup.AtSea)
                {
                    End(station, Carrier(station, out _) == null ? "the carrier is lost" : "the carrier is in port", null);
                    return;
                }
                // (0.25, audit F19) Ordered into port, she called her flights home (CarrierAir.PortOrdered): the station ends there and then.
                // It took the flight on station's recall for a hand-over at bingo and launched a fresh relief, which she then waited for
                // off the port (CarrierAir.WaitsForRecovery).
                if (carrierGroup.DestinationPortId != null)
                {
                    End(station, $"{SourceName(station)} is entering port", null);
                    return;
                }
                // ((Audit L35) In Career, her group no longer in the player's post (a promotion, a relief): stopped, told, as he can't stop it.)
                if (!Career.Commands(_state, carrierGroup))
                {
                    End(station, null, $"relief stopped, {SourceName(station)} no longer in your command");
                    return;
                }
            }
            else if (_state.OwnerOf(station.BaseId) != _state.PlayerSideId)
            {
                End(station, "the field is lost", null);
                return;
            }
            else if (!Career.CommandsBase(_state, station.BaseId))
            {
                End(station, null, $"relief stopped, {SourceName(station)} no longer in your command");
                return;
            }
            // ((Rework N5) A Cover lane station whose segment is gone (the lane redrawn, its base lost): ended here, before a relief
            // is armed; Missions.Relieve refuses it too, the backstop.)
            if (station.Mission.SegmentId != null && _missions.Lanes != null && _missions.Lanes.Network.Segment(station.Mission.SegmentId) == null)
            {
                End(station, Missions.LaneGone, null);
                return;
            }
            if (station.Mission.Kind == MissionKind.Cover && Group(station) == null)
            {
                End(station, "the group it covered is gone or in port", null);
                return;
            }
            PendingFlight pending = station.ReliefPendingId == 0 ? null : _state.PendingFlights.FirstOrDefault(p => p.Id == station.ReliefPendingId);
            // Took off by itself (armed after its launch was due): flying the patrol from now.
            if (station.ReliefPendingId != 0 && pending == null && !Adopt(station))
                return;
            // The relief flying out: lost, sent home or given other orders, it is the station's no more.
            // ((1.0.1 relief, players: "flights keep auto-launching after RTB") Sent home or given other orders by the player, it ends the
            // station, as for the flight on station (no copy armed at once in its place); lost or home by itself, cleared as before.)
            Flight relief = Find(station.ReliefFlightId);
            if (relief != null && relief.Returning && relief.ReturnReason == Orders.OrderedReason)
            {
                End(station, $"{relief.Name} was sent home", null);
                return;
            }
            if (relief != null && !relief.Returning && relief.Mission?.StationId != station.Id)
            {
                End(station, $"{relief.Name} has other orders", null);
                return;
            }
            if (station.ReliefFlightId != 0 && (relief == null || relief.Returning || relief.Mission?.StationId != station.Id))
            {
                station.ReliefFlightId = 0;
                relief = null;
            }
            // The flight on station: home at bingo (or after a battle) is the relief's moment; sent home or given other orders ends it;
            // lost or gone is the relief's at once.
            Flight current = Find(station.FlightId);
            if (station.FlightId != 0)
            {
                if (current == null)
                    station.FlightId = 0;
                else if (current.Returning && current.ReturnReason == Orders.OrderedReason)
                {
                    End(station, $"{current.Name} was sent home", null);
                    return;
                }
                else if (current.Returning)
                {
                    station.FlightId = 0;
                    current = null;
                }
                else if (current.Mission?.StationId != station.Id)
                {
                    End(station, $"{current.Name} has other orders", null);
                    return;
                }
            }
            if (station.FlightId == 0 && relief != null)
            {
                station.FlightId = relief.Id;
                station.ReliefFlightId = 0;
                current = relief;
                relief = null;
            }
            if (relief != null)
                return;

            LoadoutSpec loadout = _catalog.Aircraft(station.UnitIni).Loadouts.FirstOrDefault(l => l.Name == station.LoadoutName);
            if (loadout == null)
            {
                End(station, "its loadout is gone", null);
                return;
            }
            // (0.25, audit F18) Before a relief is armed or launched: the patrol (a covered group sailed on) within its reach.
            if (Unreachable(station.UnitIni, station.LoadoutName, SourcePosition(station), SourceName(station), PointOf(station), Carrier(station, out _)) is string far)
            {
                End(station, far, null);
                return;
            }
            // The relief takes off to arrive as the flight turns home (at once with none on station); arming starts a ready-up and a
            // margin before that.
            DateTime launchAt = current == null ? _state.Now : TurnHome(station, current).AddHours(-TransitHours(station));
            DateTime armAt = launchAt.AddMinutes(-(loadout.ReadyUpMinutes * BaseStrikes.TurnaroundFactor(_state, station.BaseId) + MarginMinutes));
            if (pending != null)
            {
                if (!pending.LaunchWhenReady && _state.Now >= launchAt)
                {
                    // (0.24.1, B1) With the runway out it waits, armed, and tries again each step (told once), as with no aircraft ready.
                    string held = _air.Launch(pending);
                    if (held != null && !station.ShortTold)
                    {
                        station.ShortTold = true;
                        _state.Tell(_state.PlayerSideId, $"{SourceName(station)}: relief for {Label(station)} ({Name(station)}) can't take off. {held}. It waits and tries again.",
                            MessageKind.Air, MessageLevel.Notice, SourcePosition(station), current?.Id ?? 0).FlightReady = true;
                    }
                    if (!_state.PendingFlights.Contains(pending))
                    {
                        station.ShortTold = false;
                        Adopt(station);
                    }
                }
            }
            else if (_state.Now >= armAt)
                Arm(station, loadout, current);
        }

        // --- Timing ----------------------------------------------------------------------------------

        // When the flight turns home: its fuel less the way home from the patrol and its reserve, at its cruise; now if its weapons are
        // spent (it carries some, none left).
        public DateTime TurnHome(ReliefStation station, Flight flight)
        {
            if (flight.Weapons.Count > 0 && flight.Weapons.Values.All(n => n <= 0))
                return _state.Now;
            Home home = _air.HomeOf(flight) ?? _air.FieldHome(station.BaseId);
            // ((Rework A) To a carrier, the way from the patrol to where it meets her, as its bingo reckons it (Home.WayNm): she sails 6x
            // her speed on the map, so her place now drifts fast. Worked out again each step, the relief's timing follows her.)
            double homeNm = home == null ? 0 : home.WayNm(PointOf(station), flight.SpeedKnots);
            // (Less the two steps of flying IsBingo keeps in hand, so that it is not timed later than the game turns it.)
            double spare = flight.FuelNm - homeNm - AirOperations.ReserveNm(flight) - 2 * flight.SpeedKnots * CampaignSim.MaxStepSeconds / 3600;
            return _state.Now.AddHours(Math.Max(0, spare) / Math.Max(1, flight.SpeedKnots));
        }

        // The relief's flight from its source to the patrol, at the type's cruise.
        public double TransitHours(ReliefStation station) =>
            GeoPoint.DistanceNm(SourcePosition(station), PointOf(station)) / Math.Max(1, _catalog.Aircraft(station.UnitIni).CruiseKnots);

        // --- Reach -----------------------------------------------------------------------------------

        // (0.25, audit F18) A relief must reach the patrol and get home: its type's range in its loadout (its tanks full, as it takes off)
        // covers the way from its source to the patrol's point and back, its reserve (AirOperations.ReserveNm) and the two steps of
        // flying IsBingo keeps in hand. Beyond, each relief turned home at bingo short of the patrol, which counted as the hand-over, and
        // the next was armed at once: sortie after sortie, the field's fuel and the aircraft's hours burnt, the player never told.
        // Checked when the patrol is ordered "Keep relieved" (Missions: refused) and before every relief is armed or launched (the
        // station ends, told: a covered group that sailed out of reach). Null when it reaches; else why not. From a carrier's `deck`, the
        // range off her deck (CarrierAir.DeckRangeNm: a Kiev's Yak-38s after a vertical take-off).
        public string Unreachable(string unitIni, string loadoutName, GeoPoint from, string fromName, GeoPoint point, Hull deck = null)
        {
            AircraftSpec spec = unitIni == null ? null : _catalog.Aircraft(unitIni);
            LoadoutSpec loadout = spec?.Loadouts.FirstOrDefault(l => l.Name == loadoutName);
            if (loadout == null)
                return null;
            double range = deck != null && _air.Deck != null ? _air.Deck.DeckRangeNm(deck, unitIni, loadout) : spec.RangeNm(loadout), way = GeoPoint.DistanceNm(from, point);
            double need = 2 * way + AirOperations.ReserveFraction * range + 2 * spec.CruiseKnots * CampaignSim.MaxStepSeconds / 3600;
            return need <= range ? null
                : $"the patrol is {way:N0} nm from {fromName}, beyond a relief's reach: {_catalog.DisplayName(unitIni)} in {loadoutName} fly {range:N0} nm, {need:N0} needed out and back with the reserve";
        }

        // The same for a flight about to be given a patrol at `point` kept relieved, from where its relief would come (Begin: its
        // squadron's field, or its carrier); null for one Begin makes no station for.
        public string Unreachable(Flight flight, GeoPoint point)
        {
            if (flight.CarrierHullId != 0)
                return _air.Deck?.HomeOf(flight) is Home deck ? Unreachable(flight.UnitIni, flight.LoadoutName, deck.Point, deck.Name, point, _air.Deck.HullOf(flight.CarrierHullId, out _)) : null;
            Squadron squadron = _state.Squadron(flight.SquadronId);
            if (squadron == null || squadron.AirliftOf != null || Tankers.IsTanker(_state.Definition, flight.UnitIni) || Airlift.IsTransport(_state.Definition, flight.UnitIni)
                || !(_state.Base(squadron.BaseId) is BaseDefinition field))
                return null;
            return Unreachable(flight.UnitIni, flight.LoadoutName, _state.Position(field), field.name, point);
        }

        // --- Arming ----------------------------------------------------------------------------------

        // An exact copy, from one squadron (the flight's own first) with that many ready and the stock to arm them; else the station
        // waits, told once a shortage.
        private void Arm(ReliefStation station, LoadoutSpec loadout, Flight current)
        {
            string why = null;
            int ready = 0;
            // (0.24: from the same carrier's deck, within her deck cycle: CarrierAir.Prepare.)
            if (station.CarrierHullId != 0)
            {
                Hull hull = Carrier(station, out _);
                ready = hull == null ? 0 : _air.Deck.Launchable(hull, station.UnitIni);
                PendingFlight onDeck = hull == null ? null : _air.Deck.Prepare(hull, station.UnitIni, station.LoadoutName, station.Count, Callsign(), false, out why);
                if (onDeck != null)
                {
                    onDeck.StationId = station.Id;
                    station.ReliefPendingId = onDeck.Id;
                    station.ReliefCallsign = onDeck.Callsign;
                    station.Waiting = false;
                    station.ShortTold = false;
                    return;
                }
            }
            else
            foreach (Squadron squadron in Source(station))
            {
                int here = squadron.Airframes.Count(a => a.UnitIni == station.UnitIni && a.Status == AirframeStatus.Ready);
                ready += here;
                if (here < station.Count)
                    continue;
                PendingFlight pending = _air.Prepare(squadron, station.UnitIni, station.LoadoutName, station.Count, Callsign(), launchWhenReady: false, out string refused);
                if (pending != null)
                {
                    pending.StationId = station.Id;
                    station.ReliefPendingId = pending.Id;
                    station.ReliefCallsign = pending.Callsign;
                    station.Waiting = false;
                    station.ShortTold = false;
                    return;
                }
                why = refused;
            }
            station.Waiting = true;
            if (station.ShortTold)
                return;
            station.ShortTold = true;
            why ??= ready == 0 ? "no aircraft ready" : $"only {ready} {_catalog.DisplayName(station.UnitIni)} ready";
            _state.Tell(_state.PlayerSideId, $"{SourceName(station)}: no relief for {Label(station)} ({Name(station)}): {why.TrimEnd('.')}. It waits and tries again.",
                MessageKind.Air, MessageLevel.Notice, SourcePosition(station), current?.Id ?? 0).FlightReady = true;
        }

        private string Callsign() => Callsigns.Available(_state, _state.PlayerSideId, 1).FirstOrDefault() ?? $"Flight {_state.NextId()}";

        // The relief has taken off: it flies the station's patrol. False when it is gone (the station goes on, to arm another) or
        // couldn't take the patrol (the station ends).
        private bool Adopt(ReliefStation station)
        {
            station.ReliefPendingId = 0;
            Flight flight = _state.Flights.FirstOrDefault(f => f.Name == station.ReliefCallsign && f.SideId == _state.PlayerSideId && f.UnitIni == station.UnitIni);
            if (flight == null)
                return true;
            string refused = _missions.Relieve(flight, station);
            if (refused != null)
            {
                _air.ReturnToBase(flight, "relief called off");
                End(station, refused, null);
                return false;
            }
            station.ReliefFlightId = flight.Id;
            return true;
        }
    }
}
