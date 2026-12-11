using System.Collections.Generic;
using BepInEx.Logging;

namespace DynamicCampaignMod
{
    // ((Rework Q1.2) The mod's entry point as the view models see it: its log (the real one is made by the game's mod loader, src/Plugin.cs).
    // Every error and warning logged is kept, so a test fails on a command that caught and logged an exception (ViewModel.Command).)
    public class Plugin
    {
        internal static readonly ManualLogSource Log = MakeLog();
        internal static string Disabled;
        // ((Rework Q4.3) What the start screen and the save list read.)
        public const string Version = "1.0", Label = "1.0";
        public static readonly List<string> Problems = new List<string>();

        private static ManualLogSource MakeLog()
        {
            var log = new ManualLogSource("UI.Tests");
            log.LogEvent += (_, e) =>
            {
                if (e.Level == LogLevel.Error || e.Level == LogLevel.Warning || e.Level == LogLevel.Fatal)
                    lock (Problems)
                        Problems.Add($"{e.Level}: {e.Data}");
            };
            return log;
        }
    }

    // ((Custom weapons, the Career builder) What the build writes for the code (DynamicCampaignMod.csproj's WriteBuildInfo), as Kit/GameTheme reads it.)
    internal static class BuildInfo
    {
        public static readonly bool DevTools = false;
    }
}
