using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P7, package B, warnings and intelligence, rules 2 and 3: only peaks and landings are warned of, as intelligence; hours for
// attacks; graded, as intelligence is today; after a peak warning the sea area stays as warned, but the peak can still be put off a
// day) The game master's peaks, warned of, on East Asia 1985 as the mod ships it (its sea
// regions): a warned peak gets ONE graded report about 12 hours before its due time, when its region is fixed; it may still be put off (his heavy
// loss, nothing of his at sea there), so a warning can come and nothing follow; a peak planned late still has its 12 hours; an anchored peak and
// an unwarned one are silent; a wrong report names a neighbouring region; the shares follow the difficulty.
internal static class PeakWarningTests
{
    private const string Red = "red", Blue = "blue";

    private static void Round(CampaignSim sim)
    {
        RhythmTests.Ai(sim).Rhythm.Through = default;
        RhythmTests.RhythmOf(sim).Run(Red, RhythmTests.Ai(sim));
    }

    // The next report hour's look (the clock as it stands).
    private static void Look(CampaignSim sim)
    {
        sim.State.IntelReports ??= new ReportBook();
        sim.State.IntelReports.NextTick = default;
        sim.GradedReports.Update();
    }

    private static List<IntelReport> Warnings(CampaignSim sim) =>
        (sim.State.IntelReports?.Of(Blue).Reports ?? new List<IntelReport>()).Where(r => r.Warning == WarningKind.Peak).ToList();

    private static string All(CampaignSim sim) => string.Join(" | ", Warnings(sim).Select(r => $"{r.Grade} {r.At:dd HH:mm} {r.Place}: {r.Text}"));

    private static string SeaName(CampaignSim sim, string region) => sim.State.Definition.sectors.First(s => s.id == region).name;

    // East Asia, Midway at sea in a region of red's own waters, red's groups busy, day 5; red's last battle `quietHours` ago (a lull's peak due
    // LullHours + LullDueHours after it: 72 - quietHours from now). One round: the peak planned. `warned`: its roll set by hand.
    private static (CampaignSim Sim, Peak Peak, string Region) Planned(bool warned, double quietHours = 50, Difficulty difficulty = Difficulty.Normal)
    {
        CampaignSim sim = RhythmTests.EastAsia(difficulty);
        SideAiState ai = RhythmTests.Ai(sim);
        var (region, at) = RhythmTests.RedWaters(sim);
        RhythmTests.AtSea(sim, "CVBG Midway", at);
        RhythmTests.Busy(sim);
        sim.State.Now = sim.State.Definition.start.AddDays(5);
        ai.Rhythm.LastBattle = sim.State.Now.AddHours(-quietHours);
        // ((P7 fix) The roll decides the aim when it is planned: set through the game's seed.)
        RhythmTests.RollPeakWarned(sim, warned);
        Round(sim);
        Peak peak = ai.Rhythm.Peak;
        Assert.True(peak != null && peak.Region == region && peak.Warned == warned, $"(a peak planned in Midway's region: {peak?.Region}, warned {peak?.Warned})");
        return (sim, peak, region);
    }

    // Another region of red's waters, open water at its label point, and that point.
    private static (string Region, GeoPoint At) Other(CampaignSim sim, string region)
    {
        SectorMap map = sim.State.Sectors;
        string other = map.SectorIds.First(r => r != region && sim.AI.Cast.OwnWaters(Red, r) && sim.Orders.Nav.IsOpenWater(map.Labels[map.Index(r)], NavGrid.OpenWaterDepthM));
        return (other, map.Labels[map.Index(other)]);
    }

    // (B1, B3) A warned peak planned a day ahead: aimed (its region fixed) at the first plan 12 hours before its due time, not before; one report at
    // the next report hour, marked a peak warning, naming the sea region by its name, no map circle, no group, an alert line; never a second one.
    public static void AWarnedPeakIsReportedTwelveHoursAhead()
    {
        var (sim, peak, region) = Planned(warned: true);
        Assert.True(peak.AimAtDue && peak.AimedAt == default && peak.Due > sim.State.Now.AddHours(Rhythm.WarnAheadHours), $"(planned more than 12 h ahead: due {peak.Due:dd HH:mm})");
        DateTime due = peak.Due;
        int areas = sim.State.IntelOf(Blue).ReportAreas.Count;
        for (DateTime t = sim.State.Now; t < due.AddHours(-Rhythm.WarnAheadHours - 0.5); t = t.AddHours(1))
        {
            sim.State.Now = t;
            Round(sim);
            Look(sim);
        }
        Assert.True(Warnings(sim).Count == 0 && peak.AimedAt == default, $"nothing before its 12-hour mark: {All(sim)}");
        sim.State.Now = due.AddHours(-Rhythm.WarnAheadHours);
        Round(sim);
        Assert.True(peak.AimedAt == sim.State.Now && !peak.AimAtDue && peak.Due == due && peak.Region == region, $"aimed at its 12-hour mark, its due kept ({peak.Due:dd HH:mm})");
        Look(sim);
        IntelReport warning = Warnings(sim).SingleOrDefault();
        Assert.True(warning != null, $"one warning: {All(sim)}");
        string sea = warning.Wrong ? warning.Place : SeaName(sim, region);
        Assert.True(warning.Place == sea && warning.Text.Contains($"in the {sea}") && warning.Text.Contains("enemy forces are"), $"names the sea region: {warning.Text}");
        Assert.True(warning.LandingStage == 0 && warning.MoverId == 0 && warning.BaseId == null && warning.Area is GeoPoint
                    && sim.State.IntelOf(Blue).ReportAreas.Count == areas, "no circle, no group, no base: the region's label point only");
        Assert.True(warning.Vague || warning.Text.Contains("expected within about"), warning.Text);
        SideMessage told = sim.State.Feed.LastOrDefault(m => m.IntelReport == warning.Id);
        Assert.True(told != null && told.IntelWarning && told.Level == MessageLevel.Alert && told.Kind == MessageKind.Contact && told.Text.StartsWith("Warning, "), $"an alert line: {told?.Text}");
        for (int i = 0; i < 6; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            Round(sim);
            Look(sim);
        }
        Assert.True(Warnings(sim).Count == 1, $"once: {All(sim)}");
    }

    // (B3) An unwarned peak: no report, from its planning through its 24 hours. ((P7 fix, rewritten to the restored rule) It is aimed
    // at its due time, as before P7 (K2), never 12 hours ahead.)
    public static void AnUnwarnedPeakIsNeverReported()
    {
        var (sim, peak, _) = Planned(warned: false);
        DateTime end = peak.Due.AddHours(Rhythm.PeakHours);
        bool under = false;
        for (; sim.State.Now < end; sim.State.Now = sim.State.Now.AddHours(1))
        {
            Round(sim);
            Look(sim);
            Assert.True(sim.State.Now >= peak.Due || peak.AimAtDue, $"not aimed before its due time ({sim.State.Now:dd HH:mm}, due {peak.Due:dd HH:mm})");
            under |= Rhythm.PeakUnderWay(sim.State, RhythmTests.Ai(sim)) == peak;
        }
        Assert.True(peak.AimedAt == default && !peak.AimAtDue && under, "(it was aimed at its due time and was under way)");
        Assert.True(Warnings(sim).Count == 0, $"silent: {All(sim)}");
        Assert.True(!sim.State.Feed.Any(m => m.IntelWarning), "no alert");
    }

    // (B1) Once aimed, its region never moves: Midway sails to another region and a small group of his stays, the peak begins where
    // it was warned of. With nothing of his left there at its due time it is put off a day, its region kept, and not warned again.
    public static void AWarnedPeaksRegionNeverMoves()
    {
        foreach (bool stays in new[] { true, false })
        {
            var (sim, peak, region) = Planned(warned: true);
            SideAiState ai = RhythmTests.Ai(sim);
            sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
            Round(sim);
            Look(sim);
            Assert.True(peak.AimedAt != default && Warnings(sim).Count == 1, $"(aimed and warned: {All(sim)})");
            var (other, there) = Other(sim, region);
            RhythmTests.AtSea(sim, "CVBG Midway", there);
            if (stays)
            {
                TaskForce small = sim.State.TaskForces.First(t => t.SideId == Blue && t.Name != "CVBG Midway" && t.Convoy == null && t.Ships.Count > 0 && !t.AtSea);
                RhythmTests.AtSea(sim, small.Name, sim.State.Sectors.Labels[sim.State.Sectors.Index(region)]);
            }
            DateTime due = peak.Due;
            for (int i = 0; i < 11; i++)
            {
                sim.State.Now = sim.State.Now.AddHours(1);
                Round(sim);
                Assert.True(peak.Region == region, $"its region kept while Midway is in {other}: {peak.Region}");
            }
            sim.State.Now = due;
            Round(sim);
            if (stays)
            {
                Assert.True(peak.Region == region && peak.Begun && Rhythm.PeakOn(sim.State, ai, region) && !Rhythm.PeakOn(sim.State, ai, other),
                            $"begins where it was warned of ({peak.Region}; Midway in {other})");
                continue;
            }
            Assert.True(ai.Rhythm.Peak == peak && peak.Region == region && !peak.Begun && peak.Due == sim.State.Now.AddDays(1) && peak.PutOff == 1
                        && Rhythm.PeakUnderWay(sim.State, ai) == null, $"nothing of his there: put off a day, its region kept ({peak.Region}, due {peak.Due:dd HH:mm})");
            Assert.True(ai.Rhythm.Peaks == 0 && !ai.Rhythm.QuietUntil.ContainsKey(region), "the week not used up");
            // ((P7 fix, rewritten: put off a day, not for ever) Through that day: its region kept, not warned again.)
            for (int i = 0; i < 23; i++)
            {
                sim.State.Now = sim.State.Now.AddHours(1);
                Round(sim);
                Look(sim);
            }
            Assert.True(ai.Rhythm.Peak == peak && Warnings(sim).Count == 1 && peak.Region == region, $"not warned again, its region still kept for the day: {All(sim)}");
        }
    }

    // (P7 fix: can still be put off a day) A warned peak whose region he leaves for good: put off one day; at
    // its next due time, still nothing of his there, it is dropped (not counted) and planned again by the existing rules, at Midway's region,
    // 12 hours ahead and warned again (its roll kept); a push comes within 5 days. Without the cap it would wait in the empty region for ever.
    public static void AWarnedPeakIsPutOffOnlyOnce()
    {
        var (sim, peak, region) = Planned(warned: true);
        SideAiState ai = RhythmTests.Ai(sim);
        sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
        Round(sim);
        Look(sim);
        Assert.True(peak.AimedAt != default && Warnings(sim).Count == 1, $"(aimed and warned: {All(sim)})");
        var (other, there) = Other(sim, region);
        RhythmTests.AtSea(sim, "CVBG Midway", there);
        DateTime start = sim.State.Now;
        string began = null;
        var log = new List<string>();
        for (DateTime t = start; t < start.AddDays(5) && began == null; t = t.AddHours(1))
        {
            sim.State.Now = t;
            Round(sim);
            Look(sim);
            if (ai.Rhythm.Peak is Peak p)
                log.Add($"{t:dd HH} {p.Region} due {p.Due:dd HH} put off {p.PutOff}{(p.Begun ? " begun" : "")}");
            if (Rhythm.PeakUnderWay(sim.State, ai) is Peak on)
                began = on.Region;
        }
        Assert.True(began == other, $"a push within 5 days, where he is ({began}; Midway in {other}): {string.Join(" | ", log.Distinct().Take(40))}");
        Assert.True(ai.Rhythm.Peak != peak && peak.EmptyPutOff == Rhythm.EmptyPutOffMost, $"the first dropped after one day's put-off ({peak.EmptyPutOff})");
        List<IntelReport> warnings = Warnings(sim);
        Assert.True(warnings.Count == 2 && (ai.Rhythm.Peak.Due - warnings[1].At).TotalHours >= Rhythm.WarnAheadHours - 1, $"warned again for the new push, 12 h ahead: {All(sim)}");
    }

    // (P7 fix) A wrong push warning names a neighbour by water, or none: a region with no neighbour (here one the map does not know)
    // gets no wrong name, never "any other" sector of the map.
    public static void AWrongPeakWarningNeverNamesAFarRegion()
    {
        var (sim, _, _) = Planned(warned: true);
        for (int seed = 1; seed <= 20; seed++)
            Assert.True(sim.GradedReports.WrongRegion("no_such_region", new Random(seed)) == null, "no neighbour: no wrong name");
    }

    // (B1: he has just taken a heavy loss) After the warning his heavy loss still puts it off two days, its region kept; nothing
    // brings it sooner.
    public static void AWarnedPeakMayOnlyBePutOff()
    {
        var (sim, peak, region) = Planned(warned: true);
        SideAiState ai = RhythmTests.Ai(sim);
        sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
        Round(sim);
        Look(sim);
        DateTime due = peak.Due;
        Assert.True(Warnings(sim).Count == 1, $"(warned: {All(sim)})");
        sim.State.Now = sim.State.Now.AddHours(6);
        ai.Rhythm.HisLossAt = sim.State.Now;
        Round(sim);
        Assert.True(peak.Due == sim.State.Now.AddDays(Rhythm.PutOffDays) && peak.Due > due && peak.Region == region && peak.PutOff == 1,
                    $"put off two days after his loss, its region kept ({peak.Due:dd HH:mm}, {peak.Region})");
        DateTime later = peak.Due;
        for (int i = 0; i < 40; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            Round(sim);
            Assert.True(peak.Due >= later && peak.Region == region, $"never sooner, never elsewhere ({peak.Due:dd HH:mm})");
        }
        Look(sim);
        Assert.True(Warnings(sim).Count == 1, $"not warned again: {All(sim)}");
    }

    // (B2, proposed) A lull's peak due an hour after it is planned: aimed now and due 12 hours from now, so a warned one is warned 12 hours ahead;
    // not under way meanwhile.
    public static void ALatePlannedPeakStillHasTwelveHours()
    {
        var (sim, peak, _) = Planned(warned: true, quietHours: 71);
        SideAiState ai = RhythmTests.Ai(sim);
        Assert.True(!peak.AimAtDue && peak.AimedAt == sim.State.Now && peak.Due == sim.State.Now.AddHours(Rhythm.WarnAheadHours),
                    $"aimed now, due in 12 h ({(peak.Due - sim.State.Now).TotalHours:0.0} h)");
        Assert.True(Rhythm.PeakUnderWay(sim.State, ai) == null, "not under way yet");
        Look(sim);
        IntelReport warning = Warnings(sim).SingleOrDefault();
        Assert.True(warning != null && (peak.Due - warning.At).TotalHours >= Rhythm.WarnAheadHours - 1e-6, $"warned 12 h ahead: {All(sim)}");
        sim.State.Now = peak.Due;
        Round(sim);
        Assert.True(Rhythm.PeakUnderWay(sim.State, ai) == peak, "under way at its due time");
    }

    // (B1, "the allied talks may still drop a warned peak") Talks open after the warning: the peak is dropped, nothing follows.
    public static void TalksStillDropAWarnedPeak()
    {
        var (sim, peak, _) = Planned(warned: true);
        SideAiState ai = RhythmTests.Ai(sim);
        sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
        Round(sim);
        Look(sim);
        Assert.True(Warnings(sim).Count == 1, $"(warned: {All(sim)})");
        sim.State.WarWill.TalksOpen = true;
        sim.State.Now = peak.Due;
        Round(sim);
        Assert.True(ai.Rhythm.Peak == null && Rhythm.PeakUnderWay(sim.State, ai) == null, "dropped");
    }

    // (B4) A landing's anchored peak (Peak.FixedAt), warned and due in 12 hours: no report of its own (its landing's reports cover it).
    public static void AnAnchoredPeakIsNeverWarnedOnItsOwn()
    {
        var (sim, peak, _) = Planned(warned: true);
        peak.FixedAt = sim.State.Now;
        peak.EnemyLandingKey = $"{Red}:landing:1";
        sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
        Round(sim);
        Look(sim);
        Assert.True(peak.AimedAt == default, "(an anchored peak is never aimed)");
        peak.AimedAt = sim.State.Now;
        Look(sim);
        Assert.True(Warnings(sim).Count == 0, $"no warning of its own: {All(sim)}");
    }

    // (B1) A warned peak already aimed keeps its region when a landing's approach falls inside it (P6's take-over: fixed, the landing
    // named); an unwarned one is re-aimed around the landing's target as P6 built.
    public static void ALandingKeepsAWarnedPeaksRegion()
    {
        foreach (bool warned in new[] { true, false })
        {
            var (sim, peak, region) = Planned(warned);
            SideAiState ai = RhythmTests.Ai(sim);
            sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
            Round(sim);
            sim.State.Now = peak.Due;
            Round(sim);
            Assert.True(Rhythm.PeakUnderWay(sim.State, ai) == peak, "(under way)");
            var (other, there) = Other(sim, region);
            var landing = new EnemyLanding { Key = $"{Red}:landing:9", Kind = EnemyLanding.Big, DecidedAt = sim.State.Now };
            Peak anchored = RhythmTests.RhythmOf(sim).Anchor(Red, ai, landing, sim.State.Now.AddHours(6), there);
            Assert.True(anchored == peak && peak.FixedAt != default && peak.EnemyLandingKey == landing.Key, "(taken over by the landing)");
            Assert.True(peak.Region == (warned ? region : other), $"{(warned ? "warned: kept" : "unwarned: around the target")} ({peak.Region})");
        }
    }

    // (P7 fix) A warned peak aimed (warned) but not yet due, when a landing's force is made: the landing's peak takes its
    // place and keeps the warned sea area; an unwarned peak (never aimed before its due time) gives way to one around the landing's target.
    public static void ALandingKeepsAWarnedPeaksRegionBeforeItIsDue()
    {
        foreach (bool warned in new[] { true, false })
        {
            var (sim, peak, region) = Planned(warned);
            SideAiState ai = RhythmTests.Ai(sim);
            sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
            Round(sim);
            Look(sim);
            Assert.True(warned ? peak.AimedAt != default && Warnings(sim).Count == 1 : peak.AimedAt == default && Warnings(sim).Count == 0, $"(warned {warned}: {All(sim)})");
            sim.State.Now = sim.State.Now.AddHours(2);
            Assert.True(sim.State.Now < peak.Due && !peak.Begun, "(not yet due)");
            var (other, there) = Other(sim, region);
            var landing = new EnemyLanding { Key = $"{Red}:landing:9", Kind = EnemyLanding.Big, DecidedAt = sim.State.Now };
            Peak anchored = RhythmTests.RhythmOf(sim).Anchor(Red, ai, landing, sim.State.Now.AddHours(30), there);
            Assert.True(anchored != peak && ai.Rhythm.Peak == anchored && anchored.FixedAt != default && anchored.EnemyLandingKey == landing.Key, "(the landing's peak in its place)");
            Assert.True(anchored.Region == (warned ? region : other), $"{(warned ? "warned: the warned area kept" : "unwarned: around the target")} ({anchored.Region})");
            Look(sim);
            Assert.True(Warnings(sim).Count == (warned ? 1 : 0), $"no second warning: {All(sim)}");
        }
    }

    // (B3) Graded as intelligence is today: over many seeded games about a quarter to a third are wrong (WrongByBand by the
    // drawn grade), and every wrong one names a sea region next to the true one by water, never the true one; the right ones name the true one.
    public static void AWrongPeakWarningNamesANeighbouringRegion()
    {
        var (sim, peak, region) = Planned(warned: true);
        sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
        Round(sim);
        SectorMap map = sim.State.Sectors;
        var near = new HashSet<string>(map.Neighbours(map.Index(region)).Select(i => SeaName(sim, map.SectorIds[i])));
        Assert.True(near.Count > 0 && !near.Contains(SeaName(sim, region)), $"(neighbours of {region}: {string.Join(", ", near)})");
        int wrong = 0, vague = 0, n = 300;
        for (int seed = 1; seed <= n; seed++)
        {
            sim.State.GroupSeed = seed;
            sim.State.IntelReports = new ReportBook();
            sim.State.Feed.Clear();
            Look(sim);
            IntelReport w = Warnings(sim).Single();
            if (w.Vague)
                vague++;
            if (w.Wrong)
            {
                wrong++;
                Assert.True(near.Contains(w.Place), $"a wrong one names a neighbour: {w.Place}");
            }
            else
                Assert.True(w.Place == SeaName(sim, region), $"a right one names the true region: {w.Place}");
            Assert.True(w.Area is GeoPoint at && map.SectorAt(at) == map.SectorIds.First(id => SeaName(sim, id) == w.Place), "its point in the region it names");
        }
        Console.WriteLine($"    {wrong} wrong, {vague} vague of {n}");
        Assert.True(wrong > n * 0.15 && wrong < n * 0.45, $"wrong by the grade tables: {wrong} of {n}");
        Assert.True(vague > n * 0.05 && vague < n * 0.35, $"vague by the band: {vague} of {n}");
    }

    // (The odds: Easy 9 in 10, Normal 3 in 4, Hard 1 in 2) Over many seeded peaks of each difficulty: the warned
    // share, and exactly one report for each warned peak, none for an unwarned one.
    public static void TheWarnedShareFollowsTheDifficulty()
    {
        foreach (var (difficulty, share) in new[] { (Difficulty.Easy, 0.9), (Difficulty.Normal, 0.75), (Difficulty.Hard, 0.5) })
        {
            var (sim, _, _) = Planned(warned: true, quietHours: 71, difficulty: difficulty);
            SideAiState ai = RhythmTests.Ai(sim);
            int warned = 0, n = 300;
            for (int seed = 1; seed <= n; seed++)
            {
                sim.State.GroupSeed = seed;
                sim.State.IntelReports = new ReportBook();
                ai.Rhythm.Peak = null;
                Round(sim);
                Peak peak = ai.Rhythm.Peak;
                // ((P7 fix, rewritten to the restored rule) A warned one aimed now (its 12 h lead), an unwarned one due now, not aimed.)
                Assert.True(peak != null && (peak.Warned ? peak.AimedAt == sim.State.Now : peak.AimedAt == default), "(planned; a warned one aimed now)");
                Look(sim);
                Assert.True(Warnings(sim).Count == (peak.Warned ? 1 : 0), $"{difficulty} seed {seed}: one report a warned peak, none an unwarned ({peak.Warned}: {All(sim)})");
                if (peak.Warned)
                    warned++;
            }
            Console.WriteLine($"    {difficulty}: {warned} of {n} warned (share {share:P0})");
            Assert.True(Math.Abs(warned / (double)n - share) < 0.07, $"{difficulty}: {warned} of {n} warned, near {share:P0}");
        }
    }

    // (Save and reload) The aimed peak (AimedAt, Begun) and the warning's key cross a save: after the reload its region holds, and no second
    // warning comes.
    public static void AnAimedPeakAndItsWarningCrossASave()
    {
        var (sim, peak, region) = Planned(warned: true);
        sim.State.Now = peak.Due.AddHours(-Rhythm.WarnAheadHours);
        Round(sim);
        Look(sim);
        Assert.True(Warnings(sim).Count == 1, $"(warned: {All(sim)})");
        string text = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        Assert.True(text.Contains("\"AimedAt\""), "the aim saved");
        CampaignState loaded = CampaignSave.Read(text, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.AiSides[Red].Rhythm.Peak is Peak kept && kept.AimedAt == peak.AimedAt && !kept.AimAtDue && kept.Region == region && kept.Due == peak.Due,
                    $"kept across the save ({refused})");
        Assert.True(loaded.IntelReports.Of(Blue).LandingsWeighed.ContainsKey(IntelReports.PeakKey(Red, peak)), "its key kept");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        for (int i = 0; i < 4; i++)
        {
            again.State.Now = again.State.Now.AddHours(1);
            Round(again);
            Look(again);
        }
        Assert.True(Warnings(again).Count == 1 && again.State.AiSides[Red].Rhythm.Peak.Region == region, $"no second warning, its region kept: {All(again)}");
        CampaignState older = CampaignSave.Read(text.Replace("\"AimedAt\"", "\"AimedAtGone\"").Replace("\"Begun\"", "\"BegunGone\""), sim.State.Definition, out _, out refused);
        Assert.True(older != null && older.AiSides[Red].Rhythm.Peak.AimedAt == default, $"a save from before loads ({refused})");
    }
}
