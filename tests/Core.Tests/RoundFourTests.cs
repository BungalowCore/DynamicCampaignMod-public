using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// (0.22 R4) The fourth batch: the AI's airfields sortie into contacts (as the player's may), submarines
// replenished at sea, the AI's carriers and groups choosing their port by danger, allied ports, the Soviet small combatants on
// coastal patrol, spy ships shadowing battles, blue's replenishment ships at the start and their warning, the AI's landings
// regrouping on their front, and the R3 nits.
internal static class RoundFourTests
{
    // A group of `units` at sea at `at`, full.
    private static TaskForce AtSea(CampaignSim sim, string side, string name, GeoPoint at, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Nation = side == "red" ? "Soviet" : "US", Position = at, SpeedKnots = 20 };
        foreach (string unit in units)
        {
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {group.Ships.Count + 1}" };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    // The red AI kept from planning (the test gives the orders).
    private static void Still(CampaignSim sim)
    {
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
    }

    private static AiContext Context(CampaignSim sim, string side = "red") => new AiContext
    {
        State = sim.State, Orders = sim.Orders, Catalog = sim.Catalog, Logistics = sim.Logistics, Invasions = sim.Invasions, Missions = sim.Missions,
        Enemies = s => sim.AI.View(s).Enemies, Ai = sim.AI.Memory(side),
    };

    // --- 1. The AI's airfields sortie into contacts -----------------------------------------------------------------------------

    // A contact with our ships at `at`: our group there, the engagement round it.
    private static (Engagement Engagement, Deployment Deployment, TaskForce Ours) ContactAt(CampaignSim sim, GeoPoint at)
    {
        TaskForce ours = AtSea(sim, "blue", "TG 70.1", at, "usn_dd_spruance", "usn_ff_knox_84");
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(ours);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        return (engagement, deployment, ours);
    }

    // The AI deploys aircraft from bases within 300 nm when there is a contact at sea: Knevichi's
    // Backfires, 150 nm off a contact with our ships, take off against them in their anti-ship loadout, as many as our ships call
    // for (not two thirds of the field at a lone frigate): our two ships, 10 each (AAW+ASuW+ASW), × the
    // Commander's InterceptShare over 7 an aircraft: 3; heading for our ships; their weapons come off the field's stock once the
    // battle is over (as the player's sorties), and they go into maintenance. A field beyond the 300 nm doesn't.
    public static void AiFieldsWithinReachSortieIntoAContact()
    {
        CampaignSim sim = TestWorld.NewSim();
        Still(sim);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        var (engagement, deployment, ours) = ContactAt(sim, new GeoPoint(41.5, 133.5));
        Squadron backfires = sim.State.Squadrons.Single(s => s.Name == "Backfire Regiment");
        GeoPoint knevichi = sim.State.Position(sim.State.Definition.Base("knevichi"));
        Assert.True(GeoPoint.DistanceNm(knevichi, engagement.Point) <= engagement.Ranges.AirJoinNm, "(Knevichi within 300 nm)");
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> sortied = plan.Units.Where(u => u.FieldSortie).ToList();
        int needed = (int)Math.Ceiling(Commander.InterceptShare * 2 * (3 + 4 + 3) / Battles.SortieAntiShipRating);
        Assert.True(needed == 3 && sim.Battles.SortieNeeds(plan) == (3, 0), $"(3 needed: {sim.Battles.SortieNeeds(plan)})");
        Assert.True(sortied.Count == 3 && sortied.All(u => u.Squadron == backfires && u.SideId == "red" && u.LoadoutName == "AntiShip" && u.MissionType == "AntiShip"
                                                        && u.HomeField is GeoPoint home && GeoPoint.DistanceNm(home, knevichi) < 0.1),
            $"3 of its 12 Backfires at our two ships ({sortied.Count}: {string.Join(", ", sortied.Select(u => u.LoadoutName))})");
        Assert.True(sortied.All(u => u.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, ours.Position) < 30), "heading for our ships, not over their field");
        BaseStock stock = sim.State.StockOf("knevichi");
        int before = stock.Ammo.Values.Sum();
        var fired = sortied.ToDictionary(u => u.Tag, u => new Dictionary<string, int> { ["asm"] = 2 });
        sim.Battles.Apply(plan, new HashSet<string>(), 1, fired);
        Assert.True(before - stock.Ammo.Values.Sum() == 6, $"their missiles from the field's stock ({before} -> {stock.Ammo.Values.Sum()})");
        Assert.True(backfires.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 3, "in maintenance after");

        CampaignSim far = TestWorld.NewSim();
        Still(far);
        var (beyond, farDeployment, _) = ContactAt(far, new GeoPoint(36.0, 137.0));
        Assert.True(GeoPoint.DistanceNm(far.State.Position(far.State.Definition.Base("knevichi")), beyond.Point) > beyond.Ranges.AirJoinNm, "(Knevichi beyond 300 nm)");
        Assert.True(!far.Battles.Plan(beyond, farDeployment).Units.Any(u => u.FieldSortie && u.Squadron?.BaseId == "knevichi"), "a field beyond reach sends none");
    }

    // As many as the threat calls for: a lone frigate, the least (SortieLeast, 2); a big group, SortieMostPerField from a field at
    // most (Knevichi's 24 Backfires, a third kept: 16 could go, 8 do). A field joins one contact at a time (SortieRespiteHours):
    // the same contact planned again, the same sorties; another within 2 h, none from it; after, again.
    public static void AiFieldSortiesMatchTheThreatAndRest()
    {
        CampaignSim sim = TestWorld.NewSim();
        Still(sim);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        Squadron backfires = sim.State.Squadrons.Single(s => s.Name == "Backfire Regiment");
        for (int i = 0; i < 12; i++)
            backfires.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "wp_tu-22m2", Status = AirframeStatus.Ready });
        var at = new GeoPoint(41.5, 133.5);
        TaskForce frigate = AtSea(sim, "blue", "Lone Frigate", at, "usn_ff_knox_84");
        var lone = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        lone.Contacts.Add(frigate);
        var alone = new Deployment();
        alone.TaskForces.Add(frigate);
        Assert.True(sim.Battles.Plan(lone, alone).Units.Count(u => u.FieldSortie) == Battles.SortieLeast, "a lone frigate: 2");
        BattlePlan lonePlan = sim.Battles.Plan(lone, alone);
        Assert.True(lonePlan.Units.Count(u => u.FieldSortie) == Battles.SortieLeast, "the same contact again: the same");

        TaskForce big = AtSea(sim, "blue", "TG 70.2", at, Enumerable.Repeat("usn_dd_spruance", 8).ToArray());
        var contact = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        contact.Contacts.Add(big);
        var deployment = new Deployment();
        deployment.TaskForces.Add(big);
        // (0.22 R4b: the deployment screen's estimate plans a battle too: a contact only planned, then avoided, rests
        // no field. Rested once its battle is applied.)
        Assert.True(sim.Battles.Plan(contact, deployment).Units.Any(u => u.FieldSortie && u.Squadron == backfires) && !sim.AI.Memory("red").FieldSorties.ContainsKey("knevichi"),
            "the lone contact only planned: Knevichi doesn't rest");
        sim.Battles.Apply(lonePlan, new HashSet<string>(), 0.5, autoResolved: true);
        sim.State.TaskForces.Remove(frigate);
        Assert.True(sim.Battles.Plan(contact, deployment).Units.Count(u => u.FieldSortie && u.Squadron == backfires) == 0, "another contact within 2 h of its battle: Knevichi rests");
        sim.State.Now = sim.State.Now.AddHours(Battles.SortieRespiteHours);
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        Assert.True(sim.Battles.SortieNeeds(plan).AntiShip > Battles.SortieMostPerField && plan.Units.Count(u => u.FieldSortie && u.Squadron == backfires) == Battles.SortieMostPerField,
            $"2 h later, a big group: 8 from the field at most ({plan.Units.Count(u => u.FieldSortie)} of {sim.Battles.SortieNeeds(plan).AntiShip} needed)");
    }

    // The fixed catalogue with the Backfire's legs short (`shortNm` clean).
    private sealed class ShortLegs : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        private readonly double _shortNm;
        public ShortLegs(double shortNm) => _shortNm = shortNm;
        public ShipSpec Ship(string unitIni) => _fixed.Ship(unitIni);
        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            if (unitIni == "wp_tu-22m2")
                spec.CruiseRangeNm = _shortNm;
            return spec;
        }
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // What a field doesn't send: none with its runway out; none whose way there and back (and 50 nm over the battle) is beyond its
    // legs; at our aircraft, fighters, keeping 4 back (Sokol's 6 Su-15s: 2 go), its transports neither sent nor counted in its
    // share kept (12 Il-62s there: still 2).
    public static void AiFieldSortiesLeaveOutWhatCantGo()
    {
        CampaignSim sim = TestWorld.NewSim();
        Still(sim);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        var (engagement, deployment, _) = ContactAt(sim, new GeoPoint(41.5, 133.5));
        sim.State.RunwayDamagedUntil["knevichi"] = sim.State.Now.AddHours(6);
        Assert.True(!sim.Battles.Plan(engagement, deployment).Units.Any(u => u.FieldSortie && u.Squadron?.BaseId == "knevichi"), "its runway out: none");

        var catalog = new ShortLegs(300);
        var legs = new CampaignSim(StateFactory.Create(CampaignDefinition.Load(TestPaths.Fixture), catalog), TestWorld.Nav, catalog);
        Still(legs);
        legs.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        var (far, farDeployment, _) = ContactAt(legs, new GeoPoint(41.5, 133.5));
        Assert.True(!legs.Battles.Plan(far, farDeployment).Units.Any(u => u.FieldSortie && u.Squadron?.BaseId == "knevichi"), "beyond its legs there and back: none");

        CampaignSim north = TestWorld.NewSim();
        Still(north);
        north.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        Squadron su15 = north.State.Squadrons.Single(s => s.Name == "Interceptor Regiment");
        su15.Airframes.RemoveRange(0, 6);
        for (int i = 0; i < 12; i++)
            su15.Airframes.Add(new Airframe { Id = north.State.NextId(), UnitIni = "civ_il-62", Status = AirframeStatus.Ready });
        var point = new GeoPoint(46.0, 145.5);
        Assert.True(GeoPoint.DistanceNm(north.State.Position(north.State.Definition.Base("sokol")), point) <= 300
                    && GeoPoint.DistanceNm(north.State.Position(north.State.Definition.Base("knevichi")), point) > 300, "(Sokol within reach, Knevichi not)");
        var air = new Engagement { Id = north.State.NextId(), Point = point, At = north.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var flights = new Deployment();
        flights.Sorties.Add(new AirfieldSortie { Squadron = north.State.Squadrons.First(s => s.Name == "2nd Air Wing"), UnitIni = "jasdf_f-4ej", LoadoutName = "AirToAir", Count = 6 });
        BattlePlan plan = north.Battles.Plan(air, flights);
        List<BattleUnit> fighters = plan.Units.Where(u => u.FieldSortie && u.SideId == "red").ToList();
        Assert.True(north.Battles.SortieNeeds(plan) == (0, 6), $"(6 fighters needed: {north.Battles.SortieNeeds(plan)})");
        Assert.True(fighters.Count == 2 && fighters.All(u => u.UnitIni == "wp_su-15" && u.LoadoutName == "AirToAir" && u.MissionType == "AntiAir"),
            $"2 of its 6 Su-15s, 4 kept, no transport ({string.Join(", ", fighters.Select(u => u.UnitIni))})");
    }

    // Under the fog of war the fields' sorties come as a surprise: "possible others", out of the estimate, unless a flight of ours
    // has seen the field's aircraft; the contact briefing says which enemy fields are within reach.
    public static void AiFieldSortiesUnderTheFogArePossibleOthers()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        Still(sim);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        var (engagement, deployment, _) = ContactAt(sim, new GeoPoint(41.5, 133.5));
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> sortied = plan.Units.Where(u => u.FieldSortie).ToList();
        Assert.True(sortied.Count > 0 && sortied.All(u => !AutoResolve.Seen(sim.State, plan, u)), "not seen before the battle");
        Assert.True(AutoResolve.Unseen(plan, sim.State) >= 1 && AutoResolve.Assumed(plan, sim.State, sim.Catalog).Units.All(u => !u.FieldSortie), "possible others, out of the estimate");
        sim.State.IntelOf("blue").Bases["knevichi"] = new BaseSighting { Holder = "red", At = sim.State.Now, ForcesAt = sim.State.Now.AddHours(-2), Aircraft = 12 };
        Assert.True(sortied.All(u => AutoResolve.Seen(sim.State, plan, u)), "seen: its aircraft seen on the ground lately");
        List<string> enemy = ContactBriefing.Of(sim, engagement).Sections.First(s => s.Title == "ENEMY FORCES").Lines;
        Assert.True(enemy.Any(l => l.Contains("Aircraft from Knevichi AB may join")), string.Join(" | ", enemy));
    }

    // --- 2. Submarines replenished at sea ---------------------------------------------------------------------------------------

    // Any replenishment ship at sea replenishes them: a submarine group is replenished as any group (fuel and
    // weapons from the loads); alongside it is surfaced, seen at a surface sensor's range, and dives again after.
    public static void SubmarinesAreReplenishedAtSea()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.replenishment["usn_aoe_sacramento"] = new ReplenishmentDefinition { fuelT = 3000, ammoT = 60 });
        sim.State.AiSides.Clear();
        var at = new GeoPoint(30.0, 140.0);
        TaskForce boats = AtSea(sim, "blue", "SUBRON 9", at, "usn_ss_barbel");
        boats.Ships[0].Fuel = 0.3;
        boats.Ships[0].Ammo["ssm"] = 2;
        TaskForce oiler = AtSea(sim, "blue", "TG Sacramento", GeoPoint.Offset(at, 90, 12), "usn_aoe_sacramento");
        oiler.Ships[0].Cargo = new BaseStock { ShipFuelT = 3000 };
        oiler.Ships[0].Cargo.Add("AntiShip", 50);
        Assert.True(sim.Missions.Replenish(oiler, boats) == null && oiler.Mission?.Kind == MissionKind.Replenish, "under way, a submarine group too");
        TaskForce watcher = AtSea(sim, "red", "Watcher", GeoPoint.Offset(at, 270, 60), "wp_rkr_kynda");
        sim.Detection.Update();
        Assert.True(!sim.State.IntelOf("red").Contacts.ContainsKey(boats.Id), $"(submerged, 60 nm off: not heard; {sim.State.IntelOf("red").Contacts.GetValueOrDefault(boats.Id)?.Source})");
        oiler.Position = GeoPoint.Offset(at, 90, 1);
        Assert.True(Detection.Surfaced(boats, sim.State.Movers), "alongside: surfaced");
        sim.Detection.Update();
        Assert.True(sim.State.IntelOf("red").Contacts.TryGetValue(boats.Id, out Contact seen) && seen.Kind == ContactKind.Surface, "seen on the surface");
        sim.State.TaskForces.Remove(watcher);
        for (int hour = 0; hour < 12 && oiler.Mission != null; hour++)
            sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(oiler.Mission == null && boats.Ships[0].Fuel >= 0.999 && Logistics.Aboard(boats.Ships[0], "ssm") == 8, "refuelled and rearmed from the loads");
        Assert.True(!Detection.Surfaced(boats, sim.State.Movers), "dived again");
    }

    // --- 3. Danger-aware depots ---------------------------------------------------------------------------------------------------

    // A red carrier short of its wing in the Sea of Japan (the Kitty Hawk of the wing catalogue, red's here), with Vladivostok and
    // Shanghai its depots; blue's groups at sea on the way north if `danger`.
    private static (CampaignSim Sim, TaskForce Carrier) Hollow(bool danger)
    {
        CampaignSim sim = CarrierWingTests.Sim(c =>
        {
            c.bases.First(b => b.id == "vladivostok").depot = true;
            c.bases.First(b => b.id == "shanghai").depot = true;
        });
        Still(sim);
        sim.State.TaskForces.RemoveAll(t => t.AtSea && t.Name != "CVBG Kitty Hawk");
        TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        carrier.SideId = "red";
        carrier.Nation = "Soviet";
        carrier.PortId = null;
        carrier.Position = new GeoPoint(36.0, 130.5);
        carrier.Route.Clear();
        Hull hawk = CarrierWingTests.KittyHawk(sim);
        for (int i = 0; i < 15; i++)
            CarrierWings.Lose(sim.Catalog.Ship(hawk.UnitIni), hawk, "usn_f-14a");
        // ((Rework P2) A short carrier wants a depot only where the game master refills it: its side taken over,
        // CarrierWings.CanRefillWing.)
        sim.AI.Memory("red").TakenOver = true;
        if (danger)
            foreach (GeoPoint p in new[] { new GeoPoint(41.0, 131.5), new GeoPoint(41.8, 131.3), new GeoPoint(42.2, 132.6) })
                AtSea(sim, "blue", $"TG {p.Lat}", p, "usn_dd_spruance", "usn_dd_spruance", "usn_ff_knox_84", "usn_ff_knox_84");
        return (sim, carrier);
    }

    private static string Ways(CampaignSim sim, TaskForce carrier) =>
        string.Join("; ", AiTask.DepotWays(Context(sim), carrier).Select(w => $"{w.Port.id} {w.Nm:0} nm, threat {w.Threat:0.00}, cost {w.Cost:0}"));

    // An AI carrier that can't reach a depot for new aircraft, because it was lost or it deems it too dangerous (for example crossing near Korea
    // and Japan to get to Vladivostok), may decide to go for another depot: with blue's
    // groups on the way north it goes for Shanghai; with the way clear the nearer Vladivostok still wins; Vladivostok lost, Shanghai.
    public static void ACarrierChoosesTheSaferDepot()
    {
        var (safe, carrier) = Hollow(danger: false);
        Assert.True(AiTask.WantsDepot(Context(safe), carrier), "(its wing short, points to pay)");
        Assert.True(AiTask.DepotFor(Context(safe), carrier)?.id == "vladivostok", $"a safe short way wins: {Ways(safe, carrier)}");
        var (risky, threatened) = Hollow(danger: true);
        Assert.True(AiTask.DepotFor(Context(risky), threatened)?.id == "shanghai", $"the dangerous way north: Shanghai instead: {Ways(risky, threatened)}");
        var (lost, cut) = Hollow(danger: false);
        lost.State.BaseOwner["vladivostok"] = "blue";
        Assert.True(AiTask.DepotFor(Context(lost), cut)?.id == "shanghai", "a lost depot is skipped");
    }

    // On its way, a new threat across it: its look every RerouteHours (Commander.Reroute) weighs the way as it sails it (its route
    // left, no search: the spikes), and only once the threat on it has risen looks for another depot, and
    // turns for it.
    public static void ACarrierOnItsWayTurnsForAnotherDepot()
    {
        var (sim, carrier) = Hollow(danger: false);
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = carrier.Id, PortId = "vladivostok", Ordered = true, Since = sim.State.Now });
        Assert.True(sim.Orders.SetCourse(carrier, sim.State.Position(sim.State.Definition.Base("vladivostok")), append: false) == null && carrier.DestinationPortId == "vladivostok",
            "(sailing for Vladivostok)");
        int routes = sim.Nav.Routes;
        sim.AI.Commander.Reroute(sim.AI.View("red"), ai, Context(sim));
        Assert.True(carrier.DestinationPortId == "vladivostok" && ai.RouteThreat.ContainsKey(carrier.Id) && sim.Nav.Routes == routes,
            $"the way clear: on it goes, its way weighed as sailed, no route asked for ({sim.Nav.Routes - routes})");
        foreach (GeoPoint p in new[] { new GeoPoint(41.0, 131.5), new GeoPoint(41.8, 131.3), new GeoPoint(42.2, 132.6) })
            AtSea(sim, "blue", $"TG {p.Lat}", p, "usn_dd_spruance", "usn_dd_spruance", "usn_ff_knox_84", "usn_ff_knox_84");
        sim.AI.Commander.Reroute(sim.AI.View("red"), ai, Context(sim));
        Assert.True(carrier.DestinationPortId == "vladivostok", "(not looked at again before RerouteHours)");
        sim.State.Now = sim.State.Now.AddHours(RouteDanger.RerouteHours);
        sim.AI.Commander.Reroute(sim.AI.View("red"), ai, Context(sim));
        Assert.True(carrier.DestinationPortId == "shanghai" && ai.Tasks.OfType<ReturnTask>().Single(t => t.MoverId == carrier.Id).PortId == "shanghai",
            $"turned for Shanghai ({carrier.DestinationPortId}): {Ways(sim, carrier)}");
    }

    // Any group going home weighs the danger too, lighter: east of Korea with the way clear it goes for Vladivostok (or Bolshoy
    // Kamen beside it), the nearest; with blue's groups off Peter the Great Gulf (4 of 8 ships), for Sovetskaya Gavan, further but less dangerous.
    public static void AGroupGoingHomeAvoidsADangerousWay()
    {
        CampaignSim sim = TestWorld.NewSim();
        Still(sim);
        TaskForce group = AtSea(sim, "red", "Krivak Group", new GeoPoint(41.0, 138.5), "wp_skr_krivak1", "wp_skr_krivak2");
        var context = Context(sim);
        string Said(List<RouteDanger.Way> ways) => string.Join("; ", ways.Select(w => $"{w.Port.id} {w.Nm:0} nm, threat {w.Threat:0.00}, cost {w.Cost:0}"));
        List<RouteDanger.Way> clear = AiTask.HomeWays(context, group);
        Assert.True(clear.FirstOrDefault()?.Port.id is "vladivostok" or "bolshoy_kamen", $"the way clear: the nearest ({Said(clear)})");
        foreach (GeoPoint p in new[] { new GeoPoint(42.9, 132.0), new GeoPoint(42.8, 132.5), new GeoPoint(42.6, 131.8), new GeoPoint(43.0, 133.0) })
            AtSea(sim, "blue", $"TG {p.Lat}", p, Enumerable.Repeat("usn_dd_spruance", 8).ToArray());
        List<RouteDanger.Way> threatened = AiTask.HomeWays(context, group);
        RouteDanger.Way chosen = threatened.FirstOrDefault();
        Assert.True(chosen?.Port.id == "sovetskaya_gavan" && Math.Abs(chosen.Cost - chosen.Nm * (1 + RouteDanger.HomeWeight * chosen.Threat)) < 1e-6,
            $"blue's groups across it: Sovetskaya Gavan instead ({Said(threatened)})");
    }

    // The gauntlet: a carrier short of its wing whose every depot's way is past RouteDanger.Gauntlet (blue's groups across both:
    // north to Vladivostok and through the Korea Strait to Shanghai) sails for none: it goes home as any group, there to wait
    // (its magazine refilled); on its way to a depot, every way past it, it turns for a port of its own, told.
    public static void ACarrierHoldsInAPortRatherThanRunTheGauntlet()
    {
        var (sim, carrier) = Hollow(danger: false);
        void Across(CampaignSim s)
        {
            foreach (GeoPoint p in new[] { new GeoPoint(41.0, 131.5), new GeoPoint(41.8, 131.3), new GeoPoint(42.2, 132.6), new GeoPoint(34.6, 129.6), new GeoPoint(34.0, 128.8), new GeoPoint(33.0, 127.0) })
                AtSea(s, "blue", $"TG {p.Lat}", p, Enumerable.Repeat("usn_dd_spruance", 8).ToArray());
        }
        Across(sim);
        List<RouteDanger.Way> ways = AiTask.DepotWays(Context(sim), carrier);
        Assert.True(ways.Count == 2 && ways.All(w => w.Threat >= RouteDanger.Gauntlet), $"(both ways past the gauntlet: {Ways(sim, carrier)})");
        Assert.True(AiTask.WantsDepot(Context(sim), carrier) && AiTask.DepotFor(Context(sim), carrier) == null, "no depot it would sail for");
        var home = new ReturnTask { Id = sim.State.NextId(), MoverId = carrier.Id, Since = sim.State.Now };
        sim.AI.Memory("red").Tasks.Add(home);
        Assert.True(home.Execute(Context(sim)) && carrier.DestinationPortId is string port && sim.State.OwnerOf(port) == "red"
                    && AiTask.HomeWays(Context(sim), carrier).FirstOrDefault()?.Port.id == port, $"home as any group ({carrier.DestinationPortId})");

        var (onWay, sailing) = Hollow(danger: false);
        SideAiState ai = onWay.AI.Memory("red");
        ai.Tasks.Add(new ReturnTask { Id = onWay.State.NextId(), MoverId = sailing.Id, PortId = "vladivostok", Ordered = true, Since = onWay.State.Now });
        onWay.Orders.SetCourse(sailing, onWay.State.Position(onWay.State.Definition.Base("vladivostok")), append: false);
        Across(onWay);
        onWay.AI.Commander.Reroute(onWay.AI.View("red"), ai, Context(onWay));
        Assert.True(sailing.DestinationPortId != null && sailing.DestinationPortId != "vladivostok" && !onWay.State.IsDepot(onWay.State.Base(sailing.DestinationPortId))
                    && onWay.State.Messages.Any(m => m.Text.Contains("no depot can be reached safely")), $"on its way: turned for a port of its own, told ({sailing.DestinationPortId})");
    }

    // Under the fog (the real campaign's default) the AI weighs what its side knows: the enemy's bases where they are (an airfield,
    // a naval base, a port, by kind), their forces as it last saw them (its own flights' and bases' looks, Invasions.LookAtBases,
    // every side's now), else what such a base holds; an enemy group only once it is a contact.
    // ((Rework P1: no fog of war for the enemy AI) All of that blind, F7's override (CampaignState.EnemyBlind). Knowing, the base's
    // forces as they are, whatever it saw, and every group, seen or not (RouteDanger.Threat, Knowledge.Truth).)
    public static void UnderTheFogABaseCountsAsLastSeenOrAsSuchABaseHolds()
    {
        CampaignSim knows = TestWorld.NewSim(c => c.fogOfWar = true);
        Still(knows);
        BaseDefinition port = knows.State.Definition.Base("sasebo");
        GeoPoint off = GeoPoint.Offset(knows.State.Position(port), 270, 120);
        var way = new List<GeoPoint> { off, GeoPoint.Offset(off, 270, 10) };
        double truly = RouteDanger.Threat(Context(knows), "red", way);
        knows.State.IntelOf("red").Bases[port.id] = new BaseSighting { Holder = "blue", At = knows.State.Now, ForcesAt = knows.State.Now, ShipsInPort = 40, Aircraft = 0 };
        Assert.True(Math.Abs(RouteDanger.Threat(Context(knows), "red", way) - truly) < 1e-9, $"knowing: what it saw changes nothing ({truly:0.00})");
        int ships = knows.State.TaskForces.Where(t => !t.AtSea && t.PortId == port.id && t.SideId == "blue" && t.Convoy == null).Sum(t => t.Ships.Count);
        knows.State.TaskForces.RemoveAll(t => !t.AtSea && t.PortId == port.id && t.SideId == "blue");
        Assert.True(Math.Abs(truly - RouteDanger.Threat(Context(knows), "red", way) - ships / RouteDanger.ShipsUnit) < 1e-9, $"knowing: its {ships} ships in port as they are");
        double emptied = RouteDanger.Threat(Context(knows), "red", way);
        AtSea(knows, "blue", "TG Unseen", GeoPoint.Offset(off, 0, 30), "usn_dd_spruance", "usn_dd_spruance", "usn_ff_knox_84", "usn_ff_knox_84");
        Assert.True(RouteDanger.Threat(Context(knows), "red", way) >= emptied + 1 - 1e-9, "knowing: a group never seen counted");

        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.EnemyBlind = true;
        Still(sim);
        var context = Context(sim);
        BaseDefinition sasebo = sim.State.Definition.Base("sasebo");
        GeoPoint start = GeoPoint.Offset(sim.State.Position(sasebo), 270, 120);
        var route = new List<GeoPoint> { start, GeoPoint.Offset(start, 270, 10) };
        double assumed = RouteDanger.Threat(context, "red", route);
        double held = (sasebo.kind == BaseKind.NavalBase ? RouteDanger.AssumedShips : RouteDanger.AssumedShips / 2.0) / RouteDanger.ShipsUnit;
        Assert.True(assumed >= RouteDanger.BaseThreatOf(sasebo) + held - 1e-9, $"unseen: what such a base holds ({assumed:0.00})");
        SideIntel intel = sim.State.IntelOf("red");
        intel.Bases[sasebo.id] = new BaseSighting { Holder = "blue", At = sim.State.Now, ForcesAt = sim.State.Now.AddHours(-2), ShipsInPort = 0, Aircraft = RouteDanger.AssumedAircraft };
        double empty = RouteDanger.Threat(context, "red", route);
        Assert.True(Math.Abs(assumed - empty - held) < 1e-9, $"seen empty lately: less ({assumed:0.00} -> {empty:0.00})");
        intel.Bases[sasebo.id].ShipsInPort = 12;
        Assert.True(Math.Abs(RouteDanger.Threat(context, "red", route) - empty - 12 / RouteDanger.ShipsUnit) < 1e-9, "seen full: as seen");
        intel.Bases[sasebo.id].ForcesAt = sim.State.Now.AddHours(-RouteDanger.SeenHours - 1);
        Assert.True(Math.Abs(RouteDanger.Threat(context, "red", route) - assumed) < 1e-9, "a look too old: as such a base holds again");
        TaskForce unseen = AtSea(sim, "blue", "TG Unseen", GeoPoint.Offset(start, 0, 30), "usn_dd_spruance", "usn_dd_spruance", "usn_ff_knox_84", "usn_ff_knox_84");
        Assert.True(Math.Abs(RouteDanger.Threat(context, "red", route) - assumed) < 1e-9, "a group it hasn't seen: nothing");
        intel.Contacts[unseen.Id] = new Contact { MoverId = unseen.Id, Kind = ContactKind.Surface, Position = unseen.Position, LastSeen = sim.State.Now, FixTime = sim.State.Now, FixPosition = unseen.Position, Count = 4 };
        Assert.True(RouteDanger.Threat(context, "red", route) >= assumed + 1 - 1e-9, "seen: counted");
    }

    // An example, in the real campaign under the fog: from the Korea Strait a carrier short of its wing goes for Shanghai,
    // not past Korea and Japan to Vladivostok; from east of Tokyo (Vladivostok past the whole of Japan's coast, past the gauntlet)
    // for Cam Ranh, though Vladivostok's way would cost less were it sailed; off Honshu's Pacific coast none: it holds in a port of
    // its own. The AI's own looks at the enemy's bases are kept (LookAtBases).
    // ((Rework P1) Tuned on what it saw: blind, F7's override (CampaignState.EnemyBlind). Knowing the true ports and fields, the ways weigh
    // otherwise; the gauntlet's numbers are not tuned again here.)
    public static void UnderTheFogTheCoastOfJapanIsAGauntlet()
    {
        CampaignSim sim = PerfTests.RealCampaign();
        sim.State.EnemyBlind = true;
        Assert.True(sim.State.Definition.fogOfWar, "(the fog on, the real default)");
        Still(sim);
        // ((Rework A) Steps of 100 s, 10 min before: the same miles sailed at 6x, Movement.ShipMapFactor, the opening's groups where they were.)
        for (int i = 0; i < 6; i++)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10 / Movement.ShipMapFactor));
        }
        Assert.True(sim.State.IntelOf("red").Bases.Count > 0, $"red's own looks at blue's bases ({sim.State.IntelOf("red").Bases.Count})");
        // ((1.0.1 clean-up: stale since 1.0.1's Island by Island opening, not a bug) The Soviet opening force now starts off the
        // Goto Islands, and red sees CVBG Midway and Escort Flotilla 2 (now at sea off southern Kyushu, no longer in Sasebo) in its first
        // minutes, 230 nm from the Korea Strait: (5 + 3) / GroupUnit = 2 more on every way from there (6.5, past the gauntlet), rightly. The
        // case is the coast's: its ways are weighed on the bases alone (no known group; the same figures as 1.0's, which saw none), and
        // the groups seen are checked to weigh on top of them.)
        var context = Context(sim);
        IReadOnlyList<KnownEnemy> seen = sim.AI.View("red").Enemies;
        context.Enemies = _ => new List<KnownEnemy>();
        List<RouteDanger.Way> From(GeoPoint at, out string said)
        {
            var probe = new TaskForce { Id = sim.State.NextId(), Name = "Probe", SideId = "red", Nation = "Soviet", Position = at, SpeedKnots = 20 };
            probe.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_skr_krivak1", Fuel = 1 });
            List<RouteDanger.Way> ways = AiTask.DepotWays(context, probe);
            said = string.Join("; ", ways.Select(w => $"{w.Port.id} {w.Nm:0} nm, threat {w.Threat:0.0}, cost {w.Cost:0}"));
            return ways;
        }
        // (DepotFor's choice.)
        string Choice(List<RouteDanger.Way> ways) => ways.Where(w => w.Threat < RouteDanger.Gauntlet).OrderBy(w => w.Cost).FirstOrDefault()?.Port.id;
        List<RouteDanger.Way> strait = From(new GeoPoint(33.5, 128.2), out string s1);
        Assert.True(Choice(strait) == "shanghai", $"from the Korea Strait: Shanghai ({s1})");
        RouteDanger.Way shanghai = strait.Single(w => w.Port.id == "shanghai");
        var near = seen.Where(e => e.Kind == ContactKind.Surface && shanghai.Route.Any(p => GeoPoint.DistanceNm(p, e.Position) <= RouteDanger.DangerNm)).ToList();
        Assert.True(near.Count > 0, "(the opening's blue groups seen near the strait's way)");
        double withThem = RouteDanger.Threat(context, "red", shanghai.Route, seen);
        Assert.True(Math.Abs(withThem - shanghai.Threat - near.Sum(e => Math.Max(1, e.Count) / RouteDanger.GroupUnit)) < 1e-9,
            $"the groups red has seen near the way weigh on top of the coast ({shanghai.Threat:0.0} → {withThem:0.0}; {string.Join(", ", near.Select(e => $"{e.MoverId} × {e.Count}"))})");
        List<RouteDanger.Way> tokyo = From(new GeoPoint(35.0, 145.0), out string s2);
        RouteDanger.Way vladivostok = tokyo.Single(w => w.Port.id == "vladivostok");
        Assert.True(Choice(tokyo) == "cam_ranh" && vladivostok.Threat >= RouteDanger.Gauntlet && tokyo.All(w => w.Cost >= vladivostok.Cost),
            $"from east of Tokyo: Cam Ranh, Vladivostok past the gauntlet ({s2})");
        List<RouteDanger.Way> honshu = From(new GeoPoint(33.0, 138.0), out string s3);
        Assert.True(Choice(honshu) == null, $"off Honshu: none ({s3})");
    }

    // A patrol group's chase is leashed (the Commander's Leashed): over once its target is past CoastalNm of its base, given up
    // (not sent after it again for a while); any other group's chase isn't.
    public static void APatrolGroupsChaseIsLeashed()
    {
        CampaignSim sim = SmallCraftWorld();
        Still(sim);
        TaskForce boats = sim.State.TaskForces.Single(t => t.Name == "Fujian Missile Boat Squadron");
        GeoPoint fuzhou = sim.State.Position(sim.State.Definition.Base("fuzhou"));
        Assert.True(sim.Orders.Sortie(boats) == null, "(out of port)");
        TaskForce target = AtSea(sim, "blue", "Target", GeoPoint.Offset(fuzhou, 100, 80), "usn_ff_knox_84");
        InterceptTask chase = sim.AI.Commander.Leashed(new InterceptTask { Id = sim.State.NextId(), MoverId = boats.Id, TargetId = target.Id, Why = "test", Since = sim.State.Now }, boats);
        Assert.True(chase.HomeId == "fuzhou" && chase.LeashNm == Commander.CoastalNm, $"leashed to its base ({chase.HomeId}, {chase.LeashNm})");
        TaskForce sag = sim.State.TaskForces.First(t => t.SideId == "red" && sim.AI.Commander.KindOf(t) == Commander.GroupKind.SurfaceAction);
        Assert.True(sim.AI.Commander.Leashed(new InterceptTask { MoverId = sag.Id, TargetId = target.Id }, sag).HomeId == null, "a surface action group's isn't");
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(chase);
        AiContext context = Context(sim);
        context.Locate = (side, id) => sim.State.TaskForces.FirstOrDefault(t => t.Id == id)?.Position;
        context.LocateWithin = (side, id, hours) => context.Locate(side, id);
        Assert.True(chase.Execute(context) && !chase.Homeward, "within its leash: after it");
        target.Position = GeoPoint.Offset(fuzhou, 100, Commander.CoastalNm + 20);
        chase.Execute(context);
        Assert.True(InterceptTask.GaveUp(ai, sim.State, boats.Id, target.Id), "past it: given up");
    }

    // --- 4. Allied ports ----------------------------------------------------------------------------------------------------------

    // Soviet ships replenish in Chinese ports and vice versa: a Soviet port holds loads of the Chinese types based
    // within Logistics.AlliedPortNm of it too (not only its own nation's); a Soviet group rearms in a Chinese port; an older save's
    // ports gain them once.
    public static void AlliedPortsHoldTheirAlliesTypes()
    {
        CampaignSim sim = TestWorld.NewSim();
        Still(sim);
        CampaignState state = sim.State;
        BaseDefinition nakhodka = state.Definition.Base("nakhodka");
        string sam = SupplyClasses.KeyFor(sim.Catalog, "sam");
        int Types(Func<TaskForce, bool> which) => state.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null).Where(which).SelectMany(t => t.Ships).Select(s => s.UnitIni).Distinct().Count();
        bool Near(TaskForce t) => t.Ships.Any(s => s.HomeId != null && GeoPoint.DistanceNm(state.Position(state.Base(s.HomeId)), state.Position(nakhodka)) <= Logistics.AlliedPortNm);
        int own = Types(t => t.Nation == "Soviet");
        Assert.True(state.Definition.forces.Any(f => f.side == "red" && state.Base(f.@base).nation == "China" && GeoPoint.DistanceNm(state.Position(state.Base(f.@base)), state.Position(nakhodka)) <= Logistics.AlliedPortNm),
            "(Chinese groups based within reach)");
        int target = state.TargetOf("nakhodka").AmmoOf(sam);
        int types = state.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null && (t.Nation == "Soviet" || Near(t))).SelectMany(t => t.Ships).Select(s => s.UnitIni).Distinct().Count();
        Assert.True(types > own && target == (int)(40 * types * Logistics.StockShare), $"its allies' types too ({target} SAMs: {own} Soviet types, {types} with its allies' near it)");
        // A Soviet group in Fuzhou, a Chinese port, rearms there.
        TaskForce visitor = AtSea(sim, "red", "Soviet Visitor", state.Position(state.Definition.Base("fuzhou")), "wp_skr_krivak1");
        visitor.PortId = "fuzhou";
        visitor.InPortSince = state.Now.AddHours(-Logistics.BerthHours);
        visitor.Ships[0].Ammo["ssm"] = 0;
        sim.Advance(state.Now.AddHours(3));
        Assert.True(Logistics.Aboard(visitor.Ships[0], "ssm") == 8, "a Soviet ship rearms in a Chinese port");
        // An older save: its ports gain their allies' types once.
        state.AlliedPortStores = false;
        state.Targets["nakhodka"] = new BaseStock { BaseId = "nakhodka" };
        new CampaignSim(state, TestWorld.Nav, sim.Catalog);
        int once = state.TargetOf("nakhodka").AmmoOf(sam);
        new CampaignSim(state, TestWorld.Nav, sim.Catalog);
        Assert.True(state.AlliedPortStores && once > 0 && state.TargetOf("nakhodka").AmmoOf(sam) == once, $"an older save's port: once ({once})");
    }

    // --- 5. The Soviet small combatants on coastal patrol -------------------------------------------------------------------------

    // The fixed catalogue with the missile and torpedo boats small, as the game's (patrol craft for the AI's doctrine).
    private sealed class SmallCraft : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _fixed.Ship(unitIni);
            if (unitIni.Contains("_ptg_") || unitIni.Contains("_pt_"))
                spec.DisplacementT = 250;
            return spec;
        }
        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _fixed.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    private static CampaignSim SmallCraftWorld()
    {
        var catalog = new SmallCraft();
        // (Its own copy of the campaign: a test may change it.)
        return new CampaignSim(StateFactory.Create(CampaignDefinition.Load(TestPaths.Fixture), catalog), TestWorld.Nav, catalog);
    }

    // Spread out on coastal patrol, freeing other red ships for other tasks:
    // Fuzhou's missile boats, a patrol group, patrol off their port and keep within CoastalNm of it for days, never far from home
    // and never with a landing or a convoy; they don't count among the warships its floor and wishes go by.
    public static void PatrolCraftPatrolTheirCoastAndKeepNearHome()
    {
        CampaignSim sim = SmallCraftWorld();
        TaskForce boats = sim.State.TaskForces.Single(t => t.Name == "Fujian Missile Boat Squadron");
        Assert.True(sim.AI.Commander.KindOf(boats) == Commander.GroupKind.Patrol, "(a patrol group)");
        GeoPoint fuzhou = sim.State.Position(sim.State.Definition.Base("fuzhou"));
        double farthest = 0;
        bool patrolled = false, elsewhere = false;
        for (int step = 0; step < 4 * 24 * 6; step++)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (!sim.State.TaskForces.Contains(boats))
                break;
            AiTask task = sim.AI.Memory("red").TaskOf(boats.Id);
            patrolled |= task is LaneTask { Kind: LaneTask.Coastal };
            elsewhere |= task is EscortTask or InvasionTask || boats.Ships.Any(s => sim.Invasions.LiftOf(s) > 0);
            if (boats.AtSea)
                farthest = Math.Max(farthest, GeoPoint.DistanceNm(boats.Position, fuzhou));
        }
        Assert.True(patrolled, "on coastal patrol off its port");
        Assert.True(farthest <= Commander.CoastalNm + Commander.CoastalBarrierNm, $"never far from home ({farthest:0} nm)");
        Assert.True(!elsewhere, "never with a landing or a convoy");
        int all = sim.State.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null).Sum(t => t.Ships.Count(s => !s.UnitIni.Contains("_ssbn") && sim.Invasions.LiftOf(s) == 0));
        int small = sim.State.TaskForces.Where(t => t.SideId == "red").Sum(t => t.Ships.Count(s => AiFronts.PatrolCraft(sim.State, sim.Catalog, s.UnitIni)));
        // (0.24.1) Surface warships only: no patrol craft, nor submarines, landing ships or auxiliaries. ((Rework P2) The floor that counted
        // them went with the AI's orders: the roles alone are checked.)
        int surface = sim.State.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null).Sum(t => t.Ships.Count(s => Commander.RoleOf(sim.State, sim.Catalog, s.UnitIni) is Commander.ShipRole.Capital or Commander.ShipRole.Escort));
        Assert.True(small > 0 && surface <= all - small, $"no patrol craft among the warships ({surface} of {all})");
    }

    // A patrol group and a surface action group in a port where a landing waits: the landing takes its escort from the surface
    // action group, never from the patrol craft.
    public static void PatrolCraftAreNoLandingsEscort()
    {
        CampaignSim sim = SmallCraftWorld();
        sim.State.Definition.ground.lift["wp_bdk_ropucha"] = 2;
        // ((Rework P6, A2) The commander's own landings run only for a side the game master doesn't run for.)
        sim.State.Definition.ai.gameMaster = false;
        Still(sim);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "shanghai");
        TaskForce Docked(string name, params string[] units)
        {
            TaskForce t = AtSea(sim, "red", name, sim.State.Position(sim.State.Definition.Base("shanghai")), units);
            t.PortId = "shanghai";
            t.Nation = "China";
            foreach (Hull ship in t.Ships)
                ship.HomeId = "shanghai";
            return t;
        }
        TaskForce landing = Docked("Landing", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        TaskForce boats = Docked("Boats", "plan_ptg_type_024", "plan_ptg_type_024", "plan_ptg_type_024");
        TaskForce sag = Docked("SAG", "plan_dd_luda1", "plan_ff_jianghu1", "plan_ff_jianghu2", "plan_ff_jianghu1", "plan_dd_luda1");
        SideAiState ai = sim.AI.Memory("red");
        ai.InvadeNow = true;
        ai.NextPlan = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == landing.Id), "(the landing sails)");
        Assert.True(landing.Ships.Any(s => s.UnitIni == "plan_dd_luda1") && !landing.Ships.Any(s => s.UnitIni == "plan_ptg_type_024")
                    && sim.State.TaskForces.Contains(boats) && boats.Ships.Count == 3, $"escorted by the destroyers, not the boats ({string.Join(", ", landing.Ships.Select(s => s.UnitIni))})");
    }

    // The real campaign's: about 25 Soviet small combatants of 1985, in patrol groups of 3-4 in port, about half on the Chinese
    // coast and half in the south, Soviet-flagged.
    public static void TheSovietSmallCombatantsAreSpreadOut()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var types = new[] { "wp_ptg_tarantul_re", "wp_ptg_osa1", "wp_pt_turya", "wp_pt_stenka", "wp_pt_shershen", "wp_skr_petya2" };
        List<ForceDefinition> groups = real.forces.Where(f => f.side == "red" && f.type == ForceType.Surface && f.units.All(u => types.Contains(ForceDefinition.ParseUnit(u).Unit))).ToList();
        int Ships(ForceDefinition f) => f.units.Sum(u => ForceDefinition.ParseUnit(u).Count);
        Assert.True(groups.Sum(Ships) == 25 && groups.All(f => Ships(f) >= 3 && Ships(f) <= 4 && f.at == null), $"25 in groups of 3-4, in port ({groups.Sum(Ships)})");
        int china = groups.Where(f => real.Base(f.@base).nation == "China" && real.Base(f.@base).lat >= 20).Sum(Ships);
        Assert.True(china >= 12 && china <= 13, $"about half on the Chinese coast ({china})");
        foreach (string type in types)
            Assert.True(File.Exists(Path.Combine(TestPaths.Units, "vessels", type + ".ini")), $"{type}: the game's");
    }

    // --- 6. Spy ships -------------------------------------------------------------------------------------------------------------

    // Soviet "spy" ships have a set chance to spawn at the start of a battle based on the shipping lanes: a
    // quarter on a lane, falling evenly to none 60 nm off one; seeded by the contact, one in a battle on a lane about a quarter of
    // the time, none off the lanes; 10-25 nm off the battle, red's, tagged apart, no campaign unit.
    public static void ASpyShipMayShadowABattleOnAShippingLane()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.spyShips = new SpyShipsDefinition { units = { "wp_agi_okean" }, side = "red", nation = "Soviet", chance = 0.25, laneNm = 60 });
        SpyShipsDefinition spies = sim.State.Definition.spyShips;
        Assert.True(Math.Abs(SpyShips.ChanceAt(spies, 0) - 0.25) < 1e-9 && Math.Abs(SpyShips.ChanceAt(spies, 30) - 0.125) < 1e-9 && SpyShips.ChanceAt(spies, 60) == 0,
            "a quarter on a lane, half that 30 nm off, none 60 nm out");
        var traffic = new SeaTraffic(sim.State.Definition, sim.Nav);
        GeoPoint onLane = sim.State.Definition.traffic.lanes.Select(l => new GeoPoint(l.points[0][0], l.points[0][1])).First(p => sim.Nav.IsNavigable(p) && traffic.LaneDistanceNm(p) < 1);
        GeoPoint offLane = Enumerable.Range(0, 400).Select(i => new GeoPoint(10 + i % 20 * 2.5, 150 + i / 20 * 0.9)).First(p => sim.Nav.IsNavigable(p) && traffic.LaneDistanceNm(p) > 80);
        int On(GeoPoint at, out List<NeutralUnit> found)
        {
            found = new List<NeutralUnit>();
            for (int id = 1; id <= 200; id++)
            {
                var engagement = new Engagement { Id = 9000 + id, Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
                if (SpyShips.Spawn(sim.State, traffic, sim.Nav, engagement, new List<GeoPoint> { at }, new Random(id)) is NeutralUnit spy)
                    found.Add(spy);
            }
            return found.Count;
        }
        int onCount = On(onLane, out List<NeutralUnit> spiesOn);
        Assert.True(onCount >= 30 && onCount <= 70, $"on a lane about a quarter of the time ({onCount} of 200)");
        Assert.True(On(offLane, out _) == 0, "none off the lanes");
        Assert.True(spiesOn.All(s => s.Kind == NeutralKind.Spy && s.SideId == "red" && s.Nation == "Soviet" && s.Tag.EndsWith("-spy")
                                     && GeoPoint.DistanceNm(s.Position, onLane) >= 10 - 0.1 && GeoPoint.DistanceNm(s.Position, onLane) <= 25 + 0.1 && sim.Nav.IsNavigable(s.Position)),
            "red's, Soviet, tagged apart, 10-25 nm off, at sea");
        var blueSpies = new Engagement { Id = 9001, Point = onLane, At = sim.State.Now, PlayerSideId = "red", EnemySideId = "blue" };
        Assert.True(Enumerable.Range(1, 50).All(i => SpyShips.Spawn(sim.State, traffic, sim.Nav, blueSpies, new List<GeoPoint>(), new Random(i)) == null),
            "only when its side is the AI's, against the player");
    }

    // In the battle: in red's taskforce, its radars on, slow, wandering, tagged; not one of the plan's units, so neither "no enemy
    // left" nor leaving the battle counts it, nor the estimate; sunk, a merchant's worth to us (renown and points), told.
    public static void ASpyShipIsNoCampaignUnitButEarnsWhenSunk()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.spyShips = new SpyShipsDefinition { units = { "wp_agi_okean" }, side = "red", nation = "Soviet", chance = 1, laneNm = 100000 });
        Still(sim);
        var (engagement, deployment, ours) = ContactAt(sim, new GeoPoint(34.2, 137.0));
        TaskForce enemy = AtSea(sim, "red", "Krivak Group", GeoPoint.Offset(engagement.Point, 200, 40), "wp_skr_krivak1", "wp_skr_krivak2");
        engagement.Contacts.Add(enemy);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        NeutralUnit spy = plan.Neutrals.SingleOrDefault(n => n.Kind == NeutralKind.Spy);
        Assert.True(spy != null && plan.Units.All(u => u.Tag != spy.Tag), "a spy ship, not a campaign unit");
        // (The enemy's ships sunk, the spy ship near ours: no enemy left, nothing at us.)
        var sunk = new HashSet<string>(plan.Units.Where(u => u.SideId == "red").Select(u => u.Tag));
        Assert.True(sunk.Count > 0, "(the enemy's ships in it)");
        var alive = plan.Units.Where(u => u.SideId == "blue").ToDictionary(u => u.Tag, u => u.Position);
        alive[spy.Tag] = GeoPoint.Offset(ours.Position, 0, 5);
        Assert.True(BattleExit.EnemyGone(plan, alive, sunk) && BattleExit.Closest(plan, alive) == null, "no enemy left: the spy ship isn't one");
        AutoResolve.Estimate estimate = AutoResolve.EstimateOf(plan, sim.Catalog, 1);
        Assert.True(!estimate.Sides["red"].OrderOfBattle.Any(l => l.Contains("wp_agi_okean")), "not in the estimate");
        // Written: in red's taskforce, as the game reads it.
        int redShips = plan.Units.Count(u => u.SideId == "red" && u.Kind == BattleUnitKind.Ship);
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "battles-spy");
        string path = MissionWriter.Write(plan, "Spy", folder);
        try
        {
            List<string> lines = File.ReadAllLines(path).ToList();
            int at = lines.FindIndex(l => l == "Type=wp_agi_okean");
            string section = lines[at - 1];
            List<string> keys = lines.Skip(at).TakeWhile(l => l.Length > 0).ToList();
            Assert.True(section.StartsWith("[Taskforce2Vessel") && lines.Contains($"NumberOfTaskforce2Vessels={redShips + 1}") && keys.Contains($"CampaignTag={spy.Tag}")
                        && keys.Contains("RadarsActive=True") && keys.Contains($"Telegraph={SpyShips.Telegraph}")
                        && spy.Way.Count == SpyShips.Turns && keys.Count(k => k.StartsWith("Waypoints=") && k.Split('|').Length == SpyShips.Turns) == 1,
                $"in red's taskforce, tagged, radars on, wandering: {section} {string.Join(" ", keys)}");
            Assert.True(!lines.Where((l, i) => l.StartsWith("[NeutralVessel") && i + 1 < lines.Count && lines[i + 1] == "Type=wp_agi_okean").Any(), "not a neutral vessel");
            // (0.23) Its legs and the neutrals' ours, each on deep water: none of the game's random turns, which look at nothing under the keel.
            Assert.True(!lines.Any(l => l.Contains("RandomTurns")), "no random turns");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        sim.Battles.Apply(plan, new HashSet<string>(), 1);
        int points = sim.State.PointsOf("blue"), renown = sim.State.RenownOf("blue"), red = sim.State.PointsOf("red");
        sim.Battles.SpiesSunk(plan, new[] { spy.Tag });
        Assert.True(sim.State.PointsOf("blue") == points + SpyShips.PointsFor(true) && sim.State.RenownOf("blue") == renown + SpyShips.Renown && sim.State.PointsOf("red") == red
                    && SpyShips.PointsFor(true) == (int)Math.Round(Scoring.PointShare * Scoring.PlayerBattleShare * Scoring.MerchantValue * Scoring.MerchantShare) && SpyShips.PointsFor(true) > 0, "a merchant's worth to us; red pays nothing");
        Assert.True(sim.State.Reports.Last().Airliners.Any(l => l.Contains("spy ship") && l.Contains("sunk")) && sim.State.Messages.Any(m => m.Text.Contains("spy ship") && m.Text.Contains("was sunk")),
            "on the report, told");
    }

    // --- 7. Blue's replenishment ships --------------------------------------------------------------------------------------------

    // A few supply ships for the blue side, 2 in Darwin and one in Pearl: the real campaign's, in port, loaded at the
    // start ("cargo": "full"): their fuel and a weapon mix for blue's ships; "cargo" only "full", and only for replenishment ships.
    public static void BluesReplenishmentShipsStartLoaded()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignState state = StateFactory.Create(real, new FixedCatalog());
        TaskForce darwin = state.TaskForces.Single(t => t.Name == "Darwin Replenishment Group"), pearl = state.TaskForces.Single(t => t.Name == "Pearl Harbor Replenishment Group");
        Assert.True(darwin.PortId == "darwin" && darwin.Ships.Select(s => s.UnitIni).OrderBy(u => u).SequenceEqual(new[] { "usn_ae_kilauea", "usn_ao_t2" })
                    && pearl.PortId == "pearl_harbor" && pearl.Ships.Single().UnitIni == "usn_aoe_sacramento", "two at Darwin, one at Pearl Harbor, in port");
        foreach (Hull ship in darwin.Ships.Concat(pearl.Ships))
        {
            ReplenishmentDefinition full = Replenishment.Capacity(real, ship.UnitIni);
            double tonnes = Replenishment.AmmoTonnes(ship.Cargo);
            Assert.True(ship.Cargo != null && Math.Abs(ship.Cargo.ShipFuelT - full.fuelT) < 1e-6 && tonnes <= full.ammoT + 1e-6 && (full.ammoT == 0 || tonnes >= 0.9 * full.ammoT),
                $"{ship.Name} loaded: {Replenishment.Describe(ship.Cargo, full)}");
        }
        Assert.True(darwin.Ships.Single(s => s.UnitIni == "usn_ae_kilauea").Cargo.Ammo.Count(e => e.Value > 0) >= 3, "a mix of weapons");
        string json = TestPaths.CampaignForACopy("east_asia_1985").Replace("\"name\": \"Pearl Harbor Replenishment Group\", \"side\": \"blue\", \"base\": \"pearl_harbor\", \"type\": \"Surface\", \"cargo\": \"full\"",
                                                                                     "\"name\": \"Pearl Harbor Replenishment Group\", \"side\": \"blue\", \"base\": \"pearl_harbor\", \"type\": \"Surface\", \"cargo\": \"half\"");
        string bad = Path.Combine(Path.GetTempPath(), "dcm-tests", "cargo", "campaign.json");
        Directory.CreateDirectory(Path.GetDirectoryName(bad));
        File.WriteAllText(bad, json);
        try
        {
            CampaignDefinition.Load(bad);
            Assert.True(false, "\"cargo\": \"half\" refused");
        }
        catch (InvalidDataException e)
        {
            Assert.True(e.Message.Contains("\"cargo\""), e.Message);
        }
    }

    // A warning when the supply ships won't take from the port: in a port at its reserve (half of what it should hold) a
    // replenishment ship that isn't full loads nothing, and its player is told once that visit, why (the port's share), and the
    // task force panel's cargo line says it; above half again, it loads (never taking the port below half); told again only when
    // why changes, or at its next visit.
    public static void AReplenishmentShipThatCantLoadIsTold()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.replenishment["usn_aoe_sacramento"] = new ReplenishmentDefinition { fuelT = 3000, ammoT = 60 });
        sim.State.AiSides.Clear();
        TaskForce oiler = AtSea(sim, "blue", "TG Sacramento", sim.State.Position(sim.State.Definition.Base("yokosuka")), "usn_aoe_sacramento");
        oiler.PortId = "yokosuka";
        oiler.InPortSince = sim.State.Now.AddHours(-6);
        BaseStock stock = sim.State.StockOf("yokosuka"), target = sim.State.TargetOf("yokosuka");
        stock.Clear();
        stock.Add(target, Replenishment.ReserveShare);
        string why = Replenishment.Waiting(sim.State, oiler, oiler.Ships[0]);
        Assert.True(why != null && why.Contains("the port keeps half its stock in reserve") && why.Contains("fuel 50 % of target"), why ?? "(not waiting)");
        sim.Advance(sim.State.Now.AddHours(3));
        List<SideMessage> told = sim.State.Feed.Where(m => m.Text.Contains("TG Sacramento 1 can't load at Yokosuka")).ToList();
        Assert.True(told.Count == 1 && told[0].Level == MessageLevel.Notice && told[0].Text.Contains("It loads once"), $"told once ({told.Count}): {told.FirstOrDefault()?.Text}");
        Assert.True(oiler.Ships[0].Cargo == null || oiler.Ships[0].Cargo.IsEmpty, "nothing loaded");
        stock.ShipFuelT += 500;
        sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(Math.Abs(oiler.Ships[0].Cargo.ShipFuelT - 500) < 1e-6 && stock.ShipFuelT >= Replenishment.ReserveShare * target.ShipFuelT - 1e-6, "above half: loads, the port keeps its half");
        sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(sim.State.Feed.Count(m => m.Text.Contains("can't load at Yokosuka")) == 1, "held again for the same reasons: not told again");
        // Why it waits changes (its fuel full, the weapons still held): told again, why.
        oiler.Ships[0].Cargo.ShipFuelT = 3000;
        sim.Advance(sim.State.Now.AddHours(1));
        told = sim.State.Feed.Where(m => m.Text.Contains("can't load at Yokosuka")).ToList();
        Assert.True(told.Count == 2 && told[1].Text.Contains("weapons") && !told[1].Text.Contains("fuel"), $"why changed: told again ({told.Count}): {told.LastOrDefault()?.Text}");
        // Sailed and back: told again at the next visit.
        sim.Orders.Sortie(oiler);
        Assert.True(oiler.Ships[0].CargoWaitTold == null, "(sailed: told again next time)");
    }

    // --- 8. An AI landing that gives its beach up regroups on its front ----------------------------------------------------------

    // Instead of turning home, the landing regroups at the nearest friendly port on its front (rearm,
    // refuel), then may try again: the beach it gave up last, for a while.
    public static void AnAiLandingThatGivesUpRegroupsOnItsFront()
    {
        CampaignSim sim = BaseDefenceTests.World();
        Still(sim);
        TaskForce landing = AtSea(sim, "red", "Landing", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        foreach (Hull ship in landing.Ships)
            ship.HomeId = "shanghai";
        BaseDefenceTests.Out(sim, landing, "sasebo", 10);
        var task = new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "sasebo", FruitlessBeaches = Invasions.FruitlessBeachesMost };
        BaseDefenceTests.Red(sim).Tasks.Add(task);
        sim.State.AssaultsMet.Add($"{landing.Id}>sasebo");
        TestWorld.Pass(sim);
        sim.Advance(sim.State.Now.AddMinutes(1));
        BaseDefinition port = landing.DestinationPortId != null ? sim.State.Base(landing.DestinationPortId) : null;
        Assert.True(task.Homeward && port != null && sim.State.OwnerOf(port.id) == "red" && AiFronts.North(port) && port.kind != BaseKind.AirBase,
            $"regroups at a port of its front ({port?.name})");
        GeoPoint at = sim.State.Position(sim.State.Definition.Base("sasebo"));
        BaseDefinition nearest = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "red" && AiFronts.North(b))
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), at)).First();
        Assert.True(GeoPoint.DistanceNm(sim.State.Position(port), at) <= GeoPoint.DistanceNm(sim.State.Position(nearest), at) + 400, $"near ({port.name}; the nearest {nearest.name})");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.Contains("it regroups at")) && BaseDefenceTests.Red(sim).GaveUpBeach.ContainsKey("sasebo"),
            "told; the beach remembered");
    }

    // --- 9. The R3 nits ---------------------------------------------------------------------------------------------------------

    // A group held at its egress as it sails out of port: "Leaving port, under way at 13:05Z" (the task force panel and the
    // Fleet panel); none once under way, nor in port.
    public static void LeavingPortSaysWhenItIsUnderWay()
    {
        CampaignSim sim = TestWorld.NewSim();
        Still(sim);
        TaskForce group = sim.State.TaskForces.First(t => t.PortId == "shanghai");
        Assert.True(Movement.LeavingText(group, sim.State.Now) == null, "in port: none");
        sim.Orders.Sortie(group);
        string text = Movement.LeavingText(group, sim.State.Now);
        Assert.True(text == $"Leaving port, under way at {TimeText.At(group.LeavingPortUntil, sim.State.Now)}" && text.EndsWith("Z"), text);
        sim.Orders.SetCourse(group, GeoPoint.Offset(group.Position, 90, 100), append: false);
        double[] hours = Movement.HoursToRoutePoints(group, sim.State.Now);
        Assert.True(hours[hours.Length - 1] >= (group.LeavingPortUntil - sim.State.Now).TotalHours + Movement.HoursToRoutePoints(group)[hours.Length - 1] - 1e-6,
            "its arrival counted from when it is under way");
        sim.Advance(group.LeavingPortUntil.AddMinutes(10));
        Assert.True(Movement.LeavingText(group, sim.State.Now) == null, "under way: none");
    }

    // (0.22 R4b, an R4 leftover) A carrier on its way to Vladivostok past the gauntlet (a group of blue's across it) turns for
    // Shanghai, whose way is below the gauntlet though it costs more than four fifths of the way it is on (before, it sailed on): any
    // way below the gauntlet beats one past it, whatever it costs.
    public static void PastTheGauntletAnyWayBelowItIsBetter()
    {
        var (sim, carrier) = Hollow(danger: false);
        AtSea(sim, "blue", "TG 41", new GeoPoint(41.0, 131.5), Enumerable.Repeat("usn_dd_spruance", 8).ToArray());
        RouteDanger.Way Way(string port) => AiTask.DepotWays(Context(sim), carrier).Single(w => w.Port.id == port);
        RouteDanger.Way vladivostok = Way("vladivostok"), shanghai = Way("shanghai");
        Assert.True(vladivostok.Threat >= RouteDanger.Gauntlet && shanghai.Threat < RouteDanger.Gauntlet && shanghai.Cost > RouteDanger.RerouteShare * vladivostok.Cost,
            $"(Vladivostok's way past the gauntlet, Shanghai's below it but dearer than four fifths: {Ways(sim, carrier)})");
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = carrier.Id, PortId = "vladivostok", Ordered = true, Since = sim.State.Now });
        sim.Orders.SetCourse(carrier, sim.State.Position(sim.State.Definition.Base("vladivostok")), append: false);
        sim.AI.Commander.Reroute(sim.AI.View("red"), ai, Context(sim));
        Assert.True(carrier.DestinationPortId == "shanghai" && ai.Tasks.OfType<ReturnTask>().Single(t => t.MoverId == carrier.Id).PortId == "shanghai",
            $"turned for Shanghai ({carrier.DestinationPortId})");
    }
}
