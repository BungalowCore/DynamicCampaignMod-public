using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.State
{
    // What a recap counts a unit as (0.24.1, F4).
    internal enum RecapKind
    {
        Ship,
        Submarine,
        Aircraft,
        // A base's defences ashore (batteries, SAM sites, troops).
        Land,
    }

    // (0.24.1, F4: a recap of the campaign: kills and losses by type, weapons used, top units) The campaign's running totals
    // for the player's side, counted as each result is applied (Sim/Recaps: a battle played or auto-resolved, Battles.Apply; an air
    // strike on a base, BaseStrikes), shown on the Victory panel and the end-of-campaign screen. Everything starts at zero: an older
    // save has none, and nothing is rebuilt from its reports. Keys are "<kind>|<class>" (Key) so that it saves as plain dictionaries.
    internal sealed class CampaignRecap
    {
        // Enemy units destroyed, and ours lost, by kind and class ("Ship|Kresta II" -> 3).
        public readonly Dictionary<string, int> Kills = new Dictionary<string, int>();
        public readonly Dictionary<string, int> Losses = new Dictionary<string, int>();
        // The weapons our side used, by name ("RGM-84 Harpoon" -> 48): the missiles, torpedoes, bombs and rockets, not guns nor
        // countermeasures (Recaps.Counted).
        public readonly Dictionary<string, int> Weapons = new Dictionary<string, int>();
        // The kills credited to our units ("S|Knox FF-1052" a ship, "A|VF-84" a squadron or air wing -> 7): whole kills, shared
        // among those who fired (Recaps.Credit). Fewer than Kills in all: a kill nobody could be credited with is in none.
        // (0.25, Batch 10) An older save's only: they were kept by name, so a ship rebuilt under a sunk one's name took her kills over;
        // since then each unit's kills are in its own record, by its id (CampaignState.Log, UnitHonours.Kills). Shown as they are.
        public readonly Dictionary<string, int> Credits = new Dictionary<string, int>();

        // How many results (battles and air strikes of ours) are counted in it: against the war's figures, it says whether an older
        // save's earlier battles are missing (Recaps.Text).
        public int Counted;

        public const string ShipCredit = "S|", AirCredit = "A|";

        public static string Key(RecapKind kind, string name) => $"{kind}|{name}";

        public static (RecapKind Kind, string Name) Split(string key)
        {
            int bar = key.IndexOf('|');
            return bar < 0 || !Enum.TryParse(key.Substring(0, bar), out RecapKind kind) ? (RecapKind.Ship, key) : (kind, key.Substring(bar + 1));
        }

        public static void Add(Dictionary<string, int> into, string key, int n)
        {
            if (n > 0 && !string.IsNullOrEmpty(key))
                into[key] = (into.TryGetValue(key, out int had) ? had : 0) + n;
        }

        public int KillsOf(RecapKind kind) => Sum(Kills, kind);
        public int LossesOf(RecapKind kind) => Sum(Losses, kind);

        private static int Sum(Dictionary<string, int> counts, RecapKind kind)
        {
            int total = 0;
            foreach (var entry in counts)
                if (Split(entry.Key).Kind == kind)
                    total += entry.Value;
            return total;
        }

        public bool IsEmpty => Kills.Count == 0 && Losses.Count == 0 && Weapons.Count == 0;

        // Whether a change since a look: a number to compare (the panel's signature).
        public int Total
        {
            get
            {
                int total = 0;
                foreach (var counts in new[] { Kills, Losses, Weapons, Credits })
                    foreach (int n in counts.Values)
                        total += n;
                return total;
            }
        }
    }
}
