using DynamicCampaignMod.Core.State;

// (0.24.1, F6) The mod's windows always open fully on screen and stay there: AIR OPS (AirBase.xaml, 760 wide) ran off the right
// and bottom edges at 1080p, docked from a size the first layout reported and the content then outgrew; players at 4K saw panels
// outside the screen. The pure placement rule, in the host's units (1080 high less the bottom bar, 1920 wide, as at 1080p).
internal static class WindowPlacementTests
{
    private const float HostW = 1920, HostH = 1050;

    public static void ADockedWindowWiderThanItsFirstSizeEndsFullyOnScreen()
    {
        // First layout: 300 x 200 (the content not in yet): docked in the corner by that size.
        var first = WindowPlacement.Place(0, 0, 300, 200, HostW, HostH, autoDock: true, center: false);
        Assert.True(first.X == HostW - 300 && first.Y == HostH - 200, $"docked by its first size, at {first.X},{first.Y}");
        // The real size: 790 x 560. Placed again by it, not left where the first size put it.
        var real = WindowPlacement.Place(first.X, first.Y, 790, 560, HostW, HostH, autoDock: true, center: false);
        Assert.True(real.X == HostW - 790 && real.Y == HostH - 560, $"docked by its real size, at {real.X},{real.Y}");
        Assert.True(WindowPlacement.IsInside(real.X, real.Y, real.Width, real.Height, HostW, HostH), "fully on screen");
        // Kept by the first size, the window would have run off (what the player saw).
        Assert.True(!WindowPlacement.IsInside(first.X, first.Y, 790, 560, HostW, HostH), "the first place does not hold the real size");
    }

    // ((Tutorial lessons: a small movable window) The lesson card dragged by its header strip: from its dock,
    // as far as the mouse moved, and pulled back on screen when dragged past an edge.
    public static void ADraggedBareWindowFollowsTheMouseAndStaysOnScreen()
    {
        var dock = WindowPlacement.Place(0, 0, 468, 300, HostW, HostH, autoDock: true, center: false);
        var moved = WindowPlacement.Dragged(dock.X, dock.Y, -900, -400);
        var placed = WindowPlacement.Place(moved.X, moved.Y, 468, 300, HostW, HostH, autoDock: false, center: false, top: 74);
        Assert.True(placed.X == HostW - 468 - 900 && placed.Y == HostH - 300 - 400, $"moved with the mouse, at {placed.X},{placed.Y}");
        var far = WindowPlacement.Dragged(placed.X, placed.Y, -5000, -5000);
        var back = WindowPlacement.Place(far.X, far.Y, 468, 300, HostW, HostH, autoDock: false, center: false, top: 74);
        Assert.True(back.X == 0 && back.Y == 74, $"dragged past the top-left: kept on screen, under the top bar, at {back.X},{back.Y}");
    }

    // ((Tutorial fixes: the lesson card was not shown at all) The lesson card on a screen with the log's host 2048 x
    // 1100 (the view 2048 x 1152 less the 52 bar), the top bar 58: docked in the corner, wholly inside the host and so above the bottom bar, the
    // same place however often it is asked (the service asks at every tick), the contact screen's panel's width left of it while that is up. And
    // the rule the fault broke: the place follows the size (30 narrower, 30 further right), so a window's size must never follow its place. Placed
    // by its margin in the game's panel, 30 narrower than this host, it did: 468, 438, 408 ... to nothing (tests/UI.Tests,
    // LessonPanelViewModelTests.TheCardKeepsItsSizeWhereTheWindowServicePutsIt, lays that out on the game's Noesis).
    public static void TheLessonCardDocksInsideTheHostAtTheReferenceScreen()
    {
        const float hostW = 2048, hostH = 1100, top = 58, cardW = 468, cardH = 290;
        var dock = WindowPlacement.Place(0, 0, cardW, cardH, hostW, hostH, autoDock: true, center: false, top: top);
        Assert.True(dock.X == 1580 && dock.Y == 810 && dock.Width == cardW && dock.Height == cardH, $"docked at {dock.X},{dock.Y}, {dock.Width} x {dock.Height}");
        Assert.True(WindowPlacement.IsInside(dock.X, dock.Y, cardW, cardH, hostW, hostH) && dock.Y + cardH <= hostH && dock.Y >= top, "inside the host: above the bottom bar, under the top bar");
        var again = WindowPlacement.Place(dock.X, dock.Y, cardW, cardH, hostW, hostH, autoDock: true, center: false, top: top);
        Assert.True(again == dock, $"asked again: the same place ({again.X},{again.Y})");
        var beside = WindowPlacement.Place(dock.X, dock.Y, cardW, cardH, hostW, hostH, autoDock: true, center: false, rightGap: 560, top: top);
        Assert.True(beside.X == 1580 - 560 && beside.Y == 810, $"left of the contact screen's panel, at {beside.X},{beside.Y}");
        var narrower = WindowPlacement.Place(dock.X, dock.Y, cardW - 30, cardH, hostW, hostH, autoDock: true, center: false, top: top);
        Assert.True(narrower.X == dock.X + 30, $"30 narrower: docked 30 further right ({narrower.X})");
        // (Folded to its line: docked by that size, its right and lower edges where the card's were.)
        var folded = WindowPlacement.Place(dock.X, dock.Y, 300, 42, hostW, hostH, autoDock: true, center: false, top: top);
        Assert.True(folded.X + 300 == hostW && folded.Y + 42 == hostH, $"folded: in the same corner, at {folded.X},{folded.Y}");
        // (A size of none is not inside anything: what the log's warning asks.)
        Assert.True(WindowPlacement.IsInside(2030, 810, 0, cardH, hostW, hostH), "(IsInside alone passes a window of no width: the service asks for a size first)");
    }

    public static void ACentredWindowIsInTheMiddle()
    {
        var p = WindowPlacement.Place(0, 0, 400, 300, HostW, HostH, autoDock: true, center: true);
        Assert.True(p.X == (HostW - 400) / 2 && p.Y == (HostH - 300) / 2, $"centred, at {p.X},{p.Y}");
    }

    public static void ARememberedPlaceOffScreenIsPulledBack()
    {
        // Left at the far right and bottom of a 4K screen's host (or another UI scale), now on a smaller one.
        var right = WindowPlacement.Place(3300, 1900, 790, 560, HostW, HostH, autoDock: false, center: false);
        Assert.True(right.X == HostW - 790 && right.Y == HostH - 560, $"pulled back by its far corner, at {right.X},{right.Y}");
        var negative = WindowPlacement.Place(-200, -40, 790, 560, HostW, HostH, autoDock: false, center: false);
        Assert.True(negative.X == 0 && negative.Y == 0, $"pulled back from the top-left, at {negative.X},{negative.Y}");
        // A place that fits is kept where the player left it.
        var fine = WindowPlacement.Place(300, 200, 790, 560, HostW, HostH, autoDock: false, center: false);
        Assert.True(fine.X == 300 && fine.Y == 200, $"a place on screen is kept, at {fine.X},{fine.Y}");
    }

    public static void AnOversizedWindowIsCappedToTheHost()
    {
        var p = WindowPlacement.Place(500, 500, 3000, 2000, HostW, HostH, autoDock: false, center: false);
        Assert.True(p.Width == HostW && p.Height == HostH && p.X == 0 && p.Y == 0, $"capped to the host: {p.Width}x{p.Height} at {p.X},{p.Y}");
        var docked = WindowPlacement.Place(0, 0, 3000, 2000, HostW, HostH, autoDock: true, center: false);
        Assert.True(WindowPlacement.IsInside(docked.X, docked.Y, docked.Width, docked.Height, HostW, HostH), "a docked window larger than the host also fits");
        // The limits to give the window: its own when smaller than the host, else the host's.
        Assert.True(WindowPlacement.Cap(float.PositiveInfinity, HostW) == HostW, "no limit of its own: the host's");
        Assert.True(WindowPlacement.Cap(400, HostW) == 400, "its own limit when smaller");
        Assert.True(WindowPlacement.Cap(4000, HostW) == HostW, "its own limit larger than the host: the host's");
    }

    public static void AWindowOnAHostSmallerThanItsSizeStillStartsAtTheCorner()
    {
        // UI scale 200 % at 1080p: the host is 960 x 495 units.
        var p = WindowPlacement.Place(0, 0, 790, 560, 960, 495, autoDock: true, center: false);
        Assert.True(p.Height == 495 && p.Y == 0 && p.X == 960 - 790, $"capped in height, at {p.X},{p.Y}");
    }

    // (0.25, the MISSION panel) A window docked with a gap on the right sits at the bottom beside the corner's windows (AIR OPS, the task
    // force panel), not on top of them; on a host too narrow for the gap, at the left edge, still fully on screen.
    public static void AWindowDockedWithARightGapSitsBesideTheCorner()
    {
        var p = WindowPlacement.Place(0, 0, 436, 300, HostW, HostH, autoDock: true, center: false, rightGap: 800);
        Assert.True(p.X == HostW - 800 - 436 && p.Y == HostH - 300, $"beside the corner, at {p.X},{p.Y}");
        var narrow = WindowPlacement.Place(0, 0, 436, 300, 960, 495, autoDock: true, center: false, rightGap: 800);
        Assert.True(narrow.X == 0 && WindowPlacement.IsInside(narrow.X, narrow.Y, narrow.Width, narrow.Height, 960, 495), $"narrow host: at the left edge, at {narrow.X}");
        var placed = WindowPlacement.Place(1400, 700, 436, 300, HostW, HostH, autoDock: false, center: false, rightGap: 800);
        Assert.True(placed.X == 1400 && placed.Y == 700, "moved by the player: where he left it");
    }

    // (Rework F6: the MISSION panel's title sat over the top bar's "Rank Captain…") No window over the top bar: one dragged or
    // remembered up there is pulled down under it, one taller than the rest of the screen capped to it, docked ones unchanged.
    public static void NoWindowCoversTheTopBar()
    {
        const float top = 30;
        var tall = WindowPlacement.Place(1000, 0, 560, 1100, HostW, HostH, autoDock: true, center: false, rightGap: 800, top: top);
        Assert.True(tall.Y == top && tall.Height == HostH - top, $"a tall docked window: under the top bar, capped ({tall.Y}, {tall.Height})");
        var dragged = WindowPlacement.Place(400, 5, 560, 400, HostW, HostH, autoDock: false, center: false, top: top);
        Assert.True(dragged.Y == top && dragged.X == 400, "dragged over the top bar: pulled under it");
        var docked = WindowPlacement.Place(0, 0, 560, 400, HostW, HostH, autoDock: true, center: false, rightGap: 800, top: top);
        Assert.True(docked.Y == HostH - 400, "docked at the bottom as before");
        var centred = WindowPlacement.Place(0, 0, 560, 400, HostW, HostH, autoDock: true, center: true, top: top);
        Assert.True(centred.Y >= top && System.Math.Abs(centred.Y - (top + (HostH - top - 400) / 2)) < 0.01, "centred in the rest");
    }

    // ((Rework Q1.0) A strip panel's full window: centred in what the left strip leaves, never over it (beside the 56 strip at 1080p); on a
    // host too narrow for both, as far left as it fits.)
    public static void AStripWindowIsCentredBesideTheStrip()
    {
        var p = WindowPlacement.Place(0, 0, 1840, 960, HostW, HostH, autoDock: true, center: true, top: 58, leftGap: 56);
        Assert.True(p.X == 56 + (HostW - 56 - 1840) / 2f && p.X >= 56, $"beside the strip, at {p.X}");
        var wide = WindowPlacement.Place(0, 0, 1900, 960, HostW, HostH, autoDock: true, center: true, top: 58, leftGap: 56);
        Assert.True(wide.X == 20 && WindowPlacement.IsInside(wide.X, wide.Y, wide.Width, wide.Height, HostW, HostH), $"too wide for both: as far left as it fits, at {wide.X}");
        var plain = WindowPlacement.Place(0, 0, 400, 300, HostW, HostH, autoDock: true, center: true);
        Assert.True(plain.X == (HostW - 400) / 2f, "no gap: centred as before");
    }
}
