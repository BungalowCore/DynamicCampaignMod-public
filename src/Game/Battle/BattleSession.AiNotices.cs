using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using SeaPower;
using SeapowerUI;

namespace DynamicCampaignMod.Game.Battle
{
    // (0.25.0, the battle AI's first test: every battle of a test session ran the classic AI, told only in the log, because
    // GameFacts missed ObjectBase._geoPosition.) The battle AI's state told on screen, in the game's own channels: with its option on, a
    // battle that runs the classic AI (its game members missing: CommandedFor) gets the game's message box once the battle is up, and a
    // line in its alerts and event log (TellInBattle); so do its parts whose members are missing (the commander running without them).
    // Each part handed back to the game in the battle (FallBack, ReleaseSurface, ReleaseAirOps, ReleaseDecks, ReleaseSubs, ReleaseAsw,
    // ReleaseEw) gets one alert, once a battle; the parts a release takes with it (the commander's fallback takes them all, the air its
    // decks) are not told again. Every hand-back is logged in one wording (AiTestLog.HandedBackLine; a part taken along marked
    // AiTestLog.AlongMarker), which the AI test report puts first, a release and what it took along in one alert (AiTestLog.HandedBack).
    internal static partial class BattleSession
    {
        // Why this battle is the classic one although the option is on (the members missing), null when it isn't; set as its mission is
        // written (CommandedFor), so kept through ResetCommander (Prepare, a restart).
        private static string _classicWhy;
        // The battle AI's parts whose members are missing, as its mission was written (the commander on).
        private static List<string> _partsMissing = new List<string>();
        // The parts told this battle; the alerts waiting for the battle's UI; whether the start's notice is out; when the battle's UI was
        // first seen up (unscaled seconds, -1: not yet); the release taking the others along (Quietly), null: none.
        private static readonly HashSet<string> AiPartsTold = new HashSet<string>();
        private static readonly List<string> AiNoticesWaiting = new List<string>();
        private static bool _aiStartTold;
        private static float _aiUiUpAt = -1;
        private static string _handBackWith;

        private const string AiNoticesPart = "the battle AI's notices on screen";
        // (As AbandonedNotice: the game's message box and event log once the load screen is gone and the battle's UI set up.)
        private const float AiNoticesAfterLoadSeconds = 2;

        public const string HandBackWholeBattle = "the whole battle (surface groups, salvos, air, submarines, ASW)", HandBackSurfacePart = "its surface groups",
                            HandBackAirPart = "its air operations", HandBackDecksPart = "its carrier ops", HandBackSubsPart = "its submarines", HandBackAswPart = "its ASW",
                            HandBackEwPart = "its electronic warfare";

        // (ResetCommander) A battle's notices afresh: the start's told again on a restart.
        private static void ResetAiNotices()
        {
            AiPartsTold.Clear();
            AiNoticesWaiting.Clear();
            _aiStartTold = false;
            _aiUiUpAt = -1;
            _handBackWith = null;
        }

        // (CommandedFor) The battle AI can't command this battle: its members missing.
        private static void NoteClassic(List<string> missing)
        {
            _classicWhy = missing.Count > 0 ? string.Join(", ", missing) : "its game members";
            Plugin.Log.LogWarning($"{AiTestLog.UnavailableLine} (the game has no {_classicWhy}); this battle uses the classic AI.");
        }

        // A part of the battle AI given back to the game: logged (marked when a wider release takes it along); told on screen once a
        // battle, unless taken along.
        private static void HandedBack(string part, string why)
        {
            Plugin.Log.LogWarning($"{AiTestLog.HandedBackLine}{part} ({why})" + (_handBackWith != null ? $"{AiTestLog.AlongMarker}{_handBackWith}]." : "."));
            if (_handBackWith != null || !AiPartsTold.Add(part))
                return;
            AiNoticesWaiting.Add($"Battle AI: {part} handed back to the game's own AI (see the log).");
        }

        // A release that takes others along (FallBack, ReleaseAirOps: `part`): theirs marked, not told again; the outermost one named.
        private static void Quietly(string part, Action release)
        {
            string before = _handBackWith;
            _handBackWith ??= part;
            try { release(); }
            finally { _handBackWith = before; }
        }

        // (The watcher, each look) The notices out once the battle is up, as AbandonedNotice waits for it: the game initialised, its load
        // screen at 100 % and its view there, then AiNoticesAfterLoadSeconds (so that the event log's line is the battle's own and the
        // message box isn't under the load screen); and its first units seen.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AiNoticesLook()
        {
            bool up = Singleton<GameMain>.InstanceExists() && Singleton<GameMain>.Instance._initialized && Singleton<LoadScreen>.InstanceExists()
                      && Singleton<LoadScreen>.Instance.LoadPercent >= 100f && MainGameView.Instance != null && Globals._mainGameViewModel != null;
            if (!up)
            {
                _aiUiUpAt = -1;
                return;
            }
            float now = UnityEngine.Time.unscaledTime;
            if (_aiUiUpAt < 0)
                _aiUiUpAt = now;
            if (now - _aiUiUpAt < AiNoticesAfterLoadSeconds || !_loadDone || _startTime < 0)
                return;
            if (!_aiStartTold)
            {
                _aiStartTold = true;
                if (_classicWhy != null)
                {
                    string text = $"Battle AI unavailable with this game version: {_classicWhy} missing. This battle uses the classic AI.";
                    TellInBattle(null, text);
                    GameFacts.ShowMessage(MainGameView.Instance, "Battle AI unavailable",
                        text + " The mod's log (BepInEx\\LogOutput.log, \"Game members\") lists what the game lacks; untick the Battle AI option to play the classic AI without this notice.");
                }
                else if (_commanded != null && _partsMissing.Count > 0)
                    TellInBattle(null, $"Battle AI parts unavailable with this game version, the game's own AI has them: {string.Join("; ", _partsMissing)}.");
            }
            if (AiNoticesWaiting.Count == 0)
                return;
            foreach (string notice in AiNoticesWaiting.ToList())
                TellInBattle(null, notice);
            AiNoticesWaiting.Clear();
        }
    }
}
