using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((0.26, 10d F: a defeated unit retreats on the map, a bit like a Total War campaign map; land units don't move, and a
    // pathfinding keeps ships from retreating over land; the retreat is instant, gamified rather than realistic, shown as a fast
    // move, not a teleport; convoys are left out, reworked in the campaign overhaul) After any battle, played or auto-resolved, AI and player alike:
    // - who: every task force at sea of the side that lost (BattleReport.Outcome: the other side's Victory), and any task force of either
    //   side that broke off in it (BrokeOffGroups: the exchange's log, a played battle's landings the battle AI turned back). A draw pushes
    //   nobody back by itself (the quiet below keeps them apart). Not convoys, not groups in port, not land units; aircraft fly home as
    //   they did (their own rules);
    // - how far (Beaten): a minor defeat or a break-off MinorRetreatNm, a clear defeat (the winner destroyed ClearDefeatRatio times what
    //   it lost, or lost nothing) ClearRetreatNm, a rout (heavy losses: WeaponExchange.HeavyLossShare of the value of the side's ships in
    //   the battle sunk, or of the group's own) all the way into the nearest friendly port; each at least out of contact range of the
    //   enemy groups it fought (+ 30 nm at 6x: rework A), so the same pair doesn't meet again at once (the video's loop: the winner's
    //   course still set at the enemy), never more than 300 nm at once (a rout's port further: the rest sailed); (now capped,
    //   see below);
    // - which way (RetreatWay): along the sea route to the nearest friendly port (NavGrid A*, round land) that never leads towards the
    //   enemy (Away: no point of it nearer him than where it fought), else straight away from the enemy (turning up to 90° for sea room),
    //   by sea; never on land; none: it stays ("no way out"); only a rout enters the port, any other stops short of it at sea;
    // - instant: put there at once (the way it went kept for the map's slide, CampaignState.Slides: ours, the enemy's only without the
    //   fog), free at once: its route cleared, the player's course or port to take up again once the enemy is no longer in the way
    //   (Withdrawals, Resume), a mission carrying on; routed, into port (its mission over); an AI group's station, patrol or box not
    //   sailed back to for SideAiState.RetreatRespiteHours (CampaignAI), nor the enemies it fought chased (GaveUpChase);
    // - a beaten landing (one that retreats) is called off, its troops aboard: the player's Invade mission ended, an AI landing turned back
    //   (InvasionTask.TurnedBackInBattle: it regroups at a port of its front); an AI group chasing an enemy it fought (InterceptTask) gives
    //   the chase up (InterceptTask.ChaseRespiteHours);
    // - the groups that fought keep a quiet between them for WithdrawHours (Over: either closing in or heading for the other ends it), after a
    //   retreat or any auto-resolved battle (as before); a played battle nobody retreated from keeps its hour (AfterBattleHours) alone.
    // Before (0.23.1 to auto-resolve step 7, BreakOff): only an auto-resolved battle's task forces sailed away as an avoided contact's
    // (Withdraw), the side that lost more value, both on a draw, or those that broke off; a landing's own battles kept their rules. That
    // path is gone (step 7 replaced it).
    // ((the instant retreat disabled, as it caused too many issues; then, on the two loops that came back:
    // the loser sails away instead, and the firm quiet) The jump was switched off for a day (InstantRetreat):
    // the same groups chosen and the same way planned (PlanRetreat), each ORDERED to sail it at its own speed (SailAway). The quiet between
    // those who fought became firm (Disengagement.Firm, Battles.Over): no contact between them at all for its hours (6 after an auto-resolved
    // battle or a retreat, the hour after a played battle nobody retreated from) unless the player orders a group of his at one of them. A
    // beaten AI group, and one of the player's commanders' (CommandTree.Memory), stands down (StandDown).
    // ((Later: the old retreat back in, limited severely, as some had retreated 300 nm; 30 nm
    // at most; a rout capped like the rest) THE JUMP IS BACK ON, SHORT: a minor defeat or a break-off MinorRetreatNm 20, a clear defeat
    // ClearRetreatNm 30, never more than RetreatMostNm 30; no longer stepped on until out of contact range (the firm quiet keeps the pair
    // apart now). A rout jumps the clear defeat's 30 nm along its way to the nearest friendly port, never into it, and is then ordered to sail
    // into that port at its own speed (SailAway). No way out: it stays. Everything else as the jump had it (slide, lines, landings called off,
    // the respite, chases given up, the allied stand-down). With the switch off, the day's fallback stands: every one sails away (SailAway).
    internal sealed partial class Battles
    {
        // (The instant retreat's jump on or off, in this one place: on again, capped (30 nm at most). Off, the loser
        // sails away instead (SailAway), the fallback of the day it was off; its tests turn it off for themselves.)
        public static bool InstantRetreat = true;

        // ((30 nm at most) A minor defeat or a break-off 20 nm, a clear defeat (and a rout, before it sails on) 30 nm;
        // never more than RetreatMostNm at once. Were 40 and 80, each stepped on until out of contact range + 15 nm, up to 300 nm.)
        public const double MinorRetreatNm = 20, ClearRetreatNm = 30, ClearDefeatRatio = 2;
        // A way no nearer the enemy than where it starts less RetreatClearNm (Away), looked at every RetreatStepNm of its first RetreatLookNm
        // (as far as the way was judged when the jump went up to 300 nm: the way chosen as before, only the jump along it shorter); of the
        // RetreatPortChoices nearest ports, the shortest way.
        public const double RetreatClearNm = 5, RetreatMostNm = 30, RetreatStepNm = 5, RetreatLookNm = 300;
        // (Gone: RetreatPastNm (rework A, 15 nm at 3x), the margin past contact range a retreat was stepped on to, with OutOfContact
        // and ContactNmAt. Out of contact took 55 to 135 nm and up to 300; the firm quiet (Disengagement.Firm) keeps the groups that fought apart
        // instead, whatever their distance.)
        public const int RetreatPortChoices = 4;
        private const string EnemyLandingOn = "the enemy landing on ", CalledOff = " is called off";

        public enum Beaten { None, BrokeOff, Minor, Clear, Rout }

        // ((1.0.5, C2) The enemy groups that fell back, broke off or were routed in the last battle's retreat (emptied as each begins, and by
        // CommandBattles.Settle before it applies a battle), by id, for the commanders' successes (AlliedSuccesses). Not saved.)
        internal readonly List<int> EnemiesDrivenOff = new List<int>();

        // A retreat put on the map: where it went from and to, how beaten, the port a rout sails on for (null for any other).
        // (A rout no longer jumps into port (InPort gone): it is put up to RetreatMostNm on its way and sails in, SailAway.)
        internal sealed class RetreatDone
        {
            public TaskForce Group;
            public Beaten How;
            public GeoPoint From, To;
            public double Nm;
            public string PortId;
            // (The way planned (from where it fought to To: the jump's slide, or the course it sails, SailAway; a single point for a
            // rout already off its port, which only sails in), the port its way leads towards (any retreat's, null when straight away from the
            // enemy), the enemy's centre it goes away from.)
            public List<GeoPoint> Way;
            public string TowardsId;
            public GeoPoint Centre;
        }

        private void Retreat(Engagement engagement, BattleReport report, List<Mover> ourFought, List<Mover> theirFought, BattlePlan plan, ExchangeLog log,
                             ICollection<string> destroyed, IReadOnlyDictionary<int, string> turnedBack, bool autoResolved)
        {
            EnemiesDrivenOff.Clear();
            if (report?.Player == null || report.Enemy == null)
                return;
            destroyed = destroyed ?? new HashSet<string>();
            string player = engagement.PlayerSideId;
            // ((Audit M16) Not a linked carrier group out of an auto-resolved exchange, far off (RemoteLinked): it neither retreats nor keeps a
            // quiet for a fight it wasn't in.)
            HashSet<int> remote = autoResolved ? RemoteLinked(plan) : null;
            List<TaskForce> Afloat(List<Mover> fought) => fought.OfType<TaskForce>().Where(t => _state.TaskForces.Contains(t) && t.AtSea && t.Ships.Count > 0
                                                                                                && !(remote?.Contains(t.Id) ?? false)).ToList();
            List<TaskForce> ours = Afloat(ourFought), theirs = Afloat(theirFought);
            HashSet<int> broke = BrokeOffGroups(plan, log, destroyed, turnedBack);
            string loser = report.Player.Victory ? engagement.EnemySideId : report.Enemy.Victory ? player : null;
            SideResult winner = loser == null ? null : loser == player ? report.Enemy : report.Player;
            // (("Victory by warships": Scoring.Wins) Clear by the fighting units' value; by all the value where that was even.)
            bool combat = winner != null && Math.Abs(winner.CombatDestroyed - winner.CombatLost) > 1e-9;
            Beaten sideBeaten = loser == null ? Beaten.None
                : HeavyLoss(plan, destroyed, u => u.SideId == loser) ? Beaten.Rout
                : combat ? winner.CombatDestroyed >= ClearDefeatRatio * winner.CombatLost - 1e-9 ? Beaten.Clear : Beaten.Minor
                : winner.ValueDestroyed >= ClearDefeatRatio * winner.ValueLost - 1e-9 ? Beaten.Clear : Beaten.Minor;
            var done = new List<RetreatDone>();
            var stuck = new List<TaskForce>();
            // ((Rework P6, B3: "Rhythm.AfterBattle does not turn a force home after a battle ashore it did not lose ashore") A game master's keyed
            // landing in its battle ashore neither retreats nor is turned home by the battle's verdict at sea: the fight ashore decides it
            // (Invasions.AshoreFought: taken, stalled and in again, or thrown back and beaten).)
            int ashoreLanding = AshoreLandingId(engagement);
            foreach (TaskForce group in ours.Concat(theirs).Where(t => t.Convoy == null && t.Id != ashoreLanding).ToList())
            {
                Beaten how = group.SideId == loser ? sideBeaten : broke.Contains(group.Id) ? Beaten.BrokeOff : Beaten.None;
                if (how == Beaten.None)
                    continue;
                List<TaskForce> enemies = group.SideId == player ? theirs : ours;
                if (how != Beaten.Rout && HeavyLoss(plan, destroyed, u => u.TaskForce == group))
                    how = Beaten.Rout;
                List<GeoPoint> around = enemies.Where(e => _state.TaskForces.Contains(e)).Select(e => e.Position)
                    .Concat((group.SideId == player ? theirFought : ourFought).OfType<Flight>().Where(f => _state.Flights.Contains(f)).Select(f => f.Position))
                    .Concat(plan.Units.Where(u => u.SideId != group.SideId && u.Kind == BattleUnitKind.Land && !u.FromField && !destroyed.Contains(u.Tag)).Select(u => u.Position))
                    .ToList();
                GeoPoint centre = around.Count > 0 ? new GeoPoint(around.Average(p => p.Lat), around.Average(p => p.Lon)) : engagement.Point;
                // ((the loser sails away instead) With the jump off, the same way planned but not put on the map: an order to
                // sail it, given below (SailAway), after the landings are called off.)
                RetreatDone retreat = InstantRetreat ? RetreatOne(group, how, centre) : PlanRetreat(group, how, centre);
                if (retreat != null)
                    done.Add(retreat);
                else
                {
                    // (No way out: it stays; an AI group or one of the player's commanders' still stands down.)
                    StandDown(group, enemies);
                    if (group.SideId == player)
                        stuck.Add(group);
                }
            }
            // ((1.0.5, C2) The enemy groups this retreat drove off, for the commanders' successes (AlliedSuccesses).)
            EnemiesDrivenOff.AddRange(done.Where(r => r.Group.SideId != player).Select(r => r.Group.Id));
            var calledOff = new List<string>();
            foreach (RetreatDone r in done)
                CallOffBeaten(engagement, r, r.Group.SideId == player ? theirs : ours, calledOff);
            // (With the jump on, a rout sails on into its port after its 30 nm (capped like the rest); off, every one
            // sails away.)
            foreach (RetreatDone r in done)
                if (!InstantRetreat || r.PortId != null)
                    SailAway(r);
            // ((Rework P3: after a battle the loser goes home) The game master's groups that lost or drew go home with a retreat's respite,
            // its winners' chases of ours end (AI/Rhythm.AfterBattleOrders).)
            // ((A beaten group leaves once home) Those that lost marked beaten there (RhythmState.BeatenAt): AI/Rhythm.Leave.)
            // ((Rework P5: outside the region's share and the rhythm) Not after the surprise submarine's battle (the side's every
            // map group or flight in it the boat, as Rhythm.AfterBattle reads it): no chase on his groups ends, no order of the side's changes.)
            if (plan == null || !AI.Rhythm.SurpriseOnly(plan, engagement.EnemySideId))
                AI.Rhythm.AfterBattleOrders(_state, engagement.EnemySideId, loser == engagement.EnemySideId, loser == null, ours, theirs, ashoreLanding);
            // (The quiet: after a retreat, and after any battle auto-resolved as before (its draws too); a played battle nobody retreated
            // from keeps the hour's alone, Disengage. (With the jump off, a played battle keeps its hour whoever sails
            // away; and the quiet is firm (Disengagement.Firm): no contact between them at all until it runs out or the player sends a group at
            // one. With the jump back on, capped at 30 nm, this firm quiet is what keeps the pair apart: the jump no longer clears contact range.)
            DateTime until = _state.Now.AddHours(WithdrawHours);
            bool sixHours = autoResolved || InstantRetreat && done.Count > 0;
            if (sixHours)
                foreach (TaskForce our in ours.Where(t => _state.TaskForces.Contains(t)))
                    foreach (TaskForce enemy in theirs.Where(t => _state.TaskForces.Contains(t)))
                    {
                        Disengagement quiet = Quiet(our, enemy, until, InstantRetreat ? done.FirstOrDefault(r => r.Group == our)?.To : null);
                        quiet.Firm = true;
                        _state.Disengaged.Add(quiet);
                    }
            // ((A group that broke off counts as leaving for the contact rule until its quiet runs out) Those that broke
            // off or retreated, towards each group of the other side they fought (Battles.BrokeAwayFrom), as long as the quiet between them:
            // WithdrawHours where one is set (a retreat, any auto-resolved battle), else the played battle's AfterBattleHours, its only one.)
            DateTime leavingUntil = sixHours ? until : _state.Now.AddHours(AfterBattleHours);
            foreach (TaskForce gone in ours.Concat(theirs).Where(t => _state.TaskForces.Contains(t) && (broke.Contains(t.Id) || done.Any(r => r.Group == t))))
                foreach (TaskForce enemy in (gone.SideId == player ? theirs : ours).Where(t => _state.TaskForces.Contains(t)))
                {
                    _state.BrokeAway.RemoveAll(x => x.MoverId == gone.Id && x.EnemyId == enemy.Id);
                    _state.BrokeAway.Add(new BrokeAway { MoverId = gone.Id, EnemyId = enemy.Id, Until = leavingUntil });
                }
            HashSet<int> toldApart = TellBrokeOff(engagement, report, log, broke, done, stuck, ours);
            Tell(engagement, done.Where(r => !toldApart.Contains(r.Group.Id)).ToList(), stuck.Where(t => !toldApart.Contains(t.Id)).ToList(), calledOff, ours, theirs);
        }

        // ((1.0.5, A5: each group for itself; it goes home damaged instead of dying) Each group of the
        // player's side run by an AI commander that broke off (ExchangeLog.GroupsBrokeOff: by itself on its own losses, or with its whole side),
        // told as its commander's decision, once, in the battle's report (its after-battle lines, with "Fought on: ..." when others of ours
        // stayed in the fight) and, inside his post (as A1-A4's lines), as a feed line: "<group> broke off the action <where> after
        // heavy losses and is making for <port>." (", outmatched, broke off the action ..." for its side outmatched). Its Doing says where it is
        // going and from what action. Outside his post no feed line (A4's FirstCaution rule); he still sees its Doing and the report. Returns the
        // groups so told: the after-battle line (Tell) leaves them out, so none is told twice.
        private HashSet<int> TellBrokeOff(Engagement engagement, BattleReport report, ExchangeLog log, HashSet<int> broke, List<RetreatDone> done, List<TaskForce> stuck, List<TaskForce> ours)
        {
            var told = new HashSet<int>();
            if (log == null || log.GroupsBrokeOff.Count == 0 || !(_state.Command is CommandTree tree))
                return told;
            string where = Where(engagement.Point);
            foreach (TaskForce group in ours.Where(t => log.GroupsBrokeOff.ContainsKey(t.Id) && _state.TaskForces.Contains(t)))
            {
                string why = log.GroupsBrokeOff[group.Id];
                RetreatDone r = done.FirstOrDefault(d => d.Group == group);
                if (r == null && !stuck.Contains(group))
                    continue;
                string port = r?.PortId != null ? _state.Base(r.PortId)?.name : null, towards = r?.TowardsId != null ? _state.Base(r.TowardsId)?.name : null;
                string going = r == null ? "has no way out" : port != null ? $"is making for {port}" : towards != null ? $"is withdrawing towards {towards}" : "is withdrawing away from the enemy";
                CommandNode node = tree.NodeOf(group.Id);
                // (Its name alone: its commander may have gone down in the action, told after this line.)
                string who = group.Name;
                string line = why == WeaponExchange.OutmatchedWhy ? $"{who}, outmatched, broke off the action {where} and {going}."
                    : why == WeaponExchange.ConvoyGoneWhy ? $"{who} broke off the action {where}, {why}, and {going}."
                    : $"{who} broke off the action {where} {why} and {going}.";
                report?.AfterBattle.Add(line);
                if (node != null && r != null)
                    node.Doing = port != null ? $"making for {port} after the action {where}" : towards != null ? $"withdrawing towards {towards} after the action {where}" : $"withdrawing after the action {where}";
                if (tree.Inside(node))
                    _state.Tell(group.SideId, line, MessageKind.Battle, MessageLevel.Notice, group.Position, group.Id);
                told.Add(group.Id);
            }
            // (Those of ours that stayed in the fight, when a group of ours broke off by itself.)
            List<string> stayed = ours.Where(t => !broke.Contains(t.Id) && _state.TaskForces.Contains(t) && t.Ships.Count > 0).Select(t => t.Name).ToList();
            if (told.Count > 0 && stayed.Count > 0)
                report?.AfterBattle.Add($"Fought on: {string.Join(", ", stayed)}.");
            return told;
        }

        // ((Rework P6, B3) The group of a game master's keyed landing in its battle ashore (Landing.Ashore), whose outcome the fight ashore
        // decides (Invasions.AshoreFought); 0: none (any other battle, the player's landing, today's).
        internal int AshoreLandingId(Engagement engagement) =>
            engagement?.Landing is Landing { Ashore: true } landing && _state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId) is TaskForce group
            && AI.EnemyLandings.TaskOf(_state, group) != null ? group.Id : 0;

        // ((0.26, auto-resolve step 7, rule 6) The groups that broke off in an exchange (`log`: its BrokeOff and Scattered
        // events, each unit's task force; an auto-resolved battle, or the part of a played one settled after it was left): (a lone
        // damaged ship retiring detaches alone) only a unit that left with its side or group (the log's
        // BrokeOff Share 1: rule 1, a Withdraw intent, the player's order), or a convoy's merchant scattering, takes its task force
        // with it; one that retired alone (a damaged ship; a submarine evading: Share 0) does only when every ship of its task force
        // in the battle is gone or retired (a group of one). (0.26, 10d F) And a played battle's landings the battle AI turned back for good
        // (`turnedBack`, by battle group: BattleExit.Readback.TurnedBack).)
        private static HashSet<int> BrokeOffGroups(BattlePlan plan, ExchangeLog log, ICollection<string> destroyed, IReadOnlyDictionary<int, string> turnedBack)
        {
            var broke = new HashSet<int>();
            if (plan == null)
                return broke;
            foreach (int groupId in turnedBack?.Keys ?? Enumerable.Empty<int>())
                if (plan.Units.FirstOrDefault(u => u.GroupId == groupId && u.TaskForce != null)?.TaskForce is TaskForce turned)
                    broke.Add(turned.Id);
            if (log == null)
                return broke;
            var byTag = plan.Units.Where(u => u.Tag != null).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            var alone = new Dictionary<int, HashSet<string>>();
            foreach (LogEvent e in log.Events.Where(e => e.Kind == LogEventKind.BrokeOff || e.Kind == LogEventKind.Scattered))
                if (e.Unit >= 0 && e.Unit < log.Units.Count && log.Units[e.Unit].Tag is string tag && byTag.TryGetValue(tag, out BattleUnit unit) && unit.TaskForce != null)
                {
                    if (e.Kind == LogEventKind.Scattered || e.Share >= 1)
                        broke.Add(unit.TaskForce.Id);
                    else
                    {
                        if (!alone.TryGetValue(unit.TaskForce.Id, out HashSet<string> tags))
                            alone[unit.TaskForce.Id] = tags = new HashSet<string>();
                        tags.Add(tag);
                    }
                }
            foreach (var group in alone)
                if (plan.Units.Where(u => u.TaskForce?.Id == group.Key && u.Hull != null && u.Kind != BattleUnitKind.Aircraft)
                        .All(u => group.Value.Contains(u.Tag) || destroyed.Contains(u.Tag)))
                    broke.Add(group.Key);
            return broke;
        }

        // Heavy losses: of the ships in the battle that `which` picks (warships and submarines, not merchants), WeaponExchange.HeavyLossShare
        // of their value sunk, as the exchange's rule 1 and the old fallback's beaten landing.
        private bool HeavyLoss(BattlePlan plan, ICollection<string> destroyed, Func<BattleUnit, bool> which)
        {
            List<BattleUnit> ships = plan.Units.Where(u => which(u) && u.Hull != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)
                                                          && !_catalog.Ship(u.UnitIni).Merchant).ToList();
            double start = ships.Sum(u => Scoring.ValueOf(_catalog, u)), sunk = ships.Where(u => destroyed.Contains(u.Tag)).Sum(u => Scoring.ValueOf(_catalog, u));
            return start > 0 && sunk >= WeaponExchange.HeavyLossShare * start - 1e-9;
        }

        // One group's retreat, put on the map (see the class comment); null when it has no way out (it stays where it is).
        private RetreatDone RetreatOne(TaskForce group, Beaten how, GeoPoint centre)
        {
            RetreatDone planned = PlanRetreat(group, how, centre);
            if (planned == null)
                return null;
            GeoPoint to = planned.To;
            List<GeoPoint> slide = planned.Way;
            // (The player's course or port, to take up again once the enemy is no longer in the way: Resume. A rout's is over.)
            bool ourGroup = _state.IsPlayerSide(group.SideId);
            Withdrawal earlier = _state.Withdrawals.FirstOrDefault(w => w.MoverId == group.Id);
            Withdrawal before = !ourGroup || how == Beaten.Rout ? null
                : earlier != null && group.Mission == null && (group.Route.Count == 0 || OnWithdrawal(group, earlier)) ? earlier : Intent(group);
            _state.Withdrawals.RemoveAll(w => w.MoverId == group.Id);
            group.Route.Clear();
            group.DestinationPortId = null;
            group.DestinationPortOrderedAt = null;
            group.Position = to;
            // (The map's slide for ours, and for the enemy's only without the fog: under it his marker stays where he
            // was last seen, the battle's sightings taken before the retreat, Battles.ApplyResult.)
            _state.Slides.RemoveAll(s => s.MoverId == group.Id);
            if ((ourGroup || !_state.Definition.fogOfWar) && slide.Count >= 2)
            {
                var shown = new RetreatSlide { MoverId = group.Id, At = _state.Now };
                shown.Path.AddRange(slide);
                _state.Slides.Add(shown);
            }
            // ((Audit M15) A rout of ours ends its mission in CallOffBeaten, after its landing's line.) (A rout is ordered into its
            // port after the jump, SailAway (was here: into port at once within 300 nm, else that far and sailing on).)
            if (before != null)
            {
                before.WithdrawTo = to;
                _state.Withdrawals.Add(before);
            }
            return planned;
        }

        // (The way one group retreats, planned (see the class comment), nothing changed: RetreatOne puts it on the map, SailAway
        // sends it along it. Null when it has no way out.
        // ((30 nm at most) The jump is the retreat's distance along the way, MinorRetreatNm or ClearRetreatNm (a rout
        // the clear defeat's), never more than RetreatMostNm, and no longer stepped on until out of contact range (the firm quiet keeps them
        // apart). Never into port: every retreat, a rout too, stops short of a port at sea (Orders.PortSnapNm off); a rout then sails in
        // (SailAway), and one already that near its port only sails in (no jump, its Way a single point).)
        private RetreatDone PlanRetreat(TaskForce group, Beaten how, GeoPoint centre)
        {
            GeoPoint from = group.Position;
            bool rout = how == Beaten.Rout;
            // (A rout with no port away from the enemy: a clear defeat's way, at sea.)
            double want = Math.Min(RetreatMostNm, how == Beaten.Clear || rout ? ClearRetreatNm : MinorRetreatNm);
            var (way, port) = RetreatWay(group, centre, want, rout);
            if (way == null || way.Count < 2)
                return null;
            double length = NavGrid.LengthNm(way);
            // (Any retreat but a rout stops short of the port at sea, its course to take up again; (a rout too,
            // to sail in after.)
            double nm = Math.Min(want, port == null ? length : length - Orders.PortSnapNm);
            List<GeoPoint> slide = nm > 1e-6 ? RetreatSlide.Along(way, nm) : new List<GeoPoint> { from };
            GeoPoint to = slide[slide.Count - 1];
            // (Never on land: a leg's point cut short on the coast near a port goes back to the last turn point, at sea.)
            while (slide.Count > 1 && !_nav.IsNavigable(to))
            {
                slide.RemoveAt(slide.Count - 1);
                to = slide[slide.Count - 1];
            }
            if (GeoPoint.DistanceNm(from, to) < 1)
            {
                // (No way out: it stays. A rout off its port: no jump, it sails in.)
                if (!rout || port == null)
                    return null;
                slide = new List<GeoPoint> { from };
                to = from;
            }
            return new RetreatDone { Group = group, How = how, From = from, To = to, Nm = slide.Count > 1 ? NavGrid.LengthNm(slide) : 0, PortId = rout ? port : null,
                                     Way = slide, TowardsId = port, Centre = centre };
        }

        // ((the loser sails away instead) The jump off (InstantRetreat): the group planned to retreat (PlanRetreat) is
        // ordered to sail its way at its own speed, an ordinary course on the map, no slide: a rout into its port (as any group ordered into
        // port; one further than RetreatMostNm too), any other along the way to where the jump would have put it, at sea short of the port (the
        // way itself as its route, so never towards the enemy nor over land). Free at once: the player may give any other order. The player's
        // own group drops its mission (its landing called off first, CallOffBeaten); one of his commanders' groups (CommandTree.Memory, an
        // Automatic or another command's) sails it as its commander's own task (a move, or home for a rout), its mission kept for after
        // (CommandNode.Work) but a landing's, which was called off; an AI side's group is sent along it (its tasks as they are: a station,
        // patrol or lane held by the respite, a chase given up, a landing turned back, the game master's sending it home after).
        // ((the jump back, a rout capped like the rest) With the jump on, only a rout comes here, after its jump: into
        // its port from where the jump put it, at its own speed, its slide kept for the map.)
        private void SailAway(RetreatDone r)
        {
            TaskForce group = r.Group;
            if (!_state.TaskForces.Contains(group) || !group.AtSea)
                return;
            _state.Withdrawals.RemoveAll(w => w.MoverId == group.Id);
            if (!InstantRetreat)
                _state.Slides.RemoveAll(s => s.MoverId == group.Id);
            bool rout = r.PortId != null;
            GeoPoint port = rout ? _state.Position(_state.Base(r.PortId)) : default;
            if (_state.IsPlayerSide(group.SideId) && _state.Command is CommandTree tree && tree.Automatic(group.Id))
            {
                AI.SideAiState ai = tree.Memory ??= new AI.SideAiState { SideId = group.SideId };
                if (tree.NodeOf(group.Id) is CommandNode node && node.Work?.Kind is MissionKind.Invade or MissionKind.LandBeach)
                    node.Work = null;
                group.Mission = null;
                group.DestinationPortId = null;
                group.DestinationPortOrderedAt = null;
                ai.Tasks.RemoveAll(t => t.MoverId == group.Id && !(t is AI.AirMissionTask));
                AI.AiTask task;
                if (rout)
                    task = new AI.ReturnTask { MoverId = group.Id, PortId = r.PortId, Away = r.Centre };
                else
                {
                    SetWay(group, r.Way);
                    string towards = r.TowardsId != null ? _state.Base(r.TowardsId)?.name : null;
                    task = new AI.CommandMoveTask { MoverId = group.Id, Point = r.To, Ordered = true, Why = towards != null ? $"withdrawing towards {towards}" : "withdrawing after its battle" };
                }
                task.Id = _state.NextId();
                task.Since = _state.Now;
                ai.Tasks.Add(task);
                return;
            }
            if (_state.IsPlayerSide(group.SideId))
                group.Mission = null;
            if (rout)
                _orders.SetCourse(group, port, append: false, enterPort: true);
            else
                SetWay(group, r.Way);
        }

        // A route along `way` (its first point where the group is), its last point the waypoint; no port at its end.
        private static void SetWay(TaskForce group, List<GeoPoint> way)
        {
            group.Route.Clear();
            for (int i = 1; i < way.Count; i++)
                group.Route.Add(new RoutePoint { Point = way[i], IsWaypoint = i == way.Count - 1 });
            group.DestinationPortId = null;
            group.DestinationPortOrderedAt = null;
        }

        // The way a group retreats (from where it is): the sea route to the nearest friendly port (of the RetreatPortChoices nearest, the
        // shortest way) that never leads towards the enemy (Away); for any retreat but a rout, a port further than `want` and
        // Orders.PortSnapNm (it stops short of it at sea); else straight away from the enemy `want` nm (turning up to 90° for sea room),
        // by a way that never leads towards them either and is further from them at `want`; else none. (Straight away was as far
        // as out of contact took, up to 300 nm: now the jump's own distance, the jump capped.)
        private (List<GeoPoint> Way, string PortId) RetreatWay(TaskForce group, GeoPoint centre, double want, bool rout)
        {
            GeoPoint from = group.Position;
            double enemyNm = GeoPoint.DistanceNm(from, centre);
            List<GeoPoint> best = null;
            string bestPort = null;
            foreach (BaseDefinition b in _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == group.SideId)
                         .OrderBy(b => GeoPoint.DistanceNm(from, _state.Position(b))).Take(RetreatPortChoices))
            {
                List<GeoPoint> path = _nav.FindPath(from, _state.Position(b));
                if (path == null || path.Count < 2)
                    continue;
                double length = NavGrid.LengthNm(path);
                if (best != null && length >= NavGrid.LengthNm(best) || !rout && length < want + Orders.PortSnapNm || !Away(path, centre))
                    continue;
                best = path;
                bestPort = b.id;
            }
            if (best != null)
                return (best, bestPort);
            double away = enemyNm < 0.1 ? 0 : GeoPoint.BearingDeg(centre, from);
            foreach (double turn in new double[] { 0, 30, -30, 60, -60, 90, -90 })
            {
                if (!_nav.TrySnapToSea(GeoPoint.Offset(from, away + turn, want + 10), out GeoPoint sea))
                    continue;
                List<GeoPoint> path = _nav.FindPath(from, sea);
                if (path == null || path.Count < 2)
                    continue;
                GeoPoint end = RetreatSlide.Along(path, want).Last();
                if (enemyNm < 0.1 || GeoPoint.DistanceNm(centre, end) > enemyNm && Away(path, centre))
                    return (path, null);
            }
            return (null, null);
        }

        // ((A port 60 nm east with the enemy 100 nm east docked the group 40 nm from him; a way round an island can
        // turn back past him) Whether a way never leads towards the enemy: its first RetreatLookNm (as far as a retreat went at once before the
        // cap: the way chosen as before), every RetreatStepNm of it no nearer his centre than where it starts, less RetreatClearNm.)
        private static bool Away(List<GeoPoint> path, GeoPoint centre)
        {
            double start = GeoPoint.DistanceNm(path[0], centre);
            if (start < 0.1)
                return true;
            double length = Math.Min(RetreatLookNm, NavGrid.LengthNm(path));
            for (double nm = RetreatStepNm; nm < length + RetreatStepNm; nm += RetreatStepNm)
                if (GeoPoint.DistanceNm(RetreatSlide.Along(path, Math.Min(nm, length)).Last(), centre) < start - RetreatClearNm)
                    return false;
            return true;
        }

        // A group that retreated: a landing is called off, its troops aboard (the player's Invade mission ended; an AI landing turned back,
        // InvasionTask.TurnedBackInBattle: it gives the beach up at its next step and regroups at a port of its front); an AI group's chase of
        // an enemy it fought given up (InterceptTask: home), and none of those it fought chased by it for ChaseRespiteHours (GaveUpChase);
        // (its station, patrol or box not sailed back to for RetreatRespiteHours: SideAiState.Retreated, CampaignAI).
        // `calledOff`: the landings called off, as the player is told.
        // ((Audit M15) A landing of ours unloading over a beach (LandBeach, HoldSince set) stops unloading, its mission over (the hours done lost, the
        // alert: Invasions.TellUnloadingCut), as when ordered away (Invasions.Beach.cs); one not yet unloading carries on (it goes in again), unless
        // routed. A rout's mission ends here, after its landing's line (it was ended silently before the line could be said).)
        // ((Audit H06) The enemy landing's base said only when the player knows it already, KnowsLanding.)
        private void CallOffBeaten(Engagement engagement, RetreatDone retreat, List<TaskForce> enemies, List<string> calledOff)
        {
            TaskForce group = retreat.Group;
            // (Sailing away (the jump off, SailAway) ends any mission of the player's group as a rout's does: its landing called off
            // and told here first.)
            bool ends = retreat.How == Beaten.Rout || !InstantRetreat;
            if (_state.IsPlayerSide(group.SideId))
            {
                GroupMission mission = group.Mission;
                if (mission?.Kind == MissionKind.Invade)
                {
                    calledOff.Add($"our landing on {_state.Base(mission.BaseId)?.name ?? "its base"} is called off, its troops still aboard {group.Name}");
                    group.Mission = null;
                }
                else if (mission?.Kind == MissionKind.LandBeach && (mission.HoldSince != null || ends))
                {
                    group.Mission = null;
                    if (mission.HoldSince != null)
                        Invasions?.TellUnloadingCut(group, mission);
                    else if (!ForItsBeach(engagement, group, mission))
                    {
                        string beach = Invasions?.BeachName(Invasions.Fronts?.Map?.Cell(mission.CellId));
                        calledOff.Add($"our landing on {(beach != null ? $"the beach {Invasions.At(beach)}" : "its beach")} is called off, its troops still aboard {group.Name}");
                    }
                }
                // ((1.0.3, C4) A group setting up a supply harbour that lost a battle: broken off, its points back, as a
                // landing's unloading is cut (sailing there or unloading, rout or not: an instant retreat jumped it off the coast, its mission kept).)
                else if (mission?.Kind == MissionKind.SupplyHarbour)
                {
                    group.Mission = null;
                    if (Invasions?.HarbourOf(group) is Beachhead harbour)
                        Invasions.BreakOff(harbour, $"{group.Name} was beaten in battle", MessageLevel.Alert);
                }
                if (ends)
                    group.Mission = null;
                StandDown(group, enemies);
                return;
            }
            if (!_state.AiSides.TryGetValue(group.SideId, out AI.SideAiState ai))
                return;
            StandDown(group, enemies);
            if (ai.TaskOf(group.Id) is AI.InvasionTask landing && !landing.Landed && !landing.Homeward)
            {
                landing.TurnedBackInBattle = landing.TurnedBackInBattle ?? (retreat.How == Beaten.BrokeOff ? "broke off" : "beaten");
                landing.Homeward = true;
                // ((P6, C2) A keyed beach landing (no base) has no line of its own here: P7's words.)
                if (landing.BaseId != null && KnowsLanding(engagement, group, landing.BaseId))
                    calledOff.Add($"{EnemyLandingOn}{_state.Base(landing.BaseId)?.name ?? "our base"}{CalledOff}");
            }
        }

        // An AI group that lost or broke off a battle stands down, with the retreat or without it (InstantRetreat off: where the battle ended):
        // its station, patrol or box not sailed back to and no attacking task for RetreatRespiteHours (SideAiState.Retreated, CampaignAI,
        // Commander), none of those it fought chased by it for ChaseRespiteHours (GaveUpChase), its chase of one of them given up (InterceptTask:
        // home). Orders only, nothing moved; never the player's own groups. (A landing's own turning back is CallOffBeaten's.)
        // ((a beaten allied group stands down like the enemy's) And one of the player's commanders' groups (an
        // Automatic one, another command's in Career: CommandTree.Memory): none of those it fought chased for ChaseRespiteHours, its chase of
        // one of them dropped (CommandChaseTask), no chase given it for RetreatRespiteHours (PlayerCommand.Target).)
        private void StandDown(TaskForce group, List<TaskForce> enemies)
        {
            AI.SideAiState ai;
            if (_state.IsPlayerSide(group.SideId))
            {
                if (!(_state.Command is CommandTree tree) || !tree.Automatic(group.Id))
                    return;
                ai = tree.Memory ??= new AI.SideAiState { SideId = group.SideId };
                if (ai.TaskOf(group.Id) is AI.CommandChaseTask hunt && enemies.Any(e => e.Id == hunt.TargetId))
                {
                    ai.Tasks.Remove(hunt);
                    group.Route.Clear();
                    group.DestinationPortId = null;
                }
            }
            else if (!_state.AiSides.TryGetValue(group.SideId, out ai))
                return;
            ai.Retreated[group.Id] = _state.Now;
            foreach (TaskForce enemy in enemies)
                ai.GaveUpChase[AI.InterceptTask.ChaseKey(group.Id, enemy.Id)] = _state.Now;
            if (ai.TaskOf(group.Id) is AI.InterceptTask chase && !chase.Homeward && enemies.Any(e => e.Id == chase.TargetId))
                chase.Homeward = true;
        }

        // (("the enemy landing on Sasebo is called off" had been told twice, for two landings on one port)
        // The landings called off, the same line once with how many: "the enemy landings on Sasebo (2) are called off".
        internal static List<string> CalledOffLines(IEnumerable<string> calledOff) =>
            calledOff.GroupBy(c => c).Select(same => same.Count() > 1 && same.Key.StartsWith(EnemyLandingOn) && same.Key.EndsWith(CalledOff)
                ? $"the enemy landings on {same.Key.Substring(EnemyLandingOn.Length, same.Key.Length - EnemyLandingOn.Length - CalledOff.Length)} ({same.Count()}) are called off"
                : same.Key).ToList();

        // The player told, one line: each of our groups that retreated (how far and why, or into which port), those with no way out, the
        // enemy's falling back (not named: what we saw of it is on the report), the landings called off.
        private void Tell(Engagement engagement, List<RetreatDone> done, List<TaskForce> stuck, List<string> calledOff, List<TaskForce> ours, List<TaskForce> theirs)
        {
            string player = engagement.PlayerSideId;
            var parts = new List<string>();
            foreach (RetreatDone r in done.Where(r => r.Group.SideId == player))
            {
                string why = r.How == Beaten.Rout ? "routed" : r.How == Beaten.Clear ? "a clear defeat" : r.How == Beaten.Minor ? "a minor defeat" : "broke off";
                string port = r.PortId != null ? _state.Base(r.PortId)?.name : null;
                // (The jump off: an order to sail (SailAway), said so: "DESRON 15 withdraws towards Sasebo (a clear defeat)".)
                string towards = r.TowardsId != null ? _state.Base(r.TowardsId)?.name : null;
                if (!InstantRetreat)
                    parts.Add(port != null ? $"{r.Group.Name} withdraws into {port} ({why})"
                              : towards != null ? $"{r.Group.Name} withdraws towards {towards} ({why})"
                              : $"{r.Group.Name} withdraws away from the enemy ({why})");
                // (The jump capped: a rout never jumps into port but sails on for it, from right off it without a jump.)
                else
                    parts.Add(port != null && r.Nm < 1 ? $"{r.Group.Name} sails into {port} ({why})"
                              : port != null ? $"{r.Group.Name} retreats {r.Nm:0} nm ({why}) and sails on for {port}"
                              : $"{r.Group.Name} retreats {r.Nm:0} nm ({why})");
            }
            if (stuck.Count > 0)
                parts.Add($"{string.Join(", ", stuck.Select(t => t.Name))} can't {(InstantRetreat ? "retreat" : "withdraw")} (no way out)");
            List<RetreatDone> enemy = done.Where(r => r.Group.SideId != player).ToList();
            if (enemy.Count > 0)
                parts.Add(enemy.Any(r => r.How == Beaten.Rout) ? "the enemy is routed" : enemy.All(r => r.How == Beaten.BrokeOff) ? "the enemy breaks off"
                          : InstantRetreat ? "the enemy falls back" : "the enemy withdraws");
            parts.AddRange(CalledOffLines(calledOff));
            if (parts.Count == 0)
                return;
            // (A draw doesn't stop a landing: it keeps on for its base, said so; (audit H06) only one the player knows makes for it, KnowsLanding.)
            string goal = theirs.Where(t => _state.TaskForces.Contains(t))
                .Select(t => _state.AiSides.TryGetValue(t.SideId, out AI.SideAiState ai) && ai.TaskOf(t.Id) is AI.InvasionTask l && !l.Homeward && !l.Landed
                             && KnowsLanding(engagement, t, l.BaseId) ? _state.Base(l.BaseId)?.name : null)
                .FirstOrDefault(n => n != null);
            if (goal != null)
                parts.Add($"the enemy landing keeps on for {goal}");
            _state.Tell(player, $"After the battle {Where(engagement.Point)}: {string.Join("; ", parts)}.", MessageKind.Battle, MessageLevel.Notice, engagement.Point);
        }

        // ((Audit M15) Whether this battle is `group`'s own battle for the beach of its LandBeach `mission` (Landing.BeachCellId):
        // its outcome is told and settled after the retreat (Invasions.BeachAshoreFought: won, the beachhead and its unloading, FrontOutcomes;
        // else stalled or thrown back), so no "called off" line of its own. A rout still ends the mission, silently as before the audit: won,
        // FrontOutcomes gives it back ("goes back to unload"); not, it doesn't go in again.
        private static bool ForItsBeach(Engagement engagement, TaskForce group, GroupMission mission) =>
            engagement.Landing is Landing beach && beach.BeachCellId != null && beach.BeachCellId == mission.CellId && beach.TaskForceId == group.Id;

        // ((Audit H06) The AI's own task named an enemy landing's base on the after-battle line, seen or not.) Whether the player knows what the
        // enemy landing `group` makes for (`baseId`), so may be told it: the fog off; the battle's own landing (its contact's briefing names the
        // base, Engagement.Landing); our contact on it identified; its approach to that base met or its hold told (Invasions: AssaultsMet,
        // HoldsSeen); an open DefendBase order of ours against it at that base. Else nothing is said of it (a neutral line would come only for a
        // landing, which tells as much); "the enemy falls back" or "breaks off" stands for its retreat.
        private bool KnowsLanding(Engagement engagement, TaskForce group, string baseId)
        {
            if (!_state.Definition.fogOfWar || engagement.Landing is Landing fought && fought.TaskForceId == group.Id && fought.BaseId == baseId)
                return true;
            if (ContactMarkers.PlayerContact(_state, group.Id)?.Identified == true)
                return true;
            string key = Invasions.ApproachKey(group.Id, baseId);
            if (_state.AssaultsMet.Contains(key) || _state.HoldsSeen.ContainsKey(key))
                return true;
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                if (order.Kind == OrderKind.DefendBase && order.TargetId == group.Id && order.BaseId == baseId && _state.IsPlayerSide(order.SideId)
                    && (order.Status == OrderStatus.Offered || order.Status == OrderStatus.Active))
                    return true;
            return false;
        }

        // (Audit M16) The linked carrier groups (Engagement.Linked, Battles.Link) out of an auto-resolved exchange: every ship of theirs in the
        // plan starting beyond its join range of the contact, WeaponExchange.Arrival's rule (audit F27: its wing flies from her, her ships fight
        // nothing). They don't retreat (Retreat). Stricter than the exchange's rule on purpose: a group only partly far off (some of its ships
        // within join range, in the exchange) retreats whole, as a group moves as one; the exchange leaves out each far ship alone (FarLinked,
        // which Veterans reads ship by ship).
        internal static HashSet<int> RemoteLinked(BattlePlan plan)
        {
            var remote = new HashSet<int>();
            Engagement engagement = plan?.Engagement;
            if (engagement == null || engagement.Linked.Count == 0)
                return remote;
            var near = new HashSet<int>();
            foreach (BattleUnit u in plan.Units)
                if ((u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine) && u.TaskForce != null && engagement.Linked.Contains(u.TaskForce.Id))
                    (FarLinked(engagement, u) ? remote : near).Add(u.TaskForce.Id);
            remote.ExceptWith(near);
            return remote;
        }

        // (Audit M16) A ship or submarine of a linked carrier group (Engagement.Linked) starting beyond its join range of the contact: out of an
        // auto-resolved exchange, ship by ship (WeaponExchange.Arrival's _remote, audit F27).
        internal static bool FarLinked(Engagement engagement, BattleUnit u) =>
            (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine) && u.TaskForce != null && engagement.Linked.Contains(u.TaskForce.Id)
            // ((1.0.4 contact rings) A ringed contact's ships' can-join area: CanJoinAt.)
            && !CanJoinAt(engagement, u.Position, air: false);
    }
}
