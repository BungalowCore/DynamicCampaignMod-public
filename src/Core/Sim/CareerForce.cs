using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1f-2: the recognition cards, reference panel and budget gauge) What the Career setup screen's Force step says
    // of a class and of the group being composed, pure, from the unit catalogue the campaign already reads (no figure invented: the game's
    // files give no crew, so none is shown):
    // - a class's role tag (AAW, ASW or ASuW: its best of the mod's own ratings, Data/Ratings, its embarked aircraft counted) and its "role in
    //   your TF" line, by kind (carrier, submarine) and that role;
    // - its weapon chips: the distinct weapons of its default load, missiles first, then anti-submarine weapons, torpedoes and guns, and its
    //   embarked aircraft;
    // - the group's balance as dots (Balance: the rule below).
    internal static class CareerForce
    {
        public const string Aaw = "AAW", Asw = "ASW", Asuw = "ASuW";

        // A ship's ratings (0-9 each) with its embarked aircraft; zero when the catalogue can't rate it. ((Custom weapons, CS-rules R8, R10)
        // `fit`: the weapons picked for her (of her class's default loadout, as the Career start buys her; null: the standard ones), so that the
        // group's balance follows them.)
        // ((Custom weapons, Career fit choice) `loadout`: the named fit she is bought in (null: her fit of the year).)
        public static (int Aaw, int Asuw, int Asw) Ratings(IUnitCatalog catalog, string unit, ShipFit fit = null, string loadout = null)
        {
            try
            {
                ShipSpec spec = catalog.Ship(unit);
                return spec == null ? (0, 0, 0) : Data.Ratings.Ship(catalog, spec, loadout: loadout, wing: spec.AirGroup, fit: fit);
            }
            catch (Exception)
            {
                return (0, 0, 0);
            }
        }

        // Its best area (ties: AAW, ASW, then ASuW); null when it rates nothing.
        public static string RoleTag((int Aaw, int Asuw, int Asw) r)
        {
            int best = Math.Max(r.Aaw, Math.Max(r.Asuw, r.Asw));
            if (best <= 0)
                return null;
            return r.Aaw == best ? Aaw : r.Asw == best ? Asw : Asuw;
        }

        // (("Role in your TF") The class's place in the group, by its kind and best area.
        public static string RoleInGroup(string category, bool submarine, (int Aaw, int Asuw, int Asw) r)
        {
            if (category == "Carriers")
                return "The group's air wing: strike, fleet air defence and ASW from the deck";
            if (submarine)
                return r.Asuw >= r.Asw ? "Scouts and strikes ahead of the group, unseen" : "Hunts the enemy's submarines ahead of the group, unseen";
            return RoleTag(r) switch
            {
                Aaw => "Area air defence: shields the group from aircraft and their missiles",
                Asw => "Submarine screen: sonar and ASW weapons between the group and the enemy's boats",
                Asuw => "Surface strike: the group's anti-ship punch",
                _ => "Fills out the screen",
            };
        }

        // An aircraft type's place among the squadrons, by its category (Data/UnitCategories.OfAircraft).
        public static string RoleInSquadrons(string category) => category switch
        {
            "Fighters" => "Air cover: holds the enemy's bombers off your field and your ships",
            "Heavy bombers" => "Long-range strike at the enemy's groups and bases",
            "Maritime patrol and ASW" => "Searches the sea and hunts submarines far out",
            "Strike and attack" => "Strikes the enemy's ships and bases",
            "Support" => "Sees and jams for the rest: early warning, reconnaissance or EW",
            _ => "Fills out the squadrons",
        };

        // The distinct weapons of a ship's default load, missiles first, then anti-submarine weapons, torpedoes and guns (the game's names),
        // then its embarked aircraft's first type; at most `most`.
        // ((Custom weapons) `fit`: the weapons picked for her, of her class's default loadout; null: its standard load.)
        public static List<string> WeaponChips(IUnitCatalog catalog, string unit, int most = 4, ShipFit fit = null)
        {
            var chips = new List<string>();
            try
            {
                ShipSpec spec = catalog.Ship(unit);
                if (spec == null)
                    return chips;
                AmmoCategory[] order = { AmmoCategory.Missile, AmmoCategory.AntiSubmarine, AmmoCategory.Torpedo, AmmoCategory.Rocket, AmmoCategory.Gun };
                var named = (fit == null ? spec.Ammo : Fits.FullLoad(spec, null, fit)).Where(a => a.Value > 0).Select(a => (Category: catalog.AmmoCategory(a.Key), Name: catalog.AmmoName(a.Key), a.Value))
                    .Where(a => Array.IndexOf(order, a.Category) >= 0 && !string.IsNullOrWhiteSpace(a.Name))
                    .OrderBy(a => Array.IndexOf(order, a.Category)).ThenByDescending(a => a.Value).Select(a => a.Name).Distinct().ToList();
                string air = spec.AirGroup.Where(g => g.Count > 0).Select(g => catalog.Aircraft(g.Aircraft)?.DisplayName ?? g.Aircraft).FirstOrDefault();
                chips.AddRange(named.Take(air == null ? most : most - 1));
                if (air != null)
                    chips.Add(air);
            }
            catch (Exception)
            {
                // (A class the catalogue can't read: no chips.)
            }
            return chips;
        }

        // An aircraft type's weapons: the distinct weapons of its loadouts, most carried first; at most `most`.
        public static List<string> AircraftChips(IUnitCatalog catalog, string unit, int most = 4)
        {
            try
            {
                AircraftSpec spec = catalog.Aircraft(unit);
                if (spec == null)
                    return new List<string>();
                return spec.Loadouts.SelectMany(l => l.Weapons).GroupBy(w => catalog.AmmoName(w.Key)).Where(g => !string.IsNullOrWhiteSpace(g.Key))
                    .OrderByDescending(g => g.Sum(w => w.Value)).Select(g => g.Key).Take(most).ToList();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        // ((The group's AAW/ASW/surface balance) The rule: each area's dots (0-3) from the sum of the group's ratings in it (each
        // ship's 0-9, Data/Ratings, its embarked aircraft counted): 3 or more one dot (one ship that can do it a little), 8 or more two (one
        // ship built for it, or two that can), 14 or more three (two ships built for it).
        public const int OneDot = 3, TwoDots = 8, ThreeDots = 14;

        public static int Dots(int sum) => sum >= ThreeDots ? 3 : sum >= TwoDots ? 2 : sum >= OneDot ? 1 : 0;

        public static (int Aaw, int Asw, int Surface) Balance(IEnumerable<(int Aaw, int Asuw, int Asw)> ratings)
        {
            var list = (ratings ?? Enumerable.Empty<(int, int, int)>()).ToList();
            return (Dots(list.Sum(r => r.Aaw)), Dots(list.Sum(r => r.Asw)), Dots(list.Sum(r => r.Asuw)));
        }

        // The gauge's last words: what the group most lacks, and what the points left still buy.
        // ((The player chooses without points) `free`, a submarine start (CareerStarts.Free): what the group lacks
        // only, nothing of points or a budget.)
        public static string BalanceNote((int Aaw, int Asw, int Surface) dots, int count, int left, string cheapestAffordable, bool free = false)
        {
            // (A submarine start (the only free one) picks a boat.)
            if (count == 0)
                return free ? "Nothing picked yet: add a boat from the catalogue." : "Nothing picked yet: add a ship from the catalogue.";
            string weakest = dots.Aaw <= dots.Asw && dots.Aaw <= dots.Surface ? "air defence" : dots.Asw <= dots.Surface ? "submarine defence" : "anti-ship punch";
            if (free)
                return Math.Min(dots.Aaw, Math.Min(dots.Asw, dots.Surface)) >= 2 ? "A balanced group." : $"Thinnest in {weakest}.";
            string room = cheapestAffordable == null ? "the budget takes no more" : $"the points left still buy {cheapestAffordable}";
            return Math.Min(dots.Aaw, Math.Min(dots.Asw, dots.Surface)) >= 2 ? $"A balanced group; {room}." : $"Thinnest in {weakest}; {room}.";
        }
    }
}
