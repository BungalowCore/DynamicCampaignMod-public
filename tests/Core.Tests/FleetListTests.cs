using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Rework Q1.2) The Fleet panel's pure part (Core/Sim/FleetList): the filter, "short" under 30 % as
// shown, the game's damage levels, the cards' order (the player's own group first), the header's counts and the empty line.
internal static class FleetListTests
{
    public static void ShortIsUnderThirtyPercentAsShown()
    {
        Assert.True(FleetList.Percent(0.295) == 30 && FleetList.Percent(0.294) == 29 && FleetList.Percent(1.2) == 100 && FleetList.Percent(-0.1) == 0, "percent as P0 rounds, clamped");
        Assert.True(FleetList.IsShort(29, false, 80, false) && FleetList.IsShort(80, false, 29, false), "fuel or ammunition under 30 %");
        Assert.True(!FleetList.IsShort(30, false, 30, false), "30 % is not short");
        Assert.True(!FleetList.IsShort(0, true, 80, false) && !FleetList.IsShort(80, false, 0, true), "never a nuclear ship's fuel, an unarmed ship's ammunition");
    }

    public static void TheFilterListsWholeGroups()
    {
        Assert.True(FleetList.Shows(FleetFilter.All, true, false) && FleetList.Shows(FleetFilter.All, false, true), "All");
        Assert.True(FleetList.Shows(FleetFilter.AtSea, true, false) && !FleetList.Shows(FleetFilter.AtSea, false, true), "At sea");
        Assert.True(FleetList.Shows(FleetFilter.InPort, false, false) && !FleetList.Shows(FleetFilter.InPort, true, true), "In port");
        Assert.True(FleetList.Shows(FleetFilter.Short, true, true) && !FleetList.Shows(FleetFilter.Short, false, false), "Short: a group with a short ship");
        Assert.True(FleetList.EmptyText(FleetFilter.Short, 3) == "No ship short of fuel or ammunition." && FleetList.EmptyText(FleetFilter.AtSea, 0) == "No task forces.", "the empty line");
    }

    public static void DamageAtTheGamesLevels()
    {
        Assert.True(FleetList.Damage(0) == DamageLevel.None && FleetList.Damage(0.004) == DamageLevel.None && FleetList.Damage(0.005) == DamageLevel.Light, "under 0.5 % none");
        Assert.True(FleetList.Damage(0.49) == DamageLevel.Light && FleetList.Damage(0.5) == DamageLevel.Moderate && FleetList.Damage(0.749) == DamageLevel.Moderate
                    && FleetList.Damage(0.75) == DamageLevel.Heavy && FleetList.Damage(1) == DamageLevel.Heavy, "the game's thresholds, half and three quarters");
        Assert.True(FleetList.DamageText(DamageLevel.None) == "" && FleetList.DamageText(DamageLevel.Moderate) == "Moderate", "the pill's word, the brush key's part");
    }

    public static void TheOwnGroupFirstThenByName()
    {
        var a = new TaskForce { Id = 1, Name = "bravo" };
        var b = new TaskForce { Id = 2, Name = "Alpha" };
        var c = new TaskForce { Id = 3, Name = "Charlie" };
        var list = new System.Collections.Generic.List<TaskForce> { a, b, c };
        list.Sort((x, y) => FleetList.Compare(x, y, 0, true));
        Assert.True(list[0] == b && list[1] == a && list[2] == c, "by name, case aside");
        list.Sort((x, y) => FleetList.Compare(x, y, 3, true));
        Assert.True(list[0] == c && list[1] == b, "his own first");
        list.Sort((x, y) => FleetList.Compare(x, y, 3, false));
        Assert.True(list[0] == c && list[1] == a && list[2] == b, "his own first, the rest the other way");
        Assert.True(FleetList.Context(15, 61) == "15 task forces · 61 ships" && FleetList.Context(1, 1) == "1 task force · 1 ship", "the header's line");
    }
}
