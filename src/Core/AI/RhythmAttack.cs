using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P4, package C: several arms at once, counter raids on top, the same
    // contact) The timed attack: two or three arms (surface groups, a submarine group, a land-based raid) on one surface task force of his, the
    // aim one battle. Only for a side the game master runs for after its takeover (Rhythm.RunsFor; the commander's sends of that side, never
    // ForPlayer), on the plan clock only:
    // - When (C1): at every peak one attack on the peak's first target (his strongest surface group there, his command's in Career), formed at
    //   the peak's first plan (PeakAttack) and dropped at a later plan with fewer than two arms; on ordinary days, when the share's send
    //   (Commander.SendToShare) or an everyday arrival (Draw) first commits at a surface group of his with nothing committed at it, on a roll at
    //   the Counter share (AttackRoll), before the ambush's (B1). Never at his submarines or convoys, never in Back's quiet, one at a time on one
    //   task force of his (AttackOn, by his ships: a split or merge keeps it).
    // - The arms (C2): up to AttackArmsMost (the raid counting): the share's sends and the arrivals drawn at him while it forms (their tasks'
    //   and arrivals' AttackId), each counted at his group and under its top and the region's; its submarine arm ahead on his route by B1's
    //   rules (it uses his slot); the raid outside every raid limit. Fewer than two to be had: no attack, the groups go as plain chases.
    // - The approach (C3): each surface arm holds a point HoldNm from him (the pair's contact range there plus HoldSlackNm) on its own bearing,
    //   within AheadSectorDeg of his course, ArmsApartDeg from the other arms', on open water, outside the corridor, clear of every mover of his
    //   by the common gate (ClearOfHim); moved with him each plan (Hold: round his reckoned place at the next plan).
    // - The release, the raid, the call-off and the end (C4-C7): Commander.TimedAttacks; CallOff from AfterBattleOrders.
    internal sealed partial class Rhythm
    {
        // ((C3, C4; "Numbers chosen by the plan" 10) The ring's slack outside his contact range, how near the ring an arm counts as on it, how
        // long an arm holds on its ring at most after the first is on its own, how far apart and how far off his course the arms' bearings lie,
        // the step of the search round the ring; (C7) how long an attack lasts; (C2) how many arms at most, the raid counting.)
        public const double HoldSlackNm = 25, RingSlackNm = 10, HoldMostHours = 2, ArmsApartDeg = 60, AheadSectorDeg = 120, BearingStepDeg = 10,
                            AttackHours = InterceptTask.MaxHours;
        public const int AttackArmsMost = 3;

        // --- When (C1) ----------------------------------------------------------------------------------------------------------------

        // (C1: Easy 1 in 4, Normal 1 in 3, Hard 1 in 2) The ordinary day's attack roll at the Counter share: seeded by the game, the
        // side, his task force and the minute; made at the first commitment at him, never again for it.
        public static bool AttackRoll(CampaignState state, string sideId, int hisId, double share) =>
            new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:attack:{hisId}:{state.Now:yyyyMMddHHmm}")).NextDouble() < share;

        // The side's attack under way at `his` (by his task force, or by one of his ships then: a split or merge keeps it); null.
        internal static TimedAttack AttackOn(SideAiState ai, TaskForce his)
        {
            if (his == null)
                return null;
            foreach (TimedAttack a in ai.Rhythm.Attacks)
                if (a.Over == default && (a.TaskForceId == his.Id || his.Ships.Any(h => a.HullIds.Contains(h.Id))))
                    return a;
            return null;
        }

        internal static TimedAttack AttackOf(SideAiState ai, int id) => id == 0 ? null : ai.Rhythm.Attacks.FirstOrDefault(a => a.Id == id);

        // ((A group that is part of a combined attack stays with it until the attack ends) Whether group `groupId` is an arrival
        // drawn as an arm of a timed attack still under way, placed and not yet sent at him. The one test of Commander.AttackArrival (no other
        // pass takes it) and Cast.RemoveRefusal (it never leaves the map).)
        internal static bool AttackArm(SideAiState ai, int groupId)
        {
            if (ai?.Rhythm == null)
                return false;
            foreach (Arrival x in ai.Arrivals)
                if (x.GroupId == groupId && x.AttackId != 0 && !x.Sent)
                    return AttackOf(ai, x.AttackId) is TimedAttack a && a.Over == default;
            return false;
        }

        // Still forming: not over, no arm released yet.
        internal static bool Forming(TimedAttack a) => a != null && a.Over == default && a.ReleasedAt == default;

        // (C2) Its arms now: its surface and submarine groups on its chases, its arrivals not yet placed, its raid planned or flown.
        internal static int Arms(SideAiState ai, TimedAttack a) =>
            ArmTasks(ai, a).Count + ai.Arrivals.Count(x => x.AttackId == a.Id && !x.Sent) + (a.Raid || a.RaidFlown != default ? 1 : 0);

        // Room for one more arm while it forms.
        internal static bool Room(SideAiState ai, TimedAttack a) => Forming(a) && Arms(ai, a) < AttackArmsMost;

        internal static List<InterceptTask> ArmTasks(SideAiState ai, TimedAttack a) =>
            ai.Tasks.OfType<InterceptTask>().Where(t => t.AttackId == a.Id && !t.Homeward).ToList();

        // (C2: "the raid counting where a field reaches him") Whether the attack's raid can be had at `his` now: a field of the side with ready
        // aircraft reaches him. ((A combined attack does not count as a raid) No raid limit reads it: not the counter raids of the
        // day, not the 24 h per target.)
        internal bool RaidToBeHad(string sideId, SideAiState ai, TaskForce his) =>
            his != null && RaidHours(sideId, his.Position) != null;

        // An attack at `his` from now: its number, his task force, his lead hull and ships, whether a peak's (its due time), its warned flag (a
        // peak's, else rolled now at Pace.Warned: peaks, coordinated attacks and landings), its raid.
        internal TimedAttack Form(string sideId, SideAiState ai, TaskForce his, Peak peak, bool raid)
        {
            RhythmState r = ai.Rhythm;
            var a = new TimedAttack
            {
                Id = ++r.AttacksMade, TaskForceId = his.Id, LeadHullId = his.Ships.Count > 0 ? his.Ships[0].Id : 0, Peak = peak != null, PeakDue = peak?.Due ?? default,
                FormedAt = _state.Now, Region = RegionKey(_state, his.Position), Raid = raid,
                Warned = peak?.Warned ?? new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:attack-warned:{his.Id}:{_state.Now:yyyyMMddHHmm}")).NextDouble() < Of(_state).Warned,
            };
            a.HullIds.AddRange(his.Ships.Select(h => h.Id));
            r.Attacks.Add(a);
            // ((Rework P6, D6) His day's surprise.)
            Surprise(_state, ai, his);
            return a;
        }

        // (C1: "At every peak, one attack on the peak's first target (TargetFor at the peak: his strongest surface group there, his command's in
        // Career)") At the peak's first plan (the peak's first hour), the peak's attack formed at its first target, unless one was formed for this
        // peak already, one is under way at that group, it is in Back's quiet, or the region is one of his submarines. Its arms come at this plan
        // (the commander's share) and the next (the peak's arrivals); dropped then with fewer than two (Commander.TimedAttacks).
        private void PeakAttack(string sideId, SideAiState ai, Peak peak, RegionPace pace)
        {
            if ((_state.Now - peak.Due).TotalHours >= 2 * CampaignAI.PlanEveryHours || ai.Rhythm.Attacks.Any(a => a.Peak && a.PeakDue == peak.Due))
                return;
            string why = OfSubmarines(pace) ? "a region of his submarines" : Quiet(_state, ai, pace.Region) ? "Back's quiet" : null;
            HisGroup first = why == null ? InOrder(pace, submarines: false, mineFirst: pace.MineTop > 0).FirstOrDefault() : null;
            TaskForce his = first == null ? null : _state.Mover(first.Id) as TaskForce;
            why ??= his == null ? "no group of his" : !his.AtSea ? "his group in port" : his.Convoy != null ? "a convoy" : Submarines(his) ? "his submarines" : null;
            if (why == null && AttackOn(ai, his) != null)
                why = "an attack under way at him";
            // ((Rework P6, D6) One surprise per task force a day.)
            if (why == null && Surprised(_state, ai, his))
                why = "his day's surprise met";
            if (why != null)
            {
                PeakAttackSkipped?.Invoke(sideId, why);
                return;
            }
            Form(sideId, ai, his, peak, RaidToBeHad(sideId, ai, his));
        }

        // ((P4: a tally of PeakAttack's early returns finds the cause) The long run's readout: why a peak opened
        // with no attack of its own (side, why); not saved. The fortnight after the fix: every peak of the four fell in a region of his
        // submarines (the submarine peak, which C1 leaves without an attack), none in Back's quiet.)
        internal Action<string, string> PeakAttackSkipped = null;

        // --- The end (C6, C7) ---------------------------------------------------------------------------------------------------------

        // An attack over now, and why. `plain`: its arms go on as plain chases (C4: "the rest ... else they are plain chases"); else their chases
        // end where they are (C7: "never left as plain chases that reach him one by one"; each a group whose chase ended, to station or home at
        // the commander's next look), its arrivals not yet placed not sent at him. Its raid unflown is not flown.
        internal static void End(CampaignState state, SideAiState ai, TimedAttack a, string why, bool plain)
        {
            foreach (InterceptTask arm in ArmTasks(ai, a))
            {
                TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == arm.MoverId);
                if (plain)
                {
                    Plain(state, arm, group);
                    continue;
                }
                ai.Tasks.Remove(arm);
                Turned(AmbushOfGroup(ai, arm.MoverId), state.Now, why);
                if (group != null && group.AtSea)
                {
                    group.Route.Clear();
                    group.DestinationPortId = null;
                    // ((Rework P4, D1; C7: "D1 later") Its job done: a known group's next mission at the next plan.)
                    MarkJobDone(state, ai, group, arm.TargetId);
                }
            }
            foreach (Arrival due in ai.Arrivals.Where(x => x.AttackId == a.Id && !x.Sent))
                if (plain)
                    due.AttackId = 0;
                else
                    due.Sent = true;
            a.Over = state.Now;
            a.Why = why;
        }

        // An arm let go as a plain chase: no longer the attack's, its hold dropped (a submarine waiting ahead waits on by B2's rules), from now.
        internal static void Plain(CampaignState state, InterceptTask arm, TaskForce group)
        {
            bool held = arm.HoldAt != null;
            arm.AttackId = 0;
            arm.HoldBearing = null;
            arm.HoldAt = null;
            if (held)
            {
                arm.AimedAt = null;
                arm.ChaseSince = state.Now;
                if (group != null && group.AtSea)
                {
                    group.Route.Clear();
                    group.DestinationPortId = null;
                }
            }
        }

        // (C6: they call it off, only when beaten: a draw changes nothing, the other arms keep coming and no quiet
        // is given, the drawn arm itself going home as any drawn group) A battle of the side's (AfterBattleOrders): for each attack under way with
        // an arm in it (`theirs`), lost, every other arm not in that battle turns away as the beaten arm does (home, a retreat's respite, its chases of `ours` and
        // of his target given up; not beaten), its arrivals not yet placed and its raid not yet flown are not sent, it is over ("called off"), and
        // the region where his target is goes quiet for Back (the peak's own arrivals keep running there: Quiet's peak exception, Allows). Won:
        // the others press on as chases, the attack over.
        // The groups pressing on after a won battle (AfterBattleOrders keeps their chases, ending only those of the groups in the battle).
        internal static HashSet<int> CallOff(CampaignState state, SideAiState ai, bool enemyLost, bool draw, List<TaskForce> ours, List<TaskForce> theirs, GeoPoint? enemyAt)
        {
            var pressing = new HashSet<int>();
            var inBattle = new HashSet<int>(theirs.Select(t => t.Id));
            foreach (TimedAttack a in ai.Rhythm.Attacks.Where(x => x.Over == default).ToList())
            {
                List<InterceptTask> arms = ArmTasks(ai, a);
                if (!arms.Any(t => inBattle.Contains(t.MoverId)))
                    continue;
                if (!enemyLost && draw)
                    continue;
                if (!enemyLost)
                {
                    foreach (InterceptTask arm in arms.Where(t => !inBattle.Contains(t.MoverId)))
                    {
                        Plain(state, arm, state.TaskForces.FirstOrDefault(t => t.Id == arm.MoverId));
                        pressing.Add(arm.MoverId);
                    }
                    foreach (Arrival due in ai.Arrivals.Where(x => x.AttackId == a.Id && !x.Sent))
                        due.AttackId = 0;
                    a.Over = state.Now;
                    a.Why = "an arm won";
                    continue;
                }
                foreach (InterceptTask arm in arms.Where(t => !inBattle.Contains(t.MoverId)))
                {
                    if (!(state.TaskForces.FirstOrDefault(t => t.Id == arm.MoverId) is TaskForce group))
                    {
                        ai.Tasks.Remove(arm);
                        continue;
                    }
                    Turned(AmbushOfGroup(ai, group.Id), state.Now, "called off");
                    ai.Retreated[group.Id] = state.Now;
                    ai.GaveUpChase[InterceptTask.ChaseKey(group.Id, a.TaskForceId)] = state.Now;
                    foreach (TaskForce enemy in ours)
                        ai.GaveUpChase[InterceptTask.ChaseKey(group.Id, enemy.Id)] = state.Now;
                    if (group.AtSea)
                        SendHome(state, ai, group, enemyAt);
                    else
                        ai.Tasks.Remove(arm);
                }
                foreach (Arrival due in ai.Arrivals.Where(x => x.AttackId == a.Id && !x.Sent))
                    due.Sent = true;
                TaskForce his = Recorded(state, a.TaskForceId, a.LeadHullId);
                string region = his != null ? RegionKey(state, his.Position) : a.Region ?? "";
                DateTime quiet = state.Now.AddHours(Of(state).BackHours);
                if (!ai.Rhythm.QuietUntil.TryGetValue(region, out DateTime was) || was < quiet)
                    ai.Rhythm.QuietUntil[region] = quiet;
                a.Over = state.Now;
                a.Why = "called off: an arm was beaten";
                a.QuietRegion = region;
            }
            return pressing;
        }

        // --- The approach (C3) --------------------------------------------------------------------------------------------------------

        // His course now: the bearing to the first point of his route more than a mile off; null with none (he is stopped or has no route).
        internal static double? CourseOf(TaskForce his)
        {
            foreach (RoutePoint p in his.Route)
                if (GeoPoint.DistanceNm(his.Position, p.Point) > 1)
                    return GeoPoint.BearingDeg(his.Position, p.Point);
            return null;
        }

        // (C4: "against his motion along his reckoned track") Where he is `hours` from now along his route at his map speed (where he is, with
        // no route or stopped).
        internal static GeoPoint Reckoned(TaskForce his, double hours)
        {
            double knots = Movement.MapKnots(his), left = knots * hours;
            if (left <= 0 || his.Route.Count == 0)
                return his.Position;
            GeoPoint previous = his.Position;
            foreach (RoutePoint p in his.Route)
            {
                double leg = GeoPoint.DistanceNm(previous, p.Point);
                if (left <= leg && leg > 0)
                {
                    double f = left / leg;
                    return new GeoPoint(previous.Lat + (p.Point.Lat - previous.Lat) * f, previous.Lon + (p.Point.Lon - previous.Lon) * f);
                }
                left -= leg;
                previous = p.Point;
            }
            return previous;
        }

        // (C3: "HoldNm follows the waters: the pair's contact range there (ContactRanges.ContactNm, 120 nm with a carrier) plus 25 nm") The ring
        // round `at` for `arm` against `his`.
        // ((1.0.4 contact rings) The pair's contact range is now the larger of their two rings at their settings (ContactRings.PlanningNm: a
        // carrier's carrier row, a Soviet missile group's Far 110 nm in open sea), so an arm on its ring stays outside both.)
        internal double HoldNm(TaskForce his, TaskForce arm, GeoPoint at)
        {
            NavGrid nav = _context?.Orders?.Nav;
            double t = nav == null ? 1 : ContactRings.WatersT(nav.CoastDistanceNm(at));
            return ContactRings.PlanningNm(_catalog, his, arm, t) + HoldSlackNm;
        }

        // ((1.0.4 contact rings, S6.1: the timed attack must follow the rule it is timed against) Where a boat waiting
        // on his route is met: once his group's own sensors find her (Detection.SubmarineReachNm, the sweep's own sensor and look), no longer
        // the old submarine contact's nearness; the timed attack reckons its boat arm's meeting by it. Without the sweep (a test's bare world):
        // AmbushTurnNm, as before.
        // ((K) Never nearer than `boat`'s own ring (ContactRings: the submarine row at her setting, her waters), where she
        // opens it herself when she holds him: a sonar reach under it would put the meeting inside her ring.)
        internal double MeetNm(TaskForce his, TaskForce boat = null)
        {
            double meet = his != null && _cast?.Detection is Intel.Detection detection && detection.SubmarineReachNm(his) is double nm && nm > 0 ? nm : AmbushTurnNm;
            if (boat == null)
                return meet;
            NavGrid nav = _context?.Orders?.Nav;
            double t = nav == null ? 1 : ContactRings.WatersT(nav.CoastDistanceNm(boat.Position));
            return Math.Max(meet, ContactRings.Nm(ContactRings.Row.Submarine, ContactRings.SettingOf(_catalog, boat), t));
        }

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

        private static double Signed(double deg) => ((deg % 360) + 540) % 360 - 180;

        // (C3) The hold point of `arm` (a surface arm of `a` on `chase`) now: round his reckoned place at the next plan, on its own bearing off his
        // course (its last, else its own bearing from him clamped to AheadSectorDeg), the nearest bearing on the ring within AheadSectorDeg of his
        // course (any with no course), ArmsApartDeg from the other arms' (`others`), on open water, outside the corridor, clear of every mover of
        // his by the common gate. Set on the chase (HoldBearing, HoldAt); null: none (the arm leaves the attack).
        // ((1.0.5, A3: converge on it) `allied`: an arm of his side's AI commanders (Commander.Converges) holding off
        // one of the game master's groups: "his" movers are then the other sides' (ClearOfHim), and no corridor: "never between him and his
        // nearest base" is the game master's fairness to the player (his way home), not owed by the allies to the game master. False: as before.)
        internal GeoPoint? Hold(TaskForce his, TaskForce arm, InterceptTask chase, IList<double> others, bool allied = false)
        {
            TaskForce ours = allied ? arm : null;
            double? course = CourseOf(his);
            double heading = course ?? 0, sector = course == null ? 180 : AheadSectorDeg;
            GeoPoint centre = Reckoned(his, CampaignAI.PlanEveryHours);
            double want = chase.HoldBearing ?? Math.Max(-sector, Math.Min(sector, Signed(GeoPoint.BearingDeg(centre, arm.Position) - heading)));
            bool carrier = Carrier(arm);
            int steps = (int)Math.Ceiling(360 / BearingStepDeg);
            for (int step = 0; step <= steps; step++)
                foreach (int sign in step == 0 ? new[] { 1 } : new[] { 1, -1 })
                {
                    double rel = want + sign * step * BearingStepDeg;
                    if (Math.Abs(rel) > sector + 1e-9 || others.Any(o => Off(o, rel) < ArmsApartDeg - 1e-9))
                        continue;
                    double ring = HoldNm(his, arm, centre);
                    GeoPoint p = GeoPoint.Offset(centre, heading + rel, ring);
                    // (The waters at the point may be wider than at his place: the ring as wide as the wider of the two.)
                    double there = HoldNm(his, arm, p);
                    if (there > ring)
                        p = GeoPoint.Offset(centre, heading + rel, there);
                    if (_cast.WaterRefusal(p, false) != null || !allied && InCorridor(p, his) || !ClearOfHim(p, carrier, ours: ours))
                        continue;
                    chase.HoldBearing = rel;
                    chase.HoldAt = p;
                    // (Its way there never inside the ring: an arm off its point makes for where its point on the ring will be when it gets
                    // there (he sails on meanwhile: a straight way in his frame, from outside the ring to it), and one far round the ring from
                    // its bearing for the point RingStepDeg round from its own bearing first (a chord of the ring 30 degrees long stays outside
                    // his contact range).)
                    if (GeoPoint.DistanceNm(arm.Position, p) > RingSlackNm)
                    {
                        double mine = Signed(GeoPoint.BearingDeg(centre, arm.Position) - heading);
                        double turn = Signed(rel - mine);
                        double toward = Math.Abs(turn) > RingStepDeg ? mine + Math.Sign(turn) * RingStepDeg : rel;
                        double knots = Math.Min(Logistics.SpeedOf(arm, _catalog), arm.WeatherKnots > 0 ? arm.WeatherKnots : double.PositiveInfinity) * Movement.MapFactor(arm);
                        double radius = Math.Max(ring, there);
                        for (double t = 0; knots > 0 && t <= ClosingMostHours; t += ClosingStepHours)
                        {
                            GeoPoint lead = GeoPoint.Offset(Reckoned(his, CampaignAI.PlanEveryHours + t), heading + toward, radius);
                            if (GeoPoint.DistanceNm(arm.Position, lead) > knots * (CampaignAI.PlanEveryHours + t))
                                continue;
                            // ((P4: the long run over five seeds found led points in a corridor) Outside the
                            // corridor too, as every hold point.)
                            if (_cast.WaterRefusal(lead, false) == null && ClearOfHim(lead, carrier, ours: ours) && (allied || !InCorridor(lead, his)))
                                chase.HoldAt = lead;
                            break;
                        }
                    }
                    return p;
                }
            return null;
        }

        // How far round the ring an arm is led at a plan at most (C3: Hold).
        public const double RingStepDeg = 30;

        // (C3: "outside the corridor"; the corridor rule: "never between him and his nearest base") Whether a hold point `p` round `his` is in a
        // corridor: on his own side towards his nearest base (less than a right angle off the bearing from him to it: the ring lies inside
        // Cast.ClearNm of him, so Cast.Corridor's 150 nm of the line from him would take all of it), or within Cast.ClearNm of the line from
        // any other group of his at sea to its nearest base (Cast.Corridor's own rule).
        internal bool InCorridor(GeoPoint p, TaskForce his)
        {
            foreach (var (t, at) in Homes())
                if (t == his ? Off(GeoPoint.BearingDeg(t.Position, p), GeoPoint.BearingDeg(t.Position, at)) < 90 : Cast.SegmentNm(p, t.Position, at) < Cast.ClearNm)
                    return true;
            return false;
        }

        // His groups at sea and each one's nearest port, found once a minute of the game (as Cast.Corridor keeps them).
        private readonly List<(TaskForce Group, GeoPoint Home)> _homes = new List<(TaskForce, GeoPoint)>();
        private DateTime _homesAt = DateTime.MinValue;

        private List<(TaskForce Group, GeoPoint Home)> Homes()
        {
            if (_homesAt == _state.Now)
                return _homes;
            _homes.Clear();
            _homesAt = _state.Now;
            // ((P4) Every side of his, as the wait points read his bases (IsPlayerSide). Cast.Corridor,
            // the cast's own earlier rule, keeps the player's own side, as the rest of the cast reads him (his sensors, his watch).)
            List<GeoPoint> ports = _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) is string owner && _state.IsPlayerSide(owner))
                .Select(b => _state.Position(b)).ToList();
            if (ports.Count == 0)
                return _homes;
            foreach (TaskForce t in _state.TaskForces)
                if (t.AtSea && _state.IsPlayerSide(t.SideId) && t.Ships.Count > 0)
                    _homes.Add((t, ports.OrderBy(b => GeoPoint.DistanceNm(t.Position, b)).First()));
            return _homes;
        }

        // (C4) Whether `arm` is on its ring: within HoldNm + RingSlackNm of him (or of his place at the next plan) within RingStepDeg of its own
        // bearing (HoldBearing), or within RingSlackNm of its hold point.
        internal bool OnRing(TaskForce his, TaskForce arm, InterceptTask chase)
        {
            if (chase.HoldBearing == null)
                return false;
            double ring = HoldNm(his, arm, his.Position) + RingSlackNm, heading = CourseOf(his) ?? 0;
            GeoPoint centre = Reckoned(his, CampaignAI.PlanEveryHours);
            bool near = GeoPoint.DistanceNm(arm.Position, his.Position) <= ring || GeoPoint.DistanceNm(arm.Position, centre) <= ring;
            return near && Off(Signed(GeoPoint.BearingDeg(centre, arm.Position) - heading), chase.HoldBearing.Value) <= RingStepDeg
                   || chase.HoldAt is GeoPoint hold && GeoPoint.DistanceNm(arm.Position, hold) <= RingSlackNm && Off(Signed(GeoPoint.BearingDeg(centre, hold) - heading), chase.HoldBearing.Value) <= 1;
        }

        // (C4: "Each surface arm's closing time to 100 nm (Battles.AlwaysJoinNm) of him is reckoned against his motion along his reckoned track")
        // The hours `arm` needs to come within AlwaysJoinNm of him, he sailing on along his route; ClosingMostHours at most.
        public const double ClosingStepHours = 0.1, ClosingMostHours = 24;

        // (At the speed it sails at once released, Logistics.SpeedOf under the weather's cap, on the map: one holding its point may be stopped.)
        // ((C4) To the contact: AlwaysJoinNm, or the pair's contact range where that is wider (a carrier's 120 nm: the contact opens there, and
        // the arms timed to 100 nm would meet him 20 nm early, the raid and the submarine still on their way).)
        internal double ClosingHours(TaskForce arm, TaskForce his)
        {
            double knots = Math.Min(Logistics.SpeedOf(arm, _catalog), arm.WeatherKnots > 0 ? arm.WeatherKnots : double.PositiveInfinity) * Movement.MapFactor(arm);
            // ((1.0.4 contact rings) To the contact: the pair's ring (HoldNm less its slack), which is the must-fight distance once it opens; the
            // fixed 100 nm core is gone (Battles.MustFight).)
            double nm = HoldNm(his, arm, his.Position) - HoldSlackNm;
            for (double t = 0; t <= ClosingMostHours; t += ClosingStepHours)
                if (GeoPoint.DistanceNm(arm.Position, Reckoned(his, t)) - nm <= knots * t + 1e-6)
                    return t;
            return ClosingMostHours;
        }

        // (C5) The hours of the attack's raid to `at` from the field of the side in reach soonest: its ready-up and its distance at the aircraft's
        // cruise; null: none reaches.
        // (As Commander.Launch picks: a type with ready aircraft, its first anti-ship loadout, a field whose runway is not out; FieldReaches, the
        // lean's, reads any loadout of any aircraft.)
        // ((Rework P8, package C1) No field reaches: the game master's carriers at sea (RaidDecks), as Commander.Launch flies a field's squadron
        // first and a carrier's only where none can; so FieldReaches, RaidToBeHad, the lean's and the cripple's raids and a timed attack's raid
        // count her, her timing worked out again at each plan from where she is.)
        internal double? RaidHours(string sideId, GeoPoint at) => Soonest(RaidFields(sideId), at) ?? Soonest(RaidDecks(sideId), at);

        private static double? Soonest(List<(GeoPoint Field, double ReadyUp, double Cruise, double Reach)> sources, GeoPoint at)
        {
            double? best = null;
            foreach (var (field, readyUp, cruise, reach) in sources)
            {
                double nm = GeoPoint.DistanceNm(field, at);
                if (nm > reach)
                    continue;
                double hours = readyUp + nm / cruise;
                if (best == null || hours < best)
                    best = hours;
            }
            return best;
        }

        // ((Rework P8, package C1) Each carrier of the side that may launch a raid now (Commander.RaidDecks: the game master's, at sea, her deck
        // open, not withdrawing) and each of her wing's launchable fixed-wing types with an anti-ship loadout her magazine holds the stores of
        // (as BaseCommand.FlyDeck arms it; never a tanker, nor a type of hers on a land front): her place now, the loadout's ready-up, the type's
        // cruise and a third of its range off her deck (CarrierAir.DeckRangeNm). Walked once a minute of the game and side, anew once a flight is
        // launched or armed.)
        private readonly Dictionary<string, (DateTime At, int Flights, int Pending, List<(GeoPoint Field, double ReadyUp, double Cruise, double Reach)> Decks)> _raidDecks =
            new Dictionary<string, (DateTime, int, int, List<(GeoPoint, double, double, double)>)>();

        private List<(GeoPoint Field, double ReadyUp, double Cruise, double Reach)> RaidDecks(string sideId)
        {
            if (_raidDecks.TryGetValue(sideId ?? "", out var kept) && kept.At == _state.Now && kept.Flights == _state.Flights.Count && kept.Pending == _state.PendingFlights.Count)
                return kept.Decks;
            var decks = new List<(GeoPoint, double, double, double)>();
            CarrierAir deck = _context?.Air?.Deck;
            foreach (var (group, hull) in Commander.RaidDecks(_state, _catalog, deck, _context?.Air?.Weather, sideId))
            {
                ShipSpec spec = _catalog.Ship(hull.UnitIni);
                foreach (CarrierAir.DeckType type in deck.Wing(hull))
                {
                    if (!type.Flies || type.Launchable <= 0 || Sim.Tankers.IsTanker(_state.Definition, type.Type) || _state.FrontSupports.Any(f => f.CarrierHullId == hull.Id && f.UnitIni == type.Type)
                        || !(_catalog.Aircraft(type.Type) is AircraftSpec aircraft) || aircraft.CruiseKnots <= 0)
                        continue;
                    // ((1.0.1 d2-loadouts) The one BaseCommand.FlyDeck flies: the longest-reaching, AirRoles.Pick.)
                    if (AirRoles.Pick(CarrierAir.Loadouts(_catalog, type.Type, spec, _state.Now.Year), AirRole.AntiShip, _catalog, l => CarrierAir.StoresMissing(_catalog, spec, hull, l).Count == 0) is LoadoutSpec loadout)
                        decks.Add((group.Position, loadout.ReadyUpMinutes / 60.0, aircraft.CruiseKnots, deck.DeckRangeNm(hull, type.Type, loadout) / 3));
                }
            }
            _raidDecks[sideId ?? ""] = (_state.Now, _state.Flights.Count, _state.PendingFlights.Count, decks);
            return decks;
        }

        // ((P4, performance: cached per (side, plan)) Each field of the side with a type ready to fly the raid: its
        // place, the type's ready-up there (as AirOperations.Prepare arms it, slower on a damaged runway), its cruise and its reach (a third of
        // its range with that loadout); walked over the squadrons once a minute of the game and side, anew once a flight is launched.
        private readonly Dictionary<string, (DateTime At, int Flights, List<(GeoPoint Field, double ReadyUp, double Cruise, double Reach)> Fields)> _raidFields =
            new Dictionary<string, (DateTime, int, List<(GeoPoint, double, double, double)>)>();

        private List<(GeoPoint Field, double ReadyUp, double Cruise, double Reach)> RaidFields(string sideId)
        {
            if (_raidFields.TryGetValue(sideId ?? "", out var kept) && kept.At == _state.Now && kept.Flights == _state.Flights.Count)
                return kept.Fields;
            var fields = new List<(GeoPoint, double, double, double)>();
            foreach (Squadron s in _state.Squadrons)
            {
                if (s.SideId != sideId || !(_state.Base(s.BaseId) is BaseDefinition field) || _state.OwnerOf(field.id) != sideId || BaseStrikes.Grounded(_state, field.id))
                    continue;
                foreach (string type in s.Airframes.Where(x => x.Status == AirframeStatus.Ready).Select(x => x.UnitIni).Distinct())
                    if (_catalog.Aircraft(type) is AircraftSpec spec && spec.CruiseKnots > 0
                        && AirRoles.Pick(spec.LoadoutsIn(_state.Now.Year), AirRole.AntiShip, _catalog) is LoadoutSpec loadout)
                        fields.Add((_state.Position(field), loadout.ReadyUpMinutes * BaseStrikes.TurnaroundFactor(_state, field.id) / 60, spec.CruiseKnots, spec.RangeNm(loadout) / 3));
            }
            _raidFields[sideId ?? ""] = (_state.Now, _state.Flights.Count, fields);
            return fields;
        }

        // ((A combined attack does not count as a raid) Rhythm.RaidHeldFor and ExpectRaid went: no raid of the side waits for an
        // attack's bombers. Their take-off is reckoned from the contact once it is (Commander.AttackRaid, RaidDue).)

        // (Measure) The attacks AmbushKeepHours after their end.
        private void ForgetAttacks(RhythmState r) =>
            r.Attacks.RemoveAll(a => a.Over != default && (_state.Now - a.Over).TotalHours >= AmbushKeepHours);
    }

    // (Rework P4, C2) One timed attack of the side (RhythmState.Attacks): its number, his task force, its lead hull and his ships then (a split or
    // merge keeps it), whether a peak's (its due time), when formed and in which region, its warned flag (P7 shows it), its submarine arm (its
    // group, or the arrival drawn for it), whether its raid is planned (Raid: false once barred), the raid's expected take-off (RaidDue) and when
    // flown (RaidFlown), why it went without bombers; the first arm on its ring (FirstOnRing), the first release (ReleasedAt) and when the contact
    // is reckoned (ContactDue); the arms that left it (Left); when it ended and why (Over, Why), and the region quiet it bought (QuietRegion).
    internal sealed class TimedAttack
    {
        public int Id, TaskForceId, LeadHullId, SubArm, SubArrivalId;
        public readonly List<int> HullIds = new List<int>();
        public readonly List<int> Left = new List<int>();
        public bool Peak, Warned, Raid;
        public string Region, Why, RaidWhy, QuietRegion;
        public DateTime PeakDue, FormedAt, RaidDue, RaidFlown, FirstOnRing, AllOnRing, ReleasedAt, ContactDue, Over;
        // ((1.0.5, A3: converge on it) A converge of his side's AI commanders (Commander.Converges, kept in the command
        // tree's own RhythmState, CommandTree.Memory): the sector that formed it (its node; 0: the game master's attack, every field below unused);
        // a shadow in place of an attack, the enemy too strong even together (Shadowing); every group that was one of its arms or its shadow
        // (ArmIds, in order). 0, false and empty in an older save and in every game master's attack.)
        public int Sector;
        public bool Shadowing;
        public readonly List<int> ArmIds = new List<int>();
        // ((A3) The arms he kept out of a battle he was offered (Battles.Tick): "<group> left the attack". Empty in an
        // older save.)
        public readonly List<int> StoodOut = new List<int>();
    }
}
