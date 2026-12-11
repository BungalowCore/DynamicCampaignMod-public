using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class ScoringTests
{
    // Values: the game's UnitCostValue ÷ 20, merchants 50; aircraft without one by role.
    public static void UnitsAreWorthTheGamesRating()
    {
        Assert.True(Scoring.ShipValue(new ShipSpec { CostValue = 2500 }) == 125, "a Knox (2500) is worth 125");
        Assert.True(Scoring.ShipValue(new ShipSpec { IniName = "civ_ms_murom", CostValue = 5000 }) == Scoring.MerchantValue, "a merchant 50, whatever the game rates it");
        Assert.True(Scoring.AircraftValue(new AircraftSpec { Roles = { "Fighter" } }) == 50, "a fighter 50");
        Assert.True(Scoring.AircraftValue(new AircraftSpec { Roles = { "MPA", "ASW" } }) == 100, "a patrol aircraft 100");
        Assert.True(Scoring.AircraftValue(new AircraftSpec { Roles = { "HeavyBomber" } }) == 150, "a heavy bomber 150");
        Assert.True(Scoring.AircraftValue(new AircraftSpec { Roles = { "Fighter" }, CostValue = 1600 }) == 80, "its own UnitCostValue first");
    }

    // A battle pays both sides: a quarter of the value destroyed, +10 for a victory; renown = a fifth of what it destroyed (0.23.3; a quarter before, 0.22,
    // LossRenownShare 1.0, then N8, losses never reduce renown: 0), +5 for a victory. With the test
    // catalogue a ship is worth 150 and an aircraft 40.
    public static void BattlesPayPointsAndRenownToBothSides()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 997, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 4 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        var destroyed = new HashSet<string>
        {
            plan.Units.First(u => u.TaskForce == tarawa && u.ShipIndex == 1).Tag,
            plan.Units.First(u => u.Kind == BattleUnitKind.Aircraft).Tag,
            plan.Units.First(u => u.TaskForce == eastSea && u.ShipIndex == 0).Tag,
            plan.Units.First(u => u.TaskForce == eastSea && u.ShipIndex == 2).Tag,
        };
        int bluePoints = sim.State.PointsOf("blue"), redPoints = sim.State.PointsOf("red");
        sim.Battles.Apply(plan, destroyed, 1);

        BattleReport report = sim.State.Reports.Last();
        Assert.True(report.Outcome == "Victory" && !report.Seen, "a victory, waiting to be shown");
        Assert.True(report.Player.ValueLost == 190 && report.Enemy.ValueLost == 300, $"values lost: ours {report.Player.ValueLost}, theirs {report.Enemy.ValueLost}");
        Assert.True(report.Player.Points == 17 && report.Player.Renown == 65, $"ours (0.23.1: a fifth of the points; 0.23.3: a fifth of the value as renown): {report.Player.Points} points, {report.Player.Renown} renown");
        Assert.True(report.Enemy.Points == 48 && report.Enemy.Renown == 38, $"theirs: {report.Enemy.Points} points, {report.Enemy.Renown} renown");
        Assert.True(report.Player.Lost.Count == 2 && report.Enemy.Lost.Count == 2, "losses listed");
        Assert.True(sim.State.PointsOf("blue") == bluePoints + 17 && sim.State.PointsOf("red") == redPoints + 48, "points paid");
        Assert.True(sim.State.RenownOf("blue") == 65 && sim.State.RenownOf("red") == 38, "renown earned");
    }
}
