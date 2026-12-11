using System;

namespace DynamicCampaignMod.Core.State
{
    // ((Rework Q1.0) Which strip panel is shown, and when its full window counts as closed by its X: the pure part of
    // UI/Strategy/StrategyViewModel.SetPanel and its Refresh, tested (StripPanelsTests). A panel switched to is set, told (`changed`), refreshed,
    // then opened (`opened`: CampaignUI opens its window there); the refresh runs before the window is up, so the X counts only once the window
    // has been seen up since the panel was set: a window not shown yet never lets its panel go.
    internal sealed class StripPanels
    {
        private readonly Func<string, bool> _windowed;
        private bool _seen;

        public StripPanels(Func<string, bool> windowed) => _windowed = windowed ?? (_ => false);

        public string Panel { get; private set; }
        // Whether the panel's window is up now (null: no windows, nothing is ever lost).
        public Func<bool> WindowShown;

        // Switches to `panel` (null: none): false when it already is. The order is the view model's: set, changed, refresh, opened.
        public bool Switch(string panel, Action changed = null, Action refresh = null, Action<bool> opened = null)
        {
            if (Panel == panel)
                return false;
            Panel = panel;
            _seen = false;
            changed?.Invoke();
            refresh?.Invoke();
            // (The refresh switched again, e.g. the Shipyard shut as the rank fell: that switch told it already.)
            if (Panel != panel)
                return true;
            opened?.Invoke(panel != null);
            return true;
        }

        // The shown panel's window closed by its X: it was up since the panel was set, and is no longer. Cheap (one call a tick).
        public bool WindowLost()
        {
            if (WindowShown == null || !_windowed(Panel))
                return false;
            if (WindowShown())
            {
                _seen = true;
                return false;
            }
            return _seen;
        }
    }
}
