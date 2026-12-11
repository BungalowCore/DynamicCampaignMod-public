using System;
using System.Collections.Generic;
using System.Globalization;

namespace DynamicCampaignMod
{
    // ((1.0.5; a player's log: mod 1.0.2 on a copy of the game that was not the Steam version's. Four things the mod calls were
    // not in his game; the members' check at start (Game/GameFacts) knew of one, the others are called directly by the mod's compiled code and
    // only failed as they were first run: "Method not found: void SeapowerUI.ViewModels.MapDrawingLayer..ctor()", "Could not resolve type with
    // token ... (expected class 'MapControl.MapTileLayer' ...)". He was told "Part of the campaign map didn't come up. Missing: the drawing
    // tools", his groups were not on the map, and nothing said why.) The game the mod runs on is not the one it was built for: one rule for
    // every direct call, wherever it fails. Every error and warning the mod logs passes ModLog, which hands its text here; a line that says
    // the runtime found no such method, field or type, thrown from the mod's own code, is the sign (the runtime only says so when compiled
    // code names something the loaded assemblies don't have). The first one is kept, said once in the log with what the game is (LogLine),
    // and the player is told in the campaign's error window that this version of the game is not supported (Title, Text: CampaignSession at
    // the campaign's start, CampaignUI as soon as it is seen on the map), once a session. Game-free, so tests/UI.Tests checks its words and
    // what it takes for a sign.
    internal static class GameMismatch
    {
        // What the runtime writes for a method, field or type the compiled code names and the loaded assemblies lack: the exceptions' names
        // (an exception logged whole) and their messages' first words on Mono and .NET (the game's Unity errors copied into the log,
        // Game/Session/UnityErrors, have the name without "System.").
        private static readonly string[] Signs =
        {
            "System.MissingMethodException", "System.MissingFieldException", "System.MissingMemberException", "System.TypeLoadException",
            "Method not found: ", "Field not found: ", "Could not resolve type with token", "Could not load type ",
        };

        // ((Another mod out of date on a game the mod supports) Whose code it was thrown from: the first frame of the stack under
        // the sign must be the mod's own. Another mod's patch failing inside a game method the mod calls has the game's method there, and the
        // mod is not at fault; a line with no stack (an exception logged by its message alone) can't tell, and is no sign.
        private const string Ours = "DynamicCampaignMod.";

        // What the game is, for the log: set as the main menu comes up (Plugin, DeferredPatcher); its version alone for the player's text.
        internal static string Game;
        internal static string Version;

        // A sign was logged this session (the game's code doesn't change while it runs: never reset but by the tests).
        internal static bool Seen { get; private set; }

        // What the first sign named: "void SeapowerUI.ViewModels.MapDrawingLayer..ctor()".
        internal static string First { get; private set; }

        // The player has been told (the campaign's error window shown with Title and Text). (Read and set on the game's main thread only.)
        internal static bool Told;

        internal static bool Untold => Seen && !Told;

        // (The mod logs from its worker threads too: the first sign is one, whoever writes it.)
        private static readonly object Gate = new object();

        // Whether a logged line says the runtime found no such method, field or type in the mod's own code: a sign, and under it a stack whose
        // first frame is the mod's ("  at DynamicCampaignMod.UI.Map.DrawingTools.Attach () ...", or Unity's "DynamicCampaignMod.X.Y () (at ...)").
        internal static bool Is(string line)
        {
            if (string.IsNullOrEmpty(line))
                return false;
            // (The earliest sign in the line, whichever it is.)
            int at = -1;
            foreach (string sign in Signs)
            {
                int found = line.IndexOf(sign, StringComparison.Ordinal);
                if (found >= 0 && (at < 0 || found < at))
                    at = found;
            }
            if (at < 0 || !FirstFrame(line, at).StartsWith(Ours, StringComparison.Ordinal))
                return false;
            // ((An older Harmony another mod brings, a stale AnchorChain) And what is missing must be the game's: the
            // sign's own line names the game's code and no library the mod also calls. A Harmony or AnchorChain member missing is a fault of
            // the install, not of the game's version, and is no sign.
            int end = line.IndexOf('\n', at);
            string said = end < 0 ? line.Substring(at) : line.Substring(at, end - at);
            return Names(said, TheGames) && !Names(said, Libraries);
        }

        // The game's code as the runtime's messages name it: its namespaces (the game's own, its map's, its interface library's and the
        // engine's) and its assembly.
        private static readonly string[] TheGames = { "SeaPower.", "SeapowerUI.", "MapControl.", "Noesis.", "UnityEngine.", "Seapower-Scripts" };

        // The libraries beside the game that the mod's code calls: brought by the mod loader or by other mods, in versions of their own.
        private static readonly string[] Libraries = { "HarmonyLib.", "0Harmony", "AnchorChain", "BepInEx", "MonoMod.", "Newtonsoft.", "UniRx." };

        private static bool Names(string text, string[] names)
        {
            foreach (string name in names)
                if (text.IndexOf(name, StringComparison.Ordinal) >= 0)
                    return true;
            return false;
        }

        // The first line with something on it under the line the sign is on, without its "at "; "" for none.
        private static string FirstFrame(string line, int from)
        {
            int start = line.IndexOf('\n', from);
            while (start >= 0)
            {
                int end = line.IndexOf('\n', start + 1);
                string frame = (end < 0 ? line.Substring(start + 1) : line.Substring(start + 1, end - start - 1)).Trim();
                if (frame.Length > 0)
                    return frame.StartsWith("at ", StringComparison.Ordinal) ? frame.Substring(3) : frame;
                start = end;
            }
            return "";
        }

        // A line the mod logged as an error or a warning: true for the first sign of the session (ModLog then writes LogLine). After it,
        // nothing is read any more.
        internal static bool Note(string line)
        {
            if (Seen || !Is(line))
                return false;
            lock (Gate)
            {
                if (Seen)
                    return false;
                First = What(line);
                Seen = true;
                return true;
            }
        }

        // What the line says is missing: the member after "Method not found: " or "Field not found: ", the type between "expected class '"
        // and its quote or after "Could not load type "; else the line's own first line. One line, at most 200 characters.
        internal static string What(string line)
        {
            if (string.IsNullOrEmpty(line))
                return "";
            string what = After(line, "Method not found: ") ?? After(line, "Field not found: ") ?? Quoted(line, "expected class '")
                          ?? After(line, "Could not load type ") ?? FirstLine(line);
            what = what.Trim().TrimEnd('.');
            return what.Length > 200 ? what.Substring(0, 200) : what;
        }

        private static string After(string line, string words)
        {
            int at = line.IndexOf(words, StringComparison.Ordinal);
            return at < 0 ? null : FirstLine(line.Substring(at + words.Length));
        }

        private static string Quoted(string line, string words)
        {
            int at = line.IndexOf(words, StringComparison.Ordinal);
            if (at < 0)
                return null;
            int end = line.IndexOf('\'', at + words.Length);
            return end < 0 ? null : line.Substring(at + words.Length, end - at - words.Length);
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOfAny(new[] { '\r', '\n' });
            return end < 0 ? text : text.Substring(0, end);
        }

        // "Sea Power 0.9.3-261116 (Seapower-Scripts.dll 10,911,232 bytes, build id 3f2a...)": the game's version as it gives it, and its
        // code's file by size and by the id its compiler gave it (two builds never share one), so a log tells which build of the game it
        // was. Unknown parts left out.
        internal static string Describe(string version, string codeFile, long bytes, string buildId)
        {
            var file = new List<string>();
            if (bytes > 0)
                file.Add($"{bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes");
            if (!string.IsNullOrWhiteSpace(buildId))
                file.Add($"build id {buildId.Trim()}");
            return "Sea Power" + (string.IsNullOrWhiteSpace(version) ? "" : $" {version.Trim()}")
                               + (file.Count > 0 ? $" ({(string.IsNullOrWhiteSpace(codeFile) ? "its code" : codeFile.Trim())} {string.Join(", ", file)})" : "");
        }

        // The log's line at the first sign, after the error itself.
        internal static string LogLine() =>
            $"Not the game the mod was built for: {(string.IsNullOrWhiteSpace(Game) ? "this game" : Game)} has no {First}. Whatever else of the mod "
            + "calls game code this game lacks will fail the same way; the player is told on the campaign map that this version of Sea Power is not supported.";

        // The campaign error window's words (UI/Ending/CampaignError.xaml), instead of "Part of the campaign map didn't come up.".
        internal const string Title = "This version of Sea Power is not supported.";

        // `failed`: the parts of the campaign map that did not come up at its start (CampaignSession), none when it is told later.
        internal static string Text(string version, IReadOnlyCollection<string> failed, string reportTo) =>
            $"The mod calls game code that this copy of Sea Power{(string.IsNullOrWhiteSpace(version) ? "" : $" (version {version.Trim()})")} does not have, "
            + "so parts of the campaign will not show or work"
            + (failed != null && failed.Count > 0 ? $" (not up: {string.Join(", ", failed)})" : "") + ". "
            + "The mod is made for the current Steam version of the game, not a beta branch: update the game through Steam and the mod through the Workshop. "
            + $"If both are up to date, the game has changed and the mod needs an update: please post the log in {reportTo}.";

        // (The tests': a new session.)
        internal static void Reset()
        {
            lock (Gate)
            {
                Seen = false;
                First = null;
                Told = false;
                Game = null;
                Version = null;
            }
        }
    }
}
