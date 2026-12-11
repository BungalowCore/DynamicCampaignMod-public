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

// (Allied battle AI, package 1: no allied units, no change, proven against the writer of before this work, not the new
// writer against itself) One battle with a little of everything the mission writer writes, in Theatre Commander (no unit of it is ever
// allied): a carrier with her wing cut down and her magazine drawn on, a destroyer squadron, submarines, a convoy of ours with its escort,
// a sortie off a field; against a blockade that charges, a scout that withdraws, an enemy convoy that scatters and enemy submarines; the
// fields within 300 nm with their parked aircraft, and the neutral shipping (no base defences and no airliners in it). Built the same way by the commit
// before this work (ef9ecbfc: this file compiles there as it is) and by today's: the missions the parent's writer wrote for it are the
// fixtures allied_none_rich_classic.ini (the battle AI off) and allied_none_rich_ai.ini (on), which today's writer must give again
// (AlliedSideTests.WithNoAlliedUnitTheMissionIsTheOldWriters). Nothing in it depends on the day or the machine: the campaign's clock, the
// engagement's id (its tags, its shipping's seed) and the title are fixed, and it has no briefing (whose file's path is the machine's).
internal static class RichBattle
{
    internal static readonly GeoPoint Point = new GeoPoint(41.5, 137.5);
    internal const string Title = "Rich battle";

    internal static (CampaignSim Sim, BattlePlan Plan) Build()
    {
        CampaignSim sim = CarrierWingTests.Sim();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        // (The scatter's triggers written: switched off in the game, its code still the writer's.)
        sim.Battles.ConvoysScatter = true;
        sim.Battles.Traffic = null;
        TaskForce hawk = AiInBattleTests.AtSea(sim, "CVBG Kitty Hawk", Point), desron = AiInBattleTests.AtSea(sim, "DESRON 15", GeoPoint.Offset(Point, 200, 15));
        TaskForce boats = AiInBattleTests.AtSea(sim, "Submarine Flotilla 1", GeoPoint.Offset(Point, 150, 20));
        TaskForce convoy = AiInBattleTests.AtSea(sim, "Escort Flotilla 2", GeoPoint.Offset(Point, 250, 25));
        convoy.Convoy = new Convoy { FromBaseId = "maizuru", ToBaseId = "maizuru", Ships = convoy.Ships.Count - 1, EscortId = convoy.Ships[convoy.Ships.Count - 1].Id };
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(Point, 90, 60));
        TaskForce eastSea = AiInBattleTests.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(Point, 60, 50));
        TaskForce theirConvoy = AiInBattleTests.AtSea(sim, "North Sea Fleet Destroyer Flotilla", GeoPoint.Offset(Point, 120, 55));
        theirConvoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "shanghai", Ships = theirConvoy.Ships.Count - 1, EscortId = theirConvoy.Ships[theirConvoy.Ships.Count - 1].Id };
        TaskForce theirBoats = AiInBattleTests.AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(Point, 30, 45));
        AiInBattleTests.Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        AiInBattleTests.Tasked(sim, eastSea, new LaneTask { Kind = LaneTask.Scout });
        AiInBattleTests.Tasked(sim, theirConvoy, null);
        // Her wing short of two fighters, her magazine drawn on: her lines and her flight deck's keys written.
        Hull carrier = CarrierWingTests.KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(carrier.UnitIni);
        CarrierWings.Lose(spec, carrier, "usn_f-14a", 2);
        CarrierWings.Draw(spec, carrier, new WingDraw { Points = 2000, Stores = { ["Harpoon"] = 4 } });
        Engagement engagement = AiInBattleTests.Meet(sim, null, hawk, frunze, desron, boats, convoy, eastSea, theirConvoy, theirBoats);
        engagement.Id = 9401;
        var deployment = new Deployment();
        foreach (TaskForce group in new[] { hawk, desron, boats, convoy })
            deployment.TaskForces.Add(group);
        deployment.Sorties.Add(new AirfieldSortie { Squadron = sim.State.Squadrons.First(s => s.BaseId == "misawa"), UnitIni = "usaf_f-4e", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.Battles.PlaceFields(plan, look: false);
        return (sim, plan);
    }

    // What the battle has, for the test to say that the fixture is of a rich one: a line a kind.
    internal static List<string> Has(BattlePlan plan)
    {
        var missing = new List<string>();
        void Need(bool there, string what)
        {
            if (!there)
                missing.Add(what);
        }
        Need(plan.Units.Any(u => u.UnitIni == "usn_cv_kitty_hawk"), "a carrier");
        Need(plan.Units.Count(u => u.Kind == BattleUnitKind.Ship && u.SideId == "blue") >= 6 && plan.Units.Any(u => u.Kind == BattleUnitKind.Ship && u.SideId == "red"), "ships of both sides");
        Need(plan.Units.Any(u => u.Kind == BattleUnitKind.Submarine && u.SideId == "blue") && plan.Units.Any(u => u.Kind == BattleUnitKind.Submarine && u.SideId == "red"), "submarines of both sides");
        Need(plan.Units.Any(u => u.TaskForce?.Convoy != null && u.SideId == "blue") && plan.Units.Any(u => u.TaskForce?.Convoy != null && u.SideId == "red"), "a convoy of each side");
        Need(plan.Units.Any(u => u.FleeWay?.Count > 0), "a merchant that scatters");
        Need(plan.Units.Any(u => u.Kind == BattleUnitKind.Aircraft && u.Squadron?.BaseId == "misawa" && u.HomeTag != null), "a sortie homed on its field");
        Need(plan.Units.Any(u => u.Kind == BattleUnitKind.Field && u.SideId == "blue" && u.ParkedIds.Values.Any(p => p.Count > 0))
             && plan.Units.Any(u => u.Kind == BattleUnitKind.Field && u.SideId == "red" && u.ParkedIds.Values.Any(p => p.Count > 0)), "fields of both sides with aircraft parked");
        Need(plan.Units.Any(u => u.Charge != null) && plan.Units.Any(u => u.Retreats), "a group that charges and one that withdraws");
        Need(plan.Neutrals.Count > 0, "neutral traffic");
        return missing;
    }

    // Its mission's text, the battle AI off (`ai` false: no group commanded) or on (the groups its commander drives).
    internal static string Mission(CampaignSim sim, BattlePlan plan, bool ai, string folder)
    {
        ICollection<int> commanded = ai ? DynamicCampaignMod.Core.BattleAI.BattlePictures.Commanded(plan) : null;
        return File.ReadAllText(MissionWriter.Write(plan, Title, folder, new MissionWriterTests.Stores { Catalog = sim.Catalog }, null, commanded));
    }
}
