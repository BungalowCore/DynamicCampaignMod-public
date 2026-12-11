using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Front AI FA2) Offensives with an objective, after HoI4's. Every TransferHours each front and side
    // that attacks there aims at one enemy-held cell worth having (ValueOf: capital, key city, rail hub, airbase, port) within reach of its
    // line, the best by value x 2 / (path cost + 0.5). The hourly Plan only reads the result: of the targets it has the odds on, those nearest
    // the objective come first, so its attacks and its point of attack go that way, where the front's reserve (armour first) masses (the
    // reserve, not HoI4's separate 15 % group). A broad axis rather than one fixed cell: sent at one cell of the way, red's whole mass sat before
    // Korea's strongest point and its opening week stalled (+1 / 0 / 0 cells against +46 / +58 / +58). No objective: the best odds, as before.
    //   - A pushing front aims at any enemy ground, a counter-attacking one only at its side's own lost ground, over that ground only;
    //     a holding one (under half supply) or one with a beachhead still pushing for its port (BeachAim) has none.
    //   - Kept while it's in reach, until taken or given up: ObjectiveGiveUpHours without a new cell toward it, and that one objective is then
    //     skipped by that front and side for ObjectiveSkipHours (3 days each), the front picking its next at once.
    //   - On its own front only, and from the piece of its land its army there stands on: the mass is not drawn off its front nor sent to a pocket.
    internal sealed partial class LandBattle
    {
        public const double ObjectiveReachCost = 7, ObjectiveGiveUpHours = 72, ObjectiveSkipHours = 72;
        public const double PlainsCost = 0.8, HillsCost = 1.2, MountainsCost = 3, DefendedCostFactor = 1.3;

        // (The tests and the log, not saved) Objectives taken and given up so far.
        internal int ObjectivesTaken, ObjectivesGivenUp;

        private double[] _pathCost;

        // (The tests, FA7) A side's objective on a front (its cell id), null with none.
        internal string ObjectiveOf(string frontId, string side) => _f.Standing(frontId).SideOf(side).Objective;

        // (The tests) A side's reserve on a front at its last plan.
        internal List<DivisionState> ReserveDivisionsOf(string frontId, string side) =>
            _plans.TryGetValue((frontId, side), out SectorPlan plan) ? new List<DivisionState>(plan.Reserve) : new List<DivisionState>();

        // ((Rework G10: the enemy reserve on that front, a quarter of its divisions there with armour first) What a strike on a side's reserves on a front hits: its last plan's
        // reserve, or (the plans aren't saved: the first hour after a load) the same quarter chosen from the state: armoured and mechanised first, then those off the
        // line, then the strongest by bands; one division left for the line at least.
        internal List<DivisionState> ReserveToStrike(string frontId, string side)
        {
            List<DivisionState> planned = ReserveDivisionsOf(frontId, side);
            if (planned.Count > 0)
                return planned;
            if (Theatres.Count == 0)
                Prepare();
            Theatre theatre = Theatres.FirstOrDefault(t => t.Key.Id == frontId);
            if (theatre == null)
                return planned;
            List<DivisionState> mine = theatre.Divisions.Where(d => d.SideId == side).ToList();
            bool OffLine(DivisionState d) => _map.Cell(d.CellId) is LandCell cell && !_f.Contact[cell.Index];
            return mine.OrderByDescending(d => Mobile(d) ? 1 : 0).ThenByDescending(d => OffLine(d) ? 1 : 0).ThenByDescending(d => Math.Floor(d.Strength / ReserveBand)).ThenBy(d => d.Id, StringComparer.Ordinal)
                .Take(Math.Min((int)Math.Round(ReserveShare * mine.Count), mine.Count - 1)).ToList();
        }

        // What crossing a cell costs an offensive.
        internal double PathCost(int i)
        {
            LandCell cell = _map.Cells[i];
            double cost = cell.Terrain == FrontTerrain.Mountains ? MountainsCost : cell.Terrain == FrontTerrain.Hills ? HillsCost : PlainsCost;
            return cell.Urban || GarrisonLeft(i) > 0 ? cost * DefendedCostFactor : cost;
        }

        // HoI4's score: an objective's value over the cost of the way there.
        internal static double ObjectiveScore(double value, double cost) => value * 2 / (cost + 0.5);

        // (Front AI FA7, for the intelligence reports' wrong objectives: read only, the hour's kept supply sums left alone so a reload stays the same) What a front's objectives are drawn from: the cells
        // reached from its line over the ground it may go for, as ObjectiveSearch finds them, each with what the way there costs; and whether that ground is only its side's own lost ground (its
        // posture a counter-attack, worked out from what is saved, as LandBattle.Plan does).
        internal bool OwnGroundOnly(LandFronts.FrontKey key, string side) =>
            !(side == (key.Region?.attacker ?? Invader(key)) || _state.Fronts.Front(key.Id)?.Sides.TryGetValue(side, out FrontSideState s) == true && s.Aggression == FrontAggression.Rush);

        internal List<(int Cell, double Cost)> ObjectiveReach(LandFronts.FrontKey key, byte me, List<int> line, bool ownGroundOnly)
        {
            var cost = new Dictionary<int, double>();
            var open = new SortedSet<(double Cost, int Cell)>();
            bool May(int c) => _f.Owner[c] != me && _f.Owner[c] != LandFronts.None && _f.KeyOf[c] == key.Index && (!ownGroundOnly || _f.StartOwner[c] == me);
            void Reach(int c, double total)
            {
                if (total > ObjectiveReachCost + 1e-9)
                    return;
                if (cost.TryGetValue(c, out double had))
                {
                    if (total >= had - 1e-9)
                        return;
                    open.Remove((had, c));
                }
                cost[c] = total;
                open.Add((total, c));
            }
            foreach (int i in line)
                foreach (int n in _f.Next[i])
                    if (May(n))
                        Reach(n, PathCost(n));
            while (open.Count > 0)
            {
                (double total, int c) = open.Min;
                open.Remove(open.Min);
                foreach (int n in _f.Next[c])
                    if (May(n))
                        Reach(n, total + PathCost(n));
            }
            var reached = new List<(int, double)>(cost.Count);
            foreach (KeyValuePair<int, double> c in cost)
                reached.Add((c.Key, c.Value));
            reached.Sort((x, y) => x.Item1.CompareTo(y.Item1));
            return reached;
        }

        // The give-up clock: only getting closer than it has ever been starts it again (pushed back and regaining the same cell doesn't).
        internal static (int Cells, DateTime Since) ObjectiveClock(int left, int cells, DateTime since, DateTime now) => left < cells ? (left, now) : (cells, since);

        private static void DropObjective(FrontSideState standing)
        {
            standing.Objective = null;
            standing.ObjectiveCells = 0;
        }

        // The piece of a side's land there holding the most of its army, -1 with none. (On a tie the one with a division on the lowest cell, not
        // the lowest piece number: those are numbered anew after a load, and a save must go on as the game kept would.)
        internal int ArmyPiece(List<DivisionState> mine)
        {
            var size = new Dictionary<int, (double Size, int First)>();
            foreach (DivisionState d in mine)
                if (CellOf(d) is LandCell at && _f.Comp[at.Index] >= 0 && !InTransit(d))
                {
                    size.TryGetValue(_f.Comp[at.Index], out var has);
                    size[_f.Comp[at.Index]] = (has.Size + Size(d), has.Size > 0 ? Math.Min(has.First, at.Index) : at.Index);
                }
            int best = -1;
            (double Size, int First) most = default;
            foreach (KeyValuePair<int, (double Size, int First)> piece in size)
                if (best < 0 || piece.Value.Size > most.Size + 1e-9 || Math.Abs(piece.Value.Size - most.Size) <= 1e-9 && piece.Value.First < most.First)
                {
                    best = piece.Key;
                    most = piece.Value;
                }
            return best;
        }

        // The cheapest ways from a side's line over the ground it may go for, up to the reach: each cell reached in _pathCost, its cells from
        // the line in _depth; returns those reached.
        private List<int> ObjectiveSearch(Theatre t, byte me, int piece, bool ownGroundOnly)
        {
            _pathCost ??= new double[_n];
            _stamp++;
            var reached = new List<int>();
            var open = new SortedSet<(double Cost, int Cell)>();
            bool May(int c) => _f.Owner[c] != me && _f.Owner[c] != LandFronts.None && _f.KeyOf[c] == t.Key.Index && (!ownGroundOnly || _f.StartOwner[c] == me);
            void Reach(int c, double cost, int depth)
            {
                if (cost > ObjectiveReachCost + 1e-9)
                    return;
                if (_seen[c] == _stamp)
                {
                    if (cost >= _pathCost[c] - 1e-9 || !open.Remove((_pathCost[c], c)))
                        return;
                }
                else
                {
                    _seen[c] = _stamp;
                    reached.Add(c);
                }
                _pathCost[c] = cost;
                _depth[c] = depth;
                open.Add((cost, c));
            }
            foreach (int i in t.Cells)
                if (_f.Owner[i] == me && _f.Comp[i] == piece && _f.Contact[i])
                    foreach (int n in _f.Next[i])
                        if (May(n))
                            Reach(n, PathCost(n), 1);
            while (open.Count > 0)
            {
                (double cost, int c) = open.Min;
                open.Remove(open.Min);
                foreach (int n in _f.Next[c])
                    if (May(n))
                        Reach(n, cost + PathCost(n), _depth[c] + 1);
            }
            reached.Sort();
            return reached;
        }

        // Every TransferHours: a front and side's objective kept, taken, given up or picked (see the class comment above).
        private void PickObjective(Theatre t, string side, FrontPosture posture, FrontSideState standing, List<DivisionState> mine)
        {
            if (standing.SkippedObjectives.Count > 0)
                foreach (string id in new List<string>(standing.SkippedObjectives.Keys))
                    if (standing.SkippedObjectives[id] <= _hour)
                        standing.SkippedObjectives.Remove(id);
            byte me = (byte)_f.SideIndex(side);
            int piece = posture == FrontPosture.Hold || BeachAim(t, side) >= 0 ? -1 : ArmyPiece(mine);
            if (piece < 0)
            {
                DropObjective(standing);
                return;
            }
            if (standing.Objective != null && (_map.Cell(standing.Objective) is not LandCell aimed || _f.Owner[aimed.Index] == me))
            {
                if (_map.Cell(standing.Objective) != null)
                    ObjectivesTaken++;
                DropObjective(standing);
            }
            List<int> reached = ObjectiveSearch(t, me, piece, posture == FrontPosture.Counter);
            if (standing.Objective != null)
            {
                int cell = _map.Cell(standing.Objective).Index;
                if (_seen[cell] != _stamp)
                    DropObjective(standing);
                else
                {
                    (standing.ObjectiveCells, standing.ObjectiveSince) = ObjectiveClock(_depth[cell], standing.ObjectiveCells, standing.ObjectiveSince, _hour);
                    if ((_hour - standing.ObjectiveSince).TotalHours < ObjectiveGiveUpHours)
                        return;
                    standing.SkippedObjectives[standing.Objective] = _hour.AddHours(ObjectiveSkipHours);
                    ObjectivesGivenUp++;
                    DropObjective(standing);
                }
            }
            int best = -1;
            double bestScore = 0;
            foreach (int c in reached)
            {
                if (standing.SkippedObjectives.ContainsKey(_map.Cells[c].Id))
                    continue;
                double value = ValueOf(c);
                if (value <= 0)
                    continue;
                double score = ObjectiveScore(value, _pathCost[c]);
                if (score > bestScore + 1e-9)
                {
                    best = c;
                    bestScore = score;
                }
            }
            if (best < 0)
                return;
            standing.Objective = _map.Cells[best].Id;
            standing.ObjectiveSince = _hour;
            standing.ObjectiveCells = _depth[best];
        }
    }
}
