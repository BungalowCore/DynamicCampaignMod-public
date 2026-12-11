using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework P1: no fog of war for the enemy AI, every point of data is exposed; the game master also controls the
    // allied AI, later, P9) Who plans on the truth: one question, asked per commander, not per side, and asked here only.
    // - Every side the player doesn't command: yes. Its plan (CampaignAI.View, Locate, Reckon, RouteDanger.Threat, Invasions.Known, the other
    //   SideView builders) reads where every group of the others really is, submarines included, and what their bases really hold.
    // - The player's side: no by side id. His own picture and the alert lines keep the fog. ((1.0.5, A1) His AI commanders, told apart only by
    //   the command tree (`node`): yes, for surface groups, landing forces and flights; see Truth.)
    // - With the campaign's fogOfWar off (campaign.json, F7's fog row: from P1 the player's fog alone) everyone sees everything, as before.
    // Two pictures for the enemy: its plan's is the truth; its units' stays what their sensors found (Detection's sweep, which runs
    // while the fog is on, SensorsSweep): a raid's spotter (KnownEnemy.Spotted, Battles.Spotters), a submarine of the player's met in battle
    // (Battles.CanMeet), the battle commander's datums and airfields (BattlePictures, FieldStrikes), the auto-resolve's first sight
    // (Battles.MarkTracks), the unseen submarine's escape bonus (Battles.AvoidChance), battle routing (BattleOrders.Plot), field sorties
    // (Battles.SortieNeeds), the carrier search and the causes shown on its lanes (Lanes.Weigh, SideView.Sensed) read that one, never this.
    // A group of the player's in port is lost to the enemy's plan, as its contact was before (CampaignAI.Locate); a pair that just fought is
    // met again within the hour on the player's own detection only (Battles.EnemySees).
    internal static class Knowledge
    {
        // Whether the commander of `sideId` (the one at `node` of the command tree, for the player's side) plans on the truth.
        public static bool Truth(CampaignState state, string sideId, CommandNode node = null)
        {
            if (state == null || !state.Definition.fogOfWar)
                return true;
            if (sideId == null)
                return false;
            // ((1.0.5, A1: the allied commanders plan on the truth, and go straight at it, on
            // intelligence) On his side, a commander of his command tree he does not command himself: CommandTree.Automatic, which is in
            // Career every node outside his post (Effective: Automatic whatever its setting) and those inside it he leaves on Automatic, in
            // Theatre Commander every node on Automatic. Asked by side id alone (no node: his map, the Intel board, the Admiralty, Missions,
            // Airlift, AlliedWar, Battles.EnemySees, BaseStrikes, Thin, UnitsSweep), the fog as before. The truth such a commander gets is
            // SideView.AlliedTruth's (no submarine he has not found, no base's holdings he has not seen) and CampaignAI.Locate's (the same).)
            if (state.IsPlayerSide(sideId))
                return node != null && !state.AlliesBlind && state.Command?.Automatic(node) == true;
            // (Rework P1: the test override, F7's "Enemy knowledge" row) Off, the enemy plans from its contacts, as before P1.
            return !state.EnemyBlind;
        }

        // Its opposite: the commander plans from its side's contacts (SideView's fog, Locate's age limit).
        public static bool Fogged(CampaignState state, string sideId, CommandNode node = null) => !Truth(state, sideId, node);

        // Whether the units' picture is in force: the sides' sensor sweep runs (CampaignSim, Detection) and the rules above read it. Off with
        // the campaign's fog: everyone holds everything, no sweep, no spotter needed, as before P1.
        public static bool SensorsSweep(CampaignState state) => state != null && state.Definition.fogOfWar;

        // ((1.0.1, game master takeover, package 4, row 58: the AI knows everything already, but subs must be
        // found) What the units of `sideId` sweep for (Detection): Full, every target, as before (the player's side, the Career allies on it, an AI
        // side the game master does not own, the held tutorial, F7's "Enemy knowledge" off: EnemyBlind); SubmarinesOnly on a side the game master
        // owns (AI.Rhythm.OwnsSide): only his submarine groups, which must still be found; None with the campaign's fog off (no sweep).
        public enum Sweep
        {
            Full,
            SubmarinesOnly,
            None,
        }

        public static Sweep UnitsSweep(CampaignState state, string sideId) =>
            !SensorsSweep(state) ? Sweep.None : Thin(state, sideId) ? Sweep.SubmarinesOnly : Sweep.Full;

        // Whether `sideId`'s units sweep thin (SubmarinesOnly): its plan's truth stands for its units' picture of every surface group and flight of
        // the other side, its contacts only for his submarine groups. Each reader of the units' picture asks this (package 4's table:
        // Commander.Picture, SideView's raid spotter and Sensed, the battle's datums, SAM picture, field sorties, first sight, carrier search,
        // routing and field picture, the lane causes; the base looks and graded reports not made).
        public static bool Thin(CampaignState state, string sideId) =>
            SensorsSweep(state) && sideId != null && !state.IsPlayerSide(sideId) && !state.EnemyBlind && AI.Rhythm.OwnsSide(state, sideId);

        // ((Package 4, the spotter: "1. Yes, at sea only") On a thin side, a raid on a group at sea still needs a spotter holding it first: a Spot
        // flight of the side at that target, up and not returning, within Commander.SpotterOffNm + AI.AirMissionTask.ReaimNm (80 + 30 nm) of its true
        // place (the game master's shadow holding it is the other spotter: Commander.StrikeAt asks Rhythm.ShadowHolds itself). Fixed targets need
        // none. `spots`: the side's Spot flights' targets and places, made once a view (SpotFlights).
        public const double SpotterHoldNm = AI.Commander.SpotterOffNm + AI.AirMissionTask.ReaimNm;

        public static bool SpotterHolds(Dictionary<int, List<GeoPoint>> spots, Mover target) =>
            spots != null && target != null && spots.TryGetValue(target.Id, out List<GeoPoint> at) && at.Any(p => GeoPoint.DistanceNm(p, target.Position) <= SpotterHoldNm);

        // The side's Spot flights up and not returning, by their target (its AI memory's AirMissionTask Spot), each with where it is.
        public static Dictionary<int, List<GeoPoint>> SpotFlights(CampaignState state, string sideId)
        {
            var spots = new Dictionary<int, List<GeoPoint>>();
            if (state == null || sideId == null || !state.AiSides.TryGetValue(sideId, out AI.SideAiState ai) || ai == null)
                return spots;
            foreach (AI.AirMissionTask task in ai.Tasks.OfType<AI.AirMissionTask>())
            {
                if (task.Mission != AI.AirMission.Spot || task.TargetId == 0 || !(state.Flights.FirstOrDefault(f => f.Id == task.MoverId) is Flight flight) || flight.Returning)
                    continue;
                if (!spots.TryGetValue(task.TargetId, out List<GeoPoint> list))
                    spots[task.TargetId] = list = new List<GeoPoint>();
                list.Add(flight.Position);
            }
            return spots;
        }
    }
}
