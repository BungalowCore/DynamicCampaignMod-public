using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework N5, strikes on depots hit twice: weight >= 200, stock 10 % x min(1, w/1000), output
// -25 % for 2 days to 75 %; the AI's bombers against the player's depots) Air strikes on supply depots and the bases their lanes
// supply (Sim/Lanes/DepotStrikes through Sim/BaseStrikes), the flow behind a damaged depot, the AI's strikes on depots and its defence of its
// own; and N4's two leftovers (a relief station on a gone lane, a lane raid with no lane left).
internal static class DepotStrikeTests
{
    // The test world with Yokosuka (blue) and Vladivostok (red) as supply depots, so each side has lanes; the Tu-16s' and B-52s' StrikeHeavy
    // (12 bombs of Power 28); no SAM site anywhere (every raider through: the weights are the bombs'); nothing at sea.
    private static void InWorld(Action<CampaignSim> test, params string[] depots)
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = TestWorld.NewSim(campaign =>
            {
                foreach (string id in depots.Length > 0 ? depots : new[] { "yokosuka", "vladivostok" })
                    campaign.Base(id).depot = true;
                campaign.ground.airDefence.Clear();
            });
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            sim.Lanes.Update();
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // `count` of the Cam Ranh Air Group's Tu-16s in the air over `baseId` with their StrikeHeavy (12 bombs each, Power 28: 336 an aircraft).
    private static Flight Badgers(CampaignSim sim, string baseId, int count)
    {
        Squadron group = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
        group.BaseId = "knevichi";
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Badger {sim.State.Flights.Count + 1}", SideId = "red", Nation = "Soviet", SquadronId = group.Id, UnitIni = "wp_tu-16k",
            LoadoutName = "StrikeHeavy", Position = sim.State.Position(sim.State.Definition.Base(baseId)), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
        };
        foreach (Airframe a in group.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(count))
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        flight.Weapons["bomb"] = 12 * flight.Airframes.Count;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Fill(CampaignSim sim, string baseId)
    {
        foreach (BaseDefinition b in sim.Invasions.Place(sim.State.Definition.Base(baseId)))
        {
            sim.State.StockOf(b.id).Clear();
            sim.State.StockOf(b.id).Add(sim.State.TargetOf(b.id));
        }
    }

    private static double PlaceFuel(CampaignSim sim, string baseId) => sim.Invasions.Place(sim.State.Definition.Base(baseId)).Sum(b => sim.State.StockOf(b.id).ShipFuelT + sim.State.StockOf(b.id).JetFuelT);

    // --- Stock -------------------------------------------------------------------------------------------------

    // A strike destroys StockShareMost x min(1, w / 1000) of its place's stock, nothing under 200: 2 % at 200, 5 % at 500, 10 % from 1,000.
    // Its fuel exactly that share, its weapons that share rounded by chance.
    public static void StockLostScalesWithTheWeight()
    {
        Assert.True(DepotStrikes.StockShare(199) == 0 && !DepotStrikes.Counts(199), "under 200: nothing");
        Assert.InRange(DepotStrikes.StockShare(200), 0.0199, 0.0201, "200: 2 %");
        Assert.InRange(DepotStrikes.StockShare(500), 0.0499, 0.0501, "500: 5 %");
        Assert.InRange(DepotStrikes.StockShare(1000), 0.0999, 0.1001, "1,000: 10 %");
        Assert.True(DepotStrikes.StockShare(5000) == DepotStrikes.StockShareMost, "10 % at most");
        var catalog = new FixedCatalog();
        var stock = new BaseStock { ShipFuelT = 1000, JetFuelT = 500 };
        stock.Add("bomb", 1000);
        double tonnes = DepotStrikes.Destroy(catalog, stock, 0.05, new Random(1));
        Assert.InRange(stock.ShipFuelT, 949.999, 950.001, "5 % of its ship fuel");
        Assert.InRange(stock.JetFuelT, 474.999, 475.001, "5 % of its jet fuel");
        Assert.InRange(stock.AmmoOf("bomb"), 949, 951, "about 5 % of its bombs");
        Assert.True(tonnes >= 75 - 1e-6, $"the tonnes destroyed counted ({tonnes:0.#} t)");

        InWorld(sim =>
        {
            // One Tu-16 (336) and four (1,344): 3.36 % and 10 % of Sasebo's stock.
            foreach (var (count, share) in new[] { (1, 0.0336), (4, 0.10) })
            {
                Fill(sim, "sasebo");
                double before = PlaceFuel(sim, "sasebo");
                sim.Strikes.Strike(Badgers(sim, "sasebo", count), sim.State.Definition.Base("sasebo"));
                Assert.InRange(PlaceFuel(sim, "sasebo"), before * (1 - share) - 0.01, before * (1 - share) + 0.01, $"{count} Tu-16: {share:P2} of the fuel destroyed");
                sim.State.StrikesTaken.Clear();
            }
        });
    }

    // --- Depot output ----------------------------------------------------------------------------------------

    // A strike that counts on a depot cuts its output 25 % for 2 days; the strikes stack to 75 %; a fourth replaces the cut that ends first
    // (extended); the cuts run out one by one (repair), and the record is forgotten once the AI's defence time is over too.
    public static void OutputCutsStackToThreeQuartersAndAreRepaired()
    {
        InWorld(sim =>
        {
            CampaignState state = sim.State;
            BaseDefinition yokosuka = state.Definition.Base("yokosuka");
            DateTime start = state.Now;
            Assert.True(DepotStrikes.CutOf(state, "yokosuka") == 0 && DepotStrikes.RepairedAt(state, "yokosuka") == null, "whole");
            Assert.InRange(DepotStrikes.Hit(state, yokosuka), 0.2499, 0.2501, "one strike: 25 %");
            state.Now = start.AddHours(6);
            Assert.InRange(DepotStrikes.Hit(state, yokosuka), 0.4999, 0.5001, "two: 50 %");
            state.Now = start.AddHours(12);
            Assert.InRange(DepotStrikes.Hit(state, yokosuka), 0.7499, 0.7501, "three: 75 %");
            state.Now = start.AddHours(18);
            Assert.InRange(DepotStrikes.Hit(state, yokosuka), 0.7499, 0.7501, "four: still 75 %");
            Assert.True(DepotStrikes.RepairedAt(state, "yokosuka") == start.AddHours(18 + DepotStrikes.CutHours), "whole again 2 days after the last");
            Assert.True(state.SeaLanes.DepotDamage["yokosuka"].Until.Count == 3, "three cuts kept, the first replaced");
            state.Now = start.AddHours(6 + DepotStrikes.CutHours + 0.1);
            Assert.InRange(DepotStrikes.CutOf(state, "yokosuka"), 0.4999, 0.5001, "the second's cut over: 50 %");
            state.Now = start.AddHours(18 + DepotStrikes.CutHours + 0.1);
            Assert.True(DepotStrikes.CutOf(state, "yokosuka") == 0 && DepotStrikes.RepairedAt(state, "yokosuka") == null, "repaired");
            Assert.True(DepotStrikes.StruckLately(state, "yokosuka"), "(struck within 3 days: the AI would still defend it)");
            DepotStrikes.Tidy(state);
            Assert.True(state.SeaLanes.DepotDamage.ContainsKey("yokosuka"), "kept while the defence lasts");
            state.Now = start.AddHours(18 + DepotStrikes.DefendHours + 0.1);
            DepotStrikes.Tidy(state);
            Assert.True(!state.SeaLanes.DepotDamage.ContainsKey("yokosuka"), "then forgotten");
            // A strike on a destination base (not a depot): no cut.
            DepotStrikes.Hit(state, yokosuka);
            state.BaseOwner["yokosuka"] = "red";
            Assert.True(DepotStrikes.CutOf(state, "yokosuka") == 0, "a captured depot leaves its damage behind");
        });
    }

    // A strike on a depot through BaseStrikes: its stock and its output both, told to both sides ("about 2,000 t of stock destroyed, Yokosuka
    // depot's output −25 % for 2 days"); a second within the 2 days tells the cut in all.
    public static void ADepotStrikeIsToldToBothSides()
    {
        InWorld(sim =>
        {
            Fill(sim, "yokosuka");
            BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
            double before = PlaceFuel(sim, "yokosuka");
            string summary = sim.Strikes.Strike(Badgers(sim, "yokosuka", 4), yokosuka);
            Assert.InRange(PlaceFuel(sim, "yokosuka"), before * 0.9 - 0.01, before * 0.9 + 0.01, "10 % of its stock destroyed");
            Assert.InRange(DepotStrikes.CutOf(sim.State, "yokosuka"), 0.2499, 0.2501, "its output cut 25 %");
            Assert.True(summary.StartsWith("Air strike on Yokosuka:") && summary.Contains("of stock destroyed") && summary.Contains("Yokosuka depot's output −25 % for 2 days"),
                        $"the summary: {summary}");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text == summary) && sim.State.Messages.Any(m => m.SideId == "red" && m.Text.EndsWith(summary)),
                        "told to both sides");
            sim.State.StrikesTaken.Clear();
            string second = sim.Strikes.Strike(Badgers(sim, "yokosuka", 2), yokosuka);
            Assert.True(second.Contains("−50 % in all until"), $"the second tells the cut in all: {second}");
            // A lone Tu-16 dropping half its load (168): too light to count.
            sim.State.StrikesTaken.Clear();
            Flight light = Badgers(sim, "yokosuka", 1);
            light.Weapons["bomb"] = 6;
            double held = PlaceFuel(sim, "yokosuka");
            string third = sim.Strikes.Strike(light, yokosuka);
            Assert.True(PlaceFuel(sim, "yokosuka") == held && DepotStrikes.StrikesOn(sim.State, "yokosuka") == 2 && !third.Contains("stock destroyed"), $"under 200: nothing ({third})");
        });
    }

    // --- The flow ------------------------------------------------------------------------------------------------

    // Pacific 1985 with the tests' plain catalogue, no aircraft and nothing at sea, its destinations empty (asks on every lane).
    private static CampaignSim Pacific()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        _pacificNav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _pacificNav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.Lanes.Update();
        foreach (BaseDefinition b in Supply.Destinations(sim.State, "blue"))
        {
            BaseStock stock = sim.State.StockOf(b.id);
            foreach (string ammo in stock.Ammo.Keys.ToList())
                stock.Ammo[ammo] = 0;
            stock.ShipFuelT = stock.JetFuelT = 0;
        }
        sim.Flow.Invalidate();
        return sim;
    }

    private static NavGrid _pacificNav;

    // A struck depot's lanes: their capacity cut by its cut, their strain up by as much, each delivery (1 - cut) of what it would carry; the
    // other depots' lanes unchanged.
    public static void TheFlowIsCutBehindADamagedDepot()
    {
        CampaignSim sim = Pacific();
        List<LaneFlowRow> rows = sim.Flow.FlowOf("blue").Rows;
        LaneFlowRow row = rows.Where(r => r.From.id == "pearl_harbor" && !r.Lane.TopUp && r.AvailT > 0 && r.CapacityT > 0).OrderByDescending(r => r.AvailT).First();
        foreach (LaneSegment segment in row.Lane.Segments)
            sim.Lanes.StateOf(segment).Quality = 100;
        double capacity = row.CapacityT, strain = row.Strain, avail = row.AvailT;
        Dictionary<string, double> others = rows.Where(r => r.From.id != "pearl_harbor").ToDictionary(r => r.Lane.Key, r => r.CapacityT);
        Assert.True(others.Count > 0, "(the other lanes to compare: Yokosuka no depot, Pearl Harbor struck)");
        DepotStrikes.Hit(sim.State, sim.State.Definition.Base("pearl_harbor"));
        sim.Flow.Invalidate();
        LaneFlowRow cut = sim.Flow.RowOf(row.Lane.Key);
        Assert.True(Math.Abs(cut.OutputCut - 0.25) < 1e-9, "its depot's cut");
        Assert.InRange(cut.CapacityT, capacity * 0.75 * 0.999, capacity * 0.75 * 1.001, "its capacity 75 %");
        Assert.InRange(cut.Strain, strain / 0.75 * 0.999, strain / 0.75 * 1.001, "its strain up by as much");
        Assert.True(sim.Flow.FlowOf("blue").Rows.Where(r => others.ContainsKey(r.Lane.Key)).All(r => Math.Abs(r.CapacityT - others[r.Lane.Key]) < 1e-6 && r.OutputCut == 0),
                    "the other depots' lanes unchanged");
        foreach (var entry in sim.State.SeaLanes.Deliveries)
        {
            entry.Value.Next = entry.Key == row.Lane.Key ? sim.State.Now.AddMinutes(1) : sim.State.Now.AddDays(10);
            entry.Value.Last = entry.Key == row.Lane.Key ? sim.State.Now.AddHours(-6) : sim.State.Now;
        }
        double carried = -1;
        sim.Flow.Delivered += (lane, got, tonnes) => { if (lane.Key == row.Lane.Key) carried = tonnes; };
        sim.Advance(sim.State.Now.AddMinutes(2));
        double whole = Math.Min(avail, capacity * 6 / 24);
        Assert.InRange(carried, whole * 0.75 * 0.98, whole * 0.75 * 1.02, $"the delivery 75 % of what it would carry ({carried:0} of {whole:0} t)");
    }

    // A strike on a destination base (not a depot): its stock only; its lane's capacity (its intake) unchanged, no depot cut.
    public static void ADestinationLosesStockNotIntake()
    {
        InWorld(sim =>
        {
            Fill(sim, "sasebo");
            LaneFlowRow before = sim.Flow.RowOf(sim.State.Definition.Base("sasebo"));
            Assert.True(before != null && before.From.id == "yokosuka", "(Sasebo is supplied from Yokosuka)");
            double capacity = before.CapacityT, fuel = PlaceFuel(sim, "sasebo");
            sim.Strikes.Strike(Badgers(sim, "sasebo", 4), sim.State.Definition.Base("sasebo"));
            sim.Flow.Invalidate();
            LaneFlowRow after = sim.Flow.RowOf(sim.State.Definition.Base("sasebo"));
            Assert.InRange(PlaceFuel(sim, "sasebo"), fuel * 0.9 - 0.01, fuel * 0.9 + 0.01, "10 % of its stock destroyed");
            Assert.True(sim.State.SeaLanes.DepotDamage.Count == 0 && after.OutputCut == 0, "no depot cut");
            Assert.True(after.CapacityT >= capacity - 1e-6, $"its intake unchanged ({after.CapacityT:0.#} t a day, {capacity:0.#} before)");
        });
    }

    // --- The AI ----------------------------------------------------------------------------------------------------

    // The AI's bombers strike the player's depots: with no strike on a depot last, the depots first (Tsoying's in reach of the
    // Tu-16s at Longtian); after one, the fields and ports it knows of first (taking turns).
    public static void TheAiStrikesThePlayersDepots()
    {
        InWorld(sim =>
        {
            SideAiState red = BaseDefenceTests.Red(sim);
            // (Without the fog: the AI knows the 18th TFW's aircraft at Ching Chuan Kang, a field it may strike for its own sake.)
            sim.State.Definition.fogOfWar = false;
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            badgers.BaseId = "longtian";
            sim.State.StockOf("longtian").Add("bomb", 500);
            sim.State.StockOf("longtian").JetFuelT += 1000;
            sim.State.Squadrons.First(s => s.Name == "18th TFW").BaseId = "ching_chuan_kang";
            AirMissionTask Plan()
            {
                DailyStrikeTests.AnyTimeToday(sim);
                red.LastBaseStrike = DateTime.MinValue;
                red.Tasks.RemoveAll(t => t is AirMissionTask a && a.SquadronId == badgers.Id);
                foreach (PendingFlight arming in sim.State.PendingFlights.Where(p => p.SquadronId == badgers.Id).ToList())
                    sim.Air.Cancel(arming);
                foreach (Flight f in sim.State.Flights.Where(f => f.SquadronId == badgers.Id).ToList())
                    sim.State.Flights.Remove(f);
                foreach (Airframe a in badgers.Airframes)
                    a.Status = AirframeStatus.Ready;
                red.SquadronFlew.Remove(badgers.Id);
                red.NextPlan = sim.State.Now;
                sim.Advance(sim.State.Now.AddMinutes(1));
                return red.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.StrikeBase && t.SquadronId == badgers.Id);
            }
            AirMissionTask first = Plan();
            Assert.True(first != null && first.BaseId == "tsoying", $"the player's depot first ({first?.BaseId}; tasks: {string.Join(" | ", red.Tasks.Select(t => t.Describe(sim.State)))})");
            Assert.True(red.StruckBases.ContainsKey("tsoying") && red.LastBaseStrikeDepot, "remembered, and that it was a depot");
            // A day on: its last strike was on a depot, so the field it knows aircraft at comes first.
            red.StruckBases.Remove("tsoying");
            AirMissionTask second = Plan();
            Assert.True(second != null && second.BaseId != "tsoying" && !sim.State.Definition.Base(second.BaseId).depot,
                        $"then a field or port, taking turns ({second?.BaseId})");
        }, "yokosuka", "tsoying", "vladivostok");
    }

    // A depot of the AI's struck within 3 days keeps a fighter pair on patrol over it; none before it is struck.
    public static void TheAiDefendsAStruckDepot()
    {
        InWorld(sim =>
        {
            SideAiState red = BaseDefenceTests.Red(sim);
            Squadron interceptors = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
            interceptors.BaseId = "knevichi";
            sim.State.StockOf("knevichi").Add("aam", 200);
            sim.State.StockOf("knevichi").JetFuelT += 1000;
            GeoPoint vladivostok = sim.State.Position(sim.State.Definition.Base("vladivostok"));
            bool Patrolled() => red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, vladivostok) <= Commander.DepotCapNm);
            red.NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(!Patrolled(), "not struck: no patrol over it");
            DepotStrikes.Hit(sim.State, sim.State.Definition.Base("vladivostok"));
            red.NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(Patrolled(), $"struck: a fighter patrol over it ({string.Join(" | ", red.Tasks.Select(t => t.Describe(sim.State)))})");
            AirMissionTask cap = red.Tasks.OfType<AirMissionTask>().First(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, vladivostok) <= Commander.DepotCapNm);
            Assert.True(cap.Count == Commander.DepotCapFighters, "a pair");
            int caps = red.Tasks.OfType<AirMissionTask>().Count(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, vladivostok) <= Commander.DepotCapNm);
            red.NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(red.Tasks.OfType<AirMissionTask>().Count(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, vladivostok) <= Commander.DepotCapNm) == caps,
                        "one patrol, not one a round");
        });
    }

    // --- The save ----------------------------------------------------------------------------------------------------

    // The depots' damage saves and loads (a field with a default: no format change).
    public static void DepotDamageSavesAndLoads()
    {
        InWorld(sim =>
        {
            BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
            DepotStrikes.Hit(sim.State, yokosuka);
            DepotStrikes.Hit(sim.State, yokosuka);
            var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Depots", CampaignTime = sim.State.Now };
            string saved = CampaignSave.Write(sim.State, header);
            CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
            Assert.True(loaded != null && refused == null, $"loaded ({refused})");
            Assert.True(loaded.SeaLanes.DepotDamage.TryGetValue("yokosuka", out DepotDamage damage) && damage.SideId == "blue" && damage.Until.Count == 2
                        && damage.LastHit == sim.State.Now, "its record");
            Assert.InRange(DepotStrikes.CutOf(loaded, "yokosuka"), 0.4999, 0.5001, "its cut read back");
            Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
            Assert.True(CampaignSave.FormatVersion == 6, "no format change (6 since rework P1)");
        });
    }

    // --- N4's leftovers ------------------------------------------------------------------------------------------------

    // A relief station on a lane that is gone: the relief is refused (Reliefs then ends the station).
    public static void AReliefOnAGoneLaneIsRefused()
    {
        CampaignSim sim = TestWorld.NewSim();
        var station = new ReliefStation { Id = sim.State.NextId(), Mission = new GroupMission { Kind = MissionKind.Cover, SegmentId = "no-such-segment", Point = new GeoPoint(35, 140) } };
        var flight = new Flight { Id = sim.State.NextId(), Name = "Relief", SideId = "blue" };
        Assert.True(sim.Missions.Relieve(flight, station) == "the lane it covered is gone", "refused (the backstop)");
        // And the station ends in its own step, before a relief is armed.
        var kept = new ReliefStation { Id = sim.State.NextId(), BaseId = "kadena", UnitIni = "usaf_f-15c", Count = 2,
                                       Mission = new GroupMission { Kind = MissionKind.Search, SegmentId = "no-such-segment", Point = new GeoPoint(26, 128) } };
        sim.State.ReliefStations.Add(kept);
        int arming = sim.State.PendingFlights.Count;
        sim.Reliefs.Update();
        Assert.True(!sim.State.ReliefStations.Contains(kept) && sim.State.PendingFlights.Count == arming, "the station ended, no relief armed");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("relief ended (the lane it covered is gone)")), "told why");
    }

    // (N5) Stock as the runway and the parked aircraft: 10 % at most a place in a 24 h strike window, however the
    // strikes are split. Two of 1,344 (four Tu-16s each) within it: 10 % in all, not 19 %; two halves (672 each): 6.72 % then 10 % in all;
    // a day later, a new window: 10 % again.
    public static void StockLossIsCappedByTheStrikeWindow()
    {
        InWorld(sim =>
        {
            BaseDefinition sasebo = sim.State.Definition.Base("sasebo");
            void Ready()
            {
                foreach (Airframe a in sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group").Airframes)
                    a.Status = AirframeStatus.Ready;
            }
            Fill(sim, "sasebo");
            double full = PlaceFuel(sim, "sasebo");
            sim.Strikes.Strike(Badgers(sim, "sasebo", 4), sasebo);
            Assert.InRange(PlaceFuel(sim, "sasebo"), full * 0.9 - 0.01, full * 0.9 + 0.01, "the first: 10 %");
            Ready();
            sim.State.Now = sim.State.Now.AddHours(3);
            string second = sim.Strikes.Strike(Badgers(sim, "sasebo", 4), sasebo);
            Assert.InRange(PlaceFuel(sim, "sasebo"), full * 0.9 - 0.01, full * 0.9 + 0.01, $"the second within the window: nothing more ({second})");
            sim.State.StrikesTaken.Clear();
            Fill(sim, "sasebo");
            Ready();
            sim.Strikes.Strike(Badgers(sim, "sasebo", 2), sasebo);
            Assert.InRange(PlaceFuel(sim, "sasebo"), full * (1 - 0.0672) - 0.01, full * (1 - 0.0672) + 0.01, "a half strike: 6.72 %");
            Ready();
            sim.Strikes.Strike(Badgers(sim, "sasebo", 2), sasebo);
            Assert.InRange(PlaceFuel(sim, "sasebo"), full * 0.9 - 0.01, full * 0.9 + 0.01, "the other half: 10 % in all");
            sim.State.Now = sim.State.Now.AddHours(BaseStrikes.WindowHours + 1);
            double before = PlaceFuel(sim, "sasebo");
            Ready();
            sim.Strikes.Strike(Badgers(sim, "sasebo", 4), sasebo);
            Assert.InRange(PlaceFuel(sim, "sasebo"), before * 0.9 - 0.01, before * 0.9 + 0.01, "a new window: 10 % again");
        });
    }

    // (N5) Any attack on a depot starts the AI's defence of it: one too light to count (no stock lost, no cut) puts
    // a fighter pair over it as a strike that counts does; 3 days on it is over and forgotten.
    public static void AnyAttackOnADepotStartsItsDefence()
    {
        InWorld(sim =>
        {
            SideAiState red = BaseDefenceTests.Red(sim);
            Squadron interceptors = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
            interceptors.BaseId = "knevichi";
            sim.State.StockOf("knevichi").Add("aam", 200);
            sim.State.StockOf("knevichi").JetFuelT += 1000;
            BaseDefinition vladivostok = sim.State.Definition.Base("vladivostok");
            Fill(sim, "vladivostok");
            // A B-52 dropping 6 bombs (168): under 200.
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            wing.BaseId = "kadena";
            Airframe buff = wing.Airframes.First(a => a.Status == AirframeStatus.Ready);
            buff.Status = AirframeStatus.Airborne;
            var flight = new Flight { Id = sim.State.NextId(), Name = "Buff 1", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = "usaf_b-52g", LoadoutName = "StrikeHeavy",
                                      Position = sim.State.Position(vladivostok), SpeedKnots = 450, FuelNm = 6000, MaxFuelNm = 6000 };
            flight.Airframes.Add(buff);
            flight.Weapons["bomb"] = 6;
            sim.State.Flights.Add(flight);
            double fuel = PlaceFuel(sim, "vladivostok");
            sim.Strikes.Strike(flight, vladivostok);
            Assert.True(PlaceFuel(sim, "vladivostok") == fuel && DepotStrikes.CutOf(sim.State, "vladivostok") == 0, "too light: no stock lost, no cut");
            Assert.True(DepotStrikes.StruckLately(sim.State, "vladivostok"), "but attacked: its defence starts");
            GeoPoint at = sim.State.Position(vladivostok);
            red.NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Cap && GeoPoint.DistanceNm(t.Point, at) <= Commander.DepotCapNm),
                        $"a fighter patrol over it ({string.Join(" | ", red.Tasks.Select(t => t.Describe(sim.State)))})");
            sim.State.Now = sim.State.Now.AddHours(DepotStrikes.DefendHours + 1);
            DepotStrikes.Tidy(sim.State);
            Assert.True(!DepotStrikes.StruckLately(sim.State, "vladivostok") && !sim.State.SeaLanes.DepotDamage.ContainsKey("vladivostok"), "3 days on: over, forgotten");
        });
    }

    // A strike that counts invalidates the flow: read during a pause, the struck depot's lanes show the cut at once.
    public static void AStrikeRefreshesTheFlow()
    {
        InWorld(sim =>
        {
            LaneFlowRow before = sim.Flow.FlowOf("blue").Rows.First(r => r.From.id == "yokosuka");
            Fill(sim, "yokosuka");
            sim.Strikes.Strike(Badgers(sim, "yokosuka", 4), sim.State.Definition.Base("yokosuka"));
            LaneFlowRow after = sim.Flow.FlowOf("blue").Rows.First(r => r.Lane.Key == before.Lane.Key);
            Assert.True(Math.Abs(after.OutputCut - 0.25) < 1e-9,"the flow worked out again, the cut in it");
        });
    }

    // A raid on the lanes into a port no enemy lane runs into any more is withdrawn (cancelled: no penalty), not failed at its deadline.
    public static void ALaneRaidWithNoLaneLeftIsWithdrawn()
    {
        // (The plain test world has no depots, so no lanes at all.)
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        var raid = new AdmiraltyOrder { Id = state.NextId(), SideId = state.PlayerSideId, Kind = OrderKind.Interdict, OnLanes = true, Title = "Raid the lanes into Nakhodka",
                                        Status = OrderStatus.Active, BaseId = "nakhodka", Required = 500, PenaltyRenown = 15, Issued = state.Now, Deadline = state.Now.AddDays(5) };
        state.AdmiraltyOrders.Add(raid);
        int renown = state.RenownOf(state.PlayerSideId);
        sim.Advance(state.Now.AddMinutes(20));
        Assert.True(raid.Status == OrderStatus.Cancelled, $"withdrawn ({raid.Status})");
        Assert.True(state.RenownOf(state.PlayerSideId) == renown, "no renown lost");
        Assert.True(state.Messages.Any(m => m.Text.StartsWith("Admiralty order withdrawn: Raid the lanes into Nakhodka")), "told");
    }

    // --- The probe ------------------------------------------------------------------------------------------------------

    // (The N5 report) One strike of each typical weapon, all through, on Yokosuka in Pacific 1985 at its start (the game's units of 1985):
    // the weight, the stock lost and the output cut on its lanes. Printed.
    public static void ProbeTypicalStrikesOnADepot()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = _pacificNav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        IUnitCatalog catalog = SnapshotCatalog.Load(definition.start.Year);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
        sim.Lanes.Update();
        BaseDefinition yokosuka = definition.Base("yokosuka");
        double stockT = sim.Invasions.Place(yokosuka).Sum(b => DepotStrikes.TonnesOf(catalog, sim.State.StockOf(b.id)));
        double capacity = sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "yokosuka").Sum(r => r.CapacityT);
        double output = sim.Flow.OutputOf(yokosuka);
        var strikes = new (string What, string Weapon, int Count)[]
        {
            ("4 Tomahawk (TLAM-C)", "usn_rgm-109c", 4), ("8 Tomahawk (TLAM-C)", "usn_rgm-109c", 8), ("4 SS-N-3 (an Echo II's salvo is 8)", "wp_ss-n-3", 4),
            ("1 AS-4 (a lone Backfire)", "wp_as-4b", 1), ("4 AS-4 (4 Tu-22M, 1 each)", "wp_as-4b", 4), ("12 AGM-86C (1 B-52G)", "usaf_agm-86c", 12),
            ("24 AGM-86C (2 B-52G)", "usaf_agm-86c", 24), ("48 Mk 82 (4 A-6E)", "usn_mk-82", 48), ("24 FAB-500 (4 Tu-16, 6 each)", "wp_fab-500", 24),
        };
        Console.WriteLine($"    Yokosuka (Pacific 1985 start): {stockT:N0} t held (with its place), output {output:N0} t a day, its lanes' capacity {capacity:N0} t a day");
        Console.WriteLine($"    {"strike",-36} {"weight",7} {"stock lost",11} {"t",8} {"output",8} {"lanes t/day lost",17}");
        foreach (var (what, weapon, count) in strikes)
        {
            WeaponSpec spec = catalog.Weapon(weapon);
            Assert.True(spec != null && spec.Power > 0, $"(the game's {weapon})");
            double w = count * spec.Power, share = DepotStrikes.StockShare(w);
            double cut = DepotStrikes.Counts(w) ? DepotStrikes.CutPerStrike : 0;
            Console.WriteLine($"    {what,-36} {w,7:0} {share,11:P1} {share * stockT,8:N0} {(cut > 0 ? $"−{cut:P0}" : "none"),8} {capacity * cut,17:N0}");
        }
        // One real strike's cut on the flow: the lanes' capacity after one depot strike.
        DepotStrikes.Hit(sim.State, yokosuka);
        sim.Flow.Invalidate();
        double after = sim.Flow.FlowOf("blue").Rows.Where(r => r.From.id == "yokosuka").Sum(r => r.CapacityT);
        Console.WriteLine($"    after one strike that counts: Yokosuka's lanes {after:N0} t a day ({after / Math.Max(1e-9, capacity):P0})");
        Assert.InRange(after, capacity * 0.75 - 1e-6, capacity * 0.75 + 1e-6, "one strike: 75 % of its lanes' capacity");
    }
}
