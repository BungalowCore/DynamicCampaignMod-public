using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, package B, rule sheet item 5: empty fields refilled. Before, an airfield that lost its aircraft stayed empty:
// in Career replacements went to the fleet's main field, in Theatre Commander nowhere, and squadrons never moved toward a threat. Allied commanders
// now move squadrons to the field that needs them.) Career's replacements to the field that lost them (AI/AlliedWar.DeliverAircraft), and
// his side's AI commanders' forward basing by the enemy's own rule (AI/AlliedAirBasing, CommanderFront.ForwardSquadron); each test with its
// rule switched off beside it where the old rule answers differently.
internal static class AlliedAirBasingTests
{
    private const string Blue = "blue", Red = "red", North = "7th_fleet_north";

    // (Forward basing ships switched off (Commander.AlliedForwardBasing): its tests switch it on for themselves, and back after.)
    private static void Run(Action test)
    {
        Commander.AlliedForwardBasing = true;
        try
        {
            test();
        }
        finally
        {
            AlliedWar.OwnField = true;
            Commander.AlliedForwardBasing = false;
        }
    }

    // As shipped (forward basing off): over a day of the real loop on each of the three real maps (the fog on, the enemy awake, every node of
    // his side on Automatic), no squadron of his side's is ferried by its commanders. With it on, printed beside: the moves it makes.
    public static void AsShippedNoSquadronLeavesItsFieldOnItsOwn()
    {
        Assert.True(!Commander.AlliedForwardBasing, "(shipped off)");
        try
        {
            foreach (var (id, side) in new[] { ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"), ("atlantic_1972_hold_the_gap", "blue") })
                foreach (bool on in new[] { false, true })
                {
                    Commander.AlliedForwardBasing = on;
                    CampaignSim sim = AlliedBaseMeasureTests.RealStart(id, side);
                    var ferried = new HashSet<string>();
                    DateTime until = sim.State.Now.AddDays(1);
                    while (sim.State.Now < until)
                    {
                        sim.Advance(sim.State.Now.AddMinutes(30));
                        if (sim.State.PendingEngagement != null)
                            TestWorld.Pass(sim);
                        foreach (AirMissionTask t in sim.State.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Ferry) ?? Enumerable.Empty<AirMissionTask>())
                            ferried.Add($"{sim.State.Squadron(t.SquadronId)?.Name} from {sim.State.Base(sim.State.Squadron(t.SquadronId)?.BaseId)?.name}");
                    }
                    Console.WriteLine($"ASSHIPPED {id} ({side}), forward basing {(on ? "on" : "off")}: {ferried.Count} ferried: {string.Join("; ", ferried)}");
                    if (!on)
                        Assert.True(ferried.Count == 0, $"{id}: nothing ferried as shipped ({string.Join("; ", ferried)})");
                }
        }
        finally
        {
            Commander.AlliedForwardBasing = false;
        }
    }

    // --- Career: replacements to the field that lost them -----------------------------------------------------------------------------

    // AlliedWarTests' world: East Asia 1985 in Career from the Samar start, P9's first plan run.
    private static CampaignSim CareerWorld()
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.Career);
        CampaignState state = sim.State;
        state.Command.Sync(state);
        CareerStartDefinition samar = state.Definition.careerStarts.Start("pac_us_samar");
        Assert.True(CareerStarts.Apply(sim, samar, "US", CareerStarts.DefaultPick(state.Definition, sim.Catalog, samar, "US", state)) == null, "(the Career start taken)");
        state.Command.Sync(state);
        Assert.True(AlliedWar.On(state), "(P9 runs)");
        sim.AI.AlliedWar.Run();
        return sim;
    }

    private static string FleetAt(CampaignSim sim, string baseId) =>
        sim.State.Command.FleetOf(sim.State.Command.SectorAt(sim.State, sim.State.Position(sim.State.Base(baseId))))?.FleetId;

    private static int TypeAt(CampaignSim sim, string field, string type) =>
        sim.State.Squadrons.Where(s => s.BaseId == field && s.SideId == Blue).Sum(s => s.Airframes.Count(a => a.UnitIni == type));

    // A squadron of the 7th Fleet North's, outside his post, at one of its fields other than the field FieldFor gives (its fleet base's), with
    // two aircraft or more of one type; and that fleet field.
    private static (Squadron S, BaseDefinition FleetField) AwayFromTheFleetField(CampaignSim sim)
    {
        CommandTree tree = sim.State.Command;
        FleetDefinition north = sim.State.Definition.fleets.First(f => f.id == North);
        BaseDefinition fleetField = sim.AI.AlliedWar.FieldFor(tree, north);
        Squadron s = sim.State.Squadrons.Where(q => q.SideId == Blue && q.BaseId != fleetField.id && q.AirliftOf == null && q.DetachedFromHullId == 0 && !DynamicCampaignMod.Core.Sim.Career.CommandsSquadron(sim.State, q)
                                                    && sim.State.Base(q.BaseId)?.kind == BaseKind.AirBase && FleetAt(sim, q.BaseId) == North && q.Airframes.Count >= 2
                                                    && q.Airframes.All(a => a.UnitIni == q.Airframes[0].UnitIni) && !Airlift.IsTransport(sim.State.Definition, q.Airframes[0].UnitIni))
            .OrderBy(q => q.Id).FirstOrDefault();
        Assert.True(s != null, "(a squadron of the 7th Fleet North's away from its fleet field)");
        return (s, fleetField);
    }

    // Two aircraft of a squadron at Misawa-like field (one of the fleet's own away from its fleet base's field) shot down: at the next plan they
    // come back to that field. Off (AlliedWar.OwnField): to the fleet field, as before.
    public static void ALostAircraftComesBackToTheFieldThatLostIt() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            AlliedWar.OwnField = rule;
            CampaignSim sim = CareerWorld();
            var (s, fleetField) = AwayFromTheFleetField(sim);
            string field = s.BaseId, type = s.Airframes[0].UnitIni;
            s.Airframes.RemoveRange(0, 2);
            int there = TypeAt(sim, field, type), atFleet = TypeAt(sim, fleetField.id, type);
            sim.State.Now = sim.State.Now.AddHours(CampaignAI.PlanEveryHours);
            sim.AI.AlliedWar.Run();
            AlliedDelivery d = sim.State.Command.Allied.Delivered.LastOrDefault();
            string what = $"rule {(rule ? "on" : "off")}: {s.Name} at {field}, two {type} lost; delivery {d?.Aircraft} to {d?.FieldId}; at {field} {there} -> {TypeAt(sim, field, type)}, at {fleetField.id} {atFleet} -> {TypeAt(sim, fleetField.id, type)}";
            Console.WriteLine("OWNFIELD " + what);
            Assert.True(rule ? TypeAt(sim, field, type) == there + 2 && TypeAt(sim, fleetField.id, type) == atFleet && d?.FieldId == field
                             : TypeAt(sim, fleetField.id, type) == atFleet + 2 && TypeAt(sim, field, type) == there, what);
        }
    });

    // The same, with enemy troops ashore at that field (AlliedWar.UnderAttack, NoAircraftToAFieldUnderAttack's rule): to the fleet field.
    public static void UnderAttackTheyGoToTheFleetField() => Run(() =>
    {
        CampaignSim sim = CareerWorld();
        var (s, fleetField) = AwayFromTheFleetField(sim);
        string field = s.BaseId, type = s.Airframes[0].UnitIni;
        s.Airframes.RemoveRange(0, 2);
        sim.State.GroundUnits.Add(new GroundUnit { Id = sim.State.NextId(), Name = "Naval Infantry", SideId = Red, BaseId = field, Strength = 1, MaxStrength = 1 });
        int there = TypeAt(sim, field, type), atFleet = TypeAt(sim, fleetField.id, type);
        sim.State.Now = sim.State.Now.AddHours(CampaignAI.PlanEveryHours);
        sim.AI.AlliedWar.Run();
        Assert.True(TypeAt(sim, fleetField.id, type) == atFleet + 2 && TypeAt(sim, field, type) == there, $"to {fleetField.id}: {TypeAt(sim, fleetField.id, type) - atFleet} there, {TypeAt(sim, field, type) - there} at {field}");
    });

    // A runway out at that field: to the fleet field.
    public static void ARunwayOutSendsThemToTheFleetField() => Run(() =>
    {
        CampaignSim sim = CareerWorld();
        var (s, fleetField) = AwayFromTheFleetField(sim);
        string field = s.BaseId, type = s.Airframes[0].UnitIni;
        s.Airframes.RemoveRange(0, 2);
        BaseStrikes.RunwayOutFor(sim.State, sim.State.Base(field), 24);
        Assert.True(BaseStrikes.RunwayOut(sim.State, field), "(its runway out)");
        int atFleet = TypeAt(sim, fleetField.id, type);
        sim.State.Now = sim.State.Now.AddHours(CampaignAI.PlanEveryHours);
        sim.AI.AlliedWar.Run();
        Assert.True(TypeAt(sim, fleetField.id, type) == atFleet + 2, $"to {fleetField.id}: {TypeAt(sim, fleetField.id, type) - atFleet}");
    });

    // --- Forward basing ---------------------------------------------------------------------------------------------------------------

    private sealed class Scene
    {
        public CampaignSim Sim;
        public Squadron S;
        public BaseDefinition From, To;
        public string Fleet, Unit;
        public CommandTree Tree => Sim.State.Command;
        public SideAiState Ai => Sim.State.Command.Memory;
    }

    // A pure fighter type of blue's (an air-superiority loadout, no anti-ship one) and its range as the rule reads it.
    private static double FighterRange(CampaignSim sim, string unit, out bool fighter)
    {
        AircraftSpec spec = sim.Catalog.Aircraft(unit);
        fighter = false;
        if (spec == null || spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase)) || spec.Loadouts.Any(l => AirRoles.Of(l.Name) == AirRole.Asw)
            || AirRoles.Pick(spec.LoadoutsIn(sim.State.Now.Year), AirRole.AntiShip, sim.Catalog) != null || !(AirRoles.Pick(spec.LoadoutsIn(sim.State.Now.Year), AirRole.AirSuperiority, sim.Catalog) is LoadoutSpec air))
            return 0;
        fighter = true;
        return spec.RangeNm(air);
    }

    // East Asia 1985 in Theatre Commander: a fighter squadron of blue's put at a field R of a fleet that is out of its reach of red's bases, and
    // a field D of the same fleet the rule would fly it to (ForwardGainNm nearer, within a third of its range, in one flight), D given jet fuel;
    // R and D on Automatic, every other base of blue's his own (direct control), so that nothing else moves. `depot`: R a depot's field.
    private static Scene Make(bool depot = false)
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.TheatreCommander);
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        tree.Sync(state);
        List<GeoPoint> his = state.Definition.bases.Where(b => state.OwnerOf(b.id) is string o && o != Blue).Select(b => state.Position(b)).ToList();
        double Front(BaseDefinition b) => his.Min(p => GeoPoint.DistanceNm(p, state.Position(b)));
        bool Depot(BaseDefinition b) => state.IsDepot(b) || b.port != null && state.IsDepot(state.Base(b.port));
        string FleetOf(BaseDefinition b) => tree.FleetOf(tree.NodeOfBase(b.id))?.FleetId;
        List<BaseDefinition> fields = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == Blue && FleetOf(b) != null).OrderBy(b => b.id, StringComparer.Ordinal).ToList();
        foreach (Squadron s in state.Squadrons.Where(q => q.SideId == Blue && q.Airframes.Count >= 2 && q.AirliftOf == null && q.DetachedFromHullId == 0 && q.Airframes.All(a => a.UnitIni == q.Airframes[0].UnitIni)).OrderBy(q => q.Id))
        {
            double range = FighterRange(sim, s.Airframes[0].UnitIni, out bool fighter);
            if (!fighter)
                continue;
            foreach (BaseDefinition r in fields.Where(f => Front(f) > range / 3 && Depot(f) == depot))
                foreach (BaseDefinition d in fields.Where(f => f != r && FleetOf(f) == FleetOf(r) && Front(f) <= range / 3 && Front(f) <= Front(r) - Commander.ForwardGainNm
                                                              && GeoPoint.DistanceNm(state.Position(f), state.Position(r)) <= range * 0.9)
                                                 .OrderBy(f => GeoPoint.DistanceNm(state.Position(f), state.Position(r))))
                {
                    s.BaseId = r.id;
                    foreach (Airframe a in s.Airframes)
                    {
                        a.Status = AirframeStatus.Ready;
                        a.Until = default;
                    }
                    Logistics.AddAircraftStores(state.StockOf(r.id), sim.Catalog, sim.Catalog.Aircraft(s.Airframes[0].UnitIni), s.Airframes.Count);
                    state.StockOf(d.id).JetFuelT = Math.Max(state.StockOf(d.id).JetFuelT, 1000);
                    foreach (CommandNode n in tree.Nodes.Where(n => n.Level is CommandLevel.Fleet or CommandLevel.Sector).ToList())
                        tree.Set(n, Automation.Automatic);
                    foreach (CommandNode n in tree.Nodes.Where(n => n.Level == CommandLevel.Base).ToList())
                        tree.Set(n, n.BaseId == r.id || n.BaseId == d.id ? Automation.Automatic : Automation.Manual);
                    tree.Sync(state);
                    // (No other squadron at R: one move a look is its own test.)
                    foreach (Squadron other in state.Squadrons.Where(q => q != s && q.BaseId == r.id).ToList())
                        other.BaseId = fields.First(f => f != r && f != d && FleetOf(f) != null).id;
                    return new Scene { Sim = sim, S = s, From = r, To = d, Fleet = FleetOf(r), Unit = s.Airframes[0].UnitIni };
                }
        }
        Assert.True(false, "(a fighter squadron, a rear field and a forward one of one fleet)");
        return null;
    }

    private static List<AirMissionTask> Ferries(Scene x) =>
        x.Ai?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Ferry).ToList() ?? new List<AirMissionTask>();

    private static bool FerryTo(Scene x, Squadron s, BaseDefinition to) =>
        Ferries(x).Any(t => t.SquadronId == s.Id && GeoPoint.DistanceNm(t.Point, x.Sim.State.Position(to)) < 1);

    private static List<string> MoveLines(Scene x) =>
        x.Sim.State.Messages.Where(m => m.SideId == Blue && m.Text.Contains(" moves from ")).Select(m => m.Text).ToList();

    private static string Said(Scene x) => $"{x.S.Name} ({x.Unit}) at {x.From.name}, forward {x.To.name}, fleet {x.Fleet}; ferries: "
                                           + string.Join(", ", Ferries(x).Select(t => $"{x.Sim.State.Squadron(t.SquadronId)?.Name} -> {t.Point.Lat:F1},{t.Point.Lon:F1}"))
                                           + $"; lines: {string.Join(" | ", MoveLines(x))}";

    // The fighter squadron at the rear field moves to the forward one of its fleet, with the line, Routine, no stop, at the forward field; in
    // the air its flight reads "Rebasing to <field>"; landed, it is based there. Off: no move.
    public static void AFighterSquadronMovesForwardWithTheLine() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.AlliedForwardBasing = rule;
            Scene x = Make();
            x.Sim.AI.CommandNow();
            Console.WriteLine($"FORWARD rule {(rule ? "on" : "off")}: {Said(x)}");
            if (!rule)
            {
                Assert.True(Ferries(x).Count == 0 && MoveLines(x).Count == 0, $"rule off: nothing moves ({Said(x)})");
                continue;
            }
            Assert.True(FerryTo(x, x.S, x.To), $"its ferry to {x.To.name} ({Said(x)})");
            CommandNode fleet = x.Tree.FleetNode(x.Fleet);
            List<string> lines = MoveLines(x);
            Assert.True(lines.Count == 1 && lines[0].StartsWith($"{fleet.Commander} (") && lines[0].EndsWith($"): {x.S.Name} moves from {x.From.name} to {x.To.name}."), string.Join(" | ", lines));
            SideMessage m = x.Sim.State.Messages.First(t => t.Text == lines[0]);
            Assert.True(m.Level == MessageLevel.Routine && m.Stop == FastForwardStop.None && m.Where is GeoPoint p && GeoPoint.DistanceNm(p, x.Sim.State.Position(x.To)) < 1, "routine, no stop, at the forward field");
            // (Flown there: its flight's words, then based there.)
            string doing = null;
            for (int i = 0; i < 6 * 12 && !x.Sim.State.Squadrons.Any(s => s.BaseId == x.To.id && s.SideId == Blue && s.Airframes.Any(a => a.UnitIni == x.Unit) && s.Id != 0 && x.Sim.State.Flights.All(f => f.SquadronId != x.S.Id)); i++)
            {
                x.Sim.State.PendingEngagement = null;
                x.Sim.Advance(x.Sim.State.Now.AddMinutes(10));
                if (doing == null && x.Sim.State.Flights.FirstOrDefault(f => f.SquadronId == x.S.Id) is Flight flight)
                    doing = new FlightDetails(x.Sim).Read(flight).Lines.FirstOrDefault(l => l.Key == "status")?.Value;
            }
            int there = x.Sim.State.Squadrons.Where(s => s.BaseId == x.To.id && s.SideId == Blue).Sum(s => s.Airframes.Count(a => a.UnitIni == x.Unit));
            Console.WriteLine($"FORWARD flown: its flight read \"{doing}\"; {x.Unit} at {x.To.name} now {there}; at {x.From.name} {x.Sim.State.Squadrons.Where(s => s.BaseId == x.From.id).Sum(s => s.Airframes.Count)}");
            Assert.True(doing == $"Rebasing to {x.To.name}", $"its flight's words ({doing})");
            Assert.True(there > 0, $"based at {x.To.name} ({there})");
        }
    });

    // No jet fuel at the forward field, or 48 aircraft there: not to it.
    public static void NoMoveWithoutFuelOrRoom() => Run(() =>
    {
        Scene x = Make();
        x.Sim.State.StockOf(x.To.id).JetFuelT = Commander.ForwardJetFuelT - 1;
        x.Sim.AI.CommandNow();
        Assert.True(!FerryTo(x, x.S, x.To), $"no fuel: not there ({Said(x)})");
        Scene y = Make();
        Squadron filler = y.Sim.State.Squadrons.First(s => s.SideId == Blue && s != y.S && s.Airframes.Count > 0);
        filler.BaseId = y.To.id;
        while (y.Sim.State.Squadrons.Where(s => s.BaseId == y.To.id).Sum(s => s.Airframes.Count) < Commander.FieldCapacity)
            filler.Airframes.Add(new Airframe { Id = y.Sim.State.NextId(), UnitIni = filler.Airframes[0].UnitIni, Status = AirframeStatus.Ready });
        y.Sim.AI.CommandNow();
        Assert.True(!FerryTo(y, y.S, y.To), $"48 there: not there ({Said(y)})");
    });

    // Never a patrol squadron, never fighters at a depot's field, never one on a mission or resting.
    public static void NeverPatrolsDepotFightersBusyOrResting() => Run(() =>
    {
        // (A patrol type in its place.)
        Scene x = Make();
        string patrol = x.Sim.State.Squadrons.SelectMany(s => s.Airframes).Select(a => a.UnitIni).Distinct()
            .FirstOrDefault(u => x.Sim.Catalog.Aircraft(u) is AircraftSpec spec && spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase)));
        Assert.True(patrol != null, "(a patrol type)");
        foreach (Airframe a in x.S.Airframes)
            a.UnitIni = patrol;
        x.Sim.AI.CommandNow();
        Assert.True(Ferries(x).Count == 0, $"a patrol squadron stays ({Said(x)})");
        // (A depot's field: R made one, put back after; East Asia has no depot field out of a fighter's reach with a forward field of its fleet.)
        Scene d = Make();
        bool was = d.From.depot;
        d.From.depot = true;
        try
        {
            Assert.True(d.Sim.State.IsDepot(d.From), "(R a depot now)");
            d.Sim.AI.CommandNow();
            Assert.True(!Ferries(d).Any(t => t.SquadronId == d.S.Id), $"fighters at a depot's field stay ({Said(d)})");
        }
        finally
        {
            d.From.depot = was;
        }
        // (On a mission: a task of its own; resting: flown within the rest.)
        Scene m = Make();
        m.Sim.AI.CommandNow();
        Assert.True(FerryTo(m, m.S, m.To), "(it would move)");
        Scene busy = Make();
        busy.Sim.State.Command.Memory ??= new SideAiState { SideId = Blue };
        busy.Ai.Tasks.Add(new AirMissionTask { Mission = AirMission.Cap, SquadronId = busy.S.Id, UnitIni = busy.Unit, Count = 1, Point = busy.Sim.State.Position(busy.From), Callsign = "Test 1" });
        busy.Sim.AI.CommandNow();
        Assert.True(!FerryTo(busy, busy.S, busy.To), $"on a mission: stays ({Said(busy)})");
        Scene tired = Make();
        tired.Sim.State.Command.Memory ??= new SideAiState { SideId = Blue };
        tired.Ai.SquadronFlew[tired.S.Id] = tired.Sim.State.Now;
        tired.Sim.AI.CommandNow();
        Assert.True(!FerryTo(tired, tired.S, tired.To), $"resting: stays ({Said(tired)})");
    });

    // Never from a base he runs himself, nor to one.
    public static void NeverFromOrToHisOwnBase() => Run(() =>
    {
        Scene x = Make();
        x.Tree.Set(x.Tree.NodeOfBase(x.From.id), Automation.Manual);
        x.Tree.Sync(x.Sim.State);
        x.Sim.AI.CommandNow();
        Assert.True(Ferries(x).Count == 0, $"from his own: nothing ({Said(x)})");
        Scene y = Make();
        y.Tree.Set(y.Tree.NodeOfBase(y.To.id), Automation.Manual);
        y.Tree.Sync(y.Sim.State);
        y.Sim.AI.CommandNow();
        Assert.True(!FerryTo(y, y.S, y.To), $"to his own: not there ({Said(y)})");
    });

    // Never across fleets: every field of another fleet that the rule's figures would take from R put on Automatic and given fuel, its own
    // forward field his (direct control): no move to any of them. (Printed: how many such fields there were.)
    public static void NeverAcrossFleets() => Run(() =>
    {
        Scene x = Make();
        CampaignState state = x.Sim.State;
        List<GeoPoint> his = state.Definition.bases.Where(b => state.OwnerOf(b.id) is string o && o != Blue).Select(b => state.Position(b)).ToList();
        double Front(BaseDefinition b) => his.Min(p => GeoPoint.DistanceNm(p, state.Position(b)));
        double range = FighterRange(x.Sim, x.Unit, out _);
        List<BaseDefinition> foreign = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == Blue && b != x.From
                                                                         && x.Tree.FleetOf(x.Tree.NodeOfBase(b.id))?.FleetId is string f && f != x.Fleet
                                                                         && Front(b) <= range / 3 && Front(b) <= Front(x.From) - Commander.ForwardGainNm
                                                                         && GeoPoint.DistanceNm(state.Position(b), state.Position(x.From)) <= range * 0.9).ToList();
        foreach (BaseDefinition b in foreign)
        {
            x.Tree.Set(x.Tree.NodeOfBase(b.id), Automation.Automatic);
            state.StockOf(b.id).JetFuelT = Math.Max(state.StockOf(b.id).JetFuelT, 1000);
        }
        x.Tree.Set(x.Tree.NodeOfBase(x.To.id), Automation.Manual);
        x.Tree.Sync(state);
        x.Sim.AI.CommandNow();
        Console.WriteLine($"ACROSS: {foreign.Count} field(s) of other fleets in the rule's figures from {x.From.name}: {string.Join(", ", foreign.Select(b => b.name))}; {Said(x)}");
        Assert.True(!foreign.Any(b => FerryTo(x, x.S, b)), $"none of another fleet's ({Said(x)})");
        // (East Asia has none such: the forward field's sector given to another fleet in the campaign's sector table (SectorDefinition.Fleets,
        // what CommandTree.Sync builds the tree from; put back after), on Automatic: not to it. Its proof is the same scene with the sector in its
        // own fleet: AFighterSquadronMovesForwardWithTheLine.)
        Scene y = Make();
        CommandNode sector = y.Tree.SectorOf(y.Tree.NodeOfBase(y.To.id));
        Assert.True(sector != null && y.Tree.SectorOf(y.Tree.NodeOfBase(y.From.id)) != sector, $"(R and D in two sectors: {sector?.Commander})");
        SectorDefinition def = y.Sim.State.Definition.sectors.First(s => s.id == sector.SectorId);
        string was = def.FleetOf(Blue), other = y.Sim.State.Definition.fleets.First(f => f.side == Blue && f.id != y.Fleet).id;
        def.Fleets[Blue] = other;
        try
        {
            y.Tree.Sync(y.Sim.State);
            y.Sim.AI.CommandNow();
            string after = y.Tree.FleetOf(y.Tree.NodeOfBase(y.To.id))?.FleetId;
            Console.WriteLine($"ACROSS moved: {sector.Commander} to {other} (after the round D's fleet {after}, R's {y.Tree.FleetOf(y.Tree.NodeOfBase(y.From.id))?.FleetId}); {Said(y)}");
            Assert.True(after == other, $"(the sector under the other fleet: {after})");
            Assert.True(!FerryTo(y, y.S, y.To), $"not to another fleet's field ({Said(y)})");
        }
        finally
        {
            def.Fleets[Blue] = was;
        }
    });

    // One move a look, one look per 6 h: two such squadrons at R: one moves; half an hour on, no look; 6 h on, the other moves.
    public static void OneMoveALookOneLookIn6Hours() => Run(() =>
    {
        Scene x = Make();
        Squadron twin = x.Sim.State.Squadrons.First(s => s.SideId == Blue && s != x.S && s.Airframes.Count > 0 && s.AirliftOf == null && s.DetachedFromHullId == 0);
        twin.BaseId = x.From.id;
        foreach (Airframe a in twin.Airframes)
        {
            a.UnitIni = x.Unit;
            a.Status = AirframeStatus.Ready;
            a.Until = default;
        }
        Logistics.AddAircraftStores(x.Sim.State.StockOf(x.From.id), x.Sim.Catalog, x.Sim.Catalog.Aircraft(x.Unit), twin.Airframes.Count);
        Commander c = x.Sim.AI.PlayerCommander;
        int looks = c.ForwardLooks;
        x.Sim.AI.CommandNow();
        int first = Ferries(x).Count, looked = c.ForwardLooks - looks;
        x.Sim.State.Now = x.Sim.State.Now.AddMinutes(30);
        x.Sim.AI.CommandNow();
        int second = Ferries(x).Count, lookedAgain = c.ForwardLooks - looks;
        x.Sim.State.Now = x.Sim.State.Now.AddHours(Commander.ReorganiseHours);
        x.Sim.AI.CommandNow();
        int third = Ferries(x).Select(t => t.SquadronId).Distinct().Count(id => id == x.S.Id || id == twin.Id);
        Console.WriteLine($"ONEALOOK: {first} ferry after the first look ({looked} look), {second} half an hour on ({lookedAgain} looks), squadrons moved after 6 h: {third}; {Said(x)}");
        Assert.True(first == 1 && looked == 1 && second == 1 && lookedAgain == 1 && third == 2, "one a look, a look per 6 h");
    });

    // A save between the ferry's launch and its landing: read back, it lands at the forward field and is based there; no second line.
    public static void SaveAndLoadInTheMiddleOfAMove() => Run(() =>
    {
        Scene x = Make();
        x.Sim.AI.CommandNow();
        for (int i = 0; i < 12 && !x.Sim.State.Flights.Any(f => f.SquadronId == x.S.Id); i++)
            x.Sim.Advance(x.Sim.State.Now.AddMinutes(10));
        Assert.True(x.Sim.State.Flights.Any(f => f.SquadronId == x.S.Id), $"(in the air: {Said(x)})");
        var header = new CampaignSave.Header { CampaignId = x.Sim.State.Definition.Id, CampaignName = x.Sim.State.Definition.name, Name = "B5", PlayerSideId = Blue, CampaignTime = x.Sim.State.Now };
        string saved = CampaignSave.Write(x.Sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, x.Sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"read ({refused})");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), x.Sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        Assert.True(again.State.Command.Memory.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Ferry && t.SquadronId == x.S.Id), "its ferry read back");
        for (int i = 0; i < 6 * 12 && again.State.Flights.Any(f => f.SquadronId == x.S.Id); i++)
        {
            again.State.PendingEngagement = null;
            again.Advance(again.State.Now.AddMinutes(10));
        }
        int there = again.State.Squadrons.Where(s => s.BaseId == x.To.id && s.SideId == Blue).Sum(s => s.Airframes.Count(a => a.UnitIni == x.Unit));
        int lines = again.State.Messages.Count(m => m.SideId == Blue && m.Text.Contains(" moves from "));
        Assert.True(there > 0 && lines == 1, $"landed at {x.To.name} after the load ({there}), the line once ({lines})");
    });
}

// (B5) The measurement on the real maps, apart so that the filter "AlliedAirBasingTests" leaves this slow run out.
internal static class AlliedAirBasingMeasureTests
{
    // THE MEASUREMENT (printed, no bound): East Asia 1985 for blue, Pacific 1985 Red Tide for red, Hold the Gap for blue, as
    // AlliedBaseMeasureTests runs them (the fog on, the enemy awake, every fleet, sector, task force and base of his side on Automatic, three
    // days of the full loop): each squadron his commanders moved (when, which, from where to where), and every field of his side's fighters at
    // the start and the end (so that an emptied forward field that stays empty shows). (Slow. Filter: AlliedAirBasingMeasureTests.)
    public static void MeasureForwardBasingOnTheRealMaps()
    {
        // (Shipped off: on for this measurement.)
        Commander.AlliedForwardBasing = true;
        try
        {
            Measure();
        }
        finally
        {
            Commander.AlliedForwardBasing = false;
        }
    }

    private static void Measure()
    {
        var output = new List<string>();
        foreach (var (id, side) in new[] { ("east_asia_1985", "blue"), ("pacific_1985_red_tide", "red"), ("atlantic_1972_hold_the_gap", "blue") })
        {
            CampaignSim sim = AlliedBaseMeasureTests.RealStart(id, side);
            CampaignState state = sim.State;
            IUnitCatalog catalog = sim.Catalog;
            bool Fighter(string unit) => catalog.Aircraft(unit) is AircraftSpec spec && AirRoles.Pick(spec.LoadoutsIn(state.Now.Year), AirRole.AirSuperiority, catalog) != null
                                         && !spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase));
            Dictionary<string, (int Fighters, int All)> Fields() => state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == side)
                .ToDictionary(b => b.id, b => (state.Squadrons.Where(s => s.BaseId == b.id && s.SideId == side).Sum(s => s.Airframes.Count(a => Fighter(a.UnitIni))),
                                               state.Squadrons.Where(s => s.BaseId == b.id && s.SideId == side).Sum(s => s.Airframes.Count)));
            Dictionary<string, (int Fighters, int All)> start = Fields();
            DateTime t0 = state.Now, until = t0.AddDays(3);
            var seen = new HashSet<int>();
            var moves = new List<string>();
            int lines = 0, from = state.Messages.Count;
            while (state.Now < until)
            {
                sim.Advance(state.Now.AddMinutes(30));
                if (state.PendingEngagement != null)
                    TestWorld.Pass(sim);
                foreach (AirMissionTask t in state.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Ferry) ?? Enumerable.Empty<AirMissionTask>())
                    if (seen.Add(t.Id) && state.Squadron(t.SquadronId) is Squadron s)
                    {
                        BaseDefinition to = state.Definition.bases.OrderBy(b => GeoPoint.DistanceNm(state.Position(b), t.Point)).First();
                        moves.Add($"{(state.Now - t0).TotalHours,5:0.0} h  {s.Name} ({t.Count} x {t.UnitIni}) {state.Base(s.BaseId)?.name} -> {to.name} "
                                  + $"({GeoPoint.DistanceNm(state.Position(state.Base(s.BaseId)), state.Position(to)):0} nm)");
                    }
            }
            lines = state.Messages.Skip(from).Count(m => m.SideId == side && m.Text.Contains(" moves from "));
            Dictionary<string, (int Fighters, int All)> end = Fields();
            output.Add($"== {id} ({side}): {moves.Count} squadron moves in 3 days, {lines} move lines said ==");
            output.AddRange(moves.Select(m => "  " + m));
            output.Add("  Every field of his side: fighters (all aircraft) at the start -> at the end");
            foreach (string b in start.Keys.Union(end.Keys).OrderBy(k => state.Base(k)?.name, StringComparer.Ordinal))
            {
                var s0 = start.TryGetValue(b, out var a) ? a : (0, 0);
                var s1 = end.TryGetValue(b, out var e) ? e : (0, 0);
                string mark = s0.Item1 > 0 && s1.Item1 == 0 ? "  <- emptied of fighters" : s0.Item1 == 0 && s1.Item1 > 0 ? "  <- fighters came" : "";
                output.Add($"    {state.Base(b)?.name,-28} {s0.Item1,3} ({s0.Item2,3}) -> {s1.Item1,3} ({s1.Item2,3}){mark}");
            }
        }
        foreach (string line in output)
            Console.WriteLine("    " + line);
    }
}
