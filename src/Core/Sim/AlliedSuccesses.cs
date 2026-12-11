using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.5, C2: successes are told, a line per success) One feed line when a commander of his side on Automatic achieves something, wherever its fleet is, Career and Theatre Commander
    // alike, read from the game's own results where they are decided, never from an intention:
    // - a battle his commanders settled (CommandBattles.Settle: the auto-resolve's own outcome, before it is applied, and the retreat's verdict
    //   after, Battles.EnemiesDrivenOff): enemy ships sunk or damaged (an air strike at sea among them), an enemy group driven off, an enemy
    //   landing turned back (its InvasionTask sent home by the battle, or the report's "thrown back"), a raid on a base met (raiders shot down),
    //   a lane's raider sunk or driven off by the group hunting or covering that lane;
    // - a phase or the end of an operation the fleet holds (AdmiraltyHeld.PhaseDone, EndHeld), a lost base retaken by it ("<base> is ours
    //   again.");
    // - a phase or the end of an operation he handed down: C1's own lines tell those (AdmiraltyHanded), so recorded only.
    // A battle that is his to see (CommandBattles.PlayersBattle: Theatre Commander, his own post in Career) brings its report up to him: recorded
    // only. At most one line per fleet in SuccessLineHours; the successes in between are joined into the next line (Flush). Every success, said or
    // not, is kept SuccessKeepDays for the Admiralty's Situation tab (CampaignState.AlliedSuccesses), with the ships its fleet lost in its
    // commanders' battles (CampaignState.AlliedLosses). Never for a group under his direct control (only commanders' battles are read). An enemy
    // his side does not hold is "a reported contact" or "a submarine", one not identified "an enemy surface group"; a ship is named only once his
    // side has identified her group, else counted.
    internal static class AlliedSuccesses
    {
        // (At most one line per fleet in 3 hours; the overview looks back 3 days.)
        public const double SuccessLineHours = 3;
        public const double SuccessKeepDays = 3;

        // --- The list ------------------------------------------------------------------------------------------------------------

        // A success recorded and, unless `toldElsewhere`, said now or joined into its fleet's next line. Null when it has no fleet.
        internal static AlliedSuccess Record(CampaignState state, CommandNode fleet, CommandNode sector, SuccessKind kind, string what, GeoPoint where,
                                             int sunk = 0, int damaged = 0, int downed = 0, bool toldElsewhere = false, int lost = 0)
        {
            if (fleet == null || string.IsNullOrEmpty(what))
                return null;
            string prefix = sector != null && (kind == SuccessKind.Landing || kind == SuccessKind.Raid) ? $"{fleet.Commander}, {sector.Commander}" : fleet.Commander;
            var entry = new AlliedSuccess
            {
                At = state.Now, FleetId = fleet.Id, SectorId = sector?.Id ?? 0, Commander = Commanders.Who(state, fleet) ?? "", Kind = kind,
                What = what, Text = $"{prefix}: {what}", Sunk = sunk, Damaged = damaged, Downed = downed, Lost = lost, Where = where, ToldElsewhere = toldElsewhere,
                SaidAt = toldElsewhere ? state.Now : default,
            };
            state.AlliedSuccesses.Add(entry);
            Drop(state);
            if (!toldElsewhere)
                Flush(state, fleet.Id);
            return entry;
        }

        // Ships of a fleet's groups lost in its commanders' battle.
        internal static void Lost(CampaignState state, CommandNode fleet, CommandNode sector, int ships)
        {
            if (fleet == null || ships <= 0)
                return;
            state.AlliedLosses.Add(new AlliedLoss { At = state.Now, FleetId = fleet.Id, SectorId = sector?.Id ?? 0, Ships = ships });
        }

        // Every Admiralty step: the waiting successes of a fleet whose last line is SuccessLineHours old said together; the old ones dropped.
        internal static void Step(CampaignState state)
        {
            Drop(state);
            if (!state.AlliedSuccesses.Any(s => s.Waiting))
                return;
            foreach (int fleet in state.AlliedSuccesses.Where(s => s.Waiting).Select(s => s.FleetId).Distinct().ToList())
                Flush(state, fleet);
        }

        private static void Drop(CampaignState state)
        {
            DateTime cut = state.Now.AddDays(-SuccessKeepDays);
            state.AlliedSuccesses.RemoveAll(s => s.At < cut);
            state.AlliedLosses.RemoveAll(l => l.At < cut);
        }

        // The fleet's waiting successes in one line, when its last line was said SuccessLineHours ago or more (or never).
        private static void Flush(CampaignState state, int fleetId)
        {
            List<AlliedSuccess> waiting = state.AlliedSuccesses.Where(s => s.FleetId == fleetId && s.Waiting).ToList();
            if (waiting.Count == 0)
                return;
            DateTime last = state.AlliedSuccesses.Where(s => s.FleetId == fleetId && !s.ToldElsewhere && s.SaidAt != default).Select(s => s.SaidAt).DefaultIfEmpty(default).Max();
            if (last != default && (state.Now - last).TotalHours < SuccessLineHours)
                return;
            List<AlliedSuccess> ranked = waiting.OrderBy(s => Rank(s.Kind)).ThenByDescending(s => s.Sunk).ThenByDescending(s => s.Damaged).ThenByDescending(s => s.Downed)
                .ThenBy(s => s.At).ToList();
            AlliedSuccess lead = ranked[0];
            string line = lead.Text;
            if (ranked.Count > 1)
            {
                List<AlliedSuccess> others = ranked.Skip(1).ToList();
                var totals = new List<string>();
                int sunk = others.Sum(s => s.Sunk), damaged = others.Sum(s => s.Damaged), downed = others.Sum(s => s.Downed);
                if (sunk > 0)
                    totals.Add($"{sunk} ship{(sunk == 1 ? "" : "s")} sunk");
                if (damaged > 0)
                    totals.Add($"{damaged} {(sunk > 0 ? "" : damaged == 1 ? "ship " : "ships ")}damaged");
                if (downed > 0)
                    totals.Add($"{downed} aircraft shot down");
                // ((Tell the cost too) What the others cost.)
                int lost = others.Sum(s => s.Lost);
                if (lost > 0)
                    totals.Add($"{lost} of ours lost");
                line += $" Also {others.Count} more success{(others.Count == 1 ? "" : "es")}{(totals.Count > 0 ? $" ({string.Join(", ", totals)})" : "")}.";
            }
            foreach (AlliedSuccess s in waiting)
                s.SaidAt = state.Now;
            state.Tell(state.PlayerSideId, line, MessageKind.Fleet, MessageLevel.Routine, lead.Where);
        }

        internal static int Rank(SuccessKind kind) => (int)kind;

        // --- What the Situation tab reads (C3) -----------------------------------------------------------------------------------

        // A fleet's (or, with `sector`, a sector's) successes over the last SuccessKeepDays, newest first.
        internal static List<AlliedSuccess> Of(CampaignState state, int fleetId, int sectorId = 0) =>
            state.AlliedSuccesses.Where(s => s.FleetId == fleetId && (sectorId == 0 || s.SectorId == sectorId)).OrderByDescending(s => s.At).ToList();

        // A fleet's "sunk N, lost M" over the last SuccessKeepDays (or a sector's, with `sectorId`).
        internal static (int Sunk, int Lost) Tally(CampaignState state, int fleetId, int sectorId = 0) =>
            (state.AlliedSuccesses.Where(s => s.FleetId == fleetId && (sectorId == 0 || s.SectorId == sectorId)).Sum(s => s.Sunk),
             state.AlliedLosses.Where(l => l.FleetId == fleetId && (sectorId == 0 || l.SectorId == sectorId)).Sum(l => l.Ships));

        // --- A battle his commanders settled -------------------------------------------------------------------------------------

        // What the battle was, read before its outcome is applied (the units and hulls still as they fought).
        internal sealed class Fight
        {
            public readonly List<TaskForce> Ours = new List<TaskForce>();
            public readonly List<Flight> OurFlights = new List<Flight>();
            public readonly List<TaskForce> Enemies = new List<TaskForce>();
            public readonly Dictionary<int, (bool Held, bool Identified)> Known = new Dictionary<int, (bool, bool)>();
            public readonly List<(Hull Hull, TaskForce Group)> Sunk = new List<(Hull, TaskForce)>(), Damaged = new List<(Hull, TaskForce)>();
            public readonly HashSet<int> Landings = new HashSet<int>(), Boats = new HashSet<int>();
            public readonly Dictionary<TaskForce, int> OurLost = new Dictionary<TaskForce, int>();
            public int Downed;
            public string RaidOn;
            public bool AirOnly, SubsOnly;
        }

        // The battle as fought: the groups and flights of his side its commanders run (on Automatic, not his own), the enemy's groups and how his side
        // knows them, the enemy ships sunk and damaged (the outcome's damage above their hulls' before), enemy aircraft shot down and the base a
        // raid among them made for, the enemy landings in it not yet sent home, the ships each of his groups lost. Null with nothing of a commander's.
        // (Never worth the battle: a failure goes to the log and nothing is recorded.)
        internal static Fight Before(CampaignSim sim, Engagement engagement, BattlePlan plan, AutoResolve.Outcome outcome)
        {
            try
            {
                return Read(sim, engagement, plan, outcome);
            }
            catch (Exception e)
            {
                CampaignLogs.Failed?.Invoke($"allied successes: {e}");
                return null;
            }
        }

        private static Fight Read(CampaignSim sim, Engagement engagement, BattlePlan plan, AutoResolve.Outcome outcome)
        {
            CampaignState state = sim.State;
            CommandTree tree = state.Command;
            if (tree == null || engagement == null || !state.IsPlayerSide(engagement.PlayerSideId))
                return null;
            string player = engagement.PlayerSideId;
            var fight = new Fight();
            foreach (Mover m in engagement.Contacts.Where(m => m.SideId == player))
            {
                if (m is TaskForce t && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode node && tree.Automatic(node) && !CommandBattles.RunsHimself(state, t))
                    fight.Ours.Add(t);
                else if (m is Flight f && tree.NodeOfFlight(state, f) is CommandNode fn && tree.Automatic(fn) && !CommandBattles.RunsHimself(state, f))
                    fight.OurFlights.Add(f);
            }
            if (fight.Ours.Count == 0 && fight.OurFlights.Count == 0 && engagement.Landing == null)
                return null;
            bool fog = Intel.Knowledge.SensorsSweep(state);
            foreach (TaskForce enemy in engagement.Contacts.OfType<TaskForce>().Where(t => t.SideId != player))
            {
                fight.Enemies.Add(enemy);
                bool held = !fog || state.IntelOf(player).Contacts.ContainsKey(enemy.Id);
                bool identified = !fog || state.IntelOf(player).Contacts.TryGetValue(enemy.Id, out Contact c) && c.Identified;
                fight.Known[enemy.Id] = (held, identified);
                if (enemy.Ships.Count > 0 && enemy.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)))
                    fight.Boats.Add(enemy.Id);
                if (state.AiSides.TryGetValue(enemy.SideId, out SideAiState ai) && ai.TaskOf(enemy.Id) is InvasionTask landing && !landing.Homeward && !landing.Landed)
                    fight.Landings.Add(enemy.Id);
            }
            if (plan != null && outcome != null)
            {
                foreach (BattleUnit unit in plan.Units)
                {
                    bool gone = outcome.Destroyed.Contains(unit.Tag);
                    if (unit.SideId == player)
                    {
                        if (gone && unit.Hull != null && unit.TaskForce != null && (unit.Kind == BattleUnitKind.Ship || unit.Kind == BattleUnitKind.Submarine))
                            fight.OurLost[unit.TaskForce] = (fight.OurLost.TryGetValue(unit.TaskForce, out int n) ? n : 0) + 1;
                        continue;
                    }
                    if (unit.Kind == BattleUnitKind.Aircraft && gone)
                        fight.Downed++;
                    if (unit.Hull == null || unit.TaskForce == null || unit.Kind != BattleUnitKind.Ship && unit.Kind != BattleUnitKind.Submarine)
                        continue;
                    if (gone)
                        fight.Sunk.Add((unit.Hull, unit.TaskForce));
                    else if (outcome.Damage.TryGetValue(unit.Tag, out double damage) && damage > unit.Hull.Damage + 1e-6)
                        fight.Damaged.Add((unit.Hull, unit.TaskForce));
                }
            }
            // (A raid: an enemy flight in it bound for a base of his side.)
            fight.RaidOn = engagement.Contacts.OfType<Flight>().Where(f => f.SideId != player && f.Mission?.BaseId != null && state.OwnerOf(f.Mission.BaseId) == player)
                .Select(f => state.Base(f.Mission.BaseId)?.name).FirstOrDefault(n => n != null);
            fight.AirOnly = fight.Ours.Count == 0 && fight.OurFlights.Count > 0;
            fight.SubsOnly = fight.Ours.Count > 0 && fight.OurFlights.Count == 0 && fight.Ours.All(t => t.Ships.Count > 0 && t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)));
            return fight;
        }

        // After the battle is applied: its success recorded (said unless `his`: its report comes up to him) and its fleets' losses counted.
        // `reports`: those it made.
        internal static void After(CampaignSim sim, Engagement engagement, Fight fight, IEnumerable<BattleReport> reports, bool his)
        {
            if (fight == null)
                return;
            CampaignState state = sim.State;
            CommandTree tree = state.Command;
            string player = engagement.PlayerSideId;
            foreach (var lost in fight.OurLost)
                if (tree.NodeOf(lost.Key.Id) is CommandNode node)
                    Lost(state, tree.FleetOf(node), tree.SectorOf(node), lost.Value);

            // Whose it is: the fleet with the most of the commanders' groups and flights in it, the sector of its first group.
            var nodes = fight.Ours.Select(t => tree.NodeOf(t.Id)).Concat(fight.OurFlights.Select(f => tree.NodeOfFlight(state, f))).Where(n => n != null && tree.FleetOf(n) != null).ToList();
            BaseDefinition landingBase = engagement.Landing != null && !state.IsPlayerSide(engagement.Landing.AttackerSideId) ? state.Base(engagement.Landing.BaseId) : null;
            if (nodes.Count == 0 && landingBase != null && tree.NodeOfBase(landingBase.id) is CommandNode baseNode && tree.Automatic(baseNode) && tree.FleetOf(baseNode) != null)
                nodes.Add(baseNode);
            if (nodes.Count == 0)
                return;
            CommandNode fleet = nodes.GroupBy(n => tree.FleetOf(n)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Id).First().Key;
            CommandNode first = nodes.First(n => tree.FleetOf(n) == fleet);
            CommandNode sector = tree.SectorOf(first) ?? (landingBase != null ? tree.SectorAt(state, state.Position(landingBase)) : null);

            var drivenOff = new HashSet<int>(sim.Battles.EnemiesDrivenOff.Where(id => fight.Enemies.Any(e => e.Id == id)));
            List<TaskForce> turnedBack = fight.Enemies.Where(e => fight.Landings.Contains(e.Id)
                                                                 && (!state.TaskForces.Contains(e) || state.AiSides.TryGetValue(e.SideId, out SideAiState ai) && ai.TaskOf(e.Id) is InvasionTask l && l.Homeward)).ToList();
            bool thrownBack = landingBase != null && reports.Any(r => r.Landing != null && r.Landing.Contains("thrown back"));
            int sunk = fight.Sunk.Count, damaged = fight.Damaged.Count;
            string results = Results(sim, fight, landing: turnedBack.Count > 0 || thrownBack);
            TaskForce ourGroup = fight.Ours.OrderByDescending(t => t.Ships.Count).ThenBy(t => t.Id).FirstOrDefault();
            string With(string tail) => results.Length > 0 ? $"{tail}, {results}." : $"{tail}.";
            SuccessKind kind;
            string what;
            if (turnedBack.Count > 0 || thrownBack)
            {
                kind = SuccessKind.Landing;
                string force = landingBase != null ? $"the landing force off {landingBase.name}" : "an enemy landing force";
                what = With($"{force} turned back");
            }
            else if (LaneOf(sim, fight) is (TaskForce hunter, string lane) && (sunk > 0 || drivenOff.Count > 0))
            {
                kind = SuccessKind.Lane;
                what = sunk > 0 ? $"{results} on {lane} by {hunter.Name}." : $"{Target(sim, fight,fight.Enemies.Where(e => drivenOff.Contains(e.Id)).ToList())} driven off {lane} by {hunter.Name}.";
            }
            else if (sunk > 0 || damaged > 0)
            {
                kind = SuccessKind.Sea;
                string target = Target(sim, fight,fight.Enemies);
                what = With(fight.AirOnly ? $"air strike on {target}" : ourGroup == null ? $"action with {target}" : fight.SubsOnly ? $"{ourGroup.Name} attacked {target}" : $"{ourGroup.Name} engaged {target}");
            }
            else if (fight.Downed > 0 && fight.RaidOn != null)
            {
                kind = SuccessKind.Raid;
                what = $"the raid on {fight.RaidOn} met, {fight.Downed} raider{(fight.Downed == 1 ? "" : "s")} shot down.";
            }
            else if (drivenOff.Count > 0 && ourGroup != null)
            {
                kind = SuccessKind.DroveOff;
                what = $"{ourGroup.Name} drove off {Target(sim, fight,fight.Enemies.Where(e => drivenOff.Contains(e.Id)).ToList())} {sim.Battles.Where(engagement.Point)}.";
            }
            else
                return;
            // ((The cost told too) The credited fleet's own ships sunk in it, the same count AlliedLosses takes:
            // ", for the loss of 3 of ours.")
            int cost = fight.OurLost.Where(l => tree.NodeOf(l.Key.Id) is CommandNode n && tree.FleetOf(n) == fleet).Sum(l => l.Value);
            if (cost > 0)
                what = $"{what.TrimEnd('.')}, for the loss of {cost} of ours.";
            Record(state, fleet, sector, kind, what, engagement.Point, sunk, damaged, kind == SuccessKind.Raid || kind == SuccessKind.Sea ? fight.Downed : 0, toldElsewhere: his, lost: cost);
        }

        // The group of the commanders' on a lane's hunt or cover in the battle, and that lane's name ("the Yokosuka–Guam lane"); null: none.
        private static (TaskForce, string)? LaneOf(CampaignSim sim, Fight fight)
        {
            CommandTree tree = sim.State.Command;
            foreach (TaskForce t in fight.Ours)
            {
                string job = tree.NodeOf(t.Id)?.Job;
                string segment = job == null ? null : job.StartsWith(Commander.LaneHuntJob, StringComparison.Ordinal) ? job.Substring(Commander.LaneHuntJob.Length)
                    : job.StartsWith("cover:", StringComparison.Ordinal) ? job.Substring("cover:".Length) : null;
                if (segment == null)
                    continue;
                LaneSegment on = sim.Lanes?.Network?.Segment(segment);
                SupplyLane named = on?.Lanes.OrderBy(l => l.Key, StringComparer.Ordinal).FirstOrDefault();
                return (t, named != null ? $"the {named.Name} lane" : "its lane");
            }
            return null;
        }

        // The enemy as his side knows it: a group identified by its name; held, "an enemy surface group" or "an enemy submarine"; not held, "a
        // reported contact" or "a submarine" (rule A1). Two identified: "A and B"; more, or any not identified among several: "3 enemy groups".
        private static string Target(CampaignSim sim, Fight fight, List<TaskForce> enemies)
        {
            if (enemies.Count == 0)
                return "the enemy";
            string One(TaskForce t)
            {
                (bool held, bool identified) = fight.Known.TryGetValue(t.Id, out var k) ? k : (false, false);
                bool boats = fight.Boats.Contains(t.Id);
                return identified ? t.Name : held ? boats ? "an enemy submarine" : "an enemy surface group" : boats ? "a submarine" : Commander.ReportedContact;
            }
            if (enemies.Count == 1)
                return One(enemies[0]);
            if (enemies.Count == 2 && enemies.All(e => fight.Known.TryGetValue(e.Id, out var k) && k.Identified))
                return $"{enemies[0].Name} and {enemies[1].Name}";
            return $"{enemies.Count} enemy groups";
        }

        // "cruiser Sverdlov damaged", "2 landing ships sunk", "1 ship sunk, 1 damaged", "a submarine sunk", "+ 3 aircraft shot down": a ship named
        // by her kind and name once his side has identified her group (two at most), else counted.
        private static string Results(CampaignSim sim, Fight fight, bool landing)
        {
            var parts = new List<string>();
            string Part(List<(Hull Hull, TaskForce Group)> ships, string done, bool after)
            {
                if (ships.Count == 0)
                    return null;
                bool identified = ships.All(s => fight.Known.TryGetValue(s.Group.Id, out var k) && k.Identified);
                // (A landing's landing ships counted as such, as in "2 landing ships sunk".)
                bool lift = landing && identified && ships.All(s => sim.Invasions?.LiftOf(s.Hull) > 0);
                if (identified && !lift && ships.Count <= 2)
                    return $"{string.Join(" and ", ships.Select(s => $"{Kind(sim, s.Hull)} {(string.IsNullOrEmpty(s.Hull.Name) ? sim.Catalog.DisplayName(s.Hull.UnitIni) : s.Hull.Name)}".Trim()))} {done}";
                bool boats = ships.All(s => sim.Catalog.IsSubmarine(s.Hull.UnitIni));
                string noun = boats ? ships.Count == 1 ? "a submarine" : $"{ships.Count} submarines" : lift ? $"{ships.Count} landing ship{(ships.Count == 1 ? "" : "s")}"
                    : after ? $"{ships.Count}" : $"{ships.Count} ship{(ships.Count == 1 ? "" : "s")}";
                return $"{noun} {done}";
            }
            if (Part(fight.Sunk, "sunk", false) is string sunk)
                parts.Add(sunk);
            if (Part(fight.Damaged, "damaged", parts.Count > 0) is string damaged)
                parts.Add(damaged);
            if (fight.Downed > 0 && !(fight.RaidOn != null && fight.Sunk.Count == 0 && fight.Damaged.Count == 0))
                parts.Add($"{fight.Downed} aircraft shot down");
            return string.Join(", ", parts);
        }

        // A ship's kind in a line: "cruiser", "destroyer", "frigate", "submarine", "landing ship"; "" for one the catalogue doesn't sort.
        private static string Kind(CampaignSim sim, Hull hull)
        {
            string category = UnitCategories.OfShip(hull.UnitIni, sim.Catalog.Ship(hull.UnitIni)?.TypeAbbr, sim.State.Definition.replenishment.ContainsKey(hull.UnitIni));
            return category switch
            {
                "Carriers" => "carrier",
                "Battleships" => "battleship",
                "Cruisers" => "cruiser",
                "Destroyers" => "destroyer",
                "Frigates and corvettes" => "frigate",
                "Submarines" => "submarine",
                "Fast attack craft" => "fast attack craft",
                "Amphibious" => "landing ship",
                UnitCategories.Replenishment => "supply ship",
                _ => "",
            };
        }

        // --- Operations ----------------------------------------------------------------------------------------------------------

        // The fleet and sector of an operation's holder (a fleet, or a sector of one); (null, null) for the theatre.
        internal static (CommandNode Fleet, CommandNode Sector) HolderOf(CommandTree tree, CommandNode holder) =>
            holder == null ? (null, null) : holder.Level == CommandLevel.Fleet ? (holder, null) : holder.Level == CommandLevel.Sector ? (tree.FleetOf(holder), holder) : (null, null);
    }
}
