using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G7) A land site struck: the mission, as StrikeRail's, kept out of Missions.cs but for its two switch cases.)
    internal sealed partial class Missions
    {
        // A flight with a strike loadout at a land site within its reach (BaseStrikes.SiteRefused); over it (or within its stand-off missiles' release), the strike, then home.
        public string StrikeSite(Flight flight, int orderId)
        {
            if (Strikes == null)
                return "Strikes on land sites aren't available.";
            if (Strikes.SiteRefused(flight, orderId) is string refused)
                return refused;
            return AssignFlight(flight, new GroupMission { Kind = MissionKind.StrikeSite, SiteOrderId = orderId, Point = Strikes.SiteOrder(orderId).Area });
        }

        // A group of ours fires `count` land-attack missiles at a land site in their reach (BaseStrikes.FireSite); null when fired, else why not.
        public string StrikeSite(TaskForce group, int orderId, int count)
        {
            if (Strikes == null)
                return "Strikes on land sites aren't available.";
            if (group != null && !_state.IsPlayerSide(group.SideId))
                return "That group is not ours.";
            return Strikes.FireSite(group, orderId, count, out _);
        }

        // ((Rework G10) Set by CampaignSim: the squadrons on the fronts.)
        public FrontSupports Support;

        // A flight just off the ground for a squadron on a front, to the place over the fought line.
        public string FrontSupport(Flight flight, string frontId, GeoPoint point) => AssignFlight(flight, new GroupMission { Kind = MissionKind.FrontSupport, FrontId = frontId, Point = point });

        // Flying out; over the front (once: the day and its losses, FrontSupports.Reached) orbiting while it bombs, FrontSupports.StayMinutes; then home. A step that lands it there late only tells it a step late:
        // arriving and leaving go by where it is and by the clock. Its assignment over: home.
        private void CarryFront(Flight flight, GroupMission m)
        {
            if (Support?.Of(flight) == null)
            {
                flight.Mission = null;
                _orders.ReturnToBase(flight, "front support over");
                return;
            }
            if (m.HoldSince is DateTime since)
            {
                double minutes = (_state.Now - since).TotalMinutes;
                if (minutes >= FrontSupports.StayMinutes)
                {
                    Support.Bombed(flight);
                    return;
                }
                Support.Dropping(flight, 1 - minutes / FrontSupports.StayMinutes);
                if (flight.Route.Count == 0)
                    Fly(flight, Orbit(m.Point, CapOrbitNm, flight.Position));
                return;
            }
            if (GeoPoint.DistanceNm(flight.Position, m.Point) <= BaseStrikes.OverNm)
            {
                m.HoldSince = _state.Now;
                flight.Route.Clear();
                Support.Reached(flight);
                if (flight.Mission != null && _state.Flights.Contains(flight))
                    Fly(flight, Orbit(m.Point, CapOrbitNm, flight.Position));
                return;
            }
            if (flight.Route.Count == 0)
                Fly(flight, new List<GeoPoint> { m.Point });
        }

        private string DescribeSite(Mover mover, GroupMission m)
        {
            double release = mover is Flight striker && Strikes != null ? Strikes.ReleaseOf(striker).Release : 0;
            return $"flying to strike {Strikes?.SiteOrder(m.SiteOrderId)?.SiteName ?? "a land site"}" + (release > BaseStrikes.OverNm ? $", launching its missiles {release:N0} nm out" : "");
        }

        // ((Rail's exit: "the node no longer the enemy's ... over, home") The order over or the ground taken: told, home. Stand-off missiles let go from their release, as at a base
        // (a salvo on the map, which holds the order's deadline); bombs over it.
        private void CarrySite(Flight flight, GroupMission m)
        {
            AdmiraltyOrder order = Strikes?.SiteOrder(m.SiteOrderId);
            string holder = order?.Status == OrderStatus.Active ? Strikes.SiteHolder(order) : null;
            if (holder == null || holder == flight.SideId)
            {
                _state.Tell(flight.SideId, $"{flight.Name}: {order?.SiteName ?? "its target"} is no longer there to strike, strike over.", MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
                flight.Mission = null;
                _orders.ReturnToBase(flight);
                return;
            }
            var (release, nearest) = Strikes.ReleaseOf(flight);
            if (release > BaseStrikes.OverNm ? BaseStrikes.Releases(m.Point, flight.Position, release, nearest) : GeoPoint.DistanceNm(flight.Position, m.Point) <= BaseStrikes.OverNm)
            {
                if (release > BaseStrikes.OverNm)
                    Strikes.ReleaseAtSite(flight, order);
                else
                    Strikes.StrikeSite(flight, order);
                return;
            }
            GeoPoint at = BaseStrikes.LaunchPoint(m.Point, flight.Position, release, nearest);
            if (flight.Route.Count == 0
                || System.Math.Abs(GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, m.Point) - GeoPoint.DistanceNm(at, m.Point)) > BaseStrikes.ReleaseSlackNm)
                Fly(flight, new List<GeoPoint> { at });
        }
    }
}
