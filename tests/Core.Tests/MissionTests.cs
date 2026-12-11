using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MissionTests
{
    // Mid Sea of Japan, open sea.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // The test world without Red at sea (no contacts), DESRON 15 at sea at `at`.
    private static (CampaignSim Sim, TaskForce Desron) World(GeoPoint at)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = at;
        desron.Route.Clear();
        return (sim, desron);
    }

    // A patrol sails round the box's four corners, and round again once done.
    public static void PatrolGoesRoundAndRound()
    {
        var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 100));
        Assert.True(sim.Missions.Patrol(desron, OpenSea) == null, "patrol ordered");
        GeoPoint[] corners = desron.Route.Where(p => p.IsWaypoint).Select(p => p.Point).ToArray();
        Assert.True(corners.Length == 4, $"four corners ({corners.Length})");
        Assert.True(corners.All(c => System.Math.Abs(GeoPoint.DistanceNm(c, OpenSea) - Missions.AreaNm * System.Math.Sqrt(2)) < 3), "round the box");
        Assert.True(GeoPoint.DistanceNm(corners[0], desron.Position) == corners.Min(c => GeoPoint.DistanceNm(c, desron.Position)), "the nearest corner first");
        desron.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(desron.Route.Count(p => p.IsWaypoint) == 4 && desron.Mission?.Kind == MissionKind.Patrol, "round again");
        Assert.True(sim.Missions.Describe(desron).EndsWith("a box 80 nm across"), sim.Missions.Describe(desron));
    }

    // The box as large as chosen from the MISSION menu (0.18.2): a patrol's corners and a hunt's reach with it; a
    // mission from an older save (no size) keeps the usual box.
    public static void AreaSizeIsChosen()
    {
        var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 200));
        double large = Missions.Sizes.Max();
        Assert.True(sim.Missions.Patrol(desron, OpenSea, large) == null, "a large patrol ordered");
        GeoPoint[] corners = desron.Route.Where(p => p.IsWaypoint).Select(p => p.Point).ToArray();
        Assert.True(corners.Length == 4 && corners.All(c => System.Math.Abs(GeoPoint.DistanceNm(c, OpenSea) - large * System.Math.Sqrt(2)) < 3),
            $"round a {large * 2:0} nm box");
        Assert.True(sim.Missions.Describe(desron).EndsWith($"a box {large * 2:0} nm across"), sim.Missions.Describe(desron));

        // A hunt of the smallest box reaches less far: Frunze Group 80 nm off is beyond it; the usual box reaches it.
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 80);
        frunze.Route.Clear();
        double small = Missions.Sizes.Min();
        Assert.True(Missions.ReachOf(new GroupMission { AreaNm = small }) < 80 && Missions.ReachOf(new GroupMission()) == Missions.HuntNm, "reach in proportion");
        Assert.True(sim.Missions.Hunt(desron, OpenSea, small) == null && desron.Mission.TargetId == 0, "the small hunt doesn't reach Frunze Group");
        Assert.True(sim.Missions.Hunt(desron, OpenSea) == null && desron.Mission.TargetId == frunze.Id, "the usual one does");
        desron.Mission.AreaNm = 0;
        Assert.True(Missions.AreaOf(desron.Mission) == Missions.AreaNm, "an older save's mission: the usual box");
    }

    // A hunt closes with a known enemy group near its area, a convoy as any other ((1.0.4) Warships only, which let one pass, is gone).
    public static void HuntClosesWithTheEnemy()
    {
        var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 60));
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 80);
        frunze.Route.Clear();
        Assert.True(sim.Missions.Hunt(desron, OpenSea) == null, "hunt ordered");
        GeoPoint end = desron.Route.Last().Point;
        Assert.True(GeoPoint.DistanceNm(end, frunze.Position) < 5 && desron.Mission.TargetId == frunze.Id, "for Frunze Group");

        sim.State.TaskForces.Remove(frunze);
        // ((Rework A) 30 s, not 10 min: at 6x it reached the area's first corner, 3.4 nm off, within the step.)
        sim.Advance(sim.State.Now.AddSeconds(30));
        Assert.True(desron.Mission.TargetId == 0 && desron.Route.Count(p => p.IsWaypoint) == 4,
                    $"none left: patrolling the area (target {desron.Mission.TargetId}, {desron.Route.Count(p => p.IsWaypoint)} corners ahead)");

        var convoy = sim.Supply.Sail("red", sim.State.Definition.Base("shanghai"), sim.State.Definition.Base("zhoushan"), new BaseStock { ShipFuelT = 3000 });
        convoy.Position = GeoPoint.Offset(OpenSea, 0, 50);
        convoy.Route.Clear();
        desron.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(desron.Mission.TargetId == convoy.Id,
                    $"Engage all: after the convoy (target {desron.Mission.TargetId}, convoy {convoy.Id} {(sim.State.TaskForces.Contains(convoy) ? "at sea" : "gone")} {GeoPoint.DistanceNm(convoy.Position, OpenSea):0} nm from the area)");
    }

    // Under the fog a hunt chases only contacts seen lately: one lost hours ago isn't chased, and one gone to and not
    // found is given up; either way it patrols its area rather than sitting on an empty sea.
    public static void HuntLeavesStaleContacts()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t.Name != "Frunze Group");
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(frunze);
        desron.Position = GeoPoint.Offset(OpenSea, 270, 40);
        desron.Route.Clear();
        // Frunze Group far off, unseen; our picture of it: 60 nm east of the area, last seen 3 h ago.
        frunze.Position = GeoPoint.Offset(OpenSea, 0, 500);
        frunze.Route.Clear();
        GeoPoint seen = GeoPoint.Offset(OpenSea, 90, 60);
        var contact = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = seen, LastSeen = sim.State.Now.AddHours(-3), Count = 3 };
        sim.State.IntelOf("blue").Contacts[frunze.Id] = contact;
        Assert.True(sim.Missions.Hunt(desron, OpenSea) == null && desron.Mission.TargetId == 0, "a contact 3 h old isn't chased");

        // ((Rework A) 2 min ago, 15 before: a ship's contact grows uncertain at 6 x 25 kn, past Missions.FreshNm in 8 min.)
        contact.LastSeen = sim.State.Now.AddMinutes(-2);
        desron.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(5));
        Assert.True(desron.Mission.TargetId == frunze.Id, "one seen 7 min ago is");
        for (int i = 0; i < 16; i++)
            sim.Advance(sim.State.Now.AddMinutes(15));
        Assert.True(desron.Mission.TargetId == 0 && desron.Route.Count(p => p.IsWaypoint) > 0, "not found: back to patrolling the area");
    }

    // A hunt doesn't go back after an enemy it has just avoided.
    public static void HuntRespectsAnAvoid()
    {
        for (int i = 0; i < 30; i++)
        {
            var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 40));
            for (int n = 0; n < i; n++)
                sim.State.NextId();   // (another contact id: another roll)
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            sim.Orders.Sortie(frunze);
            frunze.Position = GeoPoint.Offset(OpenSea, 90, 60);
            frunze.Route.Clear();
            // ((1.0.4 contact rings, S3) Frunze Group on Close (50 nm), so that DESRON 15's ring (80) opens the contact and he may avoid it: at its
            // own Far (110) it would open it, and he would get no Avoid.)
            frunze.Ring = ContactRing.Close;
            sim.Missions.Hunt(desron, OpenSea);
            // (100 nm apart at first: the hunt closes to DESRON 15's 80.)
            for (int n = 0; n < 12 && sim.State.PendingEngagement == null; n++)
                sim.Advance(sim.State.Now.AddMinutes(5));
            Engagement contact = sim.State.PendingEngagement;
            Assert.True(contact != null && contact.Contacts.Contains(frunze), "(contact with Frunze Group)");
            if (!sim.Battles.Avoid(contact))
                continue;
            // Frunze Group moves off a little and holds, 43 nm from the area's nearest corner (beyond the 40 nm close range).
            frunze.Position = GeoPoint.Offset(OpenSea, 90, 100);
            frunze.Route.Clear();
            for (int n = 0; n < 12; n++)
                sim.Advance(sim.State.Now.AddMinutes(15));
            Assert.True(sim.State.PendingEngagement == null && desron.Mission.TargetId != frunze.Id, "3 h on: no new contact, Frunze Group not hunted");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // Under Avoid contact a hunt only patrols.
    public static void HuntUnderAvoidContactOnlyPatrols()
    {
        var (sim, desron) = World(GeoPoint.Offset(OpenSea, 270, 40));
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 110);
        frunze.Route.Clear();
        desron.Rules = Rules.AvoidContact;
        sim.Missions.Hunt(desron, OpenSea);
        Assert.True(desron.Mission.TargetId == 0 && desron.Route.Count(p => p.IsWaypoint) == 4, "patrolling, not closing");
    }

    // An escort keeps just ahead of the convoy, and is done once the convoy is in port.
    public static void EscortSailsWithTheConvoy()
    {
        var (sim, desron) = World(OpenSea);
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        desron.Position = GeoPoint.Offset(convoy.Position, 180, 30);
        Assert.True(sim.Missions.Escort(desron, convoy) == null, "escort ordered");
        // ((Rework A) In the game's steps of a minute at most, CampaignSim.MaxStepSeconds: a 30 min step is 36 nm of a 12 kn convoy's at 6x.)
        for (int i = 0; i < 6 * 60; i++)
            sim.Advance(sim.State.Now.AddSeconds(CampaignSim.MaxStepSeconds));
        Assert.True(GeoPoint.DistanceNm(desron.Position, convoy.Position) <= Missions.StationNm + 3,
                    $"with the convoy ({GeoPoint.DistanceNm(desron.Position, convoy.Position):0.0} nm)");
        sim.State.TaskForces.Remove(convoy);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(desron.Mission == null && sim.State.Messages.Any(m => m.Text.Contains("escort over")), "the convoy gone: escort over");
    }

    // Engage all meets an enemy convoy ((1.0.4) Warships only, under which it passed by without a contact, is gone: State.Rules).
    public static void EngageAllMeetsAConvoy()
    {
        var (sim, desron) = World(OpenSea);
        TaskForce convoy = sim.Supply.Sail("red", sim.State.Definition.Base("shanghai"), sim.State.Definition.Base("zhoushan"), new BaseStock { ShipFuelT = 3000 });
        convoy.Position = GeoPoint.Offset(OpenSea, 0, 50);
        convoy.Route.Clear();
        Assert.True(desron.Rules == Rules.EngageAll, "(Engage all: a group's rule unless set)");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement?.Contacts.Contains(convoy) == true, "Engage all: contact");
    }

    // ((1.0.4: the choice of whom to engage on the mission panel is obsolete) Two rules are left, and
    // a save's group under one that is gone is read as what it did against everything but a convoy: Warships only as Engage all, Convoys only
    // as Avoid contact, by name as a save writes them or by their old numbers; Avoid contact keeps its number.
    public static void ASavedGroupUnderARuleThatIsGoneIsReadAsOneOfTheTwo()
    {
        Assert.True(Enum.GetNames(typeof(Rules)).SequenceEqual(new[] { "EngageAll", "AvoidContact" }) && (int)Rules.AvoidContact == 2, "two rules, Avoid contact's number kept");
        var (sim, desron) = World(OpenSea);
        desron.Rules = Rules.AvoidContact;
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 25), CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        const string written = "\"Rules\":\"AvoidContact\"";
        Assert.True(saved.Split(new[] { written }, StringSplitOptions.None).Length == 2, "(written by name, this group's alone)");
        foreach (var (was, now) in new[]
                 {
                     ("\"AvoidContact\"", Rules.AvoidContact), ("\"EngageAll\"", Rules.EngageAll), ("\"WarshipsOnly\"", Rules.EngageAll), ("\"ConvoysOnly\"", Rules.AvoidContact),
                     ("0", Rules.EngageAll), ("1", Rules.EngageAll), ("2", Rules.AvoidContact), ("3", Rules.AvoidContact), ("7", Rules.EngageAll),
                 })
        {
            CampaignState loaded = CampaignSave.Read(saved.Replace(written, "\"Rules\":" + was), sim.State.Definition, out _, out string refused);
            TaskForce group = loaded?.TaskForces.FirstOrDefault(t => t.Id == desron.Id);
            Assert.True(group != null && group.Rules == now, $"saved as {was}: read as {now} ({group?.Rules.ToString() ?? refused})");
        }
    }

    // Avoid contact: a contact is avoided by itself, or, if that fails, waits for the player as a failed avoid.
    // ((1.0.4 contact rings, S6.3: a group of his on Avoid contact opens no fight with its own ring, so it is only ever caught at the enemy's
    // ring; caught so, it still breaks away by itself with today's chance, the one exception to "no Avoid when they
    // opened it", Battles.AvoidContactBreaksAwayWhenCaught.) Both outcomes, as before, each contact one they opened.
    public static void AvoidContactBreaksAwayByItself()
    {
        int avoided = 0, failed = 0;
        for (int i = 0; i < 12; i++)
        {
            var (sim, desron) = World(OpenSea);
            for (int n = 0; n < i; n++)
                sim.State.NextId();   // (another contact id: another roll)
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            sim.Orders.Sortie(frunze);
            // ((No contact if nothing to fight) 80 nm off, DESRON 15 under Avoid contact only defends and the Frunze Group, no
            // faster, has nothing reaching it (its missiles 65 nm): nothing to fight, no contact. Within them, 50 nm off: the contact.)
            frunze.Route.Clear();
            desron.Rules = Rules.AvoidContact;
            if (i == 0)
            {
                frunze.Position = GeoPoint.Offset(OpenSea, 90, 80);
                Assert.True(sim.Battles.NothingToFight(desron, frunze, 80) && sim.Battles.NothingToFight(frunze, desron, 80), "80 nm off: nothing to fight");
                Assert.True(!(sim.Battles.Detect() is Engagement none && none.Contacts.Contains(desron) && none.Contacts.Contains(frunze)), "80 nm off: no contact");
            }
            frunze.Position = GeoPoint.Offset(OpenSea, 90, 50);
            sim.Advance(sim.State.Now.AddMinutes(10));
            Engagement contact = sim.State.PendingEngagement;
            int alerts = sim.State.Messages.Count(m => m.Kind == MessageKind.Contact && m.Level == MessageLevel.Alert);
            if (contact == null)
            {
                Assert.True(sim.State.Messages.Any(m => m.Text.Contains("broke away") && m.Level == MessageLevel.Notice) && desron.Route.Count > 0, "broke away by itself, withdrawing");
                Assert.True(alerts == 0, "no alert: nothing for the player to decide");
                avoided++;
            }
            else
            {
                Assert.True(contact.TheyOpened && contact.AvoidFailed && !Battles.AvoidAllowed(contact), "caught at their ring, asked only once the break-away failed, no Avoid button");
                Assert.True(alerts == 1, $"one alert for the contact the player must decide ({alerts})");
                failed++;
            }
        }
        Assert.True(avoided > 0 && failed > 0, $"both outcomes seen ({avoided} avoided, {failed} failed)");
    }

    // Missions need a task force at sea, and a convoy of ours to escort; a plain course ends them.
    public static void MissionsNeedTheirConditions()
    {
        var (sim, desron) = World(OpenSea);
        TaskForce inPort = sim.State.TaskForces.First(t => t.SideId == "blue" && !t.AtSea && t.Convoy == null);
        Assert.True(sim.Missions.Patrol(inPort, OpenSea) != null && inPort.Mission == null, "in port: refused");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        Assert.True(sim.Missions.Escort(desron, frunze) != null, "not a convoy of ours: refused");
        sim.Missions.Patrol(desron, OpenSea);
        Assert.True(sim.Missions.Course(desron, GeoPoint.Offset(OpenSea, 0, 30), append: false) == null, "course plotted");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(desron.Mission == null && desron.Route.Count(p => p.IsWaypoint) == 1, "a plain course: no mission");

        // A waypoint more (Shift+right-click) during a mission: the group goes there next, not round the rest of the box.
        sim.Missions.Patrol(desron, OpenSea);
        Assert.True(desron.Route.Count > 1, "patrolling round its box");
        GeoPoint waypoint = GeoPoint.Offset(desron.Position, 180, 20);
        Assert.True(sim.Missions.Course(desron, waypoint, append: true) == null, "waypoint added");
        Assert.True(desron.Mission == null && desron.Route.Count(p => p.IsWaypoint) == 1
                    && GeoPoint.DistanceNm(desron.Route[desron.Route.Count - 1].Point, waypoint) < 1, "the waypoint is the course, the box is gone");

        // Ended from the mission menu: it holds where it is, told so; ended again, nothing happens.
        sim.Missions.Hunt(desron, OpenSea);
        Assert.True(desron.Mission != null && desron.Route.Count > 0, "hunting");
        int messages = sim.State.Messages.Count;
        sim.Missions.End(desron);
        GeoPoint at = desron.Position;
        sim.Advance(sim.State.Now.AddMinutes(30));
        Assert.True(desron.Mission == null && desron.Route.Count == 0 && GeoPoint.DistanceNm(desron.Position, at) < 0.1, "mission ended: holding");
        Assert.True(sim.State.Messages.Skip(messages).Any(m => m.Text.Contains("mission ended")), "told");
        messages = sim.State.Messages.Count;
        sim.Missions.End(desron);
        Assert.True(sim.State.Messages.Count == messages, "no mission: nothing to end");
    }
}
