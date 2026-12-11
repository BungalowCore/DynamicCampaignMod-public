using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 7, item 1, "Battalions aboard") A group with landing ships reads its battalions even with none aboard:
// "n of lift" and what comes next (Invasions.BattalionsReadout), from the clocks Reembark, RefillWorn and Consolidation already keep.
internal static partial class Package7UiTests
{
    // ((Item 8) Our beachheads' map layer: wired as the enemy's (attached, refreshed on the throttled tick, detached), drawn on change from
    // OurBeachheads, nothing per frame.)
    public static void OurBeachLayerIsBakedAndWired()
    {
        string ui = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));
        string campaign = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "CampaignUI.cs")), layer = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Map", "OurBeachLayer.cs"));
        Assert.True(campaign.Contains("new OurBeachLayer(sim, OpenFrontsRow)") && campaign.Contains("_ourBeaches.Attach") && campaign.Contains("_ourBeaches.Refresh")
                    && campaign.Contains("_ourBeaches.Detach"), "wired");
        Assert.True(layer.Contains("OurBeachheads.Marks(") && layer.Contains("OurBeachheads.Sign(") && !layer.Contains("CompositionTarget") && !layer.Contains("Rendering +="),
                    "drawn on change, nothing per frame");
    }

    public static void ALandingGroupReadsItsBattalionsAndWhenTheyComeBack()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.ground.lift["usn_lha_tarawa"] = 3);
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.First(t => t.Name == "ARG Tarawa");
        int lift = sim.Invasions.LiftOf(group);
        TaskForce plain = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && sim.Invasions.LiftOf(t) == 0);
        Assert.True(sim.Invasions.BattalionsReadout(plain) == null, "no landing ships: nothing");

        // Whole: "7 of 7 aboard".
        Invasions.LiftReadout whole = sim.Invasions.BattalionsReadout(group);
        Assert.True(whole.Bar == $"{lift} of {lift} aboard" && whole.Details == whole.Bar && whole.Countdown == null && whole.Card == $"{lift} battalion{(lift == 1 ? "" : "s")}",
                    $"whole: {whole.Bar} / {whole.Card}");

        // Gone ashore as a front's division, at sea: back only in port.
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        foreach (Hull ship in group.Ships.Where(s => sim.Invasions.LiftOf(s) > 0))
            sim.Invasions.SetEmpty(ship);
        Invasions.LiftReadout atSea = sim.Invasions.BattalionsReadout(group);
        Assert.True(atSea.Aboard == 0 && atSea.Bar == $"0 of {lift} · back only in port" && atSea.Countdown == null
                    && atSea.Details == $"0 of {lift} aboard · back only in port (24 h at a naval base or depot of ours, 48 h in another port of ours)", $"at sea: {atSea.Bar} / {atSea.Details}");

        // In a naval base of ours, 6 h in: back in 18 h.
        BaseDefinition port = state.Definition.bases.First(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == "blue");
        group.PortId = port.id;
        group.Route.Clear();
        foreach (EmptyLift empty in state.Fronts.EmptyShips)
            empty.InPortSince = state.Now.AddHours(-6);
        Invasions.LiftReadout inPort = sim.Invasions.BattalionsReadout(group);
        Assert.True(inPort.Bar == $"0 of {lift} · back in 18 h" && inPort.Countdown == "battalions back in 18 h" && inPort.Card == $"0 of {lift} battalions, back in 18 h"
                    && inPort.Details == $"0 of {lift} aboard · back in 18 h here (a naval base: 24 h in port; 48 h in a lesser port of ours)", $"in port: {inPort.Bar} / {inPort.Details} / {inPort.Card}");
        Assert.True(BaseScreenList.GroupLine(group.Ships.Count, 0, 0, inPort.Card) == $"{group.Ships.Count} ship{(group.Ships.Count == 1 ? "" : "s")} · ready · 0 of {lift} battalions, back in 18 h",
                    "the base's card line");
        Assert.True(BaseScreenList.GroupLine(3, 0, 2) == "3 ships · ready · 2 battalions", "without a readout: as before");
    }

    // ((1.0.3, B2; "my Wasp has been sitting at Pearl Harbour for 3 days and its still go no troops") Ashore consolidating a port they took:
    // DETAILS says plainly that the date brings them back, wherever she is, not the time in port.
    public static void BattalionsConsolidatingSayTheDateBringsThem()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.ground.lift["usn_lha_tarawa"] = 3);
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.First(t => t.Name == "ARG Tarawa");
        int lift = sim.Invasions.LiftOf(group);
        BaseDefinition taken = state.Definition.bases.First(b => state.OwnerOf(b.id) == "blue");
        foreach (Hull ship in group.Ships.Where(s => sim.Invasions.LiftOf(s) > 0))
            state.Consolidating.Add(new Consolidation { ShipId = ship.Id, BaseId = taken.id, Until = state.Now.AddDays(2) });
        Invasions.LiftReadout held = sim.Invasions.BattalionsReadout(group);
        string clause = $"{lift} ashore at {taken.name} until {TimeText.Day(state.Now.AddDays(2))}";
        Assert.True(held.Aboard == 0 && held.Bar == $"0 of {lift} · {clause}" && held.Countdown == null
                    && held.Details == $"0 of {lift} aboard · {clause} (consolidating the port they took, 3 days: aboard again then, wherever she is; time in port doesn't bring them sooner)",
                    $"{held.Bar} / {held.Details}");
        state.Consolidating.Clear();
        Assert.True(sim.Invasions.BattalionsReadout(group).Bar == $"{lift} of {lift} aboard", "the date passed: aboard");
    }

    // ((1.0.3, B2: Workshop landing ships get no default lift) Every class of the game's with the Landing role (not a
    // carrier, CVS or replenishment ship) that a campaign names anywhere in its campaign.json has its lift there (ground.lift): a landing ship of
    // the base game never carries none.
    public static void EveryLandingShipACampaignNamesHasItsLift()
    {
        var token = new System.Text.RegularExpressions.Regex("\"([a-z]+_[a-z0-9_\\-]+)");
        int seen = 0;
        foreach (var (id, year) in new[] { ("east_asia_1985", 1985), ("pacific_1985_red_tide", 1985), ("atlantic_1972_hold_the_gap", 1972),
                                           ("atlantic_1972_red_storm_rising", 1972), ("black_sea_1985_tutorial", 1985) })
        {
            string path = TestPaths.Campaign(id);
            CampaignDefinition definition = CampaignDefinition.Load(path);
            SnapshotCatalog catalog = SnapshotCatalog.Load(year);
            string text = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path)
                : System.IO.File.ReadAllText(System.IO.Path.Combine(path, "campaign.json"));
            var named = token.Matches(text).Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).Distinct()
                .Where(u => catalog.Data.Ships.TryGetValue(u, out ShipSpec s) && s.HasRole("Landing") && !s.HasRole("CVS") && !s.HasRole("Carrier") && !s.HasRole("RAS"))
                .ToList();
            seen += named.Count;
            List<string> without = named.Where(u => !definition.ground.lift.TryGetValue(u, out int n) || n <= 0).ToList();
            Assert.True(without.Count == 0, $"{id}: landing ships with no lift: {string.Join(", ", without)} (named: {string.Join(", ", named)})");
        }
        Assert.True(seen > 0, "landing ships named in the campaigns");
    }
}
