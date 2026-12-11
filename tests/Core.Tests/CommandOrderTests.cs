using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework F1) The three new orders: Return to port, Cover a landing, Guard a base; the player's and his commanders'.
internal static class CommandOrderTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // The test world with a Marine battalion at White Beach (ARG Tarawa's lift), red at sea gone and its AI asleep, DESRON 15 at sea.
    private static (CampaignSim Sim, TaskForce Desron) World()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ground.units.Add(new GroundUnitTemplate { id = "usmc_bn", name = "Marine Battalion", side = "blue", nation = "US", strength = 4, landUnits = { "usa_mbt_m60" } });
            campaign.ground.lift["usn_lha_tarawa"] = 3;
            campaign.forces.Add(new ForceDefinition { name = "3rd Marines", side = "blue", @base = "white_beach", type = ForceType.Ground, units = { "usmc_bn" } });
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = OpenSea;
        desron.Route.Clear();
        desron.LeavingPortUntil = default;
        return (sim, desron);
    }

    private static void Run(CampaignSim sim, double hours, Func<bool> until = null)
    {
        for (int step = 0; step < hours * 6 && !(until?.Invoke() ?? false); step++)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            TestWorld.Pass(sim);
        }
    }

    // Return to port: the port that can resupply it, or the one picked; it sails in and the mission ends there. Not an enemy port.
    public static void ReturnToPortSailsIn()
    {
        var (sim, desron) = World();
        BaseDefinition best = sim.Missions.ResupplyPort(desron);
        Assert.True(best != null && sim.State.OwnerOf(best.id) == "blue" && best.kind != BaseKind.AirBase, $"a port of ours ({best?.id})");
        Assert.True(sim.Missions.ReturnToPort(desron) == null && desron.Mission.Kind == MissionKind.ReturnToPort && desron.Mission.BaseId == best.id
                    && desron.DestinationPortId == best.id, "ordered, for that port");
        Assert.True(sim.Missions.Describe(desron) == $"returning to {best.name}", sim.Missions.Describe(desron));
        Run(sim, 24, () => !desron.AtSea);
        // (A mission of a group in port is dropped at the next step's Missions.Update.)
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!desron.AtSea && desron.PortId == best.id && desron.Mission == null, $"in {desron.PortId} for {best.id}, its mission over");

        BaseDefinition enemy = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red" && b.kind != BaseKind.AirBase);
        var (sim2, desron2) = World();
        Assert.True(sim2.Missions.ReturnToPort(desron2, enemy) != null && desron2.Mission == null, "not into an enemy port");
    }

    // Cover a landing: only one of our landing groups at sea (troops aboard); it keeps just ahead of it, and is over (told) once it is gone.
    public static void CoverLandingScreensItsLanding()
    {
        var (sim, desron) = World();
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce other = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        sim.Orders.Sortie(other);
        Assert.True(sim.Missions.CoverLanding(desron, other) != null, "not a group without troops");
        foreach (GroundUnit unit in sim.State.GroundUnits.Where(g => g.SideId == "blue").ToList())
            Assert.True(sim.Invasions.Embark(unit, tarawa) == null, "embarked");
        sim.Orders.Sortie(tarawa);
        tarawa.Position = GeoPoint.Offset(OpenSea, 0, 20);
        tarawa.Route.Clear();
        tarawa.LeavingPortUntil = default;
        Assert.True(sim.Missions.LandingGroup(tarawa), "a landing group at sea");
        Assert.True(sim.Missions.CoverLanding(desron, tarawa) == null && desron.Mission.Kind == MissionKind.CoverLanding, "covering it");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(desron.Route.Count > 0 && GeoPoint.DistanceNm(desron.Route.Last().Point, tarawa.Position) < 5, "for its station by it");
        sim.State.TaskForces.Remove(tarawa);
        int told = sim.State.Feed.Count;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(desron.Mission == null && sim.State.Feed.Skip(told).Any(m => m.Text.Contains("cover over")), "over, told");
    }

    // Guard a base: off one of our bases near the sea, it closes with an enemy group seen within GuardNm of it; not an enemy's base.
    public static void GuardBaseHoldsAndCloses()
    {
        var (sim, desron) = World();
        BaseDefinition maizuru = sim.State.Definition.Base("maizuru");
        Assert.True(sim.Missions.GuardBase(desron, maizuru) == null && desron.Mission.Kind == MissionKind.GuardBase, "guarding Maizuru");
        GeoPoint off = sim.Missions.GuardPoint(maizuru).Value;
        Assert.True(GeoPoint.DistanceNm(desron.Route.Last().Point, off) < 5, "for the water off it");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        Assert.True(sim.Nav.TrySnapToSea(GeoPoint.Offset(sim.State.Position(maizuru), 0, 40), out GeoPoint near), "sea near Maizuru");
        frunze.Position = near;
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(desron.Mission?.TargetId == frunze.Id && sim.Missions.Describe(desron).Contains("closing"), $"closing with Frunze Group ({sim.Missions.Describe(desron)})");
        BaseDefinition enemy = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red");
        Assert.True(sim.Missions.GuardBase(desron, enemy) != null, "not an enemy's base");
    }

    // A guarded base lost under a commander-run group: the guard given up (a routine line), the player told once it needs
    // orders (the stop), with the reason.
    public static void GuardedBaseLostNeedsOrders()
    {
        var (sim, desron) = World();
        Assert.True(sim.Missions.GuardBase(desron, sim.State.Definition.Base("maizuru")) == null, "guarding Maizuru");
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        sim.State.BaseOwner["maizuru"] = "red";
        int before = sim.State.Messages.Count;
        sim.Advance(sim.State.Now.AddMinutes(1));
        sim.AI.CommandNow();
        List<SideMessage> told = sim.State.Messages.Skip(before).Where(m => m.MoverId == desron.Id).ToList();
        Assert.True(desron.Mission?.Kind != MissionKind.GuardBase && node.NeedsOrders, "given up, needs orders");
        Assert.True(told.Count(m => m.Level != MessageLevel.Routine) == 1 && told.Any(m => m.Stop == FastForwardStop.CommanderNeedsOrders && m.Text.Contains("lost")),
            $"told once, with why ({string.Join(" | ", told.Select(m => $"{m.Level}: {m.Text}"))})");
    }

    // Cover a landing under a commander: put away (a chase), taken up again; the landing gone, needs orders, told once.
    public static void CoverLandingUnderACommander()
    {
        var (sim, desron) = World();
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        foreach (GroundUnit unit in sim.State.GroundUnits.Where(g => g.SideId == "blue").ToList())
            Assert.True(sim.Invasions.Embark(unit, tarawa) == null, "embarked");
        sim.Orders.Sortie(tarawa);
        tarawa.Position = GeoPoint.Offset(OpenSea, 0, 20);
        tarawa.Route.Clear();
        tarawa.LeavingPortUntil = default;
        Assert.True(sim.Missions.CoverLanding(desron, tarawa) == null, "covering");
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(node.Work?.Kind == MissionKind.CoverLanding && node.Work.TargetId == tarawa.Id, "its work: the cover");
        desron.Mission = null;
        sim.AI.CommandNow();
        Assert.True(desron.Mission?.Kind == MissionKind.CoverLanding && desron.Mission.TargetId == tarawa.Id, "taken up again");
        sim.State.TaskForces.Remove(tarawa);
        int before = sim.State.Messages.Count;
        sim.Advance(sim.State.Now.AddMinutes(1));
        sim.AI.CommandNow();
        List<SideMessage> told = sim.State.Messages.Skip(before).Where(m => m.MoverId == desron.Id && m.Level != MessageLevel.Routine).ToList();
        Assert.True(node.NeedsOrders && told.Count == 1 && told[0].Stop == FastForwardStop.CommanderNeedsOrders, $"needs orders, told once ({told.Count})");
    }

    // The contact screen's LEAVE TO COMMANDER (CommandBattles.Settle on the contact waiting): fought, reported, and the
    // contact gone, so the screen closes.
    public static void LeaveToCommanderSettlesTheContact()
    {
        var (sim, desron) = World();
        CommandTree tree = sim.State.Command;
        tree.Set(tree.NodeOf(desron.Id), Automation.Automatic);
        tree.Sync(sim.State);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 10);
        frunze.Route.Clear();
        var engagement = new Engagement { Id = 91, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(desron);
        engagement.Contacts.Add(frunze);
        sim.State.PendingEngagement = engagement;
        Assert.True(CommandBattles.Commanders(sim.State, engagement), "the commander's contact: the button shown");
        int reports = sim.State.Reports.Count;
        Assert.True(CommandBattles.Settle(sim, engagement) != null, "settled");
        Assert.True(sim.State.PendingEngagement == null && sim.State.Reports.Count > reports && sim.State.Reports.Last().EngagementId == 91, "reported, the contact gone");
    }

    // ((Leave to commander uses the Deploy tab changes too) The screen's LEAVE TO COMMANDER fights with the screen's
    // deployment: Escort Flotilla 2 (in reach, not in contact) ticked out, DESRON 15 kept, the battle is DESRON's alone; everything ticked
    // out is refused (no free break-away), and nothing settled.
    public static void LeaveToCommanderUsesTheScreensDeployment()
    {
        var (sim, desron) = World();
        CommandTree tree = sim.State.Command;
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = GeoPoint.Offset(desron.Position, 270, 15);
        flotilla.Route.Clear();
        flotilla.LeavingPortUntil = default;
        tree.Set(tree.NodeOf(desron.Id), Automation.Automatic);
        tree.Set(tree.NodeOf(flotilla.Id), Automation.Automatic);
        tree.Sync(sim.State);
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 10);
        frunze.Route.Clear();
        var engagement = new Engagement { Id = 92, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(desron);
        engagement.Contacts.Add(frunze);
        sim.State.PendingEngagement = engagement;
        Assert.True(CommandBattles.Commanders(sim.State, engagement), "the commander's contact");
        Assert.True(sim.Battles.InReach(engagement, "blue").Contains(flotilla), "the flotilla in reach: on the screen");

        Assert.True(CommandBattles.NothingLeftDeployed(sim, engagement, new Deployment()), "everything ticked out: refused");
        Assert.True(sim.State.PendingEngagement == engagement, "nothing settled");

        var chosen = new Deployment();
        chosen.TaskForces.Add(desron);
        chosen.Placements[desron.Id] = new Placement { Position = desron.Position, Waypoint = frunze.Position };
        Assert.True(!CommandBattles.NothingLeftDeployed(sim, engagement, chosen), "DESRON deployed");
        int reports = sim.State.Reports.Count;
        Assert.True(CommandBattles.Settle(sim, engagement, chosen) != null, "settled");
        BattleReport report = sim.State.Reports.Last();
        Assert.True(sim.State.PendingEngagement == null && sim.State.Reports.Count > reports && report.EngagementId == 92, "reported, the contact gone");
        List<string> present = report.Player.Present;
        Assert.True(present.Any(p => p.Contains("DESRON 15")) && !present.Any(p => p.Contains("Escort Flotilla 2")), $"DESRON's battle alone ({string.Join("; ", present)})");
    }

    // Its commander works within them: a guard's border is GuardNm round its base; the mission taken up again after a chase; saved and
    // loaded as they were.
    public static void CommanderWorksWithinTheNewOrders()
    {
        var (sim, desron) = World();
        BaseDefinition maizuru = sim.State.Definition.Base("maizuru");
        Assert.True(sim.Missions.GuardBase(desron, maizuru) == null, "guarding");
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(node.Work?.Kind == MissionKind.GuardBase && node.Work.BaseId == "maizuru", "its work: the guard");
        CommandBorder border = sim.AI.Commander.Border(node, desron);
        Assert.True(border.RadiusNm == Missions.GuardNm && GeoPoint.DistanceNm(border.Centre, sim.State.Position(maizuru)) < 0.01, "its border round Maizuru");
        desron.Mission = null;
        sim.AI.CommandNow();
        Assert.True(desron.Mission?.Kind == MissionKind.GuardBase && desron.Mission.BaseId == "maizuru", "taken up again");

        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F1b", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        TaskForce back = loaded.TaskForces.First(t => t.Id == desron.Id);
        Assert.True(back.Mission?.Kind == MissionKind.GuardBase && loaded.Command.NodeOf(desron.Id).Work.Kind == MissionKind.GuardBase, "saved and loaded");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        // Sent home by Return to port under its commander and in: quiet (no notice, no stop), a reserve in that port, refitting; a
        // routine line once refitted.
        Assert.True(sim.Missions.ReturnToPort(desron) == null, "return to port");
        tree.Detach(sim.State, desron.Id);
        tree.ReturnToAutomatic(node);
        tree.Sync(sim.State);
        Assert.True(node.Work?.Kind == MissionKind.ReturnToPort, "its work: return to port");
        int before = sim.State.Messages.Count;
        Run(sim, 24, () => !desron.AtSea);
        sim.AI.CommandNow();
        Assert.True(!desron.AtSea && !node.NeedsOrders && node.FreeHand && node.HomePortId == desron.PortId && node.Work == null, "in, a quiet reserve");
        Assert.True(!sim.State.Messages.Skip(before).Any(m => m.MoverId == desron.Id && (m.Level != MessageLevel.Routine || m.Stop != FastForwardStop.None)),
            "nothing to the player but routine lines");
        Run(sim, 48, () => !node.Refitting);
        Assert.True(!node.Refitting && sim.State.Messages.Skip(before).Any(m => m.MoverId == desron.Id && m.Text.Contains("refitted")), "refitted: a routine line");
    }

    // (A group under direct control tells the player) Return to port under direct control: in, the "needs orders" stop; an
    // escort under direct control whose convoy is gone too. Under its commander with an Automatic sector above it (F3, made by hand), a
    // mission it can't carry on goes to that sector, not the player; with the sector Manual and a fleet Automatic above, to the fleet.
    public static void NeedsOrdersGoesUpTheTree()
    {
        var (sim, desron) = World();
        Assert.True(sim.Missions.ReturnToPort(desron) == null, "return to port, under direct control");
        int before = sim.State.Messages.Count;
        Run(sim, 24, () => !desron.AtSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.Messages.Skip(before).Count(m => m.MoverId == desron.Id && m.Stop == FastForwardStop.CommanderNeedsOrders && m.Level == MessageLevel.Notice) == 1,
            "in as ordered: the player told, the needs-orders stop");

        var (sim2, desron2) = World();
        TaskForce other = sim2.State.TaskForces.First(t => t.Name == "Escort Flotilla 2");
        sim2.Orders.Sortie(other);
        other.Position = GeoPoint.Offset(OpenSea, 0, 30);
        other.Route.Clear();
        Assert.True(sim2.Missions.Follow(desron2, other) == null, "follow, under direct control");
        sim2.State.TaskForces.Remove(other);
        before = sim2.State.Messages.Count;
        sim2.Advance(sim2.State.Now.AddMinutes(1));
        Assert.True(desron2.Mission == null && sim2.State.Messages.Skip(before).Any(m => m.MoverId == desron2.Id && m.Stop == FastForwardStop.CommanderNeedsOrders), "the group followed gone: the stop");

        var (sim3, desron3) = World();
        CommandTree tree = sim3.State.Command;
        CommandNode fleet = tree.AddCommand(CommandLevel.Fleet, tree.Root.Id, "Seventh Fleet");
        CommandNode sector = tree.AddCommand(CommandLevel.Sector, fleet.Id, "Sea of Japan");
        tree.Set(fleet, Automation.Automatic);
        tree.Set(sector, Automation.Manual);
        CommandNode node = tree.NodeOf(desron3.Id);
        tree.Move(node, sector);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim3.State);
        // ((F3-2a) Only a region gives a task force orders: its own under direct control, the player.)
        Assert.True(tree.HandlerOf(node) == null, "the sector under direct control: the player, not the fleet");
        tree.Set(sector, Automation.Automatic);
        Assert.True(tree.HandlerOf(node) == sector, "the sector on its own: the sector's");
        tree.Set(sector, Automation.Manual);
        tree.Set(fleet, Automation.Manual);
        Assert.True(tree.HandlerOf(node) == null && tree.PlayerIsSuperior(node), "all under direct control up to the player: the player");
        tree.Set(fleet, Automation.Automatic);
        // ((F3-2a) The sector running on its fleet's setting: the sector's commander handles it.)
        tree.Set(sector, Automation.Inherit);
        node.Work = new GroupMission { Kind = MissionKind.Follow, TargetId = 999999 };
        desron3.Mission = null;
        before = sim3.State.Messages.Count;
        sim3.AI.CommandNow();
        Assert.True(node.AwaitsSuperior && !node.NeedsOrders && !sim3.State.Messages.Skip(before).Any(m => m.Stop == FastForwardStop.CommanderNeedsOrders),
            "its mission impossible: to its sector, the player not told");
    }

    // The commander's "don't go past" area the map draws dashed: ours with a limit, nothing else.
    public static void LimitIsShownForOurGroup()
    {
        var (sim, desron) = World();
        Assert.True(CommandRules.LimitOf(sim.State, desron) == null, "none set");
        CommandNode node = sim.State.Command.NodeOf(desron.Id);
        node.Steering.Limit = new[] { 0.0, 120, 240 }.Select(b => GeoPoint.Offset(OpenSea, b, 100)).ToList();
        Assert.True(CommandRules.LimitOf(sim.State, desron) == node.Steering.Limit, "ours, under direct control too: shown");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Assert.True(CommandRules.LimitOf(sim.State, frunze) == null, "never the enemy's");
    }

    // The contact screen's warning line for an important battle left to the commander: a carrier in it named; a minor one none.
    public static void LeaveWarningForAnImportantBattle()
    {
        var (sim, desron) = World();
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(desron.Position, 90, 10);
        frunze.Route.Clear();
        var minor = new Engagement { Id = 92, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        minor.Contacts.Add(desron);
        minor.Contacts.Add(frunze);
        string warning = CommandBattles.LeaveWarning(sim, minor);
        bool important = BattleImportance.Why(BattleImportance.Of(sim, minor)) != null;
        Assert.True(important == (warning != null), "a warning exactly when it is important");
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(carrier);
        carrier.Position = desron.Position;
        var big = new Engagement { Id = 93, Point = desron.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        big.Contacts.Add(carrier);
        big.Contacts.Add(frunze);
        Assert.True(CommandBattles.LeaveWarning(sim, big) is string line && line.StartsWith("An important battle: ") && line.EndsWith("settles it at once."), CommandBattles.LeaveWarning(sim, big));
    }
}
