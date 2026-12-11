using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P6, package C, rules 7 and 14) The game master's beach landings: the
// beach ranking with no landing group afloat (Invasions.BeachRanking), a beach of the list and a port's beach when held at most half as strongly
// (EnemyLandings.Plan), decided once on the plan; one mechanism (InvasionTask.KeyedBeach: a LandBeach mission, the task yielding while it unloads);
// the battle for his beach with the player as defender; the beachhead after 8 h, a big landing's marching on his port, a distraction's only
// holding and never aimed again; his port threatened before a beachhead takes it; the beachhead supplied as his are; the accidental coast
// landing (FrontOutcomes.UpdateLandings) never landing a game master's group; the saves. East Asia 1985 under the new rules (its land war), blue
// played, red taken over.
internal static class EnemyBeachLandingTests
{
    private const string Red = "red", Blue = "blue";

    private static string Terrain => Path.Combine(TestPaths.Units, "terrain", "data");

    // East Asia (a fresh definition: `change` may alter it), the new rules and their land war, blue played, red taken over now (its plans held:
    // the tests call them), blue's fleet in port, the intel cleared, the cast's takeover round run.
    private static CampaignSim World(Action<CampaignDefinition> change = null)
    {
        CampaignDefinition definition = GameMasterWorlds.Def("east_asia_1985");
        definition.fogOfWar = true;
        change?.Invoke(definition);
        IUnitCatalog units = new GameLikeCatalog(new PortAssaultTests.AshoreCatalog(SnapshotCatalog.Load(definition.start.Year)));
        var sim = new CampaignSim(StateFactory.Create(definition, units, new StartOptions { PlayerSideId = Blue, NewRules = true }), GameMasterWorlds.Nav("east_asia_1985"), units);
        sim.Weather.Sample = (p, utc) => default;
        sim.Battles.Seabed = new SeabedFiles(Terrain, p => sim.Nav.DepthM(p));
        sim.State.Intel.Clear();
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = sim.State.Now;
        red.TakeoverStrength = sim.AI.Cast.SideStrength(Red);
        red.NextPlan = DateTime.MaxValue;
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.State.Flights.RemoveAll(f => f.SideId == Blue);
        sim.AI.Cast.Run(Red, red);
        Assert.True(sim.Fronts.On, "(the land war on)");
        return sim;
    }

    private static void Plan(CampaignSim sim) => EnemyLandings.Plan(sim.State, sim.AI, sim.AI.Memory(Red));

    private static EnemyLanding Open(CampaignSim sim) => sim.AI.Memory(Red).Landings.FirstOrDefault(EnemyLandings.OpenBig);

    private static string Show(EnemyLanding l) => l == null ? "none" : $"{l.Kind} #{l.ListIndex} on {l.TargetId ?? "-"} / cell {l.CellId ?? "-"} ({l.Battalions} bn, {l.Escorts} escorts)";

    private static bool Same(GeoPoint? a, GeoPoint? b) => a.HasValue && b.HasValue && GeoPoint.DistanceNm(a.Value, b.Value) < 1e-6;

    private static EnemyLandingDefinition Entry(CampaignSim sim, string name) => EnemyLandingPlaces.List(sim.State.Definition, Red).First(e => e.name == name);

    // A keyed landing of red's on a listed beach, its record, its group, its task; the beach's cell and its land.
    private sealed class OnBeach
    {
        public CampaignSim Sim;
        public CampaignState State => Sim.State;
        public SideAiState RedAi;
        public TaskForce Group;
        public InvasionTask Task;
        public EnemyLanding Record;
        public LandCell Cell;
        public GeoPoint Beach;

        // The task run once, as the AI runs it.
        public bool Step()
        {
            AiContext context = Sim.AI.Context;
            context.Ai = RedAi;
            return Task.Execute(context);
        }
    }

    // Red's largest landing group (its opening tasks dropped), keyed on the beach of the list's entry `name` (a big landing, or `kind`), set at
    // sea just off it (the beach's own water, Invasions.BeachOf), nothing of blue's at sea near; its first step taken (its LandBeach mission).
    private static OnBeach OffABeach(string name = "Hakata Bay", string kind = EnemyLanding.Big, CampaignSim sim = null)
    {
        sim ??= World();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        red.Tasks.RemoveAll(t => t is InvasionTask || t is CoverLandingTask);
        TaskForce group = state.TaskForces.Where(t => t.SideId == Red && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        EnemyLandingDefinition entry = Entry(sim, name);
        LandCell cell = sim.Fronts.Map.Cell(entry.beach.CellId);
        Assert.True(cell != null && sim.Fronts.OwnerOf(cell) == Blue, $"(the beach of {name} his: {cell?.Id})");
        var (beach, sea) = EnemyLandings.BeachIn(state, sim.Invasions, Red, cell, new GeoPoint(entry.beach.lat, entry.beach.lon)).Value;
        if (!group.AtSea)
            sim.Orders.Sortie(group, force: true);
        group.PortId = null;
        group.Position = sea;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
        foreach (TaskForce his in state.TaskForces.Where(t => t.SideId == Blue && t.AtSea && GeoPoint.DistanceNm(t.Position, sea) < 150).ToList())
            GameMasterWorlds.Home(sim, his);
        EnemyLanding record = EnemyLandings.DecideBeach(state, red, sim.Invasions, cell, beach, null, warned: false);
        record.Kind = kind;
        record.GroupId = group.Id;
        var task = new InvasionTask { Id = state.NextId(), MoverId = group.Id, Since = state.Now, CellId = cell.Id, Beach = beach, NotBefore = state.Now, EnemyLandingKey = record.Key };
        red.Tasks.Add(task);
        var w = new OnBeach { Sim = sim, RedAi = red, Group = group, Task = task, Record = record, Cell = cell, Beach = beach };
        Assert.True(w.Step() && group.Mission?.Kind == MissionKind.LandBeach && group.Mission.CellId == cell.Id && task.BeachGiven, "(its LandBeach mission given at sea)");
        return w;
    }

    // (Rework P7, as for a port) A keyed beach landing (unwarned, just off Hakata Bay) is hidden from him while the coast is his;
    // once the land war has given that coast cell to the enemy it hides nothing (intentions reports go on) and is never reported to him.
    public static void ABeachLandingOnACoastNotHisHidesNothing()
    {
        OnBeach w = OffABeach();
        CampaignSim sim = w.Sim;
        sim.State.IntelReports ??= new ReportBook();
        Assert.True(sim.GradedReports.HiddenLanding(Blue, Red), "(hidden while the coast is his)");
        sim.Fronts.SetOwner(w.Cell, Red);
        Assert.True(sim.Fronts.OwnerOf(w.Cell) == Red, "(the coast taken)");
        Assert.True(!sim.GradedReports.HiddenLanding(Blue, Red), "not hidden once the coast is not his");
        Assert.True(sim.GradedReports.Make(Blue, Red, new Random(5), "SIGINT", kind: ReportKind.Intention) != null, "intentions reports go on");
        sim.State.IntelReports.NextTick = default;
        sim.GradedReports.Update();
        Assert.True(!sim.State.IntelReports.Of(Blue).Reports.Any(r => r.LandingKey == w.Record.Key), "never reported on a coast not his");
    }

    private static Engagement Contact(OnBeach w)
    {
        w.State.PendingEngagement = null;
        w.Sim.Invasions.Approaches();
        return w.State.PendingEngagement;
    }

    private static BattlePlan PlanOf(OnBeach w, Engagement e) => w.Sim.Battles.Plan(e, new Deployment());

    // The battle for the beach applied with every defender destroyed: won.
    private static void Win(OnBeach w)
    {
        Engagement e = Contact(w);
        Assert.True(e?.Landing?.BeachCellId == w.Cell.Id, "(the battle for the beach)");
        BattlePlan plan = PlanOf(w, e);
        w.Sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).Select(u => u.Tag)), 1);
        Assert.True(w.Sim.Fronts.OwnerOf(w.Cell) == Red, $"(won: the cell red's; {w.State.Reports.Last().Landing})");
    }

    // The clock on `hours`, the land war and what it changes stepped as CampaignSim does (BeachLandingTests.Hours), the landing's task each hour.
    private static void Hours(OnBeach w, int hours, bool step = true)
    {
        w.Sim.Fronts.Update();
        for (int i = 0; i < hours; i++)
        {
            w.State.Now = w.State.Now.AddHours(1);
            w.Sim.Invasions.Update();
            w.Sim.Fronts.Update();
            w.Sim.FrontOutcomes.Update();
            if (step && w.RedAi.Tasks.Contains(w.Task))
                w.Step();
        }
    }

    // --- C1: the ranking -------------------------------------------------------------------------------------------------------------------

    // (C1) The ranking works for a side with no landing group afloat (none of red's carries a battalion): the staff's offers for it are none
    // (they need a group with battalions), the ranking still gives his coastal cells, none with a port to invade, the lightest defence first on
    // the omniscient count (the divisions there with the garrison).
    public static void TheRankingWorksWithNoLandingGroupAfloat()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == Red))
            t.Ships.RemoveAll(s => sim.Invasions.LiftOf(s) > 0);
        Assert.True(state.TaskForces.Where(t => t.SideId == Red).All(t => sim.Invasions.Battalions(t) == 0), "(no battalions of red's afloat)");
        List<GeoPoint> ports = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == Red).Select(state.Position).ToList();
        var ranked = sim.Invasions.BeachRanking(Red, ports, c => true, omniscient: true).ToList();
        Assert.True(ranked.Count > 0, "beaches ranked with nothing afloat");
        foreach (var (cell, beach, sea) in ranked)
        {
            Assert.True(cell.Coast && sim.Fronts.OwnerOf(cell) == Blue && sim.Nav.IsNavigable(sea), $"{cell.Id}: a coastal cell of his, its water navigable");
            Assert.True(!cell.BaseIds.Any(id => state.Base(id) is BaseDefinition b && b.kind != BaseKind.AirBase && sim.Invasions.Invadable(b, Red)), $"{cell.Id}: no port to invade instead");
        }
        var fighting = new HashSet<string>(sim.Fronts.Map.Cells.Where(c => sim.Fronts.Contact[c.Index]).Select(sim.Fronts.FrontOf));
        var keys = ranked.Select(r => (Front: fighting.Contains(sim.Fronts.FrontOf(r.Cell)) ? 0 : 1, Defence: sim.Invasions.DefenceOf(r.Cell).Battalions)).ToList();
        for (int i = 1; i < keys.Count; i++)
            Assert.True(keys[i - 1].Front < keys[i].Front || keys[i - 1].Front == keys[i].Front && keys[i - 1].Defence <= keys[i].Defence,
                        $"a front fought first, then the lightest whole defence: {string.Join(", ", keys)}");
        Console.WriteLine($"    {ranked.Count} beaches; first {sim.Invasions.BeachName(ranked[0].Cell)} ({keys[0].Defence} bn)");
    }

    // --- Where: on the plan ------------------------------------------------------------------------------------------------------------

    // (Rule 7) The list's first entry, the Hakata Bay beach, live (Kyushu still holds Sasebo): a big landing on that beach,
    // twice its defence, its force made with a task on the beach (no base); and a listed port with its beach: the beach when held at most half
    // as strongly as the port (Sasebo a depot, 5: the beach's 2 or less), else the port (a naval base, 3: half is 1.5).
    public static void TheEnemyLandsOnAWeaklyHeldBeach()
    {
        CampaignSim sim = World();
        sim.AI.Memory(Red).LandingList.OpeningsChecked = true;
        Plan(sim);
        EnemyLanding landing = Open(sim);
        EnemyLandingDefinition hakata = Entry(sim, "Hakata Bay");
        LandCell cell = sim.Fronts.Map.Cell(hakata.beach.CellId);
        Assert.True(landing != null && landing.ListIndex == 0 && landing.CellId == cell.Id && landing.TargetId == null && landing.BeachPoint != null,
                    $"the Hakata Bay beach first ({Show(landing)})");
        Assert.True(landing.Battalions == EnemyLandings.GarrisonTimes * sim.Invasions.DefenceOf(cell).Battalions, $"twice its defence ({landing.Battalions}, {sim.Invasions.DefenceOf(cell).Battalions})");
        sim.State.Now = landing.CreateAt;
        Plan(sim);
        TaskForce force = sim.State.TaskForces.FirstOrDefault(t => t.Id == landing.GroupId);
        Assert.True(force != null && sim.AI.Memory(Red).TaskOf(force.Id) is InvasionTask { BaseId: null } task && task.CellId == cell.Id && Same(task.Beach, landing.BeachPoint),
                    "made, its task on the beach");
        Console.WriteLine($"    {Show(landing)} from {sim.State.Base(landing.PortId)?.name}");
        foreach (bool weak in new[] { true, false })
        {
            CampaignSim s = World(d => d.enemyLandings.First(e => e.name == "Hakata Bay").target = "sasebo");
            SideAiState red = s.AI.Memory(Red);
            red.LandingList.OpeningsChecked = true;
            LandCell beach = s.Fronts.Map.Cell(Entry(s, "Hakata Bay").beach.CellId);
            LandCell next = beach.Neighbours.First(n => s.Fronts.OwnerOf(n) == Blue && n.Id != beach.Id);
            // (Weakly held: no division of his there, its coastal garrison alone; strongly: a division of his moved onto it.)
            foreach (DivisionState d in s.State.Fronts.Divisions.Where(d => d.CellId == beach.Id).ToList())
                d.CellId = next.Id;
            if (!weak)
                s.State.Fronts.Divisions.First(d => d.SideId == Blue && d.MovingTo == null && !d.Brigade && d.Strength >= 90).CellId = beach.Id;
            int defence = s.Invasions.DefenceOf(beach).Battalions, garrison = PortAssaultTables.GarrisonBattalions(s.State.Base("sasebo").kind, s.State.IsDepot(s.State.Base("sasebo")));
            Plan(s);
            EnemyLanding l = Open(s);
            bool onBeach = defence <= EnemyLandings.BeachOfPortShare * garrison;
            Assert.True(l?.TargetId == "sasebo" && (l.CellId == beach.Id) == onBeach && onBeach == weak,
                        $"Sasebo ({garrison} bn), its beach {defence} bn: {(onBeach ? "the beach" : "the port")} ({Show(l)})");
            if (onBeach)
                Assert.True(l.Battalions == EnemyLandings.GarrisonTimes * defence, $"the beach's size ({l.Battalions})");
            else
                Assert.True(l.Battalions == EnemyLandings.BigBattalions(s.State, s.State.Base("sasebo")) && l.BeachPoint == null, $"the port's size ({l.Battalions})");
        }
    }

    // (C, my reading of the lists: "a beach entry is skipped while its region holds no port of his side") Every port of his on Kyushu red's
    // (Sasebo lost): the Hakata Bay beach is passed over, though its cell is still his.
    public static void HakataBayIsPassedOverOnceKyushuHoldsNoPortOfHis()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        EnemyLandingDefinition hakata = Entry(sim, "Hakata Bay");
        LandCell cell = sim.Fronts.Map.Cell(hakata.beach.CellId);
        var region = (LandRegionDefinition)sim.State.Definition.Region(hakata.beach.region);
        List<BaseDefinition> kyushu = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && b.side == Blue && region.Contains(b.lat, b.lon)).ToList();
        Assert.True(kyushu.Count > 0, "(ports of his on Kyushu)");
        foreach (BaseDefinition port in kyushu)
            foreach (BaseDefinition b in sim.Invasions.CapturePlace(port))
                sim.State.BaseOwner[b.id] = Red;
        Assert.True(sim.Fronts.OwnerOf(cell) == Blue, "(the beach's cell still his)");
        Plan(sim);
        EnemyLanding landing = Open(sim);
        Assert.True(landing != null && landing.CellId != cell.Id && red.LandingList.PassedOver.Contains(0), $"Hakata Bay passed over ({string.Join(", ", kyushu.Select(b => b.name))} lost; {Show(landing)})");
    }

    // (A beach landing's own) Its force made in port 4 hours before it sails and held there, no LandBeach mission yet,
    // until its time: he can find it in port before it sails.
    public static void ABeachLandingsForceIsHeldInPortUntilItSails()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        Plan(sim);
        EnemyLanding landing = Open(sim);
        Assert.True(landing?.CellId != null, $"(a beach landing: {Show(landing)})");
        sim.State.Now = landing.CreateAt;
        Plan(sim);
        TaskForce force = sim.State.TaskForces.FirstOrDefault(t => t.Id == landing.GroupId);
        Assert.True(force != null && !force.AtSea && red.TaskOf(force.Id) is InvasionTask { CellId: not null }, "(made in port, its task on the beach)");
        var task = (InvasionTask)red.TaskOf(force.Id);
        AiContext context = sim.AI.Context;
        context.Ai = red;
        sim.State.Now = landing.SailAt.AddHours(-1);
        Assert.True(task.Execute(context) && !force.AtSea && force.Route.Count == 0 && force.Mission == null && !task.BeachGiven, "held in port until it sails");
    }

    // (P6) The beach handed to red by the land war while the force is on its way, never won by it: called off at no cost and home,
    // never booked taken.
    public static void ABeachTheLandWarTookMeanwhileIsCalledOff()
    {
        OnBeach w = OffABeach();
        double will = w.State.WarWill.Will[Red];
        w.Sim.Fronts.HandOver(w.Cell, Red);
        Assert.True(!w.Step(), "the landing task over");
        Assert.True(w.Record.Outcome == EnemyLanding.CalledOff && Math.Abs(w.State.WarWill.Will[Red] - will) < 1e-9 && w.Sim.Invasions.BeachheadAt(w.Cell, Red) == null,
                    $"called off, no cost ({w.Record.Outcome}: {w.Record.Why})");
    }

    // (C1: "on the plan only") Between the plans nothing is decided; at the plan the beach is decided and saved, and a division of his moved
    // onto it later changes neither the beach nor the size the force is made with.
    public static void AnEnemyBeachIsChosenOnlyOnThePlan()
    {
        CampaignSim sim = World();
        SideAiState red = sim.AI.Memory(Red);
        red.LandingList.OpeningsChecked = true;
        red.NextPlan = sim.State.Now.AddMinutes(10);
        sim.AI.Update();
        Assert.True(red.Landings.Count == 0, "between plans: nothing");
        red.NextPlan = sim.State.Now;
        sim.AI.Update();
        EnemyLanding landing = Open(sim);
        Assert.True(landing?.CellId != null && landing.BeachPoint != null, $"at the plan: a beach ({Show(landing)})");
        string cellId = landing.CellId;
        GeoPoint beach = landing.BeachPoint.Value;
        int battalions = landing.Battalions;
        LandCell cell = sim.Fronts.Map.Cell(cellId);
        DivisionState division = sim.State.Fronts.Divisions.First(d => d.SideId == Blue && d.MovingTo == null);
        division.CellId = cell.Id;
        Assert.True(EnemyLandings.BeachBattalions(sim.Invasions, cell) > battalions, "(a division there now: the beach would be landed on stronger)");
        sim.State.Now = landing.CreateAt;
        Plan(sim);
        TaskForce force = sim.State.TaskForces.FirstOrDefault(t => t.Id == landing.GroupId);
        Assert.True(force != null && landing.CellId == cellId && Same(landing.BeachPoint, beach) && red.TaskOf(force.Id) is InvasionTask task && task.CellId == cellId && Same(task.Beach, beach),
                    "the beach as decided");
        Assert.True(landing.Battalions == battalions || sim.Invasions.Battalions(force) == landing.Battalions, $"the size as decided ({landing.Battalions}, decided {battalions})");
        Assert.True(sim.Invasions.Battalions(force) < EnemyLandings.BeachBattalions(sim.Invasions, cell), $"made at its decided size ({sim.Invasions.Battalions(force)})");
    }

    // --- C2: the battle for his beach --------------------------------------------------------------------------------------------------

    // (C2) Within BeachNm the keyed landing's battle for his beach: the player the defender (EnemySideId the landing's, EnemyAttacks), his
    // beach's defenders on his side, the landing's troops ashore on red's, no TakeBeach objective for him; he reads the existing enemy line at
    // the beach, never the landing's name nor "ours once"; the briefing the enemy landing's.
    public static void TheBattleForHisBeachHasThePlayerAsDefender()
    {
        OnBeach w = OffABeach();
        int told = w.State.Messages.Count;
        Engagement e = Contact(w);
        Assert.True(e?.Landing?.BeachCellId == w.Cell.Id && e.Landing.Ashore && e.Landing.AttackerSideId == Red && e.PlayerSideId == Blue && e.EnemySideId == Red && e.EnemyAttacks,
                    $"the battle for his beach, the player defending ({e?.PlayerSideId} against {e?.EnemySideId})");
        Assert.True(w.Record.FirstContactId == e.Id, "its first contact kept");
        List<SideMessage> lines = w.State.Messages.Skip(told).Where(m => m.SideId == Blue).ToList();
        Assert.True(lines.Any(m => m.Text.Contains("goes for our defences ashore") && m.Text.Contains("can't fall while they stand")), string.Join(" | ", lines.Select(m => m.Text)));
        Assert.True(lines.All(m => !m.Text.Contains("is ours once") && !m.Text.Contains(w.Group.Name)), "never the attacker's line, never its name");
        BattlePlan plan = PlanOf(w, e);
        List<BattleUnit> landed = plan.Units.Where(u => u.AshoreShipId != 0).ToList(), defenders = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).ToList();
        Assert.True(landed.Count > 0 && landed.All(u => u.SideId == Red && u.Ashore), $"the landing ashore, red's ({landed.Count})");
        Assert.True(defenders.Count == w.Sim.Invasions.BeachDefenders(w.Cell).Count && defenders.All(u => u.SideId == Blue && u.Ashore), $"his beach's defenders ({defenders.Count})");
        Assert.True(plan.Objectives.All(o => o.Key != "TakeBeach"), "no Take objective for the defender");
        string briefing = ContactBriefing.Of(w.Sim, e).Text();
        string beach = $"the beach {Invasions.At(w.Sim.Invasions.BeachName(w.Cell))}";
        Assert.True(briefing.Contains($"ENEMY LANDING AT {beach.ToUpperInvariant()}") && briefing.Contains($"off {beach} goes for our defences ashore") && !briefing.Contains("is ours once")
                    && !briefing.Contains(w.Group.Name), briefing);
        Console.WriteLine($"    {landed.Count} vehicles ashore against {defenders.Count} defenders at {w.Sim.Invasions.BeachName(w.Cell)}");
    }

    // (C2, B3's exits at a beach) Thrown back ashore: beaten (-5, its record settled, marked beaten), home by a ReturnTask, its LandBeach mission
    // ended, never regrouping; the defender told in the report's line, the landing unnamed.
    public static void AThrownBackBeachLandingIsBeatenAndGoesHome()
    {
        OnBeach w = OffABeach();
        BattlePlan plan = PlanOf(w, Contact(w));
        int told = w.State.Messages.Count;
        double will = w.State.WarWill.Will[Red];
        w.Sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.AshoreShipId != 0).Select(u => u.Tag)), 1);
        SideMessage line = w.State.Messages.Skip(told).FirstOrDefault(m => m.SideId == Blue && m.Text.Contains("thrown back"));
        Assert.True(line != null && line.Text.Contains("the enemy landing group") && !line.Text.Contains(w.Group.Name) && w.Task.TurnedBackInBattle != null, line?.Text ?? "no line for him");
        Assert.True(!w.Step(), "the landing task over");
        Assert.True(w.Record.Outcome == EnemyLanding.Beaten && w.RedAi.TaskOf(w.Group.Id) is ReturnTask && w.RedAi.Rhythm.BeatenAt.ContainsKey(w.Group.Id) && w.Group.Mission == null,
                    $"beaten, home, its mission ended ({w.Record.Outcome}: {w.Record.Why})");
        Assert.True(w.State.WarWill.Will[Red] < will - 1e-9, $"war will: {will:0.0} -> {w.State.WarWill.Will[Red]:0.0}");
        Assert.True(w.State.Messages.Skip(told).All(m => !m.Text.Contains("regroups")), "never regroups");
    }

    // --- C3: the beachhead -----------------------------------------------------------------------------------------------------------------

    // (C3) Won: red's troops ashore, the beachhead red's, the landing unloading over the beach (the task yields, its record open); after 8 h the
    // beachhead established and the landing taken, home. A big landing's beachhead marches on his nearest port on its land.
    public static void AnEnemyBeachheadIsEstablishedAfterEightHours()
    {
        OnBeach w = OffABeach();
        int divisions = w.State.Fronts.Divisions.Count;
        Win(w);
        Beachhead head = w.Sim.Invasions.BeachheadAt(w.Cell, Red);
        Assert.True(head != null && !head.Established && w.State.Fronts.Divisions.Skip(divisions).Any(d => d.SideId == Red && d.CellId == w.Cell.Id), "ashore: red's beachhead, its divisions");
        Assert.True(w.Group.Mission?.Kind == MissionKind.LandBeach && w.Group.Mission.HoldSince != null, "unloading over the beach");
        Assert.True(w.Step() && w.Record.Outcome == null && w.RedAi.TaskOf(w.Group.Id) == w.Task, "the task yields while it unloads");
        Assert.True(!head.HoldOnly && head.Aim != null && w.State.OwnerOf(head.Aim) == Blue, $"a big landing's beachhead marches on his port ({head.Aim})");
        Hours(w, 7);
        Assert.True(!head.Established && w.Record.Outcome == null, "7 h: not yet");
        Hours(w, 2);
        Assert.True(head.Established && w.Group.Mission == null, "8 h: established, the group free");
        Assert.True(w.Record.Outcome == EnemyLanding.Taken && w.RedAi.TaskOf(w.Group.Id) is ReturnTask && w.Task.WarWillCounted, $"taken, home ({w.Record.Outcome}: {w.Record.Why})");
        Console.WriteLine($"    beachhead {head.Name}, aimed at {w.State.Base(head.Aim)?.name}");
    }

    // (C3) A distraction's beachhead only holds: no Aim, HoldOnly, and none is looked for again while it stands (a port of his
    // lies on its land: Kyushu's).
    public static void ADistractionsBeachheadOnlyHolds()
    {
        OnBeach w = OffABeach(kind: EnemyLanding.SmallLanding);
        Win(w);
        Beachhead head = w.Sim.Invasions.BeachheadAt(w.Cell, Red);
        Assert.True(head != null && head.HoldOnly && head.Aim == null, $"holds only ({head?.HoldOnly}, {head?.Aim})");
    }

    // (C3) A holding beachhead is never aimed: neither the distraction's on Kyushu (with a port of his on its land) over the hours, nor a big
    // landing's with no port of his on its land (Ishikari Bay, Hokkaido).
    public static void AHoldingBeachheadIsNeverReAimed()
    {
        OnBeach w = OffABeach(kind: EnemyLanding.SmallLanding);
        Win(w);
        Beachhead head = w.Sim.Invasions.BeachheadAt(w.Cell, Red);
        Hours(w, 3, step: false);
        Assert.True(w.State.Fronts.Beachheads.Contains(head) && head.HoldOnly && head.Aim == null, $"never aimed ({head.Aim})");
        OnBeach hokkaido = OffABeach("Ishikari Bay");
        bool port = hokkaido.State.Definition.bases.Any(b => b.kind != BaseKind.AirBase && hokkaido.State.OwnerOf(b.id) == Blue && hokkaido.Sim.Fronts.PortCellOf(b.id) is int at && at >= 0
                                                              && hokkaido.Sim.Fronts.PieceOf[at] == hokkaido.Sim.Fronts.PieceOf[hokkaido.Cell.Index]);
        Win(hokkaido);
        Beachhead held = hokkaido.Sim.Invasions.BeachheadAt(hokkaido.Cell, Red);
        Assert.True(port || held.HoldOnly && held.Aim == null, $"Ishikari Bay: no port of his on Hokkaido, it holds ({held.HoldOnly}, {held.Aim})");
        Hours(hokkaido, 2, step: false);
        Assert.True(port || held.Aim == null, "and stays so");
        Console.WriteLine($"    Ishikari Bay: a port of his on its land {port}, holds only {held.HoldOnly}, aim {held.Aim ?? "none"}");
    }

    // (C5) His port is threatened in the open before a beachhead can take it: the beachhead's troops take its cell (the land war's hand-over),
    // he is told "threatened" at once, a fast-forward stop, and the port falls only once that warning's WarningHours are over.
    public static void HisPortIsThreatenedBeforeABeachheadTakesIt()
    {
        OnBeach w = OffABeach();
        Win(w);
        Beachhead head = w.Sim.Invasions.BeachheadAt(w.Cell, Red);
        BaseDefinition port = w.State.Base(head.Aim);
        LandCell at = w.Sim.Fronts.Map.Cells[w.Sim.Fronts.PortCellOf(port.id)];
        int told = w.State.Messages.Count;
        DateTime taken = w.State.Now;
        w.Sim.Fronts.HandOver(at, Red);
        SideMessage warning = w.State.Messages.Where(m => m.SideId == Blue && m.Text.StartsWith($"{port.name} threatened")).OrderBy(m => m.At).FirstOrDefault();
        Assert.True(warning != null && warning.Stop == FastForwardStop.BaseThreatened, $"{port.name}: warned in the open, a stop ({warning?.Text})");
        DateTime falls = w.State.Fronts.Threat(port.id)?.Deadline ?? taken;
        Assert.True(w.State.OwnerOf(port.id) == Blue && (falls - warning.At).TotalHours >= FrontOutcomes.WarningHours - 1e-9, $"still his, falling at the warning's end ({falls:dd HH:mm})");
        w.State.Now = falls.AddMinutes(1);
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.OwnerOf(port.id) == Red, $"{port.name} falls once the warning is over");
        Console.WriteLine($"    {port.name}: warned {warning.At:dd HH:mm}, fell after {falls:dd HH:mm}");
    }

    // (C3: "supplied as his are") An established enemy beachhead is fed over the beach at 75 % of its side's nearest port's lane, as his; its
    // lane cut, it is cut off and starves.
    public static void AnEnemyBeachheadIsSuppliedLikeHisAndStarvesWhenItsLaneIsCut()
    {
        OnBeach w = OffABeach();
        Win(w);
        Hours(w, 9);
        Beachhead head = w.Sim.Invasions.BeachheadAt(w.Cell, Red);
        Assert.True(head != null && head.Established, "(established)");
        LandFronts fronts = w.Sim.Fronts;
        if (!fronts.BeachheadSupply(head).Linked)
        {
            var (port, value) = fronts.BeachLine(head);
            Assert.True(port != null && w.State.OwnerOf(port.id) == Red && Math.Abs(value - LandFronts.BeachShare * fronts.PortSupply(Red, port)) < 1e-9 && value > 0,
                        $"75 % of {port?.name}'s lane: {value:P0}");
            Assert.True(Math.Abs(fronts.SupplyAt(w.Cell, Red) - Math.Min(1, value)) < 1e-9, $"its ground fed so ({fronts.SupplyAt(w.Cell, Red):P0})");
        }
        Func<string, BaseDefinition, double> lanes = fronts.PortSupply;
        fronts.PortSupply = (side, p) => side == Red ? 0 : lanes(side, p);
        fronts.ForgetPortValues();
        fronts.ForgetGroups();
        Assert.True(fronts.CutOff(w.Cell.Index, fronts.SideIndex(Red)) && fronts.SupplyAt(w.Cell, Red) == 0, "its lane cut: cut off");
    }

    // --- C4: the accidental coast landing ----------------------------------------------------------------------------------------------

    // A group of red's with battalions aboard stopped off his coast, its task `task` (null: none), within FrontOutcomes.LandingNm of his
    // coastal cell; FrontOutcomes.Update run twice, InvadeHours apart: whether it landed by H's coast rule.
    private static bool LandsByStopping(CampaignSim sim, Func<TaskForce, AiTask> task)
    {
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        TaskForce group = state.TaskForces.Where(t => t.SideId == Red && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        red.Tasks.RemoveAll(t => t.MoverId == group.Id);
        if (task?.Invoke(group) is AiTask given)
            red.Tasks.Add(given);
        LandCell cell = sim.Fronts.Map.Cell(Entry(sim, "Hakata Bay").beach.CellId);
        var (_, sea) = sim.Invasions.BeachOf(cell, cell.Centre).Value;
        if (!group.AtSea)
            sim.Orders.Sortie(group, force: true);
        group.PortId = null;
        group.Position = sea;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.Mission = null;
        int battalions = sim.Invasions.Battalions(group);
        Assert.True(battalions >= Invasions.AiBattalions, $"({group.Name}: {battalions} battalions)");
        sim.FrontOutcomes.Update();
        state.Now = state.Now.AddHours(Invasions.InvadeHours + 1);
        sim.FrontOutcomes.Update();
        return sim.Invasions.Battalions(group) < battalions || sim.Fronts.OwnerOf(cell) == Red;
    }

    // (C4) A feint's force stopped off his coast (no landing task: its own turned home, D's feint; or a ReturnTask) lands nothing: the game
    // master's groups never land by stopping. Before the takeover (a side it doesn't run yet) H's rule still lands it.
    public static void AFeintStoppedOffACoastLandsNothing()
    {
        Assert.True(!LandsByStopping(World(), g => null), "no task: nothing ashore");
        Assert.True(!LandsByStopping(World(), g => new ReturnTask { MoverId = g.Id, Since = DateTime.MinValue }), "on its way home: nothing ashore");
        CampaignSim before = World();
        before.AI.Memory(Red).TakenOver = false;
        Assert.True(LandsByStopping(before, g => null), "a side the game master doesn't run keeps H's rule");
    }

    // (C4) No group of a side the game master runs is landed by the old coast rule, whatever it is doing; an older save's hold already under
    // way finishes as it began.
    public static void AGameMasterGroupIsNeverLandedByTheOldCoastRule()
    {
        Assert.True(!LandsByStopping(World(), g => new PatrolTask { MoverId = g.Id, Since = DateTime.MinValue }), "on patrol: nothing ashore");
        CampaignSim older = World();
        TaskForce group = older.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null).OrderByDescending(older.Invasions.Battalions).ThenBy(t => t.Id).First();
        older.State.Fronts.LandingHolds[group.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)] = older.State.Now.AddHours(-5);
        Assert.True(LandsByStopping(older, g => null), "an older save's hold under way: landed as it began");
    }

    // --- Saves ------------------------------------------------------------------------------------------------------------------------------

    // The beach task's cell, beach and mission given, the record's beach and a beachhead's HoldOnly cross a save; an older save (none written)
    // loads with none.
    public static void AKeyedBeachLandingCrossesASave()
    {
        OnBeach w = OffABeach(kind: EnemyLanding.SmallLanding);
        Win(w);
        Beachhead head = w.Sim.Invasions.BeachheadAt(w.Cell, Red);
        var header = new CampaignSave.Header { CampaignId = w.State.Definition.Id, CampaignName = w.State.Definition.name, Name = "p6c" };
        string json = CampaignSave.Write(w.State, header);
        CampaignState loaded = CampaignSave.Read(json, w.State.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        InvasionTask task = loaded.AiSides[Red].TaskOf(w.Group.Id) as InvasionTask;
        Assert.True(task != null && task.CellId == w.Cell.Id && Same(task.Beach, w.Beach) && task.BeachGiven && task.BaseId == null, "the task's beach");
        EnemyLanding record = loaded.AiSides[Red].Landings.Single(l => l.Key == w.Record.Key);
        Assert.True(record.CellId == w.Cell.Id && Same(record.BeachPoint, w.Beach) && record.TargetId == null, "the record's beach");
        Assert.True(loaded.Fronts.Beachheads.Single(h => h.CellId == head.CellId).HoldOnly, "the beachhead holds only");
        string older = json.Replace(",\"HoldOnly\":true", "").Replace(",\"BeachGiven\":true", "");
        CampaignState old = CampaignSave.Read(older, w.State.Definition, out _, out refused);
        Assert.True(old != null && !old.Fronts.Beachheads.Single(h => h.CellId == head.CellId).HoldOnly && !(old.AiSides[Red].TaskOf(w.Group.Id) as InvasionTask).BeachGiven,
                    $"an older save: none ({refused})");
    }
}
