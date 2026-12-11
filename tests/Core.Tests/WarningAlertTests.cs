using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P7, package D, warnings and intelligence, rules 5 and 9: an alert line and the Intelligence
// screen) The warning as an alert, and the stop: a graded report with IntelReport.Warning set is told as an alert line in view
// 2's words ("Warning, C3: ...", "Landing warning, B2: ...", "Landing imminent, B2: ..."), flagged SideMessage.IntelWarning; it pauses by his
// Alerts box, always stops a fast-forward (FastForwardStop.IntelWarning, no switch), has its own PAUSED line, Last stops kind and away report
// headline, and its FLASH line; one stop a message (a port's imminent landing as BaseThreatened; the Admiralty's offer right after a landing
// warning stops no run again); in Career the place the report names decides (outside his command: a routine line, no alert, no stop).
internal static class WarningAlertTests
{
    private const string Blue = "blue", Red = "red";

    // Every switch off: only what always stops.
    private static FastForwardStops NoStops() => new FastForwardStops { ImportantBattle = false, Admiralty = false, BaseThreatened = false, CommanderNeedsOrders = false };

    private static BaseDefinition B(CampaignSim sim, string id) => sim.State.Base(id);

    // A C3 report of a peak in the Sea of Japan, at Sasebo's point.
    private static IntelReport Peak(CampaignSim sim, GeoPoint? area = null, string place = "Sea of Japan") => new IntelReport
    {
        SideId = Blue, AboutSideId = Red, At = sim.State.Now, Reliability = 2, Credibility = 3, Source = "SIGINT", Kind = ReportKind.Intention,
        Warning = WarningKind.Peak, Place = place, Area = area ?? sim.State.Position(B(sim, "sasebo")),
        Text = $"Signals intercept: enemy forces are massing against our ships in the {place}, expected within about 12 hours.",
    };

    // A B2 landing report: at a port (baseId) or a beach (place, area), made ready (stage 2) or imminent (3).
    private static IntelReport Landing(CampaignSim sim, int stage, string baseId, string place = null, GeoPoint? area = null)
    {
        string name = baseId != null ? B(sim, baseId).name : place;
        return new IntelReport
        {
            SideId = Blue, AboutSideId = Red, At = sim.State.Now, Reliability = 1, Credibility = 2, Source = "HUMINT", Kind = ReportKind.Intention,
            Warning = WarningKind.Landing, LandingStage = stage, BaseId = baseId, Place = baseId == null ? place : null,
            Area = area ?? (baseId != null ? sim.State.Position(B(sim, baseId)) : (GeoPoint?)null), AreaNm = 120,
            Text = stage >= 3 ? $"Agent report: landing imminent. A landing at {name} is expected within about 6 hours."
                : $"Agent report: landing warning. The enemy is preparing a landing against {name}, expected within about 20 hours.",
        };
    }

    private static SideMessage Kept(CampaignSim sim, IntelReport report)
    {
        int before = sim.State.Feed.Count;
        sim.GradedReports.Keep(report);
        Assert.True(sim.State.Feed.Count == before + 1, $"one line told ({sim.State.Feed.Count - before})");
        return sim.State.Feed.Last();
    }

    // A fast-forward to a date six hours on, the report kept in its first step.
    private static FastForward RunWith(CampaignSim sim, IntelReport report, FastForwardStops stops)
    {
        FastForward run = FastForward.Start(sim, stops, FastForwardTarget.Date, sim.State.Now.AddHours(6), 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        if (report != null)
            sim.GradedReports.Keep(report);
        run.Run(0, null, 2000);
        return run;
    }

    public static void AWarningIsAnAlertInItsOwnWords()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideMessage peak = Kept(sim, Peak(sim));
        Assert.True(peak.Text == "Warning, C3: enemy forces are massing against our ships in the Sea of Japan, expected within about 12 hours."
                    && peak.Kind == MessageKind.Contact && peak.Level == MessageLevel.Alert && peak.IntelWarning && peak.IntelReport != 0, $"the peak: {peak.Text} ({peak.Kind}, {peak.Level})");
        // The FLASH line: grade, source words, first sentence.
        Flash(sim, peak, "C3 · Signals intercept: enemy forces are massing against our ships in the Sea of Japan, expected within about 12 hours");
        SideMessage ready = Kept(sim, Landing(sim, 2, "sasebo"));
        Assert.True(ready.Text == "Landing warning, B2: the enemy is preparing a landing against Sasebo, expected within about 20 hours."
                    && ready.Kind == MessageKind.Landing && ready.Level == MessageLevel.Alert && ready.IntelWarning, $"made ready: {ready.Text}");
        SideMessage imminent = Kept(sim, Landing(sim, 3, "sasebo"));
        Assert.True(imminent.Text == "Landing imminent, B2: a landing at Sasebo is expected within about 6 hours." && imminent.Kind == MessageKind.Landing, $"imminent: {imminent.Text}");
        Assert.True(IntelWarnings.Flash(sim.State, ready) == "B2 · Agent report: the enemy is preparing a landing against Sasebo, expected within about 20 hours", IntelWarnings.Flash(sim.State, ready));
        // Saved: the flag and the report's id cross a save.
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 13, 12, 0, 0),
            CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        SideMessage again = loaded.Feed.First(m => m.Text == peak.Text);
        Assert.True(again.IntelWarning && again.IntelReport == peak.IntelReport && IntelWarnings.ReportOf(loaded, again)?.Warning == WarningKind.Peak, "the flag and its report kept");
        Assert.True(TopBarView.Of(loaded, sim.Catalog, new List<TopBarView.Inbound>())?.Message?.IntelWarning == true, "still on the FLASH line after the reload");
    }

    private static void Flash(CampaignSim sim, SideMessage warning, string expected)
    {
        TopBarView.Flash flash = TopBarView.Of(sim.State, sim.Catalog, new List<TopBarView.Inbound>());
        Assert.True(flash != null && flash.Message == warning && flash.Text == expected, $"FLASH: {flash?.Text}");
    }

    public static void AWarningStopsTheFastForward()
    {
        CampaignSim sim = TestWorld.NewSim();
        Assert.True(NoStops().Stops(FastForwardStop.IntelWarning) && FastForwardStops.Always(FastForwardStop.IntelWarning), "always, every switch off");
        FastForward run = RunWith(sim, Peak(sim), NoStops());
        Assert.True(run.Record.Stop == FastForwardStop.IntelWarning && run.Record.StopText.StartsWith("Warning, C3: enemy forces are massing"),
                    $"stopped on the warning: {run.Record.Stop} ({run.Record.StopText})");
        Assert.True(run.Record.Ended <= run.Record.Started.AddMinutes(5), "in the step it was told");
        AwayReport away = AwayReport.Of(sim, run.Record);
        Assert.True(away.StopHeadline == "ENEMY WARNING" && away.StopSeverity == AwayReport.Severity.Warning, $"the away report: {away.StopHeadline} ({away.StopSeverity})");
        // A landing made ready, every switch on: the warning's own stop.
        CampaignSim sim2 = TestWorld.NewSim();
        run = RunWith(sim2, Landing(sim2, 2, "sasebo"), new FastForwardStops());
        Assert.True(run.Record.Stop == FastForwardStop.IntelWarning, $"made ready: {run.Record.Stop}");
    }

    public static void AWarningPausesByTheAlertsBox()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideMessage peak = Kept(sim, Peak(sim)), ready = Kept(sim, Landing(sim, 2, "sasebo"));
        var off = new PauseChoices { Alerts = false };
        Assert.True(!off.Pauses(peak) && !off.Pauses(ready), "Alerts off: no pause, a peak's (kind Contact) neither");
        Assert.True(new PauseChoices().Pauses(peak) && new PauseChoices().Pauses(ready), "Alerts on: it pauses");
        Assert.True(off.Pauses(new SideMessage { Kind = MessageKind.Contact, Level = MessageLevel.Alert, Text = "Contact." }), "a contact still always pauses");
    }

    public static void AWarningKeepsItsPausedLine()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideMessage peak = Kept(sim, Peak(sim));
        Assert.True(IntelWarnings.Paused(peak) == "An enemy warning paused the clock: see Intelligence.", IntelWarnings.Paused(peak));
        var landing = new SideMessage { Kind = MessageKind.Landing, Level = MessageLevel.Alert, Text = "An enemy landing at Sasebo." };
        Assert.True(IntelWarnings.Paused(landing) == landing.Text, "any other: its text");
        // Not taken as a contact: the first alert among those that paused it.
        Assert.True(LastStops.PausedFor(new[] { landing, peak }, m => true) == landing, "a peak's warning is no contact first");
        var contact = new SideMessage { Kind = MessageKind.Contact, Level = MessageLevel.Alert, Text = "Contact." };
        Assert.True(LastStops.PausedFor(new[] { peak, contact }, m => true) == contact, "a real contact still first");
    }

    public static void AWarningIsItsOwnLastStopsKind()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideMessage peak = Kept(sim, Peak(sim)), beach = Kept(sim, Landing(sim, 2, null, "Hakata Bay", new GeoPoint(33.65, 130.33)));
        Assert.True(LastStops.KindOf(FastForwardStop.IntelWarning) == LastStops.Warning && LastStops.KindOf(peak) == LastStops.Warning && LastStops.KindOf(beach) == LastStops.Warning,
                    $"its own kind ({LastStops.KindOf(peak)})");
        Assert.True(LastStops.Name(LastStops.Warning) == "An enemy warning" && LastStops.Name(LastStops.Raids) == "Raids inbound", "named");
        Assert.True(!StandingOrders.Events.Any(e => e.Key == LastStops.Warning), "no row of the table: no tick box");
        ClockStop paused = LastStops.RecordPaused(sim.State, peak);
        Assert.True(paused.Kind == LastStops.Warning && paused.Text == "Enemy forces are massing against our ships in the Sea of Japan." && LastStops.How(paused) == "paused the clock",
                    $"paused: {paused.Kind} {paused.Text}");
        // Stopped a fast-forward: the same line.
        CampaignSim sim2 = TestWorld.NewSim();
        FastForward run = RunWith(sim2, Peak(sim2), NoStops());
        ClockStop stopped = sim2.State.LastStops.Last();
        Assert.True(run.Record.Stop == FastForwardStop.IntelWarning && stopped.Kind == LastStops.Warning && stopped.FastForward
                    && stopped.Text == "Enemy forces are massing against our ships in the Sea of Japan." && LastStops.How(stopped) == "stopped a fast-forward", $"stopped: {stopped.Kind} {stopped.Text}");
        Assert.True(IntelWarnings.StopLine(beach) == "The enemy is preparing a landing against Hakata Bay.", IntelWarnings.StopLine(beach));
    }

    // (Rewritten to the new rule (was TheImminentPortLandingStopsAsBaseThreatenedOnly, which ran past it with "a base
    // threatened" unticked): a port's imminent landing is a warning, so it ALWAYS stops a fast-forward; one stop per message only decides the
    // kind it is filed under, "a base threatened", with its switch on or off.)
    public static void TheImminentPortLandingAlwaysStopsFiledAsBaseThreatened()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideMessage imminent = Kept(sim, Landing(sim, 3, "sasebo"));
        Assert.True(imminent.Stop == FastForwardStop.BaseThreatened && imminent.IntelWarning && imminent.Level == MessageLevel.Alert, $"a port's imminent: {imminent.Stop}");
        Assert.True(LastStops.KindOf(imminent) == LastStops.BaseThreatened, "filed as a base threatened");
        CampaignSim on = TestWorld.NewSim();
        FastForward run = RunWith(on, Landing(on, 3, "sasebo"), new FastForwardStops());
        Assert.True(run.Record.Stop == FastForwardStop.BaseThreatened, $"its switch on: base threatened ({run.Record.Stop})");
        CampaignSim off = TestWorld.NewSim();
        run = RunWith(off, Landing(off, 3, "sasebo"), NoStops());
        Assert.True(run.Record.Stop == FastForwardStop.BaseThreatened && run.Record.Ended <= run.Record.Started.AddMinutes(5),
                    $"its switch off: it stops all the same, in its step, filed as a base threatened ({run.Record.Stop})");
        ClockStop stopped = off.State.LastStops.Last();
        Assert.True(stopped.Kind == LastStops.BaseThreatened && stopped.FastForward && off.State.LastStops.Count(s => s.FastForward) == 1, $"one stop, its kind {stopped.Kind}");
    }

    // (A warning and an important battle in one step: the battle is the stop's reason (he is wanted there), the warning
    // kept in the record; still before the Admiralty.)
    public static void ABattleInTheWarningsStepComesFirst()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, new FastForwardStops(), FastForwardTarget.Date, sim.State.Now.AddMinutes(10), 0, out string refused);
        Assert.True(run != null, refused);
        sim.GradedReports.Keep(Peak(sim));
        sim.State.Tell(Blue, "Battle off Sasebo: an important battle.", MessageKind.Battle, MessageLevel.Alert, null, 0).Stops(FastForwardStop.ImportantBattle);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.ImportantBattle && run.Record.Messages.Any(m => m.IntelWarning), $"the battle first, the warning kept ({run.Record.Stop})");
        // Its switch off: the warning stops.
        CampaignSim sim2 = TestWorld.NewSim();
        run = FastForward.Start(sim2, NoStops(), FastForwardTarget.Date, sim2.State.Now.AddMinutes(10), 0, out refused);
        sim2.GradedReports.Keep(Peak(sim2));
        sim2.State.Tell(Blue, "Battle off Sasebo: an important battle.", MessageKind.Battle, MessageLevel.Alert, null, 0).Stops(FastForwardStop.ImportantBattle);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.IntelWarning, $"the battle's switch off: the warning ({run.Record.Stop})");
    }

    public static void ABeachImminentStopsAsAWarning()
    {
        CampaignSim sim = TestWorld.NewSim();
        SideMessage beach = Kept(sim, Landing(sim, 3, null, "Hakata Bay", new GeoPoint(33.65, 130.33)));
        Assert.True(beach.Stop == FastForwardStop.IntelWarning && beach.Text == "Landing imminent, B2: a landing at Hakata Bay is expected within about 6 hours.", $"{beach.Stop}: {beach.Text}");
        FastForward run = RunWith(sim, Landing(sim, 3, null, "Hakata Bay", new GeoPoint(33.65, 130.33)), NoStops());
        Assert.True(run.Record.Stop == FastForwardStop.IntelWarning, $"it stops as a warning: {run.Record.Stop}");
        Assert.True(Kept(sim, Landing(sim, 2, "sasebo")).Stop == FastForwardStop.IntelWarning, "a port's made-ready warning too");
    }

    // Career: the sector post that holds Sasebo (Home) and another sector's post (Away), which holds neither Sasebo nor Home's sea area.
    private static (CampaignSim Sim, CommandNode Home, CommandNode Away) CareerPosts()
    {
        // (AlliedAiTests' world: the East Asia campaign's fleets, sectors and their raster on the test campaign.)
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = pacific.fleets;
            c.sectors = pacific.sectors;
        });
        sim.State.Sectors = SectorMap.For(pacific);
        sim.State.Command.Sync(sim.State);
        sim.State.Mode = CampaignMode.Career;
        CommandTree tree = sim.State.Command;
        List<CommandNode> sectors = tree.Fleets.SelectMany(f => tree.SectorsOf(f)).OrderBy(n => n.Id).ToList();
        CommandNode home = sectors.FirstOrDefault(s =>
        {
            tree.PlayerNodeId = s.Id;
            return Career.CommandsBase(sim.State, "sasebo");
        });
        CommandNode away = sectors.FirstOrDefault(s =>
        {
            tree.PlayerNodeId = s.Id;
            return !Career.CommandsBase(sim.State, "sasebo") && s.Id != home?.Id;
        });
        Assert.True(home != null && away != null, $"(a sector post holding Sasebo and another; {sectors.Count} sectors)");
        tree.PlayerNodeId = home.Id;
        return (sim, home, away);
    }

    // A point at sea in that sector (one off Sasebo for its own).
    private static GeoPoint? SeaIn(CampaignSim sim, CommandNode sector)
    {
        GeoPoint sasebo = sim.State.Position(B(sim, "sasebo"));
        for (int nm = 10; nm <= 600; nm += 10)
            for (int bearing = 0; bearing < 360; bearing += 30)
            {
                GeoPoint at = GeoPoint.Offset(sasebo, bearing, nm);
                if (sim.State.Command.SectorAt(sim.State, at)?.Id == sector.Id)
                    return at;
            }
        return null;
    }

    public static void TheCareerAlertFollowsTheNamedPlace()
    {
        var (sim, home, away) = CareerPosts();
        CommandTree tree = sim.State.Command;
        GeoPoint? homeSea = SeaIn(sim, home);
        Assert.True(homeSea != null, "(a sea point in his sector)");
        GeoPoint beach = GeoPoint.Offset(sim.State.Position(B(sim, "sasebo")), 270, 3);
        Assert.True(IntelWarnings.NearestPortOfHis(sim.State, beach)?.id == "sasebo", $"(the beach's nearest port: {IntelWarnings.NearestPortOfHis(sim.State, beach)?.id})");
        // Inside his command: the alerts.
        Assert.True(Kept(sim, Landing(sim, 2, "sasebo")).IntelWarning && Kept(sim, Peak(sim, homeSea)).IntelWarning && Kept(sim, Landing(sim, 2, null, "a beach", beach)).IntelWarning,
                    "inside: alerts (a port, his sector's sea, a beach by his port)");
        // Another post: outside, by the place named, a routine line, no alert, no stop.
        tree.PlayerNodeId = away.Id;
        SideMessage port = Kept(sim, Landing(sim, 2, "sasebo"));
        Assert.True(port.Level == MessageLevel.Routine && !port.IntelWarning && port.Stop == FastForwardStop.None
                    && port.Text == "Outside your command: intelligence warns of an enemy landing against Sasebo (B2).", $"a port outside: {port.Text} ({port.Level}, {port.Stop})");
        SideMessage imminent = Kept(sim, Landing(sim, 3, "sasebo"));
        Assert.True(imminent.Level == MessageLevel.Routine && imminent.Stop == FastForwardStop.None
                    && imminent.Text == "Outside your command: intelligence warns of an enemy landing imminent at Sasebo (B2).", imminent.Text);
        SideMessage peak = Kept(sim, Peak(sim, homeSea, "East China Sea"));
        Assert.True(peak.Level == MessageLevel.Routine && peak.Stop == FastForwardStop.None && peak.Kind == MessageKind.Contact
                    && peak.Text == "Outside your command: intelligence warns of enemy forces massing in the East China Sea (C3).", $"a sea area outside: {peak.Text}");
        Assert.True(Kept(sim, Landing(sim, 2, null, "a beach", beach)).Level == MessageLevel.Routine, "a beach by a port outside: routine");
        // Stopped by none: a fast-forward runs past it.
        FastForward run = RunWith(sim, Landing(sim, 2, "sasebo"), NoStops());
        Assert.True(run.Record.Stop != FastForwardStop.IntelWarning, $"no stop outside ({run.Record.Stop})");
        // A wrong report decides by its wrong place: in Theatre Commander everything is his, a port not his included.
        CampaignSim theatre = TestWorld.NewSim();
        BaseDefinition theirs = theatre.State.Definition.bases.First(b => theatre.State.OwnerOf(b.id) == Red);
        Assert.True(Kept(theatre, Landing(theatre, 2, theirs.id)).IntelWarning, "Theatre Commander: always the alert");
    }

    public static void AnOrdinaryReportStillDoesNotStop()
    {
        CampaignSim sim = TestWorld.NewSim();
        var ordinary = new IntelReport
        {
            SideId = Blue, AboutSideId = Red, At = sim.State.Now, Reliability = 0, Credibility = 1, Source = "SIGINT", Kind = ReportKind.BaseActivity, Notice = true,
            Text = "Signals intercept: ships are gathering at Vladivostok.",
        };
        SideMessage told = Kept(sim, ordinary);
        Assert.True(!told.IntelWarning && told.Level == MessageLevel.Notice && told.Stop == FastForwardStop.None && told.Text.StartsWith("Intelligence report A1 (signals intercept)"),
                    $"as before: {told.Text} ({told.Level})");
        // The old landing stages (an opening's, an older save's) keep their words and stop: no warning flag.
        IntelReport old = Landing(sim, 2, "sasebo");
        old.Warning = WarningKind.None;
        SideMessage oldTold = Kept(sim, old);
        Assert.True(!oldTold.IntelWarning && oldTold.Text.StartsWith("Intelligence report B2 (agent report): landing warning.") && oldTold.Stop == FastForwardStop.None, oldTold.Text);
        CampaignSim sim2 = TestWorld.NewSim();
        FastForward run = RunWith(sim2, new IntelReport
        {
            SideId = Blue, AboutSideId = Red, At = sim2.State.Now, Reliability = 0, Credibility = 1, Source = "SIGINT", Kind = ReportKind.BaseActivity, Notice = true,
            Text = "Signals intercept: ships are gathering at Vladivostok.",
        }, NoStops());
        Assert.True(run.Record.Stop != FastForwardStop.IntelWarning, $"no stop ({run.Record.Stop})");
        // The AI side's reports are only stored.
        int feed = sim.State.Feed.Count, messages = sim.State.Messages.Count;
        IntelReport theirs = Peak(sim);
        theirs.SideId = Red;
        theirs.AboutSideId = Blue;
        sim.GradedReports.Keep(theirs);
        Assert.True(sim.State.Feed.Count == feed && sim.State.Messages.Count == messages, "the AI side's warning: no message");
    }

    // The Admiralty's Defend order (or counter-landing) offered within the hour after a landing warning stops no run again; later, or after a
    // peak's warning, it does; one told in the warning's own step never takes the stop's reason.
    // (Only an offer about the warned landing's port, and only when the warning stopped or paused the clock.)
    public static void TheOfferAfterAWarningDoesNotStopAgain()
    {
        CampaignSim sim = TestWorld.NewSim();
        // (Told at normal speed, the clock paused for it: the driver records the pause.)
        LastStops.RecordPaused(sim.State, Kept(sim, Landing(sim, 2, "sasebo")));
        sim.State.Now = sim.State.Now.AddMinutes(30);
        var stops = NoStops();
        stops.Admiralty = true;
        FastForward run = FastForward.Start(sim, stops, FastForwardTarget.Date, sim.State.Now.AddMinutes(10), 0, out string refused);
        Assert.True(run != null, refused);
        Offer(sim, OrderKind.DefendBase);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.DateReached, $"within the hour: no second stop ({run.Record.Stop}: {run.Record.StopText})");
        // Two hours on: it stops.
        sim.State.Now = sim.State.Now.AddHours(2);
        run = FastForward.Start(sim, stops, FastForwardTarget.Date, sim.State.Now.AddMinutes(10), 0, out refused);
        Offer(sim, OrderKind.DefendBase);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.AdmiraltyOffer, $"later: it stops ({run.Record.Stop})");
        // After a peak's warning: it stops.
        CampaignSim sim2 = TestWorld.NewSim();
        Kept(sim2, Peak(sim2));
        run = FastForward.Start(sim2, stops, FastForwardTarget.Date, sim2.State.Now.AddMinutes(10), 0, out refused);
        Offer(sim2, OrderKind.DefendBase);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.AdmiraltyOffer, $"after a peak's warning: it stops ({run.Record.Stop})");
        // Another kind of offer after a landing warning: it stops.
        CampaignSim sim3 = TestWorld.NewSim();
        Kept(sim3, Landing(sim3, 2, "sasebo"));
        run = FastForward.Start(sim3, stops, FastForwardTarget.Date, sim3.State.Now.AddMinutes(10), 0, out refused);
        Offer(sim3, OrderKind.Barrier);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.AdmiraltyOffer, $"another order: it stops ({run.Record.Stop})");
        // The warning and the offer in one step: the warning is the reason, the offer kept in the record.
        CampaignSim sim4 = TestWorld.NewSim();
        run = FastForward.Start(sim4, stops, FastForwardTarget.Date, sim4.State.Now.AddMinutes(10), 0, out refused);
        Offer(sim4, OrderKind.Barrier);
        sim4.GradedReports.Keep(Landing(sim4, 2, "sasebo"));
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.IntelWarning, $"one step: the warning ({run.Record.Stop})");
        // Two landings: the Defend offer for another port than the warned one stops.
        CampaignSim sim5 = TestWorld.NewSim();
        LastStops.RecordPaused(sim5.State, Kept(sim5, Landing(sim5, 2, "sasebo")));
        BaseDefinition other = sim5.State.Definition.bases.First(b => b.id != "sasebo" && b.kind != BaseKind.AirBase && sim5.State.OwnerOf(b.id) == Blue);
        run = FastForward.Start(sim5, stops, FastForwardTarget.Date, sim5.State.Now.AddMinutes(10), 0, out refused);
        Offer(sim5, OrderKind.DefendBase, other.id);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.AdmiraltyOffer, $"another landing's port ({other.id}): it stops ({run.Record.Stop})");
        // A beach's warning: matched by his port nearest to it.
        CampaignSim sim6 = TestWorld.NewSim();
        GeoPoint beach = GeoPoint.Offset(sim6.State.Position(B(sim6, "sasebo")), 270, 3);
        Assert.True(IntelWarnings.NearestPortOfHis(sim6.State, beach)?.id == "sasebo", "(the beach by Sasebo)");
        LastStops.RecordPaused(sim6.State, Kept(sim6, Landing(sim6, 2, null, "a beach", beach)));
        run = FastForward.Start(sim6, stops, FastForwardTarget.Date, sim6.State.Now.AddMinutes(10), 0, out refused);
        Offer(sim6, OrderKind.DefendBase);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.DateReached, $"a beach by Sasebo, Sasebo's offer: no second stop ({run.Record.Stop})");
        // Told at normal speed with nothing paused (his Alerts box unticked): the offer still stops.
        CampaignSim sim7 = TestWorld.NewSim();
        Kept(sim7, Landing(sim7, 2, "sasebo"));
        run = FastForward.Start(sim7, stops, FastForwardTarget.Date, sim7.State.Now.AddMinutes(10), 0, out refused);
        Offer(sim7, OrderKind.DefendBase);
        run.Run(0, null, 100);
        Assert.True(run.Record.Stop == FastForwardStop.AdmiraltyOffer, $"the warning paused nothing: the offer stops ({run.Record.Stop})");
    }

    private static void Offer(CampaignSim sim, OrderKind kind, string baseId = "sasebo") => sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder
    {
        Id = sim.State.NextId(), SideId = Blue, Kind = kind, Title = $"Test {kind}", Status = OrderStatus.Offered, BaseId = baseId,
        Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(Admiralty.OfferHours),
    });
}
