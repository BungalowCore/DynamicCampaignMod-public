using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package T: "PROVE that no share, chance, strength, top, warning share or count changes: a long seeded comparison with styles on
// and off must give the same NUMBER of arrivals, attacks, ambushes, raids and distractions (only their kinds differ)") A seeded game of East Asia
// (red taken over, blue's fleet at sea, every contact fought out) run for DCM_LONGRUN_DAYS (2 by default); at EVERY plan of red's the world is
// copied (a save and load) and the plan run on each copy with the styles off and with every red admiral Bold, Careful and a Submariner.
// ((The trade) FAULT, collected and asserted 0 at the end, "a style's turn was not a one-for-one trade": another number of
// arrivals, special moves (timed attacks formed plus plain ambushes set: one counted as the other) or distractions than the plan without the
// style; the strength of the enemy groups sent at his task forces in the plan (the share's sends and the arrivals made) outside
// EnemyStyle.TradeTolerance of it; another share charged in a region; air raids that differ by other than what the trades that stood carried
// (EnemyStyle.RaidTraded: one more or fewer each, never with nothing traded). The answers to his last move are printed, not asserted. Both
// copies start from the same world, so the comparison is exact; the real game goes on with the styles as drawn. DCM_LONGRUN=1 only.
// Measured and printed: the turns that stood by kind (visible trades), order only (EnemyStyle.OrderOnly), refused; the raids traded more and
// fewer; the enemy groups and ships each distraction a copy decided puts to sea over the days after it (that copy run on, the same styles);
// the arrivals' own groups sent at his task forces in the plan that placed them; the timed attack rolls that fired, by what came of them (too
// few arms, formed with or without a point ahead to wait at: EnemyStyle.Measured), so the reason a careful or a bold admiral rarely shows can
// be read from the run itself.
internal static class EnemyStyleLongRunTests
{
    private const string Red = "red";

    private readonly struct Tally
    {
        public readonly int Arrivals, Moves, Answers, Distractions, Attacks, Ambushes;

        public Tally(SideAiState ai, int answers)
        {
            Arrivals = ai.ArrivalsMade;
            Attacks = ai.Rhythm.AttacksMade;
            Ambushes = ai.Rhythm.AmbushesMade;
            // (An attack's submarine arm is an Ambush record too: the plain ambushes and the attacks, EnemyStyleTests.Moves.)
            Moves = EnemyStyleTests.Moves(ai);
            Answers = answers;
            Distractions = ai.Distractions.Count;
        }

        public string Count => $"{Arrivals} arrivals, {Moves} moves ({Attacks} attacks + {Ambushes} ambushes), {Answers} answers, {Distractions} distractions";
        public bool SameCount(Tally o) => Arrivals == o.Arrivals && Moves == o.Moves && Answers == o.Answers && Distractions == o.Distractions;
    }

    private sealed class Run
    {
        public Tally Before, After;
        public int Raids, AtOnce, RaidsTraded, RaidsMore, RaidsFewer;
        public double Strength;
        public string Share;
        public CampaignSim Sim;
        public readonly List<EnemyLanding> NewDistractions = new List<EnemyLanding>();
        // (The turns told on this copy: key -> what; the turns told as order only; the turns refused.)
        public readonly Dictionary<string, string> Turns = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> OrderOnly = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, string> Refused = new Dictionary<string, string>(StringComparer.Ordinal);
        // ((The trade) The timed attack rolls that fired on this copy: key -> what came of them (EnemyStyle.Measured).)
        public readonly Dictionary<string, string> Measured = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    // The plan on a copy of `state` at `when`, its styles off (None with Enabled false) or every red admiral of `style`: what the plan made.
    private static Run Plan(CampaignState state, IUnitCatalog catalog, DateTime when, EnemyStyle.Kind? style)
    {
        string json = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id });
        CampaignState copy = CampaignSave.Read(json, state.Definition, out _, out _);
        var sim = new CampaignSim(copy, GameMasterWorlds.Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        if (style is EnemyStyle.Kind s)
            foreach (CommanderPerson man in EnemyCommanders.Of(copy).Staff.People)
                EnemyStyleTests.Only(man, EnemyStyleTests.TraitOf(s));
        SideAiState ai = sim.AI.Memory(Red);
        var run = new Run { Sim = sim, Before = new Tally(ai, 0) };
        int raidsBefore = ai.Rhythm.LeanRaids.Count, lastBefore = ai.Rhythm.LastMove.Count, distractionsBefore = ai.Distractions.Count;
        var leanBefore = new Dictionary<string, DateTime>(ai.Rhythm.LeanRaids);
        var attacksBefore = new HashSet<int>(ai.Rhythm.Attacks.Select(a => a.Id));
        var groupsBefore = new HashSet<int>(copy.TaskForces.Select(t => t.Id));
        EnemyStyle.Enabled = style != null;
        EnemyStyle.Turned = (side, st, what, key) =>
        {
            if (side == Red)
                run.Turns[key] = $"{st}: {what}";
        };
        EnemyStyle.OrderOnly = (side, st, what, key) =>
        {
            if (side == Red)
                run.OrderOnly[key] = $"{st}: {what}";
        };
        EnemyStyle.Refused = (side, st, what, key) =>
        {
            if (side == Red)
                run.Refused[key] = $"{st}: {what}";
        };
        EnemyStyle.RaidTraded = (side, st, key, more) =>
        {
            if (side != Red)
                return;
            run.RaidsTraded += more;
            if (more > 0)
                run.RaidsMore += more;
            else
                run.RaidsFewer -= more;
        };
        EnemyStyle.Measured = (side, what, key) =>
        {
            if (side == Red)
                run.Measured[key] = what;
        };
        try
        {
            copy.Now = when;
            ai.NextPlan = when;
            sim.AI.Update();
        }
        finally
        {
            EnemyStyle.Enabled = true;
            EnemyStyle.Turned = null;
            EnemyStyle.OrderOnly = null;
            EnemyStyle.Refused = null;
            EnemyStyle.RaidTraded = null;
            EnemyStyle.Measured = null;
        }
        // ((The trade) The strength sent at his task forces in the plan: the groups that existed before it given a chase or a wait at one of
        // them, and the arrivals the plan made (their classes, the cast's measure); and the share charged in each region.)
        run.Strength = ai.Tasks.OfType<InterceptTask>().Where(t => t.Since == when && groupsBefore.Contains(t.MoverId)
                                                                  && copy.TaskForces.Any(h => h.Id == t.TargetId && h.SideId == copy.PlayerSideId))
                           .Sum(t => copy.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce g ? Commander.StrengthOf(catalog, g) : 0)
                       + ai.Arrivals.Where(a => a.Decided == when).Sum(a => sim.AI.Cast.StrengthOf(a.Classes));
        run.Share = string.Join(" ", ai.Rhythm.Pace.Values.OrderBy(p => p.Region, StringComparer.Ordinal).Where(p => p.Committed > 1e-6).Select(p => $"{p.Region}:{p.Committed:0.0}"));
        // (An answer to his last move is struck off when sent: raid or boat, one answer.)
        int answers = Math.Max(0, lastBefore - ai.Rhythm.LastMove.Count) + Math.Max(0, ai.Rhythm.LeanRaids.Count - raidsBefore);
        run.After = new Tally(ai, answers);
        // (The air raids the plan granted: the lean's of the day newly written, and each new attack's.)
        run.Raids = ai.Rhythm.LeanRaids.Count(kv => !leanBefore.TryGetValue(kv.Key, out DateTime was) || was != kv.Value)
                    + ai.Rhythm.Attacks.Count(a => !attacksBefore.Contains(a.Id) && a.Raid);
        run.AtOnce = ai.Tasks.OfType<InterceptTask>().Count(t => t.Since == when && !groupsBefore.Contains(t.MoverId)
                                                                && copy.TaskForces.Any(h => h.Id == t.TargetId && h.SideId == copy.PlayerSideId));
        run.NewDistractions.AddRange(ai.Distractions.Skip(distractionsBefore));
        return run;
    }

    // ((The guard: a Bold small landing against a feint) `d`, decided on `run`'s copy: that copy run on (its styles as
    // set; contacts left unfought) until a day after it shows itself (5 days at most), the enemy groups of it seen at sea and their most ships.
    private static (int Groups, int Ships) Follow(Run run, EnemyLanding d, bool styles)
    {
        CampaignSim sim = run.Sim;
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory(Red);
        var seen = new Dictionary<int, int>();
        DateTime until = (d.ShowAt != default && d.ShowAt > state.Now ? d.ShowAt : state.Now).AddHours(24);
        if (until > state.Now.AddDays(5))
            until = state.Now.AddDays(5);
        EnemyStyle.Enabled = styles;
        try
        {
            while (state.Now < until)
            {
                sim.Advance(state.Now.AddMinutes(10));
                state.PendingEngagement = null;
                state.PendingMerge = null;
                sim.Held = false;
                var ids = new HashSet<int>(d.GroupIds);
                if (d.GroupId != 0)
                    ids.Add(d.GroupId);
                foreach (Arrival a in ai.Arrivals.Where(a => d.ArrivalIds.Contains(a.Id) && a.GroupId != 0))
                    ids.Add(a.GroupId);
                foreach (int id in ids)
                    if (state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce g && g.AtSea)
                        seen[id] = Math.Max(seen.TryGetValue(id, out int n) ? n : 0, g.Ships.Count);
            }
        }
        finally
        {
            EnemyStyle.Enabled = true;
        }
        return (seen.Count, seen.Values.Sum());
    }

    public static void StylesNeverChangeHowManyMovesAreMade()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        double days = double.TryParse(Environment.GetEnvironmentVariable("DCM_LONGRUN_DAYS"), out double d) && d > 0 ? d : 2;
        const string id = "east_asia_1985";
        CampaignSim sim = GameMasterWorlds.Start(id, "blue", gameLike: true);
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = state.Now;
        red.TakeoverStrength = sim.AI.Cast.SideStrength(Red);
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && !t.AtSea && t.Ships.Count > 0).OrderBy(t => t.Id).ToList())
        {
            GeoPoint home = t.Position;
            GeoPoint? target = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(home, (t.Id * 37 + i * 15) % 360, 250))
                .Where(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Cast<GeoPoint?>().FirstOrDefault();
            if (target != null && sim.Orders.Sortie(t) == null)
                sim.Orders.SetCourse(t, target.Value, append: false, enterPort: false);
        }
        EnemyCommanders.Sync(state, sim.Catalog);
        var totals = new Dictionary<string, (int Arrivals, int Moves, int Attacks, int Ambushes, int Answers, int Distractions)>();
        var raidTotals = new Dictionary<string, int>();
        var atOnceTotals = new Dictionary<string, int>();
        var visible = new Dictionary<string, Dictionary<string, int>>();
        var orderOnly = new Dictionary<string, int>();
        var refused = new Dictionary<string, int>();
        var measures = new Dictionary<string, Dictionary<string, int>>();
        var raidsMore = new Dictionary<string, int>();
        var raidsFewer = new Dictionary<string, int>();
        var faults = new List<string>();
        var distractionLines = new List<string>();
        int plans = 0;
        void Add(Dictionary<string, int> into, string key, int n) => into[key] = (into.TryGetValue(key, out int was) ? was : 0) + n;
        DateTime end = state.Now.AddDays(days);
        while (state.Now < end)
        {
            DateTime next = state.Now.AddMinutes(10);
            if (red.NextPlan <= next)
            {
                DateTime when = red.NextPlan < state.Now ? state.Now : red.NextPlan;
                plans++;
                Run off = Plan(state, sim.Catalog, when, null);
                var runs = new Dictionary<EnemyStyle.Kind, Run>();
                foreach (EnemyStyle.Kind style in new[] { EnemyStyle.Kind.None, EnemyStyle.Kind.Bold, EnemyStyle.Kind.Careful, EnemyStyle.Kind.Submariner })
                {
                    Run on = style == EnemyStyle.Kind.None ? off : Plan(state, sim.Catalog, when, style);
                    runs[style] = on;
                    string key = style.ToString();
                    Add(raidTotals, key, on.Raids);
                    Add(atOnceTotals, key, on.AtOnce);
                    Add(raidsMore, key, on.RaidsMore);
                    Add(raidsFewer, key, on.RaidsFewer);
                    int Delta(Func<Tally, int> f) => f(on.After) - f(on.Before);
                    int OffDelta(Func<Tally, int> f) => f(off.After) - f(off.Before);
                    // ((The trade) A style's turn that was not a one-for-one trade.)
                    string what = $"{when:MM-dd HH:mm} {style} (turns: {string.Join("; ", on.Turns.Values)})";
                    if (Delta(t => t.Arrivals) != OffDelta(t => t.Arrivals) || Delta(t => t.Moves) != OffDelta(t => t.Moves) || Delta(t => t.Distractions) != OffDelta(t => t.Distractions))
                        faults.Add($"{what}: {Delta(t => t.Arrivals)} arrivals, {Delta(t => t.Moves)} moves, {Delta(t => t.Distractions)} distractions "
                                   + $"against {OffDelta(t => t.Arrivals)}, {OffDelta(t => t.Moves)}, {OffDelta(t => t.Distractions)} with the styles off");
                    if (!EnemyStyle.Move.AboutTheSameSize(off.Strength, on.Strength))
                        faults.Add($"{what}: strength sent at him {on.Strength:0.0} against {off.Strength:0.0}");
                    if (on.Share != off.Share)
                        faults.Add($"{what}: share charged {on.Share} against {off.Share}");
                    if (on.Raids - off.Raids != on.RaidsTraded)
                        faults.Add($"{what}: {on.Raids} air raids against {off.Raids}, the trades carried {on.RaidsTraded:+0;-0;0}");
                    totals.TryGetValue(key, out var sum);
                    totals[key] = (sum.Arrivals + Delta(t => t.Arrivals), sum.Moves + Delta(t => t.Moves), sum.Attacks + Delta(t => t.Attacks), sum.Ambushes + Delta(t => t.Ambushes),
                                   sum.Answers + on.After.Answers, sum.Distractions + Delta(t => t.Distractions));
                    if (!visible.ContainsKey(key))
                        visible[key] = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var turn in on.Turns)
                        Add(visible[key], turn.Value, 1);
                    Add(orderOnly, key, on.OrderOnly.Count);
                    Add(refused, key, on.Refused.Count);
                    if (!measures.ContainsKey(key))
                        measures[key] = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (string m in on.Measured.Values)
                        Add(measures[key], m, 1);
                }
                // (A distraction decided at this plan: each copy's run on, the groups and ships it puts to sea.)
                if (runs.Values.Any(r => r.NewDistractions.Count > 0))
                {
                    var line = new List<string>();
                    foreach (var r in runs)
                        foreach (EnemyLanding dist in r.Value.NewDistractions)
                        {
                            var (groups, ships) = Follow(r.Value, dist, styles: r.Key != EnemyStyle.Kind.None);
                            line.Add($"{r.Key} {dist.Kind}: {groups} groups, {ships} ships");
                        }
                    distractionLines.Add($"{when:MM-dd HH:mm} " + string.Join("; ", line));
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
        }
        foreach (var t in totals)
        {
            string shown = visible.TryGetValue(t.Key, out var v) && v.Count > 0 ? string.Join(", ", v.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}")) : "none";
            int Of(Dictionary<string, int> d) => d.TryGetValue(t.Key, out int n) ? n : 0;
            Console.WriteLine($"    {t.Key}: {plans} plans, {t.Value.Arrivals} arrivals, {t.Value.Moves} moves ({t.Value.Attacks} attacks + {t.Value.Ambushes} ambushes), {t.Value.Answers} answers, "
                              + $"{raidTotals[t.Key]} air raids (traded: {Of(raidsMore)} more, {Of(raidsFewer)} fewer), {t.Value.Distractions} distractions, "
                              + $"{atOnceTotals[t.Key]} arrivals sent at once in their own plan; trades that stood {(v == null ? 0 : v.Values.Sum())} ({shown}), "
                              + $"order only {Of(orderOnly)}, refused {Of(refused)}");
            // ((The trade) Why a careful or a bold admiral rarely shows: what came of the attack rolls that fired.)
            Dictionary<string, int> m = measures.TryGetValue(t.Key, out var mm) ? mm : new Dictionary<string, int>();
            int M(string what) => m.TryGetValue(what, out int n) ? n : 0;
            Console.WriteLine($"      {t.Key}: attack rolls that fired {m.Values.Sum()}: too few arms (no attack) {M(EnemyStyle.AttackRolledFewArms)}, "
                              + $"the raid to be had but the arrival no arm {M(EnemyStyle.AttackRolledNoArm)}, formed with a point ahead to wait at {M(EnemyStyle.AttackFormedWaitAhead)}, formed with none {M(EnemyStyle.AttackFormedNoWaitAhead)}");
        }
        foreach (string line in distractionLines)
            Console.WriteLine($"    distraction {line}");
        foreach (string fault in faults)
            Console.WriteLine($"    FAULT {fault}");
        Assert.True(plans > 0 && totals["None"].Arrivals > 0, $"(red planned and drew arrivals: {plans} plans)");
        Assert.True(faults.Count == 0, $"{faults.Count} style turns were not a one-for-one trade: {string.Join(" | ", faults.Take(5))}");
    }
}
