using System;
using System.Text.RegularExpressions;

namespace DynamicCampaignMod.Core.Data
{
    // ((Rework F4b: the card XAML shared between MissionPanel.xaml and BaseScreen.xaml) A view's shared parts written once:
    // a comment "<!-- include: CommanderCard.xaml ... -->" in a view's XAML is replaced by that file's XAML (its own include comments put in too,
    // a few levels deep) before it is parsed (UI/Kit/XamlLoader; the tests read the views so too). Text only, pure.
    public static class XamlInclude
    {
        private static readonly Regex Marker = new Regex(@"<!--\s*include:\s*([\w.\-]+\.xaml)\b[^>]*?-->", RegexOptions.Compiled);
        public const int MostDepth = 4;

        // `read`: a XAML file's text by its file name (null: none, the comment left as it is).
        public static string Expand(string xaml, Func<string, string> read, int depth = 0)
        {
            if (xaml == null || depth >= MostDepth)
                return xaml;
            return Marker.Replace(xaml, m =>
            {
                string part = read(m.Groups[1].Value);
                return part == null ? m.Value : Expand(Regex.Replace(part, @"^\s*<\?xml[^>]*\?>", ""), read, depth + 1);
            });
        }
    }
}
