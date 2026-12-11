using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class StartTests
{
    private static CampaignSim Start(string side, Difficulty difficulty)
    {
        var catalog = new FixedCatalog();
        return new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { PlayerSideId = side, Difficulty = difficulty }), TestWorld.Nav, catalog);
    }

    // The difficulty sets the player's starting points. ((Rework P2: difficulty no longer touches its income)
    // The AI's income is the same at every difficulty: difficulty is the game master's rhythm.)
    public static void DifficultySetsPointsAndEnemyIncome()
    {
        CampaignSim easy = Start("blue", Difficulty.Easy), normal = Start("blue", Difficulty.Normal), hard = Start("blue", Difficulty.Hard);
        int points = TestWorld.Campaign.Side("blue").startingPoints;
        Assert.True(normal.State.PointsOf("blue") == points, "Normal: the campaign's points");
        Assert.True(easy.State.PointsOf("blue") == points * 3 / 2 && hard.State.PointsOf("blue") == points * 3 / 4, "Easy half as much again, Hard a quarter less");
        Assert.True(easy.State.PointsOf("red") == hard.State.PointsOf("red"), "the AI's points don't change");
        int income = normal.Economy.IncomePerDay("red");
        Assert.True(easy.Economy.IncomePerDay("red") == income && hard.Economy.IncomePerDay("red") == income, "the AI's income the same on Easy and Hard");
        Assert.True(hard.Economy.IncomePerDay("blue") == normal.Economy.IncomePerDay("blue"), "the player's income doesn't change");
        // (The AI's one and a half times the player's rate on Normal since 0.22; twice since 0.19.1.)
        int bases = normal.Economy.BasesOf("red").Sum(b => b.income);
        Assert.True(income == (int)System.Math.Round(bases * CampaignState.AiIncomeShare) && CampaignState.AiIncomeShare == 1.5, $"the AI's {income} for its bases' {bases}");
    }

    // Playing Red: contacts are the player's with Red as the player's side, and the AI plans for Blue.
    public static void PlayingRed()
    {
        CampaignSim sim = Start("red", Difficulty.Normal);
        Assert.True(sim.State.IsPlayerSide("red") && !sim.State.IsPlayerSide("blue"), "the player commands Red");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        TaskForce flotilla = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        sim.Orders.Sortie(frunze);
        sim.Orders.Sortie(flotilla);
        frunze.Position = new GeoPoint(39.5, 134.5);
        // (("No contact if nothing to fight") 80 nm off, the flotilla heading home (a Withdraw intent: it only defends), no
        // faster than the Frunze Group, whose missiles reach 65 nm: nothing to fight, no contact. Within them, 50 nm off: the contact.)
        flotilla.Position = GeoPoint.Offset(frunze.Position, 150, 80);
        sim.Advance(sim.State.Now.AddMinutes(1));
        double apart = GeoPoint.DistanceNm(frunze.Position, flotilla.Position);
        Assert.True(sim.Battles.NothingToFight(frunze, flotilla, apart) && sim.Battles.NothingToFight(flotilla, frunze, apart),
                    $"80 nm off, the AI's flotilla tasked: nothing to fight ({sim.Battles.Hurts(frunze, flotilla, apart)} / {sim.Battles.Hurts(flotilla, frunze, apart)})");
        Assert.True(!(sim.State.PendingEngagement is Engagement none && none.Contacts.Contains(frunze) && none.Contacts.Contains(flotilla)), "80 nm off: no contact");
        flotilla.Position = GeoPoint.Offset(frunze.Position, 150, 50);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement contact = sim.State.PendingEngagement;
        Assert.True(contact != null && contact.PlayerSideId == "red" && contact.EnemySideId == "blue", "the contact is Red's");
        Assert.True(sim.State.AiSides.ContainsKey("blue") && !sim.State.AiSides.ContainsKey("red"), "the AI plans for Blue only");
    }
}
