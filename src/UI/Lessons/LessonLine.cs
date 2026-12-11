using System;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Tutorial
{
    // ((Tutorial lessons: a locked click is refused with one line) The refused
    // line on its own strip under the top bar, the way the FLASH and PAUSED lines are shown (TopBar.xaml: the strip, its tag in the mod's orange
    // with dark text, "LESSON"), instead of the game's alert. The game's alert hands it here (Game/Session/GameAlerts.Intercept, set by
    // CampaignUI while the campaign map is up), so the one place that builds the sentence stays Core/Sim/Lessons.Refused; a window with its own
    // message line keeps showing it there. Shown for Seconds of wall time, or until the next refusal takes its place; the top bar's tick asks At,
    // one comparison, nothing per frame.
    internal sealed class LessonLine
    {
        public const double Seconds = 8;
        private string _text;
        private double _until;

        // Take `text` if it is a lesson's refused line (Lessons.IsRefusal) at wall time `now` (seconds); true if taken, so the game's alert is
        // not raised for it.
        public bool Take(CampaignState state, string text, double now)
        {
            if (!Lessons.IsRefusal(state, text))
                return false;
            _text = text;
            _until = now + Seconds;
            return true;
        }

        // The line shown at `now`, or null (none taken, or its time is up, or the lessons ended).
        public string At(CampaignState state, double now) => _text != null && now < _until && Lessons.Running(state) ? _text : null;
    }
}
