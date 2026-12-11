using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (Rework G8, G8b) A SEAL insertion: its ring off a coast, its 5 minutes in the ring, what its mission file says, and the two rules of a battle it switches off.
internal static class SealInsertionTests
{
    private static readonly GeoPoint Coast = new GeoPoint(46.6, 142.7);

    // Land north of 46.6, sea south of it `depth` deep.
    private static Seabed SeaSouthOf(short depth) => Seabed.Made(Coast, (lat, lon) => lat >= Coast.Lat ? (short)10 : (short)-depth, _ => 0);

    public static void TheRingIsAbout5NmOffTheBeach()
    {
        SealInsertions.Spot spot = SealInsertions.RingNear(SeaSouthOf(60), Coast);
        Assert.True(spot != null, "a ring off a plain coast");
        Assert.True(spot.ToLandNm >= SealInsertions.LeastOffLandNm && spot.ToLandNm <= SealInsertions.MostOffLandNm, $"4-6 nm off land ({spot.ToLandNm:0.0})");
        Assert.True(spot.ToBaseNm <= SealInsertions.MostFromBaseNm, $"within the base's defences ({spot.ToBaseNm:0.0})");
        Assert.True(spot.Ring.Lat < Coast.Lat && spot.Beach.Lat >= Coast.Lat - 0.01, $"the sea side, the beach on the land's edge ({spot.Ring.Lat:0.000}, {spot.Beach.Lat:0.000})");
    }

    public static void NoRingWhereTheCoastHasNone()
    {
        Assert.True(SealInsertions.RingNear(Seabed.Made(Coast, (lat, lon) => 50, _ => 0), Coast) == null, "inland");
        Assert.True(SealInsertions.RingNear(SeaSouthOf(10), Coast) == null, "too shallow for the boat");
    }

    public static void TheWayOutLiesToSeaward()
    {
        Seabed bed = SeaSouthOf(60);
        SealInsertions.Spot spot = SealInsertions.RingNear(bed, Coast);
        GeoPoint way = SealInsertions.SeawardOf(bed, spot.Ring, spot.Beach);
        Assert.True(way.Lat < spot.Ring.Lat - 0.1, $"south of the ring ({way.Lat:0.000})");
        Assert.True(System.Math.Abs(GeoPoint.DistanceNm(spot.Ring, way) - SealInsertions.WayOutSeawardNm) < 0.1, "8 nm off");
    }

    public static void TheTeamGoesAfterFiveMinutesInTheRing()
    {
        var hold = new SealHold();
        Assert.True(!hold.Look(0, false, false).TeamGoes && !hold.OnStation, "not yet there");
        (bool goes, List<string> lines) = hold.Look(100, true, false);
        Assert.True(!goes && hold.OnStation && hold.HeldSeconds == 100 && lines.Single().Contains("4 minutes to go"), string.Join("/", lines));
        Assert.True(hold.Look(110, true, false).Lines.Count == 0, "told once a minute");
        Assert.True(!hold.Look(299, true, false).TeamGoes, "not a second early");
        Assert.True(hold.Look(400, true, false).TeamGoes && hold.Away, "away at 5 minutes, however coarse the look under compression");
        Assert.True(!hold.Look(500, true, false).TeamGoes, "once");
    }

    public static void LeavingTheRingStopsTheClockAndComingBackRunsItOn()
    {
        var hold = new SealHold();
        hold.Look(0, true, false);
        hold.Look(120, true, false);
        List<string> left = hold.Look(130, false, false).Lines;
        Assert.True(left.Single().Contains("stopped with 3:00 to go"), string.Join("/", left));
        hold.Look(1000, false, false);
        Assert.True(hold.HeldSeconds == 120, $"the time outside not counted ({hold.HeldSeconds})");
        List<string> back = hold.Look(1010, true, false).Lines;
        Assert.True(back.Single().Contains("runs on"), string.Join("/", back));
    }

    public static void BeingFoundBeforeTheTeamGoesEndsTheClock()
    {
        var hold = new SealHold();
        hold.Look(0, true, false);
        hold.Look(100, true, true);
        Assert.True(hold.Blown && !hold.Look(1000, true, true).TeamGoes && !hold.Away, "blown: the team never goes");
    }

    // ((1.0.1 seal) The raft ashore at the beach's mark; stalled on the coast short of it (the mark is the land pixel nearest
    // the ring, inland) after 3 minutes without getting nearer; never while it makes way, nor stalled out at sea; whatever holds it, after 90 minutes.
    public static void TheRaftCountsAshoreAtTheBeachOrStalledOnTheCoast()
    {
        Assert.True(new RaftWatch().Ashore(0, 0.4), "within half a mile of the mark");
        var coast = new RaftWatch();
        for (int i = 0; i <= 40; i++)
            Assert.True(!coast.Ashore(i * 60, 5 - i * 0.1), $"making way: not yet ({5 - i * 0.1:0.0} nm, {i} min)");
        Assert.True(!coast.Ashore(2520, 0.9) && !coast.Ashore(2699, 0.88) && coast.Ashore(2700, 0.88),
                    "stalled 0.9 nm off the mark: ashore after 3 min without 0.05 nm gained");
        var sea = new RaftWatch();
        sea.Ashore(0, 4);
        Assert.True(!sea.Ashore(600, 4) && !sea.Ashore(RaftWatch.MostMinutes * 60 - 1, 4), "stalled 4 nm out: not ashore before the cap");
        Assert.True(sea.Ashore(RaftWatch.MostMinutes * 60, 4), "after 90 min on its way, stalled, whatever holds it");
        // (Still closing at the cap (slowly, in heavy seas, 2 nm out): not called ashore at sea until it stalls.)
        var slow = new RaftWatch();
        for (int i = 0; i <= 90; i++)
            Assert.True(!slow.Ashore(i * 60, 6 - i * 0.04), $"closing at 2.4 kn: not yet ({6 - i * 0.04:0.0} nm, {i} min)");
        Assert.True(!slow.Ashore(91 * 60, 2.36) && !slow.Ashore(93 * 60 - 1, 2.36) && slow.Ashore(93 * 60, 2.36), "stalled 2.4 nm out after the cap: ashore 3 min on");
    }

    public static void TheEnemysCoastGivesItsPatrolAndHelicopter()
    {
        Assert.True(SealInsertions.PatrolCraft("Soviet", 1985)[0] == "wp_pt_stenka" && SealInsertions.HelicopterOf("Soviet", 1985)?.Unit == "wp_ka-27", "Soviet 1985");
        Assert.True(SealInsertions.HelicopterOf("Soviet", 1972)?.Unit == "wp_ka-25", "the Ka-27 not yet in 1972");
        Assert.True(SealInsertions.PatrolCraft("China", 1985)[0].StartsWith("plan_") && SealInsertions.HelicopterOf("Japan", 1985)?.Unit == "jmsdf_hss-2", "others");
        Assert.True(SealInsertions.PatrolCraft("Malaysia", 1985)[0] == "usn_pb_pgm-39", "the rest the American gunboat");
        Assert.True(SealInsertions.TeamOf("Soviet").Team == "Spetsnaz team" && SealInsertions.TeamOf("US").Team == "SEAL team" && SealInsertions.TeamOf("UK").Loadout == "Commandos_UK", "teams by flag");
    }

    private static (BattlePlan Plan, Insertion Job) Planned()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        sim.Orders.Sortie(group);
        var job = new Insertion { TaskForceId = group.Id, Ring = new GeoPoint(27.5, 125.0), Beach = new GeoPoint(27.6, 125.0), WayOut = new GeoPoint(27.4, 125.0), Team = "SEAL team", RaftVariant = "Variant1", RaftLoadout = "Commandos" };
        var engagement = new Engagement { Id = 5001, Point = job.Ring, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Insertion = job };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        // (A boat's part played here by the group's first ship; Fill keeps submarines only and this campaign's group has none.)
        job.Boats.Add(plan.Units.First(u => u.TaskForce == group).Tag);
        job.Patrols.Add(new InsertionCraft { UnitIni = "wp_pt_stenka", Start = new GeoPoint(27.45, 124.9), End = new GeoPoint(27.45, 125.1) });
        job.Helicopter = new InsertionCraft { UnitIni = "wp_ka-27", Loadout = "ASW", Start = new GeoPoint(27.7, 125.0), End = job.Ring };
        return (plan, job);
    }

    private static string[] Written(BattlePlan plan)
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "seal");
        try
        {
            return File.ReadAllLines(MissionWriter.Write(plan, "SEAL", folder, new MissionWriterTests.Stores()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // The lines of a section, up to the next.
    private static List<string> Section(string[] lines, string name) => lines.SkipWhile(l => l != $"[{name}]").Skip(1).TakeWhile(l => !l.StartsWith("[")).ToList();

    private static List<string> TriggerNamed(string[] lines, string name)
    {
        int at = System.Array.IndexOf(lines, $"Name={name}");
        Assert.True(at > 0, $"a trigger {name}");
        return lines.Skip(at).TakeWhile(l => !l.StartsWith("[")).ToList();
    }

    public static void ItsMissionFileIsWhatTheProbePlayed()
    {
        var (plan, job) = Planned();
        string[] lines = Written(plan);
        foreach (string line in lines.Where(l => l.Contains("=")))
            Assert.True(DynamicCampaignMod.Core.Data.IniText.AsGameReads(line) == line, $"read whole: {line}");
        int triggers = int.Parse(lines.First(l => l.StartsWith("NumberOfTriggers=")).Split('=')[1]);
        Assert.True(lines.Count(l => l.StartsWith("[Trigger")) == triggers, $"the triggers counted ({triggers})");
        Assert.True(lines.Count(l => l == "[Taskforce1_Objectives]") == 1 && lines.Contains("Insert=20,-20,,Main") && lines.Contains("Exfil=10,-10,"), "its objectives, one section");

        List<string> ring = TriggerNamed(lines, "SEAL ring");
        Assert.True(ring.Contains("Condition_Condition1_AreaRadiusNM=1") && ring.Contains("Condition_Condition1_AreaDisplaySide=Both") && ring.Contains("Action_Taskforce1_Message=SealOnStation"), string.Join("/", ring));
        Assert.True(ring.Contains("Condition_Condition1_MinimumUnits=1") && TriggerNamed(lines, "SEAL way out").Contains("Condition_Condition1_MinimumUnits=1"), "any one boat of a group is enough");

        List<string> away = TriggerNamed(lines, MissionWriter.SealTeamAway);
        Assert.True(away.Contains("Disabled=True") && !away.Any(l => l.StartsWith("Condition")), "no condition: the mod lets it go");
        Assert.True(away.Any(l => l.StartsWith("Action_Units=Taskforce1Vessel")) && away.Contains("Action_SetEnabledStatus=True") && away.Contains("Action_TeleportToPosition=True"), "the raft goes with the team");
        // ((1.0.1) At Ahead Half, not Ahead Full: it capsized under time compression.)
        Assert.True(away.Contains("Action_UnitTelegraph=2"), "the raft at Ahead Half");

        List<string> blown = TriggerNamed(lines, MissionWriter.SealCompromised);
        Assert.True(blown.Contains("Condition_Condition1_Type=UnitDetected") && blown.Contains("Condition_Condition1_Taskforce=Taskforce2") && !blown.Contains("Disabled=True"), "the game's own detection");

        Assert.True(TriggerNamed(lines, "SEAL way out").Contains("Action_Victory=Taskforce1") && TriggerNamed(lines, "SEAL way out, blown").Contains("Action_Victory=Taskforce2"), "a victory only with the team away");
        Assert.True(TriggerNamed(lines, "SEAL way out").Contains("Disabled=True"), "the way out opens later");
        // ((1.0.3, B4) Its ring shown while the raft goes in: a marker as the game's own (Generic, an area and the way out's label, no action),
        // let go with the team.)
        List<string> shown = TriggerNamed(lines, MissionWriter.SealWayOutShown), wayOut = TriggerNamed(lines, "SEAL way out");
        Assert.True(shown.Contains("Disabled=True") && shown.Contains("Condition_Condition1_Type=Generic") && !shown.Any(l => l.StartsWith("Action_"))
                    && shown.Contains("Condition_Condition1_AreaLabel=SealWayOutLabel") && shown.Contains("Condition_Condition1_AreaDisplaySide=Both")
                    && shown.First(l => l.StartsWith("Condition_Condition1_PositionNM=")) == wayOut.First(l => l.StartsWith("Condition_Condition1_PositionNM="))
                    && shown.First(l => l.StartsWith("Condition_Condition1_AreaRadiusNM=")) == wayOut.First(l => l.StartsWith("Condition_Condition1_AreaRadiusNM=")), string.Join("/", shown));
        string shownSection = lines[System.Array.IndexOf(lines, $"Name={MissionWriter.SealWayOutShown}") - 1].Trim('[', ']');
        Assert.True(away.Any(l => l.StartsWith("Action_EnableTriggers=") && l.Split('=')[1].Split(',').Contains(shownSection)), $"enabled with the team: {shownSection}");
        Assert.True(TriggerNamed(lines, "SEAL helicopter").Contains("Action_Units=Taskforce2Helicopter1"), "the helicopter comes once detected");
        Assert.True(TriggerNamed(lines, "SEAL boat lost").Contains("Action_ObjectivesFailed=Insert,Exfil")
                    && TriggerNamed(lines, "SEAL boat lost, team away").Contains("Action_ObjectivesFailed=Exfil") && TriggerNamed(lines, "SEAL boat lost, team away").Contains("Disabled=True"),
                    "the team's objective stays done once it has gone");

        Assert.True(Section(lines, "Taskforce2Helicopter1").Contains("Disabled=True") && lines.Contains("NumberOfTaskforce2Helicopters=1"), "the helicopter held back");
        string raft = Section(lines, TriggerNamed(lines, MissionWriter.SealTeamAway).First(l => l.StartsWith("Action_Units=")).Split('=')[1]).First(l => l.StartsWith("Type="));
        Assert.True(raft == "Type=all_assault_raft", raft);
        Assert.True(lines.Any(l => l == "Type=wp_pt_stenka") && lines.Any(l => l.StartsWith("Waypoints=") && l.EndsWith("|Loop")), "the patrol loops its line");
        int vessels = int.Parse(lines.First(l => l.StartsWith("NumberOfTaskforce1Vessels=")).Split('=')[1]);
        Assert.True(vessels == plan.Units.Count(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship) + 1, $"the raft counted ({vessels})");
    }

    public static void ABattleWithoutOneWritesNoneOfIt()
    {
        var (plan, _) = Planned();
        plan.Engagement.Insertion = null;
        string[] lines = Written(plan);
        Assert.True(!lines.Any(l => l.Contains("SEAL") && !l.StartsWith("Name=SEAL") || l.Contains("all_assault_raft")), "nothing of it");
    }

    public static void NoEnemyLeftAndTheLeaveRulesAreOff()
    {
        var (plan, _) = Planned();
        var read = new BattleExit.Readback { Hours = 0.1, Alive = plan.Units.ToDictionary(u => u.Tag, u => u.Position) };
        Assert.True(!BattleExit.EnemyGone(plan, read), "no \"no enemy left\" prompt");
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, read);
        Assert.True(verdict.Free, "left freely");
        string asked = ExitQuestion.Text(plan, verdict, null, null, canGoBack: true);
        Assert.True(asked.Contains("order stays open") && !asked.Contains("No enemy"), asked);
    }
}
