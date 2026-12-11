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
    // ((1.0.5, A4, rule 4, first half: kept safe, breaks off
    // early: a carrier or battleship group stays out of reach of enemy ships, known submarines and enemy air bases, and fights with her
    // aircraft and missiles from range; it keeps 150 nm from enemy surface groups, keeps clear of enemy air bases by
    // the danger map its routes already use (RouteDanger), and of submarines its side has DETECTED) His side's AI commanders keep their
    // capital groups safe:
    // - Who (KeptSafe): a group with a capital ship (BattleImportance.IsCapital: a carrier or aviation cruiser, or 20,000 t and more) on
    //   Automatic, on its commanders' work (a sector's job, a phase handed down to its commander, or a free hand; never a mission of the
    //   player's own, a Manual node or the player's post); a carrier group only while its "Don't commit the carrier" setting is on (the
    //   default), a battleship group always; never a landing group (Landing). The game master's groups never (ForPlayer).
    // - Hard distances (Dangers, once per view, so once a round): every enemy surface group his commanders know (the truth view: A1), not a
    //   convoy, CommandRules.CarrierStandOffNm (150 nm) off (a group with a deck alone); every enemy submarine his side
    //   HOLDS as a contact (an undetected boat stays a threat: the truth view holds only his side's contacts on boats), Lanes.CorridorNm (50 nm:
    //   how far a known boat threatens a lane) off (none for a helicopter cruiser while it holds a submarine hunt: OnBoatHunt).
    // - Air bases (AirThreat): by RouteDanger.Threat, as its routes are weighed, from what his side knows (its fog view's contacts, the enemy's
    //   bases as his side has seen them, an unseen field as RouteDanger assumes it): a place at or past RouteDanger.Gauntlet (its "not sailed at
    //   all") is not taken, a held one let go only at Gauntlet + RouteDanger.RiseThreat; a way past Gauntlet that adds RiseThreat or more to the
    //   waters it starts in is not sailed (one that only leaves them always may); among the places a patrol may be drawn to, the lower threat
    //   first. No hard circle round an air base.
    // - Moving away (KeepClear, before the odds are weighed where it is): inside a hard distance, its work put away, it sails to
    //   StandOffMarginNm past that circle, to the point on it (straight away, or up to a right angle either side in Rhythm.RingStepDeg steps)
    //   that lies, with the straight way there, outside every other hard distance and short of Gauntlet, the lower threat first, then the nearer
    //   one of its own bases; none: cornered, straight away (today's point), and the odds and their break-off decide (CommanderOdds).
    //   ((Withdraws the player's way, keeps striking) No point whose way, straight
    //   or as sailed (CapitalPath), passes nearer the enemy group than Floor: outside his 150 nm never into it; inside it, never inside the
    //   pair's contact ring (ContactRings.PlanningNm); inside that ring, never nearer him. With a group of his (BesideHer) within
    //   ContactRanges.OpenSea.SurfaceJoinNm of her, the point nearest the far side of it from the enemy before the nearest own base.
    //   Cornered by an enemy group: she makes for port as any group going home (ReturnTask.KeptClearOf), and takes work again once clear
    //   of him (ClearAgain). No way out whose sailed route is longer than ReachMargin times its straight line;
    //   a way out kept while it keeps Floor against where he is now; already sailing clear with him inside 150 nm and still closing: she
    //   makes for port too, and keeps on home until clear. One search a round (between rounds she sails on her last bearing). Her strikes on an enemy that keeps coming
    //   wait no StrikeRespiteHours (StandsOff, BaseCommand.Strike).)
    // - Its jobs (CapitalJob, RegionCommand.FitsKind and Give): no hunt or chase of a surface group for a group with a deck (a battleship
    //   group intercepts at even odds as before), no hunt of a submarine but a helicopter cruiser's; a job's place, with its patrol box's orbit
    //   (its half side x sqrt 2, as Border), StandOffMarginNm clear of the hard distances to be given and clear to be kept, and short of
    //   Gauntlet; a lane to cover with its whole line clear; a patrol whose station fails drawn back within its box's half side (it still watches
    //   the station) to a point that passes, searched in RouteDanger.SampleNm rings and Rhythm.BearingStepDeg steps (ClearPoint, remembered while
    //   the hard distances near it and the station's threat are the same); its way there by sea (CapitalWay: one search, remembered while its
    //   start and goal are the same; dangers walked along it afresh) entering no hard distance and not past Gauntlet. None: the job goes to
    //   another group, the capital group to another station; none at all, it waits in port saying so. A phase handed down that only capital
    //   groups kept clear could take: he is told why (HandedRefusal, through Admiralty's "no group of his is free").
    // - Its route as set, walked each round and after each order (WayHolds): entering a hard distance or past Gauntlet, the job let go. Its way
    //   home (KeepHomeClear): one entering a hard distance changed for another port's, else led round, when a clear way exists.
    // - Told (one line per group and cause, CommandNode.Cautions; inside his post only): "<group> (<title>): opening the range from <enemy>
    //   (<n> nm off)." (A1's intelligence report while his side does not hold him), "... keeping clear of the air base at <base>." (the field
    //   weighing most in the threat), "... keeping clear of a submarine contact <n> nm <bearing> of <base>."; let go, "...; leaving its station.";
    //   drawn back, "...; its patrol drawn back from its station."; a carrier standing off whose wing strikes him, "<group> (<title>): standing
    //   off <enemy>; her air wing strikes." (BaseCommand.StrikeGroup; once per stand-off, StandingStrike, the next strikes "air strike on
    //   <enemy>."). After the range: ", falling back behind <his group>"; cornered, ", making for
    //   <port>".
    // - No dithering: given with StandOffMarginNm (RiseThreat for the threat) to spare, kept without it; a held station kept while it passes
    //   (RegionCommand's held-station rule); its route walked so it never sails back into what it stood off from.
    internal sealed partial class Commander
    {
        internal enum DangerKind
        {
            Surface,
            Submarine,
            AirBase,
        }

        // A place a capital group keeps clear of: its centre, how far (0: the air's, by threat), what (an enemy group, or the air base weighing
        // most), its cause's key.
        internal sealed class Danger
        {
            public DangerKind Kind;
            public GeoPoint At;
            public double Nm;
            public KnownEnemy Enemy;
            public BaseDefinition Base;
            public string Key;
        }

        // (Set at each of his commanders' rounds: RouteDanger reads its context.)
        private AiContext _capitalContext;

        // Whether `group` under `node` is kept safe (see the class).
        internal bool KeptSafe(CommandNode node, TaskForce group) => KeptSafeWhyNot(node, group) == null;

        // (Why `group` is not kept safe, in words (null: it is): the same tests as KeptSafe, in order.)
        internal string KeptSafeWhyNot(CommandNode node, TaskForce group) =>
            !ForPlayer ? "the game master's" : group == null || group.Ships.Count == 0 ? "sunk or empty" : node == null ? "no command node"
            : group.Convoy != null ? "a convoy" : !group.Ships.Any(SafeCapital) ? "no capital ship it keeps safe (replenishment ships or a submarine)"
            : _state.Command?.Automatic(node) != true ? "under his direct control" : node.Work != null && node.TaskedBy == 0 ? "on a mission of his own"
            : Landing(group) ? "a landing group (troops aboard)" : !node.Steering.KeepCarrierBack && HasCarrier(_catalog, group) ? "\"Don't commit the carrier\" off" : null;

        // ((The fix round, item 8: the real classes IsCapital reads as capital) A ship this rule keeps safe: BattleImportance.IsCapital, less the
        // big hulls that are neither a carrier nor a big-gun or missile ship: replenishment ships (the RAS role: Sacramento, Kilauea, Leaf, Boris
        // Chilikin) and submarines (the Oscar SSGN). Iowa and Kirov stay, as the carriers and the CVS (Kiev, Moskva, Tarawa, Centaur) do.)
        private bool SafeCapital(Hull hull) =>
            BattleImportance.IsCapital(_catalog, hull) && _catalog.Ship(hull.UnitIni) is ShipSpec spec
            && (spec.HasRole("Carrier") || spec.HasRole("CVS") || !spec.HasRole("RAS") && !_catalog.IsSubmarine(hull.UnitIni));

        // ((Fights as before) Whether it keeps the surface stand-off and hunts no surface group: a
        // group with a carrier or helicopter cruiser (HasCarrier). A battleship or battlecruiser group (capital, no deck: Iowa, Kirov) intercepts
        // surface groups at even odds as before A4 and keeps clear only of the air's cut and of held submarine contacts.)
        private bool SurfaceShy(TaskForce group) => HasCarrier(_catalog, group);

        // ((It hunts submarines) A helicopter cruiser group (a CVS, no fleet carrier: Moskva, Kiev) keeps its submarine
        // hunts; a fleet carrier's and a battleship's groups hunt none.)
        private bool HuntsBoats(TaskForce group) =>
            group.Ships.Any(s => _catalog.Ship(s.UnitIni)?.HasRole("CVS") == true) && !group.Ships.Any(s => _catalog.Ship(s.UnitIni)?.HasRole("Carrier") == true);

        // (Whether a helicopter cruiser group goes for submarines rather than away from them:
        // on any work but an escort or a cover (a convoy, a lane, a landing: on those it keeps clear of a held boat as a carrier does). So one that
        // meets a held boat hunts it (its own chase, Target) and one on a submarine hunt is moved off it by no contact, the boat it hunts or another.)
        private bool OnBoatHunt(TaskForce group) =>
            HuntsBoats(group) && !(_state.Command?.NodeOf(group.Id)?.Work?.Kind is MissionKind.Escort or MissionKind.CoverLane or MissionKind.CoverLanding);

        private SideView _dangersFrom;
        private List<Danger> _dangers;

        // The hard distances in `view` (see the class), once per view.
        internal List<Danger> Dangers(SideView view)
        {
            if (ReferenceEquals(view, _dangersFrom) && _dangers != null)
                return _dangers;
            var list = new List<Danger>();
            foreach (KnownEnemy e in view.Enemies.OrderBy(e => e.MoverId))
            {
                if (e.Kind == ContactKind.Surface && !KnownConvoy(e) && Fresh(view, e))
                    list.Add(new Danger { Kind = DangerKind.Surface, At = e.Position, Nm = CommandRules.CarrierStandOffNm, Enemy = e, Key = $"surface:{e.MoverId}" });
                else if (e.Kind == ContactKind.Submarine && Fresh(view, e) && HeldBySide(view, e))
                    list.Add(new Danger { Kind = DangerKind.Submarine, At = e.Position, Nm = Sim.Lanes.CorridorNm, Enemy = e, Key = $"sub:{e.MoverId}" });
            }
            _dangersFrom = view;
            _dangers = list;
            _airThreats.Clear();
            return list;
        }

        // Those that bind `group`: the surface stand-off a deck's group alone; the submarine keep-clear for every one but a helicopter
        // cruiser on a submarine hunt (OnBoatHunt, or `boatHunt`: one weighed for such a hunt).
        private List<Danger> DangersFor(SideView view, TaskForce group, bool boatHunt = false)
        {
            List<Danger> all = Dangers(view);
            bool shy = SurfaceShy(group), boats = boatHunt || OnBoatHunt(group);
            return shy && !boats ? all : all.Where(d => d.Kind == DangerKind.Surface ? shy : !boats).ToList();
        }

        // The danger `p` lies inside (`extra` nm wider), the most pressing first: an enemy group before a boat, the deepest.
        private static Danger Inside(List<Danger> dangers, GeoPoint p, double extra = 0) =>
            dangers.Where(d => GeoPoint.DistanceNm(d.At, p) < d.Nm + extra).OrderBy(d => d.Kind).ThenBy(d => GeoPoint.DistanceNm(d.At, p) - d.Nm).FirstOrDefault();

        // The danger the leg from `a` to `b` enters (one `a` already lies in is left, not entered). (For `group`'s
        // own ways, an enemy group's circle `a` lies in is left by a leg that keeps to Floor: never inside the pair's contact ring, never nearer
        // him than `a` once inside that ring.)
        private Danger Enters(List<Danger> dangers, GeoPoint a, GeoPoint b, TaskForce group = null) =>
            dangers.FirstOrDefault(d => GeoPoint.DistanceNm(d.At, a) >= d.Nm ? Cast.SegmentNm(d.At, a, b) < d.Nm
                                        : group != null && d.Kind == DangerKind.Surface && Cast.SegmentNm(d.At, a, b) < Floor(d, group, a));

        // ((Never inside the pair's contact ring, and never inside 150 nm unless she is already inside 150 nm) How
        // near enemy group `d` a way of `group`'s from `from` may pass: outside his 150 nm, not inside it; inside it, not inside the pair's
        // contact ring (ContactRings.PlanningNm, the larger of the two rings at their settings in the waters she is in; new role: the floor of a
        // kept-safe group's ways inside 150 nm); inside that ring too, not nearer him than she is. 1 nm of slack for the grid.)
        private double Floor(Danger d, TaskForce group, GeoPoint from)
        {
            double here = GeoPoint.DistanceNm(d.At, from);
            if (here >= d.Nm)
                return d.Nm - 1;
            return Math.Min(RingNm(d, group, from), here) - 1;
        }


        // The pair's contact ring (ContactRings.PlanningNm) of enemy group `d` and `group` in the waters at `from`.
        private double RingNm(Danger d, TaskForce group, GeoPoint from)
        {
            TaskForce his = d.Enemy == null ? null : _state.TaskForces.FirstOrDefault(t => t.Id == d.Enemy.MoverId);
            double t = _orders?.Nav == null ? 1 : Sim.ContactRings.WatersT(_orders.Nav.CoastDistanceNm(from));
            return Sim.ContactRings.PlanningNm(_catalog, his, group, t);
        }

        // --- The air, by RouteDanger ------------------------------------------------------------------------------------------------

        // ((The rule: "by the danger map its routes already use (RouteDanger)") RouteDanger.Threat of `points` (a place, or a way) for his side,
        // as it weighs his commanders' ways home today: side id only, the campaign's fog for his side (Knowledge.Fogged: the enemy's bases as his
        // side has seen them within RouteDanger.SeenHours, else what such a base would hold), the enemy groups his side holds (the fog view the
        // truth view was made beside: SideView.Seen), his side's losses. A single place's threat remembered for the view.)
        private readonly Dictionary<string, double> _airThreats = new Dictionary<string, double>(StringComparer.Ordinal);
        internal int AirLooks;

        private double AirThreat(SideView view, IReadOnlyList<GeoPoint> points)
        {
            if (_capitalContext == null)
                return 0;
            string key = points.Count == 1 ? $"{points[0].Lat:F3},{points[0].Lon:F3}" : null;
            if (key != null && ReferenceEquals(view, _dangersFrom) && _airThreats.TryGetValue(key, out double kept))
                return kept;
            AirLooks++;
            double threat = RouteDanger.Threat(_capitalContext, view.SideId, points, (view.Seen ?? view).Enemies);
            if (key != null && ReferenceEquals(view, _dangersFrom))
                _airThreats[key] = threat;
            return threat;
        }

        private double AirAt(SideView view, GeoPoint p)
        {
            Dangers(view);
            return AirThreat(view, new[] { p });
        }

        // The air's danger at `points` (named by the enemy air base weighing most there, RouteDanger.TopAirBase; none: his bases there).
        private Danger AirDanger(SideView view, IReadOnlyList<GeoPoint> points)
        {
            BaseDefinition top = RouteDanger.TopAirBase(_state, view.SideId, points);
            return new Danger { Kind = DangerKind.AirBase, At = top != null ? At(top) : points[0], Base = top, Key = top != null ? $"air:{top.id}" : "air:waters" };
        }

        // A place refused by the air: at or past Gauntlet (`keep`: a place held, at or past Gauntlet + RiseThreat).
        private Danger AirRefuses(SideView view, GeoPoint p, bool keep) =>
            AirAt(view, p) >= RouteDanger.Gauntlet + (keep ? RouteDanger.RiseThreat : 0) ? AirDanger(view, new[] { p }) : null;

        // A way refused by the air: past Gauntlet, and RiseThreat or more over the threat where it starts (one that only leaves those waters is
        // never refused).
        private Danger AirRefusesWay(SideView view, IReadOnlyList<GeoPoint> way)
        {
            if (way == null || way.Count < 2)
                return null;
            double threat = AirThreat(view, way);
            return threat >= RouteDanger.Gauntlet && threat - AirAt(view, way[0]) >= RouteDanger.RiseThreat ? AirDanger(view, way) : null;
        }

        // --- Ways --------------------------------------------------------------------------------------------------------------------

        // ((No path search in a round where nothing changed) `group`'s way by sea to `to` (NavGrid.FindPath; null: none), remembered
        // while its start (to a tenth of a degree) and its goal are the same. CapitalWaySearches: the searches made, for the tests.)
        private readonly Dictionary<string, List<GeoPoint>> _capitalWays = new Dictionary<string, List<GeoPoint>>(StringComparer.Ordinal);
        internal int CapitalWaySearches;

        // (The memories' size, not a rule's figure: how many ways and drawn-back points are remembered before they start again.)
        private const int CapitalWaysKept = 512;

        private List<GeoPoint> CapitalPath(TaskForce group, GeoPoint to)
        {
            GeoPoint from = group.AtSea || _state.Base(group.PortId) is not BaseDefinition port ? group.Position : _state.Position(port);
            if (_orders?.Nav == null)
                return new List<GeoPoint> { from, to };
            string key = $"{group.Id}:{from.Lat:F1},{from.Lon:F1}>{to.Lat:F2},{to.Lon:F2}";
            if (!_capitalWays.TryGetValue(key, out List<GeoPoint> way))
            {
                if (_capitalWays.Count >= CapitalWaysKept)
                    _capitalWays.Clear();
                CapitalWaySearches++;
                _capitalWays[key] = way = _orders.Nav.FindPath(from, to);
            }
            return way;
        }

        // The danger a way (its points) enters or the air refuses, null: none.
        private Danger WayRefused(SideView view, TaskForce group, IReadOnlyList<GeoPoint> way, bool boatHunt = false, bool air = true)
        {
            if (way == null)
                return null;
            List<Danger> dangers = DangersFor(view, group, boatHunt);
            for (int i = 1; i < way.Count; i++)
                if (Enters(dangers, way[i - 1], way[i], group) is Danger hit)
                    return hit;
            return air ? AirRefusesWay(view, way) : null;
        }

        // ((RegionCommand, the pick of a group for a job, after its odds and its reach) A capital group's way by sea to `job`'s place (its
        // station, or the point it is drawn back to) neither entering a hard distance nor past the air's cut; any other group: yes.)
        private bool CapitalWay(SideView view, CommandNode node, TaskForce group, RegionJob job) =>
            !KeptSafe(node, group) || CapitalJob(view, group, job, keep: false) is var (at, _) && WayRefused(view, group, CapitalPath(group, at), BoatHunt(job)) == null;

        // --- Jobs --------------------------------------------------------------------------------------------------------------------

        // A capital group's place for `job` (see the class): where (its station, or the point it is drawn back to) and the danger that drew it
        // back (null: none); null when it may not take or keep it. `keep`: for a job it holds (no margin). Its way: CapitalWay.
        private (GeoPoint At, Danger Drawn)? CapitalJob(SideView view, TaskForce group, RegionJob job, bool keep) =>
            CapitalPlace(view, group, job, keep, out _);

        // A hunt of a submarine (a helicopter cruiser's: weighed without the submarine keep-clear).
        // ((1.0.5, B3) A raided lane stretch's box with no contact (LaneHuntJob) counts as one: carriers kept back, helicopter
        // cruisers hunt it. Tests' switch: LaneHuntIsBoatHunt.)
        private static bool BoatHunt(RegionJob job) => job.Kind == MissionKind.Hunt && (job.Enemy?.Kind == ContactKind.Submarine || LaneHuntIsBoatHunt && job.Enemy == null && job.Key?.StartsWith(LaneHuntJob, StringComparison.Ordinal) == true);

        internal static bool LaneHuntIsBoatHunt = true;

        // A hunt this kept-safe group may not take: a submarine's (a lane stretch's box with it) unless it hunts boats; a surface group's if it keeps
        // clear of them.
        private bool HuntRefused(RegionJob job, TaskForce group) =>
            job.Kind == MissionKind.Hunt && (BoatHunt(job) ? !HuntsBoats(group) : job.Enemy != null && SurfaceShy(group));

        private (GeoPoint At, Danger Drawn)? CapitalPlace(SideView view, TaskForce group, RegionJob job, bool keep, out Danger refused)
        {
            refused = null;
            if (HuntRefused(job, group))
                return null;
            // ((The real maps: a carrier given a base's guard against an enemy surface group coming on, let go as he closes,
            // given it again, eleven jobs in three days) A deck's group guards no base against an enemy surface group: the guard is there to meet
            // him, and she keeps 150 nm from him; the guard goes to another group (a battleship group may take it), she to a station.)
            if (job.Kind == MissionKind.GuardBase && job.Threats?.Count > 0 && SurfaceShy(group))
            {
                refused = DangersFor(view, group).FirstOrDefault(d => d.Kind == DangerKind.Surface && job.Threats.Any(e => e.MoverId == d.Enemy?.MoverId));
                return null;
            }
            List<Danger> dangers = DangersFor(view, group, BoatHunt(job));
            double need = keep ? 0 : StandOffMarginNm;
            if (job.Kind == MissionKind.CoverLane && job.Segment != null)
            {
                refused = dangers.FirstOrDefault(d => job.Segment.DistanceNm(d.At) < d.Nm + need) ?? AirRefusesWay(view, job.Segment.Points);
                return refused != null ? null : (job.Point, null);
            }
            GeoPoint at = job.Kind == MissionKind.CoverLanding && job.Landing != null ? job.Landing.Position
                : job.ConvoyId != 0 && _state.TaskForces.FirstOrDefault(t => t.Id == job.ConvoyId) is TaskForce convoy ? convoy.Position : job.Point;
            double half = job.Kind is MissionKind.CoverLanding or MissionKind.Escort ? 0
                : job.AreaNm > 0 ? job.AreaNm : job.Kind == MissionKind.GuardBase ? Missions.Sizes.Min() : job.Enemy != null ? InterceptBoxNm : Missions.Sizes.Max();
            double orbit = half * Math.Sqrt(2);
            Danger near = Inside(dangers, at, orbit + need) ?? AirRefuses(view, at, keep);
            if (near == null)
                return (at, null);
            // (Only a patrol or a hunt round a place, not a hold, may be drawn back: a guard keeps off its base, a cover with its landing. Drawn
            // back always with the margins to spare, so that the point is the same given or kept.)
            if (!(job.Kind is MissionKind.Patrol or MissionKind.Hunt) || job.Hold || job.Enemy != null || !(ClearPoint(view, group, dangers, at, half, orbit + StandOffMarginNm) is GeoPoint clear))
            {
                refused = near;
                return null;
            }
            return (clear, near);
        }

        // Of the points within `within` nm of `station` at sea (rings of RouteDanger.SampleNm, each in Rhythm.BearingStepDeg steps) `clearNm`
        // clear of every hard distance and short of Gauntlet, the one of lowest threat, the nearest of those; null: none. Remembered while the
        // hard distances that could reach it and the station's own threat are the same (ClearPointSearches: the searches made, for the tests).
        private readonly Dictionary<string, GeoPoint?> _clearPoints = new Dictionary<string, GeoPoint?>(StringComparer.Ordinal);
        internal int ClearPointSearches;

        private GeoPoint? ClearPoint(SideView view, TaskForce group, List<Danger> dangers, GeoPoint station, double within, double clearNm)
        {
            double reach = within + clearNm + CommandRules.CarrierStandOffNm;
            string near = string.Join(";", dangers.Where(d => GeoPoint.DistanceNm(d.At, station) <= reach).Select(d => $"{d.Key}@{d.At.Lat:F1},{d.At.Lon:F1}"));
            string key = $"{station.Lat:F3},{station.Lon:F3}|{within:0}|{clearNm:0}|{near}|{AirAt(view, station):F1}";
            if (_clearPoints.TryGetValue(key, out GeoPoint? kept))
                return kept;
            ClearPointSearches++;
            GeoPoint? best = null;
            double bestThreat = double.MaxValue;
            for (double r = RouteDanger.SampleNm; r <= within + 1e-6; r += RouteDanger.SampleNm)
                for (double b = 0; b < 360; b += Rhythm.BearingStepDeg)
                {
                    GeoPoint p = GeoPoint.Offset(station, b, r);
                    if (Inside(dangers, p, clearNm) != null || _orders?.Nav != null && !_orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM))
                        continue;
                    double threat = AirAt(view, p);
                    // (The lower threat first; a ring further out only for a lower one.)
                    if (threat < RouteDanger.Gauntlet && threat < bestThreat - 1e-9)
                        (best, bestThreat) = (p, threat);
                }
            if (_clearPoints.Count >= CapitalWaysKept)
                _clearPoints.Clear();
            _clearPoints[key] = best;
            return best;
        }

        // Why, as said: "opening the range from Frunze Group", "keeping clear of the air base at Vladivostok", "keeping clear of a submarine
        // contact 50 nm north of Wakkanai"; an enemy group his side does not hold, A1's report ("opening the range on an intelligence report of a
        // contact ..."); `doing`: the short form for its Doing ("opening the range from a reported contact").
        private string Caution(SideView view, Danger d, bool doing = false) => d.Kind switch
        {
            DangerKind.AirBase => d.Base != null ? $"keeping clear of the air base at {d.Base.name}" : "keeping clear of the enemy's bases in those waters",
            DangerKind.Submarine => $"keeping clear of a submarine contact {IntelWhere(_state, d.At)}",
            _ => HeldBySide(view, d.Enemy) ? $"opening the range from {EnemyName(view, d.Enemy)}" : doing ? $"opening the range from {ReportedContact}" : IntelStandOff(_state, d.At),
        };

        // What it is kept clear of, as a noun: "the air base at Knevichi", "Frunze Group", "a reported contact" (A1), "a submarine contact ...".
        private string ClearOf(SideView view, Danger d) => d.Kind switch
        {
            DangerKind.Surface => HeldBySide(view, d.Enemy) ? EnemyName(view, d.Enemy) : ReportedContact,
            DangerKind.Submarine => $"a submarine contact {IntelWhere(_state, d.At)}",
            _ => d.Base != null ? $"the air base at {d.Base.name}" : "the enemy's bases in those waters",
        };

        // A patrol drawn back, why, in its order: "keeping clear of the air base at Vladivostok", "keeping clear of Frunze Group", ...
        private string DrawnWhy(SideView view, Danger d) => $"keeping clear of {ClearOf(view, d)}";

        // ((RegionCommand) A job's place and words for `group`: a capital group's drawn-back point and its order with why ("patrol the approaches
        // to Maizuru, keeping clear of the air base at Vladivostok"); any other group's, the job's own.)
        private (GeoPoint At, string What, Danger Drawn) JobFor(SideView view, CommandNode node, TaskForce group, RegionJob job, bool keep)
        {
            if (KeptSafe(node, group) && CapitalJob(view, group, job, keep) is var (at, drawn) && drawn != null)
                return (at, $"{job.What}, {DrawnWhy(view, drawn)}", drawn);
            return (job.Point, job.What, null);
        }

        // ((Handed operations get done or are refused plainly) A phase handed down (a "hand:" job) that `group` could do but for
        // what it is kept clear of: "<group> is kept clear of <danger>" (Admiralty's "no group of his is free" says it, HandedRound); null: not so.)
        private string HandedRefusal(SideView view, CommandNode node, TaskForce group, RegionJob job)
        {
            if (job.HandedPhase == null || !KeptSafe(node, group) || !FitsKind(view, node, group, job, keep: false, safety: false))
                return null;
            Danger why = null;
            if (CapitalPlace(view, group, job, keep: false, out Danger refused) is var (at, _))
                why = WayRefused(view, group, CapitalPath(group, at), BoatHunt(job));
            else
                why = refused;
            return why == null ? null : $"{group.Name} is kept clear of {ClearOf(view, why)}";
        }

        // ((A1's rule: one line per group and cause) Whether this cause is said now for `node`: the first time (CommandNode.Cautions; an enemy
        // group his side does not hold by A1's FirstReport), and only inside his post.)
        private bool FirstCaution(SideView view, CommandNode node, Danger d)
        {
            bool first = d.Kind == DangerKind.Surface && !HeldBySide(view, d.Enemy) ? FirstReport(node, d.Enemy.MoverId) : !node.Cautions.Contains(d.Key);
            if (first && !node.Cautions.Contains(d.Key))
                node.Cautions.Add(d.Key);
            return first && _state.Command?.Inside(node) != false;
        }

        // Its causes gone (the enemy no longer known there, the air base no longer the enemy's) forgotten: said again if they come back.
        private void ForgetCautions(SideView view, CommandNode node)
        {
            if (node.Cautions.Count == 0)
                return;
            var now = new HashSet<string>(Dangers(view).Select(d => d.Key), StringComparer.Ordinal);
            node.Cautions.RemoveAll(k => k.StartsWith("air:", StringComparison.Ordinal)
                ? k != "air:waters" && !(_state.OwnerOf(k.Substring(4)) is string owner && owner != view.SideId)
                // (Her stand-off's strikes said (StandingStrike): while that enemy stays a danger.)
                : k.StartsWith(StrikeKey, StringComparison.Ordinal) ? !now.Contains("surface:" + k.Substring(StrikeKey.Length))
                : k.StartsWith(PortKey, StringComparison.Ordinal) ? !now.Contains("surface:" + k.Substring(PortKey.Length))
                : !now.Contains(k));
        }

        private const string StrikeKey = "strike:";

        // ((Withdraws the player's way, keeps striking) Whether `group` under `node`, a deck's group kept
        // safe, stands off `enemy` now: sailing clear of him (her CommandMoveTask from him), or him closing within her stand-off and its margin
        // (Closing's trigger). Its strikes on him wait no StrikeRespiteHours (BaseCommand.Strike).)
        // ((An enemy that keeps coming) Only while her move is away from him (her CommandMoveTask
        // from him, or her ReturnTask cornered by him) or he was closing at her commander's last look (_closingOn: Closing's test); one passing
        // at 170 nm without closing keeps the 24 h wait.)
        internal bool StandsOff(SideAiState ai, CommandNode node, TaskForce group, KnownEnemy enemy) =>
            group != null && enemy != null && SurfaceShy(group) && KeptSafe(node, group)
            && (ai.Tasks.OfType<CommandMoveTask>().Any(t => t.MoverId == group.Id && t.FromId == enemy.MoverId)
                || ai.Tasks.OfType<ReturnTask>().Any(t => t.MoverId == group.Id && t.KeptClearOf == enemy.MoverId)
                || _closingOn.TryGetValue(group.Id, out HashSet<int> closing) && closing.Contains(enemy.MoverId));

        // (A group cornered and making for port (ReturnTask.KeptClearOf) whose enemy is gone or StandOffMarginNm
        // beyond her stand-off from every enemy surface group: the return dropped, her work taken up again by the usual rules. True: dropped.)
        private bool ClearAgain(SideView view, SideAiState ai, CommandNode node, TaskForce group, ReturnTask going)
        {
            if (going.KeptClearOf == 0 || !group.AtSea)
                return false;
            List<Danger> dangers = DangersFor(view, group).Where(d => d.Kind == DangerKind.Surface).ToList();
            if (Inside(dangers, group.Position, StandOffMarginNm) is Danger still)
            {
                // ((Should-fix 2) Her port as her way home found it since the last round, named once.)
                SayHome(view, node, group, still);
                return false;
            }
            ai.Tasks.Remove(going);
            group.Route.Clear();
            group.DestinationPortId = null;
            return true;
        }

        // Whether this strike is her stand-off's first on `enemy` (said "standing off <enemy>; her air wing strikes."; the next ones the plain
        // "air strike on <enemy>."): once per stand-off, kept in CommandNode.Cautions while he stays a danger (ForgetCautions).
        internal bool StandingStrike(CommandNode node, KnownEnemy enemy)
        {
            string key = StrikeKey + enemy.MoverId;
            if (node.Cautions.Contains(key))
                return false;
            node.Cautions.Add(key);
            return true;
        }

        // `group`'s route as it sails it (from where it is, its points left).
        private static List<GeoPoint> Sailing(TaskForce group)
        {
            var way = new List<GeoPoint> { group.Position };
            way.AddRange(group.Route.Select(p => p.Point));
            return way;
        }

        // ((Its way there keeps out of the danger) A capital group on its commanders' job whose route as set (taking its work up
        // again after a stand-off, a port call or a chase; or an enemy come across it since) enters a hard distance or is past the air's cut:
        // stopped and let go of the job at once (its sector gives it a clear one at its next round), why said once (SayLetGo). True: let go. Each
        // round and after each order given it (CommandOne), a walk along its route: no search.)
        private bool WayHolds(SideView view, CommandTree tree, CommandNode node, TaskForce group)
        {
            if (!group.AtSea || group.Route.Count == 0 || node.TaskedBy == 0 || node.Work == null || !KeptSafe(node, group)
                || !(WayRefused(view, group, Sailing(group), air: (_state.Now - node.TaskedAt).TotalHours >= ReassignHours) is Danger hit))
                return false;
            string was = node.Job;
            tree.Release(_state, node, group);
            PutAway(group);
            SayLetGo(view, node, group, hit, was);
            return true;
        }

        // ((A carrier went back and forth between her free hand's area and the enemy coming on) A kept-safe capital group goes
        // back to its free hand's area only when that place lies StandOffMarginNm clear of the hard distances and its straight way enters none;
        // any other group: as before.)
        private bool CapitalMayReturn(SideView view, CommandNode node, TaskForce group, GeoPoint to)
        {
            if (!KeptSafe(node, group))
                return true;
            List<Danger> dangers = DangersFor(view, group);
            return Inside(dangers, to, StandOffMarginNm) == null && Enters(dangers, group.Position, to, group) == null;
        }

        // ((The 150 nm is kept against a closing enemy too) An enemy surface group within its 150 nm plus
        // StandOffMarginNm (30 nm, new role: how early she turns from one that comes on) that is nearer than at her commander's last look
        // (CommandNode.Ranges, saved): she opens the range before he crosses 150 nm. One passing at 170 nm and not closing does not move her.)
        private static Danger Closing(List<Danger> dangers, CommandNode node, TaskForce group) =>
            dangers.Where(d => d.Kind == DangerKind.Surface && d.Enemy != null && GeoPoint.DistanceNm(d.At, group.Position) < d.Nm + StandOffMarginNm
                               && node.Ranges.TryGetValue(d.Enemy.MoverId, out double was) && GeoPoint.DistanceNm(d.At, group.Position) < was - 1e-6)
                .OrderBy(d => GeoPoint.DistanceNm(d.At, group.Position)).FirstOrDefault();

        // Her range to each enemy surface group within twice that margin of her 150 nm, for the next look; the others forgotten.
        private static void RememberRanges(List<Danger> dangers, CommandNode node, TaskForce group)
        {
            node.Ranges.Clear();
            foreach (Danger d in dangers.Where(d => d.Kind == DangerKind.Surface && d.Enemy != null))
            {
                double nm = GeoPoint.DistanceNm(d.At, group.Position);
                if (nm < d.Nm + 2 * StandOffMarginNm)
                    node.Ranges[d.Enemy.MoverId] = nm;
            }
        }

        // (CommandOne) A capital group inside a hard distance, or an enemy group closing on it (Closing), sails clear of it (see the class); true
        // when it was sent.
        // (A group the player commands himself (its node under his direct control, or his post's) at sea within the surface join
        // range of a battle in open sea (ContactRanges.OpenSea.SurfaceJoinNm, 200 nm: a group that could fight in her battle) of her, the nearest
        // to her; null: none.)
        private TaskForce BesideHer(TaskForce group, Danger near)
        {
            CommandTree tree = _state.Command;
            if (tree == null)
                return null;
            double reach = ContactRanges.OpenSea.SurfaceJoinNm;
            return _state.TaskForces.Where(t => t != group && t.SideId == group.SideId && t.AtSea && t.Convoy == null && t.Ships.Count > 0
                                                && tree.NodeOf(t.Id) is CommandNode n && (!tree.Automatic(n) || n.Id == tree.PlayerNodeId)
                                                && GeoPoint.DistanceNm(t.Position, group.Position) <= reach)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, group.Position)).ThenBy(t => t.Id).FirstOrDefault();
        }

        // How near `at` her way to `to` as sailed (CapitalPath) passes; 0 with no way.
        private double WayNearest(GeoPoint at, TaskForce group, GeoPoint to)
        {
            List<GeoPoint> way = CapitalPath(group, to);
            if (way == null || way.Count == 0)
                return 0;
            double nearest = Cast.SegmentNm(at, group.Position, way[0]);
            for (int i = 1; i < way.Count; i++)
                nearest = Math.Min(nearest, Cast.SegmentNm(at, way[i - 1], way[i]));
            return nearest;
        }

        // ((No path search of KeepClear more than once per half-hour round per group) Between rounds
        // (CommandAgain: her move ended before the next round) no search: she sails on the bearing her last way out took, StandOffMarginNm at a
        // time, until the round looks again. KeepClearSearches: the searches made, for the tests. Not saved: after a load the next round
        // searches.)
        internal int KeepClearSearches;
        private bool _betweenRounds;
        private readonly Dictionary<int, (double Bearing, CommandMoveTask Move)> _clearWay = new Dictionary<int, (double, CommandMoveTask)>();
        // ((An enemy that keeps coming) The enemy groups closing on each kept-safe group at its last look
        // (Closing's test, before RememberRanges), by group id: StandsOff.)
        private readonly Dictionary<int, HashSet<int>> _closingOn = new Dictionary<int, HashSet<int>>();

        private bool KeepClear(SideView view, SideAiState ai, CommandNode node, TaskForce group)
        {
            List<Danger> dangers = DangersFor(view, group);
            ForgetCautions(view, node);
            Danger near = Inside(dangers, group.Position) ?? Closing(dangers, node, group);
            if (!_betweenRounds)
            {
                _closingOn[group.Id] = new HashSet<int>(dangers.Where(d => d.Kind == DangerKind.Surface && d.Enemy != null && Closing(new List<Danger> { d }, node, group) != null)
                                                               .Select(d => d.Enemy.MoverId));
                RememberRanges(dangers, node, group);
            }
            if (near == null)
            {
                // (Clear of him (outside his 150 nm and him not closing): her move away from him over, so her Doing no
                // longer says she opens the range while other work sails her.)
                if (!_betweenRounds && ai.TaskOf(group.Id) is CommandMoveTask { Clearing: false } away && (away.KeepingClear || away.FromId != 0)
                    && !(group.Route.Count > 0 && GeoPoint.DistanceNm(group.Route[group.Route.Count - 1].Point, away.Point) < 1))
                {
                    ai.Tasks.Remove(away);
                    _clearWay.Remove(group.Id);
                }
                return false;
            }
            if (_betweenRounds)
            {
                if (!_clearWay.TryGetValue(group.Id, out var last) || last.Move.FromId != (near.Enemy?.MoverId ?? 0)
                    || !_orders.Nav.TrySnapToSea(GeoPoint.Offset(group.Position, last.Bearing, StandOffMarginNm), out GeoPoint on))
                    return false;
                Assign(ai, new CommandMoveTask { MoverId = group.Id, Point = on, Why = last.Move.Why, FromId = last.Move.FromId, KeepingClear = last.Move.KeepingClear });
                node.Doing = last.Move.Why;
                return true;
            }
            // (StandOffMarginNm past his 150 nm, or past where she is now when he comes on from farther: she gains ground
            // each time, not a few miles.)
            double from = GeoPoint.BearingDeg(near.At, group.Position), radius = Math.Max(near.Nm, GeoPoint.DistanceNm(near.At, group.Position)) + StandOffMarginNm;
            GeoPoint? best = null;
            List<GeoPoint> own = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == group.SideId).Select(At).ToList();
            List<Danger> others = dangers.Where(d => d != near).ToList();
            // ((Withdraws the player's way, keeps striking) Behind one of HIS groups when one is beside her
            // (BesideHer: a group he commands himself, at sea within a battle's join range of her): the point on her circle on the far side of it
            // from the enemy; else toward her own bases, as before.)
            TaskForce his = near.Kind == DangerKind.Surface ? BesideHer(group, near) : null;
            GeoPoint? behind = his == null ? (GeoPoint?)null : GeoPoint.Offset(near.At, GeoPoint.BearingDeg(near.At, his.Position), Math.Max(radius, GeoPoint.DistanceNm(near.At, his.Position) + StandOffMarginNm));
            // (Her way out keeps to Floor: outside his 150 nm never into it; inside it, never inside the pair's
            // contact ring, so she may sail round between that ring and 150 nm; inside the ring, never nearer him.)
            double floor = Floor(near, group, group.Position);
            // ((Rule 2: when opening the range is not working, she makes for port) Already sailing clear of him (her
            // way out from him, or her way home cornered by him), him inside his 150 nm and still closing (nearer than at her commander's last
            // look, Closing's test: _closingOn): she stops manoeuvring and makes for port, the cornered branch below.)
            // (Making for port already: she keeps on home until clear of every enemy group (ClearAgain), her way home kept round him where a way
            // exists (KeepHomeClear); no way out picked again, so she does not turn back and forth.)
            if (ai.TaskOf(group.Id) is ReturnTask { KeptClearOf: > 0 } homeward)
            {
                if (homeward.Ordered)
                    KeepHomeClear(view, _capitalContext, node, group, homeward);
                SayHome(view, node, group, near);
                node.Doing = $"{Caution(view, near, doing: true)}, making for {(_state.Base(group.DestinationPortId)?.name ?? "port")}";
                return true;
            }
            bool goingAway = near.Kind == DangerKind.Surface && near.Enemy != null
                             && ai.TaskOf(group.Id) is CommandMoveTask { KeepingClear: true } away2 && away2.FromId == near.Enemy.MoverId;
            bool notWorking = goingAway && GeoPoint.DistanceNm(near.At, group.Position) < near.Nm
                              && _closingOn.TryGetValue(group.Id, out HashSet<int> closer) && closer.Contains(near.Enemy.MoverId);
            // ((Rule 3: a chosen way out is kept) Her way out from him still sailed, still keeping Floor against where
            // he is now, and rule 2 not fired: kept, no new point (no re-pick each round because he moved).)
            if (!notWorking && ai.TaskOf(group.Id) is CommandMoveTask { KeepingClear: true } keep && keep.FromId == (near.Enemy?.MoverId ?? 0)
                && group.Route.Count > 0 && GeoPoint.DistanceNm(group.Route[group.Route.Count - 1].Point, keep.Point) < 1 && WayKeeps(near, group, Sailing(group), floor))
            {
                node.Doing = keep.Why;
                return true;
            }
            // ((She withdraws behind the player's group or toward her own bases instead of straight away) Among
            // the points that keep Floor: behind his group when one is beside her, else the nearest of her own bases (the lower air threat first, by
            // RiseThreat steps, as before); straight away only when nothing else keeps Floor; nothing at all: cornered, below.)
            var clear = new List<(GeoPoint P, double Band, double Home, bool Straight)>();
            for (double off = 0; off <= 90 + 1e-6; off += Rhythm.RingStepDeg)
                foreach (double side in off == 0 ? new[] { 1.0 } : new[] { 1.0, -1.0 })
                {
                    if (!_orders.Nav.TrySnapToSea(GeoPoint.Offset(near.At, from + side * off, radius), out GeoPoint p) || GeoPoint.DistanceNm(near.At, p) < near.Nm
                        || others.Any(d => GeoPoint.DistanceNm(d.At, p) < d.Nm) || Enters(others, group.Position, p, group) != null
                        // (Nor one whose straight way there passes nearer him than Floor.)
                        || Cast.SegmentNm(near.At, group.Position, p) < floor)
                        continue;
                    double threat = AirAt(view, p);
                    if (threat >= RouteDanger.Gauntlet)
                        continue;
                    // (The lower threat first, by RiseThreat steps; then behind his group, else the nearer own base.)
                    double home = behind is GeoPoint b0 ? GeoPoint.DistanceNm(b0, p) : own.Count == 0 ? off : own.Min(b => GeoPoint.DistanceNm(b, p));
                    clear.Add((p, Math.Floor(threat / RouteDanger.RiseThreat), home, off == 0));
                }
            // (Nor one whose way as sailed (CapitalPath: round a coast) passes nearer him than Floor: a point beyond a
            // peninsula is reached past him. Searched in that order, until one holds.)
            KeepClearSearches++;
            // ((Rule 1) Nor one whose way as sailed is longer than Commander.ReachMargin (1.3, new role: the longest a
            // way out may run round land, against its straight line): a point snapped across a peninsula is not reached the long way round.)
            foreach (var c in notWorking ? Enumerable.Empty<(GeoPoint P, double Band, double Home, bool Straight)>() : clear.OrderBy(c => c.Straight).ThenBy(c => c.Band).ThenBy(c => c.Home))
                if (WayNearest(near.At, group, c.P) >= floor && WayLength(group, c.P) <= ReachMargin * GeoPoint.DistanceNm(group.Position, c.P))
                {
                    best = c.P;
                    break;
                }
            bool cornered = best == null;
            PutAway(group);
            string said, why;
            // ((Toward her own bases) Cornered by an enemy group: she makes for port as any group
            // going home (a ReturnTask; its odds and break-off as any group's going home), to the first of her ways home (AiTask.HomeWays) whose
            // route keeps out of every hard distance (Enters, Floor) to a port outside them; clear of him again she takes work by the usual rules
            // (ClearAgain). No such way: home as any group goes (ReturnTask.Execute's GoHome, the least-threat way as today). (The port named only when her course is set to it here; else "making for port", the port not known yet.)
            List<RouteDanger.Way> ways = cornered && near.Kind == DangerKind.Surface && near.Enemy != null && _capitalContext != null
                ? AiTask.HomeWays(_capitalContext, group).ToList() : new List<RouteDanger.Way>();
            RouteDanger.Way homeWay = ways.FirstOrDefault(w => w.Route != null && w.Route.Count > 0 && Inside(dangers, _state.Position(w.Port)) == null
                                                               && Enumerable.Range(1, w.Route.Count - 1).All(i => Enters(dangers, w.Route[i - 1], w.Route[i], group) == null)
                                                               && Enters(dangers, group.Position, w.Route[0], group) == null);
            bool set = homeWay != null && _orders.SetCourse(group, _state.Position(homeWay.Port), append: false) == null;
            string makingFor = set ? homeWay.Port.name : ways.Count > 0 ? "port" : null;
            if (makingFor != null)
            {
                why = $"{Caution(view, near, doing: true)}, making for {makingFor}";
                // (A clear way: its course set here to that port, Ordered, so the task only sees her in (ReturnTask.Execute). None: the task finds
                // her way home itself. No PortId either way, so it is a way home, not a call-in, for the battle and the route watch.)
                Assign(ai, new ReturnTask { MoverId = group.Id, KeptClearOf = near.Enemy.MoverId, Ordered = set });
                if (set)
                    _homeSaid[group.Id] = homeWay.Port.id;
                else
                    _homeSaid.Remove(group.Id);
                said = Ranged(view, near, group, why, $", making for {makingFor}");
                _clearWay.Remove(group.Id);
            }
            else
            {
                // (Cornered by a submarine or the air, or with no way home: straight away, as before, and on that way the odds and their
                // break-off decide (KeepingClear false).)
                if (cornered && _orders.Nav.TrySnapToSea(GeoPoint.Offset(near.At, from, radius), out GeoPoint straight))
                    best = straight;
                if (best == null)
                    return false;
                // (Falling back behind his group: said so, the intent readable.)
                string behindHim = his != null && !cornered ? $", falling back behind {his.Name}" : "";
                why = Caution(view, near, doing: true) + behindHim;
                var move = new CommandMoveTask { MoverId = group.Id, Point = best.Value, Why = why, FromId = near.Enemy?.MoverId ?? 0, KeepingClear = !cornered };
                Assign(ai, move);
                _clearWay[group.Id] = (GeoPoint.BearingDeg(group.Position, best.Value), move);
                said = Ranged(view, near, group, why, behindHim);
            }
            // ((Rule 2) The port decision said once per group and enemy, apart from the turn's line (PortKey).)
            bool first = FirstCaution(view, node, near);
            if (makingFor != null && near.Enemy != null)
            {
                string key = PortKey + near.Enemy.MoverId;
                first = !node.Cautions.Contains(key);
                if (first)
                    node.Cautions.Add(key);
            }
            Did(node, group, said, quiet: !first);
            node.Doing = why;
            return true;
        }

        private const string PortKey = "port:";

        // ((Rule 3) Whether a way (its points from where she is) keeps Floor `floor` against enemy group `d` where he is now.)
        private static bool WayKeeps(Danger d, TaskForce group, List<GeoPoint> way, double floor)
        {
            for (int i = 1; i < way.Count; i++)
                if (Cast.SegmentNm(d.At, way[i - 1], way[i]) < floor)
                    return false;
            return true;
        }

        // ((Rule 1) The length of her way as sailed to `to` (CapitalPath); infinite with none.)
        private double WayLength(TaskForce group, GeoPoint to)
        {
            List<GeoPoint> way = CapitalPath(group, to);
            if (way == null || way.Count == 0)
                return double.MaxValue;
            double nm = GeoPoint.DistanceNm(group.Position, way[0]);
            for (int i = 1; i < way.Count; i++)
                nm += GeoPoint.DistanceNm(way[i - 1], way[i]);
            return nm;
        }

        // Her line: held and with no sensor sweep, or his side's fresh contact, with the range as before ("(N nm off)" before `tail`); else
        // `why`, or A1's report for an enemy his side does not hold.
        private string Ranged(SideView view, Danger near, TaskForce group, string why, string tail) =>
            near.Kind == DangerKind.Surface && HeldBySide(view, near.Enemy)
                ? !Knowledge.SensorsSweep(_state) ? $"{Caution(view, near, doing: true)} ({GeoPoint.DistanceNm(near.At, group.Position):0} nm off){tail}"
                : FreshContact(view, near.Enemy) is Contact fresh ? $"{Caution(view, near, doing: true)} ({GeoPoint.DistanceNm(fresh.Position, group.Position):0} nm off){tail}" : why
                : Caution(view, near) + tail;

        // ((The fix round, item 5: "a kept-safe capital group's ReturnTask must not cross the 150 nm of an enemy surface group or the 50 nm of a
        // held submarine contact when a way round exists") On its way home (ReturnTask, its way set by AiTask.GoHome as for every group) a route
        // entering a hard distance: another port's way that enters none (AiTask.HomeWays, the best first), else led round that distance on its
        // circle plus StandOffMarginNm in Rhythm.RingStepDeg steps toward its port when that way is clear; neither: it sails the way it has
        // (the least-threat way, as today). Said once per cause. True: changed.)
        private readonly Dictionary<int, string> _homeTried = new Dictionary<int, string>();

        private bool KeepHomeClear(SideView view, AiContext context, CommandNode node, TaskForce group, ReturnTask going = null)
        {
            if (!group.AtSea || group.Route.Count == 0 || !(group.DestinationPortId is string portId) || !KeptSafe(node, group))
                return false;
            List<Danger> dangers = DangersFor(view, group);
            List<GeoPoint> sailing = Sailing(group);
            Danger hit = null;
            for (int i = 1; i < sailing.Count && hit == null; i++)
                hit = Enters(dangers, sailing[i - 1], sailing[i], group);
            if (hit == null)
                return false;
            // (Tried already for this port and cause with no clear way: not searched again until either changes.)
            string tried = $"{portId}|{hit.Key}@{hit.At.Lat:F1},{hit.At.Lon:F1}";
            if (_homeTried.TryGetValue(group.Id, out string last) && last == tried)
                return false;
            _homeTried[group.Id] = tried;
            bool Clear(IReadOnlyList<GeoPoint> way)
            {
                for (int i = 1; i < way.Count; i++)
                    if (Enters(dangers, way[i - 1], way[i], group) != null)
                        return false;
                return true;
            }
            RouteDanger.Way other = context == null ? null : AiTask.HomeWays(context, group, except: portId).FirstOrDefault(w => w.Route != null && Clear(w.Route));
            BaseDefinition home = other?.Port ?? _state.Base(portId);
            var points = new List<GeoPoint>();
            if (other == null)
            {
                double from = GeoPoint.BearingDeg(hit.At, group.Position), toward = GeoPoint.BearingDeg(hit.At, _state.Position(home));
                double turn = ((toward - from) % 360 + 540) % 360 - 180, radius = hit.Nm + StandOffMarginNm;
                GeoPoint port = _state.Position(home);
                for (double step = Rhythm.RingStepDeg; ; step += Rhythm.RingStepDeg)
                {
                    GeoPoint p = GeoPoint.Offset(hit.At, from + (turn < 0 ? -1 : 1) * Math.Min(step, Math.Abs(turn)), radius);
                    points.Add(p);
                    // (Until the way on from there to its port is clear of it, as a shadow let go is led round: SailClear.)
                    if (step >= Math.Abs(turn) || Cast.SegmentNm(hit.At, p, port) >= hit.Nm)
                        break;
                }
                var round = new List<GeoPoint> { group.Position };
                round.AddRange(points);
                round.Add(_state.Position(home));
                if (!Clear(round))
                    return false;
            }
            group.Route.Clear();
            bool set = true;
            foreach (GeoPoint p in points)
                set &= set && _orders.SetCourse(group, p, append: true) == null;
            if (!set || _orders.SetCourse(group, _state.Position(home), append: points.Count > 0) != null)
            {
                // (Not set: back on the way it had.)
                group.Route.Clear();
                _orders.SetCourse(group, _state.Position(_state.Base(portId)), append: false);
                return false;
            }
            // (Another port: its task keeps PortId null, "home, to whichever port": a ReturnTask with a
            // PortId is a call-in to that port, which the battle reads as not homeward (BattleOrders) and the route watch as not going home
            // (Commander.Reroute); with none it ends when she enters any port of hers (ReturnTask.Execute), the one she now sails to.)
            string said = $"{Caution(view, hit)}; home to {home.name} {(other != null ? "instead" : "the long way round")}";
            // (Another port: said once per change of port, the enemy's caution said before or not.)
            bool newPort = other != null && !(_homeSaid.TryGetValue(group.Id, out string saidPort) && saidPort == home.id);
            if (other != null)
                _homeSaid[group.Id] = home.id;
            Did(node, group, said, quiet: !newPort && !FirstCaution(view, node, hit));
            return true;
        }

        // (The port she is making for, by group id, as last named in a line of hers ("making for <port>",
        // "home to <port> instead"). Not saved: after a load a port is named once more at most.)
        private readonly Dictionary<int, string> _homeSaid = new Dictionary<int, string>();

        // Her port changed since she last named one (her way home found by the task, or led to another port): "...; home to <port> instead.",
        // once per change of port.
        private void SayHome(SideView view, CommandNode node, TaskForce group, Danger cause)
        {
            if (cause == null || !(group.DestinationPortId is string port) || _homeSaid.TryGetValue(group.Id, out string was) && was == port || !(_state.Base(port) is BaseDefinition b))
                return;
            _homeSaid[group.Id] = port;
            Did(node, group, $"{Caution(view, cause)}; home to {b.name} instead", quiet: false);
        }

        // (CommandOne, before it takes up its work) A capital group whose job is no longer clear (its place inside a hard distance, or past the
        // air's cut for a held place) does not sail back to it: let go at once (its sector gives it a clear one at its next round), its Doing
        // the cause. True: let go. (Its way back: WayHolds, once the order has set it.)
        private bool CapitalHolds(SideView view, CommandTree tree, CommandNode node, TaskForce group)
        {
            if (node.Work == null || node.TaskedBy == 0 || !KeptSafe(node, group) || !(CapitalCause(view, node, group) is Danger hit))
                return false;
            string was = node.Job;
            tree.Release(_state, node, group);
            SayLetGo(view, node, group, hit, was);
            return true;
        }

        // The danger its work lies in now (its place with its box's orbit, or past the air's cut for a held place; a lane's line), null: none.
        private Danger CapitalCause(SideView view, CommandNode node, TaskForce group)
        {
            GroupMission work = node.Work;
            if (work == null)
                return null;
            List<Danger> dangers = DangersFor(view, group);
            // ((The real maps: the air's threat counts the enemy's flights and contacts too, and moves by more than its
            // RiseThreat margin within hours) The air's cut for a held place only once ReassignHours (A2's lock, 6 h) have passed since its job
            // was given; the hard distances at once.)
            bool air = (_state.Now - node.TaskedAt).TotalHours >= ReassignHours;
            if (work.Kind == MissionKind.CoverLane)
                return _seaLanes?.Network.Segment(work.SegmentId) is LaneSegment segment
                    ? dangers.FirstOrDefault(d => segment.DistanceNm(d.At) < d.Nm) ?? (air && AirThreat(view, segment.Points) >= RouteDanger.Gauntlet + RouteDanger.RiseThreat ? AirDanger(view, segment.Points) : null)
                    : null;
            if (!(work.Point is GeoPoint at) || at.Equals(default(GeoPoint)))
                return null;
            double orbit = work.Kind is MissionKind.Patrol or MissionKind.Hunt or MissionKind.GuardBase ? Missions.AreaOf(work) * Math.Sqrt(2) : 0;
            GeoPoint place = work.Kind == MissionKind.CoverLanding && _state.TaskForces.FirstOrDefault(t => t.Id == work.TargetId) is TaskForce landing ? landing.Position : at;
            return Inside(dangers, place, orbit) ?? (air ? AirRefuses(view, place, keep: true) : null);
        }

        // ((The real maps) Whether a capital group may keep, or be given, `job`: the job it holds judged at the place it holds
        // (CapitalCause: its drawn-back point as it is, not a draw-back worked out afresh); any other, as given (CapitalJob).
        private bool CapitalKeeps(SideView view, CommandNode node, TaskForce group, RegionJob job, bool keep) =>
            keep && node.Job == job.Key && node.Work != null ? CapitalCause(view, node, group) == null && !HuntRefused(job, group)
            : CapitalJob(view, group, job, keep) != null;

        // Let go of its job to keep clear (`was`, its key): its Doing why; the line once per group and cause, inside his post.
        private void SayLetGo(SideView view, CommandNode node, TaskForce group, Danger cause, string was)
        {
            // ((1.0.5, C3) No job key in a text he reads.)
            node.Doing = $"{Caution(view, cause, doing: true)}; awaiting its next order";
            if (FirstCaution(view, node, cause))
                _state.Tell(group.SideId, $"{group.Name} ({Commanders.TitleOr(_state, node)}): {Caution(view, cause)}; leaving its station.", MessageKind.Fleet, MessageLevel.Routine,
                    group.Position, group.Id).Sent(group.Name);
        }

        // ((The fix round, item 6: the counters' test) The region's two questions of a capital group for a patrol at `station` (its place, then
        // its way), as RegionCommand asks them in a round, with `context` its round's.)
        internal bool CapitalPatrolFits(SideView view, AiContext context, CommandNode node, TaskForce group, GeoPoint station, double areaNm, out GeoPoint place)
        {
            _capitalContext = context;
            var job = new RegionJob { Key = $"{PatrolJob}test:0", Kind = MissionKind.Patrol, Point = station, AreaNm = areaNm, What = "patrol" };
            place = default;
            if (!(CapitalJob(view, group, job, keep: false) is var (at, _)))
                return false;
            place = at;
            return CapitalWay(view, node, group, job);
        }
    }
}
