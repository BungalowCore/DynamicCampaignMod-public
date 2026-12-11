using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // How many aircraft a field of the player's side is meant to hold: two-thirds of what the game's
    // airbase takes (32, 40, 48, 64, 80), or campaign.json's aircraftCapacity where it sets one. Nothing is refused by it: REBASE, Land at, a course onto the field and
    // the Shipyard's Join at all still work and show the room. Past the limit AIR OPS reads amber and a battle the player plays holds only the limit's worth on the field
    // (BattleFields.Parked), the rest out of it and safe; an auto-resolved one doesn't change. In an emergency the player's aircraft take the nearest field with room
    // (HasRoom, RoomFirst), else the nearest, so none is ever lost to the limit. The AI's fields stay as they were. Worked out on a click, a landing or a panel's
    // refresh, never each step.
    internal static class FieldLimits
    {
        // The game's airbases a field without a unit of its own stands as (BattleFields.ModelOf) all take 48.
        // ((Campaign editor 1.1, P2c) Internal: the editor's host says it, /api/vocab "fieldNoModelRoom".)
        internal const int NoUnitCapacity = 48;
        public const string Full = "full", NoRoom = "no room";
        public const string PastTheLimit = "Aircraft past the limit stay out of a battle you play.";
        public const string JoinRuleLine = "A field has a limit on aircraft, and room is what is left of it. You can still order for a full one, but aircraft past its limit stay out of a battle you play.";

        public static int Of(BaseDefinition field, IUnitCatalog catalog)
        {
            if (field.aircraftCapacity > 0)
                return field.aircraftCapacity;
            string unit = field.field?.unit?.Trim();
            int game = string.IsNullOrEmpty(unit) ? 0 : catalog.Ship(unit)?.AircraftCapacity ?? 0;
            return (game > 0 ? game : NoUnitCapacity) * 2 / 3;
        }

        // What a field stands as in a played battle (Battles.PlaceFields): the game's number, the player's no more than the limit.
        public static int InBattle(CampaignState state, IUnitCatalog catalog, BaseDefinition field, string sideId, string unit)
        {
            int game = catalog.Ship(unit)?.AircraftCapacity ?? 0;
            return state.IsPlayerSide(sideId) ? Math.Min(game, Of(field, catalog)) : game;
        }

        // By field id, a side's aircraft held against the limit: every one of its squadrons there, in the air and in repair too, transports included, and those flying in or
        // preparing to. A flight bound for another field counts there and no more at home; one preparing still stands at home as well. (`except`: the flight asking, in neither.)
        public static Dictionary<string, int> Based(CampaignState state, string sideId, Flight except = null)
        {
            var based = new Dictionary<string, int>();
            var homeOf = new Dictionary<int, string>();
            foreach (Squadron squadron in state.Squadrons)
            {
                if (squadron.SideId != sideId || BattleFields.FieldOf(state.Definition, squadron.BaseId) is not BaseDefinition home)
                    continue;
                homeOf[squadron.Id] = home.id;
                Add(based, home.id, squadron.Airframes.Count);
            }
            if (except != null && homeOf.TryGetValue(except.SquadronId, out string own))
                Add(based, own, -except.Airframes.Count);
            foreach (Flight flight in state.Flights)
            {
                if (flight == except || flight.SideId != sideId || FieldOf(state, BoundFor(state, flight)) is not string bound)
                    continue;
                bool fromSquadron = homeOf.TryGetValue(flight.SquadronId, out string from);
                if (fromSquadron && from == bound)
                    continue;
                if (fromSquadron)
                    Add(based, from, -flight.Airframes.Count);
                Add(based, bound, flight.Airframes.Count);
            }
            foreach (PendingFlight pending in state.PendingFlights)
            {
                if (pending.Rebase == null || pending.Rebase.ToHullId != 0 || FieldOf(state, pending.Rebase.ToId) is not string bound)
                    continue;
                // (Its side: its squadron's; one arming on a deck, its carrier's.)
                bool fromSquadron = homeOf.TryGetValue(pending.SquadronId, out string from);
                if (!fromSquadron && !OnSide(state, pending.CarrierHullId, sideId))
                    continue;
                if (!fromSquadron || from != bound)
                    Add(based, bound, pending.Airframes.Count);
            }
            return based;
        }

        private static bool OnSide(CampaignState state, int hullId, string sideId) =>
            hullId != 0 && state.TaskForces.Any(t => t.SideId == sideId && t.Ships.Any(h => h.Id == hullId));

        public static int Count(Dictionary<string, int> based, string fieldId) => based.TryGetValue(fieldId, out int n) ? n : 0;

        private static void Add(Dictionary<string, int> based, string fieldId, int n) => based[fieldId] = Count(based, fieldId) + n;

        private static string FieldOf(CampaignState state, string baseId) => BattleFields.FieldOf(state.Definition, baseId)?.id;

        // Where a flight in the air will land if not at its own field: its rebase's field, the field it was told to land on, the field its course ends on.
        private static string BoundFor(CampaignState state, Flight flight) =>
            flight.Rebase != null ? (flight.Rebase.ToHullId != 0 ? null : flight.Rebase.ToId)
            : flight.Returning ? flight.LandingBaseId
            // (An airlift on its way out unloads there and flies home: bound for none.)
            : flight.Airlift != null ? null
            : AirOperations.RouteEndField(state, flight);

        // For an emergency's nearest-field search: has this field room for `count` of the side's? The AI's always have (its fields stay as they were). Looked up the first time
        // it's asked.
        // ((1.0.1, package 3) `planned`: aircraft already bound for a field by the same order, by field, counted there too.)
        public static Func<string, bool> HasRoom(CampaignState state, IUnitCatalog catalog, string sideId, int count, Flight except = null,
                                                 IReadOnlyDictionary<string, int> planned = null)
        {
            if (!state.IsPlayerSide(sideId))
                return _ => true;
            Dictionary<string, int> based = null;
            return id =>
            {
                based ??= Based(state, sideId, except);
                return Of(state.Base(id), catalog) - Count(based, id) - (planned != null && planned.TryGetValue(id, out int p) ? p : 0) >= count;
            };
        }

        // The first of `nearestFirst` with room for `count` (the AI's: the first), else the first: no aircraft is lost to the limit. (`planned`: HasRoom's.)
        public static BaseDefinition RoomFirst(CampaignState state, IUnitCatalog catalog, string sideId, int count, IEnumerable<BaseDefinition> nearestFirst,
                                               IReadOnlyDictionary<string, int> planned = null)
        {
            List<BaseDefinition> fields = nearestFirst.ToList();
            Func<string, bool> room = HasRoom(state, catalog, sideId, count, planned: planned);
            return fields.FirstOrDefault(b => room(b.id)) ?? fields.FirstOrDefault();
        }

        // A flight landing at a field of the player's: told the moment it goes over its limit. One going home already counts there.
        public static void Landing(CampaignState state, IUnitCatalog catalog, Flight flight, string fieldId)
        {
            if (!state.IsPlayerSide(flight.SideId) || BattleFields.FieldOf(state.Definition, fieldId) is not BaseDefinition field)
                return;
            if (state.Squadron(flight.SquadronId) is Squadron home && BattleFields.FieldOf(state.Definition, home.BaseId) == field)
                return;
            Tell(state, catalog, flight.SideId, field, Homed(state, flight.SideId, field), flight.Airframes.Count);
        }

        // `count` aircraft about to arrive some other way (a delivery, a squadron withdrawing): told the moment it goes over its limit.
        public static void Arriving(CampaignState state, IUnitCatalog catalog, string sideId, BaseDefinition field, int count)
        {
            if (state.IsPlayerSide(sideId))
                Tell(state, catalog, sideId, field, Homed(state, sideId, field), count);
        }

        // Those actually based there, not those still flying in, nor its own on their way to another field: each arrival then crosses the limit once, however many are on their way.
        private static int Homed(CampaignState state, string sideId, BaseDefinition field)
        {
            int homed = 0;
            var here = new HashSet<int>();
            foreach (Squadron squadron in state.Squadrons)
                if (squadron.SideId == sideId && BattleFields.FieldOf(state.Definition, squadron.BaseId) == field)
                {
                    homed += squadron.Airframes.Count;
                    here.Add(squadron.Id);
                }
            foreach (Flight flight in state.Flights)
                if (here.Contains(flight.SquadronId) && FieldOf(state, BoundFor(state, flight)) is string bound && bound != field.id)
                    homed -= flight.Airframes.Count;
            return homed;
        }

        // One Notice as it crosses the limit, none while it stays past it.
        private static void Tell(CampaignState state, IUnitCatalog catalog, string sideId, BaseDefinition field, int before, int count)
        {
            int limit = Of(field, catalog), after = before + count;
            if (before <= limit && after > limit)
                state.Tell(sideId, $"{field.name} is over its limit: {after} of {limit} aircraft.", MessageKind.Air, MessageLevel.Notice, state.Position(field));
        }

        // A field's row in REBASE and Land at: "room 12", "full".
        public static string RoomText(int room) => room > 0 ? $"room {room}" : Full;

        // A field's row in the Shipyard's Join at: "room 12", "no room".
        public static string JoinText(int room) => room > 0 ? $"room {room}" : NoRoom;

        public static string WouldBeOver(string name, int after, int limit) => $"{name} would be {after - limit} over its limit: {after} of {limit}. {PastTheLimit}";
    }
}
