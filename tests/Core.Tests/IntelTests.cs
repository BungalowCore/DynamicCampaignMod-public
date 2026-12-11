using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Fog of war, run directly (the campaign has it off, so the simulation doesn't sweep sensors itself). Forces
// are placed in the open Philippine Sea, far from every base's coastal radar.
internal static class IntelTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(25, 135);

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint position)
    {
        TaskForce taskForce = sim.State.TaskForces.First(t => t.Name == name);
        sim.Orders.Sortie(taskForce);
        taskForce.Position = position;
        return taskForce;
    }

    private static Contact ContactOn(CampaignSim sim, string sideId, Mover target) =>
        sim.State.IntelOf(sideId).Contacts.TryGetValue(target.Id, out Contact c) ? c : null;

    public static void FogOffEveryoneSeesEverything()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        SideView red = SideView.Build(sim.State, "red", fogOfWar: false, sim.Detection.KindOf);
        KnownEnemy seen = red.Enemies.Single(e => e.MoverId == desron.Id);
        Assert.True(seen.Identified && GeoPoint.DistanceNm(seen.Position, OpenSea) < 0.01 && seen.Kind == ContactKind.Surface, "exact and identified");
        Assert.True(sim.State.IntelOf("red").Contacts.Count == 0, "no sensor sweep while the fog is off");
    }

    // Ships see ships within 70 nm (0.19.1), and know what they are close up (half of it).
    public static void ShipsSeeShipsWithin70Nm()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 80));
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", desron) == null && ContactOn(sim, "blue", frunze) == null, "nothing at 80 nm");

        frunze.Position = GeoPoint.Offset(OpenSea, 90, 60);
        sim.Detection.Update();
        Contact onDesron = ContactOn(sim, "red", desron);
        Assert.True(onDesron != null && onDesron.Kind == ContactKind.Surface && !onDesron.Identified && onDesron.Count == 3, "surface contact at 60 nm, not identified");
        Assert.True(ContactOn(sim, "blue", frunze) != null, "both ways");

        frunze.Position = GeoPoint.Offset(OpenSea, 90, 30);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", desron).Identified, "identified at 30 nm");
    }

    // Air search radar sees aircraft far off; aircraft see ships from altitude.
    public static void AircraftSeeAndAreSeenFarther()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "18th TFW"), "usaf_f-15c", "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(15));
        Flight eagles = sim.State.Flights.Single(f => f.SideId == "blue");
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea);
        eagles.Position = GeoPoint.Offset(OpenSea, 0, 100);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", eagles)?.Kind == ContactKind.Air, "air contact at 100 nm");
        Assert.True(ContactOn(sim, "blue", frunze) == null, "fighters see ships at 60 nm, not 100");
        eagles.Position = GeoPoint.Offset(OpenSea, 0, 50);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "blue", frunze)?.Kind == ContactKind.Surface, "the flight sees the ships at 50 nm");
    }

    // Submarines are seen by ASW-rated ships within 50 nm, by other warships within 20 (0.22: 50 nm ASW ships only;
    // ASW aircraft and carrier groups 50, other submarines 20), never by a base nor by a convoy, its escort included (a
    // convoy's escort and merchants can't detect submarines); they hear ships at 50 nm. (0.19.1.)
    public static void SubmarinesAreSeenWithin50NmByAswShipsOnly()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce boats = AtSea(sim, "Submarine Flotilla 1", OpenSea);
        // (Frunze's ships aren't rated for ASW in the test catalogue; a destroyer, "_dd", is: the ASW role.)
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 60));
        Assert.True(frunze.Ships.All(s => !Detection.AswRated(sim.Catalog.Ship(s.UnitIni))) && Detection.AswRated(sim.Catalog.Ship("plan_dd_luda1")), "(the ratings)");
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", boats) == null && ContactOn(sim, "blue", frunze) == null, "neither hears the other at 60 nm");

        frunze.Position = GeoPoint.Offset(OpenSea, 90, 40);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", boats) == null, "warships not rated for ASW don't hear it at 40 nm");
        Assert.True(ContactOn(sim, "blue", frunze) != null, "the submarines hear the group at 40 nm (50)");
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 15);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", boats)?.Kind == ContactKind.Submarine, "they do at 15 nm (20)");
        sim.State.IntelOf("red").Contacts.Clear();
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 300);
        var luda = new TaskForce { Id = sim.State.NextId(), Name = "Luda", SideId = "red", Position = GeoPoint.Offset(OpenSea, 270, 40) };
        luda.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "plan_dd_luda1" });
        sim.State.TaskForces.Add(luda);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", boats)?.Kind == ContactKind.Submarine, "an ASW-rated ship hears it at 40 nm (50)");
        sim.State.TaskForces.Remove(luda);
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 40);
        Assert.True(SensorProfile.Submarine.SubsurfaceNm == 20 && SensorProfile.AswAircraft.SubsurfaceNm == 50 && SensorProfile.Carrier.SubsurfaceNm == 50,
            "a submarine hears another at 20 nm; ASW aircraft and carrier groups at 50");

        // A convoy hears none, close as it is: the same warships sailing as one.
        sim.State.IntelOf("red").Contacts.Clear();
        frunze.Convoy = new Convoy { FromBaseId = "vladivostok", ToBaseId = "vladivostok", Ships = frunze.Ships.Count };
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 5);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", boats) == null, "no convoy hears a submarine");
        frunze.Convoy = null;

        // A base never sees one, even off its harbour.
        boats.Position = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("vladivostok")), 180, 10);
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 300);
        sim.State.IntelOf("red").Contacts.Clear();
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", boats) == null, "no base hears a submarine");
    }

    // Out of sight: the last known position stays, growing uncertain, and is forgotten after 12 hours. With the
    // fog on, a side's view holds only its contacts.
    public static void LostContactsFadeAndTheViewShowsOnlyContacts()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 10));
        AtSea(sim, "CVBG Kitty Hawk", GeoPoint.Offset(OpenSea, 0, 300));
        sim.Detection.Update();

        desron.Position = GeoPoint.Offset(OpenSea, 270, 200);
        sim.State.Now = sim.State.Now.AddHours(2);
        sim.Detection.Update();
        Contact lost = ContactOn(sim, "red", desron);
        Assert.True(lost != null && GeoPoint.DistanceNm(lost.Position, OpenSea) < 0.01, "last known position kept");
        // ((Rework A) At its map speed: 2 h at 3 x 25 kn ((F5) 6x before).)
        Assert.InRange(lost.UncertaintyNm(sim.State.Now), 149, 151, "2 h at 3 x 25 kn of uncertainty");

        SideView red = SideView.Build(sim.State, "red", fogOfWar: true, sim.Detection.KindOf);
        Assert.True(red.Enemies.Count == 1 && red.Enemies[0].MoverId == desron.Id, "only the contact, not Kitty Hawk 300 nm off");

        sim.State.Now = sim.State.Now.AddHours(11);
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "red", desron) == null, "forgotten after 12 h");
    }

    // A group with a carrier sees as an AWACS (0.20: 200 nm, surface and air), submarines within 20 nm only, as any
    // ship; a group without one, 70 nm.
    public static void CarrierGroupsSeeAsAnAwacs()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce kittyHawk = AtSea(sim, "CVBG Kitty Hawk", OpenSea);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 180));
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "blue", frunze) != null && ContactOn(sim, "red", kittyHawk) == null, "the carrier's group sees Frunze 180 nm off; not the other way");
        // (An amphibious group, its Tarawa a CVS: as any ship.)
        sim.State.Intel.Clear();
        TaskForce arg = AtSea(sim, "ARG Tarawa", GeoPoint.Offset(OpenSea, 180, 300));
        TaskForce minsk = AtSea(sim, "Minsk Group", GeoPoint.Offset(arg.Position, 90, 100));
        sim.Detection.Update();
        Assert.True(ContactOn(sim, "blue", minsk) == null, "an amphibious group doesn't see Minsk 100 nm off");
    }

    // With the fog of war on, groups within contact range meet only once one side has seen the other.
    // ((1.0.4 contact rings, S3: "A contact opens only at the ring of a side that holds the other group"; "The enemy side holds a group of his
    // when its own sensor picture has it") No longer met unseen (the Rework P1 rule that the enemy may start a fight with any surface group of
    // his it has not detected is replaced), knowing or blind: 90 nm apart and unseen, no contact; inside Frunze's ring and still unseen, none;
    // once red holds DESRON 15, a contact at Frunze's ring, theirs.)
    public static void FogContactsNeedDetection()
    {
        foreach (bool blind in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
            sim.State.EnemyBlind = blind;
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Name != "Frunze Group");
            TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
            TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(OpenSea, 90, 90));
            desron.Route.Clear();
            frunze.Route.Clear();
            sim.State.AiSides.Clear();
            sim.Advance(sim.State.Now.AddMinutes(10));
            string mode = blind ? "blind" : "knowing";
            Assert.True(!sim.State.IntelOf("red").Sees(desron.Id, sim.State.Now) && !sim.State.IntelOf("blue").Sees(frunze.Id, sim.State.Now), "(90 nm apart, unseen)");
            Assert.True(sim.State.PendingEngagement == null, $"{mode}: 90 nm apart, unseen: no contact");
            // (Looked at directly, no sweep in between: the holds are what the test sets.)
            frunze.Position = GeoPoint.Offset(OpenSea, 90, 60);
            sim.State.IntelOf("red").Contacts.Remove(desron.Id);
            sim.State.IntelOf("blue").Contacts.Remove(frunze.Id);
            double ring = sim.Battles.RingAgainst(frunze, desron);
            Assert.True(ring >= 60, $"(60 nm inside Frunze's ring, {ring:0} nm)");
            Assert.True(sim.Battles.Detect() == null, $"{mode}: inside her ring, unseen: no contact");
            sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, LastSeen = sim.State.Now, Count = 1 };
            Engagement contact = sim.Battles.Detect();
            Assert.True(contact != null && contact.TheyOpened && contact.RingMoverId == frunze.Id, $"{mode}: red holds DESRON 15: a contact at Frunze's ring, theirs");
        }
    }

    // ((1.0.4 contact rings, S6.1: "Against a submarine a group uses its own usual ring"; S1: a Soviet submarine group's ring Close, 8 nm) A
    // submarine contact's distance is the ring of whoever holds whom, no longer 25 nm: the boats holding DESRON 15 (it holding nothing) open it
    // only at their own ring (none at 20 nm, one at 7 nm, theirs, a submarine contact); DESRON 15 holding the boats opens it at its own ring
    // (28 nm, well inside it).
    public static void FogSubmarineContactAt25Nm()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Name != "Sovgavan Submarine Brigade");
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        TaskForce kilos = AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(OpenSea, 90, 20));
        desron.Route.Clear();
        kilos.Route.Clear();
        sim.State.AiSides.Clear();
        sim.AI.Memory("red").NextPlan = System.DateTime.MaxValue;   // no orders: the submarines hold
        // (Looked at directly, no sweep in between: the holds are what the test sets.)
        sim.State.IntelOf("red").Contacts.Clear();
        sim.State.IntelOf("blue").Contacts.Clear();
        sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Position = desron.Position, LastSeen = sim.State.Now, Count = 1 };
        double boats = sim.Battles.RingAgainst(kilos, desron);
        Assert.True(boats < 20, $"(the boats' own ring {boats:0} nm)");
        Assert.True(sim.Battles.Detect() == null, "the boats hold DESRON 15 at 20 nm, outside their ring: no contact");
        kilos.Position = GeoPoint.Offset(OpenSea, 90, boats - 1);
        Engagement theirs = sim.Battles.Detect();
        Assert.True(theirs != null && theirs.TheyOpened && theirs.Ranges.Submarine && theirs.Contacts.Contains(kilos), $"{boats - 1:0} nm, inside their ring: a submarine contact, theirs");
        kilos.Position = GeoPoint.Offset(OpenSea, 90, 28);
        sim.State.IntelOf("red").Contacts.Clear();
        sim.State.IntelOf("blue").Contacts[kilos.Id] = new Contact { MoverId = kilos.Id, Kind = ContactKind.Submarine, Position = kilos.Position, LastSeen = sim.State.Now, Count = 1 };
        Engagement his = sim.Battles.Detect();
        Assert.True(his != null && !his.TheyOpened && his.RingMoverId == desron.Id && his.RingNm >= 28 && his.Ranges.Submarine,
                    $"DESRON 15 holds the boats at 28 nm: a contact at its own ring ({his?.RingNm:0} nm)");
    }

    // A lost contact fades on the map: full while fresh, halfway through its memory half shown, gone when forgotten. ((Rework A) A
    // ship's fresh a sixth of an aircraft's: 5 min, 30.)
    public static void LostContactsFade()
    {
        var seen = new System.DateTime(1985, 6, 1, 0, 0, 0);
        double forget = Detection.ForgetAfterHours;
        foreach (ContactKind kind in new[] { ContactKind.Surface, ContactKind.Air })
        {
            var contact = new Contact { LastSeen = seen, Kind = kind };
            double fresh = SideIntel.FreshHoursOf(kind);
            Assert.True(fresh == (kind == ContactKind.Air ? SideIntel.FreshHours : SideIntel.FreshHours / Movement.ShipMapFactor), $"{kind}: fresh {fresh * 60:0} min");
            Assert.True(contact.Visibility(seen.AddHours(fresh * 0.8), forget) == 1 && contact.Visibility(seen.AddHours(fresh * 1.2), forget) < 1, $"{kind}: fresh: full");
            double half = contact.Visibility(seen.AddHours(fresh + (forget - fresh) / 2), forget);
            Assert.InRange(half, 0.49, 0.51, $"{kind}: halfway");
            Assert.True(contact.Visibility(seen.AddHours(forget), forget) == 0, $"{kind}: forgotten: gone");
        }
    }
}
