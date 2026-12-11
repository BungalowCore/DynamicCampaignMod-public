using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G7) The land strike order, on real strikes through BaseStrikes: finished by a visible effect the
// moment a strike made after the order began causes it; who counts; the place; the deadline and a salvo in the air; offers tied to something and
// deliverable; the optional first phase of a landing; a planned strike; no contact with ships on the way.
internal static class LandStrikeOrderTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The B-52s' and Tu-16s' strike loads: StrikeHeavy (12 bombs of Power 28), LandAttack (12 Tomahawks, Power 64).
    private static LoadoutSpec[] Loads(string unitIni) => unitIni.Contains("b-52") || unitIni.Contains("tu-16")
        ? new[]
        {
            new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 },
            new LoadoutSpec { Name = "LandAttack", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["tlam"] = 12 }, FuelKg = 20000 },
        }
        : new LoadoutSpec[0];

    // The test world: no SAM site anywhere, so what is let go lands; nothing at sea; Shanghai a depot with Dachang beside it (one place), the land
    // war out of the way, Kadena's stocks full of what the strike loads need.
    private static void InWorld(Action<CampaignSim> test, Action<CampaignDefinition> edit = null, bool loads = true)
    {
        FixedCatalog.ExtraLoadouts = loads ? Loads : (Func<string, LoadoutSpec[]>)null;
        try
        {
            CampaignSim sim = TestWorld.NewSim(campaign =>
            {
                campaign.ground.airDefence.Clear();
                campaign.Base("shanghai").depot = true;
                campaign.Base("dachang").port = "shanghai";
                edit?.Invoke(campaign);
            });
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            Arm(sim, "kadena");
            sim.Lanes.Update();
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // A field's stocks up for the strike loads.
    private static void Arm(CampaignSim sim, string baseId)
    {
        BaseStock stock = sim.State.StockOf(baseId);
        foreach (string weapon in new[] { "bomb", "tlam" })
            foreach (var supply in SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { [weapon] = 1 }))
                stock.Add(supply.Key, 500);
        stock.JetFuelT += 5000;
    }

    // Blue's B-52s based at Kadena; the wing.
    private static Squadron Wing(CampaignSim sim)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        wing.BaseId = "kadena";
        return wing;
    }

    // A B-52 of `squadron` over `baseId` with `bombs` bombs aboard, flown through the Strike base mission.
    private static Flight Over(CampaignSim sim, string baseId, int bombs, Squadron squadron = null, string weapon = "bomb", string loadout = "StrikeHeavy", double nm = 3)
    {
        squadron ??= Wing(sim);
        GeoPoint at = sim.State.Position(sim.State.Definition.Base(baseId));
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Buff {sim.State.Flights.Count + 1}", SideId = squadron.SideId, Nation = "US", SquadronId = squadron.Id, UnitIni = "usaf_b-52g",
            LoadoutName = loadout, Position = GeoPoint.Offset(at, 90, nm), SpeedKnots = 450, FuelNm = 6000, MaxFuelNm = 6000,
        };
        Airframe airframe = squadron.Airframes.FirstOrDefault(a => a.Status == AirframeStatus.Ready) ?? new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_b-52g", Status = AirframeStatus.Ready };
        if (!squadron.Airframes.Contains(airframe))
            squadron.Airframes.Add(airframe);
        airframe.Status = AirframeStatus.Airborne;
        flight.Airframes.Add(airframe);
        flight.Weapons[weapon] = bombs;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Strike(CampaignSim sim, string baseId, int bombs, Squadron squadron = null)
    {
        Flight flight = Over(sim, baseId, bombs, squadron);
        string refused = sim.Missions.StrikeBase(flight, sim.State.Definition.Base(baseId));
        Assert.True(refused == null, refused);
    }

    // A group at sea with `each` Tomahawks a ship, `nm` due south of `baseId`.
    private static TaskForce Shooter(CampaignSim sim, string name, string baseId, int each, double nm = 300)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        group.PortId = null;
        group.DestinationPortId = null;
        group.Position = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base(baseId)), 180, nm);
        group.Route.Clear();
        foreach (Hull ship in group.Ships)
            ship.Ammo["tlam"] = each;
        return group;
    }

    private static void Fire(CampaignSim sim, TaskForce group, string baseId, int count)
    {
        string refused = sim.Strikes.Fire(group, sim.State.Definition.Base(baseId), count, out _);
        Assert.True(refused == null, refused);
    }

    // Everything in the air over its base.
    private static void Land(CampaignSim sim)
    {
        foreach (Salvo salvo in sim.State.Salvos.ToList())
            sim.Strikes.Arrive(salvo);
    }

    private static AdmiraltyOrder Underway(CampaignSim sim, string baseId)
    {
        AdmiraltyOrder order = sim.Admiralty.OfferStrike("blue", sim.State.Definition.Base(baseId), "chip", "why");
        if (order.Status == OrderStatus.Offered)
            Assert.True(sim.Admiralty.Accept(order) == null, "accepted");
        Assert.True(order.Status == OrderStatus.Active, "under way");
        return order;
    }

    // A Career game at the post `post` picks, in the world of InWorld with the campaign's fleets, sectors and ranks.
    private static void InCareer(Action<CampaignSim, CommandTree> test, Func<CampaignSim, CommandTree, CommandNode> post, Action<CampaignDefinition> edit = null)
    {
        InWorld(sim =>
        {
            Wing(sim);
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            sim.Orders.Sortie(desron);
            desron.Route.Clear();
            sim.State.Sectors = SectorMap.For(Pacific);
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            CommandTree tree = sim.State.Command;
            string refused = Career.SetPlayerNode(sim.State, post(sim, tree), tell: false);
            Assert.True(refused == null, refused);
            Promotions.Tick(sim.State, sim.Catalog);
            test(sim, tree);
        }, campaign =>
        {
            campaign.fleets = Pacific.fleets;
            campaign.sectors = Pacific.sectors;
            campaign.ranks = Pacific.ranks;
            edit?.Invoke(campaign);
        });
    }

    // --- What finishes it ---------------------------------------------------------------------------------------------------

    // An airfield: a strike of 504 (18 bombs; AIR-1, hours from 0 by weight) puts its runway out 24 h or more, and the order is done at once, in the strike
    // report's own sentence; pay as a lane raid; no war will.
    public static void AnAirfieldIsFinishedByItsRunwayOut()
    {
        InWorld(sim =>
        {
            AdmiraltyOrder order = Underway(sim, "longtian");
            Assert.True(order.Kind == OrderKind.LandStrike && order.StrikeTarget == LandTargetKind.Airfield && order.Title == "Strike Longtian AB" && Admiralty.CategoryOf(order.Kind) == OrderCategory.Offensive
                        && AdmiraltyList.KindTag(order.Kind) == "STRIKE" && order.RewardPoints == 100 && order.RewardRenown == 80 && order.PenaltyRenown == 15 && order.DurationHours == 120 && order.AreaNm > 0,
                        $"the order: {order.Title}, {order.RewardPoints}/{order.RewardRenown}/{order.PenaltyRenown}, {order.DurationHours} h");
            Assert.True(order.Briefing.Contains("runway at Longtian AB out for 24 hours or more within 5 days") && order.Briefing.Contains("about 500 warhead weight"), order.Briefing);
            int points = sim.State.PointsOf("blue"), renown = sim.State.RenownOf("blue");
            double will = WarWill.Of(sim.State, "blue");
            Strike(sim, "longtian", 18);
            Assert.True(order.Status == OrderStatus.Completed, $"done at once ({order.Status})");
            OrderOutcome paper = sim.State.Outcomes.Last();
            Assert.True(paper.OrderId == order.Id && paper.Why.StartsWith("Longtian AB's runway out for 24 h"), paper.Why);
            Assert.True(sim.State.RenownOf("blue") >= renown + 80 && sim.State.PointsOf("blue") >= points + 100, "the raid's pay");
            Assert.True(Math.Abs(WarWill.Of(sim.State, "blue") - will) < 1e-6, "no war will");
        });
    }

    // A depot, by a salvo of four Tomahawks (256): its output cut. A port, by an aircraft's 8 bombs (224): its stocks destroyed.
    public static void ADepotAndAPortAreFinishedByOneStrikeOf200()
    {
        InWorld(sim =>
        {
            AdmiraltyOrder depot = Underway(sim, "shanghai");
            Assert.True(depot.StrikeTarget == LandTargetKind.Depot && depot.Title == "Strike the depot at Shanghai" && depot.Required == 200 && AdmiraltyList.Fraction(depot) == -1, depot.Title);
            TaskForce group = Shooter(sim, "DESRON 15", "shanghai", 4);
            Fire(sim, group, "shanghai", 4);
            Assert.True(depot.Status == OrderStatus.Active, "not until it lands");
            Land(sim);
            Assert.True(depot.Status == OrderStatus.Completed && sim.State.Outcomes.Last().Why.Contains("output"), $"{depot.Status}: {sim.State.Outcomes.LastOrDefault()?.Why}");

            AdmiraltyOrder port = Underway(sim, "fuzhou");
            Assert.True(port.StrikeTarget == LandTargetKind.Port && port.Title == "Strike the port of Fuzhou", port.Title);
            sim.State.StockOf("fuzhou").Add(sim.State.TargetOf("fuzhou"));
            Strike(sim, "fuzhou", 8);
            Assert.True(port.Status == OrderStatus.Completed && sim.State.Outcomes.Last().Why.Contains("stock destroyed"), $"{port.Status}: {sim.State.Outcomes.LastOrDefault()?.Why}");
        });
    }

    // A light strike doesn't finish it, and the line says where it stands: the airfield's in the runway's hours, read from the state (its bar with
    // it), a second strike within the day adding up; a depot's in the last weight landed, no bar.
    public static void ALightStrikeDoesNotFinishIt()
    {
        InWorld(sim =>
        {
            AdmiraltyOrder field = Underway(sim, "longtian");
            Assert.True(sim.Admiralty.ProgressOf(field) == "No strike yet" && AdmiraltyList.Fraction(field) == 0, sim.Admiralty.ProgressOf(field));
            Strike(sim, "longtian", 9);
            Assert.True(field.Status == OrderStatus.Active && field.StrikeLanded && field.StrikeWeight == 252, $"9 bombs, 252: {field.Status}");
            sim.Admiralty.Update(0);
            Assert.True(sim.Admiralty.ProgressOf(field) == "Runway out 12 of 24 hours" && Math.Abs(AdmiraltyList.Fraction(field) - 12.096 / 24) < 0.01, sim.Admiralty.ProgressOf(field));
            sim.State.Now = sim.State.Now.AddHours(2);
            Strike(sim, "longtian", 9);
            Assert.True(field.Status == OrderStatus.Completed, $"a second within the day adds up: {field.Status}");

            AdmiraltyOrder depot = Underway(sim, "shanghai");
            Assert.True(sim.Admiralty.ProgressOf(depot) == "No strike of 200 yet", sim.Admiralty.ProgressOf(depot));
            Fire(sim, Shooter(sim, "DESRON 15", "shanghai", 4), "shanghai", 2);
            Land(sim);
            Assert.True(depot.Status == OrderStatus.Active && sim.Admiralty.ProgressOf(depot) == "No strike of 200 yet; the last landed 128", sim.Admiralty.ProgressOf(depot));
        });
    }

    // What a strike before the order did doesn't count: the runway out 30 h when the order begins finishes nothing, nor does a token strike on top
    // of it, the bar short of full; the weight of the order's own strikes in the window does it. A light strike before and a light one after, enough
    // between them, leave it open until its own add up.
    public static void AStrikeBeforeTheOrderDoesNotCount()
    {
        InWorld(sim =>
        {
            Strike(sim, "longtian", 24);
            Assert.True(BaseStrikes.RunwayHoursLeft(sim.State, sim.State.Definition.Base("longtian")) >= 24, "(the runway out for over a day)");
            AdmiraltyOrder order = Underway(sim, "longtian");
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active && sim.Admiralty.ProgressOf(order) == "No strike yet" && AdmiraltyList.Fraction(order) == 0, sim.Admiralty.ProgressOf(order));
            Strike(sim, "longtian", 1);
            Assert.True(order.Status == OrderStatus.Active, "a token strike on a runway already out causes nothing");
            Assert.True(sim.Admiralty.ProgressOf(order) == "Runway out by other strikes; the last landed 28", sim.Admiralty.ProgressOf(order));
            sim.Admiralty.Update(0);
            Assert.True(AdmiraltyList.Fraction(order) < 1, $"the bar isn't full on a runway other strikes put out: {AdmiraltyList.Fraction(order)}");
            Strike(sim, "longtian", 18);
            Assert.True(order.Status == OrderStatus.Completed, "its own weight within the window");

            Strike(sim, "liuting", 9);
            AdmiraltyOrder second = Underway(sim, "liuting");
            Strike(sim, "liuting", 9);
            Assert.True(second.Status == OrderStatus.Active, "252 before it and 252 of its own: only its own count");
            Strike(sim, "liuting", 9);
            Assert.True(second.Status == OrderStatus.Completed, "504 of its own");
        });
    }

    // The window's weight from strikes that aren't the order's doesn't finish it: at the Kadena post, another base's 504 on Longtian, then one bomb of his
    // 4 h later (runway out 20 h before it, the window 532): open, no promotion points; in Theatre Commander 420 before the order, then one bomb.
    public static void OnlyTheWeightThatCountsFinishesARunway()
    {
        InCareer((sim, tree) =>
        {
            Squadron mine = Wing(sim), other = sim.State.Squadrons.First(s => s.Name == "2nd Air Wing");
            AdmiraltyOrder field = Underway(sim, "longtian");
            Strike(sim, "longtian", 18, other);
            sim.State.Now = sim.State.Now.AddHours(4);
            sim.Admiralty.Update(0);
            int points = Promotions.Points(sim.State);
            Strike(sim, "longtian", 1, mine);
            Assert.True(field.Status == OrderStatus.Active && Promotions.Points(sim.State) == points, $"one bomb of his: {field.Status}, +{Promotions.Points(sim.State) - points}");
            Assert.True(sim.Admiralty.ProgressOf(field) == "Runway out by other strikes; the last landed 28", sim.Admiralty.ProgressOf(field));
            Strike(sim, "longtian", 18, mine);
            Assert.True(field.Status == OrderStatus.Completed && Promotions.Points(sim.State) == points + Admiralty.OrderPoints, $"his own 532: {field.Status}");
        }, (sim, tree) => tree.NodeOfBase("kadena"));

        InWorld(sim =>
        {
            Strike(sim, "longtian", 15);
            AdmiraltyOrder field = Underway(sim, "longtian");
            int points = sim.State.PointsOf("blue");
            Strike(sim, "longtian", 1);
            Assert.True(field.Status == OrderStatus.Active && sim.State.PointsOf("blue") == points, $"one bomb after 420 before the order: {field.Status}");
        });
    }

    // SAM sites round a field enough to shoot down all that comes.
    private static void Walled(CampaignDefinition campaign)
    {
        campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
        campaign.ground.garrisonSize["AirBase"] = new GarrisonSize { airDefence = 400 };
    }

    // Nothing aboard, or shot down to the last with the runway out from before the order: nothing landed. The event's weight 0 leaves the order open
    // with its line "No strike yet", not switched on to the earlier effect, and at the deadline the paper says the same.
    public static void NothingThroughLeavesItOpen()
    {
        InWorld(sim =>
        {
            AdmiraltyOrder order = Underway(sim, "longtian");
            sim.Strikes.Landed += s => Assert.True(s.Base.id != "longtian" || s.Weight == 0, "(nothing got through)");
            Flight flight = Over(sim, "longtian", 0);
            sim.Strikes.Strike(flight, sim.State.Definition.Base("longtian"));
            Assert.True(order.Status == OrderStatus.Active && order.Progress == 0 && !order.StrikeLanded, $"{order.Status}, {order.Progress}");
        });
        InWorld(sim =>
        {
            sim.State.RunwayDamagedUntil["longtian"] = sim.State.Now.AddHours(30);
            AdmiraltyOrder order = Underway(sim, "longtian");
            double? landed = null;
            sim.Strikes.Landed += s => landed = s.Base.id == "longtian" ? s.Weight : landed;
            Strike(sim, "longtian", 12);
            Assert.True(landed == 0, $"(shot down to the last: {landed} landed)");
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active && !order.StrikeLanded && order.Progress == 0 && AdmiraltyList.Fraction(order) == 0
                        && sim.Admiralty.ProgressOf(order) == "No strike yet", $"{order.Status}, {order.Progress}: {sim.Admiralty.ProgressOf(order)}");
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            string why = sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why;
            Assert.True(order.Status == OrderStatus.Failed && why.EndsWith("with no strike yet."), why);
        }, Walled);
    }

    // A port's order done by a strike of 200 with no stock left to burn, the place empty or its window's 10 % reached, says so.
    public static void APortWithNothingToBurnSaysSo()
    {
        InWorld(sim =>
        {
            AdmiraltyOrder empty = Underway(sim, "fuzhou");
            sim.State.StockOf("fuzhou").Clear();
            Strike(sim, "fuzhou", 8);
            string why = sim.State.Outcomes.Last(o => o.OrderId == empty.Id).Why;
            Assert.True(empty.Status == OrderStatus.Completed && why == "A strike of 224 came down on Fuzhou, but little or no stock was left there to destroy.", why);

            sim.State.Now = sim.State.Now.AddHours(30);
            sim.State.StockOf("fuzhou").Add(sim.State.TargetOf("fuzhou"));
            Strike(sim, "fuzhou", 36);
            AdmiraltyOrder capped = Underway(sim, "fuzhou");
            Strike(sim, "fuzhou", 8);
            why = sim.State.Outcomes.Last(o => o.OrderId == capped.Id).Why;
            Assert.True(capped.Status == OrderStatus.Completed && why.Contains("little or no stock was left"), why);
        });
    }

    // A field hit in a played battle counts at its weight for an airfield's order, not for a depot's.
    public static void AFieldHitInABattleCounts()
    {
        var (played, plan, _, _) = AirfieldsInBattleTests.World();
        played.Battles.PlaceFields(plan);
        AdmiraltyOrder knevichi = played.Admiralty.OfferStrike("blue", played.State.Definition.Base("knevichi"), null, null);
        played.Admiralty.Accept(knevichi);
        BattleUnit struck = plan.Units.First(u => u.Kind == BattleUnitKind.Field && u.BaseId == "knevichi");
        played.Battles.Apply(plan, new HashSet<string>(), 1, damage: new Dictionary<string, double> { [struck.Tag] = 0.5 });
        Assert.True(knevichi.Status == OrderStatus.Completed && played.State.Outcomes.Last(o => o.OrderId == knevichi.Id).Why.StartsWith("Knevichi AB's runway out for 24 h"),
                    $"half damaged, 24 h: {knevichi.Status}");

        InWorld(sim =>
        {
            AdmiraltyOrder depot = Underway(sim, "shanghai");
            sim.Admiralty.OnStrikeLanded(new StrikeLanded
            {
                Base = sim.State.Definition.Base("dachang"), Place = sim.Invasions.Place(sim.State.Definition.Base("dachang")), AttackerSideId = "blue",
                Weight = 1000, Battle = new BattlePlan(), Done = "x",
            });
            Assert.True(depot.Status == OrderStatus.Active && !depot.StrikeLanded, "nothing of a depot's is hit in a battle");
        });
    }

    // --- Who counts ------------------------------------------------------------------------------------------------------------

    // In Career at an air base's post: his squadron's strike counts, another base's doesn't; air-launched missiles the same, by the salvo's squadron.
    public static void InCareerOnlyHisAircraftCount()
    {
        InCareer((sim, tree) =>
        {
            Squadron mine = Wing(sim), other = sim.State.Squadrons.First(s => s.Name == "2nd Air Wing");
            Assert.True(Career.CommandsSquadron(sim.State, mine) && !Career.CommandsSquadron(sim.State, other), "(his squadron and not)");
            AdmiraltyOrder field = Underway(sim, "longtian");
            Strike(sim, "longtian", 18, other);
            Assert.True(field.Status == OrderStatus.Active && !field.StrikeLanded, "another base's strike doesn't count");
            sim.State.Now = sim.State.Now.AddHours(25);
            sim.Admiralty.Update(0);
            int points = Promotions.Points(sim.State);
            Strike(sim, "longtian", 18, mine);
            Assert.True(field.Status == OrderStatus.Completed && Promotions.Points(sim.State) == points + Admiralty.OrderPoints, $"his own does: {field.Status}, +{Promotions.Points(sim.State) - points}");

            // Stand-off missiles from the air: attributed by the salvo's squadron.
            AdmiraltyOrder port = Underway(sim, "fuzhou");
            Flight outside = Over(sim, "fuzhou", 4, other, "tlam", "LandAttack", 200);
            sim.Strikes.Release(outside, sim.State.Definition.Base("fuzhou"));
            Land(sim);
            Assert.True(port.Status == OrderStatus.Active && !port.StrikeLanded, "another base's missiles don't count");
            Flight his = Over(sim, "fuzhou", 4, mine, "tlam", "LandAttack", 200);
            sim.Strikes.Release(his, sim.State.Definition.Base("fuzhou"));
            Land(sim);
            Assert.True(port.Status == OrderStatus.Completed, $"his own do: {port.Status}");
        }, (sim, tree) => tree.NodeOfBase("kadena"));
    }

    // In Career at a task force's post: his group's salvo counts, another group's doesn't.
    public static void InCareerOnlyHisShipsCount()
    {
        InCareer((sim, tree) =>
        {
            TaskForce mine = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), other = sim.State.TaskForces.First(t => t.SideId == "blue" && t != mine && t.Convoy == null && !Career.Commands(sim.State, t));
            AdmiraltyOrder depot = Underway(sim, "shanghai");
            Shooter(sim, other.Name, "shanghai", 4);
            Fire(sim, other, "shanghai", 4);
            Land(sim);
            Assert.True(depot.Status == OrderStatus.Active && !depot.StrikeLanded, "another group's salvo doesn't count");
            Shooter(sim, mine.Name, "shanghai", 4);
            Fire(sim, mine, "shanghai", 4);
            Land(sim);
            Assert.True(depot.Status == OrderStatus.Completed, $"his own does: {depot.Status}");
        }, (sim, tree) => tree.NodeOf(sim.State.TaskForces.First(t => t.Name == "DESRON 15").Id));
    }

    // A salvo his command fired is his when it lands, its group sunk meanwhile: it holds the deadline and it counts. (At the group's sector: his post lost
    // with his own group would withdraw every order.)
    public static void InCareerASalvoStaysHisWithItsGroupSunk()
    {
        InCareer((sim, tree) =>
        {
            TaskForce mine = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            AdmiraltyOrder depot = Underway(sim, "shanghai");
            Shooter(sim, mine.Name, "shanghai", 4);
            Fire(sim, mine, "shanghai", 4);
            sim.State.TaskForces.Remove(mine);
            sim.State.Command.Sync(sim.State);
            sim.State.Now = depot.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(depot.Status == OrderStatus.Active, $"held by its salvo: {depot.Status}");
            Land(sim);
            Assert.True(depot.Status == OrderStatus.Completed, $"it counts: {depot.Status}");
        }, (sim, tree) => tree.SectorOf(tree.NodeOf(sim.State.TaskForces.First(t => t.Name == "DESRON 15").Id)));
    }

    // In Career at a carrier's task force: a flight off her deck counts, one off another carrier doesn't.
    public static void InCareerACarriersFlightsCountWithHer()
    {
        InCareer((sim, tree) =>
        {
            Hull hawk = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk").Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
            Hull enterprise = sim.State.TaskForces.First(t => t.Name == "CVBG Enterprise").Ships.First(s => s.UnitIni == "usn_cvn_enterprise");
            Flight Off(Hull deck)
            {
                Flight flight = Over(sim, "longtian", 18);
                flight.SquadronId = 0;
                flight.CarrierHullId = deck.Id;
                return flight;
            }
            AdmiraltyOrder field = Underway(sim, "longtian");
            sim.Strikes.Strike(Off(enterprise), sim.State.Definition.Base("longtian"));
            Assert.True(field.Status == OrderStatus.Active && !field.StrikeLanded, "another carrier's flight doesn't count");
            sim.State.Now = sim.State.Now.AddHours(25);
            sim.Admiralty.Update(0);
            sim.Strikes.Strike(Off(hawk), sim.State.Definition.Base("longtian"));
            Assert.True(field.Status == OrderStatus.Completed, $"his carrier's does: {field.Status}");
        }, (sim, tree) => tree.NodeOf(sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk").Id));
    }

    // A carrier's launchable strike aircraft are in reach off her deck where she is now, armed from her magazine; out of range, not.
    public static void ACarrierWingCanDeliverIt()
    {
        var catalog = new CarrierAirTests.DeckCatalog { Strikers = true };
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        BaseDefinition longtian = sim.State.Definition.Base("longtian");
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        group.Position = GeoPoint.Offset(sim.State.Position(longtian), 90, 200);
        StrikeReach reach = sim.Admiralty.StrikeReachOf("blue", longtian);
        StrikeForce wing = reach.Forces.FirstOrDefault(f => f.From == "CVBG Kitty Hawk");
        Assert.True(wing != null && wing.Aircraft == 10 && wing.Source.EndsWith("air wing") && wing.What.Contains("10 "), $"{wing?.What}");
        // ((AIR-7) In port, where every launch is refused: not counted, though in range.)
        BaseDefinition port = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue")
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), sim.State.Position(longtian))).First();
        group.PortId = port.id;
        group.Position = sim.State.Position(port);
        Assert.True(GeoPoint.DistanceNm(group.Position, sim.State.Position(longtian)) < 1000 && !sim.Admiralty.StrikeReachOf("blue", longtian).Forces.Any(f => f.From == "CVBG Kitty Hawk"),
                    $"in port at {port.name}, in range: not counted");
        group.PortId = null;
        group.Position = GeoPoint.Offset(sim.State.Position(longtian), 90, 2800);
        Assert.True(!sim.Admiralty.StrikeReachOf("blue", longtian).Forces.Any(f => f.From == "CVBG Kitty Hawk"), "out of range");
    }

    // Kadena AB and White Beach are one place: an order on either matches a strike aimed at either; one strike order a place; the place's own target
    // is its depot first, else its airfield, else the port.
    public static void AColocatedPlaceIsOneTarget()
    {
        InWorld(sim =>
        {
            BaseDefinition shanghai = sim.State.Definition.Base("shanghai"), dachang = sim.State.Definition.Base("dachang");
            Assert.True(sim.Invasions.Place(dachang).Contains(shanghai) && sim.Admiralty.StrikePoint(dachang) == shanghai && sim.Admiralty.StrikePoint(shanghai) == shanghai, "(one place, its depot its target)");
            AdmiraltyOrder field = sim.Admiralty.OfferStrike("blue", dachang, null, null);
            Assert.True(field.StrikeTarget == LandTargetKind.Airfield && sim.Admiralty.StrikeOrdered(shanghai) && sim.Admiralty.StrikeOrdered(dachang), "one strike order a place");
            sim.Admiralty.Accept(field);
            Strike(sim, "shanghai", 18);
            Assert.True(field.Status == OrderStatus.Completed, $"aimed at the port, its field's runway out: {field.Status}");

            sim.State.Now = sim.State.Now.AddHours(30);
            AdmiraltyOrder depot = Underway(sim, "shanghai");
            Strike(sim, "dachang", 12);
            Assert.True(depot.Status == OrderStatus.Completed, $"aimed at the field, the depot beside it cut: {depot.Status}");
        });
    }

    // --- The deadline -------------------------------------------------------------------------------------------------------------

    // A salvo in the air at the deadline holds it until it lands, and its landing counts; with nothing in the air it fails, as a lane raid's costing
    // 15 renown, the paper saying where it stood.
    public static void ASalvoInTheAirHoldsTheDeadline()
    {
        InWorld(sim =>
        {
            AdmiraltyOrder order = Underway(sim, "shanghai");
            Fire(sim, Shooter(sim, "DESRON 15", "shanghai", 4), "shanghai", 4);
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active, "held while it flies");
            Land(sim);
            Assert.True(order.Status == OrderStatus.Completed, $"its landing counts: {order.Status}");

            sim.State.Renown["blue"] = 200;
            sim.State.Now = sim.State.Now.AddHours(30);
            AdmiraltyOrder late = Underway(sim, "fuzhou");
            Fire(sim, Shooter(sim, "DESRON 15", "fuzhou", 4), "fuzhou", 2);
            Land(sim);
            sim.State.Now = late.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(late.Status == OrderStatus.Failed && sim.State.RenownOf("blue") == 185, $"failed: {late.Status}, renown {sim.State.RenownOf("blue")}");
            string why = sim.State.Outcomes.Last(o => o.OrderId == late.Id).Why;
            Assert.True(why.Contains("with no strike of 200 yet; the last landed 128"), why);
        });
    }

    // ((Stage A) "A strike made after the order began causes it": a salvo already in the air when the order begins neither counts nor holds its deadline.)
    public static void ASalvoLaunchedBeforeTheOrderDoesNotCount()
    {
        InWorld(sim =>
        {
            TaskForce group = Shooter(sim, "DESRON 15", "shanghai", 8);
            Fire(sim, group, "shanghai", 4);
            Salvo early = sim.State.Salvos.Single();
            sim.State.Now = sim.State.Now.AddMinutes(5);
            AdmiraltyOrder order = Underway(sim, "shanghai");
            sim.Strikes.Arrive(early);
            Assert.True(order.Status == OrderStatus.Active && !order.StrikeLanded, $"let go before the order began: {order.Status}");

            Fire(sim, group, "shanghai", 1);
            Salvo before = sim.State.Salvos.Single();
            AdmiraltyOrder late = Underway(sim, "fuzhou");
            Assert.True(!sim.State.Salvos.Any(s => s.BaseId == "fuzhou"), "(none at Fuzhou)");
            before.BaseId = "fuzhou";
            before.LaunchedAt = late.Issued.AddMinutes(-1);
            sim.State.Now = late.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(late.Status == OrderStatus.Failed, $"nor does it hold the deadline: {late.Status}");
        });
    }

    // ((Stage A) The planner's estimate names the aircraft first.)
    public static void ThePlannersEstimateNamesTheAircraftFirst()
    {
        InWorld(sim =>
        {
            Wing(sim);
            StrikeReach reach = sim.Admiralty.StrikeReachOf("blue", sim.State.Definition.Base("longtian"));
            Assert.True(sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Depot, reach).EndsWith("One A-6E load or four Tomahawks are enough."), sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Depot, reach));
            Assert.True(sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Port, reach).EndsWith("One A-6E load or four Tomahawks are enough."), sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Port, reach));
            Assert.True(sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Airfield, reach).EndsWith("Two A-6E loads or eight Tomahawks are enough."), sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Airfield, reach));
        });
    }

    // The rule is "still in the air at the deadline": a salvo fired after it neither holds it nor counts, landing first or not.
    public static void ASalvoFiredAfterTheDeadlineNeitherHoldsNorCounts()
    {
        InWorld(sim =>
        {
            AdmiraltyOrder order = Underway(sim, "shanghai");
            TaskForce group = Shooter(sim, "DESRON 15", "shanghai", 8);
            Fire(sim, group, "shanghai", 1);
            Salvo inTime = sim.State.Salvos.Single();
            sim.State.Now = order.Deadline.AddMinutes(10);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active, "held by the one in the air");
            Fire(sim, group, "shanghai", 4);
            sim.Strikes.Arrive(sim.State.Salvos.Single(s => s != inTime));
            Assert.True(order.Status == OrderStatus.Active && !order.StrikeLanded, "fired after the deadline, its landing doesn't count");
            Fire(sim, group, "shanghai", 4);
            sim.Strikes.Arrive(inTime);
            Assert.True(order.StrikeLanded && order.StrikeWeight == 64, $"the one in time does: {order.StrikeWeight}");
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Failed, $"nothing in time left in the air: {order.Status}");
        });
    }

    // A landing strike after the order ended is no strike of its; the base taken or lost meanwhile, withdrawn, nothing earned or lost.
    public static void ABaseGoneWithdrawsIt()
    {
        InWorld(sim =>
        {
            sim.State.Renown["blue"] = 200;
            AdmiraltyOrder order = Underway(sim, "longtian");
            sim.State.BaseOwner["longtian"] = "blue";
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Cancelled && sim.State.RenownOf("blue") == 200 && sim.State.Outcomes.Last().Why.Contains("ours now"), $"{order.Status}: {sim.State.Outcomes.Last().Why}");
            sim.State.BaseOwner["longtian"] = "red";
            Strike(sim, "longtian", 12);
            Assert.True(order.Status == OrderStatus.Cancelled, "it stays as it ended");
        });
    }

    // --- Offers --------------------------------------------------------------------------------------------------------------------

    private static AdmiraltyOrder Watch(CampaignSim sim)
    {
        sim.State.NextIntelWatch = sim.State.Now;
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.Admiralty.Update(0);
        return sim.State.AdmiraltyOrders.LastOrDefault(o => o.Kind == OrderKind.LandStrike);
    }

    private static void Plan(CampaignDefinition campaign) =>
        campaign.warPlan = new List<WarPlanEntry> { new WarPlanEntry { side = "blue", name = "Formosa Strait", target = "longtian", hours = 0, days = 10, points = 100, renown = 100, penalty = 10 } };

    // Tied to nothing, no offer, whatever can reach it; a war plan objective, offered, saying so and never what is there.
    public static void OfferedOnlyWhenTiedToSomething()
    {
        InWorld(sim =>
        {
            Wing(sim);
            Assert.True(sim.Admiralty.CanStrike("blue", sim.State.Definition.Base("longtian")), "(the B-52s reach it)");
            Assert.True(Watch(sim) == null, "tied to nothing: no strike offered");
        });
        InWorld(sim =>
        {
            Wing(sim);
            AdmiraltyOrder order = Watch(sim);
            Assert.True(order?.Status == OrderStatus.Offered && order.BaseId == "longtian" && order.StrikeChip == "War plan objective: Formosa Strait"
                        && order.StrikeWhy == "Formosa Strait (Longtian AB) is the war plan's next objective.", $"{order?.BaseId}: {order?.StrikeChip} / {order?.StrikeWhy}");
            Assert.True(sim.Admiralty.StrikeSeen(order) == null || sim.Admiralty.StrikeSeen(order).Contains("has not been seen"), sim.Admiralty.StrikeSeen(order));
            Briefing paper = OrderBriefing.Of(sim, order);
            string text = string.Join(" ", paper.Sections.SelectMany(s => s.Lines));
            Assert.True(text.Contains("Within reach:") && text.Contains("usaf_b-52g") && text.Contains(Admiralty.StrikeHow) && !text.Contains("nm from Longtian") && text.Contains("sees an opening at Longtian AB"), text);
            Assert.True(paper.Subject.StartsWith("OPORDER"), paper.Subject);
        }, Plan);
    }

    // A base within 300 nm of his landing under way: offered, airfields first, the card and the briefing saying so; the card's place the target's kind.
    public static void OfferedForALanding()
    {
        InWorld(sim =>
        {
            Wing(sim);
            TaskForce landing = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
            sim.Orders.Sortie(landing);
            landing.Route.Clear();
            landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "xiamen" };
            AdmiraltyOrder order = Watch(sim);
            Assert.True(order?.Status == OrderStatus.Offered && order.StrikeTarget == LandTargetKind.Airfield && order.StrikeChip.Contains("nm from your landing at Xiamen")
                        && order.StrikeWhy.Contains("within the 300 nm the staff looks at"), $"{order?.BaseId}: {order?.StrikeChip} / {order?.StrikeWhy}");
            Assert.True(sim.Admiralty.CardPlace(order) == "Airfield", sim.Admiralty.CardPlace(order));
            landing.Mission = null;
            Assert.True(GeoPoint.DistanceNm(sim.State.Position(sim.State.Definition.Base(order.BaseId)), sim.State.Position(sim.State.Definition.Base("xiamen"))) <= Admiralty.LandingStrikeNm, "(in range)");
        });
    }

    // Only when his command can deliver it: no strike loadout, a loadout out of stocks, a closed field, a target out of range; a gun destroyer never
    // (Theatre Commander's Fits too); land-attack missiles in range do.
    public static void OfferedOnlyWhenDeliverable()
    {
        InWorld(sim =>
        {
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            sim.Orders.Sortie(desron);
            desron.Position = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("longtian")), 180, 200);
            desron.Route.Clear();
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Assert.True(!sim.Admiralty.CanStrike("blue", longtian) && !sim.Admiralty.Fits(new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.LandStrike, BaseId = "longtian", Area = desron.Position, AreaNm = 40, DurationHours = 120 }),
                        "a gun destroyer alongside: no fit");
            Assert.True(Watch(sim) == null, "no strike loadout anywhere: no offer");
            foreach (Hull ship in desron.Ships)
                ship.Ammo["tlam"] = 4;
            Assert.True(sim.Admiralty.CanStrike("blue", longtian), "land-attack missiles in range");
            StrikeReach reach = sim.Admiralty.StrikeReachOf("blue", longtian);
            Assert.True(reach.Missiles == 4 * desron.Ships.Count && reach.Aircraft == 0 && reach.Forces[0].From == "DESRON 15", $"{reach.Missiles} missiles, {reach.Aircraft} aircraft");
            Assert.True(desron.Ships.Count > 1 && reach.Forces.Count == 1 && reach.Within == $"DESRON 15, {reach.Missiles} Tomahawks"
                        && reach.Forces[0].What == $"{desron.Ships.Count} ships: {reach.Missiles} Tomahawks", $"one entry a group: {reach.Within} / {reach.Forces[0].What}");
            Assert.True(Watch(sim)?.BaseId == "longtian", "offered");
        }, Plan, loads: false);
        InWorld(sim =>
        {
            Squadron wing = Wing(sim);
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            StrikeReach reach = sim.Admiralty.StrikeReachOf("blue", longtian);
            Assert.True(reach.Aircraft > 0 && reach.Forces[0].From == "Kadena AB" && reach.Forces[0].What.Contains("usaf_b-52g") && reach.Within.StartsWith("Kadena AB, "), reach.Within);
            sim.State.RunwayDamagedUntil["kadena"] = sim.State.Now.AddHours(10);
            Assert.True(!sim.Admiralty.CanStrike("blue", longtian), "the field closed");
            sim.State.RunwayDamagedUntil.Clear();
            BaseStock stock = sim.State.StockOf("kadena");
            stock.Clear();
            Assert.True(!sim.Admiralty.CanStrike("blue", longtian), "nothing to arm them with");
            Arm(sim, "kadena");
            Assert.True(sim.Admiralty.CanStrike("blue", longtian), "(armed again)");
            foreach (Airframe airframe in wing.Airframes)
                airframe.Status = AirframeStatus.Maintenance;
            Assert.True(!sim.Admiralty.CanStrike("blue", longtian), "none ready");
        }, null, loads: true);
    }

    // Career: the fit is his own command's: a gun destroyer of his no more than in Theatre Commander, another's aircraft and missiles not at all.
    public static void InCareerTheFitIsHisCommands()
    {
        InCareer((sim, tree) =>
        {
            Wing(sim);
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            AdmiraltyOrder probe = new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.LandStrike, BaseId = "longtian", Area = sim.State.Position(longtian), AreaNm = 40, DurationHours = 120 };
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            desron.Position = GeoPoint.Offset(sim.State.Position(longtian), 180, 200);
            Assert.True(!sim.Admiralty.Fits(probe), "another's B-52s don't make it fit, nor his guns");
            foreach (Hull ship in desron.Ships)
                ship.Ammo["tlam"] = 4;
            Assert.True(sim.Admiralty.Fits(probe), "his own missiles do");
            Assert.True(sim.Admiralty.StrikeReachNote(new AdmiraltyOrder { SideId = "blue", BaseId = "longtian" }).StartsWith("Only your own command is counted."), "the note");
            // One outside his command that would have reached: named with the fleet it answers to.
            TaskForce outside = sim.State.TaskForces.First(t => t.SideId == "blue" && t != desron && t.Convoy == null && t.Ships.Count > 0);
            sim.Orders.Sortie(outside);
            outside.Route.Clear();
            outside.Position = GeoPoint.Offset(sim.State.Position(longtian), 180, 200);
            foreach (Hull ship in outside.Ships)
                ship.Ammo["tlam"] = 4;
            string fleet = tree.FleetOf(tree.NodeOf(outside.Id)).Commander;
            string note = sim.Admiralty.StrikeReachNote(new AdmiraltyOrder { SideId = "blue", BaseId = "longtian" });
            Assert.True(note == $"Only your own command is counted. {outside.Name} answers to {fleet}, so its Tomahawks would not count.", note);
        }, (sim, tree) => tree.NodeOf(sim.State.TaskForces.First(t => t.Name == "DESRON 15").Id));
    }

    // Uses the orders' usual room, and a strike order on a place holds off another there; a place struck within the day isn't offered.
    public static void OffersUseTheUsualRoom()
    {
        InWorld(sim =>
        {
            Wing(sim);
            AdmiraltyOrder first = Watch(sim);
            Assert.True(first != null, "(offered)");
            Assert.True(sim.State.NextAdmiraltyOrder > sim.State.Now, "the intelligence orders' spacing");
            sim.Admiralty.Decline(first);
            AdmiraltyOrder again = Watch(sim);
            Assert.True(again == first, "declined lately: not offered again");
        }, Plan);
        InWorld(sim =>
        {
            Wing(sim);
            Strike(sim, "longtian", 2);
            Assert.True(Watch(sim) == null, "just struck: not offered");
        }, Plan);
        // The room full (MaxIntelOrders standing): nothing, however tied and deliverable; a place freed, offered.
        InWorld(sim =>
        {
            Wing(sim);
            AdmiraltyOrder first = Underway(sim, "fuzhou");
            Underway(sim, "shanghai");
            Watch(sim);
            Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.Kind == OrderKind.LandStrike && o.BaseId == "longtian"), "the room full: no offer");
            Strike(sim, "fuzhou", 8);
            Assert.True(first.Status == OrderStatus.Completed, "(a place freed)");
            Assert.True(Watch(sim)?.BaseId == "longtian", "a place freed: offered");
        }, Plan);
        // A Captain's room of one (CareerRoom, as his task force's post has it).
        InCareer((sim, tree) =>
        {
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            AdmiraltyOrder standing = Underway(sim, "shanghai");
            Shooter(sim, desron.Name, "shanghai", 4);
            GeoPoint inRange = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("longtian")), 180, 200);
            desron.Position = inRange;
            Watch(sim);
            Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.Kind == OrderKind.LandStrike && o.BaseId == "longtian"), "the Captain's room full: no offer");
            Shooter(sim, desron.Name, "shanghai", 4);
            Fire(sim, desron, "shanghai", 4);
            Land(sim);
            Assert.True(standing.Status == OrderStatus.Completed, "(a place freed)");
            desron.Position = inRange;
            Assert.True(Watch(sim)?.BaseId == "longtian", "a place freed: offered");
        }, (sim, tree) => tree.NodeOf(sim.State.TaskForces.First(t => t.Name == "DESRON 15").Id), Plan);
    }

    // --- The optional first phase ---------------------------------------------------------------------------------------------------

    private static PlanTarget Landing(CampaignSim sim, string baseId)
    {
        PlanTarget target = sim.Admiralty.PlanTargets(OperationTemplate.Amphibious).FirstOrDefault(t => t.BaseId == baseId);
        Assert.True(target != null, $"({baseId} on the landing list: {string.Join(", ", sim.Admiralty.PlanTargets(OperationTemplate.Amphibious).Select(t => t.Name))})");
        return target;
    }

    private static TaskForce Tarawa(CampaignSim sim, string baseId)
    {
        TaskForce arg = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        sim.Orders.Sortie(arg);
        arg.Route.Clear();
        arg.Position = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base(baseId)), 200, 150);
        return arg;
    }

    private static void Lift(CampaignDefinition campaign)
    {
        campaign.ground.lift["usn_lha_tarawa"] = 3;
        campaign.ground.lift["usn_lpd_austin"] = 2;
        campaign.ground.lift["usn_lst_newport"] = 1;
        campaign.Base("dachang").colocated = true;
    }

    // "Strike, then blockade, then land": the port's own airfield struck first; the strike running out of time costs nothing and the next phase
    // begins: no failure, no penalty, no war will; only its reward is lost, and the operation's paper says so.
    public static void TheOptionalStrikeFailsAndTheLandingGoesOn()
    {
        InWorld(sim =>
        {
            Wing(sim);
            Tarawa(sim, "shanghai");
            sim.Admiralty.BeachChance = 0;
            PlanTarget target = Landing(sim, "shanghai");
            Assert.True(sim.Admiralty.StrikeFirstOn(target).Field?.id == "dachang", $"its own airfield: {sim.Admiralty.StrikeFirstOn(target).Field?.id} ({sim.Admiralty.StrikeFirstOn(target).Off})");
            PlanDraft plain = sim.Admiralty.Draft(OperationTemplate.Amphibious, target);
            Assert.True(plain.Phases.Count == 2 && plain.Strike == null, "without it, two phases");
            PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.Amphibious, target, strikeFirst: true);
            Assert.True(draft.Phases.Count == 3 && draft.Phases[0].Kind == OrderKind.LandStrike && draft.Phases[0].Optional && draft.Phases[1].Kind == OrderKind.Blockade && draft.Phases[2].Kind == OrderKind.CapturePort
                        && draft.Operation.Summary.Contains("Shanghai-Dachang AB struck first"), draft.Operation.Summary);
            sim.State.Renown["blue"] = 200;
            PlanResult issued = sim.Admiralty.Issue(draft);
            Assert.True(issued.Done, issued.Text);
            AdmiraltyOperation op = issued.Operation;
            List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(op).ToList();
            Assert.True(phases[0].Status == OrderStatus.Active && phases[0].RewardPoints == 100, "the strike first, at a lane raid's pay");
            double will = WarWill.Of(sim.State, "blue");
            sim.State.Now = phases[0].Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(phases[0].Status == OrderStatus.Failed && phases[1].Status == OrderStatus.Active && op.Status == OrderStatus.Active && sim.State.RenownOf("blue") == 200
                        && Math.Abs(WarWill.Of(sim.State, "blue") - will) < 1e-6, $"{phases[0].Status}, {phases[1].Status}, {op.Status}, renown {sim.State.RenownOf("blue")}");
            Assert.True(sim.State.Messages.Any(m => m.Text.Contains("The landing goes on")), "told");
            sim.Admiralty.CallOff(op);
        }, Lift);
    }

    // The next phase failing does fail the operation: only the strike is optional.
    public static void OnlyTheStrikeIsOptional()
    {
        InWorld(sim =>
        {
            Wing(sim);
            Tarawa(sim, "shanghai");
            sim.Admiralty.BeachChance = 0;
            sim.State.Renown["blue"] = 200;
            AdmiraltyOperation op = sim.Admiralty.Issue(sim.Admiralty.Draft(OperationTemplate.Amphibious, Landing(sim, "shanghai"), strikeFirst: true)).Operation;
            List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(op).ToList();
            sim.State.Now = phases[0].Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            sim.State.Now = phases[1].Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(phases[1].Status == OrderStatus.Failed && op.Status == OrderStatus.Failed && sim.State.RenownOf("blue") == 200 - op.PenaltyRenown, $"{phases[1].Status}, {op.Status}");
            OrderOutcome paper = sim.State.Outcomes.Last(o => o.OperationId == op.Id);
            Assert.True(paper.Phases[0].Contains("The landing went on; only this phase's reward is lost"), paper.Phases[0]);
        }, Lift);
    }

    // The port taken while the strike phase is under way: no strike was flown, so it is withdrawn, not done and paid; the capture and the operation done.
    public static void ACaptureWithdrawsTheStrikePhase()
    {
        InWorld(sim =>
        {
            Wing(sim);
            Tarawa(sim, "shanghai");
            sim.Admiralty.BeachChance = 0;
            sim.State.Renown["blue"] = 200;
            AdmiraltyOperation op = sim.Admiralty.Issue(sim.Admiralty.Draft(OperationTemplate.Amphibious, Landing(sim, "shanghai"), strikeFirst: true)).Operation;
            List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(op).ToList();
            Assert.True(phases[0].Kind == OrderKind.LandStrike && phases[0].Status == OrderStatus.Active && phases[2].Kind == OrderKind.CapturePort, "(the strike first)");
            int renown = sim.State.RenownOf("blue");
            foreach (BaseDefinition x in sim.Invasions.Place(sim.State.Definition.Base("shanghai")))
                sim.State.BaseOwner[x.id] = "blue";
            sim.Admiralty.OnCaptured(sim.State.Definition.Base("shanghai"), "blue");
            Assert.True(phases[0].Status == OrderStatus.Cancelled && !phases[0].StrikeLanded && phases[2].Status == OrderStatus.Completed && op.Status == OrderStatus.Completed,
                        $"{phases[0].Status}, {phases[2].Status}, {op.Status}");
            OrderOutcome paper = sim.State.Outcomes.Last(o => o.OperationId == op.Id);
            Assert.True(paper.Phases[0].Contains("withdrawn") && !paper.Phases[0].Contains("+100 points"), paper.Phases[0]);
            Assert.True(sim.State.RenownOf("blue") == renown + phases[2].RewardRenown + op.BonusRenown, $"nothing for the strike: +{sim.State.RenownOf("blue") - renown}");
        }, Lift);
    }

    // The landing's own first phase is what is reach-tested: a strike leading can't make an impossible landing look possible, in the estimate or in
    // Career's answer; with no strike aircraft in reach, no strike first, missiles or not, with its reason.
    public static void TheLandingItselfIsReachTested()
    {
        InWorld(sim =>
        {
            Wing(sim);
            Tarawa(sim, "shanghai");
            sim.Admiralty.BeachChance = 0;
            PlanTarget target = Landing(sim, "shanghai");
            PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.Amphibious, target, strikeFirst: true);
            Assert.True(draft.Strike?.Aircraft > 0 && draft.Needed == Admiralty.HoldWarships, $"the blockade's 3 warships: {draft.Needed}");
            int ships = draft.InReach;
            sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Name != "ARG Tarawa");
            foreach (TaskForce arg in sim.State.TaskForces.Where(t => t.SideId == "blue"))
                arg.Ships.RemoveAll(s => !sim.State.Definition.ground.lift.ContainsKey(s.UnitIni));
            sim.Admiralty.Estimate(draft);
            Assert.True(draft.InReach < ships && draft.InReach < draft.Needed && draft.Warning.Contains("Too few warships"), $"{draft.InReach} of {draft.Needed}: {draft.Warning}");
            Assert.True(draft.Strike.Aircraft > 0, "the strike could still fly: it doesn't vouch for the landing");

            sim.State.Squadrons.Remove(sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing"));
            var off = sim.Admiralty.StrikeFirstOn(target);
            Assert.True(off.Field == null && off.Off.Contains("No strike aircraft of yours can reach Shanghai-Dachang AB, Shanghai's airfield"), off.Off);
            Assert.True(sim.Admiralty.Draft(OperationTemplate.Amphibious, target, strikeFirst: true).Phases.Count == 2, "the plan stays at two phases");
        }, Lift);
    }

    // With no airfield of its own, the enemy's nearest to the landing within 300 nm.
    public static void TheStrikeFirstFallsToTheNearestField()
    {
        InWorld(sim =>
        {
            Wing(sim);
            var target = new PlanTarget { Key = "take:fuzhou", BaseId = "fuzhou", At = sim.State.Position(sim.State.Definition.Base("fuzhou")) };
            Assert.True(sim.Admiralty.StrikeFirstOn(target).Field?.id == "longtian", $"{sim.Admiralty.StrikeFirstOn(target).Field?.id}");
            var far = new PlanTarget { Key = "x", At = new GeoPoint(5, 170) };
            Assert.True(sim.Admiralty.StrikeFirstOn(far).Off.Contains("No enemy airfield"), sim.Admiralty.StrikeFirstOn(far).Off);
        });
    }

    // ((Chinhae) A port with no airfield within 300 nm: the port itself is struck first, at a port's rule; a beach with none still has nothing to strike.)
    public static void TheStrikeFirstFallsToThePortItself()
    {
        InWorld(sim =>
        {
            Wing(sim);
            foreach (BaseDefinition field in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) != "blue"))
                sim.State.BaseOwner[field.id] = "blue";
            Assert.True(sim.State.Definition.ColocatedAirfield(sim.State.Definition.Base("fuzhou")) == null || sim.State.OwnerOf(sim.State.Definition.ColocatedAirfield(sim.State.Definition.Base("fuzhou")).id) == "blue", "(no enemy field left at it)");
            var port = new PlanTarget { Key = "take:fuzhou", BaseId = "fuzhou", At = sim.State.Position(sim.State.Definition.Base("fuzhou")) };
            var (struck, off) = sim.Admiralty.StrikeFirstOn(port);
            Assert.True(struck?.id == "fuzhou" && off == null, $"{struck?.id} ({off})");
            var beach = new PlanTarget { Key = "beach", At = new GeoPoint(25.9, 120.2) };
            Assert.True(sim.Admiralty.StrikeFirstOn(beach).Off.Contains("No enemy airfield"), sim.Admiralty.StrikeFirstOn(beach).Off);
            // None of his aircraft reaching it: greyed with its reason, as for an airfield.
            sim.State.Squadrons.RemoveAll(s => s.SideId == "blue");
            foreach (TaskForce group in sim.State.TaskForces.Where(t => t.SideId == "blue"))
                group.Ships.Clear();
            Assert.True(sim.Admiralty.StrikeFirstOn(port).Off == $"No strike aircraft of yours can reach {sim.State.Definition.Base("fuzhou").name}.", sim.Admiralty.StrikeFirstOn(port).Off);
        });
    }

    // Its phase is a port's: one strike of 200, and it joins the plan as a first phase like any.
    public static void AStrikeFirstOnThePortIsAPortsPhase()
    {
        InWorld(sim =>
        {
            Wing(sim);
            Tarawa(sim, "shanghai");
            sim.Admiralty.BeachChance = 0;
            foreach (BaseDefinition field in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) != "blue"))
                sim.State.BaseOwner[field.id] = "blue";
            PlanTarget target = Landing(sim, "shanghai");
            PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.Amphibious, target, strikeFirst: true);
            Assert.True(draft.Phases.Count == 3 && draft.Phases[0].Optional && draft.Phases[0].BaseId == "shanghai" && draft.Phases[0].Required == (int)DepotStrikes.MinWeight && draft.Operation.Summary.Contains("Shanghai struck first"), draft.Operation.Summary);
            sim.State.Renown["blue"] = 200;
            PlanResult issued = sim.Admiralty.Issue(draft);
            Assert.True(issued.Done, issued.Text);
            Assert.True(sim.Admiralty.PhasesOf(issued.Operation).First().Status == OrderStatus.Active, "the strike first");
            sim.Admiralty.CallOff(issued.Operation);
        }, Lift);
    }

    // --- The planner -----------------------------------------------------------------------------------------------------------------

    // A planned strike: enemy airfields, depots and ports, one row a place, reach in aircraft and missiles; one phase, a one-phase type's pay; finished
    // by the strike, its bonus paid; its time set, the briefing said again.
    public static void APlannedStrike()
    {
        InWorld(sim =>
        {
            Wing(sim);
            List<PlanTarget> targets = sim.Admiralty.PlanTargets(OperationTemplate.LandStrike);
            Assert.True(targets.Count > 0 && targets.All(t => t.Reach != null) && targets.Select(t => sim.Invasions.Place(sim.State.Base(t.BaseId)).OrderBy(b => b.id).First().id).Distinct().Count() == targets.Count, "one row a place");
            PlanTarget target = new PlanTarget { Key = "strike:longtian", Name = "Longtian AB", BaseId = "longtian", At = sim.State.Position(sim.State.Definition.Base("longtian")) };
            PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.LandStrike, target);
            Assert.True(draft.Phases.Count == 1 && draft.Phases[0].Kind == OrderKind.LandStrike && draft.Needed == 1 && draft.InReach == draft.Strike.Aircraft + draft.Strike.Missiles && draft.InReach > 0, $"{draft.InReach} of {draft.Needed}");
            Assert.True(draft.Operation.BonusPoints == Admiralty.OnePhaseBonusPoints && draft.Operation.PenaltyRenown == Admiralty.OnePhasePenaltyRenown && draft.Phases[0].RewardRenown == 40, "a one-phase type's pay");
            Assert.True(sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Airfield, draft.Strike).Contains("aircraft can reach it; no missile of yours can."), sim.Admiralty.StrikeEstimate("blue", LandTargetKind.Airfield, draft.Strike));
            double set = sim.Admiralty.SetHours(draft, 0, 60);
            Assert.True(set == 60 && draft.Phases[0].Briefing.Contains($"within {TimeText.Span(60)}") && draft.Phases[0].Briefing.Contains("within a day"), draft.Phases[0].Briefing);
            sim.Admiralty.SetHours(draft, 0, 120);
            int points = sim.State.PointsOf("blue");
            double will = WarWill.Of(sim.State, "blue");
            PlanResult issued = sim.Admiralty.Issue(draft);
            Assert.True(issued.Done && issued.Operation.Planned && issued.Operation.Template == OperationTemplate.LandStrike, issued.Text);
            Strike(sim, "longtian", 18);
            Assert.True(issued.Operation.Status == OrderStatus.Completed && sim.State.PointsOf("blue") >= points + 100 + 60 && (!WarWill.On(sim.State) || WarWill.Of(sim.State, "blue") > will), $"{issued.Operation.Status}, +{sim.State.PointsOf("blue") - points}");
            Assert.True(OrderBriefing.TemplateName(issued.Operation.Template) == "land strike", "named");
        });
    }

    // Nothing in reach: the estimate counts aircraft and missiles, never ships, and Career's answer is no.
    public static void APlannedStrikeOutOfReach()
    {
        InWorld(sim =>
        {
            var target = new PlanTarget { Key = "strike:longtian", Name = "Longtian AB", BaseId = "longtian", At = sim.State.Position(sim.State.Definition.Base("longtian")) };
            PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.LandStrike, target);
            Assert.True(draft.InReach == 0 && draft.Needed == 1 && draft.Warning.Contains("Nothing of ours can reach it") && !draft.Warning.Contains("ships"), draft.Warning);
        }, null, loads: false);
    }

    // A base only his bombers reach isn't lost behind nearer ones that nothing can reach: what he can deliver comes first on the list of 12.
    public static void APlannedStrikeListsWhatCanBeDeliveredFirst()
    {
        InWorld(sim =>
        {
            // (Bombs only: the Tomahawks of Loads let go from so far off that everything would be in reach.)
            FixedCatalog.ExtraLoadouts = unit => Loads(unit).Where(l => l.Name != "LandAttack").ToArray();
            Wing(sim);
            List<PlanTarget> targets = sim.Admiralty.PlanTargets(OperationTemplate.LandStrike);
            int can = targets.Count(t => t.Reach.Any);
            Assert.True(targets.Count == Admiralty.PlanTargetsMost && can > 0 && can < targets.Count && targets.Take(can).All(t => t.Reach.Any), $"{can} of {targets.Count} in reach, those first");
            Assert.True(targets.Where(t => t.Reach.Any).Max(t => t.Nm) > targets.Where(t => !t.Reach.Any).Min(t => t.Nm), "(the premise: one in reach further from his ships than one out of it)");
        });
    }

    // A strike order on a base doesn't stop a capture or a blockade of it being planned, nor the other way round.
    public static void AStrikeOrderDoesNotBlockACapture()
    {
        InWorld(sim =>
        {
            Wing(sim);
            Tarawa(sim, "fuzhou");
            sim.Admiralty.BeachChance = 0;
            Underway(sim, "fuzhou");
            Assert.True(sim.Admiralty.PlanTargets(OperationTemplate.Blockade).Any(t => t.BaseId == "fuzhou") && sim.Admiralty.PlanTargets(OperationTemplate.Amphibious).Any(t => t.BaseId == "fuzhou"),
                        "a capture or a blockade of a base under a strike order");
            PlanResult planned = sim.Admiralty.Issue(sim.Admiralty.Draft(OperationTemplate.Amphibious, Landing(sim, "fuzhou")));
            Assert.True(planned.Done, planned.Text);
            Assert.True(!sim.Admiralty.PlanTargets(OperationTemplate.LandStrike).Any(t => t.BaseId == "fuzhou"), "one strike order a place");
            Assert.True(sim.Admiralty.CanStrike("blue", sim.State.Definition.Base("fuzhou")), "(still deliverable)");
            AdmiraltyOrder another = sim.Admiralty.OfferStrike("blue", sim.State.Definition.Base("longtian"), null, null);
            Assert.True(another.Status != OrderStatus.Cancelled && sim.Admiralty.StrikeOrdered(sim.State.Definition.Base("longtian")), "a strike on another place");
        }, Lift);
    }

    // --- No contact on the way ---------------------------------------------------------------------------------------------------------

    private static (Flight Flight, TaskForce Frunze) Crossing(CampaignSim sim)
    {
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = new GeoPoint(35, 140);
        frunze.Route.Clear();
        Flight flight = Over(sim, "longtian", 12);
        flight.Position = GeoPoint.Offset(frunze.Position, 90, 40);
        flight.Route.Clear();
        return (flight, frunze);
    }

    // A strike flight of the player's on its way to a land target makes no contact with the enemy's ships; the same flight on another mission does;
    // enemy aircraft still stop it; on the way home it makes none as before.
    public static void NoContactWithShipsOnTheWay()
    {
        InWorld(sim =>
        {
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            var (flight, frunze) = Crossing(sim);
            flight.Mission = null;
            Assert.True(sim.Battles.Detect()?.Contacts.Contains(flight) == true, "(no strike mission: a contact)");
            sim.State.PendingEngagement = null;
            foreach (MissionKind kind in new[] { MissionKind.StrikeBase, MissionKind.StrikeRail, MissionKind.StrikeSite })
            {
                flight.Mission = new GroupMission { Kind = kind, BaseId = "longtian" };
                Assert.True(sim.Battles.Detect() == null, $"{kind}: ships don't stop it");
            }

            // Enemy aircraft still do.
            flight.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "longtian" };
            Squadron red = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
            var fighters = new Flight
            {
                Id = sim.State.NextId(), Name = "Flanker", SideId = "red", Nation = "Soviet", SquadronId = red.Id, UnitIni = "wp_su-15", LoadoutName = "AirToAir",
                Position = GeoPoint.Offset(flight.Position, 90, 10), SpeedKnots = 500, FuelNm = 900, MaxFuelNm = 900,
            };
            Airframe airframe = red.Airframes.First(a => a.Status == AirframeStatus.Ready);
            airframe.Status = AirframeStatus.Airborne;
            fighters.Airframes.Add(airframe);
            fighters.Weapons["aam"] = 4;
            fighters.Route.Add(new RoutePoint { Point = flight.Position, IsWaypoint = true });
            sim.State.Flights.Add(fighters);
            Engagement contact = sim.Battles.Detect();
            Assert.True(contact?.Contacts.Contains(fighters) == true && contact.Contacts.Contains(flight), "enemy aircraft stop it");
            Assert.True(!contact.Contacts.Contains(frunze) || contact.Contacts.Contains(fighters), "(through the aircraft)");
        });
    }

    // The enemy's strikes stay as they were: no contact with the player's ships either.
    public static void TheEnemysStrikesStillPassOurShips()
    {
        InWorld(sim =>
        {
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
            sim.Orders.Sortie(desron);
            desron.Position = new GeoPoint(25, 135);
            desron.Route.Clear();
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            var raid = new Flight
            {
                Id = sim.State.NextId(), Name = "Raid 1", SideId = "red", Nation = "Soviet", SquadronId = badgers.Id, UnitIni = "wp_tu-16k", LoadoutName = "StrikeHeavy",
                Position = GeoPoint.Offset(desron.Position, 0, 40), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
            };
            foreach (Airframe a in badgers.Airframes.Take(4))
            {
                a.Status = AirframeStatus.Airborne;
                raid.Airframes.Add(a);
            }
            raid.Route.Add(new RoutePoint { Point = GeoPoint.Offset(desron.Position, 0, 300), IsWaypoint = true });
            sim.State.Flights.Add(raid);
            sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.StrikeBase, MoverId = raid.Id, BaseId = "yokosuka" });
            Assert.True(sim.Battles.Detect() == null, "its strike on a base passes our ships");
        });
    }

    // --- Words --------------------------------------------------------------------------------------------------------------------------

    // The briefing lines by target kind, the how-to, and the plan's goals.
    public static void TheLinesByTargetKind()
    {
        Assert.True(Admiralty.StrikeGoal(LandTargetKind.Airfield, "Kadena AB", "5 days") == "Put the runway at Kadena AB out for 24 hours or more within 5 days.", "airfield");
        Assert.True(Admiralty.StrikeGoal(LandTargetKind.Depot, "Shanghai", "5 days") == "Cut the output of the depot at Shanghai within 5 days.", "depot");
        Assert.True(Admiralty.StrikeGoal(LandTargetKind.Port, "Tsoying", "5 days") == "Destroy stocks at Tsoying within 5 days.", "port");
        Assert.True(Admiralty.StrikePlanGoal(LandTargetKind.Depot, "Shanghai") == "Cut the output of the depot at Shanghai with one strike of 200 or more.", "the planner's");
        Assert.True(Admiralty.StrikeRule(LandTargetKind.Airfield) == "runway out 24 h or more" && Admiralty.StrikeRule(LandTargetKind.Port) == "one strike of 200 or more", "the phase row's");
        Assert.True(Admiralty.StrikeHowNote(true).StartsWith("Only strikes by your own command count.") && Admiralty.StrikeHowNote(false).StartsWith("With bases on Automatic you fly it yourself"), "the note");
        Assert.True(Admiralty.StrikeKindWord(LandTargetKind.Depot) == "Depot", "the card's");
        // ((AIR-1) Hours from 0 by weight: 24 h is half of FullPower.)
        Assert.True(Math.Abs(BaseStrikes.WeightForRunway(Admiralty.RunwayHoursWanted) - 500) < 0.01, "500 in a day");
    }
}
