using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G10: effects of the same kind don't stack) The one place that says what weakens a side's divisions on a front from outside the
    // land war: a multiplier on their attack and defence, per front or per cells, with an end time. What runs is saved (FrontState.Effects). The land fight reads it through
    // LandBattle.SupplyFactor alone (so AttackOn, DefenceAt and Power), from a table made once an hour (Refill, at the head of the hour's step); with nothing running there is no table and
    // the fight's only cost is one null test. Air support (Sim/FrontSupports) comes in by OverFront, a row per squadron or carrier and type (its last arrival); a blockade's coast (Admiralty) by OnCells.
    // Rules of the table, per side and cell: of each kind the lowest factor counts (no stacking), but for aircraft over a front, which add up to AirFull; different kinds multiply.
    // The supply itself, the rail and recovery are not touched: an effect is strength in the fight only.
    internal sealed class FrontEffects
    {
        // A blockaded coast; aircraft over the front (Sim/FrontSupports).
        public const string Coast = "coast", Air = "air";

        // (Air: this many aircraft on a front take AirMost off the enemy's attack and defence there, fewer pro rata, more nothing.)
        public const int AirFull = 8;
        public const double AirMost = 0.3;

        // What multiplies the enemy's strength with `aircraft` over the front.
        public static double AirFactor(int aircraft) => 1 - AirShare(aircraft);

        // The share `aircraft` take off it (8: 0.3; 4: 0.15).
        public static double AirShare(int aircraft) => AirMost * Math.Max(0, Math.Min(AirFull, aircraft)) / AirFull;

        // What half supply does to a division's strength: LandBattle.SupplyFactor at a supply of 0.5.
        public const double HalfSupply = LandBattle.SupplyFloor + (1 - LandBattle.SupplyFloor) * 0.5;

        private readonly CampaignState _state;
        private readonly LandFronts _f;
        // By side index and cell index; null while nothing runs. Made once, filled at most hourly.
        private double[][] _table;
        private bool _any;
        // (Refill's working: per cell, the lowest factor of the kind being laid down and the round it was written in.)
        private double[] _least;
        private int[] _round;
        private int _rounds;
        private readonly List<int> _touched = new List<int>();

        public FrontEffects(CampaignState state, LandFronts fronts)
        {
            _state = state;
            _f = fronts;
        }

        // Something is weakened this hour: LandBattle.SupplyFactor asks this first.
        public bool Any => _any;

        // What multiplies `side`'s attack and defence on the cell. Only while Any.
        public double FactorOn(int side, int cell) => _table[side][cell];

        // Puts `kind` on these cells of `sideId`'s (their front in `frontId`) until `until`. `key` says which one of its kind this is: the same key again is renewed, to the later end.
        public void OnCells(string kind, string key, string sideId, string frontId, IEnumerable<LandCell> cells, double factor, DateTime until) =>
            Put(kind, key, sideId, frontId, cells.Select(c => c.Id).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList(), factor, until);

        // The same on every cell of a front.
        public void OnFront(string kind, string key, string sideId, string frontId, double factor, DateTime until) => Put(kind, key, sideId, frontId, null, factor, until);

        // (`aircraft` have reached the front in one sortie, `key` what flew (AirKey): until `until` they count against `sideId` there, adding up with the other squadrons' (Refill), the next
        // arrival of the same aircraft taking the place of this one.)
        public void OverFront(string key, string sideId, string frontId, int aircraft, DateTime until)
        {
            Put(Air, key, sideId, frontId, null, AirFactor(aircraft), until);
            _state.Fronts.Effects.Last().Aircraft = aircraft;
        }

        // ((Squadrons add up to 8 and don't stack beyond that.) The key of aircraft over a front: what flies, a squadron or a carrier and the type, never the assignment, so that the same
        // aircraft recalled and put back on the front replace their last arrival and don't count twice.)
        public static string AirKey(string frontId, int squadronId, int carrierHullId, string type) =>
            carrierHullId != 0 ? $"{frontId}:hull{carrierHullId}:{type}" : $"{frontId}:{SquadronStem(squadronId)}{type}";

        private static string SquadronStem(int squadronId) => $"squadron{squadronId}:";

        // A squadron's aircraft (of `type`; null: any) folded into another: their last arrivals go with them (SquadronRule.Repoint), so that their next one replaces them.
        public static void Repoint(CampaignState state, int fromId, int intoId, string type)
        {
            if (state.Fronts == null)
                return;
            foreach (FrontEffect e in state.Fronts.Effects)
            {
                string stem = $"{e.FrontId}:{SquadronStem(fromId)}";
                if (e.Kind != Air || e.Key == null || !e.Key.StartsWith(stem, StringComparison.Ordinal))
                    continue;
                string flew = e.Key.Substring(stem.Length);
                if (type == null || flew == type)
                    e.Key = AirKey(e.FrontId, intoId, 0, flew);
            }
        }

        // How many aircraft count over the front against `sideId` now (more than AirFull if more flew).
        public int AircraftOver(string sideId, string frontId)
        {
            int aircraft = 0;
            foreach (FrontEffect e in _state.Fronts.Effects)
                if (e.Kind == Air && e.SideId == sideId && e.FrontId == frontId && e.Until > _state.Now)
                    aircraft += e.Aircraft;
            return aircraft;
        }

        private void Put(string kind, string key, string sideId, string frontId, List<string> cells, double factor, DateTime until)
        {
            List<FrontEffect> effects = _state.Fronts.Effects;
            FrontEffect same = effects.FirstOrDefault(e => e.Kind == kind && e.Key == key && e.SideId == sideId);
            if (same != null)
            {
                if (same.Until > until)
                    until = same.Until;
                effects.Remove(same);
            }
            effects.Add(new FrontEffect { Kind = kind, Key = key, SideId = sideId, FrontId = frontId, Cells = cells, Factor = factor, Until = until });
        }

        // One of this kind and key is running against `sideId`.
        public bool Running(string kind, string key, string sideId)
        {
            foreach (FrontEffect e in _state.Fronts.Effects)
                if (e.Kind == kind && e.Key == key && e.SideId == sideId && e.Until > _state.Now)
                    return true;
            return false;
        }

        // At the head of the land war's hour: effects over forgotten, the table laid out afresh; nothing running, no table.
        public void Refill(DateTime hour)
        {
            List<FrontEffect> effects = _state.Fronts.Effects;
            _any = false;
            if (effects.Count == 0)
                return;
            effects.RemoveAll(e => e.Until <= hour);
            if (effects.Count == 0)
                return;
            int cells = _f.Map.Cells.Count;
            if (_table == null)
            {
                _table = _f.Sides.Select(s => new double[cells]).ToArray();
                _least = new double[cells];
                _round = new int[cells];
            }
            foreach (double[] side in _table)
                for (int i = 0; i < cells; i++)
                    side[i] = 1;
            foreach (IGrouping<(string Side, string Kind), FrontEffect> same in effects.GroupBy(e => (e.SideId, e.Kind)))
            {
                int side = _f.SideIndex(same.Key.Side);
                if (side == LandFronts.None)
                    continue;
                _rounds++;
                _touched.Clear();
                // ((Squadrons add up to 8.) Aircraft add up on their front; every other kind takes its lowest factor.)
                if (same.Key.Kind == Air)
                    foreach (IGrouping<string, FrontEffect> over in same.GroupBy(e => e.FrontId))
                    {
                        if (!(_f.Key(over.Key) is LandFronts.FrontKey airFront))
                            continue;
                        int aircraft = over.Sum(e => e.Aircraft);
                        double factor = aircraft > 0 ? AirFactor(aircraft) : over.Min(e => e.Factor);
                        foreach (int i in airFront.Cells)
                            Lay(i, factor);
                    }
                else
                foreach (FrontEffect e in same)
                    if (e.Cells != null)
                    {
                        foreach (string id in e.Cells)
                            if (_f.Map.Cell(id) is LandCell cell)
                                Lay(cell.Index, e.Factor);
                    }
                    else if (_f.Key(e.FrontId) is LandFronts.FrontKey front)
                        foreach (int i in front.Cells)
                            Lay(i, e.Factor);
                foreach (int i in _touched)
                    _table[side][i] *= _least[i];
            }
            _any = true;
        }

        private void Lay(int i, double factor)
        {
            if (_round[i] != _rounds)
            {
                _round[i] = _rounds;
                _least[i] = factor;
                _touched.Add(i);
            }
            else if (factor < _least[i])
                _least[i] = factor;
        }
    }
}
