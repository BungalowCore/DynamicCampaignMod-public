using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Contact;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework G8, G8a and G8b) The SEAL insertion's screens in the Admiralty window and on its
// papers, over the real East Asia 1985 and the real view models, off Korsakov (a coast made for the test, as Core.Tests' SealOrderTests): the offer's card and briefing in the tap's blocks,
// its naval message, the result paper per tier with the amber PART, the planner's live tile with no coming row left, its draft naming the staff's target, a planned one never handed down.
// ((Views 3, 4 and 6) And on the map, the contact screen and the watch: the ring and its plate's line per state, the dagger at the spot and the staff's target (both staying with the
// order areas off), the team's watch circle and its plate, the Intelligence window's cards naming the team; the contact screen with PLAY BATTLE and Break off alone (laid out by
// Noesis), and its briefing of the run in.)
internal static class SealScreensTests
{
    private sealed class Pictures : IAdmiraltyPictures, IPaperPictures, IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public bool HasReference(string unitIni) => true;
        public void OpenReference(string unitIni) { }
        public ImageSource Portrait(string file) => null;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => null;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Profile(string unitIni) => unitIni == null ? null : _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
        public ImageSource Paper() => _image;
        public ImageSource Emblem(string navyId) => _image;
        public object KindIcon(char kind, bool ours) => null;
    }

    private const string Blue = "blue", Red = "red";
    private static NavGrid _nav;

    private static BaseDefinition Korsakov(CampaignSim sim) => sim.State.Base("korsakov");

    // A war plan objective at Korsakov, the staff otherwise quiet, red's AI asleep; our side a lone Los Angeles 200 nm south of Korsakov and a frigate group in Yokosuka; a sea bed
    // with Korsakov's coast and nothing else.
    private static CampaignSim World()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.warPlan = new List<WarPlanEntry> { new WarPlanEntry { side = Blue, name = "Sakhalin", target = "korsakov", hours = 0, days = 30, points = 100, renown = 50, penalty = 10 } };
        definition.fogOfWar = false;
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
        CampaignState state = sim.State;
        state.NextAdmiraltyOrder = state.NextOperation = state.Now.AddDays(60);
        state.NextRescue = state.Now.AddDays(60);
        foreach (WarPlanEntry entry in definition.warPlan)
            state.WarPlanDealtWith.Add(entry.Key);
        GeoPoint k = state.Position(Korsakov(sim));
        sim.Battles.Seabed = new SeabedFiles(p => Seabed.Made(k, (lat, lon) => lat >= k.Lat ? (short)10 : (short)-60, _ => 0));
        sim.Admiralty.UseBakedSpots = false;
        state.TaskForces.RemoveAll(t => t.SideId == Blue);
        var group = new TaskForce { Id = state.NextId(), Name = "SUBRON 7", SideId = Blue, Nation = "US", Position = GeoPoint.Offset(k, 180, 200), SpeedKnots = 20 };
        group.Ships.Add(new Hull { Id = 7701, Name = "Omaha SSN-692", UnitIni = "usn_ssn_los_angeles" });
        state.TaskForces.Add(group);
        BaseDefinition yokosuka = state.Base("yokosuka");
        var frigates = new TaskForce { Id = state.NextId(), Name = "DESRON 15", SideId = Blue, Nation = "US", PortId = yokosuka.id, Position = state.Position(yokosuka), SpeedKnots = 20 };
        frigates.Ships.Add(new Hull { Id = 7801, Name = "Knox FF-1052", UnitIni = "usn_ff_knox" });
        state.TaskForces.Add(frigates);
        return sim;
    }

    private static TaskForce Sub(CampaignSim sim) => sim.State.TaskForces.First(t => t.Name == "SUBRON 7");

    private static AdmiraltyOrder Offered(CampaignSim sim)
    {
        AdmiraltyOrder order = sim.Admiralty.OfferSealInsertion(Blue);
        Assert.True(order != null, "(offered)");
        return order;
    }

    private static AdmiraltyOrder Underway(CampaignSim sim)
    {
        AdmiraltyOrder order = Offered(sim);
        Assert.True(sim.Admiralty.Accept(order) == null && order.Status == OrderStatus.Active, "(accepted)");
        return order;
    }

    // The boat 8 nm off the ring, her contact opened, the battle fought and applied as asked.
    private static void Fight(CampaignSim sim, AdmiraltyOrder order, bool teamAway, bool blown = false, bool sunk = false)
    {
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 8);
        Sub(sim).Route.Clear();
        Engagement engagement = sim.Admiralty.SealContact();
        Assert.True(engagement != null, "(its contact)");
        sim.State.PendingEngagement = engagement;
        var deployment = new Deployment();
        deployment.TaskForces.Add(Sub(sim));
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        engagement.Insertion.TeamAway = teamAway;
        engagement.Insertion.Blown = blown;
        sim.Battles.Apply(plan, new HashSet<string>(sunk ? engagement.Insertion.Boats : Enumerable.Empty<string>()), 0.5);
        sim.State.PendingEngagement = null;
    }

    private static AdmiraltyViewModel Model(CampaignSim sim) => new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });

    private static void Ticks(AdmiraltyViewModel model)
    {
        model.Refresh();
        model.Refresh();
    }

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    private static List<string> Texts(FrameworkElement paper) => Layout.Descendants(paper).OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();

    private static string Facts(OrderBrief b) => string.Join(" | ", b.Facts.Select(f => $"{f.Label}={f.Value}"));

    public static void TheOfferReadsAsDesigned()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        // The card: INSERTION in the offensive colour, off which base, the tie and the rule as chips, the reward points first.
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Tag == "INSERTION" && ColorOf(card.Accent) == Color.FromArgb(255, 0xE0, 0x70, 0x50) && card.Title == "Put a SEAL team ashore off Korsakov", $"{card.Tag}, {card.Title}");
        Assert.True(card.Situation == "Off Korsakov · up to 5 days", card.Situation);
        Assert.True(card.Chips.SequenceEqual(new[] { "War plan objective: Sakhalin", "A submarine alone, not a missile boat", "Played, never auto-resolved" }), string.Join("|", card.Chips));
        Assert.True(card.Reward == $"+{order.RewardPoints} points · +{order.RewardRenown} renown", card.Reward);

        // The briefing, in the tap's blocks: the target, why, what the team brings, who can reach it, how, the facts.
        card.SelectCommand.Execute(null);
        Ticks(model);
        OrderBrief b = model.Brief;
        Assert.True(b.ChartCaption == "Where the team goes in" && b.Text == order.Briefing && b.Kind.StartsWith("INSERTION · from "), $"{b.ChartCaption} / {b.Kind}");
        Assert.True(order.SiteName != null && b.EffectHead == "TARGET" && b.EffectVisibility == Visibility.Visible && b.Effect == $"{order.SiteName} ({order.SiteType}). {order.SiteEffect}", b.Effect);
        Assert.True(b.WhyVisibility == Visibility.Visible && b.Why == order.StrikeWhy, b.Why);
        Assert.True(b.TellsVisibility == Visibility.Visible && b.TellsHead == "WHAT THE TEAM BRINGS, FOR 3 DAYS" && b.Tells == Admiralty.SealTells, b.TellsHead);
        Assert.True(b.ReachVisibility == Visibility.Visible && b.Reach.Count == 1 && b.Reach[0].From == "SUBRON 7" && b.Reach[0].What == "Omaha SSN-692 at 20 kn"
                    && b.Reach[0].Distance.EndsWith(" h") && b.Reach[0].Distance.Contains(" nm · about "), $"{b.Reach.FirstOrDefault()?.What} / {b.Reach.FirstOrDefault()?.Distance}");
        Assert.True(b.HowVisibility == Visibility.Visible && b.How == Admiralty.SealHow && b.HowNote == Admiralty.SealHowNote, b.How);
        Assert.True(b.Facts.Select(f => f.Label).SequenceEqual(new[] { "DEADLINE", "REWARD", "IF FAILED", "OFFER OPEN UNTIL", "IF DECLINED", "NEXT INSERTION" }), Facts(b));
        Assert.True(b.Facts[0].Value == "up to 5 days once accepted" && b.Facts[1].Value == $"+{order.RewardPoints} points · +{order.RewardRenown} renown" && b.Facts[2].Value == $"−{order.PenaltyRenown} renown"
                    && b.Facts[4].Value == "no cost" && b.Facts[5].Value == "not for 7 days after this one ends", Facts(b));
        Assert.True(b.AnswerVisibility == Visibility.Visible, "Decline and ACCEPT, as every order");

        // Its naval message: the situation, the intent naming the target, the time, the reach, the rule, the target, the watch; its area the 12 nm ring.
        Briefing paper = OrderBriefing.Of(sim, order);
        List<string> Lines(string title) => paper.Sections.Single(s => s.Title == title).Lines;
        Assert.True(Lines("SITUATION").Contains(order.StrikeWhy) && Lines("SITUATION").Contains("A SEAL team can go in about 5 nm off the coast near Korsakov, unseen if the boat is."), string.Join(" | ", Lines("SITUATION")));
        Assert.True(Lines("MISSION").Contains($"Commander's intent: eyes ashore, and the {order.SiteName} out of the war for a while."), string.Join(" | ", Lines("MISSION")));
        List<string> execution = Lines("EXECUTION");
        Assert.True(execution[0].StartsWith("Time: up to 5 days") && execution.Any(l => l.StartsWith("Within reach: SUBRON 7, ")) && execution.Contains(Admiralty.SealRule)
                    && execution.Any(l => l.StartsWith($"Target: {order.SiteName}.")) && execution.Contains(Admiralty.SealTells), string.Join(" | ", execution));
        Assert.True(paper.Sections.Any(s => s.Title == "ADMINISTRATION") && AdmiraltyList.HasArea(order) && order.AreaNm == Admiralty.SealStartNm, "its terms, and its 12 nm ring on the chart");

        // Under way: the team's line on its row, the facts as any order's (no WHY, no NEXT INSERTION).
        Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
        Ticks(model);
        OrderCard row = model.UnderWay.Single(c => c.Order == order);
        Assert.True(row.Tag == "INSERTION" && row.Phase == "the team has not gone", $"{row.Tag} / {row.Phase}");
        Assert.True(b.WhyVisibility == Visibility.Collapsed && b.Facts.All(f => f.Label != "NEXT INSERTION") && b.Facts.Any(f => f.Label == "PROGRESS" && f.Value == "the team has not gone"), Facts(b));
    }

    public static void TheResultPaperPerTier()
    {
        // (One world a tier: each ends its one order.)
        (OrderOutcome Outcome, OutcomeViewModel Paper, AdmiraltyViewModel Model, AdmiraltyOrder Order, CampaignSim Sim) Ended(Action<CampaignSim, AdmiraltyOrder> end)
        {
            CampaignSim sim = World();
            AdmiraltyOrder order = Underway(sim);
            end(sim, order);
            OrderOutcome outcome = sim.State.Outcomes.Last(o => o.OrderId == order.Id);
            AdmiraltyViewModel model = Model(sim);
            Ticks(model);
            return (outcome, new OutcomeViewModel(sim, new Pictures(), outcome, () => { }, p => { }), model, order, sim);
        }

        // (The paper's lines as Core writes them: the window prints them in runs.)
        List<string> Lines((OrderOutcome Outcome, OutcomeViewModel Paper, AdmiraltyViewModel Model, AdmiraltyOrder Order, CampaignSim Sim) ended) =>
            OutcomePaper.Of(ended.Sim.State, ended.Outcome).Sections.SelectMany(s => s.Lines).ToList();

        var full = Ended((sim, o) => Fight(sim, o, teamAway: true));
        Assert.True(full.Paper.Heading == "ORDER CARRIED OUT" && full.Paper.Tone == "Good", $"{full.Paper.Heading} {full.Paper.Tone}");
        Assert.True(full.Paper.Paper != null && Texts(full.Paper.Paper).Contains("AREA OF THE ORDER"), "the paper laid out, its area pinned beside it");
        Assert.True(Lines(full).Any(t => t.StartsWith("Carried out. Omaha SSN-692 put the SEAL team ashore off Korsakov and got out.")), string.Join(" | ", Lines(full)));
        OrderCard done = full.Model.Past.Single(c => c.Order == full.Order);
        Assert.True(done.Tag == "DONE" && ColorOf(done.Accent) == Color.FromArgb(255, 0x8F, 0xD1, 0x8F), $"{done.Tag}");

        // The middle ending: its heading in the strained amber, PART in Recent.
        var part = Ended((sim, o) => Fight(sim, o, teamAway: true, sunk: true));
        Assert.True(part.Paper.Heading == "ORDER PARTLY CARRIED OUT" && part.Paper.Tone == "Warn", $"{part.Paper.Heading} {part.Paper.Tone}");
        List<string> texts = Lines(part);
        Assert.True(texts.Any(t => t.StartsWith("Carried out in part. The SEAL team went ashore off Korsakov, but Omaha SSN-692 was lost getting out.")) && texts.Contains("No pay: the boat was lost.")
                    && texts.Any(t => t.EndsWith("notes the price paid.")), string.Join(" | ", texts));
        OrderCard partRow = part.Model.Past.Single(c => c.Order == part.Order);
        Assert.True(partRow.Tag == "PART" && ColorOf(partRow.Accent) == Color.FromArgb(255, 0xD8, 0xA0, 0x3A), $"{partRow.Tag}");

        var blown = Ended((sim, o) => Fight(sim, o, teamAway: false, blown: true));
        Assert.True(blown.Paper.Heading == "ORDER FAILED" && blown.Paper.Tone == "Bad" && blown.Outcome.Why == "The run in off Korsakov was blown: the enemy found Omaha SSN-692 before the team could go.", blown.Outcome.Why);
        OrderCard failed = blown.Model.Past.Single(c => c.Order == blown.Order);
        Assert.True(failed.Tag == "FAILED" && ColorOf(failed.Accent) != Color.FromArgb(255, 0xD8, 0xA0, 0x3A), failed.Tag);

        var sunk = Ended((sim, o) => Fight(sim, o, teamAway: false, sunk: true));
        Assert.True(sunk.Paper.Heading == "ORDER FAILED" && sunk.Outcome.Why == "Omaha SSN-692 was lost off Korsakov before the team could go.", sunk.Outcome.Why);

        var late = Ended((sim, o) =>
        {
            sim.State.Now = sim.State.Now.AddHours(121);
            sim.Admiralty.Update(121);
        });
        Assert.True(late.Paper.Heading == "ORDER FAILED" && late.Outcome.Why.StartsWith("Time ran out at ") && late.Outcome.Why.EndsWith(" with the team not ashore."), late.Outcome.Why);
    }

    // The planner opened on the insertion's tile (Korsakov's coast surveyed, so that it is listed).
    private static (AdmiraltyViewModel Model, PlanCard Card, PlanTypeTile Tile) Planner(CampaignSim sim, bool survey = true)
    {
        if (survey)
            sim.Admiralty.SpotOf(Korsakov(sim), true);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        model.PlanSwitch.Command.Execute(null);
        PlanCard card = model.Planner;
        return (model, card, card.Types.Single(t => t.Template == OperationTemplate.SealInsertion));
    }

    public static void ThePlannerTileIsLiveAndTheComingRowIsGone()
    {
        var (_, card, tile) = Planner(World());
        Assert.True(tile.Name == "SEAL insertion · a team ashore" && tile.Count == "1 phase" && tile.Enabled, $"{tile.Name} / {tile.Count} / {tile.Enabled}");
        Assert.True(tile.Tip == "SEAL insertion · a team ashore: a submarine puts a team ashore off an enemy base, played as a battle; 3 days of eyes ashore and one target knocked out.", tile.Tip);
        Assert.True(card.Types.Last() == tile, "after Front support and Ivy Bells");
        Assert.True(card.Coming.Count == 0 && card.ComingVisibility == Visibility.Collapsed, $"no coming row ({card.Coming.Count})");

        // Off: "no coast in reach" with no coast surveyed; "not now" while the week after the last runs, Core's reason as its tooltip.
        var (_, _, none) = Planner(World(), survey: false);
        Assert.True(!none.Enabled && none.Count == "no coast in reach" && none.Tip == "No submarine of yours can reach an enemy coast with a spot off it in time.", $"{none.Count} / {none.Tip}");
        CampaignSim waiting = World();
        waiting.State.Seal.NextOffer = waiting.State.Now.AddDays(3);
        var (_, _, later) = Planner(waiting);
        Assert.True(!later.Enabled && later.Count == "not now" && later.Tip == waiting.Admiralty.SealPlanRefused() && later.Tip.StartsWith(Admiralty.SealNotNow), $"{later.Count} / {later.Tip}");
    }

    public static void ThePlannerDraftNamesTheStaffsTarget()
    {
        CampaignSim sim = World();
        var (model, card, tile) = Planner(sim);
        tile.Command.Execute(null);
        Assert.True(card.TargetHead == "TARGET · enemy bases with a spot off their coast, nearest your boats first, or click one on the chart", card.TargetHead);
        PlanTargetRow row = card.Targets.Single();
        Assert.True(row.Name == "Korsakov" && row.Note == $"  {BaseInspection.Kind(Korsakov(sim))}" && row.Note == "  port" && row.InTime == "1 submarine" && row.Distance.EndsWith(" nm") && row.Selected,
                    $"{row.Name}{row.Note} / {row.Distance} / {row.InTime}");

        PlanDraft draft = model.PlanningDraft;
        AdmiraltyOrder phase = draft.Phases.Single();
        Assert.True(card.Summary == "Put a SEAL team ashore off Korsakov." && card.Kind.StartsWith("OPERATION · SEAL insertion · "), $"{card.Summary} / {card.Kind}");
        Assert.True(phase.SiteName != null && card.StaffTargetVisibility == Visibility.Visible && card.StaffTarget == $"{phase.SiteName} ({phase.SiteType}). {phase.SiteEffect}", card.StaffTarget);
        PlanPhaseRow line = card.Phases.Single();
        Assert.True(card.PhasesHead == "PHASE" && line.Title == "Put a SEAL team ashore off Korsakov" && line.Note == " · played by you, a submarine alone", $"{card.PhasesHead}: {line.Title}{line.Note}");
        Assert.True(line.StepVisibility == Visibility.Visible && line.Value == "5 days" && line.PlaceVisibility == Visibility.Collapsed && row.PlaceVisibility != Visibility.Visible, "the time stepper, no Place on map");
        Assert.True(card.Deadline == "1 phase, up to 5 days in all" && card.Reward.StartsWith("+") && card.Reward.Contains(" points · +") && card.Reward.EndsWith(" renown · 3 days of eyes ashore"), card.Reward);
        Assert.True(card.Stakes == "One at a time, the next not for 7 days", card.Stakes);
        Assert.True(card.Estimate.StartsWith("1 of your submarines can be there in time (SUBRON 7, about ") && card.Estimate.EndsWith(" h); one is enough."), card.Estimate);

        // The base on the chart, picked as a land strike's: its pin the row's own click; the numbered ring off it.
        Assert.True(card.ChartTargets.Count == 1 && card.ChartTargets[0].Name == "Korsakov" && card.ChartTargets[0].Selected && card.ChartTargets[0].SelectCommand == row.SelectCommand, $"{card.ChartTargets.Count} pins");
        Assert.True(card.Areas.Count == 1 && card.Areas[0].Number == "1", "its ring, numbered");

        // Another type has no staff's target.
        card.Types.Single(t => t.Template == OperationTemplate.Barrier).Command.Execute(null);
        Assert.True(card.StaffTargetVisibility == Visibility.Collapsed && card.PhasesHead == "PHASES", "a barrier's draft");
    }

    // --- Views 3, 4 and 6: the map, the contact screen, the watch ---------------------------------------------------------------------------------------------------------

    public static void TheRingTargetAndSpotOnTheMap()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        // Offered: the 12 nm ring and its plate as an offensive order's, the line "no boat near yet" (she is 200 nm off), the spot and the staff's target.
        AdmiraltyMarks marks = AdmiraltyMarks.Of(sim.Admiralty, 0, true);
        AreaMark ring = marks.Areas.Single(m => m.Order == order);
        Assert.True(ring.Colour == AdmiraltyMarks.Offensive && ring.Title == "Put a SEAL team ashore off Korsakov" && order.AreaNm == 12 && order.Area.Equals(order.SealRing), ring.Title);
        Assert.True(ring.Progress == sim.Admiralty.SealLine(order) && ring.Progress.EndsWith(" left · no boat near yet"), ring.Progress);
        Assert.True(marks.Seals.Single() == order && order.SiteName != null && !order.SealSiteAt.Equals(default(GeoPoint)) && !marks.Sites.Contains(order), "the spot and its target, not a strike's site");
        Assert.True(LandSites.SealDaggerGlyph == "M12 3 L14.6 13 H9.4 Z M7.5 13.6 H16.5 M12 14 V21" && Geometry.Parse(LandSites.SealDaggerGlyph) != null, "the dagger, parsed as the layer parses it");
        Assert.True(LandSites.Glyph(order.StrikeTarget) != null, "the target drawn with its kind's own glyph");

        // A boat coming: her distance and the time left.
        Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 30);
        string coming = AdmiraltyMarks.Of(sim.Admiralty, 0, true).Areas.Single(m => m.Order == order).Progress;
        Assert.True(coming.StartsWith("SUBRON 7 30 nm off · ") && coming.EndsWith(" left"), coming);
        // Stood off (a break-off, a battle left before the team went).
        order.SealStoodOff = true;
        string stood = AdmiraltyMarks.Of(sim.Admiralty, 0, true).Areas.Single(m => m.Order == order).Progress;
        Assert.True(stood.EndsWith(" left · the team has not gone"), stood);

        // With the order areas off the ring and plate go; the spot and the target stay.
        AdmiraltyMarks off = AdmiraltyMarks.Of(sim.Admiralty, 0, false);
        Assert.True(off.Areas.Count == 0 && off.Seals.Single() == order, "the two discs stay with the areas off");

        // Ended: all of it gone (the team watching is the watch's own mark).
        order.SealStoodOff = false;
        Fight(sim, order, teamAway: false, blown: true);
        AdmiraltyMarks ended = AdmiraltyMarks.Of(sim.Admiralty, 0, true);
        Assert.True(order.Status == OrderStatus.Failed && ended.Seals.Count == 0 && ended.Areas.All(m => m.Order != order) && ended.Watch == null, "gone when it ends");
    }

    public static void TheWatchCircleWhileTheTeamWatches()
    {
        CampaignSim sim = World();
        sim.State.Definition.fogOfWar = true;
        AdmiraltyOrder order = Underway(sim);
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, true).Watch == null, "no watch before the team goes");
        Fight(sim, order, teamAway: true);
        CampaignState state = sim.State;
        // The circle: 100 nm round the spot, its plate's two lines; the order's own marks gone, its dagger drawn with the watch.
        WatchMark watch = AdmiraltyMarks.Of(sim.Admiralty, 0, true).Watch;
        Assert.True(watch != null && watch.At.Equals(order.SealRing) && watch.Nm == 100 && watch.OrderId == order.Id && watch.Until == state.Seal.ReconUntil, "the watch round the spot");
        Assert.True(watch.Title == "SEAL team ashore" && watch.Line == $"watching until {TimeText.At(state.Seal.ReconUntil)}", $"{watch.Title} / {watch.Line}");
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, false).Watch != null, "not an order area: it stays with them off");

        // The Intelligence window's cards: the team's words, also with the boat still near enough for "our forces close by".
        Assert.True(GeoPoint.DistanceNm(Sub(sim).Position, state.Position(Korsakov(sim))) <= Invasions.LookNm, "(the boat within the land look's reach)");
        sim.Invasions.LookAtBases(Blue);
        IntelBoard.BaseLine korsakov = IntelBoard.Bases(sim).Single(l => l.Key == "korsakov");
        foreach (string part in new[] { "Ships in port", "Aircraft", "Land units", "Radar sites" })
            Assert.True(korsakov.Parts.Single(p => p.Name == part).Source == "the SEAL team ashore", $"{part}: {korsakov.Parts.Single(p => p.Name == part).Source}");

        // Gone when the watch ends.
        state.Now = state.Seal.ReconUntil.AddMinutes(1);
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, true).Watch == null, "gone after the 3 days");
    }

    // The boat 8 nm off the ring, her contact waiting; the contact screen on it (Auto-resolve and Play recorded).
    private static (CampaignSim Sim, AdmiraltyOrder Order, Engagement Engagement, DeploymentViewModel Model, List<BattlePlan> Resolved) ContactScreen()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 8);
        Sub(sim).Route.Clear();
        // (Our frigates out of port close by: not on the screen.)
        TaskForce frigates = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        frigates.PortId = null;
        frigates.Position = GeoPoint.Offset(order.SealRing, 180, 40);
        Engagement engagement = sim.Admiralty.SealContact();
        Assert.True(engagement != null, "(its contact)");
        sim.State.PendingEngagement = engagement;
        var resolved = new List<BattlePlan>();
        var pictures = new Pictures();
        var model = new DeploymentViewModel(sim, engagement, pictures, pictures, new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red),
                                            (plan, title) => { }, resolved.Add, g => { }, t => { });
        return (sim, order, engagement, model, resolved);
    }

    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string Xaml(string file)
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read(file), Read);
    }

    public static void TheContactScreenHasOnlyPlayAndBreakOff()
    {
        var (sim, order, engagement, model, resolved) = ContactScreen();
        Assert.True(model.WindowTitle == "Battle · SEAL insertion off Korsakov", model.WindowTitle);
        Assert.True(model.Groups.Count == 1 && model.Groups[0].Mover == Sub(sim), $"the boat's group alone on the Deploy tab ({model.Groups.Count})");
        Assert.True(model.JoinNote == "only the boat that carries the team", $"beside Our groups, not the join range ({model.JoinNote})");
        // ((1.0.1, a player: the boat dragged inside the ring) She starts where she is: no zone, a drag moves nothing.)
        GeoPoint before = model.Groups[0].Position;
        model.MoveGroup(model.Groups[0], order.SealRing);
        Assert.True(model.Groups[0].ZoneNm == 0 && GeoPoint.DistanceNm(model.Groups[0].Position, before) < 1e-6, $"not moved ({model.Groups[0].ZoneNm} nm zone)");
        // No air of ours either: a ready squadron at a field of ours within the air join range (the nearest other base, made ours) is not offered.
        GeoPoint ring = order.SealRing;
        BaseDefinition near = sim.State.Definition.bases.Where(b => b.id != "korsakov")
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), ring)).First();
        sim.State.SetOwner(near.id, Blue);
        Assert.True(GeoPoint.DistanceNm(sim.State.Position(near), engagement.Point) <= engagement.Ranges.AirJoinNm, $"(our field {near.id} within the air join range)");
        var squadron = new Squadron { Id = sim.State.NextId(), Name = "Test Eagles", SideId = Blue, BaseId = near.id };
        for (int i = 0; i < 4; i++)
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_f-15c", Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(squadron);
        Insertion insertion = engagement.Insertion;
        engagement.Insertion = null;
        Assert.True(sim.Battles.AirfieldsInReach(engagement, Blue).Any(a => a.Squadron == squadron), "(offered in any other contact)");
        engagement.Insertion = insertion;
        var withField = new DeploymentViewModel(sim, engagement, new Pictures(), new Pictures(), new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red),
                                                (plan, title) => { }, p => { }, g => { }, t => { });
        Assert.True(withField.Airfields.Count == 0, $"no airfield of ours in an insertion ({withField.Airfields.Count})");
        sim.State.Squadrons.Remove(squadron);
        Assert.True(model.LeaveVisibility == Visibility.Collapsed && !model.Commanders, "no Leave to commander, no Stay out: PLAY BATTLE the sand default");
        Assert.True(model.AvoidText == "Break off" && model.AvoidVisibility == Visibility.Visible, model.AvoidText);
        foreach (var tab in model.Tabs.Items)
        {
            tab.Command.Execute(null);
            Assert.True(model.AutoResolveVisibility == Visibility.Collapsed, $"no Auto-resolve on {tab.Name}");
        }
        engagement.AvoidFailed = true;
        Assert.True(model.AvoidVisibility == Visibility.Visible, "Break off has no roll to fail");
        engagement.AvoidFailed = false;
        // (The refusal stays as a guard.)
        model.AutoResolveCommand.Execute(null);
        Assert.True(resolved.Count == 0 && model.Message.Contains("never auto-resolved"), model.Message);

        // Laid out by Noesis on the Deploy tab: PLAY BATTLE in sand and Break off; no Auto-resolve, no Leave.
        var root = (FrameworkElement)GUI.ParseXaml(Xaml("DeploymentScene.xaml"));
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize(1920, 1080);
        double time = 0;
        model.Tabs.Items[1].Command.Execute(null);
        Layout.Settle(view, root, ref time);
        List<Button> shown = Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).ToList();
        Assert.True(!shown.Any(b => b.Command == model.AutoResolveCommand) && !shown.Any(b => b.Command == model.LeaveCommand), "Auto-resolve and Leave not drawn");
        Assert.True(shown.Single(b => b.Command == model.AvoidCommand).Content as string == "Break off", "Break off drawn");
        Button play = shown.Single(b => b.Command == model.PlayCommand);
        Assert.True((string)play.Content == "PLAY BATTLE" && play.FontWeight == FontWeight.Bold, $"PLAY BATTLE the sand main button ({play.FontWeight})");

        // Break off: no battle, the order open, she must go out and back.
        model.AvoidCommand.Execute(null);
        Assert.True(sim.State.PendingEngagement == null && order.Status == OrderStatus.Active && order.SealStoodOff, "broken off, the order open");
    }

    public static void TheInsertionsBriefingSaysTheRunIn()
    {
        var (sim, order, engagement, model, _) = ContactScreen();
        Briefing paper = ContactBriefing.Of(sim, engagement);
        Assert.True(paper.Subject == "OPORDER - SEAL INSERTION OFF KORSAKOV", paper.Subject);
        Assert.True(paper.Sections.Select(s => s.Title).SequenceEqual(new[] { "SITUATION", "MISSION", "EXECUTION", "ENEMY FORCES" }), string.Join("|", paper.Sections.Select(s => s.Title)));
        List<string> Lines(string title) => paper.Sections.Single(s => s.Title == title).Lines;
        Assert.True(Lines("SITUATION")[0] == "The SEAL team is aboard Omaha SSN-692, 8 nm from the spot off Korsakov.", Lines("SITUATION")[0]);
        Assert.True(Lines("SITUATION")[1].StartsWith("Expect the local patrol craft on the way in, anything of theirs at sea within 100 nm, and Korsakov's radars and batteries."), Lines("SITUATION")[1]);
        double seaward = Math.Max(1, Math.Round(GeoPoint.DistanceNm(engagement.Insertion.Ring, engagement.Insertion.WayOut)));
        Assert.True(Lines("MISSION").Single() == $"Hold in the ring marked TEAM GOES HERE for 5 minutes until the team is away, then get out to the ring marked WAY OUT, {seaward:0} nm to seaward.",
                    Lines("MISSION").Single());
        Assert.True(Lines("EXECUTION").SequenceEqual(new[] { "Found before the team goes: the order fails.", $"Leave before the team goes: nothing lost, the order stays open until {TimeText.At(order.Deadline)}." }),
                    string.Join(" | ", Lines("EXECUTION")));
        Assert.True(Lines("ENEMY FORCES").Count > 0 && !paper.Sections.SelectMany(s => s.Lines).Any(l => l.StartsWith("Aircraft ready") || l.StartsWith("Within reach to join")), "the enemy as known; nothing of ours joining");
        Assert.True(model.Paper != null, "laid out on the screen's paper");
        Assert.True(engagement.Announcement.StartsWith("SEAL insertion: Omaha SSN-692 is 8 nm off the spot near Korsakov."), engagement.Announcement);
    }

    public static void APlannedInsertionCannotBeHanded()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        // (The command's sectors built, so that there is a commander under him to hand an operation to.)
        state.Seal.NextLook = state.Now.AddDays(60);
        for (int i = 0; i < 4; i++)
            sim.Advance(state.Now.AddMinutes(4));
        Assert.True(sim.Admiralty.CanHandDown(new AdmiraltyOperation { Status = OrderStatus.Active, SideId = Blue, Template = OperationTemplate.Barrier }), "(an operation of another type could be handed down)");
        sim.Admiralty.SpotOf(Korsakov(sim), true);
        PlanResult issued = sim.Admiralty.Issue(sim.Admiralty.Draft(OperationTemplate.SealInsertion, sim.Admiralty.PlanTargets(OperationTemplate.SealInsertion).Single()));
        Assert.True(issued.Done, issued.Text);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.UnderWay.Single(c => c.Operation == issued.Operation);
        card.SelectCommand.Execute(null);
        Ticks(model);
        OrderBrief b = model.Brief;
        Assert.True(b.HandVisibility == Visibility.Collapsed, "HAND TO COMMANDER not offered: it is played by him");
        Assert.True(b.ChangesVisibility == Visibility.Visible && b.Kind == "OPERATION · SEAL insertion · your plan, under way" && b.EffectHead == "TARGET" && b.TellsVisibility == Visibility.Visible,
                    $"the rest as any planned order under way: {b.Kind}");
    }
}
