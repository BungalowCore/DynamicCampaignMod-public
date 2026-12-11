using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.1 package 7, item 8) The state of one of our beachheads as the map marks it.
    internal enum OurBeachState
    {
        // "Unloading until 06:00Z (4 h 40 min)": its landing ships unloading over the beach; no line yet.
        Unloading,
        // "From Sasebo · 54 %": established, supplied over the beach, its port's lane secure (blue).
        Supplied,
        // "From Sasebo · 32 %": its port's lane contested or interdicted (amber box, the lane's amber or orange line).
        Strained,
        // "No supply: line cut": its port's lane delivers nothing (amber box, the orange line crossed); or no port with a lane (no line).
        Cut,
    }

    // (Item 8) One of our beachheads' marker: where, its name and box, its state, the port feeding it (the line over the beach), the game's
    // tooltip; a click opens Fronts on its row (Key, FrontsList's "b:<cell>").
    internal sealed class OurBeachMark
    {
        public string Key, CellId, Label, Box, Name, Tip;
        public OurBeachState State;
        public GeoPoint At;
        public GeoPoint? From;
        public LaneCondition Lane = LaneCondition.Secure;
        public DateTime? Unloads;
    }

    // ((1.0.1 package 7, item 8) Our beachheads on the campaign map, from what LandFronts.BeachLine and BeachheadSupply
    // already work out (no new rule, no save data): each of the player's side's FrontState.Beachheads its side still holds and not yet joined
    // to our lines by land (once joined the land war's supply takes over, and its marker goes). Unloading until its landing ships have
    // unloaded (EnemyBeachheads.UnloadedAt), no line; established, the line over the beach from the port feeding it, coloured as that port's
    // lane is drawn (Lanes.ConditionOf its quality), its box the share that gets through (BeachShare of the lane's quality); a lane delivering
    // nothing: "No supply: line cut". Read only; made on change by the map layer (Sign), nothing per frame.
    // ((1.0.3, C4) Our supply harbours too, the same records (Beachhead.Harbour): marked once their group unloads, HarbourMarkOf.)
    internal static class OurBeachheads
    {
        public static List<OurBeachMark> Marks(CampaignSim sim, string viewer)
        {
            var marks = new List<OurBeachMark>();
            CampaignState state = sim.State;
            LandFronts fronts = sim.Fronts;
            if (fronts == null || !fronts.On || viewer == null)
                return marks;
            foreach (Beachhead head in state.Fronts.Beachheads)
            {
                if (head.SideId != viewer || !(fronts.Map.Cell(head.CellId) is LandCell cell) || fronts.OwnerOf(cell) != head.SideId)
                    continue;
                // ((1.0.3, C4) A supply harbour once its group unloads there.)
                if (!Invasions.Shown(state, head) || fronts.BeachheadSupply(head).Linked)
                    continue;
                marks.Add(head.Harbour ? HarbourMarkOf(sim, head, cell) : MarkOf(sim, head, cell));
            }
            return marks;
        }

        // ((1.0.3, C4: the beachhead's mark, its own name) A supply harbour's marker: the beachhead's
        // square and landing glyph labelled "SUPPLY HARBOUR", its box, line, colours and tooltip as a beachhead's; its tooltip, for example: "set up
        // 2 Jun 21:40Z · 2 divisions ashore / Supplied over the shore from Sasebo: 75 % of its lane's quality (43 %) = 32 % / Ends when the land
        // is lost or a port links up." (Its divisions: our own in its land group, the pocket it feeds.)
        public static OurBeachMark HarbourMarkOf(CampaignSim sim, Beachhead head, LandCell cell)
        {
            CampaignState state = sim.State;
            var mark = new OurBeachMark
            {
                Key = "b:" + head.CellId, CellId = head.CellId, At = cell.Centre, Label = "SUPPLY HARBOUR", Name = $"Supply harbour {Invasions.At(head.Name)}",
            };
            const string ends = "Ends when the land is lost or a port links up.";
            string ashore = Pocket(sim, head, cell);
            if (!head.Established)
            {
                DateTime until = EnemyBeachheads.UnloadedAt(state, head);
                TaskForce group = Invasions.HarbourUnloader(state, head);
                mark.State = OurBeachState.Unloading;
                mark.Box = $"Unloading until {TimeText.Countdown(state.Now, Math.Max(0, (until - state.Now).TotalHours))}";
                mark.Unloads = until;
                mark.Tip = $"unloading since {TimeText.At(head.LandedAt, state.Now)} · {ashore}\nUnloading off the coast: no supply until "
                           + $"{(group != null ? $"{group.Name}'s {sim.Invasions.HarbourShipsWord(group)}" : "its ships")} have unloaded there {Invasions.HarbourUnloadHours:0} h.\n{ends}";
                return mark;
            }
            string setUp = $"set up {TimeText.At(head.LandedAt, state.Now)} · {ashore}";
            var (port, value) = sim.Fronts.BeachLine(head);
            if (port == null)
            {
                mark.State = OurBeachState.Cut;
                mark.Box = "No supply: no port with a lane";
                mark.Tip = $"{setUp}\nNo line over the shore: no port of ours with a sea lane.\n{ends}";
                return mark;
            }
            double quality = sim.Flow.RowOf(port)?.Quality ?? 100;
            mark.From = state.Position(port);
            mark.Lane = Lanes.ConditionOf(quality);
            if (value <= 0)
            {
                mark.State = OurBeachState.Cut;
                mark.Box = "No supply: line cut";
                mark.Tip = $"{setUp}\nIts line over the shore from {port.name} cut: {port.name}'s lane delivers nothing.\n{ends}";
                return mark;
            }
            mark.State = mark.Lane == LaneCondition.Secure ? OurBeachState.Supplied : OurBeachState.Strained;
            mark.Box = $"From {port.name} · {value * 100:0} %";
            mark.Tip = $"{setUp}\nSupplied over the shore from {port.name}: {LandFronts.BeachShare * 100:0} % of its lane's quality ({value / LandFronts.BeachShare * 100:0} %) = {value * 100:0} %\n{ends}";
            return mark;
        }

        // A harbour's divisions: ours in its cell's land group (the pocket it feeds), "2 divisions ashore", "nothing ashore".
        private static string Pocket(CampaignSim sim, Beachhead head, LandCell cell)
        {
            LandFronts fronts = sim.Fronts;
            fronts.Relabel();
            int comp = fronts.Comp[cell.Index];
            List<DivisionState> divisions = sim.State.Fronts.Divisions
                .Where(d => d.SideId == head.SideId && fronts.Map.Cell(d.CellId) is LandCell at && fronts.Comp[at.Index] == comp && fronts.OwnerOf(at) == head.SideId).ToList();
            return divisions.Count == 0 ? "nothing ashore" : divisions.Count == 1 ? $"{divisions[0].Name} ashore" : $"{divisions.Count} divisions ashore";
        }

        public static OurBeachMark MarkOf(CampaignSim sim, Beachhead head, LandCell cell)
        {
            CampaignState state = sim.State;
            var mark = new OurBeachMark
            {
                Key = "b:" + head.CellId, CellId = head.CellId, At = cell.Centre, Label = "BEACHHEAD", Name = $"Beachhead {Invasions.At(head.Name)}",
            };
            string landed = $"landed {TimeText.At(head.LandedAt, state.Now)} · {Ashore(state, head)}";
            if (!head.Established)
            {
                DateTime until = EnemyBeachheads.UnloadedAt(state, head);
                mark.State = OurBeachState.Unloading;
                mark.Box = $"Unloading until {TimeText.Countdown(state.Now, Math.Max(0, (until - state.Now).TotalHours))}";
                mark.Unloads = until;
                mark.Tip = $"{landed}\nUnloading over the beach: no supply until its landing ships have unloaded there {Invasions.BeachUnloadHours:0} h.";
                return mark;
            }
            var (port, value) = sim.Fronts.BeachLine(head);
            if (port == null)
            {
                mark.State = OurBeachState.Cut;
                mark.Box = "No supply: no port with a lane";
                mark.Tip = $"{landed}\nNo line over the beach: no port of ours with a sea lane.\nEnds once it is joined to our lines by land.";
                return mark;
            }
            double quality = sim.Flow.RowOf(port)?.Quality ?? 100;
            mark.From = state.Position(port);
            mark.Lane = Lanes.ConditionOf(quality);
            if (value <= 0)
            {
                mark.State = OurBeachState.Cut;
                mark.Box = "No supply: line cut";
                mark.Tip = $"{landed}\nIts line over the beach from {port.name} cut: {port.name}'s lane delivers nothing.\nEnds once it is joined to our lines by land.";
                return mark;
            }
            mark.State = mark.Lane == LaneCondition.Secure ? OurBeachState.Supplied : OurBeachState.Strained;
            mark.Box = $"From {port.name} · {value * 100:0} %";
            mark.Tip = $"{landed}\nSupplied over the beach from {port.name}:\n{LandFronts.BeachShare * 100:0} % of its lane's quality ({value / LandFronts.BeachShare * 100:0} %) = {value * 100:0} %\n"
                       + "Ends once it is joined to our lines by land.";
            return mark;
        }

        // What is ashore, our own: "1st Marine Division ashore", "2 divisions ashore", "nothing ashore".
        private static string Ashore(CampaignState state, Beachhead head)
        {
            var ids = new HashSet<string>(head.Divisions);
            List<DivisionState> divisions = state.Fronts.Divisions.Where(d => ids.Contains(d.Id) && d.CellId == head.CellId).ToList();
            return divisions.Count == 0 ? "nothing ashore" : divisions.Count == 1 ? $"{divisions[0].Name} ashore" : $"{divisions.Count} divisions ashore";
        }

        // What the drawn marks show that lasts, signed for the map layer (as EnemyBeachheads.Sign): each mark's key, state, box (an unloading one's
        // by its "until" minute: the countdown alone is told again each clock minute), tooltip, its port and its lane's colour. A beachhead
        // whose port, state or rounded value is unchanged is never redrawn.
        public static void Sign(ViewSignature s, List<OurBeachMark> marks)
        {
            s.Add(marks.Count);
            foreach (OurBeachMark m in marks)
            {
                s.Add(m.Key?.GetHashCode() ?? 0).Add((int)m.State).Add((int)m.Lane).Add(m.Name?.GetHashCode() ?? 0);
                if (m.State == OurBeachState.Unloading)
                    s.Add((m.Unloads ?? DateTime.MinValue).Ticks / TimeSpan.TicksPerMinute);
                else
                    s.Add(m.Box?.GetHashCode() ?? 0).Add(m.Tip?.GetHashCode() ?? 0);
                s.Add(m.From.HasValue).Add(m.From?.Lat ?? 0, 1000).Add(m.From?.Lon ?? 0, 1000).Add(m.At.Lat, 1000).Add(m.At.Lon, 1000);
            }
        }
    }
}
