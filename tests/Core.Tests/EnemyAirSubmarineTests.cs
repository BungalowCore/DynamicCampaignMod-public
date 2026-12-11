using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.25.0 after the carrier air test, item 2 (enemy aircraft do not create a contact with a submarine; only
// enemy aircraft are barred): the enemy's aircraft, any type and an ASW loadout too, never make a contact with the player's submarine groups
// (Battles.AirMeetsSubmarines); the player's ASW aircraft meet the enemy's as before. A submarine sailing in a surface group is in the
// contact its ships make. The AI no longer sends aircraft after the player's boats (Commander.Hunt, HuntLeads): they could never meet them.
internal static class EnemyAirSubmarineTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(30, 150);

    private static CampaignSim Start(string playerSide) =>
        new CampaignSim(StateFactory.Create(TestWorld.Campaign, new FixedCatalog(), new StartOptions { PlayerSideId = playerSide, Difficulty = Difficulty.Normal }),
            TestWorld.Nav, new FixedCatalog());

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static void AtSea(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
    }

    // A flight of two of a squadron's `unit` in `loadout`, up and holding at `at` (no task of the AI's: nothing passing by).
    private static Flight Up(CampaignSim sim, string squadron, string unit, string loadout, GeoPoint at)
    {
        Squadron s = sim.State.Squadrons.First(x => x.Name == squadron);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"{unit} {loadout}", SideId = s.SideId, Nation = s.SideId == "red" ? "Soviet" : "US", SquadronId = s.Id, UnitIni = unit, LoadoutName = loadout,
            Position = at, SpeedKnots = 300, FuelNm = 3000, MaxFuelNm = 3000,
        };
        foreach (Airframe a in s.Airframes.Where(a => a.UnitIni == unit && a.Status == AirframeStatus.Ready).Take(2))
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static string Names(Engagement e) => string.Join(", ", e?.Contacts.Select(m => m.Name) ?? new string[0]);

    // Playing blue: the red Tu-142 over SUBRON 15, with its ASW loadout or air-to-air, makes no contact, on a search (a scout, which
    // met our submarines before) or with no task; our P-3C with its ASW loadout still meets the red Kilos, and passes them air-to-air.
    public static void EnemyAircraftNeverMeetOurSubmarines()
    {
        foreach (string loadout in new[] { "ASW", "AirToAir" })
            foreach (bool search in new[] { false, true })
            {
                CampaignSim sim = Start("blue");
                sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
                TaskForce subron = Group(sim, "SUBRON 15");
                AtSea(sim, subron, OpenSea);
                Flight bear = Up(sim, "Bear Regiment", "wp_tu-142m", loadout, GeoPoint.Offset(OpenSea, 90, 5));
                Assert.True(bear.Airframes.Count == 2 && sim.Battles.AswLoadout(bear) == (loadout == "ASW"), $"(the Tu-142s, {loadout})");
                if (search)
                    sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Search, MoverId = bear.Id, Point = OpenSea });
                Engagement contact = sim.Battles.Detect();
                Assert.True(contact == null, $"Tu-142 ({loadout}{(search ? ", searching" : "")}) 5 nm over SUBRON 15: no contact ({Names(contact)})");
            }
        Assert.True(!Battles.AirMeetsSubmarines(Start("blue").State, "red", "blue") && Battles.AirMeetsSubmarines(Start("blue").State, "blue", "red"),
            "the rule: red's aircraft never meet blue's boats, blue's meet red's");

        foreach (string loadout in new[] { "ASW", "AirToAir" })
        {
            CampaignSim sim = Start("blue");
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            TaskForce kilos = Group(sim, "Sovgavan Submarine Brigade");
            AtSea(sim, kilos, OpenSea);
            Flight orion = Up(sim, "VP-40", "usn_p-3c", loadout, GeoPoint.Offset(OpenSea, 90, 5));
            Engagement contact = sim.Battles.Detect();
            bool met = contact != null && contact.Contacts.Contains(kilos) && contact.Contacts.Contains(orion);
            Assert.True(met == (loadout == "ASW"), $"our P-3C ({loadout}) over the Kilos: {(loadout == "ASW" ? "contact" : "none")} ({Names(contact)})");
        }
    }

    // A submarine sailing in a surface group of ours is in the contact its ships make: the red Tu-142 (ASW) meets DESRON 15 with a Los
    // Angeles in it, and the boat is in the battle's plan; SUBRON 15's other boat, a group of its own beside it, isn't drawn into the
    // contact by the aircraft, but is offered to it on the deployment screen (InReach) as any group of ours within its join range.
    public static void ASubmarineInASurfaceGroupIsInItsContact()
    {
        CampaignSim sim = Start("blue");
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce desron = Group(sim, "DESRON 15"), subron = Group(sim, "SUBRON 15");
        Hull boat = subron.Ships[0];
        subron.Ships.Remove(boat);
        desron.Ships.Add(boat);
        AtSea(sim, desron, OpenSea);
        AtSea(sim, subron, GeoPoint.Offset(OpenSea, 270, 10));
        Assert.True(!sim.Battles.IsSubmarineGroup(desron) && sim.Battles.IsSubmarineGroup(subron), "(DESRON 15 a surface group with a boat; SUBRON 15 a boat alone)");
        Flight bear = Up(sim, "Bear Regiment", "wp_tu-142m", "ASW", GeoPoint.Offset(OpenSea, 90, 5));

        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.Contacts.Contains(desron) && contact.Contacts.Contains(bear), $"the Tu-142 meets DESRON 15 ({Names(contact)})");
        Assert.True(!contact.Contacts.Contains(subron), $"SUBRON 15 isn't drawn in by the aircraft ({Names(contact)})");
        Assert.True(sim.Battles.InReach(contact, "blue").Contains(subron), "SUBRON 15 is offered to the battle");

        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        Assert.True(plan.Units.Any(u => u.TaskForce == desron && u.Kind == BattleUnitKind.Submarine),
            "the Los Angeles in DESRON 15 is in the battle: " + string.Join(", ", plan.Units.Where(u => u.TaskForce == desron).Select(u => $"{u.UnitIni} {u.Kind}")));
    }

    // Playing red (Red Tide's side): blue's P-3C (ASW) makes no contact with the red Kilos, the player's now; red's Tu-142 (ASW) meets
    // blue's SUBRON 15, the enemy's.
    public static void PlayingRedTheSidesFlip()
    {
        CampaignSim sim = Start("red");
        Assert.True(sim.State.IsPlayerSide("red"), "(red plays)");
        sim.AI.Memory("blue").NextPlan = sim.AI.Memory("blue").NextReact = DateTime.MaxValue;
        TaskForce kilos = Group(sim, "Sovgavan Submarine Brigade");
        AtSea(sim, kilos, OpenSea);
        Flight orion = Up(sim, "VP-40", "usn_p-3c", "ASW", GeoPoint.Offset(OpenSea, 90, 5));
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact == null, $"blue's P-3C over the player's Kilos: no contact ({Names(contact)})");

        CampaignSim other = Start("red");
        other.AI.Memory("blue").NextPlan = other.AI.Memory("blue").NextReact = DateTime.MaxValue;
        TaskForce subron = Group(other, "SUBRON 15");
        AtSea(other, subron, OpenSea);
        Flight bear = Up(other, "Bear Regiment", "wp_tu-142m", "ASW", GeoPoint.Offset(OpenSea, 90, 5));
        Engagement met = other.Battles.Detect();
        Assert.True(met != null && met.PlayerSideId == "red" && met.Contacts.Contains(subron) && met.Contacts.Contains(bear),
            $"the player's Tu-142 over blue's SUBRON 15: contact ({Names(met)})");
    }

    // The AI sends no aircraft after the player's boats, which they could never meet. SUBRON 15 seen 120 nm off Vladivostok, the
    // Tu-142s (ASW) moved to Knevichi beside it: plan after plan for 6 hours, no ASW search goes there (one went before, and another
    // each time it came home). And seen in the Yellow Sea, 150 nm off Qingdao: the North Sea Fleet's destroyers (ASW ships) go.
    public static void TheAiSendsNoAircraftAfterThePlayersSubmarines()
    {
        CampaignSim near = Start("blue");
        near.State.Squadrons.First(s => s.Name == "Bear Regiment").BaseId = "knevichi";
        Searched(near, GeoPoint.Offset(near.State.Position(near.State.Definition.Base("vladivostok")), 150, 120));

        CampaignSim sim = Start("blue");
        TaskForce subron = Searched(sim, GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("qingdao")), 120, 150));
        SideAiState red = sim.AI.Memory("red");
        Assert.True(red.Tasks.OfType<InterceptTask>().Any(t => t.TargetId == subron.Id && t.Why == "hunting a submarine")
                    || red.Tasks.OfType<LaneTask>().Any(l => l.Kind == LaneTask.Hunt && l.Lane == LaneTask.Hunt + ":" + subron.Id),
            "ASW ships sent after it: " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
    }

    // A stale contact on a player's boat no longer at sea (in port here: no mover; sunk or merged alike) is judged
    // by the sides: red's aircraft can't meet it, blue's could. Under the fog, red holding a fresh-looking contact on SUBRON 15 (in Guam)
    // 120 nm off Vladivostok, the Tu-142s at Knevichi: 6 plans send no air search there (one went before: no mover read "can meet").
    // ((Rework P1) Its plan knows the boat is in port (Knowledge.Truth): the stale contact isn't in its view at all, and still no search. With
    // its knowledge off, F7's override (CampaignState.EnemyBlind), the stale contact is, as before.)
    public static void AStaleContactOnAPlayersBoatDrawsNoAircraft()
    {
        foreach (bool blind in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            sim.State.EnemyBlind = blind;
            StaleContact(sim, blind);
        }
    }

    private static void StaleContact(CampaignSim sim, bool blind)
    {
        SideAiState red = sim.AI.Memory("red");
        sim.State.Squadrons.First(s => s.Name == "Bear Regiment").BaseId = "knevichi";
        TaskForce subron = Group(sim, "SUBRON 15");
        Assert.True(!subron.AtSea && sim.State.Mover(subron.Id) == null, "(SUBRON 15 in port: no mover)");
        Assert.True(!Battles.AirMeetsSubmarines(sim.State, "red", subron.Id) && Battles.AirMeetsSubmarines(sim.State, "blue", subron.Id),
            "a boat gone from the map: red's aircraft don't meet it, blue's would");
        GeoPoint at = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("vladivostok")), 150, 120);
        for (int hour = 0; hour < 6; hour++)
        {
            sim.State.IntelOf("red").Contacts[subron.Id] = new Contact { MoverId = subron.Id, Kind = ContactKind.Submarine, Position = at, LastSeen = sim.State.Now, Count = 2 };
            Assert.True(sim.AI.View("red").Enemies.Any(e => e.MoverId == subron.Id && e.Kind == ContactKind.Submarine) == blind,
                blind ? "(blind: red holds the stale contact)" : "(knowing: the boat in port, not in its view)");
            red.NextPlan = sim.State.Now;
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(!red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Search && GeoPoint.DistanceNm(t.Point, at) < 100),
                $"hour {hour}: no air search at the stale contact: " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(1));
        }
    }

    // SUBRON 15 held at `at` for 6 hours of red's plans, none of which sends an air search within 100 nm of it.
    private static TaskForce Searched(CampaignSim sim, GeoPoint at)
    {
        SideAiState red = sim.AI.Memory("red");
        TaskForce subron = Group(sim, "SUBRON 15");
        AtSea(sim, subron, at);
        for (int hour = 0; hour < 6; hour++)
        {
            subron.Position = at;
            subron.Route.Clear();
            red.NextPlan = sim.State.Now;
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(!red.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Search && GeoPoint.DistanceNm(t.Point, at) < 100),
                $"hour {hour}: no air search at SUBRON 15: " + string.Join("; ", red.Tasks.Select(t => t.Describe(sim.State))));
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(1));
        }
        return subron;
    }
}
