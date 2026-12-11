using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework A4: historical caps and our own name lists) The names ships of a class sail under:
    // - a class with a list in hull_names.json (CampaignDefinition.hullNames, docs/caps/names.csv's used rows, for the campaign's year)
    //   for a hull of the list's flag (its own: Flags.OfShip; the DDR's Osas have theirs, a Soviet Osa none) takes the list's next name
    //   in order (the game's names first, then those the game lacks): a name the game has sails that hull's variant (any year's:
    //   ShipSpec.AllHulls, Eisenhower dated 1987 by the game), one it lacks the class's Default under that name (Hull.Renamed, as
    //   campaign.json's USS Midway); a name the game has but must not be used (the game's Prj 1124M boats as Grisha III in 1985) is
    //   simply not in the list. Any other class takes the game's named hulls in service that year (ShipSpec.Hulls), as before;
    // - never a name afloat on the side, nor one given before (CampaignState.HullNamesGiven: sunk, it is not given again:
    //   names already afloat or sunk on that side are skipped); with the list run out, the class's name and a number (Shipyards.NameHull,
    //   as before); ((Rework P7, package F) for a side he doesn't command: the class's names never given, then one whose bearer was only taken
    //   off the map, then its navy's extra names of the kind (hull_names.json "extras"), then a number; a name he sank never again, on any class);
    // - a named stand-in (StandIn: campaign.json "standIns", USS Midway on a Kitty Hawk hull, Shirane and Kurama on Haruna hulls) is
    //   no ship of the class for its limit (Sim/ClassLimits).
    internal static class HullNames
    {
        // ((The hull-name warnings fold into one log line.) How many names a campaign's start lists in its one line.)
        public const int RenamedShown = 5;

        // The one line for a campaign start's ships named in campaign.json that the game has no hull of (`renamed`: "USS Midway
        // (usn_cv_kitty_hawk)" each, the full list for the debug log): their count and the first RenamedShown; null for none.
        public static string RenamedSummary(IReadOnlyList<string> renamed)
        {
            if (renamed == null || renamed.Count == 0)
                return null;
            string first = string.Join(", ", renamed.Take(RenamedShown));
            string more = renamed.Count > RenamedShown ? $" and {renamed.Count - RenamedShown} more" : "";
            return $"campaign.json names {renamed.Count} ship{(renamed.Count == 1 ? "" : "s")} the game has no hull of ({first}{more}): each sails as its class's default hull under that name.";
        }

        // The list for a hull of `unit` flying `nation`, or null (none: the game's hulls).
        public static List<string> ListFor(CampaignDefinition definition, string unit, string nation) => definition?.hullNames?.For(unit, nation);

        // A hull's flag for its list: Flags.OfShip (Hull.Nation, else its variant's or class's flag in the game, else the catalogue's).
        public static List<string> ListFor(CampaignState state, IUnitCatalog catalog, string sideId, Hull hull) =>
            ListFor(state.Definition, hull.UnitIni, Flags.OfShip(state, catalog, sideId, hull, null));

        // The game's variant of that name (any year), or null.
        public static string VariantOf(ShipSpec spec, string name) =>
            spec.Hulls.Concat(spec.AllHulls).FirstOrDefault(h => h.Variant != null && Equal(h.Name, name)).Variant;

        // The same ship's name: the same written, or the same without its hull number ("Carl Vinson" for "Carl Vinson CVN-70", as
        // campaign.json may name a ship: StateFactory.ShipNames.Matches).
        public static bool Same(string a, string b) =>
            !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && (Equal(a, b) || Equal(Hull.ShortName(a.Trim()), Hull.ShortName(b.Trim())));

        private static bool Equal(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        // (Rework A4: named stand-ins never count) A stand-in: a ship campaign.json starts on another class's hull, as its
        // "standIns" names her ("usn_cv_kitty_hawk named Midway CV-41"): never a ship of that class for its limit. Explicit, by name
        // (an older save's Midway too: the campaign's file is read again), not guessed: the rule "renamed to a name the class's lists
        // lack" took 26 of Atlantic 1972's real hulls for stand-ins, then named as their navies wrote them ("KNM Oslo F300", "Dostoyny",
        // "Garcia DE-1040") where the game writes "Oslo F300", "Dostoynyy SKR-503", "Garcia FF-1040" (since audit L55 the game's spelling
        // but for the 1972 designations, as "Garcia DE-1040"). A numbered "Kitty Hawk-class 2"
        // and a hull of our list are the class's own; an ally's ship on a US or Soviet class is not counted by its flag (ClassLimits).
        public static bool StandIn(CampaignDefinition definition, Hull hull) =>
            hull?.Name != null && definition?.standIns != null
            && definition.standIns.Any(s => AirWings.KeyOf(s ?? "") is var (unit, ship) && unit == hull.UnitIni && ship != null && Equal(ship, hull.Name));

        // (Lower case: a save read the set back without its comparer (until audit L59: CampaignSave.ComparerKeeper),
        // so the key itself ignores case; kept, an older save's keys are lower case already.)
        public static string Key(string sideId, string unit, string name) => $"{sideId}|{unit}|{name?.Trim()}".ToLowerInvariant();

        // Given before: by the name or by it without its hull number, either way round (Given keeps both: "Carl Vinson" given at the
        // start stops "Carl Vinson CVN-70", and "Carl Vinson CVN-70" given stops "Carl Vinson").
        public static bool WasGiven(CampaignState state, string sideId, string unit, string name) =>
            state.HullNamesGiven.Contains(Key(sideId, unit, name)) || state.HullNamesGiven.Contains(Key(sideId, unit, Hull.ShortName(name?.Trim())));

        // Remembered as given (the start's ships, each one a yard names: Shipyards.NameHull), so never given again.
        // ((Rework P7, package F) Also side-wide, "side||short name" (an extra name is shared by the classes of a kind: WasGivenOnSide).)
        public static void Given(CampaignState state, string sideId, Hull hull)
        {
            if (string.IsNullOrWhiteSpace(hull?.Name))
                return;
            state.HullNamesGiven.Add(Key(sideId, hull.UnitIni, hull.Name));
            state.HullNamesGiven.Add(Key(sideId, hull.UnitIni, Hull.ShortName(hull.Name.Trim())));
            state.HullNamesGiven.Add(Key(sideId, "", Hull.ShortName(hull.Name.Trim())));
        }

        // ---- (Rework P7, package F) Sunk, removed, and the extras -------------------------------------------------------

        // Given before on the side, on any class (from P7 on: an older save's names are kept per class only, and no extra was given there).
        public static bool WasGivenOnSide(CampaignState state, string sideId, string name) =>
            state.HullNamesGiven.Contains(Key(sideId, "", Hull.ShortName(name?.Trim())));

        // "side|short name", lower case, as HullNamesSunk and HullNamesRemoved keep a name.
        public static string SunkKey(string sideId, string name) => $"{sideId}|{Hull.ShortName(name?.Trim())?.Trim()}".ToLowerInvariant();

        // A ship of a side he doesn't command sunk (or lost where he took her port): her name never given again on any class of the side.
        // His own side's are kept by HullNamesGiven as before.
        public static void Sunk(CampaignState state, string sideId, Hull hull)
        {
            if (string.IsNullOrWhiteSpace(hull?.Name) || sideId == null || state.IsPlayerSide(sideId))
                return;
            string key = SunkKey(sideId, hull.Name);
            state.HullNamesSunk.Add(key);
            state.HullNamesRemoved.Remove(key);
        }

        // A ship of a side he doesn't command only taken off the map (Cast.RemoveQuietly, HiddenSubs.Gone): her name may return. Never one he sank.
        public static void Removed(CampaignState state, string sideId, Hull hull)
        {
            if (string.IsNullOrWhiteSpace(hull?.Name) || sideId == null || state.IsPlayerSide(sideId))
                return;
            string key = SunkKey(sideId, hull.Name);
            if (!state.HullNamesSunk.Contains(key))
                state.HullNamesRemoved.Add(key);
        }

        public static bool WasSunk(CampaignState state, string sideId, string name) => state.HullNamesSunk.Contains(SunkKey(sideId, name));

        // Its bearer only taken off the map (and not sunk since): it may be given again.
        public static bool MayReturn(CampaignState state, string sideId, string name) =>
            state.HullNamesRemoved.Contains(SunkKey(sideId, name)) && !WasSunk(state, sideId, name);

        // A ship's kind for the extras (HullNamesDefinition.Kinds): its role (AI/Commander.RoleOf).
        public static string KindOf(CampaignState state, IUnitCatalog catalog, string unit)
        {
            switch (AI.Commander.RoleOf(state, catalog, unit))
            {
                case AI.Commander.ShipRole.Capital: return "capital";
                case AI.Commander.ShipRole.Escort: return "escort";
                case AI.Commander.ShipRole.PatrolCraft: return "patrol";
                case AI.Commander.ShipRole.Submarine: return "submarine";
                case AI.Commander.ShipRole.Ballistic: return "ballistic";
                case AI.Commander.ShipRole.Landing: return "landing";
                default: return "auxiliary";
            }
        }

        // The extra names for a hull of a side by her flag (Flags.OfShip) and kind, or null. ((Rework P7) A carrier (the
        // game's Carrier or CVS role) takes her navy's "carrier" list where it has one, else its "capital" list: presidents' names read right
        // on a carrier, not on a battleship.)
        public static List<string> ExtrasFor(CampaignState state, IUnitCatalog catalog, string sideId, Hull hull)
        {
            HullNamesDefinition names = state.Definition?.hullNames;
            if (names == null)
                return null;
            string nation = Flags.OfShip(state, catalog, sideId, hull, null), kind = KindOf(state, catalog, hull.UnitIni);
            if (kind == "capital" && Carrier(catalog, hull.UnitIni) && names.ExtrasFor(nation, "carrier") is List<string> carriers)
                return carriers;
            return names.ExtrasFor(nation, kind);
        }

        private static bool Carrier(IUnitCatalog catalog, string unit) => catalog.Ship(unit) is ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS"));
    }
}
