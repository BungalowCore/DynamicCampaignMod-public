using System;
using System.Collections.Generic;
using System.Globalization;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.1) The MESSAGES window's pure part (UI/Strategy/MessagesViewModel): the player's feed
    // (CampaignState.Feed, oldest first) grouped by day, the newest first, only the last few days built ("Older days" adds more: never the
    // whole campaign in one list); each kind's count beside its filter; the header's figures for today; and a message laid out as the
    // campaign's naval message on the game's paper (NavalMessage, as INTEL's reports are: IntelBoard.MessageOf). Plain loops, no LINQ: run only
    // when the feed, the filter or the days shown change, never per tick.
    internal static class MessageLog
    {
        // The days built at first, and how many more each "Older days" adds.
        public const int DaysBuilt = 3;

        // Notable: a notice or an alert (the bell's unread count counts those, CampaignState.FeedNotable); routine news is not.
        public static bool IsNotable(SideMessage message) => message != null && message.Level != MessageLevel.Routine;

        // Whether a message is listed under the kind chosen (null: all) and the "Notable only" tick.
        public static bool Passes(SideMessage message, MessageKind? kind, bool notableOnly) =>
            message != null && (kind == null || message.Kind == kind.Value) && (!notableOnly || IsNotable(message));

        // One message in its day: whether it is still unread (a notable one told since the window was last opened, Group's `seenNotable`).
        internal readonly struct Entry
        {
            public readonly SideMessage Message;
            public readonly bool Unread;

            public Entry(SideMessage message, bool unread)
            {
                Message = message;
                Unread = unread;
            }
        }

        // A day of the log: its date (the clock's, Z), its number in the war (the top bar's "DAY 7", WarPapers.DayOfWar), its messages listed
        // (the newest first).
        internal sealed class Day
        {
            public DateTime Date;
            public int Number;
            public readonly List<Entry> Entries = new List<Entry>();
            public int Count => Entries.Count;

            // "Day 7 · Fri 7 Jun".
            public string Title => $"Day {Number} · {Date.ToString("ddd d MMM", CultureInfo.InvariantCulture)}";
            public string CountText => Count == 1 ? "1 message" : $"{Count} messages";
        }

        // The feed's days into `into` (cleared first), the newest first: at most `days` of those with a message listed (Passes); true when older
        // days have messages listed too (the "Older days" button). `feedNotable` and `seenNotable`: how many notable messages have been told and
        // how many had been when the window was opened (CampaignState.FeedNotable, FeedSeen): the notable ones told after are unread.
        public static bool Group(IReadOnlyList<SideMessage> feed, MessageKind? kind, bool notableOnly, int days, DateTime start, int feedNotable, int seenNotable,
                                 List<Day> into)
        {
            into.Clear();
            if (feed == null)
                return false;
            // (The notable ones numbered from the newest back: the newest is the feedNotable-th told.)
            int notable = feedNotable;
            Day day = null;
            for (int i = feed.Count - 1; i >= 0; i--)
            {
                SideMessage m = feed[i];
                bool unread = false;
                if (IsNotable(m))
                {
                    unread = notable > seenNotable;
                    notable--;
                }
                if (!Passes(m, kind, notableOnly))
                    continue;
                DateTime date = m.At.Date;
                if (day == null || day.Date != date)
                {
                    if (into.Count >= days)
                        return true;
                    day = new Day { Date = date, Number = (int)Math.Floor(Math.Max(0, (date - start.Date).TotalDays)) + 1 };
                    into.Add(day);
                }
                day.Entries.Add(new Entry(m, unread));
            }
            return false;
        }

        // How many messages of each kind are listed under the "Notable only" tick, into `byKind` (by MessageKind's value; at least KindCount long);
        // returns them all.
        public static readonly int KindCount = Enum.GetValues(typeof(MessageKind)).Length;

        public static int Counts(IReadOnlyList<SideMessage> feed, bool notableOnly, int[] byKind)
        {
            Array.Clear(byKind, 0, byKind.Length);
            int all = 0;
            if (feed == null)
                return 0;
            for (int i = 0; i < feed.Count; i++)
            {
                SideMessage m = feed[i];
                if (notableOnly && !IsNotable(m))
                    continue;
                byKind[(int)m.Kind]++;
                all++;
            }
            return all;
        }

        // The key of "All" among the KINDS (a kind's is its MessageKind value): never null, RowSync's keys can't be.
        public const int AllKey = -1;

        public static int KeyOf(MessageKind? kind) => kind.HasValue ? (int)kind.Value : AllKey;
        public static MessageKind? KindOf(int key) => key < 0 ? (MessageKind?)null : (MessageKind)key;

        // The KINDS listed, into `into` (cleared first): All first, then each kind with a message counted (Counts, `byKind`), and the one
        // chosen even without (so it stays lit).
        public static void FilterKeys(int[] byKind, MessageKind? chosen, List<int> into)
        {
            into.Clear();
            into.Add(AllKey);
            for (int k = 0; k < KindCount; k++)
                if (byKind[k] > 0 || chosen == (MessageKind)k)
                    into.Add(k);
        }

        // The line shown when nothing is listed, by why: no messages at all, or none under the kind chosen and the Notable only tick.
        public static string EmptyText(int feedCount, MessageKind? kind, bool notableOnly, Func<MessageKind, string> name)
        {
            if (feedCount == 0)
                return "No messages yet.";
            if (kind is MessageKind k)
                return notableOnly ? $"No notable messages in {name(k)}." : $"No messages in {name(k)}.";
            return notableOnly ? "No notable messages." : "No messages yet.";
        }

        // Today's figures for the header (the day of `now`, Z): every message, the notable ones, the contact reports, the alerts and their kinds
        // (as the filters name them, in MessageKind's order); the battles and air strikes fought today and those lost (from the battle reports
        // kept: CampaignState.Reports, ours, not another commander's).
        internal sealed class TodayFigures
        {
            public int All, Notable, Contacts, Alerts, Battles, Lost;
            public readonly List<MessageKind> AlertKinds = new List<MessageKind>();
            // ((Rework P7, package U)The enemy warnings among the alerts (SideMessage.IntelWarning), and the other alerts
            // by kind.)
            public int Warnings;
            public readonly int[] OtherAlerts = new int[KindCount];
        }

        // ((Rework P7, package U, view 2) The header's Alerts line on a day with warnings: "2 warnings · 1 raid", each other kind of alert
        // counted by its noun; null with no warning (the kinds' names, as before).
        public static string AlertsLine(TodayFigures today)
        {
            if (today.Warnings == 0)
                return null;
            var parts = new List<string> { today.Warnings == 1 ? "1 warning" : $"{today.Warnings} warnings" };
            for (int k = 0; k < KindCount; k++)
                if (today.OtherAlerts[k] > 0)
                    parts.Add($"{today.OtherAlerts[k]} {AlertNoun((MessageKind)k, today.OtherAlerts[k])}");
            return string.Join(" · ", parts);
        }

        // An alert of a kind, counted: "raid" (air), "contact", "battle", "landing", "order" (the Admiralty's), else "<kind> alert".
        public static string AlertNoun(MessageKind kind, int n)
        {
            string one = kind switch
            {
                MessageKind.Air => "raid",
                MessageKind.Contact => "contact",
                MessageKind.Battle => "battle",
                MessageKind.Landing => "landing",
                MessageKind.Admiralty => "order",
                MessageKind.Fleet => "fleet alert",
                MessageKind.Supply => "supply alert",
                MessageKind.Production => "shipyard alert",
                MessageKind.Economy => "economy alert",
                _ => "alert",
            };
            return n == 1 ? one : one + "s";
        }

        public static TodayFigures Today(CampaignState state, DateTime now)
        {
            var t = new TodayFigures();
            DateTime today = now.Date;
            List<SideMessage> feed = state.Feed;
            bool[] alerted = new bool[KindCount];
            for (int i = feed.Count - 1; i >= 0; i--)
            {
                SideMessage m = feed[i];
                if (m.At.Date != today)
                {
                    if (m.At.Date < today)
                        break;
                    continue;
                }
                t.All++;
                if (IsNotable(m))
                    t.Notable++;
                if (m.Kind == MessageKind.Contact)
                    t.Contacts++;
                if (m.Level == MessageLevel.Alert)
                {
                    t.Alerts++;
                    alerted[(int)m.Kind] = true;
                    if (m.IntelWarning)
                        t.Warnings++;
                    else
                        t.OtherAlerts[(int)m.Kind]++;
                }
            }
            for (int k = 0; k < KindCount; k++)
                if (alerted[k])
                    t.AlertKinds.Add((MessageKind)k);
            foreach (BattleReport r in state.Reports)
            {
                if (r.At.Date != today || r.PlayerSideId != state.PlayerSideId || r.Player == null || r.OtherCommanders)
                    continue;
                t.Battles++;
                if (r.Outcome == "Defeat")
                    t.Lost++;
            }
            return t;
        }

        // The battle report a message closes (SideMessage.Engagement: the battle's lines, Battles), while it is kept; else null.
        public static BattleReport ReportOf(CampaignState state, SideMessage message)
        {
            if (message == null || message.Engagement == 0)
                return null;
            for (int i = state.Reports.Count - 1; i >= 0; i--)
            {
                BattleReport r = state.Reports[i];
                if (r.EngagementId == message.Engagement && r.PlayerSideId == state.PlayerSideId && r.Player != null)
                    return r;
            }
            return null;
        }

        // The message's subject on the paper, by its kind.
        public static string Subject(MessageKind kind) => kind switch
        {
            MessageKind.Contact => "CONTACT REPORT",
            MessageKind.Battle => "ACTION REPORT",
            MessageKind.Landing => "AMPHIBIOUS OPERATIONS",
            MessageKind.Fleet => "FLEET MOVEMENTS",
            MessageKind.Air => "AIR OPERATIONS",
            MessageKind.Supply => "LOGISTICS",
            MessageKind.Production => "SHIPYARD AND DELIVERIES",
            MessageKind.Admiralty => "ORDERS AND OFFERS",
            MessageKind.Economy => "ECONOMY",
            _ => "GENERAL",
        };

        // The staff office a message of the headquarters comes from (as INTEL's reports come from its N2): intelligence the contacts, operations
        // the battles, landings, fleet and air, plans the Admiralty's orders and offers, logistics the rest.
        public static string Office(MessageKind kind) => kind switch
        {
            MessageKind.Contact => "N2",
            MessageKind.Battle or MessageKind.Landing or MessageKind.Fleet or MessageKind.Air => "N3",
            MessageKind.Admiralty => "N5",
            _ => "N4",
        };

        // Its precedence: an alert FLASH (a contact or a battle) or IMMEDIATE, a notice PRIORITY, routine news ROUTINE.
        public static string Precedence(SideMessage message) => message.Level switch
        {
            MessageLevel.Alert => message.Kind == MessageKind.Contact || message.Kind == MessageKind.Battle ? NavalMessage.Flash : NavalMessage.Immediate,
            MessageLevel.Notice => NavalMessage.Priority,
            _ => NavalMessage.Routine,
        };

        // A message laid out as the campaign's message traffic, as INTEL's reports are (IntelBoard.MessageOf):
        // - FM: the post that sent it when a commander of ours speaks (SideMessage.From: "COMMANDER, DESRON 15"); else the side's headquarters'
        //   staff office by its kind (Office); TO all task group commanders; INFO the higher command (INTEL's heading);
        // - the opening SITREP its own heading as told (Briefing.Parse: its FM, TO, INFO, SUBJ) and its first section's first line;
        // - the subject by its kind, the text as its one paragraph. Only what the message has: its time as the date-time group, its kind,
        //   level, sender and text.
        public static IntelBoard.Message PaperOf(CampaignState state, SideMessage message)
        {
            SideDefinition side = state.Definition.Side(state.PlayerSideId);
            string hq = !string.IsNullOrWhiteSpace(side?.hq) ? side.hq.ToUpperInvariant() : $"COMMANDER, {(side?.name ?? "FLEET").ToUpperInvariant()}";
            string command = !string.IsNullOrWhiteSpace(side?.command) ? side.command.ToUpperInvariant() : "ADMIRALTY";
            string classification = IsNotable(message) ? NavalMessage.Secret : NavalMessage.Confidential;
            string precedence = Precedence(message);
            string dtg = NavalMessage.Dtg(message.At).Replace(" ", "");
            string from = !string.IsNullOrWhiteSpace(message.From) ? $"COMMANDER, {message.From.ToUpperInvariant()}" : $"{hq} {Office(message.Kind)}";
            string to = "ALL TASK GROUP COMMANDERS", info = command, subject = Subject(message.Kind), text = message.Text;
            // ((Rework P7, package U)An enemy warning's alert: FLASH, from the intelligence officer, SUBJ "ENEMY WARNING".)
            if (message.IntelWarning)
            {
                precedence = NavalMessage.Flash;
                subject = "ENEMY WARNING";
                if (string.IsNullOrWhiteSpace(message.From))
                    from = $"{hq} {Office(MessageKind.Contact)}";
            }
            if (Story.IsOpening(message) && Briefing.Parse(message.Text) is Briefing opening)
            {
                from = opening.From ?? from;
                to = opening.To ?? to;
                info = opening.Info ?? info;
                subject = OpeningSubject(opening);
                text = OpeningLine(opening);
            }
            string key = $"{message.At.Ticks}/{message.Kind}";
            var m = new IntelBoard.Message
            {
                Department = OrderBriefing.SideNavy(state, state.PlayerSideId) ?? "NAVAL STAFF",
                Banner = NavalMessage.Banner(classification, 4),
                Precedence = precedence,
                PrecedenceLine = NavalMessage.PrecedenceLine(precedence, dtg),
                Routing = NavalMessage.Routing(from, key, message.At),
                From = from,
                To = to,
                Info = info,
                Subject = subject,
                Classification = classification,
                Number = $"#{message.At.ToString("HHmm", CultureInfo.InvariantCulture)}",
                Sender = from,
                Stamp = "",
                Footer = "",
            };
            m.Paragraphs.Add(NavalMessage.Paragraph(1, classification, text));
            return m;
        }

        // The opening SITREP's subject: its paper's, else "SITREP 001 - GENERAL SITUATION".
        public static string OpeningSubject(Briefing opening) =>
            !string.IsNullOrWhiteSpace(opening?.Subject) ? opening.Subject : "SITREP 001 - GENERAL SITUATION";

        // The opening SITREP's row in the log: its subject and first line, or the subject alone without either (no ": ...").
        public static string OpeningRow(string text)
        {
            Briefing opening = Briefing.Parse(text);
            if (opening == null || string.IsNullOrWhiteSpace(opening.Subject))
                return OpeningSubject(null);
            string line = OpeningLine(opening);
            return string.IsNullOrWhiteSpace(line) || line == opening.Subject ? opening.Subject : $"{opening.Subject}: {line}";
        }

        // The opening SITREP in one line: its first section's first line, under the section's title ("GENERAL SITUATION: ...").
        public static string OpeningLine(Briefing opening)
        {
            foreach (var (title, lines) in opening.Sections)
                foreach (string line in lines)
                    if (!string.IsNullOrWhiteSpace(line))
                        return string.IsNullOrWhiteSpace(title) ? line.Trim() : $"{title.Trim()}: {line.Trim()}";
            return opening.Subject ?? "";
        }
    }
}
