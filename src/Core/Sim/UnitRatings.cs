using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, own ratings) The mod's own ratings (Data/Ratings) of the campaign's ships, where the campaign has them:
    // - a class (Class): its loadout in service at the campaign's date (ShipSpec.DefaultLoadout), full, with its class's air group aloft:
    //   what the game master's arrivals weigh (AI/Cast.StrengthOf) and the unit card shows (UI/Strategy/ProcurementViewModel);
    // - a hull (Hull): its own loadout (Shipyards.HullLoadout), each term counted while it has a round of that ammunition left (less
    //   what it fired in a battle fought in part, `spent`), with its air group aboard (CarrierWings.CameIn: a carrier's kept wing, its
    //   flights ready on deck with it) at the loadouts its magazine still arms (CarrierWings.Armable); battle damage changes nothing.
    // - a hull as built (Built): its class in its own loadout, full, with its hull's whole air group: what its escort role goes by (CommanderGroups.AswShip, AawShip, StrongEscort), so that a
    //   group's make-up doesn't change as its magazines empty; the live rating (Hull) still decides strength, odds and battles.
    // A carrier's air wing counts everywhere but inside the auto-resolve's exchange, where its aircraft fight for
    // themselves: `wing` false, the hull alone (WeaponExchange).
    // (The AI asks often) Class and Built are kept by spec (they never change once read), Hull by hull until what
    // it has aboard changes (its ammunition, its wing and magazine: Stamp).
    internal static class UnitRatings
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShipSpec, Dictionary<string, (int, int, int)>> Fixed =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ShipSpec, Dictionary<string, (int, int, int)>>();

        private static (int Aaw, int Asuw, int Asw) Kept(ShipSpec spec, string key, Func<(int, int, int)> rate)
        {
            Dictionary<string, (int, int, int)> kept = Fixed.GetValue(spec, _ => new Dictionary<string, (int, int, int)>());
            lock (kept)
            {
                if (!kept.TryGetValue(key, out var rating))
                    kept[key] = rating = rate();
                return rating;
            }
        }

        public static (int Aaw, int Asuw, int Asw) Class(IUnitCatalog catalog, string unitIni)
        {
            ShipSpec spec = catalog.Ship(unitIni);
            return Kept(spec, "class", () => Ratings.Ship(catalog, spec, spec.DefaultLoadout, wing: spec.AirGroup));
        }

        public static (int Aaw, int Asuw, int Asw) Built(IUnitCatalog catalog, Hull hull)
        {
            ShipSpec spec = catalog.Ship(hull.UnitIni);
            string loadout = hull.Loadout ?? spec.DefaultLoadout;
            // ((Custom weapons, CS-rules R10) A ship with a fit as her fit makes her, kept with the fit (never changed in place once stored).)
            if (hull.Fit != null)
            {
                Dictionary<string, (int, int, int)> kept = FitKept.GetValue(hull.Fit, _ => new Dictionary<string, (int, int, int)>());
                string key = $"built|{hull.UnitIni}|{loadout}|{hull.Variant}|{hull.Name}";
                lock (kept)
                {
                    if (!kept.TryGetValue(key, out var own))
                        kept[key] = own = Ratings.Ship(catalog, spec, loadout, wing: spec.AirGroupOf(hull.Variant, hull.Name), fit: hull.Fit);
                    return own;
                }
            }
            return Kept(spec, $"built|{loadout}|{hull.Variant}|{hull.Name}", () => Ratings.Ship(catalog, spec, loadout, wing: spec.AirGroupOf(hull.Variant, hull.Name)));
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ShipFit, Dictionary<string, (int, int, int)>> FitKept =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ShipFit, Dictionary<string, (int, int, int)>>();

        // (0.26, auto-resolve step 5) A class's hull alone in a loadout, full, no air group: what makes a ship an ASW hunter in the exchange
        // (its helicopters hunt for themselves there). Kept by spec.
        public static (int Aaw, int Asuw, int Asw) HullOnly(IUnitCatalog catalog, string unitIni, string loadout = null)
        {
            ShipSpec spec = catalog.Ship(unitIni);
            loadout ??= spec.DefaultLoadout;
            return Kept(spec, $"hull|{loadout}", () => Ratings.Ship(catalog, spec, loadout));
        }

        private sealed class Memo
        {
            public long Stamp;
            public bool Wing;
            public IUnitCatalog Catalog;
            public (int, int, int) Rating;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Hull, Memo> Live = new System.Runtime.CompilerServices.ConditionalWeakTable<Hull, Memo>();

        public static (int Aaw, int Asuw, int Asw) Hull(IUnitCatalog catalog, Hull hull, IEnumerable<ParkedReady> ready = null,
                                                        IReadOnlyDictionary<string, int> spent = null, bool wing = true)
        {
            ShipSpec spec = catalog.Ship(hull.UnitIni);
            // ((Custom weapons, CS-rules R10) Her fit's weapons, when she has one.)
            (int, int, int) Rate() => Ratings.Ship(catalog, spec, hull.Loadout ?? spec.DefaultLoadout, Has(spec, hull, spent),
                                                    wing ? CarrierWings.CameIn(spec, hull, ready) : null, wing ? CarrierWings.Armable(catalog, spec, hull, ready) : null, hull.Fit);
            // (Kept only for the plain question, no battle's `spent` nor flights ready on deck.)
            if (spent != null || ready != null && ready.Any())
                return Rate();
            long stamp = Stamp(hull);
            Memo memo = Live.GetValue(hull, _ => new Memo { Stamp = stamp - 1 });
            lock (memo)
            {
                if (memo.Stamp != stamp || memo.Wing != wing || !ReferenceEquals(memo.Catalog, catalog))
                {
                    memo.Rating = Rate();
                    memo.Stamp = stamp;
                    memo.Wing = wing;
                    memo.Catalog = catalog;
                }
                return memo.Rating;
            }
        }

        // What a hull's live rating stands on, in one number: its class and loadout, the rounds aboard, its wing's aircraft and magazine.
        private static long Stamp(Hull hull)
        {
            unchecked
            {
                long h = (hull.UnitIni?.GetHashCode() ?? 0) * 31L + (hull.Loadout?.GetHashCode() ?? 0) + (hull.Variant?.GetHashCode() ?? 0) * 7L;
                // ((Custom weapons) Her fit, by the object: a new fit is a new one, never changed in place. None: nothing added.)
                if (hull.Fit != null)
                    h = h * 13 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(hull.Fit);
                foreach (var a in hull.Ammo)
                    h += (a.Key.GetHashCode() * 1_000_003L) ^ (a.Value + 1L) * 2_654_435_761L;
                if (hull.Wing != null)
                {
                    h = h * 17 + (long)(hull.Wing.Points * 1000);
                    foreach (var a in hull.Wing.Aircraft)
                        h += (a.Key.GetHashCode() * 97L) ^ (a.Value + 1L) * 40_503L;
                    foreach (var s in hull.Wing.Stores)
                        h += (s.Key.GetHashCode() * 89L) ^ (s.Value + 1L) * 69_069L;
                }
                return h;
            }
        }

        // Whether a hull has a round of `ammo` left (less `spent`): any its loadout holds none of is no stock, always had.
        public static Func<string, bool> Has(ShipSpec spec, Hull hull, IReadOnlyDictionary<string, int> spent = null)
        {
            Dictionary<string, int> full = Logistics.FullLoad(spec, hull);
            return ammo => !full.ContainsKey(ammo)
                           || (hull.Ammo.TryGetValue(ammo, out int n) ? n : 0) - (spent != null && spent.TryGetValue(ammo, out int s) ? s : 0) > 0;
        }

        // A rating's three figures summed: a group's strength (Commander, AdmiraltyOperations, Battles.SortieNeeds), at least 1 a ship.
        public static int Sum((int Aaw, int Asuw, int Asw) rating) => Math.Max(1, rating.Aaw + rating.Asuw + rating.Asw);

        // (0.26, own ratings: the unknown-enemy stand-in is the median class of the enemy's catalogue, rated with the new
        // ratings) What a ship of `sideId` the other side hasn't identified is taken for, summed: its catalogue's median surface warship
        // (AutoResolve.MedianClass), full, with its air group; when its catalogue has none (or the side isn't
        // known), the median of every side's warships in the campaign (its catalogues, else its fleets afloat). (9 a ship before 0.26.) 1 with no warship anywhere.
        public static int UnknownShip(CampaignState state, IUnitCatalog catalog, string sideId)
        {
            if (state == null)
                return 1;
            // (The catalogues' medians kept by campaign and catalogue: the AI asks for each enemy it weighs.)
            Dictionary<(IUnitCatalog, string), string> medians = Medians.GetValue(state.Definition, _ => new Dictionary<(IUnitCatalog, string), string>());
            string Median(string side)
            {
                lock (medians)
                {
                    if (!medians.TryGetValue((catalog, side ?? ""), out string m))
                        medians[(catalog, side ?? "")] = m = AutoResolve.MedianClass(state, catalog, side, BattleUnitKind.Ship);
                    return m;
                }
            }
            string median = (sideId == null ? null : Median(sideId)) ?? Median(null) ?? MedianAfloat(state, catalog);
            return median == null ? 1 : Sum(Class(catalog, median));
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CampaignDefinition, Dictionary<(IUnitCatalog, string), string>> Medians =
            new System.Runtime.CompilerServices.ConditionalWeakTable<CampaignDefinition, Dictionary<(IUnitCatalog, string), string>>();

        // (A campaign whose catalogues list no warship: the median of the warships its fleets sail, ship by ship, as MedianClass orders them.)
        private static string MedianAfloat(CampaignState state, IUnitCatalog catalog)
        {
            List<string> classes = state.TaskForces.SelectMany(t => t.Ships).Select(s => s.UnitIni)
                .Where(u => !catalog.IsSubmarine(u) && !u.Contains("_ssbn") && !(state.Definition.ground.lift.TryGetValue(u, out int lift) && lift > 0)
                            && !catalog.Ship(u).Merchant && !Replenishment.Carrier(state.Definition, u))
                .OrderBy(u => Scoring.ShipValue(catalog.Ship(u))).ThenBy(u => u, StringComparer.Ordinal).ToList();
            return classes.Count == 0 ? null : classes[classes.Count / 2];
        }

        // (0.26, own ratings: the old scale's constants re-anchored to the new one) The campaigns' 1985 surface warships (the
        // approved table's 70 default rows: escorts, cruisers, carriers with their wings, patrol craft; not landing ships nor auxiliaries)
        // rated both ways, summed: the game's AAW 214, ASuW 284, ASW 254 (752 in all), the mod's 230, 223, 293 (746). A constant that
        // weighed so many points of the game's ratings weighs as many of the mod's times their ratio (AnchorAaw, AnchorAsuw, AnchorSum):
        // the same over the whole fleet then.
        public const double GameAawSum = 214, OwnAawSum = 230, GameAsuwSum = 284, OwnAsuwSum = 223, GameAswSum = 254, OwnAswSum = 293;
        public const double AnchorAaw = OwnAawSum / GameAawSum, AnchorAsuw = OwnAsuwSum / GameAsuwSum, AnchorAsw = OwnAswSum / GameAswSum,
                            AnchorSum = (OwnAawSum + OwnAsuwSum + OwnAswSum) / (GameAawSum + GameAsuwSum + GameAswSum);

        // (Its escort roles: Data/Ratings.RoleIs.)
        public static bool Role((int Aaw, int Asuw, int Asw) rating, int category) => Ratings.RoleIs(rating, category);
    }
}
