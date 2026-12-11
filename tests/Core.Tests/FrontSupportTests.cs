using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G10, stage B) The squadron on the front, on the real East Asia campaign under the new rules: who may be assigned (reach, loadouts with CAS, Career), a whole
// 3-day order through real launches and arrivals, pro rata and adding up to 8, the effect in the land fight, ground fire, interception, Recall and RTB, every hazard, save and load, large steps.
internal static class FrontSupportTests
{
    private const string Blue = "blue", Red = "red", Bomber = "usaf_b-52g", Fighter = "usaf_f-15c", Korea = "korea", Tsuiki = "tsuiki";

    private static LoadoutSpec[] Loads(string unitIni) => unitIni.Contains("b-52") || unitIni.Contains("f-1")
        ? new[]
        {
            new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 },
            new LoadoutSpec { Name = "LandAttack", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["tlam"] = 12 }, FuelKg = 20000 },
            new LoadoutSpec { Name = "CAS", ReadyUpMinutes = 15, CoolDownMinutes = 120, RangeFactor = 1, Weapons = { ["bomb"] = 6 }, FuelKg = 20000 },
        }
        : new LoadoutSpec[0];

    private static NavGrid _nav;

    // What a field holds of bombs. (Stocks are by supply class, whichever weapon drew or returned them (Logistics.Return): the weapon's own key is never written.)
    private static readonly string BombStock = SupplyClasses.Key(SupplyClass.Bomb);

    private static int Bombs(CampaignSim sim, string baseId = Tsuiki) => sim.State.StockOf(baseId).AmmoOf(BombStock);

    private static void InWar(Action<CampaignSim> test)
    {
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            definition.warPlan = new List<WarPlanEntry>();
            definition.ground.airDefence.Clear();
            _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
            sim.Weather.Sample = (p, utc) => default;
            sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
            sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextSiteLook = DateTime.MaxValue;
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // The bombers at Tsuiki, `n` ready, fuel for many days: Korea in reach, bombs none at all.
    private static Squadron Based(CampaignSim sim, int n = 4, string baseId = Tsuiki)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        wing.BaseId = baseId;
        while (wing.Airframes.Count > n)
            wing.Airframes.RemoveAt(wing.Airframes.Count - 1);
        while (wing.Airframes.Count < n)
            wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Ready });
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Ready;
        sim.State.StockOf(baseId).JetFuelT = 5000;
        return wing;
    }

    private static AdmiraltyOrder Underway(CampaignSim sim, string frontId = Korea)
    {
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, frontId);
        Assert.True(order != null && order.Status == OrderStatus.Offered, "(offered)");
        Assert.True(sim.Admiralty.Accept(order) == null && order.Status == OrderStatus.Active, "(under way)");
        return order;
    }

    private static FrontSupport Put(CampaignSim sim, Squadron squadron, int count = 4, string loadout = "StrikeHeavy", string callsign = "Buff 1")
    {
        string refused = sim.Supports.Assign(squadron, Bomber, loadout, count, callsign, Korea);
        Assert.True(refused == null, refused);
        return sim.State.FrontSupports.Last();
    }

    private static void Run(CampaignSim sim, double hours, double stepMinutes = 5, Action each = null)
    {
        DateTime end = sim.State.Now.AddHours(hours);
        while (sim.State.Now < end)
        {
            DateTime next = sim.State.Now.AddMinutes(stepMinutes);
            sim.Advance(next > end ? end : next);
            sim.State.PendingEngagement = null;
            each?.Invoke();
        }
    }

    private static Flight Sortie(CampaignSim sim) => sim.State.Flights.FirstOrDefault(f => f.FrontSupportId != 0);

    // Run until the first sortie is off the ground.
    private static Flight Out(CampaignSim sim, double limitHours = 3)
    {
        DateTime end = sim.State.Now.AddHours(limitHours);
        while (Sortie(sim) == null && sim.State.Now < end)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            sim.State.PendingEngagement = null;
        }
        Assert.True(Sortie(sim) != null, "(the sortie took off)");
        return Sortie(sim);
    }

    // Run until the first sortie is over the front.
    private static Flight ToTheFront(CampaignSim sim, double limitHours = 8)
    {
        DateTime end = sim.State.Now.AddHours(limitHours);
        Flight Over() => sim.State.Flights.FirstOrDefault(f => f.Mission?.Kind == MissionKind.FrontSupport && f.Mission.HoldSince != null);
        while (Over() == null && sim.State.Now < end)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            sim.State.PendingEngagement = null;
        }
        Assert.True(Over() != null, "(the sortie got there)");
        return Over();
    }

    private static bool Told(CampaignSim sim, string text) => sim.State.Messages.Any(m => m.Text.Contains(text));

    private static void CareerOn(CampaignSim sim, string baseId)
    {
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOfBase(baseId), tell: false);
        Assert.True(refused == null, refused);
        Promotions.Tick(sim.State, sim.Catalog);
    }

    private static DivisionState DivisionOf(CampaignSim sim, string side)
    {
        sim.Fronts.Battle.Prepare();
        return sim.Fronts.Battle.Theatres.Where(t => t.Key.Id == Korea).SelectMany(t => t.Divisions).First(d => d.SideId == side);
    }

    // --- Who can ----------------------------------------------------------------------------------------------------------------------------------------

    // ((CAS loadouts count as strike loadouts for front support) A separate test: base strikes keep their rule.)
    public static void CasCountsOnAFrontAndNotOnABase()
    {
        foreach (string loadout in new[] { "Strike", "StrikeHeavy", "LandAttack", "CAS", "CASLongRange" })
            Assert.True(BaseStrikes.FrontLoadout(loadout), $"{loadout} goes on a front");
        foreach (string loadout in new[] { "AirToAir", "AntiShip", "", null })
            Assert.True(!BaseStrikes.FrontLoadout(loadout), $"{loadout ?? "null"} doesn't");
        Assert.True(BaseStrikes.StrikeLoadout("StrikeHeavy") && BaseStrikes.StrikeLoadout("LandAttack") && !BaseStrikes.StrikeLoadout("CAS"), "a strike on a base takes no CAS loadout, as it never did");
    }

    public static void AssignmentRules()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Assert.True(sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea).Contains("No air support order"), "no order, no squadron");
            AdmiraltyOrder order = Underway(sim);
            Assert.True(sim.Supports.Assign(wing, Bomber, "AirToAir", 4, "Buff 1", Korea).Contains("no strike loadout"), "air-to-air loadout refused");
            Assert.True(sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 0, "Buff 1", Korea) != null, "none to assign");
            Assert.True(sim.Supports.Assign(wing, Bomber, "CAS", 4, "Buff 1", Korea) == null, "CAS goes");
            FrontSupport fs = sim.State.FrontSupports.Single();
            Assert.True(fs.OrderId == order.Id && fs.FrontId == Korea && fs.Count == 4 && fs.SquadronId == wing.Id && fs.BaseId == Tsuiki && fs.NextLaunch == sim.State.Now.AddMinutes(60), "the assignment");
            Assert.True(sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea) == FrontSupports.Busy, "once");
            string held = null;
            Assert.True(sim.Air.Prepare(wing, Bomber, "StrikeHeavy", 1, "Other", false, out held) == null && held == FrontSupports.Busy, "nothing else while assigned: " + held);
        });
    }

    // ((1.0.1 frontSupport: front support holds only the aircraft it flies) 12 bombers, 4 on Korea: the other 8 arm for
    // anything (asked for 12, 8 armed), none past them (Busy); the front's sortie still flies its 4; while it flies nothing is held back.
    public static void OnlyTheAircraftItFliesAreHeld()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim, 12);
            sim.State.StockOf(Tsuiki).Add(BombStock, 500);
            AdmiraltyOrder order = Underway(sim);
            FrontSupport fs = Put(sim, wing, 4);
            Assert.True(FrontSupports.Reserved(sim.State, fs) == 4 && sim.Supports.Free(wing, Bomber) == 8, $"4 held, 8 free ({sim.Supports.Free(wing, Bomber)})");
            Assert.True(sim.Supports.OnFrontLine(fs, sim.Supports.Free(wing, Bomber)) == "4 on front support: Korea · 8 free", sim.Supports.OnFrontLine(fs, 8));
            Assert.True(sim.Supports.HeldText(fs) == "4 stay for the Korea front and launch by themselves; Recall below frees them.", sim.Supports.HeldText(fs));
            PendingFlight other = sim.Air.Prepare(wing, Bomber, "StrikeHeavy", 12, "Other", false, out string refused);
            Assert.True(other != null && other.Airframes.Count == 8, $"the free 8 arm: {refused} {other?.Airframes.Count}");
            Assert.True(sim.Supports.Free(wing, Bomber) == 0 && sim.Air.Prepare(wing, Bomber, "StrikeHeavy", 1, "More", false, out refused) == null && refused == FrontSupports.Busy, "none past them: " + refused);
            Assert.True(sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 2", Korea) == FrontSupports.Busy, "one assignment a squadron");
            Flight sortie = ToTheFront(sim);
            Assert.True(sortie.Airframes.Count + order.AirLost.Values.Sum() == 4 && FrontSupports.Reserved(sim.State, fs) == 0,
                        $"its 4 fly ({sortie.Airframes.Count}, {order.AirLost.Values.Sum()} to ground fire); nothing held while they do");

            // ((2c, S2) Back home, its own aircraft in maintenance count as held: nothing more of the ready ones is (the free 8 stood down,
            // all 8 free); once they are ready again, its count held again.)
            sim.Air.Cancel(other);
            List<int> flew = sortie.Airframes.Select(a => a.Id).ToList();
            for (int i = 0; i < 600 && (sim.State.Flights.Contains(sortie) || fs.FlightId != 0); i++)
                Run(sim, 1 / 60.0, 1);
            List<Airframe> resting = wing.Airframes.Where(a => flew.Contains(a.Id) && a.Status == AirframeStatus.Maintenance).ToList();
            Assert.True(fs.FlightId == 0 && fs.PendingId == 0 && resting.Count > 0 && resting.Count == sortie.Airframes.Count, $"(home, its {resting.Count} in maintenance)");
            Assert.True(FrontSupports.Reserved(sim.State, fs) == Math.Max(0, 4 - resting.Count) && sim.Supports.Free(wing, Bomber) == 8 - Math.Max(0, 4 - resting.Count),
                        $"turning round: {FrontSupports.Reserved(sim.State, fs)} held, {sim.Supports.Free(wing, Bomber)} free");
            DateTime ready = resting.Max(a => a.Until);
            Run(sim, Math.Max(0.1, (ready - sim.State.Now).TotalHours + 0.1), 5);
            Assert.True(fs.PendingId != 0 || FrontSupports.Reserved(sim.State, fs) == 4, $"ready again: its 4 held ({FrontSupports.Reserved(sim.State, fs)})");
        });
    }

    public static void ItMustReachThereAndBack()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim, baseId: "misawa");
            Underway(sim);
            double nm = sim.Supports.Line(Korea).Min(c => GeoPoint.DistanceNm(c.Centre, sim.State.Position(sim.State.Base("misawa"))));
            double range = sim.Catalog.Aircraft(Bomber).RangeNm(sim.Catalog.Aircraft(Bomber).Loadout("StrikeHeavy"));
            string refused = sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea);
            Assert.True((nm > AirOpsList.Radius(range)) == (refused != null), $"{nm:0} nm against a radius of {AirOpsList.Radius(range):0}: {refused}");
            Assert.True(FrontSupports.Reaches(100, 1200) && FrontSupports.Reaches(552, 1200) && !FrontSupports.Reaches(553, 1200), "the radius AIR OPS shows");
        });
    }

    public static void InCareerOnlyHisOwnCommand()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            CareerOn(sim, "misawa");
            Assert.True(sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea) == "Outside your command.", "not his squadron");
            CareerOn(sim, Tsuiki);
            Assert.True(Career.CommandsSquadron(sim.State, wing), "(his field's)");
            Assert.True(sim.Supports.Refused(wing, Bomber, "StrikeHeavy") == null, "his own");
        });
    }

    // --- A whole order -----------------------------------------------------------------------------------------------------------------------------------

    // Three days of real flights from a real field; bombs from no stock; jet fuel from the base; the day's message; the squadron back to normal; the order paid.
    public static void AWholeOrderThroughRealFlights()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            BaseStock stock = sim.State.StockOf(Tsuiki);
            int renown = sim.State.RenownOf(Blue);
            int bombs = Bombs(sim);
            double fuel = stock.JetFuelT;
            FrontSupport fs = Put(sim, wing);
            DateTime first = fs.NextLaunch;
            var launched = new List<DateTime>();
            var ids = new HashSet<int>();
            Run(sim, 75, 2, () =>
            {
                foreach (Flight f in sim.State.Flights.Where(x => x.FrontSupportId != 0 && ids.Add(x.Id)))
                    launched.Add(sim.State.Now);
            });
            Assert.True(launched.Count == 3, $"three sorties ({launched.Count})");
            Assert.True(Math.Abs((launched[0] - first).TotalMinutes) <= 4, $"off at its hour ({launched[0]}, {first})");
            Assert.True(Math.Abs((launched[1] - launched[0]).TotalHours - 24) < 0.1 && Math.Abs((launched[2] - launched[1]).TotalHours - 24) < 0.1, "a day apart");
            Assert.True(order.Status == OrderStatus.Completed && order.Progress == 3 && order.AirDays.Count == 3, $"done after three days ({order.Status}, {order.Progress})");
            Assert.True(sim.State.RenownOf(Blue) > renown, "paid");
            Assert.True(Told(sim, "Air support reached the Korea front: 1 of 3 days flown.") && Told(sim, "Air support reached the Korea front: 2 of 3 days flown.") && Told(sim, "Air support reached the Korea front: 3 of 3 days flown."), "the day's message");
            Assert.True(sim.State.FrontSupports.Count == 0 && sim.Supports.Holding(wing, Bomber) == null, "the squadron back to normal");
            Assert.True(Bombs(sim) == bombs, $"no bombs from the stock or into it ({Bombs(sim)}, {bombs})");
            Assert.True(stock.JetFuelT < fuel, "a day costs jet fuel");
            Assert.True(sim.State.Outcomes.Any(o => o.Why != null && o.Why.Contains("Aircraft reached the front on 3 days")), "its paper");
        });
    }

    // A second squadron of another type, `n` ready at the same field: the real 18th TFW's F-15Cs brought there.
    private static Squadron Second(CampaignSim sim, int n = 4, string baseId = Tsuiki)
    {
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        eagles.BaseId = baseId;
        eagles.Airframes.Clear();
        for (int i = 0; i < n; i++)
            eagles.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Fighter, Status = AirframeStatus.Ready });
        return eagles;
    }

    // Two squadrons flying for real, each from its own launch: their aircraft add up, the day counts once, the land fight feels the eight.
    public static void TwoSquadronsCountOneDay()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim, 4), eagles = Second(sim, 4);
            AdmiraltyOrder order = Underway(sim);
            DivisionState red = DivisionOf(sim, Red);
            double was = sim.Fronts.Battle.SupplyFactorOf(red);
            Put(sim, wing, 4);
            string refused = sim.Supports.Assign(eagles, Fighter, "StrikeHeavy", 4, "Eagle 1", Korea);
            Assert.True(refused == null, refused);
            DateTime end = sim.State.Now.AddHours(8);
            while (sim.State.Flights.Count(f => f.Mission?.Kind == MissionKind.FrontSupport && f.Mission.HoldSince != null) < 2 && sim.State.Now < end)
            {
                sim.Advance(sim.State.Now.AddMinutes(1));
                sim.State.PendingEngagement = null;
            }
            Assert.True(sim.State.Flights.Count(f => f.Mission?.Kind == MissionKind.FrontSupport && f.Mission.HoldSince != null) == 2, "(both over the front)");
            Assert.True(sim.Fronts.Effects.AircraftOver(Red, Korea) == 8 && order.AirMost == 8, $"4 + 4 ({sim.Fronts.Effects.AircraftOver(Red, Korea)}, {order.AirMost})");
            Assert.True(order.Progress == 1 && order.AirDays.Count == 1, "a day counts once, however many arrive");
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), was * 0.7 * 0.9, was * 0.7 * 1.1, "the enemy at -30 %");
        });
    }

    // (The row is what flies, not the assignment.) Recalled and put back inside the 24 hours they are the same aircraft: their new arrival takes the place of their last.
    public static void PutBackOnTheFrontTheyCountOnce()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim, 4);
            AdmiraltyOrder order = Underway(sim);
            DivisionState red = DivisionOf(sim, Red);
            double was = sim.Fronts.Battle.SupplyFactorOf(red);
            FrontSupport first = Put(sim, wing);
            ToTheFront(sim);
            Assert.True(sim.Fronts.Effects.AircraftOver(Red, Korea) == 4, "(four there)");
            DateTime arrived = sim.State.Now;
            sim.Supports.Recall(first);
            Run(sim, 6, 2);
            Assert.True(sim.State.Flights.All(f => f.FrontSupportId == 0) && wing.Airframes.All(a => a.Status == AirframeStatus.Ready), "(home, re-armed)");
            int again = wing.Airframes.Count;
            Put(sim, wing, again);
            ToTheFront(sim);
            Assert.True(sim.State.Now < arrived.AddHours(FrontSupports.EffectHours), "(inside the first arrival's 24 hours)");
            int over = sim.Fronts.Effects.AircraftOver(Red, Korea);
            Assert.True(over == again && over <= 4, $"the same aircraft once ({over} of {again})");
            Assert.True(sim.State.Fronts.Effects.Count(e => e.Kind == FrontEffects.Air && e.SideId == Red) == 1, "one row for them");
            Assert.True(order.AirMost <= 4, $"the paper's most ({order.AirMost})");
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), was * FrontEffects.AirFactor(over) * 0.9, was * FrontEffects.AirFactor(over) * 1.1, "the enemy no lower for it");
        });
    }

    public static void ACarrierPutBackCountsOnce()
    {
        var (sim, group, hull, type, loadout) = CarrierWar();
        Underway(sim);
        Assert.True(sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea) == null, "(assigned)");
        ToTheFront(sim);
        Assert.True(sim.Fronts.Effects.AircraftOver(Red, Korea) == 2, "(two there)");
        sim.Supports.Recall(sim.State.FrontSupports.Single());
        Run(sim, 0.5, 1);
        Assert.True(sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 2", Korea) == null, "(put back)");
        ToTheFront(sim);
        Assert.True(sim.Fronts.Effects.AircraftOver(Red, Korea) == 2 && sim.State.Fronts.Effects.Count(e => e.Kind == FrontEffects.Air && e.SideId == Red) == 1, $"her type once ({sim.Fronts.Effects.AircraftOver(Red, Korea)})");
    }

    // The key names what flies: a squadron and its type, a carrier and her type.
    public static void TheEffectsKeyIsWhatFlies()
    {
        Assert.True(FrontEffects.AirKey(Korea, 7, 0, Bomber) != FrontEffects.AirKey(Korea, 8, 0, Bomber), "by squadron");
        Assert.True(FrontEffects.AirKey(Korea, 7, 0, Bomber) != FrontEffects.AirKey(Korea, 7, 0, Fighter), "by type");
        Assert.True(FrontEffects.AirKey(Korea, 0, 7, Bomber) != FrontEffects.AirKey(Korea, 7, 0, Bomber), "a hull is no squadron of the same number");
        Assert.True(FrontEffects.AirKey(Korea, 7, 0, Bomber) != FrontEffects.AirKey("hokkaido", 7, 0, Bomber), "by front");
    }

    // --- Nothing else while assigned: no battle either ------------------------------------------------------------------------------------------------------

    // (Its Ready aircraft sent into a battle would miss the next launch.) A contact in reach of its field offers the type on the front to neither the contact screen nor the briefing; the squadron's other type stays free, and all of it once recalled.
    public static void AHeldSquadronIsOfferedToNoBattle()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Fighter, Status = AirframeStatus.Ready });
            Underway(sim);
            var contact = new Engagement { Point = GeoPoint.Offset(sim.State.Position(sim.State.Base(Tsuiki)), 90, 80), PlayerSideId = Blue, EnemySideId = Red };
            bool Offered(string type) => sim.Battles.AirfieldsInReach(contact, Blue).Any(f => f.Squadron == wing && f.UnitIni == type);
            Assert.True(Offered(Bomber) && Offered(Fighter), "(free, it is offered)");
            FrontSupport fs = Put(sim, wing);
            Assert.True(!Offered(Bomber), "on the front: not offered");
            Assert.True(Offered(Fighter), "its other type is free");
            sim.Supports.Recall(fs);
            Assert.True(Offered(Bomber), "recalled, it is free again");
        });
    }

    // Nor preset for the defence of its own base, the player's screen or the garrison's.
    public static void AHeldSquadronIsNotPresetForItsBasesDefence()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Fighter, Status = AirframeStatus.Ready });
            sim.State.StockOf(Tsuiki).Add(SupplyClasses.Key(SupplyClass.AirToAir), 500);
            Underway(sim);
            var hold = new Engagement { Point = sim.State.Position(sim.State.Base(Tsuiki)), PlayerSideId = Blue, EnemySideId = Red, Landing = new Landing { BaseId = Tsuiki, Approach = true } };
            bool Preset(string type) => sim.Battles.DefenceSorties(hold, Blue).Any(s => s.Squadron == wing && s.UnitIni == type);
            Assert.True(Preset(Bomber) && Preset(Fighter), "(free, both go)");
            FrontSupport fs = Put(sim, wing);
            Assert.True(!Preset(Bomber), "on the front: not preset");
            Assert.True(Preset(Fighter), "its other type goes");
            sim.Supports.Recall(fs);
            Assert.True(Preset(Bomber), "recalled, it goes again");
        });
    }

    // A missed day fails nothing; three no longer possible fails at the deadline, not before.
    public static void AMissedDayAndTheDeadline()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            Put(sim, wing);
            Run(sim, 30, 5);
            Assert.True(order.Status == OrderStatus.Active && order.Progress >= 1, "first day flown");
            sim.State.StockOf(Tsuiki).JetFuelT = 0;
            Run(sim, 70, 10);
            Assert.True(order.Status == OrderStatus.Active && order.Progress < 3, "no fuel, days missed, not failed yet");
            Run(sim, 30, 10);
            Assert.True(order.Status == OrderStatus.Failed, $"failed at its deadline ({order.Status})");
            Assert.True(sim.State.Outcomes.Any(o => o.Why != null && o.Why.Contains("Time ran out") && o.Why.Contains("aircraft at the front on")), "its paper");
            Assert.True(sim.State.FrontSupports.Count == 0, "the squadron back to normal");
        });
    }

    // --- The effect ------------------------------------------------------------------------------------------------------------------------------------------

    public static void ProRataAndAddingUpToEight()
    {
        InWar(sim =>
        {
            Assert.InRange(FrontEffects.AirFactor(8), 0.7 - 1e-9, 0.7 + 1e-9, "8: -30 %");
            Assert.InRange(FrontEffects.AirFactor(4), 0.85 - 1e-9, 0.85 + 1e-9, "4: -15 %");
            Assert.InRange(FrontEffects.AirFactor(12), 0.7 - 1e-9, 0.7 + 1e-9, "more adds nothing");
            DivisionState red = DivisionOf(sim, Red);
            DivisionState blue = DivisionOf(sim, Blue);
            double was = sim.Fronts.Battle.SupplyFactorOf(red), ours = sim.Fronts.Battle.SupplyFactorOf(blue);
            DateTime until = sim.State.Now.AddHours(24);
            sim.Fronts.Effects.OverFront("korea:1", Red, Korea, 4, until);
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), was * 0.85 - 1e-9, was * 0.85 + 1e-9, "four");
            sim.Fronts.Effects.OverFront("korea:2", Red, Korea, 4, until);
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), was * 0.7 - 1e-9, was * 0.7 + 1e-9, "squadrons add up");
            sim.Fronts.Effects.OverFront("korea:3", Red, Korea, 4, until);
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), was * 0.7 - 1e-9, was * 0.7 + 1e-9, "to eight, no more");
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(blue), ours - 1e-9, ours + 1e-9, "ours untouched");
            sim.Fronts.Effects.OverFront("korea:1", Red, Korea, 2, until.AddHours(1));
            Assert.True(sim.Fronts.Effects.AircraftOver(Red, Korea) == 10, "the same squadron's next arrival replaces its last");
            sim.Fronts.Effects.Refill(until.AddHours(2));
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), was - 1e-9, was + 1e-9, "over after its 24 hours");
        });
    }

    // Real aircraft reaching the front weaken the enemy there in the land fight for a day, from arrival.
    public static void ArrivalWeakensTheLandFight()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            DivisionState red = DivisionOf(sim, Red);
            double was = sim.Fronts.Battle.SupplyFactorOf(red);
            Flight flight = ToTheFront(sim);
            int n = sim.Fronts.Effects.AircraftOver(Red, Korea);
            Assert.True(n >= 3 && n <= 4, $"its aircraft count ({n})");
            FrontEffect row = sim.State.Fronts.Effects.Single(e => e.Kind == FrontEffects.Air);
            Assert.True(row.FrontId == Korea && row.SideId == Red && row.Until == sim.State.Fronts.Effects[0].Until && row.Until <= sim.State.Now.AddHours(24), "for 24 hours from arrival");
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), was * FrontEffects.AirFactor(n) * 0.9, was * FrontEffects.AirFactor(n) * 1.1, "in the fight");
            Assert.True(flight.Mission?.Kind == MissionKind.FrontSupport && flight.Mission.HoldSince != null, "over it, bombing");
        });
    }

    // --- Ground fire -----------------------------------------------------------------------------------------------------------------------------------------

    private static int FiredOn(CampaignSim sim)
    {
        Squadron wing = Based(sim, 4);
        Underway(sim);
        FrontSupport fs = Put(sim, wing);
        var flight = new Flight { Id = 4242, Name = "Many", SideId = Blue, UnitIni = Bomber, LoadoutName = "StrikeHeavy", Position = fs.Point, SpeedKnots = 400, FuelNm = 1000, MaxFuelNm = 1000, FrontSupportId = fs.Id };
        for (int i = 0; i < 2000; i++)
            flight.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Airborne });
        sim.State.Flights.Add(flight);
        sim.Supports.Reached(flight);
        return 2000 - flight.Airframes.Count;
    }

    public static void GroundFireIsAboutOneInTwentyFiveAndSeeded()
    {
        int a = 0, b = 0;
        InWar(sim => a = FiredOn(sim));
        InWar(sim => b = FiredOn(sim));
        Assert.True(a == b, $"deterministic ({a}, {b})");
        Assert.InRange(a, 2000 * 0.025, 2000 * 0.055, "about 1 in 25");
    }

    // --- Interception ----------------------------------------------------------------------------------------------------------------------------------------

    public static void FightersCanMeetItShipsDoNot()
    {
        InWar(sim =>
        {
            sim.State.Definition.fogOfWar = false;
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            var flight = new Flight { Id = sim.State.NextId(), Name = "Buff 1", SideId = Blue, Nation = "US", SquadronId = wing.Id, UnitIni = Bomber, LoadoutName = "StrikeHeavy", Position = new GeoPoint(36.5, 130.5), SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200, FrontSupportId = fs.Id };
            flight.Airframes.Add(wing.Airframes[0]);
            flight.Airframes[0].Status = AirframeStatus.Airborne;
            flight.Weapons["bomb"] = 12;
            flight.Route.Add(new RoutePoint { Point = fs.Point, IsWaypoint = true });
            sim.State.Flights.Add(flight);
            TaskForce ships = sim.State.TaskForces.First(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0);
            ships.PortId = null;
            ships.Position = GeoPoint.Offset(flight.Position, 90, 10);
            flight.Mission = null;
            Assert.True(sim.Battles.Detect()?.Contacts.Contains(flight) == true, "(no mission: ships meet it)");
            sim.State.PendingEngagement = null;
            flight.Mission = new GroupMission { Kind = MissionKind.FrontSupport, FrontId = Korea, Point = fs.Point };
            Assert.True(sim.Battles.Detect() == null, "on front support ships don't stop it");
            Squadron red = sim.State.Squadrons.First(s => s.SideId == Red && s.Airframes.Any(a => a.Status == AirframeStatus.Ready));
            var fighters = new Flight { Id = sim.State.NextId(), Name = "Flanker", SideId = Red, Nation = "Soviet", SquadronId = red.Id, UnitIni = red.Airframes[0].UnitIni, LoadoutName = "AirToAir", Position = GeoPoint.Offset(flight.Position, 90, 10), SpeedKnots = 500, FuelNm = 900, MaxFuelNm = 900 };
            fighters.Airframes.Add(red.Airframes.First(a => a.Status == AirframeStatus.Ready));
            fighters.Airframes[0].Status = AirframeStatus.Airborne;
            fighters.Weapons["aam"] = 4;
            fighters.Route.Add(new RoutePoint { Point = flight.Position, IsWaypoint = true });
            sim.State.Flights.Add(fighters);
            Engagement contact = sim.Battles.Detect();
            Assert.True(contact?.Contacts.Contains(fighters) == true && contact.Contacts.Contains(flight), "enemy fighters can intercept");
        });
    }

    // --- Recall, RTB -----------------------------------------------------------------------------------------------------------------------------------------

    public static void RecallStopsTheNextLaunchAndBringsTheFlightHome()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            int bombs = Bombs(sim);
            FrontSupport fs = Put(sim, wing);
            Out(sim);
            Flight flight = Sortie(sim);
            Assert.True(flight?.Mission?.Kind == MissionKind.FrontSupport, "(flight out)");
            sim.Supports.Recall(fs);
            Assert.True(sim.State.FrontSupports.Count == 0 && flight.Returning && flight.Mission == null, "off the front, the flight comes home");
            Assert.True(sim.Supports.Holding(wing, Bomber) == null, "the squadron free");
            var flown = new HashSet<int> { flight.Id };
            int launches = 0;
            Run(sim, 30, 5, () => launches += sim.State.Flights.Count(f => f.FrontSupportId != 0 && flown.Add(f.Id)) + sim.State.PendingFlights.Count(p => p.FrontSupportId != 0));
            Assert.True(launches == 0, $"no more launches, none armed ({launches})");
            Assert.True(!sim.State.Flights.Contains(flight) && wing.Airframes.All(a => a.Status != AirframeStatus.Airborne), "the flight landed");
            Assert.True(Bombs(sim) == bombs, $"its bombs not put into the stock ({Bombs(sim)}, {bombs})");
        });
    }

    public static void RecallWhileArmingStandsItDown()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            double fuel = sim.State.StockOf(Tsuiki).JetFuelT;
            Run(sim, 0.6, 1);
            Assert.True(fs.PendingId != 0 && sim.State.StockOf(Tsuiki).JetFuelT < fuel, "(arming, its fuel drawn)");
            sim.Supports.Recall(fs);
            Assert.True(sim.State.PendingFlights.Count(p => p.FrontSupportId != 0) == 0 && Math.Abs(sim.State.StockOf(Tsuiki).JetFuelT - fuel) < 1e-6 && wing.Airframes.All(a => a.Status == AirframeStatus.Ready), "stood down, its fuel back");
        });
    }

    public static void RtbBringsOneFlightHomeAndKeepsTheSquadronOnTheFront()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            int bombs = Bombs(sim);
            FrontSupport fs = Put(sim, wing);
            Out(sim);
            Flight flight = Sortie(sim);
            Assert.True(flight.Weapons.Values.Sum() > 0, "(its bombs aboard, none dropped)");
            sim.Orders.ReturnToBase(flight);
            Assert.True(flight.Returning && sim.State.FrontSupports.Contains(fs), "that flight home, the squadron stays");
            Run(sim, 6, 2);
            Assert.True(Sortie(sim) == null && order.Progress == 0, "home, the day not counted");
            Assert.True(Bombs(sim) == bombs, $"its bombs were never the base's ({Bombs(sim)}, {bombs})");
            Run(sim, 24, 2);
            Assert.True(order.Progress == 1 && order.AirDays.Count == 1 && sim.State.FrontSupports.Contains(fs) && Told(sim, "1 of 3 days flown"), $"off again the next day, and that day counts ({order.Progress})");
        });
    }

    // (Flying home with its squadron still on the front, flown or sent by RTB, there is nothing to order but Recall: no line offering a tanker its list doesn't have.
    // Off the front, recalled, it is any flight going home: its list is the tankers' (OrdersMenu), the line stays, as for any other.)
    public static void NoTankerLineOverASortieOfASquadronOnTheFront()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            Flight flight = Out(sim);
            sim.Orders.ReturnToBase(flight);
            Assert.True(flight.Returning && sim.Supports.Of(flight) == fs, "(RTB, the squadron on the front)");
            string step = sim.Supports.GoingHomeStep(flight);
            Assert.True(step == null, step);
        });
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            Flight flight = ToTheFront(sim);
            Run(sim, FrontSupports.StayMinutes / 60 + 0.1, 1);
            Assert.True(flight.Returning && flight.ReturnReason == "front support flown" && sim.Supports.Of(flight) == fs, "(flown, the squadron on the front)");
            string step = sim.Supports.GoingHomeStep(flight);
            Assert.True(step == null, step);
            sim.Supports.Recall(fs);
            step = sim.Supports.GoingHomeStep(flight);
            Assert.True(sim.Supports.Of(flight) == null && step == "Going home (front support flown): a tanker can still be sent to it.", step);
        });
        InWar(sim =>
        {
            var other = new Flight { Id = sim.State.NextId(), Name = "Other", SideId = Blue, Returning = true, ReturnReason = "bingo fuel" };
            string step = sim.Supports.GoingHomeStep(other);
            Assert.True(step == "Going home (bingo fuel): a tanker can still be sent to it.", step);
        });
    }

    public static void NoCourseNoOtherMissionWhileAssigned()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            Out(sim);
            Flight flight = Sortie(sim);
            Assert.True(sim.Missions.Course(flight, new GeoPoint(30, 130), append: false) == FrontSupports.Busy, "no plain course");
            Assert.True(sim.Missions.FlightRefused(flight) == FrontSupports.Busy, "no other mission");
        });
    }

    // (A waypoint dragged is a course too: the flight stays on its mission and the day counts.)
    public static void NoWaypointDraggedWhileAssigned()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            Put(sim, wing);
            Flight flight = Out(sim);
            RoutePoint square = flight.Route.First(p => p.IsWaypoint);
            GeoPoint to = square.Point, off = new GeoPoint(33, 135);
            Assert.True(sim.Orders.MoveWaypoint(flight, square, off) == FrontSupports.Busy, "the square refused");
            Assert.True(sim.Orders.MoveWaypoint(flight, 0, off) == FrontSupports.Busy, "by its number too");
            Assert.True(flight.Mission?.Kind == MissionKind.FrontSupport && flight.Route.Contains(square) && GeoPoint.DistanceNm(square.Point, to) < 1e-6, "on its mission, its course as it was");
            ToTheFront(sim);
            Assert.True(order.Progress == 1 && Told(sim, "1 of 3 days flown"), $"and it gets there ({order.Progress})");
        });
    }

    // (Sent home, by Recall or RTB, a sortie stays sent home: no course, no waypoint dragged, no other mission, no strike with bombs that came from no stock. After a load too.)
    public static void SentHomeItCanOnlyGoHome()
    {
        foreach (bool recall in new[] { true, false })
            InWar(sim =>
            {
                Squadron wing = Based(sim);
                Underway(sim);
                int bombs = Bombs(sim);
                FrontSupport fs = Put(sim, wing);
                Flight flight = Out(sim);
                if (recall)
                    sim.Supports.Recall(fs);
                else
                    sim.Orders.ReturnToBase(flight);
                Assert.True(flight.Returning && flight.Mission == null && sim.State.FrontSupports.Contains(fs) != recall, "(sent home)");
                sim = Reloaded(sim);
                flight = Sortie(sim);
                GeoPoint home = sim.State.Position(sim.State.Base(Tsuiki)), away = new GeoPoint(30, 130);
                string no = FrontSupports.CourseRefused(flight);
                Assert.True(no == $"{flight.Name} is coming home from front support: it takes no other course.", no);
                Assert.True(sim.Missions.Course(flight, away, append: false) == no && sim.Missions.Course(flight, away, append: true) == no, "no right-click");
                RoutePoint square = flight.Route.Last();
                Assert.True(sim.Orders.MoveWaypoint(flight, square, away) == no && sim.Orders.MoveWaypoint(flight, 0, away) == no, "no waypoint dragged");
                Assert.True(flight.Returning && flight.Mission == null && GeoPoint.DistanceNm(flight.Route.Last().Point, home) < 1, "still coming home");
                Assert.True(sim.Missions.FlightRefused(flight) != null && sim.Missions.StrikeBase(flight, sim.State.Base("kadena")) != null && flight.Mission == null, "no strike with its bombs");
                Run(sim, 6, 2);
                Assert.True(!sim.State.Flights.Any(f => f.Id == flight.Id) && Bombs(sim) == bombs, $"landed, its bombs never the base's ({Bombs(sim)}, {bombs})");
            });
    }

    // (Where G10 meets what landed beside it: the flight panel's Land at keeps to RTB and Recall, and an unarmed enemy aircraft doesn't stop a sortie, as it doesn't a strike.)
    public static void ASortieTakesNoLandAtAndPassesTheUnarmed()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            Flight flight = Out(sim);
            Assert.True(new FlightDetails(sim).LandAtRefused(flight) == FrontSupports.Busy, $"Land at refused: {new FlightDetails(sim).LandAtRefused(flight)}");
            var bear = new Flight { Id = sim.State.NextId(), Name = "Bear 1", SideId = "red", Nation = "Soviet", UnitIni = "wp_tu-142", LoadoutName = "ASW", Position = flight.Position, SpeedKnots = 300, FuelNm = 3000, MaxFuelNm = 3000 };
            Assert.True(sim.Battles.PassesUnarmed(flight, bear), "the sortie passes the patrol aircraft");
        });
    }

    // (A daily sortie counts for the day it launched: an arrival drifting over midnight doesn't put two on one date.)
    public static void AnArrivalOverMidnightIsItsLaunchsDay()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            FrontSupport fs = Put(sim, wing);
            DateTime first = sim.State.Now.Date.AddHours(23).AddMinutes(50);
            fs.NextLaunch = first;
            Run(sim, (first.AddMinutes(-60) - sim.State.Now).TotalHours, 30);
            Out(sim, 2);
            Flight flight = ToTheFront(sim);
            Assert.True(sim.State.Now.Date > first.Date && order.Progress == 1 && order.AirDays.Single() == first.Date, $"off at 23:50, there after midnight, its launch's day ({sim.State.Now}, {order.AirDays.Single()})");
            Assert.True(sim.Supports.Verdict(flight).Verdict == "Today has counted", sim.Supports.Verdict(flight).Verdict);
            Run(sim, 6, 2);
            Assert.True(Sortie(sim) == null, "(home)");
            DateTime arrived = order.AirDays.Single().AddDays(1);
            Run(sim, (first.AddDays(1).AddMinutes(-60) - sim.State.Now).TotalHours, 30);
            flight = Out(sim, 2);
            flight.Position = GeoPoint.Offset(flight.Mission.Point, 0, 2);
            ToTheFront(sim, 0.1);
            Assert.True(sim.State.Now.Date == arrived && order.Progress == 2 && order.AirDays.Contains(arrived), $"the next one there before the next midnight: a day of its own ({sim.State.Now}, {order.Progress})");
        });
    }

    // (A strike's reach doesn't rest on aircraft that are on a front.)
    public static void AHeldSquadronIsNoStrikesReach()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            sim.State.StockOf(Tsuiki).Add(BombStock, 500);
            GeoPoint at = GeoPoint.Offset(sim.State.Position(sim.State.Base(Tsuiki)), 90, 100);
            int Reach() => sim.Strikes.ReachOf(at, Blue, t => false, q => q == wing).Aircraft;
            Assert.True(Reach() == 4, $"(free, it counts: {Reach()})");
            FrontSupport fs = Put(sim, wing);
            Assert.True(Reach() == 0, $"on a front, none of it ({Reach()})");
            sim.Supports.Recall(fs);
            Assert.True(Reach() == 4, $"recalled, it counts again ({Reach()})");
        });
    }

    // (A front under a running order gone quiet, within reach, reads quiet, not too far.)
    public static void AFrontGoneQuietUnderItsOrderIsNotTooFar()
    {
        InWar(sim =>
        {
            Based(sim);
            Underway(sim);
            GeoPoint from = sim.State.Position(sim.State.Base(Tsuiki));
            string Row() => sim.Supports.Choices(Blue, from, 2000, 450, 4).Single(r => r.FrontId == Korea).Order;
            Assert.True(Row() == "Air support, 5 days left", Row());
            sim.State.Fronts.Divisions.RemoveAll(d => d.SideId == Blue);
            sim.Fronts.Battle.Prepare();
            Assert.True(Row() == "Quiet", Row());
        });
    }

    public static void ADesignationIsTheNamesFirstWord()
    {
        Assert.True(FrontSupports.Designation("F-4EJ Phantom II") == "F-4EJ", FrontSupports.Designation("F-4EJ Phantom II"));
        Assert.True(FrontSupports.Designation("Sea Harrier FRS.1") == "Sea Harrier FRS.1" && FrontSupports.Designation("F-1") == "F-1", "no designation first: the whole name");
    }

    // (One line a launch: "airborne from", not its mission's too.)
    public static void ALaunchIsToldOnce()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            Flight flight = Out(sim);
            Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith(flight.Name) && m.Text.Contains("Korea front") && m.Level == MessageLevel.Routine) == 1, "one line");
        });
    }

    // --- Hazards ---------------------------------------------------------------------------------------------------------------------------------------------

    public static void ItsBaseFalls()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            Out(sim);
            Flight flight = Sortie(sim);
            sim.State.BaseOwner[Tsuiki] = Red;
            Run(sim, 0.1, 1);
            Assert.True(sim.State.FrontSupports.Count == 0 && Told(sim, "is lost"), "off the front, told");
            Assert.True(flight.Returning && flight.LandingBaseId != Tsuiki, "the flight comes home to another field");
        });
    }

    public static void ItsRunwayIsOut()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            FrontSupport fs = Put(sim, wing);
            sim.State.RunwayDamagedUntil[Tsuiki] = sim.State.Now.AddHours(10);
            double fuel = sim.State.StockOf(Tsuiki).JetFuelT;
            Run(sim, 2, 2);
            Assert.True(Sortie(sim) == null && fs.Trouble != null && fs.Trouble.StartsWith("Runway out") && Told(sim, "no launch for the Korea front today") && sim.State.StockOf(Tsuiki).JetFuelT == fuel, $"no launch, said why ({fs.Trouble})");
            Run(sim, 23, 2);
            Assert.True(fs.Trouble == null, "the trouble over");
            ToTheFront(sim);
            Assert.True(order.Progress == 1, $"the next day it flies, and the day counts ({order.Progress})");
        });
    }

    public static void ItsRunwayGoesOutWhileArming()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            double fuel = sim.State.StockOf(Tsuiki).JetFuelT;
            Run(sim, 0.6, 1);
            Assert.True(fs.PendingId != 0, "(arming)");
            sim.State.RunwayDamagedUntil[Tsuiki] = sim.State.Now.AddHours(10);
            Run(sim, 1, 1);
            Assert.True(fs.PendingId == 0 && Sortie(sim) == null && fs.Trouble != null && sim.State.PendingFlights.All(p => p.FrontSupportId == 0) && Math.Abs(sim.State.StockOf(Tsuiki).JetFuelT - fuel) < 1e-6, "stood down, its fuel back");
        });
    }

    public static void OutOfJetFuelSaysWhy()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            sim.State.StockOf(Tsuiki).JetFuelT = 0;
            Run(sim, 2, 2);
            Assert.True(Sortie(sim) == null && fs.Trouble != null && fs.Trouble.Contains("aviation fuel"), $"said why ({fs.Trouble})");
        });
    }

    public static void TheFrontIsWonOrGoesQuiet()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            Put(sim, wing);
            Out(sim);
            Flight flight = Sortie(sim);
            foreach (LandCell cell in sim.Fronts.Map.Cells)
                if (sim.Fronts.OwnerOf(cell) == Blue)
                    sim.Fronts.SetOwner(cell, Red);
            sim.State.Fronts.Divisions.RemoveAll(d => d.SideId == Blue);
            sim.Fronts.Battle.Prepare();
            Run(sim, 0.5, 5);
            Assert.True(order.Status == OrderStatus.Cancelled, $"withdrawn, at no cost ({order.Status})");
            Assert.True(sim.State.FrontSupports.Count == 0 && flight.Returning, "the squadron back to normal, the flight home");
        });
    }

    public static void TheSquadronIsMovedOrLost()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            wing.BaseId = "misawa";
            Run(sim, 0.1, 1);
            Assert.True(sim.State.FrontSupports.Count == 0 && Told(sim, "moved"), "rebased: off the front");
        });
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            wing.Airframes.Clear();
            Run(sim, 0.1, 1);
            Assert.True(sim.State.FrontSupports.Count == 0 && Told(sim, "left"), "lost: off the front");
        });
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            Put(sim, wing);
            sim.State.Squadrons.Remove(wing);
            Run(sim, 0.1, 1);
            Assert.True(sim.State.FrontSupports.Count == 0 && Told(sim, "gone"), "gone: off the front");
        });
    }

    public static void FewerThanAFlight()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim, 4);
            Underway(sim);
            FrontSupport fs = Put(sim, wing, 4);
            wing.Airframes.RemoveRange(1, 3);
            Flight flight = ToTheFront(sim);
            Assert.True(sim.Fronts.Effects.AircraftOver(Red, Korea) == 1, "the one left flies and counts");
            Assert.True(flight.FrontSupportId != 0 && flight.Airframes.Count == 1, $"a flight of one ({flight.Airframes.Count})");
            Assert.True(sim.Supports.Line(fs).Contains("this 1 gives enemy −4 %"), sim.Supports.Line(fs));
        });
    }

    // (The front's count is what is left of them, as the squadron's own line says, not what was put on it.)
    public static void LossesShowInTheFrontsCount()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            wing.Airframes.RemoveAt(0);
            Assert.True(sim.Supports.HeadOf(new[] { fs }) == "1 squadron here · Korea 3 of 8: enemy −11 %", sim.Supports.HeadOf(new[] { fs }));
            FrontChoice row = sim.Supports.Choices(Blue, sim.State.Position(sim.State.Base(Tsuiki)), 2000, 450, 0).Single(r => r.FrontId == Korea);
            Assert.True(row.OnIt == "3 of 8", row.OnIt);
        });
    }

    public static void InAnotherSquadronFoldedItFollows()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            var into = new Squadron { Id = sim.State.NextId(), Name = "Other", SideId = Blue, BaseId = Tsuiki };
            into.Airframes.AddRange(wing.Airframes);
            sim.State.Squadrons.Add(into);
            wing.Airframes.Clear();
            DateTime until = sim.State.Now.AddHours(24);
            sim.Fronts.Effects.OverFront(FrontEffects.AirKey(Korea, wing.Id, 0, Bomber), Red, Korea, 4, until);
            SquadronRule.Fold(sim.State, wing, into);
            Assert.True(fs.SquadronId == into.Id, "the assignment goes with its aircraft");
            sim.Fronts.Effects.OverFront(FrontEffects.AirKey(Korea, into.Id, 0, Bomber), Red, Korea, 3, until);
            Assert.True(sim.Fronts.Effects.AircraftOver(Red, Korea) == 3, $"their last arrival too: the next replaces it ({sim.Fronts.Effects.AircraftOver(Red, Korea)})");
        });
    }

    // --- Carriers (the real catalogue's decks) ---------------------------------------------------------------------------------------------------------------

    private static (CampaignSim Sim, TaskForce Group, Hull Hull, string Type, string Loadout) CarrierWar()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.warPlan = new List<WarPlanEntry>();
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
        sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextSiteLook = DateTime.MaxValue;
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == Blue && t.Ships.Any(s => CarrierAir.IsCarrier(catalog, catalog.Ship(s.UnitIni), s)) && sim.Deck.Carriers(t).Any(h => sim.Deck.Wing(h).Any(w => w.Flies && CarrierAir.Loadouts(catalog, w.Type, catalog.Ship(h.UnitIni)).Any(sim.Supports.Usable))));
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.PortId = null;
        group.LeavingPortUntil = default;
        group.DestinationPortId = null;
        group.Route.Clear();
        group.Position = new GeoPoint(36.6, 131.9);
        Hull hull = sim.Deck.Carriers(group).First(h => sim.Deck.Wing(h).Any(w => w.Flies && CarrierAir.Loadouts(catalog, w.Type, catalog.Ship(h.UnitIni)).Any(sim.Supports.Usable)));
        CarrierAir.DeckType wing = sim.Deck.Wing(hull).First(w => w.Flies && w.Launchable >= 2 && CarrierAir.Loadouts(catalog, w.Type, catalog.Ship(hull.UnitIni)).Any(sim.Supports.Usable));
        LoadoutSpec loadout = CarrierAir.Loadouts(catalog, wing.Type, catalog.Ship(hull.UnitIni)).First(sim.Supports.Usable);
        return (sim, group, hull, wing.Type, loadout.Name);
    }

    // (What a phase asks as it begins: none she can launch this minute, her whole wing in its cooldown, and the front is still within her aircraft's reach; sailed off beyond their radius, it isn't.)
    public static void ACarrierWithNothingToLaunchCouldStillReachAFront()
    {
        var (sim, group, hull, _, _) = CarrierWar();
        bool Ours(TaskForce t) => t == group;
        foreach (CarrierAir.DeckType w in sim.Deck.Wing(hull).Where(w => w.Flies && w.Launchable > 0).ToList())
            hull.Recovering.Add(new DeckRecovery { Type = w.Type, Count = w.Launchable, Until = sim.State.Now.AddHours(3) });
        foreach (Hull other in sim.Deck.Carriers(group).Where(h => h != hull))
            foreach (CarrierAir.DeckType w in sim.Deck.Wing(other).Where(w => w.Flies && w.Launchable > 0).ToList())
                other.Recovering.Add(new DeckRecovery { Type = w.Type, Count = w.Launchable, Until = sim.State.Now.AddHours(3) });
        Assert.True(sim.Supports.ReachOf(Korea, Blue, Ours, q => false).Aircraft == 0, "(none she can launch now)");
        Assert.True(sim.Supports.CouldReach(Korea, Blue, Ours, q => false), "her aircraft could still be there");
        group.Position = new GeoPoint(13, 145);
        Assert.True(!sim.Supports.CouldReach(Korea, Blue, Ours, q => false), "too far off for any of them");
    }

    // (Her magazine brought down to half, as a full one takes nothing back (CarrierWings.Return stops at full) and would hide a load given back.) What it holds, points and stores, as words to compare.
    private static Func<string> HalfMagazine(CampaignSim sim, Hull hull)
    {
        ShipSpec spec = sim.Catalog.Ship(hull.UnitIni);
        DeckMagazine full = CarrierWings.Capacity(spec, hull);
        Assert.True(full != null && full.Points > 0, "(a magazine she counts)");
        CarrierWing wing = CarrierWings.WingOf(spec, hull);
        wing.Points = full.Points / 2;
        foreach (string store in full.Stores.Keys)
            wing.Stores[store] = full.Stores[store] / 2;
        return () => $"{CarrierWings.PointsOf(spec, hull):0.###} " + string.Join(",", full.Stores.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => CarrierWings.StoreOf(spec, hull, k)));
    }

    public static void ACarrierFliesFromHerDeckAndHerMagazineIsSpared()
    {
        var (sim, group, hull, type, loadout) = CarrierWar();
        AdmiraltyOrder order = Underway(sim);
        Func<string> magazine = HalfMagazine(sim, hull);
        string before = magazine();
        string refused = sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea);
        Assert.True(refused == null, refused);
        // ((1.0.1 frontSupport) Only the 2 it flies are held: more than the rest refused.)
        int free = sim.Deck.Launchable(hull, type) - 2;
        Assert.True(sim.Supports.Free(hull, type) == free, $"{sim.Supports.Free(hull, type)} free of {free}");
        Assert.True(sim.Deck.Prepare(hull, type, loadout, free + 1, "Other", false, out string held) == null && (free == 0 ? held == FrontSupports.Busy : held.Contains("free of her front support")),
                    "nothing past the rest off her deck while assigned: " + held);
        int full = sim.Deck.Launchable(hull, type);
        Flight flight = ToTheFront(sim);
        Assert.True(flight.CarrierHullId == hull.Id && !flight.HoldsOverCarrier && order.Progress == 1 && flight.Weapons.Count > 0, "off her deck, to the front");
        Assert.True(magazine() == before, $"armed from no magazine ({magazine()}, {before})");
        // ((2c, S2) Back aboard and cooling down: those held already, the rest of its 2 held of her launchable ones.)
        FrontSupport fs = sim.State.FrontSupports.Single();
        for (int i = 0; i < 600 && sim.State.Flights.Contains(flight); i++)
            Run(sim, 1 / 60.0, 1);
        Run(sim, 2 / 60.0, 1);
        Assert.True(fs.FlightId == 0 && fs.RestCount > 0 && fs.RestUntil > sim.State.Now && FrontSupports.Reserved(sim.State, hull, type) == Math.Max(0, 2 - fs.RestCount),
                    $"aboard, {fs.RestCount} cooling until {fs.RestUntil:HH:mm}: {FrontSupports.Reserved(sim.State, hull, type)} held");
        Run(sim, 6, 2);
        int lost = order.AirLost.Values.Sum();
        Assert.True(sim.State.Flights.All(f => f.FrontSupportId == 0) && sim.Deck.Launchable(hull, type) == full - lost, $"home, aboard ({sim.Deck.Launchable(hull, type)}, {full}, {lost})");
        Assert.True(magazine() == before, $"her magazine as it was ({magazine()}, {before})");
    }

    // (RTB lands it aboard with every bomb still on it: they came from no magazine and go into none. Recalled, the same.)
    public static void ACarrierSortieSentHomeGivesHerMagazineNothing()
    {
        foreach (bool recall in new[] { false, true })
        {
            var (sim, group, hull, type, loadout) = CarrierWar();
            Underway(sim);
            Func<string> magazine = HalfMagazine(sim, hull);
            string before = magazine();
            Assert.True(sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea) == null, "(assigned)");
            Flight flight = Out(sim);
            Assert.True(flight.CarrierHullId == hull.Id && flight.Weapons.Values.Sum() > 0, "(off her deck, its load aboard)");
            if (recall)
                sim.Supports.Recall(sim.State.FrontSupports.Single());
            else
                sim.Orders.ReturnToBase(flight);
            Assert.True(flight.Returning, "(sent home)");
            Run(sim, 3, 1);
            Assert.True(!sim.State.Flights.Contains(flight), "(landed aboard)");
            Assert.True(magazine() == before, $"nothing into her magazine ({magazine()}, {before})");
        }
    }

    // (In port, or ordered there, she would be taken off again at the next step: refused here, with the reason.)
    public static void ACarrierInPortOrBoundForItIsRefused()
    {
        var (sim, group, hull, type, loadout) = CarrierWar();
        Underway(sim);
        string port = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == Blue && b.kind != BaseKind.AirBase).id;
        group.DestinationPortId = port;
        string bound = sim.Supports.Refused(hull, group, type, loadout);
        Assert.True(bound == $"{hull.Name} is ordered into port.", bound);
        group.DestinationPortId = null;
        group.PortId = port;
        string inPort = sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea);
        Assert.True(inPort == $"{hull.Name} is in port." && sim.State.FrontSupports.Count == 0, inPort);
    }

    // (Her deck cycle full: that is why, not "no aircraft ready".)
    public static void AFullDeckCycleSaysSo()
    {
        var (sim, group, hull, type, loadout) = CarrierWar();
        Underway(sim);
        Assert.True(sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea) == null, "(assigned)");
        FrontSupport fs = sim.State.FrontSupports.Single();
        hull.Launches.Add(new DeckLaunch { At = fs.NextLaunch, Count = CarrierAir.CycleOf(hull) });
        Run(sim, 1.5, 1);
        Assert.True(Sortie(sim) == null && fs.PendingId == 0 && fs.Trouble != null && fs.Trouble.Contains("deck can launch 0 more"), $"said why ({fs.Trouble})");
    }

    public static void ACarrierSailingOutOfRangeDropsOut()
    {
        var (sim, group, hull, type, loadout) = CarrierWar();
        Underway(sim);
        Assert.True(sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea) == null, "(assigned)");
        group.Position = new GeoPoint(20, 150);
        Run(sim, 0.4, 2);
        Assert.True(sim.State.FrontSupports.Count == 0 && Told(sim, "out of range"), "out of range: a message");
    }

    public static void ItsCarrierIsSunk()
    {
        var (sim, group, hull, type, loadout) = CarrierWar();
        Underway(sim);
        Assert.True(sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea) == null, "(assigned)");
        Out(sim);
        Assert.True(Sortie(sim) != null, "(flight out)");
        group.Ships.Remove(hull);
        sim.Deck.LoseFlights(hull);
        Run(sim, 0.1, 1);
        Assert.True(sim.State.FrontSupports.Count == 0 && Told(sim, "lost") && Sortie(sim) == null, "she is gone, the assignment and her flights with her");
    }

    // --- Save, load, large steps ------------------------------------------------------------------------------------------------------------------------------

    private static CampaignSim Reloaded(CampaignSim sim)
    {
        CampaignDefinition definition = sim.State.Definition;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "front support" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.AI.Memory(Red).NextPlan = again.AI.Memory(Red).NextReact = DateTime.MaxValue;
        again.State.NextAdmiraltyOrder = again.State.NextOperation = again.State.NextSiteLook = DateTime.MaxValue;
        return again;
    }

    public static void SavedBetweenLaunchesAndMidFlight()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            Put(sim, wing);
            CampaignSim between = Reloaded(sim);
            Assert.True(between.State.FrontSupports.Single().NextLaunch == sim.State.FrontSupports.Single().NextLaunch, "between launches");
            Out(between);
            Flight out1 = Sortie(between);
            Assert.True(out1?.Mission?.Kind == MissionKind.FrontSupport && out1.FrontSupportId != 0, "launched after a load");
            CampaignSim mid = Reloaded(between);
            Flight after = Sortie(mid);
            Assert.True(after != null && after.Mission.Kind == MissionKind.FrontSupport && after.Mission.FrontId == Korea && mid.State.FrontSupports.Single().FlightId == after.Id, "the flight out, after a load");
            ToTheFront(mid);
            AdmiraltyOrder back = mid.State.AdmiraltyOrders.Single(o => o.Id == order.Id);
            Assert.True(back.Progress == 1 && back.AirDays.Count == 1 && mid.Fronts.Effects.AircraftOver(Red, Korea) > 0, "arrives and counts");
            CampaignSim over = Reloaded(mid);
            Assert.True(over.Fronts.Effects.AircraftOver(Red, Korea) > 0 && over.State.Fronts.Effects.Any(e => e.Kind == FrontEffects.Air && e.Aircraft > 0), "the effect saved");
            Assert.True(Sortie(over).Mission.HoldSince != null, "over the front, after a load");
            Run(over, 5, 2);
            Assert.True(Sortie(over) == null, "and home");
        });
    }

    public static void AnOlderSaveHasNone()
    {
        InWar(sim =>
        {
            CampaignDefinition definition = sim.State.Definition;
            string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "older" });
            CampaignState older = CampaignSave.Read(System.Text.RegularExpressions.Regex.Replace(json, "\"FrontSupports\":\\[\\],?", ""), definition, out _, out string refused);
            Assert.True(older != null && older.FrontSupports.Count == 0, $"none ({refused})");
        });
    }

    public static void LargeStepsMissNothing()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            Put(sim, wing);
            Run(sim, 75, 45);
            Assert.True(order.Status == OrderStatus.Completed && order.Progress == 3, $"three days flown in steps of 45 minutes ({order.Status}, {order.Progress})");
        });
    }

    public static void AHugeStepSkipsNoDay()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport fs = Put(sim, wing);
            DateTime first = fs.NextLaunch;
            Run(sim, 50, 60 * 25);
            Assert.True(fs.NextLaunch > sim.State.Now && fs.NextLaunch <= sim.State.Now.AddDays(1), $"the next launch is ahead, within the day ({fs.NextLaunch}, {sim.State.Now})");
            Assert.True((fs.NextLaunch - first).Ticks % TimeSpan.TicksPerDay == 0, "still at its fixed hour");
            Assert.True(sim.State.PendingFlights.Count(p => p.FrontSupportId != 0) + sim.State.Flights.Count(f => f.FrontSupportId != 0) <= 1, "one sortie at most, none piled up");
        });
    }

    // --- Offers, the words ---------------------------------------------------------------------------------------------------------------------------------

    public static void OfferedAsAFrontTargetAndOneAtATime()
    {
        InWar(sim =>
        {
            Based(sim);
            sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.AtSea);
            AdmiraltyOrder air = null;
            for (int i = 0; i < 6 && air == null; i++)
            {
                sim.State.NextAdmiraltyOrder = sim.State.NextSiteLook = sim.State.Now;
                sim.Admiralty.OfferFrontTarget(Blue);
                AdmiraltyOrder offered = sim.State.AdmiraltyOrders.LastOrDefault(o => o.Status == OrderStatus.Offered);
                if (offered?.IsAirSupport == true)
                    air = offered;
                else if (offered != null)
                    offered.Status = OrderStatus.Declined;
            }
            Assert.True(air != null, "offered in the front targets' turn");
            Assert.True(air.Required == 3 && air.DurationHours == 120 && air.RewardRenown == 80 && air.RewardPoints == 100 && air.PenaltyRenown == 15 && air.Title == "Air support on the Korea front", $"as G7's targets ({air.RewardRenown}, {air.RewardPoints})");
            Assert.True(air.Area.Lat != 0 && air.AreaNm > 0 && air.AreaEastNm >= air.AreaNm && air.SiteHolder == Red && air.SiteFrontId == Korea, "its mark on the line");
            int before = sim.State.AdmiraltyOrders.Count;
            sim.State.NextAdmiraltyOrder = sim.State.NextSiteLook = sim.State.Now;
            sim.Admiralty.OfferFrontTarget(Blue);
            Assert.True(sim.State.AdmiraltyOrders.Count == before, "one land target open at a time");
        });
    }

    public static void NotOfferedOutOfReach()
    {
        InWar(sim =>
        {
            foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == Blue))
                squadron.Airframes.Clear();
            AdmiraltyOrder order = sim.Admiralty.AirSupportOrder(Korea, Blue);
            Assert.True(order != null && !sim.Admiralty.Fits(order), "nothing reaches it");
        });
    }

    public static void ThePaperAndTheCareerFigures()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            order.AirDays.AddRange(new[] { new DateTime(1985, 6, 9), new DateTime(1985, 6, 10), new DateTime(1985, 6, 11) });
            order.Progress = 3;
            order.AirMost = 8;
            order.AirLost[Bomber] = 1;
            Assert.True(order.Title == "Air support on the Korea front" && sim.Admiralty.ProgressOf(order) == "3 of 3 days flown", sim.Admiralty.ProgressOf(order));
            Run(sim, 0.2, 5);
            OrderOutcome paper = sim.State.Outcomes.Last();
            Assert.True(paper.Why == "Aircraft reached the front on 3 days: 9, 10 and 11 Jun. While 8 flew, the enemy's attack and defence there were 30 % lower.", paper.Why);
            Assert.True(paper.ResultNote == $"Lost: 1 {sim.Catalog.DisplayName(Bomber)} to ground fire.", paper.ResultNote);
        });
    }

    // (No ships in it: the briefing's harbour line reads as a strike's, whichever voice the order drew.)
    public static void TheBriefingsHarbourLineIsAStrikes()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
            int id = order.Id;
            bool said = false;
            for (order.Id = id; order.Id < id + 12; order.Id++)
            {
                string[] lines = OrderBriefing.Of(sim, order).Sections.SelectMany(s => s.Lines).ToArray();
                Assert.True(!lines.Any(l => l.StartsWith("Nearest harbour")), string.Join(" | ", lines));
                said |= lines.Any(l => l.StartsWith("Replenishment: "));
            }
            Assert.True(said, "(the line is there)");
        });
    }

    // An air base's post can't refuse: the order is issued under way at once.
    private static AdmiraltyOrder Issued(CampaignSim sim)
    {
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(order?.Status == OrderStatus.Active, $"(under way at once: {order?.Status})");
        return order;
    }

    // Runs on; what the step that ended the order did to the side's renown (the war's own battles move it over days, the step is the order's).
    private static int RenownAtItsEnd(CampaignSim sim, AdmiraltyOrder order, double hours, double stepMinutes, Action each = null)
    {
        int last = sim.State.RenownOf(Blue), paid = 0;
        bool ended = false;
        Run(sim, hours, stepMinutes, () =>
        {
            each?.Invoke();
            int now = sim.State.RenownOf(Blue);
            if (!ended && order.Status != OrderStatus.Active)
            {
                ended = true;
                paid = now - last;
            }
            last = now;
        });
        return paid;
    }

    // A real order in Career, through real flights: his own squadron's three days pay +10 promotion points and no renown; days missed to its deadline cost 10. The service record says so.
    public static void InCareerARealOrderPaysAndCosts()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            CareerOn(sim, Tsuiki);
            AdmiraltyOrder order = Issued(sim);
            Put(sim, wing);
            int renown = RenownAtItsEnd(sim, order, 75, 5);
            Assert.True(order.Status == OrderStatus.Completed && order.Progress == 3, $"three days flown ({order.Status}, {order.Progress})");
            Assert.True(sim.State.Service.Events.Count(e => e.Kind == "order" && e.Points == Admiralty.OrderPoints && e.Text == "Order carried out: Air support on the Korea front") == 1, "+10, on his record");
            Assert.True(renown == 0, $"no renown in Career ({renown})");
        });
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            CareerOn(sim, Tsuiki);
            AdmiraltyOrder order = Issued(sim);
            Put(sim, wing);
            int renown = RenownAtItsEnd(sim, order, 125, 10, () => sim.State.StockOf(Tsuiki).JetFuelT = 0);
            Assert.True(order.Status == OrderStatus.Failed && order.Progress == 0, $"no fuel, no day flown ({order.Status}, {order.Progress})");
            Assert.True(sim.State.Service.Events.Count(e => e.Kind == "order" && e.Points == -Admiralty.OrderPoints && e.Text == "Order failed: Air support on the Korea front") == 1, "-10, on his record");
            Assert.True(renown == 0, $"no renown in Career ({renown})");
        });
    }

    // (A field's squadrons on two fronts: the section's head names both.)
    public static void TheHeadNamesEveryFrontOfTheField()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            Underway(sim);
            FrontSupport korea = Put(sim, wing);
            for (int i = 0; i < 4; i++)
                wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Fighter, Status = AirframeStatus.Ready });
            Assert.True(sim.Supports.HeadOf(new[] { korea }) == "1 squadron here · Korea 4 of 8: enemy −15 %", sim.Supports.HeadOf(new[] { korea }));
            LandFronts.FrontKey other = sim.Fronts.Keys.First(k => k.Id != Korea);
            var there = new FrontSupport { Id = sim.State.NextId(), OrderId = korea.OrderId, FrontId = other.Id, SquadronId = wing.Id, BaseId = Tsuiki, UnitIni = Fighter, LoadoutName = "StrikeHeavy", Count = 4 };
            sim.State.FrontSupports.Add(there);
            string head = sim.Supports.HeadOf(new[] { korea, there });
            Assert.True(head == $"2 squadrons here · Korea 4 of 8: enemy −15 % · {other.Name} 4 of 8: enemy −15 %", head);
        });
    }

    public static void ACallsignsStem()
    {
        Assert.True(Callsigns.Stem("Viper 1") == "Viper" && Callsigns.Stem("Flight 101") == "Flight", Callsigns.Stem("Viper 1"));
        Assert.True(Callsigns.Stem("Viper") == "Viper" && Callsigns.Stem("Two Words") == "Two Words" && Callsigns.Stem("F-15") == "F-15", Callsigns.Stem("Two Words"));
    }

    // Ordered into port her flights are called home at once (CarrierAir.PortOrdered), however far off: she comes off the front, told so.
    public static void ACarrierOrderedIntoPortDropsOut()
    {
        var (sim, group, hull, type, loadout) = CarrierWar();
        Underway(sim);
        Assert.True(sim.Supports.Assign(hull, group, type, loadout, 2, "Corsair 1", Korea) == null, "(assigned)");
        group.DestinationPortId = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == Blue && b.kind != BaseKind.AirBase).id;
        Run(sim, 0.1, 1);
        Assert.True(sim.State.FrontSupports.Count == 0 && Told(sim, "is ordered into port"), "off the front, in words true at any distance");
    }

    public static void FactorsAndWordsOnTheWay()
    {
        InWar(sim =>
        {
            Squadron wing = Based(sim);
            AdmiraltyOrder order = Underway(sim);
            FrontSupport fs = Put(sim, wing);
            Assert.True(sim.Supports.Line(fs).StartsWith("Korea · 0 of 3 days flown · these 4 would give enemy −15 % · at home, off again"), sim.Supports.Line(fs));
            Out(sim);
            Assert.True(sim.Supports.Line(fs).Contains("flight out, over the front in"), sim.Supports.Line(fs));
            Flight flight = Sortie(sim);
            Assert.True(sim.Supports.Verdict(flight).Verdict == "Today will count once it reaches the front", sim.Supports.Verdict(flight).Verdict);
            Assert.True(MissionNames.Of(sim, flight) == "Front support, Korea" && sim.Supports.NowLine(flight) == "Front support, Korea", MissionNames.Of(sim, flight));
            ToTheFront(sim);
            flight = Sortie(sim);
            Assert.True(sim.Supports.NowLine(flight) == "Front support, over the Korea front" && sim.Supports.Verdict(flight).Verdict == "Today has counted", sim.Supports.NowLine(flight));
            Assert.True(sim.Supports.Line(fs).Contains("over the front") && sim.Supports.Line(fs).Contains("give enemy") && !sim.Supports.Line(fs).Contains("would give"), sim.Supports.Line(fs));
            Assert.True(sim.Supports.OrderLine(order).StartsWith("1 of 3 days flown · "), sim.Supports.OrderLine(order));
        });
    }
}
