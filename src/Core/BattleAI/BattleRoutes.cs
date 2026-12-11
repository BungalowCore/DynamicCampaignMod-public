using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package A; the plan: "Withdraw/route geometry must stay in deep water: reuse BattleOrders' way/exit
    // helpers") The commander's orders given their ways from where each group's leader is, on the same deep water as the plan's own
    // (BattleOrders.Plot) and the classic triggers' re-routes (BattleOrders.RerouteOf): open water at NavGrid.OpenWaterDepthM, 3 nm off
    // anything shallower on the campaign's grid (SeaWays), and, given the game's seabed round the battle (Seabed.DepthM), checked on it
    // with the room the group's formation needs (SeaWays.Refine, GroupPicture.ClearNm). Ahead of them the battle's keel watch still looks
    // (Game/Battle/BattleSession.WatchKeels), as at every way of the AI's.
    // - MoveOrder: a charge's way (BattleOrders.ChargeFrom: SeaWays toward the point, snapped to open water, up to WaySlack times the
    //   straight line);
    // - WithdrawOrder: away from the threats' middle out to where it counts as gone (BattleOrders.WayOut); a doctrine falling back home
    //   (Doctrine.FallsBackHome), toward its nearest port when that is at least AwayFromThreatsDeg off the threats' bearing; none known,
    //   on to its plan's way out (BattleOrders.RunOf), else (a holding group has none) to its side's nearest port whatever its doctrine
    //   (WithdrawOrder.Port), as with no deep way away from them. With no deep way out at all, a course away (CourseOrder): the keel watch
    //   keeps a course held off shallows;
    // - ReturnOrder: back to where its plan holds and round its loop Laps times (a mission's "Loop" can't be set from outside), or on to
    //   its plan's way out.
    // An order that finds no way is dropped (the group keeps the way it has), its reason in `dropped` for the log.
    internal static class BattleRoutes
    {
        public const int Laps = 12;
        public const double AwayFromThreatsDeg = 90, OnItNm = 1;

        // ((Package L3; the third test's "freeze every game minute at time compression") `direct`: the points the caller's own router plans
        // ways between (the L1 helm's grid, off the main thread): a move or a return to its hold with both ends there is given as its end
        // alone (the helm routes it), with no search on the campaign's grid nor the seabed's here (each look's moved leaders made those
        // searches anew: tens of ms on the main thread).
        public static List<CommandOrder> Route(NavGrid nav, BattlePicture picture, IEnumerable<CommandOrder> orders, Func<GeoPoint, double> seabed, List<string> dropped,
            Func<GeoPoint, bool> direct = null)
        {
            var routed = new List<CommandOrder>();
            foreach (CommandOrder order in orders)
            {
                GroupPicture group = picture.Group(order.GroupId);
                // ((Package I) A damaged ship sent home (Detachments): from where it is, on open water to its side's nearest port (RunOf: a
                // port may lie hundreds of miles off), else away from what its side knows of us (WayOut); none, it stays with its group for
                // now (the order is given again: Detachments.RetryMinutes).)
                if (order is DetachOrder detach)
                {
                    List<GeoPoint> home = (detach.Home is GeoPoint port && GeoPoint.DistanceNm(detach.From, port) >= OnItNm ? BattleOrders.RunOf(nav, detach.From, port) : null)
                                          ?? (detach.Threats.Count > 0 ? BattleOrders.WayOut(nav, detach.From, BattleCommander.AwayFrom(detach.From, detach.Threats), detach.Threats) : null);
                    if (home?.Count > 0 && seabed != null)
                        home = SeaWays.Refine(new[] { detach.From }.Concat(home).ToList(), seabed, NavGrid.OpenWaterDepthM, BattleOrders.LoneClearNm).Skip(1).ToList();
                    if (home?.Count > 0)
                    {
                        detach.Way = home;
                        routed.Add(detach);
                    }
                    else
                        dropped?.Add($"{detach.GroupName}: no deep way home for {detach.CrippleName} from {detach.From}; it stays with its group for now ({detach.Reason})");
                    continue;
                }
                if (group?.Leader == null || !CommandOrders.Moves(order))
                {
                    routed.Add(order);
                    continue;
                }
                GeoPoint from = group.Position;
                List<GeoPoint> Fine(List<GeoPoint> way) =>
                    way == null || way.Count == 0 || seabed == null ? way : SeaWays.Refine(new[] { from }.Concat(way).ToList(), seabed, NavGrid.OpenWaterDepthM, group.ClearNm).Skip(1).ToList();
                switch (order)
                {
                    case MoveOrder move:
                        // ((Package L3, the third test: "no deep way to X from X") Its aim where it is already: nothing to route, nothing said;
                        // it keeps its way.)
                        if (GeoPoint.DistanceNm(from, move.To) < OnItNm)
                            break;
                        move.Way = direct != null && direct(from) && direct(move.To) ? new List<GeoPoint> { move.To } : Fine(BattleOrders.ChargeFrom(nav, from, move.To));
                        if (move.Way?.Count > 0)
                            routed.Add(move);
                        else
                            dropped?.Add($"{group.Name}: no deep way to {move.To} from {from}; it keeps its way ({move.Reason})");
                        break;
                    case WithdrawOrder withdraw:
                    {
                        List<GeoPoint> way = Fine(WayOutOf(nav, from, withdraw));
                        if (way?.Count > 0)
                        {
                            withdraw.Way = way;
                            routed.Add(withdraw);
                        }
                        else if (withdraw.Threats.Count > 0)
                            routed.Add(new CourseOrder
                            {
                                GroupId = withdraw.GroupId, GroupName = withdraw.GroupName, CourseDeg = BattleCommander.AwayFrom(from, withdraw.Threats), Telegraph = withdraw.Telegraph,
                                Reason = $"{withdraw.Reason}; no deep way out from {from}: a course away, the keel watch keeping it off shallows",
                            });
                        else
                            dropped?.Add($"{group.Name}: no deep way out from {from}; it keeps its way ({withdraw.Reason})");
                        break;
                    }
                    case ReturnOrder back:
                    {
                        List<GeoPoint> way = null;
                        if (back.Loop.Count > 0 && back.HoldsAt is GeoPoint hold)
                        {
                            // (A loop of one point: there, to loiter, as the plan's own.)
                            List<GeoPoint> there = GeoPoint.DistanceNm(from, hold) < OnItNm ? new List<GeoPoint>()
                                : direct != null && direct(from) && direct(hold) ? new List<GeoPoint> { hold } : Fine(BattleOrders.ChargeFrom(nav, from, hold));
                            if (there != null)
                                way = back.Loop.Count == 1 ? there.Concat(back.Loop).ToList() : there.Concat(Enumerable.Range(0, Laps).SelectMany(_ => back.Loop)).ToList();
                        }
                        else if (back.ExitAt is GeoPoint exit)
                            way = Fine(BattleOrders.RunOf(nav, from, exit));
                        if (way?.Count > 0)
                        {
                            back.Way = way;
                            routed.Add(back);
                        }
                        else
                            dropped?.Add($"{group.Name}: no deep way back to its plan from {from}; it keeps its way ({back.Reason})");
                        break;
                    }
                    default:
                        routed.Add(order);
                        break;
                }
            }
            return routed;
        }

        // A withdrawal's way (the points after `from`): home, away, or its plan's way out; null: none.
        private static List<GeoPoint> WayOutOf(NavGrid nav, GeoPoint from, WithdrawOrder withdraw)
        {
            List<GeoPoint> ToPort() => (withdraw.Home ?? withdraw.Port) is GeoPoint port && GeoPoint.DistanceNm(from, port) >= OnItNm ? BattleOrders.ChargeFrom(nav, from, port) : null;
            if (withdraw.Threats.Count == 0)
                return (withdraw.ExitAt is GeoPoint exit ? BattleOrders.RunOf(nav, from, exit) : null) ?? ToPort();
            double away = BattleCommander.AwayFrom(from, withdraw.Threats);
            if (withdraw.Home is GeoPoint home && GeoPoint.DistanceNm(from, home) >= OnItNm
                && Turned(GeoPoint.BearingDeg(from, home), away) <= 180 - AwayFromThreatsDeg
                && BattleOrders.ChargeFrom(nav, from, home) is List<GeoPoint> homeward)
                return homeward;
            // (No deep way away: its port when that isn't toward them; else none, a course away.)
            return BattleOrders.WayOut(nav, from, away, withdraw.Threats)
                   ?? (withdraw.Port is GeoPoint near && Turned(GeoPoint.BearingDeg(from, near), away) <= 180 - AwayFromThreatsDeg ? ToPort() : null);
        }

        private static double Turned(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
    }
}
