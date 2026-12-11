using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework D2) How a war ends under the new rules (Sim/WarEnding, Sim/WarPapers): pressure
// at 50 once a side, talks at 25, terms for the side 10 or more ahead (ours offered, the enemy's on a paper), an armistice within 10, offers
// every 3 days and withdrawn or refused when the situation has changed, collapse at 0, conquest decisive, the five tiers, the meters frozen,
// the end paper; the classic rules untouched; the save.
internal static class WarEndingTests
{
    private static CampaignSim Sim(bool newRules = true)
    {
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { NewRules = newRules }), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextIntelWatch = DateTime.MaxValue;
        return sim;
    }

    private static List<string> Alerts(CampaignSim sim) => sim.State.Messages.Where(m => m.Level == MessageLevel.Alert).Select(m => m.Text).ToList();

    // A step of the campaign's clock (an hour), contacts passed over.
    private static void Step(CampaignSim sim, double hours = 1)
    {
        TestWorld.Pass(sim);
        sim.Advance(sim.State.Now.AddHours(hours));
    }

    // Pressure at 50: told once a side, as an alert, ours by the staff and the enemy's by intelligence; the hook called once each.
    public static void PressureIsToldOnceASide()
    {
        CampaignSim sim = Sim();
        var hooked = new List<string>();
        WarEnding.PressureReached = (state, side) => hooked.Add(side);
        try
        {
            WarWill.TestSet(sim.State, "blue", 51);
            Assert.True(!Alerts(sim).Any(a => a.Contains("pressure")), "51: not yet");
            WarWill.TestShift(sim.State, "blue", -1);
            WarWill.TestShift(sim.State, "blue", -5);
            WarWill.TestShift(sim.State, "blue", 10);
            WarWill.TestShift(sim.State, "blue", -10);
            WarWill.TestSet(sim.State, "red", 45);
            List<string> told = Alerts(sim).Where(a => a.Contains("under pressure")).ToList();
            Assert.True(told.Count == 2 && told[0].StartsWith("The Admiralty: our war will is down to 50.") && told[1].StartsWith("Intelligence: the enemy's war will is down to 45."),
                        string.Join(" | ", told));
            Assert.True(hooked.SequenceEqual(new[] { "blue", "red" }) && sim.State.WarWill.PressureReached.SetEquals(new[] { "blue", "red" }), string.Join(", ", hooked));
        }
        finally
        {
            WarEnding.PressureReached = null;
        }
    }

    // Talks at 25: the enemy 10 or more ahead offers terms (an alert, its paper); turned down, it comes again 3 days on while the talks
    // hold; accepted, a marginal defeat, the meters frozen after.
    public static void TheEnemyOffersTermsEveryThreeDays()
    {
        CampaignSim sim = Sim();
        WarEnding.TestTalks(sim.State, 25, 40);
        Assert.True(sim.State.WarWill.Offer == null, "(at the next step)");
        Step(sim);
        PeaceOffer first = sim.State.WarWill.Offer;
        Assert.True(first != null && first.Kind == PeaceKind.TheirTerms && first.SideId == "red" && sim.State.WarWill.TalksOpen
                    && Alerts(sim).Contains("The enemy offers terms to end the war: its paper waits for your answer."), "offered, told");
        WarEnding.FightOn(sim.State);
        Assert.True(sim.State.WarWill.Offer == null && !sim.State.Decided, "fought on");
        Step(sim, 24);
        Step(sim, 24);
        Step(sim, 23);
        Assert.True(sim.State.WarWill.Offer == null, "not again before 3 days");
        Step(sim, 1.5);
        PeaceOffer second = sim.State.WarWill.Offer;
        Assert.True(second != null && second.Id == first.Id + 1 && second.Kind == PeaceKind.TheirTerms, "again 3 days on");
        Assert.True(WarEnding.Accept(sim.State) == null && sim.State.Decided && sim.State.Victor == "red" && sim.State.EndedBy == WarEndKind.Terms
                    && WarEnding.TierOf(sim.State, "blue") == WarTier.MarginalDefeat && WarEnding.TierOf(sim.State, "red") == WarTier.MarginalVictory
                    && sim.State.VictoryAt == sim.State.Now && !sim.State.VictoryShown, "accepted: a marginal defeat");
        Assert.True(Alerts(sim).Last() == "The war is over: marginal defeat. We accepted the enemy's terms.", Alerts(sim).Last());
        double ours = WarWill.Of(sim.State, "blue");
        int changes = sim.State.WarWill.Changes.Count;
        WarWill.TestShift(sim.State, "blue", -10);
        Step(sim, 48);
        Assert.True(WarWill.Of(sim.State, "blue") == ours && sim.State.WarWill.Changes.Count == changes && sim.State.WarWill.Offer == null, "frozen, no more offers");
    }

    // Our lead of 10 or more: terms available to us; the staff's paper, our terms offered and accepted: a marginal victory. Offered with no
    // lead: refused, said why.
    public static void WeMayOfferTerms()
    {
        CampaignSim sim = Sim();
        Assert.True(!WarEnding.TermsAvailable(sim.State) && WarEnding.OfferTerms(sim.State).StartsWith("No terms can be offered"), "none at the start");
        WarEnding.TestTalks(sim.State, 40, 25);
        Assert.True(WarEnding.TermsAvailable(sim.State) && WarEnding.Standing(sim.State) == PeaceKind.OurTerms, "available");
        Step(sim);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.OurTerms && WarPapers.AcceptText(sim.State.WarWill.Offer) == "OFFER TERMS", "the staff's paper");
        Assert.True(WarEnding.OfferTerms(sim.State) == null && sim.State.Victor == "blue" && sim.State.EndedBy == WarEndKind.Terms
                    && WarEnding.TierOf(sim.State, "blue") == WarTier.MarginalVictory && sim.State.WarWill.Offer == null, "offered: a marginal victory");
        // (Our terms' paper once: fought on, no other while they stand, days on; lost and back, one more.)
        CampaignSim once = Sim();
        WarEnding.TestTalks(once.State, 40, 25);
        Step(once);
        int first = once.State.WarWill.Offer.Id;
        WarEnding.FightOn(once.State);
        Step(once, 24 * 4);
        Assert.True(once.State.WarWill.Offer == null && WarEnding.TermsAvailable(once.State), "no repeat; still available (the D3 button)");
        WarWill.TestSet(once.State, "blue", WarWill.Of(once.State, "red") + 5);
        Step(once);
        WarWill.TestSet(once.State, "blue", WarWill.Of(once.State, "red") + 12);
        Step(once, 12);
        Assert.True(once.State.WarWill.Offer?.Kind == PeaceKind.OurTerms && once.State.WarWill.Offer.Id > first, "lost and back: one more paper");
        // (Through the paper's answer as well.)
        CampaignSim other = Sim();
        WarEnding.TestTalks(other.State, 40, 25);
        Step(other);
        Assert.True(WarEnding.Accept(other.State) == null && WarEnding.TierOf(other.State, "blue") == WarTier.MarginalVictory, "the paper's OFFER TERMS");
    }

    // Within 10: an armistice, accepted a draw (no Victor). The kind changing (our lead grows to 10): the armistice withdrawn at once, the
    // new offer 12 hours after the last at the soonest, and so back.
    public static void AnArmisticeIsADraw()
    {
        CampaignSim sim = Sim();
        WarEnding.TestTalks(sim.State, 25, 25);
        Step(sim);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.Armistice, "proposed");
        DateTime made = sim.State.WarWill.Offer.At;
        WarWill.TestSet(sim.State, "red", 14);
        Step(sim);
        Assert.True(sim.State.WarWill.Offer == null && sim.State.Messages.Any(m => m.Text.StartsWith("The armistice proposed no longer stands")), "the armistice withdrawn");
        Step(sim, 10);
        Assert.True(sim.State.WarWill.Offer == null, "our terms not before 12 h");
        Step(sim, 1.5);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.OurTerms && sim.State.WarWill.Offer.At >= made.AddHours(12), "our terms 12 h after the armistice");
        WarWill.TestSet(sim.State, "red", 20);
        Step(sim);
        Assert.True(sim.State.WarWill.Offer == null, "back: not at once");
        Step(sim, 12);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.Armistice, "the armistice again 12 h on");
        Assert.True(WarEnding.Accept(sim.State) == null && sim.State.Decided && sim.State.Victor == null && sim.State.EndedBy == WarEndKind.Armistice
                    && WarEnding.TierOf(sim.State, "blue") == WarTier.Draw && WarEnding.TierOf(sim.State, "red") == WarTier.Draw, "a draw");
        sim.Invasions.Capture(sim.State.Definition.Base("vladivostok"), "blue", new List<GroundUnit>());
        Victory.Check(sim.State);
        Assert.True(sim.State.Victor == null && sim.State.EndedBy == WarEndKind.Armistice, "decided: no conquest after it");
    }

    // An answer given after the situation changed (before the next step withdrew the offer) is weighed against it now: refused, said.
    public static void AStaleOfferIsRefused()
    {
        CampaignSim sim = Sim();
        WarEnding.TestTalks(sim.State, 25, 40);
        Step(sim);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.TheirTerms, "(offered)");
        WarWill.TestSet(sim.State, "red", 30);
        string refused = WarEnding.Accept(sim.State);
        Assert.True(refused == "The enemy's offer of terms no longer stands: the war will has moved since it was made." && !sim.State.Decided && sim.State.WarWill.Offer == null, refused);
        Step(sim, 12);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.Armistice, "the situation's own offer next");
    }

    // A war will at 0: the other side's decisive victory at once. ((1.0.1 package 5: no conquest ending, since it is
    // out of the player's hands) Every objective taken under the new rules: no longer the end, the war goes on; an older save ended by
    // conquest still reads as a decisive victory, frozen.)
    public static void CollapseIsDecisiveConquestEndsNothing()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "red", 0);
        Assert.True(sim.State.Victor == "blue" && sim.State.EndedBy == WarEndKind.Collapse && WarEnding.TierOf(sim.State, "blue") == WarTier.DecisiveVictory
                    && WarEnding.TierOf(sim.State, "red") == WarTier.DecisiveDefeat, "collapse");
        CampaignSim weary = Sim();
        WarWill.TestSet(weary.State, "blue", 2);
        WarWill.TestWeariness(weary.State, 2);
        Assert.True(weary.State.Victor == "red" && weary.State.EndedBy == WarEndKind.Collapse && WarEnding.TierOf(weary.State, "blue") == WarTier.DecisiveDefeat, "worn to 0");
        CampaignSim conquest = Sim();
        foreach (BaseDefinition b in Victory.Objectives(conquest.State, "blue"))
            conquest.State.BaseOwner[b.id] = "blue";
        Victory.Check(conquest.State);
        Assert.True(Victory.Achieved(conquest.State, "blue") && !conquest.State.Decided && conquest.State.Victor == null && !conquest.State.Messages.Any(m => m.Text.StartsWith("Victory.")),
                    "every objective held: the war goes on");
        // (An older save's, ended by conquest under the new rules: as it was.)
        conquest.State.Victor = "blue";
        conquest.State.VictoryAt = conquest.State.Now;
        conquest.State.EndedBy = WarEndKind.Conquest;
        Assert.True(WarEnding.TierOf(conquest.State, "blue") == WarTier.DecisiveVictory, "an older save's conquest: decisive");
        WarWill.TestSet(conquest.State, "blue", 0);
        Assert.True(conquest.State.Victor == "blue" && WarWill.Of(conquest.State, "blue") == 100, "frozen after");
    }

    // The classic rules: no thresholds, no talks, no offers; conquest as before.
    public static void TheClassicRulesEndAsBefore()
    {
        CampaignSim sim = Sim(newRules: false);
        WarEnding.TestTalks(sim.State, 25, 40);
        WarEnding.Thresholds(sim.State);
        Step(sim, 24 * 4);
        Assert.True(!sim.State.Decided && sim.State.WarWill.Offer == null && !sim.State.WarWill.TalksOpen && sim.State.WarWill.PressureReached.Count == 0
                    && WarEnding.Standing(sim.State) == null && WarEnding.OfferTerms(sim.State) != null && WarEnding.Accept(sim.State) != null, "nothing");
        foreach (BaseDefinition b in Victory.Objectives(sim.State, "blue"))
            sim.State.BaseOwner[b.id] = "blue";
        Victory.Check(sim.State);
        Assert.True(sim.State.Victor == "blue" && sim.State.EndedBy == WarEndKind.Conquest && sim.State.Messages.Any(m => m.Text.StartsWith("Victory.")), "conquest as before");
    }

    // ((1.0.1 package 5) A classic-rules campaign saved and loaded: still classic, and still ended by conquest, its only ending; a new-rules
    // one saved and loaded with every objective held: not ended.)
    public static void AClassicSaveStillEndsByConquest()
    {
        foreach (bool newRules in new[] { false, true })
        {
            CampaignSim sim = Sim(newRules);
            var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "classic", CampaignTime = sim.State.Now, PlayerSideId = "blue" };
            CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null && loaded.NewRules == newRules, $"(loaded, new rules {newRules}: {refused})");
            foreach (BaseDefinition b in Victory.Objectives(loaded, "blue"))
                loaded.BaseOwner[b.id] = "blue";
            Victory.Check(loaded);
            Assert.True(newRules ? !loaded.Decided : loaded.Victor == "blue" && loaded.EndedBy == WarEndKind.Conquest,
                        $"{(newRules ? "new rules: goes on" : "classic: conquest")} ({loaded.Victor}, {loaded.EndedBy})");
        }
    }

    // Saved and loaded as it stands: the offer, the thresholds, the next offer's time; a decided war's result.
    public static void TheTalksAreSaved()
    {
        CampaignSim sim = Sim();
        WarEnding.TestTalks(sim.State, 25, 40);
        Step(sim);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == saved, $"the same ({refused})");
        Assert.True(loaded.WarWill.Offer?.Kind == PeaceKind.TheirTerms && loaded.WarWill.Offer.Id == sim.State.WarWill.Offer.Id && loaded.WarWill.TalksOpen
                    && loaded.WarWill.NextOfferAt == sim.State.WarWill.NextOfferAt && loaded.WarWill.LastOfferKind == PeaceKind.TheirTerms
                    && loaded.WarWill.PressureReached.SetEquals(sim.State.WarWill.PressureReached), "the talks");
        Assert.True(WarEnding.Accept(loaded) == null && loaded.EndedBy == WarEndKind.Terms, "answered after loading");
        string decided = CampaignSave.Write(loaded, header);
        CampaignState again = CampaignSave.Read(decided, loaded.Definition, out _, out refused);
        Assert.True(again.Decided && again.Victor == "red" && again.EndedBy == WarEndKind.Terms && WarEnding.TierOf(again, "blue") == WarTier.MarginalDefeat, "the result");
        // (An older save's victory: by conquest.)
        var old = new CampaignState { Definition = TestWorld.Campaign, PlayerSideId = "blue", Victor = "blue" };
        Assert.True(old.Decided && old.EndedBy == WarEndKind.Conquest && WarEnding.TierOf(old, "blue") == WarTier.DecisiveVictory, "an older save's: conquest");
    }

    // The papers: the offer's (subject, situation, proposal) and the end of the war's (subject, how, war will, the five biggest swings with
    // the enemy's unknown causes kept unknown, the figures, the remark).
    public static void ThePapersTellIt()
    {
        CampaignSim sim = Sim();
        WarWill.TestShift(sim.State, "blue", -20);
        sim.Invasions.Capture(sim.State.Definition.Base("vladivostok"), "blue", new List<GroundUnit>());
        var flight = new Flight { Id = sim.State.NextId(), Name = "Red 1", SideId = "red", UnitIni = "sov_mig-23", Position = new DynamicCampaignMod.Core.Geo.GeoPoint(40, 135) };
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, flight, 70, "Ran out of fuel");
        WarEnding.TestTalks(sim.State, 25, 40);
        Step(sim);
        string offer = WarPapers.Offer(sim.State, sim.State.WarWill.Offer).Text();
        Assert.True(offer.Contains("SUBJ: THE ENEMY OFFERS TERMS") && offer.Contains("1. (S) SITUATION:") && offer.Contains("War will: ours 25, the enemy's 40.")
                    && offer.Contains("Accept: the war ends in a marginal defeat.") && offer.Contains("another may come in 3 days"), offer);
        WarEnding.Accept(sim.State);
        string end = WarPapers.End(sim.State).Text();
        Assert.True(end.Contains("SUBJ: THE WAR IS OVER - MARGINAL DEFEAT") && end.Contains("1. (S) HOW IT ENDED:") && end.Contains("We accepted the enemy's terms.")
                    && end.Contains("day 1 of the war") && end.Contains("2. (S) WAR WILL:") && end.Contains("Ours at the end: 25. The enemy's: 40."), end);
        Assert.True(end.Contains("3. (S) THE BIGGEST SWINGS:") && !end.Contains("test menu") && end.Contains("the enemy's -7, cause unknown (enemy reports).")
                    && end.Contains("the enemy's -6, Vladivostok lost.") && !end.Contains("Ran out of fuel"), end);
        int swings = end.Split('\n').Count(l => l.StartsWith("3.") && l.Contains(": "));
        Assert.True(swings <= WarPapers.Swings + 1, $"at most {WarPapers.Swings} swings ({swings - 1})");
        Assert.True(end.Contains("4. (S) THE WAR IN FIGURES:") && end.Contains("Bases held:") && end.Contains("5. (S) REMARKS:"), end);
    }

    // Pressure, the talks opening and an offer pause the game whatever "Pause on alerts" says (PauseNow), the frame
    // ending on that step.
    public static void ThresholdsAndOffersPauseTheGame()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "red", 49);
        Assert.True(sim.State.WarWill.PauseNow, "pressure");
        sim.State.WarWill.PauseNow = false;
        WarEnding.TestTalks(sim.State, 25, 40);
        sim.State.WarWill.PauseNow = false;
        int run = sim.Run(30 * 60);
        Assert.True(run == 1 && sim.State.WarWill.PauseNow && sim.State.WarWill.TalksOpen && sim.State.WarWill.Offer != null, $"the frame ends on the step ({run} steps)");
        sim.State.WarWill.PauseNow = false;
        WarEnding.FightOn(sim.State);
        Assert.True(sim.Run(30 * 60) == 30 && !sim.State.WarWill.PauseNow, "nothing new: the frame runs on");
    }

    // ((Audit L37) The war's own lines (pressure, the talks, an offer, the war over) are never quieted with a Career battle outside the post
    // (CommandBattles.Settle by WarsOwn): they keep their stop and level there; a battle's own alert is quieted as before.)
    public static void TheWarsOwnLinesAreNotQuietedWithABattleOutsideThePost()
    {
        CampaignSim sim = Sim();
        int before = sim.State.Messages.Count;
        WarWill.TestSet(sim.State, "red", 49);
        WarEnding.TestTalks(sim.State, 25, 40);
        sim.Run(30 * 60);
        WarWill.TestSet(sim.State, "red", 0);
        List<SideMessage> told = sim.State.Messages.Skip(before).ToList();
        SideMessage pressure = told.FirstOrDefault(m => m.Text.Contains("under pressure")), talks = told.FirstOrDefault(m => m.Text.StartsWith("Talks open")),
                    offer = told.FirstOrDefault(m => m.Text.Contains("paper waits for your answer")), over = told.FirstOrDefault(m => m.Text.StartsWith("The war is over"));
        Assert.True(pressure != null && talks != null && offer != null && over != null, "told: " + string.Join(" | ", told.Select(m => m.Text)));
        Assert.True(CommandBattles.WarsOwn(pressure) && CommandBattles.WarsOwn(talks) && CommandBattles.WarsOwn(offer) && CommandBattles.WarsOwn(over), "every one kept");
        var battle = new SideMessage { Kind = MessageKind.Battle, Level = MessageLevel.Alert, Stop = FastForwardStop.ImportantBattle, Text = "A ship lost." };
        Assert.True(!CommandBattles.WarsOwn(battle), "a battle's own alert quieted as before");
    }

    // Both meters at 0 in one update: the side lower before it collapses; level, the first in campaign.json's order.
    public static void BothAtZeroTheLowerCollapses()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "red", 1);
        WarWill.TestSet(sim.State, "blue", 2);
        WarWill.TestWeariness(sim.State, 2);
        Assert.True(sim.State.Victor == "blue" && sim.State.EndedBy == WarEndKind.Collapse, $"red, lower, collapsed: {sim.State.Victor}");
        CampaignSim level = Sim();
        WarWill.TestSet(level.State, "red", 1);
        WarWill.TestSet(level.State, "blue", 1);
        WarWill.TestWeariness(level.State, 2);
        Assert.True(level.State.Victor == "red", $"level: blue, first, collapsed ({level.State.Victor})");
    }
}
