using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.1 package 7, item 7) The Deploy tab's tags follow BattleSides.Mark's home pairs:
// a flight his base commander flies, bound for a field of his in the battle's reach, is his (rule 2b: of its home's side), so neither tagged
// nor named beside him; the same flight bound for a field outside the reach stays beside him. The plan, marked as PLAY BATTLE marks it
// (its fields placed), agrees.
internal static partial class Package7UiTests
{
    public static void ACommandersFlightBoundForHisFieldInReachIsHis()
    {
        CampaignSim sim = AlliedSideTests.World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        TaskForce theirs = AiInBattleTests.AtSea(sim, "DESRON 15", Point);
        CommandNode fleet = tree.NodeOf(theirs.Id);
        while (fleet != null && fleet.Level != CommandLevel.Fleet)
            fleet = tree.Node(fleet.ParentId);
        Assert.True(fleet != null, "(DESRON 15's fleet)");
        AlliedSideTests.Post(sim, fleet);
        TaskForce his = state.TaskForces.First(t => t.SideId == "blue" && t != theirs && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t));
        AiInBattleTests.AtSea(sim, his.Name, GeoPoint.Offset(Point, 200, 20));
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 10));
        tree.Set(tree.NodeOf(theirs.Id), Automation.Automatic);
        tree.NodeOf(theirs.Id).Steering.CallMe = CallMe.None;
        tree.Set(tree.NodeOf(his.Id), Automation.Manual);
        Engagement contact = AiInBattleTests.Meet(sim, null, theirs, frunze);

        List<BaseDefinition> stood = sim.Battles.FieldsStood(contact);
        BaseDefinition near = stood.FirstOrDefault(b => state.OwnerOf(b.id) == "blue" && Career.CommandsBase(state, b.id)
                                                        && state.Squadrons.Any(s => s.BaseId == b.id && s.SideId == "blue" && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2));
        Assert.True(near != null, $"(a field of his in reach with ready aircraft: {string.Join(", ", stood.Select(b => b.name))})");
        BaseDefinition far = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == "blue" && !stood.Contains(b))
            .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), Point)).First();
        Squadron squadron = state.Squadrons.First(s => s.BaseId == near.id && s.SideId == "blue" && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2);
        var flight = new Flight
        {
            Id = state.NextId(), Name = "Base 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = squadron.Airframes.First(a => a.Status == AirframeStatus.Ready).UnitIni,
            LoadoutName = "AirToAir", Position = GeoPoint.Offset(Point, 0, 20), SpeedKnots = 450, FuelNm = 2000, MaxFuelNm = 2000, Returning = true, LandingBaseId = near.id,
        };
        foreach (Airframe a in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && a.UnitIni == flight.UnitIni).Take(2).ToList())
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        state.Flights.Add(flight);
        (tree.Memory ??= new SideAiState { SideId = "blue" }).Tasks.Add(new AirMissionTask { Id = state.NextId(), Mission = AirMission.Cap, MoverId = flight.Id, Point = flight.Position, Launched = true });
        Assert.True(CommandBattles.CommandersRun(state, flight) && sim.Battles.InReach(contact, "blue").Contains(flight), "(his base commander's flight, in reach)");

        // Bound for his field in reach: his.
        List<Mover> beside = CommandBattles.AlliedIn(sim, contact);
        Assert.True(beside.Contains(theirs) && !beside.Contains(flight) && !beside.Contains(his), $"bound for {near.name}: his ({string.Join(", ", beside.Select(m => m.Name))})");
        string foot = CommandBattles.BesideYouLine(sim, contact);
        Assert.True(foot != null && !foot.Contains(flight.Name), foot ?? "no line");
        Assert.True(Marked(sim, contact, theirs, his, flight).All(u => !u.Allied), "the plan: its aircraft his too");

        // Bound for a field outside the reach: beside him.
        flight.LandingBaseId = far.id;
        Assert.True(CommandBattles.AlliedIn(sim, contact).Contains(flight), $"bound for {far.name}: beside him");
        Assert.True(Marked(sim, contact, theirs, his, flight).All(u => u.Allied), "the plan: its aircraft allied");
    }

    // The flight's aircraft in the joined battle's plan, its fields placed and marked as PLAY BATTLE has it.
    private static List<BattleUnit> Marked(CampaignSim sim, Engagement contact, TaskForce theirs, TaskForce his, Flight flight)
    {
        var deployment = new Deployment();
        deployment.TaskForces.Add(theirs);
        deployment.TaskForces.Add(his);
        deployment.Flights.Add(flight);
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        sim.Battles.PlaceFields(plan, look: false);
        List<BattleUnit> units = plan.Units.Where(u => u.Flight == flight).ToList();
        Assert.True(units.Count > 0, "(the flight in the plan)");
        return units;
    }

    // (Rule 2a on a field: a flight he runs himself from a field of his post, bound for a field of ours in
    // the battle's reach outside his post, makes that field his, and so is his itself (2b), as the marked plan has it; not tagged BESIDE YOU.
    public static void HisOwnFlightBoundForAFieldOutsideHisPostIsHis()
    {
        CampaignSim sim = AlliedSideTests.World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        TaskForce theirs = AiInBattleTests.AtSea(sim, "DESRON 15", Point);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 10));
        Engagement contact = AiInBattleTests.Meet(sim, null, theirs, frunze);
        List<BaseDefinition> stood = sim.Battles.FieldsStood(contact).Where(b => state.OwnerOf(b.id) == "blue").ToList();
        foreach (CommandNode post in tree.Nodes.Where(n => n.Level != CommandLevel.Theatre).ToList())
        {
            AlliedSideTests.Post(sim, post);
            BaseDefinition inside = stood.FirstOrDefault(b => Career.CommandsBase(state, b.id)
                && state.Squadrons.Any(s => s.BaseId == b.id && s.SideId == "blue" && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2));
            BaseDefinition outside = stood.FirstOrDefault(b => !Career.CommandsBase(state, b.id) && b.kind == BaseKind.AirBase);
            if (inside == null || outside == null)
                continue;
            Squadron squadron = state.Squadrons.First(s => s.BaseId == inside.id && s.SideId == "blue" && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2);
            var flight = new Flight
            {
                Id = state.NextId(), Name = "Own 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = squadron.Airframes.First(a => a.Status == AirframeStatus.Ready).UnitIni,
                LoadoutName = "AirToAir", Position = GeoPoint.Offset(Point, 0, 20), SpeedKnots = 450, FuelNm = 2000, MaxFuelNm = 2000, Returning = true, LandingBaseId = outside.id,
            };
            foreach (Airframe a in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && a.UnitIni == flight.UnitIni).Take(2).ToList())
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            state.Flights.Add(flight);
            List<Mover> inReach = sim.Battles.InReach(contact, "blue");
            Assert.True(CommandBattles.RunsHimself(state, flight) && inReach.Contains(flight) && sim.Air.DestinationOf(flight)?.BaseId == outside.id,
                        $"(his own flight from {inside.name}, in reach, bound for {outside.name} outside his post)");
            List<Mover> beside = CommandBattles.AlliedIn(sim, contact);
            var deployment = new Deployment();
            foreach (Mover m in inReach)
                if (m is TaskForce t)
                    deployment.TaskForces.Add(t);
                else if (m is Flight f)
                    deployment.Flights.Add(f);
            BattlePlan plan = sim.Battles.Plan(contact, deployment);
            sim.Battles.PlaceFields(plan, look: false);
            List<BattleUnit> units = plan.Units.Where(u => u.Flight == flight).ToList();
            Assert.True(units.Count > 0 && units.All(u => !u.Allied), "the plan: his (the field he is bound for his by rule 2a)");
            Assert.True(!beside.Contains(flight), $"the Deploy tab: his too, not beside him ({string.Join(", ", beside.Select(m => m.Name))})");
            Assert.True(inReach.Where(m => m != flight).All(m => beside.Contains(m) == plan.Units.Where(u => u.TaskForce == m || u.Flight == m).Any(u => u.Allied)),
                        "every other group and flight tagged as the plan marks it");
            return;
        }
        Assert.True(false, "(no post with a field of its own and one outside it in the battle's reach)");
    }
}
