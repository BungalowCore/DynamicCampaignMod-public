using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Data
{
    // (Custom weapons, CS-rules R1) What a pool is: a magazine, or the launchers of one system that have no
    // magazine (two Mk 141 mounts are one pool of 8).
    internal enum PoolKind
    {
        Magazine,
        Launcher,
    }

    // (Custom weapons, CS-rules R1) One place rounds are kept that the player may edit, for a class in one named loadout (ShipSpec.Pools):
    // its id (unique in the loadout), kind, the game's system name ("Mk 13 GMLS"), the weapon system sections it feeds or is ("WeaponSystem3"),
    // its capacity in cells, its standard contents in order, the weapons allowed in it besides those, and the rounds a weapon packs to a cell
    // where the unit file says more than one. Guns, CIWS, chaff and decoys are never pools: their standard load stays aboard, free.
    // Filled by the game adapter (Game item), by hand in the tests' catalogue.
    internal sealed class StorePool
    {
        public string Id;
        public PoolKind Kind;
        public string System = "";
        public List<string> Sections = new List<string>();
        public int Cells;
        public List<(string Weapon, int Rounds)> Standard = new List<(string, int)>();
        // ((1.0.1 1972 anachronisms) The campaign year it was made for (0: none, the tests' own): a fit's weapon not in service then (Data/WeaponDates)
        // is never in its contents, Sim/Fits.Contents.)
        public int Year;
        // (Game item: every weapon listed here, and every date-based alternative of one, needs a price in ShipSpec.RoundPrice, or
        // Sim/Fits refuses it: a weapon without a price would be free.)
        public List<string> Allowed = new List<string>();
        public Dictionary<string, int> Density = new Dictionary<string, int>();
        // ((Custom weapons) The game's per-type slot limits (WeaponSystemRecord.MaxSlots_AAW, _ASuW, _ASW, as its stores editor
        // applies them, MissionEditorStoresViewModel.ClampToLauncherSlotLimit): each weapon's target type ("AAW", "ASuW", "ASW") where that type
        // is limited, and the most rounds of the type the pool takes (Data/StoreLayout.Pools makes them). None: no limit.)
        public Dictionary<string, string> TargetOf = new Dictionary<string, string>();
        public Dictionary<string, int> SlotLimit = new Dictionary<string, int>();

        // Rounds of a weapon to a cell: 1 unless the unit file says more.
        public int DensityOf(string weapon) => Density.TryGetValue(weapon, out int n) && n > 1 ? n : 1;

        // The most rounds of a weapon's target type the pool takes, and that type; -1 (and null) when it has no limit.
        public int LimitOf(string weapon, out string target)
        {
            if (weapon != null && TargetOf.TryGetValue(weapon, out target) && SlotLimit.TryGetValue(target, out int most))
                return most;
            target = null;
            return -1;
        }

        // The standard weapons always, and those the game allows in it (R1).
        public bool Allows(string weapon)
        {
            foreach (var (w, _) in Standard)
                if (w == weapon)
                    return true;
            return Allowed.Contains(weapon);
        }

        // Its standard rounds of a weapon (0 for one not in its standard contents).
        public int StandardOf(string weapon)
        {
            int n = 0;
            foreach (var (w, rounds) in Standard)
                if (w == weapon)
                    n += rounds;
            return n;
        }

        // Every weapon it may hold: the standard ones in order, then the others allowed.
        public List<string> Weapons()
        {
            var weapons = new List<string>();
            foreach (var (w, _) in Standard)
                if (!weapons.Contains(w))
                    weapons.Add(w);
            foreach (string w in Allowed)
                if (!weapons.Contains(w))
                    weapons.Add(w);
            return weapons;
        }
    }

    // (Custom weapons, CS-rules R1) What a ship carries when full in her pools: pool id, then weapon, then rounds. A pool not in it holds
    // its standard contents (a pool a game update added to the class); a pool in it that the class no longer has is not read. A ship, an
    // order or a refit with none stored has the standard fit of her named loadout (Sim/Fits).
    // ((Performance) Never changed in place once stored: Sim/Fits makes a new one for every change.)
    internal sealed class ShipFit
    {
        public readonly Dictionary<string, Dictionary<string, int>> Pools = new Dictionary<string, Dictionary<string, int>>();

        // A pool's rounds of a weapon (0: none, or the pool not in the fit).
        public int Of(string pool, string weapon) => Pools.TryGetValue(pool, out var contents) && contents.TryGetValue(weapon, out int n) ? n : 0;

        public ShipFit Copy()
        {
            var copy = new ShipFit();
            foreach (var pool in Pools)
                copy.Pools[pool.Key] = new Dictionary<string, int>(pool.Value);
            return copy;
        }
    }
}
