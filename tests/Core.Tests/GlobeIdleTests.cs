using DynamicCampaignMod.Core.Geo;

// ((Globe map, package 5: the map no longer rendered when nothing changed or when it is covered) The awake/asleep decision
// UI/Map/GlobeIdle makes for the globe's two game cameras (Core/Geo/IdleCounter): a wake renders exactly its frames, the frame it comes in
// included; the campaign UI's heartbeat exactly one; a running clock or a fast-forward never sleeps; a covering window sleeps whatever the
// clock, and closing it wakes the map.
internal static class GlobeIdleTests
{
    // Frames rendered from now on with the clock paused, until the first asleep one (at most 10).
    private static int Rendered(IdleCounter idle)
    {
        int n = idle.Asleep ? 0 : 1;
        for (int k = 0; k < 10 && !idle.Frame(clockRunning: false, fastForward: false); k++)
            n++;
        return n;
    }

    public static void AWakeRendersExactlyItsFrames()
    {
        var idle = new IdleCounter(3);
        Assert.True(idle.Frame(false, false), "paused, nothing woken: asleep");
        idle.Wake(3);
        Assert.True(!idle.Asleep, "the frame of the wake is rendered");
        Assert.True(!idle.Frame(false, false) && !idle.Frame(false, false), "and the next two");
        Assert.True(idle.Frame(false, false), "then asleep: three frames in all");
    }

    public static void TheHeartbeatRendersOneFrame()
    {
        var idle = new IdleCounter(3);
        idle.Frame(false, false);
        idle.Wake(1);
        Assert.True(Rendered(idle) == 1, "the heartbeat: one frame, not AwakeFrames");
    }

    public static void AWakeDuringTheCountRestartsIt()
    {
        var idle = new IdleCounter(3);
        idle.Wake(3);
        idle.Frame(false, false);
        idle.Frame(false, false);
        idle.Wake(3);
        Assert.True(Rendered(idle) == 3, "a new wake: three frames again from it");
    }

    public static void AShorterWakeNeverCutsALongerOne()
    {
        var idle = new IdleCounter(3);
        idle.Wake(3);
        idle.Wake(1);
        Assert.True(Rendered(idle) == 3, "the heartbeat inside a wake leaves it three frames");
    }

    public static void ARunningClockOrAFastForwardNeverSleeps()
    {
        var idle = new IdleCounter(3);
        for (int k = 0; k < 5; k++)
            Assert.True(!idle.Frame(clockRunning: true, fastForward: false), "the clock running: every frame rendered");
        for (int k = 0; k < 5; k++)
            Assert.True(!idle.Frame(clockRunning: false, fastForward: true), "a fast-forward (the game's clock paused under it): every frame rendered");
        Assert.True(!idle.Frame(false, false), "both stopped: the stop itself wakes the map");
        Assert.True(!idle.Frame(false, false) && !idle.Frame(false, false) && idle.Frame(false, false), "for AwakeFrames frames in all, then asleep");
    }

    // ((Package 5) A pause clicked after the frame was decided: the frames after it drawn. Starting wakes the same way; a clock
    // that stays as it was wakes nothing.)
    public static void TheClockStoppingOrStartingWakes()
    {
        var idle = new IdleCounter(3);
        Assert.True(idle.Frame(false, false) && !idle.ClockChanged, "paused from the start: asleep, no change");
        Assert.True(!idle.Frame(true, false) && idle.ClockChanged, "started: a change");
        Assert.True(!idle.Frame(true, false) && !idle.ClockChanged, "running on: no change");
        Assert.True(!idle.Frame(false, false) && idle.ClockChanged, "stopped: a change, drawn");
        Assert.True(Rendered(idle) == 3, "the stop's frame and the two after it");
        Assert.True(!idle.Frame(false, true) && idle.ClockChanged, "a fast-forward starting counts as the clock");
    }

    public static void CoveredSleepsWhateverTheClockAndClosingWakes()
    {
        var idle = new IdleCounter(3);
        idle.Cover(true);
        Assert.True(idle.Asleep && idle.Frame(clockRunning: true, fastForward: false) && idle.Frame(false, true), "covered: asleep, the clock running or not");
        idle.Wake(3);
        Assert.True(idle.Asleep, "a wake under the window: still asleep (nothing of the map is seen)");
        idle.Frame(false, false);
        idle.Frame(false, false);
        idle.Frame(false, false);
        idle.Cover(false);
        Assert.True(Rendered(idle) == 3, "the window closed: woken for AwakeFrames, whatever changed under it drawn");
        idle.Cover(false);
        Assert.True(idle.Frame(false, false), "told again it is not covered: no new wake");
    }

    public static void ResetIsAwakeAndUncovered()
    {
        var idle = new IdleCounter(3);
        idle.Cover(true);
        idle.Wake(3);
        idle.Reset();
        Assert.True(!idle.Asleep && !idle.Covered, "reset: awake, not covered");
        Assert.True(idle.Frame(false, false), "and nothing left counting");
        Assert.True(new IdleCounter(0).AwakeFrames == 1, "a wake is at least one frame");
    }
}
