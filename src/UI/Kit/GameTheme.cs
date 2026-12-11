using System;
using System.Collections.Generic;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework M1g-1: "vanilla++", the game's theme with the mod's orange for chosen) The game's theme keys our menu screens use
    // (its application resources: NoesisTheme.Brushes.DarkRed, SeaPower.Resources), each with the game's own value as a fallback. The XAML
    // asks for the keys by DynamicResource; Fallbacks puts in a view's own resources only the keys the game's application resources don't
    // have (the probe build is to tell whether the menu has them: until then the screen looks the same either way), so where the theme
    // resolves the game's own brush is used, and follows it if a patch retunes it. (The view models' inks use the
    // same values: UI/Start/SetupInk.)
    internal static class GameTheme
    {
        // The game's palette (Color.*): the greys, its sand emphasis, its red accent, green and blue; and the mod's orange for "chosen".
        // ((Rework Q1.0, the Q rules) Ours #277dcd and theirs #d35b55 everywhere: Kit/StripStyles.xaml's Brush.Ours and Brush.Theirs in XAML.)
        public static readonly Color Ours = C(0x27, 0x7d, 0xcd), Theirs = C(0xd3, 0x5b, 0x55);
        public static readonly Color HighlightWhite = C(0xd7, 0xd7, 0xd7), IconGrey = C(0x94, 0x9a, 0xa1), LinesGrey = C(0x3f, 0x41, 0x47),
            ButtonGrey = C(0x39, 0x3d, 0x40), BackgroundGrey = C(0x2b, 0x2d, 0x31), ContrastGrey = C(0x24, 0x26, 0x29), HeaderGrey = C(0x1e, 0x1f, 0x22),
            SeaPowerRed = C(0xc0, 0x4a, 0x3c), Sand = C(0xd5, 0xa8, 0x76), Green = C(0x63, 0xb9, 0x70), Blue = C(0x27, 0x7d, 0xcd), Orange = C(0xF0, 0xA0, 0x30);

        // ((Rework P7/P9) The grade chip's D-F band (a report's grade, GradeBand 2): its grey-red fill, light ink and edge, shared by the
        // Intelligence window (Intel/IntelInk), its map chips and the away report's INTELLIGENCE block. A-B is Green, C is Sand, both on HeaderGrey.)
        public static readonly Color GradeLowFill = C(0x6D, 0x4A, 0x46), GradeLowInk = C(0xE6, 0xB4, 0xAE), GradeLowEdge = C(0xA0, 0x60, 0x5A);

        // The grade chip's fill and ink by band (0 A-B, 1 C, 2 D-F), one brush each for every screen that draws a chip (made on first use, so
        // the theme's colours never create a brush early).
        internal static class Grade
        {
            public static readonly SolidColorBrush[] Fill = { new SolidColorBrush(Green), new SolidColorBrush(Sand), new SolidColorBrush(GradeLowFill) };
            public static readonly SolidColorBrush[] Ink = { new SolidColorBrush(HeaderGrey), new SolidColorBrush(HeaderGrey), new SolidColorBrush(GradeLowInk) };
        }

        private static Color C(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);

        // The brush keys and their fallbacks (the game's values).
        private static readonly Dictionary<string, Color> Brushes = new Dictionary<string, Color>
        {
            ["Brush.Window.Background"] = BackgroundGrey,
            ["Brush.Window.BackgroundDark"] = ContrastGrey,
            ["Brush.Window.Header"] = HeaderGrey,
            ["Brush.Border.Normal"] = LinesGrey,
            // ((Rework M1g-3) The game's popup edge: the drawing tools' flyout.)
            ["Brush.Border.Popup"] = ButtonGrey,
            ["Brush.Border.FocusAccent"] = SeaPowerRed,
            ["Brush.Foreground.Highlight"] = HighlightWhite,
            ["Brush.Foreground.Normal"] = IconGrey,
            ["Brush.Foreground.Emphasis"] = Sand,
            ["Brush.Button.Background"] = ButtonGrey,
            ["Brush.Button.BackgroundOver"] = SeaPowerRed,
            ["Brush.Button.Foreground"] = IconGrey,
            ["Brush.Button.ForegroundOver"] = HighlightWhite,
            ["Brush.Button.BackgroundDisabled"] = ContrastGrey,
            ["Brush.Button.ForegroundDisabled"] = LinesGrey,
            ["Brush.TextBox.Background"] = ContrastGrey,
            ["Brush.Glyph.SeaPowerGreen"] = Green,
            ["Brush.Glyph.SeaPowerBlue"] = Blue,
            ["Brush.Glyph.SeaPowerRed"] = SeaPowerRed,
            ["Brush.TreeView.ArrowCollapsed"] = IconGrey,
            ["Brush.TreeView.ArrowExpanded"] = HighlightWhite,
            ["Brush.TreeView.ArrowOver"] = HighlightWhite,
            // ((Rework Q1.0) A table row under the mouse (Kit/StripStyles.xaml's TableRow): the theme's item-over brush, else the game's ButtonGrey.)
            ["Brush.Item.BackgroundOver"] = ButtonGrey,
            // ((Rework Q1.2) The game's damage pill (its linear campaign's task force rows: the fill, its edge, the dark text) and its crew-skill
            // inks (Brush.CrewSkill.*), the Fleet panel's ship rows; the game's own values.)
            ["Brush.Damage.Foreground"] = C(0x20, 0x20, 0x20),
            ["Brush.Damage.Light"] = C(0xd8, 0xa0, 0x3a),
            ["Brush.Damage.Moderate"] = C(0xd8, 0xa0, 0x3a),
            ["Brush.Damage.Heavy"] = C(0xd3, 0x5b, 0x55),
            ["Brush.Damage.Border.Light"] = C(0xff, 0xb9, 0x4a),
            ["Brush.Damage.Border.Moderate"] = C(0xff, 0xb9, 0x4a),
            ["Brush.Damage.Border.Heavy"] = C(0xff, 0x65, 0x5e),
            ["Brush.CrewSkill.Green"] = LinesGrey,
            ["Brush.CrewSkill.Trained"] = C(0xb8, 0x78, 0x3f),
            ["Brush.CrewSkill.Seasoned"] = C(0xd1, 0xd7, 0xdc),
            ["Brush.CrewSkill.Veterans"] = C(0xb8, 0x87, 0x3a),
            ["Brush.CrewSkill.Ultra"] = C(0xf5, 0xcb, 0x4b),
            ["Brush.CrewSkill.Default"] = IconGrey,
        };

        // The geometry keys: the theme's tree chevron (its shape is a plain open arrow), a circle for the helipad badge, and for the flight deck
        // badge a plane of the mod's own drawing (the game's PlaneIcon is its art: only asked for, never copied).
        private static readonly Dictionary<string, string> Geometries = new Dictionary<string, string>
        {
            ["Geometry.TreeViewItem.Arrow"] = "M 0,0 L 6,6 L 0,12",
            ["HelipadCircleIcon"] = "M 10,1 A 9,9 0 1 1 9.999,1",
            ["PlaneIcon"] = "M 0,9 L 12,10 L 20,2 L 25,2 L 21,10 L 52,11 Q 60,12 52,13 L 21,14 L 25,22 L 20,22 L 12,14 L 0,15 L 0,13 L 6,12 L 0,11 Z",
            // ((Rework M1g-3b) The theme's tick box check, asked for by the Options' and F7's tick boxes; a tick of the mod's drawing meanwhile.)
            ["Geometry.CheckBox.Check"] = "M 1,7 L 5.5,11.5 L 13,3 L 11.5,1.5 L 5.5,8.5 L 2.5,5.5 Z",
        };

        // ((Rework M1g-3b) A brush of the game's theme by its key, else the game's value: for code that sets a key itself (the Options' window
        // made see-through beside its page, CampaignUI.ToggleOptions).)
        public static Brush Of(string key)
        {
            if (Resource(key) is Brush brush)
                return brush;
            return Brushes.TryGetValue(key, out Color color) ? new SolidColorBrush(color) : null;
        }

        // The keys the game's application resources lack, put into `root`'s own resources with the game's values; how many (logged in the test
        // build, beside the probe's line).
        public static int Fallbacks(FrameworkElement root, string where)
        {
            if (root == null)
                return 0;
            int added = 0;
            foreach (KeyValuePair<string, Color> brush in Brushes)
                if (!InTheme(brush.Key))
                {
                    root.Resources[brush.Key] = new SolidColorBrush(brush.Value);
                    added++;
                }
            foreach (KeyValuePair<string, string> geometry in Geometries)
                if (!InTheme(geometry.Key))
                {
                    root.Resources[geometry.Key] = Geometry.Parse(geometry.Value);
                    added++;
                }
            if (BuildInfo.DevTools)
                Plugin.Log.LogInfo($"Game theme ({where}): {Brushes.Count + Geometries.Count - added} of {Brushes.Count + Geometries.Count} keys from the game, {added} fallbacks.");
            return added;
        }

        private static bool InTheme(string key) => Resource(key) != null;

        private static object Resource(string key)
        {
            try
            {
                // (Looked up as the game's own converters look up its brushes: the indexer, which searches the merged theme dictionaries.)
                return GUI.GetApplicationResources()?[key];
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
