using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P8, package W2 and W3: enemy fleets wait in port or hold short of a typhoon, enemy
    // carriers keep out of seas that close their decks; a send into a typhoon waits a plan) The game master's commander
    // and the weather (AI/StormRules), for the sides it runs only (never ForPlayer, never a side before its takeover, never the allied AI), on
    // the plan:
    // - a send (the gate, Paced, and every new order with a place at sea, Assign: a chase, a wait or hold point, a box, a station, an escort, a
    //   cover) whose straight leg meets a typhoon before it gets there within the forecast, for a carrier a sea that closes her deck, is not
    //   given: the group stays where it is and is tried again at the next plan (nothing saved; no route is cut). Ways home, regrouping, its
    //   landings (P6: after its force is made nothing moves it) and its campaign.json patrols are never held. Submarines never (submerged);
    // - its groups at sea (StormsAhead, early in the plan) turn for home on the game master's own homeward path (Rhythm.SendHome, away from the
    //   storm) when a typhoon lies within StormRules.TurnHomeHours on their course or over where they are, a carrier when her deck would close
    //   within StormRules.DeckTurnHours; its task dropped (a timed attack's arm so lost falls apart as built: "too few arms").
    // The leg is worked out once per group and place a minute of the game (the gate asks it for several groups at several places).
    internal sealed partial class Commander
    {
        private readonly Dictionary<(int, double, double), string> _stormLegs = new Dictionary<(int, double, double), string>();
        private DateTime _stormLegsAt = DateTime.MinValue;

        // (The long run's and the tests' counts: sends held, groups turned for home.)
        internal int StormSendsHeld { get; private set; }
        internal int StormTurnedHome { get; private set; }

        private bool StormRulesRun(SideAiState ai) =>
            StormRules.Enabled && !ForPlayer && ai != null && ai.TakenOver && Cast.GameMasterSide(_state, ai.SideId) && _orders?.Weather != null;

        private bool CarrierGroup(TaskForce t) => t.Ships.Any(h => CarrierAir.IsCarrier(_catalog, _catalog.Ship(h.UnitIni), h));

        // Why `group` may not be sent to `target` for the weather on its way (null: it may). Its speed its own (the caps further on not folded
        // in, as the order panel's route weather).
        private string StormOnTheWay(TaskForce group, GeoPoint target)
        {
            if (group == null || group.Ships.Count == 0 || Submarines(group))
                return null;
            if (_stormLegsAt != _state.Now)
            {
                _stormLegs.Clear();
                _stormLegsAt = _state.Now;
            }
            var key = (group.Id, target.Lat, target.Lon);
            if (!_stormLegs.TryGetValue(key, out string why))
            {
                double knots = Logistics.SpeedOf(group, _catalog) * Movement.MapFactor(group);
                why = StormRules.Leg(_orders.Weather.Sample, group.Position, target, knots, _state.Now, CarrierGroup(group), out _);
                _stormLegs[key] = why;
                if (why != null)
                    StormSendsHeld++;
            }
            return why;
        }

        // (Assign's check) A new order of a side the game master runs whose place at sea lies past the weather: refused (see the class).
        private bool StormHolds(SideAiState ai, AiTask task)
        {
            if (!StormRulesRun(ai) || task.MoverId == 0 || task is ReturnTask or RegroupTask or InvasionTask or PatrolTask or AirMissionTask)
                return false;
            if (task is StationTask { Homeward: true } || task is InterceptTask { Homeward: true })
                return false;
            GeoPoint? goal = task is LaneTask box ? box.Center : GoalOf(task);
            return goal is GeoPoint at && _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce group && StormOnTheWay(group, at) != null;
        }

        // (W3) Its groups at sea turned for home from the weather ahead (see the class): not one already homeward, its landings (P6), its
        // submarines, nor one whose way home failed lately (SideAiState.HomeFailed, as the held round).
        private void StormsAhead(SideView view, SideAiState ai)
        {
            if (!StormRulesRun(ai))
                return;
            Func<GeoPoint, DateTime, WeatherSample> sample = _orders.Weather.Sample;
            foreach (TaskForce group in Fleet(view).Where(t => t.AtSea && t.Ships.Count > 0 && !Submarines(t)).OrderBy(t => t.Id).ToList())
            {
                AiTask task = ai.TaskOf(group.Id);
                // ((Rework P8, package R1, W3's crossing rule) Never a crossing: held where it is by the rhythm, it never runs for port.)
                if (task is ReturnTask or InvasionTask or CrossingTask || task is StationTask { Homeward: true } || task is InterceptTask { Homeward: true }
                    || ai.HomeFailed.TryGetValue(group.Id, out DateTime failed) && (_state.Now - failed).TotalHours < StationTask.HomeRetryHours)
                    continue;
                if (StormRules.Ahead(sample, group, Movement.MapKnots(group), _state.Now, CarrierGroup(group), out GeoPoint storm) == null)
                    continue;
                Rhythm.SendHome(_state, ai, group, storm);
                _reserved.Add(group.Id);
                StormTurnedHome++;
            }
        }
    }
}
