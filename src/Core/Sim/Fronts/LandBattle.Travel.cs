using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (1.0.1 package 5: the game spawns divisions and moves them around as in HoI4;
    // a general rule for every campaign, no entry patched in the data) Divisions spawn at home and travel: by land if they can, else by
    // sea. One path:
    // ((Fix) The schedules went: every side's standard production makes the divisions, LandBattle.Production.cs (Produced), and
    // brings them in as below.)
    // - SPAWN (Spawn, as it was): every region's reinforcement schedule ("everyDays", "count") ran whatever its front's state, the game master's own
    //   troop convoys aside (AI/TroopConvoys, R2, unchanged: they are the same thing, a division from its home port by sea). Each division comes
    //   in its nation's home ground (campaign.json "landWar" "countries" with its "nation"): its supplied cells in its own front's theatre when
    //   that front is open (as any reinforcement came before, nearest the line, two cells from the enemy); ((the US Pacific
    //   reinforcements get a port too) an entry naming its port, "from", held by its side: there, straight aboard); else its nation's held, supplied cell
    //   nearest the front it is for; a nation with no such ground (the US in Europe or Korea) at its home port (the entry's "from" if its side
    //   holds it, else its nation's main naval base its side holds, else another naval base of its nation's), straight aboard a troop convoy;
    //   and, with none of those, in its front's theatre among its side's cells, as before. Out of supply (its front's cells): it waits.
    // - TRAVEL (Travel): to its own front if open, else its side's most important open theatre (Transfers' ranking, BestTheatre): over its own
    //   ground as any march (LandBattle.Transfers' SendTo, March) when the side's ground joins it there; else it marches to the nearest held,
    //   supplied port on its own ground (EmbarkPort) and EMBARKS (Embark): off the map, aboard a troop convoy (FrontState.Voyages; AI/TroopConvoys
    //   sails it at the hour) for the held, supplied port of the target theatre ("to" ports first, then the best supplied: LandingPort).
    // - AT SEA: the convoy sails the real sea route, is seen by the enemy as any convoy and can be met and sunk: sunk, its division is lost;
    //   arriving (its merchants' share its strength), it comes ashore at the hour (Disembark) at that port, into the theatre's main supplied
    //   group when it has one. A convoy that can't sail, or is dispersed, brings it back ashore at its own port.
    // - TRANSFERS between a side's fronts (LandBattle.Transfers) go over land only ((only new divisions by sea) after
    //   the 30-day reruns had NATO ship ~100 divisions between fronts a month, 23 sunk): only new divisions (and a landed one on to its front) sail.
    // Nothing per frame: an hour of the land war at most (the spawns, the landings) and Transfers' rounds; the ports looked for once a spawn.
    internal sealed partial class LandBattle
    {
        // ((Package 5, S1) A troop convoy that can't sail is tried again VoyageRetryHours later, VoyageTries times in all
        // (AI/TroopConvoys): then the division goes back ashore at its own port, or, that port off the land map, is struck off and told.)
        public const int VoyageTries = 3;
        public const double VoyageRetryHours = 12;

        // (By nation, the land cells of its countries ("landWar" "countries" "nation"), made once.)
        private Dictionary<string, int[]> _homeCells;
        // (Each side's most important open theatre this hour, BestTheatre.)
        private readonly Dictionary<string, Theatre> _best = new Dictionary<string, Theatre>(StringComparer.Ordinal);
        private DateTime _bestHour;

        private int[] HomeCells(string nation)
        {
            if (_homeCells == null)
            {
                var countries = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var c in _state.Definition.landWar?.countries ?? new Dictionary<string, LandCountryDefinition>())
                    if (c.Value?.nation != null)
                        countries[c.Key] = c.Value.nation;
                _homeCells = _map.Cells.Where(c => c.Country != null && countries.ContainsKey(c.Country)).GroupBy(c => countries[c.Country], StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Select(c => c.Index).ToArray(), StringComparer.Ordinal);
            }
            return nation != null && _homeCells.TryGetValue(nation, out int[] cells) ? cells : Array.Empty<int>();
        }

        // A side's most important open theatre now (Transfers' ranking: those with enemy divisions facing it first, by the value at risk), not
        // one the enemy's hold keeps closed; null with none.
        internal Theatre BestTheatre(string side)
        {
            if (_bestHour != _hour)
            {
                _best.Clear();
                _bestHour = _hour;
            }
            if (!_best.TryGetValue(side, out Theatre best))
                _best[side] = best = RankedNeeds(side).Select(n => n.Theatre).FirstOrDefault(t => !Held(t));
            return best;
        }

        // A port of `side`'s a division may sail from or land at: a naval base or port its side holds, its land cell its side's and supplied.
        private bool GoodPort(BaseDefinition b, string side, int me) =>
            b != null && b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == side && _f.PortCellOf(b.id) is int c && c >= 0 && _f.Owner[c] == me && _f.SupplyAt(c, me) > 0;

        // Where a division sails for in theatre `t`: the first of `to` (an entry's preference) that is a good port in it, else the best supplied
        // good port in it (then by id), else the good port nearest its line on its side's ground joined to it; `piece`: on that piece of land only
        // (-1: any). Null: none.
        private BaseDefinition LandingPort(Theatre t, List<string> to, string side, int piece = -1)
        {
            int me = _f.SideIndex(side);
            if (t == null || me == LandFronts.None)
                return null;
            bool Fits(BaseDefinition b) => GoodPort(b, side, me) && InTheatre(_f.PortCellOf(b.id), t) && (piece < 0 || _f.Comp[_f.PortCellOf(b.id)] == piece);
            foreach (string id in to ?? new List<string>())
                if (_state.Base(id) is BaseDefinition b && Fits(b))
                    return b;
            BaseDefinition inIt = _state.Definition.bases.Where(Fits).OrderByDescending(b => _f.SupplyAt(_f.PortCellOf(b.id), me)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
            if (inIt != null)
                return inIt;
            // (None in it: the good port nearest its line on ground of its side's joined to the line there; the division marches on from it.)
            var joined = new HashSet<int>(t.Cells.Where(i => _f.Owner[i] == me && (piece < 0 || _f.Comp[i] == piece)).Select(i => _f.Comp[i]));
            List<int> line = t.Cells.Where(i => _f.Owner[i] == me && _f.Contact[i]).ToList();
            if (joined.Count == 0 || line.Count == 0)
                return null;
            return _state.Definition.bases.Where(b => GoodPort(b, side, me) && joined.Contains(_f.Comp[_f.PortCellOf(b.id)]))
                .OrderBy(b => line.Min(i => Nm(i, _f.PortCellOf(b.id)))).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }


        // ((Package 5, M1; Supply.VoyagePortFor) A division at sea whose port is lost: a port of its side's most important open
        // theatre, not `fallen`. Null: none.)
        internal BaseDefinition VoyagePort(string side, string fallen) =>
            LandingPort(BestTheatre(side), null, side) is BaseDefinition b && b.id != fallen ? b : null;

        // The nearest good port on the ground of cell `at` (its own piece of land): where a division there embarks. Null: none.
        private BaseDefinition EmbarkPort(int at, string side)
        {
            int me = _f.SideIndex(side);
            if (me == LandFronts.None)
                return null;
            return _state.Definition.bases.Where(b => GoodPort(b, side, me) && _f.Comp[_f.PortCellOf(b.id)] == _f.Comp[at])
                .OrderBy(b => Nm(at, _f.PortCellOf(b.id))).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // ((Fix: both AIs send troops, an empty or new front a priority; LandBattle.Transfers.cs) New
        // divisions going by sea may land over an established beachhead of their side: one whose landing ships have unloaded (Beachhead.
        // Established), its cell held and supplied over the beach (LandFronts.BeachLine: the port of its side's nearest it with a lane). The
        // convoy sails for that port, the line's own, and the division comes ashore over the beach, as the beachhead's supply does
        // (DivisionVoyage.BeachCellId; Disembark). Chosen over a port when the beachhead's front ranks above the side's front on the ground the
        // division would otherwise reach there and lacks what it wants, and whenever there is no port to land at. A beach not established, or
        // lost meanwhile: not, or at the port as any.
        internal static bool BeachLandingOn = true;

        // An established beachhead of `side`'s in theatre `t` to land over (see above): its cell and the port its line runs from; not on the
        // piece of land `notPiece`. `rival`: the piece of land the division would reach there otherwise (-1: none): the beachhead only if its
        // front ranks above that piece's there and lacks what it wants. (-1, null): none.
        private (int Cell, BaseDefinition Port) BeachFor(Theatre t, string side, int notPiece, int rival)
        {
            int me = _f.SideIndex(side);
            if (!BeachLandingOn || !_f.SeaMoves || t == null || me == LandFronts.None || _state.Fronts.Beachheads.Count == 0)
                return (-1, null);
            List<FrontNeed> needs = null;
            foreach (Beachhead head in _state.Fronts.Beachheads)
            {
                if (head.SideId != side || !head.Established || !(_map.Cell(head.CellId) is LandCell cell) || _f.Owner[cell.Index] != me
                    || !InTheatre(cell.Index, t) || _f.Comp[cell.Index] == notPiece || _f.SupplyAt(cell.Index, me) <= 0 || !(_f.BeachLine(head).Port is BaseDefinition port))
                    continue;
                if (rival >= 0)
                {
                    needs ??= RankedNeeds(side);
                    FrontNeed beach = needs.FirstOrDefault(n => n.Theatre == t && n.Piece == _f.Comp[cell.Index]);
                    FrontNeed other = needs.FirstOrDefault(n => n.Theatre == t && n.Piece == rival);
                    if (beach == null || beach.Have >= beach.Desired - 1e-9 || other != null && other.Rank < beach.Rank)
                        continue;
                }
                return (cell.Index, port);
            }
            return (-1, null);
        }

        // A division's voyage to a beachhead (BeachFor) from the port `from`: aboard for the beachhead's line port; already at that port, over
        // the beach at the next hour (the beachhead's supply comes that way too).
        private DivisionVoyage BeachVoyage(DivisionState d, string from, string to, int cell)
        {
            var v = new DivisionVoyage { Division = d, FromBaseId = from, ToBaseId = to, BeachCellId = _map.Cells[cell].Id };
            if (from == to)
                v.Share = 1;
            _state.Fronts.Voyages.Add(v);
            return v;
        }

        // An entry's home port: its "from" while its side holds it, else its nation's main naval base its side holds, else another naval base
        // of its nation's (by id). Null: none.
        private BaseDefinition HomePort(FrontReinforcementDefinition entry)
        {
            if (_state.Base(entry.from ?? "") is BaseDefinition from && from.kind != BaseKind.AirBase && _state.OwnerOf(from.id) == entry.side)
                return from;
            return _state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && b.nation == entry.nation && _state.OwnerOf(b.id) == entry.side)
                .OrderBy(b => AI.Rhythm.MainBase(_state, b) ? 0 : 1).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // Its nation's held, supplied cell nearest `point`; -1: none.
        private int HomeCell(string nation, int me, GeoPoint point)
        {
            var tried = new List<(double Nm, int Cell)>();
            foreach (int i in HomeCells(nation))
                if (_f.Owner[i] == me)
                    tried.Add((GeoPoint.DistanceNm(_map.Cells[i].Centre, point), i));
            foreach (var (_, i) in tried.OrderBy(x => x.Nm).ThenBy(x => x.Cell))
                if (_f.SupplyAt(i, me) > 0)
                    return i;
            return -1;
        }

        // The point a division is for: its side's first line cell in theatre `t` (one of t's cells with none), else the middle of `own`'s cells.
        private GeoPoint Aim(Theatre t, LandFronts.FrontKey own, int me)
        {
            if (t != null && t.Cells.Count > 0)
                return _map.Cells[t.Cells.Where(i => _f.Owner[i] == me && _f.Contact[i]).DefaultIfEmpty(t.Cells[0]).First()].Centre;
            int middle = own.Cells.Count > 0 ? own.Cells[own.Cells.Count / 2] : 0;
            return _map.Cells[middle].Centre;
        }

        // (See the class) `d` sent on to theatre `target`: by land through its side's ground when that joins it there, else by sea from its
        // ground's nearest good port to the target's (`entry`'s "to" first). False when it can go neither way (it stays: the rear's AI may
        // move it later, Redeploy), or is there already (true).
        internal bool Travel(DivisionState d, Theatre target, FrontReinforcementDefinition entry = null)
        {
            if (d == null || target == null || !(CellOf(d) is LandCell at))
                return false;
            int me = _f.SideIndex(d.SideId), comp = _f.Comp[at.Index], line = -1;
            // ((BeachLandingOn) Its side's beachhead there ranking above the ground it would reach there and short of what it wants: by sea,
            // over the beach.)
            if (BeachFor(target, d.SideId, comp, comp) is var (beach, beachPort) && beach >= 0 && EmbarkPort(at.Index, d.SideId) is BaseDefinition embark)
            {
                d.LastTransfer = _hour;
                Sail(d, at.Index, embark, beachPort, beach);
                return true;
            }
            if (TheatreAt(at.Index) == target)
                return true;
            double best = double.MaxValue;
            foreach (int i in target.Cells)
                if (_f.Owner[i] == me && _f.Comp[i] == comp && Nm(at.Index, i) is double nm && nm < best)
                {
                    best = nm;
                    line = i;
                }
            d.LastTransfer = _hour;
            if (line >= 0)
            {
                SendTo(d, _map.Cells[line]);
                return true;
            }
            return BySea(d, at.Index, target, entry?.to, -1);
        }

        // By sea to theatre `target` (`piece`: landing on that piece of it, -1 any): marching to its embarkation port, or aboard at once there.
        private bool BySea(DivisionState d, int at, Theatre target, List<string> to, int piece)
        {
            if (!_f.SeaMoves || !(EmbarkPort(at, d.SideId) is BaseDefinition from) || !(SeaLanding(target, to, d.SideId, piece, _f.Comp[at]) is var (landing, beach) && landing != null))
                return false;
            Sail(d, at, from, landing, beach);
            return true;
        }

        // Sent to sail from `from` for `landing` (`beach` >= 0: over that beachhead, `landing` its line's port): marching to its port, or aboard.
        private void Sail(DivisionState d, int at, BaseDefinition from, BaseDefinition landing, int beach)
        {
            d.SailFrom = from.id;
            d.SailTo = landing.id;
            d.SailBeach = beach >= 0 ? _map.Cells[beach].Id : null;
            int port = _f.PortCellOf(from.id);
            if (port == at)
                Embark(d);
            else
                SendTo(d, _map.Cells[port]);
        }

        // Where a division going by sea to theatre `t` lands: a port (LandingPort; `to`, `piece` as there), or (BeachLandingOn, BeachFor) over a
        // beachhead of its side's not on `notPiece`, its port then the beachhead line's. (null, -1): neither.
        private (BaseDefinition Port, int Beach) SeaLanding(Theatre t, List<string> to, string side, int piece, int notPiece = -1)
        {
            BaseDefinition landing = LandingPort(t, to, side, piece);
            var (beach, line) = BeachFor(t, side, notPiece, landing != null ? _f.Comp[_f.PortCellOf(landing.id)] : -1);
            return beach >= 0 ? (line, beach) : (landing, -1);
        }

        // The divisions whose march to their port is over (or ended short): aboard, for SailTo; their ports no longer good, not.
        private void Embarking()
        {
            foreach (DivisionState d in _state.Fronts.Divisions.Where(d => d.SailTo != null && d.MarchTo == null && d.MovingTo == null).ToList())
            {
                int me = _f.SideIndex(d.SideId);
                // ((Package 5, S2) Aboard only at its port's cell (its march ends there, March); a march ended short of it: sent
                // again while the way is open (the next hour's march), else it stays ashore.)
                // ((BeachLandingOn) For a beachhead: its line's port need only be its side's, on the land map or off it.)
                bool landing = d.SailBeach != null ? _state.OwnerOf(d.SailTo) == d.SideId : GoodPort(_state.Base(d.SailTo), d.SideId, me);
                if (GoodPort(_state.Base(d.SailFrom ?? ""), d.SideId, me) && landing)
                {
                    int port = _f.PortCellOf(d.SailFrom);
                    if (CellOf(d) is LandCell at && at.Index == port)
                        Embark(d);
                    else if (CellOf(d) is LandCell from && _f.Comp[from.Index] == _f.Comp[port] && (_hour - d.LastTransfer).TotalHours < TransferKeepHours)
                        SendTo(d, _map.Cells[port]);
                    else
                        d.SailFrom = d.SailTo = d.SailBeach = null;
                }
                else
                    d.SailFrom = d.SailTo = d.SailBeach = null;
            }
        }

        // A division off the map and aboard (FrontState.Voyages): AI/TroopConvoys sails its convoy at the land war's hour.
        private void Embark(DivisionState d)
        {
            if (CellOf(d) is LandCell cell)
            {
                _at[cell.Index]?.Remove(d);
                _vacated.Add(cell.Index);
            }
            _state.Fronts.Divisions.Remove(d);
            _engaged.Remove(d);
            foreach (Theatre t in Theatres)
                t.Divisions.Remove(d);
            EndMarch(d);
            d.MovingTo = d.Attacking = d.ExploitTo = d.GuardOf = d.SectorCentre = null;
            if (d.SailBeach != null && _map.Cell(d.SailBeach) is LandCell beach)
                BeachVoyage(d, d.SailFrom, d.SailTo, beach.Index);
            else
                _state.Fronts.Voyages.Add(new DivisionVoyage { Division = d, FromBaseId = d.SailFrom, ToBaseId = d.SailTo });
            d.SailFrom = d.SailTo = d.SailBeach = null;
        }

        // The divisions whose convoy came in (DivisionVoyage.Share: what of its merchants did; dispersed or unable to sail: whole, at its own
        // port), ashore at the hour at its port: into the port's theatre's main supplied group when it has one, else at the port; its strength
        // that share of what it was. A port lost meanwhile: back to its own port if its side still holds that, else it waits.
        private void Disembark()
        {
            foreach (DivisionVoyage v in _state.Fronts.Voyages.Where(v => v.Share >= 0).ToList())
            {
                DivisionState d = v.Division;
                int me = _f.SideIndex(d.SideId), port = _f.PortCellOf(v.ToBaseId);
                // ((BeachLandingOn) For a beachhead still its side's, established and supplied: ashore over the beach, in its theatre. Gone or
                // no longer so: at the port as any.)
                if (v.BeachCellId != null)
                {
                    if (_map.Cell(v.BeachCellId) is LandCell beach && _f.Owner[beach.Index] == me && _f.SupplyAt(beach.Index, me) > 0
                        && _state.Fronts.Beachheads.Any(h => h.CellId == beach.Id && h.SideId == d.SideId && h.Established))
                    {
                        _state.Fronts.Voyages.Remove(v);
                        d.Strength = Math.Max(0, Math.Min(100, d.Strength * v.Share));
                        d.CellId = beach.Id;
                        if (d.Strength < DestroyedBelow)
                        {
                            _f.Destroyed(d, "lost at sea");
                            continue;
                        }
                        d.LastTransfer = _hour;
                        Ashore(d, beach.Index, TheatreAt(beach.Index));
                        continue;
                    }
                    v.BeachCellId = null;
                }
                // ((Package 5, S1) In a port off the land map (its home, Norfolk or Halifax, the convoy back there): it sails again
                // from there for a port of its side's most important front VoyageRetryHours on; its sailings all refused, or that port no longer
                // its side's, it is struck off, told.)
                if (port < 0)
                {
                    if (_hour < v.SailAfter)
                        continue;
                    BaseDefinition atPort = _state.Base(v.ToBaseId);
                    if (v.Tries >= VoyageTries || atPort == null || _state.OwnerOf(atPort.id) != d.SideId || d.Strength * v.Share < DestroyedBelow)
                    {
                        _state.Fronts.Voyages.Remove(v);
                        string why = $"stranded at {atPort?.name ?? v.ToBaseId}, no way to the front";
                        _f.Destroyed(d, why);
                        if (_state.IsPlayerSide(d.SideId))
                            _state.Tell(d.SideId, $"The {d.Name} is struck off: {why}.", MessageKind.Battle, MessageLevel.Notice, atPort != null ? _state.Position(atPort) : (GeoPoint?)null);
                        continue;
                    }
                    if (!(VoyagePort(d.SideId, null) is BaseDefinition landing))
                    {
                        v.SailAfter = _hour.AddHours(VoyageRetryHours);
                        continue;
                    }
                    d.Strength = Math.Max(0, Math.Min(100, d.Strength * v.Share));
                    v.FromBaseId = atPort.id;
                    v.ToBaseId = landing.id;
                    v.Share = -1;
                    v.GroupId = 0;
                    v.SailAfter = _hour.AddHours(VoyageRetryHours);
                    continue;
                }
                if (_f.Owner[port] != me)
                {
                    if (v.ToBaseId != v.FromBaseId && _f.PortCellOf(v.FromBaseId) is int home && home >= 0 && _f.Owner[home] == me)
                        v.ToBaseId = v.FromBaseId;
                    continue;
                }
                _state.Fronts.Voyages.Remove(v);
                d.Strength = Math.Max(0, Math.Min(100, d.Strength * v.Share));
                if (d.Strength < DestroyedBelow)
                {
                    d.CellId = _map.Cells[port].Id;
                    _f.Destroyed(d, "lost at sea");
                    continue;
                }
                Theatre t = TheatreAt(port);
                List<int> entries = t == null ? null : ArrivalEntries(t, d.SideId, out double supply) is List<int> e && supply > 0 && e.Any(i => _f.Comp[i] == _f.Comp[port]) ? e : null;
                int at = entries != null ? ArrivalCell(t, d.SideId, entries) : port;
                d.CellId = _map.Cells[at].Id;
                // ((The openings harness: divisions landed were sent on again at once) Moved as it comes ashore: no transfer for
                // LandBattle.TransferKeepHours from then, as after any march.)
                d.LastTransfer = _hour;
                Ashore(d, at, entries != null ? t : null);
                // (Ashore short of a front: on by land to its side's most important one.)
                if (entries == null)
                    Travel(d, BestTheatre(d.SideId));
            }
        }
    }
}
