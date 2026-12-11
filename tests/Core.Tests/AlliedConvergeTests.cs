using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (1.0.5, A3; package A's rule sheet, rule 2: "Converge on it: groups, submarines and aircraft set out
// from where they are, also across sector borders, timed to arrive in the same battle. An early one waits out of reach for the others. Too weak
// even together: they shadow it and strike from the air instead of charging.") His side's AI commanders' converge (AI/AlliedConverge): who
// goes, when not, the arms holding outside contact range and going in to one battle, the call-off, the shadow, what is said, the save.
internal static class AlliedConvergeTests
{
    private static CampaignDefinition _pacific;

    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private const string Home = "sea_of_japan";

    // Where the enemy is put: the middle of the Sea of Japan, open water beyond the reach of red's fields and bases; where B waits: the
    // Sea of Japan's waters off Hokkaido that are the Japanese Pacific Approaches', some 240 nm from it across open sea (no strait between).
    private static readonly GeoPoint There = new GeoPoint(38.8, 136.2), Off = new GeoPoint(41.0, 140.0);
    internal sealed class Scene
    {
        public CampaignSim Sim;
        public CommandTree Tree;
        public CommandNode Region, Other;
        public TaskForce Red, A, B;
        public List<TaskForce> Guards;
        public SideAiState Ai => Sim.State.Command.Memory;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static void Put(TaskForce t, CampaignSim sim, GeoPoint at)
    {
        if (!t.AtSea)
            sim.Orders.Sortie(t);
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    // Pacific 1985's fleets and sectors on the tests' world, the game's odds (what joins counted), red's AI asleep, nothing of red's at sea,
    // blue's groups at sea sent home, his bases under his direct control; the Sea of Japan and the Japanese Pacific Approaches (B's) on Automatic on
    // Hold, nothing else of ours under them; A (Sea of Japan) and B single ships at sea some 220 nm off the enemy on two bearings; red's Frunze
    // Group with the Minsk Group's ships at `There`, cut down so that A and B together take it on and neither alone (`alone`: A alone does;
    // `whole`: not cut, too strong for both). `redAt`, `bAt`: other places for red and B (B at least `apartNm` from red).
    internal static Scene Make(bool alone = false, bool whole = false, bool fog = false, GeoPoint? redAt = null, GeoPoint? bAt = null, double apartNm = 210)
    {
        GeoPoint there = redAt ?? There, off = bAt ?? Off;
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.fogOfWar = fog;
        }, evenOdds: true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        RhythmTests.AllHome(sim);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        CommandNode region = tree.SectorNode(Home);
        // (B's sector: the one under `off`, beyond red's join range from it (neither counts the other there today).)
        Assert.True(sim.Orders.Nav.IsOpenWater(off, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(off) is string id && id != Home && GeoPoint.DistanceNm(off, there) > apartNm,
                    $"(B's waiting point another sector's open water, beyond red's join range: {sim.State.Sectors.SectorAt(off)}, {GeoPoint.DistanceNm(off, there):0} nm)");
        (GeoPoint At, CommandNode Sector)? other = (off, tree.SectorNode(sim.State.Sectors.SectorAt(off)));
        TaskForce flotilla = Group(sim, "Escort Flotilla 2");
        while (flotilla.Ships.Count > 1)
            sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (flotilla, flotilla.Ships.Count - 1) }, $"{flotilla.Name} {flotilla.Ships.Count}");
        tree.Sync(sim.State);
        TaskForce a = flotilla;
        TaskForce b = sim.State.TaskForces.First(t => t.Name == $"{flotilla.Name} 2");
        GeoPoint aAt = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(there, 180 + i * 15, 220))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == Home && GeoPoint.DistanceNm(p, other.Value.At) > 220);
        Put(a, sim, aAt);
        Put(b, sim, other.Value.At);
        tree.AssignToSector(sim.State, a.Id, Home);
        tree.AssignToSector(sim.State, b.Id, other.Value.Sector.SectorId);
        // (Each sector's base red threatens (the nearest of its bases by the sea within a guard's reach of red), when its guard could hold it
        // (its guard point beyond red's join range): a single of Escort Flotilla 3 at sea there, its guard, so that A and B are free.)
        TaskForce spares = Group(sim, "Escort Flotilla 3");
        while (spares.Ships.Count > 1)
            sim.Orders.FormTaskForce(new List<(TaskForce, int)> { (spares, spares.Ships.Count - 1) }, $"{spares.Name} {spares.Ships.Count}");
        tree.Sync(sim.State);
        var guards = new List<TaskForce>();
        foreach (CommandNode s in new[] { region, other.Value.Sector })
        {
            BaseDefinition threatened = sim.State.Definition.bases
                .Where(x => sim.State.OwnerOf(x.id) == "blue" && sim.State.Sectors.SectorAt(sim.State.Position(x)) == s.SectorId && sim.Missions.GuardPoint(x) != null
                            && GeoPoint.DistanceNm(there, sim.State.Position(x)) <= Commander.GuardThreatNm)
                .OrderBy(x => GeoPoint.DistanceNm(there, sim.State.Position(x))).ThenBy(x => x.id, StringComparer.Ordinal).FirstOrDefault();
            if (threatened == null || GeoPoint.DistanceNm(sim.Missions.GuardPoint(threatened).Value, there) <= ContactRanges.OpenSea.SurfaceJoinNm)
                continue;
            TaskForce guard = guards.Count == 0 ? spares : sim.State.TaskForces.First(t => t.Name == $"{spares.Name} {guards.Count + 1}");
            Put(guard, sim, sim.Missions.GuardPoint(threatened).Value);
            tree.AssignToSector(sim.State, guard.Id, s.SectorId);
            guards.Add(guard);
        }        foreach (CommandNode s in new[] { region, other.Value.Sector })
        {
            s.Steering.Stance = Stance.Hold;
            CommandTree.PlayerSteers(s, CommandRules.StanceKey);
            tree.Set(s, Automation.Automatic);
        }
        foreach (TaskForce t in new[] { a, b }.Concat(guards))
            tree.NodeOf(t.Id).ReassignedAt = default;
        // (His bases under his direct control: no fighter cover or search of theirs over the arms or red makes a contact of its own (a cover
        // flight over a group is a contact's end, its group inside the must-fight ring: Battles.MustFight); the converge's raid has its own test.)
        foreach (CommandNode b0 in tree.Nodes.Where(n => n.Level == CommandLevel.Base))
            tree.Set(b0, Automation.Manual);
        tree.Sync(sim.State);
        TaskForce red = Group(sim, "Frunze Group");
        red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
        Group(sim, "Minsk Group").Ships.Clear();
        Put(red, sim, there);
        Commander c = sim.AI.Commander;
        double sa = c.Strength(a), sb = c.Strength(b);
        if (!whole)
            while (red.Ships.Count > 1 && !CommandRules.Accepts(Stance.Hold, alone ? sa : sa + sb, c.Strength(red)))
                red.Ships.RemoveAt(red.Ships.Count - 1);
        Assert.True(whole ? !CommandRules.Accepts(Stance.Hold, sa + sb, c.Strength(red))
                    : CommandRules.Accepts(Stance.Hold, alone ? sa : sa + sb, c.Strength(red)) && (alone || !CommandRules.Accepts(Stance.Hold, Math.Max(sa, sb), c.Strength(red))),
                    $"(the strengths: A {sa:0}, B {sb:0}, red {c.Strength(red):0} in {red.Ships.Count} ships)");
        return new Scene { Sim = sim, Tree = tree, Region = region, Other = other.Value.Sector, Red = red, A = a, B = b, Guards = guards };
    }

    private static InterceptTask Arm(Scene s, TaskForce t) => s.Ai?.TaskOf(t.Id) as InterceptTask;

    private static TimedAttack Converge(Scene s, bool shadows = false) => s.Ai?.Rhythm.Attacks.FirstOrDefault(a => a.Sector != 0 && a.Over == default && a.Shadowing == shadows);

    private static List<string> Told(Scene s, int from) => s.Sim.State.Messages.Skip(from).Select(m => m.Text).ToList();

    private static string What(Scene s) =>
        $"A {s.A.Name}: {s.Tree.NodeOf(s.A.Id)?.Job} / {s.Ai?.TaskOf(s.A.Id)?.Describe(s.Sim.State)} / {s.Tree.NodeOf(s.A.Id)?.Doing}; "
        + $"B {s.B.Name}: {s.Tree.NodeOf(s.B.Id)?.Job} / {s.Ai?.TaskOf(s.B.Id)?.Describe(s.Sim.State)} / {s.Tree.NodeOf(s.B.Id)?.Doing}; "
        + $"lines: {string.Join(" | ", s.Sim.State.Messages.Select(m => m.Text).Where(m => !m.StartsWith("Sitrep")))}";

    // (Rule 2, "Who"; rule 7) A red group too strong for either of two single ships, one under the Sea of Japan and one under another sector (of
    // another fleet where one is near), even for both: the two set out as one converge from their own sectors, each an InterceptTask at red on
    // the same attack, each keeping its own sector's job; one line from the Sea of Japan's commander, each arm's Doing naming the other.
    public static void TwoSectorsConvergeOnAStrongerEnemy()
    {
        Scene s = Make();
        int told = s.Sim.State.Messages.Count;
        s.Sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null && a.Sector == s.Region.Id, $"a converge formed by the Sea of Japan ({What(s)})");
        Assert.True(Arm(s, s.A) is InterceptTask ta && ta.AttackId == a.Id && ta.TargetId == s.Red.Id && Arm(s, s.B) is InterceptTask tb && tb.AttackId == a.Id && tb.TargetId == s.Red.Id,
                    $"both arms at red, on the same attack ({What(s)})");
        Assert.True(a.ArmIds.Count == 2 && s.Tree.SectorOf(s.Tree.NodeOf(s.B.Id)) == s.Other, "B still its own sector's");
        Assert.True(Told(s, told).Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): 2 groups converging on {s.Red.Name}.")) == 1,
                    $"one line from the sector's commander ({string.Join(" | ", Told(s, told))})");
        Assert.True(s.Tree.NodeOf(s.A.Id).Doing.StartsWith($"converging on {s.Red.Name} with {s.B.Name}") || s.Tree.NodeOf(s.A.Id).Doing == $"holding off {s.Red.Name} for {s.B.Name}",
                    $"A's Doing names red and B ({s.Tree.NodeOf(s.A.Id).Doing})");
        Assert.True(s.Tree.NodeOf(s.B.Id).Doing.Contains(s.Red.Name) && s.Tree.NodeOf(s.B.Id).Doing.Contains(s.A.Name), $"B's Doing ({s.Tree.NodeOf(s.B.Id).Doing})");
        // (Each arm on its own bearing, 60 degrees apart, holding outside red's contact range.)
        InterceptTask armA = Arm(s, s.A), armB = Arm(s, s.B);
        double off = Math.Abs(((armA.HoldBearing.Value - armB.HoldBearing.Value) % 360 + 540) % 360 - 180);
        Assert.True(off >= Rhythm.ArmsApartDeg - 1e-6, $"60 degrees apart ({armA.HoldBearing:0}, {armB.HoldBearing:0})");
        foreach (InterceptTask t in new[] { armA, armB })
            Assert.True(GeoPoint.DistanceNm(t.HoldAt.Value, s.Red.Position) >= s.Sim.AI.Rhythm.HoldNm(s.Red, s.Sim.State.TaskForces.First(g => g.Id == t.MoverId), s.Red.Position) - 1,
                        "its hold point outside red's contact range by the slack");
        // (Kept, not formed twice.)
        int count = s.Ai.Rhythm.Attacks.Count;
        s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
        s.Sim.AI.CommandNow();
        Assert.True(s.Ai.Rhythm.Attacks.Count == count && Converge(s) == a, "the same converge next round");
    }

    // (Rule 2, "When": "When one group is enough, today's single intercept stays") Red cut down until A alone takes it on: A's sector gives
    // it today's single job against red (its intercept, or the guard of the base red threatens), no converge.
    public static void OneGroupEnoughKeepsTheSingleIntercept()
    {
        Scene s = Make(alone: true);
        s.Sim.AI.CommandNow();
        Assert.True(Converge(s) == null && Converge(s, shadows: true) == null, $"no converge ({What(s)})");
        Assert.True(s.Tree.NodeOf(s.A.Id).Job is string job && (job == $"{Commander.InterceptJob}{s.Red.Id}" || job.StartsWith("guard:")), $"A's single job against red: its intercept, or the guard of the base it threatens ({What(s)})");

        // ((A cross-sector single group was never sent) The nearer group too weak alone, the farther one, of another sector,
        // strong enough alone and red's own sector with none: that one sent alone ("<group> to intercept <enemy>."), no converge of the two.)
        Scene t = Make();
        Put(t.A, t.Sim, GeoPoint.Offset(t.Red.Position, GeoPoint.BearingDeg(t.Red.Position, t.A.Position), 205));
        TaskForce spare = t.Sim.State.TaskForces.First(g => g.Name == "Escort Flotilla 3 4" || g.Name == "Escort Flotilla 3 3");
        t.B.Ships.Add(spare.Ships[0]);
        spare.Ships.RemoveAt(0);
        t.Tree.Sync(t.Sim.State);
        Commander c = t.Sim.AI.Commander;
        Assert.True(CommandRules.Accepts(Stance.Hold, c.Strength(t.B), c.Strength(t.Red)) && !CommandRules.Accepts(Stance.Hold, c.Strength(t.A), c.Strength(t.Red)),
                    "(B alone takes red on, A alone does not)");
        int was = t.Sim.State.Messages.Count;
        t.Sim.AI.CommandNow();
        TimedAttack one = Converge(t);
        Assert.True(one != null && one.ArmIds.SequenceEqual(new[] { t.B.Id }) && !(Arm(t, t.A) is InterceptTask), $"B sent alone, A not ({What(t)})");
        Assert.True(Told(t, was).Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): {t.B.Name} to intercept {t.Red.Name}.")) == 1 && Told(t, was).All(m => !m.Contains("groups converging")),
                    $"told for one group ({string.Join(" | ", Told(t, was))})");
        Assert.True(t.Tree.NodeOf(t.B.Id).Doing == $"intercepting {t.Red.Name}" || t.Tree.NodeOf(t.B.Id).Doing.StartsWith("intercepting"), $"its Doing ({t.Tree.NodeOf(t.B.Id).Doing})");
    }

    // (Rule 2, "Who": "Never a group under the player's direct control, ... a carrier or battleship group") B under his direct control, or a
    // carrier group in its place: never an arm (A alone too weak: a shadow instead, no attack).
    public static void NoCarrierNorDirectControlIsAnArm()
    {
        Scene s = Make();
        s.Tree.Set(s.Tree.NodeOf(s.B.Id), Automation.Manual);
        s.Tree.Sync(s.Sim.State);
        s.Sim.AI.CommandNow();
        Assert.True(Converge(s) == null && Arm(s, s.B) == null, $"B under his direct control: no arm ({What(s)})");

        // (A carrier alone in B's place, nearer red than A, red whole: neither an arm nor its shadow; A shadows.)
        Scene c = Make(whole: true);
        TaskForce carrier = Group(c.Sim, "CVBG Kitty Hawk");
        carrier.Ships.RemoveAll(h => !c.Sim.Catalog.Ship(h.UnitIni).HasRole("Carrier"));
        Put(carrier, c.Sim, GeoPoint.Offset(c.Red.Position, GeoPoint.BearingDeg(c.Red.Position, c.B.Position), 205));
        c.Tree.AssignToSector(c.Sim.State, c.B.Id, null);
        c.Tree.AssignToSector(c.Sim.State, carrier.Id, c.Other.SectorId);
        c.Tree.Sync(c.Sim.State);
        Assert.True(!CommandRules.Accepts(Stance.Hold, c.Sim.AI.Commander.Strength(carrier), c.Sim.AI.Commander.Strength(c.Red)), "(the carrier alone no match for red)");
        c.Sim.AI.CommandNow();
        Assert.True(Converge(c) == null && !(c.Ai.TaskOf(carrier.Id) is InterceptTask), $"a carrier: no arm, no shadow ({c.Ai.TaskOf(carrier.Id)?.Describe(c.Sim.State)}; {What(c)})");
    }

    // (Rule 2, "too weak even together": "they shadow it and strike from the air instead of charging") Red whole, too strong for A and B
    // together: no attack; one shadows it, told; the other at its own work.
    public static void TooWeakTogetherOneShadows()
    {
        Scene s = Make(whole: true);
        int told = s.Sim.State.Messages.Count;
        s.Sim.AI.CommandNow();
        Assert.True(Converge(s) == null, $"no attack ({What(s)})");
        TimedAttack shadow = Converge(s, shadows: true);
        Assert.True(shadow != null && shadow.ArmIds.Count == 1, $"a shadow ({What(s)})");
        TaskForce by = s.Sim.State.TaskForces.First(t => t.Id == shadow.ArmIds[0]);
        TaskForce rest = by == s.A ? s.B : s.A;
        Assert.True(Arm(s, by) is InterceptTask { Shadow: true } t && t.TargetId == s.Red.Id && t.HoldAt is GeoPoint at
                    && GeoPoint.DistanceNm(at, s.Red.Position) >= s.Sim.AI.Rhythm.ShadowNm(s.Red, by, s.Red.Position) - 1, $"it holds red's contact range plus the slack ({What(s)})");
        Assert.True(!(Arm(s, rest) is InterceptTask), $"the other not sent at red ({What(s)})");
        Assert.True(Told(s, told).Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): {by.Name} to shadow {s.Red.Name}; too strong to engage.")) == 1,
                    $"told ({string.Join(" | ", Told(s, told))})");
        Assert.True(s.Tree.NodeOf(by.Id).Doing == $"shadowing {s.Red.Name}", $"its Doing ({s.Tree.NodeOf(by.Id).Doing})");
    }

    // (Rule 2, "Go or not": "it is called off: the others break off without going in") Formed; B beaten (stood down after a battle): A alone is
    // below even, the attack called off, told; A's task dropped, not sent at red again at once. Formed again; 24 h on and still not released:
    // called off, told.
    public static void CalledOffWhenAnArmIsBeatenOrItCannotForm()
    {
        Scene s = Make();
        s.Sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null, $"(formed: {What(s)})");

        s.Ai.Retreated[s.B.Id] = s.Sim.State.Now;
        s.Ai.Tasks.RemoveAll(t => t.MoverId == s.B.Id);
        int told = s.Sim.State.Messages.Count;
        s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
        s.Sim.AI.CommandNow();
        Assert.True(a.Over != default && Converge(s) == null, $"called off ({a.Why}; {What(s)})");
        Assert.True(!(Arm(s, s.A) is InterceptTask { AttackId: not 0 }) && InterceptTask.GaveUp(s.Ai, s.Sim.State, s.A.Id, s.Red.Id), $"A broke off, not sent at red again at once ({What(s)})");
        Assert.True(Told(s, told).Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): the attack on {s.Red.Name} is called off ({s.B.Name} was beaten).")) == 1,
                    $"told ({string.Join(" | ", Told(s, told))})");

        Scene late = Make();
        late.Sim.AI.CommandNow();
        TimedAttack b = Converge(late);
        Assert.True(b != null, $"(formed: {What(late)})");
        b.FormedAt = late.Sim.State.Now.AddHours(-Rhythm.ClosingMostHours);
        told = late.Sim.State.Messages.Count;
        late.Sim.AI.CommandNow();
        Assert.True(b.Over != default && Told(late, told).Any(m => m.EndsWith($"): the attack on {late.Red.Name} is called off (it could not form within 24 h).")),
                    $"not formed within 24 h: called off ({b.Why}; {string.Join(" | ", Told(late, told))})");
        Assert.True(!(Arm(late, late.A) is InterceptTask) && !(Arm(late, late.B) is InterceptTask), "both broke off");
    }

    // (Rule 3: "make the friends count include the arms that are coming") A, alone within red's join range and below even by itself, holds on
    // with B coming: plan after plan it keeps its arm's task, never breaking off.
    public static void AnArmCountsTheOthersComing()
    {
        Scene s = Make();
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null, $"(formed: {What(s)})");
        double join = Battles.RangesAt(sim.Orders.Nav, s.Red.Position).SurfaceJoinNm;
        bool near = false;
        for (int i = 0; i < 48 && a.ReleasedAt == default && Arm(s, s.A) is InterceptTask; i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            near |= s.A.AtSea && GeoPoint.DistanceNm(s.A.Position, s.Red.Position) <= join;
            if (a.ReleasedAt == default)
                Assert.True(Arm(s, s.A) is InterceptTask { AttackId: not 0 }, $"{sim.State.Now:HH:mm}: A holds on ({What(s)})");
        }
        Assert.True(near, $"(A came within red's join range: {GeoPoint.DistanceNm(s.A.Position, s.Red.Position):0} nm)");
        Assert.True(sim.State.Messages.All(m => !(m.Text.StartsWith(s.A.Name + " (") && m.Text.Contains("broke off"))), "no break-off");
    }
    // (Rule 2, "How", through the full game loop: "timed to arrive in the same battle. An early one waits out of reach for the others") The two
    // arms from two sectors stepped with the world: until released, neither inside red's contact range; when the contact opens, both in the
    // battle's reach (one battle), the attack released.
    public static void TheArmsGoInToOneBattle()
    {
        Scene s = Make();
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null, $"(formed: {What(s)})");
        DateTime until = sim.State.Now.AddHours(30);
        var trace = new List<string>();
        int reports = sim.State.Reports.Count;
        // (A contact between his commanders' groups and red's is fought by its commander at once, auto-resolved: its report is what is left.)
        bool Fought() => sim.State.Reports.Skip(reports).Any(r => r.Player?.Present.Any(p => p.StartsWith(s.A.Name + ":") || p.StartsWith(s.B.Name + ":")) == true);
        while (sim.State.Now < until && sim.State.PendingEngagement == null && !Fought())
        {
            sim.Advance(sim.State.Now.AddMinutes(5));
            foreach (TaskForce g in new[] { s.A, s.B })
                if (Arm(s, g) is InterceptTask t && t.AttackId == a.Id && t.Released == default && g.AtSea && !Fought())
                {
                    // (The contact range now: the larger of the pair's rings, where a contact opens.)
                    double ring = Math.Max(sim.Battles.RingAgainst(g, s.Red), sim.Battles.RingAgainst(s.Red, g));
                    Assert.True(GeoPoint.DistanceNm(g.Position, s.Red.Position) > ring, $"{g.Name} outside red's contact range until released ({GeoPoint.DistanceNm(g.Position, s.Red.Position):0} nm, ring {ring:0}, {sim.State.Now:HH:mm})");
                }
            trace.Add($"{sim.State.Now:dd HH:mm} A {GeoPoint.DistanceNm(s.A.Position, s.Red.Position):0} {(Arm(s, s.A) is InterceptTask ta ? ta.Released != default ? "go" : "hold" : "-")} "
                      + $"B {GeoPoint.DistanceNm(s.B.Position, s.Red.Position):0} {(Arm(s, s.B) is InterceptTask tb ? tb.Released != default ? "go" : "hold" : "-")} raid {a.RaidDue:HH:mm}/{a.RaidFlown:HH:mm}");
        }
        // (The first battle an arm was in: one his aircraft opened over red, which no arm is in, is not it.)
        BattleReport report = sim.State.Reports.Skip(reports).FirstOrDefault(r => r.Player?.Present.Any(p => p.StartsWith(s.A.Name + ":") || p.StartsWith(s.B.Name + ":")) == true);
        string Trace() => string.Join("; ", trace.TakeLast(16));
        Assert.True(report != null, $"a battle ({a.Why}; released {a.ReleasedAt}, due {a.ContactDue}; {Trace()}; {What(s)})");
        List<string> present = report.Player?.Present ?? new List<string>();
        Assert.True(present.Any(p => p.StartsWith(s.A.Name + ":")) && present.Any(p => p.StartsWith(s.B.Name + ":")),
                    $"both arms in the one battle ({string.Join(", ", present)}; released {a.ReleasedAt:HH:mm}, due {a.ContactDue:HH:mm}; {Trace()})");
        Assert.True(a.ReleasedAt != default, $"released together for it ({Trace()})");
    }
    // (Rule 2, too weak, through the full game loop: "no charge. One group shadows ... for up to 12 h ... After 12 h it is relieved by another
    // group or returns to its station") Red whole: stepped 12 hours, no contact opens, nobody goes inside red's contact range; the shadow holds
    // off it, and after 12 h it is relieved by the other (told) or gone back to its work.
    public static void TooWeakNobodyGoesInAndTheShadowHolds()
    {
        Scene s = Make(whole: true);
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        TimedAttack shadow = Converge(s, shadows: true);
        Assert.True(shadow != null, $"(a shadow: {What(s)})");
        TaskForce first = sim.State.TaskForces.First(t => t.Id == shadow.ArmIds[0]);
        // (Its work, once let go, beyond red from where it shadows: a patrol of his own giving (no sector's job) on red's
        // far side, its straight way there through red.)
        CommandNode firstNode = s.Tree.NodeOf(first.Id);
        GeoPoint beyond = new[] { 200.0, 180, 160, 220, 140 }.Select(nm => GeoPoint.Offset(s.Red.Position, GeoPoint.BearingDeg(first.Position, s.Red.Position), nm))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        firstNode.Job = null;
        firstNode.TaskedBy = 0;
        firstNode.Work = new GroupMission { Kind = MissionKind.Patrol, Point = beyond, AreaNm = Missions.AreaNm };
        int told = sim.State.Messages.Count;
        DateTime start = sim.State.Now, until = start.AddHours(Rhythm.ShadowHours + 8);
        bool held = false, released = false;
        while (sim.State.Now < until)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            // (Let go after 12 h, the first shadow never sails through red's contact range on its way back.)
            if ((sim.State.Now - start).TotalHours >= Rhythm.ShadowHours - 0.25)
            {
                bool now = !(Arm(s, first) is InterceptTask { Shadow: true });
                // (At once: led round red, every point of its way outside red's contact range, before it turns for its work.)
                if (now && !released)
                    Assert.True(s.Ai.TaskOf(first.Id) is CommandMoveTask { Clearing: true } && first.Route.Count > 0
                                && first.Route.All(p => GeoPoint.DistanceNm(p.Point, s.Red.Position) > sim.AI.Rhythm.ShadowNm(s.Red, first, s.Red.Position) - Rhythm.ShadowSlackNm),
                                $"let go: led round red ({s.Ai.TaskOf(first.Id)?.Describe(sim.State)}; {first.Route.Count} points)");
                released |= now;
                if (released && first.AtSea && sim.State.TaskForces.Contains(first))
                    Assert.True(GeoPoint.DistanceNm(first.Position, s.Red.Position) > Math.Max(sim.Battles.RingAgainst(first, s.Red), sim.Battles.RingAgainst(s.Red, first)),
                                $"let go, {first.Name} keeps outside red's contact range ({GeoPoint.DistanceNm(first.Position, s.Red.Position):0} nm at {sim.State.Now:dd HH:mm}; {What(s)})");
                continue;
            }
            Assert.True(sim.State.PendingEngagement == null, $"no contact ({sim.State.Now:dd HH:mm}; {What(s)})");
            foreach (TaskForce g in new[] { s.A, s.B }.Where(g => g.AtSea))
                Assert.True(GeoPoint.DistanceNm(g.Position, s.Red.Position) > sim.AI.Rhythm.HoldNm(s.Red, g, s.Red.Position) - Rhythm.HoldSlackNm,
                            $"{g.Name} never inside red's contact range ({GeoPoint.DistanceNm(g.Position, s.Red.Position):0} nm at {sim.State.Now:dd HH:mm})");
            if ((sim.State.Now - start).TotalHours < Rhythm.ShadowHours - 1 && Arm(s, first) is InterceptTask { Shadow: true }
                && GeoPoint.DistanceNm(first.Position, s.Red.Position) <= sim.AI.Rhythm.ShadowNm(s.Red, first, s.Red.Position) + Rhythm.RingSlackNm)
                held = true;
        }
        Assert.True(held && released, $"the shadow held off red, then was let go ({What(s)})");
        Assert.True(!(Arm(s, first) is InterceptTask { Shadow: true }), $"after 12 h the first shadow let go ({What(s)})");
        TaskForce other = first == s.A ? s.B : s.A;
        bool relieved = Arm(s, other) is InterceptTask { Shadow: true };
        Assert.True(!relieved || Told(s, told).Any(m => m.EndsWith($"): {other.Name} to shadow {s.Red.Name}; too strong to engage.")),
                    $"relieved by the other, told, or back to its work ({string.Join(" | ", Told(s, told))})");
    }

    // (The brief, rule 7: "Nothing may name an enemy his side does not hold") Under the fog, red not held by his side: the line says "a
    // reported contact <where>", no name, and no arm says a report of it again.
    public static void AnUnheldEnemyIsAReportedContact()
    {
        Scene s = Make(fog: true);
        s.Sim.State.Intel.Clear();
        int told = s.Sim.State.Messages.Count;
        s.Sim.AI.CommandNow();
        Assert.True(Converge(s) != null, $"(formed: {What(s)})");
        List<string> lines = Told(s, told);
        string where = Commander.IntelWhere(s.Sim.State, s.Red.Position);
        Assert.True(lines.Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): 2 groups converging on a reported contact {where}.")) == 1, $"a reported contact ({string.Join(" | ", lines)})");
        Assert.True(lines.All(m => !m.Contains(s.Red.Name) && !m.Contains("intelligence report")), $"no name, no second report ({string.Join(" | ", lines)})");
        Assert.True(s.Tree.NodeOf(s.A.Id).Doing.Contains("a reported contact") && !s.Tree.NodeOf(s.A.Id).Doing.Contains(s.Red.Name), $"its Doing ({s.Tree.NodeOf(s.A.Id).Doing})");

        // (Called off, still unheld: "the reported contact", no fresh place.)
        Converge(s).FormedAt = s.Sim.State.Now.AddHours(-Rhythm.ClosingMostHours);
        told = s.Sim.State.Messages.Count;
        s.Sim.AI.CommandNow();
        lines = Told(s, told);
        Assert.True(lines.Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith("): the attack on the reported contact is called off (it could not form within 24 h).")) == 1
                    && lines.All(m => !m.Contains(s.Red.Name) && !m.Contains(" nm ")), $"called off: the reported contact, no place ({string.Join(" | ", lines)})");

        // (("too strong to engage" is a strength tell) Red whole and unheld: its shadow told without the reason, its
        // Doing without a name; once his side holds red (the fog off: everything held), the reason said (TooWeakTogetherOneShadows).)
        Scene w = Make(whole: true, fog: true);
        w.Sim.State.Intel.Clear();
        told = w.Sim.State.Messages.Count;
        w.Sim.AI.CommandNow();
        TimedAttack shadow = Converge(w, shadows: true);
        Assert.True(shadow != null, $"(a shadow: {What(w)})");
        TaskForce by = w.Sim.State.TaskForces.First(t => t.Id == shadow.ArmIds[0]);
        where = Commander.IntelWhere(w.Sim.State, w.Red.Position);
        lines = Told(w, told);
        Assert.True(lines.Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): {by.Name} to shadow a reported contact {where}.")) == 1
                    && lines.All(m => !m.Contains("too strong") && !m.Contains(w.Red.Name)), $"unheld: no reason, no name ({string.Join(" | ", lines)})");
        Assert.True(w.Tree.NodeOf(by.Id).Doing == "shadowing a reported contact", $"its Doing ({w.Tree.NodeOf(by.Id).Doing})");
        Assert.True(w.Ai.TaskOf(by.Id)?.Describe(w.Sim.State)?.Contains(w.Red.Name) != true, "its task's words name nothing");
    }

    // (Rule 2, "How": "nobody goes inside contact range until all arms can be in the SAME battle") Formed; a group of his own (under his direct
    // control) sent at red opens a contact of its own while the arms still hold their rings: neither arm is in that fight, though each one's
    // order names red; it is the converge's own contact they all go into (TheArmsGoInToOneBattle).
    public static void AHoldingArmStaysOutOfAnotherContact()
    {
        Scene s = Make();
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null, $"(formed: {What(s)})");
        for (int i = 0; i < 24 && !(Arm(s, s.A) is InterceptTask ta && ta.HoldAt != null && sim.AI.Rhythm.OnRing(s.Red, s.A, ta)); i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(a.ReleasedAt == default && Arm(s, s.A) is InterceptTask { Released: var r } && r == default, $"(A holding on its ring, not released: {What(s)})");
        TaskForce his = s.Guards.FirstOrDefault() ?? Group(sim, "DESRON 15");
        s.Tree.AssignToSector(sim.State, his.Id, null);
        s.Tree.Set(s.Tree.NodeOf(his.Id), Automation.Manual);
        s.Tree.Sync(sim.State);
        // (On red's far side from both arms, so that neither is inside that contact's must-fight ring: one there would bring its fellow in, as
        // the one battle wants.)
        double ba = GeoPoint.BearingDeg(s.Red.Position, s.A.Position), bb = GeoPoint.BearingDeg(s.Red.Position, s.B.Position);
        double mean = ba + (((bb - ba) % 360 + 540) % 360 - 180) / 2;
        GeoPoint far = new[] { 40.0, 30, 50, 20 }.Select(nm => GeoPoint.Offset(s.Red.Position, mean + 180, nm)).First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        Put(his, sim, far);
        sim.Advance(sim.State.Now.AddMinutes(5));
        Engagement engagement = sim.State.PendingEngagement;
        Assert.True(engagement != null && engagement.Contacts.Contains(his), $"(his own group's contact with red: {engagement?.Contacts.Count})");
        // (Nothing ticked and not offered to him, as in a fight left to his commanders: what joins by its own order alone.)
        engagement.Ticked.Clear();
        engagement.ArmsOffered = false;
        List<Mover> ours = sim.Battles.InReach(engagement, "blue");
        Assert.True(ours.Contains(his) && !ours.Contains(s.A) && !ours.Contains(s.B), $"no holding arm in it ({string.Join(", ", ours.Select(m => $"{m.Name} {GeoPoint.DistanceNm(m.Position, s.Red.Position):0} nm"))})");
    }

    // ((Pre-ticked, not forced) Formed, A holding on its ring; a group of his own (under his direct control) meets red
    // close by on A's side, A inside that contact's must-fight ring: the contact is his, B (its fellow in the fight) ticked for him and in;
    // unticked, B stays out, out of the converge too, and A alone below even, the attack is called off ("<B> left the attack").
    public static void HeKeepsAnArmOutOfHisBattle()
    {
        Scene s = Make();
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null, $"(formed: {What(s)})");
        for (int i = 0; i < 24 && !(Arm(s, s.A) is InterceptTask ta && ta.HoldAt != null && sim.AI.Rhythm.OnRing(s.Red, s.A, ta)); i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(a.ReleasedAt == default && Arm(s, s.A) is InterceptTask, $"(A holding on its ring: {What(s)})");
        TaskForce his = s.Guards.FirstOrDefault() ?? Group(sim, "DESRON 15");
        s.Tree.AssignToSector(sim.State, his.Id, null);
        s.Tree.Set(s.Tree.NodeOf(his.Id), Automation.Manual);
        s.Tree.Sync(sim.State);
        GeoPoint near = new[] { 40.0, 30, 50, 20 }.Select(nm => GeoPoint.Offset(s.Red.Position, GeoPoint.BearingDeg(s.Red.Position, s.A.Position), nm))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        Put(his, sim, near);
        sim.Advance(sim.State.Now.AddMinutes(5));
        Engagement engagement = sim.State.PendingEngagement;
        Assert.True(engagement != null && engagement.Contacts.Contains(his) && engagement.ArmsOffered, $"(his own group's contact with red, offered to him: {engagement?.Contacts.Count})");
        Assert.True(engagement.Ticked.Contains(s.B.Id) && sim.Battles.InReach(engagement, "blue").Contains(s.B), $"B ticked for him, in ({string.Join(", ", engagement.Ticked)})");
        Assert.True(sim.Battles.Tick(engagement, s.B.Id, false) && !sim.Battles.InReach(engagement, "blue").Contains(s.B) && !(Arm(s, s.B) is InterceptTask), "unticked: out, and out of the converge");
        TestWorld.Pass(sim);
        sim.State.TaskForces.Remove(his);
        s.Tree.Sync(sim.State);
        int told = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(Told(s, told).Any(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): the attack on {s.Red.Name} is called off ({s.B.Name} left the attack).")),
                    $"counted as left ({a.Why}; {string.Join(" | ", Told(s, told))})");
    }

    // ((No hold route through the enemy's ring) Red off the Shimonoseki Strait, B south of Shikoku, whose way by sea to
    // its hold point north of red runs through the Inland Sea and the strait inside red's contact range: B is no arm and no shadow.
    public static void NoArmSailsThroughHisRing()
    {
        Scene s = Make(redAt: new GeoPoint(34.5, 131.0), bAt: new GeoPoint(33.14, 133.76), apartNm: 100);
        // (A single in port at the base red threatens most nearly: its guard, so that A is free.)
        TaskForce guard = s.Sim.State.TaskForces.First(t => t.Name.StartsWith("Escort Flotilla 3") && !s.Guards.Contains(t) && t.Ships.Count > 0);
        BaseDefinition threatened = s.Sim.State.Definition.bases
            .Where(x => s.Sim.State.OwnerOf(x.id) == "blue" && x.kind != BaseKind.AirBase && s.Sim.State.Sectors.SectorAt(s.Sim.State.Position(x)) == Home && s.Sim.Missions.GuardPoint(x) != null)
            .OrderBy(x => GeoPoint.DistanceNm(s.Sim.State.Position(x), s.Red.Position)).First();
        guard.PortId = threatened.id;
        guard.Position = s.Sim.State.Position(threatened);
        guard.Route.Clear();
        s.Tree.AssignToSector(s.Sim.State, guard.Id, Home);
        s.Tree.NodeOf(guard.Id).ReassignedAt = default;
        s.Tree.Sync(s.Sim.State);
        s.Sim.AI.CommandNow();
        Assert.True(s.Tree.NodeOf(s.A.Id).Job?.StartsWith("guard:") != true, $"(A free: {What(s)})");
        Assert.True(s.Ai.Rhythm.Attacks.Where(a => a.Sector != 0).All(a => !a.ArmIds.Contains(s.B.Id)) && !(Arm(s, s.B) is InterceptTask), $"B neither arm nor shadow ({What(s)})");
    }

    // ((Career: no silent draft) Career, his post the fleet the Japanese Pacific Approaches are moved under, that sector
    // left on Automatic; the Sea of Japan outside his post: its converge drafts B, and he is told, B named; no line of the outside sector's own.
    public static void HeIsToldWhenHisGroupIsDrafted()
    {
        Scene s = Make();
        CampaignState state = s.Sim.State;
        CommandNode fleet = s.Tree.FleetOf(s.Tree.SectorNode("sea_of_okhotsk"));
        Assert.True(fleet != null && fleet != s.Tree.FleetOf(s.Region), "(another fleet)");
        // (The sector's fleet in the campaign's own definition, which the tree is built from (the shared one: put back after).)
        SectorDefinition def = state.Definition.sectors.First(x => x.id == s.Other.SectorId);
        string was = def.FleetOf("blue");
        def.Fleets["blue"] = fleet.FleetId;
        try
        {
        // (Blue's other groups out of the scene: in Career the theatre's commander puts each group under no sector into one (PlaceTheatresGroups).)
        state.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Convoy == null && t != s.A && t != s.B && !s.Guards.Contains(t));
        state.Mode = CampaignMode.Career;
        Assert.True(Career.SetPlayerNode(state, fleet, tell: false) == null, "(his post that fleet)");
        s.Tree.Set(s.Other, Automation.Automatic);
        s.Tree.Sync(state);
        Assert.True(s.Tree.FleetOf(s.Other) == fleet, "(the sector under that fleet)");
        Assert.True(s.Tree.Inside(s.Tree.NodeOf(s.B.Id)), "(B his)");
        Assert.True(!s.Tree.Inside(s.Region), "(the Sea of Japan not his)");
        Assert.True(s.Tree.Automatic(s.Tree.NodeOf(s.B.Id)) && s.Tree.Automatic(s.Other) && s.Tree.Automatic(s.Region), "(B and both sectors on Automatic)");
        // (His side holds red, identified: in Career his side's picture is its contacts.)
        state.IntelOf("blue").Contacts[s.Red.Id] = new Contact { MoverId = s.Red.Id, Kind = ContactKind.Surface, Position = s.Red.Position, LastSeen = state.Now, Count = s.Red.Ships.Count,
                                                               Identified = true, SideId = "red" };
        int told = state.Messages.Count;
        s.Sim.AI.CommandNow();
        Assert.True(Converge(s) is TimedAttack a && a.ArmIds.Contains(s.B.Id), $"(B drafted: {What(s)})");
        List<string> lines = Told(s, told);
        Assert.True(lines.Count(m => m.StartsWith("Sea of Japan (") && m.EndsWith($"): {s.B.Name} to converge on {s.Red.Name} with {s.A.Name}.")) == 1
                    && lines.All(m => !m.Contains("groups converging")), $"told, B named ({string.Join(" | ", lines)})");
        }
        finally
        {
            def.Fleets["blue"] = was;
        }
    }

    // ((No path searches every round while a shadow holds: the campaign map must never chug) Red whole: a
    // shadow formed; the next round the other group is asked again (the shadow is no longer able: a changed set); a round after that with
    // nothing changed searches no way at all.
    public static void NoWaySearchOnAnUnchangedShadowRound()
    {
        Scene s = Make(whole: true);
        Commander c = s.Sim.AI.PlayerCommander;
        s.Sim.AI.CommandNow();
        Assert.True(Converge(s, shadows: true) != null && c.WaySearches > 0, $"(a shadow, its way searched: {What(s)})");
        s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
        s.Sim.AI.CommandNow();
        int formed = c.Formings, searched = c.WaySearches;
        for (int i = 0; i < 3; i++)
        {
            s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
            s.Sim.AI.CommandNow();
        }
        Assert.True(Converge(s, shadows: true) != null && Converge(s) == null, $"(the shadow holds: {What(s)})");
        Assert.True(c.Formings == formed && c.WaySearches == searched, $"three unchanged rounds: no forming, no way searched ({c.Formings - formed} formings, {c.WaySearches - searched} searches)");
        // (The odds changed (red's strength): formed again once.)
        TaskForce spare = s.Sim.State.TaskForces.First(t => t.SideId == "red" && t != s.Red && t.Ships.Count > 0);
        s.Red.Ships.Add(spare.Ships[0]);
        spare.Ships.RemoveAt(0);
        s.Sim.State.Now = s.Sim.State.Now.AddMinutes(30);
        s.Sim.AI.CommandNow();
        Assert.True(c.Formings == formed + 1, $"the odds changed: formed again once ({c.Formings - formed})");
    }

    // ((A refused single must not leave nothing sent) Red off the Shimonoseki Strait; B, of another sector, strong enough alone but
    // its way to its hold point runs through the strait inside red's range: refused, the converge of several and then the shadow are asked (A
    // shadows), not nothing.
    public static void ARefusedSingleFallsThroughToTheShadow()
    {
        Scene s = Make(redAt: new GeoPoint(34.5, 131.0), bAt: new GeoPoint(33.14, 133.76), apartNm: 100);
        // (No group of red's own sector on him: A under his direct control, in its place C, a single too weak alone or to guard the base red
        // threatens beside him.)
        TaskForce guard = s.Sim.State.TaskForces.First(t => t.Name.StartsWith("Escort Flotilla 3") && !s.Guards.Contains(t) && t.Ships.Count == 1);
        Put(guard, s.Sim, s.A.Position);
        s.Sim.State.TaskForces.Remove(s.A);
        foreach (TaskForce g in s.Guards)
            s.Sim.State.TaskForces.Remove(g);
        s.Guards.Clear();
        // (Red stronger: two ships more.)
        TaskForce extra = s.Sim.State.TaskForces.First(t => t.SideId == "red" && t != s.Red && t.Ships.Count >= 2);
        s.Red.Ships.AddRange(extra.Ships.Take(2));
        extra.Ships.RemoveRange(0, 2);
        s.Tree.Sync(s.Sim.State);
        s.Tree.AssignToSector(s.Sim.State, guard.Id, Home);
        s.Tree.NodeOf(guard.Id).ReassignedAt = default;
        // (B made strong enough alone, DESRON 15's ships one by one; the base red threatens in B's sector guarded by Escort Flotilla 3's other
        // singles together, enough for red, so that B stays free.)
        Commander c = s.Sim.AI.Commander;
        TaskForce desron = Group(s.Sim, "DESRON 15");
        while (desron.Ships.Count > 0 && !CommandRules.Accepts(Stance.Hold, c.Strength(s.B), c.Strength(s.Red)))
        {
            s.B.Ships.Add(desron.Ships[0]);
            desron.Ships.RemoveAt(0);
        }
        BaseDefinition theirs = s.Sim.State.Definition.bases
            .Where(x => s.Sim.State.OwnerOf(x.id) == "blue" && s.Sim.State.Sectors.SectorAt(s.Sim.State.Position(x)) == s.Other.SectorId && s.Sim.Missions.GuardPoint(x) != null
                        && GeoPoint.DistanceNm(s.Red.Position, s.Sim.State.Position(x)) <= Commander.GuardThreatNm)
            .OrderBy(x => GeoPoint.DistanceNm(s.Red.Position, s.Sim.State.Position(x))).FirstOrDefault();
        if (theirs != null)
        {
            List<TaskForce> spares = s.Sim.State.TaskForces.Where(t => t.Name.StartsWith("Escort Flotilla 3") && t != guard && !s.Guards.Contains(t) && t.Ships.Count > 0).ToList();
            TaskForce keeper = spares[0];
            foreach (TaskForce more in spares.Skip(1).Concat(new[] { desron }))
                while (more.Ships.Count > 0 && c.Strength(keeper) < 1.5 * c.Strength(s.Red))
                {
                    keeper.Ships.Add(more.Ships[0]);
                    more.Ships.RemoveAt(0);
                }
            Put(keeper, s.Sim, s.Sim.Missions.GuardPoint(theirs).Value);
            s.Tree.AssignToSector(s.Sim.State, keeper.Id, s.Other.SectorId);
            s.Tree.NodeOf(keeper.Id).ReassignedAt = default;
        }
        s.Tree.Sync(s.Sim.State);
        Assert.True(CommandRules.Accepts(Stance.Hold, c.Strength(s.B), c.Strength(s.Red)) && !CommandRules.Accepts(Stance.Hold, c.Strength(guard), c.Strength(s.Red)),
                    $"(B alone takes red on, C alone does not: {c.Strength(s.B):0}, {c.Strength(guard):0}, red {c.Strength(s.Red):0})");
        s.Sim.AI.CommandNow();
        Assert.True(s.Tree.NodeOf(s.B.Id).Job?.StartsWith("guard:") != true && Converge(s) == null, $"(B free, refused as an arm: {What(s)})");
        Assert.True(Converge(s, shadows: true) is TimedAttack shadow && shadow.ArmIds.Count == 1, $"a shadow, not nothing ({s.Tree.NodeOf(guard.Id).Job} / {s.Ai.TaskOf(guard.Id)?.Describe(s.Sim.State)}; {What(s)})");
    }

    // ((No enemy left unattended) A alone enough by its sector's odds (Hold) but its own commander on Defend, so that its
    // sector did not give it the intercept: it is sent as a converge of one arm, not left alone round after round.
    public static void AnOwnGroupItsSectorDidNotSendIsAsked()
    {
        Scene s = Make(alone: true);
        // (B under his direct control: no other group to send.)
        s.Tree.Set(s.Tree.NodeOf(s.B.Id), Automation.Manual);
        s.Tree.Sync(s.Sim.State);
        CommandNode a = s.Tree.NodeOf(s.A.Id);
        a.Steering.Stance = Stance.Defend;
        CommandTree.PlayerSteers(a, CommandRules.StanceKey);
        Commander c = s.Sim.AI.Commander;
        Assert.True(!CommandRules.Accepts(Stance.Defend, c.Strength(s.A), c.Strength(s.Red)), $"(A alone below its own Defend odds: {c.Strength(s.A):0} to {c.Strength(s.Red):0})");
        s.Sim.AI.CommandNow();
        Assert.True(a.Job != $"{Commander.InterceptJob}{s.Red.Id}", $"(its sector did not give it the intercept: {What(s)})");
        Assert.True(Converge(s) is TimedAttack one && one.ArmIds.Contains(s.A.Id) && Arm(s, s.A) is InterceptTask, $"A sent at red ({What(s)})");
    }

    // ((SailClear: do not sail the last leg into the ring) Red whole, a shadow formed; its work a patrol inside red's
    // range. Let go: led round to the circle, never inside; there it holds, its Doing saying so, and takes up its patrol only once it is clear.
    public static void ALetGoShadowHoldsUntilItsWorkIsClear()
    {
        Scene s = Make(whole: true);
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        TimedAttack shadow = Converge(s, shadows: true);
        Assert.True(shadow != null, $"(a shadow: {What(s)})");
        TaskForce first = sim.State.TaskForces.First(t => t.Id == shadow.ArmIds[0]);
        CommandNode node = s.Tree.NodeOf(first.Id);
        double ring = sim.AI.Rhythm.ShadowNm(s.Red, first, s.Red.Position) - Rhythm.ShadowSlackNm;
        GeoPoint inside = new[] { 30.0, 40, 20, 50 }.Select(nm => GeoPoint.Offset(s.Red.Position, GeoPoint.BearingDeg(first.Position, s.Red.Position) + 90, nm))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        node.Job = null;
        node.TaskedBy = 0;
        node.Work = new GroupMission { Kind = MissionKind.Patrol, Point = inside, AreaNm = Missions.AreaNm };
        ((InterceptTask)s.Ai.TaskOf(first.Id)).ShadowUntil = sim.State.Now;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.CommandNow();
        Assert.True(s.Ai.TaskOf(first.Id) is CommandMoveTask { Clearing: true } clear && GeoPoint.DistanceNm(clear.Point, s.Red.Position) > ring,
                    $"let go: led round to the circle ({s.Ai.TaskOf(first.Id)?.Describe(sim.State)})");
        // (There: its task over. A strong group of his own beside it, so that it holds on there (no odds break-off, which would free it of its
        // work), and its rules to avoid contact, so that it chases nothing: what is left is its work, or holding.)
        GeoPoint at = ((CommandMoveTask)s.Ai.TaskOf(first.Id)).Point;
        s.Ai.Tasks.RemoveAll(t => t.MoverId == first.Id);
        Put(first, sim, at);
        first.Rules = Rules.AvoidContact;
        TaskForce friend = Group(sim, "CVBG Kitty Hawk");
        s.Tree.AssignToSector(sim.State, friend.Id, null);
        s.Tree.Set(s.Tree.NodeOf(friend.Id), Automation.Manual);
        s.Tree.Sync(sim.State);
        Put(friend, sim, at);
        Commander c = sim.AI.Commander;
        while (s.Red.Ships.Count > 1 && 1.5 * c.Strength(s.Red) > c.Strength(first) + c.Strength(friend))
            s.Red.Ships.RemoveAt(s.Red.Ships.Count - 1);
        Assert.True(GeoPoint.DistanceNm(inside, s.Red.Position) < sim.AI.Rhythm.ShadowNm(s.Red, first, s.Red.Position) - Rhythm.ShadowSlackNm, "(its work still inside red's range)");
        for (int i = 0; i < 2; i++)
        {
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
            Assert.True(first.Mission == null && !(s.Ai.TaskOf(first.Id) is InterceptTask) && node.Doing?.StartsWith($"holding outside the range of {s.Red.Name}") == true,
                        $"holds outside, says so ({first.Mission?.Kind}; {node.Doing})");
        }
        // (Red gone far off: its patrol taken up.)
        Put(s.Red, sim, GeoPoint.Offset(inside, GeoPoint.BearingDeg(first.Position, inside), 400));
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.CommandNow();
        Assert.True(first.Mission?.Kind == MissionKind.Patrol, $"clear: on its patrol again ({node.Doing})");
    }

    // ((Untick then re-tick) B unticked out of his battle, then ticked again on the same screen: in the battle and in
    // the converge again, not counted as having left.
    public static void ARetickedArmIsInTheConvergeAgain()
    {
        Scene s = Make();
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null, $"(formed: {What(s)})");
        for (int i = 0; i < 24 && !(Arm(s, s.A) is InterceptTask ta && ta.HoldAt != null && sim.AI.Rhythm.OnRing(s.Red, s.A, ta)); i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        TaskForce his = s.Guards.FirstOrDefault() ?? Group(sim, "DESRON 15");
        s.Tree.AssignToSector(sim.State, his.Id, null);
        s.Tree.Set(s.Tree.NodeOf(his.Id), Automation.Manual);
        s.Tree.Sync(sim.State);
        GeoPoint near = new[] { 40.0, 30, 50, 20 }.Select(nm => GeoPoint.Offset(s.Red.Position, GeoPoint.BearingDeg(s.Red.Position, s.A.Position), nm))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        Put(his, sim, near);
        sim.Advance(sim.State.Now.AddMinutes(5));
        Engagement engagement = sim.State.PendingEngagement;
        Assert.True(engagement != null && engagement.ArmsOffered && engagement.Ticked.Contains(s.B.Id), $"(offered, B ticked: {engagement?.Contacts.Count})");
        Assert.True(sim.Battles.Tick(engagement, s.B.Id, false) && !(Arm(s, s.B) is InterceptTask) && a.StoodOut.Contains(s.B.Id), "(unticked: out)");
        Assert.True(sim.Battles.Tick(engagement, s.B.Id, true), "(ticked again)");
        Assert.True(Arm(s, s.B) is InterceptTask { AttackId: var id } && id == a.Id && !a.StoodOut.Contains(s.B.Id) && sim.Battles.InReach(engagement, "blue").Contains(s.B),
                    $"back in the battle and the converge ({string.Join(",", a.StoodOut)})");
    }

    // (Rule 8: "State must survive a save and a load ..., and an older save must load") Formed: saved and loaded, the converge and its arms as
    // they were, and the next round keeps it; a save from before it (no command memory's rhythm) loads with none.
    public static void AConvergeSavesAndLoads()
    {
        Scene s = Make();
        s.Sim.AI.CommandNow();
        TimedAttack a = Converge(s);
        Assert.True(a != null, $"(formed: {What(s)})");
        var header = new CampaignSave.Header { CampaignId = s.Sim.State.Definition.Id, CampaignName = s.Sim.State.Definition.name, Name = "A3", PlayerSideId = "blue", CampaignTime = s.Sim.State.Now };
        string saved = CampaignSave.Write(s.Sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, s.Sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        TimedAttack back = loaded.Command.Memory.Rhythm.Attacks.FirstOrDefault(x => x.Id == a.Id);
        Assert.True(back != null && back.Sector == a.Sector && back.ArmIds.SequenceEqual(a.ArmIds) && back.FormedAt == a.FormedAt && back.TaskForceId == a.TaskForceId,
                    "the converge as it was");
        Assert.True(loaded.Command.Memory.Tasks.OfType<InterceptTask>().Count(t => t.AttackId == a.Id) == 2, "its arms");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        JObject root = JObject.Parse(saved);
        ((JObject)root["State"]["Command"]["Memory"]).Remove("Rhythm");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), s.Sim.State.Definition, out _, out refused);
        Assert.True(old != null && old.Command.Memory.Rhythm.Attacks.Count == 0, $"an older save: none ({refused})");
    }
}
