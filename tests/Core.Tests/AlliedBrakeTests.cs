using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P9, package E, "P9. The war around the player": a soft brake both ways: the enemy presses the
// side that is winning a little harder and the side that is losing a little less; the soft brake never changes what his
// own command meets) The brake in the rhythm's measure, on a real Career start (East Asia 1985, "Philippine Sea, east of Samar", a US captain
// with PHM Squadron 1, red taken over): his task force at sea off Samar, DESRON 15 (7th Fleet North) at sea off Yokosuka.
internal static class AlliedBrakeTests
{
    private const string Blue = "blue", Red = "red";

    private static (CampaignSim Sim, TaskForce His, TaskForce Ally) World(CampaignSim sim = null)
    {
        sim ??= CarryOnTests.World();
        CampaignState state = sim.State;
        TaskForce his = state.TaskForces.First(t => t.Id == state.Command.PlayerNode.MoverId);
        GeoPoint home = his.PortId != null ? state.Position(state.Base(his.PortId)) : his.Position;
        RhythmTests.AtSea(sim, his.Name, RhythmTests.Open(sim, home, 60));
        TaskForce ally = RhythmTests.AtSea(sim, "DESRON 15", RhythmTests.Open(sim, state.Position(state.Base("yokosuka")), 80));
        state.Command.Sync(state);
        return (sim, his, ally);
    }

    private static (HisGroup Group, RegionPace Pace) Measured(CampaignSim sim, TaskForce t)
    {
        RhythmTests.RhythmOf(sim).Measure(Red, RhythmTests.Ai(sim));
        RegionPace p = RhythmTests.Pace(sim, Rhythm.RegionKey(sim.State, t.Position));
        return (p.Groups.First(g => g.Id == t.Id), p);
    }

    private static void Swing(CampaignSim sim, double by) => WarWill.TestSet(sim.State, Blue, WarWill.StartOf(sim.State, Blue) + by);

    private static bool Same(double a, double b) => Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Abs(a));

    // (E1) His side ahead: the allied group's share, top and floor 1.4 times, its region's allied part with it.
    public static void TheEnemyPressesTheWinningSideHarder()
    {
        var (sim, _, ally) = World();
        var (even, evenPace) = Measured(sim, ally);
        double share = even.Share, top = even.Top, least = even.Least, regionShare = evenPace.Share, regionTop = evenPace.Top, mine = evenPace.Mine;
        Swing(sim, 20);
        Assert.True(AlliedWar.Lead(sim.State) == 1, "(his side ahead)");
        var (ahead, aheadPace) = Measured(sim, ally);
        Assert.True(Same(ahead.Share, 1.4 * share) && Same(ahead.Top, 1.4 * top) && Same(ahead.Least, 1.4 * least),
                    $"the allied group's share, top and floor at 1.4: {ahead.Share / share:0.000}, {ahead.Top / top:0.000}, {ahead.Least / least:0.000}");
        Assert.True(mine == 0 && Same(aheadPace.Share, 1.4 * regionShare) && Same(aheadPace.Top, 1.4 * regionTop), "its region's (all allied) share and top with it");
    }

    // (E1) His side behind: 0.6 times.
    public static void TheEnemyPressesTheLosingSideLess()
    {
        var (sim, _, ally) = World();
        var (even, _) = Measured(sim, ally);
        double share = even.Share, top = even.Top, least = even.Least;
        Swing(sim, -20);
        Assert.True(AlliedWar.Lead(sim.State) == -1, "(his side behind)");
        var (behind, _) = Measured(sim, ally);
        Assert.True(Same(behind.Share, 0.6 * share) && Same(behind.Top, 0.6 * top) && Same(behind.Least, 0.6 * least),
                    $"the allied group's share, top and floor at 0.6: {behind.Share / share:0.000}, {behind.Top / top:0.000}, {behind.Least / least:0.000}");
    }

    // (E1) His own command's numbers never change, ahead or behind; a region where a group of his is at sea stays as before P9, the
    // ally there and the region's totals too (AlliedWar.BrakeSparesHisRegions); DESRON 15 far off braked all the same.
    public static void HisOwnShareIsUntouched()
    {
        var (sim, his, far) = World();
        double farShare = Measured(sim, far).Group.Share;
        CampaignState state = sim.State;
        // (An allied group beside him: the first allied group with no capital ship, at sea 20 nm off him.)
        TaskForce beside = state.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Id != his.Id && t.Name != "DESRON 15" && state.Command.NodeOf(t.Id) is CommandNode n && !state.Command.Inside(n)
                                                       && t.Ships.Count > 0 && !t.Ships.Any(h => BattleImportance.IsCapital(sim.Catalog, h)));
        RhythmTests.AtSea(sim, beside.Name, GeoPoint.Offset(his.Position, 90, 20));
        state.Command.Sync(state);
        var (g0, p0) = Measured(sim, his);
        (double Share, double Top, double Least, double Mine, double Allied, double RegionShare, double RegionTop) even = (g0.Share, g0.Top, g0.Least, p0.Mine, p0.Groups.First(g => g.Id == beside.Id).Share, p0.Share, p0.Top);
        foreach (double by in new[] { 20.0, -20.0 })
        {
            Swing(sim, by);
            var (g, p) = Measured(sim, his);
            double f = by > 0 ? 1.4 : 0.6;
            Assert.True(g.Share == even.Share && g.Top == even.Top && g.Least == even.Least && p.Mine == even.Mine, $"his group's share, top and floor untouched ({by:+0;-0})");
            // (The ally beside him is not braked either: what is sent at it fills the region's total his groups read.)
            Assert.True(p.Groups.First(x => x.Id == beside.Id).Share == even.Allied, $"the ally in his region unbraked ({f})");
            Assert.True(Same(Measured(sim, far).Group.Share, f * farShare), $"DESRON 15, far off, braked ({by:+0;-0})");
            Assert.True(p.Share == even.RegionShare && p.Top == even.RegionTop, $"the region's share and top, which fill his groups first, unbraked ({by:+0;-0}): {p.Share / even.RegionShare:0.000}");
        }
    }

    // (E1, question 1) What his command meets is the same over a seeded fortnight, brake on or off: the same arrivals aimed at his task force
    // (as many, of the same purpose, in the same region, decided and due at the same minute), the same peaks; the allies' share braked meanwhile.
    // (Not the template each is drawn from: the cast numbers its draws side-wide (Cast.Decide's seed, SideAiState.ArrivalsMade), so an allied
    // arrival more or less before one of his can change which kind of group his is, never its time, place or purpose. Told to him.)
    public static void HisCommandMeetsTheSameOverAFortnight()
    {
        string Run(double swing, out double allied)
        {
            var (sim, his, ally) = World();
            Swing(sim, swing);
            SideAiState ai = RhythmTests.Ai(sim);
            var peaks = new List<string>();
            allied = 0;
            for (int i = 0; i < 14 * 48; i++)
            {
                sim.State.Now = sim.State.Now.AddHours(CampaignAI.PlanEveryHours);
                RhythmTests.RhythmOf(sim).Run(Red, ai);
                if (ai.Rhythm.Peak is Peak p && !peaks.Contains($"{p.Due:yyyyMMddHHmm}@{p.Region}"))
                    peaks.Add($"{p.Due:yyyyMMddHHmm}@{p.Region}");
                if (ai.Rhythm.Pace.Values.SelectMany(x => x.Groups).FirstOrDefault(g => g.Id == ally.Id) is HisGroup a)
                    allied += a.Share;
            }
            IEnumerable<string> at = ai.Arrivals.Where(a => a.TargetId == his.Id)
                .Select(a => $"{a.Purpose}:{a.Region}:{a.Decided:yyyyMMddHHmm}:{a.Due:yyyyMMddHHmm}");
            return $"{ai.Arrivals.Count(a => a.TargetId == his.Id)} at him [{string.Join(" ", at)}] peaks [{string.Join(" ", peaks)}]";
        }
        string even = Run(0, out double evenAllied), ahead = Run(20, out double aheadAllied), behind = Run(-20, out double behindAllied);
        Assert.True(Same(aheadAllied, 1.4 * evenAllied) && Same(behindAllied, 0.6 * evenAllied), $"(the brake at work on the ally: {aheadAllied / evenAllied:0.000}, {behindAllied / evenAllied:0.000})");
        Assert.True(even == ahead && even == behind, $"what his command meets, the same:\n even   {even}\n ahead  {ahead}\n behind {behind}");
        Assert.True(even.Contains("@"), $"(peaks came: {even})");
    }

    // (The same with an allied group in his own region, 20 nm off him, over a seeded week of red's whole
    // plan round (CampaignAI.Update: the rhythm, the cast and the commander's SendToShare), nothing moving: the arrivals aimed at him (purpose,
    // region, decided, due) and the chases sent at him (when given, how many) the same with the brake on and off, ahead and behind. Fails with
    // AlliedWar.BrakeSparesHisRegions off. (The template aside, as above.)
    public static void HisCommandMeetsTheSameBesideAnAlly()
    {
        string Run(double swing)
        {
            var (sim, his, _) = World();
            CampaignState state = sim.State;
            // (Every other allied group in port, DESRON 15 too: no braked ally elsewhere whose arrivals would shift the side-wide template
            // numbering (with the commander's round a different template's strength moves later sends too); this test
            // holds the region rule alone.)
            GeoPoint off = his.Position;
            RhythmTests.AllHome(sim);
            RhythmTests.AtSea(sim, his.Name, off);
            // (The largest allied surface group, so that its part of the region weighs more than his.)
            TaskForce beside = state.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && t.Id != his.Id && state.Command.NodeOf(t.Id) is CommandNode n && !state.Command.Inside(n)
                                                           && t.Ships.Count > 0 && !t.Ships.Any(h => sim.Catalog.IsSubmarine(h.UnitIni)))
                .OrderByDescending(t => t.Ships.Count).ThenBy(t => t.Id).First();
            RhythmTests.AtSea(sim, beside.Name, GeoPoint.Offset(his.Position, 90, 20));
            state.Command.Sync(state);
            Assert.True(Rhythm.RegionKey(state, beside.Position) == Rhythm.RegionKey(state, his.Position), $"(the ally, {beside.Name}, in his region)");
            Swing(sim, swing);
            SideAiState ai = RhythmTests.Ai(sim);
            var chases = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < 14 * 48; i++)
            {
                state.Now = state.Now.AddHours(CampaignAI.PlanEveryHours);
                ai.NextPlan = state.Now;
                // (His side's commanders hold their plans: they would sail the allies again, braked elsewhere.)
                (state.Command.Memory ??= new SideAiState { SideId = Blue }).NextPlan = DateTime.MaxValue;
                sim.AI.Update();
                foreach (InterceptTask chase in ai.Tasks.OfType<InterceptTask>().Where(t => t.TargetId == his.Id))
                    chases.Add($"{chase.Since:yyyyMMddHHmm}:{chase.MoverId}");
            }
            IEnumerable<string> at = ai.Arrivals.Where(a => a.TargetId == his.Id).Select(a => $"{a.Purpose}:{a.Region}:{a.Decided:yyyyMMddHHmm}:{a.Due:yyyyMMddHHmm}");
            // (By when given and how many: an arrival's group takes the next id side-wide, so its number may differ.)
            IEnumerable<string> given = chases.GroupBy(c => c.Split(':')[0]).Select(g => $"{g.Key}x{g.Count()}");
            return $"{ai.Arrivals.Count(a => a.TargetId == his.Id)} at him [{string.Join(" ", at)}] chases [{string.Join(" ", given)}]";
        }
        // (Brake on against brake off at the same war will: the swing itself moves other things, the deliveries' pace among them.)
        string Off(double swing)
        {
            bool was = AlliedWar.BrakeOn;
            AlliedWar.BrakeOn = false;
            try { return Run(swing); }
            finally { AlliedWar.BrakeOn = was; }
        }
        foreach (double swing in new[] { 20.0, -20.0 })
        {
            string on = Run(swing), off = Off(swing);
            Assert.True(on == off, $"what his command meets beside an ally, brake on or off ({swing:+0;-0}):\n on  {on}\n off {off}");
            Assert.True(!on.StartsWith("0 at him [] chases []"), $"(something came at him: {on})");
        }
    }

    // (E1) Outside Career nothing changes.
    public static void TheBrakeIsOffOutsideCareer()
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.TheatreCommander);
        TaskForce ally = RhythmTests.AtSea(sim, "DESRON 15", RhythmTests.Open(sim, sim.State.Position(sim.State.Base("yokosuka")), 80));
        sim.State.Command.Sync(sim.State);
        double share = Measured(sim, ally).Group.Share;
        Swing(sim, 20);
        Assert.True(AlliedWar.BrakeFactor(sim.State) == 1 && Measured(sim, ally).Group.Share == share, "Theatre Commander: no brake");
    }

    // (E1) Nor at the theatre post.
    public static void TheBrakeIsOffAtTheTheatrePost()
    {
        var (sim, _, ally) = World();
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.Root, tell: false) == null, "(the theatre post)");
        double share = Measured(sim, ally).Group.Share;
        Swing(sim, 20);
        Assert.True(AlliedWar.BrakeFactor(sim.State) == 1 && Measured(sim, ally).Group.Share == share, "the theatre post: no brake");
    }

    // (1.0.1, rankPace: 30 % at Captain, shrinking each rank, gone at Vice Admiral; Career only) While he is a junior
    // Career officer the enemy presses the allies less (the brake times 0.7 at Captain, 0.8, 0.9, then 1 from Vice Admiral; his own group
    // never), and the enemy's divisions fight that much weaker (his own side's not).
    public static void TheEnemyPressesTheAlliesLessWhileHeIsJunior()
    {
        var (sim, his, ally) = World();
        CampaignState state = sim.State;
        Assert.True(AlliedWar.Lead(state) == 0 && PlayerCommander.RankIndex(state) == 0, "(even, a Captain)");
        double eased = Measured(sim, ally).Group.Share, hisShare = Measured(sim, his).Group.Share;
        double plain, hisPlain;
        AlliedWar.RankPaceOn = false;
        try
        {
            plain = Measured(sim, ally).Group.Share;
            hisPlain = Measured(sim, his).Group.Share;
        }
        finally
        {
            AlliedWar.RankPaceOn = true;
        }
        Assert.True(Same(eased, 0.7 * plain) && hisShare == hisPlain, $"at Captain the ally at 0.7 ({eased / plain:0.000}), his own group untouched");
        foreach ((int rank, double factor) in new[] { (0, 0.7), (1, 0.8), (2, 0.9), (3, 1.0), (4, 1.0) })
        {
            state.CareerProgress.Rank = rank;
            Assert.True(PlayerCommander.RankIndex(state) == rank && Same(AlliedWar.BrakeFactor(state), factor) && Same(1 - AlliedWar.RankEase(state), factor),
                        $"rank {rank}: {AlliedWar.BrakeFactor(state):0.00}");
        }
        // The land: the enemy's divisions at 0.7 at Captain, his side's as they were.
        state.CareerProgress.Rank = 0;
        LandBattle land = sim.Fronts.Battle;
        land.Prepare();
        DivisionState red = land.Theatres.SelectMany(t => t.Divisions).First(d => d.SideId == Red), blue = land.Theatres.SelectMany(t => t.Divisions).First(d => d.SideId == Blue);
        land.ReadRankEase();
        double redEased = land.SupplyFactorOf(red), blueEased = land.SupplyFactorOf(blue);
        AlliedWar.RankPaceOn = false;
        try
        {
            land.ReadRankEase();
            Assert.True(Same(redEased, 0.7 * land.SupplyFactorOf(red)) && Same(blueEased, land.SupplyFactorOf(blue)),
                        $"the enemy's division at 0.7 ({redEased / land.SupplyFactorOf(red):0.000}), ours untouched");
        }
        finally
        {
            AlliedWar.RankPaceOn = true;
        }
        // Theatre Commander: none.
        CampaignSim tc = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.TheatreCommander);
        Assert.True(AlliedWar.RankEase(tc.State) == 0, "Theatre Commander: no ease");
    }
}
