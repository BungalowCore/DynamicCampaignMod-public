using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework SAR: SAR rewards in battle) A played battle's search and rescue credited after it (Sim/Rescues): the
// game's own totals, procurement points one per five (uncapped), promotion points one per five of his command's (two at most, counted afresh),
// the citation from forty, each side's war will by the crew rule (one unit's crew, however many rafts), prisoners and one capped intel roll a
// battle, one commander roll a flagship, a withdrawal under fire leaving the area to the enemy, the report's line, and older saves loading with
// none of it.
internal static class RescueTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static readonly GeoPoint OpenSea = new GeoPoint(30.0, 132.0);

    // AwardsTests' Career world (DESRON 15 the player's post), under the new rules (war will), both meters mid-scale.
    private static CampaignSim World(bool career = true, bool newRules = true)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
        });
        sim.State.NewRules = newRules;
        if (newRules)
        {
            // (A gain at the top of the scale would be clamped away.)
            sim.State.WarWill.Starts["blue"] = sim.State.WarWill.Starts["red"] = WarWill.Max;
            sim.State.WarWill.Will["blue"] = sim.State.WarWill.Will["red"] = 100;
        }
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t.Name != "East Sea Fleet Destroyer Flotilla");
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Player = PlayerCommander.Make(sim.State.Definition, career ? CampaignMode.Career : CampaignMode.TheatreCommander, "US", "James Harlan", "surface");
        if (career)
        {
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOf(Group(sim, "DESRON 15").Id), tell: false);
            Assert.True(refused == null, refused);
        }
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static TaskForce Enemy(CampaignSim sim) => Group(sim, "East Sea Fleet Destroyer Flotilla");

    private static int _engagement = 9100;

    // The battle's plan: `ours` (and `also`) against the East Sea Fleet flotilla in open sea.
    private static BattlePlan Plan(CampaignSim sim, TaskForce ours, TaskForce also = null)
    {
        TaskForce enemy = Enemy(sim);
        foreach (TaskForce group in new[] { ours, enemy, also }.Where(g => g != null))
            if (!group.AtSea)
                sim.Orders.Sortie(group);
        ours.Position = OpenSea;
        ours.Route.Clear();
        enemy.Position = GeoPoint.Offset(OpenSea, 90, 40);
        var engagement = new Engagement { Id = ++_engagement, Point = OpenSea, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        engagement.Contacts.Add(ours);
        engagement.Contacts.Add(enemy);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        if (also != null)
        {
            also.Position = GeoPoint.Offset(OpenSea, 270, 5);
            also.Route.Clear();
            engagement.Contacts.Add(also);
            deployment.TaskForces.Add(also);
        }
        return sim.Battles.Plan(engagement, deployment);
    }

    private static string Tag(BattlePlan plan, TaskForce group, int index = 0) => plan.Units.First(u => u.TaskForce == group && u.ShipIndex == index).Tag;

    // A pick-up: `people` from raft `raft` of crew `crew` (none: its own), whose (`raftOurs`) and by whom (`rescuerOurs`, `rescuer`'s tag).
    private static RaftPickup Pick(int raft, int people, bool raftOurs, bool rescuerOurs, string rescuer, bool aircrew = false, string origin = null, bool underFire = false,
                                   int crew = 0) =>
        new RaftPickup
        {
            RaftId = raft, CrewId = crew != 0 ? crew : raft, RaftIni = aircrew ? Rescues.AircrewRaft : "all_life_raft", People = people, RaftOurs = raftOurs,
            RescuerOurs = rescuerOurs, RescuerTag = rescuer, OriginTag = origin, Aircrew = aircrew, UnderFire = underFire,
        };

    private static RaftAdrift Adrift(int raft, int people, bool ours, int crew = 0) => new RaftAdrift { RaftId = raft, CrewId = crew != 0 ? crew : raft, People = people, Ours = ours };

    private static void Apply(CampaignSim sim, BattlePlan plan, IEnumerable<string> destroyed = null) =>
        sim.Battles.Apply(plan, new HashSet<string>(destroyed ?? Enumerable.Empty<string>()), 2);

    // A report with the player's outcome (`victory` true: ours, false: the enemy's, null: a draw) and maybe a leave under fire.
    private static BattleReport Report(bool? victory, string settled = null)
    {
        var report = new BattleReport { PlayerSideId = "blue", Settled = settled };
        report.Sides["blue"] = new SideResult { SideId = "blue", Victory = victory == true };
        report.Sides["red"] = new SideResult { SideId = "red", Victory = victory == false };
        return report;
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

    // --- Points ---------------------------------------------------------------------------------------------------------------

    // Promotion points: one per five his command picked up, counted afresh each battle, two at most; procurement points: one per
    // five the side picked up (the game's total), uncapped, into the side's points (the shipyard's pool).
    public static void PointsPerFiveFreshEachBattle()
    {
        CampaignSim sim = World();
        ServiceRecord record = sim.State.Service;
        int before = record.Points;
        Assert.True(Rescues.Credit(sim.State, 4, "off Okinawa") == 0, "four: no point (nothing carried)");
        Assert.True(Rescues.Credit(sim.State, 9, "off Okinawa") == 1, "nine: one (the four before not added)");
        Assert.True(Rescues.Credit(sim.State, 37, "off Okinawa") == Rescues.PromotionCap, "37: capped at two");
        Assert.True(Rescues.Credit(sim.State, 0, "off Okinawa") == 0 && record.Events.Count(e => e.Kind == Rescues.RecordKind) == 3, "none: no line");
        Assert.True(record.Rescued == 50 && record.Points == before + 3, $"his record: 50 rescued, 3 points ({record.Rescued}, {record.Points - before})");
        Assert.True(Awards.Log(record).Any(e => e.Kind == Rescues.RecordKind && e.Points == 2 && e.Text.Contains("37 survivors")), "the service log's line with its points");
        Assert.True(Rescues.ProcurementPoints(4) == 0 && Rescues.ProcurementPoints(37) == 7 && Rescues.ProcurementPoints(500) == 100, "procurement: one per five, uncapped");

        // In a battle: the game's total (blue 37) is paid, not the pick-ups' sum (5); the AI side's (red 12) brings it nothing; the
        // report says so.
        TaskForce desron = Group(sim, "DESRON 15");
        BattlePlan plan = Plan(sim, desron);
        plan.Rescues.Add(Pick(1, 5, true, true, Tag(plan, desron)));
        plan.GameRescuedOurs = 37;
        plan.GameRescuedTheirs = 12;
        int blue = sim.State.PointsOf("blue"), red = sim.State.PointsOf("red");
        Apply(sim, plan);
        int blueGain = sim.State.PointsOf("blue") - blue - (sim.State.Reports.Last().Player?.Points ?? 0);
        int redGain = sim.State.PointsOf("red") - red - (sim.State.Reports.Last().Enemy?.Points ?? 0);
        Assert.True(blueGain == 7 && redGain == 0, $"procurement: blue +7, the AI side none ({blueGain}, {redGain})");
        BattleReport report = sim.State.Reports.Last(r => r.EngagementId == plan.Engagement.Id);
        Assert.True(report.Rescue.StartsWith("37 survivors picked up (+7 points to spend)"), report.Rescue);
        Assert.True(record.Events.Last(e => e.Kind == Rescues.RecordKind).Points == 2, "his promotion: every unit of ours his, the game's 37: capped at two");
    }

    // (A citation only for 40 or more rescued; none for under fire alone) The Achievement Medal from forty picked up by his
    // command; under fire only named in its words; never over a higher deed of the same battle.
    public static void TheCitationTakesForty()
    {
        string Id(Awards.Facts f, int scale = 1) => Awards.Judge(f, scale)?.AwardId;
        Assert.True(Id(new Awards.Facts { Rescued = 39 }) == null, "39: none");
        Assert.True(Id(new Awards.Facts { Rescued = 40 }) == AwardBook.Ids.Achievement, "40: the Achievement Medal");
        Assert.True(Id(new Awards.Facts { Rescued = 40 }, Awards.Scale(CommandLevel.Fleet)) == AwardBook.Ids.Achievement, "not scaled by the command");
        Assert.True(Id(new Awards.Facts { Rescued = 3, RescuedUnderFire = true }) == null, "under fire alone: none");
        Assert.True(Awards.Judge(new Awards.Facts { Rescued = 40, RescuedUnderFire = true }, 1).What.Contains("under fire")
                    && !Awards.Judge(new Awards.Facts { Rescued = 40 }, 1).What.Contains("under fire"), "under fire in its words when it applies");
        Assert.True(Id(new Awards.Facts { Rescued = 60, WarshipsSunk = 1 }) == AwardBook.Ids.BronzeStar, "a higher deed: that one only");

        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        BattlePlan plan = Plan(sim, desron);
        plan.Rescues.Add(Pick(1, 40, raftOurs: false, rescuerOurs: true, rescuer: Tag(plan, desron)));
        plan.GameRescuedOurs = 40;
        Apply(sim, plan);
        List<Award> awards = sim.State.Service.Awards.Where(a => a.Kind == AwardBook.Personal && a.AwardId != AwardBook.Ids.CombatAction).ToList();
        Assert.True(awards.Count == 1 && awards[0].AwardId == AwardBook.Ids.Achievement && awards[0].Deed.Contains("40 survivors rescued"),
            $"the citation ({string.Join(", ", awards.Select(a => a.AwardId + ": " + a.Deed))})");
    }

    // --- War will and the crew rule -------------------------------------------------------------------------------------------

    // (A crew = one unit's crew) An F-14's two rafts one crew; a destroyer's rafts one crew, its people summed; a crew partly lifted
    // and partly left adrift saved, not left behind; +0.2 a crew saved, +0.3 an enemy crew captured, -0.2 a crew left where the enemy holds it.
    public static void WarWillCountsCrewsByTheirUnit()
    {
        var plan = new BattlePlan();
        plan.Rescues.Add(Pick(1, 1, true, true, "a", aircrew: true, crew: 100));
        plan.Rescues.Add(Pick(2, 1, true, true, "a", aircrew: true, crew: 100));
        plan.Rescues.Add(Pick(3, 10, true, true, "a", crew: 200));
        plan.Rescues.Add(Pick(4, 8, false, true, "a", crew: 300));
        plan.Rescues.Add(Pick(5, 4, false, true, "a", crew: 300));
        plan.Rescues.Add(Pick(6, 6, true, false, "e", crew: 400));
        plan.Adrift.Add(Adrift(7, 5, true, crew: 200));
        plan.Adrift.Add(Adrift(8, 3, true, crew: 500));
        plan.Adrift.Add(Adrift(9, 2, true, crew: 500));
        plan.Adrift.Add(Adrift(10, 3, false, crew: 600));
        Rescues.Tally ours = Rescues.Count(plan, true), theirs = Rescues.Count(plan, false);
        Assert.True(ours.AircrewPeople == 2 && ours.AircrewCrews == 1, "the F-14's two rafts: one crew");
        Assert.True(ours.ShipPeople == 10 && ours.ShipCrews == 1, "a ship's crew");
        Assert.True(ours.CapturedPeople == 12 && ours.CapturedCrews == 1 && ours.Captured[0].People == 12, "one enemy crew, its people summed over two rafts");
        Assert.True(ours.LeftCrews == 1 && ours.LeftPeople == 10, $"crew 200 partly saved: not left behind; crew 500 one crew ({ours.LeftCrews}, {ours.LeftPeople})");
        Assert.True(theirs.CapturedCrews == 1 && theirs.LeftCrews == 1, "theirs");
        Assert.True(Near(Rescues.WillOf(ours, enemyHolds: true), 0.2 * 2 + 0.3 - 0.2), $"ours, the enemy holding the area: +0.5 ({Rescues.WillOf(ours, true)})");
        Assert.True(Near(Rescues.WillOf(ours, enemyHolds: false), 0.7), "ours, not: +0.7");
        Assert.True(Near(Rescues.WillOf(theirs, enemyHolds: true), 0.3 - 0.2), "theirs: +0.1");
        Assert.True(Rescues.EnemyHolds(Report(false), true) && !Rescues.EnemyHolds(Report(true), true) && !Rescues.EnemyHolds(Report(null), true), "lost: held; won, drawn: not");
        Assert.True(Rescues.EnemyHolds(Report(null), true, leftUnderFire: true) && !Rescues.EnemyHolds(Report(true), true, leftUnderFire: true), "left under fire without a victory");
        Assert.True(Rescues.EnemyHolds(Report(true), false) && !Rescues.EnemyHolds(Report(null), false), "the enemy's side: it lost");
        Assert.True(Rescues.Line(ours, theirs, true) == "24 survivors picked up: own aircrew rescued 2 · ship survivors 10 · enemy captured 12 · left behind 10 · 6 of ours taken prisoner",
            Rescues.Line(ours, theirs, true));
        Assert.True(Rescues.Line(new Rescues.Tally(), new Rescues.Tally(), true) == null, "nothing: no line");

        // In a battle, both sides' meters moved (a change of kind Rescue each).
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15"), enemy = Enemy(sim);
        BattlePlan battle = Plan(sim, desron);
        battle.Rescues.Add(Pick(11, 2, true, true, Tag(battle, desron), aircrew: true));
        battle.Rescues.Add(Pick(12, 9, false, true, Tag(battle, desron)));
        battle.Rescues.Add(Pick(13, 7, true, false, Tag(battle, enemy)));
        Apply(sim, battle);
        List<WarWillChange> changes = sim.State.WarWill.Changes.Where(c => c.Kind == WarWillCause.Rescue).ToList();
        Assert.True(changes.Count == 2 && Near(changes.First(c => c.SideId == "blue").Amount, 0.5) && Near(changes.First(c => c.SideId == "red").Amount, 0.3),
            $"blue +0.5, red +0.3 ({string.Join(", ", changes.Select(c => $"{c.SideId} {c.Amount}: {c.Cause}"))})");
    }

    // (Withdrawal under fire never counts as "enemy holds the area") Left through BattleExit.Leave with the enemy still at
    // us: the plan says so before the result is applied, and our crews adrift are left behind unless it was a victory.
    public static void AWithdrawalUnderFireLeavesTheAreaToTheEnemy()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        BattlePlan plan = Plan(sim, desron);
        GeoPoint ours = plan.Units.First(u => u.SideId == "blue").Position;
        // ((1.0.1 package 5, item 18: "2. Only what's close fights on") The enemy 30 nm off, not 80: beyond 40 nm the leave is free now.)
        var alive = plan.Units.ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(ours, 90, 30));
        BattleExit.Result result = BattleExit.Leave(sim, plan, new BattleExit.Readback
        {
            Hours = 0.1, Alive = alive, Destroyed = new HashSet<string>(),
            Adrift = new List<RaftAdrift> { Adrift(1, 4, true, crew: 77) }, GameRescuedOurs = 0, GameRescuedTheirs = 0,
        });
        Assert.True(result.Settled != null && plan.LeftUnderFire, $"left under fire ({result.Settled})");
        BattleReport report = sim.State.Reports.Last(r => r.EngagementId == plan.Engagement.Id);
        WarWillChange change = sim.State.WarWill.Changes.LastOrDefault(c => c.SideId == "blue" && c.Kind == WarWillCause.Rescue);
        if (report.Outcome == "Victory")
            Assert.True(change == null, "a victory: nobody left behind");
        else
            Assert.True(change != null && Near(change.Amount, -Rescues.LeftCrewWill) && change.Cause.Contains("left behind")
                        && report.Rescue.IndexOf("left behind 4", StringComparison.OrdinalIgnoreCase) >= 0 && Rescues.EnemyHolds(report, true, plan.LeftUnderFire),
                $"our crew left behind ({change?.Cause}; {report.Rescue}; {report.Outcome})");
    }

    // --- Prisoners and commanders ---------------------------------------------------------------------------------------------

    // (One roll per side per battle, chance = 2 % x captured enemy crews, capped at 25 %, at most one pending-intel record) A
    // prisoner a crew, both sides; one record at most a battle; the same game rolls the same.
    public static void PrisonersRollOneCappedIntelChanceABattle()
    {
        Assert.True(Near(Rescues.IntelChanceOf(1), 0.02) && Near(Rescues.IntelChanceOf(5), 0.10) && Near(Rescues.IntelChanceOf(12), 0.24)
                    && Near(Rescues.IntelChanceOf(13), 0.25) && Near(Rescues.IntelChanceOf(40), 0.25), "2 % a crew, 25 % at most");
        int engagement = _engagement;
        List<int> Intel(out CampaignSim sim)
        {
            // (The same battle in the same game: the same engagement.)
            _engagement = engagement;
            sim = World();
            TaskForce desron = Group(sim, "DESRON 15");
            BattlePlan plan = Plan(sim, desron);
            for (int crew = 1; crew <= 30; crew++)
                plan.Rescues.Add(Pick(100 + crew, 3, raftOurs: false, rescuerOurs: true, rescuer: Tag(plan, desron)));
            plan.Rescues.Add(Pick(500, 2, raftOurs: true, rescuerOurs: false, rescuer: Tag(plan, Enemy(sim)), aircrew: true));
            Apply(sim, plan);
            return sim.State.Sar.Prisoners.Where(p => p.Intel).Select(p => p.Id).ToList();
        }
        List<int> first = Intel(out CampaignSim one), second = Intel(out CampaignSim _);
        SarState sar = one.State.Sar;
        Assert.True(sar.Prisoners.Count(p => p.CaptorSideId == "blue") == 30 && sar.Prisoners.Count(p => p.CaptorSideId == "red") == 1, "a prisoner a crew, both sides");
        Assert.True(sar.Prisoners.All(p => p.IntelRolled) && sar.Prisoners.First(p => p.CaptorSideId == "red").Aircrew, "rolled; red holds an aircrew");
        Assert.True(sar.PendingIntel.Count(i => i.SideId == "blue") <= 1 && sar.PendingIntel.Count(i => i.SideId == "red") <= 1, "one record at most a side");
        bool rolled = Rescues.Roll(one.State, $"intel/{engagement + 1}/blue") < Rescues.IntelCap;
        Assert.True(rolled == (sar.PendingIntel.Count(i => i.SideId == "blue") == 1), "blue's one roll at 25 % (30 crews, capped)");
        Assert.True(sar.PendingIntel.All(i => i.AboutSideId != i.SideId && !i.Used), "about the enemy");
        Assert.True(first.SequenceEqual(second), "the same seed, the same rolls");
        int hits = Enumerable.Range(0, 2000).Count(i => Rescues.Roll(one.State, $"intel/test/{i}") < Rescues.IntelCap);
        Assert.True(hits > 2000 * 0.21 && hits < 2000 * 0.29, $"about 25 % ({hits / 20.0:0.#} %)");
    }

    // (One 30 % roll per flagship whose survivors were picked up) An enemy group's commander taken with its flagship's survivors
    // (however many rafts): recorded with his group's id, his paper queued (its war-will line only under the war-will rules), +1 war will. The
    // player's own named commander, lost with his flagship, taken by the enemy: his career's post ends captured, the player told.
    public static void ACommanderIsCapturedOnOneRollAFlagship()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15"), escorts = Group(sim, "Escort Flotilla 3"), enemy = Enemy(sim);
        BattlePlan plan = Plan(sim, desron, also: escorts);
        string flagship = Rescues.FlagshipOf(sim.Catalog, plan, enemy).Tag;
        string other = plan.Units.First(u => u.TaskForce == enemy && u.Tag != flagship && u.Kind == BattleUnitKind.Ship).Tag;
        CommandNode node = sim.State.Command.NodeOf(escorts.Id);
        CommanderPerson person = Commanders.PersonOf(sim.State, node);
        Assert.True(person != null, "(Escort Flotilla 3 has a named commander)");
        string ourFlagship = plan.Units.First(u => u.TaskForce == escorts && u.Hull?.Id == node.FlagshipHullId).Tag;
        // (An engagement whose rolls take both commanders, and would take one from the other ship too: the rule, not the dice, keeps it out.)
        bool Takes(int id, string side, string tag) => Rescues.Roll(sim.State, $"commander/{id}/{side}/{tag}") < Rescues.CommanderChance;
        plan.Engagement.Id = Enumerable.Range(20000, 5000).First(id => Takes(id, "blue", flagship) && Takes(id, "red", ourFlagship) && Takes(id, "blue", other));
        // The flagship's crew in three rafts: one roll.
        plan.Rescues.Add(Pick(1, 4, false, true, Tag(plan, desron), origin: flagship, crew: 900));
        plan.Rescues.Add(Pick(2, 4, false, true, Tag(plan, desron), origin: flagship, crew: 900));
        plan.Rescues.Add(Pick(3, 4, false, true, Tag(plan, desron), origin: flagship, crew: 900));
        plan.Rescues.Add(Pick(4, 5, false, true, Tag(plan, desron), origin: other, crew: 901));
        plan.Rescues.Add(Pick(5, 6, true, false, Tag(plan, enemy), origin: ourFlagship, crew: 902));
        // ((Rework O5) The flotilla is a big group: its named commander, recorded by person, Captured.)
        CommanderPerson named = EnemyCommanders.OfGroup(sim.State, enemy.Id);
        Assert.True(named != null, "(the flotilla has a named commander)");
        Apply(sim, plan, new[] { flagship, other, ourFlagship });
        SarState sar = sim.State.Sar;
        List<CapturedCommander> theirs = sar.Commanders.Where(c => c.CaptorSideId == "blue").ToList();
        Assert.True(theirs.Count == 1 && theirs[0].Title == $"{Commanders.Title(sim.State, named)} (the commander of {enemy.Name})" && theirs[0].TaskForceId == enemy.Id
                    && theirs[0].PersonId == named.Id && named.Status == CommanderStatus.Captured,
            $"one: the enemy group's named commander, by his name, post and group ({theirs.Count}: {theirs.FirstOrDefault()?.Title})");
        Assert.True(sar.Prisoners.Count(p => p.CaptorSideId == "blue") == 2 && sar.Prisoners.Any(p => p.People == 12), "the flagship's crew one prisoner record of 12");
        Assert.True(sim.State.WarWill.Changes.Any(c => c.SideId == "blue" && c.Kind == WarWillCause.Rescue && Near(c.Amount, Rescues.CommanderWill)), "+1 war will");
        OrderOutcome paper = sim.State.Outcomes.FirstOrDefault(o => o.Captured != null);
        Assert.True(paper != null && OutcomePaper.Heading(paper) == "COMMANDER CAPTURED" && sim.Admiralty.NextOutcome != null, "his paper queued");
        Briefing laid = OutcomePaper.Of(sim.State, paper);
        Assert.True(laid.Subject.StartsWith("PRISONER OF WAR") && laid.Sections.Any(s => s.Title == "ADMINISTRATION"), laid.Text());
        string stop = LastStops.RecordOutcome(sim.State)?.Text;
        Assert.True(stop == $"{paper.Title}." && !stop.Contains("carried out"), $"the clock stop's words ({stop})");
        Assert.True(sim.State.Reports.Last(r => r.EngagementId == plan.Engagement.Id).Rescue.Contains("captured"), "the report says so");
        CapturedCommander ours = sar.Commanders.FirstOrDefault(c => c.CaptorSideId == "red");
        Assert.True(ours != null && ours.PersonId == person.Id && ours.TaskForceId == escorts.Id && person.Status == CommanderStatus.Lost, "our named commander, a prisoner");
        Assert.True(person.Career.Last().Ended.StartsWith("captured"), person.Career.Last().Ended);
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("prisoner of war")), "the player told");

        // Under the classic rules the paper says nothing of war will.
        sim.State.NewRules = false;
        Assert.True(OutcomePaper.Of(sim.State, paper).Sections.All(s => s.Title != "ADMINISTRATION"), "no war-will line without war will");
    }

    // --- Career --------------------------------------------------------------------------------------------------------------

    // (Career mode: only the player's own command's rescues give the player award points; war will counts the whole side) A
    // pick-up by another commander's group in his battle: no promotion point, no citation; the side's war will all the same. His group's: counted.
    public static void CareerCreditsOnlyHisCommandsRescues()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15"), escorts = Group(sim, "Escort Flotilla 3");
        BattlePlan plan = Plan(sim, desron, also: escorts);
        plan.Rescues.Add(Pick(1, 50, true, true, Tag(plan, escorts)));
        plan.Rescues.Add(Pick(2, 1, true, true, Tag(plan, escorts), underFire: true));
        plan.Rescues.Add(Pick(3, 1, true, true, null));
        var (rescued, underFire) = Rescues.ByHim(plan, "blue", new HashSet<string>(plan.Units.Where(u => u.TaskForce == desron).Select(u => u.Tag)));
        Assert.True(rescued == 0 && !underFire, "another commander's, and a rescuer of no tag: not his");
        Apply(sim, plan);
        ServiceRecord record = sim.State.Service;
        Assert.True(record.Rescued == 0 && record.Events.All(e => e.Kind != Rescues.RecordKind), "no point");
        Assert.True(record.Awards.All(a => a.AwardId != AwardBook.Ids.Achievement), "no citation");
        Assert.True(sim.State.WarWill.Changes.Any(c => c.SideId == "blue" && c.Kind == WarWillCause.Rescue), "the side's war will all the same");

        BattlePlan his = Plan(sim, desron);
        his.Rescues.Add(Pick(4, 5, false, true, Tag(his, desron)));
        his.Rescues.Add(Pick(5, 3, true, true, null));
        var (all, _) = Rescues.ByHim(his, "blue", new HashSet<string>(his.Units.Where(u => u.TaskForce == desron).Select(u => u.Tag)));
        Assert.True(all == 8, $"every unit of ours his: the side's total (8: {all})");
        Apply(sim, his);
        Assert.True(record.Rescued == 8 && record.Events.Single(e => e.Kind == Rescues.RecordKind).Points == 1, $"his: 8 rescued, 1 point ({record.Rescued})");
    }

    // --- Saves ---------------------------------------------------------------------------------------------------------------

    // An auto-resolved battle (no rafts read) changes nothing; an older save, written before SAR, loads with none of it.
    public static void OldSaveLoadsWithNoSarData()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        BattlePlan plan = Plan(sim, desron);
        Apply(sim, plan);
        Assert.True(sim.State.Sar.Prisoners.Count == 0 && sim.State.WarWill.Changes.All(c => c.Kind != WarWillCause.Rescue)
                    && sim.State.Reports.Last().Rescue == null, "no rafts: nothing");

        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 3, 12, 0, 0),
            CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        sim.State.Sar.Prisoners.Add(new Prisoner { Id = 1, CaptorSideId = "blue", FromSideId = "red", People = 3 });
        JObject root = JObject.Parse(CampaignSave.Write(sim.State, header));
        var state = root["State"] as JObject;
        Assert.True(state != null && state.Remove("Sar"), "(the save holds the SAR state, taken out as an older save's)");
        (state["Service"] as JObject)?.Remove("Rescued");
        CampaignState loaded = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        Assert.True(loaded.Sar != null && loaded.Sar.Prisoners.Count == 0 && loaded.Sar.PendingIntel.Count == 0 && loaded.Sar.Commanders.Count == 0 && loaded.Sar.NextPrisonerId == 1,
            "no SAR data");
        Assert.True(loaded.Service.Rescued == 0 && loaded.Service.Events.All(e => e.Points == 0), "his record: nothing rescued, no points from it");

        CampaignState kept = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out _);
        Assert.True(kept.Sar.Prisoners.Count == 1 && kept.Sar.Prisoners[0].People == 3, "saved and loaded");
    }
}
