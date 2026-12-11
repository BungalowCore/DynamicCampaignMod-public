using System;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P6, package E, rule 15: something waits on his way too)
// The bait: a task force of his heading for a distraction of the game master's (the end of his route within Rhythm.BaitNm of its lure) is taken
// first by P4's passes, so that the Counter share's own rolls fall on him first; every limit of P4's and P5's stays; only groups he runs
// himself; it counts as his day's one surprise, kept by his ships so that a split or a merge does not reset it. East Asia 1985 as the mod
// ships it, blue played, red taken over (AmbushTests' scenes: DESRON 15 on a route through red's waters that has stood a plan).
internal static class EnemyBaitTests
{
    private const string Red = "red", Blue = "blue";

    // A demonstration of red's shown (something of it made) with its box `nm` off the end of his route.
    private static EnemyLanding Lure(AmbushTests.Scene s, double nm)
    {
        GeoPoint end = s.His.Route[s.His.Route.Count - 1].Point;
        var d = new EnemyLanding { Key = "red:distraction:bait", Kind = EnemyLanding.Demonstration, Point = GeoPoint.Offset(end, 90, nm), ShowAt = s.Sim.State.Now, DecidedAt = s.Sim.State.Now };
        d.ArrivalIds.Add(-1);
        s.Sim.AI.Memory(Red).Distractions.Add(d);
        return d;
    }

    // `name` of his stopped at sea 40-120 nm behind DESRON 15 in the same region (open water), clear of the points ahead of him.
    private static TaskForce Behind(AmbushTests.Scene s, string name)
    {
        CampaignSim sim = s.Sim;
        double away = GeoPoint.BearingDeg(s.End, s.Start);
        foreach (double nm in new[] { 40.0, 60, 80, 120 })
            foreach (double off in new[] { 0.0, 30, -30, 60, -60 })
            {
                GeoPoint at = GeoPoint.Offset(s.Start, away + off, nm);
                if (sim.Orders.Nav.IsOpenWater(at, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(sim.State, at) == s.Region)
                    return RhythmTests.AtSea(sim, name, at);
            }
        throw new InvalidOperationException($"no place for {name} behind {s.His.Name}");
    }

    // The clock moved on by minutes until the arrival's ambush roll at `his` is `ambush` and the timed attack's roll is off (the bait is
    // P4's own rolls as today: the attack's is the other way it may come).
    private static void Roll(CampaignSim sim, TaskForce his, bool ambush = true)
    {
        SideAiState red = sim.AI.Memory(Red);
        DateTime start = sim.State.Now;
        int minute = 0;
        while (Rhythm.AmbushRoll(sim.State, Red, his.Id, $"a{red.ArrivalsMade + 1}", Rhythm.Of(sim.State).Counter) != ambush
               || Rhythm.AttackRoll(sim.State, Red, his.Id, Rhythm.Of(sim.State).Counter))
            sim.State.Now = start.AddMinutes(++minute);
    }

    // An everyday arrival drawn in his region as Everyday draws it (no target given: TargetFor's order), the region measured first.
    private static Arrival Draw(AmbushTests.Scene s)
    {
        CampaignSim sim = s.Sim;
        SideAiState red = sim.AI.Memory(Red);
        sim.AI.Rhythm.Measure(Red, red);
        RegionPace pace = RhythmTests.Pace(sim, s.Region);
        return sim.AI.Rhythm.Draw(Red, red, pace, ArrivalPurpose.Everyday, 1e6, capital: false);
    }

    private static bool Baited(AmbushTests.Scene s)
    {
        s.Sim.AI.Rhythm.Measure(Red, s.Sim.AI.Memory(Red));
        return RhythmTests.Pace(s.Sim, s.Region)?.Group(s.His.Id)?.Baited == true;
    }

    // (Rule 15: "a task force HE commands whose route ends within 200 nm of a lure is taken first") Midway, stronger, stopped near DESRON 15:
    // with no distraction the region's arrival goes at her; a demonstration's box 150 nm off the end of his route: DESRON 15 first (the free
    // groups' order too), and on the ambush's own roll the arrival waits ahead of him. A box 250 nm off: not a bait, Midway first again.
    public static void HisGroupHeadingForADistractionIsAmbushedFirst()
    {
        AmbushTests.Scene s = AmbushTests.Find("DESRON 15");
        CampaignSim sim = s.Sim;
        SideAiState red = sim.AI.Memory(Red);
        TaskForce midway = Behind(s, "CVBG Midway");
        Assert.True(Commander.StrengthOf(sim.Catalog, midway) > Commander.StrengthOf(sim.Catalog, s.His), "(Midway the stronger)");
        sim.AI.Rhythm.Measure(Red, red);
        RegionPace pace = RhythmTests.Pace(sim, s.Region);
        Assert.True(Rhythm.TargetFor(pace, mineFirst: true)?.Id == midway.Id, $"(no distraction: Midway first, {Rhythm.TargetFor(pace, mineFirst: true)?.Id})");

        EnemyLanding lure = Lure(s, 150);
        Assert.True(Baited(s), "a box 150 nm off the end of his route: DESRON 15 heads for it");
        pace = RhythmTests.Pace(sim, s.Region);
        Assert.True(Rhythm.InOrder(pace, submarines: false, mineFirst: true).First().Id == s.His.Id
                    && Rhythm.InOrder(pace, submarines: false, mineFirst: true, exposedFirst: true).First().Id == s.His.Id,
                    "taken first by the share's order (the exposed one's turn after him)");
        Roll(sim, s.His);
        Arrival arrival = Draw(s);
        Assert.True(arrival != null && arrival.TargetId == s.His.Id && arrival.WaitAt != null, $"the arrival waits ahead of him ({arrival?.TargetId}, wait {arrival?.WaitAt})");
        Assert.True(red.Rhythm.Ambushes.Single().TaskForceId == s.His.Id && Rhythm.HoursNear(s.His, arrival.WaitAt.Value, 2) != null, "on his route to the distraction");

        // (A box 250 nm off: no bait.)
        red.Arrivals.Clear();
        red.Rhythm.Ambushes.Clear();
        red.Rhythm.Surprised.Clear();
        lure.Point = GeoPoint.Offset(s.His.Route[s.His.Route.Count - 1].Point, 90, 250);
        Assert.True(!Baited(s), "250 nm off: no bait");
        Assert.True(Rhythm.TargetFor(RhythmTests.Pace(sim, s.Region), mineFirst: true)?.Id == midway.Id, "Midway first again");
        // (The distraction over: no lure.)
        lure.Point = GeoPoint.Offset(s.His.Route[s.His.Route.Count - 1].Point, 90, 150);
        lure.Outcome = EnemyLanding.Over;
        Assert.True(!Baited(s) && EnemyLandings.Lure(sim.State, lure) == null, "a distraction over lures no one");
    }

    // (Package E: the bait started too early) A lure only once something of the distraction can be seen: a demonstration whose
    // arrival is decided but which shows itself only later, none; shown, the bait. A feint's force made in port, none; at sea, the bait.
    public static void TheBaitWaitsUntilTheDistractionShows()
    {
        AmbushTests.Scene s = AmbushTests.Find("DESRON 15");
        CampaignSim sim = s.Sim;
        SideAiState red = sim.AI.Memory(Red);
        EnemyLanding lure = Lure(s, 100);
        lure.ShowAt = sim.State.Now.AddHours(20);
        Assert.True(EnemyLandings.Lure(sim.State, lure) == null && !Baited(s), "decided, not shown yet: no bait");
        lure.ShowAt = sim.State.Now;
        Assert.True(Baited(s), "(shown: the bait)");
        // (A feint lured to the same place: its force in port, then at sea.)
        red.Distractions.Remove(lure);
        TaskForce force = sim.State.TaskForces.First(t => t.SideId == Red && !t.AtSea && t.Convoy == null && t.Ships.Count > 0);
        var feint = new EnemyLanding { Key = "red:distraction:feint", Kind = EnemyLanding.Feint, Point = lure.Point, GroupId = force.Id, DecidedAt = sim.State.Now };
        red.Distractions.Add(feint);
        Assert.True(EnemyLandings.Lure(sim.State, feint) == null && !Baited(s), "a feint's force in port: no bait");
        sim.Orders.Sortie(force);
        Assert.True(force.AtSea && EnemyLandings.Lure(sim.State, feint) != null && Baited(s), "at sea: the bait");
    }

    // (Rule 15: "Every limit stays ... No new roll, no new strength") DESRON 15 heading for a distraction: off the ambush's own roll the arrival
    // at him is a plain one; his slot used by a move within the Back hours, or his day's surprise met, likewise; what is drawn at him stays
    // under his own top; the counter raids' day count is untouched.
    public static void TheBaitKeepsP4sLimits()
    {
        AmbushTests.Scene s = AmbushTests.Find("DESRON 15");
        CampaignSim sim = s.Sim;
        SideAiState red = sim.AI.Memory(Red);
        Lure(s, 100);
        Assert.True(Baited(s), "(the bait)");
        // Off the roll: plain.
        Roll(sim, s.His, ambush: false);
        Arrival plain = Draw(s);
        HisGroup at = RhythmTests.Pace(sim, s.Region).Group(s.His.Id);
        Assert.True(plain != null && plain.TargetId == s.His.Id && plain.WaitAt == null && red.Rhythm.Ambushes.Count == 0, "off the ambush's own roll: an ordinary arrival, no new roll");
        Assert.True(sim.AI.Cast.StrengthOf(plain.Classes) <= at.Top + 1e-6, "no new strength: under his own top");
        // His slot used (a move at him within the Back hours): plain.
        red.Arrivals.Clear();
        red.Rhythm.Ambushes.Add(new Ambush { Id = 99, TaskForceId = s.His.Id, LeadHullId = s.His.Ships[0].Id, SetAt = sim.State.Now.AddHours(-1), Until = sim.State.Now.AddHours(10) });
        Roll(sim, s.His);
        Arrival slot = Draw(s);
        Assert.True(slot != null && slot.WaitAt == null && red.Rhythm.Ambushes.Count == 1, "his slot used within the Back hours: no wait ahead");
        // His day's surprise met (a timed attack, P5's boat): plain.
        red.Arrivals.Clear();
        red.Rhythm.Ambushes.Clear();
        Roll(sim, s.His);
        Rhythm.Surprise(sim.State, red, s.His);
        Arrival surprised = Draw(s);
        Assert.True(surprised != null && surprised.WaitAt == null && red.Rhythm.Ambushes.Count == 0, "his day's surprise met: no wait ahead");
        Assert.True(red.Rhythm.CounterRaids.Count == 0, "the counter raids' count untouched");
    }

    // (The bait never at a group one of his automatic commanders runs; only on groups he runs himself, never an
    // allied commander's group in Career) DESRON 15 heading for a distraction: in Theatre Commander his own is baited, on Automatic not; in
    // Career, with his post over DESRON 15 baited, with his post elsewhere (an allied commander's group) not, nor on Automatic.
    public static void TheBaitNeverTakesAnAlliedCommandersGroup()
    {
        AmbushTests.Scene s = AmbushTests.Find("DESRON 15");
        Lure(s, 100);
        Assert.True(Baited(s), "Theatre Commander: his own, baited");
        CommandNode node = s.Sim.State.Command?.NodeOf(s.His.Id);
        Assert.True(node != null, "(DESRON 15 in his command tree)");
        node.Setting = Automation.Automatic;
        Assert.True(s.Sim.State.Command.Automatic(s.His.Id) && !Baited(s), "on Automatic: never the bait");

        AmbushTests.Scene c = AmbushTests.Find("DESRON 15", mode: CampaignMode.Career);
        Lure(c, 100);
        CommandTree tree = c.Sim.State.Command;
        CommandNode own = tree.SectorOf(tree.NodeOf(c.His.Id));
        Assert.True(own != null && Career.SetPlayerNode(c.Sim.State, own, tell: false) == null && tree.Inside(tree.NodeOf(c.His.Id)), "(his post over DESRON 15)");
        // ((Rework P9, D) Come into his post at the change of post, DESRON 15 carries on with its commander (Automatic): no bait while it does;
        // taken back to his direct control, it is his own. ((P9) Asserted, no longer an `if` that could skip the
        // check silently: DESRON 15 (or the node it follows) carried on and run by its commander, so "never the bait" always runs.)
        bool carriedOn = false;
        for (CommandNode n = tree.NodeOf(c.His.Id); n != null && n != own; n = tree.Superior(n))
            carriedOn |= n.CarriedOn;
        Assert.True(carriedOn && tree.Automatic(c.His.Id), "(DESRON 15 carried on into his post, run by its commander)");
        Assert.True(!Baited(c), "Career, carried on into his post with its commander: never the bait");
        foreach (CommandNode carried in tree.Nodes.Where(n => n.CarriedOn).ToList())
            tree.Set(carried, Automation.Inherit);
        tree.Sync(c.Sim.State);
        Assert.True(!tree.Automatic(c.His.Id) && Baited(c), "Career, his own command: baited");
        CommandNode darwin = tree.SectorOf(tree.NodeOfBase("darwin"));
        Assert.True(darwin != null && darwin != own && Career.SetPlayerNode(c.Sim.State, darwin, tell: false) == null && !tree.Inside(tree.NodeOf(c.His.Id)),
                    "(his post the command over Darwin: DESRON 15 an allied commander's)");
        Assert.True(!Baited(c), "Career, an allied commander's group: never the bait");
        // (Outside his post the tree runs it on Automatic whatever its own setting: CommandTree.Effective.)
        tree.NodeOf(c.His.Id).Setting = Automation.Manual;
        Assert.True(tree.Automatic(c.His.Id) && !Baited(c), "outside his command, even set to Manual: an allied commander's, never the bait");
        Assert.True(Rhythm.InOrder(RhythmTests.Pace(c.Sim, c.Region), submarines: false, mineFirst: true).All(g => !g.Baited), "none taken first");
    }

    // (An ambush, a combined attack, the surprise submarine or the bait: one shared daily record keyed by his ships) The arrival
    // waiting ahead of DESRON 15 on his way to the distraction is his day's surprise: P5's boat refused, a second move ahead of him that day none;
    // split, both parts surprised; a ship of his merged into Midway, Midway surprised; the next day free again.
    public static void TheBaitCountsAsTheDaysSurprise()
    {
        AmbushTests.Scene s = AmbushTests.Find("DESRON 15");
        CampaignSim sim = s.Sim;
        SideAiState red = sim.AI.Memory(Red);
        Lure(s, 100);
        Roll(sim, s.His);
        Arrival bait = Draw(s);
        Assert.True(bait?.WaitAt != null && red.Rhythm.Ambushes.Single().TaskForceId == s.His.Id, "(the bait waits ahead of him)");
        Assert.True(Rhythm.Surprised(sim.State, red, s.His), "his day's surprise");
        Assert.True(sim.HiddenSubs.Gates(s.His, red) == "his day's surprise met", $"no surprise submarine today ({sim.HiddenSubs.Gates(s.His, red)})");
        // (A second move ahead of him that day, his slot's Back period over: none.)
        DateTime day = sim.State.Now.Date;
        red.Rhythm.Ambushes.Clear();
        red.Arrivals.Clear();
        Roll(sim, s.His);
        Assert.True(sim.State.Now.Date == day, "(the roll on the same day)");
        Assert.True(Draw(s)?.WaitAt == null && red.Rhythm.Ambushes.Count == 0, "a second move ahead of him the same day: none");

        // Split: both parts surprised (his ships keep the mark).
        TaskForce his = s.His;
        Assert.True(his.Ships.Count >= 2, "(DESRON 15 of two ships or more)");
        var part = new TaskForce { Id = sim.State.NextId(), Name = "Split", SideId = Blue, Nation = his.Nation, Position = his.Position };
        part.Ships.Add(his.Ships[his.Ships.Count - 1]);
        his.Ships.RemoveAt(his.Ships.Count - 1);
        sim.State.TaskForces.Add(part);
        Assert.True(Rhythm.Surprised(sim.State, red, his) && Rhythm.Surprised(sim.State, red, part) && !sim.AI.Rhythm.SlotFree(red, part), "a split: both parts surprised");
        // Merge: the part's ship into Midway.
        TaskForce midway = Behind(s, "CVBG Midway");
        Assert.True(!Rhythm.Surprised(sim.State, red, midway), "(Midway not surprised)");
        midway.Ships.Add(part.Ships[0]);
        part.Ships.Clear();
        Assert.True(Rhythm.Surprised(sim.State, red, midway), "a merge carries it");
        // The next day: free.
        sim.State.Now = sim.State.Now.Date.AddDays(1).AddHours(1);
        sim.AI.Rhythm.Measure(Red, red);
        Assert.True(!Rhythm.Surprised(sim.State, red, his) && !Rhythm.Surprised(sim.State, red, midway) && red.Rhythm.Surprised.Count == 0, "the next day free again");
    }
}
