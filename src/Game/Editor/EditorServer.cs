using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Editor;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.Game.Units;
using HarmonyLib;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Editor
{
    // (Campaign editor on the globe: opened from inside the game) The campaign editor served by the
    // running game to the player's browser: the page of <mod>/editor and Core's EditorApi behind Mono's HttpListener (managed, on sockets: no
    // URL reservation to ask Windows for), on 127.0.0.1 only. It differs from tools/EditorHost only in what it is given:
    // - the shipped campaigns are the mod's own dynamic_campaigns, read-only (the page offers "Save as my own copy");
    // - the player's campaigns are <user folder>/DynamicCampaignMod/mine (Core/Data/MyCampaigns);
    // - the units are the running game's, with the player's other mods' (UnitMetadataProvider), and its nations: taken once on the game's
    //   thread when the server starts (the provider is the game's thread's only), served from the listener's threads.
    // Bound to "127.0.0.1", never "localhost": Mono looks the name up and may bind ::1 only, and a name it can't look up binds every
    // interface. It matches a request's Host against the prefix too, so the page is opened at http://127.0.0.1:<port>/.
    // Never throws into the game: a failure to start is one log line and the reason given back; each request's own failure is logged.
    internal static class EditorServer
    {
        public const int FirstPort = 8780, LastPort = 8789;

        private static readonly object Gate = new object();
        private static HttpListener _listener;
        private static EditorApi _api;
        // (Each refused request logged once by its status, method and path: a page asking again and again doesn't fill the log.)
        private static readonly HashSet<string> Refusals = new HashSet<string>();
        private static bool _quitHooked;

        // The page's address while the server runs, else null.
        public static string Address { get; private set; }

        // Started (if it isn't yet) on the game's thread: its address, or null and why in `failure`.
        public static string Start(out string failure)
        {
            failure = null;
            lock (Gate)
            {
                if (_listener != null && _listener.IsListening)
                    return Address;
            }
            try
            {
                string mod = GameFiles.ModFolder();
                if (mod == null)
                {
                    failure = "the mod's own folder wasn't found (no commanders/navies.json in any mod folder).";
                    Plugin.Log.LogError($"Campaign editor not started: {failure}");
                    return null;
                }
                string page = Path.Combine(mod, "editor");
                if (!File.Exists(Path.Combine(page, "index.html")))
                {
                    failure = $"the editor's page isn't in the mod's folder ({page}).";
                    Plugin.Log.LogError($"Campaign editor not started: {failure}");
                    return null;
                }
                string mine = MyCampaigns.Root(Application.persistentDataPath);
                Directory.CreateDirectory(mine);
                // ((Campaign editor 1.1, P2a) Timed for the log: the unit facts are read here too, once, as the server starts.)
                var snapshotTimer = System.Diagnostics.Stopwatch.StartNew();
                var (units, nations) = Snapshot();
                long snapshotMs = snapshotTimer.ElapsedMilliseconds;
                string heightmap = GameFiles.HeightmapPath();
                for (int port = FirstPort; port <= LastPort; port++)
                {
                    var listener = new HttpListener();
                    listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                    try
                    {
                        listener.Start();
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        // (Taken by something else, an earlier game's server not let go yet: the next port.)
                        try { listener.Close(); } catch (Exception) { }
                        continue;
                    }
                    var api = new EditorApi(new EditorOptions
                    {
                        ShippedRoot = Path.Combine(mod, Patches.CampaignMenuPatch.CampaignsFolder), PlayerRoot = mine, WriteShipped = false,
                        HeightmapPath = heightmap, WorldFolder = Path.Combine(page, "world"), PageFolder = page, ModFolder = mod,
                        HostKind = "game", ModVersion = Plugin.Label, Port = port,
                        Units = () => units, Nations = () => nations,
                    });
                    lock (Gate)
                    {
                        _listener = listener;
                        _api = api;
                        Refusals.Clear();
                        Address = $"http://127.0.0.1:{port}/";
                    }
                    new Thread(() => Accept(listener, api)) { IsBackground = true, Name = "DCM campaign editor" }.Start();
                    if (!_quitHooked)
                    {
                        Application.quitting += Stop;
                        _quitHooked = true;
                    }
                    Plugin.Log.LogInfo($"Campaign editor: listening on {Address} ({units.Count(u => u.kind == "ship")} ships, {units.Count(u => u.kind == "air")} aircraft, "
                                       + $"{units.Count(u => u.kind == "land")} land units, {nations.Count} nations, read in {snapshotMs} ms; mine: {mine})");
                    return Address;
                }
                failure = $"no free port from {FirstPort} to {LastPort} on 127.0.0.1.";
                Plugin.Log.LogError($"Campaign editor not started: {failure}");
                return null;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                failure = $"{e.GetType().Name}: {e.Message}";
                Plugin.Log.LogError($"Campaign editor not started: {e}");
                return null;
            }
        }

        // Stopped: on quitting, the plugin's object going, or never started (nothing to do).
        public static void Stop()
        {
            HttpListener listener;
            lock (Gate)
            {
                listener = _listener;
                _listener = null;
                _api = null;
                Address = null;
            }
            if (listener == null)
                return;
            try
            {
                listener.Close();
                Plugin.Log?.LogInfo("Campaign editor: stopped.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Plugin.Log?.LogWarning($"Campaign editor: stopping it: {e.Message}");
            }
        }

        // The listener's own thread: each request handed to a task of its own (the heightmap's 52 MB never hold up the page's other
        // requests), until the listener is stopped.
        private static void Accept(HttpListener listener, EditorApi api)
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = listener.GetContext();
                }
                catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException
                                          || e is System.Net.Sockets.SocketException)
                {
                    // (Stopped; or failed while still listening: then let go, so that the next Start binds again.)
                    if (Forget(listener))
                        Plugin.Log.LogWarning($"Campaign editor: the listener failed, it stops: {e.Message}");
                    return;
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    Plugin.Log.LogError($"Campaign editor: the listener failed, it stops: {e}");
                    Forget(listener);
                    return;
                }
                System.Threading.Tasks.Task.Run(() => Answer(api, context));
            }
        }

        // A listener whose thread ends while it still listens: forgotten (only if it is still the server's: a dying old thread never touches
        // a newer one) and closed, so that Start doesn't hand out an address nothing answers. Whether it was still listening.
        private static bool Forget(HttpListener listener)
        {
            bool listening;
            try
            {
                listening = listener.IsListening;
            }
            catch (ObjectDisposedException)
            {
                listening = false;
            }
            if (!listening)
                return false;
            lock (Gate)
            {
                if (ReferenceEquals(_listener, listener))
                {
                    _listener = null;
                    _api = null;
                    Address = null;
                }
            }
            try { listener.Close(); } catch (Exception) { }
            return true;
        }

        // One request turned into EditorApi.Handle and its answer sent back, as tools/EditorHost does.
        private static void Answer(EditorApi api, HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;
            try
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in request.Headers.AllKeys)
                    if (name != null)
                        headers[name] = request.Headers[name];
                // (The headers judged before the body is read: a refused request's body is never read. A body is read up to EditorApi.MaxBody.)
                byte[] body = null;
                bool tooLarge = false;
                if (request.HasEntityBody && !api.RefusesByHeaders(request.HttpMethod, headers))
                {
                    body = EditorApi.ReadBody(request.InputStream, request.ContentLength64);
                    tooLarge = body == null;
                }
                EditorResponse answer = tooLarge ? EditorApi.TooLarge() : api.Handle(request.HttpMethod, request.Url.AbsolutePath, request.Url.Query, headers, body);
                Note(request, answer);
                response.StatusCode = answer.Status;
                response.ContentType = answer.ContentType;
                foreach (var header in answer.Headers)
                    response.Headers[header.Key] = header.Value;
                if (answer.Stream != null)
                    using (answer.Stream)
                    {
                        if (answer.Stream.CanSeek)
                            response.ContentLength64 = answer.Stream.Length;
                        if (request.HttpMethod != "HEAD")
                            answer.Stream.CopyTo(response.OutputStream, 1 << 16);
                    }
                else
                {
                    response.ContentLength64 = answer.Bytes.Length;
                    if (request.HttpMethod != "HEAD")
                        response.OutputStream.Write(answer.Bytes, 0, answer.Bytes.Length);
                }
            }
            catch (Exception e) when (e is HttpListenerException || e is IOException || e is ObjectDisposedException)
            {
                // (The browser went away mid-answer: nothing to tell it.)
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Plugin.Log.LogError($"Campaign editor: {request.HttpMethod} {request.Url?.AbsolutePath}: {e}");
            }
            finally
            {
                try { response.Close(); } catch (Exception) { }
            }
        }

        // A refusal logged once by its kind; a 500 (an exception EditorApi caught) every time, with its words.
        private static void Note(HttpListenerRequest request, EditorResponse answer)
        {
            if (answer.Status < 400)
                return;
            string text = answer.ContentType.StartsWith("application/json", StringComparison.Ordinal) ? System.Text.Encoding.UTF8.GetString(answer.Bytes) : "";
            if (answer.Status >= 500)
            {
                Plugin.Log.LogError($"Campaign editor: {request.HttpMethod} {request.Url.AbsolutePath} failed: {text}");
                return;
            }
            string kind = $"{answer.Status} {request.HttpMethod} {request.Url.AbsolutePath}";
            lock (Refusals)
                if (Refusals.Count >= 200 || !Refusals.Add(kind))
                    return;
            Plugin.Log.LogWarning($"Campaign editor: refused {kind} (from {request.RemoteEndPoint}): {text}");
        }

        // ---- The unit list, on the game's thread ----

        // The game members the list is read from, each looked up as a field or a property (a field-only look-up once missed one, unseen:
        // the battle AI ran classic for days). Compiled against, so a missing one would fail the read itself: named here first, in the log.
        private static readonly (Type Type, string Name)[] Members =
        {
            (typeof(UnitMetadataProvider), "UnitData"), (typeof(UnitMetadataProvider), "NationIdMap"),
            (typeof(SimpleObjectParameters), "_typeFullName"), (typeof(SimpleObjectParameters), "_defaultNation"),
            (typeof(SimpleObjectParameters), "_variants"), (typeof(SimpleObjectParameters), "NativeDefaultName"),
            (typeof(VariantInfo), "Nation"), (typeof(VariantInfo), "ServiceEntryYear"), (typeof(VariantInfo), "ServiceExitYear"),
            // ((Campaign editor 1.1, P2a) The facts' own: Units/UnitCatalog.Editor.)
            (typeof(SimpleObjectParameters), "_typeAbbr"),
        };

        private static (List<EditorUnit> Units, List<string> Nations) Snapshot()
        {
            List<string> missing = Members.Where(m => AccessTools.Field(m.Type, m.Name) == null && AccessTools.Property(m.Type, m.Name) == null)
                .Select(m => $"{m.Type.Name}.{m.Name}").ToList();
            if (missing.Count > 0)
                Plugin.Log.LogError($"Campaign editor: MISSING game members {string.Join(", ", missing)}: the editor's unit list may be empty (its checks then skip the units).");
            try
            {
                return ReadUnits();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Plugin.Log.LogError($"Campaign editor: the game's unit list wasn't read, the editor goes on without it: {e}");
                return (new List<EditorUnit>(), new List<string>());
            }
        }

        // (Its own method, not inlined: a member gone fails it at its call, which Snapshot catches.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (List<EditorUnit> Units, List<string> Nations) ReadUnits()
        {
            UnitMetadataProvider provider = Singleton<UnitMetadataProvider>.Instance;
            provider.EnsureStart();
            var units = new Dictionary<string, EditorUnit>(StringComparer.Ordinal);
            int failed = 0;
            foreach (var entry in provider.UnitData)
            {
                string folder = entry.Key.Item1, ini = entry.Key.Item2;
                SimpleObjectParameters parameters = entry.Value.Item2;
                string kind = string.Equals(folder, "vessels", StringComparison.OrdinalIgnoreCase) ? "ship"
                    : string.Equals(folder, "aircraft", StringComparison.OrdinalIgnoreCase) ? "air"
                    : string.Equals(folder, "land_units", StringComparison.OrdinalIgnoreCase) ? "land" : null;
                // (Biologic left out; a loadout's own entry ("<ini>@<loadout>") and the "all_" lists are no unit a campaign names.)
                if (kind == null || parameters == null || string.IsNullOrEmpty(ini) || ini.Contains("@") || ini.StartsWith("all_", StringComparison.Ordinal)
                    || units.ContainsKey(ini))
                    continue;
                var variants = parameters._variants?.Values.ToList() ?? new List<VariantInfo>();
                var nations = variants.Select(v => v.Nation).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
                    .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (nations.Count == 0 && !string.IsNullOrWhiteSpace(parameters._defaultNation))
                    nations.Add(parameters._defaultNation.Trim());
                var unit = new EditorUnit
                {
                    id = ini, kind = kind, type = parameters._typeFullName ?? "", name = string.IsNullOrWhiteSpace(parameters.NativeDefaultName) ? ini : parameters.NativeDefaultName,
                    from = variants.Select(v => v.ServiceEntryYear).Where(y => y > 0).DefaultIfEmpty(0).Min(),
                    to = variants.Select(v => v.ServiceExitYear).Where(y => y > 0).DefaultIfEmpty(0).Max(),
                    nations = nations,
                };
                // ((Campaign editor 1.1, P2a) Its facts as the catalogue reads them (Units/UnitCatalog.Editor); a unit whose file fails them keeps
                // the rest, said once in the log.)
                try
                {
                    UnitCatalog.EditorFacts(unit, folder, parameters);
                    // ((Campaign editor 1.1, P2c) An airbase model's variants and room; nothing for any other unit.)
                    UnitCatalog.EditorAirbase(unit, folder, parameters);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    failed++;
                    if (failed == 1)
                        Plugin.Log.LogWarning($"Campaign editor: the facts of {ini} were not read ({e.Message}); the editor shows it without them.");
                }
                units[ini] = unit;
            }
            if (failed > 1)
                Plugin.Log.LogWarning($"Campaign editor: the facts of {failed} units were not read.");
            List<string> nationList = provider.NationIdMap.Keys.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal).ToList();
            return (units.Values.OrderBy(u => u.id, StringComparer.Ordinal).ToList(), nationList);
        }
    }

    // Lives on the mod's own object (Plugin): the server stopped when the game quits or the object goes.
    internal sealed class EditorServerKeeper : MonoBehaviour
    {
        private void OnApplicationQuit() => EditorServer.Stop();

        private void OnDestroy() => EditorServer.Stop();
    }
}
