using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5, item 20: count what joins, never below even) His side's AI-run groups (Automatic task forces,
// the sectors' and fleets' commanders) fight only at even odds or better, counting what would join the enemy there: a 0.8 chase is refused,
// a guard against a stronger enemy is not posted, a group facing a superior known enemy breaks off for port, the enemy's land air and coast
// count near his fields; the game master's own odds are unchanged.
internal static class CommanderOddsTests
{
    // Far from every red field (south-east of Honshu, open Pacific).
    private static readonly GeoPoint FarSea = new GeoPoint(33.0, 143.0);

    // The test world with the new odds, red's AI asleep and nothing of red's at sea, DESRON 15 at sea at `at`, Automatic on `stance`.
    private static (CampaignSim Sim, TaskForce Desron, CommandNode Node) World(GeoPoint at, Stance stance, bool evenOdds = true)
    {
        CampaignSim sim = TestWorld.NewSim(evenOdds: evenOdds);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = at;
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        Assert.True(sim.Missions.Patrol(desron, at) == null, "(patrol ordered)");
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = stance;
        tree.Sync(sim.State);
        return (sim, desron, node);
    }

    // Frunze Group at sea `nm` off `own`, cut down until `own` is at least `share` of it.
    private static TaskForce Frunze(CampaignSim sim, TaskForce own, double nm, double share)
    {
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(own.Position, 90, nm);
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        Commander c = sim.AI.Commander;
        while (c.Strength(own) < share * c.Strength(frunze) && frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        return frunze;
    }

    // DESRON 15 and Frunze Group (at sea `nm` off it) each cut to a part of their ships so that his strength is at least `lo` and under `hi`
    // times the enemy's (the first such pair, ships in order).
    private static TaskForce Odds(CampaignSim sim, TaskForce own, double nm, double lo, double hi)
    {
        TaskForce frunze = Frunze(sim, own, nm, 0);
        Commander c = sim.AI.Commander;
        Hull ourShip = own.Ships[0], theirShip = frunze.Ships[0];
        Hull Copy(Hull h, int i) => new Hull { Id = sim.State.NextShipId(), UnitIni = h.UnitIni, Name = $"{h.Name} {i}", Fuel = 1 };
        for (int a = 1; a <= 8; a++)
            for (int b = 1; b <= 10; b++)
            {
                own.Ships.Clear();
                own.Ships.Add(ourShip);
                own.Ships.AddRange(Enumerable.Range(2, a - 1).Select(i => Copy(ourShip, i)));
                frunze.Ships.Clear();
                frunze.Ships.Add(theirShip);
                frunze.Ships.AddRange(Enumerable.Range(2, b - 1).Select(i => Copy(theirShip, i)));
                double r = c.Strength(own) / c.Strength(frunze);
                if (r >= lo && r < hi)
                    return frunze;
            }
        throw new InvalidOperationException($"(no pair at {lo}-{hi})");
    }

    private static AiTask TaskOf(CampaignSim sim, TaskForce group) => sim.State.Command.Memory?.TaskOf(group.Id);

    // Never below even: the stances' odds and every trait's floor (an aggressive, reckless lone wolf on Attack takes 1, not 0.3).
    public static void NoStanceNorTraitGoesBelowEven()
    {
        foreach (Stance stance in new[] { Stance.Attack, Stance.Hold, Stance.Defend })
            Assert.True(CommandRules.Odds(stance) >= CommandRules.EvenOdds, $"{stance}: {CommandRules.Odds(stance)}");
        var (sim, desron, node) = World(FarSea, Stance.Attack);
        Assert.True(CommanderTraits.OddsOf(sim.State, node, alone: true) == CommandRules.EvenOdds, $"Attack: {CommanderTraits.OddsOf(sim.State, node, true)}");
        Assert.True(!CommanderTraits.Accepts(sim.State, node, 0.8, 1) && CommanderTraits.Accepts(sim.State, node, 1, 1) && !CommanderTraits.HoldsOn(sim.State, node, 0.9, 1),
                    "0.8 refused, 1 taken, a chase held on only at even");
        sim.State.OldCommandOdds = true;
        Assert.True(CommanderTraits.Accepts(sim.State, node, 0.8, 1), "(the older odds took 0.8 on Attack)");
    }

    // A 0.8 chase (his group four fifths of the enemy's, nothing else near) is refused; the older odds took it, on Attack and on Hold.
    public static void APointEightChaseIsRefused()
    {
        foreach (Stance stance in new[] { Stance.Attack, Stance.Hold })
        {
            var (sim, desron, _) = World(FarSea, stance);
            Commander c = sim.AI.Commander;
            TaskForce frunze = Odds(sim, desron, 50, 0.8, 1);
            double own = c.Strength(desron), enemy = c.Strength(frunze);
            Assert.True(own >= 0.8 * enemy && own < enemy, $"(a 0.8 chase: {own:0} against {enemy:0})");
            sim.AI.CommandNow();
            Assert.True(!(TaskOf(sim, desron) is CommandChaseTask), $"{stance}: refused ({TaskOf(sim, desron)?.Describe(sim.State)})");
            var (old, desronOld, _) = World(FarSea, stance, evenOdds: false);
            Odds(old, desronOld, 50, 0.8, 1);
            old.AI.CommandNow();
            Assert.True(TaskOf(old, desronOld) is CommandChaseTask, $"{stance}: the older odds chased it ({TaskOf(old, desronOld)?.Describe(old.State)})");
        }
    }

    // An Automatic group facing a superior known enemy where it is breaks off (its patrol put away, told; (1.0.1 package 5: allied ships
    // never just hang in port) to other work at even odds, not to port: ABrokenOffGroupTakesOtherWorkAtOnce);
    // at even or better it stays on its patrol. The older odds: no such break-off.
    public static void AnAutomaticGroupFacingASuperiorEnemyBreaksOff()
    {
        var (sim, desron, node) = World(FarSea, Stance.Hold);
        TaskForce frunze = Frunze(sim, desron, 40, 0);
        Commander c = sim.AI.Commander;
        Assert.True(c.Strength(frunze) > c.Strength(desron), $"(superior: {c.Strength(frunze):0} against {c.Strength(desron):0})");
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) != null && desron.Mission == null && node.Doing?.StartsWith("broke off") == true,
                    $"broke off ({TaskOf(sim, desron)?.Describe(sim.State)}; {node.Doing})");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("DESRON 15") && m.Text.Contains("broke off")), "told");

        var (weak, desronWeak, nodeWeak) = World(FarSea, Stance.Hold);
        TaskForce small = Frunze(weak, desronWeak, 40, 1.0);
        Assert.True(weak.AI.Commander.Strength(desronWeak) >= weak.AI.Commander.Strength(small), "(even or better)");
        weak.AI.CommandNow();
        Assert.True(!(TaskOf(weak, desronWeak) is ReturnTask), $"at even it stays ({TaskOf(weak, desronWeak)?.Describe(weak.State)}; {nodeWeak.Doing})");

        var (old, desronOld, nodeOld) = World(FarSea, Stance.Hold, evenOdds: false);
        Frunze(old, desronOld, 40, 0);
        old.AI.CommandNow();
        Assert.True(nodeOld.Doing?.StartsWith("broke off") != true, $"the older odds: no break-off ({nodeOld.Doing})");
    }

    // A second group of ours at sea `nm` off `own`, of the same ships as it (a test copy of another of his task forces), Manual.
    private static TaskForce Friend(CampaignSim sim, TaskForce own, double nm)
    {
        TaskForce friend = sim.State.TaskForces.First(t => t.SideId == own.SideId && t != own && t.Convoy == null && t.Ships.Count > 0 && t.Name != "DESRON 15");
        if (!friend.AtSea)
            sim.Orders.Sortie(friend);
        friend.Position = GeoPoint.Offset(own.Position, 270, nm);
        friend.Route.Clear();
        friend.Mission = null;
        friend.LeavingPortUntil = default;
        friend.Ships.Clear();
        friend.Ships.AddRange(own.Ships.Select((h, i) => new Hull { Id = sim.State.NextShipId(), UnitIni = h.UnitIni, Name = $"{h.Name} F{i}", Fuel = 1 }));
        return friend;
    }

    // ((1.0.1 package 5, "count what joins" for both sides) Two groups of ours near each other take on an enemy neither would alone: DESRON 15
    // at 0.6-0.9 of Frunze Group 50 nm off refuses the chase; with a group of the same strength 20 nm off it (each still under even alone) it
    // takes it. The older odds' world counts no friends (FriendsAt 0).)
    public static void TwoGroupsTogetherTakeOnWhatNeitherWouldAlone()
    {
        var (sim, desron, _) = World(FarSea, Stance.Hold);
        Commander c = sim.AI.Commander;
        TaskForce frunze = Odds(sim, desron, 50, 0.6, 0.9);
        sim.AI.CommandNow();
        Assert.True(!(TaskOf(sim, desron) is CommandChaseTask), $"alone: refused ({TaskOf(sim, desron)?.Describe(sim.State)})");

        (sim, desron, _) = World(FarSea, Stance.Hold);
        c = sim.AI.Commander;
        frunze = Odds(sim, desron, 50, 0.6, 0.9);
        TaskForce friend = Friend(sim, desron, 20);
        double enemy = c.Strength(frunze);
        Assert.True(c.Strength(desron) < enemy && c.Strength(friend) < enemy && c.Strength(desron) + c.Strength(friend) >= enemy,
                    $"(each under even alone, even together: {c.Strength(desron):0} + {c.Strength(friend):0} against {enemy:0})");
        Assert.True(c.FriendsAt(sim.AI.View("blue"), frunze.Position, desron, enemy) >= c.Strength(friend) - 1e-6, "(the friend counted)");
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandChaseTask, $"together: it takes it on ({TaskOf(sim, desron)?.Describe(sim.State)})");
    }

    // ((1.0.1 package 5: allied ships never just hang in port) A group that broke off takes other work
    // in the same plan round, not a day in port: DESRON 15, fuelled and armed, breaks off its patrol from a superior Frunze Group and is at
    // once sent to cover a friendly group or port's waters at even odds (a CommandMoveTask marked Cover, at sea), told.)
    public static void ABrokenOffGroupTakesOtherWorkAtOnce()
    {
        var (sim, desron, node) = World(FarSea, Stance.Hold);
        Frunze(sim, desron, 40, 0);
        sim.AI.CommandNow();
        Assert.True(TaskOf(sim, desron) is CommandMoveTask { Cover: true } cover && desron.AtSea && node.Doing?.StartsWith("broke off (outmatched") == true
                    && node.Work?.Kind == MissionKind.Patrol && GeoPoint.DistanceNm(cover.Point, FarSea) > 100,
                    $"other work at once, its patrol kept as its goal ({TaskOf(sim, desron)?.Describe(sim.State)}; {node.Doing})");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("DESRON 15") && m.Text.Contains("broke off (outmatched") && m.Text.Contains("covering")), "told");
    }

    // ((The break-off cycle: it doesn't go back to the same spot within 24 h unless the odds
    // there reach even) DESRON 15 breaks off its patrol from Frunze Group, which is then lost from sight (taken off): arrived at its cover, 12 h
    // later it still covers (Frunze weighed at its patrol for the day, seen or not); 25 h after the break-off, nothing known there, it takes
    // up its patrol again. And within the day a group of ours beside its patrol (even odds there together) takes it back at once. Fails with
    // EnemyAt's memory off (back to the patrol at 12 h, to break off again there).)
    public static void TheBreakOffCycleDoesNotRepeatWithinADay()
    {
        foreach (bool friendThere in new[] { false, true })
        {
            var (sim, desron, node) = World(FarSea, Stance.Hold);
            Commander c = sim.AI.Commander;
            TaskForce frunze = Frunze(sim, desron, 40, 0);
            sim.AI.CommandNow();
            Assert.True(TaskOf(sim, desron) is CommandMoveTask { Cover: true }, $"(broke off to cover: {node.Doing})");
            DateTime broke = sim.State.Now;
            sim.State.TaskForces.Remove(frunze);
            // (Arrived at its cover: the move done.)
            sim.State.Command.Memory.Tasks.Remove(TaskOf(sim, desron));
            desron.Route.Clear();
            if (friendThere)
            {
                TaskForce friend = Friend(sim, desron, 0);
                friend.Position = FarSea;
                friend.Ships.AddRange(desron.Ships.Select((h, i) => new Hull { Id = sim.State.NextShipId(), UnitIni = h.UnitIni, Name = $"{h.Name} G{i}", Fuel = 1 }));
                Assert.True(c.Strength(desron) + c.Strength(friend) >= node.BrokeOffEnemy, $"(together even with Frunze: {c.Strength(desron) + c.Strength(friend):0} against {node.BrokeOffEnemy:0})");
            }
            sim.State.Now = broke.AddHours(12);
            sim.AI.CommandNow();
            if (friendThere)
            {
                Assert.True(desron.Mission?.Kind == MissionKind.Patrol && node.BrokeOffAt == default, $"a friend at its patrol: back to it within the day ({node.Doing})");
                continue;
            }
            Assert.True(desron.Mission == null && !(TaskOf(sim, desron) is CommandSortieTask), $"12 h after: not back at its patrol ({node.Doing}; {TaskOf(sim, desron)?.Describe(sim.State)})");
            sim.State.Command.Memory.Tasks.RemoveAll(t => t.MoverId == desron.Id);
            desron.Route.Clear();
            sim.State.Now = broke.AddHours(25);
            sim.AI.CommandNow();
            Assert.True(desron.Mission?.Kind == MissionKind.Patrol && node.BrokeOffAt == default, $"25 h after, nothing known there: back on its patrol ({node.Doing}; {TaskOf(sim, desron)?.Describe(sim.State)})");
        }
    }

    // What joins: the enemy's groups within the join range, not beyond; near his fields his land air (no more than his fields would send at
    // the group: Commander.InterceptShare of it) and his coast; nothing of his near the open Pacific.
    public static void WhatJoinsCountsHisGroupsLandAirAndCoast()
    {
        var (sim, desron, _) = World(FarSea, Stance.Hold);
        Commander c = sim.AI.Commander;
        SideView view = sim.AI.View("blue");
        double own = c.Strength(desron);
        Assert.True(c.JoinsAt(view, FarSea, own) == 0, "nothing of his near the open Pacific");
        TaskForce frunze = Frunze(sim, desron, 60, 0);
        view = sim.AI.View("blue");
        Assert.True(Math.Abs(c.JoinsAt(view, FarSea, own) - c.Strength(frunze)) < 1e-6, $"his group 60 nm off joins ({c.JoinsAt(view, FarSea, own):0})");
        frunze.Position = GeoPoint.Offset(FarSea, 90, 260);
        view = sim.AI.View("blue");
        Assert.True(c.JoinsAt(view, FarSea, own) == 0, "260 nm off: beyond the join range");
        // (Off Vladivostok: Knevichi's aircraft and Vladivostok's coast.)
        GeoPoint vladivostok = sim.State.Position(sim.State.Base("vladivostok"));
        GeoPoint off = GeoPoint.Offset(vladivostok, 180, 30);
        BaseSighting seen = sim.Invasions.Known("blue", sim.State.Base("vladivostok"));
        BaseSighting field = sim.Invasions.Known("blue", sim.State.Base("knevichi"));
        double joins = c.JoinsAt(view, off, own);
        Console.WriteLine($"    off Vladivostok: {joins:0} against {own:0} (Vladivostok {seen?.Batteries} batteries, {seen?.SamSites} SAM; Knevichi {field?.Aircraft} aircraft)");
        Assert.True(joins > 0 && joins <= Commander.InterceptShare * own + (seen?.Batteries + Commander.SamShare * seen?.SamSites ?? 0) * UnitRatings.UnknownShip(sim.State, sim.Catalog, "red") + 1e-6,
                    "his land air no more than his fields would send, and his coast");
    }

    // (A sector's guard against a stronger enemy at even odds: AlliedAiTests.NoGuardAgainstAStrongerEnemyAtEvenOdds.)

    // A patrol inside strong enemy land air and coast is not kept: East Asia (the fog on, nothing of red's known at sea), his side's last look
    // at Vladivostok and Knevichi (their batteries, SAM sites and aircraft), DESRON 15 on Automatic patrolling 20 nm off Vladivostok: what
    // would join there is more than it, so it breaks off for port; patrolling 400 nm off, it keeps its patrol.
    public static void APatrolInsideStrongLandAirAndCoastIsNotKept()
    {
        foreach (double nm in new[] { 20.0, 400.0 })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            CampaignState state = sim.State;
            SideIntel intel = state.IntelOf("blue");
            foreach (string id in new[] { "vladivostok", "knevichi" })
                if (state.Base(id) is BaseDefinition b)
                    intel.Bases[sim.Invasions.PlaceKey(b)] = sim.Invasions.Survey(b);
            BaseSighting seen = sim.Invasions.Known("blue", state.Base("vladivostok"));
            Assert.True(seen != null && seen.Batteries + seen.SamSites > 0 && seen.ForcesAt != null, $"(the look: {seen?.Batteries} batteries, {seen?.SamSites} SAM, {seen?.Aircraft} aircraft)");
            TaskForce desron = state.TaskForces.First(t => t.Name == "DESRON 15");
            GeoPoint at = GameMasterWorlds.OpenWater(sim, state.Position(state.Base("vladivostok")), nm);
            sim.Orders.Sortie(desron);
            desron.Position = at;
            desron.Route.Clear();
            desron.LeavingPortUntil = default;
            Assert.True(sim.Missions.Patrol(desron, at) == null, "(patrol ordered)");
            CommandTree tree = state.Command;
            CommandNode node = tree.NodeOf(desron.Id);
            tree.Set(node, Automation.Automatic);
            node.Steering.Stance = Stance.Hold;
            tree.Sync(state);
            Commander c = sim.AI.Commander;
            double joins = c.JoinsAt(sim.AI.View("blue"), at, c.Strength(desron));
            sim.AI.CommandNow();
            bool broke = node.Doing?.StartsWith("broke off") == true;
            Console.WriteLine($"    {nm} nm off Vladivostok: {joins:0} would join against {c.Strength(desron):0}; {node.Doing}");
            Assert.True(nm < 100 ? broke && joins > c.Strength(desron) : !broke, $"{nm} nm off: {(nm < 100 ? "broke off" : "kept")} ({node.Doing})");
        }
    }

    // The game master is unchanged: its commander still sends a group at 0.8 of one of his near its base (Commander.InterceptShare), what joins
    // not counted, whatever his side's commanders do.
    public static void TheGameMasterIsUnchanged()
    {
        Assert.True(Commander.InterceptShare == 0.8, "the side AI's share");
        var (sim, desron, _) = World(GeoPoint.Offset(new GeoPoint(43.11, 131.89), 160, 120), Stance.Hold);
        sim.State.Command.Set(sim.State.Command.NodeOf(desron.Id), Automation.Manual);
        Commander c = sim.AI.Commander;
        TaskForce frunze = Odds(sim, desron, 0, 1.0001, 1 / Commander.InterceptShare + 1e-9);
        // (At sea off Vladivostok, free: the enemy's commander sends it.)
        frunze.Position = GeoPoint.Offset(sim.State.Position(sim.State.Base("vladivostok")), 160, 20);
        double share = c.Strength(frunze) / c.Strength(desron);
        Assert.True(share >= Commander.InterceptShare && share < 1, $"(red at {share:0.00} of him)");
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(ai.Tasks.OfType<InterceptTask>().Any(t => t.MoverId == frunze.Id && t.TargetId == desron.Id), $"red sends it at him at {share:0.00}: {string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)))}");
    }
}
