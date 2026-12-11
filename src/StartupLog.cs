using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicCampaignMod
{
    // ((1.0.1 startupLog, players: "the campaigns are not listed", with a Harmony copied from AnchorChain, Keel and the AnchorChain Preloader
    // together, other mods beside) The log lines that say what the mod runs with, written as the main menu comes up (DeferredPatcher): the
    // Harmony, AnchorChain and BepInEx it was loaded with and where from; a warning when two assemblies of one name are loaded (two
    // 0Harmony, two Dynamic Campaign Mods), naming where each came from; and the Campaign menu's count (CampaignMenuPatch). Game-free, so
    // tests/UI.Tests checks their words. Log text only: nothing on screen.
    internal static class StartupLog
    {
        // "Running with Harmony 2.10.2.0 (F:\...\BepInEx\core\0Harmony.dll), AnchorChain 1.2.0.0 (...), BepInEx 5.4.23.2 (...)."; an unknown
        // version "?", an assembly with no file (loaded from memory) without its place.
        internal static string Versions(IEnumerable<(string Name, string Version, string Location)> parts) =>
            "Running with " + string.Join(", ", parts.Select(p => $"{p.Name} {(string.IsNullOrWhiteSpace(p.Version) ? "?" : p.Version)}"
                                                               + (string.IsNullOrWhiteSpace(p.Location) ? "" : $" ({p.Location})"))) + ".";

        // Two or more assemblies named `name` loaded: the warning naming where each was loaded from; null for none or one.
        internal static string Twice(string name, IReadOnlyList<string> locations) =>
            locations == null || locations.Count < 2 ? null
                : $"{locations.Count} copies of {name} are loaded, where one is expected: "
                  + string.Join("; ", locations.Select(l => string.IsNullOrWhiteSpace(l) ? "one loaded from memory, no file" : l))
                  + ". Another mod may bring its own; if the dynamic campaigns are missing or misbehave, remove the extra copy and restart the game.";

        // The Campaign menu filled: "Campaign menu: 3 dynamic campaigns from 1 folder (F:\...\dynamic_campaigns)."; no folder at all: where to look;
        // the folders unknown (null): the count alone.
        internal static string Menu(int campaigns, IReadOnlyList<string> folders) =>
            folders == null ? $"Campaign menu: {campaigns} dynamic campaign{(campaigns == 1 ? "" : "s")}."
            : folders.Count == 0 ? "Campaign menu: no dynamic_campaigns folder in the enabled mods: is Dynamic Campaign Mod ticked in the game's Mods menu?"
            : $"Campaign menu: {campaigns} dynamic campaign{(campaigns == 1 ? "" : "s")} from {folders.Count} folder{(folders.Count == 1 ? "" : "s")} ({string.Join("; ", folders)}).";

        // ((1.0.1 d2-timing: the game says done, then 1-2 minutes pass until the main menu) Where the time goes, in the log: the mod's
        // own work at startup timed (Stopwatch, a few calls, nothing per frame), and when the main menu came up against when the mod was loaded, so a
        // wait before the menu shows whether it was the mod's. Game-free, so tests/UI.Tests checks their words.)

        private static string Ms(double ms) => $"{ms.ToString("N0", CultureInfo.InvariantCulture)} ms";

        private static string Seconds(double s) => $"{s.ToString("0.0", CultureInfo.InvariantCulture)} s";

        // "Loaded 12.3 s after the game started."
        internal static string Loaded(double sinceStart) => $"Loaded {Seconds(sinceStart)} after the game started.";

        // "Main menu up 95.0 s after the game started, 82.7 s after the mod was loaded (the mod does nothing in between)."
        internal static string MenuUp(double sinceStart, double sinceLoaded) =>
            $"Main menu up {Seconds(sinceStart)} after the game started, {Seconds(sinceLoaded)} after the mod was loaded (the mod does nothing in between).";

        // "Patched in 1,234 ms: what it runs with 3 ms, the game's members checked 45 ms, 34 patch classes 1,100 ms (slowest: AiPatch 80 ms, ...),
        // the globe's 30 ms."
        internal static string Patched(double total, double runsWith, double facts, int classes, double patches, IEnumerable<(string Name, double Ms)> slowest, double globe)
        {
            List<string> top = (slowest ?? Enumerable.Empty<(string, double)>()).OrderByDescending(s => s.Ms).Take(3).Select(s => $"{s.Name} {Ms(s.Ms)}").ToList();
            return $"Patched in {Ms(total)}: what it runs with {Ms(runsWith)}, the game's members checked {Ms(facts)}, {classes} patch class{(classes == 1 ? "" : "es")} {Ms(patches)}"
                   + (top.Count > 0 ? $" (slowest: {string.Join(", ", top)})" : "") + $", the globe's {Ms(globe)}.";
        }

        // The Campaign menu's line with its time: "... Listed in 412 ms, 380 ms of it reading the campaign.json files."
        internal static string MenuTime(string menu, double total, double reading) => $"{menu} Listed in {Ms(total)}, {Ms(reading)} of it reading the campaign.json files.";
    }
}
