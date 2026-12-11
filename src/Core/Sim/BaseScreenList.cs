using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q2.1) The BASE window's pure part (UI/Base/BaseScreenViewModel,
    // BaseCommandPanel), from the state alone so the tests read what the window shows:
    // - the header's one context line ("Naval base · United States · +12 points a day") and its KPI texts (IN PORT, AIRCRAFT, SUPPLY, WEAPONS);
    // - a task force's one line ("4 ships · supplying, about 6 h more · 2 battalions"), the selection bar's line;
    // - a squadron's readiness (ready / arming / airborne / maintenance, its line and the shares of its bar);
    // - the weapons by class as the Stocks tab's table (what each class holds, the weapon types the state names in it, what the base may hold
    //   of it) and the table's orders;
    // - whose a supply setting is ("its commander", "you · locked", "yours (direct control)").
    // Plain code; the lists are made only when the view model's signature of their inputs changes.
    internal enum WeaponSort
    {
        Class,
        Rounds,
        Capacity,
    }

    internal static class BaseScreenList
    {
        // A base's kind as the window's context line names it.
        public static string KindName(BaseKind kind) => kind switch
        {
            BaseKind.NavalBase => "Naval base",
            BaseKind.AirBase => "Airfield",
            _ => "Port",
        };

        // "Naval base · United States · +12 points a day" ("· no income" for a base that earns none).
        public static string Context(BaseKind kind, string side, int income) =>
            $"{KindName(kind)}{(string.IsNullOrEmpty(side) ? "" : " · " + side)} · {(income > 0 ? $"+{income} points a day" : "no income")}";

        public static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

        // A task force in port: "4 ships · supplying, about 6 h more · 2 battalions", "3 ships · ready".
        // ((1.0.1 package 7, item 1: battalions aboard) A group with landing ships names its battalions even with none aboard
        // (`lift`: Invasions.LiftReadout.Card, "0 of 7 battalions, back in 18 h"; null: as before).
        // ((1.0.3, B7) `supply`: its supply as Logistics.SupplyState says it ("waiting for stock (no fuel)", the hours of what still flows);
        // null: by the hours, as before.)
        public static string GroupLine(int ships, double hoursToSupply, int battalions, string lift = null, string supply = null) =>
            $"{Plural(ships, "ship", "ships")} · {(hoursToSupply <= 0 ? "ready" : supply ?? $"supplying, about {Math.Ceiling(hoursToSupply):0} h more")}"
            + (lift != null ? $" · {lift}" : battalions > 0 ? $" · {Plural(battalions, "battalion", "battalions")}" : "");

        // The IN PORT box: "3 groups" over "11 ships · 2 supplying" ("all ready" when none is).
        public static (string Value, string Sub) InPort(int groups, int ships, int supplying) =>
            (groups == 0 ? "none" : Plural(groups, "group", "groups"), groups == 0 ? "no ships in port" : $"{Plural(ships, "ship", "ships")} · {(supplying == 0 ? "all ready" : $"{supplying} supplying")}");

        // The AIRCRAFT box: "24" over "18 ready · 2 airborne".
        public static (string Value, string Sub) Aircraft(int total, int ready, int airborne) =>
            (total == 0 ? "none" : $"{total}", total == 0 ? "none based here" : $"{ready} ready · {airborne} airborne");

        // The selection bar: "2 ships selected", "No ship selected".
        public static string Selection(int count) => count == 0 ? "No ship selected" : $"{Plural(count, "ship", "ships")} selected";

        // A squadron's readiness line: "10 ready · 2 airborne · 1 maintenance", its arming ones (arming or armed, on the ground) told only when
        // there are some: "8 ready · 2 arming · 2 airborne · 1 maintenance".
        public static string Readiness(int ready, int arming, int airborne, int maintenance) =>
            $"{ready} ready{(arming > 0 ? $" · {arming} arming" : "")} · {airborne} airborne · {maintenance} maintenance";

        // A squadron's airframes by what they are doing: ready, arming (arming or armed), airborne, maintenance. A plain loop.
        public static (int Ready, int Arming, int Airborne, int Maintenance) Counts(Squadron squadron)
        {
            int ready = 0, arming = 0, airborne = 0, maintenance = 0;
            foreach (Airframe airframe in squadron.Airframes)
                switch (airframe.Status)
                {
                    case AirframeStatus.Ready:
                        ready++;
                        break;
                    case AirframeStatus.Arming:
                    case AirframeStatus.Armed:
                        arming++;
                        break;
                    case AirframeStatus.Airborne:
                        airborne++;
                        break;
                    default:
                        maintenance++;
                        break;
                }
            return (ready, arming, airborne, maintenance);
        }

        // Whose a base's supply setting is, as the Command tab's SET BY column says it.
        public static string SetBy(bool locked, bool automatic) => locked ? "you · locked" : automatic ? "its commander" : "yours (direct control)";

        // ---- The Stocks tab's weapons ----

        internal sealed class WeaponLine
        {
            public SupplyClass Class;
            public string Name, Types;
            public int Has, Wanted;
            // What it holds against what it may hold (0-1; -1: the base holds none of this class by right).
            public double Share => Wanted > 0 ? Math.Min(1, (double)Has / Wanted) : -1;
            public bool Short => LogisticsList.StockShort(Has, Wanted);
        }

        // Each weapon class the base holds or may hold, in the classes' order: the rounds held (a stock kept by weapon counted in its class),
        // the weapons the state names in it (stock kept by weapon: their names, once each; by class: none known, ""), what it may hold of it.
        public static List<WeaponLine> Weapons(BaseStock stock, BaseStock capacity, IUnitCatalog catalog)
        {
            var lines = new List<WeaponLine>();
            foreach (SupplyClass c in SupplyClasses.All)
            {
                int has = 0;
                List<string> types = null;
                foreach (KeyValuePair<string, int> entry in stock.Ammo)
                {
                    if (entry.Value <= 0)
                        continue;
                    if (SupplyClasses.IsClassKey(entry.Key))
                    {
                        if (entry.Key == SupplyClasses.Key(c))
                            has += entry.Value;
                        continue;
                    }
                    if (SupplyClasses.OfKey(SupplyClasses.KeyFor(catalog, entry.Key) ?? "") != c)
                        continue;
                    has += entry.Value;
                    string name = catalog.AmmoName(entry.Key);
                    if (string.IsNullOrEmpty(name))
                        continue;
                    types ??= new List<string>();
                    if (!types.Contains(name))
                        types.Add(name);
                }
                int wanted = capacity?.AmmoOf(SupplyClasses.Key(c)) ?? 0;
                if (has <= 0 && wanted <= 0)
                    continue;
                types?.Sort(StringComparer.Ordinal);
                lines.Add(new WeaponLine { Class = c, Name = SupplyClasses.Name(c), Types = types == null ? "" : string.Join(", ", types), Has = has, Wanted = wanted });
            }
            return lines;
        }

        // The table's order: by class (the classes' own order), by rounds held (most first), by the share of what it may hold (fullest first; a
        // class with no capacity last); `ascending` false turns it round. Ties keep the classes' order.
        public static int Compare(WeaponSort sort, bool ascending, WeaponLine a, WeaponLine b)
        {
            int by = sort switch
            {
                WeaponSort.Rounds => b.Has.CompareTo(a.Has),
                WeaponSort.Capacity => b.Share.CompareTo(a.Share),
                _ => ((int)a.Class).CompareTo((int)b.Class),
            };
            if (by == 0)
                return ((int)a.Class).CompareTo((int)b.Class);
            return ascending ? by : -by;
        }
    }
}
