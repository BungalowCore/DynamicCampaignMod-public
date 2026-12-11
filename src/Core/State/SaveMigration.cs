using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // ((1.0.1 package 7, M2: else every 1.0 save of Hold the Gap / Red Storm Rising would be refused) A save of an older map of the campaign,
    // read as the campaign is now, by campaign.json's own word for what left it:
    // - "removedBases" { "<old base>": "<where its own go>" }: the base gone (Rønne, Gdynia, Liepāja, Świnoujście in the 1972 campaigns). Its own
    //   are rehomed: groups based or bound there, hulls homed or refitting there, squadrons based there go to the base named (as the new data moves
    //   them: Kaliningrad, Copenhagen), or, that one not held by their side, to their side's nearest port or naval base; a group in port there is
    //   moved into the new port. (Only homes and ports are rewritten so. A mission, order or flight aimed at the
    //   base is cancelled, never turned on the base its own went to (a red strike on Rønne is no strike on Copenhagen): an order or mission held
    //   in a field is dropped, its group stopped where it is, its flight sent home; an entry of a list or a dictionary naming the base goes (its
    //   ownership, stocks, defenders, sightings, depots, windows, every order, landing, Admiralty order or operation, AI task, intel report or
    //   effect aimed at it); any other lone field naming it is cleared.) An airfield whose port it was is served as the new data says
    //   (BaseDefinition.port, read from the definition: nothing to do).
    //   ((1.0.2) Airfields too: Rønne Airport, Babie Doły and Peenemünde, each named to the airfield its squadrons went to (Chkalovsk; Rønne
    //   Airport to the nearest field of its side). A squadron arriving where its side has one of its type is folded into it (the Volksmarine
    //   Fighters into the Polish Coastal Fighters). An airfield named, not held by their side: the side's nearest airfield, not a port. A
    //   flight landing there or rebasing there is bound for the new field instead (its LandingBaseId and RebaseOrder.ToId are homes: it is
    //   coming home, not striking), a stop there on its way skipped (a flight waiting at that stop sent home).)
    //   ((1.0.3) Nothing left there of any kind: battalions ashore go where its own went (they were dropped), and the land war's divisions sailing
    //   from or for it, their troop convoys and landed divisions waiting there sail from and for that base; its threats and boosts dropped.)
    //   ((1.0.3: both Rønne bases back in) Rønne and Rønne Airport are on the map again and out of "removedBases": a save that
    //   lost them (1.0.1, 1.0.2) gets them back through StateFactory.AddMissingBases, held as a new campaign holds them, the airfield by its
    //   port's holder.)
    // - "removedUnits" ["<unit ini>", ...]: classes taken out of the campaign (the Delta IIIs of East Asia and Red Tide): their hulls taken off the
    //   map, a group left empty gone with its tasks and out of a contact waiting to be fought.
    // One line told to the player's side. Bases the save never had are still added by StateFactory.AddMissingBases as before. A base missing from
    // the campaign and not in "removedBases" still refuses the save (CampaignSave.Read).
    internal static class SaveMigration
    {
        // What was done, for the player's line; null when the save needed nothing.
        public static string Migrate(CampaignState state, CampaignDefinition definition)
        {
            var removed = (definition.removedBases ?? new Dictionary<string, string>())
                .Where(r => state.BaseOwner.ContainsKey(r.Key) && definition.Base(r.Key) == null).ToDictionary(r => r.Key, r => r.Value);
            var units = new HashSet<string>(definition.removedUnits ?? new List<string>());
            int hullsGone = 0, groupsGone = 0;
            var notes = new List<string>();
            if (removed.Count > 0)
            {
                var owners = removed.Keys.ToDictionary(id => id, id => state.BaseOwner[id]);
                state.Definition = definition;
                string Replacement(string gone, string side)
                {
                    string named = removed[gone];
                    if (definition.Base(named) is BaseDefinition b && (side == null || state.OwnerOf(b.id) == side || !state.BaseOwner.ContainsKey(b.id) && b.side == side))
                        return named;
                    // ((1.0.2) An airfield gone to an airfield: that one not held by their side, the side's nearest airfield.)
                    bool field = definition.Base(named)?.kind == BaseKind.AirBase;
                    return definition.bases.Where(x => (x.kind == BaseKind.AirBase) == field && (side == null || state.OwnerOf(x.id) == side))
                        .OrderBy(x => GeoPoint.DistanceNm(new GeoPoint(x.lat, x.lon), definition.Base(named) is BaseDefinition n ? new GeoPoint(n.lat, n.lon) : new GeoPoint(x.lat, x.lon)))
                        .Select(x => x.id).FirstOrDefault() ?? named;
                }
                // Its own rehomed first: groups, their hulls, squadrons, refits.
                foreach (TaskForce group in state.TaskForces)
                {
                    foreach (Hull hull in group.Ships)
                    {
                        if (hull.HomeId != null && removed.ContainsKey(hull.HomeId))
                            hull.HomeId = Replacement(hull.HomeId, group.SideId);
                        if (hull.RefitPort != null && removed.ContainsKey(hull.RefitPort))
                            hull.RefitPort = Replacement(hull.RefitPort, group.SideId);
                    }
                    if (group.PortId != null && removed.ContainsKey(group.PortId))
                    {
                        group.PortId = Replacement(group.PortId, group.SideId);
                        if (definition.Base(group.PortId) is BaseDefinition port)
                            group.Position = new GeoPoint(port.lat, port.lon);
                        group.Route.Clear();
                    }
                    if (group.DestinationPortId != null && removed.ContainsKey(group.DestinationPortId))
                        group.DestinationPortId = Replacement(group.DestinationPortId, group.SideId);
                    if (group.SailedFrom != null && removed.ContainsKey(group.SailedFrom))
                        group.SailedFrom = Replacement(group.SailedFrom, group.SideId);
                }
                var arrived = state.Squadrons.Where(s => s.BaseId != null && removed.ContainsKey(s.BaseId)).ToList();
                foreach (Squadron squadron in arrived)
                    squadron.BaseId = definition.ColocatedAirfield(definition.Base(Replacement(squadron.BaseId, squadron.SideId)))?.id ?? Replacement(squadron.BaseId, squadron.SideId);
                // ((1.0.2: merge at Chkalovsk) One squadron a type at a base, either side's: a squadron rehomed where its side already has
                // one holding a type of its is folded into it (SquadronRule.Fold: aircraft with their flags, flights, orders and tasks follow). The
                // field's own keeps its name; between two arrivals, the one the new data still has (the Volksmarine Fighters into the Polish Coastal
                // Fighters at Chkalovsk).)
                bool Named(Squadron s) => definition.forces.Any(f => f.type == ForceType.Air && f.name == s.Name && f.side == s.SideId);
                foreach (Squadron squadron in arrived)
                {
                    if (!state.Squadrons.Contains(squadron) || !Sim.SquadronRule.Pooled(state, squadron) || squadron.Airframes.Count == 0)
                        continue;
                    var types = new HashSet<string>(squadron.Airframes.Select(a => a.UnitIni));
                    Squadron into = state.Squadrons.Where(o => o != squadron && o.BaseId == squadron.BaseId && o.SideId == squadron.SideId && Sim.SquadronRule.Pooled(state, o)
                                                               && o.Airframes.Any(a => types.Contains(a.UnitIni)))
                        .OrderBy(o => arrived.Contains(o) ? 1 : 0).ThenBy(o => Named(o) ? 0 : 1).ThenByDescending(o => o.Airframes.Count).ThenBy(o => o.Id).FirstOrDefault();
                    if (into == null)
                        continue;
                    if (arrived.Contains(into) && Named(squadron) && !Named(into))
                        Sim.SquadronRule.Fold(state, into, squadron);
                    else
                        Sim.SquadronRule.Fold(state, squadron, into);
                }
                // ((1.0.3: units left at a removed base after 1.0.2) Nothing of a side left at
                // a removed base, whatever it is: its battalions ashore there (GroundUnit.BaseId; the walk below dropped them as "aimed at" it, the
                // troops gone) go ashore where its own went, as its squadrons do; the land war's divisions marching to sail from it or sailing for it,
                // their troop convoys and the divisions those landed there (FrontState, which the walk leaves alone for its rail nodes) sail from and
                // for where its own went too; its warnings and supply boosts in the land war go with it.
                foreach (GroundUnit unit in state.GroundUnits.Where(g => g.BaseId != null && removed.ContainsKey(g.BaseId)))
                    unit.BaseId = Replacement(unit.BaseId, unit.SideId ?? owners[unit.BaseId]);
                if (state.Fronts is FrontState fronts)
                {
                    string Moved(string id, string side) => id != null && removed.ContainsKey(id) ? Replacement(id, side ?? owners[id]) : id;
                    foreach (DivisionState division in fronts.Divisions)
                    {
                        division.SailFrom = Moved(division.SailFrom, division.SideId);
                        division.SailTo = Moved(division.SailTo, division.SideId);
                    }
                    foreach (DivisionVoyage voyage in fronts.Voyages)
                    {
                        voyage.FromBaseId = Moved(voyage.FromBaseId, voyage.Division?.SideId);
                        voyage.ToBaseId = Moved(voyage.ToBaseId, voyage.Division?.SideId);
                    }
                    foreach (FrontReinforcementState pool in fronts.Reinforcements.Values)
                    {
                        // (A convoy's side: its group's; a landed division's: the base's holder in the save.)
                        foreach (TroopConvoyRecord convoy in pool.Underway)
                            convoy.ToBaseId = Moved(convoy.ToBaseId, state.TaskForces.FirstOrDefault(t => t.Id == convoy.GroupId)?.SideId);
                        foreach (TroopCredit credit in pool.Credits)
                            credit.BaseId = Moved(credit.BaseId, null);
                    }
                    fronts.Threats.RemoveAll(t => t.BaseId != null && removed.ContainsKey(t.BaseId));
                    fronts.Boosts.RemoveAll(b => b.BaseId != null && removed.ContainsKey(b.BaseId));
                }
                // Then everything else naming them: dropped (a list's entry, a dictionary's key, an order or mission held in a field), a home or
                // port field rewritten to where its own went, any other lone field cleared.
                var cancelled = new List<Mover>();
                // (A contact waiting to be fought at one: no contact.)
                if (Aims(state.PendingEngagement, removed) || Aims(state.PendingEngagement?.Landing, removed))
                    state.PendingEngagement = null;
                Scrub(state, removed, owners, Replacement, new HashSet<object>(SameObject.Instance), cancelled);
                // A group or flight whose mission was aimed at one: the group stops where it is; the flight heads home (its squadron's field; a
                // carrier's flight her deck, AirOperations' returning rules).
                foreach (Mover mover in cancelled.Distinct(SameObject.Instance).Cast<Mover>())
                {
                    mover.Route.Clear();
                    if (mover is Flight flight && state.Flights.Contains(flight))
                    {
                        flight.Returning = true;
                        flight.ReturnReason = "its target gone from the map";
                        if (flight.CarrierHullId == 0 && state.Squadron(flight.SquadronId)?.BaseId is string home && definition.Base(home) is BaseDefinition field)
                        {
                            flight.LandingBaseId = home;
                            flight.Route.Add(new RoutePoint { Point = new GeoPoint(field.lat, field.lon) });
                        }
                    }
                }
                foreach (string id in removed.Keys)
                    state.BaseOwner.Remove(id);
                notes.Add($"{string.Join(", ", removed.Keys.Select(id => NameOf(id)))} no longer on the map: what was based there is now at "
                          + string.Join(", ", removed.Values.Distinct().Select(id => definition.Base(id)?.name ?? id))
                          + (cancelled.Count > 0 ? $"; {cancelled.Distinct(SameObject.Instance).Count()} mission{(cancelled.Distinct(SameObject.Instance).Count() == 1 ? "" : "s")} aimed there cancelled" : ""));
            }
            if (units.Count > 0)
            {
                var gone = new List<TaskForce>();
                foreach (TaskForce group in state.TaskForces.ToList())
                {
                    int had = group.Ships.Count;
                    hullsGone += group.Ships.RemoveAll(h => units.Contains(h.UnitIni));
                    if (had > 0 && group.Ships.Count == 0)
                    {
                        state.TaskForces.Remove(group);
                        gone.Add(group);
                        groupsGone++;
                        foreach (AI.SideAiState ai in state.AiSides.Values)
                            ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
                    }
                }
                // (Out of a contact waiting to be fought too; a contact left with none of its own is no contact.)
                if (state.PendingEngagement is Engagement pending && gone.Count > 0)
                {
                    pending.Contacts.RemoveAll(m => m is TaskForce t && gone.Contains(t));
                    pending.Linked.RemoveAll(id => gone.Any(t => t.Id == id));
                    if (pending.Contacts.Count == 0)
                        state.PendingEngagement = null;
                }
                if (hullsGone > 0)
                    notes.Add($"{hullsGone} ship{(hullsGone == 1 ? "" : "s")} of a class taken out of the campaign removed{(groupsGone > 0 ? $" ({groupsGone} group{(groupsGone == 1 ? "" : "s")})" : "")}");
            }
            return notes.Count == 0 ? null : "This save is of an older map of the campaign: " + string.Join("; ", notes) + ".";
        }

        private static string NameOf(string id) => id switch
        {
            "bornholm" => "Rønne",
            "liepaja" => "Liepāja",
            "swinoujscie" => "Świnoujście",
            "gdynia" => "Gdynia",
            "ronne_field" => "Rønne Airport",
            "babie_doly" => "Babie Doły",
            "peenemunde" => "Peenemünde",
            _ => id,
        };

        private static readonly Assembly Mod = typeof(CampaignState).Assembly;

        // The walk: every object of the mod's types reachable from the state, once. A dictionary keyed by a removed id loses that key, and one
        // whose value aims at one loses that entry; a list or set loses each string that is one, and each entry of the mod's types aimed at one
        // (an order, a task, a report, a sighting, an effect: it goes); an order or mission held in a field and aimed at one is dropped (its
        // mover, a group or flight, in `cancelled`); a home or port field naming one is rewritten to where its own went; any other is cleared.
        private static void Scrub(object node, Dictionary<string, string> removed, Dictionary<string, string> owners, Func<string, string, string> replacement, HashSet<object> seen,
                                  List<Mover> cancelled)
        {
            // (Not the land war's state: its rail nodes share ids with bases, Gdynia's among them, and keep their city.)
            if (node == null || node is string || node is CampaignDefinition || node is FrontState || node.GetType().IsPrimitive || node.GetType().IsEnum || !seen.Add(node))
                return;
            if (node is IDictionary dict)
            {
                foreach (object key in dict.Keys.Cast<object>().ToList())
                    if (key is string k && removed.ContainsKey(k) || Aims(dict[key], removed) && !Kept(dict[key]))
                        dict.Remove(key);
                foreach (object value in dict.Values.Cast<object>().ToList())
                    Scrub(value, removed, owners, replacement, seen, cancelled);
                return;
            }
            if (node is IList list)
            {
                if (!list.IsFixedSize)
                    for (int i = list.Count - 1; i >= 0; i--)
                        if (list[i] is string s ? removed.ContainsKey(s) : Aims(list[i], removed) && !Kept(list[i]))
                            list.RemoveAt(i);
                foreach (object item in list.Cast<object>().ToList())
                    Scrub(item, removed, owners, replacement, seen, cancelled);
                return;
            }
            if (node is IEnumerable enumerable && node.GetType().IsGenericType && node.GetType().GetGenericTypeDefinition() == typeof(HashSet<>))
            {
                if (node is HashSet<string> strings)
                {
                    strings.RemoveWhere(removed.ContainsKey);
                    return;
                }
                foreach (object item in enumerable.Cast<object>().ToList())
                    Scrub(item, removed, owners, replacement, seen, cancelled);
                return;
            }
            if (node.GetType().Assembly != Mod)
                return;
            foreach (FieldInfo field in Fields(node.GetType()))
            {
                object value = field.GetValue(node);
                if (value is string s)
                {
                    if (removed.ContainsKey(s) && !Rail(field) && !field.IsInitOnly)
                        field.SetValue(node, HomeOrPort(field) ? replacement(s, owners[s]) : null);
                    continue;
                }
                // A group's or flight's mission or order aimed at one, held in a field of its own: dropped (not a rehomed kind, nor a collection:
                // walked above). Elsewhere (the campaign's own records) walked into, its lone fields cleared.
                if (node is Mover && !field.IsInitOnly && !Kept(value) && !(value is IEnumerable) && Aims(value, removed))
                {
                    field.SetValue(node, null);
                    cancelled.Add((Mover)node);
                    continue;
                }
                Scrub(value, removed, owners, replacement, seen, cancelled);
            }
        }

        // The rehomed kinds (done above), never dropped for naming a base.
        private static bool Kept(object item) => item is TaskForce || item is Squadron || item is Hull || item is Flight || item is Airframe;

        // A home or a port: rewritten to where its own went (a group's port, destination or last port, a hull's home or refit yard, a squadron's or
        // an aircraft's home field). Never a target.
        // ((1.0.2, airfields removed) And a flight's field to land at or rebase to: Flight.LandingBaseId, RebaseOrder.ToId.)
        private static bool HomeOrPort(FieldInfo field) =>
            field.Name.IndexOf("Home", StringComparison.OrdinalIgnoreCase) >= 0 || field.Name.IndexOf("Port", StringComparison.OrdinalIgnoreCase) >= 0
            || field.Name.IndexOf("SailedFrom", StringComparison.OrdinalIgnoreCase) >= 0 || field.Name.IndexOf("Refit", StringComparison.OrdinalIgnoreCase) >= 0
            || field.Name == nameof(Flight.LandingBaseId) || field.DeclaringType == typeof(RebaseOrder) && field.Name == nameof(RebaseOrder.ToId);

        // Whether an object of the mod's types is aimed at a removed base: one of its own string fields names one, or one of the plain objects it
        // holds does (two levels down: a mission's target), not counting what it holds in collections nor the rehomed kinds.
        private static bool Aims(object item, Dictionary<string, string> removed, int depth = 0)
        {
            if (item == null || item is string || item.GetType().Assembly != Mod || item.GetType().IsEnum || item is FrontState || depth > 2)
                return false;
            foreach (FieldInfo f in Fields(item.GetType()))
            {
                if (Rail(f) || HomeOrPort(f))
                    continue;
                object v = f.GetValue(item);
                if (v is string s ? removed.ContainsKey(s) : v != null && !(v is IEnumerable) && !Kept(v) && Aims(v, removed, depth + 1))
                    return true;
            }
            return false;
        }

        // (A rail node's field: its id may be a removed base's and still a city of the land war.)
        private static bool Rail(FieldInfo field) => field.Name.IndexOf("Rail", StringComparison.OrdinalIgnoreCase) >= 0;

        private sealed class SameObject : IEqualityComparer<object>
        {
            public static readonly SameObject Instance = new SameObject();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        private static IEnumerable<FieldInfo> Fields(Type type)
        {
            for (Type t = type; t != null && t.Assembly == Mod; t = t.BaseType)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!f.IsNotSerialized && !typeof(Delegate).IsAssignableFrom(f.FieldType) && f.FieldType != typeof(CampaignDefinition))
                        yield return f;
        }
    }
}
