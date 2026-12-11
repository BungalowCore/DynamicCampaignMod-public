using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.State
{
    // What must always hold of a campaign's state (0.22, after the "stocks drain" reports: each rule was kept by every caller
    // on its own, and nothing looked whether it was): stocks and fuel never below nothing, every ship in exactly one task
    // force and every airframe in exactly one squadron, no task force without ships, flights and pending flights of a
    // squadron that exists, every base of the campaign held by someone, ports and destinations that are bases. Checked by the
    // tests after long simulations, and by the game after a simulation step that failed (CampaignDriver logs what it finds).
    internal static class StateInvariants
    {
        // A float's slip below zero that is still nothing.
        private const double Slack = 1e-6;

        // What is wrong, one line each; none when all is well.
        public static List<string> Check(CampaignState state)
        {
            var problems = new List<string>();
            void Stock(string what, BaseStock stock)
            {
                foreach (var entry in stock.Ammo.Where(e => e.Value < 0))
                    problems.Add($"{what} {stock.BaseId}: {entry.Value} {entry.Key}");
                if (stock.ShipFuelT < -Slack || stock.JetFuelT < -Slack)
                    problems.Add($"{what} {stock.BaseId}: fuel {stock.ShipFuelT:0.###} t, jet fuel {stock.JetFuelT:0.###} t");
            }
            foreach (BaseStock stock in state.Stocks.Values)
                Stock("stock", stock);
            foreach (BaseStock target in state.Targets.Values)
                Stock("target", target);

            var hulls = new Dictionary<Hull, string>();
            var hullIds = new HashSet<int>();
            foreach (TaskForce taskForce in state.TaskForces)
            {
                if (taskForce.Ships.Count == 0)
                    problems.Add($"{taskForce.Name} has no ships");
                if (taskForce.PortId != null && state.Definition.Base(taskForce.PortId) == null)
                    problems.Add($"{taskForce.Name} is in port at {taskForce.PortId}, no base of the campaign");
                if (taskForce.DestinationPortId != null && state.Definition.Base(taskForce.DestinationPortId) == null)
                    problems.Add($"{taskForce.Name} sails for {taskForce.DestinationPortId}, no base of the campaign");
                foreach (Hull ship in taskForce.Ships)
                {
                    if (hulls.TryGetValue(ship, out string other))
                        problems.Add($"{ship.Name} is in {other} and {taskForce.Name}");
                    else
                        hulls[ship] = taskForce.Name;
                    if (!hullIds.Add(ship.Id))
                        problems.Add($"ship id {ship.Id} is used twice ({ship.Name})");
                    if (ship.Fuel < -Slack || ship.Fuel > 1 + Slack || ship.Damage < 0 || ship.Damage > 1)
                        problems.Add($"{ship.Name}: fuel {ship.Fuel:0.###}, damage {ship.Damage:0.###}");
                    foreach (var round in ship.Ammo.Where(a => a.Value < 0))
                        problems.Add($"{ship.Name}: {round.Value} {round.Key} aboard");
                    // (0.22) A carrier's kept wing and a replenishment ship's load never below nothing.
                    if (ship.Wing != null && (ship.Wing.Points < -Slack || ship.Wing.Aircraft.Values.Any(n => n < 0) || ship.Wing.Stores.Values.Any(n => n < 0)))
                        problems.Add($"{ship.Name}: its air wing below nothing");
                    if (ship.Cargo != null)
                        Stock($"{ship.Name}'s load", ship.Cargo);
                }
            }

            var airframes = new Dictionary<Airframe, string>();
            foreach (Squadron squadron in state.Squadrons)
                foreach (Airframe airframe in squadron.Airframes)
                {
                    if (airframes.TryGetValue(airframe, out string other))
                        problems.Add($"airframe {airframe.Id} is in {other} and {squadron.Name}");
                    else
                        airframes[airframe] = squadron.Name;
                }
            var squadrons = new HashSet<int>(state.Squadrons.Select(s => s.Id));
            // (0.24: a carrier's flight has her hull, a sequence of its own, instead of a squadron, and its airframes are in no
            // squadron; she is in a group, or the flight is lost with her.)
            var carriers = new HashSet<int>(state.TaskForces.SelectMany(t => t.Ships).Select(h => h.Id));
            // ((Rework C3) Not a carrier's flight diverted ashore, on its way to the field: its detachment is formed as it lands, its
            // airframes in no squadron until then, Flight.DetachedFromHullId.)
            // ((Decks and fields) Nor one that left a carrier's wing for good (Flight.LeftHullId, SquadronId 0: CarrierAir.LeaveDeck), on its way to
            // a field or a deck: it joins a squadron, or her wing, as it lands.)
            foreach (Flight flight in state.Flights.Where(f => f.CarrierHullId == 0 && f.DetachedFromHullId == 0 && f.LeftHullId == 0 && !squadrons.Contains(f.SquadronId)))
                problems.Add($"{flight.Name} flies for squadron {flight.SquadronId}, which is gone");
            foreach (PendingFlight pending in state.PendingFlights.Where(p => p.CarrierHullId == 0 && !squadrons.Contains(p.SquadronId)))
                problems.Add($"{pending.Callsign} arms for squadron {pending.SquadronId}, which is gone");
            foreach (Flight flight in state.Flights.Where(f => f.CarrierHullId != 0 && !carriers.Contains(f.CarrierHullId)))
                problems.Add($"{flight.Name} flies from carrier {flight.CarrierHullId}, which is gone");
            foreach (PendingFlight pending in state.PendingFlights.Where(p => p.CarrierHullId != 0 && !carriers.Contains(p.CarrierHullId)))
                problems.Add($"{pending.Callsign} arms on carrier {pending.CarrierHullId}, which is gone");
            foreach (Flight flight in state.Flights.Where(f => f.CarrierHullId == 0 && f.DetachedFromHullId == 0 && f.LeftHullId == 0))
                foreach (Airframe airframe in flight.Airframes.Where(a => !airframes.ContainsKey(a)))
                    problems.Add($"{flight.Name}: airframe {airframe.Id} is in no squadron");

            foreach (var b in state.Definition.bases.Where(b => !state.BaseOwner.ContainsKey(b.id)))
                problems.Add($"{b.name} is held by no one");
            return problems;
        }
    }
}
