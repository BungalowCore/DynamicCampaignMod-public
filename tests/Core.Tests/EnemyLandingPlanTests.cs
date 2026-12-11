using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P6, package A2) The game master's big landings at its plan
// (EnemyLandings.Plan): the list in its order, one at a time, an entry not live passed over and taken later, its own picks after the list
// (today's ranking, never "notObjectiveFor"; Red Tide's only his conquests and outposts), a beaten landing's retry after the next entry, a week
// on and stronger, given up when beaten twice, a failed opening's retry, no counter-landing within 3 days of his capture; each timed to a
// peak and its force made whole in port 4 hours before it sails, its peak then anchored around its target and never moved; the starting port
// 300 nm from his groups and replayed after a reload, none twice running and the landing lapses; talks call it home; today's ready-when-able
// landings, the landing ships kept per front and the strikes before a landing gone for a game master's side; decided only on the plan.
// East Asia 1985 as the mod ships it, blue played, red taken over (Red Tide for its own picks).
internal static class EnemyLandingPlanTests
{
    private const string Red = "red", Blue = "blue";

    // East Asia, blue played, red taken over now (its plans held: the tests call the landings' plan), blue's fleet in port, the intel cleared.
    private static CampaignSim World(string id = "east_asia_1985", string player = Blue, Action<CampaignDefinition> change = null)
    {
        CampaignSim sim = GameMasterWorlds.Start(id, player, change);
        sim.State.Intel.Clear();
        string enemy = player == Blue ? Red : Blue;
        SideAiState ai = sim.AI.Memory(enemy);
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength(enemy);
        ai.NextPlan = DateTime.MaxValue;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == player && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.State.Flights.RemoveAll(f => f.SideId == player);
        // (The cast's round of the takeover: the lanes red then kept, so that no port of its reads starved for them, as in the game.)
        sim.AI.Cast.Run(enemy, ai);
        return sim;
    }

    private static void Plan(CampaignSim sim, string side = Red) => EnemyLandings.Plan(sim.State, sim.AI, sim.AI.Memory(side));

    private static EnemyLanding Open(CampaignSim sim, string side = Red) => sim.AI.Memory(side).Landings.FirstOrDefault(EnemyLandings.OpenBig);

    private static void Settle(CampaignSim sim, EnemyLanding landing, string outcome)
    {
        landing.Outcome = outcome;
        landing.Why = "the test";
        landing.SettledAt = sim.State.Now;
    }

    private static string Show(EnemyLanding l) => l == null ? "none" : $"{l.Kind} #{l.ListIndex} on {l.TargetId} (try {l.Attempt}, {l.Battalions} bn, {l.Escorts} escorts)";

    // The list's entries of East Asia for red (EnemyLandingPlaces.List): 0 Hakata Bay (a beach), 1 Guam, 2 Ishikari Bay (a beach), 3 Ominato,
    // 4 Port Moresby, 5 Yokosuka.
    private static List<EnemyLandingDefinition> Entries(CampaignSim sim, string side = Red) => EnemyLandingPlaces.List(sim.State.Definition, side);

    // A made landing's force: its record's group.
    private static TaskForce Force(CampaignSim sim, EnemyLanding landing) => sim.State.TaskForces.FirstOrDefault(t => t.Id == landing.GroupId);

    // Decided, then made at its time (the clock moved to its CreateAt, the plan run).
    private static (EnemyLanding Landing, TaskForce Force) Made(CampaignSim sim)
    {
        Plan(sim);
        EnemyLanding landing = Open(sim);
        Assert.True(landing != null && landing.GroupId == 0 && landing.CreateAt > sim.State.Now, $"(decided, not made yet: {Show(landing)})");
        sim.State.Now = landing.CreateAt;
        Plan(sim);
        Assert.True(landing.GroupId != 0 && Force(sim, landing) != null, $"(made at its time: {Show(landing)}, {landing.Outcome} {landing.Why})");
        return (landing, Force(sim, landing));
    }

    // --- The list ---------------------------------------------------------------------------------------------------------------------

    // (Rule 1) In the list's order: the beaches passed over (package C), Guam, then Ominato, then Port Moresby, each once the last is settled.
    public static void TheBigLandingsComeInListOrder()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        List<EnemyLandingDefinition> entries = Entries(sim);
        var seen = new List<string>();
        for (int n = 0; n < 3; n++)
        {
            Plan(sim);
            EnemyLanding landing = Open(sim);
            Assert.True(landing != null && landing.Kind == EnemyLanding.Big, $"a big landing ({Show(landing)})");
            seen.Add(landing.TargetId);
            Settle(sim, landing, EnemyLanding.Taken);
        }
        Assert.True(seen.SequenceEqual(new[] { "guam", "ominato", "port_moresby" }), $"in the list's order: {string.Join(", ", seen)}");
        Assert.True(entries[0].target == null && entries[2].target == null && red.LandingList.PassedOver.Contains(0) && red.LandingList.PassedOver.Contains(2),
                    "the beaches passed over");
    }

    // (Rule 1) The next only after the last is settled: five days of plans with one landing open decide nothing more.
    public static void TheNextBigLandingWaitsUntilTheLastIsSettled()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        Plan(sim);
        EnemyLanding first = Open(sim);
        for (int i = 0; i < 10; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(12);
            Plan(sim);
        }
        Assert.True(red.Landings.Count == 1 && Open(sim) == first, $"one landing, still open ({red.Landings.Count}: {string.Join("; ", red.Landings.Select(Show))})");
        Settle(sim, first, EnemyLanding.Beaten);
        Plan(sim);
        Assert.True(red.Landings.Count == 2 && Open(sim) != first, "the next once it is settled");
    }

    // (Rule 1) Guam red's when its turn comes: passed over, Ominato instead; Guam his again: taken from the passed over first.
    public static void AnEntryNotYetLiveIsPassedOverAndTakenLater()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        sim.State.BaseOwner["guam"] = Red;
        Plan(sim);
        EnemyLanding first = Open(sim);
        Assert.True(first?.TargetId == "ominato" && red.LandingList.PassedOver.Contains(1), $"Guam passed over, Ominato next ({Show(first)})");
        Settle(sim, first, EnemyLanding.Taken);
        sim.State.BaseOwner["guam"] = Blue;
        Plan(sim);
        EnemyLanding second = Open(sim);
        Assert.True(second?.TargetId == "guam" && second.ListIndex == 1 && !red.LandingList.PassedOver.Contains(1), $"Guam his again: taken now ({Show(second)})");
    }

    // (Rule 2: "No end") The list used up: the game master's own pick, a base of his a landing can take, not "notObjectiveFor".
    public static void AfterTheListTheGameMasterPicks()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        red.LandingList.Next = Entries(sim).Count;
        Plan(sim);
        EnemyLanding pick = Open(sim);
        BaseDefinition b = sim.State.Base(pick?.TargetId);
        Assert.True(pick != null && pick.ListIndex == EnemyLanding.OwnPick && pick.Kind == EnemyLanding.Big && sim.State.OwnerOf(b.id) == Blue && Invasions.Landable(b)
                    && !b.IsObjectiveExemptFor(Red), $"its own pick ({Show(pick)})");
    }

    // (Never notObjectiveFor) Ominato made "notObjectiveFor" red (Hawaii, the real ones, lies beyond its landing ships' 9 days),
    // every other base of blue's but Guam handed to red: the pick is Guam, never Ominato nearer by; Guam red's too: none.
    public static void TheGameMasterNeverPicksNotObjectiveOrHomeland()
    {
        CampaignSim sim = World(change: d => d.Base("ominato").notObjectiveFor.Add(Red));
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        red.LandingList.Next = Entries(sim).Count;
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue && b.id is not ("guam" or "andersen" or "ominato" or "misawa")).ToList())
            sim.State.BaseOwner[b.id] = Red;
        BaseDefinition ominato = sim.State.Base("ominato");
        Assert.True(ominato.IsObjectiveExemptFor(Red) && sim.State.OwnerOf(ominato.id) == Blue && EnemyLandings.Ports(sim.State, sim.Orders.Nav, Red, ominato, 10).Count > 0,
                    "(Ominato his, notObjectiveFor red, in reach of a port of red's)");
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "guam", $"Guam ({Show(Open(sim))})");
        Settle(sim, Open(sim), EnemyLanding.Taken);
        sim.State.BaseOwner["guam"] = sim.State.BaseOwner["andersen"] = Red;
        Plan(sim);
        Assert.True(Open(sim) == null, $"never Ominato ({Show(Open(sim))})");
    }

    // Red Tide, blue the game master's, its list used up: its own picks only his conquests (a base of
    // blue's at the start he holds) and his listed outposts, never his homeland, until none is left.
    public static void RedTideOwnPicksAreOnlyHisConquestsAndOutposts()
    {
        CampaignSim sim = World("pacific_1985_red_tide", Red);
        CampaignDefinition definition = sim.State.Definition;
        SideAiState blue = sim.AI.Memory(Blue);
        blue.LandingList.OpeningsChecked = true;
        blue.LandingList.Next = Entries(sim, Blue).Count;
        BaseDefinition conquest = definition.bases.First(b => b.id == "white_beach");
        sim.State.BaseOwner[conquest.id] = Red;
        var picks = new List<string>();
        for (int n = 0; n < 12; n++)
        {
            Plan(sim, Blue);
            EnemyLanding pick = Open(sim, Blue);
            if (pick == null)
                break;
            BaseDefinition b = sim.State.Base(pick.TargetId);
            picks.Add(b.id);
            Assert.True((b.side == Blue || EnemyLandingPlaces.Outpost(definition, Red, b)) && !EnemyLandingPlaces.Homeland(definition, Red, b),
                        $"{b.name}: his conquest or an outpost, never his homeland");
            Settle(sim, pick, EnemyLanding.Taken);
            foreach (BaseDefinition x in sim.Invasions.CapturePlace(b))
                sim.State.BaseOwner[x.id] = Blue;
        }
        Assert.True(picks.Contains(conquest.id) && picks.Count >= 2 && Open(sim, Blue) == null, $"picks: {string.Join(", ", picks)}; then none");
    }

    // --- Beaten, the retry, the openings -----------------------------------------------------------------------------------------------

    // (Rule 3) Guam beaten: Ominato comes first, then Port Moresby while the week runs; a week after the failure, Guam once more.
    public static void AfterABeatenLandingTheNextEntryComesFirstThenTheRetry()
    {
        CampaignSim sim = World();
        sim.AI.Memory(Red).LandingList.OpeningsChecked = true;
        Plan(sim);
        EnemyLanding guam = Open(sim);
        Settle(sim, guam, EnemyLanding.Beaten);
        DateTime failed = sim.State.Now;
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "ominato", $"the next entry first ({Show(Open(sim))})");
        Settle(sim, Open(sim), EnemyLanding.Taken);
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays - 0.5);
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "port_moresby", $"within the week: the list goes on ({Show(Open(sim))})");
        Settle(sim, Open(sim), EnemyLanding.Taken);
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays);
        Plan(sim);
        EnemyLanding retry = Open(sim);
        Assert.True(retry?.TargetId == "guam" && retry.Kind == EnemyLanding.Retry && retry.Attempt == 2 && retry.ListIndex == 1, $"then the retry ({Show(retry)})");
    }

    // (Rule 3: "not sooner than a week later and stronger") With another settled since, not before 7 days; then half again its battalions and
    // two escorts more (proposed).
    public static void ABeatenLandingComesBackOnceAWeekLaterAndStronger()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        Plan(sim);
        EnemyLanding guam = Open(sim);
        Settle(sim, guam, EnemyLanding.Beaten);
        DateTime failed = sim.State.Now;
        Plan(sim);
        Settle(sim, Open(sim), EnemyLanding.Taken);
        // (Nothing else to land on meanwhile: the list used up, every other base of his red's.)
        red.LandingList.Next = Entries(sim).Count;
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue && b.id is not ("guam" or "andersen")).ToList())
            sim.State.BaseOwner[b.id] = Red;
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays).AddHours(-1);
        Plan(sim);
        Assert.True(Open(sim) == null, $"not within the week ({Show(Open(sim))})");
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays);
        Plan(sim);
        EnemyLanding retry = Open(sim);
        BaseDefinition target = sim.State.Base("guam");
        int wanted = Commander.Wanted(sim.AI.Commander.KnownDefence(sim.AI.View(Red), target));
        Assert.True(retry?.TargetId == "guam" && retry.Battalions == (int)Math.Ceiling(EnemyLandings.BigBattalions(sim.State, target) * EnemyLandings.RetryBattalionsTimes)
                    && retry.Battalions > guam.Battalions && retry.Escorts == Math.Min(Commander.EscortMost, wanted + EnemyLandings.RetryEscorts) && retry.Escorts >= guam.Escorts,
                    $"stronger: {Show(retry)} against {Show(guam)}");
    }

    // (5 to 9 escorts by his defences) A retry's two escorts more never take it above 9; its battalions carry the
    // rest of its strength.
    public static void TheRetrysEscortsStayWithinHisRange()
    {
        Assert.True(EnemyLandings.EscortsFor(0, retry: false) == Commander.EscortLeast && EnemyLandings.EscortsFor(0, retry: true) == Commander.EscortLeast + EnemyLandings.RetryEscorts,
                    "two more against no known defence");
        for (double defence = 0; defence <= 20; defence += 0.5)
            Assert.True(EnemyLandings.EscortsFor(defence, retry: true) <= Commander.EscortMost && EnemyLandings.EscortsFor(defence, retry: true) >= EnemyLandings.EscortsFor(defence, retry: false),
                        $"defence {defence}: {EnemyLandings.EscortsFor(defence, retry: true)} escorts");
    }

    // (The next entry comes first, and the failed one is tried once more after it) Guam beaten, more than a week gone by, but no
    // other landing settled since: the next entry, Ominato, comes first, not the retry.
    public static void ARetryWaitsForTheNextLandingNotOnlyTheWeek()
    {
        CampaignSim sim = World();
        sim.AI.Memory(Red).LandingList.OpeningsChecked = true;
        Plan(sim);
        Settle(sim, Open(sim), EnemyLanding.Beaten);
        sim.State.Now = sim.State.Now.AddDays(EnemyLandings.RetryWaitDays + 1);
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "ominato" && Open(sim).Kind == EnemyLanding.Big, $"the next entry first, the week notwithstanding ({Show(Open(sim))})");
    }

    // (P6) A landing that lapsed for want of a port never came: it is not the one "after" the failed one. Guam beaten, Ominato
    // lapsed, a week on: Port Moresby, not Guam's retry.
    public static void ALapsedLandingIsNotTheOneAfterTheFailedOne()
    {
        CampaignSim sim = World();
        sim.AI.Memory(Red).LandingList.OpeningsChecked = true;
        Plan(sim);
        Settle(sim, Open(sim), EnemyLanding.Beaten);
        DateTime failed = sim.State.Now;
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "ominato", $"(Ominato next: {Show(Open(sim))})");
        Settle(sim, Open(sim), EnemyLanding.Lapsed);
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays + 1);
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "port_moresby", $"the list goes on, Guam still waits ({Show(Open(sim))})");
    }

    // (P6: an owed place never blocked for good) Guam beaten and nothing else to land on (the list used up, every other base of his
    // red's): no other landing can come, so a week on Guam's retry comes all the same.
    public static void ARetryOwedComesWhenNothingElseCan()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        Plan(sim);
        Settle(sim, Open(sim), EnemyLanding.Beaten);
        DateTime failed = sim.State.Now;
        red.LandingList.Next = Entries(sim).Count;
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue && b.id is not ("guam" or "andersen")).ToList())
            sim.State.BaseOwner[b.id] = Red;
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays).AddHours(-1);
        Plan(sim);
        Assert.True(Open(sim) == null, $"not within the week ({Show(Open(sim))})");
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays);
        Plan(sim);
        EnemyLanding retry = Open(sim);
        Assert.True(retry?.TargetId == "guam" && retry.Kind == EnemyLanding.Retry && retry.Attempt == 2, $"Guam once more ({Show(retry)})");
    }

    // (Rule 3: "Beaten again, given up") The retry beaten too: Guam given up for good, never picked again.
    public static void BeatenTwiceTheTargetIsGivenUp()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        Plan(sim);
        Settle(sim, Open(sim), EnemyLanding.Beaten);
        DateTime failed = sim.State.Now;
        Plan(sim);
        Settle(sim, Open(sim), EnemyLanding.Taken);
        sim.State.Now = failed.AddDays(EnemyLandings.RetryWaitDays);
        Plan(sim);
        EnemyLanding retry = Open(sim);
        Assert.True(retry?.Kind == EnemyLanding.Retry && retry.TargetId == "guam", $"(the retry: {Show(retry)})");
        Settle(sim, retry, EnemyLanding.Beaten);
        red.LandingList.Next = Entries(sim).Count;
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue && b.id is not ("guam" or "andersen")).ToList())
            sim.State.BaseOwner[b.id] = Red;
        sim.State.Now = sim.State.Now.AddDays(EnemyLandings.RetryWaitDays + 1);
        Plan(sim);
        Assert.True(red.LandingList.GivenUp.Contains("guam") && Open(sim) == null && red.LandingList.Retries.All(r => r.TargetId != "guam"),
                    $"given up ({Show(Open(sim))})");
    }

    // East Asia's Sasebo openings settled with Sasebo his: one retry owed (the opening the first try); the next entry, Guam,
    // comes first; a week on, Sasebo once more, stronger, by the retry's rule.
    public static void AFailedOpeningIsTriedOnceMoreAfterTheNextEntry()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        Plan(sim);
        Assert.True(red.LandingList.Retries.Count(r => r.TargetId == "sasebo" && r.ListIndex == EnemyLanding.OpeningRetry) == 1, "one retry owed for Sasebo");
        Assert.True(Open(sim)?.TargetId == "guam", $"the next entry first ({Show(Open(sim))})");
        Settle(sim, Open(sim), EnemyLanding.Taken);
        sim.State.Now = red.TakeoverAt.AddDays(EnemyLandings.RetryWaitDays);
        Plan(sim);
        EnemyLanding retry = Open(sim);
        Assert.True(retry?.TargetId == "sasebo" && retry.Kind == EnemyLanding.Retry && retry.ListIndex == EnemyLanding.OpeningRetry && retry.Attempt == 2,
                    $"Sasebo once more ({Show(retry)})");
    }

    // Sasebo taken by the openings: no retry.
    public static void ATakenOpeningHasNoRetry()
    {
        CampaignSim sim = World();
        foreach (BaseDefinition b in sim.Invasions.CapturePlace(sim.State.Base("sasebo")))
            sim.State.BaseOwner[b.id] = Red;
        Plan(sim);
        Assert.True(sim.AI.Memory(Red).LandingList.OpeningsChecked && sim.AI.Memory(Red).LandingList.Retries.Count == 0, "none owed");
    }

    // (Not before 3 days) Guam taken by him a day before Guam's landing would sail: it sails no sooner than 3 days after.
    public static void NoCounterLandingSailsWithinThreeDaysOfHisCapture()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        Plan(sim);
        DateTime free = Open(sim).SailAt;
        red.Landings.Clear();
        red.LandingList.Next = 0;
        red.LandingList.PassedOver.Clear();
        DateTime taken = free.AddDays(-1);
        sim.State.CapturedAt["guam"] = taken;
        Plan(sim);
        EnemyLanding landing = Open(sim);
        Assert.True(landing?.TargetId == "guam" && landing.SailAt >= taken.AddDays(EnemyLandings.CounterLandingDays),
                    $"sails {landing?.SailAt:dd HH:mm}, his capture {taken:dd HH:mm} (without it {free:dd HH:mm})");
    }

    // --- When, the peak -----------------------------------------------------------------------------------------------------------

    // (Rules 4, 6) Its whole force made in its starting port CreateAheadHours before it sails: its landing ships with twice his
    // garrison aboard and its escorts in one group, in port, unseen by the cast's test, keyed, held in port until it sails.
    public static void TheForceIsMadeWholeInPortFourHoursBeforeItSails()
    {
        CampaignSim sim = World();
        var (landing, force) = Made(sim);
        BaseDefinition guam = sim.State.Base("guam");
        double ahead = (landing.SailAt - landing.CreateAt).TotalHours;
        Assert.True(ahead > EnemyLandings.CreateAheadHours - CampaignAI.PlanEveryHours - 1e-6 && ahead <= EnemyLandings.CreateAheadHours + 1e-6, $"made {ahead:0.0} h before it sails");
        Assert.True(!force.AtSea && force.PortId == landing.PortId && force.Ships.All(s => s.CastAdded), $"whole, in port at {landing.PortId}");
        Assert.True(sim.Invasions.Battalions(force) == EnemyLandings.BigBattalions(sim.State, guam) && landing.Battalions == sim.Invasions.Battalions(force),
                    $"twice his garrison: {sim.Invasions.Battalions(force)}");
        Assert.True(force.Ships.Count(s => sim.Invasions.LiftOf(s) == 0) == landing.Escorts && landing.Escorts >= Commander.EscortLeast, $"its {landing.Escorts} escorts with it");
        SideAiState red = sim.AI.Memory(Red);
        Assert.True(red.TaskOf(force.Id) is InvasionTask { EnemyLandingKey: string key, Opening: false } task && key == landing.Key && task.NotBefore == landing.SailAt, "keyed, sails at its time");
        AiContext context = sim.AI.Context;
        context.Ai = red;
        sim.State.Now = landing.SailAt.AddHours(-1);
        Assert.True(red.TaskOf(force.Id).Execute(context) && !force.AtSea && force.Route.Count == 0, "held in port until then");
    }

    // The peak anchored as the force is made: fixed, its landing named, around Guam's sea region, its approach in the peak's 24 h.
    public static void ABigLandingMeetsItsPeak()
    {
        CampaignSim sim = World();
        var (landing, force) = Made(sim);
        RhythmState r = sim.AI.Memory(Red).Rhythm;
        Peak peak = r.Peak?.EnemyLandingKey == landing.Key ? r.Peak : r.Anchored;
        Assert.True(peak != null && peak.FixedAt == sim.State.Now && peak.EnemyLandingKey == landing.Key && !peak.AimAtDue && landing.PeakDue == peak.Due, "anchored to it");
        DateTime approach = landing.SailAt.AddHours(landing.SailHours);
        Assert.True(approach >= peak.Due && approach <= peak.Due.AddHours(Rhythm.PeakHours), $"its approach {approach:dd HH:mm} in the peak {peak.Due:dd HH:mm} + 24 h");
        Assert.True(landing.SailHours > 24, $"(a sail of {landing.SailHours / 24:0.0} days)");
    }

    // (Around the landing's target) The anchored peak's region is Guam's.
    public static void TheLandingsPeakIsAimedAroundItsTarget()
    {
        CampaignSim sim = World();
        var (landing, _) = Made(sim);
        RhythmState r = sim.AI.Memory(Red).Rhythm;
        Peak peak = r.Peak?.EnemyLandingKey == landing.Key ? r.Peak : r.Anchored;
        Assert.True(peak.Region == Rhythm.RegionKey(sim.State, sim.State.Position(sim.State.Base("guam"))), $"Guam's region ({peak.Region})");
    }

    // (A short sail) Sasebo's retry from a port a few hours off: the week's own peak, planned at the forecast time
    // and aimed at his strongest force elsewhere (Guam's sea), is under way when the force is made. That peak becomes the landing's: at the
    // landing's approach the peak under way is fixed, the landing's, around Sasebo.
    public static void AShortSailsLandingTakesOverTheWeeksPeak()
    {
        // (Its starting port Chinhae, across the strait: the data's own ports put first.)
        CampaignSim sim = World(change: d => d.enemyLandings.First(e => e.opening && e.side == Red && e.target == "sasebo").from = new List<string> { "chinhae" });
        SideAiState red = sim.AI.Memory(Red);
        Plan(sim);
        Settle(sim, Open(sim), EnemyLanding.Taken);
        sim.State.Now = red.TakeoverAt.AddDays(EnemyLandings.RetryWaitDays);
        Plan(sim);
        EnemyLanding landing = Open(sim);
        Assert.True(landing?.TargetId == "sasebo" && landing.SailHours < 8, $"(Sasebo, a short sail: {Show(landing)}, {landing?.SailHours:0.0} h from {string.Join(", ", landing?.PortsTried ?? new List<string>())})");
        string elsewhere = Rhythm.RegionKey(sim.State, sim.State.Position(sim.State.Base("guam")));
        string around = Rhythm.RegionKey(sim.State, sim.State.Position(sim.State.Base("sasebo")));
        Assert.True(elsewhere != around, "(another sea)");
        red.Rhythm.Peak = new Peak { Due = landing.PeakDue, Region = elsewhere, Factor = Rhythm.Of(sim.State).PeakFactor, PlannedAt = sim.State.Now, Why = "the beat" };
        sim.State.Now = landing.CreateAt;
        Assert.True(Rhythm.PeakUnderWay(sim.State, red)?.Region == elsewhere, "(the week's peak under way elsewhere when the force is made)");
        Plan(sim);
        Assert.True(landing.GroupId != 0, $"(made: {landing.Outcome} {landing.Why})");
        DateTime approach = landing.SailAt.AddHours(landing.SailHours);
        sim.State.Now = approach;
        Peak under = Rhythm.PeakUnderWay(sim.State, red);
        Assert.True(under != null && under.EnemyLandingKey == landing.Key && under.FixedAt != default && under.Region == around && landing.PeakDue == under.Due && red.Rhythm.Anchored == null,
                    $"at its approach {approach:dd HH:mm}: the landing's peak around Sasebo ({under?.Region}, {under?.EnemyLandingKey ?? "not the landing's"})");
    }

    // (Peak.FixedAt) Nothing moves it: his heavy loss (the put-off), and at its due time nothing of his at sea (the re-aim, a day's put-off).
    public static void AFixedPeakIsNeverMoved()
    {
        CampaignSim sim = World();
        var (landing, _) = Made(sim);
        SideAiState red = sim.AI.Memory(Red);
        RhythmState r = red.Rhythm;
        if (r.Peak?.EnemyLandingKey != landing.Key)
            r.Peak = null;
        void Round()
        {
            r.Through = default;
            sim.AI.Rhythm.Run(Red, red);
        }
        Round();
        Peak peak = r.Peak;
        Assert.True(peak?.EnemyLandingKey == landing.Key, "(the anchored peak the peak)");
        DateTime due = peak.Due;
        string region = peak.Region;
        r.HisLossAt = sim.State.Now;
        Round();
        Assert.True(r.Peak == peak && peak.Due == due && peak.PutOff == 0, $"his heavy loss: not put off ({peak.Due:dd HH:mm} for {due:dd HH:mm})");
        Assert.True(sim.State.TaskForces.All(t => t.SideId != Blue || !t.AtSea), "(nothing of his at sea)");
        sim.State.Now = due;
        Round();
        Assert.True(r.Peak == peak && peak.Due == due && peak.Region == region && peak.PutOff == 0 && Rhythm.PeakUnderWay(sim.State, red) == peak,
                    $"at its due time: under way where it was aimed ({peak.Due:dd HH:mm}, {peak.Region})");
    }

    // --- The port --------------------------------------------------------------------------------------------------------------------

    // (Rule 4) His DESRON 15 120 nm off the first of its starting ports when the force is due: made at another, 300 nm from every group of his.
    public static void TheStartingPortIsThreeHundredMilesFromHisGroups()
    {
        CampaignSim sim = World();
        Plan(sim);
        EnemyLanding landing = Open(sim);
        BaseDefinition first = sim.State.Base(landing.PortsTried[0]);
        Assert.True(landing.PortsTried.Count > 1, $"(ports in order: {string.Join(", ", landing.PortsTried)})");
        GameMasterWorlds.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, sim.State.Position(first), 120));
        sim.State.Now = landing.CreateAt;
        Plan(sim);
        BaseDefinition port = sim.State.Base(landing.PortId);
        Assert.True(landing.GroupId != 0 && port != null && port.id != first.id, $"not at {first.name} ({port?.name})");
        Assert.True(sim.State.TaskForces.Where(t => t.SideId == Blue).All(t => GeoPoint.DistanceNm(t.Position, sim.State.Position(port)) >= Cast.ArriveClearNm),
                    $"{port.name} 300 nm from his groups");
    }

    // (Decided and saved) Decided, saved and loaded: made in the same port, of the same ships, as without the reload.
    public static void TheStartingPortReplaysAcrossAReload()
    {
        CampaignSim sim = World();
        Plan(sim);
        EnemyLanding landing = Open(sim);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p6a2" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        loaded.NoShipCap = sim.State.NoShipCap;
        loaded.NoFarSea = sim.State.NoFarSea;
        var again = new CampaignSim(loaded, GameMasterWorlds.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        sim.State.Now = landing.CreateAt;
        again.State.Now = landing.CreateAt;
        Plan(sim);
        Plan(again);
        EnemyLanding back = Open(again);
        string Ships(CampaignSim s, EnemyLanding l) => string.Join(",", Force(s, l).Ships.Select(h => h.UnitIni).OrderBy(u => u));
        Assert.True(back.PortId == landing.PortId && back.SailAt == landing.SailAt && Ships(again, back) == Ships(sim, landing) && back.Key == landing.Key,
                    $"the same port ({back.PortId} / {landing.PortId}), time and ships");
    }

    // (My call: "none twice running, the entry lapses") Its only port watched at its time: the next peak; watched again: lapsed, the list goes
    // on, and it is taken up again once another landing is settled.
    public static void NoPortTwiceTheEntryLapses()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        Plan(sim);
        EnemyLanding landing = Open(sim);
        string only = landing.PortsTried[0];
        landing.PortsTried.RemoveAll(p => p != only);
        GameMasterWorlds.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, sim.State.Position(sim.State.Base(only)), 120));
        DateTime peak = landing.PeakDue;
        sim.State.Now = landing.CreateAt;
        Plan(sim);
        Assert.True(landing.GroupId == 0 && landing.Outcome == null && landing.PortTries == 1 && landing.TriedPeakDue == peak && landing.PeakDue > peak.AddHours(Rhythm.PeakHours),
                    $"a later peak ({landing.PeakDue:dd HH:mm} after {peak:dd HH:mm})");
        sim.State.Now = landing.CreateAt;
        Plan(sim);
        Assert.True(landing.Outcome == EnemyLanding.Lapsed && landing.GroupId == 0, $"lapsed ({landing.Outcome}: {landing.Why})");
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "ominato" && red.LandingList.Retries.Any(r => r.Lapsed && r.TargetId == "guam"), $"the list goes on, Guam owed ({Show(Open(sim))})");
        Settle(sim, Open(sim), EnemyLanding.Taken);
        Plan(sim);
        Assert.True(Open(sim)?.TargetId == "guam" && Open(sim).Kind == EnemyLanding.Big && Open(sim).Attempt == 1, $"Guam taken up again as it was ({Show(Open(sim))})");
    }

    // (Talks) A force made and in port: called home at no cost (its record called off, no war will); while they are open nothing else is
    // decided or made.
    public static void TalksCallOffAForceInPort()
    {
        CampaignSim sim = World();
        var (landing, force) = Made(sim);
        SideAiState red = sim.AI.Memory(Red);
        int changes = sim.State.WarWill.Changes.Count;
        sim.State.WarWill.TalksOpen = true;
        Plan(sim);
        InvasionTask task = red.Tasks.OfType<InvasionTask>().Single(t => t.EnemyLandingKey == landing.Key);
        AiContext context = sim.AI.Context;
        context.Ai = red;
        Assert.True(task.Homeward && !task.Execute(context) && landing.Outcome == EnemyLanding.CalledOff && sim.State.WarWill.Changes.Count == changes,
                    $"called off at no cost ({landing.Outcome}: {landing.Why})");
        for (int i = 0; i < 4; i++)
        {
            sim.State.Now = sim.State.Now.AddDays(1);
            Plan(sim);
        }
        Assert.True(red.Landings.Count == 1, "nothing more while the talks are open");
        sim.State.WarWill.TalksOpen = false;
        Plan(sim);
        Assert.True(Open(sim) != null, "after them the next");
    }

    // A Chinese-led force only for a target within China's waters: Guam refused, Sasebo made of Chinese ships, when red's lift is
    // China's alone.
    public static void AChineseLandingForceIsMadeOnlyForATargetInItsWaters()
    {
        CampaignSim sim = World(change: d =>
        {
            foreach (string unit in d.ground.lift.Keys.Where(u => !u.StartsWith("plan_", StringComparison.Ordinal)).ToList())
                d.ground.lift.Remove(unit);
        });
        SideAiState red = sim.AI.Memory(Red);
        HomeWaters home = sim.AI.Cast.Home;
        foreach (string id in new[] { "guam", "sasebo" })
        {
            BaseDefinition target = sim.State.Base(id);
            var landing = new EnemyLanding { Key = $"red:test:{id}", TargetId = id, Battalions = 4 };
            red.Landings.Add(landing);
            EnemyLandings.Force force = EnemyLandings.Compose(sim.State, sim.AI, landing, Red, target, strict: true, out string refused);
            bool inside = home.Allows(Red, "China", sim.State.Position(target));
            Assert.True(inside == (id == "sasebo"), $"({target.name} {(inside ? "within" : "beyond")} China's waters)");
            Assert.True(inside ? force?.Navy == "China" : force == null && refused.Contains("home waters"), $"{target.name}: {force?.Navy ?? refused}");
        }
    }

    // --- Today's landings off ------------------------------------------------------------------------------------------------------

    // Red's landing groups ready in port at Vladivostok and a landing called for now: its commander mounts none (a
    // game master's side after its takeover lands only by its own plan).
    public static void NoReadyWhenAbleLandingsUnderTheGameMaster()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.Tasks.RemoveAll(t => t is InvasionTask || t is CoverLandingTask);
        BaseDefinition vladivostok = sim.State.Base("vladivostok");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && sim.Invasions.LiftOf(t) > 0).ToList())
        {
            t.Route.Clear();
            t.PortId = vladivostok.id;
            t.Position = sim.State.Position(vladivostok);
            t.InPortSince = sim.State.Now.AddDays(-3);
            foreach (Hull ship in t.Ships)
                Logistics.Fill(ship, sim.Catalog.Ship(ship.UnitIni));
        }
        red.LandingList.OpeningsChecked = true;
        red.InvadeNow = true;
        red.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(!red.Tasks.OfType<InvasionTask>().Any(t => t.EnemyLandingKey == null) && !red.Tasks.OfType<CoverLandingTask>().Any(),
                    $"none of today's ({string.Join("; ", red.Tasks.OfType<InvasionTask>().Select(t => t.Describe(sim.State)))})");
    }

    // A keyed landing at sea for Sasebo, under the fog, its fields never looked at: a day of red's plans (the force held
    // where it is) strikes none of his fields near Sasebo and gives no cover task.
    public static void NoCoverTaskOrPreStrikes()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.Tasks.RemoveAll(t => t is CoverLandingTask);
        BaseDefinition sasebo = sim.State.Base("sasebo");
        string said = ExerciseControl.EnemyLandingOn(sim.State, sim.AI, sasebo, warned: false, force: true);
        EnemyLanding landing = red.Landings.Single();
        TaskForce force = Force(sim, landing);
        Assert.True(force != null, $"(made: {said})");
        GeoPoint off = GameMasterWorlds.OpenWater(sim, sim.State.Position(sasebo), 150);
        List<BaseDefinition> fields = sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == Blue
                                                                             && GeoPoint.DistanceNm(sim.State.Position(b), sim.State.Position(sasebo)) <= Commander.LandingFieldsNm).ToList();
        Assert.True(fields.Count > 0, "(his fields near Sasebo)");
        for (int i = 0; i < 48; i++)
        {
            GameMasterWorlds.AtSea(sim, force.Name, off);
            red.NextPlan = sim.State.Now;
            sim.AI.Update();
            Assert.True(!red.StruckBases.Keys.Any(id => fields.Any(f => f.id == id)) && !red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && fields.Any(f => f.id == t.BaseId))
                        && !red.Tasks.OfType<CoverLandingTask>().Any(),
                        $"{sim.State.Now:dd HH:mm}: no strike before it ({string.Join("; ", red.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State)))})");
            sim.State.Now = sim.State.Now.AddHours(0.5);
        }
    }

    // (No landing ships kept per front) An older save's landing ships idle in port with no landing of their own: no use of their
    // side's any more (Rhythm.Use), so they leave by the cast's rules.
    public static void IdleLandingShipsAreNoLongerKept()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        BaseDefinition vladivostok = sim.State.Base("vladivostok");
        TaskForce idle = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && sim.Invasions.LiftOf(t) > 0);
        red.Tasks.RemoveAll(t => t.MoverId == idle.Id || t is CoverLandingTask);
        idle.Route.Clear();
        idle.PortId = vladivostok.id;
        idle.Position = sim.State.Position(vladivostok);
        idle.Ships.RemoveAll(s => sim.Invasions.LiftOf(s) == 0);
        Dictionary<int, string> uses = sim.AI.Rhythm.UsesNow(Red, red);
        Assert.True(uses.TryGetValue(idle.Id, out string use) && use != "a landing of its side", $"{idle.Name}: {use}");
    }

    // (The openings) Before its takeover nothing of this: no landing decided, the opening landings unkeyed as authored.
    public static void TheOpeningLandingsStay()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = false;
        Plan(sim);
        Assert.True(red.Landings.Count == 0 && !red.LandingList.OpeningsChecked, "nothing before the takeover");
        Assert.True(red.Tasks.OfType<InvasionTask>().Any(t => t.Opening) && red.Tasks.OfType<InvasionTask>().All(t => t.EnemyLandingKey == null), "the openings as authored");
    }

    // --- Saves, the plan clock -----------------------------------------------------------------------------------------------------

    // (Decided once) Decided, saved, loaded: the same record, the same timing after the next plan, nothing decided twice.
    public static void ALandingIsDecidedOnceAndReplaysAcrossASave()
    {
        CampaignSim sim = World();
        Plan(sim);
        EnemyLanding landing = Open(sim);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p6a2" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        loaded.NoShipCap = sim.State.NoShipCap;
        loaded.NoFarSea = sim.State.NoFarSea;
        var again = new CampaignSim(loaded, GameMasterWorlds.Nav("east_asia_1985"), sim.Catalog);
        EnemyLanding back = again.AI.Memory(Red).Landings.Single();
        Assert.True(back.Key == landing.Key && back.TargetId == landing.TargetId && back.Warned == landing.Warned && back.Battalions == landing.Battalions && back.Escorts == landing.Escorts
                    && back.PortsTried.SequenceEqual(landing.PortsTried) && back.SailAt == landing.SailAt && back.CreateAt == landing.CreateAt && back.PeakDue == landing.PeakDue
                    && Math.Abs(back.SailHours - landing.SailHours) < 1e-9, "the same record");
        sim.State.Now = again.State.Now = sim.State.Now.AddHours(6);
        Plan(sim);
        Plan(again);
        Assert.True(again.AI.Memory(Red).Landings.Count == 1 && back.SailAt == landing.SailAt && back.CreateAt == landing.CreateAt, "decided once, timed alike");
    }

    // ("On the 30-minute plan clock") A step between plans decides nothing; the plan does.
    public static void LandingsAreDecidedOnlyOnThePlan()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.NextPlan = sim.State.Now.AddMinutes(10);
        sim.AI.Update();
        Assert.True(red.Landings.Count == 0, "between plans: nothing");
        red.NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(red.Landings.Count == 1, "at the plan: decided");
    }
}
