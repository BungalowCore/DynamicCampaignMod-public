using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package R) Red Storm Rising's NATO on the real campaign, the Pact played: the data resolves for
// the game master (R0); the crossings from Norfolk and Halifax (R1); the troop convoys that carry the land war's US REFORGER and North Norway
// reinforcements (R2); the other campaigns unchanged.
internal static class RedStormNatoTests
{
    private const string Rsr = "atlantic_1972_red_storm_rising", Red = "red", Blue = "blue", Reforger = "US REFORGER", Norway = "NATO North Norway";

    // The Pact played, NATO taken over now, the intel cleared, the Pact's groups at sea home and its flights gone (nothing of his near
    // America), a clear minute at Norfolk and Halifax.
    private static CampaignSim World(Action<CampaignDefinition> change = null, bool newRules = true)
    {
        CampaignSim sim = Start(change, newRules);
        sim.State.Intel.Clear();
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == Red && t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.State.Flights.RemoveAll(f => f.SideId == Red);
        SideAiState ai = sim.AI.Memory(Blue);
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        // (As Cast.KeepLanesRed keeps them at the takeover: Halifax's lanes read red from the start, which starves nothing.)
        ai.LanesRedAtTakeover = sim.State.Definition.bases.Where(b => sim.State.LanesRed?.Invoke(b.id) == true).Select(b => b.id).ToList();
        for (int i = 0; i < 48 && new[] { "norfolk", "halifax" }.Any(id => sim.AI.Cast.MakeInPortRefusal(Blue, sim.State.Base(id)) != null); i++)
            sim.State.Now = sim.State.Now.AddMinutes(30);
        return sim;
    }

    // As GameMasterWorlds.Start, the game's new rules on (the land war runs: StartOptions.NewRules).
    // (`newRules` false: a game started under the classic rules, no land war.)
    private static CampaignSim Start(Action<CampaignDefinition> change = null, bool newRules = true)
    {
        CampaignDefinition definition = GameMasterWorlds.Def(Rsr);
        definition.fogOfWar = true;
        change?.Invoke(definition);
        IUnitCatalog catalog = RatingsTests.CatalogOf(1972);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Red, NewRules = newRules }), GameMasterWorlds.Nav(Rsr), catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static SideAiState Nato(CampaignSim sim) => sim.AI.Memory(Blue);

    // A red group at sea at `at` (the first of the Pact's warship groups).
    private static TaskForce RedAt(CampaignSim sim, GeoPoint at, int skip = 0)
    {
        TaskForce group = sim.State.TaskForces.Where(t => t.SideId == Red && t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)))
            .Skip(skip).First();
        return GameMasterWorlds.AtSea(sim, group.Name, sim.Orders.Nav.OpenWaterNear(at, 120, NavGrid.OpenWaterDepthM) ?? at);
    }

    // The next peak forecast within the crossing's lead, the first peak over.
    private static void LeadReached(CampaignSim sim)
    {
        RhythmState r = Nato(sim).Rhythm;
        r.Peaks = 1;
        r.LastPeakDue = sim.State.Now.AddDays(-2);
        r.Peak = new Peak { Due = sim.State.Now.AddHours(2), Region = "north_sea", Factor = 2, PlannedAt = sim.State.Now, AimAtDue = true };
    }

    // --- R0 -----------------------------------------------------------------------------------------------------------------------------

    // (R0) The rhythm runs for NATO: its 12 sea regions are sectors of the baked map, each in one NATO fleet; NATO is the game master's side;
    // every id the crossings and the troop convoys name resolves; the takeover comes at the first plan. Prints which NATO regions are open
    // ocean for the cast.
    public static void RedStormRisingsSeaRegionsResolveForEveryRule()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Assert.True(Rhythm.Paced(state) && Cast.GameMasterSide(state, Blue) && !Cast.GameMasterSide(state, Red), "NATO the game master's, the regions paced");
        List<string> sectors = state.Sectors.SectorIds.ToList();
        Assert.True(sectors.Count == 12, $"12 sea regions ({string.Join(", ", sectors)})");
        foreach (string region in sectors)
            Assert.True(sim.AI.Cast.MiddleOf(region) is GeoPoint middle && Rhythm.RegionKey(state, middle) == region, $"{region}: found on the baked map");
        AiDefinition ai = state.Definition.ai;
        Assert.True(ai.crossTo.Count == 6 && ai.crossTo.All(sectors.Contains) && !ai.crossTo.Any(r => r.Contains("med") || r == "black_sea"),
                    $"the crossing regions: six, northern European waters only ({string.Join(", ", ai.crossTo)})");
        Assert.True(ai.crossFrom.SequenceEqual(new[] { "norfolk", "halifax" }) && ai.crossFrom.All(id => state.Base(id)?.kind == BaseKind.NavalBase && state.OwnerOf(id) == Blue),
                    "Norfolk, else Halifax: NATO naval bases");
        Assert.True(Cast.CrossingNavies(state).OrderBy(n => n).SequenceEqual(new[] { "Canada", "US" }), "the crossing navies: the US and Canada");
        var crossing = GroupTemplates.Of(state, Blue).Where(t => Cast.CrossingTemplate(state, t)).Select(t => t.id).OrderBy(id => id).ToList();
        Assert.True(crossing.SequenceEqual(new[] { "us_cv", "us_sag" }), $"crossing templates ({string.Join(", ", crossing)})");
        // ((Fix: REFORGER is one exception built on top, a feature of that campaign; no REFORGER after week 1)
        // The troop convoy schedules went: REFORGER is a wave of 20 in the Central Front's first 7 days, no convoy; North Norway's is gone.)
        FrontReinforcementDefinition reforger = state.Definition.Reinforcement(Reforger);
        Assert.True(reforger != null && reforger.wave && reforger.count == 20 && reforger.days == 7 && !reforger.byConvoy && reforger.from == null
                    && state.Definition.Reinforcement(Norway) == null && state.Definition.Reinforcements.Count() == 1, "REFORGER: the one wave, 20 in 7 days, no convoy");
        Console.WriteLine("    NATO open ocean: " + string.Join(", ", sectors.Where(s => !sim.AI.Cast.OwnWaters(Blue, s))));
        SideAiState nato = sim.AI.Memory(Blue);
        sim.AI.Cast.Run(Blue, nato);
        Assert.True(nato.TakenOver, "NATO taken over at its first plan (no opening landings)");
    }

    // --- R1, crossings ---------------------------------------------------------------------------------------------------------------------

    // (R1) The lead reached: a crossing made in port at Norfolk through the port test (unseen), a US carrier or surface action group with its
    // crossing task; a step on it sails, for a NATO naval base in the crossing regions. The first peak gets none (nothing can have crossed).
    public static void ACrossingIsMadeAtNorfolkUnseenAndSails()
    {
        CampaignSim first = World();
        LeadReached(first);
        Nato(first).Rhythm.Peaks = 0;
        first.AI.Rhythm.Crossings(Blue, Nato(first));
        Assert.True(first.AI.Rhythm.CrossingsMade == 0 && Nato(first).Crossing.Records.Count == 0, "before the first peak is over: no crossing");

        CampaignSim sim = World();
        Assert.True(sim.AI.Cast.MakeInPortRefusal(Blue, sim.State.Base("norfolk")) == null, "Norfolk unseen now");
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        CrossingRecord record = Nato(sim).Crossing.Records.SingleOrDefault();
        TaskForce group = record == null ? null : sim.State.TaskForces.FirstOrDefault(t => t.Id == record.GroupId);
        Assert.True(group != null && group.PortId == "norfolk" && group.TemplateId is "us_cv" or "us_sag" && group.Ships.All(s => s.CastAdded),
                    $"made in port at Norfolk: {group?.Name} {group?.TemplateId} at {group?.PortId}");
        Assert.True(Nato(sim).TaskOf(group.Id) is CrossingTask task && Cast.CrossTo(sim.State, Rhythm.RegionKey(sim.State, sim.State.Position(sim.State.Base(task.ToBaseId)))),
                    $"its crossing task, for a base in the crossing regions ({Nato(sim).TaskOf(group.Id)?.Describe(sim.State)})");
        Assert.True(Rhythm.Crossing(Nato(sim), group.Id) && sim.AI.Cast.RemoveRefusal(group) == "a crossing", $"never removed quietly ({sim.AI.Cast.RemoveRefusal(group)})");
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(group.AtSea && group.SailedFrom == "norfolk" && group.Route.Count > 0, $"it sails from Norfolk ({group.PortId}, {group.SailedFrom}, {group.Route.Count})");

        // (Saved and loaded, the crossing goes on: its record and task kept.)
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 13), CampaignTime = sim.State.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.AiSides[Blue].Crossing.Records.Single().GroupId == group.Id && loaded.AiSides[Blue].TaskOf(group.Id) is CrossingTask,
                    $"saved and loaded ({refused})");
    }

    // (R1, "waits a plan when both ports are watched") A Pact group within 300 nm of Norfolk: made at Halifax. Of both: none made, it waits;
    // the watchers gone, made at Norfolk at the next plan.
    public static void BothPortsWatchedTheCrossingWaits()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        GeoPoint norfolk = sim.State.Position(sim.State.Base("norfolk")), halifax = sim.State.Position(sim.State.Base("halifax"));
        TaskForce a = RedAt(sim, GameMasterWorlds.OpenWater(sim, norfolk, 150));
        TaskForce b = RedAt(sim, GameMasterWorlds.OpenWater(sim, halifax, 150), skip: 1);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        CrossingRecord record = Nato(sim).Crossing.Records.SingleOrDefault();
        Assert.True(record != null && record.GroupId == 0 && sim.AI.Rhythm.CrossingsMade == 0 && sim.AI.Rhythm.CrossingPortsRefused >= 2,
                    "both watched: decided, not made, it waits");
        GameMasterWorlds.Home(sim, b);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(record.GroupId != 0 && sim.State.TaskForces.First(t => t.Id == record.GroupId).PortId == "halifax", $"Norfolk watched: made at Halifax ({record.GroupId})");
        Assert.True(Nato(sim).Crossing.Records.Count == 1, "one crossing");
        GameMasterWorlds.Home(sim, a);
    }

    // (R1, "a crossing he sinks is NOT replaced") Sunk (gone with all its ships): struck off, its strength kept for the next peak in a crossing
    // region, none made again for that peak; once that peak is over, the next may cross. The cut taken off that peak's share and top, once.
    public static void ASunkCrossingIsNotReplacedAndCutsTheNextPeak()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        CrossingRecord record = Nato(sim).Crossing.Records.Single();
        double strength = record.Strength;
        sim.State.TaskForces.RemoveAll(t => t.Id == record.GroupId);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(Nato(sim).Crossing.Records.Count == 0 && Nato(sim).Crossing.Sunk == 1 && Math.Abs(Nato(sim).Crossing.SunkStrength - strength) < 1e-6 && strength > 0,
                    $"struck off, {strength:0} kept for the next peak");
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(sim.AI.Rhythm.CrossingsMade == 1 && Nato(sim).Crossing.Records.Count == 0, "not replaced for that peak");

        // The peak under way in the North Sea, his group there: its share less the sunk crossing's strength.
        RhythmState r = Nato(sim).Rhythm;
        TaskForce his = RedAt(sim, new GeoPoint(56.5, 3.0));
        string region = Rhythm.RegionKey(sim.State, his.Position);
        Assert.True(Cast.CrossTo(sim.State, region), $"his group in a crossing region ({region})");
        r.Peak = new Peak { Due = sim.State.Now, Region = region, Factor = 2, PlannedAt = sim.State.Now };
        sim.AI.Rhythm.Measure(Blue, Nato(sim));
        RegionPace pace = r.Pace[region];
        double full = 2 * pace.Ours;
        Assert.True(r.Peak.CrossingCut == strength && Math.Abs(pace.Share - Math.Max(0, full - strength)) < 1e-6 && Nato(sim).Crossing.SunkStrength == 0,
                    $"the peak's share {pace.Share:0.0}: {full:0.0} less {strength:0.0}");
        sim.AI.Rhythm.Measure(Blue, Nato(sim));
        Assert.True(Math.Abs(r.Pace[region].Share - Math.Max(0, full - strength)) < 1e-6, "taken once, kept on the peak");

        // That peak over: the next may cross again.
        r.Peak = null;
        r.Peaks = 2;
        r.LastPeakDue = sim.State.Now.AddDays(-2);
        r.Peak = new Peak { Due = sim.State.Now.AddHours(2), Region = "north_sea", Factor = 2, PlannedAt = sim.State.Now, AimAtDue = true };
        sim.State.Now = sim.State.Now.AddMinutes(30);
        GameMasterWorlds.Home(sim, his);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(Nato(sim).Crossing.Records.Count == 1, "the next peak's crossing");
    }

    // (R1) Without the rule (switched off) the sunk crossing cuts nothing: the test above's cut is the rule's.
    public static void WithoutTheRuleASunkCrossingCutsNothing()
    {
        CampaignSim sim = World();
        Nato(sim).Crossing.SunkStrength = 40;
        TaskForce his = RedAt(sim, new GeoPoint(56.5, 3.0));
        string region = Rhythm.RegionKey(sim.State, his.Position);
        RhythmState r = Nato(sim).Rhythm;
        r.Peak = new Peak { Due = sim.State.Now, Region = region, Factor = 2, PlannedAt = sim.State.Now };
        Cast.CrossingsOn = false;
        try
        {
            sim.AI.Rhythm.Measure(Blue, Nato(sim));
            Assert.True(Math.Abs(r.Pace[region].Share - 2 * r.Pace[region].Ours) < 1e-6 && r.Peak.CrossingCut == 0, "off: the full share");
        }
        finally
        {
            Cast.CrossingsOn = true;
        }
        sim.AI.Rhythm.Measure(Blue, Nato(sim));
        Assert.True(r.Peak.CrossingCut == 40, "on: cut");
    }

    // (R1 fix) A NATO peak in a crossing region, through the rhythm's own peak path (Rhythm.Run): never a new US carrier or surface
    // action group (it can only be one that has crossed); Europe's navies' big groups may still come from their own ports (home
    // waters; crossings are for US and Canadian carrier and surface action groups). Switched off, the peak draws a US big group there.
    public static void APeakInACrossingRegionDrawsNoNewUsBigGroup()
    {
        List<string> Drawn(bool on, int seed)
        {
            CampaignSim sim = World();
            TaskForce his = RedAt(sim, new GeoPoint(56.5, 3.0));
            string region = Rhythm.RegionKey(sim.State, his.Position);
            Assert.True(Cast.CrossTo(sim.State, region), $"his group in a crossing region ({region})");
            sim.State.Now = sim.State.Now.AddHours(seed);
            RhythmState r = Nato(sim).Rhythm;
            r.Peaks = 1;
            r.LastPeakDue = sim.State.Now.AddDays(-3);
            r.Peak = new Peak { Due = sim.State.Now, Region = region, Factor = 3, PlannedAt = sim.State.Now };
            int before = Nato(sim).Arrivals.Count;
            Cast.CrossingsOn = on;
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    r.Through = default;
                    sim.AI.Rhythm.Run(Blue, Nato(sim));
                    sim.State.Now = sim.State.Now.AddMinutes(30);
                }
            }
            finally
            {
                Cast.CrossingsOn = true;
            }
            return Nato(sim).Arrivals.Skip(before).Where(a => a.Purpose == ArrivalPurpose.Peak).Select(a => a.TemplateId).ToList();
        }
        bool anyOff = false;
        for (int seed = 0; seed < 6; seed++)
        {
            List<string> on = Drawn(true, seed), off = Drawn(false, seed);
            Console.WriteLine($"    seed {seed}: on [{string.Join(", ", on)}]; off [{string.Join(", ", off)}]");
            Assert.True(on.Count > 0 && !on.Any(id => id == "us_cv" || id == "us_sag"), $"seed {seed}: the peak came, no new US big group ({string.Join(", ", on)})");
            anyOff |= off.Any(id => id == "us_cv" || id == "us_sag");
        }
        Assert.True(anyOff, "off: the peak draws a US big group there");
    }

    // (R1) A US carrier or surface action group is never drawn for a crossing region (everyday, counter, peak), never placed in a port there
    // (an arrival for the western Atlantic at Den Helder refused), never by the last resort; the Mediterranean draws one as today; switched
    // off, the North Sea draws one again (the rule's test).
    public static void ACounterInEuropeIsNeverAPlacedUsGroup()
    {
        CampaignSim sim = World();
        Cast cast = sim.AI.Cast;
        foreach (string region in sim.State.Definition.ai.crossTo)
            Assert.True(cast.Decide(Blue, region, ArrivalPurpose.Peak, kind: "capital", inPort: true, lastResort: true) == null,
                        $"{region}: no US carrier group drawn");
        Arrival med = cast.Decide(Blue, "western_med", ArrivalPurpose.Peak, kind: "capital", inPort: true);
        Assert.True(med?.TemplateId == "us_cv", $"the Mediterranean: as today ({med?.TemplateId})");
        Arrival west = cast.Decide(Blue, "western_atlantic", ArrivalPurpose.Everyday, kind: "surfaceAction", inPort: true, portId: "norfolk", allow: t => t.id == "us_sag");
        Assert.True(west?.TemplateId == "us_sag", "a US surface action group drawn for the western Atlantic");
        Assert.True(cast.Refusal(west, new Cast.Spot { PortId = "den_helder" }) == "it crosses from America", $"never placed at Den Helder ({cast.Refusal(west, new Cast.Spot { PortId = "den_helder" })})");
        Assert.True(cast.Refusal(west, new Cast.Spot { PortId = "norfolk" }) != "it crosses from America", "at Norfolk the rule says nothing");
        Arrival small = cast.Decide(Blue, "north_sea", ArrivalPurpose.Everyday, kind: "asw", inPort: true, allow: t => t.id == "us_desron");
        Assert.True(small?.TemplateId == "us_desron" && cast.Refusal(small, new Cast.Spot { PortId = "den_helder" }) != "it crosses from America",
                    "small US groups as today");
        Cast.CrossingsOn = false;
        try
        {
            Assert.True(cast.Decide(Blue, "north_sea", ArrivalPurpose.Peak, kind: "capital", inPort: true)?.TemplateId == "us_cv", "off: drawn for the North Sea");
            Assert.True(cast.Refusal(west, new Cast.Spot { PortId = "den_helder" }) != "it crosses from America", "off: not refused for it");
        }
        finally
        {
            Cast.CrossingsOn = true;
        }
    }

    // (R1, W3's crossing rule) A typhoon ahead of a crossing at sea: it stops where it is for that plan (no course), never turned for port by
    // the commander's weather rule; calm again, it sails on.
    public static void ACrossingStopsButNeverRunsForPort()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        CrossingRecord record = Nato(sim).Crossing.Records.Single();
        var group = sim.State.TaskForces.First(t => t.Id == record.GroupId);
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        GeoPoint at = group.Position;
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, at) <= 200
            ? new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = "Typhoon Test", CloudIndex = 7 }
            : new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
        sim.State.Now = sim.State.Now.AddMinutes(1);
        Nato(sim).NextPlan = sim.State.Now;
        sim.AI.Update();
        Assert.True(sim.AI.Rhythm.CrossingStormHeld >= 1 && Nato(sim).TaskOf(group.Id) is CrossingTask held && held.HeldUntil > sim.State.Now && group.Route.Count == 0,
                    $"held where it is ({Nato(sim).TaskOf(group.Id)?.Describe(sim.State)}, route {group.Route.Count})");
        // ((1.0.1, game master takeover, package 2, row 34) Never turned for port: its task still the crossing, held, as above. The side-wide count
        // of groups turned home (Commander.StormTurnedHome) no longer reads it: a troop convoy's escort group sailed from Norfolk meanwhile may be
        // turned home by the same typhoon, as any group.)
        sim.Weather.Sample = (p, utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
        sim.Advance(sim.State.Now.AddMinutes(40));
        Assert.True(group.Route.Count > 0 && Nato(sim).TaskOf(group.Id) is CrossingTask, "calm: on again");
    }

    // (R1, the sailed line) A TRUE group-at-sea report of the Pact's about the crossing carrier group sailed from Norfolk within the day:
    // "An American carrier group has sailed from Norfolk for European waters.", once; about another group, never.
    public static void TheSailedLineOnlyFromATrueReport()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        Nato(sim).Crossing.MadeFor = 0;
        CrossingRecord record = null;
        // (A carrier group: decided again until the draw gives one.)
        for (int i = 0; i < 12; i++)
        {
            sim.AI.Rhythm.Crossings(Blue, Nato(sim));
            record = Nato(sim).Crossing.Records.Single();
            if (sim.State.TaskForces.First(t => t.Id == record.GroupId).TemplateId == "us_cv")
                break;
            sim.State.TaskForces.RemoveAll(t => t.Id == record.GroupId);
            Nato(sim).Crossing.Records.Clear();
            Nato(sim).Crossing.MadeFor = 0;
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        var group = sim.State.TaskForces.First(t => t.Id == record.GroupId);
        Assert.True(group.TemplateId == "us_cv", "a carrier group crossing");
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        string line = IntelReports.SailedText("Norfolk");
        Assert.True(line == "An American carrier group has sailed from Norfolk for European waters.", line);
        Assert.True(!sim.State.Messages.Any(m => m.Text == line), "nothing told before a report");
        TaskForce other = sim.State.TaskForces.First(t => t.SideId == Blue && t.AtSea && t.Convoy == null && t.Id != group.Id && t.Ships.Count > 0 && !Rhythm.Crossing(Nato(sim), t.Id));
        sim.GradedReports.Make(Red, Blue, new Random(1), "SIGINT", kind: ReportKind.GroupAtSea, forced: other);
        Assert.True(!sim.State.Messages.Any(m => m.Text == line), "a report on another group: no line");
        sim.GradedReports.Make(Red, Blue, new Random(2), "SIGINT", kind: ReportKind.GroupAtSea, forced: group);
        sim.GradedReports.Make(Red, Blue, new Random(3), "SIGINT", kind: ReportKind.GroupAtSea, forced: group);
        Assert.True(sim.State.Messages.Count(m => m.Text == line && m.SideId == Red) == 1 && record.Told, "the true report: the line, once");
    }

    // (R1) Arrived in its European port: its crossing task over (a free group), its ships' home there, still never removed quietly until the
    // first peak after its arrival is over; then the removal rules as any group's.
    public static void ACrossingIsNeverRemovedQuietlyUntilAPeakAfterItArrived()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        CrossingRecord record = Nato(sim).Crossing.Records.Single();
        TaskForce group = sim.State.TaskForces.First(t => t.Id == record.GroupId);
        BaseDefinition port = sim.State.Base(record.ToBaseId);
        group.Route.Clear();
        group.PortId = port.id;
        group.Position = sim.State.Position(port);
        group.InPortSince = sim.State.Now;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(record.ArrivedAt != default && Nato(sim).TaskOf(group.Id) == null && group.Ships.All(s => s.HomeId == port.id), $"arrived at {port.name}: free, home there");
        Assert.True(sim.AI.Cast.RemoveRefusal(group) == "a crossing", $"not removed before the next peak ({sim.AI.Cast.RemoveRefusal(group)})");
        Nato(sim).Rhythm.Peaks++;
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(record.Released && !Rhythm.Crossing(Nato(sim), group.Id) && sim.AI.Cast.RemoveRefusal(group) != "a crossing", "after that peak: as any group");
    }

    // (R1, the sailed line: only from a report of a group that sailed, by the existing intelligence rules) Reports of the Pact's drawn by
    // their own rolls while the crossing carrier group is at sea: a right one about it may tell the line, a wrong one never does.
    public static void TheSailedLineNeverComesFromAWrongReport()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        CrossingRecord record = null;
        for (int i = 0; i < 12; i++)
        {
            Nato(sim).Crossing.MadeFor = 0;
            sim.AI.Rhythm.Crossings(Blue, Nato(sim));
            record = Nato(sim).Crossing.Records.Single();
            if (sim.State.TaskForces.First(t => t.Id == record.GroupId).TemplateId == "us_cv")
                break;
            sim.State.TaskForces.RemoveAll(t => t.Id == record.GroupId);
            Nato(sim).Crossing.Records.Clear();
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        TaskForce group = sim.State.TaskForces.First(t => t.Id == record.GroupId);
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        string line = IntelReports.SailedText("Norfolk");
        int right = 0, wrong = 0;
        for (int seed = 0; seed < 600; seed++)
        {
            record.Told = false;
            int before = sim.State.Messages.Count(m => m.Text == line);
            IntelReport report = sim.GradedReports.Make(Red, Blue, new Random(seed), "SIGINT", kind: ReportKind.GroupAtSea);
            bool told = sim.State.Messages.Count(m => m.Text == line) > before;
            if (report?.MoverId != group.Id)
            {
                Assert.True(!told, "a report on another group: no line");
                continue;
            }
            if (report.Wrong)
            {
                wrong++;
                Assert.True(!told, $"a wrong report about it (seed {seed}): no line");
            }
            else if (told)
                right++;
        }
        Assert.True(right > 0 && wrong > 0, $"right reports told it ({right}), wrong ones looked at ({wrong})");
    }

    // --- R2, troop convoys -------------------------------------------------------------------------------------------------------------------

    private static FrontReinforcementState Record(CampaignSim sim, string name) =>
        sim.State.Fronts.Reinforcements.TryGetValue(name, out FrontReinforcementState r) ? r : null;

    private static TaskForce Convoy(CampaignSim sim, string name) =>
        sim.State.TaskForces.FirstOrDefault(t => t.Convoy?.PoolName == name);

    // ((Fix: the pools removed) The game master's REFORGER and North Norway troop
    // convoy schedule (R2) went with the pools: its tests went with it. A US division crossing by troop convoy is now the standard production's
    // (NewFrontPriorityTests / ProductionTests).)

    // The convoy put into its port: the arrival as Supply finds it.
    private static void ArriveAt(CampaignSim sim, TaskForce convoy, string port)
    {
        convoy.Route.Clear();
        convoy.PortId = port;
        convoy.Position = sim.State.Position(sim.State.Base(port));
        convoy.InPortSince = sim.State.Now;
        sim.Supply.Update();
    }

    // The land war stepped `hours` game hours.
    private static void Hours(CampaignSim sim, int hours)
    {
        sim.Fronts.Update();
        for (int i = 0; i < hours; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Fronts.Update();
        }
    }

    // ((1.0.1 package 5: divisions spawned and moved around as in HoI4) On the map or at sea (a transfer between NATO's fronts may
    // send one by sea: FrontState.Voyages).)
    private static List<DivisionState> Reforgers(CampaignSim sim) =>
        sim.State.Fronts.Divisions.Concat(sim.State.Fronts.Voyages.Select(v => v.Division)).Where(d => d.Name.StartsWith(Reforger)).ToList();

    // (R1 fix) No naval base of NATO's left in the crossing regions: the crossing waiting in port is released (no task, not "a
    // crossing" any more) and no new one is decided.
    public static void ACrossingWithNowhereToGoIsReleased()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        CrossingRecord record = Nato(sim).Crossing.Records.Single();
        TaskForce group = sim.State.TaskForces.First(t => t.Id == record.GroupId);
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue
                                                                          && Cast.CrossTo(sim.State, Rhythm.RegionKey(sim.State, sim.State.Position(b)))).ToList())
            sim.State.SetOwner(b.id, Red);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        Nato(sim).Crossing.MadeFor = 0;
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(!Rhythm.Crossing(Nato(sim), group.Id) && !(Nato(sim).TaskOf(group.Id) is CrossingTask) && sim.AI.Cast.RemoveRefusal(group) != "a crossing",
                    $"released ({Nato(sim).TaskOf(group.Id)?.Describe(sim.State)}, {sim.AI.Cast.RemoveRefusal(group)})");
        Assert.True(Nato(sim).Crossing.Records.Count == 0 && sim.AI.Rhythm.CrossingsMade == 1, "none decided with nowhere to go");
    }

    // (R1, the sailed line only by the existing intelligence rules) The fog off: no sailed line, whatever reports are made.
    public static void NoSailedLineWithTheFogOff()
    {
        CampaignSim sim = World(d => d.fogOfWar = false);
        LeadReached(sim);
        TaskForce group = null;
        for (int i = 0; i < 12 && group?.TemplateId != "us_cv"; i++)
        {
            if (group != null)
            {
                sim.State.TaskForces.Remove(group);
                Nato(sim).Crossing.Records.Clear();
                sim.State.Now = sim.State.Now.AddMinutes(30);
            }
            Nato(sim).Crossing.MadeFor = 0;
            sim.AI.Rhythm.Crossings(Blue, Nato(sim));
            group = sim.State.TaskForces.First(t => t.Id == Nato(sim).Crossing.Records.Single().GroupId);
        }
        Assert.True(group.TemplateId == "us_cv", "a carrier group crossing");
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        for (int seed = 0; seed < 20; seed++)
            sim.GradedReports.Make(Red, Blue, new Random(seed), "SIGINT", kind: ReportKind.GroupAtSea, forced: group);
        Assert.True(!sim.State.Messages.Any(m => m.Text.StartsWith("An American carrier group has sailed")), "the fog off: no line");
    }

    // --- More fixes ----------------------------------------------------------------------------------------------------------------------

    // A Red Storm Rising game started under the classic rules has no land war: no troop convoy sails (LandBattle.ConvoyBorne
    // needs the land war), though the cast runs NATO.
    public static void NoTroopConvoysWithoutTheLandWar()
    {
        CampaignSim sim = World(newRules: false);
        Assert.True(!sim.State.Fronts.Started && sim.AI.Cast.Active(Blue), "classic rules: no land war, the cast runs NATO");
        Assert.True(sim.AI.Cast.MakeInPortRefusal(Blue, sim.State.Base("norfolk")) == null, "Norfolk unseen");
        sim.AI.TroopConvoys.Run(Blue);
        Assert.True(Convoy(sim, Reforger) == null && Convoy(sim, Norway) == null && sim.AI.TroopConvoys.Made == 0,
                    $"no troop convoy ({Convoy(sim, Reforger)?.Name}, {Convoy(sim, Norway)?.Name})");
    }

    // The cast's own "no mover of his within 300 nm" rule: a Pact group about 250 nm off Norfolk that nothing of his has looked at the
    // port with: the port test refuses for the distance alone; no convoy sails.
    public static void APactGroupWithin300NmStopsAConvoyUnseen()
    {
        CampaignSim sim = World();
        BaseDefinition norfolk = sim.State.Base("norfolk");
        GeoPoint at = sim.State.Position(norfolk);
        TaskForce red = RedAt(sim, GameMasterWorlds.OpenWater(sim, at, 250));
        double nm = GeoPoint.DistanceNm(red.Position, at);
        Assert.True(nm > 200 && nm < Cast.ArriveClearNm, $"about 250 nm out ({nm:0})");
        Assert.True(sim.AI.Cast.PortRefusal(norfolk) == null, $"the port not looked at ({sim.AI.Cast.PortRefusal(norfolk)})");
        string refused = sim.AI.Cast.MakeInPortRefusal(Blue, norfolk);
        Assert.True(refused != null && refused.EndsWith($"within {Cast.ArriveClearNm:0} nm"), $"refused for the distance ({refused})");
    }

    // Halifax's lanes read red from the start; the cast's takeover keeps that (Cast.KeepLanesRed, LanesRedAtTakeover), so Halifax is
    // not starved and North Norway's convoys and the crossings may sail from it. A later change to that rule would stop them all: this guards it.
    public static void HalifaxsRedLaneStarvesNothingAfterTheTakeover()
    {
        CampaignSim sim = Start();
        BaseDefinition halifax = sim.State.Base("halifax");
        Assert.True(sim.State.LanesRed?.Invoke("halifax") == true, "Halifax's lanes read red from the start");
        SideAiState nato = Nato(sim);
        sim.AI.Cast.Run(Blue, nato);
        Assert.True(nato.TakenOver && nato.LanesRedAtTakeover?.Contains("halifax") == true, "kept as red at the takeover");
        Assert.True(!Cast.Starved(sim.State, halifax), "Halifax not starved");
        Assert.True(sim.AI.Cast.MakeInPortRefusal(Blue, halifax)?.Contains("starved") != true, $"its port test does not call it starved ({sim.AI.Cast.MakeInPortRefusal(Blue, halifax)})");
    }

    // A crossing at sea is re-aimed each plan at the NATO base in the crossing regions nearest his strongest force there: his force
    // moved from one base to another, its task's base follows and its course is given again.
    public static void ACrossingIsReAimedAtSea()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        CrossingRecord record = Nato(sim).Crossing.Records.Single();
        TaskForce group = sim.State.TaskForces.First(t => t.Id == record.GroupId);
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        List<BaseDefinition> bases = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == Blue
                                                                          && Cast.CrossTo(sim.State, Rhythm.RegionKey(sim.State, sim.State.Position(b)))).ToList();
        BaseDefinition a = bases[0], b2 = bases.OrderByDescending(b => GeoPoint.DistanceNm(sim.State.Position(b), sim.State.Position(a))).First();
        void HisForceAt(BaseDefinition near)
        {
            GeoPoint p = sim.State.Position(near);
            Nato(sim).Rhythm.Pace.Clear();
            string region = Rhythm.RegionKey(sim.State, p);
            Nato(sim).Rhythm.Pace[region] = new RegionPace { Region = region, StrongestId = 1, StrongestStrength = 50, StrongestAt = p };
        }
        HisForceAt(a);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        var task = Nato(sim).TaskOf(group.Id) as CrossingTask;
        Assert.True(task?.ToBaseId == a.id && record.ToBaseId == a.id, $"aimed at {a.name} ({task?.ToBaseId})");
        task.Ordered = true;
        HisForceAt(b2);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        Assert.True(task.ToBaseId == b2.id && record.ToBaseId == b2.id && !task.Ordered, $"re-aimed at {b2.name} ({task.ToBaseId}), its course to be given again");
    }

    // An arrival drawn for no region (a distraction's capital group, an operation's reinforcement) toward a goal in a crossing
    // region: no US carrier group either (the goal's region counts); toward the Mediterranean, as today; the rule off, drawn.
    public static void AnArrivalForNoRegionAimedAtEuropeIsNoUsBigGroup()
    {
        CampaignSim sim = World();
        Cast cast = sim.AI.Cast;
        GeoPoint northSea = new GeoPoint(56.5, 3.0), med = sim.AI.Cast.MiddleOf("western_med") ?? new GeoPoint(38, 5);
        Assert.True(Cast.CrossTo(sim.State, cast.RegionAt(northSea)), $"the goal in a crossing region ({cast.RegionAt(northSea)})");
        foreach (ArrivalPurpose purpose in new[] { ArrivalPurpose.Distraction, ArrivalPurpose.Reinforce })
        {
            Assert.True(cast.Decide(Blue, null, purpose, goal: northSea, inPort: true, allow: t => t.id == "us_cv") == null, $"{purpose} for the North Sea: none");
            Assert.True(cast.Decide(Blue, null, purpose, goal: med, inPort: true, allow: t => t.id == "us_cv")?.TemplateId == "us_cv", $"{purpose} for the Mediterranean: as today");
        }
        Cast.CrossingsOn = false;
        try
        {
            Assert.True(cast.Decide(Blue, null, ArrivalPurpose.Distraction, goal: northSea, inPort: true, allow: t => t.id == "us_cv")?.TemplateId == "us_cv", "off: drawn");
        }
        finally
        {
            Cast.CrossingsOn = true;
        }
    }

    // A crossing whose course can't be found searches again once a plan, not every step (CrossingTask.RetryAt).
    public static void ACrossingWithNoCourseSearchesOncePerPlan()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        TaskForce group = sim.State.TaskForces.First(t => t.Id == Nato(sim).Crossing.Records.Single().GroupId);
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        BaseDefinition inland = Inland(sim);
        var task = new CrossingTask { MoverId = group.Id, Id = sim.State.NextId(), Since = sim.State.Now, ToBaseId = inland.id };
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog, Ai = Nato(sim) };
        group.Route.Clear();
        for (int i = 0; i < 5; i++)
            task.Execute(context);
        Assert.True(!task.Ordered && task.Searches == 1, $"no course to {inland.name}: searched once in the step ({task.Searches})");
        sim.State.Now = sim.State.Now.AddMinutes(10);
        task.Execute(context);
        Assert.True(task.Searches == 1, "not again ten minutes on");
        sim.State.Now = sim.State.Now.AddHours(CampaignAI.PlanEveryHours);
        task.Execute(context);
        Assert.True(task.Searches == 2, $"again a plan later ({task.Searches})");
    }

    // A NATO air base far from the sea (no port with it): no sea course reaches it.
    private static BaseDefinition Inland(CampaignSim sim)
    {
        List<BaseDefinition> ports = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase).ToList();
        return sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.Definition.ColocatedPort(b) == null)
            .OrderByDescending(b => ports.Min(p => GeoPoint.DistanceNm(sim.State.Position(p), sim.State.Position(b)))).First();
    }

    // A crossing half way across, saved and loaded: the reloaded game plays the same hours alike (positions, records). ((Fix)
    // The game master's troop convoy that crossed with it went with the schedules.)
    public static void ACrossingAndAConvoyReplayAcrossASave()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        int crossing = Nato(sim).Crossing.Records.Single().GroupId;
        for (int i = 0; i < 12; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "r2" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        // (Not the text round trip: a group's formation station writes -0.0 and reads back 0.0, an older quirk of no weight.)
        Assert.True(loaded != null, $"loaded ({refused})");
        var again = new CampaignSim(loaded, GameMasterWorlds.Nav(Rsr), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        string Show(CampaignSim s)
        {
            TaskForce c = s.State.TaskForces.FirstOrDefault(t => t.Id == crossing);
            return $"crossing {c?.Position.Lat:0.0000},{c?.Position.Lon:0.0000} {(s.AI.Memory(Blue).TaskOf(crossing) as CrossingTask)?.ToBaseId}; "
                   + $"voyages {string.Join(",", s.State.Fronts.Voyages.Select(v => $"{v.Division.Name}@{v.GroupId}"))}; crossings {s.AI.Memory(Blue).Crossing.Records.Count}";
        }
        Assert.True(Show(sim) == Show(again), $"loaded alike: {Show(sim)} / {Show(again)}");
        for (int i = 0; i < 18; i++)
        {
            DateTime to = sim.State.Now.AddMinutes(10);
            sim.Advance(to);
            again.Advance(to);
        }
        Console.WriteLine($"    {Show(sim)}");
        Assert.True(Show(sim) == Show(again), $"three hours on, alike: {Show(sim)} / {Show(again)}");
    }

    // A crossing's lead (Rhythm.CrossingLeadHours: the longest sea route to a crossing base at CrossingKnots map-scaled) covers its
    // real way: from Norfolk to each NATO base in the crossing regions, the sea route at the group's own map speed. (The straight line at 20 kn
    // gave 67 h against 78 h to Copenhagen: the crossing came after its peak.)
    public static void ACrossingsLeadCoversItsRoute()
    {
        CampaignSim sim = World();
        LeadReached(sim);
        sim.AI.Rhythm.Crossings(Blue, Nato(sim));
        TaskForce group = sim.State.TaskForces.First(t => t.Id == Nato(sim).Crossing.Records.Single().GroupId);
        for (int i = 0; i < 6 && !group.AtSea; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        List<BaseDefinition> bases = sim.State.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && Cast.CrossTo(sim.State, Rhythm.RegionKey(sim.State, sim.State.Position(b)))).ToList();
        double lead = sim.AI.Rhythm.CrossingLeadHours();
        double knots = Movement.MapKnots(group), worst = 0;
        string worstAt = null;
        foreach (BaseDefinition b in bases.Where(b => sim.State.OwnerOf(b.id) == Blue))
        {
            if (sim.Orders.SetCourse(group, sim.State.Position(b), append: false) != null)
                continue;
            double nm = 0;
            GeoPoint from = group.Position;
            foreach (RoutePoint p in group.Route)
            {
                nm += GeoPoint.DistanceNm(from, p.Point);
                from = p.Point;
            }
            double hours = nm / knots;
            if (hours > worst)
            {
                worst = hours;
                worstAt = b.name;
            }
        }
        Console.WriteLine($"    lead {lead:0.0} h; the longest real way {worst:0.0} h (to {worstAt}, {knots:0} map kn)");
        Assert.True(worst > 0 && worst <= lead, $"the lead ({lead:0.0} h) covers the longest crossing ({worst:0.0} h to {worstAt})");
    }

    // (R1, R2) Hold the Gap and the Pacific campaigns: no crossing region, no crossing template, no troop convoy entry; their pools as before.
    public static void OtherCampaignsHaveNoCrossingsOrTroopConvoys()
    {
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition d = GameMasterWorlds.Def(id);
            Assert.True((d.ai?.crossTo?.Count ?? 0) == 0 && (d.ai?.crossFrom?.Count ?? 0) == 0, $"{id}: no crossings");
            Assert.True(!d.Reinforcements.Any(r => r.byConvoy), $"{id}: no troop convoys");
        }
        CampaignSim gap = GameMasterWorlds.Start("atlantic_1972_hold_the_gap");
        Assert.True(!GroupTemplates.Of(gap.State, Blue).Concat(GroupTemplates.Of(gap.State, Red)).Any(t => Cast.CrossingTemplate(gap.State, t)), "Hold the Gap: no crossing template");
    }
}
