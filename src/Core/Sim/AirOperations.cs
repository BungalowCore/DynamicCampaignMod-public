using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Air operations: arming on the ground (from the base's stocks), take-off, fuel in flight, return to base,
    // landing (unfired weapons back into stock) and maintenance.
    internal sealed class AirOperations
    {
        // Close enough to an airfield to land.
        public const double LandingNm = 5;
        // An order within this distance of a friendly airfield means "go to that airfield".
        public const double SnapToFieldNm = 20;
        // Fuel kept in hand on top of the distance home when deciding to turn back.
        public const double ReserveFraction = 0.08;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Logistics _logistics;

        // A transport flight over the field it serves: its load delivered, the transports refuelled (Airlift).
        public Action<Flight> Unload;
        // A transport flight landing with its load undelivered (the share the transports left carry), and an airlift
        // cancelled on the ground: the troops back into the pool, the munitions back where they were taken (Airlift).
        public Action<Flight, double> LandedWithLoad;
        public Action<PendingFlight> CancelledLoad;
        // ((1.0.1 relief) A flight the player sent home off its mission (Orders.OrderedReason), on its way: a relieved patrol's flight ends its
        // station at once (Reliefs.SentHome), before a relief just launched can land between two steps unseen.)
        public Action<Flight> SentHome;
        // (0.22 R5) A flight out of a battle short of fuel for any field: true when a tanker of ours (not one of the flights of the
        // same battle) will refuel it (told), else it flies home on what it has (never lost: aircraft always reach
        // their base on the map) (AfterBattle; Missions.TankerAfterBattle, set by CampaignSim); the
        // reason it is going home for (0.23).
        public Func<Flight, ICollection<Flight>, string, bool> TankerAfterBattle;
        // (0.24.3) A flight of the player's at bingo: true when it flies to a tanker of ours instead, to tank and go on (Missions.TankerAtBingo).
        public Func<Flight, bool> TankerAtBingo;
        // (0.24, carrier flights on the map) The carriers' decks (set by CampaignSim): their pending flights take off, are stood down
        // and land through it; a carrier flight's home is her place (HomeOf).
        public CarrierAir Deck;
        // (Set by CampaignSim) The player's rebases: a rebasing flight's take-off and its way (Sim/Rebases).
        public Rebases Rebases;
        // ((Rework G10; set by CampaignSim) The squadrons on the land fronts: a sortie's take-off.)
        public FrontSupports Support;
        // ((1.0.4; set by CampaignSim: Missions.OrderStillRefused, FlyOrder) An order given on the ground
        // (PendingFlight.Order): why it can no longer be flown as the flight takes off (null: it can), and the flight just off the ground given
        // it (what it is doing now, for its take-off line; null: not given).)
        public Func<PendingFlight, string> OrderRefused;
        public Func<Flight, PendingFlight, string> FlyOrder;

        // ((Tutorial lessons) Why a grounded side arms nothing (Prepare; CarrierAir.Prepare).)
        public const string GroundedText = "Grounded until Free play: no aircraft of the held side fly while the lessons run.";

        public AirOperations(CampaignState state, IUnitCatalog catalog, Logistics logistics)
        {
            _state = state;
            _catalog = catalog;
            _logistics = logistics;
        }

        // --- On the ground --------------------------------------------------------------------------

        // Arm `count` ready aircraft of one type with a loadout, taking its weapons and fuel from the base's
        // stocks. They are ready after the loadout's ready-up time and take off then if launchWhenReady, else
        // wait for Launch. Null, with the reason, when there are no ready aircraft or the base is short.
        // (`unarmed`, Sim/Rebases: its fuel only, no weapons drawn.)
        // ((Rework G10: nothing else while assigned) A squadron on a front is armed for it alone (`forFront`: Sim/FrontSupports).)
        public PendingFlight Prepare(Squadron squadron, string unitIni, string loadoutName, int count, string callsign, bool launchWhenReady, out string refused, bool unarmed = false, bool forFront = false)
        {
            // ((Tutorial lessons: grounded until Free play) None armed for a side the lessons ground (Lessons.Grounds):
            // the one way every ground flight is made, the AI's, an alert line's, a relief's, a rebase's.)
            if (Lessons.Grounds(_state, squadron.SideId))
            {
                refused = GroundedText;
                return null;
            }
            // ((1.0.1 frontSupport) Only the aircraft a front flies are held for it: the rest of the type arm as any
            // (FrontSupports.Reserved); none past them, Busy.)
            int held = forFront ? 0 : FrontSupports.Reserved(_state, squadron, unitIni);
            int ready = squadron.Airframes.Count(a => a.UnitIni == unitIni && a.Status == AirframeStatus.Ready);
            if (held > 0 && ready <= held)
            {
                refused = FrontSupports.Busy;
                return null;
            }
            // (0.22: only from a field its side holds; the enemy's aircraft that had landed at a field the player took were
            // armed from the player's stocks.)
            if (_state.OwnerOf(squadron.BaseId) != squadron.SideId)
            {
                refused = $"{_state.Base(squadron.BaseId)?.name ?? "That field"} is not ours.";
                return null;
            }
            List<Airframe> airframes = squadron.Airframes
                .Where(a => a.UnitIni == unitIni && a.Status == AirframeStatus.Ready)
                .Take(Math.Min(count, ready - held)).ToList();
            refused = airframes.Count == 0 ? "No aircraft ready." : null;
            if (airframes.Count == 0)
                return null;
            LoadoutSpec loadout = _catalog.Aircraft(unitIni).Loadout(loadoutName);
            // ((1.0.1 loadouts) Never one not in service by the campaign's date, whoever arms it (an alert line, a relief's copy,
            // a front support, the AI): AIR OPS and the battle's deck panel list only those.)
            if (!unarmed && !loadout.InService(_state.Now.Year))
            {
                refused = CarrierAir.NotInService(loadout);
                return null;
            }
            var (weapons, fuel, lacking) = _logistics.Needs(squadron.BaseId, unarmed ? new LoadoutSpec { Name = loadout.Name, FuelKg = loadout.FuelKg } : loadout, airframes.Count);
            if (lacking != null)
            {
                refused = $"Not enough at {_state.Base(squadron.BaseId).name}: {lacking}.";
                return null;
            }
            // (0.22: slower on a runway a strike damaged, BaseStrikes.TurnaroundFactor.)
            DateTime readyAt = _state.Now.AddMinutes(loadout.ReadyUpMinutes * BaseStrikes.TurnaroundFactor(_state, squadron.BaseId));
            var pending = new PendingFlight
            {
                Id = _state.NextId(),
                Callsign = callsign,
                SquadronId = squadron.Id,
                UnitIni = unitIni,
                LoadoutName = loadout.Name,
                ReadyAt = readyAt,
                LaunchWhenReady = launchWhenReady,
                FuelT = fuel,
            };
            foreach (var weapon in weapons)
                pending.Weapons[weapon.Key] = weapon.Value;
            Logistics.Take(_state.StockOf(squadron.BaseId), _catalog, weapons, fuel);
            foreach (Airframe a in airframes)
            {
                a.Status = AirframeStatus.Arming;
                a.Until = readyAt;
                pending.Airframes.Add(a);
            }
            _state.PendingFlights.Add(pending);
            return pending;
        }

        // Take off now if armed, else as soon as it is. (0.24.1, B1) Null; or why not, when the runway of its field is out (LaunchRefused):
        // then nothing is changed, the flight stays armed and held.
        public string Launch(PendingFlight pending)
        {
            string refused = LaunchRefused(pending);
            if (refused != null)
                return refused;
            pending.LaunchWhenReady = true;
            if (pending.ReadyAt <= _state.Now)
                TakeOff(pending);
            return null;
        }

        // (0.24.1, B1: a runway out stops every launch, for both sides) Why a pending flight can't take off now, null when it can:
        // the runway of its squadron's field is out (BaseStrikes.RunwayOut). Not a carrier's flight (her deck is no field's runway).
        // Aircraft there still arm and turn round (TurnaroundFactor), and flights still land (LandAt).
        // (Rework C3: carrier decks close in a typhoon or at sea state 8+, land airfields only in a typhoon; no launches there,
        // for both sides) Or its field is closed by a typhoon, its carrier's deck by a typhoon or sea state 8+ (WeatherEffects): it stays
        // armed and takes off once it reopens (TakeOff asks again each step), as for a runway out.
        public string LaunchRefused(PendingFlight pending)
        {
            if (pending.CarrierHullId != 0)
                return Weather?.DeckClosedText(pending.CarrierHullId);
            return _state.Squadron(pending.SquadronId) is Squadron squadron
                ? BaseStrikes.RunwayOutText(_state, squadron.BaseId) ?? Weather?.FieldClosedText(squadron.BaseId)
                : null;
        }

        // ((1.0.4: it does not take off) As a flight with an order given on the ground takes off (`at`: its field's or
        // carrier's name, `where` and `groupId` for the message): true when that order can no longer be flown (OrderRefused). It then stays on
        // the ground, armed and held (as after READY), its order dropped, and the player is told once why. False: no order, or it still stands.
        internal bool OrderDropped(PendingFlight pending, string at, string sideId, GeoPoint where, int groupId)
        {
            if (pending.Order == null || OrderRefused?.Invoke(pending) is not string why)
                return false;
            pending.Order = null;
            pending.OrderRelieved = false;
            pending.LaunchWhenReady = false;
            _state.Tell(sideId, AirOpsList.OrderDroppedText(at, pending.Callsign, why), MessageKind.Air, MessageLevel.Notice, where, groupId);
            return true;
        }

        // (Rework C3) The weather's rules (set by CampaignSim; null: none, a test's AirOperations alone).
        public WeatherEffects Weather;

        // Stand the aircraft down; they are ready again at once, weapons and fuel back in the stocks.
        public void Cancel(PendingFlight pending)
        {
            // (0.24: a carrier's: back on her deck, the weapons into her magazine.)
            if (pending.CarrierHullId != 0 && Deck != null)
            {
                Deck.Cancel(pending);
                return;
            }
            foreach (Airframe a in pending.Airframes)
                a.Status = AirframeStatus.Ready;
            // (0.22: every squadron look-up here allows for one gone, lost with its last airfield: Invasions.Capture.)
            if (_state.Squadron(pending.SquadronId) is Squadron squadron)
                Logistics.Return(_state.StockOf(squadron.BaseId), _catalog, pending.Weapons, pending.FuelT, aircraft: true);
            if (pending.Airlift != null)
                CancelledLoad?.Invoke(pending);
            _state.PendingFlights.Remove(pending);
        }

        // (0.24) `count` of a pending flight's armed aircraft split off into a flight of their own (armed, held, the weapons and fuel they
        // carry out of the flight's: no new draw), to be launched alone (Launch); the rest stay as they were, the flight gone with its last.
        // Null when none is armed.
        public PendingFlight Detach(PendingFlight from, int count, string callsign)
        {
            List<Airframe> armed = from.Airframes.Where(a => a.Status == AirframeStatus.Armed).Take(count).ToList();
            if (armed.Count == 0 || !_state.PendingFlights.Contains(from))
                return null;
            LoadoutSpec loadout = _catalog.Aircraft(from.UnitIni).Loadout(from.LoadoutName);
            var part = new PendingFlight
            {
                Id = _state.NextId(), Callsign = callsign, SquadronId = from.SquadronId, CarrierHullId = from.CarrierHullId, UnitIni = from.UnitIni, LoadoutName = from.LoadoutName,
                ReadyAt = from.ReadyAt, FuelT = Math.Min(from.FuelT, armed.Count * loadout.FuelKg / 1000),
            };
            foreach (var weapon in loadout.Weapons)
                if (from.Weapons.TryGetValue(weapon.Key, out int held))
                {
                    int n = Math.Min(held, weapon.Value * armed.Count);
                    part.Weapons[weapon.Key] = n;
                    from.Weapons[weapon.Key] = held - n;
                }
            from.FuelT -= part.FuelT;
            foreach (Airframe a in armed)
            {
                from.Airframes.Remove(a);
                part.Airframes.Add(a);
            }
            if (from.Airframes.Count == 0)
                _state.PendingFlights.Remove(from);
            _state.PendingFlights.Add(part);
            return part;
        }

        public void UpdateGround()
        {
            // (0.22.1) The player's aircraft back from maintenance, by base: one panel line a base (never a toast, after every
            // sortie at high speed it would be many).
            var readyAgain = new Dictionary<string, Dictionary<string, int>>();
            foreach (Squadron squadron in _state.Squadrons)
                foreach (Airframe a in squadron.Airframes)
                    if (a.Status == AirframeStatus.Maintenance && a.Until <= _state.Now)
                    {
                        a.Status = AirframeStatus.Ready;
                        if (!_state.IsPlayerSide(squadron.SideId))
                            continue;
                        if (!readyAgain.TryGetValue(squadron.BaseId, out Dictionary<string, int> types))
                            readyAgain[squadron.BaseId] = types = new Dictionary<string, int>();
                        types[a.UnitIni] = (types.TryGetValue(a.UnitIni, out int n) ? n : 0) + 1;
                    }
            foreach (var at in readyAgain)
                _state.Tell(_state.PlayerSideId, $"{_state.Base(at.Key).name}: {Story.Join(at.Value.Select(t => $"{t.Value} {_catalog.DisplayName(t.Key)}"))} ready again.",
                    MessageKind.Air, MessageLevel.Routine, _state.Position(_state.Base(at.Key)));

            // (0.22.1: alerts when a flight is ready at the airbases) The player's flights armed this step and held for
            // launch (READY in AIR OPS, not LAUNCH, nor an airlift's): one toast a base, never a pause (FlightReady).
            var armed = new List<PendingFlight>();
            var armedOnDeck = new List<PendingFlight>();
            foreach (PendingFlight pending in _state.PendingFlights.ToList())
            {
                if (pending.ReadyAt > _state.Now)
                    continue;
                bool arming = pending.Airframes.Any(a => a.Status == AirframeStatus.Arming);
                foreach (Airframe a in pending.Airframes.Where(a => a.Status == AirframeStatus.Arming))
                    a.Status = AirframeStatus.Armed;
                if (pending.LaunchWhenReady)
                {
                    // (0.24.1, B1) A transport flight whose runway went out while it armed doesn't wait for it with its load aboard: stood
                    // down, the troops and munitions back (Cancel). Any other waits, armed, and takes off once the runway is back (TakeOff).
                    if (pending.Airlift != null && LaunchRefused(pending) is string why)
                    {
                        if (_state.Squadron(pending.SquadronId) is Squadron lift && _state.IsPlayerSide(lift.SideId))
                            _state.Tell(lift.SideId, $"Airlift: {pending.Callsign} stood down at {_state.Base(lift.BaseId).name}. {why}.",
                                MessageKind.Supply, MessageLevel.Notice, _state.Position(_state.Base(lift.BaseId)));
                        Cancel(pending);
                        continue;
                    }
                    TakeOff(pending, deferred: true);
                }
                // (0.24: an alert line's re-arming and a relief's are no news, AlertLines and Reliefs tell when they are short.)
                else if (arming && pending.Airlift == null && pending.AlertLineId == 0 && pending.StationId == 0 && _state.Squadron(pending.SquadronId) is Squadron squadron && _state.IsPlayerSide(squadron.SideId))
                    armed.Add(pending);
                // (0.24: and a carrier's, told by her name.)
                else if (arming && pending.CarrierHullId != 0 && pending.StationId == 0)
                    armedOnDeck.Add(pending);
            }
            foreach (IGrouping<int, PendingFlight> on in armedOnDeck.GroupBy(p => p.CarrierHullId))
            {
                TaskForce group = null;
                Hull hull = Deck?.HullOf(on.Key, out group);
                if (hull == null || !_state.IsPlayerSide(group.SideId))
                    continue;
                string flights = Story.Join(on.Select(p => $"{p.Callsign} ({p.Airframes.Count} {_catalog.DisplayName(p.UnitIni)}, {p.LoadoutName})"));
                _state.Tell(group.SideId, $"{hull.Name}: {flights} armed, waiting to launch (AIR OPS).", MessageKind.Air, MessageLevel.Notice, group.Position, group.Id).FlightReady = true;
            }
            foreach (IGrouping<string, PendingFlight> at in armed.GroupBy(p => _state.Squadron(p.SquadronId).BaseId))
            {
                string flights = Story.Join(at.Select(p => $"{p.Callsign} ({p.Airframes.Count} {_catalog.DisplayName(p.UnitIni)}, {p.LoadoutName})"));
                SideMessage message = _state.Tell(_state.PlayerSideId,
                    $"{_state.Base(at.Key).name}: {flights} armed, waiting to launch (AIR OPS).",
                    MessageKind.Air, MessageLevel.Notice, _state.Position(_state.Base(at.Key)));
                message.FlightReady = true;
            }
        }

        // `deferred`: taking off as it got armed (UpdateGround), not at the player's own Launch click.
        private void TakeOff(PendingFlight pending, bool deferred = false)
        {
            // (0.24: a carrier's flight takes off over her place: Sim/CarrierAir.)
            if (pending.CarrierHullId != 0)
            {
                // ((Rework C3) Her deck closed by the weather: it waits armed, asked again at the next step, LaunchRefused.)
                if (LaunchRefused(pending) != null)
                    return;
                if (Deck != null)
                    Deck.TakeOff(pending, deferred);
                else
                    _state.PendingFlights.Remove(pending);
                return;
            }
            Squadron squadron = _state.Squadron(pending.SquadronId);
            if (squadron == null)
            {
                _state.PendingFlights.Remove(pending);
                return;
            }
            // (0.24.1, B1) The one place every ground launch passes: with its field's runway out it stays on the ground, armed (a launch
            // wanted as soon as it is armed, an alert line's, a relief's, the AI's: each asks again at the next step).
            if (LaunchRefused(pending) != null)
                return;
            // ((1.0.4) Its order given on the ground no longer possible: it stays armed and held, told once.)
            if (OrderDropped(pending, _state.Base(squadron.BaseId).name, squadron.SideId, _state.Position(_state.Base(squadron.BaseId)), 0))
                return;
            AircraftSpec aircraft = _catalog.Aircraft(pending.UnitIni);
            LoadoutSpec loadout = aircraft.Loadout(pending.LoadoutName);
            double fuel = aircraft.RangeNm(loadout);
            var flight = new Flight
            {
                Id = _state.NextId(),
                Name = pending.Callsign,
                SideId = squadron.SideId,
                // ((Rework Q2.2) The flag most of its aircraft fly: a type's squadron may hold two nations' aircraft, SquadronRule.)
                Nation = Flags.OfAirframes(_state, squadron, pending.UnitIni, pending.Airframes),
                SquadronId = squadron.Id,
                UnitIni = pending.UnitIni,
                LoadoutName = loadout.Name,
                Position = _state.Position(_state.Base(squadron.BaseId)),
                SpeedKnots = aircraft.CruiseKnots,
                FuelNm = fuel,
                MaxFuelNm = fuel,
            };
            foreach (Airframe a in pending.Airframes)
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.AircraftAtTakeOff = flight.Airframes.Count;
            foreach (var weapon in pending.Weapons)
                flight.Weapons[weapon.Key] = weapon.Value;
            // (0.22 R5) A tanker takes its load up with it (Sim/Tankers).
            Tankers.TakeUp(flight);
            // A transport flight: its load, on its way to the field it serves (Airlift).
            if (pending.Airlift != null)
            {
                flight.Airlift = pending.Airlift;
                flight.Route.Add(new RoutePoint { Point = _state.Position(_state.Base(pending.Airlift.FieldId)), IsWaypoint = true });
                // (Beyond one leg: by stops, base hopping as a rebase does.)
                Rebases?.HopOut(flight, squadron.BaseId);
            }
            _state.PendingFlights.Remove(pending);
            _state.Flights.Add(flight);
            // (Sim/Rebases) Unarmed, on its way: told so, no "holding for orders".
            if (pending.Rebase != null && Rebases != null)
            {
                _state.Tell(flight.SideId, $"{flight.Name} airborne from {_state.Base(squadron.BaseId).name}, rebasing to {Rebases.ToName(pending.Rebase)}, unarmed.",
                    MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
                Rebases.TakeOff(flight, pending.Rebase);
                return;
            }
            // ((Rework G10) A squadron on a front: off by itself on its mission, its bombs given to it there.)
            if (pending.FrontSupportId != 0 && Support != null)
            {
                Support.TookOff(flight, pending.FrontSupportId);
                return;
            }
            // ((1.0.4) Its order given on the ground: flown now, told as one routine line naming it, no "holding for orders".)
            string tanker = Tankers.IsTanker(_state.Definition, flight.UnitIni) ? $", {Tankers.Describe(flight.TankerFuelT, Tankers.Capacity(_state.Definition, flight.UnitIni))}" : "";
            if (pending.Order != null && FlyOrder?.Invoke(flight, pending) is string doing)
            {
                _state.Tell(flight.SideId, AirOpsList.AirborneOnOrder(flight.Name, _state.Base(squadron.BaseId).name, loadout.Name + tanker, doing, Reliefs.StationText(_state, flight.Mission?.StationId ?? 0)),
                    MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
                return;
            }
            // (A transport flight: its airlift was told as it began loading.) (0.22.1) One of the player's that took off by itself
            // once armed (LAUNCH while it was still arming) is a toast that never pauses (FlightReady): it holds over its field for
            // orders. At the player's own click, or the AI's, a panel line.
            // ((Rework F2) One of his commanders' (PendingFlight.Commanded): a routine line, it flies its commander's mission.)
            bool notice = deferred && pending.StationId == 0 && !pending.Commanded && _state.IsPlayerSide(flight.SideId);
            // ((1.0.3, A3) A relief's names its station: "... (AirToAir). Keep relieved: CAP over Wake Island." Reliefs.StationText.)
            string station = Reliefs.StationText(_state, pending.StationId);
            if (flight.Airlift == null)
                _state.Tell(flight.SideId, $"{flight.Name} airborne from {_state.Base(squadron.BaseId).name} ({loadout.Name}"
                                           + (Tankers.IsTanker(_state.Definition, flight.UnitIni) ? $", {Tankers.Describe(flight.TankerFuelT, Tankers.Capacity(_state.Definition, flight.UnitIni))}" : "") + ")"
                                           + (notice ? ": holding over the field for orders." : ".") + (station != null ? $" {station}." : ""),
                    MessageKind.Air, notice ? MessageLevel.Notice : MessageLevel.Routine, flight.Position, flight.Id).FlightReady = notice;
        }

        // --- In the air -----------------------------------------------------------------------------

        // `arrived`: the flight reached the end of its route during this update.
        public void UpdateFlight(Flight flight, double movedNm, double hours, bool arrived)
        {
            // (0.24) A carrier's flight whose carrier is gone (not sunk in a battle, which loses her flights then: CarriersLost) has
            // nowhere to land: lost.
            if (flight.CarrierHullId != 0 && HomeOf(flight) == null)
            {
                Lose(flight, "has no carrier to return to");
                return;
            }
            // Going home to a field the enemy has taken meanwhile: to another of ours instead (0.22: it landed there, its
            // weapons and the transports' fuel into the enemy's stocks). With none left, it holds.
            if (flight.Returning && flight.LandingBaseId != null && _state.OwnerOf(flight.LandingBaseId) != flight.SideId)
            {
                string lost = flight.LandingBaseId;
                ReturnToBase(flight, $"{_state.Base(lost).name} fell to the enemy", HomeOf(flight)?.BaseId, diverted: true);
                if (flight.LandingBaseId == lost)
                    flight.LandingBaseId = null;
            }
            AircraftSpec aircraft = _catalog.Aircraft(flight.UnitIni);
            flight.FuelNm -= movedNm;
            // (Sim/Rebases) On a stop-over, or sent on a new way: its step is done.
            if (flight.Rebase != null && Rebases?.Update(flight) == true)
                return;
            // (So is an airlift's on its way by stops: Rebases.Hop.)
            if (flight.Hops != null && Rebases?.Hop(flight) == true)
                return;
            // (0.23: jets out of a battle with just the fuel for their field were lost on arriving there) Arriving first:
            // one whose fuel covered the way (to within LandingNm of the field, where it counts as there) lands or unloads, neither
            // charged the step's holding on top nor lost.
            // (Aircraft never run out of fuel on the campaign map: they always reach the base when they return. Whatever its fuel.)
            // ((Audit L28) And one homebound holding where its course ran out, over a field closed when it got there (WeatherEffects.FieldFlight,
            // no field open): it lands once the field reopens. Its course is spent, so `arrived` never comes again.)
            if ((arrived || flight.Returning && flight.Route.Count == 0) && Arrive(flight))
                return;
            // Holding: burning fuel on station for the part of the step it didn't fly (0.19.1: a flight that reached its field
            // in the step was charged the whole step's loiter on top, and ran dry on landing at high time compression).
            if (flight.Route.Count == 0)
                flight.FuelNm -= Math.Max(0, hours - (flight.SpeedKnots > 0 ? movedNm / flight.SpeedKnots : 0)) * aircraft.LoiterBurnNmPerHour;
            // (As above: never lost to fuel on the map: its tanks read empty and it turns home, if it isn't on its way
            // already (a rebase keeps its legs), and gets there.)
            if (flight.FuelNm <= 0)
            {
                flight.FuelNm = 0;
                if (!flight.Returning && flight.Rebase == null && flight.Hops == null)
                    ReturnToBase(flight, "bingo fuel", DestinationOf(flight)?.BaseId);
            }

            // ((Sim/Rebases) Not a rebasing flight: its legs are planned on its fuel. Nor an airlift on its way by stops.)
            // ((Rework G10) Not one on its way out to the front: it was assigned with the front in reach, there and back, and turns home over it if it must.)
            if (!flight.Returning && flight.BingoTankerId == 0 && flight.Rebase == null && flight.Hops == null && !OutToTheFront(flight) && IsBingo(flight, Math.Max(movedNm, hours * aircraft.LoiterBurnNmPerHour))
                && TankerAtBingo?.Invoke(flight) != true)
                ReturnToBase(flight, "bingo fuel", DestinationOf(flight)?.BaseId);
            AimAtCarrier(flight);
            HoldOverCarrier(flight);
        }

        private static bool OutToTheFront(Flight flight) => flight.Mission is GroupMission { Kind: MissionKind.FrontSupport, HoldSince: null };

        // (0.25, audit F48: carrier flights launched without orders hold over the carrier and follow her as she sails, but
        // offset slightly from her so the player can easily select their symbol) A carrier flight launched with no orders
        // (Flight.HoldsOverCarrier) holds HoldOffNm off her quarter (HoldBearingDeg from her course: astern and to starboard, clear of the
        // course line drawn ahead of her; to her south-east while she holds), its place there plotted again every Missions.ReplanMinutes
        // as she sails, and at once when it is there and she has moved HoldSlackNm on. (It was told "holding over the carrier", and held
        // where it took off as she sailed away.) Further off than LandingNm: it doesn't land there (Arrive). Paused while it flies to a
        // tanker (at bingo, or meeting one) or breaks away from a contact; over once given orders: a mission, a course of the player's
        // (its course no longer the hold's: HoldAimedAt), home.
        public const double HoldOffNm = 6, HoldBearingDeg = 135, HoldSlackNm = 1;

        private void HoldOverCarrier(Flight flight)
        {
            if (!flight.HoldsOverCarrier)
                return;
            TaskForce group = null;
            Hull hull = Deck == null ? null : Deck.HullOf(flight.CarrierHullId, out group);
            bool onHold = flight.Route.Count == 0 || flight.Route.Count == 1 && flight.HoldAimedAt is GeoPoint aimed && GeoPoint.DistanceNm(flight.Route[0].Point, aimed) < 0.5;
            bool waiting = flight.BingoTankerId != 0 || flight.MeetingTankerId != 0 || Withdrawing(flight);
            if (hull == null || group.SideId != flight.SideId || flight.Returning || flight.Mission != null || !onHold && !waiting)
            {
                flight.HoldsOverCarrier = false;
                flight.HoldAimedAt = null;
                return;
            }
            if (waiting)
                return;
            RoutePoint next = group.Route.FirstOrDefault(p => GeoPoint.DistanceNm(p.Point, group.Position) > 0.5);
            double course = next == null ? 0 : GeoPoint.BearingDeg(group.Position, next.Point);
            GeoPoint place = GeoPoint.Offset(group.Position, course + HoldBearingDeg, HoldOffNm);
            if (flight.Route.Count > 0 ? (_state.Now - flight.HomeAimedAt).TotalMinutes < Missions.ReplanMinutes : GeoPoint.DistanceNm(flight.Position, place) <= HoldSlackNm)
                return;
            // ((Rework A) Her place as the flight gets there, not now: she sails 6x her speed on the map, 12 nm in ReplanMinutes at
            // 25 kn, and it fell behind her: CarrierAir.Intercept, the hold's offset from there.)
            GeoPoint aim = GeoPoint.Offset(CarrierAir.Intercept(group, flight.Position, flight.SpeedKnots), course + HoldBearingDeg, HoldOffNm);
            flight.HomeAimedAt = _state.Now;
            flight.HoldAimedAt = aim;
            flight.Route.Clear();
            flight.Route.Add(new RoutePoint { Point = aim, IsWaypoint = true });
        }

        // Breaking away from a contact, on its withdrawal course (Battles.Withdraw; as Missions.Withdrawing).
        private bool Withdrawing(Flight flight) =>
            flight.Route.Count > 0 && _state.Disengaged.Any(d => d.WithdrawingId == flight.Id && GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, d.WithdrawTo) <= 0.5);

        // (0.24, carrier flights on the map) A carrier flight going home aims at her place as she sails: her place plotted again
        // every Missions.ReplanMinutes, at once when its course is run out (a flight is never left holding where she was).
        // (Rework A: aim ahead at the carrier's intercept point) At where it meets her, not where she is (Home.MeetPoint: she sails 6x
        // her speed on the map, and a flight aimed at her place now chased her wake); it lands when within LandingNm of her (Arrive).
        private void AimAtCarrier(Flight flight)
        {
            if (flight.CarrierHullId == 0 || !flight.Returning || HomeOf(flight) is not Home home)
                return;
            if (flight.Route.Count > 0 && (_state.Now - flight.HomeAimedAt).TotalMinutes < Missions.ReplanMinutes)
                return;
            flight.HomeAimedAt = _state.Now;
            flight.Route.Clear();
            flight.Route.Add(new RoutePoint { Point = home.MeetPoint(flight.Position, flight.SpeedKnots), IsWaypoint = true });
        }

        // At the end of its route a flight holds there, burning fuel on station, unless the route ended
        // on a friendly airfield: then it lands (returning, rebasing, or sent there by the player). A new
        // flight has no route yet and holds over its own field until given one.
        // A transport flight over the field it serves: it unloads and refuels, then flies home. True when it landed or unloaded.
        private bool Arrive(Flight flight)
        {
            if (flight.Airlift != null && !flight.Returning && _state.OwnerOf(flight.Airlift.FieldId) == flight.SideId
                && DistanceToField(flight.Airlift.FieldId, flight.Position) <= LandingNm)
            {
                string field = flight.Airlift.FieldId;
                bool hopped = flight.Hops != null;
                Unload?.Invoke(flight);
                flight.Airlift = null;
                flight.Hops = null;
                ReturnToBase(flight, "airlift delivered", quiet: true);
                // (Come by stops: home by stops, Rebases.HopHome.)
                if (hopped)
                    Rebases?.HopHome(flight, field);
                return true;
            }
            // (0.24: a carrier's flight lands only on her deck, within LandingNm of where she is now; never at a field.)
            if (flight.CarrierHullId != 0)
            {
                // ((Decks and fields) The player's own course onto a field of ours run out over it (Orders.SetCourse, `toDeck`:
                // LandingBaseId that field): it lands there, out of her wing for good (CarrierAir.LeaveDeck), joining the field's squadron of its
                // type (Land). Never on any other course (an automatic withdrawal's), nor one holding off her, on a mission, homing on
                // her, or flying to a tanker; the player's side only.)
                // (Asked first: with her within LandingNm of the field it came aboard her instead.)
                if (!flight.Returning && flight.Mission == null && !flight.HoldsOverCarrier && flight.BingoTankerId == 0 && flight.MeetingTankerId == 0 && Deck != null
                    && _state.IsPlayerSide(flight.SideId) && flight.LandingBaseId != null
                    && NearestFriendlyField(flight.SideId, flight.Position, LandingNm) == flight.LandingBaseId && Weather?.FieldClosed(flight.LandingBaseId) != true)
                {
                    string ashore = flight.LandingBaseId;
                    Deck.LeaveDeck(flight);
                    Land(flight, ashore);
                    return true;
                }
                // (0.25, audit F48: not one holding off her for orders, HoldOverCarrier.)
                // ((Rework C3) Not while her deck is closed by the weather: it holds off her, WeatherEffects.CarrierFlight.)
                if ((flight.Returning || flight.Mission == null && !flight.HoldsOverCarrier) && HomeOf(flight) is Home deck && deck.DistanceNm(flight.Position) <= LandingNm
                    && Weather?.DeckClosed(deck.Group) != true)
                {
                    LandAboard(flight);
                    return true;
                }
                return false;
            }
            // ((Decks and fields) A rebase to a carrier lands only aboard her, or at the field it is sent to without her: Sim/Rebases.)
            if (flight.Rebase != null && flight.Rebase.ToHullId != 0)
                return false;
            // (Not a flight on a mission, Sim/Missions: its legs may pass over a field of ours; it lands when sent home.)
            // (0.24.3: not one flying to a tanker at bingo.)
            if (flight.Returning || flight.Mission == null && flight.BingoTankerId == 0)
            {
                string field = flight.Returning ? flight.LandingBaseId : NearestFriendlyField(flight.SideId, flight.Position, LandingNm);
                // ((Rework C3) Not at a field closed by a typhoon: it holds over it (WeatherEffects diverts one bound there).)
                if (field != null && _state.OwnerOf(field) == flight.SideId && DistanceToField(field, flight.Position) <= LandingNm && Weather?.FieldClosed(field) != true)
                {
                    Land(flight, field);
                    return true;
                }
            }
            return false;
        }

        // Where the flight lands when it is done: the friendly airfield its route ends on (the player sent
        // it there), else its home base. A home base lost to the enemy falls back to the nearest friendly field.
        // (0.24, carrier flights on the map) Both are a Home (Sim/Home: a field, or her deck at the carrier's place now), null with
        // none; every user of a flight's landing place goes through them (a carrier is no base: BaseId is null for her).
        // ((Decks and fields) A carrier's flight on a course of the player's onto a field of ours: that field (it lands there,
        // Arrive); a rebase to a carrier: her deck.)
        public Home DestinationOf(Flight flight)
        {
            if (flight.CarrierHullId != 0)
                return !flight.Returning && RouteEndField(flight) is string ashore ? FieldHome(ashore) : HomeOf(flight);
            if (flight.Rebase != null && flight.Rebase.ToHullId != 0 && Deck?.HomeOf(flight.Rebase.ToHullId, flight.SideId) is Home bound)
                return bound;
            if (flight.Returning && (flight.LandingBaseId == null || _state.OwnerOf(flight.LandingBaseId) == flight.SideId))
                return FieldHome(flight.LandingBaseId);
            string routeField = RouteEndField(flight);
            if (routeField != null)
                return FieldHome(routeField);
            return HomeOf(flight);
        }

        // Where it goes home to: its carrier's deck, or its squadron's field, or, lost to the enemy (or the squadron gone), the nearest
        // friendly one.
        public Home HomeOf(Flight flight)
        {
            if (flight.CarrierHullId != 0)
                return Deck?.HomeOf(flight);
            string home = _state.Squadron(flight.SquadronId)?.BaseId;
            return FieldHome(home != null && _state.OwnerOf(home) == flight.SideId ? home : NearestFriendlyField(flight.SideId, flight.Position, double.MaxValue));
        }

        // A field as a Home (null: none).
        public Home FieldHome(string baseId)
        {
            BaseDefinition b = baseId == null ? null : _state.Base(baseId);
            return b == null ? null : new Home { Name = b.name, Point = _state.Position(b), BaseId = b.id };
        }

        // Fuel kept in hand on top of the distance to the destination field.
        public static double ReserveNm(Flight flight) => ReserveFraction * flight.MaxFuelNm;

        // Whether `fuelNm` covers its way to the field it is bound for and its reserve from where the campaign has it (AfterBattle's
        // first test; no field of its side left: true). ((Rework A) To a carrier, the way to where it meets her: Home.WayNm.)
        public bool CoversWayHome(Flight flight, double fuelNm)
        {
            Home bound = DestinationOf(flight) ?? HomeOf(flight);
            return bound == null || fuelNm >= bound.WayNm(flight.Position, flight.SpeedKnots) + ReserveNm(flight);
        }

        // (0.22 R4b, the losing experiment: floored at its reserve after a battle, flights far from home ran dry on their way back,
        // 138 of red's aircraft in 75 days, most of them fighters that had covered a group) A flight out of a battle with `after` of
        // fuel left (Battles.Apply: as read from the battle, else its hours' burn on station), which went in with `before`: with
        // enough for its way to the field it is bound for and its reserve, it flies on with it. Short of that, it left the battle at
        // bingo for a field (as a played battle's flights do, Sim/BattleFuel): its own if what it went in with covered the way
        // there and its reserve, else the nearest friendly field it did; it has the way there and its reserve left (no less than
        // `after`) and turns for it. None it could reach: (aircraft always reach a
        // base when they return: home to the nearest field of ours on what it has, never lost; always true now). (R4b: `read`, its fuel
        // read from a played battle, BattleFuel, is what it has: no bingo model then, the nearest field within that, its reserve
        // kept if it can be, else on the way alone.)
        // (0.22 R5, merged) With no field in reach at all, it isn't lost if a tanker of ours will refuel it (TankerAfterBattle,
        // Missions.TankerAfterBattle: one that catches it on its way home in time, one on station it reaches while the tanker is still
        // there with load for it; never one of `inBattle`, the flights of the same battle, their own fuel not settled yet): it left at
        // once with what it had, on its way home to the nearest field of ours (a meeting under way is over, the tanker catches it on
        // that way). A field in reach, it diverts there as any flight (a meeting under way ends, its old course not given back:
        // Missions.StillMeeting).
        // (0.23, the audit's B1b) A flight going home from the battle (Battles.ApplyLosses: an aircraft of it turned for home there)
        // keeps its `reason` through a diversion ("ordered home, diverted: short of fuel for NAF Atsugi"), and is bound `to` the
        // field one of its aircraft landed at in the battle, if one did (FlightLeft.Landed), not its own. Sent
        // there for that reason with fuel enough too, even one already on its way home to another field or for another reason
        // (returning to Atsugi, weapons expended, one of it landed at Chitose); a tanker station keeps the reason as well.
        // (0.23: a flight diverted after a battle is based at the new field, said on the report and as a
        // Notice; the far-RTB rule: one sent home whose fuel can't get it home diverts to the nearest field of its side it can reach
        // and is based there) What became of it, for the battle's report (`told`, BattleReport.AfterBattle): diverted, met by a tanker,
        // nothing when it flies on or home. The diversion's line told is a Notice (ReturnToBase).
        public bool AfterBattle(Flight flight, double before, double after, bool read = false, ICollection<Flight> inBattle = null, string reason = null, string to = null,
                                List<string> told = null)
        {
            // (0.24: a carrier's flight has her deck to go to and no other, no field to divert to, no tanker; short
            // of her way, it flies to her on what it has and lands, AfterBattleOnDeck.)
            if (flight.CarrierHullId != 0)
                return AfterBattleOnDeck(flight, before, after, read, reason, told);
            double reserve = ReserveNm(flight);
            string bound = to ?? DestinationOf(flight)?.BaseId ?? HomeOf(flight)?.BaseId;
            string why = reason ?? "bingo fuel";
            double Need(string field) => DistanceToField(field, flight.Position) + reserve;
            bool Sent(string field) => flight.Returning && flight.LandingBaseId == field && (reason == null || flight.ReturnReason?.StartsWith(why) == true);
            if (bound == null || after >= Need(bound))
            {
                // (No field of its side left at all: as before, its reserve at least; it holds where it is.)
                flight.FuelNm = bound == null ? Math.Max(reserve, after) : after;
                if (reason != null && bound != null && !Sent(bound))
                    ReturnToBase(flight, why, bound);
                return true;
            }
            double had = read ? after : Math.Max(before, after);
            List<string> ours = _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == flight.SideId)
                .OrderBy(b => DistanceToField(b.id, flight.Position)).Select(b => b.id).ToList();
            string field = _state.OwnerOf(bound) == flight.SideId && Need(bound) <= had ? bound
                : ours.FirstOrDefault(b => Need(b) <= had) ?? ours.FirstOrDefault(b => DistanceToField(b, flight.Position) <= had);
            if (field == null)
            {
                // (0.22 R5) A tanker to refuel it: home to the nearest field of ours (a meeting under way over), the tanker catches it
                // on that way, or it goes by a tanker station on it (Missions.TankerAfterBattle).
                if (TankerAfterBattle != null)
                {
                    flight.FuelNm = had;
                    ReturnToBase(flight, $"{why}: short of fuel for any field", ours.FirstOrDefault(), quiet: true);
                    if (TankerAfterBattle(flight, inBattle, why))
                    {
                        told?.Add(TankerText(flight.Name));
                        return true;
                    }
                }
                // (Aircraft never run out of fuel on the campaign map: they always reach the base when they return.
                // Never lost: home to the nearest field of ours on what it has, where it lands (UpdateFlight floors its fuel).)
                flight.FuelNm = Math.Max(0, had);
                if (!flight.Returning || flight.LandingBaseId != ours.FirstOrDefault())
                    ReturnToBase(flight, $"{why}: short of fuel for any field", ours.FirstOrDefault());
                return true;
            }
            flight.FuelNm = Math.Max(after, Math.Min(had, Need(field)));
            if (!Sent(field))
                ReturnToBase(flight, field == bound ? why : $"{why}, diverted: short of fuel for {_state.Base(bound).name}", field, diverted: field != bound);
            if (field != bound)
                told?.Add(DivertedText(flight.Name, _state.Base(field).name, _state.Base(bound).name, RebasesAt(flight, field)));
            return true;
        }

        // (0.24) AfterBattle for a carrier's flight: as a field's, to her place, but with nowhere else to go.
        private bool AfterBattleOnDeck(Flight flight, double before, double after, bool read, string reason, List<string> told)
        {
            Home deck = HomeOf(flight);
            if (deck == null)
                return true;
            // ((Rework A) The way to where it meets her, Home.WayNm: she sails 6x her speed on the map.)
            double reserve = ReserveNm(flight), way = deck.WayNm(flight.Position, flight.SpeedKnots), need = way + reserve;
            string why = reason ?? "bingo fuel";
            bool sent = flight.Returning && (reason == null || flight.ReturnReason?.StartsWith(why) == true);
            if (after >= need)
            {
                flight.FuelNm = after;
                if (reason != null && !sent)
                    ReturnToBase(flight, why);
                return true;
            }
            double had = read ? after : Math.Max(before, after);
            // ((As AfterBattle) Short of her way too: never lost, it flies to her on what it has and lands.)
            flight.FuelNm = Math.Max(0, Math.Max(after, Math.Min(had, need)));
            if (!sent)
                ReturnToBase(flight, why);
            return true;
        }

        // The battle report's lines (AfterBattle): "Ripper 1 diverted to Misawa AB, short of fuel for NAF Atsugi: based there once it
        // lands." (`based`: not its squadron's own field, nor a depot's transports, which go back to theirs, Airlift.Rehome); "Ripper
        // 1 was short of fuel for any field: a tanker of ours refuels it on its way home." (The "ran out of fuel
        // after the battle and was lost" line went with its last caller: no aircraft is lost to fuel on the map.)
        public static string DivertedText(string flight, string field, string bound, bool based) =>
            $"{flight} diverted to {field}, short of fuel for {bound}" + (based ? ": based there once it lands." : ".");

        public static string TankerText(string flight) => $"{flight} was short of fuel for any field: a tanker of ours refuels it on its way home.";

        // Whether landing at `field` bases it there (Land): its squadron's field is another (or its squadron is gone), not a depot's.
        public bool RebasesAt(Flight flight, string field) =>
            !(_state.Squadron(flight.SquadronId) is Squadron squadron) || squadron.BaseId != field && squadron.AirliftOf == null;

        // (None for a flight on a mission, Sim/Missions: its legs may end near a field of ours without its being bound there.)
        // ((Decks and fields) A carrier's only on the player's own course onto that field (its LandingBaseId, Orders.SetCourse):
        // it lands there. (0.24: none for a carrier's.) Not one holding off her: its place off her is no field's.)
        public string RouteEndField(Flight flight) => RouteEndField(_state, flight);

        // (Static too: FieldLimits.Based reads it from places that have no AirOperations.)
        public static string RouteEndField(CampaignState state, Flight flight)
        {
            if (flight.Route.Count == 0 || flight.Mission != null && !flight.Returning || flight.HoldsOverCarrier || flight.CarrierHullId != 0 && flight.LandingBaseId == null)
                return null;
            string field = NearestFriendlyField(state, flight.SideId, flight.Route[flight.Route.Count - 1].Point, LandingNm);
            return flight.CarrierHullId != 0 && field != flight.LandingBaseId ? null : field;
        }

        // (A carrier's flight on the player's own course onto a field of ours (Land at, a course onto it): her deck is no business of its.)
        public bool BoundAshore(Flight flight) =>
            flight.CarrierHullId != 0 && !flight.Returning && flight.LandingBaseId != null && RouteEndField(flight) == flight.LandingBaseId;

        // Time to turn back: the fuel only just covers the way to the destination field (plus reserve). A
        // route that itself ends on that field within reach is fine to fly on.
        // (Looked at once a step: with the next step's way out and back too, as much as this one's (its flying, or its fuel
        // burnt holding on station for the step, the more), so that it doesn't fly on past it and come up short: 0.19.1, covering flights were lost so. Not for a flight whose course ends on that field
        // with fuel enough for it: an airlift's one-way leg, a ferry.)
        private bool IsBingo(Flight flight, double stepNm)
        {
            Home home = DestinationOf(flight);
            if (home == null)
                return false;
            double reserve = ReserveNm(flight);
            if (home.BaseId != null && home.BaseId == RouteEndField(flight) && RouteLengthNm(flight) + reserve <= flight.FuelNm)
                return false;
            // ((Rework A) To a carrier, the way to where it meets her (Home.WayNm), not to her place now: she sails 6x her speed on the
            // map, away from a flight behind her.)
            return flight.FuelNm <= home.WayNm(flight.Position, flight.SpeedKnots) + reserve + 2 * stepNm;
        }

        public static double RouteLengthNm(Mover mover)
        {
            double total = 0;
            GeoPoint previous = mover.Position;
            foreach (RoutePoint p in mover.Route)
            {
                total += GeoPoint.DistanceNm(previous, p.Point);
                previous = p.Point;
            }
            return total;
        }

        // Head for `field` (default: the home base) if the fuel allows, else divert to the nearest friendly
        // airfield in reach.
        // (0.23: diverted flights had been nowhere to be found; told by a routine line that never toasts) A diversion, here or the
        // caller's (`diverted`: AfterBattle's, a home field fallen), is a Notice.
        public void ReturnToBase(Flight flight, string reason, string field = null, bool quiet = false, bool diverted = false)
        {
            // ((1.0.1 relief) The player's order off its mission: a mission over by itself (Missions.CarryFlight) has dropped it first.)
            bool ordered = reason == Orders.OrderedReason && flight.Mission != null;
            // (0.24: a carrier's flight goes to her deck, wherever she is, whatever field it is told.)
            if (flight.CarrierHullId != 0)
            {
                ReturnToCarrier(flight, reason, quiet);
                if (ordered && flight.Returning)
                    SentHome?.Invoke(flight);
                return;
            }
            string wanted = field ?? HomeOf(flight)?.BaseId;
            field = wanted == null ? null : ChooseField(flight, wanted);
            if (field != wanted && field != null)
            {
                reason += $", diverted: {_state.Base(wanted).name} not usable";
                diverted = true;
            }
            if (field == null)
            {
                _state.Tell(flight.SideId, $"{flight.Name}: no friendly airfield to return to.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                return;
            }
            flight.Returning = true;
            flight.ReturnReason = reason;
            // (A mission of the player's is over: Sim/Missions.)
            flight.Mission = null;
            flight.LandingBaseId = field;
            flight.Route.Clear();
            flight.Route.Add(new RoutePoint { Point = _state.Position(_state.Base(field)), IsWaypoint = true });
            if (!quiet)
                _state.Tell(flight.SideId, $"{flight.Name} returning to {_state.Base(field).name} ({reason}).", MessageKind.Air,
                    diverted ? MessageLevel.Notice : MessageLevel.Routine, flight.Position, flight.Id);
            if (ordered)
                SentHome?.Invoke(flight);
        }

        // (0.24) Head for her carrier's place (aimed at it again as she sails: AimAtCarrier).
        private void ReturnToCarrier(Flight flight, string reason, bool quiet)
        {
            Home deck = HomeOf(flight);
            if (deck == null)
            {
                _state.Tell(flight.SideId, $"{flight.Name}: no carrier to return to.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                return;
            }
            flight.Returning = true;
            flight.ReturnReason = reason;
            flight.Mission = null;
            flight.LandingBaseId = null;
            flight.HoldsOverCarrier = false;
            flight.HoldAimedAt = null;
            flight.HomeAimedAt = _state.Now;
            flight.Route.Clear();
            // ((Rework A) Where it meets her: AimAtCarrier.)
            flight.Route.Add(new RoutePoint { Point = deck.MeetPoint(flight.Position, flight.SpeedKnots), IsWaypoint = true });
            if (!quiet)
                _state.Tell(flight.SideId, $"{flight.Name} returning to {deck.Name} ({reason}).", MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
        }

        // The friendly airfield an order near `target` means, if any.
        public string FieldNear(string sideId, GeoPoint target) => NearestFriendlyField(sideId, target, SnapToFieldNm);

        // (0.25, audit F02) A point a flight is sent to that isn't meant as a landing (Orders.SetCourse, toField false: the AI's missions,
        // the alert lines' interceptions), kept clear of the side's fields: one within LandingNm + ClearSlackNm of a field is moved out to
        // OffFieldNm from it (away from the field, on the side the point lies, else the side `from` lies: a patrol over the field
        // itself). Within LandingNm it would land there on arriving (Arrive) and count as homebound on its way (Homebound). (A few
        // passes: moved off one field, it may have come near another. Where fields of the side lie under some 12 nm apart, the point
        // may still be within LandingNm of one after the three passes: the flight then lands there on arriving, as before 0.25.)
        public const double OffFieldNm = LandingNm + 1, ClearSlackNm = 0.5;

        public GeoPoint ClearOfFields(string sideId, GeoPoint point, GeoPoint from)
        {
            for (int pass = 0; pass < 3; pass++)
            {
                if (!(NearestFriendlyField(sideId, point, LandingNm + ClearSlackNm) is string field))
                    return point;
                GeoPoint at = _state.Position(_state.Base(field));
                double bearing = GeoPoint.DistanceNm(at, point) >= ClearSlackNm ? GeoPoint.BearingDeg(at, point)
                    : GeoPoint.DistanceNm(at, from) >= ClearSlackNm ? GeoPoint.BearingDeg(at, from) : 0;
                point = GeoPoint.Offset(at, bearing, OffFieldNm);
            }
            return point;
        }

        // On its way home: returning to base, or flying its last leg onto a friendly airfield (the player's
        // course home). Such flights make no contact and don't join battles. (Not a transport flight with its load, on its
        // one leg to a friendly field: it can be met.) (Sim/Rebases: one that took off to rebase, until it lands; never met.)
        // (Nor one on the ground refuelling on a stop of its way: Flight.Hops.)
        public bool Homebound(Flight flight) => flight.Returning || flight.Unarmed || flight.Hops?.AtStopId != null
                                                || (flight.Airlift == null && flight.Route.Count == 1 && RouteEndField(flight) != null);

        // (Rework C3) A field closed by a typhoon (WeatherEffects.FieldClosed) is no choice while an open one is: the nearest open one in reach,
        // else the nearest open one at all, else (every field of the side closed) as before.
        private string ChooseField(Flight flight, string wanted)
        {
            bool Open(string id) => Weather?.FieldClosed(id) != true;
            if (_state.OwnerOf(wanted) == flight.SideId && DistanceToField(wanted, flight.Position) <= flight.FuelNm && Open(wanted))
                return wanted;
            // (The player's take the nearest open one in reach with room first: FieldLimits.)
            Func<string, bool> room = FieldLimits.HasRoom(_state, _catalog, flight.SideId, flight.Airframes.Count, flight);
            return NearestFriendlyField(flight.SideId, flight.Position, flight.FuelNm, id => Open(id) && room(id))
                   ?? NearestFriendlyField(flight.SideId, flight.Position, flight.FuelNm, Open)
                   ?? NearestFriendlyField(flight.SideId, flight.Position, double.MaxValue, Open)
                   ?? (_state.OwnerOf(wanted) == flight.SideId && DistanceToField(wanted, flight.Position) <= flight.FuelNm ? wanted : null)
                   ?? NearestFriendlyField(flight.SideId, flight.Position, flight.FuelNm)
                   ?? NearestFriendlyField(flight.SideId, flight.Position, double.MaxValue);
        }

        // (Sim/Rebases: where a flight with no way on makes for: the nearest open field of the side, else the nearest.)
        public string NearestField(string sideId, GeoPoint position) =>
            NearestFriendlyField(sideId, position, double.MaxValue, id => Weather?.FieldClosed(id) != true) ?? NearestFriendlyField(sideId, position, double.MaxValue);

        // (A flight with no way on, as above; the player's take the nearest open one in reach with room first: FieldLimits.)
        public string NearestField(Flight flight)
        {
            Func<string, bool> room = FieldLimits.HasRoom(_state, _catalog, flight.SideId, flight.Airframes.Count, flight);
            return NearestFriendlyField(flight.SideId, flight.Position, flight.FuelNm, id => Weather?.FieldClosed(id) != true && room(id)) ?? NearestField(flight.SideId, flight.Position);
        }

        private string NearestFriendlyField(string sideId, GeoPoint position, double maxNm, Func<string, bool> usable = null) =>
            NearestFriendlyField(_state, sideId, position, maxNm, usable);

        private static string NearestFriendlyField(CampaignState state, string sideId, GeoPoint position, double maxNm, Func<string, bool> usable = null) =>
            state.Definition.bases
                .Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == sideId && (usable == null || usable(b.id)))
                .Select(b => (b.id, Distance: GeoPoint.DistanceNm(position, state.Position(b))))
                .Where(x => x.Distance <= maxNm)
                .OrderBy(x => x.Distance)
                .Select(x => x.id)
                .FirstOrDefault();

        private double DistanceToField(string baseId, GeoPoint position) =>
            GeoPoint.DistanceNm(position, _state.Position(_state.Base(baseId)));

        // Aircraft join the squadron at the field (their own at home, one of the same name elsewhere) and
        // go into maintenance.
        // ((Decks and fields) A flight off a carrier's deck (Flight.LeftHullId, no squadron: CarrierAir.LeaveDeck) joins the
        // field's squadron of its type, its stores target raised for them, nothing brought (no kit out of her magazine), told by her name.)
        private void Land(Flight flight, string fieldId)
        {
            FieldLimits.Landing(_state, _catalog, flight, fieldId);
            int deckId = flight.LeftHullId;
            bool offDeck = deckId != 0 && flight.SquadronId == 0 && flight.CarrierHullId == 0;
            // (A squadron gone meanwhile, 0.22: its aircraft form a new one there under the flight's name; (0.25) under the flight's flag
            // when it isn't its type's, an allied squadron's.)
            // ((Rework Q2.2, the squadron rule; 1.0.1 every side's) Aircraft join their type's squadron where they land, whatever its
            // flag (it keeps its name; each aircraft keeps its own flag, Airframe.Nation); none of their type there: as before, their own
            // squadron's detachment, or a new squadron for a squadron gone.)
            Squadron home = _state.Squadron(flight.SquadronId);
            bool pooled = SquadronRule.Applies(_state, flight.SideId);
            // ((1.0.3, A6: Fly home only) Off the deck of a carrier of his group, landing at a field outside
            // his post: kept apart from that field's squadrons, in a squadron of their own marked with her hull (Squadron.LeftHullId), which
            // Fly home sends back to her (Rebases.FlyHome); never that field's commander's to fly (Career.Away).)
            bool deckApart = offDeck && Career.KeepsApartOffDeck(_state, deckId, fieldId);
            Squadron origin = home
                              ?? WingDetachment(flight, fieldId)
                              ?? (deckApart ? _state.Squadrons.FirstOrDefault(s => s.BaseId == fieldId && s.SideId == flight.SideId && s.LeftHullId == deckId
                                                                                  && s.Airframes.All(a => a.UnitIni == flight.UnitIni))
                                  : pooled ? SquadronRule.TypeAt(_state, fieldId, flight.SideId, flight.UnitIni) : null)
                              ?? new Squadron
                              {
                                  Id = _state.NextId(), Name = offDeck && pooled ? SquadronRule.NewName(_state, _catalog, flight.UnitIni, _state.Base(fieldId)) : flight.Name,
                                  SideId = flight.SideId, BaseId = fieldId,
                                  Nation = flight.Nation != null && flight.Nation != Flags.OfAircraft(_state, flight.SideId, flight.UnitIni, _state.Base(fieldId)?.nation) ? flight.Nation : null,
                                  LeftHullId = deckApart ? deckId : 0,
                              };
            // ((1.0.3, A6: Fly home only) In Career, his aircraft landing at a field outside his post come under that
            // field's command (Career.CommandsSquadron; only Fly home is his) but join none of its squadrons: his squadron's detachment there, never
            // flown nor merged by that field (Career.Away), and the squadron is never moved there whole (its emptied self stays at his field for
            // them to come home to).)
            bool apart = Career.KeepsApart(_state, origin, fieldId);
            Squadron joins = origin.BaseId != fieldId && pooled && !apart && SquadronRule.Pooled(origin) ? SquadronRule.TypeAt(_state, fieldId, flight.SideId, flight.UnitIni, origin) : null;
            Squadron target = origin.BaseId == fieldId ? origin : joins ?? DetachmentAt(origin, fieldId);
            // ((Rework Q2.2) Never into a squadron of another type (an older save's split left a detachment of one type whose parent,
            // at this field, flies another): a new squadron of the type there instead.)
            bool formed = false;
            if (pooled && target != origin && target.Airframes.Any(a => a.UnitIni != flight.UnitIni))
            {
                target = new Squadron { Id = _state.NextId(), Name = SquadronRule.NewName(_state, _catalog, flight.UnitIni, _state.Base(fieldId)), SideId = flight.SideId,
                                        BaseId = fieldId, Nation = origin.Nation,
                                        // ((1.0.3, A6) Kept apart: still a detachment of his squadron, or of her wing.)
                                        ParentId = apart ? (origin.ParentId != 0 ? origin.ParentId : origin.Id) : 0,
                                        DetachedFromHullId = apart ? origin.DetachedFromHullId : 0, LeftHullId = apart ? origin.LeftHullId : 0 };
                formed = true;
            }
            if (!_state.Squadrons.Contains(target))
                _state.Squadrons.Add(target);
            // (Each aircraft's flag as it flew: its own, else its squadron's, else the flight's for a squadron gone.)
            var flags = new List<string>(flight.Airframes.Count);
            foreach (Airframe a in flight.Airframes)
                flags.Add(!string.IsNullOrEmpty(a.Nation) ? a.Nation : home != null ? Flags.OfAircraft(_state, home, a.UnitIni) : flight.Nation);
            AircraftSpec aircraft = _catalog.Aircraft(flight.UnitIni);
            LoadoutSpec loadout = aircraft.Loadout(flight.LoadoutName);
            // Based here from now on: what the old field should hold for them moves here, and their fly-away kit with them,
            // from the old field and, as far as it falls short, from that field's port. Not from a field the enemy has taken
            // meanwhile (nor is that field's target touched).
            bool originHeld = _state.OwnerOf(origin.BaseId) == flight.SideId, kit = false;
            // (A depot's transports landing elsewhere stay its: their stores stay at its field, Airlift.Rehome brings them back.)
            if (target != origin && origin.AirliftOf == null)
            {
                if (originHeld)
                {
                    Logistics.MoveAircraftStores(_state, _catalog, aircraft, flight.Airframes.Count, origin.BaseId, fieldId);
                    string port = _state.Base(origin.BaseId).port;
                    kit = Logistics.MoveKit(_state, _catalog, aircraft, flight.Airframes.Count, origin.BaseId, fieldId,
                        port != null && _state.OwnerOf(port) == flight.SideId ? port : null).Count > 0;
                }
                else
                {
                    Logistics.AddAircraftStores(Logistics.TargetFor(_state, fieldId), _catalog, aircraft, flight.Airframes.Count);
                }
            }
            for (int i = 0; i < flight.Airframes.Count; i++)
            {
                Airframe a = flight.Airframes[i];
                a.Status = AirframeStatus.Maintenance;
                a.Until = _state.Now.AddMinutes(loadout.CoolDownMinutes * BaseStrikes.TurnaroundFactor(_state, fieldId));
                if (target != origin)
                {
                    // ((1.0.1, the squadron rule for every side) The AI's own record of its squadron follows it to the one it joins.)
                    SquadronRule.Follow(_state, origin, target, a);
                    origin.Airframes.Remove(a);
                }
                if (!target.Airframes.Contains(a))
                    target.Airframes.Add(a);
                if (pooled)
                    SquadronRule.KeepFlag(_state, target, a, flags[i]);
            }
            // (0.22 R5) A tanker's load it didn't give stays aboard its aircraft (Sim/Tankers).
            Tankers.BringBack(_state.Definition, flight);
            // ((Rework G10: bombs are not stocked) A sortie on a front brings back nothing a stock ever gave it.)
            if (flight.FrontSupportId != 0)
                flight.Weapons.Clear();
            // Weapons not fired go into the stocks where it lands; so does a transport's load it couldn't deliver (as much
            // as the transports left carry).
            Logistics.Return(_state.StockOf(fieldId), _catalog, flight.Weapons, aircraft: true);
            if (flight.Airlift != null)
            {
                double share = flight.Airlift.Airframes == 0 ? 0 : Math.Min(1, (double)flight.Airframes.Count / flight.Airlift.Airframes);
                _state.StockOf(fieldId).Add(flight.Airlift.Cargo, share);
                LandedWithLoad?.Invoke(flight, share);
                flight.Airlift = null;
            }
            // Transports give back the fuel they didn't burn (their long legs would drain a field otherwise).
            if (Airlift.IsTransport(_state.Definition, flight.UnitIni) && flight.MaxFuelNm > 0)
                _state.StockOf(fieldId).JetFuelT += flight.Airframes.Count * loadout.FuelKg / 1000 * Math.Max(0, flight.FuelNm) / flight.MaxFuelNm;
            _state.Flights.Remove(flight);
            string fromId = origin.BaseId;
            bool moved = false;
            // ((1.0.3, A6) Not his squadron kept apart at a field outside his post: it stays at his field for its detachment there to fly home to.)
            if (target != origin && origin.AirliftOf == null && origin.Airframes.Count == 0 && _state.Squadrons.Contains(origin) && !(apart && origin.ParentId == 0))
            {
                // (0.24.3: a player who moves aircraft between bases keeps them there; sending them back would be counter
                // productive) The last of a squadron's aircraft gone to a detachment of its: the squadron itself moves there, under its
                // own name, the detachment folded into it; nothing left behind. A detachment emptied so is folded into where its
                // aircraft went (Fold).
                if (target.ParentId == origin.Id)
                {
                    Fold(target, origin);
                    origin.BaseId = fieldId;
                    target = origin;
                    moved = true;
                }
                else if (origin.ParentId != 0 || joins != null || formed)
                {
                    // ((Rework Q2.2) And a squadron whose last aircraft joined their type's squadron there: folded into it, which keeps its name.)
                    Fold(origin, target);
                }
            }
            if (offDeck)
            {
                Logistics.AddAircraftStores(Logistics.TargetFor(_state, fieldId), _catalog, aircraft, flight.Airframes.Count);
                string deck = deckId != 0 && Deck?.HullOf(deckId, out _) is Hull left ? $" out of {left.Name}'s wing" : "";
                _state.Tell(flight.SideId, $"{flight.Name} landed at {_state.Base(fieldId).name}: {flight.Airframes.Count} {_catalog.DisplayName(flight.UnitIni)}{deck} join {target.Name}.",
                    MessageKind.Air, MessageLevel.Notice, _state.Position(_state.Base(fieldId)));
                return;
            }
            // (A depot's transports go back to its airfield once landed: Airlift.Rehome.)
            if ((target == origin && !moved) || origin.AirliftOf != null)
            {
                _state.Tell(flight.SideId, $"{flight.Name} landed at {_state.Base(fieldId).name}.", MessageKind.Air, MessageLevel.Routine, _state.Position(_state.Base(fieldId)));
                return;
            }
            // Rebased: how many sorties of its loadout it can fly from there now (its kit and what it brought back).
            int count = flight.Airframes.Count;
            int sorties = count == 0 ? 0 : Logistics.CanArm(_state.StockOf(fieldId), _catalog, loadout, count * 100) / count;
            string from = _state.Base(fromId).name;
            string text = sorties > 0
                ? $"{flight.Name} landed at {_state.Base(fieldId).name}, based there now: weapons and fuel for {sorties} sortie{(sorties == 1 ? "" : "s")} of {loadout.Name} there"
                  + (kit ? $" (its fly-away kit from {from})." : ".")
                : $"{flight.Name} landed at {_state.Base(fieldId).name}, based there now, with nothing there to arm it for {loadout.Name}"
                  + (originHeld ? $" ({from} had no kit to send): supply will bring it." : $" ({from} is in enemy hands): supply will bring it.");
            if (moved)
                text += $" All of {origin.Name} is based there now.";
            else if (joins != null)
                text += $" Its aircraft joined {joins.Name}.";
            // (0.23) A Notice, so that a flight diverted and based elsewhere is seen (a routine line, it wasn't).
            _state.Tell(flight.SideId, text, MessageKind.Air, MessageLevel.Notice, _state.Position(_state.Base(fieldId)));
        }

        // (Rework C3) A carrier's flight diverted ashore (Flight.DetachedFromHullId), landing: her wing's detachment at
        // the field, the one there already (by her hull, Squadron.DetachedFromHullId) or a new one "<carrier> air wing det.", formed only now
        // (a flight lost on the way leaves no empty squadron behind), with what the field should hold for them added to its stores' target.
        // Her gone meanwhile: null (an ordinary squadron under the flight's name, as for a squadron gone).
        private Squadron WingDetachment(Flight flight, string fieldId)
        {
            if (flight.DetachedFromHullId == 0 || !(Deck?.HullOf(flight.DetachedFromHullId, out _) is Hull hull))
                return null;
            Squadron squadron = _state.Squadrons.FirstOrDefault(q => q.DetachedFromHullId == hull.Id && q.BaseId == fieldId && q.SideId == flight.SideId);
            if (squadron == null)
            {
                squadron = new Squadron { Id = _state.NextId(), Name = $"{hull.Name} air wing det.", SideId = flight.SideId, BaseId = fieldId, Nation = flight.Nation, DetachedFromHullId = hull.Id };
                _state.Squadrons.Add(squadron);
            }
            Logistics.AddAircraftStores(Logistics.TargetFor(_state, fieldId), _catalog, _catalog.Aircraft(flight.UnitIni), flight.Airframes.Count);
            flight.DetachedFromHullId = 0;
            flight.SquadronId = squadron.Id;
            return squadron;
        }

        // (0.23, airbases in battles) A flight's aircraft landed at a field of its side in a battle (Battles.Apply): `airframes` of
        // it (none given: all, the flight itself) land there as a flight arriving over it does (Land: no fuel charged, maintenance,
        // based there if it isn't their squadron's field, told), with `weapons` of what it carries (none given: their share; the whole
        // flight, all of it); the rest fly on as the flight, its tanker load shared.
        public void LandAt(Flight flight, string fieldId, IReadOnlyCollection<Airframe> airframes = null, IReadOnlyDictionary<string, int> weapons = null)
        {
            List<Airframe> landing = (airframes ?? flight.Airframes).Where(flight.Airframes.Contains).Distinct().ToList();
            if (landing.Count == 0 || _state.Base(fieldId) == null || _state.OwnerOf(fieldId) != flight.SideId)
                return;
            if (landing.Count == flight.Airframes.Count)
            {
                Land(flight, fieldId);
                return;
            }
            Land(SplitOff(flight, landing, weapons), fieldId);
        }

        // `landing` aircraft of a flight (some of them) split off into a flight of their own, in the air still, with `weapons` of what it
        // carries (none given: their share) and their share of its tanker load. ((Decks and fields) Sim/Rebases' too.)
        public Flight SplitOff(Flight flight, List<Airframe> landing, IReadOnlyDictionary<string, int> weapons)
        {
            var part = new Flight
            {
                Id = _state.NextId(), Name = flight.Name, SideId = flight.SideId, Nation = flight.Nation, SquadronId = flight.SquadronId, CarrierHullId = flight.CarrierHullId,
                UnitIni = flight.UnitIni, LoadoutName = flight.LoadoutName, Position = flight.Position, SpeedKnots = flight.SpeedKnots, FuelNm = flight.FuelNm, MaxFuelNm = flight.MaxFuelNm,
                FrontSupportId = flight.FrontSupportId,
            };
            double share = (double)landing.Count / flight.Airframes.Count;
            foreach (Airframe a in landing)
            {
                flight.Airframes.Remove(a);
                part.Airframes.Add(a);
            }
            // (What each took off with: those split off their own; the rest keep any lost. An older save's 0 stays.)
            part.AircraftAtTakeOff = landing.Count;
            if (flight.AircraftAtTakeOff > 0)
                flight.AircraftAtTakeOff = Math.Max(flight.Airframes.Count, flight.AircraftAtTakeOff - landing.Count);
            foreach (string ammo in flight.Weapons.Keys.ToList())
            {
                int n = Math.Min(flight.Weapons[ammo], weapons != null ? (weapons.TryGetValue(ammo, out int w) ? Math.Max(0, w) : 0) : (int)Math.Round(flight.Weapons[ammo] * share));
                part.Weapons[ammo] = n;
                flight.Weapons[ammo] -= n;
            }
            part.TankerFuelT = flight.TankerFuelT * share;
            flight.TankerFuelT -= part.TankerFuelT;
            _state.Flights.Add(part);
            return part;
        }

        // (0.24, carrier flights on the map) A carrier flight's aircraft landed on her deck, her place or in a battle (Battles.Apply:
        // `airframes`, some of them or none given for all, with `weapons` of what they carry): the deck's count up, the weapons back in
        // her magazine, the aircraft cooling down before they launch again (CarrierAir.Recover); the rest of the flight flies on.
        public void LandAboard(Flight flight, IReadOnlyCollection<Airframe> airframes = null, IReadOnlyDictionary<string, int> weapons = null)
        {
            List<Airframe> landing = (airframes ?? flight.Airframes).Where(flight.Airframes.Contains).Distinct().ToList();
            if (landing.Count == 0 || Deck == null)
                return;
            Deck.Recover(landing.Count == flight.Airframes.Count ? flight : SplitOff(flight, landing, weapons));
        }

        // (Decks and fields: a land aircraft of one of her types may land aboard a friendly carrier with room) A land-based
        // flight's aircraft aboard a carrier of its side as a played battle ends (Battles.Apply: `airframes`, no more than her room, with
        // `weapons` of what they carry): into her wing as counts (CarrierAir.Board), what they didn't fire back to their own field's stock;
        // the rest of the flight flies on. How many she took.
        public int BoardFromBattle(Flight flight, Hull hull, IReadOnlyCollection<Airframe> airframes, IReadOnlyDictionary<string, int> weapons)
        {
            List<Airframe> landing = airframes.Where(flight.Airframes.Contains).Distinct().ToList();
            if (landing.Count == 0 || Deck == null || hull == null)
                return 0;
            return Deck.Board(landing.Count == flight.Airframes.Count ? flight : SplitOff(flight, landing, weapons), hull);
        }

        // (0.23) Aircraft of a squadron's sortie off its field that landed at another field of its side in a battle (Battles.Apply):
        // based there now, as a flight landing there (Land, under the squadron's name), `weapons` (what they didn't fire) into its stock.
        public void LandSortie(Squadron squadron, string unitIni, string loadoutName, IReadOnlyCollection<Airframe> airframes, IReadOnlyDictionary<string, int> weapons, string fieldId)
        {
            if (squadron == null || _state.Base(fieldId) == null || _state.OwnerOf(fieldId) != squadron.SideId || airframes == null || airframes.Count == 0)
                return;
            var flight = new Flight
            {
                Id = _state.NextId(), Name = squadron.Name, SideId = squadron.SideId, SquadronId = squadron.Id, UnitIni = unitIni, LoadoutName = loadoutName,
                Nation = Flags.OfAircraft(_state, squadron, unitIni), Position = _state.Position(_state.Base(fieldId)),
            };
            flight.Airframes.AddRange(airframes);
            flight.AircraftAtTakeOff = flight.Airframes.Count;
            foreach (var weapon in weapons ?? new Dictionary<string, int>())
                if (weapon.Value > 0)
                    flight.Weapons[weapon.Key] = weapon.Value;
            Land(flight, fieldId);
        }

        // (0.24.3: detachments are kept, named plainly after their squadron, not a same-named copy) Where a flight of `origin`
        // lands at a field that is not its squadron's: the parent's own squadron when the field is the parent's (a detachment coming
        // home rejoins it), else the parent's detachment at that field, named "<squadron> det." (a new one if it has none).
        public Squadron DetachmentAt(Squadron origin, string fieldId)
        {
            Squadron parent = origin.ParentId != 0 ? _state.Squadron(origin.ParentId) : null;
            if (parent != null && parent.BaseId == fieldId && parent.SideId == origin.SideId)
                return parent;
            // (A detachment whose parent is gone is a squadron of its own, its detachments named after it.)
            Squadron root = parent ?? origin;
            return _state.Squadrons.FirstOrDefault(s => s.BaseId == fieldId && s.SideId == origin.SideId && s.ParentId == root.Id)
                   ?? NewDetachment(root, fieldId);
        }

        // (0.24.3) A squadron folded into another (Land: a whole squadron moved to its detachment, or a detachment emptied): its aircraft,
        // and everything that names it (flights, flights arming, reliefs, orders, its own detachments), go to `into`; it is gone.
        private void Fold(Squadron from, Squadron into)
        {
            // (0.25, Batch 10) And its record in the campaign's log goes into the other's. ((Rework Q2.2) The squadron rule's
            // fold, shared: the aircraft keep their flags, the AI's air tasks and salvoes follow too.)
            SquadronRule.Fold(_state, from, into);
        }

        private Squadron NewDetachment(Squadron parent, string fieldId)
        {
            // (Unique at the field: "X det.", then "X det. 2".)
            string stem = DetachmentStem(parent.Name), name = stem + " det.";
            for (int n = 2; _state.Squadrons.Any(s => s.BaseId == fieldId && s.Name == name); n++)
                name = $"{stem} det. {n}";
            var squadron = new Squadron { Id = _state.NextId(), Name = name, SideId = parent.SideId, BaseId = fieldId, ParentId = parent.Id,
                AirliftHeld = parent.AirliftHeld, AirliftOf = parent.AirliftOf, Nation = parent.Nation,
                // ((1.0.3, A6) A carrier wing ashore's detachment is her wing's too (CarrierWings.AloftOf counts it, it flies
                // back aboard: WeatherEffects.Rejoin), not orphaned when the wing ashore empties; aircraft off her deck kept apart, theirs (Career.Away).)
                DetachedFromHullId = parent.DetachedFromHullId, LeftHullId = parent.LeftHullId };
            _state.Squadrons.Add(squadron);
            return squadron;
        }

        // A squadron's name without a detachment's tail ("Tomcats det. 2" -> "Tomcats"), so that a detachment of a detachment whose parent
        // is gone is not "Tomcats det. det.".
        private static string DetachmentStem(string name)
        {
            int at = name.LastIndexOf(" det.", StringComparison.Ordinal);
            return at > 0 && (at + 5 == name.Length || int.TryParse(name.Substring(at + 5), out _)) ? name.Substring(0, at) : name;
        }

        // (0.23: jets lost after a battle they had left "not lost" were told only by a Notice the player could miss) An alert.
        private void Lose(Flight flight, string reason)
        {
            // (0.25, Batch 10) In the loss log: "Ran out of fuel", "No carrier to return to".
            string happened = reason.StartsWith("has ") ? reason.Substring(4) : reason;
            CampaignLogs.AircraftLost(_state, _catalog, flight, flight.Airframes.Count, char.ToUpperInvariant(happened[0]) + happened.Substring(1));
            if (_state.Squadron(flight.SquadronId) is Squadron squadron)
            {
                foreach (Airframe a in flight.Airframes)
                    squadron.Airframes.Remove(a);
                Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(flight.UnitIni), flight.Airframes.Count, squadron.BaseId);
            }
            _state.Flights.Remove(flight);
            _state.Tell(flight.SideId, $"{flight.Name} {reason} and was lost.", MessageKind.Air, MessageLevel.Alert, flight.Position);
        }
    }
}
