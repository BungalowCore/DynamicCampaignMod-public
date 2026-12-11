using System;
using BepInEx.Logging;

namespace DynamicCampaignMod
{
    // (The mod's log (Plugin.Log): its BepInEx log source behind
    // the same method names, so every one of the mod's log calls, the game's Unity errors it relays (Game/Session/UnityErrors) and the
    // exceptions it logs with their stack traces pass LogPrivacy.Clean before BepInEx writes them: paths under the user's profile read
    // "%USERPROFILE%\...". LogEvent is the source's own, so its listeners (AiTestBattles' report, BattleSession's enemy intentions) get the
    // cleaned lines.
    internal sealed class ModLog
    {
        private readonly ManualLogSource _source;

        internal ModLog(ManualLogSource source)
        {
            _source = source;
        }

        public event EventHandler<LogEventArgs> LogEvent
        {
            add => _source.LogEvent += value;
            remove => _source.LogEvent -= value;
        }

        // ((1.0.5; a player's log) An error or a warning is also read for the sign that the game is not the one the mod was built
        // for (GameMismatch: the runtime found no such method, field or type); the first of a session is followed by one line saying so.
        public void Log(LogLevel level, object data)
        {
            object line = Clean(data);
            _source.Log(level, line);
            if ((level & (LogLevel.Fatal | LogLevel.Error | LogLevel.Warning)) != LogLevel.None)
                Mismatch(line);
        }

        public void LogFatal(object data) => Log(LogLevel.Fatal, data);

        public void LogError(object data) => Log(LogLevel.Error, data);

        public void LogWarning(object data) => Log(LogLevel.Warning, data);

        private void Mismatch(object line)
        {
            try
            {
                if (line is string text && GameMismatch.Note(text))
                    _source.LogError(Clean(GameMismatch.LogLine()));
            }
            catch (Exception)
            {
                // (Never in the way of the log.)
            }
        }

        public void LogMessage(object data) => _source.LogMessage(Clean(data));

        public void LogInfo(object data) => _source.LogInfo(Clean(data));

        public void LogDebug(object data) => _source.LogDebug(Clean(data));

        private static object Clean(object data)
        {
            if (data == null)
                return null;
            try
            {
                return LogPrivacy.Clean(data.ToString());
            }
            catch (Exception)
            {
                return data;
            }
        }
    }
}
