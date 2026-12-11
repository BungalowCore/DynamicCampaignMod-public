using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (1.0.1, game master takeover, package 2: about one raider per sea area per week, staying two
    // days, instead of half its submarines on his trunks) The game master's lane raiders, on a side it owns (Rhythm.OwnsSide), at each of its plans:
    // - each sea region holding a trunk segment of his clear of his bases (EnemyTrunks: LaneClearNm, the busiest trunks first) gets at most one
    //   lane raider a week (LaneRaidDays), the regions in the order of their busiest trunk: its week (RhythmState.LaneWeek, saved by region)
    //   opens LaneRaidDays after the last one opened and after its last raider (RhythmState.LaneRaidAt), and far from the side's ports it goes
    //   only on that week's far-sea roll at its busiest trunk (Rhythm.FarRollOn on the week's first day: the far-sea factor's values untouched,
    //   one roll a week, so a far region gets about a quarter of the weeks); ((package 2, M2: the near battle's guard)
    //   never a region where his groups are counted (its Ours): the rhythm's share presses him there, and nothing of the lane raiders feeds
    //   back into what comes at him (no boat the share could send at him, a waiting raider no other pass's, their own numbering);
    // - within a region the busiest trunk first, one no box of the side already holds (a lane raid on it, a barrier near it) and none of its
    //   lane raiders' arrivals is still waiting for;
    // - a free attack submarine group of the side in reach first (Rhythm.ReachNm; a nuclear one for a trunk beyond DieselLaneNm of its naval
    //   bases, else a diesel one if one can, else any, as the barriers took theirs; never ballistic, never a standing patrol's; ((package 2, M2) never one the share could send at him: not in a region where his groups are counted, not within ReachNm of a group of
    //   his at sea), through the gate (Paced: the region's top, Back's quiet) and counted, given the trunk's box held from its giving to its
    //   station (Commander.HoldsLane) and Rhythm.RaiderStayHours (48 h) there;
    // - else an arrival (ArrivalPurpose.Lane, Rhythm.LaneArrival): in open ocean a submarine group, in its own waters perhaps a light surface
    //   group of LightRaidShips or fewer (the cast's own "what kind, by where"); for a trunk beyond DieselLaneNm a nuclear submarine group only,
    //   as the free boats; never capital nor patrol craft, inside the ship cap (a refusal ends the arrivals for that plan), placed by
    //   the cast's sea test, counted in the region while due (Rhythm.Measure) and given its box once placed (Doorstep's loop: GiveBox, the
    //   region's top, counted), held as the free boat's; placed and waiting for its box, no other pass's (Free: _laneWaiting); numbered on its
    //   own (SideAiState.LaneArrivalsMade, ids below 0), so it never shifts which group any other arrival draws;
    // - an offensive's raiders (P6, LaneTask.Distraction) and the doorstep peak's raider come on top, as before.
    // Nothing per step: once a plan, a few trunks looked at.
    internal sealed partial class Commander
    {
        // (One a week per area.) ((1.0.4: fewer lane raids and spawns far away, lane boats every 3 weeks) One per area every three weeks: the "week" of the rules above is these LaneRaidDays.)
        public const double LaneRaidDays = 21;

        // ((Package 2, M2) This round's lane raiders brought in, placed and still waiting for their box (PlanRound; Free).)
        private readonly HashSet<int> _laneWaiting = new HashSet<int>();

        // (The tests' counts: lane raids given to a free boat, lane raiders decided as arrivals.)
        internal int LaneRaidsGiven { get; private set; }
        internal int LaneRaidArrivals { get; private set; }

        // ((1.0.1, game master takeover, packages 3-6: the long run's before-and-after) The air raids at his groups launched (StrikeAt), the base
        // and rail strikes made (air or sea), by the enemy's commander (never the player's commanders' instance). Counts only.)
        internal int RaidsLaunched { get; private set; }
        internal int LandStrikesMade { get; private set; }

        private void LaneRaids(SideView view, SideAiState ai)
        {
            if (!OwnsRound(ai) || _rhythm == null || !(EnemyTrunks(view) is List<Lane> trunks) || trunks.Count == 0)
                return;
            RhythmState r = ai.Rhythm;
            List<TaskForce> boats = null;
            List<GeoPoint> his = null;
            bool capped = false;
            // (GroupBy keeps the order of each region's first trunk: the busiest first.)
            foreach (IGrouping<string, Lane> region in trunks.GroupBy(t => Rhythm.RegionKey(_state, t.Center)))
            {
                // ((Package 2, M2: the near battle's guard) Never in a region where his groups are counted (its Ours): there
                // the rhythm's share already presses him under its top (Paced's lane rule reads it so too), and a raider there would take from
                // that top, so the battle elsewhere's sends could change what comes at him through it. Its week waits until he is gone.)
                if (r.Pace.TryGetValue(region.Key, out RegionPace pace) && pace.Ours > 0)
                    continue;
                // ((Package 2, S1) Its week: open LaneRaidDays after the last opened and after its last raider; its far-sea roll once
                // for the week (Rhythm.FarRollOn on the week's first day, at its busiest trunk), not each day of it.)
                bool had = r.LaneRaidAt.TryGetValue(region.Key, out DateTime last);
                if (!r.LaneWeek.TryGetValue(region.Key, out DateTime week) || (_state.Now - week).TotalDays >= LaneRaidDays && (!had || (_state.Now - last).TotalDays >= LaneRaidDays))
                    r.LaneWeek[region.Key] = week = _state.Now;
                if (had && last >= week)
                    continue;
                if (!Rhythm.FarRollOn(_state, ai.SideId, region.First().Center, "lane", week))
                    continue;
                foreach (Lane trunk in region)
                {
                    string box = LaneRaid + ":" + trunk.Key;
                    if (ai.Tasks.OfType<LaneTask>().Any(l => l.Lane == box || l.Kind == null && GeoPoint.DistanceNm(l.Center, trunk.Center) < LaneClearNm)
                        || ai.Arrivals.Any(a => a.Box == box && !a.Sent))
                        continue;
                    // ((Package 2, M2: the near battle's guard) Never a boat the share could send at him: none in a region where
                    // his groups are counted, none within Rhythm.ReachNm of a group of his at sea. Which boats are free there follows the share's and
                    // the battle elsewhere's sends; taking one would change what comes at him.)
                    his ??= _state.TaskForces.Where(t => _state.IsPlayerSide(t.SideId) && t.AtSea && t.Convoy == null && t.Ships.Count > 0).Select(t => t.Position).ToList();
                    boats ??= Fleet(view).Where(t => Submarines(t) && !Ballistic(t) && _state.Definition.patrols.All(p => p.force != t.Name) && Free(ai, t, idleBoat: true) && !Beaten(ai, t)
                                                     && ai.TaskOf(t.Id) is not LaneTask && !Rhythm.HisCountedAt(_state, ai, t.Position)
                                                     && his.All(p => GeoPoint.DistanceNm(p, t.Position) > Rhythm.ReachNm)).ToList();
                    double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, trunk.Center);
                    // (Through the gate; the week's roll above stands for Paced's own lane roll.)
                    List<TaskForce> able = boats.Where(t => Nm(t) <= Rhythm.ReachNm && !Spurned(ai, t, box) && CanReach(view, t, trunk.Center)
                                                            && AiTask.SeaDaysLeft(_state, _catalog, t) >= SeaDaysShare(t) && Paced(ai, t, trunk.Center))
                        .OrderBy(Nm).ThenBy(t => t.Id).ToList();
                    // ((Package 6) Its commanders' styles steer which boat goes first: StyleRank.)
                    able = StyleRank(view, ai, able, Nm, trunk.Center);
                    TaskForce boat = trunk.FromHomeNm > DieselLaneNm ? Prefer(able.Where(Nuclear), RaidMissions, Nm)
                        : Prefer(able.Where(t => !Nuclear(t)), RaidMissions, Nm) ?? Prefer(able, RaidMissions, Nm);
                    if (boat != null && AssignBox(ai, boat, LaneRaid, trunk.Key, trunk.Name, trunk.Center, GeoPoint.BearingDeg(boat.Position, trunk.Center), LaneBarrierNm / 2,
                                                  Rhythm.RaiderStayHours) != null)
                    {
                        Paced(ai, boat, trunk.Center, commit: true);
                        // ((The extra rule) A boat sent home idle given a lane raid is the lane's now: SideAiState.IdleBoats.)
                        BoatTaken(ai, boat);
                        boats.Remove(boat);
                        r.LaneRaidAt[region.Key] = _state.Now;
                        LaneRaidsGiven++;
                        break;
                    }
                    // ((Package 2, S2) The cap refused one: no more arrivals this plan (free boats still may go).)
                    if (capped)
                        continue;
                    if (_rhythm.LaneArrival(ai.SideId, ai, region.Key, trunk.Center, box, out capped, nuclear: trunk.FromHomeNm > DieselLaneNm) != null)
                    {
                        r.LaneRaidAt[region.Key] = _state.Now;
                        LaneRaidArrivals++;
                        break;
                    }
                }
            }
        }
    }

    internal sealed partial class Rhythm
    {
        // ((1.0.1, game master takeover, package 2) A lane raider's arrival for `box` ("laneraid:<trunk>") near `goal` in `region`
        // (Commander.LaneRaids): a submarine group, or in the side's own waters perhaps a light surface group of Commander.LightRaidShips or fewer
        // (Cast.Decide keeps open ocean to submarines), never capital nor patrol craft, inside the ship cap (Capped); none in Back's quiet there
        // nor past the region's top (Allows, its strength as drawn). `nuclear`: a trunk beyond Commander.DieselLaneNm of the side's naval bases
        // takes a nuclear submarine group only (a template whose every class is nuclear), as the free boats' rule (a diesel or a light group
        // brought in out there could never sail to its box and home: Commander.CanReach). Null: none can be had; `capped` then whether the ship
        // cap refused it ((package 2, S2) the caller tries no more arrivals that plan; no second draw after a refusal here).
        internal Arrival LaneArrival(string sideId, SideAiState ai, string region, GeoPoint goal, string box, out bool capped, bool nuclear = false)
        {
            capped = false;
            string drawFor = string.IsNullOrEmpty(region) ? null : region;
            bool Boat(GroupTemplateDefinition t) => !CapitalTemplate(t) && !PatrolTemplate(t) && t.kind == "submarine"
                                                    && (!nuclear || t.slots.All(s => s.classes.Keys.All(c => _catalog.Ship(c) is ShipSpec spec && spec.Nuclear)));
            bool Light(GroupTemplateDefinition t) => !nuclear && !CapitalTemplate(t) && !PatrolTemplate(t) && t.kind != "submarine" && t.Least <= Commander.LightRaidShips;
            if (Quiet(_state, ai, region ?? ""))
                return null;
            int refused = _cast.CapRefused;
            Arrival arrival = _cast.Decide(sideId, drawFor, ArrivalPurpose.Lane, goal: goal, allow: t => Boat(t) || Light(t));
            if (arrival == null && _cast.CapRefused > refused)
            {
                capped = true;
                return null;
            }
            // (A surface group drawn larger than a light group: none, a submarine group instead.)
            if (arrival != null && arrival.Classes.Count > Commander.LightRaidShips && !arrival.Classes.All(_catalog.IsSubmarine))
            {
                ai.Arrivals.Remove(arrival);
                arrival = null;
            }
            arrival ??= _cast.Decide(sideId, drawFor, ArrivalPurpose.Lane, "submarine", goal, allow: Boat);
            capped = arrival == null && _cast.CapRefused > refused;
            if (arrival == null)
                return null;
            if (!Allows(_state, ai, region, _cast.StrengthOf(arrival.Classes), -1, asw: false, commit: false))
            {
                ai.Arrivals.Remove(arrival);
                return null;
            }
            arrival.Box = box;
            return arrival;
        }
    }
}
