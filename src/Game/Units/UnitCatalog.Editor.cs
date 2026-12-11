using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Editor;
using SeaPower;

namespace DynamicCampaignMod.Game.Units
{
    // ((Campaign editor 1.1, P2a) The facts the campaign editor's tables show of a unit (Core/Editor/EditorUnit), read with the
    // catalogue's own reads and rules (LoadShip, LoadAircraft: the same keys, defaults, Nuclear, FuelByType, AirGroupLines,
    // ShipStores.LoadoutsOf), but only these few: the editor's server takes them for every unit of the game once, on the game's thread as it
    // starts (Editor/EditorServer.Snapshot), so nothing heavier is read (no stores, ratings or sensors). Of no campaign: no "values",
    // "airWings" or "loadoutDates" applied, which are what the editor shows them under. A unit file the game can't open: nothing filled.
    internal sealed partial class UnitCatalog
    {
        internal static void EditorFacts(EditorUnit unit, string folder, SimpleObjectParameters parameters)
        {
            // ((P2a) A land unit: none. The catalogue reads ships and aircraft only (LoadShip, LoadAircraft); a ship's defaults would
            // be facts made up. The dev host gives none for it either: tools/EditorHost AddFacts and Units.)
            if (unit.kind != "ship" && unit.kind != "air")
                return;
            IniHandler ini = Utils.openIniFile("/" + folder, "/" + unit.id + ".ini", logErrors: false);
            if (ini == null)
                return;
            bool aircraft = unit.kind == "air";
            // ((1.0.5 fix, a game not in English) Its type by its English line, as LoadShip's (EnglishType): the category the shop's rules read.)
            var (typeCode, typeName) = EnglishType(folder, unit.id, parameters);
            unit.abbr = typeCode;
            unit.roles = ini.readValue("AI", "Role", "", performLogging: false).Split(',').Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
            // (A merchant's loadouts are its cargoes, which no campaign names: LoadShip reads none for a "civ_" unit.)
            unit.loadouts = !aircraft && unit.id.StartsWith("civ_", StringComparison.Ordinal) ? new List<EditorLoadout>()
                : ShipStores.LoadoutsOf(ini).Select(l => new EditorLoadout { name = l.Name, year = l.Year }).ToList();
            if (aircraft)
            {
                unit.cost = ini.readValue("AI", "UnitCostValue", 0f, performLogging: false);
                string size = ini.readValue("General", "Size", "", performLogging: false).Trim();
                unit.large = size.Equals("Large", StringComparison.OrdinalIgnoreCase) || size.Equals("VeryLarge", StringComparison.OrdinalIgnoreCase);
                // ((P2b) Its squadrons as LoadAircraft reads them: Squadron1 to [General] NumberOfSquadrons of its
                // _squadrons.ini, none without that file.)
                IniHandler squadrons = Utils.openIniFile("/" + folder, "/" + unit.id + "_squadrons.ini", logErrors: false);
                unit.squadrons = squadrons == null ? 0 : Math.Max(0, squadrons.readValue("General", "NumberOfSquadrons", 0, performLogging: false));
                return;
            }
            unit.cost = ini.readValue("AI", "UnitCostValue", 3000f, performLogging: false);
            unit.displacement = Math.Max(10, ini.readValue("Physics", "Displacement", 3000f, performLogging: false));
            bool nuclear = Nuclear(ini, typeCode);
            unit.nuclear = nuclear;
            if (!nuclear)
            {
                var (fuel, endurance) = FuelByType(typeCode, typeName);
                unit.fuel = fuel;
                unit.endurance = endurance;
            }
            unit.deck = ini.doesSectionExist("FlightDeck") ? ini.readValue("FlightDeck", "AircraftCapacity", 1, performLogging: false) : 0;
            var wings = new Dictionary<string, Dictionary<string, string>> { [""] = AirGroupLines(ini, "AirGroup") };
            IniHandler variants = parameters?._variants == null ? null : Utils.openIniFile("/" + folder, "/" + unit.id + "_variants.ini", logErrors: false);
            if (variants != null)
                foreach (string variant in parameters._variants.Keys)
                    if (variants.readValue(variant, "CustomAirGroup", false, performLogging: false))
                        wings[variant] = AirGroupLines(variants, variant);
            unit.wings = wings;
        }

        // ((Campaign editor 1.1, P2c) An airbase model a field may stand as (FieldDefinition.Airbases), and no other land unit: its variants
        // (the unit's own variant list, each with its nation) and its room as LoadShip reads it for FieldLimits.Of ([FlightDeck]
        // AircraftCapacity, 1 when not given, 0 without a flight deck). The dev host reads the same from the files (tools/EditorHost Airbase).
        internal static void EditorAirbase(EditorUnit unit, string folder, SimpleObjectParameters parameters)
        {
            if (unit.kind != "land" || unit.id == null || !Core.Data.FieldDefinition.Airbases.ContainsKey(unit.id))
                return;
            var airbase = new EditorAirbase();
            if (parameters?._variants != null)
                foreach (var variant in parameters._variants)
                    airbase.variants.Add(new EditorVariant { id = variant.Key, nation = variant.Value.Nation?.Trim() ?? "" });
            IniHandler ini = Utils.openIniFile("/" + folder, "/" + unit.id + ".ini", logErrors: false);
            airbase.room = ini != null && ini.doesSectionExist("FlightDeck") ? ini.readValue("FlightDeck", "AircraftCapacity", 1, performLogging: false) : 0;
            unit.airbase = airbase;
        }
    }
}
