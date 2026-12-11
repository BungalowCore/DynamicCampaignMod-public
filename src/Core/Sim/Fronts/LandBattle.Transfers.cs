using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Front AI FA1) Divisions moved between a side's fronts, after HoI4's allocator. One AI per side:
    // any nation's division may go wherever its side's land joins ("any nation on the side"); ((1.0.1 package 5: only
    // new divisions by sea) over land only, as before: the sea is for new divisions, LandBattle.Travel.cs). Every TransferHours
    // each side's fronts are ranked (value at risk, then how outnumbered) and, in two passes, brought up to their minimum, from the divisions
    // above any other front's minimum, and then towards what they want, from those of the fronts ranked below them (or above what those want).
    //   - A front, by piece of its own land: minimum = its thin line, its line cells / (ThinLineWidth x FrontSectors.InfantryCells) (thin
    //     line only: everything above that can leave, the enemy massing or not); wants = DesiredOverMinimum x that, and never fewer than the
    //     enemy divisions facing it; a front with no enemy division there wants only its minimum; under half supply it wants less.
    //   - HoI4's third pass (the rest shared out) is left out: a spare division stays where it stands.
    //   - Never a division attacking, attacked, moving, exploiting, short of strength, out of supply, a territorial (raised for its own
    //     district) or moved in the last TransferKeepHours (no shuttling).
    //   - Any march (these and the rear's, Redeploy) takes MarchHours at most (days is far too long to reinforce): it walks its way
    //     over its own ground, as many cells an hour as that takes, can't attack and is no part of any front's plan until it arrives.
    internal sealed partial class LandBattle
    {
        public const int TransferHours = 12, MarchHours = 12;
        // DesiredFloor: HoI4's: each front's share of the second pass is at least this of what it still wants, so the top fronts fill first.
        // ValueBand: fronts whose value at risk is within a band count the same (then the most outnumbered first). TransferNearNm: the distance
        // a division's nearness weighs over (1.5 next to the front, 0.5 at this far or more).
        public const double DesiredOverMinimum = 1.2, DesiredFloor = 0.18, TransferKeepHours = 48, ValueBand = 25, TransferNearNm = 1000;
        // What a cell is worth to whoever holds it (also FA2's objectives; starting values).
        public const double CapitalValue = 25, CityValue = 10, RailHubValue = 15, AirBaseValue = 12, PortBaseValue = 12, PortSupplyValue = 8;

        private sealed class FrontNeed
        {
            public Theatre Theatre;
            public int Piece, Rank;
            // (StretchNeedsOn) The piece of the enemy's land its line faces; -1: any (the rule off).
            public int EnemyPiece = -1;
            public readonly List<int> Line = new List<int>();
            public readonly List<DivisionState> Own = new List<DivisionState>();
            public double Have, Coming, Enemy, Minimum, Desired, Value;
            public bool Fighting;
            // (FirstNeedsOn) Facing enemy divisions with none of its own there or on the way (Empty); its front or its beachhead opened in the
            // last NewFrontDays (New).
            public bool Empty, New;
            public bool First => Empty || New;
        }

        // ((Fix: the AI didn't send troops to a new front opened by a player landing; both AIs send troops, and an empty or new
        // front is a priority) Three rules, for every campaign:
        //   - StretchNeedsOn: a side's line on a theatre is a need by piece of its own land AND by the piece of the enemy's land it faces. A landing
        //     inside a theatre where the defender already has a front is a piece of the enemy's of its own (the beachhead, not joined to the rest of
        //     the lander's ground), so the line about it is a need of its own: divisions sent for it march to ITS cells, not to the old line's
        //     cell nearest them. With one enemy piece (the usual front) nothing changes: one need, the enemy's divisions shared by line as before.
        //   - FirstNeedsOn: a need facing enemy divisions with none of its own there or marching to it (Empty), and one whose front opened in the
        //     last NewFrontDays (not as the war began) or whose own or faced piece holds a beachhead landed in that time (New), rank first,
        //     ahead of the value at risk; the rear (Redeploy) serves them first too. "Thin line only" and "no transfer crosses the sea" kept.
        //   - MarchToStretchOn: a division sent to a need that comes first (Transfers, the rear) marches (MarchHours at most) to that need's line
        //     cell itself, not only until it enters the theatre: inside a theatre the front's own plan moves a division a cell at a time at the
        //     front's pace, days from an old line to a landing behind it.
        //   - BeachLandingOn (LandBattle.Travel.cs): new divisions going by sea may land over an established beachhead of their side.
        internal static bool StretchNeedsOn = true, FirstNeedsOn = true, MarchToStretchOn = true;
        public const double NewFrontDays = 7;

        private Dictionary<string, bool> _cityIsCapital;
        private bool[] _railHub;
        // ((1.0.1 portfield) Each cell's bases as FrontOutcomes decides them (LandMap.BaseCells): an airfield sharing a port valued in its port's cell.)
        private List<string>[] _cellBases;

        // (The tests and the log, not saved) The last round's transfers: who went, each front's rank, and what the front it left has after it.
        internal readonly List<(string Side, DivisionState Division, string Origin, int OriginPiece, int TargetPiece, string From, string To, int FromRank, int ToRank, double FromHas, double FromMinimum, double FromDesired, bool Shared)> LastTransfers =
            new List<(string, DivisionState, string, int, int, string, string, int, int, double, double, double, bool)>();

        private static bool InTransit(DivisionState d) => d.MarchTo != null && d.MarchHoursLeft > 0;

        // A theatre's divisions from a cell's: those on their way to another front are no part of it.
        private static void AddStanding(Theatre t, List<DivisionState> divisions)
        {
            foreach (DivisionState d in divisions)
                if (!InTransit(d))
                    t.Divisions.Add(d);
        }

        // (`whole`: MarchToStretchOn's march, over only at `to`.)
        private static void SendTo(DivisionState d, LandCell to, bool whole = false)
        {
            d.MarchTo = to.Id;
            d.MarchHoursLeft = MarchHours;
            d.MarchPath = null;
            d.MarchWhole = whole && MarchToStretchOn;
        }

        internal static void EndMarch(DivisionState d)
        {
            d.MarchTo = null;
            d.MarchHoursLeft = 0;
            d.MarchPath = null;
            d.MarchWhole = false;
        }

        // What cell `i` is worth now: its key cities, bases and rail hub; a port by what it feeds its holder ((FA2) an enemy's port as well).
        internal double ValueOf(int i)
        {
            string holder = _f.SideOf(_f.Owner[i]);
            KnowValues();
            LandCell cell = _map.Cells[i];
            double value = _railHub[i] ? RailHubValue : 0;
            foreach (string city in cell.Cities)
                value += _cityIsCapital.TryGetValue(city, out bool capital) && capital ? CapitalValue : CityValue;
            foreach (string id in _cellBases[i])
                if (_state.Definition.Base(id) is BaseDefinition b)
                    value += b.kind == BaseKind.NavalBase || b.kind == BaseKind.Port ? PortBaseValue + PortSupplyValue * _f.PortValue(holder, id)
                        : b.kind == BaseKind.AirBase ? AirBaseValue : 0;
            return value;
        }

        private void KnowValues()
        {
            if (_cityIsCapital != null)
                return;
            _cityIsCapital = new Dictionary<string, bool>();
            foreach (KeyCityDefinition city in _state.Definition.AllKeyCities())
                _cityIsCapital[city.name] = city.Tier == KeyCityDefinition.Capital;
            _railHub = new bool[_n];
            if (_f.Rail != null)
                for (int n = 0; n < _f.Rail.Nodes.Count; n++)
                    if (_f.Rail.NodeCell[n] >= 0 && (_f.Rail.Nodes[n].kind == RailNodeDefinition.Junction || _f.Rail.Nodes[n].kind == RailNodeDefinition.Depot))
                        _railHub[_f.Rail.NodeCell[n]] = true;
            _cellBases = new List<string>[_n];
            for (int c = 0; c < _n; c++)
                _cellBases[c] = new List<string>();
            foreach (var entry in _map.BaseCells(_state.Definition))
                _cellBases[entry.Value.Index].Add(entry.Key);
        }

        // (Front AI FA7, for the intelligence reports) What ValueOf would give, a port counted as half fed: from what never changes in an hour, without starting the hour's kept port values.
        internal double ValueFromState(int i)
        {
            KnowValues();
            LandCell cell = _map.Cells[i];
            double value = _railHub[i] ? RailHubValue : 0;
            foreach (string city in cell.Cities)
                value += _cityIsCapital.TryGetValue(city, out bool capital) && capital ? CapitalValue : CityValue;
            foreach (string id in _cellBases[i])
                if (_state.Definition.Base(id) is BaseDefinition b)
                    value += b.kind == BaseKind.NavalBase || b.kind == BaseKind.Port ? PortBaseValue + PortSupplyValue * 0.5 : b.kind == BaseKind.AirBase ? AirBaseValue : 0;
            return value;
        }

        // A side's fronts by piece of its own land, what each has and wants, the most important first (Rank 0): those with enemy divisions
        // facing them (at risk) first, by the value of its ground there (most valuable at risk), then the most outnumbered.
        private List<FrontNeed> RankedNeeds(string side)
        {
            byte me = (byte)_f.SideIndex(side);
            var needs = new List<FrontNeed>();
            // (By theatre and piece of its own land, its needs: one, or (StretchNeedsOn) one per piece of the enemy's its line faces there.)
            var byPiece = new Dictionary<(int Theatre, int Piece), List<FrontNeed>>();
            var lineNeed = new Dictionary<int, FrontNeed>();
            foreach (Theatre t in Theatres)
            {
                if (t.Divisions.Count == 0)
                    continue;
                var mine = new SortedDictionary<(int, int), FrontNeed>();
                var faced = new Dictionary<int, int>();
                int line = 0;
                foreach (int i in t.Cells)
                    if (_f.Owner[i] == me && _f.Contact[i])
                    {
                        int enemyPiece = StretchNeedsOn ? EnemyPieceFaced(i, me) : -1;
                        if (!mine.TryGetValue((_f.Comp[i], enemyPiece), out FrontNeed need))
                            mine[(_f.Comp[i], enemyPiece)] = need = new FrontNeed { Theatre = t, Piece = _f.Comp[i], EnemyPiece = enemyPiece };
                        need.Line.Add(i);
                        lineNeed[i] = need;
                        faced[enemyPiece] = (faced.TryGetValue(enemyPiece, out int n) ? n : 0) + 1;
                        line++;
                    }
                if (line == 0)
                    continue;
                foreach (FrontNeed need in mine.Values)
                {
                    if (!byPiece.TryGetValue((t.Index, need.Piece), out List<FrontNeed> onPiece))
                        byPiece[(t.Index, need.Piece)] = onPiece = new List<FrontNeed>();
                    onPiece.Add(need);
                }
                // (The enemy's divisions by the piece of land they stand on: those on a piece a line faces shared by those line cells, the rest (on
                // no piece faced; all of them with the rule off) by the whole line, as before.)
                var enemyOn = new Dictionary<int, double>();
                double unfaced = 0;
                foreach (DivisionState d in t.Divisions)
                    if (d.SideId != side)
                    {
                        int piece = CellOf(d) is LandCell dc ? _f.Comp[dc.Index] : -1;
                        if (StretchNeedsOn && faced.ContainsKey(piece))
                            enemyOn[piece] = (enemyOn.TryGetValue(piece, out double e) ? e : 0) + Size(d);
                        else
                            unfaced += Size(d);
                    }
                    else if (CellOf(d) is LandCell at && NeedOn(byPiece, t, at.Index, lineNeed) is FrontNeed need)
                    {
                        need.Own.Add(d);
                        need.Have += Size(d);
                        need.Fighting |= d.Attacking != null;
                    }
                // (The value of its ground there by piece: each need on a piece has that piece's, the ground at risk the same.)
                var pieceValue = new Dictionary<int, double>();
                foreach (int i in t.Cells)
                    if (_f.Owner[i] == me && byPiece.ContainsKey((t.Index, _f.Comp[i])))
                        pieceValue[_f.Comp[i]] = (pieceValue.TryGetValue(_f.Comp[i], out double v) ? v : 0) + ValueOf(i);
                foreach (FrontNeed need in mine.Values)
                    need.Value = pieceValue.TryGetValue(need.Piece, out double v) ? v : 0;
                // ((FirstNeedsOn) Its front opened lately, not as the war began (a start front, or one opened in the campaign's first
                // NewFrontDays: those keep their order as before), or a beachhead landed lately on a piece of land in it.)
                bool newFront = _state.Fronts.Front(t.Key.Id) is LandFrontState standing && standing.Opener != null && standing.WonBy == null
                                && t.Key.Region?.startFront != true && (_hour - standing.OpenedAt).TotalDays < NewFrontDays
                                && (standing.OpenedAt - _state.Definition.start).TotalDays >= NewFrontDays;
                HashSet<int> newPieces = null;
                foreach (Beachhead head in _state.Fronts.Beachheads)
                    if ((_hour - head.LandedAt).TotalDays < NewFrontDays && _map.Cell(head.CellId) is LandCell hc && InTheatre(hc.Index, t))
                        (newPieces ??= new HashSet<int>()).Add(_f.Comp[hc.Index]);
                foreach (FrontNeed need in mine.Values)
                {
                    need.Enemy = (enemyOn.TryGetValue(need.EnemyPiece, out double on) ? on * need.Line.Count / faced[need.EnemyPiece] : 0) + unfaced * need.Line.Count / line;
                    need.Minimum = Math.Max(1, Math.Ceiling((double)need.Line.Count / (ThinLineWidth * FrontSectors.InfantryCells)));
                    need.Desired = need.Enemy > 0 ? Math.Max(DesiredOverMinimum * need.Minimum, need.Enemy) : need.Minimum;
                    double supply = SupplyOf(need.Line, me);
                    if (supply < DefensiveBelow)
                        need.Desired = Math.Max(need.Minimum, need.Desired * supply / DefensiveBelow);
                    need.New = newFront || newPieces != null && (newPieces.Contains(need.Piece) || newPieces.Contains(need.EnemyPiece));
                    needs.Add(need);
                }
            }
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.SideId == side && d.SailTo == null && d.MarchTo != null && _map.Cell(d.MarchTo) is LandCell to && TheatreAt(to.Index) is Theatre there
                    && NeedOn(byPiece, there, to.Index, lineNeed) is FrontNeed coming && !coming.Own.Contains(d))
                {
                    coming.Have += Size(d);
                    coming.Coming += Size(d);
                }
            // ((Package 5, M2) And those going by sea, at sea or marching to their port to sail (SailTo; the spawned ones for the
            // side's most important front too): for the front of the port they land at, by its piece of land (none in a theatre: the front on that
            // piece nearest it); not for the theatre of the port they sail from. (BeachLandingOn) Those for a beachhead: for its front.)
            void CountAtSea(DivisionState d, string port, string beach)
            {
                int cell = beach != null && _map.Cell(beach) is LandCell bc ? bc.Index : _f.PortCellOf(port);
                if (cell < 0 || Size(d) <= 0)
                    return;
                FrontNeed coming = TheatreAt(cell) is Theatre there && NeedOn(byPiece, there, cell, lineNeed) is FrontNeed need ? need
                    : needs.Where(n => n.Piece == _f.Comp[cell]).OrderBy(n => Nm(cell, n.Line[0])).ThenBy(n => n.Theatre.Index).FirstOrDefault();
                if (coming == null || coming.Own.Contains(d))
                    return;
                coming.Have += Size(d);
                coming.Coming += Size(d);
            }
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.SideId == side && d.SailTo != null)
                    CountAtSea(d, d.SailTo, d.SailBeach);
            foreach (DivisionVoyage v in _state.Fronts.Voyages)
                if (v.Division.SideId == side && v.Share < 0)
                    CountAtSea(v.Division, v.ToBaseId, v.BeachCellId);
            foreach (FrontNeed need in needs)
                need.Empty = need.Enemy > 1e-9 && need.Have <= 1e-9;
            needs = needs.OrderBy(n => FirstNeedsOn && n.First ? 0 : 1).ThenBy(n => n.Enemy > 0 ? 0 : 1).ThenByDescending(n => Math.Round(n.Value / ValueBand))
                .ThenByDescending(n => n.Enemy - n.Have).ThenBy(n => n.Theatre.Index).ThenBy(n => n.Line.Min()).ToList();
            for (int r = 0; r < needs.Count; r++)
                needs[r].Rank = r;
            return needs;
        }

        // (StretchNeedsOn) The piece of the enemy's land a line cell of side `me`'s faces: the lowest of its neighbours' held by another side;
        // -1 with none (a neutral's only).
        private int EnemyPieceFaced(int i, byte me)
        {
            int piece = -1;
            foreach (int x in _f.Next[i])
                if (_f.Owner[x] != me && _f.Owner[x] != LandFronts.None && (piece < 0 || _f.Comp[x] < piece))
                    piece = _f.Comp[x];
            return piece;
        }

        // The need on theatre `t` a cell of the side's belongs to: the line cell's own; else, on its piece of land, the only need there or the one
        // whose line is nearest it. Null: none on its piece.
        private FrontNeed NeedOn(Dictionary<(int Theatre, int Piece), List<FrontNeed>> byPiece, Theatre t, int cell, Dictionary<int, FrontNeed> lineNeed)
        {
            if (lineNeed.TryGetValue(cell, out FrontNeed own) && own.Theatre == t)
                return own;
            if (!byPiece.TryGetValue((t.Index, _f.Comp[cell]), out List<FrontNeed> onPiece))
                return null;
            if (onPiece.Count == 1)
                return onPiece[0];
            FrontNeed best = null;
            double bestNm = double.MaxValue;
            foreach (FrontNeed need in onPiece)
                foreach (int c in need.Line)
                    if (Nm(cell, c) is double nm && nm < bestNm - 1e-9)
                    {
                        best = need;
                        bestNm = nm;
                    }
            return best;
        }

        // (The tests and the log) A side's fronts as Transfers sees them now: rank order, with how many of its divisions are free to go.
        // (First: it comes first, FirstNeedsOn.)
        internal List<(string Front, int Piece, double Have, double Standing, double Coming, double Minimum, double Desired, double Enemy, double Value, int Free, int Line, bool First)> NeedsOf(string side)
        {
            var attacked = new HashSet<string>(_state.Fronts.Divisions.Where(d => d.Attacking != null).Select(d => d.Attacking));
            return RankedNeeds(side).Select(n => (n.Theatre.Key.Id, n.Piece, n.Have, n.Own.Sum(Size), n.Coming, n.Minimum, n.Desired, n.Enemy, n.Value, n.Own.Count(d => FreeToGo(d, attacked)), n.Line.Count,
                                                  FirstNeedsOn && n.First)).ToList();
        }

        private bool FreeToGo(DivisionState d, HashSet<string> attacked) =>
            d.GuardOf == null && d.MovingTo == null && d.MarchTo == null && d.Attacking == null && d.ExploitTo == null && !d.Territorial && d.Strength >= MinAttackStrength
            && SupplyOf(d) > 0 && (_hour - d.LastTransfer).TotalHours >= TransferKeepHours && !attacked.Contains(d.CellId);

        // The theatres fought over, the side's most important first (Redeploy's order for its rear).
        private List<Theatre> ByValue(string side, List<FrontNeed> needs = null)
        {
            var ranked = new List<Theatre>();
            foreach (FrontNeed need in needs ?? RankedNeeds(side))
                if (!ranked.Contains(need.Theatre))
                    ranked.Add(need.Theatre);
            foreach (Theatre t in Theatres)
                if (t.Divisions.Count > 0 && !ranked.Contains(t))
                    ranked.Add(t);
            return ranked;
        }

        // Every TransferHours: each side's divisions moved between its fronts (see the class comment above).
        private void Transfers()
        {
            LastTransfers.Clear();
            var attacked = new HashSet<string>();
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.Attacking != null)
                    attacked.Add(d.Attacking);
            foreach (string side in _sides)
            {
                // ((Rework P8, package H) A front the enemy's hold keeps closed neither gives nor takes: LandBattle.Hold.cs.)
                List<FrontNeed> needs = RankedNeeds(side);
                if (_heldFronts.Count > 0)
                    needs.RemoveAll(n => Held(n.Theatre));
                if (needs.Count < 2)
                    continue;
                var pool = new List<(DivisionState D, FrontNeed From)>();
                foreach (FrontNeed need in needs)
                    foreach (DivisionState d in need.Own)
                        if (FreeToGo(d, attacked))
                            pool.Add((d, need));
                Fill(needs, pool, n => n.Minimum, share: false);
                Fill(needs, pool, n => n.Desired, share: true);
            }
        }

        // One pass: each front, the most important first, up to `target`: all it lacks (the minimum), or its share (what it wants).
        private void Fill(List<FrontNeed> needs, List<(DivisionState D, FrontNeed From)> pool, Func<FrontNeed, double> target, bool share)
        {
            double total = needs.Sum(n => Math.Max(0, target(n) - n.Have)), spare = pool.Sum(p => Size(p.D));
            foreach (FrontNeed need in needs)
            {
                double wish = target(need) - need.Have;
                if (wish <= 1e-9)
                    continue;
                double take = share ? Math.Min(wish, Math.Max(spare * wish / total, DesiredFloor * wish)) : wish;
                while (take > 1e-9)
                {
                    int best = -1;
                    double bestScore = 0;
                    for (int p = 0; p < pool.Count; p++)
                    {
                        (DivisionState d, FrontNeed from) = pool[p];
                        double left = from.Have - Size(d);
                        // ((FA1: thin line only) In the first pass any front gives down to its thin line, whatever it wants:
                        // only sharing out what's wanted does a front keep its own wants against those ranked below it.)
                        // ((1.0.1 package 5: only new divisions by sea, after NATO shipped ~100 divisions between fronts
                        // in a month, 23 sunk) Its own piece of land only: no transfer crosses the sea.)
                        if (from == need || CellOf(d) is not LandCell at || _f.Comp[at.Index] != need.Piece || left < from.Minimum - 1e-9
                            || share && from.Rank < need.Rank && left < from.Desired - 1e-9)
                            continue;
                        double score = TransferScore(d, at, from, need);
                        if (best < 0 || score > bestScore + 1e-12 || Math.Abs(score - bestScore) <= 1e-12 && string.CompareOrdinal(d.Id, pool[best].D.Id) < 0)
                        {
                            best = p;
                            bestScore = score;
                        }
                    }
                    if (best < 0)
                        break;
                    (DivisionState going, FrontNeed gives) = pool[best];
                    pool.RemoveAt(best);
                    string origin = going.CellId;
                    int at2 = CellOf(going).Index, to = need.Line[0];
                    foreach (int c in need.Line)
                        if (Nm(c, at2) < Nm(to, at2) - 1e-9)
                            to = c;
                    SendTo(going, _map.Cells[to], whole: FirstNeedsOn && need.First);
                    going.LastTransfer = _hour;
                    double size = Size(going);
                    gives.Have -= size;
                    need.Have += size;
                    take -= size;
                    LastTransfers.Add((going.SideId, going, origin, _f.Comp[at2], _f.Comp[to], gives.Theatre.Key.Id, need.Theatre.Key.Id, gives.Rank, need.Rank, gives.Have, gives.Minimum, gives.Desired, share));
                }
            }
        }

        // HoI4's choice of a division for a front: nearness, armour for a front at war, and how readily it leaves where it is.
        private double TransferScore(DivisionState d, LandCell at, FrontNeed from, FrontNeed need)
        {
            double near = 1.5 - Math.Min(1, Nm(at.Index, need.Line[need.Line.Count / 2]) / TransferNearNm);
            double type = Mobile(d) ? need.Enemy > 0 ? 6 : 0.4 : 1;
            return near * type * (from.Fighting ? 0.5 : 1) * (_sectorOf.ContainsKey(d) ? 0.5 : 1);
        }
    }
}
