using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    // --- Where the frames go (0.25, Battle AI package L3: against a freeze every game minute at time compression) ---
    // The half-second watcher's parts timed lap by lap (TickStart, Lap, TickEnd), the helm's per-frame work (FrameTimed) and the
    // commander's staged look (LookPerf, BattleSession.Commander): a "perf" line when one adds up to more than PerfLookMs (its parts over
    // PerfPartMs named), at most one a kind every PerfTellSeconds of real time (the slowest since kept and told), so that the next test's log
    // shows what a freeze is made of.
    internal static partial class BattleSession
    {
        public const double PerfTellSeconds = 30;

        private static readonly Stopwatch TickClock = new Stopwatch();
        private static double _tickLapAt;
        private static readonly List<(string Part, double Ms)> TickParts = new List<(string, double)>();
        private static float _tickToldAt = float.NegativeInfinity, _frameToldAt = float.NegativeInfinity;
        private static double _tickWorstMs, _frameWorstMs;
        private static string _tickWorst;

        private static void TickStart()
        {
            TickParts.Clear();
            _tickLapAt = 0;
            TickClock.Restart();
        }

        private static void Lap(string part)
        {
            double now = TickClock.Elapsed.TotalMilliseconds;
            TickParts.Add((part, now - _tickLapAt));
            _tickLapAt = now;
        }

        private static void TickEnd()
        {
            double total = TickClock.Elapsed.TotalMilliseconds;
            if (total <= PerfLookMs || total <= _tickWorstMs && Time.unscaledTime - _tickToldAt < PerfTellSeconds)
                return;
            List<string> parts = TickParts.Where(p => p.Ms > PerfPartMs).OrderByDescending(p => p.Ms).Select(p => $"{p.Part} {p.Ms:0.0}").ToList();
            _tickWorst = $"Battle AI: {BattleHours() * 60:0} min: perf: the watcher's half-second look {total:0.0} ms" + (parts.Count > 0 ? $": {string.Join(", ", parts)}" : "") + ".";
            _tickWorstMs = total;
            if (Time.unscaledTime - _tickToldAt < PerfTellSeconds)
                return;
            Plugin.Log.LogInfo(_tickWorst);
            _tickToldAt = Time.unscaledTime;
            _tickWorstMs = 0;
        }

        // A part of the Watcher's every frame, timed: over PerfLookMs, told (at most one a PerfTellSeconds, its worst since).
        private static void FrameTimed(string part, Action action)
        {
            var clock = Stopwatch.StartNew();
            action();
            double ms = clock.Elapsed.TotalMilliseconds;
            if (ms <= PerfLookMs || ms <= _frameWorstMs && Time.unscaledTime - _frameToldAt < PerfTellSeconds)
                return;
            _frameWorstMs = ms;
            if (Time.unscaledTime - _frameToldAt < PerfTellSeconds)
                return;
            Plugin.Log.LogInfo($"Battle AI: {BattleHours() * 60:0} min: perf: {part} {ms:0.0} ms in one frame.");
            _frameToldAt = Time.unscaledTime;
            _frameWorstMs = 0;
        }
    }
}
