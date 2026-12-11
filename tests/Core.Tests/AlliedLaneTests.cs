using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, package B, rule sheet item 3: hunts and covers earlier: the nearest fitting group hunts the raider and
// patrol aircraft from bases in reach search that stretch; a group covers the lane as soon as it is no longer secure, below 70 %.)
// AI/AlliedLanes, each test with the rule switched off beside it (Commander.AlliedLaneHunts) where the old rule answers differently.
internal static class AlliedLaneTests
{
    private static CampaignDefinition _pacific;

    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The tests' world with Pacific 1985's fleets and sectors, Yokosuka and Vladivostok depots and the lanes drawn and weighed, nothing of
    // red's at sea, red asleep; `fog`: the campaign's fog on.
    private static CampaignSim World(bool fog = false)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.fogOfWar = fog;
            c.Base("yokosuka").depot = true;
            c.Base("vladivostok").depot = true;
        }, evenOdds: true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        sim.Lanes.Update();
        return sim;
    }

    private static void Run(Action test)
    {
        Commander.AlliedLaneHunts = true;
        try
        {
            test();
        }
        finally
        {
            Commander.AlliedLaneHunts = true;
        }
    }

    // A raided stretch's scene: a lane segment of blue's alone (no trunk) whose middle lies in a sector, the sector on Automatic (Hold), every
    // other blue group taken out of it and the nearest blue warship group in port with an ASW ship given to it; a place 20 nm off the
    // segment's middle at sea inside the sector.
    internal sealed class Scene
    {
        public CampaignSim Sim;
        public CommandTree Tree;
        public LaneSegment Segment;
        public CommandNode Region;
        public TaskForce Hunter;
        public GeoPoint Near;
        public string Lane => Missions.LaneName(Segment);
    }

    // `also`: a further test of the segment; `reachNm`: how far from it the hunter may lie.
    internal static Scene Make(bool fog = false, Stance stance = Stance.Hold, Func<CampaignSim, LaneSegment, bool> also = null, double reachNm = 600)
    {
        CampaignSim sim = World(fog);
        CommandTree tree = sim.State.Command;
        foreach (LaneSegment segment in sim.Lanes.Network.SegmentsOf("blue").Where(s => !s.Shared && s.LengthNm >= 40 && sim.State.Sectors.SectorAt(s.Mid) != null)
                     .OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            if (also != null && !also(sim, segment))
                continue;
            string sector = sim.State.Sectors.SectorAt(segment.Mid);
            GeoPoint near = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(segment.Mid, i * 15, 20))
                .FirstOrDefault(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == sector && segment.DistanceNm(p) <= 30);
            TaskForce hunter = sim.State.TaskForces.Where(t => t.SideId == "blue" && !t.AtSea && t.Convoy == null && sim.Lanes.Warship(t) && t.Ships.Any(h => Commander.AswShip(sim.Catalog, h))
                                                              && !t.Ships.Any(h => BattleImportance.IsCapital(sim.Catalog, h))
                                                              && GeoPoint.DistanceNm(t.Position, segment.Mid) <= reachNm)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, segment.Mid)).ThenBy(t => t.Id).FirstOrDefault();
            if (near.Equals(default(GeoPoint)) || hunter == null)
                continue;
            CommandNode region = tree.SectorNode(sector);
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(tree.NodeOf(t.Id))?.SectorId == sector).ToList())
                tree.AssignToSector(sim.State, t.Id, null);
            tree.AssignToSector(sim.State, hunter.Id, sector);
            region.Steering.Stance = stance;
            CommandTree.PlayerSteers(region, CommandRules.StanceKey);
            tree.Set(region, Automation.Automatic);
            tree.Sync(sim.State);
            tree.NodeOf(hunter.Id).ReassignedAt = default;
            foreach (LaneSegment s in sim.Lanes.Network.SegmentsOf("blue"))
                sim.Lanes.StateOf(s).Quality = sim.Lanes.StateOf(s).Target = 100;
            return new Scene { Sim = sim, Tree = tree, Segment = segment, Region = region, Hunter = hunter, Near = near };
        }
        throw new Exception("no lone blue segment in a sector with an ASW group near");
    }

    // A stretch beyond a base guard's reach of every base of blue's: a raider there is no base's threat (its guard not given first).
    private static bool Far(CampaignSim sim, LaneSegment seg) =>
        sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue").All(b => GeoPoint.DistanceNm(sim.State.Position(b), seg.Mid) > Commander.GuardThreatNm + 40);

    private static TaskForce Sub(Scene s, GeoPoint at)
    {
        TaskForce sub = s.Sim.State.TaskForces.First(t => t.Name == "Sovgavan Submarine Brigade");
        Put(s.Sim, sub, at);
        return sub;
    }

    private static void Put(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        if (!t.AtSea)
            sim.Orders.Sortie(t);
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    private static List<string> Told(Scene s, int from) => s.Sim.State.Messages.Skip(from).Where(m => m.SideId == "blue").Select(m => m.Text).ToList();

    private static string Jobs(Scene s) =>
        string.Join(", ", s.Tree.Children(s.Region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => $"{s.Sim.State.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)?.Name}: {n.Job} \"{n.Doing}\""));

    private static CommandNode HunterNode(Scene s) => s.Tree.NodeOf(s.Hunter.Id);

    private static string Line(Scene s, string what) => $"): {s.Hunter.Name} to {what}.";

    // --- The hunt ----------------------------------------------------------------------------------------------------------

    // A red submarine his side holds 20 nm off a lane stretch of an Automatic sector: the sector's ASW group hunts it (its intercept, a Hunt
    // where it is), told once in the sector's voice: "<sector> (<who>): <group> to hunt the submarine raiding the X lane."; kept, not said
    // again. Off: printed (the old intercept's words, or none).
    public static void AHeldSubmarineOnAStretchGetsAnAswHunterAndTheLine() => Run(() =>
    {
        string Once(bool rule)
        {
            Commander.AlliedLaneHunts = rule;
            Scene s = Make();
            TaskForce sub = Sub(s, s.Near);
            int from = s.Sim.State.Messages.Count;
            s.Sim.AI.CommandNow();
            List<string> lines = Told(s, from);
            CommandNode node = HunterNode(s);
            string what = $"rule {(rule ? "on" : "off")}: {Jobs(s)} || {string.Join(" | ", lines.Where(l => l.StartsWith(s.Region.Commander + " (")))}";
            Console.WriteLine("HUNT " + what);
            if (rule)
            {
                Assert.True(node.Job == $"{Commander.InterceptJob}{sub.Id}" && node.Work?.Kind == MissionKind.Hunt && s.Hunter.Ships.Any(h => Commander.AswShip(s.Sim.Catalog, h)),
                            $"the ASW group hunts it ({what})");
                Assert.True(lines.Count(l => l.StartsWith(s.Region.Commander + " (") && l.EndsWith(Line(s, $"hunt the submarine raiding {s.Lane}"))) == 1, $"told once ({what})");
                int again = s.Sim.State.Messages.Count;
                s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
                s.Sim.AI.CommandNow();
                Assert.True(HunterNode(s).Job == node.Job && Told(s, again).All(l => !l.Contains("raiding")), $"kept, not said again ({string.Join(" | ", Told(s, again))})");
            }
            else
                Assert.True(lines.All(l => !l.Contains("raiding")), $"(the old rule: no stretch line: {what})");
            return what;
        }
        Once(true);
        Once(false);
    });

    // An attack on a stretch (the lanes' record of it, a cross on his map, the line his side is told) with no contact: a Hunt box at the attack
    // (InterceptBoxNm), "to hunt on the X lane" (no raider his side holds: no "submarine", no "raider"). Off: no hunt.
    public static void AnAttackWithNoContactGetsAHuntBoxAtTheAttack() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.AlliedLaneHunts = rule;
            Scene s = Make(fog: true);
            s.Sim.State.Intel.Clear();
            GeoPoint at = s.Segment.NearestPoint(s.Near);
            s.Sim.Lanes.RecordSinking("blue", at, s.Sim.State.Now.AddHours(-3), merchants: 0, tonnes: 2000, attack: 1);
            int from = s.Sim.State.Messages.Count;
            s.Sim.AI.CommandNow();
            CommandNode node = HunterNode(s);
            List<string> lines = Told(s, from);
            string what = $"rule {(rule ? "on" : "off")}: {Jobs(s)}; box {(node.Work?.Point is GeoPoint p ? $"{GeoPoint.DistanceNm(p, at):0} nm from the attack, {node.Work.AreaNm:0} nm" : "none")} || {string.Join(" | ", lines)}";
            Console.WriteLine("ATTACK " + what);
            if (rule)
            {
                Assert.True(node.Job == $"{Commander.LaneHuntJob}{s.Segment.Id}" && node.Work?.Kind == MissionKind.Hunt && GeoPoint.DistanceNm(node.Work.Point, at) <= 5
                            && Math.Abs(node.Work.AreaNm - Commander.InterceptBoxNm) < 1e-6, $"a hunt box at the attack ({what})");
                Assert.True(lines.Count(l => l.StartsWith(s.Region.Commander + " (") && l.EndsWith(Line(s, $"hunt on {s.Lane}"))) == 1 && lines.All(l => !l.Contains("submarine raiding") && !l.Contains("raider")),
                            $"\"to hunt on the lane\", no raider named ({what})");
            }
            else
                Assert.True(node.Job?.StartsWith(Commander.LaneHuntJob) != true, $"(the old rule: no hunt: {what})");
        }
    });

    // (A fleet carrier's group and an ASW group both free, the carrier nearer an attack-only stretch: its box (a
    // submarine hunt to a kept-safe group: carriers kept back) goes to the ASW group. Off (Commander.LaneHuntIsBoatHunt): the carrier takes it.)
    public static void ACarrierTakesNoLaneHuntBox() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LaneHuntIsBoatHunt = rule;
            try
            {
                Scene s = Make();
                TaskForce carrier = s.Sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
                GeoPoint at = s.Segment.NearestPoint(s.Near);
                GeoPoint by = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(at, i * 15, 40)).First(p => s.Sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && s.Sim.State.Sectors.SectorAt(p) == s.Region.SectorId);
                Put(s.Sim, carrier, by);
                s.Tree.AssignToSector(s.Sim.State, carrier.Id, s.Region.SectorId);
                s.Tree.Sync(s.Sim.State);
                s.Tree.NodeOf(carrier.Id).ReassignedAt = default;
                s.Sim.Lanes.RecordSinking("blue", at, s.Sim.State.Now.AddHours(-2), merchants: 0, tonnes: 1000, attack: 1);
                s.Sim.AI.CommandNow();
                string key = $"{Commander.LaneHuntJob}{s.Segment.Id}";
                Console.WriteLine($"CARRIER rule {(rule ? "on" : "off")}: {Jobs(s)}");
                if (rule)
                    Assert.True(HunterNode(s).Job == key && s.Tree.NodeOf(carrier.Id).Job != key, $"the ASW group has the box, not the carrier ({Jobs(s)})");
                else
                    Assert.True(s.Tree.NodeOf(carrier.Id).Job == key, $"(off: the carrier takes it: {Jobs(s)})");
            }
            finally
            {
                Commander.LaneHuntIsBoatHunt = true;
            }
        }
    });

    // A red surface group on the stretch: at even odds the sector's group hunts it ("hunt Frunze Group on the X lane"); made far too strong (the
    // Minsk Group joined), nobody hunts it (A3's shadow may take it). Under the fog, unheld: "hunt the raider on the X lane" when his side was
    // told of an attack on the stretch, else "hunt on the X lane"; never its name, never an intelligence report beside it.
    public static void ASurfaceRaiderIsHuntedAtEvenOddsOnly() => Run(() =>
    {
        TaskForce Red(Scene s, bool whole)
        {
            TaskForce frunze = s.Sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            Put(s.Sim, frunze, s.Near);
            Commander c = s.Sim.AI.PlayerCommander;
            if (whole)
            {
                TaskForce minsk = s.Sim.State.TaskForces.First(t => t.Name == "Minsk Group");
                frunze.Ships.AddRange(minsk.Ships);
                minsk.Ships.Clear();
            }
            else
                while (!CommandRules.Accepts(Stance.Hold, c.Strength(s.Hunter), c.Strength(frunze)) && frunze.Ships.Count > 1)
                    frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
            return frunze;
        }
        Scene Make(bool fog = false) => AlliedLaneTests.Make(fog: fog, also: Far, reachNm: 1500);
        Scene even = Make();
        TaskForce red = Red(even, false);
        int from = even.Sim.State.Messages.Count;
        even.Sim.AI.CommandNow();
        List<string> lines = Told(even, from);
        Console.WriteLine($"RAIDER even: {Jobs(even)} || {string.Join(" | ", lines)}");
        Assert.True(HunterNode(even).Job == $"{Commander.InterceptJob}{red.Id}" && lines.Count(l => l.EndsWith(Line(even, $"hunt {red.Name} on {even.Lane}"))) == 1,
                    $"even: hunted, named ({Jobs(even)} || {string.Join(" | ", lines)})");

        Scene strong = Make();
        TaskForce whole = Red(strong, true);
        Commander pc = strong.Sim.AI.PlayerCommander;
        Assert.True(!CommandRules.Accepts(Stance.Hold, pc.Strength(strong.Hunter), pc.Strength(whole)), "(far too strong)");
        strong.Sim.AI.CommandNow();
        Console.WriteLine($"RAIDER strong: {Jobs(strong)} || {string.Join(", ", strong.Tree.Memory.Tasks.Select(t => t.Describe(strong.Sim.State)))}");
        Assert.True(HunterNode(strong).Job != $"{Commander.InterceptJob}{whole.Id}"
                    && !strong.Tree.Memory.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == whole.Id && !t.Shadow), $"below even: nobody hunts it ({Jobs(strong)})");

        foreach (bool told in new[] { true, false })
        {
            Scene fog = Make(fog: true);
            TaskForce unseen = Red(fog, false);
            fog.Sim.State.Intel.Clear();
            if (told)
                fog.Sim.Lanes.RecordSinking("blue", fog.Segment.NearestPoint(fog.Near), fog.Sim.State.Now.AddHours(-2), merchants: 0, tonnes: 1000, attack: 1);
            int at = fog.Sim.State.Messages.Count;
            fog.Sim.AI.CommandNow();
            List<string> said = Told(fog, at);
            Console.WriteLine($"RAIDER unheld, {(told ? "told of an attack" : "no attack")}: {Jobs(fog)} || {string.Join(" | ", said)}");
            string want = told ? $"hunt the raider on {fog.Lane}" : $"hunt on {fog.Lane}";
            Assert.True(HunterNode(fog).Job == $"{Commander.InterceptJob}{unseen.Id}" && said.Count(l => l.StartsWith(fog.Region.Commander + " (") && l.EndsWith(Line(fog, want))) == 1
                        && said.All(l => !l.Contains(unseen.Name) && !l.Contains("intelligence report")), $"unheld: \"{want}\", no name, no report ({string.Join(" | ", said)})");
        }
    });

    // One hunt per stretch: two submarines held on it and an attack there: one named for the stretch, no box hunt beside it.
    public static void OneHuntPerStretch() => Run(() =>
    {
        Scene s = Make();
        TaskForce sub = Sub(s, s.Near);
        TaskForce other = s.Sim.State.TaskForces.First(t => t.SideId == "red" && t != sub && t.Ships.Count > 0 && t.Ships.All(h => s.Sim.Catalog.IsSubmarine(h.UnitIni)));
        GeoPoint near2 = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(s.Segment.Mid, i * 15, 10)).First(p => s.Sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && s.Segment.DistanceNm(p) <= 30);
        Put(s.Sim, other, near2);
        s.Sim.Lanes.RecordSinking("blue", s.Segment.NearestPoint(s.Near), s.Sim.State.Now.AddHours(-1), merchants: 0, tonnes: 500, attack: 1);
        int from = s.Sim.State.Messages.Count;
        s.Sim.AI.CommandNow();
        // (The round's own, kept for the round: read after it.)
        List<Commander.RaidedStretch> raided = s.Sim.AI.PlayerCommander.RaidedStretches(s.Sim.AI.View("blue"), s.Region);
        List<string> lines = Told(s, from);
        Console.WriteLine($"ONE: stretches {string.Join(", ", raided.Select(r => $"{r.Segment.Id}: {r.Raider?.MoverId} {r.What}"))} || {Jobs(s)} || {string.Join(" | ", lines)}");
        Assert.True(raided.Count(r => r.Segment == s.Segment) == 1 && lines.Count(l => l.Contains($"raiding {s.Lane}")) <= 1
                    && s.Tree.Nodes.All(n => n.Job != $"{Commander.LaneHuntJob}{s.Segment.Id}"), $"one hunt for the stretch ({Jobs(s)})");
    });

    // The line outside his post: his post another base's, on no lane through the stretch: silent (the hunt given all the same); his post the
    // base the stretch's lane runs to: said to him though the sector is not his.
    public static void TheLineOutsideHisPostOnlyWhenTheLaneFeedsHisPort() => Run(() =>
    {
        foreach (bool feeds in new[] { false, true })
        {
            Scene s = Make();
            CommandTree tree = s.Tree;
            SupplyLane lane = s.Segment.Lanes[0];
            var onLane = new HashSet<string>(s.Segment.Lanes.SelectMany(l => new[] { l.FromId, l.ToId }));
            BaseDefinition post = feeds ? s.Sim.State.Base(lane.ToId)
                : s.Sim.State.Definition.bases.Where(b => s.Sim.State.OwnerOf(b.id) == "blue" && !onLane.Contains(b.id) && tree.NodeOfBase(b.id) != null).OrderBy(b => b.id, StringComparer.Ordinal).First();
            tree.PlayerNodeId = tree.NodeOfBase(post.id).Id;
            Assert.True(!tree.Inside(HunterNode(s)) && !tree.Inside(s.Region), "(the sector and its group outside his post)");
            TaskForce sub = Sub(s, s.Near);
            int from = s.Sim.State.Messages.Count;
            s.Sim.AI.CommandNow();
            List<string> lines = Told(s, from).Where(l => l.Contains("raiding")).ToList();
            Console.WriteLine($"POST {post.name} ({(feeds ? "on the lane" : "off it")}): {Jobs(s)} || {string.Join(" | ", lines)}");
            Assert.True(HunterNode(s).Job == $"{Commander.InterceptJob}{sub.Id}", $"hunted all the same ({Jobs(s)})");
            Assert.True(feeds ? lines.Count == 1 && lines[0].EndsWith(Line(s, $"hunt the submarine raiding {s.Lane}")) : lines.Count == 0,
                        $"{(feeds ? "said: the lane runs to his base" : "silent")} ({string.Join(" | ", lines)})");
        }
    });

    // A trunk (a segment shared by several lanes) is named by one lane, never "the trunk of the X lane and 2 others": the one running to a
    // base of his post when there is one, else the one to the destination of the highest supply priority.
    public static void ATrunkIsNamedByOneLane() => Run(() =>
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        LaneSegment trunk = sim.Lanes.Network.SegmentsOf("blue").Where(s => s.Shared).OrderBy(s => s.Id, StringComparer.Ordinal).First();
        Commander c = sim.AI.PlayerCommander;
        string plain = c.StretchLaneName(trunk);
        SupplyLane mine = trunk.Lanes.OrderBy(l => l.Key, StringComparer.Ordinal).Last();
        tree.PlayerNodeId = tree.NodeOfBase(mine.ToId).Id;
        string his = c.StretchLaneName(trunk);
        Console.WriteLine($"TRUNK {Missions.LaneName(trunk)} -> \"{plain}\"; his post {mine.ToId}: \"{his}\"");
        Assert.True(trunk.Lanes.Any(l => plain == $"the {l.Name} lane") && !plain.Contains("other") && !plain.Contains("trunk"), $"one lane ({plain})");
        Assert.True(trunk.Lanes.Where(l => l.ToId == mine.ToId || l.FromId == mine.ToId).Any(l => his == $"the {l.Name} lane"), $"his post's lane ({his})");
    });

    // A sector he runs himself: no hunt, no cover by its commander (it has none at work), whatever its lanes.
    public static void ASectorHeRunsIsUntouched() => Run(() =>
    {
        Scene s = Make();
        s.Tree.Set(s.Region, Automation.Manual);
        s.Tree.Sync(s.Sim.State);
        Sub(s, s.Near);
        s.Sim.Lanes.StateOf(s.Segment).Quality = 60;
        s.Sim.AI.CommandNow();
        Assert.True(HunterNode(s).Job == null && HunterNode(s).TaskedBy == 0, $"untouched ({Jobs(s)})");
    });

    // --- The air -------------------------------------------------------------------------------------------------------------

    // Atsugi's patrol aircraft (its commander's) and a raided stretch of an Automatic sector in their reach, no submarine known: its 12-hourly
    // search flies at the stretch's attack with a datum's two aircraft, its Doing "searching the X lane". Off, or the sector his own: toward
    // the enemy's naval base, one aircraft, as before.
    public static void ABaseSearchesARaidedStretchInReach() => Run(() =>
    {
        GeoPoint atsugi = default;
        string Once(bool rule, bool manual)
        {
            Commander.AlliedLaneHunts = rule;
            // (A stretch within 300 nm of Atsugi: its P-3Cs' reach in the tests' catalogue.)
            Scene s = Make(also: (w, seg) => GeoPoint.DistanceNm(w.State.Position(w.State.Base("atsugi")), seg.Mid) <= 300);
            CampaignSim sim = s.Sim;
            atsugi = sim.State.Position(sim.State.Base("atsugi"));
            if (manual)
            {
                s.Tree.Set(s.Region, Automation.Manual);
                s.Tree.Sync(sim.State);
            }
            CommandNode field = s.Tree.NodeOfBase("atsugi");
            s.Tree.Set(field, Automation.Automatic);
            s.Tree.Sync(sim.State);
            GeoPoint at = s.Segment.NearestPoint(s.Near);
            sim.Lanes.RecordSinking("blue", at, sim.State.Now.AddHours(-2), merchants: 0, tonnes: 2000, attack: 1);
            sim.AI.CommandNow();
            List<AirMissionTask> searches = s.Tree.Memory.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Search && sim.State.Squadron(t.SquadronId)?.BaseId == "atsugi").ToList();
            string what = $"rule {(rule ? "on" : "off")}{(manual ? ", the sector his" : "")}: attack {GeoPoint.DistanceNm(atsugi, at):0} nm from Atsugi; Atsugi's searches "
                          + string.Join(", ", searches.Select(t => $"{t.Count} {t.UnitIni} {t.LoadoutName} {GeoPoint.DistanceNm(t.Point, at):0} nm from the attack")) + $"; Doing \"{field.Doing}\"";
            Console.WriteLine("AIR " + what);
            bool atStretch = searches.Any(t => GeoPoint.DistanceNm(t.Point, at) < 1 && t.Count == 2);
            // (Its Doing "searching the X lane" is set as the search is flown; a later look of the same round, its recon, may write over it: printed.)
            if (rule && !manual)
                Assert.True(atStretch, $"at the stretch, two aircraft ({what})");
            else
                Assert.True(!atStretch, $"(not at the stretch: {what})");
            return what;
        }
        Once(true, false);
        Once(false, false);
        Once(true, true);
    });

    // --- Covers ------------------------------------------------------------------------------------------------------------

    // A blue lane at 65 %: covered by the allies' sector (cover:<segment>); off, not (CoverBelow 50). The mirror on red's side, a red lane at
    // 65 % with the enemy's commanders' lane watch (LaneWatchTests' scene, their own rules): no cover (theirs stays under 50 %).
    public static void ALaneAt65IsCoveredByTheAlliesNotByTheEnemy() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.AlliedLaneHunts = rule;
            Scene s = Make();
            s.Sim.Lanes.StateOf(s.Segment).Quality = 65;
            s.Sim.AI.CommandNow();
            Console.WriteLine($"COVER65 rule {(rule ? "on" : "off")}: {Jobs(s)}");
            Assert.True(rule == (HunterNode(s).Job == $"cover:{s.Segment.Id}" && HunterNode(s).Work?.Kind == MissionKind.CoverLane), $"{(rule ? "covered" : "(old: not covered)")} ({Jobs(s)})");
        }
        // (The enemy's, as LaneWatchTests' Fixture: the commander's own lane watch, no game master.)
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.fogOfWar = false;
        definition.ai.gameMaster = false;
        var catalog = new FixedCatalog();
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Now = sim.State.Now.Date.AddDays(1);
        sim.Lanes.Update();
        sim.Attrition.Update();
        SideAiState red = sim.AI.Memory("red");
        red.NextReact = DateTime.MaxValue;
        red.Tasks.Clear();
        LaneSegment theirs = sim.Lanes.Network.SegmentsOf("red").Where(x => !x.Shared && x.LengthNm >= 40).OrderBy(x => x.Id, StringComparer.Ordinal)
            .First(x => x.Lanes.All(l => l.Segments.All(o => o == x || sim.Lanes.StateOf(o).Quality >= Lanes.SecureAt)));
        sim.Lanes.StateOf(theirs).Quality = 65;
        red.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(!red.Tasks.OfType<CoverLaneTask>().Any(c => c.SegmentId == theirs.Id), $"the enemy's at 65 %: no cover ({string.Join(", ", red.Tasks.Select(t => t.Describe(sim.State)))})");
    });

    // No flip near 70 %: covered at 65; at 75 with no threat known let go (its respite begins); at 65 again within LaneCoverRespiteHours not
    // given again; at 45 (under CoverBelow) given again. A submarine known on it keeps the cover at 75. The old rule at 50 flipped (printed):
    // covered at 45, let go at 55, given again at 45 the next round.
    public static void NoCoverFlipNear70() => Run(() =>
    {
        Scene s = Make();
        LaneSegmentState lane = s.Sim.Lanes.StateOf(s.Segment);
        string key = $"cover:{s.Segment.Id}";
        var seen = new List<string>();
        void Round(double q)
        {
            lane.Quality = q;
            s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
            s.Sim.AI.CommandNow();
            seen.Add($"{q:0} %: {HunterNode(s).Job ?? "none"}");
        }
        Round(65);
        Assert.True(HunterNode(s).Job == key, $"65 %: covered ({string.Join("; ", seen)})");
        Round(75);
        Assert.True(HunterNode(s).Job != key && s.Tree.Memory.CoverReleased.ContainsKey(s.Segment.Id), $"75 %: let go ({string.Join("; ", seen)})");
        Round(65);
        Round(69);
        Assert.True(HunterNode(s).Job != key, $"65 %, 69 % within the respite: not given again ({string.Join("; ", seen)})");
        Round(45);
        Assert.True(HunterNode(s).Job == key, $"45 %: given again ({string.Join("; ", seen)})");
        // (A submarine contact counted on it by the lanes (its causes: SubmarineKnown): kept at 75.)
        lane.SubmarineKnown = true;
        Round(75);
        Console.WriteLine($"FLIP new: {string.Join("; ", seen)}");
        Assert.True(HunterNode(s).Job == key, $"75 % with a submarine known on it: kept ({string.Join("; ", seen)})");

        Commander.AlliedLaneHunts = false;
        Scene old = Make();
        LaneSegmentState was = old.Sim.Lanes.StateOf(old.Segment);
        var oldSeen = new List<string>();
        foreach (double q in new[] { 45.0, 55, 45, 55, 45 })
        {
            was.Quality = q;
            old.Sim.State.Now = old.Sim.State.Now.AddMinutes(30);
            old.Sim.AI.CommandNow();
            oldSeen.Add($"{q:0} %: {old.Tree.NodeOf(old.Hunter.Id).Job ?? "none"}");
        }
        Console.WriteLine($"FLIP old: {string.Join("; ", oldSeen)}");
        Assert.True(oldSeen.Count(x => x.Contains("cover:")) >= 2, $"(the old rule flips at 50: {string.Join("; ", oldSeen)})");
    });

    // --- Save ----------------------------------------------------------------------------------------------------------------

    // In the middle: a hunt given and a cover let go (its respite running): saved and loaded, the hunt kept and the respite still holds.
    public static void SavesAndLoadsInTheMiddle() => Run(() =>
    {
        Scene s = Make();
        LaneSegmentState lane = s.Sim.Lanes.StateOf(s.Segment);
        lane.Quality = 65;
        s.Sim.AI.CommandNow();
        lane.Quality = 75;
        s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
        s.Sim.AI.CommandNow();
        Assert.True(s.Tree.Memory.CoverReleased.ContainsKey(s.Segment.Id), $"(let go: {Jobs(s)})");
        TaskForce sub = Sub(s, s.Near);
        s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
        s.Sim.AI.CommandNow();
        Assert.True(HunterNode(s).Job == $"{Commander.InterceptJob}{sub.Id}", $"(hunting: {Jobs(s)})");
        var header = new CampaignSave.Header { CampaignId = s.Sim.State.Definition.Id, CampaignName = s.Sim.State.Definition.name, Name = "B3", PlayerSideId = "blue", CampaignTime = s.Sim.State.Now };
        string saved = CampaignSave.Write(s.Sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, s.Sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"read ({refused})");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        var again = new CampaignSim(loaded, TestWorld.Nav, s.Sim.Catalog);
        again.State.Sectors ??= SectorMap.For(Pacific);
        again.State.Command.Sync(again.State);
        Assert.True(again.State.Command.Memory.CoverReleased.ContainsKey(s.Segment.Id), "the respite kept");
        int from = again.State.Messages.Count;
        again.State.Now = again.State.Now.AddMinutes(30);
        again.AI.CommandNow();
        Assert.True(again.State.Command.NodeOf(s.Hunter.Id).Job == $"{Commander.InterceptJob}{sub.Id}"
                    && again.State.Messages.Skip(from).All(m => !m.Text.Contains("raiding")), $"the hunt kept after the load, not said again ({again.State.Command.NodeOf(s.Hunter.Id).Job})");
    });

    // --- A raid over days (printed for the report) -----------------------------------------------------------------------------

    // Under the fog, a red submarine on the stretch unseen, attacking its traffic every 6 h (LaneAttrition), the sector and every base on
    // Automatic: three days stepped, rule on and off: the lane's quality by day, the jobs given on the stretch, the searches flown at it,
    // whether his side held the boat and whether it was sunk or damaged. Printed; asserted only that it ran.
    public static void ARaidOverThreeDays() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
            Raid(rule, 1);
    });

    // (The same with a second warship group in the sector, so that one can hunt while the other covers.)
    public static void ARaidOverThreeDaysWithTwoGroups() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
            Raid(rule, 2);
    });

    private static void Raid(bool rule, int groups)
    {
        {
            Commander.AlliedLaneHunts = rule;
            Scene s = Make(fog: true, also: Far, reachNm: 1500);
            CampaignSim sim = s.Sim;
            TaskForce second = null;
            if (groups > 1)
            {
                second = sim.State.TaskForces.Where(t => t.SideId == "blue" && t != s.Hunter && !t.AtSea && t.Convoy == null && sim.Lanes.Warship(t)
                                                         && !t.Ships.Any(h => BattleImportance.IsCapital(sim.Catalog, h)) && GeoPoint.DistanceNm(t.Position, s.Segment.Mid) <= 1500)
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, s.Segment.Mid)).ThenBy(t => t.Id).First();
                s.Tree.AssignToSector(sim.State, second.Id, s.Region.SectorId);
                s.Tree.Sync(sim.State);
                s.Tree.NodeOf(second.Id).ReassignedAt = default;
            }
            foreach (CommandNode b in s.Tree.Nodes.Where(n => n.Level == CommandLevel.Base).ToList())
                s.Tree.Set(b, Automation.Automatic);
            s.Tree.Sync(sim.State);
            sim.State.Intel.Clear();
            TaskForce sub = Sub(s, s.Near);
            int ships = sub.Ships.Count;
            var byDay = new List<string>();
            var jobs = new SortedSet<string>(StringComparer.Ordinal);
            int searches = 0;
            var counted = new HashSet<AirMissionTask>();
            DateTime held = default, start = sim.State.Now;
            double low = 100;
            string lastJob = null;
            var timeline = new List<string>();
            var secondJobs = new List<string>();
            int attacksBefore = 0;
            for (int step = 0; step < 3 * 48; step++)
            {
                if (sim.State.PendingEngagement != null)
                    TestWorld.Pass(sim);
                sim.Advance(sim.State.Now.AddMinutes(30));
                // (Its stretch and the segments beside it the boat's attacks may land on: the lowest of them.)
                low = Math.Min(low, sim.Lanes.Network.Near("blue", s.Near, Lanes.CorridorNm + LaneNetwork.SampleNm / 2).Select(x => sim.Lanes.StateOf(x)?.Quality ?? 100).DefaultIfEmpty(100).Min());
                string hunterJob = HunterNode(s)?.Job;
                if (hunterJob != lastJob)
                    timeline.Add($"{(sim.State.Now - start).TotalHours:0} h {hunterJob ?? "none"}");
                lastJob = hunterJob;
                foreach (CommandNode n in s.Tree.Children(s.Region).Where(n => n.Job != null && (n.Job.StartsWith("cover:") || n.Job.StartsWith(Commander.LaneHuntJob) || n.Job == $"{Commander.InterceptJob}{sub.Id}")))
                    jobs.Add($"{n.Job.Split(':')[0]} by {sim.State.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)?.Name}");
                foreach (AirMissionTask t in s.Tree.Memory.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Search && s.Segment.DistanceNm(t.Point) <= Lanes.CorridorNm))
                    if (counted.Add(t))
                        searches++;
                if (held == default && sim.State.IntelOf("blue").Contacts.ContainsKey(sub.Id))
                    held = sim.State.Now;
                if (second != null && s.Tree.NodeOf(second.Id)?.Job is var j2 && secondJobs.LastOrDefault()?.EndsWith($" {j2 ?? "none"}") != true)
                    secondJobs.Add($"{(sim.State.Now - start).TotalHours:0} h {j2 ?? "none"}");
                if ((step + 1) % 48 == 0)
                {
                    int attacks = sim.State.Messages.Count(m => m.SideId == "blue" && (m.Text.Contains(" of shipping on ") || m.Text.Contains(" attacked our traffic on ")) && m.Text.Contains(s.Lane));
                    byDay.Add($"day {(step + 1) / 48}: lowest {low:0} %, at its end {sim.Lanes.Network.Near("blue", s.Near, Lanes.CorridorNm + LaneNetwork.SampleNm / 2).Select(x => sim.Lanes.StateOf(x)?.Quality ?? 100).DefaultIfEmpty(100).Min():0} %, attacks {attacks - attacksBefore}");
                    attacksBefore = attacks;
                    low = 100;
                }
            }
            string tag = $"RAID{(groups > 1 ? "2" : "")} rule {(rule ? "on" : "off")}";
            Console.WriteLine($"{tag}, {s.Hunter.Name}'s jobs: {string.Join("; ", timeline)}{(second != null ? $" | {second.Name}'s jobs: {string.Join("; ", secondJobs)}" : "")}");
            Console.WriteLine($"{tag}, the boat at the end: {(sim.State.TaskForces.Contains(sub) && sub.Ships.Count > 0 ? $"{s.Segment.DistanceNm(sub.Position):0} nm off the lane, {(sub.AtSea ? "at sea" : $"in {sub.PortId}")}" : "sunk")}");
            Console.WriteLine($"{tag}, its lines: {string.Join(" | ", sim.State.Messages.Where(m => m.SideId == "blue" && (m.Text.Contains(s.Hunter.Name) || second != null && m.Text.Contains(second.Name) || m.Text.Contains("lane traffic"))).Select(m => m.Text).Where(t => !t.StartsWith("Sitrep")).Take(16))}");
            string line = $"rule {(rule ? "on" : "off")}: {s.Lane} {string.Join(", ", byDay)}; attacks recorded {sim.State.SeaLanes.Sinkings.Count(x => s.Segment.DistanceNm(x.At) <= Lanes.CorridorNm + 5)}; "
                          + $"jobs on it: {(jobs.Count == 0 ? "none" : string.Join(", ", jobs))}; searches flown at it {searches}; boat held {(held == default ? "never" : $"after {(held - start).TotalHours:0} h")}; "
                          + $"boat {(sim.State.TaskForces.Contains(sub) ? $"{sub.Ships.Count} of {ships} left" : "sunk")}";
            Console.WriteLine(tag + ": " + line);
        }
    }
}
