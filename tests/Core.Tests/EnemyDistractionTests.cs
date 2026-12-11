using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P6, package D, D1-D6) The game master's distractions at its plan
// (EnemyLandings.Distractions): one 1-2 days before each big landing, in another area, else one a week, never two open; the small real landing
// on minor places only (his homeland's in Red Tide), a feint made as a landing that turns home at no cost and never goes in, a lane or depot
// offensive of 2-3 days never on a peak's day, a fleet demonstration that withdraws when challenged; all on top of the usual strength; one
// surprise per task force a day. East Asia 1985 as the mod ships it, blue played, red taken over (Red Tide for his homeland).
internal static class EnemyDistractionTests
{
    private const string Red = "red", Blue = "blue";

    // As EnemyLandingPlanTests' world: red taken over now (its plans held: the tests call its plan), blue's fleet in port, the intel cleared.
    private static CampaignSim World(string id = "east_asia_1985", string player = Blue, Action<CampaignDefinition> change = null)
    {
        CampaignSim sim = GameMasterWorlds.Start(id, player, change);
        // (War will counted, so that "no war will" is a real test.)
        sim.State.NewRules = true;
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
        sim.AI.Cast.Run(enemy, ai);
        return sim;
    }

    private static void Plan(CampaignSim sim, string side = Red) => EnemyLandings.Plan(sim.State, sim.AI, sim.AI.Memory(side));

    private static EnemyLanding Big(CampaignSim sim, string side = Red) => sim.AI.Memory(side).Landings.FirstOrDefault(EnemyLandings.OpenBig);

    private static List<EnemyLanding> Open(CampaignSim sim, string side = Red) => sim.AI.Memory(side).Distractions.Where(d => d.Outcome == null).ToList();

    private static string Show(EnemyLanding d) =>
        d == null ? "none" : $"{d.Kind} #{d.ListIndex} at {d.TargetId ?? d.CellId ?? d.LaneName} shown {d.ShowAt:dd HH:mm} ({d.Outcome ?? "open"} {d.Why})";

    private static DateTime Approach(EnemyLanding big) => big.SailAt.AddHours(big.SailHours);

    // Where a distraction shows itself: its point (an offensive's lane, a demonstration's box), else its landing's goal.
    private static GeoPoint Where(CampaignSim sim, EnemyLanding d) => d.Point ?? EnemyLandings.Goal(sim.State, d).Value;

    // A big landing of red's held still for the week's own: made in name (GroupId set, so the plan neither times it again nor makes it), its
    // approach `days` on, its own distraction had.
    private static EnemyLanding FarLanding(CampaignSim sim, double days)
    {
        Plan(sim);
        EnemyLanding big = Big(sim);
        big.GroupId = -1;
        big.SailAt = sim.State.Now.AddDays(days);
        big.DistractionKey = EnemyLanding.NoDistraction;
        sim.AI.Memory(Red).Distractions.Clear();
        return big;
    }

    // A distraction of `kind` decided for the week now (at `index` of the side's listed places, any with none), made at its time.
    private static EnemyLanding Weekly(CampaignSim sim, string kind, int index = int.MinValue, string side = Red)
    {
        SideAiState ai = sim.AI.Memory(side);
        EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, ai, null, sim.State.Now, kind, index);
        Assert.True(d != null && d.Kind == kind, $"(a {kind} decided: {Show(d)})");
        return d;
    }

    // `d` made at its time (the clock moved to its CreateAt, the plan run).
    private static void Make(CampaignSim sim, EnemyLanding d, string side = Red)
    {
        sim.State.Now = d.CreateAt;
        Plan(sim, side);
        Assert.True(d.GroupId != 0 || d.ArrivalIds.Count > 0, $"(made: {Show(d)})");
    }

    private static TaskForce Force(CampaignSim sim, EnemyLanding d) => sim.State.TaskForces.FirstOrDefault(t => t.Id == d.GroupId);

    private static InvasionTask TaskOf(CampaignSim sim, TaskForce group, string side = Red) => sim.AI.Memory(side).TaskOf(group.Id) as InvasionTask;

    // A full plan of red's (the cast's placing, the commander's boxes) at the clock.
    private static void FullPlan(CampaignSim sim, string side = Red)
    {
        SideAiState ai = sim.AI.Memory(side);
        ai.NextPlan = sim.State.Now;
        sim.AI.Update();
        ai.NextPlan = DateTime.MaxValue;
    }

    // --- When (D1) ------------------------------------------------------------------------------------------------------------------------

    // (One distraction one to two days before each big landing, in another area) Guam's landing decided: its distraction with
    // it, shown 24 to 48 h before the landing's approach, 500 nm and more from Guam; until made it moves with the landing.
    public static void ADistractionShowsItselfOneToTwoDaysBeforeEachBigLanding()
    {
        CampaignSim sim = World();
        Plan(sim);
        EnemyLanding big = Big(sim);
        EnemyLanding d = sim.AI.Memory(Red).Distractions.SingleOrDefault();
        Assert.True(big != null && d != null && d.ForKey == big.Key && big.DistractionKey == d.Key, $"one with the landing ({Show(d)} for {big?.TargetId})");
        double before = (Approach(big) - d.ShowAt).TotalHours;
        Assert.True(before >= EnemyLandings.DistractionLeastHours - 1e-6 && before <= EnemyLandings.DistractionMostHours + 1e-6, $"{before:0.0} h before the approach");
        double nm = GeoPoint.DistanceNm(Where(sim, d), EnemyLandings.Goal(sim.State, big).Value);
        Assert.True(nm >= EnemyLandings.DistractionAwayNm, $"another area: {nm:0} nm from {big.TargetId}");
        DateTime shown = d.ShowAt;
        big.SailAt = big.SailAt.AddDays(1);
        big.GroupId = -1;
        sim.State.Now = sim.State.Now.AddHours(1);
        Plan(sim);
        Assert.True(d.ShowAt == shown.AddDays(1) && d.Outcome == null, $"moved with its landing ({d.ShowAt:dd HH:mm} for {shown:dd HH:mm})");
    }

    // (Package D: the 1-2 days must hold) Guam's landing and its distraction decided; once the distraction has begun (something of
    // it made) the plan never times the landing again, so the two keep their spacing; not begun, the plan times it to the peak as before.
    public static void ABegunDistractionHoldsItsLandingsTiming()
    {
        foreach (bool begun in new[] { false, true })
        {
            CampaignSim sim = World();
            Plan(sim);
            EnemyLanding big = Big(sim);
            EnemyLanding d = sim.AI.Memory(Red).Distractions.Single();
            DateTime timed = big.SailAt;
            Assert.True(timed > sim.State.Now.AddHours(EnemyLandings.CreateAheadHours + 2), $"(Guam's force not made yet: sails {timed:dd HH:mm})");
            if (begun)
                d.ArrivalIds.Add(-1);
            big.SailAt = timed.AddHours(1);
            big.CreateAt = big.SailAt.AddHours(-EnemyLandings.CreateAheadHours);
            sim.State.Now = sim.State.Now.AddMinutes(30);
            Plan(sim);
            Assert.True(begun ? big.SailAt == timed.AddHours(1) : big.SailAt == timed,
                        $"{(begun ? "begun: held" : "not begun: timed again")} (sails {big.SailAt:dd HH:mm}, the peak's {timed:dd HH:mm})");
        }
    }

    // (One a week in the weeks without a big landing) No big landing for a fortnight: one a week, each a week on from the last.
    public static void OneDistractionAWeekWithoutABigLanding()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        FarLanding(sim, 30);
        var shown = new List<EnemyLanding>();
        for (int i = 0; i < 18 * 48; i++)
        {
            Plan(sim);
            foreach (EnemyLanding d in red.Distractions.Where(d => !shown.Contains(d)))
                shown.Add(d);
            // (Each over once shown: the next comes by the week alone.)
            foreach (EnemyLanding d in Open(sim).Where(d => sim.State.Now >= d.ShowAt))
            {
                d.Outcome = EnemyLanding.Over;
                d.SettledAt = sim.State.Now;
            }
            sim.State.Now = sim.State.Now.AddHours(0.5);
        }
        Assert.True(shown.Count == 2 && shown.All(d => d.ForKey == null), $"two in 18 days: {string.Join("; ", shown.Select(Show))}");
        Assert.True(shown[0].ShowAt >= red.TakeoverAt.AddDays(EnemyLandings.WeeklyDays) && shown[1].ShowAt >= shown[0].ShowAt.AddDays(EnemyLandings.WeeklyDays),
                    $"a week apart ({shown[0].ShowAt:dd HH:mm}, {shown[1].ShowAt:dd HH:mm})");
    }

    // (My call: "at most one distraction open at a time, the one before a landing replacing that week's own") The week's own not begun gives
    // way to the landing's; one begun keeps the landing's waiting, decided once it is over; never two open.
    public static void NeverTwoDistractionsOpen()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        EnemyLanding far = FarLanding(sim, 30);
        EnemyLanding weekly = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, sim.State.Now.AddDays(3), EnemyLanding.Demonstration);
        Assert.True(weekly != null && weekly.CreateAt > sim.State.Now, $"(the week's own, not begun: {Show(weekly)})");
        far.Outcome = EnemyLanding.Taken;
        far.SettledAt = sim.State.Now;
        Plan(sim);
        EnemyLanding big = Big(sim);
        Assert.True(weekly.Outcome == EnemyLanding.Lapsed && Open(sim).Count == 1 && Open(sim)[0].ForKey == big.Key, $"the week's own replaced ({Show(weekly)}; {Show(Open(sim).FirstOrDefault())})");
        // (One begun: it runs, the landing's waits for it.)
        EnemyLanding landings = Open(sim)[0];
        landings.Outcome = null;
        red.Distractions.Remove(landings);
        big.DistractionKey = null;
        EnemyLanding running = Weekly(sim, EnemyLanding.Demonstration);
        running.ArrivalIds.Add(-1);
        for (int i = 0; i < 6; i++)
        {
            Plan(sim);
            Assert.True(Open(sim).Count == 1 && big.DistractionKey == null, $"plan {i}: one open ({string.Join("; ", Open(sim).Select(Show))})");
            sim.State.Now = sim.State.Now.AddHours(0.5);
        }
        running.Outcome = EnemyLanding.Over;
        Plan(sim);
        Assert.True(Open(sim).Count <= 1 && big.DistractionKey != null, $"the landing's once it is over ({big.DistractionKey})");
    }

    // --- The small landing (D2) -----------------------------------------------------------------------------------------------------------

    // (Minor places only) Each of East Asia's listed small landings it can make: a minor place (no depot, yard or naval
    // base), four battalions; Cairns with his ships in port: never there; one at sea whose port his ships enter turns home at no cost.
    public static void ADistractionLandingTakesOnlyMinorPlaces()
    {
        CampaignSim sim = World();
        CampaignDefinition definition = sim.State.Definition;
        List<EnemyDistractionDefinition> listed = EnemyLandingPlaces.Distractions(definition, Red);
        var made = new List<EnemyLanding>();
        for (int i = 0; i < listed.Count; i++)
            if (listed[i].kind == EnemyDistractionDefinition.Landing
                && EnemyLandings.DecideDistraction(sim.State, sim.AI, sim.AI.Memory(Red), null, sim.State.Now, EnemyLanding.SmallLanding, i) is EnemyLanding d)
                made.Add(d);
        Assert.True(made.Count >= 3, $"(made: {string.Join("; ", made.Select(Show))})");
        foreach (EnemyLanding d in made)
        {
            BaseDefinition b = sim.State.Base(d.TargetId);
            Assert.True(d.CellId != null || EnemyLandingPlaces.MinorPlace(definition, b) && !b.depot && !definition.IsYard(b.id) && b.kind != BaseKind.NavalBase,
                        $"{b?.name}: a minor place");
            Assert.True(d.Battalions == EnemyLandings.SmallBattalions, $"{b?.name}: {d.Battalions} battalions");
        }
        int cairns = listed.FindIndex(e => e.target == "cairns");
        TaskForce his = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0);
        GameMasterWorlds.Home(sim, his);
        his.PortId = "cairns";
        his.Position = sim.State.Position(sim.State.Base("cairns"));
        Assert.True(EnemyLandings.DecideDistraction(sim.State, sim.AI, sim.AI.Memory(Red), null, sim.State.Now, EnemyLanding.SmallLanding, cairns) == null,
                    "never Cairns with his ships in port there");
        // (Wake made, at sea: his ships enter its port: home, no cost.)
        sim.AI.Memory(Red).Distractions.Clear();
        int midway = listed.FindIndex(e => e.target == "port_moresby");
        EnemyLanding small = EnemyLandings.DecideDistraction(sim.State, sim.AI, sim.AI.Memory(Red), null, sim.State.Now, EnemyLanding.SmallLanding, midway);
        Assert.True(small != null, "(Port Moresby decided)");
        Make(sim, small);
        TaskForce force = Force(sim, small);
        GameMasterWorlds.AtSea(sim, force.Name, GameMasterWorlds.OpenWater(sim, sim.State.Position(sim.State.Base(small.TargetId)), 300));
        his.PortId = small.TargetId;
        his.Position = sim.State.Position(sim.State.Base(small.TargetId));
        int changes = sim.State.WarWill.Changes.Count;
        sim.State.Now = small.SailAt.AddHours(1);
        Plan(sim);
        InvasionTask task = TaskOf(sim, force);
        AiContext context = sim.AI.Context;
        context.Ai = sim.AI.Memory(Red);
        Assert.True(task.Homeward && !task.Execute(context) && small.Outcome == EnemyLanding.CalledOff && sim.State.WarWill.Changes.Count == changes,
                    $"his ships in its port: home at no cost ({Show(small)})");
    }

    // (Small landings only) Red Tide, blue the game master's: a small landing on Magadan, his homeland's minor port, is
    // made; his homeland is never a big landing's target, list or own pick.
    public static void ASmallLandingMayHitHisHomelandsMinorPlacesInRedTide()
    {
        CampaignSim sim = World("pacific_1985_red_tide", Red);
        CampaignDefinition definition = sim.State.Definition;
        int magadan = EnemyLandingPlaces.Distractions(definition, Blue).FindIndex(e => e.target == "magadan");
        EnemyLanding d = Weekly(sim, EnemyLanding.SmallLanding, magadan, Blue);
        Assert.True(d.TargetId == "magadan" && EnemyLandingPlaces.Homeland(definition, Red, sim.State.Base("magadan")), $"Magadan, his homeland ({Show(d)})");
        Make(sim, d, Blue);
        Assert.True(Force(sim, d) != null && EnemyLandings.TaskOf(sim.State, Force(sim, d)) is InvasionTask { BaseId: "magadan" }, "made for Magadan");
    }

    public static void ABigLandingNeverHitsHisHomeland()
    {
        CampaignSim sim = World("pacific_1985_red_tide", Red);
        CampaignDefinition definition = sim.State.Definition;
        SideAiState blue = sim.AI.Memory(Blue);
        var targets = new List<string>();
        for (int n = 0; n < 16; n++)
        {
            Plan(sim, Blue);
            EnemyLanding big = Big(sim, Blue);
            if (big == null)
                break;
            targets.Add(big.TargetId ?? big.CellId);
            Assert.True(big.TargetId == null || !EnemyLandingPlaces.Homeland(definition, Red, sim.State.Base(big.TargetId)), $"{big.TargetId}: not his homeland");
            big.Outcome = EnemyLanding.Taken;
            big.SettledAt = sim.State.Now;
            if (sim.State.Base(big.TargetId) is BaseDefinition b)
                foreach (BaseDefinition x in sim.Invasions.CapturePlace(b))
                    sim.State.BaseOwner[x.id] = Blue;
        }
        Assert.True(targets.Count >= 2, $"(landings: {string.Join(", ", targets)})");
    }

    // --- The feint (D3) -----------------------------------------------------------------------------------------------------------------

    // A feint at Maizuru from its port: made, whole and keyed, exactly as a big landing there would be: twice his garrison, its escorts by his
    // defence, landing ships, one group, held in port until it sails; nothing in its makeup tells it apart.
    public static void AFeintLooksLikeALanding()
    {
        CampaignSim sim = World();
        EnemyLanding feint = Weekly(sim, EnemyLanding.Feint);
        Make(sim, feint);
        TaskForce force = Force(sim, feint);
        BaseDefinition decoy = sim.State.Base(feint.TargetId);
        InvasionTask task = TaskOf(sim, force);
        Assert.True(!force.AtSea && force.PortId == feint.PortId && task != null && task.BaseId == decoy.id && task.NotBefore == feint.SailAt && task.EnemyLandingKey == feint.Key,
                    $"made in port, keyed for {decoy.name}");
        Assert.True(sim.Invasions.Battalions(force) == EnemyLandings.BigBattalions(sim.State, decoy), $"twice his garrison: {sim.Invasions.Battalions(force)}");
        int escorts = force.Ships.Count(s => sim.Invasions.LiftOf(s) == 0);
        double known = sim.AI.Commander.KnownDefence(sim.AI.View(Red), decoy);
        Assert.True(escorts == EnemyLandings.EscortsFor(known, retry: false) && escorts >= Commander.EscortLeast && escorts <= Commander.EscortMost, $"{escorts} escorts by his defence");
        Assert.True((feint.SailAt - feint.CreateAt).TotalHours == EnemyLandings.CreateAheadHours, "made 4 h before it sails");
    }

    // A feint at sea 110 nm off Maizuru: his DESRON 15, in port when it sailed, comes out within 300 nm: it turns home, no war will, his
    // groups the cause.
    public static void AFeintTurnsBackWhenHisFleetComesOutAtNoWarWillCost()
    {
        var (sim, feint, force) = FeintAtSea(110);
        int changes = sim.State.WarWill.Changes.Count;
        Plan(sim);
        Assert.True(feint.Outcome == null, $"(nothing of his out yet: {Show(feint)})");
        GameMasterWorlds.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, force.Position, 200));
        sim.State.Now = sim.State.Now.AddHours(0.5);
        Plan(sim);
        Assert.True(feint.Outcome == EnemyLanding.TurnedBack && feint.HisCause && TaskOf(sim, force).Homeward, $"turned home ({Show(feint)})");
        Run(sim, force);
        Assert.True(sim.State.WarWill.Changes.Count == changes, "no war will");
    }

    // (D3: "at 75 nm with neither it turns anyway") Nothing of his out, no contact on it: on at 100 nm, home at 70 nm, not his doing; its task's
    // step home never charges it "called off".
    public static void AFeintTurningBackIsNeverChargedCalledOff()
    {
        var (sim, feint, force) = FeintAtSea(100);
        int changes = sim.State.WarWill.Changes.Count;
        Plan(sim);
        Assert.True(feint.Outcome == null, $"(on at 100 nm: {Show(feint)})");
        GameMasterWorlds.AtSea(sim, force.Name, Toward(sim, force, sim.State.Position(sim.State.Base(feint.TargetId)), 70));
        sim.State.Now = sim.State.Now.AddHours(0.5);
        Plan(sim);
        Assert.True(feint.Outcome == EnemyLanding.TurnedBack && !feint.HisCause, $"turned at 70 nm, not his doing ({Show(feint)})");
        Run(sim, force);
        Assert.True(feint.Outcome == EnemyLanding.TurnedBack && sim.State.WarWill.Changes.Count == changes, $"never charged ({Show(feint)}, {sim.State.WarWill.Changes.Count - changes} war will changes)");
    }

    // (Package E: "he held it 6 h" with the fog of war off, where no contact is ever made) A feint 110 nm off Maizuru, nothing
    // of his out: with the fog on and no contact it sails on for 6 h; with the fog off he has seen it all the way and it turns at 6 h.
    public static void WithTheFogOffHeHasSeenTheFeintAllTheWay()
    {
        foreach (bool fog in new[] { true, false })
        {
            var (sim, feint, force) = FeintAtSea(110);
            sim.State.Definition.fogOfWar = fog;
            sim.State.IntelOf(Blue).Contacts.Clear();
            Plan(sim);
            sim.State.Now = sim.State.Now.AddHours(EnemyLandings.FeintSeenHours + 0.5);
            Plan(sim);
            Assert.True(fog ? feint.Outcome == null : feint.Outcome == EnemyLanding.TurnedBack && feint.Why == "he held it",
                        $"fog {(fog ? "on" : "off")}: {Show(feint)}");
        }
    }

    // (D3) A feint 15 nm off Maizuru (a plan came late): no approach, no battle ashore, no hold, no give-up count: it waits there.
    public static void AFeintNeverRaisesTheBattleAshore()
    {
        var (sim, feint, force) = FeintAtSea(15);
        sim.State.AssaultsMet.Clear();
        sim.Invasions.Approaches();
        Assert.True(sim.State.PendingEngagement == null, $"no contact ({sim.State.PendingEngagement?.Id})");
        InvasionTask task = TaskOf(sim, force);
        AiContext context = sim.AI.Context;
        context.Ai = sim.AI.Memory(Red);
        Assert.True(task.Execute(context) && task.BeachSince == null && task.HoldSince == null && force.Route.Count == 0 && feint.Outcome == null, "it waits, nothing counted");
    }

    // (D3: "met at sea and beaten, or sunk: -15 like any landing") Turned back in a battle: beaten, -15 to red's war will.
    public static void ABeatenFeintCostsFifteen()
    {
        var (sim, feint, force) = FeintAtSea(110);
        int changes = sim.State.WarWill.Changes.Count;
        TaskOf(sim, force).TurnedBackInBattle = "the test";
        Run(sim, force);
        WarWillChange change = sim.State.WarWill.Changes.Skip(changes).SingleOrDefault();
        Assert.True(feint.Outcome == EnemyLanding.Beaten && change != null && change.SideId == Red && change.Kind == WarWillCause.Landing && Math.Abs(change.Amount + 15) < 1e-6,
                    $"beaten, -15 ({Show(feint)}, {change?.Amount} {change?.Kind})");
    }

    // (D3: the turn costs nothing; met and beaten or sunk costs it like any landing) A feint turned home at 70 nm
    // at no cost, then sunk to its last ship on its way home: -15 to red, once; another turned feint beaten in a battle on its way home: -15
    // once; a third home in port first and beaten later at sea: nothing.
    public static void ATurnedFeintCaughtOnItsWayHomeCostsFifteen()
    {
        static List<WarWillChange> Landings(CampaignSim sim, int from) =>
            sim.State.WarWill.Changes.Skip(from).Where(c => c.SideId == Red && c.Kind == WarWillCause.Landing).ToList();
        // (Sunk whole.)
        var (sim, feint, force) = FeintAtSea(70);
        int changes = sim.State.WarWill.Changes.Count;
        Plan(sim);
        Run(sim, force);
        Assert.True(feint.Outcome == EnemyLanding.TurnedBack && sim.AI.Memory(Red).TaskOf(force.Id) is ReturnTask && Landings(sim, changes).Count == 0,
                    $"(turned home at no cost: {Show(feint)})");
        sim.State.TaskForces.Remove(force);
        FullPlan(sim);
        sim.State.Now = sim.State.Now.AddHours(0.5);
        FullPlan(sim);
        List<WarWillChange> sunk = Landings(sim, changes);
        Assert.True(sunk.Count == 1 && Math.Abs(sunk[0].Amount + 15) < 1e-6 && feint.CaughtOrHome, $"sunk on its way home: -15 once ({string.Join(", ", sunk.Select(c => c.Amount))})");
        // (Beaten in a battle on its way home.)
        var (sim2, feint2, force2) = FeintAtSea(70);
        changes = sim2.State.WarWill.Changes.Count;
        Plan(sim2);
        Run(sim2, force2);
        TaskForce his = sim2.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0);
        Rhythm.AfterBattleOrders(sim2.State, Red, enemyLost: true, draw: false, new List<TaskForce> { his }, new List<TaskForce> { force2 });
        Rhythm.AfterBattleOrders(sim2.State, Red, enemyLost: true, draw: false, new List<TaskForce> { his }, new List<TaskForce> { force2 });
        List<WarWillChange> beaten = Landings(sim2, changes);
        Assert.True(beaten.Count == 1 && Math.Abs(beaten[0].Amount + 15) < 1e-6, $"beaten on its way home: -15 once ({string.Join(", ", beaten.Select(c => c.Amount))})");
        // (Home first: its watch over.)
        var (sim3, feint3, force3) = FeintAtSea(70);
        changes = sim3.State.WarWill.Changes.Count;
        Plan(sim3);
        Run(sim3, force3);
        GameMasterWorlds.Home(sim3, force3);
        sim3.State.Now = sim3.State.Now.AddHours(0.5);
        Plan(sim3);
        GameMasterWorlds.AtSea(sim3, force3.Name, GameMasterWorlds.OpenWater(sim3, force3.Position, 100));
        TaskForce his3 = sim3.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0);
        Rhythm.AfterBattleOrders(sim3.State, Red, enemyLost: true, draw: false, new List<TaskForce> { his3 }, new List<TaskForce> { force3 });
        Assert.True(feint3.CaughtOrHome && Landings(sim3, changes).Count == 0, $"home first, beaten later: nothing ({Landings(sim3, changes).Count})");
    }

    // (Rule 19: "a group he holds contact on never disappears") A feint turned home with his contact on it: the cast never takes it off.
    public static void ATurnedBackFeintHeHoldsNeverVanishes()
    {
        var (sim, feint, force) = FeintAtSea(70);
        Plan(sim);
        Run(sim, force);
        Assert.True(feint.Outcome == EnemyLanding.TurnedBack && sim.AI.Memory(Red).TaskOf(force.Id) is ReturnTask, $"(home: {Show(feint)})");
        sim.State.IntelOf(Blue).Contacts[force.Id] = new Contact { MoverId = force.Id, Kind = ContactKind.Surface, Position = force.Position, LastSeen = sim.State.Now, Count = force.Ships.Count };
        Assert.True(sim.AI.Cast.RemoveQuietly(force) == "he holds a contact on it" && sim.State.TaskForces.Contains(force), "never taken off while he holds it");
    }

    // (D3: a feint turned on its own: his Admiralty order lapses) His counter-landing operation against a feint, accepted: the
    // feint turns home by itself: the operation ends, nothing paid, nothing lost.
    public static void TheAdmiraltyOrderLapsesWhenAFeintTurnsOnItsOwn()
    {
        var (sim, eastSea) = AdmiraltyTests.Threatened();
        SideAiState red = sim.AI.Memory(Red);
        var troops = Enumerable.Range(0, 3).Select(i => new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Name = $"BDK-{i}", Fuel = 1 }).ToList();
        eastSea.Ships.AddRange(troops);
        var feint = new EnemyLanding { Key = "red:distraction:1", Kind = EnemyLanding.Feint, TargetId = "sasebo", GroupId = eastSea.Id, Battalions = 6 };
        red.Distractions.Add(feint);
        var task = new InvasionTask { Id = sim.State.NextId(), MoverId = eastSea.Id, BaseId = "sasebo", Since = sim.State.Now, EnemyLandingKey = feint.Key, Feint = true };
        red.Tasks.Add(task);
        // ((Rework P7, package A, rewritten) The Admiralty offers on a game master's landing (a feint alike) only with its
        // report: 200 nm out it is within 12 hours, so "landing imminent" comes at the report hour and the offer at the watch after it.)
        sim.Advance(sim.State.Now.AddMinutes(1));
        sim.Advance(sim.State.Now.AddMinutes(Admiralty.WatchMinutes));
        Assert.True(sim.State.IntelReports.Of(Blue).Reports.Any(r => r.LandingKey == feint.Key && r.LandingStage == 3), "(its imminent report)");
        AdmiraltyOperation operation = sim.State.Operations.SingleOrDefault(o => o.Template == OperationTemplate.CounterLanding);
        Assert.True(operation != null, "(a counter-landing offered for it)");
        Assert.True(sim.Admiralty.Accept(operation) == null && operation.Status == OrderStatus.Active, "(accepted)");
        AdmiraltyOrder stop = sim.Admiralty.PhasesOf(operation).First();
        int points = sim.State.PointsOf(Blue), renown = sim.State.RenownOf(Blue);
        feint.Outcome = EnemyLanding.TurnedBack;
        feint.HisCause = false;
        task.WarWillCounted = true;
        task.Homeward = true;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(stop.Status == OrderStatus.Lapsed && operation.Status != OrderStatus.Active && operation.Status != OrderStatus.Completed && operation.Status != OrderStatus.Failed,
                    $"lapsed ({stop.Status}, {operation.Status})");
        Assert.True(sim.State.PointsOf(Blue) == points && sim.State.RenownOf(Blue) == renown, "nothing paid, nothing lost");
    }

    // A feint of red's made for Maizuru and put to sea `nm` off it (on its way in, the clock past its sailing), blue's fleet in port then.
    private static (CampaignSim Sim, EnemyLanding Feint, TaskForce Force) FeintAtSea(double nm)
    {
        CampaignSim sim = World();
        EnemyLanding feint = Weekly(sim, EnemyLanding.Feint);
        Make(sim, feint);
        TaskForce force = Force(sim, feint);
        sim.State.Now = feint.SailAt.AddHours(0.5);
        GeoPoint decoy = sim.State.Position(sim.State.Base(feint.TargetId));
        GameMasterWorlds.AtSea(sim, force.Name, nm >= 100 ? GameMasterWorlds.OpenWater(sim, decoy, nm) : Toward(sim, force, decoy, nm));
        return (sim, feint, force);
    }

    // A point of open water `nm` from `to` on the line from `from`'s place (or nearest by bearing).
    private static GeoPoint Toward(CampaignSim sim, TaskForce from, GeoPoint to, double nm)
    {
        double bearing = GeoPoint.BearingDeg(to, from.Position);
        for (int k = 0; k < 24; k++)
            foreach (int s in new[] { 1, -1 })
            {
                GeoPoint p = GeoPoint.Offset(to, bearing + s * k * 15, nm);
                if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM))
                    return p;
            }
        return GameMasterWorlds.OpenWater(sim, to, nm);
    }

    // The feint's task run (its steps) until it hands over to its way home.
    private static void Run(CampaignSim sim, TaskForce force)
    {
        AiContext context = sim.AI.Context;
        context.Ai = sim.AI.Memory(Red);
        for (int i = 0; i < 3 && TaskOf(sim, force) is InvasionTask task; i++)
            if (!task.Execute(context))
                sim.AI.Memory(Red).Tasks.Remove(task);
    }

    // --- The lane or depot offensive (D4) ---------------------------------------------------------------------------------------------------

    // (A lane or depot offensive of two or three days) Decided with no peak near: its days 2 or 3; its raiders and boats are the
    // cast's, placed and given boxes on his trunk to its end, a distraction's; at its end the boxes end.
    public static void ALaneOffensiveLastsTwoToThreeDays()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.Rhythm.Peak = new Peak { Due = sim.State.Now.AddHours(1), Region = "", Factor = 2, PlannedAt = sim.State.Now, Why = "the test" };
        var days = new HashSet<double>();
        for (int i = 0; i < 6; i++)
        {
            EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, sim.State.Now.AddHours(30 + 7 * i), EnemyLanding.Offensive);
            Assert.True(d != null, "(an offensive)");
            days.Add(Math.Round((d.EndAt - d.ShowAt).TotalDays, 3));
            Assert.True(d.LaneKey != null && d.LanePoints.Count > 0, $"on his trunk {d.LaneName}");
        }
        Assert.True(days.All(x => x == 2 || x == 3), $"2 or 3 days: {string.Join(", ", days)}");
        red.Rhythm.Peak = null;
        red.Distractions.RemoveAll(x => x != red.Distractions[0]);
        EnemyLanding offensive = red.Distractions[0];
        red.Rhythm.Peak = new Peak { Due = offensive.EndAt.AddDays(2), Region = "", Factor = 2, PlannedAt = sim.State.Now, Why = "the test" };
        Make(sim, offensive);
        FullPlan(sim);
        sim.State.Now = sim.State.Now.AddHours(0.5);
        FullPlan(sim);
        List<LaneTask> boxes = red.Tasks.OfType<LaneTask>().Where(t => t.Distraction).ToList();
        Assert.True(boxes.Count >= 1 && boxes.All(b => b.Until == offensive.EndAt && (b.Lane == offensive.LaneKey || b.Lane == Commander.LaneRaid + ":" + offensive.LaneKey)),
                    $"its groups on his trunk to its end ({boxes.Count}: {string.Join("; ", boxes.Select(b => b.Describe(sim.State)))})");
        sim.State.Now = offensive.EndAt;
        Plan(sim);
        Assert.True(offensive.Outcome == EnemyLanding.Over && boxes.All(b => b.Until <= sim.State.Now), $"over at its end ({Show(offensive)})");
        // ((Package E: on top of the usual strength after its end too) Its groups at sea sent home, not left free there.)
        List<int> atSea = boxes.Select(b => b.MoverId).Where(id => sim.State.TaskForces.FirstOrDefault(t => t.Id == id)?.AtSea == true).ToList();
        Assert.True(atSea.Count > 0 && atSea.All(id => red.TaskOf(id) is ReturnTask), $"its groups at sea sent home ({string.Join("; ", atSea.Select(id => red.TaskOf(id)?.Describe(sim.State) ?? "no task"))})");
    }

    // (D4: "one strike on a depot of his more than 1,000 nm from the landing's target") Sasebo made a depot of his (red's fields reach it): an
    // offensive before Guam's landing strikes it; one before Ominato's (within 1,000 nm of Sasebo) does not; while it runs StrikeBases takes it
    // first in the day's base strike, and only until struck.
    public static void TheDepotStruckIsFarFromTheLanding()
    {
        CampaignSim sim = World(change: d => d.Base("sasebo").depot = true);
        SideAiState red = sim.AI.Memory(Red);
        Assert.True(sim.State.IsDepot(sim.State.Base("sasebo")) && sim.AI.Rhythm.FieldReaches(Red, sim.State.Position(sim.State.Base("sasebo"))), "(Sasebo a depot in reach)");
        EnemyLanding guam = Landing(sim, "guam"), kure = Landing(sim, "kure");
        EnemyLanding far = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, guam, default, EnemyLanding.Offensive);
        Assert.True(far?.DepotId == "sasebo", $"before Guam's: Sasebo ({far?.DepotId})");
        red.Distractions.Clear();
        EnemyLanding near = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, kure, default, EnemyLanding.Offensive);
        Assert.True(near != null && near.DepotId != null && near.DepotId != "sasebo", $"before Kure's (150 nm from Sasebo): not Sasebo, the farthest base instead ({near?.DepotId})");
        red.Distractions.Clear();
        far = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, guam, default, EnemyLanding.Offensive);
        sim.State.Now = far.ShowAt;
        Assert.True(EnemyLandings.OffensiveDepot(sim.State, red)?.id == "sasebo", "under way: Sasebo to strike");
        red.LastBaseStrike = sim.State.Now;
        FullPlan(sim);
        Assert.True(red.StruckBases.ContainsKey("sasebo") || red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase && t.BaseId == "sasebo"),
                    $"the day's base strike flown at Sasebo ({string.Join("; ", red.Tasks.OfType<AirMissionTask>().Select(t => t.Describe(sim.State)))})");
        red.StruckBases["sasebo"] = sim.State.Now;
        Assert.True(EnemyLandings.OffensiveDepot(sim.State, red) == null, "struck once: no more");
    }

    // (My call: "no depot in reach: his farthest supplied naval base is bombed instead") East Asia as shipped (his depots beyond red's fields):
    // the naval base of his in reach farthest from Guam.
    public static void NoDepotInReachStrikesTheFarthestBase()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        CampaignState state = sim.State;
        Assert.True(state.Definition.bases.Where(b => state.IsDepot(b) && state.OwnerOf(b.id) == Blue).All(b => !sim.AI.Rhythm.FieldReaches(Red, state.Position(b))),
                    "(his depots beyond red's fields)");
        EnemyLanding guam = Landing(sim, "guam");
        EnemyLanding d = EnemyLandings.DecideDistraction(state, sim.AI, red, guam, default, EnemyLanding.Offensive);
        GeoPoint at = state.Position(state.Base("guam"));
        BaseDefinition farthest = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Blue
                                                                    && sim.Lanes.Network.Lanes.Any(l => l.ToId == b.id || l.FromId == b.id)
                                                                    && sim.AI.Rhythm.FieldReaches(Red, state.Position(b)))
            .OrderByDescending(b => GeoPoint.DistanceNm(state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        Assert.True(d?.DepotId != null && d.DepotId == farthest?.id && !state.IsDepot(state.Base(d.DepotId)), $"the farthest in reach: {d?.DepotId} ({farthest?.id})");
    }

    // (No lane offensive runs on a peak's days) A peak 30 h after it would show: shortened to end at the peak; a peak under way
    // when it would show: none; a peak come under way while it runs: it ends.
    public static void NoLaneOffensiveOnAPeaksDays()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        DateTime show = sim.State.Now.AddHours(48);
        red.Rhythm.Peak = new Peak { Due = show.AddHours(30), Region = "", Factor = 2, PlannedAt = sim.State.Now, Why = "the test" };
        EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, show, EnemyLanding.Offensive);
        Assert.True(d != null && d.ShowAt == show && d.EndAt == red.Rhythm.Peak.Due, $"shortened to the peak ({d?.ShowAt:dd HH:mm} to {d?.EndAt:dd HH:mm})");
        red.Distractions.Clear();
        red.Rhythm.Peak = new Peak { Due = show.AddHours(-2), Region = "", Factor = 2, PlannedAt = sim.State.Now, Why = "the test" };
        Assert.True(EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, show, EnemyLanding.Offensive) == null, "none on a peak's day");
        red.Rhythm.Peak = null;
        d = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, show, EnemyLanding.Offensive);
        Make(sim, d);
        sim.State.Now = d.ShowAt.AddHours(2);
        red.Rhythm.Peak = new Peak { Due = sim.State.Now.AddHours(-1), Region = "", Factor = 2, PlannedAt = sim.State.Now, Why = "the test" };
        Plan(sim);
        Assert.True(d.Outcome == EnemyLanding.Over, $"a peak under way ends it ({Show(d)})");
    }

    // A big landing of red's on `target` for a distraction to come before: decided, its approach three days on, held there (made in name).
    private static EnemyLanding Landing(CampaignSim sim, string target)
    {
        SideAiState red = sim.AI.Memory(Red);
        var big = new EnemyLanding { Key = $"red:test:{target}", Kind = EnemyLanding.Big, TargetId = target, SailAt = sim.State.Now.AddDays(3), SailHours = 10, GroupId = -1 };
        red.Landings.Add(big);
        return big;
    }

    // --- The demonstration (D5) -----------------------------------------------------------------------------------------------------------

    // A demonstration of red's decided, its capital group placed by the cast and given its box (the full plans), at sea on it.
    private static (CampaignSim Sim, EnemyLanding Demonstration, TaskForce Group) Demonstration()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        EnemyLanding d = Weekly(sim, EnemyLanding.Demonstration);
        sim.State.Now = d.CreateAt;
        for (int i = 0; i < 6 && d.GroupId == 0; i++)
        {
            FullPlan(sim);
            sim.State.Now = sim.State.Now.AddHours(0.5);
        }
        TaskForce group = sim.State.TaskForces.FirstOrDefault(t => t.Id == d.GroupId);
        Assert.True(group != null && red.TaskOf(group.Id) is LaneTask { Kind: LaneTask.Demonstration, Distraction: true }, $"(placed, on its box: {Show(d)})");
        GameMasterWorlds.AtSea(sim, group.Name, d.Point.Value);
        return (sim, d, group);
    }

    // (D5: "it withdraws when a warship group of his comes within 100 nm or strikes it"; "fires only in its own defence") On its box: in a
    // battle it breaks away as a scout does; his DESRON 15 90 nm off: home, away from him, turned back.
    public static void ADemonstrationWithdrawsWhenChallenged()
    {
        var (sim, d, group) = Demonstration();
        SideAiState red = sim.AI.Memory(Red);
        Assert.True(BattleOrders.Why(group, red.TaskOf(group.Id)) == BreakAway.Scout, "in a battle it breaks away, firing back only");
        Plan(sim);
        Assert.True(d.Outcome == null, $"(unchallenged: {Show(d)})");
        TaskForce desron = GameMasterWorlds.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, group.Position, 90));
        Plan(sim);
        Assert.True(d.Outcome == EnemyLanding.TurnedBack && red.TaskOf(group.Id) is ReturnTask home && home.Away != null, $"withdrawn ({Show(d)})");
        Assert.True(GeoPoint.DistanceNm(desron.Position, group.Position) <= EnemyLandings.DemonstrationChallengeNm, "(he came within 100 nm)");
    }

    // (D5, rule 19) Its hours shown with his contact on it (he shadows it): over; it sails home and is never taken off while he holds it.
    public static void ADemonstrationHeShadowsSailsHome()
    {
        var (sim, d, group) = Demonstration();
        SideAiState red = sim.AI.Memory(Red);
        sim.State.IntelOf(Blue).Contacts[group.Id] = new Contact { MoverId = group.Id, Kind = ContactKind.Surface, Position = group.Position, LastSeen = sim.State.Now, Count = group.Ships.Count };
        ((LaneTask)red.TaskOf(group.Id)).Until = sim.State.Now;
        FullPlan(sim);
        sim.State.Now = sim.State.Now.AddHours(0.5);
        FullPlan(sim);
        Assert.True(d.Outcome == EnemyLanding.Over && !(red.TaskOf(group.Id) is LaneTask), $"its hours over ({Show(d)}, {red.TaskOf(group.Id)?.Describe(sim.State)})");
        Assert.True(sim.State.TaskForces.Contains(group) && sim.AI.Cast.RemoveQuietly(group) == "he holds a contact on it", "it stays while he holds it");
    }

    // (D1: "distractions come on top of the usual strength") A demonstration's and an offensive's boxes: never counted in a region's committed
    // nor gated; the cast's arrivals for them never in a region's share.
    public static void DistractionsComeOnTopOfTheUsualStrength()
    {
        var (sim, d, group) = Demonstration();
        SideAiState red = sim.AI.Memory(Red);
        LaneTask box = (LaneTask)red.TaskOf(group.Id);
        Assert.True(sim.AI.Rhythm.Attacking(box) == null, "its box not an attacking task");
        var raid = new LaneTask { MoverId = group.Id, Kind = Commander.LaneRaid, Lane = "laneraid:x", Center = group.Position, Distraction = true };
        Assert.True(sim.AI.Rhythm.Attacking(raid) == null, "an offensive's raider not one either");
        raid.Distraction = false;
        Assert.True(sim.AI.Rhythm.Attacking(raid) != null, "(an ordinary raider is)");
        GameMasterWorlds.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, group.Position, 250));
        sim.AI.Rhythm.Measure(Red, red);
        string region = Rhythm.RegionKey(sim.State, group.Position);
        double committed = red.Rhythm.Pace.TryGetValue(region, out RegionPace pace) ? pace.Committed : 0;
        Assert.True(!red.Rhythm.CommittedIn.ContainsKey(group.Id) && red.Arrivals.Where(a => a.Purpose == ArrivalPurpose.Distraction).All(a => a.GroupId == group.Id || a.GroupId == 0),
                    $"not counted in {region} (committed {committed:0.0})");
    }

    // --- Career -------------------------------------------------------------------------------------------------------------------------

    // (Career: distractions aim at his own command first) His post the command over Darwin: each week's own distraction falls
    // in his command (its place's nearest base of his inside it); in Theatre Commander the same draws go elsewhere too.
    public static void InCareerTheDistractionsAimAtHisCommandFirst()
    {
        foreach (CampaignMode mode in new[] { CampaignMode.Career, CampaignMode.TheatreCommander })
        {
            IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
            CampaignDefinition definition = GameMasterWorlds.Def("east_asia_1985");
            var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Mode = mode }), GameMasterWorlds.Nav("east_asia_1985"), catalog);
            sim.Weather.Sample = (p, utc) => default;
            sim.State.Intel.Clear();
            SideAiState red = sim.AI.Memory(Red);
            red.TakenOver = true;
            red.TakeoverAt = sim.State.Now;
            red.NextPlan = DateTime.MaxValue;
            RhythmTests.AllHome(sim);
            CommandTree tree = sim.State.Command;
            if (mode == CampaignMode.Career)
            {
                CommandNode post = tree.SectorOf(tree.NodeOfBase("darwin"));
                Assert.True(post != null && Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post: the command over Darwin)");
            }
            bool Inside(GeoPoint at)
            {
                if (mode != CampaignMode.Career)
                    return false;
                BaseDefinition b = sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) == Blue).OrderBy(x => GeoPoint.DistanceNm(sim.State.Position(x), at)).First();
                return tree.NodeOfBase(b.id) is CommandNode node && tree.Inside(node);
            }
            var places = new List<string>();
            int inside = 0;
            for (int i = 0; i < 8; i++)
            {
                EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, sim.State.Now.AddDays(1 + i));
                Assert.True(d != null, "(one decided)");
                places.Add($"{d.Kind} {d.TargetId ?? d.LaneName}");
                if (Inside(Where(sim, d)))
                    inside++;
                red.Distractions.Clear();
            }
            if (mode == CampaignMode.Career)
                Assert.True(inside == places.Count, $"Career: all in his command ({inside}/{places.Count}: {string.Join("; ", places)})");
            else
                Assert.True(places.Distinct().Count() > 1, $"Theatre Commander: anywhere ({string.Join("; ", places)})");
        }
    }

    // (Package D: "first" falls back) Career, his post the command over Cairns, every red port that could start a landing on
    // his command's small places handed to blue: none of his command's small landings can be had, and a small landing
    // is decided elsewhere all the same.
    public static void InCareerADistractionFallsBackWhenNoneOfHisCommandCanBeHad()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        CampaignDefinition definition = GameMasterWorlds.Def("east_asia_1985");
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, Mode = CampaignMode.Career }), GameMasterWorlds.Nav("east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Intel.Clear();
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = sim.State.Now;
        red.NextPlan = DateTime.MaxValue;
        RhythmTests.AllHome(sim);
        CommandTree tree = sim.State.Command;
        CommandNode post = tree.SectorOf(tree.NodeOfBase("cairns"));
        Assert.True(post != null && Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post: the command over Cairns)");
        List<EnemyDistractionDefinition> listed = EnemyLandingPlaces.Distractions(sim.State.Definition, Red);
        var mine = new List<int>();
        for (int i = 0; i < listed.Count; i++)
            if (listed[i].kind == EnemyDistractionDefinition.Landing && listed[i].target is string id && tree.NodeOfBase(id) is CommandNode node && tree.Inside(node))
                mine.Add(i);
        Assert.True(mine.Count > 0, "(small places in his command: " + string.Join(", ", listed.Where(e => e.target != null).Select(e => $"{e.target} node {tree.NodeOfBase(e.target) != null} in {tree.NodeOfBase(e.target) is CommandNode n && tree.Inside(n)}")) + ")");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Red && b.id != "petropavlovsk"
                                                                      && mine.Any(i => GeoPoint.DistanceNm(sim.State.Position(b), sim.State.Position(sim.State.Base(listed[i].target))) <= 3600)))
            sim.State.BaseOwner[b.id] = Blue;
        foreach (int i in mine)
            Assert.True(EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, sim.State.Now.AddDays(1), EnemyLanding.SmallLanding, i) == null,
                        $"({listed[i].name} can't be had)");
        EnemyLanding d = EnemyLandings.DecideDistraction(sim.State, sim.AI, red, null, sim.State.Now.AddDays(1), EnemyLanding.SmallLanding);
        Assert.True(d != null && !mine.Contains(d.ListIndex), $"decided elsewhere ({Show(d)})");
    }

    // --- One surprise per task force a day (D6) ---------------------------------------------------------------------------------------------

    // His DESRON 15 ambushed today: no second move ahead of him, no timed attack at a peak, the surprise submarine refused; a
    // timed attack formed on another of his: the same; the next day all free again.
    public static void OneSurpriseATaskForceADay()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        SideAiState red = sim.AI.Memory(Red);
        Rhythm rhythm = sim.AI.Rhythm;
        TaskForce desron = RhythmTests.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, sim.State.Position(sim.State.Base("yokosuka")), 200));
        sim.Orders.SetCourse(desron, GameMasterWorlds.OpenWater(sim, desron.Position, 200), append: false, enterPort: false);
        Assert.True(rhythm.SlotFree(red, desron) && !Rhythm.Surprised(sim.State, red, desron), "(free at first)");
        rhythm.SetAmbush(Red, red, desron, new Rhythm.AheadPoint(desron.Position, 50, 2, false), 0, 0, false, false);
        red.Rhythm.Ambushes.Clear();
        Assert.True(Rhythm.Surprised(sim.State, red, desron) && !rhythm.SlotFree(red, desron), "ambushed: no other move ahead of him today");
        Assert.True(sim.HiddenSubs.Gates(desron, red) == "his day's surprise met", $"no surprise submarine today ({sim.HiddenSubs.Gates(desron, red)})");
        string skipped = null;
        rhythm.PeakAttackSkipped = (side, why) => skipped = why;
        // (Another of his, a timed attack formed on it: marked, the same.)
        TaskForce other = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t != desron && t.Ships.Count > 0 && !t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)));
        RhythmTests.AtSea(sim, other.Name, GameMasterWorlds.OpenWater(sim, desron.Position, 150));
        sim.Orders.SetCourse(other, GameMasterWorlds.OpenWater(sim, other.Position, 200), append: false, enterPort: false);
        Assert.True(sim.HiddenSubs.Gates(other, red) == null, $"(another of his at sea, free: {sim.HiddenSubs.Gates(other, red)})");
        rhythm.Form(Red, red, other, null, raid: false);
        Assert.True(Rhythm.Surprised(sim.State, red, other) && sim.HiddenSubs.Gates(other, red) == "his day's surprise met", "attacked: his day's surprise");
        red.Rhythm.Attacks.Clear();
        Assert.True(!rhythm.SlotFree(red, other), "no ambush on him either");
        // (A peak under way where both are: its timed attack skips its first target, his day's surprise met.)
        rhythm.Measure(Red, red);
        red.Rhythm.Peak = new Peak { Due = sim.State.Now, Region = Rhythm.RegionKey(sim.State, desron.Position), Factor = 2, PlannedAt = sim.State.Now, Why = "the test" };
        red.Rhythm.Through = default;
        rhythm.Run(Red, red);
        Assert.True(skipped == "his day's surprise met", $"the peak's attack skips him ({skipped ?? "not skipped"})");
        skipped = null;
        sim.State.Now = sim.State.Now.Date.AddDays(1).AddHours(1);
        rhythm.Measure(Red, red);
        Assert.True(!Rhythm.Surprised(sim.State, red, desron) && rhythm.SlotFree(red, desron) && red.Rhythm.Surprised.Count == 0, "the next day free again, the marks gone");
        Assert.True(skipped == null, "(no peak ran)");
    }

    // --- Saves ---------------------------------------------------------------------------------------------------------------------------

    // (Decided once) A distraction decided, saved and loaded: the same record; the next plan decides nothing new and times it alike.
    public static void ADistractionReplaysAcrossASave()
    {
        CampaignSim sim = World();
        Plan(sim);
        EnemyLanding d = sim.AI.Memory(Red).Distractions.Single();
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p6d" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        var again = new CampaignSim(loaded, GameMasterWorlds.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        EnemyLanding back = again.AI.Memory(Red).Distractions.Single();
        Assert.True(back.Key == d.Key && back.Kind == d.Kind && back.ShowAt == d.ShowAt && back.CreateAt == d.CreateAt && back.ForKey == d.ForKey && back.Warned == d.Warned
                    && back.PortsTried.SequenceEqual(d.PortsTried) && back.LanePoints.Count == d.LanePoints.Count && back.EndAt == d.EndAt && back.DepotId == d.DepotId,
                    $"the same record ({Show(back)} / {Show(d)})");
        sim.State.Now = again.State.Now = sim.State.Now.AddHours(3);
        Plan(sim);
        Plan(again);
        Assert.True(again.AI.Memory(Red).Distractions.Count == 1 && back.ShowAt == d.ShowAt && back.CreateAt == d.CreateAt, "decided once, timed alike");
    }

    // (D6) Today's surprises saved and loaded; an older save's state reads none.
    public static void TheDaysSurprisesCrossASave()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        TaskForce his = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0);
        Rhythm.Surprise(sim.State, red, his);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p6d" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        // ((P6, E, rewritten to the new keying) The marks by his ships: each of them kept.)
        Assert.True(loaded != null && his.Ships.All(h => loaded.AiSides[Red].Rhythm.Surprised.TryGetValue(h.Id, out DateTime day) && day == sim.State.Now.Date), $"kept ({refused})");
        Assert.True(new RhythmState().Surprised.Count == 0 && new SideAiState().Distractions.Count == 0 && new LandingListState().WeeklyTriedAt == default, "an older save's: none");
    }
}
