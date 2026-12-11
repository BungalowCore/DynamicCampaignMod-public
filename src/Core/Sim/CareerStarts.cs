using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1c) Career's starts, pure: the starts campaign.json offers
    // a nation ("careerStarts": a start is offered only to its nation), the nation's start catalogue (its own catalogue classes and
    // the stand-in hulls its forces sail: the stand-ins are the nation catalogue), what the player may pick for a start (a task
    // force of ships and submarines, as many as the budget buys; a submarine start of 1 boat on the blue side and 1-3 on the red,
    // ((1.0.1 package 7: one boat, like blue) one boat on every side); an air start squadrons of the nation's aircraft types, composed like a task force), priced as the shipyard prices (Shipyards.CostOf; aircraft at half price)
    // within the campaign's one budget (but a submarine start, which is free: Free), the first task force free of catalogue tiers and class limits, and the
    // start taken (Apply): the new task force added on top of the side's forces at its sea area, or the airfield holding exactly the
    // squadrons composed, and the player's post set there (Career.SetPlayerNode).
    internal static class CareerStarts
    {
        // (A start's squadron: as many aircraft as the shipyard delivers in one order (Shipyards.AircraftPerOrder, 4), at half their
        // shipyard price (the player wouldn't have many otherwise), bombers at full price (IsBomber).)
        public static int SquadronSize => Shipyards.AircraftPerOrder;
        public const double AircraftPriceShare = 0.5;
        // (How far a start's point may move to open water when the heightmap finds it on land or in shallows: the data is checked by the
        // tests, so this is only a guard.)
        // ((Campaign editor 1.1, P2c part 2) Internal, not private: the editor's host serves it, EditorVocab "careerStartSnap".)
        internal const double SnapNm = 60;

        // One class the player may pick: its unit and price (points: a ship's, or for an aircraft type a whole squadron's, SquadronSize aircraft
        // at AircraftPriceShare of their price, a bomber's at full price), whether a submarine, and whether a hull of another navy standing in for one of the nation's (its
        // ships fly the nation's flag all the same: Hull.Nation). Shared by the cache: not to be changed.
        public sealed class StartClass
        {
            public string Unit;
            public int Price;
            // ((Custom weapons, CS-rules R8) A ship's price empty (Shipyards.EmptyCostOf); Price is hers with her standard weapons. A class without
            // pools: the same.)
            public int EmptyPrice;
            // ((Custom weapons, Career fit choice) A ship's entry's price (Shipyards.CostOf: the game's price of her fit of the
            // year), from which her other fits are priced (ShipPriceOf, EmptyPriceOf), and the entry's tier (an undated special fit's rank, FitLock).)
            public int Cost, Tier;
            public bool Submarine, StandIn;
        }

        // ((Custom weapons, CS-rules R8) A ship picked for a start and her fit (null: her standard weapons).)
        // ((Custom weapons, Career fit choice) And the named fit she is bought in (null, or her class's DefaultLoadout: her fit
        // of the year, as every pick before it): Fit is of its pools; she sails, rearms and refits in it as a ship ordered in it at the Shipyard.)
        // ((The pick is honoured and shown in the row) And the hull the
        // builder's arrows showed when she was added (a name of HullChoices; null: none picked, the next free name as before): she sails as that hull,
        // its name and variant, when it is free (Sail, Shipyards.NameHullAs). Null in a pick made before (a Career start is made once).)
        public sealed class PickedShip
        {
            public string Unit;
            public ShipFit Fit;
            public string Loadout;
            public string Hull;
        }

        // (The hulls the builder's arrows step through for `unit` under `nation`'s flag, as the start can give them: the
        // campaign's list for the class (hull_names.json, HullNames.ListFor) when it has one, else the game's named hulls in service that year
        // (ShipSpec.Hulls). What is shown is what can be given.
        public static List<string> HullChoices(CampaignDefinition definition, IUnitCatalog catalog, string nation, string unit)
        {
            if (unit == null)
                return new List<string>();
            if (HullNames.ListFor(definition, unit, nation) is List<string> ours && ours.Count > 0)
                return ours.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
            return (catalog.Ship(unit)?.Hulls ?? new List<(string Variant, string Name, string Short)>())
                .Where(h => h.Variant != null && !string.IsNullOrWhiteSpace(h.Name)).Select(h => h.Name.Trim()).ToList();
        }

        // ((Custom weapons, Career fit choice) A pick's named fit as the hull keeps it, as Shipyards.Order does: null for her fit of the year (or none
        // given), else the loadout of her class named.)
        public static string OwnLoadout(ShipSpec spec, string loadout) =>
            spec == null || string.IsNullOrEmpty(loadout) || loadout == spec.DefaultLoadout ? null : loadout;

        // What the player picks: ship classes (repeated for more than one of a class, the first his flagship), or for an air start aircraft
        // types, one new squadron each (a type twice: two squadrons of it).
        public sealed class Pick
        {
            public List<string> Units = new List<string>();
            public List<string> Squadrons = new List<string>();
            // ((Custom weapons, CS-rules R8: each fit kept with its ship) The ships picked with their fits (Add to task force: Fit null,
            // standard; Add empty: Fits.Empty, then edited), of her fit's pools (PickedShip.Loadout), the first his flagship. When it has any, it is the pick
            // and Units must be empty; else Units is (every ship standard: callers that pick no fit, a save from before custom weapons).
            public List<PickedShip> Ships = new List<PickedShip>();

            // The ships as picked, each with her fit (null: standard).
            public List<PickedShip> Picked() =>
                Ships != null && Ships.Count > 0 ? Ships : (Units ?? new List<string>()).Select(u => new PickedShip { Unit = u }).ToList();
            // ((Rework M1g-1: the game's task force builder's name box and Random) The name the player gave his group (a sea start);
            // null or blank, or one his side already sails under: the navy names it (GroupName).
            public string Name;
        }

        // ((Rework M1g-1) The longest group name taken from the name box.)
        public const int NameMost = 32;

        // ((Rework M1g-1: the name box's Random) A name in `nation`'s style for a group of submarines (`boats`) or of ships: one of the
        // nation's group templates on its side of that kind (campaign.json "groupTemplates": "DESRON {n}", "{nth} Frigate Squadron", "SUBRON
        // {n}"; a template named after its leader not drawn), numbered 1 to 20 by `draw`; a navy with none "Task Group <n>". Which template and
        // which number both from `draw`, so the same draw gives the same name. Whether it is free is seen at the start (Sail).
        public static string SuggestedName(CampaignDefinition definition, string nation, bool boats, int draw)
        {
            SideDefinition side = SideOf(definition, nation);
            List<GroupTemplateDefinition> own = (definition?.groupTemplates ?? new List<GroupTemplateDefinition>())
                .Where(t => side != null && t.side == side.id && t.nations != null && t.nations.Contains(nation) && (t.kind == "submarine") == boats
                            && !string.IsNullOrWhiteSpace(t.name) && !t.name.Contains("{leader}")
                            // ((1.0.1: a group of only Pegasus had been named Carrier Group) Never a carrier,
                            // battleship or landing group's name: a start has none of those ships.)
                            && t.kind is not ("capital" or "landing" or "amphibious"))
                .GroupBy(t => t.name).Select(g => g.First()).ToList();
            int d = Math.Abs(draw % 100000);
            // ((M1g-1) Never a name a group of his side starts the campaign under: the next number free.)
            HashSet<string> taken = TakenNames(definition, side?.id);
            string pattern = own.Count == 0 ? "Task Group {n}" : own[(d / 20) % own.Count].name;
            for (int i = 0; i < 60; i++)
            {
                string name = AI.GroupTemplates.Numbered(pattern, 1 + (d % 20 + i) % 60);
                if (!taken.Contains(name))
                    return name;
            }
            return AI.GroupTemplates.Numbered(pattern, 61 + d % 20);
        }

        // ((M1g-1) The names the side's groups start the campaign under (campaign.json forces), case-insensitive: a name
        // box's text one of them is said taken, and the start leaves the naming to the navy (Sail).
        public static HashSet<string> TakenNames(CampaignDefinition definition, string sideId) =>
            new HashSet<string>((definition?.forces ?? new List<ForceDefinition>()).Where(f => f.side == sideId && !string.IsNullOrWhiteSpace(f.name)).Select(f => f.name.Trim()),
                                StringComparer.OrdinalIgnoreCase);

        // The name box's text as a group's name: trimmed, its inner spaces single, at most NameMost characters; null when blank.
        public static string CleanGroupName(string name)
        {
            string clean = System.Text.RegularExpressions.Regex.Replace((name ?? "").Trim(), @"\s+", " ");
            if (clean.Length > NameMost)
                clean = clean.Substring(0, NameMost).TrimEnd();
            return clean.Length == 0 ? null : clean;
        }

        // --- The starts and the catalogue -------------------------------------------------------------------------------------

        // The starts of the campaign offered to `nation` (only its nation's), in campaign.json's order; every start without one.
        public static List<CareerStartDefinition> For(CampaignDefinition definition, string nation = null) =>
            (definition?.careerStarts?.starts ?? new List<CareerStartDefinition>()).Where(s => nation == null || s.nations.Contains(nation)).ToList();

        // The nations of the playable sides that have a start, in the sides' order (the setup screen's nation choice).
        public static List<string> Nations(CampaignDefinition definition) =>
            definition.PlayableSides().SelectMany(s => s.nations).Where(n => For(definition, n).Count > 0).Distinct().ToList();

        // The playable side `nation` belongs to, or null.
        public static SideDefinition SideOf(CampaignDefinition definition, string nation) =>
            definition.PlayableSides().FirstOrDefault(s => s.nations.Contains(nation));

        public static int Budget(CampaignDefinition definition) => definition?.careerStarts?.budget ?? 0;

        // ((Rather than a bigger budget, since the player can only have one sub, as in Cold Waters: he chooses
        // without points and then starts with 0 points in the campaign) A submarine start is free: no budget on its boats nor on
        // their weapons (Refused counts no cost; every other rule stands: his nation's submarines, 1 to SubsMost of them, fits she can carry
        // and that his rank opens, rounds aboard), and the career then begins with no points (Apply). A task force and an air start keep the
        // campaign's budget.
        public static bool Free(CareerStartDefinition start) => start?.kind == CareerStartKind.Sub;

        // The most submarines of a submarine start: campaign.json's ("subsMost": 1 on the blue side, 3 on the red). ((1.0.1 package 7:
        // one boat, like blue; a free start of 1-3 boats of any class gave red three Oscars) One boat, every side,
        // every campaign: the campaigns' "subsMost" set to 1 and never read above it.)
        public static int SubsMost(CampaignDefinition definition) => Math.Min(SubsAtMost, definition?.careerStarts?.subsMost ?? 1);

        public const int SubsAtMost = 1;

        // A class's flag in the game: its Default variant's nation.
        private static string ClassNation(IUnitCatalog catalog, string unit) =>
            catalog.Ship(unit)?.Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault();

        // ((M1d's live counter asks often) The catalogues made once per campaign, unit catalogue and nation.)
        private static readonly ConditionalWeakTable<CampaignDefinition, Dictionary<(IUnitCatalog, string, string), List<StartClass>>> Cache =
            new ConditionalWeakTable<CampaignDefinition, Dictionary<(IUnitCatalog, string, string), List<StartClass>>>();

        private static List<StartClass> Cached(CampaignDefinition definition, IUnitCatalog catalog, string what, string nation, Func<List<StartClass>> make)
        {
            var made = Cache.GetOrCreateValue(definition);
            lock (made)
            {
                if (!made.TryGetValue((catalog, what, nation), out List<StartClass> list))
                    made[(catalog, what, nation)] = list = make();
                return list;
            }
        }


        // The ships `nation` may pick for its first task force or submarine start: its catalogue's ship classes (any tier) and the
        // hulls of other classes its side's starting forces sail under its flag (campaign.json force "nation": Hold the Gap's UK on
        // Galveston and Alvand hulls, beside its own classes since game 0.9), cheapest first. Not landing ships (they come with troops), replenishment ships nor merchants: a start
        // is a fighting group.
        public static List<StartClass> Catalogue(CampaignDefinition definition, IUnitCatalog catalog, string nation) =>
            Cached(definition, catalog, "ships", nation, () =>
            {
                SideDefinition side = SideOf(definition, nation);
                if (side == null)
                    return new List<StartClass>();
                var units = new List<(string Unit, bool StandIn)>();
                units.AddRange(definition.catalogue.Where(e => e.side == side.id && e.nation == nation && !e.aircraft && !e.ground).Select(e => (e.unit, false)));
                foreach (ForceDefinition force in definition.forces.Where(f => f.type == ForceType.Surface && f.side == side.id && f.nation == nation))
                    foreach (string spec in force.units)
                    {
                        string unit = ForceDefinition.ParseUnit(spec).Unit;
                        if (ClassNation(catalog, unit) != nation)
                            units.Add((unit, true));
                    }
                return units.GroupBy(u => u.Unit).Select(g => g.First())
                    // ((Rework G6: the first task force at Captain excludes carriers, amphibious ships, resupply ships and battleships) Amphibious
                    // and resupply as before; no carriers or battleships either.)
                    .Where(u => !(definition.ground.lift.TryGetValue(u.Unit, out int lift) && lift > 0) && !definition.replenishment.ContainsKey(u.Unit) && !catalog.Ship(u.Unit).Merchant
                                && UnitCategories.OfShip(catalog.Ship(u.Unit).TypeAbbr) is not ("Carriers" or "Battleships" or "Amphibious")
                                // ((1.0.1: SSBNs stay in the shop, not the Career start) No ballistic missile submarine at the start.)
                                && !(catalog.Ship(u.Unit).TypeAbbr ?? "").Trim().StartsWith("SSB", StringComparison.OrdinalIgnoreCase))
                    .Select(u => new StartClass { Unit = u.Unit, Price = ShipPriceOf(definition, catalog, side.id, nation, u.Unit), EmptyPrice = EmptyPriceOf(definition, catalog, side.id, nation, u.Unit),
                                                  Cost = PriceOf(definition, catalog, side.id, nation, u.Unit, false), Tier = EntryFor(definition, side.id, nation, u.Unit, false).tier,
                                                  Submarine = catalog.IsSubmarine(u.Unit), StandIn = u.StandIn })
                    .OrderBy(c => c.Price).ThenBy(c => c.Unit, StringComparer.Ordinal).ToList();
            });

        // The aircraft types `nation` flies: its catalogue's (all of them, any tier); a nation the catalogue gives none, those its
        // side's starting squadrons fly under its flag (Hold the Gap's allies: Turkey's F-5As at Çiğli), each priced as a start's squadron, cheapest first; not transports (the airlift's, Sim/Airlift).
        public static List<StartClass> AircraftCatalogue(CampaignDefinition definition, IUnitCatalog catalog, string nation) =>
            Cached(definition, catalog, "aircraft", nation, () =>
            {
                SideDefinition side = SideOf(definition, nation);
                if (side == null)
                    return new List<StartClass>();
                string CatalogueNation(string unit) => definition.catalogue.FirstOrDefault(e => e.side == side.id && e.aircraft && e.unit == unit)?.nation;
                var units = definition.catalogue.Where(e => e.side == side.id && e.nation == nation && e.aircraft).Select(e => e.unit).ToList();
                if (units.Count > 0)
                    return Squadrons(definition, catalog, side.id, nation, units);
                foreach (ForceDefinition force in definition.forces.Where(f => f.type == ForceType.Air && f.side == side.id && !f.airlift))
                    foreach (string spec in force.units)
                    {
                        string unit = ForceDefinition.ParseUnit(spec).Unit;
                        if ((force.nation ?? CatalogueNation(unit) ?? definition.Base(force.@base)?.nation) == nation)
                            units.Add(unit);
                    }
                return Squadrons(definition, catalog, side.id, nation, units);
            });

        private static List<StartClass> Squadrons(CampaignDefinition definition, IUnitCatalog catalog, string sideId, string nation, IEnumerable<string> units) =>
            units.Distinct().Where(u => !Airlift.IsTransport(definition, u))
                .Select(u => new StartClass { Unit = u, Price = (int)Math.Round(PriceOf(definition, catalog, sideId, nation, u, true) * SquadronSize * (IsBomber(catalog, u) ? 1 : AircraftPriceShare)) })
                .OrderBy(c => c.Price).ThenBy(c => c.Unit, StringComparer.Ordinal).ToList();

        // ((Bombers keep full price) A bomber by the game's own [AI] Role, "HeavyBomber" (the B-52, Tu-16, Tu-22M, H-6): not the
        // attack types the game also calls "Bomber" (the A-6, Su-24, F-4E), which stay at half price.)
        public static bool IsBomber(IUnitCatalog catalog, string unit) =>
            catalog.Aircraft(unit)?.Roles.Any(r => string.Equals(r, "HeavyBomber", StringComparison.OrdinalIgnoreCase)) == true;

        // A unit's price as the shipyard has it (Shipyards.CostOf): its side's catalogue entry's, else the game's frozen price (campaign.json
        // "values", read into the unit catalogue) for a stand-in hull the catalogue doesn't list.
        private static int PriceOf(CampaignDefinition definition, IUnitCatalog catalog, string sideId, string nation, string unit, bool aircraft) =>
            Shipyards.CostOf(catalog, EntryFor(definition, sideId, nation, unit, aircraft));

        private static CatalogueEntry EntryFor(CampaignDefinition definition, string sideId, string nation, string unit, bool aircraft) =>
            definition.catalogue.FirstOrDefault(e => e.side == sideId && e.unit == unit && e.aircraft == aircraft && !e.ground)
            ?? new CatalogueEntry { unit = unit, side = sideId, nation = nation, aircraft = aircraft };

        // ((Custom weapons, CS-rules R8: "buy empty") A ship's empty price, as the Shipyard's (Shipyards.EmptyCostOf).)
        private static int EmptyPriceOf(CampaignDefinition definition, IUnitCatalog catalog, string sideId, string nation, string unit) =>
            Shipyards.EmptyCostOf(catalog, EntryFor(definition, sideId, nation, unit, false));

        // ((Prices as the game's, P7) A ship class's price with her standard weapons, as the Shipyard charges it (Shipyards.ShipCostOf):
        // her empty price plus her standard fit's value. Today's price, but for an entry priced under its weapons, where the empty price stops at 1
        // point: charged today's price there, the first refit to empty paid back more than she cost.)
        private static int ShipPriceOf(CampaignDefinition definition, IUnitCatalog catalog, string sideId, string nation, string unit) =>
            Shipyards.ShipCostOf(catalog, EntryFor(definition, sideId, nation, unit, false), null);

        // ((CS-rules R8) A picked ship's price: her empty price plus her fit's value in her class's default loadout (null: standard, her Price).)
        // ((Custom weapons, Career fit choice) In another named `loadout` of her class: the Shipyard's price of that fit (P1
        // as ruled: her entry's price plus the game's difference, Shipyards.ShipCostIn), her empty price there plus her fit's value; a 1985 Perry in
        // Default 172 (102 + 70) where her fit of the year, Late, is 208. Null or her fit of the year: as before.)
        public static int ShipPriceOf(IUnitCatalog catalog, StartClass c, ShipFit fit, string loadout = null)
        {
            ShipSpec spec = catalog.Ship(c.Unit);
            if (OtherFit(spec, loadout))
                return Shipyards.ShipCostIn(spec, loadout, fit, c.Cost);
            return fit == null || !Fits.HasPools(spec, spec.DefaultLoadout) ? c.Price : c.EmptyPrice + Fits.Value(spec, spec.DefaultLoadout, fit);
        }

        // ((Custom weapons, Career fit choice) Her empty price in `loadout` (null or her fit of the year: EmptyPrice; a fit without pools its price).)
        public static int EmptyPriceOf(IUnitCatalog catalog, StartClass c, string loadout)
        {
            ShipSpec spec = catalog.Ship(c.Unit);
            return OtherFit(spec, loadout) ? Shipyards.EmptyCostIn(spec, loadout, c.Cost) : c.EmptyPrice;
        }

        // A named loadout of her class other than her fit of the year.
        private static bool OtherFit(ShipSpec spec, string loadout) =>
            OwnLoadout(spec, loadout) is string own && spec.Loadouts.Any(l => l.Name == own);

        // ((Custom weapons, Career fit choice: which fits are open follows the Shipyard's rule) Why a start's ship can't be bought
        // in `loadout`, as the Fit row writes it greyed, or null: open. Her fit of the year and a fit dated in or before the campaign's year always (the
        // first task force ignores her class's tier); one dated after it "from 1986" (no rank opens it at the start); an undated special fit
        // (not Default nor Early) the Shipyard's one rank above her class's tier (Shipyards.LoadoutTierOf), "at Captain" while `rank` (the rank he
        // starts at) is below it; a fit not of her class "not a fit of her class".
        public static string FitLock(CampaignDefinition definition, IUnitCatalog catalog, StartClass c, string sideId, string loadout, int rank)
        {
            ShipSpec spec = catalog.Ship(c.Unit);
            if (OwnLoadout(spec, loadout) == null)
                return null;
            ShipLoadout l = spec.Loadouts.FirstOrDefault(x => x.Name == loadout);
            if (l == null)
                return "not a fit of her class";
            int year = definition.start.Year;
            if (l.Year > year)
                return $"from {l.Year}";
            List<RankDefinition> ranks = Shipyards.RanksOf(definition, sideId);
            int tier = Shipyards.LoadoutTierOf(spec, loadout, year, c.Tier, ranks.Count);
            return tier > c.Tier && tier > rank ? $"at {ranks[tier].name}" : null;
        }

        // ((Custom weapons, Career fit choice) The rank a Career starts at (PlayerCommander: Career's floor 0), the one FitLock's rule is read against
        // before his campaign has one.)
        public const int StartRank = 0;

        // (The player chooses his squadrons like a task force, and that is what he has at the field) The aircraft types an
        // air start offers: every type of the nation's (AircraftCatalogue: no tier, no restriction by field); only a nation with no aircraft type
        // of its own in the campaign gets the types the side's squadrons at the field fly (until there is RN/RAF content: the UK at Mildenhall,
        // the USAF's F-4D).
        public static List<StartClass> AirTypes(CampaignDefinition definition, IUnitCatalog catalog, CareerStartDefinition start, string nation)
        {
            SideDefinition side = SideOf(definition, nation);
            BaseDefinition field = definition.Base(start?.@base ?? "");
            if (start?.kind != CareerStartKind.Air || side == null || field == null)
                return new List<StartClass>();
            List<StartClass> own = AircraftCatalogue(definition, catalog, nation);
            if (own.Count > 0)
                return own;
            return Cached(definition, catalog, "field " + field.id, nation, () =>
                Squadrons(definition, catalog, side.id, nation, definition.forces.Where(f => f.type == ForceType.Air && f.side == side.id && f.@base == field.id && !f.airlift)
                    .SelectMany(f => f.units).Select(u => ForceDefinition.ParseUnit(u).Unit)));
        }

        // --- What may be picked --------------------------------------------------------------------------------------------------

        // The pick's cost in points: its ships (CS-rules R8: each her empty price plus her fit's value), or its squadrons.
        public static int CostOf(CampaignDefinition definition, IUnitCatalog catalog, CareerStartDefinition start, string nation, Pick pick)
        {
            List<StartClass> ships = Catalogue(definition, catalog, nation), aircraft = AirTypes(definition, catalog, start, nation);
            int cost = 0;
            foreach (PickedShip picked in pick.Picked())
                if (ships.FirstOrDefault(c => c.Unit == picked.Unit) is StartClass ship)
                    cost += ShipPriceOf(catalog, ship, picked.Fit, picked.Loadout);
            return cost + pick.Squadrons.Sum(u => aircraft.FirstOrDefault(c => c.Unit == u)?.Price ?? 0);
        }

        // ((Custom weapons, CS-rules R8) Why a sea start's ships can't sail as fitted, or null: ships picked both ways at once, a fit she can't carry
        // (Fits.Invalid), or a ship with pools and not a round in them.)
        public static string FitsRefused(IUnitCatalog catalog, Pick pick)
        {
            if (pick.Ships != null && pick.Ships.Count > 0 && pick.Units != null && pick.Units.Count > 0)
                return "Pick the ships with their weapons or without, not both.";
            foreach (PickedShip picked in pick.Picked())
            {
                ShipSpec spec = catalog.Ship(picked.Unit);
                if (spec == null)
                    continue;
                // ((Custom weapons, Career fit choice) Her fit in the named loadout she is bought in.)
                string loadout = OwnLoadout(spec, picked.Loadout);
                if (loadout != null && spec.Loadouts.All(l => l.Name != loadout))
                    return $"{catalog.DisplayName(picked.Unit)}: {Refits.LoadoutName(loadout)} is not a fit of her class.";
                if (picked.Fit == null)
                    continue;
                if (Fits.Invalid(spec, loadout, picked.Fit, catalog) is string invalid)
                    return $"{catalog.DisplayName(picked.Unit)}: {invalid}.";
                if (Fits.NoRounds(spec, loadout, picked.Fit))
                    return NoRoundsText(catalog, new[] { picked.Unit });
            }
            return null;
        }

        // ((Custom weapons, Career fit choice) Why a ship can't be bought in the fit picked (FitLock), or null.)
        private static string FitsLocked(CampaignDefinition definition, IUnitCatalog catalog, List<StartClass> ships, string sideId, Pick pick, int rank)
        {
            foreach (PickedShip picked in pick.Picked())
                if (picked.Loadout != null && ships.FirstOrDefault(c => c.Unit == picked.Unit) is StartClass c
                    && FitLock(definition, catalog, c, sideId, picked.Loadout, rank) is string locked)
                    return $"The {catalog.DisplayName(picked.Unit)} can't be bought in her {Refits.LoadoutName(picked.Loadout)} fit: {locked}.";
            return null;
        }

        // ((Custom weapons, the Career builder: one wording) Ships with pools and not a round in them: TAKE COMMAND's refusal for the
        // first, the builder's line under the task force for all of them.)
        public static string NoRoundsText(IUnitCatalog catalog, IReadOnlyList<string> units) =>
            units.Count == 1 ? $"The {catalog.DisplayName(units[0])} has no rounds in her launchers and magazines: give her weapons on the WEAPONS tab."
            : $"{units.Count} ships have no rounds in their launchers and magazines: give them weapons on the WEAPONS tab.";

        // Why `nation` may not take `start` with `pick`, or null: offered to the nation; a task force one ship or more of its start catalogue
        // (submarines too), a submarine start 1 to SubsMost of its submarines, an air start one squadron or more of AirTypes; the cost within the
        // budget (the only limit on a task force and an air start). With `state` (a
        // campaign under way) also: an air start's field still the side's, and its squadrons free to move off it (MovesOff).
        // No tier nor class limit: the first task force ignores both.
        // ((Custom weapons, Career fit choice) Each ship's fit open to him (FitLock) at `rank`: StartRank, the rank a
        // Career starts at, which the builder offers its fits at (CareerWeapons.Offer) and Apply takes the start at, so the two can't drift.)
        public static string Refused(CampaignDefinition definition, IUnitCatalog catalog, CareerStartDefinition start, string nation, Pick pick, CampaignState state = null,
                                     int rank = StartRank)
        {
            if (start == null || definition?.careerStarts?.Start(start.id) != start)
                return "No such start.";
            if (nation == null || !start.nations.Contains(nation))
                return $"{start.name} is not offered to {nation ?? "that nation"}.";
            if (pick == null)
                return "Nothing picked.";
            List<StartClass> ships = Catalogue(definition, catalog, nation);
            // ((Custom weapons) The ships picked, with their fits or not.)
            List<string> units = pick.Picked().Select(p => p.Unit).ToList();
            string sideId = SideOf(definition, nation)?.id;
            int at = rank;
            switch (start.kind)
            {
                case CareerStartKind.Tf:
                    // (Ships and submarines mixed, as many as the budget buys.)
                    if (pick.Squadrons.Count > 0)
                        return "A task force start takes ships only.";
                    if (units.Count < 1)
                        return "Pick at least one ship.";
                    if (units.FirstOrDefault(u => ships.All(s => s.Unit != u)) is string foreign)
                        return $"{catalog.DisplayName(foreign)} isn't a class of {nation}'s.";
                    // (Submarines alone are a submarine start's.)
                    if (units.All(u => ships.First(s => s.Unit == u).Submarine))
                        return "A task force needs at least one surface ship: submarines alone are a submarine start.";
                    if (FitsRefused(catalog, pick) is string unfit)
                        return unfit;
                    if (FitsLocked(definition, catalog, ships, sideId, pick, at) is string locked)
                        return locked;
                    break;
                case CareerStartKind.Sub:
                    if (pick.Squadrons.Count > 0)
                        return "A submarine start takes submarines only.";
                    int most = SubsMost(definition);
                    if (units.Count < 1 || units.Count > most)
                        return most == 1 ? "A submarine start: one submarine." : $"A submarine start: 1 to {most} submarines.";
                    foreach (string unit in units)
                        if (!(ships.FirstOrDefault(s => s.Unit == unit) is StartClass c) || !c.Submarine)
                            return $"{catalog.DisplayName(unit)} isn't a submarine of {nation}'s.";
                    if (FitsRefused(catalog, pick) is string unfitBoat)
                        return unfitBoat;
                    if (FitsLocked(definition, catalog, ships, sideId, pick, at) is string lockedBoat)
                        return lockedBoat;
                    break;
                case CareerStartKind.Air:
                    if (units.Count > 0)
                        return "An air base start takes squadrons only.";
                    if (pick.Squadrons.Count < 1)
                        return "Pick at least one squadron.";
                    List<StartClass> types = AirTypes(definition, catalog, start, nation);
                    if (pick.Squadrons.FirstOrDefault(u => types.All(t => t.Unit != u)) is string unknown)
                        return $"{catalog.DisplayName(unknown)} isn't an aircraft type {nation} may base at {definition.Base(start.@base)?.name ?? start.@base}.";
                    if (state != null)
                    {
                        string side = SideOf(definition, nation).id;
                        if (state.OwnerOf(start.@base) != side)
                            return $"{state.Base(start.@base)?.name ?? start.@base} is no longer ours.";
                        if (MovesOff(state, catalog, state.Base(start.@base), side, out _) is string busy)
                            return busy;
                    }
                    break;
                default:
                    return "No such start.";
            }
            // (A submarine start has no budget.)
            if (Free(start))
                return null;
            int cost = CostOf(definition, catalog, start, nation, pick), budget = Budget(definition);
            return cost > budget ? OverBudgetText(cost, budget) : null;
        }

        // ((Custom weapons) Refused's sentence for a pick over the budget: the Career builder's weapons editor says it too, as its + stops.)
        public static string OverBudgetText(int cost, int budget) => $"That costs {cost} points: the budget is {budget}.";

        // (The F7 test entry until M1d's screens) The cheapest valid pick: a task force of three of the cheapest surface class, the cheapest
        // submarine, the cheapest squadron; null when the nation can make none within the budget.
        public static Pick DefaultPick(CampaignDefinition definition, IUnitCatalog catalog, CareerStartDefinition start, string nation, CampaignState state = null)
        {
            if (start == null)
                return null;
            List<StartClass> ships = Catalogue(definition, catalog, nation);
            Pick pick = new Pick();
            switch (start.kind)
            {
                case CareerStartKind.Tf when ships.FirstOrDefault(c => !c.Submarine) is StartClass cheapest:
                    pick.Units.AddRange(Enumerable.Repeat(cheapest.Unit, Career.PostLeastShips));
                    break;
                case CareerStartKind.Sub when ships.FirstOrDefault(c => c.Submarine) is StartClass boat:
                    pick.Units.Add(boat.Unit);
                    break;
                case CareerStartKind.Air when AirTypes(definition, catalog, start, nation).FirstOrDefault() is StartClass squadron:
                    pick.Squadrons.Add(squadron.Unit);
                    break;
                default:
                    return null;
            }
            return Refused(definition, catalog, start, nation, pick, state) == null ? pick : null;
        }

        // --- The start taken ----------------------------------------------------------------------------------------------------

        // (A start's group is added on top of the side's starting forces) `nation`'s commander takes `start` with `pick` in a Career
        // campaign (his side's): a sea start's ships, new, under his nation's flag (Hull.Nation for a stand-in hull, as Shipyards.DeliverShip
        // flies an ally's), at sea at its point (patrolling there), in the sector there, his post; an air start's field his post holding exactly
        // the squadrons composed, the field's own moved to the side's nearest other airfield. The start and nation saved
        // (CampaignState.CareerStartId, CareerNation). Null when done, else why not (nothing changed).
        public static string Apply(CampaignSim sim, CareerStartDefinition start, string nation, Pick pick)
        {
            CampaignState state = sim.State;
            IUnitCatalog catalog = sim.Catalog;
            if (!Career.On(state) || state.Command == null)
                return "Only a Career campaign has a start.";
            if (SideOf(state.Definition, nation)?.id != state.PlayerSideId)
                return $"{nation} is not a nation of your side.";
            // ((Career fit choice) The fits at the rank he starts at, as the builder offered them.)
            if (Refused(state.Definition, catalog, start, nation, pick, state, StartRank) is string refused)
                return refused;
            CommandNode post;
            if (start.kind == CareerStartKind.Air)
            {
                post = TakeField(state, catalog, start, nation, pick);
            }
            else
            {
                TaskForce group = Sail(sim, start, nation, pick);
                state.Command.Sync(state);
                post = state.Command.NodeOf(group.Id);
                // ((Rework F3) In the sector of its sea area, as a group at sea at the campaign's start is, not the Theatre's to assign.)
                if (post != null && state.Command.SectorAt(state, group.Position) is CommandNode sector)
                    post.ParentId = sector.Id;
                sim.Missions.Patrol(group, group.Position);
            }
            string set = Career.SetPlayerNode(state, post);
            if (set != null)
                return set;
            state.CareerStartId = start.id;
            state.CareerNation = nation;
            // ((He starts with 0 points in the campaign) A free start's career begins with no points.
            if (Free(start))
                state.Points[state.PlayerSideId] = 0;
            // ((Rework G4b: a Career start's first order is an Admiralty order with its briefing) Its written first order, under way
            // from his superior (the group still patrols where it starts until he moves it).)
            sim.Admiralty.FirstOrder(start);
            return null;
        }

        // The start's task force: its ships new, named and loaded as a delivered ship is (Shipyards.DeliverShip), flying `nation`'s flag, at sea at
        // the start's point (moved to the nearest open water if the heightmap finds it ashore: the tests check every start's), homed for supply at
        // the side's nearest naval base or port, the nation's own first (no home port in the data; Hull.HomeId and SailedFrom, as
        // StateFactory's groups at sea have, only keep its stores somewhere).
        private static TaskForce Sail(CampaignSim sim, CareerStartDefinition start, string nation, Pick pick)
        {
            CampaignState state = sim.State;
            IUnitCatalog catalog = sim.Catalog;
            string side = state.PlayerSideId;
            var at = new GeoPoint(start.lat.Value, start.lon.Value);
            int depth = start.kind == CareerStartKind.Sub ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
            if (sim.Nav != null && !sim.Nav.IsOpenWater(at, depth) && sim.Nav.OpenWaterNear(at, SnapNm, depth) is GeoPoint open)
                at = open;
            BaseDefinition home = state.Definition.bases.Where(b => state.OwnerOf(b.id) == side && b.kind != BaseKind.AirBase)
                .OrderBy(b => b.nation == nation ? 0 : 1).ThenBy(b => GeoPoint.DistanceNm(state.Position(b), at)).FirstOrDefault();
            var group = new TaskForce
            {
                Id = state.NextId(),
                SideId = side,
                Nation = state.NationOf(side, nation),
                Position = at,
                SailedAt = state.Now,
                SailedFrom = home?.id,
            };
            var made = new List<(PickedShip Picked, Hull Hull, ShipSpec Spec, string Loadout)>();
            foreach (PickedShip picked in pick.Picked())
            {
                string unit = picked.Unit;
                ShipSpec spec = catalog.Ship(unit);
                // ((Custom weapons, CS-rules R8) "No port: she sails with what was bought": her fit, full (Logistics.Fill), in her class's default loadout,
                // which the fit is of; a named hull's own variant loadout only for a ship with her standard weapons.)
                // ((Custom weapons, Career fit choice) In the named fit picked, kept as a Shipyard order keeps it (Hull.Loadout
                // null for her fit of the year, OwnLoadout); a named hull's own variant loadout only when it costs what was paid for the fit picked.)
                string loadout = OwnLoadout(spec, picked.Loadout);
                var hull = new Hull { Id = state.NextShipId(), UnitIni = unit, HomeId = home?.id, Fit = Fits.Normalise(spec, loadout, picked.Fit) };
                if (ClassNation(catalog, unit) is string own && own != nation)
                    hull.Nation = nation;
                made.Add((picked, hull, spec, loadout));
            }
            // ((The pick honoured) The hulls picked named first, each as picked when that name is free (none of the side's ships
            // afloat bears it, never given on the side, not picked twice: Shipyards.NameHullAs); then, in the group's order, those whose pick was taken and
            // those with none, the next free name as before, so no ship takes a name another was picked under. One line for the picks not honoured.)
            var named = new HashSet<Hull>();
            var taken = new List<string>();
            foreach (var m in made.Where(x => !string.IsNullOrWhiteSpace(x.Picked.Hull)))
                if (Shipyards.NameHullAs(state, catalog, m.Hull, side, m.Picked.Hull))
                    named.Add(m.Hull);
            foreach (var m in made.Where(x => !named.Contains(x.Hull)))
            {
                Shipyards.NameHull(state, catalog, m.Hull, side);
                if (!string.IsNullOrWhiteSpace(m.Picked.Hull))
                    taken.Add($"{m.Picked.Hull.Trim()} sails as {m.Hull.Name}");
            }
            if (taken.Count > 0)
                state.Tell(side, $"Names already in use: {string.Join("; ", taken)}.", MessageKind.Fleet, MessageLevel.Routine);
            foreach (var (_, hull, spec, loadout) in made)
            {
                if (hull.Fit == null)
                    Shipyards.HullLoadout(catalog, hull, state.Now.Year, paid: true, paidIn: loadout);
                hull.Loadout ??= loadout;
                Logistics.Fill(hull, spec);
                group.Ships.Add(hull);
                // (Its stores at its home, as a delivered ship's at its yard: supply keeps them up.)
                if (home != null)
                    Logistics.AddShipStores(Logistics.TargetFor(state, home.id), catalog, spec, home.kind == BaseKind.NavalBase, hull.Loadout, hull);
            }
            // ((Rework M1g-1) The name he gave it, when his side has no group of that name already; else the navy's.)
            string given = CleanGroupName(pick.Name);
            group.Name = given != null && !state.TaskForces.Any(t => t.SideId == side && string.Equals(t.Name, given, StringComparison.OrdinalIgnoreCase))
                ? given : GroupName(state, catalog, nation, group);
            group.SpeedKnots = Logistics.SpeedOf(group, catalog);
            state.TaskForces.Add(group);
            return group;
        }

        // ((M1f: the start's TF had been "TF Oliver Hazard Perry", named after its first ship's class) The start's task force named as the
        // campaign names its groups (package B's group templates, AI/GroupTemplates.Name), in its own navy's style, a single ship's too (round
        // 91: "every Career start gets a GROUP name, never the ship's own"): the template of `nation`'s (on the player's side) the ships hold
        // best, the most ships placed, the fewest left over, campaign.json's order ("CVBG Midway", "Iowa Battle Group", "DESRON 1", "Escort
        // Flotilla 2", "1st Destroyer Squadron", "3. Ubootgeschwader"); none held, the nation's first template of its kind (submarines; surface
        // ships: a surface action group's first, then an ASW group's, a patrol's, a capital group's, UnheldKinds), numbered ("TG 70.1", "Escort
        // Flotilla 2", "SUBRON 2"); a navy with no templates "Task Group <n>". Each numbered name the lowest free on the side. (Hold
        // the Gap's NATO navies have templates of their own for this; the player's side never forms groups by template, GroupTemplates.Templated,
        // so on the player's side they only name.)
        private static readonly string[] UnheldKinds = { "surfaceAction", "asw", "patrol", "capital" };

        internal static string GroupName(CampaignState state, IUnitCatalog catalog, string nation, TaskForce group)
        {
            List<GroupTemplateDefinition> own = state.Definition.groupTemplates?.Where(t => t.side == group.SideId && t.nations != null && t.nations.Contains(nation)).ToList()
                                                ?? new List<GroupTemplateDefinition>();
            GroupTemplateDefinition held = own.Select(t => (Template: t, Slots: AI.GroupTemplates.Match(state, catalog, t, group.Ships)))
                .Where(m => m.Slots.Contains(0))
                .OrderByDescending(m => m.Slots.Count(s => s >= 0)).ThenBy(m => Math.Max(0, group.Ships.Count - m.Template.Most))
                .Select(m => m.Template).FirstOrDefault();
            if (held != null)
                return AI.GroupTemplates.Name(state, catalog, held, group.SideId, AI.GroupTemplates.Ordered(state, catalog, held, group.Ships)[0], group);
            bool boats = group.Ships.Count > 0 && group.Ships.All(s => catalog.IsSubmarine(s.UnitIni));
            if (own.Where(t => (t.kind == "submarine") == boats).OrderBy(t => Array.IndexOf(UnheldKinds, t.kind) is int i && i >= 0 ? i : UnheldKinds.Length)
                    .FirstOrDefault() is GroupTemplateDefinition kind)
                return AI.GroupTemplates.Name(state, catalog, kind, group.SideId, null, group);
            for (int n = 1; ; n++)
            {
                string name = $"Task Group {n}";
                if (!state.TaskForces.Any(t => t != group && t.SideId == group.SideId && t.Name == name))
                    return name;
            }
        }

        // (The squadrons of the side at an air start's field that move off it, each with the airfield it goes to: the side's nearest
        // other airfield that takes its aircraft (a large one only a field that takes large aircraft). Not an airlift fleet nor a carrier's wing
        // ashore (they belong to their depot and their ship). Why not, when one has aircraft in the air or arming for a
        // flight, or no airfield to go to; else null.)
        private static string MovesOff(CampaignState state, IUnitCatalog catalog, BaseDefinition field, string side, out List<(Squadron Squadron, BaseDefinition To)> moves)
        {
            moves = new List<(Squadron, BaseDefinition)>();
            foreach (Squadron squadron in state.Squadrons.Where(s => s.BaseId == field.id && s.SideId == side && s.AirliftOf == null && s.DetachedFromHullId == 0))
            {
                if (state.Flights.Any(f => f.SquadronId == squadron.Id) || state.PendingFlights.Any(p => p.SquadronId == squadron.Id))
                    return $"{squadron.Name} has aircraft in the air or arming at {field.name}: it can't move off the field now.";
                bool large = squadron.Airframes.Any(a => catalog.Aircraft(a.UnitIni)?.Large == true);
                BaseDefinition to = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.id != field.id && state.OwnerOf(b.id) == side
                                                                      && (!large || b.field == null || FieldDefinition.TakesLarge(b.field.unit)))
                    .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), state.Position(field))).FirstOrDefault();
                if (to == null)
                    return $"{squadron.Name} has no other airfield of ours to move to.";
                moves.Add((squadron, to));
            }
            return null;
        }

        // An air start's field: the side's squadrons there moved off it (MovesOff) with their stores (the targets: Logistics.MoveAircraftStores;
        // the weapons and fuel in stock, as far as it holds them: Logistics.MoveStores), then the squadrons composed raised there under the
        // nation's own flag (Squadron.Nation: Turkey's F-5As are a Norwegian catalogue entry), with their stores as delivered aircraft come; the
        // field's node.
        private static CommandNode TakeField(CampaignState state, IUnitCatalog catalog, CareerStartDefinition start, string nation, Pick pick)
        {
            BaseDefinition field = state.Base(start.@base);
            string side = state.PlayerSideId;
            MovesOff(state, catalog, field, side, out var moves);
            foreach (var (squadron, to) in moves)
            {
                foreach (var type in squadron.Airframes.GroupBy(a => a.UnitIni))
                {
                    AircraftSpec aircraft = catalog.Aircraft(type.Key);
                    Logistics.MoveAircraftStores(state, catalog, aircraft, type.Count(), field.id, to.id);
                    Logistics.MoveStores(state, catalog, aircraft, type.Count(), field.id, to.id);
                }
                squadron.BaseId = to.id;
                state.Tell(side, $"{squadron.Name} moves from {field.name} to {to.name}.", MessageKind.Air, MessageLevel.Routine, state.Position(to));
            }
            // ((Rework Q2.2, the squadron rule: one squadron a type at a base) A type picked twice: one squadron of both picks' aircraft.)
            foreach (var picked in pick.Squadrons.GroupBy(u => u))
            {
                string unit = picked.Key;
                int size = SquadronSize * picked.Count();
                var squadron = new Squadron { Id = state.NextId(), Name = $"{catalog.DisplayName(unit)} Squadron, {field.name}", SideId = side, BaseId = field.id, Nation = nation };
                if (state.Squadrons.Any(s => s.Name == squadron.Name))
                    squadron.Name += $" {state.Squadrons.Count(s => s.Name.StartsWith(squadron.Name)) + 1}";
                for (int i = 0; i < size; i++)
                    squadron.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = unit, Status = AirframeStatus.Ready, TankerFuelT = Tankers.Capacity(state.Definition, unit)?.fuelT ?? 0 });
                state.Squadrons.Add(squadron);
                AircraftSpec aircraft = catalog.Aircraft(unit);
                Logistics.AddAircraftStores(Logistics.TargetFor(state, field.id), catalog, aircraft, size);
                Logistics.AddAircraftStores(state.StockOf(field.id), catalog, aircraft, size);
            }
            // ((Rework Q2.2, the squadron rule) Those moved off join their new fields' squadrons of their types; the field's own one a type.)
            // (The receiving fields' own squadrons keep their names.)
            var moved = moves.Select(m => m.Squadron).ToList();
            foreach (string at in moves.Select(m => m.To.id).Append(field.id).Distinct().ToList())
                SquadronRule.Merge(state, catalog, at, moved);
            state.Command.Sync(state);
            return state.Command.NodeOfBase(field.id);
        }
    }
}
