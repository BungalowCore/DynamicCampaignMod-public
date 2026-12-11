using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Front AI FA6) A pocket fights its way out. Each hour, before the fronts' sectors and plans (which leave those divisions alone), every
    // pocket (divisions cut off after having been supplied, Recover's own test) within BreakoutReach cells of its side's supplied ground goes for
    // the cheapest way there, or two of them BreakoutPointsNm or more apart with BreakoutTwoWaysFrom able divisions or more, each division keeping its
    // way. Able: with BreakoutOrgShare of its organisation (it only falls in a pocket, so there is no resting first); the others hold. They fight at
    // no supply's 40 %, as any division out of it. A way with no new cell for BreakoutGiveUpHours against over BreakoutStrongerBy x its strength is given
    // up for the pocket's life; another may be tried. The front outside helps (ReliefFor): its reserve goes for the far end of the way.
    internal sealed partial class LandBattle
    {
        public const double BreakoutOrgShare = 0.3, BreakoutGiveUpHours = 24, BreakoutStrongerBy = 1.5, BreakoutPointsNm = 40;
        public const int BreakoutReach = 8, BreakoutTwoWaysFrom = 4;

        internal static bool BreakoutAble(double organisation, double full) => organisation >= BreakoutOrgShare * full - 1e-9;

        internal static int BreakoutWaysFor(int able) => able >= BreakoutTwoWaysFrom ? 2 : 1;

        // Whether a front may walk into an empty enemy cell: counter-attacking, only its own lost ground or a pocket's way out.
        internal static bool MayWalkIn(FrontPosture posture, bool ownAtStart, bool onReliefWay) => posture != FrontPosture.Counter || ownAtStart || onReliefWay;

        // (The tests) Breakouts given up, and the ways found.
        public int BreakoutsGivenUp, BreakoutWaysFound;

        // A side's pockets: its divisions cut off that were supplied before, by the piece of land they stand on, the one with the lowest cell first.
        internal List<List<DivisionState>> PocketsOf(string side)
        {
            int me = _f.SideIndex(side);
            var pockets = new Dictionary<int, List<DivisionState>>();
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.SideId == side && d.WasSupplied && !InTransit(d) && CellOf(d) is LandCell at && _f.CutOff(at.Index, me))
                {
                    if (!pockets.TryGetValue(_f.Comp[at.Index], out List<DivisionState> pocket))
                        pockets[_f.Comp[at.Index]] = pocket = new List<DivisionState>();
                    pocket.Add(d);
                }
            return pockets.Values.OrderBy(p => p.Min(d => CellOf(d).Index)).ToList();
        }

        // (The tests and the measurements) No pocket breaks out, the front outside doesn't relieve it.
        internal bool BreakoutsOff;

        // The divisions breaking out this hour: the sectors and the plans leave them alone, their orders are their own.
        private readonly HashSet<DivisionState> _outbound = new HashSet<DivisionState>();

        // Before the sectors: each pocket's ways and who goes by which.
        private void PlanBreakouts()
        {
            _outbound.Clear();
            if (BreakoutsOff)
                return;
            var claimed = new HashSet<Breakout>();
            foreach (string side in _sides)
                foreach (List<DivisionState> pocket in PocketsOf(side))
                    PlanBreakout(side, pocket, claimed);
            _state.Fronts.Breakouts.RemoveAll(b => !claimed.Contains(b));
        }

        // After the fronts' plans: the orders.
        private void OrderBreakouts()
        {
            if (_outbound.Count == 0)
                return;
            var byId = _outbound.ToDictionary(d => d.Id, StringComparer.Ordinal);
            foreach (Breakout record in _state.Fronts.Breakouts)
                foreach (BreakoutWay way in record.Ways)
                {
                    List<DivisionState> going = way.Divisions.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
                    if (going.Count > 0)
                        Order(way, going, record.SideId);
                }
        }

        private void PlanBreakout(string side, List<DivisionState> pocket, HashSet<Breakout> claimed)
        {
            byte me = (byte)_f.SideIndex(side);
            Breakout record = _state.Fronts.Breakouts.FirstOrDefault(b => b.SideId == side && !claimed.Contains(b) && pocket.Any(d => b.Divisions.Contains(d.Id)));
            if (record == null)
                _state.Fronts.Breakouts.Add(record = new Breakout { SideId = side });
            claimed.Add(record);
            record.Divisions.Clear();
            record.Divisions.UnionWith(pocket.Select(d => d.Id));
            int piece = _f.Comp[CellOf(pocket[0]).Index];
            List<DivisionState> able = pocket.Where(d => BreakoutAble(d.Organisation, FullOrganisation(d))).OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
            // (Recover and the plans clear theirs on their own terms; a pocket away from every theatre has nobody else to.)
            foreach (DivisionState d in pocket.Except(able))
                d.Attacking = null;

            record.Ways.RemoveAll(way => !WayStands(way, me, piece));
            for (int w = record.Ways.Count - 1; w >= 0; w--)
                if (HopelessWay(record.Ways[w], me, side, able))
                {
                    record.Closed.Add(FirstLeft(record.Ways[w], me).Id);
                    record.Ways.RemoveAt(w);
                    BreakoutsGivenUp++;
                }
            int wanted = BreakoutWaysFor(able.Count);
            // (Too few left for two: the way with the fewest cells to go.)
            while (record.Ways.Count > wanted)
                record.Ways.Remove(record.Ways.OrderByDescending(way => way.Left).ThenByDescending(way => way.Cells[0], StringComparer.Ordinal).First());
            var found = new List<BreakoutWay>();
            while (able.Count > 0 && record.Ways.Count < wanted)
            {
                BreakoutWay way = FindWay(me, piece, record);
                if (way == null)
                    break;
                record.Ways.Add(way);
                found.Add(way);
                BreakoutWaysFound++;
            }
            if (record.Ways.Count == 0)
            {
                foreach (DivisionState d in able)
                    d.Attacking = null;
                return;
            }
            // (Each keeps its way, as a pincer's arms: only the new ones, and those of a way gone, are shared out, to the way with the fewest.)
            var ids = new HashSet<string>(able.Select(d => d.Id), StringComparer.Ordinal);
            foreach (BreakoutWay way in record.Ways)
                way.Divisions.RemoveWhere(id => !ids.Contains(id));
            var byId = able.ToDictionary(d => d.Id, StringComparer.Ordinal);
            double SizeOf(BreakoutWay way) => way.Divisions.Sum(id => Size(byId[id]));
            foreach (DivisionState d in able)
                if (!record.Ways.Any(way => way.Divisions.Contains(d.Id)))
                {
                    BreakoutWay fewest = record.Ways[0];
                    foreach (BreakoutWay way in record.Ways)
                        if (SizeOf(way) < SizeOf(fewest) - 1e-9)
                            fewest = way;
                    fewest.Divisions.Add(d.Id);
                }
            // (A way found this hour evens up with the largest, once; from then on each keeps its way, even one emptied by wear and kept for the relief.)
            foreach (BreakoutWay way in found)
            {
                BreakoutWay largest = record.Ways.OrderByDescending(SizeOf).First();
                if (largest == way)
                    continue;
                foreach (string id in largest.Divisions.Reverse().Take((largest.Divisions.Count - way.Divisions.Count) / 2).ToList())
                {
                    largest.Divisions.Remove(id);
                    way.Divisions.Add(id);
                }
            }
            _outbound.UnionWith(able);
        }

        private LandCell FirstLeft(BreakoutWay way, byte me)
        {
            foreach (string id in way.Cells)
                if (_map.Cell(id) is LandCell cell && _f.Owner[cell.Index] != me)
                    return cell;
            return null;
        }

        private bool Supplied(int cell, byte me) => _f.Owner[cell] == me && !_f.CutOff(cell, me) && _f.GroupSupplyOf(cell) > 0;

        // A way goes on while its far end is still the side's supplied ground, a cell of it is left to take and the pocket still touches the next one.
        // The clock too: only getting closer than ever starts it again.
        private bool WayStands(BreakoutWay way, byte me, int piece)
        {
            if (!(_map.Cell(way.Home) is LandCell home) || !Supplied(home.Index, me) || FirstLeft(way, me) is not LandCell next || EntryTo(next, piece) < 0)
                return false;
            int left = way.Cells.Count(id => _map.Cell(id) is LandCell c && _f.Owner[c.Index] != me);
            (way.Left, way.Since) = ObjectiveClock(left, way.Left, way.Since, _hour);
            return true;
        }

        // The pocket's lowest cell next to `cell`, -1 with none.
        private int EntryTo(LandCell cell, int piece)
        {
            int entry = -1;
            foreach (int x in _f.Next[cell.Index])
                if (_f.Comp[x] == piece && _f.Owner[x] != LandFronts.None && (entry < 0 || x < entry))
                    entry = x;
            return entry;
        }

        // No new cell for BreakoutGiveUpHours and what stands in the way over BreakoutStrongerBy x what can attack it there.
        private bool HopelessWay(BreakoutWay way, byte me, string side, List<DivisionState> able)
        {
            if ((_hour - way.Since).TotalHours < BreakoutGiveUpHours - 1e-9 || FirstLeft(way, me) is not LandCell target)
                return false;
            double defence = Frontage(DefendersOf(target)).Sum(d => DefenceAt(d, target)) + GarrisonDefence(target.Index);
            List<DivisionState> attackers = Frontage(able.Where(d => way.Divisions.Contains(d.Id)).OrderByDescending(d => AttackOn(d, target)).ThenBy(d => d.Id, StringComparer.Ordinal));
            // (Nobody left fit to attack by it isn't an attack that failed: the way stands, for the front outside.)
            return attackers.Count > 0 && BreakoutHopeless(defence, attackers.Sum(d => AttackOn(d, target)));
        }

        internal static bool BreakoutHopeless(double defence, double attack) => defence > BreakoutStrongerBy * attack + 1e-9;

        // The cheapest way from a pocket to its side's supplied ground over BreakoutReach cells at most, not by a first cell given up nor one within
        // BreakoutPointsNm of another way's: the cells to cross in order, from the pocket out. Null with none.
        private BreakoutWay FindWay(byte me, int piece, Breakout record)
        {
            // ((By cell and hops: a cheap way reaching a cell at the limit mustn't shut out a dearer one with hops to spare.)
            var cost = new Dictionary<(int Cell, int Hops), double>();
            var parent = new Dictionary<(int Cell, int Hops), (int Cell, int Hops)>();
            var open = new SortedSet<(double Cost, int Cell, int Hops)>();
            List<LandCell> others = record.Ways.Select(way => FirstLeft(way, me)).Where(c => c != null).ToList();
            bool Open(int cell) => !record.Closed.Contains(_map.Cells[cell].Id);
            bool FarEnough(int first) => others.All(o => GeoPoint.DistanceNm(o.Centre, _map.Cells[first].Centre) >= BreakoutPointsNm - 1e-9);
            void Reach(int cell, int count, double total, (int, int) from)
            {
                if (cost.TryGetValue((cell, count), out double had))
                {
                    if (total >= had - 1e-9)
                        return;
                    open.Remove((had, cell, count));
                }
                cost[(cell, count)] = total;
                parent[(cell, count)] = from;
                open.Add((total, cell, count));
            }
            foreach (int inside in _f.Groups[piece].Members.Where(x => _f.Comp[x] == piece).Distinct().OrderBy(x => x))
                foreach (int next in _f.Next[inside])
                    if (_f.Comp[next] != piece && _f.Owner[next] != LandFronts.None && !Supplied(next, me) && Open(next) && FarEnough(next))
                        Reach(next, 1, PathCost(next), (-1, 0));
            while (open.Count > 0)
            {
                (double total, int at, int hops) = open.Min;
                open.Remove(open.Min);
                int home = -1;
                foreach (int next in _f.Next[at])
                    if (Supplied(next, me) && (home < 0 || next < home))
                        home = next;
                if (home >= 0)
                {
                    var path = new List<string>();
                    for ((int Cell, int Hops) c = (at, hops); c.Cell >= 0; c = parent[c])
                        path.Add(_map.Cells[c.Cell].Id);
                    path.Reverse();
                    var way = new BreakoutWay { Home = _map.Cells[home].Id, Left = path.Count, Since = _hour };
                    way.Cells.AddRange(path);
                    return way;
                }
                if (hops >= BreakoutReach)
                    continue;
                foreach (int next in _f.Next[at])
                    if (_f.Comp[next] != piece && _f.Owner[next] != LandFronts.None && Open(next))
                        Reach(next, hops + 1, total + PathCost(next), (at, hops));
            }
            return null;
        }

        // A way's divisions: next to the cell in the way, they attack it, or one walks in if it is empty; the others go to the pocket's cell next to it.
        // (The way as the hour's arrivals left it: one joined up since has nothing left to order.)
        private void Order(BreakoutWay way, List<DivisionState> divisions, string side)
        {
            byte me = (byte)_f.SideIndex(side);
            if (FirstLeft(way, me) is not LandCell target || CellOf(divisions[0]) is not LandCell first)
                return;
            int piece = _f.Comp[first.Index], entry = EntryTo(target, piece);
            if (entry < 0)
                return;
            bool defended = Defended(target.Index, side), walking = _state.Fronts.Divisions.Any(d => d.SideId == side && d.MovingTo == target.Id);
            Toward(entry, me, null);
            foreach (DivisionState d in divisions)
            {
                if (d.MovingTo != null || d.MarchTo != null || CellOf(d) is not LandCell at || !_f.CutOff(at.Index, me))
                    continue;
                if (Adjacent(d, target))
                {
                    d.Attacking = defended ? target.Id : null;
                    if (!defended && !walking)
                    {
                        StartMove(d, target, CellHoursAt(d));
                        walking = true;
                    }
                    continue;
                }
                d.Attacking = null;
                int next = NextToward(CellOf(d).Index);
                if (next >= 0 && next != CellOf(d).Index)
                    StartMove(d, _map.Cells[next], CellHoursAt(d));
            }
        }

        // A front's pocket to relieve, the far end of the way out nearest the front's own ground: the way's last cell not yet its side's, its way's cells;
        // none on a front whose ground the way doesn't end on.
        private (LandCell Goal, HashSet<int> Way) ReliefFor(Theatre t, string side, byte me)
        {
            LandCell goal = null;
            HashSet<int> cells = null;
            double nearest = double.MaxValue;
            foreach (Breakout breakout in _state.Fronts.Breakouts)
            {
                if (breakout.SideId != side)
                    continue;
                foreach (BreakoutWay way in breakout.Ways)
                {
                    if (!(_map.Cell(way.Home) is LandCell home) || TheatreAt(home.Index) != t)
                        continue;
                    LandCell end = way.Cells.Select(id => _map.Cell(id)).LastOrDefault(c => c != null && _f.Owner[c.Index] != me);
                    if (end == null)
                        continue;
                    double nm = GeoPoint.DistanceNm(home.Centre, end.Centre);
                    if (goal == null || nm < nearest - 1e-9 || Math.Abs(nm - nearest) <= 1e-9 && end.Index < goal.Index)
                    {
                        goal = end;
                        nearest = nm;
                        cells = new HashSet<int>(way.Cells.Select(id => _map.Cell(id)).Where(c => c != null).Select(c => c.Index));
                    }
                }
            }
            return (goal, cells);
        }

        // (Front AI FA7, for the map) The relief a side's front is going for, null with none: its own supplied cell the way ends on, the cell of the way nearest the pocket still to take.
        internal (LandCell Home, LandCell Door)? ReliefDrawn(Theatre t, string side)
        {
            byte me = (byte)_f.SideIndex(side);
            var (goal, cells) = ReliefFor(t, side, me);
            if (goal == null)
                return null;
            foreach (Breakout breakout in _state.Fronts.Breakouts)
                if (breakout.SideId == side)
                    foreach (BreakoutWay way in breakout.Ways)
                        if (way.Cells.Contains(goal.Id) && _map.Cell(way.Home) is LandCell home && cells.SetEquals(way.Cells.Select(id => _map.Cell(id)).Where(c => c != null).Select(c => c.Index))
                            && FirstLeft(way, me) is LandCell door)
                            return (home, door);
            return null;
        }
    }
}
