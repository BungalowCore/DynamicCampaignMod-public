using DynamicCampaignMod.Core.Sim;

// (0.23: enemy Ka-27s hovering at 0.1 kts after a dip) The game ends a dip by its timer but raises the sonar only
// off alert, and our battles keep the AI on alert: the battle raises an AI helicopter's dipping sonar once its dip is over
// (Sim/DipWatch, Game/Battle/BattleSession.WatchDips).
internal static class DipWatchTests
{
    private static HeloSonar Down => new HeloSonar { Dipping = true, SetOn = true, On = true };

    // A dip under way (its timer above 0) is the game's: left alone. Over (the game's -1), a dipping sonar still set on or on is
    // raised; one turned off already (its cable reeling in, or retracted) is the game's to bring up, and isn't raised again.
    public static void ADipOverWithItsSonarDownIsRaised()
    {
        Assert.True(!DipWatch.LeftDown(1234.5, new[] { Down }) && !DipWatch.LeftDown(0.01, new[] { Down }), "a dip timed (its end above 0): the game's own, left alone");
        Assert.True(DipWatch.LeftDown(-1, new[] { Down }), "the dip over (-1), its sonar still set on and on: raised");
        Assert.True(DipWatch.LeftDown(-1, new[] { new HeloSonar { Dipping = true, SetOn = true } }), "set on, still coming down (not on yet): raised");
        Assert.True(DipWatch.LeftDown(-1, new[] { new HeloSonar { Dipping = true, On = true } }), "on, its turning off not taken yet: raised");
        Assert.True(!DipWatch.LeftDown(-1, new[] { new HeloSonar { Dipping = true } }), "turned off (its cable reeling in, or retracted): not raised again");
        Assert.True(!DipWatch.LeftDown(-1, new HeloSonar[0]), "no sonar: nothing to do");
    }

    // Only a working dipping sonar the game can raise counts: a towed array isn't a dip, a clip-on array the game never raises, and a
    // damaged sonar it raises no more.
    public static void OnlyAWorkingDippingSonarCounts()
    {
        Assert.True(!DipWatch.LeftDown(-1, new[] { new HeloSonar { SetOn = true, On = true } }), "a towed array, not a dipping sonar: left alone");
        Assert.True(!DipWatch.LeftDown(-1, new[] { new HeloSonar { Dipping = true, SetOn = true, On = true, ClipOn = true } }), "on a clip-on array: the game can't raise it");
        Assert.True(!DipWatch.LeftDown(-1, new[] { new HeloSonar { Dipping = true, SetOn = true, On = true, Inoperable = true } }), "damaged: the game can't raise it, not asked again");
        Assert.True(DipWatch.LeftDown(-1, new[] { new HeloSonar { SetOn = true }, new HeloSonar { Dipping = true }, Down }),
                    "any one of its sonars down is enough");
        Assert.True(DipWatch.LookSeconds >= 10 && DipWatch.LookSeconds <= 20, "looked at every 10 to 20 s of the battle's clock");
    }
}
