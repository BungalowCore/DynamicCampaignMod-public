using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Rework Q1.1) The MESSAGES window's pure part (Core/Sim/MessageLog): the feed by day, the newest first,
// only the days asked for built (Older days for more), the kind and notable filters, each kind's count, the unread marks, today's figures and
// the selected message's naval message.
internal static class MessageLogTests
{
    private static readonly DateTime Start = new DateTime(1985, 6, 1);

    private static SideMessage M(int day, int hour, MessageKind kind = MessageKind.Fleet, MessageLevel level = MessageLevel.Routine, string text = "news") =>
        new SideMessage { SideId = "blue", Text = text, Kind = kind, Level = level, At = Start.AddDays(day - 1).AddHours(hour) };

    // Five days of news, oldest first as the feed keeps it: two a day, the second of each a notice; day 5 also a contact alert.
    private static List<SideMessage> Feed()
    {
        var feed = new List<SideMessage>();
        for (int day = 1; day <= 5; day++)
        {
            feed.Add(M(day, 8));
            feed.Add(M(day, 14, MessageKind.Supply, MessageLevel.Notice));
        }
        feed.Add(M(5, 20, MessageKind.Contact, MessageLevel.Alert));
        return feed;
    }

    public static void TheLogGoesByDayNewestFirstThreeDaysBuilt()
    {
        List<SideMessage> feed = Feed();
        var days = new List<MessageLog.Day>();
        bool older = MessageLog.Group(feed, null, false, MessageLog.DaysBuilt, Start, 11, 11, days);
        Assert.True(days.Count == 3 && older, "three days built, older ones left for the button");
        Assert.True(days[0].Number == 5 && days[1].Number == 4 && days[2].Number == 3 && days[0].Date == Start.AddDays(4), "the newest day first, numbered as the war's");
        Assert.True(days[0].Count == 3 && days[0].Entries[0].Message.Kind == MessageKind.Contact && days[0].Entries[2].Message.At.Hour == 8, "its messages the newest first");
        Assert.True(days[0].Title == "Day 5 · Wed 5 Jun" && days[0].CountText == "3 messages", $"the day's header ({days[0].Title}, {days[0].CountText})");
        // Older days: three more asked, the rest built, nothing older.
        older = MessageLog.Group(feed, null, false, 2 * MessageLog.DaysBuilt, Start, 11, 11, days);
        Assert.True(days.Count == 5 && !older && days[4].Number == 1, "older days added, the first day last");
    }

    public static void TheKindAndNotableFiltersAndTheCounts()
    {
        List<SideMessage> feed = Feed();
        var days = new List<MessageLog.Day>();
        MessageLog.Group(feed, MessageKind.Contact, false, MessageLog.DaysBuilt, Start, 11, 11, days);
        Assert.True(days.Count == 1 && days[0].Count == 1, "one kind: only the days it has");
        MessageLog.Group(feed, null, true, MessageLog.DaysBuilt, Start, 11, 11, days);
        Assert.True(days.Count == 3 && days[0].Count == 2 && days.All(d => d.Entries.All(e => MessageLog.IsNotable(e.Message))), "notable only: notices and alerts");
        int[] counts = new int[MessageLog.KindCount];
        Assert.True(MessageLog.Counts(feed, false, counts) == 11 && counts[(int)MessageKind.Fleet] == 5 && counts[(int)MessageKind.Supply] == 5
                    && counts[(int)MessageKind.Contact] == 1 && counts[(int)MessageKind.Battle] == 0, "each kind's count");
        Assert.True(MessageLog.Counts(feed, true, counts) == 6 && counts[(int)MessageKind.Fleet] == 0, "the counts under Notable only");
        Assert.True(MessageLog.Group(new List<SideMessage>(), null, false, 3, Start, 0, 0, days) == false && days.Count == 0, "an empty feed");
    }

    public static void TheNotableOnesToldSinceTheOpeningAreUnread()
    {
        List<SideMessage> feed = Feed();
        var days = new List<MessageLog.Day>();
        // Six notable told in all, four seen when the window opened: the last two notable (day 5's notice and alert) unread, routine never.
        MessageLog.Group(feed, null, false, MessageLog.DaysBuilt, Start, 6, 4, days);
        var unread = days.SelectMany(d => d.Entries).Where(e => e.Unread).Select(e => e.Message).ToList();
        Assert.True(unread.Count == 2 && unread.All(m => m.At.Day == 5 && MessageLog.IsNotable(m)), $"the unread ones ({unread.Count})");
        // Filtered to a kind, the unread marks are the same messages' (counted over the whole feed).
        MessageLog.Group(feed, MessageKind.Supply, false, MessageLog.DaysBuilt, Start, 6, 5, days);
        Assert.True(days.SelectMany(d => d.Entries).Count(e => e.Unread) == 0, "the newest notable (the contact) filtered out; the supply notice seen");
        MessageLog.Group(feed, MessageKind.Supply, false, MessageLog.DaysBuilt, Start, 6, 4, days);
        Assert.True(days[0].Entries.Single(e => e.Message.Kind == MessageKind.Supply).Unread, "the supply notice unread when it was after the mark");
    }

    // (The KINDS as the view model syncs them (MessagesViewModel.Refresh: RowSync over MessageLog.FilterKeys): All first, its key
    // never null (a nullable "All" threw in RowSync's dictionary every refresh), the chosen kind kept without messages; RowSync says plainly
    // when a key is null.
    public static void TheKindsSyncWithAllFirst()
    {
        List<SideMessage> feed = Feed();
        int[] counts = new int[MessageLog.KindCount];
        MessageLog.Counts(feed, false, counts);
        var keys = new List<int>();
        var rows = new List<int>();
        MessageLog.FilterKeys(counts, null, keys);
        RowSync.Sync(rows, keys, r => r, k => k, k => k, null);
        Assert.True(rows.SequenceEqual(new[] { MessageLog.AllKey, (int)MessageKind.Contact, (int)MessageKind.Fleet, (int)MessageKind.Supply })
                    && MessageLog.KindOf(rows[0]) == null && MessageLog.KindOf(rows[1]) == MessageKind.Contact && MessageLog.KeyOf(null) == MessageLog.AllKey,
                    $"All first, then the kinds told ({string.Join(", ", rows)})");
        MessageLog.FilterKeys(counts, MessageKind.Battle, keys);
        RowSync.Sync(rows, keys, r => r, k => k, k => k, null);
        Assert.True(rows.Count == 5 && rows.Contains((int)MessageKind.Battle) && rows[0] == MessageLog.AllKey, "the chosen kind kept, synced in place");
        bool threw = false;
        try
        {
            RowSync.Sync(new List<string>(), new[] { "a", null }, r => r, k => k, k => k, null);
        }
        catch (ArgumentException e)
        {
            threw = e.Message.Contains("null key");
        }
        Assert.True(threw, "a null key said plainly");
        Assert.True(MessageLog.EmptyText(0, null, false, MessagesName) == "No messages yet." && MessageLog.EmptyText(5, null, true, MessagesName) == "No notable messages."
                    && MessageLog.EmptyText(5, MessageKind.Battle, false, MessagesName) == "No messages in Battles."
                    && MessageLog.EmptyText(5, MessageKind.Battle, true, MessagesName) == "No notable messages in Battles.", "the empty line by why");
    }

    private static string MessagesName(MessageKind kind) => kind == MessageKind.Battle ? "Battles" : kind.ToString();

    // (The sender: a commander's notice FM his post; an Admiralty message the headquarters' plans office, the higher command on INFO;
    // the opening SITREP its own heading and first line, no hint of the window's buttons.)
    public static void TheSenderIsWhoeverSentIt()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        IntelBoard.Message notice = MessageLog.PaperOf(state, state.Tell(state.PlayerSideId, "DESRON 15 needs orders: its patrol is done.", MessageKind.Fleet, MessageLevel.Notice).Sent("DESRON 15"));
        Assert.True(notice.From == "COMMANDER, DESRON 15" && notice.Sender == notice.From, notice.From);
        IntelBoard.Message offer = MessageLog.PaperOf(state, M(1, 8, MessageKind.Admiralty, MessageLevel.Notice, "New offer: cover the convoy."));
        Assert.True(offer.From.EndsWith(" N5") && offer.Info != "FILE" && offer.To == "ALL TASK GROUP COMMANDERS", $"{offer.From} / {offer.Info}");
        Story.TellOpening(state, sim.Catalog);
        SideMessage told = state.Feed.Last(Story.IsOpening);
        IntelBoard.Message opening = MessageLog.PaperOf(state, told);
        Assert.True(opening.Subject.Contains("SITREP 001") && opening.Paragraphs.Count == 1 && !opening.Paragraphs[0].Contains("READ ")
                    && opening.Paragraphs[0].Length > 12, opening.Paragraphs[0]);
        // (Its row: subject and first line; without a subject the fallback alone, no ": ...".)
        Assert.True(MessageLog.OpeningRow(told.Text).StartsWith(opening.Subject + ": ") && MessageLog.OpeningRow("From: X\nTo: Y") == "SITREP 001 - GENERAL SITUATION"
                    && MessageLog.OpeningRow(null) == "SITREP 001 - GENERAL SITUATION", MessageLog.OpeningRow("From: X\nTo: Y"));
    }

    public static void TodaysFiguresAndTheMessageOnPaper()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        DateTime now = state.Now;
        int before = MessageLog.Today(state, now).All;
        state.Tell(state.PlayerSideId, "Surface group north-west of Okinawa.", MessageKind.Contact, MessageLevel.Alert);
        state.Tell(state.PlayerSideId, "Lane strained.", MessageKind.Supply, MessageLevel.Notice);
        SideMessage battle = state.Tell(state.PlayerSideId, "Defeat: +0 points, +0 renown.", MessageKind.Battle, MessageLevel.Notice).Reports(4242);
        MessageLog.TodayFigures today = MessageLog.Today(state, now);
        Assert.True(today.All == before + 3 && today.Contacts >= 1 && today.Alerts >= 1 && today.AlertKinds.Contains(MessageKind.Contact), "today's figures");
        Assert.True(MessageLog.ReportOf(state, battle) == null, "no report kept for it: nothing to read");
        state.Reports.Add(new BattleReport { EngagementId = 4242, PlayerSideId = state.PlayerSideId, At = now, Where = "Danjo Gunto" });
        state.Reports.Last().Sides[state.PlayerSideId] = new SideResult { SideId = state.PlayerSideId };
        Assert.True(MessageLog.ReportOf(state, battle) == state.Reports.Last(), "a battle's line reads its report");

        IntelBoard.Message paper = MessageLog.PaperOf(state, state.Feed.First(m => m.Kind == MessageKind.Contact && m.At == now));
        Assert.True(paper.Precedence == NavalMessage.Flash && paper.Subject == "CONTACT REPORT" && paper.From.EndsWith(" N2") && paper.PrecedenceLine.StartsWith("Z ")
                    && paper.Paragraphs.Count == 1 && paper.Paragraphs[0].Contains("SURFACE GROUP NORTH-WEST OF OKINAWA"), "the contact on paper: FLASH, its text in caps");
        IntelBoard.Message routine = MessageLog.PaperOf(state, M(1, 8));
        Assert.True(routine.Precedence == NavalMessage.Routine && routine.Classification == NavalMessage.Confidential && routine.Subject == "FLEET MOVEMENTS", "routine news");
    }
}
