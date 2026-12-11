using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Rework Q2.2) The squadron rule of the player's side: one squadron a type at a base, any nation; arrivals (the
// shipyard's, a landing flight's) merge into it, which keeps its name; a carrier's wing by type; an older save's several of a type made one as
// it loads (the largest's name, airframes as they were, flights in the air re-pointed and landing into it, everything naming the others
// re-pointed). ((1.0.1: the same rule for the AI) Every side's: the enemy's too, its records following.)
internal static class SquadronRuleTests
{
    private const string F15 = "usaf_f-15c", F4 = "usaf_f-4e", F4J = "jasdf_f-4ej";

    private static Squadron Add(CampaignSim sim, string name, string field, int aircraft, string unit = F15, string side = "blue", string nation = null)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = name, SideId = side, BaseId = field, Nation = nation };
        for (int i = 0; i < aircraft; i++)
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = unit, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(squadron);
        return squadron;
    }

    private static void Land(CampaignSim sim, Squadron from, int count, string field, string unit = F15) =>
        sim.Air.LandSortie(from, unit, sim.Catalog.Aircraft(unit).Loadouts[0].Name, from.Airframes.Where(a => a.UnitIni == unit).Take(count).ToList(),
                           new Dictionary<string, int>(), field);

    private static List<Squadron> At(CampaignSim sim, string field, string unit) =>
        sim.State.Squadrons.Where(s => s.BaseId == field && s.Airframes.Any(a => a.UnitIni == unit)).ToList();

    // A landing rebase: aircraft landing at a field that has their type join its squadron (it keeps its name, told), whatever its flag (each
    // aircraft keeps its own); the last of a squadron landing so folds it into the one they joined (no empty squadron left, its reliefs and
    // its record follow). A type none has there: a detachment as before.
    public static void ALandingFlightJoinsItsTypesSquadron()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Squadrons.RemoveAll(s => s.BaseId == "atsugi" || s.BaseId == "misawa");
        Squadron hawks = Add(sim, "Hawks", "atsugi", 4, nation: "US"), owls = Add(sim, "Owls", "misawa", 2, nation: "Japan");
        var relief = new ReliefStation { Id = sim.State.NextId(), BaseId = "atsugi", SquadronId = hawks.Id, UnitIni = F15, LoadoutName = "x", Count = 2, Mission = new GroupMission() };
        sim.State.ReliefStations.Add(relief);
        sim.State.Log.Honours[CampaignLogs.KeyOf(hawks)] = new UnitHonours { Key = CampaignLogs.KeyOf(hawks), Name = hawks.Name, Kills = 3 };
        Land(sim, hawks, 2, "misawa");
        Assert.True(At(sim, "misawa", F15).Single() == owls && owls.Airframes.Count == 4 && hawks.Airframes.Count == 2 && !sim.State.Squadrons.Any(s => s.Name.Contains("det.")),
                    $"they joined Owls ({string.Join(", ", sim.State.Squadrons.Where(s => s.BaseId == "misawa").Select(s => s.Name))})");
        Assert.True(owls.Airframes.Skip(2).All(a => a.Nation == "US" && a.Status == AirframeStatus.Maintenance) && owls.Airframes.Take(2).All(a => a.Nation == null),
                    $"each keeps its flag: {string.Join(",", owls.Airframes.Select(a => a.Nation ?? "-"))}");
        Assert.True(Flags.NationsOf(sim.State, owls).OrderBy(n => n).SequenceEqual(new[] { "Japan", "US" }), "Owls flies two flags");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("Its aircraft joined Owls.")), "told");
        Land(sim, hawks, 2, "misawa");
        Assert.True(!sim.State.Squadrons.Contains(hawks) && owls.Airframes.Count == 6 && relief.SquadronId == owls.Id, "the last of Hawks: folded into Owls, its relief re-pointed");
        Assert.True(sim.State.Log.Honours.TryGetValue(CampaignLogs.KeyOf(owls), out UnitHonours kept) && kept.Kills == 3, "its record merged");
        // A type none has there: a detachment, as before.
        Squadron phantoms = Add(sim, "Phantoms", "atsugi", 3, F4);
        Land(sim, phantoms, 1, "misawa", F4);
        Assert.True(At(sim, "misawa", F4).Single(s => s.ParentId == phantoms.Id).Name == "Phantoms det.", "no F-4E there: a detachment of its own");
        // A flight launched from a squadron of two flags flies most's.
        Assert.True(Flags.OfAirframes(sim.State, owls, F15, owls.Airframes.Skip(2).ToList()) == "US" && Flags.OfAirframes(sim.State, owls, F15, owls.Airframes.Take(3).ToList()) == "Japan",
                    "a flight's flag: most of its aircraft's");
    }

    // The shipyard: aircraft delivered at a field with their type join its squadron (the picked squadron, any other, ignored), whatever its flag;
    // none there: a new squadron, named as before.
    public static void ADeliveryJoinsItsTypesSquadron()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ranks["blue"] = new List<RankDefinition> { new RankDefinition { name = "Captain", renown = 0 } };
            c.catalogue.Add(new CatalogueEntry { unit = F15, side = "blue", nation = "US", tier = 0, aircraft = true });
            c.catalogue.Add(new CatalogueEntry { unit = F4, side = "blue", nation = "US", tier = 0, aircraft = true });
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.yards["US"] = "yokosuka";
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        sim.State.Squadrons.RemoveAll(s => s.BaseId == "atsugi");
        sim.State.Points["blue"] = 100000;
        Squadron eagles = Add(sim, "Eagles", "atsugi", 2, nation: "Japan");
        CatalogueEntry eagle = sim.State.Definition.catalogue.First(e => e.unit == F15), phantom = sim.State.Definition.catalogue.First(e => e.unit == F4);
        Assert.True(sim.Shipyards.JoinsAt(eagle, null).id == "atsugi", "(delivered at Atsugi)");
        Assert.True(sim.Shipyards.Order(eagle) == null && sim.Shipyards.Order(phantom) == null, "ordered");
        for (int i = 0; i < 24 && sim.State.BuildOrders.Any(o => o.SideId == "blue"); i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(6));
        }
        Assert.True(!sim.State.BuildOrders.Any(o => o.SideId == "blue"), "delivered");
        Assert.True(At(sim, "atsugi", F15).Single() == eagles && eagles.Airframes.Count == 2 + Shipyards.AircraftPerOrder
                    && eagles.Airframes.Skip(2).All(a => a.Nation == "US"), $"the F-15s joined Eagles, under their own flag ({eagles.Airframes.Count})");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains($"delivered to Eagles at {sim.State.Base("atsugi").name}")), "told where");
        Squadron formed = At(sim, "atsugi", F4).Single();
        Assert.True(formed != eagles && formed.Name == $"{sim.Catalog.DisplayName(F4)} Squadron, {sim.State.Base("atsugi").name}" && formed.Airframes.All(a => a.Nation == null),
                    $"no F-4E there: a new squadron ({formed.Name})");
    }

    // Aboard a carrier the wing is counted by type: a flight landing aboard adds to its type's count, one entry a type.
    public static void ACarriersWingIsOneATypeAndArrivalsJoinIt()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.Position = new GeoPoint(27.5, 125.0);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        Hull hawk = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
        ShipSpec spec = catalog.Ship(hawk.UnitIni);
        string type = CarrierWings.Full(spec, hawk).First(t => CarrierAir.Eligible(catalog, t.Aircraft)).Aircraft;
        int aboard = CarrierWings.Aboard(spec, hawk).Where(g => g.Aircraft == type).Sum(g => g.Count);
        PendingFlight pending = sim.Deck.Prepare(hawk, type, CarrierAir.Loadouts(catalog, type, spec)[0].Name, 2, "Tomcat 9", launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed ({refused})");
        for (int i = 0; i < 30 && !sim.State.Flights.Any(f => f.Name == "Tomcat 9"); i++)
            sim.Advance(sim.State.Now.AddMinutes(4));
        Flight flight = sim.State.Flights.Single(f => f.Name == "Tomcat 9");
        Assert.True(CarrierWings.Aboard(spec, hawk).Where(g => g.Aircraft == type).Sum(g => g.Count) == aboard - 2, "two launched");
        sim.Air.LandAboard(flight);
        var counted = CarrierWings.Aboard(spec, hawk).Where(g => g.Aircraft == type).ToList();
        Assert.True(counted.Count == 1 && counted[0].Count == aboard && !sim.State.Squadrons.Any(s => s.DetachedFromHullId == hawk.Id), "back in her one count of the type");
    }

    // An older save (the rule's before): three squadrons with F-15s at Atsugi (Big 6, one airborne and one in maintenance; Small 3 under
    // Japan's flag, two arming, a relief, an order, a record; Mixed 2 F-15s and 3 F-4Es), saved and loaded: one F-15 squadron, Big's name, 11
    // airframes as they were (statuses, times, flags); Small folded (everything naming it re-pointed, its record merged), Mixed kept for its
    // F-4Es; the flight in the air untouched, landing into Big; ((1.0.1) the AI's two of a type merged too.)
    public static void AnOlderSaveMergesOnLoad()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        state.Squadrons.RemoveAll(s => s.BaseId == "atsugi");
        Squadron big = Add(sim, "Big", "atsugi", 6, nation: "US"), small = Add(sim, "Small", "atsugi", 3, nation: "Japan"), mixed = Add(sim, "Mixed", "atsugi", 2, nation: "US");
        for (int i = 0; i < 3; i++)
            mixed.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = F4, Status = AirframeStatus.Ready });
        DateTime until = state.Now.AddMinutes(40), ready = state.Now.AddMinutes(25);
        big.Airframes[1].Status = AirframeStatus.Maintenance;
        big.Airframes[1].Until = until;
        // Big's flight in the air.
        var flight = new Flight { Id = state.NextId(), Name = "Viper 1", SideId = "blue", SquadronId = big.Id, UnitIni = F15, LoadoutName = sim.Catalog.Aircraft(F15).Loadouts[0].Name,
                                  Position = state.Position(state.Base("atsugi")), SpeedKnots = 450, FuelNm = 900, MaxFuelNm = 1000 };
        big.Airframes[0].Status = AirframeStatus.Airborne;
        flight.Airframes.Add(big.Airframes[0]);
        state.Flights.Add(flight);
        // Small's arming flight, relief, order and record.
        var pending = new PendingFlight { Id = state.NextId(), Callsign = "Eagle 2", SquadronId = small.Id, UnitIni = F15, LoadoutName = flight.LoadoutName, ReadyAt = ready };
        foreach (Airframe a in small.Airframes.Take(2))
        {
            a.Status = AirframeStatus.Arming;
            a.Until = ready;
            pending.Airframes.Add(a);
        }
        state.PendingFlights.Add(pending);
        state.ReliefStations.Add(new ReliefStation { Id = state.NextId(), BaseId = "atsugi", SquadronId = small.Id, UnitIni = F15, LoadoutName = flight.LoadoutName, Count = 2, Mission = new GroupMission() });
        state.BuildOrders.Add(new BuildOrder { Id = state.NextId(), SideId = "blue", UnitIni = F15, Aircraft = true, SquadronId = small.Id, Count = 4, Days = 30, Ordered = state.Now, Started = state.Now });
        state.Log.Honours[CampaignLogs.KeyOf(small)] = new UnitHonours { Key = CampaignLogs.KeyOf(small), Name = small.Name, Kills = 2 };
        // The AI's two squadrons of a type at one field: ((1.0.1) made one too.)
        Squadron reds = Add(sim, "Red 1", "sokol", 2, "wp_su-15", "red"), reds2 = Add(sim, "Red 2", "sokol", 2, "wp_su-15", "red");

        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Test", PlayerSideId = state.PlayerSideId };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;

        List<Squadron> eagles = loaded.Squadrons.Where(s => s.BaseId == "atsugi" && s.Airframes.Any(a => a.UnitIni == F15)).ToList();
        Squadron merged = eagles.Single();
        Assert.True(merged.Name == "Big" && merged.Airframes.Count == 11 && merged.Airframes.All(a => a.UnitIni == F15), $"one F-15 squadron, Big's name ({merged.Name}, {merged.Airframes.Count})");
        Assert.True(merged.Airframes.Count(a => a.Status == AirframeStatus.Maintenance && a.Until == until) == 1 && merged.Airframes.Count(a => a.Status == AirframeStatus.Arming && a.Until == ready) == 2
                    && merged.Airframes.Count(a => a.Status == AirframeStatus.Airborne) == 1 && merged.Airframes.Count(a => a.Status == AirframeStatus.Ready) == 7, "statuses and times kept");
        Assert.True(merged.Airframes.Count(a => a.Nation == "Japan") == 3 && merged.Airframes.Count(a => a.Nation == null) == 8, "Small's three under Japan's flag still");
        Assert.True(!loaded.Squadrons.Any(s => s.Name == "Small") && loaded.Squadrons.Single(s => s.Name == "Mixed").Airframes.All(a => a.UnitIni == F4)
                    && loaded.Squadrons.Single(s => s.Name == "Mixed").Airframes.Count == 3, "Small folded; Mixed kept for its F-4Es");
        Flight up = loaded.Flights.Single(f => f.Name == "Viper 1");
        Assert.True(up.SquadronId == merged.Id && up.Airframes.Count == 1 && up.Airframes[0].Status == AirframeStatus.Airborne && merged.Airframes.Contains(up.Airframes[0]), "the flight in the air untouched");
        Assert.True(loaded.PendingFlights.Single(p => p.Callsign == "Eagle 2").SquadronId == merged.Id && loaded.ReliefStations.Single().SquadronId == merged.Id
                    && loaded.BuildOrders.Single(o => o.SideId == "blue" && o.UnitIni == F15).SquadronId == merged.Id, "the arming flight, the relief and the order re-pointed");
        Assert.True(loaded.Log.Honours.TryGetValue(CampaignLogs.KeyOf(merged), out UnitHonours record) && record.Kills == 2 && !loaded.Log.Honours.ContainsKey(CampaignLogs.KeyOf(small)),
                    "Small's record merged into Big's");
        Assert.True(loaded.Squadrons.Count(s => s.BaseId == "sokol" && s.SideId == "red" && s.Airframes.Any(a => a.UnitIni == "wp_su-15")) == 1, "the AI's made one too");
        Assert.True(loaded.Flights.All(f => f.SquadronId == 0 || loaded.Squadron(f.SquadronId) != null) && loaded.PendingFlights.All(p => p.CarrierHullId != 0 || loaded.Squadron(p.SquadronId) != null),
                    "nothing names a squadron gone");
        // Saved again: nothing more to merge; the campaign runs on.
        Assert.True(SquadronRule.MergeAll(loaded, again.Catalog) == 0, "merged once");
        // It lands: into Big.
        again.Air.LandAt(up, "atsugi");
        Assert.True(!loaded.Flights.Contains(up) && merged.Airframes.Count == 11 && merged.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 2, "landed into Big");
        for (int i = 0; i < 8; i++)
        {
            loaded.PendingEngagement = null;
            again.Advance(loaded.Now.AddMinutes(10));
        }
        // An alert line at Atsugi arms from the one squadron.
        AlertLine line = again.Alerts.Add("atsugi", F15, flight.LoadoutName, 2, out string why);
        Assert.True(line != null, $"an alert line ({why})");
    }

    // A new campaign starts with the rule: two forces of one type at a field are one squadron.
    public static void ANewCampaignStartsOneAType()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.forces.Add(new ForceDefinition { name = "Kadena Eagles", side = "blue", @base = "kadena", type = ForceType.Air, units = new List<string> { "usaf_f-15c x4", "usn_p-3c x2" } }));
        List<Squadron> kadena = sim.State.Squadrons.Where(s => s.BaseId == "kadena" && s.SideId == "blue").ToList();
        Assert.True(kadena.Count(s => s.Airframes.Any(a => a.UnitIni == F15)) == 1 && kadena.Single(s => s.Airframes.Any(a => a.UnitIni == F15)).Airframes.Count == 16
                    && kadena.Single(s => s.Airframes.Any(a => a.UnitIni == F15)).Name == "18th TFW", $"one F-15 squadron of 16, the 18th TFW ({string.Join(", ", kadena.Select(s => s.Name))})");
        Assert.True(kadena.Single(s => s.Airframes.Any(a => a.UnitIni == "usn_p-3c")).Airframes.All(a => a.UnitIni == "usn_p-3c"), "the P-3Cs a squadron of their own");
    }

    // ((Q2.2) A squadron withdrawn from a field taken joins the receiving field's squadron of its type, which keeps its name though
    // smaller (as a landing flight or a delivery joins it).
    public static void AWithdrawnSquadronJoinsTheReceivingFieldsSquadron()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        BaseDefinition misawa = state.Base("misawa");
        BaseDefinition to = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.id != "misawa" && state.OwnerOf(b.id) == "blue")
            .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), state.Position(misawa))).First();
        state.Squadrons.RemoveAll(s => s.BaseId == "misawa" || s.BaseId == to.id);
        Squadron hawks = Add(sim, "Hawks", "misawa", 6, nation: "US"), locals = Add(sim, "Locals", to.id, 2, nation: "US");
        sim.Invasions.Capture(misawa, "red", new List<GroundUnit>());
        Squadron there = At(sim, to.id, F15).Single();
        Assert.True(there == locals && there.Name == "Locals" && there.Airframes.Count == 8 && !state.Squadrons.Contains(hawks),
                    $"Hawks joined Locals at {to.name} ({string.Join(", ", At(sim, to.id, F15).Select(s => s.Name))})");
        // Merge's own rule: the arriving one keeps its name only where the field has none of its type.
        Squadron owls = Add(sim, "Owls", to.id, 9, F4, nation: "US");
        SquadronRule.Merge(state, sim.Catalog, to.id, new[] { owls });
        Assert.True(owls.Name == "Owls" && state.Squadrons.Contains(owls), "none of its type there: its own name");
    }

    // ((Q2.2) An older save's split left a detachment of one type whose parent, at the field it lands at, flies another: it lands into
    // a new squadron of its type there, never the parent's.)
    public static void ALandingNeverMixesTypes()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        state.Squadrons.RemoveAll(s => s.BaseId == "atsugi" || s.BaseId == "misawa");
        Squadron parent = Add(sim, "Parent", "misawa", 4, F4, nation: "US");
        Squadron det = Add(sim, "Parent det.", "atsugi", 2, nation: "US");
        det.ParentId = parent.Id;
        Land(sim, det, 2, "misawa");
        Squadron eagles = At(sim, "misawa", F15).Single();
        Assert.True(eagles != parent && parent.Airframes.All(a => a.UnitIni == F4) && eagles.Airframes.Count == 2
                    && eagles.Name == $"{sim.Catalog.DisplayName(F15)} Squadron, {state.Base("misawa").name}" && !state.Squadrons.Contains(det),
                    $"a squadron of its own ({eagles.Name}); Parent all F-4Es");
    }

    // ((Q2.2) The loss log records each aircraft's own flag: a squadron of two nations lost whole, a line for each.)
    public static void LossesRecordEachAircraftsFlag()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        Squadron owls = Add(sim, "Owls", "misawa", 2, nation: "Japan"), hawks = Add(sim, "Hawks", "atsugi", 3, nation: "US");
        foreach (Airframe a in hawks.Airframes.ToList())
            SquadronRule.Move(state, a, hawks, owls);
        CampaignLogs.SquadronLost(state, sim.Catalog, owls, "Misawa fell", "Misawa");
        var lines = state.Log.Losses.Where(l => l.Unit == "Owls").ToList();
        Assert.True(lines.Count == 2 && lines.Single(l => l.Nation == "Japan").Count == 2 && lines.Single(l => l.Nation == "US").Count == 3,
                    $"by flag: {string.Join(", ", lines.Select(l => $"{l.Count} {l.Nation}"))}");
    }

    // ((Q2.2) The Shipyard offers the player no squadron choice: SquadronsFor is the one squadron a delivery joins
    // (SquadronRule.TypeAt), a carrier's wing ashore of the type beside it not offered.
    public static void TheShipyardOffersTheOneSquadronADeliveryJoins()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.catalogue.Add(new CatalogueEntry { unit = F15, side = "blue", nation = "US", tier = 0, aircraft = true });
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.yards["US"] = "yokosuka";
        });
        CampaignState state = sim.State;
        state.Squadrons.RemoveAll(s => s.BaseId == "atsugi");
        Squadron eagles = Add(sim, "Eagles", "atsugi", 2, nation: "Japan");
        Squadron wing = Add(sim, "Kitty Hawk air wing det.", "atsugi", 2, nation: "US");
        wing.DetachedFromHullId = 1;
        CatalogueEntry eagle = state.Definition.catalogue.First(e => e.unit == F15);
        List<Squadron> offered = sim.Shipyards.SquadronsFor(eagle);
        Assert.True(offered.Count == 1 && offered[0] == eagles && offered[0] == SquadronRule.TypeAt(state, "atsugi", "blue", F15), $"one: {string.Join(", ", offered.Select(s => s.Name))}");
    }

    // --- Every side's (1.0.1: the data changed, the enemy one squadron a type too, the same rule for the AI) ---------------

    // East Asia, red taken over: the game master's air arrival at a field where red has a squadron of the type joins it (no new squadron), its
    // aircraft its own (Airframe.CastAdded), the squadron's record of its own aircraft unchanged; born in the air, its flight is only the new
    // aircraft. Over the cap its own leave first, the record untouched; then the side's own, the record lowered.
    public static void AnEnemyArrivalJoinsItsTypesSquadron()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory("red");
        Squadron host = state.Squadrons.Where(s => s.SideId == "red" && SquadronRule.Pooled(s) && s.ParentId == 0 && s.Airframes.Count >= 2 && state.Base(s.BaseId)?.kind == BaseKind.AirBase
                                                   && sim.Catalog.Aircraft(s.Airframes[0].UnitIni) is AircraftSpec spec && spec.Loadouts.Count > 0)
            .OrderBy(s => s.Id).First();
        string unit = host.Airframes[0].UnitIni;
        BaseDefinition field = state.Base(host.BaseId);
        int before = host.Airframes.Count, squadrons = state.Squadrons.Count;
        ai.Squadrons[host.Id] = new SquadronRecord { Type = unit, Start = before, Seen = before };
        var (joined, flight) = sim.AI.Cast.MakeAir("red", field, unit, sim.Catalog.Aircraft(unit).Loadouts[0].Name, 3);
        Assert.True(joined == host && state.Squadrons.Count == squadrons && host.Airframes.Count == before + 3 && flight == null,
                    $"joined {host.Name} ({joined?.Name}, {state.Squadrons.Count - squadrons} new squadrons)");
        Assert.True(host.Airframes.Count(a => a.CastAdded) == 3 && SquadronRule.TypeAt(state, field.id, "red", unit) == host && state.Squadrons.Count(s => s.SideId == "red" && s.BaseId == field.id
                    && s.Airframes.Any(a => a.UnitIni == unit) && SquadronRule.Pooled(s)) == 1, "its aircraft its own, one squadron of the type there");
        GeoPoint spot = state.Position(field);
        var (again, up) = sim.AI.Cast.MakeAir("red", field, unit, sim.Catalog.Aircraft(unit).Loadouts[0].Name, 2, spot, 0, "Born");
        Assert.True(again == host && up != null && up.Airframes.Count == 2 && up.Airframes.All(a => a.CastAdded) && host.Airframes.Count(a => a.Status == AirframeStatus.Airborne) == 2,
                    $"born in the air: only the new aircraft fly ({up?.Airframes.Count})");
        state.Flights.Remove(up);
        foreach (Airframe a in up.Airframes)
            host.Airframes.Remove(a);
        // (The trim's way: its own first, the record untouched; then the side's, the record lowered by them.)
        Assert.True(sim.AI.Cast.RemoveSquadronQuietly(host, 3, cast: true) == null && host.Airframes.Count == before && host.Airframes.All(a => !a.CastAdded)
                    && ai.Squadrons[host.Id].Start == before, $"its own leave first, the record untouched ({ai.Squadrons[host.Id].Start})");
        Assert.True(sim.AI.Cast.RemoveSquadronQuietly(host, 1, cast: false) == null && ai.Squadrons[host.Id].Start == before - 1, "the side's own: the record lowered");
    }

    // An older save of the enemy's: two squadrons of one type at one field (Red 1, 4 aircraft, the game master's record 6 at the start and 4
    // seen; Red 2, 2, its record 3 and 2, an air task, its last mission) become one as it loads, the larger's name: its aircraft 6, the record
    // 9 at the start and 6 seen (nothing given back twice, no loss read), the task and the last mission re-pointed to it.
    public static void AnOlderSavesTwoEnemySquadronsOfATypeBecomeOne()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        state.Squadrons.RemoveAll(s => s.BaseId == "sokol");
        Squadron one = Add(sim, "Red 1", "sokol", 4, "wp_su-15", "red"), two = Add(sim, "Red 2", "sokol", 2, "wp_su-15", "red");
        SideAiState ai = sim.AI.Memory("red");
        ai.Squadrons[one.Id] = new SquadronRecord { Type = "wp_su-15", Start = 6, Seen = 4 };
        ai.Squadrons[two.Id] = new SquadronRecord { Type = "wp_su-15", Start = 3, Seen = 2 };
        DateTime flew = state.Now.AddHours(-1);
        ai.SquadronFlew[two.Id] = flew;
        ai.Tasks.Add(new AirMissionTask { Id = state.NextId(), Mission = AirMission.Cap, SquadronId = two.Id, UnitIni = "wp_su-15", Count = 2, Callsign = "Cap", Since = state.Now });
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Test", PlayerSideId = state.PlayerSideId };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        var resumed = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        List<Squadron> reds = loaded.Squadrons.Where(s => s.BaseId == "sokol" && s.SideId == "red").ToList();
        Squadron merged = reds.Count == 1 ? reds[0] : null;
        Assert.True(merged != null && merged.Name == "Red 1" && merged.Airframes.Count == 6, $"one squadron, Red 1's name ({string.Join(", ", reds.Select(s => $"{s.Name} {s.Airframes.Count}"))})");
        SideAiState after = resumed.AI.Memory("red");
        Assert.True(after.Squadrons.TryGetValue(merged.Id, out SquadronRecord record) && record.Start == 9 && record.Seen == 6 && !after.Squadrons.ContainsKey(two.Id),
                    $"the records one: {record?.Start} at the start, {record?.Seen} seen");
        Assert.True(after.Tasks.OfType<AirMissionTask>().Single(t => t.Callsign == "Cap").SquadronId == merged.Id, "the air task re-pointed");
        Assert.True(after.SquadronFlew.TryGetValue(merged.Id, out DateTime last) && last == flew && !after.SquadronFlew.ContainsKey(two.Id), "its last mission re-pointed");
        Assert.True(SquadronRule.MergeAll(loaded, resumed.Catalog) == 0, "merged once");
    }

    // --- Probes on the rule for every side (a reload turned the side's own aircraft into the game master's) ------------

    private const string Su15 = "wp_su-15";

    private static BaseDefinition RedField(CampaignState state, string not) =>
        state.Definition.bases.First(b => b.kind == BaseKind.AirBase && b.id != not && state.OwnerOf(b.id) == "red");

    private static CampaignState Reloaded(CampaignSim sim, out CampaignSim resumed)
    {
        CampaignState state = sim.State;
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Test", PlayerSideId = state.PlayerSideId };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        resumed = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        return loaded;
    }

    // A game master arrival forms a squadron at Sokol (no Su-15 there), its aircraft its own and the squadron unflagged; one of red's own
    // Su-15s lands there and joins it (the rule): saved and loaded, red's own aircraft is still red's own.
    public static void OwnAircraftInACastSquadronSurvivesReload()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        state.Squadrons.RemoveAll(s => s.BaseId == "sokol");
        var (cast, _) = sim.AI.Cast.MakeAir("red", state.Base("sokol"), Su15, null, 2);
        Assert.True(cast != null && !cast.CastAdded && cast.Airframes.Count == 2 && cast.Airframes.All(a => a.CastAdded), "(a squadron of two arrivals: the aircraft flagged, not the squadron)");
        BaseDefinition other = RedField(state, "sokol");
        var own = new Squadron { Id = state.NextId(), Name = "Red own", SideId = "red", BaseId = other.id };
        for (int i = 0; i < 3; i++)
            own.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = Su15, Status = AirframeStatus.Ready });
        state.Squadrons.Add(own);
        Airframe lander = own.Airframes[0];
        sim.Air.LandSortie(own, Su15, sim.Catalog.Aircraft(Su15).Loadouts[0].Name, new List<Airframe> { lander }, new Dictionary<string, int>(), "sokol");
        Assert.True(cast.Airframes.Contains(lander) && !lander.CastAdded, $"(landed into that squadron, still red's own: in {state.Squadrons.FirstOrDefault(s => s.Airframes.Contains(lander))?.Name})");
        CampaignState loaded = Reloaded(sim, out _);
        Assert.True(!loaded.Squadrons.SelectMany(s => s.Airframes).First(a => a.Id == lander.Id).CastAdded, "red's own aircraft still red's own after the reload");
        Assert.True(loaded.Squadrons.SelectMany(s => s.Airframes).Count(a => a.CastAdded) == 2, "the two arrivals still the game master's");
    }

    // Red's A (4 Su-15s at another field) lands 2 at Sokol where its B (3 Su-15s) is: the records follow (A 2, B 5); nothing given back; the two
    // fly home again to A's field (no B there): still nothing given back.
    public static void AnAiLandingAwayMovesItsRecord()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory("red");
        ai.TakenOver = true;
        state.Squadrons.RemoveAll(s => s.BaseId == "sokol" || s.SideId == "red" && s.Airframes.Any(a => a.UnitIni == Su15));
        BaseDefinition other = RedField(state, "sokol");
        Squadron A = new Squadron { Id = state.NextId(), Name = "A", SideId = "red", BaseId = other.id }, B = new Squadron { Id = state.NextId(), Name = "B", SideId = "red", BaseId = "sokol" };
        for (int i = 0; i < 4; i++)
            A.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = Su15, Status = AirframeStatus.Ready });
        for (int i = 0; i < 3; i++)
            B.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = Su15, Status = AirframeStatus.Ready });
        state.Squadrons.Add(A);
        state.Squadrons.Add(B);
        sim.AI.Cast.Run("red", ai);
        Assert.True(ai.Squadrons[A.Id].Start == 4 && ai.Squadrons[B.Id].Start == 3, "(records)");
        List<Airframe> two = A.Airframes.Take(2).ToList();
        string loadout = sim.Catalog.Aircraft(Su15).Loadouts[0].Name;
        sim.Air.LandSortie(A, Su15, loadout, two, new Dictionary<string, int>(), "sokol");
        Assert.True(B.Airframes.Count == 5 && A.Airframes.Count == 2, $"(joined B: A {A.Airframes.Count}, B {B.Airframes.Count})");
        Assert.True(ai.Squadrons[A.Id].Start == 2 && ai.Squadrons[A.Id].Seen == 2 && ai.Squadrons[B.Id].Start == 5 && ai.Squadrons[B.Id].Seen == 5,
                    $"records: A {ai.Squadrons[A.Id].Start}/{ai.Squadrons[A.Id].Seen}, B {ai.Squadrons[B.Id].Start}/{ai.Squadrons[B.Id].Seen}");
        int Red() => state.Squadrons.Where(s => s.SideId == "red").Sum(s => s.Airframes.Count);
        int total = Red();
        sim.AI.Cast.Run("red", ai);
        sim.AI.Cast.AircraftBack("red", ai, 0);
        Assert.True(Red() == total, "nothing given back");
        foreach (Airframe a in two)
            a.Status = AirframeStatus.Ready;
        sim.Air.LandSortie(B, Su15, loadout, two, new Dictionary<string, int>(), other.id);
        sim.AI.Cast.Run("red", ai);
        sim.AI.Cast.AircraftBack("red", ai, 0);
        Assert.True(Red() == total && A.Airframes.Count == 4, $"back home: nothing given back (A {A.Airframes.Count}, B {B.Airframes.Count}, total {Red()} of {total})");
    }

    // The game master's records kept (Cast.Run) before red's own Su-15 lands in a squadron of its arrivals: neither at once nor after a reload
    // does AircraftBack give an aircraft back.
    public static void AReloadGivesNoAircraftBack()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        SideAiState ai = sim.AI.Memory("red");
        ai.TakenOver = true;
        state.Squadrons.RemoveAll(s => s.BaseId == "sokol");
        BaseDefinition other = RedField(state, "sokol");
        var own = new Squadron { Id = state.NextId(), Name = "Red own", SideId = "red", BaseId = other.id };
        for (int i = 0; i < 3; i++)
            own.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = Su15, Status = AirframeStatus.Ready });
        state.Squadrons.Add(own);
        sim.AI.Cast.Run("red", ai);
        Assert.True(ai.Squadrons.ContainsKey(own.Id), "(a record of red's own squadron)");
        sim.AI.Cast.MakeAir("red", state.Base("sokol"), Su15, null, 2);
        Airframe lander = own.Airframes[0];
        sim.Air.LandSortie(own, Su15, sim.Catalog.Aircraft(Su15).Loadouts[0].Name, new List<Airframe> { lander }, new Dictionary<string, int>(), "sokol");
        int before = state.Squadrons.Where(s => s.SideId == "red").Sum(s => s.Airframes.Count);
        sim.AI.Cast.AircraftBack("red", ai, 0);
        int unreloaded = state.Squadrons.Where(s => s.SideId == "red").Sum(s => s.Airframes.Count);
        CampaignState loaded = Reloaded(sim, out CampaignSim resumed);
        SideAiState after = resumed.AI.Memory("red");
        resumed.AI.Cast.Run("red", after);
        resumed.AI.Cast.AircraftBack("red", after, 0);
        int reloaded = loaded.Squadrons.Where(s => s.SideId == "red").Sum(s => s.Airframes.Count);
        Assert.True(unreloaded == before && reloaded == before, $"red's aircraft: {before} before, {unreloaded} after AircraftBack unreloaded, {reloaded} after a reload and AircraftBack");
    }
}
