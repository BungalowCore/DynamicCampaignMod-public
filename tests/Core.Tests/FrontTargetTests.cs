using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G10, stage A) The front effect table, the blockaded coast and the three front targets on the real campaigns under the new rules: each offered, finished
// and its effect measured in the land fight; the fog; no stacking; the save and a load's first hour; Career; what it costs.
internal static class FrontTargetTests
{
    private const string Blue = "blue", Red = "red";
    private static readonly string[] Everywhere = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial" };

    private static LoadoutSpec[] Loads(string unitIni) => unitIni.Contains("b-52") || unitIni.Contains("tu-16")
        ? new[]
        {
            new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 },
            new LoadoutSpec { Name = "LandAttack", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["tlam"] = 12 }, FuelKg = 20000 },
        }
        : new LoadoutSpec[0];

    private static NavGrid _nav;

    private static CampaignSim New(bool sams = false, Action<CampaignDefinition> edit = null)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.warPlan = new List<WarPlanEntry>();
        if (!sams)
            definition.ground.airDefence.Clear();
        edit?.Invoke(definition);
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
        return sim;
    }

    private static void InWar(Action<CampaignSim> test, bool sams = false, Action<CampaignDefinition> edit = null, bool loads = true)
    {
        FixedCatalog.ExtraLoadouts = loads ? Loads : (Func<string, LoadoutSpec[]>)null;
        try
        {
            test(New(sams, edit));
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    private static Squadron Wing(CampaignSim sim) => sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");

    // Bombers at Tsuiki with what to arm them: Korea in reach.
    private static void Reach(CampaignSim sim)
    {
        Squadron wing = Wing(sim);
        wing.BaseId = "tsuiki";
        BaseStock stock = sim.State.StockOf("tsuiki");
        foreach (string weapon in new[] { "bomb", "tlam" })
            foreach (var supply in SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { [weapon] = 1 }))
                stock.Add(supply.Key, 500);
        stock.JetFuelT += 5000;
    }

    // The next front target offered, on a watch whose turn it is.
    private static AdmiraltyOrder Watch(CampaignSim sim)
    {
        sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.AtSea);
        sim.State.NextIntelWatch = sim.State.Now;
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextSiteLook = sim.State.Now;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.State.StrikeOfferTurn = 3;
        sim.Admiralty.Update(0);
        return sim.State.AdmiraltyOrders.LastOrDefault(o => o.IsFrontTarget && o.Status == OrderStatus.Offered);
    }

    private static AdmiraltyOrder Underway(CampaignSim sim, LandTargetKind kind, Func<LandSitePlace, bool> pick = null)
    {
        LandSitePlace site = sim.Admiralty.SitesFor(Blue, kind).First(pick ?? (s => true));
        AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, site, "chip", "why");
        if (order.Status == OrderStatus.Offered)
            Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
        Assert.True(order.Status == OrderStatus.Active, "(under way)");
        return order;
    }

    // A B-52 `nm` off a place with so many bombs aboard, not yet sent.
    private static Flight Over(CampaignSim sim, GeoPoint at, int bombs, Squadron squadron = null, double nm = 3)
    {
        squadron ??= Wing(sim);
        Airframe airframe = squadron.Airframes.FirstOrDefault(a => a.Status == AirframeStatus.Ready) ?? new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_b-52g", Status = AirframeStatus.Ready };
        if (!squadron.Airframes.Contains(airframe))
            squadron.Airframes.Add(airframe);
        airframe.Status = AirframeStatus.Airborne;
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Buff {sim.State.Flights.Count + 1}", SideId = squadron.SideId, Nation = "US", SquadronId = squadron.Id, UnitIni = airframe.UnitIni,
            LoadoutName = "StrikeHeavy", Position = GeoPoint.Offset(at, 90, nm), SpeedKnots = 450, FuelNm = 9000, MaxFuelNm = 9000,
        };
        flight.Airframes.Add(airframe);
        flight.Weapons["bomb"] = bombs;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Strike(CampaignSim sim, AdmiraltyOrder order, int bombs, Squadron squadron = null)
    {
        string refused = sim.Missions.StrikeSite(Over(sim, order.Area, bombs, squadron), order.Id);
        Assert.True(refused == null, refused);
    }

    private static string StrikeRail(CampaignSim sim, AdmiraltyOrder order, int bombs, Squadron squadron = null) => sim.Strikes.StrikeRail(Over(sim, order.Area, bombs, squadron), order.SiteRailId);

    private static TaskForce Shooter(CampaignSim sim, GeoPoint at, int each, double nm = 300)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == Blue && t.Convoy == null && t.Ships.Count > 0);
        group.PortId = null;
        group.DestinationPortId = null;
        group.Position = GeoPoint.Offset(at, 180, nm);
        group.Route.Clear();
        foreach (Hull ship in group.Ships)
            ship.Ammo["tlam"] = each;
        return group;
    }

    private static void Land(CampaignSim sim)
    {
        foreach (Salvo salvo in sim.State.Salvos.ToList())
            sim.Strikes.Arrive(salvo);
    }

    private static void NoFighting(CampaignSim sim)
    {
        foreach (LandCell cell in sim.Fronts.Map.Cells)
            if (sim.Fronts.OwnerOf(cell) == Blue)
                sim.Fronts.SetOwner(cell, Red);
        sim.State.Fronts.Divisions.RemoveAll(d => d.SideId == Blue);
        sim.Fronts.Battle.Prepare();
    }

    private static string Text(Briefing paper) => string.Join(" ", paper.Sections.SelectMany(s => s.Lines));

    private static DivisionState DivisionOf(CampaignSim sim, string side)
    {
        sim.Fronts.Battle.Prepare();
        return sim.Fronts.Battle.Theatres.Where(t => t.Key.Id == "korea").SelectMany(t => t.Divisions).First(d => d.SideId == side);
    }

    // A blockade of a port, finished on the next look.
    private static AdmiraltyOrder Blockaded(CampaignSim sim, string portId, string side = Blue)
    {
        var order = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = side, Kind = OrderKind.Blockade, Title = $"Blockade {sim.State.Base(portId).name}", BaseId = portId, Area = sim.State.Position(sim.State.Base(portId)), AreaNm = 50, Required = 24, Progress = 24,
            DurationHours = 96, RewardPoints = 60, RewardRenown = 45, Status = OrderStatus.Active, Offered = sim.State.Now, Issued = sim.State.Now, Deadline = sim.State.Now.AddHours(96),
        };
        sim.State.AdmiraltyOrders.Add(order);
        sim.Admiralty.Update(0);
        return order;
    }

    // --- The table -----------------------------------------------------------------------------------------------------------------------

    // A multiplier reaches the fight's three readers, for that side only and only on its cells, and ends.
    public static void AnEffectWeakensAttackDefenceAndPower()
    {
        InWar(sim =>
        {
            DivisionState red = DivisionOf(sim, Red), blue = DivisionOf(sim, Blue), other = sim.Fronts.Battle.Theatres.First(t => t.Key.Id == "korea").Divisions.First(d => d.SideId == Red && d.CellId != red.CellId);
            LandCell cell = sim.Fronts.Map.Cell(red.CellId), blueCell = sim.Fronts.Map.Cell(blue.CellId);
            double factor = sim.Fronts.Battle.SupplyFactorOf(red), attack = sim.Fronts.Battle.AttackOf(red, blueCell), defence = sim.Fronts.Battle.DefenceOf(red, cell), power = sim.Fronts.Battle.PowerOf(red), otherFactor = sim.Fronts.Battle.SupplyFactorOf(other);
            double blueDefence = sim.Fronts.Battle.DefenceOf(blue, blueCell);
            sim.Fronts.Effects.OnCells(FrontEffects.Coast, "x", Red, "korea", new[] { cell, blueCell }, 0.7, sim.State.Now.AddDays(3));
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.True(sim.Fronts.Effects.Any, "(running)");
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(red), factor * 0.7 - 1e-9, factor * 0.7 + 1e-9, "the factor");
            Assert.InRange(sim.Fronts.Battle.AttackOf(red, blueCell), attack * 0.7 - 1e-9, attack * 0.7 + 1e-9, "attack");
            Assert.InRange(sim.Fronts.Battle.DefenceOf(red, cell), defence * 0.7 - 1e-9, defence * 0.7 + 1e-9, "defence");
            Assert.InRange(sim.Fronts.Battle.PowerOf(red), power * 0.7 - 1e-9, power * 0.7 + 1e-9, "power");
            Assert.True(sim.Fronts.Battle.SupplyFactorOf(other) == otherFactor, "a division on another cell is untouched");
            Assert.True(sim.Fronts.Battle.DefenceOf(blue, blueCell) == blueDefence, "the other side is untouched, even on the cells named");
            sim.Fronts.Effects.Refill(sim.State.Now.AddDays(3));
            Assert.True(!sim.Fronts.Effects.Any && sim.State.Fronts.Effects.Count == 0 && sim.Fronts.Battle.SupplyFactorOf(red) == factor, "over: forgotten, the division whole again");
        });
    }

    // On a whole front every cell of its key, and none outside it.
    public static void AFrontWideEffectCoversThatFrontOnly()
    {
        InWar(sim =>
        {
            sim.Fronts.Effects.OnFront("air", "korea", Red, "korea", 0.85, sim.State.Now.AddDays(1));
            sim.Fronts.Effects.Refill(sim.State.Now);
            int red = sim.Fronts.SideIndex(Red);
            Assert.True(sim.Fronts.CellsOf("korea").All(c => sim.Fronts.Effects.FactorOn(red, c.Index) == 0.85), "all of Korea");
            Assert.True(sim.Fronts.Map.Cells.Where(c => sim.Fronts.FrontOf(c) != "korea").All(c => sim.Fronts.Effects.FactorOn(red, c.Index) == 1), "nowhere else");
        });
    }

    // Of one kind the lowest counts, once; of two kinds they multiply; the same key again is renewed, to the later end, and not added.
    public static void EffectsOfOneKindDoNotStack()
    {
        InWar(sim =>
        {
            LandCell cell = sim.Fronts.Map.Cell(DivisionOf(sim, Red).CellId);
            int red = sim.Fronts.SideIndex(Red);
            FrontEffects effects = sim.Fronts.Effects;
            effects.OnCells(FrontEffects.Coast, "a", Red, "korea", new[] { cell }, 0.7, sim.State.Now.AddDays(3));
            effects.OnCells(FrontEffects.Coast, "b", Red, "korea", new[] { cell }, 0.7, sim.State.Now.AddDays(3));
            effects.Refill(sim.State.Now);
            Assert.True(effects.FactorOn(red, cell.Index) == 0.7, $"two of a kind: {effects.FactorOn(red, cell.Index)}");
            effects.OnFront("air", "korea", Red, "korea", 0.5, sim.State.Now.AddDays(3));
            effects.Refill(sim.State.Now);
            Assert.InRange(effects.FactorOn(red, cell.Index), 0.35 - 1e-9, 0.35 + 1e-9, "two kinds multiply");
            effects.OnCells(FrontEffects.Coast, "a", Red, "korea", new[] { cell }, 0.7, sim.State.Now.AddDays(1));
            Assert.True(sim.State.Fronts.Effects.Count(e => e.Key == "a") == 1 && sim.State.Fronts.Effects.Single(e => e.Key == "a").Until == sim.State.Now.AddDays(3), "the same one again: renewed, to the later end");
        });
    }

    // Weakened by the table, the enemy on Korea takes less ground in four days of the real fight. ((1.0.1 package 5) Was two days: stale
    // since 05c1c266 (24 h plus a slower recovery: attackers get no organisation back for a day after attacking), on
    // top of 9d161d39's half speed ("all half"): in its first 48 h red takes its first 2 cells on the organisation it starts with, weakened
    // or not, so the half supply shows only after. Measured: 72 h 2 against -1, 96 h 3 against -9, 120 h -5 against -15.)
    public const int EffectHours = 96;

    public static void AnEffectChangesTheFight()
    {
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            int Taken(double factor)
            {
                CampaignSim sim = New();
                int before = sim.Fronts.HeldIn("korea", Red);
                if (factor < 1)
                    sim.Fronts.Effects.OnFront("air", "korea", Red, "korea", factor, sim.State.Now.AddDays(5));
                LandCombatTests.Run(sim.State, sim.Fronts, EffectHours);
                return sim.Fronts.HeldIn("korea", Red) - before;
            }
            int plain = Taken(1), weakened = Taken(FrontEffects.HalfSupply);
            Console.WriteLine($"    Korea, {EffectHours} h: red takes {plain} cells, weakened {weakened}");
            Assert.True(weakened < plain, $"weakened {weakened}, plain {plain}");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // In the save, to the byte; a game loaded goes on with it; an older save has none.
    public static void TheEffectsRoundTripInTheSave()
    {
        InWar(sim =>
        {
            DivisionState red = DivisionOf(sim, Red);
            LandCell cell = sim.Fronts.Map.Cell(red.CellId);
            double factor = sim.Fronts.Battle.SupplyFactorOf(red);
            sim.Fronts.Effects.OnCells(FrontEffects.Coast, "chinhae", Red, "korea", new[] { cell }, 0.7, sim.State.Now.AddDays(3));
            CampaignDefinition definition = sim.State.Definition;
            var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "effects" };
            string json = CampaignSave.Write(sim.State, header);
            CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
            Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
            FrontEffect kept = loaded.Fronts.Effects.Single();
            Assert.True(kept.Kind == FrontEffects.Coast && kept.Key == "chinhae" && kept.SideId == Red && kept.Factor == 0.7 && kept.Until == sim.State.Now.AddDays(3) && kept.Cells.Single() == cell.Id, "kept");
            var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
            again.Fronts.Effects.Refill(again.State.Now);
            Assert.InRange(again.Fronts.Battle.SupplyFactorOf(loaded.Fronts.Divisions.Single(d => d.Id == red.Id)), factor * 0.7 - 1e-9, factor * 0.7 + 1e-9, "it bites after a load");
            string old = System.Text.RegularExpressions.Regex.Replace(json, "\"Effects\":\\[.*?\\}\\],?", "");
            Assert.True(old.Length < json.Length, "the field found in the save");
            CampaignState older = CampaignSave.Read(old, definition, out _, out refused);
            Assert.True(older != null && older.Fronts.Effects.Count == 0, $"an older save: none ({refused})");
        });
    }

    // The empty check first: nothing running, no table; and laying out a coast and a whole front costs next to nothing an hour.
    public static void AnEffectsHourlyCostIsSmall()
    {
        var (sim, _) = LandOutcomeTests.Fresh("atlantic_1972_hold_the_gap", fixedCatalog: true);
        FrontEffects effects = sim.Fronts.Effects;
        effects.Refill(sim.State.Now);
        Assert.True(!effects.Any, "nothing running, no table");
        List<LandCell> coast = sim.Fronts.Map.Cells.Where(c => c.Coast && c.Ports.Length > 0).Take(200).ToList();
        effects.OnCells(FrontEffects.Coast, "a", "blue", "central_front", coast, 0.7, sim.State.Now.AddDays(3));
        effects.OnFront("air", "central_front", "blue", "central_front", 0.7, sim.State.Now.AddDays(3));
        var times = new List<double>();
        for (int i = 0; i < 21; i++)
        {
            var one = System.Diagnostics.Stopwatch.StartNew();
            effects.Refill(sim.State.Now);
            times.Add(one.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Console.WriteLine($"    Hold the Gap: a coast and a front laid out over {sim.Fronts.Map.Cells.Count} cells, median {times[10]:0.000} ms, worst {times[^1]:0.000}");
        Assert.True(times[10] < 2, $"{times[10]:0.000} ms an hour");
    }

    // --- The blockaded coast -----------------------------------------------------------------------------------------------------------------

    public static void ABlockadeWeakensTheCoastItServes()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Blockaded(sim, "chinhae");
            Assert.True(order.Status == OrderStatus.Completed && order.CoastCut, $"{order.Status}");
            FrontEffect effect = sim.State.Fronts.Effects.Single();
            Assert.True(effect.Kind == FrontEffects.Coast && effect.Key == "chinhae" && effect.SideId == Red && effect.FrontId == "korea" && effect.Factor == FrontEffects.HalfSupply && effect.Until == sim.State.Now.AddDays(3), $"{effect.Kind} {effect.FrontId} {effect.Factor} {effect.Until}");
            Assert.InRange(effect.Factor, 0.7 - 1e-9, 0.7 + 1e-9, "half-supply strength");
            var served = new HashSet<string>(sim.Fronts.Map.Cells.Where(c => c.Coast && c.Ports.Any(p => p.BaseId == "chinhae")).Select(c => c.Id));
            Assert.True(served.Count > 0 && effect.Cells.All(served.Contains) && effect.Cells.Count == served.Count, $"{effect.Cells.Count} of {served.Count} cells");
            Assert.True(sim.Fronts.Map.Cells.Where(c => served.Contains(c.Id)).All(c => c.Ports.First(p => p.BaseId == "chinhae").DistanceNm <= LandMap.ServeNm), "150 nm along its coast");
            OrderOutcome outcome = sim.State.Outcomes.Last(o => o.OrderId == order.Id);
            string paper = Text(OutcomePaper.Of(sim.State, outcome));
            Assert.True(outcome.ResultNote == "The enemy divisions on 150 nm of that coast are at half-supply strength for 3 days." && paper.Contains(outcome.ResultNote), paper);
            string told = sim.State.Messages.Last(m => m.Text.Contains("Blockade Chinhae")).Text;
            Assert.True(told.StartsWith("Admiralty order done: Blockade Chinhae. The coast it served is at half-supply strength for 3 days."), told);
        });
    }

    // Measured in the fight: a division of his on that coast at 70 %, one inland as it was, ours as they were; gone after 3 days.
    public static void ABlockadedCoastBitesOnlyTheEnemyOnIt()
    {
        InWar(sim =>
        {
            sim.Fronts.Battle.Prepare();
            LandCell coast = sim.Fronts.Map.Cells.First(c => c.Coast && c.Ports.Any(p => p.BaseId == "chinhae") && sim.Fronts.OwnerOf(c) == Red);
            LandCell inland = sim.Fronts.Map.Cells.First(c => !c.Coast && !c.Ports.Any() && sim.Fronts.FrontOf(c) == "korea" && sim.Fronts.OwnerOf(c) == Red);
            DivisionState onCoast = sim.State.Fronts.Divisions.First(d => d.SideId == Red), far = sim.State.Fronts.Divisions.First(d => d.SideId == Red && d != onCoast), ours = DivisionOf(sim, Blue);
            onCoast.CellId = coast.Id;
            far.CellId = inland.Id;
            double coastBefore = sim.Fronts.Battle.SupplyFactorOf(onCoast), farBefore = sim.Fronts.Battle.SupplyFactorOf(far), oursBefore = sim.Fronts.Battle.SupplyFactorOf(ours);
            Blockaded(sim, "chinhae");
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Battle.SupplyFactorOf(onCoast), coastBefore * 0.7 - 1e-9, coastBefore * 0.7 + 1e-9, "on the coast");
            Assert.True(sim.Fronts.Battle.SupplyFactorOf(far) == farBefore && sim.Fronts.Battle.SupplyFactorOf(ours) == oursBefore, "inland and ours as they were");
            sim.Fronts.Effects.Refill(sim.State.Now.AddDays(3));
            Assert.True(sim.Fronts.Battle.SupplyFactorOf(onCoast) == coastBefore, "3 days, then back");
        });
    }

    // Nothing changes where it does not bite: no front being fought; the sentence and the effect both absent. Our own port, a phase, and blockading it twice at once.
    public static void ABlockadeOffNoFoughtFrontChangesNothing()
    {
        InWar(sim =>
        {
            NoFighting(sim);
            AdmiraltyOrder order = Blockaded(sim, "chinhae");
            Assert.True(order.Status == OrderStatus.Completed && !order.CoastCut && sim.State.Fronts.Effects.Count == 0, "nothing fought: no effect");
            Assert.True(sim.State.Outcomes.Last(o => o.OrderId == order.Id).ResultNote == null, "no sentence");
            Assert.True(!sim.State.Messages.Last(m => m.Text.Contains("Blockade Chinhae")).Text.Contains("half-supply"), "no sentence in the message");
        });
    }

    // (A port on a quiet front beside a fought one, its 150 nm reaching that front: not "a port on a fought front". Vladivostok is the USSR's, and Korea is the fight.)
    public static void ABlockadeOfAPortOnAQuietFrontChangesNothing()
    {
        InWar(sim =>
        {
            BaseDefinition port = sim.State.Base("vladivostok");
            GeoPoint at = sim.State.Position(port);
            string own = sim.Fronts.FrontOf(sim.Fronts.Map.NearestCell(at.Lat, at.Lon, 15));
            HashSet<string> fought = sim.Admiralty.FoughtFronts();
            List<LandCell> coast = sim.Fronts.Map.Cells.Where(c => c.Coast && c.Ports.Any(p => p.BaseId == port.id)).ToList();
            Assert.True(own != null && !fought.Contains(own) && coast.Any(c => fought.Contains(sim.Fronts.FrontOf(c))), $"(a quiet front, {own}, its coast reaching a fought one)");
            AdmiraltyOrder order = Blockaded(sim, port.id);
            Assert.True(order.Status == OrderStatus.Completed && !order.CoastCut && sim.State.Fronts.Effects.Count == 0, $"no effect: {order.Status}, {order.CoastCut}, {sim.State.Fronts.Effects.Count}");
            Assert.True(sim.State.Outcomes.Last(o => o.OrderId == order.Id).ResultNote == null, "no sentence on the paper");
            Assert.True(!sim.State.Messages.Last(m => m.Text.Contains($"Blockade {port.name}")).Text.Contains("half-supply"), "no sentence in the message");
        });
    }

    // On every campaign, every enemy port with a cell of its own: the coast is cut exactly where that port's own front is being fought.
    public static void OnlyAPortsOwnFrontDecidesItsCoast()
    {
        foreach (string folder in Everywhere)
        {
            var (sim, _) = LandOutcomeTests.Fresh(folder, fixedCatalog: true);
            string player = sim.State.PlayerSideId;
            HashSet<string> fought = sim.Admiralty.FoughtFronts();
            int cut = 0, quiet = 0;
            foreach (BaseDefinition port in sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) != player && sim.State.OwnerOf(b.id) != null).ToList())
            {
                GeoPoint at = sim.State.Position(port);
                string own = sim.Fronts.FrontOf(sim.Fronts.Map.NearestCell(at.Lat, at.Lon, 15));
                if (own == null || !sim.Fronts.Map.Cells.Any(c => c.Coast && c.Ports.Any(p => p.BaseId == port.id)))
                    continue;
                sim.State.Fronts.Effects.Clear();
                AdmiraltyOrder order = Blockaded(sim, port.id, player);
                Assert.True(order.CoastCut == fought.Contains(own) && sim.State.Fronts.Effects.Count == (order.CoastCut ? 1 : 0), $"{folder}: {port.id} on {own}: cut {order.CoastCut}, effects {sim.State.Fronts.Effects.Count}");
                if (order.CoastCut)
                    cut++;
                else
                    quiet++;
            }
            Console.WriteLine($"    {folder}: {cut} ports cut a coast, {quiet} on quiet fronts cut none");
        }
    }

    // A port with no cell of its own (out at sea, an islet) goes by the fought front most of its coast is on.
    public static void APortWithNoCellOfItsOwnGoesByItsCoast()
    {
        InWar(sim =>
        {
            BaseDefinition port = sim.State.Base("chinhae");
            GeoPoint offshore = GeoPoint.Offset(sim.State.Position(port), 200, 70);
            port.lat = offshore.Lat;
            port.lon = offshore.Lon;
            Assert.True(sim.Fronts.Map.NearestCell(offshore.Lat, offshore.Lon, 15) == null, "(no cell within reach)");
            AdmiraltyOrder order = Blockaded(sim, port.id);
            Assert.True(order.CoastCut && sim.State.Fronts.Effects.Single().FrontId == "korea", $"{order.CoastCut}");
        });
    }

    public static void ASecondBlockadeOfThatPortDoesNotStack()
    {
        InWar(sim =>
        {
            Blockaded(sim, "chinhae");
            DateTime first = sim.State.Fronts.Effects.Single().Until;
            sim.State.Now = sim.State.Now.AddHours(30);
            Blockaded(sim, "chinhae");
            FrontEffect effect = sim.State.Fronts.Effects.Single();
            Assert.True(effect.Until == sim.State.Now.AddDays(3) && effect.Until > first, "renewed");
            LandCell cell = sim.Fronts.Map.Cell(effect.Cells[0]);
            sim.Fronts.Effects.Refill(sim.State.Now);
            Assert.InRange(sim.Fronts.Effects.FactorOn(sim.Fronts.SideIndex(Red), cell.Index), 0.7 - 1e-9, 0.7 + 1e-9, "still 0.7");
        });
    }

    // A phase of an operation: the coast cut, and its line on the operation's paper.
    public static void ABlockadePhaseWeakensTheCoastToo()
    {
        InWar(sim =>
        {
            var made = new AdmiraltyOperation { Id = sim.State.NextId(), SideId = Blue, Name = "HALYARD", Template = OperationTemplate.Blockade, Status = OrderStatus.Active, Offered = sim.State.Now, Issued = sim.State.Now };
            sim.State.Operations.Add(made);
            var phase = new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = Blue, Kind = OrderKind.Blockade, Title = "Operation HALYARD: blockade Chinhae", BaseId = "chinhae", Area = sim.State.Position(sim.State.Base("chinhae")), AreaNm = 50, Required = 24, Progress = 24,
                DurationHours = 96, RewardPoints = 60, RewardRenown = 45, Status = OrderStatus.Active, Offered = sim.State.Now, Issued = sim.State.Now, Deadline = sim.State.Now.AddHours(96), OperationId = made.Id, Phase = 1,
            };
            sim.State.AdmiraltyOrders.Add(phase);
            made.Phases.Add(phase.Id);
            sim.Admiralty.Update(0);
            Assert.True(phase.Status == OrderStatus.Completed && phase.CoastCut && sim.State.Fronts.Effects.Count == 1, $"the phase: {phase.Status}, {phase.CoastCut}");
            OrderOutcome paper = sim.State.Outcomes.LastOrDefault(o => o.OperationId == made.Id);
            Assert.True(paper != null && paper.Phases.Single().EndsWith("The enemy divisions on 150 nm of that coast are at half-supply strength for 3 days."), paper?.Phases.Single());
        });
    }

    // --- Rail junction -----------------------------------------------------------------------------------------------------------------------

    public static void ARailJunctionStandsAtItsNodeAndFeedsAFoughtFront()
    {
        InWar(sim =>
        {
            HashSet<string> fought = sim.Admiralty.FoughtFronts();
            List<LandSitePlace> sites = sim.Admiralty.SitesFor(Blue, LandTargetKind.RailJunction);
            Assert.True(sites.Count > 0, "(some)");
            LandRail rail = sim.Fronts.Rail;
            foreach (LandSitePlace site in sites)
            {
                int n = rail.IndexOf(site.RailId);
                GeoPoint place = rail.NodePlace(n);
                Assert.True(rail.IsTarget(n) && Math.Abs(site.At.Lat - place.Lat) < 1e-9 && Math.Abs(site.At.Lon - place.Lon) < 1e-9, $"{site.Name} at its NodePlace");
                Assert.True(site.Holder == Red && sim.Fronts.OwnerOf(sim.Fronts.Map.CellAt(site.At.Lat, site.At.Lon)) == Red && fought.Contains(site.FrontId) && site.Type == "rail junction", $"{site.Name}: {site.Holder}, {site.FrontId}");
                Assert.True(!System.Text.RegularExpressions.Regex.IsMatch(site.Effect.Replace("24 to 48", ""), @"\d"), $"it promises the cut, never a number: {site.Effect}");
            }
        });
    }

    // Offered in its turn; a strike from the plain list finishes it, with no report, no SAM fire, the cut 24-48 h; the marker's gone; the paper and messages as designed.
    public static void APlainRailStrikeFinishesTheOrder()
    {
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            Assert.True(order.Title == $"Cut the rail at {order.SiteName}" && order.SiteRailId != null && order.AreaNm == LandSites.AreaNm, order.Title);
            int reports = sim.State.Reports.Count;
            Flight flight = Over(sim, order.Area, 12);
            Assert.True(sim.Strikes.RailRefused(flight, order.SiteRailId) == null, "(it can be struck)");
            string summary = sim.Strikes.StrikeRail(flight, order.SiteRailId);
            Assert.True(order.Status == OrderStatus.Completed, $"done: {order.Status}; {summary}");
            Assert.True(sim.State.Reports.Count == reports && !sim.State.Messages.Any(m => m.Text.Contains("SAM site")), "no report and no SAMs");
            double hours = (sim.State.Fronts.RailCuts[order.SiteRailId] - sim.State.Now).TotalHours;
            Assert.InRange(hours, 24, 48, "the cut");
            string told = sim.State.Messages.Last(m => m.Text.StartsWith("Strike landed at ")).Text;
            Assert.True(told == $"Strike landed at {order.SiteName}: the rail is cut for 24 to 48 hours. Order carried out.", told);
            string paper = Text(OutcomePaper.Of(sim.State, sim.State.Outcomes.Last(o => o.OrderId == order.Id)));
            Assert.True(paper.Contains($"The rail at {order.SiteName} cut for 24 to 48 hours."), paper);
            Assert.True(sim.Admiralty.RunningSites(Blue).Count == 0, "gone with its order");
        });
    }

    // Ship missiles at the node count, the deadline held while they fly; a light strike doesn't; another side's doesn't.
    public static void ASalvoAtTheNodeCountsAndALightStrikeDoesNot()
    {
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            StrikeRail(sim, order, 4);
            Assert.True(order.Status == OrderStatus.Active && order.StrikeLanded && order.StrikeWeight == 112 && !sim.State.Fronts.RailCuts.ContainsKey(order.SiteRailId), $"too light: {order.Status}, {order.StrikeWeight}");
            Assert.True(sim.Admiralty.ProgressOf(order) == "No strike of 200 yet; the last landed 112", sim.Admiralty.ProgressOf(order));
            TaskForce group = Shooter(sim, order.Area, 4);
            string refused = sim.Missions.StrikeRail(group, order.SiteRailId, 4);
            Assert.True(refused == null, refused);
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active, "a salvo in the air holds its deadline");
            Land(sim);
            Assert.True(order.Status == OrderStatus.Completed, $"its landing counts: {order.Status}");
        });
    }

    // The cut starves the enemy on that front, measured: his cells starved, some of them on the line it was chosen for.
    public static void TheCutStarvesTheFrontItFeeds()
    {
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            LandRail rail = sim.Fronts.Rail;
            int red = sim.Fronts.SideIndex(Red);
            List<int> line = sim.Fronts.ContactCells().Where(i => sim.Fronts.Owner[i] == red && sim.Fronts.FrontOf(sim.Fronts.Map.Cells[i]) == order.SiteFrontId).ToList();
            int before = line.Count(i => rail.Starved(i, red));
            StrikeRail(sim, order, 12);
            sim.State.Now = sim.State.Now.AddMinutes(1);
            sim.Fronts.Update();
            int after = line.Count(i => rail.Starved(i, red));
            Console.WriteLine($"    {order.SiteName} cut: {before} -> {after} of {line.Count} line cells on {order.SiteFrontId} starved");
            Assert.True(after >= before + LandRail.AiLeastStarved, $"{before} -> {after}");
        });
    }

    // Career: only his own command's rail strike counts; a base commander's own under Theatre Commander does.
    public static void InCareerOnlyHisOwnRailStrikeCounts()
    {
        InWar(sim =>
        {
            Squadron mine = Wing(sim), other = sim.State.Squadrons.First(s => s.Name == "2nd Air Wing");
            sim.State.Sectors = SectorMap.For(sim.State.Definition);
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOfBase(mine.BaseId), tell: false);
            Assert.True(refused == null, refused);
            Promotions.Tick(sim.State, sim.Catalog);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            int points = Promotions.Points(sim.State);
            StrikeRail(sim, order, 12, other);
            Assert.True(order.Status == OrderStatus.Active && !order.StrikeLanded, "another base's strike doesn't count");
            sim.State.Fronts.RailCuts.Clear();
            // ((Closed after a hit) And its closure, as if the 72 h after the repair were over.)
            sim.State.Fronts.RailClosed.Clear();
            StrikeRail(sim, order, 12, mine);
            Assert.True(order.Status == OrderStatus.Completed && Promotions.Points(sim.State) == points + Admiralty.OrderPoints, $"his own does: {order.Status}, +{Promotions.Points(sim.State) - points}");
        });
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            Squadron someone = sim.State.Squadrons.First(s => s.SideId == Blue && s != Wing(sim));
            StrikeRail(sim, order, 12, someone);
            Assert.True(order.Status == OrderStatus.Completed, "in Theatre Commander any flight of the side counts");
        });
    }

    // --- SAM site ------------------------------------------------------------------------------------------------------------------------------

    // Under the fog a SAM never seen is never offered, wherever it stands; seen or heard, it is.
    public static void ASamNeverSeenIsNeverOffered()
    {
        InWar(sim =>
        {
            Assert.True(sim.State.Definition.fogOfWar, "(the fog)");
            sim.Fronts.Battle.Prepare();
            BaseDefinition has = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == Red && sim.Invasions.DefendersOf(b).Any(Invasions.SamSite) && LandSiteBehind(sim, b));
            sim.State.IntelOf(Blue).Bases.Clear();
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).Count == 0, "never seen: none");
            sim.Invasions.SatelliteLook(Blue, has, SatelliteKind.Elint);
            List<LandSitePlace> sites = sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite);
            Assert.True(sites.Count == 1 && sites[0].BaseId == has.id, $"heard there: {string.Join(", ", sites.Select(s => s.Name))}");
            Assert.True(sites[0].Name == $"{LandSites.Stem(has.name)} SAM Site" && sites[0].Effect == $"A hit silences {has.name}'s SAMs for 48 hours.", sites[0].Effect);
        }, sams: true);
    }

    // A base seen with none isn't offered; one seen with some that has since changed hands is unknown.
    public static void ASightingOfNoSamsOrOfAnotherHolderIsNotEnough()
    {
        InWar(sim =>
        {
            sim.Fronts.Battle.Prepare();
            BaseDefinition b = sim.State.Definition.bases.First(x => sim.State.OwnerOf(x.id) == Red && sim.Invasions.DefendersOf(x).Any(Invasions.SamSite) && LandSiteBehind(sim, x));
            sim.State.IntelOf(Blue).Bases.Clear();
            sim.Invasions.SatelliteLook(Blue, b, SatelliteKind.Elint);
            BaseSighting seen = sim.State.IntelOf(Blue).Bases[LandSites.PlaceKey(sim.State, b)];
            seen.SamSites = 0;
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).Count == 0, "seen with none");
            seen.SamSites = 2;
            seen.Holder = Blue;
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).Count == 0, "seen under another holder");
        }, sams: true);
    }

    private static bool LandSiteBehind(CampaignSim sim, BaseDefinition b)
    {
        GeoPoint at = sim.State.Position(b);
        LandCell cell = sim.Fronts.Map.NearestCell(at.Lat, at.Lon, 15);
        return cell != null && !sim.Fronts.Contact[cell.Index] && sim.Fronts.Next[cell.Index].All(i => !sim.Fronts.Contact[i]);
    }

    private static void SeeEverySam(CampaignSim sim)
    {
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) == Red))
            sim.Invasions.SatelliteLook(Blue, b, SatelliteKind.Elint);
    }

    private static List<BattleUnit> SamsIn(CampaignSim sim, BaseDefinition b)
    {
        BattlePlan plan = sim.Battles.Plan(new Engagement { Id = sim.State.NextId(), Point = sim.State.Position(b), At = sim.State.Now, PlayerSideId = Blue, EnemySideId = Red }, new Deployment());
        List<BattleUnit> units = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && Invasions.SamSite(u.UnitIni) && sim.Invasions.Place(b).Any(x => x.id == u.BaseId)).ToList();
        sim.Battles.Abandon(plan);
        return units;
    }

    // One strike of 200 silences that place's SAMs for 48 hours, over a strike and in a battle; they still stand; no other place's change; not offered again meanwhile.
    public static void ASamHitSilencesThatBasesSams()
    {
        InWar(sim =>
        {
            SeeEverySam(sim);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.SamSite, s => sim.State.Definition.ColocatedAirfield(sim.State.Base(s.BaseId)) != null);
            BaseDefinition b = sim.State.Base(order.SiteBaseId), field = sim.State.Definition.ColocatedAirfield(b);
            int defenders = sim.Invasions.DefendersOf(b).Count, own = sim.Invasions.DefendersOf(b).Count(Invasions.SamSite);
            BaseDefinition other = sim.State.Definition.bases.First(x => sim.State.OwnerOf(x.id) == Red && LandSites.PlaceKey(sim.State, x) != LandSites.PlaceKey(sim.State, b) && sim.Invasions.DefendersOf(x).Any(Invasions.SamSite) && GeoPoint.DistanceNm(sim.State.Position(x), sim.State.Position(b)) > 300);
            int otherBefore = sim.Strikes.SamSitesOver(other).Count(s => s.At.id == other.id);
            Assert.True(own > 0 && sim.Strikes.SamSitesOver(b).Count(s => s.At.id == b.id) == own && SamsIn(sim, b).All(u => !u.SamsSilent && Invasions.LandReachNm(u).AawNm > 0), "(firing)");
            // ((1.0.1 package 7, SAMs "real") A lone bomber over a place its SAMs defend may now be shot down before it bombs: struck again, a
            // fresh bomber each time, until one gets through.)
            // ((1.0.1, the squadron rule for every side) A new campaign's ids moved by one squadron a type, and each bomber's roll goes by its id:
            // the rolls of bombers with ids one apart run close together (a seeded Random), and from the moved ids ten all fell at Cam Ranh Bay.
            // So the bombers' ids spread out, 100 apart, up to 20 of them.)
            for (int tries = 0; tries < 20 && order.Status != OrderStatus.Completed; tries++)
            {
                for (int spent = 0; spent < 100; spent++)
                    sim.State.NextId();
                Strike(sim, order, 12);
            }
            Assert.True(order.Status == OrderStatus.Completed, $"done: {order.Status}");
            Assert.True(LandSites.SamsSilent(sim.State, b) && LandSites.SamsSilent(sim.State, field), "both bases of the place");
            Assert.True(sim.Strikes.SamSitesOver(b).All(s => s.At.id != b.id) && sim.Strikes.SamSitesOver(other).Count(s => s.At.id == other.id) == otherBefore, "that place's silent, another's firing");
            List<BattleUnit> silent = SamsIn(sim, b);
            Assert.True(silent.Count > 0 && silent.All(u => u.SamsSilent && u.LandDry && Invasions.LandReachNm(u).AawNm == 0), $"silent in a battle there: {silent.Count}");
            Assert.True(sim.Invasions.DefendersOf(b).Count == defenders, "they stand");
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).All(s => s.BaseId != b.id && LandSites.PlaceKey(sim.State, sim.State.Base(s.BaseId)) != LandSites.PlaceKey(sim.State, b)), "not offered again meanwhile");
            sim.State.Now = sim.State.Now.AddHours(LandSites.SamHours + 1);
            Assert.True(!LandSites.SamsSilent(sim.State, b) && sim.Strikes.SamSitesOver(b).Count(s => s.At.id == b.id) == own, "48 h, then firing again");
        }, sams: true);
    }

    private static void Silence(CampaignSim sim, BaseDefinition b) =>
        sim.State.LandSiteEffects.Add(new LandSiteEffect { Kind = LandTargetKind.SamSite, SideId = sim.State.OwnerOf(b.id), BaseId = LandSites.PlaceKey(sim.State, b), Until = sim.State.Now.AddHours(LandSites.SamHours) });

    // The point form, the one every land-site and reserves strike goes by: beside a place silenced, none of its SAMs fires, and those of the next place that has any don't
    // stand in for it, however far off. Chinhae's had been replaced by Qingdao's, 409 nm away with a reach of 25.
    public static void ASilencedPlaceIsNotReplacedByFarSams()
    {
        InWar(sim =>
        {
            BaseDefinition chinhae = sim.State.Base("chinhae");
            GeoPoint beside = GeoPoint.Offset(sim.State.Position(chinhae), 0, 5);
            List<(string Unit, BaseDefinition At)> firing = sim.Strikes.SamSitesOver(beside, Red);
            Assert.True(firing.Count > 0 && firing.All(s => LandSites.PlaceKey(sim.State, s.At) == "chinhae"), $"(its own fire: {string.Join(", ", firing.Select(s => s.At.id))})");
            Silence(sim, chinhae);
            List<(string Unit, BaseDefinition At)> silent = sim.Strikes.SamSitesOver(beside, Red);
            Assert.True(silent.Count == 0, $"nothing fires: {string.Join(", ", silent.Select(s => s.At.id))}");
            sim.State.Now = sim.State.Now.AddHours(LandSites.SamHours + 1);
            Assert.True(sim.Strikes.SamSitesOver(beside, Red).Count == firing.Count, "48 h, then firing again");

            // Beside each of his places silenced: only what truly reaches the point fires, whatever else stands anywhere.
            double Off(BaseDefinition x, GeoPoint at) => new[] { x, sim.State.Definition.ColocatedAirfield(x) ?? sim.State.Definition.ColocatedPort(x) ?? x }.Min(p => GeoPoint.DistanceNm(sim.State.Position(p), at));
            int places = 0;
            foreach (IGrouping<string, BaseDefinition> place in sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) == Red && sim.Invasions.DefendersOf(x).Any(Invasions.SamSite)).GroupBy(x => LandSites.PlaceKey(sim.State, x)))
            {
                sim.State.LandSiteEffects.Clear();
                BaseDefinition b = place.First();
                GeoPoint at = GeoPoint.Offset(sim.State.Position(b), 0, 5);
                Silence(sim, b);
                foreach (var (unit, from) in sim.Strikes.SamSitesOver(at, Red))
                {
                    Assert.True(LandSites.PlaceKey(sim.State, from) != place.Key, $"{place.Key}: silent, yet {unit} fires");
                    Assert.True(Invasions.LandReachNm(unit).AawNm >= Off(from, at), $"{place.Key}: {unit} at {from.id}, {Off(from, at):0} nm off with a reach of {Invasions.LandReachNm(unit).AawNm:0}");
                }
                places++;
            }
            Assert.True(places > 5, $"(places looked at: {places})");
        }, sams: true);
    }

    // The offer goes by what his side last knew: SAMs destroyed since, which it can't know of, are offered all the same ("as last seen").
    public static void ASamSightingDecidesTheOfferNotTheGarrison()
    {
        InWar(sim =>
        {
            sim.Fronts.Battle.Prepare();
            BaseDefinition b = sim.State.Definition.bases.First(x => sim.State.OwnerOf(x.id) == Red && sim.Invasions.DefendersOf(x).Any(Invasions.SamSite) && LandSiteBehind(sim, x));
            sim.State.IntelOf(Blue).Bases.Clear();
            sim.Invasions.SatelliteLook(Blue, b, SatelliteKind.Elint);
            sim.State.Defenders[sim.Invasions.PlaceKey(b)].RemoveAll(d => d.Kind == DefenderKind.Sam);
            Assert.True(!sim.Invasions.DefendersOf(b).Any(Invasions.SamSite), "(gone)");
            List<LandSitePlace> sites = sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite);
            Assert.True(sites.Count == 1 && sites[0].BaseId == b.id, $"as last seen: {string.Join(", ", sites.Select(s => s.Name))}");
            // (The DEFENCES line: what was heard; a later look that found none left says none, never "never seen".)
            var order = new AdmiraltyOrder { SideId = Blue, StrikeTarget = LandTargetKind.SamSite, SiteBaseId = b.id };
            Assert.True(sim.Admiralty.SiteDefences(order).EndsWith("(as heard)") && char.IsDigit(sim.Admiralty.SiteDefences(order)[0]), sim.Admiralty.SiteDefences(order));
            sim.Invasions.SatelliteLook(Blue, b, SatelliteKind.Elint);
            Assert.True(sim.Admiralty.SiteDefences(order) == "none (as heard)", sim.Admiralty.SiteDefences(order));
        }, sams: true);
    }

    // A silent SAM site fires nothing at aircraft in an auto-resolved battle; the same site not silent does.
    public static void ASilentSamFiresNothingWhenAutoResolved()
    {
        var catalog = new FixedCatalog();
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            int Fires(bool silent)
            {
                var site = new BattleUnit { Tag = "site", SideId = Red, UnitIni = "wp_sam_site_sa-3", Kind = BattleUnitKind.Land, BaseId = "fuzhou", SamsSilent = silent };
                var plan = new BattlePlan { Engagement = new Engagement { Id = 9703, PlayerSideId = Blue, EnemySideId = Red } };
                plan.Units.Add(site);
                for (int i = 0; i < 6; i++)
                    plan.Units.Add(new BattleUnit { Tag = $"raider{i}", SideId = Blue, UnitIni = "usaf_b-52g", Kind = BattleUnitKind.Aircraft, LoadoutName = "StrikeHeavy", GroupId = 1 });
                return Enumerable.Range(0, 6).Sum(seed => AutoResolve.Resolve(plan, catalog, seed, firstBand: WeaponExchange.Band(12), launch: false).Fired.TryGetValue("site", out Dictionary<string, int> fired) ? fired.Values.Sum() : 0);
            }
            Assert.True(Fires(silent: false) > 0, "(not silent, it fires)");
            Assert.True(Fires(silent: true) == 0, "silent, it fires nothing");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // --- Reserves ------------------------------------------------------------------------------------------------------------------------------

    // A hit takes 20 strength from the reserve, armour first, a quarter of the divisions; nobody else's; none destroyed; not offered again while it recovers.
    public static void AReserveHitTakes20Strength()
    {
        InWar(sim =>
        {
            LandCombatTests.Run(sim.State, sim.Fronts, 1);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Reserves);
            List<DivisionState> reserve = sim.Fronts.Battle.ReserveDivisionsOf(order.SiteFrontId, order.SiteHolder);
            Assert.True(reserve.Count > 0, "(a reserve there)");
            Dictionary<string, double> before = sim.State.Fronts.Divisions.ToDictionary(d => d.Id, d => d.Strength);
            Strike(sim, order, 12);
            Assert.True(order.Status == OrderStatus.Completed, $"done: {order.Status}");
            var hit = new HashSet<string>(reserve.Select(d => d.Id));
            Assert.True(reserve.All(d => Math.Abs(d.Strength - Math.Max(LandBattle.DestroyedBelow, before[d.Id] - 20)) < 1e-9), "each 20 down");
            Assert.True(sim.State.Fronts.Divisions.Where(d => !hit.Contains(d.Id)).All(d => d.Strength == before[d.Id]), "nobody else");
            Assert.True(!sim.Admiralty.SitesFor(Blue, LandTargetKind.Reserves).Any(s => s.FrontId == order.SiteFrontId), "not offered again while it recovers");
            sim.State.Now = sim.State.Now.AddHours(LandSites.ReserveBackDays * 24 + 1);
            LandSites.Tidy(sim.State);
            Assert.True(sim.State.LandSiteEffects.Count == 0, "over");
        });
    }

    // A division at the edge of destruction isn't destroyed by it.
    public static void AReserveHitDestroysNoDivision()
    {
        InWar(sim =>
        {
            LandCombatTests.Run(sim.State, sim.Fronts, 1);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Reserves);
            List<DivisionState> reserve = sim.Fronts.Battle.ReserveDivisionsOf(order.SiteFrontId, order.SiteHolder);
            reserve.ForEach(d => d.Strength = 10);
            int count = sim.State.Fronts.Divisions.Count;
            Strike(sim, order, 12);
            Assert.True(reserve.All(d => d.Strength == LandBattle.DestroyedBelow), "held at the edge");
            LandCombatTests.Run(sim.State, sim.Fronts, 1);
            Assert.True(reserve.All(d => sim.State.Fronts.Divisions.Contains(d) || d.Attacking != null), $"not worn out by the hit: {sim.State.Fronts.Divisions.Count} of {count}");
        });
    }

    // Measured in the land fight: back in about 2 days at Korea's tempo, by the fight's own recovery. ((The new start) On
    // the start without the painted cells, the old line: the painted one opens Taiwan's front, whose reserve the order finds first, on an
    // island's supply.) ((1.0.1 package 5) About 4 days now, as everything on the fronts: stale since 9d161d39 (all
    // half, a general rule), whose LandBattle.ReplaceShare 0.3 -> 0.6 halves the replacements with the pace: 20 strength back in 86 h
    // at Korea's tempo 30. The bar doubled (72-120 h); the name kept for the suite's lists.)
    // ((1.0.4, the statistics study's tuning: LandBattle.ReplaceShare 0.6 -> 0.4, replacements half as fast again) 20 strength back in 58 h
    // at Korea's tempo 30: about two and a half days, the bar 48-72 h.)
    public static void AReserveRecoversInAboutTwoDays()
    {
        InWar(edit: d => d.landWar.startCells.Clear(), test: sim =>
        {
            LandCombatTests.Run(sim.State, sim.Fronts, 1);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Reserves);
            List<DivisionState> reserve = sim.Fronts.Battle.ReserveDivisionsOf(order.SiteFrontId, order.SiteHolder);
            reserve.ForEach(d => d.Strength = 100);
            Strike(sim, order, 12);
            Assert.True(reserve.All(d => d.Strength == 80), "(down 20)");
            sim.Fronts.Battle.Prepare();
            double tempo = sim.Fronts.Key(order.SiteFrontId).Tempo;
            double hours = 20 * tempo * 24 * LandBattle.ReplaceShare / 100;
            Console.WriteLine($"    {order.SiteFrontId}: tempo {tempo:0}, 20 strength back in {hours:0} h at full supply, out of the fight");
            Assert.InRange(hours, 48, 72, "about two and a half days");
            DivisionState one = reserve.First();
            sim.State.Fronts.Divisions.RemoveAll(d => d.SideId == Blue);
            LandCombatTests.Run(sim.State, sim.Fronts, (int)Math.Ceiling(hours) + 1);
            Assert.True(one.Strength >= 90, $"nearly back by then, at the supply it has: {one.Strength:0.0}");
        });
    }

    // The first hour after a load no plan is held: the strike still finds the quarter, armour first, and a load changes nothing it reads.
    public static void AReserveIsFoundInTheFirstHourAfterALoad()
    {
        InWar(sim =>
        {
            sim.Fronts.Battle.Prepare();
            CampaignDefinition definition = sim.State.Definition;
            string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "reserves" });
            CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
            Assert.True(loaded != null, refused);
            var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
            Assert.True(again.Fronts.Battle.ReserveDivisionsOf("korea", Red).Count == 0, "(no plan held)");
            List<DivisionState> reserve = again.Fronts.Battle.ReserveToStrike("korea", Red);
            again.Fronts.Battle.Prepare();
            List<DivisionState> there = again.Fronts.Battle.Theatres.First(t => t.Key.Id == "korea").Divisions.Where(d => d.SideId == Red).ToList();
            int wanted = Math.Min((int)Math.Round(LandBattle.ReserveShare * there.Count), there.Count - 1);
            Assert.True(reserve.Count == wanted && wanted > 0, $"{reserve.Count} of {there.Count}, {wanted} wanted");
            int mobile = there.Count(LandBattle.Mobile);
            Assert.True(reserve.Count(LandBattle.Mobile) == Math.Min(mobile, reserve.Count), "armour first");
        });
    }

    // Its mark is a place, never its true position: at a key city's or beside a base, whichever is nearest, and not moved when the reserve shifts within the same neighbourhood.
    public static void AReservesMarkIsNotItsTrueCell()
    {
        InWar(sim =>
        {
            LandCombatTests.Run(sim.State, sim.Fronts, 1);
            foreach (LandSitePlace site in sim.Admiralty.SitesFor(Blue, LandTargetKind.Reserves))
            {
                List<GeoPoint> truth = sim.Fronts.Battle.ReserveToStrike(site.FrontId, site.Holder).Select(d => sim.Fronts.Map.Cell(d.CellId).Centre).ToList();
                string place = site.By.Substring("near ".Length);
                KeyCityDefinition city = sim.State.Definition.AllKeyCities().FirstOrDefault(c => c.name == place);
                BaseDefinition b = sim.State.Definition.bases.FirstOrDefault(x => x.name == place);
                Assert.True(city != null || b != null, $"{site.Name}: a key city or a base");
                if (city != null)
                    Assert.True(Math.Abs(site.At.Lat - city.lat) < 0.5 && Math.Abs(site.At.Lon - city.lon) < 0.5 && site.BaseId == null, $"{site.Name} at {city.name}");
                else
                    Assert.True(GeoPoint.DistanceNm(site.At, sim.State.Position(b)) <= LandSites.BesideMostNm + 1 && site.BaseId == b.id, $"{site.Name} beside {b.name}");
                var mean = new GeoPoint(truth.Average(p => p.Lat), truth.Average(p => p.Lon));
                Assert.True(GeoPoint.DistanceNm(site.At, mean) > 0.5, $"{site.Name}: not its true position");
                Assert.True(site.Effect.Contains("20 strength") && site.Type == "reserves", site.Effect);
            }
        });
    }

    // --- Offers --------------------------------------------------------------------------------------------------------------------------------

    // Chinhae's beachhead widened: at the war's start it is all contact cells, so the staff has no SAM site to name on Korea until the line has moved.
    private static void ChinhaeBehindTheLine(CampaignSim sim)
    {
        GeoPoint at = sim.State.Position(sim.State.Base("chinhae"));
        LandCell centre = sim.Fronts.Map.NearestCell(at.Lat, at.Lon, 15);
        var ring = new List<LandCell> { centre };
        var seen = new HashSet<LandCell> { centre };
        for (int hop = 0; hop < 5; hop++)
        {
            foreach (LandCell cell in ring.ToList())
                sim.Fronts.SetOwner(cell, Red);
            ring = ring.SelectMany(c => c.Neighbours).Where(seen.Add).ToList();
        }
        sim.State.Fronts.Divisions.RemoveAll(d => d.SideId == Blue && seen.Any(c => c.Id == d.CellId));
        sim.Fronts.Battle.Prepare();
    }

    // ((The new start) On the start without the painted cells, where Chinhae is a beachhead on the line: the painted start
    // joins it to red's south coast round Busan, ground behind it from the first hour.)
    public static void AWholeBeachheadOnTheLineHasNoSamOrder()
    {
        InWar(sim =>
        {
            SeeEverySam(sim);
            sim.Fronts.Battle.Prepare();
            Assert.True(!sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).Any(s => s.BaseId == "chinhae"), "every cell it has is on the line");
            ChinhaeBehindTheLine(sim);
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).Any(s => s.BaseId == "chinhae"), "with ground behind it, there is one");
        }, sams: true, edit: d => d.landWar.startCells.Clear());
        InWar(sim =>
        {
            SeeEverySam(sim);
            sim.Fronts.Battle.Prepare();
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).Any(s => s.BaseId == "chinhae"), "the painted start: ground behind Chinhae, an order");
        }, sams: true);
    }

    public static void EachFrontTargetIsOffered()
    {
        InWar(sim =>
        {
            Reach(sim);
            ChinhaeBehindTheLine(sim);
            SeeEverySam(sim);
            var kinds = new List<LandTargetKind>();
            for (int i = 0; i < 4; i++)
            {
                AdmiraltyOrder order = Watch(sim);
                Assert.True(order != null, $"(offer {i})");
                Assert.True(order.DurationHours == 120 && order.Required == (order.IsAirSupport ? 3 : 200) && order.RewardPoints == 100 && order.RewardRenown == 80 && order.PenaltyRenown == 15, $"{order.Title}: {order.DurationHours} h, {order.RewardPoints}, {order.RewardRenown}");
                kinds.Add(order.StrikeTarget);
                sim.Admiralty.Decline(order);
            }
            Assert.True(kinds.Distinct().Count() == 4, $"each in its turn: {string.Join(", ", kinds)}");
        }, sams: true);
    }

    // The fourth turn beside base strikes, sites and lane raids, each once the one before has had its go.
    public static void FrontTargetsTakeTheirOwnTurn()
    {
        InWar(sim =>
        {
            Reach(sim);
            sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.AtSea);
            var said = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                int before = sim.State.AdmiraltyOrders.Count;
                sim.State.NextIntelWatch = sim.State.Now;
                sim.State.NextAdmiraltyOrder = sim.State.Now;
                sim.State.NextSiteLook = sim.State.Now;
                sim.State.NextOperation = DateTime.MaxValue;
                sim.Admiralty.Update(0);
                AdmiraltyOrder order = sim.State.AdmiraltyOrders.Skip(before).LastOrDefault(o => o.Kind == OrderKind.LandStrike || o.IsAirSupport || o.OnLanes);
                Assert.True(order != null, $"(offer {i})");
                said.Add(order.IsFrontTarget ? "front" : order.IsSite ? "site" : order.Kind == OrderKind.LandStrike ? "base" : "lanes");
                sim.Admiralty.Decline(order);
            }
            Assert.True(said.SequenceEqual(new[] { "base", "site", "lanes", "front" }), string.Join(", ", said));
        }, edit: c => c.warPlan = new List<WarPlanEntry> { new WarPlanEntry { side = Blue, name = "Objective", target = c.bases.Where(b => b.side == Red && b.kind != BaseKind.AirBase).OrderBy(b => GeoPoint.DistanceNm(new GeoPoint(b.lat, b.lon), new GeoPoint(39, 127))).First().id, hours = 0, days = 10, points = 100, renown = 100, penalty = 10 } });
    }

    // One land target open at a time, either way round; twelve hours between offers.
    public static void OneLandTargetOpenAtATime()
    {
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder first = Watch(sim);
            Assert.True(first != null, "(offered)");
            Assert.True(sim.State.NextAdmiraltyOrder == sim.State.Now.AddHours(Admiralty.IntelEveryHours), "12 hours to the next");
            Assert.True(Watch(sim) == first && sim.State.AdmiraltyOrders.Count(o => (o.IsSite || o.IsAirSupport) && o.Status == OrderStatus.Offered) == 1, "one open");
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            sim.State.NextSiteLook = sim.State.Now;
            sim.Admiralty.OfferLandSite(Blue);
            Assert.True(sim.State.AdmiraltyOrders.Count(o => (o.IsSite || o.IsAirSupport) && o.Status == OrderStatus.Offered) == 1, "nor a land site beside it");
            sim.Admiralty.Decline(first);
            AdmiraltyOrder other = sim.Admiralty.SitesFor(Blue, LandTargetKind.Factory).Select(s => sim.Admiralty.OfferSite(Blue, s, "c", "w")).First();
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            sim.State.NextSiteLook = sim.State.Now;
            sim.Admiralty.OfferFrontTarget(Blue);
            Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.IsFrontTarget && o.Status == OrderStatus.Offered) && other.Status == OrderStatus.Offered, "and none beside a land site");
        });
    }

    // Only where the player reaches, only for a front being fought; a land site looked at first doesn't shut the front target out of that look.
    public static void OfferedOnlyInReachAndWhereFought()
    {
        InWar(sim => Assert.True(Watch(sim) == null, "no strike aircraft in reach: no offer"), loads: false);
        InWar(sim =>
        {
            Reach(sim);
            NoFighting(sim);
            Assert.True(Watch(sim) == null, "nothing fought: no offer");
        });
        InWar(sim =>
        {
            Reach(sim);
            sim.State.TaskForces.RemoveAll(t => t.SideId == Red && t.AtSea);
            sim.State.AdmiraltyOrders.Clear();
            // (No lane raid to take the turn between them.)
            sim.Admiralty.Flow = null;
            sim.State.NextIntelWatch = sim.State.Now;
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            sim.State.NextSiteLook = sim.State.Now;
            sim.State.NextOperation = DateTime.MaxValue;
            sim.State.StrikeOfferTurn = 1;
            foreach (LandTargetKind kind in LandSites.Kinds)
                foreach (LandSitePlace site in sim.Admiralty.SitesFor(Blue, kind))
                    sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = sim.State.NextId(), SideId = Blue, Kind = OrderKind.LandStrike, StrikeTarget = kind, SiteName = site.Name, Status = OrderStatus.Declined, Offered = sim.State.Now });
            sim.Admiralty.Update(0);
            Assert.True(sim.State.AdmiraltyOrders.Any(o => o.IsFrontTarget && o.Status == OrderStatus.Offered), "the land sites found nothing, and the front target still had its look");
        });
    }

    // Every marker stands off the line, on every campaign.
    public static void EveryMarkerStandsBehindTheLine()
    {
        foreach (string folder in Everywhere)
        {
            var (sim, _) = LandOutcomeTests.Fresh(folder, fixedCatalog: true);
            string player = sim.State.PlayerSideId;
            sim.Fronts.Battle.Prepare();
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) != player))
                sim.Invasions.SatelliteLook(player, b, SatelliteKind.Elint);
            int rail = 0, sam = 0, reserves = 0;
            foreach (LandTargetKind kind in LandSites.FrontKinds)
                foreach (LandSitePlace site in sim.Admiralty.SitesFor(player, kind))
                {
                    LandCell cell = sim.Fronts.Map.CellAt(site.At.Lat, site.At.Lon);
                    // (A SAM site tied to a base on the line: a cell behind it at the least. The others two cells.)
                    Assert.True(cell != null && !sim.Fronts.Contact[cell.Index] && (kind == LandTargetKind.SamSite || sim.Fronts.Next[cell.Index].All(i => !sim.Fronts.Contact[i])), $"{folder}: {site.Name} on the line");
                    Assert.True(sim.Fronts.OwnerOf(cell) == site.Holder && site.Holder != player, $"{folder}: {site.Name} on the enemy's ground");
                    if (kind == LandTargetKind.RailJunction)
                        rail++;
                    else if (kind == LandTargetKind.SamSite)
                        sam++;
                    else
                        reserves++;
                }
            Console.WriteLine($"    {folder}: {rail} junctions, {sam} SAM sites, {reserves} reserves can be ordered");
        }
    }

    // ((Performance) The search on Hold the Gap: inside the hourly look, what G7's cost before its fix. (On FixedCatalog nothing is in reach, so this bounds the empty look and the junction
    // weighing, not a full look: that, measured on the real catalogue in Release, was 9.4 ms median, 22.8 worst on Hold the Gap.))
    public static void TheFrontSearchIsCheap()
    {
        foreach (string folder in Everywhere)
        {
            var (sim, _) = LandOutcomeTests.Fresh(folder, fixedCatalog: true);
            string player = sim.State.PlayerSideId;
            sim.Fronts.Battle.Prepare();
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) != player))
                sim.Invasions.SatelliteLook(player, b, SatelliteKind.Elint);
            void Search()
            {
                sim.State.NextAdmiraltyOrder = sim.State.Now;
                sim.State.NextSiteLook = sim.State.Now;
                sim.Admiralty.OfferFrontTarget(player);
            }
            Search();
            Assert.True(!sim.State.AdmiraltyOrders.Any(o => o.IsSite) && sim.State.NextSiteLook == sim.State.Now.AddHours(Admiralty.SiteNothingHours), $"{folder}: found nothing, then waits");
            DateTime next = sim.State.NextSiteLook;
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            sim.Admiralty.OfferFrontTarget(player);
            Assert.True(sim.State.NextSiteLook == next, $"{folder}: not looked again meanwhile");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var times = new List<double>();
            for (int i = 0; i < 21; i++)
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                Search();
                times.Add(one.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            // The worst case: every junction weighed as if all were in reach.
            var worst = new List<double>();
            for (int i = 0; i < 11; i++)
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                sim.Admiralty.SitesFor(player, LandTargetKind.RailJunction);
                worst.Add(one.Elapsed.TotalMilliseconds);
            }
            worst.Sort();
            Console.WriteLine($"    {folder}: nothing in reach, median {times[10]:0.0} ms; every junction weighed, median {worst[5]:0.0} ms, worst {worst[^1]:0.0}");
            Assert.True(times[10] < 30, $"{folder}: {times[10]:0.0} ms a search");
            Assert.True(worst[5] < 60, $"{folder}: {worst[5]:0.0} ms with every junction");
        }
    }

    // The probe leaves the rail as it found it: the save the same to the byte.
    public static void TheCountLeavesTheRailAsItWas()
    {
        InWar(sim =>
        {
            LandCombatTests.Run(sim.State, sim.Fronts, 1);
            CampaignDefinition definition = sim.State.Definition;
            var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "rail" };
            string before = CampaignSave.Write(sim.State, header);
            Assert.True(sim.Admiralty.SitesFor(Blue, LandTargetKind.RailJunction).Count > 0, "(counted)");
            Assert.True(CampaignSave.Write(sim.State, header) == before, "the same to the byte");
        });
    }

    // --- Withdrawn ---------------------------------------------------------------------------------------------------------------------------

    // Its front no longer fought or won: withdrawn at no cost, saying why.
    public static void AFrontNoLongerFoughtWithdrawsItsTargets()
    {
        InWar(sim =>
        {
            sim.State.Renown[Blue] = 200;
            Reach(sim);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Reserves);
            sim.State.Fronts.Divisions.RemoveAll(d => d.SideId == Blue);
            sim.Fronts.Battle.Prepare();
            sim.State.NextIntelWatch = sim.State.Now;
            sim.Admiralty.Update(0);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Cancelled && sim.State.RenownOf(Blue) == 200, $"{order.Status}");
            string why = sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why;
            Assert.True(why.Contains("is no longer being fought") && why.Contains(LandSites.FrontPhrase(sim.Fronts.FrontName(order.SiteFrontId))), why);
        });
        InWar(sim =>
        {
            Reach(sim);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            sim.Fronts.Standing(order.SiteFrontId).WonBy = Red;
            sim.State.NextIntelWatch = sim.State.Now;
            sim.Admiralty.Update(0);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Cancelled, $"won: {order.Status}");
        });
    }

    // A G7 site on the same front isn't: that rule is the front targets'.
    public static void AnElevenKindsSiteIsNotWithdrawnWithItsFront()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.TrainingFacility);
            sim.Fronts.Standing(order.SiteFrontId).WonBy = Red;
            sim.State.NextIntelWatch = sim.State.Now;
            sim.Admiralty.Update(0);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Active, $"{order.Status}");
        });
    }

    // Its ground lost: withdrawn too, as G7's.
    public static void ARailJunctionTakenIsWithdrawn()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            sim.Fronts.SetOwner(sim.Fronts.Map.CellAt(order.Area.Lat, order.Area.Lon), Blue);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Cancelled && sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.Contains("is no longer the enemy's"), $"{order.Status}");
        });
    }

    // (Closed after a hit) In Career another base's strike cuts his order's junction: it doesn't
    // count for him, and the node is closed to every strike for longer than the order runs. Withdrawn, at no cost, not left to fail.
    public static void ARailOrderCutByAnotherStrikeIsWithdrawn()
    {
        InWar(sim =>
        {
            Squadron mine = Wing(sim), other = sim.State.Squadrons.First(s => s.Name == "2nd Air Wing");
            CareerOn(sim, mine.BaseId);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            int points = Promotions.Points(sim.State);
            StrikeRail(sim, order, 12, other);
            Assert.True(order.Status == OrderStatus.Active && !order.StrikeLanded && sim.State.Fronts.RailClosed.ContainsKey(order.SiteRailId), "(cut by another base's strike: closed)");
            sim.Admiralty.Update(0);
            string why = sim.State.Outcomes.LastOrDefault(o => o.OrderId == order.Id)?.Why;
            Assert.True(order.Status == OrderStatus.Cancelled && why?.Contains("was cut by another strike: no target again until") == true && Promotions.Points(sim.State) == points,
                        $"{order.Status}: {why} ({Promotions.Points(sim.State) - points})");
        });
    }

    // --- Career --------------------------------------------------------------------------------------------------------------------------------

    private static void CareerOn(CampaignSim sim, string baseId)
    {
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        string refused = Career.SetPlayerNode(sim.State, sim.State.Command.NodeOfBase(baseId), tell: false);
        Assert.True(refused == null, refused);
        Promotions.Tick(sim.State, sim.Catalog);
    }

    // The usual +10 done, -10 failed, -2 declined; never renown.
    public static void CareerFigures()
    {
        InWar(sim =>
        {
            CareerOn(sim, Wing(sim).BaseId);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.Reserves);
            int points = Promotions.Points(sim.State), renown = sim.State.RenownOf(Blue);
            Strike(sim, order, 12);
            Assert.True(order.Status == OrderStatus.Completed && Promotions.Points(sim.State) == points + Admiralty.OrderPoints && sim.State.RenownOf(Blue) == renown, $"+{Promotions.Points(sim.State) - points}, renown {sim.State.RenownOf(Blue) - renown}");
        });
        InWar(sim =>
        {
            CareerOn(sim, Wing(sim).BaseId);
            Promotions.TestGivePoints(sim.State, 50);
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            int points = Promotions.Points(sim.State);
            sim.State.Now = order.Deadline.AddMinutes(1);
            sim.Admiralty.Update(0);
            Assert.True(order.Status == OrderStatus.Failed && Promotions.Points(sim.State) == points - Admiralty.OrderPoints, $"failed: {order.Status}, {Promotions.Points(sim.State) - points}");
        });
        InWar(sim =>
        {
            CareerOn(sim, Wing(sim).BaseId);
            Assert.True(sim.State.Command.SectorOf(sim.State.Command.NodeOfBase(Wing(sim).BaseId)) is CommandNode, "(a sector above it)");
            string refused = Career.SetPlayerNode(sim.State, sim.State.Command.SectorOf(sim.State.Command.NodeOfBase(Wing(sim).BaseId)), tell: false);
            Assert.True(refused == null, refused);
            Promotions.Tick(sim.State, sim.Catalog);
            Promotions.TestGivePoints(sim.State, 50);
            LandSitePlace site = sim.Admiralty.SitesFor(Blue, LandTargetKind.Reserves).First();
            AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, site, "c", "w");
            Assert.True(order.Status == OrderStatus.Offered, $"offered: {order.Status}");
            string text = Text(OrderBriefing.Of(sim, order));
            Assert.True(text.Contains("-2") && !text.Contains("renown"), text);
            int points = Promotions.Points(sim.State);
            Assert.True(sim.Admiralty.Decline(order) == null && Promotions.Points(sim.State) == points - Admiralty.OrderRefusedPoints, $"declined: {Promotions.Points(sim.State) - points}");
        });
    }

    // --- The save and the words -----------------------------------------------------------------------------------------------------------------

    public static void AFrontTargetRoundTripsInTheSave()
    {
        InWar(sim =>
        {
            AdmiraltyOrder order = Underway(sim, LandTargetKind.RailJunction);
            order.StrikeChip2 = "second";
            order.SiteFrontOver = true;
            CampaignDefinition definition = sim.State.Definition;
            var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "front" };
            string json = CampaignSave.Write(sim.State, header);
            CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
            Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
            AdmiraltyOrder back = loaded.AdmiraltyOrders.Single(o => o.Id == order.Id);
            Assert.True(back.IsRailSite && back.IsFrontTarget && back.SiteRailId == order.SiteRailId && back.StrikeChip2 == "second" && back.SiteFrontOver && back.StrikeTarget == LandTargetKind.RailJunction, "kept");
        });
    }

    // Every sentence, every kind.
    public static void TheSentencesReadAsDesigned()
    {
        InWar(sim =>
        {
            Reach(sim);
            SeeEverySam(sim);
            string front;
            {
                LandSitePlace rail = sim.Admiralty.SitesFor(Blue, LandTargetKind.RailJunction).First();
                front = LandSites.FrontPhrase(sim.Fronts.FrontName(rail.FrontId));
                AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, rail, "c", "w");
                Assert.True(order.Title == $"Cut the rail at {rail.Name}" && LandSites.Situation(order) == "Rail junction · up to 5 days" && sim.Admiralty.CardPlace(order) == "Rail junction", order.Title);
                Assert.True(order.Briefing == $"Land one strike of 200 or more on the rail junction at {rail.Name} within 5 days: four Tomahawks or one A-6E load.", order.Briefing);
                Assert.True(order.SiteEffect == $"A hit cuts the rail there for 24 to 48 hours: what it feeds on the {front} goes short until it is mended.", order.SiteEffect);
                Assert.True(sim.Admiralty.SiteDefences(order) == "none: no SAM site covers a rail junction", sim.Admiralty.SiteDefences(order));
                Assert.True(Admiralty.StrikeHowOf(order) == "In AIR OPS arm a strike loadout and launch, then pick Strike a rail target in MISSION; or fire land-attack missiles from a ship or submarine.", "how");
                Assert.True(Admiralty.StrikeHowNoteOf(order, false) == "A rail junction is undefended: no SAMs, and no report. A hit carries out this order.", "note");
                Assert.True(LandSites.PreviewLine(order, 560) == $"Cut the rail at {rail.Name}: 560 warhead weight, if all get through; it needs one strike of 200 or more. The cut is 24 to 48 hours.", LandSites.PreviewLine(order, 560));
                string paper = Text(OrderBriefing.Of(sim, order));
                Assert.True(paper.Contains(order.SiteEffect) && paper.Contains($"sees an opening at {rail.Name}") && paper.Contains("Strike a rail target") && !paper.Contains("has not been seen"), paper);
                sim.Admiralty.Decline(order);
            }
            {
                LandSitePlace reserves = sim.Admiralty.SitesFor(Blue, LandTargetKind.Reserves).First();
                string place = reserves.By.Substring("near ".Length), mark = reserves.BaseId != null ? "base" : "city", there = LandSites.FrontPhrase(sim.Fronts.FrontName(reserves.FrontId));
                AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, reserves, "c", "w");
                Assert.True(order.Title == $"Strike the enemy reserves near {place}" && LandSites.Situation(order) == "Reserves · up to 5 days" && reserves.Name == $"Enemy Reserves near {place}", order.Title);
                Assert.True(order.Briefing == $"Land one strike of 200 or more on the enemy's reserves near {place} within 5 days: four Tomahawks or one A-6E load. The mark is the {mark} nearest them, not their position, and stands on the map only while this order runs.", order.Briefing);
                Assert.True(order.SiteEffect == $"A hit takes 20 strength off the enemy's reserve on the {there}; it is back in about 2 days.", order.SiteEffect);
                string paper = Text(OrderBriefing.Of(sim, order));
                Assert.True(paper.Contains($"sees an opening at {place}") && !paper.Contains($"at Enemy Reserves"), paper);
                sim.Admiralty.Decline(order);
            }
            {
                LandSitePlace sam = sim.Admiralty.SitesFor(Blue, LandTargetKind.SamSite).First();
                BaseDefinition b = sim.State.Base(sam.BaseId);
                AdmiraltyOrder order = sim.Admiralty.OfferSite(Blue, sam, "c", "w");
                Assert.True(order.Title == $"Strike {LandSites.Stem(b.name)} SAM Site" && LandSites.Situation(order) == "SAM site · up to 5 days", order.Title);
                Assert.True(order.Briefing == $"Land one strike of 200 or more on {LandSites.Stem(b.name)} SAM Site within 5 days: four Tomahawks or one A-6E load. It stands on the map, beside {b.name}, only while this order runs.", order.Briefing);
                Assert.True(order.SiteEffect == $"A hit silences {b.name}'s SAMs for 48 hours.", order.SiteEffect);
                BaseSighting seen = sim.State.IntelOf(Blue).Bases[LandSites.PlaceKey(sim.State, b)];
                Assert.True(sim.Admiralty.SiteDefences(order) == $"{seen.SamSites} SAM site{(seen.SamSites == 1 ? "" : "s")} (as heard)", sim.Admiralty.SiteDefences(order));
                sim.Admiralty.Decline(order);
            }
        }, sams: true);
    }

    // Offered through the staff, the chips and the reason as designed.
    public static void TheOffersSayWhy()
    {
        InWar(sim =>
        {
            Reach(sim);
            ChinhaeBehindTheLine(sim);
            SeeEverySam(sim);
            var said = new Dictionary<LandTargetKind, AdmiraltyOrder>();
            for (int i = 0; i < 4; i++)
            {
                AdmiraltyOrder order = Watch(sim);
                said[order.StrikeTarget] = order;
                sim.Admiralty.Decline(order);
            }
            AdmiraltyOrder rail = said[LandTargetKind.RailJunction], sam = said[LandTargetKind.SamSite], reserves = said[LandTargetKind.Reserves];
            string Front(AdmiraltyOrder o) => LandSites.FrontPhrase(sim.Fronts.FrontName(o.SiteFrontId));
            Assert.True(rail.StrikeChip == $"Feeds the {Front(rail)}" && rail.StrikeChip2 == null && rail.StrikeWhy == $"The rail through {rail.SiteName} feeds the enemy on the {Front(rail)}, and your aircraft or missiles reach it.", rail.StrikeWhy);
            string b = sim.State.Base(sam.SiteBaseId).name;
            Assert.True(sam.StrikeChip == $"SAMs heard at {b}" && sam.StrikeChip2 == $"Serves the {Front(sam)}" && sam.StrikeWhy == $"Your side has seen or heard SAMs at {b}, on the {Front(sam)}, and your aircraft or missiles reach it.", sam.StrikeWhy);
            Assert.True(reserves.StrikeChip == $"Serves the {Front(reserves)}" && reserves.StrikeWhy == $"The {Front(reserves)} is being fought, and your aircraft or missiles reach it.", reserves.StrikeWhy);
        }, sams: true);
    }
}
