using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;

// 1.0.1 package 7: refits of the classes a side starts with but cannot order (Refits.EntryOf's stand-in).
internal static class StartOnlyRefitTests
{
    // (Patrol craft could be refitted in 1972 but not 1985) A class red starts with but can't order (Red Tide's Osa I) now has
    // a stand-in entry for refits, the same each time; a class on the list keeps its own.
    public static void AStartOnlyClassCanBeRefitted()
    {
        CampaignSim sim = GameMasterWorlds.Start("pacific_1985_red_tide", "red");
        CatalogueEntry osa = sim.Refits.EntryOf("red", "wp_ptg_osa1");
        Assert.True(osa != null && osa.unit == "wp_ptg_osa1" && osa.side == "red" && !sim.State.Definition.catalogue.Contains(osa)
                    && ReferenceEquals(osa, sim.Refits.EntryOf("red", "wp_ptg_osa1")), "a stand-in entry for the start-only Osa I");
        CatalogueEntry listed = sim.Refits.EntryOf("red", "wp_ptg_osa2");
        Assert.True(listed != null && sim.State.Definition.catalogue.Contains(listed), "the listed Osa II its own");
    }
}
