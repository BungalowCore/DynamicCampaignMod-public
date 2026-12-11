using System;
using System.Diagnostics;
using System.Threading;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Game.Session
{
    // Reports a freeze: the campaign driver marks each part of its frame (Enter/Leave); a background thread checks
    // every second and, when one part has run for more than StuckSeconds, logs which (and the simulation's step,
    // CampaignSim.Step, and the campaign time), once per freeze, then how long it took if it ever ends. The game
    // hanging leaves nothing in its logs otherwise.
    internal static class Watchdog
    {
        private const double StuckSeconds = 5;

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static volatile string _part;
        private static long _since;
        private static volatile bool _reported;
        private static Thread _thread;

        // ((Audit L10) The campaign time, said with a freeze: kept as ticks and formatted only in the report (a formatted string
        // every frame before). 0 while none.
        private static long _campaignTicks;

        public static DateTime CampaignTime
        {
            set => Interlocked.Exchange(ref _campaignTicks, value.Ticks);
        }

        public static void Enter(string part)
        {
            _since = Clock.ElapsedMilliseconds;
            _reported = false;
            _part = part;
            if (_thread == null)
            {
                _thread = new Thread(Watch) { IsBackground = true, Name = "Dynamic Campaign watchdog" };
                _thread.Start();
            }
        }

        public static void Leave()
        {
            if (_reported)
                Plugin.Log.LogWarning($"Watchdog: {_part} came back after {(Clock.ElapsedMilliseconds - _since) / 1000.0:0.0} s.");
            _part = null;
            _reported = false;
        }

        private static void Watch()
        {
            while (true)
            {
                Thread.Sleep(1000);
                try
                {
                    string part = _part;
                    if (part == null || _reported || (Clock.ElapsedMilliseconds - _since) / 1000.0 < StuckSeconds)
                        continue;
                    _reported = true;
                    long ticks = Interlocked.Read(ref _campaignTicks);
                    Plugin.Log.LogError($"Watchdog: stuck in {part} for {(Clock.ElapsedMilliseconds - _since) / 1000.0:0} s"
                                        + (CampaignSim.Step != null ? $" (simulation step {CampaignSim.Step})" : "")
                                        + (ticks > 0 ? $", campaign time {new DateTime(ticks):yyyy-MM-dd HH:mm}Z" : "") + ".");
                }
                catch
                {
                    // Never let the watchdog itself fail the game.
                }
            }
        }
    }
}
