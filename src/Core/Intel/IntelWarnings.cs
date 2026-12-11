using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // ((Rework P7, package D: an alert line and the Intelligence screen) How an enemy warning (a graded
    // report with IntelReport.Warning set: a peak's or a landing's) is told to the player, pure, read by IntelReports.Keep, the fast-forward, the
    // Last stops, the PAUSED and FLASH lines:
    // - THE ALERT LINE (view 2): "Warning, C3: enemy forces are massing ..." for a peak (kind Contact), "Landing warning, B2: the enemy
    //   is preparing ..." / "Landing imminent, B2: a landing at ..." for a landing (kind Landing); level Alert, flagged SideMessage.IntelWarning;
    //   it pauses by his Alerts box (PauseChoices) and ALWAYS stops a fast-forward (FastForwardStop.IntelWarning, no switch). One stop a
    //   message: a PORT's "landing imminent" is filed as BaseThreatened, as before P7, but stops whatever that switch says.
    // - CAREER (D3): the place the report NAMES decides, a wrong report by its wrong place: a port by Career.CommandsBase, a beach by his port
    //   nearest to it, a peak's sea area by the sector over its point (inside his post, or the sector his post lies in). Outside his command:
    //   a Routine line "Outside your command: intelligence warns of ... (C3).", no alert, no pause, no stop.
    // - THE PAUSED LINE: "An enemy warning paused the clock: see Intelligence."; THE FLASH LINE (view 1): "C3 · Signals intercept:
    //   enemy forces are massing ..."; THE LAST STOPS (view 2): the kind "An enemy warning", its line the warning's own sentence.
    // - NO DOUBLE STOP (D4): the Admiralty's offer against a landing within NoDoubleStopHours of a landing warning told to him does not stop a
    //   fast-forward again (FastForward.Admiralty).
    internal static class IntelWarnings
    {
        public const string PausedLine = "An enemy warning paused the clock: see Intelligence.";
        // (Proposed) The Admiralty's landing offer this soon after a landing warning stops no fast-forward.
        public const double NoDoubleStopHours = 1;

        // ((The Texts window)The stage words are the code's own, told before the campaign's sentence (IntelTexts.Entry.Lead), so they
        // are always there to cut.)
        private const string ReadyWords = IntelTexts.ReadyWords, ImminentWords = IntelTexts.ImminentWords, GroupWords = "a surface group of ";

        // "Warning", "Landing warning" or "Landing imminent".
        public static string Headline(IntelReport report) =>
            report.Warning == WarningKind.Peak ? "Warning" : report.LandingStage >= 3 ? "Landing imminent" : "Landing warning";

        // The source's words of the report's text ("Signals intercept"), or its source.
        public static string SourceWords(IntelReport report)
        {
            string text = report.Text ?? "";
            int colon = text.IndexOf(": ", StringComparison.Ordinal);
            return colon > 0 ? text.Substring(0, colon) : report.Source ?? "";
        }

        // What the report says, without its source's words and a landing's stage words, its first letter small: "enemy forces are massing
        // against our ships in the Norwegian Sea, expected within about 12 hours.", "the enemy is preparing a landing against Lerwick, ...".
        public static string Body(IntelReport report)
        {
            string text = (report.Text ?? "").Trim();
            int colon = text.IndexOf(": ", StringComparison.Ordinal);
            string body = colon > 0 ? text.Substring(colon + 2) : text;
            foreach (string stage in new[] { ReadyWords, ImminentWords })
                if (body.StartsWith(stage, StringComparison.OrdinalIgnoreCase))
                    body = body.Substring(stage.Length);
            return Small(body.Trim());
        }

        // The message line: "Warning, C3: enemy forces are massing ...".
        public static string Line(IntelReport report) => $"{Headline(report)}, {report.Grade}: {Body(report)}";

        // The FLASH line: "C3 · Signals intercept: enemy forces are massing against our ships in the Norwegian Sea, expected within about 12 hours".
        public static string Flash(IntelReport report) => $"{report.Grade} · {SourceWords(report)}: {TopBarView.FirstSentence(Body(report))}";

        // A told warning's FLASH line, by its report (still kept: SideReports.ReportsKept); else the message's first sentence.
        public static string Flash(CampaignState state, SideMessage message)
        {
            IntelReport report = ReportOf(state, message);
            return report != null ? Flash(report) : TopBarView.FirstSentence(message?.Text);
        }

        // The report a message tells, or null.
        public static IntelReport ReportOf(CampaignState state, SideMessage message)
        {
            if (message == null || message.IntelReport == 0 || state?.IntelReports == null || !state.IntelReports.Sides.TryGetValue(message.SideId ?? "", out SideReports side))
                return null;
            for (int i = side.Reports.Count - 1; i >= 0; i--)
                if (side.Reports[i].Id == message.IntelReport)
                    return side.Reports[i];
            return null;
        }

        // A warning's Last stops line, its own sentence (view 2): "Enemy forces are massing against our ships in the Norwegian Sea."; null for
        // any other message (the stop keeps its text).
        // ((The Texts window)With `state`, its time cut by the report's own WhenText, not by a word a campaign's sentence may not have.)
        public static string StopLine(SideMessage message) => StopLine(null, message);

        public static string StopLine(CampaignState state, SideMessage message)
        {
            if (message == null || !message.IntelWarning)
                return null;
            string text = message.Text ?? "";
            int colon = text.IndexOf(": ", StringComparison.Ordinal);
            string body = TopBarView.FirstSentence(colon > 0 ? text.Substring(colon + 2) : text);
            string when = ReportOf(state, message)?.WhenText;
            if (when == null)
            {
                // (An older save's report, or none kept: by the mod's words, as before.)
                int expected = body.IndexOf(", expected", StringComparison.Ordinal);
                if (expected > 0)
                    body = body.Substring(0, expected);
            }
            else
                body = WithoutWhen(body, when);
            return body.Length == 0 ? null : char.ToUpperInvariant(body[0]) + body.Substring(1) + ".";
        }

        // A sentence without its time clause: "…against Sasebo, expected within about 20 hours" → "…against Sasebo". The clause is the time and
        // the few words after the last comma before it ("expected", "due", "expected to sail"); a time inside the sentence's own words ("A landing
        // at Sasebo is expected within about 6 hours") stays, as it did.
        internal static string WithoutWhen(string sentence, string when)
        {
            int at = when.Length == 0 ? -1 : sentence.LastIndexOf(when, StringComparison.Ordinal);
            if (at < 0)
                return sentence;
            string before = sentence.Substring(0, at);
            int comma = before.LastIndexOf(", ", StringComparison.Ordinal);
            if (comma < 0 || before.Substring(comma + 2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length > 3)
                return sentence;
            return (before.Substring(0, comma) + sentence.Substring(at + when.Length)).Trim();
        }

        // The PAUSED line for a message the clock paused for: a warning's own, else the message's text.
        public static string Paused(SideMessage message) => message?.IntelWarning == true ? PausedLine : message?.Text;

        // (D3) Whether the place the report names lies outside his command: only in Career with a post.
        public static bool OutsideHisCommand(CampaignState state, IntelReport report)
        {
            CommandTree tree = state?.Command;
            if (!Career.On(state) || tree == null || !tree.HasPost)
                return false;
            if (report.Warning == WarningKind.Landing)
            {
                string port = report.BaseId ?? (report.Area is GeoPoint beach ? NearestPortOfHis(state, beach)?.id : null);
                return port != null && !Career.CommandsBase(state, port);
            }
            if (!(report.Area is GeoPoint at) || !(tree.SectorAt(state, at) is CommandNode sector))
                return false;
            return !tree.Inside(sector) && tree.SectorOf(tree.PlayerNode)?.Id != sector.Id;
        }

        // His side's port (a naval base or a port) nearest to a point, else his nearest base; null with none.
        public static BaseDefinition NearestPortOfHis(CampaignState state, GeoPoint point)
        {
            BaseDefinition best = null, bestAny = null;
            double bestNm = double.MaxValue, bestAnyNm = double.MaxValue;
            foreach (BaseDefinition b in state.Definition?.bases ?? new List<BaseDefinition>())
            {
                if (!state.IsPlayerSide(state.OwnerOf(b.id)))
                    continue;
                double nm = GeoPoint.DistanceNm(point, state.Position(b));
                if (nm < bestAnyNm)
                {
                    bestAny = b;
                    bestAnyNm = nm;
                }
                if (b.kind != BaseKind.AirBase && nm < bestNm)
                {
                    best = b;
                    bestNm = nm;
                }
            }
            return best ?? bestAny;
        }

        // (D3, view 2's Career inset) "Outside your command: intelligence warns of enemy forces massing in the Norwegian Sea (C3)."
        public static string OutsideLine(CampaignState state, IntelReport report)
        {
            string place = report.Place ?? (report.BaseId != null ? state.Base(report.BaseId)?.name : null);
            // ((The Texts window) Its sentence the campaign's own or the mod's, Intel/IntelTexts.)
            CampaignDefinition d = state?.Definition;
            if (report.Warning == WarningKind.Peak)
                return IntelTexts.Say(d, "intel.outsideMassing", ("sea", place != null ? $"the {Bare(place)}" : "a sea area"), ("grade", report.Grade));
            string key = report.LandingStage >= 3 ? "intel.outsideImminent" : report.BaseId != null ? "intel.outsideLandingPort" : "intel.outsideLandingBeach";
            return IntelTexts.Say(d, key, ("place", place ?? "our coast"), ("grade", report.Grade));
        }

        // (D4) A landing warning about `baseId` told to his side as an alert within NoDoubleStopHours, that stopped or paused the clock. Walks the
        // Messages feed back only that far. (Tied to the landing it warned of: the port the report names, a beach's by his
        // port nearest to it (the Admiralty's order follows the report, a wrong port included), so a second landing's offer still stops. And only
        // when the clock stopped since the warning (a stop or pause recorded in Last stops at or after it): a warning told at normal speed with
        // his Alerts box unticked paused nothing, so the offer that follows still stops a run.)
        // ((Rework P9, B3) Whether `sideId` was warned of a landing at `baseId` in the last `hours` (a graded landing warning naming it, a wrong
        // one too: what the side believes): the allied deliveries keep away from it (AI/AlliedWar.UnderAttack). Read here so that no AI code reads
        // the reports itself (IntelReportTests.TheAiSidesReportsAreStoredNotUsed).
        public static bool LandingWarnedWithin(CampaignState state, string sideId, string baseId, double hours)
        {
            if (state == null || sideId == null || baseId == null)
                return false;
            foreach (IntelReport r in state.IntelReports.Of(sideId).Reports)
                if (r.Warning == WarningKind.Landing && r.BaseId == baseId && r.At <= state.Now && (state.Now - r.At).TotalHours <= hours)
                    return true;
            return false;
        }

        public static bool LandingWarnedLately(CampaignState state, string baseId)
        {
            List<SideMessage> feed = state?.Feed;
            if (feed == null || baseId == null)
                return false;
            for (int i = feed.Count - 1; i >= 0; i--)
            {
                SideMessage m = feed[i];
                if ((state.Now - m.At).TotalHours > NoDoubleStopHours)
                    break;
                if (m.IntelWarning && m.Level == MessageLevel.Alert && m.Kind == MessageKind.Landing && m.At <= state.Now
                    && WarnedPort(state, m) == baseId && ClockStoppedSince(state, m.At))
                    return true;
            }
            return false;
        }

        // The port a landing warning's report names, a beach's by his port nearest to it; null with its report gone.
        public static string WarnedPort(CampaignState state, SideMessage message)
        {
            IntelReport report = ReportOf(state, message);
            if (report == null)
                return null;
            return report.BaseId ?? (report.Area is GeoPoint beach ? NearestPortOfHis(state, beach)?.id : null);
        }

        // Whether the clock stopped (a fast-forward's end) or paused for him at or after `at` (every such stop is recorded in Last stops).
        private static bool ClockStoppedSince(CampaignState state, DateTime at)
        {
            for (int i = state.LastStops.Count - 1; i >= 0; i--)
                if (state.LastStops[i].At >= at)
                    return true;
            return false;
        }

        // ((Rework P7, package U, view 3) The away report's line under ENEMY WARNING: "A warning stopped the fast-forward: enemy
        // forces are massing against our ships in the Norwegian Sea, expected within about 12 hours (C3, possibly true).")
        public static string StopSentence(IntelReport report)
        {
            string body = Body(report).TrimEnd('.', ' ');
            string credibility = IntelBoard.CredibilityWords[Math.Max(0, Math.Min(5, report.Credibility - 1))].ToLowerInvariant();
            return $"A warning stopped the fast-forward: {body} ({report.Grade}, {credibility}).";
        }

        // (View 3) A report as the away report's Intelligence block lists it, short: a warning "WARNING. Enemy forces massing, Norwegian Sea,
        // within about 12 hours." / "LANDING WARNING. Lerwick, within about 20 hours." / "LANDING IMMINENT. ..." (a beach "Coast south of
        // ..."); any other its text without its source's words (a group at sea's without "a surface group of": "5 ships sailed from ...").
        // "Unverified." after a low grade (D-F or 4-6), as its card's stamp.
        public static string Short(CampaignState state, IntelReport report)
        {
            string text;
            if (report.Warning != WarningKind.None)
            {
                string head = report.Warning == WarningKind.Peak ? "WARNING" : report.LandingStage >= 3 ? "LANDING IMMINENT" : "LANDING WARNING";
                // ((The Texts window)Its time as the report keeps it; an older save's from the mod's words, as before.)
                string when = report.WhenText;
                if (when == null)
                {
                    string raw = report.Text ?? "";
                    int expected = raw.IndexOf("expected ", StringComparison.Ordinal);
                    when = expected >= 0 ? raw.Substring(expected + "expected ".Length).TrimEnd('.', ' ') : null;
                }
                else if (when.Length == 0)
                    when = null;
                string place = report.Place ?? (report.BaseId != null ? state?.Base(report.BaseId)?.name : null);
                string what = report.Warning == WarningKind.Peak
                    ? $"Enemy forces {(report.Vague ? "believed massing" : "massing")}, {IntelBoard.SeaArea(place)}"
                    : report.Vague ? $"In the area of {place ?? "our coast"}" : Capital(Bare(place ?? "our coast"));
                text = $"{head}. {what}{(when != null ? $", {when}" : "")}.";
            }
            else
            {
                string raw = (report.Text ?? "").Trim();
                int colon = raw.IndexOf(": ", StringComparison.Ordinal);
                string body = colon > 0 ? raw.Substring(colon + 2) : raw;
                // ((View 3's short rows) "5 ships sailed from Severomorsk, heading SW", not "A surface group of 5 ships ...".)
                if (body.StartsWith(GroupWords, StringComparison.OrdinalIgnoreCase))
                    body = body.Substring(GroupWords.Length);
                text = Capital(body);
            }
            return IntelBoard.Unverified(report.Reliability, report.Credibility) ? $"{text} Unverified." : text;
        }

        // A report's date-time group as the away report lists it: "221405Z".
        public static string Dtg(DateTime at) => at.ToString("ddHHmm", System.Globalization.CultureInfo.InvariantCulture) + "Z";

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text ?? "" : char.ToUpperInvariant(text[0]) + text.Substring(1);

        private static string Small(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text.Substring(1);

        // A sea area's name without its own "the" ("the Norwegian Sea" and "Norwegian Sea" both read "the Norwegian Sea").
        private static string Bare(string place) => place.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? place.Substring(4) : place;
    }
}
