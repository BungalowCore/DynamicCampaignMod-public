using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework B1, package B "more varied AI task forces": the AI's task force compositions diversified) The AI's
    // named group templates (campaign.json "groupTemplates", Data/GroupTemplateDefinition): what a navy's task forces look like, and the
    // rules the doctrine (CommanderGroups) forms them by. Used for an AI side whose campaign has templates for it; a campaign without
    // them (the tests' frozen fixture, a modder's) keeps the 0.20 doctrine by ship roles, and the player's groups are never touched.
    // - A template's slots are filled by class (each ship to one slot its class is listed in, weighted; Match: the most ships placed, the
    //   earlier first, Kuhn's augmenting paths over the slots' seats), its first slot the core: a group "holds" its template while a ship
    //   sits there (Held). An "aaw" slot also takes any escort rated AAW 5 or more by the mod's own ratings (Sovremenny
    //   5/6/4, Slava 6/9/5, Kara 5/4/6 qualify, even when AAW isn't their best; for grouping only), listed classes first (WeightIn).
    // - A group KEEPS its template (TaskForce.TemplateId, saved): KindOf is its template's kind, no longer the ships' roles
    //   (which made almost every Soviet escort group "ASW", 0 surface action groups in Red Tide). One whose core is gone (sunk, sent off),
    //   or an older save's, takes the template its ships match best (BestMatch: most ships placed, fewest left over, its leader's nation's).
    // - Variation:a group's size is drawn in its template's range (TemplateSize), its slots filled weighted from their
    //   classes (Pick: a strong escort counts twice, the 0.26 preference), and about 1 in 5 groups (OddShare) is drawn ONE odd ship: an
    //   escort of a class none of its slots lists (a patrol craft for a boat group), or a tanker with a group of 4 or more (OddEligible).
    //   Seeded (Seed, the campaign's seed with the side, the port, the hour): the same state forms the same groups.
    // - No repeat per port:a port forming a new group avoids the template of the last one formed there
    //   (SideAiState.LastTemplate), when its ships allow another.
    // - Nations mix freely:who sails in a group is its slots' affair alone. A template's nations say only which navy's
    //   ship may lead (seed) it, when that navy has templates of its own (the Warsaw Pact's and the Arab navies' boats form their national
    //   groups; a DDR Osa never leads a "Syrian Boat Squadron"); a flag with none may lead any.
    // - Names:the leader's own name in the template's style if it has one and the template names groups so ("{leader}
    //   Group", "CVBG {leader}": the capital and cruiser groups), else the template's numbered name, the lowest number free on the side
    //   ("KPUG-2", "Missile Boat Division 3", "TG 70.4"); never a unit id nor a class's name.
    // - The start (FormAtStart): every AI starting group is re-formed by template, the groups of one port pooled (a group
    //   at sea alone, where it is), but those the campaign scripts by name: campaign.json standing patrols ("patrols", the SSBN bastions with
    //   them), the opening landings with their escorts (StateFactory.OpeningInvasions, run first), landing and ballistic groups, convoys and
    //   groups of auxiliaries only; a re-formed group led by an old group's leader keeps that group's name (CVBG Midway, Novorossiysk Group),
    //   so the story, the Admiralty's intelligence and the war plans read as campaign.json wrote them.
    internal static class GroupTemplates
    {
        // About 1 in 5 groups formed gets one odd ship.
        public const double OddShare = 0.2;
        // An AAW escort: AAW rated 5 or more (Ratings.StrongLeast).
        public const int AawLeast = 5;
        // An unlisted AAW escort's weight in an "aaw" slot (the listed classes' are 1 to 3: they come first).
        public const double UnlistedAawWeight = 0.25;
        // An odd ship's group of this many or more may take a tanker as its odd ship ("a tanker with a big group").
        public const int TankerGroupLeast = 4;

        public static readonly List<GroupTemplateDefinition> None = new List<GroupTemplateDefinition>();

        // The side's templates (campaign.json order).
        public static List<GroupTemplateDefinition> Of(CampaignState state, string sideId) =>
            state.Definition.groupTemplates?.Where(t => t.side == sideId).ToList() ?? None;

        // The side forms its groups by template: an AI side whose campaign has templates for it.
        public static bool Templated(CampaignState state, string sideId) =>
            sideId != null && !state.IsPlayerSide(sideId) && state.Definition.groupTemplates?.Any(t => t.side == sideId) == true;

        public static GroupTemplateDefinition ById(CampaignState state, string id) =>
            id == null ? null : state.Definition.groupTemplates?.FirstOrDefault(t => t.id == id);

        // A template's coarse kind, for the AI's rules older than templates (blockades, sorties, interceptions, landings' escorts).
        public static Commander.GroupKind KindOf(GroupTemplateDefinition template)
        {
            switch (template.kind)
            {
                case "capital": return Commander.GroupKind.Capital;
                case "surfaceAction": return Commander.GroupKind.SurfaceAction;
                case "asw": return Commander.GroupKind.Asw;
                case "patrol": return Commander.GroupKind.Patrol;
                case "submarine": return Commander.GroupKind.Submarine;
                default: return Commander.GroupKind.Other;
            }
        }

        // An AAW escort for grouping: an escort rated AAW 5 or more as built (UnitRatings.Built, the mod's own ratings).
        public static bool AawEscort(CampaignState state, IUnitCatalog catalog, Hull ship) =>
            Commander.RoleOf(state, catalog, ship) == Commander.ShipRole.Escort && UnitRatings.Built(catalog, ship).Aaw >= AawLeast;

        // How much `slot` wants `ship` (0: not at all): its class's weight there, else, in an "aaw" slot, an AAW escort's UnlistedAawWeight.
        public static double WeightIn(CampaignState state, IUnitCatalog catalog, GroupSlotDefinition slot, Hull ship) =>
            slot.classes.TryGetValue(ship.UnitIni, out double weight) ? weight
            : slot.role == "aaw" && AawEscort(state, catalog, ship) ? UnlistedAawWeight : 0;

        // Each ship's slot in `template` (-1: none), the most ships placed, each slot up to its most (`least`: up to its least only), the
        // earlier ships first: an earlier ship once placed stays placed (Kuhn's augmenting paths move it to another slot of its, never out).
        public static int[] Match(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, IList<Hull> ships, bool least = false) =>
            Match(state, catalog, template, ships, template.slots.Select(s => least ? s.Least : s.Most).ToArray());

        // The same with each slot's places given (`places`, by slot).
        public static int[] Match(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, IList<Hull> ships, int[] places)
        {
            var seats = new List<int>();
            for (int s = 0; s < template.slots.Count; s++)
                for (int i = 0; i < places[s]; i++)
                    seats.Add(s);
            var fits = ships.Select(ship => Enumerable.Range(0, seats.Count).Where(k => WeightIn(state, catalog, template.slots[seats[k]], ship) > 0).ToList()).ToList();
            var seatOf = new int[ships.Count];
            var holder = Enumerable.Repeat(-1, seats.Count).ToArray();
            for (int i = 0; i < ships.Count; i++)
            {
                seatOf[i] = -1;
                Augment(i, new bool[seats.Count]);
            }
            return seatOf.Select(k => k < 0 ? -1 : seats[k]).ToArray();

            bool Augment(int ship, bool[] seen)
            {
                foreach (int k in fits[ship])
                {
                    if (seen[k])
                        continue;
                    seen[k] = true;
                    if (holder[k] < 0 || Augment(holder[k], seen))
                    {
                        holder[k] = ship;
                        seatOf[ship] = k;
                        return true;
                    }
                }
                return false;
            }
        }

        // The group holds its template: a ship in its core (the first slot).
        public static bool Held(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, IList<Hull> ships) =>
            ships.Count > 0 && Match(state, catalog, template, ships).Contains(0);

        // The template `ships` match best, of their side's: held, the most ships placed, the fewest left over, a template of the leader's
        // flag before another, then campaign.json's order. Null: none held.
        public static GroupTemplateDefinition BestMatch(CampaignState state, IUnitCatalog catalog, string sideId, IList<Hull> ships)
        {
            if (ships.Count == 0)
                return null;
            string flag = Flags.OfShip(state, catalog, sideId, ships[0], null);
            GroupTemplateDefinition best = null;
            (int Placed, int Over, int Flag) bestScore = default;
            foreach (GroupTemplateDefinition template in Of(state, sideId))
            {
                int[] slots = Match(state, catalog, template, ships);
                if (!slots.Contains(0))
                    continue;
                int placed = slots.Count(s => s >= 0);
                var score = (placed, -Math.Max(0, ships.Count - template.Most), template.nations.Contains(flag) ? 1 : 0);
                if (best == null || score.CompareTo(bestScore) > 0)
                    (best, bestScore) = (template, score);
            }
            return best;
        }

        // A group's template: the one it keeps while it holds it, else the best its ships match (not stored here: CommanderGroups does).
        public static GroupTemplateDefinition TemplateOf(CampaignState state, IUnitCatalog catalog, TaskForce group)
        {
            if (ById(state, group.TemplateId) is GroupTemplateDefinition kept && kept.side == group.SideId && Held(state, catalog, kept, group.Ships))
                return kept;
            return BestMatch(state, catalog, group.SideId, group.Ships);
        }

        // The size the group fills to: drawn when it formed (TemplateSize), else (one templated later: an older save's, one left from a
        // landing) drawn from its id, seeded; within the template's range.
        public static int Target(CampaignState state, TaskForce group, GroupTemplateDefinition template)
        {
            int size = group.TemplateSize > 0 ? group.TemplateSize
                : template.Least + (int)((uint)Seed($"{SeedOf(state)}:{group.SideId}:{group.Id}:size") % (uint)(template.Most - template.Least + 1));
            return Math.Max(template.Least, Math.Min(template.Most, size));
        }

        // A ship that may be a group's one odd ship: of no slot of its template's; a surface group's escort (a boat group's patrol craft),
        // or a tanker (an auxiliary) with a group of TankerGroupLeast or more. Never a submarine group's (their pace, their lanes).
        public static bool OddEligible(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, Hull ship)
        {
            if (template.kind == "submarine" || template.slots.Any(s => WeightIn(state, catalog, s, ship) > 0))
                return false;
            Commander.ShipRole role = Commander.RoleOf(state, catalog, ship);
            return role == Commander.ShipRole.Escort && template.kind != "patrol"
                   || role == Commander.ShipRole.PatrolCraft && template.kind == "patrol"
                   || role == Commander.ShipRole.Auxiliary && template.Least >= TankerGroupLeast;
        }

        // `ship` fits `group` (its ships now) as one more: room under `most`, and a slot for it (the ships already placed staying so), or,
        // `odd` allowed, as the group's one odd ship (none yet: every ship placed).
        public static bool Fits(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, IList<Hull> group, Hull ship, bool odd, int most)
        {
            if (group.Count >= most)
                return false;
            int[] now = Match(state, catalog, template, group);
            int placed = now.Count(s => s >= 0);
            var more = new List<Hull>(group) { ship };
            if (Match(state, catalog, template, more).Count(s => s >= 0) > placed)
                return true;
            return odd && placed == group.Count && OddEligible(state, catalog, template, ship);
        }

        // A weighted draw: each item by its weight (above 0), in the list's order.
        public static T Pick<T>(Random rng, IList<T> items, Func<T, double> weight)
        {
            double total = items.Sum(weight);
            double roll = rng.NextDouble() * total;
            foreach (T item in items)
            {
                roll -= weight(item);
                if (roll < 0)
                    return item;
            }
            return items[items.Count - 1];
        }

        // A ship's weight when picked for a slot: its class's there, twice for a strong escort in the slot's line (0.26: 5+ marks a
        // strong escort the AI prefers; its AAW for an "aaw" slot, its ASW for an "asw" one, its best else).
        private static double PickWeight(CampaignState state, IUnitCatalog catalog, GroupSlotDefinition slot, Hull ship)
        {
            double weight = WeightIn(state, catalog, slot, ship);
            int? category = slot.role == "aaw" ? 0 : slot.role == "asw" ? 2 : (int?)null;
            return Commander.RoleOf(state, catalog, ship) == Commander.ShipRole.Escort && Commander.StrongEscort(catalog, ship, category) ? 2 * weight : weight;
        }

        // A ship's weight as one more for the group, whichever slot of `template` takes it (its best).
        public static double PickWeight(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, Hull ship) =>
            template.slots.Select(s => PickWeight(state, catalog, s, ship)).DefaultIfEmpty(0).Max();

        // The group's ships in order: its core first, then slot by slot, its odd ship last (each in the order it had).
        public static List<Hull> Ordered(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, IList<Hull> ships)
        {
            int[] slots = Match(state, catalog, template, ships);
            return Enumerable.Range(0, ships.Count).OrderBy(i => slots[i] < 0 ? int.MaxValue : slots[i]).ThenBy(i => i).Select(i => ships[i]).ToList();
        }

        // --- Forming groups -------------------------------------------------------------------------------------------------------

        // A group to form: its template, its ships (core first), the size drawn and whether it was drawn an odd ship.
        public sealed class Formation
        {
            public GroupTemplateDefinition Template;
            public List<Hull> Ships;
            public int Size;
            public bool Odd;
            // Whether the draw gave it an odd ship (OddShare); Odd too when a leftover joined it as one.
            public bool Drawn;
        }

        // The order seeds are taken in: capital ships, escorts (strong first), patrol craft, submarines; the larger first; then as given.
        private static List<Hull> SeedOrder(CampaignState state, IUnitCatalog catalog, IList<Hull> pool) =>
            pool.Select((ship, i) => (Ship: ship, Index: i))
                .OrderBy(x => RoleRank(Commander.RoleOf(state, catalog, x.Ship)))
                .ThenBy(x => Commander.RoleOf(state, catalog, x.Ship) == Commander.ShipRole.Escort && Commander.StrongEscort(catalog, x.Ship) ? 0 : 1)
                .ThenByDescending(x => catalog.Ship(x.Ship.UnitIni).DisplacementT).ThenBy(x => x.Index).Select(x => x.Ship).ToList();

        private static int RoleRank(Commander.ShipRole role) =>
            role == Commander.ShipRole.Capital ? 0 : role == Commander.ShipRole.Escort ? 1 : role == Commander.ShipRole.PatrolCraft ? 2 : role == Commander.ShipRole.Submarine ? 3 : 4;

        // `template` can be formed round `seed` from `pool`: the seed in its core and every slot's least filled (the core's other places
        // too); and two ships at least (a capital ship alone is a group of her own: `alone`). (Below its minimum allowed) Not the
        // template's size least: a port short of ships forms the group below it (a JMSDF escort flotilla of three for its 4-6), and the
        // group fills up later (Gather, Complete, SailToJoin).
        private static bool Feasible(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, Hull seed, IList<Hull> pool, bool alone)
        {
            if (WeightIn(state, catalog, template.slots[0], seed) <= 0)
                return false;
            // (The seed in one of the core's places: the others' leasts filled from the rest of the pool.)
            List<Hull> others = pool.Where(s => s != seed).ToList();
            int[] least = template.slots.Select((s, i) => i == 0 ? s.Least - 1 : s.Least).ToArray();
            if (Match(state, catalog, template, others, least).Count(s => s >= 0) < least.Sum())
                return false;
            int[] most = template.slots.Select((s, i) => i == 0 ? s.Most - 1 : s.Most).ToArray();
            return alone || Match(state, catalog, template, others, most).Any(s => s >= 0);
        }

        // The groups `pool` makes (CommanderGroups.Gather: a port's lone ships; FormAtStart: a port's starting groups' ships), seed by seed
        // (SeedOrder): the templates whose core takes the seed and which the pool can fill (Feasible), of the seed's navy if it has
        // templates of its own (their nations); not the port's last template if another will do (`last`, updated as groups form); one drawn,
        // weighted (its weight × the seed's core weight); then its slots filled, each to its least, then any up to the size drawn, weighted
        // (Pick), and with OddShare one odd ship. A seed nothing can be formed round is passed over. `capitals`: capital ships form groups
        // alone (at the start; in the game a lone capital ship completes herself, CommanderGroups.Complete).
        public static List<Formation> Form(CampaignState state, IUnitCatalog catalog, string sideId, IList<Hull> pool, Random rng, ref string last, bool capitals)
        {
            var formed = new List<Formation>();
            var left = SeedOrder(state, catalog, pool);
            var tried = new HashSet<Hull>();
            List<GroupTemplateDefinition> templates = Of(state, sideId);
            while (left.FirstOrDefault(s => !tried.Contains(s)) is Hull seed)
            {
                tried.Add(seed);
                bool capital = Commander.RoleOf(state, catalog, seed) == Commander.ShipRole.Capital;
                if (capital && !capitals)
                    continue;
                // (A seed of a navy with templates of its own leads one of them: a DDR Osa built at Severomorsk with a Soviet Petya was
                // made a "Syrian Boat Squadron". Who sails in it is the slots' affair alone: nations mix freely.)
                string flag = Flags.OfShip(state, catalog, sideId, seed, null);
                bool national = templates.Any(t => t.nations.Contains(flag));
                List<GroupTemplateDefinition> candidates = templates.Where(t => (!national || t.nations.Contains(flag)) && Feasible(state, catalog, t, seed, left, capital)).ToList();
                if (candidates.Count == 0)
                    continue;
                string previous = last;
                if (candidates.Count > 1 && candidates.Any(t => t.id == previous))
                    candidates = candidates.Where(t => t.id != previous).ToList();
                GroupTemplateDefinition template = Pick(rng, candidates, t => t.weight * WeightIn(state, catalog, t.slots[0], seed));
                Formation formation = Fill(state, catalog, template, seed, left, rng);
                if (formation.Ships.Count < 2 && !capital)
                    continue;
                formed.Add(formation);
                last = template.id;
                left.RemoveAll(formation.Ships.Contains);
            }
            // (What is left joins a group just formed with room, past its size drawn up to its template's most, the smallest first: no
            // ship stranded alone where a group could take her, a lone ship being unable to sail on a mission: Commander.Sortie.)
            // One no slot takes may still join one as its one odd ship (OddEligible; the group then counts as drawn
            // one), before she is left alone. (Not a replenishment ship or other auxiliary: she stays with the port she supplies; a
            // tanker sails with a group only as its drawn odd ship.)
            foreach (Hull ship in left.Where(s => Commander.RoleOf(state, catalog, s) != Commander.ShipRole.Auxiliary).ToList())
            {
                Formation room = formed.Where(f => Fits(state, catalog, f.Template, f.Ships, ship, false, f.Template.Most)).OrderBy(f => f.Ships.Count).FirstOrDefault()
                                 ?? formed.Where(f => Fits(state, catalog, f.Template, f.Ships, ship, true, f.Template.Most)).OrderBy(f => f.Ships.Count).FirstOrDefault();
                if (room == null)
                    continue;
                if (Match(state, catalog, room.Template, room.Ships.Append(ship).ToList()).Count(s => s < 0) > 0)
                    room.Odd = true;
                room.Ships = Ordered(state, catalog, room.Template, room.Ships.Append(ship).ToList());
                left.Remove(ship);
            }
            return formed;
        }

        // `template`'s group round `seed` from `pool`: the size drawn, every slot to its least, then up to the size, then the odd ship drawn.
        private static Formation Fill(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, Hull seed, IList<Hull> pool, Random rng)
        {
            var ships = new List<Hull> { seed };
            int size = Math.Max(template.Least, Math.Min(template.Most, rng.Next(template.Least, template.Most + 1)));
            List<Hull> Free() => pool.Where(s => !ships.Contains(s)).ToList();
            for (int s = 0; s < template.slots.Count; s++)
            {
                GroupSlotDefinition slot = template.slots[s];
                while (Match(state, catalog, template, ships).Count(x => x == s) < slot.Least && ships.Count < template.Most)
                {
                    List<Hull> able = Free().Where(x => WeightIn(state, catalog, slot, x) > 0 && Fits(state, catalog, template, ships, x, false, template.Most)).ToList();
                    if (able.Count == 0)
                        break;
                    ships.Add(Pick(rng, able, x => PickWeight(state, catalog, slot, x)));
                }
            }
            while (ships.Count < size)
            {
                List<Hull> able = Free().Where(x => Fits(state, catalog, template, ships, x, false, template.Most)).ToList();
                if (able.Count == 0)
                    break;
                ships.Add(Pick(rng, able, x => PickWeight(state, catalog, template, x)));
            }
            bool odd = rng.NextDouble() < OddShare;
            if (odd && ships.Count < template.Most && ships.Count >= 2)
            {
                List<Hull> able = Free().Where(x => OddEligible(state, catalog, template, x)).ToList();
                if (able.Count > 0)
                    ships.Add(Pick(rng, able, x => Commander.StrongEscort(catalog, x) ? 2.0 : 1.0));
            }
            return new Formation { Template = template, Ships = Ordered(state, catalog, template, ships), Size = size, Odd = odd, Drawn = odd };
        }

        // (A new draw each game) What this game's template draws are seeded by: its own seed, drawn at random when it started
        // (CampaignState.GroupSeed); in an older save or a test's state (0), the campaign's seed, as before (the same draws as it had).
        public static string SeedOf(CampaignState state) =>
            state.GroupSeed != 0 ? state.GroupSeed.ToString(System.Globalization.CultureInfo.InvariantCulture) : state.Definition.Seed;
        // The seeded draws (rework B: deterministic for a given state/seed, like the mod's other seeded rolls): FNV-1a of the key.
        public static int Seed(string key)
        {
            unchecked
            {
                int hash = (int)2166136261;
                foreach (char ch in key)
                    hash = (hash ^ ch) * 16777619;
                return hash;
            }
        }

        // --- Names ----------------------------------------------------------------------------------------------------------------

        // A ship with a name of her own, not her class's with a number (StateFactory's and Shipyards' last resort, "Prj.205 «Moskit» 18").
        public static bool OwnName(IUnitCatalog catalog, Hull ship) =>
            !string.IsNullOrWhiteSpace(ship.Name) && !ship.Name.StartsWith(catalog.DisplayName(ship.UnitIni), StringComparison.Ordinal);

        // A group's name: its leader's in the template's style when the template has one and she has a name of her own
        // ("Kiev Group", "CVBG Midway": Hull.ShortName, without the hull number), else the template's with the lowest number no other group
        // of the side bears ("KPUG-2"). `group` itself aside (it may be renamed to what it is).
        public static string Name(CampaignState state, IUnitCatalog catalog, GroupTemplateDefinition template, string sideId, Hull leader, TaskForce group = null)
        {
            if (template.leader != null && leader != null && OwnName(catalog, leader))
                return template.leader.Replace("{leader}", Hull.ShortName(leader.Name.Trim()));
            for (int n = 1; ; n++)
            {
                string name = Numbered(template.name, n);
                if (!state.TaskForces.Any(t => t != group && t.SideId == sideId && t.Name == name))
                    return name;
            }
        }

        // ((M1f: the Royal Navy's "7th Frigate Squadron") A template's name with its number: "{n}" the number, "{nth}" the English
        // ordinal ("1st", "2nd", "3rd", "11th", "22nd").
        public static string Numbered(string name, int n)
        {
            string number = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string suffix = n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
            return name.Replace("{nth}", number + suffix).Replace("{n}", number);
        }

        // --- The start ------------------------------------------------------------------------------------------------------------

        // A starting group the campaign scripts or names elsewhere, kept as campaign.json writes it: a standing patrol's force, an opening
        // landing (its escort joined it: StateFactory.OpeningInvasions, run before), a landing or ballistic group, a convoy, auxiliaries only.
        private static bool Scripted(CampaignState state, IUnitCatalog catalog, TaskForce group) =>
            group.Convoy != null || group.Ships.Count == 0
            || state.Definition.patrols.Any(p => p.force == group.Name)
            || state.Definition.invasions.Any(i => i.landing == group.Name || i.escort == group.Name)
            || group.Ships.Any(s => Commander.RoleOf(state, catalog, s) is Commander.ShipRole.Landing or Commander.ShipRole.Ballistic)
            || group.Ships.All(s => Commander.RoleOf(state, catalog, s) == Commander.ShipRole.Auxiliary);

        // (All starting AI groups are re-formed by template at campaign start: oversized boat swarms such as Atlantic's
        // 16-boat patrol groups and the 21-ship Egyptian Navy are split) Each AI side's starting groups but the scripted ones (Scripted):
        // those in one port pooled, one at sea alone; the pool formed by template (Form, capital ships forming groups of their own), what is
        // left over sailing alone, each under her name. A group led by a starting group's leader keeps that group's name; the others are
        // named by Name. Each new group where its ships were, as their group was (its port or place, when it sailed and whence, in port
        // since). Seeded by the campaign, the side and the pool. Run by StateFactory.Create, after the opening landings, before the opening
        // intelligence and story.
        public static void FormAtStart(CampaignState state, IUnitCatalog catalog)
        {
            foreach (SideDefinition side in state.Definition.sides.Where(s => Templated(state, s.id)))
            {
                if (!state.AiSides.TryGetValue(side.id, out SideAiState ai))
                    state.AiSides[side.id] = ai = new SideAiState { SideId = side.id };
                // (The scripted ones keep their ships and names, given the template they match best: their kind for the AI's rules.)
                foreach (TaskForce kept in state.TaskForces.Where(t => t.SideId == side.id && t.Convoy == null && Scripted(state, catalog, t)
                                                                       && !t.Ships.Any(s => Commander.RoleOf(state, catalog, s) is Commander.ShipRole.Landing or Commander.ShipRole.Ballistic)))
                    kept.TemplateId = BestMatch(state, catalog, side.id, kept.Ships)?.id;
                List<TaskForce> start = state.TaskForces.Where(t => t.SideId == side.id && !Scripted(state, catalog, t)).ToList();
                var pools = start.GroupBy(t => t.AtSea ? "sea:" + t.Id : t.PortId).ToList();
                // (The old groups go first: their names are free for the new ones.)
                foreach (TaskForce group in start)
                    state.TaskForces.Remove(group);
                foreach (var pool in pools)
                {
                    List<TaskForce> groups = pool.ToList();
                    List<Hull> ships = groups.SelectMany(t => t.Ships).ToList();
                    TaskForce SourceOf(Hull ship) => groups.First(t => t.Ships.Contains(ship));
                    ai.LastTemplate.TryGetValue(pool.Key, out string last);
                    var rng = new Random(Seed($"{SeedOf(state)}:{side.id}:start:{pool.Key}"));
                    List<Formation> formed = Form(state, catalog, side.id, ships, rng, ref last, capitals: true);
                    if (last != null && !pool.Key.StartsWith("sea:", StringComparison.Ordinal))
                        ai.LastTemplate[pool.Key] = last;
                    var made = new List<(TaskForce Group, TaskForce Source, GroupTemplateDefinition Template)>();
                    foreach (Formation formation in formed)
                    {
                        TaskForce source = SourceOf(formation.Ships[0]);
                        TaskForce group = NewGroup(state, catalog, source, formation.Ships);
                        group.TemplateId = formation.Template.id;
                        group.TemplateSize = formation.Size;
                        group.TemplateOdd = formation.Odd;
                        made.Add((group, source, formation.Template));
                    }
                    // (What no template takes sails alone, under her own name.)
                    foreach (Hull ship in ships.Where(s => !formed.Any(f => f.Ships.Contains(s))))
                    {
                        TaskForce alone = NewGroup(state, catalog, SourceOf(ship), new List<Hull> { ship });
                        alone.TemplateId = BestMatch(state, catalog, side.id, alone.Ships)?.id;
                        made.Add((alone, SourceOf(ship), null));
                    }
                    // (The names kept first, so that no numbered name takes one: a group led by its starting group's leader.)
                    // (A ship left alone keeps her starting group's name only if she was all of it: the Sovetskaya Gavan Brigade's Grisha
                    // left by its boats is named after herself, the Alfa Trial Boat stays so.)
                    foreach (var (group, source, _) in made.Where(m => m.Source.Ships[0] == m.Group.Ships[0] && (m.Group.Ships.Count > 1 || m.Source.Ships.Count == 1)))
                        group.Name = source.Name;
                    foreach (var (group, _, template) in made.Where(m => m.Group.Name == null))
                        group.Name = template == null ? group.Ships[0].Name : Name(state, catalog, template, side.id, group.Ships[0], group);
                }
            }
        }

        // A new group of `ships` where `source` was, as it was (in port or at sea, sailing since, from, in port since).
        private static TaskForce NewGroup(CampaignState state, IUnitCatalog catalog, TaskForce source, List<Hull> ships)
        {
            var group = new TaskForce
            {
                Id = state.NextId(),
                SideId = source.SideId,
                Nation = source.Nation,
                PortId = source.PortId,
                Position = source.Position,
                SailedAt = source.SailedAt,
                SailedFrom = source.SailedFrom,
                InPortSince = source.InPortSince,
                Rules = source.Rules,
                Emcon = source.Emcon,
                Ring = source.Ring,
            };
            group.Ships.AddRange(ships);
            group.SpeedKnots = Logistics.SpeedOf(group, catalog);
            group.Nation = Flags.OfTaskForce(state, catalog, group, source.Nation);
            state.TaskForces.Add(group);
            return group;
        }
    }
}
