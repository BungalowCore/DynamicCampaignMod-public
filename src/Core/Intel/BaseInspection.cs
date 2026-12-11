using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Atlantic 1972: a tool in the cheat menu to inspect the enemy forces and ports, per base, on click)
    // Everything at an enemy base as the campaign has it, past the fog, for the test menu's inspector (UI/Cheats/BaseInspector): who holds
    // it, its ships in port with their AI tasks, the squadrons at its fields, its land units, and its stocks against what it should hold.
    // The base's place counts as one: a port and the airfield beside it (Invasions.CapturePlace).
    internal static class BaseInspection
    {
        public sealed class Section
        {
            public string Heading;
            public List<string> Lines = new List<string>();
        }

        public static List<Section> Of(CampaignState state, IUnitCatalog catalog, Invasions invasions, BaseDefinition b)
        {
            var sections = new List<Section>();
            List<BaseDefinition> place = invasions.CapturePlace(b);
            if (!place.Contains(b))
                place.Insert(0, b);
            var ids = new HashSet<string>(place.Select(p => p.id));
            string owner = state.OwnerOf(b.id);

            var held = new Section { Heading = "Held" };
            foreach (BaseDefinition p in place)
                held.Lines.Add($"{p.name}: {Kind(p)}, {state.Definition.Side(state.OwnerOf(p.id))?.name ?? "nobody"} ({state.NationOf(state.OwnerOf(p.id), p.nation)})"
                               + (p.captured && state.OwnerOf(p.id) == p.side ? ", taken in the war's first days" : "")
                               + (state.IsDepot(p) ? ", a depot" : "") + (p.shipyard ? ", a yard" : "") + $", {p.income} points a day");
            sections.Add(held);

            var ships = new Section { Heading = "Ships in port" };
            SideAiState ai = owner != null && state.AiSides.TryGetValue(owner, out SideAiState memory) ? memory : null;
            foreach (TaskForce t in state.TaskForces.Where(t => !t.AtSea && t.PortId != null && ids.Contains(t.PortId)))
            {
                // (AiTask.Describe names the group itself: "<group>: on station".)
                string task = ai?.TaskOf(t.Id)?.Describe(state);
                ships.Lines.Add($"{t.Name} ({state.Definition.Side(t.SideId)?.name}, {t.Ships.Count} ship{(t.Ships.Count == 1 ? "" : "s")}), task: "
                                + (task != null && task.StartsWith(t.Name + ": ") ? task.Substring(t.Name.Length + 2) : task ?? "none"));
                foreach (Hull h in t.Ships)
                    ships.Lines.Add($"    {h.Name} ({catalog.DisplayName(h.UnitIni)}): fuel {h.Fuel:P0}, damage {h.Damage:P0}");
            }
            if (ships.Lines.Count == 0)
                ships.Lines.Add("None.");
            sections.Add(ships);

            var air = new Section { Heading = "Aircraft" };
            foreach (Squadron s in state.Squadrons.Where(s => ids.Contains(s.BaseId) && s.Airframes.Count > 0))
                foreach (var type in s.Airframes.GroupBy(a => a.UnitIni))
                    air.Lines.Add($"{s.Name} at {state.Base(s.BaseId)?.name}: {type.Count()} × {catalog.DisplayName(type.Key)} ("
                                  + string.Join(", ", type.GroupBy(a => a.Status).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}")) + ")");
            if (air.Lines.Count == 0)
                air.Lines.Add("None.");
            sections.Add(air);

            var land = new Section { Heading = "Land units" };
            foreach (var unit in invasions.DefendersOf(b).GroupBy(u => u))
                land.Lines.Add($"{unit.Count()} × {catalog.DisplayName(unit.Key)}");
            if (land.Lines.Count == 0)
                land.Lines.Add("None standing.");
            sections.Add(land);

            var stock = new Section { Heading = "Stocks (held / should hold)" };
            foreach (BaseDefinition p in place)
            {
                // (TargetOf, not Logistics.TargetFor: that one sets a missing target, and the inspector writes nothing.)
                BaseStock have = state.StockOf(p.id), want = state.TargetOf(p.id);
                stock.Lines.Add($"{p.name}: ship fuel {have.ShipFuelT:N0} / {want.ShipFuelT:N0} t, jet fuel {have.JetFuelT:N0} / {want.JetFuelT:N0} t");
                foreach (string ammo in have.Ammo.Keys.Union(want.Ammo.Keys).OrderBy(a => catalog.AmmoName(a)))
                    stock.Lines.Add($"    {catalog.AmmoName(ammo)}: {have.AmmoOf(ammo):N0} / {want.AmmoOf(ammo):N0}");
            }
            sections.Add(stock);
            return sections;
        }

        // ((Rework G8) Also the planner's insertion rows' note.)
        internal static string Kind(BaseDefinition b) => b.kind switch
        {
            BaseKind.NavalBase => "naval base",
            BaseKind.AirBase => "airfield",
            _ => "port",
        };
    }
}
