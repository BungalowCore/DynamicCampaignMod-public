using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P6, package C, rules 7 and 14) The game master's beach landings: any
    // landing: a big landing (and later a distraction's) may come ashore on a beach of his.
    // - Where (on the plan only, decided once and saved: EnemyLandings.Plan.cs): a beach of the list (a beach alone, or a listed port's
    //   alternative), or for its own pick the best of Invasions.BeachRanking in the port's region; a port's beach is taken when its defence is at
    //   most BeachOfPortShare of the port's garrison (proposed).
    // - How (InvasionTask.KeyedBeach): the force made whole in port as any (MakeForce), its task carrying the beach; at sea it is given a LandBeach
    //   mission, which sails it there and holds it off the beach; the battle for the beach with the player defending (Invasions.BeachAssault);
    //   won, its troops ashore and the beachhead (FrontOutcomes.OnBeachTaken), its landing ships unloading 8 h, the task yielding meanwhile.
    // - Its beachhead: a big landing's marches on his nearest port on its land (Beachhead.Aim, as his do); a distraction's only holds, and so does
    //   a big one's with no port of his on its land (Beachhead.HoldOnly). It is supplied over the beach as his are (LandFronts.BeachLine: 75 % of
    //   its side's nearest port's lane), so cutting that lane starves it.
    internal static partial class EnemyLandings
    {
        // (Proposed) A beach is landed on instead of the port when its whole defence is at most
        // this share of the port's garrison ("a beach in the same region instead of a port when its garrison is at most half the port's").
        public const double BeachOfPortShare = 0.5;

        // (Twice your garrison, read for a beach: proposed) A beach landing's battalions: twice the beach's defence by package I's
        // count (Invasions.DefenceOf: its coastal garrison by terrain and the divisions there, Invasions.BeachMostBattalions at most), so 2 to 12.
        public static int BeachBattalions(Invasions invasions, LandCell cell) => GarrisonTimes * Math.Max(1, invasions.DefenceOf(cell).Battalions);

        // A beach `side` may land on in `cell` now: the other side's coastal cell of the land war, with no port in it to invade instead (its own
        // battle ashore: Invasions.BeachRefused's rule), and a beach by navigable water near `near` (Invasions.BeachOf: the land, the sea); null:
        // none. (BeachOf looks round the point: on a plan only.)
        public static (GeoPoint Beach, GeoPoint Sea)? BeachIn(CampaignState state, Invasions invasions, string side, LandCell cell, GeoPoint near)
        {
            LandFronts fronts = invasions?.Fronts;
            if (fronts?.On != true || cell == null || !cell.Coast)
                return null;
            if (fronts.OwnerOf(cell) != EnemyLandingPlaces.Defender(state.Definition, side))
                return null;
            if (cell.BaseIds.Any(id => state.Base(id) is BaseDefinition b && b.kind != BaseKind.AirBase && invasions.Invadable(b, side)))
                return null;
            return invasions.BeachOf(cell, near);
        }

        // A landing on a beach decided now (its key, the warned roll: Decide), on `cell`'s beach `beach`, for `forPort` (the port it stands in
        // for; null: a beach alone): twice the beach's defence (BeachBattalions).
        public static EnemyLanding DecideBeach(CampaignState state, SideAiState ai, Invasions invasions, LandCell cell, GeoPoint beach, BaseDefinition forPort, bool? warned = null)
        {
            EnemyLanding landing = Decide(state, ai, forPort?.id, BeachBattalions(invasions, cell), warned);
            landing.CellId = cell.Id;
            landing.BeachPoint = beach;
            return landing;
        }

        // (C3) Whether a keyed landing's beachhead only holds (FrontOutcomes.OnBeachTaken: Beachhead.HoldOnly): a distraction's, any kind but a
        // big landing and its retry (it never marches on a depot, a yard or a major port).
        public static bool HoldsOnly(CampaignState state, TaskForce group)
        {
            if (!(TaskOf(state, group) is InvasionTask task) || !state.AiSides.TryGetValue(group.SideId, out SideAiState ai))
                return false;
            EnemyLanding landing = RecordOf(ai, task.EnemyLandingKey);
            return landing != null && landing.Kind != EnemyLanding.Big && landing.Kind != EnemyLanding.Retry;
        }
    }
}
