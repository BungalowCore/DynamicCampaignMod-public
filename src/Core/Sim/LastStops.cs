using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1g-3b: the Options keep a Last stops panel; the campaign records the last stops per kind, saved) Each time the
    // clock stopped for the player is recorded (CampaignState.LastStops, saved): when, its kind (the Options' event row it belongs to,
    // StandingOrders.Event.Key) and a one-line reason, the message the player saw; the last PerKind of each kind kept. Recorded where the clock
    // stops: a fast-forward's end (FastForward.End: its banner's line), a message pausing the clock at normal speed (Game/Session/
    // CampaignDriver: its toast), a war-will pause, an Admiralty outcome's paper, the war decided. The Options show them: a "last time" cell
    // per row of the Clock and alerts table (Cell: "today 04:12Z, near Sasebo", "yesterday 18:00Z", "day 2", "never") and the Last stops
    // panel, newest first (Newest).
    internal static class LastStops
    {
        // The kinds: one per row of the Clock and alerts table, kept in saves by these names.
        public const string Contact = "contact", ImportantBattle = "important-battle", Results = "battle-results", Raids = "raids", Air = "air",
            Admiralty = "admiralty", NeedsOrders = "needs-orders", Groups = "groups", Fleet = "fleet", War = "war-and-career", Alerts = "alerts",
            BaseAttacked = "base-attacked", BaseThreatened = "base-threatened", Fronts = "fronts", Supply = "supply";
        // ((Rework P7, package D, my call told to him: "a new kind 'An enemy warning' in Last stops", no new tick box) The one kind with no row of
        // the Clock and alerts table: a warning pauses by the Alerts box and always stops a fast-forward. Named by WarningName.
        public const string Warning = "enemy-warning";
        public const string WarningName = "An enemy warning";

        // A kind's name in the Last stops panel: its table row's, the warning's own, else the key.
        public static string Name(string kind) => kind == Warning ? WarningName : StandingOrders.Events.FirstOrDefault(e => e.Key == kind)?.Name ?? kind;

        // Kept per kind.
        public const int PerKind = 5;
        // A reason longer than this is cut at a word ("...").
        public const int MostChars = 160;
        // A place named when the nearest base is this close, else "at sea".
        public const double NearNm = 250;

        // The kind a fast-forward's stop belongs to; null for the run's own ends (its date, its operation, the player's STOP, a panel holding
        // the clock, a failure), which are no event's.
        public static string KindOf(FastForwardStop stop) => stop switch
        {
            FastForwardStop.ImportantBattle => ImportantBattle,
            FastForwardStop.AnyContact => Contact,
            FastForwardStop.AdmiraltyOffer or FastForwardStop.AdmiraltyPhase => Admiralty,
            FastForwardStop.BaseAttacked => BaseAttacked,
            FastForwardStop.RaidInbound => Raids,
            FastForwardStop.ConvoyAttacked or FastForwardStop.LaneAttacked => Supply,
            FastForwardStop.GroupIdle or FastForwardStop.LowFuel or FastForwardStop.OutOfFuel or FastForwardStop.LowAmmo => Groups,
            FastForwardStop.DeliveryArrived => Fleet,
            FastForwardStop.FrontMoved => Fronts,
            FastForwardStop.BaseThreatened => BaseThreatened,
            FastForwardStop.CommanderNeedsOrders => NeedsOrders,
            FastForwardStop.WarWillThreshold or FastForwardStop.PeaceOffer or FastForwardStop.Award or FastForwardStop.Career or FastForwardStop.WarDecided => War,
            FastForwardStop.BaseLost or FastForwardStop.LandingAshore or FastForwardStop.LandingBeaten => Alerts,
            FastForwardStop.IntelWarning => Warning,
            _ => null,
        };

        // The kind of a message that paused the clock at normal speed: the stop it is marked as where it is told (SideMessage.Stops), else
        // the switch that paused it (PauseChoices: a contact, a raid, the other alerts; the Admiralty's, battle, supply, fleet and air news).
        public static string KindOf(SideMessage message)
        {
            if (message == null)
                return null;
            if (KindOf(message.Stop) is string marked)
                return marked;
            // ((Rework P7, package D) A warning's own kind (a port's imminent landing is marked BaseThreatened, above).)
            if (message.IntelWarning)
                return Warning;
            if (message.Level == MessageLevel.Alert)
                return message.Kind == MessageKind.Contact ? Contact : message.Raid ? Raids : Alerts;
            return message.Kind switch
            {
                MessageKind.Admiralty => Admiralty,
                MessageKind.Battle => Results,
                MessageKind.Supply => Supply,
                MessageKind.Fleet or MessageKind.Production => Fleet,
                MessageKind.Air => Air,
                _ => null,
            };
        }

        // The message among `messages` the clock paused for, as the toasts come: a contact first (it always pauses, and waits for the
        // player), else the first alert, else the first notice, of those that paused it (`pauses`: ModOptions.Pauses).
        public static SideMessage PausedFor(IEnumerable<SideMessage> messages, Func<SideMessage, bool> pauses)
        {
            List<SideMessage> pausing = messages.Where(m => m != null && pauses(m)).ToList();
            // ((Rework P7, package D) A peak's warning (kind Contact) is no contact waiting for him.)
            return pausing.FirstOrDefault(m => m.Kind == MessageKind.Contact && m.Level == MessageLevel.Alert && !m.IntelWarning)
                   ?? pausing.FirstOrDefault(m => m.Level == MessageLevel.Alert) ?? pausing.FirstOrDefault();
        }

        // ((M1g-3b) Counts every stop recorded, in any campaign: the Options read their cells and panel again when it moves.)
        public static int Revision { get; private set; }

        // A stop recorded now (its kind's oldest beyond PerKind dropped); null when it is no event's or says nothing.
        public static ClockStop Record(CampaignState state, string kind, bool fastForward, string text, GeoPoint? where)
        {
            if (state == null || string.IsNullOrEmpty(kind) || string.IsNullOrWhiteSpace(text))
                return null;
            var stop = new ClockStop { At = state.Now, Kind = kind, FastForward = fastForward, Text = OneLine(text), Place = where is GeoPoint p ? Near(state, p) : null };
            Revision++;
            state.LastStops.Add(stop);
            List<ClockStop> ofKind = state.LastStops.Where(s => s.Kind == kind).ToList();
            for (int i = 0; i < ofKind.Count - PerKind; i++)
                state.LastStops.Remove(ofKind[i]);
            return stop;
        }

        // ((Rework P7, package D) The clock paused at normal speed for a message (the driver's toasts): under its kind, with its text, a warning's
        // own sentence (Intel/IntelWarnings.StopLine).)
        public static ClockStop RecordPaused(CampaignState state, SideMessage message) =>
            message == null ? null : Record(state, KindOf(message), false, Intel.IntelWarnings.StopLine(state, message) ?? message.Text, message.Where);

        // The clock paused at normal speed for an Admiralty order's or operation's outcome (its paper holds the clock): the newest of ours.
        public static ClockStop RecordOutcome(CampaignState state)
        {
            OrderOutcome last = state?.Outcomes.LastOrDefault(o => o.SideId == state.PlayerSideId);
            // ((Rework SAR) An enemy commander captured (OrderOutcome.Captured) is no order: its own words, never "carried out".)
            return last == null ? null
                : Record(state, Admiralty, false, last.Captured != null ? $"{last.Title}." : $"Admiralty: {last.Title}, {FastForward.Status(last.Status)}.", last.Where);
        }

        // The clock paused at normal speed for the war's will (pressure, the talks opening, a peace offer: WarWillState.PauseNow): the alert
        // told with it (marked where WarEnding tells it: WarWillThreshold, PeaceOffer), else what it is.
        public static ClockStop RecordWarWill(CampaignState state)
        {
            if (state == null)
                return null;
            SideMessage said = state.Messages.LastOrDefault(m => state.IsPlayerSide(m.SideId)
                                                                 && (m.Stop == FastForwardStop.WarWillThreshold || m.Stop == FastForwardStop.PeaceOffer));
            bool offer = state.WarWill.Offer is PeaceOffer o && !state.IsPlayerSide(o.SideId) && o.At == state.Now;
            return Record(state, War, false, said?.Text ?? (offer ? "The enemy offers peace." : "A war-will threshold is crossed."), null);
        }

        // The message's first line, its spaces as one, cut at a word past MostChars.
        public static string OneLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "";
            string line = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()
                                             ?.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries) ?? new string[0]);
            if (line.Length <= MostChars)
                return line;
            int cut = line.LastIndexOf(' ', MostChars - 3);
            return line.Substring(0, cut > MostChars / 2 ? cut : MostChars - 3).TrimEnd(',', ';', ':', ' ') + "...";
        }

        // "near Sasebo" (the nearest base within NearNm: a place on the chart, whoever holds it), else "at sea".
        public static string Near(CampaignState state, GeoPoint point)
        {
            BaseDefinition nearest = state.Definition?.bases?.OrderBy(b => GeoPoint.DistanceNm(point, state.Position(b))).FirstOrDefault();
            return nearest != null && GeoPoint.DistanceNm(point, state.Position(nearest)) <= NearNm ? $"near {nearest.name}" : "at sea";
        }

        // A kind's newest stop, or null.
        public static ClockStop Last(CampaignState state, string kind) => state?.LastStops.LastOrDefault(s => s.Kind == kind);

        // When, against the campaign's clock now: "today 04:12Z", "yesterday 18:00Z", else the war's day, "day 2".
        public static string When(CampaignState state, DateTime at)
        {
            DateTime now = state.Now;
            if (at.Date == now.Date)
                return $"today {TimeText.Clock(at)}";
            if (at.Date == now.Date.AddDays(-1))
                return $"yesterday {TimeText.Clock(at)}";
            return $"day {WarPapers.DayOfWar(state, at)}";
        }

        // The Clock and alerts table's "last time" cell, short to stay on its line ((M1g-3b)): today the time and the place, "04:12Z,
        // near Sasebo"; "yesterday 18:00Z"; "day 2"; or "never". (The panel and the cell's tooltip give When and the place in full.)
        public static string Cell(CampaignState state, string kind)
        {
            if (!(Last(state, kind) is ClockStop stop))
                return "never";
            if (stop.At.Date != state.Now.Date)
                return When(state, stop.At);
            return TimeText.Clock(stop.At) + (stop.Place == null ? "" : $", {stop.Place}");
        }

        // When and where in full: "today 04:12Z, near Sasebo" (the panel's lines, the cell's tooltip).
        public static string WhenWhere(CampaignState state, ClockStop stop) => When(state, stop.At) + (stop.Place == null ? "" : $", {stop.Place}");

        // The stops of the kinds `shown` lets through (all with null), newest first.
        public static List<ClockStop> Newest(CampaignState state, Func<string, bool> shown = null)
        {
            if (state == null)
                return new List<ClockStop>();
            var list = new List<ClockStop>();
            for (int i = state.LastStops.Count - 1; i >= 0; i--)
                if (shown == null || shown(state.LastStops[i].Kind))
                    list.Add(state.LastStops[i]);
            return list.OrderByDescending(s => s.At).ToList();
        }

        // How a stop is told in the panel: "paused" or "stopped a fast-forward".
        public static string How(ClockStop stop) => stop.FastForward ? "stopped a fast-forward" : "paused the clock";
    }
}
