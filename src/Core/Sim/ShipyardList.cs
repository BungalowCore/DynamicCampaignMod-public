using System;
using System.Globalization;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.7) The Shipyard window's pure part (UI/Strategy/ProcurementViewModel): its short texts,
    // each with the integer it is rebuilt by (the Q rules' perf: a text made again only when what it shows changes).
    internal static class ShipyardList
    {
        private static readonly CultureInfo English = CultureInfo.InvariantCulture;

        // The minutes from `now` to `when`, rounded up (an arrival 2 d 03:59:10 away reads 2 d 4 h, its key changes as the clock minute starts).
        public static int MinutesTo(DateTime now, DateTime when)
        {
            long ticks = (when - now).Ticks;
            return ticks <= 0 ? 0 : (int)Math.Min(int.MaxValue, (ticks + TimeSpan.TicksPerMinute - 1) / TimeSpan.TicksPerMinute);
        }

        // "in 2 d 4 h", "in 5 h 12 min", "in 40 min", "now": an arrival as the requisitions and ON ORDER write it.
        public static string In(int minutes)
        {
            if (minutes <= 0)
                return "now";
            int days = minutes / (24 * 60), hours = minutes / 60 % 24, rest = minutes % 60;
            if (days > 0)
                return hours > 0 ? $"in {days} d {hours} h" : $"in {days} d";
            return hours > 0 ? (rest > 0 ? $"in {hours} h {rest} min" : $"in {hours} h") : $"in {rest} min";
        }

        // The integer In's text is made by: the days and hours from a day on (the minutes don't show), else the minutes.
        public static int InKey(int minutes)
        {
            if (minutes <= 0)
                return 0;
            int days = minutes / (24 * 60);
            return days > 0 ? 1_000_000 + days * 100 + minutes / 60 % 24 : minutes;
        }

        // "14 d", "1.5 d": a build time in the catalogue's BUILD column (the half days the shipyard works in).
        public static string Days(double days) => $"{days.ToString("0.#", English)} d";

        // "118 pts", "−20 pts" (U+2212 for a minus, the Q rules').
        public static string Points(int points) => points < 0 ? $"−{-(long)points:N0} pts" : $"{points:N0} pts";
    }
}
