using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5, item 14) A player sank neutral merchants and rescued their crews for 40
// points and a medal. Neutral survivors earn nothing now (the game's total less those, Rescues.TotalOf); sinking a neutral merchant or fishing
// boat costs whoever did it renown, war will and, in Career, the player's promotion points (Battles.NeutralShipsSunk).
internal static class NeutralShippingTests
{
    private const string Tide = "pacific_1985_red_tide";

    // (Who sank it is not decided at the first look: a vessel seen sinking with no kill of its score credited yet waits; the
    // kill credited a look later names the sinker (the latest of its score); with none for the whole kill window, or the battle being left, no one.)
    public static void TheSinkerIsLookedForUntilTheKillIsCredited()
    {
        var kills = new List<(float At, bool Ours, bool Allied, float Score)>();
        const float window = 300;
        Assert.True(SinkingAttribution.Match(kills, 40) < 0 && SinkingAttribution.Waits(100, 100, false, false, window), "seen sinking, no kill yet: it waits");
        kills.Add((101, false, false, 25));
        kills.Add((102, true, false, 40));
        int kill = SinkingAttribution.Match(kills, 40);
        Assert.True(kill == 1 && kills[kill].Ours && !SinkingAttribution.Waits(100, 102, true, false, window), "the kill credited a look later: ours");
        Assert.True(SinkingAttribution.Match(kills, 0) < 0, "a score of 0 matches nothing");
        Assert.True(SinkingAttribution.Waits(100, 399, false, false, window) && !SinkingAttribution.Waits(100, 400, false, false, window), "no kill for the whole window: no one");
        Assert.True(!SinkingAttribution.Waits(100, 150, false, true, window), "the battle left: settled now");
    }

    // 40 survivors picked up by our side as the game counts them, all from neutral rafts: no procurement points, no promotion points, and his
    // command's total under the citation's 40; 45 with 40 of them neutral: 5, one point.
    public static void NeutralSurvivorsGiveNothing()
    {
        var plan = new BattlePlan { GameRescuedOurs = 40, NeutralRescuedOurs = 40, GameRescuedTheirs = 12, NeutralRescuedTheirs = 2 };
        Assert.True(Rescues.TotalOf(plan, true) == 0 && Rescues.TotalOf(plan, false) == 10, $"totals less the neutrals ({Rescues.TotalOf(plan, true)}, {Rescues.TotalOf(plan, false)})");
        Assert.True(Rescues.ProcurementPoints(Rescues.TotalOf(plan, true)) == 0 && Rescues.PromotionPoints(Rescues.TotalOf(plan, true)) == 0, "no points");
        var (rescued, _) = Rescues.ByHim(plan, "blue", new HashSet<string> { "his" });
        Assert.True(rescued == 0 && rescued < Rescues.CitationRescued, $"no citation ({rescued})");
        plan.GameRescuedOurs = 45;
        Assert.True(Rescues.TotalOf(plan, true) == 5 && Rescues.ProcurementPoints(5) == 1, "our own 5 still count");
    }

    // Red Tide played by red, a battle with two neutral merchants and a fishing boat: `ours` sunk by red (the player), `theirs` by blue.
    private static (CampaignSim Sim, BattlePlan Plan) Battle()
    {
        CampaignDefinition definition = LandFrontTests.Definition(Tide);
        CampaignState state = StateFactory.Create(definition, SnapshotCatalog.Load(definition.start.Year), new StartOptions { NewRules = true, PlayerSideId = "red" });
        CampaignSim sim = LandOutcomeTests.Load(state, Tide).Sim;
        var at = new GeoPoint(34, 130);
        var engagement = new Engagement { Id = state.NextId(), Point = at, At = state.Now, PlayerSideId = "red", EnemySideId = "blue" };
        var plan = new BattlePlan { Engagement = engagement };
        plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Merchant, Tag = "n1", UnitIni = "civ_ms_freighter_a", Position = at });
        plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Merchant, Tag = "n2", UnitIni = "civ_ms_freighter_a", Position = at });
        plan.Neutrals.Add(new NeutralUnit { Kind = NeutralKind.Fishing, Tag = "n3", UnitIni = "civ_ms_freighter_a", Position = at });
        return (sim, plan);
    }

    // Our sinking of a neutral merchant: renown (40 % of an airliner's), war will (40 % of its) and, in Career, 5 promotion points; told.
    public static void OurSinkingOfANeutralCosts()
    {
        var (sim, plan) = Battle();
        CampaignState state = sim.State;
        state.Renown["red"] = 500;
        double will = WarWill.Of(state, "red");
        sim.Battles.NeutralShipsSunk(plan, new[] { ("n1", "red", "MV Test", false) });
        int renown = (int)Math.Round(Battles.AirlinerRenown * Battles.NeutralMerchantShare);
        double lost = state.Definition.warWill.airliner * Battles.NeutralMerchantShare;
        Assert.True(state.RenownOf("red") == 500 - renown, $"-{renown} renown ({state.RenownOf("red")})");
        Assert.True(Math.Abs(WarWill.Of(state, "red") - (will - lost)) < 1e-6, $"-{lost} war will ({will} -> {WarWill.Of(state, "red")})");
        Assert.True(state.Messages.Any(m => m.SideId == "red" && m.Text.StartsWith("Our forces sank a neutral merchant")), "told");

        var (career, plan2) = Battle();
        career.State.Mode = CampaignMode.Career;
        int before = career.State.Service.Points;
        career.Battles.NeutralShipsSunk(plan2, new[] { ("n1", "red", "MV Test", false), ("n3", "red", "Boat", false), ("n2", "red", "MV Allied", true) });
        Assert.True(career.State.Service.Points == before - Battles.MerchantPromotionPoints - Battles.FishingPromotionPoints
                    && career.State.Service.Events.Any(e => e.Kind == Battles.NeutralRecordKind),
                    $"Career: -{Battles.MerchantPromotionPoints + Battles.FishingPromotionPoints} promotion points for his own, none for the allies' ({before} -> {career.State.Service.Points})");
    }

    // The enemy's sinking of one costs us nothing (he pays), and one no side was found to have sunk costs no one.
    public static void AnEnemySinkingCostsUsNothing()
    {
        var (sim, plan) = Battle();
        CampaignState state = sim.State;
        state.Renown["red"] = 500;
        state.Renown["blue"] = 500;
        double ours = WarWill.Of(state, "red"), theirs = WarWill.Of(state, "blue");
        int points = state.Service.Points;
        sim.Battles.NeutralShipsSunk(plan, new[] { ("n1", "blue", "MV Test", false), ("n2", (string)null, "MV Lost", false) });
        Assert.True(state.RenownOf("red") == 500 && Math.Abs(WarWill.Of(state, "red") - ours) < 1e-9 && state.Service.Points == points, "nothing to us");
        Assert.True(state.RenownOf("blue") < 500 && WarWill.Of(state, "blue") < theirs, "the enemy pays for his");
        Assert.True(state.Messages.Any(m => m.SideId == "red" && m.Text.StartsWith("The enemy sank a neutral merchant")), "told");
    }
}
