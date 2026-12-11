using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P2/P3: five days of East Asia checking at every plan that nothing was placed inside the test and nothing held
// was removed) The game master over a long run, the whole sim stepping as the game steps it (10 minutes a step), the fog on, the player's fleet
// sent to sea by the test and every contact fought out as the contact screen's auto-resolve does (ContactDefaults). Watched through the cast's
// own hooks (Cast.Placing, Cast.Leaving), at the moment each thing is done, before anything of his moves again:
// - every group the cast placed passed its test then (Cast.Refusal recomputed for its place; the last resort's port test; never "forced"), and,
//   read apart from the cast's code, (nothing of his within Cast.ArriveClearNm of a sea or port arrival, a sea arrival on open water
//   in its base's sea; the last resort's port with no ship of his within Invasions.LookNm nor flight within Invasions.ReconNm (C7));
// - nothing he held was removed: no contact, datum or spotter's hold of his on a group that leaves, and none of his movers within ClearNm of it
//   at sea;
// - no exception;
// - (no starting total, anywhere: the enemy's total is no rule any more: reported, with its group count at the takeover and at the
//   end, and what was placed for what (R5g: the churn).
// FiveDaysOfEastAsiaKeepTheCastsRules runs with the suite; the fortnight of all four campaigns only with DCM_LONGRUN=1 (as the repo's other
// long runs, e.g. MIDWAY, BIG).
// The game's units of a year (the snapshot) answering as the game's own catalogue does where the snapshot is strict (Game/Units/UnitCatalog):
// a weapon it has no file for is one of its category only, as the engine's ground weapons ("ground-gun", "ground-sam-<nm>") are in a battle
// the long run fights out; a unit it doesn't have, none. (The snapshot throws, to catch a stale snapshot in the targeted tests.)
internal sealed class GameLikeCatalog : IUnitCatalog
{
    private readonly IUnitCatalog _inner;

    public GameLikeCatalog(IUnitCatalog inner) => _inner = inner;

    private static T Or<T>(Func<T> read, T otherwise)
    {
        try
        {
            return read();
        }
        catch (KeyNotFoundException)
        {
            return otherwise;
        }
    }

    public WeaponSpec Weapon(string ammo) => Or(() => _inner.Weapon(ammo), new WeaponSpec { Key = ammo, Category = AmmoCategory(ammo) });
    public AircraftSpec Aircraft(string unitIni) => Or(() => _inner.Aircraft(unitIni), null);
    public ShipSpec Ship(string unitIni) => Or(() => _inner.Ship(unitIni), null);
    public string DisplayName(string unitIni) => Or(() => _inner.DisplayName(unitIni), unitIni);
    public double ShipSpeedKnots(string unitIni) => Or(() => _inner.ShipSpeedKnots(unitIni), 0);
    public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
    public string AmmoName(string ammo) => Or(() => _inner.AmmoName(ammo), ammo);
    public AmmoCategory AmmoCategory(string ammo) => Or(() => _inner.AmmoCategory(ammo), DynamicCampaignMod.Core.Data.AmmoCategory.Other);
}

// ((Rework P4, D5: GameMasterLongRunTests reports per campaign and checks at every plan) The counters of a
// game master's side over a long run, read from its saved records at every step (each kept long enough to be seen: the ambushes and attacks
// Rhythm.AmbushKeepHours after their end, the known groups' moves, the cripples, the limping groups' gaps), and the checks at every plan of
// the side: no P4 send that took a group of his over its top (with the peak's factor at a peak); no wait point in a corridor when set (Cast.
// Corridor) nor a hold point (Rhythm.InCorridor); never more than Rhythm.CounterRaidsPerDay counter raids a day; nothing of P4 but a rescue
// set in a region in Back's quiet; nothing of P4 for his side (the player's commanders' memory).
internal sealed class P4Tally
{
    // ((1.0.1, game master takeover, package 1) His groups' places and ports as the step's plan saw them (set by Run before each step), and a
    // question asked with them put back for its while: the plan runs before the step moves the groups (CampaignSim.StepTo), so a hold point
    // read after the step against his moved groups could fall in a corridor that was not there when it was chosen (the default seed's
    // Escort Flotilla 3 sailing on 30 nm towards Kure within the step).)
    internal static Dictionary<TaskForce, (GeoPoint Position, string PortId)> HisAtPlan;

    private static bool AtPlan(CampaignState state, Func<bool> ask)
    {
        if (HisAtPlan == null)
            return ask();
        var now = new List<(TaskForce Group, GeoPoint Position, string PortId)>();
        foreach (var kv in HisAtPlan)
            if (state.TaskForces.Contains(kv.Key))
            {
                now.Add((kv.Key, kv.Key.Position, kv.Key.PortId));
                (kv.Key.Position, kv.Key.PortId) = kv.Value;
            }
        try
        {
            return ask();
        }
        finally
        {
            foreach (var (group, position, port) in now)
                (group.Position, group.PortId) = (position, port);
        }
    }

    private readonly Dictionary<int, Ambush> _ambushes = new Dictionary<int, Ambush>();
    private readonly Dictionary<int, TimedAttack> _attacks = new Dictionary<int, TimedAttack>();
    private readonly Dictionary<int, int> _armsMost = new Dictionary<int, int>();
    private readonly HashSet<string> _known = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _knownBy = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly HashSet<string> _covered = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> _rescued = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> _cripples = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> _followed = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<string> _returns = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<DateTime> _counter = new HashSet<DateTime>();
    private readonly HashSet<string> _reinforced = new HashSet<string>(StringComparer.Ordinal);
    private readonly HashSet<DateTime> _doorsteps = new HashSet<DateTime>();
    private readonly Dictionary<int, DateTime> _doorstepGroups = new Dictionary<int, DateTime>();
    private readonly Dictionary<int, GeoPoint?> _holds = new Dictionary<int, GeoPoint?>();
    private int _battlesAllArms, _battlesSomeArms, _doorstepSunk, _overTop;
    public readonly List<string> Faults = new List<string>();
    public readonly HashSet<int> Left = new HashSet<int>();
    public readonly List<string> PeakSkipped = new List<string>();

    private static string Key(params object[] parts) => string.Join(":", parts);

    private static string Counts(IEnumerable<string> whys)
    {
        string s = string.Join(", ", whys.GroupBy(w => w).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
        return s.Length == 0 ? "none" : s;
    }

    // Each step: the records read.
    public void Step(CampaignSim sim, string side)
    {
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(side);
        RhythmState r = ai.Rhythm;
        foreach (Ambush a in r.Ambushes)
            _ambushes[a.Id] = a;
        foreach (TimedAttack a in r.Attacks)
        {
            _attacks[a.Id] = a;
            int arms = Rhythm.Arms(ai, a);
            if (!_armsMost.TryGetValue(a.Id, out int most) || arms > most)
                _armsMost[a.Id] = arms;
        }
        foreach (KnownMove m in r.KnownMoves)
            if (_known.Add(Key(m.GroupId, m.At.Ticks, m.Step)))
                _knownBy[m.Step] = _knownBy.TryGetValue(m.Step, out int n) ? n + 1 : 1;
        foreach (var c in ai.Covered)
            if (r.BeatenAt.ContainsKey(c.Key))
                _covered.Add(Key(c.Key, c.Value.Ticks));
        foreach (var g in r.LimpGap)
            if (g.Value.SentId != 0)
                _rescued.Add(Key(g.Key, g.Value.SentAt.Ticks));
        foreach (Cripple c in r.Cripples)
        {
            _cripples.Add(Key(c.TaskForceId, c.BattleAt.Ticks));
            if (c.GroupId != 0 || c.RaidFlown != default)
                _followed.Add(Key(c.TaskForceId, c.BattleAt.Ticks, c.GroupId != 0 ? "group" : "raid"));
        }
        foreach (StruckFrom s in r.StruckFrom)
            if (s.Answered)
                _returns.Add(Key(s.At.Ticks, s.FieldId ?? s.TaskForceId.ToString()));
        foreach (DateTime t in r.CounterRaids)
            _counter.Add(t);
        foreach (Reinforcement x in r.Reinforced)
            if (x.ArrivalIds.Count > 0)
                _reinforced.Add(Key(x.PortId, x.At.Ticks));
        if (r.Peak is Peak p && p.Doorstep != null && Rhythm.PeakUnderWay(state, ai) == p)
            _doorsteps.Add(p.Due);
        foreach (Arrival a in ai.Arrivals.Where(a => a.Box != null && a.GroupId != 0))
            if (!_doorstepGroups.ContainsKey(a.GroupId))
                _doorstepGroups[a.GroupId] = a.PlacedAt;
        foreach (var g in _doorstepGroups.ToList())
            if (!state.TaskForces.Any(t => t.Id == g.Key))
            {
                if (!Left.Contains(g.Key) && (state.Now - g.Value).TotalHours <= 24)
                    _doorstepSunk++;
                _doorstepGroups.Remove(g.Key);
            }
    }

    // At each plan round of the side: the checks.
    public void Plan(CampaignSim sim, string side, HashSet<int> ambushesBefore, HashSet<int> attacksBefore)
    {
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(side);
        RhythmState r = ai.Rhythm;
        string at = $"{state.Now:MM-dd HH:mm} {side}";
        // (No P4 send took a group of his over its top.)
        var p4 = ai.Tasks.OfType<InterceptTask>().Where(t => t.Since == state.Now && !t.Homeward
                                                            && (t.WaitAt != null || t.AttackId != 0 || t.Shadow || t.StopNearHisBaseNm > 0 || t.Why == "meeting the enemy's chaser")).ToList();
        foreach (var byTarget in p4.GroupBy(t => t.TargetId))
        {
            HisGroup his = r.Pace.Values.Select(x => x.Group(byTarget.Key)).FirstOrDefault(g => g != null);
            if (his == null)
                continue;
            double sent = byTarget.Sum(t => state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce g ? Commander.StrengthOf(sim.Catalog, g) : 0);
            if (his.Committed > his.Top + 1e-6)
            {
                _overTop++;
                if (his.Committed - sent <= his.Top + 1e-6)
                    Faults.Add($"{at}: P4's sends took his group {byTarget.Key} over its top ({his.Committed:0.0} of {his.Top:0.0}, P4 {sent:0.0})");
            }
        }
        // (No wait point in a corridor when set; no hold point when set or moved.)
        foreach (Ambush a in r.Ambushes.Where(a => !ambushesBefore.Contains(a.Id)))
        {
            if (sim.AI.Cast.Corridor(a.Point) is TaskForce whose)
                Faults.Add($"{at}: ambush {a.Id} set in {whose.Name}'s corridor");
            TaskForce his = Rhythm.Recorded(state, a.TaskForceId, a.LeadHullId);
            if (his != null && Rhythm.Quiet(state, ai, Rhythm.RegionKey(state, his.Position)))
                Faults.Add($"{at}: ambush {a.Id} set at {his.Name} in Back's quiet");
        }
        // ((P4) The shadows' points too: outside the corridor now.)
        foreach (InterceptTask arm in ai.Tasks.OfType<InterceptTask>().Where(t => t.HoldAt != null))
        {
            if (_holds.TryGetValue(arm.Id, out GeoPoint? was) && was is GeoPoint w && w.Lat == arm.HoldAt.Value.Lat && w.Lon == arm.HoldAt.Value.Lon)
                continue;
            _holds[arm.Id] = arm.HoldAt;
            if (state.Mover(arm.TargetId) is TaskForce his && AtPlan(state, () => sim.AI.Rhythm.InCorridor(arm.HoldAt.Value, his)))
                Faults.Add($"{at}: a hold point of {arm.MoverId} in a corridor ({arm.Describe(state)}, attack {arm.AttackId}, his {his.Name} at {his.Position}, point {arm.HoldAt.Value})");
        }
        foreach (TimedAttack a in r.Attacks.Where(a => !attacksBefore.Contains(a.Id)))
            if (Rhythm.Recorded(state, a.TaskForceId, a.LeadHullId) is TaskForce his && Rhythm.Quiet(state, ai, Rhythm.RegionKey(state, his.Position)))
                Faults.Add($"{at}: attack {a.Id} formed in Back's quiet");
        foreach (InterceptTask s in p4.Where(t => t.Shadow || t.StopNearHisBaseNm > 0))
            if (state.Mover(s.TargetId) is TaskForce his && Rhythm.Quiet(state, ai, Rhythm.RegionKey(state, his.Position)))
                Faults.Add($"{at}: {(s.Shadow ? "a shadow" : "a cripple's chase")} given in Back's quiet");
        // (Never more than two counter raids a day.)
        foreach (var day in _counter.GroupBy(t => t.Date))
            if (day.Count() > Rhythm.CounterRaidsPerDay)
                Faults.Add($"{at}: {day.Count()} counter raids on {day.Key:MM-dd}");
        // (Nothing of P4 for his side: the player's commanders' memory.)
        if (state.Command?.Memory is SideAiState mine)
        {
            if (mine.Tasks.Any(t => t is InterceptTask { Shadow: true } or InterceptTask { StopNearHisBaseNm: > 0 } or InterceptTask { AttackId: not 0 } || t is InterceptTask i && (i.WaitAt != null || i.HoldAt != null)
                                    || t is StationTask { FallBack: true }))
                Faults.Add($"{at}: a P4 task in the player's commanders' memory");
            if (mine.Rhythm.KnownMoves.Count + mine.Rhythm.Cripples.Count + mine.Rhythm.Ambushes.Count + mine.Rhythm.Attacks.Count + mine.Rhythm.JobDone.Count > 0)
                Faults.Add($"{at}: P4 records in the player's commanders' memory");
        }
    }

    // A battle: each attack of the side with an arm in it, all its arms in it or not.
    public void Battle(CampaignSim sim, string side, Engagement contact)
    {
        SideAiState ai = sim.AI.Memory(side);
        var inIt = new HashSet<int>(contact.Contacts.Select(m => m.Id));
        foreach (TimedAttack a in ai.Rhythm.Attacks.Where(a => a.Over == default))
        {
            List<int> arms = Rhythm.ArmTasks(ai, a).Select(t => t.MoverId).ToList();
            if (arms.Count == 0 || !arms.Any(inIt.Contains))
                continue;
            if (arms.All(inIt.Contains))
                _battlesAllArms++;
            else
                _battlesSomeArms++;
        }
    }

    public string Report(string side)
    {
        int calledOff = _attacks.Values.Count(a => a.Why != null && a.Why.StartsWith("called off"));
        string Per(Func<TimedAttack, bool> f) => $"{_attacks.Values.Count(a => f(a))}";
        int days = _counter.Select(t => t.Date).Distinct().Count();
        return $"{side} P4: ambushes {_ambushes.Count} (at sea {_ambushes.Values.Count(a => a.ArrivalId == 0)}, arrived {_ambushes.Values.Count(a => a.ArrivalId != 0)}, "
               + $"turned to chases {_ambushes.Values.Count(a => a.TurnedAt != default)}); "
               + $"operations reinforced {_reinforced.Count}; doorstep peaks {_doorsteps.Count} (their arrivals sunk within 24 h {_doorstepSunk}); "
               + $"timed attacks {_attacks.Count} (peak {Per(a => a.Peak)}, everyday {Per(a => !a.Peak)}; arms {_armsMost.Values.Sum()}, left {_attacks.Values.Sum(a => a.Left.Count)}, "
               + $"raids flown {Per(a => a.RaidFlown != default)}; battles with every arm in {_battlesAllArms}, with some {_battlesSomeArms}; called off {calledOff}, "
               + $"quiet bought {_attacks.Values.Count(a => a.QuietRegion != null)}; "
               // ((P4) Why each attack ended, why its raid did not fly, and why a peak opened with no attack of its own.)
               + $"ended: {Counts(_attacks.Values.Select(a => a.Over == default ? "still on" : a.Why ?? "?"))}; "
               + $"raids not flown: {Counts(_attacks.Values.Where(a => a.RaidWhy != null).Select(a => a.RaidWhy))}; "
               + $"peaks without an attack of their own: {Counts(PeakSkipped)}); "
               + $"known groups {string.Join(", ", new[] { KnownMove.ShadowStep, KnownMove.LaneStep, KnownMove.AttackStep, KnownMove.FallBackStep }.Select(s => $"{s} {(_knownBy.TryGetValue(s, out int n) ? n : 0)}"))}; "
               + $"limping covered {_covered.Count}, rescued {_rescued.Count}; cripples {_cripples.Count}, followed {_followed.Count}; return strikes {_returns.Count}; "
               + $"counter raids {_counter.Count} on {days} days (most a day {(_counter.Count == 0 ? 0 : _counter.GroupBy(t => t.Date).Max(g => g.Count()))}); "
               + $"groups of his over their top after a plan {_overTop}";
    }
}

// ((Rework P5, package B, "The long run") The surprise submarine's counts and checks per game master side: his task-force days that could meet one
// (HiddenSubs.Refused), the days rolled, hit, met, lapsed by reason; the battles per fortnight; by waters (near and far straits apart), diesel or
// nuclear, one or two boats; boats sunk, his ships lost to them; meetings within 3 h of another battle of the same group of his. Faults: two met
// within 7 days on one side; one within 4 days of P4's submarine ahead; a start off 15-25 nm or more than 20 deg off his heading; a meeting out
// of submarine waters or in Back's quiet; a missile or ballistic boat; a diesel in a far strait while the side has a nuclear attack boat; a boat
// on the map with no contact holding it; its id in any intel, task or pair after its battle; any Cast.Placing call for it; any enemy unit but the
// boat in its battle.
internal sealed class P5Tally
{
    private readonly HashSet<HiddenSub> _records = new HashSet<HiddenSub>();
    private readonly HashSet<string> _eligible = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<DateTime> _met = new List<DateTime>();
    private readonly Dictionary<string, int> _waters = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _boats = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly Dictionary<int, DateTime> _lastBattle = new Dictionary<int, DateTime>();
    private readonly HashSet<int> _gone = new HashSet<int>();
    private int _sunk, _hisLost, _soonAfter;
    public readonly List<string> Faults = new List<string>();

    private static void Add(Dictionary<string, int> d, string key) => d[key] = d.TryGetValue(key, out int n) ? n + 1 : 1;

    private static string Counts(Dictionary<string, int> d) =>
        d.Count == 0 ? "none" : string.Join(", ", d.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} {x.Value}"));

    // Each step, after the sim's step: the records read; no boat on the map without its contact; nothing of a boat left after its battle.
    public void Step(CampaignSim sim, string side)
    {
        CampaignState state = sim.State;
        foreach (HiddenSub h in sim.AI.Memory(side).Rhythm.HiddenSubs)
            _records.Add(h);
        foreach (TaskForce t in state.TaskForces)
            if (t.HiddenSub && t.SideId == side && !(state.PendingEngagement is Engagement e && e.Contacts.Contains(t)))
                Faults.Add($"{state.Now:MM-dd HH:mm} {side}: surprise boat {t.Id} on the map with no contact holding it");
        foreach (int id in _gone.ToList())
        {
            _gone.Remove(id);
            if (state.TaskForces.Any(t => t.Id == id) || state.Intel.Values.Any(i => i.Contacts.ContainsKey(id) || i.Datums.ContainsKey(id) || i.Spotted.ContainsKey(id))
                || state.AiSides.Values.Any(ai => ai != null && ai.Tasks.Any(x => x.MoverId == id))
                || state.Fought.Any(f => f.A == id || f.B == id) || state.Disengaged.Any(d => d.A == id || d.B == id) || state.BrokeAway.Any(b => b.MoverId == id))
                Faults.Add($"{state.Now:MM-dd HH:mm} {side}: surprise boat {id} left something after its battle");
        }
    }

    // At each plan of the side: his task-force days that could meet one.
    public void Plan(CampaignSim sim, string side)
    {
        SideAiState ai = sim.AI.Memory(side);
        foreach (TaskForce t in sim.State.TaskForces)
        {
            if (!sim.State.IsPlayerSide(t.SideId) || t.Ships.Count == 0 || !t.AtSea || t.Convoy != null)
                continue;
            string key = $"{t.Ships[0].Id}:{sim.State.Now:yyyyMMdd}";
            string why = sim.HiddenSubs.Refused(t, ai, out _);
            if (why == null)
                _eligible.Add(key);
            else
                (_why.TryGetValue(why, out HashSet<string> days) ? days : _why[why] = new HashSet<string>(StringComparer.Ordinal)).Add(key);
        }
    }

    // (His task-force days at sea, not convoys, by a reason they could not meet one at a plan.)
    private readonly Dictionary<string, HashSet<string>> _why = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

    public void Placed(CampaignSim sim, Arrival arrival)
    {
        if (arrival.GroupId != 0 && sim.State.TaskForces.Any(t => t.Id == arrival.GroupId && t.HiddenSub))
            Faults.Add($"{sim.State.Now:MM-dd HH:mm}: Cast.Placing called for surprise boat {arrival.GroupId}");
    }

    // A contact pending (its plan, null when nothing of his could be deployed): a surprise boat's meeting checked and counted.
    public void Contact(CampaignSim sim, string side, Engagement contact, BattlePlan plan)
    {
        CampaignState state = sim.State;
        if (!Battles.HiddenSub(contact) || !(contact.Contacts.OfType<TaskForce>().FirstOrDefault(t => t.HiddenSub && t.SideId == side) is TaskForce boat))
            return;
        SideAiState ai = sim.AI.Memory(side);
        string at = $"{state.Now:MM-dd HH:mm} {side}";
        TaskForce his = contact.Contacts[0] as TaskForce;
        if (_met.Count > 0 && (state.Now - _met[_met.Count - 1]).TotalDays < HiddenSubs.FleetGapDays)
            Faults.Add($"{at}: met {(state.Now - _met[_met.Count - 1]).TotalDays:0.0} days after the last");
        _met.Add(state.Now);
        if (his == null)
        {
            Faults.Add($"{at}: the contact's first mover is not his task force");
            return;
        }
        if (_lastBattle.TryGetValue(his.Id, out DateTime last) && (state.Now - last).TotalHours <= 3)
            _soonAfter++;
        double nm = GeoPoint.DistanceNm(his.Position, boat.Position);
        double off = his.Route.Count == 0 ? 0 : Math.Abs(((GeoPoint.BearingDeg(his.Position, boat.Position) - GeoPoint.BearingDeg(his.Position, his.Route[0].Point)) % 360 + 540) % 360 - 180);
        if (nm < HiddenSubs.MinStartNm - 0.1 || nm > HiddenSubs.MaxStartNm + 0.1 || off > HiddenSubs.MostOffsetDeg + 0.1)
            Faults.Add($"{at}: started {nm:0.0} nm, {off:0} deg off {his.Name}'s heading");
        HiddenSubs.Waters? waters = sim.HiddenSubs.WatersAt(side, his.SideId, his.Position);
        if (waters == null)
            Faults.Add($"{at}: met {his.Name} out of submarine waters");
        bool far = waters?.Kind == HiddenSubs.StraitWaters && waters.Value.StraitNm > HiddenSubs.FarStraitNm;
        Add(_waters, waters == null ? "none" : waters.Value.Kind == HiddenSubs.StraitWaters ? (far ? "far strait" : "near strait") : waters.Value.Kind);
        if (Rhythm.Quiet(state, ai, Rhythm.RegionKey(state, his.Position)))
            Faults.Add($"{at}: met {his.Name} in Back's quiet");
        if (Rhythm.SubmarineAhead(state, ai, his))
            Faults.Add($"{at}: met {his.Name} within 4 days of P4's submarine ahead");
        List<string> units = boat.Ships.Select(h => h.UnitIni).ToList();
        if (units.Any(u => u.Contains("_ssg") || u.Contains("_ssbn")))
            Faults.Add($"{at}: a missile or ballistic boat ({string.Join("+", units)})");
        bool nuclear = units.All(u => sim.Catalog.Ship(u)?.Nuclear == true);
        Add(_boats, $"{(nuclear ? "nuclear" : "diesel")} x{units.Count}");
        bool sideHasNuclear = GroupTemplates.Of(state, side).Where(t => t.kind == "submarine" && !Rhythm.MissileSubmarine(t)).SelectMany(t => t.slots).SelectMany(s => s.classes.Keys)
            .Any(u => (u.Contains("_ss_") || u.Contains("_ssn_")) && sim.Catalog.Ship(u)?.Nuclear == true);
        if (far && !nuclear && sideHasNuclear)
            Faults.Add($"{at}: a diesel in a far strait ({string.Join("+", units)})");
        if (plan != null && plan.Units.FirstOrDefault(u => u.SideId == side && u.TaskForce?.HiddenSub != true) is BattleUnit other)
            Faults.Add($"{at}: {other.TaskForce?.Name ?? other.UnitIni} in the surprise boat's battle");
    }

    // A battle applied: a surprise boat's losses counted, the boat kept to be checked gone; his groups' last battle.
    public void Fought(CampaignSim sim, string side, Engagement contact, BattlePlan plan, AutoResolve.Outcome outcome)
    {
        foreach (Mover m in contact.Contacts)
            if (sim.State.IsPlayerSide(m.SideId))
                _lastBattle[m.Id] = sim.State.Now;
        if (!(contact.Contacts.OfType<TaskForce>().FirstOrDefault(t => t.HiddenSub && t.SideId == side) is TaskForce boat))
            return;
        _sunk += plan.Units.Count(u => u.TaskForce == boat && outcome.Destroyed.Contains(u.Tag));
        _hisLost += plan.Units.Count(u => sim.State.IsPlayerSide(u.SideId) && u.TaskForce != null && outcome.Destroyed.Contains(u.Tag));
        _gone.Add(boat.Id);
    }

    public int Met => _met.Count;

    public string Report(string side, double days)
    {
        var lapsed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (HiddenSub h in _records.Where(h => h.Hit && h.MetAt == default))
            Add(lapsed, h.Why == "lapsed" ? $"lapsed ({h.Held ?? "never due at a plan"})" : h.Why ?? (h.DecidedAt != default ? "decided, not met yet" : "still due"));
        int rolled = _records.Count, hit = _records.Count(h => h.Hit);
        return $"{side} P5: task-force days in submarine waters {_eligible.Count}, rolled {rolled}, hit {hit}, met {_met.Count} "
               + $"({(_eligible.Count == 0 ? 0 : (double)_met.Count / _eligible.Count):0.000} a task-force day), {_met.Count * 14 / days:0.0} a fortnight; "
               + $"his task-force days at sea held at some plan by: {Counts(_why.ToDictionary(w => w.Key, w => w.Value.Count))}; "
               + $"not met: {Counts(lapsed)}; waters: {Counts(_waters)}; boats: {Counts(_boats)}; boats sunk {_sunk}, his ships lost {_hisLost}; "
               + $"within 3 h of another battle of his group {_soonAfter}";
    }
}

// ((Rework P, G) Groups by nation and geography: the groups placed by navy (each group's flag, the one it was drawn as), how many
// were mixed of those that could be (a surface group of two ships or more), and the FAULTS: a group of a navy other than the US or Soviet one
// placed farther than HomeWaters.RangeNm from a harbour of its navy, and a last-resort draw (no template at home there: Arrival.AnyWaters).
// (And a FAULT now, the readout before: any group of such a navy (placed or from the start) more than ReadoutNm from
// every harbour of its navy at the end (the commander holds them to their home waters: CommanderHomeWaters).
internal sealed class P23Tally
{
    public const double ReadoutNm = 1200;
    public readonly List<string> Faults = new List<string>();
    private readonly SortedDictionary<string, int> _byNation = new SortedDictionary<string, int>(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> _seconds = new SortedDictionary<string, int>(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _arrivals = new Dictionary<int, string>();
    private int _could, _mixed, _lastResort;

    public void Placed(CampaignSim sim, Arrival arrival, Cast.Spot place)
    {
        CampaignState state = sim.State;
        // (A lone landing ship has no navy drawn: its class's own flag, LandingClassesAt; labelled so, not a fault.)
        string nation = arrival.Nation ?? (arrival.Purpose == ArrivalPurpose.LandingShips ? "(lone landing ship)" : "(none)");
        _byNation[nation] = _byNation.TryGetValue(nation, out int n) ? n + 1 : 1;
        _arrivals[arrival.Id] = nation;
        bool boat = arrival.Classes.Count > 0 && arrival.Classes.All(u => sim.Catalog.IsSubmarine(u));
        if (arrival.Purpose != ArrivalPurpose.LandingShips && !boat && arrival.Classes.Count >= 2
            && GroupTemplates.ById(state, arrival.TemplateId)?.kind != "submarine")
        {
            _could++;
            if (arrival.Navies.Distinct().Count() > 1)
            {
                _mixed++;
                foreach (string second in arrival.Navies.Where(v => v != arrival.Nation).Distinct())
                {
                    string pair = $"{arrival.Nation}+{second}";
                    _seconds[pair] = _seconds.TryGetValue(pair, out int p) ? p + 1 : 1;
                }
            }
        }
        string at = $"{state.Now:MM-dd HH:mm} arrival {arrival.Id} ({arrival.Purpose}, {arrival.TemplateId}, {nation})";
        if (arrival.AnyWaters)
        {
            _lastResort++;
            Faults.Add($"{at}: a last-resort draw (no template of a navy at home there)");
        }
        GeoPoint? where = place.At ?? (state.Base(place.PortId) is BaseDefinition port ? state.Position(port) : (GeoPoint?)null);
        if (arrival.Nation != null && !HomeWaters.Superpower(arrival.Nation) && where is GeoPoint w)
        {
            double nm = sim.AI.Cast.Home.NearestNm(arrival.SideId, arrival.Nation, w);
            if (nm > HomeWaters.RangeNm)
                Faults.Add($"{at}: placed {(nm == double.MaxValue ? "with no harbour of its navy" : $"{nm:0} nm from its navy's nearest harbour")}");
        }
    }

    public string Report(CampaignSim sim, string side, double days)
    {
        CampaignState state = sim.State;
        // ((Groups appear and work within 1,000 nm, now a FAULT) Every group of the side (placed or from the starting order of
        // battle, not a convoy) of a navy held to its home waters (its flag, Flags.OfTaskForce), at the end farther than ReadoutNm from every
        // harbour of it.)
        var far = new List<string>();
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side && t.Ships.Count > 0 && t.Convoy == null))
        {
            string navy = Flags.OfTaskForce(state, sim.Catalog, t, t.Nation);
            if (navy == null || HomeWaters.Superpower(navy))
                continue;
            double nm = sim.AI.Cast.Home.NearestNm(side, navy, t.Position);
            if (nm > ReadoutNm)
                far.Add($"{t.Name} ({navy}{(t.Ships.Any(h => h.CastAdded) ? ", placed" : ", start")}) {(nm == double.MaxValue ? "no harbour" : $"{nm:0} nm")}{(t.AtSea ? " at sea" : " in port")}"
                        + $", {sim.AI.Memory(side).TaskOf(t.Id)?.Describe(state) ?? "no task"}");
        }
        foreach (string f in far)
            Faults.Add($"end: {f} beyond {ReadoutNm:0} nm of its navy's harbours");
        // ((Mixed groups dissolve in port) The cast's groups still mixed at the end (two navies among their ships).)
        int stillMixed = state.TaskForces.Count(t => t.SideId == side && t.Ships.Count > 1 && t.Ships.Any(h => h.CastAdded)
                                                     && t.Ships.Select(h => h.Nation).Where(n => !string.IsNullOrEmpty(n)).Distinct().Count() > 1);
        return $"{side} by navy (placed in {days} days): {string.Join(", ", _byNation.Select(b => $"{b.Key} {b.Value}"))}; mixed {_mixed} of {_could} that could be "
               + $"({(_could == 0 ? 0 : (double)_mixed / _could):0.00}): {(_seconds.Count == 0 ? "none" : string.Join(", ", _seconds.Select(s => $"{s.Key} {s.Value}")))}; "
               + $"still mixed at the end {stillMixed}; mix rolls passed {sim.AI.Cast.MixTally.Rolled} (no escort to swap {sim.AI.Cast.MixTally.NoEscort}, "
               + $"no second navy at home {sim.AI.Cast.MixTally.NoSecondNavy}, swap refused for cap/floor/gap {sim.AI.Cast.MixTally.Dropped}); last-resort draws {_lastResort}; held to home waters at its plans (tasks dropped or groups sent home) {sim.AI.Commander.HeldToHome}; FAULT, a held navy's groups over {ReadoutNm:0} nm from its harbours at the end: {far.Count}"
               + (far.Count > 0 ? $" ({string.Join("; ", far.Take(12))})" : "");
    }
}

// ((Rework P6, package F, the long run) The enemy's war per game master side, read from its saved records
// (SideAiState.Landings, Distractions; the rhythm's peaks, ambushes, attacks and surprise submarines) at every step and at every contact: the
// counts (big landings by list, retry, own pick and opening's retry, at a port or a beach; forces made, sailed, caught in port in their
// 4 hours, beaten at sea, fought ashore, taken; distractions by kind and how each ended; baits met; surprises per task force of his a day; the
// fast-forward's stops; land units on the field in each battle ashore) and its FAULTS: two big landings open; two distractions open; a force
// made within Cast.ArriveClearNm of a mover of his or in his sight; a force without its 5 escorts, or split; a big landing on his spared
// homeland; a retry within 7 days of its failure, or a third try at a place; a counter-landing sailing within 3 days of his capture; a
// distraction landing at a depot, a yard, a naval base or a port with his ships; a feint that lands; a landing without its key fighting
// ashore; a hold clock on a keyed landing; a keyed force regrouping (its order for another place); a fixed peak moved; a big landing's
// approach outside its anchored peak; a lane offensive shown while a peak has been under way longer than a plan's interval; a holding
// beachhead with an aim; two surprises on one task force of his in a day; a decision outside a plan; a first battle for his port that no
// stop would catch.
internal sealed class P6Tally
{
    private readonly string _side;
    private readonly Dictionary<string, EnemyLanding> _records = new Dictionary<string, EnemyLanding>(StringComparer.Ordinal);
    private readonly HashSet<string> _made = new HashSet<string>(StringComparer.Ordinal), _sailed = new HashSet<string>(StringComparer.Ordinal),
                                     _ashore = new HashSet<string>(StringComparer.Ordinal), _approached = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _hulls = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime Due, string Region)> _fixed = new Dictionary<string, (DateTime, string)>(StringComparer.Ordinal);
    // (Surprises: each event's day and his hulls then, by kind; the ids seen.)
    private readonly List<(DateTime Day, string Kind, int TaskForceId, HashSet<int> Hulls, bool Bait)> _surprises = new List<(DateTime, string, int, HashSet<int>, bool)>();
    private readonly HashSet<int> _ambushes = new HashSet<int>(), _attacks = new HashSet<int>();
    private readonly HashSet<string> _subs = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<int> _landUnits = new List<int>();
    private int _stops, _offensivePeakSteps;
    public readonly List<string> Faults = new List<string>();
    // ((Package F) Why a distraction's place was not had, "kind place: why" (EnemyLandings.DistractionRefused); the groups of an
    // offensive or a demonstration over, which never take an ordinary attacking task afterwards (faulted once each).)
    public readonly Dictionary<string, int> Refused = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly HashSet<int> _afterEnd = new HashSet<int>();
    private readonly List<double> _spacing = new List<double>();

    public P6Tally(string side) => _side = side;

    private static void Add(Dictionary<string, int> d, string key) => d[key] = d.TryGetValue(key, out int n) ? n + 1 : 1;

    private static string Counts(IEnumerable<string> keys)
    {
        string s = string.Join(", ", keys.GroupBy(k => k).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
        return s.Length == 0 ? "none" : s;
    }

    private string At(CampaignState state) => $"{state.Now:MM-dd HH:mm} {_side}";

    private static int Lift(CampaignState state, string unit) => state.Definition.ground?.lift != null && state.Definition.ground.lift.TryGetValue(unit, out int n) ? n : 0;

    // The cast placing an arrival: a landing force (ArrivalPurpose.Landing, made by EnemyLandings.MakeForce past Cast.Place's own test, which
    // MakeForce ran just before) checked apart from the cast: the port his, no mover of his within ArriveClearNm, no ship or flight of his
    // within look range, the port not looked at in the last LookedHours, 5 escorts at least. True: handled here.
    public bool Placed(CampaignSim sim, Arrival arrival, Cast.Spot place)
    {
        if (arrival.Purpose != ArrivalPurpose.Landing || arrival.SideId != _side)
            return false;
        CampaignState state = sim.State;
        string at = $"{At(state)} landing force arrival {arrival.Id}";
        BaseDefinition port = state.Base(place.PortId);
        if (port == null || state.OwnerOf(port.id) != _side)
        {
            Faults.Add($"{at}: made outside a port of its side ({place.PortId ?? place.At?.ToString()})");
            return true;
        }
        GeoPoint where = state.Position(port);
        string player = state.PlayerSideId;
        foreach (Mover m in state.TaskForces.Where(t => t.SideId == player && t.AtSea).Cast<Mover>().Concat(state.Flights.Where(f => f.SideId == player)))
        {
            double nm = GeoPoint.DistanceNm(m.Position, where);
            if (nm < Cast.ArriveClearNm)
                Faults.Add($"{at}: made in {port.name} {nm:0} nm from {m.Name}");
        }
        if (state.IntelOf(player).Bases.TryGetValue((state.Definition.ColocatedPort(port) ?? port).id, out BaseSighting seen)
            && new[] { seen.ForcesAt, seen.ShipsAt }.Any(t => t is DateTime looked && (state.Now - looked).TotalHours < Cast.LookedHours))
            Faults.Add($"{at}: made in {port.name}, looked at by him in the last {Cast.LookedHours:0} h");
        int escorts = arrival.Classes.Count(u => Lift(state, u) == 0);
        if (escorts < Commander.Wanted(0))
            Faults.Add($"{at}: made with {escorts} escorts");
        return true;
    }

    // Each step, after the sim's step: the records read; `planRan`: a plan round of the side ran in this step.
    public void Step(CampaignSim sim, bool planRan)
    {
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(_side);
        if (!ai.TakenOver)
            return;
        string at = At(state);
        string player = state.PlayerSideId;
        string defender = EnemyLandingPlaces.Defender(state.Definition, _side);
        foreach (EnemyLanding l in ai.Landings.Concat(ai.Distractions))
        {
            if (l.Key == null || _records.ContainsKey(l.Key))
                continue;
            _records[l.Key] = l;
            // (Decided at its side's plan only.)
            if (!planRan || l.DecidedAt != ai.CastThrough)
                Faults.Add($"{at}: {l.Key} decided outside a plan ({l.DecidedAt:MM-dd HH:mm}, the plan's {ai.CastThrough:MM-dd HH:mm})");
            bool big = l.Kind == EnemyLanding.Big || l.Kind == EnemyLanding.Retry;
            if (big)
            {
                BaseDefinition target = state.Base(l.TargetId);
                if (target != null && EnemyLandingPlaces.Homeland(state.Definition, defender, target)
                    || l.CellId != null && l.BeachPoint is GeoPoint beach && EnemyLandingPlaces.Homeland(state.Definition, defender, beach.Lat, beach.Lon))
                    Faults.Add($"{at}: big landing {l.Key} on his homeland ({l.TargetId ?? l.CellId})");
                // (A retry: not within 7 days of the place's last defeat; never a third try.)
                List<EnemyLanding> beaten = _records.Values.Where(x => x != l && (x.Kind == EnemyLanding.Big || x.Kind == EnemyLanding.Retry) && x.Place() == l.Place()
                                                                       && x.Outcome == EnemyLanding.Beaten).ToList();
                if (l.Kind == EnemyLanding.Retry && beaten.Count > 0 && beaten.Max(x => x.SettledAt) > l.DecidedAt.AddDays(-EnemyLandings.RetryWaitDays))
                    Faults.Add($"{at}: retry {l.Key} on {l.Place()} {(l.DecidedAt - beaten.Max(x => x.SettledAt)).TotalDays:0.0} days after its defeat");
                if (beaten.Count >= 2 || l.Attempt > 2)
                    Faults.Add($"{at}: a third try at {l.Place()} ({l.Key})");
            }
        }
        // (At most one big landing and one distraction open.)
        if (ai.Landings.Count(EnemyLandings.OpenBig) > 1)
            Faults.Add($"{at}: {ai.Landings.Count(EnemyLandings.OpenBig)} big landings open ({string.Join(", ", ai.Landings.Where(EnemyLandings.OpenBig).Select(l => l.Key))})");
        if (ai.Distractions.Count(d => d.Outcome == null) > 1)
            Faults.Add($"{at}: {ai.Distractions.Count(d => d.Outcome == null)} distractions open");
        // (The fixed peaks: never moved.)
        foreach (Peak p in new[] { ai.Rhythm.Peak, ai.Rhythm.Anchored })
        {
            if (p == null || p.FixedAt == default || p.EnemyLandingKey == null)
                continue;
            if (!_fixed.TryGetValue(p.EnemyLandingKey, out var was))
                _fixed[p.EnemyLandingKey] = (p.Due, p.Region);
            else if (was.Due != p.Due || was.Region != p.Region)
            {
                Faults.Add($"{at}: the peak of {p.EnemyLandingKey} moved after it was fixed ({was.Due:MM-dd HH:mm} {was.Region} to {p.Due:MM-dd HH:mm} {p.Region})");
                _fixed[p.EnemyLandingKey] = (p.Due, p.Region);
            }
        }
        // (Each keyed force: made, sailed, near its goal, split, its order.)
        Dictionary<int, int> hullTo = null;
        foreach (EnemyLanding l in _records.Values.Where(l => l.GroupId != 0 && l.Outcome == null))
        {
            TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == l.GroupId);
            if (group == null)
                continue;
            if (_made.Add(l.Key))
                _hulls[l.Key] = new HashSet<int>(group.Ships.Select(h => h.Id));
            else
            {
                hullTo ??= state.TaskForces.SelectMany(t => t.Ships.Select(h => (h.Id, t.Id))).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().Item2);
                if (_hulls[l.Key].Any(h => hullTo.TryGetValue(h, out int tf) && tf != group.Id))
                    Faults.Add($"{at}: {l.Key}'s force split");
            }
            if (group.AtSea && state.Now >= l.SailAt && _sailed.Add(l.Key))
            {
                // (A counter-landing never sails within 3 days of his capture of its target.)
                if (state.Base(l.TargetId) is BaseDefinition target && state.IsPlayerSide(state.OwnerOf(target.id)) && state.CapturedAt.TryGetValue(target.id, out DateTime taken)
                    && (state.Now - taken).TotalDays < EnemyLandings.CounterLandingDays)
                    Faults.Add($"{at}: {l.Key} sailed for {target.name} {(state.Now - taken).TotalDays:0.0} days after his capture of it");
            }
            if (EnemyLandings.TaskOf(state, group) is InvasionTask task)
            {
                if (l.CellId == null && task.BaseId != l.TargetId || l.CellId != null && task.CellId != null && task.CellId != l.CellId)
                    Faults.Add($"{at}: {l.Key}'s force given another place ({task.BaseId ?? task.CellId}, not {l.Place()})");
                if (group.Mission is GroupMission m && m.Kind == MissionKind.Invade && m.HoldSince != null)
                    Faults.Add($"{at}: a hold clock on {l.Key}");
            }
            // (A big landing's approach inside its anchored peak.)
            if ((l.Kind == EnemyLanding.Big || l.Kind == EnemyLanding.Retry) && group.AtSea && EnemyLandings.Goal(state, l) is GeoPoint goal
                && GeoPoint.DistanceNm(group.Position, goal) <= Invasions.ApproachNm && _approached.Add(l.Key))
            {
                // ((Package D) Its distraction shown 1-2 days before this approach (12 h either way for the map's own pace).)
                if (ai.Distractions.FirstOrDefault(x => x.ForKey == l.Key && x.ShowAt != default && (x.GroupId != 0 || x.ArrivalIds.Count > 0)) is EnemyLanding shown)
                {
                    double before = (state.Now - shown.ShowAt).TotalHours;
                    _spacing.Add(before);
                    if (before < EnemyLandings.DistractionLeastHours - 12 || before > EnemyLandings.DistractionMostHours + 12)
                        Faults.Add($"{at}: {shown.Key} shown {before:0} h before {l.Key}'s approach");
                }
                if (!_fixed.TryGetValue(l.Key, out var peak))
                    Faults.Add($"{at}: {l.Key}'s approach with no anchored peak");
                else if (state.Now < peak.Due || state.Now >= peak.Due.AddHours(Rhythm.PeakHours))
                    Faults.Add($"{at}: {l.Key}'s approach outside its anchored peak (due {peak.Due:MM-dd HH:mm})");
            }
        }
        // (A lane offensive never on a peak's days: one shown while a peak has run past a plan's interval.)
        if (Rhythm.PeakUnderWay(state, ai) is Peak under && (state.Now - under.Due).TotalHours > CampaignAI.PlanEveryHours + 1e-6
            && ai.Distractions.FirstOrDefault(d => d.Kind == EnemyLanding.Offensive && d.Outcome == null && d.ShowAt != default && state.Now >= d.ShowAt && d.ArrivalIds.Count > 0) is EnemyLanding off)
        {
            _offensivePeakSteps++;
            Faults.Add($"{at}: lane offensive {off.Key} on a peak's day (the peak due {under.Due:MM-dd HH:mm})");
        }
        // ((Package E: on top of the usual strength after its end too) An offensive's or a demonstration's groups, once it is over,
        // never take an ordinary attacking task (a chase, a lane box of the ordinary kind).)
        foreach (EnemyLanding d in ai.Distractions.Where(d => d.Outcome != null && (d.Kind == EnemyLanding.Offensive || d.Kind == EnemyLanding.Demonstration)))
            foreach (int g in ai.Arrivals.Where(a => d.ArrivalIds.Contains(a.Id) && a.GroupId != 0).Select(a => a.GroupId).Concat(d.GroupIds).Append(d.GroupId).Where(g => g != 0).Distinct())
                if (ai.TaskOf(g) is AiTask t && (t is InterceptTask { Homeward: false } || t is LaneTask { Distraction: false }) && _afterEnd.Add(g))
                    Faults.Add($"{at}: {d.Key}'s group {g} given an ordinary task after its end ({t.Describe(state)})");
        // (A holding beachhead never aimed.)
        foreach (Beachhead head in state.Fronts.Beachheads.Where(b => b.SideId == _side && b.HoldOnly && b.Aim != null))
            Faults.Add($"{at}: holding beachhead {head.Name} aimed at {head.Aim}");
        // (The surprises: P4's ambushes and attacks, P5's surprise submarine met, after the takeover.)
        RhythmState r = ai.Rhythm;
        bool Baited(int taskForceId) => r.Pace.Values.Select(x => x.Group(taskForceId)).FirstOrDefault(g => g != null)?.Baited == true;
        foreach (TimedAttack a in r.Attacks.Where(a => a.FormedAt >= ai.TakeoverAt && _attacks.Add(a.Id)))
            _surprises.Add((a.FormedAt.Date, "attack", a.TaskForceId, new HashSet<int>(a.HullIds.Append(a.LeadHullId)), Baited(a.TaskForceId)));
        foreach (Ambush a in r.Ambushes.Where(a => a.SetAt >= ai.TakeoverAt && _ambushes.Add(a.Id)))
            // (A timed attack's own submarine arm is the attack's surprise, not a second one: SlotFree.)
            if (!r.Attacks.Any(x => x.SubArm != 0 && x.SubArm == a.GroupId || x.SubArrivalId != 0 && x.SubArrivalId == a.ArrivalId))
                _surprises.Add((a.SetAt.Date, "ambush", a.TaskForceId, new HashSet<int>(a.HullIds.Append(a.LeadHullId)), Baited(a.TaskForceId)));
        foreach (HiddenSub h in r.HiddenSubs.Where(h => h.MetAt != default && h.MetAt >= ai.TakeoverAt && _subs.Add(h.KeyOf())))
            _surprises.Add((h.MetAt.Date, "surprise submarine", h.TaskForceId, new HashSet<int>(h.HullIds.Append(h.LeadHullId)), Baited(h.TaskForceId)));
    }

    // A contact pending, with its plan (null when nothing of his could be deployed): a landing's.
    public void Contact(CampaignSim sim, Engagement contact, BattlePlan plan)
    {
        CampaignState state = sim.State;
        Landing landing = contact.Landing;
        if (landing == null || landing.AttackerSideId != _side)
            return;
        string at = At(state);
        TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId);
        InvasionTask task = EnemyLandings.TaskOf(state, group);
        EnemyLanding l = task != null ? EnemyLandings.RecordOf(sim.AI.Memory(_side), task.EnemyLandingKey) : null;
        if (landing.Ashore && task == null)
            Faults.Add($"{at}: {group?.Name ?? landing.TaskForceId.ToString()} fights ashore at {landing.BaseId ?? landing.BeachCellId} without a key");
        if (l == null)
            return;
        if (l.Kind == EnemyLanding.Feint || task.Feint)
            Faults.Add($"{at}: feint {l.Key} lands ({(landing.Ashore ? "ashore" : landing.Approach ? "its approach" : "at the beach")})");
        if (l.Kind == EnemyLanding.SmallLanding && state.Base(landing.BaseId) is BaseDefinition b
            && (!EnemyLandingPlaces.MinorPlace(state.Definition, b) || EnemyLandings.HisShipsIn(state, b)))
            Faults.Add($"{at}: distraction landing {l.Key} at {b.name} ({(b.depot ? "a depot" : state.Definition.IsYard(b.id) ? "a yard" : b.kind == BaseKind.NavalBase ? "a naval base" : "his ships in port")})");
        // (The first battle for his port stops the fast-forward.)
        if (state.Base(landing.BaseId) is BaseDefinition his && state.IsPlayerSide(state.OwnerOf(his.id)))
        {
            if (l.FirstContactId == 0)
                Faults.Add($"{at}: {l.Key}'s battle at {his.name} not marked for the fast-forward");
            else if (EnemyLandings.FirstBattle(state, contact))
                _stops++;
        }
        if (landing.Ashore)
        {
            _ashore.Add(l.Key);
            if (plan != null)
                _landUnits.Add(plan.Units.Count(u => u.Kind == BattleUnitKind.Land));
        }
    }

    public string Report()
    {
        List<EnemyLanding> all = _records.Values.ToList();
        List<EnemyLanding> big = all.Where(l => l.Kind == EnemyLanding.Big || l.Kind == EnemyLanding.Retry).ToList();
        List<EnemyLanding> distractions = all.Where(EnemyLandings.IsDistraction).ToList();
        string By(EnemyLanding l) => l.ListIndex == EnemyLanding.OpeningRetry ? "opening's retry" : l.Kind == EnemyLanding.Retry ? "retry" : l.ListIndex == EnemyLanding.OwnPick ? "own pick" : "list";
        string Ended(EnemyLanding l) => l.Outcome == null ? (l.GroupId != 0 ? "open, made" : "open, not made") : $"{l.Outcome} ({l.Why ?? "?"})";
        // (Surprises per task force of his a day: each of his hulls' events that day, the most.)
        var perHullDay = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in _surprises)
            foreach (int h in s.Hulls.Where(h => h != 0))
                Add(perHullDay, $"{h}:{s.Day:yyyyMMdd}");
        int most = perHullDay.Count == 0 ? 0 : perHullDay.Values.Max();
        return $"{_side} P6: big landings decided {big.Count} ({Counts(big.Select(By))}; at a port {big.Count(l => l.CellId == null)}, a beach {big.Count(l => l.CellId != null)}), "
               + $"forces made {big.Count(l => _made.Contains(l.Key))}, sailed {big.Count(l => _sailed.Contains(l.Key))}, "
               + $"caught in port in their 4 hours {big.Count(l => l.Outcome == EnemyLanding.Beaten && _made.Contains(l.Key) && !_sailed.Contains(l.Key))}, "
               + $"beaten at sea {big.Count(l => l.Outcome == EnemyLanding.Beaten && _sailed.Contains(l.Key) && !_ashore.Contains(l.Key))}, fought ashore {big.Count(l => _ashore.Contains(l.Key))}, "
               + $"ports taken {big.Count(l => l.Outcome == EnemyLanding.Taken && l.CellId == null)}, beaches taken {big.Count(l => l.Outcome == EnemyLanding.Taken && l.CellId != null)}; "
               + $"how they ended: {Counts(big.Select(Ended))}; battalions {Counts(big.Select(l => $"{l.Battalions} bn {l.Escorts} esc"))}; warned {big.Count(l => l.Warned)} of {big.Count}; "
               + $"distractions {distractions.Count}: {Counts(distractions.Select(d => $"{d.Kind} {Ended(d)}"))}; "
               + $"offensive strikes at {Counts(distractions.Where(d => d.Kind == EnemyLanding.Offensive && d.DepotId != null).Select(d => d.DepotId))}; "
               + $"surprises {_surprises.Count} ({Counts(_surprises.Select(s => s.Kind))}), baits met {_surprises.Count(s => s.Bait)}, most on one task force of his a day {most}; "
               + $"fast-forward stops {_stops}; land units in battles ashore {(_landUnits.Count == 0 ? "none" : $"{_landUnits.Count} battles, most {_landUnits.Max()}")}; "
               + $"big landings' timeline: {string.Join(" | ", big.OrderBy(l => l.DecidedAt).Select(l => $"{l.Key} {l.TargetId ?? l.CellId} decided {l.DecidedAt:MM-dd HH:mm} sails {l.SailAt:MM-dd HH:mm} ({l.SailHours:0} h from {l.PortId ?? l.PortsTried.FirstOrDefault()}) peak {l.PeakDue:MM-dd HH:mm} {(l.Outcome == null ? "open" : $"{l.Outcome} {l.SettledAt:MM-dd HH:mm}")}"))}; "
               + $"distractions' timeline: {string.Join(" | ", distractions.OrderBy(l => l.DecidedAt).Select(l => $"{l.Kind} {l.TargetId ?? l.CellId ?? l.LaneName} for {l.ForKey ?? "the week"} decided {l.DecidedAt:MM-dd HH:mm} shown {l.ShowAt:MM-dd HH:mm}"))}; "
               + $"distractions before their landing's approach (h):{(_spacing.Count == 0 ? "none met" : string.Join(", ", _spacing.Select(h => h.ToString("0"))))}; "
               + $"places not had:{(Refused.Count == 0 ? "none" : string.Join(", ", Refused.OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key} x{r.Value}")))}";
    }

    public int MostSurprisesADay()
    {
        var perHullDay = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in _surprises)
            foreach (int h in s.Hulls.Where(h => h != 0))
                Add(perHullDay, $"{h}:{s.Day:yyyyMMdd}");
        return perHullDay.Count == 0 ? 0 : perHullDay.Values.Max();
    }

    public List<string> AllFaults()
    {
        var all = new List<string>(Faults);
        if (MostSurprisesADay() > 1)
            all.Add($"{_side}: {MostSurprisesADay()} surprises on one task force of his in a day: "
                    + string.Join("; ", _surprises.GroupBy(s => s.Day).SelectMany(d => d.SelectMany(s => s.Hulls.Where(h => h != 0).Select(h => (h, s))).GroupBy(x => x.h)
                        .Where(g => g.Count() > 1).Select(g => $"{d.Key:MM-dd} hull {g.Key}: {string.Join("+", g.Select(x => $"{x.s.Kind} tf {x.s.TaskForceId}"))}")).Take(5)));
        return all;
    }
}

// ((Rework P7, package H) The warnings in P6's fortnight run, per game master side, read from the player's
// reports, the feed, the Admiralty's offers and the side's records after every step: warnings made by kind and grade, right / vague / wrong;
// the keyed landings warned and unwarned and when their first report came (hours from their sailing); peaks warned with their lead; the stops
// the warnings make, a day. FAULTS: a hidden landing (unwarned and more than 12 h out, or not yet reported) leaking through an intentions
// report or an Admiralty offer for its target with no contact of his on it; a "landing warning" on an unwarned landing; a "landing imminent"
// wrong or naming another port; a peak warning with no warned peak; a warned peak whose sea area moved after its warning; a warning naming a
// group (IntelReport.MoverId: it would pin it against quiet removal past the existing rules). Stops above StopsADay (4, proposed) are shown.
// ((P7 fixes) Also faults: a keyed landing at sea within 12 h of a place of his with no "landing imminent" (it ALWAYS comes); a
// peak warned less than 11 h ahead, its time moved earlier after the warning, or begun sooner; an Admiralty offer for a hidden landing's target
// is matched to the warning it carries (its text), not to a 2 h window. Shown: the hours a hidden landing holds intentions reports back.)
internal sealed class P7Tally
{
    public const int StopsADay = 4;
    private readonly string _side;
    private int _lastId;
    private readonly List<IntelReport> _warnings = new List<IntelReport>();
    private readonly Dictionary<string, EnemyLanding> _landings = new Dictionary<string, EnemyLanding>(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Stage, double FromSail)> _first = new Dictionary<string, (int, double)>(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Region, double Lead)> _peaks = new Dictionary<string, (string, double)>(StringComparer.Ordinal);
    private readonly HashSet<string> _moved = new HashSet<string>(StringComparer.Ordinal);
    private readonly SortedDictionary<DateTime, int> _stops = new SortedDictionary<DateTime, int>();
    private readonly HashSet<int> _orders = new HashSet<int>(), _operations = new HashSet<int>();
    private Dictionary<string, int> _hidden = new Dictionary<string, int>(StringComparer.Ordinal);
    public readonly List<string> Faults = new List<string>();

    public P7Tally(string side) => _side = side;

    private string At(CampaignState state) => $"{state.Now:MM-dd HH:mm} {_side}";

    // Each step, after the sim's step.
    public void Step(CampaignSim sim)
    {
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(_side);
        string player = state.PlayerSideId;
        SideReports book = state.IntelReports != null && state.IntelReports.Sides.TryGetValue(player, out SideReports b) ? b : null;
        List<IntelReport> fresh = book?.Reports.Where(r => r.Id > _lastId).OrderBy(r => r.Id).ToList() ?? new List<IntelReport>();
        if (fresh.Count > 0)
            _lastId = fresh[fresh.Count - 1].Id;
        List<AdmiraltyOrder> orders = state.AdmiraltyOrders.Where(o => o.SideId == player && _orders.Add(o.Id)).ToList();
        List<AdmiraltyOperation> operations = state.Operations.Where(o => o.SideId == player && _operations.Add(o.Id)).ToList();
        if (!ai.TakenOver)
            return;
        string at = At(state);
        // (The keyed landings hidden now: made, open, neither report weighed for him.)
        var hidden = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (AiTask task in ai.Tasks)
            if (task is InvasionTask { EnemyLandingKey: string key, Landed: false, Homeward: false } invasion && EnemyLandings.RecordOf(ai, key) != null
                && state.TaskForces.Any(t => t.Id == invasion.MoverId && t.Ships.Count > 0) && !sim.GradedReports.Reported(player, key))
                hidden[key] = invasion.MoverId;
        foreach (EnemyLanding l in ai.Landings.Concat(ai.Distractions.Where(d => d.Kind == EnemyLanding.SmallLanding || d.Kind == EnemyLanding.Feint)))
            if (l.Key != null && l.GroupId != 0 && !_landings.ContainsKey(l.Key))
                _landings[l.Key] = l;
        bool stillHidden = _hidden.Keys.Any(hidden.ContainsKey);
        // ((P7) How long intentions reports are held back by a hidden landing, counted in hours.)
        if (sim.GradedReports.HiddenLanding(player, _side))
            _heldHours.Add(new DateTime(state.Now.Year, state.Now.Month, state.Now.Day, state.Now.Hour, 0, 0));
        foreach (IntelReport r in fresh.Where(r => r.AboutSideId == _side))
        {
            if (r.Warning == WarningKind.None)
            {
                if (r.Kind == ReportKind.Intention && stillHidden)
                    Faults.Add($"{at}: an intentions report while a landing is hidden ({string.Join(", ", _hidden.Keys.Where(hidden.ContainsKey))}): {r.Text}");
                continue;
            }
            _warnings.Add(r);
            if (r.MoverId != 0)
                Faults.Add($"{at}: a warning naming group {r.MoverId} (it pins it): {r.Text}");
            if (state.Feed.Any(m => m.IntelReport == r.Id && m.IntelWarning && m.Level == MessageLevel.Alert))
                _stops[state.Now.Date] = _stops.TryGetValue(state.Now.Date, out int n) ? n + 1 : 1;
            if (r.Warning == WarningKind.Landing)
            {
                EnemyLanding l = EnemyLandings.RecordOf(ai, r.LandingKey);
                if (l == null)
                    continue;
                if (!_first.ContainsKey(l.Key))
                    _first[l.Key] = (r.LandingStage, (r.At - l.SailAt).TotalHours);
                if (r.LandingStage == 2 && !l.Warned)
                    Faults.Add($"{at}: a landing warning on unwarned {l.Key}: {r.Text}");
                if (r.LandingStage == 3 && (r.Wrong || l.CellId == null && l.TargetId != null && r.BaseId != l.TargetId))
                    Faults.Add($"{at}: landing imminent for {l.Key} names {r.BaseId ?? r.Place} (its target {l.TargetId ?? l.CellId}): {r.Text}");
            }
            else if (!(ai.Rhythm.Peak is Peak p) || !p.Warned)
                Faults.Add($"{at}: a peak warning with no warned peak: {r.Text}");
            else
            {
                string key = DynamicCampaignMod.Core.Intel.IntelReports.PeakKey(_side, p);
                _peaks[key] = (p.Region, (p.Due - r.At).TotalHours);
                _peakWarnedAt[key] = (r.At, p.Due);
                // ((P7 fix: about 12 hours ahead) At least 11 h: 12 less the report hour's wait.)
                if ((p.Due - r.At).TotalHours < Rhythm.WarnAheadHours - 1)
                    Faults.Add($"{at}: a peak warned only {(p.Due - r.At).TotalHours:0.0} h ahead: {r.Text}");
            }
        }
        if (ai.Rhythm.Peak is Peak peak && _peaks.TryGetValue(DynamicCampaignMod.Core.Intel.IntelReports.PeakKey(_side, peak), out var warned) && peak.Region != warned.Region
            && _moved.Add(DynamicCampaignMod.Core.Intel.IntelReports.PeakKey(_side, peak)))
            Faults.Add($"{at}: the warned peak moved from {warned.Region} to {peak.Region} after its warning");
        // (An offer for a hidden landing's target, with no contact of his on its force, that follows no landing warning: (the P7 fix)
        // matched by the report it carries (AdmiraltyOrder.IntelReport, the warning's own text: a wrong warning about another landing naming that
        // port excuses it), never by a time window.)
        if (hidden.Count > 0 && (orders.Count > 0 || operations.Count > 0))
        {
            SideIntel intel = state.IntelOf(player);
            bool Held(int id) => intel.Contacts.ContainsKey(id) || intel.Datums.ContainsKey(id) || intel.Spotted.ContainsKey(id);
            var warningTexts = new HashSet<string>(book?.Reports.Where(r => r.Warning == WarningKind.Landing && !hidden.ContainsKey(r.LandingKey ?? "")).Select(r => r.Text)
                                                   ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            bool Follows(AdmiraltyOrder o) => o.IntelReport != null && warningTexts.Contains(o.IntelReport);
            List<KeyValuePair<string, int>> unseen = hidden.Where(h => !Held(h.Value)).ToList();
            if (unseen.Count > 0)
            {
                foreach (AdmiraltyOrder o in orders.Where(o => o.Kind == OrderKind.DefendBase && !Follows(o)))
                    if (unseen.Any(h => EnemyLandings.RecordOf(ai, h.Key)?.TargetId == o.BaseId))
                        Faults.Add($"{at}: \"{o.Title}\" offered while the landing on {o.BaseId} is hidden ({o.IntelSource}: {o.IntelReport})");
                bool other = ai.Tasks.Any(t => t is InvasionTask { EnemyLandingKey: string k, Landed: false } && !hidden.ContainsKey(k));
                foreach (AdmiraltyOperation o in operations.Where(o => o.Template == OperationTemplate.CounterLanding))
                    if (!other && !state.AdmiraltyOrders.Any(x => o.Phases.Contains(x.Id) && Follows(x)))
                        Faults.Add($"{at}: \"{o.Name}\" offered while every open landing is hidden ({string.Join(", ", unseen.Select(h => h.Key))})");
            }
        }
        // ((P7 fix: the "landing imminent" report ALWAYS comes) A keyed landing on a place of his at sea within 12 h of it
        // (11.5 h, the report's own measure less a margin) and not reported imminent 1.5 h later (the report hour's wait): a fault. Fog on only.)
        if (state.Definition.fogOfWar && book != null)
            foreach (AiTask task in ai.Tasks)
            {
                if (!(task is InvasionTask { EnemyLandingKey: string key, Landed: false, Homeward: false } inv) || !(EnemyLandings.RecordOf(ai, key) is EnemyLanding l)
                    || !(state.TaskForces.FirstOrDefault(t => t.Id == inv.MoverId && t.Ships.Count > 0) is TaskForce group) || !group.AtSea || group.SpeedKnots <= 0
                    || !(inv.Goal(state) is GeoPoint goal) || inv.BaseId != null && state.OwnerOf(inv.BaseId) != player)
                    continue;
                double hours = Math.Max(GeoPoint.DistanceNm(group.Position, goal) / Math.Max(1, group.SpeedKnots * Movement.MapFactor(group)), (inv.NotBefore - state.Now).TotalHours);
                if (hours > 11.5)
                    continue;
                if (!_close.ContainsKey(key))
                    _close[key] = state.Now;
                if ((state.Now - _close[key]).TotalHours >= 1.5 && !book.LandingsWeighed.ContainsKey($"landing/{key}/imminent") && _noImminent.Add(key))
                    Faults.Add($"{at}: {key} at sea {hours:0.0} h from {inv.BaseId ?? l.CellId} since {_close[key]:MM-dd HH:mm} with no imminent report");
            }
        // ((P7 fix) A warned peak's lead: its warning at least 11 h (12 less the report hour's wait) before its due time, its time never
        // moved earlier after the warning, and it begins no sooner than that.)
        if (ai.Rhythm.Peak is Peak now && _peakWarnedAt.TryGetValue(DynamicCampaignMod.Core.Intel.IntelReports.PeakKey(_side, now), out var w0))
        {
            string key = DynamicCampaignMod.Core.Intel.IntelReports.PeakKey(_side, now);
            if (now.Due < w0.Due && _earlier.Add(key))
                Faults.Add($"{at}: the warned peak's time moved earlier, {w0.Due:MM-dd HH:mm} to {now.Due:MM-dd HH:mm}");
            if (now.Begun && (state.Now - w0.At).TotalHours < Rhythm.WarnAheadHours - 1 && _earlier.Add(key + "/begun"))
                Faults.Add($"{at}: the warned peak began {(state.Now - w0.At).TotalHours:0.0} h after its warning");
        }
        _hidden = hidden;
    }

    private readonly HashSet<DateTime> _heldHours = new HashSet<DateTime>();
    private readonly Dictionary<string, DateTime> _close = new Dictionary<string, DateTime>(StringComparer.Ordinal);
    private readonly HashSet<string> _noImminent = new HashSet<string>(StringComparer.Ordinal), _earlier = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime At, DateTime Due)> _peakWarnedAt = new Dictionary<string, (DateTime, DateTime)>(StringComparer.Ordinal);

    private static string Counts(IEnumerable<string> keys)
    {
        string s = string.Join(", ", keys.GroupBy(k => k).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
        return s.Length == 0 ? "none" : s;
    }

    private static string Hours(IEnumerable<double> hours) => hours.Any() ? string.Join(", ", hours.Select(h => h.ToString("+0;-0;0"))) : "none";

    public string Report()
    {
        List<IntelReport> peaks = _warnings.Where(r => r.Warning == WarningKind.Peak).ToList(), landings = _warnings.Where(r => r.Warning == WarningKind.Landing).ToList();
        List<EnemyLanding> warned = _landings.Values.Where(l => l.Warned).ToList(), unwarned = _landings.Values.Where(l => !l.Warned).ToList();
        string First(EnemyLanding l) => _first.TryGetValue(l.Key, out var f) ? $"{(f.Stage == 2 ? "w" : "i")}{f.FromSail:+0;-0;0}"
            : $"never ({l.Kind} {l.TargetId ?? l.CellId}, made {l.CreateAt:MM-dd HH:mm}, sails {l.SailAt:MM-dd HH:mm}, {l.Outcome ?? "open"}{(l.Outcome != null ? $" {l.SettledAt:MM-dd HH:mm}" : "")})";
        int most = _stops.Count == 0 ? 0 : _stops.Values.Max();
        return $"{_side} P7: warnings {_warnings.Count} (peak {peaks.Count}, landing {landings.Count}: warning {landings.Count(r => r.LandingStage == 2)}, imminent {landings.Count(r => r.LandingStage == 3)}); "
               + $"grades {Counts(_warnings.Select(r => r.Grade))}; right {_warnings.Count(r => !r.Wrong && !r.Vague)}, vague {_warnings.Count(r => r.Vague)}, wrong {_warnings.Count(r => r.Wrong)} "
               + $"(peaks: wrong {peaks.Count(r => r.Wrong)}, vague {peaks.Count(r => r.Vague)}; landing warnings: wrong {landings.Count(r => r.LandingStage == 2 && r.Wrong)}, vague {landings.Count(r => r.LandingStage == 2 && r.Vague)}; "
               + $"imminent vague {landings.Count(r => r.LandingStage == 3 && r.Vague)}); "
               + $"keyed landings made {_landings.Count}: warned {warned.Count}, unwarned {unwarned.Count}; first report, h from sailing (w warning, i imminent): "
               + $"warned [{string.Join(", ", warned.Select(First))}], unwarned [{string.Join(", ", unwarned.Select(First))}]; "
               + $"peaks warned {_peaks.Count}, lead h {Hours(_peaks.Values.Select(p => p.Lead))}, moved after the warning {_moved.Count}; "
               + $"warning stops {_stops.Values.Sum()}, most in a day {most}, days over {StopsADay}: {(_stops.Any(s => s.Value > StopsADay) ? string.Join(", ", _stops.Where(s => s.Value > StopsADay).Select(s => $"{s.Key:MM-dd} {s.Value}")) : "none")}; "
               + $"hours with intentions reports held back by a hidden landing {_heldHours.Count}";
    }
}

// ((Rework P8, package L) P8's counts and faults per game master side, read apart from the code that decides:
// - weather (W): sea places refused for the weather, sends held, groups turned home (the cast's and the commander's own counts, shown by the
//   run), peaks put off for a storm and by how much; FAULT a surface group placed at sea inside a typhoon;
// - carriers (C): raids, base strikes and spotters planned off a deck, spotters flown, spotters' aircraft shot down; FAULT a deck flight of his
//   aloft at a step's end whose carrier is afloat nowhere (no home);
// - styles (T, the trade): the trades that stood by style and kind (EnemyStyle.Turned, each choice once), the order-only turns
//   (EnemyStyle.OrderOnly), the refused ones, the raids the trades carried (more, fewer), the groups and ships each distraction put to sea by
//   kind, the timed attack rolls that fired by what came of them (too few arms, formed with or without a point ahead to wait at:
//   EnemyStyle.Measured) and the arms the attacks took after the plan they formed in, a style's apart; FAULT "a style's turn was not a one-for-one trade": a plan in which a style turned a choice whose replay with the styles off made
//   another number of arrivals, moves (attacks and plain ambushes) or distractions, sent a strength at his task forces outside
//   EnemyStyle.TradeTolerance, charged another share, or granted air raids that differ by other than what the trades carried (the run's
//   replay); named reports: true group-at-sea reports about a met man's group, and those that named him; FAULT a named report that is wrong,
//   names a man not met before it, or not the group's commander;
// - Red Storm Rising (R): crossings decided, made, sailed, arrived, sunk on the way; peaks in the crossing regions with and without a crossed
//   big group at sea in their window, and the strength cut off them; troop convoys sailed, arrived, sunk, turned home, divisions credited and
//   brought in; FAULTS a crossing made outside Norfolk and Halifax, with a mover of his within Cast.ArriveClearNm or its port looked at in
//   Cast.LookedHours; a crossing template placed in a crossing region any other way; a crossing decided again for a peak whose crossing he
//   sank; a crossing or a troop convoy removed quietly (Cast.Leaving), or a troop convoy's record gone with no arrival, no sunk line and no
//   division given back; a troop convoy made with a mover of his within Cast.ArriveClearNm of its port.
internal sealed class P8Tally
{
    private readonly string _side;
    public readonly List<string> Faults = new List<string>();
    // (W) Peaks put off for a storm: hours each.
    private readonly Dictionary<Peak, double> _moved = new Dictionary<Peak, double>();
    // (C)
    private readonly HashSet<int> _deckTasks = new HashSet<int>(), _spotsUp = new HashSet<int>(), _homeless = new HashSet<int>();
    private int _deckRaids, _deckBases, _deckSpots, _spotsFlown, _spotsShot;
    private readonly Dictionary<Flight, int> _spotsInBattle = new Dictionary<Flight, int>();
    // (T)
    public readonly Dictionary<string, int> Turns = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly HashSet<string> _turnKeys = new HashSet<string>(StringComparer.Ordinal);
    public int TurnsThisStep, Replayed, NotReplayed;
    public readonly List<string> LastTurns = new List<string>();
    private readonly HashSet<int> _reports = new HashSet<int>();
    private int _eligible, _named;
    // (R) Crossings by their arrival's id: the peak, its group, its hulls, sailed, arrived, sunk, released.
    private sealed class Crossed
    {
        public int ForPeak, GroupId;
        public HashSet<int> Hulls = new HashSet<int>();
        public bool Sailed, Arrived, Sunk, Released, Gone;
    }
    private readonly Dictionary<int, Crossed> _crossings = new Dictionary<int, Crossed>();
    private readonly HashSet<int> _sunkFor = new HashSet<int>();
    private readonly Dictionary<Peak, bool> _europe = new Dictionary<Peak, bool>();
    private double _cut;
    // (R) Troop convoys by pool: the records under way (group id -> unit), the divisions dealt with, the credits seen.
    private readonly Dictionary<string, Dictionary<int, string>> _underway = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _sailedCount = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly HashSet<TroopCredit> _credits = new HashSet<TroopCredit>();
    private readonly Dictionary<TroopCredit, string> _creditOf = new Dictionary<TroopCredit, string>();
    private readonly Dictionary<string, int> _arrivedCount = new Dictionary<string, int>(StringComparer.Ordinal);
    private int _troopsSailed, _troopsArrived, _troopsSunk, _troopsHome, _creditsWritten, _creditsBroughtIn, _sunkLines, _sailedLines;
    private double _creditShares;
    private int _messagesSeen;

    public P8Tally(string side) => _side = side;

    // (A troop convoy is read a step after it was made: his groups may have sailed some 10 nm meanwhile, a jet further but a flight is not
    // counted here as one looking for a convoy's port.)
    private const double StepSlackNm = 15;

    // ((P6-P9 merge) His groups at sea as the step's clock moved them (Advanced: read right after CampaignSim.Advance), before the step's
    // contact is fought. The convoy is made in the plan (CampaignAI.Update, before the step's movement), so this differs from the moment of
    // making only by the step's own sailing (StepSlackNm). Read after the contact instead, a group of his in that contact counted where the
    // battle left it: a submarine 350 nm off Halifax at the plan was put 80 nm nearer by the fight's outcome and read as 272 nm.)
    private List<(string Name, GeoPoint Position)> _hisAfterAdvance;

    public void Advanced(CampaignState state) =>
        _hisAfterAdvance = His(state).OfType<TaskForce>().Select(t => (t.Name, t.Position)).ToList();

    private static void Add(Dictionary<string, int> d, string key) => d[key] = d.TryGetValue(key, out int n) ? n + 1 : 1;

    private string At(CampaignState state) => $"{state.Now:MM-dd HH:mm} {_side}";

    private static IEnumerable<Mover> His(CampaignState state) =>
        state.TaskForces.Where(t => t.SideId == state.PlayerSideId && t.AtSea).Cast<Mover>().Concat(state.Flights.Where(f => f.SideId == state.PlayerSideId));

    // (T) A style's turn told by the code (EnemyStyle.Turned): counted once a choice.
    public void Turned(EnemyStyle.Kind style, string what, string key)
    {
        if (!_turnKeys.Add(key))
            return;
        if (style == EnemyStyle.Kind.Bold && (what == "an ambush roll forms an attack" || what == "an everyday ambush is an attack arm"))
            _styledAttackKeys.Add(key);
        Add(Turns, $"{style}: {what}");
        if (TurnsThisStep == 0)
            LastTurns.Clear();
        LastTurns.Add($"{style} {what} ({key})");
        TurnsThisStep++;
    }

    // ((T) A turn the guard refused (EnemyStyle.Refused): today's move made instead; counted once a choice. And the replays' strict
    // look: plans whose turns kept the counts but not attacks and ambushes apart, or the raids (shown, not faults: an open question).)
    public readonly Dictionary<string, int> RefusedTurns = new Dictionary<string, int>(StringComparer.Ordinal);
    private readonly HashSet<string> _refusedKeys = new HashSet<string>(StringComparer.Ordinal);
    public int StrictApart, StrictRaids;

    // ((The trade, R5) A turn that stood changing only the order the same groups go in, or nothing the player meets (EnemyStyle.OrderOnly):
    // counted once a choice, by style, apart from the trades. And the replays' arrivals sent at once in the plan that placed them (a boat at sea
    // goes at once, a surface group from port later), styles on and off: measured, not compared.)
    public readonly Dictionary<string, int> OrderOnlyTurns = new Dictionary<string, int>(StringComparer.Ordinal);
    public int SentAtOnceOn, SentAtOnceOff;
    private readonly HashSet<string> _orderKeys = new HashSet<string>(StringComparer.Ordinal);

    public void OrderOnly(EnemyStyle.Kind style, string what, string key)
    {
        if (!_orderKeys.Add(key))
            return;
        Add(OrderOnlyTurns, $"{style}: {what}");
        if (TurnsThisStep == 0)
            LastTurns.Clear();
        LastTurns.Add($"order only {style} {what} ({key})");
        TurnsThisStep++;
    }

    // ((The trade, R4) The raids the trades that stood carried, by style: more and fewer; and this step's sum (the replay's check).)
    public readonly Dictionary<string, int> RaidsMore = new Dictionary<string, int>(StringComparer.Ordinal), RaidsFewer = new Dictionary<string, int>(StringComparer.Ordinal);
    public int RaidsTradedThisStep;
    private readonly HashSet<string> _raidKeys = new HashSet<string>(StringComparer.Ordinal);

    public void RaidTraded(EnemyStyle.Kind style, string key, int more)
    {
        if (!_raidKeys.Add(key))
            return;
        RaidsTradedThisStep += more;
        Dictionary<string, int> d = more > 0 ? RaidsMore : RaidsFewer;
        d[style.ToString()] = (d.TryGetValue(style.ToString(), out int n) ? n : 0) + Math.Abs(more);
    }

    // ((The trade) The enemy groups and ships each distraction put to sea (the most ships of each of its groups seen at sea), by its key: its
    // kind, and whether a style picked that kind (a "distraction:<key>" turn told).)
    private readonly Dictionary<string, (string Kind, Dictionary<int, int> Ships)> _distractions = new Dictionary<string, (string, Dictionary<int, int>)>(StringComparer.Ordinal);

    private void SeeDistractions(CampaignState state, SideAiState ai)
    {
        foreach (EnemyLanding d in ai.Distractions)
        {
            if (d.Key == null)
                continue;
            if (!_distractions.TryGetValue(d.Key, out var seen))
                _distractions[d.Key] = seen = (d.Kind, new Dictionary<int, int>());
            var ids = new HashSet<int>(d.GroupIds);
            if (d.GroupId != 0)
                ids.Add(d.GroupId);
            foreach (Arrival a in ai.Arrivals.Where(a => d.ArrivalIds.Contains(a.Id) && a.GroupId != 0))
                ids.Add(a.GroupId);
            foreach (int id in ids)
                if (state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce g && g.AtSea)
                    seen.Ships[id] = Math.Max(seen.Ships.TryGetValue(id, out int n) ? n : 0, g.Ships.Count);
        }
    }

    private string DistractionsAtSea()
    {
        if (_distractions.Count == 0)
            return "none";
        return string.Join(", ", _distractions.GroupBy(d => (d.Value.Kind, Styled: _turnKeys.Contains($"distraction:{d.Key}")))
            .OrderBy(g => g.Key.Kind, StringComparer.Ordinal).ThenBy(g => g.Key.Styled)
            .Select(g => $"{g.Key.Kind}{(g.Key.Styled ? " (a style's pick)" : "")} x{g.Count()}: {g.Sum(d => d.Value.Ships.Count)} groups, {g.Sum(d => d.Value.Ships.Values.Sum())} ships"));
    }

    // ((The trade: the long run explains itself) Why a careful or a bold admiral rarely shows: each timed attack
    // roll that fired, by what came of it (EnemyStyle.Measured: too few arms, or formed with or without a point ahead to wait at), once a
    // choice (the last told wins: the draw that was kept). And the arms each timed attack took after the plan it formed in, the attacks a
    // style's turn formed apart (a bold trade's "share:<his id>:<minute>" or "draw:<arrival id>" key).
    private readonly Dictionary<string, string> _measured = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly List<string> _styledAttackKeys = new List<string>();
    private readonly HashSet<int> _styledAttacks = new HashSet<int>();
    private readonly Dictionary<int, (HashSet<string> First, HashSet<string> All)> _attackArms = new Dictionary<int, (HashSet<string>, HashSet<string>)>();

    public void Measured(string what, string key) => _measured[key] = what;

    private void SeeAttacks(CampaignState state, SideAiState ai)
    {
        foreach (string key in _styledAttackKeys)
        {
            string[] parts = key.Split(':');
            if (parts[0] == "share" && parts.Length >= 3 && int.TryParse(parts[1], out int hisId))
                _styledAttacks.UnionWith(ai.Rhythm.Attacks.Where(a => a.TaskForceId == hisId && a.FormedAt.ToString("yyyyMMddHHmm") == parts[2]).Select(a => a.Id));
            else if (parts[0] == "draw" && parts.Length >= 2 && int.TryParse(parts[1], out int arrivalId)
                     && ai.Arrivals.FirstOrDefault(a => a.Id == arrivalId) is Arrival arm && arm.AttackId != 0)
                _styledAttacks.Add(arm.AttackId);
        }
        _styledAttackKeys.Clear();
        foreach (TimedAttack a in ai.Rhythm.Attacks)
        {
            var arms = new HashSet<string>(Rhythm.ArmTasks(ai, a).Select(t => $"g{t.MoverId}").Concat(ai.Arrivals.Where(x => x.AttackId == a.Id).Select(x => $"a{x.Id}")));
            if (!_attackArms.TryGetValue(a.Id, out var seen))
                _attackArms[a.Id] = (new HashSet<string>(arms), new HashSet<string>(arms));
            else
                seen.All.UnionWith(arms);
        }
    }

    private string AttackMeasures()
    {
        int Count(string what) => _measured.Values.Count(v => v == what);
        string Later(bool styled)
        {
            var of = _attackArms.Where(a => _styledAttacks.Contains(a.Key) == styled).ToList();
            return of.Count == 0 ? "none formed" : $"{of.Count} formed, {of.Sum(a => a.Value.First.Count)} arms at forming, {of.Sum(a => a.Value.All.Count - a.Value.First.Count)} joined later";
        }
        return $"attack rolls that fired {_measured.Count}: too few arms (no attack) {Count(EnemyStyle.AttackRolledFewArms)}, the raid to be had but the arrival no arm "
               + $"{Count(EnemyStyle.AttackRolledNoArm)}, formed with a point ahead to wait at "
               + $"{Count(EnemyStyle.AttackFormedWaitAhead)}, formed with none {Count(EnemyStyle.AttackFormedNoWaitAhead)}; timed attacks' arms: a style's {Later(true)}, plain {Later(false)}";
    }

    public void Refused(EnemyStyle.Kind style, string what, string key)
    {
        if (_refusedKeys.Add(key))
            Add(RefusedTurns, $"{style}: {what}");
        // ((T) A plan where the guard refused a turn is replayed too: a leak from the draw's rewind would show there.)
        if (TurnsThisStep == 0)
            LastTurns.Clear();
        LastTurns.Add($"refused {style} {what} ({key})");
        TurnsThisStep++;
    }

    // The cast placing an arrival of the side's (Cast.Placing), the weather `sample` the run's.
    public void Placed(CampaignSim sim, Arrival arrival, Cast.Spot place, Func<GeoPoint, DateTime, WeatherSample> sample)
    {
        if (arrival.SideId != _side)
            return;
        CampaignState state = sim.State;
        string at = $"{At(state)} arrival {arrival.Id} ({arrival.Purpose} {arrival.TemplateId})";
        bool boats = arrival.Classes.Count > 0 && arrival.Classes.All(u => sim.Catalog.IsSubmarine(u));
        if (place.At is GeoPoint sea && !boats && sample != null && sample(sea, WeatherTimeline.HourOf(state.Now)).Typhoon)
            Faults.Add($"{at}: placed at sea inside a typhoon ({sea})");
        BaseDefinition port = state.Base(place.PortId);
        if (arrival.Purpose == ArrivalPurpose.Crossing)
        {
            if (port == null || state.Definition.ai?.crossFrom?.Contains(port.id) != true)
            {
                Faults.Add($"{at}: a crossing made outside its ports ({place.PortId ?? place.At?.ToString()})");
                return;
            }
            GeoPoint where = state.Position(port);
            if (His(state).FirstOrDefault(m => GeoPoint.DistanceNm(m.Position, where) < Cast.ArriveClearNm) is Mover near)
                Faults.Add($"{at}: a crossing made in {port.name} {GeoPoint.DistanceNm(near.Position, where):0} nm from {near.Name}");
            if (state.IntelOf(state.PlayerSideId).Bases.TryGetValue(port.id, out BaseSighting seen)
                && new[] { seen.ForcesAt, seen.ShipsAt }.Any(t => t is DateTime looked && (state.Now - looked).TotalHours < Cast.LookedHours))
                Faults.Add($"{at}: a crossing made in {port.name}, looked at by him in the last {Cast.LookedHours:0} h");
            return;
        }
        GeoPoint? point = place.At ?? (port != null ? state.Position(port) : (GeoPoint?)null);
        if (arrival.Purpose != ArrivalPurpose.Test && Cast.CrossingTemplate(state, GroupTemplates.ById(state, arrival.TemplateId))
            && point is GeoPoint p && Cast.CrossTo(state, Rhythm.RegionKey(state, p)))
            Faults.Add($"{at}: a crossing navy's big group placed in {Rhythm.RegionKey(state, p)}, not crossed");
    }

    // The cast removing a group quietly (Cast.Leaving).
    public void Leaving(CampaignSim sim, TaskForce group)
    {
        if (group.SideId != _side)
            return;
        if (group.Convoy?.PoolName != null)
            Faults.Add($"{At(sim.State)}: troop convoy {group.Name} removed quietly");
        if (Rhythm.Crossing(sim.AI.Memory(_side), group.Id))
            Faults.Add($"{At(sim.State)}: crossing {group.Name} removed quietly");
    }

    // A contact about to be fought: the side's deck spotters in it and their aircraft.
    public void Contact(CampaignSim sim, BattlePlan plan)
    {
        _spotsInBattle.Clear();
        SideAiState ai = sim.AI.Memory(_side);
        foreach (Flight f in plan.Units.Select(u => u.Flight).Where(f => f != null && f.SideId == _side && f.CarrierHullId != 0).Distinct())
            if (ai.Tasks.OfType<AirMissionTask>().Any(t => t.MoverId == f.Id && t.Mission == AirMission.Spot))
                _spotsInBattle[f] = f.Airframes.Count;
    }

    public void Fought(CampaignSim sim)
    {
        foreach (var s in _spotsInBattle)
            _spotsShot += s.Value - (sim.State.Flights.Contains(s.Key) ? s.Key.Airframes.Count : 0);
        _spotsInBattle.Clear();
    }

    // Each step, after its contact was fought.
    public void Step(CampaignSim sim)
    {
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(_side);
        string at = At(state);
        SeeDistractions(state, ai);
        SeeAttacks(state, ai);
        // (W) Peaks put off for a storm.
        if (ai.Rhythm.Peak is Peak peak && peak.StormFrom != default && !_moved.ContainsKey(peak))
            _moved[peak] = (peak.Due - peak.StormFrom).TotalHours;
        // (C) Deck tasks, spotters up, flights with no home.
        foreach (AirMissionTask t in ai.Tasks.OfType<AirMissionTask>().Where(t => t.CarrierHullId != 0))
        {
            if (_deckTasks.Add(t.Id))
            {
                if (t.Mission == AirMission.Strike)
                    _deckRaids++;
                else if (t.Mission == AirMission.StrikeBase)
                    _deckBases++;
                else if (t.Mission == AirMission.Spot)
                    _deckSpots++;
            }
            if (t.Mission == AirMission.Spot && t.MoverId != 0 && _spotsUp.Add(t.Id))
                _spotsFlown++;
        }
        foreach (Flight f in state.Flights.Where(f => f.SideId == _side && f.CarrierHullId != 0))
            if (!state.TaskForces.Any(t => t.SideId == _side && t.Ships.Any(h => h.Id == f.CarrierHullId)) && _homeless.Add(f.Id))
                Faults.Add($"{at}: deck flight {f.Name} aloft with no carrier afloat (hull {f.CarrierHullId})");
        // (T) Named reports.
        string player = state.PlayerSideId;
        foreach (IntelReport report in state.IntelReports.Of(player).Reports)
        {
            if (!_reports.Add(report.Id) || report.Kind != ReportKind.GroupAtSea || report.MoverId == 0
                || !(state.TaskForces.FirstOrDefault(t => t.Id == report.MoverId) is TaskForce group) || group.SideId != _side)
                continue;
            CommanderPerson man = EnemyCommanders.OfGroup(state, group.Id);
            Dossier dossier = man != null && state.IntelReports.Of(player).Dossiers.TryGetValue(man.Id, out Dossier d) ? d : null;
            if (!report.Wrong && dossier != null && dossier.Met && dossier.MetAt <= report.At)
                _eligible++;
            if (report.NamedPersonId == 0)
                continue;
            _named++;
            if (report.Wrong)
                Faults.Add($"{at}: wrong report {report.Id} names a man");
            if (man == null || man.Id != report.NamedPersonId)
                Faults.Add($"{at}: report {report.Id} names a man not commanding {group.Name}");
            if (!(state.IntelReports.Of(player).Dossiers.TryGetValue(report.NamedPersonId, out Dossier named) && named.Met && named.MetAt <= report.At))
                Faults.Add($"{at}: report {report.Id} names a man he never met");
        }
        // (R) Messages told to him since the last step: the sunk and sailed lines.
        var sunkUnits = new List<string>();
        if (state.Messages.Count < _messagesSeen)
            _messagesSeen = 0;
        for (int i = _messagesSeen; i < state.Messages.Count; i++)
        {
            string text = state.Messages[i].Text ?? "";
            if (text.StartsWith("The troop convoy for ", StringComparison.Ordinal))
            {
                _sunkLines++;
                sunkUnits.Add(text);
            }
            else if (text.StartsWith("An American carrier group has sailed from ", StringComparison.Ordinal))
                _sailedLines++;
        }
        _messagesSeen = state.Messages.Count;
        // (R) Crossings.
        if (ai.Crossing != null)
        {
            foreach (CrossingRecord record in ai.Crossing.Records)
            {
                if (!_crossings.TryGetValue(record.ArrivalId, out Crossed c))
                {
                    _crossings[record.ArrivalId] = c = new Crossed { ForPeak = record.ForPeak };
                    if (_sunkFor.Contains(record.ForPeak))
                        Faults.Add($"{at}: a crossing decided for peak {record.ForPeak} after the one he sank");
                }
                if (record.GroupId != 0 && c.GroupId == 0)
                {
                    c.GroupId = record.GroupId;
                    c.Hulls.UnionWith(record.Hulls);
                }
                c.Arrived |= record.ArrivedAt != default;
                c.Released |= record.Released;
            }
            foreach (Crossed c in _crossings.Values.Where(c => c.GroupId != 0 && !c.Gone))
            {
                TaskForce g = state.TaskForces.FirstOrDefault(t => t.Id == c.GroupId);
                if (g != null)
                {
                    c.Sailed |= g.AtSea;
                    continue;
                }
                c.Gone = true;
                // (Sunk: none of its ships afloat with the side, before it was released.)
                if (!state.TaskForces.Any(t => t.SideId == _side && t.Ships.Any(h => c.Hulls.Contains(h.Id))) && !c.Released)
                {
                    c.Sunk = true;
                    _sunkFor.Add(c.ForPeak);
                }
            }
            if (ai.Rhythm.Peak is Peak p && Cast.CrossTo(state, p.Region))
            {
                if (!_europe.ContainsKey(p))
                {
                    _europe[p] = false;
                    _cut += p.CrossingCut;
                }
                if (state.Now >= p.Due && state.Now < p.Due.AddHours(Rhythm.PeakHours) && !_europe[p]
                    && _crossings.Values.Any(c => c.GroupId != 0 && state.TaskForces.FirstOrDefault(t => t.Id == c.GroupId) is TaskForce g && g.AtSea
                                                  && !(ai.TaskOf(g.Id) is CrossingTask || ai.TaskOf(g.Id) is ReturnTask)))
                    _europe[p] = true;
            }
        }
        // (R) Troop convoys.
        foreach (FrontReinforcementDefinition entry in state.Definition.Reinforcements.Where(e => e.side == _side && e.byConvoy))
        {
            if (!state.Fronts.Reinforcements.TryGetValue(entry.name, out FrontReinforcementState record))
                continue;
            if (!_underway.TryGetValue(entry.name, out Dictionary<int, string> was))
            {
                _underway[entry.name] = was = new Dictionary<int, string>();
                _sailedCount[entry.name] = record.Sailed - record.Underway.Count;
            }
            var now = record.Underway.ToDictionary(u => u.GroupId, u => u.Unit);
            List<int> sailed = now.Keys.Where(g => !was.ContainsKey(g)).ToList();
            // (Made in its port: his movers off that port, read after the step's movement but before its contact was fought (Advanced), so
            // with the step's own sailing allowed (StepSlackNm).)
            var his = _hisAfterAdvance ?? His(state).OfType<TaskForce>().Select(t => (t.Name, t.Position)).ToList();
            foreach (int g in sailed)
            {
                _troopsSailed++;
                if (state.TaskForces.FirstOrDefault(t => t.Id == g) is TaskForce convoy && state.Base(entry.from) is BaseDefinition from
                    && his.Where(m => GeoPoint.DistanceNm(m.Position, state.Position(from)) < Cast.ArriveClearNm - StepSlackNm).ToList() is var near && near.Count > 0)
                    Faults.Add($"{at}: troop convoy {convoy.Name} made in {from.name} {GeoPoint.DistanceNm(near[0].Position, state.Position(from)):0} nm from {near[0].Name}");
            }
            List<TroopCredit> credits = record.Credits.Where(c => !_credits.Contains(c)).ToList();
            foreach (TroopCredit c in credits)
            {
                _credits.Add(c);
                _creditsWritten++;
                _creditShares += c.Share;
            }
            // (A credit written and brought in by the land war within this one step: seen only in the entry's Arrived count.)
            int seenSpent = _credits.Count(c => _creditOf.TryGetValue(c, out string pool) && pool == entry.name && !record.Credits.Contains(c));
            foreach (TroopCredit c in credits)
                _creditOf[c] = entry.name;
            int spentUnseen = Math.Max(0, record.Arrived - (_arrivedCount.TryGetValue(entry.name, out int a) ? a : record.Arrived) - seenSpent);
            _arrivedCount[entry.name] = record.Arrived;
            _creditsWritten += spentUnseen;
            _creditsBroughtIn += spentUnseen;
            int home = _sailedCount[entry.name] + sailed.Count - record.Sailed;
            foreach (var gone in was.Where(w => !now.ContainsKey(w.Key)))
            {
                if (credits.FirstOrDefault(c => c.Unit == gone.Value) is TroopCredit credit)
                {
                    credits.Remove(credit);
                    _troopsArrived++;
                }
                else if (spentUnseen > 0)
                {
                    spentUnseen--;
                    _troopsArrived++;
                }
                else if (sunkUnits.FirstOrDefault(s => s.Contains(gone.Value)) is string line)
                {
                    sunkUnits.Remove(line);
                    _troopsSunk++;
                }
                else if (home-- > 0)
                    _troopsHome++;
                else
                    Faults.Add($"{at}: troop convoy for the {gone.Value} gone with no arrival, no sunk line and no division given back");
            }
            _sailedCount[entry.name] = record.Sailed;
            _underway[entry.name] = now;
        }
        _hisAfterAdvance = null;
        foreach (TroopCredit c in _credits.ToList())
            if (!state.Fronts.Reinforcements.Values.Any(r => r.Credits.Contains(c)))
            {
                _credits.Remove(c);
                _creditsBroughtIn++;
            }
    }

    public string Report()
    {
        string Counts(Dictionary<string, int> d) => d.Count == 0 ? "none" : string.Join(", ", d.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} {x.Value}"));
        List<Crossed> made = _crossings.Values.Where(c => c.GroupId != 0).ToList();
        return $"{_side} P8: peaks put off for a storm {_moved.Count}{(_moved.Count == 0 ? "" : $" ({string.Join(", ", _moved.Values.Select(h => $"{h:0} h"))})")}; "
               + $"off a deck: raids {_deckRaids}, base strikes {_deckBases}, spotters planned {_deckSpots}, flown {_spotsFlown}, their aircraft shot down {_spotsShot}; "
               + $"style trades that stood {Turns.Values.Sum()} ({Counts(Turns)}), order only {OrderOnlyTurns.Values.Sum()} ({Counts(OrderOnlyTurns)}); "
               + $"refused by the guard {RefusedTurns.Values.Sum()} ({Counts(RefusedTurns)}); raids traded: more {Counts(RaidsMore)}, fewer {Counts(RaidsFewer)}; "
               + $"plans replayed {Replayed}, turns outside a plan's snapshot {NotReplayed}, replayed plans that differ in attacks and ambushes apart {StrictApart} or in raids {StrictRaids}; "
               + $"distractions put to sea: {DistractionsAtSea()}; "
               + $"{AttackMeasures()}; "
               + $"arrivals sent at once in their own plan in the replays: styles on {SentAtOnceOn}, off {SentAtOnceOff}; "
               + $"named reports {_named} of {_eligible} true reports on a met man's group; "
               + $"crossings decided {_crossings.Count}, made {made.Count}, sailed {made.Count(c => c.Sailed)}, arrived {made.Count(c => c.Arrived)}, sunk {made.Count(c => c.Sunk)}, "
               + $"sailed lines {_sailedLines}; peaks in the crossing regions {_europe.Count} ({_europe.Values.Count(v => v)} with a crossed big group, {_europe.Values.Count(v => !v)} without; "
               + $"strength cut {_cut:0.0}); troop convoys sailed {_troopsSailed}, arrived {_troopsArrived}, sunk {_troopsSunk} (sunk lines {_sunkLines}), turned home or dispersed {_troopsHome}, "
               + $"still at sea {_underway.Values.Sum(u => u.Count)}; divisions credited {_creditsWritten} "
               + $"(shares {_creditShares:0.00}), brought in by the land war {_creditsBroughtIn}, waiting {_credits.Count}";
    }
}

internal static partial class GameMasterLongRunTests
{
    // ((Rework P6, package F) The enemy's war: a fortnight of each campaign on Normal and East Asia on Hard, his fleet kept sailing (his ports
    // held as they stand), each contact fought out: P6Tally's counts and its faults asserted (the other packages' shown only). DCM_LONGRUN=1
    // only; DCM_LONGRUN_ONLY one campaign, DCM_LONGRUN_DIFFICULTY one difficulty.)
    public static void AFortnightOfEnemyLandings()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        string only = Environment.GetEnvironmentVariable("DCM_LONGRUN_ONLY");
        string difficulty = Environment.GetEnvironmentVariable("DCM_LONGRUN_DIFFICULTY");
        foreach (var (id, d) in new[]
                 {
                     ("east_asia_1985", Difficulty.Normal), ("pacific_1985_red_tide", Difficulty.Normal), ("atlantic_1972_hold_the_gap", Difficulty.Normal),
                     ("atlantic_1972_red_storm_rising", Difficulty.Normal), ("east_asia_1985", Difficulty.Hard),
                 })
            if ((string.IsNullOrEmpty(only) || only == id) && (string.IsNullOrEmpty(difficulty) || string.Equals(difficulty, d.ToString(), StringComparison.OrdinalIgnoreCase)))
                Run(id, null, 14, d, keepSailing: true, p6: true);
    }

    // ((Rework P8, package L) P8's long run: a fortnight of each campaign on Normal and Red Storm Rising also on
    // Hard, the campaigns' own weather, the new rules, his fleet kept sailing, each contact fought out: P8Tally's counts and faults asserted (the
    // others shown). DCM_LONGRUN=1 only; DCM_LONGRUN_ONLY one campaign, DCM_LONGRUN_DIFFICULTY one difficulty.
    public static void AFortnightOfP8()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        string only = Environment.GetEnvironmentVariable("DCM_LONGRUN_ONLY");
        string difficulty = Environment.GetEnvironmentVariable("DCM_LONGRUN_DIFFICULTY");
        foreach (var (id, d) in new[]
                 {
                     ("east_asia_1985", Difficulty.Normal), ("pacific_1985_red_tide", Difficulty.Normal), ("atlantic_1972_hold_the_gap", Difficulty.Normal),
                     ("atlantic_1972_red_storm_rising", Difficulty.Normal), ("atlantic_1972_red_storm_rising", Difficulty.Hard),
                 })
            if ((string.IsNullOrEmpty(only) || only == id) && (string.IsNullOrEmpty(difficulty) || string.Equals(difficulty, d.ToString(), StringComparison.OrdinalIgnoreCase)))
            {
                // (DCM_P8_OFF, the rule-off demonstrations of the tally's faults: "crossings" Cast.CrossingsOn, "weather" StormRules.Enabled.)
                string off = Environment.GetEnvironmentVariable("DCM_P8_OFF");
                Cast.CrossingsOn = off != "crossings";
                StormRules.Enabled = off != "weather";
                try
                {
                    Run(id, null, Days(14), d, keepSailing: true, p8: true);
                }
                finally
                {
                    Cast.CrossingsOn = true;
                    StormRules.Enabled = true;
                }
            }
    }

    // (DCM_LONGRUN_DAYS: a shorter or longer run, for the rule-off demonstrations.)
    private static double Days(double fallback) =>
        double.TryParse(Environment.GetEnvironmentVariable("DCM_LONGRUN_DAYS"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) && d > 0 ? d : fallback;

    // ((P8, L) The Black Sea tutorial held on its first day, lifted (F7's row) at hour 24, then a fortnight on Easy: the hold's rules before the
    // lift (no arrival, no group of the held side out of port, no air task but the defence's, its fronts held), no landing or distraction after
    // it, on Easy, its first peak not before its floor; P8Tally as above. DCM_LONGRUN=1 only (DCM_LONGRUN_ONLY black_sea_1985_tutorial).
    public static void TheTutorialLiftedOnDayTwoPlaysAFortnightOnEasy()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        string only = Environment.GetEnvironmentVariable("DCM_LONGRUN_ONLY");
        if (string.IsNullOrEmpty(only) || only == "black_sea_1985_tutorial")
            Run("black_sea_1985_tutorial", null, 15, Difficulty.Easy, keepSailing: true, p8: true, liftAfterHours: 24);
    }

    // ((P8, L: the time of a plan round on East Asia with real weather, W on (and off for comparison)) East Asia,
    // the real weather, red taken over, blue's fleet at sea and kept sailing, every contact fought: at every fourth red plan from hour 12 to
    // hour 60, the world copied (a save and load) and red's plan round run on fresh copies with the weather rules on and off (StormRules.Enabled),
    // three of each, interleaved; the milliseconds of each (CampaignAI.Update on the copy, its weather model built before the clock starts).
    // Printed: the median and the most, on and off. DCM_LONGRUN=1 only.
    public static void APlanRoundsTimeWithTheWeatherRulesOnAndOff()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        const string id = "east_asia_1985", red = "red";
        CampaignSim sim = GameMasterWorlds.Start(id, "blue", gameLike: true, realWeather: true);
        CampaignState state = sim.State;
        Func<GeoPoint, DateTime, WeatherSample> sample = sim.Weather.Sample;
        SideAiState ai = sim.AI.Memory(red);
        ai.TakenOver = true;
        ai.TakeoverAt = state.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength(red);
        void Sail(bool fromPort)
        {
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && (fromPort ? !t.AtSea : t.AtSea && t.Route.Count == 0)).OrderBy(t => t.Id).ToList())
            {
                GeoPoint from = t.Position;
                GeoPoint? next = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(from, (t.Id * 37 + i * 15) % 360, 250))
                    .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
                if (next == null || fromPort && sim.Orders.Sortie(t) != null)
                    continue;
                sim.Orders.SetCourse(t, next.Value, append: false, enterPort: false);
            }
        }
        Sail(fromPort: true);
        double Time(string json, DateTime when, bool rules)
        {
            CampaignState copy = CampaignSave.Read(json, state.Definition, out _, out string refused);
            Assert.True(copy != null, $"the copy loaded ({refused})");
            var copySim = new CampaignSim(copy, GameMasterWorlds.Nav(id), sim.Catalog);
            copySim.Weather.Sample = sample;
            copySim.Weather.At(state.Position(state.Definition.bases[0]));
            SideAiState a = copySim.AI.Memory(red);
            copy.Now = when;
            a.NextPlan = when;
            StormRules.Enabled = rules;
            try
            {
                var clock = Stopwatch.StartNew();
                copySim.AI.Update();
                return clock.Elapsed.TotalMilliseconds;
            }
            finally
            {
                StormRules.Enabled = true;
            }
        }
        var on = new List<double>();
        var off = new List<double>();
        int plans = 0;
        DateTime start = state.Now, end = start.AddHours(60);
        while (state.Now < end)
        {
            DateTime next = state.Now.AddMinutes(10);
            bool due = ai.NextPlan <= next && state.Now >= start.AddHours(12);
            if (due && plans++ % 4 == 0)
            {
                DateTime when = ai.NextPlan < state.Now ? state.Now : ai.NextPlan;
                string json = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = id });
                Time(json, when, true);
                for (int i = 0; i < 3; i++)
                {
                    on.Add(Time(json, when, true));
                    off.Add(Time(json, when, false));
                }
            }
            sim.Advance(next);
            if (state.PendingEngagement is Engagement contact)
            {
                Deployment deployment = ContactDefaults.Preset(sim, contact);
                if (!ContactDefaults.Empty(deployment))
                {
                    BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                    ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact)));
                }
                state.PendingEngagement = null;
            }
            state.PendingMerge = null;
            sim.Held = false;
            Sail(fromPort: false);
        }
        double Median(List<double> x) => x.OrderBy(v => v).ElementAt(x.Count / 2);
        Assert.True(on.Count > 0 && off.Count == on.Count, $"(plan rounds timed: {on.Count})");
        Console.WriteLine($"    East Asia, real weather, {on.Count} plan rounds each way: weather rules on median {Median(on):0.0} ms, most {on.Max():0.0} ms; "
                          + $"off median {Median(off):0.0} ms, most {off.Max():0.0} ms; on less off by plan (median) {Median(on.Zip(off, (a, b) => a - b).ToList()):0.0} ms");
    }

    // ((P8, L) The tally's own faults, shown firing (the fortnights met none of them: no seed placed a US big group in Europe even with the
    // crossing rule off, and no typhoon came near a place): on Red Storm Rising played as the Pact, an us_cv placed at Wilhelmshaven for an
    // everyday arrival; a crossing made at Wilhelmshaven; a surface group placed at sea under a typhoon; a troop convoy and a crossing removed
    // quietly. Each is a fault; a crossing made unseen at Norfolk under calm skies is none.
    public static void TheP8TallyFindsWhatItLooksFor()
    {
        CampaignSim sim = GameMasterWorlds.Start("atlantic_1972_red_storm_rising", "red");
        CampaignState state = sim.State;
        string ship = state.TaskForces.Where(t => t.SideId == "blue").SelectMany(t => t.Ships).Select(h => h.UnitIni).First(u => !sim.Catalog.IsSubmarine(u));
        Arrival Of(ArrivalPurpose purpose, string template)
        {
            var a = new Arrival { Id = state.NextId(), SideId = "blue", TemplateId = template, Purpose = purpose };
            a.Classes.Add(ship);
            return a;
        }
        Func<GeoPoint, DateTime, WeatherSample> calm = (p, utc) => default;
        int Faults(Action<P8Tally> act)
        {
            var tally = new P8Tally("blue");
            act(tally);
            return tally.Faults.Count;
        }
        var wilhelmshaven = new Cast.Spot { PortId = "wilhelmshaven" };
        Assert.True(Cast.CrossTo(state, Rhythm.RegionKey(state, state.Position(state.Base("wilhelmshaven")))), "(Wilhelmshaven in a crossing region)");
        Assert.True(Faults(t => t.Placed(sim, Of(ArrivalPurpose.Everyday, "us_cv"), wilhelmshaven, calm)) == 1, "an us_cv placed at Wilhelmshaven: a fault");
        Assert.True(Faults(t => t.Placed(sim, Of(ArrivalPurpose.Everyday, "de_destroyers"), wilhelmshaven, calm)) == 0, "a German group there: none");
        Assert.True(Faults(t => t.Placed(sim, Of(ArrivalPurpose.Crossing, "us_cv"), wilhelmshaven, calm)) == 1, "a crossing made at Wilhelmshaven: a fault");
        Assert.True(Faults(t => t.Placed(sim, Of(ArrivalPurpose.Crossing, "us_cv"), new Cast.Spot { PortId = "norfolk" }, calm)) == 0, "a crossing made unseen at Norfolk: none");
        GeoPoint sea = GameMasterWorlds.OpenWater(sim, state.Position(state.Base("norfolk")), 600);
        Assert.True(Faults(t => t.Placed(sim, Of(ArrivalPurpose.Everyday, "us_destroyers"), new Cast.Spot { At = sea }, (p, utc) => new WeatherSample { Point = p, Utc = utc, Typhoon = true })) == 1,
                    "a surface group placed under a typhoon: a fault");
        var convoy = new TaskForce { Id = state.NextId(), SideId = "blue", Name = "Troop convoy", Convoy = new Convoy { PoolName = "US REFORGER" } };
        Assert.True(Faults(t => t.Leaving(sim, convoy)) == 1, "a troop convoy removed quietly: a fault");
        TaskForce crossing = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null);
        sim.AI.Memory("blue").Crossing.Records.Add(new CrossingRecord { GroupId = crossing.Id });
        Assert.True(Faults(t => t.Leaving(sim, crossing)) == 1, "a crossing removed quietly: a fault");
    }

    public static void FiveDaysOfEastAsiaKeepTheCastsRules() => Run("east_asia_1985", "blue", 5);

    // ((Rework P5, package B, "The long run") East Asia and Hold the Gap, a fortnight on each difficulty, his fleet kept sailing (a group of his
    // at sea with no route gets a new 250 nm course at each plan), so that it meets surprise submarines: the counts against "about 2 a
    // fortnight". DCM_LONGRUN=1 only; DCM_LONGRUN_ONLY one campaign, DCM_LONGRUN_DIFFICULTY one difficulty.)
    public static void AFortnightOfHiddenSubmarines()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        string only = Environment.GetEnvironmentVariable("DCM_LONGRUN_ONLY");
        string difficulty = Environment.GetEnvironmentVariable("DCM_LONGRUN_DIFFICULTY");
        foreach (string id in new[] { "east_asia_1985", "atlantic_1972_hold_the_gap" })
            foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
                if ((string.IsNullOrEmpty(only) || only == id) && (string.IsNullOrEmpty(difficulty) || string.Equals(difficulty, d.ToString(), StringComparison.OrdinalIgnoreCase)))
                    Run(id, null, 14, d, keepSailing: true);
    }

    public static void AFortnightOfEveryCampaignKeepsTheCastsRules()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        // ((P4) DCM_LONGRUN_ONLY: one campaign's fortnight alone, by its id.)
        string only = Environment.GetEnvironmentVariable("DCM_LONGRUN_ONLY");
        // (DCM_HOLD_OFF=1: the home-waters hold on the commander's orders off, for a before-and-after of what the
        // player meets only (its fault then expected).)
        Commander.HoldsToHomeWaters = Environment.GetEnvironmentVariable("DCM_HOLD_OFF") != "1";
        try
        {
            foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
                if (string.IsNullOrEmpty(only) || only == id)
                    Run(id, null, 14);
        }
        finally
        {
            Commander.HoldsToHomeWaters = true;
        }
    }

    // ((T1: a whole-run determinism test: East Asia run for a day twice from the same start, and once with a save and load
    // halfway: the same arrivals (ids, templates, places, times) and the same peaks) Red taken over at the start, blue's fleet sent to sea, a
    // peak planned at its strongest group after two hours (F7's PlanPeakNow, so the day holds one), then 30 hours stepped as the game steps,
    // every contact fought out (seeded): each game's log of what was decided, placed and left, its peaks, and at the end its whole save. The
    // second run equal to the first; the third, saved at hour 12 and loaded into a new sim (the cast's, the rhythm's and the detection's caches
    // that are not saved built anew), equal too.
    public static void ADayOfEastAsiaPlaysTheSameTwiceAndAcrossASave()
    {
        var (logA, saveA) = DayOfEastAsia(null);
        var (logB, saveB) = DayOfEastAsia(null);
        var (logC, saveC) = DayOfEastAsia(12);
        Assert.True(logA.Count > 0 && logA.Any(l => l.Contains(" placed ")) && logA.Any(l => l.StartsWith("peak ") && l.Contains("why F7")),$"(a day with arrivals placed and a peak: {string.Join(" | ", logA.Take(8))})");
        Console.WriteLine($"    {logA.Count(l => l.Contains(" placed "))} placed, {logA.Count(l => l.Contains(" left"))} left, {logA.Count(l => l.StartsWith("decided "))} decided");
        string Differ(List<string> x, List<string> y)
        {
            for (int i = 0; i < Math.Max(x.Count, y.Count); i++)
                if (i >= x.Count || i >= y.Count || x[i] != y[i])
                    return $"line {i}: '{(i < x.Count ? x[i] : "none")}' / '{(i < y.Count ? y[i] : "none")}'";
            return null;
        }
        Assert.True(Differ(logA, logB) == null, $"run twice: {Differ(logA, logB)}");
        Assert.True(Differ(logA, logC) == null, $"saved and loaded at hour 12: {Differ(logA, logC)}");
        Assert.True(CampaignReloadTests.FirstDifference(saveA, saveB) == null, $"run twice, the whole save: {CampaignReloadTests.FirstDifference(saveA, saveB)}");
        Assert.True(CampaignReloadTests.FirstDifference(saveA, saveC) == null, $"saved and loaded, the whole save: {CampaignReloadTests.FirstDifference(saveA, saveC)}");
    }

    private static (List<string> Log, string Save) DayOfEastAsia(double? saveAtHours)
    {
        const string id = "east_asia_1985";
        // ((1.0.1 package 5, item 19) With the game master's cap on, as every game has it: the switch is never saved, so a world with it off
        // came back from the save with it on and played differently from hour 12 (the cap trimming). The day and its save checked as played.)
        CampaignSim sim = GameMasterWorlds.Start(id, "blue", gameLike: true, shipCap: true);
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory("red");
        red.TakenOver = true;
        red.TakeoverAt = state.Now;
        red.TakeoverStrength = sim.AI.Cast.SideStrength("red");
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && !t.AtSea && t.Ships.Count > 0).OrderBy(t => t.Id).ToList())
        {
            GeoPoint home = t.Position;
            GeoPoint? target = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(home, (t.Id * 37 + i * 15) % 360, 250))
                .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
            if (target != null && sim.Orders.Sortie(t) == null)
                sim.Orders.SetCourse(t, target.Value, append: false, enterPort: false);
        }
        var log = new List<string>();
        void Watch(CampaignSim s)
        {
            s.AI.Cast.Placing = (a, place, way) =>
                log.Add($"{s.State.Now:MM-dd HH:mm} arrival {a.Id} placed {way}: {a.Purpose} {a.TemplateId} [{string.Join("+", a.Classes)}] for {a.Region} at {place.PortId ?? place.At?.ToString()} from {place.FromId}, target {a.TargetId}");
            s.AI.Cast.Leaving = g => log.Add($"{s.State.Now:MM-dd HH:mm} {g.Id} {g.Name} left");
        }
        Watch(sim);
        var decided = new HashSet<int>();
        string peakWas = null;
        DateTime start = state.Now, end = start.AddHours(30);
        bool peakPlanned = false, saved = false;
        while (sim.State.Now < end)
        {
            if (!peakPlanned && sim.State.Now >= start.AddHours(2))
            {
                peakPlanned = true;
                TaskForce strongest = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.AtSea && t.Convoy == null)
                    .OrderByDescending(t => Commander.StrengthOf(sim.Catalog, t)).ThenBy(t => t.Id).First();
                log.Add($"{sim.State.Now:MM-dd HH:mm} F7: {ExerciseControl.PlanPeakNow(sim.State, sim.AI, strongest.Position)}");
            }
            if (saveAtHours is double at && !saved && sim.State.Now >= start.AddHours(at))
            {
                saved = true;
                string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
                CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
                Assert.True(loaded != null, $"loaded at hour {at} ({refused})");
                sim = new CampaignSim(loaded, GameMasterWorlds.Nav(id), sim.Catalog);
                // (The test's calm weather set again on the new sim: its setter forgets every group's last sea-state reading, which the game's
                // load keeps (TaskForce.WeatherReadHour, saved); kept here as loaded.)
                var read = loaded.TaskForces.ToDictionary(t => t, t => t.WeatherReadHour);
                sim.Weather.Sample = (p, utc) => default;
                foreach (var r in read)
                    r.Key.WeatherReadHour = r.Value;
                Watch(sim);
            }
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (sim.State.PendingEngagement is Engagement contact)
            {
                Deployment deployment = ContactDefaults.Preset(sim, contact);
                if (!ContactDefaults.Empty(deployment))
                {
                    BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                    ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact)));
                    log.Add($"{sim.State.Now:MM-dd HH:mm} battle {contact.Id}");
                }
                sim.State.PendingEngagement = null;
            }
            sim.State.PendingMerge = null;
            sim.Held = false;
            SideAiState ai = sim.AI.Memory("red");
            foreach (Arrival a in ai.Arrivals.Where(a => decided.Add(a.Id)))
                log.Add($"decided {a.Id} at {a.Decided:MM-dd HH:mm}: {a.Purpose} {a.TemplateId} [{string.Join("+", a.Classes)}] for {a.Region}, due {a.Due:MM-dd HH:mm}, "
                        + $"place {a.PortId ?? a.At?.ToString()} from {a.FromId}, target {a.TargetId}");
            Peak p = ai.Rhythm.Peak;
            string peak = p == null ? $"none (last due {ai.Rhythm.LastPeakDue:MM-dd HH:mm}, {ai.Rhythm.Peaks} made)"
                : $"due {p.Due:MM-dd HH:mm} in {p.Region} x{p.Factor} warned {p.Warned} why {p.Why}, {p.Arrivals} arrivals, capital {p.CapitalSent}, put off {p.PutOff}";
            if (peak != peakWas)
                log.Add($"peak {sim.State.Now:MM-dd HH:mm}: {peak}");
            peakWas = peak;
        }
        return (log, CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id }));
    }

    // Why the share (Commander.SendToShare) would not send `t`, idle in port within reach of a group of his at sea: see the summary.
    private static string Unsent(CampaignSim sim, string side, TaskForce t)
    {
        CampaignState state = sim.State;
        if (AiTask.NeedsPort(state, sim.Catalog, t) is string need)
            return "needs port: " + need;
        Commander.GroupKind kind = Commander.KindOf(state, sim.Catalog, t);
        if (kind == Commander.GroupKind.Patrol)
            return "patrol craft";
        // ((Rhythm) The share sends the side's attack submarine groups too: only ballistic ones never.)
        if (kind == Commander.GroupKind.Submarine && t.Ships.Any(h => h.UnitIni.Contains("_ssbn")))
            return "ballistic submarines";
        if (kind != Commander.GroupKind.Submarine && t.Ships.Count(h => Commander.RoleOf(state, sim.Catalog, h.UnitIni) != Commander.ShipRole.Auxiliary) < 2)
            return "a lone ship";
        if (kind == Commander.GroupKind.Other)
            return "other kind";
        SideAiState ai = sim.AI.Memory(side);
        List<RegionPace> regions = state.TaskForces.Where(h => state.IsPlayerSide(h.SideId) && h.AtSea && h.Ships.Count > 0 && GeoPoint.DistanceNm(h.Position, t.Position) <= Rhythm.ReachNm)
            .SelectMany(h => ai.Rhythm.Pace.Values.Where(p => p.Group(h.Id) != null)).Distinct().ToList();
        if (regions.Count == 0)
            return "his within reach in no region's pace (submarines or not counted)";
        if (regions.All(p => p.Ours <= 0 || p.Committed >= p.Share - 1e-6 || !Rhythm.PeakOn(state, ai, p.Region) && Rhythm.Quiet(state, ai, p.Region)))
            return "every region within reach met or quiet";
        return "sendable (a gate held it)";
    }

    // ((Rework P8, package L) `p8`: P8Tally's faults asserted (the others shown), the campaign's own weather, the new rules (the land war: Red
    // Storm Rising's troop convoys), a minute a step while a deck flight of the game master's flies home (package C's harness limit), every plan
    // in which a style turned a choice replayed with the styles off. `liftAfterHours`: the tutorial, its hold lifted then (F7's row), the hold's
    // rules checked before it, no landing after it.)
    private static void Run(string id, string playerSide, double days, Difficulty difficulty = Difficulty.Normal, bool keepSailing = false, bool p6 = false,
                            bool p8 = false, double liftAfterHours = 0)
    {
        var clock = Stopwatch.StartNew();
        // ((P8, L) Commanders drawn with their traits, as in the game (the test runner draws none), so that the admirals' styles can steer.)
        if (p8)
            Commanders.DrawTraits = true;
        CampaignSim sim = GameMasterWorlds.Start(id, playerSide, gameLike: true, realWeather: p8, newRules: p8);
        CampaignState state = sim.State;
        state.Difficulty = difficulty;
        Func<GeoPoint, DateTime, WeatherSample> sample = sim.Weather.Sample;
        // ((P4: one seed is chaos, a few seeds a measure) DCM_LONGRUN_SEED: the game's seed for the run.)
        if (int.TryParse(Environment.GetEnvironmentVariable("DCM_LONGRUN_SEED"), out int gameSeed) && gameSeed != 0)
            state.GroupSeed = gameSeed;
        string player = state.PlayerSideId;
        Cast cast = sim.AI.Cast;
        var faults = new List<string>();
        int placed = 0, left = 0, battles = 0, rounds = 0;
        var how = new Dictionary<string, int>();
        // ((R5g) And what each placement was for: the home stock's apart from the everyday's and the peaks'.)
        var why = new Dictionary<string, int>();
        // ((S7) Who left, by kind and where; (S1) each home stock placed while a box of the side's commander off that same port
        // was held by a group at sea past Rhythm.HomeStockNm (the churn of sorties, approaches and coastal patrols against the home stock), by
        // the box's kind.)
        var leavers = new Dictionary<string, int>();
        var homeWhileOut = new Dictionary<string, int>();

        IEnumerable<Mover> His() => state.TaskForces.Where(t => t.SideId == player && t.AtSea).Cast<Mover>().Concat(state.Flights.Where(f => f.SideId == player));

        // ((P4: a breakdown of what kept or added groups) The arrivals P4 made or shaped,
        // by kind; and at each plan of a game master's side, the groups whose only use is one of P4's (Rhythm.P4Task, its doorstep's and
        // reinforcements' arrivals): group-plans by kind, and the groups so held past the Back hours with no use of rounds 1-15 (each would
        // have left by then), by the kind that held them, and how many of those are still there at the end.)
        var p4Placed = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var p4HeldPlans = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var apartSince = new Dictionary<int, DateTime>();
        var heldPast = new Dictionary<int, string>();
        // ((Rework P5, B7) The surprise submarine's counts and checks per game master side.)
        var p5 = new Dictionary<string, P5Tally>();
        // ((Rework P, G) Groups by nation and geography, per game master side.)
        var p23 = new Dictionary<string, P23Tally>();
        // ((Rework P6, package F) The enemy's war per game master side.)
        var p6s = new Dictionary<string, P6Tally>();
        // ((Rework P7, package H) The warnings per game master side, in the P6 run.)
        var p7s = new Dictionary<string, P7Tally>();
        // ((Rework P8, package L) P8's per game master side; the tutorial's hold faults.)
        var p8s = new Dictionary<string, P8Tally>();
        var holdFaults = new List<string>();
        cast.Placing = (arrival, place, way) =>
        {
            if (p8s.TryGetValue(arrival.SideId, out P8Tally t8))
                t8.Placed(sim, arrival, place, sample);
            if (Hold.Holds(state, arrival.SideId))
                holdFaults.Add($"{state.Now:MM-dd HH:mm} arrival {arrival.Id} placed for the held {arrival.SideId}");
            // ((P6, F) A landing force is made past Cast.Place's own test (EnemyLandings.MakeForce ran it just before): checked by P6Tally.)
            bool landingForce = p6s.TryGetValue(arrival.SideId, out P6Tally t6) && t6.Placed(sim, arrival, place);
            foreach (P5Tally t5 in p5.Values)
                t5.Placed(sim, arrival);
            if (p23.TryGetValue(arrival.SideId, out P23Tally t23))
                t23.Placed(sim, arrival, place);
            string tag = arrival.WaitAt != null ? "ambush" : arrival.AttackId != 0 ? "attack arm" : arrival.Box != null ? "doorstep" : arrival.Purpose == ArrivalPurpose.Reinforce ? "reinforcement" : null;
            if (tag != null)
                p4Placed[tag] = p4Placed.TryGetValue(tag, out int pn) ? pn + 1 : 1;
            placed++;
            how[way] = how.TryGetValue(way, out int n) ? n + 1 : 1;
            string purpose = arrival.Purpose.ToString();
            why[purpose] = why.TryGetValue(purpose, out int k) ? k + 1 : 1;
            string at = $"{state.Now:MM-dd HH:mm} arrival {arrival.Id} ({arrival.Purpose}, {way})";
            if (arrival.Purpose == ArrivalPurpose.Home && state.Base(arrival.PortId) is BaseDefinition stocked)
            {
                string box = sim.AI.Memory(arrival.SideId).Tasks.OfType<LaneTask>()
                    .Where(l => (l.Lane ?? "").Split(':') is string[] parts && parts.Length > 1 && parts[1] == stocked.id
                                && state.TaskForces.FirstOrDefault(t => t.Id == l.MoverId) is TaskForce holder && holder.AtSea
                                && GeoPoint.DistanceNm(holder.Position, state.Position(stocked)) > Rhythm.HomeStockNm)
                    .Select(l => l.Kind).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault() ?? "none";
                homeWhileOut[box] = homeWhileOut.TryGetValue(box, out int h) ? h + 1 : 1;
            }
            switch (way)
            {
                case "forced":
                    if (!landingForce)
                        faults.Add($"{at}: placed past the test");
                    break;
                case "last resort":
                    if ((state.Now - arrival.Due).TotalHours < Cast.LastResortHours - 1e-6)
                        faults.Add($"{at}: the last resort before {Cast.LastResortHours} h");
                    if (cast.PortRefusal(state.Base(place.PortId), lookedIgnored: true) is string rear)
                        faults.Add($"{at}: the last resort's port refused it: {rear}");
                    // ((C7) Read apart from the cast: no ship of his within look range, no flight within a recon pass.)
                    if (His().FirstOrDefault(m => !(m is Flight { Unarmed: true })
                                                  && GeoPoint.DistanceNm(m.Position, state.Position(state.Base(place.PortId))) <= (m is Flight ? Invasions.ReconNm : Invasions.LookNm)) is Mover eye)
                        faults.Add($"{at}: the last resort in {place.PortId} with {eye.Name} looking");
                    break;
                default:
                    // ((P8, package R1) A crossing is made by the port test without the rhythm's day and quiet rules: Cast.MakeInPortRefusal.)
                    if ((arrival.Purpose == ArrivalPurpose.Crossing ? cast.MakeInPortRefusal(arrival.SideId, state.Base(place.PortId)) : cast.Refusal(arrival, place)) is string why)
                        faults.Add($"{at}: the test refuses it now: {why}");
                    break;
            }
            if (place.At is GeoPoint sea)
            {
                // (300 nm from every mover of his; on open water in its base's sea.)
                if (His().FirstOrDefault(m => GeoPoint.DistanceNm(m.Position, sea) < Cast.ArriveClearNm) is Mover near)
                    faults.Add($"{at}: at sea {GeoPoint.DistanceNm(near.Position, sea):0} nm from {near.Name}");
                NavGrid nav = sim.Orders.Nav;
                bool boat = arrival.Classes.Count > 0 && arrival.Classes.All(u => sim.Catalog.IsSubmarine(u));
                BaseDefinition from = state.Base(place.FromId);
                if (!nav.IsOpenWater(sea, boat ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM)
                    || from == null || !nav.SameSea(sea, Orders.Egress(nav, state.Position(from)) ?? state.Position(from)))
                    faults.Add($"{at}: at sea off water or out of {place.FromId}'s sea ({sea})");
                // ((An independent check, not Cast.Refusal again) Outside every circle his sensors looked at in the
                // last 12 h, read straight from his SideIntel.Looked. ((A fortnight would catch a regression of C2) The rule of C2
                // written out here again: a moving sensor's segment from where it was at the sample before (LookedAt.Was), and a surface group's
                // reach scaled up by its own size against the reference destroyer (cross-section to the 1/4), capped by LookedAt.MaxNm.))
                bool sub = arrival.Classes.Count > 0 && arrival.Classes.All(u => sim.Catalog.IsSubmarine(u));
                DateTime since = state.Now.AddHours(-Cast.LookedHours);
                double scale = sub ? 1 : Math.Max(1, Detection.SignatureOf(sim.Catalog, arrival.Classes).Rcs4 / TargetSignature.ReferenceShip.Rcs4);
                double Reach(LookedAt l)
                {
                    double r = sub ? l.SubNm : l.SurfaceNm;
                    return r <= 0 || scale <= 1 ? r : l.MaxNm > 0 ? Math.Max(r, Math.Min(r * scale, l.MaxNm)) : r * scale;
                }
                double Off(LookedAt l) => l.Was is GeoPoint was ? Cast.SegmentNm(sea, was, l.At) : GeoPoint.DistanceNm(l.At, sea);
                if (way != "forced" && state.IntelOf(player).Looked.FirstOrDefault(l => l.Until >= since && Reach(l) > 0 && Off(l) <= Reach(l)) is LookedAt looked)
                    faults.Add($"{at}: at sea {Off(looked):0} nm inside what he swept ({looked.Key}, reach {Reach(looked):0} nm, until {looked.Until:HH:mm})");
            }
            else if (way != "last resort" && state.Base(place.PortId) is BaseDefinition port
                     && His().FirstOrDefault(m => GeoPoint.DistanceNm(m.Position, state.Position(port)) < Cast.ArriveClearNm) is Mover watcher)
                faults.Add($"{at}: in {port.name} with {watcher.Name} {GeoPoint.DistanceNm(watcher.Position, state.Position(port)):0} nm off");
        };
        // ((Rework P4, D5) Package P4's counts and checks per game master side.)
        var p4 = new Dictionary<string, P4Tally>();
        cast.Leaving = group =>
        {
            if (p8s.TryGetValue(group.SideId, out P8Tally t8))
                t8.Leaving(sim, group);
            left++;
            foreach (P4Tally t in p4.Values)
                t.Left.Add(group.Id);
            // ((S7: Rhythm.Leave's removals broken down by the group's kind and by where it was) Its kind (Commander.KindOf, the
            // cast's own apart), and where: at sea, in a port within Rhythm.ReachNm of a group of his (at sea or in port: K1b), or in a
            // port farther off.)
            GeoPoint from = group.AtSea || !(state.Base(group.PortId) is BaseDefinition berth) ? group.Position : state.Position(berth);
            // ((Rhythm) "In reach of his" by the places Rhythm.Use reads (UseWorld: his groups at sea and his ports with
            // warships), and why "within reach" was no use for it by Use's own tests (Rhythm.ReachOf): needing port (AiTask.NeedsPort: fuel,
            // weapons, repairs), a kind the share never sends (Commander.ShareSends), the fuel round trip (Commander.Reaches), a beaten group
            // home (it leaves without the use's test), else other. A
            // port near only groups of his Use does not read (non-warship groups in port) apart. (A beaten group
            // is counted first, wherever it is: it leaves without Use's test, so Use's reasons would mislabel it.)
            string where;
            if (sim.AI.Memory(group.SideId).Rhythm.BeatenAt.ContainsKey(group.Id))
                where = $"beaten, left without the use's test ({(group.AtSea ? "at sea" : "in port")})";
            else if (group.AtSea)
                where = "at sea";
            else if (sim.AI.Rhythm.ReachOf(group.SideId, sim.AI.Memory(group.SideId), group) is string reach)
                where = $"port in reach of his ({(reach != "in reach" ? reach : "other")})";
            else if (state.TaskForces.Any(h => state.IsPlayerSide(h.SideId) && h.Convoy == null && h.Ships.Count > 0 && GeoPoint.DistanceNm(h.Position, from) <= Rhythm.ReachNm))
                where = "port near only non-warship groups of his in port (no point of his within reach)";
            else
                where = "port far from him";
            string what = $"{Commander.KindOf(state, sim.Catalog, group)}{(group.Ships.Any(h => h.CastAdded) ? " (cast)" : "")}, {where}";
            leavers[what] = leavers.TryGetValue(what, out int w) ? w + 1 : 1;
            SideIntel intel = state.IntelOf(player);
            string at = $"{state.Now:MM-dd HH:mm} {group.Name} left";
            if (intel.Contacts.ContainsKey(group.Id) || intel.Datums.ContainsKey(group.Id) || intel.Spotted.ContainsKey(group.Id))
                faults.Add($"{at}: he held it");
            if (group.AtSea && His().FirstOrDefault(m => GeoPoint.DistanceNm(m.Position, group.Position) < Cast.ClearNm) is Mover near)
                faults.Add($"{at}: {GeoPoint.DistanceNm(near.Position, group.Position):0} nm from {near.Name}");
            if (state.IsPlayerSide(group.SideId))
                faults.Add($"{at}: one of the player's side");
        };

        // His fleet to sea: every warship group of his in port sails some 250 nm out from its port, each on its own bearing.
        int sent = 0;
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == player && t.Convoy == null && !t.AtSea && t.Ships.Count > 0).OrderBy(t => t.Id).ToList())
        {
            GeoPoint home = t.Position;
            GeoPoint? target = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(home, (t.Id * 37 + i * 15) % 360, 250))
                .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
            if (target == null || sim.Orders.Sortie(t) != null)
                continue;
            if (sim.Orders.SetCourse(t, target.Value, append: false, enterPort: false) == null)
                sent++;
        }
        Assert.True(sent > 0, $"{id}: the player's fleet sent to sea ({sent})");

        // The enemy sides the game master runs for, their totals after the takeover.
        // ((P8, L) The tutorial's held side too: the game master's once lifted.)
        List<string> masters = state.Definition.sides.Select(s => s.id).Where(s => Cast.GameMasterSide(state, s) || Hold.Holds(state, s)).ToList();
        foreach (string s in masters)
        {
            p4[s] = new P4Tally();
            p5[s] = new P5Tally();
            p23[s] = new P23Tally();
            p6s[s] = new P6Tally(s);
            if (p6)
                p7s[s] = new P7Tally(s);
            if (p8)
                p8s[s] = new P8Tally(s);
        }
        if (p8)
            EnemyStyle.Turned = (side, style, what, key) =>
            {
                if (p8s.TryGetValue(side, out P8Tally t8))
                    t8.Turned(style, what, key);
            };
        if (p8)
            EnemyStyle.Refused = (side, style, what, key) =>
            {
                if (p8s.TryGetValue(side, out P8Tally t8))
                    t8.Refused(style, what, key);
            };
        if (p8)
        {
            EnemyStyle.OrderOnly = (side, style, what, key) =>
            {
                if (p8s.TryGetValue(side, out P8Tally t8))
                    t8.OrderOnly(style, what, key);
            };
            EnemyStyle.RaidTraded = (side, style, key, more) =>
            {
                if (p8s.TryGetValue(side, out P8Tally t8))
                    t8.RaidTraded(style, key, more);
            };
            EnemyStyle.Measured = (side, what, key) =>
            {
                if (p8s.TryGetValue(side, out P8Tally t8))
                    t8.Measured(what, key);
            };
        }
        int weatherRefusedAtStart = cast.WeatherRefused;
        // ((P8, L) The plan in which a style turned a choice, replayed from the world before it on two copies, the styles on and off: the same
        // number of arrivals, moves and distractions (EnemyStyleLongRunTests' comparison, here only where a turn happened).)
        string detail = null;
        (int Arrivals, int Moves, int Distractions) Replay(string json, DateTime when, string side, bool styles) => ReplayAll(json, when, side, styles).Counts;
        // ((T) With the attacks formed and the raids planned too (the strict look, shown only).)
        // ((T) And the groups sent at the player's task forces in that plan (new chases of his groups) and
        // the share committed in each region, rounded: Sends.)
        // ((The guard) And the arrivals' own groups sent at his task forces in the same plan (AtOnce): measured only.)
        // ((The trade) And the strength sent at his task forces (those groups and the plan's arrivals: Strength) and the share charged by region
        // (Share), in place of the groups compared one for one.)
        ((int Arrivals, int Moves, int Distractions) Counts, int Attacks, int Raids, string Sends, int AtOnce, double Strength, string Share) ReplayAll(string json, DateTime when, string side, bool styles)
        {
            CampaignState copy = CampaignSave.Read(json, state.Definition, out _, out string refused);
            Assert.True(copy != null, $"the plan's copy loaded ({refused})");
            var copySim = new CampaignSim(copy, GameMasterWorlds.Nav(id), sim.Catalog);
            copySim.Weather.Sample = sample;
            SideAiState a = copySim.AI.Memory(side);
            int arrivals = a.ArrivalsMade, moves = EnemyStyleTests.Moves(a), distractions = a.Distractions.Count, attacks = a.Rhythm.AttacksMade;
            var leanRaids = new Dictionary<string, DateTime>(a.Rhythm.LeanRaids);
            var arrivalsBefore = new HashSet<int>(a.Arrivals.Select(x => x.Id));
            var attacksBefore = new HashSet<int>(a.Rhythm.Attacks.Select(x => x.Id));
            var ambushesBefore = new HashSet<int>(a.Rhythm.Ambushes.Select(x => x.Id));
            var groupsBefore = new HashSet<int>(copy.TaskForces.Select(t => t.Id));
            var turned = EnemyStyle.Turned;
            var guardHook = EnemyStyle.Refused;
            var orderHook = EnemyStyle.OrderOnly;
            var raidHook = EnemyStyle.RaidTraded;
            var measureHook = EnemyStyle.Measured;
            var refusedHook = EnemyLandings.DistractionRefused;
            EnemyStyle.Turned = null;
            EnemyStyle.Refused = null;
            EnemyStyle.OrderOnly = null;
            EnemyStyle.RaidTraded = null;
            EnemyStyle.Measured = null;
            EnemyLandings.DistractionRefused = null;
            EnemyStyle.Enabled = styles;
            try
            {
                copy.Now = when;
                a.NextPlan = when;
                copySim.AI.Update();
            }
            finally
            {
                EnemyStyle.Enabled = true;
                EnemyStyle.Turned = turned;
                EnemyStyle.Refused = guardHook;
                EnemyStyle.OrderOnly = orderHook;
                EnemyStyle.RaidTraded = raidHook;
                EnemyStyle.Measured = measureHook;
                EnemyLandings.DistractionRefused = refusedHook;
            }
            // (What the plan made, for a fault's message: its arrivals, attacks and ambushes.)
            detail = $"styles {(styles ? "on" : "off")}: arrivals [{string.Join(", ", a.Arrivals.Where(x => !arrivalsBefore.Contains(x.Id)).Select(x => $"{x.Purpose} {x.TemplateId}{(x.AttackId != 0 ? " arm" : "")}{(x.WaitAt != null ? " waits" : "")} at {x.TargetId}"))}], "
                     + $"attacks [{string.Join(", ", a.Rhythm.Attacks.Where(x => !attacksBefore.Contains(x.Id)).Select(x => $"on {x.TaskForceId}"))}], "
                     + $"ambushes [{string.Join(", ", a.Rhythm.Ambushes.Where(x => !ambushesBefore.Contains(x.Id)).Select(x => $"on {x.TaskForceId} by group {x.GroupId} arrival {x.ArrivalId}"))}]";
            int raids = a.Rhythm.Attacks.Count(x => !attacksBefore.Contains(x.Id) && x.Raid)
                        + a.Rhythm.LeanRaids.Count(kv => !leanRaids.TryGetValue(kv.Key, out DateTime was) || was != kv.Value);
            // (Groups that were at sea or in port before the plan: an arrival's own group, placed and sent in the same plan, is counted as an
            // arrival, and whether it is sent at once depends on its kind and place, which a style may change.)
            List<InterceptTask> sentAt = a.Tasks.OfType<InterceptTask>().Where(t => t.Since == when && groupsBefore.Contains(t.MoverId)
                                                                                    && copy.TaskForces.Any(h => h.Id == t.TargetId && h.SideId == copy.PlayerSideId)).ToList();
            int sentAtHim = sentAt.Count;
            int atOnce = a.Tasks.OfType<InterceptTask>().Count(t => t.Since == when && !groupsBefore.Contains(t.MoverId)
                                                                    && copy.TaskForces.Any(h => h.Id == t.TargetId && h.SideId == copy.PlayerSideId));
            detail += $"; sent [{string.Join(", ", sentAt.Select(t => $"{t.MoverId} at {t.TargetId}{(t.WaitAt != null ? " waits" : "")}{(t.AttackId != 0 ? " arm" : "")} ({t.Why})"))}]";
            string share = string.Join(" ", a.Rhythm.Pace.Values.OrderBy(p => p.Region, StringComparer.Ordinal).Where(p => p.Committed > 1e-6).Select(p => $"{p.Region}:{p.Committed:0.0}"));
            string sends = $"{sentAtHim} groups sent at his task forces; share {share}";
            double strength = sentAt.Sum(t => copy.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce g ? Commander.StrengthOf(sim.Catalog, g) : 0)
                              + a.Arrivals.Where(x => !arrivalsBefore.Contains(x.Id)).Sum(x => copySim.AI.Cast.StrengthOf(x.Classes));
            return ((a.ArrivalsMade - arrivals, EnemyStyleTests.Moves(a) - moves, a.Distractions.Count - distractions), a.Rhythm.AttacksMade - attacks, raids, sends, atOnce, strength, share);
        }
        // ((P8, L) The tutorial: the held side's groups in port, its fronts held, its air tasks seen.)
        DateTime liftAt = state.Now.AddHours(liftAfterHours);
        bool lifted = false;
        var heldInPort = new HashSet<int>(state.TaskForces.Where(t => Hold.Holds(state, t.SideId) && !t.AtSea).Select(t => t.Id));
        var heldTasks = new HashSet<int>();
        List<string> heldFronts = state.Fronts.Fronts.Where(f => Hold.HoldsFront(state, f)).Select(f => f.Id).OrderBy(f => f, StringComparer.Ordinal).ToList();
        DateTime firstPeakAfterLift = default;
        // ((Package F) Why each distraction's place was not had, for the one master side (the hook names no side).)
        EnemyLandings.DistractionRefused = (kind, place, why) =>
        {
            if (masters.Count == 1)
            {
                Dictionary<string, int> r = p6s[masters[0]].Refused;
                string key = $"{kind} {place}: {why}";
                r[key] = r.TryGetValue(key, out int n) ? n + 1 : 1;
            }
        };
        sim.AI.Rhythm.PeakAttackSkipped = (side, why) =>
        {
            if (p4.TryGetValue(side, out P4Tally t))
                t.PeakSkipped.Add(why);
        };
        // ((A per-region "groups sent at him" tally) Each chase of a master side's group at a group of his,
        // counted once when first seen at a plan, by the region he was in, and how many of them by a group of a navy held to its home waters.)
        var sentAt = masters.ToDictionary(s => s, s => new SortedDictionary<string, (int All, int Held)>(StringComparer.Ordinal));
        // ((1.0.1, game master takeover, the extra rule) Of those, the chases by submarine groups and the shadows.)
        var boatChases = masters.ToDictionary(s => s, s => 0);
        var shadowChases = masters.ToDictionary(s => s, s => 0);
        var boatWhy = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var chasesSeen = new HashSet<int>();
        var ambushesSeen = masters.ToDictionary(s => s, s => new HashSet<int>());
        var attacksSeen = masters.ToDictionary(s => s, s => new HashSet<int>());
        // (Each master side's main naval bases at the start, for the end's count of what they keep.)
        Dictionary<string, string> mainAtStart = state.Definition.bases.Where(b => Rhythm.MainBase(state, b) && state.OwnerOf(b.id) is string o && masters.Contains(o))
            .ToDictionary(b => b.id, b => state.OwnerOf(b.id));
        // ((1.0.1, game master takeover, package 2: the before/after) Each master side's submarine groups at sea on his lanes (within the lanes'
        // corridor of a segment of his) summed over the steps, the lane raid boxes given (not a distraction's), and the lane raid arrivals decided.
        var laneBoats = masters.ToDictionary(s => s, s => 0L);
        int laneSteps = 0;
        var laneRaids = masters.ToDictionary(s => s, s => new HashSet<int>());
        var laneArrivals = masters.ToDictionary(s => s, s => new HashSet<int>());
        var lowest = masters.ToDictionary(s => s, s => double.MaxValue);
        var highest = masters.ToDictionary(s => s, s => 0.0);
        var through = masters.ToDictionary(s => s, s => default(DateTime));
        var groupsAtTakeover = masters.ToDictionary(s => s, s => -1);
        int Groups(string side) => state.TaskForces.Count(t => t.SideId == side && t.Convoy == null && t.Ships.Count > 0);
        // ((Rhythm: peaks can fizzle without anyone seeing it) Each side's peaks: planned, ended with arrivals of their own
        // placed or sent (Peak.Arrivals), ended with none (fizzled: its region empty of his by the due hour, or its share met by free groups).
        var peakNow = masters.ToDictionary(s => s, s => (Peak)null);
        var peaksPlanned = masters.ToDictionary(s => s, s => 0);
        var peaksWithArrivals = masters.ToDictionary(s => s, s => 0);
        var peaksWithout = masters.ToDictionary(s => s, s => 0);
        void TallyPeak(string side)
        {
            Peak p = sim.AI.Memory(side).Rhythm.Peak;
            if (p == peakNow[side])
                return;
            if (peakNow[side] is Peak ended)
            {
                if (ended.Arrivals > 0)
                    peaksWithArrivals[side]++;
                else
                    peaksWithout[side]++;
            }
            if (p != null)
                peaksPlanned[side]++;
            peakNow[side] = p;
        }

        DateTime end = state.Now.AddDays(days);
        var snapshots = new Dictionary<string, (string Json, DateTime When)>(StringComparer.Ordinal);
        while (state.Now < end)
        {
            // ((P8, L) The tutorial's lift, F7's row.)
            if (liftAfterHours > 0 && !lifted && state.Now >= liftAt)
            {
                lifted = true;
                Console.WriteLine($"    {state.Now:MM-dd HH:mm} F7: {ExerciseControl.LiftHold(state, sim.Fronts)}");
            }
            // ((P8, L; package C's harness limit) A minute a step while a game master's deck flight flies home.)
            bool homing = p8 && state.Flights.Any(f => f.CarrierHullId != 0 && f.Returning && !state.IsPlayerSide(f.SideId));
            DateTime stepTo = state.Now.AddMinutes(homing ? 1 : 10);
            snapshots.Clear();
            if (p8)
                foreach (string side in masters)
                {
                    SideAiState ai = sim.AI.Memory(side);
                    p8s[side].TurnsThisStep = 0;
                    p8s[side].RaidsTradedThisStep = 0;
                    if (ai.TakenOver && ai.NextPlan <= stepTo)
                        snapshots[side] = (CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id }), ai.NextPlan < state.Now ? state.Now : ai.NextPlan);
                }
            // ((1.0.1, game master takeover, package 1: the corridor check) His groups where the step's plan sees them: a step plans (AI.Update)
            // before it moves the groups (CampaignSim.StepTo), so the hold points are read against these places, not the step's end.)
            P4Tally.HisAtPlan = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId)).ToDictionary(t => t, t => (t.Position, t.PortId));
            sim.Advance(stepTo);
            // ((P6-P9 merge) His groups as the step left them, before its contact is fought: P8Tally's troop convoy check.)
            if (p8)
                foreach (string side in masters)
                    p8s[side].Advanced(state);
            laneSteps++;
            foreach (string side in masters)
            {
                SideAiState laneAi = sim.AI.Memory(side);
                laneBoats[side] += state.TaskForces.Count(t => t.SideId == side && t.AtSea && t.Convoy == null && t.Ships.Count > 0
                                                               && t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni))
                                                               && sim.Lanes?.Network.Nearest(player, t.Position, Lanes.CorridorNm) != null);
                laneRaids[side].UnionWith(laneAi.Tasks.OfType<LaneTask>().Where(l => l.Kind == Commander.LaneRaid && !l.Distraction).Select(l => l.Id));
                laneArrivals[side].UnionWith(laneAi.Arrivals.Where(a => a.Purpose.ToString() == "Lane").Select(a => a.Id));
            }
            foreach (string side in masters)
            {
                TallyPeak(side);
                if (sim.AI.Memory(side).TakenOver)
                    p4[side].Step(sim, side);
                p5[side].Step(sim, side);
                p6s[side].Step(sim, sim.AI.Memory(side).CastThrough != through[side]);
                if (p7s.TryGetValue(side, out P7Tally t7))
                    t7.Step(sim);
            }
            if (state.PendingEngagement is Engagement contact)
            {
                Deployment deployment = ContactDefaults.Preset(sim, contact);
                if (!ContactDefaults.Empty(deployment))
                {
                    foreach (string side in masters)
                        p4[side].Battle(sim, side, contact);
                    BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                    foreach (string side in masters)
                    {
                        p5[side].Contact(sim, side, contact, plan);
                        p6s[side].Contact(sim, contact, plan);
                        if (p8)
                            p8s[side].Contact(sim, plan);
                    }
                    AutoResolve.Outcome outcome = ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact));
                    ContactDefaults.Apply(sim, plan, outcome);
                    foreach (string side in masters)
                    {
                        p5[side].Fought(sim, side, contact, plan, outcome);
                        if (p8)
                            p8s[side].Fought(sim);
                    }
                    battles++;
                }
                else
                {
                    foreach (string side in masters)
                    {
                        p5[side].Contact(sim, side, contact, null);
                        p6s[side].Contact(sim, contact, null);
                    }
                    // ((Rework P6, F) Nothing of his to deploy against an enemy landing: left to the garrison, as the game's contact screen and
                    // the fast-forward do (Invasions.LeaveToGarrison), so that a battle ashore at his port is fought, not dropped.)
                    if (contact.Landing != null && !state.IsPlayerSide(contact.Landing.AttackerSideId))
                    {
                        sim.Invasions.LeaveToGarrison(contact);
                        battles++;
                    }
                }
                state.PendingEngagement = null;
            }
            state.PendingMerge = null;
            sim.Held = false;
            // ((P8, L) The new rules' peace offers declined, as the tutorial's tests do: the war goes on for the run.)
            if (p8 && state.WarWill.Offer != null)
                WarEnding.FightOn(state);
            if (p8)
                foreach (string side in masters)
                {
                    P8Tally t8 = p8s[side];
                    t8.Step(sim);
                    if (t8.TurnsThisStep == 0)
                        continue;
                    if (!snapshots.TryGetValue(side, out var snap))
                    {
                        t8.NotReplayed += t8.TurnsThisStep;
                        continue;
                    }
                    t8.Replayed++;
                    var onAll = ReplayAll(snap.Json, snap.When, side, styles: true);
                    string onDetail = detail;
                    var offAll = ReplayAll(snap.Json, snap.When, side, styles: false);
                    var on = onAll.Counts;
                    var off = offAll.Counts;
                    if (on == off && onAll.Attacks != offAll.Attacks)
                        t8.StrictApart++;
                    if (on == off && onAll.Raids != offAll.Raids)
                        t8.StrictRaids++;
                    t8.SentAtOnceOn += onAll.AtOnce;
                    t8.SentAtOnceOff += offAll.AtOnce;
                    // ((T) No style brings an air raid more, nor sends other groups at him or charges another share.)
                    if (EnemyStyle.ReplayMismatches > 0)
                    {
                        t8.Faults.Add($"{snap.When:MM-dd HH:mm} {side}: a styled draw made again did not repeat the compared one ({EnemyStyle.ReplayMismatches})");
                        EnemyStyle.ReplayMismatches = 0;
                    }
                    // ((The trade) FAULT "a style's turn was not a one-for-one trade": an arrival, special move or
                    // distraction more or fewer; the strength sent at his task forces outside the tolerance; another share charged; air raids
                    // that differ by other than what the trades that stood carried (one more or fewer each, never with nothing traded).)
                    string turns = $"(turns: {string.Join("; ", t8.LastTurns)}; {onDetail}; {detail})";
                    if (onAll.Raids - offAll.Raids != t8.RaidsTradedThisStep)
                        t8.Faults.Add($"{snap.When:MM-dd HH:mm} {side}: not a trade: {onAll.Raids} air raids against {offAll.Raids}, the trades carried {t8.RaidsTradedThisStep:+0;-0;0} {turns}");
                    if (!EnemyStyle.Move.AboutTheSameSize(offAll.Strength, onAll.Strength))
                        t8.Faults.Add($"{snap.When:MM-dd HH:mm} {side}: not a trade: strength sent at his task forces {onAll.Strength:0.0} against {offAll.Strength:0.0} {turns}");
                    if (onAll.Share != offAll.Share)
                        t8.Faults.Add($"{snap.When:MM-dd HH:mm} {side}: not a trade: share charged {onAll.Share} against {offAll.Share} {turns}");
                    if (on != off)
                        t8.Faults.Add($"{snap.When:MM-dd HH:mm} {side}: not a trade: {on.Arrivals} arrivals, {on.Moves} moves, {on.Distractions} distractions "
                                      + $"against {off.Arrivals}, {off.Moves}, {off.Distractions} with the styles off {turns}");
                }
            // ((P8, L) The tutorial's hold before the lift: no arrival (the placing hook), no group of the held side out of port, no air task but
            // the defence's (interceptions, fighter patrols, ferries), its fronts still held.)
            foreach (string side in masters.Where(s => Hold.Holds(state, s)))
            {
                foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == side && t.AtSea && heldInPort.Contains(t.Id)))
                    holdFaults.Add($"{state.Now:MM-dd HH:mm} held {t.Name} sailed");
                heldInPort.IntersectWith(state.TaskForces.Where(t => t.SideId == side && !t.AtSea).Select(t => t.Id));
                heldInPort.UnionWith(state.TaskForces.Where(t => t.SideId == side && !t.AtSea).Select(t => t.Id));
                foreach (AirMissionTask t in sim.AI.Memory(side).Tasks.OfType<AirMissionTask>())
                    if (heldTasks.Add(t.Id) && t.Mission != AirMission.Intercept && t.Mission != AirMission.Cap && t.Mission != AirMission.Ferry)
                        holdFaults.Add($"{state.Now:MM-dd HH:mm} held side's {t.Mission} task {t.Id}");
                List<string> held = state.Fronts.Fronts.Where(f => Hold.HoldsFront(state, f)).Select(f => f.Id).OrderBy(f => f, StringComparer.Ordinal).ToList();
                if (!held.SequenceEqual(heldFronts))
                    holdFaults.Add($"{state.Now:MM-dd HH:mm} the held fronts changed: {string.Join(", ", held)} (were {string.Join(", ", heldFronts)})");
            }
            if (lifted && firstPeakAfterLift == default)
                foreach (string side in masters)
                    if (sim.AI.Memory(side).Rhythm.Peak is Peak first)
                        firstPeakAfterLift = first.Due;
            foreach (string side in masters)
            {
                SideAiState ai = sim.AI.Memory(side);
                if (!ai.TakenOver || ai.CastThrough == through[side])
                    continue;
                // (A plan round of the side's ran in this step: its total read.)
                through[side] = ai.CastThrough;
                rounds++;
                p5[side].Plan(sim, side);
                // ((1.0.1, game master takeover, package 1) No task of a kind the game master's round lets go (Commander.RetiredKind) given at a
                // plan of a side it owns.)
                if (Rhythm.OwnsSide(state, side))
                    foreach (AiTask old in ai.Tasks.Where(t => t.Since >= state.Now.AddHours(-1) && Commander.RetiredKind(state, ai, t)))
                        faults.Add($"{state.Now:MM-dd HH:mm} {side}: a retired kind given: {old.Describe(state)}");
                foreach (InterceptTask chase in ai.Tasks.OfType<InterceptTask>().Where(c => !c.Homeward && chasesSeen.Add(c.Id)))
                    if (state.Mover(chase.TargetId) is TaskForce target && target.SideId == player && state.TaskForces.FirstOrDefault(t => t.Id == chase.MoverId) is TaskForce chaser)
                    {
                        string region = Rhythm.RegionKey(state, target.Position) ?? "none";
                        bool held = !HomeWaters.Superpower(Flags.OfTaskForce(state, sim.Catalog, chaser, chaser.Nation) ?? "US");
                        (int All, int Held) was = sentAt[side].TryGetValue(region, out var n) ? n : (0, 0);
                        sentAt[side][region] = (was.All + 1, was.Held + (held ? 1 : 0));
                        if (chaser.Ships.Count > 0 && chaser.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)))
                        {
                            boatChases[side]++;
                            string boatReason = $"{chase.Why}{(ai.Arrivals.Any(a => a.GroupId == chaser.Id) ? " (arrival)" : "")}{(chaser.Ships.Any(h => h.CastAdded) ? " (cast)" : "")}";
                            boatWhy[boatReason] = boatWhy.TryGetValue(boatReason, out int w) ? w + 1 : 1;
                        }
                        if (chase.Shadow)
                            shadowChases[side]++;
                    }
                // ((Rework P5, B7) His fleet kept sailing: a group of his at sea with no route a new course 250 nm on, the first bearing on open
                // water.)
                if (keepSailing)
                    foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == player && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && t.Route.Count == 0).OrderBy(t => t.Id).ToList())
                    {
                        GeoPoint from = t.Position;
                        GeoPoint? next = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(from, (t.Id * 37 + i * 15) % 360, 250))
                            .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
                        if (next != null)
                            sim.Orders.SetCourse(t, next.Value, append: false, enterPort: false);
                    }
                p4[side].Plan(sim, side, ambushesSeen[side], attacksSeen[side]);
                ambushesSeen[side].UnionWith(ai.Rhythm.Ambushes.Select(a => a.Id));
                attacksSeen[side].UnionWith(ai.Rhythm.Attacks.Select(a => a.Id));
                Dictionary<int, string> uses = sim.AI.Rhythm.UsesNow(side, ai), apart = sim.AI.Rhythm.UsesNow(side, ai, apartFromP4: true);
                foreach (var u in uses)
                {
                    if (u.Value == "no use" || apart[u.Key] != "no use")
                    {
                        apartSince.Remove(u.Key);
                        continue;
                    }
                    string kind = Rhythm.P4Task(ai, ai.TaskOf(u.Key)) ?? "its P4 arrival";
                    p4HeldPlans[kind] = p4HeldPlans.TryGetValue(kind, out int hn) ? hn + 1 : 1;
                    if (!apartSince.TryGetValue(u.Key, out DateTime since))
                        apartSince[u.Key] = state.Now;
                    else if ((state.Now - since).TotalHours >= Rhythm.Of(state).BackHours && !heldPast.ContainsKey(u.Key))
                        heldPast[u.Key] = kind;
                }
                if (groupsAtTakeover[side] < 0)
                    groupsAtTakeover[side] = Groups(side);
                double share = cast.SideStrength(side) / Math.Max(1, ai.TakeoverStrength);
                lowest[side] = Math.Min(lowest[side], share);
                highest[side] = Math.Max(highest[side], share);
            }
        }

        string summary = $"{id}, {days} days: {rounds} plan rounds, {placed} placed ({string.Join(", ", how.Select(h => $"{h.Key} {h.Value}"))}; "
                         + $"{string.Join(", ", why.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => $"{w.Key} {w.Value}"))}), {left} left, {battles} battles; "
                         + string.Join("; ", masters.Select(s => $"{s} taken over {(sim.AI.Memory(s).TakenOver ? $"{sim.AI.Memory(s).TakeoverAt:MM-dd HH:mm}" : "never")}, "
                                                               + $"groups {groupsAtTakeover[s]} at the takeover, {Groups(s)} at the end, "
                                                               + $"peaks {peaksPlanned[s]} planned ({peaksWithArrivals[s]} with arrivals, {peaksWithout[s]} without, "
                                                               + $"{(peakNow[s] != null ? 1 : 0)} still on), "
                                                               + $"total {(lowest[s] == double.MaxValue ? "-" : $"{lowest[s]:0.00}-{highest[s]:0.00}")} of the takeover's"))
                         + $"; {placed / days:0.0} placed and {left / days:0.0} left a day; {clock.Elapsed.TotalSeconds:0} s"
                         + "\n      left, by kind and where: " + string.Join(", ", leavers.OrderByDescending(l => l.Value).ThenBy(l => l.Key, StringComparer.Ordinal).Select(l => $"{l.Key} {l.Value}"))
                         + "\n      home stock placed while a box off that port was held past " + $"{Rhythm.HomeStockNm:0} nm: "
                         + string.Join(", ", homeWhileOut.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $"{h.Key} {h.Value}"))
                         // ((R5g) What the side's groups are doing at the end: at sea or in port, by
                         // task, the cast's own apart, and how many in port are within the rhythm's reach of a group of his at sea.)
                         + string.Concat(masters.Select(s => $"\n      {s} at the end: " + string.Join(", ", state.TaskForces
                               .Where(t => t.SideId == s && t.Convoy == null && t.Ships.Count > 0)
                               .GroupBy(t => $"{(t.AtSea ? "sea" : "port")} {sim.AI.Memory(s).TaskOf(t.Id)?.GetType().Name ?? "none"}{(t.Ships.Any(h => h.CastAdded) ? " (cast)" : "")}")
                               .OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"))
                               + $"; in port within {Rhythm.ReachNm:0} nm of his at sea: "
                               + state.TaskForces.Count(t => t.SideId == s && t.Convoy == null && !t.AtSea && t.Ships.Count > 0
                                                        && state.TaskForces.Any(h => h.SideId == player && h.AtSea && h.Ships.Count > 0 && GeoPoint.DistanceNm(h.Position, t.Position) <= Rhythm.ReachNm))
                               // ((R5g: which of SendToShare's filters holds them back) Those idle in
                               // port within reach, by the first reason the share would not send them: what they are (patrol craft,
                               // ballistic submarines, a lone ship: never sent by SendToShare), else whether every region of his within reach is met
                               // or quiet (the rule as written), else "sendable" (a gate: the region's top, the leash, CanReach, the pace).)
                               + "; idle in port within reach, why not sent: " + string.Join(", ", state.TaskForces
                                   .Where(t => t.SideId == s && t.Convoy == null && !t.AtSea && t.Ships.Count > 0 && sim.AI.Memory(s).TaskOf(t.Id) == null
                                               && state.TaskForces.Any(h => h.SideId == player && h.AtSea && h.Ships.Count > 0 && GeoPoint.DistanceNm(h.Position, t.Position) <= Rhythm.ReachNm))
                                   .GroupBy(t => Unsent(sim, s, t)).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"))
                               // (Why each group of the side has a use at the end, as Leave reads it (Rhythm.UsesNow), at sea or in
                               // port, and how many its bases keep at main naval bases (three each) and at the others (one).)
                               + "; use at the end: " + string.Join(", ", sim.AI.Rhythm.UsesNow(s, sim.AI.Memory(s))
                                   .GroupBy(u => $"{(state.TaskForces.First(t => t.Id == u.Key).AtSea ? "sea" : "port")} {u.Value}").OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"))
                               // ((Rhythm) What the floor counts (Rhythm.StockedNow: in port or within HomeStockNm), its main
                               // naval bases at the start, each starved or captured said.)
                               + $"; kept at its main naval bases (in port or within {Rhythm.HomeStockNm:0} nm): " + string.Join(", ", mainAtStart.Where(m => m.Value == s)
                                   .Select(m => state.OwnerOf(m.Key) != s ? $"{m.Key} captured"
                                       : $"{m.Key} {(sim.AI.Rhythm.StockedNow(s).TryGetValue(m.Key, out int n) ? n : 0)}{(Cast.Starved(state, state.Base(m.Key)) ? " starved" : "")}"))
                               + $"; resting {state.TaskForces.Count(t => t.SideId == s && Rhythm.Resting(state, sim.AI.Memory(s), t))}"
                               + "; idle in port by need of port: " + string.Join(", ", state.TaskForces
                                   .Where(t => t.SideId == s && t.Convoy == null && !t.AtSea && t.Ships.Count > 0 && sim.AI.Memory(s).TaskOf(t.Id) == null)
                                   .GroupBy(t => AiTask.NeedsPort(state, sim.Catalog, t) ?? "ready").OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}"))));
        summary += string.Concat(masters.Select(s => "\n      " + p4[s].Report(s)));
        summary += string.Concat(masters.Select(s => $"\n      ({difficulty}{(keepSailing ? ", his fleet kept sailing" : "")}) " + p5[s].Report(s, days)));
        summary += string.Concat(masters.Select(s => "\n      (chases) " + p23[s].Report(sim, s, days)));
        summary += string.Concat(masters.Select(s => $"\n      (package 2) {s}: submarine groups on his lanes {(double)laneBoats[s] / Math.Max(1, laneSteps):0.00} at a time on average; "
                                                     + $"lane raids {laneRaids[s].Count} ({laneRaids[s].Count / (days / 7):0.0} a week), {laneArrivals[s].Count} by arrival; "
                                                     + $"chases at him {sentAt[s].Values.Sum(v => v.All) / days:0.0} a day ({boatChases[s] / (double)days:0.0} by submarines, "
                                                     + $"{shadowChases[s] / (double)days:0.0} shadows); the submarines' by why: "
                                                     + string.Join(", ", boatWhy.Select(w => $"{w.Key} {w.Value}"))));
        // ((1.0.1, game master takeover, packages 3-6) The air the enemy's commander flew: raids at his groups, base and rail strikes (every AI side's
        // together: one commander).)
        summary += $"\n      (packages 3-6) air raids at his groups {sim.AI.Commander.RaidsLaunched / (double)days:0.0} a day, base and rail strikes {sim.AI.Commander.LandStrikesMade / (double)days:0.0} a day";
        summary += string.Concat(masters.Select(s => $"\n      (chases) {s}'s groups sent at him (chases), by his region: {sentAt[s].Values.Sum(v => v.All)} in all, "
                                                     + $"{sentAt[s].Values.Sum(v => v.Held)} of a smaller navy: "
                                                     + string.Join(", ", sentAt[s].OrderByDescending(r => r.Value.All).ThenBy(r => r.Key, StringComparer.Ordinal)
                                                                         .Select(r => $"{r.Key} {r.Value.All}{(r.Value.Held > 0 ? $" ({r.Value.Held})" : "")}"))));
        string Kinds(IEnumerable<string> kinds) => string.Join(", ", kinds.GroupBy(k => k).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}")) is string k && k.Length > 0 ? k : "none";
        summary += $"\n      P4's arrivals placed: {(p4Placed.Count == 0 ? "none" : string.Join(", ", p4Placed.Select(x => $"{x.Key} {x.Value}")))}"
                   + $"; group-plans whose only use was P4's: {(p4HeldPlans.Count == 0 ? "none" : string.Join(", ", p4HeldPlans.Select(x => $"{x.Key} {x.Value}")))}"
                   + $"; held by P4 past the Back hours with no other use: {heldPast.Count} ({Kinds(heldPast.Values)}), still there at the end "
                   + $"{heldPast.Count(h => state.TaskForces.Any(t => t.Id == h.Key && t.Ships.Count > 0))} ({Kinds(heldPast.Where(h => state.TaskForces.Any(t => t.Id == h.Key && t.Ships.Count > 0)).Select(h => h.Value))})";
        foreach (string s in masters)
        {
            faults.AddRange(p4[s].Faults);
            faults.AddRange(p23[s].Faults);
        }
        EnemyLandings.DistractionRefused = null;
        EnemyStyle.Turned = null;
        EnemyStyle.Refused = null;
        EnemyStyle.OrderOnly = null;
        EnemyStyle.RaidTraded = null;
        EnemyStyle.Measured = null;
        summary += string.Concat(masters.Select(s => $"\n      ({difficulty}) " + p6s[s].Report()));
        summary += string.Concat(p7s.Keys.Select(s => $"\n      ({difficulty}) " + p7s[s].Report()));
        if (p8)
        {
            summary += $"\n      ({difficulty}) P8 weather: sea places refused {cast.WeatherRefused - weatherRefusedAtStart}, sends held {sim.AI.Commander.StormSendsHeld}, "
                       + $"groups turned home {sim.AI.Commander.StormTurnedHome}, crossings held by a typhoon (plans) {sim.AI.Rhythm.CrossingStormHeld}; "
                       + $"crossings made {sim.AI.Rhythm.CrossingsMade}, their ports refused {sim.AI.Rhythm.CrossingPortsRefused}; "
                       + $"troop convoys made {sim.AI.TroopConvoys?.Made ?? 0}; "
                       + "enemy men by style at the end: " + string.Join(", ", (state.EnemyCommand == null ? new List<CommanderPerson>() : EnemyCommanders.Of(state).Staff.People)
                           .GroupBy(m => EnemyStyle.OfPerson(state, m)).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"));
            summary += string.Concat(masters.Select(s => $"\n      ({difficulty}) " + p8s[s].Report()));
        }
        // ((P8, L) The tutorial: after the lift, Easy, no landing or distraction, its first peak not before its floor.)
        if (liftAfterHours > 0)
        {
            Rhythm.Pace pace = Rhythm.Of(state), easy = Rhythm.Of(Difficulty.Easy);
            if (!lifted || pace.PeakFactor != easy.PeakFactor || pace.Low != easy.Low || pace.High != easy.High || pace.BackHours != easy.BackHours)
                holdFaults.Add($"not on Easy after the lift (lifted {lifted})");
            foreach (string s in masters)
            {
                SideAiState ai = sim.AI.Memory(s);
                if (ai.Landings.Count + ai.Distractions.Count > 0)
                    holdFaults.Add($"{s}: {ai.Landings.Count} landings and {ai.Distractions.Count} distractions after the lift");
                if (firstPeakAfterLift != default && ai.TakeoverAt != default && firstPeakAfterLift < ai.TakeoverAt.Date.AddDays(Rhythm.FirstPeakDay - 1))
                    holdFaults.Add($"{s}: first peak due {firstPeakAfterLift:MM-dd HH:mm}, before day {Rhythm.FirstPeakDay} from the takeover {ai.TakeoverAt:MM-dd HH:mm}");
            }
            summary += $"\n      the tutorial: lifted {liftAt:MM-dd HH:mm}, first peak after it due {(firstPeakAfterLift == default ? "none" : firstPeakAfterLift.ToString("MM-dd HH:mm"))}, "
                       + $"held side's air tasks before the lift {heldTasks.Count}, hold faults {holdFaults.Count}";
        }
        // ((Rework P5, B7) The kept-sailing runs are P5's: the other packages' faults their scripted player meets are shown, not asserted (their
        // own runs, with their own player, assert them).) ((P6, F) The enemy's war's run asserts P6's own, the rest shown.) ((P8, L) P8's run
        // asserts P8's own and the tutorial's hold, the rest (P6's too) shown.)
        if (keepSailing)
        {
            if (p6 || p8)
                foreach (string s in masters)
                    faults.AddRange(p5[s].Faults);
            if (p8)
                foreach (string s in masters)
                    faults.AddRange(p6s[s].AllFaults());
            if (faults.Count > 0)
                Console.WriteLine($"    (not {(p8 ? "P8" : p6 ? "P6" : "P5")}'s, shown only: {faults.Count}: {string.Join(" | ", faults.Take(10))})");
            faults.Clear();
        }
        foreach (string s in masters)
            faults.AddRange(p8 ? p8s[s].Faults : p6 ? p6s[s].AllFaults() : p5[s].Faults);
        foreach (P7Tally t7 in p7s.Values)
            faults.AddRange(t7.Faults);
        faults.AddRange(holdFaults);
        if (!p6 && !keepSailing)
            foreach (string s in masters)
                faults.AddRange(p6s[s].AllFaults());
        Console.WriteLine("    " + summary);
        Assert.True(faults.Count == 0, $"{summary}\n{string.Join("\n", faults.Take(20))}");
        foreach (string side in masters)
            Assert.True(sim.AI.Memory(side).TakenOver, $"{id}: {side} taken over within {days} days ({summary})");
    }
}
