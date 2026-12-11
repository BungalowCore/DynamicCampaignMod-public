using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, A1, package A's rule sheet, rule 3: the allied commanders plan on the truth;
// straight at it, on intelligence) The player's side's AI commanders (his command tree's nodes on Automatic) plan on the truth:
// asked per commander (Knowledge.Truth's node), never by side id; their own view (SideView.AlliedTruth, built once a round) without the
// submarines his side has not found or what the enemy's bases hold unseen; their tasks' Locate on the truth; his map untouched; and nothing
// told names or places an enemy his side does not hold: "acting on an intelligence report of a contact 150 nm north-east of Guam". Every
// rule shown failing with the tests' switch on (CampaignState.AlliesBlind).
internal static class AlliedTruthTests
{
    // Mid Sea of Japan, open sea.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = Group(sim, name);
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    // The test world under the fog, nothing of red's at sea, red's AI asleep, his side holding no contact; DESRON 15 at sea patrolling round
    // OpenSea, on Automatic (Attack) unless `manual`; the game's odds (TestWorld's evenOdds).
    private static (CampaignSim Sim, TaskForce Desron, CommandNode Node) World(bool manual = false)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true, evenOdds: true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        Assert.True(sim.Missions.Patrol(desron, OpenSea) == null, "(patrol ordered)");
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(desron.Id);
        if (!manual)
        {
            tree.Set(node, Automation.Automatic);
            node.Steering.Stance = Stance.Attack;
        }
        tree.Sync(sim.State);
        sim.State.Intel.Clear();
        return (sim, desron, node);
    }

    // Frunze Group at sea `nm` off DESRON 15 on `bearing`, cut down until DESRON 15 takes it on.
    private static TaskForce Frunze(CampaignSim sim, TaskForce own, double nm, double bearing = 90)
    {
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(own.Position, bearing, nm));
        Commander c = sim.AI.Commander;
        while (!CommandRules.Accepts(Stance.Attack, c.Strength(own), c.Strength(frunze)) && frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        return frunze;
    }

    private static Contact Seen(CampaignSim sim, TaskForce enemy, GeoPoint at, DateTime when, ContactKind kind = ContactKind.Surface, bool identified = true)
    {
        var contact = new Contact { MoverId = enemy.Id, Kind = kind, Position = at, LastSeen = when, Count = enemy.Ships.Count, Identified = identified, SideId = enemy.SideId };
        sim.State.IntelOf("blue").Contacts[enemy.Id] = contact;
        return contact;
    }

    private static AiTask TaskOf(CampaignSim sim, TaskForce group) => sim.State.Command.Memory?.TaskOf(group.Id);

    // A step of his commanders between their rounds: their tasks run (CampaignAI.UpdateCommand), no round.
    private static void Step(CampaignSim sim)
    {
        SideAiState ai = sim.State.Command.Memory;
        ai.NextPlan = ai.NextReact = sim.State.Now.AddHours(1);
        sim.AI.UpdateCommand();
    }

    private static List<string> Told(CampaignSim sim, int from) => sim.State.Messages.Skip(from).Select(m => m.Text).ToList();

    // The question, asked per commander: one on Automatic plans on the truth; the same under his direct control, asked by side id alone or
    // with the switch on, the fog. In Career a node outside his post does whatever its own setting; his post (his) does not.
    public static void TruthIsAskedPerCommander()
    {
        var (sim, _, node) = World(manual: true);
        CampaignState state = sim.State;
        Assert.True(!Knowledge.Truth(state, "blue", node), "under his direct control: the fog");
        state.Command.Set(node, Automation.Automatic);
        Assert.True(Knowledge.Truth(state, "blue", node), "on Automatic: the truth");
        Assert.True(!Knowledge.Truth(state, "blue") && sim.AI.View("blue").FogOfWar, "by side id alone (his map, the Admiralty...): the fog");
        state.AlliesBlind = true;
        Assert.True(!Knowledge.Truth(state, "blue", node), "the switch on: the fog, as before 1.0.5");
        state.AlliesBlind = false;
        Assert.True(Knowledge.Truth(state, "red") && !Knowledge.Thin(state, "blue") && Knowledge.UnitsSweep(state, "blue") == Knowledge.Sweep.Full, "red's and his side's sweep as before");

        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignSim career = TestWorld.NewSim(c =>
        {
            c.fleets = pacific.fleets;
            c.sectors = pacific.sectors;
            c.fogOfWar = true;
        });
        career.State.Sectors = SectorMap.For(pacific);
        CommandTree tree = career.State.Command;
        tree.Sync(career.State);
        CommandNode sea = tree.SectorNode("sea_of_japan");
        CommandNode post = tree.Nodes.First(n => n.Level == CommandLevel.Sector && n != sea);
        career.State.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(career.State, post, tell: false) == null, "(his post elsewhere)");
        tree.Sync(career.State);
        CommandNode outside = tree.Children(sea).First(n => n.Level == CommandLevel.TaskForce);
        outside.Setting = Automation.Manual;
        Assert.True(!tree.Inside(outside) && Knowledge.Truth(career.State, "blue", outside), "Career: a group outside his post, set Manual, plans on the truth");
        Assert.True(!Knowledge.Truth(career.State, "blue", post), "his post: the fog");
    }

    // Their view: every enemy surface group where it is, its make-up known; an enemy submarine only where his side holds it; no enemy group in
    // port and the bases' holdings as his side saw them (none: never looked). His side's own view as before.
    public static void TheTruthViewHoldsNoUnfoundBoatNorUnseenBase()
    {
        var (sim, desron, _) = World();
        CampaignState state = sim.State;
        TaskForce frunze = Frunze(sim, desron, 200);
        TaskForce boats = AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(desron.Position, 0, 150));
        SideView fog = sim.AI.View("blue");
        SideView truth = SideView.AlliedTruth(state, "blue", sim.Detection.KindOf, fog);
        Assert.True(fog.FogOfWar && fog.Enemies.Count == 0, "his view: nothing held");
        Assert.True(truth.Enemies.Any(e => e.MoverId == frunze.Id && GeoPoint.DistanceNm(e.Position, frunze.Position) < 0.01 && e.Identified && e.Count == frunze.Ships.Count),
                    "the truth: Frunze where it is, its make-up known");
        Assert.True(truth.Enemies.All(e => e.MoverId != boats.Id), "the submarines his side has not found: not in it");
        GeoPoint fix = GeoPoint.Offset(boats.Position, 180, 40);
        Seen(sim, boats, fix, state.Now, ContactKind.Submarine);
        SideView found = SideView.AlliedTruth(state, "blue", sim.Detection.KindOf, sim.AI.View("blue"));
        Assert.True(found.Enemies.Any(e => e.MoverId == boats.Id && GeoPoint.DistanceNm(e.Position, fix) < 0.01), "found: where his side holds them, not where they are");
        Assert.True(truth.EnemiesInPort.Count == 0 && truth.Seen == fog, "no enemy group in port; the fog view its companion");
        BaseDefinition field = state.Definition.bases.Where(b => state.OwnerOf(b.id) == "red" && b.kind == BaseKind.AirBase)
            .First(b => state.Squadrons.Any(s => s.BaseId == b.id && s.Airframes.Count > 0));
        Assert.True(sim.AI.Commander.KnownAircraft(truth, field) == sim.AI.Commander.KnownAircraft(fog, field) && sim.AI.Commander.KnownAircraft(fog, field) == 0,
                    $"{field.name}'s aircraft as his side saw them: none ({sim.AI.Commander.KnownAircraft(truth, field)})");
    }

    // The truth view is built at most once a round and only when an AI commander plans: none with every node under his direct control or with
    // the switch on; one for a round of two task forces' and a base's commanders.
    public static void TheTruthViewIsBuiltOnceARound()
    {
        int Builds(bool automatic, bool blind)
        {
            var (sim, desron, node) = World(manual: !automatic);
            sim.State.AlliesBlind = blind;
            CommandTree tree = sim.State.Command;
            if (automatic)
            {
                tree.Set(tree.NodeOf(Group(sim, "SUBRON 15").Id), Automation.Automatic);
                tree.Set(tree.NodeOfBase("kadena"), Automation.Automatic);
                tree.Sync(sim.State);
            }
            Commander command = (Commander)typeof(CampaignAI).GetField("_playerCommand", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sim.AI);
            Func<SideView, SideView> made = command.TruthOf;
            int builds = 0;
            command.TruthOf = fog =>
            {
                builds++;
                return made(fog);
            };
            sim.AI.CommandNow();
            return builds;
        }
        Assert.True(Builds(automatic: false, blind: false) == 0, "every node his: never built");
        int round = Builds(automatic: true, blind: false);
        Assert.True(round == 1, $"two task forces' and a base's commanders: built once ({round})");
        Assert.True(Builds(automatic: true, blind: true) == 0, "the switch on: never built");
    }

    // "A chase is no longer dropped because the contact is 2 h old": a chase of an AI commander's on a contact seen 3 h ago aims where the
    // enemy is now, and follows him; his side's contact stays as it was (his map unchanged). Blind, the old contact lost, the chase is dropped.
    public static void AChaseFollowsTheEnemyWhereHeIs()
    {
        foreach (bool blind in new[] { false, true })
        {
            var (sim, desron, _) = World();
            sim.State.AlliesBlind = blind;
            TaskForce frunze = Frunze(sim, desron, 90);
            GeoPoint old = GeoPoint.Offset(frunze.Position, 270, 40);
            Seen(sim, frunze, old, sim.State.Now.AddHours(-3));
            var chase = new CommandChaseTask { Id = sim.State.NextId(), MoverId = desron.Id, TargetId = frunze.Id, TargetName = frunze.Name, Since = sim.State.Now };
            (sim.State.Command.Memory ??= new SideAiState { SideId = "blue" }).Tasks.Add(chase);
            Step(sim);
            bool on = TaskOf(sim, desron) == chase;
            if (blind)
            {
                Assert.True(!on, "blind: the 3 h old contact lost, the chase dropped");
                continue;
            }
            Assert.True(on && chase.AimedAt is GeoPoint aim && GeoPoint.DistanceNm(aim, frunze.Position) < 0.01, "on the truth: aimed where Frunze is, not where it was seen");
            frunze.Position = GeoPoint.Offset(frunze.Position, 0, 60);
            Step(sim);
            Assert.True(TaskOf(sim, desron) == chase && GeoPoint.DistanceNm(chase.AimedAt.Value, frunze.Position) < 0.01, "and follows it");
            Contact contact = sim.State.IntelOf("blue").Contacts[frunze.Id];
            Assert.True(sim.State.IntelOf("blue").Contacts.Count == 1 && GeoPoint.DistanceNm(contact.Position, old) < 0.01 && contact.LastSeen == sim.State.Now.AddHours(-3),
                        "his side's contact untouched: his map unchanged");
        }
    }

    // Boats must be found: a chase of an AI commander's at an enemy submarine group his side holds no contact on is not aimed at it and ends;
    // held, it is aimed where his side holds it.
    public static void AnUnfoundSubmarineIsNotLocated()
    {
        foreach (bool held in new[] { false, true })
        {
            var (sim, desron, _) = World();
            TaskForce boats = AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(desron.Position, 90, 60));
            GeoPoint fix = GeoPoint.Offset(boats.Position, 0, 15);
            if (held)
                Seen(sim, boats, fix, sim.State.Now, ContactKind.Submarine);
            var chase = new CommandChaseTask { Id = sim.State.NextId(), MoverId = desron.Id, TargetId = boats.Id, TargetName = "an enemy submarine", Since = sim.State.Now };
            (sim.State.Command.Memory ??= new SideAiState { SideId = "blue" }).Tasks.Add(chase);
            Step(sim);
            if (held)
                Assert.True(TaskOf(sim, desron) == chase && chase.AimedAt is GeoPoint aim && GeoPoint.DistanceNm(aim, fix) < 0.01, "held: aimed where his side holds it");
            else
                Assert.True(TaskOf(sim, desron) == null && chase.AimedAt == null, "not found: not located, the chase over");
        }
    }

    // "Straight at it, on intelligence": an AI commander's group goes for an enemy his side does not hold, and says so once as an intelligence
    // report, its name and place unsaid in every line, its Doing and its chase; once his side holds it, today's lines. Blind, no chase.
    public static void TheChaseIsToldAsAnIntelligenceReport()
    {
        foreach (bool blind in new[] { false, true })
        {
            var (sim, desron, node) = World();
            sim.State.AlliesBlind = blind;
            TaskForce frunze = Frunze(sim, desron, 60);
            int told = sim.State.Messages.Count;
            sim.AI.CommandNow();
            if (blind)
            {
                Assert.True(!(TaskOf(sim, desron) is CommandChaseTask), "blind: not chased");
                continue;
            }
            Assert.True(TaskOf(sim, desron) is CommandChaseTask chase && chase.TargetId == frunze.Id, "on the truth: chased");
            List<string> lines = Told(sim, told);
            string report = Commander.IntelReport(sim.State, frunze.Position);
            Assert.True(lines.Count(l => l.StartsWith("DESRON 15 (") && l.EndsWith($"): {report}.")) == 1, $"said once as a report ({string.Join(" | ", lines)})");
            Assert.True(lines.All(l => !l.Contains("Frunze") && !l.Contains("intercepting")), "nothing names it");
            Assert.True(node.Doing == "intercepting a reported contact" && TaskOf(sim, desron).Describe(sim.State) == "DESRON 15: intercepting a reported contact",
                        $"its Doing and its chase unnamed ({node.Doing})");
            sim.AI.CommandNow();
            Assert.True(Told(sim, told).Count(l => l.Contains(report)) == 1, "not said again at the next round");
            Seen(sim, frunze, frunze.Position, sim.State.Now);
            sim.AI.CommandNow();
            Assert.True(((CommandChaseTask)TaskOf(sim, desron)).TargetName == frunze.Name, "held and identified: named from now on");
        }
        // Held from the start: today's line.
        var (seen, group, _) = World();
        TaskForce red = Frunze(seen, group, 60);
        Seen(seen, red, red.Position, seen.State.Now);
        int from = seen.State.Messages.Count;
        seen.AI.CommandNow();
        Assert.True(Told(seen, from).Any(l => l.StartsWith("DESRON 15 (") && l.EndsWith($"): intercepting {red.Name}.")), "held: \"intercepting Frunze Group\", as today");
    }

    // The report's words: the distance from the nearest base of any side, rounded to the nearest 50 nm, an eight-point bearing in words; "off"
    // the base under 25 nm.
    public static void TheIntelligenceReportRoundsAndNamesTheNearestBase()
    {
        CampaignState state = TestWorld.NewSim(c => c.fogOfWar = true).State;
        var shape = new Regex(@"^acting on an intelligence report of a contact (\d+) nm (north|north-east|east|south-east|south|south-west|west|north-west) of (.+)$");
        foreach (double nm in new[] { 30.0, 74.0, 76.0, 137.0, 180.0 })
            foreach (double bearing in new[] { 0.0, 45.0, 100.0, 200.0, 300.0 })
            {
                GeoPoint at = GeoPoint.Offset(OpenSea, bearing, nm);
                BaseDefinition nearest = state.Definition.bases.OrderBy(b => GeoPoint.DistanceNm(state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).First();
                double off = GeoPoint.DistanceNm(state.Position(nearest), at);
                string said = Commander.IntelReport(state, at);
                if (off < Commander.ReportOffNm)
                {
                    Assert.True(said == $"acting on an intelligence report of a contact off {nearest.name}", said);
                    continue;
                }
                Match m = shape.Match(said);
                Assert.True(m.Success && m.Groups[3].Value == nearest.name, $"the shape and the nearest base: {said} ({nearest.name})");
                int n = int.Parse(m.Groups[1].Value);
                Assert.True(n % 50 == 0 && Math.Abs(n - off) <= 25 + 1e-6, $"rounded to 50 nm: {n} for {off:0.0}");
                Assert.True(m.Groups[2].Value == Rescues.CompassWord(GeoPoint.BearingDeg(state.Position(nearest), at)), $"the bearing from the base: {said}");
            }
        BaseDefinition b0 = state.Definition.Base("maizuru");
        Assert.True(Commander.IntelReport(state, state.Position(b0)).EndsWith(" off " + state.Definition.bases
                        .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), state.Position(b0))).ThenBy(b => b.id, StringComparer.Ordinal).First().name), "at a base: off it");
    }

    // A region's hunt of an enemy his side does not hold: "investigate a reported contact" in its order and Doing, the MISSION panel's line
    // without the box's place, the report said once; held, today's "hunting near". Blind, no hunt.
    public static void ARegionInvestigatesAReportedContact()
    {
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        foreach (bool blind in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c =>
            {
                c.fleets = pacific.fleets;
                c.sectors = pacific.sectors;
                c.fogOfWar = true;
            });
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            sim.State.Sectors = SectorMap.For(pacific);
            CommandTree tree = sim.State.Command;
            tree.Sync(sim.State);
            sim.State.AlliesBlind = blind;
            CommandNode region = tree.SectorNode("sea_of_japan");
            GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
            // (Its flotillas at sea off Maizuru, so that the hunt is a mission at once.)
            List<TaskForce> own = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => sim.State.TaskForces.First(t => t.Id == n.MoverId))
                .Where(t => t.Convoy == null && t.Ships.Count > 0).ToList();
            foreach (TaskForce t in own)
                AtSea(sim, t.Name, GeoPoint.Offset(maizuru, 0, 30));
            TaskForce weaker = own.OrderBy(t => sim.AI.Commander.Strength(t)).First();
            TaskForce red = Frunze(sim, weaker, 0);
            red.Position = GeoPoint.Offset(maizuru, 330, 200);
            Assert.True(sim.State.Sectors.SectorAt(red.Position) == "sea_of_japan", "(red inside the sector)");
            sim.State.Intel.Clear();
            tree.Set(region, Automation.Automatic);
            tree.Sync(sim.State);
            int told = sim.State.Messages.Count;
            sim.AI.CommandNow();
            CommandNode hunter = tree.Children(region).FirstOrDefault(n => n.Job == $"{Commander.InterceptJob}{red.Id}");
            if (blind)
            {
                Assert.True(hunter == null, "blind: no hunt");
                continue;
            }
            Assert.True(hunter != null, $"on the truth: hunted ({string.Join(", ", tree.Children(region).Select(n => n.Job))})");
            TaskForce group = sim.State.TaskForces.First(t => t.Id == hunter.MoverId);
            Assert.True(hunter.Doing.EndsWith("to investigate a reported contact") && !hunter.Doing.Contains("Frunze"), $"its order unnamed: {hunter.Doing}");
            string panel = sim.Missions.Describe(group);
            Assert.True(panel?.StartsWith("investigating a reported contact, a box") == true && !panel.Contains("°"), $"the MISSION panel without the place: {panel}");
            List<string> lines = Told(sim, told);
            string report = Commander.IntelReport(sim.State, red.Position);
            Assert.True(lines.Count(l => l == $"{group.Name} ({Commanders.TitleOr(sim.State, hunter)}): {report}.") == 1 && lines.All(l => !l.Contains("Frunze")),
                        $"said once as a report, nothing named ({string.Join(" | ", lines)})");
            // (One report: no sector order beside it, no second report at the next round; the order's own line
            // (Missions) without the place.)
            Assert.True(lines.All(l => !l.Contains(Commander.InvestigateJob) && !l.Contains("°")) && hunter.Reported.Contains(red.Id), $"one report, no place ({string.Join(" | ", lines)})");
            // (The report is the hunt's one line: no order line of Missions' at its hand either.)
            Assert.True(lines.Count(l => l.Contains(group.Name)) == 1, $"one line for the group ({string.Join(" | ", lines)})");
            sim.AI.CommandNow();
            Assert.True(Told(sim, told).Count(l => l.Contains("intelligence report")) == 1, "not said again");
            // (Its enemy moves on: the box follows, nothing told.)
            GeoPoint before = hunter.Work.Point;
            red.Position = GeoPoint.Offset(red.Position, 200, 70);
            Assert.True(sim.State.Sectors.SectorAt(red.Position) == "sea_of_japan", "(still inside)");
            int moved = sim.State.Messages.Count;
            sim.AI.CommandNow();
            Assert.True(GeoPoint.DistanceNm(hunter.Work.Point, before) > Commander.InterceptBoxNm / 2 && Told(sim, moved).All(l => !l.Contains(group.Name)),
                        $"the box followed, nothing told ({string.Join(" | ", Told(sim, moved))})");
            Seen(sim, red, red.Position, sim.State.Now);
            Assert.True(sim.Missions.Describe(group)?.StartsWith("hunting near") == true, $"held: today's line ({sim.Missions.Describe(group)})");
            // ((Item 5) Its order's words follow: held and identified, named.)
            sim.AI.CommandNow();
            Assert.True(hunter.Doing.EndsWith($"to hunt {red.Name}") && hunter.Reported.Count == 0, $"held: its order named ({hunter.Doing}), its report forgotten");
            // (Held, its box moved: no order line again either.)
            before = hunter.Work.Point;
            red.Position = GeoPoint.Offset(red.Position, 20, 70);
            Seen(sim, red, red.Position, sim.State.Now);
            moved = sim.State.Messages.Count;
            sim.AI.CommandNow();
            Assert.True(GeoPoint.DistanceNm(hunter.Work.Point, before) > Commander.InterceptBoxNm / 2 && Told(sim, moved).All(l => !l.Contains($"{group.Name}: hunting")),
                        $"held: the box followed, no order line ({string.Join(" | ", Told(sim, moved))})");
        }
    }

    // The break-off line: no strength figures while an enemy counted is one his side does not hold, why it broke off told as an intelligence
    // report of a stronger force; held but not identified, "outmatched" without figures; held and
    // identified, today's figures. Blind, nothing to break off from.
    public static void TheBreakOffLineShowsNoStrengthUnseen()
    {
        string BrokeOff(bool held, bool blind, bool identified = true)
        {
            var (sim, desron, _) = World();
            sim.State.AlliesBlind = blind;
            TaskForce red = AtSea(sim, "Frunze Group", GeoPoint.Offset(desron.Position, 90, 5));
            red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
            if (held)
                Seen(sim, red, red.Position, sim.State.Now, identified: identified);
            int told = sim.State.Messages.Count;
            sim.AI.CommandNow();
            string line = Told(sim, told).FirstOrDefault(l => l.StartsWith("DESRON 15 (") && l.Contains("broke off"));
            if (line != null && !held && !blind)
                Assert.True(line.Contains($"broke off on an intelligence report of a stronger force {Commander.IntelWhere(sim.State, red.Position)}"), $"why, as a report: {line}");
            return line;
        }
        string unseen = BrokeOff(held: false, blind: false);
        Assert.True(unseen != null && !unseen.Contains("against its"), $"unseen: no figures ({unseen})");
        string unnamed = BrokeOff(held: true, blind: false, identified: false);
        Assert.True(unnamed != null && unnamed.Contains("(outmatched)") && !unnamed.Contains("against its"), $"held, not identified: no figures ({unnamed})");
        string seen = BrokeOff(held: true, blind: false);
        // ((1.0.5, C3) No figures even held and identified: "outmatched" alone.)
        Assert.True(seen != null && seen.Contains("(outmatched)") && !seen.Contains("against its"), $"held and identified: no figures ({seen})");
        Assert.True(BrokeOff(held: false, blind: true) == null, "blind: no break-off");
    }

    // The report is said once per group and enemy: a group whose sector's hunt already told it chases the same
    // enemy without a second line; the memory is saved with the tree and forgotten once his side holds the enemy.
    public static void TheReportIsSaidOncePerGroupAndEnemy()
    {
        var (sim, desron, node) = World();
        TaskForce frunze = Frunze(sim, desron, 60);
        node.Reported.Add(frunze.Id);
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "A1", PlayerSideId = "blue", CampaignTime = sim.State.Now,
        });
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(refused == null && loaded.Command.NodeOf(desron.Id).Reported.Contains(frunze.Id), $"saved with the tree ({refused})");
        int told = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask && Told(sim, told).All(l => !l.Contains("intelligence report")) && node.Doing == "intercepting a reported contact",
                    $"chased, no second report ({string.Join(" | ", Told(sim, told))})");
        Seen(sim, frunze, frunze.Position, sim.State.Now);
        sim.AI.CommandNow();
        Assert.True(node.Reported.Count == 0, "held: forgotten");
    }

    // A carrier kept back from an enemy his side does not hold: "opening the range on an intelligence
    // report of a contact ...", once; held on an old contact, named without a range; held on a fresh one, today's "(N nm off)".
    public static void ACarrierOpensTheRangeOnAReport()
    {
        string Opens(Func<CampaignSim, TaskForce, int> see, out CampaignSim world, out TaskForce enemy)
        {
            var (sim, _, _) = World(manual: true);
            TaskForce carrier = AtSea(sim, "CVBG Kitty Hawk", OpenSea);
            CommandTree tree = sim.State.Command;
            tree.Set(tree.NodeOf(carrier.Id), Automation.Automatic);
            tree.NodeOf(carrier.Id).Steering.Stance = Stance.Attack;
            tree.Sync(sim.State);
            TaskForce frunze = Frunze(sim, carrier, 100);
            see(sim, frunze);
            int told = sim.State.Messages.Count;
            sim.AI.CommandNow();
            (world, enemy) = (sim, frunze);
            Assert.True(TaskOf(sim, carrier) is CommandMoveTask or ReturnTask { KeptClearOf: > 0 }, $"(opens the range: {TaskOf(sim, carrier)?.Describe(sim.State)}; {string.Join(" | ", Told(sim, told))})");
            return Told(sim, told).FirstOrDefault(l => l.StartsWith("CVBG Kitty Hawk ("));
        }
        string unseen = Opens((s, f) => 0, out CampaignSim sim1, out TaskForce red1);
        // ((1.0.5, item 5) His groups here are under his direct control: ", falling back behind <his group>" after it.)
        Assert.True(unseen?.Contains($"): opening the range on an intelligence report of a contact {Commander.IntelWhere(sim1.State, red1.Position)}") == true
                    && (unseen.EndsWith($"{Commander.IntelWhere(sim1.State, red1.Position)}.") || unseen.Contains(", falling back behind ")), $"unseen: {unseen}");
        sim1.State.Command.Memory.Tasks.Clear();
        int from = sim1.State.Messages.Count;
        sim1.AI.CommandNow();
        Assert.True(Told(sim1, from).All(l => !l.Contains("intelligence report")), "said once");
        string stale = Opens((s, f) => { Seen(s, f, GeoPoint.Offset(f.Position, 0, 30), s.State.Now.AddHours(-3)); return 0; }, out _, out TaskForce red2);
        Assert.True(stale?.EndsWith($"): opening the range from {red2.Name}.") == true || stale?.Contains($"): opening the range from {red2.Name}, falling back behind ") == true, $"an old contact: no range ({stale})");
        string fresh = Opens((s, f) => { Seen(s, f, f.Position, s.State.Now); return 0; }, out _, out TaskForce red3);
        Assert.True(fresh != null && fresh.Contains($"opening the range from {red3.Name} (") && fresh.Contains(" nm off)"), $"a fresh contact: today's range ({fresh})");
    }

    // An operation's hunt, its fleet's own or one handed down, at a target his side does not hold: the MISSION
    // panel without the box's place; held, today's "hunting near".
    public static void AnOperationHuntSaysNoPlaceUnseen()
    {
        foreach (bool handed in new[] { false, true })
        {
            var (sim, desron, node) = World();
            TaskForce frunze = Frunze(sim, desron, 120);
            CampaignState state = sim.State;
            var phase = new AdmiraltyOrder { SideId = "blue", OperationId = handed ? 902 : 901, Phase = 1, TargetId = frunze.Id, Kind = OrderKind.FleetAction, Status = OrderStatus.Active };
            if (handed)
            {
                state.Operations.Add(new AdmiraltyOperation { Id = 902, SideId = "blue", Name = "Test", Status = OrderStatus.Active });
                state.AdmiraltyOrders.Add(phase);
            }
            else
            {
                var held = new HeldOperation { HolderId = state.Command.Root.Id, Operation = new AdmiraltyOperation { Id = 901, SideId = "blue", Name = "Test" } };
                held.Phases.Add(phase);
                state.Command.Held.Add(held);
            }
            node.Job = handed ? $"{Admiralty.HandedJob}902:1:0" : "op:901:1:0";
            Assert.True(sim.Missions.Hunt(desron, frunze.Position) == null, "(a hunt round the enemy)");
            string panel = sim.Missions.Describe(desron);
            Assert.True(panel?.StartsWith("investigating a reported contact, a box") == true && !panel.Contains("°"), $"{(handed ? "handed" : "own")}: no place ({panel})");
            // (Its enemy worked out once for the job (CommandNode.HuntedJob): the operation's entry gone, still known.)
            List<HeldOperation> keptHeld = state.Command.Held.ToList();
            List<AdmiraltyOperation> keptOps = state.Operations.ToList();
            state.Command.Held.Clear();
            state.Operations.Clear();
            Assert.True(sim.Missions.Describe(desron)?.StartsWith("investigating a reported contact") == true, "worked out once a job");
            state.Command.Held.AddRange(keptHeld);
            state.Operations.AddRange(keptOps);
            // ((Item 2) Held on a stale contact: named, no place.)
            Seen(sim, frunze, GeoPoint.Offset(frunze.Position, 0, 40), state.Now.AddHours(-3));
            string stale = sim.Missions.Describe(desron);
            Assert.True(stale?.StartsWith($"hunting {frunze.Name}, a box") == true && !stale.Contains("°"), $"a stale contact: named, no place ({stale})");
            Seen(sim, frunze, frunze.Position, state.Now);
            Assert.True(sim.Missions.Describe(desron)?.StartsWith("hunting near") == true, $"held: today's line ({sim.Missions.Describe(desron)})");
        }
    }

    // The air commanders' looks between rounds, an enemy flight up, build no whole truth view: the enemy's
    // flights alone (SideView.AlliedAir); the raid still met.
    public static void LooksBetweenRoundsBuildNoTruthView()
    {
        var (sim, _, _) = World(manual: true);
        CommandTree tree = sim.State.Command;
        CommandNode kadena = tree.NodeOfBase("kadena");
        tree.Set(kadena, Automation.Automatic);
        kadena.Steering.Stance = Stance.Attack;
        tree.Sync(sim.State);
        Squadron regiment = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        sim.Air.Launch(sim.Air.Prepare(regiment, "wp_su-15", "AirToAir", 2, "Raid 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight raid = sim.State.Flights.First(f => f.SideId == "red" && f.Name == "Raid 1");
        raid.Route.Clear();
        Commander command = (Commander)typeof(CampaignAI).GetField("_playerCommand", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sim.AI);
        Func<SideView, SideView> made = command.TruthOf;
        int builds = 0;
        command.TruthOf = fog =>
        {
            builds++;
            return made(fog);
        };
        SideAiState ai = tree.Memory ??= new SideAiState { SideId = "blue" };
        GeoPoint field = sim.State.Position(sim.State.Definition.Base("kadena"));
        foreach (double nm in new[] { 260.0, 230.0, 200.0, 170.0 })
        {
            raid.Position = GeoPoint.Offset(field, 0, nm);
            sim.State.IntelOf("blue").Contacts.Clear();
            sim.State.Now = sim.State.Now.AddMinutes(Commander.ReactEveryMinutes);
            ai.NextPlan = sim.State.Now.AddHours(1);
            ai.NextReact = sim.State.Now;
            sim.AI.UpdateCommand();
        }
        Assert.True(builds == 0, $"no truth view built between rounds ({builds})");
        Assert.True(ai.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Intercept && t.TargetId == raid.Id), "the unseen raid met all the same");
    }

    // A group whose task ended between rounds is seen to on the round's truth brought up to now
    // (SideView.AlliedAgain), no whole truth view built; it still goes for the enemy where he is now.
    public static void AGroupSeenToBetweenRoundsBuildsNoTruthView()
    {
        var (sim, desron, _) = World();
        Commander command = (Commander)typeof(CampaignAI).GetField("_playerCommand", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sim.AI);
        Func<SideView, SideView> made = command.TruthOf;
        int builds = 0;
        command.TruthOf = fog =>
        {
            builds++;
            return made(fog);
        };
        TaskForce frunze = Frunze(sim, desron, 600);
        sim.AI.CommandNow();
        Assert.True(builds == 1 && TaskOf(sim, desron) == null, $"(the round: one view, Frunze out of reach; {builds})");
        // (A chase of a group in port ends at the next step; its group seen to at the step after, Frunze come near meanwhile.)
        TaskForce minsk = Group(sim, "Minsk Group");
        sim.State.Now = sim.State.Now.AddMinutes(10);
        sim.State.Command.Memory.Tasks.Add(new CommandChaseTask { Id = sim.State.NextId(), MoverId = desron.Id, TargetId = minsk.Id, TargetName = "x", Since = sim.State.Now });
        Step(sim);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 60);
        sim.State.Now = sim.State.Now.AddMinutes(10);
        Step(sim);
        Assert.True(builds == 1, $"between rounds: the round's view brought up to now ({builds})");
        Assert.True(TaskOf(sim, desron) is CommandChaseTask { TargetId: var id } && id == frunze.Id, $"and it goes for Frunze ({TaskOf(sim, desron)?.Describe(sim.State)})");
    }

    // A group taken back under his direct control forgets its commander's reports: handed back later, it tells
    // them anew.
    public static void ReportsAreForgottenWhenTakenBack()
    {
        var (sim, desron, node) = World();
        TaskForce frunze = Frunze(sim, desron, 60);
        node.Reported.Add(frunze.Id);
        sim.State.Command.Set(node, Automation.Manual);
        sim.State.Command.Sync(sim.State);
        Assert.True(node.Reported.Count == 0, "taken back: forgotten");
    }

    // (A1's leftover (a)) An operation's hunt whose phase's target is moved to another group under the same job key
    // (Admiralty.FollowHulls, Regrouped): the MISSION panel follows the new target, not the one first worked out; that one unseen, no place.
    public static void AnOperationHuntFollowsItsPhasesNewTarget()
    {
        var (sim, desron, node) = World();
        TaskForce frunze = Frunze(sim, desron, 120);
        TaskForce minsk = AtSea(sim, "Minsk Group", GeoPoint.Offset(desron.Position, 270, 150));
        CampaignState state = sim.State;
        var phase = new AdmiraltyOrder { SideId = "blue", OperationId = 903, Phase = 1, TargetId = frunze.Id, Kind = OrderKind.FleetAction, Status = OrderStatus.Active };
        var held = new HeldOperation { HolderId = state.Command.Root.Id, Operation = new AdmiraltyOperation { Id = 903, SideId = "blue", Name = "Test" } };
        held.Phases.Add(phase);
        state.Command.Held.Add(held);
        node.Job = "op:903:1:0";
        Assert.True(sim.Missions.Hunt(desron, frunze.Position) == null, "(a hunt round the enemy)");
        Seen(sim, frunze, frunze.Position, state.Now);
        Assert.True(sim.Missions.Describe(desron)?.StartsWith("hunting near") == true, $"(Frunze held fresh: today's line, {sim.Missions.Describe(desron)})");
        // (Its phase follows the Minsk Group now, which his side does not hold.)
        phase.TargetId = minsk.Id;
        Assert.True(Commander.HuntedEnemy(state, node) == minsk.Id, "the new target read");
        Assert.True(sim.Missions.Describe(desron)?.StartsWith("investigating a reported contact") == true, $"the new target unseen: no place ({sim.Missions.Describe(desron)})");
    }

    // (A1's leftover (b)) A commander's hunt taken up again after a chase or a port call: his side holding a fresh contact on its
    // enemy, today's "hunting near ..." said again; on a report, quiet as A1 made it.
    public static void ARetakenHuntIsSaidAgainWhenHeldFresh()
    {
        foreach (bool fresh in new[] { true, false })
        {
            var (sim, desron, node) = World();
            // (Far beyond its reach: no chase, only its hunt to take up again.)
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(desron.Position, 90, 450));
            node.Job = $"{Commander.InterceptJob}{frunze.Id}";
            node.Work = new GroupMission { Kind = MissionKind.Hunt, Point = GeoPoint.Offset(desron.Position, 90, 60), AreaNm = Commander.InterceptBoxNm };
            node.FreeHand = false;
            desron.Mission = null;
            if (fresh)
                Seen(sim, frunze, frunze.Position, sim.State.Now);
            int told = sim.State.Messages.Count;
            sim.AI.CommandNow();
            Assert.True(desron.Mission?.Kind == MissionKind.Hunt, $"(its hunt taken up again: {node.Doing})");
            bool said = Told(sim, told).Any(l => l.StartsWith("DESRON 15: hunting near"));
            Assert.True(said == fresh, fresh ? $"held fresh: said again ({string.Join(" | ", Told(sim, told))})" : $"on a report: quiet ({string.Join(" | ", Told(sim, told))})");
        }
    }
}
