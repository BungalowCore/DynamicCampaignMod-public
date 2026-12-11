using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G7, on the model of BaseStrikes.Rail.cs) The strike path of a land site (Sim/LandSites): a flight sent at it (Missions.StrikeSite,
    // SiteRefused), or ship and submarine missiles fired at it (FireSite), resolved over it by the same code as a base's (BaseStrikes.StrikeAt, Arrive: raiders or missiles shot at
    // by the holder's SAM sites whose reach covers it, or failing any those of its nearest place, SamSitesOver, then the warhead weight):
    // - it can be struck only while its order is under way (SiteOrder, the site exists nowhere else); the order ended or the ground taken, flights turn for home (Missions.CarrySite);
    // - what lands is told to the order before the report is written (LandedOnSite, Admiralty.OnStrikeLanded), so the report's notice is what it did: the strike that finishes the
    //   order applies the site's effect, a lighter one does nothing and says so;
    // - unlike rail it makes a report and a score, as a base strike of that weight does, with no new numbers: only raiders lost move the score.
    // AI strikes on these sites wait for package P (nothing here is asked of the AI).
    internal sealed partial class BaseStrikes
    {
        // A land site's order, whatever its status; null with none (a pruned order, a mistaken id).
        public AdmiraltyOrder SiteOrder(int orderId)
        {
            if (orderId == 0)
                return null;
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                if (order.Id == orderId)
                    return order.IsSite ? order : null;
            return null;
        }

        // The side holding the ground a site stands on (null: no land war, no cell).
        public string SiteHolder(AdmiraltyOrder order)
        {
            LandFronts fronts = Fronts?.On == true ? Fronts : null;
            return order == null || fronts == null ? null : fronts.OwnerOf(fronts.Map.CellAt(order.Area.Lat, order.Area.Lon));
        }

        // A site's aim: its order's, while it can be struck (Holder null once its order is over).
        private StrikeAim AimSite(int orderId)
        {
            AdmiraltyOrder order = SiteOrder(orderId);
            return new StrikeAim
            {
                Site = order, At = order?.Area ?? default, Name = order?.SiteName ?? "its target", Holder = order?.Status == OrderStatus.Active ? SiteHolder(order) : null, Seed = order?.Id ?? 0,
            };
        }

        // Why nothing can be aimed at it now (null: it can): its order under way, the ground still the enemy's.
        private string SiteClosed(AdmiraltyOrder order, string sideId)
        {
            if (order == null)
                return "That is no land site.";
            if (order.Status != OrderStatus.Active)
                return $"{order.SiteName} stands only while its order runs.";
            string holder = SiteHolder(order);
            return holder == null || holder == sideId ? $"{order.SiteName} is not the enemy's." : null;
        }

        // Why a flight can't strike a site (null: it can), as Refused for a base.
        public string SiteRefused(Flight flight, int orderId)
        {
            AdmiraltyOrder order = SiteOrder(orderId);
            // ((1.0.4) Or the stand-in of one still on the ground: Missions.Ground.)
            if (!_state.LiveFlight(flight))
                return "That flight has landed.";
            if (SiteClosed(order, flight.SideId) is string closed)
                return closed;
            if (flight.CarrierHullId != 0 && _air.HomeOf(flight) == null)
                return $"{flight.Name}'s carrier is gone.";
            if (!StrikeLoadout(flight.LoadoutName))
                return $"{flight.Name} flies {flight.LoadoutName}: a strike on {order.SiteName} needs a strike loadout (Strike, StrikeHeavy, StrikePrecision, LandAttack).";
            if (!flight.Weapons.Any(w => w.Value > 0 && Land(w.Key)))
                return $"{flight.Name} has nothing left to strike {order.SiteName} with.";
            Home home = _air.HomeOf(flight);
            var (release, nearest) = ReleaseOf(flight);
            GeoPoint at = LaunchPoint(order.Area, flight.Position, release, nearest);
            double way = GeoPoint.DistanceNm(flight.Position, at) + (home == null ? 0 : home.DistanceNm(at));
            double fuel = flight.FuelNm - AirOperations.ReserveNm(flight);
            return way > fuel ? $"{order.SiteName} is out of {flight.Name}'s reach: {way:N0} nm there and home, fuel for {Math.Max(0, fuel):N0}." : null;
        }

        // A flight's strike on a site, over it now, resolved and applied; what it did, as told.
        public string StrikeSite(Flight flight, AdmiraltyOrder order) => StrikeAt(flight, AimSite(order.Id));

        // A flight's stand-off missiles let go at a site, as at a base (Release): salvos flying there on the map, resolved over it.
        public string ReleaseAtSite(Flight flight, AdmiraltyOrder order) => ReleaseAt(flight, order.Area, order.SiteName, null, order.Id);

        // Why a group can't fire `count` land-attack missiles at a site (null: it can), as FireRefused for a base.
        public string SiteFireRefused(TaskForce group, int orderId, int count, IReadOnlyDictionary<string, int> limit = null)
        {
            AdmiraltyOrder order = SiteOrder(orderId);
            if (group == null || !_state.TaskForces.Contains(group) || group.Ships.Count == 0)
                return "That group is gone.";
            if (group.Convoy != null)
                return $"{group.Name} is a convoy.";
            if (SiteClosed(order, group.SideId) is string closed)
                return closed;
            if (LandAttackLoad(group).Count == 0)
                return $"{group.Name} carries no land-attack missiles.";
            if (!group.AtSea)
                return $"{group.Name} is in port: land-attack missiles are fired at sea.";
            if (LoadInReach(group, order.Area).Count == 0)
                return $"{order.SiteName} is out of {group.Name}'s land-attack missiles' reach ({GeoPoint.DistanceNm(FiringPoint(group), order.Area):N0} nm; they reach {LandAttackReachNm(group):N0} nm).";
            if (count <= 0)
                return "Fire at least one missile.";
            int firable = Firable(group, order.Area, limit).Values.Sum();
            return count > firable ? $"{group.Name} has only {firable} land-attack missiles in reach of {order.SiteName}{(limit == null ? "" : " to spare")}." : null;
        }

        // `count` land-attack missiles fired by `group` at a site: salvos flying there, resolved over it (Arrive); the summary told, or why not.
        public string FireSite(TaskForce group, int orderId, int count, out string summary, IReadOnlyDictionary<string, int> limit = null)
        {
            summary = null;
            if (SiteFireRefused(group, orderId, count, limit) is string refused)
                return refused;
            AdmiraltyOrder order = SiteOrder(orderId);
            summary = Launch(group, order.Area, order.SiteName, null, null, count, limit, order.Id);
            return null;
        }

        // What landed on a site, told to its order (Landed: Admiralty.OnStrikeLanded), before the report is written: what it did, in the report's and the message's words.
        private StrikeLanded LandedOnSite(AdmiraltyOrder order, string attacker, double weight, int squadronId, int carrierHullId, int groupId, DateTime launchedAt, bool byHisCommand = false)
        {
            var landed = new StrikeLanded { Site = order, AttackerSideId = attacker, Weight = weight, SquadronId = squadronId, CarrierHullId = carrierHullId, GroupId = groupId, LaunchedAt = launchedAt, ByHisCommand = byHisCommand };
            Landed?.Invoke(landed);
            if (landed.SiteFinished)
            {
                landed.Done = order.SiteDid;
                landed.Notice = LandSites.Notice(order);
            }
            else if (weight <= 0)
            {
                landed.Done = "no damage done";
                landed.Notice = $"Nothing got through to {order.SiteName}: it stands as it was.";
            }
            else if (landed.SiteCounted)
            {
                landed.Done = $"too light to do anything (a weight of {weight:0}, {DepotStrikes.MinWeight:0} needed)";
                landed.Notice = $"Too light to count: {weight:0} came down on {order.SiteName}, and it takes one strike of {DepotStrikes.MinWeight:0} or more.";
            }
            else
            {
                landed.Done = "not one that counts for the order";
                // (Let go after the deadline, during a salvo's hold, in Theatre Commander too: the wrong reason was "only your own command's".)
                landed.Notice = launchedAt > order.Deadline ? $"{weight:0} came down on {order.SiteName}, but it was let go after the order's time had run out."
                    : $"{weight:0} came down on {order.SiteName}, but only your own command's strikes count for the order.";
            }
            return landed;
        }
    }
}
