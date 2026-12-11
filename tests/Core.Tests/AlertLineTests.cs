using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.24: automatic intercept sorties) Alert lines: a field keeps N aircraft of a type armed and tops the line up as some
// leave; short of aircraft or stock it stays part filled and tells once; deleting a line gives the weapons and fuel back. With auto
// intercept on, the line launches its own armed aircraft at a raid on the field or closing on a group of ours near it, once a raid.
internal static class AlertLineTests
{
    private const string Fighter = "usaf_f-15c";

    private static CampaignSim NewSim(bool fog = false)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static GeoPoint Kadena(CampaignSim sim) => sim.State.Position(sim.State.Base("kadena"));

    private static void Minutes(CampaignSim sim, int minutes) => sim.Advance(sim.State.Now.AddMinutes(minutes));

    // A line of `count` F-15Cs at Kadena, armed (the 15 minutes passed).
    private static AlertLine ArmedLine(CampaignSim sim, int count = 4)
    {
        AlertLine line = sim.Alerts.Add("kadena", Fighter, "AirToAir", count, out string refused);
        Assert.True(line != null, $"line made: {refused}");
        Minutes(sim, 20);
        return line;
    }

    private static int Ammo(BaseStock stock) => stock.Ammo.Values.Sum();

    // An enemy raid flying at Kadena, `nm` east of it, as the AI's strike on a base is (Mission StrikeBase).
    private static Flight Raid(CampaignSim sim, double nm, bool strike = true)
    {
        var raid = new Flight
        {
            Id = sim.State.NextId(), Name = "Raid 1", SideId = "red", UnitIni = "wp_tu-22m2", LoadoutName = "AntiShip", SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
            Position = GeoPoint.Offset(Kadena(sim), 90, nm),
            Mission = strike ? new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "kadena", Point = Kadena(sim) } : null,
        };
        sim.State.Flights.Add(raid);
        return raid;
    }

    private static List<Flight> Sent(CampaignSim sim) => sim.State.Flights.Where(f => f.SideId == "blue" && f.UnitIni == Fighter).ToList();

    private static void Look(CampaignSim sim)
    {
        sim.State.NextAlertLook = DateTime.MinValue;
        sim.Alerts.Update();
    }

    // The field arms the line's aircraft, from its stocks and in the loadout's time; one armed flight holds them; as some launch, it arms
    // more to keep the line full.
    public static void ALineFillsAndRefills()
    {
        CampaignSim sim = NewSim();
        BaseStock stock = sim.State.StockOf("kadena");
        int ammo = Ammo(stock);
        double fuel = stock.JetFuelT;
        AlertLine line = sim.Alerts.Add("kadena", Fighter, "AirToAir", 4, out _);
        Assert.True(sim.Alerts.Held(line) == 4 && sim.Alerts.Armed(line) == 0, "4 arming, none armed yet");
        Assert.True(Ammo(stock) < ammo && stock.JetFuelT < fuel, "the weapons and the fuel come out of the stock");
        Assert.True(sim.State.PendingFlights.All(p => p.AlertLineId == line.Id && !p.LaunchWhenReady), "held flights, tagged with the line");
        int told = sim.State.Feed.Count;

        Minutes(sim, 20);
        Assert.True(sim.Alerts.Armed(line) == 4 && sim.Alerts.Pending(line).Count == 1, "armed, in one flight");


        // Two launch (the player's LAUNCH on part of it, a battle): the field arms two more.
        PendingFlight held = sim.Alerts.Pending(line).Single();
        PendingFlight part = sim.Air.Detach(held, 2, "Eagle 9");
        sim.Air.Launch(part);
        Assert.True(Sent(sim).Single().Airframes.Count == 2 && sim.Alerts.Held(line) == 2, "two left the line");
        int drawn = Ammo(stock);
        Minutes(sim, 1);
        Assert.True(sim.Alerts.Held(line) == 4 && Ammo(stock) < drawn, "two more armed, from the stock");
        Minutes(sim, 20);
        Assert.True(sim.Alerts.Armed(line) == 4 && sim.Alerts.Pending(line).Count == 1, "the line is full and in one flight again");

        // Set lower, the surplus stands down; set higher, the field arms more.
        sim.Alerts.SetCount(line, 3);
        Assert.True(sim.Alerts.Held(line) == 3 && sim.State.Squadrons.SelectMany(s => s.Airframes).Count(a => a.Status == AirframeStatus.Armed) == 3, "one stood down");
        sim.Alerts.SetCount(line, 99);
        Assert.True(line.Count == 12 && sim.Alerts.Held(line) == 10, $"capped by the type's aircraft there ({line.Count}); the 10 not airborne armed ({sim.Alerts.Held(line)})");
    }

    // Short of fuel the line stays part filled and says so once, until it is full again; short of aircraft too.
    public static void APartFilledLineTellsOnce()
    {
        CampaignSim sim = NewSim();
        BaseStock stock = sim.State.StockOf("kadena");
        stock.JetFuelT = 13;
        int told = sim.State.Feed.Count;
        AlertLine line = sim.Alerts.Add("kadena", Fighter, "AirToAir", 4, out _);
        Assert.True(sim.Alerts.Held(line) == 2, $"2 of 4: the fuel arms two ({sim.Alerts.Held(line)})");
        List<SideMessage> notices() => sim.State.Feed.Skip(told).Where(m => m.Text.Contains("alert line")).ToList();
        Assert.True(notices().Count == 1 && notices()[0].Text.Contains("has 2") && notices()[0].Text.Contains("aviation fuel"), "told once, with why");
        Minutes(sim, 30);
        Assert.True(notices().Count == 1, "not told again");

        stock.JetFuelT = 1000;
        Minutes(sim, 1);
        Assert.True(sim.Alerts.Held(line) == 4 && !line.ShortTold, "full once the fuel is back");
        stock.JetFuelT = 0;
        PendingFlight held = sim.Alerts.Pending(line).First();
        sim.Air.Launch(sim.Air.Detach(held, 1, "Eagle 9"));
        Minutes(sim, 1);
        Assert.True(sim.Alerts.Held(line) == 3 && notices().Count == 2, "short again: told again");

        // Short of aircraft: a field with 2 of the type.
        CampaignSim few = NewSim();
        Squadron eagles = few.State.Squadrons.First(s => s.Name == "18th TFW");
        foreach (Airframe a in eagles.Airframes.Skip(2).ToList())
            a.Status = AirframeStatus.Maintenance;
        int before = few.State.Feed.Count;
        AlertLine two = few.Alerts.Add("kadena", Fighter, "AirToAir", 4, out _);
        Assert.True(few.Alerts.Held(two) == 2 && few.State.Feed.Skip(before).Count(m => m.Text.Contains("no aircraft ready")) == 1, "2 of 4: no more aircraft ready, told");
    }

    // Deleting a line stands its armed aircraft down: weapons and fuel back, aircraft ready again.
    public static void DeletingALineStandsItDown()
    {
        CampaignSim sim = NewSim();
        BaseStock stock = sim.State.StockOf("kadena");
        int ammo = Ammo(stock);
        double fuel = stock.JetFuelT;
        AlertLine line = ArmedLine(sim);
        Assert.True(Ammo(stock) < ammo, "drawn");
        sim.Alerts.Remove(line);
        Assert.True(Ammo(stock) == ammo && Math.Abs(stock.JetFuelT - fuel) < 1e-6, "the stock is as it was");
        Assert.True(!sim.State.PendingFlights.Any() && sim.State.AlertLines.Count == 0, "no flight, no line");
        Assert.True(sim.State.Squadrons.SelectMany(s => s.Airframes).All(a => a.Status == AirframeStatus.Ready), "the aircraft are ready");
        Minutes(sim, 30);
        Assert.True(!sim.State.PendingFlights.Any(), "not armed again");
    }

    // ((Audit L60) The raids met (the base commanders mark them too) are forgotten once gone with no alert line as well; the live ones kept.)
    public static void RaidsMetAreForgottenWithNoLine()
    {
        CampaignSim sim = NewSim();
        Flight raid = Raid(sim, 200);
        sim.State.AlertRaidsMet.Add(raid.Id);
        sim.State.AlertRaidsMet.Add(987654);
        Assert.True(sim.State.AlertLines.Count == 0 && sim.State.AlertSorties.Count == 0, "(no line)");
        Look(sim);
        Assert.True(sim.State.AlertRaidsMet.Count == 1 && sim.State.AlertRaidsMet.Contains(raid.Id), "the gone one forgotten, the live one kept");
    }

    // Armed aircraft of a line are offered on the contact screen, as their own row.
    public static void ALinesAircraftAreOfferedInBattle()
    {
        CampaignSim sim = NewSim();
        AlertLine line = ArmedLine(sim);
        var contact = new Engagement { Id = 995, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        var offered = sim.Battles.ArmedInReach(contact, "blue");
        Assert.True(offered.Count == 1 && offered[0].Count == 4 && offered[0].Pending.AlertLineId == line.Id, "the line's 4 are offered");
    }

    // Auto intercept: off when made; only with the switch on; the line's armed aircraft alone, as many as it is set to send, once a raid;
    // the line arms more after; idle aircraft and a flight of the player's own READY stay.
    public static void AutoInterceptLaunchesTheLinesArmedAircraftOnce()
    {
        CampaignSim sim = NewSim();
        AlertLine line = ArmedLine(sim);
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        Assert.True(!line.AutoIntercept && line.SendPerRaid == 2, "off when made");
        // A READY flight of his own, armed and held.
        PendingFlight own = sim.Air.Prepare(eagles, Fighter, "AirToAir", 2, "Own 1", launchWhenReady: false, out _);
        Minutes(sim, 20);
        Flight raid = Raid(sim, 450);

        Look(sim);
        Assert.True(Sent(sim).Count == 0 && sim.State.AlertSorties.Count == 0, "switch off: nothing launched");

        line.AutoIntercept = true;
        Look(sim);
        Flight flight = Sent(sim).Single();
        Assert.True(flight.Airframes.Count == 2 && sim.State.AlertSorties.Single().TargetId == raid.Id, "2 launched at the raid");
        Assert.True(flight.Route.Count > 0 && GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, raid.Position) < 30, "and flying at it");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("launched at a raid on Kadena AB")), "told");
        Assert.True(own.Airframes.All(a => a.Status == AirframeStatus.Armed) && sim.State.PendingFlights.Contains(own), "his own READY flight is still armed");
        Assert.True(eagles.Airframes.Count(a => a.Status == AirframeStatus.Airborne) == 2, "no idle aircraft went");
        Assert.True(sim.Alerts.Held(line) == 2, "two armed left in the line");

        // The same raid isn't sent another; the line arms two more meanwhile.
        Look(sim);
        Look(sim);
        Assert.True(Sent(sim).Count == 1 && sim.State.AlertSorties.Count == 1, "once a raid");
        Minutes(sim, 20);
        Assert.True(sim.Alerts.Armed(line) == 4, "the line is full again");

        // Never more than it holds: send 9 at a second raid, 4 go.
        raid.Mission = null;
        raid.Returning = true;
        Flight second = Raid(sim, 400);
        line.SendPerRaid = 9;
        Look(sim);
        Assert.True(Sent(sim).Sum(f => f.Airframes.Count) == 2 + 4, "all 4 armed went, never below zero");
        Assert.True(own.Airframes.All(a => a.Status == AirframeStatus.Armed), "still his own flight's");
    }

    // ((Review AIR-9) A raid on a base of ours within 150 nm of the line's field is answered too, as the player is alerted to it;
    // one on a base farther off is not.)
    public static void AutoInterceptAnswersARaidOnTheFieldNextDoor()
    {
        CampaignSim sim = NewSim();
        AlertLine line = ArmedLine(sim);
        line.AutoIntercept = true;
        var kadena = sim.State.Base("kadena");
        var others = sim.State.Definition.bases
            .Where(b => b.id != "kadena" && sim.State.Definition.ColocatedAirfield(b)?.id != "kadena" && sim.State.Definition.ColocatedPort(kadena)?.id != b.id && sim.State.OwnerOf(b.id) == "blue")
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), Kadena(sim))).ToList();
        var near = others.First();
        var far = others.First(b => GeoPoint.DistanceNm(sim.State.Position(b), Kadena(sim)) > AlertLines.NeighbourNm + 50);
        Assert.True(GeoPoint.DistanceNm(sim.State.Position(near), Kadena(sim)) <= AlertLines.NeighbourNm, $"(premise: {near.name} within 150 nm)");
        Flight Aimed(DynamicCampaignMod.Core.Data.BaseDefinition b)
        {
            Flight raid = Raid(sim, 200);
            raid.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = b.id, Point = sim.State.Position(b) };
            return raid;
        }
        Flight toFar = Aimed(far);
        Look(sim);
        Assert.True(Sent(sim).Count == 0, $"a raid on {far.name}, {GeoPoint.DistanceNm(sim.State.Position(far), Kadena(sim)):0} nm off: not met");
        toFar.Mission = null;
        toFar.Returning = true;
        Flight toNear = Aimed(near);
        Look(sim);
        Assert.True(Sent(sim).Count == 1 && sim.State.AlertSorties.Single().TargetId == toNear.Id, $"a raid on {near.name}, {GeoPoint.DistanceNm(sim.State.Position(near), Kadena(sim)):0} nm off: met");
    }

    // A line with an anti-ship loadout isn't offered auto intercept (and does nothing with it set).
    public static void AutoInterceptIsForAirToAirLoadouts()
    {
        CampaignSim sim = NewSim(fog: false);
        Assert.True(sim.Alerts.AirToAir(Fighter, "AirToAir") && !sim.Alerts.AirToAir("wp_tu-22m2", "AntiShip"), "air-to-air only");
        Assert.True(sim.Alerts.Add("kadena", "wp_tu-22m2", "AntiShip", 2, out string refused) == null && refused.Contains("No wp_tu-22m2"), "(no such aircraft there)");
    }

    // Under the fog the line sees only what its side's contacts hold: no contact on the raid, no launch.
    public static void AutoInterceptNeedsAContactUnderTheFog()
    {
        CampaignSim sim = NewSim(fog: true);
        AlertLine line = ArmedLine(sim);
        line.AutoIntercept = true;
        Flight raid = Raid(sim, 450);
        sim.State.IntelOf("blue").Contacts.Remove(raid.Id);
        Look(sim);
        Assert.True(Sent(sim).Count == 0, "unseen: nothing");
        sim.State.IntelOf("blue").Contacts[raid.Id] = new Contact { MoverId = raid.Id, Kind = ContactKind.Air, Position = raid.Position, LastSeen = sim.State.Now, Count = 2 };
        Look(sim);
        Assert.True(Sent(sim).Single().Airframes.Count == 2, "seen: 2 launched");
    }

    // A raid within 150 nm of a group of ours at sea and closing on it, with the group in reach of the fighters there and back, calls the
    // line out; not one going away, nor beyond 150 nm, nor a group out of reach.
    public static void TheGroupTriggerKeepsToItsRules()
    {
        // (reach: 1,500 nm range x 0.8 / 2 = 600 nm out.)
        Assert.True(Group(groupNm: 300, raidFromGroup: 100, closing: true) == 2, "closing, near, in reach: launched");
        Assert.True(Group(groupNm: 300, raidFromGroup: 100, closing: false) == 0, "going away: not");
        Assert.True(Group(groupNm: 300, raidFromGroup: 200, closing: true) == 0, "beyond 150 nm of the group: not");
        Assert.True(Group(groupNm: 700, raidFromGroup: 100, closing: true) == 0, "the group beyond the fighters' reach: not");
    }

    // The group trigger is for raids: an AEW or a helicopter the side has identified, closing on a group, calls nobody out; one it
    // hasn't identified (under the fog) might be a raid and does.
    public static void TheGroupTriggerIgnoresIdentifiedNonRaids()
    {
        foreach (string unit in new[] { "usn_e-2c", "wp_ka-27" })
            Assert.True(Closing(unit, identified: true) == 0, $"{unit} identified: not a raid");
        Assert.True(Closing("usn_e-2c", identified: false) == 2, "the same, unidentified: possibly a raid");
        Assert.True(Closing("wp_tu-22m2", identified: true) == 2, "an identified bomber with anti-ship missiles: a raid");
    }

    // Aircraft launched when `unit` closes on a group 300 nm out, seen (under the fog) as identified or not.
    private static int Closing(string unit, bool identified)
    {
        CampaignSim sim = NewSim(fog: true);
        AlertLine line = ArmedLine(sim);
        line.AutoIntercept = true;
        var group = new TaskForce { Id = sim.State.NextId(), Name = "DESRON 15", SideId = "blue", Position = GeoPoint.Offset(Kadena(sim), 90, 300), SpeedKnots = 20 };
        sim.State.TaskForces.Add(group);
        Flight raid = Raid(sim, 400, strike: false);
        raid.UnitIni = unit;
        raid.LoadoutName = unit == "wp_tu-22m2" ? "AntiShip" : "AirToAir";
        foreach (double nm in new[] { 120.0, 100.0 })
        {
            raid.Position = GeoPoint.Offset(group.Position, 90, nm);
            sim.State.IntelOf("blue").Contacts[raid.Id] = new Contact { MoverId = raid.Id, Kind = ContactKind.Air, Position = raid.Position, LastSeen = sim.State.Now, Count = 2, Identified = identified };
            Look(sim);
            sim.State.Now = sim.State.Now.AddMinutes(5);
        }
        return Sent(sim).Sum(f => f.Airframes.Count);
    }

    // The airmen launched and the raid flown at: how many aircraft a raid near a group (not a strike on a field) called out.
    private static int Group(double groupNm, double raidFromGroup, bool closing)
    {
        CampaignSim sim = NewSim();
        AlertLine line = ArmedLine(sim);
        line.AutoIntercept = true;
        var group = new TaskForce { Id = sim.State.NextId(), Name = "DESRON 15", SideId = "blue", Position = GeoPoint.Offset(Kadena(sim), 90, groupNm), SpeedKnots = 20 };
        sim.State.TaskForces.Add(group);
        Flight raid = Raid(sim, groupNm + raidFromGroup, strike: false);
        // Two sightings, the second a few minutes on.
        double first = closing ? raidFromGroup + 20 : raidFromGroup - 20, second = raidFromGroup;
        raid.Position = GeoPoint.Offset(group.Position, 90, first);
        Look(sim);
        Assert.True(Sent(sim).Count == 0, "one sighting alone doesn't tell it is closing");
        sim.State.Now = sim.State.Now.AddMinutes(5);
        raid.Position = GeoPoint.Offset(group.Position, 90, second);
        Look(sim);
        if (Sent(sim).Count > 0)
            Assert.True(sim.State.Feed.Any(m => m.Text.Contains("launched at a raid on DESRON 15")), "told, with the group");
        return Sent(sim).Sum(f => f.Airframes.Count);
    }

    // The flights sent fly as the AI's interceptions do: after the raid's last sighting, then home.
    public static void TheSentFlightsLookAndGoHome()
    {
        CampaignSim sim = NewSim();
        AlertLine line = ArmedLine(sim);
        line.AutoIntercept = true;
        Flight raid = Raid(sim, 450);
        Look(sim);
        Flight flight = Sent(sim).Single();
        // The raid lost (gone from the sightings for over half an hour): the flight turns for home.
        sim.State.Flights.Remove(raid);
        Minutes(sim, 1);
        Assert.True(flight.Returning, "turned home");
        Minutes(sim, 1);
        Assert.True(sim.State.AlertSorties.Count == 0, "and no longer flown by the line");
    }

    // Lines, the flights they hold, the sorties and the raids met are saved; an older save without them loads with none.
    public static void AlertLinesAreSaved()
    {
        CampaignSim sim = NewSim();
        AlertLine line = ArmedLine(sim);
        line.AutoIntercept = true;
        line.SendPerRaid = 3;
        Flight raid = Raid(sim, 450);
        Look(sim);
        Assert.True(sim.State.AlertSorties.Count == 1 && sim.State.AlertRaidsMet.Contains(raid.Id), "(a sortie sent)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 10, 9), CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        AlertLine again = loaded.AlertLines.Single();
        Assert.True(again.Id == line.Id && again.BaseId == "kadena" && again.UnitIni == Fighter && again.LoadoutName == "AirToAir" && again.Count == 4
                    && again.AutoIntercept && again.SendPerRaid == 3, "the line, with its switch and its number");
        string tags = string.Join(";", loaded.PendingFlights.Select(p => p.AlertLineId + "/" + p.Airframes.Count));
        Assert.True(loaded.PendingFlights.Where(p => p.AlertLineId == line.Id).Sum(p => p.Airframes.Count) == 1, $"its armed flight is tagged ({tags}, line {line.Id}, held {sim.Alerts.Held(line)})");
        Assert.True(loaded.AlertSorties.Single().TargetId == raid.Id && loaded.AlertRaidsMet.Contains(raid.Id), "the sortie and the raid met");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        // The loaded campaign carries on: the line fills up, the same raid isn't sent more.
        var sim2 = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        sim2.Advance(loaded.Now.AddMinutes(1));
        sim2.Advance(loaded.Now.AddMinutes(20));
        Assert.True(sim2.Alerts.Armed(loaded.AlertLines.Single()) == 4, "the line is full again after the load");
        Assert.True(loaded.Flights.Count(f => f.SideId == "blue" && f.UnitIni == Fighter) == 1, "no second flight at the same raid");

        // An older save: none of it.
        Newtonsoft.Json.Linq.JObject root = Newtonsoft.Json.Linq.JObject.Parse(saved);
        var state = (Newtonsoft.Json.Linq.JObject)root["State"];
        foreach (string field in new[] { "AlertLines", "AlertSorties", "AlertRaidsMet", "AlertRaidSeen", "AlertRaidClosing", "NextAlertLook" })
            state.Remove(field);
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out refused);
        Assert.True(old != null && old.AlertLines.Count == 0 && old.AlertSorties.Count == 0 && old.AlertRaidsMet.Count == 0, $"an older save loads with no lines ({refused})");
        new CampaignSim(old, sim.Nav, sim.Catalog).Advance(old.Now.AddMinutes(5));
    }
}
