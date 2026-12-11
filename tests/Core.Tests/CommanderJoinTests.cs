using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5, item 15: the player is asked, and in Theatre Commander everything is as before; two fleets could be
// lost that way) His commanders' battle (every unit of ours in the contact on Automatic) with a group of his on Manual in reach of it
// (Battles.InReach, what the battle would have fought with) is never settled over his head: it waits for his word, the screen's line naming his
// group; STAY OUT fights it without his group; a battle with nothing of his own in reach is settled silently as before; the fast-forward stops.
internal static class CommanderJoinTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // The test world (Theatre Commander, no fog): red's at sea gone and its AI asleep; DESRON 15 at sea on Automatic, Escort Flotilla 3 (on
    // Manual) `nm` off it, a cut-down Frunze Group 10 nm from DESRON 15; their contact.
    private static (CampaignSim Sim, TaskForce Desron, TaskForce Mine, Engagement Contact) World(double nm)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea), mine = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(OpenSea, 180, nm));
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.CallMe = CallMe.None;
        tree.Sync(sim.State);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 10));
        while (frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        var contact = new Engagement { Id = 91, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        contact.Contacts.Add(desron);
        contact.Contacts.Add(frunze);
        return (sim, desron, mine, contact);
    }

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    // Theatre Commander: his Manual flotilla 40 nm off his commanders' battle: it waits for his word, the line naming it; STAY OUT fights it
    // without the flotilla (not in the report, nothing of it lost).
    public static void ACommandersBattleAsksBeforeTakingHisGroup()
    {
        var (sim, desron, mine, contact) = World(40);
        Assert.True(CommandBattles.PlayersBattle(sim.State, contact) && CommandBattles.Commanders(sim.State, contact), "(his commanders' battle)");
        Assert.True(CommandBattles.HisInReach(sim, contact).Contains(mine) && CommandBattles.JoinAsked(sim, contact), "his flotilla in reach: asked");
        Assert.True(!CommandBattles.LeaveToCommanders(sim, contact) && sim.State.Reports.Count == 0, "never settled over his head");
        string line = CommandBattles.JoinLine(sim, contact);
        Assert.True(line != null && line.StartsWith($"Your commanders' battle: your {mine.Name} is within reach.") && line.Contains("STAY OUT"), line ?? "no line");
        int ships = mine.Ships.Count, reports = sim.State.Reports.Count;
        sim.State.PendingEngagement = contact;
        Assert.True(CommandBattles.Settle(sim, contact) != null, "he stays out: left to the commanders");
        Assert.True(sim.State.Reports.Count > reports && sim.State.Reports.Skip(reports).All(r => r.Sides["blue"].Present.All(p => !p.Contains(mine.Name))
                    && r.Sides["blue"].Present.Any(p => p.Contains(desron.Name))), "fought without his flotilla");
        Assert.True(sim.State.TaskForces.Contains(mine) && mine.Ships.Count == ships, "nothing of it lost");
    }

    // His group far off (600 nm): the commanders' battle is settled silently, as before.
    public static void OnlyHisCommandersInReachSettlesSilently()
    {
        var (sim, _, mine, contact) = World(600);
        Assert.True(!CommandBattles.JoinAsked(sim, contact) && CommandBattles.JoinLine(sim, contact) == null, "nothing of his in reach");
        Assert.True(CommandBattles.LeaveToCommanders(sim, contact) && sim.State.Reports.Count > 0, "settled by the commanders");
    }

    // The same in Career for a contact of his own command: his Manual group in reach is asked about. (His post the theatre: every group his.)
    public static void ItAsksInCareerForHisOwnCommand()
    {
        var (sim, _, mine, contact) = World(40);
        sim.State.Mode = CampaignMode.Career;
        string refused = Career.SetPlayerNode(sim.State, sim.State.Command.Root);
        Assert.True(refused == null, refused);
        sim.State.Command.Sync(sim.State);
        Assert.True(CommandBattles.PlayersBattle(sim.State, contact) && CommandBattles.JoinAsked(sim, contact) && !CommandBattles.LeaveToCommanders(sim, contact),
                    "Career, his own command's contact: asked");
    }

    // The fast-forward stops on it, naming his group.
    public static void TheFastForwardStopsForIt()
    {
        var (sim, _, mine, contact) = World(40);
        FastForward run = FastForward.Start(sim, new FastForwardStops(), FastForwardTarget.Date, sim.State.Now.AddHours(6), 0, out string refused);
        Assert.True(run != null, refused);
        sim.State.PendingEngagement = contact;
        run.Run(0, null, 1);
        Assert.True(!run.Running && run.Record.Stop == FastForwardStop.AnyContact && sim.State.PendingEngagement == contact,
                    $"stopped for him ({run.Record.Stop}, {run.Record.StopText})");
    }
}
