using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P9, package H, the war around the player: roughly even, with scars) The Career month: East Asia on Normal as
// a junior captain ("Philippine Sea, east of Samar", PHM Squadron 1), red taken over at the start, his own groups kept sailing by the script, every
// contact auto-resolved and every join left alone, promotions taken on fixed days (a task group on day 5, a sector on day 10, a fleet on day 15,
// the theatre on day 20: the first offer each), any other offer declined. A P9 tally per day (P9Tally) and its faults; the same month with P9
// switched off for what his own command met. DCM_LONGRUN=1 only, run alone (16 GB: DCM_P9_OFF=0 skips the second month).
internal sealed class P9Tally
{
    private const string Blue = "blue", Red = "red";
    public readonly List<string> Faults = new List<string>();
    public readonly List<string> Days = new List<string>();
    // What his own command met, by day: arrivals placed against a group of his, chases at his groups, battles of his.
    public readonly SortedDictionary<int, (int Arrivals, int Chases, int Battles)> Met = new SortedDictionary<int, (int, int, int)>();
    // The allied fleets' start (each row's size when first seen) and the days each sat below it.
    private readonly Dictionary<string, int> _start = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _daysBelow = new Dictionary<string, int>(StringComparer.Ordinal);
    private int _deliveriesSeen, _occasionsSeen;
    private readonly HashSet<DateTime> _occasions = new HashSet<DateTime>();
    private readonly Dictionary<string, int> _deliveriesByKind = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _deliveriesByPort = new Dictionary<string, int>(StringComparer.Ordinal);
    private int _capitalsAtStart = -1;
    private readonly HashSet<int> _capitalIds = new HashSet<int>();
    private readonly List<string> _surges = new List<string>();
    private readonly List<string> _helps = new List<string>();
    private Surge _surgeOn;
    // (Each put-off of the battle elsewhere and why: his peaks and the landings' in view, and whether a region qualified.)
    private readonly List<string> _putOffs = new List<string>();
    private (Surge Surge, int PutOff) _putOffSeen;
    private DateTime _peakDueAtSurge;
    private bool _hisBattleInSurge;
    private GroupHelp _help;
    private DateTime _noHelpBeforeAtHelp;
    // ((P9, fix 4) The help watched while it follows: steps, steps its helper was on its Follow, the post it began under; helps ended,
    // and of those ended after a change of post.)
    private int _helpSteps, _helpFollowing, _helpPost;
    public int HelpsEnded, HelpsAcrossAPost, LoansBack;
    private readonly Dictionary<int, (string Name, int LoanedFor)> _hullInfo = new Dictionary<int, (string, int)>();
    public bool HelpFollowing => _help != null;
    private readonly HashSet<int> _hulls = new HashSet<int>();
    public int TheatreDay = 20;
    public DateTime Start;
    private int _lastDay = -1;
    private readonly List<int> _helperFought = new List<int>();

    private static bool Capital(CampaignSim sim, Hull h) => BattleImportance.IsCapital(sim.Catalog, h);

    // Allied hulls (his side, not a convoy's, outside his post) and capital ones among them.
    private static IEnumerable<(TaskForce Group, Hull Hull)> Allied(CampaignSim sim)
    {
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        foreach (TaskForce t in state.TaskForces)
            if (t.SideId == Blue && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode n && !tree.Inside(n))
                foreach (Hull h in t.Ships)
                    yield return (t, h);
    }

    // Every step: the hulls of his side gone without a loss logged, the help's end, the surge's watch.
    public void Step(CampaignSim sim, bool p9On)
    {
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        int day = (int)Math.Floor((state.Now - Start).TotalDays);
        // (Nothing removes an allied unit: a hull of his side gone is a loss logged, else a fault.) ((P9, fix 3) Counted
        // honestly with convoys: a warship of his side that joins a convoy is still there (every hull of his side, convoys' too, counts as
        // present); the hulls watched are those outside convoys, so a convoy's merchant ships, which leave the map when their voyage ends
        // (Sim/Lanes), are not in this claim.)
        var now = new HashSet<int>(state.TaskForces.Where(t => t.SideId == Blue).SelectMany(t => t.Ships).Select(h => h.Id));
        foreach (Hull h in state.Refitting)
            now.Add(h.Id);
        if (_hulls.Count > 0)
            foreach (int gone in _hulls.Where(id => !now.Contains(id)).ToList())
            {
                string key = CampaignLogs.KeyOf(new Hull { Id = gone });
                if (state.Log.Losses.Any(e => e.UnitKey == key) || (state.Log.Held?.Any(e => e.UnitKey == key) ?? false))
                    continue;
                // (A ship lent to him (Hull.LoanedFor) goes back when her order ends: taken off the map and told, "<name> returns to ...",
                // Sim/AdmiraltyRequests.LoansBack. His loans' rule, not an allied unit's: counted, not a fault.)
                _hullInfo.TryGetValue(gone, out var info);
                if (info.LoanedFor != 0 && state.Messages.Any(m => m.Text.StartsWith($"{info.Name} returns to ")))
                {
                    LoansBack++;
                    continue;
                }
                Faults.Add($"{state.Now:MM-dd HH:mm}: hull {gone} ({info.Name}{(info.LoanedFor != 0 ? ", lent" : "")}) of his side gone with no loss logged");
            }
        _hulls.Clear();
        _hulls.UnionWith(state.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null).SelectMany(t => t.Ships).Select(h => h.Id));
        foreach (Hull h in state.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null).SelectMany(t => t.Ships))
            _hullInfo[h.Id] = (h.Name, h.LoanedFor);
        foreach (Hull h in state.Refitting)
            _hulls.Add(h.Id);
        AlliedWarState w = tree.Allied;
        bool theatre = !AlliedWar.On(state);
        // (Deliveries: in port, never above the start, never a capital ship, never into his command, never once P9 is off.)
        if (w != null)
        {
            for (int i = Math.Max(0, Math.Min(_deliveriesSeen, w.Delivered.Count)); i < w.Delivered.Count; i++)
                Delivered(sim, w.Delivered[i], theatre || !p9On);
            _deliveriesSeen = w.Delivered.Count;
            foreach (var row in w.Fleets)
            {
                if (!_start.ContainsKey(row.Key))
                    _start[row.Key] = row.Value.Ships.Count;
                if (row.Value.Ships.Count > _start[row.Key])
                    Faults.Add($"{state.Now:MM-dd HH:mm}: {row.Key}'s row grew past its start ({row.Value.Ships.Count} > {_start[row.Key]})");
            }
            // (Help: each occasion once; never with P9 off or at the theatre post.)
            foreach (HelpOccasion o in w.Occasions)
                if (_occasions.Add(o.At))
                {
                    _helps.Add($"{o.At:MM-dd HH:mm} odds {o.Odds:0.0} roll {o.Roll:0.00}/{o.Share:0.00} {(o.HelperId != 0 ? $"sent {state.TaskForces.FirstOrDefault(t => t.Id == o.HelperId)?.Name ?? o.HelperId.ToString()}" : o.Roll < o.Share || AlliedWar.HelpForcedForTests ? "nobody free" : "not helped")}");
                    _occasionsSeen++;
                    if (theatre || !p9On)
                        Faults.Add($"{state.Now:MM-dd HH:mm}: an occasion of help {(p9On ? "at the theatre post" : "with P9 off")}");
                }
        }
        if (tree.Help is GroupHelp help && help.Unasked && _help == null)
        {
            _help = help;
            _noHelpBeforeAtHelp = tree.NoHelpBefore;
            _helpSteps = _helpFollowing = 0;
            _helpPost = tree.PlayerNode?.Id ?? 0;
        }
        else if (_help != null && tree.Help == _help)
        {
            // ((P9, fix 4) While it follows: its Follow on his group, step by step.)
            _helpSteps++;
            if (state.Mover(_help.HelperId) is TaskForce helper && helper.Mission?.Kind == MissionKind.Follow && helper.Mission.TargetId == _help.ForId)
                _helpFollowing++;
        }
        else if (_help != null && tree.Help != _help)
        {
            if (tree.NoHelpBefore > _noHelpBeforeAtHelp && tree.NoHelpBefore > state.Now)
                Faults.Add($"{state.Now:MM-dd HH:mm}: unasked help's end set his ask's wait ({tree.NoHelpBefore:MM-dd HH:mm})");
            TaskForce helper = state.TaskForces.FirstOrDefault(t => t.Id == _help.HelperId), his = state.TaskForces.FirstOrDefault(t => t.Id == _help.ForId);
            string why = helper == null ? "its helper lost" : his == null ? "his group lost" : !his.AtSea ? "his group in port" : state.Now >= _help.Until ? "its time up"
                : !Career.Commands(state, his) ? "his group no longer his" : "ended";
            bool posted = (tree.PlayerNode?.Id ?? 0) != _helpPost;
            CommandNode node = helper != null ? tree.NodeOf(helper.Id) : null;
            string after = node == null ? "" : tree.Inside(node) ? ", now inside his post (his)" : node.Job?.StartsWith(Admiralty.HelpJob) == true ? ", in a chase, let go after it" : ", back to its sector's work";
            _helps.Add($"  ended {state.Now:MM-dd HH:mm} ({why}{(posted ? ", after a change of post while it followed" : "")}{after}; following {_helpFollowing} of {_helpSteps} steps)");
            HelpsEnded++;
            if (posted)
                HelpsAcrossAPost++;
            _help = null;
        }
        // (The battle elsewhere: never where a group of his is at sea when aimed, never moving his peak.)
        SideAiState red = sim.AI.Memory(Red);
        RhythmState r = red.Rhythm;
        if (r.Surge is Surge late && !late.Begun && (late != _putOffSeen.Surge || late.PutOff != _putOffSeen.PutOff))
        {
            if (late.PutOff > 0 && (late != _putOffSeen.Surge || late.PutOff > _putOffSeen.PutOff))
                _putOffs.Add(Why(sim, red, late));
            _putOffSeen = (late, late.PutOff);
        }
        else if (r.Surge == null && _putOffSeen.Surge != null && !_putOffSeen.Surge.Begun)
        {
            _putOffs.Add($"{state.Now:MM-dd HH:mm} #{_putOffSeen.Surge.N} skipped after {_putOffSeen.PutOff} put-offs");
            _putOffSeen = default;
        }
        if (r.Surge is Surge s && s.Begun && _surgeOn != s)
        {
            _surgeOn = s;
            _peakDueAtSurge = r.Peak?.Due ?? default;
            _hisBattleInSurge = false;
            if (theatre || !p9On)
                Faults.Add($"{state.Now:MM-dd HH:mm}: a battle elsewhere {(p9On ? "at the theatre post" : "with P9 off")}");
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == Blue && t.AtSea && Career.Commands(state, t)))
                if (Rhythm.RegionKey(state, t.Position) == s.Region)
                    Faults.Add($"{state.Now:MM-dd HH:mm}: the battle elsewhere in {s.Region}, where {t.Name} of his sails");
            if (tree.SectorNode(s.Region) is CommandNode sector && tree.Inside(sector))
                Faults.Add($"{state.Now:MM-dd HH:mm}: the battle elsewhere inside his command ({s.Region})");
            _surges.Add($"{s.Due:MM-dd HH:mm} {s.Region} warned {s.Warned} put off {s.PutOff}{(s.NearHim ? " near him" : s.Near ? " rolled near, none beside him" : "")}");
        }
        else if (_surgeOn != null && r.Surge != _surgeOn)
        {
            Surge over = _surgeOn;
            _surges[_surges.Count - 1] += $": {over.Battles} battles, allies lost {over.Lost.Values.Sum()}, enemy {over.EnemyLost}";
            if (_peakDueAtSurge != default && r.Peak != null && r.Peak.Due != _peakDueAtSurge && !_hisBattleInSurge && r.LastPeakDue != _peakDueAtSurge)
                Faults.Add($"{state.Now:MM-dd HH:mm}: his peak moved during the battle elsewhere ({_peakDueAtSurge:MM-dd HH:mm} to {r.Peak.Due:MM-dd HH:mm}) with no battle of his");
            _surgeOn = null;
        }
        if (day != _lastDay)
        {
            _lastDay = day;
            Day(sim, day);
        }
    }

    private static string Why(CampaignSim sim, SideAiState red, Surge s)
    {
        RhythmState r = red.Rhythm;
        var peaks = new List<string>();
        if (r.Peak != null)
            peaks.Add($"his peak {r.Peak.Due:MM-dd HH:mm}");
        if (r.Anchored != null)
            peaks.Add($"anchored {r.Anchored.Due:MM-dd HH:mm}");
        if (r.LastPeakDue != default)
            peaks.Add($"last {r.LastPeakDue:MM-dd HH:mm}");
        foreach (EnemyLanding l in red.Landings.Where(l => l.Outcome == null && l.PeakDue != default))
            peaks.Add($"landing {l.PeakDue:MM-dd HH:mm}");
        string region = sim.AI.Rhythm.SurgeRegion(red, s.Near).Region;
        return $"{sim.State.Now:MM-dd HH:mm} #{s.N} put off {s.PutOff} (due {s.Due:MM-dd HH:mm}; {string.Join(", ", peaks)}; a region now: {region ?? "none"}; post {sim.State.Command.PlayerNode?.Level})";
    }

    private void Delivered(CampaignSim sim, AlliedDelivery d, bool forbidden)
    {
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        string at = $"{state.Now:MM-dd HH:mm} delivery for {d.FleetId}";
        if (forbidden)
            Faults.Add($"{at}: with P9 off or at the theatre post");
        foreach (int id in d.HullIds)
        {
            TaskForce g = state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == id));
            Hull h = g?.Ships.First(x => x.Id == id);
            if (g == null)
                continue;
            if (g.AtSea || g.PortId != d.PortId)
                Faults.Add($"{at}: {h.Name} at sea or not at {d.PortId}");
            if (Capital(sim, h))
                Faults.Add($"{at}: a capital ship, {h.Name}");
            if (tree.NodeOf(g.Id) is CommandNode n && tree.Inside(n) || Career.CommandsBase(state, d.PortId))
                Faults.Add($"{at}: into his command ({d.PortId})");
            // ((1.0.1) In any safe allied port, but under its own fleet: no other fleet grows.)
            if (tree.FleetOf(tree.NodeOf(g.Id))?.FleetId != d.FleetId)
                Faults.Add($"{at}: {h.Name} not under {d.FleetId} ({tree.FleetOf(tree.NodeOf(g.Id))?.FleetId})");
            string kind = sim.Catalog.IsSubmarine(h.UnitIni) ? "submarine" : state.Definition.ground?.lift != null && state.Definition.ground.lift.TryGetValue(h.UnitIni, out int lift) && lift > 0 ? "landing ship" : "surface";
            _deliveriesByKind[kind] = _deliveriesByKind.TryGetValue(kind, out int k) ? k + 1 : 1;
        }
        if (d.Aircraft > 0)
            _deliveriesByKind["aircraft"] = (_deliveriesByKind.TryGetValue("aircraft", out int a) ? a : 0) + d.Aircraft;
        // ((P9, fix 3) The port or field belongs to the delivery's fleet: the sector it lies in is under that fleet.)
        // ((1.0.1: ships may come to any safe allied port, under their own fleet, checked above) The field only.)
        foreach (string place in new[] { d.FieldId }.Where(p => p != null))
            if (!(state.Base(place) is BaseDefinition b && tree.SectorAt(state, state.Position(b)) is CommandNode sector && tree.FleetOf(sector)?.FleetId == d.FleetId))
                Faults.Add($"{at}: {place} is not in {d.FleetId}'s own waters ({(state.Base(place) is BaseDefinition x ? tree.FleetOf(tree.SectorAt(state, state.Position(x)))?.FleetId : "no such base")})");
        string where = d.PortId ?? d.FieldId ?? "?";
        _deliveriesByPort[where] = _deliveriesByPort.TryGetValue(where, out int p) ? p + 1 : 1;
    }

    // His command's battle (Battles.Fought, any battle a group of his took part in): counted for the day, and for the surge's watch.
    public void Battle(CampaignSim sim, BattlePlan plan)
    {
        CampaignState state = sim.State;
        bool his = plan.Units.Any(u => u.TaskForce != null && Career.Commands(state, u.TaskForce));
        if (his)
        {
            _hisBattleInSurge = true;
            int day = (int)Math.Floor((state.Now - Start).TotalDays);
            Met.TryGetValue(day, out var m);
            Met[day] = (m.Arrivals, m.Chases, m.Battles + 1);
        }
        if (_help != null && plan.Units.Any(u => u.TaskForce?.Id == _help.HelperId))
            _helperFought.Add(_help.HelperId);
    }

    public void Arrival(CampaignSim sim, Arrival a)
    {
        CampaignState state = sim.State;
        if (a.TargetId == 0 || !(state.Mover(a.TargetId) is TaskForce t) || !Career.Commands(state, t))
            return;
        int day = (int)Math.Floor((state.Now - Start).TotalDays);
        Met.TryGetValue(day, out var m);
        Met[day] = (m.Arrivals + 1, m.Chases, m.Battles);
    }

    public void Chase(CampaignSim sim)
    {
        int day = (int)Math.Floor((sim.State.Now - Start).TotalDays);
        Met.TryGetValue(day, out var m);
        Met[day] = (m.Arrivals, m.Chases + 1, m.Battles);
    }

    // (The brake never reaches a region where a group of his is at sea: its share as without the brake.) At each red plan.
    public void Plan(CampaignSim sim)
    {
        CampaignState state = sim.State;
        if (!AlliedWar.On(state))
            return;
        SideAiState red = sim.AI.Memory(Red);
        var pace = Rhythm.Of(state);
        Peak peak = Rhythm.PeakUnderWay(state, red);
        foreach (RegionPace p in red.Rhythm.Pace.Values.Where(p => p.Mine > 0))
        {
            bool peakHere = peak != null && peak.Region == p.Region;
            double day = Rhythm.DayShare(state, Red, p.Region, pace);
            double want = !peakHere ? day * p.Ours : day * (p.Ours - p.Mine) + p.MineTop;
            if (Math.Abs(p.Share - want) > 1e-6 * Math.Max(1, want))
                Faults.Add($"{state.Now:MM-dd HH:mm}: {p.Region}, where a group of his sails, measured at {p.Share:0.0}, not the unbraked {want:0.0} (factor {AlliedWar.BrakeFactor(state):0.00})");
        }
    }

    private void Day(CampaignSim sim, int day)
    {
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        AlliedWarState w = tree.Allied;
        var fleets = new List<string>();
        if (w != null)
            foreach (var row in w.Fleets)
            {
                int present = row.Value.Ships.Count(u => u.Inside || state.TaskForces.Any(t => t.Ships.Any(h => h.Id == u.Id)) || state.Refitting.Any(h => h.Id == u.Id));
                int start = _start.TryGetValue(row.Key, out int s0) ? s0 : row.Value.Ships.Count;
                if (present < start)
                    _daysBelow[row.Key] = (_daysBelow.TryGetValue(row.Key, out int b) ? b : 0) + 1;
                fleets.Add($"{row.Key} {present}/{start}");
            }
        // (The allied capital ships at the start, by hull: how many are lost for good since, wherever they sailed later.)
        if (_capitalsAtStart < 0)
        {
            _capitalIds.UnionWith(Allied(sim).Where(x => Capital(sim, x.Hull)).Select(x => x.Hull.Id));
            _capitalsAtStart = _capitalIds.Count;
        }
        int capitals = _capitalIds.Count(id => _hulls.Contains(id));
        var held = state.Definition.sides.ToDictionary(s => s.id, s => state.Definition.bases.Count(b => state.OwnerOf(b.id) == s.id));
        string post = tree.PlayerNode is CommandNode node ? $"{node.Level}" : "none";
        Met.TryGetValue(day - 1, out var met);
        // (Read apart from P9's record, so the month with P9 off shows it too: the allied ships afloat by fleet, outside his post.)
        string afloat = string.Join(", ", Allied(sim).GroupBy(x => tree.FleetOf(tree.NodeOf(x.Group.Id))?.FleetId ?? "none")
            .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
        Days.Add($"day {day} ({state.Now:MM-dd}) post {post}: afloat {afloat}; war will blue {WarWill.Of(state, Blue):0} red {WarWill.Of(state, Red):0}, lead {AlliedWar.Lead(state):+0;-0;0}, brake {AlliedWar.BrakeFactor(state):0.00}; "
                 + $"bases blue {held[Blue]} red {held[Red]}; fleets {string.Join(", ", fleets)}; allied capitals afloat {capitals} of {_capitalsAtStart}; "
                 + $"deliveries {_deliveriesSeen}, help occasions {_occasionsSeen}, surges {sim.AI.Memory(Red).Rhythm.Surges} (skipped {sim.AI.Memory(Red).Rhythm.SurgesSkipped}); "
                 + $"yesterday his command met {met.Arrivals} arrivals, {met.Chases} chases, {met.Battles} battles");
    }

    public string Report(int days) =>
        $"P9, {days} days: deliveries {_deliveriesSeen} ({string.Join(", ", _deliveriesByKind.Select(k => $"{k.Key} {k.Value}"))}; by place {string.Join(", ", _deliveriesByPort.Select(k => $"{k.Key} {k.Value}"))}); "
        + $"fleets below their start on {string.Join(", ", _daysBelow.Select(d => $"{d.Key} {d.Value} days"))}; "
        + $"battles elsewhere {_surges.Count} [{string.Join("; ", _surges)}] put-offs [{string.Join("; ", _putOffs)}]; help [{string.Join("; ", _helps)}], helpers that fought {_helperFought.Distinct().Count()}, ships lent to him gone back {LoansBack}"
        + "\n        " + string.Join("\n        ", Days);
}

internal static partial class GameMasterLongRunTests
{
    // ((P9: P9Tally's delivery-port check seen failing) Not a long run: on the Career start
    // "east of Samar", a delivery staged in P9's record for the 7th Fleet North, three times: at Apra Harbor (the 7th Fleet South's waters)
    // the tally faults it as outside the fleet's own waters; at Yokosuka (its own) it does not; and a field staged the same way at Andersen
    // (Guam) faults too.) ((1.0.1: ships may come to any safe allied port but stay under their own fleet)
    // At Apra Harbor a group left under the 7th Fleet South's sector faults as not under its fleet; at Yokosuka not; the field still by its
    // waters.)
    public static void TheCareerTallyFaultsADeliveryOutsideItsFleetsWaters()
    {
        CampaignSim sim = CarryOnTests.World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        tree.Allied ??= new AlliedWarState();
        var tally = new P9Tally { Start = state.Now };
        tally.Step(sim, true);
        string Staged(string port, string field)
        {
            var d = new AlliedDelivery { At = state.Now, FleetId = "7th_fleet_north", PortId = port, FieldId = field };
            if (port != null)
                d.HullIds.Add(sim.Shipyards.Replace("usn_ff_knox_84", null, state.Base(port), "blue").Ships[0].Id);
            else
                d.Aircraft = 1;
            tree.Sync(state);
            int before = tally.Faults.Count;
            tree.Allied.Delivered.Add(d);
            tally.Step(sim, true);
            return string.Join(" | ", tally.Faults.Skip(before).Where(f => f.Contains("own waters") || f.Contains("not under")));
        }
        string apra = Staged("guam", null), yokosuka = Staged("yokosuka", null);
        string field = state.Definition.bases.FirstOrDefault(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == "blue"
                                                                 && GeoPoint.DistanceNm(state.Position(b), state.Position(state.Base("guam"))) < 60)?.id;
        Assert.True(field != null, "(an airfield of his side on Guam)");
        string andersen = Staged(null, field);
        Console.WriteLine($"    (Apra Harbor: {apra}; Yokosuka: {(yokosuka == "" ? "no fault" : yokosuka)}; {field}: {andersen})");
        Assert.True(apra.Contains("not under 7th_fleet_north"), $"a delivery at Apra Harbor for the 7th Fleet North, left under the South's, faulted: {apra}");
        Assert.True(yokosuka == "", $"one at Yokosuka not: {yokosuka}");
        Assert.True(andersen.Contains($"{field} is not in 7th_fleet_north's own waters"), $"a field on Guam faulted too: {andersen}");
    }

    // ((Rework P9, H) The Career month. DCM_LONGRUN=1 only; DCM_P9_OFF=0: the month with P9 on only.)
    public static void ACareerMonthHoldsTheBalance()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        // (DCM_P9_DAYS: a shorter month, to try the script.)
        int days = int.TryParse(Environment.GetEnvironmentVariable("DCM_P9_DAYS"), out int asked) && asked > 0 ? asked : 30;
        (P9Tally on, string summaryOn) = CareerMonth(days, p9: true);
        Console.WriteLine("    " + summaryOn);
        if (Environment.GetEnvironmentVariable("DCM_P9_OFF") != "0")
        {
            AlliedWar.Enabled = false;
            try
            {
                (P9Tally off, string summaryOff) = CareerMonth(days, p9: false);
                // (What his own command met, P9 on against off, day by day: a finding, not a fault. (The draws at his command are
                // numbered on their own now (Cast.Decide's `his`); what still parts the months is the world itself: the allies' ships fighting the
                // same enemy groups, his reliefs and promotions, the places free of other ships.))
                string Of(P9Tally t, int d) => t.Met.TryGetValue(d, out var m) ? $"{m.Arrivals}/{m.Chases}/{m.Battles}" : "0/0/0";
                Console.WriteLine("    his command met (arrivals/chases/battles), on | off: "
                                  + string.Join(", ", Enumerable.Range(0, days).Select(d => $"d{d} {Of(on, d)}|{Of(off, d)}")));
                Console.WriteLine($"    in all: on {on.Met.Values.Sum(m => m.Arrivals)}/{on.Met.Values.Sum(m => m.Chases)}/{on.Met.Values.Sum(m => m.Battles)}, "
                                  + $"off {off.Met.Values.Sum(m => m.Arrivals)}/{off.Met.Values.Sum(m => m.Chases)}/{off.Met.Values.Sum(m => m.Battles)}");
                Console.WriteLine("    (P9 off) " + summaryOff);
                Assert.True(off.Faults.Count == 0, $"P9 off: {string.Join("\n", off.Faults.Take(20))}");
            }
            finally
            {
                AlliedWar.Enabled = true;
            }
        }
        Assert.True(on.Faults.Count == 0, $"{string.Join("\n", on.Faults.Take(30))}");
    }

    // ((P9, fix 4: the Career month never sent unasked help) A finding, not a cover: the same start for DCM_P9_HELP_DAYS
    // (10) days with every occasion's roll taken as a yes (AlliedWar.HelpForcedForTests), from DCM_P9_HELP_START (default "pac_us_tokara", nearer
    // the fighting than Samar); the first time a helper follows him the script takes the next promotion at once. The month's faults apply; how
    // many occasions found a helper is printed (in the runs from Samar and Tokara: none, every one "nobody free": in a busy war every
    // allied group near him has work). The helper really sent, following, its end and a promotion while it follows, in the full game loop:
    // AlliedHelpTests.AHelperFollowsAndEndsInTheFullGame. DCM_LONGRUN=1 only.
    public static void ACareerFortnightSendsHelp()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        int days = int.TryParse(Environment.GetEnvironmentVariable("DCM_P9_HELP_DAYS"), out int asked) && asked > 0 ? asked : 10;
        AlliedWar.HelpForcedForTests = true;
        try
        {
            (P9Tally tally, string summary) = CareerMonth(days, p9: true, promoteWhileHelped: true, start: Environment.GetEnvironmentVariable("DCM_P9_HELP_START") ?? "pac_us_tokara");
            Console.WriteLine("    " + summary);
            Console.WriteLine($"    (helpers sent and ended: {tally.HelpsEnded}, of those across a change of post: {tally.HelpsAcrossAPost})");
            Assert.True(tally.Faults.Count == 0, $"{string.Join("\n", tally.Faults.Take(30))}");
        }
        finally
        {
            AlliedWar.HelpForcedForTests = false;
        }
    }

    private static (P9Tally Tally, string Summary) CareerMonth(int days, bool p9, bool promoteWhileHelped = false, string start = "pac_us_samar")
    {
        var clock = Stopwatch.StartNew();
        const string id = "east_asia_1985";
        CampaignDefinition definition = GameMasterWorlds.Def(id);
        definition.fogOfWar = true;
        IUnitCatalog catalog = new GameLikeCatalog(RatingsTests.CatalogOf(1985));
        // (DCM_P9_DIFFICULTY=Easy|Normal|Hard: the month on another difficulty, for how often the battle elsewhere comes.)
        Difficulty difficulty = Enum.TryParse(Environment.GetEnvironmentVariable("DCM_P9_DIFFICULTY"), true, out Difficulty chosen) ? chosen : Difficulty.Normal;
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = "blue", Difficulty = difficulty, Mode = CampaignMode.Career }),
                                  GameMasterWorlds.Nav(id), catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        if (int.TryParse(Environment.GetEnvironmentVariable("DCM_LONGRUN_SEED"), out int gameSeed) && gameSeed != 0)
            state.GroupSeed = gameSeed;
        state.Command.Sync(state);
        CareerStartDefinition samar = definition.careerStarts.Start(start);
        Assert.True(CareerStarts.Apply(sim, samar, "US", CareerStarts.DefaultPick(definition, catalog, samar, "US", state)) == null, "(the Career start taken)");
        state.Command.Sync(state);
        SideAiState red = sim.AI.Memory("red");
        red.TakenOver = true;
        red.TakeoverAt = state.Now;
        red.TakeoverStrength = sim.AI.Cast.SideStrength("red");
        var tally = new P9Tally { Start = state.Now };
        sim.AI.Cast.Placing = (arrival, place, way) => tally.Arrival(sim, arrival);
        sim.Battles.Fought += (plan, destroyed) => tally.Battle(sim, plan);
        var chases = new HashSet<int>();
        DateTime through = default;
        var promotions = new SortedDictionary<int, int> { { 5, 1 }, { 10, 2 }, { 15, 3 }, { 20, PlayerCommander.AdmiralRank } };
        var promoted = new List<string>();
        int battles = 0, declined = 0, joins = 0;
        DateTime end = state.Now.AddDays(days);
        while (state.Now < end)
        {
            int day = (int)Math.Floor((state.Now - tally.Start).TotalDays);
            // ((Fix 4) The first time a helper follows him: the next promotion at once.)
            if (promoteWhileHelped && tally.HelpFollowing && promotions.Count > 0)
            {
                promoteWhileHelped = false;
                var next = promotions.First();
                promotions.Remove(next.Key);
                CareerPaper paper = Promotions.Offer(state, catalog, next.Value);
                string refused = Promotions.Choose(state, catalog, paper, paper.Default);
                promoted.Add($"day {day} rank {next.Value} (while helped): {(refused ?? (state.Command.PlayerNode is CommandNode n ? $"{n.Level} {Career.PostName(state, n)}" : "?"))}");
                state.Command.Sync(state);
            }
            // (Promotions on fixed days: the offer made and its default (first) post taken.)
            if (promotions.FirstOrDefault(p => p.Key <= day) is KeyValuePair<int, int> due && due.Key != 0)
            {
                promotions.Remove(due.Key);
                CareerPaper paper = Promotions.Offer(state, catalog, due.Value);
                string refused = Promotions.Choose(state, catalog, paper, paper.Default);
                promoted.Add($"day {day} rank {due.Value}: {(refused ?? (state.Command.PlayerNode is CommandNode n ? $"{n.Level} {Career.PostName(state, n)}" : "?"))}");
                state.Command.Sync(state);
            }
            // (Any other paper: a relief read, an offer that came by itself declined.)
            foreach (CareerPaper paper in state.CareerProgress.Papers.ToList())
                if (paper.Kind == CareerPaperKind.Promotion)
                {
                    Promotions.Decline(state, paper);
                    declined++;
                }
                else
                {
                    promoted.Add($"day {day} {paper.Kind}: {(state.Command.PlayerNode is CommandNode now ? Career.PostName(state, now) : "?")}");
                    Promotions.Read(state, paper);
                }
            sim.Advance(state.Now.AddMinutes(10));
            // (Another command's battle with his units in reach: every join refused, STAY OUT as the contact screen's, settled by its commanders
            // without his units.)
            if (state.PendingEngagement is Engagement other && !CommandBattles.PlayersBattle(state, other) && CommandBattles.JoinAsked(sim, other))
            {
                joins++;
                if (CommandBattles.Settle(sim, other) is string how)
                    sim.OnCommanderSettled(other, how);
                state.PendingEngagement = null;
            }
            if (state.PendingEngagement is Engagement contact)
            {
                Deployment deployment = ContactDefaults.Preset(sim, contact);
                if (!ContactDefaults.Empty(deployment))
                {
                    BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                    ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact)));
                    battles++;
                }
                else if (contact.Landing != null && !state.IsPlayerSide(contact.Landing.AttackerSideId))
                {
                    sim.Invasions.LeaveToGarrison(contact);
                    battles++;
                }
                state.PendingEngagement = null;
            }
            state.PendingMerge = null;
            sim.Held = false;
            tally.Step(sim, p9);
            if (red.CastThrough != through)
            {
                through = red.CastThrough;
                tally.Plan(sim);
                foreach (InterceptTask chase in red.Tasks.OfType<InterceptTask>().Where(c => !c.Homeward && chases.Add(c.Id)))
                    if (state.Mover(chase.TargetId) is TaskForce target && target.SideId == "blue" && Career.Commands(state, target))
                        tally.Chase(sim);
                // (His own groups, under his direct control, kept sailing: a new 250 nm course when none.)
                CommandTree tree = state.Command;
                foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t) && !tree.Automatic(t.Id)).OrderBy(t => t.Id).ToList())
                {
                    if (!t.AtSea && sim.Orders.Sortie(t) != null)
                        continue;
                    if (t.Route.Count > 0)
                        continue;
                    GeoPoint from = t.Position;
                    GeoPoint? next = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(from, (t.Id * 37 + i * 15) % 360, 250))
                        .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
                    if (next != null)
                        sim.Orders.SetCourse(t, next.Value, append: false, enterPort: false);
                }
            }
        }
        string summary = $"Career month (East Asia, Normal, P9 {(p9 ? "on" : "off")}): {battles} contacts he fought, {joins} joins offered and refused, promotions [{string.Join("; ", promoted)}], {declined} offers declined, "
                         + $"{clock.Elapsed.TotalSeconds:0} s\n      " + tally.Report(days);
        return (tally, summary);
    }
}
