using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // How the AI groups its ships (0.20: surface fleets of 2 to 8 ships by role and mission, 1-3 for
    // submarines, a capital ship group may have a submarine escort as part of the task force; a capital ship at the core
    // with its escorts, lone ships sailing to join a group that needs them, submarines in groups). By role (RoleOf):
    // - capital ships: carriers (Kiev, Orel, Moskva) and big ships (Kirov, Iowa: CapitalTonnes and more; 0.24.2: not the Slava nor the US cruisers, 10,000 t before);
    // - escorts: cruisers, destroyers and frigates; ASW escorts (the ASW role, or ASW their role by the mod's own ratings, 0.26), AAW escorts (AAW their role);
    // - patrol craft: under PatrolCraftTonnes (missile boats, corvettes: the Grisha and Petya too, not the Chengdu);
    // - submarines, nuclear or diesel; ballistic-missile boats aren't grouped (their bastion);
    // - landing ships (their groups: Commander.Invade; escorts sail with them for an invasion, EscortLeast to EscortMost,
    //   and leave them once back in port: Unescort; (rework B2) never a capital ship: a capital group covers a landing whole
    //   instead, CoverFor, AiTask's CoverLandingTask).
    // A group's kind follows from its ships (KindOf), with its size (Template):
    // - capital group, 5-8: 1-2 capital ships, an AAW escort, 2-4 ASW escorts, and a nuclear submarine if one is to hand;
    // - surface action group, 3-5 escorts; ASW group, 2-4 ASW escorts; patrol group, 2-4 patrol craft;
    // - submarines, 1-3 of a kind (nuclear with nuclear, diesel with diesel: the same pace, the same lanes).
    // Soviet and Chinese ships may sail together. Every ReorganiseHours, in each port, among its free groups there
    // (not landing groups, nor a campaign.json standing patrol's force, nor its ballistic boats):
    // 1. a ship that doesn't fit its group (patrol craft with escorts, a submarine with surface ships but a capital group's
    //    one nuclear escort, a third capital ship, one past the group's most) leaves it, alone (Loosen);
    // 2. capital groups take what they lack from lone ships and groups above their least: an AAW escort, ASW escorts, a
    //    nuclear submarine, then escorts up to their least (Complete);
    // 3. lone ships join a group of their kind with room there, the fullest first; else lone ships of a kind make a group
    //    together; groups under their least join another of their kind with room (Gather);
    // 4. lone surface ships with nothing to join there sail for a port where a group of their kind has room, the nearest
    //    within GatherNm (patrol craft PatrolGatherNm), MaxGathers a round (RegroupTask); patrol groups don't blockade
    //    (CommanderFront.Blockade) and (0.22 R4) keep near their base: coastal patrol, guards, threats near it (CoastalPatrols).
    // (Rework B1, package B: the AI's task force composition diversified) An AI side whose campaign has group templates
    // (campaign.json "groupTemplates": AI/GroupTemplates, which explains them) forms its groups by template instead: named kinds of its
    // navy (a Kiev group, a KPUG, a missile-boat screen...), a group keeping its template (TaskForce.TemplateId), KindOf its template's
    // kind (no longer collapsing: almost every escort was "ASW"); sizes drawn in the template's range, slots filled weighted, about 1 in
    // 5 groups with one odd ship, no repeat of a port's last template, names by the leader or the template's numbered name; its
    // starting groups re-formed (GroupTemplates.FormAtStart). LoosenToTemplate, CompleteToTemplate and GatherToTemplate replace
    // Loosen, Complete and Gather for it; Takes, SailToJoin and GroupName follow the template. The kinds above stay for a campaign
    // without templates and for the player's groups.
    internal sealed partial class Commander
    {
        public const double CapitalTonnes = 20000, PatrolCraftTonnes = 1200, GatherNm = 1500, PatrolGatherNm = 600;
        public const int MaxCapitals = 2, MaxAswEscorts = 4, MaxGathers = 3;

        internal enum ShipRole { Capital, Escort, PatrolCraft, Submarine, Ballistic, Landing, Auxiliary }

        internal enum GroupKind { Capital, SurfaceAction, Asw, Patrol, Submarine, Other }

        // Least and most ships of a kind of group.
        public static (int Least, int Most) Template(GroupKind kind)
        {
            switch (kind)
            {
                case GroupKind.Capital: return (5, 8);
                case GroupKind.SurfaceAction: return (3, 5);
                case GroupKind.Asw: return (2, 4);
                case GroupKind.Patrol: return (2, 4);
                case GroupKind.Submarine: return (1, 3);
                default: return (1, 8);
            }
        }

        internal ShipRole RoleOf(Hull ship) => RoleOf(_state, _catalog, ship);

        // A ship's role (0.22 R4: one rule for the doctrine, the AI's home and the AI's statistics, AiFronts.PatrolCraft; a
        // replenishment ship, campaign.json "replenishment", an auxiliary of none of the kinds: a Sacramento is no capital ship).
        internal static ShipRole RoleOf(CampaignState state, IUnitCatalog catalog, Hull ship) => RoleOf(state, catalog, ship.UnitIni);

        // (0.22 R4b: not a Hull made for each look) By the unit alone: a ship's role is its class's.
        internal static ShipRole RoleOf(CampaignState state, IUnitCatalog catalog, string unitIni)
        {
            ShipSpec spec = catalog.Ship(unitIni);
            if (state.Definition.ground.lift.TryGetValue(unitIni, out int lift) && lift > 0)
                return ShipRole.Landing;
            if (Sim.Replenishment.Carrier(state.Definition, unitIni))
                return ShipRole.Auxiliary;
            if (unitIni.Contains("_ssbn"))
                return ShipRole.Ballistic;
            if (catalog.IsSubmarine(unitIni))
                return ShipRole.Submarine;
            if (spec.HasRole("Carrier") || spec.HasRole("CVS") || spec.DisplacementT >= CapitalTonnes)
                return ShipRole.Capital;
            return spec.DisplacementT < PatrolCraftTonnes ? ShipRole.PatrolCraft : ShipRole.Escort;
        }

        private bool AswEscort(Hull ship) => RoleOf(ship) == ShipRole.Escort && AswShip(_catalog, ship);

        private bool AawEscort(Hull ship) => RoleOf(ship) == ShipRole.Escort && AawShip(_catalog, ship);

        // (0.26, own ratings: a ship's escort role is its best category if that is 3 or more) An ASW ship: the game's ASW role,
        // or ASW its role by the mod's own ratings (Ratings.RoleIs on UnitRatings.Built: its class as built, not what it has left, so groups stay as they are: its best category, RoleLeast (3) or more; the
        // game's ASW_Capability 5 or more before). An AAW ship: AAW its role so (the game's AAW_Capability 5 or more before).
        internal static bool AswShip(IUnitCatalog catalog, Hull ship) => catalog.Ship(ship.UnitIni).HasRole("ASW") || UnitRatings.Role(UnitRatings.Built(catalog, ship), 2);

        internal static bool AawShip(IUnitCatalog catalog, Hull ship) => UnitRatings.Role(UnitRatings.Built(catalog, ship), 0);

        // (0.26, own ratings: 5+ marks a strong escort the AI prefers) A strong escort in `category` (0 AAW, 2 ASW; null: its
        // best of the three) by the mod's own ratings, Ratings.StrongLeast (5) or more: taken first when a capital group completes
        // itself (Complete) and placed first when lone ships gather (Gather, SailToJoin), the source order kept among equals.
        internal static bool StrongEscort(IUnitCatalog catalog, Hull ship, int? category = null)
        {
            var (aaw, asuw, asw) = UnitRatings.Built(catalog, ship);
            int rating = category == 0 ? aaw : category == 2 ? asw : Math.Max(aaw, Math.Max(asuw, asw));
            return rating >= Ratings.StrongLeast;
        }

        private bool NuclearSub(Hull ship) => RoleOf(ship) == ShipRole.Submarine && _catalog.Ship(ship.UnitIni).Nuclear;

        internal GroupKind KindOf(TaskForce t) => KindOf(_state, _catalog, t);

        // A group's kind from its ships' roles (its auxiliaries aside; all auxiliaries: Other). (Rework B1: KindOf, the derived kind, no longer
        // collapses groups) An AI side's group formed by template: its template's kind (GroupTemplates.TemplateOf: the one it
        // keeps, else the best its ships match), a landing or ballistic group still Other; the roles' rule for the rest (the player's groups,
        // a campaign without templates, ships no template's core takes).
        internal static GroupKind KindOf(CampaignState state, IUnitCatalog catalog, TaskForce t)
        {
            List<Hull> ships = t.Ships.Where(s => RoleOf(state, catalog, s) != ShipRole.Auxiliary).ToList();
            List<ShipRole> roles = ships.Select(s => RoleOf(state, catalog, s)).ToList();
            if (roles.Count == 0 || roles.Contains(ShipRole.Landing) || roles.Contains(ShipRole.Ballistic))
                return GroupKind.Other;
            if (GroupTemplates.Templated(state, t.SideId) && GroupTemplates.TemplateOf(state, catalog, t) is GroupTemplateDefinition template)
                return GroupTemplates.KindOf(template);
            if (roles.Contains(ShipRole.Capital))
                return GroupKind.Capital;
            if (roles.All(r => r == ShipRole.Submarine))
                return GroupKind.Submarine;
            if (roles.All(r => r == ShipRole.PatrolCraft))
                return GroupKind.Patrol;
            List<Hull> escorts = ships.Where(s => RoleOf(state, catalog, s) == ShipRole.Escort).ToList();
            if (escorts.Count == 0)
                return roles.Contains(ShipRole.PatrolCraft) ? GroupKind.Patrol : GroupKind.Other;
            return escorts.All(s => AswShip(catalog, s)) ? GroupKind.Asw : GroupKind.SurfaceAction;
        }

        // A ship that fits a group of that kind (as one more of it: `group` its ships now).
        private bool Fits(GroupKind kind, List<Hull> group, Hull ship)
        {
            ShipRole role = RoleOf(ship);
            switch (kind)
            {
                case GroupKind.Capital:
                    return role == ShipRole.Escort && (!AswEscort(ship) || group.Count(AswEscort) < MaxAswEscorts)
                           || role == ShipRole.Capital && group.Count(s => RoleOf(s) == ShipRole.Capital) < MaxCapitals
                           || NuclearSub(ship) && !group.Any(s => RoleOf(s) == ShipRole.Submarine);
                case GroupKind.SurfaceAction:
                    return role == ShipRole.Escort;
                case GroupKind.Asw:
                    return AswEscort(ship);
                case GroupKind.Patrol:
                    return role == ShipRole.PatrolCraft;
                case GroupKind.Submarine:
                    Hull first = group.FirstOrDefault(s => RoleOf(s) == ShipRole.Submarine);
                    return role == ShipRole.Submarine && (first == null || NuclearSub(first) == NuclearSub(ship));
                default:
                    return false;
            }
        }

        // What a lone ship makes a group of (a lone escort: an ASW group if it is one, else a surface action group).
        private GroupKind KindFor(Hull ship)
        {
            switch (RoleOf(ship))
            {
                case ShipRole.Capital: return GroupKind.Capital;
                case ShipRole.PatrolCraft: return GroupKind.Patrol;
                case ShipRole.Submarine: return GroupKind.Submarine;
                case ShipRole.Escort: return AswEscort(ship) ? GroupKind.Asw : GroupKind.SurfaceAction;
                default: return GroupKind.Other;
            }
        }

        // A group ready to take `ship` (its kind, with room): a lone ship's group counts as the kind the ship makes.
        private bool Takes(TaskForce group, Hull ship)
        {
            // ((Rework B1) By template: a slot for it, or its one odd ship if it was drawn one, under the size drawn for it.)
            if (Templated(group.SideId))
                return TemplateOf(group) is GroupTemplateDefinition template
                       && GroupTemplates.Fits(_state, _catalog, template, group.Ships, ship, group.TemplateOdd && group.Ships.Count > 1, MostOf(group));
            GroupKind kind = group.Ships.Count == 1 ? KindFor(group.Ships[0]) : KindOf(group);
            // (Two lone escorts make a surface action group, whatever each would make alone.)
            if (group.Ships.Count == 1 && kind == GroupKind.Asw && !AswEscort(ship))
                kind = GroupKind.SurfaceAction;
            return group.Ships.Count < Template(kind).Most && Fits(kind, group.Ships, ship);
        }

        // Groups the doctrine may reorganise: in port with no task (not one waiting to fill for a lane or a blockade, nor a
        // depot's guard), not landing groups, standing patrols nor ballistic boats. ((Rework P: a beaten group stays there three
        // days, given no task) Nor a game master's beaten group resting in port (Rhythm.Resting): merged, its ships would sail with another
        // group within the three days.) (No disappearing units if the player has spotted them.) Nor, on a side
        // the game master runs, a group the player holds a contact, datum or spotter on: merged or split under another id, its ships could
        // leave (Cast.RemoveRefusal reads his holds by group id).
        private bool Organisable(SideAiState ai, TaskForce t) =>
            t.Ships.Count > 0 && !t.AtSea && t.Convoy == null && ai.TaskOf(t.Id) == null && !_guards.Contains(t.Id) && !Landing(t) && !Ballistic(t)
            && _state.Definition.patrols.All(p => p.force != t.Name) && !Resting(ai, t) && !HeldByHim(t)
            // (Nor a timed attack's arrival arm not yet sent at him: not made over before it sails.)
            && !AttackArrival(ai, t);

        private bool HeldByHim(TaskForce t)
        {
            if (ForPlayer || _state.PlayerSideId == null || !Rhythm.RunsFor(_state, t.SideId))
                return false;
            SideIntel intel = _state.IntelOf(_state.PlayerSideId);
            return intel.Contacts.ContainsKey(t.Id) || intel.Datums.ContainsKey(t.Id) || intel.Spotted.ContainsKey(t.Id);
        }

        // A landing group back in port with no task: its escorts leave it, a group of their own (the doctrine then sees to it).
        private void Unescort(SideAiState ai, TaskForce landing)
        {
            List<int> escorts = Enumerable.Range(0, landing.Ships.Count).Where(i => _invasions.LiftOf(landing.Ships[i]) == 0).ToList();
            if (escorts.Count == 0 || escorts.Count == landing.Ships.Count)
                return;
            TaskForce group = _orders.FormTaskForce(escorts.Select(i => (landing, i)).ToList(), null);
            if (group != null)
                NameGroup(group);
        }

        // The doctrine applied in every port (see above); lone ships with nothing to join sail later in the round, once the
        // depots' guards are known (Plan: SailToJoin). (Rework B1) An AI side with group templates: by template (LoosenToTemplate,
        // CompleteToTemplate, GatherToTemplate).
        private void Organise(SideView view, SideAiState ai)
        {
            foreach (TaskForce landing in Fleet(view).Where(t => !t.AtSea && Landing(t) && ai.TaskOf(t.Id) == null && !_guards.Contains(t.Id)).ToList())
                Unescort(ai, landing);
            bool templated = Templated(view.SideId);
            foreach (string port in Fleet(view).Where(t => Organisable(ai, t)).Select(t => t.PortId).Distinct().ToList())
            {
                List<TaskForce> Here() => _state.TaskForces.Where(t => t.SideId == view.SideId && t.PortId == port && Organisable(ai, t)).ToList();
                foreach (TaskForce group in Here())
                    if (templated)
                        LoosenToTemplate(group);
                    else
                        Loosen(group);
                foreach (TaskForce capital in Here().Where(t => KindOf(t) == GroupKind.Capital).OrderByDescending(t => t.Ships.Count))
                    if (templated)
                        CompleteToTemplate(capital, Here);
                    else
                        Complete(capital, Here);
                if (templated)
                    GatherToTemplate(ai, view.SideId, port, Here);
                else
                    Gather(Here);
            }
        }

        // ((1.0.1, game master takeover, package 3: a game master's group keeps its template;
        // regroup only to mend a group after losses, unseen) The doctrine of a side the game master owns, every ReorganiseHours, in each of its
        // ports he has not looked at within Cast.PortKeepHours (24 h: Rhythm.PortLookedLately), among the groups the doctrine may touch there
        // (Organisable: never one he holds a contact on):
        // - a group over its template's most lets the ships past it go, each alone (the only split);
        // - a group of two ships or more under its template's least takes lone ships of its own navy there that fit its template (Fits, up to its
        //   most), the lowest ids first, until it has its least; still short, it takes in whole another group of its template and navy there, short
        //   too, when all of its ships fit (the doctrine's own last step).
        // Nothing else: no loosening, no capital groups completed past their least, no new groups formed, no landing's escorts parted, no lone ship
        // sailing to join (SailToJoin is never called). An untemplated side: nothing.
        private void Mend(SideView view, SideAiState ai)
        {
            if (!Templated(view.SideId) || _rhythm == null)
                return;
            foreach (string port in Fleet(view).Where(t => Organisable(ai, t)).Select(t => t.PortId).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList())
            {
                if (_rhythm.PortLookedLately(_state.Base(port)))
                    continue;
                List<TaskForce> Here() => _state.TaskForces.Where(t => t.SideId == view.SideId && t.PortId == port && Organisable(ai, t)).ToList();
                bool SameNavy(TaskForce a, TaskForce b) => string.Equals(a.Nation ?? "", b.Nation ?? "", StringComparison.Ordinal);
                foreach (TaskForce group in Here().Where(t => t.Ships.Count > 1).ToList())
                    if (TemplateOf(group) is GroupTemplateDefinition template && group.Ships.Count > template.Most)
                        foreach (Hull ship in group.Ships.Skip(template.Most).ToList())
                            Alone(group, ship);
                foreach (TaskForce small in Here().Where(t => t.Ships.Count > 1 && t.Ships.Count < LeastOf(t)).OrderBy(t => t.Id).ToList())
                {
                    if (!_state.TaskForces.Contains(small) || !(TemplateOf(small) is GroupTemplateDefinition template))
                        continue;
                    foreach (TaskForce single in Here().Where(t => t != small && t.Ships.Count == 1 && SameNavy(t, small)).OrderBy(t => t.Id).ToList())
                    {
                        if (small.Ships.Count >= template.Least)
                            break;
                        if (GroupTemplates.Fits(_state, _catalog, template, small.Ships, single.Ships[0], false, template.Most))
                            _orders.MoveShips(new List<(TaskForce, int)> { (single, 0) }, small);
                    }
                    if (small.Ships.Count >= template.Least)
                        continue;
                    TaskForce other = Here().Where(t => t != small && t.Ships.Count > 1 && t.Ships.Count < LeastOf(t) && SameNavy(t, small) && TemplateOf(t)?.id == template.id
                                                        && t.Ships.Count + small.Ships.Count <= template.Most && AllFitTemplate(template, small, t))
                        .OrderByDescending(t => t.Ships.Count).ThenBy(t => t.Id).FirstOrDefault();
                    if (other != null)
                        _orders.MoveShips(Enumerable.Range(0, other.Ships.Count).Select(i => (other, i)).ToList(), small);
                }
            }
        }

        // --- (Rework B1) The doctrine by group template ------------------------------------------------------------------------------

        private bool Templated(string sideId) => GroupTemplates.Templated(_state, sideId);

        private GroupTemplateDefinition TemplateOf(TaskForce group) => GroupTemplates.TemplateOf(_state, _catalog, group);

        // How many ships a group fills to (by template: the size drawn for it; else its kind's most) and the fewest it is whole with.
        private int MostOf(TaskForce group) =>
            Templated(group.SideId) && TemplateOf(group) is GroupTemplateDefinition template ? GroupTemplates.Target(_state, group, template) : Template(KindOf(group)).Most;

        private int LeastOf(TaskForce group) =>
            Templated(group.SideId) && TemplateOf(group) is GroupTemplateDefinition template ? template.Least : Template(KindOf(group)).Least;

        // The draws of a round in a port (or for a group), seeded: the campaign, the side, what is drawn for, the hour.
        private Random Draws(string sideId, string what) => new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:{what}:{_state.Now:yyyyMMddHH}"));

        // A group keeps its template while it holds it (its core); one that lost it (its core sunk or sent off) takes the template its ships
        // match best, and its name with it (an older save's group, given one for the first time, keeps its name). Ships that fit no slot leave
        // it, alone, and those past its template's most; its one odd ship stays if it was drawn one. Its core leads it.
        private void LoosenToTemplate(TaskForce group)
        {
            if (!(TemplateOf(group) is GroupTemplateDefinition template))
                return;
            bool renamed = group.TemplateId != null && group.TemplateId != template.id;
            if (group.TemplateId != template.id)
            {
                group.TemplateId = template.id;
                group.TemplateSize = 0;
                group.TemplateOdd = false;
            }
            // ((A lone Yamagumo sailed on as "Escort Flotilla 4") One ship left is no group: named after herself, as a
            // ship left alone is (Alone), the template's number free again; but a campaign.json force of that one ship keeps its name.)
            if (group.Ships.Count == 1)
            {
                Hull ship = group.Ships[0];
                string own = string.IsNullOrWhiteSpace(ship.Name) ? _catalog.DisplayName(ship.UnitIni) : ship.Name;
                if (group.Name != own && !_state.Definition.forces.Any(f => f.name == group.Name && f.units.Sum(u => ForceDefinition.ParseUnit(u).Count) == 1))
                    _orders.Rename(group, own);
                return;
            }
            int[] slots = GroupTemplates.Match(_state, _catalog, template, group.Ships);
            var kept = new List<Hull>();
            for (int i = 0; i < group.Ships.Count; i++)
                if ((slots[i] >= 0 || SecondNavy(group, group.Ships[i])) && kept.Count < template.Most)
                    kept.Add(group.Ships[i]);
            if (group.TemplateOdd && kept.Count < template.Most
                && group.Ships.FirstOrDefault(s => !kept.Contains(s) && GroupTemplates.OddEligible(_state, _catalog, template, s)) is Hull odd)
                kept.Add(odd);
            foreach (Hull ship in group.Ships.Where(s => !kept.Contains(s)).ToList())
                Alone(group, ship);
            Lead(group, template);
            if (renamed)
                NameGroup(group);
        }

        // ((Fix: mixed groups dissolved in port) A ship the game master drew into the group as a second navy's (Cast.Mix:
        // made by the cast, under a navy other than the group's flag) counts as fitting the slot she took: her class is of her own navy's
        // templates, so the group's own template has no slot for her, and Loosen would send her off alone. Off for the tests' "fails with the
        // rule off" only.
        internal static bool KeepSecondNavy = true;

        private static bool SecondNavy(TaskForce group, Hull ship) =>
            KeepSecondNavy && ship.CastAdded && !string.IsNullOrEmpty(ship.Nation) && !string.IsNullOrEmpty(group.Nation) && ship.Nation != group.Nation;

        // A core ship leads it (the leader, whose station is the formation's centre: none of her own); the others keep their order (no
        // churn from one round to the next: the test RedGroupsStayPut).
        private void Lead(TaskForce group, GroupTemplateDefinition template)
        {
            if (group.Ships.Count < 2 || GroupTemplates.WeightIn(_state, _catalog, template.slots[0], group.Ships[0]) > 0)
                return;
            int[] slots = GroupTemplates.Match(_state, _catalog, template, group.Ships);
            int core = Array.IndexOf(slots, 0);
            if (core <= 0)
                return;
            Hull leader = group.Ships[core];
            group.Ships.RemoveAt(core);
            group.Ships.Insert(0, leader);
            group.Stations.Remove(leader.Id);
        }

        // A capital group takes what its template lacks, from lone ships first, then from groups above their least (never another capital
        // group): each slot to its least in order (its AAW escort, its ASW escorts...), then any slot up to the size drawn, then its odd
        // ship from the lone ones if it was drawn one; each pick weighted by its class's weight (a strong escort twice: the 0.26 preference).
        private void CompleteToTemplate(TaskForce capital, Func<List<TaskForce>> here)
        {
            if (!(TemplateOf(capital) is GroupTemplateDefinition template) || template.kind != "capital")
                return;
            Random rng = Draws(capital.SideId, $"complete:{capital.Id}");
            bool Take(Func<Hull, double> weight, bool odd = false)
            {
                if (capital.Ships.Count >= template.Most)
                    return false;
                var sources = here().Where(t => t != capital && KindOf(t) != GroupKind.Capital && (t.Ships.Count == 1 || !odd && t.Ships.Count > LeastOf(t)))
                    .OrderBy(t => t.Ships.Count == 1 ? 0 : 1).ThenByDescending(t => t.Ships.Count);
                var candidates = sources.SelectMany(t => t.Ships.Where(s => weight(s) > 0
                                                                            && (odd ? GroupTemplates.OddEligible(_state, _catalog, template, s)
                                                                                : GroupTemplates.Fits(_state, _catalog, template, capital.Ships, s, false, template.Most)))
                    .Select(s => (Source: t, Ship: s))).ToList();
                if (candidates.Count == 0)
                    return false;
                var (source, ship) = GroupTemplates.Pick(rng, candidates, c => weight(c.Ship));
                bool alone = capital.Ships.Count == 1;
                if (_orders.MoveShips(new List<(TaskForce, int)> { (source, source.Ships.IndexOf(ship)) }, capital) != null)
                    return false;
                if (alone)
                    NameGroup(capital);
                return true;
            }
            int In(int slot) => GroupTemplates.Match(_state, _catalog, template, capital.Ships).Count(s => s == slot);
            for (int slot = 1; slot < template.slots.Count; slot++)
            {
                GroupSlotDefinition wanted = template.slots[slot];
                while (In(slot) < wanted.Least)
                {
                    int before = In(slot);
                    if (!Take(s => GroupTemplates.WeightIn(_state, _catalog, wanted, s) > 0 ? GroupTemplates.PickWeight(_state, _catalog, template, s) : 0) || In(slot) == before)
                        break;
                }
            }
            while (capital.Ships.Count < GroupTemplates.Target(_state, capital, template) && Take(s => GroupTemplates.PickWeight(_state, _catalog, template, s)))
            {
            }
            if (capital.TemplateOdd && capital.Ships.Count >= 2 && GroupTemplates.Match(_state, _catalog, template, capital.Ships).All(s => s >= 0))
                Take(s => StrongEscort(_catalog, s) ? 2 : 1, odd: true);
            Lead(capital, template);
        }

        // Lone ships join a group with room there (under the size drawn for it; the fullest first, capital groups last); the lone ships left
        // form new groups by template (GroupTemplates.Form: the port's last template avoided); groups under their template's
        // least join another of their template there with room.
        private void GatherToTemplate(SideAiState ai, string sideId, string port, Func<List<TaskForce>> here)
        {
            foreach (TaskForce single in here().Where(t => t.Ships.Count == 1 && RoleOf(t.Ships[0]) != ShipRole.Capital)
                         .OrderBy(t => RoleOf(t.Ships[0]) == ShipRole.Escort && StrongEscort(_catalog, t.Ships[0]) ? 0 : 1).ToList())
            {
                if (!_state.TaskForces.Contains(single) || single.Ships.Count != 1)
                    continue;
                Hull ship = single.Ships[0];
                TaskForce group = here().Where(t => t != single && t.Ships.Count > 1 && Takes(t, ship))
                    .OrderBy(t => KindOf(t) == GroupKind.Capital ? 1 : 0).ThenByDescending(t => t.Ships.Count).FirstOrDefault();
                if (group != null)
                    _orders.MoveShips(new List<(TaskForce, int)> { (single, 0) }, group);
            }
            List<TaskForce> singles = here().Where(t => t.Ships.Count == 1 && RoleOf(t.Ships[0]) != ShipRole.Capital).ToList();
            ai.LastTemplate.TryGetValue(port, out string last);
            string before = last;
            List<GroupTemplates.Formation> formed = GroupTemplates.Form(_state, _catalog, sideId, singles.Select(t => t.Ships[0]).ToList(), Draws(sideId, "form:" + port), ref last, capitals: false);
            foreach (GroupTemplates.Formation formation in formed)
            {
                List<(TaskForce, int)> ships = formation.Ships.Select(s => (singles.First(t => t.Ships.Count == 1 && t.Ships[0] == s), 0)).ToList();
                if (_orders.FormTaskForce(ships, null) is TaskForce group)
                {
                    group.TemplateId = formation.Template.id;
                    group.TemplateSize = formation.Size;
                    group.TemplateOdd = formation.Odd;
                    NameGroup(group);
                }
            }
            if (last != before)
                ai.LastTemplate[port] = last;
            // (A lone ship nothing could be formed round joins a group there with room up to its template's most, the smallest first,
            // rather than wait alone: a lone ship sails on no mission, Commander.Sortie.)
            // (Not an auxiliary: a lone replenishment ship stays with the port she supplies.)
            foreach (TaskForce single in here().Where(t => t.Ships.Count == 1 && RoleOf(t.Ships[0]) is not (ShipRole.Capital or ShipRole.Auxiliary)).ToList())
            {
                // (In a slot first, else as a group's one odd ship (OddEligible), which it then counts as drawn.)
                Hull ship = single.Ships[0];
                TaskForce Room(bool odd) => here().Where(t => t != single && t.Ships.Count > 1 && TemplateOf(t) is GroupTemplateDefinition template
                                                              && GroupTemplates.Fits(_state, _catalog, template, t.Ships, ship, odd, template.Most))
                    .OrderBy(t => KindOf(t) == GroupKind.Capital ? 1 : 0).ThenBy(t => t.Ships.Count).FirstOrDefault();
                TaskForce group = Room(false);
                bool asOdd = group == null && (group = Room(true)) != null;
                if (group != null && _orders.MoveShips(new List<(TaskForce, int)> { (single, 0) }, group) == null && asOdd)
                    group.TemplateOdd = true;
            }
            foreach (TaskForce small in here().Where(t => t.Ships.Count > 1 && t.Ships.Count < LeastOf(t)).OrderBy(t => t.Ships.Count).ToList())
            {
                if (!_state.TaskForces.Contains(small) || !(TemplateOf(small) is GroupTemplateDefinition template))
                    continue;
                TaskForce into = here().Where(t => t != small && t.Ships.Count > 1 && TemplateOf(t)?.id == template.id
                                                   && t.Ships.Count + small.Ships.Count <= template.Most && AllFitTemplate(template, t, small))
                    .OrderByDescending(t => t.Ships.Count).FirstOrDefault();
                if (into != null)
                    _orders.MoveShips(Enumerable.Range(0, small.Ships.Count).Select(i => (small, i)).ToList(), into);
            }
        }

        // All of `small`'s ships fit `into` by its template (one after the other; its odd ship if it was drawn one).
        private bool AllFitTemplate(GroupTemplateDefinition template, TaskForce into, TaskForce small)
        {
            var group = new List<Hull>(into.Ships);
            foreach (Hull ship in small.Ships)
            {
                if (!GroupTemplates.Fits(_state, _catalog, template, group, ship, into.TemplateOdd, template.Most))
                    return false;
                group.Add(ship);
            }
            return true;
        }

        // Ships that don't fit their group leave it, each alone (the group keeps what fits, in order, up to its most).
        private void Loosen(TaskForce group)
        {
            GroupKind kind = KindOf(group);
            if (kind == GroupKind.Other || group.Ships.Count == 1)
                return;
            var kept = new List<Hull>();
            var loose = new List<Hull>();
            // (A capital group keeps its capital ships first, then escorts, then its submarine.)
            foreach (Hull ship in group.Ships.OrderBy(s => RoleOf(s) == ShipRole.Capital ? 0 : RoleOf(s) == ShipRole.Escort ? 1 : 2))
            {
                if (kept.Count < Template(kind).Most && Fits(kind, kept, ship))
                    kept.Add(ship);
                else
                    loose.Add(ship);
            }
            foreach (Hull ship in loose)
                Alone(group, ship);
        }

        // A ship out of its group, alone in port (named after it, as a new ship from the yards).
        private TaskForce Alone(TaskForce group, Hull ship)
        {
            int index = group.Ships.IndexOf(ship);
            return index < 0 ? null : _orders.FormTaskForce(new List<(TaskForce, int)> { (group, index) }, ship.Name);
        }

        // A capital group takes what it lacks, from lone ships first, then from groups above their least (never another
        // capital group): an AAW escort, two ASW escorts, a nuclear submarine, then escorts up to its least.
        private void Complete(TaskForce capital, Func<List<TaskForce>> here)
        {
            // ((0.26, own ratings: 5+ marks a strong escort the AI prefers) A strong one first (StrongEscort in `category`:
            // its AAW for the AAW escort, its ASW for the ASW ones, its best for the others), else as before: the first that fits.)
            bool Take(Func<Hull, bool> wanted, int? category = null, bool escort = true)
            {
                if (capital.Ships.Count >= Template(GroupKind.Capital).Most)
                    return false;
                var sources = here().Where(t => t != capital && KindOf(t) != GroupKind.Capital
                                                && (t.Ships.Count == 1 || t.Ships.Count > Template(KindOf(t)).Least))
                    .OrderBy(t => t.Ships.Count == 1 ? 0 : 1).ThenByDescending(t => t.Ships.Count);
                var candidates = sources.SelectMany(t => t.Ships.Where(s => wanted(s) && Fits(GroupKind.Capital, capital.Ships, s)).Select(s => (Source: t, Ship: s))).ToList();
                if (candidates.Count == 0)
                    return false;
                var (source, ship) = escort ? candidates.OrderBy(c => StrongEscort(_catalog, c.Ship, category) ? 0 : 1).First() : candidates[0];
                bool alone = capital.Ships.Count == 1;
                if (_orders.MoveShips(new List<(TaskForce, int)> { (source, source.Ships.IndexOf(ship)) }, capital) != null)
                    return false;
                if (alone)
                    NameGroup(capital);
                return true;
            }
            if (!capital.Ships.Any(AawEscort))
                Take(AawEscort, 0);
            while (capital.Ships.Count(AswEscort) < 2 && Take(AswEscort, 2))
            {
            }
            if (!capital.Ships.Any(s => RoleOf(s) == ShipRole.Submarine))
                Take(NuclearSub, escort: false);
            while (capital.Ships.Count < Template(GroupKind.Capital).Least && Take(s => RoleOf(s) == ShipRole.Escort))
            {
            }
        }

        // Lone ships join a group with room there (the fullest first; else lone ships of a kind together); groups under
        // their least join another of their kind with room.
        private void Gather(Func<List<TaskForce>> here)
        {
            // ((0.26, own ratings) Strong escorts first, StrongEscort: they take the room there is.)
            foreach (TaskForce single in here().Where(t => t.Ships.Count == 1 && KindFor(t.Ships[0]) != GroupKind.Capital)
                         .OrderBy(t => RoleOf(t.Ships[0]) == ShipRole.Escort && StrongEscort(_catalog, t.Ships[0]) ? 0 : 1).ToList())
            {
                if (!_state.TaskForces.Contains(single) || single.Ships.Count != 1)
                    continue;
                Hull ship = single.Ships[0];
                TaskForce group = here().Where(t => t != single && t.Ships.Count > 1 && Takes(t, ship))
                                      .OrderBy(t => KindOf(t) == GroupKind.Capital ? 1 : 0).ThenByDescending(t => t.Ships.Count).FirstOrDefault()
                                  ?? here().FirstOrDefault(t => t != single && t.Ships.Count == 1 && Takes(t, ship));
                if (group == null)
                    continue;
                bool alone = group.Ships.Count == 1;
                if (_orders.MoveShips(new List<(TaskForce, int)> { (single, 0) }, group) == null && alone)
                    NameGroup(group);
            }
            foreach (TaskForce small in here().Where(t => t.Ships.Count > 1 && t.Ships.Count < Template(KindOf(t)).Least).OrderBy(t => t.Ships.Count).ToList())
            {
                if (!_state.TaskForces.Contains(small))
                    continue;
                GroupKind kind = KindOf(small);
                TaskForce into = here().Where(t => t != small && KindOf(t) == kind && t.Ships.Count + small.Ships.Count <= Template(kind).Most && AllFit(kind, t, small))
                    .OrderByDescending(t => t.Ships.Count).FirstOrDefault();
                if (into != null)
                    _orders.MoveShips(Enumerable.Range(0, small.Ships.Count).Select(i => (small, i)).ToList(), into);
            }
        }

        // All of `small`'s ships fit `into` (one after the other).
        private bool AllFit(GroupKind kind, TaskForce into, TaskForce small)
        {
            var group = new List<Hull>(into.Ships);
            foreach (Hull ship in small.Ships)
            {
                if (!Fits(kind, group, ship))
                    return false;
                group.Add(ship);
            }
            return true;
        }

        // Lone surface ships with nothing to join in their port sail for the nearest port where a group of their kind has
        // room, counting those already sailing to it (a capital group lacking escorts first, a lone capital ship too), within
        // GatherNm (patrol craft: PatrolGatherNm), if it can get there (CanReach), MaxGathers a round.
        private void SailToJoin(SideView view, SideAiState ai)
        {
            int sent = 0;
            // (Not from a port where landing ships wait: they are its escort for their next invasion.)
            foreach (TaskForce single in Fleet(view).Where(t => t.Ships.Count == 1 && Organisable(ai, t) && RoleOf(t.Ships[0]) is ShipRole.Escort or ShipRole.PatrolCraft
                         && !Fleet(view).Any(l => !l.AtSea && l.PortId == t.PortId && Landing(l)))
                         .OrderBy(t => RoleOf(t.Ships[0]) == ShipRole.Escort && StrongEscort(_catalog, t.Ships[0]) ? 0 : 1).ToList())
            {
                if (sent >= MaxGathers)
                    return;
                Hull ship = single.Ships[0];
                GeoPoint at = _state.Position(_state.Base(single.PortId));
                double reach = RoleOf(ship) == ShipRole.PatrolCraft ? PatrolGatherNm : GatherNm;
                // ((Rework B1) By template: under the size drawn for it, a capital group under its template's least first.)
                TaskForce group = Fleet(view).Where(t => t != single && !t.AtSea && t.PortId != single.PortId && Organisable(ai, t) && Takes(t, ship)
                                                         && t.Ships.Count + ai.Tasks.OfType<RegroupTask>().Count(r => r.GroupId == t.Id) < MostOf(t)
                                                         && (t.Ships.Count > 1 || KindOf(t) == GroupKind.Capital || t.Id < single.Id) && CanReach(view, single, _state.Position(_state.Base(t.PortId)))
                                                         && GeoPoint.DistanceNm(_state.Position(_state.Base(t.PortId)), at) <= reach)
                    .OrderBy(t => KindOf(t) == GroupKind.Capital && t.Ships.Count < LeastOf(t) ? 0 : 1)
                    .ThenBy(t => GeoPoint.DistanceNm(_state.Position(_state.Base(t.PortId)), at)).FirstOrDefault();
                if (group == null)
                    continue;
                Assign(ai, new RegroupTask { MoverId = single.Id, PortId = group.PortId, GroupId = group.Id });
                sent++;
            }
        }

        // A group named after its first ship ("Frunze Group"). (Rework B1) By template: its leader's name in the template's
        // style if she has one ("Kiev Group"), else the template's numbered name ("KPUG-2").
        private string GroupName(TaskForce group)
        {
            if (Templated(group.SideId) && TemplateOf(group) is GroupTemplateDefinition template)
                return GroupTemplates.Name(_state, _catalog, template, group.SideId, GroupTemplates.Ordered(_state, _catalog, template, group.Ships)[0], group);
            return $"{(string.IsNullOrEmpty(group.Ships[0].Name) ? _catalog.DisplayName(group.Ships[0].UnitIni) : group.Ships[0].Name)} Group";
        }

        // A group the doctrine just made named (GroupName); (rework B1) by template, the template it matches given it first if it had none.
        private void NameGroup(TaskForce group)
        {
            if (group.TemplateId == null && Templated(group.SideId) && TemplateOf(group) is GroupTemplateDefinition template)
                group.TemplateId = template.id;
            _orders.Rename(group, GroupName(group));
        }

        // A landing group's escort (0.20: escorted by 5 to 9 ships): a free group of
        // its port joins it, up to EscortMost escorts in all (its ASW and AAW escorts first; never its submarines; the rest
        // stay a group of their own); `most` of them at most (0.22: the escort the defence calls for, Commander.Invade).
        // (Rework B2, package B: landings no longer take capital ships; a capital group covers a landing as a whole group.)
        // Never a capital ship: the escorts come from surface action and ASW groups and lone escorts (Commander.Invade never hands it a
        // capital group; a capital ship in another group stays there all the same); a capital group covers the landing instead
        // (CoverLandingTask). Its AAW escorts by the templates' rule (GroupTemplates.AawEscort: AAW 5+ as built, B1;
        // not the 0.26 role rule, AAW its best rating), its ASW escorts by the 0.26 role rule (AswEscort), as the templates' "asw" slots.
        private void EscortLanding(TaskForce escort, TaskForce landing, int most = EscortMost)
        {
            int room = Math.Min(most, EscortMost - landing.Ships.Count(s => _invasions.LiftOf(s) == 0));
            List<Hull> chosen = escort.Ships.Where(s => !_catalog.IsSubmarine(s.UnitIni) && RoleOf(s) != ShipRole.Capital)
                .OrderBy(s => AswEscort(s) || GroupTemplates.AawEscort(_state, _catalog, s) ? 0 : 1).Take(Math.Max(0, room)).ToList();
            _orders.MoveShips(chosen.Select(s => (escort, escort.Ships.IndexOf(s))).ToList(), landing);
        }

        // (Rework B2) A group holding a capital ship (a capital group, a lone capital ship, an older save's landing group escorted by one).
        private bool HoldsCapital(TaskForce t) => t.Ships.Any(s => RoleOf(s) == ShipRole.Capital);

        // (Rework B2: a free capital group in or near the port is assigned to cover the landing) The capital group to cover a landing
        // sailing from `portId`: fit to go on a mission (Sortie: with MinCapitalEscorts escorts; a lone capital ship covers nothing, 0.24.1
        // B4), one ready to sail in that port among those Invade may take there (`free`: free, or a northern depot's guard, which went with
        // a landing before too; never a southern one's, N15) first, the most ships first; else one free (Free: not a
        // depot's guard, nor on a task but a patrol, a box or a station) in another of its ports within CoverNearNm, ready to sail
        // (AiTask.ReadyToSail), that can sail there (CanReach), the nearest first: it sails once the landing does and catches it up
        // (Missions.Follow). Null: none.
        public const double CoverNearNm = 300;

        private TaskForce CoverFor(SideView view, SideAiState ai, AiContext context, string portId, List<TaskForce> free)
        {
            TaskForce here = free.Where(t => _state.TaskForces.Contains(t) && HoldsCapital(t) && Sortie(t))
                .OrderByDescending(t => t.Ships.Count).ThenBy(t => t.Id).FirstOrDefault();
            if (here != null)
                return here;
            GeoPoint port = _state.Position(_state.Base(portId));
            return Fleet(view).Where(t => !t.AtSea && t.PortId != portId && HoldsCapital(t) && Sortie(t) && Free(ai, t)
                                          && GeoPoint.DistanceNm(t.Position, port) <= CoverNearNm && AiTask.ReadyToSail(context, t) && CanReach(view, t, port))
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, port)).ThenBy(t => t.Id).FirstOrDefault();
        }
    }
}
