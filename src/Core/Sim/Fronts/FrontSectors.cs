using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (No gaps: divisions hold sectors; each division holds a frontage of several line cells, by type:
    // infantry wider, armour narrower; the AI spreads its line divisions evenly along the whole contact so every line cell is covered, held or
    // screened by a division whose sector includes it; if a side has too few divisions for its whole line, its sectors widen with weaker
    // screening per cell.) A side's line on a theatre cut into sectors, one per line division, pure and tested (LandCombatTests):
    // - THE LINE: the side's own cells next to an enemy cell (LandBattle.Deploy's line cells), in stretches (pieces joined side by side), each
    //   put in order end to end (Order: from one end found by a double sweep, by the difference of the hops from its two ends, a thick line
    //   walked as one).
    // - THE HOLDERS: the side's divisions on the theatre not in reserve, each with its frontage (FrontageCells: infantry 3 line cells, marines
    //   and airborne 3, mechanised 2, armour 2; a brigade half its type's, one at least).
    // - SHARING THEM OUT (Assign): each holder first on its nearest stretch (at most one a cell, any more spare:
    //   LandBattle masses them where threatened or attacking, else in reserve); then shared by length: a stretch short of its share (one at
    //   least) takes the nearest holder within ShareNm of a stretch above its own share (or a spare one); plenty make narrow sectors, as H2's
    //   one division a line cell, too few wide ones. A stretch still with none is joined to the nearest sector (its cells added to that
    //   sector's, more thinly screened): no line cell is ever in no sector while the side has a holder that can walk to it (every
    //   front should be filled with divisions, no gaps); a holder only takes a stretch joined to it by its side's own land (`joined`: a
    //   pocket across the enemy's ground is never one of its sectors, and is counted apart, cut off). In a stretch, its holders in their order along it,
    //   each a run of cells in proportion to its frontage (one at least), its centre the run's middle cell. A sector's screening share
    //   (Share) is its holder's frontage over its width, at most 1: a widened sector is screened more thinly (LandBattle.ScreenOf).
    // - STABLE: a holder's order along its stretch is taken from its last sector's centre (DivisionState.SectorCentre, saved)
    //   while that is still on the stretch, so the cuts stay as they were while the stretch and its holders do: no holder walks again, no
    //   counter jumps, and a loaded save cuts the same.
    internal static class FrontSectors
    {
        // (The proposal: a NATO or Warsaw Pact division of the period held some 30-60 km, an armoured one less; a cell is ~25 km.)
        public const int InfantryCells = 3, MarinesCells = 3, AirborneCells = 3, MechanisedCells = 2, ArmourCells = 2;
        // How far (nm) a holder is moved to another stretch to share them out by length.
        // (60: about two days' march; a stretch farther from any spare holder is joined to the nearest sector instead.)
        public const double ShareNm = 60;

        public sealed class Sector
        {
            public DivisionState Holder;
            // Its line cells (indices): its run along its own stretch, in order, then any stretch with no holder joined to it; its run's
            // middle one; its run alone (where the holder stands to screen it all: LandBattle.InPlace).
            public int[] Cells, Run;
            public int Centre;
            // The holder's frontage (cells), and its screening share (frontage over width, at most 1).
            public int Frontage;
            public double Share;
            // Its stretch (Stretches' index).
            public int Stretch;
            // ((Rework I0: optimise first) LandBattle.InPlace's last cell asked and whether it is in its run or next to it:
            // the run never changes, so neither does the answer for that cell.)
            internal int NearAsked = -1;
            internal bool Near;
        }

        // A division's frontage in line cells (see the class).
        public static int FrontageCells(string type, bool brigade)
        {
            int cells = type switch
            {
                "armour" => ArmourCells,
                "mechanised" => MechanisedCells,
                "marines" => MarinesCells,
                "airborne" => AirborneCells,
                _ => InfantryCells,
            };
            return brigade ? Math.Max(1, (cells + 1) / 2) : cells;
        }

        // The line's stretches (`line`: cell indices; `next`: each cell's neighbours), each in order end to end; the longest first, then by
        // its first cell.
        public static List<List<int>> Stretches(IEnumerable<int> line, Func<int, int[]> next)
        {
            var members = new HashSet<int>(line);
            var seen = new HashSet<int>();
            var stretches = new List<List<int>>();
            foreach (int start in members.OrderBy(i => i))
            {
                if (!seen.Add(start))
                    continue;
                var piece = new List<int> { start };
                for (int k = 0; k < piece.Count; k++)
                    foreach (int x in next(piece[k]))
                        if (members.Contains(x) && seen.Add(x))
                            piece.Add(x);
                stretches.Add(Order(piece, members, next));
            }
            return stretches.OrderByDescending(s => s.Count).ThenBy(s => s[0]).ToList();
        }

        // A stretch's cells in order: from an end (the farthest from its first cell, then the farthest from that: a double sweep), by the
        // hops from that end less the hops from the other (a thick line in one order), ties by index.
        private static List<int> Order(List<int> piece, HashSet<int> members, Func<int, int[]> next)
        {
            if (piece.Count <= 2)
                return piece.OrderBy(i => i).ToList();
            Dictionary<int, int> Hops(int from)
            {
                var hops = new Dictionary<int, int> { [from] = 0 };
                var queue = new Queue<int>();
                queue.Enqueue(from);
                while (queue.Count > 0)
                {
                    int i = queue.Dequeue();
                    foreach (int x in next(i))
                        if (members.Contains(x) && !hops.ContainsKey(x))
                        {
                            hops[x] = hops[i] + 1;
                            queue.Enqueue(x);
                        }
                }
                return hops;
            }
            // ((Rework I0: optimise first) The most hops, then the lowest index: a plain loop, as the ordering had it.)
            int Farthest(Dictionary<int, int> hops)
            {
                int best = -1, most = -1;
                foreach (var p in hops)
                    if (p.Value > most || p.Value == most && p.Key < best)
                        (best, most) = (p.Key, p.Value);
                return best;
            }
            int a = Farthest(Hops(piece.Min()));
            Dictionary<int, int> fromA = Hops(a);
            Dictionary<int, int> fromB = Hops(Farthest(fromA));
            return piece.OrderBy(i => fromA[i] - fromB[i]).ThenBy(i => i).ToList();
        }

        // The sectors of `stretches` for `holders` (each with its frontage), nearest by `distance` (between two cells, e.g. their centres'
        // nm): see the class. Returns the sectors (by stretch, in order along it) and the holders left over (spare), in their given order.
        public static (List<Sector> Sectors, List<DivisionState> Spare) Assign(List<List<int>> stretches, List<(DivisionState Division, int Cell, int Frontage)> holders,
                                                                              Func<int, int, double> distance) =>
            Assign(stretches, holders.Select(h => (h.Division, h.Cell, h.Frontage, -1)).ToList(), distance);

        // A cell's nearest place on a stretch (the first within 1e-9 nm of the least) and its distance (Assign).
        public static (int Place, double Distance) Nearest(int cell, List<int> stretch, Func<int, int, double> distance, Func<int, int, double> atLeast = null)
        {
            int best = 0;
            double bestD = double.MaxValue;
            for (int p = 0; p < stretch.Count; p++)
            {
                if (atLeast != null && cell != stretch[p] && atLeast(cell, stretch[p]) >= bestD - 1e-9)
                    continue;
                double d = cell == stretch[p] ? 0 : distance(cell, stretch[p]);
                if (d < bestD - 1e-9)
                    (bestD, best) = (d, p);
            }
            return (best, bestD);
        }

        // As above, each holder with its last sector's centre (`Anchor`, a cell index, -1 none): its order along its stretch while on it.
        // `joined` (null: always): whether two cells are joined by the side's own land (a holder only takes a stretch it can walk to: never
        // one of a pocket across the enemy's ground).
        public static (List<Sector> Sectors, List<DivisionState> Spare) Assign(List<List<int>> stretches, List<(DivisionState Division, int Cell, int Frontage, int Anchor)> holders,
                                                                              Func<int, int, double> distance, Func<int, int, bool> joined = null,
                                                                              Func<int, int, double> atLeast = null, Func<int, int, (int, double)> nearestOf = null)
        {
            // ((Rework I0: optimise first) `atLeast`: a distance no less than `distance`'s, cheaper (LandBattle: by the
            // latitudes alone): a cell it puts no nearer than the nearest yet is not measured; the same nearest found. `nearestOf`: a
            // holder's cell's nearest place on stretch k and its distance as Nearest finds them, from the caller's cache.)
            var sectors = new List<Sector>();
            var spare = new List<DivisionState>();
            if (stretches.Count == 0 || holders.Count == 0)
            {
                spare.AddRange(holders.Select(h => h.Division));
                return (sectors, spare);
            }
            string Id(int h) => holders[h].Division.Id;
            // (Each holder's nearest cell of each stretch, and how far.)
            var place = new (int Place, double Distance)[holders.Count, stretches.Count];
            for (int h = 0; h < holders.Count; h++)
                for (int k = 0; k < stretches.Count; k++)
                {
                    List<int> stretch = stretches[k];
                    (int best, double bestD) = nearestOf != null ? nearestOf(holders[h].Cell, k) : Nearest(holders[h].Cell, stretch, distance, atLeast);
                    // (Not joined by its own land: out of its reach.)
                    place[h, k] = (best, joined == null || joined(holders[h].Cell, stretch[0]) ? bestD : double.PositiveInfinity);
                }
            // (A holder's place along a stretch: its last centre's while that is on it, else where it stands (its nearest cell's).)
            var anchorAt = new int[holders.Count, stretches.Count];
            for (int k = 0; k < stretches.Count; k++)
            {
                var index = new Dictionary<int, int>();
                for (int p = 0; p < stretches[k].Count; p++)
                    index[stretches[k][p]] = p;
                for (int h = 0; h < holders.Count; h++)
                    anchorAt[h, k] = holders[h].Anchor >= 0 && index.TryGetValue(holders[h].Anchor, out int p) ? p : place[h, k].Place;
            }
            // Each holder to the stretch its last centre is on (stable), else its nearest; at most one a cell there, beyond that spare (the
            // anchored kept first, then the nearest).
            var on = new int[holders.Count];
            var count = new int[stretches.Count];
            var anchored = new bool[holders.Count];
            var stretchOf = new Dictionary<int, int>();
            for (int k = 0; k < stretches.Count; k++)
                foreach (int c in stretches[k])
                    stretchOf[c] = k;
            for (int h = 0; h < holders.Count; h++)
            {
                if (holders[h].Anchor >= 0 && stretchOf.TryGetValue(holders[h].Anchor, out int was) && !double.IsInfinity(place[h, was].Distance))
                {
                    on[h] = was;
                    anchored[h] = true;
                    continue;
                }
                int best = 0;
                for (int k = 1; k < stretches.Count; k++)
                    if (place[h, k].Distance < place[h, best].Distance - 1e-9)
                        best = k;
                on[h] = double.IsInfinity(place[h, best].Distance) ? -1 : best;
            }
            int[] cap = stretches.Select(s => s.Count).ToArray();
            for (int k = 0; k < stretches.Count; k++)
            {
                var here = Enumerable.Range(0, holders.Count).Where(h => on[h] == k).OrderByDescending(h => anchored[h]).ThenBy(h => place[h, k].Distance)
                    .ThenBy(Id, StringComparer.Ordinal).ToList();
                foreach (int h in here.Skip(cap[k]))
                    on[h] = -1;
                count[k] = Math.Min(here.Count, cap[k]);
            }
            // Shared by length: each stretch's share of the holders (one at least, at most a cell each); one short of it
            // takes, the biggest shortfall first, the nearest within ShareNm of a spare holder or of one on a stretch above its own share (or,
            // for a stretch with none, holding two or more).
            int total = stretches.Sum(s => s.Count), used = Math.Min(holders.Count, total);
            int[] target = stretches.Select((s, k) => Math.Max(1, Math.Min(cap[k], (int)Math.Round((double)used * s.Count / total)))).ToArray();
            // (A stretch no holder can reach: none wanted there.)
            for (int k = 0; k < stretches.Count; k++)
                if (Enumerable.Range(0, holders.Count).All(h => double.IsInfinity(place[h, k].Distance)))
                    target[k] = 0;
            for (int guard = 0; guard < holders.Count * stretches.Count; guard++)
            {
                // ((Rework I0: optimise first) The same picks as LINQ's orderings, by plain loops: the biggest shortfall,
                // then the longest stretch, then the first.)
                int k = -1;
                for (int x = 0; x < stretches.Count; x++)
                    if (count[x] < target[x] && (k < 0 || target[x] - count[x] > target[k] - count[k]
                                                 || target[x] - count[x] == target[k] - count[k] && stretches[x].Count > stretches[k].Count))
                        k = x;
                if (k < 0)
                    break;
                // (A stretch with none takes the nearest it can reach by its own land at any distance: no
                // stretch left without a holder while one can walk there; a share beyond the first, within ShareNm only.) The nearest, then
                // by id.
                int give = -1;
                for (int h = 0; h < holders.Count; h++)
                {
                    if (!((place[h, k].Distance <= ShareNm || count[k] == 0 && !double.IsInfinity(place[h, k].Distance))
                          && (on[h] < 0 || on[h] != k && (count[on[h]] > target[on[h]] || count[k] == 0 && count[on[h]] >= 2))))
                        continue;
                    if (give < 0 || place[h, k].Distance < place[give, k].Distance
                        || place[h, k].Distance == place[give, k].Distance && string.CompareOrdinal(Id(h), Id(give)) < 0)
                        give = h;
                }
                if (give < 0)
                {
                    // (None near enough: this stretch's share left as it is.)
                    target[k] = count[k];
                    continue;
                }
                if (on[give] >= 0)
                    count[on[give]]--;
                on[give] = k;
                count[k]++;
            }
            for (int k = 0; k < stretches.Count; k++)
            {
                List<int> stretch = stretches[k];
                var order = Enumerable.Range(0, holders.Count).Where(h => on[h] == k).OrderBy(h => anchorAt[h, k]).ThenBy(Id, StringComparer.Ordinal).ToList();
                if (order.Count == 0)
                    continue;
                // ((Stable) Cut between neighbours, not in shares of the whole: each boundary between two holders' places
                // (their last centres), split by their frontages; the ends to the stretch's ends; each sector a cell at least. A holder added or
                // gone moves only its neighbours' boundaries; each hour the centres move toward their runs' middles (the holders spread evenly
                // along the line within a few hours), held where they are within a cell of it (no flicker).)
                int m = order.Count, from = 0;
                for (int i = 0; i < m; i++)
                {
                    int h = order[i];
                    int to = stretch.Count;
                    if (i < m - 1)
                    {
                        int g = order[i + 1];
                        double a = anchorAt[h, k], b = anchorAt[g, k], fa = holders[h].Frontage, fb = holders[g].Frontage;
                        to = (int)Math.Floor(a + (b - a) * fa / (fa + fb)) + 1;
                    }
                    to = Math.Max(from + 1, Math.Min(stretch.Count - (m - 1 - i), to));
                    int[] cells = stretch.GetRange(from, to - from).ToArray();
                    int middle = (cells.Length - 1) / 2, anchor = holders[h].Anchor >= 0 ? Array.IndexOf(cells, holders[h].Anchor) : -1;
                    sectors.Add(new Sector
                    {
                        Holder = holders[h].Division, Cells = cells, Run = cells, Centre = anchor >= 0 && Math.Abs(anchor - middle) <= 1 ? cells[anchor] : cells[middle],
                        Frontage = holders[h].Frontage, Share = Math.Min(1, (double)holders[h].Frontage / cells.Length), Stretch = k,
                    });
                    from = to;
                }
            }
            // A stretch still with none (no holder near enough): joined to the nearest sector, more thinly screened.
            if (sectors.Count > 0)
                for (int k = 0; k < stretches.Count; k++)
                {
                    if (sectors.Any(s => s.Stretch == k))
                        continue;
                    Sector nearest = null;
                    double best = double.MaxValue;
                    foreach (Sector s in sectors)
                    {
                        if (joined != null && !joined(s.Centre, stretches[k][0]))
                            continue;
                        double d = Math.Min(Math.Min(distance(s.Centre, stretches[k][0]), distance(s.Centre, stretches[k][stretches[k].Count - 1])),
                                            distance(s.Centre, stretches[k][stretches[k].Count / 2]));
                        if (d < best - 1e-9)
                            (best, nearest) = (d, s);
                    }
                    // (A pocket none of the side's divisions can walk to: left to its garrisons, counted cut off by LandBattle; and one farther
                    // than ShareNm from every sector: never screened from afar, left to LandBattle.Deploy's gaps, H2's, counted uncovered.)
                    if (nearest == null || best > ShareNm)
                        continue;
                    nearest.Cells = nearest.Cells.Concat(stretches[k]).ToArray();
                    nearest.Share = Math.Min(1, (double)nearest.Frontage / nearest.Cells.Length);
                }
            var placed = new HashSet<DivisionState>(sectors.Select(s => s.Holder));
            spare.AddRange(holders.Where(h => !placed.Contains(h.Division)).Select(h => h.Division));
            return (sectors, spare);
        }
    }
}
