using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Orders driven by what the Admiralty learns of the enemy's moves (0.17: it responds to the enemy AI sending a
    // force on a mission even if the player hasn't seen it yet, but not every enemy action triggers a mission,
    // otherwise it gives no surprise). Looked at every WatchMinutes, the enemy's moves are:
    // - a force of his sent at one of our groups (the enemy AI's InterceptTask): intercept it; at one of our convoys:
    //   cover the convoy (urgent); ((rework P7, package C) never for a side the game master runs: Moves);
    // - a landing of his (InvasionTask) coming at one of our bases: defend it (urgent);
    // - a convoy of his at sea within BlockadeReachNm of our naval bases: raid it;
    // - a submarine of his at sea within SubmarineWatchNm of our naval bases: hunt it ((rework P7, package C) not one the game master sent
    //   against us: Rhythm.SentAgainstHim);
    // - an enemy group our own sensors hold within ThreatNm of one of our bases (once a day): intercept it.
    // Each move is weighed once (CampaignState.IntelWeighed, by key). Whether the Admiralty learns of it is a roll, seeded
    // by the move (the same move always gives the same answer), against each source that could have found it out, best
    // first (Learn): our own sensors (a fresh contact), an agent (a group that sailed within AgentHours), a satellite pass
    // (surface ships), SOSUS (submarines anywhere near our waters, surface groups nearer), signals intelligence
    // (anything); bigger forces are likelier found. The report is what the source could tell: its area (the true position
    // off by up to the source's error, in a circle half as wide again), a count from exact (an agent) to none (signals),
    // and one time in WrongShare (never our own sensors) it is wrong: the count off, and the force outside the area given.
    // Moves weighed while the Admiralty has no room (MaxIntelOrders open, or less than IntelEveryHours since the last)
    // are let go, and come as surprises. Urgent moves (a landing, a convoy threatened) don't wait for the interval nor
    // count against the cap; one urgent order stands at a time, and the next waits, unweighed, while it lasts.
    internal sealed partial class Admiralty
    {
        public const double FirstIntelHours = 6, IntelEveryHours = 12, WeighedMemoryDays = 7, WatchMinutes = 10;
        public const int MaxIntelOrders = 2, MinSortieShips = 3;
        // The area drawn round a convoy to cover (it moves with it on the map).
        public const double DefendedConvoyNm = 60;
        // The opening landing learnt OpeningWarningHours into the war (0.19.1: the Sasebo order delayed by 4 h; 0.22:
        // the landing arrives 12 h in, the Admiralty's warning at 1 h: it sails at once, campaign.json), not before.
        public const double OpeningWarningHours = 1;
        public const double AgentHours = 12, SubmarineWatchNm = 800, SosusNm = 1200, SosusSurfaceNm = 600, WrongShare = 0.15;
        // (0.24.2) Draws for a report's area off land before it is moved to the nearest sea.
        public const int SeaTries = 12;

        // For tests: every chance times this; the share of reports wrong.
        internal double IntelChanceScale { get; set; } = 1;
        internal double IntelWrongShare { get; set; } = WrongShare;

        // An enemy move worth an order, if the Admiralty learns of it.
        private sealed class Move
        {
            public string Key;
            public OrderKind Kind;
            public TaskForce Enemy;
            // Ours it is sent at (a group or convoy), or the base a landing is coming at or a seen force is near.
            public TaskForce Ours;
            public BaseDefinition Base;
            // Learnt for sure, from the first source (an opening landing, tracked since peacetime: InvasionTask.Opening).
            public bool Certain;
            // ((Rework P7, A4) A game master's keyed landing: the intelligence report it follows (Warned: no chance roll, the order's report and
            // threat are that report's, the counter-landing path kept, unlike Certain), or his own fresh contact on it (SensorsOnly: only our
            // sensors may learn of it).)
            public IntelReport Warned;
            public bool SensorsOnly;
            public bool Urgent => Kind == OrderKind.DefendBase || Kind == OrderKind.CoverConvoy;
        }

        // What the Admiralty learnt of a move, and from where.
        private sealed class Report
        {
            public string Source, Text;
            public GeoPoint Centre;
            public double RadiusNm;
            public double? CourseDeg;
            // Ships the source counted (0: it couldn't tell).
            public int Count;
        }

        private static bool Urgent(AdmiraltyOrder order) => order.Kind == OrderKind.DefendBase || order.Kind == OrderKind.CoverConvoy;

        // (Atlantic 1972) Urgent orders standing at once at most: two landings on two bases each get theirs.
        public const int MaxUrgentOrders = 2;

        private void Watch(string sideId)
        {
            foreach (string old in _state.IntelWeighed.Where(w => (_state.Now - w.Value).TotalDays > WeighedMemoryDays).Select(w => w.Key).ToList())
                _state.IntelWeighed.Remove(old);
            SideView view = _view(sideId);
            foreach (Move move in Moves(view).OrderByDescending(m => m.Urgent).ToList())
            {
                if (_state.IntelWeighed.ContainsKey(move.Key))
                    continue;
                List<AdmiraltyOrder> standing = Standing.Where(o => o.SideId == sideId).ToList();
                // (0.25: the war plan's orders take no room.)
                // (Atlantic 1972: its two opening landings, for Reykjavík and Souda Bay, got one order, the second waiting up
                // to DefendDays for the first to close while Crete fell) An urgent move has room while no urgent order stands, or, a
                // landing on a base none of them defends, while fewer than MaxUrgentOrders do.
                // ((Rework G3) Not while a counter stands against another landing on the same base.)
                bool countered = move.Kind == OrderKind.DefendBase && OurOperations.Any(o => o.Template == OperationTemplate.CounterLanding && Open(o.Status)
                                                                                            && PhasesOf(o).Any(p => p.BaseId == move.Base?.id));
                // ((Rework G4) In Career his post's room as well, the urgent counted: CareerRoom.)
                bool room = countered ? false
                    : move.Urgent
                    ? (!standing.Any(Urgent)
                       || move.Kind == OrderKind.DefendBase && move.Base != null && standing.Count(Urgent) < MaxUrgentOrders
                          && !standing.Any(o => o.Kind == OrderKind.DefendBase && o.BaseId == move.Base.id)) && CareerRoom(standing)
                    : standing.Count(o => !Urgent(o) && o.WarPlan == 0) < MaxIntelOrders && CareerRoom(standing) && _state.Now >= _state.NextAdmiraltyOrder;
                // An urgent move with no room waits, unweighed; the rest are weighed now, and let go without room.
                if (!room && move.Urgent)
                    continue;
                _state.IntelWeighed[move.Key] = _state.Now;
                // ((Rework G3) A landing goes by its own group alone: a counter declined, or a phase of a withdrawn offer on that base,
                // says nothing of the next landing there.)
                if (!room || Ordered(move.Enemy.Id, null) || move.Ours != null && Ordered(move.Ours.Id, null)
                    || RecentlyRefused(move.Kind, move.Ours?.Id ?? move.Enemy.Id, move.Kind == OrderKind.DefendBase ? null : move.Base?.id))
                    continue;
                Report report = move.Warned != null ? FromWarning(move.Warned) : Learn(move, view);
                if (report == null)
                    continue;
                AdmiraltyOrder order = OrderFor(move, report);
                if (order == null)
                    continue;
                order.IntelSource = report.Source;
                order.IntelReport = report.Text;
                order.Area = report.Centre;
                order.AreaNm = report.RadiusNm;
                order.CourseDeg = report.CourseDeg;
                // A defence: its area is what it defends (the convoy, followed on the map; the base); the report, the threat.
                if (move.Kind == OrderKind.CoverConvoy || move.Kind == OrderKind.DefendBase)
                {
                    order.ThreatArea = report.Centre;
                    order.ThreatNm = report.RadiusNm;
                    order.Area = move.Kind == OrderKind.CoverConvoy ? move.Ours.Position : _state.Position(move.Base);
                    order.AreaNm = move.Kind == OrderKind.CoverConvoy ? DefendedConvoyNm : BlockadeNm;
                    // (The threat's arrow points at what it is believed to be after, as the order says, when the report gives a
                    // course at all: 0.21.1, the arrow pointed the wrong way in the Sasebo order: a landing force
                    // waiting off Chinhae for its hour drifted north on its holding course.)
                    if (order.CourseDeg.HasValue)
                        order.CourseDeg = GeoPoint.BearingDeg(report.Centre, order.Area);
                }
                // ((Rework G4) In Career only what his command can carry out in time: Fits.)
                order.SideId = sideId;
                if (!Fits(order))
                {
                    // (An urgent move his command can't reach yet is looked at again next watch, not let go for days: he may move
                    // into reach, or take a higher post. (Its learning roll is seeded by the move: the same answer.))
                    if (move.Urgent)
                        _state.IntelWeighed.Remove(move.Key);
                    continue;
                }
                // ((Rework G3) A landing that has sailed: the counter-landing operation; the war's opening landings keep their order.)
                // ((Rework G4) In Career from a sector up, for a base of his command (TakesCounters); below, the order on its own.)
                if (move.Kind == OrderKind.DefendBase && !move.Certain && (!InCareer || TakesCounters(CareerPost) && Career.CommandsBase(_state, move.Base.id)))
                    OfferCounter(order, move.Enemy, sideId);
                else
                    OfferOrder(order, sideId);
                if (!move.Urgent)
                    _state.NextAdmiraltyOrder = _state.Now.AddHours(IntelEveryHours);
            }
        }

        private IEnumerable<Move> Moves(SideView view)
        {
            string side = view.SideId;
            TaskForce Group(int id) => _state.TaskForces.FirstOrDefault(t => t.Id == id && t.Ships.Count > 0);
            foreach (SideAiState ai in _state.AiSides.Values.Where(a => a.SideId != side))
            {
                // ((Rework P7, package C) No "Intercept the force sent against" nor "Cover <convoy>" for a chase of a
                // side the game master runs: nothing tells him an enemy force was sent after his group. The old AI's (the tutorial's hold,
                // before the takeover, the allied AI) keep theirs.)
                bool gameMaster = Rhythm.RunsFor(_state, ai.SideId);
                foreach (AiTask task in ai.Tasks.ToList())
                {
                    TaskForce enemy = Group(task.MoverId);
                    if (enemy == null || !enemy.AtSea && !(task is InvasionTask))
                        continue;
                    if (task is InterceptTask intercept && !gameMaster && Group(intercept.TargetId) is TaskForce target && target.SideId == side
                        && (target.Convoy == null || target.Convoy.Phase == ConvoyPhase.Outbound))
                        yield return new Move { Key = $"task:{task.Id}", Kind = target.Convoy != null ? OrderKind.CoverConvoy : OrderKind.Intercept, Enemy = enemy, Ours = target };
                    else if (task is InvasionTask keyed && EnemyLandings.RecordOf(ai, keyed.EnemyLandingKey) != null)
                    {
                        // ((Rework P7, A4) A game master's landing: only after its warning, its imminent report, or his own contact: KeyedMoves.)
                        if (!keyed.Landed && !keyed.Homeward)
                            foreach (Move move in KeyedMoves(view, keyed, enemy))
                                yield return move;
                    }
                    else if (task is InvasionTask invasion && !invasion.Landed && !invasion.Homeward
                             && _state.Base(invasion.BaseId) is BaseDefinition b && _state.OwnerOf(b.id) == side
                             && !(invasion.Opening && (_state.Now - _state.Definition.start).TotalHours < OpeningWarningHours))
                        yield return new Move { Key = $"task:{task.Id}", Kind = OrderKind.DefendBase, Enemy = enemy, Base = b, Certain = invasion.Opening };
                }
            }
            List<GeoPoint> navalBases = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            double NearestNm(GeoPoint p) => navalBases.Select(n => GeoPoint.DistanceNm(n, p)).DefaultIfEmpty(double.MaxValue).Min();
            foreach (TaskForce enemy in _state.TaskForces.Where(t => t.SideId != side && t.AtSea && t.Ships.Count > 0))
            {
                bool submarines = enemy.Ships.All(s => _catalog.IsSubmarine(s.UnitIni));
                double nm = NearestNm(enemy.Position);
                if (enemy.Convoy != null)
                {
                    if (nm <= BlockadeReachNm)
                        yield return new Move { Key = $"convoy:{enemy.Id}", Kind = OrderKind.Interdict, Enemy = enemy };
                }
                else if (submarines)
                {
                    // ((Rework P7, package C) No "Hunt the submarine" for a boat the game master sent against him: an ambush's, a timed attack's
                    // arm, the surprise submarine, a lane offensive's, any chase: Rhythm.SentAgainstHim.)
                    if (nm <= SubmarineWatchNm && !(_state.AiSides.TryGetValue(enemy.SideId, out SideAiState owner) && Rhythm.SentAgainstHim(_state, owner, enemy.Id)))
                        yield return new Move { Key = $"sub:{enemy.Id}:{enemy.SailedAt:yyyyMMddHHmm}", Kind = OrderKind.HuntSubmarine, Enemy = enemy };
                }
            }
            foreach (KnownEnemy known in view.Enemies.Where(e => e.Kind == ContactKind.Surface))
            {
                if (!(_state.Mover(known.MoverId) is TaskForce enemy) || enemy.Convoy != null || enemy.Ships.Count == 0)
                    continue;
                BaseDefinition near = view.Bases.OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), known.Position)).FirstOrDefault();
                if (near != null && GeoPoint.DistanceNm(_state.Position(near), known.Position) <= ThreatNm)
                    yield return new Move { Key = $"seen:{enemy.Id}:{_state.Now:yyyyMMdd}", Kind = OrderKind.Intercept, Enemy = enemy, Base = near };
            }
        }

        // ((Rework P7, package A, A4: the Admiralty's order follows the report, a wrong port included, and
        // never comes before the warning or his own contact) The Defend move of a game master's keyed landing (a feint's and a small landing's
        // alike), only:
        // - with its "landing imminent" report (task:{id}:imminent): the right port;
        // - else with its "landing warning" (task:{id}): the port that report names, a wrong one included; a beach named, his port nearest it;
        // - and on his own fresh contact on the force (task:{id}:seen): its true port (a beach's, his port nearest it), our sensors alone.
        // The reports are found by IntelReport.LandingKey among his side's; an unwarned landing has none until it is ImminentHours out.
        private IEnumerable<Move> KeyedMoves(SideView view, InvasionTask invasion, TaskForce enemy)
        {
            string side = view.SideId;
            IntelReport imminent = null, ready = null;
            // ((P7 fix) Newest first (Keep appends; SideReports.ReportsKept caps the list), stopping once both are found.)
            if (_state.IntelReports != null)
            {
                List<IntelReport> reports = _state.IntelReports.Of(side).Reports;
                for (int i = reports.Count - 1; i >= 0 && (imminent == null || ready == null); i--)
                {
                    IntelReport r = reports[i];
                    if (r.LandingKey == invasion.EnemyLandingKey && r.Warning == WarningKind.Landing)
                    {
                        if (r.LandingStage >= 3)
                            imminent ??= r;
                        else
                            ready ??= r;
                    }
                }
            }
            BaseDefinition PortOf(IntelReport r) =>
                _state.Base(r.BaseId) is BaseDefinition named && _state.OwnerOf(named.id) == side ? named
                : r.Area is GeoPoint at ? IntelWarnings.NearestPortOfHis(_state, at) : null;
            if ((imminent ?? ready) is IntelReport told && PortOf(told) is BaseDefinition warned && _state.OwnerOf(warned.id) == side)
                yield return new Move { Key = imminent != null ? $"task:{invasion.Id}:imminent" : $"task:{invasion.Id}", Kind = OrderKind.DefendBase, Enemy = enemy, Base = warned, Warned = told };
            bool fog = _state.Definition.fogOfWar;
            bool seen = fog ? _state.IntelOf(side).Contacts.TryGetValue(enemy.Id, out Contact c) && (_state.Now - c.LastSeen).TotalHours <= 1 / Contact.MapFactor(c.Kind)
                : view.Enemies.Any(e => e.MoverId == enemy.Id);
            GeoPoint? goal = invasion.Goal(_state);
            BaseDefinition truth = _state.Base(invasion.BaseId) is BaseDefinition port && _state.OwnerOf(port.id) == side ? port
                : goal is GeoPoint g && invasion.BaseId == null ? IntelWarnings.NearestPortOfHis(_state, g) : null;
            // ((P7 fix, A6: ordinary reports may see a landing force as ships, never as a landing) Only once the force is
            // at sea: ships seen lying in the enemy's port never tell the Admiralty where a hidden landing will go.)
            if (seen && enemy.AtSea && truth != null && _state.OwnerOf(truth.id) == side)
                yield return new Move { Key = $"task:{invasion.Id}:seen", Kind = OrderKind.DefendBase, Enemy = enemy, Base = truth, SensorsOnly = true };
        }

        // ((A4) The Admiralty's report of a warned move: the intelligence report itself, its circle the threat.)
        private static Report FromWarning(IntelReport warned) => new Report
        {
            Source = $"intelligence report {warned.Grade}",
            Text = warned.Text,
            Centre = warned.Area ?? default,
            RadiusNm = warned.AreaNm,
            CourseDeg = null,
            Count = 0,
        };

        // How far ahead a reported course looks (Heading), and the least distance it looks ((rework A) 6 h kept,
        // at the group's REAL speed: Heading divides by its map factor, so the look-ahead stays ~150 nm for a 25 kn group, the
        // current leg, not the far end of its route).
        public const double HeadingHours = 6, HeadingMinNm = 30;

        // Where `mover` will be `hours` along its route at its speed (HeadingMinNm at least), or its route's end before that;
        // null with no route. (Rework A) A group's map speed, 6x its own (Movement.MapFactor); a flight's real one.
        public static GeoPoint? AheadOf(Mover mover, double hours)
        {
            if (mover.Route.Count == 0)
                return null;
            double left = Math.Max(HeadingMinNm, mover.SpeedKnots * Movement.MapFactor(mover) * hours);
            GeoPoint at = mover.Position;
            foreach (RoutePoint point in mover.Route)
            {
                double leg = GeoPoint.DistanceNm(at, point.Point);
                if (leg >= left)
                    return GeoPoint.Offset(at, GeoPoint.BearingDeg(at, point.Point), left);
                left -= leg;
                at = point.Point;
            }
            return at;
        }

        // Whether (and how) the Admiralty learns of a move: each source that could have found it out is rolled, best first.
        private Report Learn(Move move, SideView view)
        {
            var rng = new Random(Seed(move.Key));
            TaskForce enemy = move.Enemy;
            bool submarines = enemy.Ships.All(s => _catalog.IsSubmarine(s.UnitIni));
            double size = Math.Max(0.6, Math.Min(1.4, 0.6 + enemy.Ships.Count / 6.0));
            double nearestNaval = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => GeoPoint.DistanceNm(_state.Position(b), enemy.Position)).DefaultIfEmpty(double.MaxValue).Min();
            bool fog = _state.Definition.fogOfWar;
            // ((Rework A) A contact of ours seen within the hour, an aircraft's; a ship's or a submarine's within a sixth of it, 10 min, as it
            // sails 6x on the map (Contact.MapFactor): one an hour old may be 150 nm off.)
            Contact contact = fog && _state.IntelOf(view.SideId).Contacts.TryGetValue(enemy.Id, out Contact c) && (_state.Now - c.LastSeen).TotalHours <= 1 / Contact.MapFactor(c.Kind) ? c : null;
            bool seen = !fog ? view.Enemies.Any(e => e.MoverId == enemy.Id) : contact != null;
            var sources = new List<(string Name, double Chance, double ErrorNm)>();
            if (seen)
                sources.Add(("our sensors", 0.7, 5));
            if (enemy.SailedAt != default && (_state.Now - enemy.SailedAt).TotalHours <= AgentHours)
                sources.Add(("agent", 0.3 * size, 40));
            if (!submarines)
                sources.Add(("satellite", 0.3 * size, 20));
            if (submarines ? nearestNaval <= SosusNm : nearestNaval <= SosusSurfaceNm)
                sources.Add(("SOSUS", submarines ? 0.45 : 0.15, 60));
            sources.Add(("signals", 0.2 * size, 100));
            // Where it is heading: the bearing to where it will be HeadingHours along its route (0.21: the arrow seemed wrong in
            // the Admiralty order: the first turn of a group leaving port pointed out of the bay, not where it was going; a
            // report doesn't give away a far destination).
            double? Heading() => AheadOf(enemy, HeadingHours / Movement.MapFactor(enemy)) is GeoPoint ahead ? GeoPoint.BearingDeg(enemy.Position, ahead) : (double?)null;
            foreach (var (name, chance, error) in sources)
            {
                // ((Rework P7, A4) A keyed landing before its warning: his own sensors alone.)
                if (move.SensorsOnly && name != "our sensors")
                    continue;
                if (!move.Certain && rng.NextDouble() >= chance * IntelChanceScale)
                    continue;
                bool ours = name == "our sensors";
                bool wrong = !ours && !move.Certain && rng.NextDouble() < IntelWrongShare;
                double radius = ours ? 20 : error * 1.5 + 15;
                // Right: the force within the area, off its centre by up to the source's error. Wrong: outside it.
                GeoPoint Off(Random r) => GeoPoint.Offset(enemy.Position, r.NextDouble() * 360, wrong ? radius * (1.3 + r.NextDouble()) : r.NextDouble() * error);
                GeoPoint centre = ours && contact != null ? contact.Position : Off(rng);
                // (0.24.2: missions were given in the middle of land, a hunt for a submarine off Vladivostok centred 300 nm inland)
                // Never centred ashore: drawn again (its own draws, the rest of the report as it was) until at sea, else the nearest sea.
                if (_nav != null && !_nav.IsNavigable(centre))
                {
                    var sea = new Random(Seed(move.Key + ":sea"));
                    for (int tries = 0; tries < SeaTries && !_nav.IsNavigable(centre); tries++)
                        centre = Off(sea);
                    centre = _nav.AtSea(centre);
                }
                int count = ours ? contact?.Count ?? enemy.Ships.Count
                    : name == "agent" ? enemy.Ships.Count
                    : name == "satellite" ? Math.Max(1, enemy.Ships.Count + rng.Next(-1, 2))
                    : 0;
                if (wrong && count > 0)
                    count = Math.Max(1, count + (rng.Next(2) == 0 ? -1 : 1) * (2 + rng.Next(2)));
                double? course = ours ? contact?.CourseDeg ?? Heading()
                    : name == "agent" || name == "satellite" ? Heading() + (rng.NextDouble() - 0.5) * 40
                    : null;
                return new Report
                {
                    Source = name,
                    Centre = centre,
                    RadiusNm = radius,
                    CourseDeg = course,
                    Count = count,
                    Text = ReportText(name, enemy, submarines, centre, count, wrong),
                };
            }
            return null;
        }

        // What the source says: where (by the nearest base), and what it could tell of the force, as it counted it.
        private string ReportText(string source, TaskForce enemy, bool submarines, GeoPoint centre, int count, bool wrong)
        {
            string where = _battles.Where(centre);
            string biggest = _catalog.DisplayName(enemy.Ships.OrderByDescending(s => Scoring.ShipValue(_catalog.Ship(s.UnitIni))).First().UnitIni);
            string Ships(string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
            // ((The Texts window) Its sentences the campaign's own or the mod's, Intel/IntelTexts.)
            string Say(string key, params (string Name, string Value)[] values) => Intel.IntelTexts.Say(_state.Definition, Intel.IntelTexts.Prefix + key, values);
            switch (source)
            {
                case "our sensors":
                    return submarines ? Say("admiraltySensorsSubmarine", ("where", where)) : Say("admiraltySensorsSurface", ("ships", Ships("ship")), ("where", where));
                case "agent":
                    return Say("admiraltyAgent", ("ships", Ships(submarines ? "submarine" : "warship")), ("among", wrong ? "" : $", among them a {biggest}"),
                        ("hours", $"{AgentHours:0}"), ("where", where));
                case "satellite":
                    return Say("admiraltySatellite", ("time", $"{_state.Now:HHmm}"), ("ships", Ships("surface ship")), ("where", where));
                case "SOSUS":
                    return Say(submarines ? "admiraltySosusSubmarine" : "admiraltySosusSurface", ("where", where));
                default:
                    return Say("admiraltySignals", ("where", where));
            }
        }

        // A stable seed for a move's key (not string.GetHashCode, which differs from run to run).
        private int Seed(string key)
        {
            unchecked
            {
                int hash = (int)2166136261;
                foreach (char ch in key + _state.Definition.Seed)
                    hash = (hash ^ ch) * 16777619;
                return hash;
            }
        }

        // The order for a move, as the report tells it (ships to sink as the report counted them, two at most).
        private AdmiraltyOrder OrderFor(Move move, Report report)
        {
            TaskForce enemy = move.Enemy;
            int told = report.Count;
            switch (move.Kind)
            {
                case OrderKind.Intercept:
                {
                    // Sent at one of our groups (the enemy AI's own orders), or only seen near one of our bases.
                    bool sent = move.Ours != null;
                    string at = sent ? move.Ours.Name : move.Base?.name ?? "our bases";
                    int required = told > 0 ? Math.Min(2, told) : 2;
                    return new AdmiraltyOrder
                    {
                        Kind = OrderKind.Intercept,
                        Title = sent ? $"Intercept the force sent against {at}" : $"Intercept the enemy force near {at}",
                        Briefing = $"{report.Text} {(sent ? $"It is believed sent against {at}." : $"It is within {ThreatNm:0} nm of {at}.")} "
                                   + $"Find it and sink at least {required} of its ships within {InterceptDays:0} days.",
                        DurationHours = InterceptDays * 24,
                        TargetId = enemy.Id,
                        TargetShips = told,
                        Required = required,
                        RewardPoints = 60,
                        RewardRenown = 45,
                        PenaltyRenown = 20,
                    };
                }
                case OrderKind.CoverConvoy:
                {
                    TaskForce convoy = move.Ours;
                    int merchants = convoy.Convoy.Merchants(convoy).Count();
                    if (merchants == 0)
                        return null;
                    int required = (int)Math.Ceiling(merchants * 2 / 3.0);
                    string to = _state.Base(convoy.Convoy.ToBaseId)?.name;
                    string name = convoy.Name.Split(':')[0];
                    return new AdmiraltyOrder
                    {
                        Kind = OrderKind.CoverConvoy,
                        Title = $"Cover {name} to {to}",
                        Briefing = $"{report.Text} It is believed sent against {name}. See the convoy into {to} with at least {required} of its "
                                   + $"{merchants} merchants: send a task force along its route.",
                        DurationHours = HoursToGo(convoy) + CoverSlackHours,
                        TargetId = convoy.Id,
                        TargetShips = merchants,
                        Required = required,
                        RewardPoints = 40,
                        RewardRenown = 30,
                        PenaltyRenown = 15,
                    };
                }
                case OrderKind.DefendBase:
                    return new AdmiraltyOrder
                    {
                        Kind = OrderKind.DefendBase,
                        Title = $"Defend {move.Base.name}",
                        Briefing = $"{report.Text} An assault on {move.Base.name} is expected. Stop it within {DefendDays:0} days: sink the assault ships or turn them back. "
                                   + $"If {move.Base.name} falls, the order fails.",
                        DurationHours = DefendDays * 24,
                        TargetId = enemy.Id,
                        TargetShips = told,
                        BaseId = move.Base.id,
                        Required = 1,
                        RewardPoints = 80,
                        RewardRenown = 60,
                        PenaltyRenown = 30,
                    };
                case OrderKind.Interdict:
                {
                    int merchants = enemy.Convoy.Merchants(enemy).Count();
                    if (merchants == 0)
                        return null;
                    int required = Math.Min(2, told > 0 ? told : 2);
                    string to = _state.Base(enemy.Convoy.ToBaseId)?.name;
                    return new AdmiraltyOrder
                    {
                        Kind = OrderKind.Interdict,
                        Title = $"Raid the convoy bound for {to}",
                        Briefing = $"{report.Text} An enemy convoy is on its way to {to}. Sink {required} of its merchants before it gets in.",
                        DurationHours = Math.Min(InterdictDays * 24, HoursToGo(enemy) + CoverSlackHours),
                        TargetId = enemy.Id,
                        TargetShips = told,
                        BaseId = enemy.Convoy.ToBaseId,
                        Required = required,
                        RewardPoints = 50,
                        RewardRenown = 40,
                        PenaltyRenown = 15,
                    };
                }
                case OrderKind.HuntSubmarine:
                {
                    bool several = told > 1;
                    return new AdmiraltyOrder
                    {
                        Kind = OrderKind.HuntSubmarine,
                        Title = $"Hunt the submarine{(several ? "s" : "")} {_battles.Where(report.Centre)}",
                        Briefing = $"{report.Text} Hunt {(several ? "them" : "it")} down and sink a boat within {HuntDays:0} days: send ASW ships and patrol aircraft.",
                        DurationHours = HuntDays * 24,
                        TargetId = enemy.Id,
                        TargetShips = told,
                        Required = 1,
                        RewardPoints = 45,
                        RewardRenown = 35,
                        PenaltyRenown = 15,
                    };
                }
                default:
                    return null;
            }
        }
    }
}
