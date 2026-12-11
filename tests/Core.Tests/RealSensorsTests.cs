using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework O1: real sensors replace the flat SensorProfile tables) The campaign map's detection ranges from each unit's
// own game sensors (Intel/SensorSuite over Data/SightFacts, the game unit snapshot's): a radar's MaxRange against the targets of its Role, cut
// by the target's size through the game's radar equation, by a low flyer's height (MinAltitude, sea clutter, look-down) and the weather; eyes
// out to the target's VisualIdentificationRange x their multiplier. Submarine detection and the bases keep their flat rules; a unit with no
// data its flat table. A radar holds a firm contact only within SensorSuite.FirmShare of its reach, a datum (a wedge from it)
// beyond; a low flyer is no datum to a ship's radar; the side AI and the raids' spotters ignore datums; the auto-resolve keeps the flat
// tables (AutoResolveStep5Tests.MapSensorsAreTheGameSensors).
internal static class RealSensorsTests
{
    private static bool Near(double a, double b, double tolerance = 1e-6) => Math.Abs(a - b) <= tolerance;

    private static bool AirRole(SensorFact r) => r.Role == "Air" || r.Role == "AirAndSurface";

    // A destroyer's air range is its best air search radar's: its MaxRange against a target big enough for the radar equation to pass it (an
    // SPS-40's 220 nm), the equation's range below that (the reference fighter, 10 m²: the SPS-40's 255 kW, 36 dB, UHF give 66 nm), as the game's
    // GetRange (min of the two). Her fire-control radars (Targeting) count for nothing, as in the game's search.
    public static void ADestroyersAirRangeIsItsBestAirRadar()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        ShipSpec spruance = catalog.Ship("usn_dd_spruance");
        SensorProfile eyes = Detection.ShipSensors(spruance, false);
        List<SensorFact> search = spruance.Sight.Radars.Where(r => SensorSuite.IsSearch(r) && AirRole(r)).ToList();
        double cap = search.Max(r => r.MaxRangeKm.Value) / SensorSuite.KmPerNm;
        Assert.True(eyes.Suite != null && Near(cap, 407.4 / 1.852), $"(her best air search radar, the SPS-40: {cap:0.#} nm)");
        double big = eyes.RangeFor(ContactKind.Air, new TargetSignature(100000, 15));
        Assert.True(Near(big, cap), $"a big enough aircraft at the SPS-40's MaxRange: {big:0.#} nm, not {cap:0.#}");
        double fighter = search.Max(r => SensorSuite.RadarNm(r, 10, spruance.Sight.MinReturnKw));
        Assert.True(Near(eyes.AirNm, fighter) && fighter > 60 && fighter < 70, $"the reference fighter at the radar equation's {fighter:0.#} nm (66), her AirNm {eyes.AirNm:0.#}");
        Assert.True(spruance.Sight.Radars.Any(r => r.Type == "Targeting" && r.MaxRangeKm > 0) && !search.Any(r => r.Type == "Targeting"), "(fire-control radars left out)");
        // The equation itself, as the game's RadarCalculator: R = (P x G^2 x lambda^2 x rcs / (Pmin x (4 pi)^3))^(1/4).
        SensorFact sps40 = search.Single(r => r.Name == "SPS-40");
        double meters = Math.Pow(255.0 * 1000 * Math.Pow(Math.Pow(10, 3.6), 2) * Math.Pow(0.46121916, 2) * 10 / (2e-14 * 1000 * Math.Pow(4 * Math.PI, 3)), 0.25);
        Assert.True(Near(SensorSuite.RadarNm(sps40, 10), meters / 1852, 1e-9), $"SPS-40 on 10 m²: {SensorSuite.RadarNm(sps40, 10):0.##} nm, the game's {meters / 1852:0.##}");
    }

    // A small target is seen closer, by the radar equation's fourth root (10 times smaller: 0.56 of the range) until the radar's MaxRange
    // caps it: a Perry's SPS-49 sees a fighter at 95 nm, a bomber of 100 m² at 169; her surface radars a sampan (1 m²) much closer than a
    // freighter (10,000 m²).
    public static void ASmallTargetIsSeenCloser()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        SensorProfile perry = Detection.ShipSensors(catalog.Ship("usn_ffg_oliver_hazard_perry"), false);
        double fighter = perry.RangeFor(ContactKind.Air, new TargetSignature(10, 6)), bomber = perry.RangeFor(ContactKind.Air, new TargetSignature(100, 9));
        Assert.True(Near(fighter / bomber, Math.Pow(0.1, 0.25)), $"10 m² at {fighter:0.#} nm, 100 m² at {bomber:0.#}: x{fighter / bomber:0.###}, not x0.562");
        Assert.True(fighter > 90 && fighter < 100 && bomber < 463 / 1.852, $"(the SPS-49: {fighter:0.#} and {bomber:0.#} nm, under its 250)");
        double sampan = perry.RangeFor(ContactKind.Surface, new TargetSignature(1, 5)), freighter = perry.RangeFor(ContactKind.Surface, new TargetSignature(10000, 13));
        Assert.True(sampan < freighter && sampan > 0, $"a sampan at {sampan:0.#} nm, a freighter at {freighter:0.#}");
        // The group takes its biggest ship's size: a carrier's group is seen as far as she is.
        var group = new TaskForce { Id = 1, SideId = "red" };
        group.Ships.Add(new Hull { Id = 1, UnitIni = "usn_ffg_oliver_hazard_perry" });
        group.Ships.Add(new Hull { Id = 2, UnitIni = "usn_cvn_nimitz" });
        TargetSignature looks = new Detection(new CampaignState(), catalog).SignatureOf(group);
        Assert.True(looks.RcsM2 == 100000 && looks.VidNm == 15 && !looks.Low, $"the group looks as the Nimitz: {looks.RcsM2} m², {looks.VidNm} nm");
    }

    // A low flyer: a strike in its last 50 nm to its aim, the rest high. Against it a ship's radar without MTI keeps half its range
    // (a Kirov's Top Pair: LowLevelFactor 0.5); a radar whose MinAltitude is above the low flyer's 50 m doesn't see it at all; an aircraft's
    // radar looks down on it at its LookDownMultiplier. (Game 0.9.2: the game dropped SubClutterVisibility, the radars' MTI
    // figure, so every radar is "no MTI" now: a Ticonderoga's SPY-1A keeps half, as the Kirov's, where its 50 dB gave it 0.95 on 0.8.7. The
    // rule is unchanged; LowLevelFactor's mapping stays for a figure the game may give again.)
    public static void ALowStrikeIsCutForANoMtiRadar()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var a6High = new TargetSignature(50, 6);
        var a6Low = new TargetSignature(50, 6, low: true);
        SensorProfile kirov = Detection.ShipSensors(catalog.Ship("wp_rkr_kirov"), false), tico = Detection.ShipSensors(catalog.Ship("usn_cg_ticonderoga"), false);
        // (Compared on their firm bands: a ship's radar gives a low flyer no datum, its reach on it is its firm band.)
        double kHigh = kirov.Look(ContactKind.Air, a6High).Firm, kLow = kirov.Look(ContactKind.Air, a6Low).Firm;
        double tHigh = tico.Look(ContactKind.Air, a6High).Firm, tLow = tico.Look(ContactKind.Air, a6Low).Firm;
        Assert.True(Near(kLow / kHigh, 0.5), $"the Kirov (no MTI): an A-6E high held firm at {kHigh:0.#} nm, low at {kLow:0.#}");
        Assert.True(Near(tLow / tHigh, 0.5) && tico.Suite != null, $"the Ticonderoga (SPY-1A, no MTI figure in game 0.9.2): high {tHigh:0.#} nm, low {tLow:0.#}");
        Assert.True(Near(kirov.RangeFor(ContactKind.Air, a6Low), kLow) && Near(kirov.RangeFor(ContactKind.Air, a6High), kHigh / SensorSuite.FirmShare),
            "low: no datum, the reach is the firm band; high: the reach is the radar's whole range");
        Assert.True(Near(SensorSuite.LowLevelFactor(null), 0.5) && Near(SensorSuite.LowLevelFactor(20), 0.725) && Near(SensorSuite.LowLevelFactor(60), 0.95), "(the clutter mapping)");

        // MinAltitude: a radar floored at 100 m sees the high flyer, not the low one (only the bridge's eyes do).
        var floored = new SightFacts
        {
            Radars = { new SensorFact { Kind = "Radar", Name = "Floored", Type = "Search", Role = "Air", MaxRangeKm = 300, PeakPowerKw = 1000, GainDb = 40, Frequency = "S-band", MinAltitudeM = 100 } },
            Optics = { new SensorFact { Kind = "Visual", Name = "Optics", RangeMultiplier = 2.2, VidMultiplier = 2 } },
        };
        SensorSuite suite = SensorSuite.Of(floored, airborne: false);
        double high = suite.Range(ContactKind.Air, a6High);
        SensorLook low = suite.Look(ContactKind.Air, a6Low);
        Assert.True(high > 100 && Near(low.Edge, 6 * 2.2) && Near(low.Firm, low.Edge) && Near(low.Identify, 6), $"floored radar: high {high:0.#} nm, low {low.Edge:0.#} (by eye: firm, identified at 6)");
        // An aircraft's radar looks down: an F-14's AWG-9 (0.85) on the low strike.
        SensorProfile tomcat = Detection.FlightSensors(catalog.Aircraft("usn_f-14a"), "AirToAirLongRange", false);
        double up = tomcat.RangeFor(ContactKind.Air, a6High), down = tomcat.RangeFor(ContactKind.Air, a6Low);
        Assert.True(Near(down / up, 0.85), $"F-14 on the A-6E: high {up:0.#} nm, low {down:0.#}");

        // The profile: low in the last 50 nm of a strike or anti-ship raid's way, high farther out, home bound, or on any other mission.
        var at = new GeoPoint(25, 135);
        var raid = new Flight { Id = 7, SideId = "blue", UnitIni = "usn_a-6e", LoadoutName = "AntiShip", Position = at };
        raid.Route.Add(new RoutePoint { Point = GeoPoint.Offset(at, 90, 45) });
        Assert.True(Detection.LowLevel(raid, null), "45 nm from its aim: low");
        raid.Route[0].Point = GeoPoint.Offset(at, 90, 60);
        Assert.True(!Detection.LowLevel(raid, null), "60 nm out: high");
        raid.Route[0].Point = GeoPoint.Offset(at, 90, 10);
        raid.Returning = true;
        Assert.True(!Detection.LowLevel(raid, null), "going home: high");
        var cap = new Flight { Id = 8, SideId = "blue", UnitIni = "usn_f-14a", LoadoutName = "AirToAirLongRange", Position = at };
        cap.Route.Add(new RoutePoint { Point = GeoPoint.Offset(at, 90, 10) });
        Assert.True(!Detection.LowLevel(cap, null), "a CAP: high");
    }

    // Submarine detection keeps its flat rules and so do the bases: a submarine sees as before (50/20/20, no real
    // sensors), every ship's and aircraft's submarine range is its flat table's, a base sees 100 surface and 200 air whatever the target.
    public static void SubmarinesAndBasesUnchanged()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (string ini in catalog.Data.Ships.Keys)
        {
            ShipSpec spec = catalog.Ship(ini);
            bool sub = catalog.IsSubmarine(ini);
            SensorProfile real = Detection.ShipSensors(spec, sub), flat = Detection.FlatShipSensors(spec, sub);
            Assert.True(real.SubsurfaceNm == flat.SubsurfaceNm, $"{ini}: submarines at {real.SubsurfaceNm} nm, the flat {flat.SubsurfaceNm}");
            if (sub)
                Assert.True(real.Suite == null && real.SurfaceNm == 50 && real.AirNm == 20 && real.SubsurfaceNm == 20, $"{ini}: a submarine sees as before");
        }
        foreach (string ini in catalog.Data.Aircraft.Keys)
            foreach (string loadout in catalog.Aircraft(ini).Loadouts.Select(l => l.Name))
                Assert.True(Detection.FlightSensors(catalog.Aircraft(ini), loadout, false).SubsurfaceNm == Detection.FlatFlightSensors(catalog.Aircraft(ini), loadout, false).SubsurfaceNm,
                    $"{ini} {loadout}: its submarine range changed");
        Assert.True(SensorProfile.Base.Suite == null && SensorProfile.Base.RangeFor(ContactKind.Air, TargetSignature.Missile) == 200
                    && SensorProfile.Base.RangeFor(ContactKind.Surface, new TargetSignature(1, 1)) == 100, "a base: 100 surface, 200 air, whatever the target");

        CampaignSim sim = TestWorld.NewSim();
        BaseDefinition home = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue");
        var (_, sensors) = sim.Detection.SensorsOf("blue").First(s => GeoPoint.DistanceNm(s.Position, sim.State.Position(home)) < 0.01);
        Assert.True(sensors.SurfaceNm == 100 && sensors.AirNm == 200 && sensors.SubsurfaceNm == 0, $"{home.name} on the map: {sensors.SurfaceNm}/{sensors.AirNm}/{sensors.SubsurfaceNm}");
    }

    // A unit whose data gives no search radar nor eyes (the fallback; the adapter logs it once a class): its flat table. The QH-50D
    // drone, the snapshot's one; a spec not read from the game (no SightFacts). A tanker with no radar (eyes only: the KC-10's on game
    // 0.8.7, a CH-46's since 0.9.2) sees as a fighter as before; one with a radar (an A-6E on its tanker loadout, the KC-10's weather radar
    // since 0.9.2) by its radar.
    public static void AUnitWithoutDataFallsBack()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        string Of(SensorProfile s) => $"{s.SurfaceNm}/{s.AirNm}/{s.SubsurfaceNm}";
        AircraftSpec drone = catalog.Aircraft("usn_qh-50d");
        Assert.True(!SensorSuite.Usable(drone.Sight) && Of(Detection.FlightSensors(drone, "ASW", false)) == Of(SensorProfile.AswAircraft), "the QH-50D: the flat ASW table");
        Assert.True(Of(Detection.ShipSensors(new ShipSpec { IniName = "test_dd", Roles = { "ASW" } }, false)) == Of(SensorProfile.AswShip)
                    && Of(Detection.ShipSensors(new ShipSpec { IniName = "test_cv", Roles = { "Carrier" } }, false)) == Of(SensorProfile.Carrier)
                    && Of(Detection.FlightSensors(new AircraftSpec { Roles = { "AEW" } }, "AEW", false)) == Of(SensorProfile.AewAircraft),
            "specs not read from the game: their flat tables");
        // (Game 0.9.2: the KC-10 has a weather radar now (Weather_Radar, a surface search radar, 120 km), so as a tanker it sees
        // by its radar; the rule for a tanker without one is shown on a CH-46, eyes and no radar, flown as a tanker.)
        AircraftSpec kc10 = catalog.Aircraft("usaf_kc-10"), ch46 = catalog.Aircraft("usn_ch-46");
        Assert.True(SensorSuite.Usable(ch46.Sight) && !ch46.Sight.Radars.Any() && Of(Detection.FlightSensors(ch46, "Transport", true)) == Of(SensorProfile.Aircraft),
            "a tanker with no radar (a CH-46 flown as one): 50/50 as before");
        Assert.True(kc10.Sight.Radars.Any(r => r.Name == "Weather_Radar") && Detection.FlightSensors(kc10, "Default", true).Suite != null, "the KC-10 tanker sees by its weather radar");
        SensorProfile intruder = Detection.FlightSensors(catalog.Aircraft("usn_a-6e"), "Tanker", true);
        Assert.True(intruder.Suite != null && intruder.SurfaceNm > 100, $"an A-6E tanker sees by its APQ-156: {Of(intruder)}");
        // Every other class of the snapshot has sensors of its own.
        List<string> without = catalog.Data.Ships.Where(s => !SensorSuite.Usable(s.Value.Sight)).Select(s => s.Key)
            .Concat(catalog.Data.Aircraft.Where(a => !SensorSuite.Usable(a.Value.Sight)).Select(a => a.Key)).ToList();
        Assert.True(without.SequenceEqual(new[] { "usn_qh-50d" }), $"without sensors: {string.Join(", ", without)}");
    }

    // Identification: within half a sensor's reach as before, but no farther than the target's VisualIdentificationRange when
    // the eye is all that sees it. Bridge optics (x2.2) see a destroyer of 10 nm out to 22 nm; at 10.5 (under half of 22) they don't tell
    // what it is, at 9 they do.
    public static void TheEyeIdentifiesWithinTheTargetsVidRange()
    {
        try
        {
            var eyesOnly = new SightFacts { RcsM2 = 1000, VidNm = 10, Optics = { new SensorFact { Kind = "Visual", Name = "Optics", RangeMultiplier = 2.2, VidMultiplier = 2 } } };
            FixedCatalog.ExtraSight = _ => eyesOnly;
            CampaignSim sim = TestWorld.NewSim();
            var open = new GeoPoint(25, 135);
            TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            sim.Orders.Sortie(desron);
            sim.Orders.Sortie(frunze);
            desron.Position = open;
            // (The player's side's look: the AI's keeps the flat tables.)
            Contact On() => sim.State.IntelOf("blue").Contacts.TryGetValue(frunze.Id, out Contact c) ? c : null;
            foreach (var (nm, seen, identified) in new[] { (25.0, false, false), (20.0, true, false), (10.5, true, false), (9.0, true, true) })
            {
                frunze.Position = GeoPoint.Offset(open, 90, nm);
                sim.Detection.Update();
                Assert.True((On() != null) == seen && (On()?.Identified ?? false) == identified,
                    $"at {nm} nm: {(On() == null ? "unseen" : On().Identified ? "identified" : "seen")}, expected {(identified ? "identified" : seen ? "seen" : "unseen")}");
            }
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // The sweep reads no file and works a class's sensors out once: the suite is kept on its facts, and asked again it is
    // the same object.
    public static void AClassSuiteIsWorkedOutOnce()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        SightFacts kirov = catalog.Ship("wp_rkr_kirov").Sight;
        Assert.True(ReferenceEquals(SensorSuite.Of(kirov, false), SensorSuite.Of(kirov, false))
                    && ReferenceEquals(Detection.ShipSensors(catalog.Ship("wp_rkr_kirov"), false).Suite, SensorSuite.Of(kirov, false)), "one suite a class");
    }

    // --- The firm band and the datum ------------------------------------------------------------------------------------------------

    // A surface search radar of 100 nm (capped: its power sees any ship that far), and nothing else: the test world's ships with it.
    private static SightFacts Radar(string role, double maxNm, bool airborne = false) => new SightFacts
    {
        RcsM2 = 1000, VidNm = 10,
        Radars = { new SensorFact { Kind = "Radar", Name = "Test", Type = "Search", Role = role, MaxRangeKm = maxNm * SensorSuite.KmPerNm, PeakPowerKw = 10000, GainDb = 50, Frequency = "S-band" } },
    };

    private static readonly GeoPoint Open = new GeoPoint(25, 135);

    private static (CampaignSim Sim, TaskForce Desron, TaskForce Frunze) Ships()
    {
        // (The fog on: the player's map shows datums only under it; the sweeps are run by hand, the simulation isn't advanced.)
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(frunze);
        desron.Position = Open;
        return (sim, desron, frunze);
    }

    // A radar's reach (100 nm) is the fog's edge; only its inner 30 % gives the player's side a firm contact. At 25
    // nm: firm, exact and identified. At 60 nm: a datum only (SideIntel.Datums, no contact): unidentified, no count, a wedge from the sensor
    // from its firm-band edge (30 nm) out to its reach (100), DatumHalfAngleDeg each side, its axis off the true bearing by the seeded error
    // (within ±0.8 of the half-angle, not on it), the group inside it; shown on that axis at the wedge's middle (65 nm out), the
    // same at the next sweep within the hour. Back at 25 nm the firm look takes the datum away. Beyond the reach, nothing.
    public static void FirmWithinThirtyPercentDatumBeyond()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Radar("Surface", 100);
            var (sim, desron, frunze) = Ships();
            SideIntel blue = sim.State.IntelOf("blue");
            frunze.Position = GeoPoint.Offset(Open, 90, 25);
            sim.Detection.Update();
            Assert.True(blue.Contacts.TryGetValue(frunze.Id, out Contact firm) && firm.Identified && !firm.IsDatum && GeoPoint.DistanceNm(firm.Position, frunze.Position) < 0.01
                        && !blue.Datums.ContainsKey(frunze.Id), "25 nm (25 % of the reach): firm, exact, identified");

            blue.Contacts.Clear();
            frunze.Position = GeoPoint.Offset(Open, 90, 60);
            sim.Detection.Update();
            Assert.True(!blue.Contacts.ContainsKey(frunze.Id) && blue.Datums.ContainsKey(frunze.Id), "60 nm (60 %): a datum, no contact");
            Contact datum = blue.Datums[frunze.Id];
            double bearing = GeoPoint.BearingDeg(Open, frunze.Position);
            double off = Math.Abs(((datum.DatumBearingDeg - bearing) % 360 + 540) % 360 - 180);
            Assert.True(datum.IsDatum && !datum.Identified && datum.Count == 0 && datum.Name == null && GeoPoint.DistanceNm(datum.DatumFrom, Open) < 0.01
                        && Near(datum.DatumInnerNm, 30, 1e-6) && Near(datum.DatumOuterNm, 100, 1e-6) && datum.DatumHalfAngleDeg == Detection.DatumHalfAngleDeg,
                $"the wedge: from DESRON 15, {datum.DatumInnerNm:0.#}-{datum.DatumOuterNm:0.#} nm, ±{datum.DatumHalfAngleDeg}");
            Assert.True(off > 1e-6 && off <= Detection.DatumErrorShare * Detection.DatumHalfAngleDeg + 1e-9,
                $"its axis {datum.DatumBearingDeg:0.00} off the true bearing {bearing:0.00} by {off:0.00} deg (at most {Detection.DatumErrorShare * Detection.DatumHalfAngleDeg})");
            double at = GeoPoint.DistanceNm(datum.DatumFrom, frunze.Position);
            Assert.True(at >= datum.DatumInnerNm && at <= datum.DatumOuterNm && off <= datum.DatumHalfAngleDeg, "the group inside its wedge");
            GeoPoint middle = GeoPoint.Offset(Open, datum.DatumBearingDeg, 65);
            Assert.True(GeoPoint.DistanceNm(datum.Position, middle) < 0.01 && GeoPoint.DistanceNm(datum.Position, frunze.Position) > 1, "shown on its axis, at the wedge's middle");
            GeoPoint shown = datum.Position;
            double axis = datum.DatumBearingDeg;
            sim.Detection.Update();
            Assert.True(GeoPoint.DistanceNm(blue.Datums[frunze.Id].Position, shown) < 1e-9 && blue.Datums[frunze.Id].DatumBearingDeg == axis, "stable at the next sweep");
            DateTime hour = new DateTime(sim.State.Now.Year, sim.State.Now.Month, sim.State.Now.Day, sim.State.Now.Hour, 0, 0, sim.State.Now.Kind);
            Assert.True(Detection.DatumBearingError(frunze.Id, desron.Id, hour) == Detection.DatumBearingError(frunze.Id, desron.Id, hour.AddMinutes(59)), "the same error within the hour");
            List<GeoPoint> outline = ContactMarkers.DatumOutline(blue.Datums[frunze.Id]);
            Assert.True(outline.Count == 15 && GeoPoint.DistanceNm(outline[0], outline[outline.Count - 1]) < 1e-9, "(the outline closed)");
            Assert.True(ContactMarkers.Datums(sim.State).Count == 1 && ContactMarkers.Datums(sim.State)[0].MoverId == frunze.Id
                        && ContactMarkers.DatumName(ContactMarkers.Datums(sim.State)[0]) == "Unknown surface contact (datum)", "the player's map: one datum, unnamed");

            frunze.Position = GeoPoint.Offset(Open, 90, 25);
            sim.Detection.Update();
            Assert.True(blue.Contacts.ContainsKey(frunze.Id) && !blue.Datums.ContainsKey(frunze.Id), "a firm look beats the datum");
            blue.Contacts.Clear();
            frunze.Position = GeoPoint.Offset(Open, 90, 110);
            sim.Detection.Update();
            Assert.True(!blue.Contacts.ContainsKey(frunze.Id) && !blue.Datums.ContainsKey(frunze.Id), "beyond the reach: nothing");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // (The side AI keeps the flat tables until package P) The AI's side sees as before O1, whatever its ships carry: the
    // Frunze group (a ship's flat 70 nm, identified within 35) holds DESRON 15 firm at 60 nm where the real 100 nm radar would give only a
    // datum, identifies it at 30, sees nothing at 80, and never has a datum.
    public static void TheAiSideSeesAsBeforeO1()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Radar("Surface", 100);
            var (sim, desron, frunze) = Ships();
            SideIntel red = sim.State.IntelOf("red");
            foreach (var (nm, seen, identified) in new[] { (80.0, false, false), (60.0, true, false), (30.0, true, true) })
            {
                red.Contacts.Clear();
                frunze.Position = GeoPoint.Offset(Open, 90, nm);
                sim.Detection.Update();
                Contact c = red.Contacts.TryGetValue(desron.Id, out Contact found) ? found : null;
                Assert.True((c != null) == seen && (c?.Identified ?? false) == identified && red.Datums.Count == 0,
                    $"at {nm} nm: {(c == null ? "unseen" : c.Identified ? "identified" : "seen")} (flat 70 nm, identified within 35), {red.Datums.Count} datums");
            }
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // A datum holds no raid's target and plans nothing: no spotter's hold (SideIntel.Spotted, the raids' "spotter
    // required"), no holder for a raid's battle, no KnownEnemy in the side's view (what anything plans from). Firm, all three.
    public static void ASpotterNeedsAFirmContact()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Radar("Surface", 100);
            var (sim, desron, frunze) = Ships();
            frunze.Position = GeoPoint.Offset(Open, 90, 60);
            sim.Detection.Update();
            SideIntel blue = sim.State.IntelOf("blue");
            Assert.True(blue.Datums.ContainsKey(frunze.Id), "(blue holds a datum on the Frunze group)");
            Assert.True(SideView.Build(sim.State, "blue", fogOfWar: true, sim.Detection.KindOf).Enemies.All(e => e.MoverId != frunze.Id), "the side's view: no enemy there");
            Assert.True(!blue.Spotted.ContainsKey(frunze.Id) && !blue.SpottedBy.ContainsKey(frunze.Id) && sim.Detection.Holders("blue", frunze).Count == 0, "no spotter holds it");
            frunze.Position = GeoPoint.Offset(Open, 90, 25);
            sim.Detection.Update();
            Assert.True(blue.Spotted.ContainsKey(frunze.Id) && sim.Detection.Holders("blue", frunze).Count == 1
                        && SideView.Build(sim.State, "blue", fogOfWar: true, sim.Detection.KindOf).Enemies.Any(e => e.MoverId == frunze.Id), "firm: held, and in the side's view");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // A low flyer gives a ship's radar no datum, only a firm contact inside its firm band (cut by the clutter): an enemy A-6E
    // striking DESRON 15, 40 nm out (low in its last 50), is unseen by her air radar of 100 nm without MTI (firm 100 x 0.3 x 0.5 = 15 nm),
    // though high at that distance it would be a datum. An airborne radar sees it like any target: an E-2C of ours 80 nm from it (firm 60,
    // reach 200) holds a datum on it, firm at 50. A strike-loaded flight ferried to a friendly field flies high.
    public static void ALowFlyerIsNoDatumForAShipButIsForAnE2C()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Radar("Air", 100);
            FixedCatalog.ExtraAircraftSight = ini => ini == "usn_e-2c" ? Radar("AirAndSurface", 200) : null;
            var (sim, desron, frunze) = Ships();
            frunze.Position = GeoPoint.Offset(Open, 0, 600);
            var strike = new Flight { Id = sim.State.NextId(), Name = "Raid", SideId = "red", UnitIni = "usn_a-6e", LoadoutName = "AntiShip", Position = GeoPoint.Offset(Open, 270, 40) };
            strike.Airframes.Add(new Airframe { UnitIni = "usn_a-6e" });
            strike.Route.Add(new RoutePoint { Point = Open });
            sim.State.Flights.Add(strike);
            SideIntel blue = sim.State.IntelOf("blue");
            Assert.True(Detection.LowLevel(strike, sim.State), "(the strike flies low)");
            sim.Detection.Update();
            Assert.True(!blue.Contacts.ContainsKey(strike.Id) && !blue.Datums.ContainsKey(strike.Id), "low, 40 nm out: the ship's radar sees nothing");
            strike.Returning = true;
            sim.Detection.Update();
            Assert.True(blue.Datums.ContainsKey(strike.Id) && !blue.Contacts.ContainsKey(strike.Id), "high at 40 nm: a datum (firm only within 30)");
            strike.Returning = false;

            var hawkeye = new Flight { Id = sim.State.NextId(), Name = "Eye", SideId = "blue", UnitIni = "usn_e-2c", LoadoutName = "AEW", Position = GeoPoint.Offset(strike.Position, 270, 80) };
            hawkeye.Airframes.Add(new Airframe { UnitIni = "usn_e-2c" });
            sim.State.Flights.Add(hawkeye);
            sim.Detection.Update();
            Assert.True(blue.Datums.TryGetValue(strike.Id, out Contact datum) && Near(datum.DatumInnerNm, 60, 1e-6) && Near(datum.DatumOuterNm, 200, 1e-6)
                        && GeoPoint.DistanceNm(datum.DatumFrom, hawkeye.Position) < 0.01, "the E-2C holds a datum on the low strike (its wedge from the E-2C)");
            hawkeye.Position = GeoPoint.Offset(strike.Position, 270, 50);
            sim.Detection.Update();
            Assert.True(blue.Contacts.ContainsKey(strike.Id) && !blue.Datums.ContainsKey(strike.Id), "inside its firm band (60): firm");

            // Ferried to one of its side's bases: high.
            BaseDefinition home = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red");
            strike.Position = GeoPoint.Offset(sim.State.Position(home), 90, 30);
            strike.Route[0].Point = sim.State.Position(home);
            Assert.True(!Detection.LowLevel(strike, sim.State), "a ferry to a friendly field: high");
        }
        finally
        {
            FixedCatalog.ExtraSight = FixedCatalog.ExtraAircraftSight = null;
        }
    }

    // A live datum through a save and a load: its wedge as it was.
    public static void ADatumKeepsItsWedgeThroughASave()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Radar("Surface", 100);
            var (sim, desron, frunze) = Ships();
            frunze.Position = GeoPoint.Offset(Open, 90, 60);
            sim.Detection.Update();
            Contact before = sim.State.IntelOf("blue").Datums[frunze.Id];
            var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "O1 datum", CampaignTime = sim.State.Now,
                                                   PlayerSideId = sim.State.PlayerSideId };
            CampaignState again = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
            Assert.True(again != null && again.IntelOf("blue").Datums.ContainsKey(frunze.Id), $"the datum loads ({refused})");
            Contact loaded = again.IntelOf("blue").Datums[frunze.Id];
            Assert.True(loaded.IsDatum && !loaded.Identified && loaded.DatumBearingDeg == before.DatumBearingDeg && loaded.DatumInnerNm == before.DatumInnerNm
                        && loaded.DatumOuterNm == before.DatumOuterNm && loaded.DatumHalfAngleDeg == before.DatumHalfAngleDeg
                        && GeoPoint.DistanceNm(loaded.DatumFrom, before.DatumFrom) < 1e-9 && GeoPoint.DistanceNm(loaded.Position, before.Position) < 1e-9
                        && loaded.LastSeen == before.LastSeen && loaded.Kind == before.Kind, "its wedge as it was");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // (The selected unit's "horizon" ring) Its firm band against the reference warship (1,000 m²): DESRON 15 with the 100 nm surface
    // radar 30 nm; a flight with no radar that sees ships against the air reference (100 m²): an E-2C with an air-only radar of 200 nm, 60
    // nm; a base its flat 100 nm.
    public static void TheHorizonRingIsTheFirmBand()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Radar("Surface", 100);
            FixedCatalog.ExtraAircraftSight = ini => ini == "usn_e-2c" ? Radar("Air", 200) : null;
            var (sim, desron, frunze) = Ships();
            Assert.True(Near(sim.Detection.HorizonNm(desron), 30, 1e-6), $"DESRON 15: {sim.Detection.HorizonNm(desron):0.#} nm");
            var hawkeye = new Flight { Id = sim.State.NextId(), Name = "Eye", SideId = "blue", UnitIni = "usn_e-2c", LoadoutName = "AEW", Position = Open };
            hawkeye.Airframes.Add(new Airframe { UnitIni = "usn_e-2c" });
            sim.State.Flights.Add(hawkeye);
            Assert.True(Near(sim.Detection.HorizonNm(hawkeye), 60, 1e-6), $"the E-2C (no surface radar): {sim.Detection.HorizonNm(hawkeye):0.#} nm on the 100 m² air reference");
            Assert.True(Detection.BaseHorizonNm == 100 && TargetSignature.ReferenceShip.RcsM2 == 1000 && TargetSignature.HorizonAir.RcsM2 == 100, "(a base 100; the references)");
        }
        finally
        {
            FixedCatalog.ExtraSight = FixedCatalog.ExtraAircraftSight = null;
        }
    }

    // Eyes, bases and the submarine ranges stay firm all their range: a flat base 100/200, a submarine's 50/20/20, and bridge optics
    // give no datum.
    public static void EyesBasesAndSubmarinesStayFirm()
    {
        Assert.True(Near(SensorProfile.Base.Look(ContactKind.Air, TargetSignature.ReferenceAircraft).Firm, 200)
                    && Near(SensorProfile.Base.Look(ContactKind.Surface, TargetSignature.ReferenceShip).Firm, 100)
                    && Near(SensorProfile.Carrier.Look(ContactKind.Submarine, TargetSignature.ReferenceShip).Firm, 50), "bases and sonar: firm");
        var eyes = new SightFacts { Optics = { new SensorFact { Kind = "Visual", Name = "Optics", RangeMultiplier = 2.2, VidMultiplier = 2 } } };
        SensorLook look = SensorSuite.Of(eyes, airborne: false).Look(ContactKind.Surface, new TargetSignature(1000, 10));
        Assert.True(Near(look.Edge, 22) && Near(look.Firm, 22), "eyes: firm out to 22 nm");
    }
}
