using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package W: the game master also uses the weather) The game master and the weather (AI/StormRules,
// Cast.WeatherRefusal, CommanderStorms, CommanderAttack.CoveredContact, Rhythm.CoverFirst, Rhythm.StormPutOff) on East Asia 1985 as the mod
// ships it, each with the weather pinned (WeatherEffects.Sample, as WeatherEffectsTests): nothing placed where it could not sail, no send into a
// typhoon (a carrier: a closing sea) until the next plan, its groups at sea turned home from one ahead, cover preferred inside the existing
// choices, a peak put off once to just after a storm over its aim clears (never a warned or anchored one), and the unseen test reading calm
// weather whatever falls. Only for the game master's sides.
internal static class GameMasterWeatherTests
{
    private const string Red = "red", Blue = "blue";

    private static WeatherSample Calm(GeoPoint p, DateTime utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };

    private static WeatherSample Sea(GeoPoint p, DateTime utc, int seaState) => new WeatherSample { Point = p, Utc = utc, SeaState = seaState, WindKnots = 10 + 5 * seaState };

    private static WeatherSample Typhoon(GeoPoint p, DateTime utc) =>
        new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = "Typhoon Test", Rain = true, HeavyRain = true, CloudIndex = 7 };

    private static WeatherSample Rain(GeoPoint p, DateTime utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 3, WindKnots = 14, Rain = true, HeavyRain = true, Fog = true, CloudIndex = 6 };

    private static SideAiState Ai(CampaignSim sim) => sim.AI.Memory(Red);

    private static void Plan(CampaignSim sim)
    {
        Ai(sim).NextPlan = sim.State.Now;
        sim.AI.Update();
    }

    private static bool CarrierHull(CampaignSim sim, Hull h) => CarrierAir.IsCarrier(sim.Catalog, sim.Catalog.Ship(h.UnitIni), h);

    // A red surface group fit to sail (two warships or more), no carrier, made free at sea at `at` with no route.
    private static TaskForce RedEscortsAt(CampaignSim sim, GeoPoint at, bool carrier = false)
    {
        SideAiState ai = Ai(sim);
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && Commander.SortieKind(sim.State, sim.Catalog, t)
                                                         && t.Ships.Any(h => CarrierHull(sim, h)) == carrier
                                                         && !sim.State.Definition.patrols.Any(p => p.force == t.Name));
        ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
        return group;
    }

    // --- W1: places ---------------------------------------------------------------------------------------------------------------

    // A sea point of red's own waters far from everything of his (his fleet in port): open sea where the calm test lets an escort in.
    private static (CampaignSim Sim, GeoPoint At, BaseDefinition From) OpenRedSea()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.Weather.Sample = Calm;
        var (_, at) = RhythmTests.RedWaters(sim, depotNm: 1);
        BaseDefinition from = sim.AI.Cast.NearestPortTo(Red, at);
        Assert.True(from != null && sim.AI.Cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1" }, from) == null,
                    $"(calm: an escort may arrive there: {sim.AI.Cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1" }, from)})");
        return (sim, at, from);
    }

    private static string PatrolClass(CampaignSim sim) =>
        sim.State.TaskForces.SelectMany(t => t.Ships).Select(h => h.UnitIni).Distinct().OrderBy(u => u, StringComparer.Ordinal)
            .First(u => !sim.Catalog.IsSubmarine(u) && Commander.RoleOf(sim.State, sim.Catalog, u) == Commander.ShipRole.PatrolCraft);

    private static string CarrierClass(CampaignSim sim) =>
        sim.State.TaskForces.Where(t => t.SideId == Red).SelectMany(t => t.Ships).First(h => CarrierHull(sim, h)).UnitIni;

    // (W1: "no patrol craft at sea in sea state 7 or more") Patrol craft are refused a sea place at sea state 7 (as they stay in port), an
    // escort is not; at sea state 6 both may come.
    public static void NoPatrolCraftPlacedAtSeaStateSeven()
    {
        var (sim, at, from) = OpenRedSea();
        string patrol = PatrolClass(sim);
        sim.Weather.Sample = (p, utc) => Sea(p, utc, 6);
        Assert.True(sim.AI.Cast.SeaRefusal(at, new List<string> { patrol, patrol }, from) == null, $"sea state 6: {patrol} may arrive ({sim.AI.Cast.SeaRefusal(at, new List<string> { patrol }, from)})");
        sim.Weather.Sample = (p, utc) => Sea(p, utc, 7);
        string why = sim.AI.Cast.SeaRefusal(at, new List<string> { patrol, patrol }, from);
        Assert.True(why != null && why.Contains("patrol craft"), $"sea state 7: {patrol} refused ({why})");
        Assert.True(sim.AI.Cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1", "wp_skr_krivak1" }, from) == null, "sea state 7: escorts may arrive");
    }

    // (W1: "nothing inside a typhoon's core") Inside a typhoon nothing surfaced may be placed; a submarine may (submerged); outside it, all.
    public static void NothingPlacedInATyphoonCore()
    {
        var (sim, at, from) = OpenRedSea();
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, at) <= 100 ? Typhoon(p, utc) : Calm(p, utc);
        string why = sim.AI.Cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1", "wp_skr_krivak1" }, from);
        Assert.True(why != null && why.Contains("Typhoon Test"), $"in the typhoon's core: refused ({why})");
        string sub = sim.State.TaskForces.Where(t => t.SideId == Red).SelectMany(t => t.Ships).Select(h => h.UnitIni).First(u => sim.Catalog.IsSubmarine(u) && !u.Contains("_ssbn"));
        Assert.True(sim.AI.Cast.SeaRefusal(at, new List<string> { sub }, from) == null, $"a submarine ({sub}) is not refused: {sim.AI.Cast.SeaRefusal(at, new List<string> { sub }, from)}");
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, at) <= 100 ? Calm(p, utc) : Typhoon(p, utc);
        Assert.True(sim.AI.Cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1" }, from) == null, "outside the typhoon: it may arrive");
    }

    // (W1: "no carrier under a closed deck") At sea state 8 (no typhoon) a carrier's group is refused, an escort group is not; at sea state 7
    // both may come.
    public static void NoCarrierPlacedUnderAClosedDeck()
    {
        var (sim, at, from) = OpenRedSea();
        string carrier = CarrierClass(sim);
        var group = new List<string> { carrier, "wp_skr_krivak1", "wp_skr_krivak1" };
        sim.Weather.Sample = (p, utc) => Sea(p, utc, 7);
        Assert.True(sim.AI.Cast.SeaRefusal(at, group, from) == null, $"sea state 7: {carrier} may arrive ({sim.AI.Cast.SeaRefusal(at, group, from)})");
        sim.Weather.Sample = (p, utc) => Sea(p, utc, 8);
        string why = sim.AI.Cast.SeaRefusal(at, group, from);
        Assert.True(why != null && why.Contains("deck"), $"sea state 8: {carrier}'s group refused ({why})");
        Assert.True(sim.AI.Cast.SeaRefusal(at, new List<string> { "wp_skr_krivak1", "wp_skr_krivak1" }, from) == null, "sea state 8: escorts may arrive");
    }

    // (W1: the cast never places what the commander would send home 30 minutes later) A typhoon coming over the place in 12 h:
    // refused (its group would be turned for home at the next plan); in 30 h: placed. A carrier's group with sea state 8 coming in 6 h: refused;
    // in 18 h: placed; escorts under the same sea in 6 h: placed.
    public static void NothingPlacedWhereATyphoonComesWithinADay()
    {
        var (sim, at, from) = OpenRedSea();
        var escorts = new List<string> { "wp_skr_krivak1", "wp_skr_krivak1" };
        var withCarrier = new List<string> { CarrierClass(sim), "wp_skr_krivak1", "wp_skr_krivak1" };
        foreach (var (hours, carrier, typhoon, refused) in new[] { (12.0, false, true, true), (30.0, false, true, false), (6.0, true, false, true), (18.0, true, false, false), (6.0, false, false, false) })
        {
            sim.State.Now = sim.State.Now.AddMinutes(1);
            DateTime comes = WeatherTimeline.HourOf(sim.State.Now).AddHours(hours);
            sim.Weather.Sample = (p, utc) => utc >= comes && GeoPoint.DistanceNm(p, at) <= 100 ? typhoon ? Typhoon(p, utc) : Sea(p, utc, 8) : Calm(p, utc);
            string why = sim.AI.Cast.SeaRefusal(at, carrier ? withCarrier : escorts, from);
            string what = $"{(carrier ? "a carrier's group" : "escorts")}, {(typhoon ? "a typhoon" : "sea state 8")} over the place in {hours} h";
            Assert.True(refused ? why != null && (why.Contains("Typhoon Test") || why.Contains("deck")) : why == null, $"{what}: refused {refused} ({why ?? "placed"})");
        }
    }

    // --- W2: sending --------------------------------------------------------------------------------------------------------------

    // Midway in red's own waters, red's fleet idle in port within reach (RhythmTests.WhatItHasInReachIsSentBeforeAnythingArrives).
    private static (CampaignSim Sim, TaskForce Midway) MidwayInRedWaters()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.Weather.Sample = Calm;
        var (_, at) = RhythmTests.RedWaters(sim);
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", at);
        return (sim, midway);
    }

    private static List<InterceptTask> SentAt(CampaignSim sim, TaskForce his) =>
        Ai(sim).Tasks.OfType<InterceptTask>().Where(t => t.TargetId == his.Id && !t.Homeward).ToList();

    // (W2: a send into a typhoon waits a plan) A typhoon over Midway: nothing of red's is sent at her (every leg ends in it), each
    // send counted as held; the typhoon gone at the next plan, its groups are sent.
    public static void AnEnemySendIntoATyphoonWaitsAPlan()
    {
        var (sim, midway) = MidwayInRedWaters();
        GeoPoint eye = midway.Position;
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, eye) <= 150 ? Typhoon(p, utc) : Calm(p, utc);
        Plan(sim);
        Assert.True(SentAt(sim, midway).Count == 0 && sim.AI.Commander.StormSendsHeld > 0,
                    $"into the typhoon: none sent ({SentAt(sim, midway).Count}), held {sim.AI.Commander.StormSendsHeld}: {string.Join("; ", Ai(sim).Tasks.Select(t => t.Describe(sim.State)))}");
        Assert.True(!Ai(sim).Tasks.Any(t => t is StationTask s && !s.Homeward && GeoPoint.DistanceNm(s.Point, eye) <= 150), "nor a station inside it");
        sim.Weather.Sample = Calm;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Plan(sim);
        Assert.True(SentAt(sim, midway).Count > 0, $"the typhoon gone, at the next plan: sent ({string.Join("; ", Ai(sim).Tasks.Select(t => t.Describe(sim.State)))})");
    }

    // (W2's first seat: each seat its own test) The gate (Commander.Paced, private: asked as its callers ask it) refuses a group's
    // send at Midway inside a typhoon and counts it held, before the rhythm's share is read.
    public static void TheGateHoldsASendIntoATyphoon()
    {
        var (sim, midway) = MidwayInRedWaters();
        TaskForce group = RedEscortsAt(sim, GeoPoint.Offset(midway.Position, 270, 200));
        GeoPoint eye = midway.Position;
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, eye) <= 150 ? Typhoon(p, utc) : Calm(p, utc);
        System.Reflection.MethodInfo paced = typeof(Commander).GetMethod("Paced", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.True(paced != null, "(the gate found)");
        int before = sim.AI.Commander.StormSendsHeld;
        // ((1.0.1 package 7) Its `lane` argument too (the far-sea roll for a lane box), false here; (1.0.1, game master takeover, package 1)
        // and its `defence` (Defend's chase within DefendingNm), false.)
        bool passed = (bool)paced.Invoke(sim.AI.Commander, new object[] { Ai(sim), group, eye, false, false, false, false, false });
        Assert.True(!passed && sim.AI.Commander.StormSendsHeld == before + 1, $"into the typhoon: refused by the gate ({passed}), counted held ({sim.AI.Commander.StormSendsHeld - before})");
    }

    // (W2's second seat: an order that never passes Paced) A station whose point lies inside a typhoon is not given by Assign; the
    // typhoon gone (a minute on: the leg is worked out once a minute), it is.
    public static void AnOrderPastATyphoonIsNotGiven()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.Weather.Sample = Calm;
        var (_, at) = RhythmTests.RedWaters(sim);
        TaskForce group = RedEscortsAt(sim, at);
        GeoPoint station = GeoPoint.Offset(at, 90, 300);
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, station) <= 100 ? Typhoon(p, utc) : Calm(p, utc);
        bool given = sim.AI.Commander.Assign(Ai(sim), new StationTask { MoverId = group.Id, Point = station });
        Assert.True(!given && Ai(sim).TaskOf(group.Id) == null, $"a station inside the typhoon: not given ({Ai(sim).TaskOf(group.Id)?.Describe(sim.State) ?? "no order"})");
        sim.Weather.Sample = Calm;
        sim.State.Now = sim.State.Now.AddMinutes(1);
        given = sim.AI.Commander.Assign(Ai(sim), new StationTask { MoverId = group.Id, Point = station });
        Assert.True(given && Ai(sim).TaskOf(group.Id) is StationTask, "calm: given");
    }

    // (W2 for the game master's landings: enemy fleets wait in port or hold short of a typhoon) Guam's landing,
    // its one starting port under a typhoon when its force is due: not made (EnemyLandings.MakeForce passes the port over), P6's failed try (a
    // later peak, one try counted); the typhoon gone at its new time, made.
    public static void ALandingForceIsNotMadeIntoATyphoon()
    {
        CampaignSim sim = GameMasterWorlds.Start("east_asia_1985", Blue);
        sim.State.Intel.Clear();
        SideAiState ai = Ai(sim);
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength(Red);
        ai.NextPlan = DateTime.MaxValue;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.State.Flights.RemoveAll(f => f.SideId == Blue);
        sim.AI.Cast.Run(Red, ai);
        ai.LandingList.OpeningsChecked = true;
        sim.Weather.Sample = Calm;
        EnemyLandings.Plan(sim.State, sim.AI, ai);
        EnemyLanding landing = ai.Landings.FirstOrDefault(EnemyLandings.OpenBig);
        Assert.True(landing != null && landing.GroupId == 0 && landing.PortsTried.Count > 0, $"(a landing decided, not made yet: {landing?.TargetId})");
        string only = landing.PortsTried[0];
        landing.PortsTried.RemoveAll(p => p != only);
        GeoPoint port = sim.State.Position(sim.State.Base(only));
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, port) <= 150 ? Typhoon(p, utc) : Calm(p, utc);
        DateTime peak = landing.PeakDue;
        sim.State.Now = landing.CreateAt;
        EnemyLandings.Plan(sim.State, sim.AI, ai);
        Assert.True(landing.GroupId == 0 && landing.Outcome == null && landing.PortTries == 1 && landing.PeakDue > peak,
                    $"a typhoon at {only}: not made, a later peak ({landing.PeakDue:dd HH:mm} after {peak:dd HH:mm}; {landing.Outcome} {landing.Why})");
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any(t => t.EnemyLandingKey == landing.Key), "no force sails");
        sim.Weather.Sample = Calm;
        sim.State.Now = landing.CreateAt;
        EnemyLandings.Plan(sim.State, sim.AI, ai);
        Assert.True(landing.GroupId != 0 && landing.PortId == only, $"the typhoon gone: made at {only} ({landing.Outcome} {landing.Why})");
    }

    // (W3: "a typhoon ahead within 24 h (proposed)") A red group at sea with a typhoon coming over it in 12 h: turned for home at the plan (a
    // way home, away from the storm); one coming in 30 h: not.
    public static void AnEnemyGroupAtSeaTurnsHomeFromATyphoon()
    {
        foreach (double hours in new[] { 12.0, 30.0 })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            sim.Weather.Sample = Calm;
            var (_, at) = RhythmTests.RedWaters(sim);
            TaskForce group = RedEscortsAt(sim, at);
            DateTime from = WeatherTimeline.HourOf(sim.State.Now).AddHours(hours);
            sim.Weather.Sample = (p, utc) => utc >= from && GeoPoint.DistanceNm(p, at) <= 150 ? Typhoon(p, utc) : Calm(p, utc);
            Plan(sim);
            bool turned = sim.AI.Commander.StormTurnedHome > 0;
            if (hours <= StormRules.TurnHomeHours)
                Assert.True(turned && Ai(sim).TaskOf(group.Id) is ReturnTask, $"a typhoon over it in {hours} h: home ({Ai(sim).TaskOf(group.Id)?.Describe(sim.State) ?? "no task"})");
            else
                Assert.True(!turned, $"a typhoon over it in {hours} h: it stays ({Ai(sim).TaskOf(group.Id)?.Describe(sim.State)})");
        }
    }

    // (W3: "a carrier when her deck would close within 12 h (proposed)"; W2's leg for a carrier) Red's carrier group at sea with sea state 8
    // (no typhoon) coming over it in 6 h: turned for home; in 18 h: not; an escort group under the same sea in 6 h: not (only a typhoon turns
    // it). The leg: a sea state 8 stretch holds a carrier's send, not an escort's; a typhoon holds both.
    public static void AnEnemyCarrierKeepsOutOfAClosingSea()
    {
        foreach (var (hours, carrier, turns) in new[] { (6.0, true, true), (18.0, true, false), (6.0, false, false) })
        {
            CampaignSim sim = RhythmTests.EastAsia();
            sim.Weather.Sample = Calm;
            var (_, at) = RhythmTests.RedWaters(sim);
            TaskForce group = RedEscortsAt(sim, at, carrier);
            DateTime from = WeatherTimeline.HourOf(sim.State.Now).AddHours(hours);
            sim.Weather.Sample = (p, utc) => utc >= from && GeoPoint.DistanceNm(p, at) <= 150 ? Sea(p, utc, 8) : Calm(p, utc);
            Plan(sim);
            bool turned = sim.AI.Commander.StormTurnedHome > 0;
            Assert.True(turned == turns && (!turns || Ai(sim).TaskOf(group.Id) is ReturnTask),
                        $"{(carrier ? "carrier" : "escorts")}, sea state 8 over it in {hours} h: turned {turned}, expected {turns} ({Ai(sim).TaskOf(group.Id)?.Describe(sim.State) ?? "no task"})");
        }
        var a = new GeoPoint(30, 140);
        GeoPoint b = GeoPoint.Offset(a, 90, 600);
        GeoPoint mid = GeoPoint.Offset(a, 90, 300);
        DateTime now = new DateTime(1985, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        Func<GeoPoint, DateTime, WeatherSample> rough = (p, utc) => GeoPoint.DistanceNm(p, mid) <= 80 ? Sea(p, utc, 8) : Calm(p, utc);
        Func<GeoPoint, DateTime, WeatherSample> typhoon = (p, utc) => GeoPoint.DistanceNm(p, mid) <= 80 ? Typhoon(p, utc) : Calm(p, utc);
        Assert.True(StormRules.Leg(rough, a, b, 120, now, carrier: true, out _) != null && StormRules.Leg(rough, a, b, 120, now, carrier: false, out _) == null,
                    "a sea state 8 stretch holds a carrier's send only");
        Assert.True(StormRules.Leg(typhoon, a, b, 120, now, carrier: false, out _) != null, "a typhoon holds any send");
        Assert.True(StormRules.Leg(typhoon, a, b, 2, now, carrier: false, out _) == null, "(beyond the 72 h forecast: not read)");
    }

    // (The rules for the game master only) Red not yet taken over (the classic commander): a typhoon ahead turns nothing home and holds no
    // send; the cast's sea test is the game master's alone anyway.
    public static void WeatherRulesOnlyForTheGameMaster()
    {
        var (sim, midway) = MidwayInRedWaters();
        Ai(sim).TakenOver = false;
        var (_, at) = RhythmTests.RedWaters(sim);
        RedEscortsAt(sim, GeoPoint.Offset(at, 0, 1));
        sim.Weather.Sample = (p, utc) => Typhoon(p, utc);
        // ((1.0.1 package 5, "1. Take over at once") Before the takeover exists only with the rule off now: it would take over at this plan.)
        Cast.TakeOverAtOnce = false;
        try
        {
            Plan(sim);
        }
        finally
        {
            Cast.TakeOverAtOnce = true;
        }
        Assert.True(sim.AI.Commander.StormTurnedHome == 0 && sim.AI.Commander.StormSendsHeld == 0,
                    $"before the takeover: nothing turned ({sim.AI.Commander.StormTurnedHome}) or held ({sim.AI.Commander.StormSendsHeld})");
    }

    // --- W4: cover ----------------------------------------------------------------------------------------------------------------

    // Steps a scene's attack until its contact is reckoned (or 8 h).
    private static void UntilContact(CampaignSim sim, TimedAttack a)
    {
        DateTime until = sim.State.Now.AddHours(8);
        while (a.ContactDue == default && sim.State.Now < until && sim.State.PendingEngagement == null)
            sim.Advance(sim.State.Now.AddMinutes(5));
    }

    // (W4: "a timed attack's contact minute inside its existing window prefers fog or rain already at the meeting point") Midway's timed attack
    // of two surface arms: calm, its contact at the slowest arm's closing time (c0); rain where she will be from two hours on that hour, the
    // contact comes later but inside the window (no later than c0 + Rhythm.HoldMostHours) and under the rain; rain only beyond the window, at c0.
    public static void ATimedAttackComesUnderRainInsideItsWindow()
    {
        DateTime? c0 = null;
        foreach (string run in new[] { "calm", "rain in the window", "rain beyond it" })
        {
            TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 2, boat: false);
            CampaignSim sim = s.Sim;
            DateTime start = sim.State.Now;
            DateTime rainFrom = run == "calm" ? DateTime.MaxValue
                : run == "rain in the window" ? WeatherTimeline.HourOf(c0.Value).AddHours(2)
                : c0.Value.AddHours(Rhythm.HoldMostHours + 2);
            sim.Weather.Sample = (p, utc) => utc >= rainFrom ? Rain(p, utc) : default;
            TimedAttack a = TimedAttackTests.Attack(s);
            UntilContact(sim, a);
            Assert.True(a.ContactDue != default, $"{run}: (the contact reckoned: {a.Why})");
            if (run == "calm")
            {
                c0 = a.ContactDue;
                continue;
            }
            if (run == "rain in the window")
                Assert.True(a.ContactDue > c0.Value && a.ContactDue <= c0.Value.AddHours(Rhythm.HoldMostHours + 1e-6) && WeatherTimeline.HourOf(a.ContactDue) >= rainFrom,
                            $"{run}: under the rain inside its window ({a.ContactDue:HH:mm}, calm {c0:HH:mm}, rain from {rainFrom:HH:mm})");
            else
                Assert.True(a.ContactDue == c0.Value, $"{run}: as built ({a.ContactDue:HH:mm}, calm {c0:HH:mm})");
        }
    }

    // (W4: "the choice among Rhythm.WaitPoints prefers the same") The wait points ahead of Midway, nearest first: rain over a farther one puts it
    // first; calm, the order as built; rain past the forecast's reach of his hours, not read.
    public static void AWaitAheadPrefersRainAlreadyThere()
    {
        TimedAttackTests.Scene s = TimedAttackTests.Find("CVBG Midway");
        CampaignSim sim = s.Sim;
        sim.Weather.Sample = Calm;
        List<Rhythm.AheadPoint> waits = sim.AI.Rhythm.WaitPoints(Red, Ai(sim), s.His, null);
        Assert.True(waits.Count >= 2, $"(two wait points ahead or more: {waits.Count})");
        Assert.True(sim.AI.Rhythm.CoverFirst(waits).Select(w => w.At).SequenceEqual(waits.Select(w => w.At)), "calm: the order as built");
        Rhythm.AheadPoint far = waits[waits.Count - 1];
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, far.At) <= 5 ? Rain(p, utc) : Calm(p, utc);
        List<Rhythm.AheadPoint> covered = sim.AI.Rhythm.CoverFirst(waits);
        Assert.True(GeoPoint.DistanceNm(covered[0].At, far.At) < 1e-6 && covered.Count == waits.Count
                    && covered.Skip(1).Select(w => w.At).SequenceEqual(waits.Take(waits.Count - 1).Select(w => w.At)),
                    $"rain over the farthest ({far.Nm:0} nm on): taken first, the rest in their order");
    }

    // (W4: "It never reorders his groups") Rain over one of his groups: the order the rhythm takes them in (Rhythm.InOrder) is the calm one.
    public static void TheWeatherNeverReordersHisGroups()
    {
        var (sim, midway) = MidwayInRedWaters();
        var (region, _) = RhythmTests.RedWaters(sim);
        sim.AI.Rhythm.Measure(Red, Ai(sim));
        RegionPace pace = RhythmTests.Pace(sim, region);
        List<int> calm = Rhythm.InOrder(pace, false, false, true).Select(g => g.Id).ToList();
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, midway.Position) <= 50 ? Rain(p, utc) : Calm(p, utc);
        sim.AI.Rhythm.Measure(Red, Ai(sim));
        pace = RhythmTests.Pace(sim, region);
        Assert.True(calm.Count > 0 && Rhythm.InOrder(pace, false, false, true).Select(g => g.Id).SequenceEqual(calm), "the same order under rain");
    }

    // --- W5: peaks ----------------------------------------------------------------------------------------------------------------

    // Midway in red's own waters, red busy, a peak planned ahead in her region (RhythmTests.AMissedPeakFollowsHim); the clock at its due.
    private static (CampaignSim Sim, Peak Peak, GeoPoint At) PeakDue()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.Weather.Sample = Calm;
        SideAiState ai = Ai(sim);
        var (_, at) = RhythmTests.RedWaters(sim);
        RhythmTests.AtSea(sim, "CVBG Midway", at);
        RhythmTests.Busy(sim);
        sim.State.Now = sim.State.Definition.start.AddDays(5);
        ai.Rhythm.LastBattle = sim.State.Now.AddHours(-71);
        // ((Merge with P7) An unwarned peak rolled, as below: P7 aims a warned one due within 12 h when planned (no aim at its due time).)
        RhythmTests.RollPeakWarned(sim, false);
        sim.AI.Rhythm.Run(Red, ai);
        Peak peak = ai.Rhythm.Peak;
        Assert.True(peak != null && peak.AimAtDue && peak.Due > sim.State.Now && !peak.StormChecked, $"(a peak planned ahead: due {peak?.Due:dd HH:mm})");
        peak.Warned = false;
        sim.State.Now = peak.Due;
        return (sim, peak, at);
    }

    // A storm (sea state 8) within 200 nm of `at` until `clears` (MaxValue: never).
    private static Func<GeoPoint, DateTime, WeatherSample> StormOver(GeoPoint at, DateTime clears) =>
        (p, utc) => utc < clears && GeoPoint.DistanceNm(p, at) <= 200 ? Sea(p, utc, 8) : Calm(p, utc);

    // (W5: "times peaks for just after a storm clears"; 3 h after, proposed) A storm over Midway at the peak's due time that clears 10 h later:
    // the peak is put off to 3 h after it clears, counted as a put-off, not under way meanwhile, aimed again then; at its new due it runs, the
    // weather not looked at a second time.
    public static void APeakWaitsForTheStormToClear()
    {
        var (sim, peak, at) = PeakDue();
        SideAiState ai = Ai(sim);
        DateTime due = peak.Due, clears = WeatherTimeline.HourOf(due).AddHours(10);
        sim.Weather.Sample = StormOver(at, clears);
        sim.AI.Rhythm.Run(Red, ai);
        Assert.True(peak.Due == clears.AddHours(StormRules.AfterStormHours) && peak.PutOff == 1 && peak.StormFrom == due && peak.StormChecked && peak.AimAtDue
                    && Rhythm.PeakUnderWay(sim.State, ai) == null,
                    $"put off to 3 h after the storm ({peak.Due:dd HH:mm}, clears {clears:dd HH:mm}, put off {peak.PutOff})");
        Assert.True(ai.Rhythm.Peaks == 0 && ai.Rhythm.LastPeakDue == default, "not counted in the week");
        sim.State.Now = peak.Due;
        sim.Weather.Sample = StormOver(at, DateTime.MaxValue);
        sim.AI.Rhythm.Run(Red, ai);
        Assert.True(peak.Due == clears.AddHours(StormRules.AfterStormHours) && !peak.AimAtDue && Rhythm.PeakUnderWay(sim.State, ai) == peak,
                    $"at its new due it runs, whatever the sky ({peak.Due:dd HH:mm}, aim at due {peak.AimAtDue})");
    }

    // (W5: "at most 48 h late (proposed)") A storm that never clears: put off 48 h, once.
    public static void APeakWaitsNoMoreThan48Hours()
    {
        var (sim, peak, at) = PeakDue();
        DateTime due = peak.Due;
        sim.Weather.Sample = StormOver(at, DateTime.MaxValue);
        sim.AI.Rhythm.Run(Red, Ai(sim));
        Assert.True(peak.Due == due.AddHours(StormRules.PeakMostLateHours) && peak.PutOff == 1, $"48 h late at most ({(peak.Due - due).TotalHours:0} h)");
    }

    // (A warned peak is never moved by the weather) A warned peak under the same storm runs at its due.
    // ((Merge with P7) A warned peak is aimed WarnAheadHours before its due (P7, B1), so it is rolled warned when planned (due 22 h on, as
    // RhythmTests.AMissedPeakFollowsHim) and the storm is over its aim from that aim on: neither the aim nor its due time moves it.)
    public static void AWarnedPeakIsNotMovedByWeather()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.Weather.Sample = Calm;
        SideAiState ai = Ai(sim);
        var (_, at) = RhythmTests.RedWaters(sim);
        RhythmTests.AtSea(sim, "CVBG Midway", at);
        RhythmTests.Busy(sim);
        sim.State.Now = sim.State.Definition.start.AddDays(5);
        ai.Rhythm.LastBattle = sim.State.Now.AddHours(-50);
        RhythmTests.RollPeakWarned(sim, true);
        sim.AI.Rhythm.Run(Red, ai);
        Peak peak = ai.Rhythm.Peak;
        Assert.True(peak != null && peak.Warned && peak.AimAtDue && peak.Due > sim.State.Now.AddHours(Rhythm.WarnAheadHours), $"(a warned peak planned ahead: due {peak?.Due:dd HH:mm})");
        DateTime due = peak.Due;
        sim.Weather.Sample = StormOver(at, DateTime.MaxValue);
        sim.State.Now = due.AddHours(-Rhythm.WarnAheadHours);
        sim.AI.Rhythm.Run(Red, ai);
        Assert.True(peak.Due == due && !peak.AimAtDue && peak.PutOff == 0 && peak.StormFrom == default, $"warned: aimed under the storm, not put off ({peak.Due:dd HH:mm})");
        sim.State.Now = due;
        sim.AI.Rhythm.Run(Red, ai);
        Assert.True(peak.Due == due && peak.Warned && peak.PutOff == 0 && Rhythm.PeakUnderWay(sim.State, ai) == peak, $"warned: at its due ({peak.Due:dd HH:mm})");
    }

    // (A landing-anchored peak is never moved by the weather) An anchored peak (Peak.FixedAt, its landing) under the storm at its
    // due runs then; and StormPutOff itself refuses it.
    public static void AnAnchoredPeakIsNotMovedByWeather()
    {
        var (sim, peak, at) = PeakDue();
        peak.FixedAt = sim.State.Now.AddHours(-12);
        peak.EnemyLandingKey = "test-landing";
        peak.AimAtDue = false;
        DateTime due = peak.Due;
        sim.Weather.Sample = StormOver(at, DateTime.MaxValue);
        Assert.True(!sim.AI.Rhythm.StormPutOff(Ai(sim), peak) && !peak.StormChecked, "StormPutOff refuses an anchored peak");
        sim.AI.Rhythm.Run(Red, Ai(sim));
        Assert.True(peak.Due == due && peak.PutOff == 0 && Rhythm.PeakUnderWay(sim.State, Ai(sim)) == peak, $"anchored: at its due ({peak.Due:dd HH:mm})");
    }

    // (Save and reload) The weather's move is decided once and saved in the peak: a save after it reads the same due, flag and first due back,
    // and the loaded game, its weather the same, does not move it again.
    public static void ThePeaksWeatherMoveReplaysAcrossASave()
    {
        var (sim, peak, at) = PeakDue();
        DateTime due = peak.Due, clears = WeatherTimeline.HourOf(due).AddHours(6);
        sim.Weather.Sample = StormOver(at, clears);
        sim.AI.Rhythm.Run(Red, Ai(sim));
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Peak kept = loaded?.AiSides[Red].Rhythm.Peak;
        Assert.True(kept != null && kept.Due == peak.Due && kept.StormChecked && kept.StormFrom == due && kept.PutOff == 1 && kept.AimAtDue,
                    $"the move kept across a save ({kept?.Due:dd HH:mm} against {peak.Due:dd HH:mm}; {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = StormOver(at, DateTime.MaxValue);
        again.State.Now = kept.Due;
        again.AI.Rhythm.Run(Red, again.AI.Memory(Red));
        Assert.True(kept.Due == peak.Due && kept.PutOff == 1 && Rhythm.PeakUnderWay(again.State, again.AI.Memory(Red)) == kept,
                    $"the loaded game does not move it again ({kept.Due:dd HH:mm}, put off {kept.PutOff})");
    }

    // --- Never closer -------------------------------------------------------------------------------------------------------------

    // (Weather NEVER lets the enemy appear closer to him than on a clear day: the cast's "unseen" test keeps reading calm
    // weather) The farthest point off Yokosuka its base still sees on a calm day: under heavy rain and fog everywhere the sea test still
    // calls it inside his sensors (rain cuts radar to 0.85 in a sweep, never in the game master's test).
    public static void RainNeverLetsAnArrivalAppearCloser()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.Weather.Sample = Calm;
        var krivak = new List<string> { "wp_skr_krivak1" };
        BaseDefinition vladivostok = sim.State.Base("vladivostok");
        GeoPoint yokosuka = sim.State.Position(sim.State.Base("yokosuka"));
        TargetSignature looks = Detection.SignatureOf(sim.Catalog, krivak);
        Detection.Watch watch = sim.Detection.WatchOf(Blue);
        GeoPoint? edge = null;
        foreach (double bearing in Enumerable.Range(0, 24).Select(i => 90.0 + 15 * i))
        {
            for (double nm = 400; nm >= 10 && edge == null; nm -= 2)
            {
                GeoPoint p = GeoPoint.Offset(yokosuka, bearing, nm);
                if (!sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) || !watch.Sees(p, ContactKind.Surface, looks, 0))
                    continue;
                if (sim.AI.Cast.SeaRefusal(p, krivak, vladivostok) == "inside his sensors")
                    edge = p;
            }
            if (edge != null)
                break;
        }
        Assert.True(edge != null, "(a point at the edge of Yokosuka's calm reach)");
        sim.Weather.Sample = Rain;
        sim.State.Now = sim.State.Now.AddMinutes(1);
        string why = sim.AI.Cast.SeaRefusal(edge.Value, krivak, vladivostok);
        Assert.True(why == "inside his sensors", $"under heavy rain and fog: still inside his sensors ({why})");
    }
}
