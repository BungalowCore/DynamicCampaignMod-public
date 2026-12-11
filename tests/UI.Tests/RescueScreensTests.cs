using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// ((Rework G11) The rescue order's screens over the test world and the real view models: the offer's card and briefing,
// under way, the marks on the campaign map (ring and lifebuoy, the lifebuoy kept with the order areas off), the LOST row, a Career captain's card.
internal static class RescueScreensTests
{
    private sealed class Pictures : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Portrait(string file) => null;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => null;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Profile(string unitIni) => unitIni == null ? null : _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
    }

    private static readonly GeoPoint OpenSea = new GeoPoint(30.0, 132.0);
    private const string A6 = "usn_a-6e";

    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.catalogue.Add(new CatalogueEntry { unit = A6, side = "blue", aircraft = true, cost = 82 }));
        sim.State.NewRules = true;
        sim.State.TaskForces.RemoveAll(t => t.AtSea && t.Name != "DESRON 15");
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        sim.State.NextOperation = sim.State.Now.AddDays(30);
        TaskForce ours = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        if (!ours.AtSea)
            sim.Orders.Sortie(ours);
        ours.Position = GeoPoint.Offset(OpenSea, 180, 100);
        ours.Route.Clear();
        return sim;
    }

    private static int _engagement = 9700;

    private static AdmiraltyOrder Rescue(CampaignSim sim)
    {
        var plan = new BattlePlan { Engagement = new Engagement { Id = ++_engagement, Point = OpenSea, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now } };
        var report = new BattleReport { EngagementId = plan.Engagement.Id, PlayerSideId = "blue" };
        report.Sides["blue"] = new SideResult { SideId = "blue", Victory = false };
        report.Sides["red"] = new SideResult { SideId = "red", Victory = true };
        sim.State.Reports.Add(report);
        plan.Adrift.Add(new RaftAdrift { RaftId = 1, CrewId = 1, People = 2, Ours = true, Aircrew = true, OriginIni = A6 });
        plan.Adrift.Add(new RaftAdrift { RaftId = 2, CrewId = 2, People = 40, Ours = true });
        AdmiraltyOrder order = sim.Admiralty.OfferRescue(plan, new HashSet<string>());
        Assert.True(order != null, "(offered)");
        return order;
    }

    private static AdmiraltyViewModel Model(CampaignSim sim) => new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });

    private static void Ticks(AdmiraltyViewModel model)
    {
        model.Refresh();
        model.Refresh();
    }

    public static void TheOfferReadsAsDesigned()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Rescue(sim);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Tag == "RESCUE" && card.Title == order.Title && card.Situation == "Two crews adrift · they last 12 h more" && card.Chips.Contains("Any ship or submarine")
                    && card.Reward == $"+{order.RewardRenown} renown · +{order.RewardPoints} pts", $"{card.Tag}, {card.Situation}, {string.Join("|", card.Chips)}, {card.Reward}");
        card.SelectCommand.Execute(null);
        Ticks(model);
        OrderBrief b = model.Brief;
        Assert.True(b.ChartCaption == "Where the crews are" && b.Kind.StartsWith("RESCUE · from ") && b.Text == order.Briefing, $"{b.ChartCaption} / {b.Kind} / {b.Text}");
        Assert.True(b.CrewsVisibility == Visibility.Visible && b.Crews.Count == 2 && b.Crews[0].Distance == "+41 points" && b.Crews[1].Distance == "+25 points", string.Join(", ", b.Crews.Select(c => c.Distance)));
        Assert.True(b.ReachVisibility == Visibility.Visible && b.Reach.First().From == "DESRON 15" && b.Reach[0].Distance.Contains("100 nm · about") && b.Reach[0].What.Contains(" kn"), b.Reach[0].Distance);
        Assert.True(b.HowVisibility == Visibility.Visible && b.How == Admiralty.RescueHow && b.HowNote == Admiralty.RescueHowNote && b.EffectVisibility == Visibility.Collapsed && b.WhyVisibility == Visibility.Collapsed, "how; no effect nor reason lines");
        Assert.True(b.Facts.Select(f => f.Label).SequenceEqual(new[] { "THEY LAST UNTIL", "REWARD", "IF NOT REACHED", "ANSWER BEFORE", "IF DECLINED", "ENEMY LAST SEEN" }), string.Join(", ", b.Facts.Select(f => f.Label)));
        Assert.True(b.Facts[1].Value.Contains("war will +0.4") && b.Facts[2].Value == "no penalty" && b.Facts[5].Value.StartsWith("none known within 200 nm"), $"{b.Facts[1].Value} / {b.Facts[5].Value}");
        Assert.True(b.Reach.Count <= 5, $"the nearest few: {b.Reach.Count}");
        // The card counts the crews' hours down while it waits for an answer.
        sim.State.Now = sim.State.Now.AddHours(2);
        Ticks(model);
        Assert.True(model.Offers.Single(c => c.Order == order).Situation == "Two crews adrift · they last 10 h more", model.Offers.Single(c => c.Order == order).Situation);
    }

    // ((Rework G11) The cable tap's card, briefing and marks.)
    private static AdmiraltyOrder Tap(CampaignSim sim)
    {
        sim.State.Definition.cableTap = new CableTapDefinition { name = "Okhotsk", sea = "Sea of Okhotsk", lat = OpenSea.Lat, lon = OpenSea.Lon, story = "A cable." };
        TaskForce boat = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        boat.Ships.Clear();
        boat.Ships.Add(new Hull { Id = 7702, Name = "Omaha SSN-692", UnitIni = "usn_ssn_los_angeles" });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t != boat);
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        AdmiraltyOrder order = sim.Admiralty.OfferCableTap("blue");
        Assert.True(order != null, "(offered)");
        return order;
    }

    public static void APlannedTapBriefsAsAnOrder()
    {
        CampaignSim sim = World();
        AdmiraltyOrder offered = Tap(sim);
        sim.Admiralty.Decline(offered);
        sim.State.CableTap.NextOffer = sim.State.Now;
        PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.CableTap, sim.Admiralty.PlanTargets(OperationTemplate.CableTap).Single());
        PlanResult issued = sim.Admiralty.Issue(draft);
        Assert.True(issued.Done, issued.Text);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        model.UnderWay.Single(c => c.Operation == issued.Operation).SelectCommand.Execute(null);
        Ticks(model);
        OrderBrief b = model.Brief;
        Assert.True(b.TellsVisibility == Visibility.Visible && b.ReachVisibility == Visibility.Visible && b.Kind.Contains("your plan"), $"{b.Kind}");
        Assert.True(b.Facts.Single(f => f.Label == "REWARD").Value == Admiralty.TapReward && b.Facts.Single(f => f.Label == "IF FAILED").Value == "nothing", "no +0 and no -0");
        Assert.True(!b.CallOffTip.Contains("−") && b.CallOffTip.Contains("costs nothing"), b.CallOffTip);
    }

    public static void TheTapReadsAsDesigned()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Tap(sim);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Tag == "CABLE TAP" && card.Situation == "Sea of Okhotsk · up to 5 days" && card.Reward == "The intelligence" && card.Chips.Contains("First of 3 this war"), $"{card.Tag}, {card.Situation}, {card.Reward}");
        card.SelectCommand.Execute(null);
        Ticks(model);
        OrderBrief b = model.Brief;
        Assert.True(b.ChartCaption == "Where the cable runs" && b.TellsVisibility == Visibility.Visible && b.Tells == Admiralty.TapTellsFor(sim.State, order.SideId) &&b.CrewsVisibility == Visibility.Collapsed, b.ChartCaption);
        Assert.True(b.Reach.Single().From == "DESRON 15" && b.Reach[0].What.StartsWith("Omaha SSN-692 at"), b.Reach[0].What);
        Assert.True(b.Facts.Select(f => f.Label).SequenceEqual(new[] { "DEADLINE", "REWARD", "IF FAILED", "OFFER OPEN UNTIL", "IF DECLINED", "THIS WAR" }), string.Join(", ", b.Facts.Select(f => f.Label)));
        Assert.True(b.Facts[1].Value == Admiralty.TapReward && b.Facts[2].Value == "nothing" && b.Facts[5].Value.StartsWith("First of 3"), $"{b.Facts[1].Value} / {b.Facts[2].Value} / {b.Facts[5].Value}");
        AdmiraltyMarks marks = AdmiraltyMarks.Of(sim.Admiralty, order.Id, areasOn: true);
        Assert.True(marks.Cables.Single() == order && marks.Areas.Single(a => a.Order == order).Progress.Contains("no boat in the ring"), "ring, symbol and its time");
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, order.Id, areasOn: false).Cables.Single() == order, "the symbol stays with the order areas off");
    }

    public static void UnderWayAndOnTheMap()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Rescue(sim);
        AdmiraltyMarks marks = AdmiraltyMarks.Of(sim.Admiralty, order.Id, areasOn: true);
        Assert.True(marks.Rescues.Single() == order && marks.Areas.Single(a => a.Order == order).Progress.Contains("nobody in the ring"), "offered: ring and lifebuoy with its time");
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, order.Id, areasOn: false).Rescues.Single() == order, "the lifebuoy stays with the order areas off");
        Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        model.UnderWay.Single(c => c.Order == order).SelectCommand.Execute(null);
        Ticks(model);
        OrderBrief b = model.Brief;
        Assert.True(b.Facts.Select(f => f.Label).SequenceEqual(new[] { "THEY LAST UNTIL", "REWARD", "IF NOT REACHED", "PROGRESS", "ENEMY LAST SEEN" }), string.Join(", ", b.Facts.Select(f => f.Label)));
        Assert.True(b.CrewsVisibility == Visibility.Visible && AdmiraltyList.KindTag(order.Kind) == model.UnderWay.Single(c => c.Order == order).Tag, "still the crews and its tag");
        sim.State.Now = sim.State.Now.AddHours(12.5);
        sim.Admiralty.Update(12.5);
        AdmiraltyViewModel after = Model(sim);
        Ticks(after);
        Assert.True(after.Past.Any(c => c.Order == order && c.Tag == "LOST"), "a LOST row under Recent");
        Assert.True(after.Brief.CrewsVisibility == Visibility.Collapsed, "and no crews block on anything else");
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, areasOn: true).Rescues.Count == 0, "gone from the map with the order");
    }
}
