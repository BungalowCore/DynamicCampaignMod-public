using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Front AI FA4) Pincers: a front that sees the enemy's ground bulging into its line cuts the bulge
    // off at the neck, with two arms. Every TransferHours each front and side looks along its line for a bulge: PincerMinCells or more line
    // cells whose way round is at least PincerMinRatio x the straight neck across. Its CORRIDOR is the cheapest way over the enemy's ground
    // from one end of that stretch to the other, of PincerMaxCorridor cells at most (measured: over 12 month-long runs wider necks
    // closed 4 times in 40, half the divisions inside walking out; those of 6 cells or fewer 6 in 15); the bulge counts only if taking the
    // corridor really would part enemy divisions inside from the rest of his land (a flood from the stretch's inner cells that stays on this
    // front and leaves something outside). A port or a land source inside doesn't rule it out (closing it still shortens the line and
    // isolates them, though they keep their supply).
    // The hourly Plan only reads the result: of the targets it has the odds on those nearest either end of what's left of the corridor come
    // first, and the free reserve splits in two, half to a point of attack at each end (Deploy's second point). A pincer comes before the FA2
    // objective, which waits with its clock stopped; a beachhead still pushing for its port comes before both.
    //   - A pushing front on any enemy ground, a counter-attacking one over its side's own lost ground only, a holding one never.
    //   - Needs PincerMinReserve free divisions of the reserve to start, two per arm; once started it's kept till closed or given up.
    //   - Given up after PincerGiveUpHours with neither arm gaining a new cell of the corridor (2 days); that bulge is then skipped for
    //     PincerSkipHours by that front and side (known by its corridor's middle, as a bulge's ends shift with the line).
    internal sealed partial class LandBattle
    {
        public const int PincerMinCells = 8, PincerMaxCorridor = 6, PincerCandidates = 4, PincerOutsideHops = 3;
        public const double PincerMinRatio = 2, PincerMinReserve = 4, PincerGiveUpHours = 48, PincerSkipHours = 72, PincerSameBulgeNm = 50, PincerArmNm = 40;
        // (Only what bounds the search: a corridor of the most cells allowed, over the dearest ground there is.)
        private const double PincerSearchCost = PincerMaxCorridor * MountainsCost * DefendedCostFactor;

        // Whether a reserve of that many free divisions may split into two arms.
        internal static bool EnoughForTwoArms(double free) => free >= PincerMinReserve - 1e-9;

        // Whether a corridor of that many cells may be tried.
        internal static bool CorridorShortEnough(int cells) => cells <= PincerMaxCorridor;

        // Whether two cells' pieces of land are apart (piece numbers are dealt anew after a load: only ever compared for sameness).
        internal static bool Parted(int piece, int other) => piece != other;

        // (The tests) The last hour's targets of a side on a front, in the order it took them; which arm (0, 1) each of its reserve was sent to, and where.
        private readonly Dictionary<(string, string), List<(LandCell Target, double Odds)>> _targets = new Dictionary<(string, string), List<(LandCell Target, double Odds)>>();
        private readonly Dictionary<(string, string), List<(int Arm, string Cell, string Division)>> _gathered = new Dictionary<(string, string), List<(int Arm, string Cell, string Division)>>();
        internal List<(LandCell Target, double Odds)> TargetsOf(string frontId, string side) => _targets.TryGetValue((frontId, side), out var list) ? list : new List<(LandCell Target, double Odds)>();
        internal List<(int Arm, string Cell, string Division)> GatheredOf(string frontId, string side) => _gathered.TryGetValue((frontId, side), out var list) ? list : new List<(int Arm, string Cell, string Division)>();

        // (The tests and the log, not saved) Pincers closed and given up so far.
        internal int PincersClosed, PincersGivenUp;
        internal readonly Dictionary<(string Front, string Side), double> LastFreeReserve = new Dictionary<(string Front, string Side), double>();

        // (Not saved: worked out each hour) A side's second point of attack on a front, its other arm's.
        private readonly Dictionary<(string, string), string> _secondPoints = new Dictionary<(string, string), string>();

        // (The tests, FA7) A side's corridor on a front (its cells' ids, arm to arm), null with no pincer; its other arm's point of attack.
        internal List<string> PincerOf(string frontId, string side) => _f.Standing(frontId).SideOf(side).Pincer;
        internal string SecondPointOf(string frontId, string side) => _secondPoints.TryGetValue((frontId, side), out string id) ? id : null;

        private static void DropPincer(FrontSideState standing)
        {
            standing.Pincer = null;
            standing.PincerCells = 0;
            standing.PincerInside = null;
            standing.PincerOutside = null;
            standing.PincerArms.Clear();
        }

        // Whether its posture still allows a side's pincer: never holding; counter-attacking, only with all that's left of it on its own lost ground.
        private bool PincerAllowed(FrontPosture posture, FrontSideState standing, byte me)
        {
            if (posture == FrontPosture.Hold)
                return false;
            if (posture == FrontPosture.Push)
                return true;
            foreach (string id in standing.Pincer)
                if (_map.Cell(id) is LandCell cell && _f.Owner[cell.Index] != me && _f.StartOwner[cell.Index] != me)
                    return false;
            return true;
        }

        // The enemy-held cells at each end of what's left of the corridor, the arms' next cells: nulls with none left.
        private (LandCell A, LandCell B) PincerHeads(FrontSideState standing, byte me)
        {
            LandCell a = null, b = null;
            if (standing.Pincer == null)
                return (null, null);
            for (int k = 0; k < standing.Pincer.Count && a == null; k++)
                if (_map.Cell(standing.Pincer[k]) is LandCell cell && _f.Owner[cell.Index] != me)
                    a = cell;
            for (int k = standing.Pincer.Count - 1; k >= 0 && b == null; k--)
                if (_map.Cell(standing.Pincer[k]) is LandCell cell && _f.Owner[cell.Index] != me)
                    b = cell;
            return (a, b);
        }

        // How much of a side's reserve there could set out now.
        private double FreeReserve(Theatre t, string side, List<DivisionState> mine)
        {
            if (!_plans.TryGetValue((t.Key.Id, side), out SectorPlan plan))
                return 0;
            double free = 0;
            foreach (DivisionState d in mine)
                if (plan.Reserve.Contains(d) && d.MarchTo == null && d.Attacking == null && SupplyOf(d) > 0 && CellOf(d) is LandCell at && InTheatre(at.Index, t))
                    free += Size(d);
            return free;
        }

        // The cheapest way over the enemy's ground from next to line cell `from` to next to line cell `to`, null if none within reach.
        private List<int> Corridor(Theatre t, byte me, bool ownGroundOnly, int from, int to)
        {
            _pathCost ??= new double[_n];
            _stamp++;
            var open = new SortedSet<(double Cost, int Cell)>();
            bool May(int c) => _f.Owner[c] != me && _f.Owner[c] != LandFronts.None && _f.KeyOf[c] == t.Key.Index && (!ownGroundOnly || _f.StartOwner[c] == me);
            void Reach(int c, double cost, int parent)
            {
                if (cost > PincerSearchCost + 1e-9)
                    return;
                if (_seen[c] == _stamp)
                {
                    if (cost >= _pathCost[c] - 1e-9 || !open.Remove((_pathCost[c], c)))
                        return;
                }
                else
                    _seen[c] = _stamp;
                _pathCost[c] = cost;
                _parent[c] = parent;
                open.Add((cost, c));
            }
            foreach (int n in _f.Next[from])
                if (May(n))
                    Reach(n, PathCost(n), -1);
            var goal = new HashSet<int>(_f.Next[to]);
            while (open.Count > 0)
            {
                (double cost, int c) = open.Min;
                open.Remove(open.Min);
                if (goal.Contains(c))
                {
                    var path = new List<int>();
                    for (int at = c; at >= 0; at = _parent[at])
                        path.Add(at);
                    path.Reverse();
                    return path;
                }
                foreach (int n in _f.Next[c])
                    if (May(n))
                        Reach(n, cost + PathCost(n), c);
            }
            return null;
        }

        // What the corridor would cut off on the bulge's side, given its line cells between the ends: the cells parted from the rest of the
        // enemy's land (null if the flood gets off this front or nothing is left outside), a cell outside it, the enemy divisions inside.
        internal (List<int> Inside, int Outside, double Divisions) CutBy(Theatre t, string side, byte me, List<int> path, List<int> stretch, int a, int b)
        {
            _stamp++;
            foreach (int c in path)
                _seen[c] = _stamp;
            bool Enemy(int c) => _f.Owner[c] != me && _f.Owner[c] != LandFronts.None;
            var inside = new List<int>();
            // ((From the middle third of the stretch only: its end cells touch ground on the corridor's far side too.)
            for (int k = a + (b - a) / 3; k <= b - (b - a) / 3; k++)
                foreach (int n in _f.Next[stretch[k]])
                    if (Enemy(n) && _seen[n] != _stamp)
                    {
                        _seen[n] = _stamp;
                        inside.Add(n);
                    }
            for (int k = 0; k < inside.Count; k++)
            {
                if (!InTheatre(inside[k], t) || _f.KeyOf[inside[k]] != t.Key.Index)
                    return (null, -1, 0);
                foreach (int n in _f.Next[inside[k]])
                    if (Enemy(n) && _seen[n] != _stamp)
                    {
                        _seen[n] = _stamp;
                        inside.Add(n);
                    }
            }
            if (inside.Count == 0)
                return (null, -1, 0);
            int outside = -1;
            foreach (int c in path)
                foreach (int n in _f.Next[c])
                    if (Enemy(n) && _seen[n] != _stamp && (outside < 0 || n < outside))
                        outside = n;
            if (outside < 0)
                return (null, -1, 0);
            // ((FA4) What's inside must still be joined to the rest of his land: a pocket already cut off has no neck to cut.)
            int main = _f.Comp[outside];
            inside.RemoveAll(c => Parted(_f.Comp[c], main));
            if (inside.Count == 0)
                return (null, -1, 0);
            // ((The anchors kept to tell when it's closed: as far from the fighting as there is, a few cells behind the corridor, so they don't fall first.)
            var beyond = new List<int> { outside };
            _seen[outside] = _stamp;
            for (int ring = 0, from = 0; ring < PincerOutsideHops; ring++)
            {
                int to = beyond.Count;
                for (; from < to; from++)
                    foreach (int n in _f.Next[beyond[from]])
                        if (Enemy(n) && _seen[n] != _stamp)
                        {
                            _seen[n] = _stamp;
                            beyond.Add(n);
                        }
            }
            outside = beyond[beyond.Count - 1];
            double divisions = 0;
            foreach (int c in inside)
                if (_at[c] != null)
                    foreach (DivisionState d in _at[c])
                        if (d.SideId != side)
                            divisions += Size(d);
            return (inside, outside, divisions);
        }

        // Whether a stretch curves round the enemy's ground and not away from it: the enemy's cells next to its middle cell lie on the neck's side
        // of it. (Half of what bulges enough is the line's own bulge into the enemy: nothing to cut off.)
        private bool RoundTheEnemy(List<int> stretch, int a, int b, byte me)
        {
            GeoPoint from = _map.Cells[stretch[a]].Centre, to = _map.Cells[stretch[b]].Centre, middle = _map.Cells[stretch[(a + b) / 2]].Centre;
            double scale = Math.Cos(middle.Lat * Math.PI / 180);
            static double East(double degrees) => degrees > 180 ? degrees - 360 : degrees < -180 ? degrees + 360 : degrees;
            double neckEast = (East(from.Lon - middle.Lon) + East(to.Lon - middle.Lon)) / 2 * scale, neckNorth = (from.Lat + to.Lat) / 2 - middle.Lat;
            double enemyEast = 0, enemyNorth = 0;
            foreach (int n in _f.Next[stretch[(a + b) / 2]])
                if (_f.Owner[n] != me && _f.Owner[n] != LandFronts.None)
                {
                    enemyEast += East(_map.Cells[n].Centre.Lon - middle.Lon) * scale;
                    enemyNorth += _map.Cells[n].Centre.Lat - middle.Lat;
                }
            return enemyEast * neckEast + enemyNorth * neckNorth > 0;
        }

        // How far along a stretch each of its cells is from its first, walking cell to cell over the line ((FA4) the stretch's order
        // alone zigzags on a thick line: bulges at 1.2 x read as 2.4 x).
        internal double[] WalkAlong(List<int> stretch)
        {
            int n = stretch.Count;
            var at = new Dictionary<int, int>(n);
            var along = new double[n];
            for (int i = 0; i < n; i++)
            {
                at[stretch[i]] = i;
                along[i] = double.MaxValue;
            }
            along[0] = 0;
            var open = new SortedSet<(double Way, int Place)> { (0, 0) };
            while (open.Count > 0)
            {
                (double way, int place) = open.Min;
                open.Remove(open.Min);
                foreach (int next in _f.Next[stretch[place]])
                    if (at.TryGetValue(next, out int p))
                    {
                        double further = way + GeoPoint.DistanceNm(_map.Cells[stretch[place]].Centre, _map.Cells[next].Centre);
                        if (further < along[p] - 1e-9)
                        {
                            open.Remove((along[p], p));
                            along[p] = further;
                            open.Add((further, p));
                        }
                    }
            }
            return along;
        }

        // The stretches of a line that bulge enough round the enemy's ground, the most bulging first, none sharing a cell.
        internal List<(int A, int B)> Bulges(List<int> stretch, byte me) => Bulges(stretch, me, PincerMinCells, PincerMinRatio);

        // (Front AI FA7) The same, looser ((the intelligence reports' wrong pincers, Intel/IntelReports.LandPlans) anywhere the line visibly wraps the enemy's ground: read only).
        internal List<(int A, int B)> Bulges(List<int> stretch, byte me, int minCells, double minRatio, double maxNeckNm = double.MaxValue, bool overlapping = false)
        {
            if (stretch.Count < minCells)
                return new List<(int A, int B)>();
            return BulgingWindows(WalkAlong(stretch), (a, b) => GeoPoint.DistanceNm(_map.Cells[stretch[a]].Centre, _map.Cells[stretch[b]].Centre), (a, b) => RoundTheEnemy(stretch, a, b, me), minCells, minRatio, maxNeckNm, overlapping);
        }

        // (`along`: how far each place of a line is along it; `neck`: straight across between two places; `round`: whether that window goes round the
        // enemy's ground) The windows of PincerMinCells or more places whose way round is at least PincerMinRatio x the neck: for each start its best
        // by that ratio, then the best first, none sharing a place.
        // ((Front AI FA7) `overlapping`: every start's best, the best one not taking the others' places: a bulge beside a bigger one is still a bulge.)
        internal static List<(int A, int B)> BulgingWindows(double[] along, Func<int, int, double> neck, Func<int, int, bool> round, int minCells = PincerMinCells, double minRatio = PincerMinRatio, double maxNeckNm = double.MaxValue,
                                                            bool overlapping = false)
        {
            var found = new List<(int A, int B)>();
            int n = along.Length;
            var best = new List<(double Ratio, int A, int B)>();
            for (int a = 0; a + minCells - 1 < n; a++)
            {
                double most = -1;
                int end = -1;
                for (int b = a + minCells - 1; b < n; b++)
                {
                    double way = Math.Abs(along[b] - along[a]), across = neck(a, b);
                    // ((By the ratio: the most in absolute terms reaches past the shoulders, to a neck far wider than the bulge's own.)
                    if (across > 0 && across <= maxNeckNm && way >= minRatio * across - 1e-9 && way / across > most + 1e-9 && round(a, b))
                    {
                        most = way / across;
                        end = b;
                    }
                }
                if (end >= 0)
                    best.Add((most, a, end));
            }
            best.Sort((x, y) => y.Ratio.CompareTo(x.Ratio) is int c && c != 0 ? c : x.A.CompareTo(y.A));
            if (overlapping)
            {
                foreach (var (_, a, b) in best)
                    found.Add((a, b));
                return found;
            }
            var used = new bool[n];
            foreach (var (_, a, b) in best)
            {
                bool free = true;
                for (int k = a; k <= b && free; k++)
                    free = !used[k];
                if (!free)
                    continue;
                for (int k = a; k <= b; k++)
                    used[k] = true;
                found.Add((a, b));
            }
            return found;
        }

        // The best bulge on a side's line there not skipped: the most enemy divisions cut off, then the cheapest neck, then the lowest cell.
        private (List<int> Path, int Inside, int Outside) FindBulge(Theatre t, string side, byte me, int piece, bool ownGroundOnly, FrontSideState standing)
        {
            var line = new List<int>();
            foreach (int i in t.Cells)
                if (_f.Owner[i] == me && _f.Comp[i] == piece && _f.Contact[i] && _f.KeyOf[i] == t.Key.Index)
                    line.Add(i);
            (List<int> Path, int Inside, int Outside) chosen = (null, -1, -1);
            if (line.Count < PincerMinCells)
                return chosen;
            double mostDivisions = 0, cheapest = 0;
            int looked = 0;
            foreach (List<int> stretch in FrontSectors.Stretches(line, i => _f.Next[i]))
                foreach (var (a, b) in Bulges(stretch, me))
                {
                    if (looked >= PincerCandidates)
                        return chosen;
                    looked++;
                    List<int> path = Corridor(t, me, ownGroundOnly, stretch[a], stretch[b]);
                    if (path == null || !CorridorShortEnough(path.Count))
                        continue;
                    double cost = 0;
                    foreach (int c in path)
                        cost += PathCost(c);
                    GeoPoint middle = _map.Cells[path[path.Count / 2]].Centre;
                    bool skipped = false;
                    foreach (string id in standing.SkippedPincers.Keys)
                        skipped |= _map.Cell(id) is LandCell old && GeoPoint.DistanceNm(old.Centre, middle) <= PincerSameBulgeNm;
                    if (skipped)
                        continue;
                    var (inside, outside, divisions) = CutBy(t, side, me, path, stretch, a, b);
                    if (inside == null || divisions <= 0)
                        continue;
                    if (chosen.Path == null || divisions > mostDivisions + 1e-9 || Math.Abs(divisions - mostDivisions) <= 1e-9 && cost < cheapest - 1e-9)
                    {
                        chosen = (path, inside[inside.Count - 1], outside);
                        mostDivisions = divisions;
                        cheapest = cost;
                    }
                }
            return chosen;
        }

        // Every TransferHours: a front and side's pincer kept, closed, given up or started (see the class comment above).
        private void UpdatePincer(Theatre t, string side, FrontPosture posture, FrontSideState standing, List<DivisionState> mine)
        {
            if (standing.SkippedPincers.Count > 0)
                foreach (string id in new List<string>(standing.SkippedPincers.Keys))
                    if (standing.SkippedPincers[id] <= _hour)
                        standing.SkippedPincers.Remove(id);
            byte me = (byte)_f.SideIndex(side);
            int piece = posture == FrontPosture.Hold || BeachAim(t, side) >= 0 ? -1 : ArmyPiece(mine);
            if (piece < 0)
            {
                DropPincer(standing);
                return;
            }
            // (A corridor taken whole is closed, whatever has become of the two anchors.)
            if (standing.Pincer != null && standing.Pincer.TrueForAll(id => _map.Cell(id) is LandCell gained && _f.Owner[gained.Index] == me))
            {
                PincersClosed++;
                DropPincer(standing);
            }
            if (standing.Pincer != null)
            {
                if (_map.Cell(standing.PincerInside) is not LandCell inner || _map.Cell(standing.PincerOutside) is not LandCell outer || _f.Owner[inner.Index] == me || _f.Owner[outer.Index] == me)
                    DropPincer(standing);
                else if (Parted(_f.Comp[inner.Index], _f.Comp[outer.Index]))
                {
                    PincersClosed++;
                    DropPincer(standing);
                }
                else
                {
                    int left = 0;
                    foreach (string id in standing.Pincer)
                        if (_map.Cell(id) is LandCell cell && _f.Owner[cell.Index] != me)
                            left++;
                    (standing.PincerCells, standing.PincerSince) = ObjectiveClock(left, standing.PincerCells, standing.PincerSince, _hour);
                    if ((_hour - standing.PincerSince).TotalHours < PincerGiveUpHours)
                        return;
                    standing.SkippedPincers[standing.Pincer[standing.Pincer.Count / 2]] = _hour.AddHours(PincerSkipHours);
                    PincersGivenUp++;
                    DropPincer(standing);
                }
            }
            double free = FreeReserve(t, side, mine);
            LastFreeReserve[(t.Key.Id, side)] = free;
            if (!EnoughForTwoArms(free))
                return;
            var (path, inside, outside) = FindBulge(t, side, me, piece, posture == FrontPosture.Counter, standing);
            if (path == null)
                return;
            standing.Pincer = new List<string>(path.Count);
            foreach (int c in path)
                standing.Pincer.Add(_map.Cells[c].Id);
            standing.PincerCells = path.Count;
            standing.PincerSince = _hour;
            standing.PincerInside = _map.Cells[inside].Id;
            standing.PincerOutside = _map.Cells[outside].Id;
        }
    }
}
