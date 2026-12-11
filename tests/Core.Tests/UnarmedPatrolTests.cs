using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Search flights too) A flight of the player's on Combat air patrol, Cover or Search with nothing
// aboard for an enemy task force (Battles.UnarmedPatrol: no anti-ship weapon left, as SortieNeeds counts one; against submarines no
// anti-submarine one) opens no contact of its own with it, in Detect only: an enemy flight still meets it, a contact made by our ships still
// chains it in, a flight on no patrol and an armed patrol make their contacts as before, and an ASW patrol still meets a submarine group.
internal static class UnarmedPatrolTests
{
    private static readonly GeoPoint At = new GeoPoint(25, 135);
    private const string Destroyers = "East Sea Fleet Destroyer Flotilla", Submarines = "East Sea Fleet Submarine Flotilla";

    // The fixture with no fog and the enemy's plan asleep, `enemy` at sea at At, every group of ours in port.
    private static CampaignSim World(string enemy = Destroyers)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.Definition.fogOfWar = false;
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        AtSea(sim, enemy, At);
        return sim;
    }

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint position)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        sim.Orders.Sortie(group);
        group.Position = position;
        group.Route.Clear();
        return group;
    }

    // A flight of ours `nm` east of At, on `kind` (null: no mission), in `loadout`.
    private static Flight Ours(CampaignSim sim, MissionKind? kind, string unitIni = "usaf_f-15c", string loadout = "AirToAir", double nm = 40)
    {
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Eagle 1", SideId = "blue", Nation = "US", SquadronId = eagles.Id, UnitIni = unitIni, LoadoutName = loadout,
            Position = GeoPoint.Offset(At, 90, nm), SpeedKnots = 450, FuelNm = 1500, MaxFuelNm = 1500,
        };
        flight.Airframes.Add(eagles.Airframes[0]);
        eagles.Airframes[0].Status = AirframeStatus.Airborne;
        if (kind is MissionKind k)
            flight.Mission = new GroupMission { Kind = k, Point = flight.Position, AreaNm = 20 };
        sim.State.Flights.Add(flight);
        return flight;
    }

    // An F-15C on CAP, Cover or Search with air-to-air missiles only, 40 nm from an enemy surface group: no contact; the same flight with
    // no mission (a course of its own): contact, as before.
    public static void AFighterPatrolMakesNoContactWithShips()
    {
        foreach (MissionKind kind in new[] { MissionKind.Cap, MissionKind.Cover, MissionKind.Search })
        {
            CampaignSim sim = World();
            Flight patrol = Ours(sim, kind);
            Assert.True(sim.Battles.UnarmedPatrol(patrol, sim.State.TaskForces.First(t => t.Name == Destroyers)), $"{kind}: nothing aboard for ships");
            Engagement contact = sim.Battles.Detect();
            Assert.True(contact == null, $"{kind} 40 nm from the destroyers: no contact ({contact?.Announcement})");
        }
        CampaignSim free = World();
        Flight own = Ours(free, null);
        Engagement met = free.Battles.Detect();
        Assert.True(met != null && met.Contacts.Contains(own), "no patrol mission: the contact as before");
    }

    // The same patrol carrying anti-ship missiles: contact; its missiles all fired: none.
    public static void AnArmedPatrolStillMakesContact()
    {
        FixedCatalog.ExtraLoadouts = unit => unit == "usaf_f-15c"
            ? new[] { new LoadoutSpec { Name = "AntiShip", ReadyUpMinutes = 30, CoolDownMinutes = 180, RangeFactor = 1, Weapons = { ["asm"] = 2 }, FuelKg = 20000 } }
            : null;
        try
        {
            CampaignSim sim = World();
            Flight armed = Ours(sim, MissionKind.Cap, loadout: "AntiShip");
            Engagement contact = sim.Battles.Detect();
            Assert.True(contact != null && contact.Contacts.Contains(armed), "anti-ship missiles aboard: contact");
            CampaignSim spent = World();
            Flight empty = Ours(spent, MissionKind.Cap, loadout: "AntiShip");
            empty.Weapons["asm"] = 0;
            Assert.True(spent.Battles.Detect() == null, "its missiles all fired: none");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // An enemy flight near the patrol still meets it; a contact our destroyers make with the enemy group chains the patrol in.
    public static void APatrolStillMeetsAircraftAndIsChainedIn()
    {
        CampaignSim sim = World();
        Flight patrol = Ours(sim, MissionKind.Cap);
        Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
        var red = new Flight
        {
            Id = sim.State.NextId(), Name = "Red 1", SideId = "red", Nation = "Soviet", SquadronId = badgers.Id, UnitIni = "wp_tu-16k", LoadoutName = "AirToAir",
            Position = GeoPoint.Offset(patrol.Position, 90, 20), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
        };
        red.Airframes.Add(badgers.Airframes[0]);
        badgers.Airframes[0].Status = AirframeStatus.Airborne;
        sim.State.Flights.Add(red);
        Engagement air = sim.Battles.Detect();
        Assert.True(air != null && air.Contacts.Contains(patrol) && air.Contacts.Contains(red), "an enemy flight 20 nm off: contact");

        CampaignSim chained = World();
        TaskForce desron = AtSea(chained, "DESRON 15", GeoPoint.Offset(At, 270, 80));
        Flight cap = Ours(chained, MissionKind.Cap);
        Engagement contact = chained.Battles.Detect();
        Assert.True(contact != null && contact.Contacts.Contains(desron) && contact.Contacts.Any(m => m.Name == Destroyers),
                    $"our destroyers 80 nm off: contact ({string.Join(", ", contact?.Contacts.Select(m => m.Name) ?? new string[0])})");
        Assert.True(contact.Contacts.Contains(cap), "the patrol chained into it");
    }

    // A P-3C searching in its ASW loadout: no contact of its own with a surface group, still one with a group of submarines; in an air-to-air
    // loadout none with either (submarines: MayMeetSubmarines, as before).
    public static void AnAswSearchStillMeetsSubmarines()
    {
        CampaignSim surface = World();
        Ours(surface, MissionKind.Search, unitIni: "usn_p-3c", loadout: "ASW", nm: 15);
        Assert.True(surface.Battles.Detect() == null, "torpedoes only, a surface group: none");
        CampaignSim boats = World(Submarines);
        Flight orion = Ours(boats, MissionKind.Search, unitIni: "usn_p-3c", loadout: "ASW", nm: 15);
        Engagement contact = boats.Battles.Detect();
        Assert.True(contact != null && contact.Contacts.Contains(orion), "torpedoes aboard, a submarine group: contact");
        CampaignSim fighters = World(Submarines);
        Ours(fighters, MissionKind.Search, unitIni: "usn_p-3c", loadout: "AirToAir", nm: 15);
        Assert.True(fighters.Battles.Detect() == null, "air-to-air only, a submarine group: none");
    }

    // Asked at every step while such a pair stays in range: written as plain loops, no LINQ (nothing allocated per step).
    public static void TheTestAllocatesNothing()
    {
        string source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Core", "Sim", "Battles.cs"));
        int start = source.IndexOf("internal bool UnarmedPatrol(Mover ours, Mover enemy)", StringComparison.Ordinal);
        Assert.True(start > 0, "(the rule found)");
        int end = source.IndexOf("internal string Hurts(", start, StringComparison.Ordinal);
        string body = source.Substring(start, end - start);
        foreach (string linq in new[] { ".Any(", ".All(", ".Where(", ".Select(", ".First", ".Count(", "=>", ".Loadout(", "Carries(", "AswClasses" })
            Assert.True(!body.Contains(linq), $"no {linq} in the rule");
        Assert.True(source.IndexOf("if (UnarmedPatrol(p, e))", StringComparison.Ordinal) > source.IndexOf("if (NothingToFight(p, e, d))", StringComparison.Ordinal)
                    && !source.Substring(source.IndexOf("private bool CanMeet(", StringComparison.Ordinal), 4000).Contains("UnarmedPatrol"), "in Detect beside NothingToFight, not in CanMeet");
    }
}
