using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework I3: junctions and depots are strike targets for both sides' air and missiles, a
    // hit cutting the node for about 24-48 h before it repairs itself; only a few land targets, as it is a naval game in the end) Air
    // strikes on the land war's rail (Sim/Fronts/LandRail), as strikes on bases are flown (BaseStrikes):
    // - a flight with a strike loadout and weapons for targets ashore is sent at an enemy-held rail target (a junction or depot: LandRail.
    //   IsTarget) within its reach, there and home on its fuel (RailRefused, as Refused for a base): the MISSION panel's Strike a rail target
    //   (Missions.StrikeRail), the AI's where it starves a front it fights on (Commander.StrikeRail, LandRail.AiTargets);
    // - it flies there as any flight does, met on its way as any; over the node (OverNm), or for stand-off missiles once within their
    //   release (ReleaseOf: the missiles' flight left out, a simplification: no salvo object for a rail node), the strike is resolved here,
    //   at once: its weight the warhead Power of all its weapons for targets ashore (no SAM site defends a rail node: the base strikes' SAM
    //   sites stand at bases); a weight of DepotStrikes.MinWeight or more cuts the node (LandRail.Cut: a seeded 24-48 h, a cut node kept to
    //   the later), less does nothing; ((Closed after a hit) a node cut is no target for either side while cut and
    //   LandRail.ClosedAfterRepairHours after its repair: orders refused with the time it opens (RailClosedText), a strike arriving meanwhile does nothing;
    // - its weapons for targets ashore are spent and it goes home; both sides told. No battle report or score (a rail cut is a
    //   supply effect, scored by the fighting it changes).
    // (Ship and submarine land-attack missiles can strike rail junctions and depots too, as they can bases) A group's
    // land-attack missiles at a rail target in their reach (FireRail, through Fire's launch: salvos on the map), resolved over the node by
    // ArriveRail as an air strike's weight: the MISSION panel's Strike rail for the player, the AI's when no squadron reaches its target
    // (Commander.StrikeRail, as SeaStrike for a base).
    internal sealed partial class BaseStrikes
    {
        // (Rework I3) The land war (set by CampaignSim; null without one): its rail is what is struck.
        public LandFronts Fronts;

        private LandRail Rail => Fronts?.On == true ? Fronts.Rail : null;

        // A rail node's place (null: no such node).
        public GeoPoint? RailPlace(string nodeId) => Rail?.Node(nodeId) is RailNodeDefinition node ? new GeoPoint(node.lat, node.lon) : (GeoPoint?)null;

        // The side holding a rail node's cell (null: none, no node).
        public string RailHolder(string nodeId)
        {
            LandRail rail = Rail;
            int n = rail?.IndexOf(nodeId) ?? -1;
            return n < 0 || rail.NodeCell[n] < 0 ? null : Fronts.OwnerOf(Fronts.Map.Cells[rail.NodeCell[n]]);
        }

        // Why a flight can't strike a rail node (null: it can), as Refused for a base: an enemy-held target, a strike loadout, weapons for
        // targets ashore left, there (or its launch point) and home on its fuel.
        public string RailRefused(Flight flight, string nodeId)
        {
            LandRail rail = Rail;
            int n = rail?.IndexOf(nodeId) ?? -1;
            if (!(rail?.IsTarget(n) ?? false))
                return "That is no rail target.";
            RailNodeDefinition node = rail.Nodes[n];
            // ((1.0.4) Or the stand-in of one still on the ground: Missions.Ground.)
            if (!_state.LiveFlight(flight))
                return "That flight has landed.";
            string holder = RailHolder(nodeId);
            if (holder == null || holder == flight.SideId)
                return $"The rail at {node.name} is not the enemy's.";
            if (RailClosedText(n) is string closed)
                return closed;
            if (flight.CarrierHullId != 0 && _air.HomeOf(flight) == null)
                return $"{flight.Name}'s carrier is gone.";
            if (!StrikeLoadout(flight.LoadoutName))
                return $"{flight.Name} flies {flight.LoadoutName}: a strike on the rail needs a strike loadout (Strike, StrikeHeavy, StrikePrecision, LandAttack).";
            if (!flight.Weapons.Any(w => w.Value > 0 && Land(w.Key)))
                return $"{flight.Name} has nothing left to strike the rail with.";
            Home home = _air.HomeOf(flight);
            var (release, nearest) = ReleaseOf(flight);
            GeoPoint at = LaunchPoint(new GeoPoint(node.lat, node.lon), flight.Position, release, nearest);
            double way = GeoPoint.DistanceNm(flight.Position, at) + (home == null ? 0 : home.DistanceNm(at));
            double fuel = flight.FuelNm - AirOperations.ReserveNm(flight);
            return way > fuel ? $"The rail at {node.name} is out of {flight.Name}'s reach: {way:N0} nm there and home, fuel for {Math.Max(0, fuel):N0}." : null;
        }

        // The strike of `flight` on a rail node, over it (or within its missiles' release) now: resolved and applied (see above); what it
        // did, as told.
        public string StrikeRail(Flight flight, string nodeId)
        {
            LandRail rail = Rail;
            RailNodeDefinition node = rail?.Node(nodeId);
            string attacker = flight.SideId, defender = RailHolder(nodeId);
            double weight = 0;
            foreach (var weapon in flight.Weapons.Where(w => w.Value > 0))
                if (_catalog.Weapon(weapon.Key) is WeaponSpec spec && spec.Land)
                    weight += weapon.Value * Math.Max(1, spec.Power > 0 ? spec.Power : WeaponSpec.UsualPower(spec.Category));
            string summary = RailHit("Air strike", attacker, nodeId, weight, flight.SquadronId, flight.CarrierHullId, 0, _state.Now);
            foreach (string ammo in flight.Weapons.Keys.ToList())
            {
                if (!Land(ammo))
                    continue;
                Recaps.CountWeapons(_state, _catalog, attacker, ammo, flight.Weapons[ammo], Raiders(attacker, flight.SquadronId, flight.UnitIni, flight.CarrierHullId));
                flight.Weapons[ammo] = 0;
            }
            flight.Mission = null;
            GeoPoint at = node == null ? flight.Position : new GeoPoint(node.lat, node.lon);
            _state.Tell(attacker, $"{flight.Name}: {summary}", MessageKind.Air, MessageLevel.Notice, at, flight.Id);
            if (defender != null && defender != attacker)
                _state.Tell(defender, summary, MessageKind.Air, MessageLevel.Notice, at);
            _air.ReturnToBase(flight, "strike delivered");
            return summary;
        }

        // A strike's `weight` on a rail node: cut (LandRail.Cut) if the enemy still holds it and the weight counts (DepotStrikes.MinWeight);
        // the summary ("Air strike on the rail at Daejeon: ..."). ((Rework G10) What came down on an enemy-held node is told (Landed), as a base's: an order on that junction hears of it.
        // `squadronId`, `carrierHullId`, `groupId`, `launchedAt`, `byHisCommand`: who delivered it and when it was let go, as StrikeAt and Arrive tell theirs.)
        private string RailHit(string what, string attacker, string nodeId, double weight, int squadronId, int carrierHullId, int groupId, DateTime launchedAt, bool byHisCommand = false)
        {
            LandRail rail = Rail;
            RailNodeDefinition node = rail?.Node(nodeId);
            string defender = RailHolder(nodeId), name = node?.name ?? "the rail";
            bool enemy = node != null && defender != null && defender != attacker;
            // (Closed since it was sent (another strike cut it first): nothing struck, nothing told an order, said so.)
            if (enemy && rail.ClosedUntil(rail.IndexOf(nodeId)) is DateTime opens)
                return $"{what} on the rail at {name}: the line there was cut lately and is no target until {TimeText.At(opens, _state.Now)}, nothing struck.";
            DateTime? cutUntil = enemy && DepotStrikes.Counts(weight) ? rail.Cut(nodeId) : null;
            if (enemy)
                Landed?.Invoke(new StrikeLanded { RailNodeId = nodeId, AttackerSideId = attacker, Weight = weight, SquadronId = squadronId, CarrierHullId = carrierHullId, GroupId = groupId, LaunchedAt = launchedAt, ByHisCommand = byHisCommand });
            if (cutUntil is DateTime until)
                return $"{what} on the rail at {name}: the line cut there for about {Math.Ceiling((until - _state.Now).TotalHours):0} h (repaired about {TimeText.At(until, _state.Now)}).";
            return node == null || defender == null || defender == attacker
                ? $"{what} on the rail at {name}: no longer the enemy's, nothing struck."
                : $"{what} on the rail at {name}: too light to cut the line (a weight of {weight:0}, {DepotStrikes.MinWeight:0} needed).";
        }

        // ((Rail is a temporary target, closed after a hit) Why a node closed after a cut is no target, with when it opens
        // again (LandRail.ClosedUntil); null when it is open.)
        public string RailClosedWhy(string nodeId) => RailClosedText(Rail?.IndexOf(nodeId) ?? -1);

        // Until when a node is closed to strikes; null when it is open (or there is no such node).
        public DateTime? RailClosedUntil(string nodeId) => Rail is LandRail rail ? rail.ClosedUntil(rail.IndexOf(nodeId)) : null;

        private string RailClosedText(int n)
        {
            LandRail rail = Rail;
            if (rail?.ClosedUntil(n) is not DateTime opens)
                return null;
            return rail.RepairedAt(n) is DateTime repaired
                ? $"The rail at {rail.Nodes[n].name} is cut, repaired {TimeText.At(repaired, _state.Now)}: no strike target again until {TimeText.At(opens, _state.Now)}."
                : $"The rail at {rail.Nodes[n].name} was cut lately: no strike target again until {TimeText.At(opens, _state.Now)}.";
        }

        // (Ship and submarine land-attack missiles can strike rail junctions and depots too, as they can bases) Why a
        // group can't fire `count` land-attack missiles at a rail target (null: it can), as FireRefused for a base.
        public string RailFireRefused(TaskForce group, string nodeId, int count, IReadOnlyDictionary<string, int> limit = null)
        {
            LandRail rail = Rail;
            int n = rail?.IndexOf(nodeId) ?? -1;
            if (!(rail?.IsTarget(n) ?? false))
                return "That is no rail target.";
            RailNodeDefinition node = rail.Nodes[n];
            if (group == null || !_state.TaskForces.Contains(group) || group.Ships.Count == 0)
                return "That group is gone.";
            if (group.Convoy != null)
                return $"{group.Name} is a convoy.";
            string holder = RailHolder(nodeId);
            if (holder == null || holder == group.SideId)
                return $"The rail at {node.name} is not the enemy's.";
            if (RailClosedText(n) is string closed)
                return closed;
            if (LandAttackLoad(group).Count == 0)
                return $"{group.Name} carries no land-attack missiles.";
            if (!group.AtSea)
                return $"{group.Name} is in port: land-attack missiles are fired at sea.";
            var at = new GeoPoint(node.lat, node.lon);
            if (LoadInReach(group, at).Count == 0)
                return $"The rail at {node.name} is out of {group.Name}'s land-attack missiles' reach ({GeoPoint.DistanceNm(FiringPoint(group), at):N0} nm; they reach {LandAttackReachNm(group):N0} nm).";
            if (count <= 0)
                return "Fire at least one missile.";
            int firable = Firable(group, at, limit).Values.Sum();
            return count > firable ? $"{group.Name} has only {firable} land-attack missiles in reach of {node.name}{(limit == null ? "" : " to spare")}." : null;
        }

        // `count` land-attack missiles fired by `group` at a rail target: salvos flying there on the map as at a base (Fire), resolved over it
        // by ArriveRail; the summary told, or why not.
        public string FireRail(TaskForce group, string nodeId, int count, out string summary, IReadOnlyDictionary<string, int> limit = null)
        {
            summary = null;
            if (RailFireRefused(group, nodeId, count, limit) is string refused)
                return refused;
            RailNodeDefinition node = Rail.Node(nodeId);
            summary = Launch(group, new GeoPoint(node.lat, node.lon), $"the rail at {node.name}", null, nodeId, count, limit);
            return null;
        }

        // A salvo over its rail node: its warheads the weight (no SAM site defends a node), the node cut as an air strike's (RailHit); both
        // sides told.
        private string ArriveRail(Salvo salvo)
        {
            _state.Salvos.Remove(salvo);
            WeaponSpec spec = _catalog.Weapon(salvo.Weapon);
            double power = Math.Max(1, spec == null ? WeaponSpec.UsualPower(AmmoCategory.Missile) : spec.Power > 0 ? spec.Power : WeaponSpec.UsualPower(spec.Category));
            string defender = RailHolder(salvo.RailNodeId);
            string summary = RailHit($"{salvo.Count} {_catalog.AmmoName(salvo.Weapon)}", salvo.SideId, salvo.RailNodeId, salvo.Count * power, salvo.SquadronId, salvo.CarrierHullId, salvo.GroupId, salvo.LaunchedAt, salvo.ByHisCommand);
            int told = salvo.GroupId != 0 && _state.TaskForces.Any(t => t.Id == salvo.GroupId) ? salvo.GroupId : 0;
            _state.Tell(salvo.SideId, $"{salvo.Name}: {summary}", MessageKind.Air, MessageLevel.Notice, salvo.Position, told);
            if (defender != null && defender != salvo.SideId)
                _state.Tell(defender, summary, MessageKind.Air, MessageLevel.Notice, salvo.Position);
            return summary;
        }
    }
}
