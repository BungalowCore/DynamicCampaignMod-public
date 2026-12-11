using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 7, the UI items and the allied AI toggle) The Core side of each item.
internal static partial class Package7UiTests
{
    private static readonly GeoPoint Point = new GeoPoint(41.5, 137.5);

    // A Career sector's battle: two of its groups at sea, `theirs` on Automatic in contact with the Frunze Group (his commanders' battle), `his`
    // on Manual 20 nm off it (in reach); his post the sector.
    private static (CampaignSim Sim, TaskForce Theirs, TaskForce His, TaskForce Frunze, Engagement Contact) CommandersBattle()
    {
        CampaignSim sim = AlliedSideTests.World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode sector = tree.Nodes.Where(n => n.Level == CommandLevel.Sector).First(n =>
            state.TaskForces.Count(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && tree.NodeOf(t.Id) is CommandNode g && tree.SectorOf(g) == n) >= 2);
        List<TaskForce> two = state.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && tree.NodeOf(t.Id) is CommandNode g && tree.SectorOf(g) == sector).Take(2).ToList();
        AlliedSideTests.Post(sim, sector);
        TaskForce theirs = AiInBattleTests.AtSea(sim, two[0].Name, Point), his = AiInBattleTests.AtSea(sim, two[1].Name, GeoPoint.Offset(Point, 200, 20));
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 10));
        CommandNode node = tree.NodeOf(theirs.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.CallMe = CallMe.None;
        tree.Set(tree.NodeOf(his.Id), Automation.Manual);
        Engagement contact = AiInBattleTests.Meet(sim, null, theirs, frunze);
        return (sim, theirs, his, frunze, contact);
    }

    private static BattlePlan Joined(CampaignSim sim, Engagement contact, TaskForce theirs, TaskForce his)
    {
        var deployment = new Deployment();
        deployment.TaskForces.Add(theirs);
        deployment.TaskForces.Add(his);
        return sim.Battles.Plan(contact, deployment);
    }

    // Item 7 ("1. Career only, when he joins"): he joins his commanders' battle with the group he runs himself: he commands it alone, their
    // group on Automatic fights beside him (marked allied), the question and the foot line say so; in Theatre Commander he commands both.
    public static void JoiningHisCommandersBattleHeCommandsOnlyHisOwn()
    {
        var (sim, theirs, his, _, contact) = CommandersBattle();
        CampaignState state = sim.State;
        Assert.True(CommandBattles.PlayersBattle(state, contact) && CommandBattles.Commanders(state, contact) && CommandBattles.HisInReach(sim, contact).Contains(his),
                    "(his commanders' battle, his group in reach)");
        Assert.True(CommandBattles.CommandersRun(state, theirs) && CommandBattles.RunsHimself(state, his), "(theirs on Automatic, his on Manual)");
        Assert.True(CommandBattles.JoinsOwnOnly(state, contact, new Mover[] { theirs, his }), "he joins with his own");
        List<Mover> beside = CommandBattles.AlliedIn(sim, contact);
        Assert.True(beside.Contains(theirs) && !beside.Contains(his), $"theirs beside him, his his ({string.Join(", ", beside.Select(m => m.Name))})");
        string line = CommandBattles.JoinLine(sim, contact);
        Assert.True(line != null && line.StartsWith($"Your commanders' battle, and your {his.Name} is within reach. PLAY BATTLE or AUTO-RESOLVE: you command {his.Name}; {theirs.Name} stays with ")
                    && line.EndsWith($" and fights beside you. STAY OUT: your commanders fight it without {his.Name}."), line ?? "no line");
        string foot = CommandBattles.BesideYouLine(sim, contact);
        Assert.True(foot != null && foot.StartsWith($"Under your commanders, fighting beside you in this battle: {theirs.Name} (") && foot.EndsWith(", on Automatic)."), foot ?? "no line");

        BattlePlan plan = Joined(sim, contact, theirs, his);
        Assert.True(plan.Units.Where(u => u.TaskForce == theirs).All(u => u.Allied) && plan.Units.Any(u => u.TaskForce == theirs), "their group marked allied");
        Assert.True(plan.Units.Where(u => u.TaskForce == his).All(u => !u.Allied) && plan.Units.Any(u => u.TaskForce == his), "his own his");

        // Not joined (only their group in the battle): he commands it, as before.
        var alone = new Deployment();
        alone.TaskForces.Add(theirs);
        Assert.True(!BattleSides.HasAllies(sim.Battles.Plan(contact, alone)), "without a unit he runs himself: none allied");

        // Theatre Commander: he commands everything, the line as before.
        state.Mode = CampaignMode.TheatreCommander;
        state.Command.PlayerNodeId = 0;
        state.Command.Sync(state);
        Assert.True(!BattleSides.HasAllies(Joined(sim, contact, theirs, his)) && CommandBattles.AlliedIn(sim, contact).Count == 0, "Theatre Commander: none allied");
        string theatre = CommandBattles.JoinLine(sim, contact);
        Assert.True(theatre != null && theatre.StartsWith($"Your commanders' battle: your {his.Name} is within reach. PLAY BATTLE or AUTO-RESOLVE joins it with them;"), theatre ?? "no line");
        Assert.True(CommandBattles.BesideYouLine(sim, contact) == null, "no foot line");
    }

    // Item 9: "Disable friendly AI in battle" ticked: nothing marked, in another command's battle as in his commanders' he joins (it overrides
    // item 7); the deploy step's line says so; the join's question as before; unticked again, as item 7.
    public static void DisablingFriendlyAiMarksNothing()
    {
        var (sim, theirs, his, _, contact) = CommandersBattle();
        try
        {
            BattleSides.FriendlyAiDisabled = () => true;
            Assert.True(BattleSides.FriendlyAiOff, "(ticked)");
            BattlePlan plan = Joined(sim, contact, theirs, his);
            Assert.True(plan.Units.Count(u => u.SideId == "blue") > 0 && !BattleSides.HasAllies(plan), "his commanders' battle joined: none allied");
            Assert.True(CommandBattles.AlliedIn(sim, contact).Count == 0 && CommandBattles.AlliedIn(sim, contact, evenWithFriendlyAiOff: true).Contains(theirs), "no tags; theirs would be");
            Assert.True(CommandBattles.BesideYouLine(sim, contact) == "You command every group in this battle (friendly AI disabled in Options).", CommandBattles.BesideYouLine(sim, contact));
            string line = CommandBattles.JoinLine(sim, contact);
            Assert.True(line != null && line.Contains("PLAY BATTLE or AUTO-RESOLVE joins it with them"), line ?? "no line");
            BattleSides.Settled settled = BattleSides.Settle(sim, plan, true, () => true);
            Assert.True(!settled.Allied && settled.Marked == 0 && !BattleSides.HasAllies(plan), "settled for its mission: no allied side");

            // Another command's battle: its group is his too.
            var (mixedSim, mixed, _, _, _, _) = AlliedMixed();
            Assert.True(!BattleSides.HasAllies(mixed), "another command's group: his");
            Assert.True(CommandBattles.BesideYouLine(mixedSim, mixed.Engagement) == "You command every group in this battle (friendly AI disabled in Options).", "the deploy line");

            BattleSides.FriendlyAiDisabled = () => false;
            Assert.True(BattleSides.HasAllies(Joined(sim, contact, theirs, his)), "unticked: theirs beside him again");
        }
        finally
        {
            BattleSides.FriendlyAiDisabled = null;
        }
    }

    // A battle of his with another commander's group beside him (AlliedSideTests' Captain's battle), its plan marked.
    private static (CampaignSim Sim, BattlePlan Plan, TaskForce Desron, TaskForce Flotilla, TaskForce Frunze, TaskForce EastSea) AlliedMixed()
    {
        CampaignSim sim = AlliedSideTests.World();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", Point), flotilla = AiInBattleTests.AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(Point, 200, 15));
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 60));
        TaskForce eastSea = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(Point, 60, 50));
        AlliedSideTests.Post(sim, sim.State.Command.NodeOf(desron.Id));
        Engagement engagement = AiInBattleTests.Meet(sim, null, desron, frunze, flotilla);
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        deployment.TaskForces.Add(flotilla);
        return (sim, sim.Battles.Plan(engagement, deployment), desron, flotilla, frunze, eastSea);
    }
}
