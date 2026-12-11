using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DynamicCampaignMod.Game
{
    // ((1.0.1: the load time) The startup log read "the game's members checked 112,554 ms": every
    // AccessTools.TypeByName that Type.GetType can't answer walks every type of every loaded assembly again (and each assembly that can't
    // list its types throws on the way), so the game's member check and the patches' type lookups took close to two minutes with mods
    // loaded. One walk, kept: every loaded type by its full name, then by its plain name, as TypeByName matches (full name first, then the
    // name). An assembly loaded after the walk is looked through once more only when a name isn't found.)
    internal static class GameTypes
    {
        private static readonly object Gate = new object();
        private static Dictionary<string, Type> _byFull, _byName;
        private static int _assemblies;

        public static Type ByName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            Type direct = Type.GetType(name, false);
            if (direct != null)
                return direct;
            lock (Gate)
            {
                if (_byFull == null)
                    Walk();
                if (_byFull.TryGetValue(name, out Type full) || _byName.TryGetValue(name, out full))
                    return full;
                // (A mod's assembly loaded since the walk: walk again, once per change in the count.)
                if (AppDomain.CurrentDomain.GetAssemblies().Length != _assemblies)
                {
                    Walk();
                    if (_byFull.TryGetValue(name, out full) || _byName.TryGetValue(name, out full))
                        return full;
                }
                return null;
            }
        }

        private static void Walk()
        {
            var byFull = new Dictionary<string, Type>(StringComparer.Ordinal);
            var byName = new Dictionary<string, Type>(StringComparer.Ordinal);
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (Assembly assembly in assemblies)
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types.Where(t => t != null).ToArray();
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (Type t in types)
                {
                    if (t.FullName != null && !byFull.ContainsKey(t.FullName))
                        byFull[t.FullName] = t;
                    if (!byName.ContainsKey(t.Name))
                        byName[t.Name] = t;
                }
            }
            (_byFull, _byName, _assemblies) = (byFull, byName, assemblies.Length);
        }
    }
}
