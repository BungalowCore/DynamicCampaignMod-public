using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework F2) The player's base commanders and his carrier task forces' air wings: standing CAP (a pair
// from 4 fighters, two with a known air threat, never more than half up, a lost station left alone), interceptions (two sightings closing),
// support for our groups at sea (cover, AEW, scouting and an ASW screen ahead), strikes by stance, the fog, the flights the player takes over,
// Call me for, notices, the enemy's AI apart, saves.
internal static class BaseCommandTests
{
    // The test world (no fog unless `fog`) with red's AI asleep and nothing of red's at sea or in the air.
    private static CampaignSim World(bool fog = false)
    {
        CampaignSim sim = fog ? TestWorld.NewSim(d => d.fogOfWar = true) : TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        return sim;
    }

    // A base's commander set to run it (Automatic) with `stance`.
    private static CommandNode Automate(CampaignSim sim, string baseId, Stance stance = Stance.Hold)
    {
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOfBase(baseId);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = stance;
        tree.Sync(sim.State);
        return node;
    }

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    private static List<AirMissionTask> Air(CampaignSim sim, AirMission mission) =>
        sim.State.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == mission).ToList() ?? new List<AirMissionTask>();

    private static string FromBase(CampaignSim sim, AirMissionTask t) => sim.State.Squadron(t.SquadronId)?.BaseId;

    // A red flight of `count` Su-15s up at `where`, holding (launched from Sokol, then put there).
    private static Flight Raid(CampaignSim sim, GeoPoint where, int count = 2, string callsign = "Raid 1")
    {
        Squadron regiment = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        sim.Air.Launch(sim.Air.Prepare(regiment, "wp_su-15", "AirToAir", count, callsign, launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight raid = sim.State.Flights.First(f => f.SideId == "red" && f.Name == callsign);
        raid.Position = where;
        raid.Route.Clear();
        // (Put there, not flown there: what the commanders tracked of it so far is forgotten.)
        sim.State.Command.Memory?.RaidSeen.Remove(raid.Id);
        sim.State.Command.Memory?.RaidClosing.Remove(raid.Id);
        return raid;
    }

    // The commanders take a look at the enemy's aircraft between their rounds (a sensor sweep on), the raid put at `at`.
    private static void Look(CampaignSim sim, Flight raid, GeoPoint at)
    {
        raid.Position = at;
        sim.State.Now = sim.State.Now.AddMinutes(Commander.ReactEveryMinutes);
        SideAiState ai = sim.State.Command.Memory ??= new SideAiState { SideId = "blue" };
        ai.NextPlan = sim.State.Now.AddHours(1);
        ai.NextReact = sim.State.Now;
        sim.AI.UpdateCommand();
    }

    // A pair from 4 fighters, two pairs with a known air threat, a pair for every 4 (never more than half up).
    public static void CapPairsByTheRule()
    {
        Assert.True(Commander.CapPairs(3, true) == 0 && Commander.CapPairs(4, false) == 1 && Commander.CapPairs(7, true) == 1, "3: none; 4: a pair; 7 under threat: still one");
        Assert.True(Commander.CapPairs(8, true) == 2 && Commander.CapPairs(12, false) == 1 && Commander.CapPairs(12, true) == 2, "8 under threat: two; 12 with none known: one");
    }

    // Kadena's commander keeps one pair of its F-15s up on a station towards the enemy (no air threat known within 300 nm); a second with a raid
    // known near; none of the player's alert lines or squadrons elsewhere touched.
    public static void BaseKeepsStandingCap()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        sim.AI.CommandNow();
        List<AirMissionTask> caps = Air(sim, AirMission.Cap).Where(t => t.Standing).ToList();
        Assert.True(caps.Count == 1 && caps[0].Count == 2 && FromBase(sim, caps[0]) == "kadena", $"one pair from Kadena: {string.Join(", ", caps.Select(c => c.Describe(sim.State)))}");
        Assert.True(GeoPoint.DistanceNm(caps[0].Point, At(sim, "kadena")) < Commander.CapForwardNm + 1, "its station near the field");
        Assert.True(sim.State.Command.Memory.Tasks.OfType<AirMissionTask>().All(t => FromBase(sim, t) == "kadena"), "only Kadena's aircraft");

        Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 250));
        sim.AI.CommandNow();
        caps = Air(sim, AirMission.Cap).Where(t => t.Standing).ToList();
        Assert.True(caps.Count == 2, $"two pairs with an air threat known within 300 nm: {caps.Count}");
        Assert.True(GeoPoint.DistanceNm(caps[0].Point, caps[1].Point) >= Commander.CapForwardNm / 2, "on two stations");
    }

    // Never more than half its fighters up: 6 ready under threat, one pair; 3 ready, none.
    public static void CapNeverMoreThanHalf()
    {
        CampaignSim sim = World();
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        foreach (Airframe a in wing.Airframes.Skip(6))
        {
            a.Status = AirframeStatus.Maintenance;
            a.Until = DateTime.MaxValue;
        }
        Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 250));
        Automate(sim, "kadena");
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cap).Count(t => t.Standing) == 1, $"6 fighters: one pair ({Air(sim, AirMission.Cap).Count})");

        CampaignSim few = World();
        foreach (Airframe a in few.State.Squadrons.First(s => s.Name == "18th TFW").Airframes.Skip(3))
        {
            a.Status = AirframeStatus.Maintenance;
            a.Until = DateTime.MaxValue;
        }
        Automate(few, "kadena");
        few.AI.CommandNow();
        Assert.True(Air(few, AirMission.Cap).Count == 0, "3 fighters: no standing patrol");
    }

    // (Stations pulled back 24-48 h after a loss, as the AI's are) A pair lost at its station: the next pair is pulled back over the
    // field for a while; one lost over the field too, none.
    public static void CapStationLeftAloneAfterALoss()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        sim.AI.CommandNow();
        AirMissionTask first = Air(sim, AirMission.Cap).Single();
        GeoPoint lost = first.Point;
        sim.State.Command.Memory.Tasks.Remove(first);
        sim.State.Command.Memory.CapLosses.Add(new CapLoss { At = lost, When = sim.State.Now, Aircraft = 2 });
        sim.AI.CommandNow();
        AirMissionTask next = Air(sim, AirMission.Cap).Single();
        Assert.True(GeoPoint.DistanceNm(next.Point, At(sim, "kadena")) < 1, "pulled back over the field");
        sim.State.Command.Memory.Tasks.Remove(next);
        sim.State.Command.Memory.CapLosses.Add(new CapLoss { At = next.Point, When = sim.State.Now, Aircraft = 2 });
        sim.AI.CommandNow();
        Assert.True(!Air(sim, AirMission.Cap).Any(), "lost there too: no standing patrol for a while");
        sim.State.Now = sim.State.Now.AddHours(Commander.CapLossMostHours + 1);
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cap).Count == 1, "back after 48 h");
    }

    // A raid closing on an automatic base within 250 nm, seen twice: fighters from that base at it; seen once, nothing (no strike's target to
    // know it by). ((1.0.5, B1: met in strength) As many as the raid has, 6, no longer MaxInterceptors (4): a raid
    // closing on a base is a raid on it, AlliedRaidTests.)
    public static void BaseInterceptsAfterTwoSightings()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        Flight raid = Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 230), count: 6);
        Look(sim, raid, GeoPoint.Offset(At(sim, "kadena"), 0, 230));
        Assert.True(!Air(sim, AirMission.Intercept).Any(), "not on a single sighting");
        Look(sim, raid, GeoPoint.Offset(At(sim, "kadena"), 0, 200));
        AirMissionTask intercept = Air(sim, AirMission.Intercept).SingleOrDefault(t => t.TargetId == raid.Id);
        Assert.True(intercept != null && FromBase(sim, intercept) == "kadena" && intercept.Count == 6, $"6 F-15s at the raid of 6 ({intercept?.Count})");
    }

    // (Support for our groups at sea) A raid closing on one of our groups at sea under the player's direct control, far from the
    // base: met from the base all the same.
    public static void BaseInterceptsRaidsOnOurGroups()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        TaskForce group = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "kadena"), 0, 300));
        Assert.True(!sim.State.Command.Automatic(group.Id), "(the group is the player's own)");
        Flight raid = Raid(sim, GeoPoint.Offset(group.Position, 90, 200));
        Look(sim, raid, GeoPoint.Offset(group.Position, 90, 200));
        Look(sim, raid, GeoPoint.Offset(group.Position, 90, 170));
        Assert.True(Air(sim, AirMission.Intercept).Any(t => t.TargetId == raid.Id), "intercepted over the group");
    }

    // A blue group put at sea at `at`, holding.
    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    // Fighter cover over a group of ours with an air threat known near it (2 fighters), at most once in 6 h a group.
    public static void BaseCoversOurGroupsUnderThreat()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        TaskForce group = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "kadena"), 45, 250));
        sim.AI.CommandNow();
        Assert.True(!Air(sim, AirMission.Cover).Any(t => t.TargetId == group.Id), "no cover with no air threat known");
        Raid(sim, GeoPoint.Offset(group.Position, 0, 300));
        sim.AI.CommandNow();
        AirMissionTask cover = Air(sim, AirMission.Cover).SingleOrDefault(t => t.TargetId == group.Id);
        Assert.True(cover != null && cover.Count == Commander.CoverFighters && FromBase(sim, cover) == "kadena", "a pair over it");
        sim.State.Command.Memory.Tasks.Remove(cover);
        sim.AI.CommandNow();
        Assert.True(!Air(sim, AirMission.Cover).Any(t => t.TargetId == group.Id), "not again within 6 h");
    }

    // (Allied aircraft fly no CAP over submarines: it would only reveal where they are) Over and
    // ahead of a group of submarines the bases fly nothing of their own, air threat or not: no fighters, no scout, no ASW screen. The cover he
    // asks for himself is still flown.
    public static void NothingOverASubmarineGroup()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        TaskForce boats = AtSea(sim, "SUBRON 15", GeoPoint.Offset(At(sim, "kadena"), 45, 150));
        Assert.True(boats.Ships.Count > 0 && boats.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)), "(a group of submarines)");
        Assert.True(sim.Orders.SetCourse(boats, GeoPoint.Offset(boats.Position, 45, 300), append: false) == null, "(on its way)");
        Raid(sim, GeoPoint.Offset(boats.Position, 0, 300));
        sim.AI.CommandNow();
        GeoPoint ahead = Commander.Ahead(boats, Commander.SupportScoutNm), screen = Commander.Ahead(boats, Commander.ScreenAheadNm);
        Assert.True(!Air(sim, AirMission.Cover).Any(t => t.TargetId == boats.Id), "no fighters or early warning over the boats");
        Assert.True(!Air(sim, AirMission.Search).Any(t => GeoPoint.DistanceNm(t.Point, ahead) < 1 || GeoPoint.DistanceNm(t.Point, screen) < 1), "no scout and no screen ahead of them");
        boats.AirCoverUntil = sim.State.Now.AddHours(12);
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cover).Any(t => t.TargetId == boats.Id), "the cover he asked for is flown");
    }

    // Atsugi's P-3Cs scout ahead of a group of ours on its way and screen it against submarines, each once in 12 h.
    public static void BaseScoutsAndScreensAhead()
    {
        CampaignSim sim = World();
        Automate(sim, "atsugi");
        TaskForce group = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "atsugi"), 150, 150));
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(group.Position, 180, 400), append: false) == null, "(on its way south)");
        sim.AI.CommandNow();
        List<AirMissionTask> searches = Air(sim, AirMission.Search);
        GeoPoint ahead = Commander.Ahead(group, Commander.SupportScoutNm), screen = Commander.Ahead(group, Commander.ScreenAheadNm);
        Assert.True(searches.Any(t => GeoPoint.DistanceNm(t.Point, ahead) < 1), $"a search ahead on its way ({searches.Count} searches)");
        Assert.True(searches.Any(t => GeoPoint.DistanceNm(t.Point, screen) < 1 && t.LoadoutName == "ASW"), "an ASW screen ahead of it");
        int flown = searches.Count;
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Search).Count == flown, "not again within 12 h");
    }

    // (Patrol aircraft on submarine datums) An enemy submarine known within reach: two patrol aircraft searching there.
    public static void BaseHuntsSubmarineDatums()
    {
        CampaignSim sim = World();
        Automate(sim, "atsugi");
        TaskForce boats = sim.State.TaskForces.First(t => t.Name == "Sovgavan Submarine Brigade");
        sim.Orders.Sortie(boats);
        boats.Position = GeoPoint.Offset(At(sim, "atsugi"), 120, 200);
        boats.Route.Clear();
        boats.LeavingPortUntil = default;
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Search).Any(t => GeoPoint.DistanceNm(t.Point, boats.Position) < 1 && t.Count == 2 && t.LoadoutName == "ASW"), "two P-3Cs on the datum");
    }

    // Under the fog: an enemy flight the side hasn't seen is no raid to its commanders, an enemy group it hasn't seen no target. ((1.0.5, A1:
    // the allied commanders plan on the truth, flights included) That is now the rule switched off (CampaignState.
    // AlliesBlind): AllyMeetsAnUnseenRaid for it on.)
    public static void FogKeepsCommandersBlind()
    {
        CampaignSim sim = World(fog: true);
        sim.State.AlliesBlind = true;
        Automate(sim, "kadena", Stance.Attack);
        Flight raid = Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 230));
        sim.State.IntelOf("blue").Contacts.Clear();
        Look(sim, raid, GeoPoint.Offset(At(sim, "kadena"), 0, 230));
        sim.State.IntelOf("blue").Contacts.Clear();
        Look(sim, raid, GeoPoint.Offset(At(sim, "kadena"), 0, 200));
        Assert.True(!Air(sim, AirMission.Intercept).Any() && !Air(sim, AirMission.Cover).Any(), "nothing at what it hasn't seen");
        Assert.True(Air(sim, AirMission.Cap).Count(t => t.Standing) <= 1, "one pair: no threat known");
    }

    // ((1.0.5, A1: the allied commanders plan on the truth, flights included) The same raid unseen, the rule on: its
    // commander meets it as it closes, his side's contacts untouched.
    public static void AllyMeetsAnUnseenRaid()
    {
        CampaignSim sim = World(fog: true);
        Automate(sim, "kadena", Stance.Attack);
        Flight raid = Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 230));
        sim.State.IntelOf("blue").Contacts.Clear();
        Look(sim, raid, GeoPoint.Offset(At(sim, "kadena"), 0, 230));
        sim.State.IntelOf("blue").Contacts.Clear();
        Look(sim, raid, GeoPoint.Offset(At(sim, "kadena"), 0, 200));
        Assert.True(Air(sim, AirMission.Intercept).Any(t => t.TargetId == raid.Id), "met on the truth");
        // ((1.0.5, B1) Told, as an intelligence report: no number, no raid notice before it for a raid his side has not seen.)
        Assert.True(sim.State.Messages.Count(m => m.Text == "Kadena AB scrambles fighters on an intelligence report of a raid on Kadena AB.") == 1
                    && !sim.State.Messages.Any(m => m.Text.StartsWith("Raid inbound")), "one line, an intelligence report");
    }

    // A flight of the commander's given a mission by the player is his: its task dropped (the detach rule); his own alert lines and missions
    // at the base are left alone, its aircraft back under the commander once landed.
    public static void PlayerTakesOverAFlight()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        sim.AI.CommandNow();
        AirMissionTask cap = Air(sim, AirMission.Cap).Single();
        for (int i = 0; i < 6 && cap.MoverId == 0; i++)
            sim.Advance(sim.State.Now.AddMinutes(5));
        Flight flight = sim.State.Flights.FirstOrDefault(f => f.Id == cap.MoverId);
        Assert.True(flight != null && sim.State.Command.Flies(flight.Id), "the pair is up, the commander's");
        Assert.True(sim.State.Command.NodeOfFlight(sim.State, flight) == sim.State.Command.NodeOfBase("kadena"), "Kadena's commander's");
        Assert.True(!sim.State.Messages.Any(m => m.FlightReady && m.Text.Contains(flight.Name)), "no 'holding for orders' toast");
        Assert.True(sim.State.Command.Detach(sim.State, flight.Id) && !sim.State.Command.Flies(flight.Id), "an order of his: his flight now");
    }

    // (Call me for covers its strikes and interceptions, as a task force's does) A contact of a commander's flights alone is the commanders'; its
    // base's Call me for decides.
    public static void CommanderFlightsCallAsTheirBase()
    {
        CampaignSim sim = World();
        CommandNode node = Automate(sim, "kadena");
        sim.AI.CommandNow();
        AirMissionTask cap = Air(sim, AirMission.Cap).Single();
        for (int i = 0; i < 6 && cap.MoverId == 0; i++)
            sim.Advance(sim.State.Now.AddMinutes(5));
        Flight flight = sim.State.Flights.First(f => f.Id == cap.MoverId);
        Flight raid = Raid(sim, flight.Position);
        var engagement = new Engagement { Id = 9101, Point = flight.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        engagement.Contacts.Add(flight);
        engagement.Contacts.Add(raid);
        Assert.True(CommandBattles.Commanders(sim.State, engagement), "the commanders' contact");
        node.Steering.CallMe = CallMe.Every;
        Assert.True(CommandBattles.Call(sim.State, engagement) == CallMe.Every, "its base's Call me for");
        node.Steering.CallMe = CallMe.None;
        Assert.True(CommandBattles.Call(sim.State, engagement) == CallMe.None, "none");
    }

    // ((When is Leave to commander offered?) What the Guide's contact screen entry now says of flights: one
    // flight the player launched himself in the contact and it is not offered, a delegated base's commander's flight beside it or not; the
    // same flight only near, not in the contact, decides nothing; and a commander's flight given an order of his is his from then on.
    public static void AFlightOfHisOwnInTheContactTakesLeaveToCommanderAway()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        sim.AI.CommandNow();
        AirMissionTask cap = Air(sim, AirMission.Cap).Single();
        for (int i = 0; i < 6 && cap.MoverId == 0; i++)
            sim.Advance(sim.State.Now.AddMinutes(5));
        Flight flight = sim.State.Flights.First(f => f.Id == cap.MoverId);
        Flight raid = Raid(sim, flight.Position);
        var engagement = new Engagement { Id = 9102, Point = flight.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        engagement.Contacts.Add(flight);
        engagement.Contacts.Add(raid);
        Assert.True(CommandBattles.Commanders(sim.State, engagement), "(the commander's flight alone: offered)");
        var own = new Flight { Id = sim.State.NextId(), Name = "Viper 1", SideId = "blue", UnitIni = flight.UnitIni, SquadronId = flight.SquadronId, Position = flight.Position };
        sim.State.Flights.Add(own);
        Assert.True(!sim.State.Command.Flies(own.Id) && CommandBattles.Commanders(sim.State, engagement), "his own flight near, not in the contact: still offered");
        engagement.Contacts.Add(own);
        Assert.True(!CommandBattles.Commanders(sim.State, engagement), "a flight he launched himself in the contact: not offered");
        engagement.Contacts.Remove(own);
        Assert.True(sim.State.Command.Detach(sim.State, flight.Id) && !CommandBattles.Commanders(sim.State, engagement), "the commander's flight given an order of his: his, not offered");
    }

    // (A base tells its superior when out of a weapon or half its fighters lost) Told once each, as a notice (no stop).
    public static void BaseTellsWhenShortOrHalfLost()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena", Stance.Defend);
        sim.AI.CommandNow();
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.State.Command.Memory.Tasks.Clear();
        sim.State.PendingFlights.Clear();
        wing.Airframes.RemoveRange(0, 6);
        int told = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(sim.State.Messages.Skip(told).Count(m => m.Text.Contains("half its fighters")) == 1, "half lost: told");
        sim.AI.CommandNow();
        Assert.True(sim.State.Messages.Skip(told).Count(m => m.Text.Contains("half its fighters")) == 1, "once");
        BaseStock stock = sim.State.StockOf("kadena");
        foreach (string key in stock.Ammo.Keys.ToList())
            stock.Ammo[key] = 0;
        sim.AI.CommandNow();
        Assert.True(sim.State.Messages.Skip(told).Any(m => m.Text.Contains("out of air-to-air weapons") && m.Level == MessageLevel.Notice && m.Stop == FastForwardStop.None),
                    "out of air-to-air weapons: a notice, no stop");
    }

    // --- The carriers' air wings --------------------------------------------------------------------------------------

    // CVBG Kitty Hawk at sea in the East China Sea on the deck catalogue, red asleep, its node Automatic with `stance`.
    private static (CampaignSim Sim, TaskForce Group, Hull Hawk, CommandNode Node) Carrier(Stance stance = Stance.Hold, bool fog = false)
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        CampaignDefinition campaign = TestWorld.Campaign;
        if (fog)
        {
            campaign = CampaignDefinition.Load(TestPaths.Fixture);
            campaign.fogOfWar = true;
        }
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        // (Red's aircraft all far off in Kamchatka: no air threat known near her unless a test puts one there.)
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "red"))
            squadron.BaseId = "yelizovo";
        TaskForce group = AtSea(sim, "CVBG Kitty Hawk", new GeoPoint(27.5, 125.0));
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(group.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = stance;
        tree.Sync(sim.State);
        return (sim, group, group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk"), node);
    }

    // (A carrier's air wing is run by its task force's commander with the same air logic) A pair of her Tomcats over her group off
    // her deck, up and flying it at once (no hold for orders); none from any field.
    public static void CarrierWingUnderItsTaskForceCommander()
    {
        var (sim, group, hawk, _) = Carrier();
        sim.AI.CommandNow();
        List<AirMissionTask> caps = Air(sim, AirMission.Cover).Where(t => t.Standing).ToList();
        Assert.True(caps.Count == 1 && caps[0].CarrierHullId == hawk.Id && caps[0].TargetId == group.Id && caps[0].Count == 2 && caps[0].UnitIni == "usn_f-14a",
                    $"a pair of Tomcats over her group: {string.Join(", ", caps.Select(c => c.Describe(sim.State)))}");
        for (int i = 0; i < 8 && caps[0].MoverId == 0; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(5));
        }
        Flight up = sim.State.Flights.FirstOrDefault(f => f.Id == caps[0].MoverId);
        Assert.True(up != null && up.CarrierHullId == hawk.Id && !up.HoldsOverCarrier, "up off her deck, flying its mission");
        Assert.True(sim.State.Command.NodeOfFlight(sim.State, up) == sim.State.Command.NodeOf(group.Id), "her task force's commander's flight");
        Assert.True(sim.State.Command.Memory.Tasks.OfType<AirMissionTask>().All(t => t.CarrierHullId == hawk.Id), "nothing from any field");
    }

    // Frunze Group, cut to its first two ships, at sea `nm` off the carrier on `bearing`.
    private static TaskForce Frunze(CampaignSim sim, TaskForce near, double nm, double bearing = 90)
    {
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(near.Position, bearing, nm));
        return frunze;
    }

    // Strikes by stance: Defend none; Hold at a group threatening ours; Attack also at one that threatens nothing of ours.
    public static void StrikesByStance()
    {
        var (calm, calmGroup, _, _) = Carrier(Stance.Defend);
        Frunze(calm, calmGroup, 200);
        calm.AI.CommandNow();
        Assert.True(!Air(calm, AirMission.Strike).Any(), "Defend: no strike");

        var (sim, group, hawk, _) = Carrier(Stance.Hold);
        TaskForce frunze = Frunze(sim, group, 200);
        sim.AI.CommandNow();
        AirMissionTask strike = Air(sim, AirMission.Strike).SingleOrDefault(t => t.TargetId == frunze.Id);
        Assert.True(strike != null && strike.CarrierHullId == hawk.Id && strike.UnitIni == "usn_a-7e" && strike.Count >= Commander.StrikeLeast,
                    $"Hold: a strike on the threat, sized ({strike?.Count}; {string.Join(", ", sim.State.Command.Memory.Tasks.Select(t => t.Describe(sim.State)))})");
        sim.State.Command.Memory.Tasks.RemoveAll(t => t is AirMissionTask { Mission: AirMission.Strike or AirMission.Escort });
        sim.AI.CommandNow();
        Assert.True(!Air(sim, AirMission.Strike).Any(), "not again within 24 h");

        var (far, farGroup, _, farNode) = Carrier(Stance.Hold);
        TaskForce away = Frunze(far, farGroup, 340);
        far.AI.CommandNow();
        Assert.True(!Air(far, AirMission.Strike).Any(), "Hold: no strike at a group threatening nothing of ours");
        farNode.Steering.Stance = Stance.Attack;
        far.AI.CommandNow();
        Assert.True(Air(far, AirMission.Strike).Any(t => t.TargetId == away.Id), "Attack: any group in reach");
    }

    // ((1.0.5, A3; rule 4: a timed air raid from bases and carriers in reach arrives with the contact if the existing air rules
    // allow it) A converge of his commanders closing on Frunze, 340 nm off the carrier on Hold (no threat to anything of ours): before its raid
    // is due, no strike; once due (AttackRaid's take-off for the contact), her commander flies it, on Hold too, and the converge's raid is
    // flown. On Defend never (the stance's own rule).
    public static void AConvergesRaidIsFlownWhenDue()
    {
        var (sim, group, hawk, node) = Carrier(Stance.Hold);
        TaskForce away = Frunze(sim, group, 340);
        SideAiState ai = sim.State.Command.Memory ??= new SideAiState { SideId = "blue" };
        var raid = new TimedAttack
        {
            Id = ++ai.Rhythm.AttacksMade, TaskForceId = away.Id, Sector = sim.State.Command.Root.Id, Raid = true, FormedAt = sim.State.Now,
            ContactDue = sim.State.Now.AddHours(3), RaidDue = sim.State.Now.AddHours(2),
        };
        ai.Rhythm.Attacks.Add(raid);
        sim.AI.CommandNow();
        Assert.True(!Air(sim, AirMission.Strike).Any() && raid.RaidFlown == default, "not due yet: no strike");
        raid.RaidDue = sim.State.Now;
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Strike).Any(t => t.TargetId == away.Id && t.CarrierHullId == hawk.Id) && raid.RaidFlown == sim.State.Now,
                    $"due: her strike at Frunze, the raid flown ({string.Join(", ", sim.State.Command.Memory.Tasks.Select(t => t.Describe(sim.State)))})");

        var (calm, calmGroup, _, _) = Carrier(Stance.Defend);
        TaskForce there = Frunze(calm, calmGroup, 340);
        SideAiState quiet = calm.State.Command.Memory ??= new SideAiState { SideId = "blue" };
        quiet.Rhythm.Attacks.Add(new TimedAttack { Id = 1, TaskForceId = there.Id, Sector = calm.State.Command.Root.Id, Raid = true, FormedAt = calm.State.Now, ContactDue = calm.State.Now.AddHours(1), RaidDue = calm.State.Now });
        calm.AI.CommandNow();
        Assert.True(!Air(calm, AirMission.Strike).Any(), "Defend: none");
    }

    // The AEW over its own group with an air threat known; none without.
    public static void CarrierAewWhenThreatened()
    {
        var (sim, group, hawk, _) = Carrier();
        sim.AI.CommandNow();
        Assert.True(!Air(sim, AirMission.Cover).Any(t => t.UnitIni == "usn_e-2c"), "no AEW with no threat known");
        // (An hour on: her deck's cycle free again.)
        for (int i = 0; i < 13; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(5));
        }
        Raid(sim, GeoPoint.Offset(group.Position, 0, 350));
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cover).Any(t => t.UnitIni == "usn_e-2c" && t.TargetId == group.Id && t.CarrierHullId == hawk.Id),
                    $"an E-2C over her group ({string.Join(", ", sim.State.Command.Memory.Tasks.Select(t => t.Describe(sim.State)))})");
    }

    // Under the fog an enemy group not seen is no target for her wing. ((1.0.5, A1: the allied commanders plan on the
    // truth; an air raid on a group at sea still needs a spotter or a contact) That is now the rule switched off
    // (CampaignState.AlliesBlind); on, her commander knows of it but strikes it only once a spotter holds it: a spotter first, no raid.)
    public static void CarrierStrikesNothingUnseen()
    {
        foreach (bool blind in new[] { true, false })
        {
            var (sim, group, _, _) = Carrier(Stance.Attack, fog: true);
            sim.State.AlliesBlind = blind;
            TaskForce frunze = Frunze(sim, group, 200);
            sim.State.IntelOf("blue").Contacts.Clear();
            sim.AI.CommandNow();
            if (blind)
                Assert.True(!Air(sim, AirMission.Strike).Any() && !Air(sim, AirMission.Spot).Any(), "blind: no strike nor spotter at an unseen group");
            else
                Assert.True(!Air(sim, AirMission.Strike).Any() && Air(sim, AirMission.Spot).Any(t => t.TargetId == frunze.Id),
                            $"on the truth: a spotter at it, no raid before it holds it ({string.Join(", ", sim.State.Command.Memory.Tasks.Select(t => t.Describe(sim.State)))})");
        }
    }

    // --- The enemy apart, saves ----------------------------------------------------------------------------------------

    // With the player's whole tree on Automatic, red's AI keeps its own memory and tasks: nothing of the player's commanders in it, no AI
    // side made for blue, and the commanders' tasks fly blue's aircraft only.
    public static void EnemyAiApartWithAFullyAutomaticTree()
    {
        CampaignSim sim = TestWorld.NewSim();
        CommandTree tree = sim.State.Command;
        tree.Set(tree.Root, Automation.Automatic);
        tree.Sync(sim.State);
        for (int i = 0; i < 12; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(!sim.State.AiSides.ContainsKey("blue"), "no AI side for blue");
        Assert.True(sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().All(t => t.CarrierHullId == 0 && sim.State.Squadron(t.SquadronId)?.SideId != "blue"), "red's air tasks red's");
        Assert.True(tree.Memory.Tasks.OfType<AirMissionTask>().Any(), "blue's commanders flew");
        Assert.True(tree.Memory.Tasks.OfType<AirMissionTask>().All(t => t.CarrierHullId != 0 || sim.State.Squadron(t.SquadronId)?.SideId == "blue"), "blue's aircraft only");
    }

    // A save with the commanders' air missions, the notices' marks and the air looks reads back the same, and saves again the same.
    public static void SaveRoundTripWithAirCommand()
    {
        CampaignSim sim = World();
        CommandNode node = Automate(sim, "atsugi", Stance.Attack);
        TaskForce group = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "atsugi"), 150, 150));
        sim.Orders.SetCourse(group, GeoPoint.Offset(group.Position, 180, 400), append: false);
        sim.AI.CommandNow();
        node.OutTold.Add("anti-ship");
        node.FightersLost = 6;
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F2", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"read ({refused})");
        CommandNode back = loaded.Command.NodeOfBase("atsugi");
        Assert.True(loaded.Command.Automatic(back) && back.OutTold.SequenceEqual(new[] { "anti-ship" }) && back.FightersLost == 6, "the node's marks");
        Assert.True(loaded.Command.Memory.AirLooks.Count == sim.State.Command.Memory.AirLooks.Count && loaded.Command.Memory.AirLooks.Count > 0, "the air looks");
        Assert.True(loaded.Command.Memory.Tasks.OfType<AirMissionTask>().Count() == sim.State.Command.Memory.Tasks.OfType<AirMissionTask>().Count(), "the air missions");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // --- F2a follow-ups -----------------------------------------------------------------------------------------------

    // A base taken back mid-mission: its commander's mission still arming stood down (aircraft ready again), one not yet armed (an escort
    // waiting for its strike) dropped; its pair already up recalled ((1.0.3, A2) it flew its mission out before).
    public static void BaseTakenBackMidMission()
    {
        CampaignSim sim = World();
        CommandNode node = Automate(sim, "kadena");
        sim.AI.CommandNow();
        AirMissionTask cap = Air(sim, AirMission.Cap).Single();
        for (int i = 0; i < 6 && cap.MoverId == 0; i++)
            sim.Advance(sim.State.Now.AddMinutes(5));
        Assert.True(cap.MoverId != 0, "(the pair is up)");
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        var arming = new AirMissionTask { Mission = AirMission.Cap, SquadronId = wing.Id, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Callsign = "Test 1", Count = 2, Point = At(sim, "kadena") };
        var waiting = new AirMissionTask { Mission = AirMission.Escort, SquadronId = wing.Id, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Callsign = "Test 2", Count = 2, TargetId = 99999 };
        sim.State.Command.Memory.Tasks.Add(arming);
        sim.State.Command.Memory.NextPlan = DateTime.MaxValue;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(arming.Launched && sim.State.PendingFlights.Any(p => p.Id == arming.PendingId), "(one arming)");
        sim.State.Command.Memory.Tasks.Add(waiting);
        int ready = wing.Airframes.Count(a => a.Status == AirframeStatus.Ready);
        sim.State.Command.Set(node, Automation.Manual);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.Command.Memory.Tasks.Contains(arming) && !sim.State.PendingFlights.Any(p => p.Id == arming.PendingId), "the arming one stood down");
        Assert.True(wing.Airframes.Count(a => a.Status == AirframeStatus.Ready) == ready + 2, "its aircraft ready again");
        Assert.True(!sim.State.Command.Memory.Tasks.Contains(waiting), "the waiting escort dropped");
        // ((1.0.3, A2: recalled) The pair up no longer flies its mission out: it breaks off and flies home at once,
        // told in one line with the one stood down while arming.)
        Flight pair = sim.State.Flights.FirstOrDefault(f => f.Id == cap.MoverId);
        Assert.True(!sim.State.Command.Memory.Tasks.Contains(cap) && (pair == null || pair.Returning && pair.ReturnReason == Commander.RecalledReason),
                    $"the pair up recalled: {(pair == null ? "landed" : $"returning {pair.Returning}, {pair.ReturnReason}")}");
        string line = Commander.RecalledLine(sim.State.Definition.Base("kadena").name, 2);
        Assert.True(sim.State.Messages.Count(m => m.Text == line) == 1, $"one line \"{line}\": {string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains("recalled")).Select(m => m.Text))}");
        for (int i = 0; i < 12; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(!sim.State.PendingFlights.Any(p => p.Commanded), "nothing armed for a commander since");
        // ((1.0.3, A2) Told exactly once: no line again at the later steps.)
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("of its commander's flights recalled")) == 1,
                    $"one recall line in all: {string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains("recalled")).Select(m => m.Text))}");
    }

    // ((1.0.3, A2) A base taken back recalls its commander's flights only: his own flight on a relieved CAP from the same field (its
    // Keep relieved station), and its alert line's aircraft armed, fly and stand on; the cover the recalled one flew is free for another at once.)
    public static void BaseTakenBackRecallsOnlyItsCommandersFlights()
    {
        CampaignSim sim = World();
        CommandNode node = Automate(sim, "kadena");
        // (Its commander plans nothing of its own here: the one flight below is its.)
        SideAiState memory = sim.State.Command.Memory ??= new SideAiState { SideId = "blue" };
        memory.NextPlan = memory.NextReact = DateTime.MaxValue;
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Launch(sim.Air.Prepare(wing, "usaf_f-15c", "AirToAir", 2, "Mine 1", launchWhenReady: true, out _));
        for (int i = 0; i < 12 && !sim.State.Flights.Any(f => f.Name == "Mine 1"); i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Flight mine = sim.State.Flights.Single(f => f.Name == "Mine 1");
        Assert.True(sim.Missions.Cap(mine, GeoPoint.Offset(At(sim, "kadena"), 90, 120), relieved: true) == null && sim.State.ReliefStations.Count == 1, "(his own relieved CAP)");
        AlertLine line = sim.Alerts.Add("kadena", "usaf_f-15c", "AirToAir", 2, out string refused);
        Assert.True(line != null, $"(an alert line: {refused})");
        sim.Advance(sim.State.Now.AddMinutes(10));
        int alerts = sim.Alerts.Pending(line).Count;
        // One of its commander's up, covering a group (its respite marked).
        sim.Air.Launch(sim.Air.Prepare(wing, "usaf_f-15c", "AirToAir", 2, "Theirs 1", launchWhenReady: true, out _));
        for (int i = 0; i < 12 && !sim.State.Flights.Any(f => f.Name == "Theirs 1"); i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        Flight theirs = sim.State.Flights.Single(f => f.Name == "Theirs 1");
        var cover = new AirMissionTask { Mission = AirMission.Cover, SquadronId = wing.Id, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Callsign = "Theirs 1",
                                         Count = 2, TargetId = 4242, MoverId = theirs.Id, Launched = true, Look = "scout:4242" };
        sim.State.Command.Memory.Tasks.Add(cover);
        sim.State.Command.Memory.Covered[4242] = sim.State.Now;
        sim.State.Command.Memory.AirLooks["scout:4242"] = sim.State.Now;
        sim.State.Command.Set(node, Automation.Manual);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(theirs.Returning && theirs.ReturnReason == Commander.RecalledReason, "the commander's flight recalled");
        Assert.True(!sim.State.Command.Memory.Covered.ContainsKey(4242) && !sim.State.Command.Memory.AirLooks.ContainsKey("scout:4242"), "its cover respite and look forgotten");
        Assert.True(sim.State.Flights.Contains(mine) && !mine.Returning && mine.Mission?.Kind == MissionKind.Cap && sim.State.ReliefStations.Count == 1,
                    $"his own relieved CAP flies on ({mine.Returning}, {mine.ReturnReason}, {mine.Mission?.Kind})");
        Assert.True(sim.State.AlertLines.Contains(line) && sim.Alerts.Pending(line).Count == alerts, "the alert line stands, its aircraft armed");
        Assert.True(sim.State.Messages.Count(m => m.Text == Commander.RecalledLine(sim.State.Definition.Base("kadena").name, 1)) == 1, "one line, one flight");
    }

    // The bombers at Andersen with an anti-ship loadout (2 "asm" each) and the stores for it.
    private static CampaignSim WithAntiShipBombers()
    {
        CampaignSim sim = World();
        Logistics.AddAircraftStores(sim.State.StockOf("andersen"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
        return sim;
    }

    private static LoadoutSpec[] AntiShipBombers(string unitIni) => unitIni.Contains("b-52")
        ? new[] { new LoadoutSpec { Name = "AntiShip", ReadyUpMinutes = 30, CoolDownMinutes = 180, RangeFactor = 1, Weapons = { ["asm"] = 2 }, FuelKg = 20000 } }
        : new LoadoutSpec[0];

    // (Anti-ship strikes assist a group in contact or threatened) Under Hold, Andersen strikes no enemy group out past 300 nm of
    // it; one threatening a group of ours far out (100 nm from it), it does.
    public static void BaseAssistsADistantGroup()
    {
        FixedCatalog.ExtraLoadouts = AntiShipBombers;
        try
        {
            CampaignSim sim = WithAntiShipBombers();
            Automate(sim, "andersen", Stance.Hold);
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(At(sim, "andersen"), 0, 350));
            sim.AI.CommandNow();
            Assert.True(!Air(sim, AirMission.Strike).Any(), "Hold: nothing threatened, no strike");
            AtSea(sim, "DESRON 15", GeoPoint.Offset(frunze.Position, 0, 100));
            sim.AI.CommandNow();
            AirMissionTask strike = Air(sim, AirMission.Strike).SingleOrDefault(t => t.TargetId == frunze.Id);
            Assert.True(strike != null && FromBase(sim, strike) == "andersen" && strike.UnitIni == "usaf_b-52g", "a strike assisting the group");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // Under Attack a threat to a group of ours goes before a nearer group that threatens nothing.
    public static void AttackStrikesTheThreatFirst()
    {
        FixedCatalog.ExtraLoadouts = AntiShipBombers;
        try
        {
            CampaignSim sim = WithAntiShipBombers();
            Automate(sim, "andersen", Stance.Attack);
            TaskForce near = AtSea(sim, "Minsk Group", GeoPoint.Offset(At(sim, "andersen"), 270, 320));
            TaskForce threat = AtSea(sim, "Frunze Group", GeoPoint.Offset(At(sim, "andersen"), 0, 370));
            AtSea(sim, "DESRON 15", GeoPoint.Offset(threat.Position, 0, 100));
            sim.AI.CommandNow();
            Assert.True(Air(sim, AirMission.Strike).Select(t => t.TargetId).SequenceEqual(new[] { threat.Id }), $"the threat first, not {near.Name}");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // (Attack strikes enemy bases) Chitose's bombers (the B-52s moved there, StrikeHeavy) strike Sokol under Attack, not under Hold.
    public static void BaseStrikesABaseUnderAttack()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim Bombers(Stance stance)
            {
                CampaignSim sim = World();
                Squadron bombers = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
                bombers.BaseId = "chitose";
                Logistics.AddAircraftStores(sim.State.StockOf("chitose"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
                Automate(sim, "chitose", stance);
                sim.AI.CommandNow();
                return sim;
            }
            CampaignSim hold = Bombers(Stance.Hold);
            Assert.True(!Air(hold, AirMission.StrikeBase).Any(), "Hold: no base strike");
            CampaignSim attack = Bombers(Stance.Attack);
            AirMissionTask strike = Air(attack, AirMission.StrikeBase).FirstOrDefault();
            Assert.True(strike != null && FromBase(attack, strike) == "chitose" && attack.State.Base(strike.BaseId)?.side == "red", $"Attack: a strike on an enemy base ({strike?.BaseId})");
            Assert.True(attack.State.Command.Memory.StruckBases.ContainsKey(strike.BaseId), "remembered for its respite");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // A commander's standing patrol shot down in a battle is remembered at its station by the battle's rewards (Battles.Rewards), as the side
    // AI's are: its next pair goes elsewhere.
    public static void RewardsRecordCommanderCapLosses()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        sim.AI.CommandNow();
        AirMissionTask cap = Air(sim, AirMission.Cap).Single();
        for (int i = 0; i < 6 && cap.MoverId == 0; i++)
            sim.Advance(sim.State.Now.AddMinutes(5));
        Flight flight = sim.State.Flights.First(f => f.Id == cap.MoverId);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9201, Point = flight.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now } };
        foreach (Airframe a in flight.Airframes)
            plan.Units.Add(new BattleUnit { Tag = $"f{a.Id}", SideId = "blue", Kind = BattleUnitKind.Aircraft, UnitIni = a.UnitIni, Flight = flight, Airframe = a });
        sim.Battles.Rewards(plan, plan.Units.Select(u => u.Tag).ToList());
        CapLoss loss = sim.State.Command.Memory.CapLosses.SingleOrDefault();
        Assert.True(loss != null && loss.Aircraft == flight.Airframes.Count && GeoPoint.DistanceNm(loss.At, cap.Point) < 0.01, "the loss at its station");
        Assert.True(sim.State.AiSides.Values.All(ai => ai.CapLosses.Count == 0), "in no AI side's memory");
    }

    // --- F2b: the reserve, the player's settings, Replan ---------------------------------------------------------------

    // Kadena's air-to-air missiles' class, and the floor its reserve keeps (25 % of its full stock, rounded up).
    private static (string Class, int Floor) AamFloor(CampaignSim sim)
    {
        string cls = SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { ["aam"] = 1 }).Keys.Single();
        int floor = (int)Math.Ceiling(BaseOrders.DefaultReserve * sim.State.TargetOf("kadena").AmmoOf(cls));
        return (cls, floor);
    }

    // (The commander never launches below the reserve) Kadena's missiles at the floor plus a pair's (8): its standing pair goes, then
    // nothing more of its commander's, a raid closing or not: the stock never under the floor.
    public static void ReserveNeverBreached()
    {
        CampaignSim sim = World();
        var (cls, floor) = AamFloor(sim);
        Assert.True(floor > 8, $"(a floor to keep: {floor})");
        BaseStock stock = sim.State.StockOf("kadena");
        stock.Ammo[cls] = floor + 8;
        Automate(sim, "kadena");
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cap).Count == 1 && stock.AmmoOf(cls) == floor, $"the pair it can arm above the reserve ({stock.AmmoOf(cls)})");
        Flight raid = Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 230));
        int least = stock.AmmoOf(cls);
        for (int i = 0; i < 12; i++)
        {
            raid.Position = GeoPoint.Offset(At(sim, "kadena"), 0, 230 - 10 * i);
            raid.Route.Clear();
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(5));
            least = Math.Min(least, stock.AmmoOf(cls));
        }
        Assert.True(least >= floor, $"never under the reserve: {least} < {floor}");
    }

    // (The player is told when a base can't do its work for low stocks, with a link to change the reserve) Kadena's missiles at
    // its reserve: a notice once, its base named for the link; a lower reserve lets it fly again.
    public static void LowStockNoticeOnce()
    {
        CampaignSim sim = World();
        var (cls, floor) = AamFloor(sim);
        sim.State.StockOf("kadena").Ammo[cls] = floor;
        Automate(sim, "kadena");
        int told = sim.State.Messages.Count;
        sim.AI.CommandNow();
        sim.AI.CommandNow();
        List<SideMessage> notices = sim.State.Messages.Skip(told).Where(m => m.Text.Contains("down to the reserve you keep")).ToList();
        Assert.True(notices.Count == 1 && notices[0].BaseId == "kadena" && notices[0].Level == MessageLevel.Notice && notices[0].Stop == FastForwardStop.None,
                    $"told once, as a notice opening Kadena ({notices.Count})");
        Assert.True(!Air(sim, AirMission.Cap).Any(), "no patrol below the reserve");
        Assert.True(BaseOrders.SetReserve(sim.State, "kadena", 0.1), "(the reserve lowered)");
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cap).Count == 1, "it flies again");
    }

    // An interception refused at its field when it arms (its stocks down to the reserve by then): the raid unmet again for the alert lines.
    public static void RefusedInterceptLeavesTheRaidToTheLines()
    {
        CampaignSim sim = World();
        Automate(sim, "kadena");
        var (cls, floor) = AamFloor(sim);
        Flight raid = Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 200));
        sim.State.StockOf("kadena").Ammo[cls] = floor;
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        SideAiState ai = sim.State.Command.Memory ??= new SideAiState { SideId = "blue" };
        ai.Tasks.Add(new AirMissionTask { Mission = AirMission.Intercept, SquadronId = wing.Id, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Callsign = "Test 1", Count = 2, TargetId = raid.Id });
        sim.State.AlertRaidsMet.Add(raid.Id);
        ai.NextPlan = ai.NextReact = DateTime.MaxValue;
        sim.AI.UpdateCommand();
        Assert.True(!Air(sim, AirMission.Intercept).Any() && !sim.State.AlertRaidsMet.Contains(raid.Id), "refused: the raid unmet again");
    }

    // (1.0.1 package 5: the AI launched from a base even in the short window it stood vacant) Kadena's commander relieved,
    // its new one not yet picked: no sortie planned from Kadena (no standing CAP); its new commander in post (the hour's pick), its pair up.
    public static void AVacantBaseFliesNothing()
    {
        CampaignSim sim = World();
        CommandNode node = Automate(sim, "kadena");
        Assert.True(Commanders.PersonOf(sim.State, node) != null && !Commanders.Vacant(sim.State, node), "(Kadena's commander in post)");
        Assert.True(Commanders.Relieve(sim.State, node) == null && Commanders.Vacant(sim.State, node), "relieved: vacant until the pick");
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cap).Count(t => t.Standing && FromBase(sim, t) == "kadena") == 0 && Commanders.Vacant(sim.State, node),
                    $"vacant: nothing from Kadena ({string.Join(", ", Air(sim, AirMission.Cap).Select(c => c.Describe(sim.State)))})");
        sim.State.Now = sim.State.Now.AddHours(Commanders.ReplaceHours);
        sim.State.Command.Sync(sim.State);
        Assert.True(!Commanders.Vacant(sim.State, node), "its new commander in post");
        sim.AI.CommandNow();
        Assert.True(Air(sim, AirMission.Cap).Count(t => t.Standing && FromBase(sim, t) == "kadena") == 1, "then its standing pair");
        // (The enemy's posts aren't this tree's: never vacant here.)
        Assert.True(!Commanders.Vacant(sim.State, sim.State.Command.Root), "the Theatre never vacant");
    }

    // (Settings the player sets himself stay his) A priority and a slider he set are kept on Automatic (locked) until handed back;
    // the others its commander sets by the threat (far in the rear, Andersen: Low, half asked; Kadena with a raid near: High, all asked).
    public static void PlayerSettingsLockedThenReleased()
    {
        CampaignSim sim = World();
        Automate(sim, "andersen");
        sim.AI.CommandNow();
        Assert.True(sim.State.PriorityOf("andersen") == SupplyPriority.Low && Math.Abs(sim.Flow.LimitsOf("andersen").Weapons - BaseOrders.RearShare) < 1e-9
                    && Math.Abs(sim.Flow.LimitsOf("andersen").Fuel - BaseOrders.RearShare) < 1e-9, $"the rear by threat: Low, half asked ({sim.State.PriorityOf("andersen")})");
        BaseOrders.PlayerSetsPriority(sim.State, sim.Flow, "andersen", SupplyPriority.High);
        Assert.True(BaseOrders.PlayerSetsLimits(sim.State, sim.Flow, "andersen", 0.8, sim.Flow.LimitsOf("andersen").Fuel) == null, "(weapons set by the player)");
        sim.AI.CommandNow();
        Assert.True(sim.State.PriorityOf("andersen") == SupplyPriority.High && Math.Abs(sim.Flow.LimitsOf("andersen").Weapons - 0.8) < 1e-9, "his priority and weapons kept");
        Assert.True(BaseOrders.Locked(sim.State, "andersen", BaseOrders.Priority) && BaseOrders.Locked(sim.State, "andersen", BaseOrders.Weapons)
                    && !BaseOrders.Locked(sim.State, "andersen", BaseOrders.Fuel), "locked: those two, not the fuel");
        Assert.True(BaseOrders.LockNote(sim.State, "andersen")?.StartsWith("Locked, set by you: weapons asked, supply priority") == true, $"shown locked: {BaseOrders.LockNote(sim.State, "andersen")}");
        Assert.True(Math.Abs(sim.Flow.LimitsOf("andersen").Fuel - 1) < 1e-9, "the fuel its commander's, by the priority now");
        BaseOrders.LetCommanderSet(sim.State, "andersen", BaseOrders.Priority);
        BaseOrders.LetCommanderSet(sim.State, "andersen", BaseOrders.Weapons);
        sim.AI.CommandNow();
        Assert.True(sim.State.PriorityOf("andersen") == SupplyPriority.Low && Math.Abs(sim.Flow.LimitsOf("andersen").Weapons - BaseOrders.RearShare) < 1e-9
                    && BaseOrders.LockNote(sim.State, "andersen") == null, "handed back: its commander's again");

        Automate(sim, "kadena");
        Raid(sim, GeoPoint.Offset(At(sim, "kadena"), 0, 200));
        sim.AI.CommandNow();
        Assert.True(sim.State.PriorityOf("kadena") == SupplyPriority.High && Math.Abs(sim.Flow.LimitsOf("kadena").Weapons - 1) < 1e-9, "threatened: High, all asked");

        CommandNode node = sim.State.Command.NodeOfBase("andersen");
        sim.State.Command.Set(node, Automation.Manual);
        sim.State.SupplyPriorities["andersen"] = SupplyPriority.Medium;
        sim.AI.CommandNow();
        Assert.True(sim.State.PriorityOf("andersen") == SupplyPriority.Medium, "direct control: left alone");
    }

    // (The player's missions and alert lines kept) Replan redoes its commander's standing patrol (called off, planned
    // again) and never touches the player's alert line nor his own flight's patrol from the base.
    public static void ReplanKeepsThePlayersMissions()
    {
        CampaignSim sim = World();
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        AlertLine line = sim.Alerts.Add("kadena", "usaf_f-15c", "AirToAir", 2, out string refused);
        Assert.True(line != null, refused);
        sim.Air.Launch(sim.Air.Prepare(wing, "usaf_f-15c", "AirToAir", 2, "Own 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight own = sim.State.Flights.First(f => f.Name == "Own 1");
        Assert.True(sim.Missions.Cap(own, GeoPoint.Offset(At(sim, "kadena"), 90, 40)) == null, "(his own patrol)");
        CommandNode node = Automate(sim, "kadena");
        sim.AI.CommandNow();
        AirMissionTask cap = Air(sim, AirMission.Cap).Single();
        int redone = sim.AI.Replan(node);
        AirMissionTask again = Air(sim, AirMission.Cap).SingleOrDefault();
        Assert.True(redone >= 1 && !sim.State.Command.Memory.Tasks.Contains(cap) && again != null, $"its patrol called off and planned again ({redone})");
        Assert.True(sim.State.AlertLines.Contains(line) && own.Mission?.Kind == MissionKind.Cap && !own.Returning && !sim.State.Command.Flies(own.Id), "his alert line and patrol kept");
    }

    // (F2b) Replan with a cover up over a threatened group of ours: called off and flown again over it in the same round
    // (its 6 h respite forgotten with it), the other commanders' rounds left at their time.
    public static void ReplanReflysCoverAtOnce()
    {
        CampaignSim sim = World();
        CommandNode node = Automate(sim, "kadena");
        TaskForce group = AtSea(sim, "DESRON 15", GeoPoint.Offset(At(sim, "kadena"), 45, 250));
        Raid(sim, GeoPoint.Offset(group.Position, 0, 300));
        sim.AI.CommandNow();
        AirMissionTask cover = Air(sim, AirMission.Cover).Single(t => t.TargetId == group.Id);
        for (int i = 0; i < 6 && cover.MoverId == 0; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(5));
        }
        Assert.True(cover.MoverId != 0, "(the cover is up)");
        DateTime nextPlan = sim.State.Command.Memory.NextPlan;
        sim.AI.Replan(node);
        AirMissionTask again = Air(sim, AirMission.Cover).SingleOrDefault(t => t.TargetId == group.Id);
        Assert.True(again != null && again != cover, "flown again over the group at once");
        Assert.True(sim.State.Command.Memory.NextPlan == nextPlan, "the other commanders' rounds kept their time");
    }

    // The reserve, the locks and a notice's base read back as saved.
    public static void SaveRoundTripWithReserveAndLocks()
    {
        CampaignSim sim = World();
        Automate(sim, "andersen");
        BaseOrders.SetReserve(sim.State, "andersen", 0.4);
        BaseOrders.PlayerSetsPriority(sim.State, sim.Flow, "andersen", SupplyPriority.High);
        sim.State.Tell("blue", "test", MessageKind.Air).BaseId = "andersen";
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F2b", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        CommandNode back = loaded.Command.NodeOfBase("andersen");
        Assert.True(Math.Abs(back.Reserve - 0.4) < 1e-9 && back.Locked.SequenceEqual(new[] { BaseOrders.Priority }), "the reserve and the lock");
        Assert.True(loaded.Feed.Any(m => m.BaseId == "andersen"), "the notice's base");
        Assert.True(loaded.Command.NodeOfBase("kadena").Reserve == BaseOrders.DefaultReserve, "the default elsewhere");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // A carrier flight's course never ends within 20 nm of her (that lands it aboard) nor of a field of ours (refused): moved out, accepted.
    public static void DeckClearKeepsCoursesClear()
    {
        var (sim, group, hawk, _) = Carrier(Stance.Defend);
        PendingFlight pending = sim.Deck.Prepare(hawk, "usn_f-14a", "AirToAir", 2, "Test 1", launchWhenReady: true, out string refused);
        Assert.True(pending != null, refused);
        for (int i = 0; i < 6 && !sim.State.Flights.Any(f => f.Name == "Test 1"); i++)
            sim.Advance(sim.State.Now.AddMinutes(5));
        Flight flight = sim.State.Flights.First(f => f.Name == "Test 1");
        var context = new AiContext { State = sim.State, Air = sim.Air, Orders = sim.Orders };
        GeoPoint over = AirMissionTask.DeckClear(context, flight, group.Position);
        Assert.True(GeoPoint.DistanceNm(over, group.Position) > AirOperations.SnapToFieldNm, "off her deck");
        GeoPoint field = At(sim, "kadena");
        GeoPoint clear = AirMissionTask.DeckClear(context, flight, GeoPoint.Offset(field, 90, 5));
        Assert.True(GeoPoint.DistanceNm(clear, field) > AirOperations.SnapToFieldNm, "off our field");
        Assert.True(sim.Orders.SetCourse(flight, clear, append: false, toField: false) == null && !flight.Returning, "a course it accepts, not home");
        Assert.True(AirMissionTask.DeckClear(context, flight, GeoPoint.Offset(group.Position, 90, 200)) is GeoPoint far && GeoPoint.DistanceNm(far, GeoPoint.Offset(group.Position, 90, 200)) < 0.01,
                    "a point clear of both as given");
    }
}
