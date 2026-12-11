using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework A4: historical class caps) A ship class's limit (campaign.json catalogue "limit": the hulls of the class in service
    // navy-wide in the campaign's year), for the player and the AI alike:
    // - counted (InService): the side's ships of the class afloat in its task forces, not its convoys' escorts (convoy escorts are
    //   never counted: convoys are to leave the campaign map; each depot's 8-28 convoys with a free frigate
    //   filled the limits at the start: Knox 58/46), and those on order;
    //   only hulls flying the entry's nation (Flags.OfShip: an ally's ship on a US or Soviet class is not a US or Soviet one) and never a
    //   named stand-in (HullNames.StandIn: USS Midway on a Kitty Hawk hull, Shirane and Kurama on Haruna hulls); a sunk ship is no longer
    //   afloat: its slot is free again;
    // - a "pool" (variants of one class the game splits: OHP short and long hull 46, Spruance ASROC and ABL 31, Adams Mk-11 and
    //   Mk-13 23, LA 33, Kashin 19) counts all its entries' units, and "poolAlso"'s (start-only members outside the catalogue), against
    //   the pool's total;
    // - at the limit nothing more is ordered (Shipyards.Order: the player's ORDER greyed with the reason; (rework P2) the AI orders
    //   nothing any more, its wishes, AiRoom and free Floor are gone); an older save over it
    //   keeps its ships, and orders already on the books over it are built (only new orders are blocked).
    internal static class ClassLimits
    {
        // The units an entry's limit counts: its own, or its pool's (its side's entries of that pool and their "poolAlso").
        public static List<string> UnitsOf(CampaignDefinition definition, CatalogueEntry entry)
        {
            if (entry.pool == null)
                return new List<string> { entry.unit };
            List<CatalogueEntry> pool = definition.catalogue.Where(e => e.side == entry.side && e.pool == entry.pool).ToList();
            return pool.Select(e => e.unit).Concat(pool.Where(e => e.poolAlso != null).SelectMany(e => e.poolAlso)).Distinct().ToList();
        }

        // A side's ships that count for a limit, by class and flag, those on order with them: worked out once for all the entries
        // weighed together (the AI's daily orders, the shipyard panel's cards).
        public sealed class Tally
        {
            private readonly Dictionary<(string Unit, string Nation), int> _afloat = new Dictionary<(string, string), int>();
            private readonly Dictionary<(string Unit, string Nation), int> _ordered = new Dictionary<(string, string), int>();
            private readonly CampaignDefinition _definition;

            public Tally(CampaignState state, IUnitCatalog catalog, string sideId)
            {
                _definition = state.Definition;
                // (A ship counts by the group it is in now: none in a convoy; one moved out of a convoy in port counts from then, one
                // moved into one no longer. At sea a convoy's ships stay with it: Orders.)
                foreach (Hull ship in state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null).SelectMany(t => t.Ships))
                {
                    if (HullNames.StandIn(_definition, ship))
                        continue;
                    var key = (ship.UnitIni, Flags.OfShip(state, catalog, sideId, ship, null));
                    _afloat[key] = (_afloat.TryGetValue(key, out int n) ? n : 0) + 1;
                }
                // (An order without a nation, an older save's: its class's catalogue nation, OrderedOf.)
                foreach (BuildOrder order in state.BuildOrders.Where(o => o.SideId == sideId && !o.Aircraft && !o.Ground && !o.Defence))
                {
                    var key = (order.UnitIni, order.Nation);
                    _ordered[key] = (_ordered.TryGetValue(key, out int n) ? n : 0) + 1;
                }
            }

            public int AfloatOf(CatalogueEntry entry) =>
                UnitsOf(_definition, entry).Sum(u => _afloat.TryGetValue((u, entry.nation), out int n) ? n : 0);

            public int OrderedOf(CatalogueEntry entry) =>
                UnitsOf(_definition, entry).Sum(u => (_ordered.TryGetValue((u, entry.nation), out int n) ? n : 0) + (_ordered.TryGetValue((u, null), out int m) ? m : 0));

            // Afloat and on order.
            public int InServiceOf(CatalogueEntry entry) => AfloatOf(entry) + OrderedOf(entry);

            // At its limit (or past it: an older save's): no more of it.
            public bool Full(CatalogueEntry entry) => entry.Limit is int limit && InServiceOf(entry) >= limit;
        }

        public static int InService(CampaignState state, IUnitCatalog catalog, CatalogueEntry entry) => new Tally(state, catalog, entry.side).InServiceOf(entry);

        public static bool Full(CampaignState state, IUnitCatalog catalog, CatalogueEntry entry) =>
            entry.Limit != null && new Tally(state, catalog, entry.side).Full(entry);

        // The class's name for the reason: the game's without its fit ("Ticonderoga-class (Mk-26)": "Ticonderoga-class").
        public static string ClassName(IUnitCatalog catalog, string unit)
        {
            string name = catalog.DisplayName(unit) ?? unit;
            int fit = name.IndexOf(" (");
            return fit > 0 ? name.Substring(0, fit) : name;
        }

        // ("All 3 Ticonderoga-class in service") Why no more can be ordered; a pool's in one clause ("All 46 Oliver Hazard
        // Perry-class in service, its 2 variants together").
        public static string FullText(CampaignDefinition definition, IUnitCatalog catalog, CatalogueEntry entry) =>
            $"All {entry.Limit} {ClassName(catalog, entry.unit)} in service" + PoolClause(definition, entry);

        // ", its 2 variants together" for a pooled class (the units its limit counts), else nothing.
        public static string PoolClause(CampaignDefinition definition, CatalogueEntry entry) =>
            entry.pool != null && UnitsOf(definition, entry).Count is int n && n > 1 ? $", its {n} variants together" : "";
    }
}
