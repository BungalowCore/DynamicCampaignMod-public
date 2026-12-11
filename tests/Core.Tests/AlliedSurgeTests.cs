using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P9, package F, "P9. The war around the player": now and then) The battle elsewhere (AI/RhythmSurge),
// on a real Career start (East Asia 1985, "Philippine Sea, east of Samar", a US captain with PHM Squadron 1, red taken over): his task force at sea
// off Samar, DESRON 15 (7th Fleet North) at sea off Yokosuka, some 1,600 nm away.
internal static class AlliedSurgeTests
{
    private const string Blue = "blue", Red = "red", North = "7th_fleet_north";

    internal static (CampaignSim Sim, TaskForce His, TaskForce Ally) World(Difficulty difficulty = Difficulty.Normal)
    {
        CampaignSim sim = CarryOnTests.World(difficulty);
        CampaignState state = sim.State;
        TaskForce his = state.TaskForces.First(t => t.Id == state.Command.PlayerNode.MoverId);
        GeoPoint home = his.PortId != null ? state.Position(state.Base(his.PortId)) : his.Position;
        RhythmTests.AtSea(sim, his.Name, RhythmTests.Open(sim, home, 60));
        TaskForce ally = RhythmTests.AtSea(sim, "DESRON 15", RhythmTests.Open(sim, state.Position(state.Base("yokosuka")), 80));
        state.Command.Sync(state);
        return (sim, his, ally);
    }

    private static SideAiState Ai(CampaignSim sim) => RhythmTests.Ai(sim);

    internal static RhythmState R(CampaignSim sim) => Ai(sim).Rhythm;

    private static void Round(CampaignSim sim)
    {
        R(sim).Through = default;
        RhythmTests.RhythmOf(sim).Run(Red, Ai(sim));
    }

    internal static void Later(CampaignSim sim, double hours = CampaignAI.PlanEveryHours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        Round(sim);
    }

    // A surge due now, his peaks clear of it: the last one five days ago, the next planned in six. (Its near roll set too: far unless
    // asked, so the tests of the far pick stay where they were.)
    // (`firstSeed`: the first game seed tried, so that seeded scenes can play many games.)
    internal static void DueNow(CampaignSim sim, bool warned = false, bool near = false, int firstSeed = 1)
    {
        RhythmState r = R(sim);
        r.SurgeFrom = sim.State.Now.AddDays(-30);
        r.LastSurgeDue = sim.State.Now.AddDays(-Rhythm.SurgeEveryDays - Rhythm.BeatSlackDays - 0.1);
        r.LastPeakDue = sim.State.Now.AddDays(-5);
        r.Peak = new Peak { Due = sim.State.Now.AddDays(6), Region = sim.State.Command.PlayerNode is CommandNode post && post.MoverId != 0 ? Rhythm.RegionKey(sim.State, sim.State.TaskForces.First(t => t.Id == post.MoverId).Position) : "", Factor = 2, PlannedAt = sim.State.Now, AimAtDue = true };
        // (The warned roll set through the game's seed: "{seed}:red:surge:{n}:warned".)
        double share = Rhythm.Of(sim.State).Warned;
        for (int seed = firstSeed; seed < firstSeed + 1000; seed++)
        {
            sim.State.GroupSeed = seed;
            if (new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(sim.State)}:{Red}:surge:{r.Surges}:warned")).NextDouble() < share == warned
                && new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(sim.State)}:{Red}:surge:{r.Surges}:near")).NextDouble() < Rhythm.SurgeNearShare == near)
                return;
        }
        throw new InvalidOperationException("no seed rolls it");
    }

    // The surge begun (rounds until it is, two days at most).
    private static Surge Begun(CampaignSim sim)
    {
        for (int i = 0; i < 96 && !(R(sim).Surge?.Begun ?? false); i++)
            Later(sim);
        Surge s = R(sim).Surge;
        Assert.True(s != null && s.Begun, $"(a surge begun: {s?.Region} due {s?.Due:dd HH:mm}, put off {s?.PutOff})");
        return s;
    }

    // --- F1: when ---------------------------------------------------------------------------------------------------------------

    // About once a fortnight, where its 3 clear days allow: on Easy (Normal's and Hard's counted in the output: collision 14, the 3 days against
    // the beat).
    public static void ASurgeComesAboutOnceAFortnight()
    {
        string counts = "";
        var all = new List<int>();
        foreach (Difficulty d in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            var (sim, _, _) = World(d);
            var begun = new HashSet<int>();
            int near = 0;
            var peaks = new List<string>();
            DateTime start = sim.State.Now;
            for (int i = 0; i < 35 * 48; i++)
            {
                // (Fighting somewhere every day, as in a game: no lull brings his peaks forward to the rest's floor.)
                R(sim).LastBattle = sim.State.Now;
                Later(sim);
                if (R(sim).Surge is Surge s && s.Begun && begun.Add(s.N) && s.Near)
                    near++;
                if (R(sim).Peak is Peak p && !peaks.Contains($"{(p.Due - start).TotalDays:0.0}"))
                    peaks.Add($"{(p.Due - start).TotalDays:0.0}");
            }
            counts += $" {d} {begun.Count} begun ({near} rolled near), {R(sim).SurgesSkipped} skipped (peaks on days {string.Join(" ", peaks)});";
            all.Add(begun.Count);
        }
        Console.WriteLine($"    (surges in 35 days:{counts})");
        // (With one clear day it comes on every difficulty: at least one in 35 days on each and
        // four of the six fortnights' in all (measured: Easy 1 and 1 skipped, Normal 1 and 1 skipped, Hard 2). With the old 3 days: Easy 1,
        // Normal 0, Hard 0. A fortnight's surge due late in the gap between two of his peaks is put off into the next one and skipped: the put-off
        // only moves it later, so not every fortnight has one.)
        Assert.True(all.All(n => n >= 1) && all.Sum() >= 4, $"a surge on every difficulty, four in all, in 35 days:{counts}");
    }

    // ((Was TheSurgeKeepsThreeDaysFromHisPeak, his peak two days on) Its 24 h keep a clear day from his peak: one due now with
    // his peak a day and a half on is put off, and never begins within a day of it.
    public static void TheSurgeKeepsADayFromHisPeak()
    {
        var (sim, _, _) = World();
        DueNow(sim);
        Peak peak = R(sim).Peak;
        peak.Due = sim.State.Now.AddDays(1.5);
        Round(sim);
        Surge s = R(sim).Surge;
        Assert.True(s != null && !s.Begun && s.AimedAt == default && s.PutOff == 1, $"put off a day ({s?.PutOff}, begun {s?.Begun})");
        for (int i = 0; i < 48 * 5 && R(sim).Surge != null && !R(sim).Surge.Begun; i++)
            Later(sim);
        Surge after = R(sim).Surge;
        Assert.True(after == null || !after.Begun || after.Due >= peak.Due.AddHours(Rhythm.PeakHours).AddDays(Rhythm.SurgeClearDays) || after.Due.AddHours(Rhythm.PeakHours).AddDays(Rhythm.SurgeClearDays) <= peak.Due,
                    $"never within a day of his peak (due {after?.Due:dd HH:mm}, his {peak.Due:dd HH:mm})");
    }

    // (One clear day is enough: due now with his peak two and a half days on (and a landing's too), it begins at once. Fails
    // with the old 3 days.)
    public static void ADayClearOfHisPeaksIsEnough()
    {
        var (sim, _, _) = World();
        DueNow(sim);
        R(sim).Peak.Due = sim.State.Now.AddDays(2.5);
        R(sim).LastPeakDue = sim.State.Now.AddDays(-2.5);
        Ai(sim).Landings.Add(new EnemyLanding { Key = "test", TargetId = "yokosuka", PeakDue = sim.State.Now.AddDays(2.5) });
        Round(sim);
        Surge s = R(sim).Surge;
        Assert.True(s != null && s.Begun && s.PutOff == 0, $"begun at once, a day and a half clear of his peaks ({s?.PutOff} put-offs, begun {s?.Begun}, clear days {Rhythm.SurgeClearDays})");
    }

    // ((Was TheSurgeKeepsThreeDaysFromALandingsPeak, the same scene) And a day from a landing's peak.
    public static void TheSurgeKeepsADayFromALandingsPeak()
    {
        var (sim, _, _) = World();
        DueNow(sim);
        Ai(sim).Landings.Add(new EnemyLanding { Key = "test", TargetId = "yokosuka", PeakDue = sim.State.Now.AddDays(1) });
        Round(sim);
        Surge s = R(sim).Surge;
        Assert.True(s != null && !s.Begun && s.PutOff == 1, $"put off for the landing's peak ({s?.PutOff}, begun {s?.Begun})");
    }

    // None while talks are open.
    public static void NoSurgeDuringTalks()
    {
        var (sim, _, _) = World();
        DueNow(sim);
        sim.State.WarWill.TalksOpen = true;
        Round(sim);
        Assert.True(R(sim).Surge == null, "none planned during talks");
    }

    // An older save (none kept) gets its first a fortnight after its load, not at once.
    public static void AnOldSaveGetsNoSurgeAtOnce()
    {
        var (sim, _, _) = World();
        sim.State.Now = sim.State.Now.AddDays(40);
        Round(sim);
        Assert.True(R(sim).Surge == null && R(sim).SurgeFrom == sim.State.Now, "none at once; counted from now");
        sim.State.Now = sim.State.Now.AddDays(Rhythm.SurgeEveryDays - Rhythm.BeatSlackDays - 1.5);
        Round(sim);
        Assert.True(R(sim).Surge == null, "none within the fortnight");
    }

    // --- F2: where --------------------------------------------------------------------------------------------------------------

    // Where he has no group, 500 nm or more from his command: a stronger allied force near him is passed over for DESRON 15's waters.
    public static void TheSurgeFallsWhereHeHasNoGroup()
    {
        var (sim, his, ally) = World();
        // (CVBG Midway at sea 300 nm off him, in another sea region than his.)
        string hisRegion = Rhythm.RegionKey(sim.State, his.Position);
        GeoPoint near = Enumerable.Range(0, 24).Select(b => GeoPoint.Offset(his.Position, b * 15, 300))
            .First(p => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(sim.State, p) != hisRegion && Rhythm.RegionKey(sim.State, p) != Rhythm.RegionKey(sim.State, ally.Position));
        RhythmTests.AtSea(sim, "CVBG Midway", near);
        sim.State.Command.Sync(sim.State);
        DueNow(sim);
        Surge s = Begun(sim);
        Assert.True(s.Region == Rhythm.RegionKey(sim.State, ally.Position), $"in DESRON 15's waters, not Midway's 300 nm off him: {s.Region}");
        Assert.True(s.Region != hisRegion && IntelWarnings.OutsideHisCommand(sim.State, new IntelReport { Warning = WarningKind.Peak, Area = sim.State.Sectors.Labels[sim.State.Sectors.Index(s.Region)] }),
                    "outside his command as P7's warnings judge it");
    }

    // (Never in the sector his post lies in, even with no group of his there: his task force sails 600 nm or more out of it and
    // CVBG Midway, stronger than DESRON 15, is put in it; the surge goes to DESRON 15's waters. Fails with Rhythm.SurgeOutsideHisSector off.)
    public static void TheSurgeIsNeverInHisPostsSector()
    {
        var (sim, his, ally) = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        string postRegion = tree.SectorOf(tree.PlayerNode)?.SectorId;
        Assert.True(postRegion != null && postRegion != Rhythm.RegionKey(state, ally.Position), $"(his post's sector: {postRegion})");
        GeoPoint label = state.Sectors.Labels[state.Sectors.Index(postRegion)];
        GeoPoint? inside = null;
        for (int nm = 0; nm <= 400 && inside == null; nm += 20)
            for (int b = 0; b < 360 && inside == null; b += 15)
            {
                GeoPoint p = GeoPoint.Offset(label, b, nm);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(state, p) == postRegion)
                    inside = p;
            }
        Assert.True(inside != null, "(open water in his post's sector)");
        GeoPoint? away = null;
        for (int nm = 600; nm <= 1200 && away == null; nm += 50)
            for (int b = 0; b < 360 && away == null; b += 15)
            {
                GeoPoint p = GeoPoint.Offset(inside.Value, b, nm);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && Rhythm.RegionKey(state, p) != postRegion
                    && GeoPoint.DistanceNm(p, ally.Position) >= Rhythm.SurgeAwayNm + 50)
                    away = p;
            }
        Assert.True(away != null, "(open water for him far from both)");
        RhythmTests.AtSea(sim, his.Name, away.Value);
        RhythmTests.AtSea(sim, "CVBG Midway", inside.Value);
        tree.Sync(state);
        DueNow(sim);
        Surge s = Begun(sim);
        Assert.True(s.Region != postRegion && s.Region == Rhythm.RegionKey(state, ally.Position), $"not in his post's sector ({postRegion}): {s.Region}");
    }

    // --- Sometimes near him -----------------------------------------------------------------------------------------

    // His task force at sea and CVBG Midway 60-90 nm off it, in a neighbouring sea area outside his command and his post's sector (none of his
    // there): the first such pair found from where World put him, moving him up to 600 nm. DESRON 15 stays far. `sameRegion`: Midway in the
    // sea area he sails in, that one outside his command and his post's sector (so only "never where he sails" keeps the push off it).
    internal static (TaskForce Ally, string Region) Beside(CampaignSim sim, TaskForce his, TaskForce far, double fromNm = 60, double toNm = 90, bool sameRegion = false)
    {
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode postSector = tree.SectorOf(tree.PlayerNode);
        bool Open(GeoPoint p) => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM);
        GeoPoint start = his.Position;
        for (int away = 0; away <= 600; away += 50)
            for (int b0 = 0; b0 < 360; b0 += 30)
            {
                GeoPoint h = GeoPoint.Offset(start, b0, away);
                if (!Open(h) || GeoPoint.DistanceNm(h, far.Position) < Rhythm.SurgeAwayNm + 100)
                    continue;
                string hr = Rhythm.RegionKey(state, h);
                for (double nm = fromNm; nm <= toNm; nm += 15)
                    for (int b = 0; b < 360; b += 15)
                    {
                        GeoPoint a = GeoPoint.Offset(h, b, nm);
                        string ar = Rhythm.RegionKey(state, a);
                        if (!Open(a) || ar == "" || (ar == hr) != sameRegion || !(tree.SectorNode(ar) is CommandNode sector)
                            || tree.Inside(sector) || sector == postSector)
                            continue;
                        RhythmTests.AtSea(sim, his.Name, h);
                        TaskForce ally = RhythmTests.AtSea(sim, "CVBG Midway", a);
                        tree.Sync(state);
                        return (ally, ar);
                    }
            }
        throw new InvalidOperationException("no sea area beside him");
    }

    // (Rolled near, an allied group 60-90 nm off him in a neighbouring sea area outside his command: the battle elsewhere falls
    // there, not in DESRON 15's far waters; still outside his command (the Routine warning's rule); his own region measured as ever; and when
    // the enemy meets that group with his task force in reach, the existing join offer comes (the contact screen's line, STAY OUT). Fails with
    // Rhythm.SurgeSometimesNear off. (The join offer is checked on an engagement built by hand, Midway and an enemy group 10 nm off: it shows
    // that the existing offer is the one a battle beside him would bring, not that the battle elsewhere's own fights produce that engagement;
    // any allied battle within reach of his task force would ask the same.))
    public static void ANearSurgeFallsOnTheAllyBesideHim()
    {
        var (sim, his, far) = World();
        CampaignState state = sim.State;
        var (ally, region) = Beside(sim, his, far);
        DueNow(sim, near: true);
        Surge s = Begun(sim);
        Assert.True(s.Near && s.NearHim && s.Region == region, $"beside him in {region} ({GeoPoint.DistanceNm(his.Position, ally.Position):0} nm off), not far: {s.Region} (near {s.Near}, taken {s.NearHim})");
        Assert.True(IntelWarnings.OutsideHisCommand(state, new IntelReport { Warning = WarningKind.Peak, Area = state.Sectors.Labels[state.Sectors.Index(s.Region)] }),
                    "outside his command as P7's warnings judge it");
        RhythmTests.RhythmOf(sim).Measure(Red, Ai(sim));
        string hisRegion = Rhythm.RegionKey(state, his.Position);
        HisGroup me = RhythmTests.Pace(sim, hisRegion).Groups.First(g => g.Id == his.Id);
        Assert.True(Rhythm.DayShare(state, Red, hisRegion, Rhythm.Of(state)) * me.Counted == me.Share, $"his own group at its everyday share ({me.Share:0.00})");
        HisGroup a = RhythmTests.Pace(sim, s.Region).Groups.First(g => g.Id == ally.Id);
        Assert.True(Math.Abs(a.Share - Rhythm.Of(state).PeakFactor * AlliedWar.BrakeFactor(state) * a.Counted) < 1e-9, $"Midway at the peak's factor ({a.Share / a.Counted:0.00})");
        TaskForce enemy = state.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
        RhythmTests.AtSea(sim, enemy.Name, GeoPoint.Offset(ally.Position, 0, 10));
        var e = new Engagement { Id = 931, Point = ally.Position, At = state.Now, PlayerSideId = Blue, EnemySideId = Red };
        e.Contacts.Add(ally);
        e.Contacts.Add(enemy);
        string line = CommandBattles.JoinLine(sim, e);
        // ((1.0.1 package 7, item 7) The line says who he commands: "you command {his}; the others stay with their commanders".)
        Assert.True(CommandBattles.JoinAsked(sim, e) && line == $"Another command's battle, with {his.Name} of yours in reach. PLAY BATTLE or AUTO-RESOLVE: you command {his.Name}; the others stay with their commanders. STAY OUT leaves it to its commanders, without your units.",
                    $"asked to join, the existing line: {line ?? "none"}");
    }

    // ((End to end, not a hand-built engagement) The Midway scene in the full game loop: a near
    // battle elsewhere due now; his own sea area kept quiet (Back's quiet, so nothing is sent at him and every fight that comes is the battle
    // elsewhere's), Midway and his task force held where the scene put them, the game played on in 10-minute steps for up to three days. The
    // contact sought: a fight of an enemy group the battle elsewhere's push sent at the allied groups of its sea area during its 24 h, with a
    // group of his in reach: it waits for him with the usual join offer and its line. STAY OUT (CommandBattles.Settle, the contact screen's button) settles it without him: his task force's ships, their
    // damage and fuel, where it is, unchanged, and none of his in the battle's report. Fails with Rhythm.SurgeSometimesNear off (the battle
    // far, no such contact).)
    public static void ANearBattleElsewhereBringsTheJoinOfferInTheFullGame()
    {
        var (sim, his, far) = World();
        CampaignState state = sim.State;
        // ((1.0.1 package 5, item 20) The scene pins Midway and his task force by hand at the battle elsewhere's fights: at even odds Midway's
        // commander breaks off for port from the push (CommanderOddsTests), which the pinning fights; the older odds keep the scene.)
        state.OldCommandOdds = true;
        // ((1.0.4 contact rings, S4) Midway 140-170 nm off his task force, not 60-90: inside the ring of a contact of hers (110-130 nm) his group
        // must fight, the contact his own; out there it is in the contact's can-join area, his to tick, so the battle waits for him with the
        // join offer.)
        var (ally, region) = Beside(sim, his, far, fromNm: 140, toNm: 170);
        string hisRegion = Rhythm.RegionKey(state, his.Position);
        DueNow(sim, near: true);
        R(sim).QuietUntil[hisRegion] = state.Now.AddDays(4);
        Surge surge = null;
        Engagement found = null;
        var pushed = new HashSet<int>();
        var others = new List<string>();
        DateTime end = state.Now.AddDays(3);
        // (Midway and his task force kept where the scene put them, step by step: her commander would otherwise sail her off within hours,
        // and the scene is the battle elsewhere's fights beside him.)
        GeoPoint allyAt = ally.Position, hisAt = his.Position;
        while (state.Now < end && found == null)
        {
            sim.Advance(state.Now.AddMinutes(10));
            foreach (var (t, at) in new[] { (ally, allyAt), (his, hisAt) })
                if (t.AtSea)
                {
                    t.Position = at;
                    t.Route.Clear();
                    t.DestinationPortId = null;
                }
            if (R(sim).Surge is Surge s && s.Begun)
                surge = s;
            // (The battle elsewhere's push: what the enemy sends at the allied groups of its sea area during its 24 h, free groups already at
            // sea first (Commander.SendToShare), then arrivals.)
            if (surge != null && surge.Region == region && state.Now <= surge.Due.AddHours(Rhythm.PeakHours))
                foreach (InterceptTask t in Ai(sim).Tasks.OfType<InterceptTask>())
                    if (state.Mover(t.TargetId) is TaskForce target && target.SideId == Blue && !Career.Commands(state, target)
                        && Rhythm.RegionKey(state, target.Position) == region && t.Since >= surge.Due)
                        pushed.Add(t.MoverId);
            if (state.PendingEngagement is Engagement e)
            {
                bool fromSurge = e.Contacts.Any(m => m.SideId == Red && pushed.Contains(m.Id));
                if (fromSurge && CommandBattles.JoinAsked(sim, e) && e.Contacts.Any(m => m.SideId == Blue && !Career.Commands(state, m)))
                    found = e;
                else
                {
                    // (Any other contact: his own fights auto-resolved as the contact screen's button does, the rest left.)
                    bool his0 = CommandBattles.PlayersBattle(state, e);
                    others.Add($"{state.Now:dd HH:mm} {string.Join(",", e.Contacts.Select(m => m.Name))} (surge {fromSurge}, join {CommandBattles.JoinAsked(sim, e)}, his {his0})");
                    if (!his0 || CommandBattles.Settle(sim, e) == null)
                        state.PendingEngagement = null;
                }
            }
            state.PendingMerge = null;
            sim.Held = false;
        }
        Assert.True(surge != null && surge.NearHim && surge.Region == region, $"(the battle elsewhere beside him: {surge?.Region}, near {surge?.NearHim})");
        string surgeGroups = string.Join("; ", pushed.Select(id => state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce g
            ? $"{g.Name} {GeoPoint.DistanceNm(g.Position, ally.Position):0} nm off Midway, {GeoPoint.DistanceNm(g.Position, his.Position):0} off him, {Ai(sim).TaskOf(g.Id)?.Describe(state)}" : $"{id} gone"));
        Assert.True(found != null, $"a fight of the battle elsewhere with a group of his in reach waits for him ({state.Now:dd HH:mm}; other contacts: {string.Join(" | ", others.Take(8))}; "
                                   + $"the battle elsewhere's arrivals: {surgeGroups}; Midway {GeoPoint.DistanceNm(ally.Position, his.Position):0} nm off him; "
                                   + $"surge {surge?.Region} due {surge?.Due:dd HH:mm} battles {surge?.Battles}; arrivals {string.Join(", ", Ai(sim).Arrivals.Select(a => $"{a.Region}/{a.TargetId}/{a.Decided:dd HH:mm}"))})");
        string line = CommandBattles.JoinLine(sim, found);
        List<string> inReach = CommandBattles.HisInReach(sim, found).Select(m => m.Name).Distinct().ToList();
        Assert.True(inReach.Contains(his.Name) && !CommandBattles.PlayersBattle(state, found)
                    && line == $"Another command's battle, with {string.Join(", ", inReach.Take(3))} of yours in reach. PLAY BATTLE or AUTO-RESOLVE: you command {string.Join(", ", inReach.Take(3))}; the others stay with their commanders. STAY OUT leaves it to its commanders, without your units.",
                    $"the usual join offer, his task force in reach: {line}");
        string Hers() => $"{his.AtSea} {his.Position} " + string.Join(",", his.Ships.Select(h => $"{h.Id}:{h.Damage:0.000}:{h.Fuel:0.000}"));
        string before = Hers();
        var reports = new HashSet<BattleReport>(state.Reports);
        string how = CommandBattles.Settle(sim, found);
        Assert.True(how != null, "(stayed out: settled by its commanders)");
        Assert.True(Hers() == before, $"staying out leaves his group untouched:\n {before}\n {Hers()}");
        List<BattleReport> made = state.Reports.Where(r => !reports.Contains(r)).ToList();
        Assert.True(made.All(r => r.Player == null || !r.Player.Present.Any(p => his.Ships.Any(h => p.Contains(h.Name)))),
                    $"none of his in the battle's report ({string.Join(" | ", made.Select(r => string.Join(", ", r.Player?.Present ?? new List<string>())))})");
    }

    // (About 1 in 3 is near: the Midway scene, 300 seeds, each surge planned and aimed once: the near pick taken in about a third,
    // the far one (DESRON 15's waters) otherwise. Fails with Rhythm.SurgeSometimesNear off (none near).)
    public static void ASurgeIsNearAboutOneTimeInThree()
    {
        var (sim, his, far) = World();
        var (_, region) = Beside(sim, his, far);
        string farRegion = Rhythm.RegionKey(sim.State, far.Position);
        int near = 0, n = 300;
        DateTime now = sim.State.Now;
        for (int seed = 1; seed <= n; seed++)
        {
            sim.State.Now = now;
            DueNow(sim);
            R(sim).Surge = null;
            R(sim).Surges = 0;
            sim.State.GroupSeed = seed;
            Round(sim);
            Surge s = R(sim).Surge;
            Assert.True(s != null && s.AimedAt != default && (s.NearHim ? s.Region == region : s.Region == farRegion) && s.NearHim == s.Near,
                        $"seed {seed}: aimed beside him when rolled near, else far ({s?.Region}, near {s?.Near}, taken {s?.NearHim})");
            if (s.NearHim)
                near++;
        }
        Console.WriteLine($"    (near {near} of {n})");
        Assert.True(Math.Abs((double)near / n - Rhythm.SurgeNearShare) < 0.06, $"about one in three near: {near} of {n}");
    }

    // (Rolled near with no allied group within 200 nm of him
    // outside his waters: it still comes, in DESRON 15's far waters. And with him sailing outside his post's sector, Midway 30-45 nm off him in
    // the sea area he sails in is never the near pick (the brake's "never where he sails"): the far one again.)
    public static void NoAllyBesideHimTheFarPickAsBefore()
    {
        var (sim, his, far) = World();
        foreach (bool inHisWaters in new[] { false, true })
        {
            if (inHisWaters)
            {
                (sim, his, far) = World();
                Beside(sim, his, far, 30, 45, sameRegion: true);
            }
            DueNow(sim, near: true);
            Surge s = Begun(sim);
            string where = Rhythm.RegionKey(sim.State, far.Position);
            Assert.True(s.Near && !s.NearHim && s.Region == where && s.Region != Rhythm.RegionKey(sim.State, his.Position),
                        $"{(inHisWaters ? "Midway in his own waters" : "nobody beside him")}: far, in DESRON 15's waters ({s.Region}, taken near {s.NearHim}, put off {s.PutOff})");
        }
    }

    // (The near battle leaves what he meets alone: three days of the enemy's whole plan (the rhythm and its commander: arrivals
    // placed and sent, the share's chases, ambushes) with the near pick on and off (a battle elsewhere beside him or far): the arrivals aimed at
    // his task force (purpose, region, decided, due), every chase given at it (when, why, waiting where, by what ships: no ids, which the
    // side-wide count gives), every ambush set at it (when, a submarine's or not) and his region's measure at every plan the same.
    // ((Extended to the chases and ambushes, with a rule-off that makes it fail) The scene: CVBG Midway
    // sails with him in his own sea area, 30-45 nm off (outside his command and his post's sector), and the Pearl Harbor group 100-190 nm off
    // him in the next sea area, so the near pick has two areas within 200 nm of him: Midway's, the stronger, where he sails, and the Pearl
    // Harbor group's. With "never where he sails" (Rhythm.SurgeNeverWhereHeSails) the near battle falls on the Pearl Harbor group; with it
    // off it falls in his own sea area (Midway's) and what he meets differs: the guard fails, as shown.)
    private const double SurgeAwayNmPlus = Rhythm.SurgeAwayNm + 100;

    // ((1.0.1, game master takeover: two everyday arrivals kept, the shift accepted: with two everyday arrivals per sea area a battle
    // elsewhere may move when a new group comes at him by up to about a day) How far an arrival due at him may move with the near battle.
    private const double ArrivalShiftHours = 24;

    // (1.0.1, rankPace) Measured with the rank ease off (AlliedWar.RankPaceOn), the brake at 1 as it was: what comes at him (each
    // chase sent at him, each arrival due at him) within one plan (half an hour) of the same without the near battle, both ways; his region's
    // share and top the same at every plan. ((1.0.1) Within one plan, not exactly: the near battle's enemy groups can get home half an hour earlier.)
    // ((1.0.1, game master takeover: two everyday arrivals kept, the shift accepted: a battle elsewhere may move when a new group comes at
    // him by up to about a day) The arrivals due at him: as many over the span, each within a day of one in the other run, both ways; the chases
    // and his region's share and top as before.)
    public static void ANearSurgeLeavesWhatHeMeetsAlone() => NearSurgeScene(ease: false);

    // (1.0.1) The same scene with a Captain's ease on (the brake 0.7): what comes at him (each chase sent at
    // him and each arrival due at him) comes within one plan (half an hour) of the same in the run without the near battle, both ways; his
    // region's share and top the same at every plan (his region spared, AlliedWar.BrakeSparesHisRegions). ((1.0.1 package 5) The chases at
    // him printed, no longer compared: they are the base defence's, whose times follow who is home, see NearSurgeScene.)
    // ((1.0.1, game master takeover: two everyday arrivals kept, the shift accepted: a battle elsewhere may move when a new group comes at
    // him by up to about a day; about as much comes at him within a day, whether as a new arrival or as a group
    // already at sea) What comes at him, every chase and each arrival never sent as one, each group once: as many over the span, each within a
    // day of one in the other run, both ways; his region's share and top as before.)
    public static void ANearSurgeLeavesWhatHeMeetsAloneWithTheEase() => NearSurgeScene(ease: true);

    private static void NearSurgeScene(bool ease)
    {
        string Run(bool on, out string nearIn, out string hisArea, out string by, out List<DateTime> meets, out string region, out List<DateTime> chased, out List<DateTime> comes)
        {
            bool was = Rhythm.SurgeSometimesNear, eased = AlliedWar.RankPaceOn;
            Rhythm.SurgeSometimesNear = on;
            AlliedWar.RankPaceOn = ease;
            try
            {
                var (sim, his, far) = World();
                CampaignState state = sim.State;
                CommandTree tree = state.Command;
                CommandNode postSector = tree.SectorOf(tree.PlayerNode);
                bool Open(GeoPoint p) => sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM);
                bool Allied(string region) => region != "" && tree.SectorNode(region) is CommandNode sector && !tree.Inside(sector) && sector != postSector;
                GeoPoint? First(GeoPoint from, int fromNm, int toNm, Func<GeoPoint, bool> ok)
                {
                    for (int nm = fromNm; nm <= toNm; nm += 15)
                        for (int b = 0; b < 360; b += 15)
                            if (GeoPoint.Offset(from, b, nm) is GeoPoint p && Open(p) && ok(p))
                                return p;
                    return null;
                }
                // (Where World put him, moved up to 600 nm: Midway 30-45 nm off in his own sea area, a spot 100-190 nm off in the next one.)
                GeoPoint start = his.Position;
                (GeoPoint His, GeoPoint Midway, GeoPoint Next)? scene = null;
                for (int away = 0; away <= 600 && scene == null; away += 50)
                    for (int b0 = 0; b0 < 360 && scene == null; b0 += 30)
                    {
                        GeoPoint h = GeoPoint.Offset(start, b0, away);
                        string hr = Rhythm.RegionKey(state, h);
                        if (!Open(h) || !Allied(hr) || GeoPoint.DistanceNm(h, far.Position) < SurgeAwayNmPlus)
                            continue;
                        if (First(h, 30, 45, p => Rhythm.RegionKey(state, p) == hr) is GeoPoint m
                            && First(h, 100, 190, p => Rhythm.RegionKey(state, p) is string pr && pr != hr && Allied(pr)) is GeoPoint n)
                            scene = (h, m, n);
                    }
                Assert.True(scene != null, "(a scene: Midway in his sea area, open water in the next one, both outside his command)");
                RhythmTests.AtSea(sim, his.Name, scene.Value.His);
                RhythmTests.AtSea(sim, "CVBG Midway", scene.Value.Midway);
                RhythmTests.AtSea(sim, "Pearl Harbor Surface Action Group", scene.Value.Next);
                // ((1.0.5, A4) The scene protects the game master's near surge; CVBG Midway beside him is scenery,
                // and under A4's carrier rule her moves (opening the range from whatever comes at him, her stations) differ from one run to
                // the other, which shifted an arrival at him by a day (02 01:00 against 03 03:30). Her "Don't commit the carrier" off, as the
                // player may set it: she is not kept safe by that rule here (Midway is outside his post: Manual would not hold in Career). What
                // the rule does to a carrier beside him: AlliedCapitalTests.ACarrierBesideHimStandsOffAndStrikes.)
                if (state.TaskForces.FirstOrDefault(t => t.Name == "CVBG Midway") is TaskForce midway && tree.NodeOf(midway.Id) is CommandNode midwayNode)
                    midwayNode.Steering.KeepCarrierBack = false;
                tree.Sync(state);
                string hisRegion = Rhythm.RegionKey(state, his.Position);
                DueNow(sim, near: true);
                SideAiState ai = Ai(sim);
                var shares = new List<string>();
                var chases = new List<string>();
                var chasers = new List<string>();
                nearIn = null;
                hisArea = hisRegion;
                meets = new List<DateTime>();
                chased = new List<DateTime>();
                // ((1.0.1) Every arrival at him over the span, kept as it is decided (its record is let go
                // some days after: read at the end only, the early ones were lost), by its id, with its due time.)
                var dueAtHim = new SortedDictionary<int, DateTime>();
                var groupOf = new Dictionary<int, int>();
                var chasersOfHim = new HashSet<int>();
                for (int i = 0; i < 3 * 48; i++)
                {
                    R(sim).LastBattle = state.Now;
                    state.Now = state.Now.AddHours(CampaignAI.PlanEveryHours);
                    ai.NextPlan = state.Now;
                    sim.AI.Update();
                    foreach (Arrival a in ai.Arrivals.Where(a => a.TargetId == his.Id))
                        {
                        dueAtHim[a.Id] = a.Due;
                        groupOf[a.Id] = a.GroupId;
                    }
                    if (R(sim).Surge is Surge s && s.NearHim)
                        nearIn = s.Region;
                    if (R(sim).Pace.TryGetValue(hisRegion, out RegionPace p))
                        shares.Add($"{p.Share:0.000}/{p.Top:0.000}");
                    foreach (InterceptTask t in ai.Tasks.OfType<InterceptTask>().Where(t => t.TargetId == his.Id && t.Since == state.Now))
                    {
                        // ((1.0.1, see ANearSurgeLeavesWhatHeMeetsAlone) When and waiting where compared; why and by what ships printed.)
                        chases.Add($"{t.Since:ddHHmm}:{t.WaitAt}");
                        chased.Add(t.Since);
                        chasersOfHim.Add(t.MoverId);
                        chasers.Add($"{t.Since:ddHHmm}:{t.Why}:{string.Join(",", state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId)?.Ships.Select(h => h.UnitIni) ?? Enumerable.Empty<string>())}");
                    }
                }
                by = string.Join(" ", chasers);
                meets.AddRange(dueAtHim.Values);
                // ((The eased variant) What comes at him, each group once: every chase at him, and each arrival at him whose
                // group was never sent at him by a chase (its due time).)
                comes = chased.Concat(dueAtHim.Where(d => !(groupOf.TryGetValue(d.Key, out int g) && g != 0 && chasersOfHim.Contains(g))).Select(d => d.Value)).OrderBy(x => x).ToList();
                region = string.Join(" ", shares);
                IEnumerable<string> at = ai.Arrivals.Where(a => a.TargetId == his.Id).Select(a => $"{a.Purpose}:{a.Region}:{a.Decided:yyyyMMddHHmm}:{a.Due:yyyyMMddHHmm}");
                IEnumerable<string> ambushes = ai.Rhythm.Ambushes.Where(a => a.TaskForceId == his.Id).Select(a => $"{a.SetAt:ddHHmm}:{a.Sub}:{a.WayOut}");
                return $"at him [{string.Join(" ", at)}]\n   chases [{string.Join(" ", chases)}]\n   ambushes [{string.Join(" ", ambushes)}]\n   his region [{string.Join(" ", shares)}]";
            }
            finally
            {
                Rhythm.SurgeSometimesNear = was;
                AlliedWar.RankPaceOn = eased;
            }
        }
        string with = Run(true, out string nearWith, out string area, out string byWith, out List<DateTime> meetsWith, out string regionWith, out List<DateTime> chasedWith, out List<DateTime> comesWith),
               without = Run(false, out string nearWithout, out _, out string byWithout, out List<DateTime> meetsWithout, out string regionWithout, out List<DateTime> chasedWithout, out List<DateTime> comesWithout);
        Console.WriteLine($"    (near battle in {nearWith}, his sea area {area}; with it:\n   {with.Substring(0, Math.Min(with.Length, 700))})");
        // (Which enemy group gives a chase is the world's, not his share's: a group the near battle took at the ally is not free to defend
        // its bases against him, so another one goes. Printed, not compared.) ((1.0.1 package 5, after
        // 6377692a, the game master's home stocks: its own groups at sea counted, small groups only) The chase's why goes with
        // the group that gives it (a home group defending its base, "a threat to our bases"; a free one, "intercepting the enemy"), so it is
        // printed with the ships, no longer compared: since a port's refill counts its own groups at sea and keeps only small groups, the
        // groups the near battle takes out of the ports change who is home to give the chase (bisected: passes on 09f99211, fails from
        // 6377692a; with the refill's count of groups at sea off, the eased run passes again). His share is untouched; when and where the
        // chases come at him still compared below.)
        Console.WriteLine($"    (the chasing groups' whys and ships {(byWith == byWithout ? "the same" : $"differ:\n     with    {byWith}\n     without {byWithout}")})");
        Assert.True(nearWith != null && nearWithout == null, $"(near once, far once: {nearWith}, {nearWithout})");
        // ((1.0.1, game master takeover, two everyday arrivals per sea area kept and the shift accepted: a battle
        // elsewhere may move when a new group comes at him by up to about a day) Each arrival due at him within ArrivalShiftHours of one in the
        // other run, both ways, and as many over the span.)
        bool Shifted(List<DateTime> these, List<DateTime> those) => these.All(x => those.Any(y => Math.Abs((x - y).TotalHours) <= ArrivalShiftHours + 1e-9));
        bool ArrivalsHold() => meetsWith.Count == meetsWithout.Count && Shifted(meetsWith, meetsWithout) && Shifted(meetsWithout, meetsWith);
        if (ease)
        {
            // ((1.0.1 package 5, after 6377692a, as above) At a Captain's ease the chases at him are the base defence's (home groups'), whose
            // times follow who is home: with the near battle's groups counted away from their ports (no refill drawn for them) one comes some
            // hours apart. Printed, not compared; what the rhythm sends at him (each arrival due at him, within one plan, both ways) and his
            // region's share and top at every plan, the near battle's guard, still compared.)
            // ((1.0.1, game master takeover: two everyday arrivals kept, the shift accepted: about as much comes at him within a day,
            // whether as a new arrival or as a group already at sea) What comes at him (comes: every chase at him, and each arrival at him never
            // sent at him by a chase), each group once: as many in both runs, each within ArrivalShiftHours of one in the other, both ways. With two
            // arrivals a sea area the near battle can turn a new arrival at him into a free group sent at him some hours later.)
            Console.WriteLine($"    (chases at him: with {with.Split('\n')[1].Trim()}; without {without.Split('\n')[1].Trim()}; his region's share and top {(regionWith == regionWithout ? "the same" : "differ")})");
            // ((1.0.4, the statistics study's tuning: one everyday arrival a sea area in 24 hours) One more or fewer over the three days: with
            // the near battle the day's one arrival comes at him (3), without it a home group's chase comes besides (4); each still within
            // ArrivalShiftHours of one in the other run, both ways. As many, before the tuning.)
            Assert.True(Math.Abs(comesWith.Count - comesWithout.Count) <= 1 && Shifted(comesWith, comesWithout) && Shifted(comesWithout, comesWith),
                        $"what comes at him, as many within one and each within {ArrivalShiftHours:0} h:\n with    {string.Join(", ", comesWith.Select(m => m.ToString("ddHHmm")))}\n without {string.Join(", ", comesWithout.Select(m => m.ToString("ddHHmm")))}");
            Assert.True(!with.Contains("chases []") && !without.Contains("chases []"), "(the scene's chases come at him both ways)");
            Assert.True(regionWith == regionWithout, "his region's share and top, the same");
            return;
        }
        // (The ease off: each chase sent at him and each arrival due at him within one plan, both ways; his region's share and top the same.)
        string Times(List<DateTime> these) => string.Join(", ", these.Select(m => m.ToString("ddHHmm")));
        // ((1.0.4, the statistics study's tuning: one everyday arrival a sea area in 24 hours) The chases at him are now the day's arrivals sent
        // at him, so they move with them: as many, each within ArrivalShiftHours of one in the other run, both ways (the shift accepted:
        // by up to about a day). Within one plan, before the tuning.)
        Assert.True(chasedWith.Count == chasedWithout.Count && Shifted(chasedWith, chasedWithout) && Shifted(chasedWithout, chasedWith),
                    $"each chase sent at him, as many and each within {ArrivalShiftHours:0} h:\n with    {Times(chasedWith)}\n without {Times(chasedWithout)}\n with    {with}\n without {without}");
        Assert.True(ArrivalsHold(),
                    $"each arrival due at him, as many and each within {ArrivalShiftHours:0} h:\n with    {Times(meetsWith)}\n without {Times(meetsWithout)}");
        Assert.True(regionWith == regionWithout, $"his region's share and top, the same:\n with    {regionWith}\n without {regionWithout}");
    }

    // (The near roll and the near pick saved: a warned near surge aimed, saved and reloaded, the same place, the same roll, and it
    // begins the same.)
    public static void ANearSurgeReplaysAcrossASave()
    {
        var (sim, his, far) = World();
        Beside(sim, his, far);
        DueNow(sim, warned: true, near: true);
        Round(sim);
        CampaignSim again = Reloaded(sim);
        Surge a = R(sim).Surge, b = R(again).Surge;
        Assert.True(a != null && a.NearHim && b != null && b.Near == a.Near && b.NearHim == a.NearHim && b.Region == a.Region && b.Due == a.Due,
                    $"saved as decided: {a?.Region} near {a?.NearHim} / {b?.Region} near {b?.NearHim}");
        Surge x = Begun(sim), y = Begun(again);
        Assert.True(x.Region == y.Region && x.Due == y.Due && x.NearHim == y.NearHim, "and plays the same");
    }

    // ((An older save whose surge lacks Near and NearHim) A warned surge rolled near, saved planned and
    // not yet aimed (its aim taken back, as a save made between its plan and its aim): loaded as saved it falls beside him; with the two new
    // fields taken out of the save (an older build's), it loads with Near false and makes the far pick, in DESRON 15's waters.)
    public static void AnOlderSavesSurgeGetsTheFarPick()
    {
        var (sim, his, far) = World();
        var (_, region) = Beside(sim, his, far);
        DueNow(sim, warned: true, near: true);
        Round(sim);
        Surge s = R(sim).Surge;
        Assert.True(s != null && s.Near && !s.Begun, $"(a near surge planned, not begun: near {s?.Near}, begun {s?.Begun})");
        (s.AimedAt, s.Region, s.NearHim) = (default, null, false);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p9r31" };
        string json = CampaignSave.Write(sim.State, header);
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"(Near|NearHim)\"\\s*:\\s*(true|false)", "");
        Assert.True(old != json && !old.Contains("\"Near\"") && !old.Contains("\"NearHim\""), "(the two fields taken out of the save)");
        Surge Loaded(string text)
        {
            CampaignState loaded = CampaignSave.Read(text, sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null, $"(loaded: {refused})");
            var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
            again.Weather.Sample = (p, utc) => default;
            again.State.Command.Sync(again.State);
            Surge first = R(again).Surge;
            Assert.True(first != null && !first.Begun && first.AimedAt == default, "(loaded planned, not aimed)");
            return Begun(again);
        }
        Surge asSaved = Loaded(json), older = Loaded(old);
        string farRegion = Rhythm.RegionKey(sim.State, far.Position);
        Assert.True(asSaved.Near && asSaved.NearHim && asSaved.Region == region, $"(as saved: beside him in {region}: {asSaved.Region}, taken {asSaved.NearHim})");
        Assert.True(!older.Near && !older.NearHim && older.Region == farRegion, $"an older save's surge: the far pick in {farRegion}: {older.Region} (near {older.Near}, taken {older.NearHim})");
    }

    // (A wrong warning of it names a neighbouring region outside his command only: the surge aimed next to his post's sector, the
    // report hour run for 300 surges (each its own once-key); some reports wrong, none naming his sector. Fails with
    // IntelReports.SurgeWrongOutsideHim off.)
    public static void AWrongSurgeWarningStaysOutsideHisCommand()
    {
        var (sim, _, _) = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        string postRegion = tree.SectorOf(tree.PlayerNode)?.SectorId;
        SectorMap map = state.Sectors;
        string next = map.Neighbours(map.Index(postRegion)).Select(i => map.SectorIds[i])
            .FirstOrDefault(id => id != postRegion && IntelWarnings.OutsideHisCommand(state, new IntelReport { Warning = WarningKind.Peak, Area = map.Labels[map.Index(id)] }));
        Assert.True(next != null, $"(a region next to his post's sector {postRegion}, outside his command)");
        string his = IntelReports.SeaName(state, postRegion);
        R(sim).Peak = null;
        state.IntelReports ??= new ReportBook();
        var seen = new HashSet<IntelReport>();
        for (int i = 0; i < 300; i++)
        {
            R(sim).Surge = new Surge { N = i, PlannedAt = state.Now.AddMinutes(-1 - i), Due = state.Now.AddHours(Rhythm.WarnAheadHours), AimedAt = state.Now, Warned = true, Region = next };
            state.IntelReports.NextTick = default;
            sim.GradedReports.Update();
            foreach (IntelReport r in state.IntelReports.Of(Blue).Reports.Where(r => r.Warning == WarningKind.Peak))
                seen.Add(r);
        }
        List<IntelReport> wrong = seen.Where(r => r.Wrong).ToList();
        Assert.True(wrong.Count > 0, $"(some wrong: {wrong.Count} of {seen.Count})");
        Assert.True(wrong.All(r => r.Place != his && IntelWarnings.OutsideHisCommand(state, r)), $"none names his post's sector ({his}): {string.Join(", ", wrong.Select(r => r.Place).Distinct())}");
    }

    // ((His peaks unchanged; the battle elsewhere probably shifts the same numbering) Over 35 days on Easy, surges on or off:
    // his peaks (due, region) and the arrivals aimed at him (purpose, region, decided, due) the same (the template aside, as AlliedBrakeTests).
    // A guard: no switch of the surge touches his peak's planning (its battles' part is ASurgesLossesDoNotPutOffHisPeak's, which fails with
    // Rhythm.SurgeKeepsHisPeak off); this one fails if the surge ever leaks onto what he meets.)
    public static void TheSurgeLeavesWhatHeMeetsAlone()
    {
        string Run(bool on, out int begun)
        {
            bool was = Rhythm.SurgesOn;
            Rhythm.SurgesOn = on;
            try
            {
                var (sim, his, _) = World(Difficulty.Easy);
                var surges = new HashSet<int>();
                var peaks = new List<string>();
                for (int i = 0; i < 35 * 48; i++)
                {
                    R(sim).LastBattle = sim.State.Now;
                    Later(sim);
                    if (R(sim).Surge is Surge s && s.Begun)
                        surges.Add(s.N);
                    if (R(sim).Peak is Peak p && !peaks.Contains($"{p.Due:yyyyMMddHHmm}@{p.Region}"))
                        peaks.Add($"{p.Due:yyyyMMddHHmm}@{p.Region}");
                }
                begun = surges.Count;
                IEnumerable<string> at = Ai(sim).Arrivals.Where(a => a.TargetId == his.Id).Select(a => $"{a.Purpose}:{a.Region}:{a.Decided:yyyyMMddHHmm}:{a.Due:yyyyMMddHHmm}");
                return $"peaks [{string.Join(" ", peaks)}] at him [{string.Join(" ", at)}]";
            }
            finally
            {
                Rhythm.SurgesOn = was;
            }
        }
        string with = Run(true, out int begunWith), without = Run(false, out _);
        Assert.True(begunWith >= 1, $"(a surge came: {begunWith})");
        Assert.True(with == without, $"what he meets, the same:\n with    {with}\n without {without}");
    }

    // --- F3: how strong ---------------------------------------------------------------------------------------------------------

    // In its 24 h the allied groups of its region at the peak's factor; his own share untouched.
    public static void TheSurgeHitsOnlyAllies()
    {
        var (sim, his, ally) = World();
        RhythmTests.RhythmOf(sim).Measure(Red, Ai(sim));
        HisGroup mine = RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, his.Position)).Groups.First(g => g.Id == his.Id);
        double hisShare = mine.Share, hisTop = mine.Top;
        DueNow(sim);
        Surge s = Begun(sim);
        RhythmTests.RhythmOf(sim).Measure(Red, Ai(sim));
        HisGroup a = RhythmTests.Pace(sim, s.Region).Groups.First(g => g.Id == ally.Id);
        double factor = Rhythm.Of(sim.State).PeakFactor * AlliedWar.BrakeFactor(sim.State);
        Assert.True(Math.Abs(a.Share - factor * a.Counted) < 1e-9 && Math.Abs(a.Top - factor * a.Counted) < 1e-9, $"DESRON 15 at the peak's factor: {a.Share / a.Counted:0.00}");
        HisGroup me = RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, his.Position)).Groups.First(g => g.Id == his.Id);
        Assert.True(Rhythm.DayShare(sim.State, Red, Rhythm.RegionKey(sim.State, his.Position), Rhythm.Of(sim.State)) * me.Counted == me.Share && me.Top == hisTop,
                    $"his own group at its everyday share ({me.Share:0.00}, was {hisShare:0.00} on another day)");
    }

    // A first lost fight does not end it: Back's quiet in its region lets the enemy on during it.
    public static void ALostFirstFightDoesNotEndTheSurge()
    {
        var (sim, _, _) = World();
        DueNow(sim);
        Surge s = Begun(sim);
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, sim.State.Sectors.Labels[sim.State.Sectors.Index(s.Region)], null, null, enemyLost: true);
        Assert.True(Rhythm.Quiet(sim.State, Ai(sim), s.Region), "(the enemy lost a fight there: its quiet)");
        Assert.True(Rhythm.Allows(sim.State, Ai(sim), s.Region, 1, 999999, asw: false, commit: false), "the surge goes on in its quiet");
    }

    // --- F4 and F6: its battles ---------------------------------------------------------------------------------------------------

    private static (BattlePlan Plan, HashSet<string> Destroyed) Fight(CampaignSim sim, TaskForce ally, int allied, int enemy)
    {
        var plan = new BattlePlan();
        var destroyed = new HashSet<string>();
        foreach (Hull h in ally.Ships)
            plan.Units.Add(new BattleUnit { SideId = Blue, Hull = h, TaskForce = ally, Kind = BattleUnitKind.Ship, Tag = "b" + h.Id, UnitIni = h.UnitIni });
        foreach (Hull h in ally.Ships.Take(allied))
            destroyed.Add("b" + h.Id);
        TaskForce red = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count >= enemy && t.Ships.All(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
        foreach (Hull h in red.Ships)
            plan.Units.Add(new BattleUnit { SideId = Red, Hull = h, TaskForce = red, Kind = BattleUnitKind.Ship, Tag = "r" + h.Id, UnitIni = h.UnitIni });
        foreach (Hull h in red.Ships.Take(enemy))
            destroyed.Add("r" + h.Id);
        return (plan, destroyed);
    }

    // Its losses never move his peak: no heavy loss of his, no last battle (the lull) from it.
    public static void ASurgesLossesDoNotPutOffHisPeak()
    {
        var (sim, _, ally) = World();
        DueNow(sim);
        Surge s = Begun(sim);
        DateTime loss = R(sim).HisLossAt, last = R(sim).LastBattle;
        var (plan, destroyed) = Fight(sim, ally, ally.Ships.Count, 1);
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, ally.Position, plan, destroyed, enemyLost: false);
        Assert.True(R(sim).HisLossAt == loss && R(sim).LastBattle == last, $"his peak's records untouched ({R(sim).HisLossAt}, {R(sim).LastBattle})");
        Assert.True(s.Battles == 1, "(counted as its battle)");
    }

    // When it is over, one Routine line with its losses, counted from its battles; no stop.
    public static void TheSurgeLineCountsItsLosses()
    {
        var (sim, _, ally) = World();
        DueNow(sim);
        Surge s = Begun(sim);
        var (plan, destroyed) = Fight(sim, ally, 1, 2);
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, ally.Position, plan, destroyed, enemyLost: false);
        int before = sim.State.Messages.Count;
        while (sim.State.Now < s.Due.AddHours(Rhythm.PeakHours))
            Later(sim);
        List<SideMessage> lines = sim.State.Messages.Skip(before).Where(m => m.Text.StartsWith("Heavy fighting")).ToList();
        string sea = IntelReports.SeaName(sim.State, s.Region);
        sea = sea.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? sea.Substring(4) : sea;
        string want = $"Heavy fighting in the {sea}: the 7th Fleet North lost 1 ship, the enemy 2.";
        Assert.True(lines.Count == 1 && lines[0].Text == want && lines[0].Kind == MessageKind.Battle && lines[0].Level == MessageLevel.Routine,
                    $"the line, once: {string.Join(" | ", lines.Select(l => $"{l.Kind}/{l.Level}: {l.Text}"))} (want {want})");
        Assert.True(R(sim).Surge == null && R(sim).LastSurgeDue == s.Due, "over");
        Assert.True(Rhythm.SurgeLine("the Sea of Japan", "BALTAP", 3, 0) == "Heavy fighting in the Sea of Japan: the BALTAP lost 3 ships, the enemy 0.", "(the wording)");
    }

    // No battle fought in it: no line.
    public static void AQuietSurgeTellsNothing()
    {
        var (sim, _, _) = World();
        DueNow(sim);
        Surge s = Begun(sim);
        int before = sim.State.Messages.Count;
        while (sim.State.Now < s.Due.AddHours(Rhythm.PeakHours))
            Later(sim);
        Assert.True(R(sim).Surge == null && sim.State.Messages.Skip(before).All(m => !m.Text.StartsWith("Heavy fighting")), "over, untold");
    }

    // (A battle in it where nothing sank on either side: no "Heavy fighting ... lost 0 ships, the enemy 0." Fails with
    // Rhythm.SurgeToldOnlyOnLosses off.)
    public static void ASurgeWithNothingSunkTellsNothing()
    {
        var (sim, _, ally) = World();
        DueNow(sim);
        Surge s = Begun(sim);
        var (plan, destroyed) = Fight(sim, ally, 0, 0);
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, ally.Position, plan, destroyed, enemyLost: false);
        Assert.True(s.Battles == 1, "(a battle fought in it)");
        int before = sim.State.Messages.Count;
        while (sim.State.Now < s.Due.AddHours(Rhythm.PeakHours))
            Later(sim);
        List<string> lines = sim.State.Messages.Skip(before).Where(m => m.Text.StartsWith("Heavy fighting")).Select(m => m.Text).ToList();
        Assert.True(R(sim).Surge == null && lines.Count == 0, $"over, untold: {string.Join(" | ", lines)}");
    }

    // (He joins its battle and loses a ship: the line counts the allies' losses only, never naming his fleet for his own. Fails with
    // Rhythm.SurgeCountsOnlyAllies off.)
    public static void HisOwnLossesInItAreNotTheAllies()
    {
        var (sim, his, ally) = World();
        DueNow(sim);
        Surge s = Begun(sim);
        var (plan, destroyed) = Fight(sim, ally, 0, 1);
        foreach (Hull h in his.Ships)
            plan.Units.Add(new BattleUnit { SideId = Blue, Hull = h, TaskForce = his, Kind = BattleUnitKind.Ship, Tag = "h" + h.Id, UnitIni = h.UnitIni });
        destroyed.Add("h" + his.Ships[0].Id);
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, ally.Position, plan, destroyed, enemyLost: false);
        int before = sim.State.Messages.Count;
        while (sim.State.Now < s.Due.AddHours(Rhythm.PeakHours))
            Later(sim);
        List<string> lines = sim.State.Messages.Skip(before).Where(m => m.Text.StartsWith("Heavy fighting")).Select(m => m.Text).ToList();
        string sea = IntelReports.SeaName(sim.State, s.Region);
        sea = sea.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? sea.Substring(4) : sea;
        string want = $"Heavy fighting in the {sea}: the 7th Fleet North lost 0 ships, the enemy 1.";
        Assert.True(lines.Count == 1 && lines[0] == want, $"the allies' losses only: {string.Join(" | ", lines)} (want {want})");
    }

    // --- F5: warned -------------------------------------------------------------------------------------------------------------

    // A warned surge: one report when it is aimed, through P7's rule for a place outside his command: a Routine line, no alert, no stop.
    public static void TheSurgeIsWarnedOutsideHisCommand()
    {
        var (sim, _, _) = World();
        DueNow(sim, warned: true);
        Round(sim);
        Surge s = R(sim).Surge;
        Assert.True(s != null && s.Warned && s.AimedAt == sim.State.Now && s.Due == sim.State.Now.AddHours(Rhythm.WarnAheadHours), $"(aimed with its 12 h lead: {s?.AimedAt}, due {s?.Due})");
        int before = sim.State.Messages.Count;
        sim.State.IntelReports ??= new ReportBook();
        sim.State.IntelReports.NextTick = default;
        sim.GradedReports.Update();
        sim.State.IntelReports.NextTick = default;
        sim.GradedReports.Update();
        List<IntelReport> reports = sim.State.IntelReports.Of(Blue).Reports.Where(r => r.Warning == WarningKind.Peak).ToList();
        List<SideMessage> told = sim.State.Messages.Skip(before).Where(m => m.IntelReport != 0).ToList();
        Assert.True(reports.Count == 1 && told.Count == 1, $"one report, one line: {reports.Count}, {told.Count}");
        SideMessage line = told[0];
        Assert.True(line.Text.StartsWith("Outside your command: intelligence warns of enemy forces massing in") && line.Level == MessageLevel.Routine && !line.IntelWarning,
                    $"a Routine line outside his command, no alert: {line.Level} {line.Text}");
        Assert.True(IntelWarnings.OutsideHisCommand(sim.State, reports[0]), $"(it names a place outside his command, wrong or right: {reports[0].Place}, wrong {reports[0].Wrong})");
    }

    // --- Save, and where it never runs ------------------------------------------------------------------------------------------

    internal static CampaignSim Reloaded(CampaignSim sim)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p9f" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        // ((1.0.1 packages 6 and 7) The tests' cap and far-sea switches are never saved: kept as the world had them (the submarine share,
        // under the cap, would otherwise hold the reloaded game alone).)
        loaded.NoShipCap = sim.State.NoShipCap;
        loaded.NoFarSea = sim.State.NoFarSea;
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        return again;
    }

    public static void ASurgeReplaysAcrossASave()
    {
        var (sim, _, ally) = World();
        DueNow(sim, warned: true);
        Round(sim);
        CampaignSim again = Reloaded(sim);
        Surge a = R(sim).Surge, b = R(again).Surge;
        Assert.True(b != null && a.Due == b.Due && a.Region == b.Region && a.Warned == b.Warned && a.AimedAt == b.AimedAt && R(again).Surges == R(sim).Surges && R(again).SurgeFrom == R(sim).SurgeFrom
                    && a.Near == b.Near && a.NearHim == b.NearHim,
                    "the surge is saved as decided");
        Surge x = Begun(sim), y = Begun(again);
        Assert.True(x.Due == y.Due && x.Region == y.Region, "and plays the same");
        // (Saved during its 24 h after a battle: its losses, battles, put-offs and the side's surge records kept, the same line told.)
        var (plan, destroyed) = Fight(sim, ally, 1, 2);
        Rhythm.AfterBattle(sim.State, sim.Catalog, Red, ally.Position, plan, destroyed, enemyLost: false);
        CampaignSim third = Reloaded(sim);
        Surge s = R(sim).Surge, t = R(third).Surge;
        Assert.True(t != null && t.Begun == s.Begun && t.Battles == s.Battles && t.EnemyLost == s.EnemyLost && t.PutOff == s.PutOff && t.Told == s.Told
                    && string.Join(",", t.Lost.Select(l => $"{l.Key}={l.Value}")) == string.Join(",", s.Lost.Select(l => $"{l.Key}={l.Value}"))
                    && R(third).LastSurgeDue == R(sim).LastSurgeDue && R(third).SurgesSkipped == R(sim).SurgesSkipped,
                    $"its battle's records saved: {t?.Battles} battles, {t?.EnemyLost} enemy, [{string.Join(",", t?.Lost.Select(l => $"{l.Key}={l.Value}") ?? new string[0])}]");
        string Line(CampaignSim run)
        {
            int before = run.State.Messages.Count;
            DateTime end = R(run).Surge.Due.AddHours(Rhythm.PeakHours);
            while (run.State.Now < end)
                Later(run);
            return string.Join(" | ", run.State.Messages.Skip(before).Where(m => m.Text.StartsWith("Heavy fighting")).Select(m => m.Text));
        }
        string told = Line(sim), toldAgain = Line(third);
        Assert.True(told.Length > 0 && told == toldAgain, $"the same line told: '{told}' / '{toldAgain}'");
    }

    public static void NoSurgeInTheatreCommanderOrAtTheTheatrePost()
    {
        var (sim, _, _) = World();
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.Root, tell: false) == null, "(the theatre post)");
        DueNow(sim);
        for (int i = 0; i < 4; i++)
            Later(sim);
        Assert.True(R(sim).Surge == null, "none at the theatre post");
        CampaignSim theatre = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.TheatreCommander);
        DueNow(theatre);
        for (int i = 0; i < 4; i++)
            Later(theatre);
        Assert.True(R(theatre).Surge == null, "none in Theatre Commander");
    }
}
