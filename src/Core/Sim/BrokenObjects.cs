using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Sim
{
    // (1.0.1, a crash on the way back from a battle: the loader identifies the mod that crashed but not the mod that
    // caused the crash) What the game's own probe (NativeCorruptionProbe, game 0.9.3) finds after a battle: components whose GameObject
    // is gone, left by whatever made them, on which the next walk over the scene's objects (the campaign map's) crashes. Read once as the
    // campaign map comes back from a battle (Game/Session/BrokenObjectsWatch); the words here, game-free: a log warning a kind, and one
    // message in the campaign's Messages for all of them.
    internal sealed class BrokenKind
    {
        // The component's type (its full name), its assembly's file name, the folder that file is in (null: not known), how many.
        public string Type, Assembly, Folder;
        public int Count;
        // The game's own assembly (its Managed folder) or this mod's: not "another mod".
        public bool Game, Ours;

        public bool OtherMod => !Game && !Ours;
    }

    internal static class BrokenObjects
    {
        // A kind's log warning: "Another mod left 29 broken SmokeParticleLOD.EffectIdentity components (SmokeParticleLOD.dll, folder ...);
        // the game may crash now: that mod is the cause." ((1.0.1: crashes on entering a battle too) `beforeBattle`: looked
        // at as the campaign hands over to a battle (BrokenObjectsWatch.BeforeBattle), "before the battle" in place of "after the battle".)
        public static string LogLine(BrokenKind kind, bool beforeBattle = false)
        {
            string where = $"{kind.Assembly}, folder {kind.Folder ?? "not known"}";
            string what = $"{kind.Count} broken {kind.Type} component{(kind.Count == 1 ? "" : "s")} ({where})";
            string when = beforeBattle ? "before the battle" : "after the battle";
            return kind.Game ? $"The game left {what} {when}; the game may crash now."
                : kind.Ours ? $"This mod left {what} {when}; the game may crash now. Please post this log."
                : $"Another mod left {what}; the game may crash now: that mod is the cause.";
        }

        // The one message for all of them (null: none found): the other mods by name first. (`beforeBattle`: as LogLine's; read on the map
        // once the battle is over, "as the battle began".)
        public static string Message(IReadOnlyCollection<BrokenKind> kinds, bool beforeBattle = false)
        {
            if (kinds == null || kinds.Count == 0)
                return null;
            string when = beforeBattle ? "as the battle began" : "after the battle";
            List<string> mods = kinds.Where(k => k.OtherMod).Select(k => Name(k.Assembly)).Distinct().ToList();
            if (mods.Count == 1)
                return $"Another mod ({mods[0]}) left broken objects behind {when}; the game may crash. Try without that mod.";
            if (mods.Count > 1)
                return $"Other mods ({string.Join(", ", mods)}) left broken objects behind {when}; the game may crash. Try without them.";
            return $"Broken objects were left behind {when}; the game may crash. If it does, please post your log.";
        }

        // An assembly's file name without its ".dll".
        public static string Name(string assembly) =>
            string.IsNullOrEmpty(assembly) ? "unknown" : assembly.EndsWith(".dll", System.StringComparison.OrdinalIgnoreCase) ? assembly.Substring(0, assembly.Length - 4) : assembly;

        // ((1.0.1, S5) Of a look's kinds, those not told yet this session (`told`: by type and file, kept by the caller for the
        // session), each then marked told: leftovers still there at a later look are not logged and messaged again every battle.)
        public static List<BrokenKind> NotTold(IEnumerable<BrokenKind> kinds, HashSet<string> told) =>
            (kinds ?? Enumerable.Empty<BrokenKind>()).Where(k => told.Add($"{k.Type}|{k.Assembly}")).ToList();
    }
}
