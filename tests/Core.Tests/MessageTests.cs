using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MessageTests
{
    // The feed keeps the player's messages (not the enemy's), the last FeedSize of them, and counts them all.
    public static void FeedKeepsOurMessages()
    {
        CampaignSim sim = TestWorld.NewSim();
        int before = sim.State.FeedTold;
        sim.State.Tell("blue", "ours", MessageKind.Fleet, MessageLevel.Routine);
        sim.State.Tell("red", "theirs", MessageKind.Fleet, MessageLevel.Routine);
        Assert.True(sim.State.Feed.Last().Text == "ours" && !sim.State.Feed.Any(m => m.Text == "theirs"), "ours only");
        Assert.True(sim.State.FeedTold == before + 1, "counted");
        int notable = sim.State.FeedNotable;
        Assert.True(notable == sim.State.Feed.Count(m => m.Level != MessageLevel.Routine), "(the badge's count so far)");
        sim.State.Tell("blue", "routine", MessageKind.Air, MessageLevel.Routine);
        Assert.True(sim.State.FeedNotable == notable, "routine: not for the badge");
        sim.State.Tell("blue", "notice", MessageKind.Supply, MessageLevel.Notice);
        Assert.True(sim.State.FeedNotable == notable + 1, "a notice: for the badge");
        before = sim.State.FeedTold - 1;
        for (int i = 0; i < CampaignState.FeedSize + 10; i++)
            sim.State.Tell("blue", $"n{i}");
        Assert.True(sim.State.Feed.Count == CampaignState.FeedSize && sim.State.Feed.Last().Text == $"n{CampaignState.FeedSize + 9}", "the last FeedSize kept");
        Assert.True(sim.State.FeedTold == before + 1 + CampaignState.FeedSize + 10, "all counted");
    }

    // A contact is an alert (it pauses the game), in the Contacts category, where the contact is; a flight taking off
    // is routine (the feed only).
    public static void ContactsAreAlertsFlightsRoutine()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        // (0.22.1) Taking off by itself once armed (LAUNCH while still arming): a notice, it holds over its field for orders; launched at the
        // player's own click when already armed: routine.
        SideMessage up = sim.State.Feed.Last(m => m.Text.Contains("Eagle 1 airborne"));
        Assert.True(up.Kind == MessageKind.Air && up.Level == MessageLevel.Notice && up.MoverId != 0 && up.Text.Contains("holding over the field")
                    && up.FlightReady && !new PauseChoices { Air = true }.Pauses(up),
            "airborne by itself: a notice (a toast that never pauses), air, about the flight");
        PendingFlight held = sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 2, "Eagle 2", launchWhenReady: false, out _);
        sim.Advance(sim.State.Now.AddMinutes(20));
        sim.Air.Launch(held);
        SideMessage clicked = sim.State.Feed.Last(m => m.Text.Contains("Eagle 2 airborne"));
        Assert.True(clicked.Level == MessageLevel.Routine, "launched at the player's click: routine");

        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group"), flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        frunze.Position = new GeoPoint(39.5, 134.5);
        flotilla.Position = GeoPoint.Offset(frunze.Position, 150, 90);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement contact = sim.State.PendingEngagement;
        SideMessage told = sim.State.Feed.Last(m => m.Kind == MessageKind.Contact);
        Assert.True(contact != null && told.Level == MessageLevel.Alert && told.Where is GeoPoint at && GeoPoint.DistanceNm(at, contact.Point) < 0.1,
                    "contact: an alert, where it is");
    }
}
