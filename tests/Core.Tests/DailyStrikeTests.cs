using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.23: 1 sortie against a convoy per day, 1 sortie against an enemy fleet per day, 1 base strike per day; intercepts and
// patrols are untouched; those per day not always at the same time; exempt when defending) The enemy's daily strikes.
internal static class DailyStrikeTests
{
    private static readonly string[] Kinds = { Commander.ConvoyStrike, Commander.FleetStrike, Commander.BaseStrike };

    // Today's strikes of every kind due at once for `side` (none flown yet): for the tests of what a strike does, not when.
    internal static void AnyTimeToday(CampaignSim sim, string side = "red")
    {
        foreach (string kind in Kinds)
            sim.AI.Memory(side).StrikesToday[kind] = new DayStrikes { Day = sim.State.Now.Date, Earliest = sim.State.Now.Date };
    }

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    // A blue group put at sea at `at`, holding; a convoy if asked.
    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at, bool convoy = false)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        if (convoy)
            group.Convoy = new Convoy { FromBaseId = "yokosuka", ToBaseId = "yokosuka", Ships = group.Ships.Count };
        return group;
    }

    // Red's planning round at `when` (nothing moves meanwhile).
    private static void PlanAt(CampaignSim sim, DateTime when)
    {
        sim.State.Now = when;
        sim.AI.Memory("red").NextPlan = when;
        sim.AI.Update();
    }

    private static int StrikesAt(CampaignSim sim, TaskForce target) =>
        sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Count(t => t.Mission == AirMission.Strike && t.TargetId == target.Id);

    private static bool BeyondThreat(CampaignSim sim, GeoPoint p) => Beyond(sim, p, Commander.ThreatNm);

    private static bool Beyond(CampaignSim sim, GeoPoint p, double nm) =>
        sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red").All(b => GeoPoint.DistanceNm(sim.State.Position(b), p) > nm);

    // Two convoys within its Backfires' reach, two regiments ready: none before the day's earliest convoy strike, one at it, no
    // second that day (4 h on and more, the side-wide gap over); the next day the other, at that day's time. Saved and loaded
    // between, the day's count holds (before: both, 4 h apart).
    public static void OneConvoyStrikeADay()
    {
        CampaignSim sim = TestWorld.NewSim();
        var regiment = new Squadron { Id = sim.State.NextId(), Name = "Backfire Regiment 2", SideId = "red", BaseId = "knevichi" };
        for (int i = 0; i < 8; i++)
            regiment.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "wp_tu-22m2", Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(regiment);
        Logistics.AddAircraftStores(sim.State.StockOf("knevichi"), sim.Catalog, sim.Catalog.Aircraft("wp_tu-22m2"), 8);
        TaskForce first = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(At(sim, "knevichi"), 160, 360), convoy: true);
        TaskForce second = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "knevichi"), 150, 360), convoy: true);
        Assert.True(BeyondThreat(sim, first.Position) && BeyondThreat(sim, second.Position), "(beyond ThreatNm of red's bases)");
        Commander commander = sim.AI.Commander;
        DateTime day = sim.State.Now.Date, earliest = commander.EarliestStrike("red", Commander.ConvoyStrike, day);
        int Struck() => StrikesAt(sim, first) + StrikesAt(sim, second);

        if (earliest > day)
        {
            PlanAt(sim, earliest.AddMinutes(-1));
            Assert.True(Struck() == 0, $"no convoy strike before {earliest:HHmm}Z");
        }
        PlanAt(sim, earliest);
        Assert.True(Struck() == 1, $"one convoy strike at {earliest:HHmm}Z: {Struck()}");
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 10, 7),
            CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        }), sim.State.Definition, out _, out _);
        Assert.True(loaded.AiSides["red"].StrikesToday.TryGetValue(Commander.ConvoyStrike, out DayStrikes kept) && kept.Day == day && kept.Earliest == earliest && kept.Flown == 1,
                    "the day's convoy strikes saved and loaded");
        foreach (DateTime later in new[] { earliest.AddHours(Commander.StrikeEveryHours), earliest.AddHours(Commander.StrikeEveryHours + 1), day.AddHours(23).AddMinutes(59) })
        {
            PlanAt(sim, later);
            Assert.True(Struck() == 1, $"no second convoy strike that day ({later:HHmm}Z): {Struck()}");
        }
        DateTime next = commander.EarliestStrike("red", Commander.ConvoyStrike, day.AddDays(1));
        if (next > day.AddDays(1))
        {
            PlanAt(sim, day.AddDays(1));
            Assert.True(Struck() == 1, $"none the next day before {next:HHmm}Z");
        }
        PlanAt(sim, next);
        Assert.True(Struck() == 2, $"the next day's at {next:HHmm}Z: {Struck()}");
    }

    // The day's raid on a group already flown: a group worth one beyond ThreatNm of its bases is left alone, and one within it but
    // beyond DefendingNm of every base of its (not attacking one); one within DefendingNm of a base is struck all the same, a
    // landing force too; a landing force farther out is not.
    public static void ADefendingStrikeIsExempt()
    {
        CampaignSim Used(Action<CampaignSim> setup, bool flown = true)
        {
            CampaignSim s = TestWorld.NewSim(c => c.ground.lift["usn_lha_tarawa"] = 3);
            setup(s);
            AnyTimeToday(s);
            if (flown)
                s.AI.Memory("red").StrikesToday[Commander.FleetStrike].Flown = Commander.StrikesADay;
            PlanAt(s, s.State.Now);
            return s;
        }
        TaskForce far = null, off = null, near = null, landing = null;
        CampaignSim farSim = Used(s =>
        {
            far = AtSea(s, "Escort Flotilla 2", GeoPoint.Offset(At(s, "knevichi"), 160, 360));
            TaskForce desron = s.State.TaskForces.First(t => t.Name == "DESRON 15");
            far.Ships.AddRange(desron.Ships.Take(2).ToList());
            desron.Ships.RemoveRange(0, 2);
            Assert.True(BeyondThreat(s, far.Position), "(beyond ThreatNm of red's bases)");
        });
        Assert.True(StrikesAt(farSim, far) == 0, "the group far from its bases: not struck, the day's raid flown");
        CampaignSim offSim = Used(s =>
        {
            off = AtSea(s, "Escort Flotilla 3", GeoPoint.Offset(At(s, "vladivostok"), 150, 200));
            Assert.True(!BeyondThreat(s, off.Position) && Beyond(s, off.Position, Commander.DefendingNm), "(within ThreatNm, beyond DefendingNm)");
        });
        Assert.True(StrikesAt(offSim, off) == 0, "the group 200 nm off its bases: not struck, the day's raid flown");
        CampaignSim freshSim = Used(s => off = AtSea(s, "Escort Flotilla 3", GeoPoint.Offset(At(s, "vladivostok"), 150, 200)), flown: false);
        Assert.True(StrikesAt(freshSim, off) == 1 && freshSim.AI.Memory("red").StrikesToday[Commander.FleetStrike].Flown == 1,
                    "(the same group struck when the day's raid is not flown, and counted)");
        CampaignSim nearSim = Used(s => near = AtSea(s, "Escort Flotilla 3", GeoPoint.Offset(At(s, "vladivostok"), 150, 80)));
        Assert.True(StrikesAt(nearSim, near) == 1, "the group attacking its base: struck");
        CampaignSim landingSim = Used(s => landing = AtSea(s, "ARG Tarawa", GeoPoint.Offset(At(s, "vladivostok"), 150, 80)));
        Assert.True(StrikesAt(landingSim, landing) == 1, "the landing force at its base: struck");
        Assert.True(nearSim.AI.Memory("red").StrikesToday[Commander.FleetStrike].Flown == Commander.StrikesADay
                    && landingSim.AI.Memory("red").StrikesToday[Commander.FleetStrike].Flown == Commander.StrikesADay, "neither counted");
        // (A landing force at the AI's base) A landing force still far from every base of its counts as any group.
        CampaignSim farLandingSim = Used(s =>
        {
            landing = AtSea(s, "ARG Tarawa", GeoPoint.Offset(At(s, "vladivostok"), 150, 200));
            Assert.True(Beyond(s, landing.Position, Commander.DefendingNm), "(beyond DefendingNm)");
        });
        Assert.True(StrikesAt(farLandingSim, landing) == 0, "the landing force 200 nm off its bases: not struck, the day's raid flown");
    }

    // Every strike of the day flown: a raid closing on Knevichi is still intercepted.
    public static void DailyStrikesLeaveInterceptsAlone()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment").BaseId = "knevichi";
        AnyTimeToday(sim);
        foreach (string kind in Kinds)
            sim.AI.Memory("red").StrikesToday[kind].Flown = Commander.StrikesADay;
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight eagles = sim.State.Flights.First(f => f.SideId == "blue" && f.Name == "Eagle 1");
        eagles.Route.Clear();
        SideAiState red = sim.AI.Memory("red");
        red.RaidSeen.Remove(eagles.Id);
        red.RaidClosing.Remove(eagles.Id);
        foreach (double nm in new[] { 200.0, 170.0 })
        {
            eagles.Position = GeoPoint.Offset(At(sim, "knevichi"), 180, nm);
            sim.State.Now = sim.State.Now.AddMinutes(Commander.ReactEveryMinutes);
            red.NextPlan = sim.State.Now.AddHours(1);
            red.NextReact = sim.State.Now;
            sim.AI.Update();
        }
        Assert.True(red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Intercept && t.TargetId == eagles.Id), "the raid intercepted");
    }

    // Each kind's earliest time: the same on every reading, not the same every day, nor the same for the three kinds on a day, and
    // within the first 20 hours.
    public static void DailyStrikeTimesDifferBetweenDays()
    {
        CampaignSim sim = TestWorld.NewSim();
        Commander commander = sim.AI.Commander;
        DateTime start = sim.State.Now.Date;
        List<DateTime> days = Enumerable.Range(0, 7).Select(d => commander.EarliestStrike("red", Commander.ConvoyStrike, start.AddDays(d))).ToList();
        Assert.True(days.Select((t, d) => t - start.AddDays(d)).Distinct().Count() > 1, $"times differ between days: {string.Join(", ", days.Select(t => t.ToString("HHmm")))}");
        Assert.True(days.Select((t, d) => (t - start.AddDays(d)).TotalHours).All(h => h >= 0 && h < Commander.EarliestStrikeLatestHours), "within the day's first 20 hours");
        Assert.True(Kinds.Select(k => commander.EarliestStrike("red", k, start)).Distinct().Count() > 1, "the kinds' times differ on a day");
        Assert.True(commander.EarliestStrike("red", Commander.ConvoyStrike, start.AddHours(13)) == days[0], "the same on every reading of the day");
    }

    // The Guide (In depth > The enemy) says how often it strikes.
    public static void TheGuideStatesTheDailyStrikes()
    {
        // ((The Guide's rewrite) Short: the window of the day, 0000Z to 2000Z, cut as detail.)
        string guide = GuideText.All();
        Assert.True(guide.Contains("One raid a day at warship groups, one at convoys and one at your bases"), "the daily strikes");
        Assert.True(guide.Contains("each at its own time of day"), "their times");
    }
}
