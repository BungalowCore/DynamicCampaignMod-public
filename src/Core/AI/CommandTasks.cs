using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework F1: planned missions stay inside; a pursuit stops 100 nm past the border, then returns) The border a player's
    // commander works within, kept with its chase (saved with it): a drawn area (Area), else a circle (Centre, RadiusNm) round a point or round
    // one of our groups that moves (AroundId: an escorted convoy, a group followed; its position now, Centre if it is gone).
    internal sealed class CommandBorder
    {
        public GeoPoint Centre;
        public double RadiusNm;
        public List<GeoPoint> Area;
        public int AroundId;

        // How far `at` is outside it (0: inside).
        public double Outside(CampaignState state, GeoPoint at)
        {
            if (Area != null && Area.Count >= DrawnAreas.MinCorners)
                return DrawnAreas.OutsideNm(Area, at);
            GeoPoint centre = AroundId != 0 && state.TaskForces.FirstOrDefault(t => t.Id == AroundId) is TaskForce around ? around.Position : Centre;
            return Math.Max(0, GeoPoint.DistanceNm(centre, at) - RadiusNm);
        }
    }

    // (Rework F1: chases and intercepts known enemies, breaks off when damaged/outmatched) A player's task force commander's chase:
    // as the side AI's InterceptTask (aimed where its side believes the target is, Locate; again as it moves; over when it is lost, has broken
    // away, after InterceptTask.MaxHours, or the fuel runs low), and over too once the target is PursuitNm past its border or outside
    // the player's "don't go past" area (Limit). Its commander looks at it every round (AI/PlayerCommand: damaged or outmatched, it breaks off).
    // Over, it stops where it is; its commander gives it its mission back (or sends it to port) at the next step.
    internal sealed class CommandChaseTask : AiTask
    {
        public int TargetId;
        public string TargetName;
        public GeoPoint? AimedAt;
        public CommandBorder Border;
        public List<GeoPoint> Limit;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: intercepting {TargetName ?? "an enemy group"}";

        public override bool Execute(AiContext context)
        {
            CampaignState state = context.State;
            TaskForce taskForce = TaskForce(state);
            if (taskForce == null || !taskForce.AtSea)
                return false;
            GeoPoint? target = context.Locate(taskForce.SideId, TargetId);
            bool evaded = state.Disengaged.Any(d => d.Quiet && d.A == TargetId && d.B == taskForce.Id);
            bool timedOut = (state.Now - Since).TotalHours > InterceptTask.MaxHours;
            // ((Audit M11) Over on its first step, never aimed (the target not where its side believes, the fuel too low): given up too, so that
            // its commander doesn't give it again at once, and again.)
            if (target == null || evaded || timedOut || Logistics.FuelLevel(taskForce) < InterceptTask.ResupplyFuel)
                return End(context, taskForce, giveUp: timedOut || AimedAt == null);
            if (Border != null && Border.Outside(state, target.Value) > CommandRules.PursuitNm || Limit != null && DrawnAreas.OutsideNm(Limit, target.Value) > 0)
                return End(context, taskForce, giveUp: true);
            double off = GeoPoint.DistanceNm(taskForce.Position, target.Value);
            if (AimedAt == null || GeoPoint.DistanceNm(AimedAt.Value, target.Value) > Math.Max(InterceptTask.ReplotNm, InterceptTask.ReplotShare * off)
                                || taskForce.Route.Count == 0 && off > InterceptTask.ArrivedNm)
            {
                AimedAt = target;
                if (context.Orders.Reaim(taskForce, target.Value) != null)
                    return End(context, taskForce, giveUp: true);
            }
            return true;
        }

        // Over: it stops where it is (its commander sees to it at the next step). Given up (out of time, past its border, no way): not sent
        // after that target again for InterceptTask.ChaseRespiteHours.
        private bool End(AiContext context, TaskForce taskForce, bool giveUp)
        {
            if (giveUp && context.Ai != null)
                context.Ai.GaveUpChase[InterceptTask.ChaseKey(taskForce.Id, TargetId)] = context.State.Now;
            taskForce.Route.Clear();
            taskForce.DestinationPortId = null;
            return false;
        }
    }

    // (Rework F1) A player's commander's group sailing to a point (opening the range from an enemy surface group with a carrier kept back;
    // back into its free hand's area): over once there, or when the course can't be set.
    internal sealed class CommandMoveTask : AiTask
    {
        public GeoPoint Point;
        public string Why;
        public bool Ordered;
        // ((1.0.1 package 5) Allied ships should not just hang in port. A broken-off group's other work while the
        // odds at its goal are below even (AI/CommanderOdds.Cover): dropped at the first plan they are even, or for a sector's job.)
        public bool Cover;
        // ((1.0.5, A3) A converge's shadow let go, led round the enemy's contact range before it takes up its work
        // (AI/AlliedConverge.SailClear): no odds break-off on the way (it is leaving). False in an older save.)
        public bool Clearing;
        // ((1.0.5, A4) A capital group standing off: the enemy group it opens the range from (0: another cause, an air base or a submarine
        // contact; none before), for its carrier's strike line (BaseCommand.StrikeGroup). 0 in an older save.)
        public int FromId;
        // ((1.0.5, A4) A capital group keeping clear (AI/AlliedCapital.KeepClear): its reason (Why) stays first in its Doing while her air wing
        // flies (BaseCommand.Doing). False in an older save.)
        public bool KeepingClear;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: {Why}";

        public override bool Execute(AiContext context)
        {
            TaskForce taskForce = TaskForce(context.State);
            if (taskForce == null || !taskForce.AtSea)
                return false;
            if (!Ordered)
            {
                Ordered = true;
                if (context.Orders.SetCourse(taskForce, Point, append: false) != null)
                {
                    Failed = true;
                    return false;
                }
                taskForce.DestinationPortId = null;
            }
            return taskForce.Route.Count > 0;
        }
    }

    // (Rework F1: sends itself to port for fuel/weapons/repairs, then returns to the mission) A player's commander's group in port,
    // ready again (AiTask.ReadyToSail): out of port; over once at sea, its commander giving it its mission back at the next step.
    internal sealed class CommandSortieTask : AiTask
    {
        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: sailing to take up its mission again";

        public override bool Execute(AiContext context)
        {
            TaskForce taskForce = TaskForce(context.State);
            if (taskForce == null || taskForce.AtSea)
                return false;
            // (Held in port by the weather, say: it tries again Commander.SortieRetryHours later (AI/PlayerCommand.cs; CampaignAI.UpdateCommand
            // and CommandNode.SortieFailedAt; audit H05).)
            if (context.Orders.Sortie(taskForce) != null)
                Failed = true;
            return false;
        }
    }
}
