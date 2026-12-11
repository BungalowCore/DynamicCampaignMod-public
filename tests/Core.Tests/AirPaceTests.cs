using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 1.0.1 package 7, less air (a third of the missions; the same diversity kept): the AI's air pace (AI/AirPace) and the trim's
// proportional share (Rhythm.Proportional).
internal static class AirPaceTests
{
    // (Wired in, with the pace on: the commander's day check (DayAllows) and the counter raids' (CounterRaidAllowed) refuse on a day
    // that is no air day and allow on one that is (late in the day, past every earliest time, nothing flown); over four days of play the standing
    // fighter patrols launched fall to well under two thirds of those with the pace off (the base strikes: BaseStrikeTests.TheAirPaceHoldsTheBaseStrikes).
    public static void ThePaceIsWiredIntoTheMissions()
    {
        bool was = AirPace.Enabled;
        AirPace.Enabled = true;
        try
        {
            CampaignSim sim = TestWorld.NewSim();
            SideAiState red = sim.AI.Memory("red");
            DateTime day0 = sim.State.Now.Date;
            DateTime Find(string kind, bool air) => Enumerable.Range(0, 60).Select(i => day0.AddDays(i)).First(d => AirPace.Day(sim.State, "red", kind, d) == air);
            foreach (string kind in new[] { Commander.BaseStrike, Commander.FleetStrike })
                foreach (bool air in new[] { false, true })
                {
                    sim.State.Now = Find(kind, air).AddHours(23).AddMinutes(30);
                    red.StrikesToday.Remove(kind);
                    Assert.True(sim.AI.Commander.DayAllows(red, kind) == air, $"{kind} on {(air ? "an air day" : "a day without")}: {sim.State.Now:dd HH:mm}");
                }
            foreach (bool air in new[] { false, true })
            {
                sim.State.Now = Find(Commander.CounterStrike, air).AddHours(12);
                red.Rhythm.CounterRaids.Clear();
                red.LastStrike = sim.State.Now.AddDays(-1);
                Assert.True(Rhythm.CounterRaidAllowed(sim.State, red) == air, $"a counter raid on {(air ? "an air day" : "a day without")}");
            }
        }
        finally
        {
            AirPace.Enabled = was;
        }

        (List<DateTime> strikes, int caps, CampaignState state) Play(bool on)
        {
            bool before = AirPace.Enabled;
            AirPace.Enabled = on;
            try
            {
                CampaignSim sim = TestWorld.NewSim();
                SideAiState red = sim.AI.Memory("red");
                var seen = new HashSet<int>();
                var strikes = new List<DateTime>();
                int caps = 0;
                DateTime end = sim.State.Now.AddDays(4);
                while (sim.State.Now < end)
                {
                    sim.State.PendingEngagement = null;
                    sim.Advance(sim.State.Now.AddMinutes(30));
                    foreach (AirMissionTask t in red.Tasks.OfType<AirMissionTask>().Where(t => seen.Add(t.Id)))
                    {
                        if (t.Mission == AirMission.StrikeBase)
                            strikes.Add(sim.State.Now);
                        if (t.Mission == AirMission.Cap && t.Standing)
                            caps++;
                    }
                }
                return (strikes, caps, sim.State);
            }
            finally
            {
                AirPace.Enabled = before;
            }
        }
        var paced = Play(true);
        var free = Play(false);
        // (Red flies no base strike in this world (its bombers stand fighter patrols, the test catalogue's): the
        // base strikes' half is BaseStrikeTests.TheAirPaceHoldsTheBaseStrikes, a strike planned with the pace off and on an air day, none on a day
        // without. Here the standing patrols.)
        Assert.True(free.caps > 0 && paced.caps <= 0.6 * free.caps, $"fewer standing patrols with the pace on: {paced.caps} against {free.caps}");
        Console.WriteLine($"    four days: base strikes {paced.strikes.Count} paced, {free.strikes.Count} free; standing patrols {paced.caps} paced, {free.caps} free");
    }

    // (A third of the days are air days for a side and kind, the same on every reading; a patrol's window
    // a third of the day. Off (the older tests'): every day, every hour.
    public static void AirMissionsOnAThirdOfTheDays()
    {
        CampaignSim sim = TestWorld.NewSim();
        bool was = AirPace.Enabled;
        AirPace.Enabled = true;
        try
        {
            DateTime day0 = sim.State.Now.Date;
            int days = Enumerable.Range(0, 300).Count(i => AirPace.Day(sim.State, "red", Commander.BaseStrike, day0.AddDays(i)));
            Assert.True(days > 70 && days < 130, $"{days} air days of 300");
            Assert.True(Enumerable.Range(0, 30).All(i => AirPace.Day(sim.State, "red", "fleet", day0.AddDays(i)) == AirPace.Day(sim.State, "red", "fleet", day0.AddDays(i))), "the same on every reading");
            int hours = Enumerable.Range(0, 24 * 60).Count(h => AirPace.PatrolHour(sim.State, "red", "station", day0.AddHours(h)));
            Assert.True(hours > 24 * 60 / 3 * 0.75 && hours < 24 * 60 / 3 * 1.35, $"{hours} patrol hours of {24 * 60}");
        }
        finally
        {
            AirPace.Enabled = was;
        }
        Assert.True(AirPace.Day(sim.State, "red", "fleet", sim.State.Now) && AirPace.PatrolHour(sim.State, "red", "x", sim.State.Now), "off: every day, every hour");
    }

    // ((The same diversity kept) The trim's share: in proportion to what each has less what it keeps, the largest remainders first;
    // never below what each keeps (an aircraft a type), and no more than they can give.
    public static void TheTrimTakesInProportion()
    {
        var items = new List<(string Key, int Have, int Keep)> { ("a", 12, 1), ("b", 6, 1), ("c", 2, 2), ("d", 3, 1) };
        Dictionary<string, int> take = Rhythm.Proportional(items, 10);
        Assert.True(take.Values.Sum() == 10 && take["c"] == 0 && items.All(i => i.Have - take[i.Key] >= i.Keep), $"ten taken, each keeps its own: {string.Join(", ", take.Select(t => $"{t.Key} {t.Value}"))}");
        Assert.True(take["a"] > take["b"] && take["b"] > take["d"], "in proportion");
        Dictionary<string, int> all = Rhythm.Proportional(items, 100);
        Assert.True(all.Values.Sum() == 11 + 5 + 0 + 2, $"no more than they can give: {all.Values.Sum()}");
    }
}
