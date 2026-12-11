using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (Allied battle AI, package 1) The allied side of a played battle: who gets the marker in Career
// (Core/Sim/BattleSides.Mark: the units of the player's side outside his command, the home-pair rule, never in Theatre Commander, never
// the enemy's), the mission written with a third side as the game reads it (Game/Battle/MissionWriter: [Sides], [Relations],
// [SensorSharing], the allied units in Taskforce3 as an AI side's, the enemy's triggers naming them), the file as before without one
// (no allied unit, or the battle AI off), and the score and the readback unchanged by the marker.
internal static class AlliedSideTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // In the Sea of Japan, deep water, Misawa's and Chitose's fields and Knevichi's within the air join range (AirfieldsInBattleTests' place).
    private static readonly GeoPoint Point = new GeoPoint(41.5, 137.5);

    // The tests' world with Pacific 1985's fleets and sectors (as CareerTests'), nothing of red's at sea, red's AI asleep; a Career campaign.
    internal static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        // (No lane traffic drawn into these battles: only what a test puts there.)
        sim.Battles.Traffic = null;
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    internal static void Post(CampaignSim sim, CommandNode node)
    {
        string refused = Career.SetPlayerNode(sim.State, node);
        Assert.True(refused == null, refused);
    }

    private static void Theatre(CampaignSim sim)
    {
        sim.State.Mode = CampaignMode.TheatreCommander;
        sim.State.Command.PlayerNodeId = 0;
        sim.State.Command.Sync(sim.State);
    }

    // A Captain's battle: DESRON 15 his post, Escort Flotilla 3 another commander's beside it, the Frunze Group (a blockade: it charges) and
    // the East Sea flotilla (a scout: it withdraws) against them, two F-4Es off Misawa (another commander's field) sent in; its plan with
    // its fields placed, as PLAY BATTLE has it.
    private static (CampaignSim Sim, BattlePlan Plan, TaskForce Desron, TaskForce Flotilla, TaskForce Frunze, TaskForce EastSea) Mixed(int id = 9101)
    {
        CampaignSim sim = World();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", Point), flotilla = AiInBattleTests.AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(Point, 200, 15));
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 60));
        TaskForce eastSea = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(Point, 60, 50));
        Post(sim, sim.State.Command.NodeOf(desron.Id));
        AiInBattleTests.Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        AiInBattleTests.Tasked(sim, eastSea, new LaneTask { Kind = LaneTask.Scout });
        Engagement engagement = AiInBattleTests.Meet(sim, null, desron, frunze, flotilla, eastSea);
        engagement.Id = id;
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        deployment.TaskForces.Add(flotilla);
        deployment.Sorties.Add(new AirfieldSortie { Squadron = sim.State.Squadrons.First(s => s.BaseId == "misawa"), UnitIni = "usaf_f-4e", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.Battles.PlaceFields(plan, look: false);
        return (sim, plan, desron, flotilla, frunze, eastSea);
    }

    // Career, a Captain's post: his own group's ships are his; the other commander's group beside him is allied, its campaign side still
    // ours, its command key the allied one (no campaign side's id); the enemy's never. With only the other commander's group deployed
    // (no unit of his own), none is allied: he commands them, as before. In Theatre Commander none ever is.
    public static void InCareerTheUnitsOutsideTheCommandAreAllied()
    {
        CampaignSim sim = World();
        TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", Point), flotilla = AiInBattleTests.AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(Point, 200, 15));
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 60));
        Post(sim, sim.State.Command.NodeOf(desron.Id));
        Assert.True(Career.Commands(sim.State, desron) && !Career.Commands(sim.State, flotilla), "(DESRON 15 his, the flotilla another commander's)");
        var both = new Deployment();
        both.TaskForces.Add(desron);
        both.TaskForces.Add(flotilla);
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze, flotilla), both);
        List<BattleUnit> his = plan.Units.Where(u => u.TaskForce == desron).ToList(), theirs = plan.Units.Where(u => u.TaskForce == flotilla).ToList(),
            enemy = plan.Units.Where(u => u.SideId == "red").ToList();
        Assert.True(his.Count > 0 && his.All(u => !u.Allied), "his own group: his");
        Assert.True(theirs.Count > 0 && theirs.All(u => u.Allied && u.SideId == "blue"), "the other commander's group: allied, its campaign side ours");
        Assert.True(enemy.Count > 0 && enemy.All(u => !u.Allied), "the enemy's: never");
        Assert.True(BattleSides.HasAllies(plan), "the plan has allies");
        string key = BattleSides.KeyOf(theirs[0]);
        Assert.True(key == BattleSides.AlliedKey("blue") && BattleSides.IsAlliedKey(key) && BattleSides.CampaignSide(key) == "blue"
                    && sim.State.Definition.sides.All(s => s.id != key), $"the allied key, no campaign side's ({key})");
        Assert.True(BattleSides.KeyOf(his[0]) == "blue" && BattleSides.KeyOf(enemy[0]) == "red" && BattleSides.CampaignSide("red") == "red" && !BattleSides.IsAlliedKey("blue"),
                    "his own and the enemy's by their campaign side");
        Assert.True(BattleSides.SameCommand(his[0], his[1 % his.Count]) && !BattleSides.SameCommand(his[0], theirs[0]) && !BattleSides.SameCommand(his[0], enemy[0]),
                    "one command: his own with his own, not with an ally's nor the enemy's");

        // No unit of his own in it: a battle needs a player.
        var only = new Deployment();
        only.TaskForces.Add(flotilla);
        BattlePlan alone = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, flotilla, frunze), only);
        Assert.True(alone.Units.Any(u => u.TaskForce == flotilla) && !BattleSides.HasAllies(alone), "only another commander's group deployed: his to command, none allied");

        Theatre(sim);
        BattlePlan theatre = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze, flotilla), both);
        Assert.True(theatre.Units.Any(u => u.TaskForce == flotilla) && theatre.Units.All(u => !u.Allied), "Theatre Commander: none allied");
    }

    // Who the marker goes to, case by case (BattleSides.Mark on units as Battles builds them), a sector's commander: a group, a base's
    // defences and its field by his post; a field's sortie and a flight by their squadron's base; a carrier's flight by her task force.
    // The home pairs: a field his own aircraft is homed on is his though outside his command, and so is every aircraft homed on it; an
    // ally's flight homed on his field is his; a carrier his aircraft is homed on comes with her task force. The enemy's never; in
    // Theatre Commander none.
    public static void TheMarkerGoesByTheCommandAndTheHomePairs()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        // (A sector with a squadron's base and a group of ours in it; others of each outside it.)
        CommandTree tree = state.Command;
        CommandNode sector = tree.Nodes.Where(n => n.Level == CommandLevel.Sector).First(n =>
            state.Squadrons.Any(s => s.SideId == "blue" && state.OwnerOf(s.BaseId) == "blue" && tree.NodeOfBase(s.BaseId) is CommandNode b && tree.SectorOf(b) == n)
            && state.TaskForces.Any(t => t.SideId == "blue" && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode g && tree.SectorOf(g) == n));
        Post(sim, sector);
        TaskForce inside = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && Career.Commands(state, t));
        TaskForce outside = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count >= 2 && !Career.Commands(state, t));
        TaskForce red = state.TaskForces.First(t => t.SideId == "red");
        Squadron mine = state.Squadrons.First(s => s.SideId == "blue" && Career.CommandsBase(state, s.BaseId));
        Squadron theirs = state.Squadrons.First(s => s.SideId == "blue" && state.OwnerOf(s.BaseId) == "blue" && !Career.CommandsBase(state, s.BaseId));

        BattleUnit Ship(TaskForce group, int i = 0) =>
            new BattleUnit { Tag = $"ship{group.Id}-{i}", SideId = group.SideId, Kind = BattleUnitKind.Ship, TaskForce = group, Hull = group.Ships[i], GroupId = group.Id, ShipIndex = i };
        BattleUnit Field(Squadron s) => new BattleUnit { Tag = $"field-{s.BaseId}", SideId = "blue", Kind = BattleUnitKind.Field, BaseId = s.BaseId };
        BattleUnit Land(Squadron s) => new BattleUnit { Tag = $"land-{s.BaseId}", SideId = "blue", Kind = BattleUnitKind.Land, BaseId = s.BaseId };
        BattleUnit Sortie(Squadron s, string tag, string home = null) => new BattleUnit { Tag = tag, SideId = "blue", Kind = BattleUnitKind.Aircraft, Squadron = s, HomeTag = home };
        BattleUnit Flown(Squadron s, TaskForce carrier, string tag, string home = null) => new BattleUnit
        {
            Tag = tag, SideId = "blue", Kind = BattleUnitKind.Aircraft, Squadron = s, HomeTag = home,
            Flight = new Flight { Id = state.NextId(), SideId = "blue", SquadronId = s?.Id ?? 0, CarrierHullId = carrier?.Ships[0].Id ?? 0 },
        };
        BattlePlan Marked(params BattleUnit[] units)
        {
            var plan = new BattlePlan { Engagement = new Engagement { Id = 9201, PlayerSideId = "blue", EnemySideId = "red" } };
            plan.Units.AddRange(units);
            BattleSides.Mark(state, plan);
            return plan;
        }

        // By the command.
        BattleUnit shipIn = Ship(inside), shipOut = Ship(outside), enemy = Ship(red);
        BattleUnit landIn = Land(mine), landOut = Land(theirs), fieldIn = Field(mine), fieldOut = Field(theirs);
        BattleUnit sortieIn = Sortie(mine, "sortie-in"), sortieOut = Sortie(theirs, "sortie-out");
        BattleUnit flightIn = Flown(mine, null, "flight-in"), flightOut = Flown(theirs, null, "flight-out");
        BattleUnit deckIn = Flown(null, inside, "deck-in"), deckOut = Flown(null, outside, "deck-out");
        BattlePlan byCommand = Marked(shipIn, shipOut, enemy, landIn, landOut, fieldIn, fieldOut, sortieIn, sortieOut, flightIn, flightOut, deckIn, deckOut);
        Assert.True(!shipIn.Allied && shipOut.Allied, "a group inside his post his, one outside allied");
        Assert.True(!landIn.Allied && landOut.Allied && !fieldIn.Allied && fieldOut.Allied, "a base's defences and its field by the base");
        Assert.True(!sortieIn.Allied && sortieOut.Allied && !flightIn.Allied && flightOut.Allied, "a field's sortie and a flight by their squadron's base");
        Assert.True(!deckIn.Allied && deckOut.Allied, "a carrier's flight by her task force");
        Assert.True(!enemy.Allied, "the enemy's never");

        // (a) A field his own aircraft is homed on is his, and (b) every aircraft homed on it with it; its base's defences stay their commander's.
        BattleUnit field = Field(theirs), own = Sortie(mine, "own", field.Tag), ally = Sortie(theirs, "ally", field.Tag), guns = Land(theirs);
        Marked(Ship(inside), field, own, ally, guns);
        Assert.True(!field.Allied && !own.Allied, "the field his own aircraft is homed on: his, though outside his command");
        Assert.True(!ally.Allied, "and the other commander's aircraft homed on it with it");
        Assert.True(guns.Allied, "its base's defences still allied");

        // (b) An ally's flight homed on his field is his; one homed on its own commander's field stays allied, with that field.
        BattleUnit myField = Field(mine), guest = Flown(theirs, null, "guest", myField.Tag), theirField = Field(theirs), home = Flown(theirs, null, "home", theirField.Tag);
        Marked(Ship(inside), myField, guest, theirField, home);
        Assert.True(!myField.Allied && !guest.Allied, "an ally's flight homed on his field: his in the battle");
        Assert.True(theirField.Allied && home.Allied, "an ally's flight homed on its own field: allied, as the field");

        // (a) A carrier his aircraft is homed on comes with her whole task force.
        BattleUnit carrier = Ship(outside), escort = Ship(outside, 1), aboard = Sortie(mine, "aboard", carrier.Tag), hers = Flown(null, outside, "hers", carrier.Tag);
        Marked(Ship(inside), carrier, escort, aboard, hers);
        Assert.True(!carrier.Allied && !escort.Allied && !aboard.Allied && !hers.Allied, "a carrier his aircraft is homed on: his with her task force and her own flights");

        // No unit of his own: none allied.
        Assert.True(!BattleSides.HasAllies(Marked(Ship(outside), Land(theirs), Ship(red))), "no unit of his own in the battle: none allied");

        // Marked from nothing each time; taken off again.
        shipOut.Allied = false;
        shipIn.Allied = true;
        BattleSides.Mark(state, byCommand);
        Assert.True(!shipIn.Allied && shipOut.Allied, "marked again from nothing");
        BattleSides.Unmark(byCommand);
        Assert.True(!BattleSides.HasAllies(byCommand), "unmarked");

        Theatre(sim);
        BattleSides.Mark(state, byCommand);
        Assert.True(byCommand.Units.All(u => !u.Allied), "Theatre Commander: none allied");
    }

    // Where the battle's units are built: the plan as deployed and its fields once placed. A Captain's battle with another commander's
    // group beside him and two fighters off another commander's field: the group, the sortie, every field of ours with its defences are
    // allied, the sortie homed on an allied field (one side of the game); his own ships his; the enemy's ships and field never.
    public static void TheBattlesGroupsSortiesAndFieldsAreMarked()
    {
        var (sim, plan, desron, flotilla, _, _) = Mixed();
        List<BattleUnit> sortie = plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.Squadron?.BaseId == "misawa").ToList();
        List<BattleUnit> fields = plan.Units.Where(u => u.Kind == BattleUnitKind.Field).ToList();
        Assert.True(plan.Units.Where(u => u.TaskForce == desron).All(u => !u.Allied) && plan.Units.Where(u => u.TaskForce == flotilla).All(u => u.Allied), "his group his, the other allied");
        Assert.True(sortie.Count == 2 && sortie.All(u => u.Allied), "the sortie off another commander's field: allied");
        BattleUnit misawa = fields.First(f => f.BaseId == "misawa");
        Assert.True(misawa.Allied && sortie.All(u => u.HomeTag == misawa.Tag && BattleSides.SameCommand(u, misawa)), "homed on its field, both allied");
        Assert.True(fields.Any(f => f.SideId == "red") && fields.Where(f => f.SideId == "red").All(f => !f.Allied) && fields.Where(f => f.SideId == "blue").All(f => f.Allied),
                    "every field of ours another commander's: allied; the enemy's never");
        Assert.True(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.SideId == "blue").All(u => u.Allied) && plan.Units.Where(u => u.SideId == "red").All(u => !u.Allied),
                    "our bases' defences allied, nothing of the enemy's");
        // (The fuel watch's home pick: an allied aircraft short of fuel is given an allied field, never one of the player's.)
        BattleUnit low = sortie[0];
        low.HomeField = GeoPoint.Offset(Point, 180, 2000);
        string wanted = BattleFuel.FieldHome(low, Point, 0.5, fields);
        Assert.True(wanted != null && fields.First(f => f.Tag == wanted).Allied, $"short of fuel: an allied field ({wanted})");
    }

    // The home the fuel watch gives an aircraft, and a deck a land aircraft may keep, are under its own command: the game takes no home of
    // another of its sides. Without the marker, as before: the nearest field of its campaign side.
    public static void AHomeIsUnderTheSameCommand()
    {
        var at = new GeoPoint(30, 140);
        var own = new BattleUnit { Tag = "own", SideId = "blue", Kind = BattleUnitKind.Aircraft, FullFuelNm = 1000, HomeField = GeoPoint.Offset(at, 0, 900) };
        var near = new BattleUnit { Tag = "near", SideId = "blue", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 90, 20) };
        var far = new BattleUnit { Tag = "far", SideId = "blue", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 90, 60) };
        var theirs = new BattleUnit { Tag = "theirs", SideId = "red", Kind = BattleUnitKind.Field, Position = GeoPoint.Offset(at, 90, 5) };
        var fields = new[] { near, far, theirs };
        Assert.True(BattleFuel.FieldHome(own, at, 0.2, fields) == "near", "(unmarked, short of home: the nearest field of its side, as before)");
        near.Allied = true;
        Assert.True(BattleFuel.FieldHome(own, at, 0.2, fields) == "far" && BattleFuel.DivertTo(own, at, 0.2, fields) == "far", "the player's aircraft: his own field, not the nearer allied one");
        own.Allied = true;
        Assert.True(BattleFuel.FieldHome(own, at, 0.2, fields) == "near", "an ally's aircraft: the allied field");
        far.Allied = true;
        own.Allied = false;
        Assert.True(BattleFuel.FieldHome(own, at, 0.2, fields) == null, "none of his own: no home in the battle, never an ally's");

        var flight = new BattleUnit { Tag = "f", SideId = "blue", Kind = BattleUnitKind.Aircraft, Flight = new Flight { Id = 1, SideId = "blue" } };
        var deck = new BattleUnit { Tag = "cv", SideId = "blue", Kind = BattleUnitKind.Ship, Hull = new Hull { Id = 2, UnitIni = "usn_cv_kitty_hawk" } };
        Assert.True(BattleFields.MayBoard(flight, deck, 1, "blue"), "(his land aircraft on his carrier with room: as before)");
        deck.Allied = true;
        Assert.True(!BattleFields.MayBoard(flight, deck, 1, "blue"), "not aboard an ally's carrier");
        deck.Allied = false;
        flight.Allied = true;
        Assert.True(!BattleFields.MayBoard(flight, deck, 1, "blue"), "nor an ally's aircraft aboard his");
    }

    private static string Folder => Path.Combine(Path.GetTempPath(), "dcm-tests", "allied-side");

    private static string TaskforceOf(Dictionary<string, Dictionary<string, string>> ini, BattleUnit unit) =>
        ini.FirstOrDefault(s => s.Value.TryGetValue("CampaignTag", out string tag) && tag == unit.Tag).Key is string section ? section.Substring(0, "TaskforceN".Length) : null;

    private static Dictionary<string, string> SectionOf(Dictionary<string, Dictionary<string, string>> ini, BattleUnit unit) =>
        ini.Values.FirstOrDefault(s => s.TryGetValue("CampaignTag", out string tag) && tag == unit.Tag);

    // The mission with an allied side, as the game's loader reads it (SceneCreator.CreateTaskforces, SideRelations.LoadFromIni): the four
    // sides named, the neutral one civilian; the allies friendly to the player and hostile to the enemy (unlisted, an AI side is the
    // enemy's friend), their picture shared with his; each unit in its commander's taskforce with that taskforce's counts, nation and
    // formations; the allied units written as an AI side's (no EMCON forced, no unit selected, their field's deck AI on, known to the
    // enemy; the enemy's field known to both); the enemy's charge and withdrawal naming the allies' ships with the player's.
    public static void TheAlliedSideIsWrittenAsTheGameReadsIt()
    {
        var (sim, plan, desron, flotilla, frunze, eastSea) = Mixed();
        Assert.True(plan.Units.Any(u => u.TaskForce == frunze && u.Charge != null) && plan.Units.Any(u => u.TaskForce == eastSea && u.Retreats), "(a blockade that charges, a scout that withdraws)");
        try
        {
            string path = MissionWriter.Write(plan, "Battle", Folder, null, null, new HashSet<int>());
            foreach (string line in File.ReadAllLines(path).Where(l => l.Contains("=")))
                Assert.True(IniText.AsGameReads(line) == line, $"read whole: {line}");
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(path);
            Dictionary<string, string> mission = ini["Mission"], sides = ini["Sides"], relations = ini["Relations"], sharing = ini["SensorSharing"];
            Assert.True(mission["PlayerTaskforce"] == "Taskforce1" && mission["EnemyTaskforce"] == "Taskforce2", "the player's and the enemy's sides named as before");
            Assert.True(sides.Count == 4 && sides["Side1"] == "Taskforce1" && sides["Side2"] == "Taskforce2" && sides["Side3"] == "Taskforce3" && sides["Side4"] == "Neutral|Civilian",
                        $"the four sides, the neutral one civilian: {string.Join(", ", sides.Select(s => $"{s.Key}={s.Value}"))}");
            Assert.True(relations.Count == 3 && relations["Taskforce1,Taskforce2"] == "Hostile" && relations["Taskforce1,Taskforce3"] == "Friendly"
                        && relations["Taskforce2,Taskforce3"] == "Hostile", $"the relations: {string.Join(", ", relations.Select(s => $"{s.Key}={s.Value}"))}");
            Assert.True(sharing.Count == 1 && sharing["Taskforce1,Taskforce3"] == "True", "the allies' picture shared with the player's");
            Assert.True(ini["Language_en"]["Taskforce3"] == MissionWriter.AlliedName, "the allied side's name");
            Assert.True(mission.ContainsKey("NumberOfNeutralVessels") && mission.ContainsKey("NumberOfNeutralAircraft"), "the neutrals under the civilian side's name");

            // Each unit in its commander's taskforce; the counts a taskforce.
            List<BattleUnit> his = plan.Units.Where(u => u.SideId == "blue" && !u.Allied).ToList(), allies = plan.Units.Where(u => u.Allied).ToList(),
                enemy = plan.Units.Where(u => u.SideId == "red").ToList();
            Assert.True(his.Count > 0 && his.All(u => TaskforceOf(ini, u) == "Taskforce1"), "his own in Taskforce1");
            Assert.True(allies.Count > 0 && allies.All(u => TaskforceOf(ini, u) == "Taskforce3"), "the allies in Taskforce3");
            Assert.True(enemy.Count > 0 && enemy.All(u => TaskforceOf(ini, u) == "Taskforce2"), "the enemy in Taskforce2");
            int Count(string key) => int.Parse(mission[key]);
            Assert.True(Count("NumberOfTaskforce1Vessels") == his.Count(u => u.Kind == BattleUnitKind.Ship) && Count("NumberOfTaskforce3Vessels") == allies.Count(u => u.Kind == BattleUnitKind.Ship)
                        && Count("NumberOfTaskforce3Aircraft") == allies.Count(u => u.Kind == BattleUnitKind.Aircraft) && Count("NumberOfTaskforce1Aircraft") == 0
                        && Count("NumberOfTaskforce3LandUnits") == allies.Count(u => u.Kind == BattleUnitKind.Land || u.Kind == BattleUnitKind.Field)
                        && Count("NumberOfTaskforce3Submarines") == 0 && Count("NumberOfTaskforce1LandUnits") == 0
                        && Count("NumberOfTaskforce2Vessels") == enemy.Count(u => u.Kind == BattleUnitKind.Ship), "each taskforce's counts its own units'");
            Assert.True(mission["Taskforce3_Nation"] == MissionWriter.TaskforceNation(allies) && mission["Taskforce1_Nation"] == MissionWriter.TaskforceNation(his), "each its nation");
            int formations = Count("Taskforce3_NumberOfFormations");
            List<string> lines = Enumerable.Range(1, formations).Select(i => mission[$"Taskforce3_Formation{i}"]).ToList();
            // ((1.0.1 rq-formation) Their names with " · allied AI", his own plain.)
            Assert.True(lines.Any(l => l.Contains($"|{flotilla.Name} · allied AI|Loose|") && l.Split('|')[0].Split(',').Length == flotilla.Ships.Count)
                        && lines.All(l => l.Split('|')[0].Split(',').All(m => m.StartsWith("Taskforce3")) && l.Split('|')[2].EndsWith(MissionWriter.AlliedSuffix)),
                        $"the allies' formations of their own units, named so: {string.Join(" / ", lines)}");
            Assert.True(Enumerable.Range(1, Count("Taskforce1_NumberOfFormations")).All(i => mission[$"Taskforce1_Formation{i}"].Split('|')[0].Split(',').All(m => m.StartsWith("Taskforce1"))
                                                                                            && !mission[$"Taskforce1_Formation{i}"].Contains("allied AI")),
                        "the player's of his own, plain");

            // The allied units as an AI side's: no EMCON forced, none selected; the player's own in EMCON, one selected.
            List<Dictionary<string, string>> alliedShips = allies.Where(u => u.Kind == BattleUnitKind.Ship).Select(u => SectionOf(ini, u)).ToList();
            List<Dictionary<string, string>> hisShips = his.Where(u => u.Kind == BattleUnitKind.Ship).Select(u => SectionOf(ini, u)).ToList();
            Assert.True(alliedShips.All(s => !s.ContainsKey("RadarsActive") && !s.ContainsKey("SetSelected") && s["Telegraph"] == "3"), "an ally's ship: its radars its AI's, never selected");
            Assert.True(hisShips.All(s => s["RadarsActive"] == "False") && hisShips.Count(s => s.ContainsKey("SetSelected")) == 1, "the player's ships in EMCON, one selected");
            BattleUnit field = allies.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "misawa"), theirField = enemy.First(u => u.Kind == BattleUnitKind.Field);
            Dictionary<string, string> fieldSection = SectionOf(ini, field);
            Assert.True(BattleFields.DeckAiOn(field, player: false) && !fieldSection.ContainsKey("FlightDeckAIDisabled") && fieldSection["SpottedBy"] == "Taskforce2",
                        "an allied field: its deck AI on, known to the enemy");
            Assert.True(SectionOf(ini, theirField)["SpottedBy"] == "Taskforce1,Taskforce3", "the enemy's field known to the player and to the allies");
            string fieldName = ini.First(s => s.Value == fieldSection).Key;
            Assert.True(fieldName.StartsWith("Taskforce3LandUnit") && allies.Where(u => u.Kind == BattleUnitKind.Aircraft).All(u => SectionOf(ini, u)["HomeBase"] == fieldName),
                        "the allies' sortie homed on its field in its own taskforce");

            // The enemy's triggers react to the allies as to the player.
            List<string> hisNames = his.Where(u => u.Kind == BattleUnitKind.Ship).Select(u => ini.First(s => s.Value == SectionOf(ini, u)).Key).ToList();
            List<string> allyNames = allies.Where(u => u.Kind == BattleUnitKind.Ship).Select(u => ini.First(s => s.Value == SectionOf(ini, u)).Key).ToList();
            Dictionary<string, string> charge = ini.Values.First(s => s.TryGetValue("Name", out string n) && n.EndsWith(MissionWriter.Charging));
            List<string> classified = charge["Condition_Condition1_Units"].Split(',').ToList(), inReach = charge["Condition_Condition2_Units"].Split(',').ToList();
            Assert.True(charge["Condition_Condition1_Type"] == "UnitClassified" && charge["Condition_Condition1_Taskforce"] == "Taskforce2"
                        && hisNames.Concat(allyNames).All(classified.Contains) && hisNames.Concat(allyNames).All(inReach.Contains),
                        $"the charge on any of ours, the allies' ships among them: {charge["Condition_Condition1_Units"]}");
            Dictionary<string, string> withdrawal = ini.Values.First(s => s.TryGetValue("Name", out string n) && n.Contains(MissionWriter.Withdrawing));
            List<string> detected = withdrawal["Condition_Condition1_Units"].Split(',').ToList();
            Assert.True(withdrawal["Condition_Condition1_Type"] == "UnitDetected" && withdrawal["Condition_Condition1_Taskforce"] == "Taskforce2"
                        && hisNames.Concat(allyNames).All(detected.Contains) && detected.Any(d => d.StartsWith("Taskforce3Aircraft")),
                        $"the withdrawal on any of ours seen, the allies' ships and aircraft among them: {withdrawal["Condition_Condition1_Units"]}");
            Assert.True(ini.Keys.Where(k => k.EndsWith("_Objectives")).All(k => k == "Taskforce1_Objectives"), "the objectives the player's");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    // Without an allied side the file is the two-sided one, to the byte: the battle AI off (the allied units the player's, as before),
    // or no unit marked, or every marked unit one the game doesn't have. With one, the same units move to Taskforce3 and nothing else is
    // lost: every campaign tag is still written once.
    public static void WithoutAnAlliedSideTheMissionIsAsBefore()
    {
        var (sim, plan, desron, flotilla, _, _) = Mixed();
        try
        {
            string Written(BattlePlan battle, ICollection<int> commanded, MissionWriter.IShipStores stores = null) =>
                File.ReadAllText(MissionWriter.Write(battle, "Battle", Folder, stores, null, commanded));
            string Text(ICollection<int> commanded) => Written(plan, commanded);
            string off = Text(null), allied = Text(new HashSet<int>());
            Assert.True(BattleSides.HasAllies(plan) && allied.Contains("[Sides]") && allied.Contains("[Taskforce3Vessel1]"), "(the battle AI on: an allied side)");
            Assert.True(!off.Contains("[Sides]") && !off.Contains("[Relations]") && !off.Contains("[SensorSharing]") && !off.Contains("Taskforce3"),
                        "the battle AI off: no third side, no side sections");
            // Every allied unit one the game hasn't (a battle of ships alone, the flotilla's classes unknown to it): left out, and no
            // allied side written for nothing.
            var ships = new Deployment();
            ships.TaskForces.Add(desron);
            ships.TaskForces.Add(flotilla);
            BattlePlan atSea = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, sim.State.TaskForces.First(t => t.Name == "Frunze Group"), flotilla), ships);
            List<BattleUnit> marked = atSea.Units.Where(u => u.Allied).ToList();
            Assert.True(marked.Count > 0 && marked.All(u => u.TaskForce == flotilla) && Written(atSea, new HashSet<int>()).Contains("[Sides]"), "(its allied units the flotilla's ships)");
            string leftOut = Written(atSea, new HashSet<int>(), new MissingStores { Missing = new HashSet<string>(marked.Select(u => u.UnitIni)) });
            Assert.True(!leftOut.Contains("[Sides]") && !leftOut.Contains("Taskforce3") && marked.All(u => !leftOut.Contains($"CampaignTag={u.Tag}\r") && !leftOut.Contains($"CampaignTag={u.Tag}\n")),
                        "every allied unit left out: no allied side");
            List<string> tags = plan.Units.Select(u => u.Tag).ToList();
            Assert.True(tags.All(t => Count(allied, $"CampaignTag={t}\n") == 1 && Count(off, $"CampaignTag={t}\n") == 1), "every unit written once, either way");

            BattleSides.Unmark(plan);
            string before = Text(null), unmarked = Text(new HashSet<int>());
            Assert.True(off == before, "the battle AI off: the file as with no unit marked, to the byte");
            Assert.True(unmarked == before, "the battle AI on and no unit marked (none of its groups commanded): the same file");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    private static int Count(string text, string part)
    {
        string unix = text.Replace("\r\n", "\n");
        int n = 0;
        for (int at = unix.IndexOf(part, StringComparison.Ordinal); at >= 0; at = unix.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            n++;
        return n;
    }

    // Ships and aircraft of the types in `Missing` unknown to the game; nothing else of a ship's stores.
    private sealed class MissingStores : MissionWriter.IShipStores
    {
        public HashSet<string> Missing;
        public string Loadout(string unitIni, string loadout) => null;
        public IEnumerable<(string WeaponSystem, string Key, string Value)> Depleted(string unitIni, string loadout, IReadOnlyDictionary<string, int> aboard, ShipFit fit) =>
            Enumerable.Empty<(string, string, string)>();
        public IReadOnlyDictionary<string, string> AirWing(string unitIni, Hull hull, bool whole = false, IReadOnlyCollection<ParkedReady> ready = null) => null;
        public IReadOnlyDictionary<string, string> ShipAirGroup(string unitIni, Hull hull, string variant) => null;
        public bool PartialStrikes(string unitIni, Hull hull) => false;
        public IEnumerable<(string Key, string Value)> FlightDeck(string unitIni, Hull hull, IReadOnlyCollection<ParkedReady> ready = null) => Enumerable.Empty<(string, string)>();
        public bool Known(string unitIni) => !Missing.Contains(unitIni);
    }

    // The marker changes nothing the campaign counts: the same battle left the same way (a ship of the allies' and one of the enemy's
    // destroyed in an hour, the rest settled as the exit settles it) with its allied units marked and with the markers taken off is
    // scored, reported and applied the same: the report's sides, losses, values, points and renown, the ships left and their damage.
    public static void TheMarkerChangesNoScoreNorReadback()
    {
        string Fought(bool marked)
        {
            var (sim, plan, desron, flotilla, frunze, _) = Mixed(9301);
            Assert.True(BattleSides.HasAllies(plan), "(allied units in the plan)");
            if (!marked)
                BattleSides.Unmark(plan);
            sim.State.PendingEngagement = plan.Engagement;
            var destroyed = new HashSet<string>
            {
                plan.Units.First(u => u.TaskForce == flotilla).Tag, plan.Units.First(u => u.TaskForce == frunze).Tag,
            };
            Dictionary<string, GeoPoint> alive = plan.Units.Where(u => !destroyed.Contains(u.Tag)).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().Position);
            BattleExit.Result result = BattleExit.Leave(sim, plan, new BattleExit.Readback { Hours = 1, Alive = alive, Destroyed = destroyed });
            BattleReport report = sim.State.Reports.Last(r => r.EngagementId == plan.Engagement.Id);
            return $"{report.Outcome}|{report.Settled}|{report.Hours:R}|"
                   + string.Join(";", report.Sides.OrderBy(s => s.Key).Select(s => $"{s.Key}: {string.Join(",", s.Value.Present)} / {string.Join(",", s.Value.Lost)} / "
                       + $"{s.Value.ValueLost:R} {s.Value.ValueDestroyed:R} {s.Value.CombatLost:R} {s.Value.CombatDestroyed:R} {s.Value.Points} {s.Value.Renown} {s.Value.Victory}"))
                   + "|" + string.Join(";", sim.State.TaskForces.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => $"{t.Name}: {string.Join(",", t.Ships.Select(h => $"{h.Name} {h.Damage:R}"))}"))
                   + $"|{sim.State.RenownOf("blue")} {sim.State.PointsOf("blue")} {sim.State.PointsOf("red")}|{result.Settled}";
        }
        string with = Fought(marked: true), without = Fought(marked: false);
        Assert.True(with.Contains("Escort Flotilla 3") && with.Split('|')[3].Length > 0, $"(a battle fought and reported: {with.Substring(0, Math.Min(200, with.Length))})");
        Assert.True(with == without, $"the same with the marker as without:\n{with}\n{without}");
    }

    // --- Fixes -----------------------------------------------------------------------------------------

    // At the Theatre's post in Career its commander commands everything: nothing is allied, not even what has no place in the command
    // tree (a beach's garrison with no base, a flight with no squadron), which below that post is another commander's.
    public static void AtTheTheatresPostNothingIsAllied()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        TaskForce desron = Group(sim, "DESRON 15"), flotilla = Group(sim, "Escort Flotilla 3");
        BattlePlan Marked()
        {
            var plan = new BattlePlan { Engagement = new Engagement { Id = 9501, PlayerSideId = "blue", EnemySideId = "red" } };
            plan.Units.Add(new BattleUnit { Tag = "his", SideId = "blue", Kind = BattleUnitKind.Ship, TaskForce = desron, Hull = desron.Ships[0] });
            plan.Units.Add(new BattleUnit { Tag = "theirs", SideId = "blue", Kind = BattleUnitKind.Ship, TaskForce = flotilla, Hull = flotilla.Ships[0] });
            plan.Units.Add(new BattleUnit { Tag = "garrison", SideId = "blue", Kind = BattleUnitKind.Land, Ashore = true, AshoreDivisionId = "d1" });
            plan.Units.Add(new BattleUnit { Tag = "stray", SideId = "blue", Kind = BattleUnitKind.Aircraft, Flight = new Flight { Id = state.NextId(), SideId = "blue" } });
            BattleSides.Mark(state, plan);
            return plan;
        }
        Post(sim, state.Command.NodeOf(desron.Id));
        BattlePlan captain = Marked();
        Assert.True(captain.Units.Where(u => u.Tag != "his").All(u => u.Allied) && !captain.Units.First(u => u.Tag == "his").Allied,
                    "(a Captain's post: the other group, the beach's garrison and the flight with no squadron allied)");
        Post(sim, state.Command.Root);
        Assert.True(Career.On(state) && state.Command.HasPost && state.Command.PlayerNode.Level == CommandLevel.Theatre, "(Career, the Theatre's post)");
        Assert.True(Marked().Units.All(u => !u.Allied), "the Theatre's post: nothing allied, the garrison and the stray flight his too");
    }

    // One answer to "has this mission an allied side", for the writer and the battle's session (BattleSides.AlliedSide, Settle): the battle
    // AI on, the game able to hold named sides, and a marked unit the mission writes. Without one the markers come off the plan, and the
    // writer, asked of the same plan with the same stores, writes no third side: every marked unit one the game doesn't have is no allied
    // side. Settled again from the campaign, the markers are back.
    public static void WhetherAMissionHasAnAlliedSideIsDecidedOnce()
    {
        var (sim, _, desron, flotilla, frunze, _) = Mixed();
        var ships = new Deployment();
        ships.TaskForces.Add(desron);
        ships.TaskForces.Add(flotilla);
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, desron, frunze, flotilla), ships);
        List<BattleUnit> marked = plan.Units.Where(u => u.Allied).ToList();
        Assert.True(marked.Count > 0 && marked.All(u => u.TaskForce == flotilla), "(the flotilla's ships marked)");
        var none = new MissingStores { Missing = new HashSet<string>() };
        var all = new MissingStores { Missing = new HashSet<string>(marked.Select(u => u.UnitIni)) };
        try
        {
            bool Sides(MissionWriter.IShipStores stores, ICollection<int> commanded) => File.ReadAllText(MissionWriter.Write(plan, "Battle", Folder, stores, null, commanded)).Contains("[Sides]");
            // The writer and Core agree, whatever the stores and the battle AI, before anything is settled.
            foreach (MissingStores stores in new[] { none, all })
                foreach (ICollection<int> commanded in new ICollection<int>[] { null, new HashSet<int>() })
                    Assert.True(Sides(stores, commanded) == BattleSides.AlliedSide(plan, commanded != null, u => MissionWriter.Writes(u, stores)),
                                $"the writer's answer is Core's (battle AI {(commanded != null ? "on" : "off")}, {stores.Missing.Count} classes unknown)");
            Assert.True(BattleSides.AlliedSide(plan, true) && !BattleSides.AlliedSide(plan, false) && !BattleSides.AlliedSide(plan, true, u => MissionWriter.Writes(u, all)),
                        "an allied side: the battle AI on and a marked unit written");

            // Settled: with an allied side the markers stay, without one they come off.
            // ((Allied battle AI, package 2) One way, from the campaign (BattleSides.Settle with the sim), with what it came to: how many
            // units the campaign has outside his command, how many are allied in the mission, and why none.)
            int asked = 0;
            bool HasSides()
            {
                asked++;
                return true;
            }
            BattleSides.Settled with = BattleSides.Settle(sim, plan, battleAi: true, HasSides, u => MissionWriter.Writes(u, none));
            Assert.True(with.Allied && with.Marked == marked.Count && with.Units == marked.Count && with.Why == BattleSides.NoAllies.None && plan.Units.Count(u => u.Allied) == marked.Count
                        && Sides(none, new HashSet<int>()), "settled with one: the markers kept, the third side written");
            Assert.True(asked == 1, "(the game asked for its named sides once)");
            BattleSides.Settled off = BattleSides.Settle(sim, plan, battleAi: false, HasSides);
            Assert.True(!off.Allied && off.Marked == marked.Count && off.Units == 0 && off.Why == BattleSides.NoAllies.BattleAiOff && !BattleSides.HasAllies(plan),
                        "the battle AI off: none, the markers off");
            Assert.True(asked == 1, "the battle AI off: the game not asked for its sides");
            Assert.True(BattleSides.Settle(sim, plan, battleAi: true, HasSides).Allied && BattleSides.HasAllies(plan), "settled again from the campaign: marked again");
            BattleSides.Settled unsided = BattleSides.Settle(sim, plan, battleAi: true, () => false);
            Assert.True(!unsided.Allied && unsided.Why == BattleSides.NoAllies.GameHasNoSides && !BattleSides.HasAllies(plan), "a game without named sides: none, the markers off");
            BattleSides.Settled leftOut = BattleSides.Settle(sim, plan, battleAi: true, HasSides, u => MissionWriter.Writes(u, all));
            Assert.True(!leftOut.Allied && leftOut.Marked == marked.Count && leftOut.Why == BattleSides.NoAllies.NoneWritten && !BattleSides.HasAllies(plan)
                        && !Sides(all, new HashSet<int>()), "every marked unit unknown to the game: no allied side, the markers off, none written");
            // (No campaign: nothing says who commands what, so none is allied, whatever a caller had marked.)
            marked[0].Allied = true;
            BattleSides.Settled alone = BattleSides.Settle(null, plan, battleAi: true, HasSides);
            Assert.True(!alone.Allied && alone.Marked == 0 && !BattleSides.HasAllies(plan), "no campaign given: none allied");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    private const string Fighter = "usn_f-14a";

    private static KeyValuePair<string, Dictionary<string, string>> Written(BattlePlan plan, BattleUnit unit, MissionWriter.IShipStores stores)
    {
        Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Battle", Folder, stores, null, new HashSet<int>()));
        return ini.First(s => s.Value.TryGetValue("CampaignTag", out string tag) && tag == unit.Tag);
    }

    // An allied carrier with an armed, held flight on her deck (Kitty Hawk, 4 F-14As): the flight's aircraft are aboard in her wing
    // lines and its load is on top of her magazine, exactly as when she is the player's (the campaign and the readback count her so:
    // CarrierWings.CameIn), but she has no ready-up task: no launch order of the player's will come.
    public static void AnAlliedCarriersArmedFlightsAreAboardWithNoReadyUpTask()
    {
        var (sim, group, hawk, plan, carrier, held) = CarrierAirTests.ReadyDeck();
        var stores = new MissionWriterTests.Stores { Catalog = sim.Catalog };
        try
        {
            var own = Written(plan, carrier, stores);
            Assert.True(own.Key.StartsWith("Taskforce1Vessel") && own.Value["FlightDeck_ReadyUpTasks"] == "1", "(the player's carrier: a ready-up task)");
            foreach (BattleUnit unit in plan.Units.Where(u => u.TaskForce == group))
                unit.Allied = true;
            var allied = Written(plan, carrier, stores);
            Assert.True(allied.Key.StartsWith("Taskforce3Vessel"), $"written in the allies' taskforce ({allied.Key})");
            Assert.True(allied.Value["CustomAirGroup"] == "True" && allied.Value[Fighter] == own.Value[Fighter]
                        && AirWings.Count(allied.Value[Fighter]) == CarrierWings.CameIn(sim.Catalog.Ship(hawk.UnitIni), hawk, carrier.ParkedReady).Single(g => g.Aircraft == Fighter).Count
                        && AirWings.Count(allied.Value[Fighter]) == 24, $"her armed flight aboard in her lines, as the readback counts her ({allied.Value[Fighter]})");
            Assert.True(allied.Value["FlightDeck_AmmoCapacity"] == own.Value["FlightDeck_AmmoCapacity"] && allied.Value["FlightDeck_AmmoCapacity"] == "20000/20000"
                        && allied.Value["FlightDeck_AccountableAmmunitionCategory_1"] == own.Value["FlightDeck_AccountableAmmunitionCategory_1"],
                        $"its load on top of her magazine ({allied.Value["FlightDeck_AmmoCapacity"]})");
            Assert.True(!allied.Value.Keys.Any(k => k.StartsWith("FlightDeck_ReadyUpTask")), "no ready-up task: her own deck AI flies her wing");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    // The player is told of the flights ready on his own carrier's deck as the battle is launched, never of an allied carrier's.
    public static void NothingIsToldOfAnAlliedCarriersReadyFlights()
    {
        var (sim, group, hawk, plan, carrier, held) = CarrierAirTests.ReadyDeck();
        foreach (BattleUnit unit in plan.Units.Where(u => u.TaskForce == group))
            unit.Allied = true;
        sim.Battles.TellReady(plan);
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("ready to launch")), "an allied carrier's ready flight: nothing told");
        BattleSides.Unmark(plan);
        sim.Battles.TellReady(plan);
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("ready to launch") && m.Text.Contains(hawk.Name)) == 1, "(his own: told)");
    }

    // An allied field with an armed, held flight parked on it (Misawa, 2 F-4Es): its aircraft are parked among the field's and its load
    // is in the field's magazine as on the player's field, but it has no ready-up task and its deck AI is on: it launches by itself.
    public static void AnAlliedFieldsArmedFlightsGetNoReadyUpTask()
    {
        var (sim, plan, pending, misawa) = BattleAuditTests.Alert();
        var stores = new MissionWriterTests.Stores();
        try
        {
            var own = Written(plan, misawa, stores);
            Assert.True(own.Key.StartsWith("Taskforce1LandUnit") && own.Value["FlightDeck_ReadyUpTasks"] == "1" && own.Value["FlightDeckAIDisabled"] == "True",
                        "(the player's field: a ready-up task, its deck AI off)");
            misawa.Allied = true;
            var allied = Written(plan, misawa, stores);
            Assert.True(allied.Key.StartsWith("Taskforce3LandUnit"), $"written in the allies' taskforce ({allied.Key})");
            Assert.True(!allied.Value.Keys.Any(k => k.StartsWith("FlightDeck_ReadyUpTask")), "no ready-up task");
            Assert.True(BattleFields.DeckAiOn(misawa, player: false) && !allied.Value.ContainsKey("FlightDeckAIDisabled"), "its deck AI on");
            Assert.True(allied.Value["usaf_f-4e"] == own.Value["usaf_f-4e"] && pending.Airframes.All(a => misawa.ParkedIds["usaf_f-4e"].Contains(a.Id)), "the armed aircraft parked among the field's");
            List<string> magazine = own.Value.Keys.Where(k => k.StartsWith("FlightDeck_") && !k.StartsWith("FlightDeck_ReadyUpTask")).ToList();
            Assert.True(magazine.Count > 0 && magazine.All(k => allied.Value.TryGetValue(k, out string v) && v == own.Value[k]), "its magazine as the player's field's, their load in it");
            Assert.True(allied.Value["SpottedBy"] == "Taskforce2", "known to the enemy");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    // A merchant's scatter trigger asks its own taskforce what it has detected: an allied convoy's the allied side's (Taskforce3), the
    // player's his, the enemy's its own, whose threats are the allies' ships as well as the player's.
    public static void AnAlliedMerchantScattersOnItsOwnSidesDetection()
    {
        var (sim, plan, desron, flotilla, _, eastSea) = Mixed();
        BattleUnit ally = plan.Units.First(u => u.TaskForce == flotilla), own = plan.Units.First(u => u.TaskForce == desron), enemy = plan.Units.First(u => u.TaskForce == eastSea);
        foreach (BattleUnit merchant in new[] { ally, own, enemy })
            merchant.FleeWay = new List<GeoPoint> { GeoPoint.Offset(merchant.Position, 180, 50) };
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Battle", Folder, null, null, new HashSet<int>()));
            string SectionName(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string tag) && tag == unit.Tag).Key;
            Dictionary<string, string> Scatter(BattleUnit unit) =>
                ini.Values.Single(s => s.TryGetValue("Name", out string n) && n.EndsWith(MissionWriter.Scattering) && s["Action_Units"] == SectionName(unit));
            Dictionary<string, string> allied = Scatter(ally), his = Scatter(own), theirs = Scatter(enemy);
            Assert.True(SectionName(ally).StartsWith("Taskforce3Vessel") && allied["Condition_Condition1_Type"] == "UnitDetected" && allied["Condition_Condition1_Taskforce"] == "Taskforce3"
                        && allied["Condition_Condition2_Taskforce"] == "Taskforce3" && allied["Condition_Condition1_Units"].Split(',').All(u => u.StartsWith("Taskforce2Vessel")),
                        $"an allied merchant: its own side's detection of the enemy's ships ({allied["Condition_Condition1_Taskforce"]}: {allied["Condition_Condition1_Units"]})");
            Assert.True(his["Condition_Condition1_Taskforce"] == "Taskforce1" && his["Condition_Condition2_Taskforce"] == "Taskforce1", "the player's: his");
            List<string> threats = ini.Values.Where(s => s.TryGetValue("Name", out string n) && n.EndsWith(MissionWriter.Scattering) && s["Action_Units"] == SectionName(enemy))
                .SelectMany(s => s.Where(k => k.Key.EndsWith("_Units") && k.Key.StartsWith("Condition_")).SelectMany(k => k.Value.Split(','))).ToList();
            Assert.True(theirs["Condition_Condition1_Taskforce"] == "Taskforce2" && threats.Any(t => t.StartsWith("Taskforce3Vessel")) && threats.Any(t => t.StartsWith("Taskforce1Vessel")),
                        "the enemy's: its own side's detection, of the allies' ships as of the player's");
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }

    // "No allied units, no change", against the writer of before this work: the missions the parent commit's writer wrote for a rich
    // battle (RichBattle; fixtures allied_none_rich_classic.ini and allied_none_rich_ai.ini) are what today's writer writes for the same
    // battle, the battle AI off and on, to the byte but for the line ends (git stores a fixture's either way).
    public static void WithNoAlliedUnitTheMissionIsTheOldWriters()
    {
        var (sim, plan) = RichBattle.Build();
        Assert.True(RichBattle.Has(plan).Count == 0, $"(a rich battle; missing: {string.Join(", ", RichBattle.Has(plan))})");
        Assert.True(!BattleSides.HasAllies(plan), "(no unit marked)");
        try
        {
            foreach (bool ai in new[] { false, true })
            {
                string fixture = Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), ai ? "allied_none_rich_ai.ini" : "allied_none_rich_classic.ini");
                string old = File.ReadAllText(fixture).Replace("\r\n", "\n"), now = RichBattle.Mission(sim, plan, ai, Folder).Replace("\r\n", "\n");
                string[] was = old.Split('\n'), are = now.Split('\n');
                int differs = Enumerable.Range(0, Math.Min(was.Length, are.Length)).FirstOrDefault(i => was[i] != are[i], -1);
                Assert.True(old == now, $"the battle AI {(ai ? "on" : "off")}: the old writer's file ({was.Length} lines) and today's ({are.Length}) differ"
                                        + (differs >= 0 ? $" at line {differs + 1}: \"{was[differs]}\" / \"{are[differs]}\"" : " in length"));
                Assert.True(was.Length > 400 && old.Contains("[Taskforce1Submarine1]") && old.Contains("[Taskforce2Submarine1]") && old.Contains("CustomAirGroup=True")
                            && old.Contains("FlightDeck_AmmoCapacity=") && old.Contains(MissionWriter.Scattering) && old.Contains("HomeBase=Taskforce1LandUnit")
                            && old.Contains("NeutralVessel1") && !old.Contains("[Sides]") && !old.Contains("Taskforce3") && was.Contains(MissionWriter.DisabledKey) == ai,
                            $"(the fixture a rich mission's, the battle AI {(ai ? "on" : "off")}: {was.Length} lines)");
            }
        }
        finally
        {
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, recursive: true);
        }
    }
}
