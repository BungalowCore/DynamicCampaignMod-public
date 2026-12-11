using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DynamicCampaignMod
{
    // (Players share their BepInEx logs on Discord, so no text the
    // mod writes for people to read may carry the Windows user name. Every log line of the mod goes through Clean (ModLog, the mod's log
    // source wrapped: Plugin.Log), and so do the mod's own report files (AiTestBattles). The user profile folder (C:\Users\<name>, slashes
    // either way, doubled backslashes too, case aside) reads "%USERPROFILE%", the rest of the path kept, so a line still names where a file
    // is; and the name itself, as a whole word anywhere in the line, reads "%USERNAME%". Never used on what goes into saves or
    // on paths the mod opens: log text only. Game-free, so tests/UI.Tests checks it.
    internal static class LogPrivacy
    {
        internal const string ProfileMark = "%USERPROFILE%";
        internal const string NameMark = "%USERNAME%";

        // Account names that identify no one and are folders of their own in the game's paths ("StreamingAssets\user"): not replaced as a
        // bare segment (the profile folder itself still is, whatever its name).
        private static readonly HashSet<string> Generic = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "user", "users", "admin", "administrator", "public", "default", "guest", "owner", "all users",
        };

        private static Cleaner _machine;

        // The text with this machine's profile folder and user name taken out (read once; never throws: on a failure the text as given).
        internal static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;
            try
            {
                if (_machine == null)
                    _machine = new Cleaner(Read(() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), Read(() => Environment.UserName));
                return _machine.Clean(text);
            }
            catch (Exception)
            {
                return text;
            }
        }

        // The same for a given profile folder and user name (the tests).
        internal static string Clean(string text, string profile, string userName) =>
            string.IsNullOrEmpty(text) ? text : new Cleaner(profile, userName).Clean(text);

        private static string Read(Func<string> read)
        {
            try
            {
                return read();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private sealed class Cleaner
        {
            private readonly Regex _profile, _names;
            private readonly string[] _seen;

            public Cleaner(string profile, string userName)
            {
                string folder = profile?.Trim().TrimEnd('\\', '/');
                string[] parts = string.IsNullOrEmpty(folder) ? new string[0] : folder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                // (A profile of one segment, "C:" or "/", would match every path: none.)
                if (parts.Length >= 2)
                    _profile = new Regex(string.Join(@"[\\/]+", parts.Select(Regex.Escape)) + @"(?![\w\-]|\.[\w\-])",
                                         RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                // The user name and the profile's own folder name (they differ on some machines: a Microsoft account's folder is cut to five
                // letters), each as a whole word ANYWHERE in the text, in a path or not (no backstop: the name is kept out of the
                // logs; a name only in paths left it in a line such as "the report of ann"). A whole word only, so that a longer name or word
                // holding it ("Annual") stays as it is.
                string[] names = new[] { userName?.Trim(), parts.Length >= 2 ? parts[parts.Length - 1] : null }
                    .Where(n => !string.IsNullOrEmpty(n) && n.Length >= 2 && !Generic.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (names.Length > 0)
                    _names = new Regex(@"(?<![\p{L}\p{N}_])(?:" + string.Join("|", names.Select(Regex.Escape)) + @")(?![\p{L}\p{N}_])",
                                       RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                _seen = names.Concat(parts.Length >= 2 ? new[] { parts[parts.Length - 1] } : new string[0])
                    .Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }

            public string Clean(string text)
            {
                // (Cheap for the many lines with no path in them: only a line holding the name is looked into.)
                if (!_seen.Any(n => text.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0))
                    return text;
                if (_profile != null)
                    text = _profile.Replace(text, ProfileMark);
                if (_names != null)
                    text = _names.Replace(text, NameMark);
                return text;
            }
        }
    }
}
