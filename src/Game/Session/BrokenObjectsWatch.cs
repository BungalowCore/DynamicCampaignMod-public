using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Session
{
    // (1.0.1, a crash on the way back from a battle: the game's own NativeCorruptionProbe found 29 SmokeParticleLOD.EffectIdentity
    // components whose GameObject was gone, then the campaign map's first walk over the scene's objects crashed in UnityPlayer.dll, and the
    // loader blamed whichever mod touched the objects next: the loader identifies the mod that crashed, not the mod that
    // caused the crash) Back from a battle, before the campaign map is built: the game's probe asked once (NativeCorruptionProbe.Scan,
    // the game's own check: each component's GameObject pointer against the live GameObjects, nothing dereferenced). Only when it finds
    // some (or found some since the last look), the same comparison once more here for their types (the probe logs four at most, by type
    // alone): each type logged with its assembly and that file's folder (Core/Sim/BrokenObjects' words), and one message in the campaign's
    // Messages. Once a return from a battle, and ((1.0.1) BeforeBattle) once a hand-over to one, the campaign map gone. Never throws: a failure is logged as a warning and the map loads as before. Game 0.9.3's
    // members, compiled in a method of its own inside the try (an older game without them: the warning, nothing else).
    internal static class BrokenObjectsWatch
    {
        private static readonly FieldInfo CachedPtr = typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic);
        // The probe's own count of components found broken (it counts each once a session) at the last look.
        private static int _seen;
        // (The kinds told this session (BrokenObjects.NotTold).)
        private static readonly HashSet<string> Told = new HashSet<string>(StringComparer.Ordinal);

        internal static void AfterBattle(CampaignState state)
        {
            try
            {
                Look(state, false);
            }
            catch (Exception e)
            {
                try { Plugin.Log.LogWarning($"Looking for objects other mods left broken after the battle failed ({e.GetType().Name}: {e.Message}); the campaign map loads as ever."); }
                catch (Exception) { }
            }
        }

        // ((1.0.1: players crash on ENTERING a battle too) The same look as the campaign hands over to a battle: the campaign
        // map gone, before the game's mission loader starts (BattleSession.LeaveThenLoad), once a hand-over; the same log lines and one message
        // in the campaign's Messages (seen back on the map), worded "before the battle". Never throws: the battle loads as ever.
        internal static void BeforeBattle(CampaignState state)
        {
            try
            {
                Look(state, true);
            }
            catch (Exception e)
            {
                try { Plugin.Log.LogWarning($"Looking for objects other mods left broken before the battle failed ({e.GetType().Name}: {e.Message}); the battle loads as ever."); }
                catch (Exception) { }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Look(CampaignState state, bool beforeBattle)
        {
            int offset = NativeCorruptionProbe.FieldOffset;
            if (offset < 0 || CachedPtr == null)
                return;
            int found = NativeCorruptionProbe.Scan(beforeBattle ? "dcm.before-battle" : "dcm.back-from-battle");
            int counted = NativeCorruptionProbe.CorruptComponentsFound;
            bool since = counted > _seen;
            _seen = counted;
            if (found <= 0 && !since)
                return;
            // (Only kinds not told yet this session: the same leftovers, still there at each later look, told once.)
            List<BrokenKind> kinds = BrokenObjects.NotTold(Kinds(offset), Told);
            if (kinds.Count == 0)
                return;
            foreach (BrokenKind kind in kinds)
                Plugin.Log.LogWarning(BrokenObjects.LogLine(kind, beforeBattle));
            if (state != null && BrokenObjects.Message(kinds, beforeBattle) is string text)
                state.Tell(state.PlayerSideId, text, MessageKind.Other, MessageLevel.Notice);
        }

        // The broken components by type, most first: the probe's comparison (a MonoBehaviour's native GameObject pointer, at the probe's
        // calibrated offset, among the live GameObjects' native pointers).
        private static List<BrokenKind> Kinds(int offset)
        {
            var live = new HashSet<IntPtr>();
            foreach (GameObject gameObject in Resources.FindObjectsOfTypeAll<GameObject>())
                live.Add((IntPtr)CachedPtr.GetValue(gameObject));
            var counts = new Dictionary<Type, int>();
            foreach (MonoBehaviour behaviour in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                var native = (IntPtr)CachedPtr.GetValue(behaviour);
                if (native == IntPtr.Zero || live.Contains(Marshal.ReadIntPtr(native, offset)))
                    continue;
                Type type = behaviour.GetType();
                counts[type] = (counts.TryGetValue(type, out int n) ? n : 0) + 1;
            }
            Assembly ours = typeof(Plugin).Assembly;
            string managed = Folder(typeof(NativeCorruptionProbe).Assembly);
            return counts.OrderByDescending(c => c.Value).Select(c =>
            {
                Assembly assembly = c.Key.Assembly;
                string folder = Folder(assembly);
                return new BrokenKind
                {
                    Type = c.Key.FullName, Assembly = FileOf(assembly), Folder = folder, Count = c.Value, Ours = assembly == ours,
                    Game = folder != null && managed != null && string.Equals(folder, managed, StringComparison.OrdinalIgnoreCase),
                };
            }).ToList();
        }

        // An assembly's file name (its own name with ".dll" when it was loaded from bytes, with no file).
        private static string FileOf(Assembly assembly)
        {
            try
            {
                string location = assembly.Location;
                if (!string.IsNullOrEmpty(location))
                    return Path.GetFileName(location);
            }
            catch (Exception) { }
            return assembly.GetName().Name + ".dll";
        }

        // The folder its file is in; null: none known.
        private static string Folder(Assembly assembly)
        {
            try
            {
                string location = assembly.Location;
                return string.IsNullOrEmpty(location) ? null : Path.GetDirectoryName(location);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
