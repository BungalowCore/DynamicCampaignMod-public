using System;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Session
{
    // (Every toast the mod raises on the campaign map: the game's own RaiseAlert, then the game's event log
    // (newest first) kept to its newest Kept. Nothing took any out, so it grew for as long as the map stayed up. Our messages stay in our
    // Messages panel (CampaignState.Feed). (A battle's toasts, BattleSession, go to the battle's own log, made anew with each battle.)
    internal static class GameAlerts
    {
        public const int Kept = 100;

        // ((Tutorial lessons) Set by the campaign screen while it is up: a line it shows itself (a
        // lesson's refused line, on the LESSON strip under the top bar: UI/Lessons/LessonLine) returns true and is not raised as the game's alert.
        internal static Func<string, bool> Intercept;

        public static void Raise(string text)
        {
            if (Intercept?.Invoke(text) == true)
                return;
            CampaignViewModel campaign = Singleton<CampaignViewModel>.Instance;
            if (campaign == null)
                return;
            campaign.RaiseAlert(text);
            var alerts = campaign.EventLog?.Alerts;
            while (alerts != null && alerts.Count > Kept)
                alerts.RemoveAt(alerts.Count - 1);
        }
    }
}
