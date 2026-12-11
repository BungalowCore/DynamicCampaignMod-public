using System;
using DynamicCampaignMod.Core.Sim;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Session
{
    // The campaign screen's clock (CampaignEnvironment) shows ours: it restarts at the campaign's start date
    // whenever the map loads (after a battle, too), and doesn't know about the time a battle took. Its DateTime
    // property can't be used for this: the getter clamps the seconds (reading it often freezes the clock) and
    // the setter never sets the day. So its fields are written one by one.
    // (0.22: the clock jitter fixed: it ran on by itself with the game's frame time (CampaignEnvironment.OnUpdate)
    // and was set back to ours every 0.25 s; at high time compression on a slow machine our simulation takes less than the
    // frame's time (CampaignSim.FrameBudgetSeconds), so the clock ran ahead and jumped back four times a second. Now its own
    // advance is skipped while a campaign runs (CampaignClockAdvancePatch) and it is set to ours every frame (Show): it
    // moves as our clock does, slower when the simulation can't keep up, never ahead nor back.)
    internal static class GameClock
    {
        // (0.22.1: a default time compression in the options, so as not to click 5 times every time it stops)
        // The game resumes a paused clock at x1, whatever it ran at: its Play/Pause (Space, the Play button, the Guide closing,
        // the error panel's "carry on", the game's stop-compression key) calls GameTime.StopTimeCompression. (Its + and - keys
        // and buttons call Increase/DecreaseTimeCompression instead: InputHandler, TimeCompressionViewModel; Patches/TimeStepPatch.) Each frame (Track) a clock that was paused and now runs at x1 has just been resumed:
        // it is set to ResumeSpeed, the option's speed, or with "As it last ran" (0) the speed it last ran at, x1 or faster.
        // A speed the player picks is left alone, and remembered: the time controls' + and - while paused too (Picked, from
        // Patches/TimeStepPatch: they unpause at the step next to the one kept). Not StopTimeCompression patched: the game
        // calls it when the campaign scene unloads (CampaignMain), so a speed would leak into the battle or the menus; nor
        // looked at while the game's menus show (Exit unloads the campaign behind them).
        // (Rework E1: no 2x on the campaign map) The map's steps, the resume option's choices too:
        // x1, x5, x10, x30, x100, x300, x1000, x3000 (Core/Sim/MapSpeeds; the time controls' + and - step through them on the
        // map: Patches/TimeStepPatch).
        public static System.Collections.Generic.IReadOnlyList<float> Speeds => MapSpeeds.Steps;

        // The player stepped the speed with the time controls' + or -: what they chose, not a resume.
        public static void Picked() => _wasPaused = false;

        // The speed it last ran at (x1 or faster), this game session; x1 to begin with.
        private static float _lastSpeed = 1;
        private static bool _wasPaused;

        // (Rework E1) Always one of the map's steps: an option saved before E1 (x2, x20, ...) is moved to the nearest step as the options
        // load (ModOptions.Load), and a speed it last ran at that is off the list (the game's own steps, GameFacts.MapSpeedSteps
        // missing) resumes at the nearest one.
        public static float ResumeSpeed =>
            MapSpeeds.Nearest(ModOptions.Current.ResumeSpeed > 0 ? ModOptions.Current.ResumeSpeed : _lastSpeed);

        // Once a frame while a campaign runs (CampaignDriver).
        public static void Track()
        {
            // (The game's menus over the map: Exit to the main menu unloads the campaign, x1, behind them.)
            if (Singleton<MenuSystemViewModel>.InstanceExists() && !(Singleton<MenuSystemViewModel>.Instance.CurrentWindow is BlankMenuView))
            {
                _wasPaused = false;
                return;
            }
            bool paused = GameTime.IsPaused();
            float speed = GameTime.TimeCompression;
            if (_wasPaused && !paused && Math.Abs(speed - 1) < 0.001f)
            {
                float resume = ResumeSpeed;
                if (Math.Abs(resume - 1) >= 0.001f)
                {
                    GameTime.SetTimeCompression(resume);
                    speed = resume;
                }
            }
            if (!paused && speed >= 1)
                _lastSpeed = speed;
            _wasPaused = paused;
        }

        // (0.22.1: the campaign comes back paused after a load or a battle; Space or Play then resumes it at
        // ResumeSpeed, not racing on behind the battle report or the loaded situation.)
        public static void StartPaused()
        {
            GameTime.Pause();
            _wasPaused = true;
        }

        // The screen's clock set to `now`, to the fraction of a second (its setters tell the time controls only what changed).
        public static void Show(DateTime now)
        {
            if (!Singleton<CampaignEnvironment>.InstanceExists())
                return;
            CampaignEnvironment clock = Singleton<CampaignEnvironment>.Instance;
            clock.Year = now.Year;
            clock.Month = now.Month;
            clock.Day = now.Day;
            clock.Hour = now.Hour;
            clock.Minutes = now.Minute;
            clock.Seconds = now.Second + now.Millisecond / 1000f;
            // (What its own advance sets too: the local time it shows, at no offset, and its hours as a number.)
            clock.TimeZoneAdjustedYear = now.Year;
            clock.TimeZoneAdjustedMonth = now.Month;
            clock.TimeZoneAdjustedDay = now.Day;
            clock.TimeZoneAdjustedHour = now.Hour;
            clock.UpdateHourMinSecVal();
        }
    }
}
