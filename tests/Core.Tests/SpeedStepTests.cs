using System;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.1 rq-speed) A task force's telegraph step on the map: Half, Standard or Full at its slowest ship's knots for that
// step (FixedCatalog: 2/3, 1, 4/3 of its 20 kn); Half burns as Standard; the player's groups only (the AI's and a group handed to its commander
// sail at Standard); saved, an older save at Standard.
// ((1.0.1: no flank speed on the campaign map, ahead full costs 3x the fuel) No Flank on the map, Full 3x the fuel
// a mile; a group saved at Flank loads at Full.)
internal static class SpeedStepTests
{
    private static TaskForce Desron(CampaignSim sim) => sim.State.TaskForces.First(t => t.Name == "DESRON 15");

    public static void AStepSetsItsSpeedAndItsBurn()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Desron(sim);
        Assert.True(desron.Telegraph == SpeedStep.Standard && Math.Abs(desron.SpeedKnots - 20) < 1e-9, $"Standard by default, 20 kn ({desron.SpeedKnots})");
        Assert.True(sim.Orders.SetSpeedStep(desron, SpeedStep.Full) == null && Math.Abs(desron.SpeedKnots - 80.0 / 3) < 1e-9, $"in port: Full for the next sortie ({desron.SpeedKnots})");
        Assert.True(Math.Abs(Logistics.StepKnots(desron, sim.Catalog, SpeedStep.Half) - 40.0 / 3) < 1e-9 && Logistics.Pacer(desron, sim.Catalog, SpeedStep.Full).Ship == desron.Ships[0],
                    "each step's knots, the pacer");
        sim.Orders.Sortie(desron);
        Assert.True(Math.Abs(desron.SpeedKnots - 80.0 / 3) < 1e-9 && Math.Abs(Movement.SpeedOf(desron) - 80.0 / 3) < 1e-9, "sortied at Full");

        // Fuel a mile: Standard and Half as today, Full 3x.
        double Burnt(SpeedStep step)
        {
            desron.Telegraph = step;
            foreach (Hull ship in desron.Ships)
                ship.Fuel = 1;
            sim.Logistics.Burn(desron, 100);
            return 1 - desron.Ships[0].Fuel;
        }
        double standard = Burnt(SpeedStep.Standard);
        Assert.True(standard > 0 && Math.Abs(Burnt(SpeedStep.Half) - standard) < 1e-12, "Half burns as Standard");
        Assert.True(Logistics.FullBurn == 3 && Math.Abs(Burnt(SpeedStep.Full) - standard * 3) < 1e-12, "Full 3x");
        // The MISSION panel's time on station reckons with it.
        foreach (Hull ship in desron.Ships)
            ship.Fuel = 1;
        desron.Telegraph = SpeedStep.Standard;
        desron.SpeedKnots = Logistics.SpeedOf(desron, sim.Catalog);
        double atStandard = MissionPreview.StationHours(sim.Catalog, desron, 0) ?? 0;
        desron.Telegraph = SpeedStep.Full;
        desron.SpeedKnots = Logistics.SpeedOf(desron, sim.Catalog);
        double atFull = MissionPreview.StationHours(sim.Catalog, desron, 0) ?? 0;
        Assert.True(Math.Abs(atFull - atStandard / 3 * 20 / (80.0 / 3)) < 1e-6, $"a third of the miles, at 4/3 the speed ({atStandard:0} h, {atFull:0} h)");
    }

    public static void OnlyThePlayersGroupsTakeIt()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce red = sim.State.TaskForces.First(t => t.SideId != "blue" && t.Convoy == null);
        double before = red.SpeedKnots;
        Assert.True(sim.Orders.SetSpeedStep(red, SpeedStep.Full) != null && red.Telegraph == SpeedStep.Standard && red.SpeedKnots == before, "the enemy's: refused");

        // Handed to its commander: back at Standard at the next step.
        TaskForce desron = Desron(sim);
        sim.Orders.Sortie(desron);
        Assert.True(sim.Orders.SetSpeedStep(desron, SpeedStep.Full) == null, "(Full)");
        CommandTree tree = sim.State.Command;
        CommandNode node = tree?.NodeOf(desron.Id);
        Assert.True(node != null, "(its node)");
        tree.Set(node, Automation.Automatic);
        Assert.True(!Logistics.PlayerSetsSpeed(sim.State, desron) && sim.Orders.SetSpeedStep(desron, SpeedStep.Half) != null, "under its commander: no step order");
        sim.Logistics.KeepSpeedSteps();
        Assert.True(desron.Telegraph == SpeedStep.Standard && Math.Abs(desron.SpeedKnots - 20) < 1e-9, $"back at Standard ({desron.SpeedKnots})");
        // A step left on a group that went elsewhere goes back at the sim's step.
        tree.Set(node, Automation.Manual);
        Assert.True(sim.Orders.SetSpeedStep(desron, SpeedStep.Full) == null, "(Full again)");
        tree.Set(node, Automation.Automatic);
        sim.Advance(sim.State.Now.AddMinutes(30));
        Assert.True(desron.Telegraph == SpeedStep.Standard, "the step's sweep in the campaign's step");
    }

    public static void ItIsSavedAndAnOlderSaveSailsAtStandard()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Desron(sim);
        Assert.True(sim.Orders.SetSpeedStep(desron, SpeedStep.Full) == null, "(Full)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 19), CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        Assert.True(Regex.IsMatch(saved, "\"Telegraph\":\\s*\"Full\""), "saved by name");
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.TaskForces.First(t => t.Id == desron.Id).Telegraph == SpeedStep.Full, $"loaded ({refused})");
        CampaignState older = CampaignSave.Read(saved.Replace("\"Telegraph\"", "\"TelegraphGone\""), sim.State.Definition, out _, out string olderRefused);
        Assert.True(older != null && older.TaskForces.All(t => t.Telegraph == SpeedStep.Standard), $"an older save: Standard ({olderRefused})");
    }

    // ((1.0.1: no flank speed on the campaign map, ahead full costs 3x the fuel) No Flank step on the map; a group
    // saved at Flank (a 1.0.1 pre-release build's) loads at Full, by name or as its old number (3), the rest of the save as it was; Full burns 3x a mile.
    public static void ASaveAtFlankLoadsAtFullAndFullBurnsThreeTimes()
    {
        Assert.True(!Enum.GetNames(typeof(SpeedStep)).Contains("Flank") && Enum.GetValues(typeof(SpeedStep)).Length == 3, "Half, Standard, Full: no Flank on the map");
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Desron(sim);
        Assert.True(sim.Orders.SetSpeedStep(desron, SpeedStep.Full) == null, "(Full)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 22), CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        foreach (string flank in new[] { "\"Flank\"", "3" })
        {
            string atFlank = Regex.Replace(saved, "(\"Telegraph\":\\s*)\"Full\"", m => m.Groups[1].Value + flank);
            Assert.True(atFlank != saved, $"(the save at Flank, {flank})");
            CampaignState loaded = CampaignSave.Read(atFlank, sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null && loaded.TaskForces.First(t => t.Id == desron.Id).Telegraph == SpeedStep.Full
                        && loaded.TaskForces.Where(t => t.Id != desron.Id).All(t => t.Telegraph == SpeedStep.Standard), $"saved at Flank ({flank}): loads at Full ({refused})");
        }
        // ((GM takeover, package 1) Its saved knots Flank's (here 99): at Full's once loaded, not kept until a new order.)
        desron.SpeedKnots = 99;
        string fast = Regex.Replace(CampaignSave.Write(sim.State, header), "(\"Telegraph\":\\s*)\"Full\"", m => m.Groups[1].Value + "\"Flank\"");
        CampaignState reread = CampaignSave.Read(fast, sim.State.Definition, out _, out string why);
        Assert.True(reread != null, why);
        var resumed = new CampaignSim(reread, TestWorld.Nav, sim.Catalog);
        TaskForce again = reread.TaskForces.First(t => t.Id == desron.Id);
        Assert.True(again.Telegraph == SpeedStep.Full && again.SpeedKnots == Logistics.SpeedOf(again, sim.Catalog) && again.SpeedKnots < 99,
                    $"Flank's knots gone at the load: {again.SpeedKnots} (Full {Logistics.SpeedOf(again, sim.Catalog)})");

        // A mile at Full: three times Standard's fuel.
        foreach (Hull ship in desron.Ships)
            ship.Fuel = 1;
        desron.Telegraph = SpeedStep.Standard;
        sim.Logistics.Burn(desron, 50);
        double standard = 1 - desron.Ships[0].Fuel;
        foreach (Hull ship in desron.Ships)
            ship.Fuel = 1;
        desron.Telegraph = SpeedStep.Full;
        sim.Logistics.Burn(desron, 50);
        double full = 1 - desron.Ships[0].Fuel;
        Assert.True(standard > 0 && Math.Abs(full - 3 * standard) < 1e-12 && Logistics.BurnFactor(desron) == 3, $"Full burns 3x a mile ({standard:0.0000}, {full:0.0000})");
    }
}
