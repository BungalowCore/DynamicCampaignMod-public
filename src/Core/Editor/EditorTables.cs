using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // ((Campaign editor 1.1, P2b) What the Tables window reads from its host besides the units and the closed lists:
    // - GET /api/warwill: the war will's numbers a campaign may give in its "warWill" block, each with its plain name and the value the game
    //   takes when the block leaves it out, read from WarWillDefinition itself (an empty block as the loader reads it: never retyped), and the
    //   meter's top (WarWillDefinition.Most), which the loader's ranges name. The page lays the campaign's own over them (grey: the mod's).
    // - a unit's "price" in /api/units: what the game makes its value when the campaign's "values" gives none (Scoring.ShipValue,
    //   AircraftValue: the game's rating of it divided by Scoring.ValueDivisor, an aircraft's by its roles when its file rates it 0, a merchant
    //   Scoring.MerchantValue), worked out by those very functions.
    // Made once a host: nothing in it changes while the host runs.
    internal sealed partial class EditorApi
    {
        private static readonly Lazy<JObject> WarWillAnswer = new Lazy<JObject>(WarWill);

        // The plain name of each number, in the order the window lists them (the design page's, tools/GlobeEditor/tables.html; "starts",
        // which it lacked, named in its manner). Every field the loader reads has one (EditorTablesTests): a field the game gains without a
        // name here is a failing test, never a code word on the page.
        internal static readonly (string Key, string Name)[] WarWillNames =
        {
            ("start", "War will at the start"), ("starts", "War will at the start, for one side"),
            ("keyBase", "A key base lost"), ("majorBase", "A major base lost"), ("minorBase", "A minor base lost"),
            ("keyRetaken", "A key base retaken"), ("majorRetaken", "A major base retaken"), ("minorRetaken", "A minor base retaken"),
            ("carrier", "A carrier lost"), ("capitalShip", "A capital ship lost"), ("warship", "A warship lost"), ("nuclearSubmarine", "A nuclear submarine lost"),
            ("submarine", "A submarine lost"), ("aircraftPerPoint", "Aircraft lost for one point"), ("convoy", "A convoy lost"),
            ("convoyLostShare", "Share of a convoy sunk that counts it lost"), ("operation", "An operation failed"), ("operationHandedFailed", "A handed-down operation failed"),
            ("aiLanding", "An enemy landing ashore"), ("lanePerDay", "A sea lane cut, a day"), ("airliner", "An airliner shot down"),
            ("wearinessPerDay", "Weariness a day"), ("behindBy", "Behind by this much…"), ("behindFactor", "…weariness is multiplied by"),
            ("messageAt", "A message from this loss on"), ("pressureAt", "Pressure to talk at"), ("talksAt", "Talks at"), ("termsLead", "Lead needed for terms"),
            ("offerEveryDays", "An offer every (days)"), ("switchHours", "Hours to change the answer"),
        };

        // The fields of the block the loader reads: WarWillDefinition's public instance fields (Json.NET's, as campaign.json names them).
        internal static IEnumerable<FieldInfo> WarWillFields() =>
            typeof(WarWillDefinition).GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.GetCustomAttribute<JsonIgnoreAttribute>() == null);

        public static JObject WarWill()
        {
            // (What a campaign's block that gives nothing loads to: the class's own values, with pressureAt and talksAt as WarWillDefinition's
            // OnDeserialized fills them in when left out.)
            WarWillDefinition empty = JsonConvert.DeserializeObject<WarWillDefinition>("{}");
            var fields = WarWillFields().ToDictionary(f => f.Name, StringComparer.Ordinal);
            var numbers = new JArray();
            foreach (var (key, name) in WarWillNames)
            {
                if (!fields.TryGetValue(key, out FieldInfo field))
                    continue;
                var entry = new JObject { ["key"] = key, ["name"] = name };
                // ("starts": by side, a side left out takes "start": StartOf. The page lists one row a side.)
                if (field.FieldType == typeof(Dictionary<string, double>))
                    entry["bySide"] = true;
                else
                {
                    entry["value"] = JToken.FromObject(field.GetValue(empty));
                    // (An int field takes a whole number only: Json.NET refuses 1.5 for it.)
                    entry["whole"] = field.FieldType == typeof(int);
                }
                numbers.Add(entry);
            }
            return new JObject { ["most"] = WarWillDefinition.Most, ["numbers"] = numbers };
        }

        // The game's own value of a unit a campaign gives no "values" entry (see the class), or null when the host doesn't know what it is made
        // from: a ship's rating, an aircraft's rating or roles.
        private static double? PriceOf(EditorUnit u)
        {
            if (u.kind == "ship" && u.cost is double shipCost)
                return Scoring.ShipValue(new ShipSpec { IniName = u.id, CostValue = shipCost });
            if (u.kind == "air" && (u.cost != null || u.roles != null))
                return Scoring.AircraftValue(new AircraftSpec { IniName = u.id, CostValue = u.cost ?? 0, Roles = u.roles ?? new List<string>() });
            return null;
        }
    }
}
