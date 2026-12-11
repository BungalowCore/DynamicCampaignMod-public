using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.3, C4) The supply harbour: a temporary supply port, like a beach landing, that supplies stranded troops over the shore from a
    // supply line from a friendly port, given as an order. The rules:
    // - THE ORDER: the group's own right-click menu, Logistics, "Set up a supply harbour (8 h, 200 points)", taking the nearest
    //   coast that qualifies (HarbourSite), greyed with its reason. (An Admiralty order as its trigger was dropped; a 48 h wait between
    //   harbours keeps it from being repeated.)
    // - THE WAIT (48 h): HarbourWaitHours after a harbour is ordered (its points paid), the side orders no other anywhere
    //   (FrontState.HarbourWait); that harbour broken off and refunded clears it (the refund undoes the order).
    // - SHIPS (landing or supply ships, oilers too): a group with landing ships (LiftOf), or any replenishment ship (campaign.json
    //   "replenishment": the AO, AOE, AE). HarbourShip.
    // - WHERE (only where cut off): a coast cell the side holds whose land group is cut off (LandFronts.CutOff: no land source, no port of
    //   ours serving it), our divisions in that group, no beachhead or harbour of ours already in it, with a beach of navigable water by its land
    //   (BeachOf): PocketRefused, PocketCoasts.
    // - COST (time and points): HarbourUnloadHours of unloading off its beach (a beach's 8 h) and HarbourPoints, paid at the order
    //   (Missions.SupplyHarbour), given back if it is broken off before it is set up (HarbourStep: another order, a lost battle, the group in port,
    //   merged or sunk, its landing and replenishment ships gone, driven off its beach; the cell lost or joined to our supply meanwhile, or no
    //   troops of ours left in the pocket: FrontOutcomes.Beachheads, SetUp).
    // - LASTS (until the land is lost): kept as a FrontState.Beachheads record (Beachhead.Harbour), so once set up it is supplied over the
    //   shore exactly as an established beachhead (LandFronts.GroupSupply and BeachLine: BeachShare of the nearest friendly port's lane) and ends
    //   as one does (FrontOutcomes.Beachheads): when the enemy takes the cell, or when its ground is joined to our supply (a port or land link:
    //   then it is no longer needed; the design's "until the land is lost or a port links up").
    // - TROOPS (troops too): once set up, a landing group with battalions may reinforce the pocket through it (Missions.LandBeach, 8 h as at
    //   a beachhead); before, no landing goes there (BeachRefused).
    // - WHO (player only): Missions.SupplyHarbour refuses any side but the player's; no AI code gives it.
    // Nothing per step but the few records' checks (HarbourStep, from FrontOutcomes.Beachheads); the pockets are looked for when a menu opens.
    internal sealed partial class Invasions
    {
        // (Time and points: 8 h of unloading + 200 points; a 48 h wait between harbours.)
        public const int HarbourPoints = 200;
        public const double HarbourUnloadHours = BeachUnloadHours, HarbourWaitHours = 48;

        // (The cells of a pocket looked at for a beach, the nearest first: BeachOf is a raster search.)
        private const int HarbourTries = 12;

        // ((Landing or supply ships, oilers too) A ship that can set up a supply harbour: a landing ship, or any
        // replenishment ship.
        public bool HarbourShip(Hull ship) =>
            ship != null && (LiftOf(ship) > 0 || Replenishment.Capacity(_state.Definition, ship.UnitIni) != null);

        public bool HarbourShips(TaskForce group) => group != null && group.Ships.Any(HarbourShip);

        // Its ships' kind for the texts: "landing ships", "replenishment ships", "landing and replenishment ships".
        public string HarbourShipsWord(TaskForce group)
        {
            bool landing = group.Ships.Any(s => LiftOf(s) > 0), supply = group.Ships.Any(s => LiftOf(s) <= 0 && HarbourShip(s));
            return landing && supply ? "landing and replenishment ships" : landing ? "landing ships" : "replenishment ships";
        }

        // ((A 48 h wait before a new floating harbour) Hours before `side` may order its next harbour (0: now).
        public double HarbourWaitLeft(string side) =>
            side != null && _state.Fronts.HarbourWait.TryGetValue(side, out DateTime next) && next > _state.Now ? (next - _state.Now).TotalHours : 0;

        // Our troops' land groups on `side`'s ground, and those already fed or being fed over the beach (a beachhead or harbour of ours in them).
        private (HashSet<int> Troops, HashSet<int> Served) PocketSets(string side)
        {
            int me = Fronts.SideIndex(side);
            Fronts.Relabel();
            var troops = new HashSet<int>();
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.SideId == side && Fronts.Map.Cell(d.CellId) is LandCell at && Fronts.Owner[at.Index] == me)
                    troops.Add(Fronts.Comp[at.Index]);
            var served = new HashSet<int>();
            foreach (Beachhead head in _state.Fronts.Beachheads)
                if (head.SideId == side && Fronts.Map.Cell(head.CellId) is LandCell at && Fronts.Owner[at.Index] == me)
                    served.Add(Fronts.Comp[at.Index]);
            return (troops, served);
        }

        private const string OnlyCutOff = "Only off a coast our side holds whose troops have no supply link: ";

        // ((Only where cut off) Whether a harbour may go on `cell` for `side`: null, else why not.
        // The beach is not looked for here (PocketCoasts).
        public string PocketRefused(LandCell cell, string side) => Fronts?.On == true && cell != null ? PocketRefused(cell, side, PocketSets(side)) : "No land war in this campaign.";

        private string PocketRefused(LandCell cell, string side, (HashSet<int> Troops, HashSet<int> Served) sets)
        {
            string near = At(BeachName(cell));
            int me = Fronts.SideIndex(side);
            if (!cell.Coast)
                return $"The land {near} has no coast.";
            if (Fronts.Owner[cell.Index] != me)
                return $"The land {near} is no longer ours.";
            int comp = Fronts.Comp[cell.Index];
            if (!sets.Troops.Contains(comp))
                return OnlyCutOff + $"none of our troops is left {near}.";
            if (!Fronts.CutOff(cell.Index, me))
                return OnlyCutOff + $"our troops {near} are linked to our lines.";
            if (sets.Served.Contains(comp))
                return OnlyCutOff + $"our troops {near} have a beachhead or supply harbour already.";
            return null;
        }

        // The pockets a harbour may go to now (PocketRefused null, the beach not yet looked for), each its qualifying coast cells nearest `from`
        // first (HarbourTries at most), the nearest pockets first. Looked for when a menu opens, never each step.
        private List<List<LandCell>> PocketCoasts(string side, GeoPoint from)
        {
            var sets = PocketSets(side);
            int me = Fronts.SideIndex(side);
            var byPocket = new Dictionary<int, List<(LandCell Cell, double Nm)>>();
            foreach (LandCell cell in Fronts.Map.Cells)
            {
                if (!cell.Coast || Fronts.Owner[cell.Index] != me || !sets.Troops.Contains(Fronts.Comp[cell.Index]) || sets.Served.Contains(Fronts.Comp[cell.Index]))
                    continue;
                if (!Fronts.CutOff(cell.Index, me))
                    continue;
                int comp = Fronts.Comp[cell.Index];
                if (!byPocket.TryGetValue(comp, out var cells))
                    byPocket[comp] = cells = new List<(LandCell, double)>();
                cells.Add((cell, GeoPoint.DistanceNm(from, cell.Centre)));
            }
            return byPocket.Values.Select(cells => cells.OrderBy(c => c.Nm).ThenBy(c => c.Cell.Id, StringComparer.Ordinal).Take(HarbourTries).ToList())
                .OrderBy(cells => cells[0].Nm).ThenBy(cells => cells[0].Cell.Id, StringComparer.Ordinal)
                .Select(cells => cells.Select(c => c.Cell).ToList()).ToList();
        }

        // ((Only where cut off; the nearest coast cell that qualifies is picked) Where `group`
        // would set up a supply harbour: the nearest coast cell of its side's whose troops are cut off (PocketCoasts, the beach looked for in that
        // order and the first found taken), its beach; or why not (the greyed entry's tooltip: no
        // cut-off coast with navigable water when there are cut-off coasts, else said of the nearest coast of ours with troops). The wait and the
        // points are not looked at here (HarbourRefused).
        public (LandCell Cell, GeoPoint Beach, string Refused) HarbourSite(TaskForce group)
        {
            if (Fronts?.On != true || Fronts.Map == null)
                return (null, default, "No land war in this campaign.");
            if (group.Convoy != null)
                return (null, default, $"{group.Name} is a convoy.");
            if (!_state.IsPlayerSide(group.SideId))
                return (null, default, "Only the player sets up a supply harbour.");
            if (!HarbourShips(group))
                return (null, default, $"{group.Name} has no landing ships nor replenishment ships: only they can set up a supply harbour.");
            List<List<LandCell>> pockets = PocketCoasts(group.SideId, group.Position);
            foreach (List<LandCell> cells in pockets)
                foreach (LandCell cell in cells)
                    if (BeachOf(cell, cell.Centre) is (GeoPoint beach, GeoPoint _))
                        return (cell, beach, null);
            if (pockets.Count > 0)
                return (null, default, OnlyCutOff + "none of our cut-off coasts has navigable water by its land.");
            // (None: the reason, said of the nearest coast of ours whose land group holds our troops.)
            var sets = PocketSets(group.SideId);
            int me = Fronts.SideIndex(group.SideId);
            LandCell nearest = Fronts.Map.Cells.Where(c => c.Coast && Fronts.Owner[c.Index] == me && sets.Troops.Contains(Fronts.Comp[c.Index]))
                .OrderBy(c => GeoPoint.DistanceNm(group.Position, c.Centre)).ThenBy(c => c.Id, StringComparer.Ordinal).FirstOrDefault();
            if (nearest == null)
                return (null, default, OnlyCutOff + "none of our troops holds a coast.");
            return (null, default, PocketRefused(nearest, group.SideId, sets) ?? $"The land {At(BeachName(nearest))} has no navigable water by its coast.");
        }

        // (The order's refusal, the wait and the points included: "Next supply harbour in 31 h"; "Not enough points: 200 needed (you have 140)."
        // The greyed entry's texts.)
        public string HarbourRefused(TaskForce group) => HarbourRefused(group, HarbourSite(group).Refused);

        public string HarbourRefused(TaskForce group, string siteRefused)
        {
            if (siteRefused != null)
                return siteRefused;
            double wait = HarbourWaitLeft(group.SideId);
            if (wait > 0)
                return $"Next supply harbour in {Math.Max(1, Math.Ceiling(wait - 1e-9)):0} h: one every {HarbourWaitHours:0} h.";
            int points = _state.PointsOf(group.SideId);
            return points < HarbourPoints ? $"Not enough points: {HarbourPoints} needed (you have {points})." : null;
        }

        // The port that would feed a harbour on `cell` (LandFronts.BeachLine, a beachhead's): null with none.
        public BaseDefinition HarbourPort(LandCell cell, string side) => Fronts?.BeachLine(new Beachhead { CellId = cell?.Id, SideId = side }).Port;

        // A group, at sea or in port (CampaignState.Mover finds only those at sea); null once gone (sunk, merged, decommissioned).
        private static TaskForce GroupOf(CampaignState state, int id) => state.TaskForces.FirstOrDefault(t => t.Id == id);

        // A harbour of ours not yet set up: its record (null: none for that group).
        public Beachhead HarbourOf(TaskForce group) =>
            group == null || _state.Fronts.Beachheads.Count == 0 ? null : _state.Fronts.Beachheads.FirstOrDefault(h => h.Harbour && !h.Established && h.HarbourGroupId == group.Id);

        // The group unloading for a harbour not yet set up (its SupplyHarbour mission on the cell, HoldSince set): null while it sails, or none.
        public static TaskForce HarbourUnloader(CampaignState state, Beachhead head)
        {
            if (head == null || !head.Harbour || head.Established)
                return null;
            TaskForce group = GroupOf(state, head.HarbourGroupId);
            return group != null && group.AtSea && group.Mission?.Kind == MissionKind.SupplyHarbour && group.Mission.CellId == head.CellId && group.Mission.HoldSince != null
                ? group : null;
        }

        // Whether a record is shown as ours on the map, in Fronts and in the readout: a beachhead always; a harbour once its group unloads there.
        public static bool Shown(CampaignState state, Beachhead head) => !head.Harbour || head.Established || HarbourUnloader(state, head) != null;

        // ((Paid at the order, refunded if the unloading is broken off) Each step, from
        // FrontOutcomes.Beachheads after the records' own checks (their cell lost or linked: broken off there first, one message): each harbour of
        // ours not yet set up whose group no longer has its order (another order, in port, sunk), lost its landing and replenishment ships, or was
        // driven out of reach of its beach while unloading (a battle's retreat), given up with its points back; one whose group is done unloading
        // set up (its line over the shore from now on, the group free, told).
        public void HarbourStep()
        {
            if (_state.Fronts.Beachheads.Count == 0)
                return;
            foreach (Beachhead head in _state.Fronts.Beachheads.Where(h => h.Harbour && !h.Established).ToList())
            {
                TaskForce group = GroupOf(_state, head.HarbourGroupId);
                if (group == null)
                {
                    BreakOff(head, "its group is gone", MessageLevel.Alert);
                    continue;
                }
                GroupMission m = group.Mission;
                if (!group.AtSea)
                    BreakOff(head, $"{group.Name} is in port", MessageLevel.Notice);
                else if (m?.Kind != MissionKind.SupplyHarbour || m.CellId != head.CellId)
                    BreakOff(head, m == null ? $"{group.Name} gave up its order" : $"{group.Name} was given other orders", MessageLevel.Notice);
                else if (!HarbourShips(group))
                    BreakOff(head, $"{group.Name} has no landing or replenishment ships left", MessageLevel.Alert);
                else if (m.HoldSince is DateTime since && !InBeachReach(group, m.Point))
                    BreakOff(head, $"{group.Name} was driven off the coast", MessageLevel.Alert);
                else if (m.HoldSince is DateTime begun && (_state.Now - begun).TotalHours >= HarbourUnloadHours - 1e-9)
                    SetUp(head, group);
            }
        }

        // A harbour not yet set up given up: its record gone, its points back and the side's wait with them, its group's order over (if it still
        // has it), told once; `level` Notice where the player's own order ended it, Alert where something else did.
        public void BreakOff(Beachhead head, string why, MessageLevel level = MessageLevel.Alert)
        {
            BreakOff(_state, head, why, level, Fronts?.Map?.Cell(head.CellId)?.Centre);
            Fronts?.ForgetPortValues();
        }

        // (The same from the state alone: a group merged into another, Orders.Regrouped; `at` the map position told when its group is gone.)
        // ((The 48 h wait is cleared by a refund) The refund undoes the order: the side's wait cleared, its next harbour free at
        // once; (only while the wait is still the one this harbour set (HarbourWaitUntil): one ordered since keeps its own.)
        internal static void BreakOff(CampaignState state, Beachhead head, string why, MessageLevel level, GeoPoint? at)
        {
            if (!state.Fronts.Beachheads.Remove(head))
                return;
            bool refunded = head.HarbourPaid > 0;
            if (refunded)
            {
                state.Points[head.SideId] = state.PointsOf(head.SideId) + head.HarbourPaid;
                if (head.HarbourWaitUntil is DateTime set && state.Fronts.HarbourWait.TryGetValue(head.SideId, out DateTime wait) && wait == set)
                    state.Fronts.HarbourWait.Remove(head.SideId);
            }
            TaskForce group = GroupOf(state, head.HarbourGroupId);
            if (group != null && group.Mission?.Kind == MissionKind.SupplyHarbour && group.Mission.CellId == head.CellId)
                group.Mission = null;
            state.Tell(head.SideId, $"The supply harbour {At(head.Name)} is broken off: {why}." + (refunded ? $" Its {head.HarbourPaid} points are refunded." : ""),
                       MessageKind.Landing, level, group?.Position ?? at, group?.Id ?? 0);
            head.HarbourPaid = 0;
            head.HarbourWaitUntil = null;
        }

        // ((Merged away, Orders.Regrouped) Its group's ships gone into another: the harbour it was setting up broken off, said so.
        internal static void Regrouped(CampaignState state, TaskForce gone, TaskForce into)
        {
            if (state.Fronts.Beachheads.Count == 0)
                return;
            foreach (Beachhead head in state.Fronts.Beachheads.Where(h => h.Harbour && !h.Established && h.HarbourGroupId == gone.Id).ToList())
                BreakOff(state, head, $"{gone.Name} was merged into {into.Name}", MessageLevel.Notice, into.Position);
        }

        // Its group done unloading: the harbour set up (its cell still ours, cut off, our troops still in the pocket: else broken off, one message),
        // supplied over the shore from now on as an established beachhead, the group free.
        private void SetUp(Beachhead head, TaskForce group)
        {
            LandCell cell = Fronts.Map.Cell(head.CellId);
            if (cell == null || Fronts.OwnerOf(cell) != head.SideId)
            {
                BreakOff(head, "the land there is lost");
                return;
            }
            if (Fronts.BeachheadSupply(head).Linked)
            {
                BreakOff(head, "our troops there are joined to our supply again, so it is no longer needed", MessageLevel.Notice);
                return;
            }
            // (No troops of ours left in the pocket: nothing to supply.)
            if (!PocketSets(head.SideId).Troops.Contains(Fronts.Comp[cell.Index]))
            {
                BreakOff(head, "none of our troops is left there, so it is no longer needed", MessageLevel.Notice);
                return;
            }
            head.Established = true;
            head.LandedAt = _state.Now;
            head.HarbourPaid = 0;
            head.HarbourGroupId = 0;
            head.HarbourWaitUntil = null;
            group.Mission = null;
            Fronts.ForgetPortValues();
            Fronts.ForgetGroups();
            var (port, value) = Fronts.BeachLine(head);
            string line = port == null ? ", but no port of ours has a sea lane to feed it yet: it supplies our troops there once one has"
                : $": our troops there are supplied over the shore from {port.name}, {100 * LandFronts.BeachShare:0} % of its lane's quality ({100 * value:0} % now)";
            _state.Tell(group.SideId, $"{group.Name} has set up a supply harbour {At(head.Name)}{line}, until the land is lost or a port links up. Its ships are free.",
                        MessageKind.Landing, MessageLevel.Notice, cell.Centre, group.Id);
        }
    }
}
