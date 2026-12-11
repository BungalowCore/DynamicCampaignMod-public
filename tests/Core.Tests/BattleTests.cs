using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class BattleTests
{
    private static TaskForce TaskForce(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);
    private static Squadron Squadron(CampaignSim sim, string name) => sim.State.Squadrons.First(s => s.Name == name);

    // Mid Sea of Japan: open sea all round (over 100 nm from land).
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // In open sea, a player task force within 100 nm of an enemy one: contact, and the clock stops until the
    // player decides.
    public static void ContactWithin100NmStopsTheClock()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        TaskForce frunze = TaskForce(sim, "Frunze Group");
        frunze.Position = OpenSea;
        TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = GeoPoint.Offset(frunze.Position, 150, 120);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingEngagement == null, "no contact at 120 nm");

        flotilla.Position = GeoPoint.Offset(frunze.Position, 150, 90);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement contact = sim.State.PendingEngagement;
        Assert.True(contact != null && contact.Contacts.Contains(flotilla) && contact.Contacts.Contains(frunze), "contact at 90 nm");
        Assert.InRange(GeoPoint.DistanceNm(contact.Point, frunze.Position), 44, 46, "contact point halfway");

        var stopped = sim.State.Now;
        sim.Advance(stopped.AddHours(1));
        Assert.True(sim.State.Now == stopped, "clock stopped while the contact waits");
    }

    // Ships in port and aircraft on the ground make no contact.
    public static void ForcesInPortMakeNoContact()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce frunze = TaskForce(sim, "Frunze Group");
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;   // no orders: stays in Vladivostok
        TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = GeoPoint.Offset(frunze.Position, 150, 30);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingEngagement == null, "Frunze Group is in Vladivostok");
    }

    // A flight on its way home makes no contact; the same flight on a mission does.
    public static void ReturningAircraftMakeNoContact()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        TaskForce frunze = TaskForce(sim, "Frunze Group");
        frunze.Position = OpenSea;
        sim.Air.Launch(sim.Air.Prepare(Squadron(sim, "432nd TFW"), "usaf_f-4e", "AirToAir", 2, "Viper 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        sim.State.PendingEngagement = null;
        Flight vipers = sim.State.Flights.Single(f => f.SideId == "blue");
        sim.Air.ReturnToBase(vipers, "test");
        vipers.Position = GeoPoint.Offset(frunze.Position, 150, 60);
        Assert.True(sim.Battles.Detect() == null, "returning: no contact");
        vipers.Returning = false;
        vipers.Route.Clear();
        Assert.True(sim.Battles.Detect() != null, "on a mission: contact");
    }

    // A contact in open sea between Escort Flotilla 3 and Frunze Group, 90 nm apart; its id sets the avoid roll.
    private static (CampaignSim Sim, TaskForce Ours, TaskForce Theirs, Engagement Contact) ContactInOpenSea(int id)
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        TaskForce frunze = TaskForce(sim, "Frunze Group");
        frunze.Position = OpenSea;
        // ((Rework A) Holding there, its patrol dropped: at 6x it sailed off as fast as ours closed, the tests' 10 min steps 20 nm of its.)
        frunze.Route.Clear();
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == frunze.Id);
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        flotilla.Position = GeoPoint.Offset(frunze.Position, 150, 90);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement contact = sim.State.PendingEngagement;
        contact.Id = id;
        return (sim, flotilla, frunze, contact);
    }

    // Avoiding works: our group withdraws out of contact range and meets the enemy no more while it does; a new
    // order towards the enemy ends that, and closing in is a new contact (no sailing through).
    public static void AvoidedContactWithdrawsAndNobodyPassesThrough()
    {
        for (int id = 1; id <= MaxTries; id++)
        {
            var (sim, flotilla, frunze, contact) = ContactInOpenSea(id);
            if (!sim.Battles.Avoid(contact))
                continue;
            Assert.True(sim.State.PendingEngagement == null, "avoided");
            GeoPoint end = flotilla.Route[flotilla.Route.Count - 1].Point;
            Assert.True(GeoPoint.DistanceNm(end, frunze.Position) >= contact.Ranges.ContactNm + Battles.WithdrawBeyondNm - 5,
                $"withdraws out of contact range ({GeoPoint.DistanceNm(end, frunze.Position):0} nm off)");
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(sim.State.PendingEngagement == null, "no new contact while withdrawing");

            sim.Orders.SetCourse(flotilla, frunze.Position, append: false);
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(sim.State.PendingEngagement != null, "turning back on the enemy: contact again");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // Contacts rolled until one comes out as wanted (the roll is seeded by the contact's id).
    private const int MaxTries = 50;

    // After an avoided contact the same enemy doesn't come straight back: arrived where it withdrew to, our group
    // meets it again only once they are within the close range (40 nm in open sea); the enemy gives up the chase.
    public static void AvoidedEnemyDoesNotComeBackSoon()
    {
        for (int id = 1; id <= MaxTries; id++)
        {
            var (sim, flotilla, frunze, contact) = ContactInOpenSea(id);
            var chase = new DynamicCampaignMod.Core.AI.InterceptTask { Id = sim.State.NextId(), MoverId = frunze.Id, TargetId = flotilla.Id, Why = "test", Since = sim.State.Now };
            sim.AI.Memory("red").Tasks.Add(chase);
            if (!sim.Battles.Avoid(contact))
                continue;
            // Arrived; the enemy group 80 nm off (beyond the 110 nm that used to end it, then back in contact range).
            flotilla.Route.Clear();
            frunze.Position = GeoPoint.Offset(flotilla.Position, 0, 130);
            sim.Advance(sim.State.Now.AddMinutes(10));
            frunze.Position = GeoPoint.Offset(flotilla.Position, 0, 80);
            frunze.Route.Clear();
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(sim.State.PendingEngagement == null, "80 nm after avoiding: no new contact");
            Assert.True(chase.Homeward || !sim.AI.Memory("red").Tasks.Contains(chase), "the enemy gave up the chase");
            frunze.Position = GeoPoint.Offset(flotilla.Position, 0, 30);
            frunze.Route.Clear();
            // ((Rework A) A minute: homeward at 6x, in 10 it was beyond the close range before the look.)
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(sim.State.PendingEngagement != null, "30 nm, within the close range: contact");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // An enemy strike that was in the avoided contact, coming at ours, still makes contact at the usual range.
    public static void AvoidedEnemyComingBackMakesContact()
    {
        for (int id = 1; id <= MaxTries; id++)
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.Advance(sim.State.Now.AddHours(6));
            Squadron backfires = Squadron(sim, "Backfire Regiment");
            sim.Air.Launch(sim.Air.Prepare(backfires, "wp_tu-22m2", "AirToAir", 2, "Raid 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(20));
            Flight raid = sim.State.Flights.First(f => f.Name == "Raid 1");
            TaskForce frunze = TaskForce(sim, "Frunze Group"), flotilla = TaskForce(sim, "Escort Flotilla 3");
            sim.Orders.Sortie(flotilla);
            frunze.Position = OpenSea;
            flotilla.Position = GeoPoint.Offset(OpenSea, 150, 90);
            raid.Position = GeoPoint.Offset(OpenSea, 150, 60);
            raid.Route.Clear();
            sim.Advance(sim.State.Now.AddMinutes(1));
            Engagement contact = sim.State.PendingEngagement;
            Assert.True(contact != null && contact.Contacts.Contains(raid), "(the raid is in the contact)");
            contact.Id = 5000 + id;
            if (!sim.Battles.Avoid(contact))
                continue;
            Assert.True(sim.State.Disengaged.Any(d => d.Quiet && d.A == flotilla.Id && d.B == raid.Id), "(quiet with the raid)");
            flotilla.Route.Clear();
            raid.Position = GeoPoint.Offset(flotilla.Position, 0, 60);
            sim.AI.Memory("red").Tasks.Add(new DynamicCampaignMod.Core.AI.AirMissionTask
            {
                Id = sim.State.NextId(), Mission = DynamicCampaignMod.Core.AI.AirMission.Strike, SquadronId = backfires.Id, Callsign = "Raid 1",
                MoverId = raid.Id, TargetId = flotilla.Id, Launched = true, Since = sim.State.Now,
            });
            sim.Orders.SetCourse(raid, flotilla.Position, append: false);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(sim.State.PendingEngagement?.Contacts.Contains(raid) == true, $"the raid coming at it: contact ({GeoPoint.DistanceNm(raid.Position, flotilla.Position):0} nm, beyond the 40 nm close range)");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // The group that was avoided goes home, but the enemy commander can still send others after ours.
    public static void OthersCanStillBeSentAfterAnAvoid()
    {
        for (int id = 1; id <= MaxTries; id++)
        {
            var (sim, flotilla, frunze, contact) = ContactInOpenSea(id);
            var ai = sim.AI.Memory("red");
            ai.Tasks.RemoveAll(t => t.MoverId == frunze.Id || t is DynamicCampaignMod.Core.AI.InterceptTask i && i.TargetId == flotilla.Id);
            var chase = new DynamicCampaignMod.Core.AI.InterceptTask { Id = sim.State.NextId(), MoverId = frunze.Id, TargetId = flotilla.Id, Why = "intercepting a threat to our bases", Since = sim.State.Now };
            ai.Tasks.Add(chase);
            if (!sim.Battles.Avoid(contact))
                continue;
            // Off Vladivostok, where more of the Pacific Fleet is. ((1.0.4 contact rings) The flotilla and the Minsk Group on patrol there on
            // Close: their Far rings (Japan's, a Soviet missile group's) would open a contact at 75 nm and stop the clock before the next plan.)
            flotilla.Ring = ContactRing.Close;
            TaskForce(sim, "Minsk Group").Ring = ContactRing.Close;
            flotilla.Position = new GeoPoint(41.8, 132.5);
            flotilla.Route.Clear();
            sim.Advance(sim.State.Now.AddMinutes(5));
            Assert.True(chase.Homeward || !ai.Tasks.Contains(chase), "Frunze Group gave up the chase");
            // The commander's next plan.
            ai.NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(5));
            Assert.True(ai.Tasks.Any(t => (t is DynamicCampaignMod.Core.AI.InterceptTask i && i.TargetId == flotilla.Id && !i.Homeward && i.MoverId != frunze.Id)
                                          || (t is DynamicCampaignMod.Core.AI.AirMissionTask a && a.TargetId == flotilla.Id)),
                        $"another group or a strike sent after Escort Flotilla 3 ({string.Join("; ", ai.Tasks.Select(t => t.Describe(sim.State)))}) [pending: {sim.State.PendingEngagement?.Announcement}]");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // The quiet after an avoided contact is only for the groups really in it: a group of ours far from it (180 nm) still
    // meets that enemy at the usual range, and the enemy sent after it keeps after it.
    public static void AvoidQuietsOnlyThoseInContact()
    {
        for (int id = 1; id <= MaxTries; id++)
        {
            var (sim, flotilla, frunze, contact) = ContactInOpenSea(id);
            TaskForce desron = TaskForce(sim, "DESRON 15");
            sim.Orders.Sortie(desron);
            desron.Position = GeoPoint.Offset(frunze.Position, 0, 180);
            desron.Route.Clear();
            var chase = new DynamicCampaignMod.Core.AI.InterceptTask { Id = sim.State.NextId(), MoverId = frunze.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now };
            sim.AI.Memory("red").Tasks.Add(chase);
            if (!sim.Battles.Avoid(contact))
                continue;
            Assert.True(!sim.State.Disengaged.Any(d => d.A == desron.Id), "DESRON 15, 180 nm off, wasn't in it");
            desron.Position = GeoPoint.Offset(frunze.Position, 0, 90);
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(sim.State.PendingEngagement?.Contacts.Contains(desron) == true, "90 nm: contact as usual");
            Assert.True(!chase.Homeward, "Frunze Group still after DESRON 15");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // The quiet's close range is each pair's own: after avoiding a submarine contact (8 nm), a surface group of ours in
    // reach still meets an enemy surface group at the surface close range (40 nm in open sea).
    public static void QuietCloseRangeIsThePairs()
    {
        for (int id = 1; id <= MaxTries; id++)
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.Advance(sim.State.Now.AddHours(6));
            TaskForce kilos = TaskForce(sim, "Sovgavan Submarine Brigade"), frunze = TaskForce(sim, "Frunze Group");
            TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3"), desron = TaskForce(sim, "DESRON 15");
            foreach (TaskForce t in new[] { kilos, frunze, flotilla, desron })
            {
                sim.Orders.Sortie(t);
                t.Route.Clear();
            }
            kilos.Position = OpenSea;
            flotilla.Position = GeoPoint.Offset(OpenSea, 90, 20);
            // ((1.0.4 contact rings) The flotilla on Close (50 nm): its contact with the boats leaves the others outside its must-fight area.)
            flotilla.Ring = ContactRing.Close;
            // DESRON 15 and Frunze Group 60 nm from the submarine contact, 50 nm from each other: not in it (25 nm).
            frunze.Position = GeoPoint.Offset(OpenSea, 0, 60);
            // ((1.0.4 contact rings, S4) East of it, in the contact's can-join area (100 nm), where he ticks it to bring: in the fight, so his
            // Avoid turns it away with the rest.)
            desron.Position = GeoPoint.Offset(frunze.Position, 90, 50);
            // (No contact between them yet: they come together after the avoid.)
            sim.State.Disengaged.Add(new Disengagement { A = desron.Id, B = frunze.Id, Until = sim.State.Now.AddMinutes(2) });
            sim.Advance(sim.State.Now.AddMinutes(1));
            Engagement contact = sim.State.PendingEngagement;
            Assert.True(contact != null && contact.Ranges.Submarine && !contact.Contacts.Contains(desron), "(a submarine contact without DESRON 15)");
            contact.Id = 4000 + id;
            Assert.True(sim.Battles.Tick(contact, desron.Id, true), "(DESRON 15 ticked to bring)");
            if (!sim.Battles.Avoid(contact))
                continue;
            Disengagement pair = sim.State.Disengaged.FirstOrDefault(d => d.Quiet && d.A == desron.Id && d.B == frunze.Id);
            Assert.True(pair != null && pair.CloseNm == ContactRanges.OpenSea.CloseMinNm, $"DESRON 15 and Frunze Group: close range {pair?.CloseNm}");
            desron.Route.Clear();
            desron.Position = GeoPoint.Offset(frunze.Position, 0, 20);
            sim.Advance(sim.State.Now.AddMinutes(10));
            Assert.True(sim.State.PendingEngagement?.Contacts.Contains(desron) == true, "20 nm: contact");
            return;
        }
        Assert.True(false, "no avoid succeeded");
    }

    // Convoys in a contact (0.18): the enemy attacking brings none of its own but one in the contact itself; the player
    // attacking meets the enemy's convoys nearby as before; ours nearby are the player's to send (offered, never pulled in).
    public static void ConvoysInAContact()
    {
        // East Sea sent at the flotilla, at our convoy (not in the contact: the flotilla is nearer), or at nothing.
        foreach (string target in new[] { "flotilla", "convoy", "none" })
        {
            bool enemyAttacks = target != "none";
            CampaignSim sim = TestWorld.NewSim();
            sim.Advance(sim.State.Now.AddHours(6));
            TaskForce frunze = TaskForce(sim, "Frunze Group"), eastSea = TaskForce(sim, "East Sea Fleet Destroyer Flotilla");
            TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3"), desron = TaskForce(sim, "DESRON 15");
            foreach (TaskForce t in new[] { flotilla, eastSea, desron })
                sim.Orders.Sortie(t);
            // As NearbyGroupsMakeOneContact, Frunze a convoy now: 95 nm from the flotilla, East Sea 70; DESRON 15 a convoy of
            // ours 20 nm beyond the flotilla (90 nm from East Sea).
            frunze.Convoy = new Convoy { FromBaseId = "vladivostok", ToBaseId = "vladivostok", Ships = frunze.Ships.Count };
            desron.Convoy = new Convoy { FromBaseId = "yokosuka", ToBaseId = "yokosuka", Ships = desron.Ships.Count };
            frunze.Position = OpenSea;
            eastSea.Position = GeoPoint.Offset(OpenSea, 150, 25);
            flotilla.Position = GeoPoint.Offset(OpenSea, 150, 95);
            desron.Position = GeoPoint.Offset(OpenSea, 150, 115);
            foreach (TaskForce t in new[] { frunze, eastSea, flotilla, desron })
                t.Route.Clear();
            sim.AI.Memory("red").Tasks.Clear();
            if (enemyAttacks)
                sim.AI.Memory("red").Tasks.Add(new DynamicCampaignMod.Core.AI.InterceptTask { Id = sim.State.NextId(), MoverId = eastSea.Id, TargetId = target == "flotilla" ? flotilla.Id : desron.Id, Why = "test", Since = sim.State.Now });
            Engagement contact = sim.Battles.Detect();
            string names = string.Join(", ", contact?.Contacts.Select(m => m.Name) ?? new string[0]);
            Assert.True(contact != null && contact.Contacts.Contains(eastSea) && contact.Contacts.Contains(flotilla) && contact.EnemyAttacks == enemyAttacks, $"{target}: the contact ({names})");
            Assert.True(!contact.Contacts.Contains(desron) && sim.Battles.InReach(contact, "blue").Contains(desron), "our convoy offered, not pulled in");
            if (enemyAttacks)
            {
                // ((0.25: everything within 100 nm of a contact joins) Within Battles.AlwaysJoinNm of the contact it joins all the same.)
                bool near = GeoPoint.DistanceNm(frunze.Position, contact.Point) <= DynamicCampaignMod.Core.Sim.Battles.AlwaysJoinNm;
                Assert.True(!contact.Contacts.Contains(frunze) && sim.Battles.InReach(contact, "red").Contains(frunze) == near,
                            $"attacking, the enemy leaves its convoy out beyond 100 nm, brings it within ({names}; within: {near})");
                contact.Contacts.Add(frunze);
                Assert.True(sim.Battles.InReach(contact, "red").Contains(frunze), "one in the contact itself is in it");
            }
            else
                Assert.True(contact.Contacts.Contains(frunze) && sim.Battles.InReach(contact, "red").Contains(frunze), $"met by us, its convoy nearby is in it ({names})");
        }
    }

    // An enemy landing on our base is the enemy attacking: our convoys nearby are offered, not pulled into its defence.
    public static void EnemyLandingLeavesOurConvoysToUs()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce eastSea = TaskForce(sim, "East Sea Fleet Destroyer Flotilla"), desron = TaskForce(sim, "DESRON 15");
        sim.Orders.Sortie(eastSea);
        sim.Orders.Sortie(desron);
        GeoPoint sasebo = sim.State.Position(sim.State.Definition.Base("sasebo"));
        eastSea.Position = GeoPoint.Offset(sasebo, 250, 15);
        desron.Position = GeoPoint.Offset(sasebo, 250, 25);
        desron.Convoy = new Convoy { FromBaseId = "yokosuka", ToBaseId = "sasebo", Ships = desron.Ships.Count };
        foreach (TaskForce t in new[] { eastSea, desron })
            t.Route.Clear();
        sim.State.GroundUnits.Add(new GroundUnit { Id = sim.State.NextId(), Name = "Test naval infantry", SideId = "red", Strength = 1, MaxStrength = 1, ShipId = eastSea.Ships[0].Id });
        string refused = sim.Invasions.Land(eastSea, sim.State.Definition.Base("sasebo"));
        Engagement landing = sim.State.PendingEngagement;
        Assert.True(refused == null && landing?.Landing != null && landing.EnemyAttacks, $"the enemy lands: {refused}");
        Assert.True(!landing.Contacts.Contains(desron) && sim.Battles.InReach(landing, "blue").Contains(desron), "our convoy offered, not pulled in");
    }

    // Enemy groups close together make one contact, not a chain of them.
    public static void NearbyGroupsMakeOneContact()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        TaskForce frunze = TaskForce(sim, "Frunze Group"), eastSea = TaskForce(sim, "East Sea Fleet Destroyer Flotilla");
        TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        sim.Orders.Sortie(eastSea);
        frunze.Position = OpenSea;
        // The flotilla 70 nm from East Sea, 95 from Frunze: the contact is with East Sea, and Frunze is in it too.
        eastSea.Position = GeoPoint.Offset(OpenSea, 150, 25);
        flotilla.Position = GeoPoint.Offset(OpenSea, 150, 95);
        foreach (TaskForce t in new[] { frunze, eastSea, flotilla })
            t.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement contact = sim.State.PendingEngagement;
        Assert.True(contact != null && contact.Contacts.Contains(frunze) && contact.Contacts.Contains(eastSea) && contact.Contacts.Contains(flotilla),
                    $"one contact with both enemy groups ({string.Join(", ", contact?.Contacts.Select(m => m.Name) ?? new string[0])})");
    }

    // After a battle our groups nearby that stayed out of it don't run into the survivors straight after; heading
    // for them does.
    public static void GroupsNearABattleDontChainContacts()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa"), desron = TaskForce(sim, "DESRON 15");
        TaskForce eastSea = TaskForce(sim, "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(tarawa);
        sim.Orders.Sortie(desron);
        var engagement = new Engagement { Id = 993, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        tarawa.Position = engagement.Point;
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        desron.Position = GeoPoint.Offset(eastSea.Position, 180, 90);
        foreach (TaskForce t in new[] { tarawa, desron, eastSea })
            t.Route.Clear();
        // ((Rework A) The enemy flotilla holding, its orders dropped: at 6x it sailed off as fast as DESRON 15 closed.)
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == eastSea.Id);
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        sim.Battles.Apply(sim.Battles.Plan(engagement, deployment), new HashSet<string>(), 1);
        // ((Rework P3: after a battle the loser goes home) The flotilla, in the battle, drew: the game master sends it home (a way home,
        // its retreat's respite). Held where it is by hand again, as above: the subject is our groups that stayed out of it.)
        SideAiState red = sim.AI.Memory("red");
        Assert.True(red.TaskOf(eastSea.Id) is ReturnTask && red.Retreated.ContainsKey(eastSea.Id), $"(the flotilla that drew sent home: {red.TaskOf(eastSea.Id)?.Describe(sim.State)})");
        red.Tasks.RemoveAll(t => t.MoverId == eastSea.Id);
        eastSea.Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement == null, "DESRON 15, 90 nm off, doesn't start a new contact");
        sim.Orders.SetCourse(desron, eastSea.Position, append: false);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement?.Contacts.Contains(desron) == true, "heading for the enemy: contact");
    }

    // Avoiding fails with the roll against it: the contact stays and must be fought.
    public static void FailedAvoidMustBeFought()
    {
        for (int id = 1; id <= MaxTries; id++)
        {
            var (sim, _, _, contact) = ContactInOpenSea(id);
            if (sim.Battles.Avoid(contact))
                continue;
            Assert.True(contact.AvoidFailed && sim.State.PendingEngagement == contact, "the contact stays");
            Assert.True(!sim.Battles.Avoid(contact), "and can't be avoided again");
            return;
        }
        Assert.True(false, "no avoid failed");
    }

    // The faster side gets away more easily; the chance stays between 15 and 95 %.
    public static void AvoidChanceFavoursTheFaster()
    {
        var (sim, flotilla, frunze, contact) = ContactInOpenSea(1);
        flotilla.SpeedKnots = 30;
        frunze.SpeedKnots = 15;
        double faster = sim.Battles.AvoidChance(contact);
        flotilla.SpeedKnots = 15;
        frunze.SpeedKnots = 30;
        double slower = sim.Battles.AvoidChance(contact);
        Assert.True(faster > slower + 0.5, $"faster {faster:0.00} against slower {slower:0.00}");
        Assert.True(faster <= 0.95 && slower >= 0.15, "within 15-95 %");
    }

    // Task forces at sea within 200 nm, flights and ready aircraft at airfields within 300 nm.
    public static void SurfaceGroupsJoinFrom200NmAircraftFrom300Nm()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
        TaskForce desron = TaskForce(sim, "DESRON 15");
        sim.Orders.Sortie(tarawa);
        sim.Orders.Sortie(desron);
        var engagement = new Engagement { Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        tarawa.Position = GeoPoint.Offset(engagement.Point, 90, 190);
        desron.Position = GeoPoint.Offset(engagement.Point, 0, 210);
        List<Mover> ours = sim.Battles.InReach(engagement, "blue");
        Assert.True(ours.Contains(tarawa), "a task force 190 nm away joins");
        Assert.True(!ours.Contains(desron), "a task force 210 nm away doesn't");

        sim.Air.Launch(sim.Air.Prepare(Squadron(sim, "432nd TFW"), "usaf_f-4e", "AirToAir", 2, "Viper 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight vipers = sim.State.Flights.Single(f => f.SideId == "blue");
        vipers.Position = GeoPoint.Offset(engagement.Point, 180, 280);
        Assert.True(sim.Battles.InReach(engagement, "blue").Contains(vipers), "a flight 280 nm away joins");
        vipers.Returning = true;
        Assert.True(!sim.Battles.InReach(engagement, "blue").Contains(vipers), "not once it is on its way home");
        var fields = sim.Battles.AirfieldsInReach(engagement, "blue");
        Assert.True(fields.Any(f => f.Squadron.Name == "18th TFW" && f.Ready == 12), "12 ready F-15s at Kadena (186 nm)");
        Assert.True(!fields.Any(f => f.Squadron.Name == "432nd TFW"), "Misawa is too far");
        // ((Source bases) The field a flight in the battle flies from is in it whatever the distance.)
        // (Beyond 300 nm only aircraft that fly there and back, as the AI's sorties: an F-4E's air-to-air
        // loadout flies 1,380 nm above its reserve, so a source field some 660 nm off at most.)
        vipers.Returning = false;
        DynamicCampaignMod.Core.Data.BaseDefinition misawa = sim.State.Definition.Base("misawa");
        Assert.True(GeoPoint.DistanceNm(sim.State.Position(misawa), engagement.Point) > 700 && !sim.Battles.AirfieldsInReach(engagement, "blue").Any(f => f.Squadron.Name == "432nd TFW"),
                    "Misawa, Viper 1's field, too far to fly there and back: not offered");
        // ((1.0.4 contact rings, S4: "A flight's home field beyond 250 nm is placed only when its side has no other field in the battle") East of
        // Misawa, out in the Pacific, where no other field of his is within 250 nm (south of it NAF Atsugi would be, and Misawa would stay out).
        foreach (double nm in new[] { 500.0, 700 })
        {
            var near = new Engagement { Point = GeoPoint.Offset(sim.State.Position(misawa), 90, nm), PlayerSideId = "blue", EnemySideId = "red" };
            vipers.Position = near.Point;
            Assert.True(sim.Battles.AirfieldsInReach(near, "blue").Any(f => f.Squadron.Name == "432nd TFW") == (nm == 500), $"Misawa, Viper 1's field, {nm} nm off: offered only if in reach");
        }
    }

    // (The shared preset (the fast-forward's and "Leave to commander"'s battle) deploys every group and flight of
    // ours in reach, as the contact screen does since "deploy mandatory": DESRON 15 in the contact and ARG Tarawa 190 nm off, not in it, both
    // deployed, each with its place and course.)
    public static void ThePresetDeploysEveryGroupInReachAsTheScreen()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
        TaskForce desron = TaskForce(sim, "DESRON 15");
        sim.Orders.Sortie(tarawa);
        sim.Orders.Sortie(desron);
        var engagement = new Engagement { Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        desron.Position = engagement.Point;
        tarawa.Position = GeoPoint.Offset(engagement.Point, 90, 190);
        engagement.Contacts.Add(desron);
        Deployment preset = ContactDefaults.Preset(sim, engagement);
        List<Mover> inReach = sim.Battles.InReach(engagement, "blue");
        Assert.True(inReach.Contains(tarawa) && !engagement.Contacts.Contains(tarawa), "(Tarawa in reach, not in the contact)");
        Assert.True(preset.TaskForces.Contains(desron) && preset.TaskForces.Contains(tarawa) && preset.PlacementOf(tarawa) != null,
                    $"both deployed ({string.Join(", ", preset.TaskForces.Select(t => t.Name))})");
        Assert.True(inReach.OfType<TaskForce>().All(preset.TaskForces.Contains) && inReach.OfType<Flight>().All(preset.Flights.Contains), "every group and flight in reach");
    }

    // (Within 100 nm everything joins (0.25), a flight going home too, but not one at or below bingo: it has the
    // fuel only to get home, and a played battle would start it dry. Viper 1 on its way home 50 nm from the contact: in with full tanks, out at bingo.)
    public static void AFlightAtBingoStaysOutOfThe100NmRule()
    {
        CampaignSim sim = TestWorld.NewSim();
        var engagement = new Engagement { Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        sim.Air.Launch(sim.Air.Prepare(Squadron(sim, "432nd TFW"), "usaf_f-4e", "AirToAir", 2, "Viper 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight vipers = sim.State.Flights.Single(f => f.SideId == "blue");
        vipers.Position = GeoPoint.Offset(engagement.Point, 180, 50);
        vipers.Returning = true;
        vipers.LandingBaseId = "misawa";
        vipers.FuelNm = vipers.MaxFuelNm;
        Assert.True(!BattleFuel.Of(sim.State, sim.Air, vipers).AtBingo && sim.Battles.InReach(engagement, "blue").Contains(vipers), "going home with full tanks, 50 nm off: in");
        vipers.FuelNm = 50;
        Assert.True(BattleFuel.Of(sim.State, sim.Air, vipers).AtBingo && !sim.Battles.InReach(engagement, "blue").Contains(vipers), "at bingo, 50 nm off: out");
    }

    // A group starts where the player placed it, but never outside its deployment zone, and heads for its
    // first waypoint.
    public static void PlacementStaysInTheZoneAndSetsTheCourse()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
        sim.Orders.Sortie(tarawa);
        tarawa.Position = new GeoPoint(25, 135);   // open sea all round
        GeoPoint origin = tarawa.Position;
        var engagement = new Engagement { Id = 7, Point = GeoPoint.Offset(origin, 270, 80), PlayerSideId = "blue", EnemySideId = "red" };
        Assert.InRange(Battles.DeployZoneNm(tarawa), 19.9, 20.1, "zone: an hour at 20 kn");

        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        deployment.Placements[tarawa.Id] = new Placement
        {
            Position = GeoPoint.Offset(origin, 0, 50),     // too far: back to the zone's edge
            Waypoint = GeoPoint.Offset(origin, 90, 100),
        };
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BattleUnit leader = plan.Units.First(u => u.TaskForce == tarawa && u.ShipIndex == 0);
        Assert.InRange(GeoPoint.DistanceNm(origin, leader.Position), 18.5, 20.01, "leader held at the zone's edge (its screen inside it)");
        Assert.True(plan.Units.Where(u => u.TaskForce == tarawa).All(u => GeoPoint.DistanceNm(origin, u.Position) <= 20.01), "the whole formation inside the zone");
        Assert.True(leader.Waypoint.HasValue, "leader has the waypoint");
        Assert.InRange(leader.HeadingDeg, 95, 125, "heading south-east for the waypoint east of the origin");
        Assert.True(plan.Units.Where(u => u.TaskForce == tarawa && u.ShipIndex > 0).All(u => u.Waypoint == null), "escorts follow the formation");
    }

    // A ship group can't be dragged onto land, nor its first waypoint.
    public static void ShipsArePlacedOnlyOnWater()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
        sim.Orders.Sortie(tarawa);
        GeoPoint start = tarawa.Position;
        var okinawa = new GeoPoint(26.45, 127.85);
        Assert.True(!TestWorld.Nav.IsNavigable(okinawa), "(the test point is on Okinawa)");
        Assert.True(GeoPoint.DistanceNm(sim.Battles.PlaceInZone(tarawa, okinawa, start), start) < 0.01, "stays where it was");
        Assert.True(GeoPoint.DistanceNm(sim.Battles.PlaceWaypoint(tarawa, okinawa, start), start) < 0.01, "no waypoint on land");
    }

    // The enemy group in contact starts 40-120 nm from our nearest group, on water; the area shown is near it but not on it.
    // (0.23, mirroring the map: re-pinned. It no longer starts at a random point of its area but where it is, met
    // 60-95 nm off: AiInBattleTests.TheGroupInContactKeepsItsBearing.)
    public static void EnemyStartsHiddenBetween40And120Nm()
    {
        for (int id = 1; id <= 8; id++)
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.Advance(sim.State.Now.AddHours(6));
            TaskForce frunze = TaskForce(sim, "Frunze Group");
            TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
            sim.Orders.Sortie(flotilla);
            frunze.Position = OpenSea;
            flotilla.Position = GeoPoint.Offset(frunze.Position, 180, 55 + 5 * id);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Engagement contact = sim.State.PendingEngagement;
            Assert.True(contact != null, $"contact at {55 + 5 * id} nm");
            // ((1.0.4 contact rings) Its ranges at the ring that opened it, the open sea's close band.)
            Assert.True(contact.Ranges.Waters == ContactRanges.OpenSea.Waters && contact.Ranges.CloseMinNm == 40 && contact.Ranges.CloseMaxNm == 120, "in open sea");
            contact.Id = 1000 + id;

            EnemyEstimate area = sim.Battles.EstimateOf(contact, frunze);
            Assert.True(GeoPoint.DistanceNm(area.Center, frunze.Position) <= area.RadiusNm * 0.6 + 0.01, "area near the enemy");

            var deployment = new Deployment();
            deployment.TaskForces.Add(flotilla);
            BattlePlan plan = sim.Battles.Plan(contact, deployment);
            GeoPoint ours = plan.Units.First(u => u.TaskForce == flotilla && u.ShipIndex == 0).Position;
            GeoPoint theirs = plan.Units.First(u => u.TaskForce == frunze && u.ShipIndex == 0).Position;
            Assert.InRange(GeoPoint.DistanceNm(ours, theirs), 40, 120, $"enemy start distance (contact {contact.Id})");
            Assert.True(GeoPoint.DistanceNm(theirs, frunze.Position) < 1, $"where it is (contact {contact.Id})");
            Assert.True(TestWorld.Nav.IsNavigable(theirs), "enemy starts at sea");
            Assert.True(plan.Neutrals.All(n => TestWorld.Nav.IsNavigable(n.Position)), "neutrals at sea");
        }
    }

    // North-west of Okinawa, between it and Ie-jima: coastal waters.
    private static readonly GeoPoint OffOkinawa = new GeoPoint(26.6, 127.5);

    // The ranges of a contact by its waters: open sea far from land, coastal close to it, graded in between.
    public static void ContactRangesShrinkNearTheCoast()
    {
        CampaignSim sim = TestWorld.NewSim();
        Assert.True(TestWorld.Nav.CoastDistanceNm(OpenSea) >= Battles.OpenSeaNm, "(the open sea point is far from land)");
        Assert.True(sim.Battles.RangesAt(OpenSea) == ContactRanges.OpenSea, "mid Sea of Japan: open sea");
        Assert.True(TestWorld.Nav.CoastDistanceNm(OffOkinawa) <= Battles.CoastalNm, "(the coastal point is close to land)");
        ContactRanges coastal = sim.Battles.RangesAt(OffOkinawa);
        Assert.True(coastal == ContactRanges.Coastal, "off Okinawa: coastal waters");
        Assert.True(coastal.ContactNm == 55 && coastal.CloseMinNm == 30 && coastal.CloseMaxNm == 55 && coastal.SurfaceJoinNm == 150 && coastal.AirJoinNm == 300,
                    "coastal: contact 55, enemy 30-55 nm off, ships join from 150, aircraft from 300");
        ContactRanges half = ContactRanges.Between(ContactRanges.Coastal, ContactRanges.OpenSea, 0.5);
        Assert.True(half.ContactNm == 80 && half.CloseMinNm == 35 && half.CloseMaxNm == 90 && half.SurfaceJoinNm == 175 && half.AirJoinNm == 300,
                    $"graded halfway: {half.ContactNm} {half.CloseMinNm}-{half.CloseMaxNm} {half.SurfaceJoinNm} {half.AirJoinNm}");
    }

    // In coastal waters: contact at 55 nm, the enemy starts 30-55 nm off, task forces join from 150 nm,
    // aircraft still from 300 nm.
    public static void CoastalContactIsCloser()
    {
        for (int id = 1; id <= 6; id++)
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.Advance(sim.State.Now.AddHours(6));
            TaskForce frunze = TaskForce(sim, "Frunze Group");
            TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
            sim.Orders.Sortie(flotilla);
            // ((1.0.4 contact rings, S1) Each group's ring by its own waters: Frunze Group on Medium by the coast (50 nm), the flotilla on Close
            // (50 at most anywhere).)
            frunze.Ring = ContactRing.Medium;
            flotilla.Ring = ContactRing.Close;
            frunze.Position = OffOkinawa;
            flotilla.Position = GeoPoint.Offset(frunze.Position, 180, 70);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(sim.State.PendingEngagement == null, "no contact at 70 nm near the coast");

            flotilla.Position = GeoPoint.Offset(frunze.Position, 180, 36 + 2 * id);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Engagement contact = sim.State.PendingEngagement;
            Assert.True(contact != null && contact.Contacts.Contains(flotilla) && contact.Contacts.Contains(frunze), $"contact at {36 + 2 * id} nm");
            Assert.True(contact.Ranges.CloseMinNm == ContactRanges.Coastal.CloseMinNm && contact.Ranges.CloseMaxNm == ContactRanges.Coastal.CloseMaxNm,
                        $"in coastal waters ({TestWorld.Nav.CoastDistanceNm(contact.Point):0} nm from land)");
            contact.Id = 2000 + id;

            var deployment = new Deployment();
            deployment.TaskForces.Add(flotilla);
            BattlePlan plan = sim.Battles.Plan(contact, deployment);
            GeoPoint ours = plan.Units.First(u => u.TaskForce == flotilla && u.ShipIndex == 0).Position;
            GeoPoint theirs = plan.Units.First(u => u.TaskForce == frunze && u.ShipIndex == 0).Position;
            Assert.InRange(GeoPoint.DistanceNm(ours, theirs), 30, 55, $"enemy start distance (contact {contact.Id})");
            Assert.True(TestWorld.Nav.IsNavigable(theirs), "enemy starts at sea");

            if (id > 1)
                continue;
            TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
            TaskForce desron = TaskForce(sim, "DESRON 15");
            sim.Orders.Sortie(tarawa);
            sim.Orders.Sortie(desron);
            // ((1.0.4 contact rings, S4) Ships can join within twice the ring, never under 100 nm, of the stretch between the two: 100 here; only
            // once he ticks them.)
            tarawa.Position = GeoPoint.Offset(contact.Point, 90, 90);
            desron.Position = GeoPoint.Offset(contact.Point, 90, 115);
            var canJoin = sim.Battles.CanJoin(contact);
            Assert.True(contact.ShipJoinNm == 100 && canJoin.Any(x => x.Mover == tarawa) && !canJoin.Any(x => x.Mover == desron), "a task force 90 nm away can join, 115 nm doesn't");
            Assert.True(sim.Battles.Tick(contact, tarawa.Id, true) && sim.Battles.InReach(contact, "blue").Contains(tarawa), "ticked, it joins");
            Assert.True(sim.Battles.AirfieldsInReach(contact, "blue").Any(f => f.Squadron.Name == "18th TFW"), "Kadena's aircraft join");
        }
    }

    // A submarine group is heard, not seen: even in open sea contact comes at 25 nm, and the enemy group in contact
    // starts 8-25 nm off; task forces and aircraft still join from the waters' ranges.
    public static void SubmarineContactIsClose()
    {
        for (int id = 1; id <= 6; id++)
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.Advance(sim.State.Now.AddHours(6));
            TaskForce kilos = TaskForce(sim, "Sovgavan Submarine Brigade");
            TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
            sim.Orders.Sortie(kilos);
            sim.Orders.Sortie(flotilla);
            // ((1.0.4 contact rings, S6.1: against a submarine a group uses its own ring) The flotilla on Close: 50 nm in open sea.)
            flotilla.Ring = ContactRing.Close;
            kilos.Position = OpenSea;
            flotilla.Position = GeoPoint.Offset(kilos.Position, 90, 60);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(sim.State.PendingEngagement == null, "no contact with submarines at 60 nm in open sea (Close: 50)");

            flotilla.Position = GeoPoint.Offset(kilos.Position, 90, 12 + 2 * id);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Engagement contact = sim.State.PendingEngagement;
            Assert.True(contact != null && contact.Contacts.Contains(kilos) && contact.Contacts.Contains(flotilla), $"contact at {12 + 2 * id} nm");
            ContactRanges ranges = contact.Ranges;
            // ((1.0.4 contact rings, S3) The contact distance the ring's (50), the boats' close minimum (8) kept, the band up to the ring.)
            Assert.True(ranges.Submarine && ranges.ContactNm == 50 && ranges.CloseMinNm == 8 && ranges.CloseMaxNm == 50,
                        $"submarine ranges: contact {ranges.ContactNm}, enemy {ranges.CloseMinNm}-{ranges.CloseMaxNm}");
            Assert.True(ranges.SurfaceJoinNm == 100 && ranges.AirJoinNm == 250, "others join from the ring's can-join distances");
            contact.Id = 3000 + id;

            var deployment = new Deployment();
            deployment.TaskForces.Add(flotilla);
            BattlePlan plan = sim.Battles.Plan(contact, deployment);
            GeoPoint ours = plan.Units.First(u => u.TaskForce == flotilla && u.ShipIndex == 0).Position;
            foreach (BattleUnit kilo in plan.Units.Where(u => u.TaskForce == kilos))
                Assert.InRange(GeoPoint.DistanceNm(ours, kilo.Position), 8 - 1, 50 + 1, $"submarine start distance (contact {contact.Id})");

            // A surface group joining the submarine contact keeps the waters' own minimum (40 nm in open sea).
            TaskForce frunze = TaskForce(sim, "Frunze Group");
            sim.Orders.Sortie(frunze);
            frunze.Position = GeoPoint.Offset(contact.Point, 270, 60);
            frunze.Route.Clear();
            contact.Estimates.Clear();
            BattlePlan joined = sim.Battles.Plan(contact, deployment);
            List<GeoPoint> ourShips = joined.Units.Where(u => u.TaskForce == flotilla).Select(u => u.Position).ToList();
            foreach (BattleUnit ship in joined.Units.Where(u => u.TaskForce == frunze))
                Assert.True(ourShips.Min(o => GeoPoint.DistanceNm(o, ship.Position)) >= ContactRanges.OpenSea.CloseMinNm - 1,
                            $"Frunze Group starts {ourShips.Min(o => GeoPoint.DistanceNm(o, ship.Position)):0} nm off (contact {contact.Id})");
        }
    }

    // Only an aircraft armed to hunt submarines makes contact with a submarine group (0.18.1), either way: our P-3C
    // over their Kilos, their Tu-142 over our SUBRON 15, each meeting them with its ASW loadout and passing with AirToAir.
    // (0.25: enemy aircraft create no contact with a submarine; only enemy aircraft are barred) Theirs now pass with
    // either: only ours meet submarines (EnemyAirSubmarineTests).
    public static void OnlyAswAircraftMeetSubmarines()
    {
        foreach (bool ours in new[] { true, false })
            foreach (string loadout in new[] { "AirToAir", "ASW" })
            {
                CampaignSim sim = TestWorld.NewSim();
                TaskForce boats = TaskForce(sim, ours ? "Sovgavan Submarine Brigade" : "SUBRON 15");
                sim.Orders.Sortie(boats);
                boats.Position = OpenSea;
                boats.Route.Clear();
                string unit = ours ? "usn_p-3c" : "wp_tu-142m";
                sim.Air.Launch(sim.Air.Prepare(Squadron(sim, ours ? "VP-40" : "Bear Regiment"), unit, loadout, 2, "Hunter 1", launchWhenReady: true, out string refused));
                sim.Advance(sim.State.Now.AddMinutes(40));
                sim.State.PendingEngagement = null;
                Flight hunter = sim.State.Flights.FirstOrDefault(f => f.Name == "Hunter 1");
                bool asw = loadout == "ASW";
                Assert.True(hunter != null && sim.Battles.AswLoadout(hunter) == asw, $"{unit} ({loadout}) airborne ({refused})");
                hunter.Position = GeoPoint.Offset(boats.Position, 90, 5);
                hunter.Route.Clear();
                Engagement contact = sim.Battles.Detect();
                bool met = contact != null && contact.Contacts.Contains(boats) && contact.Contacts.Contains(hunter);
                Assert.True(met == (asw && ours), $"{unit} with {loadout}: {(asw && ours ? "meets the submarines" : "passes")} ({string.Join(", ", contact?.Contacts.Select(m => m.Name) ?? new string[0])})");
            }
    }

    // Submarines the enemy has no contact on slip away more easily (fog of war only).
    public static void UnseenSubmarinesAvoidMoreEasily()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        TaskForce subron = TaskForce(sim, "SUBRON 15"), frunze = TaskForce(sim, "Frunze Group");
        sim.Orders.Sortie(subron);
        sim.Orders.Sortie(frunze);
        subron.Position = OpenSea;
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 20);
        var contact = new Engagement { Id = 42, Point = GeoPoint.Offset(OpenSea, 90, 10), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        contact.Ranges = ContactRanges.OpenSea.WithSubmarine();
        contact.Contacts.Add(subron);
        contact.Contacts.Add(frunze);
        sim.State.IntelOf("red").Contacts.Remove(subron.Id);
        double unseen = sim.Battles.AvoidChance(contact);
        sim.State.IntelOf("red").Contacts[subron.Id] = new Contact { MoverId = subron.Id, Kind = ContactKind.Submarine, Position = subron.Position, LastSeen = sim.State.Now, Count = 2 };
        double seen = sim.Battles.AvoidChance(contact);
        Assert.True(System.Math.Abs(unseen - seen - Battles.UnseenSubmarineAvoid) < 1e-9 || unseen == 0.95, $"unseen {unseen:0.00}, seen {seen:0.00}");

        CampaignSim clear = TestWorld.NewSim();
        TaskForce subron2 = TaskForce(clear, "SUBRON 15"), frunze2 = TaskForce(clear, "Frunze Group");
        clear.Orders.Sortie(subron2);
        clear.Orders.Sortie(frunze2);
        subron2.Position = OpenSea;
        frunze2.Position = GeoPoint.Offset(OpenSea, 90, 20);
        var open = new Engagement { Id = 42, Point = contact.Point, At = clear.State.Now, PlayerSideId = "blue", EnemySideId = "red", Ranges = contact.Ranges };
        open.Contacts.Add(subron2);
        open.Contacts.Add(frunze2);
        Assert.True(System.Math.Abs(clear.Battles.AvoidChance(open) - seen) < 1e-9, "no fog of war: no bonus");
    }

    // A surface group against a surface group keeps the waters' ranges.
    public static void SurfaceContactKeepsTheWatersRanges()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(6));
        TaskForce frunze = TaskForce(sim, "Frunze Group");
        TaskForce flotilla = TaskForce(sim, "Escort Flotilla 3");
        sim.Orders.Sortie(flotilla);
        frunze.Position = OpenSea;
        flotilla.Position = GeoPoint.Offset(frunze.Position, 90, 60);
        sim.Advance(sim.State.Now.AddMinutes(1));
        // ((1.0.4 contact rings, S3) Its ranges from the ring that opened it (Frunze Group's Far, 110 nm), the open sea's close minimum kept.)
        Engagement contact = sim.State.PendingEngagement;
        Assert.True(contact != null && contact.Ranges.Waters == ContactRanges.OpenSea.Waters && contact.Ranges.ContactNm == contact.RingNm && contact.RingNm == 110
                    && contact.Ranges.CloseMinNm == ContactRanges.OpenSea.CloseMinNm && contact.Ranges.CloseMaxNm == ContactRanges.OpenSea.CloseMaxNm,
                    $"surface contact at 60 nm, open sea ranges at the ring ({contact?.RingNm})");
    }

    // After the battle the sunk ships and lost aircraft are gone, the rest carry on, airfield aircraft are in
    // maintenance; the campaign clock stays where it was (0.22: time doesn't change on the campaign map during or after a
    // battle), the battle's length kept on its report.
    public static void BattleResultRemovesLossesAndKeepsTheClock()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
        TaskForce eastSea = TaskForce(sim, "East Sea Fleet Destroyer Flotilla");
        Squadron eagles = Squadron(sim, "18th TFW");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 999, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 4 });

        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(plan.Units.Count(u => u.SideId == "blue" && u.Kind != BattleUnitKind.Aircraft) == 3, "3 ships of ARG Tarawa");
        Assert.True(plan.Units.Count(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Aircraft) == 4, "4 F-15s");
        Assert.True(plan.Units.Count(u => u.TaskForce == eastSea) == 4, "the East Sea Fleet flotilla on patrol is within reach");
        Assert.True(plan.Units.Select(u => u.Tag).Distinct().Count() == plan.Units.Count, "unique tags");

        var destroyed = new HashSet<string>
        {
            plan.Units.First(u => u.TaskForce == tarawa && u.ShipIndex == 1).Tag,
            plan.Units.First(u => u.Kind == BattleUnitKind.Aircraft).Tag,
            plan.Units.First(u => u.TaskForce == eastSea && u.ShipIndex == 0).Tag,
            plan.Units.First(u => u.TaskForce == eastSea && u.ShipIndex == 2).Tag,
        };
        var before = sim.State.Now;
        sim.Battles.Apply(plan, destroyed, 2);

        Assert.True(tarawa.Ships.Select(s => s.UnitIni).SequenceEqual(new[] { "usn_lha_tarawa", "usn_lst_newport" }), "the LPD was sunk");
        Assert.True(eastSea.Ships.Select(s => s.UnitIni).SequenceEqual(new[] { "plan_ffg_jiangdong", "plan_ff_jianghu2" }), "enemy lost the Luda and a Jianghu");
        Assert.True(eagles.Airframes.Count == 11, "one F-15 lost");
        Assert.True(eagles.Airframes.Count(a => a.Status == AirframeStatus.Maintenance) == 3, "three F-15s back in maintenance");
        Assert.True(sim.State.Now == before && sim.State.Reports.Last().Hours == 2, "the clock stays; the report keeps the 2 h");
        Assert.True(sim.State.Disengaged.Any(d => d.Holds(tarawa, eastSea) && d.Until == sim.State.Now.AddHours(Battles.AfterBattleHours)), "they don't meet again for a while");
    }

    // A convoy's merchants run from the enemy in battle, (0.23) each on its own way on deep water, away from us; our warships
    // don't. (0.24.1, B2) Its escort doesn't run either: it stays in the formation and fights.
    public static void ConvoysRunFromTheEnemy()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.Base("shanghai").depot = true;
            c.convoys.escorts["China"] = "plan_ff_jianghu1";
        });
        // ((0.24.3) The scatter is switched off in the game; its code tested with it on.)
        sim.Battles.ConvoysScatter = true;
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
        sim.Orders.Sortie(tarawa);
        var point = new GeoPoint(27.5, 125.0);
        TaskForce convoy = sim.Supply.Sail("red", sim.State.Definition.Base("shanghai"), sim.State.Definition.Base("zhoushan"), new BaseStock { ShipFuelT = 3000 });
        convoy.Position = GeoPoint.Offset(point, 90, 30);
        tarawa.Position = GeoPoint.Offset(point, 270, 10);
        var engagement = new Engagement { Id = 996, Point = point, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(tarawa);
        engagement.Contacts.Add(convoy);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);

        List<BattleUnit> merchants = plan.Units.Where(u => u.TaskForce == convoy && u.Hull.Id != convoy.Convoy.EscortId).ToList();
        Assert.True(merchants.Count == convoy.Convoy.Ships && merchants.All(m => m.FleeWay?.Count > 0), "every merchant has a way to run");
        BattleUnit escort = plan.Units.Single(u => u.TaskForce == convoy && u.Hull.Id == convoy.Convoy.EscortId);
        Assert.True(escort.FleeWay == null, "the escort doesn't scatter");
        Assert.True(plan.Units.Where(u => u.TaskForce == tarawa).All(u => u.FleeWay == null && !u.Retreats), "warships don't run");
        GeoPoint ours = plan.Units.First(u => u.TaskForce == tarawa).Position;
        Assert.True(merchants.All(m => GeoPoint.DistanceNm(m.FleeWay[m.FleeWay.Count - 1], ours) > GeoPoint.DistanceNm(m.Position, ours) + 20), "away from us");
        foreach (BattleUnit merchant in merchants)
            DeepAllAlong(new[] { merchant.Position }.Concat(merchant.FleeWay).ToList(), $"{merchant.Hull.Name}'s way");
        // (0.24.1, B2) The escort doesn't run: it keeps its station behind the convoy's leader, with the intent to defend it, and fights.
        BattleUnit leader = plan.Units.Where(u => u.TaskForce == convoy).OrderBy(u => u.ShipIndex).First();
        Assert.True(leader != escort && BattleOrders.IsEscort(escort) && merchants.All(m => !BattleOrders.IsEscort(m)), "a merchant leads the convoy, the escort follows");
        Assert.True(!escort.Retreats && escort.Run == null && escort.Anchor == null && escort.Intent == BattleIntent.Escort && escort.Station.HasValue,
                    $"the escort keeps its station and fights ({escort.Intent}, retreats {escort.Retreats})");
        Assert.True(merchants.All(m => m.Intent == BattleIntent.Withdraw && !m.Retreats), "the merchants sail out with the convoy until they scatter");
    }

    // (0.24.1, B2) What scatters a merchant: the other side's ships, not its aircraft, a base's defences or a field; (0.24.3) nor its submarines.
    public static void OnlyShipsScatterAConvoy()
    {
        BattleUnit merchant = new BattleUnit { Tag = "m", SideId = "red", Kind = BattleUnitKind.Ship };
        var units = new List<BattleUnit>
        {
            merchant,
            new BattleUnit { Tag = "a", SideId = "red", Kind = BattleUnitKind.Ship },
            new BattleUnit { Tag = "ship", SideId = "blue", Kind = BattleUnitKind.Ship },
            new BattleUnit { Tag = "sub", SideId = "blue", Kind = BattleUnitKind.Submarine },
            new BattleUnit { Tag = "jet", SideId = "blue", Kind = BattleUnitKind.Aircraft },
            new BattleUnit { Tag = "sam", SideId = "blue", Kind = BattleUnitKind.Land },
            new BattleUnit { Tag = "field", SideId = "blue", Kind = BattleUnitKind.Field },
        };
        Assert.True(BattleOrders.ScatterThreats(units, merchant).Select(u => u.Tag).SequenceEqual(new[] { "ship" }), "their ship only, not their submarine");
        Assert.True(Battles.ScatterNm == 20, "20 nm");
    }

    private static void DeepAllAlong(List<GeoPoint> way, string what) => AiInBattleTests.DeepAllAlong(way, what);

    // (0.23: ships should not run aground in the first place) A merchant scattering by an island, the enemy 30 nm
    // off: off Korea's south coast with Tsushima ahead, and off Okinawa's south-west coast.
    // Before, it ran 40 nm in a straight line, straight away or turned 30° at a time up to 90°, the first with water every 2 nm:
    // here over the shoals by the island. Now its way keeps to deep water all along, round or off the island, and still gains
    // half of the 40 nm from the enemy (BattleOrders.FleeWay).
    public static void MerchantsScatterOnDeepWater()
    {
        var cases = new (GeoPoint At, double EnemyFrom, string Where)[]
        {
            (new GeoPoint(34.726, 128.761), 269, "off Korea's south coast, Tsushima ahead"),
            (new GeoPoint(26.095, 128.054), 116, "off Okinawa's south-west coast"),
        };
        foreach (var (at, enemyFrom, where) in cases)
        {
            GeoPoint enemy = GeoPoint.Offset(at, enemyFrom, 30);
            double away = GeoPoint.BearingDeg(enemy, at);
            // (As before 0.23: the line to a point 40 nm off, water at every 2 nm of it.)
            bool Along(GeoPoint to, System.Func<GeoPoint, bool> test, int steps) =>
                Enumerable.Range(1, steps).All(i => test(GeoPoint.Offset(at, GeoPoint.BearingDeg(at, to), GeoPoint.DistanceNm(at, to) * i / steps)));
            GeoPoint before = new double[] { 0, 30, -30, 60, -60, 90, -90 }.Select(turn => GeoPoint.Offset(at, away + turn, Battles.FleeNm))
                .First(to => Along(to, TestWorld.Nav.IsNavigable, 20));
            Assert.True(TestWorld.Nav.IsOpenWater(at) && !Along(before, p => TestWorld.Nav.IsOpenWater(p) || GeoPoint.DistanceNm(p, at) <= 3, 400),
                        $"{where}: (the line it ran before, {GeoPoint.BearingDeg(at, before):0}°, is over shoals)");
            List<GeoPoint> way = BattleOrders.FleeWay(TestWorld.Nav, at, enemy);
            Assert.True(way?.Count > 0, $"{where}: a way");
            way.Insert(0, at);
            DeepAllAlong(way, where);
            double gained = GeoPoint.DistanceNm(enemy, way[way.Count - 1]) - 30;
            Assert.True(gained >= Battles.FleeNm * BattleOrders.FleeGainShare && NavGrid.LengthNm(way) <= BattleOrders.FleeReachNm,
                        $"{where}: away from the enemy ({gained:0} nm gained over {NavGrid.LengthNm(way):0} nm)");
        }
    }

    // An enemy strike in the battle flies at the group it was sent after, on an anti-ship mission; an enemy group
    // on a course of no task (0.23: in transit) sails on along it.
    public static void EnemyCarriesOnWithItsMission()
    {
        var (sim, flotilla, frunze, contact) = ContactInOpenSea(990);
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;
        sim.State.PendingEngagement = null;
        sim.Air.Launch(sim.Air.Prepare(Squadron(sim, "Backfire Regiment"), "wp_tu-22m2", "AirToAir", 2, "Raid 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(30));
        sim.State.PendingEngagement = null;
        Flight backfires = sim.State.Flights.Single(f => f.SideId == "red" && f.Name == "Raid 1");
        backfires.Position = GeoPoint.Offset(flotilla.Position, 0, 150);
        backfires.Route.Clear();
        sim.AI.Memory("red").Tasks.Add(new DynamicCampaignMod.Core.AI.AirMissionTask { Mission = DynamicCampaignMod.Core.AI.AirMission.Strike, MoverId = backfires.Id, TargetId = flotilla.Id, Launched = true });
        // (0.23: on its patrol it would hold, BattleOrders.Plot; on a course of no task it is in transit.)
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == frunze.Id);
        sim.Orders.SetCourse(frunze, GeoPoint.Offset(frunze.Position, 200, 150), append: false);

        var deployment = new Deployment();
        deployment.TaskForces.Add(flotilla);
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        GeoPoint ourStart = plan.Units.First(u => u.TaskForce == flotilla && u.ShipIndex == 0).Position;
        List<BattleUnit> raid = plan.Units.Where(u => u.Flight == backfires).ToList();
        Assert.True(raid.Count == 2 && raid.All(u => u.Waypoint.HasValue && GeoPoint.DistanceNm(u.Waypoint.Value, ourStart) < 0.1), "the strike flies at our flotilla");
        Assert.True(raid.All(u => u.MissionType == "AntiShip"), "on an anti-ship mission");
        BattleUnit leader = plan.Units.First(u => u.TaskForce == frunze && u.ShipIndex == 0);
        Assert.True(leader.Intent == BattleIntent.Transit && leader.Waypoint.HasValue
                    && System.Math.Abs(GeoPoint.BearingDeg(leader.Position, leader.Waypoint.Value) - GeoPoint.BearingDeg(frunze.Position, frunze.Route[0].Point)) < 1,
            "Frunze Group sails on along its course");
    }
}
