using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Sim
{
    // A towed or dipping sonar of a helicopter as the battle reads it (DipWatch.LeftDown).
    internal struct HeloSonar
    {
        // A dipping sonar (the game's `_isDippingSonar`); set on (`_wasSetOn`: lowered, not yet told to come up) or on (`IsOn`);
        // on a clip-on array (`_isClipOnArray`: the game never raises one); damaged (`Inoperable`: the game raises it no more).
        public bool Dipping, SetOn, On, ClipOn, Inoperable;
    }

    // (0.23: enemy Ka-27s seen hovering at 0.1 kts on "Maritime Patrol: Performing Creeping Line Search") A game
    // bug: a dip ends when its timer runs out (AI.OnUpdate: `_turnOffTowedSonarsTime` set to -1), but the sonar is raised only when the
    // unit isn't on alert, and in our battles the AI is on alert (raised on every unit of its task force within 10 nm of one alerted).
    // So the sonar stays down and the game holds the helicopter to 0.1 kts while any sonar is set on or not retracted. The battle
    // looks every LookSeconds (Game/Battle/BattleSession.WatchDips) and raises it.
    internal static class DipWatch
    {
        public const double LookSeconds = 15;

        // An AI helicopter whose dip is over (`turnOffTime`, the game's `_turnOffTowedSonarsTime`, below 0: no dip timed; a dip
        // under way has its end time above 0) with a working dipping sonar still set on or on: the ones the game's RetractTowedSonars
        // turns off. One turned off already reels its cable in by itself (the game's TowedSystem), so it isn't raised again.
        public static bool LeftDown(double turnOffTime, IEnumerable<HeloSonar> sonars) =>
            turnOffTime < 0 && sonars.Any(s => s.Dipping && !s.ClipOn && !s.Inoperable && (s.SetOn || s.On));
    }
}
