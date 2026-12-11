using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // The commander's work at the front (0.19), besides Commander.cs:
    // - its depots defended hard: a guard group at each depot naval base (GuardDepots); an enemy group within
    //   DepotThreatNm of one met with DepotInterceptShare of its strength (two groups if one isn't enough) and struck from
    //   the air too (Defend);
    // - its own ports lost retaken first and at once (Invade: Lost; 0.22 R4b: those its landings took too, weighted by worth,
    //   neither the respite after a capture nor another landing under way holding a retake back, and forces shifted to the front
    //   that lost them: BalanceFronts);
    // - intel on the enemy's submarines (LearnSubmarines: ocean surveillance near its coasts and bastions, agents when one
    //   sails, radio intercepts anywhere, sightings), and searches for them: patrol aircraft first, else an ASW group
    //   (HuntLeads);
    // - blockades (Blockade): a surface group off his "next" port (the nearest to ours, not a depot) under its fighters, a
    //   submarine off any of his ports, the depot feeding the most of his bases first;
    // - scouting by light surface groups (ScoutBySea while its aircraft can't, ScoutAhead of a landing or a big group's
    //   sortie);
    // - forward basing (ForwardBase): stations and squadrons moved up to its ports and fields nearer the front, and
    //   patrols on the approaches to the ports it took (Approaches). Depots stay where they are.
    internal sealed partial class Commander
    {
        public const double DepotThreatNm = 500, DepotInterceptShare = 1.2;
        public const double SurveillanceNm = 300, SurveillanceChance = 0.08, SurveillanceRadiusNm = 60, AgentChance = 0.3, AgentRadiusNm = 40,
                            RadioChance = 0.01, RadioRadiusNm = 120, SightingRadiusNm = 20, LeadHours = 24, HuntReachNm = 600, HuntHours = 36, HuntBoxNm = 40;
        public const double BlockadeOffNm = 60, ScoutAheadNm = 300, ScoutShortNm = 100, ScoutHours = 36, ScoutBarrierNm = 30;
        public const double FrontNm = 800, ForwardGainNm = 300, ForwardFuelT = 1000, ForwardJetFuelT = 100, ApproachOffNm = 80;
        public const int ScoutMaxShips = 3, FieldCapacity = 48, BlockadeChoices = 3;

        // A base of its own (campaign.json's side) the enemy holds now; (0.22 R4b, the losing experiment: Sasebo, which its opening
        // landings took and the player took back, wasn't one) or one its landings took (SideAiState.Conquered) and lost again.
        private bool Lost(SideView view, SideAiState ai, BaseDefinition b) =>
            (b.side == view.SideId || ai.Conquered.Contains(b.id)) && _state.OwnerOf(b.id) is string owner && owner != view.SideId;

        // Nothing to do but wait (no task, or a station that isn't a depot's guard; not a guard in port, nor a force with a
        // standing patrol, which takes it up: AssignStandingPatrols): free for the front's standing work. (0.24.1, A4: nor a group put
        // out on a filler patrol, LaneTask.Sortie: it is free for any real work that turns up.)
        // ((1.0.1, game master takeover, package 3) Or on its way home idle (ReturnTask.Idle, a side the game master owns): its patrol craft
        // may still take a coastal box (CoastalPatrols).)
        private bool Idle(SideAiState ai, TaskForce t) =>
            !_guards.Contains(t.Id) && !_reserved.Contains(t.Id) && !_distraction.Contains(t.Id) && _state.Definition.patrols.All(p => p.force != t.Name)
            && ai.TaskOf(t.Id) is null or StationTask { Homeward: false, Guard: false, FallBack: false } or LaneTask { Kind: LaneTask.Sortie } or ReturnTask { Idle: true }
            // (Never a timed attack's arrival arm not yet sent at him.)
            && !AttackArrival(ai, t)
            && !Resting(ai, t);

        // This round's depot guards in port (GuardDepots; cleared each Plan).
        private readonly HashSet<int> _guards = new HashSet<int>();
        // This round's warship groups kept in a port where a landing waits for its escort (Invade, 0.22): not sent elsewhere.
        private readonly HashSet<int> _reserved = new HashSet<int>();
        // ((Rework P6, package E) This round's groups placed for a distraction of the side's (Free: never the share's).)
        private readonly HashSet<int> _distraction = new HashSet<int>();

        // A depot's guard (in port there, or on its guard station; 0.22 R4, a patrol group on its coastal patrol there) against an
        // enemy within DepotThreatNm of that depot.
        private bool Guarding(SideAiState ai, TaskForce t, GeoPoint enemy)
        {
            string depot = ai.TaskOf(t.Id) switch
            {
                StationTask { Guard: true, Homeward: false } s => s.AnchorId,
                LaneTask { Kind: LaneTask.Coastal } l when CoastalPort(l) is BaseDefinition port && _state.IsDepot(port) => port.id,
                _ => _guards.Contains(t.Id) ? t.PortId : null,
            };
            return depot != null && GeoPoint.DistanceNm(At(_state.Base(depot)), enemy) <= DepotThreatNm;
        }

        // A box this group found no way to lately (SideAiState.GaveUpLane, Commander.LaneRespiteHours).
        private bool Spurned(SideAiState ai, TaskForce t, string lane) =>
            ai.GaveUpLane.TryGetValue($"{t.Id}:{lane}", out DateTime when) && (_state.Now - when).TotalHours < LaneRespiteHours;

        private List<BaseDefinition> HisBases(SideView view) =>
            _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && owner != view.SideId).ToList();

        private GeoPoint At(BaseDefinition b) => _state.Position(b);

        // Whether a group can sail to a point at all, from where it is or its port: one sea basin (NavGrid.SameSea, no search).
        private bool SeaReach(TaskForce t, GeoPoint p) => _orders.Nav.SameSea(t.AtSea || t.PortId == null ? t.Position : At(_state.Base(t.PortId)), p);

        // --- Depots ------------------------------------------------------------------------------------------

        // Each of its depot naval bases keeps a guard: one on a guard station off it (StationTask.Guard), else its strongest
        // warship group in port there with nothing to do (kept there this round: _guards), else the nearest idle warship
        // group at sea is put on a guard station. A guard does nothing else but meet a threat to its depot (Free, Guarding).
        // (0.22 R4: small craft free up other red ships for other tasks) A patrol group there guards it first:
        // on its coastal patrol off the depot (CoastalPatrols), or in port there (the strongest of them; it may still go on that
        // patrol, staying the guard), so the larger groups that held the guard go free.
        private void GuardDepots(SideView view, SideAiState ai)
        {
            foreach (BaseDefinition depot in view.Bases.Where(b => _state.IsDepot(b) && b.kind == BaseKind.NavalBase))
            {
                if (ai.Tasks.OfType<StationTask>().Any(s => s.Guard && !s.Homeward && s.AnchorId == depot.id)
                    || ai.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Coastal && CoastalPort(l) == depot))
                    continue;
                // ((Rework B3: light mission preference) Among the first few of the same sort (patrol craft or not) and nearly as
                // strong (within PreferSlack of the strongest: the strongest-first order's equals), a group whose template lists "coastal":
                // Prefer. Patrol craft come first as before; the preference shows only among larger groups: a coastal frigate or
                // district group before a fleet destroyer group.)
                // ((R5c) Never a beaten group resting in port: "given no task", nor the coastal patrol or Defend a guard gets.)
                TaskForce inPort = Prefer(Fleet(view).Where(t => Combatant(t) && !t.AtSea && t.PortId == depot.id && ai.TaskOf(t.Id) == null
                                                                && _state.Definition.patrols.All(p => p.force != t.Name) && !Resting(ai, t) && !AttackArrival(ai, t))
                    .OrderBy(t => PatrolCraft(t) ? 0 : 1).ThenByDescending(Strength),
                    GuardMissions, (head, t) => PatrolCraft(head) == PatrolCraft(t) && Strength(t) >= Strength(head) * (1 - PreferSlack));
                if (inPort != null)
                {
                    _guards.Add(inPort.Id);
                    continue;
                }
                // ((Rework B3) Of the nearest few at sea, a group whose template lists "coastal": Prefer.)
                TaskForce guard = Prefer(Fleet(view).Where(t => Sortie(t) && t.AtSea && Idle(ai, t) && AiTask.NeedsPort(_state, _catalog, t) == null && !FarFromHome(t, At(depot)))
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, At(depot))), GuardMissions, t => GeoPoint.DistanceNm(t.Position, At(depot)));
                if (guard == null)
                    continue;
                Drop(guard);
                Assign(ai, new StationTask { MoverId = guard.Id, AnchorId = depot.id, Guard = true, Point = StationPoint(view, ai, guard, depot.id) });
            }
        }

        // An enemy group within DepotThreatNm of one of its depots.
        private bool NearDepot(SideView view, GeoPoint p) => view.Bases.Any(b => _state.IsDepot(b) && GeoPoint.DistanceNm(At(b), p) <= DepotThreatNm);

        // --- The enemy's submarines --------------------------------------------------------------------------

        // Every plan, for each of the enemy's submarine groups at sea (the truth, as the player's Admiralty learns it,
        // by chance, seeded by side, boat and hour): one its sensors hold is a lead where seen (a sighting); else, in the
        // waters it watches (SurveillanceNm of its pre-war naval bases it still holds and its bastions: held patrols; 0.23.1,
        // the 0.23 audit's C3: 300 nm, near its coasts and bastions as the 0.19 brief said, and not off the ports it
        // took; it was 900 nm of every naval base it held, and the player's opening submarines were found on day 1), ocean
        // surveillance (SurveillanceChance an hour, within SurveillanceRadiusNm); one that sailed within the hour, an agent
        // (AgentChance, AgentRadiusNm); anywhere, a radio intercept (RadioChance an hour, RadioRadiusNm). Leads last LeadHours.
        private void LearnSubmarines(SideView view, SideAiState ai)
        {
            ai.SubLeads.RemoveAll(l => (_state.Now - l.Learnt).TotalHours > LeadHours);
            List<GeoPoint> watched = view.Bases.Where(b => b.kind == BaseKind.NavalBase && b.side == view.SideId && !b.captured).Select(At)
                .Concat(_state.Definition.patrols.Where(p => p.hold && _state.Definition.forces.Any(f => f.name == p.force && f.side == view.SideId))
                    .SelectMany(p => p.points.Select(x => new GeoPoint(x[0], x[1]))))
                .ToList();
            // ((Rework P3, quiet boats: a boat its units hold is a sighting and is chased; one they do not hold falls to the chance leads
            // that were always there, now seeded from the game's seed) Its units' picture (Picture), not the plan's truth; the rolls by the
            // game's seed (GroupTemplates.SeedOf), the side, the boat and the hour.)
            List<KnownEnemy> held = Picture(view);
            foreach (TaskForce boat in _state.TaskForces.Where(t => t.SideId != view.SideId && t.AtSea && t.Convoy == null && Submarines(t)))
            {
                if (held.FirstOrDefault(e => e.MoverId == boat.Id && Holds(view, e)) is KnownEnemy seen)
                {
                    Lead(ai, boat.Id, seen.Position, Math.Max(SightingRadiusNm, seen.UncertaintyNm), "a sighting");
                    continue;
                }
                // (The game's seed for the enemy only: the player's own commanders roll as they did. ((R6) And only for a side the game master runs for, after its takeover (Rhythm.RunsFor): the tutorial's enemy and any side before
                // its takeover roll as they did.)
                var rng = new Random(Seed(ForPlayer || !Rhythm.RunsFor(_state, view.SideId) ? $"{view.SideId}:{boat.Id}:{_state.Now:yyyyMMddHH}" : $"{GroupTemplates.SeedOf(_state)}:{view.SideId}:{boat.Id}:{_state.Now:yyyyMMddHH}"));
                bool inWatchedWaters = watched.Count > 0 && watched.Min(p => GeoPoint.DistanceNm(p, boat.Position)) <= SurveillanceNm;
                bool justSailed = boat.SailedAt != default && (_state.Now - boat.SailedAt).TotalHours < CampaignAI.PlanEveryHours;
                if (inWatchedWaters && rng.NextDouble() < SurveillanceChance)
                    Lead(ai, boat.Id, Blur(rng, boat.Position, SurveillanceRadiusNm), SurveillanceRadiusNm, "ocean surveillance");
                else if (justSailed && rng.NextDouble() < AgentChance)
                    Lead(ai, boat.Id, Blur(rng, boat.Position, AgentRadiusNm), AgentRadiusNm, "an agent");
                else if (rng.NextDouble() < RadioChance)
                    Lead(ai, boat.Id, Blur(rng, boat.Position, RadioRadiusNm), RadioRadiusNm, "a radio intercept");
            }
        }

        // A search under way for the boat (`box`, its `searcher`'s) moved to the fresher `lead`: its points those of the new box it can sail to;
        // none: it keeps the old box. ((Rework P) For a group held to its navy's home waters, only the new points within them, as
        // AssignBox gives them (HomePoints).) True: moved.
        internal bool MoveHunt(SideAiState ai, LaneTask box, TaskForce searcher, SubLead lead)
        {
            List<GeoPoint> points = HomePoints(ai, searcher, Barrier(lead.At, GeoPoint.BearingDeg(searcher.Position, lead.At), Math.Min(HuntBoxNm, lead.RadiusNm))
                .Where(p => !StationTask.NearPort(_state, searcher.SideId, p) && SeaReach(searcher, p)));
            if (points.Count == 0)
                return false;
            box.Center = lead.At;
            box.Points.Clear();
            box.Points.AddRange(points);
            box.Plotted = false;
            return true;
        }

        // The boat's lead, the newest; hunted again only if it has moved out of the old one's circle.
        private void Lead(SideAiState ai, int moverId, GeoPoint at, double radiusNm, string source)
        {
            SubLead old = ai.SubLeads.FirstOrDefault(l => l.MoverId == moverId);
            bool moved = old == null || GeoPoint.DistanceNm(old.At, at) > old.RadiusNm;
            ai.SubLeads.Remove(old);
            ai.SubLeads.Add(new SubLead { MoverId = moverId, At = at, RadiusNm = radiusNm, Learnt = _state.Now, Source = source, Hunted = !moved && old.Hunted });
        }

        // Somewhere within a share of the radius of the truth.
        private static GeoPoint Blur(Random rng, GeoPoint at, double radiusNm) => GeoPoint.Offset(at, rng.NextDouble() * 360, rng.NextDouble() * radiusNm * 0.7);

        // Leads not yet hunted: patrol aircraft search the area if any can reach it (MPA first), else the nearest free
        // group with an ASW ship within HuntReachNm searches it for HuntHours (LaneTask.Hunt); a submarine it then finds near
        // the search is chased as near its bases (Hunt). (0.25) The player's boats by the group alone (AirHunts).
        private void HuntLeads(SideView view, SideAiState ai)
        {
            foreach (SubLead lead in ai.SubLeads.Where(l => !l.Hunted).OrderBy(l => NearestBaseNm(view, l.At)).ToList())
            {
                // (A search for the boat under way elsewhere moves to the fresher lead.)
                if (ai.Tasks.OfType<LaneTask>().FirstOrDefault(h => h.Kind == LaneTask.Hunt && h.Lane == LaneTask.Hunt + ":" + lead.MoverId) is LaneTask box
                    && _state.TaskForces.FirstOrDefault(t => t.Id == box.MoverId) is TaskForce searcher)
                {
                    MoveHunt(ai, box, searcher, lead);
                    lead.Hunted = true;
                    continue;
                }
                // (0.25: enemy aircraft do not make a contact with a sub.) Not by air at the player's boats (AirHunts): its
                // aircraft never meet them, so a lead on one goes to an ASW group's search, a search by air near it no reason to skip it.
                bool byAir = AirHunts(view, lead.MoverId);
                if (ai.Tasks.Any(t => t is InterceptTask { Homeward: false } i && i.TargetId == lead.MoverId
                                      || byAir && t is AirMissionTask { Mission: AirMission.Search } a && GeoPoint.DistanceNm(a.Point, lead.At) < lead.RadiusNm)
                    || byAir && Launch(view, ai, AirRole.Asw, lead.At, 2, AirMission.Search, 0))
                {
                    lead.Hunted = true;
                    continue;
                }
                // ((Rework B3: light mission preference) Of the nearest few, a group whose template lists "hunt" or "asw": Prefer.)
                TaskForce hunter = Prefer(Fleet(view).Where(t => Sortie(t) && Free(ai, t) && !Beaten(ai, t) && !Spurned(ai, t, LaneTask.Hunt + ":" + lead.MoverId) && SubHunter(ai, t)
                                                              && GeoPoint.DistanceNm(t.Position, lead.At) <= HuntReachNm && CanReach(view, t, lead.At) && !FarFromHome(t, lead.At)
                                                              && Paced(ai, t, lead.At, asw: true))
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, lead.At)), HuntMissions, t => GeoPoint.DistanceNm(t.Position, lead.At));
                // ((Rework P3) Under its region's top: the game master's gate, the filter above. (R10) Counted only
                // once its box is given.)
                if (hunter == null)
                    continue;
                lead.Hunted = AssignBox(ai, hunter, LaneTask.Hunt, lead.MoverId.ToString(), "a submarine", lead.At, GeoPoint.BearingDeg(hunter.Position, lead.At),
                    Math.Min(HuntBoxNm, lead.RadiusNm), HuntHours) != null;
                if (lead.Hunted)
                    Paced(ai, hunter, lead.At, asw: true, commit: true);
            }
        }

        // --- Blockades ---------------------------------------------------------------------------------------

        // A blockade let go when its port is no longer his. A surface blockade, one at a time, off his "next" port (of
        // his ports not depots, the BlockadeChoices nearest to ours, the first whose box its fighters reach: not
        // overextended to the depot ports), by the nearest idle warship group of two ships or more; a submarine
        // blockade, one at a time, off any of his ports (that rule does not apply to submarines), the depot
        // feeding the most of his bases first, by a boat as for a lane (nuclear far, a diesel near). Its box: BlockadeOffNm
        // out on the port's way to our nearest naval base, a barrier across it. Blockading groups get fighter cover (Cover).
        private void Blockade(SideView view, SideAiState ai)
        {
            List<BaseDefinition> his = HisBases(view), ports = his.Where(b => b.kind != BaseKind.AirBase).ToList();
            foreach (LaneTask gone in ai.Tasks.OfType<LaneTask>().Where(l => l.Kind is LaneTask.Blockade or LaneTask.SubBlockade
                                                                             && ports.All(p => l.Lane != l.Kind + ":" + p.id)).ToList())
                LetGo(ai, gone);
            if (!ai.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Blockade))
            {
                foreach (BaseDefinition port in ports.Where(p => !_state.IsDepot(p)).OrderBy(p => NearestBaseNm(view, At(p))).Take(BlockadeChoices))
                {
                    if (OffPort(port, view.Bases, BlockadeOffNm) is not (GeoPoint at, double bearing) || !UnderOurFighters(view, at))
                        continue;
                    // ((Rework B3: light mission preference) Of the nearest few, a group whose template lists "blockade": Prefer.)
                    TaskForce group = Prefer(Fleet(view).Where(t => Sortie(t) && KindOf(t) != GroupKind.Patrol && Idle(ai, t) && !Beaten(ai, t) && !Spurned(ai, t, LaneTask.Blockade + ":" + port.id) && CanReach(view, t, at)
                                                                    && Paced(ai, t, at, lane: true))
                        .OrderBy(t => GeoPoint.DistanceNm(t.Position, at)), BlockadeMissions, t => GeoPoint.DistanceNm(t.Position, at));
                    // ((Rework P3) Under its region's top: the game master's gate, the filter above; (R10) counted only
                    // once its box is given.)
                    if (group != null && AssignBox(ai, group, LaneTask.Blockade, port.id, port.name, at, bearing, LaneBarrierNm / 2, 0) != null)
                        Paced(ai, group, at, commit: true);
                    break;
                }
            }
            if (!ai.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.SubBlockade))
            {
                List<TaskForce> boats = Fleet(view).Where(t => Submarines(t) && !Ballistic(t) && _state.Definition.patrols.All(p => p.force != t.Name)
                                                               && Free(ai, t) && !Beaten(ai, t) && ai.TaskOf(t.Id) is not LaneTask
                                                               && AiTask.SeaDaysLeft(_state, _catalog, t) >= SeaDaysShare(t)).ToList();
                List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(At).ToList();
                // (Depots first, those within a diesel boat's reach of our naval bases before the far ones (0.21: with Otaru gone
                // Yokosuka fed no more bases than Sydney), then the one feeding the most bases.)
                bool Far(BaseDefinition p) => ours.Count == 0 || ours.Min(o => GeoPoint.DistanceNm(o, At(p))) > DieselLaneNm;
                // ((Rework F3b: depots only in the rear) A fleet base counts as a depot here: the hub its fleet's ports draw from
                // (Yokosuka, no depot any more, still the one feeding Japan's bases); fed = the bases drawing from it directly.)
                bool Hub(BaseDefinition p) => _state.IsDepot(p) || SupplyChain.IsHub(_state, p);
                foreach (BaseDefinition port in ports.OrderByDescending(Hub).ThenBy(Far)
                             .ThenByDescending(p => Hub(p) ? his.Count(b => b.id != p.id && Supply.DefaultSourceOf(_state, b)?.id == p.id) : 0)
                             .ThenBy(p => NearestBaseNm(view, At(p))).Take(BlockadeChoices))
                {
                    if (boats.Count == 0 || ours.Count == 0)
                        return;
                    if (OffPort(port, view.Bases, BlockadeOffNm) is not (GeoPoint at, double bearing))
                        continue;
                    List<TaskForce> able = boats.Where(t => CanReach(view, t, at) && !Spurned(ai, t, LaneTask.SubBlockade + ":" + port.id) && Paced(ai, t, at, lane: true))
                        .OrderBy(t => GeoPoint.DistanceNm(t.Position, at)).ToList();
                    // ((Rework B3) Of the nearest few of the kind it takes, a boat whose template lists "blockade": Prefer. No boat template
                    // of the three campaigns does, so its choice stays as before; a modder's may.)
                    double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, at);
                    TaskForce boat = ours.Min(p => GeoPoint.DistanceNm(p, at)) > DieselLaneNm ? Prefer(able.Where(Nuclear), BlockadeMissions, Nm)
                        : Prefer(able.Where(t => !Nuclear(t)), BlockadeMissions, Nm) ?? Prefer(able, BlockadeMissions, Nm);
                    // ((R10) Counted under its region's top only once its box is given.)
                    if (boat == null)
                        continue;
                    if (AssignBox(ai, boat, LaneTask.SubBlockade, port.id, port.name, at, bearing, LaneBarrierNm / 2, 0) != null)
                        Paced(ai, boat, at, commit: true);
                    return;
                }
            }
        }

        // Some fighter squadron of its reaches the point (a third of its range, as Launch has it).
        private bool UnderOurFighters(SideView view, GeoPoint p) => view.Squadrons.Any(s =>
            _state.OwnerOf(s.BaseId) == view.SideId && LoadoutFor(s, AirRole.AirSuperiority) is (string unit, string loadout) && unit != null
            && GeoPoint.DistanceNm(At(_state.Base(s.BaseId)), p) <= _catalog.Aircraft(unit).RangeNm(_catalog.Aircraft(unit).Loadout(loadout)) / 3);

        // Each sea route from a port to the other side's nearest naval base, by "port>base", once worked out (null: none).
        private readonly Dictionary<string, List<GeoPoint>> _approachRoutes = new Dictionary<string, List<GeoPoint>>();

        // The point `offNm` out from a port on its sea route to the nearest naval base of `toward` (its approach), and the
        // heading there; null if there is none, or the route is shorter than twice that.
        private (GeoPoint, double)? OffPort(BaseDefinition port, IEnumerable<BaseDefinition> toward, double offNm)
        {
            BaseDefinition other = toward.Where(b => b.kind == BaseKind.NavalBase).OrderBy(b => GeoPoint.DistanceNm(At(b), At(port))).FirstOrDefault();
            if (other == null)
                return null;
            string key = port.id + ">" + other.id;
            if (!_approachRoutes.TryGetValue(key, out List<GeoPoint> route))
                _approachRoutes[key] = route = _orders.Nav.FindPath(At(port), At(other));
            if (route == null || route.Count < 2 || NavGrid.LengthNm(route) < 2 * offNm)
                return null;
            return Along(route, offNm);
        }

        // --- Scouting by sea ---------------------------------------------------------------------------------

        // While it knows little and has no aircraft to scout with (Scout), a light group sweeps towards his nearest naval base (ScoutAheadNm out from ours, at most half-way), one at a time, for ScoutHours.
        private void ScoutBySea(SideView view, SideAiState ai, bool airScouts)
        {
            // ((Rework P3: the enemy's scouting stall) What its units hold (Picture), not the plan's truth.)
            if (airScouts || Picture(view).Count(e => e.Kind != ContactKind.Air && Holds(view, e)) >= FewContacts ||ai.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Scout))
                return;
            var pairs = view.Bases.Where(b => b.kind == BaseKind.NavalBase)
                .SelectMany(o => HisBases(view).Where(h => h.kind == BaseKind.NavalBase).Select(h => (Ours: o, His: h)))
                .OrderBy(x => GeoPoint.DistanceNm(At(x.Ours), At(x.His))).ToList();
            if (pairs.Count == 0)
                return;
            var (ours, his) = pairs[0];
            double nm = GeoPoint.DistanceNm(At(ours), At(his)), bearing = GeoPoint.BearingDeg(At(ours), At(his));
            if (!_orders.Nav.TrySnapToSea(GeoPoint.Offset(At(ours), bearing, Math.Min(ScoutAheadNm, nm / 2)), out GeoPoint point))
                return;
            SendScout(view, ai, "towards " + his.name, point, bearing);
        }

        // Ahead of a landing or a big group's sortie (a day ahead along the way): a light group sweeps ScoutShortNm
        // short of where it goes, on its way there, for ScoutHours. `key`: what it scouts ahead of (an enemy force by its id, a
        // landing's target by its base: SendScout).
        private void ScoutAhead(SideView view, SideAiState ai, GeoPoint from, GeoPoint to, string name, string key)
        {
            double bearing = GeoPoint.BearingDeg(to, from);
            if (_orders.Nav.TrySnapToSea(GeoPoint.Offset(to, bearing, Math.Min(ScoutShortNm, GeoPoint.DistanceNm(from, to) / 2)), out GeoPoint point))
                SendScout(view, ai, "ahead, off " + name, point, bearing + 180, "ahead:" + key);
        }

        // The nearest idle light warship group (ScoutMaxShips at most) that can get there. (0.25, audit F24: every hourly interception
        // of the same force sent another group scouting ahead of it) One at a time by its box's key (`key`, else its name: ahead of an
        // enemy force, its id, so each force has its own; by name, every force was "the enemy force"): none while a
        // group still scouts it.
        private void SendScout(SideView view, SideAiState ai, string name, GeoPoint point, double bearing, string key = null)
        {
            key ??= name;
            if (ai.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Scout && l.Lane == LaneTask.Scout + ":" + key))
                return;
            // ((Rework B3: light mission preference) Of the nearest few, a group whose template lists "scout" or "patrol" (no template
            // lists "scout" yet: the patrol groups sweep ahead): Prefer.)
            TaskForce scout = Prefer(Fleet(view).Where(t => Sortie(t) && t.Ships.Count <= ScoutMaxShips && Idle(ai, t) && !Spurned(ai, t, LaneTask.Scout + ":" + key) && CanReach(view, t, point) && !FarFromHome(t, point))
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, point)), ScoutMissions, t => GeoPoint.DistanceNm(t.Position, point));
            if (scout != null)
                AssignBox(ai, scout, LaneTask.Scout, key, name, point, bearing, ScoutBarrierNm, ScoutHours);
        }

        // --- Forward basing ----------------------------------------------------------------------------------

        // Every ReorganiseHours: a group's station anchored at a base more than ForwardGainNm further from his bases than a
        // naval base of its within FrontNm of them that has ForwardFuelT in stock is anchored there (its station follows:
        // Home); a strike or fighter squadron whose field is out of its reach of his bases (a third of its range) flies to a
        // field of its within reach, ForwardGainNm nearer, with jet fuel (ForwardJetFuelT) and room (FieldCapacity), one a
        // round; fighters at a depot's field stay there (its defence), and patrol squadrons where they are (Patrol). Depots aren't moved (depots stay put).
        private void ForwardBase(SideView view, SideAiState ai)
        {
            List<GeoPoint> his = HisBases(view).Select(At).ToList();
            if (his.Count == 0)
                return;
            double Front(BaseDefinition b) => his.Min(p => GeoPoint.DistanceNm(p, At(b)));
            List<BaseDefinition> forward = view.Bases.Where(b => b.kind == BaseKind.NavalBase && Front(b) <= FrontNm && _state.StockOf(b.id).ShipFuelT >= ForwardFuelT).ToList();
            foreach (StationTask station in ai.Tasks.OfType<StationTask>().Where(s => !s.Homeward && !s.Guard && !s.FallBack && s.AnchorId != null
                                                                                 && !(_state.TaskForces.FirstOrDefault(t => t.Id == s.MoverId) is TaskForce g && PatrolCraft(g))))
            {
                BaseDefinition anchor = _state.Base(station.AnchorId);
                BaseDefinition nearer = forward.Where(b => Front(b) <= Front(anchor) - ForwardGainNm).OrderBy(b => GeoPoint.DistanceNm(At(b), At(anchor))).FirstOrDefault();
                if (nearer != null)
                    station.AnchorId = nearer.id;
            }
            ForwardSquadron(view, ai, his);
        }

        // ForwardBase's squadron half: the first squadron it moves (its ferry launched), or nulls. ((1.0.5, B5) The seam, as A3's `allied`:
        // `mayMove` and `mayGo` (the squadron, and its field and a field it may fly to) null for the enemy's commanders, whose pass is as before;
        // his side's commanders pass their own (AlliedAirBasing).)
        private (Squadron Squadron, BaseDefinition From, BaseDefinition To) ForwardSquadron(SideView view, SideAiState ai, List<GeoPoint> his,
                                                                                             Func<Squadron, bool> mayMove = null, Func<BaseDefinition, BaseDefinition, bool> mayGo = null)
        {
            double Front(BaseDefinition b) => his.Min(p => GeoPoint.DistanceNm(p, At(b)));
            foreach (Squadron squadron in view.Squadrons.Where(s => _state.OwnerOf(s.BaseId) == view.SideId && Rested(ai, s)
                                                                     && !s.Airframes.Any(a => Patrol(a.UnitIni))
                                                                     && !ai.Tasks.OfType<AirMissionTask>().Any(t => t.SquadronId == s.Id)
                                                                     && (mayMove == null || mayMove(s))))
            {
                BaseDefinition field = _state.Base(squadron.BaseId);
                bool depotField = _state.IsDepot(field) || field.port != null && _state.IsDepot(_state.Base(field.port));
                var (unit, loadout) = LoadoutFor(squadron, AirRole.AntiShip);
                if (unit == null && !depotField)
                    (unit, loadout) = LoadoutFor(squadron, AirRole.AirSuperiority);
                if (unit == null || Airlift.IsTransport(_state.Definition, unit))
                    continue;
                double range = _catalog.Aircraft(unit).RangeNm(_catalog.Aircraft(unit).Loadout(loadout));
                if (Front(field) <= range / 3)
                    continue;
                BaseDefinition to = view.Bases.Where(b => b.kind == BaseKind.AirBase && b.id != field.id && Front(b) <= range / 3 && Front(b) <= Front(field) - ForwardGainNm
                                                          && _state.StockOf(b.id).JetFuelT >= ForwardJetFuelT
                                                          && _state.Squadrons.Where(q => q.BaseId == b.id).Sum(q => q.Airframes.Count) < FieldCapacity
                                                          && GeoPoint.DistanceNm(At(field), At(b)) <= range * 0.9
                                                          && (mayGo == null || mayGo(field, b)))
                    .OrderBy(b => GeoPoint.DistanceNm(At(field), At(b))).FirstOrDefault();
                int count = Untaken(ai, squadron, unit);
                if (to == null || count == 0)
                    continue;
                LaunchFrom(ai, squadron, unit, loadout, At(to), count, AirMission.Ferry, 0);
                return (squadron, field, to);
            }
            return (null, null, null);
        }

        // A type that can scout (Commander.Scout: patrol aircraft, MPA, or a recon loadout; not an ASW helicopter).
        private bool Scouting(string unitIni) => _catalog.Aircraft(unitIni) is AircraftSpec spec
                                                 && (spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase)) || spec.Loadouts.Any(l => AirRoles.Of(l.Name) == AirRole.Recon));

        // A patrol or anti-submarine type (MPA, or an ASW loadout): its squadron stays where it is, searching from there.
        private bool Patrol(string unitIni) =>
            _catalog.Aircraft(unitIni) is AircraftSpec spec && (spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase))
                                                               || spec.Loadouts.Any(l => AirRoles.Of(l.Name) == AirRole.Asw));

        // Patrols on the approaches to the ports it took (another side's in campaign.json, or "captured" at the start; not
        // depots), nearest his bases first:
        // a box ApproachOffNm out on each one's way to his nearest naval base, held by an idle warship group, a third of its
        // warship groups at most; let go when the port is lost. (0.22 R4: small craft free up other red ships for other
        // tasks) A patrol group near it first (FarFromHome: none from further), so the larger groups go free.
        private void Approaches(SideView view, SideAiState ai)
        {
            List<BaseDefinition> his = HisBases(view);
            if (his.Count == 0)
                return;
            List<BaseDefinition> taken = view.Bases.Where(b => (b.side != view.SideId || b.captured) && b.kind != BaseKind.AirBase && !_state.IsDepot(b))
                .OrderBy(b => his.Min(h => GeoPoint.DistanceNm(At(h), At(b)))).ToList();
            List<LaneTask> held = ai.Tasks.OfType<LaneTask>().Where(l => l.Kind == LaneTask.Approach).ToList();
            foreach (LaneTask gone in held.Where(l => taken.All(b => l.Lane != LaneTask.Approach + ":" + b.id)).ToList())
            {
                LetGo(ai, gone);
                held.Remove(gone);
            }
            // (0.22 R4: the cap counts its larger groups and the boxes they hold; a patrol group's is over it, so the coastal craft free
            // the larger groups rather than add to their work.)
            int cap = Fleet(view).Count(t => Sortie(t) && !PatrolCraft(t)) / 3;
            int Held() => held.Count(l => !(_state.TaskForces.FirstOrDefault(t => t.Id == l.MoverId) is TaskForce g && PatrolCraft(g)));
            foreach (BaseDefinition port in taken)
            {
                if (held.Any(l => l.Lane == LaneTask.Approach + ":" + port.id) || OffPort(port, his, ApproachOffNm) is not (GeoPoint at, double bearing))
                    continue;
                bool full = Held() >= cap;
                // ((Rework B3: light mission preference) Patrol craft first as before; among the next few of the same sort within the
                // window of the nearest, a group whose template lists "patrol": Prefer.)
                Func<TaskForce, TaskForce, bool> near = Near(t => GeoPoint.DistanceNm(t.Position, at));
                TaskForce group = Prefer(Fleet(view).Where(t => Sortie(t) && Idle(ai, t) && (!full || PatrolCraft(t)) && !FarFromHome(t, at, LaneBarrierNm)
                                                                && !Spurned(ai, t, LaneTask.Approach + ":" + port.id) && CanReach(view, t, at))
                    .OrderBy(t => PatrolCraft(t) ? 0 : 1).ThenBy(t => GeoPoint.DistanceNm(t.Position, at)),
                    PatrolMissions, (head, t) => PatrolCraft(head) == PatrolCraft(t) && near(head, t));
                if (group == null && full)
                    continue;
                if (group == null)
                    return;
                if (AssignBox(ai, group, LaneTask.Approach, port.id, port.name, at, bearing, LaneBarrierNm, 0) is LaneTask approach)
                    held.Add(approach);
            }
        }

        // --- Groups at sea (0.24.1, A4) ---------------------------------------------------------------------------

        // (0.24.1, A4, players: "the mid game is empty": after its losses the AI sat in port) It keeps at least MinSortieGroups surface
        // groups (Sortie: two ships or more) on missions, weak or strong: patrols, raids, hunts, a blockade, a scout, a convoy's
        // escort, a chase, a coastal patrol (OnMission). Fewer out: its idle groups, those in port first (the strongest, a capital
        // group last), that need no port (NeedsPort) are put out on a patrol off their port, on its way to the enemy's nearest naval
        // base, SortieOffNm out (further for each already there), until there are MinSortieGroups, as many as it has.
        public const int MinSortieGroups = 4;
        public const double SortieOffNm = 150, SortieSpreadNm = 60;

        private static bool OnMission(AiTask task) =>
            task is InterceptTask { Homeward: false } or PatrolTask { Resupplying: false } or EscortTask or CoverLandingTask
            || task is LaneTask { Kind: not null and not LaneTask.SubBlockade };

        // How many of its surface groups are on a mission now.
        internal int GroupsOnMission(SideView view, SideAiState ai) =>
            Fleet(view).Count(t => Sortie(t) && ai.TaskOf(t.Id) is AiTask task && OnMission(task));

        private void Sorties(SideView view, SideAiState ai)
        {
            int onMission = GroupsOnMission(view, ai);
            if (onMission >= MinSortieGroups)
                return;
            List<BaseDefinition> his = HisBases(view);
            if (his.Count == 0)
                return;
            // ((Rework B3: light mission preference) The strongest first as before; among the next few equals (in port or at sea
            // alike, capital or not alike, within PreferSlack of the next's strength), a group whose template lists "patrol" first:
            // PreferOrder.)
            // ((Rhythm) On a game master's side, never a warship group its naval base keeps ((K1c) its last one, at a
            // main naval base its last three): Rhythm.HomeStockOf, (S1) worked out once a call, a group given its sortie taken off
            // its base's list.)
            Rhythm.HomeStockGuard kept = ForPlayer ? null : Rhythm.HomeStockOf(_state, _invasions, ai.SideId);
            foreach (TaskForce group in PreferOrder(Fleet(view).Where(t => Sortie(t) && Idle(ai, t) && ai.TaskOf(t.Id) is not LaneTask && AiTask.NeedsPort(_state, _catalog, t) == null
                                                                         && kept?.Keeps(t) != true)
                         .OrderBy(t => t.AtSea ? 1 : 0).ThenBy(t => KindOf(t) == GroupKind.Capital ? 1 : 0).ThenByDescending(Strength).ThenBy(t => t.Id),
                         PatrolMissions, (head, t) => head.AtSea == t.AtSea && (KindOf(head) == GroupKind.Capital) == (KindOf(t) == GroupKind.Capital)
                                                      && Strength(t) >= Strength(head) * (1 - PreferSlack)))
            {
                if (onMission >= MinSortieGroups)
                    return;
                if (kept?.Keeps(group) == true)
                    continue;
                BaseDefinition port = group.AtSea ? NearestNavalBase(view, group.Position) : _state.Base(group.PortId);
                if (port == null || port.kind == BaseKind.AirBase)
                    continue;
                int n = ai.Tasks.OfType<LaneTask>().Count(l => l.Kind == LaneTask.Sortie && (l.Lane ?? "").StartsWith(LaneTask.Sortie + ":" + port.id + ":"));
                if (OffPort(port, his, SortieOffNm + n * SortieSpreadNm) is not (GeoPoint at, double bearing))
                    continue;
                string key = $"{port.id}:{n}";
                if (Spurned(ai, group, LaneTask.Sortie + ":" + key) || FarFromHome(group, at, LaneBarrierNm) || !CanReach(view, group, at))
                    continue;
                if (AssignBox(ai, group, LaneTask.Sortie, key, port.name, at, bearing, LaneBarrierNm, 0) != null)
                {
                    onMission++;
                    kept?.Gone(group);
                }
            }
        }

        // --- Fronts (0.22 R4b) ----------------------------------------------------------------------------------

        // (0.22 R4b, the losing experiment: the south lost port after port while the north's groups waited at home)
        // Every ReorganiseHours, a front in need (a port of its lost, Lost, or a landing of it waiting for its escort,
        // SideAiState.EscortWait) draws free warship groups from the other front, unless that one is in need too: to its gathering
        // port (Gathering), until EscortMost escorts are there or on their way (ReturnTask to it), BalanceGroups a round at most, and
        // only while the front in need has fewer warships than the other (FrontEscorts: a group by its front, one called in by its
        // port's; a group moved leaves it no more than even). Free groups only (Free: never a depot's guard, nor a group a landing
        // waits with), no patrol craft (they keep near home), that need no port and can get there (CanReach) within EscortCallFarNm,
        // the larger first, then the nearest.
        public const int BalanceGroups = 2;

        private void BalanceFronts(SideView view, SideAiState ai)
        {
            List<BaseDefinition> lost = _state.Definition.bases.Where(b => Lost(view, ai, b)).ToList();
            bool Needy(bool north) => lost.Any(b => AiFronts.North(b) == north)
                                      || ai.EscortWait.Keys.Any(p => _state.Base(p) is BaseDefinition b && AiFronts.North(b) == north);
            int Escorts(TaskForce t) => t.Ships.Count(s => _invasions.LiftOf(s) == 0 && !_catalog.IsSubmarine(s.UnitIni));
            List<TaskForce> warships = Fleet(view).Where(t => Sortie(t) && !PatrolCraft(t)).ToList();
            bool FrontOf(TaskForce t) => ai.TaskOf(t.Id) is ReturnTask { PortId: string to } && _state.Base(to) is BaseDefinition b ? AiFronts.North(b) : AiFronts.North(_state, t);
            foreach (bool front in new[] { true, false })
            {
                if (!Needy(front) || Needy(!front) || !(Gathering(view, ai, front, lost) is BaseDefinition port))
                    continue;
                GeoPoint at = At(port);
                int there = warships.Where(t => !t.AtSea && t.PortId == port.id).Sum(Escorts)
                            + warships.Where(t => ai.TaskOf(t.Id) is ReturnTask { PortId: string to } && to == port.id).Sum(Escorts);
                int ours = warships.Where(t => FrontOf(t) == front).Sum(Escorts), theirs = warships.Where(t => FrontOf(t) != front).Sum(Escorts);
                int sent = 0;
                // ((Rework B3: light mission preference) The larger first as before; among the next few of as many escorts within the
                // window of the nearest of them, a group whose template lists "escort" first: PreferOrder.)
                Func<TaskForce, TaskForce, bool> near = Near(t => GeoPoint.DistanceNm(t.Position, at));
                foreach (TaskForce group in PreferOrder(warships.Where(t => Free(ai, t) && FrontOf(t) != front && Escorts(t) > 0
                                                                             && GeoPoint.DistanceNm(t.Position, at) <= EscortCallFarNm && CanReach(view, t, at))
                             .OrderByDescending(Escorts).ThenBy(t => GeoPoint.DistanceNm(t.Position, at)).ThenBy(t => t.Id),
                             EscortMissions, (head, t) => Escorts(head) == Escorts(t) && near(head, t)))
                {
                    if (there >= EscortMost || sent >= BalanceGroups)
                        break;
                    int escorts = Escorts(group);
                    if (ours + escorts > theirs)
                        continue;
                    Assign(ai, new ReturnTask { MoverId = group.Id, PortId = port.id });
                    there += escorts;
                    ours += escorts;
                    theirs -= escorts;
                    sent++;
                }
            }
        }

        // A front's gathering port: where a landing of it waits for its escort, else its port holding the most of its landing ships'
        // battalions, else its naval base nearest its lost ports. Null with none.
        private BaseDefinition Gathering(SideView view, SideAiState ai, bool front, List<BaseDefinition> lost)
        {
            if (ai.EscortWait.Keys.Select(_state.Base).FirstOrDefault(b => b != null && AiFronts.North(b) == front && _state.OwnerOf(b.id) == view.SideId) is BaseDefinition waiting)
                return waiting;
            var landings = Fleet(view).Where(t => !t.AtSea && Landing(t) && AiFronts.HomeNorth(_state, t) == front && AiFronts.North(_state.Base(t.PortId)) == front)
                .GroupBy(t => t.PortId).OrderByDescending(p => p.Sum(_invasions.Battalions)).ThenBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
            if (landings != null)
                return _state.Base(landings.Key);
            List<BaseDefinition> theirs = lost.Where(b => AiFronts.North(b) == front).ToList();
            return view.Bases.Where(b => b.kind == BaseKind.NavalBase && AiFronts.North(b) == front)
                .OrderBy(b => theirs.Count == 0 ? 0 : theirs.Min(l => GeoPoint.DistanceNm(At(l), At(b)))).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // --- Coastal patrols (0.22 R4) ---------------------------------------------------------------------------

        // (0.22 R4: about 25 Soviet small ships spread out in China and in the south, so that they
        // can perform coastal patrol and free up other red ships for other tasks) Its patrol groups (missile boats,
        // torpedo boats, small corvettes: KindOf Patrol, ships under PatrolCraftTonnes) keep near their base (BaseOf: the port
        // they are in, or sailed from), CoastalNm at most (FarFromHome): they patrol its coast (CoastalPatrols), guard it
        // (GuardDepots, Approaches, Defend near it) and are never taken for a landing's escort, a convoy's, a raid, a blockade,
        // nor for a chase, a hunt or a scouting sweep further out; the larger groups that held that work go free for the rest.
        public const double CoastalNm = 150, CoastalOffNm = 60, CoastalBarrierNm = 30;

        // (Kept for the round by group and its ships' count, cleared each Plan: it is asked of every group in many of the round's
        // choices, and a group's kind is worked out from each of its ships.)
        private bool PatrolCraft(TaskForce t)
        {
            var key = (t.Id, t.Ships.Count);
            if (!_patrolCraft.TryGetValue(key, out bool patrol))
                _patrolCraft[key] = patrol = KindOf(t) == GroupKind.Patrol;
            return patrol;
        }

        private readonly Dictionary<(int, int), bool> _patrolCraft = new Dictionary<(int, int), bool>();

        // A group's base: the port it is in, else the one it sailed from, else its first ship's home; that lost, its side's
        // nearest port. Null with none.
        private BaseDefinition BaseOf(TaskForce t)
        {
            string id = !t.AtSea ? t.PortId : t.SailedFrom ?? t.Ships.Select(s => s.HomeId).FirstOrDefault(h => h != null);
            if (id != null && _state.Base(id) is BaseDefinition b && _state.OwnerOf(b.id) == t.SideId)
                return b;
            return _state.Definition.bases.Where(x => x.kind != BaseKind.AirBase && _state.OwnerOf(x.id) == t.SideId)
                .OrderBy(x => GeoPoint.DistanceNm(At(x), t.Position)).FirstOrDefault();
        }

        // A patrol group (PatrolCraft) asked to go further than CoastalNm from its base (`marginNm`: a box's barrier, either side of
        // the point); never another group.
        private bool FarFromHome(TaskForce t, GeoPoint p, double marginNm = 0) =>
            PatrolCraft(t) && !(BaseOf(t) is BaseDefinition b && GeoPoint.DistanceNm(At(b), p) + marginNm <= CoastalNm);

        // A chase given to a patrol group keeps it on its leash: over once the target is past CoastalNm of its base
        // (InterceptTask.HomeId); any other group's as it is.
        internal InterceptTask Leashed(InterceptTask chase, TaskForce group)
        {
            if (PatrolCraft(group) && BaseOf(group) is BaseDefinition home)
            {
                chase.HomeId = home.id;
                chase.LeashNm = CoastalNm;
            }
            return chase;
        }

        // The port a coastal patrol box is off ("coastal:<port>:..."), or null.
        private BaseDefinition CoastalPort(LaneTask box)
        {
            string[] parts = (box.Lane ?? "").Split(':');
            return parts.Length > 1 ? _state.Base(parts[1]) : null;
        }

        // Each of its idle patrol groups (a depot's guard among them, still its guard there) that needs no port takes a box off
        // its base (CoastalBoxes), the first not held: its approach, then its coast towards its nearest ports; it goes back and
        // forth on it until it needs port, then home and out again (LaneTask.Coastal). Boxes off a port lost are let go.
        // ((1.0.1, game master takeover, package 3: patrol craft off own bases) On a side the game master owns
        // (OwnsRound), a base's patrol craft (its home stock's among them) patrol only while a group of his at sea (not a convoy) is within ThreatNm
        // of that base: a box off a base he is not near is let go (its craft then go home idle: Home), and none is given there. The truth: the game
        // master knows where his groups are. Every other side: as before.
        private void CoastalPatrols(SideView view, SideAiState ai)
        {
            List<GeoPoint> his = OwnsRound(ai)
                ? _state.TaskForces.Where(t => _state.IsPlayerSide(t.SideId) && t.AtSea && t.Convoy == null && t.Ships.Count > 0).Select(t => t.Position).ToList()
                : null;
            bool Near(BaseDefinition b) => his == null || his.Any(p => GeoPoint.DistanceNm(p, At(b)) <= ThreatNm);
            List<LaneTask> held = ai.Tasks.OfType<LaneTask>().Where(l => l.Kind == LaneTask.Coastal).ToList();
            foreach (LaneTask gone in held.Where(l => !(CoastalPort(l) is BaseDefinition port && _state.OwnerOf(port.id) == view.SideId && Near(port))).ToList())
            {
                LetGo(ai, gone);
                held.Remove(gone);
            }
            foreach (TaskForce group in Fleet(view).Where(t => Sortie(t) && PatrolCraft(t) && (Idle(ai, t) || _guards.Contains(t.Id) && ai.TaskOf(t.Id) == null)
                                                               && AiTask.NeedsPort(_state, _catalog, t) == null).OrderBy(t => t.Id).ToList())
            {
                if (!(BaseOf(group) is BaseDefinition home) || !Near(home))
                    continue;
                foreach (var (key, name, center, bearing, half) in CoastalBoxes(view, home))
                {
                    if (held.Any(l => l.Lane == LaneTask.Coastal + ":" + key) || Spurned(ai, group, LaneTask.Coastal + ":" + key) || !CanReach(view, group, center))
                        continue;
                    bool guard = _guards.Remove(group.Id);
                    if (AssignBox(ai, group, LaneTask.Coastal, key, name, center, bearing, half, 0) is LaneTask box)
                    {
                        held.Add(box);
                        break;
                    }
                    if (guard)
                        _guards.Add(group.Id);
                }
            }
        }

        // The coastal patrol boxes off a port: its approach (CoastalOffNm out on its way to the enemy's nearest naval base, a
        // barrier CoastalBarrierNm either side across it); then the coast towards each port of its side within 2 CoastalNm, the
        // nearest first, a barrier along the line half-way (shorter for a near one).
        private IEnumerable<(string Key, string Name, GeoPoint Center, double Bearing, double HalfNm)> CoastalBoxes(SideView view, BaseDefinition home)
        {
            if (OffPort(home, HisBases(view), CoastalOffNm) is (GeoPoint at, double bearing))
                yield return (home.id + ":approach", $"{home.name}", at, bearing, CoastalBarrierNm);
            GeoPoint from = At(home);
            foreach (BaseDefinition other in view.Bases.Where(b => b.kind != BaseKind.AirBase && b.id != home.id && _state.Definition.ColocatedPort(b) != home
                                                                   && GeoPoint.DistanceNm(At(b), from) <= 2 * CoastalNm && GeoPoint.DistanceNm(At(b), from) > 2 * LaneTask.HoldNm)
                         .OrderBy(b => GeoPoint.DistanceNm(At(b), from)).Take(2))
            {
                double nm = GeoPoint.DistanceNm(from, At(other)), line = GeoPoint.BearingDeg(from, At(other));
                if (_orders.Nav.TrySnapToSea(GeoPoint.Offset(from, line, nm / 2), out GeoPoint middle) && GeoPoint.DistanceNm(middle, from) <= CoastalNm)
                    yield return (home.id + ":coast:" + other.id, $"the coast between {home.name} and {other.name}", middle, line - 90, Math.Min(CoastalBarrierNm, nm / 4));
            }
        }

        // --- Boxes -------------------------------------------------------------------------------------------

        // A group to a box (LaneTask of that kind, keyed "kind:key"): a barrier halfNm either side across the heading at its
        // centre, its old course dropped; for `hours` once there (0: until it needs port). Not a point within a port's reach of
        // its side (a course there would take it into port: StationTask.NearPort); none left: not given (null).
        // (For a group held to its navy's home waters, only the points within them (HomePoints): none, not
        // given and its course kept (the caller counts nothing); given only when Assign gave it.)
        internal LaneTask AssignBox(SideAiState ai, TaskForce group, string kind, string key, string name, GeoPoint center, double bearing, double halfNm, double hours)
        {
            List<GeoPoint> points = Barrier(center, bearing, halfNm).Where(p => !StationTask.NearPort(_state, group.SideId, p)).ToList();
            List<GeoPoint> home = HomePoints(ai, group, points);
            if (home.Count < points.Count && home.Count == 0)
            {
                // (Beyond its waters, all of it: not asked again for a while, as when it finds no way.)
                ai.GaveUpLane[$"{group.Id}:{kind}:{key}"] = _state.Now;
                return null;
            }
            points = home;
            // Only the points the group can sail to (0.22: one in an enclosed bay off Sasebo had its group
            // search the whole ocean for it every step); none: not sent there again for a while, as if it had found no way.
            List<GeoPoint> reachable = points.Where(p => SeaReach(group, p)).ToList();
            if (reachable.Count == 0)
            {
                if (points.Count > 0)
                    ai.GaveUpLane[$"{group.Id}:{kind}:{key}"] = _state.Now;
                return null;
            }
            points = reachable;
            var task = new LaneTask { MoverId = group.Id, Kind = kind, Lane = kind + ":" + key, Name = name, Center = center, Hours = hours };
            task.Points.AddRange(points);
            if (!Assign(ai, task))
                return null;
            Drop(group);
            return task;
        }

        // A box's task let go: its group stops (at sea) and is seen to at the next plan.
        private void LetGo(SideAiState ai, LaneTask task)
        {
            ai.Tasks.Remove(task);
            if (_state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce group)
                Drop(group);
        }

        // Two points halfNm either side of a centre across a heading, at sea (one if they come to the same; the centre if
        // neither is).
        private List<GeoPoint> Barrier(GeoPoint center, double bearing, double halfNm)
        {
            var barrier = new List<GeoPoint>();
            foreach (double side in new[] { 90.0, -90.0 })
                if (_orders.Nav.TrySnapToSea(GeoPoint.Offset(center, bearing + side, halfNm), out GeoPoint sea))
                    barrier.Add(sea);
            if (barrier.Count == 2 && GeoPoint.DistanceNm(barrier[0], barrier[1]) < LaneTask.HoldNm)
                barrier.RemoveAt(1);
            if (barrier.Count == 0)
                barrier.Add(center);
            return barrier;
        }

        private static int Seed(string key)
        {
            unchecked
            {
                int hash = (int)2166136261;
                foreach (char ch in key)
                    hash = (hash ^ ch) * 16777619;
                return hash;
            }
        }
    }
}
