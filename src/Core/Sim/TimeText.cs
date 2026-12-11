using System;
using System.Globalization;

namespace DynamicCampaignMod.Core.Sim
{
    // Campaign times as the player reads them (0.22: there were seven formats, "06-04" read as 6 April, a deadline
    // to act on written as a date-time group): one human format everywhere, "4 Jun 13:00Z", or "13:00Z" alone for a time on
    // the day it is now; with the year where it matters ("4 Jun 1985 13:00Z": saves, the war's end). Always in English
    // whatever the PC's language. The date-time group (041300ZJUN85, ContactBriefing.Dtg) stays in the briefing paper's
    // header only. Z is GMT (the Guide says so).
    internal static class TimeText
    {
        private static readonly CultureInfo English = CultureInfo.InvariantCulture;

        // "13:00Z".
        public static string Clock(DateTime when) => when.ToString("HH:mm", English) + "Z";

        // "4 Jun".
        public static string Day(DateTime when) => when.ToString("d MMM", English);

        // "4 Jun 13:00Z".
        public static string At(DateTime when) => $"{Day(when)} {Clock(when)}";

        // "13:00Z" on the day of `now`, else "4 Jun 13:00Z".
        public static string At(DateTime when, DateTime now) => when.Date == now.Date ? Clock(when) : At(when);

        // "4 Jun 1985 13:00Z".
        public static string Dated(DateTime when) => $"{when.ToString("d MMM yyyy", English)} {Clock(when)}";

        // (0.22: "Falls in 3.2 h" in decimal hours) A time left, to the minute: "3 h 12 min", "4 h",
        // "12 min" ("under a minute" below half a minute, not "1 min" for a time that is now).
        public static string Span(double hours)
        {
            int minutes = Minutes(hours);
            if (minutes == 0)
                return "under a minute";
            int h = minutes / 60, m = minutes % 60;
            return h == 0 ? $"{m} min" : m == 0 ? $"{h} h" : $"{h} h {m} min";
        }

        // When something `hours` from `now` comes, and how long that is: "13:00Z (3 h 12 min)" ("5 Jun 01:00Z (13 h)" on another day);
        // both to the same minute; "now" when that is under a minute.
        public static string Countdown(DateTime now, double hours) =>
            Minutes(hours) == 0 ? "now" : $"{At(now.AddMinutes(Minutes(hours)), now)} ({Span(hours)})";

        // (Rework A: build times in half days, Shipyards.DaysOf) A time of days: "1 day", "1.5 days", "5 days"; under a day in hours
        // ("12 h", Span).
        public static string Days(double days) =>
            days < 1 ? Span(days * 24) : days == 1 ? "1 day" : $"{days.ToString("0.#", English)} days";

        private static int Minutes(double hours) => (int)Math.Round(Math.Max(0, hours) * 60);
    }
}
