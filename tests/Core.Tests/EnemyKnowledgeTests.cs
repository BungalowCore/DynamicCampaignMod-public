using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using AirMission = DynamicCampaignMod.Core.AI.AirMission;

// (Rework P1, knowledge: no fog of war for the enemy AI, every point of data is exposed) Who plans on
// the truth (Intel/Knowledge.Truth): the enemy's commanders; the player's side keeps the campaign's fog ((1.0.5, A1) by side id: his AI
// commanders plan on the truth since, AlliedTruthTests). Two pictures for the enemy: its plan's is the truth, its units' what their sensors found (a raid's spotter, a
// submarine of ours met, the battle commander's datums, the escape bonus). F7's override turns its knowledge off (CampaignState.EnemyBlind).
internal static class EnemyKnowledgeTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(25, 135);

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = Group(sim, name);
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    private static AiContext Context(CampaignSim sim, string side) => new AiContext
    {
        State = sim.State, Orders = sim.Orders, Logistics = sim.Logistics, Catalog = sim.Catalog, Invasions = sim.Invasions,
        Locate = (s, id) => sim.AI.Locate(s, id, CampaignAI.LocateHours), LocateWithin = sim.AI.Locate, Reckon = sim.AI.Reckon,
        Enemies = s => sim.AI.View(s).Enemies, Ai = new SideAiState { SideId = side },
    };

    // The question, asked in one place: the enemy's commanders get the truth under the fog, the player's side never (any of its command tree's
    // nodes: P9 will answer for the allied fleets there); with the campaign's fog off everyone, as before; F7's override turns the enemy's off.
    public static void TheTruthIsTheEnemysAloneUnderTheFog()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        CampaignState state = sim.State;
        CommandNode node = state.Command?.Nodes.FirstOrDefault();
        Assert.True(Knowledge.Truth(state, "red") && !Knowledge.Truth(state, "blue") && !Knowledge.Truth(state, "blue", node), "fog on: red knows, blue (any commander of it) doesn't");
        Assert.True(Knowledge.SensorsSweep(state), "(its units' picture swept)");
        state.EnemyBlind = true;
        Assert.True(!Knowledge.Truth(state, "red") && !Knowledge.Truth(state, "blue"), "the override: red blind again");
        state.EnemyBlind = false;
        CampaignSim clear = TestWorld.NewSim();
        Assert.True(Knowledge.Truth(clear.State, "red") && Knowledge.Truth(clear.State, "blue") && !Knowledge.SensorsSweep(clear.State), "fog off: everyone, no sweep, as before");
    }

    // F7's "Enemy knowledge" row (ExerciseControl.FlipEnemyKnowledge, bound in UI/Cheats/CheatsViewModel beside the fog row): on by default;
    // off, the enemy's view is its contacts again (an unseen group of ours not in it); on again, the truth; never saved; the fog row still flips
    // the player's fog alone.
    public static void TheF7RowTurnsTheEnemysKnowledgeOffAndOn()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        CampaignState state = sim.State;
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        state.Intel.Clear();
        Assert.True(ExerciseControl.EnemyKnows(state) && sim.AI.View("red").Enemies.Any(e => e.MoverId == desron.Id), "on by default: red holds DESRON 15 unseen");
        string said = ExerciseControl.FlipEnemyKnowledge(state);
        Assert.True(!ExerciseControl.EnemyKnows(state) && state.EnemyBlind && said.StartsWith("Enemy knowledge off"), $"off: {said}");
        Assert.True(sim.AI.View("red").FogOfWar && sim.AI.View("red").Enemies.All(e => e.MoverId != desron.Id), "off: red's view is its contacts, DESRON 15 not in it");
        Assert.True(sim.AI.View("blue").FogOfWar, "blue's fog untouched");
        string json = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id });
        Assert.True(!json.Contains("EnemyBlind"), "the override is never saved");
        said = ExerciseControl.FlipEnemyKnowledge(state);
        Assert.True(ExerciseControl.EnemyKnows(state) && said.StartsWith("Enemy knowledge on") && sim.AI.View("red").Enemies.Any(e => e.MoverId == desron.Id), $"on again: {said}");
        // With the fog off, the row says so: everyone sees everything whatever it is set to.
        state.Definition.fogOfWar = false;
        try
        {
            said = ExerciseControl.FlipEnemyKnowledge(state);
            Assert.True(said.Contains("fog of war is off") && Knowledge.Truth(state, "red"), $"fog off: {said}");
        }
        finally
        {
            state.Definition.fogOfWar = true;
        }
    }

    // Its view under the fog: every group of ours at sea, submarines included, exactly where it is, never seen; our groups in port listed apart
    // (SideView.EnemiesInPort); Spotted only where a unit of its holds the group (SideIntel.Spotted). Ours of it: its contacts only.
    public static void TheEnemysViewIsTheTruthAndOursTheFog()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        CampaignState state = sim.State;
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        TaskForce subron = AtSea(sim, "SUBRON 15", GeoPoint.Offset(OpenSea, 0, 200));
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 300));
        state.Intel.Clear();
        SideView red = sim.AI.View("red");
        Assert.True(!red.FogOfWar && red.Enemies.Any(e => e.MoverId == desron.Id && GeoPoint.DistanceNm(e.Position, desron.Position) < 0.01 && e.Identified)
                    && red.Enemies.Any(e => e.MoverId == subron.Id && e.Kind == ContactKind.Submarine), "red: DESRON 15 and SUBRON 15 where they are, unseen");
        Assert.True(red.EnemiesInPort.Count > 0 && red.EnemiesInPort.All(t => t.SideId != "red" && !t.AtSea), $"red: our groups in port apart ({red.EnemiesInPort.Count})");
        Assert.True(red.Enemies.All(e => !e.Spotted), "no unit of red's holds them: none spotted");
        state.IntelOf("red").Spotted[desron.Id] = state.Now;
        Assert.True(sim.AI.View("red").Enemies.Single(e => e.MoverId == desron.Id).Spotted, "a spotter holds DESRON 15: spotted");
        SideView blue = sim.AI.View("blue");
        Assert.True(blue.FogOfWar && blue.Enemies.Count == 0 && blue.EnemiesInPort.Count == 0, "blue: no contact, nothing");
        Assert.True(sim.AI.Locate("red", subron.Id, CampaignAI.LocateHours) is GeoPoint at && GeoPoint.DistanceNm(at, subron.Position) < 0.01, "red locates SUBRON 15");
        Assert.True(sim.AI.Locate("blue", frunze.Id, CampaignAI.LocateHours) == null && sim.AI.Reckon("blue", frunze.Id, 2) == null, "blue doesn't locate Frunze");
        BaseDefinition sasebo = state.Definition.Base("sasebo"), vladivostok = state.Definition.Base("vladivostok");
        Assert.True(sim.Invasions.Known("red", sasebo) != null && sim.Invasions.Known("blue", vladivostok) == null, "red knows Sasebo as it is; blue never looked at Vladivostok");
    }

    // (The game master also controls the allied AI, P9) ((1.0.5, A1: the allied commanders plan on the
    // truth, replacing P1's "keep the fog") A sector of ours outside his post, on Automatic, with a strong red group 150 nm off Maizuru his side
    // holds no contact on, guards Maizuru against it now; his side's map gains no contact for it. Blind (CampaignState.AlliesBlind, the tests'
    // switch: the rule off) it guards nothing, as before. Seen, it guards either way.)
    public static void TheAlliedFleetsAndAutomaticCommandersPlanOnTheTruth()
    {
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignSim World()
        {
            CampaignSim sim = TestWorld.NewSim(c =>
            {
                c.fleets = pacific.fleets;
                c.sectors = pacific.sectors;
                c.fogOfWar = true;
            });
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            sim.State.Sectors = SectorMap.For(pacific);
            sim.State.Command.Sync(sim.State);
            return sim;
        }
        bool Guards(bool seen, bool blind = false)
        {
            CampaignSim sim = World();
            sim.State.AlliesBlind = blind;
            CommandTree tree = sim.State.Command;
            CommandNode sea = tree.SectorNode("sea_of_japan");
            CommandNode post = tree.Nodes.First(n => n.Level == CommandLevel.Sector && n != sea);
            sim.State.Mode = CampaignMode.Career;
            Assert.True(Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post elsewhere)");
            tree.Sync(sim.State);
            GeoPoint maizuru = sim.State.Position(sim.State.Base("maizuru"));
            TaskForce red = AtSea(sim, "Frunze Group", GeoPoint.Offset(maizuru, 300, 150));
            red.Ships.AddRange(Group(sim, "Minsk Group").Ships);
            sim.State.Intel.Clear();
            if (seen)
                sim.State.IntelOf("blue").Contacts[red.Id] = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = red.Position, LastSeen = sim.State.Now,
                                                                         Count = red.Ships.Count, Identified = true, SideId = "red" };
            sea.Steering.Stance = Stance.Hold;
            CommandTree.PlayerSteers(sea, CommandRules.StanceKey);
            tree.Set(sea, Automation.Automatic);
            tree.Sync(sim.State);
            Assert.True(!tree.Inside(sea), "(the Sea of Japan outside his post: an allied fleet's)");
            Assert.True(!sim.AI.View("red").FogOfWar && sim.AI.View("red").EnemiesInPort.Any(t => t.SideId == "blue"), "(red knows our groups)");
            sim.AI.CommandNow();
            Assert.True(seen == sim.State.IntelOf("blue").Contacts.ContainsKey(red.Id), "(his side's contacts as they were: none made by the plan)");
            return tree.Children(sea).Any(n => n.Level == CommandLevel.TaskForce && n.Job?.StartsWith("guard:maizuru") == true);
        }
        Assert.True(Guards(seen: false), "unseen: the allied sector guards Maizuru on the truth");
        Assert.True(!Guards(seen: false, blind: true), "unseen, blind: it guards nothing, as before 1.0.5");
        Assert.True(Guards(seen: true), "seen: it guards");
    }

    // (The player's own commanders' chase (CommandChaseTask) and his alert lines' interceptions (CampaignAI.Locate for his side)
    // stay fogged while red's plan holds everything: an unseen Frunze Group is never aimed at, a seen one is, where it was seen.)
    public static void OurCommandersChaseOnlyWhatOurSideHolds()
    {
        foreach (bool seen in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 120));
            sim.State.Intel.Clear();
            GeoPoint seenAt = GeoPoint.Offset(frunze.Position, 0, 20);
            if (seen)
                sim.State.IntelOf("blue").Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = seenAt, LastSeen = sim.State.Now,
                                                                             Count = frunze.Ships.Count, SideId = "red" };
            Assert.True(sim.AI.View("red").Enemies.Any(e => e.MoverId == desron.Id), "(red's plan holds DESRON 15)");
            GeoPoint? located = sim.AI.Locate("blue", frunze.Id, CampaignAI.LocateHours);
            var chase = new CommandChaseTask { Id = sim.State.NextId(), MoverId = desron.Id, TargetId = frunze.Id, TargetName = frunze.Name, Since = sim.State.Now };
            AiContext context = Context(sim, "blue");
            bool on = chase.Execute(context);
            if (seen)
                Assert.True(located is GeoPoint at && GeoPoint.DistanceNm(at, seenAt) < 0.01 && on && chase.AimedAt is GeoPoint aim && GeoPoint.DistanceNm(aim, seenAt) < 0.01,
                            "seen: located and chased where it was seen, not where it is");
            else
                Assert.True(located == null && !on && chase.AimedAt == null, "unseen: not located (the alert lines' Locate), no chase");
        }
    }

    // A chase of the enemy's follows a group of ours it holds no contact on, to where it is, and is let go once that group is in port.
    // Blind (the override), it doesn't sail, as before.
    public static void AChaseFollowsAnUnseenGroupUntilItIsInPort()
    {
        foreach (bool blind in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            sim.State.EnemyBlind = blind;
            sim.State.Intel.Clear();
            TaskForce minsk = Group(sim, "Minsk Group");
            Assert.True(!minsk.AtSea, "(Minsk in port)");
            TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(sim.State.Position(sim.State.Base(minsk.PortId)), 150, 250));
            AiContext context = Context(sim, "red");
            var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = minsk.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now };
            bool on = chase.Execute(context);
            if (blind)
            {
                Assert.True(!on && !minsk.AtSea, "blind: lost before it sails, in port");
                continue;
            }
            Assert.True(on && minsk.AtSea && chase.AimedAt is GeoPoint aim && GeoPoint.DistanceNm(aim, desron.Position) < 0.01, "knowing: it sails for DESRON 15, unseen");
            desron.Position = GeoPoint.Offset(desron.Position, 0, 60);
            Assert.True(chase.Execute(context) && GeoPoint.DistanceNm(chase.AimedAt.Value, desron.Position) < 0.01, "and follows it");
            desron.PortId = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase).id;
            Assert.True(!chase.Execute(context), "DESRON 15 in port: let go");
        }
    }

    // (A raid and a spotter of the enemy's, launched at a group of ours it knows, follow it at sea and turn home "target lost" once
    // it is in port (CampaignAI.Locate: a group in port is lost to its plan, as its contact was before P1), never flying at the port. Ours
    // fogged: its chase lost with its contact, as before. With the fog off, as before: located in port too.)
    public static void ARaidAndASpotterAtAGroupGoneIntoPortTurnHome()
    {
        foreach (AirMission mission in new[] { AirMission.Strike, AirMission.Spot })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            Squadron bombers = sim.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Any(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AntiShip")));
            string type = bombers.Airframes.First(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => l.Name == "AntiShip")).UnitIni;
            sim.Air.Launch(sim.Air.Prepare(bombers, type, "AntiShip", 2, "Raid 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(40));
            Flight raid = sim.State.Flights.First(f => f.Name == "Raid 1");
            TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(raid.Position, 90, 100));
            sim.State.Intel.Clear();
            AiContext context = Context(sim, "red");
            context.Air = sim.Air;
            var task = new AirMissionTask { Id = sim.State.NextId(), Mission = mission, MoverId = raid.Id, SquadronId = bombers.Id, Callsign = "Raid 1", Launched = true,
                                            TargetId = desron.Id, Point = raid.Position, UpSince = sim.State.Now };
            context.Ai.Tasks.Add(task);
            if (mission == AirMission.Spot)
                context.Ai.Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Strike, TargetId = desron.Id });
            Assert.True(task.Execute(context) && !raid.Returning && task.AimedAt != null, $"{mission}: at DESRON 15 at sea, unseen");
            desron.PortId = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase).id;
            Assert.True(sim.AI.Locate("red", desron.Id, CampaignAI.LocateHours) == null, $"{mission}: DESRON 15 in port, lost to red's plan");
            task.Execute(context);
            Assert.True(raid.Returning, $"{mission}: DESRON 15 in port: the flight turns home");
            Assert.True(sim.AI.Locate("blue", desron.Id, CampaignAI.LocateHours) == null, "(ours: no contact, nothing)");
        }
        CampaignSim clear = TestWorld.NewSim();
        TaskForce inPort = clear.State.TaskForces.First(t => t.SideId == "blue" && !t.AtSea);
        Assert.True(clear.AI.Locate("red", inPort.Id, CampaignAI.LocateHours) is GeoPoint, "fog off: located in port too, as before");
    }

    // ((The video's loop) A pair that fought within Battles.AfterBattleHours is not met again on the enemy's knowledge, closing or
    // not, nor on its units' detection; our side's own detection still opens the contact. Past the hour, the knowledge again.)
    public static void APairThatJustFoughtIsNotMetAgainOnTheEnemysKnowledge()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Name != "Frunze Group");
        sim.State.AiSides.Clear();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 15));
        sim.State.Intel.Clear();
        sim.State.Fought.Add(new FoughtPair { A = desron.Id, B = frunze.Id, Until = sim.State.Now.AddHours(Battles.AfterBattleHours) });
        Assert.True(sim.Battles.Detect() == null, "fought within the hour, unseen: not met on red's knowledge");
        sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, LastSeen = sim.State.Now, Count = desron.Ships.Count, SideId = "blue" };
        Assert.True(sim.Battles.Detect() == null, "nor on red's units holding it");
        sim.State.IntelOf("blue").Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = frunze.Position, LastSeen = sim.State.Now, Count = frunze.Ships.Count, SideId = "red" };
        Assert.True(sim.Battles.Detect() != null, "ours holding Frunze: met");
        sim.State.Intel.Clear();
        sim.State.Fought.Clear();
        // ((1.0.4 contact rings, S3: "The enemy side holds a group or flight of his when its own sensor picture has it ... now for surface
        // groups and flights too") Past the hour, red's knowledge alone opens nothing (a side that sweeps in full); its units holding it, it does.)
        Assert.True(sim.Battles.Detect() == null, "past the hour, unseen: not met on red's knowledge alone");
        sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, LastSeen = sim.State.Now, Count = desron.Ships.Count, SideId = "blue" };
        Assert.True(sim.Battles.Detect() != null, "past the hour, red's units holding it: met");
    }

    // A strike on a field goes where aircraft really are: under the fog, never looked at, Ching Chuan Kang is struck before the landing
    // on Keelung with the 18th TFW there, not when it is empty (unknown is no longer "may hold some": it knows).
    public static void AStrikePicksAFieldThatReallyHoldsAircraft()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            AirMissionTask Strike(bool aircraft)
            {
                CampaignSim sim = TestWorld.NewSim(c =>
                {
                    c.fogOfWar = true;
                    c.ground.lift["wp_bdk_ivan_rogov"] = 2;
                    c.ground.lift["wp_bdk_ropucha"] = 2;
                });
                sim.State.TaskForces.RemoveAll(t => t.AtSea);
                sim.State.Intel.Clear();
                SideAiState ai = sim.AI.Memory("red");
                Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
                badgers.BaseId = "longtian";
                sim.State.StockOf("longtian").Add("Bomb", 500);
                sim.State.StockOf("longtian").JetFuelT += 1000;
                if (aircraft)
                    sim.State.Squadrons.First(s => s.Name == "18th TFW").BaseId = "ching_chuan_kang";
                TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
                sim.Orders.Sortie(landing);
                ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "keelung", Since = sim.State.Now });
                ai.Tasks.RemoveAll(t => t is AirMissionTask a && a.SquadronId == badgers.Id);
                DailyStrikeTests.AnyTimeToday(sim);
                ai.NextPlan = sim.State.Now;
                TestWorld.Pass(sim);
                sim.Advance(sim.State.Now.AddMinutes(1));
                return ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.StrikeBase && t.BaseId == "ching_chuan_kang");
            }
            Assert.True(Strike(aircraft: false) == null, "Ching Chuan Kang empty, never looked at: not struck");
            Assert.True(Strike(aircraft: true) != null, "the 18th TFW there, never looked at: struck");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // (A submarine of the player's must be found by sensors first) Under the fog, 15 nm apart with no contact either way: red's
    // Frunze meets DESRON 15, never SUBRON 15; once red's units hold SUBRON 15, it meets it too. Blind, neither unseen.
    public static void OurSubmarinesNeedADetectionOurSurfaceGroupsDoNot()
    {
        Engagement Meet(string ours, bool held, bool blind)
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            sim.State.EnemyBlind = blind;
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Name != "Frunze Group");
            sim.State.AiSides.Clear();
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            TaskForce group = AtSea(sim, ours, OpenSea);
            AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 15));
            sim.State.Intel.Clear();
            if (held)
                sim.State.IntelOf("red").Contacts[group.Id] = new Contact { MoverId = group.Id, Kind = sim.Battles.IsSubmarineGroup(group) ? ContactKind.Submarine : ContactKind.Surface,
                                                                            Position = group.Position, LastSeen = sim.State.Now, Count = group.Ships.Count, SideId = "blue" };
            Assert.True(ours != "SUBRON 15" || sim.Battles.IsSubmarineGroup(group), "(SUBRON 15 a group of submarines)");
            return sim.Battles.Detect();
        }
        // ((1.0.4 contact rings, S3) "The rule his submarines already get, now for surface groups and flights too": a side that sweeps in full
        // meets a surface group of his only once its units hold it. (A side the game master owns sweeps thin: its truth stands for its units'
        // picture of his surface groups, Knowledge.Thin, ContactRingTests.)
        Assert.True(Meet("DESRON 15", held: false, blind: false) == null, "a surface group, unseen: not met");
        Assert.True(Meet("DESRON 15", held: true, blind: false) != null, "a surface group red's units hold: met");
        Assert.True(Meet("SUBRON 15", held: false, blind: false) == null, "a submarine group, unseen: not met");
        Assert.True(Meet("SUBRON 15", held: true, blind: false) != null, "a submarine group red's units hold: met");
        Assert.True(Meet("DESRON 15", held: false, blind: true) == null, "blind: a surface group, unseen: not met, as before");
    }

    // (A raid against the player still needs a spotter holding the target first) Its plan knows DESRON 15, but its strike waits
    // for a unit of its to hold it: unspotted, a recon goes and no raid; held, the raid. (RaidTests, the raid gate itself.)
    public static void ARaidStillNeedsASpotter()
    {
        foreach (bool spotted in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            sim.State.Squadrons.First(s => s.Name == "Bear Regiment").BaseId = "knevichi";
            TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(sim.State.Position(sim.State.Base("vladivostok")), 150, 200));
            sim.State.Intel.Clear();
            if (spotted)
                sim.State.IntelOf("red").Spotted[desron.Id] = sim.State.Now;
            DailyStrikeTests.AnyTimeToday(sim);
            SideAiState red = sim.AI.Memory("red");
            red.NextPlan = sim.State.Now;
            sim.AI.Update();
            bool raid = red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Strike && t.TargetId == desron.Id);
            bool spotter = red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Spot && t.TargetId == desron.Id);
            string tasks = string.Join(", ", red.Tasks.Select(t => t.Describe(sim.State)));
            if (spotted)
                Assert.True(!spotter && raid, $"held: the raid, no spotter needed ({tasks})");
            else
                Assert.True(!raid && spotter, $"unheld: a spotter, no raid ({tasks})");
        }
    }

    // (The campaign intel handed to the enemy's battle commander must not become the exact truth) Its datums come from its units'
    // contacts only: DESRON 15 150 nm off the battle, in red's view where it is, gives no datum unseen; a contact on it gives one where it was seen.
    public static void TheBattleCommandersDatumsAreNotTheTruth()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        CampaignState state = sim.State;
        TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 150));
        state.Intel.Clear();
        Assert.True(sim.AI.View("red").Enemies.Any(e => e.MoverId == desron.Id), "(red's plan knows DESRON 15)");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 1, Point = OpenSea, At = state.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        var tracks = new Dictionary<string, BattlePictures.TrackRead>();
        Assert.True(BattlePictures.Datums(plan, state, sim.Catalog, "red", 0, tracks, new ContactEstimate()).Count == 0, "unseen: no datum");
        GeoPoint seenAt = GeoPoint.Offset(desron.Position, 0, 40);
        state.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = seenAt, LastSeen = state.Now.AddMinutes(-30), Count = desron.Ships.Count, SideId = "blue" };
        IntelDatum datum = BattlePictures.Datums(plan, state, sim.Catalog, "red", 0, tracks, new ContactEstimate()).Single();
        Assert.True(datum.MoverId == desron.Id && GeoPoint.DistanceNm(datum.Position, seenAt) < 0.01 && datum.UncertaintyNm > 0, "seen: where it was seen, uncertain");
    }

    // The unseen submarine's escape bonus follows what red's units found, not what its plan knows: SUBRON 15 in red's view all along,
    // the bonus while no unit of its holds the boat, none once one does.
    public static void TheEscapeBonusFollowsRealDetection()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        TaskForce subron = AtSea(sim, "SUBRON 15", OpenSea), frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 20));
        var contact = new Engagement { Id = 42, Point = GeoPoint.Offset(OpenSea, 90, 10), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        contact.Ranges = ContactRanges.OpenSea.WithSubmarine();
        contact.Contacts.Add(subron);
        contact.Contacts.Add(frunze);
        sim.State.Intel.Clear();
        Assert.True(sim.AI.View("red").Enemies.Any(e => e.MoverId == subron.Id), "(red's plan knows SUBRON 15)");
        double unseen = sim.Battles.AvoidChance(contact);
        sim.State.IntelOf("red").Contacts[subron.Id] = new Contact { MoverId = subron.Id, Kind = ContactKind.Submarine, Position = subron.Position, LastSeen = sim.State.Now, Count = 2 };
        double seen = sim.Battles.AvoidChance(contact);
        Assert.True(Math.Abs(unseen - seen - Battles.UnseenSubmarineAvoid) < 1e-9, $"unseen {unseen:0.00}, held {seen:0.00}");
    }
}
