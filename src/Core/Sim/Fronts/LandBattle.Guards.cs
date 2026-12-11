using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Front AI FA5) Capitals and big ports off the fronts held by real divisions: a post is a capital
    // (CapitalGuard divisions) or a port worth GuardPortValue on the objectives' scale (PortGuard), off every front. The rear fills them, the fronts having been
    // served first (Redeploy): territorials and infantry, the most worn first, then the nearest, joined by land. They are placed at a new game's start and march
    // there after. A post inside a front is dropped and its guard joins that front. A front short of its thin line with no rear left takes guards back, the least
    // valuable post first, capitals last. A guard within GuardCallCells of an enemy beachhead goes for it, and back to its post once none is near.
    // (A port taken from the sea counts as a beachhead here for PortLandingHours.)
    internal sealed partial class LandBattle
    {
        public const int CapitalGuard = 3, PortGuard = 1, GuardCallCells = 8;
        public const double GuardPortValue = 30, GuardKeepValue = 25;
        // (A port taken from the sea calls the guards as a beachhead does, this long after it was taken (two
        // days; a beachhead stands until it is joined to its side's supply, which a port is at once) and while its side holds the cell.)
        public const double PortLandingHours = 48;

        // (The enemy landings guards answer: the beachheads, and the ports taken from the sea lately (pruned here).)
        private List<(string CellId, string SideId)> Landings()
        {
            List<PortLanding> ports = _state.Fronts.PortLandings;
            if (ports.Count > 0)
                ports.RemoveAll(p => (_state.Now - p.At).TotalHours >= PortLandingHours || _map.Cell(p.CellId) is not LandCell at || _f.Owner[at.Index] != (byte)_f.SideIndex(p.SideId));
            var all = new List<(string, string)>(_state.Fronts.Beachheads.Count + ports.Count);
            // ((1.0.3, C4) Not a supply harbour: no landing, the ground was its side's already.)
            foreach (Beachhead head in _state.Fronts.Beachheads)
                if (!head.Harbour)
                    all.Add((head.CellId, head.SideId));
            foreach (PortLanding port in ports)
                all.Add((port.CellId, port.SideId));
            return all;
        }

        // (The tests and the measurements) No guards: the rear as before FA5.
        internal bool GuardsOff;

        private List<int> _capitalCells, _portCells;

        private void KnowPlaces()
        {
            if (_capitalCells != null)
                return;
            var capitals = new HashSet<string>(_state.Definition.AllKeyCities().Where(c => c.Tier == KeyCityDefinition.Capital).Select(c => c.name));
            _capitalCells = _map.Cells.Where(c => c.Cities.Any(capitals.Contains)).Select(c => c.Index).ToList();
            _portCells = _map.Cells.Where(c => c.BaseIds.Any(id => _state.Definition.Base(id) is BaseDefinition b && (b.kind == BaseKind.NavalBase || b.kind == BaseKind.Port))).Select(c => c.Index).ToList();
        }

        // A side's posts now, capitals first, then by value: its own cells off every front. (A port already guarded keeps its post down to GuardKeepValue: its worth moves with its lane.)
        internal List<(int Cell, double Wanted, double Value, bool Capital)> PostsOf(string side)
        {
            KnowPlaces();
            byte me = (byte)_f.SideIndex(side);
            var guarded = new HashSet<string>(_state.Fronts.Divisions.Where(d => d.SideId == side && d.GuardOf != null).Select(d => d.GuardOf), StringComparer.Ordinal);
            var posts = new List<(int Cell, double Wanted, double Value, bool Capital)>();
            foreach (int cell in _capitalCells)
                if (_f.Owner[cell] == me && TheatreAt(cell) == null)
                    posts.Add((cell, CapitalGuard, ValueOf(cell), true));
            foreach (int cell in _portCells)
                if (_f.Owner[cell] == me && TheatreAt(cell) == null && !_capitalCells.Contains(cell))
                {
                    double value = ValueOf(cell);
                    if (value >= (guarded.Contains(_map.Cells[cell].Id) ? GuardKeepValue : GuardPortValue) - 1e-9)
                        posts.Add((cell, PortGuard, value, false));
                }
            return posts.OrderByDescending(p => p.Capital).ThenByDescending(p => p.Value).ThenBy(p => p.Cell).ToList();
        }

        // Every TransferHours, after the fronts' own calls on the rear; at the start of a new game, placed there at once.
        private void UpdateGuards(bool placeNow = false)
        {
            if (GuardsOff)
                return;
            foreach (string side in _sides)
            {
                List<(int Cell, double Wanted, double Value, bool Capital)> posts = PostsOf(side);
                var live = new HashSet<string>(posts.Select(p => _map.Cells[p.Cell].Id), StringComparer.Ordinal);
                List<DivisionState> mine = _state.Fronts.Divisions.Where(d => d.SideId == side).ToList();
                foreach (DivisionState d in mine)
                    // (A guard cut off from its post by land can't get back to it: the post is filled from the rear on its side.)
                    if (d.GuardOf != null && (!live.Contains(d.GuardOf) || d.CellId != d.GuardOf && CellOf(d) is LandCell away && _map.Cell(d.GuardOf) is LandCell standing && _f.Comp[away.Index] != _f.Comp[standing.Index]))
                    {
                        // ((A march to a post that's gone ends where it is.)
                        if (d.MarchTo == d.GuardOf)
                            EndMarch(d);
                        d.GuardOf = null;
                    }
                foreach (var post in posts)
                {
                    string id = _map.Cells[post.Cell].Id;
                    double standing = mine.Where(d => d.GuardOf == id).Sum(Size);
                    if (standing >= post.Wanted - 1e-9)
                        continue;
                    foreach (DivisionState d in mine.Where(d => FreeToGuard(d, post.Cell))
                                 .OrderBy(d => d.Territorial ? 0 : 1).ThenBy(d => Math.Floor(d.Strength / ReserveBand)).ThenBy(d => Nm(CellOf(d).Index, post.Cell)).ThenBy(d => d.Id, StringComparer.Ordinal).ToList())
                    {
                        if (standing >= post.Wanted - 1e-9)
                            break;
                        d.GuardOf = id;
                        standing += Size(d);
                        if (CellOf(d).Index == post.Cell)
                            continue;
                        if (placeNow)
                            Place(d, _map.Cells[post.Cell]);
                        else
                            SendTo(d, _map.Cells[post.Cell]);
                    }
                }
                // ((Back to their posts, those a landing called away and no landing holds any more.)
                foreach (DivisionState d in mine)
                    if (d.GuardOf != null && d.MarchTo == null && d.MovingTo == null && d.Attacking == null && d.CellId != d.GuardOf && _map.Cell(d.GuardOf) is LandCell post && !LandingNear(CellOf(d)?.Index ?? post.Index, side))
                        SendTo(d, post);
            }
        }

        // Rear, unassigned, a territorial or infantry (no armour, mechanised, marines or airborne), on land joined to the post.
        private bool FreeToGuard(DivisionState d, int post) =>
            d.GuardOf == null && (d.Territorial || d.Type == "infantry") && d.MovingTo == null && d.MarchTo == null && d.Attacking == null && CellOf(d) is LandCell at && TheatreAt(at.Index) == null && _f.Comp[at.Index] == _f.Comp[post];

        // The cells within GuardCallCells of an enemy beachhead on a side's land.
        internal HashSet<int> NearBeachheads(string side)
        {
            var near = new HashSet<int>();
            foreach (var (cellId, sideId) in Landings())
                if (sideId != side && _map.Cell(cellId) is LandCell at)
                    near.UnionWith(ReachOf(at.Index));
            return near;
        }

        // The cells within GuardCallCells of one beachhead (each counted on its own: a second one inside the first's reach still reaches as far on its far side).
        private HashSet<int> ReachOf(int head)
        {
            var seen = new HashSet<int> { head };
            var ring = new List<int> { head };
            for (int hop = 0; hop < GuardCallCells; hop++)
            {
                var next = new List<int>();
                foreach (int c in ring)
                    foreach (int x in _f.Next[c])
                        if (seen.Add(x))
                            next.Add(x);
                ring = next;
            }
            return seen;
        }

        private bool LandingNear(int cell, string side) => _state.Fronts.Beachheads.Count + _state.Fronts.PortLandings.Count > 0 && NearBeachheads(side).Contains(cell);

        // Each hour with a beachhead down: the guards at their posts within reach go for it.
        internal void CallGuards()
        {
            if (GuardsOff || _state.Fronts.Beachheads.Count + _state.Fronts.PortLandings.Count == 0)
                return;
            List<(string CellId, string SideId)> landings = Landings();
            foreach (string side in _sides)
            {
                byte me = (byte)_f.SideIndex(side);
                // (And the ports taken from the sea lately: Landings.)
                List<(int Head, HashSet<int> Reach)> heads = landings.Where(h => h.SideId != side && _map.Cell(h.CellId) != null)
                    .Select(h => (_map.Cell(h.CellId).Index, ReachOf(_map.Cell(h.CellId).Index))).ToList();
                if (heads.Count == 0)
                    continue;
                foreach (DivisionState d in _state.Fronts.Divisions.Where(d => d.SideId == side && d.GuardOf != null && d.CellId == d.GuardOf && d.MarchTo == null && d.MovingTo == null).ToList())
                {
                    if (CellOf(d) is not LandCell at)
                        continue;
                    // (Only the landings within its reach: another on the same land further off isn't its to go for.)
                    List<(int Head, HashSet<int> Reach)> mine = heads.Where(h => h.Reach.Contains(at.Index)).ToList();
                    if (mine.Count == 0)
                        continue;
                    // (The line nearest such a landing, not another front's that happens to be within reach.)
                    int best = -1;
                    double closest = double.MaxValue;
                    foreach (int c in mine.SelectMany(h => h.Reach).Distinct().OrderBy(c => c))
                    {
                        if (_f.Owner[c] != me || !_f.Contact[c] || _f.Comp[c] != _f.Comp[at.Index] || c == at.Index)
                            continue;
                        double nm = mine.Min(h => Nm(c, h.Head));
                        if (nm < closest - 1e-9)
                        {
                            closest = nm;
                            best = c;
                        }
                    }
                    if (best >= 0)
                        SendTo(d, _map.Cells[best]);
                }
            }
        }

        // (LandFronts, a new game's first hour) The posts filled at once.
        internal void PlaceGuards() => UpdateGuards(placeNow: true);

        // A guard's post's worth to the front that would take it back: the least valuable first, capitals last.
        private double PostWorth(DivisionState d)
        {
            KnowPlaces();
            if (!(_map.Cell(d.GuardOf) is LandCell post))
                return 0;
            return (_capitalCells.Contains(post.Index) ? 1000 : 0) + ValueOf(post.Index);
        }
    }
}
