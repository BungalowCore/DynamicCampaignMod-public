using System.IO;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // Views are .xaml files next to their view models, embedded in the DLL (see the csproj) and parsed at
    // runtime. Game styles and brushes are referenced with DynamicResource: they are resolved once the
    // view is inside the campaign screen, which merges the game's Window and FlightDeckView resources.
    internal static class XamlLoader
    {
        public static FrameworkElement Load(string fileName)
        {
            string text = Read(fileName) ?? throw new FileNotFoundException($"View {fileName} is not embedded in the mod.");
            // ((Rework F4b) Its shared parts put in: "<!-- include: CommanderCard.xaml -->", Core/Data/XamlInclude.)
            return WithPalette((FrameworkElement)GUI.ParseXaml(Core.Data.XamlInclude.Expand(text, Read)));
        }

        // An embedded view's text, or null.
        private static string Read(string fileName)
        {
            using (Stream stream = typeof(XamlLoader).Assembly.GetManifestResourceStream(fileName))
            {
                if (stream == null)
                    return null;
                using (var reader = new StreamReader(stream))
                    return reader.ReadToEnd();
            }
        }

        // A view made in code as XAML text (a briefing's paper: Game/Battle/BriefingPaper).
        public static FrameworkElement Parse(string xaml) => WithPalette((FrameworkElement)GUI.ParseXaml(xaml));

        // (Game 0.9) Every view the mod loads carries the colour table the game's unit symbols now ask for (Kit/IconPalette).
        private static FrameworkElement WithPalette(FrameworkElement view)
        {
            IconPalette.Give(view);
            return view;
        }
    }
}
