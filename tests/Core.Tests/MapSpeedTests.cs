using DynamicCampaignMod.Core.Sim;

// (Rework E1: no 2x on the campaign map) The campaign map's time steps: x1, x5, x10, x30, x100, x300,
// x1000, x3000, the time controls' + and - stepping through them (Game/Patches/TimeStepPatch), and a resume speed saved from the
// older list moved to the nearest step kept (Game/Session/ModOptions.Load).
internal static class MapSpeedTests
{
    public static void TheMapStepsAreTheList()
    {
        Assert.True(string.Join(",", MapSpeeds.Steps) == "1,5,10,30,100,300,1000,3000", $"steps: {string.Join(",", MapSpeeds.Steps)}");
        Assert.True(!MapSpeeds.IsStep(2) && MapSpeeds.IsStep(30), "x2 is not a map step, x30 is");
        // (A float read back from options.json a hair off a step is still that step.)
        Assert.True(MapSpeeds.IsStep(1.0005f), "x1.0005 is x1");
    }

    public static void PlusAndMinusWalkTheStepsAndStopAtTheEnds()
    {
        float speed = 1;
        string up = "";
        for (int i = 0; i < 9; i++)
            up += (speed = MapSpeeds.Next(speed, up: true)) + ",";
        Assert.True(up == "5,10,30,100,300,1000,3000,3000,3000,", $"up: {up}");
        string down = "";
        for (int i = 0; i < 9; i++)
            down += (speed = MapSpeeds.Next(speed, up: false)) + ",";
        Assert.True(down == "1000,300,100,30,10,5,1,1,1,", $"down: {down}");
    }

    public static void FromASpeedOffTheListTheNextStepInThatDirection()
    {
        // The game's x2 or x20 (a speed kept from before, or the game's own steps): + to the step above, - to the step below.
        Assert.True(MapSpeeds.Next(2, up: true) == 5 && MapSpeeds.Next(2, up: false) == 1, "x2: x5 up, x1 down");
        Assert.True(MapSpeeds.Next(20, up: true) == 30 && MapSpeeds.Next(20, up: false) == 10, "x20: x30 up, x10 down");
        Assert.True(MapSpeeds.Next(5000, up: false) == 3000 && MapSpeeds.Next(0.5f, up: true) == 1, "x5000 down to x3000, x0.5 up to x1");
        Assert.True(MapSpeeds.Next(0.5f, up: false) == 1, "below x1, - stays at x1 on the map");
    }

    public static void AnOldResumeSpeedMapsToTheNearestKeptStep()
    {
        // The 0.22.1 list's speeds no longer on the map, by ratio.
        (float old, float kept)[] cases = { (2, 1), (3, 5), (20, 30), (50, 30), (200, 300), (500, 300), (2000, 3000) };
        foreach (var (old, kept) in cases)
            Assert.True(MapSpeeds.Nearest(old) == kept, $"x{old} -> x{MapSpeeds.Nearest(old)}, expected x{kept}");
        foreach (float step in MapSpeeds.Steps)
            Assert.True(MapSpeeds.Nearest(step) == step, $"x{step} kept");
        Assert.True(MapSpeeds.Nearest(0.5f) == 1 && MapSpeeds.Nearest(5000) == 3000, "clamped to x1 .. x3000");
        // A tie by ratio (√5, as far from x1 as from x5): the faster step.
        float tie = (float)System.Math.Sqrt(5);
        Assert.True(MapSpeeds.Nearest(tie) == 5, $"x{tie} -> x{MapSpeeds.Nearest(tie)}, expected x5");
    }
}
