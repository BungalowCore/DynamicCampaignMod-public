using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The convoys still sailed (Sim/SupplyFleet): (rework N2) no standing fleets at the depots any more (the routine convoys are retired for the
// supply lanes, LaneFlowTests); a named convoy (a test's, Sail) with its own frigate, lost with a depot taken in port or rehomed at sea;
// depots serving their own side only; the depot a base draws on; the AI's choice of port by what it can get there.
internal static class SupplyFleetTests
{
    // Blue's depots Yokosuka and Kure; red's Shanghai and Cam Ranh; no red warships at sea.
    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            foreach (string id in new[] { "yokosuka", "kure", "shanghai", "cam_ranh" })
                campaign.Base(id).depot = true;
            campaign.Base("yokosuka").convoys = 4;
            campaign.convoys.merchants["US"] = new List<string> { "civ_ms_freighter_a" };
            campaign.convoys.merchants["Soviet"] = new List<string> { "civ_ms_murom" };
            campaign.convoys.escorts["US"] = "usn_ff_knox_84";
            campaign.convoys.escorts["Soviet"] = "wp_skr_krivak1";
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Convoy == null);
        return sim;
    }

    private static BaseDefinition Base(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    // (Rework N2) No depot starts with a convoy fleet: no convoy anywhere, in port or at sea, a day on either.
    public static void NoStandingFleetsAtTheStart()
    {
        CampaignSim sim = World();
        sim.Open();
        Assert.True(!sim.State.TaskForces.Any(t => t.Convoy != null), "no convoys at the start");
        sim.Advance(sim.State.Now.AddDays(1));
        Assert.True(!sim.State.TaskForces.Any(t => t.Convoy != null), "nor a day on: the lanes carry the supplies");
    }

    // A depot taken: a convoy of its at sea makes the nearest depot of its side home. It is no depot for the captor, and one again once
    // retaken (0.19: Cam Ranh).
    public static void DepotsServeTheirOwnSide()
    {
        CampaignSim sim = World();
        BaseDefinition yokosuka = Base(sim, "yokosuka");
        TaskForce out1 = sim.Supply.Sail("blue", yokosuka, Base(sim, "guam"), new BaseStock { ShipFuelT = 2000 });
        sim.Invasions.Capture(yokosuka, "red", new List<GroundUnit>());
        Assert.True(!sim.State.TaskForces.Any(t => t.Convoy != null && t.PortId == "yokosuka"), "none in port there");
        Assert.True(sim.State.TaskForces.Contains(out1) && out1.Convoy.FromBaseId == "kure", $"the one at sea now Kure's ({out1.Convoy.FromBaseId})");
        Assert.True(!sim.State.IsDepot(yokosuka) && !sim.Supply.DepotsOf("red").Contains(yokosuka) && !sim.Supply.DepotsOf("blue").Contains(yokosuka), "no depot for red");
        sim.Advance(sim.State.Now.AddDays(5));
        Assert.True(!sim.State.TaskForces.Any(t => t.Convoy != null && t.PortId == "yokosuka"), "red forms no convoys there");
        sim.Invasions.Capture(yokosuka, "blue", new List<GroundUnit>());
        Assert.True(sim.State.IsDepot(yokosuka) && sim.Supply.DepotsOf("blue").Contains(yokosuka), "a depot again once retaken");
    }

    // A base's supply comes from its "supplyFrom" depot, else the nearest; the player may choose another (not an enemy's), and its lane
    // follows. (Rework N2) The AI's lanes follow its source too: no fallback to another depot (Candidates is gone).
    public static void BasesDrawOnTheirDepot()
    {
        CampaignSim sim = World();
        BaseDefinition guam = Base(sim, "guam"), kure = Base(sim, "kure"), yokosuka = Base(sim, "yokosuka");
        Assert.True(sim.Supply.SourceOf(guam) == yokosuka, $"the nearest: {sim.Supply.SourceOf(guam).name}");
        Assert.True(sim.Supply.SetSource(guam, Base(sim, "shanghai")) != null, "not an enemy depot");
        Assert.True(sim.Supply.SetSource(guam, kure) == null && sim.Supply.SourceOf(guam) == kure, "the player's choice");
        // (Drawn again at the next hour's look, once the lanes have had their first.)
        sim.Advance(sim.State.Now.AddHours(1.1));
        sim.Advance(sim.State.Now.AddHours(1.1));
        Assert.True(sim.Lanes.Network.Lane("kure>guam") != null && sim.Lanes.Network.Lane("yokosuka>guam") == null, "its lane from Kure now");
        Assert.True(sim.Supply.SetSource(guam, null) == null && sim.Supply.SourceOf(guam) == yokosuka, "back to the usual");

        sim = World();
        BaseDefinition fuzhou = Base(sim, "fuzhou"), shanghai = Base(sim, "shanghai");
        sim.State.StockOf("shanghai").Clear();
        sim.State.StockOf("fuzhou").Clear();
        Assert.True(sim.Supply.SourceOf(fuzhou) == shanghai && sim.Lanes.Network.Lane("shanghai>fuzhou") != null, "Fuzhou's lane from Shanghai");
        sim.Advance(sim.State.Now.AddHours(8));
        Assert.True(sim.State.StockOf("fuzhou").ShipFuelT < 1 && sim.Lanes.Network.Lane("cam_ranh>fuzhou") == null, $"nothing from an empty Shanghai, nor from Cam Ranh ({sim.State.StockOf("fuzhou").ShipFuelT:0} t)");
    }

    // The player's escort of a convoy ends when it arrives (it then sails home).
    public static void AnEscortEndsWhenItsConvoyArrives()
    {
        CampaignSim sim = World();
        TaskForce convoy = sim.Supply.Sail("blue", Base(sim, "yokosuka"), Base(sim, "sasebo"), new BaseStock { ShipFuelT = 2000 });
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = convoy.Position;
        Assert.True(sim.Missions.Escort(desron, convoy) == null, "escorting");
        for (int i = 0; i < 40 && convoy.Convoy.Phase == ConvoyPhase.Outbound; i++)
            sim.Advance(sim.State.Now.AddHours(3));
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(convoy.Convoy.Phase == ConvoyPhase.Returning && desron.Mission == null, $"arrived: escort over ({desron.Mission?.Kind})");
    }

    // A convoy that can't sail (no sea route to where it is sent) stands down at once ((rework N2): it doesn't sit in
    // port holding its tonnage): its cargo back in the depot, its merchants' tonnage back in the pool, its frigate gone with it.
    public static void AConvoyThatCantSailStandsDown()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.Base("yokosuka").depot = true;
            campaign.convoys.merchants["US"] = new List<string> { "civ_ms_freighter_a" };
            campaign.convoys.escorts["US"] = "usn_ff_knox_84";
            campaign.bases.Add(new BaseDefinition { id = "inland", name = "Inland", side = "blue", nation = "US", kind = BaseKind.Port, lat = 45, lon = 100 });
        });
        BaseDefinition yokosuka = Base(sim, "yokosuka");
        sim.State.StockOf("yokosuka").ShipFuelT = 5000;
        double pool = sim.Flow.TonnageOf("blue");
        Assert.True(sim.Supply.Sail("blue", yokosuka, Base(sim, "inland"), new BaseStock { ShipFuelT = 2000 }) == null, "(no way there)");
        Assert.True(sim.Supply.ConvoysOf(yokosuka).Count == 0 && Math.Abs(sim.Flow.TonnageOf("blue") - pool) < 1e-6, "no convoy left, its tonnage back in the pool");
        Assert.True(sim.State.DepotEscorts.Count == 0 && sim.State.StockOf("yokosuka").ShipFuelT == 7000, "no frigate held, its cargo back");
    }

    // A convoy unloading at a port that falls puts to sea for home at once.
    public static void AConvoyUnloadingWhereAPortFallsSailsHome()
    {
        CampaignSim sim = World();
        TaskForce convoy = sim.Supply.Sail("blue", Base(sim, "yokosuka"), Base(sim, "sasebo"), new BaseStock { ShipFuelT = 2000 });
        for (int i = 0; i < 40 && convoy.Convoy.Phase == ConvoyPhase.Outbound; i++)
            sim.Advance(sim.State.Now.AddHours(3));
        Assert.True(!convoy.AtSea && convoy.PortId == "sasebo" && convoy.Convoy.Phase == ConvoyPhase.Returning, "(unloading at Sasebo)");
        sim.Invasions.Capture(Base(sim, "sasebo"), "red", new List<GroundUnit>());
        Assert.True(sim.State.TaskForces.Contains(convoy) && convoy.AtSea && convoy.Convoy.ToBaseId == "yokosuka", "away for home");
    }

    // An AI group that needs port goes where it can get what it lacks (0.19: based on stocks available and incoming
    // convoys): not the nearest port if that has nothing, but one a little further with the stocks, or a convoy on its way.
    public static void TheAiChoosesAPortByWhatItCanGetThere()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        foreach (Hull ship in group.Ships)
            ship.Ammo.Clear();
        BaseDefinition zhoushan = Base(sim, "zhoushan"), shanghai = Base(sim, "shanghai");
        sim.State.StockOf("zhoushan").Clear();
        sim.State.StockOf("zhoushan").ShipFuelT = 1e5;
        Assert.True(AiTask.PortCover(sim.State, sim.Catalog, group, zhoushan) < 0.5 && AiTask.PortCover(sim.State, sim.Catalog, group, shanghai) > 0.9,
            $"Zhoushan can't rearm it ({AiTask.PortCover(sim.State, sim.Catalog, group, zhoushan):0.00}), Shanghai can");
        var convoy = new TaskForce { Id = sim.State.NextId(), Name = "Convoy", SideId = "red", Convoy = new Convoy { ToBaseId = "zhoushan", Ships = 1 } };
        convoy.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "civ_ms_murom" });
        convoy.Convoy.Cargo.Add(sim.State.TargetOf("shanghai"));
        sim.State.TaskForces.Add(convoy);
        Assert.True(AiTask.PortCover(sim.State, sim.Catalog, group, zhoushan) > 0.9, "its convoy on the way counts");
    }

    // A save whose depot campaign.json no longer has (Kure, 0.19.1): its convoys at sea make the nearest depot of their side home.
    public static void ConvoysOfADepotNoMoreGoToAnother()
    {
        CampaignSim sim = World();
        TaskForce convoy = sim.Supply.Sail("blue", Base(sim, "kure"), Base(sim, "guam"), new BaseStock { ShipFuelT = 2000 });
        sim.State.Definition.Base("kure").depot = false;
        try
        {
            var loaded = new CampaignSim(sim.State, sim.Nav, sim.Catalog);
            Assert.True(convoy.Convoy.FromBaseId == "yokosuka" && convoy.AtSea && convoy.Convoy.Phase == ConvoyPhase.Outbound && sim.State.TaskForces.Contains(convoy),
                $"Yokosuka's now, on its way still ({convoy.Convoy.FromBaseId}, {convoy.Convoy.Phase})");
        }
        finally
        {
            sim.State.Definition.Base("kure").depot = true;
        }
    }
}
