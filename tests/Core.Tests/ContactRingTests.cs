using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.4 contact rings, S1-S4, S6) A ring per group
// (S1: the table, the navies' settings, a save without one), what shrinks it (S2: each factor, the floor at Close), when a contact opens and
// who opened it (S3: the four situations, no Avoid when they opened it, the fast submarine), who is pulled in (S4: the must-fight area in place
// of the 100 nm core, the can-join area round the two groups with its 100-200 nm clamp and its 250 nm for aircraft and fields, ticked and
// unticked groups, the AI's far group, the enemy field's flight of 4 / 2 / 8, the far home field, runways out, lane traffic), and S6's readings.
internal static class ContactRingTests
{
    // Mid Sea of Japan: open sea all round.
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);
    // North-west of Okinawa: coastal waters.
    private static readonly GeoPoint OffOkinawa = new GeoPoint(26.6, 127.5);

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // The test world (`fog` on or off), the AI asleep, the look-out off, the weather calm, noon at sea in the Sea of Japan; with the fog on the
    // enemy sweeps in full (EnemyBlind: its units' picture is its contacts) and both sides' pictures are emptied, for the tests to fill.
    private static CampaignSim World(bool fog = false)
    {
        CampaignSim sim = fog ? TestWorld.NewSim(c => c.fogOfWar = true) : TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.Battles.Lookout = false;
        Calm(sim);
        Noon(sim);
        if (fog)
        {
            sim.State.EnemyBlind = true;
            foreach (string side in new[] { "blue", "red" })
            {
                sim.State.IntelOf(side).Contacts.Clear();
                sim.State.IntelOf(side).Datums.Clear();
                sim.State.IntelOf(side).Reveals.Clear();
                sim.State.IntelOf(side).ReportAreas.Clear();
            }
        }
        return sim;
    }

    private static void Calm(CampaignSim sim, int seaState = 2, bool rain = false, bool fog = false) =>
        sim.Battles.WeatherFx.Sample = (p, t) => new WeatherSample { Point = p, Utc = t, SeaState = seaState, HeavyRain = rain, Rain = rain, Fog = fog };

    // Local noon at 134.5 E (UTC+9): 03:00 UTC; midnight: 15:00 UTC.
    private static void Noon(CampaignSim sim) => sim.State.Now = sim.State.Now.Date.AddHours(3);

    private static void Midnight(CampaignSim sim) => sim.State.Now = sim.State.Now.Date.AddHours(15);

    private static TaskForce AtSea(CampaignSim sim, string name, GeoPoint at)
    {
        TaskForce group = Group(sim, name);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.Mission = null;
        return group;
    }

    // `side` holds `mover` now: a fresh contact of its picture.
    private static void Holds(CampaignSim sim, string side, Mover mover) =>
        sim.State.IntelOf(side).Contacts[mover.Id] = new Contact
        {
            MoverId = mover.Id, Kind = mover is Flight ? ContactKind.Air : sim.Battles.IsSubmarineGroup(mover) ? ContactKind.Submarine : ContactKind.Surface,
            Position = mover.Position, LastSeen = sim.State.Now, Count = 1,
        };

    private static Hull CarrierHull(CampaignSim sim, TaskForce group) =>
        group.Ships.First(h => sim.Catalog.Ship(h.UnitIni) is ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS")));

    // A flight of `side` at `at` (off the carrier hull `hullId` when not 0), from the squadron `squadron`.
    private static Flight FlightAt(CampaignSim sim, string squadron, string unitIni, string loadout, GeoPoint at, int hullId = 0)
    {
        Squadron s = sim.State.Squadrons.First(q => q.Name == squadron);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Test 1", SideId = s.SideId, Nation = s.SideId == "blue" ? "US" : "Soviet", SquadronId = s.Id, UnitIni = unitIni, LoadoutName = loadout,
            Position = at, SpeedKnots = 450, FuelNm = 1500, MaxFuelNm = 1500, CarrierHullId = hullId,
        };
        Airframe a = s.Airframes.First(f => f.Status == AirframeStatus.Ready);
        a.Status = AirframeStatus.Airborne;
        flight.Airframes.Add(a);
        sim.State.Flights.Add(flight);
        return flight;
    }

    // --- S1: the table ---------------------------------------------------------------------------------------------------------------

    // Every row of S1's table at every setting, in open sea, by a coast and graded between.
    public static void EveryRowOfTheTable()
    {
        var expected = new Dictionary<(ContactRings.Row, ContactRing), (double Open, double Coast)>
        {
            [(ContactRings.Row.Surface, ContactRing.Far)] = (110, 65), [(ContactRings.Row.Surface, ContactRing.Medium)] = (80, 50), [(ContactRings.Row.Surface, ContactRing.Close)] = (50, 40),
            [(ContactRings.Row.Carrier, ContactRing.Far)] = (130, 130), [(ContactRings.Row.Carrier, ContactRing.Medium)] = (100, 100), [(ContactRings.Row.Carrier, ContactRing.Close)] = (70, 70),
            [(ContactRings.Row.Submarine, ContactRing.Far)] = (30, 30), [(ContactRings.Row.Submarine, ContactRing.Medium)] = (15, 15), [(ContactRings.Row.Submarine, ContactRing.Close)] = (8, 8),
        };
        foreach (var row in expected)
        {
            Assert.True(ContactRings.Nm(row.Key.Item1, row.Key.Item2, 1) == row.Value.Open, $"{row.Key}: open sea {row.Value.Open}");
            Assert.True(ContactRings.Nm(row.Key.Item1, row.Key.Item2, 0) == row.Value.Coast, $"{row.Key}: by a coast {row.Value.Coast}");
        }
        Assert.True(ContactRings.Nm(ContactRings.Row.Surface, ContactRing.Close, 0.5) == 45 && ContactRings.Nm(ContactRings.Row.Surface, ContactRing.Medium, 0.5) == 65,
                    "graded halfway, in whole 5 nm (45, 65)");
        Assert.True(ContactRings.WatersT(Battles.CoastalNm) == 0 && ContactRings.WatersT(Battles.OpenSeaNm) == 1, "graded between CoastalNm and OpenSeaNm");
    }

    // The navies' settings (S1, S6.2) and what the campaign's groups read: DESRON 15 Medium 80, Frunze Group (Soviet, anti-ship missiles) Far 110,
    // Escort Flotilla 3 (Japan) Far, the East Sea Fleet (China) Medium, the Sovgavan boats (Soviet submarines) Close 8, Kitty Hawk (a US carrier)
    // Far: 110 with no aircraft up, 130 with one; a flight 100 in open sea with no setting; by a coast DESRON 15's three are 65 / 50 / 40.
    public static void TheNaviesSettingsAndTheGroupsRings()
    {
        Assert.True(ContactRings.NavySetting("Soviet", false, false, true) == ContactRing.Far && ContactRings.NavySetting("Soviet", true, false, false) == ContactRing.Close
                    && ContactRings.NavySetting("China", false, false, false) == ContactRing.Medium && ContactRings.NavySetting("US", false, true, false) == ContactRing.Far
                    && ContactRings.NavySetting("US", false, false, true) == ContactRing.Medium && ContactRings.NavySetting("Japan", false, false, false) == ContactRing.Far
                    && ContactRings.NavySetting("Australia", false, false, false) == ContactRing.Far && ContactRings.NavySetting("UK", false, false, true) == ContactRing.Medium
                    && ContactRings.NavySetting("Norway", false, false, true) == ContactRing.Close, "S1's navies");
        var cases = new[] { ("DESRON 15", ContactRing.Medium, 80.0), ("Frunze Group", ContactRing.Far, 110), ("Escort Flotilla 3", ContactRing.Far, 110),
                            ("East Sea Fleet Destroyer Flotilla", ContactRing.Medium, 80), ("Sovgavan Submarine Brigade", ContactRing.Close, 8), ("CVBG Kitty Hawk", ContactRing.Far, 110) };
        foreach (var (name, setting, nm) in cases)
        {
            CampaignSim sim = World();
            TaskForce group = AtSea(sim, name, OpenSea);
            Battles.RingNow ring = sim.Battles.RingOf(group);
            Assert.True(ring.Setting == setting && ring.Nm == nm && ring.Shrunk.Count == 0, $"{name}: {setting} {nm} nm ({ring.Setting} {ring.Nm}: {string.Join(", ", ring.Shrunk)})");
        }
        CampaignSim carrier = World();
        TaskForce kittyHawk = AtSea(carrier, "CVBG Kitty Hawk", OpenSea);
        Battles.RingNow none = carrier.Battles.RingOf(kittyHawk);
        Assert.True(none.Carrier && !none.AircraftUp && none.Nm == 110 && none.SurfaceFarNm == 110 && none.SurfaceMediumNm == 80 && none.SurfaceCloseNm == 50,
                    $"no aircraft up: the surface row, 110 ({none.Nm})");
        FlightAt(carrier, "18th TFW", "usaf_f-15c", "AirToAir", GeoPoint.Offset(OpenSea, 90, 200), CarrierHull(carrier, kittyHawk).Id);
        Battles.RingNow up = carrier.Battles.RingOf(kittyHawk);
        Assert.True(up.AircraftUp && up.Nm == 130 && up.FarNm == 130 && up.MediumNm == 100 && up.CloseNm == 70, $"an aircraft of hers up: the carrier row, 130 ({up.Nm})");
        Flight eagle = carrier.State.Flights.Last();
        Battles.RingNow flight = carrier.Battles.RingOf(eagle);
        Assert.True(flight.Setting == null && carrier.Battles.RingOf(AtSea(carrier, "DESRON 15", OpenSea)).Nm == 80, "a flight: no setting");
        eagle.Position = OpenSea;
        Assert.True(carrier.Battles.RingOf(eagle).Nm == 100, $"a flight in open sea: 100 ({carrier.Battles.RingOf(eagle).Nm})");

        CampaignSim coast = World();
        TaskForce desron = AtSea(coast, "DESRON 15", OffOkinawa);
        Battles.RingNow by = coast.Battles.RingOf(desron);
        Assert.True(by.FarNm == 65 && by.MediumNm == 50 && by.CloseNm == 40 && by.Nm == 50, $"by a coast: 65 / 50 / 40, Medium 50 ({by.FarNm} / {by.MediumNm} / {by.CloseNm})");
        coast.Battles.SetRing(desron, ContactRing.Close);
        Assert.True(coast.Battles.RingOf(desron).Nm == 40 && desron.Ring == ContactRing.Close, "set to Close: 40");
        coast.Battles.SetRing(desron, null);
        Assert.True(coast.Battles.RingOf(desron).Setting == ContactRing.Medium, "back to its navy's");
    }

    // A save without the setting reads as the navy's; one set is kept.
    public static void ASaveWithoutTheSettingReadsAsTheNavys()
    {
        CampaignSim sim = World();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea), flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(OpenSea, 0, 300));
        desron.Ring = ContactRing.Close;
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "rings" };
        string saved = CampaignSave.Write(sim.State, header);
        Assert.True(saved.Contains("\"Ring\""), "(the setting is written)");
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loads ({refused})");
        Assert.True(loaded.TaskForces.First(t => t.Id == desron.Id).Ring == ContactRing.Close && loaded.TaskForces.First(t => t.Id == flotilla.Id).Ring == null, "Close kept; none stays none");
        // (A save from before 1.0.4: no "Ring" at all.)
        string older = System.Text.RegularExpressions.Regex.Replace(saved, ",\"Ring\":(null|\"\\w+\")", "");
        Assert.True(!older.Contains("\"Ring\""), "(the older save has no setting)");
        CampaignState old = CampaignSave.Read(older, sim.State.Definition, out _, out refused);
        TaskForce oldDesron = old.TaskForces.First(t => t.Id == desron.Id);
        Assert.True(oldDesron.Ring == null && sim.Battles.SettingOf(oldDesron) == ContactRing.Medium, "read as its navy's: Medium");
    }

    // --- S2: what shrinks a ring --------------------------------------------------------------------------------------------------------

    // Each factor, multiplied, rounded, never below Close (S6.4).
    public static void EachFactorShrinksTheRing()
    {
        Assert.True(ContactRings.Shrunk(80, ContactRings.Shrink.HeavyRain, 50) == 68, "heavy rain x0.85: 68");
        Assert.True(ContactRings.Shrunk(110, ContactRings.Shrink.Fog, 50) == 66, "fog x0.6: 66");
        Assert.True(ContactRings.Shrunk(80, ContactRings.Shrink.RoughSea, 50) == 56, "sea state 6+ x0.7: 56");
        Assert.True(ContactRings.Shrunk(80, ContactRings.Shrink.Night, 50) == 64, "night x0.8: 64");
        Assert.True(ContactRings.Shrunk(110, ContactRings.Shrink.RadarsOff, 50) == 55, "radars off x0.5: 55");
        Assert.True(ContactRings.Shrunk(30, ContactRings.Shrink.Fast, 8) == 15, "a fast submarine x0.5: 15");
        Assert.True(ContactRings.Shrunk(110, ContactRings.Shrink.Night | ContactRings.Shrink.HeavyRain, 50) == 75, "night and heavy rain together: 75 (S5's example)");
        Assert.True(ContactRings.Shrunk(80, ContactRings.Shrink.Fog | ContactRings.Shrink.Night, 50) == 50 && ContactRings.FloorAtClose, "never below Close (S6.4): 80 x0.48 = 38 held at 50");
        Assert.True(string.Join(", ", ContactRings.Words(ContactRings.Shrink.RadarsOff | ContactRings.Shrink.HeavyRain | ContactRings.Shrink.Night)) == "night, heavy rain, radars off",
                    "the words in the order night, weather, radars");

        CampaignSim sim = World();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        desron.Ring = ContactRing.Far;
        Calm(sim, rain: true);
        Assert.True(sim.Battles.RingOf(desron).Nm == 94 && sim.Battles.RingOf(desron).Shrunk.SequenceEqual(new[] { "heavy rain" }), $"heavy rain at the group: 94 ({sim.Battles.RingOf(desron).Nm})");
        Calm(sim, fog: true);
        Assert.True(sim.Battles.RingOf(desron).Nm == 66, $"fog: 66 ({sim.Battles.RingOf(desron).Nm})");
        Calm(sim);
        Midnight(sim);
        Assert.True(sim.Battles.RingOf(desron).Nm == 88 && sim.Battles.RingOf(desron).Shrunk.SequenceEqual(new[] { "night" }), $"night: 88 ({sim.Battles.RingOf(desron).Nm})");
        Noon(sim);
        desron.Emcon = EmconSetting.Off;
        Assert.True(sim.Battles.RingOf(desron).Nm == 55 && sim.Battles.RingOf(desron).Shrunk.SequenceEqual(new[] { "radars off" }), $"radars off: 55 ({sim.Battles.RingOf(desron).Nm})");
        desron.Emcon = EmconSetting.Default;
        Calm(sim, seaState: 6);
        Assert.True(sim.Battles.RingOf(desron).Nm == 110, "a rough sea: nothing on a surface ring against a surface group");

        // A submarine: not at night; a rough sea on her own ring; fast, halved.
        TaskForce subron = AtSea(sim, "SUBRON 15", GeoPoint.Offset(OpenSea, 90, 60));
        subron.Ring = ContactRing.Far;
        Calm(sim);
        Midnight(sim);
        Assert.True(sim.Battles.RingOf(subron).Nm == 30, "a submarine: no night factor (30)");
        Noon(sim);
        Calm(sim, seaState: 6);
        Assert.True(sim.Battles.RingOf(subron).Nm == 21 && sim.Battles.RingOf(subron).Shrunk.SequenceEqual(new[] { "rough sea" }), $"sea state 6 on her ring: 21 ({sim.Battles.RingOf(subron).Nm})");
        Calm(sim);
        sim.Orders.SetCourse(subron, GeoPoint.Offset(subron.Position, 90, 100), append: false);
        subron.SpeedKnots = 20;
        Assert.True(sim.Battles.FastSubmarine(subron) && sim.Battles.RingOf(subron).Nm == 15 && sim.Battles.RingOf(subron).Shrunk.Contains("above 12 kn"), $"above 12 kn: 15 ({sim.Battles.RingOf(subron).Nm})");
        subron.SpeedKnots = 10;
        Assert.True(!sim.Battles.FastSubmarine(subron) && sim.Battles.RingOf(subron).Nm == 30, "at 10 kn: 30");
    }

    // --- S3: when a contact opens ------------------------------------------------------------------------------------------------------

    // DESRON 15 (Medium 80) and Frunze Group (Far 110) in open sea, the fog on: the four situations of S3's table.
    public static void TheFourSituations()
    {
        // He holds them, they don't: only his ring; he decides.
        CampaignSim a = World(fog: true);
        TaskForce frunze = AtSea(a, "Frunze Group", OpenSea), desron = AtSea(a, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 95));
        Holds(a, "blue", frunze);
        Assert.True(a.Battles.Detect() == null, "he holds them, 95 nm: beyond his 80, none (theirs doesn't count)");
        desron.Position = GeoPoint.Offset(OpenSea, 180, 75);
        Holds(a, "blue", frunze);
        Engagement his = a.Battles.Detect();
        Assert.True(his != null && !his.TheyOpened && his.RingNm == 80 && his.RingMoverId == desron.Id && his.RingSetting == ContactRing.Medium && Battles.AvoidAllowed(his),
                    $"75 nm: his ring opens it, Medium 80, Avoid allowed ({his?.RingNm}, theirs {his?.TheyOpened})");
        Assert.True(!his.Announcement.Contains("had not seen"), "no surprise");

        // They hold him, he doesn't: their ring, a surprise, no Avoid.
        CampaignSim b = World(fog: true);
        frunze = AtSea(b, "Frunze Group", OpenSea);
        desron = AtSea(b, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 115));
        Holds(b, "red", desron);
        Assert.True(b.Battles.Detect() == null, "they hold him, 115 nm: beyond their 110, none");
        desron.Position = GeoPoint.Offset(OpenSea, 180, 100);
        Holds(b, "red", desron);
        Engagement theirs = b.Battles.Detect();
        Assert.True(theirs != null && theirs.TheyOpened && theirs.RingNm == 110 && theirs.RingMoverId == frunze.Id && !Battles.AvoidAllowed(theirs),
                    $"100 nm: their ring opens it, 110, no Avoid ({theirs?.RingNm})");
        Assert.True(theirs.Announcement.Contains("is attacked by enemy forces we had not seen"), $"the surprise announcement ({theirs.Announcement})");
        Assert.True(!b.Battles.AvoidsByItself(theirs) && !b.Battles.Avoid(theirs) && !theirs.AvoidFailed, "Engage all, they opened it: no Avoid, nothing rolled, none by itself");
        // ((S6.3) The one exception: a group on Avoid contact caught at their ring still breaks away by itself, with
        // today's chance; the player's button stays refused.)
        desron.Rules = Rules.AvoidContact;
        Assert.True(Battles.AvoidContactBreaksAwayWhenCaught && b.Battles.AvoidsByItself(theirs) && !Battles.AvoidAllowed(theirs) && !b.Battles.Avoid(theirs) && !theirs.AvoidFailed,
                    "Avoid contact, caught: tries by itself, the player's Avoid still refused");
        bool broke = b.Battles.Avoid(theirs, byItself: true);
        Assert.True(broke || theirs.AvoidFailed, "its break-away rolled (away, or failed and the contact waits)");

        // Both hold each other: the larger ring; his when his is the larger.
        CampaignSim c = World(fog: true);
        frunze = AtSea(c, "Frunze Group", OpenSea);
        desron = AtSea(c, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 100));
        Holds(c, "blue", frunze);
        Holds(c, "red", desron);
        Engagement both = c.Battles.Detect();
        Assert.True(both != null && both.TheyOpened && both.RingNm == 110, "both hold, 100 nm: at the larger, theirs (110)");
        CampaignSim c2 = World(fog: true);
        frunze = AtSea(c2, "Frunze Group", OpenSea);
        desron = AtSea(c2, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Holds(c2, "blue", frunze);
        Holds(c2, "red", desron);
        Engagement larger = c2.Battles.Detect();
        Assert.True(larger != null && !larger.TheyOpened && larger.RingNm == 80 && Battles.AvoidAllowed(larger), "theirs on Close (50), 70 nm: his 80 is the larger, his");

        // Neither: none, however near.
        CampaignSim d = World(fog: true);
        AtSea(d, "Frunze Group", OpenSea);
        AtSea(d, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 30));
        Assert.True(d.Battles.Detect() == null, "neither holds the other, 30 nm: none");
    }

    // His side holds an enemy group by a fresh datum or a fresh report too (S3), not by a stale contact.
    public static void HeHoldsByADatumOrAReport()
    {
        CampaignSim sim = World(fog: true);
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea);
        AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 75));
        Assert.True(!sim.Battles.HisHolds("blue", frunze), "(nothing held)");
        sim.State.IntelOf("blue").Contacts[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = frunze.Position, LastSeen = sim.State.Now.AddHours(-2) };
        Assert.True(!sim.Battles.HisHolds("blue", frunze) && sim.Battles.Detect() == null, "a contact 2 h old: not held");
        sim.State.IntelOf("blue").Datums[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = frunze.Position, LastSeen = sim.State.Now, DatumOuterNm = 120, DatumFrom = OpenSea };
        Assert.True(sim.Battles.HisHolds("blue", frunze) && sim.Battles.Detect() != null, "a fresh datum: held, contact");
        sim.State.IntelOf("blue").Datums.Clear();
        var report = new IntelReport { SideId = "blue", AboutSideId = "red", Kind = ReportKind.GroupAtSea, At = sim.State.Now, MoverId = frunze.Id, Area = frunze.Position, AreaNm = 40, Text = "test" };
        sim.State.IntelReports.Of("blue").Reports.Add(report);
        report.Id = 777;
        sim.State.IntelOf("blue").ReportAreas.Add(new Contact { MoverId = -777, Kind = ContactKind.Surface, LastSeen = sim.State.Now, DatumOuterNm = 40, DatumHalfAngleDeg = 180, DatumFrom = frunze.Position, Position = frunze.Position });
        Assert.True(sim.Battles.HisHolds("blue", frunze), "a fresh report whose area holds it: held");
        frunze.Position = GeoPoint.Offset(OpenSea, 90, 60);
        Assert.True(!sim.Battles.HisHolds("blue", frunze), "gone out of the report's area: not held");
    }

    // A submarine nobody holds: no contact against her will, slow or fast. (Above 12 kn
    // only her own ring halves: unheld, she is caught at no ring.)
    public static void AFastSubmarineOnlyHalvesHerOwnRing()
    {
        CampaignSim sim = World(fog: true);
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea), subron = AtSea(sim, "SUBRON 15", GeoPoint.Offset(OpenSea, 180, 60));
        Holds(sim, "blue", frunze);
        Assert.True(sim.Battles.Detect() == null, "his boat 60 nm off, unheard: none (her own ring 15)");
        sim.Orders.SetCourse(subron, GeoPoint.Offset(subron.Position, 180, 100), append: false);
        subron.SpeedKnots = 18;
        Holds(sim, "blue", frunze);
        Assert.True(sim.Battles.FastSubmarine(subron) && sim.Battles.Detect() == null, "at 18 kn, inside Frunze Group's 110, unheard: still none");
        Assert.True(sim.Battles.RingOf(subron).Nm == 8 && sim.Battles.RingOf(subron).Shrunk.Contains("above 12 kn"), $"her own ring halved (15 x0.5, held at Close 8: {sim.Battles.RingOf(subron).Nm})");

        // The enemy's boat above 12 kn inside his ring, held by nobody: none.
        CampaignSim theirs = World(fog: true);
        TaskForce kilos = AtSea(theirs, "Sovgavan Submarine Brigade", OpenSea);
        AtSea(theirs, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 60));
        theirs.Orders.SetCourse(kilos, GeoPoint.Offset(kilos.Position, 0, 100), append: false);
        kilos.SpeedKnots = 16;
        Assert.True(theirs.Battles.FastSubmarine(kilos) && theirs.Battles.Detect() == null, "their boats at 16 kn inside DESRON 15's 80, unheard: none");
        Holds(theirs, "blue", kilos);
        Engagement caught = theirs.Battles.Detect();
        Assert.True(caught != null && !caught.TheyOpened && caught.RingNm == 80, $"held: his 80 catches them ({caught?.RingNm})");
    }

    // ((S6.3) The break-away exception never reaches the surprise submarine: no Avoid of either kind against it, as today.)
    public static void TheSurpriseSubmarineStillHasNoAvoid()
    {
        var e = new Engagement { Id = 1, PlayerSideId = "blue", EnemySideId = "red", TheyOpened = true };
        e.Contacts.Add(new TaskForce { Id = 2, SideId = "blue", Rules = Rules.AvoidContact });
        e.Contacts.Add(new TaskForce { Id = 3, SideId = "red", HiddenSub = true });
        Assert.True(!Battles.AvoidAllowed(e) && !Battles.BreakAwayAllowed(e), "the surprise submarine: no Avoid, no break-away");
        e.Contacts.RemoveAt(1);
        e.Contacts.Add(new TaskForce { Id = 4, SideId = "red" });
        Assert.True(!Battles.AvoidAllowed(e) && Battles.BreakAwayAllowed(e), "a real group that opened it: no button, the break-away allowed");
    }

    // --- S6: the readings ---------------------------------------------------------------------------------------------------------------

    // S6.1: against a submarine a group uses its own usual ring (80 for DESRON 15), the sea state x0.7 on it; the boat's own ring is hers.
    public static void S61AgainstASubmarineItsOwnRing()
    {
        Assert.True(ContactRings.AgainstSubmarineOwnRing, "(the reading switched on)");
        CampaignSim sim = World();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea), kilos = AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(OpenSea, 90, 70));
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && !contact.TheyOpened && contact.RingNm == 80, $"his 80 against the boats at 70 nm ({contact?.RingNm})");
        Assert.True(contact.Ranges.ContactNm == 80 && contact.Ranges.CloseMinNm == ContactRanges.SubmarineCloseMinNm && contact.Ranges.CloseMaxNm == 80,
                    $"the battle opens at 80, the boats' close minimum 8 kept ({contact.Ranges.CloseMinNm}-{contact.Ranges.CloseMaxNm})");
        CampaignSim rough = World();
        desron = AtSea(rough, "DESRON 15", OpenSea);
        kilos = AtSea(rough, "Sovgavan Submarine Brigade", GeoPoint.Offset(OpenSea, 90, 70));
        Calm(rough, seaState: 6);
        Assert.True(rough.Battles.Detect() == null, "sea state 6: 80 x0.7 = 56 against the boats at 70 nm: none");
        kilos.Position = GeoPoint.Offset(OpenSea, 90, 50);
        Engagement near = rough.Battles.Detect();
        Assert.True(near != null && near.RingNm == 56, $"at 50 nm: 56 ({near?.RingNm})");
    }

    // S6.2: a Soviet group with no anti-ship missiles is on Medium; any navy not named is on Medium.
    public static void S62SovietWithoutMissilesAndOthersOnMedium()
    {
        Assert.True(ContactRings.NavySetting("Soviet", false, false, false) == ContactRing.Medium, "Soviet, no anti-ship missiles: Medium");
        Assert.True(ContactRings.NavySetting("Iceland", false, false, true) == ContactRing.Medium && ContactRings.NavySetting(null, false, false, false) == ContactRing.Medium, "a navy not named: Medium");
    }

    // S6.3: his group on Avoid contact opens no fight with its own ring; their ring still catches it.
    public static void S63AvoidContactOpensNoRing()
    {
        Assert.True(ContactRings.AvoidOpensNoRing, "(the reading switched on)");
        CampaignSim sim = World(fog: true);
        // ((NothingToFight) A group breaking away is only a contact while the other's weapons reach it: 20 nm.)
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea), desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 20));
        desron.Rules = Rules.AvoidContact;
        Holds(sim, "blue", frunze);
        Assert.True(sim.Battles.Detect() == null, "on Avoid contact, holding them at 20 nm: none");
        Holds(sim, "red", desron);
        Engagement caught = sim.Battles.Detect();
        Assert.True(caught != null && caught.TheyOpened && caught.RingNm == 110,
                    $"they hold it: their ring catches it ({caught?.RingNm}, {caught?.TheyOpened}; nothing to fight {sim.Battles.NothingToFight(desron, frunze, 70)}, they hold {sim.Battles.EnemyHolds(frunze, desron)})");
    }

    // S6.4 and S6.5 in the campaign: a carrier's ring needs a flight of hers in the air; the floor holds a fogged Close ring at Close.
    public static void S64AndS65TheFloorAndTheCarriersAircraft()
    {
        CampaignSim sim = World();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        desron.Ring = ContactRing.Close;
        Calm(sim, fog: true);
        Assert.True(sim.Battles.RingOf(desron).Nm == 50, $"Close in fog: held at 50 ({sim.Battles.RingOf(desron).Nm})");
        Calm(sim);
        TaskForce kittyHawk = AtSea(sim, "CVBG Kitty Hawk", GeoPoint.Offset(OpenSea, 0, 300));
        Assert.True(!sim.Battles.AircraftUp(kittyHawk), "none of hers up");
        Flight other = FlightAt(sim, "18th TFW", "usaf_f-15c", "AirToAir", GeoPoint.Offset(OpenSea, 0, 280));
        Assert.True(!sim.Battles.AircraftUp(kittyHawk), "a field's flight up near her: not hers");
        other.CarrierHullId = CarrierHull(sim, kittyHawk).Id;
        Assert.True(sim.Battles.AircraftUp(kittyHawk) && sim.Battles.RingOf(kittyHawk).Nm == 130, "a flight launched from her in the air: the carrier row");
    }

    // --- S4: who is pulled in -----------------------------------------------------------------------------------------------------------

    // The can-join distance: twice the contact ring, never under 100 nm, never over 200; aircraft and fields 250 (was 300).
    public static void TheCanJoinDistances()
    {
        Assert.True(ContactRings.ShipJoinNm(40) == 100 && ContactRings.ShipJoinNm(50) == 100 && ContactRings.ShipJoinNm(80) == 160 && ContactRings.ShipJoinNm(110) == 200
                    && ContactRings.ShipJoinNm(130) == 200, "2x, clamped 100-200");
        Assert.True(ContactRings.AirJoinNm == 250, "aircraft and fields 250");
        CampaignSim sim = World();
        AtSea(sim, "Frunze Group", OpenSea).Ring = ContactRing.Close;
        AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact.RingNm == 80 && contact.ShipJoinNm == 160 && contact.AirJoinNm == 250 && Battles.JoinRanges(contact) == (160, 250), "a contact at 80: ships 160, aircraft 250");
        var (his, theirs, ships, aircraft) = sim.Battles.JoinArea(contact);
        Assert.True(GeoPoint.DistanceNm(his, contact.HisAt) < 0.01 && ships == 160 && aircraft == 250 && contact.ApartNm > 69 && contact.ApartNm < 71, "the area's ends and distances for the screens");
    }

    // A ringed contact by hand: his group at `his`, theirs at `theirs`, the ring `ring`.
    private static Engagement Ringed(CampaignSim sim, GeoPoint his, GeoPoint theirs, double ring, int id = 900)
    {
        var e = new Engagement
        {
            Id = id, Point = GeoPoint.Midpoint(his, theirs), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red", RingNm = ring, HisAt = his, TheirAt = theirs,
            RingCentre = his, ShipJoinNm = ContactRings.ShipJoinNm(ring), AirJoinNm = ContactRings.AirJoinNm, ApartNm = GeoPoint.DistanceNm(his, theirs),
        };
        e.Ranges = ContactRanges.OpenSea.Ringed(ring, e.ShipJoinNm, e.AirJoinNm);
        return e;
    }

    // The can-join area is a racetrack round the two groups, one for both sides: within the distance of the enemy end only; beside the middle
    // of the stretch, beyond both ends' circles but within the distance of the stretch; just outside.
    public static void TheCanJoinAreaIsARacetrack()
    {
        CampaignSim sim = World();
        GeoPoint his = OpenSea, theirs = GeoPoint.Offset(OpenSea, 90, 105);
        Engagement e = Ringed(sim, his, theirs, 110);
        Assert.True(e.ShipJoinNm == 200, "(ships 200)");
        GeoPoint enemyEnd = GeoPoint.Offset(theirs, 90, 190);
        Assert.True(GeoPoint.DistanceNm(enemyEnd, his) > 200 && Battles.CanJoinAt(e, enemyEnd, air: false), "within 200 of the enemy end only: in");
        GeoPoint middle = GeoPoint.Offset(GeoPoint.Midpoint(his, theirs), 0, 196);
        Assert.True(GeoPoint.DistanceNm(middle, his) > 200 && GeoPoint.DistanceNm(middle, theirs) > 200 && Battles.CanJoinAt(e, middle, air: false),
                    $"196 nm beside the middle, {GeoPoint.DistanceNm(middle, his):0} and {GeoPoint.DistanceNm(middle, theirs):0} from the ends: in");
        GeoPoint outside = GeoPoint.Offset(GeoPoint.Midpoint(his, theirs), 0, 205);
        Assert.True(!Battles.CanJoinAt(e, outside, air: false), "205 nm beside the middle: out");
        Assert.True(Battles.CanJoinAt(e, GeoPoint.Offset(theirs, 90, 249), air: true) && !Battles.CanJoinAt(e, GeoPoint.Offset(theirs, 90, 252), air: true), "aircraft and fields: 250");
        Assert.InRange(ContactRings.ToSegmentNm(middle, his, theirs), 195, 197, "the distance to the stretch");
    }

    // The must-fight area replaces the fixed 100 nm core: a racetrack at the contact's distance round the two groups. Of his: a group within it
    // of the enemy end only fights; one 90 nm off the stretch (within 100 nm of the contact's point, where the old core took it) does not, and
    // is on the "Can join" list, unticked; ticked it joins (InReach, the preset), unticked again it is out.
    public static void MustFightReplacesTheCoreAndTicksBringTheRest()
    {
        CampaignSim sim = World();
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea), desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.RingNm == 80, "(his 80)");
        sim.State.PendingEngagement = contact;
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(OpenSea, 0, 70));
        TaskForce tarawa = AtSea(sim, "ARG Tarawa", GeoPoint.Offset(contact.Point, 90, 90));
        Assert.True(GeoPoint.DistanceNm(flotilla.Position, frunze.Position) <= 80 && GeoPoint.DistanceNm(flotilla.Position, desron.Position) > 80, "(the flotilla within 80 of the enemy end only)");
        Assert.True(GeoPoint.DistanceNm(tarawa.Position, contact.Point) < Battles.AlwaysJoinNm && ContactRings.ToSegmentNm(tarawa.Position, contact.HisAt, contact.TheirAt) > 80, "(Tarawa inside the old core, outside the new)");
        List<Mover> ours = sim.Battles.InReach(contact, "blue");
        Assert.True(ours.Contains(flotilla) && Battles.MustFight(contact, flotilla.Position), "within 80 of the enemy end: must fight");
        Assert.True(!ours.Contains(tarawa), "90 nm off: not in the fight unticked");
        var list = sim.Battles.CanJoin(contact);
        Assert.True(list.Any(x => x.Mover == tarawa && !x.Ticked) && !list.Any(x => x.Mover == flotilla || x.Mover == desron), "on the list, unticked; the must-fight ones aren't");
        Assert.True(!ContactDefaults.Preset(sim, contact).TaskForces.Contains(tarawa), "unticked: not deployed (no auto-resolve, no battle)");
        Assert.True(sim.Battles.Tick(contact, tarawa.Id, true) && sim.Battles.InReach(contact, "blue").Contains(tarawa) && ContactDefaults.Preset(sim, contact).TaskForces.Contains(tarawa),
                    "ticked: joins as a joining group, deployed");
        Assert.True(sim.Battles.CanJoin(contact).Any(x => x.Mover == tarawa && x.Ticked), "shown ticked");
        sim.Battles.Tick(contact, tarawa.Id, false);
        Assert.True(!sim.Battles.InReach(contact, "blue").Contains(tarawa), "unticked again: out");
        Assert.True(!sim.Battles.Tick(contact, frunze.Id, true), "an enemy group can't be ticked");
        tarawa.Position = GeoPoint.Offset(contact.Point, 90, 175);
        Assert.True(!sim.Battles.CanJoin(contact).Any(x => x.Mover == tarawa) && !sim.Battles.Tick(contact, tarawa.Id, true), "beyond 160 nm of the stretch: not on the list");
        // His flight 240 nm off the stretch: on the list; 260: not.
        Flight eagle = FlightAt(sim, "18th TFW", "usaf_f-15c", "AirToAir", GeoPoint.Offset(contact.TheirAt, 0, 240));
        Assert.True(sim.Battles.CanJoin(contact).Any(x => x.Mover == eagle && !x.Ticked) && !sim.Battles.InReach(contact, "blue").Contains(eagle), "a flight 240 nm off: on the list, unticked");
        eagle.Position = GeoPoint.Offset(contact.TheirAt, 0, 260);
        Assert.True(!sim.Battles.CanJoin(contact).Any(x => x.Mover == eagle), "260 nm off: not");
    }

    // The far AI task force's rule: the five outcomes of the useful rule (pure), its own order and "cannot fight" in the campaign, and an enemy
    // group inside the can-join area joining by that rule, never by a tick.
    public static void TheAiFarGroupsRule()
    {
        Doctrine soviet = Doctrine.Soviet;
        Assert.True(ContactRings.Useful(1.3, 1.6, soviet, false) == ContactRings.FarChoice.NotNeeded, "1.3 without it (>= 1.2): not needed");
        Assert.True(ContactRings.Useful(0.2, 0.4, soviet, false) == ContactRings.FarChoice.NoUse, "0.4 with it (< 0.5): no use");
        Assert.True(ContactRings.Useful(0.8, 1.1, soviet, false) == ContactRings.FarChoice.Joins, "in between: joins");
        Assert.True(ContactRings.Useful(0.8, 1.7, soviet, true) == ContactRings.FarChoice.LeavesItsJob, "on another job, 1.7 with it (>= 1.6): leaves its job and joins");
        Assert.True(ContactRings.Useful(0.8, 1.1, soviet, true) == ContactRings.FarChoice.KeepsItsJob, "on another job, 1.1: keeps its job");
        Assert.True(Doctrine.UsNavy.CloseOdds == 1.3 && Doctrine.Japanese.OpportunityOdds == 2.5 && Doctrine.Australian.WithdrawOdds == 0.75, "(the navies' figures read from Doctrine)");

        CampaignSim sim = World();
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea), desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Engagement contact = sim.Battles.Detect();
        TaskForce eastSea = AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(contact.TheirAt, 0, 120));
        Assert.True(!Battles.MustFight(contact, eastSea.Position) && Battles.CanJoinAt(contact, eastSea.Position, air: false), "(the East Sea Fleet in the can-join area, beyond the must-fight one)");
        ContactRings.FarChoice free = sim.Battles.FarChoiceOf(contact, eastSea);
        Console.WriteLine($"    East Sea Fleet free: {free}");
        Assert.True(sim.Battles.InReach(contact, "red").Contains(eastSea) == ContactRings.JoinsBy(free), $"in the fight as its choice says ({free})");
        Assert.True(!sim.Battles.Tick(contact, eastSea.Id, true) && !sim.Battles.CanJoin(contact).Any(x => x.Mover == eastSea), "never on his list");
        SideAiState ai = sim.AI.Memory("red");
        var chase = new InterceptTask { Id = sim.State.NextId(), MoverId = eastSea.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now };
        ai.Tasks.Add(chase);
        Assert.True(sim.Battles.FarChoiceOf(contact, eastSea) == ContactRings.FarChoice.OwnOrder && sim.Battles.InReach(contact, "red").Contains(eastSea), "sent at DESRON 15: its own order, joins");
        ai.Tasks.Remove(chase);
        ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = eastSea.Id });
        Assert.True(sim.Battles.FarChoiceOf(contact, eastSea) == ContactRings.FarChoice.CannotFight && !sim.Battles.InReach(contact, "red").Contains(eastSea), "on its way home: stays out");
        eastSea.Position = GeoPoint.Offset(contact.TheirAt, 0, 230);
        ai.Tasks.RemoveAll(t => t.MoverId == eastSea.Id);
        ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = eastSea.Id, TargetId = desron.Id, Why = "test", Since = sim.State.Now });
        Assert.True(!sim.Battles.InReach(contact, "red").Contains(eastSea), "beyond the can-join area: out, whatever its order");
    }

    // An enemy flight beyond the must-fight area joins only when the fight is its own mission.
    public static void AnEnemyFlightJoinsOnlyOnItsOwnMission()
    {
        CampaignSim sim = World();
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea), desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Engagement contact = sim.Battles.Detect();
        Flight bear = FlightAt(sim, "Bear Regiment", "wp_tu-142m", "ASW", GeoPoint.Offset(contact.TheirAt, 0, 200));
        Assert.True(!sim.Battles.InReach(contact, "red").Contains(bear), "a flight on no mission of this fight: out");
        sim.AI.Memory("red").Tasks.Add(new AirMissionTask { Id = sim.State.NextId(), Mission = DynamicCampaignMod.Core.AI.AirMission.Strike, MoverId = bear.Id, TargetId = desron.Id, Launched = true, Since = sim.State.Now, SquadronId = bear.SquadronId, Callsign = "Test 1" });
        Assert.True(sim.Battles.InReach(contact, "red").Contains(bear), "striking DESRON 15: in");
    }

    // --- S4: the enemy's fields -------------------------------------------------------------------------------------------------------

    // Knevichi (24 Backfires) 180 nm off a contact of a lone destroyer: beyond the must-fight area, its commander sends one flight of 4 when it
    // is useful; 2 when it has fewer to spare; with fighters there too, 4 and 4, 8 at most; inside the must-fight area all it has ready; its
    // runway out, nothing. His Kadena, its runway out, is offered nothing either.
    public static void TheEnemyFieldsFlights()
    {
        CampaignSim sim = World();
        BaseDefinition knevichi = sim.State.Definition.Base("knevichi");
        GeoPoint field = sim.State.Position(knevichi), his = GeoPoint.Offset(field, 150, 180), theirs = GeoPoint.Offset(his, 150, 30);
        // A lone destroyer of his there.
        TaskForce desron = AtSea(sim, "DESRON 15", his);
        desron.Ships.RemoveRange(1, desron.Ships.Count - 1);
        Engagement e = Ringed(sim, his, theirs, 40);
        e.Contacts.Add(desron);
        Assert.True(!Battles.MustFight(e, field) && Battles.CanJoinAt(e, field, air: true), "(Knevichi beyond the must-fight area, in the air reach)");
        List<AirfieldSortie> sorties = sim.Battles.EnemySorties(e, 1, 0);
        Console.WriteLine($"    Knevichi: {string.Join(", ", sorties.Select(s => $"{s.Count} {s.UnitIni} {s.LoadoutName}"))}");
        Assert.True(sorties.Sum(s => s.Count) == ContactRings.FieldFlight && sorties.All(s => s.Squadron.BaseId == "knevichi"), "one flight of 4");
        Squadron backfires = sim.State.Squadrons.First(s => s.Name == "Backfire Regiment");
        // (3 ready: a third kept, 2 to spare.)
        foreach (Airframe a in backfires.Airframes.Where(a => a.Status == AirframeStatus.Ready).Skip(3).ToList())
            a.Status = AirframeStatus.Maintenance;
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).Sum(s => s.Count) == ContactRings.FieldFlightFewer, $"3 ready, 1 kept: 2 ({sim.Battles.EnemySorties(e, 1, 0).Sum(s => s.Count)})");
        foreach (Airframe a in backfires.Airframes.Where(a => a.Status == AirframeStatus.Ready).Skip(2).ToList())
            a.Status = AirframeStatus.Maintenance;
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).Count == 0, "2 ready, 1 kept: 1 to spare, no flight (OPEN: FlightOf)");
        foreach (Airframe a in backfires.Airframes.Where(a => a.Status == AirframeStatus.Maintenance))
            a.Status = AirframeStatus.Ready;
        Squadron interceptors = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        interceptors.BaseId = "knevichi";
        List<AirfieldSortie> both = sim.Battles.EnemySorties(e, 1, 1);
        Console.WriteLine($"    both: {string.Join(", ", both.Select(s => $"{s.Count} {s.UnitIni} {s.LoadoutName}"))}");
        Assert.True(both.Sum(s => s.Count) <= 2 * ContactRings.FieldFlight && both.Where(s => AirRoles.Of(s.LoadoutName) == AirRole.AirSuperiority).Sum(s => s.Count) <= ContactRings.FieldFlight
                    && both.Where(s => AirRoles.Of(s.LoadoutName) != AirRole.AirSuperiority).Sum(s => s.Count) <= ContactRings.FieldFlight, "both kinds: 4 and 4, 8 at most");
        Assert.True(both.Sum(s => s.Count) == 2 * ContactRings.FieldFlight, $"both kinds needed: 8 ({both.Sum(s => s.Count)})");
        interceptors.BaseId = "sokol";
        Engagement inside = Ringed(sim, his, theirs, 200, id: 901);
        inside.Contacts.Add(desron);
        int all = sim.Battles.EnemySorties(inside, 1, 0).Sum(s => s.Count);
        Assert.True(Battles.MustFight(inside, field) && all > ContactRings.FieldFlight, $"inside the must-fight area: what it has ready, none kept ({all})");
        sim.State.RunwayDamagedUntil["knevichi"] = sim.State.Now.AddHours(10);
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).Count == 0 && sim.Battles.EnemySorties(inside, 1, 0).Count == 0, "its runway out: nothing");

        // His side: Kadena's ready F-15s offered, nothing once its runway is out.
        CampaignSim blue = World();
        GeoPoint kadena = blue.State.Position(blue.State.Definition.Base("kadena"));
        Engagement near = Ringed(blue, GeoPoint.Offset(kadena, 270, 150), GeoPoint.Offset(kadena, 270, 180), 50, id: 902);
        Assert.True(blue.Battles.AirfieldsInReach(near, "blue").Any(f => f.Squadron.Name == "18th TFW"), "Kadena offered");
        blue.State.RunwayDamagedUntil["kadena"] = blue.State.Now.AddHours(10);
        Assert.True(!blue.Battles.AirfieldsInReach(near, "blue").Any(f => f.Squadron.Name == "18th TFW"), "its runway out: offered nothing");
    }

    // A flight's home field beyond 250 nm stands in the battle only when its side has no other field in it.
    public static void TheFarHomeFieldRule()
    {
        CampaignSim sim = World();
        GeoPoint misawa = sim.State.Position(sim.State.Definition.Base("misawa"));
        Flight viper = FlightAt(sim, "432nd TFW", "usaf_f-4e", "AirToAir", new GeoPoint(27.5, 125.0));
        Engagement nearKadena = Ringed(sim, viper.Position, GeoPoint.Offset(viper.Position, 0, 30), 50);
        Assert.True(sim.Battles.InReach(nearKadena, "blue").Contains(viper), "(Viper 1 in the fight)");
        Assert.True(!sim.Battles.SourceFields(nearKadena).Contains("misawa"), "Kadena within 250 nm: Misawa, 700 nm off, not placed");
        viper.Position = GeoPoint.Offset(misawa, 90, 500);
        Engagement alone = Ringed(sim, viper.Position, GeoPoint.Offset(viper.Position, 0, 30), 50, id: 903);
        Assert.True(!sim.State.Definition.bases.Any(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue" && Battles.CanJoinAt(alone, BattleFields.PlaceOf(b), air: true)),
                    "(no field of his within 250 nm)");
        Assert.True(sim.Battles.SourceFields(alone).Contains("misawa"), "none of his own near: Misawa placed");
    }

    // --- S4: lane traffic ------------------------------------------------------------------------------------------------------------------

    private static NavGrid _pacificNav;

    // Lane escorts and merchants in a ringed contact only when the lane is what the fight is about: a group of his covering it, an enemy boat
    // in a box on it; none otherwise, whatever its chance before.
    public static void LaneTrafficOnlyWhenTheLaneIsTheFight()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.fogOfWar = false;
        _pacificNav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _pacificNav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Now = sim.State.Now.Date.AddDays(1);
        sim.Lanes.Update();
        sim.Attrition.Update();
        LaneSegment segment = sim.Lanes.Network.SegmentsOf("blue").First(s => s.LengthNm >= 60 && !s.Shared);
        SupplyLane lane = segment.Lanes[0];
        TaskForce ours = Lone(sim, "blue", segment.Mid), boat = Lone(sim, "red", GeoPoint.Offset(segment.Mid, 0, 20));
        int id = 60000;
        List<TaskForce> Traffic()
        {
            Engagement e = Ringed(sim, ours.Position, boat.Position, 50, id++);
            e.Contacts.Add(ours);
            e.Contacts.Add(boat);
            return sim.Traffic.For(e, new List<BattleUnit>()).Where(t => t.Group.SideId == "blue").Select(t => t.Group).ToList();
        }
        Assert.True(Enumerable.Range(0, 20).All(_ => Traffic().Count == 0), "nobody there for the lane: no traffic, ever");
        ours.Mission = new GroupMission { Kind = MissionKind.CoverLane, SegmentId = segment.Id, Point = segment.Mid };
        Assert.True(Enumerable.Range(0, 5).All(_ => Traffic().Count == 1), "his group covering it: its traffic, every time");
        Assert.True(Traffic().Single().Convoy.LaneKey != null, "(a lane's traffic)");
        ours.Mission = null;
        sim.AI.Memory("red").Tasks.Add(new LaneTask { Id = sim.State.NextId(), MoverId = boat.Id, Lane = lane.Key, Name = lane.Name, Center = segment.Mid });
        Assert.True(Traffic().Count == 1, "an enemy boat in a box on it: its traffic");
    }

    private static TaskForce Lone(CampaignSim sim, string side, GeoPoint at)
    {
        string unit = side == "blue" ? "usn_dd_spruance" : "test_ssn";
        var group = new TaskForce { Id = sim.State.NextId(), Name = $"Test {side}", SideId = side, Position = at, Nation = side == "blue" ? "US" : "Soviet" };
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = sim.Catalog.Ship(unit) != null ? unit : "test_ssn", Name = "Test" };
        Logistics.Fill(hull, sim.Catalog.Ship(hull.UnitIni));
        group.Ships.Add(hull);
        sim.State.TaskForces.Add(group);
        return group;
    }

    // --- S3 on a side the game master owns: its faked hold for opening a contact (its own sensor picture) ------------

    // East Asia 1985 with red taken over (Knowledge.Thin: its sweep looks for his submarines only), nothing of red's at sea or aloft, a lone
    // Spruance of his and a lone Krivak II of red's in the open Pacific, far from every base.
    private static readonly GeoPoint Far = new GeoPoint(25, 150);

    private static (CampaignSim Sim, TaskForce His, TaskForce Red) ThinWorld()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.Battles.Lookout = false;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.State.Flights.RemoveAll(f => f.SideId == "red");
        TaskForce his = LoneOf(sim, "blue", "usn_dd_spruance", "US", Far), red = LoneOf(sim, "red", "wp_skr_krivak2", "Soviet", GeoPoint.Offset(Far, 90, 60));
        Assert.True(DynamicCampaignMod.Core.Intel.Knowledge.Thin(sim.State, "red"), "(red sweeps thin)");
        Assert.True(!sim.State.Definition.bases.Any(b => sim.State.OwnerOf(b.id) == "red" && GeoPoint.DistanceNm(sim.State.Position(b), Far) < 400), "(no base of red's near)");
        return (sim, his, red);
    }

    private static TaskForce LoneOf(CampaignSim sim, string side, string unit, string nation, GeoPoint at)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = $"Lone {side} {unit}", SideId = side, Position = at, Nation = nation, SpeedKnots = 20 };
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = unit, Nation = nation };
        Logistics.Fill(hull, sim.Catalog.Ship(unit));
        group.Ships.Add(hull);
        sim.State.TaskForces.Add(group);
        return group;
    }

    // A ship of red's (its flat table's 70 nm against a ship) holds his surface group at 60 nm, not at 80; nothing in range, only his ring can
    // open it.
    public static void AThinSidesShipHoldsWithinItsSensors()
    {
        var (sim, his, red) = ThinWorld();
        Assert.True(sim.Battles.EnemyHolds(red, his), "a Krivak II at 60 nm: held");
        red.Position = GeoPoint.Offset(Far, 90, 80);
        Assert.True(!sim.Battles.EnemyHolds(red, his), "at 80 nm: not held");
        red.Position = GeoPoint.Offset(Far, 90, 78);
        Assert.True(sim.Battles.Detect() == null, "78 nm, he holds nothing, they hold nothing: none");
        sim.State.IntelOf("blue").Contacts[red.Id] = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = red.Position, LastSeen = sim.State.Now, Count = 1 };
        Engagement mine = sim.Battles.Detect();
        Assert.True(mine != null && !mine.TheyOpened && mine.RingNm == 80, $"he holds it: his ring opens it ({mine?.RingNm}, theirs {mine?.TheyOpened})");
        CampaignSim near = ThinWorld().Sim;
        Engagement theirs = near.Battles.Detect();
        Assert.True(theirs != null && theirs.TheyOpened && theirs.RingNm == 110, $"60 nm, held by red's ship: theirs at its Far 110 ({theirs?.RingNm})");
    }

    // A recon aircraft of red's (200 nm) holds him at 150 nm; a base of red's (100 nm) at 90 nm; his submarine only by red's real contacts.
    public static void AThinSidesAircraftBaseAndSubmarines()
    {
        var (sim, his, red) = ThinWorld();
        red.Position = GeoPoint.Offset(Far, 0, 600);
        Assert.True(!sim.Battles.EnemyHolds(red, his), "(nothing of red's near: not held)");
        var recon = new Flight { Id = sim.State.NextId(), Name = "Recon 9", SideId = "red", Nation = "Soviet", UnitIni = "wp_tu-95rt", Position = GeoPoint.Offset(Far, 90, 150), FuelNm = 5000, MaxFuelNm = 5000 };
        sim.State.Flights.Add(recon);
        Assert.True(sim.Battles.EnemyHolds(red, his), "a Tu-95RT at 150 nm: held");
        sim.State.Flights.Remove(recon);

        GeoPoint port = sim.State.Position(sim.State.Definition.bases.First(b => b.id == "vladivostok"));
        his.Position = Enumerable.Range(0, 36).Select(i => GeoPoint.Offset(port, i * 10, 90)).First(p => sim.Orders.Nav.IsNavigable(p));
        Assert.True(sim.Battles.EnemyHolds(red, his), "90 nm off a base of red's: held");
        his.Position = Far;

        TaskForce boat = LoneOf(sim, "blue", "usn_ssn_sturgeon", "US", GeoPoint.Offset(Far, 0, 10));
        red.Position = GeoPoint.Offset(Far, 0, 30);
        Assert.True(sim.Battles.IsSubmarineGroup(boat), "(a submarine of his)");
        Assert.True(!sim.Battles.EnemyHolds(red, boat), "his submarine 20 nm from red's ship, not in red's contacts: not held");
        sim.State.IntelOf("red").Contacts[boat.Id] = new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = boat.Position, LastSeen = sim.State.Now, Count = 1 };
        Assert.True(sim.Battles.EnemyHolds(red, boat), "in red's contacts: held");
    }

    // The fake's cost: the side's sensors made at most once a step however many of his movers are looked at, and only when their ring reaches
    // one of his and nothing cheaper decides it.
    public static void TheThinSidesHoldIsMadeOnceAStep()
    {
        var (sim, _, red) = ThinWorld();
        LoneOf(sim, "blue", "usn_dd_spruance", "US", GeoPoint.Offset(Far, 180, 20));
        LoneOf(sim, "blue", "usn_dd_spruance", "US", GeoPoint.Offset(Far, 270, 20));
        DynamicCampaignMod.Core.Intel.Detection detection = sim.Battles.Detection;
        Assert.True(detection != null, "(the sim's own sweep)");
        int before = detection.HoldBuilds;
        sim.Battles.Detect();
        Assert.True(detection.HoldBuilds == before + 1, $"three of his in reach: the sensors made once ({detection.HoldBuilds - before})");
        sim.Battles.Detect();
        Assert.True(detection.HoldBuilds == before + 2, "the next step: once again");
        red.Position = GeoPoint.Offset(Far, 90, 300);
        int far = detection.HoldBuilds;
        sim.Battles.Detect();
        Assert.True(detection.HoldBuilds == far, "out of every ring of theirs: never asked");
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Core", "Intel", "Detection.cs"));
        int start = source.IndexOf("public bool UnitsHold(", StringComparison.Ordinal), end = source.IndexOf("public void BeginHolds()", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "(found)");
        string body = source.Substring(start, end - start);
        foreach (string linq in new[] { ".Any(", ".Where(", ".Select(", ".First", "new List", ".ToList(" })
            Assert.True(!body.Contains(linq), $"no {linq} in UnitsHold");
    }

    // Detect stays cheap: its rings are worked out once a group a step into kept collections, no LINQ in its pair loop's new rule.
    public static void TheRingsAreKeptOnceAStep()
    {
        string source = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Core", "Sim", "Battles.Rings.cs"));
        int start = source.IndexOf("internal bool Opens(", StringComparison.Ordinal), end = source.IndexOf("public static bool AvoidAllowed", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start, "(found)");
        string body = source.Substring(start, end - start);
        foreach (string linq in new[] { ".Any(", ".Where(", ".Select(", ".First", "new List" })
            Assert.True(!body.Contains(linq), $"no {linq} in Opens");
        CampaignSim sim = World();
        AtSea(sim, "Frunze Group", OpenSea);
        AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 150));
        Assert.True(sim.Battles.Detect() == null, "(none at 150 nm)");
    }

    // --- Follow-up fixes -------------------------------------------------------------------------------------------------------

    // (A) One geometry: under the fog the enemy end is the estimate's centre, fixed as the contact opens (TheirShownAt), and every area and the
    // drawn outline go by it. Its end 30 nm off the truth: a group of his inside the drawn area (outside the true one) is on the list, one
    // outside the drawn area (inside the true one) is not; JoinArea draws that end. An older save's (none): TheirAt.
    public static void TheAreasGoByTheEnemyEndAsShown()
    {
        CampaignSim sim = World(fog: true);
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea), desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Holds(sim, "blue", frunze);
        Holds(sim, "red", desron);
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.Ringed && contact.TheirId == frunze.Id, "(the contact, Frunze their end)");
        // ((N) Exactly where the contact screen draws it: ContactBriefing.Believed as the deployment screen calls it, fog on and off.)
        Assert.True(contact.TheirShownAt is GeoPoint first
                    && GeoPoint.DistanceNm(first, ContactBriefing.Believed(sim, contact, frunze, sim.State.IntelOf("blue").Contacts[frunze.Id]).Centre) < 0.01,
                    "under the fog its enemy end is where the briefing believes it");
        CampaignSim clear = World();
        TaskForce clearFrunze = AtSea(clear, "Frunze Group", OpenSea);
        AtSea(clear, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        clearFrunze.Ring = ContactRing.Close;
        Engagement clearContact = clear.Battles.Detect();
        Assert.True(clearContact?.TheirShownAt is GeoPoint plain && GeoPoint.DistanceNm(plain, ContactBriefing.Believed(clear, clearContact, clearFrunze, null).Centre) < 0.01,
                    "without the fog: where the briefing draws it too (its estimate's centre, not its true place)");
        GeoPoint shown = GeoPoint.Offset(contact.TheirAt, 90, 30);
        contact.TheirShownAt = shown;
        double ships = contact.ShipJoinNm;
        TaskForce inDrawn = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(shown, 90, ships - 5));
        TaskForce inTrue = AtSea(sim, "ARG Tarawa", GeoPoint.Offset(contact.TheirAt, 270, ships - 5));
        Assert.True(ContactRings.ToSegmentNm(inDrawn.Position, contact.HisAt, contact.TheirAt) > ships && ContactRings.ToSegmentNm(inTrue.Position, contact.HisAt, contact.TheirAt) < ships
                    && ContactRings.ToSegmentNm(inTrue.Position, contact.HisAt, shown) > ships, "(one inside the drawn area only, one inside the true one only)");
        var list = sim.Battles.CanJoin(contact);
        Assert.True(list.Any(x => x.Mover == inDrawn) && !list.Any(x => x.Mover == inTrue), "inside the drawn area: on the list; outside it: not");
        var (his, theirs, _, _) = sim.Battles.JoinArea(contact);
        Assert.True(GeoPoint.DistanceNm(his, contact.HisAt) < 0.01 && GeoPoint.DistanceNm(theirs, shown) < 0.01, "the outline drawn round the same ends");
        contact.TheirShownAt = null;
        Assert.True(GeoPoint.DistanceNm(contact.TheirEnd, contact.TheirAt) < 0.01, "an older save's: its true end");
    }

    // (M) A flight of his at bingo is neither in the fight nor on his "Can join" list, inside the must-fight area and outside it; with fuel it is.
    public static void ABingoFlightNeverJoins()
    {
        CampaignSim sim = World();
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea);
        AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.RingNm == 80, "(his 80)");
        Flight eagle = FlightAt(sim, "18th TFW", "usaf_f-15c", "AirToAir", GeoPoint.Offset(contact.HisAt, 270, 20));
        Assert.True(Battles.MustFight(contact, eagle.Position) && sim.Battles.InReach(contact, "blue").Contains(eagle), "inside, with fuel: in the fight");
        eagle.FuelNm = 5;
        Assert.True(sim.Battles.AtBingo(eagle) && !sim.Battles.InReach(contact, "blue").Contains(eagle) && !sim.Battles.CanJoin(contact).Any(x => x.Mover == eagle),
                    "inside, at bingo: neither in the fight nor on the list");
        eagle.FuelNm = 1500;
        eagle.Position = GeoPoint.Offset(contact.TheirAt, 0, 200);
        Assert.True(!Battles.MustFight(contact, eagle.Position) && sim.Battles.CanJoin(contact).Any(x => x.Mover == eagle) && sim.Battles.Tick(contact, eagle.Id, true)
                    && sim.Battles.InReach(contact, "blue").Contains(eagle), "outside, with fuel: on the list, ticked in");
        eagle.FuelNm = 5;
        Assert.True(!sim.Battles.InReach(contact, "blue").Contains(eagle) && !sim.Battles.CanJoin(contact).Any(x => x.Mover == eagle),
                    "outside, at bingo: off the list and out of the fight, ticked or not");
        sim.Battles.Tick(contact, eagle.Id, false);
        Assert.True(!sim.Battles.Tick(contact, eagle.Id, true), "and cannot be ticked");
    }

    // Linked follows the ticks: a far carrier ticked, her flight aloft is linked; unticked, neither is; a carrier
    // linked at opening by her flight in the fight stays linked through a tick and untick of something else.
    public static void LinkedFollowsTheTicks()
    {
        CampaignSim sim = World();
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea);
        AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.RingNm == 80, "(his 80)");
        // Enterprise far off, her flight in the fight: she is linked by it before any tick.
        TaskForce enterprise = AtSea(sim, "CVBG Enterprise", GeoPoint.Offset(OpenSea, 270, 600));
        FlightAt(sim, "18th TFW", "usaf_f-15c", "AirToAir", GeoPoint.Offset(contact.HisAt, 270, 20), CarrierHull(sim, enterprise).Id);
        Assert.True(sim.Battles.InReach(contact, "blue").Contains(enterprise) && contact.Linked.Contains(enterprise.Id), "(Enterprise linked by her flight in the fight)");
        // Kitty Hawk in the can-join area, her flight aloft beside her.
        TaskForce kittyHawk = AtSea(sim, "CVBG Kitty Hawk", GeoPoint.Offset(contact.TheirAt, 0, 150));
        Flight kitty = FlightAt(sim, "432nd TFW", "usaf_f-4e", "AirToAir", kittyHawk.Position, CarrierHull(sim, kittyHawk).Id);
        Assert.True(!Battles.MustFight(contact, kittyHawk.Position) && !contact.Linked.Contains(kitty.Id), "(Kitty Hawk out, her flight not linked)");
        Assert.True(sim.Battles.Tick(contact, kittyHawk.Id, true) && contact.Linked.Contains(kitty.Id), "Kitty Hawk ticked: her flight aloft linked");        sim.Battles.Tick(contact, kittyHawk.Id, false);
        Assert.True(!contact.Linked.Contains(kitty.Id) && !contact.Linked.Contains(kittyHawk.Id),
                    $"unticked: neither linked (flight {contact.Linked.Contains(kitty.Id)}, carrier {contact.Linked.Contains(kittyHawk.Id)})");
        Assert.True(contact.Linked.Contains(enterprise.Id), "Enterprise, linked at opening, stays through the tick and untick");
    }

    // A test world whose red air is four Backfire regiments (12 each) at Knevichi, Sokol, Yelizovo and Cam Ranh AB, those fields moved to
    // `fields` (their places, in that order).
    private static CampaignSim FourFields(params GeoPoint[] fields)
    {
        string[] ids = { "knevichi", "sokol", "yelizovo", "cam_ranh_ab" };
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.forces.RemoveAll(f => f.side == "red" && f.type == ForceType.Air);
            for (int i = 0; i < ids.Length; i++)
            {
                c.forces.Add(new ForceDefinition { name = $"Backfire Regiment {i + 1}", side = "red", @base = ids[i], type = ForceType.Air, units = { "wp_tu-22m2 x12" } });
                BaseDefinition b = c.bases.First(x => x.id == ids[i]);
                (b.lat, b.lon, b.field) = (fields[i].Lat, fields[i].Lon, null);
            }
        });
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.Battles.Lookout = false;
        Calm(sim);
        Noon(sim);
        return sim;
    }

    // (B) The fields decide nearest first, each one's flights counted before the next: his lone destroyer with four enemy fields 120-180 nm off
    // gets flights only until the navy's closing odds are reached, not 4 from each.
    public static void TheFieldsDecideNearestFirst()
    {
        GeoPoint his = OpenSea, theirs = GeoPoint.Offset(OpenSea, 90, 30);
        CampaignSim sim = FourFields(GeoPoint.Offset(his, 0, 120), GeoPoint.Offset(his, 180, 140), GeoPoint.Offset(his, 270, 160), GeoPoint.Offset(his, 315, 180));
        TaskForce desron = AtSea(sim, "DESRON 15", his);
        desron.Ships.RemoveRange(1, desron.Ships.Count - 1);
        Engagement e = Ringed(sim, his, theirs, 40);
        e.Contacts.Add(desron);
        List<AirfieldSortie> sorties = sim.Battles.EnemySorties(e, 1, 0);
        Console.WriteLine($"    four fields: {string.Join(", ", sorties.Select(s => $"{s.Count} from {s.Squadron.BaseId}"))}");
        double destroyer = UnitRatings.Sum(UnitRatings.Class(sim.Catalog, desron.Ships[0].UnitIni)), close = Doctrine.Soviet.CloseOdds, sent = 0;
        foreach (var field in sorties.GroupBy(s => s.Squadron.BaseId))
        {
            Assert.True(sent / destroyer < close, $"{field.Key} sends while the odds are under {close} ({sent / destroyer:0.00})");
            sent += field.Sum(s => s.Count) * Battles.SortieAntiShipRating;
        }
        int fields = sorties.Select(s => s.Squadron.BaseId).Distinct().Count();
        Assert.True(fields >= 1 && fields < 4 && sent / destroyer >= close, $"flights until the odds are reached, not 4 from each ({fields} fields, odds {sent / destroyer:0.00})");
        Assert.True(sorties.First().Squadron.BaseId == "knevichi", "the nearest first");
    }

    // (B) A far field refused by the useful rule: with the Frunze group in the fight beside it his lone destroyer is already at the closing odds,
    // so Knevichi sends nothing ("not needed"); and the 2 h rest: a field that sent into another battle under 2 h ago sends nothing beyond the
    // must-fight ring, sends once the 2 h are over, and inside the must-fight ring sends resting or not.
    public static void AFarFieldRefusedAndItsRest()
    {
        CampaignSim sim = World();
        GeoPoint field = sim.State.Position(sim.State.Definition.Base("knevichi")), his = GeoPoint.Offset(field, 150, 180), theirs = GeoPoint.Offset(his, 150, 30);
        TaskForce desron = AtSea(sim, "DESRON 15", his);
        desron.Ships.RemoveRange(1, desron.Ships.Count - 1);
        Engagement e = Ringed(sim, his, theirs, 40);
        e.Contacts.Add(desron);
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).Sum(s => s.Count) == ContactRings.FieldFlight, "(alone: a flight of 4)");
        TaskForce frunze = AtSea(sim, "Frunze Group", theirs);
        e.Contacts.Add(frunze);
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).Count == 0, "the Frunze group in the fight, the odds already at closing: refused, nothing sent");
        e.Contacts.Remove(frunze);
        frunze.Position = GeoPoint.Offset(theirs, 90, 600);
        SideAiState ai = sim.AI.Memory("red");
        ai.FieldSorties["knevichi"] = new FieldSortie { When = sim.State.Now.AddHours(-1), EngagementId = 12345 };
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).Count == 0, "sent elsewhere an hour ago: resting, nothing");
        Engagement inside = Ringed(sim, his, theirs, 200, id: 901);
        inside.Contacts.Add(desron);
        Assert.True(sim.Battles.EnemySorties(inside, 1, 0).Sum(s => s.Count) > 0, "inside the must-fight ring: sends, resting or not");
        ai.FieldSorties["knevichi"].When = sim.State.Now.AddHours(-Battles.SortieRespiteHours - 0.1);
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).Sum(s => s.Count) == ContactRings.FieldFlight, "the 2 h over: a flight of 4 again");
    }

    // (B) Several far Soviet groups decide nearest first, each joiner counted: the nearest joins, the rest are "not needed" once the odds are
    // reached; InReach takes the same.
    public static void TheFarGroupsDecideNearestFirst()
    {
        CampaignSim sim = World();
        TaskForce frunze = AtSea(sim, "Frunze Group", OpenSea), desron = AtSea(sim, "DESRON 15", GeoPoint.Offset(OpenSea, 180, 70));
        frunze.Ring = ContactRing.Close;
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.RingNm == 80, "(his 80)");
        // Frunze out of it: the fight his destroyers against nothing of red's but what joins.
        contact.Contacts.Remove(frunze);
        frunze.Position = GeoPoint.Offset(OpenSea, 0, 900);
        TaskForce minsk = AtSea(sim, "Minsk Group", GeoPoint.Offset(contact.TheirAt, 0, 100));
        TaskForce cam = AtSea(sim, "Cam Ranh Squadron", GeoPoint.Offset(contact.TheirAt, 0, 130));
        TaskForce kamchatka = AtSea(sim, "Amphibious Group", GeoPoint.Offset(contact.TheirAt, 0, 150));
        var groups = new[] { minsk, cam, kamchatka };
        Assert.True(groups.All(g => !Battles.MustFight(contact, g.Position) && Battles.CanJoinAt(contact, g.Position, air: false)), "(all three in the can-join area only)");
        var choices = groups.Select(g => sim.Battles.FarChoiceOf(contact, g)).ToList();
        Console.WriteLine($"    far groups: {string.Join(", ", groups.Zip(choices, (g, c) => $"{g.Name} {c}"))}");
        int first = choices.FindIndex(ContactRings.JoinsBy);
        Assert.True(first >= 0, "one of them joins");
        Assert.True(choices.Skip(first + 1).All(c => c == ContactRings.FarChoice.NotNeeded || c == ContactRings.FarChoice.CannotFight),
                    "the ones behind the first joiner: not needed once the odds are reached");
        List<Mover> red = sim.Battles.InReach(contact, "red");
        Assert.True(groups.Zip(choices, (g, c) => red.Contains(g) == ContactRings.JoinsBy(c)).All(x => x), "InReach takes the same");
    }

    // (C) After a battle with an enemy submarine, his second group that stayed out 60 nm from the surviving boat (inside its own ring, beyond
    // the old submarine contact's 25 + 25 nm) is quiet with her: no new contact on the next step while the quiet lasts.
    public static void NoChainContactWithTheSurvivingBoat()
    {
        CampaignSim sim = World();
        TaskForce desron = AtSea(sim, "DESRON 15", OpenSea);
        TaskForce boat = AtSea(sim, "Sovgavan Submarine Brigade", GeoPoint.Offset(OpenSea, 90, 30));
        Engagement contact = sim.Battles.Detect();
        Assert.True(contact != null && contact.Ringed && contact.Contacts.Contains(boat), $"(the contact with the boat: {contact?.RingNm})");
        sim.State.PendingEngagement = contact;
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", GeoPoint.Offset(boat.Position, 0, 60));
        Assert.True(sim.Battles.InReach(contact, "blue").Contains(flotilla) && sim.Battles.RingAgainst(flotilla, boat) > 60, "(the flotilla in it, the boat inside its ring)");
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        BattlePlan plan = sim.Battles.Plan(contact, deployment);
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5);
        Assert.True(sim.State.TaskForces.Contains(boat) && sim.State.PendingEngagement == null, "(the boat survives, the battle applied)");
        flotilla.Position = GeoPoint.Offset(boat.Position, 0, 60);
        flotilla.Route.Clear();
        Engagement next = sim.Battles.Detect();
        Assert.True(next == null || !(next.Contacts.Contains(flotilla) && next.Contacts.Contains(boat)), $"no new contact between the flotilla and the boat ({next?.Contacts.Count})");
    }

    // --- S4: landings (landings use the new system too, unit + base) ----------------------------------

    // The test world on a campaign of its own (its bases may be moved), set as World() sets it.
    private static CampaignSim OwnWorld()
    {
        CampaignSim sim = TestWorld.NewSim(c => { });
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.Battles.Lookout = false;
        Calm(sim);
        Noon(sim);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        return sim;
    }

    // `group` off `baseId` at sea (its port's way out), its first ship alone, a battalion aboard it: the landing ordered there (Invasions.Land).
    private static Engagement LandsAt(CampaignSim sim, TaskForce group, string baseId)
    {
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        sim.Nav.TrySnapToSea(sim.State.Position(sim.State.Definition.Base(baseId)), out GeoPoint sea);
        group.Position = sea;
        group.Route.Clear();
        group.Mission = null;
        group.Ships.RemoveRange(1, group.Ships.Count - 1);
        sim.State.GroundUnits.Add(new GroundUnit { Id = sim.State.NextId(), Name = "Test battalion", SideId = group.SideId, Strength = 1, MaxStrength = 1, ShipId = group.Ships[0].Id });
        string refused = sim.Invasions.Land(group, sim.State.Definition.Base(baseId));
        Assert.True(refused == null && sim.State.PendingEngagement?.Landing != null, $"(the landing at {baseId}: {refused})");
        return sim.State.PendingEngagement;
    }

    // `nm` off the middle of the landing's stretch, square to it (to its right; less than 0, to its left).
    private static GeoPoint Beside(Engagement e, double nm) =>
        GeoPoint.Offset(GeoPoint.Midpoint(e.HisAt, e.TheirAt), GeoPoint.BearingDeg(e.HisAt, e.TheirAt) + (nm < 0 ? -90 : 90), Math.Abs(nm));

    // A field moved to `at` (its own campaign's: OwnWorld).
    private static void MoveField(CampaignSim sim, string baseId, GeoPoint at)
    {
        BaseDefinition b = sim.State.Definition.Base(baseId);
        (b.lat, b.lon, b.field) = (at.Lat, at.Lon, null);
    }

    // His landing on an enemy base: ringed round his landing group and the base (both ends, the three distances, the gap between them, his
    // ring); within the ring of that stretch every group of both sides fights, beyond it his far group joins only when ticked, beyond the
    // can-join area nothing; an enemy field 240 nm off the stretch sends a flight by the rule, one 260 nm off sends nothing.
    public static void HisLandingIsRingedRoundHisGroupAndTheBase()
    {
        CampaignSim sim = OwnWorld();
        TaskForce tarawa = Group(sim, "ARG Tarawa");
        GeoPoint zhoushan = sim.State.Position(sim.State.Definition.Base("zhoushan"));
        Engagement e = LandsAt(sim, tarawa, "zhoushan");
        Assert.True(e.Ringed && e.RingMoverId == tarawa.Id && e.HisId == tarawa.Id && e.TheirId == 0 && e.RingNm == sim.Battles.RingOf(tarawa).Nm
                    && GeoPoint.DistanceNm(e.HisAt, tarawa.Position) < 0.01 && GeoPoint.DistanceNm(e.TheirAt, zhoushan) < 0.01
                    && Math.Abs(e.ApartNm - GeoPoint.DistanceNm(tarawa.Position, zhoushan)) < 0.01
                    && e.ShipJoinNm == ContactRings.ShipJoinNm(e.RingNm) && e.AirJoinNm == ContactRings.AirJoinNm && !e.TheyOpened,
                    $"ringed: his group and the base, his ring {e.RingNm} (ships {e.ShipJoinNm}, aircraft {e.AirJoinNm}, apart {e.ApartNm:0.0})");
        double ring = e.RingNm, ships = e.ShipJoinNm;
        Console.WriteLine($"    his landing: ring {ring}, ships {ships}, apart {e.ApartNm:0.0}");
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", Beside(e, ring - 10)), desron = AtSea(sim, "DESRON 15", Beside(e, ring + 20));
        TaskForce eastSea = AtSea(sim, "East Sea Fleet Destroyer Flotilla", Beside(e, -(ring - 10))), frunze = AtSea(sim, "Frunze Group", Beside(e, -(ships + 10)));
        List<Mover> blue = sim.Battles.InReach(e, "blue"), red = sim.Battles.InReach(e, "red");
        Assert.True(blue.Contains(tarawa) && blue.Contains(flotilla) && red.Contains(eastSea), "inside the ring of the stretch: both sides' groups fight");
        Assert.True(!blue.Contains(desron) && sim.Battles.CanJoin(e).Any(x => x.Mover == desron && !x.Ticked), "his far group: on the list, unticked, out");
        Assert.True(sim.Battles.Tick(e, desron.Id, true) && sim.Battles.InReach(e, "blue").Contains(desron), "ticked: in");
        Assert.True(!red.Contains(frunze), "beyond the can-join area: out");
        desron.Position = Beside(e, ships + 10);
        Assert.True(!sim.Battles.InReach(e, "blue").Contains(desron) && !sim.Battles.CanJoin(e).Any(x => x.Mover == desron), "his group beyond it: out, not on the list");

        // An enemy field 240 nm off the stretch, then 260.
        foreach (Squadron s in sim.State.Squadrons.Where(s => s.SideId == "red" && s.BaseId != "knevichi"))
            s.BaseId = "knevichi";
        MoveField(sim, "knevichi", Beside(e, -240));
        Assert.InRange(ContactRings.ToSegmentNm(sim.State.Position(sim.State.Definition.Base("knevichi")), e.HisAt, e.TheirAt), 239, 241, "(Knevichi 240 nm off)");
        int near = sim.Battles.EnemySorties(e, 1, 0).Where(x => x.Squadron.BaseId == "knevichi").Sum(x => x.Count);
        Console.WriteLine($"    Knevichi at 240: {near}");
        Assert.True(near == ContactRings.FieldFlight, $"240 nm off: a flight of {ContactRings.FieldFlight} by the rule ({near})");
        MoveField(sim, "knevichi", Beside(e, -260));
        Assert.True(sim.Battles.EnemySorties(e, 1, 0).All(x => x.Squadron.BaseId != "knevichi"), "260 nm off: nothing");
    }

    // The same mirrored: an enemy landing on his base, ringed round its landing group and his base (his end the base, id 0); his group within
    // the ring of the stretch fights, his far one only when ticked, nothing beyond the can-join area; his field 240 nm off is offered, 260 not.
    public static void AnEnemyLandingIsRingedRoundItsGroupAndHisBase()
    {
        CampaignSim sim = OwnWorld();
        TaskForce eastSea = Group(sim, "East Sea Fleet Destroyer Flotilla");
        GeoPoint sasebo = sim.State.Position(sim.State.Definition.Base("sasebo"));
        Engagement e = LandsAt(sim, eastSea, "sasebo");
        Assert.True(e.Ringed && e.EnemyAttacks && e.RingMoverId == eastSea.Id && e.TheirId == eastSea.Id && e.HisId == 0 && e.RingNm == sim.Battles.RingOf(eastSea).Nm
                    && GeoPoint.DistanceNm(e.TheirAt, eastSea.Position) < 0.01 && GeoPoint.DistanceNm(e.HisAt, sasebo) < 0.01
                    && e.ShipJoinNm == ContactRings.ShipJoinNm(e.RingNm) && e.AirJoinNm == ContactRings.AirJoinNm && !e.TheyOpened,
                    $"ringed: their group and his base, their ring {e.RingNm} (ships {e.ShipJoinNm}, apart {e.ApartNm:0.0})");
        double ring = e.RingNm, ships = e.ShipJoinNm;
        Console.WriteLine($"    enemy landing: ring {ring}, ships {ships}, apart {e.ApartNm:0.0}");
        TaskForce flotilla = AtSea(sim, "Escort Flotilla 3", Beside(e, ring - 10)), desron = AtSea(sim, "DESRON 15", Beside(e, ring + 20));
        TaskForce tarawa = AtSea(sim, "ARG Tarawa", Beside(e, -(ships + 10)));
        List<Mover> blue = sim.Battles.InReach(e, "blue"), red = sim.Battles.InReach(e, "red");
        Assert.True(blue.Contains(flotilla) && red.Contains(eastSea), "inside the ring of the stretch: his group fights, and the lander");
        Assert.True(!blue.Contains(desron) && sim.Battles.CanJoin(e).Any(x => x.Mover == desron && !x.Ticked), "his far group: on the list, unticked, out");
        Assert.True(sim.Battles.Tick(e, desron.Id, true) && sim.Battles.InReach(e, "blue").Contains(desron), "ticked: in");
        Assert.True(!blue.Contains(tarawa) && !sim.Battles.CanJoin(e).Any(x => x.Mover == tarawa), "beyond the can-join area: out, not on the list");

        // His field 240 nm off the stretch, then 260.
        MoveField(sim, "kadena", Beside(e, -240));
        Assert.True(sim.Battles.AirfieldsInReach(e, "blue").Any(f => f.Squadron.Name == "18th TFW"), "his field 240 nm off: offered");
        MoveField(sim, "kadena", Beside(e, -260));
        Assert.True(!sim.Battles.AirfieldsInReach(e, "blue").Any(f => f.Squadron.Name == "18th TFW"), "260 nm off: not");
    }
}
