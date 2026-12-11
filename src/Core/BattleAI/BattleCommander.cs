using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package A: the commander and surface manoeuvre) A computer
    // side's commander in a played battle. The game has none (AIPlayer is disabled, TaskForceAI.OnUpdate empty: its ships follow their
    // waypoints and fire at what comes in range), and the mod's orders were all taken once, before the battle (BattleOrders.Plot and the
    // mission's triggers). At each look (Game/Battle/BattleSession.Commander, every minute of the battle's clock) Plan weighs what its side
    // knows (BattlePicture) and gives each of its surface groups a posture (Posture), with hysteresis and a minimum dwell so that none
    // flip-flops, and the orders that carry it out (CommandOrder), each with its reason for the decision log.
    //
    // A group's posture, by its campaign task (BattleOrders.Intent, Charges) and its doctrine (Doctrine, by its nation):
    // 1. Emergencies first, whatever the dwell: damaged in this battle to its doctrine's DamageWithdraw (ships sunk counting whole; not
    //    the damage it came in with), or its anti-ship missiles down to MissilesWithdraw, it withdraws for good.
    // 2. A group with no business fighting (BattleIntent.Withdraw: under Avoid contact, heading home, a scout, a lone ship in transit)
    //    sails its plan's way out until its side holds any contact, a weapon is on its way to it or it is hit, then withdraws at flank
    //    speed for good (as the classic withdrawal trigger: MissionWriter.WriteRetreats). It never attacks.
    // 3. Its target: of the surface contacts its side has classified (BattleOdds.Targets), the one its doctrine puts first (Priority;
    //    nearer first among equals, its current one kept unless another is clearly better), among those it may go for: an attacking
    //    group any; a charging one (a blockade, a hunt, a port's approaches) within BattleOrders.ChargeReachNm of where it holds; (a
    //    group keeps its campaign task but may drop it to attack when the odds are good) a holding or transiting one within the
    //    doctrine's OpportunityReachNm beyond its own reach (from where it holds; in transit, from where it is); an escort within its
    //    convoy's 12 nm leash (ConvoyHelm.LeashNm) beyond its reach. ((Package L2) Landings and convoys have their own posture after the
    //    emergencies (Objective, BattleCommander.Objectives.cs): they never attack.)
    // 4. Its odds (BattleOdds.Odds) against the force round the target and anything that can reach it: at or above CloseOdds (an attack,
    //    a charge) or OpportunityOdds (any other) it closes; below WithdrawOdds, with the enemy able to reach it or on an attack, it
    //    withdraws; in between, with business fighting or within the enemy's reach, it stands off when its own reach is the longer,
    //    shadows a contact it can't identify yet (or as the doctrine's tattletale), else opens the range (StandOff out of their reach);
    //    with neither, it keeps its task. A group leaving for the odds keeps leaving, out of their reach too, until the odds turn. An
    //    escort never leaves its convoy for the odds: it closes within its leash or stays, and sails to meet the convoy ahead on its
    //    course once more than the leash from it. Closing never opens the range: a group already nearer than its CloseFraction holds the
    //    range (or opens just out of a shorter-ranged enemy's reach).
    // 5. With no target: against what can reach it alone (a carrier 200 nm off), it withdraws, opens the range, or (at CloseOdds) keeps
    //    its task; a charging group charges a submarine its side has classified within ChargeReachNm of its hold (the classic charge,
    //    kept until package D); an attacking or charging group that lost its target searches its last place for SearchMinutes; a group
    //    leaving keeps leaving while it knows of nothing to turn back for; else its task (Transit, Hold, an attack's Search), back on
    //    its plan's hold or way out (ReturnOrder) when the commander had moved it.
    // Its radars by its doctrine and what its side knows (EmconOf).
    // Hysteresis: a group closing stays on down to CloseOdds - Hysteresis, one leaving for the odds comes back only at WithdrawOdds +
    // Hysteresis; no change within MinDwellMinutes of the last but for an emergency or overwhelming odds (under half WithdrawOdds).
    internal static partial class BattleCommander
    {
        public const int Flank = 5;
        // A point sent to is given again once the aim has moved ReaimNm (or ReaimShare of the way there) since; a group within ArrivedNm
        // of its aim with no way left is there; a way out is given again once the threat's bearing has turned WithdrawTurnDeg.
        public const double ReaimNm = 3, ReaimShare = 0.1, ArrivedNm = 2, WithdrawTurnDeg = 45;
        // A withdrawing leader with neither a way nor a course held is given its way out again every WithdrawRetryMinutes.
        public const double WithdrawRetryMinutes = 5;
        // It closes no nearer than CloseLeastNm (guns: inside that the game's own fight takes over); a target is led by up to LeadMinutes
        // of its course; another target must score StickFactor times the current one to take its place.
        public const double CloseLeastNm = 3, LeadMinutes = 30, StickFactor = 1.25;
        // A target's distance discounts its priority: weight / (1 + nm / DistanceScaleNm).
        public const double DistanceScaleNm = 50;

        // The orders for `picture`'s side: each commanded group's, in group order. `doctrine` null: each group's own nation's (Doctrine.Of).
        // ((Package H) The side plan first (SidePlan.Assign: roles, pairs), then its groups: the main effort first, a pair's partner after
        // its lead (SidePlan.Rank), the others in group order; each group's threat-axis stations after its defensive helm (ThreatStations).)
        // ((Package I) Its ships sent home damaged out of their groups first (Detachments.Exclude; the Game layer has done it before its ASW
        // commander already: idempotent), its damaged ships' orders decided before its groups (a group covering its carrier home: Covers) and
        // given after theirs (a cripple that leads hands its way over with its lead).)
        // ((Allied battle AI, package 3) The player's requests to the allied side first (AllyRequests.Apply: on this look's picture, those
        // ended told in the log), before the side plan, which leaves the groups under one out (SidePlan.Fighting).)
        public static IReadOnlyList<CommandOrder> Plan(BattlePicture picture, Doctrine doctrine, CommanderMemory memory)
        {
            List<CommandOrder> requestsEnded = AllyRequests.Apply(picture, memory);
            Detachments.Exclude(picture, memory);
            List<CommandOrder> detached = Detachments.Plan(picture, doctrine, memory);
            var orders = new List<CommandOrder>(requestsEnded);
            orders.AddRange(SidePlan.Assign(picture, doctrine, memory));
            var decided = new Dictionary<int, Decision>();
            foreach (GroupPicture group in picture.Groups.Where(g => g.Commanded && g.Units.Count > 0).OrderBy(g => SidePlan.Rank(memory, g.Id)).ThenBy(g => g.Id).ToList())
            {
                // ((Package L2) A convoy scattered: its merchants on their own flee ways, its escort the game's; never
                // steered back (it still counts as one of its side's convoys for the strikes' weighting).)
                if (group.Convoy && group.Scattered)
                    continue;
                Doctrine own = doctrine ?? Doctrine.Of(group.Nation);
                GroupMemory memoryOf = memory.Of(group.Id);
                Decision decision = Decide(picture, own, group, memoryOf, memory, decided);
                // ((Allied battle AI, package 3) A request just taken, Own judgement among them, is carried out at once, not held by the
                // dwell (Requested makes the others' decisions urgent where it must).)
                if (group.Request is AllyRequest asked && asked.Fresh)
                {
                    decision.Urgent = true;
                    asked.Fresh = false;
                }
                // (A line the decision has for the log beside its posture's (a Join me held short of its station).)
                if (decision.Note != null)
                    orders.Add(new GroupNote { GroupId = group.Id, GroupName = group.Name, Reason = decision.Note });
                decided[group.Id] = Carry(picture, own, group, memoryOf, memory, decision, orders);
                // ((Package E) Its defensive helm last: over any way given at this look.)
                // ((Package L2) Not a convoy's: its ships turn together with their leader (BattleSession.Convoys), their stations rotated by
                // the turn, never by a defensive wheel nor the threat axis.)
                if (group.Convoy)
                    continue;
                Defend(own, group, memoryOf, orders);
                ThreatStations.Restation(picture, own, group, memoryOf, memory, orders);
            }
            orders.AddRange(detached);
            // ((Package K) Its ships' jammers left on out of every commanded group: off.)
            ElectronicWarfare.ShipJamsGone(picture, memory, orders);
            return orders;
        }

        // ((Package E: the defensive helm: ships turn to unmask CIWS/launchers when missiles are seen
        // coming) A group one of whose ships sees a missile coming (its side's own table: UnitPicture.InboundAt, the leader's own first, else
        // the one nearest the leader; its bearing taken from the leader, which is what turns) has its leader turned to
        // put the threat DefensiveOffBowDeg off its bow, to whichever side is the lesser turn: the forward
        // arcs of its point defence and launchers open on it, its radar cross-section not yet broadside. Only the leader: its escorts keep
        // their formation stations, which turn with their leader's heading (UnitFormation), so the formation turns as one rather than each
        // ship fighting its own station; a lone ship is its own leader. A course held over its way (DefensiveTurnOrder; the way kept for
        // after), given again when the bearing moves DefendReaimDeg, a way was given at this look (its course let go then) or the leader
        // changed; let go once no missile is seen coming (Release: back on its way). The Game layer never fights the keel watch, a torpedo
        // evasion or the player for it (Busy).
        // ((Package E: the formation's swing) Only a turn of DefendMaxTurnDeg or less: a bigger wheel would swing its
        // escorts' stations (relative to the leader's heading) right across the formation, its screen disordered and its own fire masked
        // as the missiles arrive; a group needing more holds its course (a turn already held is kept), lone ships and small groups alike.)
        public const double DefendReaimDeg = 15, DefendMaxTurnDeg = 90;

        private static void Defend(Doctrine d, GroupPicture group, GroupMemory memory, List<CommandOrder> orders)
        {
            UnitPicture leader = group.Leader;
            GeoPoint? seen = !d.DefensiveHelm ? null
                : leader.InboundAt ?? group.Units.Where(u => u.InboundAt != null).OrderBy(u => GeoPoint.DistanceNm(leader.Position, u.InboundAt.Value)).Select(u => u.InboundAt).FirstOrDefault();
            double? threat = seen is GeoPoint at && GeoPoint.DistanceNm(leader.Position, at) >= 0.01 ? GeoPoint.BearingDeg(leader.Position, at) : (double?)null;
            if (threat is double from)
            {
                double heading = leader.CourseDeg;
                double port = (from - d.DefensiveOffBowDeg + 360) % 360, starboard = (from + d.DefensiveOffBowDeg) % 360;
                double course = Off(heading, port) <= Off(heading, starboard) ? port : starboard;
                if (Off(heading, course) > DefendMaxTurnDeg + 1e-9)
                    return;
                bool moved = orders.Any(o => o.GroupId == group.Id && CommandOrders.Moves(o));
                if (memory.DefendCourseDeg is double held && !moved && !memory.DefendRefused && memory.DefendLeader == group.Leader.Tag && Off(held, course) < DefendReaimDeg)
                    return;
                memory.DefendRefused = false;
                orders.Add(new DefensiveTurnOrder
                {
                    GroupId = group.Id, GroupName = group.Name, CourseDeg = course, ThreatDeg = from,
                    Reason = $"a missile seen coming from {from:000}: {d.DefensiveOffBowDeg:0} deg off the bow unmasks its point defence and launchers"
                             + (memory.DefendCourseDeg == null ? "" : moved ? "; again over its new way" : "; the threat's bearing moved"),
                });
                memory.DefendCourseDeg = course;
                memory.DefendLeader = group.Leader.Tag;
                return;
            }
            if (memory.DefendCourseDeg == null)
                return;
            orders.Add(new DefensiveTurnOrder { GroupId = group.Id, GroupName = group.Name, Release = true, Reason = "no missile seen coming any more" });
            memory.DefendCourseDeg = null;
            memory.DefendLeader = null;
        }

        private static double Off(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

        // ((Package E: deception: a carrier silent while one picket radiates as a decoy) A carrier group of a
        // doctrine that Decoys, with escorts, its side knowing where the enemy is (a ship or aircraft of ours within its StaleMinutes) and not
        // under attack, not closing, shadowing, searching or hunting: silent but for one picket escort stationed out toward the threat,
        // radiating: the enemy's ESM and targeting find the picket, not the carrier. Null: no decoy.
        // ((Package E) Its axis: the nearest surface threat it knows (its ships are what targets it), an air one only
        // when it knows none; never with the threat within DecoyClearFactor x DecoyNm (no picket sent past, or into, a nearby enemy); out
        // the lesser of DecoyNm and DecoyThreatShare of the threat's distance. Its picket: only with two escorts able to fight aircraft
        // (Rating.Aaw above 0) or more, the best of them staying with the carrier, the best of the others (not its leader) going (kept
        // while it is there). Re-stationed (Carry) only when the axis turns DecoyTurnDeg, no oftener than every DecoyRestationMinutes, or
        // its distance changes DecoyStepNm.)
        public const double DecoyTurnDeg = 45, DecoyRestationMinutes = 10, DecoyClearFactor = 2, DecoyThreatShare = 0.45, DecoyStepNm = 5;

        private static (UnitPicture Picket, double Bearing, double Nm, string Why)? DecoyOf(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, Posture posture)
        {
            if (!d.Decoys || group.UnderAttack || !group.Units.Any(u => u.Role == ContactRole.Carrier)
                || !(posture == Posture.Transit || posture == Posture.Hold || posture == Posture.StandOff || posture == Posture.Withdraw))
                return null;
            List<UnitPicture> escorts = group.Units.Where(u => u.Role != ContactRole.Carrier && u.Role != ContactRole.Amphibious && u.Rating.Aaw > 0)
                .OrderByDescending(u => u.Rating.Aaw).ThenBy(u => u.Tag, StringComparer.Ordinal).ToList();
            if (escorts.Count < 2)
                return null;
            List<UnitPicture> pickets = escorts.Skip(1).Where(u => u != group.Leader).ToList();
            List<ContactPicture> known = picture.Contacts.Concat(picture.AirTracks).Where(c => c.Kind != TrackKind.Submarine && c.AgeMinutes <= d.StaleMinutes + 1e-9).ToList();
            ContactPicture threat = (known.Any(c => c.Kind == TrackKind.Surface) ? known.Where(c => c.Kind == TrackKind.Surface) : known)
                .OrderBy(c => GeoPoint.DistanceNm(group.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (pickets.Count == 0 || threat == null)
                return null;
            double off = GeoPoint.DistanceNm(group.Position, threat.Position);
            double bearing = GeoPoint.BearingDeg(group.Position, threat.Position);
            string why = $"{(threat.Identified ? $"the {threat.Name}" : threat.Kind == TrackKind.Air ? "an air contact" : "a surface contact")} {off:0} nm off on {bearing:000}";
            // ((Package L2) Toward the most dangerous axis its side knows (ThreatAxes), not merely the nearest contact.)
            if (ThreatAxes.Air(picture, d, group.Position).FirstOrDefault() is ThreatAxis axis)
                (off, bearing, why) = (axis.Nm, axis.Bearing, $"{axis.What}, the most dangerous axis it knows ({axis.Bearing:000})");
            if (off < DecoyClearFactor * d.DecoyNm)
                return null;
            UnitPicture picket = pickets.FirstOrDefault(u => u.Tag == memory.DecoyTag) ?? pickets.First();
            return (picket, bearing, Math.Min(d.DecoyNm, DecoyThreatShare * off), why);
        }

        // A group's posture from its plan, before the commander has decided anything: an attack searches (its plan's way and box), a
        // hold or an escort holds, the others (in transit, leaving unhurried) sail on.
        public static Posture Baseline(GroupPicture group) =>
            group.Intent == BattleIntent.Attack ? Posture.Search
            : group.Intent == BattleIntent.Hold || group.Intent == BattleIntent.Escort ? Posture.Hold
            : Posture.Transit;

        // An attack or a charge: there to fight.
        private static bool Business(GroupPicture group) => group.Intent == BattleIntent.Attack || group.Charges;

        // What a look decides for a group: its posture, target, the point it is sent to and at what speed, and why.
        private sealed class Decision
        {
            public Posture To;
            public ContactPicture Target;
            public GeoPoint? Aim;
            public int Telegraph;
            public string Reason;
            // Leaving for good; or a change the dwell doesn't hold (an emergency, overwhelming odds).
            public bool Final, Urgent;
            public List<GeoPoint> Threats = new List<GeoPoint>();
            // ((Package I) The factor its campaign value put on its thresholds at this look, and why (null: none weighed).)
            public double? Risk;
            public string RiskWhy;
            // ((Package J) Waiting for darkness (missile boats of a night-attack doctrine): told once a group, whatever its posture.)
            public bool NightWait;
            // ((Package L2) A landing or a convoy turning home: its way out to its side's nearest port whatever its doctrine (BattleRoutes:
            // when that isn't toward the threats).)
            public bool Home;
            // ((Allied battle AI, package 3) Join me: its aim already taken round his ships (Cleared: Keep's station); a
            // way round them, given again once its aim moves FineReaimNm (Fine: the steps round a circle are shorter than ReaimNm).)
            public bool Cleared, Fine;
            // (A line for the log (Plan: a GroupNote).)
            public string Note;
        }

        public const double FineReaimNm = 0.5;

        // ((Package I) A decision weighed against `against`: its campaign value's factor and why kept on it for the log (Carry).)
        private static Decision Weighed(Decision decision, (double Factor, string Why) risk)
        {
            decision.Risk = risk.Factor;
            decision.RiskWhy = risk.Why;
            return decision;
        }

        private static Decision Decide(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, Dictionary<int, Decision> decided)
        {
            Posture current = memory.Posture ?? Baseline(group);
            // ((Allied battle AI, package 3) Back on its own judgement from a request that sent it away (Withdraw): weighed afresh on its
            // campaign orders, not kept leaving for want of something to turn back for.)
            if (group.Request?.Kind == AllyRequestKind.OwnJudgement && current == Posture.Withdraw && !memory.Final)
                current = Baseline(group);
            double ownReach = BattleOdds.Reach(group);
            // 1. Emergencies.
            if (memory.Final)
                return Leave(picture, d, group, "keeps leaving", final: true);
            // ((Package I) Its carrier or amphibious ship heavily damaged in this battle (Detachments): the whole group covers it home.)
            if (memory.Covers != null)
                return Leave(picture, d, group, $"covers {memory.Covers}, home: the whole group leaves with it", final: true);
            // (Damage taken in this battle, a ship sunk counting whole: not what it came in with.)
            if (group.Damage >= d.DamageWithdraw - 1e-9)
                return Leave(picture, d, group, $"damaged: {group.Damage:P0} of its ships lost or knocked out in this battle{(group.Lost > 0 ? $" ({group.Lost} sunk)" : "")} (its doctrine leaves at {d.DamageWithdraw:P0})",
                             final: true);
            // ((Package L2) A landing or a convoy: its objective's posture (never attacking; its escorts' missiles spent don't turn it home).)
            if (group.Objective != null && (group.Landing || group.Convoy))
                return Objective(picture, d, group, memory, all, current);
            if (BattleOdds.MissilesLeft(group) is double missiles && missiles <= d.MissilesWithdraw + 1e-9)
                return Leave(picture, d, group, $"its anti-ship missiles spent: {missiles:P0} left (its doctrine leaves at {d.MissilesWithdraw:P0})", final: true);
            // ((Allied battle AI, package 3) A request of the player's it took, after its emergencies (a landing's or a convoy's above
            // keeps its own posture: its request changes only its salvos and strikes).)
            if (group.Request != null && Requested(picture, d, group, memory, all, ownReach) is Decision asked)
                return asked;
            // 2. No business fighting.
            if (group.Intent == BattleIntent.Withdraw)
            {
                // (As the classic trigger: any of ours on its side's table, a weapon on its way, or damage taken in the battle.)
                int known = picture.Contacts.Count(c => c.AgeMinutes <= d.StaleMinutes);
                bool hit = group.Hit;
                if (known > 0 || group.UnderAttack || hit)
                    return Leave(picture, d, group, $"{WhyText(group.Why)}: {(group.UnderAttack ? "under attack" : hit ? "hit" : $"its side knows of {picture.TheOthers} ({known} contact{(known == 1 ? "" : "s")})")}", final: true);
                return Keep(group, Posture.Transit, "on its way out, its side knowing of nothing", memory: memory);
            }
            Func<GroupPicture, bool> leaving = g => all.Of(g.Id).Posture == Posture.Withdraw;
            // ((Package H) Its partners in the side plan add to its odds within SupportRoleNm (BattleOdds.Ours).)
            Func<GroupPicture, bool> partner = g => SidePlan.Together(all, group.Id, g.Id);
            // (A main effort counts its supports already closing on the target, within twice SupportRoleNm: they are coming.)
            Func<GroupPicture, bool> coming = g => SidePlan.Coming(all, d, group, g);
            RoleMemory role = all.Side.Of(group.Id);
            PairMemory pair = all.Side.PairOf(group.Id);
            // ((Package H) A pair's partner in company takes its lead's decision of this look (its lead decided before it: SidePlan.Rank).)
            if (pair != null && pair.Follower == group.Id && pair.Joined && decided.TryGetValue(pair.Lead, out Decision led) && picture.Group(pair.Lead) is GroupPicture lead)
                return Follow(picture, d, group, lead, led, memory);
            List<ContactPicture> threats = BattleOdds.Threats(picture, d, group);
            // ((Package H) Concentrating: to the pair's rendezvous while nothing can reach it (else it weighs the fight, its partner counted).)
            if (pair != null && !pair.Joined && threats.Count == 0)
            {
                string other = pair.Lead == group.Id ? pair.FollowerName : pair.LeadName;
                double off = GeoPoint.DistanceNm(group.Position, pair.Rendezvous);
                return new Decision
                {
                    To = Posture.Hold, Aim = pair.Rendezvous, Telegraph = off > ArrivedNm ? BattleOrders.AheadFull : BattleOrders.AheadStandard,
                    Reason = $"concentrates with {other} before it engages: to their rendezvous, {off:0} nm off{(off <= ArrivedNm ? ", waiting for it" : "")}",
                };
            }
            // ((Package H) The decoy: it shows itself on its feint point, radiating (Carry), accepting lower odds (it never closes), and leaves
            // early: under attack, hit, or something able to reach it at less than its CloseOdds; its feint spent for the battle.)
            // (Its feint over once its side's salvo on the target is away or the main effort it serves has left (or is no
            // longer the main effort): spent, it is decided as any group from here (its role ends at the next look).)
            if (role.Role == GroupRole.Decoy && !role.FeintSpent)
            {
                ContactPicture aimed = SidePlan.Target(picture, all);
                // (A salvo since it took the role, not one before.)
                bool salvo = aimed != null && all.SalvoCount.TryGetValue(aimed.Key, out int salvos) && salvos > role.SalvosAtStart;
                bool left = role.Of != all.Side.MainEffort || role.Of is int served && all.Of(served).Posture == Posture.Withdraw;
                if (salvo || left)
                {
                    role.FeintSpent = true;
                    role.SpentWhy = salvo ? "its feint over: its side's salvo is away" : "its feint over: the main effort it drew fire for has left";
                }
            }
            if (role.Role == GroupRole.Decoy && !role.FeintSpent && role.Post is GeoPoint feint)
            {
                BattleOdds.Weighed against = BattleOdds.Odds(picture, d, group, threats, leaving, partner);
                if (group.UnderAttack || group.Hit || threats.Count > 0 && against.Odds < d.CloseOdds)
                {
                    role.FeintSpent = true;
                    role.SpentWhy = "its feint done, it left early";
                    return Leave(picture, d, group, $"its feint done, it leaves early: {(group.UnderAttack ? "under attack" : group.Hit ? "hit" : $"odds {against.Odds:0.00} against what can reach it")}",
                                 final: group.Hit, urgent: true);
                }
                double off = GeoPoint.DistanceNm(group.Position, feint);
                ContactPicture shown = SidePlan.Target(picture, all);
                return new Decision
                {
                    To = Posture.Hold, Aim = feint, Target = shown, Telegraph = off > 10 ? BattleOrders.AheadFull : BattleOrders.AheadStandard,
                    Reason = $"feints: shows itself {(shown == null ? 0 : GeoPoint.DistanceNm(feint, shown.Position)):0} nm from {(shown == null ? "the target" : Force(shown, default))} "
                             + $"on another axis, radiating, to draw the enemy's CAP and strikes ({off:0} nm to go)",
                };
            }
            // ((Package H) A screen: between its high-value group and the threat, never leaving its post for the odds (Screen).)
            if (role.Role == GroupRole.Screen && role.Post is GeoPoint post)
                return Screen(picture, d, group, memory, current, role, post, ownReach, threats, leaving, partner);
            ContactPicture target = BestTarget(picture, d, group, memory, ownReach);
            // ((Package H) The main effort and its supports go for the side's priority target (a target of opportunity already in its own
            // weapons' reach still allowed).)
            if ((role.Role == GroupRole.MainEffort || role.Role == GroupRole.Support) && SidePlan.Target(picture, all) is ContactPicture planned
                && MayGoFor(d, group, planned, ownReach) && (target == null || GeoPoint.DistanceNm(group.Position, target.Position) > ownReach))
                target = planned;
            // 4. A target.
            if (target != null)
            {
                List<ContactPicture> cluster = BattleOdds.Cluster(picture, d, target);
                BattleOdds.Weighed weighed = BattleOdds.Odds(picture, d, group, cluster.Concat(threats), leaving, partner, coming);
                // ((Package I) Its thresholds weighed by what it is worth against what it would fight, and by its task (CampaignValue).)
                var risk = CampaignValue.Risk(picture, d, group, cluster.Concat(threats));
                return Weighed(Weigh(picture, d, group, memory, all, current, target, weighed, ownReach, threats.Count > 0, role, risk.Factor), risk);
            }
            // 5. None: what can reach it, a lost target, or its task.
            if (threats.Count > 0 && group.Intent != BattleIntent.Escort)
            {
                ContactPicture nearest = threats.OrderBy(c => GeoPoint.DistanceNm(c.Position, group.Position)).First();
                BattleOdds.Weighed weighed = BattleOdds.Odds(picture, d, group, threats, leaving, partner, coming);
                // ((Package I) Weighed by its campaign value and task, as against a target.)
                var risk = CampaignValue.Risk(picture, d, group, threats);
                double leave = CampaignValue.Leave(d.WithdrawOdds, risk.Factor) + (current == Posture.Withdraw ? d.Hysteresis : 0);
                string against = $"{Force(nearest, weighed)}, which can reach it ({weighed.TheirReachNm:0} nm) and is beyond its own reach for a target";
                if (weighed.Odds < leave)
                    return Weighed(Leave(picture, d, group, $"odds {weighed.Odds:0.00} against {against}, below {leave:0.00}",
                                         urgent: weighed.Odds < CampaignValue.Leave(d.WithdrawOdds, risk.Factor) / 2), risk);
                // (Strong enough to close on it: no reason to open the range; its own weapons fire when it comes in range.)
                if (weighed.Odds >= d.CloseOdds * risk.Factor)
                    return Weighed(Keep(group, Baseline(group), $"keeps its task: odds {weighed.Odds:0.00} against {against}", memory: memory), risk);
                return Weighed(StandOff(d, group, nearest, weighed, ownReach, $"odds {weighed.Odds:0.00} against {against}"), risk);
            }
            // ((Package D) A hunt of the ASW commander's (AswCommander.Hunts, at this look before this): to its datum, sonars on near it.)
            if (all.Asw.HuntOf(group.Id) is HuntMemory hunt)
                return Hunt(picture, d, group, hunt, all.Asw.GroupHunts[group.Id].Aim);
            // (The 0.23 rule, kept for a side whose ASW commander doesn't run (its lever failed; not package D's): a
            // blockade, a hunt or a port's approaches charges a submarine its side has classified within ChargeReachNm of where it holds, as
            // the classic charge (BattleOrders.ChargeTarget: "our ships or submarines"), at its telegraph, on where its table has it; no odds.)
            if (!all.Asw.Ran && group.Charges && Submarine(picture, d, group) is ContactPicture boat)
                return new Decision
                {
                    To = Posture.Close, Target = boat, Aim = AimAt(group, boat, 0), Telegraph = BattleOrders.ChargeTelegraph,
                    Reason = $"charges the submarine contact {GeoPoint.DistanceNm(group.Position, boat.Position):0} nm off, within {BattleOrders.ChargeReachNm:0} nm of where it holds "
                             + "(the classic charge; submarines aren't weighed before package D)",
                };
            if (Business(group) && memory.TargetAt is GeoPoint lost && picture.Minutes - memory.TargetSeen <= d.SearchMinutes
                && (current == Posture.Close || current == Posture.StandOff || current == Posture.Shadow || current == Posture.Search && memory.Aim != null))
                return new Decision
                {
                    To = Posture.Search, Aim = lost, Telegraph = BattleOrders.AheadFull,
                    Reason = $"its target lost {picture.Minutes - memory.TargetSeen:0} min ago: searches where it was last seen, for {d.SearchMinutes:0} min at most",
                };
            if (current == Posture.Withdraw)
                return Leave(picture, d, group, "keeps leaving: nothing known to turn back for");
            return Keep(group, Baseline(group), current == Baseline(group) && memory.Aim == null ? "its task" : "back to its task: no target known", memory: memory);
        }

        // A target weighed (4.).
        private static Decision Weigh(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, Posture current, ContactPicture target,
            BattleOdds.Weighed weighed, double ownReach, bool reachable, RoleMemory role, double risk = 1)
        {
            double odds = weighed.Odds;
            bool business = Business(group);
            bool sameTarget = memory.TargetKey == target.Key;
            // ((Package I) Its thresholds, and their hysteresis, times its campaign value's factor (CampaignValue.Risk);
            // leaving never above even odds for its value (CampaignValue.Leave).)
            double need = ((business ? d.CloseOdds : d.OpportunityOdds) - (current == Posture.Close && sameTarget ? d.Hysteresis : 0)) * risk;
            double leave = CampaignValue.Leave(d.WithdrawOdds, risk) + (current == Posture.Withdraw ? d.Hysteresis : 0);
            string against = Force(target, weighed);
            if (group.Intent == BattleIntent.Escort)
            {
                if (odds >= need && ownReach > 0)
                    return Close(d, group, target, ownReach, weighed.TheirReachNm, $"odds {odds:0.00} against {against} (it goes for one at {need:0.00})", leashed: true);
                return Keep(group, Posture.Hold, $"stays with {(group.JoinsFlagship ? "the player's flagship" : "its convoy")}: odds {odds:0.00} against {against}, short of {need:0.00}", target, memory);
            }
            // ((Package E) The missile-boat dash: before the odds' stand-off and leaving, at its own DashOdds (kept down to DashOdds less the
            // hysteresis once dashing at the same target).)
            double dashAt = d.DashOdds - (current == Posture.Close && sameTarget && memory.Dashing ? d.Hysteresis : 0);
            // ((Package J, weather and night) No dash in a sea above the doctrine's SmallCraftMaxSeaState (the boats slow and can't hold a
            // firing solution); and, not yet dashing, unseen, with darkness due within its NightWaitMinutes, the boats lie in wait for it.)
            bool rough = picture.Weather.SeaState > d.SmallCraftMaxSeaState;
            if (!rough && Dashes(d, group) is double homeNm && BattleOdds.Reach(group, missilesOnly: true) is double missiles && missiles > 0 && odds >= dashAt)
            {
                if (!memory.Dashing && Darkness.WaitFor(picture, d) is double dark && Darkness.Unseen(picture, group.Units.Select(u => u.Position), group.UnderAttack || group.Hit))
                {
                    Decision wait = Keep(group, Posture.Hold, $"missile boats {homeNm:0} nm from home lie in wait for darkness in {dark:0} min (odds {odds:0.00} against {against}; {d.Name} attacks at night, "
                                                              + $"unseen, when it comes within {d.NightWaitMinutes:0} min)", target, memory);
                    wait.NightWait = true;
                    return wait;
                }
                memory.Dashing = true;
                return Dash(d, group, target, missiles, homeNm, $"odds {odds:0.00} against {against} (it dashes at {d.DashOdds:0.00})"
                                                                  + (picture.Night && d.NightAttack ? "; under cover of darkness" : ""));
            }
            memory.Dashing = false;
            // (Leaving for the odds, it keeps leaving out of their reach until the odds turn: else it would sail back in and leave again.)
            if (odds < leave && (reachable || business || current == Posture.Withdraw))
                return Leave(picture, d, group, $"odds {odds:0.00} against {against}, below {leave:0.00}", urgent: odds < CampaignValue.Leave(d.WithdrawOdds, risk) / 2, target: target);
            if (odds >= need && ownReach > 0)
            {
                string why = $"odds {odds:0.00} against {against} (it closes at {need:0.00})";
                // ((Package H) A support on the side's target (not on a target of opportunity in its own reach, as any
                // group's) closes with its main effort: behind or abreast of it while the main effort is still short of its firing range
                // (SupportFloor), then in to its own range; at flank once SupportLagNm behind. (No deadlock) While its
                // main effort isn't closing, it waits (out of reach, or on its task) only if it needs the main effort's strength for its odds;
                // strong enough without it, it closes and takes the main effort over (SideMemory.TakeOver: the side plan's at the next look).)
                if (role.Role == GroupRole.Support && target.Key == all.Side.TargetKey && role.Of is int of && of != group.Id && picture.Group(of) is GroupPicture main && main.Leader != null)
                {
                    GroupMemory led = all.Of(main.Id);
                    // (Not held by the dwell either way: its main effort's own dwell governs, else a support closing would go on alone.)
                    if (led.Posture != Posture.Close || led.TargetKey != target.Key)
                    {
                        bool counted = GeoPoint.DistanceNm(main.Position, group.Position) <= Math.Max(d.SupportNm, d.SupportRoleNm) + 1e-9 && led.Posture != Posture.Withdraw;
                        double alone = (weighed.Ours - (counted ? BattleOdds.Strength(main) : 0)) / Math.Max(BattleOdds.LeastStrength, weighed.Theirs);
                        if (alone >= need - 1e-9)
                        {
                            all.Side.TakeOver = group.Id;
                            Decision takes = Close(d, group, target, ownReach, weighed.TheirReachNm,
                                                   $"{why}, {alone:0.00} without {main.Name}, which isn't closing: it takes the main effort over");
                            takes.Urgent = true;
                            return takes;
                        }
                        Decision waits = business || reachable
                            ? StandOff(d, group, target, weighed, ownReach, $"{why} with {main.Name}, {alone:0.00} without it, and it isn't closing on it yet: it waits")
                            : Keep(group, Baseline(group), $"keeps its task: {why} with {main.Name}, {alone:0.00} without it, and it isn't closing on it yet", target, memory);
                        waits.Urgent = true;
                        return waits;
                    }
                    double ahead = GeoPoint.DistanceNm(main.Position, target.Position), floor = SupportFloor(d, main, target);
                    Decision behind = Close(d, group, target, ownReach, weighed.TheirReachNm,
                                            floor > 0 ? $"{why}, with {main.Name} ({ahead:0} nm from it): behind or abreast of it till it is in its firing range"
                                                : $"{why}, with {main.Name} in its firing range ({ahead:0} nm from it): in to its own",
                                            floorNm: floor);
                    behind.Urgent = true;
                    if (GeoPoint.DistanceNm(group.Position, target.Position) > ahead + SidePlan.SupportLagNm)
                        behind.Telegraph = Flank;
                    return behind;
                }
                return Close(d, group, target, ownReach, weighed.TheirReachNm, why);
            }
            if (business || reachable)
            {
                if (ownReach > weighed.TheirReachNm + d.StandOffMarginNm)
                    return StandOff(d, group, target, weighed, ownReach, $"odds {odds:0.00} against {against}, short of {need:0.00}");
                if (!target.Identified)
                    return Shadow(d, group, target, $"odds {odds:0.00} against an unidentified contact: shadows it to identify it");
                if (d.Shadows && business)
                    return Shadow(d, group, target, $"odds {odds:0.00} against {against}, which out-ranges it: trails it as a tattletale");
                return StandOff(d, group, target, weighed, ownReach, $"odds {odds:0.00} against {against}, short of {need:0.00}");
            }
            return Keep(group, Baseline(group), $"keeps its task: odds {odds:0.00} against {against}, short of {need:0.00} for a target of opportunity", target, memory);
        }

        // ((Package E: the missile-boat dash: small missile boats near home close at flank whatever
        // the range gap when odds >= 1, fire everything, run home) Whether a group dashes: its doctrine's MissileBoatDash, a holding group
        // (on station, in ambush, a blockade) of small missile boats only (UnitPicture.SmallCraft), within DashHomeNm of a port of its side;
        // how far from it (null: it doesn't).
        private static double? Dashes(Doctrine d, GroupPicture group)
        {
            if (!d.MissileBoatDash || group.Intent != BattleIntent.Hold || group.Units.Count == 0 || !group.Units.All(u => u.SmallCraft) || !(group.Home is GeoPoint home))
                return null;
            double nm = GeoPoint.DistanceNm(group.Position, home);
            return nm <= d.DashHomeNm + 1e-9 ? nm : (double?)null;
        }

        // The dash: straight in at flank to its doctrine's CloseFraction of its missiles' reach (holding the range when already nearer), not
        // held by the dwell; no stand-off for a longer-ranged enemy. Its salvo fires everything it has (its doctrine keeps no reserve), its
        // missiles spent send it home (MissilesWithdraw, falling back home).
        private static Decision Dash(Doctrine d, GroupPicture group, ContactPicture target, double missilesNm, double homeNm, string why)
        {
            double now = GeoPoint.DistanceNm(group.Position, target.Position);
            double keep = Math.Min(now, Math.Max(CloseLeastNm, missilesNm * d.CloseFraction));
            return new Decision
            {
                To = Posture.Close, Target = target, Aim = AimAt(group, target, keep), Telegraph = Flank, Urgent = true,
                Reason = $"{why}: missile boats {homeNm:0} nm from home dash in at flank to {keep:0} nm, whatever the enemy's reach, to fire everything and run home",
            };
        }

        // ((Package H, the side plan: a screen) Between its high-value group and the threat, at its post (SidePlan: ScreenNm out toward the
        // threat, re-aimed as the group sails): it goes for a target within the doctrine's ScreenLeashNm of its post and its own reach, at
        // CloseOdds (less the hysteresis while closing on it), its aim kept within ScreenLeashNm of its post; else it holds its post. As an
        // escort, it never leaves for the odds (its emergencies, damage and missiles spent, still send it home).
        private static Decision Screen(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, Posture current, RoleMemory role, GeoPoint post, double ownReach,
            List<ContactPicture> threats, Func<GroupPicture, bool> leaving, Func<GroupPicture, bool> partner)
        {
            string guards = (role.Of is int of ? picture.Group(of)?.Name : null) ?? "its high-value group";
            ContactPicture best = null;
            double bestScore = 0;
            foreach (ContactPicture contact in BattleOdds.Targets(picture, d))
            {
                if (GeoPoint.DistanceNm(post, contact.Position) > d.ScreenLeashNm + ownReach + 1e-9)
                    continue;
                double score = d.PriorityOf(picture, contact) / (1 + GeoPoint.DistanceNm(group.Position, contact.Position) / DistanceScaleNm) * (contact.Key == memory.TargetKey ? StickFactor : 1);
                if (best == null || score > bestScore)
                    (best, bestScore) = (contact, score);
            }
            string short_ = "";
            if (best != null && ownReach > 0)
            {
                List<ContactPicture> against = BattleOdds.Cluster(picture, d, best).Concat(threats).ToList();
                BattleOdds.Weighed weighed = BattleOdds.Odds(picture, d, group, against, leaving, partner);
                // ((Package I) Weighed by its campaign value and task.)
                var risk = CampaignValue.Risk(picture, d, group, against);
                double need = (d.CloseOdds - (current == Posture.Close && memory.TargetKey == best.Key ? d.Hysteresis : 0)) * risk.Factor;
                if (weighed.Odds >= need)
                    return Weighed(Close(d, group, best, ownReach, weighed.TheirReachNm, $"screens {guards}: odds {weighed.Odds:0.00} against {Force(best, weighed)} (it goes for one at {need:0.00})",
                                         leashAt: post, leashNm: d.ScreenLeashNm), risk);
                short_ = $"; odds {weighed.Odds:0.00} against {Force(best, weighed)}, short of {need:0.00}";
            }
            double off = GeoPoint.DistanceNm(group.Position, post);
            return new Decision
            {
                To = Posture.Hold, Aim = post, Target = best, Telegraph = off > 5 ? BattleOrders.AheadFull : BattleOrders.AheadStandard,
                Reason = $"screens {guards}: on its post between it and the threat, {off:0} nm off, never leaving it for the odds{short_}",
            };
        }

        // ((Allied battle AI, package 3) What a request of the player's the group took does to its posture
        // (AllyRequests.Apply has put the request, and what it changes of the group, on the picture); null: its own judgement goes on
        // (Own judgement; an Attack this whose contact its group may not go for itself: an escort's beyond its leash, its salvos and
        // its decks' strikes still put on it first: SalvoPlanner.Shooters, AirCommander.Strike).
        // - Hold back: out of the reach of whatever can reach it (StandOff from the nearest of them, out of the longest reach of them all:
        //   TheirReachNm and the doctrine's margin), else where it was once nothing could (AllyRequest.HoldAt), at Ahead Slow; never held
        //   by the dwell. Its fire is weapons tight: no salvo of its own (SalvoPlanner.Shooters), its decks' CAP and AEW alone
        //   (AllyRequests.HeldBackDecks), its ships' own fire only at what threatens them (the Game layer).
        // - Withdraw: away from the enemy (Leave), not for good (Own judgement brings it back); never held by the dwell.
        // - Join me: an escort of his flagship (Escort intent, its station GuardAt): a target within its leash of the station is weighed as
        //   a convoy's escort weighs one (Weigh: closes leashed at its doctrine's odds, else stays), else it keeps its station (Keep).
        // - Attack this: the contact is its target, weighed as an attack's (Weigh: closes, stands off, shadows or leaves by its
        //   doctrine's odds), an escort's within its leash.
        private static Decision Requested(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, double ownReach)
        {
            AllyRequest asked = group.Request;
            Func<GroupPicture, bool> leaving = g => all.Of(g.Id).Posture == Posture.Withdraw;
            Posture current = memory.Posture ?? Baseline(group);
            Decision Weighs(ContactPicture target)
            {
                List<ContactPicture> threats = BattleOdds.Threats(picture, d, group);
                List<ContactPicture> against = BattleOdds.Cluster(picture, d, target).Concat(threats).ToList();
                var risk = CampaignValue.Risk(picture, d, group, against);
                return Weighed(Weigh(picture, d, group, memory, all, current, target, BattleOdds.Odds(picture, d, group, against, leaving), ownReach, threats.Count > 0,
                                     all.Side.Of(group.Id), risk.Factor), risk);
            }
            switch (asked.Kind)
            {
                case AllyRequestKind.HoldBack:
                {
                    List<ContactPicture> threats = BattleOdds.Threats(picture, d, group);
                    if (threats.Count > 0)
                    {
                        ContactPicture nearest = threats.OrderBy(c => GeoPoint.DistanceNm(c.Position, group.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).First();
                        asked.HoldAt = null;
                        Decision stand = StandOff(d, group, nearest, BattleOdds.Odds(picture, d, group, threats, leaving), ownReach,
                                                  "holds back, as the player asked: weapons tight, out of the enemy's reach");
                        stand.Urgent = true;
                        return stand;
                    }
                    asked.HoldAt ??= group.Position;
                    double off = GeoPoint.DistanceNm(group.Position, asked.HoldAt.Value);
                    return new Decision
                    {
                        To = Posture.Hold, Aim = asked.HoldAt, Telegraph = off > ArrivedNm ? BattleOrders.AheadStandard : BattleOrders.AheadSlow, Urgent = true,
                        Reason = $"holds back, as the player asked: weapons tight, nothing able to reach it; holds where it was ({off:0} nm off)",
                    };
                }
                case AllyRequestKind.Withdraw:
                    return Leave(picture, d, group, "withdraws, as the player asked", urgent: true);
                case AllyRequestKind.JoinMe:
                {
                    // (Never held by the dwell (its station moves with her), and every aim of it taken round his ships:
                    // Keep's station in his frame, a target's (Weigh: closing leashed) where his ships are now (AllyRequests.AroundHim).)
                    ContactPicture target = BestTarget(picture, d, group, memory, ownReach);
                    Decision decision = target == null ? Keep(group, Posture.Hold, "screens the player's flagship, as he asked", memory: memory) : Weighs(target);
                    if (target != null)
                        decision.Reason = $"screens the player's flagship, as he asked: {decision.Reason}";
                    if (!decision.Cleared && decision.Aim is GeoPoint aim && AllyRequests.AroundHim(group.Position, aim, group.KeepOut, group.GuardCourseDeg) is JoinLeg way
                        && (way.Round || way.Blocked))
                    {
                        decision.Aim = way.Next;
                        decision.Fine = true;
                        decision.Telegraph = BattleOrders.AheadFull;
                        decision.Reason += $"; round his formation, {AllyRequests.JoinClearNm + AllyRequests.JoinPassNm:0.0} nm clear of his ships";
                    }
                    decision.Urgent = true;
                    return decision;
                }
                case AllyRequestKind.Attack:
                {
                    ContactPicture target = BattleOdds.Targets(picture, d).FirstOrDefault(c => c.Key == asked.TargetKey);
                    if (target == null || group.Intent == BattleIntent.Escort && !MayGoFor(d, group, target, ownReach))
                        return null;
                    Decision weighed = Weighs(target);
                    weighed.Reason = $"attacks {(target.Identified ? $"the {target.Name}" : "a surface contact (unidentified)")}, as the player asked: {weighed.Reason}";
                    return weighed;
                }
                default:
                    return null;
            }
        }

        // ((Package H, the side plan: concentration) A pair's partner in company: its lead's decision of this look, its aim PairStationNm off
        // the lead's on the side it is (leaving with it; a lead on its plan's way: station kept on it, aimed FollowLeadMinutes ahead on its
        // course, at Ahead Full once twice its station's distance off it, else at the telegraph matching its lead's speed). Not held by the
        // dwell: its lead's own decision was.
        private static Decision Follow(BattlePicture picture, Doctrine d, GroupPicture group, GroupPicture lead, Decision led, GroupMemory memory)
        {
            string with = $"in company with {lead.Name}";
            if (led.To == Posture.Withdraw)
                return Leave(picture, d, group, $"{with}, which leaves: {led.Reason}", urgent: true);
            UnitPicture l = lead.Leader;
            double apart = GeoPoint.DistanceNm(lead.Position, group.Position);
            double side = apart >= 0.1 ? GeoPoint.BearingDeg(lead.Position, group.Position) : (l.CourseDeg + 90) % 360;
            if (led.Aim is GeoPoint aim && led.To != Posture.Hunt)
                return new Decision
                {
                    To = led.To, Target = led.Target, Aim = GeoPoint.Offset(aim, side, SidePlan.PairStationNm), Telegraph = led.Telegraph, Urgent = true,
                    Reason = $"{with}: {led.Reason}",
                };
            GeoPoint ahead = l.SpeedKn > 0.5 ? GeoPoint.Offset(lead.Position, l.CourseDeg, l.SpeedKn * SidePlan.FollowLeadMinutes / 60) : lead.Position;
            double off = GeoPoint.DistanceNm(group.Position, GeoPoint.Offset(lead.Position, side, SidePlan.PairStationNm));
            double share = l.SpeedKn / Math.Max(1, group.SpeedKn);
            int matched = share < 0.3 ? BattleOrders.AheadSlow : share < 0.5 ? BattleOrders.AheadHalf : share < 0.75 ? BattleOrders.AheadStandard : BattleOrders.AheadFull;
            int telegraph = off > 2 * SidePlan.PairStationNm ? BattleOrders.AheadFull : off < 1.5 * SidePlan.PairStationNm ? matched : memory.Telegraph ?? matched;
            return new Decision
            {
                To = Posture.Hold, Target = led.Target, Aim = GeoPoint.Offset(ahead, side, SidePlan.PairStationNm), Telegraph = telegraph, Urgent = true,
                Reason = $"{with}, keeping station {SidePlan.PairStationNm:0} nm off it ({off:0.0} nm off its station now)",
            };
        }

        // Its task (its plan's posture). An escort group holding with its convoy farther than the convoy's leash sails for where the convoy
        // is now, at Ahead Full (its plan's racetrack is where the convoy started).
        // (Where the convoy will be when it gets there: led along its course, LeadMinutes at most, re-aimed as it
        // goes: MoveOrder's re-aim.)
        // ((Allied battle AI, package 4) `memory`: the group's, for the telegraph it was last given (Join me's band).)
        private static Decision Keep(GroupPicture group, Posture posture, string reason, ContactPicture target = null, GroupMemory memory = null)
        {
            // ((Allied battle AI, package 3) A group the player asked to join him keeps its station on his flagship (AllyRequests.Apply:
            // GuardAt, on her quarter, clear of his formation), aimed where the station will be (FollowLeadMinutes ahead on her course;
            // farther off, the time it takes to get there, LeadMinutes at most): at Ahead Full more than JoinStationNm off it, else at the
            // telegraph matching her speed, as a pair's partner keeps station on its lead (Follow).)
            // (Its way there in his frame (AllyRequests.AroundHim: his ships where they are now, the station where it is
            // now): a leg that would come within JoinClearNm of his ships goes round them on its own side of his course, at Ahead Full,
            // the point round them led along her course for the minutes it takes.)
            // (Round ALL of his formation (JoinWay); a station no push could clear of his ships held short of, at
            // the nearest clear point to it (JoinLeg.Blocked: told once a spell in the log, Decision.Note).)
            if (group.JoinsFlagship && posture == Posture.Hold && group.GuardAt is GeoPoint station)
            {
                JoinLeg way = AllyRequests.AroundHim(group.Position, station, group.KeepOut, group.GuardCourseDeg);
                double off = GeoPoint.DistanceNm(group.Position, way.Goal);
                // (Off its station by more than JoinSlackNm: Ahead Full to close it (at her own speed it would only
                // keep the distance it is astern of it, never close it).)
                // ((Allied battle AI, package 4) A band, not a line: Ahead Full beyond JoinFullNm, her speed's within
                // JoinSlackNm, between the two the telegraph it had (Ahead Full if it had it), so that a group hovering near 1 nm keeps one.)
                bool far = way.Round || off > AllyRequests.JoinFullNm || off > AllyRequests.JoinSlackNm && memory?.Telegraph == BattleOrders.AheadFull;
                // (Led by the speed of the telegraph it is given: Ahead Full, its best (GroupPicture.SpeedKn: the
                // slowest of its ships' best speeds), whatever speed it is read at now; on station, hers (FollowLeadMinutes).)
                double minutes = far ? Math.Min(LeadMinutes, GeoPoint.DistanceNm(group.Position, way.Next) / Math.Max(5, group.SpeedKn) * 60) : SidePlan.FollowLeadMinutes;
                GeoPoint aim = group.GuardSpeedKn > 0.5 ? GeoPoint.Offset(way.Next, group.GuardCourseDeg, group.GuardSpeedKn * minutes / 60) : way.Next;
                double share = group.GuardSpeedKn / Math.Max(1, group.SpeedKn);
                int matched = share < 0.3 ? BattleOrders.AheadSlow : share < 0.5 ? BattleOrders.AheadHalf : share < 0.75 ? BattleOrders.AheadStandard : BattleOrders.AheadFull;
                string note = null;
                if (group.Request is AllyRequest asked && asked.Blocked != way.Blocked)
                {
                    asked.Blocked = way.Blocked;
                    if (way.Blocked)
                        note = way.NoWay ? $"no way round his formation to its station on {group.JoinName ?? "his flagship"}: it holds where it is"
                            : $"its station on {group.JoinName ?? "his flagship"} cannot be cleared of his ships: it holds at the nearest clear point to it";
                }
                return new Decision
                {
                    To = posture, Target = target, Aim = aim, Telegraph = far ? BattleOrders.AheadFull : matched, Cleared = true, Fine = way.Round, Note = note,
                    Reason = $"{reason}; its station on the quarter of {group.JoinName ?? "his flagship"}, {off:0.0} nm off it"
                             + (way.Round ? $"; round his formation, {AllyRequests.JoinClearNm + AllyRequests.JoinPassNm:0.0} nm clear of his ships" : "")
                             + (way.NoWay ? "; no way round his formation: holds where it is" : way.Blocked ? "; held short of it, at the nearest point clear of his ships" : ""),
                };
            }
            if (group.Intent == BattleIntent.Escort && posture == Posture.Hold && group.GuardAt is GeoPoint convoy && GeoPoint.DistanceNm(group.Position, convoy) > ConvoyHelm.LeashNm)
            {
                double nm = GeoPoint.DistanceNm(group.Position, convoy), minutes = Math.Min(LeadMinutes, nm / Math.Max(5, group.SpeedKn) * 60);
                GeoPoint ahead = group.GuardSpeedKn > 0.5 ? GeoPoint.Offset(convoy, group.GuardCourseDeg, group.GuardSpeedKn * minutes / 60) : convoy;
                return new Decision { To = posture, Target = target, Aim = ahead, Telegraph = BattleOrders.AheadFull, Reason = $"{reason}; back to its convoy, {nm:0} nm off" };
            }
            return new Decision { To = posture, Target = target, Telegraph = group.PlanTelegraph, Reason = reason };
        }

        // To CloseFraction of its own reach from the target; already nearer, it holds the range (it never opens it to "close"), but opens
        // to just outside the enemy's reach when it out-ranges the enemy and is inside that reach (before this, a carrier group 60 nm
        // off was sent out to 240 nm at Ahead Full).
        // ((Package H) How near the target a support may close: no nearer than SupportAbreastNm inside its main effort's
        // range while the main effort is still short of its own firing range (its CloseFraction of its reach, ArrivedNm's slack); 0 once it is
        // there, so that a shorter-ranged support (a Sovremenny behind a Granit-armed Kirov holding 200 nm off) goes in to fire.)
        private static double SupportFloor(Doctrine d, GroupPicture main, ContactPicture target)
        {
            double ahead = GeoPoint.DistanceNm(main.Position, target.Position);
            double firing = Math.Max(CloseLeastNm, BattleOdds.Reach(main) * d.CloseFraction);
            return ahead <= firing + ArrivedNm + 1e-9 ? 0 : Math.Max(0, ahead - SidePlan.SupportAbreastNm);
        }

        // ((Package H) `floorNm`: no nearer than that (a support behind its main effort); `leashAt`, `leashNm`: its aim kept within that of
        // a point (a screen's post).)
        private static Decision Close(Doctrine d, GroupPicture group, ContactPicture target, double ownReach, double theirReach, string why, bool leashed = false,
            double floorNm = 0, GeoPoint? leashAt = null, double leashNm = 0)
        {
            double now = GeoPoint.DistanceNm(group.Position, target.Position);
            double keep = Math.Max(CloseLeastNm, Math.Max(ownReach * d.CloseFraction, floorNm)), outside = theirReach + d.StandOffMarginNm;
            string how = $"closes to {keep:0} nm of it";
            if (now < keep)
            {
                if (now < outside && keep >= outside)
                {
                    keep = outside;
                    how = $"opens to {keep:0} nm, just out of their reach ({theirReach:0} nm), in its own";
                }
                else
                {
                    keep = Math.Max(CloseLeastNm, now);
                    how = $"holds the range, {now:0} nm, in its weapons' reach";
                }
            }
            GeoPoint aim = AimAt(group, target, keep);
            string leash = "";
            if (leashed && group.GuardAt is GeoPoint convoy && GeoPoint.DistanceNm(convoy, aim) > ConvoyHelm.LeashNm)
            {
                aim = GeoPoint.Offset(convoy, GeoPoint.BearingDeg(convoy, aim), ConvoyHelm.LeashNm);
                leash = $", on its convoy's {ConvoyHelm.LeashNm:0} nm leash";
            }
            if (leashAt is GeoPoint at && GeoPoint.DistanceNm(at, aim) > leashNm)
            {
                aim = GeoPoint.Offset(at, GeoPoint.BearingDeg(at, aim), leashNm);
                leash = $", {leashNm:0} nm from its post at most";
            }
            return new Decision
            {
                To = Posture.Close, Target = target, Aim = aim, Telegraph = Math.Abs(now - keep) > ArrivedNm ? BattleOrders.AheadFull : BattleOrders.AheadStandard,
                Reason = $"{why}: {how}, its weapons reaching {ownReach:0} nm{leash}",
            };
        }

        // Outside the enemy's reach (and the doctrine's margin): its own missiles still reach there, or it opens the range.
        private static Decision StandOff(Doctrine d, GroupPicture group, ContactPicture target, BattleOdds.Weighed weighed, double ownReach, string why)
        {
            double keep = weighed.TheirReachNm + d.StandOffMarginNm;
            double now = GeoPoint.DistanceNm(group.Position, target.Position);
            GeoPoint aim = AimAt(group, target, keep);
            string how = ownReach >= keep ? $"keeps {keep:0} nm off, out of their reach ({weighed.TheirReachNm:0} nm), its missiles still reaching ({ownReach:0} nm)"
                : $"opens to {keep:0} nm, out of their reach ({weighed.TheirReachNm:0} nm; its own {ownReach:0} nm)";
            return new Decision
            {
                To = Posture.StandOff, Target = target, Aim = aim, Telegraph = Math.Abs(now - keep) > 10 ? BattleOrders.AheadFull : BattleOrders.AheadStandard,
                Reason = $"{why}: {how}",
            };
        }

        private static Decision Shadow(Doctrine d, GroupPicture group, ContactPicture target, string why)
        {
            double now = GeoPoint.DistanceNm(group.Position, target.Position);
            return new Decision
            {
                To = Posture.Shadow, Target = target, Aim = AimAt(group, target, d.ShadowNm),
                Telegraph = Math.Abs(now - d.ShadowNm) > 10 ? BattleOrders.AheadFull : BattleOrders.AheadStandard,
                Reason = $"{why}, {d.ShadowNm:0} nm off",
            };
        }

        // Out of the battle at flank: away from what its side knows of the enemy (falling back home when its doctrine does and home isn't
        // toward them); knowing of none, on its plan's way out.
        private static Decision Leave(BattlePicture picture, Doctrine d, GroupPicture group, string why, bool final = false, bool urgent = false, ContactPicture target = null)
        {
            var decision = new Decision { To = Posture.Withdraw, Target = target, Telegraph = Flank, Final = final, Urgent = urgent || final, Reason = why };
            decision.Threats.AddRange(picture.Contacts.Where(c => c.AgeMinutes <= d.StaleMinutes && c.Kind != TrackKind.Air).Select(c => c.Position));
            // (None seen lately: away from where its ships and submarines were last seen.)
            if (decision.Threats.Count == 0)
                decision.Threats.AddRange(picture.Contacts.Where(c => c.Kind != TrackKind.Air).Select(c => c.Position));
            return decision;
        }

        // Where to go to keep `keepNm` from `target`, on the line from it (led along its course for as long as getting there takes, up to
        // LeadMinutes) to the group.
        private static GeoPoint AimAt(GroupPicture group, ContactPicture target, double keepNm)
        {
            double nm = GeoPoint.DistanceNm(group.Position, target.Position);
            double minutes = Math.Min(LeadMinutes, Math.Max(0, nm - keepNm) / Math.Max(5, group.SpeedKn) * 60);
            GeoPoint at = target.CourseDeg is double course && target.SpeedKn is double speed && speed > 0.5 ? GeoPoint.Offset(target.Position, course, speed * minutes / 60) : target.Position;
            double from = GeoPoint.DistanceNm(at, group.Position) >= 0.1 ? GeoPoint.BearingDeg(at, group.Position) : (group.Leader?.CourseDeg ?? 0) + 180;
            return GeoPoint.Offset(at, from, keepNm);
        }

        // ((Package D) A group on a hunt: to its aim (the datum, led along the submarine's course; a second group across its likely escape;
        // a convoy's escort kept on its leash), at Ahead Full beyond AswCommander.HuntSlowNm, then at its doctrine's sonar speed.)
        private static Decision Hunt(BattlePicture picture, Doctrine d, GroupPicture group, HuntMemory hunt, GeoPoint aim)
        {
            double nm = GeoPoint.DistanceNm(group.Position, aim), age = Math.Max(0, picture.Minutes - hunt.LastLive);
            return new Decision
            {
                To = Posture.Hunt, Aim = aim, Telegraph = nm > AswCommander.HuntSlowNm ? BattleOrders.AheadFull : d.HuntTelegraph,
                Reason = $"hunts {hunt.Name} (hunt {hunt.Number}): its datum {(age <= AswCommander.LiveMinutes ? "live" : $"{age:0} min old")}, "
                         + $"{AswCommander.Radius(hunt, d, picture.Minutes):0.0} nm round, {nm:0} nm off",
            };
        }

        // The submarine contact a charging group goes for (the nearest to it within ChargeReachNm of where it holds); null: none.
        private static ContactPicture Submarine(BattlePicture picture, Doctrine d, GroupPicture group) =>
            BattleOdds.Submarines(picture, d).Where(c => GeoPoint.DistanceNm(group.HoldsAt, c.Position) <= BattleOrders.ChargeReachNm)
                .OrderBy(c => GeoPoint.DistanceNm(group.Position, c.Position)).FirstOrDefault();

        // The target it may go for that its doctrine puts first (3.).
        private static ContactPicture BestTarget(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, double ownReach)
        {
            ContactPicture best = null;
            double bestScore = 0;
            foreach (ContactPicture contact in BattleOdds.Targets(picture, d))
            {
                if (!MayGoFor(d, group, contact, ownReach))
                    continue;
                // ((Package E) An unidentified ship at a formation's centre inferred a carrier by a doctrine that InfersCarrier.)
                double score = d.PriorityOf(picture, contact) / (1 + GeoPoint.DistanceNm(group.Position, contact.Position) / DistanceScaleNm);
                if (contact.Key == memory.TargetKey)
                    score *= StickFactor;
                if (best == null || score > bestScore)
                    (best, bestScore) = (contact, score);
            }
            return best;
        }

        // ((Package H) The side plan's too: SidePlan.)
        internal static bool MayGoFor(Doctrine d, GroupPicture group, ContactPicture contact, double ownReach)
        {
            switch (group.Intent)
            {
                case BattleIntent.Attack:
                    return true;
                case BattleIntent.Escort:
                    return GeoPoint.DistanceNm(group.GuardAt ?? group.Position, contact.Position) <= ConvoyHelm.LeashNm + ownReach;
                case BattleIntent.Hold when group.Charges:
                    return GeoPoint.DistanceNm(group.HoldsAt, contact.Position) <= BattleOrders.ChargeReachNm;
                case BattleIntent.Hold:
                    return GeoPoint.DistanceNm(group.HoldsAt, contact.Position) <= d.OpportunityReachNm + ownReach;
                case BattleIntent.Transit:
                    return GeoPoint.DistanceNm(group.Position, contact.Position) <= d.OpportunityReachNm + ownReach;
                default:
                    return false;
            }
        }

        // "the Kitty Hawk (usn_cv_kitty_hawk) and 3 more (2 identified)", "a surface contact (unidentified)".
        private static string Force(ContactPicture target, BattleOdds.Weighed weighed) =>
            (target.Identified ? $"the {target.Name}" : "a surface contact (unidentified)")
            + (weighed.Contacts > 1 ? $" and {weighed.Contacts - 1} more ({weighed.Identified} identified)" : "");

        private static string WhyText(BreakAway? why) =>
            why switch
            {
                BreakAway.AvoidContact => "under Avoid contact",
                BreakAway.LoneShipInTransit => "a lone ship in transit",
                BreakAway.Convoy => "a convoy",
                BreakAway.HeadingHome => "heading home",
                BreakAway.Scout => "a scout",
                _ => "no business fighting",
            };

        // The dwell, the memory and the orders of a decision.
        // ((Package H) The decision as carried out (the one the dwell kept): a pair's partner takes it.)
        private static Decision Carry(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, Decision decision, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            Posture baseline = Baseline(group);
            if (memory.Posture == null)
            {
                memory.Posture = baseline;
                orders.Add(new PostureOrder
                {
                    GroupId = group.Id, GroupName = group.Name, Doctrine = d.Name, From = baseline, To = baseline,
                    Reason = $"taken in hand ({group.Intent}{(group.Charges ? ", charges" : "")}{(group.Why is BreakAway why ? $", {WhyText(why)}" : "")}), on its plan's way",
                });
            }
            Posture from = memory.Posture.Value;
            // ((Package I) The factor its campaign value put on its thresholds, logged once a change (GroupMemory.Risk; a look that weighed
            // nothing leaves it as it was).)
            if (decision.Risk is double factor && Math.Abs(factor - memory.Risk) >= CampaignValue.LogStep - 1e-9)
            {
                orders.Add(new GroupNote
                {
                    GroupId = group.Id, GroupName = group.Name,
                    Reason = decision.RiskWhy ?? $"its thresholds its doctrine's again (x1.00, from x{memory.Risk:0.00}): what it weighs now is worth about as much as it is",
                });
                memory.Risk = factor;
            }
            // ((Package J) A wait for darkness told once (its posture may not change: a holding group goes on holding).)
            if (decision.NightWait && !memory.NightWaitTold)
            {
                memory.NightWaitTold = true;
                orders.Add(new GroupNote { GroupId = group.Id, GroupName = group.Name, Reason = decision.Reason });
            }
            // The dwell: no change within it but an urgent one, while the posture it has can still be kept (a target for Close, StandOff
            // and Shadow; a place for Search).
            if (decision.To != from && !decision.Urgent && now - memory.Since < d.MinDwellMinutes && Keepable(picture, d, group, memory, from))
            {
                decision = Kept(picture, d, group, memory, all, from, decision);
            }
            // ((Package H) A decoy on its feint radiates. It is not sent at us (CommanderMemory.Engaged): showing itself
            // far off, it never holds the battle open alone.)
            bool feinting = all.Side.Of(group.Id).Role == GroupRole.Decoy && !all.Side.Of(group.Id).FeintSpent && decision.To == Posture.Hold && decision.Aim != null;
            if (decision.Target != null)
            {
                memory.TargetKey = decision.Target.Key;
                memory.TargetAt = decision.Target.Position;
                memory.TargetSeen = now - decision.Target.AgeMinutes;
            }
            bool changed = decision.To != from;
            bool newLeader = memory.LeaderTag != null && memory.LeaderTag != group.Leader.Tag;
            if (changed)
            {
                orders.Add(new PostureOrder { GroupId = group.Id, GroupName = group.Name, Doctrine = d.Name, From = from, To = decision.To, Reason = decision.Reason });
                memory.Posture = decision.To;
                memory.Since = now;
                if (decision.To == Posture.Close || decision.To == Posture.StandOff || decision.To == Posture.Shadow || decision.To == Posture.Hunt
                    || decision.To == Posture.Search && decision.Aim != null)
                    all.Engaged.Add(group.Id);
            }
            memory.Final |= decision.Final;
            bool moved = false;
            switch (decision.To)
            {
                case Posture.Close:
                case Posture.StandOff:
                case Posture.Shadow:
                case Posture.Hunt when decision.Aim != null:
                case Posture.Search when decision.Aim != null:
                case Posture.Hold when decision.Aim != null:
                {
                    GeoPoint aim = decision.Aim.Value;
                    double there = GeoPoint.DistanceNm(group.Position, aim);
                    bool reaim = memory.Aim == null || GeoPoint.DistanceNm(memory.Aim.Value, aim) >= (decision.Fine ? FineReaimNm : Math.Max(ReaimNm, ReaimShare * there));
                    // ((Package E) A leader with no way left short of its aim is given it again only every
                    // WithdrawRetryMinutes, as a way out: the routing may keep dropping it (no deep water), which logged it each look.)
                    if (changed || newLeader || reaim || !group.HasWay && there > ArrivedNm && now - memory.Ordered >= WithdrawRetryMinutes)
                    {
                        orders.Add(new MoveOrder { GroupId = group.Id, GroupName = group.Name, To = aim, Telegraph = decision.Telegraph, Reason = changed ? decision.To.ToString() : $"{decision.To}, re-aimed" });
                        memory.Ordered = now;
                        memory.Aim = aim;
                        memory.AwayDeg = null;
                        moved = true;
                    }
                    break;
                }
                case Posture.Withdraw:
                {
                    double? away = decision.Threats.Count == 0 ? (double?)null : AwayFrom(group.Position, decision.Threats);
                    bool turned = away is double a && (memory.AwayDeg is double b ? Math.Abs(((a - b) % 360 + 540) % 360 - 180) >= WithdrawTurnDeg : true);
                    // (Given once, and again for a new leader or the threat's bearing turned: at its way's end it is out of the battle, and
                    // a course held for want of a way (BattleRoutes) is kept, not given again each look. A leader with
                    // neither a way nor a course (its way dropped for want of deep water, or the keel watch's course let go) is given it
                    // again every WithdrawRetryMinutes.)
                    bool adrift = !group.HasWay && now - memory.Ordered >= WithdrawRetryMinutes;
                    if (changed || newLeader || turned || adrift)
                    {
                        orders.Add(new WithdrawOrder
                        {
                            GroupId = group.Id, GroupName = group.Name, Threats = decision.Threats, Home = d.FallsBackHome || decision.Home ? group.Home : null, Port = group.Home,
                            ExitAt = group.ExitAt, Telegraph = decision.Telegraph,
                            Reason = changed ? decision.Reason : turned || newLeader ? "away from what it now knows" : "no way left to leave on: given again",
                        });
                        memory.Ordered = now;
                        memory.AwayDeg = away;
                        memory.Aim = null;
                        moved = true;
                    }
                    break;
                }
                default:
                {
                    // Back to its plan from a posture of the commander's (one that moved it: closing, standing off, shadowing, leaving, a
                    // search for a lost target); not an escort group, which stays with its convoy (Keep) rather than sail back to where
                    // that started.
                    bool fromOrders = from == Posture.Close || from == Posture.StandOff || from == Posture.Shadow || from == Posture.Withdraw || from == Posture.Hunt
                                      || (from == Posture.Search || from == Posture.Hold) && memory.Aim != null;
                    // ((Package I) Its lead handed over by a cripple sent home (Detachments): back on its plan under its new leader, its helm the
                    // commander's from now (its mission hold handed to the new leader too: BattleSession.HandOverHolds).)
                    bool handed = memory.HandedTo != null && group.Leader.Tag == memory.HandedTo;
                    if ((fromOrders || handed) && !(group.Intent == BattleIntent.Escort && group.GuardAt != null))
                    {
                        orders.Add(new ReturnOrder
                        {
                            GroupId = group.Id, GroupName = group.Name, HoldsAt = group.HoldLoop.Count > 0 ? group.HoldsAt : (GeoPoint?)null, Loop = group.HoldLoop.ToList(),
                            ExitAt = group.ExitAt, Telegraph = decision.Telegraph,
                            Reason = handed && !fromOrders ? $"{decision.Reason}; under {group.Leader.Name}, which leads it from now" : decision.Reason,
                        });
                        moved = true;
                    }
                    memory.Aim = null;
                    memory.AwayDeg = null;
                    break;
                }
            }
            if (moved)
            {
                memory.Telegraph = decision.Telegraph;
                memory.LeaderTag = group.Leader.Tag;
            }
            // ((Package I) Its new leader given its way (any posture's, or its plan's above): handed over.)
            if (memory.HandedTo != null && memory.HandedTo == group.Leader.Tag && (moved || group.Intent == BattleIntent.Escort && group.GuardAt != null))
                memory.HandedTo = null;
            // ((Package H) A point held (a screen's post, a pair's station, a feint) is given its telegraph too.)
            else if (memory.Telegraph is int was && was != decision.Telegraph && (decision.To != Posture.Transit && decision.To != Posture.Hold || decision.Aim != null))
            {
                orders.Add(new TelegraphOrder { GroupId = group.Id, GroupName = group.Name, Telegraph = decision.Telegraph, Reason = decision.To.ToString() });
                memory.Telegraph = decision.Telegraph;
            }
            memory.LeaderTag ??= group.Leader.Tag;
            // (Its radars: an order when its state changes, none at the start for the game's own; the Game layer holds it each look.)
            var (emcon, emconWhy) = EmconOf(picture, d, group, decision.To, decision.Aim != null);
            // ((Package H) A decoy shows itself: radiating on its feint.)
            if (feinting)
                (emcon, emconWhy) = (Emcon.Radiate, "feints: radiates to be seen");
            // ((Package E) A carrier group hiding behind a radiating picket: silent itself (DecoyOf).)
            var decoy = DecoyOf(picture, d, group, memory, decision.To);
            if (decoy != null)
                (emcon, emconWhy) = (Emcon.Silent, $"silent behind its picket, {decoy.Value.Picket.Name}, radiating toward {decoy.Value.Why}");
            // ((Package K) Jammed: a raid warning, every radar on; its shooters on a track held by ESM alone: radars off until they fire.)
            (emcon, emconWhy) = ElectronicWarfare.GroupEmcon(picture, d, group, all, emcon, emconWhy, decoy != null);
            if (emcon != (memory.Emcon ?? Emcon.Free))
                orders.Add(new EmconOrder { GroupId = group.Id, GroupName = group.Name, Mode = emcon, Reason = $"{decision.To}: {emconWhy}" });
            memory.Emcon = emcon;
            if (decoy != null)
            {
                var (picket, bearing, nm, why) = decoy.Value;
                if (memory.DecoyTag != picket.Tag || newLeader || Math.Abs(memory.DecoyNm - nm) >= DecoyStepNm
                    || Off(memory.DecoyBearingDeg, bearing) >= DecoyTurnDeg && now - memory.DecoyAt >= DecoyRestationMinutes - 1e-9)
                {
                    orders.Add(new DecoyOrder
                    {
                        GroupId = group.Id, GroupName = group.Name, PicketTag = picket.Tag, PicketName = picket.Name, BearingDeg = bearing, Nm = nm, Active = true,
                        Reason = $"{d.Name}: the threat {why}",
                    });
                    (memory.DecoyTag, memory.DecoyBearingDeg, memory.DecoyNm, memory.DecoyAt) = (picket.Tag, bearing, nm, now);
                }
            }
            else if (memory.DecoyTag != null)
            {
                orders.Add(new DecoyOrder
                {
                    GroupId = group.Id, GroupName = group.Name, PicketTag = memory.DecoyTag, PicketName = group.Units.FirstOrDefault(u => u.Tag == memory.DecoyTag)?.Name, Active = false,
                    Reason = group.UnderAttack ? "under attack: every radar on" : $"{decision.To}: no decoy now",
                });
                memory.DecoyTag = null;
            }
            // ((Package K) Its ships' own jammers: on a missile seen coming or a raid near, its decoy picket toward the threat, off after.)
            ElectronicWarfare.ShipJams(picture, d, group, memory, all, emcon, memory.DecoyTag, orders);
            // ((Package D) Its active sonars on a hunt within its doctrine's ActiveSonarNm of the datum; off again once it leaves the hunt or
            // the datum moves off (only those the commander turned on).)
            bool sonar = decision.To == Posture.Hunt && decision.Aim is GeoPoint datum && GeoPoint.DistanceNm(group.Position, datum) <= d.ActiveSonarNm + 1e-9;
            if (sonar != (memory.Sonar ?? false))
            {
                orders.Add(new SonarOrder
                {
                    GroupId = group.Id, GroupName = group.Name, Active = sonar,
                    Reason = sonar ? $"within {d.ActiveSonarNm:0} nm of its hunt's datum" : decision.To == Posture.Hunt ? "its datum moved off" : $"{decision.To}: off its hunt",
                });
                memory.Sonar = sonar;
            }
            return decision;
        }

        // Whether the posture it has can be kept through the dwell: a target still known for Close, StandOff, Shadow; a place for a search.
        private static bool Keepable(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, Posture posture)
        {
            switch (posture)
            {
                case Posture.Close:
                case Posture.StandOff:
                case Posture.Shadow:
                    return BattleOdds.Targets(picture, d).Any(c => c.Key == memory.TargetKey);
                case Posture.Search:
                    return memory.Aim != null || memory.TargetAt == null;
                // ((Package D) A hunt is never held by the dwell: it ends when the ASW commander drops it, its own give-up the hysteresis.)
                case Posture.Hunt:
                    return false;
                default:
                    return true;
            }
        }

        // The posture it has, kept through the dwell, on its current target (re-aimed at where it is now).
        private static Decision Kept(BattlePicture picture, Doctrine d, GroupPicture group, GroupMemory memory, CommanderMemory all, Posture posture, Decision wanted)
        {
            string why = $"holds {posture} for its dwell ({d.MinDwellMinutes:0} min; it would {wanted.To}: {wanted.Reason})";
            ContactPicture target = BattleOdds.Targets(picture, d).FirstOrDefault(c => c.Key == memory.TargetKey);
            double ownReach = BattleOdds.Reach(group);
            RoleMemory role = all.Side.Of(group.Id);
            switch (posture)
            {
                // ((Package H) A screen closing stays on its leash.)
                case Posture.Close when target != null:
                {
                    // ((Package H) A support kept closing stays behind its main effort.)
                    double floor = role.Role == GroupRole.Support && target.Key == all.Side.TargetKey && role.Of is int of && of != group.Id && picture.Group(of)?.Leader != null
                        ? SupportFloor(d, picture.Group(of), target) : 0;
                    return Close(d, group, target, Math.Max(ownReach, CloseLeastNm), BattleOdds.Odds(picture, d, group, BattleOdds.Cluster(picture, d, target)).TheirReachNm, why,
                                 leashed: group.Intent == BattleIntent.Escort, floorNm: floor, leashAt: role.Role == GroupRole.Screen ? role.Post : null, leashNm: d.ScreenLeashNm);
                }
                // ((Package H) A point the side plan holds it on (a screen's post, a rendezvous, a pair's station, a feint) kept, not left for its
                // plan's hold: its last aim.)
                case Posture.Hold when memory.Aim is GeoPoint held && group.Intent != BattleIntent.Escort:
                    return new Decision { To = Posture.Hold, Aim = held, Target = wanted.Target, Telegraph = memory.Telegraph ?? BattleOrders.AheadStandard, Reason = why };
                case Posture.StandOff when target != null:
                    return StandOff(d, group, target, BattleOdds.Odds(picture, d, group, BattleOdds.Cluster(picture, d, target)), ownReach, why);
                case Posture.Shadow when target != null:
                    return Shadow(d, group, target, why);
                case Posture.Search when memory.Aim is GeoPoint aim:
                    return new Decision { To = Posture.Search, Aim = aim, Telegraph = BattleOrders.AheadFull, Reason = why };
                case Posture.Withdraw:
                    return Leave(picture, d, group, why);
                default:
                    return Keep(group, posture, why, wanted.Target, memory);
            }
        }

        // (EMCON that holds, and never blinds a threatened group.) Its radars by its doctrine and what its side knows
        // (Emcon), and why: on (Radiate) under attack, and to close, stand off, shadow or search a lost target (RadiateToAttack); leaving
        // with anything of ours known, its air search on (AirSearch: never blind to what may come at it); silent (Silent: the game's
        // forced EMCON, which the game itself breaks for a weapon its side sees coming) in transit, holding or leaving while its side
        // knows of nothing, when its doctrine is SilentUnseen and its plan didn't put them on (an attacking group's); else the game's own
        // (Free: its alert and its formations' sweeps, as before). A charging group (blockade, hunt, port's approaches) is never Silent:
        // its task is to find us.
        private static (Emcon Mode, string Why) EmconOf(BattlePicture picture, Doctrine d, GroupPicture group, Posture posture, bool aimed)
        {
            if (group.UnderAttack)
                return (Emcon.Radiate, "under attack, radiates");
            bool attacking = posture == Posture.Close || posture == Posture.StandOff || posture == Posture.Shadow || posture == Posture.Hunt || posture == Posture.Search && aimed;
            if (attacking)
                return d.RadiateToAttack ? (Emcon.Radiate, "radiates to attack") : (Emcon.Free, "radars left to the game");
            bool known = picture.Contacts.Any(c => c.AgeMinutes <= d.StaleMinutes);
            if (posture == Posture.Withdraw && known)
                return (Emcon.AirSearch, "air search on while it leaves what its side knows of");
            // (Never a charging group, a blockade's, a hunt's or a port's approaches': its task is to find us, by its
            // formation's radar sweeps and its active sonars, the game's own.)
            if (d.SilentUnseen && !group.PlanRadars && !group.Charges && !known && (posture == Posture.Transit || posture == Posture.Hold || posture == Posture.Withdraw))
                return (Emcon.Silent, "silent while its side knows of nothing (forced EMCON; broken by the game for a weapon seen coming)");
            return (Emcon.Free, known ? $"radars to the game's alert, its side knowing of {picture.TheOthers}" : "radars left to the game");
        }

        // The bearing away from `threats` (their middle) from `at`.
        public static double AwayFrom(GeoPoint at, IReadOnlyList<GeoPoint> threats)
        {
            var middle = new GeoPoint(threats.Average(t => t.Lat), threats.Average(t => t.Lon));
            return GeoPoint.DistanceNm(middle, at) < 0.1 ? 0 : GeoPoint.BearingDeg(middle, at);
        }
    }
}
