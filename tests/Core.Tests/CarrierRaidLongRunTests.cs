using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package C4) The raids that can hit one task force of his in a day, with the game master's carriers as raid sources and without
// (Commander.DeckRaids), over a fortnight of each of the four campaigns on Normal from the default seed, played as GameMasterLongRunTests plays
// them (the whole sim stepping 10 minutes a step, the fog on, his fleet sent to sea and kept sailing, every contact fought out by ContactDefaults).
// Counted: every anti-ship raid (AirMission.Strike) of a game master's side at a task force of his, once, the day it is planned, off a deck or
// from a field; per task force of his and day he had it at sea (zero days counted too): the most and the 95th percentile, with and without
// carriers; his bases' strikes (AirMission.StrikeBase) by day apart. Reported, nothing asserted but that each run ends (the numbers are
// printed). DCM_LONGRUN=1 only; DCM_LONGRUN_ONLY one campaign; DCM_LONGRUN_DAYS the length (14).
internal static class CarrierRaidLongRunTests
{
    public static void AFortnightOfRaidsPerGroupWithAndWithoutCarriers()
    {
        if (Environment.GetEnvironmentVariable("DCM_LONGRUN") != "1")
            return;
        string only = Environment.GetEnvironmentVariable("DCM_LONGRUN_ONLY");
        double days = double.TryParse(Environment.GetEnvironmentVariable("DCM_LONGRUN_DAYS"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) && d > 0 ? d : 14;
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            if (!string.IsNullOrEmpty(only) && only != id)
                continue;
            foreach (bool decks in new[] { true, false })
            {
                Commander.DeckRaids = decks;
                try
                {
                    Console.WriteLine("    " + Run(id, days, decks));
                }
                finally
                {
                    Commander.DeckRaids = true;
                }
            }
        }
    }

    private static string Run(string id, double days, bool decks)
    {
        var clock = Stopwatch.StartNew();
        CampaignSim sim = GameMasterWorlds.Start(id, null, gameLike: true);
        CampaignState state = sim.State;
        state.Difficulty = Difficulty.Normal;
        string player = state.PlayerSideId;
        List<string> masters = state.Definition.sides.Select(s => s.id).Where(s => Cast.GameMasterSide(state, s)).ToList();

        // His fleet to sea and kept sailing, as GameMasterLongRunTests' kept-sailing runs.
        void Sail(bool fromPort)
        {
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == player && t.Convoy == null && t.Ships.Count > 0 && (fromPort ? !t.AtSea : t.AtSea && t.Route.Count == 0)).OrderBy(t => t.Id).ToList())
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

        var seen = new HashSet<int>();
        // (task force of his, day) -> raids at it that day; and those off a deck.
        var raids = new Dictionary<(int, DateTime), int>();
        var deckRaids = new Dictionary<(int, DateTime), int>();
        var atSea = new HashSet<(int, DateTime)>();
        var baseStrikes = new Dictionary<DateTime, int>();
        int spotters = 0, deckSpotters = 0, deckBase = 0, battles = 0;
        var through = masters.ToDictionary(s => s, s => default(DateTime));
        DateTime startDay = state.Now.Date, end = state.Now.AddDays(days);
        while (state.Now < end)
        {
            // (A minute a step while a deck's flight is on its way home: the game steps a minute at most (CampaignSim.MaxStepSeconds), and at ten
            // minutes a flight chasing her as she sails at 6x her speed reaches each meet point while she is 8 nm on, past AirOperations.LandingNm.)
            bool homing = state.Flights.Any(f => f.CarrierHullId != 0 && f.Returning && !state.IsPlayerSide(f.SideId));
            sim.Advance(state.Now.AddMinutes(homing ? 1 : 10));
            DateTime day = state.Now.Date;
            foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == player && t.AtSea && t.Convoy == null && t.Ships.Count > 0))
                atSea.Add((t.Id, day));
            foreach (string side in masters)
                foreach (AirMissionTask task in sim.AI.Memory(side).Tasks.OfType<AirMissionTask>())
                {
                    if (!seen.Add(task.Id))
                        continue;
                    switch (task.Mission)
                    {
                        case AirMission.Strike when state.Mover(task.TargetId) is TaskForce his && his.SideId == player:
                            raids[(his.Id, day)] = raids.TryGetValue((his.Id, day), out int n) ? n + 1 : 1;
                            if (task.CarrierHullId != 0)
                                deckRaids[(his.Id, day)] = deckRaids.TryGetValue((his.Id, day), out int k) ? k + 1 : 1;
                            break;
                        case AirMission.StrikeBase when state.OwnerOf(task.BaseId) == player:
                            baseStrikes[day] = baseStrikes.TryGetValue(day, out int b) ? b + 1 : 1;
                            if (task.CarrierHullId != 0)
                                deckBase++;
                            break;
                        case AirMission.Spot:
                            spotters++;
                            if (task.CarrierHullId != 0)
                                deckSpotters++;
                            break;
                    }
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
                    sim.Invasions.LeaveToGarrison(contact);
                state.PendingEngagement = null;
            }
            state.PendingMerge = null;
            sim.Held = false;
            foreach (string side in masters)
                if (sim.AI.Memory(side).CastThrough != through[side])
                {
                    through[side] = sim.AI.Memory(side).CastThrough;
                    Sail(fromPort: false);
                }
        }
        List<int> perDay = atSea.Select(k => raids.TryGetValue(k, out int n) ? n : 0).OrderBy(n => n).ToList();
        int most = perDay.Count == 0 ? 0 : perDay[perDay.Count - 1];
        int p95 = perDay.Count == 0 ? 0 : perDay[Math.Min(perDay.Count - 1, (int)Math.Ceiling(0.95 * perDay.Count) - 1)];
        var mostAt = raids.OrderByDescending(r => r.Value).ThenBy(r => r.Key.Item2).FirstOrDefault();
        // (The most in seven days running at one group of his.)
        int week = 0;
        foreach (IGrouping<int, KeyValuePair<(int, DateTime), int>> group in raids.GroupBy(r => r.Key.Item1))
            for (int s = 0; s < Math.Max(1, (int)Math.Ceiling(days) - 6); s++)
            {
                DateTime from = startDay.AddDays(s), to = from.AddDays(7);
                week = Math.Max(week, group.Where(r => r.Key.Item2 >= from && r.Key.Item2 < to).Sum(r => r.Value));
            }
        return $"{id} {days} days, carriers {(decks ? "on" : "off")}: {raids.Values.Sum()} raids at his groups ({deckRaids.Values.Sum()} off a deck), {atSea.Count} group-days at sea, "
               + $"per group a day most {most} (tf {mostAt.Key.Item1} on {mostAt.Key.Item2:MM-dd}), 95th percentile {p95}, mean {(perDay.Count == 0 ? 0 : perDay.Average()):0.00}, "
               + $"days with any {perDay.Count(n => n > 0)}; most in a week at one group {week}; base strikes on his {baseStrikes.Values.Sum()} ({deckBase} off a deck, most a day "
               + $"{(baseStrikes.Count == 0 ? 0 : baseStrikes.Values.Max())}); spotters {spotters} ({deckSpotters} off a deck); {battles} battles; {clock.Elapsed.TotalSeconds:0} s";
    }
}
