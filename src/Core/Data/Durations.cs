using System;

namespace DynamicCampaignMod.Core.Data
{
    internal static class Durations
    {
        // How long until `until`, in campaign time, as a countdown: "2 h 05 min", "12 min", "under a minute", "now"
        // (minutes rounded up, so nothing reads "0 min" before it is due).
        public static string Countdown(DateTime until, DateTime now)
        {
            TimeSpan left = until - now;
            if (left <= TimeSpan.Zero)
                return "now";
            if (left.TotalMinutes < 1)
                return "under a minute";
            int minutes = (int)Math.Ceiling(left.TotalMinutes - 1e-9);
            return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00} min";
        }

        // "ready in 12 min", or "ready now" once due.
        public static string ReadyIn(DateTime until, DateTime now)
        {
            string left = Countdown(until, now);
            return left == "now" ? "ready now" : $"ready in {left}";
        }
    }
}
