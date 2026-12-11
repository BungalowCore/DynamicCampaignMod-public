using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package L2: landing groups and convoys are commanded, with a landing posture: press on to
    // the objective while the threat is low, hold out of reach / circle back when a strong enemy is near, abort home after a doctrine time or
    // heavy losses; convoys the same, never attacking, the 12 nm escort leash kept) A landing's or a
    // convoy's posture, after the emergencies (damage taken in this battle to its doctrine's DamageWithdraw):
    // - heavy losses: its charges (landing ships, merchants: GroupPicture.ChargesAtStart, ChargesLeft) down by its doctrine's
    //   ObjectiveLossShare, it turns home for good (its side's nearest port, unless that lies toward the threats: BattleRoutes);
    // - a strong enemy near: what its side tracks that can reach it (BattleOdds.Threats: its own table's tracks, live or stale, within their
    //   reach and the margin) weighed against it and the fighting groups round it (BattleOdds.Odds: its escorts count, its landing ships and
    //   merchants next to nothing) below ObjectiveHoldOdds (back on at those and the hysteresis): it holds out of their reach, on the line from
    //   the most dangerous of them (the one whose reach covers it furthest) to it, at their reach and its doctrine's StandOffMarginNm (where
    //   it is when already out); held off for its doctrine's ObjectiveMinutes (GroupPicture.HoldOffMinutes, counted from
    //   when it was first held off, GroupMemory.HeldOffSince: never a one-look abort), it turns home for good, and its campaign task is told
    //   (GroupMemory.TurnedHome: the battle's readback, Battles.TurnBack, InvasionTask.TurnedBackInBattle gives the beach up);
    // - else it presses on: its plan's way to its hold off the beach and the racetrack there (a landing), or its way on toward its
    //   destination (a convoy), at its plan's telegraph, back on it once the commander had held it off (ReturnOrder). (Press on
    //   unless seen) Its campaign intelligence only shifts its route: a report of a group (BattlePicture.Datums) younger than
    //   ObjectiveDatumMinutes whose strike reach lies across its way to its objective, the group outside that reach, has it sail round it
    //   (Detour: a waypoint on the reach's tangent, its way through the helm), when that costs no more than DetourShare of the way; never
    //   a hold-off on a report alone.
    // It never closes on anything (no target is taken: its escorts' own weapons fire at what comes in range, its salvos are package B's).
    // Its escorts screen it: its ships' threat-axis stations (ThreatStations: the landing ships in the centre, the AAW picket toward the
    // danger-weighted axis, ThreatAxes) and the side plan's screens (SidePlan.HighValueGroups); a carrier among them runs its CAP over it
    // and strikes what threatens it first (AirCommander: ObjectiveThreatFactor). A convoy keeps its formation as ConvoyHelm has it: its
    // ships turn together with their leader on any way the commander gives it (BattleSession.Convoys), its escort on its 12 nm leash, no
    // defensive wheel nor threat-axis stations; scattered (its scatter trigger fired), no more orders (BattleCommander.Plan).
    internal static partial class BattleCommander
    {
        // A detour round a reported group's reach: its waypoint DetourMarginNm outside the reach, taken when the way round costs at most
        // DetourShare of the straight way to the objective.
        public const double DetourShare = 1.5, DetourMarginNm = 5, ArcStepNm = 3, ArcStepDeg = 15;

        private static Decision Objective(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, Posture current)
        {
            GroupObjective objective = group.Objective;
            string what = group.Landing ? "landing" : "convoy", charges = group.Landing ? "landing ships" : "merchants";
            double toGo = GeoPoint.DistanceNm(group.Position, objective.Position);
            // (Heavy losses: home for good.)
            if (group.ChargesAtStart > 0 && 1 - (double)group.ChargesLeft / group.ChargesAtStart >= d.ObjectiveLossShare - 1e-9)
            {
                memory.HeldOffSince = null;
                return TurnedHome(memory, group, Leave(picture, d, group, $"the {what} for {objective.Name} turns home: {group.ChargesAtStart - group.ChargesLeft} of its {group.ChargesAtStart} {charges} lost "
                                                                           + $"(its doctrine gives up at {d.ObjectiveLossShare:P0})", final: true),
                                  $"{group.ChargesAtStart - group.ChargesLeft} of its {group.ChargesAtStart} {charges} lost");
            }
            List<ContactPicture> threats = BattleOdds.Threats(picture, d, group);
            if (threats.Count > 0)
            {
                Func<GroupPicture, bool> leaving = g => all.Of(g.Id).Posture == Posture.Withdraw;
                BattleOdds.Weighed weighed = BattleOdds.Odds(picture, d, group, threats, leaving);
                // (Holding off now: held off and not clear since.)
                bool held = memory.HeldOffSince != null && memory.HeldClearSince == null;
                double hold = d.ObjectiveHoldOdds + (held ? d.Hysteresis : 0);
                // (The most dangerous: the one whose reach covers it furthest.)
                ContactPicture worst = threats.OrderByDescending(c => BattleOdds.Reach(c, picture) - GeoPoint.DistanceNm(c.Position, group.Position))
                    .ThenBy(c => c.Key, StringComparer.Ordinal).First();
                string against = $"{(worst.Identified ? $"the {worst.Name}" : "a surface contact")} {GeoPoint.DistanceNm(worst.Position, group.Position):0} nm off "
                                 + $"(odds {weighed.Odds:0.00} against what can reach it, {threats.Count} contact{(threats.Count == 1 ? "" : "s")})";
                if (weighed.Odds < hold)
                {
                    double since = memory.HeldOffSince ??= picture.Minutes;
                    memory.HeldClearSince = null;
                    if (picture.Minutes - since >= group.HoldOffMinutes - 1e-9)
                    {
                        memory.HeldOffSince = null;
                        return TurnedHome(memory, group, Leave(picture, d, group, $"the {what} for {objective.Name} turns home: held off by {against} for {picture.Minutes - since:0} min "
                                                                                   + $"(its doctrine waits {group.HoldOffMinutes:0})", final: true),
                                          $"held off by a stronger enemy for {picture.Minutes - since:0} min");
                    }
                    double now = GeoPoint.DistanceNm(group.Position, worst.Position), outside = BattleOdds.Reach(worst, picture) + d.StandOffMarginNm;
                    double keep = Math.Max(now, outside);
                    return new Decision
                    {
                        To = Posture.Hold, Aim = AimAt(group, worst, keep), Telegraph = now < outside ? BattleOrders.AheadFull : BattleOrders.AheadStandard, Urgent = !held,
                        Reason = $"the {what} for {objective.Name} ({toGo:0} nm on) holds out of reach of {against}, below {hold:0.00}: "
                                 + (now < outside ? $"opens to {keep:0} nm of it" : $"waits {keep:0} nm off it")
                                 + $"; it turns home if still held off {group.HoldOffMinutes:0} min after it was first ({since:0} min)",
                    };
                }
                if (held)
                {
                    Cleared(memory, picture.Minutes);
                    return Keep(group, Baseline(group), $"the {what} presses on for {objective.Name} ({toGo:0} nm on): {against}, at or above {hold:0.00}");
                }
                return Keep(group, Baseline(group), current == Baseline(group) && memory.Aim == null
                    ? $"the {what} presses on for {objective.Name}: {against}" : $"the {what} presses on for {objective.Name} again: {against}");
            }
            bool wasHeld = memory.HeldOffSince != null && memory.HeldClearSince == null;
            if (memory.HeldOffSince != null)
                Cleared(memory, picture.Minutes);
            // ((Press on unless seen) A report's reach across its way: round it, when that is worth it.)
            if (Detour(picture, d, group, objective, memory) is (GeoPoint via, IntelDatum datum, double reach))
                return new Decision
                {
                    To = Posture.Hold, Aim = via, Telegraph = group.PlanTelegraph,
                    Reason = $"the {what} presses on for {objective.Name} ({toGo:0} nm on) round the {reach:0} nm reach of {(datum.Carrier ? "a carrier group" : datum.Name)} "
                             + $"its side's intelligence reported {datum.AgeMinutes / 60:0.#} h ago {GeoPoint.DistanceNm(datum.Position, group.Position):0} nm off (not seen in this battle)",
                };
            return Keep(group, Baseline(group), wasHeld || memory.Aim != null ? $"the {what} presses on for {objective.Name} ({toGo:0} nm on): nothing able to reach it known"
                                                    : $"its task: the {what} for {objective.Name}, {toGo:0} nm on");
        }

        // ((L2) The hold-off clock let go only after HeldClearMinutes clear in a row (a single clear look keeps it: a
        // threat flickering in and out of its table never restarts its time held off).)
        public const double HeldClearMinutes = 10;

        private static void Cleared(GroupMemory memory, double now)
        {
            double clear = memory.HeldClearSince ??= now;
            if (now - clear >= HeldClearMinutes - 1e-9)
                (memory.HeldOffSince, memory.HeldClearSince) = (null, null);
        }

        // A landing turned home for good: its campaign task to be told why (GroupMemory.TurnedHome; a convoy's has no such task).
        private static Decision TurnedHome(GroupMemory memory, GroupPicture group, Decision decision, string why)
        {
            if (group.Landing)
                memory.TurnedHome ??= why;
            decision.Home = true;
            return decision;
        }

        // (The waypoint that takes it round the most pressing reported group's strike reach (a surface datum younger than
        // ObjectiveDatumMinutes, its StrikeNm and the margin, the group outside it, the objective outside it too, the straight way to the
        // objective across it): the tangent point on the side nearer the objective's bearing, DetourMarginNm out; taken when the way round
        // (to it, along the reach to the objective's tangent, on) is at most DetourShare of the straight way; null: none to sail round.)
        // (Its goal is where its way back leads (its hold off the beach, a convoy's way-out end, else its objective):
        // the detour ends only once the straight leg from where it is to that goal no longer crosses the reach (past the far tangent: its
        // plan's ReturnOrder from there, which doesn't recross), and is kept, on the side it took (GroupMemory.DetourOf, DetourSide), while
        // the group is more than DetourMarginNm inside the reach's edge; inside further (the report's reach was wrong for it), given up.)
        internal static (GeoPoint Via, IntelDatum Datum, double ReachNm)? Detour(BattlePicture picture, Doctrine d, GroupPicture group, GroupObjective objective, GroupMemory memory)
        {
            GeoPoint from = group.Position, to = objective.Position;
            GeoPoint goal = group.HoldLoop.Count > 0 ? group.HoldsAt : group.ExitAt ?? to;
            IEnumerable<IntelDatum> fresh = picture.Datums.Where(x => x.Kind == TrackKind.Surface && x.AgeMinutes <= d.ObjectiveDatumMinutes + 1e-9 && x.StrikeNm > 0);
            if (memory.DetourOf is int id)
            {
                IntelDatum on = fresh.FirstOrDefault(x => x.MoverId == id);
                if (on != null)
                {
                    double r = on.StrikeNm + d.StandOffMarginNm;
                    if (GeoPoint.DistanceNm(on.Position, from) > r - DetourMarginNm && Crosses(from, goal, on.Position, r))
                        return (Round(on, r, from, goal, memory.DetourSide), on, r);
                }
                memory.DetourOf = null;
                return null;
            }
            double straight = GeoPoint.DistanceNm(from, goal);
            if (straight < 1)
                return null;
            foreach (IntelDatum datum in fresh.OrderByDescending(x => x.Value).ThenBy(x => GeoPoint.DistanceNm(x.Position, from)).ThenBy(x => x.MoverId))
            {
                double r = datum.StrikeNm + d.StandOffMarginNm, rOut = r + DetourMarginNm;
                double dFrom = GeoPoint.DistanceNm(datum.Position, from), dTo = GeoPoint.DistanceNm(datum.Position, goal);
                if (dFrom <= r || dTo <= r || GeoPoint.DistanceNm(datum.Position, to) <= r || !Crosses(from, goal, datum.Position, r))
                    continue;
                double toCentre = GeoPoint.BearingDeg(from, datum.Position), toGoal = GeoPoint.BearingDeg(from, goal);
                double half = Math.Asin(Math.Min(1, rOut / dFrom)) * 180 / Math.PI;
                double side = Off(toGoal, toCentre + half) <= Off(toGoal, toCentre - half) ? 1 : -1;
                GeoPoint via = GeoPoint.Offset(from, toCentre + side * half, Math.Sqrt(Math.Max(0, dFrom * dFrom - rOut * rOut)));
                GeoPoint near = FarTangent(datum.Position, rOut, goal, side);
                double arc = Off(GeoPoint.BearingDeg(datum.Position, via), GeoPoint.BearingDeg(datum.Position, near)) * Math.PI / 180 * rOut;
                double round = GeoPoint.DistanceNm(from, via) + arc + GeoPoint.DistanceNm(near, goal);
                if (round > DetourShare * straight + 1e-9)
                    continue;
                (memory.DetourOf, memory.DetourSide) = (datum.MoverId, side);
                return (Round(datum, r, from, goal, side), datum, r);
            }
            return null;
        }

        // The way round a reach `r` of `datum` from `from` for `goal` on `side`: the tangent point DetourMarginNm outside it; once there
        // (within ArcStepNm), on along it toward the goal's tangent point, ArcStepDeg at a time.
        private static GeoPoint Round(IntelDatum datum, double r, GeoPoint from, GeoPoint goal, double side)
        {
            double rOut = r + DetourMarginNm, dFrom = Math.Max(rOut, GeoPoint.DistanceNm(datum.Position, from));
            double half = Math.Asin(Math.Min(1, rOut / dFrom)) * 180 / Math.PI;
            GeoPoint via = GeoPoint.Offset(from, GeoPoint.BearingDeg(from, datum.Position) + side * half, Math.Sqrt(Math.Max(0, dFrom * dFrom - rOut * rOut)));
            if (GeoPoint.DistanceNm(from, via) >= ArcStepNm)
                return via;
            double at = GeoPoint.BearingDeg(datum.Position, from), far = GeoPoint.BearingDeg(datum.Position, FarTangent(datum.Position, rOut, goal, side));
            double turn = ((far - at) % 360 + 540) % 360 - 180;
            return GeoPoint.Offset(datum.Position, at + Math.Sign(turn) * Math.Max(Math.Min(ArcStepDeg, Math.Abs(turn)), 1), rOut);
        }

        // Where the tangent from `goal` touches the circle `rOut` round `centre` on `side`.
        private static GeoPoint FarTangent(GeoPoint centre, double rOut, GeoPoint goal, double side)
        {
            double dTo = Math.Max(rOut, GeoPoint.DistanceNm(centre, goal));
            double halfGoal = Math.Asin(Math.Min(1, rOut / dTo)) * 180 / Math.PI;
            return GeoPoint.Offset(goal, GeoPoint.BearingDeg(goal, centre) - side * halfGoal, Math.Sqrt(Math.Max(0, dTo * dTo - rOut * rOut)));
        }

        // Whether the straight leg from `a` to `b` passes within `r` of `c` (flat over a battle's distances).
        private static bool Crosses(GeoPoint a, GeoPoint b, GeoPoint c, double r)
        {
            double ab = GeoPoint.DistanceNm(a, b), ac = GeoPoint.DistanceNm(a, c);
            double along = ac * Math.Cos((GeoPoint.BearingDeg(a, c) - GeoPoint.BearingDeg(a, b)) * Math.PI / 180);
            if (along <= 0)
                return ac <= r;
            if (along >= ab)
                return GeoPoint.DistanceNm(b, c) <= r;
            double across = ac * Math.Abs(Math.Sin((GeoPoint.BearingDeg(a, c) - GeoPoint.BearingDeg(a, b)) * Math.PI / 180));
            return across <= r;
        }
    }
}
