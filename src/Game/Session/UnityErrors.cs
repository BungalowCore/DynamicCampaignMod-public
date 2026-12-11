using System.Collections.Generic;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    // Copies the game's Unity errors and exceptions into our log while switched on: BepInEx doesn't capture Unity's log here
    // (its WriteUnityLog is off), so they reach only the game's Player.log, and players send LogOutput.log. ((Audit L63) On for the
    // whole campaign session, map included (an exception in a Noesis handler on the map goes to Unity's log only), from the map's load
    // to the campaign's close (CampaignSession), and around each battle (BattleSession).) The same message is written once, MaxWritten
    // different ones at most (a line says so when the cap is reached); each battle starts its own count.
    internal static class UnityErrors
    {
        private const int MaxWritten = 200;

        private static readonly HashSet<string> Written = new HashSet<string>();
        private static bool _battle, _campaign, _hooked, _capped;

        // Around a battle (BattleSession).
        public static void Relay(bool on)
        {
            if (on && !_battle)
                Clear();
            _battle = on;
            Apply();
        }

        // ((Audit L63) The campaign session: from its map's load to its close.)
        public static void RelayCampaign(bool on)
        {
            if (on && !_campaign && !_battle)
                Clear();
            _campaign = on;
            Apply();
        }

        private static void Clear()
        {
            Written.Clear();
            _capped = false;
        }

        private static void Apply()
        {
            bool on = _battle || _campaign;
            if (on == _hooked)
                return;
            _hooked = on;
            if (on)
                Application.logMessageReceived += OnLog;
            else
                Application.logMessageReceived -= OnLog;
        }

        private static void OnLog(string message, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception)
                return;
            if (Written.Count >= MaxWritten)
            {
                if (!_capped)
                {
                    _capped = true;
                    Plugin.Log.LogWarning($"[game] {MaxWritten} different Unity errors copied here: no more until the next battle or campaign (the game's Player.log has them all).");
                }
                return;
            }
            if (!Written.Add(message))
                return;
            Plugin.Log.LogError($"[game] {message}{(type == LogType.Exception ? "\n" + stackTrace : "")}");
        }
    }
}
