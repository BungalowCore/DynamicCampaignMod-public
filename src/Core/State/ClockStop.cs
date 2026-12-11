using System;

namespace DynamicCampaignMod.Core.State
{
    // (Rework M1g-3b: the Options keep a Last stops panel; the campaign records the last stops per kind, saved) One time the clock
    // stopped for the player: paused at normal speed by a message (CampaignDriver: the toast the player saw), or a fast-forward stopped
    // (Sim/FastForward.End: the line its banner and report said). Kept in CampaignState.LastStops, the last Sim/LastStops.PerKind of each kind;
    // an older save has none.
    internal sealed class ClockStop
    {
        // The campaign's time it stopped at.
        public DateTime At;
        // The Options' event row it belongs to (Sim/StandingOrders.Event.Key, Sim/LastStops' keys).
        public string Kind;
        // A fast-forward stopped (else the clock paused at normal speed).
        public bool FastForward;
        // Why, in one line: the message the player saw (so the fog's: never more than our side was told).
        public string Text;
        // Near which place, "near Sasebo" or "at sea"; null when the stop had no place.
        public string Place;
    }
}
