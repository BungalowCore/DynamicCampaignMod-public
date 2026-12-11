using System;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;

namespace DynamicCampaignMod.UI.Details
{
    // What the docked details window shows, a task force's panel or a flight's.
    internal interface IDetailsPanel
    {
        Mover Unit { get; }
        // Sunk, merged away; landed, lost.
        bool Gone { get; }
    }

    // The rules of the docked details window, out of CampaignUI so that a test can reach them: which unit it shows, what DETAILS opens or closes (the window itself and its swap of
    // views are the game's: WindowService), a flight's panel gated as the task force panel's, and the panel closing with its unit.
    internal sealed class DetailsDoor
    {
        private readonly CampaignState _state;
        private readonly Func<ViewModel> _shown;
        private readonly Func<bool> _refused;
        private readonly Action<TaskForce> _openGroup;
        private readonly Action<Flight> _openFlight;
        private readonly Action _close;

        internal DetailsDoor(CampaignState state, Func<ViewModel> shown, Func<bool> refused, Action<TaskForce> openGroup, Action<Flight> openFlight, Action close)
        {
            _state = state;
            _shown = shown;
            _refused = refused;
            _openGroup = openGroup;
            _openFlight = openFlight;
            _close = close;
        }

        internal Mover Unit => (_shown() as IDetailsPanel)?.Unit;

        internal bool IsOpenFor(Mover mover) => mover != null && ReferenceEquals(Unit, mover);

        internal void Set(Mover mover, bool open)
        {
            if (open && mover is TaskForce group)
                _openGroup(group);
            else if (open && mover is Flight flight)
                OpenFlight(flight);
            else
                _close();
        }

        // Ours only, in the air, and not over an unread report (the screen stays locked until CONTINUE, as the task force panel's).
        internal void OpenFlight(Flight flight)
        {
            if (_refused() || flight == null || !_state.IsPlayerSide(flight.SideId) || !_state.Flights.Contains(flight))
                return;
            _openFlight(flight);
        }

        // Its unit gone, the panel with it (the window service refreshed it first, and it says so). True when closed.
        internal bool CloseIfGone()
        {
            if (!(_shown() is IDetailsPanel panel) || !panel.Gone)
                return false;
            _close();
            return true;
        }
    }
}
