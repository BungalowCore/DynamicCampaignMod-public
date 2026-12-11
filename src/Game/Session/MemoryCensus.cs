using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace DynamicCampaignMod.Game.Session
{
    // (0.25.1) What a battle leaves behind: each time the campaign map loads (the first time, then back from every battle),
    // after the unused assets are unloaded, counts every Unity object left by type and by name, the ones flagged to
    // outlive an unload (hideFlags), the textures' and render textures' memory and the roots kept across scenes
    // (DontDestroyOnLoad), and logs what grew since the last count and since the first battle's. A crash
    // (out of video memory after ~10 battles, 2-3k more objects left after each) gave no way to tell which
    // mod, or the game, kept them. A mod's own classes are named with their assembly, and the objects' names (an
    // "(Instance)" material, a generated mesh) usually point at the code that made them.
    // (Switched off) Games crashed natively on the way back from a battle, where the census
    // walks every Unity object; a crash there loses the battle (the autosave after it comes last). Off in every build: F7's "Memory census"
    // row turns it on for the session, counted from the next map load (back from a battle, or a save loaded).
    internal static class MemoryCensus
    {
        // (Never saved, never set from the build: only F7's row turns it on.)
        public static bool On;

        private const int Shown = 12;
        private const int TypesNamed = 5;
        private const int NamesShown = 8;

        private sealed class Count
        {
            public Dictionary<string, int> Types = new Dictionary<string, int>();
            public Dictionary<string, int> Flagged = new Dictionary<string, int>();
            public Dictionary<(string Type, string Name), int> Named = new Dictionary<(string, string), int>();
            public Dictionary<string, int> Kept = new Dictionary<string, int>();
            public int Total;
            public long TextureBytes, RenderBytes;
            public int RenderTextures;
        }

        private static readonly Dictionary<Type, string> Keys = new Dictionary<Type, string>();
        private static Count _last, _firstBattle;
        private static int _number, _firstBattleNumber;

        // A new campaign counts afresh (another campaign in the same game would be measured against the last one's).
        public static void Reset()
        {
            _last = _firstBattle = null;
            _number = _firstBattleNumber = 0;
        }

        public static void Take()
        {
            // Said and written to disk before the walk, so a crash in it is told apart from anything after.
            Plugin.Log.LogInfo("Memory census: counting every Unity object now (switched on in F7, Map and performance). A crash right after this line is the census's: switch it off to play on.");
            FlushLog();
            try
            {
                var now = new Count();
                UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll<UnityEngine.Object>();
                foreach (UnityEngine.Object o in all)
                {
                    if (o == null)
                        continue;
                    string type = Key(o.GetType());
                    Add(now.Types, type);
                    if (o.hideFlags != HideFlags.None)
                        Add(now.Flagged, type);
                    Add(now.Named, (type, o.name));
                    // (An odd texture whose size can't be read counts nothing, rather than losing the whole count.)
                    try
                    {
                        if (o is RenderTexture render)
                        {
                            now.RenderTextures++;
                            now.RenderBytes += RenderBytes(render);
                        }
                        else if (o is Texture texture)
                            now.TextureBytes += TextureBytes(texture);
                    }
                    catch (Exception)
                    {
                    }
                }
                now.Total = all.Length;
                foreach (GameObject root in KeptRoots())
                    Add(now.Kept, root.name);

                _number++;
                long driver = Profiler.GetAllocatedMemoryForGraphicsDriver();
                var text = new StringBuilder();
                text.Append($"Memory census {_number} ({(_last == null ? "the first count" : "back from a battle")}): ")
                    .Append($"{now.Total} objects{Change(now.Total, _last?.Total, _firstBattle?.Total)}, ")
                    .Append($"textures about {Mb(now.TextureBytes)}{ChangeMb(now.TextureBytes, _last?.TextureBytes)}, ")
                    .Append($"{now.RenderTextures} render textures about {Mb(now.RenderBytes)}{ChangeMb(now.RenderBytes, _last?.RenderBytes)}, ")
                    .Append(driver > 0 ? $"graphics driver {Mb(driver)}, " : "")
                    .Append($"Unity {Mb(Profiler.GetTotalAllocatedMemoryLong())}, managed {Mb(Profiler.GetMonoUsedSizeLong())}.");
                if (_last == null)
                {
                    text.Append("\n  most by type: ").Append(string.Join(", ", now.Types.OrderByDescending(t => t.Value).Take(Shown).Select(t => $"{t.Key} {t.Value}")));
                    text.Append($"\n  kept across scenes ({now.Kept.Values.Sum()}): ").Append(string.Join(", ", now.Kept.OrderBy(k => k.Key).Select(k => k.Value > 1 ? $"{k.Key} x{k.Value}" : k.Key)));
                }
                else
                {
                    Describe(text, "since the last count", now, _last);
                    // (The first battle's count is the base: the first map's came from the menus, with other scenes loaded.)
                    if (_firstBattle != null)
                        Describe(text, $"since census {_firstBattleNumber} (the first battle's)", now, _firstBattle);
                    text.Append("\n  kept across scenes, grown: ").Append(Grown(now.Kept, _last.Kept, null));
                }
                Plugin.Log.LogInfo(text.ToString());
                if (_last != null && _firstBattle == null)
                {
                    _firstBattle = now;
                    _firstBattleNumber = _number;
                }
                _last = now;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Memory census failed: {e}");
            }
        }

        // BepInEx writes its log file on a 2-second timer: the line before the walk is flushed now, in case nothing after it runs.
        private static void FlushLog()
        {
            try
            {
                foreach (global::BepInEx.Logging.ILogListener listener in global::BepInEx.Logging.Logger.Listeners)
                    if (listener is global::BepInEx.Logging.DiskLogListener disk)
                        disk.LogWriter?.Flush();
            }
            catch (Exception)
            {
            }
        }

        // What grew by type (and, of those, how many outlive an unload by their flags), then the names behind the types
        // that grew most.
        private static void Describe(StringBuilder text, string since, Count now, Count before)
        {
            text.Append($"\n  {since}, grown by type: ").Append(Grown(now.Types, before.Types, t =>
            {
                int flagged = Get(now.Flagged, t) - Get(before.Flagged, t);
                return flagged > 0 ? $" ({flagged} flagged)" : "";
            }));
            List<string> top = now.Types.Select(t => (t.Key, By: t.Value - Get(before.Types, t.Key))).Where(t => t.By > 0)
                .OrderByDescending(t => t.By).Take(TypesNamed).Select(t => t.Key).ToList();
            foreach (string type in top)
            {
                var names = now.Named.Where(n => n.Key.Type == type)
                    .Select(n => (n.Key.Name, By: n.Value - Get(before.Named, n.Key))).Where(n => n.By > 0)
                    .OrderByDescending(n => n.By).Take(NamesShown).ToList();
                if (names.Count > 0)
                    text.Append($"\n    {type}: ").Append(string.Join(", ", names.Select(n => $"\"{(n.Name.Length == 0 ? "(no name)" : n.Name)}\" +{n.By}")));
            }
        }

        // UnityEngine's own types by their name; a game or mod type with its assembly, so a mod's leak names its DLL.
        private static string Key(Type type)
        {
            if (Keys.TryGetValue(type, out string key))
                return key;
            string assembly = type.Assembly.GetName().Name;
            key = assembly.StartsWith("UnityEngine", StringComparison.Ordinal) ? type.Name : $"{type.Name} [{assembly}]";
            Keys[type] = key;
            return key;
        }

        // The profiler's size where the game gives it (a development build only, 0 in the release game), else from the
        // format's blocks (compressed formats too), every layer and face, a third more with mipmaps.
        private static long TextureBytes(Texture texture)
        {
            long bytes = Profiler.GetRuntimeMemorySizeLong(texture);
            if (bytes > 0)
                return bytes;
            GraphicsFormat format = texture.graphicsFormat;
            uint blockWidth = Math.Max(1u, GraphicsFormatUtility.GetBlockWidth(format));
            uint blockHeight = Math.Max(1u, GraphicsFormatUtility.GetBlockHeight(format));
            bytes = (long)((texture.width + blockWidth - 1) / blockWidth) * ((texture.height + blockHeight - 1) / blockHeight)
                    * Math.Max(1u, GraphicsFormatUtility.GetBlockSize(format));
            if (texture is Texture2DArray array)
                bytes *= array.depth;
            else if (texture is Texture3D volume)
                bytes *= volume.depth;
            else if (texture is CubemapArray cubes)
                bytes *= 6L * cubes.cubemapCount;
            else if (texture is Cubemap)
                bytes *= 6;
            return texture.mipmapCount > 1 ? bytes * 4 / 3 : bytes;
        }

        // Its colour by format and samples, plus its depth buffer (about 4 bytes a sample).
        private static long RenderBytes(RenderTexture render)
        {
            long bytes = Profiler.GetRuntimeMemorySizeLong(render);
            if (bytes > 0)
                return bytes;
            long samples = (long)render.width * render.height * Math.Max(1, render.antiAliasing) * Math.Max(1, render.volumeDepth);
            bytes = samples * Math.Max(1u, GraphicsFormatUtility.GetBlockSize(render.graphicsFormat));
            if (render.depth > 0)
                bytes += samples * 4;
            if (render.dimension == UnityEngine.Rendering.TextureDimension.Cube || render.dimension == UnityEngine.Rendering.TextureDimension.CubeArray)
                bytes *= 6;
            return render.useMipMap ? bytes * 4 / 3 : bytes;
        }

        // The roots of the DontDestroyOnLoad scene (it can only be reached through one of its objects).
        private static IEnumerable<GameObject> KeptRoots()
        {
            var probe = new GameObject("DCM memory census probe");
            try
            {
                UnityEngine.Object.DontDestroyOnLoad(probe);
                return probe.scene.GetRootGameObjects().Where(g => g != probe).ToList();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(probe);
            }
        }

        private static string Grown(Dictionary<string, int> now, Dictionary<string, int> before, Func<string, string> more)
        {
            var grown = now.Select(t => (t.Key, By: t.Value - Get(before, t.Key))).Where(t => t.By > 0).OrderByDescending(t => t.By).ToList();
            if (grown.Count == 0)
                return "nothing";
            return string.Join(", ", grown.Take(Shown).Select(t => $"{t.Key} +{t.By}{more?.Invoke(t.Key)}"))
                   + (grown.Count > Shown ? $" (and {grown.Count - Shown} more)" : "");
        }

        private static void Add<T>(Dictionary<T, int> counts, T key) => counts[key] = Get(counts, key) + 1;

        private static int Get<T>(Dictionary<T, int> counts, T key) => counts.TryGetValue(key, out int n) ? n : 0;

        private static string Change(int now, int? last, int? firstBattle)
        {
            if (last == null)
                return "";
            return $" ({now - last.Value:+#;-#;+0}" + (firstBattle != null ? $", {now - firstBattle.Value:+#;-#;+0} since the first battle's" : "") + ")";
        }

        private static string ChangeMb(long now, long? last) => last == null ? "" : $" ({(now - last.Value) / 1048576.0:+0.0;-0.0;+0.0} MB)";

        private static string Mb(long bytes) => $"{bytes / 1048576.0:0} MB";
    }
}
