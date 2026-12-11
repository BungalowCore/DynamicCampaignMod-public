using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Custom weapons, CS-rules R1-R4 and R7) A ship's fit: what she carries when full in her pools (Data/StorePool),
    // as the base game's stores editor sets it, round by round. Pure: a fit, its full load, its value in points, room in a pool, the changes the
    // player makes (set, fill, empty, revert), whether a fit may be carried and why not, and the price per round as the base game makes it.
    // - No fit stored (null) is the standard one of her named loadout: what she carried before R1, read without a copy (FullLoad).
    // - A fit equal to the standard one is stored as none (Normalise, R4).
    // - Value: rounds times the loadout's price a round (ShipSpec.PricesFor), the rounds beyond her standard total of a weapon times its premium,
    //   summed, rounded to points once, at the end ((Custom weapons, prices as the game's, P7)).
    // Shipyards (P7, R5), Refits (R6, P7), Logistics (R7) and CareerStarts (R8) price and load by it.
    // ((Custom weapons, prices as the game's) The prices re-make the base game's LinearCampaignTaskForceStoresStore (GetUnitAmmoPriceMult,
    // GetAmmoTypePriceMultMap, PriceAmmoLine) and its stores editor's ComputeSpend, which the mod can't call: LoadoutPrices, Premium, Value.)
    internal static class Fits
    {
        // (P3, P4) A class's weapons' budget is StockShare of (its price less its air hosting); its own multiplier is kept inside MinMultiplier to
        // MaxMultiplier; a surface ship's torpedoes at ShipTorpedoShare of the game's value (the base game's PointValueTuning AmmoStockCostFraction,
        // AmmoPriceMultMin, AmmoPriceMultMax, AmmoPriceShipTorpedoMult).
        public const double StockShare = 0.5, MinMultiplier = 0.25, MaxMultiplier = 1.25, ShipTorpedoShare = 0.1;
        // ((P5) A weapon's multiplier from the game's cost shares: a scale-down never below ShareScaleFloor, and never under ShareFloor at the end
        // (the game's 0.05 and AmmoShareMultFloor). (P6) The premiums (AmmoPreIocPremiumMult, AmmoPreFocPremiumMult).)
        public const double ShareScaleFloor = 0.05, ShareFloor = 1, PreServicePremium = 4, ScarcePremium = 2;
        // ((P7) An empty ship never costs less than this many points (Shipyards.EmptyCostOf): the game has no floor; 1 point only keeps an
        // empty order from paying the player.)
        public const int EmptyLeast = 1;

        // --- Prices (P3-P6) ------------------------------------------------------------------------------------------------------------

        // ((Custom weapons, prices as the game's, P3-P5) What one loadout of a class is priced from, plain numbers the game adapter supplies.)
        internal sealed class PriceInputs
        {
            // (P1) The loadout's price, and her air hosting in points.
            public double Price, AirHosting;
            // Her whole standard load in the loadout by weapon, guns included.
            public IReadOnlyDictionary<string, int> Standard = new Dictionary<string, int>();
            // (P2) A round's catalogue value c, a surface ship's torpedoes already cut: every weapon to price.
            public IReadOnlyDictionary<string, double> Values = new Dictionary<string, double>();
            // (P5) The game's cost shares of the loadout by weapon (points of her cost); null or empty: none.
            public IReadOnlyDictionary<string, int> Shares;
            // (P5 step 2) The loadout's pools: the system each standard weapon sits in, and the weapons each system may take.
            public IReadOnlyList<StorePool> Pools = new List<StorePool>();
            // (P5 step 2) Each weapon's target type (null: unknown, alike to the game's UNKNOWN).
            public IReadOnlyDictionary<string, string> Targets = new Dictionary<string, string>();
        }

        // (P2) A round's catalogue value on a hull: the game's value, a torpedo on a hull that is not a submarine at ShipTorpedoShare.
        public static double CatalogueValue(double gameValue, bool torpedo, bool submarine) => torpedo && !submarine ? gameValue * ShipTorpedoShare : gameValue;

        // (P3) The weapons' budget: StockShare of (price − air hosting), never under 0.
        public static double Budget(double price, double airHosting) => Math.Max(0, price - airHosting) * StockShare;

        // (P4) The class's own multiplier in a loadout: the budget over her whole standard load's worth (rounds × c), kept inside MinMultiplier to
        // MaxMultiplier; MinMultiplier when price less hosting is not above 0; 1 when the price is not above 0 or the worth not above 0.01.
        public static double Multiplier(double price, double airHosting, IReadOnlyDictionary<string, int> standard, IReadOnlyDictionary<string, double> values)
        {
            double worth = Worth(standard, values, null, 0);
            double multiplier = 1;
            if (price > 0 && worth > 0.01)
                multiplier = price - airHosting > 0 ? (price - airHosting) * StockShare / worth : MinMultiplier;
            return Math.Max(MinMultiplier, Math.Min(MaxMultiplier, multiplier));
        }

        // A standard load's worth: rounds × c, × the weapon's own multiplier in `own` where it has one, else × `rest` (null `own`: × 1 for all).
        private static double Worth(IReadOnlyDictionary<string, int> standard, IReadOnlyDictionary<string, double> values, Dictionary<string, double> own, double rest)
        {
            double worth = 0;
            foreach (KeyValuePair<string, int> e in standard)
                if (e.Value > 0 && values.TryGetValue(e.Key, out double c))
                    worth += e.Value * c * (own == null ? 1 : own.TryGetValue(e.Key, out double m) ? m : rest);
            return worth;
        }

        // (P5) Each weapon's own multiplier from the game's cost shares, in the game's order (GetAmmoTypePriceMultMap):
        // 1. a standard weapon with a share S > 0, standard rounds n > 0 and c > 0.0001: S × StockShare / (n × c);
        // 2. another weapon that may go in a system a weapon of step 1 sits in, of the same target type, takes its multiplier (the highest of several);
        // 3. when the standard weapons with one (n × c × M) and those without (n × c × U) cost more than the budget, every M scaled by
        //    max(ShareScaleFloor, (budget − min(without, budget)) / with) when that is under 1 (only while `with` is above 0.01, as the game does);
        // 4. none under ShareFloor.
        // No shares: none (every weapon at U).
        public static Dictionary<string, double> ShareMultipliers(PriceInputs p, double multiplier)
        {
            var own = new Dictionary<string, double>();
            if (p.Shares == null || p.Shares.Count == 0)
                return own;
            foreach (KeyValuePair<string, int> share in p.Shares)
                if (share.Value > 0 && p.Standard.TryGetValue(share.Key, out int n) && n > 0 && p.Values.TryGetValue(share.Key, out double c) && c > 0.0001)
                    own[share.Key] = share.Value * StockShare / (n * c);
            if (own.Count > 0)
            {
                var inherited = new Dictionary<string, double>();
                foreach (KeyValuePair<string, double> a in own)
                {
                    string target = TargetOf(p, a.Key);
                    foreach (StorePool sits in p.Pools)
                    {
                        if (sits.StandardOf(a.Key) <= 0)
                            continue;
                        foreach (StorePool pool in p.Pools)
                        {
                            if (pool.System != sits.System)
                                continue;
                            foreach (string b in pool.Weapons())
                                if (!own.ContainsKey(b) && TargetOf(p, b) == target)
                                    inherited[b] = Math.Max(inherited.TryGetValue(b, out double had) ? had : 0, a.Value);
                        }
                    }
                }
                foreach (KeyValuePair<string, double> e in inherited)
                    own[e.Key] = e.Value;
                double budget = Budget(p.Price, p.AirHosting), with = 0, without = 0;
                foreach (KeyValuePair<string, int> e in p.Standard)
                    if (e.Value > 0 && p.Values.TryGetValue(e.Key, out double c))
                    {
                        if (own.TryGetValue(e.Key, out double m))
                            with += e.Value * c * m;
                        else
                            without += e.Value * c * multiplier;
                    }
                if (with > 0.01 && with + without > budget)
                {
                    double scale = Math.Max(ShareScaleFloor, (budget - Math.Min(without, budget)) / with);
                    if (scale < 1)
                        foreach (string w in new List<string>(own.Keys))
                            own[w] *= scale;
                }
            }
            foreach (string w in new List<string>(own.Keys))
                own[w] = Math.Max(own[w], ShareFloor);
            return own;
        }

        private static string TargetOf(PriceInputs p, string weapon) => p.Targets != null && p.Targets.TryGetValue(weapon, out string t) ? t : null;

        // (P3-P5) A loadout's price a round of every weapon in `Values`: c × M where it has its own multiplier, else c × U. Made once per catalogue
        // load (Data/StoreLayout.Price); the game adapter supplies the inputs, this is the arithmetic only. (In double, where the game reckons in
        // float: they differ by about a ten-millionth, which only an exact half point could feel; Value rounds such a half as exact arithmetic does.)
        public static Dictionary<string, double> LoadoutPrices(PriceInputs p)
        {
            double multiplier = Multiplier(p.Price, p.AirHosting, p.Standard, p.Values);
            Dictionary<string, double> own = ShareMultipliers(p, multiplier);
            var prices = new Dictionary<string, double>();
            foreach (KeyValuePair<string, double> e in p.Values)
                prices[e.Key] = e.Value * (own.TryGetValue(e.Key, out double m) ? m : multiplier);
            return prices;
        }

        // (P6) A weapon's premium at the campaign's year, from the game's two answers (IsAmmoPreIocAtYear, IsAmmoScarceAtYear): 4 before its
        // service entry, else 2 before full production, else 1.
        public static double Premium(bool beforeService, bool scarce) => beforeService ? PreServicePremium : scarce ? ScarcePremium : 1;

        // (P6) The premium on `weapon` aboard this class (1: none).
        public static double PremiumOf(ShipSpec spec, string weapon) => spec != null && spec.Premium.Count > 0 && spec.Premium.TryGetValue(weapon, out double m) && m > 1 ? m : 1;

        // Points a round of `weapon` aboard this class in `loadout` (0: not priced); its premium beyond her standard total aside.
        public static double Price(ShipSpec spec, string loadout, string weapon) => spec != null && weapon != null && spec.PricesFor(loadout).TryGetValue(weapon, out double p) ? p : 0;

        // (A weapon may go in a pool only with a price aboard this class in the pool's loadout, else it would be free; a standard weapon of
        // the pool without one costs 0, as the class's standard load always did. (Game item: price every allowed weapon and every date-based alternative of one.))
        public static bool Priced(ShipSpec spec, string loadout, StorePool pool, string weapon) => pool.StandardOf(weapon) > 0 || spec.PricesFor(loadout).ContainsKey(weapon);

        // --- Pools and fits ----------------------------------------------------------------------------------------------------------------

        public static bool HasPools(ShipSpec spec, string loadout) => spec != null && spec.PoolsFor(loadout).Count > 0;

        // Whether the class has pools in any loadout (custom weapons at all).
        public static bool HasAnyPools(ShipSpec spec)
        {
            if (spec == null)
                return false;
            foreach (KeyValuePair<string, List<StorePool>> e in spec.Pools)
                if (e.Value.Count > 0)
                    return true;
            return false;
        }

        public static StorePool Pool(ShipSpec spec, string loadout, string id)
        {
            foreach (StorePool pool in spec.PoolsFor(loadout))
                if (pool.Id == id)
                    return pool;
            return null;
        }

        // A pool's contents in a fit: the fit's own, else (no fit, or a pool not in it) a new dictionary of its standard contents.
        // ((1.0.1 1972 anachronisms) Never a weapon not in service in the pool's year (Data/WeaponDates: a Harpoon before 1977): a fit naming one
        // gives a copy without it. An older save's fits are cleaned as it loads, DatedWeapons.Withhold.)
        public static Dictionary<string, int> Contents(StorePool pool, ShipFit fit)
        {
            if (fit != null && fit.Pools.TryGetValue(pool.Id, out Dictionary<string, int> own))
            {
                if (pool.Year > 0)
                    foreach (string weapon in own.Keys)
                        if (!WeaponDates.InService(weapon, pool.Year))
                        {
                            var kept = new Dictionary<string, int>();
                            foreach (KeyValuePair<string, int> e in own)
                                if (WeaponDates.InService(e.Key, pool.Year))
                                    kept[e.Key] = e.Value;
                            return kept;
                        }
                return own;
            }
            var standard = new Dictionary<string, int>();
            foreach (var (w, n) in pool.Standard)
                standard[w] = (standard.TryGetValue(w, out int had) ? had : 0) + n;
            return standard;
        }

        // The standard fit of a named loadout, every pool in it.
        public static ShipFit Standard(ShipSpec spec, string loadout)
        {
            var fit = new ShipFit();
            foreach (StorePool pool in spec.PoolsFor(loadout))
                fit.Pools[pool.Id] = Contents(pool, null);
            return fit;
        }

        // Every pool of the loadout empty (R8's Add empty, the editor's Empty).
        public static ShipFit Empty(ShipSpec spec, string loadout)
        {
            var fit = new ShipFit();
            foreach (StorePool pool in spec.PoolsFor(loadout))
                fit.Pools[pool.Id] = new Dictionary<string, int>();
            return fit;
        }

        // (R4) The ship's Revert: the fit she had when the editing began, as a copy.
        public static ShipFit Revert(ShipFit original) => original?.Copy();

        // A ship's fit, the standard one of her loadout when she has none stored.
        public static ShipFit Of(ShipSpec spec, Hull ship) => ship.Fit ?? Standard(spec, ship.Loadout);

        // Her pools' rounds by weapon in a fit (null: the standard one).
        public static Dictionary<string, int> PoolRounds(ShipSpec spec, string loadout, ShipFit fit)
        {
            var rounds = new Dictionary<string, int>();
            foreach (StorePool pool in spec.PoolsFor(loadout))
                foreach (KeyValuePair<string, int> e in Contents(pool, fit))
                    rounds[e.Key] = (rounds.TryGetValue(e.Key, out int n) ? n : 0) + e.Value;
            return rounds;
        }

        // (R1, R7) The full load of a ship in `loadout` with `fit`: the loadout's (spec.AmmoFor: guns, countermeasures and every pool's standard
        // rounds) less the pools' standard rounds plus the fit's. No fit, or a class without pools: the spec's own dictionary, not a copy (asked
        // per ship many times an hour). A standard weapon the fit leaves out stays as a real 0 (a played mission reads an absent key as full).
        public static Dictionary<string, int> FullLoad(ShipSpec spec, string loadout, ShipFit fit)
        {
            Dictionary<string, int> standard = spec.AmmoFor(loadout);
            List<StorePool> pools = spec.PoolsFor(loadout);
            if (fit == null || pools.Count == 0)
                return standard;
            var load = new Dictionary<string, int>(standard);
            foreach (StorePool pool in pools)
                foreach (var (w, n) in pool.Standard)
                    load[w] = Math.Max(0, (load.TryGetValue(w, out int had) ? had : 0) - n);
            foreach (StorePool pool in pools)
                foreach (KeyValuePair<string, int> e in Contents(pool, fit))
                    load[e.Key] = (load.TryGetValue(e.Key, out int had) ? had : 0) + Math.Max(0, e.Value);
            return load;
        }

        // ((Custom weapons, prices as the game's, P7) A fit's value in points in `loadout`: for each weapon, over all her pools, the rounds within her
        // standard total of it × the loadout's price + the rounds beyond × the price × its premium (the game's PriceAmmoLine); summed, rounded once, at
        // the end. Null: the standard fit. ((Performance) Asked on every editor click and by Affordable's search: no copy of a pool's contents, and a
        // weapon's rounds summed over her pools only for a weapon with a premium, in a list made only then.)
        public static int Value(ShipSpec spec, string loadout, ShipFit fit)
        {
            List<StorePool> pools = spec.PoolsFor(loadout);
            Dictionary<string, double> prices = spec.PricesFor(loadout);
            bool premiums = spec.Premium.Count > 0;
            double sum = 0;
            List<(string Weapon, int Rounds)> beyond = null;
            void Add(string weapon, int rounds)
            {
                if (rounds <= 0 || !prices.TryGetValue(weapon, out double price))
                    return;
                if (!premiums || PremiumOf(spec, weapon) <= 1)
                {
                    sum += rounds * price;
                    return;
                }
                beyond ??= new List<(string, int)>();
                for (int i = 0; i < beyond.Count; i++)
                    if (beyond[i].Weapon == weapon)
                    {
                        beyond[i] = (weapon, beyond[i].Rounds + rounds);
                        return;
                    }
                beyond.Add((weapon, rounds));
            }
            foreach (StorePool pool in pools)
            {
                if (fit != null && fit.Pools.TryGetValue(pool.Id, out Dictionary<string, int> own))
                    foreach (KeyValuePair<string, int> e in own)
                        Add(e.Key, e.Value);
                else
                    foreach (var (w, n) in pool.Standard)
                        Add(w, n);
            }
            if (beyond != null)
                foreach (var (weapon, rounds) in beyond)
                {
                    int standard = 0;
                    foreach (StorePool pool in pools)
                        standard += pool.StandardOf(weapon);
                    int over = Math.Max(0, rounds - standard);
                    double price = prices[weapon];
                    sum += (rounds - over) * price + over * price * PremiumOf(spec, weapon);
                }
            // (An exact half, as a weapon's standard worth S × StockShare is by construction, rounds up as exact arithmetic says, not as the
            // doubles' last bit falls.)
            return (int)Math.Round(Math.Round(sum, 6), MidpointRounding.AwayFromZero);
        }

        public static int StandardValue(ShipSpec spec, string loadout) => Value(spec, loadout, null);

        // ((Custom weapons, the Refits tab's card) One weapon's share of a fit's value in `loadout`, unrounded, as Value counts it: `rounds` over her whole ship, those within
        // her standard total of it at the loadout's price, those beyond at the price × its premium; 0 for a weapon the loadout doesn't price.)
        public static double WeaponValue(ShipSpec spec, string loadout, string weapon, int rounds)
        {
            if (rounds <= 0 || !spec.PricesFor(loadout).TryGetValue(weapon, out double price))
                return 0;
            double premium = PremiumOf(spec, weapon);
            if (premium <= 1)
                return rounds * price;
            int over = Math.Max(0, rounds - StandardTotal(spec, loadout, weapon));
            return (rounds - over) * price + over * price * premium;
        }

        // Her standard rounds of a weapon over all the loadout's pools.
        public static int StandardTotal(ShipSpec spec, string loadout, string weapon)
        {
            int standard = 0;
            foreach (StorePool pool in spec.PoolsFor(loadout))
                standard += pool.StandardOf(weapon);
            return standard;
        }

        // A sum of points rounded as Value rounds it: once, half away from zero, past the doubles' last bit.
        public static int Points(double sum) => (int)Math.Round(Math.Round(sum, 6), MidpointRounding.AwayFromZero);

        // --- Room (R1, R4) -------------------------------------------------------------------------------------------------------------

        // Cells a pool's contents take: each weapon's rounds over its density, rounded up.
        public static int CellsUsed(StorePool pool, IReadOnlyDictionary<string, int> contents)
        {
            int cells = 0;
            foreach (KeyValuePair<string, int> e in contents)
                if (e.Value > 0)
                    cells += (e.Value + pool.DensityOf(e.Key) - 1) / pool.DensityOf(e.Key);
            return cells;
        }

        // The most rounds of `weapon` the pool could hold, the rest of its contents as they are (0 for a weapon not allowed in it). (Within
        // the game's slot limit of its target type too, the others of that type as they are: SlotRoom.)
        public static int Room(StorePool pool, IReadOnlyDictionary<string, int> contents, string weapon)
        {
            if (!pool.Allows(weapon))
                return 0;
            int cells = CellRoom(pool, contents, weapon);
            int most = pool.LimitOf(weapon, out string target);
            return most < 0 ? cells : Math.Min(cells, SlotRoom(pool, contents, weapon, target, most));
        }

        // ((Custom weapons, R8's budget) The most rounds of `weapon` in a pool that keep the fit's value (Value: summed,
        // rounded once) at `most` points or less, the rest of the fit as it is; int.MaxValue for a weapon without a price. Room aside: the caller takes
        // the smaller of the two. Value itself decides, so no screen's arithmetic can disagree with its rounding.
        public static int Affordable(ShipSpec spec, string loadout, ShipFit fit, string poolId, string weapon, int most)
        {
            StorePool pool = Pool(spec, loadout, poolId);
            double price = Price(spec, loadout, weapon);
            if (pool == null || price <= 0)
                return int.MaxValue;
            ShipFit next = Complete(spec, loadout, fit);
            Dictionary<string, int> contents = next.Pools[poolId];
            int ValueWith(int n)
            {
                contents[weapon] = n;
                return Value(spec, loadout, next);
            }
            int rest = ValueWith(0);
            if (rest > most)
                return 0;
            // ((P6) A round costs more beyond her standard total: Value is monotonic in the rounds, so from the estimate at the plain price (never
            // short) down by halves to the edge, then a round at a time; Value decides.)
            int high = Math.Max(1, (int)Math.Floor((most - rest + 0.5) / price) + 1), low = 0;
            while (ValueWith(high) <= most)
            {
                low = high;
                high = high > int.MaxValue / 2 ? int.MaxValue : high * 2;
                if (high == int.MaxValue)
                    return low;
            }
            while (high - low > 1)
            {
                int mid = low + (high - low) / 2;
                if (ValueWith(mid) <= most)
                    low = mid;
                else
                    high = mid;
            }
            return low;
        }

        private static int CellRoom(StorePool pool, IReadOnlyDictionary<string, int> contents, string weapon)
        {
            int others = 0;
            foreach (KeyValuePair<string, int> e in contents)
                if (e.Key != weapon && e.Value > 0)
                    others += (e.Value + pool.DensityOf(e.Key) - 1) / pool.DensityOf(e.Key);
            return Math.Max(0, pool.Cells - others) * pool.DensityOf(weapon);
        }

        // (The rounds of `weapon` its target type's slot limit leaves room for: `most` less the others of that type.)
        private static int SlotRoom(StorePool pool, IReadOnlyDictionary<string, int> contents, string weapon, string target, int most) =>
            Math.Max(0, most - OfTarget(pool, contents, target, except: weapon));

        // The rounds in `contents` of the weapons of a target type (less `except`'s).
        private static int OfTarget(StorePool pool, IReadOnlyDictionary<string, int> contents, string target, string except = null)
        {
            int n = 0;
            foreach (KeyValuePair<string, int> e in contents)
                if (e.Key != except && e.Value > 0 && pool.TargetOf.TryGetValue(e.Key, out string t) && t == target)
                    n += e.Value;
            return n;
        }

        private static string NameOf(IUnitCatalog catalog, string weapon) => catalog?.AmmoName(weapon) ?? weapon;

        // The refusal sentences (R6's "not allowed weapon", "no room"; a weapon with no price; a count below zero).
        public const string BelowZeroText = "Can't go below zero";

        public static string NoPriceText(IUnitCatalog catalog, string weapon) => $"{NameOf(catalog, weapon)} has no price for this class: it can't be fitted";

        public static string NotAllowedText(IUnitCatalog catalog, StorePool pool, string weapon) => $"{NameOf(catalog, weapon)} can't go in the {pool.System}";

        public static string NoRoomText(IUnitCatalog catalog, StorePool pool, string weapon, int room) =>
            room == 0 ? $"No room in the {pool.System} for {NameOf(catalog, weapon)}" : $"No room in the {pool.System}: {room} {NameOf(catalog, weapon)} at most";

        // (The game's slot limit of a target type: "The Mk 13 takes 8 Harpoon at most" when no other weapon of the type is in the
        // pool, else what is left of it.)
        public static string SlotLimitText(IUnitCatalog catalog, StorePool pool, string weapon, string target, int most, int room) =>
            room == most ? $"The {pool.System} takes {most} {NameOf(catalog, weapon)} at most"
            : $"The {pool.System} takes {most} rounds {Against(target)} at most: {room} more {NameOf(catalog, weapon)}";

        private static string Against(string target) => target == "AAW" ? "against aircraft" : target == "ASW" ? "against submarines" : "against ships";

        // --- Changes (R4) ----------------------------------------------------------------------------------------------------------------

        // A pool's rounds of a weapon set to `rounds`; null when done (`changed` the new fit), else why not (`changed` the fit as it was). A
        // round goes in only where its weapon is allowed and the pool has room for it given the rest.
        public static string Set(ShipSpec spec, string loadout, ShipFit fit, string poolId, string weapon, int rounds, out ShipFit changed, IUnitCatalog catalog = null)
        {
            changed = fit;
            StorePool pool = Pool(spec, loadout, poolId);
            if (pool == null)
                return "She has no such magazine or launcher";
            if (rounds < 0)
                return BelowZeroText;
            if (rounds > 0 && !pool.Allows(weapon))
                return NotAllowedText(catalog, pool, weapon);
            if (rounds > 0 && !Priced(spec, loadout, pool, weapon))
                return NoPriceText(catalog, weapon);
            Dictionary<string, int> contents = Contents(pool, fit);
            int room = Room(pool, contents, weapon);
            if (rounds > room)
            {
                // (The game's slot limit, when it is what stops it.)
                int most = pool.LimitOf(weapon, out string target);
                if (most >= 0 && room < CellRoom(pool, contents, weapon))
                    return SlotLimitText(catalog, pool, weapon, target, most, room);
                return NoRoomText(catalog, pool, weapon, room);
            }
            changed = With(spec, loadout, fit, pool, contents, weapon, rounds);
            return null;
        }

        // A copy of the fit (every pool in it) with one pool's weapon set.
        private static ShipFit With(ShipSpec spec, string loadout, ShipFit fit, StorePool pool, Dictionary<string, int> contents, string weapon, int rounds)
        {
            ShipFit next = Complete(spec, loadout, fit);
            var set = new Dictionary<string, int>(contents);
            if (rounds > 0)
                set[weapon] = rounds;
            else
                set.Remove(weapon);
            next.Pools[pool.Id] = set;
            return next;
        }

        // A copy of the fit with every pool of the loadout in it (the standard contents for one it lacks).
        private static ShipFit Complete(ShipSpec spec, string loadout, ShipFit fit)
        {
            var next = new ShipFit();
            foreach (StorePool pool in spec.PoolsFor(loadout))
                next.Pools[pool.Id] = new Dictionary<string, int>(Contents(pool, fit));
            return next;
        }

        // (R4) Fill a pool: each standard weapon up to its standard rounds as room allows, in order, the rest kept; then the first standard
        // weapon takes whatever room is left.
        public static ShipFit FillPool(ShipSpec spec, string loadout, ShipFit fit, string poolId)
        {
            StorePool pool = Pool(spec, loadout, poolId);
            if (pool == null)
                return fit;
            var contents = new Dictionary<string, int>(Contents(pool, fit));
            foreach (var (w, n) in pool.Standard)
            {
                int have = contents.TryGetValue(w, out int h) ? h : 0;
                contents[w] = Math.Max(have, Math.Min(pool.StandardOf(w), Room(pool, contents, w)));
            }
            if (pool.Standard.Count > 0)
            {
                string first = pool.Standard[0].Weapon;
                contents[first] = Math.Max(contents[first], Room(pool, contents, first));
            }
            ShipFit next = Complete(spec, loadout, fit);
            next.Pools[pool.Id] = contents;
            return next;
        }

        // (R4) Empty a pool.
        public static ShipFit EmptyPool(ShipSpec spec, string loadout, ShipFit fit, string poolId)
        {
            if (Pool(spec, loadout, poolId) == null)
                return fit;
            ShipFit next = Complete(spec, loadout, fit);
            next.Pools[poolId] = new Dictionary<string, int>();
            return next;
        }

        // (R4) Revert a pool to what it held in `original` (the fit when the editing began; null: the standard one).
        public static ShipFit RevertPool(ShipSpec spec, string loadout, ShipFit fit, string poolId, ShipFit original)
        {
            StorePool pool = Pool(spec, loadout, poolId);
            if (pool == null)
                return fit;
            ShipFit next = Complete(spec, loadout, fit);
            next.Pools[poolId] = new Dictionary<string, int>(Contents(pool, original));
            return next;
        }

        // --- Validity and storing --------------------------------------------------------------------------------------------------------

        // Why `fit` can't be carried in `loadout` (null: it can): a weapon not allowed in its pool, or a pool over its cells. Null fit: the standard.
        public static string Invalid(ShipSpec spec, string loadout, ShipFit fit, IUnitCatalog catalog = null)
        {
            if (fit == null)
                return null;
            foreach (StorePool pool in spec.PoolsFor(loadout))
            {
                Dictionary<string, int> contents = Contents(pool, fit);
                foreach (KeyValuePair<string, int> e in contents)
                {
                    if (e.Value < 0)
                        return BelowZeroText;
                    if (e.Value > 0 && !pool.Allows(e.Key))
                        return NotAllowedText(catalog, pool, e.Key);
                    if (e.Value > 0 && !Priced(spec, loadout, pool, e.Key))
                        return NoPriceText(catalog, e.Key);
                }
                int used = CellsUsed(pool, contents);
                if (used > pool.Cells)
                    return $"No room in the {pool.System}: {used} cells for {pool.Cells}";
                // (The game's slot limits.)
                foreach (KeyValuePair<string, int> limit in pool.SlotLimit)
                {
                    int of = OfTarget(pool, contents, limit.Key);
                    if (of > limit.Value)
                        return $"The {pool.System} takes {limit.Value} rounds {Against(limit.Key)} at most: {of} in this fit";
                }
            }
            return null;
        }

        // Whether two fits of a loadout hold the same (null: the standard one), pool by pool, a weapon at 0 as none.
        public static bool Same(ShipSpec spec, string loadout, ShipFit a, ShipFit b)
        {
            foreach (StorePool pool in spec.PoolsFor(loadout))
            {
                Dictionary<string, int> x = Contents(pool, a), y = Contents(pool, b);
                foreach (KeyValuePair<string, int> e in x)
                    if (e.Value != (y.TryGetValue(e.Key, out int n) ? n : 0))
                        return false;
                foreach (KeyValuePair<string, int> e in y)
                    if (e.Value != (x.TryGetValue(e.Key, out int n) ? n : 0))
                        return false;
            }
            return true;
        }

        // (R4) As stored: none for a fit equal to the standard one (or a class without pools), else a copy of every pool of the loadout, zeros
        // dropped (never the editor's own object).
        public static ShipFit Normalise(ShipSpec spec, string loadout, ShipFit fit)
        {
            if (fit == null || !HasPools(spec, loadout) || Same(spec, loadout, fit, null))
                return null;
            var stored = new ShipFit();
            foreach (StorePool pool in spec.PoolsFor(loadout))
            {
                var contents = new Dictionary<string, int>();
                foreach (KeyValuePair<string, int> e in Contents(pool, fit))
                    if (e.Value > 0)
                        contents[e.Key] = e.Value;
                stored.Pools[pool.Id] = contents;
            }
            return stored;
        }

        // (R8) A loadout with pools and not a round in any of them.
        public static bool NoRounds(ShipSpec spec, string loadout, ShipFit fit)
        {
            if (!HasPools(spec, loadout))
                return false;
            foreach (StorePool pool in spec.PoolsFor(loadout))
                foreach (KeyValuePair<string, int> e in Contents(pool, fit))
                    if (e.Value > 0)
                        return false;
            return true;
        }

        // (R6's time) Whether two named loadouts have the same launchers: their pools alike in system, kind and capacity (their ids aside).
        public static bool SameLaunchers(ShipSpec spec, string a, string b)
        {
            List<StorePool> x = spec.PoolsFor(a), y = spec.PoolsFor(b);
            if (ReferenceEquals(x, y))
                return true;
            if (x.Count != y.Count)
                return false;
            var left = new List<string>();
            var right = new List<string>();
            foreach (StorePool pool in x)
                left.Add($"{pool.System}|{pool.Kind}|{pool.Cells}");
            foreach (StorePool pool in y)
                right.Add($"{pool.System}|{pool.Kind}|{pool.Cells}");
            left.Sort(StringComparer.Ordinal);
            right.Sort(StringComparer.Ordinal);
            for (int i = 0; i < left.Count; i++)
                if (left[i] != right[i])
                    return false;
            return true;
        }

        // A copy of a fit with its weapons renamed as DatedWeapons renames those aboard (each pool moved slot by slot, Migrate).
        public static ShipFit Renamed(ShipFit fit, IEnumerable<(string From, string To, int Count)> slots)
        {
            if (fit == null)
                return null;
            var list = new List<(string From, string To, int Count)>(slots);
            ShipFit next = fit.Copy();
            foreach (Dictionary<string, int> contents in next.Pools.Values)
                DatedWeapons.Migrate(contents, list);
            return next;
        }
    }
}
