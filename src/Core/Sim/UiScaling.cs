using System;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1f-3: "a whole-UI scaling setting in the Options", "one slider for all the mod's screens, 75-150 %, default
    // following the game's own UI scale") The mod's interface scale, worked out here (pure, tested); UI/Kit/UiScale applies it. The game already
    // scales everything by its own UI scale; the mod's screens are scaled on top of it by the factor that brings them to the percentage the
    // player chose. 0 saved: not moved yet, the game's own scale followed (factor 1); the percentage shown is then the game's, held to the
    // slider's range.
    // Also the two Display choices: the portraits' size (Normal / Large) and the map labels' size (Small / Normal / Large).
    internal static class UiScaling
    {
        public const int Least = 75, Most = 150, Step = 5;

        // A percentage held to the range, on the slider's steps.
        public static int Clamp(double percent)
        {
            if (double.IsNaN(percent))
                return 100;
            int stepped = (int)Math.Round(percent / Step, MidpointRounding.AwayFromZero) * Step;
            return Math.Max(Least, Math.Min(Most, stepped));
        }

        // The percentage the slider shows: the saved one, else the game's own scale's.
        public static int Percent(int saved, double gameScale) => saved > 0 ? Clamp(saved) : Clamp(GameScale(gameScale) * 100);

        // The factor the mod's screens are drawn at on top of the game's scale: 1 while following it.
        public static double Factor(int saved, double gameScale) => saved > 0 ? Clamp(saved) / 100.0 / GameScale(gameScale) : 1;

        private static double GameScale(double gameScale) => double.IsNaN(gameScale) || gameScale <= 0.01 ? 1 : gameScale;

        // ---- Portraits and map labels ----

        public enum PortraitSize
        {
            Normal,
            Large,
        }

        public enum LabelSize
        {
            Small,
            Normal,
            Large,
        }

        // A portrait's size by the choice: Large a third bigger.
        public static double PortraitFactor(PortraitSize size) => size == PortraitSize.Large ? 4.0 / 3 : 1;

        // A map label's size by the choice.
        public static double LabelFactor(LabelSize size) => size switch
        {
            LabelSize.Small => 0.85,
            LabelSize.Large => 1.25,
            _ => 1,
        };

        public static string Name(PortraitSize size) => size == PortraitSize.Large ? "Large" : "Normal";

        public static string Name(LabelSize size) => size == LabelSize.Small ? "Small" : size == LabelSize.Large ? "Large" : "Normal";
    }
}
