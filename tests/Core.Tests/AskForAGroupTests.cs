using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G9-6) Ask for a group (Sim/AdmiraltyGroupHelp, AI/HelperCommand): he asks his direct superior only, who sends one task
// force led by a Captain, never a carrier group or a landing group, a real Follow order; 24 h, one at a time, not again for 48 h; a yes names the Captain and the group; about 1 no in 4.
internal static class AskForAGroupTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static readonly GeoPoint SeaOfJapan = new GeoPoint(39.5, 134.5);

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static CommandNode NodeOf(CampaignSim sim, TaskForce group) => sim.State.Command.NodeOf(group.Id);

    private static CommandNode North(CampaignSim sim) => sim.State.Command.FleetNode("7th_fleet_north");

    private static void AtSeaAt(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        if (!t.AtSea)
            sim.Orders.Sortie(t);
        t.PortId = null;
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    // Career: DESRON 15 at sea in the Sea of Japan, a post of `level` over it, every other group of its sector moved out, the superior's answer yes unless a test says otherwise.
    private static (CampaignSim Sim, TaskForce His, CommandNode Sector) World(CommandLevel level = CommandLevel.TaskForce)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        sim.State.CareerNation = "US";
        CommandTree tree = sim.State.Command;
        CommandNode sector = tree.SectorAt(sim.State, SeaOfJapan);
        TaskForce his = Group(sim, "DESRON 15");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && tree.SectorOf(NodeOf(sim, t)) == sector).ToList())
            tree.AssignToSector(sim.State, t.Id, null);
        tree.AssignToSector(sim.State, his.Id, sector.SectorId);
        AtSeaAt(sim, his, SeaOfJapan);
        tree.Sync(sim.State);
        sim.State.CareerProgress.Rank = level == CommandLevel.Fleet ? 3 : level == CommandLevel.Sector ? 2 : 0;
        CommandNode post = level == CommandLevel.Fleet ? tree.FleetOf(sector) : level == CommandLevel.Sector ? sector : NodeOf(sim, his);
        Assert.True(Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post)");
        Promotions.Tick(sim.State, sim.Catalog);
        sim.Admiralty.GroupRefuseOdds = 0;
        tree.Sync(sim.State);
        return (sim, his, sector);
    }

    // `name`, under `sector`, at sea `nm` from the Sea of Japan, free, a Captain over it.
    private static TaskForce Under(CampaignSim sim, CommandNode sector, string name, double nm)
    {
        CommandTree tree = sim.State.Command;
        TaskForce t = Group(sim, name);
        tree.AssignToSector(sim.State, t.Id, sector.SectorId);
        AtSeaAt(sim, t, GeoPoint.Offset(SeaOfJapan, 90, nm));
        tree.Sync(sim.State);
        CommandNode node = NodeOf(sim, t);
        node.Work = null;
        node.Job = null;
        node.TaskedBy = 0;
        node.NeedsOrders = false;
        t.Mission = null;
        if (Commanders.PersonOf(sim.State, node) == null)
            Commanders.Sync(sim.State);
        return t;
    }

    public static void ACaptainsGroupFollowsHim()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        int points = sim.State.PointsOf("blue");
        DateTime now = sim.State.Now;
        Assert.True(sim.Admiralty.GroupAskOf(his) == GroupAsk.Available && sim.Admiralty.HasFreeGroup(his), "free to ask");
        RequestResult answer = sim.Admiralty.AskForGroup(his);
        Assert.True(answer.Answer == RequestAnswer.Approved, answer.Reply ?? answer.Refused);
        CommandNode node = NodeOf(sim, helper);
        string captain = Commanders.Title(sim.State, Commanders.PersonOf(sim.State, node));
        Assert.True(answer.Reply.Contains(captain) && answer.Reply.Contains(helper.Name), $"his reply names the Captain and the group ({answer.Reply})");
        Assert.True(helper.Mission?.Kind == MissionKind.Follow && helper.Mission.TargetId == his.Id, $"a real Follow order ({helper.Mission?.Kind})");
        Assert.True(node.Job == $"{Admiralty.HelpJob}{his.Id}" && node.TaskedBy == sector.Id && node.Work?.Kind == MissionKind.Follow, $"its sector's order ({node.Job}, {node.TaskedBy})");
        Assert.True(sim.State.Command.Help.HelperId == helper.Id && sim.State.Command.Help.ForId == his.Id && sim.State.Command.Help.Until == now.AddHours(24), "for 24 h");
        Assert.True(sim.State.PointsOf("blue") == points, "free");
        Assert.True(sim.Admiralty.GroupAskOf(his) == GroupAsk.Running && sim.Admiralty.HelperOf(his) == helper, "running");
        Assert.True(sim.Admiralty.AskForGroup(his).Answer == RequestAnswer.Refused && sim.State.Command.Help.HelperId == helper.Id, "not asked twice");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains(captain) && m.Text.Contains(helper.Name)), "and in Messages");
    }

    // A carrier group, a landing group, a submarine group, a Commander's vacancy: none is sent; nor one out of reach of 24 h' sailing.
    public static void OnlyACaptainsWarshipGroupIsSent()
    {
        var (sim, his, sector) = World();
        TaskForce kitty = Under(sim, sector, "CVBG Kitty Hawk", 60);
        // (Her commander a Captain: it is the carrier that rules her out, not his rank.)
        Commanders.PersonOf(sim.State, NodeOf(sim, kitty)).RankKey = CommanderBook.Captain;
        Assert.True(Commanders.CarrierGroup(sim.State, kitty) && sim.Admiralty.FindHelper(his) == null, "no carrier group");
        TaskForce escort = Under(sim, sector, "Escort Flotilla 3", 150);
        Assert.True(sim.Admiralty.FindHelper(his) == escort, "the Captain's");

        // (A vacant command: nobody to name.)
        CommandNode node = NodeOf(sim, escort);
        int person = node.PersonId;
        node.PersonId = 0;
        Assert.True(sim.Admiralty.FindHelper(his) == null, "no Captain, none sent");
        node.PersonId = person;

        // (A flag officer's force.)
        CommanderPerson captain = Commanders.PersonOf(sim.State, node);
        string rank = captain.RankKey;
        captain.RankKey = CommanderBook.Flag1;
        Assert.True(sim.Admiralty.FindHelper(his) == null, "never a flag officer's");
        captain.RankKey = rank;

        // (Further than it can sail in the time.)
        double most = Logistics.SpeedOf(escort, sim.Catalog) * Admiralty.GroupHelpHours;
        escort.Position = GeoPoint.Offset(SeaOfJapan, 270, most + 50);
        Assert.True(sim.Admiralty.FindHelper(his) == null, "not with him inside the 24 h");
        escort.Position = GeoPoint.Offset(SeaOfJapan, 90, 150);

        // (His own post's never, a task group's for instance: a group under the Captain's own task force can't exist; a work's taken group never.)
        node.Work = new GroupMission { Kind = MissionKind.GuardBase, Point = SeaOfJapan };
        Assert.True(sim.Admiralty.FindHelper(his) == null, "a group with work isn't free");
        node.Work = null;
        Assert.True(sim.Admiralty.FindHelper(his) == escort, "(free again)");
    }

    public static void ALandingGroupIsNeverSent()
    {
        var (sim, his, sector) = World();
        TaskForce escort = Under(sim, sector, "Escort Flotilla 3", 150);
        escort.Ships[0].UnitIni = "wp_bdk_ropucha";
        sim.State.Definition.ground.lift["wp_bdk_ropucha"] = 2;
        Assert.True(sim.Admiralty.FindHelper(his) == null, "no landing ship in it");
    }

    public static void ThePatrolOnlyWithNoneFree()
    {
        var (sim, his, sector) = World();
        TaskForce near = Under(sim, sector, "Escort Flotilla 3", 40);
        TaskForce far = Under(sim, sector, "Escort Flotilla 2", 300);
        CommandNode nearNode = NodeOf(sim, near);
        nearNode.Work = new GroupMission { Kind = MissionKind.Patrol, Point = SeaOfJapan };
        nearNode.TaskedBy = sector.Id;
        nearNode.Job = "patrol:0";
        Assert.True(sim.Admiralty.FindHelper(his) == far, "a free one before a patrol, even further off");
        NodeOf(sim, far).Work = new GroupMission { Kind = MissionKind.GuardBase, Point = SeaOfJapan };
        Assert.True(sim.Admiralty.FindHelper(his) == near, "with none free, a patrol");
    }

    // A sector post: another sector of his fleet's; a fleet post: another fleet's; below or above them nothing changes the rule: outside his post.
    public static void EachPostAsksItsDirectSuperior()
    {
        var (sectorSim, hisAtSector, sector) = World(CommandLevel.Sector);
        CommandNode other = sectorSim.State.Command.SectorsOf(North(sectorSim)).First(r => r != sector);
        TaskForce inHis = Under(sectorSim, sector, "Escort Flotilla 3", 60);
        Assert.True(sectorSim.Admiralty.GroupAskOf(hisAtSector) == GroupAsk.Available && sectorSim.Admiralty.FindHelper(hisAtSector) == null, "not from his own sector");
        TaskForce sibling = Under(sectorSim, other, "Escort Flotilla 2", 200);
        Assert.True(sectorSim.Admiralty.FindHelper(hisAtSector) == sibling, "another sector of his fleet");
        Assert.True(sectorSim.Admiralty.AskForGroup(hisAtSector).Answer == RequestAnswer.Approved && sibling.Mission?.Kind == MissionKind.Follow, "and it goes");
        Assert.True(inHis.Mission == null, "(his own stays his)");

        var (fleetSim, hisAtFleet, fleetSector) = World(CommandLevel.Fleet);
        CommandTree tree = fleetSim.State.Command;
        Assert.True(tree.PlayerNode.Level == CommandLevel.Fleet, "(a fleet post)");
        TaskForce own = Under(fleetSim, fleetSector, "Escort Flotilla 3", 60);
        CommandNode foreign = tree.Fleets.Where(f => f != tree.PlayerNode).SelectMany(tree.SectorsOf).First();
        Assert.True(fleetSim.Admiralty.FindHelper(hisAtFleet) == null, "not from his own fleet");
        TaskForce abroad = Under(fleetSim, foreign, "Escort Flotilla 2", 200);
        Assert.True(fleetSim.Admiralty.FindHelper(hisAtFleet) == abroad && own.Mission == null, "another fleet's, under the theatre");

        // (Nobody above the theatre, and no such thing in Theatre Commander, or for a group in port.)
        var (top, atTop, _) = World();
        top.State.CareerProgress.Rank = 4;
        Assert.True(Career.SetPlayerNode(top.State, top.State.Command.Root, tell: false) == null && top.Admiralty.GroupAskOf(atTop) == GroupAsk.NotOffered, "not at the theatre post");
        var (theatre, atTheatre, _) = World();
        theatre.State.Mode = CampaignMode.TheatreCommander;
        Assert.True(theatre.Admiralty.GroupAskOf(atTheatre) == GroupAsk.NotOffered, "not in Theatre Commander");
        var (port, atPort, _) = World();
        atPort.PortId = port.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && port.State.OwnerOf(b.id) == "blue").id;
        Assert.True(!atPort.AtSea && port.Admiralty.GroupAskOf(atPort) == GroupAsk.NotOffered, "not from port");
    }

    public static void TheSuperiorSaysNoAboutOneTimeInFour()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        sim.Admiralty.GroupRefuseOdds = 1;
        RequestResult no = sim.Admiralty.AskForGroup(his);
        Assert.True(no.Answer == RequestAnswer.Refused && !string.IsNullOrEmpty(no.Reply) && sim.State.Command.Help == null && helper.Mission == null, no.Reply ?? no.Refused);
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains(no.Reply)), "in Messages too");
        // ((COMMAND-7) A no starts a 12 h wait: not asked again the next hour.)
        Assert.True(sim.Admiralty.GroupAskOf(his) == GroupAsk.Waiting && sim.State.Command.NoHelpBefore == sim.State.Now.AddHours(Admiralty.GroupRefusedWaitHours), "a no starts the 12 h wait");
        int told = sim.State.Messages.Count;
        sim.State.Now = sim.State.Now.AddHours(1);
        Assert.True(sim.Admiralty.AskForGroup(his).Refused == "Not now." && sim.State.Messages.Count == told, "the next hour: not now");
        sim.State.Now = sim.State.Now.AddHours(Admiralty.GroupRefusedWaitHours);
        Assert.True(sim.Admiralty.AskForGroup(his).Reply != null && sim.State.Messages.Count == told + 1, "after the wait, asked again and told");

        // (Seeded: the same hour the same answer; over many hours about 1 in 4 for a plain superior.)
        sim.Admiralty.GroupRefuseOdds = null;
        DateTime start = sim.State.Now;
        int refused = 0, tries = 400;
        for (int i = 0; i < tries; i++)
        {
            sim.State.Now = start.AddHours(i);
            helper.SailedAt = sim.State.Now;
            sim.State.Command.NoHelpBefore = default;
            RequestResult first = sim.Admiralty.AskForGroup(his);
            if (first.Answer == RequestAnswer.Refused)
            {
                sim.State.Command.NoHelpBefore = default;
                Assert.True(first.Reply != null && sim.Admiralty.AskForGroup(his).Reply == first.Reply, $"the same hour, the same words ({first.Refused})");
                refused++;
                continue;
            }
            sim.State.Command.Release(sim.State, NodeOf(sim, helper), helper);
            NodeOf(sim, helper).FreeHand = false;
            sim.State.Command.Help = null;
            AtSeaAt(sim, helper, GeoPoint.Offset(SeaOfJapan, 90, 120));
        }
        double share = (double)refused / tries;
        Assert.True(share > 0.15 && share < 0.38, $"about 1 time in 4 ({share:0.00})");
        Assert.True(Admiralty.GroupRefuseBold < Admiralty.GroupRefusePlain && Admiralty.GroupRefusePlain < Admiralty.GroupRefuseCareful && Admiralty.GroupRefuseCareful < Admiralty.GroupRefuseSharp, "by character");
    }

    public static void AfterADayItGoesBackAndNotAgainFor48Hours()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        Assert.True(sim.Admiralty.AskForGroup(his).Answer == RequestAnswer.Approved, "(asked)");
        sim.State.Now = sim.State.Now.AddHours(23);
        sim.Admiralty.Update(0);
        Assert.True(sim.State.Command.Help != null && helper.Mission?.Kind == MissionKind.Follow, "with him for the 24 h");
        sim.State.Now = sim.State.Now.AddHours(1.1);
        sim.Admiralty.Update(0);
        CommandNode node = NodeOf(sim, helper);
        Assert.True(sim.State.Command.Help == null && node.Job == null && node.Work == null && helper.Mission == null, "back to its sector's work");
        Assert.True(sim.Admiralty.GroupAskOf(his) == GroupAsk.Waiting && sim.State.Command.NoHelpBefore == sim.State.Now.AddHours(48), "the 48 h wait");
        Assert.True(sim.Admiralty.AskForGroup(his).Answer == RequestAnswer.Refused && sim.State.Command.Help == null, "refused while it lasts");
        sim.State.Now = sim.State.Now.AddHours(48.1);
        Assert.True(sim.Admiralty.GroupAskOf(his) == GroupAsk.Available, "then free");
    }

    public static void ItEndsIfHisGroupGoesIntoPortOrIsSunk()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        sim.Admiralty.AskForGroup(his);
        his.PortId = sim.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == "blue").id;
        sim.Admiralty.Update(0);
        Assert.True(sim.State.Command.Help == null && NodeOf(sim, helper).Job == null && helper.Mission == null, "his group in port");
        Assert.True(sim.State.Command.NoHelpBefore == sim.State.Now.AddHours(48), "the wait starts when it ends");

        var (sunk, hisSunk, sunkSector) = World();
        TaskForce other = Under(sunk, sunkSector, "Escort Flotilla 3", 120);
        sunk.Admiralty.AskForGroup(hisSunk);
        sunk.State.TaskForces.Remove(hisSunk);
        sunk.Admiralty.Update(0);
        Assert.True(sunk.State.Command.Help == null && NodeOf(sunk, other).Job == null, "his group sunk");

        var (gone, hisGone, goneSector) = World();
        TaskForce lost = Under(gone, goneSector, "Escort Flotilla 3", 120);
        gone.Admiralty.AskForGroup(hisGone);
        gone.State.TaskForces.Remove(lost);
        gone.Admiralty.Update(0);
        Assert.True(gone.State.Command.Help == null, "the helper sunk");
    }

    // One at a time: a sector post's other group greyed while the first has it.
    public static void OneAtATime()
    {
        var (sim, his, sector) = World(CommandLevel.Sector);
        TaskForce second = Under(sim, sector, "Escort Flotilla 3", 40);
        CommandNode other = sim.State.Command.SectorsOf(North(sim)).First(r => r != sector);
        TaskForce sent = Under(sim, other, "Escort Flotilla 2", 200);
        Assert.True(sim.Admiralty.AskForGroup(his).Answer == RequestAnswer.Approved, "(asked)");
        Assert.True(sim.Admiralty.GroupAskOf(second) == GroupAsk.Elsewhere && sim.Admiralty.AskForGroup(second).Answer == RequestAnswer.Refused, "one at a time");
        Assert.True(sim.State.Command.Help.HelperId == sent.Id, "(the first still)");
    }

    // A real Follow: taken up again after a chase, left alone by its sector's rounds for the 24 h.
    public static void ItResumesAfterAChaseAndItsSectorLeavesItAlone()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        sim.Admiralty.AskForGroup(his);
        CommandNode node = NodeOf(sim, helper);
        helper.Mission = null;
        helper.Route.Clear();
        string refused = Commander.Retake(new AiContext { State = sim.State, Missions = sim.Missions }, helper, node.Work);
        Assert.True(refused == null && helper.Mission?.Kind == MissionKind.Follow && helper.Mission.TargetId == his.Id, $"the Follow taken up again ({refused})");

        sim.State.Now = sim.State.Now.AddHours(13);
        sim.AI.CommandNow();
        sim.Admiralty.Update(0);
        node = NodeOf(sim, helper);
        Assert.True(node.Job == $"{Admiralty.HelpJob}{his.Id}" && node.TaskedBy == sector.Id, $"still its order after a sector's rounds ({node.Job})");
    }

    // Ready in port: it sails to take it up.
    public static void AReadyGroupInPortIsSent()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        helper.Mission = null;
        helper.PortId = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == "blue").OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), SeaOfJapan)).First().id;
        helper.Position = sim.State.Position(sim.State.Base(helper.PortId));
        Assert.True(!helper.AtSea && sim.Admiralty.FindHelper(his) == helper, "in port and ready");
        Assert.True(sim.Admiralty.AskForGroup(his).Answer == RequestAnswer.Approved, "(asked)");
        CommandNode node = NodeOf(sim, helper);
        Assert.True(node.Work?.Kind == MissionKind.Follow && node.Work.TargetId == his.Id && helper.Mission == null, "its work waiting for it to sail");
    }

    // (A fleet moving ships between its sectors leaves alone the one its commander's superior has sent to follow him.)
    public static void TheFleetLeavesAGroupSentToFollowHimWhereItIs()
    {
        var (sim, his, sector) = World();
        CommandTree tree = sim.State.Command;
        CommandNode north = tree.FleetOf(sector);
        SectorMap map = sim.State.Sectors;
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120), spare = Under(sim, sector, "Escort Flotilla 2", 300);
        // (A sector of the fleet with nobody in it.)
        CommandNode shortOf = tree.SectorsOf(north).First(r => r != sector && map.Index(r.SectorId) >= 0 && map.SectorAt(map.Labels[map.Index(r.SectorId)]) == r.SectorId && !tree.Children(r).Any(n => n.Level == CommandLevel.TaskForce));
        Assert.True(sim.Admiralty.AskForGroup(his).Answer == RequestAnswer.Approved && sim.State.Command.Help.HelperId == helper.Id, "(asked)");
        GeoPoint area = map.Labels[map.Index(shortOf.SectorId)];
        var phase = new AdmiraltyOrder { Id = 901, Kind = OrderKind.Barrier, Title = "X phase 1: hold", SideId = "blue", Status = OrderStatus.Active, Phase = 1, Area = area, AreaNm = 50, Required = 24, DurationHours = 96, Deadline = sim.State.Now.AddHours(96) };
        var held = new HeldOperation { HolderId = north.Id, Operation = new AdmiraltyOperation { Id = 900, Name = "X", SideId = "blue", Status = OrderStatus.Active } };
        held.Phases.Add(phase);
        tree.Held.Add(held);
        // (The nearest of any group to the sector short of ships: without the rule it would be the one moved.)
        AtSeaAt(sim, helper, GeoPoint.Offset(area, 90, 10));
        helper.Mission = new GroupMission { Kind = MissionKind.Follow, TargetId = his.Id, Point = his.Position };
        NodeOf(sim, helper).ReassignedAt = default;
        NodeOf(sim, spare).ReassignedAt = default;
        sim.AI.CommandNow();
        Assert.True(north.LastMove == sim.State.Now, "(the fleet moved a group)");
        Assert.True(tree.SectorOf(NodeOf(sim, helper)) == sector && NodeOf(sim, helper).Job == $"{Admiralty.HelpJob}{his.Id}", $"not the one following him ({tree.SectorOf(NodeOf(sim, helper))?.Commander})");
    }

    // (No longer his post's group: over. A contact on: not until it is settled.)
    public static void ItEndsIfThePostChangesAndWaitsOutAContact()
    {
        var (moved, his, sector) = World();
        TaskForce helper = Under(moved, sector, "Escort Flotilla 3", 120);
        TaskForce elsewhere = Group(moved, "Escort Flotilla 2");
        moved.Admiralty.AskForGroup(his);
        Assert.True(Career.SetPlayerNode(moved.State, NodeOf(moved, elsewhere), tell: false) == null, "(another post)");
        Assert.True(!Career.Commands(moved.State, his), "(his old group no longer his)");
        moved.Admiralty.Update(0);
        Assert.True(moved.State.Command.Help == null && NodeOf(moved, helper).Job == null && moved.State.Command.NoHelpBefore == moved.State.Now.AddHours(48), "the post gone, it ends");

        var (sim, his2, sector2) = World();
        Under(sim, sector2, "Escort Flotilla 3", 120);
        sim.Admiralty.AskForGroup(his2);
        sim.State.Now = sim.State.Command.Help.Until.AddHours(1);
        sim.State.PendingEngagement = new Engagement();
        sim.Admiralty.Update(0);
        Assert.True(sim.State.Command.Help != null, "not during a contact");
        sim.State.PendingEngagement = null;
        sim.Admiralty.Update(0);
        Assert.True(sim.State.Command.Help == null, "then it ends");
    }

    // ((As Unwanted) In a chase as its time ends: over for him at once, its sector lets it go once the chase is done.)
    public static void InAChaseItsSectorLetsItGoAfterwards()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        sim.Admiralty.AskForGroup(his);
        CommandTree tree = sim.State.Command;
        tree.Memory.Tasks.Add(new ReturnTask { MoverId = helper.Id });
        sim.State.Now = tree.Help.Until.AddHours(1);
        sim.Admiralty.Update(0);
        CommandNode node = NodeOf(sim, helper);
        Assert.True(tree.Help == null && node.Job == $"{Admiralty.HelpJob}{his.Id}" && node.Work == null, $"not let go during its task ({node.Job})");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("leaves you")), "told");
        tree.Memory.Tasks.Clear();
        sim.AI.CommandNow();
        Assert.True(NodeOf(sim, helper).Job?.StartsWith(Admiralty.HelpJob) != true, $"let go after it ({NodeOf(sim, helper).Job})");
    }

    // (A promotion puts it under him: his, and nobody tells him it has left.)
    public static void APromotionMakesItHis()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        sim.Admiralty.AskForGroup(his);
        CommandTree tree = sim.State.Command;
        sim.State.CareerProgress.Rank = 2;
        Assert.True(Career.SetPlayerNode(sim.State, sector, tell: false) == null, "(promoted to the sector)");
        tree.Sync(sim.State);
        Assert.True(tree.Inside(NodeOf(sim, helper)) && !tree.Automatic(NodeOf(sim, helper)) && Career.Commands(sim.State, his), "(both under him now)");
        sim.State.Now = tree.Help.Until.AddHours(1);
        sim.Admiralty.Update(0);
        CommandNode node = NodeOf(sim, helper);
        Assert.True(tree.Help == null && node.Job == null && node.TaskedBy == 0 && helper.Mission?.Kind == MissionKind.Follow, "over, the group his to order");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("leaves you")), "not told it left");
    }

    // (The map's line: only while a group follows him, from the helper to him, as they move.)
    public static void TheLineExistsOnlyWhileAGroupFollows()
    {
        var (sim, his, sector) = World();
        TaskForce helper = Under(sim, sector, "Escort Flotilla 3", 120);
        Assert.True(sim.Admiralty.HelpLine() == null, "none before");
        sim.Admiralty.AskForGroup(his);
        Assert.True(sim.Admiralty.HelpLine() is (GeoPoint from, GeoPoint to) && GeoPoint.DistanceNm(from, helper.Position) < 0.01 && GeoPoint.DistanceNm(to, his.Position) < 0.01, "helper to him");
        helper.Position = GeoPoint.Offset(helper.Position, 0, 30);
        Assert.True(sim.Admiralty.HelpLine() is (GeoPoint moved, GeoPoint _) && GeoPoint.DistanceNm(moved, helper.Position) < 0.01, "with it as it moves");
        sim.State.Now = sim.State.Command.Help.Until.AddHours(1);
        sim.Admiralty.Update(0);
        Assert.True(sim.Admiralty.HelpLine() == null, "gone as it ends");
    }

    public static void ItIsSaved()
    {
        var (sim, his, sector) = World();
        Under(sim, sector, "Escort Flotilla 3", 120);
        sim.Admiralty.AskForGroup(his);
        sim.State.Command.NoHelpBefore = sim.State.Now.AddHours(5);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "G9-6", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(refused == null && loaded.Command.Help?.ForId == his.Id && loaded.Command.Help.Until == sim.State.Command.Help.Until && loaded.Command.NoHelpBefore == sim.State.Command.NoHelpBefore, "the help and the wait");
    }
}
