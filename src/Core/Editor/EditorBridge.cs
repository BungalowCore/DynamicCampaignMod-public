using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Editor
{
    // The bridge between the page and an agent, as tools/CampaignEditor/serve.ps1 has it: the page sends its state and takes the commands
    // waiting for it (sync), then what they did (results); the agent reads the state (state), queues commands (do) and reads their results
    // (result). Kept in memory only: nothing of it is written to disk.
    internal sealed partial class EditorApi
    {
        private readonly object _bridgeLock = new object();
        private string _pageState = "null";
        private DateTime? _pageSpoke;
        private readonly List<string> _commands = new List<string>();
        private readonly Dictionary<string, string> _results = new Dictionary<string, string>(StringComparer.Ordinal);

        // (Bodies are passed on as they came, so each must be JSON: a broken one would break the answers it is put into.)
        private static bool IsJson(string text)
        {
            try
            {
                EditorJson.Parse(text);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        // POST /api/sync: the page's state (or nothing: unchanged); answered with the commands waiting and whether its state is wanted.
        private EditorResponse Sync(string body)
        {
            if (body.Length > 0 && !IsJson(body))
                return Error(400, "the page's state isn't JSON.");
            lock (_bridgeLock)
            {
                _pageSpoke = DateTime.UtcNow;
                if (body.Length > 0)
                    _pageState = body;
                string answer = "{\"commands\":[" + string.Join(",", _commands) + "],\"needState\":" + (_pageState == "null" ? "true" : "false") + "}";
                _commands.Clear();
                return JsonText(answer);
            }
        }

        // POST /api/results: {"id": ..., "results": [...]}, kept by id until the agent reads it.
        private EditorResponse Results(string body)
        {
            JToken parsed;
            try
            {
                parsed = EditorJson.Parse(body);
            }
            catch (JsonException e)
            {
                return Error(400, $"the results aren't JSON: {e.Message}");
            }
            string id = parsed is JObject obj ? obj["id"]?.ToString() : null;
            if (string.IsNullOrEmpty(id))
                return Error(400, "the results need an \"id\".");
            lock (_bridgeLock)
                _results[id] = body;
            return JsonText("{}");
        }

        // GET /api/state: the page's last state, how long ago it spoke (-1: never) and the new campaigns waiting (none here: a copy is made at
        // once, POST /api/copy).
        private EditorResponse State()
        {
            lock (_bridgeLock)
            {
                int age = _pageSpoke is DateTime spoke ? (int)(DateTime.UtcNow - spoke).TotalSeconds : -1;
                return JsonText("{\"secondsSincePageSpoke\":" + age + ",\"newCampaigns\":[],\"page\":" + _pageState + "}");
            }
        }

        // POST /api/do: {"id": ..., "commands": [...]}, queued for the page's next sync.
        private EditorResponse Do(string body)
        {
            if (!IsJson(body))
                return Error(400, "the commands aren't JSON.");
            lock (_bridgeLock)
                _commands.Add(body);
            return JsonText("{}");
        }

        // GET /api/result?id=: the results once there are any (then forgotten), else null.
        private EditorResponse Result(string id)
        {
            lock (_bridgeLock)
            {
                if (id != null && _results.TryGetValue(id, out string body))
                {
                    _results.Remove(id);
                    return JsonText(body);
                }
                return JsonText("null");
            }
        }
    }
}
