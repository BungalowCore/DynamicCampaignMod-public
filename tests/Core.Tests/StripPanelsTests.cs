using System.Collections.Generic;
using DynamicCampaignMod.Core.State;

// ((Rework Q1.0) The strip panels' switch (Core/State/StripPanels, driven by UI/Strategy/StrategyViewModel.SetPanel and Refresh): a full
// window opens from a closed strip and stays (its refresh, run before the window is up, never takes the X for a close), its X lets the panel go
// once the window was up, and the docked panels never count as lost. Driven the view model's way: set, changed, refresh (with the X's check
// in it, as StrategyViewModel.Refresh), then opened (where CampaignUI shows the window).
internal static class StripPanelsTests
{
    private static bool Windowed(string panel) => panel != null && panel != "fleet" && panel != "guide";

    private sealed class Strip
    {
        public readonly StripPanels Panels = new StripPanels(Windowed);
        public bool WindowUp;
        public readonly List<bool> Opened = new List<bool>();

        public Strip() => Panels.WindowShown = () => WindowUp;

        // StrategyViewModel.SetPanel: the refresh's X check, then PanelOpened (CampaignUI.SyncStripWindow opens or closes the window).
        public void Set(string panel) => Panels.Switch(panel, null, Refresh, open =>
        {
            Opened.Add(open);
            WindowUp = Windowed(Panels.Panel);
        });

        // StrategyViewModel.Refresh's X check.
        public void Refresh()
        {
            if (Panels.WindowLost())
                Set(null);
        }
    }

    public static void AWindowOpensFromAClosedStripAndStays()
    {
        var strip = new Strip();
        strip.Set("messages");
        Assert.True(strip.Panels.Panel == "messages" && strip.Opened.Count == 1 && strip.Opened[0] && strip.WindowUp, "opened from closed, the window up");
        for (int tick = 0; tick < 3; tick++)
            strip.Refresh();
        Assert.True(strip.Panels.Panel == "messages" && strip.Opened.Count == 1, "kept over the next ticks");
        // Another window from this one: the panel switched, the window up again, never let go on the way.
        strip.Set("victory");
        strip.Refresh();
        Assert.True(strip.Panels.Panel == "victory" && strip.Opened.Count == 2 && strip.Opened[1], "switched to another window");
    }

    public static void ItsXLetsThePanelGoOnceItWasUp()
    {
        var strip = new Strip();
        strip.Set("admiralty");
        strip.Refresh();
        strip.WindowUp = false;
        strip.Refresh();
        Assert.True(strip.Panels.Panel == null && strip.Opened.Count == 2 && !strip.Opened[1], "closed by its X: the panel let go, told");
        // A window not yet seen up (opened, its window not up yet) is not lost.
        var slow = new StripPanels(Windowed) { WindowShown = () => false };
        slow.Switch("economy");
        Assert.True(!slow.WindowLost() && slow.Panel == "economy", "not yet up: not lost");
    }

    // ((Q1.0) A switch inside the switch's own refresh: the Shipyard opened as the rank falls, its refresh closing it again
    // (StrategyViewModel.Refresh: "if (_panel == ShipyardPanel && !yard) SetPanel(null)"). The inner close is told once; the outer opening's
    // stale opened(true) is not raised after it.
    public static void ASwitchInsideTheRefreshIsNotToldTwice()
    {
        var panels = new StripPanels(Windowed) { WindowShown = () => false };
        var opened = new List<bool>();
        bool yard = false;
        void Set(string panel) => panels.Switch(panel, null, () =>
        {
            if (panels.Panel == "shipyard" && !yard)
                Set(null);
        }, open => opened.Add(open));
        Set("shipyard");
        Assert.True(panels.Panel == null && opened.Count == 1 && !opened[0], $"closed in its own refresh, told once ({string.Join(", ", opened)})");
        yard = true;
        Set("shipyard");
        Assert.True(panels.Panel == "shipyard" && opened.Count == 2 && opened[1], "with the rank: opened, told");
    }

    public static void TheDockedPanelsAreNeverLost()
    {
        var strip = new Strip();
        strip.Set("fleet");
        strip.WindowUp = false;
        strip.Refresh();
        Assert.True(strip.Panels.Panel == "fleet", "the Fleet docked, no window to lose");
        Assert.True(!strip.Panels.Switch("fleet"), "the same panel again: nothing done");
    }
}
