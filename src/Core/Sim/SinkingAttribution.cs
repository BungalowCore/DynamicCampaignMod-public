using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.1 package 5, item 14) Who sank a neutral vessel (Game/Battle/BattleSession's watch, Battles.NeutralShipsSunk): the
    // latest civilian kill of its score value credited to a task force (the game credits it at a hit, perhaps a look after the ship starts to
    // sink). Not decided at the first look: while none matches, the vessel waits until one does, for at most the kill window after it was first
    // seen sinking, or until the battle is left (`final`); only then is it put down to no one. Built here, out of the battle, to be tested.)
    internal static class SinkingAttribution
    {
        // The latest kill of `score` among `kills` (At, Ours, Allied, Score), -1 with none (a score of 0: none).
        public static int Match(IReadOnlyList<(float At, bool Ours, bool Allied, float Score)> kills, float score)
        {
            if (score <= 0)
                return -1;
            for (int i = kills.Count - 1; i >= 0; i--)
                if (Math.Abs(kills[i].Score - score) < 0.01f)
                    return i;
            return -1;
        }

        // Whether a vessel first seen sinking at `since` still waits for its kill at `now`: none matched yet, the battle not being left, and
        // within `window` seconds of `since`.
        public static bool Waits(float since, float now, bool matched, bool final, float window) => !matched && !final && now - since < window;
    }
}
