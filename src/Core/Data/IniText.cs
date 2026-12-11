using System;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // Text written into the game's ini files (missions, the campaign engine's files) as the game reads it back (0.22): its
    // IniHandler cuts every line at the first ';', '//' or '#' (its comment marks), so a briefing's "...to be spent; the
    // assault ships are not." lost all after the semicolon, the Admiralty's orders with it; its file lists ("*Files=") are
    // split at commas. Value makes free text safe; SafePath tells whether a path can be given to it.
    internal static class IniText
    {
        // The game's comment marks (IniHandler.commentsSeparators).
        public static readonly string[] CommentMarks = { ";", "//", "#" };

        // Free text as one ini value: on one line, no comment mark in it (';' becomes ',', '//' '/ /', '#' "No. ").
        public static string Value(string text) =>
            ApartSlashes((text ?? "").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ')
                .Replace(";", ",").Replace("#", "No. "));

        // Every slash that follows a slash set apart ("a///b" is "a/ / /b": one Replace left "a/ //b", a '//' still in it).
        private static string ApartSlashes(string text)
        {
            while (text.Contains("//"))
                text = text.Replace("//", "/ /");
            return text;
        }

        // A name between a formation line's '|' and ',' (its members and fields): Value, without them.
        public static string Name(string text) => Value(text).Replace("|", "/").Replace(",", " ");

        // A line as the game reads it: up to its first comment mark (a port of IniHandler's rule, for the tests).
        public static string AsGameReads(string line)
        {
            int cut = CommentMarks.Select(m => (line ?? "").IndexOf(m, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
            return cut < 0 ? line : line.Substring(0, cut);
        }

        // Whether a path survives as an ini value and in a file list: no comment mark, no comma.
        public static bool SafePath(string path) =>
            !string.IsNullOrEmpty(path) && !CommentMarks.Any(m => path.Replace('\\', '/').Contains(m)) && !path.Contains(",");
    }
}
