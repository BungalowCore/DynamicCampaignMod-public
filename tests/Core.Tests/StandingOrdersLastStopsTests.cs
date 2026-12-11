using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework M1g-3b: the Options keep a Last stops panel; the campaign records the last stops per kind, saved) Each stop of the clock
// recorded under its row of the Options' Clock and alerts table (Sim/LastStops): the kinds map every row and every stop; the last five of each
// kind kept; the reason one line, the place near a base; the "last time" cell; a fast-forward's stop recorded with its banner's line, its own
// ends not; saved with the campaign, an older save with none.
internal static class StandingOrdersLastStopsTests
{
    public static void EveryRowAndStopHasItsKind()
    {
        var keys = StandingOrders.Events.Select(e => e.Key).ToList();
        Assert.True(keys.All(k => !string.IsNullOrEmpty(k)) && keys.Distinct().Count() == keys.Count, "a kind per row, each its own");
        // ((Rework P7, package D, rewritten to the new rule: "a new kind 'An enemy warning' in Last stops", no new tick box) Every kind a row of
        // the table but the enemy warning's, the one kind with no row (it pauses by the Alerts box and always stops), named on its own.)
        var kinds = typeof(LastStops).GetFields().Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name != nameof(LastStops.WarningName))
            .Select(f => (string)f.GetValue(null)).ToList();
        Assert.True(kinds.Count == keys.Count + 1 && kinds.Where(k => k != LastStops.Warning).All(keys.Contains) && !keys.Contains(LastStops.Warning),
                    $"every kind a row of the table but the warning's ({kinds.Count} kinds, {keys.Count} rows)");
        Assert.True(LastStops.Name(LastStops.Warning) == "An enemy warning" && keys.All(k => LastStops.Name(k) == StandingOrders.Events.First(e => e.Key == k).Name), "each named");
        foreach (FastForwardStop stop in (FastForwardStop[])Enum.GetValues(typeof(FastForwardStop)))
        {
            bool own = stop == FastForwardStop.None || stop == FastForwardStop.DateReached || stop == FastForwardStop.OperationReady || stop == FastForwardStop.ClockHeld
                       || stop == FastForwardStop.Player || stop == FastForwardStop.Failed;
            string kind = LastStops.KindOf(stop);
            Assert.True(own ? kind == null : stop == FastForwardStop.IntelWarning ? kind == LastStops.Warning : keys.Contains(kind), $"{stop}: {kind ?? "none"}");
        }
        // A fast-forward stop is filed under the row whose switch stops it (the always-on ones under theirs).
        StandingOrders.Event Row(string kind) => StandingOrders.Events.First(e => e.Key == kind);
        Assert.True(Row(LastStops.KindOf(FastForwardStop.RaidInbound)).Stop.Switch == StandingOrders.Switch.StopOnRaids
                    && Row(LastStops.KindOf(FastForwardStop.LowFuel)).Stop.Switch == StandingOrders.Switch.StopOnGroups
                    && Row(LastStops.KindOf(FastForwardStop.LaneAttacked)).Stop.Switch == StandingOrders.Switch.StopOnConvoysAndLanes
                    && Row(LastStops.KindOf(FastForwardStop.FrontMoved)).Stop.Switch == StandingOrders.Switch.StopOnFronts
                    && Row(LastStops.KindOf(FastForwardStop.CommanderNeedsOrders)).Stop.Switch == StandingOrders.Switch.StopOnCommanderNeedsOrders
                    && Row(LastStops.KindOf(FastForwardStop.BaseLost)).Stop.Always && Row(LastStops.KindOf(FastForwardStop.PeaceOffer)).Stop.Always, "under the row that stops it");
        // A message that paused the clock: by its stop's marking, else by the switch that paused it.
        SideMessage Told(MessageKind kind, MessageLevel level, bool raid = false) => new SideMessage { Kind = kind, Level = level, Raid = raid, Text = "x" };
        Assert.True(LastStops.KindOf(Told(MessageKind.Contact, MessageLevel.Alert)) == LastStops.Contact && LastStops.KindOf(Told(MessageKind.Other, MessageLevel.Alert, true)) == LastStops.Raids
                    && LastStops.KindOf(Told(MessageKind.Landing, MessageLevel.Alert)) == LastStops.Alerts, "alerts: a contact, a raid, the others");
        Assert.True(LastStops.KindOf(Told(MessageKind.Admiralty, MessageLevel.Notice)) == LastStops.Admiralty && LastStops.KindOf(Told(MessageKind.Battle, MessageLevel.Notice)) == LastStops.Results
                    && LastStops.KindOf(Told(MessageKind.Supply, MessageLevel.Notice)) == LastStops.Supply && LastStops.KindOf(Told(MessageKind.Production, MessageLevel.Notice)) == LastStops.Fleet
                    && LastStops.KindOf(Told(MessageKind.Air, MessageLevel.Notice)) == LastStops.Air, "notices by their switch");
        Assert.True(LastStops.KindOf(Told(MessageKind.Fleet, MessageLevel.Notice).Stops(FastForwardStop.Career)) == LastStops.War, "a promotion's paper: the war and your career");
        // The toast it paused for: the first alert among those that paused it, else the first.
        SideMessage notice = Told(MessageKind.Air, MessageLevel.Notice), alert = Told(MessageKind.Landing, MessageLevel.Alert), quiet = Told(MessageKind.Battle, MessageLevel.Notice);
        Assert.True(LastStops.PausedFor(new[] { quiet, notice, alert }, m => m != quiet) == alert && LastStops.PausedFor(new[] { quiet, notice }, m => m != quiet) == notice
                    && LastStops.PausedFor(new[] { quiet }, m => false) == null, "the alert first");
        SideMessage contact = Told(MessageKind.Contact, MessageLevel.Alert);
        Assert.True(LastStops.PausedFor(new[] { notice, alert, contact }, m => true) == contact, "a contact before any other");
        // ((M1g-3b) An important battle at normal speed: its alert marked by the fast-forward's test, filed under that row.)
        Assert.True(LastStops.KindOf(Told(MessageKind.Contact, MessageLevel.Alert).Stops(FastForwardStop.ImportantBattle)) == LastStops.ImportantBattle, "an important battle's alert");
    }

    // ((M1g-3b) The war's will at normal speed: the alert WarEnding marks (pressure, talks: WarWillThreshold; an offer: PeaceOffer).)
    public static void AWarWillPauseTakesItsMarkedAlert()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        state.Tell(state.PlayerSideId, "Another alert.", MessageKind.Other, MessageLevel.Alert);
        state.Tell(state.PlayerSideId, "Talks open: a war will is at 25 or below.", MessageKind.Other, MessageLevel.Alert).Stops(FastForwardStop.WarWillThreshold);
        state.Tell(state.PlayerSideId, "Unrelated news.", MessageKind.Other, MessageLevel.Alert);
        ClockStop stop = LastStops.RecordWarWill(state);
        Assert.True(stop != null && stop.Kind == LastStops.War && stop.Text == "Talks open: a war will is at 25 or below." && !stop.FastForward, $"the marked alert ({stop?.Text})");
        state.Messages.Clear();
        Assert.True(LastStops.RecordWarWill(state)?.Text == "A war-will threshold is crossed.", "none marked: what it is");
        Assert.True(Source("WarEnding.cs").Split(new[] { ".Stops(FastForwardStop.WarWillThreshold)" }, StringSplitOptions.None).Length == 3
                    && Source("WarEnding.cs").Contains(".Stops(FastForwardStop.PeaceOffer)"), "pressure and talks marked, the offer too");
        Assert.True(Source("CampaignSim.cs").Contains("Battles.TellContact(contact, BattleImportance.Why(BattleImportance.Of(this, contact, FlagshipId)) != null)")
                    && Source("Battles.cs").Contains("told?.Stops(FastForwardStop.ImportantBattle);"), "an important contact marked as it is told");
    }

    private static string Source(string file) =>
        System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Core", "Sim", file));

    public static void StopsAreRecordedAndKeptFivePerKind()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        Assert.True(state.LastStops.Count == 0 && LastStops.Cell(state, LastStops.Raids) == "never", "none yet: never");
        DateTime start = state.Now;
        for (int i = 0; i < 7; i++)
        {
            state.Now = start.AddHours(i);
            LastStops.Record(state, LastStops.Raids, i % 2 == 0, $"Raid {i} inbound", null);
        }
        LastStops.Record(state, LastStops.Admiralty, false, "The Admiralty offers an order: Barrier.", null);
        Assert.True(LastStops.Record(state, null, false, "nothing", null) == null && LastStops.Record(state, LastStops.Air, false, "  ", null) == null, "no kind or no reason: nothing");
        var raids = state.LastStops.Where(s => s.Kind == LastStops.Raids).ToList();
        Assert.True(raids.Count == LastStops.PerKind && raids.First().Text == "Raid 2 inbound" && raids.Last().Text == "Raid 6 inbound", "the last five of a kind, oldest dropped");
        Assert.True(state.LastStops.Count(s => s.Kind == LastStops.Admiralty) == 1, "the other kinds untouched");
        Assert.True(raids.Last().FastForward && !raids[3].FastForward && raids.Last().At == start.AddHours(6), "paused or a fast-forward, when");
        // Newest first, filtered by kind.
        List<ClockStop> newest = LastStops.Newest(state);
        Assert.True(newest.First().Kind == LastStops.Admiralty && newest[1].Text == "Raid 6 inbound" && newest.Count == 6, "newest first");
        Assert.True(LastStops.Newest(state, k => k == LastStops.Raids).All(s => s.Kind == LastStops.Raids), "one kind");
        // The cell: today, yesterday, the war's day; with the place.
        Assert.True(LastStops.Cell(state, LastStops.Raids) == TimeText.Clock(start.AddHours(6)), LastStops.Cell(state, LastStops.Raids));
        int revision = LastStops.Revision;
        LastStops.Record(state, LastStops.Air, false, "Flights back.", null);
        Assert.True(LastStops.Revision == revision + 1, "each record moves the revision");
        DateTime last = start.AddHours(6);
        state.Now = last.Date.AddDays(1).AddHours(3);
        Assert.True(LastStops.Cell(state, LastStops.Raids) == $"yesterday {TimeText.Clock(last)}", LastStops.Cell(state, LastStops.Raids));
        state.Now = state.Now.AddDays(3);
        Assert.True(LastStops.Cell(state, LastStops.Raids) == $"day {WarPapers.DayOfWar(state, last)}", LastStops.Cell(state, LastStops.Raids));
        var b = state.Definition.bases.First();
        LastStops.Record(state, LastStops.BaseAttacked, false, $"{b.name} is struck.", state.Position(b));
        Assert.True(LastStops.Cell(state, LastStops.BaseAttacked) == $"{TimeText.Clock(state.Now)}, near {b.name}"
                    && LastStops.WhenWhere(state, LastStops.Last(state, LastStops.BaseAttacked)) == $"today {TimeText.Clock(state.Now)}, near {b.name}",
                    LastStops.Cell(state, LastStops.BaseAttacked));
        Assert.True(LastStops.Near(state, new GeoPoint(-60, -150)) == "at sea", "far from every base: at sea");
        // One line, cut at a word.
        Assert.True(LastStops.OneLine("Contact  off Kyushu.\nSecond line") == "Contact off Kyushu.", "the first line, spaces as one");
        string cut = LastStops.OneLine(string.Join(" ", Enumerable.Repeat("word", 80)));
        Assert.True(cut.Length <= LastStops.MostChars && cut.EndsWith("...") && !cut.Contains("…"), $"cut ({cut.Length})");
    }

    public static void AFastForwardStopIsRecordedWithItsLine()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, new FastForwardStops { ImportantBattle = false, Admiralty = false }, FastForwardTarget.Date, sim.State.Now.AddHours(2), 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 1000);
        Assert.True(run.Record.Stop == FastForwardStop.DateReached && sim.State.LastStops.Count == 0, $"its own end is no event's ({run.Record.Stop})");
        // A contact it stops for (FastForwardTests' meeting in open sea): under its row, with its banner's line.
        sim.State.PendingEngagement = null;
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        frunze.Position = new GeoPoint(39.5, 134.5);
        frunze.Route.Clear();
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == frunze.Id);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce ours = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        if (!ours.AtSea)
            sim.Orders.Sortie(ours);
        ours.Position = GeoPoint.Offset(frunze.Position, 150, 90);
        run = FastForward.Start(sim, new FastForwardStops { AnyContact = true }, FastForwardTarget.NeedsMe, null, 0, out refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 600);
        ClockStop stop = sim.State.LastStops.LastOrDefault();
        Assert.True(stop != null && stop.FastForward && stop.Kind == LastStops.KindOf(run.Record.Stop) && stop.Text == LastStops.OneLine(run.Record.StopText) && stop.At == run.Record.Ended,
                    $"recorded: {stop?.Kind} {stop?.Text} ({run.Record.Stop}: {run.Record.StopText})");
    }

    public static void TheStopsAreSavedAndAnOlderSaveHasNone()
    {
        CampaignSim sim = TestWorld.NewSim();
        LastStops.Record(sim.State, LastStops.Fronts, true, "Seoul has fallen.", sim.State.Position(sim.State.Definition.bases.First()));
        LastStops.Record(sim.State, LastStops.Contact, false, "Contact 40 nm from Sasebo.", null);
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 2, 12, 0, 0),
            CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        Assert.True(loaded.LastStops.Count == 2 && loaded.LastStops[0].Kind == LastStops.Fronts && loaded.LastStops[0].FastForward && loaded.LastStops[0].Place != null
                    && loaded.LastStops[1].Text == "Contact 40 nm from Sasebo." && loaded.LastStops[1].Place == null && loaded.LastStops[1].At == sim.State.Now, "saved as recorded");
        // A new campaign: none. ((Rework P1) It was the 0.21.1 save's, which went with the saves from before the enemy rework, refused now.)
        CampaignState fresh = TestWorld.NewSim().State;
        Assert.True(fresh.LastStops != null && fresh.LastStops.Count == 0 && LastStops.Cell(fresh, LastStops.Contact) == "never", "a new campaign: none");
    }
}
