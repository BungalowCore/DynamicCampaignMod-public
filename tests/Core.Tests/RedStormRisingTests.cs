using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;

// Atlantic 1972: Red Storm Rising: the first night of the war Hold the Gap picks up ten days later, played by the Pact. It
// loads as the game loads it, holds what its design sets, and every unit in it is one of the game's.
internal static class RedStormRisingTests
{
    private const string Folder = "atlantic_1972_red_storm_rising", GapFolder = "atlantic_1972_hold_the_gap";
    private static CampaignDefinition _rsr, _gap;
    private static Heightmap _heights;
    private static NavGrid _nav;

    private static CampaignDefinition Rsr => _rsr ??= CampaignDefinition.Load(TestPaths.Campaign(Folder));
    private static CampaignDefinition Gap => _gap ??= CampaignDefinition.Load(TestPaths.Campaign(GapFolder));
    private static Heightmap Heights => _heights ??= Heightmap.Load(Rsr.bounds, TestPaths.Heightmap).Carve(Rsr.straits);
    private static NavGrid Nav => _nav ??= new NavGrid(Heights, Rsr.bounds);

    private static GeoPoint At(BaseDefinition b) => new GeoPoint(b.lat, b.lon);
    private static GeoPoint Where(ForceDefinition f) => f.at != null ? new GeoPoint(f.at[0], f.at[1]) : At(Rsr.Base(f.@base));
    private static string GameIni(string folder, string file) => Path.Combine(TestPaths.Units, folder, file + ".ini");
    private static int Count(string side, ForceType type) =>
        Rsr.forces.Where(f => f.side == side && f.type == type).SelectMany(f => f.units).Sum(u => ForceDefinition.ParseUnit(u).Count);

    // Playable, for the Pact only, on the date of the plan; Hold the Gap's map and bakes, so no re-bake.
    public static void ItIsTheFirstNightForThePact()
    {
        Assert.True(!Rsr.comingSoon && Rsr.stars == 2, "playable, two stars (1.0.4: the statistics study, 5 before)");
        Assert.True(Rsr.PlayableSides().Single().id == "red" && Rsr.sides.Single(s => s.id == "blue").aiOnly, "the Pact plays, NATO is the AI");
        Assert.True(Rsr.start.Year == 1972 && Rsr.start.Month == 7 && Rsr.start.Day == 1, "1 July 1972");
        Assert.True(Rsr.bases.Select(b => b.id).SequenceEqual(Gap.bases.Select(b => b.id)), "the same bases, in the same order (the bakes)");
        Assert.True(LandMap.For(Rsr) != null && SectorMap.For(Rsr) != null, "the bakes load");
        Assert.True(Rsr.PlayableSides().Single().nations.Contains("DDR") && Rsr.Side("blue").nations.Contains("Germany"), "the shared hull names' nations");
    }

    // The 20 entries Hold the Gap starts with in Soviet hands are NATO's and their own nation's; every NATO base but the 4 in the US and
    // Canada an objective (everything but North America). (Reykjavik Airport dropped: 69, the
    // empty Reykjavík Airport gone; (1.0.1 package 7, "Ports removed") 68, Rønne gone; (1.0.2, the airfields that served them) 67, Rønne
    // Airport gone; (1.0.3, both Rønne bases back in) 69, both back.)
    public static void NothingHasFallenYet()
    {
        Assert.True(Rsr.bases.All(b => !b.captured), "nothing captured");
        foreach (string id in Gap.bases.Where(b => b.captured).Select(b => b.id))
            Assert.True(Rsr.Base(id).side == "blue" && Rsr.Side("blue").nations.Contains(Rsr.Base(id).nation), $"{id}: NATO's, flying {Rsr.Base(id).nation}");
        var objectives = Rsr.bases.Where(b => b.side == "blue" && !b.homeland && !b.IsObjectiveExemptFor("red")).Select(b => b.id).ToList();
        Assert.True(objectives.Count == 69 && !objectives.Contains("reykjavik_field") && objectives.Contains("bornholm") && objectives.Contains("ronne_field"), $"{objectives.Count} objectives");
        Assert.True(Rsr.bases.Where(b => b.side == "blue" && b.homeland).Select(b => b.id).OrderBy(x => x)
            .SequenceEqual(new[] { "greenwood", "halifax", "norfolk", "oceana" }), "North America");
        Assert.True(Rsr.landWar.startAreas.Count == 0 && Rsr.landWar.startCells.Count == 0 && Rsr.landWar.regions.All(r => r.startLine == null)
                    && Rsr.landWar.countries.Values.All(c => c.startOwner == null), "the start line is the borders");
        Assert.True(Rsr.territories["red"].All(t => !new[] { "Norway", "West Germany", "Jutland", "Bornholm" }.Contains(t.name)), "no conquests in red's territories");
    }

    // The war plan and the three landings of the first night.
    public static void TheWarPlanIsAsDesigned()
    {
        Assert.True(Rsr.warPlan.Select(e => (e.target, e.hours)).SequenceEqual(new[]
        {
            ("tromso", 0.0), ("copenhagen", 24.0), ("istanbul", 48.0), ("trondheim", 120.0), ("reykjavik", 240.0), ("souda_bay", 240.0),
        }), "the six orders");
        Assert.True(Rsr.invasions.Select(i => i.target).SequenceEqual(new[] { "tromso", "copenhagen", "istanbul" }) && Rsr.invasions.All(i => i.sailHours == 0), "three landing groups at sea");
        foreach (InvasionDefinition i in Rsr.invasions)
        {
            ForceDefinition landing = Rsr.forces.Single(f => f.name == i.landing), escort = Rsr.forces.Single(f => f.name == i.escort);
            Assert.True(landing.side == "red" && landing.at != null && escort.at != null && landing.at.SequenceEqual(escort.at), $"{i.landing}: at sea with its escort");
            int lift = landing.units.Select(ForceDefinition.ParseUnit).Sum(u => Rsr.ground.lift.TryGetValue(u.Unit, out int bn) ? bn * u.Count : 0);
            Assert.True(lift >= 5, $"{i.landing}: lifts {lift} battalions");
        }
    }

    // NATO at its first strength with three American carriers, red's fleet unchanged; every unit one of the game's; everyone at sea on
    // water its base reaches; every field holding its aircraft; no battle in the first minutes.
    public static void TheOrderOfBattleIsThePlans()
    {
        // ((Game 0.9) The UK's four squadrons, 36 aircraft: Nimrods at Lossiemouth and Luqa, Harriers at Lossiemouth, Vulcans at Akrotiri.)
        // ((The new start) 275 aircraft: Flottille 32F's six Super Frelons removed.)
        // ((1.0.1, the new starting air forces, about a third) NATO 54 aircraft (404 Squadron removed), the Soviets 45.)
        Assert.True(Count("blue", ForceType.Surface) == 181 && Count("blue", ForceType.Air) == 54, $"NATO {Count("blue", ForceType.Surface)} ships, {Count("blue", ForceType.Air)} aircraft");
        // ((1.0.4: fewer red boats in the oceans, in all four campaigns) Nine of red's ocean boats gone: 173.)
        Assert.True(Count("red", ForceType.Surface) == 173 && Count("red", ForceType.Air) == 45, $"red {Count("red", ForceType.Surface)} ships, {Count("red", ForceType.Air)} aircraft");
        var carriers = Rsr.forces.Where(f => f.side == "blue").SelectMany(f => f.units.Select(ForceDefinition.ParseUnit).Where(u => u.Unit == "usn_cv_forrestal_75").Select(u => f)).ToList();
        Assert.True(carriers.Count == 3 && carriers.Count(f => f.at != null) == 2 && carriers.Any(f => f.at == null && f.@base == "norfolk"), "Forrestal at Norfolk, two at sea");
        foreach (ForceDefinition f in Rsr.forces)
        {
            Assert.True(Rsr.Base(f.@base) != null && Rsr.Base(f.@base).side == f.side, $"{f.name}: at a base of its own side");
            foreach (string u in f.units)
            {
                string unit = ForceDefinition.ParseUnit(u).Unit;
                Assert.True(File.Exists(GameIni(f.type == ForceType.Air ? "aircraft" : "vessels", unit)), $"{f.name}: {unit} is one of the game's");
            }
        }
        string aground = string.Join("; ", Rsr.forces.Where(f => f.at != null)
            .Where(f => !Nav.IsNavigable(new GeoPoint(f.at[0], f.at[1])) || Nav.FindPath(At(Rsr.Base(f.@base)), new GeoPoint(f.at[0], f.at[1])) == null)
            .Select(f => $"{f.name} at {f.at[0]}, {f.at[1]}")
            .Concat(Rsr.patrols.SelectMany(p => p.points
                .Where(pt => !Nav.IsNavigable(new GeoPoint(pt[0], pt[1])) || Nav.FindPath(At(Rsr.Base(Rsr.forces.First(f => f.name == p.force).@base)), new GeoPoint(pt[0], pt[1])) == null)
                .Select(pt => $"{p.force}'s patrol at {pt[0]}, {pt[1]}"))));
        Assert.True(aground == "", "not on navigable water its base reaches: " + aground);
        foreach (var field in Rsr.forces.Where(f => f.type == ForceType.Air).GroupBy(f => Rsr.Base(f.@base)))
        {
            var based = field.SelectMany(f => f.units.Select(ForceDefinition.ParseUnit)).ToList();
            string model = field.Key.field.unit;
            int capacity = int.Parse(File.ReadLines(GameIni("land_units", model)).Select(l => l.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim()).First(l => l.StartsWith("AircraftCapacity=", StringComparison.Ordinal)).Substring(17).Trim());
            Assert.True(based.Sum(u => u.Count) <= capacity, $"{field.Key.id}: room for {based.Sum(u => u.Count)} aircraft ({capacity})");
            foreach (var (unit, _) in based)
            {
                string size = File.ReadLines(GameIni("aircraft", unit)).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Size=", StringComparison.Ordinal))?.Substring(5);
                Assert.True(size is not ("Large" or "VeryLarge") || FieldDefinition.TakesLarge(model), $"{field.Key.id}: {model} takes the {unit}");
            }
        }
        foreach (ForceDefinition f in Rsr.forces.Where(f => f.nation != null && f.type == ForceType.Air))
            foreach (string u in f.units)
            {
                string unit = ForceDefinition.ParseUnit(u).Unit;
                Assert.True(File.ReadLines(GameIni("aircraft", unit + "_squadrons")).Any(l => l.Trim() == "Nation=" + f.nation), $"{f.name}: the game has a {f.nation} squadron of {unit}");
            }
        // ((The new start) The 200 nm rule over the old 100 nm at sea, 60 nm with one in port and 25 nm for
        // submarines: no blue and red naval groups within 200 nm where either is at sea. Groups in port facing each other are still no battle:
        // the Kiel groups and Swinoujscie's 6. Flottille, 146 nm; Istanbul's Turkish Destroyer Flotilla and the three at Varna, 139 nm.)
        var ships = Rsr.forces.Where(f => f.type == ForceType.Surface).ToList();
        var close = new List<string>();
        foreach (ForceDefinition b in ships.Where(f => f.side == "blue"))
            foreach (ForceDefinition r in ships.Where(f => f.side == "red" && (f.at != null || b.at != null)))
            {
                double nm = GeoPoint.DistanceNm(Where(b), Where(r));
                if (nm < 200)
                    close.Add($"{b.name} and {r.name}, {nm:0} nm");
            }
        Assert.True(close.Count == 0, "met at the start: " + string.Join("; ", close));
    }

    // Two days of the war run headless with NATO as the AI: no battle in the first minutes, nothing raised, both sides still afloat, and the
    // three landing groups are the player's own to order (no AI task for them).
    public static void TheFirstTwoDaysRun()
    {
        var sim = new CampaignSim(StateFactory.Create(Rsr, new FixedCatalog()), Nav, new FixedCatalog());
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement == null, $"no battle at the start ({sim.State.PendingEngagement?.Announcement} at {sim.State.PendingEngagement?.Point})");
        foreach (string name in new[] { "Northern Fleet Landing Group", "Baltic Landing Group", "Black Sea Landing Group" })
            Assert.True(sim.State.TaskForces.Any(t => t.Name == name && t.SideId == "red" && t.AtSea), $"{name}: at sea");
        DateTime until = sim.State.Now.AddDays(2);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.Now >= until, "ran to the end");
        Assert.True(sim.State.TaskForces.Any(t => t.SideId == "red" && t.AtSea) && sim.State.TaskForces.Any(t => t.SideId == "blue"), "both sides afloat");
        Assert.True(sim.State.AiSides.ContainsKey("blue") && !sim.State.AiSides.ContainsKey("red"), "NATO is the AI, the Pact the player");
    }

    // (Vasylkiv as the stop) On the game's own data, an Su-15 regiment at Severomorsk-3 rebases to Saki and to Varna
    // Airport by way of Vasylkiv, near Kiev; with Vasylkiv not the Pact's, neither is within its legs (708 nm: Chkalovsk to Varna is 751).
    public static void AnSu15RebasesToTheBlackSeaByVasylkiv()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1972);
        var sim = new CampaignSim(StateFactory.Create(Rsr, catalog), Nav, catalog);
        const string su15 = "wp_su-15";
        var regiment = new Squadron { Id = sim.State.NextId(), Name = "Rebase Test Regiment", SideId = "red", BaseId = "severomorsk_3" };
        for (int i = 0; i < 4; i++)
            regiment.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = su15, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(regiment);
        double leg = sim.Rebases.LegNm(su15);
        Rebases.Choice To(string id) => sim.Rebases.Choices(regiment, su15, 4).First(c => c.Field?.id == id);
        foreach (string end in new[] { "saki", "varna_field" })
        {
            Rebases.Choice choice = To(end);
            Assert.True(choice.NoWay == null && choice.Stops.Contains("vasylkiv"), $"{end}: {choice.NoWay ?? choice.Way} (its leg {leg:0} nm)");
        }
        sim.State.BaseOwner["vasylkiv"] = "blue";
        foreach (string end in new[] { "saki", "varna_field" })
            Assert.True(To(end).NoWay != null, $"{end} without Vasylkiv: {To(end).Way}");
    }

    // (1.0.1 1972 anachronisms) A 1.0 save of 1972 holds a Lütjens' six Harpoons aboard and in her fit: as it loads they are taken off
    // (DatedWeapons.Withhold), so she rates without them, fires none in an auto-resolved fight and isn't rearmed with them in port; a refit's held
    // Harpoons go back to the port's stock, and a refit's or a ship on order's fit loses them too. ((1.0.1 clean-up) Its aircraft arming or aloft
    // with a Harpoon loadout take a period one; with a pooled catalogue a fit still naming Harpoons gives none, Fits.Contents.)
    public static void AnOlderSavesHarpoonsAreTakenOffAsItLoads()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1972);
        ShipSpec spec = catalog.Ship("fgs_ddg_lutjens");
        Assert.True(!spec.Ammo.ContainsKey("usn_rgm-84a") && spec.Ammo["usn_rim-66b"] == 34, "(her class of 1972: 34 SM-1, no Harpoon)");
        CampaignState state = StateFactory.Create(Rsr, catalog);
        // (Kiel's 1st Destroyer Squadron, as the start formed it.)
        TaskForce squadron = state.TaskForces.First(t => t.Ships.Count(s => s.UnitIni == "fgs_ddg_lutjens") >= 2);
        List<Hull> lutjenses = squadron.Ships.Where(s => s.UnitIni == "fgs_ddg_lutjens").ToList();
        Hull lutjens = lutjenses[0];
        bool Harpoon(string weapon) => weapon.StartsWith("usn_rgm-84") || weapon.StartsWith("usn_agm-84");
        // As a 1.0 save had her.
        lutjens.Ammo["usn_rgm-84a"] = 6;
        lutjens.Fit = new ShipFit();
        lutjens.Fit.Pools["WeaponMagazineMK13"] = new Dictionary<string, int> { ["usn_rim-66b"] = 34, ["usn_rgm-84a"] = 6 };
        // ((1.0.1 clean-up, package 4) And its aircraft: an A-6E arming AntiShip (Harpoons, Rockeyes), a P-3C aloft on Recon (a torpedo
        // spent) and one on AntiShip, as a 1.0 save had them (their loadouts in service from 1981 and 1979).)
        // (The A-6Es fly from the carriers; the clean-up reads the flight alone, so any of blue's squadrons stands in.)
        Squadron a6s = state.Squadrons.First(q => q.SideId == "blue");
        var arming = new PendingFlight { Id = state.NextId(), Callsign = "Old 1", SquadronId = a6s.Id, UnitIni = "usn_a-6e", LoadoutName = "AntiShip", ReadyAt = state.Now.AddMinutes(20) };
        arming.Weapons["usn_agm-84a"] = 4;
        arming.Weapons["usn_rockeye"] = 8;
        state.PendingFlights.Add(arming);
        AircraftSpec orion = catalog.Aircraft("usn_p-3c");
        Flight Aloft(string loadout, string name)
        {
            var flight = new Flight { Id = state.NextId(), Name = name, SideId = "blue", Nation = "USA", UnitIni = "usn_p-3c", LoadoutName = loadout,
                                      Position = state.Position(state.Definition.bases.First(b => state.OwnerOf(b.id) == "blue")) };
            foreach (var weapon in orion.Loadout(loadout).Weapons)
                flight.Weapons[weapon.Key] = weapon.Value;
            flight.MaxFuelNm = orion.RangeNm(orion.Loadout(loadout));
            flight.FuelNm = flight.MaxFuelNm * 0.8;
            state.Flights.Add(flight);
            return flight;
        }
        Flight recon = Aloft("Recon", "Old 2"), antiShip = Aloft("AntiShip", "Old 3");
        recon.Weapons["usn_mk44_air"] = 3;
        var sim = new CampaignSim(state, Nav, catalog);
        string Holds(IReadOnlyDictionary<string, int> weapons) => string.Join(", ", weapons.Select(e => $"{e.Key} {e.Value}"));
        Assert.True(arming.LoadoutName == "SEAD" && !arming.Weapons.Keys.Any(Harpoon) && arming.Weapons["usn_rockeye"] == 8,
            $"the A-6E arming: a period loadout, its Rockeyes kept ({arming.LoadoutName}: {Holds(arming.Weapons)})");
        Assert.True(recon.LoadoutName == "ASW" && !recon.Weapons.Keys.Any(Harpoon) && recon.Weapons["usn_mk44_air"] == 3 && recon.MaxFuelNm == orion.RangeNm(orion.Loadout("ASW")),
            $"the P-3C on Recon: ASW, what it had left ({recon.LoadoutName}: {Holds(recon.Weapons)})");
        Assert.True(antiShip.LoadoutName == "Empty" && antiShip.Weapons.Count == 0, $"the P-3C on AntiShip: nothing left ({antiShip.LoadoutName}: {Holds(antiShip.Weapons)})");
        state.PendingFlights.Remove(arming);
        state.Flights.Remove(recon);
        state.Flights.Remove(antiShip);
        Assert.True(!lutjens.Ammo.Keys.Any(Harpoon) && lutjens.Ammo["usn_rim-66b"] == 34, "none aboard after the load, her SM-1 as they were");
        Assert.True(!lutjens.Fit.Pools["WeaponMagazineMK13"].Keys.Any(Harpoon) && lutjens.Fit.Pools["WeaponMagazineMK13"]["usn_rim-66b"] == 34, "none in her fit");
        Assert.True(!Logistics.FullLoad(spec, lutjens).Keys.Any(Harpoon), "none in her full load");
        Assert.True(Ratings.Ship(catalog, spec, lutjens.Loadout, fit: lutjens.Fit) == Ratings.Ship(catalog, spec, lutjens.Loadout), "rated as her class without them");
        // ((1.0.1 clean-up, package 4) The snapshot's catalogue makes no pools, so a full load or a rating with a fit is the class's whatever
        // the fit names: the two checks above hold without Fits.Contents. A pooled catalogue: her Mk 13 as the game's catalogue makes it for the
        // campaign's year (StorePool.Year; in the game PoolRules.Year is the catalogue's weapons year, UnitCatalog.Stores, which these tests can't
        // reach), and a fit still naming her Harpoons (as if the clean-up had missed it): her full load and her rating hold none, and the port
        // below rearms none. The same pool with no year gives them: the case bites.)
        var mk13 = new StorePool { Id = "WeaponMagazineMK13", Kind = PoolKind.Magazine, System = "MK13", Cells = 40, Year = 1972 };
        mk13.Standard.Add(("usn_rim-66b", 34));
        spec.Pools[spec.LoadoutKey(lutjens.Loadout)] = new List<StorePool> { mk13 };
        ShipFit clean = lutjens.Fit.Copy();
        lutjens.Fit.Pools["WeaponMagazineMK13"]["usn_rgm-84a"] = 6;
        Dictionary<string, int> pooled = Logistics.FullLoad(spec, lutjens);
        Assert.True(!pooled.Keys.Any(Harpoon) && pooled["usn_rim-66b"] == 34, $"pooled: none in her full load ({string.Join(", ", pooled.Select(e => $"{e.Key} {e.Value}"))})");
        Assert.True(Ratings.Ship(catalog, spec, lutjens.Loadout, fit: lutjens.Fit) == Ratings.Ship(catalog, spec, lutjens.Loadout, fit: clean), "pooled: rated as without them");
        mk13.Year = 0;
        Assert.True(Logistics.FullLoad(spec, lutjens).TryGetValue("usn_rgm-84a", out int six) && six == 6, "(a pool with no year: her fit's Harpoons in her full load)");
        mk13.Year = 1972;

        // Auto-resolved against two Krivaks: no Harpoon fired.
        BattlePlan plan = new PlanBuilder(catalog).Ships("blue", "fgs_ddg_lutjens", 1, h =>
        {
            h.Ammo.Clear();
            foreach (KeyValuePair<string, int> e in lutjens.Ammo)
                h.Ammo[e.Key] = e.Value;
            h.Fit = lutjens.Fit;
        }).Ships("red", "wp_skr_krivak1", 2).Plan;
        string tag = plan.Units.First(u => u.SideId == "blue").Tag;
        foreach (int seed in Enumerable.Range(0, 10))
        {
            AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, seed);
            Assert.True(!(outcome.Fired.TryGetValue(tag, out Dictionary<string, int> fired) && fired.Any(f => Harpoon(f.Key) && f.Value > 0)), $"seed {seed}: no Harpoon fired");
        }

        // In port at Kiel, her SM-1 spent: rearmed with SM-1, never a Harpoon, the stock holding both (her pooled fit still naming them).
        Assert.True(!squadron.AtSea && state.OwnerOf(squadron.PortId) == "blue", "(in port, ours)");
        BaseStock stock = state.StockOf(squadron.PortId);
        stock.Add(SupplyClasses.KeyFor(catalog, "usn_rgm-84a"), 50);
        stock.Add(SupplyClasses.KeyFor(catalog, "usn_rim-66b"), 100);
        lutjens.Ammo["usn_rim-66b"] = 10;
        squadron.InPortSince = state.Now.AddHours(-24);
        state.ReplenishedThrough = state.Now.AddHours(-3);
        sim.Logistics.Update();
        Assert.True(lutjens.Ammo["usn_rim-66b"] > 10 && !lutjens.Ammo.Keys.Any(Harpoon), $"rearmed with SM-1 only ({string.Join(", ", lutjens.Ammo.Select(e => $"{e.Key} {e.Value}"))})");

        // A refit's held Harpoons back to her refit port's stock, its fit and a ship on order's without them (the clean-up itself, called again).
        Hull molders = lutjenses[1];
        molders.RefitPort = squadron.PortId;
        molders.RefitFit = new ShipFit();
        molders.RefitFit.Pools["WeaponMagazineMK13"] = new Dictionary<string, int> { ["usn_rim-66b"] = 30, ["usn_rgm-84a"] = 4 };
        molders.RefitHeld = new Dictionary<string, int> { ["usn_rgm-84a"] = 4, ["usn_rim-66b"] = 2 };
        var order = new BuildOrder { Id = state.NextId(), SideId = "blue", UnitIni = "fgs_ddg_lutjens", BaseId = squadron.PortId, Fit = molders.RefitFit.Copy() };
        state.BuildOrders.Add(order);
        string harpoons = SupplyClasses.KeyFor(catalog, "usn_rgm-84a");
        int had = stock.AmmoOf(harpoons);
        DatedWeapons.Withhold(state, catalog);
        Assert.True(!molders.RefitFit.Pools["WeaponMagazineMK13"].Keys.Any(Harpoon) && !order.Fit.Pools["WeaponMagazineMK13"].Keys.Any(Harpoon), "the refit's and the order's fits");
        Assert.True(molders.RefitHeld.Count == 1 && molders.RefitHeld["usn_rim-66b"] == 2 && stock.AmmoOf(harpoons) == had + 4, $"the held Harpoons back to the stock ({stock.AmmoOf(harpoons) - had})");
        state.BuildOrders.Remove(order);
    }

    // Every division stands on ground its own side holds on the first night: the 1972 borders.
    public static void EveryDivisionIsOnItsOwnGround()
    {
        LandMap land = LandMap.For(Rsr);
        var all = Rsr.landWar.divisions.Concat(Rsr.landWar.regions.SelectMany(r => r.divisions)).ToList();
        Assert.True(all.Count >= 247, $"{all.Count} divisions");
        Assert.True(all.All(d => d.strength == null || d.strength == 100), "at full strength");
        string wrong = string.Join("; ", all.Where(d => !(land.NearestCell(d.at[0], d.at[1], 30) is LandCell c && c.StartSide == d.side))
            .Select(d => $"{d.name} ({d.side}) at {d.at[0]}, {d.at[1]}: {land.NearestCell(d.at[0], d.at[1], 30)?.Country ?? "no land"}"));
        Assert.True(wrong == "", "off its own ground: " + wrong);
        Assert.True(all.All(d => d.corps == null || Rsr.landWar.Corps(d.corps) != null), "every corps known");
    }
}
