using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (0.25, the audit, batch 5: battles) A leaving AI group's way out is plotted away from our units only once its side
// knows of them (F07); a second submarine in our formation sails with it (F09); armed, held aircraft at a field in a played battle
// are parked on it, ready with their loadout, and settled after it (F10); a carrier group and flights linked in from far off come
// into an auto-resolved battle by where they are (F27); an automatic Avoid contact turns away only the groups under it (F29); leaving
// a battle writes onto its report with 100 reports kept (F30); two sorties of one squadron fly as two groups (F60); the briefing
// leaves out an enemy field whose runway is out (F61); land units are counted as land units on the battle's line (F62).
internal static class BattleAuditTests
{
    private static Squadron SquadronAt(CampaignSim sim, string baseId) => sim.State.Squadrons.First(s => s.BaseId == baseId);

    private static double Turned(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

    // `count` of a squadron's aircraft armed and held in `loadout`, ready now (the arming time skipped, as ArmedAircraftTests does).
    private static PendingFlight Armed(CampaignSim sim, Squadron squadron, string unitIni, int count, string callsign, string loadout = "AirToAir")
    {
        PendingFlight pending = sim.Air.Prepare(squadron, unitIni, loadout, count, callsign, launchWhenReady: false, out string refused);
        Assert.True(pending != null, $"(armed: {refused})");
        pending.ReadyAt = sim.State.Now;
        foreach (Airframe a in pending.Airframes)
            a.Status = AirframeStatus.Armed;
        return pending;
    }

    // --- F07: a leaving group's way out, from what its side knows -------------------------------------------------------------------

    // The Frunze Group (red) heading home east across the open Philippine Sea (a ReturnTask: it leaves the battle), our SUBRON 15 20 nm
    // south of it; under the fog of war, red holding a contact on it or not (`seen`). The battle as planned.
    private static (CampaignSim Sim, BattlePlan Plan, TaskForce Frunze, TaskForce Subs) Homeward(bool seen)
    {
        CampaignSim sim = AiInBattleTests.Calm(fog: true);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", AiInBattleTests.FarOut);
        frunze.Route.Add(new RoutePoint { Point = GeoPoint.Offset(frunze.Position, 90, 300), IsWaypoint = true });
        frunze.SpeedKnots = 15;
        AiInBattleTests.Tasked(sim, frunze, new ReturnTask());
        TaskForce subs = AiInBattleTests.AtSea(sim, "SUBRON 15", GeoPoint.Offset(frunze.Position, 180, 20));
        SideIntel red = sim.State.IntelOf("red");
        red.Contacts.Remove(subs.Id);
        if (seen)
            red.Contacts[subs.Id] = new Contact { MoverId = subs.Id, Kind = ContactKind.Submarine, Position = subs.Position, LastSeen = sim.State.Now, Count = 2 };
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, subs, frunze), AiInBattleTests.Deploy(subs));
        return (sim, plan, frunze, subs);
    }

    // (Enemy convoys turned 180° and ran from a submarine before being detected) Red holding no contact on our boat, the group
    // sails on along its own course (east) from the start, and its withdrawal is re-aimed once it fires (Blind; the mission's trigger
    // "withdraws from what it found"): not straight away from the boat (north), as before. Holding one, it goes away from it at once.
    public static void ALeavingGroupRunsOnlyFromWhatItKnows()
    {
        var (sim, plan, frunze, subs) = Homeward(seen: false);
        BattleUnit leader = AiInBattleTests.LeaderOf(plan, frunze);
        GeoPoint boat = AiInBattleTests.LeaderOf(plan, subs).Position;
        Assert.True(leader.Retreats && leader.Path?.Count > 0 && leader.Loop == null, "(it leaves the battle)");
        double first = GeoPoint.BearingDeg(leader.Position, leader.Path[0]);
        double away = GeoPoint.BearingDeg(boat, leader.Position);
        Assert.True(Turned(first, 90) < 30 && Turned(first, away) > 45, $"unseen boat: on along its course east ({first:0}°), not away from the boat ({away:0}°)");
        Assert.True(leader.Blind && BattleOrders.ReAims(leader), "re-aimed when its withdrawal fires");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "f07");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "F07", folder, new MissionWriterTests.Stores()));
            string trigger = ini.Values.Select(s => s.TryGetValue("Name", out string n) ? n : null).FirstOrDefault(n => n != null && n.StartsWith(frunze.Name) && n.Contains(MissionWriter.Withdrawing));
            Assert.True(trigger == frunze.Name + MissionWriter.Withdrawing + MissionWriter.FromWhatItFound && MissionWriter.RerouteOf(trigger) == TriggerReroute.Withdraw,
                        $"its trigger re-aims it: {trigger}");
            // And a second, on our ships and submarines found alone (a P-3 seen first left it nothing to turn from).
            Dictionary<string, string> again = ini.Values.FirstOrDefault(s => s.TryGetValue("Name", out string n)
                                                                            && n == frunze.Name + MissionWriter.Withdrawing + MissionWriter.FromWhatItFound + MissionWriter.OnFindingAShip);
            string boats = string.Join(",", ini.Where(s => s.Value.TryGetValue("CampaignTag", out string t) && plan.Units.Any(u => u.Tag == t && u.SideId == "blue"
                                                                                                                   && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)))
                                                 .Select(s => s.Key).OrderBy(k => k));
            Assert.True(again != null && again["Condition_Condition1_Type"] == "UnitDetected" && again["ConditionsCompleted"] == "<Condition1>"
                        && string.Join(",", again["Condition_Condition1_Units"].Split(',').OrderBy(k => k)).Equals(boats, StringComparison.OrdinalIgnoreCase)
                        && MissionWriter.RerouteOf(again["Name"]) == TriggerReroute.Withdraw,
                        $"a second trigger on our boats found: {again?["Condition_Condition1_Units"]} ({boats})");
            int triggers = int.Parse(ini["Mission"]["NumberOfTriggers"]);
            Assert.True(ini.Keys.Count(k => k.StartsWith("Trigger")) == triggers, $"every trigger counted ({triggers})");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }

        // Its trigger fired with the boat on red's table: away from it, out of the battle.
        GeoPoint now = GeoPoint.Offset(leader.Position, 90, 5);
        List<GeoPoint> way = BattleOrders.RerouteOf(TestWorld.Nav, plan, leader, TriggerReroute.Withdraw, now,
                                                    new Dictionary<string, GeoPoint> { [AiInBattleTests.LeaderOf(plan, subs).Tag] = boat });
        Assert.True(way?.Count > 0 && Turned(GeoPoint.BearingDeg(now, way[0]), GeoPoint.BearingDeg(boat, now)) < 30
                    && GeoPoint.DistanceNm(boat, way[way.Count - 1]) >= BattleExit.GoneNm, $"once found: away from the boat and out ({way?.Count} points)");
        Assert.True(BattleOrders.RerouteOf(TestWorld.Nav, plan, leader, TriggerReroute.Withdraw, now, new Dictionary<string, GeoPoint>()) == null,
                    "nothing of ours on its table (hit by a boat it hasn't found): it keeps its way");
        Assert.True(BattleOrders.RerouteOf(TestWorld.Nav, plan, plan.Units.First(u => u.TaskForce == frunze && u.ShipIndex > 0), TriggerReroute.Withdraw, now,
                                           new Dictionary<string, GeoPoint> { ["x"] = boat }) == null, "its ships follow their leader");

        (sim, plan, frunze, subs) = Homeward(seen: true);
        leader = AiInBattleTests.LeaderOf(plan, frunze);
        boat = AiInBattleTests.LeaderOf(plan, subs).Position;
        first = GeoPoint.BearingDeg(leader.Position, leader.Path[0]);
        away = GeoPoint.BearingDeg(boat, leader.Position);
        Assert.True(Turned(first, away) < 30 && !leader.Blind, $"the boat held: away from it at once ({first:0}°, away {away:0}°)");
    }

    // --- F09: a second submarine in formation ----------------------------------------------------------------------------------------

    // SUBRON 15's two boats deployed in formation with a first waypoint 30 nm east: the second boat (no formation member: the mission
    // writes surface ships' formations only) heads for a waypoint of its own, the leader's moved by where it starts from the leader;
    // before, it had none and sat at its start. Dispersed, as before, each the group's waypoint.
    public static void ASecondSubmarineInFormationSailsWithItsLeader()
    {
        CampaignSim sim = AiInBattleTests.Calm();
        TaskForce subs = AiInBattleTests.AtSea(sim, "SUBRON 15", AiInBattleTests.FarOut);
        TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", GeoPoint.Offset(AiInBattleTests.FarOut, 0, 20));
        GeoPoint waypoint = GeoPoint.Offset(subs.Position, 90, 30);
        Deployment Deployed(bool dispersed)
        {
            var deployment = new Deployment { Dispersed = dispersed };
            deployment.TaskForces.Add(subs);
            deployment.Placements[subs.Id] = new Placement { Position = subs.Position, Waypoint = waypoint };
            return deployment;
        }
        BattlePlan plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, subs, frunze), Deployed(false));
        List<BattleUnit> boats = plan.Units.Where(u => u.TaskForce == subs).OrderBy(u => u.ShipIndex).ToList();
        Assert.True(boats.Count == 2 && boats.All(b => b.Kind == BattleUnitKind.Submarine) && boats[0].Waypoint.HasValue, "(two boats, the leader heading for its waypoint)");
        Assert.True(boats[1].Waypoint is GeoPoint own && GeoPoint.DistanceNm(own, boats[0].Waypoint.Value) > 0.01
                    && Math.Abs(GeoPoint.DistanceNm(own, boats[0].Waypoint.Value) - GeoPoint.DistanceNm(boats[1].Position, boats[0].Position)) < 0.2,
                    $"the second boat heads for its own place by the leader's waypoint ({boats[1].Waypoint})");

        plan = sim.Battles.Plan(AiInBattleTests.Meet(sim, null, subs, frunze), Deployed(true));
        boats = plan.Units.Where(u => u.TaskForce == subs).OrderBy(u => u.ShipIndex).ToList();
        Assert.True(boats.All(b => b.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, waypoint) < 1), "dispersed: each the group's waypoint, as before");
    }

    // --- F10: armed, held aircraft parked ready on their field -------------------------------------------------------------------------

    // The battle of AirfieldsInBattleTests.World (Misawa, Chitose and Knevichi within 300 nm), 2 of Misawa's F-4Es armed and held
    // (Gunfighter 1), sent from the contact screen `sent` of them; its fields placed.
    internal static (CampaignSim Sim, BattlePlan Plan, PendingFlight Pending, BattleUnit Misawa) Alert(int sent = 0, Action<CampaignSim> before = null)
    {
        var (sim, plan, ripper, eagle) = AirfieldsInBattleTests.World();
        PendingFlight pending = Armed(sim, SquadronAt(sim, "misawa"), "usaf_f-4e", 2, "Gunfighter 1");
        var deployment = new Deployment();
        deployment.Flights.Add(ripper);
        deployment.Flights.Add(eagle);
        if (sent > 0)
            deployment.Sorties.Add(new AirfieldSortie { Squadron = SquadronAt(sim, "misawa"), UnitIni = "usaf_f-4e", LoadoutName = "AirToAir", Count = sent, Armed = pending });
        plan = sim.Battles.Plan(plan.Engagement, deployment);
        before?.Invoke(sim);
        sim.Battles.PlaceFields(plan);
        return (sim, plan, pending, plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "misawa"));
    }

    // (3 Su-24M launched from a base out for 48 h; 0.24.1's rule was nothing launches from it, landing goes on; now
    // both sides, parked aircraft stay as targets) A field with its runway out is in the battle as it is, every aircraft parked on it, but
    // the AI's deck AI is off and the player's armed flight gets no ready-up task to launch. A field whose runway is whole is as ever.
    public static void ACrateredFieldLaunchesNothing()
    {
        var (sim, plan, pending, misawa) = Alert(before: s =>
        {
            s.State.RunwayDamagedUntil["misawa"] = s.State.Now.AddHours(30);
            s.State.RunwayDamagedUntil["knevichi"] = s.State.Now.AddHours(30);
        });
        BattleUnit knevichi = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "knevichi"), chitose = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "chitose");
        Assert.True(misawa.RunwayOut && knevichi.RunwayOut && !chitose.RunwayOut, $"out: Misawa {misawa.RunwayOut}, Knevichi {knevichi.RunwayOut}; whole: Chitose {!chitose.RunwayOut}");
        Assert.True(!BattleFields.DeckAiOn(knevichi, player: false), "the enemy's cratered field launches nothing by itself");
        Assert.True(pending.Airframes.All(a => misawa.ParkedIds["usaf_f-4e"].Contains(a.Id)) && knevichi.ParkedIds.Values.Sum(p => p.Count) > 0, "their aircraft stay parked, as targets");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "cratered");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "Cratered", folder, new MissionWriterTests.Stores()));
            Dictionary<string, string> Keys(BattleUnit field) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == field.Tag).Value;
            Assert.True(!Keys(misawa).ContainsKey("FlightDeck_ReadyUpTasks") && Keys(misawa).ContainsKey("usaf_f-4e"), "Misawa: parked, nothing readied to launch");
            Assert.True(Keys(knevichi).TryGetValue("FlightDeckAIDisabled", out string off) && off == "True" && knevichi.ParkedIds.Keys.All(Keys(knevichi).ContainsKey), "Knevichi: parked, its deck AI off");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        var (_, whole, _, _) = Alert();
        Assert.True(BattleFields.DeckAiOn(whole.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "knevichi"), player: false), "whole, the enemy's field runs its deck AI as ever");
    }

    // ((Replaces "launches nothing" for these types) From a cratered field in a battle a helicopter or a vertical take-off type
    // still launches (the game's own object type, its UnitType VTOL); any other stays on the ground. The Game layer asks it at the launch door and in the
    // commander's picture of the field (read there: in-game checks).
    public static void HelicoptersAndVtolsLaunchFromACrateredField()
    {
        Assert.True(BattleFields.LaunchesWithRunwayOut(new AircraftSpec { Helicopter = true }) && BattleFields.LaunchesWithRunwayOut(new AircraftSpec { Vtol = true }),
                    "a helicopter and a VTOL type launch");
        Assert.True(!BattleFields.LaunchesWithRunwayOut(new AircraftSpec()) && !BattleFields.LaunchesWithRunwayOut(null), "a plane does not, nor a type not read");
        string root = Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Game");
        string patch = File.ReadAllText(Path.Combine(root, "Patches", "RunwayOutPatch.cs")), decks = File.ReadAllText(Path.Combine(root, "Battle", "BattleSession.Decks.cs")),
               air = File.ReadAllText(Path.Combine(root, "Battle", "BattleSession.AirOps.cs"));
        Assert.True(patch.Contains("BattleSession.RefusesLaunch(____baseObject, __0?._fileName)") && decks.Contains("if (VerticalType(typeIni))")
                    && air.Contains("(!planned.RunwayOut || VerticalType(v._fileName))"), "asked at the launch door and in the commander's picture");
    }

    // (Alert/READY aircraft were absent in battle; now parked on the field, ready, with their loadout) The armed
    // flight's aircraft not sent are parked on Misawa first, as a ready flight of their own (BattleUnit.ParkedReady) among the field's
    // F-4Es, the idle ones after them; the mission readies them on the deck at once in their loadout, held for the player's launch
    // (FlightDeck_ReadyUpTask), for the player's fields only. One of the two sent off as a sortie: the other is parked.
    public static void ArmedAircraftAreParkedReadyOnTheirField()
    {
        var (sim, plan, pending, misawa) = Alert();
        ParkedReady ready = misawa.ParkedReady.SingleOrDefault();
        Squadron phantoms = SquadronAt(sim, "misawa");
        Assert.True(ready != null && ready.Pending == pending && ready.Airframes.SequenceEqual(pending.Airframes) && ready.LoadoutName == "AirToAir" && ready.Squadron == "Default",
                    "the flight parked ready, in its loadout");
        List<int> parked = misawa.ParkedIds["usaf_f-4e"];
        int idle = phantoms.Airframes.Count(a => a.Status == AirframeStatus.Ready);
        Assert.True(pending.Airframes.All(a => parked.Contains(a.Id)) && parked.Count == 2 + idle, $"among Misawa's F-4Es, with its {idle} idle ones ({parked.Count})");
        Assert.True(plan.Units.Where(u => u.Kind == BattleUnitKind.Field && u.SideId == "red").All(f => f.ParkedReady.Count == 0), "none on the enemy's fields");

        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "f10");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(MissionWriter.Write(plan, "F10", folder, new MissionWriterTests.Stores()));
            Dictionary<string, string> keys = ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == misawa.Tag).Value;
            Assert.True(keys.TryGetValue("FlightDeck_ReadyUpTasks", out string n) && n == "1" && keys["FlightDeck_ReadyUpTask1"] == "usaf_f-4e,Default,AirToAir,2,0"
                        && keys["usaf_f-4e"] == $"Default,{2 + idle},Seasoned",
                        $"readied at once on the deck, its launch held ({string.Join(", ", keys.Where(k => k.Key.StartsWith("FlightDeck_ReadyUp")).Select(k => $"{k.Key}={k.Value}"))})");
            Assert.True(ini.Values.Where(s => s.TryGetValue("CampaignTag", out string t) && plan.Units.Any(u => u.Tag == t && u.Kind == BattleUnitKind.Field && u.BaseId != "misawa"))
                            .All(s => !s.ContainsKey("FlightDeck_ReadyUpTasks")), "no ready-up on a field with none");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }

        var (_, half, flight, field) = Alert(sent: 1);
        BattleUnit sortie = half.Units.Single(u => u.Armed == flight);
        Assert.True(field.ParkedReady.Single().Airframes.Count == 1 && !field.ParkedReady.Single().Airframes.Contains(sortie.Airframe), "one sent off, the other parked ready");
    }

    // (The game's ready-up task takes their loadout from the deck's magazine as the mission loads, and finds none if it isn't there.)
    // What an armed flight parked ready carries goes into its field's magazine on top of the stock: its points whole (rounded up) and
    // each accountable category's rounds, the full levels raised to hold them.
    public static void AReadyFlightsLoadIsInItsFieldsMagazine()
    {
        var catalog = new MagazineCatalog();
        var magazine = new FieldMagazine { Points = 10.5, FullPoints = 12 };
        magazine.Stores["Phoenix"] = 1;
        magazine.FullStores["Phoenix"] = 2;
        var ready = new ParkedReady { UnitIni = "usn_f-14a", LoadoutName = "Fleet", Pending = new PendingFlight() };
        ready.Airframes.AddRange(new[] { new Airframe(), new Airframe() });
        BattleFields.AddReady(magazine, catalog, ready);
        Assert.True(magazine.Points == 10.5 + 6 && magazine.FullPoints == 16 && magazine.Stores["Phoenix"] == 9 && magazine.FullStores["Phoenix"] == 9,
                    $"2 x (4 Phoenix, 2.6 points: 5.2, rounded up to 6): {magazine.Points}/{magazine.FullPoints} points, {magazine.Stores["Phoenix"]}/{magazine.FullStores["Phoenix"]} Phoenix");
    }

    // An F-14A's "Fleet" loadout of 4 Phoenix (accountable, category "Phoenix") and 2 Sidewinders (1.3 points each).
    private sealed class MagazineCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            spec.Loadouts.Add(new LoadoutSpec { Name = "Fleet", Weapons = { ["phx"] = 4, ["sdw"] = 2 }, FuelKg = 7000 });
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => ammo == "phx" ? new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Aaw = true, SupplyCategory = "Phoenix" }
            : ammo == "sdw" ? new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Aaw = true, AmmoPoints = 1.3 }
            : _fixed.Weapon(ammo);

        public ShipSpec Ship(string unitIni) => _fixed.Ship(unitIni);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // After the battle (counts, not identity, as the parked ones): never launched, the flight stays armed and held, nothing drawn;
    // both launched in their loadout and one read lost, the flight is gone, the lost one off the squadron (on the report as parked
    // at Misawa), the other in maintenance for its loadout's cool-down, and the stock pays nothing again for them (6 t of fuel each
    // were drawn when they were armed); with one idle F-4E launched too, the loss shared by how many of each launched (2 of 3: the
    // armed), the idle one to maintenance and its 6 t drawn. Misawa destroyed: ((1.0.1 d2-parked) a strike's share of them, none of 2.)
    public static void ParkedReadyAircraftAreSettledAfterTheBattle()
    {
        var (sim, plan, pending, misawa) = Alert();
        BaseStock stock = sim.State.StockOf("misawa");
        int ammo = stock.AmmoOf("AirToAir");
        double fuel = stock.JetFuelT;
        sim.Battles.Apply(plan, new HashSet<string>(), 1, fieldUsed: new Dictionary<string, FieldUse> { [misawa.Tag] = new FieldUse() });
        Assert.True(sim.State.PendingFlights.Contains(pending) && pending.Airframes.Count == 2 && pending.Airframes.All(a => a.Status == AirframeStatus.Armed)
                    && stock.AmmoOf("AirToAir") == ammo && stock.JetFuelT == fuel, "not launched: still armed and held, nothing drawn");

        (sim, plan, pending, misawa) = Alert();
        stock = sim.State.StockOf("misawa");
        fuel = stock.JetFuelT;
        Squadron phantoms = SquadronAt(sim, "misawa");
        List<Airframe> flight = pending.Airframes.ToList();
        int squadron = phantoms.Airframes.Count;
        var use = new FieldUse();
        use.Sortie(sim.Catalog, "usaf_f-4e", "AirToAir");
        use.Sortie(sim.Catalog, "usaf_f-4e", "AirToAir");
        sim.Battles.Apply(plan, new HashSet<string>(), 1, airWingLost: new List<(string, string, string)> { ("blue", misawa.Tag, "usaf_f-4e") },
                          fieldUsed: new Dictionary<string, FieldUse> { [misawa.Tag] = use });
        Assert.True(!sim.State.PendingFlights.Contains(pending) && phantoms.Airframes.Count == squadron - 1, "both launched: the flight is gone, one lost");
        Airframe back = flight.Single(phantoms.Airframes.Contains);
        Assert.True(back.Status == AirframeStatus.Maintenance && Math.Abs((back.Until - sim.State.Now).TotalMinutes - 120) < 1e-6, "the other in maintenance for 2 h");
        Assert.True(Math.Abs(stock.JetFuelT - fuel) < 1e-6, $"nothing drawn again ({fuel - stock.JetFuelT:0.#} t)");
        Assert.True(phantoms.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 1, "no idle one to maintenance");
        Assert.True(sim.State.Reports.Last().Player.Lost.Count(l => l == "usaf_f-4e (parked at Misawa AB)") == 1, $"on the report: {string.Join(", ", sim.State.Reports.Last().Player.Lost)}");

        (sim, plan, pending, misawa) = Alert();
        stock = sim.State.StockOf("misawa");
        fuel = stock.JetFuelT;
        phantoms = SquadronAt(sim, "misawa");
        flight = pending.Airframes.ToList();
        use = new FieldUse();
        for (int i = 0; i < 3; i++)
            use.Sortie(sim.Catalog, "usaf_f-4e", "AirToAir");
        sim.Battles.Apply(plan, new HashSet<string>(), 1, airWingLost: new List<(string, string, string)> { ("blue", misawa.Tag, "usaf_f-4e") },
                          fieldUsed: new Dictionary<string, FieldUse> { [misawa.Tag] = use });
        Assert.True(flight.Count(phantoms.Airframes.Contains) == 1 && phantoms.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 2,
                    "2 armed and 1 idle launched, 1 lost: an armed one; the armed survivor and the idle one in maintenance");
        Assert.True(Math.Abs(fuel - stock.JetFuelT - 6) < 1e-6, $"only the idle one's 6 t drawn ({fuel - stock.JetFuelT:0.#} t)");

        (sim, plan, pending, misawa) = Alert();
        phantoms = SquadronAt(sim, "misawa");
        flight = pending.Airframes.ToList();
        sim.Battles.Apply(plan, new HashSet<string> { misawa.Tag }, 1);
        // ((1.0.1 d2-parked) Destroyed: a full-weight strike's share of the parked ones, about 12 % of 2 rounding to none; both were lost before.)
        Assert.True(BattleFields.HitLost(BattleFields.ParkedHit(true, 0), 2) == 0 && flight.All(phantoms.Airframes.Contains) && sim.State.PendingFlights.Contains(pending)
                    && pending.Airframes.Count == 2, "Misawa destroyed: the flight parked there keeps both, armed");
    }

    // The losses' share (BattleFields.Share): by how many of each, never more than there are of one nor less than the other leaves.
    public static void LossesAreSharedByHowManyOfEachLaunched()
    {
        Assert.True(BattleFields.Share(1, 2, 1) == 1 && BattleFields.Share(1, 1, 2) == 0 && BattleFields.Share(3, 1, 1) == 1 && BattleFields.Share(2, 0, 3) == 0
                    && BattleFields.Share(2, 3, 0) == 2 && BattleFields.Share(3, 2, 1) == 2 && BattleFields.Share(0, 4, 4) == 0,
                    "shared by how many of each");
    }

    // A field's launches overdraw its air-to-air missiles (the game's magazine pools most weapons as points, so
    // a field rich in bombs arms more missiles than its stock of them): Gunfighter 1, parked ready and never launched nor aborted,
    // keeps its whole paid load, armed and held, and the stock stops at none. Nothing of the overdraw is charged to a held flight.
    public static void AHeldReadyFlightKeepsItsLoadWhateverTheFieldDraws()
    {
        var (sim, plan, pending, misawa) = Alert();
        string aam = SupplyClasses.KeyFor(sim.Catalog, "aam");
        BaseStock stock = sim.State.StockOf("misawa");
        stock.Add(aam, 2 - stock.AmmoOf(aam));
        int held = pending.Weapons.TryGetValue("aam", out int n) ? n : 0;
        Assert.True(stock.AmmoOf(aam) == 2 && held == 8, $"(a stock of 2, the flight holding {held})");
        var use = new FieldUse();
        use.Weapons["aam"] = 10;
        sim.Battles.Apply(plan, new HashSet<string>(), 1, fieldUsed: new Dictionary<string, FieldUse> { [misawa.Tag] = use });
        Assert.True(sim.State.PendingFlights.Contains(pending) && pending.Airframes.Count == 2 && pending.Airframes.All(a => a.Status == AirframeStatus.Armed)
                    && pending.Weapons["aam"] == held && stock.AmmoOf(aam) == 0,
                    $"the flight keeps its {pending.Weapons["aam"]} missiles, armed and held; the stock at {stock.AmmoOf(aam)}");
    }

    // --- F27: a carrier group and flights linked in from far off -----------------------------------------------------------------------

    // A battle made by hand at sea: two Sovremennys of red's in the contact, our two Knoxes 250 nm off (beyond the 200 nm join range)
    // and two F-14As 1,300 nm off ((0.26, auto-resolve step 6) 1,000 before: five bands now, two and a half hours, and from 1,000 nm they
    // come in the fifth), linked in by the carrier link (Battles.Link) or in the contact itself (`linked` false).
    private static BattlePlan Linked(bool linked)
    {
        var point = new GeoPoint(25, 135);
        var theirs = new TaskForce { Id = 1, SideId = "red", Name = "SAG" };
        var group = new TaskForce { Id = 2, SideId = "blue", Name = "Carrier group" };
        var tomcats = new Flight { Id = 3, SideId = "blue", Name = "Tomcat 1", UnitIni = "usn_f-14a", LoadoutName = "AirToAir" };
        var engagement = new Engagement { Id = 5, Point = point, PlayerSideId = "blue", EnemySideId = "red", Contacts = { theirs, group, tomcats } };
        if (linked)
            engagement.Linked.AddRange(new[] { group.Id, tomcats.Id });
        var plan = new BattlePlan { Engagement = engagement };
        for (int i = 0; i < 2; i++)
        {
            plan.Units.Add(new BattleUnit { Tag = $"red-{i}", SideId = "red", UnitIni = "wp_ddg_sovremenny", Kind = BattleUnitKind.Ship, TaskForce = theirs, Position = point, GroupId = theirs.Id });
            var knox = new BattleUnit { Tag = $"knox-{i}", SideId = "blue", UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship, TaskForce = group, ShipIndex = i, GroupId = group.Id,
                                        Position = GeoPoint.Offset(point, 180, 250), Hull = new Hull { UnitIni = "usn_ff_knox" } };
            foreach (var (ammo, n) in new[] { ("sam", 20), ("ssm", 4), ("shell", 300) })
                knox.Hull.Ammo[ammo] = n;
            plan.Units.Add(knox);
            plan.Units.Add(new BattleUnit { Tag = $"tomcat-{i}", SideId = "blue", UnitIni = "usn_f-14a", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAir", Flight = tomcats,
                                            GroupId = tomcats.Id, Position = GeoPoint.Offset(point, 270, 1300), AltitudeFt = 20000 });
        }
        plan.Units.Add(new BattleUnit { Tag = "red-air", SideId = "red", UnitIni = "wp_mig-23mld", Kind = BattleUnitKind.Aircraft, LoadoutName = "AirToAir", Position = point, AltitudeFt = 20000 });
        return plan;
    }

    // (Midway's group 250 nm off fought a Kirov SAG to 3 nm; her A-6s 400 nm off struck in the first band.) Linked in from beyond its
    // join range, our Knoxes are not in the auto-resolved exchange: they fire nothing and nothing hits them; Tomcats linked in from
    // 1,300 nm come in by their flying time, too late to fight. In the contact itself, as before, both fight from the start.
    public static void LinkedUnitsFarOffComeInByWhereTheyAre()
    {
        var catalog = new FixedCatalog();
        bool farFought = false, nearFought = false, tomcatsNear = false;
        for (int seed = 1; seed <= 20; seed++)
        {
            AutoResolve.Outcome far = AutoResolve.Resolve(Linked(true), catalog, seed);
            farFought |= far.Fired.Keys.Any(t => t.StartsWith("knox") || t.StartsWith("tomcat")) || far.Destroyed.Any(t => t.StartsWith("knox") || t.StartsWith("tomcat"))
                         || far.Damage.Keys.Any(t => t.StartsWith("knox"));
            AutoResolve.Outcome near = AutoResolve.Resolve(Linked(false), catalog, seed);
            nearFought |= near.Fired.Keys.Any(t => t.StartsWith("knox"));
            tomcatsNear |= near.Fired.Keys.Any(t => t.StartsWith("tomcat"));
        }
        Assert.True(!farFought, "linked from far off: the Knoxes and the Tomcats not in the exchange");
        Assert.True(nearFought && tomcatsNear, "in the contact itself: they fight from the start, as before");
    }

    // --- F29: an automatic Avoid contact -------------------------------------------------------------------------------------------------

    // Escort Flotilla 3 under Avoid contact meets the Frunze Group 90 nm off in open sea; DESRON 15 (Engage all) 50 nm from the enemy on
    // a course at it, never in the contact. The group's own rules break it away (byItself): only it turns away and keeps quiet; DESRON
    // 15's course is its own still. The player's Avoid on the contact screen turns both away, each named.
    public static void AnAutomaticAvoidTurnsAwayOnlyTheGroupsUnderIt()
    {
        for (int id = 1; id <= 60; id++)
        {
            CampaignSim sim = AiInBattleTests.Calm();
            TaskForce frunze = AiInBattleTests.AtSea(sim, "Frunze Group", new GeoPoint(39.5, 134.5));
            TaskForce flotilla = AiInBattleTests.AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(frunze.Position, 150, 90));
            TaskForce desron = AiInBattleTests.AtSea(sim, "DESRON 15", GeoPoint.Offset(frunze.Position, 60, 50));
            flotilla.Rules = Rules.AvoidContact;
            desron.Rules = Rules.EngageAll;
            Assert.True(sim.Orders.SetCourse(desron, frunze.Position, append: false) == null, "(DESRON 15 on a course at the enemy)");
            GeoPoint aim = desron.Route[desron.Route.Count - 1].Point;
            Engagement contact = AiInBattleTests.Meet(sim, null, flotilla, frunze);
            contact.Id = id;
            Assert.True(sim.Battles.AvoidsByItself(contact), "(the contact's groups all under Avoid contact)");
            if (!sim.Battles.Avoid(contact, byItself: true))
                continue;
            Assert.True(flotilla.Route.Count > 0 && sim.State.Disengaged.Any(d => d.A == flotilla.Id && d.WithdrawingId == flotilla.Id), "the group under Avoid contact withdraws");
            Assert.True(desron.Route.Count > 0 && GeoPoint.DistanceNm(desron.Route[desron.Route.Count - 1].Point, aim) < 0.5 && !sim.State.Disengaged.Any(d => d.A == desron.Id)
                        && !sim.State.Withdrawals.Any(w => w.MoverId == desron.Id), "DESRON 15 keeps its course, not held off the enemy");

            sim = AiInBattleTests.Calm();
            frunze = AiInBattleTests.AtSea(sim, "Frunze Group", new GeoPoint(39.5, 134.5));
            flotilla = AiInBattleTests.AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(frunze.Position, 150, 90));
            desron = AiInBattleTests.AtSea(sim, "DESRON 15", GeoPoint.Offset(frunze.Position, 60, 50));
            sim.Orders.SetCourse(desron, frunze.Position, append: false);
            contact = AiInBattleTests.Meet(sim, null, flotilla, frunze);
            contact.Id = id;
            int messages = sim.State.Messages.Count;
            Assert.True(sim.Battles.Avoid(contact), "(the same roll)");
            Assert.True(sim.State.Disengaged.Any(d => d.A == desron.Id && d.WithdrawingId == desron.Id)
                        && sim.State.Messages.Skip(messages).Any(m => m.Text.Contains("avoided") && m.Text.Contains(flotilla.Name) && m.Text.Contains(desron.Name)),
                        "the player's Avoid turns away every group near the enemy, each named");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // --- F30: the report written on leaving, with 100 kept -------------------------------------------------------------------------------

    // With 100 reports kept (Battles.ReportsKept), leaving a battle under fire still writes what fought on onto its own report.
    public static void LeavingWritesOntoTheReportWithAHundredKept()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 997, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        BattlePlan plan = sim.Battles.Plan(engagement, AiInBattleTests.Deploy(tarawa));
        for (int i = 0; i < Battles.ReportsKept; i++)
            Battles.Keep(sim.State, new BattleReport { EngagementId = 10000 + i, At = sim.State.Now, PlayerSideId = "blue" });
        GeoPoint ours = plan.Units.First(u => u.SideId == "blue").Position;
        // ((1.0.1 package 5, item 18: "2. Only what's close fights on") 30 nm, not 80: beyond 40 nm nothing fights on.)
        var alive = plan.Units.ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position : GeoPoint.Offset(ours, 90, 30));
        BattleExit.Result result = BattleExit.Leave(sim, plan, new BattleExit.Readback { Hours = 0.1, Alive = alive, Destroyed = new HashSet<string>() });
        BattleReport report = sim.State.Reports.Last();
        Assert.True(sim.State.Reports.Count == Battles.ReportsKept && result.Settled != null && report.EngagementId == engagement.Id && report.Settled == result.Settled,
                    $"its report says it ({report.Settled ?? "nothing"}; {sim.State.Reports.Count} kept)");
        Assert.True(sim.State.Reports.Where(r => r.EngagementId != engagement.Id).All(r => r.Settled == null), "no other report written to");
    }

    // --- F60: two sorties of one squadron ------------------------------------------------------------------------------------------------

    // Kadena's 18th TFW sends 2 of an armed, held flight (Eagle 1) and 2 idle F-15Cs: two groups (the mission's formations, the report's
    // lines), the armed one under its callsign, each starting beside the other, not on it.
    public static void TwoSortiesOfOneSquadronFlyAsTwoGroups()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = SquadronAt(sim, "kadena");
        PendingFlight pending = Armed(sim, eagles, "usaf_f-15c", 2, "Eagle 1");
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2, Armed = pending });
        var engagement = new Engagement { Id = 998, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> idle = plan.Units.Where(u => u.SideId == "blue" && u.Squadron == eagles && u.Armed == null).ToList();
        List<BattleUnit> armed = plan.Units.Where(u => u.Armed == pending).ToList();
        Assert.True(idle.Count == 2 && armed.Count == 2, "(both sorties in the battle)");
        Assert.True(idle.Select(u => u.GroupId).Distinct().Count() == 1 && armed.Select(u => u.GroupId).Distinct().Count() == 1 && idle[0].GroupId != armed[0].GroupId,
                    $"two groups ({idle[0].GroupId}, {armed[0].GroupId})");
        Assert.True(armed.All(u => u.GroupName == "Eagle 1 (Kadena AB)") && idle.All(u => u.GroupName == $"{eagles.Name} (Kadena AB)"), $"named: {armed[0].GroupName}, {idle[0].GroupName}");
        Assert.True(idle.Concat(armed).All(a => idle.Concat(armed).All(b => a == b || GeoPoint.DistanceNm(a.Position, b.Position) > 0.01)), "none starts on another");

        var twice = new Deployment();
        twice.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        twice.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        plan = sim.Battles.Plan(engagement, twice);
        Assert.True(plan.Units.Where(u => u.Squadron == eagles).Select(u => u.GroupId).Distinct().Count() == 2, "two idle sorties of one squadron: two groups too");
    }

    // --- F61: the briefing's enemy fields ------------------------------------------------------------------------------------------------

    // Without the fog of war the briefing names Knevichi (red, Backfires ready, within 300 nm); not once its runway is out, nor while it
    // rests after another contact's sorties. Under the fog, a field resting is named (that isn't known), one whose runway our strike put
    // out isn't.
    public static void TheBriefingLeavesOutAFieldThatCantLaunch()
    {
        foreach (bool fog in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog);
            var engagement = new Engagement { Id = 999, Point = new GeoPoint(41.5, 137.5), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            Assert.True(sim.Battles.EnemyAirfields(engagement, "blue")?.Contains("Knevichi AB") == true, $"fog {fog}: Knevichi named");
            sim.AI.Memory("red").FieldSorties["knevichi"] = new FieldSortie { When = sim.State.Now, EngagementId = 1 };
            Assert.True((sim.Battles.EnemyAirfields(engagement, "blue")?.Contains("Knevichi AB") == true) == fog, $"fog {fog}: resting {(fog ? "named all the same" : "left out")}");
            sim.AI.Memory("red").FieldSorties.Remove("knevichi");
            sim.State.RunwayDamagedUntil["knevichi"] = sim.State.Now.AddHours(30);
            Assert.True(sim.Battles.EnemyAirfields(engagement, "blue")?.Contains("Knevichi AB") != true, $"fog {fog}: its runway out, left out");
        }
    }

    // --- F62: land units on the battle's line ---------------------------------------------------------------------------------------------

    // An enemy SAM site and a battery destroyed and nothing else: "enemy 0 ships, 2 land units and 0 aircraft lost", not "2 ships".
    public static void TheBattlesLineCountsLandUnitsApart()
    {
        var (sim, plan, _, _) = AirfieldsInBattleTests.World();
        plan.Units.Add(new BattleUnit { Tag = "sam", SideId = "red", UnitIni = "wp_sam_sa-2", Kind = BattleUnitKind.Land, GroupName = "Knevichi AB defences", Position = plan.Engagement.Point });
        plan.Units.Add(new BattleUnit { Tag = "battery", SideId = "red", UnitIni = "wp_ssm_redut", Kind = BattleUnitKind.Land, GroupName = "Knevichi AB defences", Position = plan.Engagement.Point });
        int messages = sim.State.Messages.Count;
        sim.Battles.Apply(plan, new HashSet<string> { "sam", "battery" }, 1);
        Assert.True(sim.State.Messages.Skip(messages).Any(m => m.Text.Contains("ours no losses, enemy 0 ships, 2 land units and 0 aircraft lost")),
                    $"counted apart: {sim.State.Messages.Skip(messages).FirstOrDefault(m => m.Text.StartsWith("Battle"))?.Text}");
    }
}
