using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (AI ships seen in battle ramming and sinking each other; the game has collision avoidance and no ship-to-ship
    // damage was found in its code.) Not a fix: it can't be reproduced outside the game, so the next battles' log has to settle it. Which pairs of
    // campaign ships have come within Nm of each other, each pair once a battle. The battle writes each with its speed, heading, state and damage
    // (Game/Battle/BattleSession.CloseAboard), and a line if one of them is destroyed within WatchSeconds.
    internal sealed class CloseAboard
    {
        public const double Nm = 0.1, LookSeconds = 5, WatchSeconds = 120;

        private readonly HashSet<(string, string)> _told = new HashSet<(string, string)>();

        public List<(string A, string B, double Nm)> NewPairs(IReadOnlyDictionary<string, GeoPoint> ships)
        {
            var found = new List<(string, string, double)>();
            List<string> tags = ships.Keys.OrderBy(t => t, StringComparer.Ordinal).ToList();
            for (int i = 0; i < tags.Count; i++)
                for (int j = i + 1; j < tags.Count; j++)
                {
                    double nm = GeoPoint.DistanceNm(ships[tags[i]], ships[tags[j]]);
                    if (nm <= Nm && _told.Add((tags[i], tags[j])))
                        found.Add((tags[i], tags[j], nm));
                }
            return found;
        }
    }
}
