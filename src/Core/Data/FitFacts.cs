using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DynamicCampaignMod.Core.Data
{
    // (Custom weapons, CS-rules R10) A ship's weapon systems and launchers as her fit loads them, for the ratings
    // (Data/Ratings) and the auto-resolve's fire (Sim/WeaponExchange). The facts are read per named loadout from the class's file (RatingFacts),
    // which names the weapons its systems hold there. A weapon of her fit those facts don't know (one the player put in a pool) is taken as fired
    // from the systems of its pool: the facts whose SystemName is the pool's (their sensors, channels, rails, reload and rate), its own weapon
    // facts the catalogue's (IUnitCatalog.Weapon: every allowed weapon has them, StoreLayout keeps only weapons with a supply class, which the
    // catalogue reads from their file). That is the approximation: a pool's system stands for each of its launchers. A weapon her fit drops
    // stays listed on its system (the ratings and the fire count rounds by her full load and what is aboard, which hold none of it).
    // No fit, or a loadout without pools: the class's own lists, not copies.
    internal static class FitFacts
    {
        private static readonly ConditionalWeakTable<ShipFit, Dictionary<(ShipSpec, string), List<SystemFact>>> SystemsKept =
            new ConditionalWeakTable<ShipFit, Dictionary<(ShipSpec, string), List<SystemFact>>>();

        private static readonly ConditionalWeakTable<ShipFit, Dictionary<(List<LauncherFact>, string), List<LauncherFact>>> LaunchersKept =
            new ConditionalWeakTable<ShipFit, Dictionary<(List<LauncherFact>, string), List<LauncherFact>>>();

        // The systems of a loadout (Ratings.SystemsOf) with her fit's weapons added to their pools' systems; kept with the fit.
        public static List<SystemFact> Systems(ShipSpec spec, string loadout, ShipFit fit)
        {
            List<SystemFact> systems = Ratings.SystemsOf(spec, loadout);
            List<StorePool> pools;
            if (fit == null || (pools = spec.PoolsFor(loadout)).Count == 0)
                return systems;
            Dictionary<(ShipSpec, string), List<SystemFact>> kept = SystemsKept.GetValue(fit, _ => new Dictionary<(ShipSpec, string), List<SystemFact>>());
            lock (kept)
            {
                if (kept.TryGetValue((spec, loadout ?? ""), out List<SystemFact> own))
                    return own;
                own = new List<SystemFact>();
                foreach (SystemFact s in systems)
                {
                    List<string> added = Added(pools, fit, s.Name, s.Ammo);
                    if (added == null)
                    {
                        own.Add(s);
                        continue;
                    }
                    var copy = new SystemFact { Type = s.Type, Name = s.Name, MissileIntercept = s.MissileIntercept, FireRate = s.FireRate, AircraftIntercept = s.AircraftIntercept };
                    copy.Ammo.AddRange(s.Ammo);
                    copy.Ammo.AddRange(added);
                    copy.Sensors.AddRange(s.Sensors);
                    own.Add(copy);
                }
                kept[(spec, loadout ?? "")] = own;
                return own;
            }
        }

        // A loadout's launchers (`launchers`, the class's for it) with her fit's weapons added to their pools' systems; kept with the fit.
        public static List<LauncherFact> Launchers(List<LauncherFact> launchers, ShipSpec spec, string loadout, ShipFit fit)
        {
            List<StorePool> pools;
            if (launchers == null || fit == null || (pools = spec.PoolsFor(loadout)).Count == 0)
                return launchers;
            Dictionary<(List<LauncherFact>, string), List<LauncherFact>> kept = LaunchersKept.GetValue(fit, _ => new Dictionary<(List<LauncherFact>, string), List<LauncherFact>>());
            lock (kept)
            {
                if (kept.TryGetValue((launchers, loadout ?? ""), out List<LauncherFact> own))
                    return own;
                own = new List<LauncherFact>();
                foreach (LauncherFact l in launchers)
                {
                    List<string> added = Added(pools, fit, l.Name, l.Ammo);
                    if (added == null)
                    {
                        own.Add(l);
                        continue;
                    }
                    var copy = new LauncherFact
                    {
                        Type = l.Type, Name = l.Name, Containers = l.Containers, Rails = l.Rails, Salvo = l.Salvo, Reloads = l.Reloads, Defaulted = l.Defaulted,
                        ReloadS = l.ReloadS, FireRate = l.FireRate,
                    };
                    copy.Ammo.AddRange(l.Ammo);
                    copy.Ammo.AddRange(added);
                    own.Add(copy);
                }
                kept[(launchers, loadout ?? "")] = own;
                return own;
            }
        }

        // The weapons of her fit in the pools of system `name` that `ammo` doesn't list; null: none.
        private static List<string> Added(List<StorePool> pools, ShipFit fit, string name, List<string> ammo)
        {
            List<string> added = null;
            foreach (StorePool pool in pools)
            {
                if (!string.Equals(pool.System, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (KeyValuePair<string, int> e in Sim.Fits.Contents(pool, fit))
                    if (e.Value > 0 && !ammo.Contains(e.Key) && (added == null || !added.Contains(e.Key)))
                        (added ??= new List<string>()).Add(e.Key);
            }
            return added;
        }
    }
}
