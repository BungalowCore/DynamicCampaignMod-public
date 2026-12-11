using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 7, item 4) The Options' "Show award windows" off (Awards.Quiet): an award is told in one
// line with its points and where it went, and stops no fast-forward; on, as before (its deed in the line, the Award stop).
internal static partial class Package7UiTests
{
    public static void AwardWindowsOffTellOneLineAndStopNothing()
    {
        CampaignSim sim = AwardsTests.World();
        Awards.Tick(sim.State);
        try
        {
            Award on = Awards.Give(sim.State, AwardBook.Ids.BronzeStar, "an enemy warship sunk", "east of Okinawa", 12);
            SideMessage told = sim.State.Messages.Last();
            Assert.True(told.Text == $"Decorated: the {on.Name} (an enemy warship sunk)." && told.Stop == FastForwardStop.Award, $"on: as before ({told.Text}, {told.Stop})");

            Awards.WindowsOff = () => true;
            Assert.True(Awards.Quiet, "(off)");
            Award off = Awards.Give(sim.State, AwardBook.Ids.Commendation, "an enemy warship sunk", "east of Okinawa", 12);
            told = sim.State.Messages.Last();
            Assert.True(told.Text.StartsWith($"Decorated: the {off.Name}, +{off.Points} promotion points (now ") && told.Text.EndsWith("). It is in your Service Record."),
                        told.Text);
            Assert.True(told.Stop == FastForwardStop.None && told.Level == MessageLevel.Notice, $"no fast-forward stop ({told.Stop})");
            Assert.True(!sim.State.Service.Awards.Last().Shown, "(read by the UI as the line comes up)");
        }
        finally
        {
            Awards.WindowsOff = null;
        }
    }
}
