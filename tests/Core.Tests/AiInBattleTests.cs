using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, the AI in battle (the audit's AI package): the AI's fields send
// what a contact still calls for once its aircraft already there are counted (Battles.SortieNeeds); its groups
// start where the campaign map has them, and its ships join a contact of aircraft only when near or sent (Battles.EnemyStart,
// InReach: the battle mirrors the map); each of its groups does in the battle what its campaign task calls for, on deep
// water (BattleOrders.Intent, Plot; the audit's battle orders).
internal static class AiInBattleTests
{
    // The test campaign with red's AI kept from planning and its groups at sea gone.
    private static CampaignSim Still()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        return sim;
    }

    // A contact at `at` with a group of ours of `units` there, deployed.
    private static (Engagement Engagement, Deployment Deployment) ShipsAt(CampaignSim sim, GeoPoint at, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = "TG 70.1", SideId = "blue", Nation = "US", Position = at, SpeedKnots = 20 };
        foreach (string unit in units)
        {
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"TG 70.1 {group.Ships.Count + 1}" };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
        }
        sim.State.TaskForces.Add(group);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(group);
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        return (engagement, deployment);
    }

    // `count` of a squadron's ready aircraft (or new ones of `unitIni`) in the air at `at` in `loadout`, the flight carrying
    // `weapons` in all.
    private static Flight Up(CampaignSim sim, string squadronName, int count, string loadout, GeoPoint at, Dictionary<string, int> weapons, string unitIni = null)
    {
        Squadron squadron = sim.State.Squadrons.Single(s => s.Name == squadronName);
        if (unitIni != null)
            for (int i = 0; i < count; i++)
                squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = unitIni, Status = AirframeStatus.Ready });
        List<Airframe> airframes = squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && (unitIni == null || a.UnitIni == unitIni)).Take(count).ToList();
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"{squadronName} 1", SideId = squadron.SideId, Nation = squadron.SideId == "red" ? "Soviet" : "US", SquadronId = squadron.Id,
            UnitIni = airframes[0].UnitIni, LoadoutName = loadout, Position = at, SpeedKnots = 450, FuelNm = 2000, MaxFuelNm = 2000,
        };
        foreach (Airframe a in airframes)
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        foreach (var weapon in weapons)
            flight.Weapons[weapon.Key] = weapon.Value;
        sim.State.Flights.Add(flight);
        return flight;
    }

    // The test's loadouts: a Backfire's anti-ship one with two air-to-air missiles for itself, an E-3's AEW one (no weapons).
    private static LoadoutSpec[] Loadouts(string unitIni) =>
        unitIni.Contains("tu-22m") ? new[] { new LoadoutSpec { Name = "AntiShipSelfDefence", ReadyUpMinutes = 30, CoolDownMinutes = 180, Weapons = { ["asm"] = 2, ["aam"] = 2 }, FuelKg = 20000 } }
        : unitIni.Contains("e-3") ? new[] { new LoadoutSpec { Name = "AEW", ReadyUpMinutes = 30, CoolDownMinutes = 120, FuelKg = 60000 } }
        : new LoadoutSpec[0];

    // (8 bombers against 1 frigate, F9): a raid of 4 Backfires striking a lone frigate is in the contact, so
    // Knevichi, 150 nm off, sends none more (before, SortieLeast 2 on top of it); the plan holds the raid alone. Its anti-ship
    // missiles spent, its air-to-air ones left, it counts as no raid: 2 again. 2 Backfires at 8 Spruances: the need less those 2.
    public static void ARaidAlreadyThereCallsForNoMore()
    {
        FixedCatalog.ExtraLoadouts = Loadouts;
        try
        {
            var at = new GeoPoint(41.5, 133.5);
            CampaignSim sim = Still();
            var (engagement, deployment) = ShipsAt(sim, at, "usn_ff_knox_84");
            Flight raid = Up(sim, "Backfire Regiment", 4, "AntiShipSelfDefence", GeoPoint.Offset(at, 0, 40), new Dictionary<string, int> { ["asm"] = 8, ["aam"] = 8 });
            engagement.Contacts.Add(raid);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            Assert.True(plan.Units.Count(u => u.Flight == raid) == 4, "(the raid in the battle)");
            Assert.True(sim.Battles.SortieNeeds(plan) == (0, 0) && !plan.Units.Any(u => u.FieldSortie),
                $"a 4-Backfire raid at a lone frigate: none more ({sim.Battles.SortieNeeds(plan)}, {plan.Units.Count(u => u.FieldSortie)} sortied)");
            raid.Weapons["asm"] = 0;
            plan = sim.Battles.Plan(engagement, deployment);
            Assert.True(sim.Battles.SortieNeeds(plan) == (Battles.SortieLeast, 0) && plan.Units.Count(u => u.FieldSortie) == Battles.SortieLeast,
                $"its anti-ship missiles spent, its air-to-air ones left: no raid, 2 ({sim.Battles.SortieNeeds(plan)})");

            CampaignSim big = Still();
            var (contact, ours) = ShipsAt(big, at, Enumerable.Repeat("usn_dd_spruance", 8).ToArray());
            contact.Contacts.Add(Up(big, "Backfire Regiment", 2, "AntiShip", GeoPoint.Offset(at, 0, 40), new Dictionary<string, int> { ["asm"] = 4 }));
            int need = (int)Math.Ceiling(Commander.InterceptShare * 8 * (3 + 4 + 3) / Battles.SortieAntiShipRating);
            Assert.True(need == 10 && big.Battles.SortieNeeds(big.Battles.Plan(contact, ours)) == (need - 2, 0),
                $"2 Backfires at 8 Spruances: {need} needed less those 2 ({big.Battles.SortieNeeds(big.Battles.Plan(contact, ours))})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // (1.0.1 d2-loadouts) Fog on, a whole plan, three groups of ours: one red holds as a contact not identified (its
    // ring the median warship's, BattlePictures.Unknown, where its contact has it), one identified (her class's reach), one red doesn't
    // hold (no ring, no threat axis to it).
    public static void TheFightersKnowOnlyWhatTheirSideHolds()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        GeoPoint sokol = sim.State.Position(sim.State.Base("sokol"));
        var (engagement, deployment) = ShipsAt(sim, GeoPoint.Offset(sokol, 180, 120), "usn_ff_knox_84");
        TaskForce Group(string name, GeoPoint at)
        {
            var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "blue", Nation = "US", Position = at, SpeedKnots = 20 };
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = "usn_ff_knox_84", Name = $"{name} 1" };
            Logistics.Fill(ship, sim.Catalog.Ship("usn_ff_knox_84"));
            group.Ships.Add(ship);
            sim.State.TaskForces.Add(group);
            engagement.Contacts.Add(group);
            deployment.TaskForces.Add(group);
            return group;
        }
        TaskForce unidentified = (TaskForce)engagement.Contacts[0], identified = Group("TG 70.2", GeoPoint.Offset(sokol, 160, 130)), unheld = Group("TG 70.3", GeoPoint.Offset(sokol, 200, 130));
        GeoPoint seen = GeoPoint.Offset(unidentified.Position, 0, 4);
        SideIntel intel = sim.State.IntelOf("red");
        intel.Contacts[unidentified.Id] = new Contact { MoverId = unidentified.Id, Position = seen, LastSeen = sim.State.Now, Identified = false };
        intel.Contacts[identified.Id] = new Contact { MoverId = identified.Id, Position = identified.Position, LastSeen = sim.State.Now, Identified = true };
        intel.Contacts.Remove(unheld.Id);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Battles.KnownOurs known = sim.Battles.KnownOf(plan);
        double standIn = DynamicCampaignMod.Core.BattleAI.BattlePictures.Unknown(sim.State, sim.Catalog, "blue").AawReachNm;
        double knox = DynamicCampaignMod.Core.BattleAI.BattlePictures.AawReachOf(sim.Catalog, "usn_ff_knox_84");
        string Said() => string.Join("; ", known.Sams.Select(s => $"{s.At} {s.Nm:0}"));
        Assert.True(known.Sams.Any(s => GeoPoint.DistanceNm(s.At, seen) < 0.01 && Math.Abs(s.Nm - standIn) < 1e-6), $"held, not identified: the stand-in's {standIn:0} nm where its contact has it ({Said()})");
        Assert.True(known.Sams.Any(s => GeoPoint.DistanceNm(s.At, identified.Position) < 0.01 && Math.Abs(s.Nm - knox) < 1e-6), $"identified: her class's {knox:0} nm ({Said()})");
        List<GeoPoint> unheldAt = plan.Units.Where(u => u.TaskForce == unheld).Select(u => u.Position).ToList();
        Assert.True(unheldAt.Count > 0 && !known.Sams.Any(s => unheldAt.Any(p => GeoPoint.DistanceNm(p, s.At) < 0.01)) && !known.Threats.Any(t => unheldAt.Any(p => GeoPoint.DistanceNm(p, t) < 0.01))
                    && known.Sams.Count == 2, $"not held: no ring, no axis ({Said()})");
    }

    // (1.0.1 d2-loadouts: F-5s with AA sent at a task force) A whole plan, fog off: our frigate 140 nm off Sokol with one
    // of our aircraft 3 nm over her: Sokol's Su-15s sent at it patrol a station outside her SAMs (+10 nm) rather than fly at it into them.
    // Our landing 30 nm off Sokol, none of ours in the air: its defence sorties' fighters escort its own strikers off the field, or patrol a
    // station outside her SAMs; none flies at her.
    public static void FieldFightersKeepOutOfOurShipsSams()
    {
        FixedCatalog.ExtraLoadouts = Loadouts;
        try
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = false);
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
            GeoPoint sokol = sim.State.Position(sim.State.Base("sokol"));
            double sam = DynamicCampaignMod.Core.BattleAI.BattlePictures.AawReachOf(sim.Catalog, "usn_ff_knox_84");
            Assert.True(sam > 0, "(her SAMs known by her class)");
            bool Clear(BattleUnit u, GeoPoint ship) =>
                u.Loop != null && u.Loop.All(p => GeoPoint.DistanceNm(p, ship) > sam)
                && GeoPoint.DistanceNm(GeoPoint.Offset(u.Loop[0], GeoPoint.BearingDeg(u.Loop[0], u.Loop[2]), GeoPoint.DistanceNm(u.Loop[0], u.Loop[2]) / 2), ship)
                   >= sam + DynamicCampaignMod.Core.BattleAI.AirCommander.CapSamMarginNm - 0.01;

            GeoPoint at = GeoPoint.Offset(sokol, 180, 140);
            var (engagement, deployment) = ShipsAt(sim, at, "usn_ff_knox_84");
            deployment.Flights.Add(Up(sim, "2nd Air Wing", 1, "AirToAir", GeoPoint.Offset(at, 0, 3), new Dictionary<string, int> { ["aam"] = 4 }));
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            List<BattleUnit> su15s = plan.Units.Where(u => u.FieldSortie && u.MissionType == "AntiAir").ToList();
            Assert.True(su15s.Count > 0 && su15s.All(u => Clear(u, at)), $"after our aircraft over her: a station outside her SAMs ({string.Join("; ", plan.AiNotes.Where(n => n.Contains("patrols")))})");

            CampaignSim landing = TestWorld.NewSim(c => c.fogOfWar = false);
            landing.AI.Memory("red").NextPlan = landing.AI.Memory("red").NextReact = DateTime.MaxValue;
            landing.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
            GeoPoint off = GeoPoint.Offset(sokol, 180, 30);
            var (approach, ours) = ShipsAt(landing, off, "usn_ff_knox_84");
            approach.Landing = new Landing { BaseId = "sokol", TaskForceId = approach.Contacts[0].Id, AttackerSideId = "blue", Approach = true };
            BattlePlan held = landing.Battles.Plan(approach, ours);
            List<BattleUnit> defence = held.Units.Where(u => u.SideId == "red" && u.Kind == BattleUnitKind.Aircraft && u.MissionType == "AntiAir" && u.Squadron?.BaseId == "sokol").ToList();
            Assert.True(defence.Count > 0, $"(Sokol's fighters up: {string.Join("; ", held.AiNotes)})");
            Assert.True(defence.All(u => u.EscortOf != null || Clear(u, off)) && defence.All(u => u.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, off) > sam),
                        $"its fighters escort its strikers or patrol outside her SAMs, none at her ({string.Join("; ", held.AiNotes.Where(n => n.Contains("fighters")))})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // Fighters likewise: 2 of the AI's Su-15s on CAP in the contact against our 2 F-4EJs off Chitose, Sokol sends none (before,
    // 2 more); their missiles spent, 2. Our unarmed aircraft call up none (unarmed aircraft don't call up fighters): a
    // lone E-3 there (its AEW loadout carries nothing) draws no Su-15; with 4 F-4EJs, 4.
    public static void FightersAlreadyThereAndOurUnarmedAircraft()
    {
        FixedCatalog.ExtraLoadouts = Loadouts;
        try
        {
            var point = new GeoPoint(46.0, 145.5);
            CampaignSim sim = Still();
            Assert.True(GeoPoint.DistanceNm(sim.State.Position(sim.State.Base("sokol")), point) <= 300, "(Sokol within reach)");
            var engagement = new Engagement { Id = sim.State.NextId(), Point = point, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            var deployment = new Deployment();
            Squadron chitose = sim.State.Squadrons.Single(s => s.Name == "2nd Air Wing");
            deployment.Sorties.Add(new AirfieldSortie { Squadron = chitose, UnitIni = "jasdf_f-4ej", LoadoutName = "AirToAir", Count = 2 });
            Flight cap = Up(sim, "Interceptor Regiment", 2, "AirToAir", GeoPoint.Offset(point, 0, 30), new Dictionary<string, int> { ["aam"] = 8 });
            engagement.Contacts.Add(cap);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            Assert.True(plan.Units.Count(u => u.Flight == cap) == 2 && sim.Battles.SortieNeeds(plan) == (0, 0) && !plan.Units.Any(u => u.FieldSortie),
                $"2 on CAP against our 2: none more ({sim.Battles.SortieNeeds(plan)})");
            cap.Weapons["aam"] = 0;
            plan = sim.Battles.Plan(engagement, deployment);
            Assert.True(sim.Battles.SortieNeeds(plan) == (0, 2) && plan.Units.Count(u => u.FieldSortie && u.UnitIni == "wp_su-15") == 2,
                $"their missiles spent: 2 ({sim.Battles.SortieNeeds(plan)})");

            CampaignSim lone = Still();
            var awacs = new Engagement { Id = lone.State.NextId(), Point = point, At = lone.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
            var sentry = new Deployment();
            sentry.Flights.Add(Up(lone, "2nd Air Wing", 1, "AEW", point, new Dictionary<string, int>(), unitIni: "usaf_e-3"));
            BattlePlan alone = lone.Battles.Plan(awacs, sentry);
            // (What a flight really carries must not show through the fog, so every aircraft of ours counts, armed or not.)
            Assert.True(alone.Units.Any(u => u.UnitIni == "usaf_e-3") && lone.Battles.SortieNeeds(alone) == (0, Battles.SortieLeast),
                $"a lone E-3 calls up what any lone aircraft does ({lone.Battles.SortieNeeds(alone)})");
            sentry.Sorties.Add(new AirfieldSortie { Squadron = lone.State.Squadrons.Single(s => s.Name == "2nd Air Wing"), UnitIni = "jasdf_f-4ej", LoadoutName = "AirToAir", Count = 4 });
            BattlePlan escorted = lone.Battles.Plan(awacs, sentry);
            Assert.True(lone.Battles.SortieNeeds(escorted) == (0, 5), $"with 4 F-4EJs: 5 ({lone.Battles.SortieNeeds(escorted)})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // --- Where the enemy starts (the battle mirrors the map) ---

    // Open sea, the Philippine Sea far from land, beyond 300 nm of red's fields.
    internal static readonly GeoPoint FarOut = new GeoPoint(25, 135);
    // North-west of Okinawa, between it and Ie-jima: coastal waters (BattleTests.OffOkinawa).
    private static readonly GeoPoint OffOkinawa = new GeoPoint(26.6, 127.5);

    // The test campaign, without the fog unless asked, red's AI kept from planning; nothing at sea but what a test puts there.
    internal static CampaignSim Calm(bool fog = false)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        return sim;
    }

    internal static TaskForce AtSea(CampaignSim sim, string name, GeoPoint position)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.Name == name);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = position;
        group.Route.Clear();
        return group;
    }

    // A contact between `contacts` (ours first), halfway between the first two, with the ranges of its waters unless given.
    internal static Engagement Meet(CampaignSim sim, ContactRanges ranges, params Mover[] contacts)
    {
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(contacts[0].Position, contacts[1].Position), At = sim.State.Now,
                                          PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Ranges = ranges ?? sim.Battles.RangesAt(engagement.Point);
        engagement.Contacts.AddRange(contacts);
        return engagement;
    }

    internal static Deployment Deploy(TaskForce ours)
    {
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        return deployment;
    }

    private static GeoPoint Leader(BattlePlan plan, TaskForce group) => plan.Units.First(u => u.TaskForce == group && u.ShipIndex == 0).Position;

    private static double Turned(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);

    // (0.23) An enemy group not in the contact starts where the campaign map has it: the Frunze Group 120 nm from our
    // DESRON 15, in its fight with the East Sea Fleet's destroyers, within 1 nm of its campaign position (before, a random point
    // of its area, up to 40 nm off). 20 nm from it, inside the close minimum, it is pushed out to 40 nm along its own bearing.
    // Every enemy ship starts on water.
    public static void GroupsNotInTheContactStartWhereTheyAre()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce destroyers = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(FarOut, 0, 90));
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 120, 120));
        Engagement engagement = Meet(sim, null, desron, destroyers);
        Assert.True(engagement.Ranges == ContactRanges.OpenSea && sim.Battles.InReach(engagement, "red").Contains(frunze), "(open sea; the Frunze Group joins)");
        BattlePlan plan = sim.Battles.Plan(engagement, Deploy(desron));
        Assert.True(GeoPoint.DistanceNm(Leader(plan, frunze), frunze.Position) < 1, $"where it is: {GeoPoint.DistanceNm(Leader(plan, frunze), frunze.Position):0.0} nm off");
        Assert.True(plan.Units.Where(u => u.SideId == "red" && u.TaskForce != null).All(u => TestWorld.Nav.IsNavigable(u.Position)), "on water");

        frunze.Position = GeoPoint.Offset(FarOut, 120, 20);
        engagement = Meet(sim, null, desron, destroyers);
        plan = sim.Battles.Plan(engagement, Deploy(desron));
        GeoPoint start = Leader(plan, frunze);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(desron.Position, start) - ContactRanges.OpenSea.CloseMinNm) < 1 && Turned(GeoPoint.BearingDeg(desron.Position, start), 120) < 1,
                    $"20 nm off: pushed out to 40 nm on its bearing ({GeoPoint.DistanceNm(desron.Position, start):0.0} nm, {GeoPoint.BearingDeg(desron.Position, start):0}°)");
    }

    // (0.23) The group in contact keeps its real bearing from our nearest group, its real distance held between the
    // contact's close ranges: approached from 8 bearings, inside the band, in it and beyond it. In open sea exactly; in coastal
    // waters (Okinawa and Ie-jima about) on water, in the band and on its bearing give or take what Afloat moves a group off a
    // shoal (up to 6 nm: a few degrees), along it past land; where it is when that is in the band.
    public static void TheGroupInContactKeepsItsBearing()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce destroyers = AtSea(sim, "East Sea Fleet Destroyer Flotilla", FarOut);
        int coastalProbes = 0;
        foreach (var (where, ranges) in new[] { (FarOut, ContactRanges.OpenSea), (OffOkinawa, ContactRanges.Coastal) })
            for (int bearing = 0; bearing < 360; bearing += 45)
                foreach (double nm in new[] { ranges.CloseMinNm / 2, (ranges.CloseMinNm + ranges.CloseMaxNm) / 2, ranges.CloseMaxNm + 20 })
                {
                    GeoPoint ours = GeoPoint.Offset(where, bearing, nm);
                    if (!TestWorld.Nav.IsOpenWater(ours))
                        continue;
                    desron.Position = ours;
                    destroyers.Position = where;
                    BattlePlan plan = sim.Battles.Plan(Meet(sim, ranges, desron, destroyers), Deploy(desron));
                    GeoPoint start = Leader(plan, destroyers);
                    double off = GeoPoint.DistanceNm(ours, start), turned = Turned(GeoPoint.BearingDeg(ours, start), GeoPoint.BearingDeg(ours, where));
                    double expected = Math.Max(ranges.CloseMinNm, Math.Min(ranges.CloseMaxNm, nm));
                    string probe = $"{ranges.Waters}, from {bearing}° at {nm:0} nm: {off:0.0} nm, turned {turned:0}°";
                    Assert.True(TestWorld.Nav.IsNavigable(start), $"{probe}: on water");
                    if (ranges == ContactRanges.OpenSea)
                    {
                        Assert.True(Math.Abs(off - expected) < 1 && turned < 1, $"{probe}, expected {expected:0} nm on its bearing");
                        continue;
                    }
                    coastalProbes++;
                    Assert.True(off >= ranges.CloseMinNm - Battles.AfloatSearchNm && off <= ranges.CloseMaxNm + Battles.AfloatSearchNm && turned <= 15, $"{probe}: in the band");
                    if (nm == expected && TestWorld.Nav.IsOpenWater(where))
                        Assert.True(GeoPoint.DistanceNm(start, where) < 1, $"{probe}: where it is");
                }
        Assert.True(coastalProbes >= 8, $"(coastal probes: {coastalProbes})");
    }

    // (0.23: a carrier pair's band 60-120 nm) A carrier pair's enemy starts no nearer than 60 nm, room for the
    // aircraft: the Kitty Hawk meeting the East Sea Fleet's destroyers 30 nm off, they start 60 nm off on their bearing; 110 nm
    // off, where they are.
    public static void ACarrierPairStarts60To120NmOff()
    {
        Assert.True(ContactRanges.OpenSea.WithCarrier().CloseMinNm == 60 && ContactRanges.Coastal.WithCarrier().CloseMinNm == 60
                    && ContactRanges.Coastal.WithCarrier().CloseMaxNm == 120 && ContactRanges.OpenSea.WithSubmarine().WithCarrier().CloseMinNm == ContactRanges.SubmarineCloseMinNm,
                    "60-120 nm wherever the waters; a submarine's own");
        foreach (double nm in new double[] { 30, 110 })
        {
            CampaignSim sim = Calm();
            TaskForce carrier = AtSea(sim, "CVBG Kitty Hawk", FarOut);
            TaskForce destroyers = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(FarOut, 90, nm));
            Engagement engagement = sim.Battles.Detect();
            Assert.True(engagement != null && engagement.Ranges.Carrier && engagement.Ranges.CloseMinNm == 60, $"(a carrier contact at {nm:0} nm)");
            GeoPoint start = Leader(sim.Battles.Plan(engagement, Deploy(carrier)), destroyers);
            double off = GeoPoint.DistanceNm(FarOut, start);
            Assert.True(Math.Abs(off - Math.Max(60, nm)) < 1 && Turned(GeoPoint.BearingDeg(FarOut, start), 90) < 1, $"met {nm:0} nm off: starts {off:0.0} nm off");
        }
    }

    // (0.23: an AI task force joins an air-only contact only within contact range or when tasked at a unit in it)
    // Two Su-15s in contact with our DESRON 15: the Frunze Group 150 nm off stays out of it (before, every group within 200
    // nm joined, unseen, at the edge of the battle); 90 nm off, within the contact's 100 nm of DESRON 15, it joins; 150 nm off but
    // sent after DESRON 15, it joins, starting where it is. A contact of ships on both sides draws it from 150 nm as before.
    public static void ShipsJoinAnAirContactOnlyWhenNearOrSent()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        Flight cap = Up(sim, "Interceptor Regiment", 2, "AirToAir", GeoPoint.Offset(FarOut, 0, 40), new Dictionary<string, int> { ["aam"] = 8 });
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 180, 150));
        Engagement engagement = Meet(sim, null, desron, cap);
        Assert.True(engagement.Ranges == ContactRanges.OpenSea && GeoPoint.DistanceNm(frunze.Position, engagement.Point) <= engagement.Ranges.SurfaceJoinNm, "(within the join range)");
        Assert.True(!sim.Battles.InReach(engagement, "red").Contains(frunze), "150 nm off a contact of aircraft: not in it");

        frunze.Position = GeoPoint.Offset(FarOut, 180, 90);
        Assert.True(sim.Battles.InReach(engagement, "red").Contains(frunze), "90 nm off: within contact range, in it");

        frunze.Position = GeoPoint.Offset(FarOut, 180, 150);
        sim.AI.Memory("red").Tasks.Add(new InterceptTask { MoverId = frunze.Id, TargetId = desron.Id, Since = sim.State.Now, Why = "intercepting a threat to our bases" });
        Assert.True(sim.Battles.InReach(engagement, "red").Contains(frunze), "sent after DESRON 15: in it");
        BattlePlan plan = sim.Battles.Plan(engagement, Deploy(desron));
        Assert.True(GeoPoint.DistanceNm(Leader(plan, frunze), frunze.Position) < 1, "where it is");

        sim.AI.Memory("red").Tasks.Clear();
        TaskForce destroyers = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(FarOut, 0, 60));
        Assert.True(sim.Battles.InReach(Meet(sim, null, desron, destroyers), "red").Contains(frunze), "ships on both sides: from the join range, as before");
    }

    // (0.23, the critic: "A1.2 can start a stale contact outside its drawn area") Under the fog, the Frunze Group in contact with
    // DESRON 15, last seen 4 h ago 20 nm west of where it is, sailing west at 15 kn: the DEPLOY tab draws it where it is believed,
    // dead-reckoned 80 nm west of it (ContactBriefing.Believed, 43 nm across). It starts where it really is, outside that area: the
    // area stays what our sensors know (the truth would tell more), and its tile says it is only believed there, from an old fix.
    // ((Rework A) Last seen 40 min ago: at 6 x 15 kn on the map it has run the 60 nm it ran in 4 h; a ship's fix is fresh 2.5 min.)
    public static void AStaleContactStartsWhereItIsNotWhereBelieved()
    {
        CampaignSim sim = Calm(fog: true);
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 0, 80));
        var contact = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = GeoPoint.Offset(frunze.Position, 270, 20), LastSeen = sim.State.Now.AddMinutes(-40),
                                    Count = frunze.Ships.Count, Identified = true, CourseDeg = 270, SpeedKnots = 15 };
        sim.State.IntelOf("blue").Contacts[frunze.Id] = contact;
        Engagement engagement = Meet(sim, null, desron, frunze);
        var (centre, radius) = ContactBriefing.Believed(sim, engagement, frunze, contact);
        // ((F5) Reckoned on at 3 x 15 kn for 40 min, 30 nm west of its fix (60 at 6x): 50 nm off, within 34 nm.)
        Assert.True(Math.Abs(GeoPoint.DistanceNm(centre, frunze.Position) - 50) < 1 && Math.Abs(radius - 34) < 0.5, $"(believed {GeoPoint.DistanceNm(centre, frunze.Position):0} nm off, within {radius:0} nm)");
        GeoPoint start = Leader(sim.Battles.Plan(engagement, Deploy(desron)), frunze);
        Assert.True(GeoPoint.DistanceNm(start, frunze.Position) < 1 && GeoPoint.DistanceNm(start, centre) > radius, "where it is, outside the area drawn");
        Assert.True(ContactBriefing.AreaStatus(sim.State.Now, contact, radius) == "believed within 34 nm, last fix 40 min ago", ContactBriefing.AreaStatus(sim.State.Now, contact, radius));
        contact.LastSeen = sim.State.Now.AddMinutes(-2);
        Assert.True(ContactBriefing.AreaStatus(sim.State.Now, contact, 25) == "somewhere within 25 nm" && ContactBriefing.AreaStatus(sim.State.Now, null, 25) == "somewhere within 25 nm",
                    "a fresh contact, or none under no fog: somewhere within");
    }

    // --- What each AI group does in the battle (the audit's battle orders) ---

    // West of Okinawa, the island and its shoals to the south-east of it.
    private static readonly GeoPoint OffOkinawasWestCoast = new GeoPoint(26.3, 127.55);

    // `group` given `task` by red's AI (null: none), any it had dropped.
    internal static void Tasked(CampaignSim sim, TaskForce group, AiTask task)
    {
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == group.Id);
        if (task == null)
            return;
        task.MoverId = group.Id;
        task.Since = sim.State.Now;
        sim.AI.Memory("red").Tasks.Add(task);
    }

    internal static BattleUnit LeaderOf(BattlePlan plan, TaskForce group) => plan.Units.First(u => u.TaskForce == group && u.ShipIndex == 0);

    // A way's every leg open water at `depth` (at every 1 % of it), but within 3 nm of its start (out of a shoal).
    internal static void DeepAllAlong(List<GeoPoint> way, string what, int depth = NavGrid.OpenWaterDepthM)
    {
        for (int i = 1; i < way.Count; i++)
            for (double t = 0; t <= 1.0001; t += 0.01)
            {
                var p = new GeoPoint(way[i - 1].Lat + (way[i].Lat - way[i - 1].Lat) * t, way[i - 1].Lon + (way[i].Lon - way[i - 1].Lon) * t);
                Assert.True(TestWorld.Nav.IsOpenWater(p, depth) || GeoPoint.DistanceNm(p, way[0]) <= 3, $"{what}: leg {i} in shallow water at {p}");
            }
    }

    // `group` leaves the battle: its way ends on open water at least 10 nm beyond where it counts as gone (110 nm from every one of
    // our units, and 10 farther than it started); with every ship of it there, the enemy is gone (BattleExit.EnemyGone), where it
    // starts not.
    private static void LeavesTheBattle(BattlePlan plan, TaskForce group, string what)
    {
        BattleUnit leader = LeaderOf(plan, group);
        Assert.True(leader.Loop == null && leader.Path?.Count > 0, $"{what}: a way out, no loop");
        GeoPoint end = leader.Path[leader.Path.Count - 1];
        List<GeoPoint> ours = plan.Units.Where(u => u.SideId == "blue").Select(u => u.Position).ToList();
        double started = ours.Min(o => GeoPoint.DistanceNm(o, leader.Position)), nearest = ours.Min(o => GeoPoint.DistanceNm(o, end));
        Assert.True(TestWorld.Nav.IsOpenWater(end) && nearest >= Math.Max(BattleExit.GoneNm, started + BattleExit.DrawnOffMarginNm) + BattleOrders.ClearNm - 0.01,
                    $"{what}: ends on open water {nearest:0} nm from the nearest of ours (started {started:0} nm off)");
        var none = new HashSet<string>();
        Assert.True(!BattleExit.EnemyGone(plan, plan.Units.ToDictionary(u => u.Tag, u => u.Position), none), $"{what}: (in the fight where it starts)");
        Assert.True(BattleExit.EnemyGone(plan, plan.Units.ToDictionary(u => u.Tag, u => u.TaskForce == group ? end : u.Position), none), $"{what}: gone there");
    }

    // (0.23, the audit's battle orders) A group on station holds: its leader starts on a racetrack
    // 6 nm either side of where it starts, across the bearing of our nearest group, on open water (no way to it), and heads for its
    // first point; its escorts follow it, holding too, at Ahead Standard. On a blockade it charges once its side detects us; on a
    // coastal patrol it doesn't. West of Okinawa, our group to the north, straight across would cross the shoals: its racetrack is
    // turned off them, on open water all along.
    public static void HoldingGroupsCircleWhereTheyStart()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
        Tasked(sim, frunze, new StationTask { Point = frunze.Position });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, frunze);
        List<BattleUnit> group = plan.Units.Where(u => u.TaskForce == frunze).ToList();
        Assert.True(group.Count == 4 && group.All(u => u.Intent == BattleIntent.Hold && !u.Charges && u.Telegraph == BattleOrders.AheadStandard), "on station: it holds, at Ahead Standard");
        Assert.True(leader.Path?.Count == 0 && leader.Loop?.Count == 2, "it starts on its racetrack");
        double toUs = GeoPoint.BearingDeg(leader.Position, LeaderOf(plan, desron).Position), leg = GeoPoint.BearingDeg(leader.Loop[0], leader.Loop[1]);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(leader.Loop[0], leader.Loop[1]) - 2 * BattleOrders.HoldHalfNm) < 0.1
                    && GeoPoint.DistanceNm(GeoPoint.Midpoint(leader.Loop[0], leader.Loop[1]), leader.Position) < 0.5, "6 nm either side of where it starts");
        Assert.True(Turned(leg, toUs + 90) < 1 || Turned(leg, toUs - 90) < 1, $"across our bearing (its legs {leg:0}°, us {toUs:0}°)");
        Assert.True(TestWorld.Nav.DeepLine(leader.Loop[0], leader.Loop[1]), "on open water");
        Assert.True(leader.Waypoint is GeoPoint first && first.Equals(leader.Loop[0]) && group.Where(u => u != leader).All(u => u.Waypoint == null && u.Path == null && u.Loop == null),
                    "heading for its first point, its escorts following");

        Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => u.Intent == BattleIntent.Hold && u.Charges), "on a blockade: it holds, and charges once its side detects us");
        Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Coastal });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => u.Intent == BattleIntent.Hold && !u.Charges), "on a coastal patrol: it holds");

        frunze.Position = OffOkinawasWestCoast;
        desron.Position = GeoPoint.Offset(OffOkinawasWestCoast, 0, 45);
        Tasked(sim, frunze, new StationTask { Point = frunze.Position });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        toUs = GeoPoint.BearingDeg(leader.Position, LeaderOf(plan, desron).Position);
        Assert.True(!TestWorld.Nav.DeepLine(GeoPoint.Offset(leader.Position, toUs + 90, BattleOrders.HoldHalfNm), GeoPoint.Offset(leader.Position, toUs - 90, BattleOrders.HoldHalfNm)),
                    "(straight across our bearing, the shoals)");
        Assert.True(leader.Loop?.Count == 2 && TestWorld.Nav.DeepLine(leader.Loop[0], leader.Loop[1]), "off Okinawa: its racetrack on open water all along");
    }

    // (0.23, the audit's battle orders) A group on a course of no task is in transit: on along its course 60 nm, then on out of the
    // battle; one heading home withdraws, straight away from us. Each ends on open water beyond where it counts as gone, with no loop
    // (LeavesTheBattle). West of Okinawa, our group to the north-west, straight away from it crosses the island: its way round is
    // deep all along. In the inner Seto Inland Sea, with no deep way out, it holds where it is.
    public static void TransitAndWithdrawalLeaveTheBattleOnDeepWater()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
        Tasked(sim, frunze, null);
        Assert.True(sim.Orders.SetCourse(frunze, GeoPoint.Offset(frunze.Position, 0, 150), append: false) == null, "(a course north)");
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, frunze);
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => u.Intent == BattleIntent.Transit && u.Telegraph == BattleOrders.AheadStandard), "a course of no task: in transit");
        Assert.True(leader.Path?.Count >= 2 && Math.Abs(GeoPoint.DistanceNm(leader.Position, leader.Path[0]) - BattleOrders.TransitCourseNm) < 1
                    && Turned(GeoPoint.BearingDeg(leader.Position, leader.Path[0]), 0) < 1, "on along its course for 60 nm");
        Assert.True(leader.Waypoint is GeoPoint first && first.Equals(leader.Path[0]), "heading for its first point");
        LeavesTheBattle(plan, frunze, "in transit");
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => !u.Retreats && u.Anchor == null), "in transit: it doesn't run");

        Tasked(sim, frunze, new ReturnTask());
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        Assert.True(leader.Intent == BattleIntent.Withdraw, "returning to base: it withdraws");
        Assert.True(Turned(GeoPoint.BearingDeg(leader.Position, leader.Path[0]), GeoPoint.BearingDeg(LeaderOf(plan, desron).Position, leader.Position)) < 1, "straight away from us");
        LeavesTheBattle(plan, frunze, "withdrawing");
        // (0.23) It runs on that way once the AI knows of us, for its end; in transit it doesn't run.
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => u.Retreats && u.Anchor is GeoPoint a && a.Equals(leader.Path[leader.Path.Count - 1])),
                    "withdrawing: it runs for the end of its way");

        frunze.Position = OffOkinawasWestCoast;
        desron.Position = GeoPoint.Offset(OffOkinawasWestCoast, 300, 45);
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        GeoPoint start = leader.Position;
        double away = GeoPoint.BearingDeg(LeaderOf(plan, desron).Position, start);
        Assert.True(Enumerable.Range(1, 40).Any(i => !TestWorld.Nav.IsWater(GeoPoint.Offset(start, away, i * 2))), "(straight away from us is across Okinawa)");
        DeepAllAlong(new[] { start }.Concat(leader.Path).ToList(), "round Okinawa");
        LeavesTheBattle(plan, frunze, "withdrawing round Okinawa");
        // (0.23: groups starting in enclosed bays still get a way out) In Tokyo Bay, us in
        // Sagami Bay: out by the Uraga channel (SeaWays.ChannelNm), not held in the bay.
        frunze.Position = new GeoPoint(35.45, 139.8);
        desron.Position = new GeoPoint(34.9, 139.3);
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        LeavesTheBattle(plan, frunze, "withdrawing out of Tokyo Bay");
        frunze.Position = new GeoPoint(34.07, 133.3);
        desron.Position = new GeoPoint(34.35, 133.75);
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        Assert.True(leader.Intent == BattleIntent.Withdraw && leader.Loop?.Count >= 1 && leader.Path.Count == 0 && TestWorld.Nav.IsOpenWater(leader.Loop[0]),
                    $"in the inner Seto Inland Sea: no deep way out, it holds where it is ({leader.Path.Count} points, loop {leader.Loop?.Count})");
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => !u.Retreats && u.Anchor == null), "(0.23) and doesn't run");
    }

    // (0.23: ships should not run aground in the first place; a player: an enemy landing group "headed straight
    // north", onto the Korean coast, and ran aground) An enemy group going home west of Tsushima, our submarines south of it: straight
    // away from them is onto the Korean coast, and so is a straight leg for where it runs (the game's own retreat sailed one). Its
    // ships run for its anchor at the end of its way out, every leg of it on deep water round the coast, out of the fight; in the
    // mission they go at flank speed on that way, from the start their leader's waypoints, not on a straight leg (no retreat of the
    // game's, no waypoints in their trigger).
    public static void ARetreatFromTheKoreaStraitKeepsToDeepWater()
    {
        CampaignSim sim = Calm();
        var at = new GeoPoint(34.55, 128.95);
        TaskForce subs = AtSea(sim, "Submarine Flotilla 1", GeoPoint.Offset(at, 180, 15));
        TaskForce landing = AtSea(sim, "East Sea Fleet Destroyer Flotilla", at);
        Tasked(sim, landing, new InvasionTask { BaseId = "sasebo", Homeward = true });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, subs, landing), Deploy(subs));
        BattleUnit leader = LeaderOf(plan, landing);
        GeoPoint start = leader.Position, ours = LeaderOf(plan, subs).Position;
        double away = GeoPoint.BearingDeg(ours, start);
        Assert.True(Enumerable.Range(1, 40).Any(i => !TestWorld.Nav.IsWater(GeoPoint.Offset(start, away, i))), $"(straight away from our submarines, {away:0}°, is onto the Korean coast)");
        Assert.True(leader.Intent == BattleIntent.Withdraw && leader.Loop == null && leader.Path?.Count >= 2, $"going home: a way out ({leader.Path?.Count} points)");
        GeoPoint anchor = leader.Path[leader.Path.Count - 1];
        Assert.True(plan.Units.Where(u => u.TaskForce == landing).All(u => u.Retreats && u.Anchor is GeoPoint a && a.Equals(anchor) && u.Run == null), "its ships run for the end of its way");
        Assert.True(Enumerable.Range(1, 99).Any(i => !TestWorld.Nav.IsWater(new GeoPoint(start.Lat + (anchor.Lat - start.Lat) * i / 100, start.Lon + (anchor.Lon - start.Lon) * i / 100))),
                    "(a straight leg there would cross land)");
        DeepAllAlong(new[] { start }.Concat(leader.Path).ToList(), "its way out");
        LeavesTheBattle(plan, landing, "going home from the Korea Strait");

        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcm-tests", "korea");
        try
        {
            Dictionary<string, Dictionary<string, string>> ini = AirfieldsInBattleTests.Ini(DynamicCampaignMod.Game.Battle.MissionWriter.Write(plan, "Korea Strait", folder, new MissionWriterTests.Stores()));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            Dictionary<string, string> withdraws = ini.Values.Single(s => s.TryGetValue("Name", out string n) && n == landing.Name + DynamicCampaignMod.Game.Battle.MissionWriter.Withdrawing);
            Assert.True(withdraws["Action_UnitTelegraph"] == "5" && !withdraws.ContainsKey("Action_UnitWaypoints") && !ini.Values.Any(s => s.ContainsKey("Action_UnitsRetreat"))
                        && ini[SectionOf(leader)]["Waypoints"].Split('|').Length == leader.Path.Count,
                        $"at flank speed on its way, not on a straight leg ({ini[SectionOf(leader)]["Waypoints"]})");
        }
        finally
        {
            if (System.IO.Directory.Exists(folder))
                System.IO.Directory.Delete(folder, recursive: true);
        }
    }

    // (0.23, the audit's battle orders: all submarine boxes hold) A group of submarines on a box off a port holds, and
    // doesn't charge, at Ahead Slow, its racetrack on water deep enough for it (30 m); in transit at Ahead Half, its way as deep.
    public static void SubmarinesHoldSlowOnDeeperWater()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", OffOkinawasWestCoast);
        TaskForce kilos = AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(OffOkinawasWestCoast, 0, 40));
        Tasked(sim, kilos, new LaneTask { Kind = LaneTask.SubBlockade });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, kilos), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, kilos);
        List<BattleUnit> boats = plan.Units.Where(u => u.TaskForce == kilos).ToList();
        Assert.True(boats.Count == 2 && boats.All(u => u.Kind == BattleUnitKind.Submarine && u.Intent == BattleIntent.Hold && !u.Charges && u.Telegraph == BattleOrders.AheadSlow),
                    "on a submarine blockade: it holds at Ahead Slow, no charge");
        Assert.True(leader.Loop?.Count == 2 && TestWorld.Nav.DeepLine(leader.Loop[0], leader.Loop[1], NavGrid.SubmarineDepthM), "its racetrack on 30 m water");
        Assert.True(boats.All(u => u.Loop?.Count == 2 && TestWorld.Nav.DeepLine(u.Loop[0], u.Loop[1], NavGrid.SubmarineDepthM)
                                   && GeoPoint.DistanceNm(GeoPoint.Midpoint(u.Loop[0], u.Loop[1]), u.Position) < 0.5),
                    "each boat sails alone: its own racetrack where it starts");

        Tasked(sim, kilos, null);
        Assert.True(sim.Orders.SetCourse(kilos, GeoPoint.Offset(kilos.Position, 20, 150), append: false) == null, "(a course)");
        plan = sim.Battles.Plan(Meet(sim, null, desron, kilos), Deploy(desron));
        leader = LeaderOf(plan, kilos);
        Assert.True(plan.Units.Where(u => u.TaskForce == kilos).All(u => u.Intent == BattleIntent.Transit && u.Telegraph == BattleOrders.AheadHalf), "in transit at Ahead Half");
        DeepAllAlong(new[] { leader.Position }.Concat(leader.Path).ToList(), "the submarines' way", NavGrid.SubmarineDepthM);
        LeavesTheBattle(plan, kilos, "submarines in transit");
    }

    // `unit`'s loop: a search box round `centre`, square, at most `side` and at least half the search box's side a side, its corners
    // in turn, open water all round at `depth`, and from its way's end to its first corner.
    private static void SearchesRound(BattleUnit unit, GeoPoint centre, double side, string what, int depth = NavGrid.OpenWaterDepthM)
    {
        List<GeoPoint> box = unit.Loop;
        Assert.True(box?.Count == 4, $"{what}: a search box ({box?.Count} points)");
        Assert.True(TestWorld.Nav.DeepLine(unit.Path.Count > 0 ? unit.Path[^1] : unit.Position, box[0], depth), $"{what}: on open water from its way's end to its first corner");
        double off = GeoPoint.DistanceNm(box[0], centre), across = off * Math.Sqrt(2);
        Assert.True(box.All(c => Math.Abs(GeoPoint.DistanceNm(c, centre) - off) < 0.05) && across <= side + 0.05 && across >= BattleOrders.SearchBoxNm / 2 - 0.05,
                    $"{what}: round where we start, {across:0.0} nm a side");
        for (int i = 0; i < 4; i++)
        {
            GeoPoint a = box[i], b = box[(i + 1) % 4];
            Assert.True(Math.Abs(GeoPoint.DistanceNm(a, b) - across) < 0.1 && TestWorld.Nav.DeepLine(a, b, depth), $"{what}: its side {i + 1} square, on open water");
        }
    }

    // (0.23, the audit's battle orders: attack groups "radiate and search") A group sent after
    // DESRON 15 attacks: on deep water to where DESRON 15 starts, then round a box 8 nm a side there, at Ahead Full, its radars on,
    // its escorts following it. Sent after a group not in the battle, it goes for our nearest. From east of Okinawa at DESRON 15 off
    // its west coast, its way goes round the island, deep all along, and its box fits the open water there.
    public static void AttackingGroupsCloseOnWhereWeStartThenSearch()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 90));
        Tasked(sim, frunze, new InterceptTask { TargetId = desron.Id });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, frunze);
        GeoPoint target = LeaderOf(plan, desron).Position;
        List<BattleUnit> group = plan.Units.Where(u => u.TaskForce == frunze).ToList();
        Assert.True(group.Count == 4 && group.All(u => u.Intent == BattleIntent.Attack && !u.Charges && u.Telegraph == BattleOrders.AheadFull && u.Radars),
                    "sent after DESRON 15: it attacks at Ahead Full, its radars on");
        Assert.True(leader.Path?.Count >= 1 && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], target) < 0.1, "it closes on where DESRON 15 starts");
        SearchesRound(leader, target, BattleOrders.SearchBoxNm, "in open sea");
        Assert.True(Math.Abs(GeoPoint.DistanceNm(leader.Loop[0], leader.Loop[1]) - BattleOrders.SearchBoxNm) < 0.1, "8 nm a side in open sea");
        Assert.True(leader.Waypoint is GeoPoint first && first.Equals(leader.Path[0]) && group.Where(u => u != leader).All(u => u.Waypoint == null && u.Path == null && u.Loop == null),
                    "heading for its first point, its escorts following");

        Tasked(sim, frunze, new InterceptTask { TargetId = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 2").Id });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        Assert.True(leader.Intent == BattleIntent.Attack && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], target) < 0.1, "sent after a group not in the battle: at our nearest");

        desron.Position = OffOkinawasWestCoast;
        frunze.Position = new GeoPoint(26.5, 128.5);
        Tasked(sim, frunze, new InterceptTask { TargetId = desron.Id });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        target = LeaderOf(plan, desron).Position;
        GeoPoint start = leader.Position;
        Assert.True(Enumerable.Range(1, 99).Any(i => !TestWorld.Nav.IsWater(new GeoPoint(start.Lat + (target.Lat - start.Lat) * i / 100, start.Lon + (target.Lon - start.Lon) * i / 100))),
                    "(straight at DESRON 15 is across Okinawa)");
        DeepAllAlong(new[] { start }.Concat(leader.Path).ToList(), "round Okinawa");
        Assert.True(TestWorld.Nav.IsOpenWater(target) && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], target) < 0.1, "round Okinawa to where DESRON 15 starts");
        SearchesRound(leader, target, BattleOrders.SearchBoxNm, "off Okinawa's west coast");
    }

    // (0.23, the audit's battle orders: "Escort: to the convoy's start, then hold") A group escorting one of red's convoys sails to
    // where the convoy starts and holds there, back and forth across the bearing of DESRON 15, at Ahead Standard; the convoy itself
    // withdraws. With its convoy not in the battle, it holds where it starts.
    public static void AnEscortStaysWithItsConvoy()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce convoy = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(FarOut, 90, 70));
        convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "shanghai", Ships = convoy.Ships.Count };
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(convoy.Position, 60, 12));
        Tasked(sim, frunze, new EscortTask { ConvoyId = convoy.Id, Escorting = true });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, frunze);
        Assert.True(plan.Units.Any(u => u.TaskForce == convoy) && plan.Units.Where(u => u.TaskForce == convoy).All(u => u.Intent == BattleIntent.Withdraw),
                    "(the convoy in the battle, withdrawing)");
        GeoPoint convoyStart = LeaderOf(plan, convoy).Position, ours = LeaderOf(plan, desron).Position;
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => u.Intent == BattleIntent.Escort && u.Telegraph == BattleOrders.AheadStandard && !u.Radars && !u.Charges),
                    "escorting: at Ahead Standard");
        Assert.True(leader.Path?.Count >= 1 && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], convoyStart) < 0.1, "to where the convoy starts");
        double toUs = GeoPoint.BearingDeg(convoyStart, ours), leg = GeoPoint.BearingDeg(leader.Loop[0], leader.Loop[1]);
        Assert.True(leader.Loop?.Count == 2 && GeoPoint.DistanceNm(GeoPoint.Midpoint(leader.Loop[0], leader.Loop[1]), convoyStart) < 0.5
                    && (Turned(leg, toUs + 90) < 1 || Turned(leg, toUs - 90) < 1) && TestWorld.Nav.DeepLine(leader.Loop[0], leader.Loop[1]),
                    $"then back and forth there across our bearing (its legs {leg:0}°, us {toUs:0}°)");

        convoy.Position = GeoPoint.Offset(FarOut, 90, 500);
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        Assert.True(!plan.Units.Any(u => u.TaskForce == convoy) && leader.Intent == BattleIntent.Escort && leader.Path?.Count == 0 && leader.Loop?.Count == 2
                    && GeoPoint.DistanceNm(GeoPoint.Midpoint(leader.Loop[0], leader.Loop[1]), leader.Position) < 0.5,
                    "its convoy not in the battle: it holds where it starts");
    }

    // A leg's every point (at every 1 %) LandNearNm to LandFarNm off `beach`.
    private static bool OffTheBeach(GeoPoint a, GeoPoint b, GeoPoint beach) =>
        Enumerable.Range(0, 101).Select(i => GeoPoint.DistanceNm(new GeoPoint(a.Lat + (b.Lat - a.Lat) * i / 100, a.Lon + (b.Lon - a.Lon) * i / 100), beach))
            .All(nm => nm >= BattleOrders.LandNearNm - 0.05 && nm <= BattleOrders.LandFarNm + 0.05);

    // (0.23, the audit's battle orders: landings "hold 5-10 nm off"; "a landing sails in to
    // its 5-10 nm hold during the battle") A landing for Sasebo met where the opening one sets out (35.16, 129.76), 120 nm off: it
    // sails in round Iki on deep water to a hold 5-10 nm off the base, and back and forth there on open water, never nearer than 5 nm
    // nor farther than 10, at Ahead Standard. Met at its hold, it starts on it. For Fuzhou, up its river with no open water 5-10 nm
    // off, it holds on the nearest open water to the base by sea.
    public static void ALandingSailsInToItsHoldOffTheBeach()
    {
        CampaignSim sim = Calm();
        GeoPoint sasebo = sim.State.Position(sim.State.Base("sasebo"));
        TaskForce ours = AtSea(sim, "Escort Flotilla 2", new GeoPoint(34.41, 129.76));
        TaskForce landing = AtSea(sim, "East Sea Fleet Destroyer Flotilla", new GeoPoint(35.16, 129.76));
        Tasked(sim, landing, new InvasionTask { BaseId = "sasebo" });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, ours, landing), Deploy(ours));
        BattleUnit leader = LeaderOf(plan, landing);
        Assert.True(plan.Units.Where(u => u.TaskForce == landing).All(u => u.Intent == BattleIntent.Land && u.Telegraph == BattleOrders.AheadStandard && !u.Radars && !u.Charges),
                    "a landing: it lands, at Ahead Standard");
        Assert.True(GeoPoint.DistanceNm(leader.Position, sasebo) > 100 && leader.Path?.Count >= 2, $"(met {GeoPoint.DistanceNm(leader.Position, sasebo):0} nm off) a way in");
        DeepAllAlong(new[] { leader.Position }.Concat(leader.Path).ToList(), "the way in to Sasebo");
        GeoPoint hold = leader.Path[leader.Path.Count - 1];
        double off = GeoPoint.DistanceNm(hold, sasebo);
        Assert.True(TestWorld.Nav.IsOpenWater(hold) && off >= BattleOrders.LandNearNm && off <= BattleOrders.LandFarNm, $"to its hold on open water {off:0.0} nm off Sasebo");
        Assert.True(leader.Loop?.Count == 2 && TestWorld.Nav.DeepLine(leader.Loop[0], leader.Loop[1]) && OffTheBeach(leader.Loop[0], leader.Loop[1], sasebo)
                    && GeoPoint.DistanceNm(GeoPoint.Midpoint(leader.Loop[0], leader.Loop[1]), hold) < 0.5,
                    $"back and forth there 5-10 nm off ({GeoPoint.DistanceNm(leader.Loop[0], sasebo):0.0} and {GeoPoint.DistanceNm(leader.Loop[1], sasebo):0.0} nm), on open water");
        Assert.True(leader.Waypoint is GeoPoint first && first.Equals(leader.Path[0]), "heading for its first point");

        landing.Position = hold;
        plan = sim.Battles.Plan(Meet(sim, ContactRanges.OpenSea, ours, landing), Deploy(ours));
        leader = LeaderOf(plan, landing);
        Assert.True(GeoPoint.DistanceNm(leader.Position, hold) < 0.01 && leader.Path?.Count == 0 && leader.Loop?.Count == 2 && OffTheBeach(leader.Loop[0], leader.Loop[1], sasebo),
                    "met at its hold: it starts on it");

        GeoPoint fuzhou = sim.State.Position(sim.State.Base("fuzhou"));
        Assert.True(Enumerable.Range(0, 360).All(b => Enumerable.Range(0, 11).All(i => !TestWorld.Nav.IsOpenWater(GeoPoint.Offset(fuzhou, b, 5 + i * 0.5)))),
                    "(no open water 5-10 nm off Fuzhou)");
        ours.Position = new GeoPoint(25.5, 120.7);
        landing.Position = new GeoPoint(26.0, 120.4);
        Tasked(sim, landing, new InvasionTask { BaseId = "fuzhou" });
        plan = sim.Battles.Plan(Meet(sim, null, ours, landing), Deploy(ours));
        leader = LeaderOf(plan, landing);
        Assert.True(TestWorld.Nav.TrySnapToSea(fuzhou, out GeoPoint river) && TestWorld.Nav.OpenWaterNear(river, BattleOrders.LandSeaNm).HasValue, "(open water down the river)");
        GeoPoint nearest = TestWorld.Nav.OpenWaterNear(river, BattleOrders.LandSeaNm).Value;
        DeepAllAlong(new[] { leader.Position }.Concat(leader.Path).ToList(), "the way in to Fuzhou");
        Assert.True(leader.Intent == BattleIntent.Land && leader.Path?.Count >= 1 && GeoPoint.DistanceNm(leader.Path[leader.Path.Count - 1], nearest) < 0.1
                    && leader.Loop?.Count == 2 && TestWorld.Nav.DeepLine(leader.Loop[0], leader.Loop[1]),
                    $"for Fuzhou: it holds on the nearest open water to it by sea ({GeoPoint.DistanceNm(nearest, fuzhou):0} nm off)");
    }

    // (0.23, the audit's battle orders: "Submarines get their own paths on SubmarineDepthM water at Telegraph 1-2, not the leader's
    // waypoint") A submarine in a surface group sails its own way on 30 m water, quietly: holding, on its own racetrack where it
    // starts, at Ahead Slow; sent after DESRON 15, on its own way from where it starts to where DESRON 15 starts, and round its own
    // box there, at Ahead Half, its radars off, while the group's ships go at Ahead Full.
    public static void SubmarinesSailTheirOwnWayQuietly()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
        frunze.Ships[3].UnitIni = "wp_ss_test";
        Tasked(sim, frunze, new StationTask { Point = frunze.Position });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, frunze), boat = plan.Units.Single(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Submarine);
        Assert.True(GeoPoint.DistanceNm(boat.Position, leader.Position) > 0.5, "(the boat on its own station)");
        Assert.True(boat.Intent == BattleIntent.Hold && boat.Telegraph == BattleOrders.AheadSlow && boat.LoopTelegraph == BattleOrders.AheadSlow && !boat.Radars, "holding: Ahead Slow");
        Assert.True(boat.Path?.Count == 0 && boat.Loop?.Count == 2 && GeoPoint.DistanceNm(GeoPoint.Midpoint(boat.Loop[0], boat.Loop[1]), boat.Position) < 0.5
                    && TestWorld.Nav.DeepLine(boat.Loop[0], boat.Loop[1], NavGrid.SubmarineDepthM), "its own racetrack where it starts, on 30 m water");
        Assert.True(boat.Waypoint is GeoPoint own && own.Equals(boat.Loop[0]) && !own.Equals(leader.Loop[0]), "heading for its own first point, not its leader's");

        Tasked(sim, frunze, new InterceptTask { TargetId = desron.Id });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        boat = plan.Units.Single(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Submarine);
        GeoPoint target = LeaderOf(plan, desron).Position;
        Assert.True(plan.Units.Where(u => u.TaskForce == frunze && u != boat).All(u => u.Telegraph == BattleOrders.AheadFull && u.Radars)
                    && boat.Intent == BattleIntent.Attack && boat.Telegraph == BattleOrders.AheadHalf && !boat.Radars, "attacking: its ships at Ahead Full, the boat at Ahead Half, quiet");
        DeepAllAlong(new[] { boat.Position }.Concat(boat.Path).ToList(), "the boat's way", NavGrid.SubmarineDepthM);
        Assert.True(GeoPoint.DistanceNm(boat.Path[boat.Path.Count - 1], target) < 0.1, "its own way to where DESRON 15 starts");
        SearchesRound(boat, target, BattleOrders.SearchBoxNm, "the boat", NavGrid.SubmarineDepthM);
        Assert.True(boat.Waypoint is GeoPoint first && first.Equals(boat.Path[0]), "heading for its first point");
        Assert.True(boat.LoopTelegraph == BattleOrders.AheadHalf && LeaderOf(plan, frunze).LoopTelegraph == BattleOrders.AheadFull,
                    "searching its box as it came: the boat at Ahead Half, the leader at Ahead Full");

        // (0.23) Escorting a convoy 30 nm off: the boat in at Ahead Half, then Ahead Slow on its racetrack there (BattleUnit.LoopTelegraph);
        // the group's leader at Ahead Standard all along.
        TaskForce convoy = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(frunze.Position, 0, 30));
        convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "shanghai", Ships = convoy.Ships.Count };
        Tasked(sim, frunze, new EscortTask { ConvoyId = convoy.Id, Escorting = true });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        boat = plan.Units.Single(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Submarine);
        Assert.True(boat.Intent == BattleIntent.Escort && boat.Path.Count >= 1 && boat.Loop?.Count == 2 && boat.Telegraph == BattleOrders.AheadHalf && boat.LoopTelegraph == BattleOrders.AheadSlow,
                    $"escorting: the boat in at Ahead Half, then Ahead Slow on its racetrack ({boat.Telegraph}, {boat.LoopTelegraph})");
        Assert.True(LeaderOf(plan, frunze).Telegraph == BattleOrders.AheadStandard && LeaderOf(plan, frunze).LoopTelegraph == BattleOrders.AheadStandard, "its leader at Ahead Standard all along");
    }

    // (0.23: its formation escorts keep TelegraphOf(intent), 3 or 4, at spawn) Off Hualien,
    // open water only a strip along the cliffs: no racetrack fits where the Frunze Group starts, with no task, so it holds there on
    // one point, stopped from the start (no waypoint), and its ships start stopped with it, not steaming off their stations.
    public static void AGroupWithNoRoomToHoldStopsTogether()
    {
        CampaignSim sim = Calm();
        var offHualien = new GeoPoint(24.3, 121.8);
        TaskForce frunze = AtSea(sim, "Frunze Group", offHualien);
        TaskForce desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(offHualien, 90, 60));
        Tasked(sim, frunze, null);
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, frunze);
        Assert.True(leader.Intent == BattleIntent.Hold && leader.Path?.Count == 0 && leader.Loop?.Count == 1 && leader.Waypoint == null
                    && leader.Telegraph == BattleOrders.AllStop, $"no room for a racetrack: it holds where it starts, stopped ({leader.Path?.Count} points, loop {leader.Loop?.Count}, {leader.Telegraph})");
        List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Ship && u != leader).ToList();
        Assert.True(ships.Count >= 2 && ships.All(u => u.Telegraph == BattleOrders.AllStop), $"its ships stopped with it ({string.Join(", ", ships.Select(u => u.Telegraph))})");
    }

    // (0.23: the leg cut off by taking the loop up was never checked for depth; ships should
    // not run aground in the first place) From Sagami Bay round Cape Iro, the Izu peninsula's tip, to hold off
    // its west coast: the way rounds the cape near its end, and from some of its points within 3 nm of the end (where the trigger
    // took the racetrack up) the leg straight to the racetrack's first point leaves open water. The group takes it up nearer
    // (BattleOrders.LoopWithinNm), 1 nm at least, and from every point of its way within that the leg is open water. On a way in
    // open sea, 3 nm; a plan's leader that sails a way to a racetrack has its own.
    public static void TheLoopIsTakenUpWhereTheLegToItIsDeep()
    {
        NavGrid nav = TestWorld.Nav;
        GeoPoint sagami = new GeoPoint(34.81, 139.17), offIzu = new GeoPoint(34.52, 138.81);
        List<GeoPoint> way = SeaWays.Route(nav, sagami, offIzu, out bool held);
        GeoPoint end = way[^1];
        List<GeoPoint> loop = BattleOrders.HoldLoop(nav, end, GeoPoint.BearingDeg(way[^2], end));
        Assert.True(!held && way.Count >= 3 && loop.Count == 2, $"(round the cape: {way.Count} points, held {held}; a racetrack, {loop.Count})");
        // Every point of the way within 3 nm of its end, 0.05 nm apart, and how far from the end.
        var near = new List<(GeoPoint At, double Nm)>();
        for (int i = 1; i < way.Count; i++)
            for (double t = 0; t <= 1.0001; t += 0.05 / Math.Max(0.05, GeoPoint.DistanceNm(way[i - 1], way[i])))
            {
                var p = new GeoPoint(way[i - 1].Lat + (way[i].Lat - way[i - 1].Lat) * t, way[i - 1].Lon + (way[i].Lon - way[i - 1].Lon) * t);
                if (GeoPoint.DistanceNm(p, end) < BattleOrders.OnLoopNm)
                    near.Add((p, GeoPoint.DistanceNm(p, end)));
            }
        Assert.True(near.Any(p => !nav.DeepLine(p.At, loop[0])), "(within 3 nm of the end, a leg to the racetrack off open water)");
        double within = BattleOrders.LoopWithinNm(nav, sagami, way.Skip(1).ToList(), loop[0]);
        List<(GeoPoint At, double Nm)> off = near.Where(p => p.Nm < within && p.Nm >= BattleOrders.MinLoopNm && !nav.DeepLine(p.At, loop[0])).ToList();
        Assert.True(within < BattleOrders.OnLoopNm && within >= BattleOrders.MinLoopNm && off.Count == 0,
                    $"taken up within {within:0.00} nm, the leg open water from all of it beyond 1 nm ({off.Count} off it, the nearest {(off.Count > 0 ? off.Min(p => p.Nm) : 0):0.00} nm)");
        // Within 1 nm of the end, the leg keeps within 1 nm of the racetrack's own line from there, inside the pixel of 20 m water
        // round it (DeepLine), so on 20 m water all along, if not always a pixel off shallower.
        foreach ((GeoPoint at, double nm) in near.Where(p => p.Nm < BattleOrders.MinLoopNm))
            for (double t = 0; t <= 1.0001; t += 0.01)
            {
                var q = new GeoPoint(at.Lat + (loop[0].Lat - at.Lat) * t, at.Lon + (loop[0].Lon - at.Lon) * t);
                Assert.True(nav.DepthM(q) >= NavGrid.OpenWaterDepthM, $"from {nm:0.00} nm off the end, the leg on 20 m water at {q}");
            }

        GeoPoint start = GeoPoint.Offset(FarOut, 270, 30);
        List<GeoPoint> open = new List<GeoPoint> { GeoPoint.Offset(start, 90, 20), FarOut };
        Assert.True(BattleOrders.LoopWithinNm(nav, start, open, BattleOrders.HoldLoop(nav, FarOut, 0)[0]) == BattleOrders.OnLoopNm, "in open sea: 3 nm");
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", OffOkinawasWestCoast);
        TaskForce frunze = AtSea(sim, "Frunze Group", new GeoPoint(26.5, 128.5));
        Tasked(sim, frunze, new InterceptTask { TargetId = desron.Id });
        BattleUnit leader = LeaderOf(sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron)), frunze);
        Assert.True(leader.Path.Count > 0 && leader.Loop.Count == 4 && leader.LoopNm == BattleOrders.LoopWithinNm(nav, leader.Position, leader.Path, leader.Loop[0]),
                    $"a plan's leader its own ({leader.LoopNm:0.00} nm)");
    }

    // A flight of ours, two F/A-18s off Atsugi, in the air at `at`.
    internal static Flight Hornets(CampaignSim sim, GeoPoint at)
    {
        Squadron home = sim.State.Squadrons.First(s => s.BaseId == "atsugi");
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Ripper 1", SideId = "blue", Nation = "US", SquadronId = home.Id, UnitIni = "usn_fa-18a", LoadoutName = "AirToAir",
            Position = at, SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = 1500,
        };
        for (int i = 0; i < 2; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            home.Airframes.Add(airframe);
            flight.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(flight);
        return flight;
    }

    // (0.23: blockade and hunt groups charge what they detect; surface approach boxes charge like blockades) The
    // Frunze Group on a blockade 60 nm from DESRON 15 holds on its racetrack, and its leader has a charge for when its side finds us:
    // straight to where our ship nearest its hold starts, in open sea, not at our F/A-18s nearer to it (ships don't chase aircraft);
    // its ships follow it. A submarine of ours nearer still draws it (a hunt's quarry). With only aircraft of ours in the battle it
    // only holds, as a holding group (no charge). On a hunt or a port's approaches it charges too, on a coastal patrol not. From east
    // of Okinawa at DESRON 15 off its west coast, the charge goes round the island, deep all along, and from every point of its
    // racetrack the leg to the charge's first point is open water.
    public static void ABlockadeChargesAtOurNearestShip()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
        Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        Deployment deployment = Deploy(desron);
        deployment.Flights.Add(Hornets(sim, GeoPoint.Offset(frunze.Position, 270, 15)));
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), deployment);
        BattleUnit leader = LeaderOf(plan, frunze);
        List<BattleUnit> group = plan.Units.Where(u => u.TaskForce == frunze).ToList();
        GeoPoint holds = BattleOrders.HoldsAt(leader);
        GeoPoint NearestOurs(BattleUnitKind kind) =>
            plan.Units.Where(u => u.SideId == "blue" && u.Kind == kind).Select(u => u.Position).OrderBy(p => GeoPoint.DistanceNm(p, holds)).First();
        GeoPoint ship = NearestOurs(BattleUnitKind.Ship), hornet = NearestOurs(BattleUnitKind.Aircraft);
        Assert.True(GeoPoint.DistanceNm(hornet, holds) < GeoPoint.DistanceNm(ship, holds) - 10, "(our F/A-18s nearer to it than DESRON 15)");
        Assert.True(group.All(u => u.Intent == BattleIntent.Hold && u.Charges) && leader.Path.Count == 0 && leader.Loop?.Count == 2 && holds.Equals(leader.Position),
                    "on a blockade: it holds on its racetrack where it starts, and charges");
        Assert.True(leader.Charge?.Count == 1 && GeoPoint.DistanceNm(leader.Charge[0], ship) < 0.1,
                    $"its charge straight to our nearest ship's start, not at our aircraft ({leader.Charge?.Count} points)");
        Assert.True(group.Where(u => u != leader).All(u => u.Charge == null), "its ships following");

        GeoPoint boat = GeoPoint.Offset(holds, 270, 25);
        plan.Units.Add(new BattleUnit { Tag = "boat", SideId = "blue", UnitIni = "usn_ssn_sturgeon", Kind = BattleUnitKind.Submarine, Position = boat, GroupName = "Boat", GroupId = 9901 });
        BattleOrders.Plot(plan, sim.State, TestWorld.Nav);
        Assert.True(leader.Charge?.Count == 1 && GeoPoint.DistanceNm(leader.Charge[0], boat) < 0.1, "a submarine of ours nearer: at it");
        plan.Units.RemoveAll(u => u.SideId == "blue" && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine));
        BattleOrders.Plot(plan, sim.State, TestWorld.Nav);
        Assert.True(leader.Charge == null && group.All(u => u.Intent == BattleIntent.Hold && !u.Charges), "only aircraft of ours: it only holds");

        foreach (string kind in new[] { LaneTask.Hunt, LaneTask.Approach, LaneTask.Coastal })
        {
            Tasked(sim, frunze, new LaneTask { Kind = kind });
            plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
            bool charges = kind != LaneTask.Coastal;
            Assert.True(plan.Units.Where(u => u.TaskForce == frunze).All(u => u.Charges == charges) && (LeaderOf(plan, frunze).Charge != null) == charges,
                        $"{kind}: {(charges ? "charges" : "holds")}");
        }

        desron.Position = OffOkinawasWestCoast;
        frunze.Position = new GeoPoint(26.5, 128.5);
        Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        leader = LeaderOf(plan, frunze);
        holds = BattleOrders.HoldsAt(leader);
        ship = NearestOurs(BattleUnitKind.Ship);
        Assert.True(Enumerable.Range(1, 99).Any(i => !TestWorld.Nav.IsWater(new GeoPoint(holds.Lat + (ship.Lat - holds.Lat) * i / 100, holds.Lon + (ship.Lon - holds.Lon) * i / 100))),
                    "(straight at DESRON 15 is across Okinawa)");
        Assert.True(leader.Charges && leader.Charge?.Count >= 2, $"round Okinawa: {leader.Charge?.Count} points");
        DeepAllAlong(new[] { holds }.Concat(leader.Charge).ToList(), "the charge round Okinawa");
        double end = GeoPoint.DistanceNm(leader.Charge[leader.Charge.Count - 1], ship);
        Assert.True(TestWorld.Nav.IsOpenWater(ship) ? end < 0.1 : end <= SeaWays.SnapNm, $"to our nearest ship's start ({end:0.0} nm off it)");
        Assert.True(leader.Loop?.Count == 2 && leader.Loop.All(p => TestWorld.Nav.DeepLine(p, leader.Charge[0])), "from all of its racetrack, the leg to its charge open water");
    }

    // (0.23: ships should not run aground in the first place) The ways the mission's triggers hand a unit are
    // planned from where the battle starts; as each fires (Game/Patches/RerouteTriggerPatch), the unit sails one worked out again
    // from where it is then (BattleOrders.RerouteOf), deep all along. A merchant that started off Okinawa's west coast and scatters
    // west, found east of the island as its trigger fires: for the end of its scatter, round the island (the straight leg back for its
    // way's first point crosses it). A convoy's escort on its own way to the convoy's anchor west of Okinawa, the same. A blockade east
    // of Okinawa that charges DESRON 15 (it started off the west coast), now 30 nm north-west of there: at where its side's picture
    // has it, round Okinawa, not at its start, nor at our F/A-18s nearer (ships don't chase aircraft), nor at our submarine nearer
    // that its side has no track on, until it has; each ship of the group from where it is. None of ours tracked, a ship following its
    // leader, one of no scatter or no charge: no re-route (the mission's own way kept).
    public static void TriggersRerouteFromWhereTheShipIsNow()
    {
        NavGrid nav = TestWorld.Nav;
        GeoPoint start = OffOkinawasWestCoast, east = new GeoPoint(26.5, 128.5);
        bool AcrossLand(GeoPoint a, GeoPoint b) =>
            Enumerable.Range(1, 99).Any(i => !nav.IsWater(new GeoPoint(a.Lat + (b.Lat - a.Lat) * i / 100, a.Lon + (b.Lon - a.Lon) * i / 100)));

        var merchant = new BattleUnit { Tag = "merchant", SideId = "red", Kind = BattleUnitKind.Ship, Position = start, FleeWay = BattleOrders.FleeWay(nav, start, GeoPoint.Offset(start, 90, 30)) };
        Assert.True(merchant.FleeWay?.Count > 0 && AcrossLand(east, merchant.FleeWay[0]),
                    "(its scatter planned off the west coast; from east of Okinawa, the leg to its first point crosses the island)");
        GeoPoint fled = merchant.FleeWay[merchant.FleeWay.Count - 1];
        List<GeoPoint> scatter = BattleOrders.RerouteOf(nav, null, merchant, TriggerReroute.Scatter, east, null);
        Assert.True(scatter?.Count >= 2 && GeoPoint.DistanceNm(scatter[scatter.Count - 1], fled) < 0.1, $"the merchant: round the island for its scatter's end ({scatter?.Count} points)");
        DeepAllAlong(new[] { east }.Concat(scatter).ToList(), "the merchant's scatter from east of Okinawa");

        GeoPoint anchor = GeoPoint.Offset(start, 270, 100);
        var escort = new BattleUnit { Tag = "escort", SideId = "red", Kind = BattleUnitKind.Ship, Position = start, Retreats = true, Anchor = anchor, Run = BattleOrders.RunOf(nav, start, anchor) };
        Assert.True(escort.Run?.Count > 0 && AcrossLand(east, escort.Run[0]), "(its own way planned off the west coast; from east of Okinawa, the leg to its first point crosses the island)");
        List<GeoPoint> run = BattleOrders.RerouteOf(nav, null, escort, TriggerReroute.OwnWay, east, null);
        Assert.True(run?.Count >= 2 && GeoPoint.DistanceNm(run[run.Count - 1], anchor) < 0.1, $"the escort: round the island for the anchor ({run?.Count} points)");
        DeepAllAlong(new[] { east }.Concat(run).ToList(), "the escort's way from east of Okinawa");
        Assert.True(BattleOrders.RerouteOf(nav, null, new BattleUnit { Retreats = true, Anchor = anchor }, TriggerReroute.OwnWay, east, null) == null
                    && BattleOrders.RerouteOf(nav, null, escort, TriggerReroute.Scatter, east, null) == null,
                    "a ship following its leader, or one of no scatter: none");

        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", start);
        TaskForce frunze = AtSea(sim, "Frunze Group", east);
        Tasked(sim, frunze, new LaneTask { Kind = LaneTask.Blockade });
        BattlePlan plan = sim.Battles.Plan(Meet(sim, null, desron, frunze), Deploy(desron));
        BattleUnit leader = LeaderOf(plan, frunze), ours = LeaderOf(plan, desron);
        BattleUnit next = plan.Units.First(u => u.TaskForce == frunze && u.Kind == BattleUnitKind.Ship && u != leader);
        Assert.True(leader.Charges && leader.Charge?.Count > 0 && leader.Loop?.Count == 2 && next.Charges, "(the blockade charges, from its racetrack east of Okinawa)");
        GeoPoint now = leader.Loop[1], there = GeoPoint.Offset(ours.Position, 315, 30), hornet = GeoPoint.Offset(now, 0, 5), boat = GeoPoint.Offset(now, 90, 15);
        plan.Units.Add(new BattleUnit { Tag = "hornet", SideId = "blue", Kind = BattleUnitKind.Aircraft, Position = hornet, GroupName = "Hornet 1", GroupId = 9902 });
        plan.Units.Add(new BattleUnit { Tag = "boat", SideId = "blue", Kind = BattleUnitKind.Submarine, Position = boat, GroupName = "Boat", GroupId = 9901 });
        var tracked = new Dictionary<string, GeoPoint> { [ours.Tag] = there, ["hornet"] = hornet };
        Assert.True(BattleOrders.ChargeTarget(plan, now, tracked) is GeoPoint target && target.Equals(there),
                    "at where its side has DESRON 15, not at our F/A-18s nearer, nor at our submarine nearer that it has no track on");
        Assert.True(AcrossLand(now, there), "(straight at DESRON 15 is across Okinawa)");
        List<GeoPoint> charge = BattleOrders.RerouteOf(nav, plan, leader, TriggerReroute.Charge, now, tracked);
        Assert.True(charge?.Count >= 2, $"round Okinawa ({charge?.Count} points)");
        DeepAllAlong(new[] { now }.Concat(charge).ToList(), "the charge from where its leader is");
        double end = GeoPoint.DistanceNm(charge[charge.Count - 1], there), planned = GeoPoint.DistanceNm(leader.Charge[leader.Charge.Count - 1], there);
        Assert.True((nav.IsOpenWater(there) ? end < 0.1 : end <= SeaWays.SnapNm) && planned > end + 20,
                    $"to where DESRON 15 is now ({end:0.0} nm off it), not where it started (the planned charge ends {planned:0} nm off it)");
        GeoPoint astern = GeoPoint.Offset(now, 180, 1);
        Assert.True(BattleOrders.RerouteOf(nav, plan, next, TriggerReroute.Charge, astern, tracked) is List<GeoPoint> led && led.Count > 0
                    && GeoPoint.DistanceNm(led[led.Count - 1], charge[charge.Count - 1]) < 0.1, "its next ship leading: from where it is, at the same");
        tracked["boat"] = boat;
        Assert.True(BattleOrders.ChargeTarget(plan, now, tracked) is GeoPoint found && found.Equals(boat), "its side finds our submarine, nearer: at it");
        Assert.True(BattleOrders.RerouteOf(nav, plan, leader, TriggerReroute.Charge, now, new Dictionary<string, GeoPoint> { ["hornet"] = hornet }) == null
                    && BattleOrders.RerouteOf(nav, plan, ours, TriggerReroute.Charge, ours.Position, tracked) == null,
                    "only our aircraft tracked, or a ship of no charge: none");
    }

    // --- The AI's aircraft in battle ---

    // The enemy's flights in a battle in open sea between DESRON 15 and the Frunze Group (on station 60 nm east of it), our two
    // F/A-18s 35 nm short of the Frunze Group (so it starts pushed out to 40 nm from them), each flight on one of the AI's air
    // missions, by name: "intercept" (at our F/A-18s, from west of DESRON 15), "escort" (of a strike at DESRON 15), "base escort"
    // (over Misawa), "cover" (over the Frunze Group, nearer the contact than it is, so before it in InReach's order), "cap",
    // "strike" (at DESRON 15), "base strike" (Misawa) and "search" (on its course westward); the last two in the contact, since
    // they join no other.
    internal static (CampaignSim Sim, BattlePlan Plan, Dictionary<string, Flight> Flights, Flight Ours, TaskForce Desron, TaskForce Frunze) OnTheirMissions()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
        Tasked(sim, frunze, new StationTask { Point = frunze.Position });
        Engagement engagement = Meet(sim, null, desron, frunze);
        Deployment deployment = Deploy(desron);
        Flight ours = Hornets(sim, GeoPoint.Offset(FarOut, 90, 25));
        deployment.Flights.Add(ours);
        GeoPoint misawa = sim.State.Position(sim.State.Base("misawa"));
        var flights = new Dictionary<string, Flight>();
        void Flies(string name, string squadron, string loadout, double bearing, double nm, AirMission mission, int target = 0, GeoPoint? point = null, string baseId = null)
        {
            Flight flight = Up(sim, squadron, 2, loadout, GeoPoint.Offset(engagement.Point, bearing, nm), new Dictionary<string, int> { ["aam"] = 4 });
            flight.Name = name;
            sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = mission, MoverId = flight.Id, TargetId = target, Point = point ?? flight.Position,
                                                               BaseId = baseId, Launched = true });
            flights[name] = flight;
        }
        Flies("intercept", "Interceptor Regiment", "AirToAir", 270, 90, AirMission.Intercept, target: ours.Id);
        Flies("escort", "Interceptor Regiment", "AirToAir", 300, 90, AirMission.Escort, target: desron.Id);
        Flies("base escort", "Interceptor Regiment", "AirToAir", 330, 90, AirMission.Escort, point: misawa);
        Flies("cover", "Interceptor Regiment", "AirToAir", 0, 20, AirMission.Cover, target: frunze.Id);
        Flies("cap", "Interceptor Regiment", "AirToAir", 30, 90, AirMission.Cap);
        Flies("strike", "Backfire Regiment", "AntiShip", 60, 90, AirMission.Strike, target: desron.Id);
        Flies("base strike", "Backfire Regiment", "StrikeHeavy", 120, 90, AirMission.StrikeBase, point: misawa, baseId: "misawa");
        Flies("search", "Bear Regiment", "Recon", 180, 90, AirMission.Search);
        flights["search"].Route.Add(new RoutePoint { Point = GeoPoint.Offset(flights["search"].Position, 270, 400), IsWaypoint = true });
        engagement.Contacts.Add(flights["base strike"]);
        engagement.Contacts.Add(flights["search"]);
        return (sim, sim.Battles.Plan(engagement, deployment), flights, ours, desron, frunze);
    }

    // (0.24.3: the spotter keeps contact, orbiting outside the target's SAM reach, not loitering over it) A spotter shadowing
    // DESRON 15 joins its battle (it makes no contact of its own: PassingBy) with no mission of the game's, flying a box orbit round the
    // group (BattleUnit.Loop, no path before it) whose nearest corner is beyond the group's SAMs, the first point its waypoint.
    public static void ASpotterJoinsTheBattleAndOrbitsOutsideTheTargetsReach()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
        Engagement engagement = Meet(sim, null, desron, frunze);
        Deployment deployment = Deploy(desron);
        Flight bear = Up(sim, "Bear Regiment", 1, "Recon", GeoPoint.Offset(FarOut, 270, 90), new Dictionary<string, int>());
        sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Spot, MoverId = bear.Id, TargetId = desron.Id, Point = bear.Position, Launched = true });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> spotter = plan.Units.Where(u => u.Flight == bear).ToList();
        BattleUnit leader = plan.Units.First(u => u.TaskForce == desron);
        Assert.True(spotter.Count == 1, $"the spotter is in the battle ({spotter.Count})");
        BattleUnit unit = spotter[0];
        Assert.True(unit.MissionType == null && unit.Path != null && unit.Path.Count == 0 && unit.Loop?.Count == 4, "no mission of the game's: an orbit of four points, no path");
        double nearest = unit.Loop.Min(p => GeoPoint.DistanceNm(p, leader.Position));
        Assert.True(nearest >= Commander.SpotterOffNm - Battles.SpotterLegNm - 0.5 && nearest > 60, $"its nearest corner {nearest:0} nm from DESRON 15");
        Assert.True(unit.Waypoint is GeoPoint w && w.Equals(unit.Loop[0]), "its first waypoint the orbit's first point");
    }

    // (0.24.3: any AI unit holding the raid's target is put into the raid's battle) A Backfire raid for
    // DESRON 15 is in the contact; the Frunze Group 60 nm east of DESRON 15 (its radar's 70 nm) and a Tu-95 on a search 150 nm north
    // (a reconnaissance aircraft's 200), both far beyond the contact's join range (20 nm here) and neither of them in the contact, hold
    // DESRON 15 and join, the log telling so; the East Sea Fleet's destroyers 200 nm off, holding nothing, do not. (After the second test) A raid for a group
    // that is not in the battle brings the units holding the group it met (the Su-24M on Convoy 5 stayed out).
    public static void UnitsHoldingARaidsTargetJoinItsBattle()
    {
        CampaignSim sim = Calm();
        TaskForce desron = AtSea(sim, "DESRON 15", FarOut);
        TaskForce frunze = AtSea(sim, "Frunze Group", GeoPoint.Offset(FarOut, 90, 60));
        TaskForce distant = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(FarOut, 90, 200));
        Flight raid = Up(sim, "Backfire Regiment", 2, "AntiShip", GeoPoint.Offset(FarOut, 270, 40), new Dictionary<string, int>());
        AirMissionTask strike = new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Strike, MoverId = raid.Id, TargetId = desron.Id, Point = raid.Position, Launched = true };
        sim.AI.Memory("red").Tasks.Add(strike);
        Flight bear = Up(sim, "Bear Regiment", 1, "Recon", GeoPoint.Offset(FarOut, 0, 150), new Dictionary<string, int>());
        sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Search, MoverId = bear.Id, Point = bear.Position, Launched = true });
        var narrow = new ContactRanges(55, 30, 55, 20, 300, "test waters");
        Engagement engagement = Meet(sim, narrow, desron, raid);
        List<Mover> inReach = sim.Battles.InReach(engagement, "red");
        Assert.True(inReach.Contains(raid) && inReach.Contains(frunze) && inReach.Contains(bear) && !inReach.Contains(distant),
                    $"the raid, and the two units holding DESRON 15 join, the destroyers out of sight do not ({string.Join(", ", inReach.Select(m => m.Name))})");
        BattlePlan plan = sim.Battles.Plan(engagement, Deploy(desron));
        Assert.True(plan.Units.Any(u => u.TaskForce == frunze) && plan.Units.Any(u => u.Flight == bear) && !plan.Units.Any(u => u.TaskForce == distant), "and in the plan");
        Assert.True(plan.AiNotes.Count(n => n.Contains("holds a raid's target")) == 2 && plan.AiNotes.Any(n => n.StartsWith(frunze.Name)) && plan.AiNotes.Any(n => n.StartsWith(bear.Name)),
                    $"the plan's notes say who was put in ({string.Join(" | ", plan.AiNotes)})");

        strike.TargetId = 999999;
        List<Mover> without = sim.Battles.InReach(engagement, "red");
        Assert.True(without.Contains(raid) && without.Contains(frunze) && without.Contains(bear) && !without.Contains(distant),
                    "a raid whose target is not here (it attacks DESRON 15, the group it met) brings the units holding DESRON 15");
    }

    // (0.24.3: a raid for Convoy 7 passed Convoy 5, which made the battle, and the bombers flew to their point
    // and circled) A raid whose target is not in the battle heads for the group of ours it met, on an anti-ship mission, and the plan's
    // notes say so; with AS-4s aboard (after the second test) it stops at its stand-off point off that group, not on it.
    public static void ARaidWhoseTargetIsNotHereHeadsForTheGroupItMet()
    {
        var (sim, plan, flights, ours, desron, _) = OnTheirMissions();
        sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Single(t => t.MoverId == flights["strike"].Id).TargetId = 999999;
        plan.Engagement.Contacts.Add(flights["strike"]);
        Deployment deployment = Deploy(desron);
        deployment.Flights.Add(ours);
        plan = sim.Battles.Plan(plan.Engagement, deployment);
        List<BattleUnit> raiders = plan.Units.Where(u => u.Flight == flights["strike"]).ToList();
        GeoPoint destroyers = LeaderOf(plan, desron).Position;
        double standOff = raiders.Count == 2 && raiders[0].Waypoint is GeoPoint first ? GeoPoint.DistanceNm(first, destroyers) : -1;
        Assert.True(raiders.Count == 2 && raiders.All(u => u.MissionType == "AntiShip" && u.Waypoint is GeoPoint w && Math.Abs(GeoPoint.DistanceNm(w, destroyers) - standOff) < 0.1) && standOff > Battles.StandOffMarginNm,
                    $"the bombers (AS-4s aboard) head for a point off DESRON 15 beyond their weapons' minimum range ({standOff:0.0} nm), anti-ship");
        Assert.True(plan.AiNotes.Any(n => n.Contains("the group it met") && n.Contains("DESRON 15")), $"and the notes say so ({string.Join(" | ", plan.AiNotes)})");
    }

    // (0.23, the AI package: an aircraft's MissionType follows the mission (AntiAir, AntiShip, AntiGround).) The
    // enemy's aircraft fly the mission of their campaign task (the game's MissionType, which its battle AI picks targets by), at
    // what that task aims them: fighters after aircraft, an interception at where the flight it chases starts, an escort at where
    // its strike's target starts (over the base an escort of a base strike covers), a cover over where its own group starts in the
    // battle (not where the group is on the map), a CAP at our nearest aircraft; a strike after ships, at its target's start; a
    // strike on a base after land units, at that base; a search with none (the game's AntiSub picks aircraft), along its course.
    // An interception whose flight isn't in the battle goes for our nearest aircraft, not DESRON 15 nearer to it.
    public static void EnemyAircraftFlyTheirCampaignMission()
    {
        var (sim, plan, flights, ours, desron, frunze) = OnTheirMissions();
        List<BattleUnit> Units(string name) => plan.Units.Where(u => u.Flight == flights[name]).ToList();
        bool Flies(string name, string mission, GeoPoint at) =>
            Units(name).Count == 2 && Units(name).All(u => u.MissionType == mission && u.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, at) < 0.1);
        GeoPoint NearestOurs(string name) => plan.Units.Where(u => u.Flight == ours).Select(u => u.Position)
            .OrderBy(p => GeoPoint.DistanceNm(p, Units(name)[0].Position)).First();
        GeoPoint hornets = plan.Units.First(u => u.Flight == ours).Position, destroyers = LeaderOf(plan, desron).Position, group = LeaderOf(plan, frunze).Position;
        GeoPoint misawa = sim.State.Position(sim.State.Base("misawa"));
        Assert.True(GeoPoint.DistanceNm(group, frunze.Position) > 1, $"(the Frunze Group starts {GeoPoint.DistanceNm(group, frunze.Position):0.0} nm from where it is)");
        Assert.True(Flies("intercept", "AntiAir", hornets), "an interception: after aircraft, at where the flight it chases starts");
        Assert.True(Flies("escort", "AntiAir", destroyers), "an escort: after aircraft, at where its strike's target starts");
        Assert.True(Flies("base escort", "AntiAir", misawa), "an escort of a strike on a base: over that base");
        Assert.True(Flies("cover", "AntiAir", group), "a cover: over where its own group starts in the battle");
        Assert.True(Flies("cap", "AntiAir", NearestOurs("cap")), "a CAP: at our nearest aircraft");
        List<BattleUnit> bombers = Units("strike");
        Assert.True(bombers.Count == 2 && bombers.All(u => u.MissionType == "AntiShip" && u.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, destroyers) > Battles.StandOffMarginNm),
                    "a strike: after ships, at a stand-off point off its target's start (its AS-4s' minimum range and the margin), not on it");
        Assert.True(Flies("base strike", "AntiGround", misawa), "a strike on a base: after land units, at that base");
        List<BattleUnit> search = Units("search");
        Assert.True(search.Count == 2 && search.All(u => u.MissionType == null && u.Waypoint is GeoPoint w
                        && Math.Abs(GeoPoint.DistanceNm(u.Position, w) - 120) < 1 && Turned(GeoPoint.BearingDeg(u.Position, w), 270) < 1),
                    "a search: no mission, 120 nm along its course");

        sim.AI.Memory("red").Tasks.OfType<AirMissionTask>().Single(t => t.MoverId == flights["intercept"].Id).TargetId = 999999;
        Deployment deployment = Deploy(desron);
        deployment.Flights.Add(ours);
        plan = sim.Battles.Plan(plan.Engagement, deployment);
        Assert.True(Flies("intercept", "AntiAir", NearestOurs("intercept")), "an interception whose flight isn't in the battle: at our nearest aircraft");
        // ((0.23) None of our aircraft in the battle: at the contact's point, not at DESRON 15, which it won't fire at.)
        plan = sim.Battles.Plan(plan.Engagement, Deploy(desron));
        Assert.True(Flies("intercept", "AntiAir", plan.Engagement.Point), "none of ours in the air: at the contact's point, not at our ships");
    }

    // (0.23: the aircraft striking a base strike at a distance where they can release their weapons) A strike on
    // a base with stand-off missiles heads in a battle for where it launches them, as on the map: OnTheirMissions' base strike
    // with Tomahawks (released from 607.5 nm, not inside 40), some 1,000 nm from Misawa, heads for the point 607.5 nm from it on
    // its line from Misawa, still on an anti-ground mission; with a bomb aboard too, over Misawa.
    public static void AStandOffBaseStrikeHeadsForItsLaunchPoint()
    {
        var (sim, plan, flights, ours, desron, _) = OnTheirMissions();
        Flight strike = flights["base strike"];
        GeoPoint misawa = sim.State.Position(sim.State.Base("misawa"));
        List<BattleUnit> Units()
        {
            Deployment deployment = Deploy(desron);
            deployment.Flights.Add(ours);
            return sim.Battles.Plan(plan.Engagement, deployment).Units.Where(u => u.Flight == strike).ToList();
        }
        bool HeadsFor(List<BattleUnit> units, GeoPoint at) =>
            units.Count == 2 && units.All(u => u.MissionType == "AntiGround" && u.Waypoint is GeoPoint w && GeoPoint.DistanceNm(w, at) < 0.1);

        strike.Weapons["tlam"] = 4;
        List<BattleUnit> missiles = Units();
        GeoPoint start = missiles[0].Position, launch = GeoPoint.Offset(misawa, GeoPoint.BearingDeg(misawa, start), 607.5);
        Assert.True(GeoPoint.DistanceNm(start, misawa) > 700, $"(it starts {GeoPoint.DistanceNm(start, misawa):0} nm from Misawa)");
        Assert.True(HeadsFor(missiles, launch),
                    $"Tomahawks: at its launch point, 607.5 nm out (heads {(missiles[0].Waypoint is GeoPoint w ? GeoPoint.DistanceNm(w, misawa) : 0):0.0} nm from Misawa)");
        strike.Weapons["bomb"] = 4;
        Assert.True(HeadsFor(Units(), misawa), "a bomb aboard: over Misawa");
    }

    // A raid on a base knows the base it is sent at, and that base's field is in any battle it fights, however far off:
    // Misawa is over 700 nm from where this raid starts, far beyond the 300 nm of the fields in reach. With nothing there, it had nothing to fire at.
    public static void ABaseRaidKnowsItsBaseAndItsFieldIsInTheBattle()
    {
        var (sim, plan, flights, ours, desron, _) = OnTheirMissions();
        Flight strike = flights["base strike"];
        GeoPoint misawa = sim.State.Position(sim.State.Base("misawa"));
        strike.Weapons["tlam"] = 4;
        Deployment deployment = Deploy(desron);
        deployment.Flights.Add(ours);
        BattlePlan made = sim.Battles.Plan(plan.Engagement, deployment);
        List<BattleUnit> raid = made.Units.Where(u => u.Flight == strike).ToList();
        Assert.True(GeoPoint.DistanceNm(made.Engagement.Point, misawa) > 300, $"(the contact is {GeoPoint.DistanceNm(made.Engagement.Point, misawa):0} nm from Misawa)");
        Assert.True(raid.Count > 0 && raid.All(u => u.RaidBase is GeoPoint at && GeoPoint.DistanceNm(at, misawa) < 0.1), "its base known");
        Assert.True(made.Units.Where(u => u.Flight != strike).All(u => u.RaidBase == null), "nobody else's");
        sim.Battles.PlaceFields(made);
        Assert.True(made.Units.Any(u => u.Kind == BattleUnitKind.Field && u.BaseId == "misawa"), "Misawa's field is in the battle");
    }

    // --- Stand-off raids ---

    // The fixed catalogue with the Backfires' AntiShip loadout carrying two of `Missile`: an AS-4 by default, as the game's file
    // has it (250 nm, not fired inside 100); "asm", the fixture's Harpoon-class one, fired from 3.5 nm.
    private sealed class StandOffCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        public string Missile = "as-4";

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _fixed.Aircraft(unitIni);
            if (unitIni == "wp_tu-22m2" && spec.Loadouts.FirstOrDefault(l => l.Name == "AntiShip") is LoadoutSpec antiShip)
            {
                antiShip.Weapons.Clear();
                antiShip.Weapons[Missile] = 2;
            }
            return spec;
        }

        public WeaponSpec Weapon(string ammo) => ammo == "as-4"
            ? new WeaponSpec { Key = ammo, Category = DynamicCampaignMod.Core.Data.AmmoCategory.Missile, Primary = "ASuW", Asuw = true, RangeNm = 250, MinRangeNm = 100, SpeedKnots = 2400, Power = 93, AirLaunched = true }
            : _fixed.Weapon(ammo);

        public ShipSpec Ship(string unitIni) => _fixed.Ship(unitIni);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _fixed.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // (0.26, auto-resolve step 5: the campaign contact a raid was launched on counts as a track from the first band
    // if it is fresh (under about 1 hour old); an older one gives only an area to search.) Four Backfires sent at DESRON 15 (in EMCON, the
    // player's start), the fog on, joining a surface contact 70 nm off: with red's contact on DESRON 15 seen 30 minutes ago, its ships are
    // tracked (BattleUnit.Tracked) and every Backfire launches both AS-4s in the first band; seen 2 hours ago, none is tracked and none
    // launches in it (their own radar sees 50 nm, and a silent group gives no ESM).
    public static void AFreshContactIsARaidsTrack()
    {
        var catalog = new StandOffCatalog();
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.fogOfWar = true;
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce desron = AtSea(sim, "DESRON 15", OffOkinawa);
        Flight raid = Up(sim, "Backfire Regiment", 4, "AntiShip", GeoPoint.Offset(OffOkinawa, 270, 70), new Dictionary<string, int> { ["as-4"] = 8 });
        sim.AI.Memory("red").Tasks.Add(new AirMissionTask { MoverId = raid.Id, Mission = AirMission.Strike, TargetId = desron.Id, SquadronId = raid.SquadronId,
                                                            UnitIni = raid.UnitIni, LoadoutName = raid.LoadoutName, Count = 4, Launched = true, Since = sim.State.Now });
        TaskForce destroyers = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(OffOkinawa, 0, 40));
        // ((Rework A) A ship's contact fresh for a track a sixth as long, Battles.FreshTrackHours 10 min: seen 5 min and 2 h ago.)
        foreach (double hoursAgo in new[] { 5 / 60.0, 2.0 })
        {
            sim.State.IntelOf("red").Contacts[desron.Id] = new Contact { MoverId = desron.Id, Kind = ContactKind.Surface, Count = desron.Ships.Count, Position = desron.Position,
                                                                         LastSeen = sim.State.Now.AddHours(-hoursAgo) };
            Engagement surface = Meet(sim, ContactRanges.Coastal, desron, destroyers);
            BattlePlan plan = sim.Battles.Plan(surface, Deploy(desron));
            List<BattleUnit> ours = plan.Units.Where(u => u.TaskForce == desron).ToList(), raiders = plan.Units.Where(u => u.Flight == raid).ToList();
            bool fresh = hoursAgo < Battles.FreshTrackHours;
            Assert.True(raiders.Count == 4 && ours.Count > 0 && ours.All(u => u.Tracked == fresh && u.Silent == null), $"seen {hoursAgo} h ago: tracked {fresh}");
            // ((0.26, auto-resolve step 6) The battle starts at the groups' real separation, about 40 nm here, where the Backfires' own radar
            // finds the DESRON: the flotilla put 60 nm farther off (`positions`), the first band is the 100 nm one again, beyond their radar.)
            var apart = plan.Units.Where(u => u.TaskForce == destroyers).ToDictionary(u => u.Tag, u => GeoPoint.Offset(u.Position, 0, 60));
            int launched = Enumerable.Range(0, 5).Sum(seed => AutoResolve.Resolve(plan, catalog, seed, bands: 1, positions: apart).Fired is var fired
                ? raiders.Count(u => fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("as-4", out int n) && n == 2) : 0);
            Assert.True(fresh ? launched == 20 : launched == 0, $"seen {hoursAgo} h ago: {launched} of 20 launched both AS-4s in the first band");
        }
    }

    // (0.23: stand-off raiders start beyond their minimum range in played battles; a Backfire raid met on the coast
    // started 30-55 nm off, inside its AS-4s' 100 nm, where the game's Backfires can't fire) Four Backfires striking DESRON 15 off
    // Okinawa, in a coastal contact (30-55 nm): met 40 nm off, they start 110 nm from every ship of it, on their bearing; not in
    // the contact (DESRON 15 meeting the East Sea Fleet's destroyers), 70 nm off, likewise. With missiles fired from 3.5 nm they
    // start where they were met. Our fighters meeting them, no ship of ours in the battle: where the fighters meet them.
    public static void StandOffRaidsStartBeyondTheirMinimumRange()
    {
        var catalog = new StandOffCatalog();
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.fogOfWar = false;
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce desron = AtSea(sim, "DESRON 15", OffOkinawa);
        Assert.True(TestWorld.Nav.IsOpenWater(OffOkinawa), "(DESRON 15 on open water)");
        Flight raid = Up(sim, "Backfire Regiment", 4, "AntiShip", GeoPoint.Offset(OffOkinawa, 315, 40), new Dictionary<string, int> { ["as-4"] = 8 });
        sim.AI.Memory("red").Tasks.Add(new AirMissionTask { MoverId = raid.Id, Mission = AirMission.Strike, TargetId = desron.Id, SquadronId = raid.SquadronId,
                                                            UnitIni = raid.UnitIni, LoadoutName = raid.LoadoutName, Count = 4, Launched = true, Since = sim.State.Now });
        GeoPoint Lead(BattlePlan plan) => plan.Units.First(u => u.Flight == raid).Position;
        void Beyond(BattlePlan plan, double bearing, string what)
        {
            GeoPoint lead = Lead(plan), leader = Leader(plan, desron);
            double nearest = plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship).Min(u => GeoPoint.DistanceNm(u.Position, lead));
            double off = GeoPoint.DistanceNm(leader, lead), turned = Turned(GeoPoint.BearingDeg(leader, lead), bearing);
            Assert.True(nearest >= 100 + Battles.StandOffMarginNm - 0.05 && off <= 150 && turned < 3, $"{what}: {nearest:0.0} nm from our nearest ship, {off:0.0} from DESRON 15, turned {turned:0.0}°");
        }

        Beyond(sim.Battles.Plan(Meet(sim, ContactRanges.Coastal, desron, raid), Deploy(desron)), 315, "met 40 nm off");

        TaskForce destroyers = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(OffOkinawa, 0, 40));
        raid.Position = GeoPoint.Offset(OffOkinawa, 270, 70);
        Engagement surface = Meet(sim, ContactRanges.Coastal, desron, destroyers);
        Assert.True(sim.Battles.InReach(surface, "red").Contains(raid), "(the raid joins: its target is in the contact)");
        BattlePlan joining = sim.Battles.Plan(surface, Deploy(desron));
        Beyond(joining, 270, "not in the contact, 70 nm off");
        // (0.23) Auto-resolved from there, it strikes in the first band, as it launches at once
        // in a played battle (WeaponExchange.Arrival).
        List<BattleUnit> raiders = joining.Units.Where(u => u.Flight == raid).ToList();
        // ((0.26, auto-resolve step 5) DESRON 15 in EMCON, the player's start: the raid was sent at it, and with the fog off its track is
        // fresh (Battles.MarkTracks), so the Backfires hold it from the first band; AFreshContactIsARaidsTrack has the fog on.)
        Assert.True(joining.Units.Where(u => u.TaskForce == desron).All(u => u.Tracked), "(DESRON 15 tracked by the raid's side)");
        Assert.True(Enumerable.Range(0, 5).All(seed => AutoResolve.Resolve(joining, catalog, seed, bands: 1).Fired is var fired
                                                       && raiders.All(u => fired.TryGetValue(u.Tag, out var f) && f.TryGetValue("as-4", out int n) && n == 2)),
                    "joining, auto-resolved: every Backfire (its wingmen spread beyond 110 nm) launches both AS-4s in the first band");
        destroyers.Position = FarOut;

        catalog.Missile = "asm";
        raid.Weapons.Clear();
        raid.Position = GeoPoint.Offset(OffOkinawa, 315, 40);
        BattlePlan close = sim.Battles.Plan(Meet(sim, ContactRanges.Coastal, desron, raid), Deploy(desron));
        Assert.True(Math.Abs(GeoPoint.DistanceNm(Leader(close, desron), Lead(close)) - 40) < 1, $"missiles fired from 3.5 nm: met 40 nm off, {GeoPoint.DistanceNm(Leader(close, desron), Lead(close)):0.0} nm");

        catalog.Missile = "as-4";
        GeoPoint far = GeoPoint.Offset(OffOkinawa, 0, 250);
        raid.Position = GeoPoint.Offset(far, 315, 40);
        Flight fighters = Up(sim, "2nd Air Wing", 2, "AirToAir", far, new Dictionary<string, int> { ["aam"] = 8 });
        var air = new Deployment();
        air.Flights.Add(fighters);
        BattlePlan intercepted = sim.Battles.Plan(Meet(sim, ContactRanges.Coastal, fighters, raid), air);
        double met = GeoPoint.DistanceNm(intercepted.Units.First(u => u.Flight == fighters).Position, Lead(intercepted));
        Assert.True(Math.Abs(met - 40) < 1, $"met by our fighters, no ship of ours there: where they meet it, {met:0.0} nm off");
    }

    // --- After the second in-game test (0.24.3, item 15): the spotter initiates a stand-off raid's contact ---

    private static (CampaignSim Sim, TaskForce Desron, Flight Raid, AirMissionTask Strike) StandOffRaid()
    {
        var catalog = new StandOffCatalog();
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.fogOfWar = true;
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce desron = AtSea(sim, "DESRON 15", OffOkinawa);
        Flight raid = Up(sim, "Backfire Regiment", 4, "AntiShip", GeoPoint.Offset(OffOkinawa, 315, 250), new Dictionary<string, int> { ["as-4"] = 8 });
        var strike = new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Strike, MoverId = raid.Id, TargetId = desron.Id, Point = raid.Position, Launched = true };
        sim.AI.Memory("red").Tasks.Add(strike);
        Known(sim, desron);
        return (sim, desron, raid, strike);
    }

    // Red knows `group` as a fresh, identified contact.
    private static void Known(CampaignSim sim, TaskForce group) =>
        sim.State.IntelOf("red").Contacts[group.Id] = new Contact
        {
            MoverId = group.Id, Kind = ContactKind.Surface, Position = group.Position, LastSeen = sim.State.Now, Count = group.Ships.Count,
            Identified = true, Source = "test", FixPosition = group.Position, FixTime = sim.State.Now,
        };

    // (0.24.3: aircraft too close retreat to launch their weapons) A bomber 60 nm east of our
    // nearest ship with a 100 nm minimum range is inside it and is sent to a point 110 nm from the ship on the same bearing (due east);
    // one right over the ship goes out on its own heading; one at 100 nm or beyond, or with no minimum range, is not held off.
    public static void ABomberInsideItsMinimumRangeIsSentOutOnItsBearing()
    {
        var ship = new GeoPoint(35, 140);
        GeoPoint bomber = GeoPoint.Offset(ship, 90, 60);
        Assert.True(Battles.StandOffInside(60, 100) && !Battles.StandOffInside(100, 100) && !Battles.StandOffInside(60, 0), "inside means nearer than the minimum range");
        GeoPoint to = Battles.StandOffOutPoint(bomber, ship, 100, 0);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(ship, to) - (100 + Battles.StandOffMarginNm)) < 0.1 && Math.Abs(GeoPoint.BearingDeg(ship, to) - 90) < 0.5,
                    $"out point {GeoPoint.DistanceNm(ship, to):0.0} nm at {GeoPoint.BearingDeg(ship, to):0.0} deg");
        GeoPoint over = Battles.StandOffOutPoint(ship, ship, 100, 270);
        Assert.True(Math.Abs(GeoPoint.BearingDeg(ship, over) - 270) < 0.5 && Math.Abs(GeoPoint.DistanceNm(ship, over) - (100 + Battles.StandOffMarginNm)) < 0.1,
                    $"over the ship: {GeoPoint.DistanceNm(ship, over):0.0} nm at {GeoPoint.BearingDeg(ship, over):0.0} deg");
    }

    // (0.24.3: a raid at standoff range has the spotter start the contact) A Backfire raid with AS-4s
    // (100 nm minimum range) for DESRON 15 flies to a point 110 nm off it on its own side, not on the group (inside its weapons'
    // minimum range), and the point follows the group as it moves; its escort flies to the same point.
    public static void AStandOffRaidFliesOnlyToItsStandOffPoint()
    {
        var (sim, desron, raid, _) = StandOffRaid();
        GeoPoint Goal() => raid.Route[raid.Route.Count - 1].Point;
        sim.AI.Update();
        double off = GeoPoint.DistanceNm(Goal(), desron.Position);
        Assert.True(Math.Abs(off - (100 + Battles.StandOffMarginNm)) < 1 && Turned(GeoPoint.BearingDeg(desron.Position, Goal()), 315) < 3,
                    $"the raid's course ends {off:0.0} nm off DESRON 15 (100 nm minimum range + the margin), on its side");
        GeoPoint was = Goal();
        desron.Position = GeoPoint.Offset(OffOkinawa, 90, 60);
        Known(sim, desron);
        sim.AI.Update();
        Assert.True(GeoPoint.DistanceNm(Goal(), was) > 30 && Math.Abs(GeoPoint.DistanceNm(Goal(), desron.Position) - (100 + Battles.StandOffMarginNm)) < 1,
                    "and follows the group as it moves");
    }

    // Holding at its point, the raid makes no contact while no spotter of red's holds DESRON 15; with a Tu-95RT holding it on its own sensors
    // the contact is made: DESRON 15 and the raid, the spotter coming in with them, the raid starting beyond its minimum range, and the
    // announcement saying a stand-off raid. A raid passing another group of ours within contact range still meets it, as before.
    public static void TheSpotterStartsAStandOffRaidsBattle()
    {
        var (sim, desron, raid, _) = StandOffRaid();
        sim.AI.Update();
        raid.Position = raid.Route[raid.Route.Count - 1].Point;
        raid.Route.Clear();
        Assert.True(sim.Battles.Detect() == null, "holding at its point, no spotter on the target: no battle");

        // ((1.0.1, the squadron rule for every side) Red's Tu-95RTs: the Bear Regiment's own squadron of the type at Yelizovo since its start.)
        Squadron bears = sim.State.Squadrons.First(s => s.SideId == "red" && s.Airframes.Any(a => a.UnitIni == "wp_tu-95rt"));
        Airframe airframe = bears.Airframes.First(a => a.UnitIni == "wp_tu-95rt");
        airframe.Status = AirframeStatus.Airborne;
        var bear = new Flight
        {
            Id = sim.State.NextId(), Name = "Bear 1", SideId = "red", Nation = "Soviet", UnitIni = "wp_tu-95rt", LoadoutName = "Recon", SquadronId = bears.Id,
            Position = GeoPoint.Offset(OffOkinawa, 0, 120), FuelNm = 2000, MaxFuelNm = 2000, SpeedKnots = 300,
        };
        bear.Airframes.Add(airframe);
        sim.State.Flights.Add(bear);
        sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Spot, MoverId = bear.Id, TargetId = desron.Id, Point = bear.Position, Launched = true });
        sim.Detection.Update();
        Assert.True(sim.State.IntelOf("red").Spotted.ContainsKey(desron.Id), "(the Tu-95RT holds DESRON 15)");

        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.Contacts.Contains(desron) && contact.Contacts.Contains(raid) && contact.Announcement.StartsWith("Stand-off raid"),
                    $"a spotter holds the target: the battle is made ({contact?.Announcement})");
        Assert.True(sim.Battles.InReach(contact, "red").Contains(bear), "with the spotter in it");
        BattlePlan plan = sim.Battles.Plan(contact, Deploy(desron));
        double nearest = plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship)
            .Min(u => plan.Units.Where(r => r.Flight == raid).Min(r => GeoPoint.DistanceNm(u.Position, r.Position)));
        Assert.True(plan.Units.Any(u => u.Flight == bear) && plan.Units.Any(u => u.Flight == raid) && nearest >= 100 + Battles.StandOffMarginNm - 1,
                    $"the plan has the raid, {nearest:0.0} nm from our nearest ship, and the spotter");

        // Passing another group of ours on its way: within contact range of it, the usual contact (the raid and that group), not the stand-off kind.
        TaskForce other = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(raid.Position, 315, 20));
        Known(sim, other);
        Engagement passing = sim.Battles.Detect();
        Assert.True(passing != null && passing.Contacts.Contains(other) && passing.Contacts.Contains(raid) && !passing.Announcement.StartsWith("Stand-off raid"),
                    $"a raid passing another group within contact range still meets it ({passing?.Announcement})");
    }
}
