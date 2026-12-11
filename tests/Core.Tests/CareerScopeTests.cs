using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.3, A6: a unit of his command stays his wherever it docks or lands) In Career a flotilla docked at Sevastopol, outside the
// player's post, left his control, and so did aircraft rebased or landed at another airbase outside it. A unit of his command docked or landed outside his post stays his.
internal static class CareerScopeTests
{
    // A ship start (East Asia, Samar: a US captain's task force) docked at a port of ours in another sector: still his to order.
    public static void HisTaskForceStaysHisDockedOutsideHisSector()
    {
        CampaignSim sim = CarryOnTests.World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        TaskForce his = state.TaskForces.First(t => t.Id == tree.PlayerNode.MoverId);
        CommandNode sector = tree.SectorOf(tree.NodeOf(his.Id));
        BaseDefinition port = state.Definition.bases
            .Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId && tree.SectorAt(state, state.Position(b)) is CommandNode s && s != sector)
            .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), his.Position)).First();
        his.Route.Clear();
        his.Mission = null;
        his.PortId = port.id;
        his.Position = state.Position(port);
        his.InPortSince = state.Now;
        for (int i = 0; i < 12; i++)
            sim.Advance(state.Now.AddHours(1));
        Assert.True(tree.PlayerNode?.MoverId == his.Id && state.TaskForces.Contains(his), $"his post is still his task force ({tree.PlayerNode?.Commander})");
        Assert.True(Career.Commands(state, his) && Career.OutsideText(state, his) == null, $"docked at {port.name}, still his: {Career.OutsideText(state, his)}");
    }

    // The reported case: Red Storm Rising, the Soviet flotilla start east of Varna, sent into Sevastopol and docked there: still his.
    // ((1.0.4) That start is gone from the campaign (Varna is a base start now): the Black Sea's other flotilla
    // start, Western Black Sea, sails the same way in.)
    public static void HisFlotillaStaysHisDockedAtSevastopol()
    {
        const string id = "atlantic_1972_red_storm_rising";
        CampaignDefinition d = GameMasterWorlds.Def(id);
        var catalog = new CareerStartsTests.StartsCatalog(d);
        var sim = new CampaignSim(StateFactory.Create(d, catalog, new StartOptions { Mode = CampaignMode.Career }), GameMasterWorlds.Nav(id), catalog);
        CampaignState state = sim.State;
        state.Command.Sync(state);
        CareerStartDefinition varna = d.careerStarts.Start("rsr_bs_bosporus");
        string nation = varna.nations[0];
        Assert.True(CareerStarts.Apply(sim, varna, nation, CareerStarts.DefaultPick(d, catalog, varna, nation, state)) == null, "(the Western Black Sea start taken)");
        CommandTree tree = state.Command;
        tree.Sync(state);
        TaskForce his = state.TaskForces.First(t => t.Id == tree.PlayerNode.MoverId);
        BaseDefinition sevastopol = d.Base("sevastopol");
        Assert.True(state.OwnerOf("sevastopol") == state.PlayerSideId, "(Sevastopol is ours)");
        string sail = sim.Missions.ReturnToPort(his, sevastopol);
        Assert.True(sail == null, $"(sailing for Sevastopol: {sail})");
        for (int i = 0; i < 96 && his.AtSea; i++)
        {
            sim.Advance(state.Now.AddHours(1));
            Assert.True(Career.Commands(state, his), $"his on the way in ({i} h)");
        }
        // (Sailed in by its own course, as he did: Sevastopol about 120 nm off.)
        Assert.True(!his.AtSea && his.PortId == "sevastopol", $"(docked at Sevastopol by sailing: {his.PortId ?? "at sea"})");
        for (int i = 0; i < 48; i++)
        {
            sim.Advance(state.Now.AddHours(1));
            Assert.True(Career.Commands(state, his) && Career.OutsideText(state, his) == null, $"docked at Sevastopol {i} h, still his: {Career.OutsideText(state, his)}");
        }
        Assert.True(state.TaskForces.Contains(his) && tree.PlayerNode?.MoverId == his.Id, $"his post is still his flotilla ({tree.PlayerNode?.Commander})");
        Assert.True(Career.Commands(state, his) && Career.OutsideText(state, his) == null, $"docked at Sevastopol, still his: {Career.OutsideText(state, his)}");
    }

    // ((Fly home only) Aircraft of his landed at a field outside his post come under that field's command, Fly home
    // the one order his; but they are kept apart from its squadrons and never flown by its commander.)

    // An air start (East Asia, JASDF Tsuiki), his post, with `own` his squadron there.
    private static CampaignSim Tsuiki(out Squadron own)
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.Career);
        CampaignState state = sim.State;
        state.Command.Sync(state);
        CampaignDefinition d = state.Definition;
        CareerStartDefinition tsuiki = d.careerStarts.Start("pac_tsuiki");
        Assert.True(CareerStarts.Apply(sim, tsuiki, "US", CareerStarts.DefaultPick(d, sim.Catalog, tsuiki, "US", state)) == null, "(the air start taken)");
        state.Command.Sync(state);
        own = state.Squadrons.First(s => s.BaseId == "tsuiki" && s.SideId == state.PlayerSideId && s.AirliftOf == null
                                         && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2);
        return sim;
    }

    // `count` (0: all) of `own`'s aircraft of its main type rebased to the nearest field outside his post in one leg, one with a squadron of the
    // type first (the pooling case), until landed; the squadron they are in after.
    private static Squadron Rebased(CampaignSim sim, Squadron own, int count, out BaseDefinition field, out List<Airframe> sent)
    {
        CampaignState state = sim.State;
        string type = own.Airframes.Where(a => a.Status == AirframeStatus.Ready).GroupBy(a => a.UnitIni).OrderByDescending(g => g.Count()).First().Key;
        int ready = own.Airframes.Count(a => a.UnitIni == type && a.Status == AirframeStatus.Ready);
        count = count == 0 ? ready : Math.Min(count, ready);
        Rebases.Choice to = sim.Rebases.Choices(own, type, count)
            .Where(c => c.Field != null && c.NoWay == null && c.Stops.Count == 0 && !Career.CommandsBase(state, c.Field.id))
            .OrderBy(c => SquadronRule.TypeAt(state, c.Field.id, state.PlayerSideId, type) != null ? 0 : 1).ThenBy(c => c.Nm).First();
        field = to.Field;
        sent = own.Airframes.Where(a => a.UnitIni == type && a.Status == AirframeStatus.Ready).Take(count).ToList();
        Assert.True(sim.Rebases.Send(own, type, count, "Ferry 1", to.Key, out string refused) != null, $"(rebased to {to.Field.name}: {refused})");
        for (int i = 0; i < 48 && state.Flights.Any(f => f.Name == "Ferry 1") || i < 2; i++)
            sim.Advance(state.Now.AddMinutes(30));
        Assert.True(!state.Flights.Any(f => f.Name == "Ferry 1"), "(landed)");
        Airframe first = sent[0];
        return state.Squadrons.First(s => s.Airframes.Contains(first));
    }

    // Its commander (outside his post: Automatic, on Attack) flies none of `there`'s aircraft over two hours of rounds.
    private static void NeverFlown(CampaignSim sim, Squadron there)
    {
        CommandTree tree = sim.State.Command;
        CommandNode field = tree.NodeOfBase(there.BaseId);
        Assert.True(tree.Automatic(field), "(that field is run by its commander)");
        field.Steering.Stance = Stance.Attack;
        for (int i = 0; i < 4; i++)
        {
            sim.AI.CommandNow();
            sim.Advance(sim.State.Now.AddMinutes(30));
        }
        Assert.True(tree.Memory == null || !tree.Memory.Tasks.OfType<AirMissionTask>().Any(t => t.SquadronId == there.Id), "the field's commander flies none of his aircraft");
        Assert.True(!sim.State.Flights.Any(f => f.SquadronId == there.Id && tree.Flies(f.Id)), "none of his aircraft up on a commander's mission");
    }

    // Two of his aircraft rebased to a field outside his post: a detachment of his squadron there, that field's command (outside, Fly home
    // only), joining none of its squadrons, never flown by its commander, flown home on Fly home.
    public static void HisAircraftLandedOutsideAreKeptApartFlyHomeOnly()
    {
        CampaignSim sim = Tsuiki(out Squadron own);
        CampaignState state = sim.State;
        Squadron there = Rebased(sim, own, 2, out BaseDefinition field, out List<Airframe> sent);
        Assert.True(there.BaseId == field.id, $"(based at {field.name} now: {state.Base(there.BaseId)?.name})");
        Assert.True(sent.All(a => there.Airframes.Contains(a)) && there.ParentId == own.Id && there.Airframes.Count == sent.Count,
                    $"kept apart from the field's own squadrons: {there.Name} (parent {there.ParentId}, his {own.Id}, {there.Airframes.Count} aircraft)");
        Assert.True(Career.Away(state, there) && !Career.CommandsSquadron(state, there), "that field's command, his away");
        Assert.True(!SquadronRule.Pooled(state, there) && SquadronRule.TypeAt(state, field.id, state.PlayerSideId, sent[0].UnitIni) != there, "out of the field's pool");
        NeverFlown(sim, there);
        Assert.True(sim.Rebases.FlyHome(there) == null, "Fly home still his");
        Assert.True(state.PendingFlights.Any(p => p.SquadronId == there.Id && p.Rebase?.ToId == own.BaseId), "on its way home to his field");
    }

    // A whole squadron sent: it stays at his field, empty, for its detachment to come home to; nothing outside is his
    // squadron itself.
    public static void AWholeSquadronSentStaysHomeForItsDetachment()
    {
        CampaignSim sim = Tsuiki(out Squadron own);
        foreach (Airframe a in own.Airframes)
            a.Status = AirframeStatus.Ready;
        Assert.True(own.Airframes.Select(a => a.UnitIni).Distinct().Count() == 1, "(one type: the squadron rule)");
        Squadron there = Rebased(sim, own, 0, out BaseDefinition field, out List<Airframe> sent);
        Assert.True(own.BaseId == "tsuiki" && own.Airframes.Count == 0 && sim.State.Squadrons.Contains(own), $"his squadron stays at Tsuiki, empty (at {own.BaseId}, {own.Airframes.Count})");
        Assert.True(there != own && there.ParentId == own.Id && there.BaseId == field.id && sent.All(a => there.Airframes.Contains(a)), $"all of them its detachment at {field.name}");
        Assert.True(Career.Away(sim.State, there), "kept apart there");
        NeverFlown(sim, there);
    }

    // Off his carrier's deck to a field outside his post: his on the way (Commands, Rebases.Plot sets no landing
    // field), then kept apart there in a squadron of their own marked with her hull, Fly home back aboard her.
    public static void HisCarriersAircraftLandedOutsideAreKeptApart()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { Mode = CampaignMode.Career }), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.AiSides.Clear();
        CampaignState state = sim.State;
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == "blue"))
            state.StockOf(b.id).JetFuelT = 5000;
        TaskForce group = state.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.Position = new GeoPoint(27.5, 125.0);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        Hull hawk = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
        CommandTree tree = state.Command;
        tree.Sync(state);
        Assert.True(Career.SetPlayerNode(state, tree.NodeOf(group.Id), tell: false) == null, "(his post: Kitty Hawk's group)");
        Assert.True(!Career.CommandsBase(state, "kadena"), "(Kadena outside his post)");
        const string tomcat = "usn_f-14a";
        Assert.True(sim.Rebases.Send(hawk, tomcat, 4, "Tomcat 9", "kadena", out string refused) != null, $"(sent off her deck: {refused})");
        Flight flight = null;
        for (int i = 0; i < 30 && flight == null; i++)
        {
            sim.Advance(state.Now.AddMinutes(2));
            flight = state.Flights.FirstOrDefault(f => f.Name == "Tomcat 9");
        }
        Assert.True(flight != null && flight.LeftHullId == hawk.Id && flight.SquadronId == 0, "(up, off her deck for good)");
        Assert.True(Career.Commands(state, flight), "his on the way");
        for (int i = 0; i < 60 && state.Flights.Contains(flight); i++)
            sim.Advance(state.Now.AddMinutes(2));
        Assert.True(!state.Flights.Contains(flight), "(landed)");
        Squadron there = state.Squadrons.Single(s => s.BaseId == "kadena" && s.Airframes.Any(a => a.UnitIni == tomcat));
        Assert.True(there.LeftHullId == hawk.Id && there.Airframes.Count == 4, $"a squadron of their own, hers: {there.Name} ({there.LeftHullId}, {there.Airframes.Count})");
        Assert.True(Career.Away(state, there) && !Career.CommandsSquadron(state, there) && !SquadronRule.Pooled(state, there), "kept apart, Kadena's command");
        foreach (Airframe a in there.Airframes)
            a.Status = AirframeStatus.Ready;
        Assert.True(sim.Rebases.FlyHome(there) == null && state.PendingFlights.Any(p => p.SquadronId == there.Id && p.Rebase?.ToHullId == hawk.Id), "Fly home: back aboard her");
    }
}
