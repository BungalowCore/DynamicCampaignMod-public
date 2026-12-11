using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // A line of a stock list: a category heading, or a weapon and how many.
    public sealed class StockRow
    {
        public string Name { get; internal set; }
        public string Count { get; internal set; }
        public bool IsHeader { get; internal set; }
        public Visibility HeaderVisibility => IsHeader ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ItemVisibility => IsHeader ? Visibility.Collapsed : Visibility.Visible;
    }

    // Stocks as the panels show them: rounds by supply class (Data/SupplyClass, in its order: missiles first), the amount
    // only, without what the base should hold ("20 missiles" rather than "20/30"); a class it should hold
    // and has none of still shows, at 0. Fuel in tonnes. Weapons by
    // their own key (what a fleet lacks) are counted in their class.
    internal static class Supplies
    {
        public static List<StockRow> Rows(IReadOnlyDictionary<string, int> ammo, IUnitCatalog catalog, BaseStock target = null)
        {
            var held = new Dictionary<SupplyClass, int>();
            foreach (var entry in ammo.Where(a => a.Value > 0))
            {
                SupplyClass c = SupplyClasses.OfKey(SupplyClasses.KeyFor(catalog, entry.Key) ?? "");
                if (c != SupplyClass.None)
                    held[c] = (held.TryGetValue(c, out int n) ? n : 0) + entry.Value;
            }
            var rows = new List<StockRow>();
            foreach (SupplyClass c in SupplyClasses.All)
            {
                int has = held.TryGetValue(c, out int n) ? n : 0, wanted = target?.AmmoOf(SupplyClasses.Key(c)) ?? 0;
                if (has <= 0 && wanted <= 0)
                    continue;
                rows.Add(new StockRow { Name = SupplyClasses.Name(c), Count = $"{has:N0}" });
            }
            return rows;
        }

        // Ammunition of ships as the panels show it: the mean over the armed ones, "unarmed" when none is (merchants).
        public static string AmmoText(Core.Sim.CampaignSim sim, IEnumerable<Hull> ships)
        {
            List<Hull> armed = ships.Where(s => !sim.Catalog.Ship(s.UnitIni).Unarmed).ToList();
            return armed.Count == 0 ? "unarmed" : $"{armed.Average(s => sim.Logistics.AmmoLevel(s)):P0}";
        }

        // How full a base is against what it should hold: the mean share of each weapon and fuel (at most 100 %).
        public static int Level(BaseStock stock, BaseStock target) => (int)System.Math.Round(100 * Core.Sim.Logistics.Level(stock, target));

        private static readonly SolidColorBrush Good = new SolidColorBrush(Color.FromArgb(255, 143, 209, 143));
        private static readonly SolidColorBrush Low = new SolidColorBrush(Color.FromArgb(255, 232, 160, 96));
        private static readonly SolidColorBrush Short = new SolidColorBrush(Color.FromArgb(255, 240, 127, 127));

        // Green from 70 % (convoys come below that), amber, red under 40 %.
        public static Brush LevelBrush(int level) => level >= 70 ? Good : level >= 40 ? Low : Short;

        // (Rework N6) Strain: green under 80 %, amber to 100 %, red past it (Core/Sim/Lanes/LaneFlow.StrainLevelOf).
        internal static Brush StrainBrush(Core.Sim.StrainLevel level) => level == Core.Sim.StrainLevel.Green ? Good : level == Core.Sim.StrainLevel.Amber ? Low : Short;

        // A lane's state: secure green, contested amber, interdicted red (the map's colours, UI/Map/LaneLayer).
        internal static Brush ConditionBrush(Core.Sim.LaneCondition condition) =>
            condition == Core.Sim.LaneCondition.Secure ? Good : condition == Core.Sim.LaneCondition.Contested ? Low : Short;

        // Changes when the stock does (to rebuild lists only then).
        public static string Signature(BaseStock stock) =>
            $"{stock.ShipFuelT:0}|{stock.JetFuelT:0}|" + string.Join(",", stock.Ammo.Where(a => a.Value > 0).OrderBy(a => a.Key).Select(a => a.Key + "=" + a.Value));

        public static string Tonnes(double t) => $"{t:N0} t";

        // A ship's own magazine's headings (Details/TaskForceDetailsViewModel: by weapon).
        public static string Heading(AmmoCategory category) => category switch
        {
            AmmoCategory.Missile => "Missiles",
            AmmoCategory.Torpedo => "Torpedoes",
            AmmoCategory.AntiSubmarine => "Anti-submarine",
            AmmoCategory.Bomb => "Bombs",
            AmmoCategory.Rocket => "Rockets",
            AmmoCategory.Gun => "Gun ammunition",
            AmmoCategory.Sonobuoy => "Sonobuoys",
            AmmoCategory.Countermeasure => "Countermeasures",
            _ => "Other",
        };
    }
}
