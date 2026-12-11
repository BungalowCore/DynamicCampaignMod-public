using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework F3b: depots redefined as a chain: a depot supplies the fleet bases, which
    // supply the ports in their fleet's sectors) The depot chain, both sides, by the same rules, over the supply lanes of package N:
    // - depots produce (Supply.Produce, unchanged); each fleet (campaign.json "fleets", any side: CampaignDefinition.FleetsOf) has a FLEET BASE
    //   (HubOf), the hub every port and airfield in its sectors draws from: a base belongs to the fleet its side gives the sector it lies in
    //   (the baked sectors, CampaignState.Sectors; SectorDefinition.FleetOf);
    // - a fleet base draws its fleet's whole need from its fleet's DEPOT (DepotOf: campaign.json's "depot", else, or once that is lost, the
    //   nearest depot still its side's; the side's own choice for the fleet base first, Supply.SetSource / the AI's reroute, as for any base
    //   before); a fleet base that is a depot itself feeds its own fleet directly;
    // - strict: no port draws past its fleet base, so a port's lane runs from its fleet base (a FEEDER), the fleet base's from its depot
    //   (a TRUNK); the depots' top-ups across the ocean (campaign.json "topsUp") stay as they are;
    // - a lost fleet base hands over at once to the fleet's largest port still held (Largest: a port or naval base of its side in the fleet's
    //   sectors, by weight, then income, then id; the side's own pick first, CampaignState.FleetBaseChoices), and back to campaign.json's
    //   base when that is retaken; the side is told (Check);
    // - a fleet base holds 2x a port's full stock (HubShare: storage for the chain; LaneFlow asks its trunk for it, Supply.CapacityOf shows it).
    // The chain is on for a side with fleets in a campaign with its sectors baked (On: every campaign of the mod, Red Storm Rising and the
    // tutorial too); otherwise (the tests' fixture, a bake that can't be read), and for a base whose fleet has no fleet base left, a base
    // draws from its depot as before (Supply.SourceOf). Nothing
    // of it is saved but the hand-overs told and the side's picks: it is worked out from the bases' holders, as the lanes are.
    internal static class SupplyChain
    {
        // A fleet base's full stock as storage for the chain: its own target and as much again.
        public const double HubShare = 2;

        // The chain runs for a side: the campaign's sectors baked and fleets of that side.
        public static bool On(CampaignState state, string sideId) =>
            state?.Sectors != null && sideId != null && state.Definition?.sectors != null && state.Definition.sectors.Count > 0 && state.Definition.FleetsOf(sideId).Any();

        // The side's fleet a base lies in (by its sector), or null (no chain for the side).
        public static FleetDefinition FleetOf(CampaignState state, string sideId, BaseDefinition b)
        {
            if (b == null || !On(state, sideId))
                return null;
            string sectorId = state.Sectors.SectorAt(state.Position(b));
            SectorDefinition sector = sectorId == null ? null : state.Definition.sectors.FirstOrDefault(s => s.id == sectorId);
            return state.Definition.Fleet(sector?.FleetOf(sideId));
        }

        // The key of a side's fleet in the state's records ("side:fleet id").
        public static string Key(string sideId, FleetDefinition fleet) => sideId + ":" + fleet?.id;

        // A base that may be the fleet's base: a port or naval base (no airfield) its side holds, in the fleet's sectors.
        public static bool CanBeBase(CampaignState state, string sideId, FleetDefinition fleet, BaseDefinition b) =>
            b != null && fleet != null && b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == sideId && FleetOf(state, sideId, b)?.id == fleet.id;

        // A fleet's base now (null: none left, its ports draw from their depots as before): the side's pick while it can be; else campaign.json's
        // base while the side holds it; else the fleet's largest port still held (Largest).
        public static BaseDefinition HubOf(CampaignState state, string sideId, FleetDefinition fleet)
        {
            if (fleet == null || sideId == null)
                return null;
            if (state.FleetBaseChoices.TryGetValue(Key(sideId, fleet), out string picked) && state.Base(picked) is BaseDefinition chosen && CanBeBase(state, sideId, fleet, chosen))
                return chosen;
            if (fleet.@base != null && state.Base(fleet.@base) is BaseDefinition home && state.OwnerOf(home.id) == sideId)
                return home;
            return Largest(state, sideId, fleet);
        }

        // (The fleet's largest port still held) The fleet's ports and naval bases its side holds, the largest first: by weight (key,
        // major, minor), then income, then id.
        public static IEnumerable<BaseDefinition> PortsOf(CampaignState state, string sideId, FleetDefinition fleet) =>
            state.Definition.bases.Where(b => CanBeBase(state, sideId, fleet, b))
                .OrderByDescending(b => b.Weight).ThenByDescending(b => b.income).ThenBy(b => b.id, StringComparer.Ordinal);

        public static BaseDefinition Largest(CampaignState state, string sideId, FleetDefinition fleet) => PortsOf(state, sideId, fleet).FirstOrDefault();

        // (Rework F3b-2: the player is told, and can pick another in the Command tab's fleet row) A side's own pick of a fleet's base
        // (null: back to campaign.json's, else the largest port held): one of the fleet's ports it holds (PortsOf). Null when done, or why not.
        // The lanes follow at the next hour, or at once through CampaignSim.SetFleetBase.
        public static string SetFleetBase(CampaignState state, string sideId, FleetDefinition fleet, BaseDefinition b)
        {
            if (fleet == null || state.Definition.FleetSideOf(fleet) != sideId)
                return "No such fleet of ours.";
            if (b == null)
            {
                state.FleetBaseChoices.Remove(Key(sideId, fleet));
                state.FleetBasesVersion++;
                return null;
            }
            if (!CanBeBase(state, sideId, fleet, b))
                return $"{b.name} is not a port of ours in the {fleet.name}'s sectors.";
            state.FleetBaseChoices[Key(sideId, fleet)] = b.id;
            state.FleetBasesVersion++;
            return null;
        }

        // (Rework F3b-2: requisitions arrive at the fleet the player picks: ships at its fleet base, aircraft at an airfield in its
        // sectors, the base's own or the nearest) Where a fleet's new ships (its base now, HubOf) or aircraft join: the airfield by its base
        // (colocated, else one drawing from it), else ((aircraft join at the fleet base too, not anywhere in the fleet's
        // sectors) the airfield its side holds nearest the fleet base, wherever it lies; null: none.
        public static BaseDefinition JoinOf(CampaignState state, string sideId, FleetDefinition fleet, bool aircraft)
        {
            BaseDefinition hub = HubOf(state, sideId, fleet);
            if (!aircraft || hub == null)
                return hub;
            bool Held(BaseDefinition a) => a != null && a.kind == BaseKind.AirBase && state.OwnerOf(a.id) == sideId;
            if (state.Definition.ColocatedAirfield(hub) is BaseDefinition colocated && Held(colocated))
                return colocated;
            GeoPoint at = state.Position(hub);
            return state.Definition.bases.Where(a => Held(a) && a.port == hub.id).OrderBy(a => a.id, StringComparer.Ordinal).FirstOrDefault()
                   ?? state.Definition.bases.Where(Held).OrderBy(a => GeoPoint.DistanceNm(state.Position(a), at)).ThenBy(a => a.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // (Trunks thick, feeders thin, the same state colours) A lane's line width on the map (UI/Map/LaneLayer) as a share of a plain
        // lane's: a trunk TrunkWidth, a feeder FeederWidth; a top-up across the ocean drawn as a trunk.
        public const double TrunkWidth = 1.6, FeederWidth = 0.7;

        public static double WidthShareOf(LaneRole role) =>
            role == LaneRole.Trunk || role == LaneRole.TopUp ? TrunkWidth : role == LaneRole.Feeder ? FeederWidth : 1;

        // A base is a fleet base of its holder's now.
        public static bool IsHub(CampaignState state, BaseDefinition b)
        {
            string sideId = b == null ? null : state.OwnerOf(b.id);
            return sideId != null && HubOf(state, sideId, FleetOf(state, sideId, b))?.id == b.id;
        }

        // The depot a fleet's base draws from (null: none of its side left): the fleet base itself when it is a depot of its side; else the
        // side's own choice for the fleet base (`choices`: Supply.SetSource, the AI's reroute; counted for the side that made it); else
        // campaign.json's "depot" while its side holds it; else the nearest depot still its side's.
        public static BaseDefinition DepotOf(CampaignState state, string sideId, FleetDefinition fleet, bool choices = true)
        {
            BaseDefinition hub = HubOf(state, sideId, fleet);
            if (hub == null)
                return null;
            bool Serves(BaseDefinition d) => d != null && state.IsDepot(d) && state.OwnerOf(d.id) == sideId;
            if (Serves(hub))
                return hub;
            if (choices && state.SupplySources.TryGetValue(hub.id, out string chosen) && Supply.ChoiceOf(state, hub.id) == sideId && Serves(state.Base(chosen)))
                return state.Base(chosen);
            if (fleet.depot != null && Serves(state.Base(fleet.depot)))
                return state.Base(fleet.depot);
            // (Only a depot with a way by sea to the fleet base (CampaignState.SeaRoute, set by CampaignSim; none set: any): the nearest
            // in a straight line may lie in another sea, its lane unreached.)
            GeoPoint at = state.Position(hub);
            return state.Definition.bases.Where(d => Serves(d) && (state.SeaRoute == null || state.SeaRoute(d.id, hub.id)))
                .OrderBy(d => GeoPoint.DistanceNm(state.Position(d), at)).ThenBy(d => d.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // Where a base's lane comes from under the chain (true), or false when the chain doesn't take it (no chain for its holder, no fleet, no
        // fleet base left: Supply.SourceOf's rule of old). Its fleet base for a port or airfield; its depot (DepotOf, null: none left) for the
        // fleet base itself.
        public static bool TrySource(CampaignState state, BaseDefinition b, bool choices, out BaseDefinition source)
        {
            source = null;
            string sideId = b == null ? null : state.OwnerOf(b.id);
            FleetDefinition fleet = FleetOf(state, sideId, b);
            BaseDefinition hub = HubOf(state, sideId, fleet);
            if (hub == null)
                return false;
            source = hub.id == b.id ? DepotOf(state, sideId, fleet, choices) : hub;
            return true;
        }

        // (Strict) Whether a base's depot is its holder's to choose (the player's Supply source, the AI's reroute): a fleet base, or a
        // base outside the chain; a port or airfield in it draws from its fleet base, always.
        public static bool ChoosesDepot(CampaignState state, BaseDefinition b) =>
            !TrySource(state, b, false, out _) || IsHub(state, b);

        // The depot a base's supply comes from in the end (through its fleet base under the chain; null: none): what the AI's depot counts
        // and the convoy runs read.
        public static BaseDefinition DepotBehind(CampaignState state, BaseDefinition b, bool choices = true)
        {
            BaseDefinition at = b;
            for (int guard = 0; at != null && guard < 4; guard++)
            {
                if (state.IsDepot(at) && state.OwnerOf(at.id) == state.OwnerOf(b.id))
                    return at;
                at = choices ? Supply.SourceOf(state, at) : Supply.DefaultSourceOf(state, at);
            }
            return null;
        }

        // A lane's place in the chain: a trunk (a depot to a fleet base not a depot), a feeder (a fleet base, a depot or not, to a port or
        // airfield of its fleet), a top-up across the ocean, or plain (outside the chain).
        public static LaneRole RoleOf(CampaignState state, BaseDefinition from, BaseDefinition to, bool topUp)
        {
            if (topUp)
                return LaneRole.TopUp;
            if (from == null || to == null)
                return LaneRole.Plain;
            if (IsHub(state, to))
                return LaneRole.Trunk;
            return IsHub(state, from) ? LaneRole.Feeder : LaneRole.Plain;
        }

        // --- Hand-overs -----------------------------------------------------------------------------------

        // (A lost fleet base passes to the fleet's largest port still held, the player told) Each side's fleets' bases now against
        // those last known (CampaignState.FleetBasesKnown): a change told to its side (and recorded). `quiet`: recorded only (a load: an older
        // save's, or one whose bases changed under a new campaign.json, tells nothing). Called at load and on every capture (CampaignSim).
        public static void Check(CampaignState state, bool quiet = false)
        {
            if (state?.Definition?.fleets == null)
                return;
            foreach (SideDefinition side in state.Definition.sides)
            {
                if (!On(state, side.id))
                    continue;
                foreach (FleetDefinition fleet in state.Definition.FleetsOf(side.id))
                {
                    string key = Key(side.id, fleet);
                    BaseDefinition now = HubOf(state, side.id, fleet);
                    state.FleetBasesKnown.TryGetValue(key, out string was);
                    if (now?.id == was)
                        continue;
                    if (now == null)
                        state.FleetBasesKnown.Remove(key);
                    else
                        state.FleetBasesKnown[key] = now.id;
                    if (quiet || was == null && now?.id == fleet.@base)
                        continue;
                    BaseDefinition old = state.Base(was);
                    string text = now == null
                        ? $"The {fleet.name} has no port left to base on{(old != null ? $" since {old.name} fell" : "")}: its sectors' bases draw straight from the nearest depot."
                        : now.id == fleet.@base && old != null && state.OwnerOf(old.id) == side.id
                            ? $"The {fleet.name} is based at {now.name} again: its ports draw their supplies from there."
                            : $"The {fleet.name}'s base moves to {now.name}{(old != null && state.OwnerOf(old.id) != side.id ? $": {old.name} is lost" : "")}. "
                              + $"Its ports and airfields draw their supplies from there now{(DepotOf(state, side.id, fleet) is BaseDefinition depot && depot.id != now.id ? $", and it from {depot.name}" : "")}.";
                    state.Tell(side.id, text, MessageKind.Supply, MessageLevel.Notice, now != null ? state.Position(now) : (GeoPoint?)null);
                }
            }
        }
    }

    // (Rework F3b) A lane's place in the depot chain (SupplyChain.RoleOf).
    internal enum LaneRole
    {
        Plain,
        Trunk,
        Feeder,
        TopUp,
    }
}
