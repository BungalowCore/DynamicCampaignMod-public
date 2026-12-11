using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class StrategyTests
{
    private static TaskForce TaskForce(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // Every held base pays its income at 00:00Z, once per day.
    public static void HeldBasesPayTheirIncomeEveryDay()
    {
        CampaignSim sim = TestWorld.NewSim();
        int start = sim.State.PointsOf("blue"), income = sim.Economy.IncomePerDay("blue");
        Assert.True(income > 0, "blue holds bases with income");
        sim.Advance(sim.State.Now.AddHours(23));
        Assert.True(sim.State.PointsOf("blue") == start, "nothing before midnight");
        sim.Advance(sim.State.Now.AddHours(2));
        Assert.True(sim.State.PointsOf("blue") == start + income, "one day's income after midnight");
        sim.Advance(sim.State.Now.AddDays(2));
        Assert.True(sim.State.PointsOf("blue") == start + 3 * income, "and every day after");
        Assert.True(sim.State.IncomeHistory.Count(r => r.SideId == "blue") == 3, "three payments recorded");

        sim.State.BaseOwner["yokosuka"] = "red";
        Assert.True(sim.Economy.IncomePerDay("blue") == income - sim.State.Base("yokosuka").income, "a lost base stops paying");
    }

    // In port, ships change task force: a new one from selected ships, ships moved into another; an emptied
    // task force is gone, speeds follow the slowest ship.
    public static void TaskForcesAreComposedInPort()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce kittyHawk = TaskForce(sim, "CVBG Kitty Hawk");
        TaskForce desron = TaskForce(sim, "DESRON 15");
        Assert.True(kittyHawk.PortId == "yokosuka" && desron.PortId == "yokosuka", "both in Yokosuka");

        TaskForce sag = sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (kittyHawk, 1), (desron, 0) }, "SAG 1");
        Assert.True(sag != null && sag.Name == "SAG 1" && sag.PortId == "yokosuka", "new task force in port");
        Assert.True(sag.Ships.Select(s => s.UnitIni).SequenceEqual(new[] { "usn_cg_leahy", "usn_ddg_adams_late" }), $"leahy and adams, got {string.Join(",", sag.Ships.Select(s => s.UnitIni))}");
        Assert.True(kittyHawk.Ships.Count == 3 && desron.Ships.Count == 2, "taken from their task forces");

        Assert.True(sim.Orders.MoveShips(new List<(TaskForce, int)> { (desron, 0), (desron, 1) }, kittyHawk) == null, "moved");
        Assert.True(!sim.State.TaskForces.Contains(desron), "DESRON 15 emptied and gone");
        Assert.True(kittyHawk.Ships.Count == 5, "Kitty Hawk group now 5 ships");

        sim.Orders.Sortie(sag);
        Assert.True(sim.Orders.MoveShips(new List<(TaskForce, int)> { (sag, 0) }, kittyHawk) != null, "no transfer from a task force at sea");
        Assert.True(sim.Orders.Rename(kittyHawk, "  Carrier Group 5 ") == null && kittyHawk.Name == "Carrier Group 5", "renamed");
    }
}
