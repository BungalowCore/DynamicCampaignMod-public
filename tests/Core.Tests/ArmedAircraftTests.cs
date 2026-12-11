using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.24: armed aircraft can simply be used in battle) Aircraft armed and held with READY in AIR OPS are offered on the
// contact screen in the loadout they carry (Battles.ArmedInReach); the ones sent fight, the rest stay armed, and the stock is
// drawn once, when they were armed.
internal static class ArmedAircraftTests
{
    private static Squadron Squadron(CampaignSim sim, string name) => sim.State.Squadrons.First(s => s.Name == name);

    // 4 of Kadena's F-15Cs armed and held, ready now (the arming time skipped: the state UpdateGround leaves them in).
    private static PendingFlight Armed(CampaignSim sim, Squadron eagles, int count = 4)
    {
        PendingFlight pending = sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", count, "Eagle 1", launchWhenReady: false, out string refused);
        Assert.True(pending != null, $"armed: {refused}");
        pending.ReadyAt = sim.State.Now;
        foreach (Airframe a in pending.Airframes)
            a.Status = AirframeStatus.Armed;
        return pending;
    }

    private static Engagement Contact() => new Engagement { Id = 997, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };

    // The flight is offered once armed (not while arming, not a LAUNCH, not beyond the air join range), with its aircraft counted;
    // the idle ones are offered as before, less the armed ones.
    public static void AnArmedFlightIsOfferedInReach()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        Engagement contact = Contact();
        PendingFlight pending = sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 4, "Eagle 1", launchWhenReady: false, out _);
        Assert.True(pending.Airframes.All(a => a.Status == AirframeStatus.Arming) && sim.Battles.ArmedInReach(contact, "blue").Count == 0, "still arming: not offered");

        pending.ReadyAt = sim.State.Now;
        foreach (Airframe a in pending.Airframes)
            a.Status = AirframeStatus.Armed;
        var offered = sim.Battles.ArmedInReach(contact, "blue");
        Assert.True(offered.Count == 1 && offered[0].Pending == pending && offered[0].Squadron == eagles && offered[0].Count == 4, "4 armed F-15Cs offered");
        Assert.True(sim.Battles.AirfieldsInReach(contact, "blue").Single(f => f.Squadron == eagles && f.UnitIni == "usaf_f-15c").Ready == 8, "the idle ones are the other 8");
        Assert.True(sim.Battles.ArmedInReach(contact, "red").Count == 0, "not offered to the other side");

        var far = new Engagement { Id = 996, Point = new GeoPoint(45, 150), PlayerSideId = "blue", EnemySideId = "red" };
        Assert.True(sim.Battles.ArmedInReach(far, "blue").Count == 0, "Kadena is too far from a contact 1,000 nm off");

        pending.LaunchWhenReady = true;
        Assert.True(sim.Battles.ArmedInReach(contact, "blue").Count == 0, "a flight set to launch is no armed flight held");
    }

    // 3 of the 4 sent: they fly in their own loadout, the fourth stays armed and held as a smaller pending flight with its share
    // of the weapons; those sent go to maintenance after.
    public static void SendingPartOfAFlightLeavesTheRestArmed()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        PendingFlight pending = Armed(sim, eagles);
        Engagement contact = Contact();
        int perAircraft = pending.Weapons.Values.Sum() / 4;
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 3, Armed = pending });

        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        List<BattleUnit> sent = plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == "blue").ToList();
        Assert.True(sent.Count == 3 && sent.All(u => u.Armed == pending && u.LoadoutName == "AirToAir"), "3 of the flight in the battle, its loadout");
        sim.Battles.Apply(plan, new HashSet<string>(), 1);

        Assert.True(sim.State.PendingFlights.Contains(pending) && pending.Airframes.Count == 1, "one aircraft stays in the pending flight");
        Assert.True(pending.Airframes.All(a => a.Status == AirframeStatus.Armed) && pending.Weapons.Values.Sum() == perAircraft, "armed and held, with its own share of the weapons");
        Assert.True(sent.Count(u => u.Airframe.Status == AirframeStatus.Maintenance) == 3, "those sent are in maintenance");
        Assert.True(sim.Battles.ArmedInReach(contact, "blue").Single().Count == 1, "the one left is still offered");

        // Everything sent: the flight is gone.
        var all = new Deployment();
        all.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 5, Armed = pending });
        BattlePlan last = sim.Battles.Plan(contact, all);
        Assert.True(last.Units.Count(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == "blue") == 1, "only the one that is left can go");
        sim.Battles.Apply(last, new HashSet<string>(), 1);
        Assert.True(!sim.State.PendingFlights.Contains(pending), "the flight is gone with its last aircraft");
    }

    // The weapons and fuel were drawn when the flight was armed: the battle takes nothing more, gives back what the aircraft sent
    // didn't fire, and what was fired stays spent; standing the rest down afterwards returns exactly its own share.
    public static void ApplyingAnArmedSortieDrawsNoStock()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        BaseStock kadena = sim.State.StockOf("kadena");
        int before = kadena.AmmoOf("AirToAir");
        double fuelBefore = kadena.JetFuelT;
        PendingFlight pending = Armed(sim, eagles);
        int armedAmmo = kadena.AmmoOf("AirToAir"), perAircraft = (before - armedAmmo) / 4;
        double armedFuel = kadena.JetFuelT;
        Assert.True(perAircraft > 0 && fuelBefore > armedFuel, "arming drew the weapons and the fuel");

        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 3, Armed = pending });
        BattlePlan plan = sim.Battles.Plan(Contact(), deployment);
        Assert.True(kadena.AmmoOf("AirToAir") == armedAmmo && kadena.JetFuelT == armedFuel, "planning draws nothing");
        BattleUnit first = plan.Units.First(u => u.Kind == BattleUnitKind.Aircraft);
        var fired = new Dictionary<string, Dictionary<string, int>> { [first.Tag] = new Dictionary<string, int> { ["aam"] = 2 } };
        sim.Battles.Apply(plan, new HashSet<string>(), 1, fired);

        Assert.True(kadena.AmmoOf("AirToAir") == armedAmmo + 3 * perAircraft - 2, $"3 aircraft back with what they didn't fire, 2 missiles spent, nothing taken again: {kadena.AmmoOf("AirToAir")} of {armedAmmo}");
        Assert.True(kadena.JetFuelT == armedFuel, "no fuel taken again");

        sim.Air.Cancel(pending);
        Assert.True(kadena.AmmoOf("AirToAir") == before - 2, $"the one left stood down gives back its own share: {kadena.AmmoOf("AirToAir")} of {before}");
    }

    // An armed aircraft lost in the battle leaves the flight and the squadron, and its weapons aren't given back.
    public static void AnArmedAircraftLostIsGone()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        PendingFlight pending = Armed(sim, eagles);
        BaseStock kadena = sim.State.StockOf("kadena");
        int armedAmmo = kadena.AmmoOf("AirToAir");
        int total = eagles.Airframes.Count;
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2, Armed = pending });
        BattlePlan plan = sim.Battles.Plan(Contact(), deployment);
        BattleUnit lost = plan.Units.First(u => u.Kind == BattleUnitKind.Aircraft);
        var fired = new Dictionary<string, Dictionary<string, int>>();
        sim.Battles.Apply(plan, new HashSet<string> { lost.Tag }, 1, fired);

        Assert.True(eagles.Airframes.Count == total - 1 && !eagles.Airframes.Contains(lost.Airframe), "gone from the squadron");
        Assert.True(pending.Airframes.Count == 2 && !pending.Airframes.Contains(lost.Airframe), "and out of the flight, the two not sent still in it");
        Assert.True(kadena.AmmoOf("AirToAir") > armedAmmo, "the survivor's unfired weapons are back");
    }

    // Planning (the deployment screen's estimate, a battle played or auto-resolved and then avoided or cancelled) changes nothing:
    // only Apply spends the flight.
    public static void PlanningAnArmedSortieChangesNothing()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        BaseStock kadena = sim.State.StockOf("kadena");
        PendingFlight pending = Armed(sim, eagles);
        int ammo = kadena.AmmoOf("AirToAir");
        double fuel = kadena.JetFuelT;
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 4, Armed = pending });
        sim.Battles.Plan(Contact(), deployment);
        sim.Battles.Plan(Contact(), deployment);

        Assert.True(sim.State.PendingFlights.Contains(pending) && pending.Airframes.Count == 4 && pending.Airframes.All(a => a.Status == AirframeStatus.Armed), "the flight is as it was");
        Assert.True(kadena.AmmoOf("AirToAir") == ammo && kadena.JetFuelT == fuel, "the stock is as it was");
        Assert.True(sim.Battles.ArmedInReach(Contact(), "blue").Single().Count == 4, "still offered whole");
    }

    // A flight stood down between the plan and the battle's result (its load given back at once) is taken as an idle sortie, so the
    // stock still comes out right.
    public static void AFlightStoodDownBeforeTheResultIsTakenAsIdle()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        BaseStock kadena = sim.State.StockOf("kadena");
        int before = kadena.AmmoOf("AirToAir");
        PendingFlight pending = Armed(sim, eagles);
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 3, Armed = pending });
        BattlePlan plan = sim.Battles.Plan(Contact(), deployment);
        sim.Air.Cancel(pending);
        sim.Battles.Apply(plan, new HashSet<string>(), 1);
        Assert.True(kadena.AmmoOf("AirToAir") == before, $"taken and given back as an idle sortie: {kadena.AmmoOf("AirToAir")} of {before}");
        Assert.True(!sim.State.PendingFlights.Contains(pending), "no flight left");
    }
}
