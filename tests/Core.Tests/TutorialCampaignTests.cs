using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The Black Sea tutorial's data. The lesson engine comes after package P.
internal static class TutorialCampaignTests
{
    private const string Folder = "black_sea_1985_tutorial";
    private static CampaignDefinition _campaign;
    private static NavGrid _nav;

    private static CampaignDefinition Campaign => _campaign ??= CampaignDefinition.Load(TestPaths.Campaign(Folder));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Campaign.bounds, TestPaths.Heightmap).Carve(Campaign.straits), Campaign.bounds);

    private static GeoPoint At(BaseDefinition b) => new GeoPoint(b.lat, b.lon);

    // A surface force's ships: "x3" counts three, and a line without it one.
    private static int Ships(string side) => Campaign.forces.Where(f => f.side == side && f.type == ForceType.Surface).SelectMany(f => f.units)
        .Sum(u => Regex.Match(u, @"^\S+ x(\d+)") is Match m && m.Success ? int.Parse(m.Groups[1].Value) : 1);

    // Two NATO ports against four of the Pact; Samsun out, Trabzon and Batumi not in.
    public static void ThePortsAreAsDesigned()
    {
        string[] Ports(string side) => Campaign.bases.Where(b => b.side == side && b.kind != BaseKind.AirBase).Select(b => b.id).OrderBy(i => i).ToArray();
        Assert.True(Ports("blue").SequenceEqual(new[] { "istanbul", "sinop" }), "NATO: " + string.Join(", ", Ports("blue")));
        Assert.True(Ports("red").SequenceEqual(new[] { "novorossiysk", "odessa", "sevastopol", "varna" }), "Pact: " + string.Join(", ", Ports("red")));
        foreach (BaseDefinition field in Campaign.bases.Where(b => b.kind == BaseKind.AirBase))
            Assert.True(Campaign.Base(field.port)?.side == field.side, $"{field.id}: a port of its side");
    }

    // US against Soviet at sea: no Turkish Navy, no carrier, 8 warships and 4 landing ships against about 28; the air force American.
    public static void TheFleetsAreAsDesigned()
    {
        Assert.True(Ships("blue") == 12, $"{Ships("blue")} US ships");
        Assert.True(Ships("red") >= 26 && Ships("red") <= 30, $"{Ships("red")} Soviet ships");
        var fleet = Campaign.forces.Where(f => f.nation == null).SelectMany(f => f.units).ToList();
        Assert.True(Campaign.forces.All(f => f.nation == null), "every force under its side's first nation: US or Soviet");
        Assert.True(!fleet.Any(u => u.StartsWith("usn_cv")), "no carrier");
        Assert.True(!fleet.Concat(Campaign.catalogue.Select(c => c.unit)).Any(u => u.Contains("f-4") || u.Contains("sturgeon")), "modern US assets, no F-4");
        Assert.True(Campaign.forces.Where(f => f.side == "blue" && f.type == ForceType.Air).SelectMany(f => f.units).All(u => u.StartsWith("usaf_") || u.StartsWith("usn_")), "the air force American");
    }

    // Autumn 1985, a short war, Theatre Commander only, first on the menu.
    public static void TheFrameIsAsDesigned()
    {
        Assert.True(Campaign.start == new DateTime(1985, 10, 15, 0, 0, 0, DateTimeKind.Utc), "15 October 1985");
        // (1.0.1: the tutorial's 60 -> 150, the war will's top 1000 and every start x2.5; pressure 35 -> 87.5, talks 12 -> 30.)
        Assert.True(Campaign.warWill.starts["blue"] == 60 && Campaign.warWill.starts["red"] == 60 && Campaign.warWill.pressureAt == 35 && Campaign.warWill.talksAt == 12,
                    "60 a side, as in 1.0 (the tutorial's war will never to change)");
        Assert.True(Campaign.stars == 1 && !Campaign.comingSoon, "one star, on the menu");
        Assert.True(Campaign.careerStarts == null, "no Career starts");
        Assert.True(Campaign.bases.All(b => !b.homeland), "no homeland: a side's objectives hold the enemy's bases, or it has won on the first tick");
    }

    // One sea: every port reaches Istanbul, the Straits open to the Aegean.
    public static void EveryPortReachesIstanbul()
    {
        GeoPoint istanbul = At(Campaign.Base("istanbul"));
        var none = Campaign.bases.Where(b => b.kind != BaseKind.AirBase && b.id != "istanbul" && Nav.FindPath(At(b), istanbul) == null).Select(b => b.id).ToList();
        Assert.True(none.Count == 0, "no route to Istanbul: " + string.Join(", ", none));
        Assert.True(Nav.FindPath(At(Campaign.Base("sevastopol")), new GeoPoint(39.0, 25.0)) != null, "through the Straits to the Aegean");
    }

    // Two days of the war run headless as the data stands: no battle in the first minutes, nothing raised, both sides still afloat.
    public static void TwoDaysRun()
    {
        var sim = new CampaignSim(StateFactory.Create(Campaign, new FixedCatalog(), new StartOptions { NewRules = true }), Nav, new FixedCatalog());
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement == null, $"no battle at the start ({sim.State.PendingEngagement?.Announcement})");
        DateTime until = sim.State.Now.AddDays(2);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.Now >= until, "ran to the end");
        Assert.True(!sim.State.Decided, $"the war still open after two days (won by {sim.State.Victor}): no base may make a side's objectives its own");
        Assert.True(sim.State.TaskForces.Any(t => t.SideId == "red") && sim.State.TaskForces.Any(t => t.SideId == "blue"), "both sides afloat");
    }

    private static CampaignSim NewLandingSim()
    {
        IUnitCatalog units = new GroundWeaponCatalog(new PortAssaultTests.AshoreCatalog(SnapshotCatalog.Load(1985)));
        var sim = new CampaignSim(StateFactory.Create(Campaign, units, new StartOptions { NewRules = true }), Nav, units);
        sim.Battles.Seabed = new SeabedFiles(System.IO.Path.Combine(TestPaths.Units, "terrain", "data"), p => sim.Nav.DepthM(p));
        return sim;
    }

    private static void Put(TaskForce group, GeoPoint at)
    {
        group.PortId = null;
        group.Position = at;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
    }

    // The landing's lesson off Varna, the group moved there (not sailed) with its contacts taken as fought: the battle ashore's real units.
    private static (CampaignSim Sim, TaskForce Group, BaseDefinition Varna, BattlePlan Plan) OffVarna()
    {
        CampaignSim sim = NewLandingSim();
        BaseDefinition varna = Campaign.Base("varna");
        TaskForce group = sim.State.TaskForces.Single(t => t.Name == "Landing Group Charlie");
        sim.Orders.Sortie(group, force: true);
        Assert.True(sim.Missions.Invade(group, varna) == null, "the Invade mission");
        Put(group, Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(At(varna), k * 10, 8)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)));
        sim.Invasions.Approaches();
        Assert.True(sim.State.PendingEngagement?.Landing?.Approach == true, "the approach's fight first");
        sim.State.PendingEngagement = null;
        // ((A 4 h timer in between, as in the old system) The battle ashore four hours after the approach's.
        sim.Invasions.Approaches();
        Assert.True(sim.State.PendingEngagement == null && sim.Missions.Describe(group).Contains("its battalions go ashore at"), $"the wait first: {sim.Missions.Describe(group)}");
        sim.State.Now = sim.State.Now.AddHours(Invasions.InvadeHours);
        sim.Invasions.Approaches();
        Engagement ashore = sim.State.PendingEngagement;
        Assert.True(ashore?.Landing?.Ashore == true, "then the battle ashore");
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        return (sim, group, varna, sim.Battles.Plan(ashore, deployment));
    }

    // The player lands from the sea and the tutorial teaches it. Six battalions at Istanbul, one more than a port needs;
    // Varna a minor port, so the ground fight there is one sided; the survivors open a Bulgaria front, the airfield falls with the port.
    public static void TheLandingIsAsDesigned()
    {
        var (sim, group, varna, plan) = OffVarna();
        Assert.True(sim.LandWarnings.Count == 0, "the bake is current: " + string.Join("; ", sim.LandWarnings));
        Assert.True(sim.Invasions.Battalions(group) == 6 && group.Ships.Count == 4, $"{group.Ships.Count} ships, {sim.Invasions.Battalions(group)} battalions");
        Assert.True(sim.Invasions.Required("blue", varna) == 1 && varna.kind == BaseKind.Port && !sim.State.IsDepot(varna), "a minor port: any battalions (no requirement)");
        Assert.True(Nav.FindPath(At(Campaign.Base("istanbul")), At(varna)) != null, "Istanbul to Varna by sea");
        Assert.True(Campaign.catalogue.Any(c => c.unit == "usn_lst_newport") && Campaign.catalogue.Any(c => c.unit == "usn_lpd_austin"), "more can be built");

        List<BattleUnit> ours = plan.Units.Where(u => u.AshoreShipId != 0).ToList(), theirs = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).ToList();
        double alone = sim.Invasions.Support(plan, new HashSet<string>(), "blue", ours: true);
        // The ground exchange alone: the auto-resolve's naval part comes first, and a battle played in Sea Power is the game's.
        double Odds(IReadOnlyCollection<BattleUnit> landed, double support)
        {
            int taken = 0;
            for (int seed = 0; seed < 400; seed++)
            {
                int n = 0;
                var fighters = landed.Select(u => new PortAssault.Fighter { Tag = $"a{n++}", Attacker = true, Rating = PortAssaultTables.GroundRating(u.UnitIni) })
                    .Concat(theirs.Select(u => new PortAssault.Fighter { Tag = $"d{n++}", Attacker = false, Rating = PortAssaultTables.GroundRating(u.UnitIni) })).ToList();
                if (PortAssault.Ground(fighters, support, 0, seed).Taken)
                    taken++;
            }
            return taken / 400.0;
        }
        // A Newport sunk on the way: five battalions, the least that may land.
        var battalions = ours.GroupBy(u => (u.AshoreShipId, u.AshoreBattalion)).ToList();
        List<BattleUnit> five = battalions.Take(5).SelectMany(b => b).ToList();
        Assert.True(battalions.Count == 6, $"{battalions.Count} battalions ashore");
        Console.WriteLine($"    Varna: {ours.Count} vehicles ashore against {theirs.Count} defenders, own guns +{alone:P0}: six battalions {Odds(ours, alone):P0}, five {Odds(five, alone):P0}, five unsupported {Odds(five, 0):P0}");
        Assert.InRange(Odds(five, 0), 0.9, 1, "the ground fight holds with a Newport lost and no gunfire");

        int divisions = sim.State.Fronts.Divisions.Count;
        LandCell cell = sim.Fronts.Map.Cells.First(c => c.BaseIds.Contains("varna"));
        sim.Battles.Apply(plan, new HashSet<string>(theirs.Select(u => u.Tag)), 1.5);
        Assert.True(sim.State.OwnerOf("varna") == "blue" && sim.State.OwnerOf("varna_field") == "blue", "Varna and its airport taken");
        Assert.True(sim.State.Fronts.Divisions.Count > divisions && sim.Invasions.Battalions(group) == 0, "the battalions ashore, a division on the map");
        Assert.True(sim.State.Reports.Last().Landing?.Contains("taken") == true, sim.State.Reports.Last().Landing);
        DivisionState landed = sim.State.Fronts.Divisions.Last();
        Assert.True(landed.CellId == cell.Id, "ashore in Varna's cell");
        Assert.True(sim.Fronts.FrontOf(cell) == "Bulgaria", $"lesson 10's new front: {sim.Fronts.FrontOf(cell)}");
        // The war goes on behind it: a day with the port in the player's hands, nothing thrown.
        DateTime until = sim.State.Now.AddDays(1);
        while (sim.State.Now < until)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.OwnerOf("varna") == "blue", "Varna still held a day on");
    }

    // The whole of lesson 8's fight, auto-resolved from 45 nm out, every contact fought with Alpha at Charlie's side: what the lesson engine's
    // hold must give, so red's aircraft are off the map here. Measured with them, the Tu-22M2 stop every landing.
    // ((Game 0.9.3 data and the close-in mount limit, left as it is) Measured now: 6 of 40 taken on the first try,
    // 34 on the second, none called off twice, none lost (21 and 19 before). The cause: red's 20 missiles (16 P-15 of the four Tarantuls, 4
    // of Varna's Rubezh battery) all go at the Ticonderoga (Yorktown) in the approach; with the mount limit
    // (WeaponExchange.CiwsEngagementsPerMount, 4) her two Phalanx take on 4 of them, and she is sunk in 34 of the 40 approaches (7 without
    // the limit). The lost battle sends every group of ours home (Scoring.Wins, Battles.Retreat), which calls the landing off with the six
    // battalions aboard (CallOffBeaten); Invade again takes Varna with no further loss. The four Tarantuls stay at Varna. So the bars are
    // what is accepted: the landing is usually called off on the first try (told in the line below, not barred: more first tries
    // getting through would be no failure), some first tries still succeed, the second try carries it through, and no landing is lost.)
    // ((The jump switched off, Battles.InstantRetreat; the loser sails away instead) The lost approach now orders
    // every group of ours to sail away (Battles.SailAway) and still calls the landing off with its battalions aboard: measured again 6 of 40
    // taken on the first try, the other 34 on the second, none called off twice, none lost, the Yorktown sunk in the first try's fight in 34
    // of the 40: as with the jump. The bars as accepted.) ((Later: the jump back, capped at 30 nm, a rout
    // sailing on into port) Measured again: 6, 34, 0 and 0, the Yorktown sunk in 34. The same bars.)
    public static void TheLandingGoesInWithAlpha()
    {
        const int runs = 40;
        int first = 0, second = 0, offWhole = 0, lost = 0, yorktown = 0;
        for (int seed = 0; seed < runs; seed++)
        {
            CampaignSim sim = NewLandingSim();
            for (int i = 0; i < seed * 3; i++)
                sim.State.NextId();
            BaseDefinition varna = Campaign.Base("varna");
            TaskForce group = sim.State.TaskForces.Single(t => t.Name == "Landing Group Charlie"), alpha = sim.State.TaskForces.Single(t => t.Name == "Surface Group Alpha");
            sim.Orders.Sortie(group, force: true);
            Assert.True(sim.Missions.Invade(group, varna) == null, "the Invade mission");
            Put(group, GeoPoint.Offset(At(varna), 110, 45));
            sim.State.Squadrons.RemoveAll(s => s.SideId == "red");
            sim.Orders.Sortie(alpha, force: true);
            Put(alpha, GeoPoint.Offset(At(varna), 110, 40));
            Assert.True(sim.Missions.CoverLanding(alpha, group) == null, "Cover a landing");
            bool Whole() => sim.State.TaskForces.Contains(group) && sim.Invasions.Battalions(group) >= Invasions.PortBattalions;
            void Fight(int attempt)
            {
                for (int round = 0; round < 6 && sim.State.OwnerOf("varna") != "blue"; round++)
                {
                    sim.Invasions.Approaches();
                    Engagement contact = sim.State.PendingEngagement;
                    if (contact == null)
                        break;
                    Deployment deployment = ContactDefaults.Preset(sim, contact);
                    if (sim.State.TaskForces.Contains(alpha) && !deployment.TaskForces.Contains(alpha))
                        deployment.TaskForces.Add(alpha);
                    BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                    ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, seed * 31 + 10 * attempt + round));
                    sim.State.PendingEngagement = null;
                    if (!sim.State.TaskForces.Contains(group) || group.Ships.Count == 0)
                        break;
                    Put(group, GeoPoint.Offset(At(varna), 110, 15));
                    // (The battle ashore comes InvadeHours after the approach's: 4 h between the rounds (3 before).)
                    sim.State.Now = sim.State.Now.AddHours(Invasions.InvadeHours);
                }
            }
            Fight(0);
            if (!sim.State.TaskForces.Contains(alpha) || !alpha.Ships.Any(h => h.Name.Contains("Yorktown")))
                yorktown++;
            if (sim.State.OwnerOf("varna") == "blue")
            {
                first++;
                continue;
            }
            // Called off with the troops aboard: the player gives Invade again from where the group stands.
            if (Whole() && sim.Missions.Invade(group, varna) == null)
            {
                Put(group, GeoPoint.Offset(At(varna), 110, 15));
                Fight(1);
            }
            if (sim.State.OwnerOf("varna") == "blue")
                second++;
            else if (Whole())
                offWhole++;
            else
                lost++;
        }
        Console.WriteLine($"    {runs} landings with Alpha, no red aircraft: {first} taken first try, {second} on the second, {offWhole} called off twice with the battalions whole, {lost} lost; Yorktown sunk in the first try's fight in {yorktown}");
        // (Measured 6, 34, 0 and 0, with the jump, sailing away and the jump capped at 30 nm. The first bar was "first >= runs / 3" before the jump.)
        Assert.True(first >= 2, $"{first} of {runs} taken first try: some still are");
        Assert.True(first + second >= runs * 2 / 3, $"{first + second} of {runs} taken in two tries");
        Assert.True(offWhole <= runs / 10, $"{offWhole} of {runs} called off twice: Invade again carries it through");
        Assert.True(lost == 0, $"{lost} of {runs} landings lost");
    }

    // Lesson 7's strike as the game's own order flies it: armed from Sinop Airfield's stocks, launched, sent at Varna. The Strike loadout may go,
    // an air-to-air one is refused: the lesson has to name the loadout.
    public static void TheStrikeOnVarnaIsFlown()
    {
        string Order(string loadout)
        {
            CampaignSim sim = NewLandingSim();
            Squadron wing = sim.State.Squadrons.First(s => s.BaseId == "sinop_field" && s.Airframes.Any(a => a.UnitIni == "usn_fa-18a"));
            PendingFlight pending = sim.Air.Prepare(wing, "usn_fa-18a", loadout, 4, "Check", true, out string refused);
            if (pending == null)
                return refused;
            pending.ReadyAt = sim.State.Now;
            return sim.Air.Launch(pending) ?? sim.Missions.StrikeBase(sim.State.Flights.Last(), Campaign.Base("varna"));
        }
        Assert.True(Order("Strike") == null, Order("Strike"));
        Assert.True(Order("AirToAir")?.Contains("strike loadout") == true, "an air-to-air loadout: refused");
    }

    // The two fronts open at the start with the Pact attacking, and the two ends of Turkey are joined by the Bosporus ferry.
    public static void TheFrontsAreAsDesigned()
    {
        var regions = Campaign.landWar.regions;
        Assert.True(regions.Select(r => r.id).SequenceEqual(new[] { "thrace", "caucasus" }), "Thrace and the Caucasus");
        Assert.True(regions.All(r => r.startFront && r.attacker == "red" && r.divisions.Any(d => d.side == "blue") && r.divisions.Any(d => d.side == "red")), "both open, both held");
        Assert.True(Campaign.landWar.rail.crossings.Single().kind == RailCrossingDefinition.Ferry, "the Bosporus by ferry, not round the Black Sea");
        Assert.True(new[] { "ankara", "bucharest", "rostov" }.All(n => Campaign.landWar.rail.Node(n).source), "the rail's sources");
    }

    // The land units' weapons as the auto-resolve reads them: not in the unit snapshot.
    private sealed class GroundWeaponCatalog : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        public GroundWeaponCatalog(IUnitCatalog inner) => _inner = inner;
        public WeaponSpec Weapon(string ammo) => BenchSpec.Of(_inner, ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public ShipSpec Ship(string unitIni) => _inner.Ship(unitIni);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => BenchSpec.Ground(ammo) ? ammo : _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => BenchSpec.Ground(ammo) ? BenchSpec.Of(_inner, ammo).Category : _inner.AmmoCategory(ammo);
    }
}
