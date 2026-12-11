using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The campaign recap (0.24.1, F4; State/Recap): counted where a result is applied, in the one place each:
    // - a battle, played or auto-resolved, a landing's too (Battles.Apply): the units destroyed on each side by kind and class (the
    //   enemy's named as the report names them under the fog, "Unidentified aircraft" until identified; but a ship or submarine sunk
    //   by her class all the same: SunkIsKnown), the weapons our units fired
    //   (its `fired`, by tag: what the survivors and the aircraft gone home fired, played or settled; a unit destroyed has none read in a
    //   played battle, while (0.26, auto-resolve step 3, D5) an auto-resolve gives the lost's fire too; a carrier's air wing in an
    //   auto-resolve is drawn from the carrier's magazine by supply category, not by name), and the kills;
    // - an air strike on a base (BaseStrikes): the raiders shot down and the parked aircraft and ships destroyed, the weapons a
    //   flight's raiders let go (BaseStrikes.Strike, Release).
    // The kills: the game says only which units were destroyed, not by whom (a played battle's readback has no killer, auto-resolve
    // none either), so a kill of ours is shared among our units that fired a weapon able to hit that kind of target, in proportion to
    // the rounds fired (Credit); our units' kills at a base are all its raiders' squadron's. A kill nobody fired for is credited to
    // no one. (0.25, Batch 10) Credited to each unit by its own id, in its honours record (State/CampaignLog, Sim/CampaignLogs): by
    // name before (CampaignRecap.Credits, an older save's kept as they were), so a ship rebuilt under a sunk one's name took her kills
    // over, and the sunk one left the top units.
    internal static class Recaps
    {
        // The most classes listed for a kind of unit, weapons, and units.
        public const int ClassEntries = 5, WeaponEntries = 8, TopUnits = 5;

        // The weapons counted by name: the missiles, torpedoes, bombs and rockets. Not the guns (a ship fires hundreds of rounds), the
        // sonobuoys nor the countermeasures.
        public static bool Counted(AmmoCategory category) =>
            category == AmmoCategory.Missile || category == AmmoCategory.Torpedo || category == AmmoCategory.AntiSubmarine
            || category == AmmoCategory.Bomb || category == AmmoCategory.Rocket;

        internal static RecapKind KindOf(BattleUnit unit) =>
            unit.Kind == BattleUnitKind.Aircraft ? RecapKind.Aircraft : unit.Kind == BattleUnitKind.Submarine ? RecapKind.Submarine
            : unit.Kind == BattleUnitKind.Land ? RecapKind.Land : RecapKind.Ship;

        // ((Sunk enemies become identified in the kill statistics, so that the player can see them) An enemy
        // ship or submarine sunk is known by its class in the campaign's statistics (the recap's kills and the kill log), identified in
        // the battle or not: the wreck tells. Not aircraft nor land units, and not the battle's report, which shows what was seen.
        internal static bool SunkIsKnown(BattleUnit unit) => unit.Kind == BattleUnitKind.Ship || unit.Kind == BattleUnitKind.Submarine;

        private static void Won(Dictionary<RecapKind, int> won, RecapKind kind) => won[kind] = (won.TryGetValue(kind, out int n) ? n : 0) + 1;

        // ((Allied battle AI, package 4) Whose share a kill is in (Count): no one's (the share over all our units, as before), his own
        // taskforce's, the allies'; by the game's credit (BattleSides.KillSides), a unit not listed or none (an aircraft off a deck) no one's.)
        internal const int NoOnesKill = 0, HisKill = 1, AlliesKill = 2;

        internal static int ShareOf(IReadOnlyDictionary<string, bool> sides, BattleUnit unit) =>
            unit == null || sides == null || !sides.TryGetValue(unit.Tag, out bool allies) ? NoOnesKill : allies ? AlliesKill : HisKill;

        // ((Allied battle AI, package 4; answer B) A battle's fields by their base's name, as the parked losses name them (Battles.ApplyFields:
        // the base's name), to their campaign tag, as the kills of their aircraft are counted (BattlePlan.WingKilledBy). The first of a name.)
        private static Dictionary<string, string> FieldTagsByName(CampaignState state, BattlePlan plan)
        {
            var tags = new Dictionary<string, string>();
            foreach (BattleUnit field in plan.Units.Where(u => u.Kind == BattleUnitKind.Field && u.Tag != null))
                if (state.Base(field.BaseId)?.name is string name && !tags.ContainsKey(name))
                    tags[name] = field.Tag;
            return tags;
        }

        // ((Allied battle AI, package 4) The honours keys of the allies' units in a battle (BattleUnit.Allied), which the kill log names
        // "(allied)" in the share of no one's kills: none that a unit of his own shares (a squadron with a flight on each side keeps its plain
        // name there; in the allies' own share every key is marked, Count).)
        internal static HashSet<string> AlliedKeys(CampaignState state, IUnitCatalog catalog, BattlePlan plan)
        {
            string player = plan.Engagement.PlayerSideId;
            var allied = new HashSet<string>();
            var own = new HashSet<string>();
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == player && u.Kind != BattleUnitKind.Field && u.Kind != BattleUnitKind.Land))
                if (CreditKeyOf(state, catalog, plan, unit) is string key)
                    (unit.Allied ? allied : own).Add(key);
            allied.ExceptWith(own);
            return allied;
        }

        // A result applied: what a battle (or strike) destroyed, with the fog as the report has it (`sight`: null when all is known),
        // the weapons of ours fired, and the kills credited. `creditTo`: a strike's, the honours key of its raiders' squadron
        // (CampaignLogs.KeyOf), when we are the striker. `wingLost`, `parkedLost`: the aircraft lost that aren't units of the plan,
        // as Scoring.Report takes them (a carrier's by her tag). (0.25, Batch 10) And the campaign's log unit by unit (CampaignLogs.
        // Result): `happened` and `place` name the event ("Battle", "40 nm from Sasebo"; null: a battle where the plan's engagement
        // was), `fuelOut` our aircraft that ran dry in it. The kills are credited to our units by their own ids (their honours
        // records, State/CampaignLog), no longer by name in CampaignRecap.Credits (an older save's are kept there and shown).
        public static void Count(CampaignState state, IUnitCatalog catalog, BattlePlan plan, ICollection<string> destroyed,
                                 IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost = null,
                                 IReadOnlyList<(string SideId, string UnitIni, string Field)> parkedLost = null,
                                 Func<BattleUnit, Scoring.Sight> sight = null,
                                 IReadOnlyDictionary<string, Dictionary<string, int>> fired = null, string creditTo = null,
                                 string happened = null, string place = null, ICollection<string> fuelOut = null)
        {
            CampaignRecap recap = state.Recap;
            string player = plan.Engagement.PlayerSideId;
            var won = new Dictionary<RecapKind, int>();
            // ((Allied battle AI, package 4: allies marked, the game's credit) In a battle played with an
            // allied side (BattleSides.KillSides), each kill goes first to the side the game credits it to, then is shared by the rounds
            // fired among that side's units alone: an ally's kill among the allies' units, one of his own taskforce's among the units not
            // allied; a kill no one is credited with among all our units, as before; the aircraft lost off a deck or a field below. Without
            // one (`sides` null) every kill is in the one share over all our units, exactly as before.)
            IReadOnlyDictionary<string, bool> sides = creditTo == null ? BattleSides.KillSides(plan) : null;
            var wonBy = new[] { new Dictionary<RecapKind, int>(), new Dictionary<RecapKind, int>(), new Dictionary<RecapKind, int>() };
            foreach (BattleUnit unit in plan.Units.Where(u => u.Kind != BattleUnitKind.Field && !u.Part && destroyed.Contains(u.Tag)))
            {
                RecapKind kind = KindOf(unit);
                if (unit.SideId == player)
                {
                    CampaignRecap.Add(recap.Losses, CampaignRecap.Key(kind, catalog.DisplayName(unit.UnitIni)), 1);
                    continue;
                }
                bool known = sight == null || sight(unit) == Scoring.Sight.Identified || SunkIsKnown(unit);
                CampaignRecap.Add(recap.Kills, CampaignRecap.Key(kind, known ? catalog.DisplayName(unit.UnitIni) : Scoring.UnidentifiedName(unit)), 1);
                Won(won, kind);
                Won(wonBy[ShareOf(sides, unit)], kind);
            }
            // ((Allied battle AI, package 4) The aircraft lost off a deck or a field
            // (no unit of the plan) the same: each loss of the enemy's of a host and type takes, while any are left, one the game credited to
            // the allies, then one to his taskforce (BattlePlan.WingKilledBy: counts, as the losses are counts), else it is no one's. Its share
            // kept in order (wingShares, parkedShares) for its kill line. Without `sides`, or no list, every one no one's as before.)
            var wingLeft = sides == null || plan.WingKilledBy == null ? null : plan.WingKilledBy.ToDictionary(k => k.Key, k => k.Value);
            Dictionary<string, string> fieldTags = wingLeft == null || parkedLost == null ? null : FieldTagsByName(state, plan);
            int WingShare(string hostTag, string ini)
            {
                if (wingLeft == null || hostTag == null || ini == null || !wingLeft.TryGetValue((hostTag, ini), out var left))
                    return NoOnesKill;
                if (left.Allies > 0)
                {
                    wingLeft[(hostTag, ini)] = (left.Allies - 1, left.His);
                    return AlliesKill;
                }
                if (left.His > 0)
                {
                    wingLeft[(hostTag, ini)] = (left.Allies, left.His - 1);
                    return HisKill;
                }
                return NoOnesKill;
            }
            var wingShares = new List<int>();
            var parkedShares = new List<int>();
            if (wingLost != null)
                foreach (var (sideId, host, aircraft) in wingLost)
                {
                    if (sideId == player)
                    {
                        wingShares.Add(NoOnesKill);
                        CampaignRecap.Add(recap.Losses, CampaignRecap.Key(RecapKind.Aircraft, catalog.DisplayName(aircraft)), 1);
                        continue;
                    }
                    List<BattleUnit> theirs = plan.Units.Where(u => u.SideId == sideId && u.Kind != BattleUnitKind.Field).ToList();
                    bool known = sight == null || Scoring.WingIdentified(theirs, catalog, aircraft, sight);
                    CampaignRecap.Add(recap.Kills, CampaignRecap.Key(RecapKind.Aircraft, known ? catalog.DisplayName(aircraft) : Scoring.UnidentifiedAircraft), 1);
                    Won(won, RecapKind.Aircraft);
                    int share = WingShare(host, aircraft);
                    wingShares.Add(share);
                    Won(wonBy[share], RecapKind.Aircraft);
                }
            if (parkedLost != null)
                foreach (var (sideId, aircraft, field) in parkedLost)
                {
                    if (sideId == player)
                    {
                        parkedShares.Add(NoOnesKill);
                        CampaignRecap.Add(recap.Losses, CampaignRecap.Key(RecapKind.Aircraft, catalog.DisplayName(aircraft)), 1);
                        continue;
                    }
                    CampaignRecap.Add(recap.Kills, CampaignRecap.Key(RecapKind.Aircraft, catalog.DisplayName(aircraft)), 1);
                    Won(won, RecapKind.Aircraft);
                    int share = WingShare(fieldTags != null && field != null && fieldTags.TryGetValue(field, out string tag) ? tag : null, aircraft);
                    parkedShares.Add(share);
                    Won(wonBy[share], RecapKind.Aircraft);
                }

            // The weapons our units fired, and who fired what (for the credit): by each unit's honours key (0.25, Batch 10: its own
            // id; by its name before, so a rebuilt namesake shared the sunk ship's kills).
            var shooters = new Dictionary<string, Dictionary<string, int>>();
            var byBoat = new HashSet<(string, string)>();
            // ((Allied battle AI, package 4) With `sides`, the shooters of each share too: the allies' units for theirs, the others for his
            // own taskforce's, all of ours for no one's; and the honours keys of the allies' units, named "(allied)" in the log.)
            var shootersBy = new[] { shooters, new Dictionary<string, Dictionary<string, int>>(), new Dictionary<string, Dictionary<string, int>>() };
            HashSet<string> alliedKeys = sides == null ? null : AlliedKeys(state, catalog, plan);
            var ours = plan.Units.Where(u => u.SideId == player).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            // ((1.0.3, B12; AeonCypher: the ship lent to him got every kill, two by other ships' helicopters' torpedoes) And what each ship's own
            // helicopters fired, as hers (BattlePlan.DeckFired: they have no tag of their own); with `fired` only, a played battle's.)
            if (fired != null)
                foreach (var entry in WithDeck(fired, plan))
                {
                    if (!ours.TryGetValue(entry.Key, out BattleUnit unit))
                        continue;
                    string credit = CreditKeyOf(state, catalog, plan, unit);
                    // ((1.0.1 clean-up) Not the auto-resolve's made-up weapons of units ashore (WeaponExchange.IsLandWeapon: "ground-sam-70"):
                    // no game weapon, no category. The game's catalogue took them as "Other" (counted for nothing, fit for no credit), the
                    // tests' snapshot refused them; left out here, the same in both.)
                    foreach (var shot in entry.Value.Where(s => s.Value > 0 && !WeaponExchange.IsLandWeapon(s.Key)))
                    {
                        if (Counted(catalog.AmmoCategory(shot.Key)))
                            CampaignRecap.Add(recap.Weapons, catalog.AmmoName(shot.Key), shot.Value);
                        if (credit == null)
                            continue;
                        if (!shooters.TryGetValue(credit, out Dictionary<string, int> rounds))
                            shooters[credit] = rounds = new Dictionary<string, int>();
                        rounds[shot.Key] = (rounds.TryGetValue(shot.Key, out int had) ? had : 0) + shot.Value;
                        if (unit.Kind == BattleUnitKind.Submarine)
                            byBoat.Add((credit, shot.Key));
                        if (sides != null)
                        {
                            Dictionary<string, Dictionary<string, int>> side = shootersBy[unit.Allied ? AlliesKill : HisKill];
                            if (!side.TryGetValue(credit, out Dictionary<string, int> theirs))
                                side[credit] = theirs = new Dictionary<string, int>();
                            theirs[shot.Key] = (theirs.TryGetValue(shot.Key, out int before) ? before : 0) + shot.Value;
                        }
                    }
                }

            Dictionary<RecapKind, Dictionary<string, int>> credits;
            Dictionary<RecapKind, Dictionary<string, int>>[] creditsBy = null;
            if (creditTo != null)
                credits = won.Where(w => w.Value > 0).ToDictionary(w => w.Key, w => new Dictionary<string, int> { [creditTo] = w.Value });
            else if (sides == null)
                credits = CreditByKind(catalog, won, shooters, byBoat);
            else
            {
                // ((Allied battle AI, package 4) Each share by its own shooters, then all three together for the honours and the recap.)
                creditsBy = Enumerable.Range(0, 3).Select(s => CreditByKind(catalog, wonBy[s], shootersBy[s], byBoat)).ToArray();
                credits = new Dictionary<RecapKind, Dictionary<string, int>>();
                foreach (var (kind, of) in creditsBy.SelectMany(c => c))
                {
                    if (!credits.TryGetValue(kind, out Dictionary<string, int> all))
                        credits[kind] = all = new Dictionary<string, int>();
                    foreach (var share in of)
                        CampaignRecap.Add(all, share.Key, share.Value);
                }
            }
            recap.Counted++;
            // (Batch 10) A failure of the log's is logged, never in the way of what follows the count (the
            // Admiralty's bookkeeping, Battles.Fought; the sightings).
            try
            {
                CampaignLogs.Result(state, catalog, plan, destroyed, wingLost, parkedLost, sight, fired, credits, creditTo, happened, place, fuelOut,
                                    creditsBy == null ? null : (Func<BattleUnit, IReadOnlyDictionary<RecapKind, Dictionary<string, int>>>)(u => creditsBy[ShareOf(sides, u)]),
                                    // ("(allied)" by the share: every key of the allies' share (its shooters are theirs alone, a
                                    // squadron with a flight on each side too), none of his, the allies' own keys in the share of no one's.)
                                    creditsBy == null ? null : (Func<IReadOnlyDictionary<RecapKind, Dictionary<string, int>>, string, bool>)((share, key) =>
                                        ReferenceEquals(share, creditsBy[AlliesKill]) || !ReferenceEquals(share, creditsBy[HisKill]) && alliedKeys.Contains(key)),
                                    creditsBy == null ? null : wingShares.Select(s => (IReadOnlyDictionary<RecapKind, Dictionary<string, int>>)creditsBy[s]).ToList(),
                                    creditsBy == null ? null : parkedShares.Select(s => (IReadOnlyDictionary<RecapKind, Dictionary<string, int>>)creditsBy[s]).ToList());
            }
            catch (Exception e)
            {
                CampaignLogs.Failed?.Invoke($"The campaign's log could not take the result of {happened ?? "a battle"}: {e}");
            }
            // (Rework D1) And each side's war will (new rules), its losses in it as the recap counts them, both sides (Sim/WarWill.Losses).
            WarWill.Losses(state, catalog, plan, destroyed, wingLost, parkedLost, sight, happened, place);
        }

        // The weapons a flight's raiders let go over a base (an air strike): counted by name for our side, and (0.25, Batch 10) in the
        // honours of its squadron or carrier's air wing (`honours`, null for none).
        public static void CountWeapons(CampaignState state, IUnitCatalog catalog, string sideId, string ammo, int n, UnitHonours honours = null)
        {
            if (!state.IsPlayerSide(sideId) || n <= 0 || !Counted(catalog.AmmoCategory(ammo)))
                return;
            CampaignRecap.Add(state.Recap.Weapons, catalog.AmmoName(ammo), n);
            if (honours != null)
            {
                CampaignRecap.Add(honours.Weapons, catalog.AmmoName(ammo), n);
                state.Log.Version++;
            }
        }

        // Who a unit's kills are credited to: (0.25, Batch 10) its honours key, by its own id (CampaignLogs.Of: a ship's hull, an
        // aircraft's squadron, else its carrier's air wing); null for none (a defence ashore, an aircraft of neither).
        // (A failure of the log's: logged, no credit, the count goes on.)
        public static string CreditKeyOf(CampaignState state, IUnitCatalog catalog, BattlePlan plan, BattleUnit unit)
        {
            try
            {
                return CampaignLogs.Of(state, catalog, plan, unit)?.Key;
            }
            catch (Exception e)
            {
                CampaignLogs.Failed?.Invoke($"The campaign's log could not find the record of {unit.Tag} ({unit.UnitIni}): {e}");
                return null;
            }
        }

        // How well a weapon fits a kind of target: 1 made for it (its primary target type), 2 able to be fired at it, 3 a gun that
        // can, 0 not. A ship's SAMs with a secondary anti-ship mode come after the anti-ship missiles.
        private static int Fit(IUnitCatalog catalog, string ammo, RecapKind kind, bool byBoat)
        {
            AmmoCategory category = catalog.AmmoCategory(ammo);
            if (category == AmmoCategory.Countermeasure || category == AmmoCategory.Sonobuoy || category == AmmoCategory.Other)
                return 0;
            WeaponSpec spec = catalog.Weapon(ammo);
            string primary = kind == RecapKind.Aircraft ? "AAW" : kind == RecapKind.Submarine ? "ASW" : "ASuW";
            bool able;
            if (spec == null)
                able = kind == RecapKind.Submarine ? category == AmmoCategory.Torpedo || category == AmmoCategory.AntiSubmarine || category == AmmoCategory.Bomb
                    : kind == RecapKind.Aircraft ? category == AmmoCategory.Missile || category == AmmoCategory.Gun
                    : category != AmmoCategory.Torpedo && category != AmmoCategory.AntiSubmarine;
            else
                able = kind == RecapKind.Aircraft ? spec.Aaw : kind == RecapKind.Submarine ? spec.Asw : kind == RecapKind.Land ? spec.Land : spec.Asuw;
            if (!able)
                return 0;
            if (category == AmmoCategory.Gun)
                return 3;
            // ((A Sturgeon's four kills, in a battle started by a P-3, went to the P-3) A submarine's torpedo counts as made for a ship: the game's
            // files put ASW first on a Mk 48 or Mk 37, and one Harpoon from the P-3 then took every ship the boat sank. A submarine's only, as her
            // rating counts them (Ratings: `w.PrimaryAsuw || sub`): the Mk 46 Mod 5 of an escort or an SH-3 has the same flags and is fired at submarines.)
            return spec == null || spec.Primary == primary || byBoat && kind == RecapKind.Ship && category == AmmoCategory.Torpedo ? 1 : 2;
        }

        // Our kills of each kind shared among the units that fired for it: the best fit of weapon any of them fired against that kind, in
        // proportion to the rounds fired of that fit (whole kills, the largest remainders first; ties by name).
        // (`byBoat`: which shooter's rounds of which weapon a submarine fired: Fit.)
        public static Dictionary<string, int> Credit(IUnitCatalog catalog, IReadOnlyDictionary<RecapKind, int> kills, IReadOnlyDictionary<string, Dictionary<string, int>> shooters,
                                                     ISet<(string Shooter, string Ammo)> byBoat = null)
        {
            var credits = new Dictionary<string, int>();
            foreach (var share in CreditByKind(catalog, kills, shooters, byBoat).Values.SelectMany(s => s))
                CampaignRecap.Add(credits, share.Key, share.Value);
            return credits;
        }

        // (0.25, Batch 10) The same, kind by kind: the kill log says who got the kills of each kind of an event (CampaignLogs.Result).
        public static Dictionary<RecapKind, Dictionary<string, int>> CreditByKind(IUnitCatalog catalog, IReadOnlyDictionary<RecapKind, int> kills,
                                                                                  IReadOnlyDictionary<string, Dictionary<string, int>> shooters,
                                                                                  ISet<(string Shooter, string Ammo)> byBoat = null)
        {
            var credits = new Dictionary<RecapKind, Dictionary<string, int>>();
            foreach (var kill in kills.Where(k => k.Value > 0))
            {
                var fits = shooters.ToDictionary(s => s.Key, s => s.Value.Select(r => (Fit: Fit(catalog, r.Key, kill.Key, byBoat?.Contains((s.Key, r.Key)) == true), Rounds: r.Value)).Where(r => r.Fit > 0).ToList());
                int best = fits.SelectMany(f => f.Value).Select(f => f.Fit).DefaultIfEmpty(0).Min();
                if (best == 0)
                    continue;
                var weights = fits.ToDictionary(f => f.Key, f => (double)f.Value.Where(w => w.Fit == best).Sum(w => w.Rounds)).Where(w => w.Value > 0)
                    .ToDictionary(w => w.Key, w => w.Value);
                var of = new Dictionary<string, int>();
                foreach (var share in Share(kill.Value, weights))
                    CampaignRecap.Add(of, share.Key, share.Value);
                credits[kill.Key] = of;
            }
            return credits;
        }

        // ((1.0.3, B12) The rounds each unit fired (`fired`, by tag) and then what each ship's own helicopters fired (BattlePlan.DeckFired, by her
        // tag), as hers. (A helicopter armed from the ship's own magazine would read as the ship firing too, and its release
        // again on the helicopter) Of each weapon, only the helicopters' rounds beyond those the ship herself is read to have fired count, so a
        // round is never credited twice; the game's flight decks arm from their own deck magazine (FlightDeck._currentAmmo), which Count
        // doesn't read, so in the usual case nothing is taken off.)
        internal static IEnumerable<KeyValuePair<string, Dictionary<string, int>>> WithDeck(IReadOnlyDictionary<string, Dictionary<string, int>> fired, BattlePlan plan)
        {
            foreach (var entry in fired)
                yield return entry;
            if (plan?.DeckFired == null)
                yield break;
            foreach (var deck in plan.DeckFired)
            {
                fired.TryGetValue(deck.Key, out Dictionary<string, int> own);
                var beyond = deck.Value.Select(r => (r.Key, Rounds: r.Value - (own != null && own.TryGetValue(r.Key, out int n) ? n : 0)))
                    .Where(r => r.Rounds > 0).ToDictionary(r => r.Key, r => r.Rounds);
                if (beyond.Count > 0)
                    yield return new KeyValuePair<string, Dictionary<string, int>>(deck.Key, beyond);
            }
        }

        // `n` shared out by `weights` in whole numbers: each its floor, the rest to the largest remainders.
        public static Dictionary<string, int> Share(int n, IReadOnlyDictionary<string, double> weights)
        {
            double total = weights.Values.Sum();
            var parts = weights.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => (w.Key, Exact: total <= 0 ? 0 : n * w.Value / total)).ToList();
            var shares = parts.ToDictionary(p => p.Key, p => (int)Math.Floor(p.Exact));
            int left = n - shares.Values.Sum();
            foreach (var part in parts.OrderByDescending(p => p.Exact - Math.Floor(p.Exact)).Take(Math.Max(0, left)))
                shares[part.Key]++;
            return shares;
        }

        // ---- What the panel shows ----

        // The recap as text, for the Victory panel and the end of the war (Sim/WarEndPage).
        internal sealed class Lines
        {
            public string KilledTitle, Killed, LostTitle, Lost, WeaponsTitle, Weapons, TopTitle, Top, Note;
        }

        private static readonly (RecapKind Kind, string Label)[] Kinds =
        {
            (RecapKind.Ship, "Ships"), (RecapKind.Submarine, "Submarines"), (RecapKind.Aircraft, "Aircraft"), (RecapKind.Land, "Defences ashore"),
        };

        public const string None = "None yet.";

        public static Lines Text(CampaignState state)
        {
            CampaignRecap recap = state.Recap ?? new CampaignRecap();
            int killed = Kinds.Sum(k => recap.KillsOf(k.Kind)), lost = Kinds.Sum(k => recap.LossesOf(k.Kind)), weapons = recap.Weapons.Values.Sum();
            // ((Allied battle AI, package 4: Career only) In Career, where battles are played beside
            // allies, the game's own credit by side first; in any other mode the note word for word as before this package.)
            string note = Career.On(state)
                ? "A kill is shared among our units that fired weapons able to hit that kind of target, by the rounds fired. In a battle played beside "
                  + "allies the game's own credit comes first: a kill it gives the allies is shared among their units, one it gives yours among yours. "
                : "The game does not say who sank what: a kill is shared among our units that fired weapons able to hit that kind of target, "
                  + "by the rounds fired. ";
            note += "Weapons are counted for all our units in an auto-resolved battle, and in a battle played for "
                    + "those still afloat or flying when it ended; not for guns, countermeasures or a carrier's air wing in a battle left to "
                    + "auto-resolve.";
            if (state.War.Battles + state.War.Strikes > recap.Counted)
                note += " Battles before this recap was added (version 0.24.1) are not counted.";
            return new Lines
            {
                KilledTitle = $"Enemy destroyed: {killed}",
                Killed = ByKind(recap.Kills),
                LostTitle = $"Our losses: {lost}",
                Lost = ByKind(recap.Losses),
                WeaponsTitle = $"Weapons used: {weapons}",
                Weapons = Top(recap.Weapons.Select(w => (w.Key, w.Value)), WeaponEntries, (name, n) => $"{n} × {name}", "\n"),
                TopTitle = "Top units",
                // (0.25, Batch 10) Each unit by its own record (CampaignLogs.Label: "Knox FF-1052 (sunk 12 May)"), a ship rebuilt under her
                // name a line of her own; an older save's kills credited by name before then (CampaignRecap.Credits) as they were.
                Top = Top(UnitKills(state, recap), TopUnits,
                          (name, n) => $"{name}: {n} kill{(n == 1 ? "" : "s")}", "\n"),
                Note = note,
            };
        }

        // Our units by their kills: each by its own record, an older save's credited by name as they were.
        private static IEnumerable<(string Name, int Count)> UnitKills(CampaignState state, CampaignRecap recap) =>
            (state.Log?.Honours.Values ?? Enumerable.Empty<UnitHonours>()).Where(h => h.Kills > 0).Select(h => (CampaignLogs.Label(h), h.Kills))
                .Concat(recap.Credits.Select(c => (c.Key.Substring(Math.Min(2, c.Key.Length)), c.Value)));

        // ((Rework Q4.4) The unit with the most kills (ties by name), as "Top units" lists it first; null without any.)
        public static (string Name, int Kills)? TopUnit(CampaignState state)
        {
            foreach (var unit in UnitKills(state, state.Recap ?? new CampaignRecap()).Where(c => c.Count > 0).OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal))
                return unit;
            return null;
        }

        // ((Rework Q4.4) The campaign log's entries in the recap's words: every loss, in battle or not (CampaignLogs.ShipLost, AircraftLost,
        // SquadronLost), as the end-of-war paper counts them.)
        public static string ByKind(IEnumerable<LogEntry> entries)
        {
            var counts = new Dictionary<string, int>();
            foreach (LogEntry entry in entries)
                CampaignRecap.Add(counts, CampaignRecap.Key(entry.Kind, string.IsNullOrEmpty(entry.Class) ? entry.Name : entry.Class), entry.Count);
            return ByKind(counts);
        }

        // "Ships 14: 3 × Kresta II, 2 × Krivak I, + 4 more", a line a kind with any.
        private static string ByKind(Dictionary<string, int> counts)
        {
            var lines = new List<string>();
            foreach (var (kind, label) in Kinds)
            {
                var of = counts.Where(c => CampaignRecap.Split(c.Key).Kind == kind).Select(c => (CampaignRecap.Split(c.Key).Name, c.Value)).ToList();
                if (of.Count == 0)
                    continue;
                lines.Add($"{label} {of.Sum(c => c.Value)}: " + Top(of, ClassEntries, (name, n) => $"{n} × {name}", ", "));
            }
            return lines.Count == 0 ? None : string.Join("\n", lines);
        }

        // The `max` biggest counts (ties by name) as `show` writes them, joined, then "+ N more" for the rest.
        private static string Top(IEnumerable<(string Name, int Count)> counts, int max, Func<string, int, string> show, string separator)
        {
            List<(string Name, int Count)> sorted = counts.Where(c => c.Count > 0).OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
            if (sorted.Count == 0)
                return None;
            var parts = sorted.Take(max).Select(c => show(c.Name, c.Count)).ToList();
            if (sorted.Count > max)
                parts.Add($"+ {sorted.Count - max} more");
            return string.Join(separator, parts);
        }
    }
}
