using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.3, C4) The supply harbour (Core/Sim/Invasions.Harbour.cs): a temporary supply port, as for beach landings, giving stranded troops
// some supply over a supply line from a friendly port, part of the order system; oilers too; troops too; a timer of 48 h before a new
// floating harbour can be placed. The order offered only where its rules hold (each
// refusal said, the nearest coast taken); the 48 h wait (blocks a second, ends, cleared on a refund, saved); the 200 points paid at the order and
// refunded on break-off (another order, in port, merged, driven off its coast, its ships gone, the land lost or linked first, no troops left at
// set-up); set up after 8 h, supplying the pocket as an established beachhead; ended when the land is lost; troops through it only once set up;
// the player's only; a reload mid-unloading finished, and an older save.
internal static class SupplyHarbourTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", ".."));

    // (A cell on the Soviet coast near Nakhodka, as BeachLandingTests' unlinked beachhead: once ours, nothing feeds it but a line from the sea.
    // A second pocket, for the wait, on the Chinese coast near Dalian or Qingdao.)
    private const double NakhodkaLat = 42.82, NakhodkaLon = 132.88;

    private sealed class World
    {
        public CampaignSim Sim;
        public string Player;
        public LandCell Cell;
        public TaskForce Group;
        public DivisionState Troops;
        public GeoPoint Sea;
        public CampaignState State => Sim.State;
    }

    // A red coastal cell with no base near a place, with a beach of navigable water; null with none within 40 nm.
    private static LandCell RedCoast(CampaignSim sim, double lat, double lon)
    {
        var at = new GeoPoint(lat, lon);
        for (double nm = 0; nm <= 40; nm += 4)
            for (int bearing = 0; bearing < 360; bearing += nm == 0 ? 360 : 30)
            {
                GeoPoint p = GeoPoint.Offset(at, bearing, nm);
                if (sim.Fronts.Map.CellAt(p.Lat, p.Lon) is LandCell cell && cell.Coast && sim.Fronts.OwnerOf(cell) == "red" && cell.BaseIds.Length == 0
                    && sim.Invasions.BeachOf(cell, cell.Centre) != null)
                    return cell;
            }
        return null;
    }

    private static void Place(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        if (!group.AtSea)
            sim.Orders.Sortie(group, force: true);
        group.PortId = null;
        group.Position = at;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
        group.Mission = null;
    }

    // A red coast near a place handed over to the player with one of his divisions there: a pocket (cut off: no land source, no port of ours).
    private static LandCell MakePocket(CampaignSim sim, double lat, double lon, string division)
    {
        string player = sim.State.PlayerSideId;
        LandCell cell = RedCoast(sim, lat, lon);
        if (cell == null)
            return null;
        sim.Fronts.HandOver(cell, player);
        sim.Fronts.AddDivision(player, "Japan", "infantry", division, cell, 100);
        sim.Fronts.ForgetPortValues();
        sim.Fronts.ForgetGroups();
        return sim.Fronts.CutOff(cell.Index, sim.Fronts.SideIndex(player)) ? cell : null;
    }

    // The pocket near Nakhodka and our landing group with the most battalions just off its beach; 1,000 points.
    private static World Pocket()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        string player = sim.State.PlayerSideId;
        LandCell cell = MakePocket(sim, NakhodkaLat, NakhodkaLon, "Stranded Division");
        Assert.True(cell != null, "a pocket near Nakhodka");
        var (_, sea) = sim.Invasions.BeachOf(cell, cell.Centre).Value;
        TaskForce group = sim.State.TaskForces.Where(t => t.SideId == player && t.Convoy == null && sim.Invasions.LiftOf(t) > 0)
            .OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        Place(sim, group, sea);
        sim.State.Points[player] = 1000;
        DivisionState troops = sim.State.Fronts.Divisions.Last(d => d.CellId == cell.Id);
        return new World { Sim = sim, Player = player, Cell = cell, Group = group, Troops = troops, Sea = sea };
    }

    // A second pocket (the Chinese coast) and a group of ours with an oiler aboard off its beach, for the wait.
    private static (LandCell Cell, TaskForce Group) SecondPocket(World w)
    {
        LandCell cell = MakePocket(w.Sim, 38.95, 121.62, "Second Division") ?? MakePocket(w.Sim, 36.10, 120.45, "Second Division");
        Assert.True(cell != null, "a second pocket on the Chinese coast");
        TaskForce group = w.State.TaskForces.First(t => t.SideId == w.Player && t.Convoy == null && t != w.Group && t.Ships.Count > 0);
        group.Ships.Add(new Hull { Id = w.State.NextId(), UnitIni = w.State.Definition.replenishment.Keys.First(), Name = "Test Oiler" });
        Place(w.Sim, group, w.Sim.Invasions.BeachOf(cell, cell.Centre).Value.Sea);
        Assert.True(w.Sim.Invasions.HarbourSite(group).Cell == cell, $"(the second pocket nearest it: {w.Sim.Invasions.HarbourSite(group).Refused})");
        return (cell, group);
    }

    // The clock on `hours`, an hour at a time, the land war's outcomes stepped (as BeachLandingTests do: no land battle on top).
    private static void Hours(CampaignSim sim, double hours)
    {
        for (int i = 0; i < hours; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.FrontOutcomes.Update();
        }
    }

    private static string LastBreakOff(World w) => w.State.Messages.LastOrDefault(m => m.Text.Contains("is broken off"))?.Text ?? "";

    // ((Landing or supply ships, oilers too; only where cut off; 200 points) Each
    // refusal with its words; the nearest qualifying coast taken.
    public static void TheOrderIsOfferedOnlyWhereItsRulesHold()
    {
        CampaignSim sim = PortAssaultTests.NewSim();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        TaskForce warships = state.TaskForces.First(t => t.SideId == player && t.Convoy == null && !sim.Invasions.HarbourShips(t));
        Assert.True(sim.Invasions.HarbourRefused(warships)?.Contains("has no landing ships nor replenishment ships") == true, sim.Invasions.HarbourRefused(warships));
        Assert.True(state.Definition.replenishment.Keys.All(k => sim.Invasions.HarbourShip(new Hull { UnitIni = k })), "every replenishment ship, the AO too");
        // Our troops ashore all linked: the first reason, the coast named.
        TaskForce lander = state.TaskForces.First(t => t.SideId == player && t.Convoy == null && sim.Invasions.LiftOf(t) > 0);
        Place(sim, lander, new GeoPoint(37.6, 138.6));
        LandCell home = sim.Fronts.Map.Cells.Where(c => c.Coast && sim.Fronts.OwnerOf(c) == player).OrderBy(c => GeoPoint.DistanceNm(c.Centre, lander.Position)).First();
        sim.Fronts.AddDivision(player, "Japan", "infantry", "Home Division", home, 100);
        string linked = sim.Invasions.HarbourRefused(lander);
        Console.WriteLine($"    {linked}");
        Assert.True(linked != null && linked.StartsWith("Only off a coast our side holds whose troops have no supply link: our troops ") && linked.EndsWith(" are linked to our lines."), linked);
        TaskForce red = state.TaskForces.First(t => t.SideId != player && t.Convoy == null);
        Assert.True(sim.Invasions.HarbourRefused(red) == "Only the player sets up a supply harbour." && sim.Missions.SupplyHarbour(red) == "Only the player sets up a supply harbour.", "player only");

        World w = Pocket();
        Assert.True(w.Sim.Invasions.HarbourRefused(w.Group) == null, $"a pocket off its coast: offered ({w.Sim.Invasions.HarbourRefused(w.Group)})");
        var (cell, beach, refused) = w.Sim.Invasions.HarbourSite(w.Group);
        Assert.True(refused == null && cell == w.Cell && GeoPoint.DistanceNm(beach, w.Cell.Centre) < Invasions.BeachSearchNm, $"the pocket's coast taken: {cell?.Id}");
        // An oiler alone (fuel only) sets one up too.
        string oilerIni = w.State.Definition.replenishment.First(r => r.Value.ammoT <= 0).Key;
        TaskForce oiler = w.State.TaskForces.First(t => t.SideId == w.Player && t.Convoy == null && !w.Sim.Invasions.HarbourShips(t));
        oiler.Ships.Clear();
        oiler.Ships.Add(new Hull { Id = w.State.NextId(), UnitIni = oilerIni, Name = "Test Oiler" });
        Place(w.Sim, oiler, w.Group.Position);
        Assert.True(w.Sim.Invasions.HarbourRefused(oiler) == null && w.Sim.Invasions.HarbourShipsWord(oiler) == "replenishment ships", $"an oiler alone: allowed ({oilerIni})");
        // Not enough points: the second reason.
        w.State.Points[w.Player] = 140;
        Assert.True(w.Sim.Invasions.HarbourRefused(w.Group) == "Not enough points: 200 needed (you have 140).", w.Sim.Invasions.HarbourRefused(w.Group));
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) != null && w.State.Fronts.Beachheads.Count == 0 && w.State.PointsOf(w.Player) == 140, "refused: nothing paid, nothing made");
        // One under way there: a second group is refused, the pocket being fed.
        w.State.Points[w.Player] = 1000;
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "(ordered)");
        string again = w.Sim.Invasions.HarbourSite(oiler).Refused;
        Assert.True(again?.EndsWith("have a beachhead or supply harbour already.") == true, again);
        // No troops in the pocket: none qualifies there.
        World empty = Pocket();
        empty.State.Fronts.Divisions.Remove(empty.Troops);
        Assert.True(empty.Sim.Invasions.HarbourSite(empty.Group).Cell != empty.Cell, "no troops cut off there: not that coast");
    }

    // ((A timer of 48 h before a new floating harbour) After one is ordered no other for 48 h, anywhere; the wait
    // ends after 48 h; a refunded one clears it; it is saved.
    public static void TheFortyEightHourWaitHolds()
    {
        World w = Pocket();
        var (_, other) = SecondPocket(w);
        Assert.True(w.Sim.Invasions.HarbourRefused(other) == null, "(the second pocket: free before any harbour)");
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "the first ordered");
        Assert.True(w.State.Fronts.HarbourWait.TryGetValue(w.Player, out DateTime until) && until == w.State.Now.AddHours(Invasions.HarbourWaitHours), "its wait begun");
        Assert.True(w.Sim.Invasions.HarbourRefused(other) == "Next supply harbour in 48 h: one every 48 h." && w.Sim.Missions.SupplyHarbour(other) != null,
                    w.Sim.Invasions.HarbourRefused(other));
        // Saved, and an older save has none.
        var header = new CampaignSave.Header { CampaignId = w.State.Definition.Id, CampaignName = w.State.Definition.name, Name = "wait" };
        string json = CampaignSave.Write(w.State, header);
        CampaignState loaded = CampaignSave.Read(json, w.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.Fronts.HarbourWait.TryGetValue(w.Player, out DateTime kept) && kept == until, $"saved ({refused})");
        string old = Regex.Replace(json, @",\s*""HarbourWait"":\s*\{[^}]*\}", "");
        Assert.True(old != json, "(the field gone, as in an older save)");
        CampaignState older = CampaignSave.Read(old, w.State.Definition, out _, out refused);
        Assert.True(older != null && older.Fronts.HarbourWait.Count == 0, $"an older save: no wait ({refused})");
        // 47 h on: still waiting; 48 h: free.
        w.State.Now = w.State.Now.AddHours(47);
        Assert.True(w.Sim.Invasions.HarbourRefused(other) == "Next supply harbour in 1 h: one every 48 h.", w.Sim.Invasions.HarbourRefused(other));
        w.State.Now = w.State.Now.AddHours(1);
        Assert.True(w.Sim.Invasions.HarbourRefused(other) == null && w.Sim.Missions.SupplyHarbour(other) == null, "48 h on: the next one ordered");
        // (The first, still not set up (no step run), broken off and refunded now: the second's wait stays.)
        DateTime second = w.State.Fronts.HarbourWait[w.Player];
        Assert.True(second == w.State.Now.AddHours(Invasions.HarbourWaitHours) && w.State.Fronts.Beachheads.Count(h => h.Harbour && !h.Established) == 2, "(two pending, the second's wait)");
        int points = w.State.PointsOf(w.Player);
        w.Sim.Missions.End(w.Group);
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.PointsOf(w.Player) == points + Invasions.HarbourPoints && w.State.Fronts.HarbourWait.TryGetValue(w.Player, out DateTime still) && still == second,
                    "the first refunded: the second's wait kept");
        // A refunded one clears the wait.
        World r = Pocket();
        var (_, other2) = SecondPocket(r);
        Assert.True(r.Sim.Missions.SupplyHarbour(r.Group) == null && r.Sim.Invasions.HarbourRefused(other2) != null, "(ordered: waiting)");
        r.Sim.Missions.End(r.Group);
        r.Sim.FrontOutcomes.Update();
        Assert.True(r.State.PointsOf(r.Player) == 1000 && r.Sim.Invasions.HarbourWaitLeft(r.Player) == 0 && r.Sim.Invasions.HarbourRefused(other2) == null,
                    "broken off and refunded: the wait cleared, the next free at once");
    }

    // ((Paid at the order, refunded if the unloading is broken off) Paid at the order; another order, the group in port, merged
    // away, driven off its coast while unloading, or its ships gone: refunded, each told once with its own reason.
    public static void ThePointsArePaidAtTheOrderAndRefundedOnBreakOff()
    {
        World w = Pocket();
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "ordered");
        Beachhead head = w.State.Fronts.Beachheads.Single();
        Assert.True(head.Harbour && !head.Established && head.HarbourGroupId == w.Group.Id && head.HarbourPaid == Invasions.HarbourPoints && head.CellId == w.Cell.Id, "its record");
        Assert.True(w.State.PointsOf(w.Player) == 1000 - Invasions.HarbourPoints, $"paid at the order: {w.State.PointsOf(w.Player)}");
        Assert.True(w.Group.Mission?.Kind == MissionKind.SupplyHarbour && w.Group.Mission.HoldSince == w.State.Now, "off its beach: unloading at once");
        Assert.True(w.Sim.Missions.Describe(w.Group).StartsWith("setting up a supply harbour ") && w.Sim.Missions.Describe(w.Group).Contains(", done "), w.Sim.Missions.Describe(w.Group));
        Assert.True(w.Sim.Missions.HarbourProgress(w.Group) == 0 && MissionNames.Of(w.Sim, w.Group) == "Supply harbour", "the card: its bar at 0, its name");
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null && w.State.PointsOf(w.Player) == 1000 - Invasions.HarbourPoints && w.State.Fronts.Beachheads.Count == 1, "not paid twice");
        Hours(w.Sim, 3);
        Assert.True(Math.Abs(w.Sim.Missions.HarbourProgress(w.Group).Value - 3 / Invasions.HarbourUnloadHours) < 1e-9, "3 h of 8 on its bar");
        OurBeachMark mark = OurBeachheads.Marks(w.Sim, w.Player).Single();
        Assert.True(mark.Label == "SUPPLY HARBOUR" && mark.State == OurBeachState.Unloading && mark.Box.StartsWith("Unloading until ") && mark.From == null && mark.Key == "b:" + w.Cell.Id,
                    $"unloading: {mark.Label} {mark.Box}");
        // Another order: Notice, refunded.
        w.Sim.Missions.End(w.Group);
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.Fronts.Beachheads.Count == 0 && w.State.PointsOf(w.Player) == 1000, $"broken off: gone, refunded ({w.State.PointsOf(w.Player)})");
        SideMessage told = w.State.Messages.Single(m => m.Text.Contains("is broken off"));
        Assert.True(told.Text.Contains("gave up its order") && told.Text.Contains($"Its {Invasions.HarbourPoints} points are refunded") && told.Level == MessageLevel.Notice, told.Text);
        Assert.True(OurBeachheads.Marks(w.Sim, w.Player).Count == 0, "no mark");
        // In port (CampaignState.Mover finds only groups at sea: the reason must still be the port).
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null && w.State.PointsOf(w.Player) == 800, "(again: the refund cleared the wait)");
        BaseDefinition port = w.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && w.State.OwnerOf(b.id) == w.Player);
        w.Group.PortId = port.id;
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.Fronts.Beachheads.Count == 0 && w.State.PointsOf(w.Player) == 1000 && LastBreakOff(w).Contains($"{w.Group.Name} is in port"), LastBreakOff(w));
        // Merged into another group (Orders.Regrouped): its own reason.
        Place(w.Sim, w.Group, w.Sea);
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "(again)");
        TaskForce other = w.State.TaskForces.First(t => t.SideId == w.Player && t != w.Group && t.Convoy == null);
        Invasions.Regrouped(w.State, w.Group, other);
        Assert.True(w.State.Fronts.Beachheads.Count == 0 && w.State.PointsOf(w.Player) == 1000 && LastBreakOff(w).Contains($"was merged into {other.Name}"), LastBreakOff(w));
        // Driven off its coast while unloading (a battle's instant retreat keeps its mission): refunded at the next step.
        Place(w.Sim, w.Group, w.Sea);
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "(again)");
        w.Group.Position = GeoPoint.Offset(w.Group.Position, 135, 30);
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.Fronts.Beachheads.Count == 0 && w.State.PointsOf(w.Player) == 1000 && LastBreakOff(w).Contains("driven off the coast"), LastBreakOff(w));
        // Its landing and replenishment ships gone: refunded (escorts alone never set it up).
        Place(w.Sim, w.Group, w.Sea);
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "(again)");
        w.Group.Ships.RemoveAll(w.Sim.Invasions.HarbourShip);
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.Fronts.Beachheads.Count == 0 && w.State.PointsOf(w.Player) == 1000 && LastBreakOff(w).Contains("no landing or replenishment ships left"), LastBreakOff(w));
    }

    // ((Until the land is lost) The land lost at the 8 h step itself: broken off, refunded, one message,
    // never set up; linked before it is set up: the same, no longer needed; no troops of ours left in the pocket at set-up: the same.
    public static void TheLandLostLinkedOrEmptiedBeforeItIsSetUpRefundsIt()
    {
        World w = Pocket();
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "ordered");
        w.State.Now = w.State.Now.AddHours(Invasions.HarbourUnloadHours);
        w.Sim.Fronts.HandOver(w.Cell, "red");
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.Fronts.Beachheads.Count == 0 && w.State.PointsOf(w.Player) == 1000, "lost at the 8 h step: gone, refunded");
        List<string> harbourLines = w.State.Messages.Where(m => m.Text.Contains("harbour")).Select(m => m.Text).ToList();
        Assert.True(harbourLines.Count(t => t.Contains("broken off") || t.Contains("has set up") || t.Contains("is lost")) == 1
                    && harbourLines.Any(t => t.Contains("is broken off: the land there is lost")), string.Join(" | ", harbourLines));
        // Linked before it is set up.
        World l = Pocket();
        Assert.True(l.Sim.Missions.SupplyHarbour(l.Group) == null, "ordered");
        Beachhead head = l.State.Fronts.Beachheads.Single();
        string linkId = l.Cell.Ports.Select(p => p.BaseId).FirstOrDefault(id => l.Sim.Fronts.PortCellOf(id) >= 0);
        Assert.True(linkId != null, "a port on the pocket's coast");
        LandCell walk = l.Sim.Fronts.Map.Cells[l.Sim.Fronts.PortCellOf(linkId)];
        if (l.Sim.Fronts.OwnerOf(walk) != l.Player)
            l.Sim.Fronts.HandOver(walk, l.Player);
        for (int guard = 0; guard < 40 && walk != l.Cell; guard++)
        {
            walk = walk.Neighbours.OrderBy(n => GeoPoint.DistanceNm(n.Centre, l.Cell.Centre)).First();
            if (l.Sim.Fronts.OwnerOf(walk) != l.Player)
                l.Sim.Fronts.HandOver(walk, l.Player);
        }
        l.State.BaseOwner[linkId] = l.Player;
        l.Sim.Fronts.ForgetPortValues();
        Assert.True(l.Sim.Fronts.BeachheadSupply(head).Linked, "(linked to a port of ours)");
        l.Sim.FrontOutcomes.Update();
        Assert.True(l.State.Fronts.Beachheads.Count == 0 && l.State.PointsOf(l.Player) == 1000 && LastBreakOff(l).Contains("no longer needed"), LastBreakOff(l));
        // No troops left in the pocket when its 8 h are done.
        World e = Pocket();
        Assert.True(e.Sim.Missions.SupplyHarbour(e.Group) == null, "ordered");
        Hours(e.Sim, 4);
        e.State.Fronts.Divisions.Remove(e.Troops);
        Hours(e.Sim, Invasions.HarbourUnloadHours - 4);
        Assert.True(e.State.Fronts.Beachheads.Count == 0 && e.State.PointsOf(e.Player) == 1000 && LastBreakOff(e).Contains("none of our troops is left there"), LastBreakOff(e));
    }

    // ((Works like an established beachhead's over-the-beach line from the nearest friendly port, until the land is lost) After
    // 8 h the pocket is supplied over the shore at BeachShare of the nearest port's lane, as a beachhead; it ends when the cell is lost.
    public static void ItSuppliesThePocketAfterEightHoursUntilTheLandIsLost()
    {
        World w = Pocket();
        LandFronts fronts = w.Sim.Fronts;
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "ordered");
        Beachhead head = w.State.Fronts.Beachheads.Single();
        Hours(w.Sim, Invasions.HarbourUnloadHours - 1);
        fronts.ForgetPortValues();
        Assert.True(!head.Established && fronts.SupplyAt(w.Cell, w.Player) == 0 && fronts.CutOff(w.Cell.Index, fronts.SideIndex(w.Player)), "7 h: nothing yet, cut off");
        Hours(w.Sim, 1);
        Assert.True(head.Established && head.HarbourPaid == 0 && w.Group.Mission == null, "8 h: set up, the group free");
        Assert.True(w.State.PointsOf(w.Player) == 1000 - Invasions.HarbourPoints, "kept paid");
        var (port, value) = fronts.BeachLine(head);
        Assert.True(port != null && value > 0 && Math.Abs(value - LandFronts.BeachShare * fronts.PortSupply(w.Player, port)) < 1e-9, $"75 % of {port?.name}'s lane: {value:P0}");
        Assert.True(Math.Abs(fronts.SupplyAt(w.Cell, w.Player) - Math.Min(1, value)) < 1e-9 && fronts.BeachheadSupply(head).OverTheBeach == port.id
                    && !fronts.CutOff(w.Cell.Index, fronts.SideIndex(w.Player)), $"supplied over the shore: {fronts.SupplyAt(w.Cell, w.Player):P0}");
        OurBeachMark mark = OurBeachheads.Marks(w.Sim, w.Player).Single();
        Console.WriteLine($"    {mark.Name}: {mark.Box} / {mark.Tip.Replace("\n", " / ")}");
        Assert.True(mark.Label == "SUPPLY HARBOUR" && mark.Box == $"From {port.name} · {value * 100:0} %" && mark.Tip.StartsWith("set up ") && mark.Tip.Contains("Stranded Division ashore")
                    && mark.Tip.EndsWith("Ends when the land is lost or a port links up."), mark.Tip);
        // Its row in Fronts: harbour words, out of the Beachheads figure, and the front's own row kept beside it.
        FrontsWindowData data = FrontsList.Build(w.Sim, w.Player, new List<(GeoPoint, double)>());
        FrontsEntry row = data.Rows.Single(r => r.Key == "b:" + w.Cell.Id);
        Console.WriteLine($"    {row.Name} / {row.Sub} / {row.OurSupply} / {row.OverBeach} / {row.LinkLine}");
        Assert.True(row.Name.StartsWith("Supply harbour ") && row.Sub.StartsWith("set up day ") && !row.OurSupply.Contains("beach") && !row.OverBeach.Contains("beach")
                    && !row.LinkLine.Contains("becomes part of") && row.Figures.Any(f => f.Key == "Set up") && row.Figures.All(f => f.Key != "Landed") && data.Beachheads == 0,
                    "harbour words in its row, out of the Beachheads figure");
        Assert.True(data.Rows.Any(r => !r.Beach && r.FrontId == fronts.FrontOf(w.Cell)), "the front's own row kept");
        // The land lost: it ends, nothing refunded.
        Hours(w.Sim, 5);
        Assert.True(w.State.Fronts.Beachheads.Contains(head), "kept while the land is ours");
        fronts.HandOver(w.Cell, "red");
        w.Sim.FrontOutcomes.Update();
        Assert.True(!w.State.Fronts.Beachheads.Contains(head) && w.State.Messages.Any(m => m.Text.Contains("supply harbour") && m.Text.Contains("is lost with the land there"))
                    && w.State.PointsOf(w.Player) == 1000 - Invasions.HarbourPoints, "the land lost: gone, told, not refunded");
    }

    // ((Troops too) No landing goes to a harbour not yet set up; once set up, a landing group with battalions lands
    // troops through it, said so; an empty landing group gets no promise.
    public static void TroopsLandThroughItOnlyOnceItIsSetUp()
    {
        World w = Pocket();
        Assert.True(w.Sim.Invasions.Battalions(w.Group) > 0, "(battalions aboard)");
        string none = w.Sim.Invasions.BeachRefused(w.Group, w.Cell, w.Cell.Centre);
        Assert.True(none?.EndsWith("is ours: a landing goes on an enemy coast, or to one of our beachheads or supply harbours.") == true, none);
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "ordered");
        string before = w.Sim.Invasions.BeachRefused(w.Group, w.Cell, w.Cell.Centre);
        Assert.True(before?.Contains("is not set up yet") == true, before);
        Hours(w.Sim, Invasions.HarbourUnloadHours);
        Assert.True(w.State.Fronts.Beachheads.Single().Established, "(set up)");
        Assert.True(w.Sim.Invasions.BeachRefused(w.Group, w.Cell, w.Cell.Centre) == null, "set up: troops may land through it");
        string preview = w.Sim.Invasions.BeachPreview(w.Group, w.Cell, true);
        Assert.True(preview.StartsWith("Land troops at our supply harbour ") && !preview.Contains("beachhead is established"), preview);
        int divisions = w.State.Fronts.Divisions.Count;
        Assert.True(w.Sim.Missions.LandBeach(w.Group, w.Cell, w.Cell.Centre) == null && MissionNames.Of(w.Sim, w.Group).StartsWith("Land troops at the supply harbour "), MissionNames.Of(w.Sim, w.Group));
        Assert.True(w.Group.Mission.HoldSince != null && w.Sim.Missions.Describe(w.Group).StartsWith("unloading at the supply harbour "), w.Sim.Missions.Describe(w.Group));
        Hours(w.Sim, Invasions.BeachUnloadHours);
        Assert.True(w.Sim.Invasions.Battalions(w.Group) == 0 && w.State.Fronts.Divisions.Count > divisions
                    && w.State.Messages.Any(m => m.Text.Contains("has unloaded at the supply harbour")), "its battalions ashore in the pocket, said so");
        string empty = w.Sim.Invasions.BeachRefused(w.Group, w.Cell, w.Cell.Centre);
        Assert.True(empty != null && empty.Contains("battalions"), empty);
    }

    // ((Save/load) A harbour mid-unloading round-trips, and a sim made from the loaded state finishes it; an older save (no harbour fields)
    // loads with its beachheads as landings.
    public static void AHarbourReloadedMidUnloadingFinishesAndAnOlderSaveLoads()
    {
        World w = Pocket();
        Assert.True(w.Sim.Missions.SupplyHarbour(w.Group) == null, "ordered");
        Hours(w.Sim, 3);
        var header = new CampaignSave.Header { CampaignId = w.State.Definition.Id, CampaignName = w.State.Definition.name, Name = "harbour" };
        string json = CampaignSave.Write(w.State, header);
        CampaignState loaded = CampaignSave.Read(json, w.State.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        Beachhead again = loaded.Fronts.Beachheads.Single();
        Assert.True(again.Harbour && again.HarbourGroupId == w.Group.Id && again.HarbourPaid == Invasions.HarbourPoints && !again.Established && again.HoldOnly, "the harbour");
        TaskForce g = loaded.TaskForces.First(t => t.Id == w.Group.Id);
        Assert.True(g.Mission?.Kind == MissionKind.SupplyHarbour && g.Mission.CellId == w.Cell.Id && g.Mission.HoldSince == w.Group.Mission.HoldSince, "its unloading");
        var sim2 = new CampaignSim(loaded, w.Sim.Nav, w.Sim.Catalog);
        for (int i = 0; i < Invasions.HarbourUnloadHours - 3; i++)
        {
            loaded.Now = loaded.Now.AddHours(1);
            sim2.FrontOutcomes.Update();
        }
        Assert.True(again.Established && g.Mission == null && loaded.PointsOf(w.Player) == 1000 - Invasions.HarbourPoints, "finished after the reload");
        string old = Regex.Replace(json, @",\s*""Harbour"":\s*true,\s*""HarbourGroupId"":\s*\d+,\s*""HarbourPaid"":\s*\d+", "");
        Assert.True(old != json && !old.Contains("\"HarbourPaid\""), "(the fields gone, as in an older save)");
        CampaignState older = CampaignSave.Read(old, w.State.Definition, out _, out refused);
        Assert.True(older != null && older.Fronts.Beachheads.Single() is Beachhead b && !b.Harbour && b.HarbourGroupId == 0 && b.HarbourPaid == 0, $"an older save: a landing's record ({refused})");
    }

    // (Player only) No AI code gives the harbour mission; the order refuses any other side.
    public static void TheAiNeverUsesIt()
    {
        string ai = string.Join("\n", Directory.GetFiles(Path.Combine(Repo, "src", "Core", "AI"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.True(!ai.Contains("SupplyHarbour") && !ai.Contains("HarbourSite"), "no AI code orders a supply harbour");
        World w = Pocket();
        TaskForce red = w.State.TaskForces.First(t => t.SideId != w.Player && t.Convoy == null);
        Assert.True(w.Sim.Missions.SupplyHarbour(red) != null && w.State.Fronts.Beachheads.Count == 0, "refused for the enemy");
    }
}
