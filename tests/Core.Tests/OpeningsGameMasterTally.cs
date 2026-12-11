using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1, the openings harness, OpeningsLongRunTests; whether ships are removed, the point of the rework) What the
// game master added and took away, side by side, for each side it runs: through the cast's own watches (Cast.Placing, Cast.Leaving) and a
// hull-by-hull diff each step (hulls new without a placement, hulls gone without a removal: sunk or otherwise), and why the rest stayed: at each
// of the side's plans (RhythmState.Through moved), each group with no use past the Back hours sorted by what held it in Rhythm.Leave's own order
// (an arrival decided for its region today, its region short, the removal's refusal (Cast.RemoveRefusal), else the two-a-plan cap); once a day
// every group by its use (Rhythm.UsesNow) and its task. Reads only; changes nothing.
internal sealed class OpeningsGameMasterTally
{
    private readonly CampaignSim _sim;
    private readonly string[] _sides;
    private readonly Dictionary<int, string> _hullSide = new Dictionary<int, string>();
    // Groups placed this day by purpose: (groups, ships).
    private readonly Dictionary<(string Side, string Purpose), (int Groups, int Ships)> _placed = new Dictionary<(string, string), (int, int)>();
    private readonly Dictionary<(string Side, string Why), (int Groups, int Ships)> _left = new Dictionary<(string, string), (int, int)>();
    private readonly HashSet<int> _placedGroups = new HashSet<int>();
    private readonly List<Arrival> _pending = new List<Arrival>();
    private readonly HashSet<int> _leftHulls = new HashSet<int>();
    private readonly Dictionary<string, int> _otherAdded = new Dictionary<string, int>(), _otherGone = new Dictionary<string, int>(), _leftShips = new Dictionary<string, int>();
    private readonly Dictionary<(string Side, string Name), int> _otherAddedBy = new Dictionary<(string, string), int>();
    private readonly Dictionary<(string Side, string Block), (int Groups, int Ships)> _blocks = new Dictionary<(string, string), (int, int)>();
    private readonly Dictionary<string, int> _plans = new Dictionary<string, int>();
    private readonly Dictionary<string, DateTime> _through = new Dictionary<string, DateTime>();
    public readonly List<string> DayRows = new List<string>(), WhyRows = new List<string>();
    // Totals over the run, per side.
    public readonly Dictionary<string, int> PlacedShips = new Dictionary<string, int>(), LeftShips = new Dictionary<string, int>(), OtherShips = new Dictionary<string, int>();

    public OpeningsGameMasterTally(CampaignSim sim)
    {
        _sim = sim;
        _sides = sim.State.Definition.sides.Select(s => s.id).Where(s => !sim.State.IsPlayerSide(s)).ToArray();
        foreach (TaskForce t in sim.State.TaskForces)
            foreach (Hull h in t.Ships)
                _hullSide[h.Id] = t.SideId;
        sim.AI.Cast.Placing = (arrival, spot, how) =>
        {
            if (arrival?.SideId == null)
                return;
            Add(_placed, (arrival.SideId, arrival.Purpose.ToString()), arrival.Classes.Count);
            Bump(PlacedShips, arrival.SideId, arrival.Classes.Count);
            if (arrival.Purpose == ArrivalPurpose.Home)
            {
                Bump(HomeAt, (arrival.SideId, arrival.PortId ?? "?"), arrival.Classes.Count);
                // (Whether a warship group that sailed from that port (TaskForce.SailedFrom) was away at sea beyond HomeStockNm then: the base
                // restocked while its own groups were out.)
                CampaignState s = sim.State;
                if (s.Base(arrival.PortId) is DynamicCampaignMod.Core.Data.BaseDefinition home)
                {
                    GeoPoint at = s.Position(home);
                    bool away = s.TaskForces.Any(t => t.SideId == arrival.SideId && t.Convoy == null && t.AtSea && t.SailedFrom == home.id && t.Ships.Count > 0
                                                      && GeoPoint.DistanceNm(t.Position, at) > Rhythm.HomeStockNm);
                    Bump(HomeAway, (arrival.SideId, away), arrival.Classes.Count);
                }
            }
            // (Its group is made after this call: its id read at the next step.)
            _pending.Add(arrival);
        };
        sim.AI.Cast.Leaving = group =>
        {
            CampaignState state = sim.State;
            SideAiState ai = sim.AI.Memory(group.SideId);
            bool beaten = ai?.Rhythm.BeatenAt.ContainsKey(group.Id) == true;
            bool cast = group.Ships.Any(s => s.CastAdded);
            string why = $"{(beaten ? "beaten" : "no use")} {(group.AtSea ? "at sea" : "in port")} {(cast ? "cast's" : "starting")} {Commander.KindOf(state, sim.Catalog, group)}";
            Add(_left, (group.SideId, why), group.Ships.Count);
            Bump(LeftShips, group.SideId, group.Ships.Count);
            Bump(_leftShips, group.SideId, group.Ships.Count);
            foreach (Hull h in group.Ships)
                _leftHulls.Add(h.Id);
        };
    }

    private static void Add<TK>(Dictionary<TK, (int Groups, int Ships)> d, TK k, int ships) =>
        d[k] = d.TryGetValue(k, out var v) ? (v.Groups + 1, v.Ships + ships) : (1, ships);

    private static void Bump<TK>(Dictionary<TK, int> d, TK k, int n) => d[k] = d.TryGetValue(k, out int v) ? v + n : n;

    // Every step: hulls new (not placed: "other", by the group's name) and hulls gone (not left: sunk or otherwise); each side's plan read.
    public void Step()
    {
        CampaignState state = _sim.State;
        var now = new Dictionary<int, (string Side, TaskForce Group)>();
        foreach (TaskForce t in state.TaskForces)
            foreach (Hull h in t.Ships)
                now[h.Id] = (t.SideId, t);
        foreach (Hull h in state.Refitting)
            if (!now.ContainsKey(h.Id))
                now[h.Id] = (null, null);
        foreach (Arrival a in _pending.ToList())
            if (a.GroupId != 0)
            {
                _placedGroups.Add(a.GroupId);
                _pending.Remove(a);
            }
        // (A placement whose group never came within a day: dropped.)
        _pending.RemoveAll(a => a.PlacedAt != default && (state.Now - a.PlacedAt).TotalHours > 24);
        foreach (var kv in now)
        {
            if (_hullSide.ContainsKey(kv.Key) || kv.Value.Side == null)
                continue;
            if (!_sides.Contains(kv.Value.Side))
                continue;
            if (!_placedGroups.Contains(kv.Value.Group.Id))
            {
                Bump(_otherAdded, kv.Value.Side, 1);
                Bump(OtherShips, kv.Value.Side, 1);
                string name = kv.Value.Group.Convoy != null ? "convoy" : System.Text.RegularExpressions.Regex.Replace(kv.Value.Group.Name ?? "?", @"\d+", "#");
                Bump(_otherAddedBy, (kv.Value.Side, name), 1);
            }
        }
        foreach (var kv in _hullSide.ToList())
            if (!now.ContainsKey(kv.Key))
            {
                if (_sides.Contains(kv.Value) && !_leftHulls.Contains(kv.Key))
                    Bump(_otherGone, kv.Value, 1);
                _hullSide.Remove(kv.Key);
            }
        foreach (var kv in now)
            if (kv.Value.Side != null)
                _hullSide[kv.Key] = kv.Value.Side;
        foreach (string side in _sides)
        {
            SideAiState ai = _sim.AI.Memory(side);
            if (ai == null || !ai.TakenOver)
                continue;
            DateTime through = ai.Rhythm.Through;
            if (_through.TryGetValue(side, out DateTime was) && was == through)
                continue;
            _through[side] = through;
            Bump(_plans, side, 1);
            Blocks(side, ai);
        }
    }

    // After the side's plan: each group of no use past the Back hours, what held it (Rhythm.Leave's order).
    private void Blocks(string side, SideAiState ai)
    {
        CampaignState state = _sim.State;
        RhythmState r = ai.Rhythm;
        double back = Rhythm.Of(state).BackHours;
        Dictionary<int, string> uses = _sim.AI.Rhythm.UsesNow(side, ai);
        DateTime today = state.Now.Date;
        foreach (TaskForce group in state.TaskForces.Where(t => t.SideId == side && t.Convoy == null && t.Ships.Count > 0))
        {
            if (!uses.TryGetValue(group.Id, out string use) || use != "no use")
                continue;
            if (r.BeatenAt.ContainsKey(group.Id) && group.AtSea)
                continue;
            if (!r.NoUseSince.TryGetValue(group.Id, out DateTime since) || (state.Now - since).TotalHours < back)
            {
                Add(_blocks, (side, "waiting out the Back hours with no use"), group.Ships.Count);
                continue;
            }
            GeoPoint at = group.AtSea || !(state.Base(group.PortId) is DynamicCampaignMod.Core.Data.BaseDefinition port) ? group.Position : state.Position(port);
            string region = Rhythm.RegionKey(state, at);
            string block;
            if (ai.Arrivals.Any(a => (a.Region ?? "") == region && a.Decided.Date == today && a.Purpose is ArrivalPurpose.Everyday or ArrivalPurpose.Peak or ArrivalPurpose.Home))
                block = "an arrival decided for its region today";
            else if (!r.BeatenAt.ContainsKey(group.Id) && r.ShortSince.ContainsKey(region))
                block = "its region short of its share";
            else if (_sim.AI.Cast.RemoveRefusal(group) is string refused)
                block = "refused: " + Bucket(refused);
            else
                block = "eligible, held by the 2-a-plan cap";
            Add(_blocks, (side, block), group.Ships.Count);
        }
    }

    private static string Bucket(string refused)
    {
        if (refused.StartsWith("within ", StringComparison.Ordinal))
            return "within 150 nm of his mover";
        if (refused.StartsWith("busy: ", StringComparison.Ordinal))
            return "busy (a task)";
        if (refused.Contains("looked at") || refused.Contains("scouted") || refused.Contains("port"))
            return refused.Length > 50 ? refused.Substring(0, 50) : refused;
        return refused.Length > 50 ? refused.Substring(0, 50) : refused;
    }

    private static string Q(string v) => "\"" + (v ?? "").Replace("\"", "'") + "\"";

    // The day's rows: flows per side, and why the rest stayed (each group's use now, its task's kind; the plans' blocks summed over the day).
    public void Day(string head, int dayNo)
    {
        CampaignState state = _sim.State;
        foreach (string side in _sides)
        {
            SideAiState ai = _sim.AI.Memory(side);
            List<TaskForce> groups = state.TaskForces.Where(t => t.SideId == side && t.Convoy == null && t.Ships.Count > 0).ToList();
            int placedGroups = _placed.Where(kv => kv.Key.Side == side).Sum(kv => kv.Value.Groups), placedShips = _placed.Where(kv => kv.Key.Side == side).Sum(kv => kv.Value.Ships);
            int leftGroups = _left.Where(kv => kv.Key.Side == side).Sum(kv => kv.Value.Groups), leftShips = _left.Where(kv => kv.Key.Side == side).Sum(kv => kv.Value.Ships);
            string purposes = string.Join("; ", _placed.Where(kv => kv.Key.Side == side).OrderBy(kv => kv.Key.Purpose).Select(kv => $"{kv.Key.Purpose} {kv.Value.Groups}/{kv.Value.Ships}"));
            string others = string.Join("; ", _otherAddedBy.Where(kv => kv.Key.Side == side).OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key.Name} {kv.Value}"));
            DayRows.Add($"{head},{dayNo},{side},{(ai?.TakenOver == true ? 1 : 0)},{(_plans.TryGetValue(side, out int p) ? p : 0)},{placedGroups},{placedShips},"
                        + $"{(_otherAdded.TryGetValue(side, out int oa) ? oa : 0)},{leftGroups},{leftShips},{(_otherGone.TryGetValue(side, out int og) ? og : 0)},"
                        + $"{groups.Count},{groups.Sum(g => g.Ships.Count)},{groups.Where(g => g.Ships.Any(s => s.CastAdded)).Sum(g => g.Ships.Count)},"
                        + $"{state.TaskForces.Where(t => t.SideId == side && t.Convoy != null).Sum(t => t.Ships.Count)},{Q(purposes)},{Q(others)},"
                        // ((1.0.1 package 5) After the old columns: the troop convoys' ships (the game master's and the divisions' at sea, any side's)
                        // and the side's divisions at sea (FrontState.Voyages).)
                        + $"{state.TaskForces.Where(t => t.SideId == side && t.Convoy?.Troops == true).Sum(t => t.Ships.Count)},"
                        + $"{state.Fronts?.Voyages.Count(v => v.Division.SideId == side) ?? 0}");
            foreach (var kv in _left.Where(kv => kv.Key.Side == side))
                WhyRows.Add($"{head},{dayNo},{side},left,{Q(kv.Key.Why)},{kv.Value.Groups},{kv.Value.Ships}");
            foreach (var kv in _blocks.Where(kv => kv.Key.Side == side))
                WhyRows.Add($"{head},{dayNo},{side},block_group_plans,{Q(kv.Key.Block)},{kv.Value.Groups},{kv.Value.Ships}");
            if (ai == null)
                continue;
            // (Each group now by its use; a task by the task's kind.)
            Dictionary<int, string> uses = ai.TakenOver ? _sim.AI.Rhythm.UsesNow(side, ai) : new Dictionary<int, string>();
            var byUse = new Dictionary<string, (int Groups, int Ships)>();
            foreach (TaskForce g in groups)
            {
                string use = uses.TryGetValue(g.Id, out string u) ? u : "before the takeover";
                if (use == "a task" && ai.TaskOf(g.Id) is AiTask task)
                    use = "a task: " + (task is LaneTask l ? $"LaneTask {l.Kind}" : task is InterceptTask i && i.AgainstLanding ? "InterceptTask against landing" : task.GetType().Name);
                if (use == "no use" && ai.Rhythm.NoUseSince.TryGetValue(g.Id, out DateTime since) && (state.Now - since).TotalHours >= Rhythm.Of(state).BackHours)
                    use = "no use past Back";
                use += g.AtSea ? " (sea)" : " (port)";
                Add(byUse, use, g.Ships.Count);
            }
            foreach (var kv in byUse.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                WhyRows.Add($"{head},{dayNo},{side},use_now,{Q(kv.Key)},{kv.Value.Groups},{kv.Value.Ships}");
        }
        _placed.Clear();
        _left.Clear();
        _otherAdded.Clear();
        _otherGone.Clear();
        _otherAddedBy.Clear();
        _blocks.Clear();
        _plans.Clear();
    }

    // Home stock placed per port (ships), over the run.
    public readonly Dictionary<(string Side, string Port), int> HomeAt = new Dictionary<(string, string), int>();
    public readonly Dictionary<(string Side, bool Away), int> HomeAway = new Dictionary<(string, bool), int>();

    // The end: each side's home-stock ports (Rhythm.StockedNow: in port there or at sea within HomeStockNm), what each keeps (Rhythm.Keeps),
    // the ships there, whether it was the side's at the start, and the home stock placed there over the run.
    public IEnumerable<string> EndLines(Dictionary<string, string> ownerAtStart)
    {
        CampaignState state = _sim.State;
        foreach (string side in _sides)
        {
            if (!(_sim.AI.Memory(side) is SideAiState ai) || !ai.TakenOver)
                continue;
            Dictionary<string, int> stocked = _sim.AI.Rhythm.StockedNow(side);
            var parts = new List<string>();
            int keepsAll = 0, captured = 0, capturedKeeps = 0, shipsAll = 0;
            foreach (var kv in stocked)
            {
                DynamicCampaignMod.Core.Data.BaseDefinition b = state.Base(kv.Key);
                GeoPoint at = state.Position(b);
                int ships = state.TaskForces.Where(t => t.SideId == side && t.Convoy == null && (t.AtSea ? GeoPoint.DistanceNm(t.Position, at) <= Rhythm.HomeStockNm : t.PortId == b.id)).Sum(t => t.Ships.Count);
                int keeps = Rhythm.Keeps(state, b);
                keepsAll += keeps;
                shipsAll += ships;
                bool taken = ownerAtStart.TryGetValue(b.id, out string was) && was != side;
                if (taken)
                {
                    captured++;
                    capturedKeeps += keeps;
                }
                parts.Add($"{b.id}{(taken ? "*" : "")} {kv.Value}/{keeps}g {ships}s home+{(HomeAt.TryGetValue((side, b.id), out int h) ? h : 0)}");
            }
            yield return $"home stock at the end, {side}: {stocked.Count} naval bases ({captured} taken in the war, *), floor {keepsAll} groups ({capturedKeeps} at taken bases), "
                         + $"{shipsAll} ships in or within 100 nm of them; home stock placed {HomeAt.Where(kv => kv.Key.Side == side).Sum(kv => kv.Value)} ships "
                         + $"({(HomeAway.TryGetValue((side, true), out int away) ? away : 0)} of them while a group sailed from that port was away at sea): " + string.Join("; ", parts);
        }
    }

    public const string DayHead = "campaign,seed,lever,day,side,taken_over,plans,placed_groups,placed_ships,other_added_ships,left_groups,left_ships,gone_otherwise_ships,groups,ships,cast_ships,convoy_ships,placed_by_purpose,other_added_by_group,troop_convoy_ships,divisions_at_sea";
    public const string WhyHead = "campaign,seed,lever,day,side,kind,reason,groups,ships";
}
