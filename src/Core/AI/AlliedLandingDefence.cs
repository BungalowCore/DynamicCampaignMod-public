using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((1.0.5, B2: everything turns on it: a landing force is the
    // first target of every allied base and carrier in reach, with no day's wait between strikes on it, and the nearest groups converge to get
    // warships inside 20 nm of the base; one line, "<sector>: all forces to the defence of <base>.") His side's AI commanders against an enemy
    // landing on one of his side's bases:
    // - What (LandingsOnUs): the code's own landing, Sim/Invasions.Landings (a group on its way to take a port: the AI's InvasionTask not yet
    //   landed nor on its way home, a group on an Invade mission), with battalions aboard (as the enemy's own LandingForce reads it), making for a
    //   base of his side and within ThreatNm (300 nm) of it, that the commander's picture holds (the truth for one on Automatic, A1). The base it
    //   makes for is the invasion's own target (InvasionTask.BaseId, the Invade mission's BaseId), as Invasions reads it for the approach and the
    //   hold. A beach landing (no base) is not one.
    // - Strikes (BaseCommand.Strike): the first target of every base and carrier on Automatic whose aircraft reach it, on any stance (Defend and
    //   Hold too, beyond their usual limits), with no StrikeRespiteHours (24 h) wait on it and no air-day pacing; each source one strike of its own
    //   at it at a time. The rest of Strike as before (one a round per source, the raid's size, the spotter first, ready aircraft, weapons, fuel).
    // - Ships (RegionCommand.Jobs): the guard of the base it makes for (not of whichever base is nearest it), its jobs before every other job of
    //   the sector; its group's Doing "defend <base> against the landing". The guard holds off the base at its guard point (Missions.GuardPoint:
    //   the base's own water, which for a port is inside InvadeNm) and closes with it within GuardNm (Missions.GuardRound), as every guard does.
    //   No group able at even odds: A3's converge on it, or its shadow, as for any base's first guard that cannot be taken (AlliedConverge).
    // - Told (LandingDefenceLines, after the sectors' round and again after the air's): once a landing and base, said to him wherever the base
    //   is (a routine line, no stop),
    //   by the commander of the base's sector when an AI commander runs it: "<sector> (<who>): reinforcing <base> against the landing." (B2's
    //   follow-up: it was "all forces to the defence of <base>"; "reinforcing <base>." while his side holds no contact on the landing) once a
    //   strike, a spotter, a group (its guard, a converge, a shadow, a chase) is at it; nothing yet, "<sector> (<who>): nothing able to defend
    //   <base>." once (the first line may still follow; (1.0.5, B4 step 0) one wording whether nothing is in reach or in time or a group stays
    //   out by the even-odds rule: no strength tell). Neither names the enemy (A1's rule).
    // - Over (the landing sunk, turned away, landed, or the base fallen): nothing of its own; the jobs end by their own rules (a guard's threat
    //   gone, a converge's enemy gone) and the groups go back to their stations (A2).
    internal sealed partial class Commander
    {
        // (A round's landings, made once for the picture it was asked with.)
        private SideView _landingsFrom;
        private DateTime _landingsAt;
        private Dictionary<int, BaseDefinition> _landings;

        private static readonly Dictionary<int, BaseDefinition> NoLandings = new Dictionary<int, BaseDefinition>();

        // (The tests' switch: off, the commanders treat a landing as before B2, an ordinary surface group.)
        internal static bool LandingDefence = true;

        // The enemy landings on bases of `view`'s side the commanders see to now, by landing group id, with the base each makes for (see the
        // class). Empty for the enemy's own commanders.
        internal Dictionary<int, BaseDefinition> LandingsOnUs(SideView view)
        {
            if (!ForPlayer || !LandingDefence || _invasions == null || view == null)
                return NoLandings;
            if (ReferenceEquals(_landingsFrom, view) && _landingsAt == _state.Now)
                return _landings;
            var found = new Dictionary<int, BaseDefinition>();
            foreach (var (landing, b) in _invasions.Landings())
                if (landing.SideId != view.SideId && _state.OwnerOf(b.id) == view.SideId && landing.Convoy == null && !found.ContainsKey(landing.Id)
                    && GeoPoint.DistanceNm(landing.Position, At(b)) <= ThreatNm && _invasions.Battalions(landing) > 0
                    && view.Enemies.Any(e => e.MoverId == landing.Id && e.Kind == ContactKind.Surface))
                    found[landing.Id] = b;
            (_landingsFrom, _landingsAt, _landings) = (view, _state.Now, found);
            return found;
        }

        // ((1.0.5, B2 follow-up: send the closest reinforcements and also important groups until it is enough to stop the
        // landing, no need to send every ship; besides the closest groups the nearest
        // strong surface group in reach (a battleship or cruiser group) is always sent as well)
        // Against a landing on a base of his side (LandingsOnUs):
        // - The strong group (StrongAgainst): the nearest of the groups A3's converge may draft (Able: fit, in reach within
        //   Admiralty.GroupHelpHours, no deck (a carrier or helicopter cruiser group is kept safe), not his own, not beaten or broken off lately)
        //   that holds a battleship or a cruiser (UnitCategories.OfShip: "Battleships" or "Cruisers", the build menu's classes); while the
        //   landing's hold runs only one that closes on it before the base falls (B3's "only groups in time"). None: nothing added.
        // - The closest groups go exactly as before (the guard, the sector's intercept, B2/B3's converge). The strong group is sent besides them
        //   (StrongToo) once a group of the closest (not a shadow) is at it, while fewer than Rhythm.AttackArmsMost (3) groups are, to where they
        //   are: a guard of the base holding, a second guard of the base at its guard point; else a chase of the landing (A3's InterceptTask with
        //   no attack) only at even odds there. Only where the closest cannot reach even odds without it does the converge form with it, timed
        //   together (AlliedConverge.FormConverge). Below even with everyone: nobody goes in.
        // Tests' switch: StrongGroupToo.
        internal static bool StrongGroupToo = true;

        private (CommandNode Node, TaskForce Group) StrongAgainst(Rhythm rhythm, List<(CommandNode Node, TaskForce Group)> able, TaskForce his)
        {
            var hold = OnlyInTime && _invasions != null ? _invasions.Holds().FirstOrDefault(h => h.TaskForce.Id == his.Id) : default;
            return able.FirstOrDefault(x => !Submarines(x.Group) && Combatant(x.Group) && x.Group.Ships.Any(BigGun)
                                            && (hold.TaskForce == null || rhythm.ClosingHours(x.Group, his) <= Sim.Invasions.HoursToGo(hold.Since, _state.Now)));
        }

        // A battleship or a cruiser, by the catalogue's own classes.
        private bool BigGun(Hull h) =>
            UnitCategories.OfShip(h.UnitIni, _catalog.Ship(h.UnitIni)?.TypeAbbr, _state.Definition.replenishment.ContainsKey(h.UnitIni)) is "Battleships" or "Cruisers";

        // The groups of his side at `landing` making for `b` (StrongToo, LandingDefenceLines): its base's guards on Automatic, a chase or arm
        // or shadow of it, its intercept job.
        private List<int> GroupsAt(CommandTree tree, SideAiState ai, TaskForce landing, BaseDefinition b)
        {
            var at = new HashSet<int>();
            foreach (AiTask t in ai.Tasks)
                if (t is InterceptTask { Homeward: false } chase && chase.TargetId == landing.Id || t is CommandChaseTask own && own.TargetId == landing.Id)
                    at.Add(t.MoverId);
            foreach (CommandNode n in tree.Nodes)
                if (n.Level == CommandLevel.TaskForce && tree.Automatic(n) && (n.Work?.Kind == MissionKind.GuardBase && n.Work.BaseId == b.id || n.Job == $"{InterceptJob}{landing.Id}"))
                    at.Add(n.MoverId);
            return at.ToList();
        }

        // After the sectors' round and the converges (Converges): the strong group sent besides the closest (see above); its Doing says so.
        private void StrongToo(SideView fog, SideAiState ai, AiContext context, CommandTree tree)
        {
            if (!ForPlayer || _invasions == null || _state.Sectors == null)
                return;
            if (!StrongGroupToo || context?.Rhythm == null)
                return;
            foreach (var (landing, b) in _invasions.Landings())
            {
                if (landing.SideId == fog.SideId || _state.OwnerOf(b.id) != fog.SideId || !landing.AtSea || GeoPoint.DistanceNm(landing.Position, At(b)) > ThreatNm)
                    continue;
                CommandNode sector = _state.Sectors.SectorAt(At(b)) is string id ? tree.SectorNode(id) : null;
                SideView view = sector == null ? null : ViewFor(fog, sector);
                if (sector == null || !tree.Automatic(sector) || !LandingsOnUs(view).TryGetValue(landing.Id, out BaseDefinition aimed) || aimed != b)
                    continue;
                List<int> at = GroupsAt(tree, ai, landing, b);
                // (A shadow is no group gone in: below even with everyone, nobody goes.)
                bool gone = at.Any(g => !(ai.TaskOf(g) is InterceptTask { Shadow: true }));
                if (!gone || at.Count >= Rhythm.AttackArmsMost)
                    continue;
                var strong = StrongAgainst(context.Rhythm, Able(view, ai, context, tree, landing), landing);
                if (strong.Group == null || at.Contains(strong.Group.Id) || !(view.Enemies.FirstOrDefault(e => e.MoverId == landing.Id) is KnownEnemy seen))
                    continue;
                bool held = HeldBySide(view, seen);
                string doing = held ? $"reinforcing {b.name} against the landing" : $"reinforcing {b.name}";
                // (Where the closest are. A guard of the base holds: the strong group guards the base beside it,
                // by the guard's own mission at the base's guard point (Missions.GuardPoint), given as a sector gives one (Hand) but under a key
                // of its own, "guard:<base>:landing:<landing id>", saved; let go once that landing no longer makes for the base (StrongGuardsOver).
                // (1.0.5, B6 step 0) Tasked by the base's sector (Hand) as any sector job, so that the kept-safe rules, the way check and
                // CommandTree.Release read it as a sector's job; no sector counts it among its guard slots, takes it back or moves it
                // (StrongGuard).)
                if (at.Any(g => tree.NodeOf(g) is CommandNode n && n.Work?.Kind == MissionKind.GuardBase && n.Work.BaseId == b.id) && context.Missions?.GuardPoint(b) is GeoPoint guardAt)
                {
                    var work = new GroupMission { Kind = MissionKind.GuardBase, BaseId = b.id, Point = guardAt, AreaNm = Sim.Missions.Sizes.Min() };
                    PutAway(strong.Group);
                    if (!Hand(context, tree, sector, strong.Node, strong.Group, work, $"{StrongGuardJob}{b.id}:landing:{landing.Id}", $"defend {b.name}", quiet: true))
                        continue;
                    strong.Node.Doing = doing;
                    continue;
                }
                // (The closest chasing or converging on it: its chase only at even odds, the closest coming at it counted with it, against the
                // landing and what would join it there, and counting what else would join them there: A3's ConvergeOdds, the converge's own
                // count of arms (JoinsAt, FriendsAt). The chase's own respite (InterceptTask.ChaseRespiteHours, set when a chase runs out) keeps
                // it from being sent again for a day (Able: MayArm).)
                List<TaskForce> with = at.Where(g => !(ai.TaskOf(g) is InterceptTask { Shadow: true })).Select(g => _state.TaskForces.FirstOrDefault(t => t.Id == g)).Where(t => t != null)
                    .Append(strong.Group).ToList();
                if (!ConvergeOdds(view, sector, seen, with))
                    continue;
                PutAway(strong.Group);
                if (!Assign(ai, new InterceptTask { MoverId = strong.Group.Id, TargetId = landing.Id, Why = "reinforcing against the landing" }))
                    continue;
                strong.Node.Doing = doing;
            }
        }

        // The strong group's guard of a base (StrongToo): "guard:<base>:landing:<landing id>".
        internal const string StrongGuardJob = "guard:";

        // ((1.0.5, B6 step 0) The strong group's guard key: no sector's slot, take-back or move (RegionCommand), only StrongGuardsOver.)
        internal static bool StrongGuard(string job) =>
            job != null && job.StartsWith(StrongGuardJob, StringComparison.Ordinal) && job.Contains(":landing:");

        // (A strong group guarding a base beside its guard (its key's landing named): let go as a sector lets
        // a guard go, once that landing is gone, in port or no longer making for the base. ((1.0.5, B6 step 0) Through CommandTree.Release, as
        // any sector job; before the sectors' round (CommandRegions), so that its sector gives it work the same round.)
        private void StrongGuardsOver(SideView fog, CommandTree tree)
        {
            if (!ForPlayer || _invasions == null || _state.Sectors == null)
                return;
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && StrongGuard(n.Job)).ToList())
            {
                string[] parts = node.Job.Substring(StrongGuardJob.Length).Split(new[] { ":landing:" }, StringSplitOptions.None);
                if (parts.Length != 2 || !int.TryParse(parts[1], out int landingId) || !(_state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group))
                    continue;
                CommandNode sector = _state.Base(parts[0]) is BaseDefinition b && _state.Sectors?.SectorAt(At(b)) is string id ? tree.SectorNode(id) : null;
                if (sector != null && LandingsOnUs(ViewFor(fog, sector)).TryGetValue(landingId, out BaseDefinition aimed) && aimed.id == parts[0])
                    continue;
                tree.Release(_state, node, group);
                // ((1.0.5, C3) No job key in a text he reads.)
                if (node.Job == null)
                    node.Doing = "awaiting its next order";
            }
        }

        // ((CommandOne, out of port) A guard its sector gave against a landing ("ordered by <sector> (<who>) to defend <base>..."), whose Doing
        // keeps its order's words while it sails out, as a sector's patrol does.)
        private static bool DefendsAgainstLanding(CommandNode node) =>
            node.Work?.Kind == MissionKind.GuardBase && node.Job?.StartsWith("guard:", StringComparison.Ordinal) == true && node.Doing != null
            && node.Doing.StartsWith("ordered by ", StringComparison.Ordinal) && node.Doing.Contains(" to defend ");

        // ((BaseCommand.Strike) A strike of `source`'s own in flight or arming at its target.)
        private bool StrikeOfItsOwn(AirMissionTask t, AirSource source) =>
            source.Hull != null ? t.CarrierHullId == source.Hull.Id : t.CarrierHullId == 0 && _state.Squadron(t.SquadronId)?.BaseId == source.Base.id;

        // The lines (see the class), after the round's air (Command). Keyed by landing group and base (Invasions.ApproachKey), forgotten once the
        // landing group is gone or in port.
        // `final`: the round's last look (after the air), the only one that says "nothing able to defend"; the first (after the sectors) says "all
        // forces" before the strikes' own lines when a group is already at it.
        private void LandingDefenceLines(SideView fog, SideAiState ai, CommandTree tree, bool final)
        {
            if (!ForPlayer || _invasions == null || _state.Sectors == null || ai == null)
                return;
            if (ai.LandingsTold.Count + ai.LandingsUnmetTold.Count > 0)
            {
                bool Gone(string key) => !(int.TryParse(key.Substring(0, Math.Max(0, key.IndexOf('>'))), out int id) && _state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce t && t.AtSea);
                ai.LandingsTold.RemoveWhere(Gone);
                ai.LandingsUnmetTold.RemoveWhere(Gone);
            }
            foreach (var (landing, b) in _invasions.Landings())
            {
                if (landing.SideId == fog.SideId || _state.OwnerOf(b.id) != fog.SideId || GeoPoint.DistanceNm(landing.Position, At(b)) > ThreatNm)
                    continue;
                CommandNode sector = _state.Sectors.SectorAt(At(b)) is string id ? tree.SectorNode(id) : null;
                SideView view = sector == null ? null : ViewFor(fog, sector);
                if (sector == null || !tree.Automatic(sector) || !LandingsOnUs(view).TryGetValue(landing.Id, out BaseDefinition aimed) || aimed != b)
                    continue;
                string key = Sim.Invasions.ApproachKey(landing.Id, b.id);
                if (ai.LandingsTold.Contains(key))
                    continue;
                // ((B2 follow-up) Said once a group is sent at it (a guard, an arm, a chase, a shadow, its intercept);
                // aircraft alone: nothing from the sector (the strikes' own lines speak); "nothing able" only when nothing at all acts.)
                // (A shadow is no group sent in: it stays out by the even-odds rule.)
                bool acted = GroupsAt(tree, ai, landing, b).Any(g => !(ai.TaskOf(g) is InterceptTask { Shadow: true }));
                bool flown = ai.Tasks.Any(t => t is AirMissionTask { Mission: AirMission.Strike or AirMission.Spot } air && air.TargetId == landing.Id);
                if (acted)
                {
                    ai.LandingsTold.Add(key);
                    // ((B2 follow-up) Not every ship goes: "reinforcing <base> against the landing.", the landing unsaid while his side holds no
                    // contact on it.)
                    bool held = view.Enemies.FirstOrDefault(e => e.MoverId == landing.Id) is KnownEnemy seen && HeldBySide(view, seen);
                    SectorLine(tree, sector, held ? $"reinforcing {b.name} against the landing." : $"reinforcing {b.name}.", At(b), force: true);
                }
                else if (final && !flown && ai.LandingsUnmetTold.Add(key))
                    SectorLine(tree, sector, $"nothing able to defend {b.name}.", At(b), force: true);
            }
        }
    }
}
