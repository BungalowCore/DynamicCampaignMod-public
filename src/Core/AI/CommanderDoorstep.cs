using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P4, package B-b, B8: if he stays in port, after 2 days with nothing of his at sea,
    // the waiting peak falls on his supply lanes and the approaches to his port (submarines off the harbour, raiders on his lanes), and on the
    // port where his fleet lies (air raids)) The game master's doorstep peak (Rhythm: Peak.Doorstep, his port holding the most warship
    // strength), for its 24 h, at each plan of a side it runs for (never ForPlayer):
    // - a submarine group on a LaneTask.SubBlockade box CommanderFront.BlockadeOffNm off that port, and a raider (a light surface group of
    //   LightRaidShips or fewer, as RaidTrunks sends, else a submarine group) on a lane raid on his busiest trunk within LightRaidNm of that port;
    //   each a free group in reach first (Rhythm.ReachNm, CanReach; its own strength under the cap), else an arrival of the peak (Rhythm.
    //   DoorstepArrival, Arrival.Box naming its box) given the box once placed; each fitted to half the peak's factor times the warship strength
    //   in that port; both held Rhythm.RaiderStayHours as raiders (Rhythm.RaiderHeld); counted and gated in his port's region (RhythmState.
    //   DoorstepCounted), the raider too, whatever region its trunk lies in;
    // - StrikeBases takes that port first with the peak's two base strikes that day (Rhythm.ExtraStrikes), no scout first (My calls).
    // ((1.0.4: submarines are never part of a peak, this one included) While
    // Rhythm.NoPeakSubmarines is on, no submarine comes for a doorstep peak either: no harbour box, and the raider is a light surface group
    // or nothing (no free submarine group, no submarine arrival).)
    internal sealed partial class Commander
    {
        // (RaidTrunks' light group: four ships or fewer.)
        public const int LightRaidShips = 4;

        private void Doorstep(SideView view, SideAiState ai)
        {
            if (ForPlayer || _rhythm == null || !Rhythm.RunsFor(_state, ai.SideId))
                return;
            // (The doorstep's arrivals placed: given their boxes, once; one whose box is gone (the port no longer his, the trunk gone) let be.)
            foreach (Arrival arrival in ai.Arrivals)
            {
                // ((Rework P6, D) A distraction's arrivals are given their boxes by their own pass: Distractions.)
                if (arrival.Box == null || arrival.Sent || arrival.GroupId == 0 || arrival.Purpose == ArrivalPurpose.Distraction)
                    continue;
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == arrival.GroupId) is TaskForce group))
                {
                    arrival.Sent = true;
                    continue;
                }
                // ((1.0.1, game master takeover, package 2) A lane raider's own group waiting for this box: free for it (Free's itsArrival).)
                if (!Free(ai, group, itsArrival: arrival.Purpose == ArrivalPurpose.Lane))
                {
                    arrival.Sent = ai.TaskOf(group.Id) != null && !(ai.TaskOf(group.Id) is StationTask);
                    continue;
                }
                // ((1.0.1, game master takeover, package 2) A lane raider's arrival (ArrivalPurpose.Lane, Commander.LaneRaids) given its box here
                // too, counted in its trunk's region as any box (not as a doorstep box).)
                if (GiveBox(view, ai, group, arrival.Box, arrival.Region ?? "", doorstep: arrival.Purpose != ArrivalPurpose.Lane) is bool given && !given)
                    continue;
                arrival.Sent = true;
                // ((1.0.1, game master takeover, the extra rule) Given its own arrival's box: no longer a boat sent home idle.)
                BoatTaken(ai, group);
            }
            if (!(Rhythm.PeakUnderWay(_state, ai) is Peak { Doorstep: string portId } peak) || !(_state.Base(portId) is BaseDefinition port)
                || !_state.IsPlayerSide(_state.OwnerOf(port.id)))
                return;
            double cap = 0.5 * peak.Factor * _rhythm.PortStrength(port.id);
            if (cap <= 0)
                return;
            string region = peak.Region ?? "";
            // (The harbour's box: a free submarine group in reach first, else an arrival.)
            if (!Rhythm.NoPeakSubmarines && !peak.DoorstepSub && OffPort(port, view.Bases, BlockadeOffNm) is (GeoPoint off, double _))
            {
                string box = LaneTask.SubBlockade + ":" + port.id;
                TaskForce boat = Boats(view, ai, off, cap, Rhythm.ReachNm).FirstOrDefault(t => GiveBox(view, ai, t, box, region) == true);
                if (boat != null || _rhythm.DoorstepArrival(ai.SideId, ai, peak, raider: false, off, box, cap) != null)
                    peak.DoorstepSub = true;
            }
            // (The raider on his busiest trunk within LightRaidNm of the port: a free light group, else a free submarine group, else an arrival.)
            if (!peak.DoorstepRaider && EnemyTrunks(view)?.FirstOrDefault(t => GeoPoint.DistanceNm(t.Center, At(port)) <= LightRaidNm) is Lane trunk)
            {
                string box = LaneRaid + ":" + trunk.Key;
                double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, trunk.Center);
                IEnumerable<TaskForce> light = Fleet(view).Where(t => t.Ships.Count <= LightRaidShips && Free(ai, t) && !Beaten(ai, t) && Sortie(t) && KindOf(t) != GroupKind.Patrol
                                                                      && Strength(t) <= cap + 1e-6 && Nm(t) <= LightRaidNm)
                    .OrderBy(Nm).ThenBy(t => t.Id);
                TaskForce raider = (Rhythm.NoPeakSubmarines ? light : light.Concat(Boats(view, ai, trunk.Center, cap, LightRaidNm)))
                    .FirstOrDefault(t => GiveBox(view, ai, t, box, region) == true);
                if (raider != null || _rhythm.DoorstepArrival(ai.SideId, ai, peak, raider: true, trunk.Center, box, cap) != null)
                    peak.DoorstepRaider = true;
            }
        }

        // The free attack submarine groups of the side within `nm` of `at`, no stronger than `cap`, nearest first (as Blockade's boats).
        private IEnumerable<TaskForce> Boats(SideView view, SideAiState ai, GeoPoint at, double cap, double nm) =>
            Fleet(view).Where(t => Submarines(t) && !Ballistic(t) && _state.Definition.patrols.All(p => p.force != t.Name) && Free(ai, t) && !Beaten(ai, t)
                                   && Strength(t) <= cap + 1e-6 && GeoPoint.DistanceNm(t.Position, at) <= nm)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, at)).ThenBy(t => t.Id);

        // `group` given the doorstep's `box` ("subblockade:<port>", "laneraid:<trunk>"), held Rhythm.RaiderStayHours, through the gate of his
        // port's `region` and counted there (DoorstepCounted): true given; false not now (out of reach, over the top, no box point it can sail
        // to); null the box is gone (the port no longer his, the trunk gone).
        // ((1.0.1, game master takeover, package 2) `doorstep` false: a lane raider's box (Commander.LaneRaids), counted where its box lies, not
        // kept in DoorstepCounted.)
        private bool? GiveBox(SideView view, SideAiState ai, TaskForce group, string box, string region, bool doorstep = true)
        {
            int colon = box.IndexOf(':');
            if (colon <= 0)
                return null;
            string kind = box.Substring(0, colon), key = box.Substring(colon + 1);
            GeoPoint at;
            double bearing;
            string name;
            if (kind == LaneTask.SubBlockade)
            {
                if (!(_state.Base(key) is BaseDefinition port) || !_state.IsPlayerSide(_state.OwnerOf(port.id)) || !(OffPort(port, view.Bases, BlockadeOffNm) is (GeoPoint off, double heading)))
                    return null;
                (at, bearing, name) = (off, heading, port.name);
            }
            else if (kind == LaneRaid && EnemyTrunks(view)?.FirstOrDefault(t => t.Key == key) is Lane trunk)
                (at, bearing, name) = (trunk.Center, GeoPoint.BearingDeg(group.Position, trunk.Center), trunk.Name);
            else
                return null;
            if (!CanReach(view, group, at) || FarFromHome(group, at, 0))
                return false;
            double strength = Strength(group);
            if (!Rhythm.Allows(_state, ai, region, strength, group.Id, asw: false, commit: false))
                return false;
            if (AssignBox(ai, group, kind, key, name, at, bearing, LaneBarrierNm / 2, Rhythm.RaiderStayHours) == null)
                return false;
            Rhythm.Allows(_state, ai, region, strength, group.Id, asw: false, commit: true);
            if (doorstep)
                ai.Rhythm.DoorstepCounted[group.Id] = region;
            return true;
        }
    }
}
