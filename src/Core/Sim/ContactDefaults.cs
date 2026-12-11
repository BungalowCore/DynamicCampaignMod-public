using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework E2: auto-resolve parity with the contact screen) A contact settled as the contact screen settles it with
    // its groups as they come, in one place for both: the screen (UI/Contact/DeploymentViewModel: its groups' first places and courses, its
    // airfields' preset counts; UI's AutoResolveBattle and ApplyResolved: the seed, the carriers' ready flights stood down, the battle fought
    // to its end band by band and applied) and the fast-forward (FastForward: a contact that matches no stop).
    internal static class ContactDefaults
    {
        // The screen's groups as it opens: ours in reach, all deployed, each where it is (a task
        // force's formation fitted into its area, as the screen's layer does: Battles.PlaceFormation) and heading for its first waypoint
        // (Battles.DefaultWaypoint), in formation; no airfield's aircraft but, against an enemy landing on its way to one of our bases,
        // the base's defence preset (Battles.DefenceSorties).
        // (Since the "deploy mandatory" rule the screen sends every group and flight in reach,
        // not only those in contact: so does this, so the fast-forward and a step's "Leave to commander" fight the battle the screen would.)
        // (The screen's own Leave to commander fights with the screen's deployment as the player left it, not this.)
        // (`leaveOut`: the groups and flights that stay out of it (CommandBattles.Settle: in Career, the player's
        // command's in another command's battle).)
        public static Deployment Preset(CampaignSim sim, Engagement engagement, Func<Mover, bool> leaveOut = null)
        {
            var deployment = new Deployment();
            List<Mover> ours = sim.Battles.InReach(engagement, engagement.PlayerSideId).Where(m => (m is TaskForce || m is Flight) && leaveOut?.Invoke(m) != true).ToList();
            foreach (Mover mover in ours)
            {
                GeoPoint waypoint = sim.Battles.DefaultWaypoint(mover, engagement);
                GeoPoint position = mover is TaskForce group ? sim.Battles.PlaceFormation(group, mover.Position, mover.Position, waypoint) : mover.Position;
                if (mover is TaskForce taskForce)
                    deployment.TaskForces.Add(taskForce);
                else
                    deployment.Flights.Add((Flight)mover);
                deployment.Placements[mover.Id] = new Placement { Position = position, Waypoint = waypoint };
            }
            Landing landing = engagement.Landing;
            if (landing?.Approach == true && !sim.State.IsPlayerSide(landing.AttackerSideId))
                deployment.Sorties.AddRange(sim.Battles.DefenceSorties(engagement, engagement.PlayerSideId));
            return deployment;
        }

        // ((Leave to commander uses the Deploy tab changes too.) A deployment with `leaveOut`'s groups and flights taken
        // out, with their places, and the aircraft of the fields `leaveOutField` names (CommandBattles.Settle's STAY OUT on the screen's own
        // deployment: the player's command's units and fields out of another command's battle, as Preset's `leaveOut`). In place; null leaves all.)
        public static Deployment Without(Deployment deployment, Func<Mover, bool> leaveOut, Func<string, bool> leaveOutField)
        {
            if (leaveOut != null)
            {
                foreach (TaskForce group in deployment.TaskForces.Where(leaveOut).ToList())
                {
                    deployment.TaskForces.Remove(group);
                    deployment.Placements.Remove(group.Id);
                    deployment.DispersedIds.Remove(group.Id);
                    foreach (Hull ship in group.Ships)
                        deployment.ShipPlacements.Remove(ship.Id);
                }
                foreach (Flight flight in deployment.Flights.Where(leaveOut).ToList())
                {
                    deployment.Flights.Remove(flight);
                    deployment.Placements.Remove(flight.Id);
                }
            }
            if (leaveOutField != null)
                deployment.Sorties.RemoveAll(s => s.Squadron != null && leaveOutField(s.Squadron.BaseId));
            return deployment;
        }

        // Nothing of ours to deploy (a sortie of no aircraft deploys nothing: the screen's SelectedCount > 0 rule).
        public static bool Empty(Deployment deployment) =>
            deployment.TaskForces.Count + deployment.Flights.Count + deployment.Sorties.Count(s => s.Count > 0) == 0;

        // The battle as deployed, with its briefing naming what fights (the screen's PlanOfDeployment). ((Audit L32) `standDown` false: for
        // the auto-resolve window's odds, the carriers' arming flights stood down only once RESOLVE is pressed, Battles.Plan.)
        public static BattlePlan Plan(CampaignSim sim, Engagement engagement, Deployment deployment, bool standDown = true)
        {
            BattlePlan plan = sim.Battles.Plan(engagement, deployment, standDown: standDown);
            plan.Briefing = ContactBriefing.Of(sim, engagement, deployment);
            return plan;
        }

        // The screen's auto-resolve seed for a contact.
        public static int Seed(Engagement engagement) => unchecked(engagement.Id * 7919 + 5 * 104729);

        // Settled as the battle viewer settles it when skipped to its end, untouched (WeaponExchange.Start, ExchangeSteps.Finish), once
        // the carriers' flights ready on deck stood down (Battles.StandDownReady, as Resolve is confirmed).
        public static AutoResolve.Outcome Fight(CampaignSim sim, BattlePlan plan, int seed, bool fightToEnd = false) =>
            Override != null ? Override(sim, plan, seed, fightToEnd) : FightAsIs(sim, plan, seed, fightToEnd);

        // ((The statistics study, tests only: tests/Core.Tests/StatisticsRecorder) A seam for the many-run study's forced winners: set, every
        // battle settled here (the contact screen's, the commanders' own, the fast-forward's) is settled by it instead. Null in the game, always.)
        internal static Func<CampaignSim, BattlePlan, int, bool, AutoResolve.Outcome> Override;

        internal static AutoResolve.Outcome FightAsIs(CampaignSim sim, BattlePlan plan, int seed, bool fightToEnd = false)
        {
            sim.Battles.StandDownReady(plan);
            return WeaponExchange.Start(plan, sim.Catalog, seed, new ViewerOrders { FightToEnd = fightToEnd }).Finish();
        }

        // Applied to the campaign as a fought battle (the screen's ApplyResolved).
        public static void Apply(CampaignSim sim, BattlePlan plan, AutoResolve.Outcome outcome) =>
            sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, damage: outcome.Damage, airWingLost: outcome.AirWingLost,
                wingUsed: outcome.WingUsed, log: outcome.Log);
    }
}
