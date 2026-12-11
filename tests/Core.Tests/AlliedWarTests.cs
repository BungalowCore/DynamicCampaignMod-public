using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P9, packages A, B and C, "P9. The war around the player") The war around the player in
// Career below the theatre post (AI/AlliedWar), on a real Career start (East Asia 1985 as the mod ships it, the game's 1985 units, the start "Philippine
// Sea, east of Samar" taken as a US captain with its default ships: PHM Squadron 1), red taken over: the allied fleets' starting size by hull and
// airframe, their shortfall (capital ships never owed, his own command never counted), who is winning, the ship deliveries to a port (like for
// like, never above the starting size, never at sea, one Routine line, one group per kind, landing ships empty, never into his command or where his
// side knows of an attack), the pace by who is winning, the aircraft to a depot field, nothing in Theatre Commander or at the theatre post, a save
// replayed and an older save.
// (1.0.1: the friendly AI always keeps its starting forces, with no time constraints) Since: no pace by who is
// winning and no cap a delivery (every loss at the next plan), any safe allied port when none of the fleet's own takes it; still nothing in
// Theatre Commander or at the theatre post (Career allies only).
internal static class AlliedWarTests
{
    private const string Blue = "blue", Red = "red";
    private const string North = "7th_fleet_north", South = "7th_fleet_south";

    // The Career start taken; P9's first plan run (its starting size taken) unless `start` is false.
    private static CampaignSim World(bool start = true, Difficulty difficulty = Difficulty.Normal)
    {
        CampaignSim sim = RhythmTests.EastAsia(difficulty, CampaignMode.Career);
        CampaignState state = sim.State;
        state.Command.Sync(state);
        CampaignDefinition d = state.Definition;
        CareerStartDefinition samar = d.careerStarts.Start("pac_us_samar");
        Assert.True(CareerStarts.Apply(sim, samar, "US", CareerStarts.DefaultPick(d, sim.Catalog, samar, "US", state)) == null, "(the Career start taken)");
        state.Command.Sync(state);
        Assert.True(AlliedWar.On(state), "(P9 runs: Career, a captain's post, red taken over)");
        if (start)
            sim.AI.AlliedWar.Run();
        return sim;
    }

    private static AlliedWarState W(CampaignSim sim) => sim.State.Command.Allied;

    private static AlliedFleetRow Row(CampaignSim sim, string fleet) => W(sim).Fleets[fleet];

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static TaskForce His(CampaignSim sim) => sim.State.TaskForces.First(t => t.Id == sim.State.Command.PlayerNode.MoverId);

    private static bool Exists(CampaignSim sim, int hullId) => sim.State.TaskForces.Any(t => t.Ships.Any(h => h.Id == hullId));

    private static int Short(CampaignSim sim, string fleet) => W(sim).Fleets.TryGetValue(fleet, out AlliedFleetRow row) ? row.Ships.Count(u => !u.Inside && !Exists(sim, u.Id)) : 0;

    // The fleet whose sector a port (or a group) is in now.
    private static string FleetAt(CampaignSim sim, string baseId)
    {
        CommandTree tree = sim.State.Command;
        return tree.FleetOf(tree.SectorAt(sim.State, sim.State.Position(sim.State.Base(baseId))))?.FleetId;
    }

    private static string FleetOfGroup(CampaignSim sim, TaskForce t)
    {
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        return tree.FleetOf(tree.NodeOf(t.Id))?.FleetId;
    }

    // Each fleet's allied ships now (outside his post, no convoys), by fleet.
    private static Dictionary<string, int> AlliedByFleet(CampaignSim sim)
    {
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        return sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode n && !tree.Inside(n) && tree.FleetOf(n) != null)
            .GroupBy(t => tree.FleetOf(tree.NodeOf(t.Id)).FleetId).ToDictionary(g => g.Key, g => g.Sum(t => t.Ships.Count));
    }

    // A plan `hours` later.
    private static void Plan(CampaignSim sim, double hours = CampaignAI.PlanEveryHours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.AI.AlliedWar.Run();
    }

    // (1.0.1: the friendly AI always keeps its starting forces, with no time constraints) The plan that makes a
    // loss good: the first plan after it (AlliedWar.AtOnce: no cadence any more; it was the plan at the fleet's delivery decided, days ahead).
    // Losses are now made before it (Sink, ShootDown, with no plan between) and whatever refuses a port set before it too.
    private static void ToDue(CampaignSim sim, string fleet) => Plan(sim);

    private static void ToAirDue(CampaignSim sim, string fleet) => Plan(sim);

    // `unit` of `group` sunk: gone from the map (its group with it when it was the last).
    private static Hull Sink(CampaignSim sim, string group, string unit)
    {
        TaskForce t = Group(sim, group);
        Hull hull = t.Ships.First(h => h.UnitIni == unit);
        t.Ships.Remove(hull);
        if (t.Ships.Count == 0)
            sim.State.TaskForces.Remove(t);
        sim.State.Command.Sync(sim.State);
        return hull;
    }

    private static List<SideMessage> Lines(CampaignSim sim) => sim.State.Messages.Where(m => m.Text.StartsWith("Reinforcements for")).ToList();

    private static List<TaskForce> NewGroups(CampaignSim sim, AlliedDelivery delivery) =>
        sim.State.TaskForces.Where(t => t.Ships.Any(h => delivery.HullIds.Contains(h.Id))).ToList();

    private static AlliedDelivery Last(CampaignSim sim) => W(sim).Delivered.LastOrDefault();

    // --- A: the measure -----------------------------------------------------------------------------------------------------------

    public static void TheShortfallIsWhatTheAlliesLostSinceTheTakeover()
    {
        CampaignSim sim = World();
        Assert.True(W(sim).StartAt == sim.State.Now && W(sim).Fleets.Keys.SequenceEqual(new[] { "3rd_fleet", North, South, "australian_fleet" }.OrderBy(k => k, StringComparer.Ordinal)),
                    $"the allied fleets' rows, taken now: {string.Join(",", W(sim).Fleets.Keys)}");
        Assert.True(W(sim).Fleets.Values.All(r => r.NextAt == default) && W(sim).Fleets.Keys.All(f => Short(sim, f) == 0), "nothing short at the start");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Assert.True(Short(sim, North) == 2 && W(sim).Fleets.Keys.Where(f => f != North).All(f => Short(sim, f) == 0), $"7th Fleet North 2 short: {Short(sim, North)}");
        // (1.0.1: its starting forces always kept, with no time constraints) Made good at the next plan, all of it, for
        // that fleet alone (it was a delivery decided 4 days ahead).
        Plan(sim);
        Assert.True(W(sim).Delivered.Count == 1 && Last(sim).FleetId == North && Last(sim).HullIds.Count == 2 && W(sim).Fleets.Keys.All(f => Short(sim, f) == 0)
                    && Row(sim, North).NextAt == default, $"the two Knoxes back at the next plan: {Last(sim)?.FleetId} {Last(sim)?.HullIds.Count}");
    }

    public static void ASunkCapitalShipIsNeverShort()
    {
        CampaignSim sim = World();
        Hull midway = Group(sim, "CVBG Midway").Ships.First(h => h.UnitIni == "usn_cv_kitty_hawk");
        Assert.True(W(sim).Fleets.Values.All(r => r.Ships.All(u => u.Id != midway.Id && u.Unit != "usn_cv_kitty_hawk" && u.Unit != "usn_lha_tarawa")), "no carrier in the starting size");
        Sink(sim, "CVBG Midway", "usn_cv_kitty_hawk");
        Plan(sim);
        Assert.True(Short(sim, North) == 0 && Row(sim, North).NextAt == default, "the carrier lost for good: nothing owed, nothing decided");
    }

    public static void HisOwnLossesAreNeverShort()
    {
        CampaignSim sim = World();
        TaskForce his = His(sim);
        var ids = his.Ships.Select(h => h.Id).ToList();
        Assert.True(W(sim).Fleets.Values.All(r => r.Ships.All(u => !ids.Contains(u.Id))), "his ships are in no row");
        Sink(sim, his.Name, his.Ships[0].UnitIni);
        Plan(sim);
        Assert.True(W(sim).Fleets.Keys.All(f => Short(sim, f) == 0) && W(sim).Fleets.Values.All(r => r.NextAt == default), "his loss owes nothing");
    }

    public static void ALentShipCountsForNothing()
    {
        CampaignSim sim = World(start: false);
        TaskForce lent = sim.Shipyards.Lend("usn_ff_knox_84", "US", sim.State.Base("yokosuka"), 99);
        sim.State.Command.Sync(sim.State);
        sim.AI.AlliedWar.Run();
        Assert.True(W(sim).Fleets.Values.All(r => r.Ships.All(u => u.Id != lent.Ships[0].Id)), "a lent ship is in no row");
        sim.State.TaskForces.Remove(lent);
        Plan(sim);
        Assert.True(Short(sim, North) == 0, "her going owes nothing");
    }

    public static void NothingIsShortFromBeforeTheTakeover()
    {
        CampaignSim sim = World(start: false);
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        sim.AI.AlliedWar.Run();
        Assert.True(Short(sim, North) == 0 && Row(sim, North).Ships.Count(u => u.Unit == "usn_ff_knox_84") == 3, "a loss before the starting size owes nothing");
    }

    public static void AGroupMovedBetweenFleetsOpensNoRoom()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15");
        Assert.True(sim.State.Command.AssignToSector(sim.State, desron.Id, "central_pacific") == null, "(DESRON 15 to the 3rd Fleet)");
        Plan(sim);
        Assert.True(W(sim).Fleets.Keys.All(f => Short(sim, f) == 0) && Row(sim, North).NextAt == default, "a group moved to another fleet is not lost");
    }

    public static void AFleetHeCommandsPartOfNeverGrowsAboveItsStart()
    {
        // (JMSDF Sasebo ships start beside the Midway, inside the Japan Pacific sector since) Escort Flotilla 2 put back in
        // port at Sasebo, outside his post, before the war's rows are taken: the loss outside his post this test needs.
        CampaignSim sim = World(start: false);
        TaskForce sasebo = Group(sim, "Escort Flotilla 2");
        sasebo.PortId = "sasebo";
        sasebo.Position = sim.State.Position(sim.State.Base("sasebo"));
        sasebo.Route.Clear();
        string saseboSector = sim.State.Command.SectorAt(sim.State, sasebo.Position)?.SectorId;
        Assert.True(saseboSector != null && saseboSector != "japan_pacific" && sim.State.Command.AssignToSector(sim.State, sasebo.Id, saseboSector) == null,
                    $"(Escort Flotilla 2 under Sasebo's sector, {saseboSector})");
        sim.State.Command.Sync(sim.State);
        sim.AI.AlliedWar.Run();
        CommandTree tree = sim.State.Command;
        int start = Row(sim, North).Ships.Count;
        int japanPacific = Row(sim, North).Ships.Count(u => u.Sector == "japan_pacific");
        Assert.True(Career.SetPlayerNode(sim.State, tree.SectorNode("japan_pacific"), tell: false) == null, "(his post: the Japan Pacific sector, Yokosuka in it)");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "Escort Flotilla 2", "jmsdf_dd_yamagumo");
        // (1.0.1:the loss is made good at the next plan, so what is owed is read from the delivery, and the fleets measured before it.)
        Dictionary<string, int> before = AlliedByFleet(sim);
        Plan(sim);
        Assert.True(Row(sim, North).Ships.Count == start && Row(sim, North).Ships.Count(u => u.Inside) == japanPacific
                    && Row(sim, North).Ships.Where(u => u.Inside).All(u => u.Sector == "japan_pacific"),
                    $"what came into his post is marked inside (kept, never owed while it is): {Row(sim, North).Ships.Count(u => u.Inside)} of {japanPacific}");
        AlliedDelivery d = Last(sim);
        Assert.True(d != null && d.HullIds.Count == 1 && Short(sim, North) == 0, $"only the loss outside his post is owed: {d?.HullIds.Count}");
        Assert.True(d != null && d.PortId != "yokosuka" && FleetAt(sim, d.PortId) == North && d.HullIds.Count == 1
                    && sim.State.TaskForces.First(t => t.Ships.Any(h => h.Id == d.HullIds[0])).Ships[0].UnitIni == "jmsdf_dd_yamagumo",
                    $"the Yamagumo back at another port of the 7th Fleet North's, not Yokosuka (his): {d?.PortId} ({(d != null ? FleetAt(sim, d.PortId) : null)})");
        // ADeliveryNeverJoinsHisCommand: its group is outside his post, under its own fleet.
        tree.Sync(sim.State);
        Assert.True(NewGroups(sim, d).All(t => !tree.Inside(tree.NodeOf(t.Id)) && FleetOfGroup(sim, t) == North), "the delivered group is not his, and sails for its own fleet");
        Dictionary<string, int> after = AlliedByFleet(sim);
        Assert.True(after.All(f => f.Key == North ? f.Value == before[North] + 1 : before.TryGetValue(f.Key, out int n) && f.Value == n),
                    $"only the 7th Fleet North grew, by its one loss: {string.Join(", ", after.Select(f => $"{f.Key} {(before.TryGetValue(f.Key, out int b) ? b : 0)}->{f.Value}"))}");
        Assert.True(Row(sim, North).Ships.Count == start && Short(sim, North) == 0, "never above the start");
    }

    // A delivery stays with the fleet it is for: its fleet base refused, never another fleet's port (Pearl Harbor is the 3rd
    // Fleet's), so no other fleet grows above its start and this one is not left short for good.
    public static void ADeliveryStaysWithItsFleet()
    {
        CampaignSim sim = World();
        Dictionary<string, int> start = AlliedByFleet(sim);
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        // (1.0.1:the loss is made good at the next plan, so Yokosuka is refused before it.)
        sim.State.Command.SectorNode("japan_pacific").Reinforce = false;
        Dictionary<string, int> before = AlliedByFleet(sim);
        ToDue(sim, North);
        AlliedDelivery d = Last(sim);
        Assert.True(d == null || d.PortId != "pearl_harbor" && FleetAt(sim, d.PortId) == North,
                    $"Yokosuka refused: another port of its own, or none today, never Pearl Harbor: {d?.PortId} ({(d != null ? FleetAt(sim, d.PortId) : null)})");
        Dictionary<string, int> after = AlliedByFleet(sim);
        foreach (var f in after)
            Assert.True(start.TryGetValue(f.Key, out int n) && f.Value <= n, $"{f.Key} {f.Value} above its start {(start.TryGetValue(f.Key, out int s) ? s : 0)}");
        Assert.True(after.Where(f => f.Key != North).All(f => before.TryGetValue(f.Key, out int n) && f.Value == n), "no other fleet changed");
        // (East Asia at the start: the 7th Fleet North holds Yokosuka, Sasebo, Kure, Maizuru and Ominato, the nearest to Yokosuka Maizuru; the
        // 7th Fleet South only Apra Harbor, whose ships wait while it is refused.)
        Assert.True(d?.PortId == "maizuru", $"the nearest port of its own: {d?.PortId}");
    }

    // (1.0.1) A replacement made in another fleet's port sails for a port of its own fleet at once and
    // is under way toward it a few hours on, its new sector on Defend (its commander's: a Defend keeps groups in port) or not.
    public static void AReplacementElsewhereSailsHome()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        foreach (CommandNode s in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.FleetOf(n)?.FleetId == North))
        {
            s.Reinforce = false;
            s.Steering.Stance = Stance.Defend;
            if (!s.SetByCommander.Contains(CommandRules.StanceKey))
                s.SetByCommander.Add(CommandRules.StanceKey);
        }
        Plan(sim);
        AlliedDelivery d = Last(sim);
        TaskForce group = NewGroups(sim, d).Single();
        Assert.True(FleetAt(sim, d.PortId) != North && group.Mission?.Kind == MissionKind.ReturnToPort && FleetAt(sim, group.Mission.BaseId) == North,
                    $"made at {d.PortId}, sailing for {group.Mission?.BaseId} ({group.Mission?.Kind})");
        GeoPoint home = sim.State.Position(sim.State.Base(group.Mission.BaseId));
        double was = GeoPoint.DistanceNm(group.Position, home);
        sim.Advance(sim.State.Now.AddHours(6));
        Assert.True(sim.State.TaskForces.Contains(group) && group.AtSea && GeoPoint.DistanceNm(group.Position, home) < was - 20 && FleetOfGroup(sim, group) == North,
                    $"under way home 6 h on: {was:0} nm to {GeoPoint.DistanceNm(group.Position, home):0} nm, at sea {group.AtSea}");
    }

    // ((1.0.1: never strand it) The same delivery, its sailing refused twice (the sea outside, as Orders.Sortie says it):
    // left in port with no mission, kept to try again, logged once a reason; the next plan that can sends it home, and it is no longer kept.)
    public static void AReplacementRefusedToSailTriesAgainNextPlan()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        foreach (CommandNode s in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.FleetOf(n)?.FleetId == North))
            s.Reinforce = false;
        Func<TaskForce, BaseDefinition, string> sail = sim.AI.AlliedWar.SailHome;
        int refusals = 2;
        sim.AI.AlliedWar.SailHome = (g, p) => refusals-- > 0 ? "The sea outside is too high for its patrol craft." : sail(g, p);
        var logged = new List<string>();
        Action<string> was = AlliedWar.Refused;
        AlliedWar.Refused = logged.Add;
        try
        {
            Plan(sim);
            AlliedDelivery d = Last(sim);
            TaskForce group = NewGroups(sim, d).Single();
            Assert.True(!group.AtSea && group.Mission == null && W(sim).SailingHome.Single().GroupId == group.Id && logged.Count == 1
                        && logged[0].Contains("can't sail for the") && logged[0].Contains("(The sea outside is too high for its patrol craft); tried again each plan."),
                        $"refused: in port, kept, logged ({string.Join(" / ", logged)})");
            Plan(sim);
            Assert.True(!group.AtSea && W(sim).SailingHome.Count == 1 && logged.Count == 1, "refused again for the same reason: kept, not logged twice");
            Plan(sim);
            Assert.True(group.AtSea && group.Mission?.Kind == MissionKind.ReturnToPort && FleetAt(sim, group.Mission.BaseId) == North && W(sim).SailingHome.Count == 0,
                        $"the next plan sends it home: {group.Mission?.Kind} to {group.Mission?.BaseId}, kept {W(sim).SailingHome.Count}");
        }
        finally
        {
            AlliedWar.Refused = was;
        }
    }

    // (A delivery waiting to sail home is saved: reloaded, its entry as it was (group, fleet, sector, the reason), and the next plan of the
    // reloaded game sends it home and forgets it.)
    public static void AWaitingDeliverySurvivesASave()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        foreach (CommandNode s in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.FleetOf(n)?.FleetId == North))
            s.Reinforce = false;
        sim.AI.AlliedWar.SailHome = (g, p) => "The sea outside is too high for its patrol craft.";
        Action<string> was = AlliedWar.Refused;
        AlliedWar.Refused = _ => { };
        try
        {
            Plan(sim);
            AlliedSailHome waiting = W(sim).SailingHome.Single();
            CampaignSim again = Reload(sim);
            AlliedSailHome back = W(again).SailingHome.SingleOrDefault();
            Assert.True(back != null && back.GroupId == waiting.GroupId && back.FleetId == North && back.Sector == waiting.Sector && back.Refused == waiting.Refused,
                        $"saved: {back?.GroupId}/{waiting.GroupId} {back?.FleetId} {back?.Sector} {back?.Refused}");
            Plan(again);
            TaskForce group = again.State.TaskForces.Single(t => t.Id == waiting.GroupId);
            Assert.True(W(again).SailingHome.Count == 0 && group.AtSea && group.Mission?.Kind == MissionKind.ReturnToPort && FleetAt(again, group.Mission.BaseId) == North,
                        $"the reloaded game sends it home: {group.Mission?.Kind} to {group.Mission?.BaseId}");
        }
        finally
        {
            AlliedWar.Refused = was;
        }
    }

    // ((1.0.1) The port a delivery sails home to: never one in his command; the fleet base under attack (a battle his side
    // fought beside it) passed over for a safe port of its home sector if there is one, else still the fleet base.)
    public static void HomeIsASafePortOutsideHisCommand()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        foreach (FleetDefinition fleet in sim.State.Definition.fleets)
            foreach (CommandNode sector in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.FleetOf(n)?.FleetId == fleet.id))
                if (sim.AI.AlliedWar.HomePort(tree, fleet, sector.SectorId, sim.State.Position(sim.State.Base(fleet.@base) ?? sim.State.Definition.bases[0])) is BaseDefinition port)
                    Assert.True(!Career.CommandsBase(sim.State, port.id) && !(tree.SectorAt(sim.State, sim.State.Position(port)) is CommandNode s && tree.Inside(s)) && sim.State.OwnerOf(port.id) == Blue,
                                $"{fleet.id} {sector.SectorId}: {port.id} outside his command");
        FleetDefinition north = sim.State.Definition.fleets.Single(f => f.id == North);
        BaseDefinition fleetBase = sim.State.Base(north.@base);
        string home = tree.SectorAt(sim.State, sim.State.Position(fleetBase)).SectorId;
        Assert.True(sim.AI.AlliedWar.HomePort(tree, north, home, sim.State.Position(fleetBase)) == fleetBase, "(the fleet base, safe)");
        List<BaseDefinition> others = sim.State.Definition.bases.Where(b => b != fleetBase && b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Blue
                                                                           && tree.SectorAt(sim.State, sim.State.Position(b))?.SectorId == home).ToList();
        W(sim).Battles.Add(new AlliedBattle { At = sim.State.Now, Point = sim.State.Position(fleetBase) });
        BaseDefinition chosen = sim.AI.AlliedWar.HomePort(tree, north, home, sim.State.Position(fleetBase));
        bool anySafe = others.Any(b => !sim.AI.AlliedWar.UnderAttack(b));
        Assert.True(anySafe ? chosen != fleetBase && others.Contains(chosen) && !sim.AI.AlliedWar.UnderAttack(chosen) : chosen == fleetBase,
                    $"the fleet base {fleetBase.id} under attack: {chosen?.id} ({others.Count} others in {home}, a safe one: {anySafe})");
    }

    // (1.0.1: more allied task forces spawn in any allied port) With no port of its own taking it, the nearest safe
    // allied port does: the loss made good all the same, his side never above its starting size. (The group
    // stays its own fleet's: under a sector of the 7th Fleet North, never growing the port's fleet; every fleet back at its start.)
    public static void WithNoPortOfItsOwnAnotherAlliedPortTakesIt()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        int rows = W(sim).Fleets.Values.Sum(r => r.Ships.Count);
        int side = AlliedByFleet(sim).Values.Sum();
        Dictionary<string, int> start = AlliedByFleet(sim);
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        foreach (CommandNode s in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.FleetOf(n)?.FleetId == North))
            s.Reinforce = false;
        Plan(sim);
        AlliedDelivery d = Last(sim);
        Assert.True(d != null && d.FleetId == North && d.HullIds.Count == 1 && FleetAt(sim, d.PortId) != North && sim.State.OwnerOf(d.PortId) == Blue
                    && !tree.Inside(tree.SectorAt(sim.State, sim.State.Position(sim.State.Base(d.PortId)))),
                    $"another allied port, outside his post: {d?.PortId} ({(d != null ? FleetAt(sim, d.PortId) : null)})");
        Assert.True(Short(sim, North) == 0 && W(sim).Fleets.Values.Sum(r => r.Ships.Count) == rows && AlliedByFleet(sim).Values.Sum() == side,
                    "made good, the side at its starting size");
        Dictionary<string, int> after = AlliedByFleet(sim);
        Assert.True(NewGroups(sim, d).All(t => FleetOfGroup(sim, t) == North) && after.All(f => start.TryGetValue(f.Key, out int n) && f.Value == n),
                    $"under its own fleet, every fleet at its start: {string.Join(", ", after.Select(f => $"{f.Key} {(start.TryGetValue(f.Key, out int s) ? s : 0)}->{f.Value}"))}");
        AlliedWar.AnyPortAfterOwn = false;
        try
        {
            CampaignSim old = World();
            Sink(old, "DESRON 15", "usn_ff_knox_84");
            foreach (CommandNode s in old.State.Command.Nodes.Where(n => n.Level == CommandLevel.Sector && old.State.Command.FleetOf(n)?.FleetId == North))
                s.Reinforce = false;
            Plan(old);
            Assert.True(W(old).Delivered.Count == 0 && Short(old, North) == 1, "(the 1.0 rule: its own ports only, so none today)");
        }
        finally
        {
            AlliedWar.AnyPortAfterOwn = true;
        }
    }

    // A ship handed to his command for a while and back is owed to her fleet again once she is lost outside it.
    public static void AShipBackFromHisCommandIsOwedAgain()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode post = tree.PlayerNode;
        Hull knox = Group(sim, "DESRON 15").Ships.First(h => h.UnitIni == "usn_ff_knox_84");
        Assert.True(Career.SetPlayerNode(sim.State, tree.SectorNode("japan_pacific"), tell: false) == null, "(DESRON 15 in his post for a while)");
        Plan(sim);
        Assert.True(Row(sim, North).Ships.Single(u => u.Id == knox.Id).Inside, "inside his post: never owed while she is");
        Assert.True(Career.SetPlayerNode(sim.State, post, tell: false) == null, "(back to his task force: DESRON 15 outside again)");
        Plan(sim);
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Plan(sim);
        // (1.0.1:owed is made good at the next plan, so the delivery shows it.)
        Assert.True(Last(sim)?.FleetId == North && Last(sim).HullIds.Count == 1, $"lost outside his post after coming back: owed to the 7th Fleet North again, and made good: {Last(sim)?.HullIds.Count}");
    }

    // A fleet he commanded and then left (a relief, a new post) is allied again: its starting size taken again, as it is
    // then, so its losses after that come back.
    public static void AFleetHeLeavesIsTakenAgain()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode post = tree.PlayerNode;
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Assert.True(Career.SetPlayerNode(sim.State, tree.FleetNode(North), tell: false) == null, "(his post: the 7th Fleet North)");
        Plan(sim);
        Assert.True(!W(sim).Fleets.ContainsKey(North) && W(sim).Dropped.Contains(North), "inside his post: the fleet's row dropped, noted");
        Assert.True(Career.SetPlayerNode(sim.State, post, tell: false) == null, "(relieved: back to a task force outside it)");
        Plan(sim);
        Assert.True(W(sim).Fleets.ContainsKey(North) && !W(sim).Dropped.Contains(North) && Short(sim, North) == 0,
                    "outside again: its starting size taken again, nothing owed from before");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Plan(sim);
        // (1.0.1:owed is made good at the next plan, so the delivery shows it.)
        Assert.True(Last(sim)?.FleetId == North && Last(sim).HullIds.Count == 1, $"a loss after that is owed, and made good: {Last(sim)?.HullIds.Count}");
    }

    public static void TheBrakeWorksBothWaysInEastAsia()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Assert.True(AlliedWar.Lead(state) == 0, "even at the start (East Asia's gap of 136 excused)");
        WarWill.TestSet(state, Blue, WarWill.StartOf(state, Blue) + 20);
        Assert.True(AlliedWar.Lead(state) == 1 && !WarWill.Behind(state, Red), "a swing of 20 to blue: his side ahead (which WarWill.Behind does not see)");
        WarWill.TestSet(state, Blue, WarWill.StartOf(state, Blue) - 20);
        Assert.True(AlliedWar.Lead(state) == -1, "20 the other way: behind");
        WarWill.TestSet(state, Blue, WarWill.StartOf(state, Blue) - 10);
        Assert.True(AlliedWar.Lead(state) == 0, "10: even");
    }

    // (1.0.1: free replacements for Career allies only) Nothing in Theatre Commander, as in 1.0 (for a while in 1.0.1's
    // work the fleets on Automatic were made good there: reverted). Losses there come back only by his own purchases.
    public static void NothingRunsInTheatreCommander()
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.TheatreCommander);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        Assert.True(!AlliedWar.On(sim.State) && AlliedWar.BrakeFactor(sim.State) == 1, "off in Theatre Commander");
        // (Its fleets on Automatic too: still nothing.)
        tree.Set(tree.FleetNode(North), Automation.Automatic);
        tree.Sync(sim.State);
        sim.AI.AlliedWar.Run();
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        sim.State.Now = sim.State.Now.AddDays(10);
        sim.AI.AlliedWar.Run();
        Assert.True(sim.State.Command.Allied == null && Lines(sim).Count == 0, "nothing kept, nothing delivered");
        // The mode alone decides it: a Career tree with a post, its campaign played as Theatre Commander, runs nothing either.
        CampaignSim career = World(start: false);
        career.State.Mode = CampaignMode.TheatreCommander;
        Assert.True(career.State.Command.HasPost && !AlliedWar.On(career.State), "Theatre Commander: off even with a post in the tree");
        career.AI.AlliedWar.Run();
        Assert.True(career.State.Command.Allied == null, "nothing kept");
    }

    // (1.0.1: Career allies only) Nothing at the theatre post, as in 1.0, its fleets on Automatic too. (A loss is
    // made good at the next plan since 1.0.1, so the post is taken before the loss.)
    public static void NothingRunsAtTheTheatrePost()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Assert.True(Career.SetPlayerNode(sim.State, tree.Root, tell: false) == null && !AlliedWar.On(sim.State), "(the theatre post: P9 off)");
        tree.Set(tree.FleetNode(North), Automation.Automatic);
        tree.Sync(sim.State);
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        int groups = sim.State.TaskForces.Count;
        Plan(sim);
        Plan(sim, 24 * 5);
        Assert.True(sim.State.TaskForces.Count == groups && Lines(sim).Count == 0 && W(sim).Delivered.Count == 0, "no delivery at the theatre post");
    }

    // (1.0.4: the allied campaign buys tonnage back, +5 % every 6 h to
    // 100 %, free) In Career below the theatre post he may not buy merchant tonnage and nobody did. Now his side's theatre commander charters
    // 5 % of what the lanes need every 6 hours while the fleet is short, free, never past the need, told once a day at most; nothing with the
    // rule off, nothing at the theatre post (he buys there himself).
    public static void TheTheatreCommanderChartersMerchantTonnage()
    {
        CampaignSim sim = World(start: false);
        LaneFlow flow = sim.Flow;
        double need = flow.NeedOf(Blue), before = flow.TonnageOf(Blue);
        int points = sim.State.PointsOf(Blue);
        int Told() => sim.State.Messages.Count(m => m.Text.StartsWith("The theatre commander chartered merchant tonnage"));
        Assert.True(need > 0 && before < 0.8 * need, $"(blue's merchant fleet short at the start: {flow.PoolShareOf(Blue):P0})");
        Assert.True(Career.SideWideRefused(sim.State) != null, "(he may not buy it himself)");
        AlliedWar.AlliedTonnage = false;
        try
        {
            sim.AI.AlliedWar.Run();
            Plan(sim, 24);
        }
        finally
        {
            AlliedWar.AlliedTonnage = true;
        }
        Assert.True(Math.Abs(flow.TonnageOf(Blue) - before) < 1e-6 && Told() == 0, "the rule off: nobody charters");
        // (The need is the hour's own: it moves a little with the day, so each charter is measured against the need at its plan.)
        Plan(sim);
        double first = flow.TonnageOf(Blue);
        Assert.True(Math.Abs(first - before - LaneFlow.BuyShare * flow.NeedOf(Blue)) < 1e-6 && sim.State.PointsOf(Blue) == points && Told() == 1,
            $"5 % of the need at the next plan, free, told ({(first - before) / flow.NeedOf(Blue):P2}, {sim.State.PointsOf(Blue) - points} points, {Told()} told)");
        Plan(sim, AlliedWar.TonnageEveryHours - CampaignAI.PlanEveryHours);
        Assert.True(Math.Abs(flow.TonnageOf(Blue) - first) < 1e-6, "not again within 6 hours");
        Plan(sim);
        Assert.True(Math.Abs(flow.TonnageOf(Blue) - first - LaneFlow.BuyShare * flow.NeedOf(Blue)) < 1e-6 && Told() == 1, "again after 6 hours, not told twice in a day");
        DateTime from = sim.State.Now;
        for (int i = 0; i < 40; i++)
            Plan(sim, AlliedWar.TonnageEveryHours);
        Assert.True(Math.Abs(flow.TonnageOf(Blue) - flow.NeedOf(Blue)) < 1e-3 * need, $"up to what the lanes need and never past it ({flow.PoolShareOf(Blue):P1})");
        Assert.True(Told() >= 2 && Told() <= 2 + (sim.State.Now - from).TotalHours / AlliedWar.TonnageToldEveryHours, $"told once a day at most ({Told()})");
        Assert.True(sim.State.PointsOf(Blue) == points, "never a point of his");
        // (At the theatre post he buys himself: nothing chartered for him.)
        flow.SinkTonnage(Blue, 0.3 * need);
        double sunk = flow.TonnageOf(Blue);
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.Root, tell: false) == null && !AlliedWar.On(sim.State), "(the theatre post)");
        Plan(sim, 24);
        Assert.True(Math.Abs(flow.TonnageOf(Blue) - sunk) < 1e-6, "nothing at the theatre post");
    }

    public static void AllyMeasureRunsFromTheCommandersRound()
    {
        CampaignSim sim = World(start: false);
        Assert.True(sim.State.Command.Allied == null, "(not yet)");
        sim.AI.UpdateCommand();
        Assert.True(W(sim) != null && W(sim).StartAt == sim.State.Now, "the commanders' round runs it");
        // (Its place before the round's early return cannot be told apart in Career: every node outside his post is Automatic there
        // (CommandTree.Effective), so a commander always runs. The test fails with the call taken out of UpdateCommand.)
    }

    // --- B: ship deliveries ------------------------------------------------------------------------------------------------------

    public static void AlliedLossesComeBackInAPortWithAMessage()
    {
        CampaignSim sim = World();
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        // (1.0.1:"with no time constraints": at the next plan; it was "nothing before its time", 4 days.)
        sim.State.Now = sim.State.Now.AddMinutes(10);
        sim.AI.AlliedWar.Run();
        Assert.True(Lines(sim).Count == 0 && W(sim).Delivered.Count == 0, "nothing between plans");
        ToDue(sim, North);
        AlliedDelivery d = Last(sim);
        List<TaskForce> came = NewGroups(sim, d);
        Assert.True(d.PortId == "yokosuka" && came.Count == 1 && came[0].PortId == "yokosuka" && !came[0].AtSea
                    && came[0].Ships.Count == 2 && came[0].Ships.All(h => h.UnitIni == "usn_ff_knox_84" && h.LoanedFor == 0),
                    $"two Knoxes in one group in Yokosuka: {d.PortId}, {came.Count} groups");
        List<SideMessage> lines = Lines(sim);
        Assert.True(lines.Count == 1 && lines[0].Text == "Reinforcements for the 7th Fleet North have arrived at Yokosuka: 2 ships."
                    && lines[0].Kind == MessageKind.Fleet && lines[0].Level == MessageLevel.Routine && lines[0].Stop == FastForwardStop.None,
                    $"the approved line once, Routine, no stop: {string.Join(" | ", lines.Select(l => $"{l.Text} {l.Kind} {l.Level} {l.Stop}"))}");
        sim.State.Command.Sync(sim.State);
        Assert.True(sim.State.Command.SectorOf(sim.State.Command.NodeOf(came[0].Id))?.SectorId == "japan_pacific", "under its port's sector");
        Assert.True(Short(sim, North) == 0 && Row(sim, North).NextAt == default, "nothing owed now");
        Plan(sim, 24 * 10);
        Assert.True(Lines(sim).Count == 1, "told once");
    }

    // Like for like: the port's supply targets stay as they were (the lost ship's share was never taken off them), so
    // a port that loses and regains ships does not ask its lanes for ever more.
    public static void ADeliveryLeavesThePortsSupplyTargets()
    {
        CampaignSim sim = World();
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        // (1.0.1:the target read before the next plan, which makes the loss good.)
        BaseStock target = Logistics.TargetFor(sim.State, "yokosuka");
        double fuel = target.ShipFuelT;
        ToDue(sim, North);
        Assert.True(Last(sim)?.PortId == "yokosuka" && Logistics.TargetFor(sim.State, "yokosuka").ShipFuelT == fuel,
                    $"Yokosuka's fuel target unchanged: {fuel} -> {Logistics.TargetFor(sim.State, "yokosuka").ShipFuelT}");
    }

    public static void NeverAtSea()
    {
        CampaignSim sim = World();
        foreach (string g in new[] { "Escort Flotilla 2", "Escort Flotilla 3", "SSN Patrol Sea of Japan" })
            Sink(sim, g, Group(sim, g).Ships.Last().UnitIni);
        Plan(sim);
        ToDue(sim, North);
        Assert.True(W(sim).Delivered.SelectMany(d => NewGroups(sim, d)).All(t => !t.AtSea && t.PortId == Last(sim).PortId), "every delivered group in port");
    }

    public static void NoCapitalShipComesBack()
    {
        CampaignSim sim = World();
        Sink(sim, "CVBG Midway", "usn_cv_kitty_hawk");
        Sink(sim, "CVBG Midway", "usn_cg_leahy");
        Plan(sim);
        ToDue(sim, North);
        AlliedDelivery d = Last(sim);
        Assert.True(d.HullIds.Count == 1 && NewGroups(sim, d).SelectMany(t => t.Ships).Single().UnitIni == "usn_cg_leahy", "the Leahy back, the carrier never");
    }

    public static void ADeliveryFormsOneGroupPerKind()
    {
        CampaignSim sim = World();
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "Submarine Flotilla 1", "jmsdf_ss_yushio");
        Sink(sim, "Submarine Flotilla 2", "jmsdf_ss_uzushio");
        Assert.True(Short(sim, North) == 4, "(4 owed)");
        ToDue(sim, North);
        AlliedDelivery d = Last(sim);
        List<TaskForce> came = NewGroups(sim, d);
        // (1.0.1: its starting forces always kept: all four in one delivery; it was three, the Yushio the next time.)
        Assert.True(d.HullIds.Count == 4, $"all four in one delivery: {d.HullIds.Count}");
        Assert.True(came.Count == 2 && came.Any(t => t.Ships.Count == 2 && t.Ships.All(h => h.UnitIni == "usn_ff_knox_84"))
                    && came.Any(t => t.Ships.Count == 2 && t.Ships.Select(h => h.UnitIni).OrderBy(u => u).SequenceEqual(new[] { "jmsdf_ss_uzushio", "jmsdf_ss_yushio" })),
                    $"one surface group (two Knoxes), one submarine group: {string.Join(" / ", came.Select(t => string.Join(",", t.Ships.Select(h => h.UnitIni))))}");
        Assert.True(came.All(t => t.Name == t.Ships[0].Name), "each named after its lead hull");
        Assert.True(Short(sim, North) == 0 && Row(sim, North).NextAt == default, "nothing owed after it");
        AlliedWar.AtOnce = false;
        try
        {
            CampaignSim old = World();
            Sink(old, "DESRON 15", "usn_ff_knox_84");
            Sink(old, "DESRON 15", "usn_ff_knox_84");
            Sink(old, "Submarine Flotilla 1", "jmsdf_ss_yushio");
            Sink(old, "Submarine Flotilla 2", "jmsdf_ss_uzushio");
            Plan(old);
            Assert.True(W(old).Delivered.Count == 0 && Row(old, North).NextAt == old.State.Now.AddDays(AlliedWar.DaysEven), "(the 1.0 rule: 4 days ahead)");
            old.State.Now = Row(old, North).NextAt;
            old.AI.AlliedWar.Run();
            Assert.True(Last(old).HullIds.Count == AlliedWar.ShipsPerDelivery, "(the 1.0 rule: three a delivery)");
        }
        finally
        {
            AlliedWar.AtOnce = true;
        }
    }

    // One group per kind and flag: a lost US Knox and a lost Japanese Yamagumo come back in two groups, each under her
    // own flag and named after her.
    public static void ADeliveryFormsOneGroupPerKindAndFlag()
    {
        CampaignSim sim = World();
        Hull knox = Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "Escort Flotilla 2", "jmsdf_dd_yamagumo");
        Plan(sim);
        ToDue(sim, North);
        AlliedDelivery d = Last(sim);
        List<TaskForce> came = NewGroups(sim, d);
        Assert.True(d.HullIds.Count == 2 && came.Count == 2 && came.Select(t => t.Nation).Distinct().Count() == 2,
                    $"two groups, two flags: {string.Join(" / ", came.Select(t => $"{t.Nation}: {string.Join(",", t.Ships.Select(h => h.UnitIni))}"))}");
        Assert.True(came.All(t => t.Ships.Count == 1 && t.Name == t.Ships[0].Name), "each her own group, named after her");
        TaskForce us = came.Single(t => t.Ships[0].UnitIni == "usn_ff_knox_84");
        Assert.True(us.Nation == sim.State.NationOf(Blue, knox.Nation ?? Group(sim, "DESRON 15").Nation), $"the Knox under the US flag: {us.Nation}");
    }

    public static void NeverAboveTheStartingSize()
    {
        CampaignSim sim = World();
        int rows = W(sim).Fleets.Values.Sum(r => r.Ships.Count);
        Dictionary<string, int> start = AlliedClasses(sim);
        for (int round = 0; round < 3; round++)
        {
            Sink(sim, "Escort Flotilla 1", Group(sim, "Escort Flotilla 1").Ships.Last().UnitIni);
            Plan(sim);
            ToDue(sim, North);
            Plan(sim, 24 * 7);
            Assert.True(W(sim).Fleets.Values.Sum(r => r.Ships.Count) == rows && Short(sim, North) == 0, $"round {round}: the rows keep their size, nothing owed");
            foreach (var c in AlliedClasses(sim))
                Assert.True(start.TryGetValue(c.Key, out int n) && c.Value <= n, $"round {round}: {c.Key} {c.Value} above its start");
        }
    }

    private static Dictionary<string, int> AlliedClasses(CampaignSim sim)
    {
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        return sim.State.TaskForces.Where(t => t.SideId == Blue && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode n && !tree.Inside(n))
            .SelectMany(t => t.Ships).GroupBy(h => h.UnitIni).ToDictionary(g => g.Key, g => g.Count());
    }

    // (1.0.1: with no time constraints; these were DeliveriesComeFasterWhenHisSideIsBehind (3 days) and
    // DeliveriesComeSlowerWhenHisSideIsAhead (6 days)) Behind or ahead, a loss is made good at the next plan.
    public static void DeliveriesComeAtTheNextPlanWhenHisSideIsBehind()
    {
        CampaignSim sim = World();
        WarWill.TestSet(sim.State, Blue, WarWill.StartOf(sim.State, Blue) - 20);
        Assert.True(AlliedWar.Lead(sim.State) == -1, "(behind)");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Plan(sim);
        Assert.True(Last(sim)?.HullIds.Count == 1 && Row(sim, North).NextAt == default, "behind: at the next plan");
    }

    public static void DeliveriesComeAtTheNextPlanWhenHisSideIsAhead()
    {
        CampaignSim sim = World();
        WarWill.TestSet(sim.State, Blue, WarWill.StartOf(sim.State, Blue) + 20);
        Assert.True(AlliedWar.Lead(sim.State) == 1, "(ahead)");
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Plan(sim);
        Assert.True(Last(sim)?.HullIds.Count == 1 && Row(sim, North).NextAt == default, "ahead: at the next plan");
    }

    // A red landing force at sea `nm` off Yokosuka, seen by his side when `seen`.
    private static TaskForce LandingOff(CampaignSim sim, double nm, bool seen, bool identified = true)
    {
        TaskForce force = sim.Shipyards.Replace("wp_bdk_ropucha", null, sim.State.Base("vladivostok"), Red);
        force.PortId = null;
        force.Position = GeoPoint.Offset(sim.State.Position(sim.State.Base("yokosuka")), 180, nm);
        if (seen)
            sim.State.IntelOf(Blue).Contacts[force.Id] = new Contact { MoverId = force.Id, Kind = ContactKind.Surface, Position = force.Position, LastSeen = sim.State.Now, Count = 1, Identified = identified };
        return force;
    }

    // (1.0.1:the loss made good at the next plan, so `before` comes before it; it came the plan before the delivery decided.)
    private static string PortAfterOneKnox(CampaignSim sim, Action before)
    {
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        before();
        Plan(sim);
        return Last(sim)?.PortId;
    }

    // Yokosuka refused: another port of the 7th Fleet North's own, or none today (still due).
    private static void NotYokosuka(CampaignSim sim, string port, string why)
    {
        Assert.True(port != "yokosuka" && (port == null ? Row(sim, North).NextAt <= sim.State.Now && Short(sim, North) == 1 : FleetAt(sim, port) == North),
                    $"{why}: another port of its fleet's, or none today: {port}");
    }

    public static void NoDeliveryToAPortWithADetectedLandingOffIt()
    {
        CampaignSim sim = World();
        string port = PortAfterOneKnox(sim, () =>
        {
            TaskForce force = LandingOff(sim, 150, seen: true);
            sim.State.IntelOf(Blue).Contacts[force.Id].LastSeen = sim.State.Now.AddHours(CampaignAI.PlanEveryHours);
        });
        NotYokosuka(sim, port, "a landing force seen and identified 150 nm off Yokosuka");
    }

    public static void AnUnseenLandingDoesNotMoveADelivery()
    {
        CampaignSim sim = World();
        string port = PortAfterOneKnox(sim, () => LandingOff(sim, 150, seen: false));
        Assert.True(port == "yokosuka", $"unseen, it moves nothing: {port}");
    }

    // (The allies' fog.) Seen but not identified: only a contact, not a landing force as his side knows it.
    public static void AnUnidentifiedLandingDoesNotMoveADelivery()
    {
        CampaignSim sim = World();
        Assert.True(sim.State.Definition.fogOfWar, "(fog of war on)");
        string port = PortAfterOneKnox(sim, () =>
        {
            TaskForce force = LandingOff(sim, 150, seen: true, identified: false);
            sim.State.IntelOf(Blue).Contacts[force.Id].LastSeen = sim.State.Now.AddHours(CampaignAI.PlanEveryHours);
        });
        Assert.True(port == "yokosuka", $"seen, not identified: it moves nothing: {port}");
    }

    public static void NoDeliveryToAPortNamedInALandingWarning()
    {
        CampaignSim sim = World();
        string port = PortAfterOneKnox(sim, () => sim.State.IntelReports.Of(Blue).Reports.Add(new IntelReport
        {
            Id = 9001, SideId = Blue, AboutSideId = Red, Kind = ReportKind.Intention, At = sim.State.Now, Warning = WarningKind.Landing, BaseId = "yokosuka", LandingStage = 2,
        }));
        NotYokosuka(sim, port, "a landing warning naming Yokosuka");
    }

    public static void NoDeliveryWhereTheReinforceTickIsOff()
    {
        CampaignSim sim = World();
        string port = PortAfterOneKnox(sim, () => sim.State.Command.SectorNode("japan_pacific").Reinforce = false);
        NotYokosuka(sim, port, "Yokosuka's sector takes no new groups");
    }

    // A port starved of fuel (below a quarter of its target) takes no delivery.
    public static void NoDeliveryToAStarvedPort()
    {
        CampaignSim sim = World();
        string port = PortAfterOneKnox(sim, () =>
        {
            BaseStock target = Logistics.TargetFor(sim.State, "yokosuka");
            if (target.ShipFuelT <= 0)
                target.ShipFuelT = 1000;
            sim.State.StockOf("yokosuka").ShipFuelT = 0.1 * target.ShipFuelT;
        });
        NotYokosuka(sim, port, "Yokosuka's fuel at a tenth of its target");
    }

    // A port with a supplied fuel stock (a quarter of its target or more) still takes it: the line is the quarter.
    public static void APortAtAQuarterOfItsFuelTakesIt()
    {
        CampaignSim sim = World();
        string port = PortAfterOneKnox(sim, () =>
        {
            BaseStock target = Logistics.TargetFor(sim.State, "yokosuka");
            if (target.ShipFuelT <= 0)
                target.ShipFuelT = 1000;
            sim.State.StockOf("yokosuka").ShipFuelT = 0.3 * target.ShipFuelT;
        });
        Assert.True(port == "yokosuka", $"fuel at 30 % of its target: Yokosuka takes it: {port}");
    }

    // Enemy troops ashore at the port: no delivery there.
    public static void NoDeliveryToAPortWithEnemyTroopsAshore()
    {
        CampaignSim sim = World();
        string port = PortAfterOneKnox(sim, () => sim.State.GroundUnits.Add(new GroundUnit
        {
            Id = sim.State.NextId(), Name = "Naval Infantry", SideId = Red, BaseId = "yokosuka", Strength = 1, MaxStrength = 1,
        }));
        NotYokosuka(sim, port, "red troops ashore at Yokosuka");
    }

    // A battle his side fought off the port in the last day (Battles' record, AlliedWar.Fought): no
    // delivery there; one fought more than a day ago, or further than UnderAttackNm, moves nothing.
    public static void NoDeliveryToAPortWithAFightOffIt()
    {
        CampaignSim sim = World();
        GeoPoint off = GeoPoint.Offset(sim.State.Position(sim.State.Base("yokosuka")), 180, 120);
        string port = PortAfterOneKnox(sim, () => AlliedWar.Fought(sim.State, off));
        NotYokosuka(sim, port, "a battle fought 120 nm off Yokosuka this hour");
        Assert.True(W(sim).Battles.Count == 1, "(the battle kept)");
    }

    public static void AnOldOrDistantFightDoesNotMoveADelivery()
    {
        CampaignSim sim = World();
        GeoPoint yokosuka = sim.State.Position(sim.State.Base("yokosuka"));
        string port = PortAfterOneKnox(sim, () =>
        {
            W(sim).Battles.Add(new AlliedBattle { At = sim.State.Now.AddHours(-AlliedWar.BattleHours - 1), Point = GeoPoint.Offset(yokosuka, 180, 50) });
            AlliedWar.Fought(sim.State, GeoPoint.Offset(yokosuka, 180, AlliedWar.UnderAttackNm + 60));
        });
        Assert.True(port == "yokosuka", $"a battle 25 h ago off it, one 260 nm away now: Yokosuka takes it: {port}");
        Assert.True(W(sim).Battles.Count == 1, $"the old one dropped from the record: {W(sim).Battles.Count}");
    }

    // The battles' record (fed by Sim/Battles as a battle's outcome is applied) is kept only while P9 runs.
    public static void AFightIsKeptOnlyWhileP9Runs()
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.TheatreCommander);
        AlliedWar.Fought(sim.State, sim.State.Position(sim.State.Base("yokosuka")));
        Assert.True(sim.State.Command.Allied == null, "Theatre Commander: nothing kept");
        CampaignSim career = World();
        AlliedWar.Fought(career.State, career.State.Position(career.State.Base("yokosuka")));
        Assert.True(W(career).Battles.Count == 1, "Career below the theatre post: kept");
    }

    // An airfield under attack as his side knows it (enemy troops ashore at Atsugi) takes no aircraft: the fleet's next
    // field does.
    public static void NoAircraftToAFieldUnderAttack()
    {
        CampaignSim sim = World();
        ShootDown(sim, "VFA-192", 3);
        // (1.0.1:the troops ashore before the next plan, which makes the loss good.)
        sim.State.GroundUnits.Add(new GroundUnit { Id = sim.State.NextId(), Name = "Naval Infantry", SideId = Red, BaseId = "atsugi", Strength = 1, MaxStrength = 1 });
        ToAirDue(sim, North);
        AlliedDelivery d = Last(sim);
        Assert.True(d == null || d.FieldId != "atsugi" && FleetAt(sim, d.FieldId) == North,
                    $"red troops ashore at Atsugi: another field of the 7th Fleet North's, or none today: {d?.FieldId}");
        Assert.True(d != null, "(another field of its own took them)");
    }

    // A replacement landing ship comes empty: no battalions aboard (her lift is not troops from nothing); she embarks
    // them by the rework H3 rule once she has lain ReembarkHours in a port of her side.
    public static void ALandingShipComesBackEmpty()
    {
        CampaignSim sim = World();
        Sink(sim, "ARG Alpha", "usn_lpd_austin");
        Plan(sim);
        ToDue(sim, South);
        AlliedDelivery d = Last(sim);
        List<TaskForce> came = NewGroups(sim, d);
        Assert.True(d.PortId == "guam" && came.Count == 1 && came[0].Ships.Single().UnitIni == "usn_lpd_austin", $"the Austin back at Guam: {d.PortId}");
        Assert.True(sim.Invasions.LiftOf(came[0]) > 0 && sim.Invasions.Battalions(came[0]) == 0,
                    $"empty: lift {sim.Invasions.LiftOf(came[0])}, battalions aboard {sim.Invasions.Battalions(came[0])}");
    }

    // (1.0.1) A 1.0 save's delivery decided days ahead (NextAt, AircraftAt) is not waited out: at the next plan.
    public static void AnOlderSavesDueTimeIsNotWaitedOut()
    {
        CampaignSim sim = World();
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        ShootDown(sim, "VFA-192", 2);
        Row(sim, North).NextAt = Row(sim, North).AircraftAt = sim.State.Now.AddDays(AlliedWar.DaysEven);
        Plan(sim);
        Assert.True(Last(sim)?.HullIds.Count == 1 && Last(sim).Aircraft == 2 && Row(sim, North).NextAt == default && Row(sim, North).AircraftAt == default,
                    $"both at the next plan: {Last(sim)?.HullIds.Count} ships, {Last(sim)?.Aircraft} aircraft");
    }

    public static void DeliveriesRunOnlyOnThePlan()
    {
        CampaignSim sim = World();
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        // (1.0.1:the loss made good at the next plan; the plan here is World's, the delivery no longer set due by hand.)
        sim.State.Now = sim.State.Now.AddMinutes(10);
        sim.AI.AlliedWar.Run();
        Assert.True(W(sim).Delivered.Count == 0, "between plans: nothing");
        sim.State.Now = sim.State.Now.AddMinutes(20);
        sim.AI.AlliedWar.Run();
        Assert.True(W(sim).Delivered.Count == 1, "at the plan: the delivery");
    }

    public static void HisOwnCommandIsUntouched()
    {
        CampaignSim sim = World();
        TaskForce his = His(sim);
        string before = string.Join(",", his.Ships.Select(h => $"{h.Id}:{h.UnitIni}")) + his.Position;
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "Escort Flotilla 2", "jmsdf_dd_yamagumo");
        Plan(sim);
        ToDue(sim, North);
        Assert.True(string.Join(",", his.Ships.Select(h => $"{h.Id}:{h.UnitIni}")) + his.Position == before && Group(sim, his.Name) == his, "his task force as it was");
    }

    public static void NoAlliedUnitLeavesButBySinking()
    {
        CampaignSim sim = World();
        Hull sunk = Sink(sim, "DESRON 15", "usn_ff_knox_84");
        var allied = sim.State.TaskForces.Where(t => t.SideId == Blue).SelectMany(t => t.Ships).Select(h => h.Id).ToList();
        for (int i = 0; i < 3; i++)
        {
            Plan(sim);
            if (Row(sim, North).NextAt != default)
                ToDue(sim, North);
            Plan(sim, 24 * 5);
        }
        Assert.True(allied.All(id => Exists(sim, id)) && !Exists(sim, sunk.Id), "every allied ship still afloat but the one sunk");
    }

    // Every campaign with Career starts, at its start with a Career start taken and the enemy taken over: each allied
    // fleet (outside his post) has a port of its own sectors that takes a delivery today (PortFor), else its ships would wait for ever.
    public static void EveryAlliedFleetHasAPortOfItsOwn()
    {
        var none = new List<string>();
        var seen = new List<string>();
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            if (d.careerStarts == null)
                continue;
            IUnitCatalog catalog = RatingsTests.CatalogOf(d.start.Year < 1980 ? 1972 : 1985);
            CampaignSim sim = null;
            foreach (CareerStartDefinition s in d.careerStarts.starts.Where(s => s.kind != CareerStartKind.Air))
            {
                var trial = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { Mode = CampaignMode.Career }), RhythmTests.Nav(id), catalog);
                trial.Weather.Sample = (p, utc) => default;
                trial.State.Command.Sync(trial.State);
                if (CareerStarts.Apply(trial, s, s.nations[0], CareerStarts.DefaultPick(d, catalog, s, s.nations[0], trial.State)) == null)
                {
                    sim = trial;
                    break;
                }
            }
            Assert.True(sim != null, $"{id}: a Career start taken");
            CampaignState state = sim.State;
            state.Command.Sync(state);
            foreach (SideDefinition side in d.sides.Where(x => x.id != state.PlayerSideId))
            {
                SideAiState ai = sim.AI.Memory(side.id);
                ai.TakenOver = true;
                ai.TakeoverAt = state.Now;
                ai.TakeoverStrength = sim.AI.Cast.SideStrength(side.id);
            }
            Assert.True(AlliedWar.On(state), $"{id}: P9 runs");
            CommandTree tree = state.Command;
            foreach (FleetDefinition f in d.fleets.Where(f => f.side == state.PlayerSideId))
            {
                if (!(tree.FleetNode(f.id) is CommandNode node) || tree.Inside(node))
                    continue;
                BaseDefinition port = sim.AI.AlliedWar.PortFor(tree, f);
                seen.Add($"{id}/{f.name}: {port?.name ?? "NONE"}");
                if (port == null)
                    none.Add($"{id}/{f.name}");
            }
        }
        Assert.True(none.Count == 0, $"fleets with no port of their own today: {string.Join("; ", none)} (all: {string.Join("; ", seen)})");
        Console.WriteLine("(Ports: " + string.Join("; ", seen) + ")");
    }

    // --- Save and reload ---------------------------------------------------------------------------------------------------------

    private static CampaignSim Reload(CampaignSim sim, Func<string, string> edit = null)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "p9" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(edit != null ? edit(json) : json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        var again = new CampaignSim(loaded, RhythmTests.Nav("east_asia_1985"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Command.Sync(again.State);
        return again;
    }

    public static void ADeliveryIsDecidedOnceAndReplaysAcrossASave()
    {
        CampaignSim sim = World();
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        Sink(sim, "Submarine Flotilla 1", "jmsdf_ss_yushio");
        ShootDown(sim, "VFA-192", 2);
        // (1.0.1:the losses made good at the next plan, so saved before it, their due times set as a plan with no port today
        // leaves them (due now); they were decided days ahead by the plan before.)
        Row(sim, North).NextAt = Row(sim, North).AircraftAt = sim.State.Now;
        // (An entry marked inside his post, a fleet noted as dropped and a battle kept, saved too: set here as the plans would leave them;
        // the next plan reads them again in both games alike.)
        Row(sim, "3rd_fleet").Ships[0].Inside = true;
        W(sim).Dropped.Add("no_such_fleet");
        AlliedWar.Fought(sim.State, sim.State.Position(sim.State.Base("guam")));
        DateTime due = Row(sim, North).NextAt, air = Row(sim, North).AircraftAt;
        Assert.True(due != default && air != default && W(sim).Battles.Count == 1, $"(ships due {due}, aircraft due {air})");
        CampaignSim again = Reload(sim);
        AlliedWarState kept = again.State.Command.Allied;
        Assert.True(kept?.Fleets[North].NextAt == due && kept.Fleets[North].AircraftAt == air, "the times decided are saved, ships' and aircraft's");
        Assert.True(Row(again, "3rd_fleet").Ships[0].Inside && Row(again, "3rd_fleet").Ships.Select(u => u.Inside).SequenceEqual(Row(sim, "3rd_fleet").Ships.Select(u => u.Inside)),
                    "the inside marks are saved");
        Assert.True(kept.Dropped.SequenceEqual(W(sim).Dropped) && kept.Battles.Count == 1 && kept.Battles[0].At == W(sim).Battles[0].At
                    && GeoPoint.DistanceNm(kept.Battles[0].Point, W(sim).Battles[0].Point) < 0.01, "the fleets dropped and the battle kept are saved");
        ToDue(sim, North);
        ToDue(again, North);
        string Made(CampaignSim s) => string.Join(",", NewGroups(s, Last(s)).SelectMany(t => t.Ships).Select(h => $"{h.UnitIni}={h.Name}")) + "@" + Last(s).PortId;
        Assert.True(Made(sim) == Made(again) && Lines(again).Last().Text == Lines(sim).Last().Text, $"the same delivery: {Made(sim)} / {Made(again)}");
    }

    public static void AnAlliedWarSaveFromBeforeLoadsAndPlaysOn()
    {
        CampaignSim sim = World(start: false);
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        bool had = false;
        // (A save written before P9: the field not there at all.)
        CampaignSim older = Reload(sim, json =>
        {
            had = json.Contains("\"Allied\"");
            string without = System.Text.RegularExpressions.Regex.Replace(json, "\"Allied\"\\s*:\\s*null\\s*,?", "");
            Assert.True(!without.Contains("\"Allied\""), "(the field taken out of the save)");
            return without;
        });
        Assert.True(had && older.State.Command.Allied == null, "(an older save: no record)");
        older.AI.AlliedWar.Run();
        Assert.True(older.State.Command.Allied.StartAt == older.State.Now && Short(older, North) == 0, "the starting size taken at load, nothing owed from before");
        Sink(older, "Escort Flotilla 1", "jmsdf_dd_takatsuki_84");
        ToDue(older, North);
        Assert.True(Last(older)?.PortId == "yokosuka" && Lines(older).Count == 1, "and it plays on");
    }

    // --- C: aircraft -------------------------------------------------------------------------------------------------------------

    private static Squadron SquadronOf(CampaignSim sim, string name) => sim.State.Squadrons.First(s => s.Name == name);

    private static List<Airframe> ShootDown(CampaignSim sim, string squadron, int n)
    {
        Squadron s = SquadronOf(sim, squadron);
        List<Airframe> gone = s.Airframes.Take(n).ToList();
        s.Airframes.RemoveAll(gone.Contains);
        return gone;
    }

    private static int TypeAt(CampaignSim sim, string field, string type) =>
        sim.State.Squadrons.Where(s => s.BaseId == field && s.SideId == Blue).Sum(s => s.Airframes.Count(a => a.UnitIni == type));

    // Lost aircraft come back to the fleet's own field, in the ships' order: the fleet base's field first
    // (Atsugi, Yokosuka's), never another fleet's (Hickam is the 3rd Fleet's). ((1.0.5, B5) Since, to the field that lost them when it takes
    // them: VFA-192's own field is Atsugi, so this scene reads the same; a squadron away from the fleet field: AlliedAirBasingTests.)
    public static void AlliedAircraftComeBackToTheFleetBaseField()
    {
        CampaignSim sim = World();
        int start = Row(sim, North).Aircraft.Count;
        Assert.True(SquadronOf(sim, "VFA-192").BaseId == "atsugi", $"(VFA-192 at Atsugi: {SquadronOf(sim, "VFA-192").BaseId})");
        // ((1.0.1, the new starting air forces: VFA-192 two F/A-18s, not eight) Both lost.)
        ShootDown(sim, "VFA-192", 2);
        int atsugi = TypeAt(sim, "atsugi", "usn_fa-18a"), hickam = TypeAt(sim, "hickam", "usn_fa-18a");
        // (1.0.1:at the next plan; they were on their own due time, 4 days ahead.)
        ToAirDue(sim, North);
        AlliedDelivery d = Last(sim);
        Assert.True(d != null && d.HullIds.Count == 0 && Row(sim, North).NextAt == default, "(aircraft only)");
        Assert.True(d.FieldId == "atsugi" && d.Aircraft == 2 && TypeAt(sim, "atsugi", "usn_fa-18a") == atsugi + 2 && TypeAt(sim, "hickam", "usn_fa-18a") == hickam,
                    $"two F/A-18s at Atsugi, Yokosuka's field, none at Hickam: {d.FieldId} {d.Aircraft}");
        Assert.True(FleetAt(sim, d.FieldId) == North, "a field of its own fleet's");
        Assert.True(Row(sim, North).Aircraft.Count == start && Row(sim, North).Aircraft.All(u => sim.State.Squadrons.Any(s => s.Airframes.Any(a => a.Id == u.Id))),
                    "never above the start: the row's size kept, every entry afloat");
        // AnAircraftDeliveryAddsNoLine: no line of its own, no Shipyard notice, no stop.
        Assert.True(Lines(sim).Count == 0 && !sim.State.Messages.Any(m => m.Text.Contains("delivered to")), "no line for aircraft");
        Assert.True(Row(sim, North).AircraftAt == default, "nothing owed now");
    }

    // Like for like for aircraft too: the field's supply targets stay as they were (the lost aircraft's share was never
    // taken off them); the aircraft come with their stores into its stock.
    public static void AnAircraftDeliveryLeavesTheFieldsSupplyTargets()
    {
        CampaignSim sim = World();
        ShootDown(sim, "VFA-192", 3);
        // (1.0.1:the targets read before the next plan, which makes the loss good.)
        BaseStock target = Logistics.TargetFor(sim.State, "atsugi");
        double fuel = target.JetFuelT, stock = sim.State.StockOf("atsugi").JetFuelT;
        int rounds = target.Ammo.Values.Sum();
        ToAirDue(sim, North);
        BaseStock after = Logistics.TargetFor(sim.State, "atsugi");
        Assert.True(Last(sim)?.FieldId == "atsugi" && after.JetFuelT == fuel && after.Ammo.Values.Sum() == rounds,
                    $"Atsugi's targets unchanged: fuel {fuel} -> {after.JetFuelT}, rounds {rounds} -> {after.Ammo.Values.Sum()}");
        Assert.True(sim.State.StockOf("atsugi").JetFuelT > stock, "the aircraft came with their stores");
    }

    public static void FieldLimitsHold()
    {
        CampaignSim sim = World();
        BaseDefinition atsugi = sim.State.Base("atsugi");
        // ((1.0.1, the new starting air forces: VFA-192 two F/A-18s, not eight) Both lost, room for one: one fits, the other waits.)
        ShootDown(sim, "VFA-192", 2);
        int room = FieldLimits.Of(atsugi, sim.Catalog) - FieldLimits.Count(FieldLimits.Based(sim.State, Blue), "atsugi");
        var filler = new Squadron { Id = sim.State.NextId(), Name = "Filler", SideId = Blue, BaseId = "atsugi" };
        for (int i = 0; i < room - 1; i++)
            filler.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_f-4d", Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(filler);
        ToAirDue(sim, North);
        Assert.True(Last(sim).FieldId == "atsugi" && Last(sim).Aircraft == 1 && FieldLimits.Count(FieldLimits.Based(sim.State, Blue), "atsugi") == FieldLimits.Of(atsugi, sim.Catalog),
                    $"one fits, the field at its limit: {Last(sim).FieldId} {Last(sim).Aircraft}");
        Assert.True(Row(sim, North).Aircraft.Count(u => !sim.State.Squadrons.Any(s => s.Airframes.Any(a => a.Id == u.Id))) == 1 && Row(sim, North).AircraftAt != default,
                    "the other waits");
        // (1.0.1:"with no time constraints": the next plan takes them to the fleet's next field with room; they waited 4 days.)
        Plan(sim);
        Assert.True(Last(sim).FieldId != "atsugi" && Last(sim).Aircraft == 1 && FleetAt(sim, Last(sim).FieldId) == North
                    && FieldLimits.Count(FieldLimits.Based(sim.State, Blue), "atsugi") == FieldLimits.Of(atsugi, sim.Catalog),
                    $"the other at the next plan, to another field of its own: {Last(sim).FieldId} {Last(sim).Aircraft}");
    }

    public static void NoAircraftToAFieldInsideHisPost()
    {
        CampaignSim sim = World();
        // A squadron of the 7th Fleet North's outside the Japan Pacific sector.
        AlliedUnit away = Row(sim, North).Aircraft.First(u => u.Sector != "japan_pacific");
        Squadron squadron = sim.State.Squadrons.First(s => s.Airframes.Any(a => a.Id == away.Id));
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.SectorNode("japan_pacific"), tell: false) == null, "(his post: the Japan Pacific sector, Yokosuka and Atsugi in it)");
        ShootDown(sim, squadron.Name, 2);
        Plan(sim);
        ToAirDue(sim, North);
        AlliedDelivery d = Last(sim);
        Assert.True(d == null || d.FieldId != "atsugi" && d.FieldId != "hickam" && FleetAt(sim, d.FieldId) == North
                                 && !sim.State.Command.Inside(sim.State.Command.SectorAt(sim.State, sim.State.Position(sim.State.Base(d.FieldId)))),
                    $"to another field of the fleet's own, outside his post (or none today): {d?.FieldId}");
    }

    // (1.0.1, carrierAir: in Career the allied AI can replenish over time at sea, nothing under the player;
    // one aircraft a day) The Midway, allied and at sea, at her starting wing (campaign.json's half), two of a type lost: one back at the next
    // plan, none more that day, the second a day later, then nothing: never past her starting wing ((it maintains its starting forces;
    // it was her whole wing for a while), whatever her whole wing. ACarrierThatLeftHisCommandKeepsWhatShesLost
    // covers one that was in his command. In his command: nothing.
    public static void AnAlliedCarrierGetsOneAircraftBackADay()
    {
        CampaignSim sim = World();
        TaskForce midway = Group(sim, "CVBG Midway");
        Hull carrier = midway.Ships.First(h => sim.Catalog.Ship(h.UnitIni) is ShipSpec s && CarrierWings.Tracked(s, h));
        ShipSpec spec = sim.Catalog.Ship(carrier.UnitIni);
        if (!midway.AtSea)
            sim.Orders.Sortie(midway);
        double share = sim.State.Definition.StartingWingStrength(carrier.UnitIni, carrier.Name) ?? 1;
        Assert.True(share == 0.5, $"(the Midway starts at half her wing: {share})");
        // (Her starting wing, her refill of the first plan forgotten.)
        carrier.Wing = null;
        CarrierWings.StartShort(spec, carrier, share);
        W(sim).WingRefilled.Clear();
        string type = CarrierWings.Full(spec, carrier).Where(g => CarrierWings.StartCount(g.Count, share) >= 2 && CarrierWings.StartCount(g.Count, share) < g.Count).Select(g => g.Aircraft).First();
        int start = CarrierWings.StartCount(CarrierWings.Full(spec, carrier).Single(g => g.Aircraft == type).Count, share);
        int total = CarrierWings.Aboard(spec, carrier).Sum(g => g.Count);
        CarrierWings.WingOf(spec, carrier).Aircraft[type] = start - 2;
        int Aboard() => CarrierWings.Aboard(spec, carrier).Single(g => g.Aircraft == type).Count;
        Plan(sim);
        Assert.True(Aboard() == start - 1, $"one back at the next plan: {Aboard()} of {start}");
        Plan(sim, 12);
        Assert.True(Aboard() == start - 1, "none more that day");
        Plan(sim, 12);
        Assert.True(Aboard() == start, "the second a day later: her starting wing");
        Plan(sim, 72);
        Assert.True(Aboard() == start && CarrierWings.Aboard(spec, carrier).Sum(g => g.Count) == total
                    && total < CarrierWings.Full(spec, carrier).Sum(g => g.Count), "then nothing: never past her starting wing, short of her whole one");
        // In his command: nothing.
        CarrierWings.WingOf(spec, carrier).Aircraft[type] = start - 1;
        sim.State.Command.Sync(sim.State);
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.NodeOf(midway.Id), tell: false) == null && Career.Commands(sim.State, midway), "(his post: CVBG Midway)");
        Plan(sim, 48);
        Assert.True(Aboard() == start - 1 && W(sim).WingsHis.Contains(carrier.Id), "his own carrier: nothing back");
    }

    // (1.0.1) A carrier that leaves his command (a new post) is refilled no further than her wing as she left
    // it: what he lost with her stays lost; then what she loses as an ally comes back.
    public static void ACarrierThatLeftHisCommandKeepsWhatShesLost()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode samar = tree.PlayerNode;
        TaskForce midway = Group(sim, "CVBG Midway");
        Hull carrier = midway.Ships.First(h => sim.Catalog.Ship(h.UnitIni) is ShipSpec s && CarrierWings.Tracked(s, h));
        ShipSpec spec = sim.Catalog.Ship(carrier.UnitIni);
        if (!midway.AtSea)
            sim.Orders.Sortie(midway);
        carrier.Wing = null;
        string type = CarrierWings.Full(spec, carrier).Where(g => g.Count >= 3).Select(g => g.Aircraft).First();
        int full = CarrierWings.Full(spec, carrier).Single(g => g.Aircraft == type).Count;
        int Aboard() => CarrierWings.Aboard(spec, carrier).Single(g => g.Aircraft == type).Count;
        tree.Sync(sim.State);
        Assert.True(Career.SetPlayerNode(sim.State, tree.NodeOf(midway.Id), tell: false) == null, "(his post: CVBG Midway)");
        Plan(sim);
        CarrierWings.WingOf(spec, carrier).Aircraft[type] = full - 2;
        Plan(sim, 48);
        Assert.True(Aboard() == full - 2 && W(sim).WingsHis.Contains(carrier.Id), "his: nothing back");
        Assert.True(Career.SetPlayerNode(sim.State, samar, tell: false) == null && !Career.Commands(sim.State, midway), "(back to PHM Squadron 1: the Midway allied again)");
        Plan(sim, 48);
        Assert.True(Aboard() == full - 2 && W(sim).Wings[carrier.Id][type] == full - 2 && !W(sim).WingsHis.Contains(carrier.Id), "what he lost with her stays lost");
        CarrierWings.WingOf(spec, carrier).Aircraft[type] = full - 3;
        Plan(sim, 24);
        Assert.True(Aboard() == full - 2, "what she lost as an ally comes back");
        Plan(sim, 48);
        Assert.True(Aboard() == full - 2, "no further");
    }

    // A field's aircraft landed aboard a carrier for good become counts in her wing (CarrierAir.Board): they leave
    // their fleet's row (a carrier's wing is never owed), else they would be made again at a field: duplicates.
    public static void AircraftThatBoardedACarrierAreNotMadeAgain()
    {
        CampaignSim sim = World();
        Squadron vfa = SquadronOf(sim, "VFA-192");
        List<Airframe> two = vfa.Airframes.Take(2).ToList();
        int start = Row(sim, North).Aircraft.Count;
        var flight = new Flight { Id = sim.State.NextId(), Name = vfa.Name, SideId = Blue, SquadronId = vfa.Id, UnitIni = two[0].UnitIni, Nation = vfa.Nation,
                                  Position = sim.State.Position(sim.State.Base(vfa.BaseId)) };
        flight.Airframes.AddRange(two);
        sim.State.Flights.Add(flight);
        Hull midway = Group(sim, "CVBG Midway").Ships.First(h => h.UnitIni == "usn_cv_kitty_hawk");
        sim.Deck.Board(flight, midway);
        Assert.True(!sim.State.Squadrons.Any(s => s.Airframes.Any(a => two.Contains(a))), "(the two aboard her as counts, their airframes gone)");
        Assert.True(Row(sim, North).Aircraft.Count == start - 2 && Row(sim, North).Aircraft.All(u => two.All(a => a.Id != u.Id)), "they left the row");
        Plan(sim);
        Assert.True(Row(sim, North).AircraftAt == default && Row(sim, North).NextAt == default, "nothing owed: no copies made at a field");
    }

    // Ships with no port today stay due: an aircraft delivery meanwhile does not put them off a whole cycle.
    public static void ShipsWithNoPortTodayStayDue()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Sink(sim, "DESRON 15", "usn_ff_knox_84");
        ShootDown(sim, "VFA-192", 2);
        // (1.0.1:any safe allied port takes a fleet's ships when none of its own does, so every sector of his side is shut, before
        // the next plan, which makes the losses good; it was the 7th Fleet North's sectors, after the plan that decided the delivery.)
        var shut = tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.FleetOf(n) != null).ToList();
        foreach (CommandNode s in shut)
            s.Reinforce = false;
        ToDue(sim, North);
        DateTime due = Row(sim, North).NextAt;
        Assert.True(Last(sim)?.Aircraft == 2 && Last(sim).HullIds.Count == 0, $"the aircraft came, the ships had no port: {Last(sim)?.Aircraft} {Last(sim)?.HullIds.Count}");
        Assert.True(due != default && due <= sim.State.Now && Short(sim, North) == 1, $"the ships still due: {Row(sim, North).NextAt}");
        foreach (CommandNode s in shut)
            s.Reinforce = true;
        Plan(sim);
        Assert.True(Last(sim).HullIds.Count == 1 && Last(sim).PortId == "yokosuka", $"a port open again: the Knox at the next plan, not days later: {Last(sim).PortId}");
    }
}
