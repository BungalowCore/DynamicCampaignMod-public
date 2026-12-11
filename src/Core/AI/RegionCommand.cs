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
    // (Rework F3-2: a sector commander commands task forces and bases that have their own
    // commanders; land-attack strikes are decided by the fleet commander, not the sector's; no loans: the fleet commander assigns task
    // forces to its sectors; sectors are fixed sea regions, given to fleets by the campaign, one commander per region) The
    // player's fleet and region commanders, run in his commanders' round (Commander.Command) before the task forces', from what his side knows
    // (SideView: the fog respected; (1.0.5, A1) the truth since, Commander.ViewFor), only while their node is Automatic (CommandTree: its own setting or one above it). Like his task force
    // commanders, they never run a side-wide job: no purchases, no landings, no supply priorities.
    //
    // A fleet commander, each round:
    // - weighs each of its regions: the enemy it knows there (Threat: the strength of the surface groups and submarines seen lately inside it)
    //   against its own (Own: the strength of the task forces its commander runs there);
    // - sets its regions' stances (when released), those the player hasn't set himself and only while he
    //   hasn't set the fleet's own (then that one passes down, CommandTree.PassSteeringDown): a quiet region (1.0.1: a sector with no
    //   known threat goes on Attack: no enemy group known inside it or within QuietNm of it) Attack, ended at once by the first contact
    //   (CommandNode.QuietAttack: no StanceHoldHours wait); an enemy known near it but none inside Hold; Own AttackShare times the
    //   threat or more Attack; under its Hold odds Defend; else Hold (not settled: the conservative rule, said in the report);
    // - moves task forces ((1.0.5, A2) as many a plan as the threat needs; one every 6 h before) (among its regions by threat, permanently, no loans) from a region where
    //   it knows no threat and keeps at least KeepPerRegion others to the region short the most of what its stance needs (Threat x its odds
    //   against Own), the nearest able one: one its commander runs, not on a mission of the player's, not chasing, not moved within
    //   ReassignHours (at most one move per task force per 12 h, to avoid ping-pong; (1.0.5, A2) 6 h); told at once and in its sitrep;
    // - decides the land-attack strikes (the region commander never does): one every FleetStrikeHours at most, from one of the task
    //   forces its commander runs at sea under its regions, at an enemy base inside one of its regions whose stance is Attack and where it knows
    //   of aircraft or ships (the base commanders' rule, BaseCommand.Strike), not struck by the player's commanders within BaseStrikeRespiteHours;
    //   through the Strike base order (Missions.StrikeBase), within the side AI's allowance (BaseStrikes.AiAllowance: an anti-ship missile's
    //   half kept for ships), half of what it may fire (BaseStrikes.UsualSalvo), SeaStrikeLeast at least.
    //
    // A region commander, each round, runs every task force under its region not under the player's direct control (a group in
    // port without a mission is its superior's to use as it pleases; a mission done or impossible goes to the task force's superior): those with
    // no work of the player's (a free hand, in port or at sea; one waiting for its orders, AwaitsSuperior) are given work inside its region
    // (planned missions stay inside; reactions still cross borders, the task force commander's own), the jobs it sees ranked:
    // - Guard a base (GuardScore, first): one of our bases inside it, by the sea, the nearest of them to an enemy surface group known within
    //   GuardThreatNm, its guards as many as that threat needs (G9: AddGuards);
    // - Cover a landing (CoverLandingScore, G9): one of our landing groups at sea inside it;
    // - intercept (1 + the priority's weight, not under Defend; (1.0.1) under a Defend its fleet commander set, submarines only): an enemy
    //   surface group or submarine seen lately inside it, by a Hunt round
    //   where it was seen (InterceptBoxNm), a group able to take it on (a submarine by a group with an ASW ship; a surface group by one strong
    //   enough under its stance's odds, a carrier kept back never);
    // - Cover a lane (0.5 + the Lanes priority's weight): one of our lane segments whose middle is inside it, under the side AI's CoverBelow
    //   (50 %), by a warship group (Lanes.Warship);
    // - patrol (PatrolScore, last): ((1.0.5, A2, "Mostly at sea") every group it runs fit to sail, on any stance, each on its own station
    //   with its reason (Stations: its bases' approaches, its lanes, its side toward the enemy, its middle; on Defend the approaches only);
    //   before, Hold one Patrol, Attack two Hunts round its middle, Defend none, the rest waiting in port.
    // Each job to the nearest free group fit for it that can sail there and back (CanReach); a higher job with no free group takes one on
    // patrol. A job its region gave that is gone (the threat away, the lane secure) is taken back ((1.0.5, A2) at once; 12 h after it was
    // given before), its group free again. It sets its lanes' escort levels (Escorts) within its daily cap, paid from the player's points as his own (N3); in Career
    // free outside his post (G9, LaneAttrition.Free).
    internal sealed partial class Commander
    {
        // ((1.0.5, A2, rule 3: a moved group is not moved again for 6 h, was 12) ReassignHours 6. RetaskHours (12),
        // HuntsOnAttack (2) and FleetMoveHours (6) are gone: a job is taken back as soon as its reason is gone, patrols are uncapped, a fleet
        // moves as many groups a plan as the threat needs.)
        public const double GuardThreatNm = ThreatNm, InterceptBoxNm = 80, ReassignHours = 6, FleetStrikeHours = 24;
        public const double GuardScore = 4, PatrolScore = 0.25, AttackShare = 1.5;
        public const int KeepPerRegion = 1;
        // ((Rework G9: guards by the threat) A group won't guard against an enemy worth under GuardLeastShare of its own
        // strength; a base has at most GuardsPerBase guards. Cover a landing ranks after a guard, before an intercept.)
        // ((Rework G9) An operation's phase ranks after a cover and before an intercept; a sector with a hold it can't man yet counts as short by PhaseShortNeed.)
        public const double GuardLeastShare = 0.25, CoverLandingScore = 3.5, OperationScore = 3.25, PhaseShortNeed = 30;
        public const int GuardsPerBase = 3, FleetActionGroups = 2;

        // A region's job (see the class).
        private sealed class RegionJob
        {
            public string Key;
            public double Score;
            public MissionKind Kind;
            public GeoPoint Point;
            public BaseDefinition Base;
            public LaneSegment Segment;
            public KnownEnemy Enemy;
            public string What;
            // (A guard's: the strength of the enemy it guards against. A cover's: the landing.)
            public double Threat;
            public TaskForce Landing;
            // (A cover already flown by a group this sector didn't give it to: wanted, for the player's standing order, but given to no one.)
            public bool Covered;
            // (An operation's phase: which; `Hold`: its area is held by warships; AreaNm: the box its patrol keeps, 0 the job's default.)
            public HeldOperation Held;
            public bool Hold;
            public double AreaNm;
            // ((Rework G9-5) A phase of the player's own operation, handed down: which; a convoy to escort.)
            public AdmiraltyOrder HandedPhase;
            public int ConvoyId;
            // ((1.0.5, A1) A hunt of an enemy his side does not hold: told as an intelligence report when given (Give).)
            public bool Reported;
            // ((1.0.5, A2) A patrol station for submarines only (Stations).)
            public bool BoatsOnly;
            // ((1.0.5, A3) A guard's: the enemy surface groups that make its threat, for the converge when no group can take the guard.)
            public List<KnownEnemy> Threats;
            // ((1.0.5, B2) A guard of a base an enemy landing makes for (AlliedLandingDefence): given before every other job of its sector.)
            public bool AgainstLanding;
            // ((1.0.5, B3) A hunt on a raided lane stretch (AlliedLanes): which; its line said by Give.)
            public LaneSegment Stretch;

            public RegionJob Slot(string key, double score)
            {
                var job = (RegionJob)MemberwiseClone();
                job.Key = key;
                job.Score = score;
                return job;
            }
        }

        // (Commander.Command) The fleets' rounds, then the regions'.
        private void CommandRegions(SideView view, SideAiState ai, AiContext context, CommandTree tree)
        {
            if (!tree.SectorsBuilt || _state.Sectors == null)
                return;
            // ((1.0.5, B3) Lane covers' respites over (LaneCoverRespiteHours), forgotten.)
            foreach (string over in ai.CoverReleased.Where(c => (_state.Now - c.Value).TotalHours >= LaneCoverRespiteHours).Select(c => c.Key).ToList())
                ai.CoverReleased.Remove(over);
            PlaceTheatresGroups(tree);
            CommandLandings(view, ai, context, tree);
            CommandHandedStrikes(ai, context, tree);
            // ((1.0.5, A1) Each commander by the picture it plans on (Commander.ViewFor: the truth for one on Automatic). The landings, the
            // handed strikes and his post's standing orders keep his side's fog: the standing order is guidance shown to him.)
            foreach (CommandNode fleet in tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id).ToList())
                CommandFleet(ViewFor(view, fleet), ai, context, tree, fleet);
            tree.PassSteeringDown();
            // ((1.0.5, B6 step 0) A strong group's guard of a base whose landing is over let go first, its sector's work the same round.)
            StrongGuardsOver(view, tree);
            // ((1.0.5, C1) The phases handed down to a commander before his sectors' own work, from any of his sectors.)
            CommandHanded(view, ai, context, tree);
            foreach (CommandNode region in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.Automatic(n)).OrderBy(n => n.Id).ToList())
            {
                CommandRegion(ViewFor(view, region), ai, context, tree, region);
                Escorts(ai, tree, region);
            }
            // ((1.0.5, A3: converge on it) Then the converges on what no single group could take on, across their
            // borders: AI/AlliedConverge.)
            Converges(view, ai, context, tree);
            StandingOrders(view, context, tree);
        }

        // --- The player's standing orders in Career (Rework M1a) ------------------------------------------------------

        // (Until M2 a Captain gets standing orders from the sector commander (F3's jobs: guard, intercept, cover a lane, patrol) shown
        // in MISSION, with no penalty.) In Career, the player's post when it is a task force or a task group under a sector its commander runs:
        // that sector's jobs (Jobs, as it gives its own groups), the best one his group fits (Fits: a task group's, any of its task forces), kept
        // while it is still wanted unless a better one comes up (a higher score: a guard over a patrol); told once when given or changed. Nothing
        // is done for him: he carries it out as he sees fit, or not (no penalty until M2). The sector's own groups aren't held back for it (the
        // conservative choice: its job may be done twice, never left undone). None under a sector on his direct control or outside Career.
        private void StandingOrders(SideView view, AiContext context, CommandTree tree)
        {
            CommandNode post = Career.PlayerNode(_state);
            if (post == null)
                return;
            CommandNode region = post.Level is CommandLevel.TaskForce or CommandLevel.TaskGroup ? tree.SectorOf(post) : null;
            List<(CommandNode Node, TaskForce Group)> groups = (post.Level == CommandLevel.TaskGroup ? tree.Children(post).Where(n => n.Level == CommandLevel.TaskForce) : new[] { post })
                .Select(n => (Node: n, Group: _state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId))).Where(x => x.Group != null && x.Group.Ships.Count > 0).ToList();
            if (region == null || !tree.Automatic(region) || groups.Count == 0)
            {
                Standing(post, null, null);
                return;
            }
            // ((1.0.5, A2) A patrol station once: its later rounds are the same place and words.)
            List<RegionJob> jobs = Jobs(view, context, region).Where(j => PatrolRound(j.Key) <= 0 && groups.Any(x => Fits(view, x.Node, x.Group, j))).ToList();
            RegionJob best = jobs.OrderByDescending(j => j.Score).ThenBy(j => j.Key, StringComparer.Ordinal).FirstOrDefault();
            RegionJob now = jobs.FirstOrDefault(j => j.Key == post.StandingJob);
            if (now != null && post.StandingFrom == region.Id && (best == null || best.Score <= now.Score))
            {
                // (Kept: its place followed, as a hunt's box follows its enemy.)
                post.StandingPoint = now.Point;
                post.StandingWhat = now.What;
                return;
            }
            Standing(post, region, best);
        }

        // The post's standing order set (`job` null: none, "act as you see fit"), told to the player when it changes.
        private void Standing(CommandNode post, CommandNode region, RegionJob job)
        {
            if (post.StandingFrom == (region?.Id ?? 0) && post.StandingJob == job?.Key)
                return;
            post.StandingFrom = region?.Id ?? 0;
            post.StandingJob = job?.Key;
            post.StandingWhat = job?.What;
            post.StandingPoint = job?.Point;
            post.StandingAt = _state.Now;
            // ((Rework G4: the standing order is free guidance only while no order stands) Not told while an Admiralty order of his
            // stands; told as the guidance alone otherwise.)
            if (region == null || _state.AdmiraltyOrders.Any(o => _state.IsPlayerSide(o.SideId) && o.Status == OrderStatus.Active && o.Kind != OrderKind.Rescue && o.Kind != OrderKind.CableTap))
                return;
            TaskForce first = _state.TaskForces.FirstOrDefault(t => t.Id == (post.Level == CommandLevel.TaskForce ? post.MoverId : 0));
            _state.Tell(_state.PlayerSideId, Career.StandingText(_state, post, orders: false), MessageKind.Fleet, MessageLevel.Notice, job?.Point ?? first?.Position, first?.Id ?? 0);
        }

        // The task forces a region's commander runs: under it, on Automatic, afloat, not convoys.
        private List<(CommandNode Node, TaskForce Group)> Run(CommandTree tree, CommandNode region) =>
            tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n))
                .Select(n => (Node: n, Group: _state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)))
                .Where(x => x.Group != null && x.Group.Ships.Count > 0 && x.Group.Convoy == null)
                .OrderBy(x => x.Node.Id).ToList();

        private bool InRegion(CommandNode region, GeoPoint at) => _state.Sectors?.SectorAt(at) == region.SectorId;

        // Its priorities: the player's (or passed down), else a surface group's defaults.
        private static List<CommandPriority> RegionRanked(CommandNode region) =>
            region.Steering.Priorities is List<CommandPriority> own && own.Count > 0 ? own : DefaultPriorities(GroupKind.Other, false);

        // Where its patrols go: its label (the middle of its sea, Sim/SectorMap.Labels) at sea and inside it; null when not.
        private GeoPoint? PatrolPoint(CommandNode region)
        {
            SectorMap map = _state.Sectors;
            int i = map?.Index(region.SectorId) ?? -1;
            if (i < 0 || i >= map.Labels.Length || !_orders.Nav.TrySnapToSea(map.Labels[i], out GeoPoint sea) || !InRegion(region, sea))
                return null;
            return sea;
        }

        // --- The region commander ------------------------------------------------------------------------------

        private void CommandRegion(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode region)
        {
            List<(CommandNode Node, TaskForce Group)> run = Run(tree, region);
            List<RegionJob> jobs = Jobs(view, context, region);
            // (Work it gave that is gone: taken back, its group free again; (1.0.5, A2) at once, below.)
            // ((Rework G9) A guard too big for the threat now is taken back the same way; a landing's cover never: it stays with the landing
            // over the sector line, until the landing is over.)
            bool Unwanted((CommandNode Node, TaskForce Group) x)
            {
                // ((Rework G9-5) A phase handed down that is over or taken back: its groups free at once, a landing's too unless it is already unloading.)
                if (x.Node.Job?.StartsWith(Admiralty.HandedJob) == true && OperationPhaseOver(tree, x.Node.Job) && x.Group.Mission?.HoldSince == null)
                    return true;
                // ((Rework G9-6) Sent to follow the player: its superior's order, not one of this sector's jobs; let go when it ends, Admiralty.GroupHelpWatch.)
                if (x.Node.Job?.StartsWith(Admiralty.HelpJob) == true)
                    return tree.Help?.HelperId != x.Group.Id;
                // (Nor a Captain's ship on her way to join his task force: kept until she has (Admiralty.
                // Reinforcements lets her go), not taken back on a long trip.)
                if (x.Node.Job?.StartsWith(Admiralty.ReinforceJob) == true)
                    return !tree.Reinforcing.Contains(x.Group.Id);
                // ((1.0.5, B6 step 0) Nor a strong group's guard against a landing: let go by AlliedLandingDefence.StrongGuardsOver.)
                if (StrongGuard(x.Node.Job))
                    return false;
                if (x.Node.Work?.Kind == MissionKind.CoverLanding || x.Node.Work?.Kind == MissionKind.Invade || x.Node.Work?.Kind == MissionKind.LandBeach)
                    return false;
                RegionJob on = jobs.FirstOrDefault(j => j.Key == x.Node.Job);
                // ((1.0.5, A2) A patrol station its group may no longer keep (a boat off an approach, a
                // capital group on the enemy's side) let go, as a guard too big is.)
                // ((1.0.5, A4) A capital group's job no longer clear of the enemy (AI/AlliedCapital.CapitalJob, kept without the margin it was
                // given with): let go, the job to another group, the capital group to a clear one.)
                return on == null || on.Kind == MissionKind.GuardBase && !Fits(view, x.Node, x.Group, on, keep: true)
                       || PatrolStation(on.Key) != null && !FitsKind(view, x.Node, x.Group, on, keep: true)
                       || KeptSafe(x.Node, x.Group) && !CapitalKeeps(view, x.Node, x.Group, on, keep: true);
            }
            // ((Rework G9) An operation's phase over, its groups are free at once for the next.)
            // ((1.0.5, A2, rule 3: a job is taken back as soon as its reason is gone, was 12 h) Every job the same: taken back
            // the round its reason is gone (before, RetaskHours, 12 h, after it was given), not while its group chases. No flip back and forth
            // in a still world: a job's reason is read the same way when given and when kept (Jobs), and a patrol never takes a group off
            // another (PatrolScore); RegionCommandTests.NoJobOrSectorFlipsPlanAfterPlan.)
            foreach (var x in run.Where(x => x.Node.TaskedBy == region.Id && x.Node.Job != null && Unwanted(x) && ai.TaskOf(x.Group.Id) == null).ToList())
            {
                string was = x.Node.Job;
                // ((1.0.5, A4) Let go to keep clear: why, once per group and cause (AI/AlliedCapital.SayLetGo).)
                Danger cause = KeptSafe(x.Node, x.Group) ? CapitalCause(view, x.Node, x.Group) : null;
                tree.Release(_state, x.Node, x.Group);
                // ((1.0.5, C3) No job key in a text he reads.)
                x.Node.Doing = "awaiting its next order";
                // ((1.0.5, B3) A lane cover let go: its respite begins (Jobs, the enemy's hysteresis).)
                if (ForPlayer && AlliedLaneHunts && was.StartsWith("cover:", StringComparison.Ordinal))
                    ai.CoverReleased[was.Substring("cover:".Length)] = _state.Now;
                if (cause != null)
                    SayLetGo(view, x.Node, x.Group, cause, was);
                // ((Rework G9-5) A landing group whose handed landing is over goes home to embark again, as an AI commander's does: CommandOne.)
                if (was.StartsWith(Admiralty.HandedJob) && x.Group.AtSea && Landing(x.Group) && _invasions.Battalions(x.Group) == 0)
                {
                    x.Node.Refitting = true;
                    Assign(ai, new ReturnTask { MoverId = x.Group.Id });
                }
            }
            var held = new HashSet<string>(run.Where(x => x.Node.TaskedBy == region.Id && x.Node.Work != null && x.Node.Job != null).Select(x => x.Node.Job));
            // ((F3-2a) A hunt after an enemy that has moved on more than half its box: its box moved to where it is seen
            // now (at sea and on it: the Hunt order again; else its work, taken up so).)
            // ((Rework G9) An operation's fleet action too: it hunts where he is seen, and patrols where he is believed when he isn't.)
            foreach (var x in run.Where(x => x.Node.TaskedBy == region.Id && x.Node.Work != null
                                             && (x.Node.Work.Kind == MissionKind.Hunt && x.Node.Job?.StartsWith("intercept:") == true || x.Node.Job?.StartsWith("op:") == true
                                                 || x.Node.Job?.StartsWith(Admiralty.HandedJob) == true)))
            {
                RegionJob now = jobs.FirstOrDefault(j => j.Key == x.Node.Job);
                // ((Rework G9-5) Only a hunt's or a patrol's box moves: an escort goes with its convoy, a guard stays off its base.)
                // ((1.0.5, A1) On the truth, a hunt's box follows its enemy where he is: CommandRegion's view, ViewFor.)
                // ((1.0.5, A4) A capital group's box where it is drawn back to: AI/AlliedCapital.JobFor.)
                GeoPoint nowAt = now == null ? default : JobFor(view, x.Node, x.Group, now, keep: true).At;
                if (now == null || !(now.Kind is MissionKind.Hunt or MissionKind.Patrol) || now.Kind == x.Node.Work.Kind && GeoPoint.DistanceNm(nowAt, x.Node.Work.Point) <= InterceptBoxNm / 2)
                    continue;
                MissionKind was = x.Node.Work.Kind;
                x.Node.Work.Kind = now.Kind;
                x.Node.Work.Point = nowAt;
                if (now.AreaNm > 0)
                    x.Node.Work.AreaNm = now.AreaNm;
                // ((1.0.5, A1) Only its box moved (the same kind): no order line again (RetakeQuietly), held enemy or
                // not; every move would tell him the enemy had moved.)
                if (x.Group.AtSea && x.Group.Mission?.Kind == was && ai.TaskOf(x.Group.Id) == null
                    && (now.Kind == was ? RetakeQuietly(context, x.Group, x.Node.Work) : Retake(context, x.Group, x.Node.Work)) == null)
                    x.Node.Work = CommandRules.Copy(x.Group.Mission);
            }
            // ((1.0.5, A1) A hunt ordered on a reported contact (or on one held but not yet identified): its order's
            // words follow what his side knows now, "hunt Frunze Group" once held and identified, as its chase's do (CommandOne).)
            foreach (var x in run.Where(x => x.Node.TaskedBy == region.Id && x.Node.Job?.StartsWith(InterceptJob, StringComparison.Ordinal) == true && x.Node.Doing != null))
            {
                int to = x.Node.Doing.LastIndexOf(" to ", StringComparison.Ordinal);
                string said = to < 0 ? null : x.Node.Doing.Substring(to + 4);
                if (said is InvestigateJob or "hunt an enemy surface group" or "hunt an enemy submarine"
                    && jobs.FirstOrDefault(j => j.Key == x.Node.Job) is RegionJob now && now.What != said)
                    x.Node.Doing = x.Node.Doing.Substring(0, to + 4) + now.What;
            }
            // ((1.0.5, A2) A patrol kept on its station: its kind and words follow the stance (Hold's
            // "patrol", Attack's "hunt") and its box its station's point (a lane's weakest segment, the edge); quietly, no order line again.)
            string orderedBy = $"ordered by {region.Commander} ({Who(region)}) to ";
            foreach (var x in run.Where(x => x.Node.TaskedBy == region.Id && x.Node.Work != null && PatrolStation(x.Node.Job) != null))
            {
                if (!(jobs.FirstOrDefault(j => j.Key == x.Node.Job) is RegionJob now))
                    continue;
                // (Its Doing its station and reason while it holds it or sails for it (not "sailing to take up its mission again").)
                AiTask task = ai.TaskOf(x.Group.Id);
                // ((1.0.5, A4) A capital group's drawn back to a clear point, its words saying why: AI/AlliedCapital.JobFor.)
                var (nowAt, nowWhat, _) = JobFor(view, x.Node, x.Group, now, keep: true);
                if (x.Node.Doing?.StartsWith(orderedBy, StringComparison.Ordinal) == true
                    || task is CommandSortieTask || task == null && x.Group.AtSea && x.Group.Mission != null)
                    x.Node.Doing = orderedBy + nowWhat;
                if (now.Kind == x.Node.Work.Kind && GeoPoint.DistanceNm(nowAt, x.Node.Work.Point) <= InterceptBoxNm / 2)
                    continue;
                MissionKind was = x.Node.Work.Kind;
                x.Node.Work.Kind = now.Kind;
                x.Node.Work.Point = nowAt;
                x.Node.Work.AreaNm = now.AreaNm;
                if (x.Group.AtSea && x.Group.Mission?.Kind == was && ai.TaskOf(x.Group.Id) == null && RetakeQuietly(context, x.Group, x.Node.Work) == null)
                    x.Node.Work = CommandRules.Copy(x.Group.Mission);
            }
            var taken = new HashSet<int>();
            int given = 0;
            // ((1.0.5, A2) The patrols given this round inside his post, said together once the round is done.)
            var patrolsGiven = new List<(TaskForce Group, string What)>();
            // ((1.0.5, A2) Free for work, worked out once a round (a group given work is in `taken`); the patrol stations no free group could take
            // (none fit at even odds, none in reach): their later rounds are passed over, a smaller choice.)
            var free = new HashSet<int>(run.Where(x => Available(context, ai, x.Node, x.Group, view)).Select(x => x.Group.Id));
            var untaken = new HashSet<string>(StringComparer.Ordinal);
            // ((1.0.5, B2) A landing's guards before every other job.)
            foreach (RegionJob job in jobs.OrderByDescending(j => j.AgainstLanding).ThenByDescending(j => j.Score).ThenBy(j => j.Key, StringComparer.Ordinal))
            {
                // ((1.0.5, C1) A phase handed down: given across the whole fleet before its sectors' own work, CommandHanded.)
                if (held.Contains(job.Key) || job.Covered || job.HandedPhase != null)
                    continue;
                // ((1.0.5, A3) An enemy a converge of his side's commanders is closing on: its arms' (AlliedConverge), no single hunt of it.)
                if (job.Enemy != null && job.Key.StartsWith(InterceptJob, StringComparison.Ordinal) && ConvergeOn(ai, job.Enemy.MoverId) != null)
                    continue;
                string station = PatrolStation(job.Key);
                int round = PatrolRound(job.Key);
                if (station != null && untaken.Contains(station))
                    continue;
                // (A station's later round with no free group left: nothing to give.)
                if (round > 0 && !free.Any(id => !taken.Contains(id)))
                    continue;
                double Nm((CommandNode Node, TaskForce Group) x) => GeoPoint.DistanceNm(x.Group.Position, job.Point);
                // ((Rework F4, traits.json "caustic": "its sector commander sends no other group to help against an enemy within 100 nm of it")
                // An enemy near a group under a Caustic commander: only that group may be given it.)
                // (Any group of its region, under its commander or the player's direct control.)
                CommandNode caustic = CausticFor(tree, region, job);
                bool Helps((CommandNode Node, TaskForce Group) x) => caustic == null || x.Node == caustic;
                // ((Rework G9) An operation of a fleet's own keeps its hands off his post's groups.)
                // ((Rework P9, D2) One he inherited at a promotion: its own groups carried on with him, as before it.)
                // ((1.0.5, B3: only groups in time) While a landing's hold runs, no job aimed
                // at that landing (its base's guard, AgainstLanding, or its own intercept) to a group that cannot close on it before the base falls
                // (Rhythm.ClosingHours beyond Invasions.HoursToGo): it keeps or takes other work. The hold over (taken, driven off), the bar with it.)
                var holdOn = OnlyInTime && GuardInTime && _invasions != null && context?.Rhythm != null
                             && (job.AgainstLanding && job.Threats != null || job.Enemy != null && job.Key == $"{InterceptJob}{job.Enemy.MoverId}")
                    ? _invasions.Holds().FirstOrDefault(h => job.AgainstLanding ? h.Base == job.Base && job.Threats.Any(e => e.MoverId == h.TaskForce.Id) : h.TaskForce.Id == job.Enemy.MoverId)
                    : default;
                bool Allowed((CommandNode Node, TaskForce Group) x) => (job.Held == null || Admiralty.Counts(tree, x.Node, job.Held.Inherited))
                    && (holdOn.TaskForce == null || context.Rhythm.ClosingHours(x.Group, holdOn.TaskForce) <= Invasions.HoursToGo(holdOn.Since, _state.Now));
                // ((1.0.5, B3) A raided stretch's box with no contact: a group with an ASW ship first (the submarine
                // intercepts' fit, as an order of preference, no bar), then the nearest as ever.)
                bool laneHunt = job.Key.StartsWith(LaneHuntJob, StringComparison.Ordinal);
                int Asw((CommandNode Node, TaskForce Group) x) => laneHunt && !x.Group.Ships.Any(s => AswShip(_catalog, s)) ? 1 : 0;
                // ((1.0.5, A2, rule 6: no route searches for stations that will not be taken) The nearest first, the odds and the
                // reach asked only until one fits (the same pick as before: the nearest of those that fit).)
                var pick = run.Where(x => free.Contains(x.Group.Id) && !taken.Contains(x.Group.Id) && Helps(x) && Allowed(x))
                    .OrderBy(Asw).ThenBy(Nm).ThenBy(x => x.Group.Id).FirstOrDefault(x => Fits(view, x.Node, x.Group, job) && ForwardOrder(view, region, x.Node, x.Group, job, jobs, held) && CanReach(view, x.Group, job.Point) && CapitalWay(view, x.Node, x.Group, job));
                // (No free group for more than a patrol: one of its own on patrol, the nearest fit.)
                // ((1.0.5, A3) Or, for a base's first guard, one of them shadowing for a converge (AlliedConverge's Shadow): a base guarded
                // before an enemy shadowed, its shadow dropped (the converge sees it gone, KeepShadow).)
                bool firstGuard = job.Kind == MissionKind.GuardBase && job.Base != null && job.Key == $"guard:{job.Base.id}";
                if (pick.Group == null && job.Score > PatrolScore)
                    pick = run.Where(x => !taken.Contains(x.Group.Id) && Helps(x) && Allowed(x) && x.Node.TaskedBy == region.Id && x.Node.Job?.StartsWith(PatrolJob) == true
                                          && (ai.TaskOf(x.Group.Id) == null || firstGuard && ai.TaskOf(x.Group.Id) is InterceptTask { Shadow: true, AttackId: not 0 }))
                        .OrderBy(Asw).ThenBy(Nm).ThenBy(x => x.Group.Id).FirstOrDefault(x => Fits(view, x.Node, x.Group, job) && ForwardOrder(view, region, x.Node, x.Group, job, jobs, held) && CanReach(view, x.Group, job.Point) && CapitalWay(view, x.Node, x.Group, job));
                if (pick.Group != null && ai.TaskOf(pick.Group.Id) is InterceptTask { Shadow: true } shadowing)
                {
                    ai.Tasks.Remove(shadowing);
                    pick.Group.Route.Clear();
                }
                // ((1.0.5, A2: "no two groups on one station while a station is empty") A station's first patrol with no free group for it: the
                // nearest fit of its groups sharing a station (on a later round), moved to it; never the other way, so none is moved back.)
                if (pick.Group == null && station != null && round == 0)
                    pick = run.Where(x => !taken.Contains(x.Group.Id) && x.Node.TaskedBy == region.Id && PatrolRound(x.Node.Job) > 0 && ai.TaskOf(x.Group.Id) == null)
                        .OrderBy(Asw).ThenBy(Nm).ThenBy(x => x.Group.Id).FirstOrDefault(x => Fits(view, x.Node, x.Group, job) && ForwardOrder(view, region, x.Node, x.Group, job, jobs, held) && CanReach(view, x.Group, job.Point) && CapitalWay(view, x.Node, x.Group, job));
                if (pick.Group == null)
                {
                    if (station != null)
                        untaken.Add(station);
                    // ((1.0.5, A3: converge on it) An enemy surface group (a landing force too, never a submarine or a
                    // convoy) it wants intercepted, or guarded against by a base's first guard, that none of its groups could take on: asked of
                    // the converge once the sectors are done (Converges).)
                    if (job.Kind == MissionKind.Hunt && job.Enemy != null && job.Key.StartsWith(InterceptJob, StringComparison.Ordinal))
                        WantConverge(region, job.Enemy);
                    else if (job.Kind == MissionKind.GuardBase && job.Base != null && job.Key == $"guard:{job.Base.id}" && job.Threats != null)
                        foreach (KnownEnemy e in job.Threats)
                            WantConverge(region, e);
                    continue;
                }
                // ((1.0.5, A2) Already on this station on a later round (its first patrol gone): the same place and words, its job's key only.)
                if (station != null && PatrolStation(pick.Node.Job) == station && pick.Node.TaskedBy == region.Id)
                {
                    held.Remove(pick.Node.Job);
                    pick.Node.Job = job.Key;
                    taken.Add(pick.Group.Id);
                    held.Add(job.Key);
                    continue;
                }
                // (Taken off its patrol: that patrol open again next round.)
                if (pick.Node.Job is string was && pick.Node.TaskedBy == region.Id)
                    held.Remove(was);
                if (Give(view, context, tree, region, pick.Node, pick.Group, job, out string givenWhat))
                {
                    taken.Add(pick.Group.Id);
                    held.Add(job.Key);
                    given++;
                    if (station != null && tree.Inside(pick.Node))
                        patrolsGiven.Add((pick.Group, givenWhat));
                }
            }
            // ((1.0.5, A2: not ten lines in one step when a fleet is released) One patrol: today's order line; two or
            // more: one line for them all, each group's Doing still naming its station and reason.)
            if (patrolsGiven.Count == 1)
                _state.Tell(patrolsGiven[0].Group.SideId, $"{region.Commander} ({Who(region)}): {patrolsGiven[0].Group.Name} to {patrolsGiven[0].What}.", MessageKind.Fleet, MessageLevel.Routine,
                    patrolsGiven[0].Group.Position, patrolsGiven[0].Group.Id);
            else if (patrolsGiven.Count > 1)
                _state.Tell(patrolsGiven[0].Group.SideId, $"{region.Commander} ({Who(region)}): {patrolsGiven.Count} groups to their patrol stations.", MessageKind.Fleet, MessageLevel.Routine,
                    PatrolPoint(region));
            // ((1.0.5, A2: a group with nowhere to go at even odds waits in port as today, saying so) A free group in port given
            // nothing though a patrol is its kind's (a warship's or a submarine's, FitsKind): no station at even odds or in reach. Its Doing says
            // so, as a group broken off does (CommandOne).
            RegionJob anyPatrol = jobs.FirstOrDefault(j => j.Key.StartsWith(PatrolJob, StringComparison.Ordinal));
            if (anyPatrol != null)
                foreach (var x in run.Where(x => free.Contains(x.Group.Id) && !taken.Contains(x.Group.Id) && !x.Group.AtSea))
                {
                    // ((1.0.5, A4) A kept-safe deck group says what refused her: no station clear of the enemy (its
                    // safety rules or its way there), else none in reach, else the odds.)
                    if (KeptSafe(x.Node, x.Group) && SurfaceShy(x.Group))
                    {
                        List<RegionJob> clear = jobs.Where(j => j.Key.StartsWith(PatrolJob, StringComparison.Ordinal) && PatrolRound(j.Key) == 0 && FitsKind(view, x.Node, x.Group, j) && CapitalWay(view, x.Node, x.Group, j)).ToList();
                        x.Node.Doing = clear.Count == 0 ? $"waiting in {_state.Base(x.Group.PortId)?.name}: no station clear of the enemy"
                            : !clear.Any(j => CanReach(view, x.Group, j.Point)) ? $"waiting in {_state.Base(x.Group.PortId)?.name}: her stations are out of reach from here"
                            : !clear.Any(j => CanReach(view, x.Group, j.Point) && EvenFor(view, x.Node, x.Group, j)) ? $"waiting in {_state.Base(x.Group.PortId)?.name}: nowhere at even odds"
                            : x.Node.Doing;
                    }
                    else if (FitsKind(view, x.Node, x.Group, anyPatrol))
                        x.Node.Doing = $"waiting in {_state.Base(x.Group.PortId)?.name}: nowhere at even odds";
                    // ((1.0.5, A4) A capital group with no station clear of the enemy (AI/AlliedCapital): it says so.)
                    else if (KeptSafe(x.Node, x.Group) && jobs.Where(j => j.Key.StartsWith(PatrolJob, StringComparison.Ordinal)).All(j => CapitalJob(view, x.Group, j, keep: false) == null))
                        x.Node.Doing = $"waiting in {_state.Base(x.Group.PortId)?.name}: no station clear of the enemy";
                }
            int busy = run.Count(x => x.Node.Work != null || ai.TaskOf(x.Group.Id) != null);
            region.Doing = run.Count == 0 ? "no task force under its command"
                : $"{busy} of {run.Count} task force{(run.Count == 1 ? "" : "s")} at work{(given > 0 ? $", {given} new order{(given == 1 ? "" : "s")}" : "")}";
        }

        // ((Rework F4) The group of a Caustic commander near the job's enemy, the only one of its sector that may be given it; null: any.)
        private CommandNode CausticFor(CommandTree tree, CommandNode region, RegionJob job) =>
            job.Enemy == null ? null
                : tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce && CommanderTraits.Has(_state, n, "caustic")
                                                   && _state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId) is TaskForce g && g.AtSea
                                                   && GeoPoint.DistanceNm(g.Position, job.Enemy.Position) <= CommanderTraits.CausticNm)
                    .FirstOrDefault();

        // ((1.0.5, A2) A patrol job's station ("approach:maizuru" of "patrol:approach:maizuru:1") and round (1), null and -1 for any other job.)
        internal static string PatrolStation(string key)
        {
            if (key == null || !key.StartsWith(PatrolJob, StringComparison.Ordinal))
                return null;
            int last = key.LastIndexOf(':');
            return last <= PatrolJob.Length ? null : key.Substring(PatrolJob.Length, last - PatrolJob.Length);
        }

        internal static int PatrolRound(string key) =>
            PatrolStation(key) != null && int.TryParse(key.Substring(key.LastIndexOf(':') + 1), out int round) ? round : -1;

        // Free for its region's work: no work of the player's nor of its own, no task of its commander's under way (a chase, a trip home), and
        // ready: at sea needing no port, or in port ready to sail.
        // ((Rework F4) Its own commander's port thresholds (AI/CommanderTraits); a Rigid one waiting for the player's orders (NeedsOrders) takes
        // none from its region.)
        // ((1.0.5, B2: no repeated "broke off") Covering after a break-off while its commander's own odds
        // break-off would fire where it is now (CommanderOdds.Outmatched, asked without acting): no new job yet; it keeps covering until it no
        // longer would (out of the enemy's join range, or even again). `view`: the sector's picture (its round's pick passes it; other callers
        // as before). Tests' switch: OutmatchedNotFree.
        internal static bool OutmatchedNotFree = true;

        private bool Available(AiContext context, SideAiState ai, CommandNode node, TaskForce group, SideView view = null) =>
            // ((1.0.1 package 5) Covering elsewhere after a break-off (AI/CommanderOdds.Cover) is no work: the next job taken at even odds.)
            node.Work == null && !node.NeedsOrders && (ai.TaskOf(group.Id) is null or CommandMoveTask { Cover: true })
            && (group.AtSea ? CommanderTraits.NeedsPort(context, node, group) == null : AiTask.ReadyToSail(context, group))
            && !(view != null && OutmatchedNotFree && group.AtSea && ai.TaskOf(group.Id) is CommandMoveTask { Cover: true } && Outmatched(view, node, group, out _, out _, out _));

        // ((1.0.1 package 5, item 20: count what joins, never below even) A job of any kind (guard, lane cover, cover a landing,
        // hold, patrol, hunt, escort) is taken or kept only at even odds or better against what would join where it is done, its area round it,
        // as his side knows it (AI/CommanderOdds.JoinsAt): before, only a hunt read odds, and a fleet action's hunt counted the group twice
        // (FleetActionGroups, now only how many groups it sends).
        // ((1.0.5, A4: forward, where safe) The order a carrier's group (a deck's group kept safe:
        // AlliedCapital.SurfaceShy) is offered its sector's patrol stations in: the station farthest toward the enemy (nearest the enemy's base
        // nearest the sector's middle, TowardEnemy, as Edge measures it) among its lanes and its middle that it may take (FitsKind: its safety
        // rules, its place drawn back by ClearPoint as built) and no group holds; a base's approaches only when no such station passes, so the
        // smaller groups get the approaches. The edge stays barred to it (FitsKind). Asked only as a station is given: a held one is kept (A2).
        private bool ForwardOrder(SideView view, CommandNode region, CommandNode node, TaskForce group, RegionJob job, List<RegionJob> jobs, HashSet<string> held)
        {
            if (!(PatrolStation(job.Key) is string station) || !KeptSafe(node, group) || !SurfaceShy(group))
                return true;
            string forward = ForwardStation(view, region, node, group, jobs, held);
            return station.StartsWith("approach:", StringComparison.Ordinal) ? forward == null : forward == null || station == forward;
        }

        private string ForwardStation(SideView view, CommandNode region, CommandNode node, TaskForce group, List<RegionJob> jobs, HashSet<string> held)
        {
            if (!(PatrolPoint(region) is GeoPoint middle) || !(TowardEnemy(view, middle, out _) is BaseDefinition toward))
                return null;
            GeoPoint enemy = At(toward);
            var heldStations = new HashSet<string>(held.Select(PatrolStation).Where(s => s != null), StringComparer.Ordinal);
            string best = null;
            double bestNm = double.MaxValue;
            foreach (RegionJob j in jobs)
            {
                if (!(PatrolStation(j.Key) is string s) || PatrolRound(j.Key) != 0 || s == "edge" || s.StartsWith("approach:", StringComparison.Ordinal) || heldStations.Contains(s)
                    // ((1.0.5, A4) Only a station that passes her whole pick (Fits: its kind and odds; CanReach;
                    // CapitalWay): one she could not be given never bars her from the approaches.)
                    || !(CapitalJob(view, group, j, keep: false) is var (at, _)) || !Fits(view, node, group, j) || !CanReach(view, group, j.Point) || !CapitalWay(view, node, group, j))
                    continue;
                double nm = GeoPoint.DistanceNm(at, enemy);
                if (nm < bestNm - 1e-6 || Math.Abs(nm - bestNm) <= 1e-6 && string.CompareOrdinal(s, best) < 0)
                    (best, bestNm) = (s, nm);
            }
            return best;
        }

        private bool Fits(SideView view, CommandNode node, TaskForce group, RegionJob job, bool keep = false) =>
            FitsKind(view, node, group, job, keep) && EvenFor(view, node, group, job);

        private bool EvenFor(SideView view, CommandNode node, TaskForce group, RegionJob job)
        {
            double own = Strength(group);
            double enemy = job.Enemy != null
                ? Strength(job.Enemy) + JoinsAt(view, job.Enemy.Position, own, job.AreaNm, except: job.Enemy.MoverId)
                : JoinsAt(view, job.Point, own, job.AreaNm);
            // ((1.0.5, B2: they still go only at even odds together) A guard against a landing weighed against
            // the landing too, wherever it is: its strength and what would join it there (the strongest such landing of its threats), not only
            // what is near the guard's point.)
            KnownEnemy landing = null;
            if (job.AgainstLanding && job.Threats != null)
            {
                Dictionary<int, BaseDefinition> landings = LandingsOnUs(view);
                foreach (KnownEnemy e in job.Threats.Where(e => landings.ContainsKey(e.MoverId)))
                {
                    double there = Strength(e) + JoinsAt(view, e.Position, own, except: e.MoverId);
                    if (there > enemy)
                        (enemy, landing) = (there, e);
                }
            }
            // ((1.0.1 package 5: count what joins, for both sides) What would join it there counted too (FriendsAt): groups
            // working near each other reach even odds together. Within a day of a break-off, the enemy it broke off from still weighed at
            // that place (EnemyAt).)
            GeoPoint at = landing?.Position ?? job.Enemy?.Position ?? job.Point;
            if (node.BrokeOffAt != default)
                enemy = Math.Max(enemy, EnemyAt(view, node, group, at, job.AreaNm));
            return enemy <= 0 || CommanderTraits.Accepts(_state, node, OursAt(view, group, at, enemy, job.AreaNm), enemy);
        }

        private bool FitsKind(SideView view, CommandNode node, TaskForce group, RegionJob job, bool keep = false, bool safety = true)
        {
            if (Landing(group))
                return false;
            // ((1.0.5, A4: kept safe, breaks off early) A carrier or battleship group: no hunt of a surface group, and
            // a job only where it is clear of enemy surface groups and the submarines his side holds and short of the air's cut by RouteDanger, a
            // patrol drawn back when its station is not (AI/AlliedCapital.CapitalJob; `keep`: a job it holds). Its way there: CapitalWay.
            // `safety` false: the rest alone (AlliedCapital.HandedRefusal asks whether it was the safety that refused it).)
            if (safety && KeptSafe(node, group) && !CapitalKeeps(view, node, group, job, keep))
                return false;
            // ((Rework G9) A hold is warships'.)
            if (job.Hold && (Submarines(group) || !Combatant(group)))
                return false;
            // ((Rework G9-5) A phase handed down: the group its kind asks for. A base held is held, whatever the threat.)
            if (job.HandedPhase != null && !FitsHanded(group, job.HandedPhase))
                return false;
            if (job.Hold)
                return true;
            bool boats = Submarines(group);
            // ((1.0.5, A2) A patrol station: a submarine never off a base's approaches, a station for boats only
            // never a surface group's; a capital group (a carrier or battleship: BattleImportance.IsCapital) never on the side toward
            // the enemy.) ((1.0.5, A4: battleship groups fight as before) A group with a deck alone (a carrier or helicopter cruiser
            // with a capital ship); a battleship group may take it.)
            if (PatrolStation(job.Key) is string station)
            {
                if (boats ? station.StartsWith("approach:", StringComparison.Ordinal) : job.BoatsOnly)
                    return false;
                if (station == "edge" && HasCarrier(_catalog, group) && group.Ships.Any(s => BattleImportance.IsCapital(_catalog, s)))
                    return false;
            }
            switch (job.Kind)
            {
                case MissionKind.GuardBase:
                    return !boats && Combatant(group) && job.Threat >= GuardLeastShare * Strength(group);
                case MissionKind.CoverLanding:
                    return !boats && Combatant(group);
                case MissionKind.CoverLane:
                    return _seaLanes != null && _seaLanes.Warship(group);
                case MissionKind.Hunt when job.Enemy != null:
                    if (job.Enemy.Kind == ContactKind.Submarine)
                        return !boats && group.Ships.Any(s => AswShip(_catalog, s));
                    // ((Rework F4) By the odds its own commander takes an enemy on at: AI/CommanderTraits. (1.0.1 package 5, item 20) With what joins
                    // him, the group alone: EvenFor, as every job.)
                    return !(node.Steering.KeepCarrierBack && HasCarrier(_catalog, group));
                default:
                    // ((1.0.1 oilers, players: the allied commander sent the Darwin Replenishment Group on patrol) A patrol, a hunt round an
                    // area, an escort: warships' or submarines', never a group of replenishment ships only (Combatant).
                    return boats || Combatant(group);
            }
        }

        // What its region needs done now (see the class).
        private List<RegionJob> Jobs(SideView view, AiContext context, CommandNode region)
        {
            var jobs = new List<RegionJob>();
            // ((Rework F4) Its commander's stance and priorities: AI/CommanderTraits.)
            Stance stance = CommanderTraits.StanceOf(_state, region);
            List<CommandPriority> ranked = CommanderTraits.Ranked(_state, region, RegionRanked(region));
            List<KnownEnemy> fresh = view.Enemies.Where(e => (e.Kind == ContactKind.Surface || e.Kind == ContactKind.Submarine) && Fresh(view, e)).ToList();
            // (Guards: our bases inside it threatened by an enemy surface group, warships not merchantmen: each such group within GuardThreatNm
            // threatens the nearest of them that ships can guard.)
            // ((Rework G9: guarding depends on the threat) A base's threat is those groups together: it has one guard, then
            // more, added one a round, until they match it at the sector's stance odds, GuardsPerBase at most (AddGuards); no guard against
            // an enemy worth under GuardLeastShare of the group that would guard, Fits.)
            if (context.Missions != null)
            {
                List<(BaseDefinition Base, GeoPoint Sea)> guardable = _state.Definition.bases
                    .Where(b => _state.OwnerOf(b.id) == view.SideId && InRegion(region, At(b)) && context.Missions.GuardPoint(b) != null)
                    .Select(b => (Base: b, Sea: context.Missions.GuardPoint(b).Value)).ToList();
                var threats = new Dictionary<string, double>();
                var by = new Dictionary<string, List<KnownEnemy>>();
                // ((1.0.5, B2: everything turns on it) An enemy landing within ThreatNm of the base of ours it makes for
                // (AlliedLandingDefence.LandingsOnUs) threatens that base, not the nearest; its guards first of the sector's jobs (AgainstLanding).)
                Dictionary<int, BaseDefinition> landings = LandingsOnUs(view);
                var landedOn = new HashSet<string>(StringComparer.Ordinal);
                foreach (KnownEnemy e in fresh.Where(e => e.Kind == ContactKind.Surface && !KnownConvoy(e)).OrderBy(e => e.MoverId))
                {
                    var nearest = guardable.Where(g => GeoPoint.DistanceNm(e.Position, At(g.Base)) <= GuardThreatNm)
                        .OrderBy(g => GeoPoint.DistanceNm(e.Position, At(g.Base))).ThenBy(g => g.Base.id, StringComparer.Ordinal).FirstOrDefault();
                    if (landings.TryGetValue(e.MoverId, out BaseDefinition aimed) && guardable.FirstOrDefault(g => g.Base == aimed) is var on && on.Base != null)
                    {
                        nearest = on;
                        landedOn.Add(aimed.id);
                    }
                    if (nearest.Base == null)
                        continue;
                    threats.TryGetValue(nearest.Base.id, out double so);
                    threats[nearest.Base.id] = so + Strength(e);
                    if (!by.TryGetValue(nearest.Base.id, out List<KnownEnemy> list))
                        by[nearest.Base.id] = list = new List<KnownEnemy>();
                    list.Add(e);
                }
                foreach (var g in guardable.Where(g => threats.ContainsKey(g.Base.id)).OrderBy(g => g.Base.id, StringComparer.Ordinal))
                    AddGuards(jobs, region, g.Base, g.Sea, threats[g.Base.id], stance, by[g.Base.id],
                        againstLanding: landedOn.Contains(g.Base.id), heldLanding: by[g.Base.id].Any(e => landings.ContainsKey(e.MoverId) && HeldBySide(view, e)));
                // ((Rework G9: a commander picks Cover a landing) Our landing groups at sea inside it, the AI's and the player's alike:
                // one warship group each, none given while a group this sector didn't send is covering it (the player's own, or one that has
                // come with it from the sector before, which stays with it until the landing is over: Unwanted).)
                foreach (TaskForce landing in _state.TaskForces.Where(t => t.SideId == view.SideId && t.AtSea && t.Convoy == null && InRegion(region, t.Position) && context.Missions.LandingGroup(t)).OrderBy(t => t.Id))
                    jobs.Add(new RegionJob
                    {
                        Key = $"coverlanding:{landing.Id}", Score = CoverLandingScore, Kind = MissionKind.CoverLanding, Point = landing.Position, Landing = landing,
                        What = $"cover {landing.Name}'s landing", Covered = CoveredByAnother(landing, region),
                    });
            }
            AddOperationJobs(jobs, view, context, region, stance);
            // ((1.0.1, defendPatrol: one patrol + sub hunt only on a commander-set Defend) A Defend its fleet commander set (not the
            // player's, on it or passed down from his fleet's) keeps one patrol and hunts the submarines seen in its waters; the player's Defend
            // stays the guards only.)
            bool commandersDefend = stance == Stance.Defend && region.SetByCommander.Contains(CommandRules.StanceKey)
                                    && !region.Locked.Contains(CommandRules.StanceKey) && !region.Given.Contains(CommandRules.StanceKey);
            // (Intercepts: the enemy seen lately inside it.)
            if (stance != Stance.Defend || commandersDefend)
                foreach (KnownEnemy e in fresh.Where(e => InRegion(region, e.Position) && (stance != Stance.Defend || e.Kind == ContactKind.Submarine)).OrderBy(e => e.MoverId))
                {
                    CommandPriority category = e.Kind == ContactKind.Submarine ? CommandPriority.Submarines : KnownConvoy(e) ? CommandPriority.Lanes : CommandPriority.Surface;
                    if (!_orders.Nav.TrySnapToSea(e.Position, out GeoPoint sea))
                        continue;
                    // ((1.0.5, A1: region job text becomes 'investigate a reported contact' where it said 'hunt <name>') One his
                    // side does not hold (a truth view's), unnamed; said as an intelligence report when given (Give).)
                    bool held = HeldBySide(view, e);
                    jobs.Add(new RegionJob
                    {
                        Key = $"{InterceptJob}{e.MoverId}", Score = 1 + CommandRules.Weight(ranked, category), Kind = MissionKind.Hunt, Point = sea, Enemy = e,
                        What = held ? $"hunt {EnemyName(view, e)}" : InvestigateJob, Reported = !held,
                    });
                }
            // ((1.0.5, B3: hunts and covers earlier) A hunt on each raided lane stretch of the sector, under the
            // intercepts' stance gate: its raider's intercept (made when the sector had none, named for the stretch), else a box at its last
            // attack. AI/AlliedLanes.)
            if (stance != Stance.Defend || commandersDefend)
                foreach (RaidedStretch r in RaidedStretches(view, region))
                {
                    if (r.Raider != null)
                    {
                        if (stance == Stance.Defend && r.Raider.Kind != ContactKind.Submarine)
                            continue;
                        RegionJob hunt = jobs.FirstOrDefault(j => j.Key == $"{InterceptJob}{r.Raider.MoverId}");
                        if (hunt == null)
                        {
                            if (!_orders.Nav.TrySnapToSea(r.Raider.Position, out GeoPoint sea))
                                continue;
                            hunt = new RegionJob
                            {
                                Key = $"{InterceptJob}{r.Raider.MoverId}", Kind = MissionKind.Hunt, Point = sea, Enemy = r.Raider, Reported = !HeldBySide(view, r.Raider),
                                Score = 1 + CommandRules.Weight(ranked, r.Raider.Kind == ContactKind.Submarine ? CommandPriority.Submarines : CommandPriority.Surface),
                            };
                            jobs.Add(hunt);
                        }
                        hunt.Stretch = r.Segment;
                        hunt.What = r.What;
                    }
                    else if (stance != Stance.Defend && _orders.Nav.TrySnapToSea(r.Attacked.Value, out GeoPoint sea))
                        jobs.Add(new RegionJob
                        {
                            Key = $"{LaneHuntJob}{r.Segment.Id}", Score = 1 + CommandRules.Weight(ranked, CommandPriority.Lanes), Kind = MissionKind.Hunt, Point = sea, AreaNm = InterceptBoxNm,
                            Stretch = r.Segment, What = r.What,
                        });
                }
            // (Covers: our lane segments inside it under CoverBelow.)
            // ((1.0.5, B3) Under AlliedCoverBelow (the lanes' "secure" mark) since; with the enemy's hysteresis (CommanderLanes.ReleaseCovers,
            // CoverSegment): a held cover kept while a submarine or surface group is known on it (Threatened), and a cover let go (CoverReleased,
            // CommandRegion) not given again for LaneCoverRespiteHours unless the lane falls below CoverBelow.)
            double coverBelow = ForPlayer && AlliedLaneHunts ? AlliedCoverBelow : CoverBelow;
            if (_seaLanes != null)
                foreach (LaneSegment segment in _seaLanes.Network.SegmentsOf(view.SideId).Where(s => InRegion(region, s.Mid)).OrderBy(s => s.Id, StringComparer.Ordinal))
                {
                    if (!(_seaLanes.StateOf(segment) is LaneSegmentState lane))
                        continue;
                    bool want = lane.Quality < coverBelow;
                    if (want && coverBelow > CoverBelow && lane.Quality >= CoverBelow && context.Ai?.CoverReleased.TryGetValue(segment.Id, out DateTime let) == true
                        && (_state.Now - let).TotalHours < LaneCoverRespiteHours)
                        want = false;
                    if (!want && !(coverBelow > CoverBelow && Threatened(segment) && _state.Command.Children(region).Any(n => n.TaskedBy == region.Id && n.Job == $"cover:{segment.Id}")))
                        continue;
                    jobs.Add(new RegionJob
                    {
                        Key = $"cover:{segment.Id}", Score = 0.5 + CommandRules.Weight(ranked, CommandPriority.Lanes), Kind = MissionKind.CoverLane, Point = segment.Mid,
                        Segment = segment, What = $"cover {Missions.LaneName(segment)}",
                    });
                }
            // ((1.0.5, A2: mostly at sea; allied ships should not just hang in port) Patrols for
            // every group it runs, on any stance (no cap: before, Hold one, Attack HuntsOnAttack (2) hunts, Defend none, "the rest wait in
            // port"): its stations (Stations), each its own place and reason, the most valuable first; a station a second time (round 1, 2,
            // ...) only after every station once, so no two groups share one while another is empty. As many rounds as it has groups, so
            // that a station no group can take at even odds leaves none of them in port for want of a slot (CommandRegion skips that station's
            // later rounds). Their scores fall from PatrolScore by their order, all at or under it: a patrol never takes a group off another.
            List<Station> stations = Stations(view, context, region, stance, jobs);
            int groups = stations.Count == 0 ? 0 : Run(_state.Command, region).Count(x => !Landing(x.Group));
            int n = stations.Count * groups, k = 0;
            for (int round = 0; round < groups; round++)
                foreach (Station s in stations)
                    jobs.Add(new RegionJob
                    {
                        Key = $"{PatrolJob}{s.Id}:{round}", Score = PatrolScore * (n - k++) / n, Kind = s.Hunt ? MissionKind.Hunt : MissionKind.Patrol, Point = s.Point,
                        AreaNm = s.AreaNm, What = s.What, BoatsOnly = s.BoatsOnly,
                    });
            return jobs;
        }

        public const string PatrolJob = "patrol:";
        // ((1.0.5, B3) Tests' switch for "a landing's guard only to a group in time" (CommandRegion's pick).)
        internal static bool GuardInTime = true;
        // ((1.0.5, B3) A raided lane stretch's hunt where his side holds no contact on the raider: a Hunt box at its last attack (RaidedStretches).)
        public const string LaneHuntJob = "lanehunt:";

        // ((1.0.5, A2) A patrol station of a sector: where (Point, at sea and inside it), the box its patrol keeps (AreaNm), its reason as the
        // player reads it in the order line and the group's Doing (What), a Hunt on Attack (Hunt), its key in the patrol's job (Id);
        // one for submarines only (BoatsOnly: a lane or the middle on Defend).)
        private sealed class Station
        {
            public string Id, What;
            public GeoPoint Point;
            public double AreaNm;
            public bool Hunt, BoatsOnly;
        }

        // ((1.0.5, A2: each extra patrol gets its own station with a reason the player can read, drawn from what the sector has)
        // A sector's patrol stations, the most valuable first:
        // - the approaches to each of our bases inside it by the sea (its guard's own point, Missions.GuardPoint), a depot first, then by its
        //   income: "patrol the approaches to Maizuru"; a base guarded this round last of all (its guard is there already);
        // - its supply lanes, one station a lane of ours with a segment whose middle is inside it, at its weakest such segment not covered this
        //   round (Cover a lane): "patrol the Yokosuka-Maizuru lane";
        // - its side toward the enemy (Edge): "patrol the north-west of Sea of Japan toward Vladivostok";
        // - its middle (PatrolPoint, today's patrol): "patrol in Sea of Japan".
        // On Attack its side toward the enemy comes first and it and the middle are Hunts ("hunt ..."); on Hold the bases' approaches first. On
        // Defend (the patrols keep to its bases' approaches) the approaches; for submarines, which
        // never keep off a port, its lanes and its middle (BoatsOnly); no base of ours by the sea in it: its middle for every group.
        // The bases' approaches and lanes are boxes of the usual size (Missions.AreaNm); the middle keeps today's (Missions.Sizes.Max()).
        // ((Keys must be stable, or a held patrol is released and given again, its order said twice) A station's
        // key names what it is for, never a place that moves: the base, the lane (`lane:<lane key>`, its point following its weakest segment),
        // the edge, the middle. Two stations closer than half a hunt's box (InterceptBoxNm / 2, the box-follow's own measure) are one: the one
        // with the smaller key kept, whatever their order; a station a group of this sector holds is always kept while it exists.)
        private List<Station> Stations(SideView view, AiContext context, CommandNode region, Stance stance, List<RegionJob> jobs)
        {
            GeoPoint? middle = PatrolPoint(region);
            bool attack = stance == Stance.Attack, defend = stance == Stance.Defend;
            string verb = attack ? "hunt" : "patrol";
            var approaches = new List<Station>();
            var guardedApproaches = new List<Station>();
            if (context.Missions != null)
            {
                var guarded = new HashSet<string>(jobs.Where(j => j.Kind == MissionKind.GuardBase && j.Base != null).Select(j => j.Base.id), StringComparer.Ordinal);
                foreach (BaseDefinition b in _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == view.SideId && InRegion(region, At(b)))
                             .OrderByDescending(b => b.depot).ThenByDescending(b => b.income).ThenBy(b => b.id, StringComparer.Ordinal))
                    if (context.Missions.GuardPoint(b) is GeoPoint off && InRegion(region, off))
                        (guarded.Contains(b.id) ? guardedApproaches : approaches).Add(new Station { Id = $"approach:{b.id}", Point = off, AreaNm = Missions.AreaNm, What = $"patrol the approaches to {b.name}" });
            }
            bool anyApproach = approaches.Count + guardedApproaches.Count > 0;
            var lanes = new List<Station>();
            if (_seaLanes != null)
            {
                var covered = new HashSet<string>(jobs.Where(j => j.Kind == MissionKind.CoverLane && j.Segment != null).Select(j => j.Segment.Id), StringComparer.Ordinal);
                double Quality(LaneSegment s) => (_seaLanes.StateOf(s) as LaneSegmentState)?.Quality ?? 100;
                var weakest = new List<(Station Station, double Quality)>();
                foreach (SupplyLane lane in _seaLanes.Network.LanesOf(view.SideId))
                {
                    LaneSegment at = lane.Segments.Where(s => InRegion(region, s.Mid))
                        .OrderBy(s => covered.Contains(s.Id)).ThenBy(Quality).ThenBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault();
                    if (at != null)
                        weakest.Add((new Station { Id = $"lane:{lane.Key}", Point = at.Mid, AreaNm = Missions.AreaNm, What = $"patrol the {lane.Name} lane", BoatsOnly = defend }, Quality(at)));
                }
                lanes = weakest.OrderBy(x => x.Quality).ThenBy(x => x.Station.Id, StringComparer.Ordinal).Select(x => x.Station).ToList();
            }
            Station edge = !defend && middle is GeoPoint m && Edge(view, region, m) is (GeoPoint where, string word, BaseDefinition toward)
                ? new Station { Id = "edge", Point = where, AreaNm = Missions.AreaNm, Hunt = attack, What = $"{verb} the {word} of {region.Commander} toward {toward.name}" }
                : null;
            Station centre = middle is GeoPoint c
                ? new Station { Id = "middle", Point = c, AreaNm = Missions.Sizes.Max(), Hunt = attack, What = $"{verb} in {region.Commander}", BoatsOnly = defend && anyApproach }
                : null;
            var ordered = new List<Station>();
            if (attack && edge != null)
                ordered.Add(edge);
            ordered.AddRange(approaches);
            if (defend)
                ordered.AddRange(guardedApproaches);
            ordered.AddRange(lanes);
            if (edge != null && !attack)
                ordered.Add(edge);
            if (centre != null)
                ordered.Add(centre);
            if (!defend)
                ordered.AddRange(guardedApproaches);
            // (Each held station's box where its group keeps it now, by station.)
            var holding = new Dictionary<string, GeoPoint?>(StringComparer.Ordinal);
            foreach (CommandNode n in _state.Command.Children(region).Where(n => n.TaskedBy == region.Id))
                if (PatrolStation(n.Job) is string id && !holding.ContainsKey(id))
                    holding[id] = n.Work?.Point;
            // ((1.0.5, A2: no two patrol boxes side by side) A held lane station whose weakest segment now lies within
            // half a hunt's box of another held station's box: its point not moved there; it keeps its last one (its group's box).)
            foreach (Station s in lanes)
                if (holding.TryGetValue(s.Id, out GeoPoint? last) && last is GeoPoint was
                    && holding.Any(h => h.Key != s.Id && h.Value is GeoPoint other && GeoPoint.DistanceNm(other, s.Point) < InterceptBoxNm / 2))
                    s.Point = was;
            return ordered.Where(s => holding.ContainsKey(s.Id)
                                      || !ordered.Any(t => string.CompareOrdinal(t.Id, s.Id) < 0 && GeoPoint.DistanceNm(t.Point, s.Point) < InterceptBoxNm / 2)).ToList();
        }

        // ((1.0.5, A2) The enemy's base nearest to `middle` (a sector's), and how far: what "toward the enemy" means for its side's edge (Edge)
        // and (A4) for the order a carrier is offered its stations in (ForwardStation). Null: none known.)
        private BaseDefinition TowardEnemy(SideView view, GeoPoint middle, out double nearest)
        {
            BaseDefinition toward = null;
            nearest = double.MaxValue;
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (!(_state.OwnerOf(b.id) is string owner) || owner == view.SideId)
                    continue;
                double nm = GeoPoint.DistanceNm(middle, At(b));
                if (nm < nearest || nm == nearest && string.CompareOrdinal(b.id, toward.id) < 0)
                    (toward, nearest) = (b, nm);
            }
            return toward;
        }

        // ((1.0.5, A2) A sector's side toward the enemy: from its middle toward the enemy's base nearest to it, the farthest point still inside
        // it at sea (in steps of the usual patrol box, Missions.AreaNm, no farther than that base), drawn back by that box's orbit (x sqrt(2),
        // as a patrol orbits) so its patrol keeps inside; null when that is within half a hunt's box of the middle (a sector too narrow that
        // way) or no enemy base is known. Bases and sectors never move: worked out once per sector and enemy base (_edges, not saved).)
        private (GeoPoint At, string Word, BaseDefinition Toward)? Edge(SideView view, CommandNode region, GeoPoint middle)
        {
            BaseDefinition toward = TowardEnemy(view, middle, out double nearest);
            if (toward == null)
                return null;
            string key = $"{region.SectorId}>{toward.id}";
            if (!_edges.TryGetValue(key, out GeoPoint? found))
            {
                double bearing = GeoPoint.BearingDeg(middle, At(toward));
                GeoPoint? last = null;
                for (double nm = Missions.AreaNm; nm < nearest; nm += Missions.AreaNm)
                {
                    GeoPoint p = GeoPoint.Offset(middle, bearing, nm);
                    if (!InRegion(region, p))
                        break;
                    last = p;
                }
                found = null;
                if (last is GeoPoint far)
                {
                    double back = GeoPoint.DistanceNm(middle, far) - Missions.AreaNm * Math.Sqrt(2);
                    if (back >= InterceptBoxNm / 2 && _orders.Nav.TrySnapToSea(GeoPoint.Offset(middle, bearing, back), out GeoPoint sea) && InRegion(region, sea)
                        && GeoPoint.DistanceNm(middle, sea) >= InterceptBoxNm / 2)
                        found = sea;
                }
                _edges[key] = found;
            }
            return found is GeoPoint at ? (at, Sim.Rescues.CompassWord(GeoPoint.BearingDeg(middle, at)), toward) : ((GeoPoint, string, BaseDefinition)?)null;
        }

        private readonly Dictionary<string, GeoPoint?> _edges = new Dictionary<string, GeoPoint?>(StringComparer.Ordinal);

        // ((Rework G9) The phases under way of its own fleet's operations (Sim/AdmiraltyHeld) lying in this sector: a hold in as many groups as make up the warships it
        // wants, GuardsPerBase at most; a fleet action in up to FleetActionGroups until they match the enemy at the sector's odds, a hunt where he is seen, else a patrol
        // of where he is believed; a raid in one group. Slots come one a round, as guards do.)
        private void AddOperationJobs(List<RegionJob> jobs, SideView view, AiContext context, CommandNode region, Stance stance)
        {
            CommandTree tree = _state.Command;
            foreach (HeldOperation held in tree.Held)
            {
                AdmiraltyOrder phase = held.Phase;
                // ((The AI sends no other ships for it) A phase that has reached the player as his own order is his to do. A landing's is given to its group: CommandLandings.)
                if (phase?.Status != OrderStatus.Active || phase.PlayerOrderId != 0 || phase.Kind == OrderKind.CapturePort || tree.FleetOf(region)?.Id != held.HolderId || !InRegion(region, phase.Area)
                    || !_orders.Nav.TrySnapToSea(phase.Area, out GeoPoint sea))
                    continue;
                bool hold = Admiralty.HoldsArea(phase);
                KnownEnemy enemy = phase.Kind == OrderKind.FleetAction ? view.Enemies.FirstOrDefault(e => e.MoverId == phase.TargetId && Fresh(view, e)) : null;
                string what = hold ? $"hold the area for Operation {held.Operation.Name}"
                    : phase.Kind == OrderKind.FleetAction ? $"find the enemy's main force for Operation {held.Operation.Name}"
                    : $"raid his shipping for Operation {held.Operation.Name}";
                var shape = new RegionJob
                {
                    Kind = enemy != null ? MissionKind.Hunt : MissionKind.Patrol, Point = enemy?.Position ?? sea, Enemy = enemy, What = what, Held = held, Hold = hold,
                    AreaNm = enemy != null ? InterceptBoxNm : hold ? Missions.Sizes.Min() : phase.Kind == OrderKind.FleetAction ? Missions.Sizes.Max() : Missions.Sizes[2],
                };
                AddSlots(jobs, region, shape, $"op:{held.Operation.Id}:{phase.Phase}", hold ? GuardsPerBase : phase.Kind == OrderKind.FleetAction ? FleetActionGroups : 1,
                    hold ? Admiralty.HoldWarships : enemy != null ? Strength(enemy) * CommandRules.Odds(stance) : double.MaxValue, g => hold ? Warships(g) : Strength(g));
            }
            AddHandedJobs(jobs, view, context, region, stance);
        }

        // An operation's phase in as many jobs as make up what it wants, `slots` at most; a job more only once the one before it is filled, so they come one a round.
        private void AddSlots(List<RegionJob> jobs, CommandNode region, RegionJob shape, string prefix, int slots, double need, Func<TaskForce, double> worth)
        {
            List<CommandNode> tasked = _state.Command.Children(region).Where(n => n.TaskedBy == region.Id && n.Job?.StartsWith(prefix) == true).ToList();
            OpenSlots(slots, slot => $"{prefix}:{slot}", tasked, (slot, key) => jobs.Add(shape.Slot(key, OperationScore - 0.01 * slot)), worth, need);
        }

        // (AddSlots, AddGuards) Slot after slot while those before are filled and short of `need`, `slots` at most.
        // ((1.0.5, A2: jobs taken back at once) A held slot after an empty one is kept: the first guard sunk is no reason to let the others go
        // (before, RetaskHours covered it); no new slot is opened past an empty one.)
        private void OpenSlots(int slots, Func<int, string> keyOf, List<CommandNode> tasked, Action<int, string> add, Func<TaskForce, double> worth, double need)
        {
            TaskForce Holder(string key) => tasked.FirstOrDefault(n => n.Job == key) is CommandNode on ? _state.TaskForces.FirstOrDefault(t => t.Id == on.MoverId) : null;
            int lastHeld = -1;
            for (int slot = 0; slot < slots; slot++)
                if (Holder(keyOf(slot)) != null)
                    lastHeld = slot;
            double have = 0;
            bool gap = false;
            for (int slot = 0; slot < slots; slot++)
            {
                string key = keyOf(slot);
                TaskForce group = Holder(key);
                if (group == null && gap && slot > lastHeld)
                    return;
                add(slot, key);
                if (group != null)
                {
                    have += worth(group);
                    if (have >= need)
                        return;
                }
                else if (slot >= lastHeld)
                    return;
                else
                    gap = true;
            }
        }

        // ((Rework G9-5: Hand to commander) The phases of the player's own operations handed down to this sector, or to its fleet with this sector the one to do them
        // (HandedWorker; one with groups already on it keeps them, as a fleet action's area moves on over a sector line). A landing goes by CommandLandings, a land
        // strike's firing by CommandHandedStrikes.)
        // ((1.0.5, C1: an operation the player hands down is a priority for the fleet commander, everything but a base in
        // danger) The same jobs in every sector of the commander it was handed to (a sector holder: its own), counted over them all (HandedJobs), so that a group on one
        // in any of them keeps it; given by CommandHanded, never by a sector's own round.)
        private void AddHandedJobs(List<RegionJob> jobs, SideView view, AiContext context, CommandNode region, Stance stance)
        {
            CommandTree tree = _state.Command;
            foreach (AdmiraltyOperation operation in _state.Operations)
            {
                if (!(HandedWork(operation) is AdmiraltyOrder phase))
                    continue;
                string prefix = Admiralty.HandedPrefix(operation, phase) + ":";
                if (!HandedSectors(tree, operation).Contains(region) && !tree.Children(region).Any(n => n.TaskedBy == region.Id && n.Job?.StartsWith(prefix) == true))
                    continue;
                jobs.AddRange(HandedJobs(view, context, tree, operation, phase));
            }
        }

        // ((1.0.5, C1) A handed operation's phase under way that becomes sector jobs: not a landing (CommandLandings); null: none.)
        private AdmiraltyOrder HandedWork(AdmiraltyOperation operation) =>
            operation.HandedTo != 0 && operation.Status == OrderStatus.Active && Admiralty.PhaseUnderWay(_state, operation) is AdmiraltyOrder phase
            && phase.Kind != OrderKind.CapturePort && phase.Kind != OrderKind.LandBeach ? phase : null;

        // ((1.0.5, C1) The sectors whose groups may take a handed operation: a sector holder's own; a fleet's on Automatic (as Admiralty.GroupsRunBy counts them).)
        private List<CommandNode> HandedSectors(CommandTree tree, AdmiraltyOperation operation)
        {
            CommandNode holder = tree.Node(operation.HandedTo);
            if (holder == null)
                return new List<CommandNode>();
            return holder.Level == CommandLevel.Sector ? new List<CommandNode> { holder } : tree.SectorsOf(holder).Where(tree.Automatic).OrderBy(r => r.Id).ToList();
        }

        // ((1.0.5, C1) A handed phase's slot jobs, the same in every sector: shaped from the sector that would have done it alone before (HandedWorker: the place of a raid on
        // the lanes, the stance's odds), its slots opened one a round as before (OpenSlots) but counted over every group on it, wherever it lies.)
        private List<RegionJob> HandedJobs(SideView view, AiContext context, CommandTree tree, AdmiraltyOperation operation, AdmiraltyOrder phase)
        {
            var jobs = new List<RegionJob>();
            CommandNode shapedBy = HandedWorker(tree, context, operation, phase);
            if (shapedBy == null || !(HandedShape(view, context, operation, phase, shapedBy, CommanderTraits.StanceOf(_state, shapedBy), out int slots, out double need) is RegionJob shape))
                return jobs;
            string prefix = Admiralty.HandedPrefix(operation, phase);
            List<CommandNode> tasked = tree.Nodes.Where(n => n.Job?.StartsWith(prefix + ":") == true).ToList();
            OpenSlots(slots, slot => $"{prefix}:{slot}", tasked, (slot, key) => jobs.Add(shape.Slot(key, OperationScore - 0.01 * slot)),
                g => shape.Hold ? HandedHoldWorth(g, phase) : shape.Enemy != null ? Strength(g) : 1, need);
            return jobs;
        }

        // ((1.0.5, C1) Each phase handed down, before the sectors' own rounds: its open slot to the nearest group of the commander's (any of its
        // sectors) that is free, or on a patrol, a lane's cover, a hunt or an intercept, and fits it as a sector's pick asks (Fits: its kind, package A's safety rules
        // and the even odds; CanReach; CapitalWay). Never one on any other work: a base's guard (package B's defence), a converge, a chase or a cover after a
        // break-off under way (in action), nor one refuelling, rearming or repairing. None taken: the reason, for Admiralty's line after HandedShortHours
        // (Operation.HandedKeptClear). The round is marked as having worked it, for his answer (Admiralty.HandedRound).)
        private void CommandHanded(SideView view, SideAiState ai, AiContext context, CommandTree tree)
        {
            foreach (AdmiraltyOperation operation in _state.Operations.Where(o => o.HandedTo != 0 && o.Status == OrderStatus.Active).OrderBy(o => o.Id).ToList())
            {
                List<CommandNode> sectors = HandedSectors(tree, operation);
                if (sectors.Count == 0)
                    continue;
                operation.HandedRoundSeen = true;
                // (A plain no coming (decided at the hand-down): nothing sent for it.)
                if (Admiralty.Refusing(operation) || !(HandedWork(operation) is AdmiraltyOrder phase))
                    continue;
                SideView seen = ViewFor(view, tree.Node(operation.HandedTo));
                string prefix = Admiralty.HandedPrefix(operation, phase) + ":";
                var groups = sectors.SelectMany(r => Run(tree, r).Select(x => (Region: r, x.Node, x.Group)))
                    .Where(c => TakesHanded(c.Group, phase) && c.Node.Job?.StartsWith(prefix) != true).ToList();
                List<RegionJob> slots = HandedJobs(seen, context, tree, operation, phase);
                // ((C1) No job can be shaped and nobody is on it: the reason where the shape knows one (HandedShape: a convoy to escort
                // not at sea yet); else none, as before.)
                if (slots.Count == 0 && !tree.Nodes.Any(n => n.Job?.StartsWith(prefix) == true))
                    operation.HandedKeptClear = phase.Kind == OrderKind.CoverConvoy && _state.TaskForces.FirstOrDefault(t => t.Id == phase.TargetId) is TaskForce convoy
                                                && convoy.Convoy != null && !convoy.AtSea ? "the convoy is not at sea yet" : operation.HandedKeptClear;
                foreach (RegionJob job in slots)
                {
                    if (tree.Nodes.Any(n => n.Job == job.Key))
                        continue;
                    double Nm((CommandNode Region, CommandNode Node, TaskForce Group) c) => GeoPoint.DistanceNm(c.Group.Position, job.Point);
                    var pick = groups.Where(c => c.Node.Job?.StartsWith(prefix) != true && HandedMayTake(context, ai, tree, c.Region, c.Node, c.Group, seen)
                                                 && (CausticFor(tree, c.Region, job) is not CommandNode caustic || caustic == c.Node))
                        .OrderBy(Nm).ThenBy(c => c.Group.Id)
                        .FirstOrDefault(c => Fits(seen, c.Node, c.Group, job) && CanReach(seen, c.Group, job.Point) && CapitalWay(seen, c.Node, c.Group, job));
                    if (pick.Group == null)
                    {
                        operation.HandedKeptClear = HandedWhy(seen, context, ai, tree, groups.Where(c => c.Node.Job?.StartsWith(prefix) != true).OrderBy(Nm).ThenBy(c => c.Group.Id).ToList(), job);
                        break;
                    }
                    if (Give(seen, context, tree, pick.Region, pick.Node, pick.Group, job, out _))
                        operation.HandedKeptClear = null;
                }
            }
        }

        // ((1.0.5, C1) A group a handed phase may take: free (Available), or on its own sector's patrol, lane cover, hunt or intercept (or a handed phase just over), with
        // no task of its commander's under way and ready (at sea needing no port, in port ready to sail).)
        // ((Package B's defence by B's own reading) Never a group of a sector holding a base an enemy landing makes for
        // (AlliedLandingDefence.LandingsOnUs), nor one on the intercept of such a landing: DefendedBase.)
        private bool HandedMayTake(AiContext context, SideAiState ai, CommandTree tree, CommandNode region, CommandNode node, TaskForce group, SideView view)
        {
            if (DefendedBase(view, region, node) != null)
                return false;
            if (Available(context, ai, node, group, view))
                return true;
            string job = node.Job;
            if (job == null || node.TaskedBy != region.Id || node.NeedsOrders || ai.TaskOf(group.Id) != null || !Ready(context, node, group))
                return false;
            return job.StartsWith(PatrolJob, StringComparison.Ordinal) || job.StartsWith("cover:", StringComparison.Ordinal) || job.StartsWith(InterceptJob, StringComparison.Ordinal)
                   || job.StartsWith(LaneHuntJob, StringComparison.Ordinal) || job.StartsWith(Admiralty.HandedJob, StringComparison.Ordinal) && OperationPhaseOver(tree, job);
        }

        // ((1.0.5: gives nothing away) Whether the odds against `group` for `job` stand on what his side holds: the same count EvenFor
        // makes (the job's enemy, JoinsAt, the rest), with only the enemy groups his side holds a contact on (HeldBySide); what his side has seen of the enemy's bases
        // counts as before. A job's own enemy he does not hold: never.)
        private bool OddsHeld(SideView view, CommandNode node, TaskForce group, RegionJob job)
        {
            if (job.Enemy != null && !HeldBySide(view, job.Enemy))
                return false;
            var held = new SideView
            {
                SideId = view.SideId, Now = view.Now, FogOfWar = view.FogOfWar, Own = view.Own, InPort = view.InPort, Squadrons = view.Squadrons, Bases = view.Bases,
                Seen = view.Seen, EnemiesInPort = view.EnemiesInPort, Enemies = view.Enemies.Where(e => HeldBySide(view, e)).ToList(),
            };
            return !EvenFor(held, node, group, job);
        }

        // ((1.0.5, C1) The base of his side an enemy landing makes for that keeps this group: the landing it intercepts, else one inside its sector; null: none.)
        private BaseDefinition DefendedBase(SideView view, CommandNode region, CommandNode node)
        {
            Dictionary<int, BaseDefinition> landings = LandingsOnUs(view);
            if (landings.Count == 0)
                return null;
            if (node.Job?.StartsWith(InterceptJob, StringComparison.Ordinal) == true && int.TryParse(node.Job.Substring(InterceptJob.Length), out int id)
                && landings.TryGetValue(id, out BaseDefinition aimed))
                return aimed;
            return landings.Values.Where(b => InRegion(region, At(b))).OrderBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }

        private static bool Ready(AiContext context, CommandNode node, TaskForce group) =>
            group.AtSea ? CommanderTraits.NeedsPort(context, node, group) == null : AiTask.ReadyToSail(context, group);

        // ((1.0.5, C1: when it is the odds that hold a group back, the line says so) Why none of `groups` (the nearest first) took a handed phase's
        // job, for Admiralty's line: each one's reason (kept clear of a danger, AlliedCapital.HandedRefusal; the odds; out of reach; in action; defending a base;
        // refitting; on other work); one shared by them all said of them all, else the nearest one's. Null with none of the kind. Names only his side's groups and bases.)
        private string HandedWhy(SideView view, AiContext context, SideAiState ai, CommandTree tree, List<(CommandNode Region, CommandNode Node, TaskForce Group)> groups, RegionJob job)
        {
            var reasons = new List<(string Kind, string Text)>();
            foreach (var c in groups)
            {
                string name = c.Group.Name;
                // ((C1) "is defending" only for the group that holds the base's guard or the landing's intercept; any other group of
                // the sector is kept back for it.)
                if (DefendedBase(view, c.Region, c.Node) is BaseDefinition defended)
                    reasons.Add(("defending", c.Node.Job?.StartsWith(InterceptJob, StringComparison.Ordinal) == true && int.TryParse(c.Node.Job.Substring(InterceptJob.Length), out int on)
                                                  && LandingsOnUs(view).TryGetValue(on, out BaseDefinition aimed) && aimed.id == defended.id
                                              || c.Node.Work?.Kind == MissionKind.GuardBase && c.Node.Work.BaseId == defended.id
                        ? $"{name} is defending {defended.name}" : $"{name} is kept back for the defence of {defended.name}"));
                else if (HandedMayTake(context, ai, tree, c.Region, c.Node, c.Group, view))
                {
                    if (HandedRefusal(view, c.Node, c.Group, job) is string kept)
                        reasons.Add(("clear", kept));
                    // ((1.0.5: gives nothing away) The odds said only when what his side holds already makes them: OddsHeld.)
                    else if (FitsKind(view, c.Node, c.Group, job) && !EvenFor(view, c.Node, c.Group, job))
                        reasons.Add(OddsHeld(view, c.Node, c.Group, job) ? ("odds", $"the odds there are against {name}") : ("held back", $"{name} is held back"));
                    else if (!CanReach(view, c.Group, job.Point))
                        reasons.Add(("reach", $"{name} cannot reach it"));
                }
                else if (ai.TaskOf(c.Group.Id) is CommandChaseTask or InterceptTask)
                    reasons.Add(("action", $"{name} is in action"));
                else if (c.Node.Work?.Kind == MissionKind.GuardBase && _state.Base(c.Node.Work.BaseId) is BaseDefinition guarded)
                    reasons.Add(("defending", $"{name} is defending {guarded.name}"));
                else if (!Ready(context, c.Node, c.Group))
                    reasons.Add(("refitting", c.Group.AtSea ? $"{name} is going in to refit" : $"{name} is refitting in {_state.Base(c.Group.PortId)?.name}"));
                else
                    reasons.Add(("busy", $"{name} is on other work"));
            }
            if (reasons.Count == 0)
                return null;
            if (reasons.Count > 1 && reasons.All(r => r.Kind == reasons[0].Kind))
                switch (reasons[0].Kind)
                {
                    case "odds":
                        return "the odds there are against every group of his that could take it";
                    case "held back":
                        return "every group of his that could take it is held back";
                    case "defending":
                        return "every group of his that could take it is kept back for the defence of a base";
                    case "refitting":
                        return "every group of his that could take it is refitting";
                    case "action":
                        return "every group of his that could take it is in action";
                }
            return reasons[0].Text;
        }

        // ((Rework G9-5: the picker counts the whole fleet, the engine one sector) The sector that does it: Admiralty.HandedRegion; with no group there the phase can
        // use (a boat for a tap, any ship at all for a fleet action in empty water), the holder's nearest sector that has one.)
        // ((Rework G9-5) So a sector whose groups all have other work doesn't get the phase while another could sail: first the sector with a group already on this
        // phase; then the one that can go now; only if no sector has, the fit test alone. The phase's own sector can't come before the one already on it: its group
        // freed later would hold the same slot and double the hold.)
        private CommandNode HandedWorker(CommandTree tree, AiContext context, AdmiraltyOperation operation, AdmiraltyOrder phase)
        {
            CommandNode region = Admiralty.HandedRegion(_state, tree, operation, phase);
            if (region == null || region.Id == operation.HandedTo)
                return region;
            string prefix = Admiralty.HandedPrefix(operation, phase);
            if (tree.SectorsOf(tree.Node(operation.HandedTo)).Where(tree.Automatic).FirstOrDefault(r => tree.Children(r).Any(n => n.TaskedBy == r.Id && n.Job?.StartsWith(prefix) == true)) is CommandNode on)
                return on;
            if (CanWorkHanded(tree, context, phase, region))
                return region;
            SectorMap map = _state.Sectors;
            List<CommandNode> others = tree.SectorsOf(tree.Node(operation.HandedTo)).Where(tree.Automatic).Where(r => r != region && map.Index(r.SectorId) >= 0)
                .OrderBy(r => GeoPoint.DistanceNm(map.Labels[map.Index(r.SectorId)], phase.Area)).ThenBy(r => r.Id).ToList();
            return others.FirstOrDefault(r => CanWorkHanded(tree, context, phase, r))
                   ?? (Run(tree, region).Any(x => TakesHanded(x.Group, phase)) ? region : others.FirstOrDefault(r => Run(tree, r).Any(x => TakesHanded(x.Group, phase))) ?? region);
        }

        // A group of this sector the phase can use that can go now: free, or on a patrol the sector may take it from (CommandRegion).
        private bool CanWorkHanded(CommandTree tree, AiContext context, AdmiraltyOrder phase, CommandNode region)
        {
            return Run(tree, region).Any(x => TakesHanded(x.Group, phase)
                                              && (Available(context, context.Ai, x.Node, x.Group)
                                                  // (Or just done with the phase before: freed this same round, CommandRegion, for the next.)
                                                  || x.Node.TaskedBy == region.Id && context.Ai.TaskOf(x.Group.Id) == null
                                                     && (x.Node.Job?.StartsWith("patrol:") == true || x.Node.Job?.StartsWith(Admiralty.HandedJob) == true && OperationPhaseOver(tree, x.Node.Job))));
        }

        // A group that could be given this phase at all, what Fits asks before the odds.
        private bool TakesHanded(TaskForce group, AdmiraltyOrder phase) =>
            !Landing(group) && FitsHanded(group, phase) && (!Admiralty.HoldsArea(phase) || phase.Kind == OrderKind.CableTap || !Submarines(group) && Combatant(group));

        // The ships of a group that count for holding a phase handed down: a route to clear wants anti-submarine ships.
        private int HandedHoldWorth(TaskForce group, AdmiraltyOrder phase) => phase.Kind != OrderKind.ClearRoute ? Warships(group)
            : group.Ships.Count(s => Admiralty.Asw(_catalog, s) && Admiralty.HoldingWarship(_state.Definition, _catalog, s));

        // What a phase handed down asks of a sector: each with a real order to its group, through Missions, so that Retake takes it up again. Null: nothing can be given now
        // (a convoy not at sea, no water to hold): the holder's line says nobody is on it, Admiralty.HandedRound tells him.
        private RegionJob HandedShape(SideView view, AiContext context, AdmiraltyOperation operation, AdmiraltyOrder phase, CommandNode region, Stance stance, out int slots, out double need)
        {
            slots = 1;
            need = 1;
            string name = $"Operation {operation.Name}";
            var job = new RegionJob { HandedPhase = phase };
            if (phase.Kind == OrderKind.CoverConvoy)
            {
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == phase.TargetId) is TaskForce convoy) || convoy.Convoy == null || !convoy.AtSea)
                    return null;
                job.Kind = MissionKind.Escort;
                job.Point = convoy.Position;
                job.ConvoyId = convoy.Id;
                job.What = $"escort {convoy.Name.Split(':')[0]} for {name}";
                return job;
            }
            if (!_orders.Nav.TrySnapToSea(phase.Area, out GeoPoint sea))
                return null;
            job.Kind = MissionKind.Patrol;
            job.Point = sea;
            // (A patrol orbits at its box x sqrt(2): a hold's stays inside its ring, the beach's 20 nm among them.)
            job.AreaNm = Admiralty.HoldsArea(phase) ? Math.Min(Missions.Sizes.Min(), phase.AreaNm * 0.6) : Missions.Sizes.Min();
            if (phase.Kind == OrderKind.CableTap)
            {
                job.What = $"lay the tap for {name}";
                return job;
            }
            if (phase.Kind == OrderKind.LandStrike)
            {
                job.What = $"close to strike {phase.SiteName ?? _state.Base(phase.BaseId)?.name} for {name}";
                return job;
            }
            if (Admiralty.HoldsArea(phase))
            {
                slots = GuardsPerBase;
                need = Admiralty.HoldWarships;
                job.Hold = true;
                job.What = $"hold the area for {name}";
                if (phase.Kind == OrderKind.DefendBase && _state.Base(phase.BaseId) is BaseDefinition held && context.Missions?.GuardPoint(held) is GeoPoint off)
                {
                    job.Kind = MissionKind.GuardBase;
                    job.Base = held;
                    job.Point = off;
                    job.What = $"hold {held.name} for {name}";
                }
                return job;
            }
            if (phase.Kind == OrderKind.Interdict && phase.OnLanes)
            {
                job.Point = LanePoint(phase, region, sea);
                job.What = $"raid his shipping for {name}";
                return job;
            }
            // (A fleet to bring to battle, a landing to hunt: where he is seen, else where he is believed. Any other kind an operation may come to have: its area patrolled.)
            KnownEnemy enemy = phase.TargetId != 0 ? view.Enemies.FirstOrDefault(e => e.MoverId == phase.TargetId && Fresh(view, e)) : null;
            bool battle = phase.Kind == OrderKind.FleetAction || phase.Kind == OrderKind.DefendBase;
            slots = battle ? FleetActionGroups : 1;
            need = enemy != null ? Strength(enemy) * CommandRules.Odds(stance) : double.MaxValue;
            job.Enemy = enemy;
            if (enemy != null)
            {
                job.Kind = MissionKind.Hunt;
                job.Point = enemy.Position;
                job.AreaNm = InterceptBoxNm;
            }
            else
            {
                job.AreaNm = phase.Kind == OrderKind.FleetAction ? Missions.Sizes.Max() : Missions.Sizes[2];
                if (phase.ThreatNm > 0 && _orders.Nav.TrySnapToSea(phase.ThreatArea, out GeoPoint threat))
                    job.Point = threat;
            }
            job.What = phase.Kind == OrderKind.FleetAction ? $"find the enemy's main force for {name}" : phase.Kind == OrderKind.DefendBase ? $"hunt the landing force for {name}" : $"raid his shipping for {name}";
            return job;
        }

        // The point of the enemy's lanes into the phase's port nearest this sector: what counts for a raid is an attack on those lanes (Admiralty.OnLaneAttack), not the sea off the port.
        private GeoPoint LanePoint(AdmiraltyOrder phase, CommandNode region, GeoPoint sea)
        {
            if (_seaLanes == null)
                return sea;
            GeoPoint from = PatrolPoint(region) ?? sea;
            LaneSegment best = null;
            double nearest = double.MaxValue;
            foreach (SupplyLane lane in _seaLanes.Network.Lanes)
            {
                if (lane.SideId == phase.SideId || lane.ToId != phase.BaseId)
                    continue;
                foreach (LaneSegment segment in lane.Segments)
                {
                    double nm = segment.DistanceNm(from);
                    if (nm < nearest)
                    {
                        nearest = nm;
                        best = segment;
                    }
                }
            }
            return best?.NearestPoint(from) ?? sea;
        }

        // The group a phase handed down asks for (a landing group takes none of these: Fits).
        private bool FitsHanded(TaskForce group, AdmiraltyOrder phase)
        {
            bool boats = Submarines(group);
            switch (phase.Kind)
            {
                case OrderKind.CableTap:
                    return group.Ships.Any(s => Admiralty.TapBoat(_catalog, s));
                case OrderKind.ClearRoute:
                    return group.Ships.Any(s => Admiralty.Asw(_catalog, s) && Admiralty.HoldingWarship(_state.Definition, _catalog, s));
                case OrderKind.CoverConvoy:
                    return !boats && Combatant(group);
                case OrderKind.Interdict:
                    return boats || Combatant(group);
                case OrderKind.LandStrike:
                    return _strikes != null && _strikes.LandAttackLoad(group).Count > 0;
                default:
                    // ((1.0.1 oilers) Any other phase: warships' or submarines', never replenishment ships alone.)
                    return boats || Combatant(group);
            }
        }

        // A job's operation or phase no longer running: its group free at once (a slot closing while it runs too, (1.0.5, A2)).
        private bool OperationPhaseOver(CommandTree tree, string job) =>
            job.StartsWith("op:") ? !tree.Held.Any(h => h.Phase?.Status == OrderStatus.Active && job.StartsWith($"op:{h.Operation.Id}:{h.Phase.Phase}:"))
                : job.StartsWith(Admiralty.HandedJob) ? !Admiralty.HandedRuns(_state, job)
                // ((Rework G9-6) Sent to follow him, and that is over: it was in a chase when it ended, Admiralty.GroupHelpWatch.)
                : job.StartsWith(Admiralty.HelpJob) && (tree.Help == null || job != $"{Admiralty.HelpJob}{tree.Help.ForId}");

        // The warships of a group that count for holding an area (Admiralty.HoldingWarship).
        private int Warships(TaskForce group) => group.Ships.Count(s => Admiralty.HoldingWarship(_state.Definition, _catalog, s));

        // A group covering this landing that this sector didn't give it to: at it (its mission) or to take it up again (its commander's work, on
        // a chase meanwhile).
        private bool CoveredByAnother(TaskForce landing, CommandNode region)
        {
            CommandTree tree = _state.Command;
            foreach (TaskForce t in _state.TaskForces)
            {
                CommandNode node = tree.NodeOf(t.Id);
                if (node?.TaskedBy != region.Id && (t.Mission?.Kind == MissionKind.CoverLanding && t.Mission.TargetId == landing.Id
                                                    || node?.Work?.Kind == MissionKind.CoverLanding && node.Work.TargetId == landing.Id))
                    return true;
            }
            return false;
        }

        // ((Rework G9) A threatened base's guard jobs: the first always; each further one only once the one before it is filled and
        // those on it are still short of the threat at the sector's odds. So the guards come one a round, and go ((1.0.5, A2) at once; 12 h on before) when the
        // threat no longer needs them. Slot 0's key is the plain one, what an order given before this rule reads. Later slots score a little
        // less: each base's first guard before any base's second.)
        // ((1.0.5, B2) `againstLanding`: an enemy landing makes for it (its guards first, their words "defend <base> against the landing", the
        // landing named only while his side holds it, `heldLanding`: else "defend <base>").)
        private void AddGuards(List<RegionJob> jobs, CommandNode region, BaseDefinition b, GeoPoint sea, double threat, Stance stance, List<KnownEnemy> threats = null,
                               bool againstLanding = false, bool heldLanding = false)
        {
            // ((1.0.5, B6 step 0) A strong group's guard against a landing is no slot of the sector's: StrongGuard.)
            List<CommandNode> tasked = _state.Command.Children(region).Where(n => n.TaskedBy == region.Id && n.Job?.StartsWith($"guard:{b.id}") == true && !StrongGuard(n.Job)).ToList();
            string what = !againstLanding ? $"guard {b.name}" : heldLanding ? $"defend {b.name} against the landing" : $"defend {b.name}";
            OpenSlots(GuardsPerBase, slot => slot == 0 ? $"guard:{b.id}" : $"guard:{b.id}:{slot}", tasked,
                (slot, key) => jobs.Add(new RegionJob
                {
                    Key = key, Score = GuardScore - 0.1 * slot, Kind = MissionKind.GuardBase, Point = sea, Base = b, What = what, Threat = threat, Threats = threats,
                    AgainstLanding = againstLanding,
                }),
                Strength, threat * CommandRules.Odds(stance));
        }

        // ((Rework G9: the AI theatre puts task forces with no sector into the nearest one) In Career below the theatre
        // post, its commander's one standing job: a task force left under the Theatre (delivered to a sector with its Reinforce tick off) goes to
        // the sector it is in, or the nearest outside the player's post when that one is his.)
        private void PlaceTheatresGroups(CommandTree tree)
        {
            if (!tree.HasPost || tree.Inside(tree.Root))
                return;
            foreach (CommandNode node in tree.Children(tree.Root).Where(n => n.Level == CommandLevel.TaskForce && !tree.Inside(n)).ToList())
            {
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group) || group.Convoy != null || group.Ships.Count == 0)
                    continue;
                CommandNode home = tree.HomeSector(_state, group);
                if (home == null || tree.Inside(home))
                    home = NearestOutside(tree, group);
                if (home != null)
                    tree.AssignToSector(_state, group.Id, home.SectorId);
            }
        }

        private CommandNode NearestOutside(CommandTree tree, TaskForce group)
        {
            SectorMap map = _state.Sectors;
            return tree.Nodes.Where(n => n.Level == CommandLevel.Sector && !tree.Inside(n) && map.Index(n.SectorId) >= 0)
                .OrderBy(n => GeoPoint.DistanceNm(group.Position, map.Labels[map.Index(n.SectorId)])).ThenBy(n => n.Id).FirstOrDefault();
        }

        // A job given: its mission as the MISSION panel's (Missions: at sea at once, in port its work to take up once out, AI/PlayerCommand);
        // false when it can't be.
        private bool Give(SideView view, AiContext context, CommandTree tree, CommandNode region, CommandNode node, TaskForce group, RegionJob job, out string said)
        {
            // ((1.0.5, A4) A capital group's patrol drawn back to a clear point, its order saying why: AI/AlliedCapital.JobFor.)
            var (place, what, drawn) = JobFor(view, node, group, job, keep: false);
            said = what;
            GroupMission work = job.Kind switch
            {
                MissionKind.GuardBase => new GroupMission { Kind = MissionKind.GuardBase, BaseId = job.Base.id, Point = job.Point, AreaNm = Missions.Sizes.Min() },
                MissionKind.CoverLane => new GroupMission { Kind = MissionKind.CoverLane, SegmentId = job.Segment.Id, Point = job.Point },
                MissionKind.CoverLanding => new GroupMission { Kind = MissionKind.CoverLanding, TargetId = job.Landing.Id, Point = job.Point },
                MissionKind.Escort => new GroupMission { Kind = MissionKind.Escort, TargetId = job.ConvoyId, Point = job.Point },
                _ => new GroupMission
                {
                    Kind = job.Kind, Point = place, AreaNm = job.AreaNm > 0 ? job.AreaNm : job.Enemy != null ? InterceptBoxNm : Missions.Sizes.Max(),
                },
            };
            // ((1.0.5, A1: the group sails directly at the enemy and says it is acting on an intelligence report of a
            // contact in that area) A hunt of an enemy his side does not hold: its group's commander says so, as a chase's line is said (Did:
            // outside his post in Career too). (Said ONCE per group and enemy.) In place of the sector's order line
            // (Hand, quiet; its Doing still says the order), and only the first time for this group and enemy (FirstReport: its chase of the same
            // enemy says nothing more).)
            // ((1.0.5, A2, rule 5: a patrol given says today's sector order line once, with its reason) A patrol given at sea: the
            // sector's order line its one line, not Missions' beside it.)
            if (!Hand(context, tree, region, node, group, work, job.Key, what, quiet: job.Reported, orderLineOnly: job.Key.StartsWith(PatrolJob, StringComparison.Ordinal)))
                return false;
            // ((1.0.5, A4: one readable reason, once per group and cause) Drawn back: its own line, as the round's patrols are said together.)
            if (drawn != null && FirstCaution(view, node, drawn))
                _state.Tell(group.SideId, $"{group.Name} ({Commanders.TitleOr(_state, node)}): {Caution(view, drawn)}; its patrol drawn back from its station.", MessageKind.Fleet,
                    MessageLevel.Routine, group.Position, group.Id).Sent(group.Name);
            // ((1.0.5, B3) A hunt on a raided lane stretch: the sector's order line in its words (AlliedLanes), inside his post (Hand's, as any order)
            // and outside it when the lane runs to a base of his post (FeedsHisPost). On a raider his side does not hold, said in place of the
            // intelligence report (its one report: FirstReport) where it is said at all; elsewhere the report as before.)
            bool stretchSaid = job.Stretch != null && (tree.Inside(node) || FeedsHisPost(tree, job.Stretch));
            if (stretchSaid && (job.Reported || !tree.Inside(node)))
            {
                if (job.Enemy != null)
                    FirstReport(node, job.Enemy.MoverId);
                _state.Tell(group.SideId, $"{region.Commander} ({Who(region)}): {group.Name} to {what}.", MessageKind.Fleet, MessageLevel.Routine,
                    job.Reported ? (GeoPoint?)null : job.Point, group.Id);
            }
            else if (job.Reported && !stretchSaid && FirstReport(node, job.Enemy.MoverId))
                _state.Tell(group.SideId, $"{group.Name} ({Commanders.TitleOr(_state, node)}): {IntelReport(_state, job.Enemy.Position)}.", MessageKind.Fleet,
                    MessageLevel.Routine, group.Position, group.Id).Sent(group.Name);
            return true;
        }

        public const string InvestigateJob = "investigate a reported contact";

        // ((Rework G9) A landing group handed its landing: the same as a sector's job, the operation's own, from CommandLandings.)
        // ((1.0.5, A2) `orderLineOnly`, a patrol: neither Missions' line nor the sector's order line here (CommandRegion says the round's).)
        private bool Hand(AiContext context, CommandTree tree, CommandNode region, CommandNode node, TaskForce group, GroupMission work, string key, string what, bool quiet = false,
                          bool orderLineOnly = false)
        {
            // ((1.0.1 package 5) Its cover after a break-off dropped for the job (Available).)
            if (context?.Ai?.TaskOf(group.Id) is CommandMoveTask { Cover: true } cover)
            {
                context.Ai.Tasks.Remove(cover);
                group.Route.Clear();
            }
            // ((1.0.5, A1) Its job's key before the order is given, so that the order's own line (Missions) already
            // reads it (Commander.HuntsReported: no place for a reported contact); its old one back if the order can't be given.)
            string was = node.Job;
            node.Job = key;
            if (group.AtSea)
            {
                // (A hunt on a reported contact given without Missions' line: its report is its one line.)
                if ((quiet || orderLineOnly ? RetakeQuietly(context, group, work) : Retake(context, group, work)) != null)
                {
                    node.Job = was;
                    return false;
                }
                work = CommandRules.Copy(group.Mission) ?? work;
            }
            else
            {
                // (Its patrol's mission put away when retasked in port: none there.)
                group.Mission = null;
            }
            node.Work = work;
            // ((Audit H05) New work: no hold-off from a sortie refused before (CommandNode.SortieFailedAt).)
            node.SortieFailedAt = default;
            node.FreeHand = false;
            node.HandedOverAt = null;
            node.HomePortId = null;
            node.AwaitsSuperior = false;
            node.NeedsOrders = false;
            node.TaskedBy = region.Id;
            node.Job = key;
            node.TaskedAt = _state.Now;
            // ((Rework F4) Its commander named: "Sea of Japan (RADM ...): DESRON 15 to ...".)
            string who = Who(region);
            node.Doing = $"ordered by {region.Commander} ({who}) to {what}";
            // ((Rework G9) In Career, a group outside the player's post answers to its own superior, not to him.)
            // ((1.0.5, A1) Not a hunt of a reported contact: its group's report says it, Give.)
            // ((1.0.5, A2) Nor a patrol: the round's patrols are said together, CommandRegion.)
            if (tree.Inside(node) && !quiet && !orderLineOnly)
                _state.Tell(group.SideId, $"{region.Commander} ({who}): {group.Name} to {what}.", MessageKind.Fleet, MessageLevel.Routine, group.Position, group.Id);
            return true;
        }

        // A sector commander as his order lines name him: "RADM Joseph Corrigan", else "commander".
        private string Who(CommandNode region) => Commanders.PersonOf(_state, region) is CommanderPerson person ? Commanders.Title(_state, person) : "commander";

        // ((Rework G9: AI commanders launch landings, Career only) A held operation's landing phase given to a free landing group: the fleet's, or for the
        // theatre's war plan any fleet's (Admiralty.LandingFor); sailing from port by the usual sortie, covered at sea by Cover a landing. One whose group is gone or has
        // dropped the landing (sunk, or come home) gets another.)
        private void CommandLandings(SideView view, SideAiState ai, AiContext context, CommandTree tree)
        {
            if (context.Missions == null || _invasions == null)
                return;
            if (Career.On(_state))
                foreach (HeldOperation held in tree.Held)
                {
                    AdmiraltyOrder phase = held.Phase;
                    if (phase?.Kind != OrderKind.CapturePort || phase.Status != OrderStatus.Active || phase.PlayerOrderId != 0 || !(_state.Base(phase.BaseId) is BaseDefinition target))
                        continue;
                    SendLanding(ai, context, tree, phase, new GroupMission { Kind = MissionKind.Invade, BaseId = target.id, Point = At(target) }, $"op:{held.Operation.Id}:{phase.Phase}:0",
                        $"land at {target.name} for Operation {held.Operation.Name}", usable => Admiralty.LandingFor(_state, _invasions, tree, held.HolderId, target, usable, held.Inherited),
                        handed: false, inherited: held.Inherited);
                }
            // ((Rework G9-5: a handed take-a-port is how an AI landing happens: the player's order, not theirs) Theatre Commander too, a port or a beach.)
            foreach (AdmiraltyOperation operation in _state.Operations)
            {
                if (operation.HandedTo == 0 || operation.Status != OrderStatus.Active || Admiralty.Refusing(operation) || !(Admiralty.PhaseUnderWay(_state, operation) is AdmiraltyOrder phase))
                    continue;
                GroupMission work = phase.Kind == OrderKind.CapturePort && _state.Base(phase.BaseId) is BaseDefinition port ? new GroupMission { Kind = MissionKind.Invade, BaseId = port.id, Point = At(port) }
                    : phase.Kind == OrderKind.LandBeach ? new GroupMission { Kind = MissionKind.LandBeach, CellId = phase.CellId, Point = phase.Area } : null;
                if (work == null)
                    continue;
                SendLanding(ai, context, tree, phase, work, $"{Admiralty.HandedPrefix(operation, phase)}:0", $"land for Operation {operation.Name}",
                    usable => Admiralty.HandedLanding(_state, _invasions, tree, operation, phase, usable), handed: true);
                // ((C1) None sent: why, for "No group can go yet" and the line after HandedShortHours: the nearest landing group of his
                // that could carry it, refitting or going in; else none free. (C2: a ready one not sent is not "on other work":
                // the general line then.)
                if (phase.LandingGroupId == 0)
                    operation.HandedKeptClear = Admiralty.HandedLanding(_state, _invasions, tree, operation, phase, null) is TaskForce near && tree.NodeOf(near.Id) is CommandNode nearNode
                        && !Ready(context, nearNode, near)
                        ? near.AtSea ? $"{near.Name} is going in to refit" : $"{near.Name} is refitting in {_state.Base(near.PortId)?.name}"
                        : "no landing group of his is free";
                else
                    operation.HandedKeptClear = null;
            }
        }

        // A landing phase given to a free landing group, or left with the one that has it.
        // ((Rework P9, D2) `inherited`: a held operation's he inherited at a promotion: its group carried on into his post keeps its promise.)
        private void SendLanding(SideAiState ai, AiContext context, CommandTree tree, AdmiraltyOrder phase, GroupMission work, string key, string what, Func<Func<TaskForce, bool>, TaskForce> find, bool handed,
                                 bool inherited = false)
        {
            bool OnIt(GroupMission m) => m?.Kind == MissionKind.Invade || m?.Kind == MissionKind.LandBeach;
            TaskForce sent = phase.LandingGroupId == 0 ? null : _state.TaskForces.FirstOrDefault(t => t.Id == phase.LandingGroupId);
            if (sent != null && (OnIt(sent.Mission) || OnIt(tree.NodeOf(sent.Id)?.Work)))
                return;
            // (The group promised, still fit, keeps its promise while it isn't ready yet: no other entry is to take it meanwhile.)
            bool promised = sent != null && _invasions.Battalions(sent) > 0 && tree.NodeOf(sent.Id) is CommandNode waiting && tree.Automatic(waiting) && (handed || Admiralty.Counts(tree, waiting, inherited));
            if (promised && !Available(context, ai, tree.NodeOf(sent.Id), sent))
                return;
            phase.LandingGroupId = 0;
            TaskForce group = promised ? sent : find(t => Available(context, ai, tree.NodeOf(t.Id), t));
            CommandNode node = group == null ? null : tree.NodeOf(group.Id);
            if (node == null || !(tree.SectorOf(node) is CommandNode sector))
                return;
            if (Hand(context, tree, sector, node, group, work, key, what))
                phase.LandingGroupId = group.Id;
        }

        // ((Rework G9-5) A land strike handed down: a group of its holder's with land-attack missiles in reach fires what it may (BaseStrikes.AiAllowance: an anti-ship missile's
        // half kept for ships), on the base or the land site the order names, one strike every FleetStrikeHours at most, the fleet's own among them. Its own patrol brings a
        // group into reach: HandedShape; a base's or carrier's aircraft fly it too: Strike.)
        private void CommandHandedStrikes(SideAiState ai, AiContext context, CommandTree tree)
        {
            if (_strikes == null || context.Missions == null)
                return;
            foreach (AdmiraltyOperation operation in _state.Operations)
            {
                if (operation.HandedTo == 0 || operation.Status != OrderStatus.Active || Admiralty.Refusing(operation) || !(Admiralty.PhaseUnderWay(_state, operation) is AdmiraltyOrder phase) || phase.Kind != OrderKind.LandStrike
                    || !(tree.Node(operation.HandedTo) is CommandNode holder) || (_state.Now - holder.LastStrike).TotalHours < FleetStrikeHours)
                    continue;
                BaseDefinition target = phase.IsSite ? null : _state.Base(phase.BaseId);
                if (!phase.IsSite && target == null)
                    continue;
                GeoPoint at = phase.IsSite ? phase.Area : At(target);
                var shooters = (holder.Level == CommandLevel.Sector ? new[] { holder } : tree.SectorsOf(holder).Where(tree.Automatic)).SelectMany(r => Run(tree, r))
                    .Where(x => x.Group.AtSea && !Landing(x.Group) && _strikes.LandAttackLoad(x.Group).Count > 0)
                    .Select(x => (x.Group, Allowed: _strikes.AiAllowance(x.Group, at))).Select(x => (x.Group, x.Allowed, Spare: x.Allowed.Values.Sum()))
                    .Where(x => x.Spare >= SeaStrikeLeast).OrderByDescending(x => x.Spare).ThenBy(x => x.Group.Id).ToList();
                foreach (var x in shooters)
                {
                    string refused = phase.IsSite ? _strikes.FireSite(x.Group, phase.Id, x.Spare, out _, x.Allowed) : context.Missions.StrikeBase(x.Group, target, x.Spare, x.Allowed);
                    if (refused != null)
                        continue;
                    if (target != null)
                        ai.StruckBases[target.id] = _state.Now;
                    holder.LastStrike = _state.Now;
                    operation.HandedStruckAt = _state.Now;
                    holder.Report.Add($"{x.Group.Name} fired {x.Spare} land-attack missiles at {phase.SiteName ?? target.name} for Operation {operation.Name}");
                    break;
                }
            }
        }

        // --- Its lanes' escorts ---------------------------------------------------------------------------------

        // (It sets its lanes' escort levels within a daily points cap (default 10, the player's setting per region); cost from the
        // player's points as N3 escorts already do.) A lane is its region's by the base it supplies (fixed: bases stay in their region; a lane
        // crosses several, one commander sets it; not settled, the conservative choice), those the player set himself left alone
        // (CommandTree.EscortsSetByPlayer). As the side AI's (CommanderLanes.Escorts) but within the region's cap of what its own lanes cost a
        // day: past the cap (the player lowered it), the dearest of its securest a step down; secure StandDownHours a step down; cut CutHours
        // (under 30 %) a step up within the cap and the points in hand; one change a lane each EscortEveryHours.
        private void Escorts(SideAiState ai, CommandTree tree, CommandNode region)
        {
            if (_attrition == null || _seaLanes == null)
                return;
            string side = _state.PlayerSideId;
            List<SupplyLane> lanes = _seaLanes.Network.LanesOf(side)
                // ((Rework G9) One he set himself stays his while he holds the base: moved to another post, its commander takes it back.)
                .Where(l => !(tree.EscortsSetByPlayer.Contains(l.Key) && Career.CommandsBase(_state, l.ToId)) && _state.Base(l.ToId) is BaseDefinition to && InRegion(region, At(to)))
                .OrderBy(l => l.Key, StringComparer.Ordinal).ToList();
            if (lanes.Count == 0)
                return;
            var quality = new Dictionary<SupplyLane, double>();
            foreach (SupplyLane lane in lanes)
            {
                double q = _seaLanes.QualityOf(lane).Quality;
                quality[lane] = q;
                LaneWatchRecord record = WatchOf(ai, lane.Key);
                if (q < HuntBelow)
                {
                    if (record.CutSince == default)
                        record.CutSince = _state.Now;
                }
                else if (q >= CoverBelow)
                    record.CutSince = default;
                if (q >= Sim.Lanes.SecureAt)
                {
                    if (record.SecureSince == default)
                        record.SecureSince = _state.Now;
                }
                else
                    record.SecureSince = default;
            }
            int Cost() => lanes.Sum(l => LaneAttrition.CostOf(LaneAttrition.LevelOf(_state, l)));
            bool Due(LaneWatchRecord r) => (_state.Now - r.EscortChanged).TotalHours >= EscortEveryHours;
            void Step(SupplyLane lane, int by)
            {
                if (_attrition.SetEscortLevel(lane.Key, LaneAttrition.LevelOf(_state, lane) + by, _attrition.Free(lane)) == null)
                {
                    LaneWatchRecord record = WatchOf(ai, lane.Key);
                    record.EscortChanged = _state.Now;
                    if (by < 0)
                        record.SecureSince = _state.Now;
                }
            }
            if (Cost() > region.EscortCap)
            {
                SupplyLane dearest = lanes.Where(l => LaneAttrition.LevelOf(_state, l) != EscortLevel.None)
                    .OrderByDescending(l => quality[l]).ThenByDescending(l => LaneAttrition.LevelOf(_state, l)).ThenBy(l => l.Key, StringComparer.Ordinal).FirstOrDefault();
                if (dearest != null)
                    Step(dearest, -1);
                return;
            }
            foreach (SupplyLane lane in lanes.Where(l => LaneAttrition.LevelOf(_state, l) != EscortLevel.None))
            {
                LaneWatchRecord record = WatchOf(ai, lane.Key);
                if (record.SecureSince != default && (_state.Now - record.SecureSince).TotalHours >= StandDownHours && Due(record))
                    Step(lane, -1);
            }
            // ((Rework F4, traits.json "convoy_man": "raises a cut lane's escort twice as soon") A Convoy man's region after half CutHours.)
            double cutHours = CommanderTraits.Has(_state, region, "convoy_man") ? CutHours / 2 : CutHours;
            foreach (SupplyLane lane in lanes.Where(l => WatchOf(ai, l.Key).CutSince is DateTime since && since != default && (_state.Now - since).TotalHours >= cutHours)
                         .OrderBy(l => quality[l]).ThenBy(l => l.Key, StringComparer.Ordinal))
            {
                EscortLevel level = LaneAttrition.LevelOf(_state, lane);
                if (level == EscortLevel.Strong || !Due(WatchOf(ai, lane.Key)))
                    continue;
                int extra = LaneAttrition.CostOf(level + 1) - LaneAttrition.CostOf(level);
                if (Cost() + extra > region.EscortCap || !_attrition.Free(lane) && _state.PointsOf(side) < extra)
                    continue;
                Step(lane, 1);
            }
        }

        // --- The fleet commander -------------------------------------------------------------------------------

        private void CommandFleet(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode fleet)
        {
            // ((Rework M1a) In Career, a fleet outside the player's post leaves his sector alone (its stance, its task forces, its
            // strikes): his, inside his command.)
            List<CommandNode> regions = tree.SectorsOf(fleet).Where(r => tree.Inside(r) == tree.Inside(fleet)).OrderBy(r => r.Id).ToList();
            if (regions.Count == 0)
                return;
            List<KnownEnemy> fresh = view.Enemies.Where(e => (e.Kind == ContactKind.Surface || e.Kind == ContactKind.Submarine) && Fresh(view, e)).ToList();
            var threat = new Dictionary<CommandNode, double>();
            var own = new Dictionary<CommandNode, double>();
            foreach (CommandNode region in regions)
            {
                threat[region] = fresh.Where(e => InRegion(region, e.Position)).Sum(e => Strength(e));
                own[region] = Run(tree, region).Sum(x => Strength(x.Group));
            }
            SetStances(fleet, regions, threat, own, NearSectors(fresh));
            tree.PassSteeringDown();
            Reassign(view, ai, context, tree, fleet, regions, threat, own);
            WhereSheLies(view, ai, context, tree, fleet, regions);
            LandAttack(view, ai, context, tree, fleet, regions);
        }

        // ((1.0.5, A4: "waiting in <port>: no station in reach" could last, with no move that ends it) A kept-safe deck group
        // ready in a port of another of this fleet's sectors, none of her own sector's stations passing her whole pick from there (StationFor),
        // is given to the sector she lies in when one of its stations does; there she takes work as any of its groups. Not one moved within
        // ReassignHours. Why this and not a trip home: her own stations are what she cannot reach, and the fleet's reassignment is the one move
        // that already gives a group the work of the sector it is in (MoveTo), with the same pick asked of the sector she would join.
        private void WhereSheLies(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode fleet, List<CommandNode> regions)
        {
            foreach (CommandNode region in regions)
                foreach (var x in Run(tree, region).Where(x => !x.Group.AtSea && !x.Node.Detached && x.Node.Job == null && Available(context, ai, x.Node, x.Group)
                                                               && KeptSafe(x.Node, x.Group) && SurfaceShy(x.Group) && (_state.Now - x.Node.ReassignedAt).TotalHours >= ReassignHours).ToList())
                {
                    CommandNode lies = regions.FirstOrDefault(r => r != region && InRegion(r, x.Group.Position));
                    if (lies == null || StationFor(view, context, region, x.Node, x.Group) || !StationFor(view, context, lies, x.Node, x.Group)
                        || tree.AssignToSector(_state, x.Group.Id, lies.SectorId) != null)
                        continue;
                    fleet.Report.Add($"{x.Group.Name} from {region.Commander} to {lies.Commander} (her stations out of reach from {_state.Base(x.Group.PortId)?.name})");
                    fleet.Doing = $"moved {x.Group.Name} to {lies.Commander}";
                }
        }

        // (See the class.) Only while the player hasn't set the fleet's own stance (it passes down then), and for regions he hasn't set himself.
        private void SetStances(CommandNode fleet, List<CommandNode> regions, Dictionary<CommandNode, double> threat, Dictionary<CommandNode, double> own,
            HashSet<string> near)
        {
            if (CommandTree.Sets(fleet, CommandRules.StanceKey))
                return;
            foreach (CommandNode region in regions.Where(r => !r.Locked.Contains(CommandRules.StanceKey)))
            {
                double t = threat[region], o = own[region];
                // ((1.0.1, holdAttack: a sector with no known threat goes on Attack, with two guards) Quiet: no enemy group
                // known inside it or within QuietNm of it (no sector map: never quiet).)
                bool quiet = near != null && region.SectorId != null && !near.Contains(region.SectorId);
                Stance stance = quiet ? Stance.Attack
                    : t <= 0 ? Stance.Hold : o >= AttackShare * t ? Stance.Attack : o < CommandRules.HoldOdds * t ? Stance.Defend : Stance.Hold;
                if (!region.SetByCommander.Contains(CommandRules.StanceKey))
                    region.SetByCommander.Add(CommandRules.StanceKey);
                if (region.Steering.Stance == stance)
                {
                    region.QuietAttack = quiet && stance == Stance.Attack;
                    continue;
                }
                // ((F3-2a: stances flapping as contacts go stale) Within StanceHoldHours of its last change, only a decisive
                // one (the ratio past its line by StanceMargin; a threat gone stale never is).)
                // ((1.0.1, holdAttack: the first contact ends a quiet Attack at once) A quiet Attack with an enemy now known near: at once.)
                bool quietEnded = region.QuietAttack && region.Steering.Stance == Stance.Attack && !quiet;
                if ((_state.Now - region.StanceSetAt).TotalHours < StanceHoldHours && !Decisive(stance, t, o) && !quietEnded)
                    continue;
                region.Steering.Stance = stance;
                region.QuietAttack = quiet && stance == Stance.Attack;
                region.StanceSetAt = _state.Now;
                fleet.Report.Add($"{region.Commander} to {CommandRules.Describe(stance)}");
            }
        }

        public const double StanceHoldHours = 6, StanceMargin = 0.25;

        // ((1.0.1, holdAttack: quiet = no enemy known in or within 300 nm of the sector) The sectors an enemy group known lately is in
        // or within QuietNm of: its own, and those under rings of points round it (QuietRings of them out to QuietNm, every QuietStepDeg; a
        // sector is far wider than the gap between two points: every 5 degrees and 30 nm, at most 26 nm apart on the outer
        // ring). 721 raster reads a contact, a fleet round, nothing per frame. Null without a sector map.
        public const double QuietNm = 300, QuietStepDeg = 5;
        public const int QuietRings = 10;

        private HashSet<string> NearSectors(List<KnownEnemy> fresh)
        {
            SectorMap map = _state.Sectors;
            if (map == null)
                return null;
            var near = new HashSet<string>(StringComparer.Ordinal);
            foreach (KnownEnemy e in fresh)
            {
                if (map.SectorAt(e.Position) is string own)
                    near.Add(own);
                for (int ring = 1; ring <= QuietRings; ring++)
                    for (double bearing = 0; bearing < 360; bearing += QuietStepDeg)
                        if (map.SectorAt(GeoPoint.Offset(e.Position, bearing, QuietNm * ring / QuietRings)) is string s)
                            near.Add(s);
            }
            return near;
        }

        // A stance change clear of its lines by StanceMargin (no threat known: never; a contact gone stale is no reason to change at once).
        private static bool Decisive(Stance stance, double threat, double own) =>
            threat > 0 && stance switch
            {
                Stance.Attack => own >= AttackShare * (1 + StanceMargin) * threat,
                Stance.Defend => own < CommandRules.HoldOdds * (1 - StanceMargin) * threat,
                _ => own >= CommandRules.HoldOdds * (1 + StanceMargin) * threat && own < AttackShare * (1 - StanceMargin) * threat,
            };

        // (See the class.) The region short the most from a quiet one, as long as one is short and a group can be moved.
        // ((1.0.5, A2, rule 3: a fleet moves as many groups a plan as it needs, was one per 6 h) Move after move in the same
        // plan, each counted where it goes (`own`), until no region is short or none of its regions has a group it may give: before, one move
        // every FleetMoveHours (6 h). A group moved is not moved again for ReassignHours (6 h, was 12): no group flips between two sectors plan
        // after plan, and only a region with no threat known gives one up.)
        private void Reassign(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode fleet, List<CommandNode> regions,
            Dictionary<CommandNode, double> threat, Dictionary<CommandNode, double> own)
        {
            // (Bounded: each move takes a group that can't be moved again this plan.)
            while (ReassignOne(view, ai, context, tree, fleet, regions, threat, own))
            {
            }
        }

        // One move (true), else none possible (false).
        private bool ReassignOne(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode fleet, List<CommandNode> regions,
            Dictionary<CommandNode, double> threat, Dictionary<CommandNode, double> own)
        {
            // ((Rework G9) A sector holding a phase of this fleet's operation and short of the warships it wants counts as short, by PhaseShortNeed.)
            // ((Rework G9-5) One of the player's handed down to this fleet counts the same, in the sector doing it.)
            AdmiraltyOrder PhaseIn(CommandNode r) => tree.Held.Where(h => h.HolderId == fleet.Id).Select(h => h.Phase)
                .FirstOrDefault(p => p?.Status == OrderStatus.Active && p.PlayerOrderId == 0 && tree.Automatic(r) && Admiralty.HoldsArea(p) && InRegion(r, p.Area) && Run(tree, r).Sum(x => Warships(x.Group)) < Admiralty.HoldWarships)
                ?? _state.Operations.Where(o => o.HandedTo == fleet.Id && o.Status == OrderStatus.Active).Select(o => (Operation: o, Phase: Admiralty.PhaseUnderWay(_state, o)))
                    .Where(x => x.Phase != null && x.Phase.Kind != OrderKind.CableTap && Admiralty.HoldsArea(x.Phase) && HandedWorker(tree, context, x.Operation, x.Phase) == r && Run(tree, r).Sum(g => HandedHoldWorth(g.Group, x.Phase)) < Admiralty.HoldWarships)
                    .Select(x => x.Phase).FirstOrDefault();
            // ((1.0.5, A2) The short regions in turn, the shortest first: one whose groups that could go are all unfit for it (a phase's kind)
            // doesn't stop the next.)
            foreach (CommandNode short_ in regions.Select(r => (Region: r, Need: (threat[r] > 0 ? threat[r] * CommandRules.Odds(r.Steering.Stance) - own[r] : 0) + (PhaseIn(r) != null ? PhaseShortNeed : 0)))
                         .Where(x => x.Need > 0).OrderByDescending(x => x.Need).ThenBy(x => x.Region.Id).Select(x => x.Region).ToList())
                if (MoveTo(view, ai, context, tree, fleet, regions, threat, own, short_, PhaseIn(short_)))
                    return true;
            return false;
        }

        // A group moved to `short_` from a quiet region of the fleet, the nearest able one; false: none.
        private bool MoveTo(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode fleet, List<CommandNode> regions, Dictionary<CommandNode, double> threat,
            Dictionary<CommandNode, double> own, CommandNode short_, AdmiraltyOrder wanted)
        {
            // (Towards its phase's area, else its patrols' middle, else where the enemy was seen there: there is some, its threat counted.)
            GeoPoint towards = wanted?.Area ?? PatrolPoint(short_) ?? view.Enemies.Where(e => InRegion(short_, e.Position)).Select(e => e.Position).First();
            var movable = new List<(CommandNode Node, TaskForce Group)>();
            foreach (CommandNode quiet in regions.Where(r => r != short_ && threat[r] <= 0))
            {
                List<(CommandNode Node, TaskForce Group)> run = Run(tree, quiet);
                if (run.Count <= KeepPerRegion)
                    continue;
                // ((Rework G9) Not a group covering a landing.)
                // ((Rework G9-5) Nor one on a phase handed down.)
                // ((1.0.5, A3: "a borrowed group goes back to its own sector's work afterwards; it is not reassigned") Nor an arm or shadow of a
                // converge (its InterceptTask).)
                movable.AddRange(run.Where(x => !x.Node.Detached && (x.Node.Work == null || x.Node.TaskedBy != 0) && x.Node.Work?.Kind != MissionKind.CoverLanding && x.Node.Job?.StartsWith(Admiralty.HandedJob) != true && x.Node.Job?.StartsWith(Admiralty.HelpJob) != true && !(ai.TaskOf(x.Group.Id) is CommandChaseTask or InterceptTask)
                                                && !StrongGuard(x.Node.Job)
                                                && (_state.Now - x.Node.ReassignedAt).TotalHours >= ReassignHours && !Landing(x.Group)
                                                // ((1.0.5, A4) Nor a kept-safe deck group into a sector where no patrol
                                                // station passes her safety rules (CapitalJob): she could do nothing there, so she fills none of its
                                                // shortfall.)
                                                && !(KeptSafe(x.Node, x.Group) && SurfaceShy(x.Group) && !StationFor(view, context, short_, x.Node, x.Group))));
            }
            // ((Rework G9-5) One of the kind the phase wants: a route to clear gains nothing from a ship that can't hunt submarines.)
            var pick = movable.Where(x => wanted == null || FitsHanded(x.Group, wanted)).OrderBy(x => GeoPoint.DistanceNm(x.Group.Position, towards)).ThenBy(x => x.Group.Id).FirstOrDefault();
            if (pick.Group == null)
                return false;
            CommandNode fromRegion = tree.SectorOf(pick.Node);
            string from = fromRegion?.Commander;
            if (tree.AssignToSector(_state, pick.Group.Id, short_.SectorId) != null)
                return false;
            // ((1.0.5, A2) Counted where it now is, for the next move of this plan.)
            double strength = Strength(pick.Group);
            own[short_] += strength;
            if (fromRegion != null && own.ContainsKey(fromRegion))
                own[fromRegion] -= strength;
            fleet.LastMove = _state.Now;
            fleet.Report.Add($"{pick.Group.Name} from {from} to {short_.Commander} (the threat there)");
            fleet.Doing = $"moved {pick.Group.Name} to {short_.Commander}";
            return true;
        }

        // ((1.0.5, A4) Whether one of `region`'s patrol stations (Stations, at its commander's stance) passes
        // `group`'s safety rules (CapitalJob), a submarine-only station aside.
        private bool StationFor(SideView view, AiContext context, CommandNode region, CommandNode node, TaskForce group) =>
            Stations(view, context, region, CommanderTraits.StanceOf(_state, region), new List<RegionJob>())
                .Select(s => s.BoatsOnly ? null : new RegionJob { Key = $"{PatrolJob}{s.Id}:0", Kind = s.Hunt ? MissionKind.Hunt : MissionKind.Patrol, Point = s.Point, AreaNm = s.AreaNm, What = s.What })
                // (Her whole pick there: Fits, CanReach, CapitalWay (which asks CapitalJob).)
                .Any(j => j != null && Fits(view, node, group, j) && CanReach(view, group, j.Point) && CapitalWay(view, node, group, j));

        // (See the class.) Its land-attack strikes, one every FleetStrikeHours at most.
        private void LandAttack(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode fleet, List<CommandNode> regions)
        {
            if (_strikes == null || context.Missions == null || (_state.Now - fleet.LastStrike).TotalHours < FleetStrikeHours)
                return;
            var attacking = new HashSet<string>(regions.Where(r => r.Steering.Stance == Stance.Attack).Select(r => r.SectorId));
            if (attacking.Count == 0)
                return;
            List<BaseDefinition> targets = _state.Definition.bases
                .Where(b => _state.OwnerOf(b.id) is string owner && owner != view.SideId && _state.Sectors.SectorAt(At(b)) is string id && attacking.Contains(id)
                            && (b.kind == BaseKind.AirBase ? KnownAircraft(view, b) > 0 : KnownGroups(view, b) > 0)
                            && !(ai.StruckBases.TryGetValue(b.id, out DateTime last) && (_state.Now - last).TotalHours < BaseStrikeRespiteHours))
                .OrderBy(b => b.id, StringComparer.Ordinal).ToList();
            if (targets.Count == 0)
                return;
            // ((Audit M12) Only groups with land-attack missiles aboard: none, none allowed at any base (BaseStrikes.AiAllowance).)
            List<TaskForce> shooters = regions.SelectMany(r => Run(tree, r)).Where(x => x.Group.AtSea && !Landing(x.Group) && _strikes.LandAttackLoad(x.Group).Count > 0)
                .Select(x => x.Group).ToList();
            if (shooters.Count == 0)
                return;
            var options = (from b in targets
                           from t in shooters
                           let allowed = _strikes.AiAllowance(t, b)
                           let spare = allowed.Values.Sum()
                           where spare >= SeaStrikeLeast
                           select (Base: b, Group: t, Allowed: allowed, Spare: spare, Nm: GeoPoint.DistanceNm(t.Position, At(b))))
                .OrderByDescending(x => x.Spare).ThenBy(x => x.Nm).ThenBy(x => x.Group.Id).ThenBy(x => x.Base.id, StringComparer.Ordinal).ToList();
            foreach (var x in options)
            {
                int count = Math.Min(x.Spare, Math.Max(SeaStrikeLeast, BaseStrikes.UsualSalvo(x.Spare)));
                if (context.Missions.StrikeBase(x.Group, x.Base, count, x.Allowed) != null)
                    continue;
                ai.StruckBases[x.Base.id] = _state.Now;
                fleet.LastStrike = _state.Now;
                fleet.Report.Add($"{x.Group.Name} fired {count} land-attack missiles at {x.Base.name}");
                fleet.Doing = $"struck {x.Base.name} from the sea";
                return;
            }
        }

        // ((Reported in its sitrep) Each automatic fleet's line, with what it did since its last (Commander.Sitreps). (One
        // name: the player reads "sector", never "region".))
        private void FleetSitreps(CommandTree tree)
        {
            foreach (CommandNode fleet in tree.Fleets.Where(tree.Automatic).OrderBy(f => f.Id))
            {
                List<CommandNode> regions = tree.SectorsOf(fleet).ToList();
                int groups = regions.Sum(r => Run(tree, r).Count);
                string did = fleet.Report.Count == 0 ? "no changes" : string.Join("; ", fleet.Report);
                // ((Rework F4) Its commander named: "Sitrep, 7th Fleet North (VADM ...)".)
                string who = Commanders.PersonOf(_state, fleet) is CommanderPerson person ? $" ({Commanders.Title(_state, person)})" : "";
                // ((Rework G9) In Career, a fleet outside the player's post reports to its own superior, not to him, as its task forces do; his
                // own fleet's he reads, the one he serves under.)
                if (tree.Inside(fleet) || tree.PlayerNode is CommandNode post && tree.FleetOf(post) == fleet)
                    _state.Tell(_state.PlayerSideId, $"Sitrep, {fleet.Commander}{who}: {did}. {groups} task force{(groups == 1 ? "" : "s")} under its {regions.Count} sector{(regions.Count == 1 ? "" : "s")}.",
                        MessageKind.Fleet, MessageLevel.Routine).Sent(fleet.Commander);
                fleet.Report.Clear();
            }
        }
    }
}
