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
    // One AI side's commander. Each planning round (CampaignAI.PlanEveryHours: every 30 min; 15 min in rework A, hourly before), from what its side knows (SideView: its
    // contacts under the fog of war, never the truth):
    // 1. keep: tasks whose force still exists stay (tasks that finish drop themselves);
    // 2. reorganise, every ReorganiseHours: its groups in port made over by its doctrine (CommanderGroups: capital,
    //    surface action, ASW, patrol and submarine groups; lone ships sailing to join a group elsewhere);
    //    and sets its bases' supply priorities (Prioritise: threatened and staging bases High, the far rear Low);
    // 3. home: groups at sea with nothing to do go back to port only when they need it (AiTask.NeedsPort: fuel, weapons,
    //    damage, MaxSeaDays at sea), else take up their standing patrol again, or hold a station on the likeliest threat's
    //    way (StationPoint, moved as the threat does), free for their next mission (StationTask); a group whose chase
    //    ended is seen to at once (CampaignAI), and a chase given up isn't taken up again for a while (GaveUpChase);
    // 3a. (0.22 R4) its groups on their way home weighed again for the danger on their way (Reroute; AI/RouteDanger: a carrier
    //    short of aircraft picks its depot, and any group its port, by the way's length and danger);
    // 4. defend (react to the player): an enemy group within ThreatNm of its bases is intercepted by the nearest free
    //    group strong enough (its ratings against the enemy's, InterceptShare), else struck from the air;
    //    and its groups sailing into a fight (an interception, a landing) get fighter cover;
    // 5. invade (0.20): with Invasions.AiBattalions in its free landing groups in one port and an escort of EscortLeast to
    //    EscortMost ships there (a smaller one only if no larger group is free; 0.22: more against a known defence), not
    //    within CaptureRespiteDays of its last capture on that front, one at a time on each front (0.22): they sail as one
    //    for its own lost ports first, else the enemy port within InvasionReachNm of any of its bases that scores best
    //    (distance, known defence, luck; now and then a feint elsewhere), and hold off it until it is taken
    //    (InvasionTask); (rework B2) its escorts never capital ships: short of them, a capital group covers it whole (CoverLandingTask);
    //    short of its escort, free groups are called in (CallEscort) and it waits a while; (0.22 R4b, when losing)
    //    its lost ports (its landings' conquests too) retaken at once, respite or not, weighted by worth; targets weighed by
    //    sailing time (a retake none past MaxSailDays, a conquest none past MaxConquestSailDays); a landing at sea called back
    //    for a port lost (Recall); the target's own defences known (KnownDefence);
    // 5a. strikes on bases (0.22, StrikeBases): the enemy's airfields near its landings' targets first, now and then the
    //    nearest; flown as the player's Strike a base (Sim/BaseStrikes); (rework N5) his supply depots too, taking turns, and its own
    //    depots struck lately under a fighter patrol (CommanderDepots);
    // 5b. convoys (0.22): a lane whose convoys were hit ConvoyEscortLosses times within ConvoyEscortDays: its convoys
    //    sailing out get a warship group as escort (EscortConvoys, EscortTask);
    // 6. opportunities: submarines (else a light group) raid known enemy convoys within RaidNm; enemy submarines near
    //    its bases or convoys are hunted by patrol aircraft or ASW ships; anti-ship squadrons strike known enemy groups
    //    within their radius (each at most every StrikeRespiteHours; 0.23: sized to the group, worth it, StrikeEveryHours
    //    apart), fighters sweeping ahead of them where it knows of the enemy's aircraft; (0.23) one strike a day at convoys,
    //    one at other groups and one at bases, not defending (DayAllows);
    // 7. scout: while it knows little, patrol and reconnaissance aircraft sweep towards the enemy's bases;
    // 7b. submarines: a submarine standing patrol whose group was sunk is taken over by a free boat (RefillPatrols); then
    //    they patrol the enemy's supply lanes far out, about half its free boats at once (PatrolLanes);
    // 7a. (0.22 R4b) fighters cover its groups sailing into a fight only against an air threat it knows of, once in 6 h (Cover);
    // 7c. the front (CommanderFront.cs, 0.19): its depots guarded (GuardDepots, early in the round) and defended further
    //    out (Defend), its lost ports retaken first (Invade), the enemy's submarines learnt of and searched for
    //    (LearnSubmarines, HuntLeads), his ports blockaded (Blockade), scouting by sea (ScoutBySea, ScoutAhead), forward
    //    basing with Reorganise (ForwardBase) and patrols on the approaches to the ports it took (Approaches);
    //    (0.22 R4) its patrol groups on coastal patrol off their bases, near home only (CoastalPatrols, FarFromHome);
    //    (0.22 R4b) free groups shifted to a front that lost ports or whose landing waits for its escort (BalanceFronts);
    // 7d. (0.24.1) no lone surface ship goes on a mission (B4: Sortie; a lone ship at sea goes home, one in port sails to join a group),
    //    and at least MinSortieGroups surface groups are kept out on patrol off their ports, weak or strong (A4: Sorties);
    // 7e. (rework N4) its supply lanes (CommanderLanes): its own watched, from what it knows (covers under 50 %, hunters under 30 %,
    //    escorts raised or the lane rerouted when it stays cut: LaneWatch); its submarines' barriers on the enemy's busiest trunks
    //    (PatrolLanes, EnemyTrunks) and a light group raiding one (RaidTrunks);
    // 8. fighters: StandingCaps standing patrols of two over its bases nearest the enemy (StandingPatrols);
    // 9. standing patrols (campaign.json) for forces with nothing else to do (none, or only a station).
    // Squadrons fly a mission at most every SquadronRestHours, fighters whenever a pair is ready. Between plans, every
    // sensor sweep (React, ReactEveryMinutes): enemy aircraft seen within InterceptAirNm of its bases or groups at sea,
    // closing on them (two sightings), are intercepted. ((Rework P2) The AI no longer builds ships or aircraft. It orders
    // nothing: its wishes and yards are gone, the game master adds and removes its units.)
    internal sealed partial class Commander
    {
        public const double RearNm = 1500;
        public const double ReorganiseHours = 6, ThreatNm = 300, InterceptAirNm = 250, InterceptShare = 0.8, InterceptReachNm = 800;
        // (0.23: a target is struck again after 24 h, not 12.) StrikeRespiteHours.
        public const double RaidNm = 900, LightRaidNm = 600, HuntNm = 250, StrikeRespiteHours = 24, SquadronRestHours = 6, ScoutEveryHours = 12;
        // Invasions (0.20): from a port with Invasions.AiBattalions in its free landing groups, escorted by
        // EscortLeast-EscortMost ships (fewer only when no larger group is free), CaptureRespiteDays after its last capture.
        // 0.22 (reach measured from any base it holds): a target within InvasionReachNm of any base
        // it holds, port or airfield (its landing ships still gather in ports); (the AI's 12-day respite per
        // front rather than global, one invasion per front) by the target's front (north or south of
        // AiFronts.FrontLat). Targets weighed (not just the nearest, blind to defences): the distance from the port
        // × (1 + the known defence within DefenceNm of it, in DefenceUnit of strength) × a random TargetLuckMin-TargetLuckMax;
        // with FeintChance a light group sails towards the next best (Feint); escorts EscortLeast and one more for each
        // DefenceUnit known there, EscortMost at most.
        public const double InvasionReachNm = 2500, CaptureRespiteDays = 12;
        public const int EscortLeast = 5, EscortMost = 9;
        public const double DefenceNm = 300, DefenceUnit = 36, TargetLuckMin = 0.75, TargetLuckMax = 1.33, FeintChance = 0.25;
        // (0.22) Waited for its escort at most EscortWaitHours; never sails with fewer than MinEscorts (landings had sailed
        // bare), calling groups from within EscortCallFarNm meanwhile.
        public const double EscortWaitHours = 48, EscortCallFarNm = 2000;
        public const int MinEscorts = 3;
        public const int MaxRaids = 2, MaxStrikesPerPlan = 1, FewContacts = 3, MaxInterceptors = 4, EscortFighters = 2, CoverFighters = 2;
        public const double ReactEveryMinutes = 5;
        // Standing fighter patrols (0.20: a few patrol missions for fighters, 2 aircraft, 3 active patrols at any given
        // time): StandingCaps of them, CapForwardNm out from its bases nearest the enemy's, CapApartNm apart.
        public const int StandingCaps = 3;
        public const double CapForwardNm = 50, CapApartNm = 150;
        // (0.22: the AI pulls a CAP station back after losses, 24-48 h after losing a pair) a station where its
        // patrols lost aircraft is left alone CapLossHours for each aircraft lost there, CapLossMostHours at most, from the last.
        public const double CapLossHours = 24, CapLossMostHours = 48;
        // Convoy escorts (0.22: AI warships start to escort convoys if losses mount, after 2 convoys lost in 7
        // days on a lane): ConvoyEscortLosses convoys hit on a lane within ConvoyEscortDays, its convoys sailing out are
        // escorted by a free warship group within ConvoyEscortNm, MaxConvoyEscorts at once.
        public const int ConvoyEscortLosses = 2, MaxConvoyEscorts = 3;
        public const double ConvoyEscortDays = 7, ConvoyEscortNm = 600;
        public const double LaneShare = 0.5, MinLaneNm = 600, DieselLaneNm = 1500, LaneBarrierNm = 40, LaneClearNm = 250, LaneRespiteHours = 24;
        public const double StationForwardNm = 150, SubStationShare = 0.6, SubStationNm = 600, StationMoveNm = 2 * StationTask.StationNm, EscortCallNm = 800, ReachMargin = 1.3, StationClearNm = 1.5 * StationTask.StationNm;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Orders _orders;
        private readonly Invasions _invasions;

        public Commander(CampaignState state, IUnitCatalog catalog, Orders orders, Invasions invasions)
        {
            _state = state;
            _catalog = catalog;
            _orders = orders;
            _invasions = invasions;
        }

        // What its memory no longer needs (0.22: kept for the whole campaign, it only grew, and the saves with it): what it
        // gave up, failed at or struck once the respite is over, squadrons rested, given-up forces gone. (Each is only looked
        // up by key: an entry gone reads as one never made.)
        private void Forget(SideAiState ai)
        {
            void Older<TKey>(Dictionary<TKey, DateTime> memory, double hours)
            {
                foreach (TKey key in memory.Where(e => (_state.Now - e.Value).TotalHours >= hours).Select(e => e.Key).ToList())
                    memory.Remove(key);
            }
            Older(ai.GaveUpChase, InterceptTask.ChaseRespiteHours);
            Older(ai.Retreated, SideAiState.RetreatRespiteHours);
            Older(ai.HomeFailed, StationTask.HomeRetryHours);
            Older(ai.GaveUpLane, LaneRespiteHours);
            Older(ai.SquadronFlew, SquadronRestHours);
            Older(ai.Struck, StrikeRespiteHours);
            Older(ai.StruckBases, BaseStrikeRespiteHours);
            Older(ai.Feints, FeintStrikeHours);
            Older(ai.Rerouted, RouteDanger.RerouteHours);
            Older(ai.Covered, CoverRespiteHours);
            Older(ai.AirRefused, AirRefusedHours);
            foreach (int gone in ai.Covered.Keys.Where(id => !_state.TaskForces.Any(t => t.Id == id)).ToList())
                ai.Covered.Remove(gone);
            foreach (string goal in ai.Recalled.Where(r => !(_state.Base(r.Value) is BaseDefinition lost && _state.OwnerOf(lost.id) is string owner && owner != ai.SideId))
                         .Select(r => r.Key).ToList())
                ai.Recalled.Remove(goal);
            foreach (string field in ai.FieldSorties.Where(f => (_state.Now - f.Value.When).TotalHours >= Battles.SortieRespiteHours).Select(f => f.Key).ToList())
                ai.FieldSorties.Remove(field);
            foreach (string beach in ai.GaveUpBeach.Where(e => (_state.Now - e.Value).TotalDays >= Invasions.BeachRespiteDays).Select(e => e.Key).ToList())
                ai.GaveUpBeach.Remove(beach);
            ai.StrikeLosses.RemoveAll(l => (_state.Now - l.When).TotalHours >= CapLossMostHours);
            ai.GaveUp.RemoveWhere(id => !_state.TaskForces.Any(t => t.Id == id));
            ai.ConvoyLosses.RemoveAll(l => (_state.Now - l.When).TotalDays >= ConvoyEscortDays);
            ai.CapLosses.RemoveAll(l => (_state.Now - l.When).TotalHours >= Math.Max(CapLossMostHours, Scoring.CapRewardHours));
            foreach (string port in ai.EscortWait.Where(w => (_state.Now - w.Value).TotalHours >= 3 * EscortWaitHours).Select(w => w.Key).ToList())
                ai.EscortWait.Remove(port);
        }

        public void Plan(SideView view, SideAiState ai, AiContext context)
        {
            // ((Audit M09) Its groups' facts kept for the round: _planning.)
            _sortieOf.Clear();
            _spareOf.Clear();
            _nearestNaval.Clear();
            _held.Clear();
            foreach (PatrolDefinition patrol in _state.Definition.patrols)
                if (patrol.hold)
                    _held.Add(patrol.force);
            _planning = true;
            try
            {
                PlanRound(view, ai, context);
            }
            finally
            {
                _planning = false;
            }
        }

        // ((Audit M09: every pass of the round worked out again, group by group, what the last had: its fitness for a mission, its fuel's reach,
        // the naval base nearest a point, whether it is held to a standing patrol) Those facts kept while Plan runs, none outside it: a group's
        // by its ships (Ships: their ids in order, so that a ship moved in or out, by Reorganise, a landing's escort, works it out again); no
        // ship's fuel nor any base changes hands within a round. The same answers, in the same order.)
        private bool _planning;
        private readonly Dictionary<int, (long Ships, bool Sortie)> _sortieOf = new Dictionary<int, (long, bool)>();
        private readonly Dictionary<int, (long Ships, double Spare)> _spareOf = new Dictionary<int, (long, double)>();
        private readonly Dictionary<(double, double), BaseDefinition> _nearestNaval = new Dictionary<(double, double), BaseDefinition>();
        private readonly HashSet<string> _held = new HashSet<string>();

        private static long ShipsKey(TaskForce t)
        {
            long key = t.Ships.Count;
            for (int i = 0; i < t.Ships.Count; i++)
                key = key * 1000003 + t.Ships[i].Id;
            return key;
        }

        private void PlanRound(SideView view, SideAiState ai, AiContext context)
        {
            _guards.Clear();
            _patrolCraft.Clear();
            _reserved.Clear();
            _distraction.Clear();
            if (!ForPlayer)
                foreach (EnemyLanding d in ai.Distractions)
                    _distraction.UnionWith(d.GroupIds);
            // ((1.0.1, game master takeover, package 2, M2) A lane raider brought in (ArrivalPurpose.Lane), placed and waiting for its
            // box: the lane's, never the share's nor any other pass's meanwhile (Free); only the doorstep's loop gives it its box.)
            _laneWaiting.Clear();
            if (!ForPlayer)
                foreach (Arrival a in ai.Arrivals)
                    if (a.Purpose == ArrivalPurpose.Lane && a.GroupId != 0 && !a.Sent)
                        _laneWaiting.Add(a.GroupId);
            _countedAt.Clear();
            _paceSpots.Clear();
            _picture = null;
            // ((Rework N4) The supply lanes, from its context: its lane watch and the enemy's trunks.)
            _seaLanes = context?.Lanes;
            _attrition = context?.Attrition;
            _flow = context?.Flow;
            // ((Rework N5b) Its groups' land-attack missiles: the base strikes' own rules, CommanderSeaStrikes.)
            _strikes = context?.Missions?.Strikes;
            // ((Rework P4, A3) The game master's rhythm, for its counter in SendToShare.)
            _rhythm = context?.Rhythm;
            // ((Rework P8, package C) The carriers' decks and the weather on them, for the game master's deck raids: CommanderDecks.)
            _deck = context?.Air?.Deck;
            _deckWeather = context?.Air?.Weather;
            // ((Rework D1) A landing sunk to the last ship before it landed: beaten, in its side's war will, before its task goes.)
            // ((Rework P6, package B) A game master's keyed landing so sunk: its record settled beaten here too, since its task
            // never runs again to settle it (InvasionTask.Execute's "sunk whole" is reached only when no plan came first).
            foreach (InvasionTask sunk in ai.Tasks.OfType<InvasionTask>().Where(t => !t.Landed && !t.Alive(_state)))
            {
                Sim.WarWill.LandingFailed(_state, ai.SideId, sunk, "destroyed");
                if (sunk.EnemyLandingKey != null)
                    EnemyLandings.Settle(_state, ai, sunk, EnemyLanding.Beaten, "sunk whole");
            }
            // ((P6 D3) A turned feint sunk whole on its way home, its task gone with it: -5 once, EnemyLandings.FeintCaught.)
            if (ai.Distractions.Count > 0)
                foreach (AiTask dead in ai.Tasks.Where(t => !t.Alive(_state)).ToList())
                    EnemyLandings.FeintCaught(_state, ai, dead.MoverId, "destroyed");
            ai.Tasks.RemoveAll(t => !t.Alive(_state));
            // ((1.0.1, game master takeover, the extra rule) A boat sent home idle that has left the map (Rhythm.Leave, a quiet removal, sunk) is
            // forgotten: SideAiState.IdleBoats.)
            if (ai.IdleBoats.Count > 0)
            {
                var present = new HashSet<int>(_state.TaskForces.Select(t => t.Id));
                ai.IdleBoats.RemoveWhere(id => !present.Contains(id));
            }
            Forget(ai);
            // ((Rework P8, package H) A held side (the tutorial before its lift, AI/Hold): its held round only, CommanderHold.)
            if (Held(ai))
            {
                HeldRound(view, ai);
                return;
            }
            // ((1.0.1, game master takeover: the one switch) A side the game master owns: its own round,
            // CommanderGameMaster. The rest of this round is the old commander's, for every other side, word for word as before.)
            if (OwnsRound(ai))
            {
                GameMasterRound(view, ai, context);
                return;
            }
            // ((Appear and WORK within 1,000 nm) Tasks gone beyond its groups' home waters dropped, groups beyond them
            // sent home, before anything else is given: CommanderHomeWaters.)
            HoldToHomeWaters(view, ai);
            // ((Rework P8, package W3) The game master's groups at sea turned for home from the weather ahead: CommanderStorms.)
            StormsAhead(view, ai);
            Reorganise(view, ai);
            Prioritise(view, ai);
            Home(view, ai, context);
            // (0.22 R4) Its groups on their way home weighed again for the danger on their way.
            Reroute(view, ai, context);
            GuardDepots(view, ai);
            // ((Rework H3) Its ships out of the ports a land front threatens, before any other order keeps them there.)
            Evacuate(view, ai);
            // (Lone ships sail to join a group once the depots' guards are known: never a depot's guard.)
            if (ai.Reorganised == _state.Now)
            {
                SailToJoin(view, ai);
                // (0.22 R4b) Free groups shifted to a front that lost ports or whose landing waits for its escort (not the guards).
                BalanceFronts(view, ai);
            }
            Defend(view, ai);
            // ((Rework P4, B2) Its groups waiting ahead of him: a plain chase once he turns, slows, enters port or the wait runs out.)
            Waits(ai);
            // ((Rework P4, C3-C7) Its timed attacks: the rings moved with him, the release, the raid, the end: CommanderAttack.)
            TimedAttacks(view, ai);
            // ((Rework P3) The game master's arrivals sent at the group of his they were drawn against.)
            SendArrivals(view, ai);
            // ((Rework P4, B8) The doorstep peak's harbour box and raider, its arrivals given their boxes before the share takes them:
            // CommanderDoorstep.)
            Doorstep(view, ai);
            // ((Rework P6, D4, D5) The distractions' groups given their boxes once placed: CommanderDistractions.)
            Distractions(view, ai);
            // ((Rework P4, D3) A fresh group at the chaser of a beaten group of its limping home (the one thing that passes Back's quiet), before
            // the share takes its free groups: CommanderKnown.)
            Rescues(view, ai);
            // ((Rework P4, D4) His cripples followed in the Counter share, before the share and the day's raids: CommanderKnown.)
            Cripples(view, ai);
            // (And what it has in reach sent at a region short of its share before anything arrives for it.)
            SendToShare(view, ai);
            // ((Rework N5) Its depots struck lately each under a fighter patrol: CommanderDepots.)
            DefendDepots(view, ai);
            React(view, ai);
            Invade(view, ai, context);
            StrikeBases(view, ai);
            // ((Rework I3) The enemy's rail, only where it starves a front its side fights on.)
            StrikeRail(view, ai, context);
            EscortConvoys(view, ai);
            Raid(view, ai);
            LearnSubmarines(view, ai);
            Hunt(view, ai);
            HuntLeads(view, ai);
            // ((Rework N4) Its own lanes watched: covers, hunters, escorts, reroutes: CommanderLanes.)
            LaneWatch(view, ai);
            Strike(view, ai);
            ScoutBySea(view, ai, Scout(view, ai));
            RefillPatrols(view, ai);
            Blockade(view, ai);
            PatrolLanes(view, ai);
            // ((Rework N4) A light group raiding the enemy's busiest trunk in reach.)
            RaidTrunks(view, ai);
            Approaches(view, ai);
            // (0.22 R4) Its patrol groups on coastal patrol off their bases (after the approaches, which take them first near theirs).
            CoastalPatrols(view, ai);
            // (0.24.1, A4) At least MinSortieGroups groups out, weak or strong.
            Sorties(view, ai);
            Cover(view, ai);
            StandingPatrols(view, ai);
            AssignStandingPatrols(view, ai);
            // ((Rework P4, D2) The pairs its shadows shadow, made at the plan for the contact test between plans (Battles.EnemySees).)
            if (!ForPlayer)
                Rhythm.BuildShadows(ai);
            // ((Rework P6, package B) No keyed landing left open with its task gone: settled at the end of each plan.)
            EnemyLandings.SettleOrphans(_state, ai);
        }

        // (Rework H3: the same rules apply to the AI: it reacts to the warning and sails its ships
        // out) Its groups in a port a land front threatens (CampaignState.Fronts.Threats, Sim/Fronts/FrontOutcomes: the 24 h warning) sail
        // for its nearest port or naval base not threatened that they can reach (a ReturnTask: no other order takes them meanwhile); a
        // depot's guard too, the depot being lost. Convoys are the lanes' (SupplyFleet).
        private void Evacuate(SideView view, SideAiState ai)
        {
            if (_state.Fronts.Threats.Count == 0)
                return;
            var threatened = new HashSet<string>(_state.Fronts.Threats.Where(t => t.SideId == view.SideId).Select(t => t.BaseId));
            if (threatened.Count == 0)
                return;
            foreach (TaskForce group in Fleet(view).Where(t => !t.AtSea && t.PortId != null && threatened.Contains(t.PortId)).ToList())
            {
                if (ai.TaskOf(group.Id) is ReturnTask going && going.PortId != null && !threatened.Contains(going.PortId))
                    continue;
                // ((1.0.1, game master takeover, package 3: leave a port a front threatens) On a side the game master
                // owns, its ships slip away unseen first: the cast's quiet removal (Cast.RemoveQuietly: not while he looks at the port, holds the
                // group, and the rest of its refusals); refused, they sail as before.)
                if (OwnsRound(ai) && _rhythm != null && _rhythm.RemoveQuietly(group) == null)
                {
                    _guards.Remove(group.Id);
                    continue;
                }
                GeoPoint from = At(_state.Base(group.PortId));
                BaseDefinition refuge = view.Bases.Where(b => b.kind != BaseKind.AirBase && !threatened.Contains(b.id) && b.id != group.PortId)
                    .OrderBy(b => GeoPoint.DistanceNm(At(b), from)).ThenBy(b => b.id, StringComparer.Ordinal)
                    .FirstOrDefault(b => CanReach(view, group, At(b)));
                if (refuge == null)
                    continue;
                _guards.Remove(group.Id);
                Assign(ai, new ReturnTask { MoverId = group.Id, PortId = refuge.id });
                _reserved.Add(group.Id);
            }
        }

        // --- What forces are ------------------------------------------------------------------------------

        // Its groups (not convoys), but those held to a standing patrol (campaign.json patrols "hold": an SSBN bastion),
        // which do nothing else.
        private List<TaskForce> Fleet(SideView view) =>
            _state.TaskForces.Where(t => t.SideId == view.SideId && t.Convoy == null && !(_planning ? _held.Contains(t.Name) : _state.Definition.patrols.Any(p => p.hold && p.force == t.Name))).ToList();

        private bool Submarines(TaskForce t) => t.Ships.Count > 0 && t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni));

        // A landing group: landing ships in it, their battalions aboard or not (rework H3: one come back empty from a land front stays a
        // landing group, not a warship group sent on other work; what it may land is its battalions aboard, FrontLift, Compose, Invasions.
        // Battalions, so it waits in port until they have embarked again).
        private bool Landing(TaskForce t) => t.Ships.Any(s => _invasions.LiftOf(s) > 0);

        // A surface warship group (not submarines, a convoy or a landing group).
        // (0.22 R4: not one of replenishment ships only, RoleOf's auxiliaries.)
        private bool Combatant(TaskForce t) => t.Ships.Count > 0 && !Submarines(t) && !Landing(t) && t.Convoy == null
                                               && t.Ships.Any(s => !Replenishment.Carrier(_state.Definition, s.UnitIni));

        // (0.24.1, B4, players: "the late game spams capital ships that are sent alone") A surface warship group fit to go on a mission
        // (a raid, a scout, a hunt, a patrol, a front task, an interception): two ships or more, not counting auxiliaries, and a
        // capital ship's with at least MinCapitalEscorts escorts (RoleOf). A lone ship sails only to join a group (RegroupTask, a
        // ReturnTask home) or waits in port until it can; submarines go alone as before (Submarines), and landing groups and
        // convoys have their own rules (Combatant leaves them out).
        public const int MinCapitalEscorts = 2;

        private bool Sortie(TaskForce t)
        {
            if (!_planning)
                return WorkSortie(t);
            long ships = ShipsKey(t);
            if (_sortieOf.TryGetValue(t.Id, out var kept) && kept.Ships == ships)
                return kept.Sortie;
            bool sortie = WorkSortie(t);
            _sortieOf[t.Id] = (ships, sortie);
            return sortie;
        }

        private bool WorkSortie(TaskForce t) => SortieKind(_state, _catalog, t);

        // ((K1a) The same test without a plan's caches, for the rhythm: ShareSends.) A surface warship group (Combatant: not
        // submarines, a convoy or a landing group, not replenishment ships only) of two warships or more, a capital ship's with its escorts.
        internal static bool SortieKind(CampaignState state, IUnitCatalog catalog, TaskForce t) =>
            t.Convoy == null && SortieClasses(state, catalog, t.Ships.Select(s => s.UnitIni).ToList());

        // ((R8 g) The same test on a group's classes, before it exists: an arrival a timed attack takes as a surface arm must be one
        // (Rhythm.Draw), else Home's lone-ship rule sends it home before it is sent at him.)
        internal static bool SortieClasses(CampaignState state, IUnitCatalog catalog, IList<string> units)
        {
            if (units.Count == 0 || units.All(catalog.IsSubmarine))
                return false;
            List<ShipRole> all = units.Select(u => RoleOf(state, catalog, u)).ToList();
            if (all.Contains(ShipRole.Landing) || all.All(r => r == ShipRole.Auxiliary))
                return false;
            List<ShipRole> roles = all.Where(r => r != ShipRole.Auxiliary).ToList();
            return roles.Count >= 2 && (!roles.Contains(ShipRole.Capital) || roles.Count(r => r == ShipRole.Escort) >= MinCapitalEscorts);
        }

        // ((K1a: as 1, big bases keep 3) "Within reach of something of his" is a use only for a group "its commander
        // could really send at him": a group the share sends (a sortie group or an attack submarine group that can reach him), "not patrol craft,
        // not lone ships") What the share may send by its kind, ONE test for SendToShare's filter and Rhythm.Use's "within reach of his" so that
        // the two cannot drift apart: a surface group fit to sail (SortieKind) or an attack submarine group (not ballistic, not on its
        // campaign.json standing patrol: a PatrolTask), never patrol craft. Where it is, its task and its fuel are the callers' (Free, CanReach).
        // ((Rework P6, package E) Never a group placed for a distraction (EnemyLandings.DistractionGroup): on top of the usual
        // strength, it has no use for Rhythm.Use either, so it leaves by the removal rules once home.)
        // ((1.0.1, game master takeover, the extra rule: "they go home or leave like other idle groups") Nor a boat sent home idle (SideAiState.
        // IdleBoats): the share never sends it, so it is no use "within reach of his" either and leaves by the removal rules once home.)
        internal static bool ShareSends(CampaignState state, IUnitCatalog catalog, SideAiState ai, TaskForce t) =>
            t.Ships.Count > 0 && t.Convoy == null && KindOf(state, catalog, t) != GroupKind.Patrol && !EnemyLandings.DistractionGroup(ai, t.Id)
            && ai?.IdleBoats.Contains(t.Id) != true
            // ((Rebalance trial: capitals for peaks only) Nor a capital group in port: it leaves port at him only
            // as its peak's capital group (PeakCapitalFromPort, or its own arrival's send). (The capital group should be able
            // to stay around and perform several tasks.) Once at sea it is sent like any group: Rhythm.CapitalStays.)
            && !(Rhythm.CapitalsForPeaksOnly && !t.AtSea && t.Ships.Any(s => RoleOf(state, catalog, s) == ShipRole.Capital))
            && (SortieKind(state, catalog, t) || t.Ships.All(s => catalog.IsSubmarine(s.UnitIni)) && !Ballistic(t) && ai?.TaskOf(t.Id) is not PatrolTask);

        // The enemy group `targetId` has just broken away from this group (an avoided contact: a quiet disengagement):
        // it isn't sent after it again while that lasts.
        private bool Evaded(TaskForce t, int targetId) => _state.Disengaged.Any(d => d.Quiet && d.A == targetId && d.B == t.Id);

        // Free for a new task: none, or only a standing patrol, a box (LaneTask) or a station; never a depot's guard (in port
        // there, _guards, or on its guard station: only Defend sends it, against a threat to that depot: Guarding).
        // ((Rework P3: a task force or subs raiding a supply line should stay for a bit) Never a raider holding its lane, the game master's:
        // Rhythm.RaiderHeld.)
        // (Never a timed attack's arrival arm not yet sent at him (AttackArrival); `itsArrival`: SendArrivals asking for that arrival.)
        // ((Rework P6, package E: "on top of the usual strength" after its end too) Never a distraction's group (an offensive's or
        // a demonstration's, EnemyLanding.GroupIds, _distraction, taken at each plan): held to its box while it runs (HoldsLane), then home and
        // left to the removal rules, never the share's.)
        // ((1.0.1, game master takeover, package 2) Nor a lane raider brought in still waiting for its box (_laneWaiting), but for its own
        // arrival's pass (`itsArrival`: Doorstep's loop).)
        // ((1.0.1, game master takeover, package 3) Or an idle group of a side the game master owns on its way home (ReturnTask.Idle): the
        // share may still take it. ((The extra rule: keep, but no extra chases; they go home or leave like other idle groups) Not a
        // submarine group so: a boat sent home idle (SideAiState.IdleBoats) is free for no chase, on its way or once docked, until it leaves the
        // map; only its own arrival's pass (`itsArrival`) and a lane raid (`idleBoat`, LaneRaids) may still take it.)
        private bool Free(SideAiState ai, TaskForce t, bool itsArrival = false, bool idleBoat = false) =>
            !_guards.Contains(t.Id) && !_reserved.Contains(t.Id) && !_distraction.Contains(t.Id) && (itsArrival || !_laneWaiting.Contains(t.Id))
            && (itsArrival || idleBoat || !ai.IdleBoats.Contains(t.Id))
            && (ai.TaskOf(t.Id) is null or PatrolTask or LaneTask or StationTask { Homeward: false, Guard: false, FallBack: false } || IdleHome(ai, t, itsArrival || idleBoat)) && !Deaf(ai, t)
            && !HoldsLane(ai, t) && !Resting(ai, t) && (itsArrival || !AttackArrival(ai, t));

        // ((The extra rule) A boat sent home idle is free again once the game master gives it its own work: its arrival's send, a lane raid.)
        private static void BoatTaken(SideAiState ai, TaskForce t) => ai.IdleBoats.Remove(t.Id);

        // ((Package 3) Its group going home idle (ReturnTask.Idle), a submarine group only when `boats`.)
        private bool IdleHome(SideAiState ai, TaskForce t, bool boats) => ai.TaskOf(t.Id) is ReturnTask { Idle: true } && (boats || !Submarines(t));

        // ((Package 3) Whether an idle group of a side the game master owns, at sea, keeps the old station instead of going home: one of its
        // arrivals still waiting to be sent (its record not Sent: SendArrivals, the doorstep's and the distractions' loops and the rhythm's measure
        // read it on a station, as before), or one that found no way home lately (`noWayHome`, as before).)
        private bool KeepsStation(SideAiState ai, TaskForce t, bool noWayHome) =>
            noWayHome || ai.Arrivals.Any(a => a.GroupId == t.Id && !a.Sent) || _rhythm?.CapitalStays(ai, t) == true;

        private bool NoWayHome(SideAiState ai, TaskForce t) =>
            ai.HomeFailed.TryGetValue(t.Id, out DateTime failed) && (_state.Now - failed).TotalHours < StationTask.HomeRetryHours;

        // ((Rework P: if he keeps watching the port it stays there three days, given no task) A beaten group of the game master's
        // side home in port within its three days: Rhythm.Resting (Rhythm.Leave takes it when it can). The player's commanders never.
        private bool Resting(SideAiState ai, TaskForce t) => !ForPlayer && Rhythm.Resting(_state, ai, t);

        // ((R6: nothing of the rhythm before the takeover, also for the raider hold) Rhythm.RunsFor, not the game
        // master's side alone.)
        // ((Rework P4, D1: "raids his nearest trunk ... held 48 h") A known group's lane raid (Rhythm.KnownLane) is held from its giving, on its
        // way there too: the share does not take it back at once.)
        // ((Rework P6, D4, D5) A distraction's box (LaneTask.Distraction: an offensive's raider or boat, a demonstration) is held to its end.)
        // ((1.0.1, game master takeover, package 2, M1: not taken by the share on the very round they get their box) On a side the game
        // master owns, a lane raid's box is held from its giving: on its way to its station (until it gets there, or its transit runs out:
        // LaneTask.MaxTransitHours), then RaiderHeld's 48 h there.)
        private bool HoldsLane(SideAiState ai, TaskForce t) =>
            !ForPlayer && ai.TaskOf(t.Id) is LaneTask lane && (Rhythm.RaiderHeld(_state, lane) || Rhythm.KnownLane(ai, lane, _state.Now) || lane.Distraction
                                                                || lane.Kind == LaneRaid && lane.OnStationSince == default && Rhythm.OwnsSide(_state, ai.SideId))
            && Rhythm.RunsFor(_state, ai.SideId);

        // ((R7: a beaten group inside its respite (SideAiState.Retreated) is not given an attacking task by Raid, Hunt,
        // Blockade or RaidTrunks either) A group of the game master's side (after its takeover) beaten in battle within the retreat's respite:
        // no attacking task (SendToShare, Raid, Hunt, HuntLeads, the lane hunt, Blockade, PatrolLanes, RaidTrunks). The player's commanders and
        // the classic rules as before.
        private bool Beaten(SideAiState ai, TaskForce t) =>
            !ForPlayer && ai.Retreated.TryGetValue(t.Id, out DateTime retreated) && (_state.Now - retreated).TotalHours < SideAiState.RetreatRespiteHours
            && Rhythm.RunsFor(_state, ai.SideId);

        // ((Rework G7: enemy submarines take no new orders for 48 h) Its radio station struck: its boats are free for nothing new (Free), and nothing new is
        // given them (Assign); the orders they hold stand. Sim/LandSites.)
        private bool Deaf(SideAiState ai, TaskForce t) => Sim.LandSites.SubmarinesDeaf(_state, ai.SideId) && Submarines(t);

        // ((Rework N4: AI covers may be pulled for defence, reactions and invasions) Free, or covering one of its lanes
        // (CoverLaneTask): for Defend and the invasions (Invade, its escorts called in) only; the lower work leaves a cover on its lane.
        private bool FreeOrCovering(SideAiState ai, TaskForce t) =>
            Free(ai, t) || !_guards.Contains(t.Id) && !_reserved.Contains(t.Id) && ai.TaskOf(t.Id) is CoverLaneTask;

        // (True: given. A caller that counts or follows up on the task (a landing's cover and scout, an
        // escort, a lane's barrier, a box) reads this, not its own hope.)
        // ((T, the guard) Whether Assign would give `task` now: its refusals (a deaf boat, a goal beyond its navy's home waters, the
        // weather on its way), asked without giving anything.)
        internal bool AssignAllowed(SideAiState ai, AiTask task) =>
            !(Sim.LandSites.SubmarinesDeaf(_state, ai.SideId) && _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce boats && Deaf(ai, boats))
            && Allowed(ai, task, out _, out _) && !StormHolds(ai, task);

        internal bool Assign(SideAiState ai, AiTask task)
        {
            // ((Rework G7) No new order reaches a boat while its radio station is out: Deaf.)
            if (Sim.LandSites.SubmarinesDeaf(_state, ai.SideId) && _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce boats && Deaf(ai, boats))
                return false;
            // ((Appear and WORK within 1,000 nm) No task whose goal lies beyond its group's home waters; a station, a
            // patrol or a port call refused so is a way home instead: CommanderHomeWaters.Refused.)
            if (!Allowed(ai, task, out TaskForce held, out string navy))
            {
                Refused(ai, task, held, navy);
                return false;
            }
            // ((Rework P8, package W2) The game master's: no new order into the weather, CommanderStorms.)
            if (StormHolds(ai, task))
                return false;
            // ((Rework N4) A group pulled off a lane's cover drops its Cover lane mission.)
            if (ai.TaskOf(task.MoverId) is CoverLaneTask && task is not CoverLaneTask && _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce covering
                && covering.Mission?.Kind == MissionKind.CoverLane)
                covering.Mission = null;
            // (A group escorting a convoy given another task drops its escort mission, 0.22: EscortTask.)
            if (ai.TaskOf(task.MoverId) is EscortTask && task is not EscortTask && _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce escort)
                escort.Mission = null;
            // ((Rework B2) And a capital group covering a landing its Follow mission: CoverLandingTask.)
            if (ai.TaskOf(task.MoverId) is CoverLandingTask && _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce cover && cover.Mission?.Kind == MissionKind.Follow)
                cover.Mission = null;
            ai.Tasks.RemoveAll(t => t.MoverId != 0 && t.MoverId == task.MoverId);
            task.Id = _state.NextId();
            task.Since = _state.Now;
            ai.Tasks.Add(task);
            return true;
        }

        // --- The game master's gate (Rework P3) ---------------------

        // ((Rework P3: "The commander may not send more than the band's top times ours into a region (a gate where it assigns its attacking tasks;
        // homeward orders and the defence within 100 nm of its own bases always pass)") Whether `group` may be sent against something of the
        // player's at `target` (a chase, a raid, a lane raid or barrier, a blockade, a search for one of his boats): always for the player's
        // commanders (ForPlayer), a side the game master doesn't run for, before its takeover, and within DefendingNm of a base of its own; else
        // the rhythm's (Rhythm.Allows: the region's top, Back's quiet). `asw`: a whole ASW group or hunter at one of his boats (it may
        // pass the share a little). `commit`: the group counted in the region from now on (at the assignment).
        // ((Rework P4, D3) `rescue`: a fresh group sent at the chaser of a beaten group of the side passes Back's quiet: Rhythm.Allows.)
        // ((1.0.1 package 7, the far-sea rule, M2: no sub spam in the Atlantic) `lane`: a lane raid's or a blockade's box
        // (RaidTrunks, Blockade): a box far from the side's ports is taken only on the days its far-sea roll allows (Rhythm.FarRoll: a quarter of
        // the days at 1,200 nm and beyond, never none), its own defence excepted. (The submarine barriers are scaled by their count instead:
        // PatrolLanes.)
        // ((1.0.1, game master takeover, package 1) `defence`: Defend's chase of a group of his within DefendingNm of a
        // base of the side. On a side the game master owns (Rhythm.OwnsSide) only that passes within DefendingNm: every other send there (a share
        // chase, a hunt, a raid) is the rhythm's like anywhere else. On any other side the defence ring passes everything, as before.
        private bool Paced(SideAiState ai, TaskForce group, GeoPoint target, bool asw = false, bool commit = false, bool rescue = false, bool lane = false, bool defence = false)
        {
            // ((Rework P8, package H) A held side never reaches here: its round (CommanderHold.HeldRound) runs nothing that sends at
            // him, so the gate has no held clause of its own.)
            if (ForPlayer || ai == null || !ai.TakenOver || !Cast.GameMasterSide(_state, ai.SideId))
                return true;
            // ((Rework P8, package W2: enemy fleets wait in port or hold short of a typhoon, enemy carriers keep out of seas that close
            // their decks) Not into the weather, the defence of its own bases included: it waits where it is for the next plan (CommanderStorms;
            // only where the orders carry a weather model, StormRulesRun).)
            if (StormRulesRun(ai) && StormOnTheWay(group, target) != null)
                return false;
            if (!_paceSpots.TryGetValue((target.Lat, target.Lon), out var spot))
                _paceSpots[(target.Lat, target.Lon)] = spot = (Rhythm.RegionKey(_state, target), OwnBaseWithin(ai.SideId, target, DefendingNm));
            if (spot.Defence && (defence || !Rhythm.OwnsSide(_state, ai.SideId)))
                return true;
            // ((S2) Not where his groups are counted in that region: the scaled top there already holds it.)
            if (lane && !Rhythm.HisCountedAt(_state, ai, target) && !Rhythm.FarRoll(_state, ai.SideId, target, "lane"))
                return false;
            return Rhythm.Allows(_state, ai, spot.Region, Strength(group), group.Id, asw, commit, rescue);
        }

        // ((Subs need to face much larger threats than a PT boat: patrol and coastal templates never
        // count as the answer to a submarine, and the gate lets the commander's own ASW groups go by the same rule) Whether `t` may hunt one of
        // his boats (Hunt, HuntLeads, HuntOnSegment): a group with a ship of the ASW role; for the game master's side from its takeover on (the
        // gate's own condition: Paced), only a whole ASW group or a hunter submarine group (Rhythm.AnswersSubmarine on its template; its kind
        // ASW where it has none), never patrol craft.
        private bool SubHunter(SideAiState ai, TaskForce t)
        {
            if (ForPlayer || ai == null || !ai.TakenOver || !Cast.GameMasterSide(_state, ai.SideId))
                return t.Ships.Any(s => _catalog.Ship(s.UnitIni).HasRole("ASW"));
            if (PatrolCraft(t))
                return false;
            return GroupTemplates.Templated(_state, t.SideId) && GroupTemplates.TemplateOf(_state, _catalog, t) is GroupTemplateDefinition template
                ? Rhythm.AnswersSubmarine(template)
                : KindOf(t) == GroupKind.Asw && t.Ships.Any(s => _catalog.Ship(s.UnitIni).HasRole("ASW"));
        }

        // (The round's places asked of the gate: their region and whether they are its bases' defence. Cleared each round: PlanRound.)
        private readonly Dictionary<(double, double), (string Region, bool Defence)> _paceSpots = new Dictionary<(double, double), (string, bool)>();

        private bool OwnBaseWithin(string sideId, GeoPoint p, double nm)
        {
            foreach (BaseDefinition b in _state.Definition.bases)
                if (_state.OwnerOf(b.id) == sideId && GeoPoint.DistanceNm(_state.Position(b), p) <= nm)
                    return true;
            return false;
        }

        // (Rework P3) The game master's arrivals placed for a region against a group of his (Arrival.TargetId: Rhythm), sent at it when free: a
        // chase through the gate (its region's top), once. One at a submarine of his searches a box near it (R3; the quiet boats: a chase on a
        // boat only once its units hold it), one whose target is gone or in port is let be.
        internal void SendArrivals(SideView view, SideAiState ai)
        {
            if (ForPlayer || !ai.TakenOver || !Cast.GameMasterSide(_state, ai.SideId))
                return;
            foreach (Arrival arrival in ai.Arrivals)
            {
                if (arrival.Sent || arrival.GroupId == 0 || arrival.TargetId == 0 || arrival.Purpose is not (ArrivalPurpose.Everyday or ArrivalPurpose.Peak))
                    continue;
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == arrival.GroupId);
                if (group == null || !(_state.Mover(arrival.TargetId) is TaskForce target) || !target.AtSea)
                {
                    arrival.Sent = true;
                    continue;
                }
                if (!Free(ai, group, itsArrival: true))
                {
                    // (Taken for other work this round, Defend's: sent.)
                    arrival.Sent = ai.TaskOf(group.Id) != null && !(ai.TaskOf(group.Id) is StationTask);
                    continue;
                }
                // ((R3: an arrival drawn against one of his boats gets a task) A search box near the boat by chance
                // (SearchNear: a seeded offset, never on it), through the hunt's own box (LaneTask.Hunt keyed by the boat, as HuntLeads gives); the
                // chase on its true position only once its units hold it (Hunt, near the box). Not counted until the box is given (R10).
                GeoPoint aim = Submarines(target) ? SearchNear(ai, arrival, target.Position) : target.Position;
                // ((R9: SendArrivals checks what any sortie checks) It can sail there and back on what it has, patrol
                // craft not past their coast, a chase on the patrol craft's leash.)
                if (!CanReach(view, group, aim) || FarFromHome(group, aim, Submarines(target) ? HuntBoxNm : 0))
                    continue;
                if (Submarines(target))
                {
                    if (!Paced(ai, group, aim, asw: true))
                        continue;
                    if (AssignBox(ai, group, LaneTask.Hunt, target.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), "a submarine", aim,
                                  GeoPoint.BearingDeg(group.Position, aim), HuntBoxNm, HuntHours) == null)
                        continue;
                    Paced(ai, group, aim, asw: true, commit: true);
                    arrival.Sent = true;
                    BoatTaken(ai, group);
                    continue;
                }
                // ((R10) Counted only once the chase is really given: Assign gives nothing to a deaf submarine group.)
                if (!Paced(ai, group, target.Position))
                    continue;
                // ((Rework P4, C2, C7) An arm of a timed attack: once that attack is over or released, it is not sent at him (never one by one).)
                TimedAttack attack = arrival.AttackId != 0 ? Rhythm.AttackOf(ai, arrival.AttackId) : null;
                if (arrival.AttackId != 0 && !Rhythm.Forming(attack))
                {
                    arrival.Sent = true;
                    continue;
                }
                // ((Rework P4, B1) One drawn to wait ahead of him (Arrival.WaitAt) and placed there waits, until his reckoned time there plus
                // Rhythm.AmbushOverHours, unless its wait has ended already (Rhythm.WaitEnds); placed elsewhere, or ended, a plain chase, its
                // ambush ended (his slot stays used).)
                InterceptTask chase = Leashed(new InterceptTask { MoverId = group.Id, TargetId = target.Id, Why = "intercepting the enemy" }, group);
                Ambush ambush = arrival.WaitAt != null ? Rhythm.AmbushOfArrival(ai, arrival.Id) : null;
                string ended = null;
                if (ambush != null && arrival.WaitAt is GeoPoint wait)
                {
                    chase.WaitAt = wait;
                    chase.WaitUntil = ambush.Until;
                    ended = ambush.TurnedAt != default ? ambush.Why ?? "ended"
                        : GeoPoint.DistanceNm(group.Position, wait) > Rhythm.WaitPlacedNm ? "placed elsewhere" : Rhythm.WaitEnds(_state, chase, target);
                    if (ended != null)
                    {
                        chase.WaitAt = null;
                        chase.WaitUntil = default;
                    }
                }
                // ((Rework P4, C2, C3) Its arm: the submarine waiting ahead (its wait ended, no arm), a surface group holding its ring (no bearing to
                // be had, a plain chase).)
                if (attack != null)
                {
                    bool arm = chase.WaitAt != null
                               || !Submarines(group) && _rhythm != null
                               && _rhythm.Hold(target, group, chase, Rhythm.ArmTasks(ai, attack).Where(t => t.HoldBearing != null).Select(t => t.HoldBearing.Value).ToList()) != null;
                    chase.AttackId = arm ? attack.Id : 0;
                }
                // ((Rework P) Its old task and course dropped only once the chase is given (a wait point beyond its navy's home waters
                // refused: it keeps them), as AssignBox does.)
                if (!Assign(ai, chase) || ai.TaskOf(group.Id) is not InterceptTask { TargetId: var chased } || chased != target.Id)
                    continue;
                Drop(group);
                Paced(ai, group, target.Position, commit: true);
                arrival.Sent = true;
                BoatTaken(ai, group);
                if (attack != null && chase.AttackId != 0 && chase.WaitAt != null)
                    attack.SubArm = group.Id;
                if (ambush != null)
                {
                    ambush.GroupId = group.Id;
                    if (ended != null)
                        Rhythm.Turned(ambush, _state.Now, ended);
                    else
                        ambush.Waiting = _state.Now;
                }
            }
        }

        // ((Rework P4, B2: it becomes a chase) At each plan, its groups waiting ahead of him (InterceptTask.WaitAt) whose wait has
        // ended (Rhythm.WaitEnds: he turned, slowed, entered port, or it ran out) become plain chases; never set waiting again. Only the game
        // master's: the player's commanders never wait.)
        private void Waits(SideAiState ai)
        {
            if (ForPlayer)
                return;
            bool runs = _rhythm != null && Rhythm.RunsFor(_state, ai.SideId);
            foreach (InterceptTask chase in ai.Tasks.OfType<InterceptTask>().Where(c => c.WaitAt != null && !c.Homeward).ToList())
            {
                // ((P4, the common rule: a P4 record whose window runs out in the quiet is dropped)
                // In Back's quiet where he is, an ambush (not a timed attack's arm: TimedAttacks ends those) gives up: its group's chase ends
                // where it is (to station or home at the commander's next look, as C7 ends an attack's arms), never a chase heading for him.)
                if (runs && chase.AttackId == 0 && _state.Mover(chase.TargetId) is TaskForce quietHis && quietHis.AtSea
                    && Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, quietHis.Position)))
                {
                    ai.Tasks.Remove(chase);
                    Rhythm.Turned(Rhythm.AmbushOfGroup(ai, chase.MoverId), _state.Now, "the quiet");
                    if (_state.TaskForces.FirstOrDefault(t => t.Id == chase.MoverId) is TaskForce waiting && waiting.AtSea)
                    {
                        waiting.Route.Clear();
                        waiting.DestinationPortId = null;
                        // (Its job done as an attack's arm's is (Rhythm.End): it leaves his track at the next plan.)
                        Rhythm.MarkJobDone(_state, ai, waiting, chase.TargetId);
                    }
                    continue;
                }
                if (Rhythm.WaitEnds(_state, chase, _state.Mover(chase.TargetId) as TaskForce) is string why)
                {
                    chase.BecomeChase(_state, _state.TaskForces.FirstOrDefault(t => t.Id == chase.MoverId));
                    Rhythm.Turned(Rhythm.AmbushOfGroup(ai, chase.MoverId), _state.Now, why);
                }
            }
        }

        // ((Rework P4, B1: also plans in port, once a day per group; the counter share) Where `group`, sent at
        // `his` by the share, waits ahead of him instead of chasing: his slot free, his route stood, not in Back's quiet (common), and on the
        // ambush's roll at the Counter share (Rhythm.AmbushRoll, by his task force, the group and the minute; (P9) at a group of his
        // command in Career his task force and the minute only: Rhythm.FreeAmbushBy; B5's way out needs none), the
        // nearest of Rhythm.WaitPoints it can sail to; a submarine none while P5's hidden boat met him lately (B4). Null: it chases.)
        // ((P9) `rolls`: the ambush rolls made at `his` in this plan so far, so that each free group sent at
        // a group of his command has its own roll (Rhythm.FreeAmbushBy's `n`); it moves only when a roll is really made.)
        // ((Rework P8, package T2 (a)) `fired`: a roll already fired decided it (a careful admiral's attack roll turned into waiting ahead): no
        // ambush roll of its own, as B5's way out.)
        private Rhythm.AheadPoint? AmbushFor(SideView view, SideAiState ai, string region, TaskForce his, TaskForce group, bool wayOut, ref int rolls, bool fired = false)
        {
            if (_rhythm == null || ForPlayer || Rhythm.Quiet(_state, ai, region) || !_rhythm.SlotFree(ai, his) || !_rhythm.Ahead(ai, his).Any(p => p.Nm >= Rhythm.AmbushAheadNm)
                || Submarines(group) && _rhythm.SubmarineBarred(ai.Rhythm, his))
                return null;
            if (!wayOut && !fired && !Rhythm.AmbushRoll(_state, ai.SideId, his.Id, Rhythm.FreeAmbushBy(ai.Rhythm, his.Id, group.Id, ++rolls), Rhythm.Of(_state).Counter))
                return null;
            // ((Rework P8, package W4) Under fog or rain first: Rhythm.CoverFirst.)
            foreach (Rhythm.AheadPoint p in _rhythm.CoverFirst(_rhythm.WaitPoints(ai.SideId, ai, his, group)))
                if (CanReach(view, group, p.At))
                    return p;
            return null;
        }

        // ((R3) Where an arrival drawn against one of his boats searches: SearchOffsetNm out from the boat's true place, at least HuntBoxNm / 2, on
        // a bearing and at a distance rolled from the game's seed, the side and the arrival: near it by chance, not centred on it.)
        public const double SearchOffsetNm = 60;

        private GeoPoint SearchNear(SideAiState ai, Arrival arrival, GeoPoint boat)
        {
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{ai.SideId}:search:{Cast.DrawNo(arrival)}"));
            double bearing = rng.NextDouble() * 360, nm = HuntBoxNm / 2 + rng.NextDouble() * (SearchOffsetNm - HuntBoxNm / 2);
            GeoPoint at = GeoPoint.Offset(boat, bearing, nm);
            return _orders.Nav != null && _orders.Nav.TrySnapToSea(at, out GeoPoint sea) ? sea : at;
        }

        // ((Send what it counts; when what it has in reach cannot reach the day's share, one group
        // arrives for the region; react and counter) The game master's free groups sent at a region short of its share: in each region
        // where he is at sea (not in Back's quiet, the peak's region excepted), its free surface groups fit to sail and its free attack submarine
        // groups ((K1a) ShareSends, the rhythm's use's own test) within InterceptReachNm of each of his surface groups
        // there, his strongest first ((K5) in Career his own command's first, every day; at a peak until the peak's part on it is met),
        // nearest first, each a chase through the gate (Paced) and never past that group's own top (R1), until what is sent there reaches the
        // share. What is still short at the next plan gets arrivals (Rhythm.Everyday). A target of submarines is left to the hunt (the quiet
        // boats: a chase on a boat only once its units hold it).
        // ((Rework P4, A3, My calls: "Among the nearest few of its groups already at sea, the one of the counter's kind is sent") One counter roll
        // per group of his it sends at (Rhythm.CounterRoll: the difficulty's Counter share, by his group and the minute): on it, his last move or
        // the table answers (Rhythm.Answer, its extra raid written on the same roll), and of the nearest PreferAmong of `able` within PreferSlack or
        // PreferSlackNm of the nearest, the one of the answer's kind goes first (OfCountersKind); off it, nearest first as built. Every check of
        // the share unchanged. (A5) His most exposed group first on Rhythm.ExposedFirst's roll, the same as the rhythm's Everyday at this plan.)
        private Rhythm _rhythm;

        // ((Rebalance trial: capitals and peaks should be the AI pushing back; 800 reduced to 500 nm) Once a peak, at
        // its first plan: a capital group of the side lying in a port within Rhythm.PeakCapitalPortNm of his strongest surface group at sea in
        // the peak's region, fit to sail (SortieKind: its escorts with it), free, not beaten, able to sail there and back, sails at it, the
        // nearest first; counted there like any send, whatever its strength. A landing's feint whose distraction is over may be taken. None
        // there: the rhythm brings one in at its next round (Rhythm.PeakCapital, which waits for Peak.PortLooked).)
        private void PeakCapitalFromPort(SideView view, SideAiState ai, RegionPace p)
        {
            if (!Rhythm.PeakCapitalOn || !(Rhythm.PeakUnderWay(_state, ai) is Peak peak) || peak.PortLooked)
                return;
            peak.PortLooked = true;
            if (peak.CapitalSent || Rhythm.OfSubmarines(p))
                return;
            if (!(Rhythm.InOrder(p, submarines: false, mineFirst: p.MineTop > 0).FirstOrDefault() is HisGroup his) || !(_state.Mover(his.Id) is TaskForce target) || !target.AtSea
                || Submarines(target))
                return;
            TaskForce pick = null;
            double best = double.MaxValue;
            foreach (TaskForce t in Fleet(view))
            {
                // (In port, or already out on its station: Rhythm.CapitalStays.)
                if (t.Ships.Count == 0 || !t.Ships.Any(s => RoleOf(_state, _catalog, s) == ShipRole.Capital) || !SortieKind(_state, _catalog, t))
                    continue;
                double nm = GeoPoint.DistanceNm(t.Position, target.Position);
                if (nm > Rhythm.PeakCapitalPortNm || nm >= best)
                    continue;
                bool feint = _distraction.Contains(t.Id);
                if (feint && ai.Distractions.Any(d => d.GroupIds.Contains(t.Id) && d.Outcome == null))
                    continue;
                if (feint)
                    _distraction.Remove(t.Id);
                bool free = Free(ai, t);
                if (feint)
                    _distraction.Add(t.Id);
                if (!free || Beaten(ai, t) || !CanReach(view, t, target.Position))
                    continue;
                pick = t;
                best = nm;
            }
            if (pick == null)
                return;
            if (!Assign(ai, Leashed(new InterceptTask { MoverId = pick.Id, TargetId = target.Id, Why = "the peak's capital group" }, pick)))
                return;
            double strength = Strength(pick);
            p.Committed += strength;
            his.Committed += strength;
            if (his.Mine)
                p.CommittedMine += strength;
            peak.Capitals++;
            peak.CapitalSent = true;
        }

        private void SendToShare(SideView view, SideAiState ai)
        {
            if (ForPlayer || !ai.TakenOver || !Cast.GameMasterSide(_state, ai.SideId) || !Rhythm.Paced(_state))
                return;
            RhythmState r = ai.Rhythm;
            List<TaskForce> fleet = null;
            HashSet<int> sendable = null;
            // ((R1) What this plan has already sent at each of his groups before now (Defend's, an arrival sent: tasks given at this minute, which
            // the rhythm's measure at the round's start could not count) counted at it, an arrival's group excepted (the measure counted it).)
            var hisById = r.Pace.Values.SelectMany(p => p.Groups).ToDictionary(g => g.Id);
            var arrived = new HashSet<int>(ai.Arrivals.Where(a => a.GroupId != 0).Select(a => a.GroupId));
            // ((Rework P4, D) Not those this plan's passes before it counted at his group already (_countedAt: the known groups', rescues',
            // cripples' sends, an arm joining an attack).)
            foreach (AiTask task in ai.Tasks)
                if (task.Since == _state.Now && !arrived.Contains(task.MoverId) && !_countedAt.Contains(task.MoverId) && Rhythm.TargetOf(task) is int targetId && hisById.TryGetValue(targetId, out HisGroup at)
                    && _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce sent)
                    at.Committed += Strength(sent);
            foreach (RegionPace p in r.Pace.Values.OrderBy(p => p.Region, StringComparer.Ordinal).ToList())
            {
                bool peak = Rhythm.PeakOn(_state, ai, p.Region);
                if (p.Ours <= 0 || !peak && Rhythm.Quiet(_state, ai, p.Region))
                    continue;
                if (peak)
                    PeakCapitalFromPort(view, ai, p);
                // ((R1: no more than the band's top at ONE group) His surface groups there, his strongest first (at a
                // peak in Career his own command's first, until the peak's part on it is met), each sent at up to its own top (HisGroup.Top: the
                // band's top, or the peak's factor, times its own counted strength), what is left of the share at the next; his boats are left to
                // the hunt, his surface groups get their share all the same.)
                // ((K5: the player's command first) In Career his own command's groups first on every day, never past the band's
                // top for their own strength (his.Top), then the allies'; at a peak on his command its part on it is what they fill (mine).)
                bool peakMine = peak && p.MineTop > 0;
                // (mineFirst changes the order only in Career: HisGroup.Mine is set there alone (Rhythm.Measure).)
                foreach (HisGroup his in Rhythm.InOrder(p, submarines: false, mineFirst: true, exposedFirst: Rhythm.ExposedFirst(_state, ai, ai.SideId, p.Region)).ToList())
                {
                    bool mine = peakMine && his.Mine;
                    bool Met() => mine ? p.CommittedMine >= p.MineTop - 1e-6 : p.Committed >= p.Share - 1e-6;
                    // ((The trade, R3: "the share charged to the area stays the plain move's") What a standing turn's move charged to the region,
                    // his command's part and his group beyond what the plain move would have: taken off once this group of his is done (Charged).)
                    double overRegion = 0, overMine = 0, overHis = 0;
                    if (Met() || his.Room <= 1e-6 || !(_state.Mover(his.Id) is TaskForce target) || !target.AtSea || Submarines(target))
                        continue;
                    fleet ??= Fleet(view);
                    // ((A group that won may attack again only after its next plan and only if still strong
                    // enough) Never patrol craft (not a Grisha pair fed in first, then the next; Defend's coast keeps them), and a group that fought
                    // this one of his lately (Rhythm.FoughtLately) only while its strength is still InterceptShare of his, as Defend's.)
                    double need = InterceptShare * Strength(target);
                    // ((The share also sends the side's free submarine groups) Its free attack submarine
                    // groups too (the test Raid uses: Submarines and not Ballistic), under the same checks: in open ocean every
                    // everyday arrival is a submarine group, sent once by SendArrivals; once that chase ended nothing sent it again,
                    // yet it kept a use within ReachNm of him while its region drew another. A boat is sent only at a surface group of his
                    // (his boats are skipped above: hunters and ASW groups only, SubHunter). Free leaves a deaf boat out; a boat on its
                    // campaign.json standing patrol (a PatrolTask: a barrier the campaign set, as Red Tide's blue SSNs) is left on it.)
                    // ((K1a) What it may send by its kind: ShareSends, the rhythm's use's own test, worked out once a call.)
                    sendable ??= new HashSet<int>(fleet.Where(t => ShareSends(_state, _catalog, ai, t)).Select(t => t.Id));
                    List<TaskForce> able = fleet
                        .Where(t => GeoPoint.DistanceNm(t.Position, target.Position) <= InterceptReachNm
                                    && sendable.Contains(t.Id) && Free(ai, t)
                                    // ((Rebalance trial: "subs should never be part of a peak") No submarine group for a peak's share.)
                                    && !(peak && Rhythm.NoPeakSubmarines && Submarines(t))
                                    && (!Rhythm.FoughtLately(_state, ai, t.Id, target.Id) || Strength(t) >= need)
                                    && !Beaten(ai, t)
                                    && !Evaded(t, target.Id) && !InterceptTask.GaveUp(ai, _state, t.Id, target.Id) && !FarFromHome(t, target.Position)
                                    && CanReach(view, t, target.Position))
                        .OrderBy(t => GeoPoint.DistanceNm(t.Position, target.Position)).ThenBy(t => t.Id).ToList();
                    Rhythm.CounterAnswer answer = null;
                    if (able.Count > 0 && _rhythm != null && Rhythm.CounterRoll(_state, ai.SideId, his.Id, Rhythm.Of(_state).Counter))
                    {
                        // (Written only once something is sent on it: Settled below.)
                        // ((R3/R4 over the whole plan) In the plan where a draw's bold turn formed an attack at
                        // him (Rhythm.StyledInDraw), the plain move's ambush arrival would hold his slot (SetAmbush), so its answer would be
                        // the table's, never B5's way out: asked so (slotHeld), the same answer, lean raid and first group as the plain plan.)
                        bool drawnBold = EnemyStyle.DrawnAttackSends && _rhythm.StyledInDraw(Rhythm.AttackOn(ai, target));
                        answer = _rhythm.Answer(ai.SideId, ai, p.Region, target, commit: false, slotHeld: drawnBold);
                        // ((Rework P4, B5) His carrier's way out: a free attack submarine in reach first, whichever is nearest.)
                        TaskForce FirstFor(Rhythm.CounterAnswer a) => a.WayOut && able.FirstOrDefault(Submarines) is TaskForce boat ? boat
                            : Prefer(able, t => OfCountersKind(t, a), Near(t => GeoPoint.DistanceNm(t.Position, target.Position)));
                        TaskForce first = FirstFor(answer);
                        // ((T, the guard: EnemyStyle.Stands) An answer a style turned (a submariner's boat, the raid-or-boat coin) changes
                        // only which group goes first. It stands where that cannot change a count: the same group first, or no timed attack at him
                        // that this order would feed (none forming, its roll not firing now) and no group here that could wait ahead of him (so no
                        // ambush hangs on the order). Else the answer without the style, as with the styles off.)
                        if (answer.Style != EnemyStyle.Kind.None && answer.Plain != null)
                        {
                            TaskForce plainFirst = FirstFor(answer.Plain);
                            // ((The guard) An attack forming at him or its roll firing now sends arms, not the
                            // plain chases worked out below (Sends, the records and the raid), whatever the order: the styled answer refused
                            // there, the same group first or not. AnswerAttackGuarded off: as before, the same group first stood.)
                            bool attackHere = Rhythm.AttackOn(ai, target) != null
                                              || !peak && his.Committed <= 1e-6 && !Rhythm.Surprised(_state, ai, target) && Rhythm.AttackRoll(_state, ai.SideId, target.Id, Rhythm.Of(_state).Counter);
                            // ((Merge of P8 into P9) Under his own numbering (Rhythm.FreeAmbushBy) a roll belongs to a place in the order,
                            // which the styled answer changes: every group asked against every number a real roll could get, with counters of
                            // its own, never moving the loop's. Outside his command (g<id>) the same answer as one ask each.)
                            bool AnyMayWait() =>
                                able.Any(g => Enumerable.Range(0, able.Count).Any(k => { int n = k; return AmbushFor(view, ai, p.Region, target, g, false, ref n) != null; }));
                            bool certain = EnemyStyle.AnswerAttackGuarded
                                ? !attackHere && (first == plainFirst || !AnyMayWait())
                                : first == plainFirst || !attackHere && !AnyMayWait();
                            // ((The trade) The plain chases below worked out over both orders by the loop's own gates (Met, MayGo, Assign's
                            // refusals): the turn stands where both moves are really made (something sent each way) and trade one for one
                            // (EnemyStyle.Move.Same): about the same strength at him, the same records left for the next plan (his last move
                            // struck off or not), the raid (granted on a send: Settle) one more or fewer only with the coin's boat traded. The same
                            // groups sent: only the order differs (R5, told as order only). Standing with other groups, the region and his group
                            // are charged what the plain move would have charged (Charge).)
                            Sent plainSent = Sends(Reordered(plainFirst), untilMet: true);
                            Sent styledSent = Sends(Reordered(first), untilMet: true);
                            certain = certain && plainSent.Went.Count > 0 && styledSent.Went.Count > 0;
                            EnemyStyle.Move plainMove = SendsMove(plainSent, answer.Plain), styledMove = SendsMove(styledSent, answer);
                            bool sameGroups = SameGroups(plainSent.Went, styledSent.Went);
                            // (Nothing sent either way: no move to trade and the answer settles nothing, so the plain answer, no turn told.)
                            bool nothing = plainSent.Went.Count == 0 && styledSent.Went.Count == 0;
                            if (nothing || !EnemyStyle.Stands(ai.SideId, answer.Style, plainMove, styledMove, certain, answer.StyleWhat, answer.StyleKey, orderOnly: sameGroups))
                            {
                                answer = answer.Plain;
                                first = plainFirst;
                            }
                            else
                                Charge(plainSent, styledSent);
                        }
                        if (first != able[0])
                        {
                            able.Remove(first);
                            able.Insert(0, first);
                        }
                    }
                    // ((1.0.1, game master takeover, package 6: EnemyStyle's own rule "no number moves") Its
                    // commanders' styles (StyleRank: bold first, careful last and under its fighters) turn only which group goes first, and only where
                    // that cannot move a number: no counter answer settled the order (the styled answers have their own guard above), no timed attack
                    // at him that the order would feed (none forming, its roll not firing now), no group here that could wait ahead of him (no ambush
                    // hangs on the order), and the send loop sending as many groups in the styled order as in the plain one (Sends, by its own gates).
                    // Else the plain order, as with the styles off.
                    if (answer == null && EnemyStyle.Enabled && OwnsRound(ai) && able.Count > 1 && Rhythm.AttackOn(ai, target) == null
                        && !(!peak && his.Committed <= 1e-6 && !Rhythm.Surprised(_state, ai, target) && Rhythm.AttackRoll(_state, ai.SideId, target.Id, Rhythm.Of(_state).Counter)))
                    {
                        List<TaskForce> styled = StyleRank(view, ai, able, t => GeoPoint.DistanceNm(t.Position, target.Position), target.Position);
                        bool MayWaitAhead() =>
                            able.Any(g => Enumerable.Range(0, able.Count).Any(k => { int n = k; return AmbushFor(view, ai, p.Region, target, g, false, ref n) != null; }));
                        if (!styled.SequenceEqual(able) && !MayWaitAhead() && Sends(styled, untilMet: true).Went.Count == Sends(able, untilMet: true).Went.Count)
                            able = styled;
                    }
                    bool wayOut = answer?.WayOut == true;
                    // ((The extra raid and his last move written only on a send made) The answer
                    // settled with the groups sent at him now, of its kind or not.)
                    void Settle(IEnumerable<TaskForce> sent)
                    {
                        List<TaskForce> made = sent.ToList();
                        if (answer != null && made.Count > 0)
                            _rhythm.Settle(ai, answer, ofItsKind: made.Any(t => OfCountersKind(t, answer)));
                    }
                    // The send loop's gates for `g` as things stand: (R1) never past his group's own top (a smaller group of the side may
                    // still fit); nor the region's top, also at a group of his near its bases, where the gate lets the defence by uncounted
                    // (what the share sends is the rhythm's, not the defence's); and the pace (Paced, the weather's hold in it).
                    bool MayGo(TaskForce g)
                    {
                        bool inRegion = r.CommittedIn.TryGetValue(g.Id, out string where) && where == p.Region;
                        double s = Strength(g);
                        return his.Committed + s <= his.Top + 1e-6 && (inRegion || p.Committed + s <= p.Top + 1e-6) && Paced(ai, g, target.Position);
                    }
                    // ((T, the guard on the share's sends) The groups the loop below (or
                    // SendArms, `untilMet` false) would send over `order` as things stand, by its own gates (Met, MayGo, Assign's refusals on
                    // `task`'s order, a plain chase by default), counted as it counts them; nothing kept: the counts put back. Waits are not
                    // worked out here: the callers make sure none hangs on the order.)
                    // ((The trade) With what each send charged to the region, his command's part and his group.)
                    Sent Sends(IEnumerable<TaskForce> order, bool untilMet, Func<TaskForce, AiTask> task = null)
                    {
                        double pc = p.Committed, pm = p.CommittedMine, hc = his.Committed;
                        var sent = new Sent();
                        try
                        {
                            foreach (TaskForce g in order)
                            {
                                if (untilMet && Met())
                                    break;
                                if (sent.Went.Contains(g) || !MayGo(g))
                                    continue;
                                AiTask probe = task?.Invoke(g) ?? Leashed(new InterceptTask { MoverId = g.Id, TargetId = target.Id, Why = "intercepting the enemy" }, g);
                                if (!AssignAllowed(ai, probe))
                                    continue;
                                double s = Strength(g);
                                if (!(r.CommittedIn.TryGetValue(g.Id, out string was) && was == p.Region))
                                    p.Committed += s;
                                if (mine)
                                    p.CommittedMine += s;
                                his.Committed += s;
                                sent.Went.Add(g);
                            }
                            sent.Region = p.Committed - pc;
                            sent.Mine = p.CommittedMine - pm;
                            sent.His = his.Committed - hc;
                        }
                        finally
                        {
                            p.Committed = pc;
                            p.CommittedMine = pm;
                            his.Committed = hc;
                        }
                        return sent;
                    }
                    List<TaskForce> Reordered(TaskForce goesFirst) => goesFirst == null ? able : new[] { goesFirst }.Concat(able.Where(g => g != goesFirst)).ToList();
                    bool SameGroups(List<TaskForce> a, List<TaskForce> b) => a.Count == b.Count && !a.Except(b).Any();
                    bool Strikes(Rhythm.CounterAnswer a, List<TaskForce> went) => a?.MoveKey != null && went.Count > 0 && (a.Kind == null || went.Any(t => OfCountersKind(t, a)));
                    // ((The trade) What a send makes for the guard: its groups' strength and boats, his last move struck off or not, the answer's
                    // raid granted on any send (Settle), `move` (an attack with its raid, an ambush) added.)
                    EnemyStyle.Move SendsMove(Sent sent, Rhythm.CounterAnswer a, EnemyStyle.Move move = default)
                    {
                        move.Strength = sent.Went.Sum(Strength);
                        move.Boats = sent.Went.Count(Submarines);
                        move.Struck = Strikes(a, sent.Went) ? 1 : 0;
                        if (a?.RaidRegion != null && sent.Went.Count > 0)
                            move.Raids++;
                        return move;
                    }
                    // ((The trade, R3) A standing turn's move charges what the plain move would have (EnemyStyle.ChargePlain); taken off at the end.)
                    void Charge(Sent plainSends, Sent styledSends)
                    {
                        if (!EnemyStyle.ChargePlain)
                            return;
                        overRegion += styledSends.Region - plainSends.Region;
                        overMine += styledSends.Mine - plainSends.Mine;
                        overHis += styledSends.His - plainSends.His;
                    }
                    void Charged()
                    {
                        p.Committed = Math.Max(0, p.Committed - overRegion);
                        p.CommittedMine = Math.Max(0, p.CommittedMine - overMine);
                        his.Committed = Math.Max(0, his.Committed - overHis);
                        overRegion = overMine = overHis = 0;
                    }
                    List<TaskForce> ArmsSent(TimedAttack attack, IEnumerable<TaskForce> tried) =>
                        tried.Where(g => ai.TaskOf(g.Id) is InterceptTask { AttackId: var id } && id == attack.Id).ToList();
                    // ((Rework P4, C1 and C2: peaks + some days) A timed attack at him: while one forms, what is sent at him
                    // goes as its arms (room permitting), nothing else while it lasts. With none and nothing committed at him yet, outside a peak
                    // (whose attack the rhythm forms: Rhythm.PeakAttack), the attack's roll at the Counter share, before the ambush's: on it, an
                    // attack where two arms can be had (the raid counting), else plain chases (no ambush: the roll was the attack's).)
                    bool attackRolled = false;
                    // ((Rework P8, package T2 (a)) A careful admiral of the area: the attack roll fired, its arms wait ahead instead.)
                    bool waitInstead = false, chasesOnly = false;
                    // ((Merge of P8 into P9) The fired calls below make no roll: this counter never moves.)
                    int noRolls = 0;
                    if (_rhythm != null)
                    {
                        TimedAttack attack = Rhythm.AttackOn(ai, target);
                        // ((Rework P6, D6) Not on a task force that met its day's surprise.)
                        if (attack == null && !peak && his.Committed <= 1e-6 && able.Count > 0 && !Rhythm.Surprised(_state, ai, target)
                            && Rhythm.AttackRoll(_state, ai.SideId, target.Id, Rhythm.Of(_state).Counter))
                        {
                            attackRolled = true;
                            bool raid = _rhythm.RaidToBeHad(ai.SideId, ai, target);
                            // (Its submarine arm may be a boat off its standing patrol: PatrolBoats, after the free groups.)
                            var arms = ArmsFor(view, ai, p, his, target, able.Concat(PatrolBoats(view, ai, target, fleet)).ToList(), null, Rhythm.AttackArmsMost - (raid ? 1 : 0));
                            // ((Rework P8, package T2 (a): "a Careful man turns a timed attack into waiting ahead") The attack that would form, with the
                            // area's admiral careful (no group acts yet: EnemyStyle's area) and an ambush to be set by one of these groups (AmbushFor
                            // with the roll that fired): its groups go below, the first that can waits ahead on his slot (the ambush move), the rest
                            // chase. No ambush to be set: the attack, as today.)
                            // ((T) Whose style: the group that would wait (the first able group the send loop below lets go, by the
                            // loop's own gates, that can set the ambush), so a big group acts in its own commander's style, anything else in the
                            // area's; it goes first in the loop, so it is the one that waits. None that can: the attack, as today (never no move).)
                            // ((T) The cheap question first: the search only where some able group would act
                            // careful (its own commander's style or the area's), so no other attack pays for it.)
                            TaskForce waiter = arms.Count + (raid ? 1 : 0) >= 2 && EnemyStyle.Enabled && !Met()
                                               && able.Any(g => EnemyStyle.Of(_state, _catalog, ai.SideId, p.Region, g) == EnemyStyle.Kind.Careful)
                                ? able.FirstOrDefault(g => MayGo(g) && AmbushFor(view, ai, p.Region, target, g, false, ref noRolls, fired: true) != null) : null;
                            // ((The trade: "Careful waits ahead instead of attacking") The attack (one special move, its arms, its raid) traded for
                            // the waiter's wait ahead (one special move) and the chases after it until the share is met: it stands where both are
                            // really made (the attack forms with an arm sent; the wait is given: Assign's own refusals asked first, home waters, the
                            // weather on the way to the wait point; never on B5's way-out answer, whose submarine arrival the attack would never
                            // bring), the groups sent at him are about the same strength and leave the same records (EnemyStyle.Move.Same); the
                            // attack's raid is the one raid fewer the trade carries. The share charged as the attack's (Charge).)
                            Sent armsSent = null, waitSent = null;
                            bool WaitGiven()
                            {
                                if (wayOut || !(AmbushFor(view, ai, p.Region, target, waiter, false, ref noRolls, fired: true) is Rhythm.AheadPoint w))
                                    return false;
                                InterceptTask probe = Leashed(new InterceptTask { MoverId = waiter.Id, TargetId = target.Id, Why = "intercepting the enemy" }, waiter);
                                probe.WaitAt = w.At;
                                if (!AssignAllowed(ai, probe))
                                    return false;
                                armsSent = Sends(arms.Select(x => x.Group), untilMet: false, task: g => arms.First(x => x.Group == g).Chase);
                                waitSent = Sends(Reordered(waiter), untilMet: true, task: g => g == waiter ? probe : null);
                                return armsSent.Went.Count > 0 && waitSent.Went.Contains(waiter);
                            }
                            // (The long run's measure, read before any turn: too few arms for an attack, or the
                            // attack (or a careful wait in its place) with or without a group able to wait ahead (AmbushFor with the roll that
                            // fired, by the loop's gates), asked only while the long run listens.)
                            if (EnemyStyle.Measured != null)
                                EnemyStyle.Measured(ai.SideId, arms.Count + (raid ? 1 : 0) < 2 ? EnemyStyle.AttackRolledFewArms
                                                        : able.Any(g => MayGo(g) && AmbushFor(view, ai, p.Region, target, g, false, ref noRolls, fired: true) != null) ? EnemyStyle.AttackFormedWaitAhead
                                                        : EnemyStyle.AttackFormedNoWaitAhead,
                                                    $"share:{target.Id}:{_state.Now:yyyyMMddHHmm}");
                            bool careful = waiter != null && EnemyStyle.Of(_state, _catalog, ai.SideId, p.Region, waiter) == EnemyStyle.Kind.Careful;
                            bool given = careful && WaitGiven();
                            if (careful
                                && EnemyStyle.Stands(ai.SideId, EnemyStyle.Kind.Careful, given ? SendsMove(armsSent, answer, EnemyStyle.Move.Attack(raid)) : EnemyStyle.Move.Attack(raid),
                                                     given ? SendsMove(waitSent, answer, EnemyStyle.Move.Ambush) : EnemyStyle.Move.Ambush, given,
                                                     "an attack roll waits ahead", $"share:{target.Id}:{_state.Now:yyyyMMddHHmm}"))
                            {
                                waitInstead = true;
                                able.Remove(waiter);
                                able.Insert(0, waiter);
                                if (given)
                                    Charge(armsSent, waitSent);
                            }
                            else if (arms.Count + (raid ? 1 : 0) >= 2)
                            {
                                attack = _rhythm.Form(ai.SideId, ai, target, null, raid);
                                SendArms(ai, p, his, target, attack, mine, hisById, arms);
                                Settle(ArmsSent(attack, arms.Select(x => x.Group)));
                                continue;
                            }
                        }
                        // ((R3 over the whole plan) An attack a draw's bold turn formed at him in this very plan
                        // (Rhythm.StyledInDraw) takes no group of the share as its arm in this plan: the share's sends at him are the plain
                        // move's, the chases its ambush would have been followed by (the loop below, until the share is met, no wait: the
                        // ambush held his slot), so the strength sent at him in the plan is the trade the draw compared. From its next plan on
                        // it takes its arms as any forming attack. DrawnAttackSends off (the tests): its arms now, as before.)
                        else if (attack != null && EnemyStyle.DrawnAttackSends && _rhythm.StyledInDraw(attack))
                            chasesOnly = true;
                        else if (attack != null)
                        {
                            if (Rhythm.Room(ai, attack))
                            {
                                var more = ArmsFor(view, ai, p, his, target, able.Concat(PatrolBoats(view, ai, target, fleet)).ToList(), attack, Rhythm.AttackArmsMost - Rhythm.Arms(ai, attack));
                                SendArms(ai, p, his, target, attack, mine, hisById, more);
                                Settle(ArmsSent(attack, more.Select(x => x.Group)));
                            }
                            continue;
                        }
                    }
                    var sentNow = new List<TaskForce>();
                    int ambushRolls = 0;
                    bool boldFormed = false;
                    foreach (TaskForce group in able)
                    {
                        if (Met())
                            break;
                        bool counted = r.CommittedIn.TryGetValue(group.Id, out string was) && was == p.Region;
                        double before = p.Committed, strength = Strength(group);
                        if (!MayGo(group))
                            continue;
                        // ((R10, as SendArrivals has it) Counted only once the chase is really
                        // given (Assign gives nothing to a deaf submarine group); and a group already counted in the region, sent from another group
                        // of his (a search for one of his boats), is taken off that one's count, as OverTheTop takes it off.)
                        // ((S4, as Rhythm.Leave gives a refused box back) Its route dropped only once the new chase has landed;
                        // refused, its old task given back at its old place in the list.)
                        AiTask had = ai.TaskOf(group.Id);
                        int index = had == null ? -1 : ai.Tasks.IndexOf(had);
                        int? sentAt = Rhythm.TargetOf(had);
                        // ((Rework P4, B1, B5) Waiting ahead of him instead (AmbushFor), counted at him all the same.)
                        InterceptTask chase = Leashed(new InterceptTask { MoverId = group.Id, TargetId = target.Id, Why = "intercepting the enemy" }, group);
                        bool boatWayOut = wayOut && Submarines(group);
                        Rhythm.AheadPoint? wait = attackRolled && !waitInstead || chasesOnly ? null : AmbushFor(view, ai, p.Region, target, group, boatWayOut, ref ambushRolls, fired: waitInstead);
                        // ((Rework P8, package T2 (b): "a Bold one turns an ambush into a timed attack where one can form") The ambush roll fired
                        // for this group (not B5's way out, not (a)'s wait) with its own style bold (a big group's own commander, else the area's
                        // admiral): where a timed attack could form at him now (nothing at him yet, none forming, not a peak, not his day's surprise;
                        // two arms counting the raid), it forms, this group among its arms; else the ambush as today.)
                        if (wait != null && !waitInstead && !boatWayOut && !peak && his.Committed <= 1e-6 && Rhythm.AttackOn(ai, target) == null
                            && !Rhythm.Surprised(_state, ai, target) && EnemyStyle.Of(_state, _catalog, ai.SideId, p.Region, group) == EnemyStyle.Kind.Bold)
                        {
                            bool raid = _rhythm.RaidToBeHad(ai.SideId, ai, target);
                            var arms = ArmsFor(view, ai, p, his, target, able.Concat(PatrolBoats(view, ai, target, fleet)).ToList(), null, Rhythm.AttackArmsMost - (raid ? 1 : 0));
                            // ((The trade: "Bold attacks instead of an ambush") The ambush (this group waiting ahead, one special move, and the
                            // chases after it until the share is met) traded for the attack (one special move: its arms, its raid): it stands where
                            // both are really made (the wait would be given: Assign's own refusals asked first; nothing sent at him before it in
                            // this loop; never on B5's way-out answer, whose step after the ambush the attack would skip; the attack forms with an
                            // arm sent), the groups sent at him are about the same strength and leave the same records (EnemyStyle.Move.Same); the
                            // attack's raid is the one raid more the trade carries. The share charged as the ambush's (Charge).)
                            InterceptTask probe = Leashed(new InterceptTask { MoverId = group.Id, TargetId = target.Id, Why = "intercepting the enemy" }, group);
                            probe.WaitAt = wait.Value.At;
                            bool real = arms.Count + (raid ? 1 : 0) >= 2 && !wayOut && sentNow.Count == 0 && AssignAllowed(ai, probe);
                            Sent ambushSent = real ? Sends(able.SkipWhile(g => g != group), untilMet: true, task: g => g == group ? probe : null) : null;
                            Sent armsSent = real ? Sends(arms.Select(x => x.Group), untilMet: false, task: g => arms.First(x => x.Group == g).Chase) : null;
                            real = real && ambushSent.Went.Contains(group) && armsSent.Went.Count > 0;
                            if (arms.Count + (raid ? 1 : 0) >= 2
                                && EnemyStyle.Stands(ai.SideId, EnemyStyle.Kind.Bold, real ? SendsMove(ambushSent, answer, EnemyStyle.Move.Ambush) : EnemyStyle.Move.Ambush,
                                                     real ? SendsMove(armsSent, answer, EnemyStyle.Move.Attack(raid)) : EnemyStyle.Move.Attack(raid), real,
                                                     "an ambush roll forms an attack", $"share:{target.Id}:{_state.Now:yyyyMMddHHmm}"))
                            {
                                TimedAttack formed = _rhythm.Form(ai.SideId, ai, target, null, raid);
                                SendArms(ai, p, his, target, formed, mine, hisById, arms);
                                Settle(ArmsSent(formed, arms.Select(x => x.Group)));
                                if (real)
                                    Charge(ambushSent, armsSent);
                                boldFormed = true;
                                break;
                            }
                        }
                        if (wait is Rhythm.AheadPoint w)
                        {
                            chase.WaitAt = w.At;
                            chase.WaitUntil = _state.Now.AddHours(w.Hours + Rhythm.AmbushOverHours);
                        }
                        Assign(ai, chase);
                        if (ai.TaskOf(group.Id) is not InterceptTask { TargetId: var chased } || chased != target.Id)
                        {
                            // (Unreachable today: Assign refuses only a deaf boat, which Free leaves out; kept for a refusal Assign may gain.)
                            if (had != null && !ai.Tasks.Contains(had))
                            {
                                ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
                                ai.Tasks.Insert(Math.Min(index, ai.Tasks.Count), had);
                            }
                            continue;
                        }
                        Drop(group);
                        Paced(ai, group, target.Position, commit: true);
                        // (The defence of its own bases passes the gate uncounted: counted here, so that the share still stops the sending.)
                        if (!counted && p.Committed <= before + 1e-9)
                            p.Committed += strength;
                        if (mine)
                            p.CommittedMine += strength;
                        his.Committed += strength;
                        if (counted && sentAt is int old && old != target.Id && hisById.TryGetValue(old, out HisGroup previous))
                            previous.Committed = Math.Max(0, previous.Committed - strength);
                        sentNow.Add(group);
                        if (wait is Rhythm.AheadPoint set)
                        {
                            _rhythm.SetAmbush(ai.SideId, ai, target, set, group.Id, 0, Submarines(group), wayOut && Submarines(group));
                            if (Submarines(group))
                                wayOut = false;
                        }
                    }
                    if (boldFormed)
                    {
                        Charged();
                        continue;
                    }
                    Settle(sentNow);
                    // ((The trade, R3) The share charged as the plain move's, before the way-out step reads it (Met), as it would without the style.)
                    Charged();
                    // ((Rework P4, B5) His carrier's way out with no free submarine set on it: an arrival of the missile submarine kind waiting
                    // ahead on her route, under her top and the region's (Rhythm.WayOutArrival).)
                    // (Not after a draw's bold attack in this plan (chasesOnly): the ambush it traded held his slot.)
                    if (wayOut && !chasesOnly && !Met() && his.Room > 1e-6 && _rhythm.SlotFree(ai, target))
                        _rhythm.WayOutArrival(ai.SideId, ai, p, his);
                }
            }
        }

        // ((P8 package T, the trade) The groups SendToShare's send loop (or SendArms) would send, worked out without sending, and what they would
        // charge to the region, his command's part and his group.)
        private sealed class Sent
        {
            public readonly List<TaskForce> Went = new List<TaskForce>();
            public double Region, Mine, His;
        }

        // ((Rework P4, A3) Whether `t` is of a counter's kind: its template's kind (GroupTemplates.TemplateOf), else its kind by its ships
        // (KindOf); a missile submarine's answer only a template whose missions hold "strike" where the side has one (Rhythm.MissileSubmarine).
        // An answer by weight (no kind) prefers none.)
        private bool OfCountersKind(TaskForce t, Rhythm.CounterAnswer answer)
        {
            if (answer?.Kind == null)
                return false;
            GroupTemplateDefinition template = GroupTemplates.Templated(_state, t.SideId) ? GroupTemplates.TemplateOf(_state, _catalog, t) : null;
            string kind = template?.kind ?? KindOf(t) switch
            {
                GroupKind.Capital => "capital",
                GroupKind.SurfaceAction => "surfaceAction",
                GroupKind.Asw => "asw",
                GroupKind.Patrol => "patrol",
                GroupKind.Submarine => "submarine",
                _ => null,
            };
            if (kind != answer.Kind)
                return false;
            return !answer.MissileSubmarine || template == null || !_rhythm.HasMissileSubmarines(t.SideId) || Rhythm.MissileSubmarine(template);
        }

        // A group's fighting strength: its ships' anti-air, anti-surface and anti-submarine ratings; (0.22: a
        // Kitty Hawk rated 5, so groups of 5 were sent at a carrier group; an air wing rating added) a carrier's in each at
        // least its air wing's, of the aircraft it has aboard (CarrierWings.Rating), as auto-resolve rates it. (0.26, own ratings) Each
        // ship's own three ratings summed (UnitRatings.Hull: its loadout, what it has left, its air group aboard in the same sum), at
        // least 1.
        internal double Strength(TaskForce t) => StrengthOf(_catalog, t);

        // ((Rework P2) The same, with the catalogue given: the game master's measure, AI/Cast.)
        internal static double StrengthOf(IUnitCatalog catalog, TaskForce t) => t.Ships.Sum(s => UnitRatings.Sum(UnitRatings.Hull(catalog, s)));

        // An enemy group's, as far as known: its ships once identified, else a middling ship per contact ((0.26, own ratings)
        // the median warship of its side's catalogue, UnitRatings.UnknownShip; 9 before).
        private double Strength(KnownEnemy enemy) => StrengthOf(_state, _catalog, enemy);

        // ((Rework P9, G) The same with the state and catalogue given: AI/AlliedWar's "clearly outmatched", as his side knows the enemy.)
        internal static double StrengthOf(CampaignState state, IUnitCatalog catalog, KnownEnemy enemy) =>
            enemy.Identified && state.TaskForces.FirstOrDefault(t => t.Id == enemy.MoverId) is TaskForce t ? StrengthOf(catalog, t)
            : enemy.Count * UnitRatings.UnknownShip(state, catalog, state.Mover(enemy.MoverId)?.SideId);

        // An enemy landing force, identified (0.20: an enemy landing force the AI detects becomes a priority
        // target): a group with landing ships, intercepted first and from further out (Defend), struck first (Strike).
        // ((Rework H3) With battalions aboard: landing ships come back empty from a land front are no priority.)
        private bool LandingForce(KnownEnemy e) =>
            e.Identified && _state.TaskForces.FirstOrDefault(t => t.Id == e.MoverId) is TaskForce t && t.Convoy == null && _invasions.Battalions(t) > 0;

        // ((Rework P) A landing force of his heading for the side's land: on its way to take one of the side's ports (Invade), or to a
        // beach (LandBeach: always the enemy's land).
        private bool HeadingForUs(string sideId, int moverId) =>
            _state.TaskForces.FirstOrDefault(t => t.Id == moverId)?.Mission is GroupMission m
            && (m.Kind == MissionKind.Invade && m.BaseId != null && _state.OwnerOf(m.BaseId) == sideId || m.Kind == MissionKind.LandBeach);

        private bool KnownConvoy(KnownEnemy e) => e.Identified && _state.TaskForces.FirstOrDefault(t => t.Id == e.MoverId)?.Convoy != null;

        private double NearestBaseNm(SideView view, GeoPoint p) => view.Bases.Count == 0 ? double.MaxValue : view.Bases.Min(b => GeoPoint.DistanceNm(_state.Position(b), p));

        // --- Reorganising ------------------------------------------------------------------------------------

        // Its groups in port made over by its doctrine (0.20: CommanderGroups, Organise); and its forces move up to the
        // front (ForwardBase).
        private void Reorganise(SideView view, SideAiState ai)
        {
            if ((_state.Now - ai.Reorganised).TotalHours < ReorganiseHours)
                return;
            ai.Reorganised = _state.Now;
            // ((1.0.1, game master takeover, packages 1 and 3) On a side the game master owns, the doctrine only mends (Mend), and
            // nothing moves forward: ForwardBase's re-anchored stations and squadron ferries are among the passes its round never calls.)
            if (OwnsRound(ai))
            {
                Mend(view, ai);
                return;
            }
            Organise(view, ai);
            ForwardBase(view, ai);
        }

        // Supply priorities: High for bases with a known enemy within ThreatNm and where troops wait for a landing,
        // Low for those more than RearNm from any known enemy and enemy base, else Medium.
        // (0.25, audit F55) In its own memory (SideAiState.SupplyPriorities, read for the bases it holds: CampaignState.PriorityOf), not
        // the player's: a base he retakes has his own choice again. (An older save's, written among the player's: dropped there for the
        // bases it holds at its first round, when its own are none yet; his choice for those had been overwritten every round.)
        private void Prioritise(SideView view, SideAiState ai)
        {
            if (ai.SupplyPriorities.Count == 0)
                foreach (BaseDefinition b in view.Bases)
                    _state.SupplyPriorities.Remove(b.id);
            var enemyBases = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) != view.SideId).Select(b => _state.Position(b)).ToList();
            foreach (BaseDefinition b in view.Bases)
                ai.SupplyPriorities[b.id] = PriorityFor(view, b, enemyBases);
        }

        // ((Rework F2b) One base's, the same rule for the player's base commanders: AI/BaseCommand.Settings.)
        internal SupplyPriority PriorityFor(SideView view, BaseDefinition b, List<GeoPoint> enemyBases)
        {
            GeoPoint at = _state.Position(b);
            double enemyNm = view.Enemies.Select(e => GeoPoint.DistanceNm(e.Position, at)).DefaultIfEmpty(double.MaxValue).Min();
            double frontNm = Math.Min(enemyNm, enemyBases.Select(p => GeoPoint.DistanceNm(p, at)).DefaultIfEmpty(double.MaxValue).Min());
            bool staging = _state.GroundUnits.Any(g => g.SideId == view.SideId && g.BaseId == b.id && !g.Embarked);
            return enemyNm <= ThreatNm || staging ? SupplyPriority.High : frontNm > RearNm ? SupplyPriority.Low : SupplyPriority.Medium;
        }

        // Groups at sea with nothing to do: home if they need port (AiTask.NeedsPort: fuel, weapons, damage, long at sea)
        // or carry troops; back on their standing patrol if they have one (a mission took them off it); else on station
        // (StationPoint), free for their next mission (0.17: several missions before going home). Stations follow
        // the threat: one now more than StationMoveNm from where it should be is moved.
        public void Home(SideView view, SideAiState ai, AiContext context)
        {
            // ((Rework P8, package H) A held side's groups at sea go home, never on station: CommanderHold.)
            if (Held(ai))
            {
                SendHeldHome(view, ai);
                return;
            }
            // ((Rework P4, D1) At the plan only: the game master's known groups whose job is done given their next mission first, its
            // shadows moved or ended, its fall-backs ended: CommanderKnown.)
            if (_planning)
                KnownGroups(view, ai);
            // (Not a group defending its base off its port while a landing is about: N12, Invasions.Defends.)
            // (Nor a timed attack's arrival arm not yet sent at him: AttackArrival.)
            foreach (TaskForce idle in Fleet(view).Where(t => t.AtSea && ai.TaskOf(t.Id) == null && !_invasions.Defends(t.Id) && !AttackArrival(ai, t)))
            {
                // (A group that found no way home lately holds on station instead of trying again every round.)
                bool noWayHome = ai.HomeFailed.TryGetValue(idle.Id, out DateTime failed) && (_state.Now - failed).TotalHours < StationTask.HomeRetryHours;
                if ((Landing(idle) || AiTask.NeedsPort(context, idle) != null) && !noWayHome)
                    Assign(ai, new ReturnTask { MoverId = idle.Id });
                else if (StandingPatrol(ai, idle) is PatrolTask patrol)
                    Assign(ai, patrol);
                // (0.24.1, B4) A lone ship (or a capital ship short of escorts) at sea goes home, to join a group: it holds no station.
                else if (Combatant(idle) && !Sortie(idle) && !noWayHome)
                    Assign(ai, new ReturnTask { MoverId = idle.Id });
                // ((1.0.1, game master takeover, package 3: no idle stations 150 nm toward him) On a side the game master
                // owns no station toward him: home, idle (ReturnTask.Idle: the share may still take it), but for one of its arrivals still
                // waiting to be sent or one with no way home lately (KeepsStation: the station as before). Only the game master's shadows follow
                // him (Rhythm.BuildShadows, CommanderKnown).)
                else if (OwnsRound(ai) && !KeepsStation(ai, idle, noWayHome))
                {
                    // ((The extra rule) A boat so sent home is marked until it leaves: SideAiState.IdleBoats.)
                    if (Assign(ai, new ReturnTask { MoverId = idle.Id, Idle = true }) && Submarines(idle))
                        ai.IdleBoats.Add(idle.Id);
                }
                else
                {
                    // (0.22 R4: a patrol group's, its base: it keeps near home.)
                    string anchor = (PatrolCraft(idle) ? BaseOf(idle) : NearestNavalBase(view, idle.Position))?.id;
                    Assign(ai, new StationTask { MoverId = idle.Id, AnchorId = anchor, Point = StationPoint(view, ai, idle, anchor) });
                }
            }
            // (0.22: red's carriers worked from ports that can't replace their aircraft, and stayed hollow) A group
            // in port elsewhere with a carrier short of its wing (AiTask.WingShort), supplied, sails for the nearest depot of its
            // side it can reach, where its wing is made whole ((Rework P2) a supplied one, by the game master: CarrierWings.CanRefillWing).
            // (0.22 R4: a way it deems too dangerous lets it go for another depot) The depot
            // whose way costs least by length and danger (AiTask.DepotFor, RouteDanger); every way too dangerous: it stays where it
            // is, out of reach, its magazine refilled there, and looks again next round.
            foreach (TaskForce hollow in Fleet(view).Where(t => !t.AtSea && Free(ai, t) && !_state.IsDepot(_state.Base(t.PortId)) && AiTask.WingShort(_catalog, t) && CarrierWings.CanRefillWing(_state, _catalog, t)
                                                              && context.Logistics.HoursToSupply(t) <= 0).ToList())
            {
                if (ai.HomeFailed.TryGetValue(hollow.Id, out DateTime tried) && (_state.Now - tried).TotalHours < StationTask.HomeRetryHours)
                    continue;
                if (AiTask.DepotFor(context, hollow) is BaseDefinition depot)
                    Assign(ai, new ReturnTask { MoverId = hollow.Id, PortId = depot.id });
            }
            // (0.25, the audit's F03 and F25 fixes: a group that needed port waited for good in one whose stock
            // of what it lacked was empty, a standing patrol or a landing's escort) A free group in port that still needs port
            // (AiTask.NeedsPort; not for its carrier's wing, above) after LaneTask.FullWaitHours there, where the port can't make good
            // what it lacks (AiTask.MendsHere), sails for a naval base of its side that can do better (AiTask.BetterPort: of its ways
            // home, that port aside, the best that covers more of what it lacks, or for repairs from a lesser port any); none: it looks
            // again StationTask.HomeRetryHours later (SideAiState.HomeFailed). (A standing patrol does the same itself at the step its
            // wait ends, PatrolTask, else sails as it is.) Its way is weighed by length and danger, not by its fuel: a group low on
            // fuel may be sent to a distant port and limp there (its last ship dry: Logistics.LimpKnots), as GoHome may send it.
            foreach (TaskForce stuck in Fleet(view).Where(t => !t.AtSea && Free(ai, t) && AiTask.NeedsPort(context, t) is string why && why != AiTask.WingShortReason
                                                               && AiTask.WaitedInPort(context, t) && !AiTask.MendsHere(context, t)).ToList())
            {
                if (ai.HomeFailed.TryGetValue(stuck.Id, out DateTime tried) && (_state.Now - tried).TotalHours < StationTask.HomeRetryHours)
                    continue;
                BaseDefinition better = AiTask.BetterPort(context, stuck);
                if (better != null)
                    Assign(ai, new ReturnTask { MoverId = stuck.Id, PortId = better.id });
                else
                    ai.HomeFailed[stuck.Id] = _state.Now;
            }
            // ((Package 3) On a side the game master owns, the stations left (KeepsStation's) neither follow him nor are anchored
            // anew at a nearer base.)
            if (OwnsRound(ai))
                return;
            foreach (StationTask station in ai.Tasks.OfType<StationTask>().Where(s => !s.Homeward && !s.FallBack).ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == station.MoverId);
                if (group == null)
                    continue;
                // Its base lost: the nearest one left is its anchor now.
                if (station.AnchorId == null || _state.OwnerOf(station.AnchorId) != view.SideId)
                {
                    station.AnchorId = NearestNavalBase(view, group.Position)?.id;
                    station.Guard = false;
                }
                GeoPoint wanted = StationPoint(view, ai, group, station.AnchorId);
                if (GeoPoint.DistanceNm(wanted, station.Point) > StationMoveNm)
                    station.MoveTo(wanted, group);
            }
        }

        // (0.22 R4: a way it deems too dangerous lets it go for another depot; the spec: "re-
        // evaluate on the way") Its groups on their way home (a return, a station's or a chase's way home, a patrol's resupply; a
        // carrier short of its wing on its way to a depot), each looked at every RouteDanger.RerouteHours (SideAiState.Rerouted,
        // the longest unlooked at first): its way as it sails it (RouteDanger.AsSailed, its route left: no search). Only when its
        // threat has risen RiseThreat since its look before (SideAiState.RouteThreat, the least it has been since) are the others
        // looked for, MaxReroutesPerPlan a round (the rest the next), those that could cost RerouteShare of it at the most (by
        // their straight line: AiTask.DepotWays, HomeWays); one that does, it turns for it (0.22 R4b: on a depot's way
        // past Gauntlet, any depot's way below it, whatever its cost); a depot's way past Gauntlet with no
        // other depot to be had, home to a port of its own instead. (Not a patrol group, which goes home to its own base; nor a
        // landing's regroup, nor a group called in somewhere.)
        internal void Reroute(SideView view, SideAiState ai, AiContext context)
        {
            int searched = 0;
            var homeward = new HashSet<int>();
            foreach (TaskForce group in Fleet(view).Where(t => t.AtSea && t.DestinationPortId != null && t.Route.Count > 0)
                         .OrderBy(t => ai.Rerouted.TryGetValue(t.Id, out DateTime looked) ? looked : DateTime.MinValue).ThenBy(t => t.Id).ToList())
            {
                AiTask task = ai.TaskOf(group.Id);
                bool toDepot = _state.IsDepot(_state.Base(group.DestinationPortId)) && AiTask.WantsDepot(context, group);
                bool going = task is ReturnTask { PortId: null } or StationTask { Homeward: true } or InterceptTask { Homeward: true } or PatrolTask { Resupplying: true }
                             || task is ReturnTask { PortId: string port } && port == group.DestinationPortId && toDepot;
                if (!going || PatrolCraft(group))
                    continue;
                homeward.Add(group.Id);
                if (ai.Rerouted.TryGetValue(group.Id, out DateTime last) && (_state.Now - last).TotalHours < RouteDanger.RerouteHours)
                    continue;
                // ((Audit L03) What its side knows of the enemy: the round's view, the same as a view made now.)
                RouteDanger.Way current = RouteDanger.AsSailed(context, group, _state.Base(group.DestinationPortId), toDepot ? RouteDanger.DepotWeight : RouteDanger.HomeWeight, view.Enemies);
                bool known = ai.RouteThreat.TryGetValue(group.Id, out double was);
                bool gauntlet = toDepot && current.Threat >= RouteDanger.Gauntlet;
                if (!gauntlet && !(known && current.Threat >= was + RouteDanger.RiseThreat))
                {
                    ai.Rerouted[group.Id] = _state.Now;
                    ai.RouteThreat[group.Id] = known ? Math.Min(was, current.Threat) : current.Threat;
                    continue;
                }
                if (searched >= MaxReroutesThisRound)
                    continue;
                searched++;
                ai.Rerouted[group.Id] = _state.Now;
                ai.RouteThreat[group.Id] = current.Threat;
                string from = current.Port.name;
                // (0.22 R4b: a way past the gauntlet took another only a fifth cheaper) On a depot's way past the gauntlet,
                // any other depot's way below it is better, whatever it costs (none of them ruled out by its straight line).
                RouteDanger.Way better = toDepot
                    ? AiTask.DepotWays(context, group, gauntlet ? double.MaxValue : current.Cost, except: group.DestinationPortId).Where(w => w.Threat < RouteDanger.Gauntlet).OrderBy(w => w.Cost).FirstOrDefault()
                    : AiTask.HomeWays(context, group, current.Cost, except: group.DestinationPortId).FirstOrDefault();
                if (better != null && (gauntlet || better.Cost <= RouteDanger.RerouteShare * current.Cost))
                {
                    if (_orders.SetCourse(group, _state.Position(better.Port), append: false) == null && group.DestinationPortId == better.Port.id)
                    {
                        if (task is ReturnTask { PortId: not null } sent)
                            sent.PortId = better.Port.id;
                        ai.RouteThreat[group.Id] = better.Threat;
                        _state.Tell(view.SideId, $"{group.Name} turns for {better.Port.name}: the way to {from} is too dangerous now.", MessageKind.Fleet, MessageLevel.Routine, group.Position, group.Id);
                    }
                }
                else if (gauntlet && better == null
                         && AiTask.HomeWays(context, group, except: group.DestinationPortId).FirstOrDefault() is RouteDanger.Way home
                         && _orders.SetCourse(group, _state.Position(home.Port), append: false) == null && group.DestinationPortId == home.Port.id)
                {
                    if (task is ReturnTask called)
                        called.PortId = home.Port.id;
                    ai.RouteThreat[group.Id] = home.Threat;
                    _state.Tell(view.SideId, $"{group.Name} turns for {home.Port.name}: no depot can be reached safely; it waits there.", MessageKind.Fleet, MessageLevel.Routine, group.Position, group.Id);
                }
            }
            foreach (int gone in ai.RouteThreat.Keys.Where(id => !homeward.Contains(id)).ToList())
                ai.RouteThreat.Remove(gone);
        }

        // (Tests may look again at once: the round's cap.)
        internal int MaxReroutesThisRound = RouteDanger.MaxReroutesPerPlan;

        private BaseDefinition NearestNavalBase(SideView view, GeoPoint p)
        {
            if (_planning && _nearestNaval.TryGetValue((p.Lat, p.Lon), out BaseDefinition kept))
                return kept;
            BaseDefinition nearest = view.Bases.Where(b => b.kind == BaseKind.NavalBase).OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), p)).FirstOrDefault();
            if (_planning)
                _nearestNaval[(p.Lat, p.Lon)] = nearest;
            return nearest;
        }

        // Whether a group can take a mission at `target`: it needs no port (AiTask.NeedsPort: damaged or out of weapons since
        // its last look, say), and can sail there and on to its side's nearest naval base on its fuel above the PortFuel
        // reserve (each ship's, times its endurance: the shortest-legged decides), with ReachMargin for the way round
        // (routes aren't straight lines).
        private bool CanReach(SideView view, TaskForce group, GeoPoint target)
        {
            if (AiTask.NeedsPort(_state, _catalog, group) != null)
                return false;
            // (Only within its navy's home waters, for a group held to them: CommanderHomeWaters.)
            if (!MayGo(view.SideId, group, target))
                return false;
            BaseDefinition home = NearestNavalBase(view, target);
            return Reaches(Spare(group), group.Position, target, home == null ? (GeoPoint?)null : _state.Position(home));
        }

        // ((K1a) CanReach's own sum, shared with the rhythm's use (Rhythm.Use): `spare` (SpareOf) enough to sail from `from` to `target`
        // and on to `home` (its side's nearest naval base to the target; null: none), with ReachMargin for the way round.)
        internal static bool Reaches(double spare, GeoPoint from, GeoPoint target, GeoPoint? home) =>
            spare >= (GeoPoint.DistanceNm(from, target) + (home is GeoPoint h ? GeoPoint.DistanceNm(target, h) : 0)) * ReachMargin;

        // How far its shortest-legged ship can sail on its fuel above the PortFuel reserve (a nuclear one, or one of no endurance, as far as
        // it likes); 0 with no ships. ((Audit M09) Kept for the round: _planning.)
        private double Spare(TaskForce group)
        {
            long ships = _planning ? ShipsKey(group) : 0;
            if (_planning && _spareOf.TryGetValue(group.Id, out var kept) && kept.Ships == ships)
                return kept.Spare;
            double spare = SpareOf(_catalog, group);
            if (_planning)
                _spareOf[group.Id] = (ships, spare);
            return spare;
        }

        internal static double SpareOf(IUnitCatalog catalog, TaskForce group) =>
            group.Ships.Select(s => (Ship: s, Spec: catalog.Ship(s.UnitIni)))
                .Select(x => x.Spec.Nuclear || x.Spec.EnduranceNm <= 0 ? double.PositiveInfinity : (x.Ship.Fuel - AiTask.PortFuel) * x.Spec.EnduranceNm)
                .DefaultIfEmpty(0).Min();

        // Where a group waits between missions: on the likeliest threat's way from the naval base it covers (`anchorId`,
        // kept from one round to the next so its station doesn't jump between bases), toward the nearest enemy warship
        // group known within 2 ThreatNm of that base (for submarines, any group at sea: convoys too), else the nearest
        // enemy base: a surface group StationForwardNm out (at most half-way), submarines SubStationShare of the way (a
        // patrol line off his coast, at most SubStationNm out). Kept two StationNm from other groups' stations (moved
        // abeam), at sea, out of a port's reach. Where it is when its side has no naval base or the enemy none.
        private GeoPoint StationPoint(SideView view, SideAiState ai, TaskForce group, string anchorId)
        {
            BaseDefinition home = anchorId != null ? _state.Base(anchorId) : null;
            if (home == null)
                return group.Position;
            GeoPoint from = _state.Position(home);
            bool submarines = Submarines(group);
            List<GeoPoint> threats = view.Enemies.Where(e => e.Kind == ContactKind.Surface && (submarines || !KnownConvoy(e))
                                                             && GeoPoint.DistanceNm(e.Position, from) <= 2 * ThreatNm)
                .Select(e => e.Position).ToList();
            if (threats.Count == 0)
                threats = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != view.SideId).Select(b => _state.Position(b)).ToList();
            if (threats.Count == 0)
                return group.Position;
            GeoPoint toward = threats.OrderBy(p => GeoPoint.DistanceNm(p, from)).First();
            double nm = GeoPoint.DistanceNm(from, toward), bearing = GeoPoint.BearingDeg(from, toward);
            // (0.22 R4: patrol craft near their base, CoastalOffNm out.)
            double outNm = submarines ? Math.Min(nm * SubStationShare, SubStationNm) : Math.Min(PatrolCraft(group) ? CoastalOffNm : StationForwardNm, nm / 2);
            GeoPoint line = GeoPoint.Offset(from, bearing, outNm), point = line;
            List<GeoPoint> others = ai.Tasks.OfType<StationTask>().Where(s => s.MoverId != group.Id && !s.Homeward).Select(s => s.Point).ToList();
            // (Too near: closer than StationClearNm, less than the spacing, so a station moved a little stays on its side.)
            for (int k = 1; k <= 6 && others.Any(o => GeoPoint.DistanceNm(o, point) < StationClearNm); k++)
                point = GeoPoint.Offset(line, bearing + (k % 2 == 1 ? 90 : -90), 2 * StationTask.StationNm * ((k + 1) / 2));
            if (!_orders.Nav.TrySnapToSea(point, out GeoPoint sea))
                return group.Position;
            return StationTask.NearPort(_state, group.SideId, sea) ? group.Position : sea;
        }

        // Its standing patrol (campaign.json) as a task, if it has one it hasn't given up; else null.
        private PatrolTask StandingPatrol(SideAiState ai, TaskForce group)
        {
            PatrolDefinition patrol = _state.Definition.patrols.FirstOrDefault(p => p.force == group.Name);
            if (patrol == null || ai.GaveUp.Contains(group.Id))
                return null;
            var task = new PatrolTask { MoverId = group.Id };
            task.Points.AddRange(patrol.points.Select(p => new GeoPoint(p[0], p[1])));
            return task;
        }

        // --- Defending -------------------------------------------------------------------------------------

        // (0.25, audit F24: from 6 to 12 h after the player's group was last seen, every hourly round pulled a group out of port for a
        // chase that ended in the same step, sent a light group scouting the old spot and a recon aircraft that turned straight home)
        // A contact it acts on (Defend, Raid, Hunt, Strike): one seen within CampaignAI.LocateHours, the age at which its tasks can no
        // longer place their target (CampaignAI.Locate); older ones are only remembered (stations, defences, priorities). A spotter is
        // sent only at one seen within SpotterFreshHours, so that it can still place it when it gets there.
        // ((Rework A)LocateHours is an aircraft's age: a ship's or a submarine's contact a sixth as old, Contact.MapFactor, as
        // CampaignAI.Locate, 1 h. A spotter is sent at a contact seen within SpotterFreshHours of game time, the same for every kind ("keeps
        // its 1 h"): it flies to where the group is reckoned now, along its course at its map speed, not to its stale fix (AirMission.Spot,
        // CampaignAI.Reckon).)
        public const double SpotterFreshHours = 1;

        internal static bool Fresh(SideView view, KnownEnemy e, double hours = CampaignAI.LocateHours) => (view.Now - e.Seen).TotalHours <= hours / Contact.MapFactor(e.Kind);

        // ((Rework P3: quiet boats and scouts read what its units hold (fresh contacts), not the plan's
        // truth) The units' picture of the enemy: under the truth (Knowledge.Truth) while the sweep runs (Knowledge.SensorsSweep), its units'
        // contacts, by group id; else the view's own enemies (under the fog its contacts, as before; with the fog off everything, as before). Made
        // once a round. What it holds now (Holds): a fresh one (Fresh); under the fog any, as before.
        private List<KnownEnemy> _picture;
        private string _pictureSide;
        private DateTime _pictureAt;

        internal List<KnownEnemy> Picture(SideView view)
        {
            if (view.FogOfWar || !Knowledge.SensorsSweep(_state))
                return view.Enemies;
            if (_picture != null && _pictureSide == view.SideId && _pictureAt == view.Now)
                return _picture;
            // ((1.0.1, game master takeover, package 4) A side whose units sweep thin (Knowledge.Thin): the truth for his surface groups and
            // flights, its units' contacts for his submarine groups (SideView.ThinPicture).)
            if (!ForPlayer && Knowledge.Thin(_state, view.SideId))
            {
                List<KnownEnemy> thin = SideView.ThinPicture(_state, view.SideId, view.Enemies);
                (_picture, _pictureSide, _pictureAt) = (thin, view.SideId, view.Now);
                return thin;
            }
            var held = new List<KnownEnemy>();
            foreach (Contact c in _state.IntelOf(view.SideId).Contacts.Values.OrderBy(c => c.MoverId))
            {
                held.Add(new KnownEnemy
                {
                    MoverId = c.MoverId, Kind = c.Kind, Position = c.Position, Count = c.Count, Identified = c.Identified, Seen = c.LastSeen,
                    UncertaintyNm = c.UncertaintyNm(view.Now),
                });
            }
            (_picture, _pictureSide, _pictureAt) = (held, view.SideId, view.Now);
            return held;
        }

        internal static bool Holds(SideView view, KnownEnemy e) => view.FogOfWar || Fresh(view, e);

        // ((1.0.1, game master takeover, package 1: the defence of its bases kept, within 300 nm, not any distance;
        // the scout ahead dropped) On a side the game master owns (OwnsRound) what is left of the old defence, after the game master's own sends
        // (GameMasterRound): a group of his within DefendingNm of a base of the side (a depot's too: no 300 nm ring, no 500 nm depot ring; those
        // are the share's now), chased past the region's top and never counted (InterceptTask.HomeDefence); his landing force heading for the
        // side's land met by its groups within ThreatNm of the force (not InterceptReachNm), past the top and uncounted as before
        // (AgainstLanding); no light group sweeping ahead (ScoutAhead). Its air raid only at what it still defends: the old 100-300 nm (500 nm
        // for a depot) threats' raid went with them (the day's raids, Strike, still reach his groups at sea). A shadow or an ambush's wait at
        // him (never an attack) does not stand in its way. The home defence ends once he is past ThreatNm of every base
        // of the side (EndFarHomeDefences). On any other side: as before, word for word.)
        private void Defend(SideView view, SideAiState ai)
        {
            bool owned = OwnsRound(ai);
            foreach (KnownEnemy enemy in view.Enemies.Where(e => e.Kind == ContactKind.Surface && !KnownConvoy(e) && Fresh(view, e))
                         .OrderBy(e => LandingForce(e) ? 0 : 1).ThenBy(e => NearestBaseNm(view, e.Position)))
            {
                // (Its depots defended hard, 0.19: further out, with more strength, two groups if need be; within
                // ThreatNm of one, from the air as well.)
                bool depot = NearDepot(view, enemy.Position), landing = LandingForce(enemy);
                // ((Rework P: the defence against his landing force passes at any distance: ships sent against a landing force of his
                // heading for one of its bases are never held by the region's top and are not counted, wherever the force is) Depots and the
                // other threats keep DefendingNm.)
                bool atUs = landing && HeadingForUs(ai.SideId, enemy.MoverId);
                double nm = NearestBaseNm(view, enemy.Position);
                if ((owned ? !atUs && nm > DefendingNm : nm > ThreatNm && !depot && !landing)
                    || ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == enemy.MoverId && !t.Homeward && !(owned && (t.Shadow || t.WaitAt != null))))
                    continue;
                double need = Strength(enemy) * (depot ? DepotInterceptShare : InterceptShare);
                // (0.22 R4: small craft, to free up other red ships: patrol craft only near their base, FarFromHome.)
                // ((Audit M09) The distance first: the cheapest test.)
                List<TaskForce> able = Fleet(view)
                    .Where(t => GeoPoint.DistanceNm(t.Position, enemy.Position) <= (owned && atUs ? ThreatNm : InterceptReachNm) && Sortie(t) && (FreeOrCovering(ai, t) || Guarding(ai, t, enemy.Position))
                                && !Evaded(t, enemy.MoverId) && !InterceptTask.GaveUp(ai, _state, t.Id, enemy.MoverId) && !FarFromHome(t, enemy.Position) && CanReach(view, t, enemy.Position)
                                // ((Rework P3) Under its region's top: the game master's gate, Paced.)
                                && (atUs || Paced(ai, t, enemy.Position, defence: owned)))
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, enemy.Position)).ToList();
                // (A landing force: the strongest at hand if none is strong enough.) ((Rework B3: light mission preference) Of the
                // nearest few strong enough, within the window of the nearest, a group whose template lists "strike": Prefer.)
                // ((1.0.1, game master takeover, package 6) On a side the game master owns, its commanders' styles
                // steer which of the groups strong enough goes (StyleRank), the one group that goes; never the depot's pair nor the landing's
                // strongest, so never how many.)
                List<TaskForce> strong = able.Where(t => Strength(t) >= need).ToList();
                if (owned)
                    strong = StyleRank(view, ai, strong, t => GeoPoint.DistanceNm(t.Position, enemy.Position), enemy.Position);
                TaskForce best = Prefer(strong, InterceptMissions, t => GeoPoint.DistanceNm(t.Position, enemy.Position)) ?? (landing ? able.OrderByDescending(Strength).FirstOrDefault() : null);
                List<TaskForce> sent = best != null ? new List<TaskForce> { best }
                    : depot ? able.Take(2).ToList() is var two && two.Count == 2 && two.Sum(Strength) >= need ? two : new List<TaskForce>() : new List<TaskForce>();
                // ((Rework P8, W) Counted in the region only once given: Assign may refuse a send its gate let by (the weather on
                // the chase's own goal, CommanderStorms.StormHolds), and a refused group is not one sent.)
                var given = new List<TaskForce>();
                foreach (TaskForce group in sent)
                {
                    if (!atUs && !Paced(ai, group, enemy.Position, defence: owned))
                        continue;
                    if (!Assign(ai, Leashed(new InterceptTask { MoverId = group.Id, TargetId = enemy.MoverId, Why = landing ? "intercepting a landing force" : depot ? "defending a depot" : "intercepting a threat to our bases",
                                                                AgainstLanding = atUs && !ForPlayer, HomeDefence = owned && !atUs }, group)))
                        continue;
                    if (!atUs && !owned)
                        Paced(ai, group, enemy.Position, commit: true);
                    given.Add(group);
                }
                sent = given;
                if (!owned && sent.Any(t => t.Ships.Count >= 4))
                    ScoutAhead(view, ai, sent[0].Position, enemy.Position, "the enemy force", enemy.MoverId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                // (0.23: Defend's ordinary threats obey the 4 h side-wide gap and the sizing (landing forces and
                // depot threats are exempt from the gap).)
                if (sent.Count == 0 || landing || depot && view.Bases.Any(b => _state.IsDepot(b) && GeoPoint.DistanceNm(_state.Position(b), enemy.Position) <= ThreatNm))
                    StrikeAt(view, ai, enemy, spaced: !landing && !depot);
            }
        }

        // Enemy aircraft seen (within InterceptLostHours) near its bases or groups at sea and closing on them: fighters
        // scrambled at each flight, as many as it has aircraft (2 to MaxInterceptors), from the nearest field whose
        // fighters reach it; none can: fighters up over the nearest threatened base. Every plan and, between plans,
        // every ReactEveryMinutes (the sensors' sweep: a contact moves no oftener).
        public void React(SideView view, SideAiState ai)
        {
            ai.NextReact = _state.Now.AddMinutes(ReactEveryMinutes);
            List<GeoPoint> guarded = view.Bases.Select(b => _state.Position(b))
                .Concat(view.Own.OfType<TaskForce>().Where(t => t.AtSea).Select(t => t.Position)).ToList();
            List<KnownEnemy> raids = view.Enemies.Where(e => e.Kind == ContactKind.Air && (view.Now - e.Seen).TotalHours <= AirMissionTask.InterceptLostHours).ToList();
            foreach (int gone in ai.RaidSeen.Keys.Where(id => raids.All(r => r.MoverId != id)).ToList())
            {
                ai.RaidSeen.Remove(gone);
                ai.RaidClosing.Remove(gone);
            }
            if (guarded.Count == 0)
                return;
            foreach (KnownEnemy raid in raids)
            {
                // (A transport flight identified within reach is worth intercepting wherever it is going: Airlift.)
                bool closing = Closing(ai, raid, guarded);
                // (Not one on its way home: it makes no contact, a rule of the game.)
                bool transport = raid.Identified && _state.Mover(raid.MoverId) is Flight flight && Airlift.IsTransport(_state.Definition, flight.UnitIni) && !flight.Returning;
                if (!(closing || transport) || guarded.Min(p => GeoPoint.DistanceNm(p, raid.Position)) > InterceptAirNm
                    || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Intercept && t.TargetId == raid.MoverId))
                    continue;
                if (Launch(view, ai, AirRole.AirSuperiority, raid.Position, Math.Max(2, Math.Min(raid.Count, MaxInterceptors)), AirMission.Intercept, raid.MoverId) || !closing)
                    continue;
                BaseDefinition threatened = view.Bases.OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), raid.Position)).FirstOrDefault();
                if (threatened == null || GeoPoint.DistanceNm(_state.Position(threatened), raid.Position) > InterceptAirNm)
                    continue;
                GeoPoint over = _state.Position(threatened);
                if (ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, over) < 50))
                    continue;
                Launch(view, ai, AirRole.AirSuperiority, over, 2, AirMission.Cap, 0);
            }
        }

        // Fighters over a field its transports are flying to by a dangerous way (Airlift: a critical base), unless some
        // are there already; false if none can reach it.
        public bool CoverField(SideView view, SideAiState ai, GeoPoint over) =>
            ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, over) < 50)
            || Launch(view, ai, AirRole.AirSuperiority, over, CoverFighters, AirMission.Cap, 0);

        // A raid closing on what it guards (or holding off it), from two sightings: not known until it has been seen
        // twice; one flying away (a strike on its way home, which no chase would catch) is let go.
        private static bool Closing(SideAiState ai, KnownEnemy raid, List<GeoPoint> guarded)
        {
            double Nearest(GeoPoint p) => guarded.Min(g => GeoPoint.DistanceNm(g, p));
            bool tracked = ai.RaidSeen.TryGetValue(raid.MoverId, out var last);
            if (tracked && raid.Seen > last.Seen)
                ai.RaidClosing[raid.MoverId] = Nearest(raid.Position) <= Nearest(last.At) + 1;
            if (!tracked || raid.Seen > last.Seen)
                ai.RaidSeen[raid.MoverId] = (raid.Position, raid.Seen);
            return ai.RaidClosing.TryGetValue(raid.MoverId, out bool closing) && closing;
        }

        // Its groups sailing into a fight (an interception, a landing, a blockade) get fighters over them while any field's reach
        // them. (0.22 R4b, the losing experiment: of 138 of its aircraft lost out of fuel in 75 days, 86 had covered a group, the
        // pair relaunched each time the last landed, over groups chasing submarines and in contact after contact) Once every
        // CoverRespiteHours a group (SideAiState.Covered), only where the enemy's aircraft are a threat it knows of (AirThreat), and
        // not over a chase after a submarine. (R4b: under the fog, a field never looked at counted as empty, and a
        // landing went uncovered between pairs) A landing's group: a field of his near it not looked at lately counts as a threat
        // (unknown is not empty: UnknownField), and its next pair goes up once the last has landed, the respite notwithstanding.
        public const double CoverRespiteHours = 6, CoverThreatNm = 400, CoverThreatHours = 6;

        private void Cover(SideView view, SideAiState ai)
        {
            foreach (TaskForce group in Fleet(view).Where(t => t.AtSea))
            {
                AiTask task = ai.TaskOf(group.Id);
                bool landing = task is InvasionTask { Homeward: false };
                bool fighting = task is InterceptTask { Homeward: false } chase && !Hunting(view, chase) || landing || task is LaneTask { Kind: LaneTask.Blockade };
                // ((Rework P4, D3: fighters and a rescue) The game master's beaten group on its way home (RhythmState.BeatenAt) that
                // he holds anything on: CoverFighters over it once within reach of a field of its with fighters (Launch), once every
                // CoverRespiteHours, no air threat needed.)
                bool limping = !fighting && Limping(ai, group, task);
                if (!fighting && !limping || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cover && t.TargetId == group.Id)
                    || !landing && ai.Covered.TryGetValue(group.Id, out DateTime last) && (_state.Now - last).TotalHours < CoverRespiteHours
                    || !limping && !AirThreat(view, group.Position, landing))
                    continue;
                if (Launch(view, ai, AirRole.AirSuperiority, group.Position, CoverFighters, AirMission.Cover, group.Id))
                    ai.Covered[group.Id] = _state.Now;
            }
        }

        // A chase after a submarine (Hunt): no enemy aircraft come with it.
        private static bool Hunting(SideView view, InterceptTask chase) =>
            chase.Why == "hunting a submarine" || view.Enemies.FirstOrDefault(e => e.MoverId == chase.TargetId)?.Kind == ContactKind.Submarine;

        // The enemy's aircraft a threat it knows of near a point: a flight of his seen within CoverThreatHours within CoverThreatNm, a
        // carrier group of his it has identified there, or a field of his there with aircraft it knows of (KnownAircraft); for a landing
        // (`landing`), one it hasn't looked at lately too (UnknownField).
        // ((Rework F2) `nm`: how far out, CoverThreatNm unless given (the player's base commanders' second CAP pair: BaseCommand.CapThreatNm).)
        private bool AirThreat(SideView view, GeoPoint p, bool landing = false, double nm = CoverThreatNm) =>
            view.Enemies.Any(e => GeoPoint.DistanceNm(e.Position, p) <= nm
                                  && (e.Kind == ContactKind.Air && (view.Now - e.Seen).TotalHours <= CoverThreatHours || e.Kind == ContactKind.Surface && KnownCarrier(e)))
            || _state.Definition.bases.Any(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) is string owner && owner != view.SideId
                                                && GeoPoint.DistanceNm(At(b), p) <= nm
                                                && (KnownAircraft(view, b) > 0 || landing && UnknownField(view, b)));

        // An enemy group it has identified with a carrier (the Carrier role) in it.
        private bool KnownCarrier(KnownEnemy e) =>
            e.Identified && _state.TaskForces.FirstOrDefault(t => t.Id == e.MoverId) is TaskForce t && t.Ships.Any(s => _catalog.Ship(s.UnitIni).HasRole("Carrier"));

        // --- Invading ---------------------------------------------------------------------------------------

        // Each front (0.22: one landing group "doom stack" served both fronts in turn) lands with its
        // own landing ships (their home front: AiFronts.HomeNorth), on its own targets (another front's only when that front
        // can't land, its lift under AiBattalions, or this front has none in reach), one landing at a time and
        // CaptureRespiteDays after its last capture (Invading, Respite, by the landing ships' home front; the opening landings
        // count for their target's front). Its objectives come first (in a 90-day run the south took Darwin, Cairns
        // and Stirling, none of them objectives, and never Guam): a base that isn't one only when no objective is in reach. A
        // landing takes about the battalions it needs (Compose: AiBattalions, the rest left in port for the next). Its escort
        // is the one the known defence calls for (Wanted): short of it, it calls groups in and waits up to EscortWaitHours
        // (SideAiState.EscortWait), then goes for the best target the escort it has is enough for, else the best; never with
        // fewer than MinEscorts (it calls from further out meanwhile, EscortCallFarNm, else sails back to a port of its front
        // with warships: Regather).
        // (0.22 R4b, the losing experiment) When it is losing:
        // - its lost ports (Lost: its own, and those its landings took, SideAiState.Conquered) are retaken at once, as ARCHITECTURE
        //   always said: neither the respite after a capture nor another landing of the front under way holds back a landing on
        //   one (`waiting`: then only those are landed on); among them weighted by worth (Worth: towards depots, yards, by income);
        // - a target is weighed by its sailing time from the landing's port (SailDays: the sea route at the landing group's
        //   speed, not the straight line), a retake of a lost port none beyond MaxSailDays (a far landing held a front for
        //   weeks; after R4b: 5 days for retakes only), a new conquest none beyond MaxConquestSailDays (the south's Guam
        //   and Darwin, 8 to 9 days from Cam Ranh at a landing ship's 10 kn); and a landing at sea for anything else is called
        //   back once a lost port of its front is in reach (Recall, within MaxSailDays);
        // - the defence it weighs is the target's own too (KnownDefence: its land units, ships in port and aircraft).
        public const double MaxSailDays = 5, MaxConquestSailDays = 9, DepotWorth = 0.3, YardWorth = 0.5, WorthIncome = 4, WorthLeast = 0.6, WorthMost = 1.5;

        private void Invade(SideView view, SideAiState ai, AiContext context)
        {
            bool forced = ai.InvadeNow;
            ai.InvadeNow = false;
            // ((Rework P6, A2) A game master's side after its takeover lands only by the game master's own landings
            // (EnemyLandings.Plan: the list, the pacing, the force made whole in port): no target, no gathering, no escort wait nor regathering, no
            // cover task, no scouting ahead, no feint here. Only the call back of an older save's landing at sea (Recall: an unkeyed one; a keyed
            // landing is never called back) still runs; an older save's escort wait is let go so that no group is kept in port for it.
            if (GameMasterLands(ai))
            {
                ai.EscortWait.Clear();
                Recall(view, ai, context, view.Bases.Select(At).ToList());
                return;
            }
            // (Its landing ships gather on their fronts meanwhile, whatever the wait.)
            GatherLandings(view, ai);
            // ((Rework B2) An older save's landing group back in port with a capital ship among its escorts lets them go now, as a group of
            // their own (Unescort; the doctrine re-forms them by template), not at the next reorganisation: it never sails with one again.)
            foreach (TaskForce old in Fleet(view).Where(t => !t.AtSea && Landing(t) && HoldsCapital(t) && ai.TaskOf(t.Id) == null && !_guards.Contains(t.Id)).ToList())
                Unescort(ai, old);
            // (A wait with no landing left in its port is over: 0.22, a stale one let a later landing skip it.)
            foreach (string stale in ai.EscortWait.Keys.Where(p => !Fleet(view).Any(t => t.PortId == p && !t.AtSea && Landing(t))).ToList())
                ai.EscortWait.Remove(stale);
            var rng = new Random(Seed($"{view.SideId}:invade:{_state.Now:yyyyMMddHH}"));
            List<GeoPoint> held = view.Bases.Select(At).ToList();
            HashSet<string> objectives = new HashSet<string>(Victory.Objectives(_state, view.SideId).Select(b => b.id));
            foreach (bool front in new[] { true, false })
            {
                // (0.22 R4b) Within the respite, or with a landing of the front under way, its lost ports only.
                bool waiting = !forced && (Invading(ai, front) || Respite(view.SideId, front));
                bool otherCantLand = SideLift(view.SideId, !front) < Invasions.AiBattalions;
                // (0.25, audit F25: a landing that gave up its beach sailed again from the port it regrouped at within the hour, before
                // its berthing let resupply start, with damaged landing ships and empty launchers) Only landing groups, and escorts,
                // ready to sail (AiTask.ReadyToSail: needing no port, and refuelled, rearmed and repaired, or LaneTask.FullWaitHours
                // in port for what it can't be given there).
                foreach (var port in Fleet(view).Where(t => !t.AtSea && Landing(t) && Free(ai, t) && AiFronts.HomeNorth(_state, t) == front && AiTask.ReadyToSail(context, t))
                             .GroupBy(t => t.PortId).ToList())
                {
                    BaseDefinition from = _state.Base(port.Key);
                    if (port.Sum(t => FrontLift(t, front)) < Invasions.AiBattalions)
                        continue;
                    // (0.22 R4: a beach its landing gave up lately last, SideAiState.GaveUpBeach.)
                    int Rank(BaseDefinition b) => ai.GaveUpBeach.TryGetValue(b.id, out DateTime given) && (_state.Now - given).TotalDays < Invasions.BeachRespiteDays ? 3
                        : Lost(view, ai, b) ? 0 : objectives.Contains(b.id) ? 1 : 2;
                    // (The landing group's speed: its landing ships', the slowest.)
                    TaskForce leading = port.OrderByDescending(t => FrontLift(t, front)).First();
                    double knots = Logistics.SpeedOf(leading, _catalog);
                    // (Only a target within its landing ships' navy's home waters, for a navy held to them
                    // (MayGo): one beyond is never picked, its escorts never merged in for it, nor a respite, scout or feint begun.)
                    List<(BaseDefinition Base, double Days)> reach = _state.Definition.bases
                        .Where(b => _invasions.Invadable(b, view.SideId) && (!waiting || Rank(b) == 0) && !Targeted(ai, b) && MayGo(ai, leading, At(b)) && !Forsaken(view, ai, b, from, knots)
                                    && held.Any(h => GeoPoint.DistanceNm(h, At(b)) <= InvasionReachNm)
                                    && _orders.Nav.SameSea(At(from), At(b)))
                        .Select(b => (Base: b, Days: SailDays(from, b, knots, Cap(view, ai, b)))).Where(x => x.Days <= Cap(view, ai, x.Base)).ToList();
                    bool ownFront = reach.Any(x => AiFronts.North(x.Base) == front);
                    // Its own lost ports first (weighted by worth), then its objectives, then the best by sailing time, defence and
                    // luck.
                    List<(BaseDefinition Base, double Defence, double Score)> targets = reach
                        .Where(x => AiFronts.North(x.Base) == front || otherCantLand || !ownFront)
                        .Select(x => (x.Base, x.Days, Defence: KnownDefence(view, x.Base)))
                        .Select(x => (x.Base, x.Defence, Score: x.Days * (1 + x.Defence) * (Rank(x.Base) == 0 ? Worth(x.Base) : 1)
                                                                 * (TargetLuckMin + (TargetLuckMax - TargetLuckMin) * rng.NextDouble())))
                        .OrderBy(x => Rank(x.Base)).ThenBy(x => x.Score).ToList();
                    if (targets.Count == 0)
                        continue;
                    var (target, defence, _) = targets[0];
                    int wanted = Wanted(defence);
                    // Its escort: what the landing group it will sail has (Compose: the one with the most of the front's
                    // battalions), and the free warship groups there (not submarines). (The depot's guard in port too, 0.22:
                    // the south's landings at Cam Ranh sailed alone while its surface action
                    // group, the depot's guard, stayed in port; another group is made guard next round. N15:
                    // the south kept too little at home, so a southern depot's guard stays.)
                    // (0.22 R4: never patrol craft, PatrolCraft: they keep near home.)
                    // (0.25, audit F25) Those there not yet ready to sail (AiTask.ReadyToSail) wait with it, counted as coming, while they
                    // can still be ready there within the wait (an escort whose port's stock of what it lacked was
                    // empty, or with weeks of repairs, was counted as coming for good, and the landing never called others nor
                    // regathered): needing no port (full within LaneTask.FullWaitHours at the most), or one whose port makes good what it
                    // lacks with its repairs done within EscortWaitHours (AiTask.MendsHere). The rest neither count nor wait with it
                    // (Home sends them to a port that can mend them).
                    List<TaskForce> there = Fleet(view).Where(t => t.PortId == port.Key && !t.AtSea && Combatant(t) && !PatrolCraft(t)
                                                                   && (Free(ai, t) || _guards.Contains(t.Id) && AiFronts.North(_state.Base(port.Key)))).ToList();
                    List<TaskForce> free = there.Where(t => AiTask.ReadyToSail(context, t)).ToList();
                    there = free.Concat(there.Except(free).Where(t => AiTask.NeedsPort(context, t) is null or AiTask.WingShortReason
                                                                      || AiTask.MendsHere(context, t, EscortWaitHours))).ToList();
                    int readying = there.Except(free).Sum(t => t.Ships.Count(s => !_catalog.IsSubmarine(s.UnitIni)));
                    // ((Rework B2, package B: landings no longer take capital ships, a capital group covers a landing as a whole
                    // group) Its escorts from the groups there holding no capital ship (surface action and ASW groups, lone escorts:
                    // EscortLanding); a capital group never broken up for it, but one free capital group there or near (CoverFor) covering
                    // it whole, its ships counted with the escort as they were inside it before: the escort the defence calls for weighed
                    // as before (Wanted, the wait, the softer target).)
                    List<TaskForce> escorts = free.Where(t => !HoldsCapital(t)).ToList();
                    TaskForce cover = CoverFor(view, ai, context, port.Key, free);
                    int available = leading.Ships.Count(s => _invasions.LiftOf(s) == 0 && !_catalog.IsSubmarine(s.UnitIni))
                                    + escorts.Sum(t => t.Ships.Count(s => !_catalog.IsSubmarine(s.UnitIni)))
                                    + (cover?.Ships.Count(s => !_catalog.IsSubmarine(s.UnitIni)) ?? 0);
                    if (available < wanted)
                    {
                        if (!ai.EscortWait.TryGetValue(port.Key, out DateTime since))
                            ai.EscortWait[port.Key] = since = _state.Now;
                        bool waited = forced || (_state.Now - since).TotalHours >= EscortWaitHours;
                        if (!waited || available < MinEscorts)
                        {
                            // (Past the wait with too few to sail: called from further out, else back to a port of its front
                            // with warships.)
                            int coming = readying + CallEscort(view, ai, port.Key, Math.Max(0, wanted - available - readying), waited ? EscortCallFarNm : EscortCallNm);
                            if (waited && coming == 0)
                                Regather(view, ai, port.ToList(), front);
                            // (The warships there wait with it: not sent elsewhere meanwhile.)
                            _reserved.UnionWith(there.Select(t => t.Id));
                            // ((Rework B2) Its capital group to cover it too, in a port nearby.)
                            if (cover != null)
                                _reserved.Add(cover.Id);
                            continue;
                        }
                        // Waited long enough: the best target this escort is enough for (of the same rank: its own lost
                        // ports, its objectives), else the best.
                        if (targets.FirstOrDefault(x => Wanted(x.Defence) <= available && Rank(x.Base) == Rank(target)) is var (softer, softerDefence, _) && softer != null)
                            (target, defence, wanted) = (softer, softerDefence, Wanted(softerDefence));
                    }
                    ai.EscortWait.Remove(port.Key);
                    TaskForce landing = Compose(port.ToList(), front);
                    if (landing == null)
                        continue;
                    int Escorts() => landing.Ships.Count(s => _invasions.LiftOf(s) == 0);
                    // Topped up to what is wanted: the larger groups first ((rework B2) no capital group: 0.20 took one first).
                    foreach (TaskForce group in escorts.Where(t => _state.TaskForces.Contains(t)).OrderByDescending(t => t.Ships.Count))
                        if (Escorts() < wanted)
                            EscortLanding(group, landing, wanted - Escorts());
                    // (Not given (its merged escorts made it a navy held short of the target): no cover,
                    // respite, scout nor feint for it.)
                    if (!Assign(ai, new InvasionTask { MoverId = landing.Id, BaseId = target.id }))
                        continue;
                    // ((Rework B2) Short of it still: the capital group covers it whole, sailing with it until the landing is over,
                    // CoverLandingTask. None free: it goes with what it has, as when short before.)
                    if (Escorts() < wanted && cover != null && _state.TaskForces.Contains(cover))
                        Assign(ai, new CoverLandingTask { MoverId = cover.Id, LandingId = landing.Id });
                    ai.LastInvasion = _state.Now;
                    ScoutAhead(view, ai, _state.Position(from), _state.Position(target), target.name, target.id);
                    // Now and then a light group makes for the next best target, to draw the enemy off (a feint).
                    BaseDefinition next = targets.Select(x => x.Base).FirstOrDefault(b => b != target);
                    if (next != null && rng.NextDouble() < FeintChance)
                        Feint(view, ai, from, next);
                    break;
                }
            }
            // (0.22 R4b) A landing at sea for a lesser target called back for a lost port of its front now in reach; after the landings
            // in port, so that one sailing for it this round leaves the one at sea be (R4b).
            Recall(view, ai, context, held);
        }

        // ((Rework P6, A2) Whether the game master lands for this side now: the enemy's commander of a game master's side after its takeover.)
        internal bool GameMasterLands(SideAiState ai) => !ForPlayer && ai != null && ai.TakenOver && Cast.GameMasterSide(_state, ai.SideId);

        // ((Rework P6, A2) What a lost port of `sideId`'s is worth retaking (Worth), for the game master's own picks (EnemyLandings.OwnPick).)
        internal double WorthOf(BaseDefinition b) => Worth(b);

        // A side's lift on a front: its landing ships' battalions by their home front (AiFronts.North), afloat.
        private int SideLift(string side, bool front) =>
            _state.TaskForces.Where(t => t.SideId == side && t.Convoy == null).Sum(t => FrontLift(t, front));

        // Landing groups waiting in a port with no escort to be had: back to the port of their front with the most free
        // warships (another one), if they can get there.
        private void Regather(SideView view, SideAiState ai, List<TaskForce> groups, bool front)
        {
            string here = groups[0].PortId;
            var best = Fleet(view).Where(t => !t.AtSea && t.PortId != here && Combatant(t) && !PatrolCraft(t) && (Free(ai, t) || _guards.Contains(t.Id))
                                              && AiFronts.North(_state.Base(t.PortId)) == front && _state.Base(t.PortId).kind == BaseKind.NavalBase)
                .GroupBy(t => t.PortId).OrderByDescending(p => p.Sum(t => t.Ships.Count)).ThenBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault();
            if (best == null)
                return;
            GeoPoint at = At(_state.Base(best.Key));
            foreach (TaskForce landing in groups.Where(t => CanReach(view, t, at)))
                Assign(ai, new ReturnTask { MoverId = landing.Id, PortId = best.Key });
        }

        // The escort the known defence near a target calls for: EscortLeast, one more for each DefenceUnit, EscortMost at most. ((P6, B9) The
        // game master's keyed landings' too: EnemyLandings.MakeForce.)
        internal static int Wanted(double defence) => Math.Min(EscortMost, EscortLeast + (int)Math.Round(defence));

        // A group's battalions of a front's landing ships (by their home: AiFronts.North).
        // ((Rework H3) Its battalions aboard: not those of landing ships that landed theirs on a land front and haven't embarked again,
        // Invasions.BattalionsOf.)
        private int FrontLift(TaskForce t, bool front) => t.Ships.Where(s => AiFronts.North(_state, t, s) == front).Sum(_invasions.BattalionsOf);

        // A front's landing in a port, from its landing groups there (`groups`): the one with the most of the front's
        // battalions, its other front's landing ships left in port as a group of their own, made up to AiBattalions from the
        // others (the ship that makes it up with the least to spare first) and its landing ships beyond that left in port
        // (the smallest first, while it keeps AiBattalions). Null if it can't.
        private TaskForce Compose(List<TaskForce> groups, bool front)
        {
            TaskForce landing = groups.OrderByDescending(t => FrontLift(t, front)).FirstOrDefault();
            if (landing == null)
                return null;
            bool Ours(Hull s) => _invasions.LiftOf(s) > 0 && AiFronts.North(_state, landing, s) == front;
            Leave(landing, landing.Ships.Where(s => _invasions.LiftOf(s) > 0 && !Ours(s)).ToList());
            foreach (TaskForce other in groups.Where(t => t != landing && _state.TaskForces.Contains(t)))
            {
                while (FrontLift(landing, front) < Invasions.AiBattalions)
                {
                    int need = Invasions.AiBattalions - FrontLift(landing, front);
                    List<Hull> theirs = other.Ships.Where(s => _invasions.BattalionsOf(s) > 0 && AiFronts.North(_state, other, s) == front).ToList();
                    if (theirs.Count == 0)
                        break;
                    Hull pick = theirs.Where(s => _invasions.BattalionsOf(s) >= need).OrderBy(_invasions.BattalionsOf).FirstOrDefault() ?? theirs.OrderByDescending(_invasions.BattalionsOf).First();
                    // (Its home kept: a landing ship moved keeps its own, Hull.HomeId.)
                    _orders.MoveShips(new List<(TaskForce, int)> { (other, other.Ships.IndexOf(pick)) }, landing);
                    if (!_state.TaskForces.Contains(other))
                        break;
                }
            }
            if (FrontLift(landing, front) < Invasions.AiBattalions)
                return null;
            var spare = new List<Hull>();
            foreach (Hull s in landing.Ships.Where(Ours).OrderBy(_invasions.BattalionsOf).ToList())
                if (FrontLift(landing, front) - spare.Sum(_invasions.BattalionsOf) - _invasions.BattalionsOf(s) >= Invasions.AiBattalions)
                    spare.Add(s);
            Leave(landing, spare);
            return landing;
        }

        // Ships of a group in port left there as a group of their own.
        private void Leave(TaskForce group, List<Hull> ships)
        {
            if (ships.Count == 0 || ships.Count == group.Ships.Count)
                return;
            TaskForce left = _orders.FormTaskForce(ships.Select(s => (group, group.Ships.IndexOf(s))).ToList(), null);
            if (left != null)
                NameGroup(left);
        }

        // An invasion of its under way by a front's landing ships (the landing group's home front: AiFronts.HomeNorth; an opening
        // landing, campaign.json "invasions", its target's front: 0.22, the Chinese landing on Sasebo from Zhanjiang
        // held the south back).
        private bool Invading(SideAiState ai, bool north) =>
            ai.Tasks.OfType<InvasionTask>().Any(t => !t.Homeward && !t.Landed && _state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce group
                                                     && (t.Opening ? _state.Base(t.BaseId) is BaseDefinition b && AiFronts.North(b) : AiFronts.HomeNorth(_state, group)) == north);

        // Within CaptureRespiteDays of its last capture on a front (CampaignState.LastCapturedOnFront; an older save with none
        // yet: its last capture anywhere).
        private bool Respite(string side, bool north)
        {
            bool byFront = _state.LastCapturedOnFront.Keys.Any(k => k.StartsWith(side + ":"));
            bool known = byFront ? _state.LastCapturedOnFront.TryGetValue(AiFronts.FrontKey(side, north), out DateTime taken)
                                 : _state.LastCaptured.TryGetValue(side, out taken);
            return known && (_state.Now - taken).TotalDays < CaptureRespiteDays;
        }

        // The defence it knows of at a target, in DefenceUnit: the strength of the enemy's warship groups and submarines it holds
        // contacts on within DefenceNm (not convoys); (0.22 R4b, the losing experiment: blind to the target's own) and the target's
        // place's own (Invasions.Known: as it last saw it under the fog, as it is without): its land units standing (BatteryStrength
        // an anti-ship battery, SamStrength a SAM site, TroopStrength a ground unit; a base it never looked at, the fixed garrison
        // such a base has, Invasions.GarrisonOf), and once a flight of its saw them (ForcesAt) its ships in port (InPortStrength a
        // ship, as a contact not identified; its contacts within KnownInPortNm then not counted again) and aircraft on the ground
        // (ParkedStrength each, a fighter's rating).
        public const double BatteryStrength = 6, SamStrength = 4, TroopStrength = 1, InPortStrength = 9, ParkedStrength = 6;

        internal double KnownDefence(SideView view, BaseDefinition target)
        {
            GeoPoint at = At(target);
            BaseSighting seen = _invasions.Known(view.SideId, target);
            bool forces = seen?.ForcesAt != null;
            double strength = view.Enemies.Where(e => e.Kind != ContactKind.Air && !KnownConvoy(e) && GeoPoint.DistanceNm(e.Position, at) <= DefenceNm
                                                      && !(forces && e.Kind == ContactKind.Surface && GeoPoint.DistanceNm(e.Position, at) <= KnownInPortNm)).Sum(Strength);
            if (seen != null)
                strength += seen.Batteries * BatteryStrength + seen.SamSites * SamStrength + seen.GroundUnits * TroopStrength;
            else
            {
                var (airDefence, troops) = _invasions.GarrisonOf(target);
                strength += airDefence * SamStrength + troops * TroopStrength;
            }
            if (forces)
                strength += seen.ShipsInPort * InPortStrength + seen.Aircraft * ParkedStrength;
            return strength / DefenceUnit;
        }

        // (0.22 R4b, the losing experiment: with retakes no longer waiting on a landing under way, a second landing sailed for the
        // base the first made for) A base a landing of its already makes for (not on its way home, not landed) is no target.
        private static bool Targeted(SideAiState ai, BaseDefinition b) => ai.Tasks.OfType<InvasionTask>().Any(t => t.BaseId == b.id && !t.Homeward && !t.Landed);

        // (0.22 R4b) The days a landing group sails from a port to a target at `knots`: its sea route's length (NavGrid.FindPath, kept by
        // port and target: SailRoutes), not the straight line; a target whose straight line alone is beyond `cap` days isn't looked for;
        // none found, never.
        private double SailDays(BaseDefinition from, BaseDefinition to, double knots, double cap)
        {
            if (knots <= 0)
                return double.PositiveInfinity;
            double Days(double nm) => nm / knots / 24;
            double straight = GeoPoint.DistanceNm(At(from), At(to));
            if (Days(straight) > cap)
                return Days(straight);
            string key = from.id + ">" + to.id;
            if (!_sailRoutes.TryGetValue(key, out double nm))
            {
                List<GeoPoint> route = _orders.Nav.FindPath(At(from), At(to));
                _sailRoutes[key] = nm = route != null && route.Count >= 2 ? NavGrid.LengthNm(route) : route != null ? straight : double.PositiveInfinity;
            }
            return Days(nm);
        }

        private readonly Dictionary<string, double> _sailRoutes = new Dictionary<string, double>();

        // (0.22 R4b: a depot ×0.3, a yard ×0.5, by income otherwise) What a lost port is worth retaking, as a factor on its
        // score (lower: sooner): a depot DepotWorth, a yard YardWorth, else WorthIncome over its income, WorthLeast to WorthMost.
        private double Worth(BaseDefinition b) => b.depot ? DepotWorth : b.shipyard || _state.Definition.yards.Keys.Any(n => _state.Definition.YardsOf(n).Contains(b.id)) ? YardWorth
            : Math.Max(WorthLeast, Math.Min(WorthMost, WorthIncome / Math.Max(1, b.income)));

        // (0.22 R4b, the losing experiment: a landing sailing for a far objective held its front for weeks while a port of its own
        // was lost behind it) A landing of a front at sea for a target that isn't one of its lost ports (not an opening one), short
        // of its approach (beyond Invasions.ApproachNm, no hold, not at the beach), is called back once a lost port of its front is
        // in reach (one it could land on: Invadable, not a beach given up lately, no other landing making for it, Targeted, within
        // InvasionReachNm of a base it holds, by sea within MaxSailDays of where it is at its speed by the straight line). (R4b:
        // called back to a port the lost one was out of reach from by its sea route, it sailed for its old target again,
        // and was called back again, some 30 times in 4 days.) It regroups at a port of its front from which the lost one is within
        // MaxSailDays by the sea route (SailDays; the nearest it can sail to), told, and lands again from there, that port first; and
        // its old target isn't landed on again while the lost port stays lost and in reach (SideAiState.Recalled, Forsaken).
        public const int RecallPorts = 3;

        private void Recall(SideView view, SideAiState ai, AiContext context, List<GeoPoint> held)
        {
            // ((Rework P6, B3) Never a game master's keyed landing: it goes in or is beaten, never called back.)
            foreach (InvasionTask task in ai.Tasks.OfType<InvasionTask>().Where(t => !t.Homeward && !t.Landed && !t.Opening && t.HoldSince == null && t.BeachSince == null
                                                                                    && t.EnemyLandingKey == null).ToList())
            {
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce group) || !group.AtSea || !(_state.Base(task.BaseId) is BaseDefinition goal)
                    || Lost(view, ai, goal) || GeoPoint.DistanceNm(group.Position, At(goal)) <= Invasions.ApproachNm)
                    continue;
                bool front = AiFronts.HomeNorth(_state, group);
                double knots = Logistics.SpeedOf(group, _catalog);
                if (knots <= 0)
                    continue;
                // ((Rework P: a Chinese landing called back from Chinhae for Korsakov, a port beyond its home waters it may never
                // land on, was given a new target at its regrouping port and called back again at once, 11 times in 4 days) Only for a lost
                // port within its navy's home waters (MayGo), and only to a port within them.
                foreach (BaseDefinition lost in _state.Definition.bases
                             .Where(b => AiFronts.North(b) == front && Lost(view, ai, b) && _invasions.Invadable(b, view.SideId) && !Targeted(ai, b) && MayGo(ai, group, At(b))
                                         && !(ai.GaveUpBeach.TryGetValue(b.id, out DateTime given) && (_state.Now - given).TotalDays < Invasions.BeachRespiteDays)
                                         && held.Any(h => GeoPoint.DistanceNm(h, At(b)) <= InvasionReachNm)
                                         && GeoPoint.DistanceNm(group.Position, At(b)) / knots / 24 <= MaxSailDays && _orders.Nav.SameSea(group.Position, At(b)))
                             .OrderBy(b => GeoPoint.DistanceNm(group.Position, At(b))).ToList())
                {
                    // (The ports it would land from: of its front, by sea, the lost one within MaxSailDays by its route, the nearest first.)
                    BaseDefinition port = view.Bases.Where(p => p.kind != BaseKind.AirBase && AiFronts.North(p) == front && _orders.Nav.SameSea(group.Position, At(p)) && MayGo(ai, group, At(p)))
                        .OrderBy(p => GeoPoint.DistanceNm(group.Position, At(p))).Where(p => SailDays(p, lost, knots, MaxSailDays) <= MaxSailDays).Take(RecallPorts)
                        .FirstOrDefault(p => context.Orders.SetCourse(group, At(p), append: false) == null && group.DestinationPortId == p.id);
                    if (port == null)
                        continue;
                    task.Homeward = true;
                    // ((Rework D1: no points deducted if the AI retargets its invasion) Called back to retake a port lost: settled at no
                    // cost (sunk on its way, nothing either); the landing it mounts for the port lost is a new one, judged by its own outcome.)
                    task.WarWillCounted = true;
                    ai.Recalled[goal.id] = lost.id;
                    _state.Tell(view.SideId, $"{group.Name} breaks off its landing on {goal.name}: {lost.name} is lost; it regroups at {port.name} to retake it.",
                                MessageKind.Landing, MessageLevel.Notice, group.Position, group.Id);
                    break;
                }
            }
        }

        // (0.22 R4b) A target a landing was called back from (SideAiState.Recalled) while the port lost that called it
        // back stays lost and within MaxSailDays of this port by sea: not landed on from here (the lost one first).
        private bool Forsaken(SideView view, SideAiState ai, BaseDefinition b, BaseDefinition from, double knots) =>
            ai.Recalled.TryGetValue(b.id, out string lostId) && _state.Base(lostId) is BaseDefinition lost && Lost(view, ai, lost)
            && SailDays(from, lost, knots, MaxSailDays) <= MaxSailDays;

        // (0.22 R4b: 5 days for retakes only) A target's cap on the sailing: its lost ports (a beach given up lately among them)
        // MaxSailDays, a new conquest MaxConquestSailDays.
        private double Cap(SideView view, SideAiState ai, BaseDefinition b) => Lost(view, ai, b) ? MaxSailDays : MaxConquestSailDays;

        // A feint: a light group sweeps ScoutShortNm short of another target, on its way from the landing's port.
        private void Feint(SideView view, SideAiState ai, BaseDefinition from, BaseDefinition decoy)
        {
            double bearing = GeoPoint.BearingDeg(At(decoy), At(from));
            if (_orders.Nav.TrySnapToSea(GeoPoint.Offset(At(decoy), bearing, Math.Min(ScoutShortNm, GeoPoint.DistanceNm(At(from), At(decoy)) / 2)), out GeoPoint point))
            {
                SendScout(view, ai, $"towards {decoy.name} (a feint)", point, bearing + 180);
                // (0.22: its fields struck too, so that strikes don't give the real target away.)
                ai.Feints[decoy.id] = _state.Now;
            }
        }

        // Free warship groups within `reachNm` sail for the port until those on their way there make up `needed` escorts (0.22,
        // the escort the defence calls for, Invade; one group at a time from sea before): at sea or (0.22) in
        // another port, ready (no need of port: AiTask.NeedsPort) and able to sail there and on (CanReach), groups of EscortLeast
        // or more first, then the nearest. Escorts counted are surface warships (not submarines nor landing ships). Returns
        // those on their way.
        private int CallEscort(SideView view, SideAiState ai, string portId, int needed, double reachNm)
        {
            GeoPoint port = _state.Position(_state.Base(portId));
            int Escorts(TaskForce t) => t.Ships.Count(s => _invasions.LiftOf(s) == 0 && !_catalog.IsSubmarine(s.UnitIni));
            // (0.22 R4b: only those within reach of the call; one further, sent by BalanceFronts, would keep a nearer group from
            // being called, and the landing waiting for it.)
            int coming = ai.Tasks.OfType<ReturnTask>().Where(t => t.PortId == portId)
                .Sum(t => _state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce g && GeoPoint.DistanceNm(g.Position, port) <= reachNm ? Escorts(g) : 0);
            // (0.22 R4: never patrol craft, PatrolCraft.) ((Rework B3: light mission preference) Among the next few of the same
            // size class (EscortLeast or more, or fewer) and as many escorts (so as many groups are called: B3) within the
            // window of the next, a group whose template lists "escort" first: PreferOrder.)
            Func<TaskForce, TaskForce, bool> near = Near(t => GeoPoint.DistanceNm(t.Position, port));
            foreach (TaskForce called in PreferOrder(Fleet(view).Where(t => (t.AtSea || t.PortId != portId) && Combatant(t) && !PatrolCraft(t) && FreeOrCovering(ai, t) && Escorts(t) > 0
                                                                             && GeoPoint.DistanceNm(t.Position, port) <= reachNm && CanReach(view, t, port))
                         .OrderBy(t => t.Ships.Count >= EscortLeast ? 0 : 1).ThenBy(t => GeoPoint.DistanceNm(t.Position, port)),
                         EscortMissions, (head, t) => (head.Ships.Count >= EscortLeast) == (t.Ships.Count >= EscortLeast) && Escorts(head) == Escorts(t) && near(head, t)))
            {
                if (coming >= needed)
                    break;
                Assign(ai, new ReturnTask { MoverId = called.Id, PortId = portId });
                coming += Escorts(called);
            }
            return coming;
        }

        // Its landing ships on a front (north or south of AiFronts.FrontLat) gather in the port of that front holding the
        // most of them (0.20: the yards are by nation, so a front's ships come from two yards): an idle landing group in
        // another port sails to join them there (RegroupTask), if it can get there. 0.22 (the south's
        // landing ships sailed to a captured Guam and joined the north's there): by their home front (AiFronts.HomeNorth), a
        // group of both fronts' first split in two; the gathering port is on that front (none of them in one there: its naval
        // base nearest them, ReturnTask).
        private void GatherLandings(SideView view, SideAiState ai)
        {
            foreach (TaskForce mixed in Fleet(view).Where(t => !t.AtSea && Landing(t) && Free(ai, t)).ToList())
            {
                bool home = AiFronts.HomeNorth(_state, mixed);
                Leave(mixed, mixed.Ships.Where(s => _invasions.LiftOf(s) > 0 && AiFronts.North(_state, mixed, s) != home).ToList());
            }
            foreach (var front in Fleet(view).Where(t => !t.AtSea && Landing(t) && Free(ai, t)).GroupBy(t => AiFronts.HomeNorth(_state, t)).ToList())
            {
                var ports = front.Where(t => AiFronts.North(_state.Base(t.PortId)) == front.Key).GroupBy(t => t.PortId)
                    .OrderByDescending(p => p.Sum(_invasions.Battalions)).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
                TaskForce gathering = ports.Count > 0 ? ports[0].OrderByDescending(_invasions.Battalions).First() : null;
                string portId = gathering?.PortId
                                ?? view.Bases.Where(b => b.kind == BaseKind.NavalBase && AiFronts.North(b) == front.Key && SeaReach(front.First(), At(b)))
                                    .OrderBy(b => GeoPoint.DistanceNm(At(b), front.First().Position)).FirstOrDefault()?.id;
                if (portId == null)
                    continue;
                GeoPoint at = At(_state.Base(portId));
                foreach (TaskForce landing in front.Where(t => t.PortId != portId && CanReach(view, t, at)))
                    Assign(ai, gathering != null ? new RegroupTask { MoverId = landing.Id, PortId = portId, GroupId = gathering.Id }
                                                 : new ReturnTask { MoverId = landing.Id, PortId = portId });
            }
        }

        // Its convoys sailing out on a lane where losses mount (ConvoyEscortLosses hit within ConvoyEscortDays: SideAiState.
        // ConvoyLosses, Battles.Rewards) each get an escort (EscortTask): the nearest free warship group (not patrol craft)
        // within ConvoyEscortNm that can sail there and back, MaxConvoyEscorts at once.
        private void EscortConvoys(SideView view, SideAiState ai)
        {
            List<string> lanes = ai.ConvoyLosses.Where(l => (_state.Now - l.When).TotalDays < ConvoyEscortDays).GroupBy(l => l.Lane)
                .Where(g => g.Count() >= ConvoyEscortLosses).Select(g => g.Key).ToList();
            if (lanes.Count == 0)
                return;
            int escorting = ai.Tasks.OfType<EscortTask>().Count();
            foreach (TaskForce convoy in _state.TaskForces.Where(t => t.SideId == view.SideId && t.AtSea && t.Convoy?.Phase == ConvoyPhase.Outbound
                                                                      && lanes.Contains(ConvoyLoss.LaneOf(t.Convoy))).OrderBy(t => t.Id).ToList())
            {
                if (escorting >= MaxConvoyEscorts)
                    return;
                if (ai.Tasks.OfType<EscortTask>().Any(e => e.ConvoyId == convoy.Id))
                    continue;
                // ((Rework B3) Of the nearest few, a group whose template lists "escort": Prefer.)
                TaskForce escort = Prefer(Fleet(view).Where(t => Sortie(t) && KindOf(t) != GroupKind.Patrol && Free(ai, t)
                                                                 && GeoPoint.DistanceNm(t.Position, convoy.Position) <= ConvoyEscortNm && CanReach(view, t, convoy.Position))
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, convoy.Position)), EscortMissions, t => GeoPoint.DistanceNm(t.Position, convoy.Position));
                if (escort == null)
                    continue;
                if (Assign(ai, new EscortTask { MoverId = escort.Id, ConvoyId = convoy.Id }))
                {
                    Drop(escort);
                    escorting++;
                }
            }
        }

        // --- Opportunities -----------------------------------------------------------------------------------

        // Known enemy convoys: submarines hunt them, else a light surface group.
        private void Raid(SideView view, SideAiState ai)
        {
            foreach (KnownEnemy convoy in view.Enemies.Where(e => KnownConvoy(e) && Fresh(view, e)).OrderBy(e => NearestBaseNm(view, e.Position)))
            {
                if (ai.Tasks.OfType<InterceptTask>().Count(t => t.Why.StartsWith("raiding") && !t.Homeward) >= MaxRaids)
                    return;
                if (ai.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == convoy.MoverId && !t.Homeward))
                    continue;
                // ((Rework P3) Under its region's top: Paced.)
                bool Can(TaskForce t) => Free(ai, t) && !Beaten(ai, t) && !Evaded(t, convoy.MoverId) && !InterceptTask.GaveUp(ai, _state, t.Id, convoy.MoverId) && CanReach(view, t, convoy.Position)
                                         && Paced(ai, t, convoy.Position);
                // ((Rework B3) Of the nearest few boats, then of the nearest few light groups, one whose template lists "raid": Prefer.)
                double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, convoy.Position);
                TaskForce raider = Prefer(Fleet(view).Where(t => Submarines(t) && !Ballistic(t) && Can(t) && Nm(t) <= RaidNm).OrderBy(Nm), RaidMissions, Nm)
                                   ?? Prefer(Fleet(view).Where(t => Sortie(t) && t.Ships.Count <= 4 && KindOf(t) != GroupKind.Patrol && Can(t) && Nm(t) <= LightRaidNm).OrderBy(Nm), RaidMissions, Nm);
                // ((Rework P8, W) Its gate passed in Can; counted only once the raid is given.)
                if (raider != null && Assign(ai, new InterceptTask { MoverId = raider.Id, TargetId = convoy.MoverId, Why = "raiding an enemy convoy" }))
                    Paced(ai, raider, convoy.Position, commit: true);
            }
        }

        // Enemy submarines near our bases or convoys, or a search for one (HuntLeads): patrol aircraft sweep for them, else
        // ASW ships close in; (0.25) the player's boats ASW ships only (AirHunts).
        private void Hunt(SideView view, SideAiState ai)
        {
            List<GeoPoint> guarded = view.Bases.Select(b => _state.Position(b))
                .Concat(_state.TaskForces.Where(t => t.SideId == view.SideId && t.Convoy != null && t.AtSea).Select(t => t.Position))
                .Concat(ai.Tasks.OfType<LaneTask>().Where(l => l.Kind == LaneTask.Hunt).Select(l => l.Center)).ToList();
            // ((Rework P3: quiet boats, hints, then a real hunt) The boats its units hold (Picture: a fresh contact of theirs), not every
            // boat its plan knows of: one they don't hold is searched for in a box from the chance leads (LearnSubmarines, HuntLeads).
            foreach (KnownEnemy boat in Picture(view).Where(e => e.Kind == ContactKind.Submarine && Fresh(view, e)).ToList())
            {
                if (guarded.Count == 0 || guarded.Min(p => GeoPoint.DistanceNm(p, boat.Position)) > HuntNm)
                    continue;
                // (0.25) Not by air at the player's boats (AirHunts): ships only, a search by air near it no reason to wait.
                bool byAir = AirHunts(view, boat.MoverId);
                if (ai.Tasks.Any(t => (t is InterceptTask i && i.TargetId == boat.MoverId && !i.Homeward) || (byAir && t is AirMissionTask a && a.Mission == AirMission.Search && GeoPoint.DistanceNm(a.Point, boat.Position) < 60)))
                    continue;
                if (byAir && Launch(view, ai, AirRole.Asw, boat.Position, 2, AirMission.Search, 0))
                    continue;
                // (0.22 R4: patrol craft only near their base, FarFromHome.) ((Rework B3) Of the nearest few, a group whose template lists
                // "hunt" or "asw": Prefer.)
                // ((Audit M09) The distance first: the cheapest test.)
                TaskForce hunter = Prefer(Fleet(view).Where(t => GeoPoint.DistanceNm(t.Position, boat.Position) <= 400 && Sortie(t) && Free(ai, t) && !Beaten(ai, t) && !Evaded(t, boat.MoverId)
                                                            && !InterceptTask.GaveUp(ai, _state, t.Id, boat.MoverId) && SubHunter(ai, t)
                                                            && !FarFromHome(t, boat.Position) && CanReach(view, t, boat.Position) && Paced(ai, t, boat.Position, asw: true))
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, boat.Position)), HuntMissions, t => GeoPoint.DistanceNm(t.Position, boat.Position));
                // ((Rework P8, W) Its gate passed in the pick; counted only once the hunt is given.)
                if (hunter != null && Assign(ai, Leashed(new InterceptTask { MoverId = hunter.Id, TargetId = boat.MoverId, Why = "hunting a submarine" }, hunter)))
                    Paced(ai, hunter, boat.Position, asw: true, commit: true);
            }
        }

        // (0.25: enemy aircraft create no contact with a sub, only enemy aircraft barred) Whether its aircraft can
        // make contact with an enemy submarine group (Battles.AirMeetsSubmarines): never with the player's. Sent at one of them (Hunt,
        // HuntLeads), an ASW search would only circle it, sent again plan after plan while it is seen, and never fight: those boats are
        // left to its ASW ships (its aircraft still find them on their other flights, Detection). A boat no longer
        // there, a stale contact or lead, by the sides alone: the player's, as its enemy is.
        private bool AirHunts(SideView view, int boatId) => Battles.AirMeetsSubmarines(_state, view.SideId, boatId);

        // Anti-ship strikes on known enemy groups within reach of its squadrons. (0.23; the alpha's "8
        // bombers against 1 frigate": up to two raids of 4 an hour, at any group, a lone frigate too) Fewer, bigger raids: only at a
        // group worth one (Worth), MaxStrikesPerPlan a round and none within StrikeEveryHours of its last (StrikeAt); a landing
        // force at once, the round's count and the gap notwithstanding.
        public const int StrikeLeast = 2, StrikeMost = 8;
        public const double StrikeWorthShips = 3, StrikeEveryHours = 4;

        private void Strike(SideView view, SideAiState ai)
        {
            int flown = 0;
            foreach (KnownEnemy enemy in OwnsRound(ai) ? StrikeOrder(view, ai) : (IEnumerable<KnownEnemy>)view.Enemies.Where(e => e.Kind == ContactKind.Surface && Fresh(view, e) && Worth(e)).OrderBy(e => LandingForce(e) ? 0 : 1).ThenBy(e => NearestBaseNm(view, e.Position)))
            {
                bool landing = LandingForce(enemy);
                if (!landing && flown >= MaxStrikesPerPlan)
                    return;
                if (StrikeAt(view, ai, enemy, spaced: !landing) && !landing)
                    flown++;
            }
        }

        // ((1.0.1, game master takeover, package 5: bomber raids on his task forces and enemy carrier raids)
        // On a side the game master owns, the day's raids aimed by the rhythm, its limits unchanged (one fleet and one convoy raid a day, the 4 h gap,
        // 24 h per target, the spotter, AirPace's days; a deck raid when no field can: DeckLaunch): among the groups worth a raid (Worth) its
        // fresh surface ones in this order: a landing force of his first (the defence of its bases); then his groups in the peak's region (Rhythm.
        // PeakOn), in the share's order (Rhythm.InOrder); then the other regions by the largest unmet share first (Share less Committed), never one
        // in Back's quiet (Rhythm.Quiet); then what is in no region's measure (his convoys), nearest its bases first, never in a quiet region.
        internal List<KnownEnemy> StrikeOrder(SideView view, SideAiState ai)
        {
            var byId = new Dictionary<int, KnownEnemy>();
            foreach (KnownEnemy e in view.Enemies.Where(e => e.Kind == ContactKind.Surface && Fresh(view, e) && Worth(e)))
                byId[e.MoverId] = e;
            var order = new List<KnownEnemy>();
            var taken = new HashSet<int>();
            void Add(int id)
            {
                if (byId.TryGetValue(id, out KnownEnemy e) && taken.Add(id))
                    order.Add(e);
            }
            foreach (KnownEnemy landing in byId.Values.Where(LandingForce).OrderBy(e => NearestBaseNm(view, e.Position)).ThenBy(e => e.MoverId).ToList())
                Add(landing.MoverId);
            List<RegionPace> regions = ai.Rhythm.Pace.Values.Where(p => p.Ours > 0).OrderBy(p => p.Region, StringComparer.Ordinal).ToList();
            IEnumerable<HisGroup> Groups(RegionPace p) => Rhythm.InOrder(p, submarines: false, mineFirst: true, exposedFirst: Rhythm.ExposedFirst(_state, ai, ai.SideId, p.Region));
            foreach (RegionPace p in regions.Where(p => Rhythm.PeakOn(_state, ai, p.Region)))
                foreach (HisGroup his in Groups(p))
                    Add(his.Id);
            foreach (RegionPace p in regions.Where(p => !Rhythm.PeakOn(_state, ai, p.Region) && !Rhythm.Quiet(_state, ai, p.Region)).OrderByDescending(p => p.Share - p.Committed))
                foreach (HisGroup his in Groups(p))
                    Add(his.Id);
            foreach (KnownEnemy rest in byId.Values.Where(e => !taken.Contains(e.MoverId) && !ai.Rhythm.Pace.Values.Any(p => p.Group(e.MoverId) != null)
                                                              && !Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, e.Position)))
                         .OrderBy(e => NearestBaseNm(view, e.Position)).ThenBy(e => e.MoverId).ToList())
                Add(rest.MoverId);
            return order;
        }

        // (0.23) Worth a raid of its own choosing: StrikeWorthShips middling ships of strength as it knows it (three ships it hasn't
        // identified), else "landing forces, identified convoys and known carriers".
        // ((0.26, own ratings: re-anchored) "Three ships it hasn't identified" on the new scale: StrikeWorthShips (3) of the
        // unidentified stand-in, UnitRatings.UnknownShip (27 = 3 x 9 before).)
        private bool Worth(KnownEnemy e) => Strength(e) >= StrikeWorthShips * UnitRatings.UnknownShip(_state, _catalog, _state.Mover(e.MoverId)?.SideId)
                                            || LandingForce(e) || KnownConvoy(e) || KnownCarrier(e);

        // (0.23: raids sized 2-8 aircraft by the target's strength) Anti-ship aircraft enough for InterceptShare of
        // its strength as it knows it, Battles.SortieAntiShipRating each (as its fields' sorties: Battles.SortieNeeds), StrikeLeast
        // to StrikeMost.
        private int RaidSize(KnownEnemy enemy) =>
            Math.Max(StrikeLeast, Math.Min(StrikeMost, (int)Math.Ceiling(InterceptShare * Strength(enemy) / Battles.SortieAntiShipRating)));

        // A raid on a group, sized to it (RaidSize; StrikeLeast at least: no lone bomber), each group at most every
        // StrikeRespiteHours. (0.23) One of its own choosing (`spaced`: not a landing force, not a threat to a depot)
        // none within StrikeEveryHours of the last such, side-wide (SideAiState.LastStrike); and fighters sweep ahead of it "only
        // when the AI knows of enemy aircraft near the target" (AirThreat, as Cover's), if any field's reach it.
        // (0.24.3: spotter required, escort when possible) It goes only at a group a spotter holds (KnownEnemy.Spotted: a
        // recon or patrol aircraft, a ship group, a submarine); with none it sends a recon aircraft first (SendSpotter) and goes once
        // that holds the group. And it takes EscortFighters with it whenever some reach the target, a known air threat or not; beyond
        // their reach it goes alone.
        // ((Rework P4: counter raids on top) `counter`: one of the game master's counter raids (CounterStrike: the return strike, the
        // cripple's raid):
        // not the day's raid of its kind (DayAllows, CountStrike) but Rhythm.CounterRaidAllowed (CounterRaidsPerDay a day, the 4 h gap), counted
        // there; the 24 h per target and the spotter as for every raid.)
        // ((Rework P4, C5: same contact) `attackId`: a timed attack's raid (Commander.AttackRaid) on the plan's knowledge, no
        // spotter asked. ((A combined attack does not count as a raid) Outside every raid limit: not the day's counts, not the
        // counter raids' 2 a day, not the 4 h gap (it neither waits for LastStrike nor sets it), not the 24 h per target (it neither reads nor
        // writes Struck); and no other raid waits for it (Rhythm.RaidHeldFor went). It still needs a field with ready aircraft in reach (Launch).))
        private bool StrikeAt(SideView view, SideAiState ai, KnownEnemy enemy, bool spaced, bool counter = false, int attackId = 0)
        {
            bool attack = attackId != 0;
            // (0.23) The day's raid of its kind, unless defending (Defending).
            string kind = attack ? null : counter ? CounterStrike : Defending(view, enemy) ? null : KnownConvoy(enemy) ? ConvoyStrike : FleetStrike;
            if (!attack && (ai.Struck.TryGetValue(enemy.MoverId, out DateTime last) && (_state.Now - last).TotalHours < StrikeRespiteHours
                            || spaced && (_state.Now - ai.LastStrike).TotalHours < StrikeEveryHours
                            || (kind == CounterStrike ? !Rhythm.CounterRaidAllowed(_state, ai) : kind != null && !DayAllows(ai, kind, enemy.Position))))
                return false;
            // ((1.0.1, game master takeover, package 5: defence air raid near its bases) On a side the game master owns, a
            // raid defending (Defending: within DefendingNm of a base of its) flies once a campaign day for each base (the nearest one it defends:
            // SideAiState.DefenceRaids), none at a group in a region in Back's quiet (Rhythm.Quiet); still on no air day's rule (AirPace) and outside
            // the day's counts, as before.
            string defended = null;
            if (!attack && kind == null && OwnsRound(ai))
            {
                defended = view.Bases.OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), enemy.Position)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault()?.id;
                if (defended != null && ai.DefenceRaids.TryGetValue(defended, out DateTime raided) && raided == _state.Now.Date
                    || Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, enemy.Position)))
                    return false;
            }
            // ((1.0.1 package 6, M2: with the ship rhythm) A raid the game master may bring aircraft for (Commander.
            // AirArrival): a timed attack's, a counter raid, one defending, or one beyond the day's own of its kind (a peak's second, the lean's
            // extra: Rhythm.ExtraStrikes); its escort and spotter with it.
            // ((1.0.3: the game master spawns what it needs, all three) On a side the game master owns
            // (OwnsRound) the day's own raid too: its spotter, bombers and escort may be brought when nothing of its own can fly them now. Its
            // limits are those above (the day's count, AirPace's days, the 4 h gap, 24 h per target) and the arrival's own (the rhythm's gate,
            // the air cap, the field and sight tests). On any other side the day's own raid flies with what exists, as before.)
            bool was = _airPaced, wasDefence = _airDefence;
            _airPaced = attack || kind == CounterStrike || kind == null || Today(ai, kind).Flown >= StrikesADay || OwnsRound(ai);
            _airDefence = kind == null && !attack;
            try
            {
                // (0.24.3) No spotter on it: one is sent first (when a raid could follow), and the raid waits for its contact.
                // ((Rework P4, D2: "While it holds him it is a raid's scout") The game master's shadow holding him is its spotter.)
                bool spotted = enemy.Spotted || !ForPlayer && _rhythm != null && Rhythm.RunsFor(_state, ai.SideId) && _rhythm.ShadowHolds(ai, enemy.MoverId);
                if (!spotted && attackId == 0)
                {
                    if (Launch(view, ai, AirRole.AntiShip, enemy.Position, RaidSize(enemy), AirMission.Strike, enemy.MoverId, least: StrikeLeast, probe: true))
                        SendSpotter(view, ai, enemy);
                    return false;
                }
                if (!Launch(view, ai, AirRole.AntiShip, enemy.Position, RaidSize(enemy), AirMission.Strike, enemy.MoverId, least: StrikeLeast))
                    return false;
                if (!attack)
                    ai.Struck[enemy.MoverId] = _state.Now;
                if (spaced && !attack)
                    ai.LastStrike = _state.Now;
                if (kind == CounterStrike)
                    Rhythm.CountCounterRaid(_state, ai);
                else if (kind != null)
                    CountStrike(ai, kind);
                if (!ForPlayer)
                    RaidsLaunched++;
                if (defended != null)
                    ai.DefenceRaids[defended] = _state.Now.Date;
                KeepSpotter(ai, enemy);
                Launch(view, ai, AirRole.AirSuperiority, enemy.Position, EscortFighters, AirMission.Escort, enemy.MoverId);
                return true;
            }
            finally
            {
                _airPaced = was;
                _airDefence = wasDefence;
            }
        }

        // (0.24.3: the aircraft whose sighting launches a raid stays on the target; a recon on a search saw
        // Convoy 7, the raid went at it on that sighting and the recon flew on, so nothing held the group when the raid arrived) The
        // flight that holds the group when the raid is launched (SideIntel.SpottedBy: an aircraft that holds it before a ship or
        // submarine) and is on a search switches to shadowing it (AirMission.Spot), until the raid is flown or it is at bingo. A ship
        // group or a submarine holding it stays as it is (it keeps the group on its sensors, or not, by its own course); a flight on
        // some other business (a spotter already, another mission) is left to it.
        // (0.25, audit F57: static, a strike that takes another target keeps its spotter too, AirMissionTask.Retarget.)
        private void KeepSpotter(SideAiState ai, KnownEnemy enemy) => KeepSpotter(_state, ai, enemy.MoverId);

        internal static void KeepSpotter(CampaignState state, SideAiState ai, int targetId)
        {
            if (!state.IntelOf(ai.SideId).SpottedBy.TryGetValue(targetId, out int holder))
                return;
            AirMissionTask task = ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.MoverId == holder && t.Mission == AirMission.Search);
            if (task == null || !(state.Flights.FirstOrDefault(f => f.Id == holder) is Flight flight) || flight.Returning)
                return;
            task.Mission = AirMission.Spot;
            task.TargetId = targetId;
            task.AimedAt = null;
            task.UpSince = state.Now;
        }

        // (0.24.3: spotter required, the AI more willing to build them) A recon or patrol aircraft sent to shadow a
        // group it wants to strike, SpotterOffNm out, until its contact reaches the bombers' plot (Detection: SideIntel.Spotted);
        // at most MaxSpotters up at once, one to a group.
        public const double SpotterOffNm = 80, SpotLeastHours = 2, SpotMostHours = 5;
        public const int MaxSpotters = 2;

        private void SendSpotter(SideView view, SideAiState ai, KnownEnemy enemy)
        {
            var spotters = ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Spot).ToList();
            // (0.25, audit F24: not at a contact too old to place by the time it gets there, SpotterFreshHours.)
            // ((Rework A)SpotterFreshHours of game time for any kind, not a sixth for a ship: it flies to the reckoned place.)
            if (spotters.Count >= MaxSpotters || spotters.Any(t => t.TargetId == enemy.MoverId) || (view.Now - enemy.Seen).TotalHours > SpotterFreshHours)
                return;
            Launch(view, ai, AirRole.Recon, enemy.Position, 1, AirMission.Spot, enemy.MoverId);
        }

        // ((1.0.3) Whether a spotter of `spec` at `nm` from its target holds it before it is
        // called home with no raid arming (AirMissionTask: SpotLeastHours up): at its cruise speed it reaches SpotterOffNm off the target within
        // SpotLeastHours. A spotter farther off was sent and called back short of its target every time (East Asia: the one Tu-95RT at Yelizovo,
        // 1,700 nm from a carrier group 340 nm off red's fields, 52 flights out of 53 never in hold range). Launch and AnyInReach.
        internal static bool SpotterInTime(AircraftSpec spec, double nm) =>
            spec != null && nm - SpotterOffNm <= spec.CruiseKnots * SpotLeastHours;

        // (0.23: 1 sortie against a convoy, 1 against an enemy fleet and 1 base strike per day, intercepts
        // and patrols untouched, not always at the same time of day; the 4 h gap kept; exempt when
        // defending; per enemy side) On top of the raids' pacing: StrikesADay strikes of each kind a campaign day (UTC), side-wide
        // (SideAiState.StrikesToday), at a convoy (ConvoyStrike), another group (FleetStrike) or a base (BaseStrike: StrikeBases),
        // none before that kind's earliest time that day (EarliestStrike). Raids defending (Defending) don't count;
        // interceptions, fighter patrols and cover, searches and escorts never do.
        public const int StrikesADay = 1;
        public const string ConvoyStrike = "convoy", FleetStrike = "fleet", BaseStrike = "base";
        // ((Rework P4) The game master's counter raids: never in StrikesToday nor MaxBaseStrikesPerPlan; Rhythm.CounterRaidAllowed.)
        public const string CounterStrike = "counter";
        public const double EarliestStrikeLatestHours = 20, DefendingNm = 100;

        // A kind's earliest strike on a day: a random minute of its first EarliestStrikeLatestHours, drawn from the campaign, the
        // side, the kind and the day (the same on every reading, another each day and kind).
        internal DateTime EarliestStrike(string sideId, string kind, DateTime day)
        {
            day = day.Date;
            var rng = new Random(Seed($"{_state.Definition.Seed}:{sideId}:{kind}:{day:yyyyMMdd}"));
            return day.AddMinutes(rng.Next((int)(EarliestStrikeLatestHours * 60)));
        }

        // Today's record of a kind's strikes, a new day's with its earliest time.
        private DayStrikes Today(SideAiState ai, string kind)
        {
            if (!ai.StrikesToday.TryGetValue(kind, out DayStrikes today) || today.Day != _state.Now.Date)
                ai.StrikesToday[kind] = today = new DayStrikes { Day = _state.Now.Date, Earliest = EarliestStrike(ai.SideId, kind, _state.Now) };
            return today;
        }

        // ((Rework P3, peaks: each kind of strike may fly twice a day there; the lean: one more air raid that day from its fields in
        // reach) The game master's extra strikes at `at` (null: anywhere they may be): Rhythm.ExtraStrikes. Never the player's commanders'.
        internal bool DayAllows(SideAiState ai, string kind, GeoPoint? at = null) =>
            Today(ai, kind) is DayStrikes today && _state.Now >= today.Earliest
            && today.Flown < StrikesADay + (ForPlayer || !Cast.GameMasterSide(_state, ai.SideId) ? 0 : Rhythm.ExtraStrikes(_state, ai, kind, at))
            // ((1.0.1 package 7: a third of the missions) Only on its air days: AirPace.)
            && AirPace.Day(_state, ai.SideId, kind, _state.Now);

        private void CountStrike(SideAiState ai, string kind) => Today(ai, kind).Flown++;

        // A raid defending (0.23: strikes against a landing force at the AI's base, or a group attacking its base): at a
        // landing force or any group (not a convoy) within DefendingNm of one of its bases, depots included, whoever plans it; a
        // landing force farther out isn't at its base. Not Defend's wider ThreatNm: a group off its own port within 300 nm of a
        // red base isn't attacking it.
        private bool Defending(SideView view, KnownEnemy e) =>
            e.Kind == ContactKind.Surface && !KnownConvoy(e) && NearestBaseNm(view, e.Position) <= DefendingNm;

        // While it knows little of the enemy, patrol and reconnaissance aircraft sweep towards his nearest bases. Whether it
        // has any to (a squadron of its with patrol aircraft or a recon loadout, ready or not: busy or resting aircraft will
        // go in their turn; ScoutBySea sends ships only when it has none).
        private bool Scout(SideView view, SideAiState ai)
        {
            bool able = view.Squadrons.Any(s => _state.OwnerOf(s.BaseId) == view.SideId && s.Airframes.Select(a => a.UnitIni).Distinct().Any(u => Scouting(u)));
            // ((Rework P3: the enemy's scouting stall) What its units hold (Picture), not the plan's truth.)
            if (Picture(view).Count(e => e.Kind != ContactKind.Air && Holds(view, e)) >= FewContacts)
                return able;
            // ((1.0.1 package 6, S1: whatever it needs for the mission) None of its own: the game master's side brings
            // one patrol or recon aircraft's search (BringScout, through the rhythm's gate); else its ships scout, as before.)
            // ((1.0.1, game master takeover, package 5: no need for a scout on fixed targets) Not on a side the game master owns: it
            // knows his bases; a raid's spotter is still sent before a raid at sea (SendSpotter).)
            if (!able)
                return !OwnsRound(ai) && BringScout(view, ai);
            List<BaseDefinition> enemyBases = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != view.SideId).ToList();
            foreach (AirRole role in new[] { AirRole.Recon, AirRole.Asw })
            {
                foreach (Squadron squadron in view.Squadrons.Where(s => Rested(ai, s) && LoadoutFor(s, role).Loadout != null))
                {
                    if (ai.Tasks.OfType<AirMissionTask>().Any(t => t.SquadronId == squadron.Id))
                        continue;
                    GeoPoint field = _state.Position(_state.Base(squadron.BaseId));
                    BaseDefinition toward = enemyBases.OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), field)).FirstOrDefault();
                    if (toward == null)
                        return able;
                    var (unit, loadout) = LoadoutFor(squadron, role);
                    double radius = _catalog.Aircraft(unit).RangeNm(_catalog.Aircraft(unit).Loadout(loadout)) * 0.35;
                    double nm = GeoPoint.DistanceNm(field, _state.Position(toward));
                    GeoPoint point = GeoPoint.Offset(field, GeoPoint.BearingDeg(field, _state.Position(toward)), Math.Min(radius, nm * 0.7));
                    LaunchFrom(ai, squadron, unit, loadout, point, 1, AirMission.Search, 0);
                    ai.SquadronFlew[squadron.Id] = _state.Now.AddHours(ScoutEveryHours - SquadronRestHours);
                }
            }
            return able;
        }

        // --- Air missions -----------------------------------------------------------------------------------

        private bool Rested(SideAiState ai, Squadron squadron) =>
            !ai.SquadronFlew.TryGetValue(squadron.Id, out DateTime flew) || (_state.Now - flew).TotalHours >= SquadronRestHours;

        // A type of the squadron with ready aircraft and a loadout for the role, or nulls. Patrol aircraft (MPA) search
        // with whatever they carry.
        // ((1.0.1 d2-loadouts) `reaches`: for an anti-ship pick, the longest-reaching among the loadouts whose radius reaches the
        // mission's point (Launch's own test), not the longest of all, which a nearer target's radius test could then drop.)
        private (string Unit, string Loadout) LoadoutFor(Squadron squadron, AirRole role, Func<LoadoutSpec, bool> fits = null, Func<AircraftSpec, LoadoutSpec, bool> reaches = null)
        {
            // (0.24.1, B1: a runway out stops every launch, the AI's too) None from a field whose runway is out: no strike, intercept,
            // patrol, search, ferry nor cover is planned from it (every one asks here), and the fighters there don't count as reach
            // (CommanderFront.UnderOurFighters).
            if (BaseStrikes.Grounded(_state, squadron.BaseId))
                return (null, null);
            // (0.22 R5: never a tanker, Sim/Tankers: the AI doesn't fly them.)
            // ((1.0.1 frontSupport) Not a type whose ready aircraft a land front holds, all of them: Sim/FrontSupports.Reserved.)
            foreach (var type in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && !Sim.Tankers.IsTanker(_state.Definition, a.UnitIni)).GroupBy(a => a.UnitIni)
                         .Where(g => g.Count() > Sim.FrontSupports.Reserved(_state, squadron, g.Key)))
            {
                AircraftSpec spec = _catalog.Aircraft(type.Key);
                // (0.22.1) Only a loadout that carries what the role needs: not a Su-24M's empty "Gun" as a fighter. ((1.0.1 loadouts) And in
                // service by the campaign's date.)
                List<LoadoutSpec> inService = spec.LoadoutsIn(_state.Now.Year);
                // ((1.0.1 d2-loadouts) An anti-ship one the longest-reaching: AirRoles.Pick.)
                LoadoutSpec loadout = AirRoles.Pick(inService, role, _catalog,
                    role == AirRole.AntiShip && reaches != null ? l => (fits == null || fits(l)) && reaches(spec, l) : fits);
                if (loadout == null && role == AirRole.Recon && spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase)))
                    loadout = inService.FirstOrDefault();
                if (loadout != null)
                    return (type.Key, loadout.Name);
            }
            return (null, null);
        }

        // Fly `count` aircraft of the role from the squadron best placed (ready, the point within its combat radius: a
        // third of its range with the loadout); false if none can. Fighters fly whenever a pair of their ready aircraft
        // isn't taken by another mission (their turnaround is their rest); other squadrons fly one mission at a time,
        // SquadronRestHours apart. (0.22 R4b, the losing experiment: a field short of stocks refused the same mission round after
        // round) Only as many as its field's stocks arm (Logistics.CanArm, as AirOperations.Prepare will ask), and not a squadron
        // whose field refused it this mission within AirRefusedHours (SideAiState.AirRefused, CampaignAI).
        public const double AirRefusedHours = 6;

        public static string RefusedKey(int squadronId, AirMission mission) => $"{squadronId}:{mission}";

        // (0.23) `launchFrom`: where a squadron's aircraft with a loadout let go at `point` from their field (a stand-off
        // strike's launch point, BaseStrikes.LaunchPoint); the point is in reach when that is.
        private bool Launch(SideView view, SideAiState ai, AirRole role, GeoPoint point, int count, AirMission mission, int targetId, bool standing = false,
                            Func<LoadoutSpec, bool> fits = null, string baseId = null, int least = 0, Func<GeoPoint, LoadoutSpec, GeoPoint> launchFrom = null, bool probe = false)
        {
            // ((Tutorial lessons: grounded until Free play) Nothing of a side the lessons ground: Sim/Lessons.Grounds.)
            if (Sim.Lessons.Grounds(_state, view.SideId))
                return false;
            bool fighters = role == AirRole.AirSuperiority;
            int fewest = Math.Max(least, standing ? 4 : fighters ? 2 : 1);
            bool Refused(Squadron s) => ai.AirRefused.TryGetValue(RefusedKey(s.Id, mission), out DateTime when) && (_state.Now - when).TotalHours < AirRefusedHours;
            double NmFrom(Squadron s, LoadoutSpec loadout)
            {
                GeoPoint field = _state.Position(_state.Base(s.BaseId));
                return GeoPoint.DistanceNm(field, launchFrom == null ? point : launchFrom(field, loadout));
            }
            // ((Rework F2) The player's base commanders (ManyLooks, their instance only): a patrol, recon or early-warning squadron flies a
            // search or a watch with any of its aircraft free, as fighters fly, not one mission at a time; strikes keep the rule.)
            bool looks = ManyLooks && role is AirRole.Asw or AirRole.Recon or AirRole.Support && mission is AirMission.Search or AirMission.Cover;            var best = view.Squadrons
                .Where(s => _state.OwnerOf(s.BaseId) == view.SideId && !Refused(s) && (fighters || looks || (Rested(ai, s) && !ai.Tasks.OfType<AirMissionTask>().Any(t => t.SquadronId == s.Id))))
                .Select(s => (Squadron: s, Pick: LoadoutFor(s, role, fits, (spec, l) => NmFrom(s, l) <= spec.RangeNm(l) / 3)))
                .Where(x => x.Pick.Loadout != null)
                // ((Audit L04) The point in its radius first: its free aircraft and its stocks only for a squadron that reaches it.)
                .Select(x => (x.Squadron, x.Pick, Loadout: _catalog.Aircraft(x.Pick.Unit).Loadout(x.Pick.Loadout)))
                .Select(x => (x.Squadron, x.Pick, x.Loadout, Nm: NmFrom(x.Squadron, x.Loadout), Radius: _catalog.Aircraft(x.Pick.Unit).RangeNm(x.Loadout) / 3))
                // ((1.0.3) A spotter only from where it holds its target before it is called home: SpotterInTime. Every
                // side's commanders; the player's own launches (AIR OPS, Sim/Missions) never come here.)
                .Where(x => x.Nm <= x.Radius && (mission != AirMission.Spot || SpotterInTime(_catalog.Aircraft(x.Pick.Unit), x.Nm)))
                .Select(x => (x.Squadron, x.Pick, x.Loadout, x.Nm, Free: Untaken(ai, x.Squadron, x.Pick.Unit)))
                .Where(x => x.Free >= fewest)
                // ((Rework F2b) The player's base commanders above the reserve he keeps: StockFor.)
                .Select(x => (x.Squadron, x.Pick, x.Free, x.Nm, Arms: Logistics.CanArm(StockFor(x.Squadron.BaseId), _catalog, x.Loadout, Math.Min(count, x.Free))))
                .Where(x => x.Arms >= Math.Min(fewest, count))
                .OrderBy(x => x.Nm)
                .FirstOrDefault();
            // ((Rework P8, package C) None of its fields' squadrons can: a raid or its spotter off one of the game master's carriers
            // (CommanderDecks), the same limits already passed.)
            // ((1.0.1 package 6: whatever it needs for the mission, just like ships) Nor its carriers: the game master's air arrival
            // for one of the rhythm's air missions (CommanderAirArrivals, Rhythm.AirArrival).)
            if (best.Squadron == null)
                return !standing && (DeckLaunch(ai, role, point, count, mission, targetId, fits, baseId, least, launchFrom, probe)
                                     || AirArrival(view, ai, role, point, count, mission, targetId, fits, baseId, fewest, launchFrom, probe));
            // (0.24.3) Only whether some squadron could (a raid's spotter is sent only when the raid could follow).
            if (probe)
                return true;
            LaunchFrom(ai, best.Squadron, best.Pick.Unit, best.Pick.Loadout, point, Math.Min(count, Math.Min(best.Free, Math.Max(best.Arms, 1))), mission, targetId, rest: !fighters && !looks, standing, baseId);
            return true;
        }

        // (0.22: airfield strikes on both sides; the AI strikes fields before its landings, and opportunistically) Strikes
        // on the enemy's bases (Sim/BaseStrikes, flown as the player's Strike a base):
        // - before each of its landings once it has sailed (at sea, past its NotBefore: struck while the
        //   landing still waited in port, they gave it away), and round its feints' targets (Feint, SideAiState.Feints) too: the
        //   enemy's airfields within LandingFieldsNm of the target, those with the most aircraft it knows of first (KnownAircraft),
        //   then the nearest;
        // - every BaseStrikeEveryHours, the enemy's airfields it knows aircraft at, nearest its own bases first.
        // Each field at most every BaseStrikeRespiteHours, none where its strikes lost aircraft lately (StrikeCostly, as its
        // standing patrols' stations: SideAiState.StrikeLosses), MaxBaseStrikesPerPlan a round; a squadron with a strike loadout
        // (BaseStrikes.StrikeLoadout) and weapons for targets ashore, the base within a third of its range, StrikeBaseLeast to
        // StrikeBaseFlight aircraft (Launch), with EscortFighters sweeping over the field ahead of them when any reach it.
        public const double LandingFieldsNm = 300, BaseStrikeEveryHours = 12, BaseStrikeRespiteHours = 24, FeintStrikeHours = 48, KnownAirNm = 300;
        public const int MaxBaseStrikesPerPlan = 1, StrikeBaseFlight = 4, StrikeBaseLeast = 2;

        // (0.22, N6: the player's ports were a sanctuary) And now and then the enemy's ports and
        // naval bases holding groups it knows of (KnownGroups), with the fields, nearest its bases first, by the same rules.
        public const double KnownInPortNm = 30;

        private void StrikeBases(SideView view, SideAiState ai)
        {
            // ((Rework P4, A6) The return strike first: apart from the day's base strike and this round's count.)
            ReturnStrikes(view, ai);
            List<BaseDefinition> enemyFields = _state.Definition.bases
                .Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != view.SideId).ToList();
            List<BaseDefinition> enemyPorts = _state.Definition.bases
                .Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != view.SideId).ToList();
            // (0.23: 1 base strike per day) Before a landing too (only defending is exempt); checked again at each launch.
            if (enemyFields.Count + enemyPorts.Count == 0 || !DayAllows(ai, BaseStrike))
                return;
            var goals = new List<BaseDefinition>();
            // ((Rework P6, A2) Not for a game master's side after its takeover: its landings' cover is the peak that comes with them, no
            // airfield strikes before a landing nor at a feint's decoy (its keyed landings, F7's among them, and an older save's alike).)
            if (!GameMasterLands(ai))
            {
                foreach (InvasionTask landing in ai.Tasks.OfType<InvasionTask>().Where(t => !t.Landed && !t.Homeward && _state.Now >= t.NotBefore))
                    if (_state.TaskForces.FirstOrDefault(t => t.Id == landing.MoverId) is TaskForce group && group.AtSea && _state.Base(landing.BaseId) is BaseDefinition goal)
                        goals.Add(goal);
                goals.AddRange(ai.Feints.Where(f => (_state.Now - f.Value).TotalHours < FeintStrikeHours).Select(f => _state.Base(f.Key)).Where(b => b != null));
            }
            var targets = new List<(BaseDefinition Base, bool Landing)>();
            // ((Rework P4, B8, My calls: "The peak's raids on the port where his fleet lies need no scout first") The doorstep peak's port first,
            // whatever groups it knows there, the peak's two base strikes of the day (Rhythm.ExtraStrikes) both at it: its 24 h respite and the
            // BaseStrikeEveryHours gap lifted for it, every other rule kept.)
            BaseDefinition door = !ForPlayer && Rhythm.RunsFor(_state, ai.SideId) && Rhythm.PeakUnderWay(_state, ai) is Peak { Doorstep: string doorId }
                                  && enemyPorts.FirstOrDefault(p => p.id == doorId) is BaseDefinition doorPort ? doorPort : null;
            if (door != null)
                targets.Add((door, false));
            // ((Rework P6, D4) A lane offensive's depot (or his farthest supplied naval base), once in the offensive, in the day's base strike: no
            // extra strike, every other rule kept.)
            if (!ForPlayer && EnemyLandings.OffensiveDepot(_state, ai) is BaseDefinition depot && enemyPorts.Contains(depot))
                targets.Add((depot, false));
            // (0.22 R4b, the losing experiment: of its strikes on fields, most found them empty) Only fields it knows aircraft at, or
            // (unknown is not empty) under the fog hasn't looked at lately; never one it knows empty.
            foreach (BaseDefinition goal in goals.Distinct())
                targets.AddRange(enemyFields.Where(f => GeoPoint.DistanceNm(At(f), At(goal)) <= LandingFieldsNm && (KnownAircraft(view, f) > 0 || UnknownField(view, f)))
                    .OrderByDescending(f => KnownAircraft(view, f)).ThenBy(f => GeoPoint.DistanceNm(At(f), At(goal))).Select(f => (f, true)));
            if ((_state.Now - ai.LastBaseStrike).TotalHours >= BaseStrikeEveryHours && view.Bases.Count > 0)
            {
                List<(BaseDefinition, bool)> others = enemyFields.Where(f => KnownAircraft(view, f) > 0).Concat(enemyPorts.Where(p => KnownGroups(view, p) > 0))
                    .Where(f => !_state.IsDepot(f)).OrderBy(f => view.Bases.Min(b => GeoPoint.DistanceNm(At(b), At(f)))).Select(f => (f, false)).ToList();
                // ((Rework N5: the AI's bombers go against the player's depots) And the enemy's supply depots (bases both sides know,
                // their lanes shown to both), the most important first (EnemyDepots); taking turns with the others: after a strike on a depot,
                // the fields and ports come first. Within the same limits (a day's base strike, MaxBaseStrikesPerPlan, the respite, StrikeCostly).)
                List<(BaseDefinition, bool)> depots = EnemyDepots(view).Select(d => (d, false)).ToList();
                targets.AddRange(ai.LastBaseStrikeDepot ? others.Concat(depots) : depots.Concat(others));
            }
            int flown = 0;
            var tried = new HashSet<string>();
            // ((1.0.1, game master takeover, package 5: share the one strike: one land strike a day,
            // base or rail junction, whichever matters more) On a side the game master owns: no base in a region in Back's quiet (Rhythm.Quiet; the
            // doorstep peak's port aside, the peak's own); and its rail strike is the day's one land strike, tried after the rhythm's own ports (the
            // doorstep's, the offensive's depot) and before the other bases: a junction or depot that starves a front its side fights on (LandRail.
            // AiTargets) matters more to the war than a field or port struck for its own sake (FlyRail as a BaseStrike). Every other side as before.
            bool owned = OwnsRound(ai);
            int railAt = owned ? targets.Count(t => t.Base == door || EnemyLandings.OffensiveDepot(_state, ai) is BaseDefinition d && t.Base == d) : -1;
            for (int i = 0; i <= targets.Count; i++)
            {
                if (i == railAt && flown < MaxBaseStrikesPerPlan && DayAllows(ai, BaseStrike) && _strikes?.Fronts is LandFronts landFronts && landFronts.On
                    && landFronts.Rail is LandRail rail && rail.On && FlyRail(view, ai, rail, BaseStrike, quiet: true))
                    return;
                if (i == targets.Count)
                    break;
                var (field, beforeLanding) = targets[i];
                if (flown >= MaxBaseStrikesPerPlan || !DayAllows(ai, BaseStrike))
                    return;
                // ((Rework P3) A peak's second base strike only there.)
                if (!DayAllows(ai, BaseStrike, At(field)) || !tried.Add(field.id))
                    continue;
                if (owned && field != door && Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, At(field))))
                    continue;
                // (The doorstep port's two strikes of the peak still StrikeEveryHours apart.)
                if (ai.StruckBases.TryGetValue(field.id, out DateTime last) && (_state.Now - last).TotalHours < (field != door ? BaseStrikeRespiteHours : StrikeEveryHours)
                    || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == field.id)
                    || _state.Salvos.Any(s => s.SideId == view.SideId && s.BaseId == field.id))
                    continue;
                // ((Rework N5b) Its aircraft can't fly it (costly there, or none in reach): a group of its with land-attack missiles
                // in reach fires at it instead (SeaStrike), as one of its base strikes.)
                if (StrikeCostly(ai, field))
                {
                    if (!SeaStrike(view, field))
                        continue;
                    Struck(ai, field, beforeLanding);
                    flown++;
                    continue;
                }
                if (!FlyBaseStrike(view, ai, field))
                {
                    if (!SeaStrike(view, field))
                        continue;
                    Struck(ai, field, beforeLanding);
                    flown++;
                    continue;
                }
                Struck(ai, field, beforeLanding);
                flown++;
            }
        }

        // An air strike flown at `field` (Launch: a squadron with a strike loadout and weapons for targets ashore, StrikeBaseLeast to
        // StrikeBaseFlight aircraft), its fighters sweeping ahead; false: none could fly it.
        // ((1.0.1 package 6, M2) `counter`: the return strike (ReturnStrikes). The game master may bring aircraft for
        // it (Commander.AirArrival), and for a strike beyond the day's own base strike (the doorstep peak's second); its sweep with it.)
        private bool FlyBaseStrike(SideView view, SideAiState ai, BaseDefinition field, bool counter = false)
        {
            bool was = _airPaced;
            _airPaced = counter || Today(ai, BaseStrike).Flown >= StrikesADay;
            try
            {
                return FlyBaseStrikePaced(view, ai, field);
            }
            finally
            {
                _airPaced = was;
            }
        }

        private bool FlyBaseStrikePaced(SideView view, SideAiState ai, BaseDefinition field)
        {
            // (0.23) A stand-off strike is in reach when its launch point is (BaseStrikes.LaunchPoint), not the field.
            GeoPoint LaunchFrom(GeoPoint home, LoadoutSpec l)
            {
                var (release, nearest) = BaseStrikes.ReleaseOf(l.Weapons, _catalog);
                return BaseStrikes.LaunchPoint(At(field), home, release, nearest);
            }
            // ((1.0.1 package 7: the AI estimates losses before raiding) The base's SAM sites reckoned first (StrikePlanAgainst): stand-off
            // loads only, more aircraft, or not this base this round.)
            if (!(StrikePlanAgainst(view, field) is var (standOffOnly, count)))
                return false;
            if (!Launch(view, ai, AirRole.Strike, At(field), count, AirMission.StrikeBase, 0,
                        fits: l => BaseStrikes.StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true)
                                   && (!standOffOnly || BaseStrikes.ReleaseOf(l.Weapons, _catalog).Release > BaseStrikes.OverNm), baseId: field.id,
                        least: StrikeBaseLeast, launchFrom: LaunchFrom))
                return false;
            // Fighters sweep over the field ahead of it, if any reach it (as an anti-ship strike's: StrikeAt). (0.23, the audit:
            // with stand-off missiles they would come over the field alone after the strike) To its launch point from its field
            // instead, and home with it (AirMissionTask: its BaseId, the strike's); none when it lets go over its own field.
            AirMissionTask strike = ai.Tasks.OfType<AirMissionTask>().LastOrDefault(t => t.Mission == AirMission.StrikeBase && t.BaseId == field.id);
            Squadron striker = strike == null ? null : _state.Squadron(strike.SquadronId);
            GeoPoint home = striker == null ? At(field) : At(_state.Base(striker.BaseId));
            GeoPoint sweep = striker == null ? At(field) : LaunchFrom(home, _catalog.Aircraft(strike.UnitIni).Loadout(strike.LoadoutName));
            if (striker == null || GeoPoint.DistanceNm(sweep, home) > BaseStrikes.ReleaseSlackNm)
                Launch(view, ai, AirRole.AirSuperiority, sweep, EscortFighters, AirMission.Escort, 0, baseId: field.id);
            return true;
        }

        // (Rework P4, A6: a return strike; the salvo answered like an air raid; counter raids on top) The game
        // master's answer to each strike of his on one of its bases (Rhythm.OnStrikeLanded, RhythmState.StruckFrom), within Rhythm.
        // ReturnStrikeHours, as a counter raid (Rhythm.CounterRaidAllowed: CounterRaidsPerDay a day, the 4 h gap; never the day's base strike,
        // MaxBaseStrikesPerPlan nor the day's fleet raid): his field first, whatever aircraft it knows there, the day's earliest time and the
        // BaseStrikeEveryHours gap lifted, the field's respite and StrikeCostly kept (aircraft only: no missiles from the sea for it); off a deck
        // or from a salvo, a raid at that ship group by StrikeAt's rules (a spotter holding it first, else one sent; the 24 h per target).
        // Always, no roll; answered once. Nothing at a target in a region in Back's quiet; barred, it waits for a later plan inside its
        // window. Only for a side the game master runs for (Rhythm.RunsFor), never the player's commanders.
        private void ReturnStrikes(SideView view, SideAiState ai)
        {
            if (ForPlayer || !Rhythm.RunsFor(_state, ai.SideId))
                return;
            List<StruckFrom> records = ai.Rhythm.StruckFrom;
            records.RemoveAll(s => s.Answered || (_state.Now - s.At).TotalHours >= Rhythm.ReturnStrikeHours);
            // (Those of his own command first in Career (his task force's), else in their order.)
            foreach (StruckFrom record in records.OrderBy(s => Rhythm.MineGroup(ai.Rhythm, Rhythm.Recorded(_state, s.TaskForceId, s.LeadHullId)?.Id ?? 0) ? 0 : 1).ToList())
            {
                if (!Rhythm.CounterRaidAllowed(_state, ai))
                    return;
                if (record.FieldId != null)
                {
                    BaseDefinition field = _state.Base(record.FieldId);
                    if (field == null || _state.OwnerOf(field.id) == null || _state.OwnerOf(field.id) == ai.SideId)
                    {
                        records.Remove(record);
                        continue;
                    }
                    // (No longer held for a timed attack's raid: no raid waits for it.)
                    if (Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, At(field)))
                        || ai.StruckBases.TryGetValue(field.id, out DateTime last) && (_state.Now - last).TotalHours < BaseStrikeRespiteHours
                        || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == field.id)
                        || StrikeCostly(ai, field) || !FlyBaseStrike(view, ai, field, counter: true))
                        continue;
                    ai.StruckBases[field.id] = _state.Now;
                    Rhythm.CountCounterRaid(_state, ai);
                    LandStrikesMade++;
                    record.Answered = true;
                    continue;
                }
                if (!(Rhythm.Recorded(_state, record.TaskForceId, record.LeadHullId) is TaskForce his) || !his.AtSea
                    || Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, his.Position))
                    || !(view.Enemies.FirstOrDefault(e => e.MoverId == his.Id) is KnownEnemy enemy))
                    continue;
                if (StrikeAt(view, ai, enemy, spaced: true, counter: true))
                    record.Answered = true;
            }
        }

        // (Rework I3: junctions and depots are strike targets for both sides' air and missiles;
        // a few land targets, it is a naval game in the end; only where it starves a front its side is fighting on.
        // Keep it simple and capped.) Strikes on the enemy's rail: one a campaign day at most (RailStrike, StrikesADay, its earliest time drawn
        // as the others'), at the best of LandRail.AiTargets (an enemy-held junction or depot whose cut starves AiLeastStarved or more of the
        // enemy's line cells facing its own; AiMostPerDay looked at, the next when no squadron reaches the first), none struck within
        // BaseStrikeRespiteHours nor already a strike's; a squadron with a strike loadout and weapons for targets ashore within a third of its
        // range (Launch), StrikeBaseLeast to StrikeBaseFlight aircraft. No escort: no fighters sit over a rail node.
        public const string RailStrike = "rail";

        private void StrikeRail(SideView view, SideAiState ai, AiContext context)
        {
            LandRail rail = context?.Missions?.Strikes?.Fronts is LandFronts fronts && fronts.On ? fronts.Rail : null;
            if (rail == null || !rail.On || !DayAllows(ai, RailStrike))
                return;
            FlyRail(view, ai, rail, RailStrike);
        }

        // The rail strike itself (StrikeRail's), counted as `kind`: RailStrike on its own day, or ((1.0.1, game master takeover, package 5)
        // BaseStrike, the day's one land strike of a side the game master owns: StrikeBases). `quiet`: none at a node in a region in Back's quiet.
        // Whether one was flown or fired.
        private bool FlyRail(SideView view, SideAiState ai, LandRail rail, string kind, bool quiet = false)
        {
            // ((Performance first) Looked at once a game hour at most, nothing found or flown.)
            if ((_state.Now - ai.RailLooked).TotalHours < 1)
                return false;
            ai.RailLooked = _state.Now;
            foreach (var (node, _) in rail.AiTargets(view.SideId, LandRail.AiMostPerDay))
            {
                string key = RailStrike + ":" + node.id;
                if (ai.StruckBases.TryGetValue(key, out DateTime last) && (_state.Now - last).TotalHours < BaseStrikeRespiteHours
                    || ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeRail && t.RailNodeId == node.id)
                    || _state.Salvos.Any(s => s.SideId == view.SideId && s.RailNodeId == node.id))
                    continue;
                var at = new GeoPoint(node.lat, node.lon);
                if (quiet && Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, at)))
                    continue;
                GeoPoint LaunchFrom(GeoPoint home, LoadoutSpec l)
                {
                    var (release, nearest) = BaseStrikes.ReleaseOf(l.Weapons, _catalog);
                    return BaseStrikes.LaunchPoint(at, home, release, nearest);
                }
                // (No squadron reaches it: a group's land-attack missiles from the sea, as SeaStrike for a base.)
                if (!Launch(view, ai, AirRole.Strike, at, StrikeBaseFlight, AirMission.StrikeRail, 0,
                            fits: l => BaseStrikes.StrikeLoadout(l.Name) && l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true),
                            least: StrikeBaseLeast, launchFrom: LaunchFrom))
                {
                    if (!SeaStrikeRail(view, node))
                        continue;
                }
                else if (ai.Tasks.OfType<AirMissionTask>().LastOrDefault(t => t.Mission == AirMission.StrikeRail && t.RailNodeId == null) is AirMissionTask task)
                    task.RailNodeId = node.id;
                ai.StruckBases[key] = _state.Now;
                CountStrike(ai, kind);
                if (!ForPlayer)
                    LandStrikesMade++;
                return true;
            }
            return false;
        }

        // A base strike made (by air or from the sea): remembered for its respite, counted in the day's, and (one for its own sake) when.
        private void Struck(SideAiState ai, BaseDefinition field, bool beforeLanding)
        {
            ai.StruckBases[field.id] = _state.Now;
            CountStrike(ai, BaseStrike);
            if (!ForPlayer)
                LandStrikesMade++;
            if (!beforeLanding)
            {
                ai.LastBaseStrike = _state.Now;
                ai.LastBaseStrikeDepot = _state.IsDepot(field);
            }
        }

        // The enemy's aircraft it knows of at a field: without the fog, those based there; under it, the enemy flights it has
        // seen within KnownAirNm of it (where they came from, as far as it can tell). (0.22 R4b, the losing experiment: of its base
        // strikes, most found the field empty, every flight seen counted at every field within 300 nm of it) Under the fog, what a
        // flight of its saw on the ground there lately (Invasions.Known, within RouteDanger.SeenHours: Invasions.LookAtBases), else
        // the flights seen within KnownAirNm for which it is the nearest of the enemy's fields. (R4b: an old look
        // outweighed the flights seen since) The more of what it saw there and the flights so seen since that look.
        // ((1.0.5, A1: NOT what enemy bases hold: that stays what the side has seen) An allied truth view reads the bases from its
        // fog companion (SideView.Seen), here, in UnknownField and in KnownGroups.)
        internal int KnownAircraft(SideView view, BaseDefinition field)
        {
            view = view.Seen ?? view;
            if (!view.FogOfWar)
                return _state.Squadrons.Where(s => s.BaseId == field.id && s.SideId != view.SideId).Sum(s => s.Airframes.Count);
            BaseSighting seen = _invasions.Known(view.SideId, field) is BaseSighting s && s.ForcesAt is DateTime at0 && (_state.Now - at0).TotalHours <= RouteDanger.SeenHours ? s : null;
            DateTime since = seen?.ForcesAt ?? DateTime.MinValue;
            GeoPoint at = At(field);
            List<KnownEnemy> near = view.Enemies.Where(e => e.Kind == ContactKind.Air && e.Seen > since && GeoPoint.DistanceNm(e.Position, at) <= KnownAirNm).ToList();
            if (near.Count == 0)
                return seen?.Aircraft ?? 0;
            List<GeoPoint> fields = _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) is string owner && owner != view.SideId).Select(At).ToList();
            double Here(KnownEnemy e) => GeoPoint.DistanceNm(e.Position, at);
            int flights = near.Where(e => fields.All(f => GeoPoint.DistanceNm(e.Position, f) >= Here(e) - 0.01)).Sum(e => Math.Max(1, e.Count));
            return Math.Max(seen?.Aircraft ?? 0, flights);
        }

        // (0.22 R4b: unknown is not empty) An enemy field it hasn't looked at within RouteDanger.SeenHours, under the fog.
        private bool UnknownField(SideView view, BaseDefinition field) =>
            (view.Seen ?? view).FogOfWar && !(_invasions.Known(view.SideId, field) is BaseSighting seen && seen.ForcesAt is DateTime looked && (_state.Now - looked).TotalHours <= RouteDanger.SeenHours);

        // The enemy's groups it knows of in a port: without the fog, those there; under it, its contacts on surface groups last
        // seen within KnownInPortNm of it (not aircraft, not submarines).
        // ((Rework P1) Without the fog: the view's enemy groups in port, SideView.EnemiesInPort, the truth's view.)
        private int KnownGroups(SideView view, BaseDefinition port) => view.Seen != null ? KnownGroups(view.Seen, port)
            : !view.FogOfWar
            ? view.EnemiesInPort.Count(t => _invasions.Place(port).Any(x => x.id == t.PortId))
            : view.Enemies.Count(e => e.Kind == ContactKind.Surface && GeoPoint.DistanceNm(e.Position, At(port)) <= KnownInPortNm);

        // A field where its strikes lost aircraft lately (SideAiState.StrikeLosses, by field: Sim/BaseStrikes over it, Battles
        // on the way): left alone CapLossHours for each aircraft lost there, CapLossMostHours at most, from the last loss.
        private bool StrikeCostly(SideAiState ai, BaseDefinition field)
        {
            List<CapLoss> there = ai.StrikeLosses.Where(l => GeoPoint.DistanceNm(l.At, At(field)) < 1).ToList();
            if (there.Count == 0)
                return false;
            double hours = Math.Min(CapLossMostHours, CapLossHours * there.Sum(l => l.Aircraft));
            return (_state.Now - there.Max(l => l.When)).TotalHours < hours;
        }

        // StandingCaps fighter patrols of two in the air at all times: over points CapForwardNm out from its bases nearest the
        // enemy's (towards the nearest of his), CapApartNm apart and from any other patrol of its; one turning for home is
        // relieved at the next round. As many as its fighters in reach can fly (Launch), from a squadron with a pair more
        // ready than it sends (kept back for interceptions).
        private void StandingPatrols(SideView view, SideAiState ai)
        {
            List<AirMissionTask> caps = ai.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Cap).ToList();
            bool OnStation(AirMissionTask t) => t.MoverId == 0 || _state.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight f && !f.Returning;
            int up = caps.Count(t => t.Standing && OnStation(t));
            List<GeoPoint> enemy = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != view.SideId).Select(b => _state.Position(b)).ToList();
            if (up >= StandingCaps || enemy.Count == 0)
                return;
            List<GeoPoint> taken = caps.Where(OnStation).Select(t => t.Point).ToList();
            foreach (BaseDefinition b in view.Bases.OrderBy(b => enemy.Min(e => GeoPoint.DistanceNm(_state.Position(b), e))))
            {
                if (up >= StandingCaps)
                    return;
                GeoPoint at = _state.Position(b);
                GeoPoint toward = enemy.OrderBy(e => GeoPoint.DistanceNm(at, e)).First();
                GeoPoint point = GeoPoint.Offset(at, GeoPoint.BearingDeg(at, toward), Math.Min(CapForwardNm, GeoPoint.DistanceNm(at, toward) / 2));
                if (taken.Any(p => GeoPoint.DistanceNm(p, point) < CapApartNm) || Costly(ai, point)
                    // ((1.0.1 package 7) Launched and relieved only inside the side's window of the day (AirPace.PatrolHour, one for all its stations:
                    // a window a station let some station be up at every hour, S2).)
                    || !AirPace.PatrolHour(_state, view.SideId, "standing", _state.Now))
                    continue;
                if (Launch(view, ai, AirRole.AirSuperiority, point, 2, AirMission.Cap, 0, standing: true))
                {
                    taken.Add(point);
                    up++;
                }
            }
        }

        // A station where its patrols lost aircraft lately (SideAiState.CapLosses): left alone CapLossHours for each aircraft
        // lost there, CapLossMostHours at most, from the last loss (0.22: its pairs were shot down at the same station day
        // after day).
        // ((Rework F2) `nm`: how near a loss counts, CapLoss.SameStationNm unless given (a base commander's pair pulled back over its field:
        // BaseCommand.CapStation).)
        private bool Costly(SideAiState ai, GeoPoint station, double nm = CapLoss.SameStationNm)
        {
            List<CapLoss> there = ai.CapLosses.Where(l => GeoPoint.DistanceNm(l.At, station) <= nm).ToList();
            if (there.Count == 0)
                return false;
            double hours = Math.Min(CapLossMostHours, CapLossHours * there.Sum(l => l.Aircraft));
            return (_state.Now - there.Max(l => l.When)).TotalHours < hours;
        }

        // A squadron's ready aircraft of a type less those its missions not yet launched will take ((1.0.1 frontSupport) and those a land front
        // holds for its next sortie: Sim/FrontSupports.Reserved; the player's base commanders fly the rest).
        private int Untaken(SideAiState ai, Squadron squadron, string unit) =>
            squadron.Airframes.Count(a => a.UnitIni == unit && a.Status == AirframeStatus.Ready)
            - ai.Tasks.OfType<AirMissionTask>().Where(t => !t.Launched && t.SquadronId == squadron.Id && t.UnitIni == unit).Sum(t => t.Count)
            - Sim.FrontSupports.Reserved(_state, squadron, unit);

        private void LaunchFrom(SideAiState ai, Squadron squadron, string unit, string loadout, GeoPoint point, int count, AirMission mission, int targetId, bool rest = true, bool standing = false,
                                string baseId = null)
        {
            // Not one a mission planned in the same round took (its flight isn't up yet): each finds its own flight by it.
            var taken = new HashSet<string>(ai.Tasks.OfType<AirMissionTask>().Where(t => t.MoverId == 0).Select(t => t.Callsign));
            Assign(ai, new AirMissionTask
            {
                Mission = mission,
                SquadronId = squadron.Id,
                UnitIni = unit,
                LoadoutName = loadout,
                Callsign = Callsigns.Available(_state, squadron.SideId, taken.Count + 1).FirstOrDefault(c => !taken.Contains(c)) ?? $"Flight {_state.NextId()}",
                Count = Math.Max(1, count),
                TargetId = targetId,
                Point = point,
                Standing = standing,
                BaseId = baseId,
            });
            if (rest)
                ai.SquadronFlew[squadron.Id] = _state.Now;
        }

        // --- The enemy's supply lanes -------------------------------------------------------------------

        // A submarine standing patrol whose group is gone (EmptySubmarinePatrols: sunk) taken over (0.19: refill
        // first, before the lanes take their boats; a boat on a lane may be taken) by a free submarine group of the side,
        // which takes the patrol's force name, and with it the patrol for good (Fleet, StandingPatrol, AssignStandingPatrols
        // go by it): a ballistic-missile patrol by a ballistic-missile boat only, any other by any other, the patrol more
        // than DieselLaneNm from its nearest naval base by a nuclear one, a nearer one by a diesel one if one can, else a
        // nuclear one; the nearest that can sail there and back (CanReach). (Rework P2: nothing is built for the empty ones any more.)
        private void RefillPatrols(SideView view, SideAiState ai)
        {
            List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            foreach (PatrolDefinition patrol in EmptySubmarinePatrols(_state, _catalog, view.SideId))
            {
                if (patrol.points.Count == 0)
                    continue;
                var at = new GeoPoint(patrol.points.Average(p => p[0]), patrol.points.Average(p => p[1]));
                bool ballistic = BallisticPatrol(_state, patrol);
                List<TaskForce> able = _state.TaskForces.Where(t => t.SideId == view.SideId && t.Convoy == null && Submarines(t) && Ballistic(t) == ballistic
                                                                    && _state.Definition.patrols.All(p => p.force != t.Name) && Free(ai, t) && CanReach(view, t, at))
                    // (A lone boat first: a group of boats isn't broken up for it.)
                    .OrderBy(t => t.Ships.Count).ThenBy(t => GeoPoint.DistanceNm(t.Position, at)).ToList();
                bool far = ours.Count == 0 || ours.Min(p => GeoPoint.DistanceNm(p, at)) > DieselLaneNm;
                TaskForce boat = ballistic ? able.FirstOrDefault() : far ? able.FirstOrDefault(Nuclear) : able.FirstOrDefault(t => !Nuclear(t)) ?? able.FirstOrDefault();
                if (boat == null)
                    continue;
                boat.Name = patrol.force;
                ai.GaveUp.Remove(boat.Id);
                Drop(boat);
                if (StandingPatrol(ai, boat) is PatrolTask task)
                {
                    // (In port: filled first.)
                    task.Resupplying = !boat.AtSea;
                    Assign(ai, task);
                }
                else
                    ai.Tasks.RemoveAll(t => t.MoverId == boat.Id);
            }
        }

        // The side's standing patrols (campaign.json) whose force was all submarines and is gone: no group of the side by
        // its name left.
        public static List<PatrolDefinition> EmptySubmarinePatrols(CampaignState state, IUnitCatalog catalog, string sideId) =>
            state.Definition.patrols.Where(p => state.Definition.forces.FirstOrDefault(f => f.name == p.force) is ForceDefinition force && force.side == sideId
                                                && force.units.Count > 0 && force.units.All(u => catalog.IsSubmarine(ForceDefinition.ParseUnit(u).Unit))
                                                && !state.TaskForces.Any(t => t.SideId == sideId && t.Name == p.force && t.Ships.Count > 0)).ToList();

        // A patrol of ballistic-missile submarines (its force's units: "_ssbn").
        public static bool BallisticPatrol(CampaignState state, PatrolDefinition patrol) =>
            state.Definition.forces.FirstOrDefault(f => f.name == patrol.force)?.units.Any(u => u.Contains("_ssbn")) == true;

        // Submarines on the enemy's supply lanes (0.19: lane patrols, nuclear boats far, diesels near, about half
        // the force out at once): its submarine groups without a standing patrol, up to LaneShare of their boats, each to
        // a lane no other boat holds (LaneTask), the furthest first: one more than DieselLaneNm from its nearest naval
        // base to a nuclear group, a nearer one to a diesel group if one can, else a nuclear one; the nearest that can
        // sail there and back (CanReach) with half its days at sea left at least (AiTask.SeaDaysLeft: one in port has them
        // all), not one already on a lane (a boat on a raid has left its lane: it is free), nor one that found no way to
        // that lane within LaneRespiteHours. A lane gone (its base or depot taken) is let go: its boat goes home or on
        // station. Ballistic-missile boats never go.
        private void PatrolLanes(SideView view, SideAiState ai)
        {
            List<TaskForce> boats = Fleet(view).Where(t => Submarines(t) && !Ballistic(t) && _state.Definition.patrols.All(p => p.force != t.Name)).ToList();
            // ((Rework P6, D4) Not an offensive's boats: on top of the share of boats on lanes, let go by their offensive.)
            List<LaneTask> held = ai.Tasks.OfType<LaneTask>().Where(l => l.Kind == null && !l.Distraction).ToList();
            if (held.Count == 0 && boats.Count == 0)
                return;
            // ((Rework N4) The enemy's lane segments, the busiest trunks first (EnemyTrunks: keyed by segment); without the lanes, his routes as
            // before.)
            List<Lane> lanes = EnemyTrunks(view) ?? Lanes(view).OrderByDescending(l => l.FromHomeNm).ToList();
            foreach (LaneTask gone in held.Where(l => lanes.All(x => x.Key != l.Lane)).ToList())
            {
                ai.Tasks.Remove(gone);
                if (_state.TaskForces.FirstOrDefault(t => t.Id == gone.MoverId) is TaskForce boat)
                    Drop(boat);
                held.Remove(gone);
            }
            int cap = (int)Math.Round(boats.Sum(t => t.Ships.Count) * LaneShare, MidpointRounding.AwayFromZero);
            // ((1.0.1 package 7, the far-sea rule, M2: no sub spam in the Atlantic) A game master's boats on a lane far from
            // its ports count for more against the lane share: each boat as 1 / the far-sea factor at the lane (Rhythm.FarAt: four boats' worth at
            // 1,200 nm and beyond), so a quarter as many go to the far lanes; the first still may (never none).)
            // ((S2) A lane in a region where his groups are counted: weight 1, the rhythm's scaled top there already
            // holds it. (S1) The near lanes (weight 1) first, in their order, then the far ones: a far pair can no longer fill the share before a
            // near trunk gets its boat.)
            bool far = !ForPlayer && Rhythm.RunsFor(_state, ai.SideId);
            double Weight(GeoPoint at) => far && !Rhythm.HisCountedAt(_state, ai, at) ? 1 / Rhythm.FarAt(_state, ai.SideId, at) : 1;
            double onLanes = held.Sum(l => (_state.TaskForces.FirstOrDefault(t => t.Id == l.MoverId)?.Ships.Count ?? 0) * Weight(l.Center));
            if (far)
                lanes = NearFirst(lanes, l => Weight(l.Center));
            foreach (Lane lane in lanes)
            {
                if (onLanes >= cap)
                    return;
                if (held.Any(l => l.Lane == lane.Key || GeoPoint.DistanceNm(l.Center, lane.Center) < LaneClearNm))
                    continue;
                bool Refused(TaskForce t) => ai.GaveUpLane.TryGetValue($"{t.Id}:{lane.Key}", out DateTime when) && (_state.Now - when).TotalHours < LaneRespiteHours;
                // (Only a boat that can sail to its barrier, and only to the points of it it can reach: 0.22, SeaReach.)
                List<TaskForce> able = boats.Where(t => Free(ai, t) && !Beaten(ai, t) && ai.TaskOf(t.Id) is not LaneTask && !Refused(t) && CanReach(view, t, lane.Center)
                                                        && AiTask.SeaDaysLeft(_state, _catalog, t) >= SeaDaysShare(t) && lane.Barrier.Any(p => SeaReach(t, p) && MayGo(ai, t, p))
                                                        && Paced(ai, t, lane.Center))
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, lane.Center)).ToList();
                // ((Rework B3: light mission preference) Of the nearest few of the kind it takes (nuclear far, a diesel near, else any),
                // a group whose template lists "raid": Prefer. Every Soviet and Chinese boat template does, so it changes little.)
                double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, lane.Center);
                TaskForce boat = lane.FromHomeNm > DieselLaneNm ? Prefer(able.Where(Nuclear), RaidMissions, Nm)
                    : Prefer(able.Where(t => !Nuclear(t)), RaidMissions, Nm) ?? Prefer(able, RaidMissions, Nm);
                // ((Rework P3) Under its region's top: the game master's gate.)
                if (boat == null || !Paced(ai, boat, lane.Center, commit: true))
                    continue;
                // (Only the barrier's points within its navy's home waters (HomePoints); not given: neither
                // held nor counted.)
                var task = new LaneTask { MoverId = boat.Id, Lane = lane.Key, Name = lane.Name, Center = lane.Center };
                task.Points.AddRange(HomePoints(ai, boat, lane.Barrier.Where(p => SeaReach(boat, p))));
                if (!Assign(ai, task))
                    continue;
                held.Add(task);
                onLanes += boat.Ships.Count * Weight(lane.Center);
            }
        }

        // ((1.0.1 package 7, S1) The lanes in PatrolLanes' order: those of weight 1 (near, or in a region where his
        // groups are counted) first, in their own order, then the far ones, in theirs (a stable sort).
        internal static List<T> NearFirst<T>(List<T> lanes, Func<T, double> weight) => lanes.OrderBy(l => weight(l) > 1 ? 1 : 0).ToList();

        // A group given another task at sea drops the course it had (tasks plot theirs when they have none).
        private static void Drop(TaskForce t)
        {
            if (!t.AtSea)
                return;
            t.Route.Clear();
            t.DestinationPortId = null;
        }

        private bool Nuclear(TaskForce t) => t.Ships.All(s => _catalog.Ship(s.UnitIni).Nuclear);

        // A ballistic-missile submarine (by its unit: "_ssbn"), kept to its patrol: never sent raiding or on a lane.
        private static bool Ballistic(TaskForce t) => t.Ships.Any(s => s.UnitIni.Contains("_ssbn"));

        // Half the days at sea a group has in all (AiTask.MaxSeaDays, NuclearSeaDays).
        private double SeaDaysShare(TaskForce t) => (Nuclear(t) ? AiTask.NuclearSeaDays : AiTask.MaxSeaDays) / 2;

        // ((Rework P6, D4) Internal: the game master's lane offensive picks one of EnemyTrunks.)
        internal sealed class Lane
        {
            public string Key, Name;
            public GeoPoint Center;
            public List<GeoPoint> Barrier;
            public double FromHomeNm;
            // ((Rework N4) The lanes through it: a trunk's, EnemyTrunks.)
            public int Busy = 1;
        }

        // Each lane's sea route, by depot and base ("from>to"), once worked out (null: shorter than MinLaneNm, or no way).
        private readonly Dictionary<string, List<GeoPoint>> _laneRoutes = new Dictionary<string, List<GeoPoint>>();

        // The enemy's supply lanes: from the depot that feeds each of his bases convoys sail to (Supply.DefaultSourceOf:
        // campaign.json's "supplyFrom", else his nearest depot; what the player chose instead it can't know), at least
        // MinLaneNm by sea; on each, the point of its middle half furthest from his bases (Furthest: off his air and ASW
        // cover), if more than LaneClearNm, with a barrier LaneBarrierNm either side across it, and how far that is from
        // our nearest naval base.
        private List<Lane> Lanes(SideView view)
        {
            var lanes = new List<Lane>();
            List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            if (ours.Count == 0)
                return lanes;
            List<BaseDefinition> his = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && owner != view.SideId).ToList();
            foreach (BaseDefinition b in his.Where(b => !_state.IsDepot(b) && (b.kind != BaseKind.AirBase || b.port == null)))
            {
                BaseDefinition depot = Supply.DefaultSourceOf(_state, b);
                if (depot == null)
                    continue;
                string key = depot.id + ">" + b.id;
                if (!_laneRoutes.TryGetValue(key, out List<GeoPoint> route))
                {
                    route = _orders.Nav.FindPath(_state.Position(depot), _state.Position(b));
                    _laneRoutes[key] = route = route != null && route.Count >= 2 && NavGrid.LengthNm(route) >= MinLaneNm ? route : null;
                }
                if (route == null || Furthest(route, his.Select(h => _state.Position(h)).ToList()) is not (GeoPoint at, double bearing))
                    continue;
                List<GeoPoint> barrier = Barrier(at, bearing, LaneBarrierNm);
                lanes.Add(new Lane { Key = key, Name = $"{depot.name}–{b.name}", Center = at, Barrier = barrier, FromHomeNm = ours.Min(p => GeoPoint.DistanceNm(p, at)) });
            }
            return lanes;
        }

        // Of LaneSamples points through the middle half of a route (a quarter to three quarters of the way), the one furthest
        // from the given bases, and the route's heading there; null if none is LaneClearNm from them all.
        private const int LaneSamples = 20;

        private static (GeoPoint, double)? Furthest(List<GeoPoint> route, List<GeoPoint> bases)
        {
            double length = NavGrid.LengthNm(route), best = LaneClearNm;
            (GeoPoint, double)? found = null;
            for (int i = 0; i <= LaneSamples; i++)
            {
                if (Along(route, length * (0.25 + 0.5 * i / LaneSamples)) is not (GeoPoint at, double bearing))
                    continue;
                double clear = bases.Count == 0 ? double.MaxValue : bases.Min(p => GeoPoint.DistanceNm(p, at));
                if (clear >= best)
                    (best, found) = (clear, (at, bearing));
            }
            return found;
        }

        // The point `nm` along a route, and its heading there; null past its end.
        private static (GeoPoint, double)? Along(List<GeoPoint> path, double nm)
        {
            double left = nm;
            for (int i = 1; i < path.Count; i++)
            {
                double leg = GeoPoint.DistanceNm(path[i - 1], path[i]), bearing = GeoPoint.BearingDeg(path[i - 1], path[i]);
                if (leg >= left)
                    return (GeoPoint.Offset(path[i - 1], bearing, left), bearing);
                left -= leg;
            }
            return null;
        }

        // --- Standing orders ------------------------------------------------------------------------------

        // Forces with a standing patrol and nothing else to do (none, or a station: a mission ended) take it up again.
        private void AssignStandingPatrols(SideView view, SideAiState ai)
        {
            foreach (PatrolDefinition patrol in _state.Definition.patrols)
            {
                TaskForce taskForce = view.Own.OfType<TaskForce>().Concat(view.InPort).FirstOrDefault(t => t.Name == patrol.force);
                if (taskForce == null || ai.TaskOf(taskForce.Id) is not (null or StationTask { Homeward: false, FallBack: false }))
                    continue;
                if (StandingPatrol(ai, taskForce) is PatrolTask task)
                    Assign(ai, task);
            }
        }
    }
}
