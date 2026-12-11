using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Airlift (0.17; 0.20: the depots' fleets, flown for the player only when it orders one, by need for the enemy AI).
internal static class AirliftTests
{
    // Yokosuka a depot, NAF Atsugi its airfield (its fleet's: four C-141Bs); Vladivostok one, Knevichi its airfield (four
    // Il-62s).
    private static CampaignSim World(System.Action<CampaignDefinition> edit = null) => TestWorld.NewSim(c =>
    {
        c.Base("yokosuka").depot = true;
        c.Base("atsugi").port = "yokosuka";
        c.Base("vladivostok").depot = true;
        c.Base("knevichi").port = "vladivostok";
        edit?.Invoke(c);
    });

    // Misawa (a lone airfield 330 nm from Atsugi) made a High-priority airfield out of missiles, its fuel at its target
    // (its garrison full unless `troops`), NAF Atsugi with 200 missiles to spare, Yokosuka with nothing beyond its own
    // target (none for Atsugi by road: what an airlift takes, and brings back, is all that changes there), and no other
    // High-priority base. The enemy's planning frozen.
    private static (CampaignSim Sim, BaseDefinition Misawa, Squadron Fleet) Short(bool troops = false, System.Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = World(edit);
        CampaignState state = sim.State;
        BaseDefinition misawa = state.Definition.Base("misawa");
        foreach (BaseDefinition b in state.Definition.bases)
            state.SupplyPriorities[b.id] = SupplyPriority.Medium;
        state.SupplyPriorities["misawa"] = SupplyPriority.High;
        state.StockOf("misawa").Ammo["AirToAir"] = 0;
        state.StockOf("misawa").JetFuelT = state.TargetOf("misawa").JetFuelT;
        state.Garrisons["misawa"] = troops ? 1 : Invasions.FullGarrison(state.Definition, misawa);
        state.StockOf("atsugi").Add("AirToAir", state.TargetOf("atsugi").AmmoOf("AirToAir") - state.StockOf("atsugi").AmmoOf("AirToAir") + 200);
        BaseStock depot = state.StockOf("yokosuka"), target = state.TargetOf("yokosuka");
        depot.JetFuelT = System.Math.Min(depot.JetFuelT, target.JetFuelT);
        foreach (string key in depot.Ammo.Keys.ToList())
            depot.Ammo[key] = System.Math.Min(depot.Ammo[key], target.AmmoOf(key));
        foreach (var ai in state.AiSides.Values)
            ai.NextPlan = ai.NextReact = System.DateTime.MaxValue;
        return (sim, misawa, sim.Airlift.FleetOf(state.Definition.Base("yokosuka")));
    }

    // The campaign on in `step`-minute steps for `hours` (contacts aren't these tests': the clock runs on).
    private static void Run(CampaignSim sim, double hours, int step = 10)
    {
        System.DateTime until = sim.State.Now.AddHours(hours);
        while (sim.State.Now < until)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(step));
        }
    }

    private static Flight Transport(CampaignSim sim, Squadron fleet) => sim.State.Flights.SingleOrDefault(f => f.SquadronId == fleet.Id);

    private static PendingFlight Ordered(CampaignSim sim, BaseDefinition to)
    {
        string refused = sim.Airlift.Request("blue", to, out _);
        Assert.True(refused == null, $"(ordered to {to.name}: {refused})");
        return sim.State.PendingFlights.Single(p => p.Airlift?.ToBaseId == to.id);
    }

    // Each depot keeps a fleet at its airfield, of its nation's transports (convoys "airlifts"), a squadron of its own,
    // with their stores at the field; no other base has one.
    public static void EachDepotKeepsAFleet()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        Squadron blue = sim.Airlift.FleetOf(state.Definition.Base("yokosuka")), red = sim.Airlift.FleetOf(state.Definition.Base("vladivostok"));
        Assert.True(blue != null && blue.BaseId == "atsugi" && blue.SideId == "blue" && blue.Name == "Yokosuka Airlift"
                    && blue.Airframes.Count == Airlift.FlightSize && blue.Airframes.All(a => a.UnitIni == "usaf_c-141b"), "Yokosuka's: four C-141Bs at Atsugi");
        Assert.True(red != null && red.BaseId == "knevichi" && red.Airframes.Count == Airlift.FlightSize && red.Airframes.All(a => a.UnitIni == "civ_il-62"),
            "Vladivostok's: four Il-62s at Knevichi");
        Assert.True(state.Squadrons.Count(s => s.AirliftOf != null) == 2, "none elsewhere");
        Assert.True(state.TargetOf("atsugi").JetFuelT > TestWorld.NewSim().State.TargetOf("atsugi").JetFuelT, "their stores at Atsugi");
    }

    // The player's fleet flies only when ordered (none by itself to a High-priority base short of missiles); ordered, it
    // flies them in from its field's spare (as many aircraft as the load needs), delivers them, and flies home.
    public static void ThePlayersAirliftFliesOnlyWhenOrdered()
    {
        var (sim, misawa, fleet) = Short();
        Run(sim, Airlift.PlanHours + 0.5);
        Assert.True(!sim.State.PendingFlights.Any(p => p.SquadronId == fleet.Id) && Transport(sim, fleet) == null, "nothing by itself");
        int spare = sim.State.StockOf("atsugi").AmmoOf("AirToAir");
        PendingFlight pending = Ordered(sim, misawa);
        Assert.True(pending.SquadronId == fleet.Id && pending.Airlift.Manual && pending.Airlift.Cargo.AmmoOf("AirToAir") > 0 && pending.Airlift.Troops == 0,
            $"an airlift of missiles for Misawa ({pending.Airlift.Cargo.AmmoOf("AirToAir")})");
        int carried = pending.Airlift.Cargo.AmmoOf("AirToAir");
        Assert.True(sim.State.StockOf("atsugi").AmmoOf("AirToAir") == spare - carried, "taken from Atsugi's spare");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Airlift: Reach ")), "announced, a MAC callsign");
        Run(sim, 1.1);
        Flight flight = Transport(sim, fleet);
        Assert.True(flight?.Airlift != null && !sim.Air.Homebound(flight), "airborne with its load, and it can be met on the way");
        Assert.True(sim.Missions.Course(flight, sim.State.Position(sim.State.Definition.Base("chitose")), append: false) != null, "it keeps its course");
        Run(sim, 2);
        Assert.True(sim.State.StockOf("misawa").AmmoOf("AirToAir") == carried, $"delivered ({sim.State.StockOf("misawa").AmmoOf("AirToAir")} of {carried})");
        flight = Transport(sim, fleet);
        Assert.True(flight == null || flight.Returning && flight.Airlift == null, "on its way home, empty");
        Run(sim, 2);
        Assert.True(Transport(sim, fleet) == null && fleet.Airframes.All(a => a.Status != AirframeStatus.Airborne), "home");
    }

    // A garrison short of strength: troops first, then missiles in the aircraft left over.
    public static void TroopsGoFirst()
    {
        var (sim, misawa, _) = Short(troops: true);
        double full = Invasions.FullGarrison(sim.State.Definition, misawa);
        AirliftLoad load = Ordered(sim, misawa).Airlift;
        double each = Airlift.PayloadT("usaf_c-141b") * Airlift.TroopsPerT;
        Assert.True(load.Troops > 0 && load.Troops <= full - 1 + 0.01 && load.Airframes == 4 && load.Cargo.AmmoOf("AirToAir") > 0,
            $"troops ({load.Troops:0.##}) and missiles ({load.Cargo.AmmoOf("AirToAir")}) in {load.Airframes} aircraft ({each:0.##} garrison each)");
        Run(sim, 3.5);
        Assert.InRange(sim.State.GarrisonOf("misawa"), 1 + load.Troops - 0.01, full, $"the garrison reinforced ({sim.State.GarrisonOf("misawa"):0.##})");
    }

    // A lone airfield short of aviation fuel (no port, no convoy can bring it): the airlift flies it in, from the spare at
    // the fleet's field and its depot, the worst short first.
    public static void ALoneAirfieldGetsAviationFuel()
    {
        var (sim, misawa, fleet) = Short();
        CampaignState state = sim.State;
        state.StockOf("misawa").Ammo["AirToAir"] = state.TargetOf("misawa").AmmoOf("AirToAir");
        state.StockOf("misawa").JetFuelT = 0;
        state.StockOf("atsugi").JetFuelT = state.TargetOf("atsugi").JetFuelT + 20;
        state.StockOf("yokosuka").JetFuelT = state.TargetOf("yokosuka").JetFuelT + 500;
        double yokosuka = state.StockOf("yokosuka").JetFuelT;
        AirliftLoad load = Ordered(sim, misawa).Airlift;
        double fuel = load.Cargo.JetFuelT;
        Assert.True(fuel >= Airlift.PayloadT("usaf_c-141b") && load.From.TryGetValue("yokosuka", out BaseStock from) && from.JetFuelT > 0
                    && System.Math.Abs(state.StockOf("yokosuka").JetFuelT - (yokosuka - from.JetFuelT)) < 0.01,
            $"aviation fuel first ({fuel:0} t, {string.Join(", ", load.From.Select(f => $"{f.Key} {f.Value.JetFuelT:0} t"))})");
        Assert.True(state.Messages.Any(m => m.Text.Contains("t of aviation fuel")), "told");
        Run(sim, 3.5);
        Assert.True(state.StockOf("misawa").JetFuelT >= fuel - 0.01, $"delivered into Misawa's stock ({state.StockOf("misawa").JetFuelT:0} t of {fuel:0})");
    }

    // Transports shot down on the way: what arrives is what the rest carry.
    public static void LossesCutTheLoad()
    {
        var (sim, misawa, fleet) = Short(troops: true);
        Ordered(sim, misawa);
        Run(sim, 1.1);
        Flight flight = Transport(sim, fleet);
        AirliftLoad load = flight.Airlift;
        double garrison = sim.State.GarrisonOf("misawa");
        int lost = flight.Airframes.Count / 2;
        foreach (Airframe a in flight.Airframes.Take(lost).ToList())
        {
            flight.Airframes.Remove(a);
            fleet.Airframes.Remove(a);
        }
        double share = (double)flight.Airframes.Count / load.Airframes;
        Run(sim, 2);
        Assert.InRange(sim.State.StockOf("misawa").AmmoOf("AirToAir"), (int)(load.Cargo.AmmoOf("AirToAir") * share) - 1, (int)(load.Cargo.AmmoOf("AirToAir") * share), "half the missiles");
        Assert.InRange(sim.State.GarrisonOf("misawa") - garrison, load.Troops * share - 0.05, load.Troops * share + 0.05, "half the troops");
    }

    // Its field lost on the way: the transports turn for home with the load, back into stock where they land.
    public static void FieldLostOnTheWayBringsTheLoadHome()
    {
        var (sim, misawa, fleet) = Short();
        int before = sim.State.StockOf("atsugi").AmmoOf("AirToAir");
        Ordered(sim, misawa);
        Run(sim, 1.1);
        Flight flight = Transport(sim, fleet);
        int carried = flight.Airlift.Cargo.AmmoOf("AirToAir");
        sim.State.BaseOwner["misawa"] = "red";
        Run(sim, 0.2);
        Assert.True(flight.Returning && flight.LandingBaseId == "atsugi", $"home ({flight.ReturnReason})");
        Run(sim, 3);
        Assert.True(sim.State.StockOf("atsugi").AmmoOf("AirToAir") == before && !sim.State.Flights.Contains(flight), $"the load back at Atsugi ({carried} flown back)");
    }

    // The player orders one wherever it is needed, not only to High-priority bases; one at a time to a base, none to an
    // enemy's, and none with no transports ready.
    public static void TheOrdersRefusals()
    {
        var (sim, misawa, fleet) = Short(troops: true);
        sim.State.SupplyPriorities["misawa"] = SupplyPriority.Low;
        PendingFlight pending = Ordered(sim, misawa);
        Assert.True(pending.Airlift.Airframes == Airlift.FlightSize, "the whole flight for troops and missiles");
        Assert.True(sim.Airlift.Request("blue", misawa, out _) is string twice && twice.Contains("already on its way"), "one at a time");
        Assert.True(sim.Airlift.Request("blue", sim.State.Definition.Base("sokol"), out _) != null, "not to an enemy base");
        sim.State.Garrisons["wake"] = 0.5;
        Assert.True(sim.Airlift.Request("blue", sim.State.Definition.Base("wake"), out _) is string none && none.Contains("No airlift ready"), "its transports all arming");
    }

    // A base out of reach (no round trip, no fuel there to refuel) gets none; with fuel to refuel there, it does.
    public static void ReachCountsTheWayBackOrAFill()
    {
        var (sim, _, _) = Short();
        BaseDefinition wake = sim.State.Definition.Base("wake");
        sim.State.Garrisons["wake"] = 0.5;
        sim.State.StockOf("wake").JetFuelT = 0;
        double nm = GeoPoint.DistanceNm(sim.State.Position(sim.State.Definition.Base("atsugi")), sim.State.Position(wake));
        Assert.True(nm * 2 > 2500 && nm < 2300, $"(Wake {nm:0} nm from Atsugi)");
        string refused = sim.Airlift.Request("blue", wake, out _);
        Assert.True(refused != null && refused.Contains("out of reach"), refused);
        sim.State.StockOf("wake").JetFuelT = 1000;
        Assert.True(sim.Airlift.Request("blue", wake, out _) == null, "with fuel there to fly home");
    }

    // The Airlifts tab's list: our bases an airlift can serve that lack something, with what, the fleet that would fly
    // and the danger on the way; not the depots nor their airfields. A dangerous way (Misawa made Red's, on the way to
    // Chitose) is shown, and the order flies all the same, warned.
    public static void DestinationsAndDangers()
    {
        var (sim, misawa, fleet) = Short();
        var list = sim.Airlift.Destinations("blue");
        var entry = list.SingleOrDefault(d => d.Base.id == "misawa");
        Assert.True(entry.Base != null && entry.From == fleet && entry.Field.id == "misawa" && entry.Lack.Contains("munitions") && entry.Danger == null,
            $"Misawa: {entry.Lack}, from {entry.From?.Name}");
        Assert.True(!list.Any(d => d.Base.id == "yokosuka" || d.Base.id == "atsugi"), "not the depot, nor its airfield");
        BaseDefinition chitose = sim.State.Definition.Base("chitose");
        sim.State.StockOf("chitose").Ammo["AirToAir"] = 0;
        sim.State.BaseOwner["misawa"] = "red";
        var way = sim.Airlift.Destinations("blue").Single(d => d.Base.id == "chitose");
        Assert.True(way.Danger != null && way.Danger.Contains("Misawa"), $"the danger shown: {way.Danger}");
        Run(sim, Airlift.PlanHours + 0.5);
        Assert.True(!sim.State.PendingFlights.Any(p => p.SquadronId == fleet.Id), "nothing by itself");
        Assert.True(sim.Airlift.Request("blue", chitose, out string warning) == null && warning != null && warning.Contains("Misawa"), $"sent, warned: {warning}");
    }

    // Transports lost are never made good for the player (it has to buy them again, no automatic regen); the AI's
    // depot gets one every RefitDays, told when it is whole again.
    public static void OnlyTheEnemysLostTransportsAreMadeGood()
    {
        CampaignSim sim = World();
        Squadron blue = sim.Airlift.FleetOf(sim.State.Definition.Base("yokosuka")), red = sim.Airlift.FleetOf(sim.State.Definition.Base("vladivostok"));
        blue.Airframes.RemoveRange(0, 2);
        red.Airframes.RemoveRange(0, 2);
        Run(sim, Airlift.RefitDays * 24 + 1, step: 60);
        Assert.True(blue.Airframes.Count == 2 && red.Airframes.Count == 3, $"the AI's one ({blue.Airframes.Count}, {red.Airframes.Count})");
        Run(sim, Airlift.RefitDays * 1.5 * 24 + 1, step: 60);
        Assert.True(blue.Airframes.Count == 2 && red.Airframes.Count == 4, $"the AI's whole, ours not ({blue.Airframes.Count}, {red.Airframes.Count})");
        Assert.True(sim.State.Messages.Any(m => m.Text == "Vladivostok Airlift is back to full strength.") && !sim.State.AirliftsDue.ContainsKey("yokosuka"), "told; nothing due for us");
    }

    // All a depot's transports lost: the player's has none (it buys a flight, NewAirliftCost points), the AI's forms
    // again after ReformDays.
    public static void AFleetLostWholeIsGoneForThePlayer()
    {
        CampaignSim sim = World();
        BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
        Squadron blue = sim.Airlift.FleetOf(yokosuka), red = sim.Airlift.FleetOf(sim.State.Definition.Base("vladivostok"));
        blue.Airframes.Clear();
        red.Airframes.Clear();
        Run(sim, Airlift.ReformDays * 24 + 2, step: 60);
        Assert.True(red.Airframes.Count == Airlift.FlightSize, $"the AI's formed again ({red.Airframes.Count})");
        Assert.True(blue.Airframes.Count == 0 && sim.Airlift.Request("blue", sim.State.Definition.Base("misawa"), out _) == "We have no airlift transports.", "the player's gone");
        sim.State.BaseOwner["yokosuka"] = "red";
        Run(sim, 1, step: 60);
        sim.State.BaseOwner["yokosuka"] = "blue";
        Run(sim, Airlift.ReformDays * 24 + 1, step: 60);
        Assert.True(!sim.State.Squadrons.Any(s => s.AirliftOf == "yokosuka" && s.SideId == "red") && blue.Airframes.Count == 0, "taken and retaken: none for either side");
        sim.State.Points["blue"] = Airlift.NewAirliftCost - 1;
        Assert.True(sim.Airlift.BuyAt("blue", yokosuka) != null, "not without the points");
        sim.State.Points["blue"] = 500;
        blue = sim.Airlift.FleetOf(yokosuka) ?? blue;
        Assert.True(sim.Airlift.BuyAt("blue", yokosuka) == null && sim.State.Points["blue"] == 500 - Airlift.NewAirliftCost
                    && (blue = sim.Airlift.FleetOf(yokosuka)).Airframes.Count == Airlift.FlightSize, "bought: a flight");
        Assert.True(sim.Airlift.BuyAt("blue", sim.State.Definition.Base("misawa")) != null, "only at a depot");
        blue.Airframes.RemoveAt(0);
        Run(sim, Airlift.RefitDays * 24 + 2, step: 60);
        Assert.True(blue.Airframes.Count == Airlift.FlightSize - 1, $"one lost: not made good ({blue.Airframes.Count})");
    }

    // A flight bought where a fleet is: two airlifts at a time from that depot.
    public static void ABoughtFlightFliesAnotherAirlift()
    {
        var (sim, misawa, fleet) = Short(troops: true);
        Assert.True(sim.Airlift.BuyAt("blue", sim.State.Definition.Base("yokosuka")) == null && fleet.Airframes.Count == 2 * Airlift.FlightSize, "eight transports");
        Ordered(sim, misawa);
        sim.State.Garrisons["wake"] = 0.5;
        sim.State.StockOf("wake").JetFuelT = 1000;
        Assert.True(Ordered(sim, sim.State.Definition.Base("wake")).SquadronId == fleet.Id, "a second airlift at once");
    }

    // A depot lost: its fleet goes to the nearest depot of its side, into the fleet there if it has one; with none left,
    // it is lost.
    public static void ADepotLostSendsItsFleetToAnother()
    {
        CampaignSim sim = World(c => { c.Base("guam").depot = true; c.Base("andersen").port = "guam"; });
        CampaignState state = sim.State;
        Squadron yokosuka = sim.Airlift.FleetOf(state.Definition.Base("yokosuka")), guam = sim.Airlift.FleetOf(state.Definition.Base("guam"));
        Assert.True(guam?.BaseId == "andersen", "(Guam's at Andersen)");
        state.BaseOwner["yokosuka"] = "red";
        Run(sim, 0.2);
        Assert.True(!state.Squadrons.Contains(yokosuka) && guam.Airframes.Count == 2 * Airlift.FlightSize, $"into Guam's fleet ({guam.Airframes.Count})");
        state.BaseOwner["guam"] = "red";
        Run(sim, 0.2);
        Assert.True(!state.Squadrons.Any(s => s.AirliftOf != null && s.SideId == "blue") && state.Messages.Any(m => m.Text.Contains("its transports are lost")), "none left: lost");
    }

    // The depot's airfield taken (Atsugi, by an invasion): its transports withdraw with the other squadrons, then go on to
    // the nearest depot left (Guam, at Andersen), their stores' target with them, none left at the airfield they withdrew
    // to (the other squadrons there taken out: theirs move too).
    public static void ADepotsAirfieldTakenSendsItsTransportsOn()
    {
        CampaignSim sim = World(c => { c.Base("guam").depot = true; c.Base("andersen").port = "guam"; });
        CampaignState state = sim.State;
        state.Squadrons.RemoveAll(s => s.BaseId == "atsugi" && s.AirliftOf == null);
        Dictionary<string, double> before = state.Definition.bases.ToDictionary(b => b.id, b => state.TargetOf(b.id).JetFuelT);
        sim.Invasions.Capture(state.Definition.Base("atsugi"), "red", new List<GroundUnit>());
        Run(sim, 0.2);
        Squadron guam = sim.Airlift.FleetOf(state.Definition.Base("guam"));
        Assert.True(guam.Airframes.Count == 2 * Airlift.FlightSize && !state.Squadrons.Any(s => s.AirliftOf == "yokosuka"), $"on to Guam ({guam.Airframes.Count})");
        var stores = new BaseStock();
        Logistics.AddAircraftStores(stores, sim.Catalog, sim.Catalog.Aircraft("usaf_c-141b"), Airlift.FlightSize);
        List<string> changed = state.Definition.bases.Where(b => b.id != "atsugi" && b.id != "andersen" && System.Math.Abs(state.TargetOf(b.id).JetFuelT - before[b.id]) > 0.01).Select(b => b.id).ToList();
        Assert.True(changed.Count == 0 && System.Math.Abs(state.TargetOf("andersen").JetFuelT - before["andersen"] - stores.JetFuelT) < 0.01,
            $"their stores' target at Andersen, none left behind ({string.Join(", ", changed)})");
    }

    // Red's fleet flies by need for the enemy AI (its own High-priority bases), Aeroflot callsigns.
    public static void TheEnemyAirliftsByNeed()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        foreach (BaseDefinition b in state.Definition.bases)
            state.SupplyPriorities[b.id] = SupplyPriority.Medium;
        state.SupplyPriorities["sokol"] = SupplyPriority.High;
        state.Garrisons["sokol"] = 1;
        sim.Advance(state.Now.AddMinutes(1));
        Squadron fleet = sim.Airlift.FleetOf(state.Definition.Base("vladivostok"));
        List<PendingFlight> lifts = state.PendingFlights.Where(p => p.SquadronId == fleet.Id && p.Airlift != null).ToList();
        Assert.True(lifts.Count >= 1 && lifts.All(p => p.Airlift.ToBaseId == "sokol" && !p.Airlift.Manual) && lifts.First().Callsign.StartsWith("Aeroflot "),
            $"Aeroflot to Sokol ({string.Join(", ", lifts.Select(p => $"{p.Callsign} {p.UnitIni}"))})");
    }

    // ((The AI must not fly two lifts for one shortage) Yelizovo made Petropavlovsk's airfield, both High-priority, Yelizovo at a fifth of
    // its aviation fuel, Knevichi with fuel to spare, Vladivostok's fleet with eight Il-62s: one lift through Yelizovo with fuel, and none for the other
    // through Yelizovo while it is on its way (it serves both, and its fuel counts), at the next planning either.
    public static void TheEnemyFliesOneLiftThroughAField()
    {
        CampaignSim sim = World(c => c.Base("yelizovo").port = "petropavlovsk");
        CampaignState state = sim.State;
        string[] pair = { "yelizovo", "petropavlovsk" };
        foreach (BaseDefinition b in state.Definition.bases)
            state.SupplyPriorities[b.id] = SupplyPriority.Medium;
        foreach (string id in pair)
        {
            state.SupplyPriorities[id] = SupplyPriority.High;
            state.Garrisons[id] = Invasions.FullGarrison(state.Definition, state.Definition.Base(id));
        }
        state.StockOf("yelizovo").JetFuelT = state.TargetOf("yelizovo").JetFuelT / 5;
        state.StockOf("knevichi").JetFuelT = state.TargetOf("knevichi").JetFuelT + 400;
        Squadron fleet = sim.Airlift.FleetOf(state.Definition.Base("vladivostok"));
        for (int i = 0; i < 4; i++)
            fleet.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = "civ_il-62", Status = AirframeStatus.Ready });
        sim.Advance(state.Now.AddMinutes(1));
        int Through() => state.PendingFlights.Count(p => p.Airlift?.FieldId == "yelizovo") + state.Flights.Count(f => f.Airlift?.FieldId == "yelizovo");
        Assert.True(Through() == 1, $"one lift through Yelizovo ({Through()})");
        // (The enemy's own priorities from its first planning on, CampaignState.PriorityOf: both High, its planning frozen so they stay.)
        SideAiState red = state.AiSides["red"];
        red.NextPlan = red.NextReact = System.DateTime.MaxValue;
        foreach (string id in pair)
            red.SupplyPriorities[id] = SupplyPriority.High;
        state.AirliftPlannedAt = default;
        sim.Advance(state.Now.AddMinutes(1));
        Assert.True(Through() == 1, $"none more while it is on its way ({Through()}: {string.Join(", ", state.PendingFlights.Where(p => p.Airlift != null).Select(p => p.Airlift.ToBaseId))})");
    }

    // An airlift under way is saved and loaded with its load, the fleets with their depots.
    public static void AirliftIsSaved()
    {
        var (sim, misawa, fleet) = Short(troops: true);
        Ordered(sim, misawa);
        Run(sim, 1.1);
        sim.State.AirliftsBought["yokosuka"] = 1;
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test",
            SavedAt = new System.DateTime(2026, 9, 29, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Flight flight = loaded?.Flights.SingleOrDefault(f => f.SquadronId == fleet.Id);
        Assert.True(flight?.Airlift != null && flight.Airlift.Troops > 0 && flight.Airlift.ToBaseId == "misawa" && flight.Airlift.Manual && loaded.AirliftPlannedAt == sim.State.AirliftPlannedAt,
            $"the transports and their load ({refused})");
        Assert.True(loaded.AirliftTroops["blue"] == sim.State.AirliftTroops["blue"] && loaded.AirliftAirborne.ContainsKey(flight.Id), "the troops pool, the flight tracked");
        Assert.True(loaded.AirliftFleets && loaded.Squadrons.Single(s => s.Id == fleet.Id).AirliftOf == "yokosuka" && loaded.AirliftsBought["yokosuka"] == 1, "the fleets");
    }

    // Munitions are taken from the fleet's depot as well as its field (Yokosuka with the spare, Atsugi none); an airlift
    // cancelled on the flight deck puts them back where they came from, and its troops into the pool.
    public static void CancelledAirliftGivesBackWhereItTook()
    {
        var (sim, misawa, _) = Short(troops: true);
        CampaignState state = sim.State;
        state.StockOf("atsugi").Ammo["AirToAir"] = state.TargetOf("atsugi").AmmoOf("AirToAir");
        state.StockOf("yokosuka").Add("AirToAir", state.TargetOf("yokosuka").AmmoOf("AirToAir") - state.StockOf("yokosuka").AmmoOf("AirToAir") + 100);
        int atsugi = state.StockOf("atsugi").AmmoOf("AirToAir"), yokosuka = state.StockOf("yokosuka").AmmoOf("AirToAir");
        double pool = sim.Airlift.TroopsPool("blue");
        PendingFlight pending = Ordered(sim, misawa);
        int carried = pending.Airlift.Cargo.AmmoOf("AirToAir");
        Assert.True(carried > 0 && pending.Airlift.From["yokosuka"].AmmoOf("AirToAir") == carried && state.StockOf("yokosuka").AmmoOf("AirToAir") == yokosuka - carried
                    && state.StockOf("atsugi").AmmoOf("AirToAir") == atsugi, "the missiles from Yokosuka's spare (Atsugi has none)");
        sim.Air.Cancel(pending);
        Assert.True(state.StockOf("yokosuka").AmmoOf("AirToAir") == yokosuka && state.StockOf("atsugi").AmmoOf("AirToAir") == atsugi, "back at Yokosuka, not Atsugi");
        Assert.InRange(sim.Airlift.TroopsPool("blue"), pool - 0.001, pool + 0.001, "the troops back in the pool");
    }

    // Transports take on at the field only the fuel they need to get home (none on a short leg), and give back what they
    // didn't burn where they land: a lift costs the fuel it burns, not full tanks.
    public static void TransportsBurnOnlyWhatTheyFly()
    {
        var (sim, misawa, fleet) = Short();
        double misawaFuel = sim.State.StockOf("misawa").JetFuelT, atsugiFuel = sim.State.StockOf("atsugi").JetFuelT;
        int aircraft = Ordered(sim, misawa).Airlift.Airframes;
        double tanksT = aircraft * 60.0;
        Run(sim, 6);
        Assert.True(Transport(sim, fleet) == null, "home");
        Assert.InRange(sim.State.StockOf("misawa").JetFuelT, misawaFuel - 0.01, misawaFuel + 0.01, "no fuel taken at Misawa (330 nm there and back is well in range)");
        double burnt = atsugiFuel - sim.State.StockOf("atsugi").JetFuelT;
        Assert.True(burnt > 0 && burnt < tanksT * 0.5, $"{burnt:0} t burnt of {tanksT:0} t of tanks");
    }

    // The troops flown come out of the side's pool (PoolPerDay, PoolMax): an empty pool flies none.
    public static void TroopsComeFromTheDailyPool()
    {
        var (sim, misawa, _) = Short(troops: true);
        PendingFlight first = Ordered(sim, misawa);
        Assert.True(first.Airlift.Troops > 0 && sim.Airlift.TroopsPool("blue") <= Airlift.PoolMax - first.Airlift.Troops + 0.001, $"from the pool ({sim.Airlift.TroopsPool("blue"):0.##} left)");
        sim.Air.Cancel(first);
        sim.State.AirliftTroops["blue"] = 0;
        AirliftLoad second = Ordered(sim, misawa).Airlift;
        Assert.True(second.Troops < 0.01 && second.Cargo.AmmoOf("AirToAir") > 0, $"missiles only ({second.Troops:0.##} troops)");
    }

    // An airlift that didn't get through (shot down) spares its base for SpareHours (the enemy AI's planning keeps clear).
    public static void ABaseWhoseAirliftWasLostIsSpared()
    {
        var (sim, misawa, fleet) = Short();
        Ordered(sim, misawa);
        Run(sim, 1.1);
        Flight flight = Transport(sim, fleet);
        foreach (Airframe a in flight.Airframes)
            fleet.Airframes.Remove(a);
        sim.State.Flights.Remove(flight);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.AirliftSpared.TryGetValue("blue:misawa", out System.DateTime until) && until > sim.State.Now.AddHours(Airlift.SpareHours - 1), "Misawa spared");
    }

    // Sokol made High priority, its garrison at 1, with our F-15s on the way from Knevichi, 60 % along and within 300 nm
    // of it (a dangerous way to a critical base); `fighters`: Sokol's interceptors left there.
    private static (CampaignSim Sim, Squadron Fleet, Flight Eagles, GeoPoint Between) Contested(bool fighters)
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        foreach (BaseDefinition b in state.Definition.bases)
            state.SupplyPriorities[b.id] = SupplyPriority.Medium;
        if (!fighters)
            foreach (Squadron s in state.Squadrons.Where(s => s.SideId == "red" && s.AirliftOf == null))
                s.Airframes.Clear();
        GeoPoint knevichi = state.Position(state.Definition.Base("knevichi")), sokol = state.Position(state.Definition.Base("sokol"));
        GeoPoint between = GeoPoint.Offset(knevichi, GeoPoint.BearingDeg(knevichi, sokol), GeoPoint.DistanceNm(knevichi, sokol) * 0.6);
        sim.Air.Launch(sim.Air.Prepare(state.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(state.Now.AddMinutes(20));
        Flight eagles = state.Flights.Single(f => f.Name == "Eagle 1");
        eagles.Position = between;
        eagles.Route.Clear();
        eagles.FuelNm = eagles.MaxFuelNm;
        Assert.True(GeoPoint.DistanceNm(between, sokol) <= Airlift.CriticalNm, "(our fighters within 300 nm of Sokol, on the way)");
        // (0.25, audit F55: red's priorities in its own memory, the player's apart.)
        sim.AI.Memory("red").SupplyPriorities["sokol"] = SupplyPriority.High;
        state.Garrisons["sokol"] = 1;
        state.AirliftPlannedAt = default;
        sim.Advance(state.Now.AddMinutes(1));
        return (sim, sim.Airlift.FleetOf(state.Definition.Base("vladivostok")), eagles, between);
    }

    // The enemy AI flies to a critical base (our aircraft within 300 nm) by a dangerous way, with fighters sent over its
    // field as the transports load.
    public static void TheEnemyCoversAirliftsToCriticalBases()
    {
        var (sim, fleet, _, _) = Contested(fighters: true);
        PendingFlight lift = sim.State.PendingFlights.FirstOrDefault(p => p.SquadronId == fleet.Id && p.Airlift?.ToBaseId == "sokol");
        Assert.True(lift != null && lift.Airlift.Covered, "flown, covered");
        GeoPoint sokol = sim.State.Position(sim.State.Definition.Base("sokol"));
        Assert.True(sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, sokol) < 1),
            "fighters over Sokol at once");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("fighters over its field")), "told");
    }

    // With no fighters to cover it, the enemy AI doesn't fly that airlift (its load back where it was).
    public static void TheEnemyDoesntFlyUncovered()
    {
        var (sim, fleet, _, _) = Contested(fighters: false);
        Assert.True(!sim.State.PendingFlights.Any(p => p.SquadronId == fleet.Id), "not flown");
        Assert.InRange(sim.Airlift.TroopsPool("red"), Airlift.PoolMax - 0.001, Airlift.PoolMax + 0.001, "the troops back in the pool");
    }

    // An airlift that didn't get through spares its base even for the enemy AI, unless the garrison is below half.
    public static void TheEnemyRespectsASparedBaseUntilItsGarrisonIsLow()
    {
        var (sim, fleet, _, _) = Contested(fighters: true);
        foreach (PendingFlight p in sim.State.PendingFlights.Where(p => p.SquadronId == fleet.Id).ToList())
            sim.Air.Cancel(p);
        sim.State.AirliftSpared["red:sokol"] = sim.State.Now.AddHours(Airlift.SpareHours);
        sim.State.Garrisons["sokol"] = 2.5;
        sim.State.AirliftPlannedAt = default;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.PendingFlights.Any(p => p.SquadronId == fleet.Id && p.Airlift?.ToBaseId == "sokol"), "spared (garrison 2.5 of 3)");
        sim.State.Garrisons["sokol"] = 1;
        sim.State.AirliftPlannedAt = default;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingFlights.Any(p => p.SquadronId == fleet.Id && p.Airlift?.ToBaseId == "sokol"), "flown, the garrison at 1 of 3");
    }

    // Transports are types: the C-141B and Il-18 are, an F-15 isn't; they aren't offered from airfields for battles.
    public static void TransportsAreTypes()
    {
        var (sim, _, _) = Short();
        Assert.True(Airlift.IsTransport(sim.State.Definition, "usaf_c-141b") && Airlift.IsTransport(sim.State.Definition, "civ_il-18")
                    && !Airlift.IsTransport(sim.State.Definition, "usaf_f-15c"), "C-141B and Il-18 are, the F-15 isn't");
        var engagement = new Engagement { Id = 996, Point = sim.State.Position(sim.State.Definition.Base("atsugi")), PlayerSideId = "blue", EnemySideId = "red" };
        Assert.True(sim.Battles.AirfieldsInReach(engagement, "blue").All(a => a.UnitIni != "usaf_c-141b"), "not offered for a battle");
    }

    // A campaign saved before 0.20 gets the depots' transports when loaded; its old transport squadrons (the MAC
    // Detachment) are folded in (gone, their stores off Atsugi's target: not counted twice), one flying once it is home.
    public static void OldSavesGetTheirFleets()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        double target = state.TargetOf("atsugi").JetFuelT;
        AircraftSpec starlifter = sim.Catalog.Aircraft("usaf_c-141b");
        foreach (Squadron fleet in state.Squadrons.Where(s => s.AirliftOf != null).ToList())
        {
            Logistics.DropAircraftStores(state, sim.Catalog, sim.Catalog.Aircraft(fleet.Airframes[0].UnitIni), fleet.Airframes.Count, fleet.BaseId);
            state.Squadrons.Remove(fleet);
        }
        state.AirliftFleets = false;
        Squadron Old(string name)
        {
            var old = new Squadron { Id = state.NextId(), Name = name, SideId = "blue", BaseId = "atsugi" };
            for (int i = 0; i < 2; i++)
                old.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = "usaf_c-141b", Status = AirframeStatus.Ready });
            state.Squadrons.Add(old);
            Logistics.AddAircraftStores(Logistics.TargetFor(state, "atsugi"), sim.Catalog, starlifter, 2);
            return old;
        }
        Old("MAC Detachment");
        Squadron flying = Old("MAC Flying");
        sim.Air.Launch(sim.Air.Prepare(flying, "usaf_c-141b", "Transport", 1, "Reach 1", launchWhenReady: true, out _));
        var again = new CampaignSim(state, sim.Nav, sim.Catalog);
        Assert.True(again.State.AirliftFleets && again.Airlift.FleetOf(state.Definition.Base("yokosuka"))?.Airframes.Count == Airlift.FlightSize
                    && again.Airlift.FleetOf(state.Definition.Base("vladivostok"))?.Airframes.Count == Airlift.FlightSize, "the depots' transports");
        Assert.True(!state.Squadrons.Any(s => s.Name == "MAC Detachment") && state.Squadrons.Contains(flying), "the old squadron folded in, not the one flying");
        var stores = new BaseStock();
        Logistics.AddAircraftStores(stores, sim.Catalog, starlifter, 2);
        Assert.InRange(state.TargetOf("atsugi").JetFuelT, target + stores.JetFuelT - 0.01, target + stores.JetFuelT + 0.01, "Atsugi's target: the depot's four, and the two still flying");
        for (int step = 0; step < 12 && !state.Flights.Any(f => f.SquadronId == flying.Id); step++)
            again.Advance(state.Now.AddMinutes(10));
        again.Air.ReturnToBase(state.Flights.Single(f => f.SquadronId == flying.Id), "test");
        Run(again, 1);
        Assert.True(!state.Squadrons.Contains(flying) && System.Math.Abs(state.TargetOf("atsugi").JetFuelT - target) < 0.01, "folded in once home");
    }

    // Transports landing away from their depot's airfield (sent elsewhere: their field lost on the way home) are theirs
    // still: the player can't send them anywhere, none are made to replace them, and they go back once landed.
    public static void TransportsLandedElsewhereGoBack()
    {
        var (sim, misawa, fleet) = Short();
        double target = sim.State.TargetOf("atsugi").JetFuelT, chitose = sim.State.TargetOf("chitose").JetFuelT;
        Ordered(sim, misawa);
        Flight flight = null;
        for (int step = 0; step < 36 && !(flight?.Returning == true && flight.Airlift == null); step++)
        {
            Run(sim, 1.0 / 6);
            flight = Transport(sim, fleet);
        }
        Assert.True(flight?.Returning == true && flight.Airlift == null, "(delivered, on its way home)");
        Assert.True(sim.Missions.Course(flight, sim.State.Position(sim.State.Definition.Base("chitose")), append: false) != null, "empty, it is still no flight of the player's");
        sim.Air.ReturnToBase(flight, "test", field: "chitose");
        bool away = false;
        for (int step = 0; step < 36 && sim.State.Flights.Contains(flight); step++)
        {
            Run(sim, 1.0 / 6);
            away |= sim.State.Squadrons.Any(s => s.BaseId == "chitose" && s.AirliftOf == "yokosuka");
        }
        Assert.True(!sim.State.Flights.Contains(flight), "(landed)");
        Run(sim, 0.2);
        fleet = sim.Airlift.FleetOf(sim.State.Definition.Base("yokosuka"));
        Assert.True(sim.State.Squadrons.Count(s => s.AirliftOf == "yokosuka") == 1 && fleet.BaseId == "atsugi" && fleet.Airframes.Count == Airlift.FlightSize && !sim.State.AirliftsDue.ContainsKey("yokosuka"),
            $"back at Atsugi, none made to replace them ({fleet.Airframes.Count} at {fleet.BaseId}; landed at Chitose: {away})");
        Assert.True(System.Math.Abs(sim.State.TargetOf("atsugi").JetFuelT - target) < 0.01 && System.Math.Abs(sim.State.TargetOf("chitose").JetFuelT - chitose) < 0.01,
            "their stores' targets where they were");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Yokosuka Airlift: 4 transports back at NAF Atsugi")), "told");
    }

    // ((Airlifts hop between bases as a rebase does) A lift in reach of one leg is as it
    // was: straight there, no stops, no way by stops on the flight, listed without a "via".)
    public static void AStraightLiftFliesStraight()
    {
        var (sim, misawa, fleet) = Short();
        var entry = sim.Airlift.Destinations("blue").Single(d => d.Base.id == "misawa");
        Assert.True(entry.From == fleet && entry.Stops != null && entry.Stops.Count == 0, $"straight ({entry.Stops?.Count} stops)");
        PendingFlight pending = Ordered(sim, misawa);
        Assert.True(pending.Airlift.Stops.Count == 0, "no stops on the load");
        Flight flight = null;
        for (int step = 0; step < 12 && flight == null; step++)
        {
            Run(sim, 1.0 / 6);
            flight = Transport(sim, fleet);
        }
        Assert.True(flight != null && flight.Hops == null && flight.Route.Count == 1 && !flight.Route[0].Stop, "straight for Misawa");
        Assert.True(!sim.State.Messages.Any(m => m.Text.StartsWith("Airlift:") && m.Text.Contains(" via ")), "told without a way");
    }

    // ((Airlifts hop between bases as a rebase does: in Atlantic 1972 they could not reach
    // Europe otherwise) Hold the Gap, the game's own aircraft data: Norfolk's C-141Bs at NAS Oceana can't reach RAF Mildenhall in one leg; ordered there, they
    // fly by stops as a rebase would, stop to refuel, deliver what Portsmouth (served through Mildenhall) lacks, and fly home by stops.
    // (And by a last stop from which the round trip fits (none of Mildenhall's fuel drawn: an aviation-fuel lift delivers all it
    // brings), where Søndrestrøm, the one stop of REBASE's fewest-stops way, is 1,714 nm out.)
    public static void HoldTheGapsAirliftHopsToEurope()
    {
        var (sim, fleet, range, key) = Gap();
        CampaignState state = sim.State;
        BaseDefinition mildenhall = state.Definition.Base("mildenhall"), portsmouth = state.Definition.Base("portsmouth");
        var entry = sim.Airlift.Destinations("blue").SingleOrDefault(d => d.Base.id == "portsmouth");
        Assert.True(entry.Base != null && entry.Field == mildenhall && entry.From == fleet && entry.Stops?.Count > 0,
            $"listed, by stops (by {entry.Field?.name}, from {entry.From?.Name}, {entry.Stops?.Count} stops)");
        string route = "NAS Oceana > " + string.Join(" > ", entry.Stops.Select(s => s.name)) + " > " + mildenhall.name;
        double lastNm = GeoPoint.DistanceNm(state.Position(entry.Stops[entry.Stops.Count - 1]), state.Position(mildenhall));
        System.Console.WriteLine($"    Hold the Gap airlift: {route} (range {range:0} nm, last leg {lastNm:0} nm)");
        Assert.True(2 * lastNm + AirOperations.ReserveFraction * range <= range, $"the last stop within a round trip ({route}: {lastNm:0} nm)");
        PendingFlight pending = Ordered(sim, portsmouth);
        double fuelT = pending.Airlift.Cargo.JetFuelT;
        Assert.True(pending.Airlift.Stops.SequenceEqual(entry.Stops.Select(s => s.id)) && fuelT > 1, $"the load notes the stops, aviation fuel aboard ({fuelT:0} t; Mildenhall {state.StockOf("mildenhall").JetFuelT:0}/{state.TargetOf("mildenhall").JetFuelT:0}, Oceana {state.StockOf("oceana").JetFuelT:0}/{state.TargetOf("oceana").JetFuelT:0}, {pending.Airlift.Airframes} aircraft, {sim.Supply.TonsOf(pending.Airlift.Cargo):0} t)");
        Assert.True(state.Messages.Any(m => m.Text.StartsWith("Airlift:") && m.Text.Contains($"to {portsmouth.name} via {entry.Stops[0].name}")), "told by its way");
        Flight flight = null;
        bool hopped = false, stopped = false, delivered = false, homeByStops = false;
        double fuelLeftNm = -1;
        for (int step = 0; step < 6 * 30 && !homeByStops; step++)
        {
            Run(sim, 1.0 / 6);
            flight ??= Transport(sim, fleet);
            if (flight == null)
                continue;
            hopped |= flight.Hops != null && !flight.Returning && flight.Route.Any(p => p.Stop);
            stopped |= flight.Hops?.AtStopId != null && !flight.Returning;
            if (!delivered && flight.Airlift == null && flight.Returning)
            {
                delivered = true;
                fuelLeftNm = flight.FuelNm;
            }
            homeByStops |= delivered && flight.Returning && flight.Hops?.ToId == "oceana" && flight.Route.Any(p => p.Stop);
        }
        Assert.True(hopped && stopped, $"out by its stops, refuelling at one (hops {hopped}, stopped {stopped})");
        Assert.True(delivered && state.Messages.Any(m => m.Text.StartsWith($"Airlift: {flight.Name} delivered")), $"delivered for Portsmouth ({state.StockOf("portsmouth").AmmoOf(key)} {key})");
        // (Refuelled full at its last stop, it lands with the last leg burnt and takes none of Mildenhall's: all it brought stays.)
        Assert.True(fuelLeftNm >= 0 && fuelLeftNm <= range - lastNm + 1, $"no fuel drawn at Mildenhall ({fuelLeftNm:0} nm in its tanks, {range - lastNm:0} nm after the last leg)");
        Assert.True(state.Messages.Any(m => m.Text.Contains($"delivered {fuelT:0} t of aviation fuel")), $"its {fuelT:0} t of aviation fuel delivered whole");
        Assert.True(homeByStops, "home by stops");
        Assert.True(state.Messages.Any(m => m.Text.Contains("stopped at") && m.Text.Contains("for fuel")), "its stop told as a rebase's");
    }

    // (The field it serves lost while it flies its last leg out by stops: home by stops, the load aboard, told.)
    public static void AFieldLostOnTheWayByStopsSendsItHomeByStops()
    {
        var (sim, fleet, _, _) = Gap();
        CampaignState state = sim.State;
        Ordered(sim, state.Definition.Base("portsmouth"));
        Flight flight = null;
        for (int step = 0; step < 6 * 24 && !(flight != null && flight.Hops != null && !flight.Returning && flight.Hops.Stops.Count == 0 && flight.Hops.AtStopId == null); step++)
        {
            Run(sim, 1.0 / 6);
            flight ??= Transport(sim, fleet);
        }
        Assert.True(flight?.Hops != null && flight.Hops.Stops.Count == 0, "(on its last leg out)");
        state.BaseOwner["mildenhall"] = "red";
        Run(sim, 1.0 / 6);
        Assert.True(flight.Returning && flight.Airlift != null && flight.Hops?.ToId == "oceana" && flight.Route.Any(p => p.Stop),
            $"home by stops, the load aboard (returning {flight.Returning}, hops to {flight.Hops?.ToId}, {flight.Route.Count(p => p.Stop)} stops)");
        Assert.True(state.Messages.Any(m => m.Text.StartsWith($"{flight.Name} returning to NAS Oceana (RAF Mildenhall")), "told");
    }

    // (Planned again on the way (Keflavik, its next stop, lost past Greenwood): the load's stops are Greenwood and the new
    // ones (Airlift.Unload's last stop the new way's).
    public static void AReplotNotesTheNewStops()
    {
        var (sim, fleet, _, _) = Gap();
        CampaignState state = sim.State;
        Ordered(sim, state.Definition.Base("portsmouth"));
        Flight flight = null;
        for (int step = 0; step < 6 * 24 && !(flight?.Hops != null && flight.Hops.AtStopId == null && flight.Hops.Stops.FirstOrDefault() == "keflavik"); step++)
        {
            Run(sim, 1.0 / 6);
            flight ??= Transport(sim, fleet);
        }
        Assert.True(flight?.Airlift?.Stops.SequenceEqual(new[] { "greenwood", "keflavik" }) == true && flight.Hops.Stops.FirstOrDefault() == "keflavik",
            $"(past Greenwood for Keflavik: {string.Join(", ", flight?.Airlift?.Stops ?? new List<string>())})");
        state.BaseOwner["keflavik"] = "red";
        Run(sim, 1.0 / 6);
        List<string> stops = flight.Airlift?.Stops;
        Assert.True(flight.Hops != null && !flight.Returning && stops != null && stops[0] == "greenwood" && !stops.Contains("keflavik") && stops.Skip(1).SequenceEqual(flight.Hops.Stops),
            $"the load's stops Greenwood and the new ones ({string.Join(", ", stops ?? new List<string>())}; ahead {string.Join(", ", flight.Hops?.Stops ?? new List<string>())})");
    }

    // (Every stop drained between the order and the take-off: no way any more, it is back at once, told it can't reach the
    // field, its load back into Oceana's stock.
    public static void NoWayAtTakeOffTurnsItBack()
    {
        var (sim, fleet, _, _) = Gap();
        CampaignState state = sim.State;
        PendingFlight pending = Ordered(sim, state.Definition.Base("portsmouth"));
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == "blue" && b.id != "oceana" && b.id != "mildenhall"))
            state.StockOf(b.id).JetFuelT = 0;
        string told = $"{pending.Callsign} returning to NAS Oceana (can't reach RAF Mildenhall any more).";
        for (int step = 0; step < 18 && !state.Messages.Any(m => m.Text == told); step++)
            Run(sim, 1.0 / 6);
        Assert.True(state.Messages.Any(m => m.Text == told), $"told ({string.Join(" / ", state.Messages.Where(m => m.Text.Contains(pending.Callsign)).Select(m => m.Text))})");
        Run(sim, 0.5);
        Assert.True(!state.Flights.Any(f => f.SquadronId == fleet.Id) && !state.PendingFlights.Contains(pending), "back on the ground at Oceana, its load with it");
    }

    // (A flight on its way by stops is saved and loaded with its way and its load's stops.)
    public static void AWayByStopsIsSaved()
    {
        var (sim, fleet, _, _) = Gap();
        CampaignState state = sim.State;
        Ordered(sim, state.Definition.Base("portsmouth"));
        Flight flight = null;
        for (int step = 0; step < 6 * 12 && flight?.Hops?.AtStopId == null; step++)
        {
            Run(sim, 1.0 / 6);
            flight ??= Transport(sim, fleet);
        }
        Assert.True(flight?.Hops?.AtStopId != null, "(on a stop)");
        var header = new CampaignSave.Header
        {
            CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Test",
            SavedAt = new System.DateTime(2026, 11, 24, 12, 0, 0), CampaignTime = state.Now, PlayerSideId = state.PlayerSideId,
        };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Flight back = loaded?.Flights.SingleOrDefault(f => f.Id == flight.Id);
        Assert.True(back?.Hops != null && back.Hops.ToId == flight.Hops.ToId && back.Hops.AtStopId == flight.Hops.AtStopId && back.Hops.OffAt == flight.Hops.OffAt
                    && back.Hops.Stops.SequenceEqual(flight.Hops.Stops) && back.Airlift.Stops.SequenceEqual(flight.Airlift.Stops), $"its way and its stops ({refused})");
    }

    // ((No stop drained without a reserve) A stop keeps a quarter of its own aviation-fuel target after the lift's full load
    // (Rebases.LiftKeepShare): Keflavik a tonne short of that is left out of the way, a tonne over it is the last stop again.
    public static void AStopKeepsAQuarterOfItsFuelTarget()
    {
        var (sim, fleet, _, _) = Gap();
        CampaignState state = sim.State;
        double fullT = fleet.Airframes.Take(Airlift.MaxAirframes).Sum(a => sim.Catalog.Aircraft(a.UnitIni).Loadouts.First().FuelKg) / 1000;
        double keep = Rebases.LiftKeepShare * state.TargetOf("keflavik").JetFuelT;
        List<BaseDefinition> Stops() => sim.Airlift.Destinations("blue").Single(d => d.Base.id == "portsmouth").Stops;        state.StockOf("keflavik").JetFuelT = keep + fullT - 1;
        Assert.True(Stops()?.Count > 0 && Stops().All(s => s.id != "keflavik"), $"Keflavik left out ({string.Join(", ", Stops()?.Select(s => s.name) ?? new string[0])})");
        state.StockOf("keflavik").JetFuelT = keep + fullT + 1;
        Assert.True(Stops()?.LastOrDefault()?.id == "keflavik", $"Keflavik the last stop again ({string.Join(", ", Stops()?.Select(s => s.name) ?? new string[0])})");
    }

    // Hold the Gap with the game's 1972 data, the enemy's planning frozen: Norfolk's airlift at NAS Oceana (its range), Portsmouth (served through RAF
    // Mildenhall, 3,239 nm from Oceana: beyond one leg) short of about 30 t of one class of munitions (`Key`) and Mildenhall at a third of its aviation
    // fuel, Oceana with that much of the class and 400 t of fuel to spare.
    private static (CampaignSim Sim, Squadron Fleet, double Range, string Key) Gap()
    {
        IUnitCatalog catalog = RatingsTests.CatalogOf(1972);
        CampaignDefinition gap = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        var sim = new CampaignSim(StateFactory.Create(gap, catalog), RhythmTests.Nav("atlantic_1972_hold_the_gap"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        foreach (var ai in state.AiSides.Values)
            ai.NextPlan = ai.NextReact = System.DateTime.MaxValue;
        Squadron fleet = sim.Airlift.FleetOf(gap.Base("norfolk"));
        Assert.True(fleet != null && fleet.BaseId == "oceana" && fleet.Airframes.Count > 0, $"Norfolk's airlift at NAS Oceana ({fleet?.BaseId})");
        AircraftSpec spec = catalog.Aircraft(fleet.Airframes[0].UnitIni);
        double range = spec.RangeNm(spec.Loadouts.First());
        double nm = GeoPoint.DistanceNm(state.Position(gap.Base("oceana")), state.Position(gap.Base("mildenhall")));
        Assert.True(nm > range * (1 - AirOperations.ReserveFraction), $"(Mildenhall {nm:0} nm from Oceana, range {range:0} nm: beyond one leg)");
        string key = state.TargetOf("portsmouth").Ammo.First(a => a.Value > 0).Key;
        var one = new BaseStock();
        one.Add(key, 1);
        int spare = System.Math.Min(state.TargetOf("portsmouth").AmmoOf(key), (int)System.Math.Ceiling(30 / System.Math.Max(0.01, sim.Supply.TonsOf(one))));
        state.StockOf("portsmouth").Ammo[key] = state.TargetOf("portsmouth").AmmoOf(key) - spare;
        state.StockOf("oceana").Add(key, state.TargetOf("oceana").AmmoOf(key) - state.StockOf("oceana").AmmoOf(key) + spare);
        state.StockOf("mildenhall").JetFuelT = state.TargetOf("mildenhall").JetFuelT / 3;
        state.StockOf("oceana").JetFuelT = state.TargetOf("oceana").JetFuelT + 400;
        return (sim, fleet, range, key);
    }

    // ((Airlifts also bring supplies to the port attached to the airbase) Andersen AFB made Apra Harbor's
    // airfield, one class short at Andersen (Apra holding its own of it), another short at Apra (Andersen holding its own): a lift ordered to
    // Andersen brings both, Andersen's into Andersen's stock and Apra's into Apra's, told for both.
    public static void ALiftSuppliesTheFieldsPortToo()
    {
        CampaignSim sim = World(c => c.Base("andersen").port = "guam");
        CampaignState state = sim.State;
        foreach (var ai in state.AiSides.Values)
            ai.NextPlan = ai.NextReact = System.DateTime.MaxValue;
        BaseDefinition andersen = state.Definition.Base("andersen"), apra = state.Definition.Base("guam");
        Assert.True(sim.Airlift.PortOf(andersen, andersen) == apra && sim.Airlift.PortOf(apra, andersen) == apra, "Apra is Andersen's port");
        string a = state.TargetOf("andersen").Ammo.First(e => e.Value > 0).Key;
        string b = state.TargetOf("guam").Ammo.First(e => e.Value > 0 && e.Key != a).Key;
        state.StockOf("andersen").Ammo[a] = 0;
        state.StockOf("andersen").Ammo[b] = System.Math.Max(state.StockOf("andersen").AmmoOf(b), state.TargetOf("andersen").AmmoOf(b));
        state.StockOf("guam").Ammo[b] = 0;
        state.StockOf("guam").Ammo[a] = System.Math.Max(state.StockOf("guam").AmmoOf(a), state.TargetOf("guam").AmmoOf(a));
        foreach (string id in new[] { "andersen", "guam" })
            state.StockOf(id).JetFuelT = System.Math.Max(state.TargetOf(id).JetFuelT, 200);
        // (Atsugi with some of each to spare, about 40 t a class at most; Yokosuka nothing beyond its target.)
        int Spare(string key, string at)
        {
            var one = new BaseStock();
            one.Add(key, 1);
            return System.Math.Min(state.TargetOf(at).AmmoOf(key), (int)System.Math.Ceiling(40 / System.Math.Max(0.01, sim.Supply.TonsOf(one))));
        }
        int spareA = Spare(a, "andersen"), spareB = Spare(b, "guam");
        foreach (var (key, n) in new[] { (a, spareA), (b, spareB) })
            state.StockOf("atsugi").Add(key, state.TargetOf("atsugi").AmmoOf(key) - state.StockOf("atsugi").AmmoOf(key) + n);
        BaseStock depot = state.StockOf("yokosuka"), target = state.TargetOf("yokosuka");
        foreach (string key in depot.Ammo.Keys.ToList())
            depot.Ammo[key] = System.Math.Min(depot.Ammo[key], target.AmmoOf(key));
        int apraA = state.StockOf("guam").AmmoOf(a), andersenB = state.StockOf("andersen").AmmoOf(b);
        PendingFlight pending = Ordered(sim, andersen);
        Assert.True(pending.Airlift.Cargo.AmmoOf(a) > 0 && pending.Airlift.Cargo.AmmoOf(b) > 0, $"Apra's lack aboard too ({a} {pending.Airlift.Cargo.AmmoOf(a)}, {b} {pending.Airlift.Cargo.AmmoOf(b)})");
        Squadron fleet = sim.Airlift.FleetOf(state.Definition.Base("yokosuka"));
        Flight flight = null;
        for (int step = 0; step < 6 * 12 && !(flight?.Returning == true && flight.Airlift == null); step++)
        {
            Run(sim, 1.0 / 6);
            flight = Transport(sim, fleet) ?? flight;
        }
        Assert.True(flight?.Returning == true && flight.Airlift == null, "(delivered)");
        Assert.True(state.StockOf("andersen").AmmoOf(a) == pending.Airlift.Cargo.AmmoOf(a) && state.StockOf("guam").AmmoOf(a) == apraA,
            $"Andersen's {a} into Andersen's stock ({state.StockOf("andersen").AmmoOf(a)} of {pending.Airlift.Cargo.AmmoOf(a)}; Apra {state.StockOf("guam").AmmoOf(a)})");
        Assert.True(state.StockOf("guam").AmmoOf(b) == pending.Airlift.Cargo.AmmoOf(b) && state.StockOf("andersen").AmmoOf(b) == andersenB,
            $"Apra's {b} into Apra's stock ({state.StockOf("guam").AmmoOf(b)} of {pending.Airlift.Cargo.AmmoOf(b)}; Andersen {state.StockOf("andersen").AmmoOf(b)})");
        Assert.True(state.Messages.Any(m => m.Text.Contains("delivered") && m.Text.Contains("to Andersen AFB and Apra Harbor")), "told for both");
    }

    // The AI's depot short of transports gets them back even while the rest fly (those in the air count).
    public static void RefitCountsTransportsInTheAir()
    {
        CampaignSim sim = World();
        Squadron red = sim.Airlift.FleetOf(sim.State.Definition.Base("vladivostok"));
        red.Airframes.RemoveAt(0);
        Assert.True(sim.Air.Prepare(red, "civ_il-62", "Transport", 2, "Aeroflot 1", launchWhenReady: true, out string refused) != null, $"(two loading: {refused})");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.AirliftsDue.TryGetValue("vladivostok", out System.DateTime due) && due > sim.State.Now.AddDays(Airlift.RefitDays - 0.1), "one due in a day");
    }
}
