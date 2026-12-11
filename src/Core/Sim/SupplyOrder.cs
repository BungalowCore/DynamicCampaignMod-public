using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Sim
{
    // (F15: the Bases list keeps its order (by name) when a priority changes) The order of the Logistics panel's Bases
    // tab (UI/Strategy/ConvoysViewModel.RefreshBases): by group (`group`: the bases a lane supplies 0, the airfields drawing from their
    // port 1, the depots 2), then by name. Nothing that changes in play (a priority, how full a base is) moves a row.
    internal static class SupplyOrder
    {
        public static List<BaseDefinition> Fixed(IEnumerable<BaseDefinition> bases, Func<BaseDefinition, int> group) =>
            bases.OrderBy(group).ThenBy(b => b.name, StringComparer.InvariantCulture).ThenBy(b => b.id, StringComparer.Ordinal).ToList();
    }
}
