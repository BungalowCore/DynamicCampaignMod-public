using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework H3; H1b-2: on the whole map)
// What the land war changes (Sim/Fronts/FrontOutcomes): bases falling with the line after a 24 h warning, the ships and aircraft there, a
// naval capture moving the line, the cities' war will (every key city), a front won and its blow, the war's end on land per campaign, a
// landing on any enemy coast opening a front with the landing ashore as a division, meeting the garrisons, the defender sending divisions,
// the landing ships embarking again, the AI sailing on the warning, the save mid-warning; and (H3_SIX_WEEKS set) six weeks of each
// campaign's full sim.
internal static class LandOutcomeTests
{
    private static readonly Dictionary<string, (CampaignDefinition Definition, NavGrid Nav, IUnitCatalog Catalog)> Loaded =
        new Dictionary<string, (CampaignDefinition, NavGrid, IUnitCatalog)>();

    private static (CampaignDefinition Definition, NavGrid Nav, IUnitCatalog Catalog) Campaign(string folder)
    {
        if (!Loaded.TryGetValue(folder, out var loaded))
        {
            CampaignDefinition definition = LandFrontTests.Definition(folder);
            Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits);
            Loaded[folder] = loaded = (definition, new NavGrid(heights, definition.bounds), SnapshotCatalog.Load(definition.start.Year));
        }
        return loaded;
    }

    // A new campaign under the new rules, with its real catalogue (or the fixed one) and map.
    internal static (CampaignSim Sim, CampaignDefinition Definition) Fresh(string folder, bool fixedCatalog = false)
    {
        var (definition, nav, catalog) = Campaign(folder);
        IUnitCatalog units = fixedCatalog ? new FixedCatalog() : catalog;
        return (new CampaignSim(StateFactory.Create(definition, units, new StartOptions { NewRules = true }), nav, units), definition);
    }

    internal static (CampaignSim Sim, CampaignDefinition Definition) Load(CampaignState state, string folder, bool fixedCatalog = false)
    {
        var (definition, nav, catalog) = Campaign(folder);
        return (new CampaignSim(state, nav, fixedCatalog ? new FixedCatalog() : catalog), definition);
    }

    private static CampaignSim NewSim(string folder) => Fresh(folder).Sim;

    private static LandCell CellOf(CampaignSim sim, string baseId) => sim.Fronts.Map.Cells.First(c => c.BaseIds.Contains(baseId));

    private static LandCell CityCell(CampaignSim sim, string city) => sim.Fronts.Map.Cells.First(c => c.Cities.Contains(city));

    // The clock on `hours`, the land war and what it changes stepped as CampaignSim does (no naval war on top).
    private static void Hours(CampaignSim sim, int hours)
    {
        sim.Fronts.Update();
        for (int i = 0; i < hours; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Invasions.Update();
            sim.Fronts.Update();
            sim.FrontOutcomes.Update();
        }
    }

    // The clock on `hours` with nothing fighting: only the bases' falls and the landings looked at.
    private static void Wait(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.Invasions.Update();
        sim.FrontOutcomes.Update();
    }

    // A group of `side` at sea at `at`, stopped.
    private static TaskForce AtSea(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        if (!group.AtSea)
            sim.Orders.Sortie(group, force: true);
        group.PortId = null;
        group.Position = at;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
        foreach (SideDefinition side in sim.State.Definition.sides)
            sim.AI.Memory(side.id).Tasks.RemoveAll(t => t.MoverId == group.Id);
        return group;
    }

    // `side`'s landing holding 10 nm off `baseId` on `bearing` to take it (its hold there, Invasions.Taking).
    private static TaskForce OffBase(CampaignSim sim, string side, string baseId, double bearing)
    {
        TaskForce group = AtSea(sim, Landing(sim, side), GeoPoint.Offset(sim.State.Position(sim.State.Base(baseId)), bearing, 10));
        sim.State.HoldsSeen[$"{group.Id}>{baseId}"] = sim.State.Now;
        return group;
    }

    // `side`'s group carrying the most battalions.
    private static TaskForce Landing(CampaignSim sim, string side) =>
        sim.State.TaskForces.Where(t => t.SideId == side && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();

    // A point at sea within 4-9 nm of a place on a coast (no land cell under it, nor any land of the heightmap).
    private static GeoPoint SeaOff(CampaignSim sim, double lat, double lon)
    {
        for (double nm = 4; nm <= 9; nm += 1)
            for (int bearing = 0; bearing < 360; bearing += 10)
            {
                GeoPoint p = GeoPoint.Offset(new GeoPoint(lat, lon), bearing, nm);
                if (sim.Fronts.Map.CellAt(p.Lat, p.Lon) == null && sim.Nav.IsWater(p))
                    return p;
            }
        throw new InvalidOperationException($"no sea off {lat}, {lon}");
    }

    private static bool Told(CampaignSim sim, string side, string text) => sim.State.Messages.Any(m => m.SideId == side && m.Text.Contains(text));

    // (NOT instantly when the line arrives: a 24 h warning) Chinhae (Red Tide's Korea, blue's) threatened once a strong
    // red division stands next to it unopposed: its holder warned, the deadline kept; its cell then taken, it holds until the deadline, and
    // falls then, as a front's (no ships put to sea from it: lost).
    public static void ABaseFallsWithTheLineAfterItsWarning()
    {
        CampaignSim sim = NewSim("pacific_1985_red_tide");
        CampaignState state = sim.State;
        LandCell cell = CellOf(sim, "chinhae");
        LandCell far = sim.Fronts.CellsOf("korea").Where(c => sim.Fronts.OwnerOf(c) == "blue" && c != cell && !cell.Neighbours.Contains(c))
            .OrderBy(c => GeoPoint.DistanceNm(c.Centre, cell.Centre)).Last();
        // ((H TEST 1, K4) Every blue division within 120 nm sent away: a sector's holder a few cells off screens it now.)
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == "blue" && sim.Fronts.Map.Cell(d.CellId) is LandCell at
                                                                     && GeoPoint.DistanceNm(at.Centre, cell.Centre) <= 120))
            d.CellId = far.Id;
        LandCell next = cell.Neighbours.First();
        sim.Fronts.SetOwner(next, "red");
        DivisionState red = state.Fronts.Divisions.First(d => d.SideId == "red");
        red.CellId = next.Id;
        red.MovingTo = null;
        red.Attacking = null;
        Hours(sim, 1);
        BaseThreat threat = state.Fronts.Threat("chinhae");
        Assert.True(threat != null && threat.SideId == "blue" && threat.Deadline == threat.Since.AddHours(24) && threat.FrontId == "korea", $"warned ({threat?.Deadline:o})");
        Assert.True(Told(sim, "blue", "Chinhae threatened: the front is") && Told(sim, "blue", "ships in port should sail within 24 h"), "the warning's words");
        Assert.True(state.Fronts.Events.Any(e => e.Kind == FrontEventKind.BaseThreatened && e.Name == "Chinhae"), "a front event");
        DateTime deadline = threat.Deadline;
        sim.Fronts.HandOver(cell, "red");
        Assert.True(threat.CellLost && state.OwnerOf("chinhae") == "blue", "its cell taken: not fallen at once");
        Wait(sim, (deadline - state.Now).TotalHours - 0.5);
        Assert.True(state.OwnerOf("chinhae") == "blue", "half an hour before the deadline: still blue's");
        Wait(sim, 1);
        Assert.True(state.OwnerOf("chinhae") == "red" && state.Fronts.Threat("chinhae") == null, "fallen at the deadline");
        Assert.True(Told(sim, "blue", "Chinhae has fallen to the enemy's advance on the Korea front"), "the loser told");
        Assert.True(state.Fronts.Events.Any(e => e.Kind == FrontEventKind.BaseFallen && e.Name == "Chinhae"), "its event");

        // (Taken back before the deadline: saved.)
        CampaignSim again = NewSim("pacific_1985_red_tide");
        LandCell cell2 = CellOf(again, "chinhae");
        again.Fronts.HandOver(cell2, "red");
        BaseThreat warned = again.State.Fronts.Threat("chinhae");
        Assert.True(warned != null && warned.CellLost, "taken unwarned: warned now, 24 h to go");
        Wait(again, 10);
        again.Fronts.HandOver(cell2, "blue");
        Assert.True(again.State.Fronts.Threat("chinhae") == null, "retaken: the warning gone");
        Wait(again, 20);
        Assert.True(again.State.OwnerOf("chinhae") == "blue", "retaken in time: never fell");
        again.Fronts.HandOver(cell2, "red");
        BaseThreat anew = again.State.Fronts.Threat("chinhae");
        Assert.True(anew != null && anew.Deadline == again.State.Now.AddHours(24), "warned anew");
        Wait(again, 1);
        Assert.True(again.State.OwnerOf("chinhae") == "blue", "not fallen on the old deadline");
    }

    // (1.0.1 portfield, players: Tromsø blue and Langnes red, both supplying it) A port and the airfield sharing it are one place for the land
    // war, though the bake put them in neighbouring cells (Hold the Gap's Tromsø and Tromsø Langnes, red's at the start): the airfield's own
    // cell taken changes nothing; the port's taken, both are warned and fall together; the port taken from the sea, its airfield taken with it
    // stays taken (it fell back 24 h later before).
    public static void APortAndItsAirfieldFallTogether()
    {
        CampaignSim sim = NewSim("atlantic_1972_hold_the_gap");
        LandCell port = CellOf(sim, "tromso"), field = CellOf(sim, "tromso_field");
        Assert.True(port != field && sim.State.Definition.ColocatedPort(sim.State.Base("tromso_field"))?.id == "tromso", $"(in two cells: {port.Id}, {field.Id})");
        Assert.True(sim.State.OwnerOf("tromso") == "red" && sim.State.OwnerOf("tromso_field") == "red", "(red's at the start)");
        sim.Fronts.HandOver(field, "blue");
        Assert.True(sim.State.Fronts.Threat("tromso_field") == null, "the airfield's own cell taken: no warning");
        Wait(sim, 25);
        Assert.True(sim.State.OwnerOf("tromso_field") == "red" && sim.State.OwnerOf("tromso") == "red", "nothing fell");
        sim.Fronts.HandOver(port, "blue");
        Assert.True(sim.State.Fronts.Threat("tromso") is BaseThreat a && a.CellLost && sim.State.Fronts.Threat("tromso_field") is BaseThreat b && b.CellLost && b.CellId == port.Id,
                    "the port's cell taken: both warned, on the port's cell");
        Wait(sim, 25);
        Assert.True(sim.State.OwnerOf("tromso") == "blue" && sim.State.OwnerOf("tromso_field") == "blue", "both fallen together");

        CampaignSim sea = NewSim("atlantic_1972_hold_the_gap");
        sea.Invasions.Capture(sea.State.Base("tromso"), "blue", new List<GroundUnit>());
        Assert.True(sea.State.OwnerOf("tromso") == "blue" && sea.State.OwnerOf("tromso_field") == "blue" && sea.Fronts.OwnerOf(CellOf(sea, "tromso")) == "blue",
                    "taken from the sea: the port, its airfield and the port's cell");
        // (No red division near to take the port's cell back: the line's own hours, as the game steps them.)
        GeoPoint tromso = sea.State.Position(sea.State.Base("tromso"));
        sea.State.Fronts.Divisions.RemoveAll(d => d.SideId == "red" && sea.Fronts.Map.Cell(d.CellId) is LandCell at && GeoPoint.DistanceNm(at.Centre, tromso) <= 300);
        Hours(sea, 26);
        Assert.True(sea.State.OwnerOf("tromso_field") == "blue" && sea.State.Fronts.Threat("tromso_field") == null,
                    $"its airfield stays taken (port {sea.State.OwnerOf("tromso")}, its cell {sea.Fronts.OwnerOf(CellOf(sea, "tromso"))}, field {sea.State.OwnerOf("tromso_field")}, "
                    + $"threats {string.Join(", ", sea.State.Fronts.Threats.Select(t => $"{t.BaseId} {t.CellId} lost {t.CellLost}"))})");

        // (The land war's values the same: the airfield worth its 12 in its port's cell, nothing in its own.)
        CampaignSim valued = NewSim("atlantic_1972_hold_the_gap");
        double portCell = valued.Fronts.Battle.ValueFromState(port.Index), fieldCell = valued.Fronts.Battle.ValueFromState(field.Index);
        // (Tromsø's cell: the city 10, the port 12 + 8 half fed, the airfield 12; Langnes's own: nothing else there.)
        Assert.True(valued.Fronts.Map.BaseCells(valued.State.Definition)["tromso_field"] == port && portCell == 38 && fieldCell == 0,
                    $"the port's cell counts its airfield ({portCell}), its own cell not ({fieldCell})");
        Assert.True(valued.Fronts.Battle.ValueOf(port.Index) >= LandBattle.PortBaseValue + LandBattle.AirBaseValue, "(the hour's value too)");
        // (A save from before, split: the airfield held by the other side than its port, handed to the port's holder as it loads,
        // logged, once.)
        CampaignSim split = NewSim("atlantic_1972_hold_the_gap");
        split.State.SetOwner("tromso_field", "blue");
        // (A mend, not news: a blue squadron there flies to blue's nearest field however far (none lost), no war will
        // moves, none of a capture's messages; one plain line to the player.)
        Assert.True(split.State.PlayerSideId == "blue", $"(blue plays: {split.State.PlayerSideId})");
        Squadron there = split.State.Squadrons.First(s => s.SideId == "blue");
        there.BaseId = "tromso_field";
        int aircraft = there.Airframes.Count, told = split.State.Messages.Count;
        double blueWill = WarWill.Of(split.State, "blue"), redWill = WarWill.Of(split.State, "red");
        CampaignSim loaded = Load(split.State, "atlantic_1972_hold_the_gap").Sim;
        Assert.True(loaded.State.OwnerOf("tromso_field") == "red" && loaded.State.OwnerOf("tromso") == "red"
                    && loaded.LandWarnings.Count(w => w.Contains("handed to red with its port")) == 1, $"mended as it loads ({string.Join(" | ", loaded.LandWarnings)})");
        Assert.True(WarWill.Of(loaded.State, "blue") == blueWill && WarWill.Of(loaded.State, "red") == redWill, "no war will moved");
        Assert.True(loaded.State.Squadrons.Where(s => s.SideId == "blue" && s.BaseId != "tromso_field").Sum(s => s.Airframes.Count) >= aircraft
                    && !loaded.State.Squadrons.Any(s => s.SideId == "blue" && s.BaseId == "tromso_field"), "the squadron flown out, none of it lost");
        List<SideMessage> news = loaded.State.Messages.Skip(told).ToList();
        Assert.True(news.Count == 1 && news[0].SideId == "blue" && news[0].Text.StartsWith("The airfield Tromsø Langnes now follows Tromsø, the port it shares: an older save had them on different sides. Our squadrons there flew to "),
                    $"one plain line: {string.Join(" | ", news.Select(m => m.Text))}");
        Assert.True(!Load(loaded.State, "atlantic_1972_hold_the_gap").Sim.LandWarnings.Any(w => w.Contains("with its port")), "once: nothing more to mend");

        // (Blue with no other airfield left: its squadron there has nowhere to fly, lost, and the line says so.)
        CampaignSim alone = NewSim("atlantic_1972_hold_the_gap");
        alone.State.SetOwner("tromso_field", "blue");
        foreach (BaseDefinition other in alone.State.Definition.bases.Where(x => x.kind == BaseKind.AirBase && x.id != "tromso_field" && alone.State.OwnerOf(x.id) == "blue").ToList())
        {
            alone.State.SetOwner(other.id, "red");
            if (alone.State.Definition.ColocatedPort(other) is BaseDefinition itsPort)
                alone.State.SetOwner(itsPort.id, "red");
        }
        Squadron last = alone.State.Squadrons.First(s => s.SideId == "blue");
        last.BaseId = "tromso_field";
        int lastAircraft = last.Airframes.Count, toldAlone = alone.State.Messages.Count;
        CampaignSim lost = Load(alone.State, "atlantic_1972_hold_the_gap").Sim;
        List<SideMessage> said = lost.State.Messages.Skip(toldAlone).Where(m => m.Text.StartsWith("The airfield Tromsø Langnes")).ToList();
        Assert.True(!lost.State.Squadrons.Contains(last) && said.Count == 1
                    && said[0].Text.EndsWith($"Our squadrons there ({lastAircraft} aircraft) were lost: no other airfield of ours was left to fly to."),
                    $"lost, and said so: {string.Join(" | ", said.Select(m => m.Text))}");
    }

    // (Ships still in a port when its base falls are lost; aircraft at its airfield fly to the nearest own airfield in their range if
    // they can, else they are lost) Sasebo's groups in port when it falls to the line; Tsuiki's squadrons, once to another field, once with
    // none in reach.
    public static void ShipsLeftInPortAreLostAndAircraftFlyOutOrAreLost()
    {
        CampaignSim sim = NewSim("pacific_1985_red_tide");
        CampaignState state = sim.State;
        List<TaskForce> inPort = state.TaskForces.Where(t => t.PortId == "sasebo" && t.Convoy == null).ToList();
        Assert.True(inPort.Count > 0, "groups in Sasebo");
        int ships = inPort.Sum(t => t.Ships.Count);
        double will = WarWill.Of(state, "blue");
        sim.Fronts.HandOver(CellOf(sim, "sasebo"), "red");
        Wait(sim, 24.1);
        Assert.True(state.OwnerOf("sasebo") == "red", "Sasebo fell");
        Assert.True(inPort.All(t => !state.TaskForces.Contains(t)), "its groups lost in port");
        Assert.True(Told(sim, "blue", "Lost in port as Sasebo fell") && Told(sim, "red", $"enemy ship{(ships == 1 ? " was" : "s were")} caught in port at Sasebo"), "both told");
        Assert.True(state.WarWill.Changes.Any(c => c.SideId == "blue" && c.Cause.StartsWith("Caught in port when Sasebo fell")), "in blue's war will as losses");
        Assert.True(WarWill.Of(state, "blue") < will, "blue's war will down");
        Assert.True(state.Fronts.Events.Any(e => e.Kind == FrontEventKind.ShipsLostInPort && e.Name == "Sasebo" && e.FrontId == "kyushu"), "its event");

        Squadron squadron = state.Squadrons.FirstOrDefault(s => s.BaseId == "tsuiki") ?? state.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0);
        squadron.BaseId = "tsuiki";
        sim.Fronts.HandOver(CellOf(sim, "tsuiki"), "red");
        Wait(sim, 24.1);
        Assert.True(state.OwnerOf("tsuiki") == "red", "Tsuiki fell");
        Assert.True(state.Squadrons.Contains(squadron) && squadron.BaseId != "tsuiki" && state.OwnerOf(squadron.BaseId) == "blue", $"flew out to {squadron.BaseId}");

        CampaignSim far = NewSim("pacific_1985_red_tide");
        Squadron lost = far.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0 && !s.Airframes.Any(a => far.Catalog.Aircraft(a.UnitIni)?.CruiseRangeNm > 6000));
        lost.BaseId = "tsuiki";
        double range = lost.Airframes.Select(a => far.Catalog.Aircraft(a.UnitIni)?.CruiseRangeNm ?? 0).Min();
        foreach (BaseDefinition b in far.State.Definition.bases.Where(b => b.id != "tsuiki" && GeoPoint.DistanceNm(far.State.Position(b), far.State.Position(far.State.Base("tsuiki"))) <= range))
            far.State.BaseOwner[b.id] = "red";
        far.Fronts.HandOver(CellOf(far, "tsuiki"), "red");
        Wait(far, 24.1);
        Assert.True(!far.State.Squadrons.Contains(lost) && Told(far, "blue", $"{lost.Name} was lost at {far.State.Base("tsuiki").name}"), $"no field in range ({range:0} nm): lost");
    }

    // (A displaced division goes to the nearest own cell connected through its own ground, or to its main supplied group, and does not
    // jump across enemy lines) Red takes Chinhae from the sea: its cell red's, the blue division there moved to a blue cell next to it, the
    // landing ashore as a division; a blue division in a one-cell pocket goes to blue's nearest supplied cell by land.
    public static void ANavalCaptureMovesTheCellAndDisplacesDivisionsSensibly()
    {
        CampaignSim sim = NewSim("pacific_1985_red_tide");
        CampaignState state = sim.State;
        LandCell cell = CellOf(sim, "chinhae");
        DivisionState rok = state.Fronts.Divisions.First(d => d.SideId == "blue");
        rok.CellId = cell.Id;
        TaskForce landing = OffBase(sim, "red", "chinhae", 180);
        TaskForce passing = AtSea(sim, state.TaskForces.Where(t => t.SideId == "red" && t != landing && t.Convoy == null && sim.Invasions.Battalions(t) > 0).OrderBy(t => t.Id).First(),
                                  GeoPoint.Offset(state.Position(state.Base("chinhae")), 200, 12));
        int passingBattalions = sim.Invasions.Battalions(passing);
        Assert.True(sim.Invasions.Battalions(landing) > 0, "a red landing off Chinhae");
        int divisions = state.Fronts.Divisions.Count;
        sim.Invasions.Capture(state.Base("chinhae"), "red", new List<GroundUnit>());
        Assert.True(sim.Fronts.OwnerOf(cell) == "red", "its cell follows the base");
        Assert.True(cell.Neighbours.Any(n => n.Id == rok.CellId) && sim.Fronts.OwnerOf(sim.Fronts.Map.Cell(rok.CellId)) == "blue", $"moved next door, its own ground: {rok}");
        DivisionState ashore = state.Fronts.Divisions.Last();
        Assert.True(state.Fronts.Divisions.Count == divisions + 1 && ashore.SideId == "red" && ashore.CellId == cell.Id, $"the landing ashore as one division: {ashore}");
        // ((LAND-10) Kept for the guards, as a beachhead is; not a beachhead.)
        Assert.True(state.Fronts.PortLandings.Count == 1 && state.Fronts.PortLandings[0].CellId == cell.Id && state.Fronts.PortLandings[0].SideId == "red"
                    && state.Fronts.PortLandings[0].At == state.Now && state.Fronts.Beachheads.Count == 0, "a port landing recorded for the guards");
        BaseDefinition port = state.Definition.bases.First(b => state.OwnerOf(b.id) == "blue" && b.kind != BaseKind.AirBase && !b.depot && sim.Invasions.LiftOf(landing) >= sim.Invasions.Required("red", b));
        Assert.True(sim.Invasions.Battalions(landing) == 0 && landing.Ships.Where(s => sim.Invasions.LiftOf(s) > 0).All(sim.Invasions.Empty), "its landing ships empty");
        Assert.True(sim.Invasions.AssaultRefused(landing, port)?.Contains("embark again") == true, $"said so: {sim.Invasions.AssaultRefused(landing, port)}");
        Assert.True(sim.Invasions.Battalions(passing) == passingBattalions && passingBattalions > 0, "the group passing by keeps its battalions");

        CampaignSim pocket = NewSim("pacific_1985_red_tide");
        LandCell lone = pocket.Fronts.CellsOf("korea").Where(c => pocket.Fronts.OwnerOf(c) == "blue" && c.Neighbours.Length == 6).OrderBy(c => c.Index).Skip(40).First();
        foreach (LandCell n in lone.Neighbours)
            pocket.Fronts.SetOwner(n, "red");
        DivisionState cut = pocket.State.Fronts.Divisions.First(d => d.SideId == "blue");
        cut.CellId = lone.Id;
        pocket.Fronts.HandOver(lone, "red");
        LandCell to = pocket.Fronts.Map.Cell(cut.CellId);
        Assert.True(to != null && to != lone && pocket.Fronts.OwnerOf(to) == "blue" && GeoPoint.DistanceNm(to.Centre, lone.Centre) < 60, $"to a blue cell nearby: {cut}");
        Assert.True(pocket.State.Fronts.Divisions.Contains(cut), "not destroyed");
    }

    // (A capital costs its owner -15 and gives the taker +10; a major city -6/+4; a minor one -2/+1; retaking reverses it) Korea's
    // cities and (H1b-2: every key city on the map) Tokyo.
    // (1.0.1: the land war will change divided by 2, rounded up: -8/+5, -3/+2, -1/+1.)
    public static void CitiesMoveWarWillByTierAndBackOnRetake()
    {
        CampaignSim sim = NewSim("pacific_1985_red_tide");
        CampaignState state = sim.State;
        WarWill.TestSet(state, "blue", 100);
        WarWill.TestSet(state, "red", 120);
        foreach (var (city, loss, gain) in new[] { ("Seoul", 8.0, 5.0), ("Busan", 3.0, 2.0), ("Daejeon", 1.0, 1.0), ("Tokyo", 8.0, 5.0), ("Nagoya", 3.0, 2.0) })
        {
            LandCell cell = CityCell(sim, city);
            Assert.True(sim.Fronts.StartOwnerOf(cell) == "blue", $"{city} blue's at the start");
            double blue = WarWill.Of(state, "blue"), red = WarWill.Of(state, "red");
            sim.Fronts.HandOver(cell, "red");
            Assert.True(Math.Abs(WarWill.Of(state, "blue") - (blue - loss)) < 1e-9 && Math.Abs(WarWill.Of(state, "red") - (red + gain)) < 1e-9,
                        $"{city} lost: blue {WarWill.Of(state, "blue") - blue}, red {WarWill.Of(state, "red") - red}");
            Assert.True(state.WarWill.Changes.Any(c => c.SideId == "blue" && c.Cause == $"{city} lost" && c.Kind == WarWillCause.Front), $"\"{city} lost\" in the breakdown");
            sim.Fronts.HandOver(cell, "red");
            Assert.True(Math.Abs(WarWill.Of(state, "blue") - (blue - loss)) < 1e-9, $"{city}: once only");
            sim.Fronts.HandOver(cell, "blue");
            Assert.True(Math.Abs(WarWill.Of(state, "blue") - blue) < 1e-9 && Math.Abs(WarWill.Of(state, "red") - red) < 1e-9, $"{city} retaken: reversed");
            Assert.True(state.WarWill.Changes.Any(c => c.SideId == "blue" && c.Cause == $"{city} retaken"), $"\"{city} retaken\"");
        }
        Assert.True(Told(sim, "blue", "Seoul has fallen to the enemy.") && Told(sim, "red", "Our troops have taken Seoul."), "both told");
        Assert.True(new KeyCityDefinition { weight = 5 }.Tier == "capital" && new KeyCityDefinition { weight = 3 }.Tier == "major"
                    && new KeyCityDefinition { weight = 1 }.Tier == "minor" && new KeyCityDefinition { weight = 5, tier = "minor" }.Tier == "minor", "the tiers");
    }

    // (The loser takes a war will blow about the size of the front; never closed for good, the blow paid once each
    // time a side loses the front, no double-paying for the same loss) Korea all red's: quiet, blue -30, the war going on; blue's capture
    // of Chinhae opens it again; red holding all of it again costs blue nothing more; blue winning it back costs red its blow; the blow of
    // each region, and of a country's front by its key cities.
    public static void AFrontWonGoesQuietWithASizedBlowOnceALoss()
    {
        CampaignSim sim = NewSim("pacific_1985_red_tide");
        CampaignState state = sim.State;
        LandFrontState korea = state.Fronts.Front("korea");
        void All(string side)
        {
            state.Fronts.Divisions.RemoveAll(d => d.SideId != side && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "korea");
            foreach (LandCell c in sim.Fronts.CellsOf("korea"))
                sim.Fronts.SetOwner(c, side);
        }
        Assert.True(korea.Open, "Korea open at the start");
        state.BaseOwner["chinhae"] = "red";
        All("red");
        double blue = WarWill.Of(state, "blue");
        Hours(sim, 1);
        Assert.True(!korea.Open && korea.WonBy == "red" && korea.LostBy == "blue", "quiet, won by red");
        // (1.0.1: the fronts' blows halved, rounded up; Korea 15, it was 30.)
        Assert.True(Math.Abs(WarWill.Of(state, "blue") - (blue - 15)) < 1e-9, $"blue -15 ({WarWill.Of(state, "blue") - blue})");
        Assert.True(state.WarWill.Changes.Any(c => c.SideId == "blue" && c.Cause == "Korea lost"), "\"Korea lost\"");
        Assert.True(!state.Decided, "Korea lost: no end");
        Assert.True(Told(sim, "blue", "Korea is lost") && Told(sim, "red", "Korea is won"), "both told");
        OffBase(sim, "blue", "chinhae", 180);
        sim.Invasions.Capture(state.Base("chinhae"), "blue", new List<GroundUnit>());
        Assert.True(korea.Open && korea.WonBy == null && state.Fronts.Divisions.Any(d => d.SideId == "blue" && d.CellId == CellOf(sim, "chinhae").Id), "a capture opens it again");
        All("red");
        Hours(sim, 1);
        Assert.True(!korea.Open && state.WarWill.Changes.Count(c => c.SideId == "blue" && c.Cause == "Korea lost") == 1, "the same loss: paid once");
        LandCell busan = CityCell(sim, "Busan");
        foreach (LandCell c in busan.Neighbours.Append(busan))
            sim.Fronts.SetOwner(c, "blue");
        Hours(sim, 1);
        Assert.True(korea.Open, "Busan and the cells about it blue's again: open");
        All("blue");
        Hours(sim, 1);
        Assert.True(!korea.Open && korea.WonBy == "blue" && korea.LostBy == "red" && state.WarWill.Changes.Count(c => c.SideId == "red" && c.Cause == "Korea lost") == 1,
                    "won back: red's blow");
        var blows = new Dictionary<string, double>();
        foreach (string folder in new[] { "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
            foreach (LandRegionDefinition f in Campaign(folder).Definition.Regions.Where(r => r.cities.Count > 0))
                blows[f.id] = FrontOutcomes.Blow(f.cities);
        // (1.0.1: halved, rounded up: Kyushu and Hokkaido 5, North Norway 9, Taiwan 12, Korea and the Central
        // Front 15; they were 10, 18, 24 and 30.)
        Assert.True(blows["kyushu"] == 5 && blows["hokkaido"] == 5 && blows["korea"] == 15 && blows["central_front"] == 15 && blows["taiwan"] == 12
                    && blows["north_norway"] == 9, string.Join(", ", blows.Select(b => $"{b.Key} {b.Value}")));
        Assert.True(FrontOutcomes.BlowLeast == 5 && FrontOutcomes.BlowMost == 15, "5 to 15");
        double japan = sim.FrontOutcomes.Blow("Japan"), china = sim.FrontOutcomes.Blow("China");
        Console.WriteLine($"    a country's front's blow: Japan {japan}, China {china}");
        Assert.True(japan == 5 && china == 12, "countries' blows by their key cities");
    }

    // ((Audit L26) Korea, held by both at the start (no owner): won whole by one side, then entered by land by the other, its opening offensive
    // is the newcomer's, whichever side that is (the first side's before, whoever came back).)
    public static void AQuietFrontReopenedByLandOpensForTheNewcomer()
    {
        foreach (var (winner, newcomer) in new[] { ("blue", "red"), ("red", "blue") })
        {
            CampaignSim sim = NewSim("pacific_1985_red_tide");
            CampaignState state = sim.State;
            LandFrontState korea = state.Fronts.Front("korea");
            state.Fronts.Divisions.RemoveAll(d => d.SideId != winner && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "korea");
            foreach (LandCell c in sim.Fronts.CellsOf("korea"))
                sim.Fronts.SetOwner(c, winner);
            if (winner == "red")
                state.BaseOwner["chinhae"] = "red";
            Hours(sim, 1);
            Assert.True(!korea.Open && korea.WonBy == winner, $"quiet, won by {winner}");
            LandCell busan = CityCell(sim, "Busan");
            foreach (LandCell c in busan.Neighbours.Append(busan))
                sim.Fronts.SetOwner(c, newcomer);
            Hours(sim, 1);
            Assert.True(korea.Open && korea.Opener == newcomer, $"{winner}'s Korea entered by {newcomer}: opened by {newcomer} ({korea.Opener})");
        }
    }

    // (The war is lost on land when blue holds no land in continental Europe (Iberia not counted) or Japan is completely
    // invaded; red loses on land in the Atlantic only (Moscow and its core); in the Pacific red can only lose through war will) North Norway
    // (its Oslo fjord) lost: a blow, no end; blue's continental Europe lost (its islands and Portugal aside): the end; Moscow alone: not yet, with half the
    // Soviet land: the end; Japan, every cell and then every base: the end; all of red's land in the Pacific: no end.
    public static void TheWarEndsOnLandPerCampaign()
    {
        void Take(CampaignSim sim, Func<LandCell, bool> which, string side)
        {
            foreach (LandCell c in sim.Fronts.Map.Cells.Where(which))
                sim.Fronts.SetOwner(c, side);
            sim.State.Fronts.Divisions.RemoveAll(d => sim.Fronts.OwnerOf(sim.Fronts.Map.Cell(d.CellId)) != d.SideId);
        }
        // (Norway all red but its Oslo fjord at the start, H1b-2: the fjord lost, Norway is won by red, a blow, no end.)
        CampaignSim norway = NewSim("atlantic_1972_hold_the_gap");
        Take(norway, c => norway.Fronts.FrontOf(c) == "Norway", "red");
        Hours(norway, 1);
        Assert.True(norway.State.Fronts.Front("Norway").WonBy == "red" && norway.State.WarWill.Changes.Any(c => c.SideId == "blue" && c.Cause == "Norway lost") && !norway.State.Decided,
                    "Norway lost: a blow, no end");

        CampaignSim europe = NewSim("atlantic_1972_hold_the_gap");
        LandEndDefinition continent = europe.FrontOutcomes.Ends.First(e => e.loser == "blue");
        var countries = new HashSet<string>(continent.countries);
        Take(europe, c => countries.Contains(c.Country) && europe.Fronts.PieceSize[c.Index] >= continent.minPieceCells && c.Centre.Lat < 60, "red");
        europe.FrontOutcomes.EndsTheWar();
        Assert.True(!europe.State.Decided, "Norway's south still blue's: not yet");
        Take(europe, c => countries.Contains(c.Country) && europe.Fronts.PieceSize[c.Index] >= continent.minPieceCells, "red");
        Assert.True(europe.Fronts.OwnerOf(europe.Fronts.Map.CellAt(38.72, -9.14)) == "blue" && europe.Fronts.OwnerOf(europe.Fronts.Map.CellAt(37.6, 14.0)) == "blue",
                    "Lisbon and Sicily still blue's");
        Hours(europe, 1);
        Assert.True(europe.State.Decided && europe.State.Victor == "red" && europe.State.EndedBy == WarEndKind.Overrun && europe.State.OverrunWhat == "continental Europe",
                    $"continental Europe lost: the war is over ({europe.State.OverrunWhat})");
        Assert.True(WarEnding.TierOf(europe.State, "blue") == WarTier.DecisiveDefeat && WarEnding.HowText(europe.State, "blue").Contains("continental Europe"), WarEnding.HowText(europe.State, "blue"));

        CampaignSim moscow = NewSim("atlantic_1972_hold_the_gap");
        LandCell kremlin = CityCell(moscow, "Moscow");
        // (Checked by the hour itself, no base near Moscow: the sim stepped, not EndsTheWar called.)
        Take(moscow, c => c == kremlin, "blue");
        Hours(moscow, 2);
        Assert.True(!moscow.State.Decided, "Moscow alone: not yet");
        var soviet = moscow.Fronts.Map.Cells.Where(c => c.Country == "USSR").OrderBy(c => GeoPoint.DistanceNm(c.Centre, kremlin.Centre)).ToList();
        var core = new HashSet<LandCell>(soviet.Take(soviet.Count / 2 + 1));
        Take(moscow, core.Contains, "blue");
        Hours(moscow, 1);
        Assert.True(moscow.State.Decided && moscow.State.Victor == "blue" && moscow.State.OverrunWhat == "Moscow", $"Moscow and half the Soviet land: the end ({moscow.State.OverrunWhat})");

        CampaignSim japan = NewSim("east_asia_1985");
        CampaignState state = japan.State;
        var japanese = japan.Fronts.Map.Cells.Where(c => c.Country == "Japan").ToList();
        foreach (LandCell c in japanese.Skip(1))
            japan.Fronts.SetOwner(c, "red");
        japan.FrontOutcomes.EndsTheWar();
        Assert.True(!state.Decided, "one Japanese cell still blue's: not yet");
        japan.Fronts.SetOwner(japanese[0], "red");
        TerritoryDefinition home = state.Definition.territories["blue"].First(t => t.name == "Japan");
        List<BaseDefinition> bases = state.Definition.bases.Where(b => home.Contains(b.lat, b.lon) || japan.Fronts.Map.Cells.Any(c => c.Country == "Japan" && c.BaseIds.Contains(b.id))).ToList();
        foreach (BaseDefinition b in bases.Skip(1))
            state.BaseOwner[b.id] = "red";
        japan.FrontOutcomes.EndsTheWar();
        Assert.True(!state.Decided, $"{bases[0].name} still blue's: not yet");
        state.BaseOwner[bases[0].id] = "red";
        japan.FrontOutcomes.EndsTheWar();
        Assert.True(state.Decided && state.Victor == "red" && state.EndedBy == WarEndKind.Overrun && state.OverrunWhat == "Japan", "Japan completely invaded: the war is over");

        CampaignSim pacific = NewSim("pacific_1985_red_tide");
        Take(pacific, c => c.StartSide == "red", "blue");
        Hours(pacific, 1);
        Assert.True(!pacific.State.Decided, "all of red's land in the Pacific: no end on land");
    }

    // (It always opens a front if the territory behind is enemy; H1b-2: any enemy coastal cell works) Kyushu opens on red's
    // capture of Sasebo, the landing ashore as one division; a red landing holding off Hokkaido's coast 4 h lands on its nearest coastal cell
    // and opens Hokkaido; one off Honshu opens Japan's front; one passing through, or holding off a port to take it, lands nowhere.
    public static void ALandingOnAnyEnemyCoastOpensAFront()
    {
        CampaignSim sim = NewSim("east_asia_1985");
        CampaignState state = sim.State;
        LandFrontState kyushu = state.Fronts.Front("kyushu");
        Assert.True(!kyushu.Open, "Kyushu quiet at the start");
        TaskForce landing = OffBase(sim, "red", "sasebo", 270);
        Assert.True(sim.Invasions.Battalions(landing) >= Invasions.AiBattalions, "a red landing off Sasebo");
        sim.Invasions.Capture(state.Base("sasebo"), "red", new List<GroundUnit>());
        LandCell cell = CellOf(sim, "sasebo");
        Assert.True(kyushu.Open && sim.Fronts.OwnerOf(cell) == "red", "Kyushu open, Sasebo's cell red's");
        Assert.True(state.OwnerOf("tsuiki") == "blue", "Tsuiki still blue's");
        List<DivisionState> red = state.Fronts.Divisions.Where(d => d.SideId == "red" && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "kyushu").ToList();
        Assert.True(red.Count == 1 && red[0].CellId == cell.Id && red[0].Type == "marines", $"one division ashore: {string.Join("; ", red)}");
        Assert.True(kyushu.Entries.TryGetValue("red", out string entry) && entry == cell.Id, "red's reinforcements through Sasebo");
        Assert.True(sim.Invasions.Battalions(landing) == 0 && landing.Ships.Where(s => sim.Invasions.LiftOf(s) > 0).All(sim.Invasions.Empty), "its landing ships empty");
        Assert.True(Told(sim, "blue", "Kyushu: the enemy is ashore at") && Told(sim, "red", "Kyushu: our troops are ashore at"), "front opened, both told");
        Assert.True(state.Fronts.Events.Any(e => e.Kind == FrontEventKind.FrontOpened && e.FrontId == "kyushu"), "its event");

        foreach (var (front, lat, lon) in new[] { ("hokkaido", 42.98, 144.38), ("Japan", 37.92, 139.04) })
        {
            CampaignSim north = NewSim("east_asia_1985");
            TaskForce soviet = AtSea(north, Landing(north, "red"), SeaOff(north, lat, lon));
            north.FrontOutcomes.Update();
            Wait(north, 3.9);
            Assert.True(north.State.Fronts.Front(front)?.Open != true, $"{front}: holding, not yet");
            Wait(north, 0.2);
            LandFrontState opened = north.State.Fronts.Front(front);
            Assert.True(opened != null && opened.Open, $"{front} open after 4 h");
            DivisionState ashore = north.State.Fronts.Divisions.Single(d => d.SideId == "red" && north.Fronts.FrontOf(north.Fronts.Map.Cell(d.CellId)) == front);
            LandCell beach = north.Fronts.Map.Cell(ashore.CellId);
            Assert.True(beach.Coast && north.Fronts.OwnerOf(beach) == "red" && opened.Entries["red"] == beach.Id && GeoPoint.DistanceNm(beach.Centre, soviet.Position) < 30,
                        $"{front}: ashore on the coast nearest: {beach}");
            Assert.True(north.Invasions.Battalions(soviet) == 0, $"{front}: its landing ships empty");
        }
        CampaignSim passing = NewSim("east_asia_1985");
        TaskForce by = AtSea(passing, Landing(passing, "red"), SeaOff(passing, 42.98, 144.38));
        by.Route.Add(new RoutePoint { Point = GeoPoint.Offset(by.Position, 0, 100) });
        passing.FrontOutcomes.Update();
        Wait(passing, 5);
        Assert.True(!passing.State.Fronts.Front("hokkaido").Open && passing.State.Fronts.Owners.Count == 0, "passing through: nothing");
    }

    // (H1b-2: divisions and garrisons; the defender's AI sends divisions to a new front (a landing)) A Soviet landing on Honshu meets
    // the garrisons there (worn as it attacks; it gains ground slowly), and a Japanese division in the rear joined to it by land is sent to it.
    public static void ALandingBehindTheLinesMeetsAGarrisonAndTheDefenderSendsDivisions()
    {
        CampaignSim sim = NewSim("east_asia_1985");
        CampaignState state = sim.State;
        LandCell tokyo = CityCell(sim, "Tokyo");
        // ((Rework I0; I1's real orders of battle) Japan's own divisions on Honshu taken off first: the ones about Niigata would hold the
        // beachhead's line themselves, and the rule sending the rear is what is looked at.)
        state.Fronts.Divisions.RemoveAll(d => d.SideId == "blue" && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "Japan");
        DivisionState reserve = sim.Fronts.AddDivision("blue", "Japan", "infantry", "JGSDF 1st Division", tokyo, 100);
        TaskForce soviet = AtSea(sim, Landing(sim, "red"), SeaOff(sim, 37.92, 139.04));
        sim.FrontOutcomes.Update();
        Wait(sim, 4.1);
        DivisionState ashore = state.Fronts.Divisions.Single(d => d.SideId == "red" && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "Japan");
        LandCell beach = sim.Fronts.Map.Cell(ashore.CellId);
        Assert.True(beach.Neighbours.Where(n => sim.Fronts.OwnerOf(n) == "blue").All(n => sim.Fronts.Battle.GarrisonLeft(n) == LandBattle.GarrisonOrg), "garrisons about the beachhead");
        // ((1.0.4) Hour by hour: the reserve now marches all the way to the beachhead, and may be back at Tokyo by the third day.)
        bool sent = false;
        for (int hour = 0; hour < 72; hour++)
        {
            Hours(sim, 1);
            sent |= reserve.MarchTo != null || reserve.CellId != tokyo.Id;
        }
        int taken = sim.Fronts.HeldIn("Japan", "red");
        Console.WriteLine($"    three days ashore near Niigata: red holds {taken} cells; {state.Fronts.Garrisons.Count} garrisons worn; {ashore}; the reserve {reserve} (marching to {reserve.MarchTo ?? "-"})");
        Assert.True(state.Fronts.Garrisons.Count > 0, "garrisons worn by the fighting");
        // ((1.0.4, the statistics study's tuning: both AIs send troops, an empty or new front is a
        // priority: the rear division now marches all the way to the beachhead; and an attack costs the attacker more) OPEN at the
        // time: the landing no longer keeps a cell for three days here. The reserve from Tokyo reaches it and the marines, at no
        // organisation, hold nothing (0 cells; 1 to 12 before). The bar: slowly if at all.)
        // ((1.0.4: the middle set on all three for the land numbers) The same under them (0 cells): it is the reserve's
        // march to the new front that decides this scene, its own rule, not the three numbers.)
        Assert.True(taken <= 12, $"it gains ground slowly, if it holds any ({taken} cells)");
        Assert.True(sent, $"the rear division sent in those three days: {reserve}");
    }

    // Defended by its owner, a landing thrown back puts the front back to quiet, no blow to the attacker; a later capture
    // there opens it again.
    public static void AThrownBackLandingLeavesTheFrontQuietAndALaterCaptureReopensIt()
    {
        CampaignSim sim = NewSim("east_asia_1985");
        CampaignState state = sim.State;
        LandFrontState kyushu = state.Fronts.Front("kyushu");
        OffBase(sim, "red", "sasebo", 270);
        sim.Invasions.Capture(state.Base("sasebo"), "red", new List<GroundUnit>());
        Assert.True(kyushu.Open, "opened");
        int japanese = state.Fronts.Divisions.Count(d => d.SideId == "blue" && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "kyushu");
        double red = WarWill.Of(state, "red");
        sim.Fronts.HandOver(CellOf(sim, "sasebo"), "blue");
        Assert.True(!state.Fronts.Divisions.Any(d => d.SideId == "red" && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "kyushu"), "the beachhead lost, its division with it");
        Hours(sim, 1);
        Assert.True(!kyushu.Open && kyushu.WonBy == "blue" && kyushu.LostBy == null
                    && state.Fronts.Divisions.Count(d => d.SideId == "blue" && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId)) == "kyushu") == japanese,
                    "thrown back: quiet, the Japanese divisions kept");
        Assert.True(Math.Abs(WarWill.Of(state, "red") - red) < 1e-9 && Told(sim, "red", "the landing has failed"), $"no blow to red ({WarWill.Of(state, "red") - red})");
        Wait(sim, 24.1);
        Assert.True(state.OwnerOf("sasebo") == "blue", "Sasebo back to blue with its ground");
        OffBase(sim, "red", "sasebo", 300);
        sim.Invasions.Capture(state.Base("sasebo"), "red", new List<GroundUnit>());
        Assert.True(kyushu.Open && kyushu.WonBy == null && state.Fronts.Divisions.Any(d => d.SideId == "red" && d.CellId == CellOf(sim, "sasebo").Id) && kyushu.Entries.ContainsKey("red"),
                    "a later capture opens it again");
        Assert.True(state.Fronts.Events.Count(e => e.Kind == FrontEventKind.FrontOpened && e.FrontId == "kyushu") == 2, "opened twice");
        sim.Fronts.HandOver(CellOf(sim, "tsuiki"), "red");
        Assert.True(state.Fronts.ForSide("blue").Any(e => e.Kind == FrontEventKind.BaseThreatened && e.Name == state.Base("tsuiki").name)
                    && !state.Fronts.ForSide("red").Any(e => e.Kind == FrontEventKind.BaseThreatened && e.SideId == "blue")
                    && state.Fronts.ForSide("red").Any(e => e.Kind == FrontEventKind.FrontOpened), "the events' audience");
    }

    // Kyushu's landing ships empty; in a friendly port they embark again after a day at a depot or naval base, two at any other; at sea the time starts again.
    public static void ReembarkingAtANonDepotFriendlyPort()
    {
        CampaignSim sim = NewSim("east_asia_1985");
        CampaignState state = sim.State;
        TaskForce landing = OffBase(sim, "red", "sasebo", 270);
        int full = sim.Invasions.Battalions(landing);
        sim.Invasions.Capture(state.Base("sasebo"), "red", new List<GroundUnit>());
        Assert.True(sim.Invasions.Battalions(landing) == 0, "empty");
        BaseDefinition port = state.Definition.bases.First(b => b.kind == BaseKind.Port && state.OwnerOf(b.id) == "red" && !state.IsDepot(b));
        double hours = sim.Invasions.ReembarkHoursAt(port);
        Assert.True(hours == Invasions.ReembarkPortHours && sim.Invasions.ReembarkHoursAt(state.Base("vladivostok") ?? state.Definition.bases.First(b => b.kind == BaseKind.NavalBase)) == Invasions.ReembarkHours,
                    "48 h at a port, 24 h at a naval base");
        Wait(sim, 30);
        Assert.True(sim.Invasions.Battalions(landing) == 0, "at sea: still empty");
        landing.PortId = port.id;
        landing.Position = state.Position(port);
        Wait(sim, 0);
        Wait(sim, hours - 1);
        Assert.True(sim.Invasions.Battalions(landing) == 0, $"{hours - 1} h in {port.name}: not yet");
        Wait(sim, 1);
        Assert.True(sim.Invasions.Battalions(landing) == full && !landing.Ships.Any(sim.Invasions.Empty), $"embarked at {port.name}, no depot ({sim.Invasions.Battalions(landing)} of {full})");
        Assert.True(Told(sim, "red", $"has embarked {full} battalion"), "told");
    }

    // (The same rules apply to the AI: it reacts to the warning and sails its ships out) Red Tide (the player
    // red): blue's groups in Sasebo, warned, sail for another port at the AI's next plan.
    public static void AiShipsSailOnTheWarning()
    {
        CampaignSim sim = NewSim("pacific_1985_red_tide");
        CampaignState state = sim.State;
        List<TaskForce> inPort = state.TaskForces.Where(t => t.PortId == "sasebo" && t.Convoy == null && t.SideId == "blue").ToList();
        Assert.True(inPort.Count > 0 && !state.IsPlayerSide("blue"), "blue's AI groups in Sasebo");
        sim.Fronts.HandOver(CellOf(sim, "sasebo"), "red");
        Assert.True(state.Fronts.Threat("sasebo") != null, "Sasebo warned");
        sim.AI.Memory("blue").NextPlan = state.Now;
        sim.AI.Update();
        foreach (TaskForce t in inPort.Where(state.TaskForces.Contains))
            Assert.True(t.AtSea || sim.AI.Memory("blue").TaskOf(t.Id) is ReturnTask { PortId: not "sasebo" }, $"{t.Name} sails ({sim.AI.Memory("blue").TaskOf(t.Id)?.GetType().Name}, at sea {t.AtSea})");
        Assert.True(inPort.Any(t => t.AtSea && t.DestinationPortId != null && t.DestinationPortId != "sasebo"), "out, for another port");
    }

    // The save in the middle of a warning (a cell taken, its base holding out, a landing ship empty, a city lost): written and read the same
    // to the byte, and the base falling at its deadline from the loaded save as from the kept one.
    public static void ASaveRoundTripsMidWarning()
    {
        const string folder = "east_asia_1985";
        CampaignSim sim = NewSim(folder);
        CampaignState state = sim.State;
        TaskForce landing = OffBase(sim, "red", "sasebo", 270);
        sim.Invasions.Capture(state.Base("sasebo"), "red", new List<GroundUnit>());
        sim.Fronts.HandOver(CellOf(sim, "sasebo"), "blue");
        sim.Fronts.HandOver(CityCell(sim, "Fukuoka"), "red");
        Assert.True(state.Fronts.Threat("sasebo")?.CellLost == true && state.Fronts.EmptyShips.Count > 0 && state.Fronts.Events.Count > 0
                    && state.Fronts.CitiesLost.Contains("Fukuoka"), "mid-warning");
        CampaignDefinition definition = Campaign(folder).Definition;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "warning" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        var (again, _) = Load(loaded, folder);
        Assert.True(again.State.Fronts.Threat("sasebo")?.Deadline == state.Fronts.Threat("sasebo").Deadline
                    && again.State.Fronts.CitiesLost.SequenceEqual(state.Fronts.CitiesLost), "the deadline and the cities kept");
        // ((LAND-10) The port landing for the guards kept too.)
        Assert.True(state.Fronts.PortLandings.Count == 1 && again.State.Fronts.PortLandings.Count == 1 && again.State.Fronts.PortLandings[0].CellId == state.Fronts.PortLandings[0].CellId
                    && again.State.Fronts.PortLandings[0].At == state.Fronts.PortLandings[0].At, "the port landing kept");
        Wait(sim, 24.1);
        Wait(again, 24.1);
        Assert.True(state.OwnerOf("sasebo") == "blue" && again.State.OwnerOf("sasebo") == "blue", "fallen in both");
        Assert.True(sim.Invasions.Battalions(landing) == again.Invasions.Battalions(again.State.TaskForces.First(t => t.Id == landing.Id)), "the landing ships alike");
    }

    // (What the island rule does to Japan, the UK, Taiwan and red's Sakhalin) The places whose supply the
    // six weeks print: the holder's supply there.
    private static IEnumerable<(string Name, double Lat, double Lon)> Islands(string folder) => folder.StartsWith("atlantic")
        ? new[] { ("London", 51.5, -0.12), ("Reykjavik", 64.14, -21.9), ("Paris", 48.86, 2.35), ("Athens", 37.98, 23.73), ("Ankara", 39.93, 32.85) }
        : new[] { ("Tokyo", 35.68, 139.69), ("Fukuoka", 33.59, 130.40), ("Taipei", 25.03, 121.56), ("Yuzhno-Sakhalinsk", 46.96, 142.74), ("Seoul", 37.57, 126.98) };

    private static double Supplied(CampaignSim sim, double lat, double lon)
    {
        LandCell cell = sim.Fronts.Map.CellAt(lat, lon) ?? sim.Fronts.Map.NearestCell(lat, lon, 15);
        return sim.Fronts.SupplyAt(cell, sim.Fronts.OwnerOf(cell));
    }

    // (H3_SIX_WEEKS set: a six-week look) Each campaign's full sim for six weeks under the fast-forward (every contact auto-resolved,
    // offers turned down, a passive player): what fell on land, when, the war will, and the cells held per side.
    public static void SixWeeksOfWar()
    {
        if (Environment.GetEnvironmentVariable("H3_SIX_WEEKS") == null)
        {
            Console.WriteLine("    (set H3_SIX_WEEKS to run the six weeks)");
            return;
        }
        foreach (string folder in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            CampaignSim sim = NewSim(folder);
            CampaignState state = sim.State;
            DateTime end = state.Now.AddDays(42);
            Console.WriteLine($"    {folder}: start {string.Join(", ", state.Definition.sides.Select(s => $"{s.id} {sim.Fronts.Map.Cells.Count(c => sim.Fronts.OwnerOf(c) == s.id)} cells"))}");
            int week = 0;
            while (state.Now < end && !state.Decided)
            {
                DateTime until = state.Now.AddDays(7) < end ? state.Now.AddDays(7) : end;
                while (state.Now < until && !state.Decided)
                {
                    if (state.WarWill.Offer != null)
                        WarEnding.FightOn(state);
                    FastForward run = FastForward.Start(sim, new FastForwardStops { ImportantBattle = false, Admiralty = false }, FastForwardTarget.Date, until, 0, out string refused);
                    if (run == null)
                    {
                        state.PendingEngagement = null;
                        sim.Advance(state.Now.AddMinutes(1));
                        continue;
                    }
                    run.Run(0, null);
                    if (run.Record.Stop == FastForwardStop.Failed)
                        Console.WriteLine($"      failed: {run.Record.StopText} {run.Record.Error?.Split('\n').FirstOrDefault()}");
                }
                week++;
                Console.WriteLine($"      week {week}: will " + string.Join(", ", state.Definition.sides.Select(s => $"{s.id} {WarWill.Of(state, s.id):0}"))
                                  + "; cells " + string.Join(", ", state.Definition.sides.Select(s => $"{s.id} {sim.Fronts.Map.Cells.Count(c => sim.Fronts.OwnerOf(c) == s.id)}"))
                                  + "; open " + string.Join("; ", state.Fronts.Fronts.Where(f => f.Open).Select(f => $"{f.Id} {string.Join("/", state.Definition.sides.Select(s => sim.Fronts.HeldIn(f.Id, s.id)))}"))
                                  + $"; {state.Fronts.Divisions.Count} divisions; supply " + string.Join(", ", Islands(folder).Select(p => $"{p.Name} {Supplied(sim, p.Lat, p.Lon):P0}")));
            }
            foreach (FrontEvent e in state.Fronts.Events.Where(e => e.Kind != FrontEventKind.BaseThreatened))
                Console.WriteLine($"      {e.When:dd MMM HH:mm} {e.FrontId} {e.Kind} {e.Name} ({e.SideId})");
            foreach (WarWillChange c in state.WarWill.Changes.Where(c => c.Kind == WarWillCause.Front))
                Console.WriteLine($"      will {c.When:dd MMM} {c.SideId} {c.Amount:+0;-0} {c.Cause}");
            Console.WriteLine($"      decided: {state.Decided} {state.Victor} {state.EndedBy} {state.OverrunWhat}; {clock.Elapsed.TotalSeconds:0} s");
        }
    }
}
