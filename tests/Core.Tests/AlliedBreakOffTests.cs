using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, A5: each group for itself; any
// allied group that is losing breaks off toward its own air cover and goes home damaged instead of dying) In an auto-resolved battle a group of
// his side run by an AI commander (BattleUnit.OwnCount) breaks off on its own losses (WeaponExchange.GroupBreaks: HeavyLossShare of its own
// warships' value), the others of its side fighting on; "outmatched" stays the side's count; his own groups and the enemy as before.
//
// The scene (Theatre Commander, the fixture's catalogue, the red commander asleep): south of Honshu, his DESRON 15 (under his direct control),
// Escort Flotilla 2 cut to its first two ships (Haruna, Tachikaze) 5 nm east and Escort Flotilla 3 (three ships) 5 nm north, both on Automatic;
// the Frunze and Minsk Groups 60 nm east. Each battle is fought with WeaponExchange.EachGroupForItself on, then off (the battle as before A5).
internal static class AlliedBreakOffTests
{
    private static readonly GeoPoint Sea = new GeoPoint(30.0, 140.0);
    private const double EnemyNm = 60;

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static void Put(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        if (!t.AtSea)
            sim.Orders.Sortie(t);
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    internal sealed class Fight
    {
        public CampaignSim Sim;
        public TaskForce His, A, B;
        public List<TaskForce> Enemy;
        public BattlePlan Plan;
        public AutoResolve.Outcome Outcome;

        public List<BattleUnit> Units(TaskForce t) => Plan.Units.Where(u => u.TaskForce == t).ToList();

        // The band (0 the first fought) a unit's BrokeOff event was logged in, and its share (1 with its side or group, 0 alone); -1: none.
        public (int Band, double Share) Off(BattleUnit u)
        {
            int id = Outcome.Log.Units.FindIndex(x => x.Tag == u.Tag);
            LogEvent e = Outcome.Log.Events.FirstOrDefault(x => x.Unit == id && x.Kind == LogEventKind.BrokeOff);
            return e == null ? (-1, 0) : (Outcome.Log.Bands.IndexOf(e.Band), e.Share);
        }

        public bool Sunk(BattleUnit u) => Outcome.Destroyed.Contains(u.Tag);

        public string Fate(TaskForce t) => string.Join(", ", Units(t).Select(u =>
        {
            var (band, share) = Off(u);
            string name = Sim.Catalog.DisplayName(u.UnitIni);
            string state = Sunk(u) ? "sunk" : Outcome.Damage.TryGetValue(u.Tag, out double d) && d > 0 ? $"{d:P0} damaged" : "unhurt";
            return $"{name} {state}{(band >= 0 ? $", left after band {band + 1}{(share >= 1 ? " with its group" : " alone")}" : Sunk(u) ? "" : ", fought on")}";
        }));

        public string Print() => $"his DESRON 15 [{Fate(His)}]; Escort Flotilla 2 [{Fate(A)}]; Escort Flotilla 3 [{Fate(B)}]; red [{string.Join(" | ", Enemy.Select(Fate))}]; "
                                 + $"groups broke off: {(Outcome.Log.GroupsBrokeOff.Count == 0 ? "none" : string.Join(", ", Outcome.Log.GroupsBrokeOff.Select(g => $"{Sim.State.TaskForces.First(t => t.Id == g.Key).Name} ({g.Value})")))}; "
                                 + $"{Outcome.Log.Bands.Count} bands";
    }

    // The scene, fought with `seed`, the rule on or off; `allied` false: both escort flotillas under his direct control (a battle of his own
    // groups only).
    internal static Fight Fought(int seed, bool on, bool allied = true)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        CommandTree tree = sim.State.Command;
        TaskForce his = Group(sim, "DESRON 15"), a = Group(sim, "Escort Flotilla 2"), b = Group(sim, "Escort Flotilla 3");
        a.Ships.RemoveRange(2, a.Ships.Count - 2);
        Put(sim, his, Sea);
        Put(sim, a, GeoPoint.Offset(Sea, 90, 5));
        Put(sim, b, GeoPoint.Offset(Sea, 0, 5));
        var enemy = new List<TaskForce> { Group(sim, "Frunze Group"), Group(sim, "Minsk Group") };
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && !enemy.Contains(t));
        Put(sim, enemy[0], GeoPoint.Offset(Sea, 90, EnemyNm));
        Put(sim, enemy[1], GeoPoint.Offset(Sea, 100, EnemyNm));
        if (allied)
        {
            tree.Set(tree.NodeOf(a.Id), Automation.Automatic);
            tree.Set(tree.NodeOf(b.Id), Automation.Automatic);
        }
        tree.Sync(sim.State);
        var e = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Offset(Sea, 90, EnemyNm / 2), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        e.Contacts.Add(his);
        e.Contacts.Add(enemy[0]);
        sim.State.PendingEngagement = e;
        BattlePlan plan = ContactDefaults.Plan(sim, e, ContactDefaults.Preset(sim, e));
        WeaponExchange.EachGroupForItself = on;
        try
        {
            return new Fight { Sim = sim, His = his, A = a, B = b, Enemy = enemy, Plan = plan, Outcome = ContactDefaults.FightAsIs(sim, plan, seed) };
        }
        finally
        {
            WeaponExchange.EachGroupForItself = true;
        }
    }

    // The battle applied to the campaign, as the contact screen's Auto-resolve does.
    private static void Applied(Fight f)
    {
        ContactDefaults.Apply(f.Sim, f.Plan, f.Outcome);
        if (f.Sim.State.PendingEngagement != null)
            f.Sim.Battles.Part(f.Sim.State.PendingEngagement);
        f.Sim.State.PendingEngagement = null;
    }

    // The seed of the typical case (found by the 30-seed survey, TheSurvey): Haruna sunk in the first band, Escort Flotilla 2 at 0.4 of its own
    // value lost; its side still fights.
    private const int Typical = 4;

    // (The brief: "an allied AI group that has lost 0.4 of its own value leaves while a second allied group and one of his own fight on"; "with
    // the rule off the same battle ends with the group sunk or fighting to the side-wide threshold") Rule on: Haruna sunk, Tachikaze leaves after
    // the first band with its group (share 1), Escort Flotilla 2 recorded as broken off "after heavy losses"; his DESRON 15 and Escort Flotilla 3
    // break off nothing (no unit of theirs leaves with its group). Rule off (the battle as before): Tachikaze does not leave with her group after
    // the first band (she fights on, and is hit and leaves alone, or is sunk, or fights to the end). Fails with the rule switched off: Tachikaze has
    // no break-off with her group.
    public static void AGroupThatHasLostItsOwnShareBreaksOffAloneTheOthersFightOn()
    {
        Fight on = Fought(Typical, true), off = Fought(Typical, false);
        Console.WriteLine($"    rule on:  {on.Print()}");
        Console.WriteLine($"    rule off: {off.Print()}");
        BattleUnit haruna = on.Units(on.A)[0], tachikaze = on.Units(on.A)[1];
        Assert.True(on.Sunk(haruna) && !on.Sunk(tachikaze) && on.Off(tachikaze) == (0, 1), $"rule on: Haruna sunk, Tachikaze leaves with her group after the first band ({on.Fate(on.A)})");
        Assert.True(on.Outcome.Log.GroupsBrokeOff.TryGetValue(on.A.Id, out string why) && why == WeaponExchange.LossesWhy, $"recorded as after heavy losses ({why})");
        Assert.True(on.Units(on.His).Concat(on.Units(on.B)).All(u => on.Off(u).Share < 1), $"his group and the other allied group fight on ({on.Fate(on.His)}; {on.Fate(on.B)})");
        BattleUnit offTachikaze = off.Units(off.A)[1];
        Assert.True(off.Off(offTachikaze) != (0, 1) && !off.Outcome.Log.GroupsBrokeOff.ContainsKey(off.A.Id), $"rule off: she stays in the fight ({off.Fate(off.A)})");
    }

    // (The brief: "his own group in the same battle behaves exactly as before") Over 30 seeds, rule on: whenever a unit of his DESRON 15 leaves
    // with its group, the whole side broke off in that battle (no blue warship afloat stayed in the fight to the end: never by DESRON 15's own
    // losses); and at least one battle where DESRON 15 lost 0.4 or more of its own value and still fought on while an allied group left on its
    // own count (a group of his is never sent home by its own count). The allied groups are the only ones marked (BattleUnit.OwnCount).
    public static void HisOwnGroupBreaksOffOnlyWithItsSide()
    {
        int foughtOn = 0;
        for (int seed = 1; seed <= 30; seed++)
        {
            Fight f = Fought(seed, true);
            Assert.True(f.Units(f.His).All(u => !u.OwnCount) && f.Units(f.A).Concat(f.Units(f.B)).All(u => u.OwnCount)
                        && f.Plan.Units.Where(u => u.SideId == "red").All(u => !u.OwnCount), "(only the allied groups marked)");
            bool hisLeft = f.Units(f.His).Any(u => f.Off(u).Share >= 1);
            // (His side broke off: no blue warship afloat stayed in the fight to the end.)
            bool sideLeft = f.Plan.Units.Where(u => u.SideId == "blue" && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).All(u => f.Sunk(u) || f.Off(u).Band >= 0);
            Assert.True(!hisLeft || sideLeft, $"seed {seed}: his group leaves only with its whole side ({f.Print()})");
            List<BattleUnit> his = f.Units(f.His);
            double start = his.Sum(u => Scoring.ValueOf(f.Sim.Catalog, u)), sunk = his.Where(f.Sunk).Sum(u => Scoring.ValueOf(f.Sim.Catalog, u));
            if (sunk >= WeaponExchange.HeavyLossShare * start && !hisLeft && f.Outcome.Log.GroupsBrokeOff.Any())
                foughtOn++;
        }
        Console.WriteLine($"    battles where his group lost 0.4 of its own value, fought on, and an allied group broke off: {foughtOn} of 30");
        Assert.True(foughtOn > 0, "his group fought on past its own 0.4 in at least one battle");
    }

    // (The brief: "a battle with only his own groups is unchanged (same seed, same result)") The same scene with both escort flotillas under his
    // direct control (nobody marked): seeds 1-10 fought with the rule on and off give the same ships lost, the same damage and the same log, event
    // by event and salvo by salvo.
    public static void ABattleOfHisOwnGroupsOnlyIsUnchanged()
    {
        for (int seed = 1; seed <= 10; seed++)
        {
            Fight on = Fought(seed, true, allied: false), off = Fought(seed, false, allied: false);
            Assert.True(on.Plan.Units.All(u => !u.OwnCount), "(nobody marked)");
            string Key(Fight f) => string.Join(";", f.Outcome.Destroyed.OrderBy(t => t)) + "|" + string.Join(";", f.Outcome.Damage.OrderBy(d => d.Key).Select(d => $"{d.Key}:{d.Value:R}"))
                                   + "|" + string.Join(";", f.Outcome.Log.Events.Select(x => $"{x.Band}:{x.Kind}:{x.Unit}:{x.Share:R}"))
                                   + "|" + string.Join(";", f.Outcome.Log.Salvos.Select(s => $"{s.Band}:{s.Shooter}:{s.Weapon}:{s.Rounds}:{string.Join(",", s.Results.Select(r => $"{r.Fate}{r.Target}"))}"));
            Assert.True(Key(on) == Key(off), $"seed {seed}: the same battle");
            Assert.True(on.Outcome.Log.GroupsBrokeOff.Count == 0, "(no group of an AI commander to record)");
        }
    }

    // (The brief: "the leaver survives the parting band in a typical case and reaches a port (step the campaign loop)"; "save and load between the
    // battle and the port") The typical battle applied: Escort Flotilla 2 (Tachikaze) afloat, beaten (its retreat respite: SideAiState.Retreated),
    // a firm quiet with each enemy group it fought; saved and loaded; the campaign stepped half an hour at a time: it is in a friendly port within
    // 72 h, and its Doing on the way says where it goes and from what action. Without the rule (the same seed) Tachikaze stayed in the fight.
    public static void TheLeaverGoesHomeAndReachesPortAcrossASave()
    {
        Fight f = Fought(Typical, true);
        Applied(f);
        CampaignSim sim = f.Sim;
        TaskForce a = f.A;
        Assert.True(sim.State.TaskForces.Contains(a) && a.Ships.Count == 1, $"(Tachikaze afloat: {string.Join(", ", a.Ships.Select(h => h.Name))})");
        SideAiState memory = sim.State.Command.Memory;
        Assert.True(memory != null && memory.Retreated.TryGetValue(a.Id, out DateTime beaten) && beaten == sim.State.Now, "beaten: its respite starts (no chase, no A3 arm, no station for 24 h)");
        Assert.True(f.Enemy.All(e => sim.State.Disengaged.Any(q => q.Firm && (q.A == a.Id && q.B == e.Id || q.A == e.Id && q.B == a.Id))), "a firm quiet with each enemy group it fought");
        string doing = sim.State.Command.NodeOf(a.Id).Doing;
        Console.WriteLine($"    after the battle: {a.Name} {(a.AtSea ? "at sea" : "in " + a.PortId)}, Doing \"{doing}\", its route {a.Route.Count} points, task {memory.TaskOf(a.Id)?.Describe(sim.State)}");
        Assert.True(doing?.Contains("after the action") == true, $"its Doing ({doing})");
        sim = AlliedSurgeTests.Reloaded(sim);
        a = sim.State.TaskForces.First(t => t.Id == a.Id);
        Assert.True(sim.State.Command.Memory.Retreated.ContainsKey(a.Id) && sim.State.Command.NodeOf(a.Id).Doing == doing, "saved and loaded: beaten, its Doing kept");
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        DateTime until = sim.State.Now.AddHours(72);
        var said = new List<string>();
        while (sim.State.Now < until && a.AtSea)
        {
            sim.Advance(sim.State.Now.AddMinutes(30));
            TestWorld.Pass(sim);
            string now = sim.State.Command.NodeOf(a.Id)?.Doing;
            if (said.LastOrDefault() != now)
                said.Add($"{sim.State.Now:dd HH:mm} {now}");
        }
        Console.WriteLine($"    its Doing on the way: {string.Join(" | ", said)}");
        Assert.True(!a.AtSea && sim.State.OwnerOf(a.PortId) == "blue", $"in a friendly port within 72 h ({(a.AtSea ? $"at sea {a.Position}" : a.PortId)})");
    }

    // (The brief: "the line and the Doing are said once"; "what the player reads") The typical battle applied: one feed line for Escort Flotilla 2,
    // "<group> broke off the action <where> after heavy losses and is making for <port>." (or "is withdrawing towards <port>"), as
    // a Notice; the after-battle line does not name it again; the battle's report carries the same line and "Fought on: DESRON 15, Escort Flotilla
    // 3."; nothing said of Escort Flotilla 3 or DESRON 15 breaking off. A round on, nothing said again.
    public static void TheDecisionIsToldOnceInTheFeedAndTheReport()
    {
        Fight f = Fought(Typical, true);
        CampaignSim sim = f.Sim;
        int told = sim.State.Messages.Count;
        Applied(f);
        List<SideMessage> lines = sim.State.Messages.Skip(told).ToList();
        string where = sim.Battles.Where(f.Plan.Engagement.Point);
        string who = f.A.Name;
        List<SideMessage> mine = lines.Where(m => m.Text.Contains(f.A.Name) && m.Text.Contains("broke off")).ToList();
        Console.WriteLine($"    the feed: {string.Join(" | ", lines.Select(m => $"[{m.Level}] {m.Text}"))}");
        BattleReport report = sim.State.Reports.Last();
        Console.WriteLine($"    the report's after-battle lines: {string.Join(" | ", report.AfterBattle)}");
        Console.WriteLine($"    the report's summary: {string.Join(" | ", BattleLogs.Render(report).Summary)}");
        Assert.True(mine.Count == 1 && mine[0].Text.StartsWith($"{who} broke off the action {where} after heavy losses and is ") && mine[0].Level == MessageLevel.Notice,
                    $"one line, a Notice ({string.Join(" | ", mine.Select(m => m.Text))})");
        Assert.True(report.AfterBattle.Count(l => l == mine[0].Text) == 1 && report.AfterBattle.Contains($"Fought on: {f.His.Name}, {f.B.Name}."),
                    $"the report says it and who fought on ({string.Join(" | ", report.AfterBattle)})");
        Assert.True(lines.All(m => !m.Text.Contains("broke off the action") || m.Text.StartsWith(who)), "nobody else told as breaking off");
        int before = sim.State.Messages.Count;
        sim.Advance(sim.State.Now.AddMinutes(30));
        Assert.True(sim.State.Messages.Skip(before).All(m => !m.Text.Contains("broke off the action")), "not said again");
    }

    // (The brief: "the enemy side unchanged") The enemy's break-off goes by its side alone: over 30 seeds, rule on, no red unit ever leaves "with
    // its group" while other red warships stay in the fight past that band, and nothing red is recorded as a group broken off. (The bit-for-bit
    // proof for battles of his own groups and the enemy is ABattleOfHisOwnGroupsOnlyIsUnchanged and the auto-resolve benchmarks.)
    public static void TheEnemysBreakOffIsItsSidesAlone()
    {
        for (int seed = 1; seed <= 30; seed++)
        {
            Fight f = Fought(seed, true);
            Assert.True(f.Outcome.Log.GroupsBrokeOff.Keys.All(id => id == f.A.Id || id == f.B.Id), $"seed {seed}: only allied groups recorded");
            List<BattleUnit> red = f.Plan.Units.Where(u => u.SideId == "red" && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).ToList();
            List<int> withSide = red.Select(f.Off).Where(o => o.Share >= 1).Select(o => o.Band).Distinct().ToList();
            Assert.True(withSide.Count <= 2, $"seed {seed}: red leaves together, not group by group ({string.Join(" | ", f.Enemy.Select(f.Fate))})");
        }
    }

    // (The brief: a before/after of typical mixed battles in plain figures) The scene over seeds 1-30, the rule on and off: per group, ships at
    // the start, sunk, afloat and left the fight, afloat to the end; and the enemy's losses. Printed for the report; no assert beyond the survey
    // finding the typical seed's case (Escort Flotilla 2 leaving on its own count) in most battles.
    public static void TheSurvey()
    {
        var sums = new Dictionary<(bool, string), (int Start, int Sunk, int Left, int Stayed)>();
        int ownCount = 0;
        for (int seed = 1; seed <= 30; seed++)
            foreach (bool on in new[] { true, false })
            {
                Fight f = Fought(seed, on);
                if (on && f.Outcome.Log.GroupsBrokeOff.TryGetValue(f.A.Id, out string w) && w == WeaponExchange.LossesWhy)
                    ownCount++;
                foreach (var (name, units) in new[] { ("DESRON 15 (his)", f.Units(f.His)), ("Escort Flotilla 2 (allied, 2 ships)", f.Units(f.A)), ("Escort Flotilla 3 (allied, 3 ships)", f.Units(f.B)),
                                                       ("red (8 ships)", f.Enemy.SelectMany(f.Units).ToList()) })
                {
                    sums.TryGetValue((on, name), out var s);
                    sums[(on, name)] = (s.Start + units.Count, s.Sunk + units.Count(f.Sunk), s.Left + units.Count(u => !f.Sunk(u) && f.Off(u).Band >= 0),
                                        s.Stayed + units.Count(u => !f.Sunk(u) && f.Off(u).Band < 0));
                }
            }
        foreach (bool on in new[] { false, true })
        {
            Console.WriteLine($"    rule {(on ? "on (A5)" : "off (before)")}, 30 battles:");
            foreach (var x in sums.Where(x => x.Key.Item1 == on))
                Console.WriteLine($"      {x.Key.Item2}: {x.Value.Start} ships in all, {x.Value.Sunk} sunk, {x.Value.Left} afloat that left the fight, {x.Value.Stayed} afloat to the end");
        }
        Console.WriteLine($"    Escort Flotilla 2 broke off on its own count in {ownCount} of 30");
        Assert.True(ownCount >= 15, $"the typical case is typical ({ownCount} of 30)");
    }
}
