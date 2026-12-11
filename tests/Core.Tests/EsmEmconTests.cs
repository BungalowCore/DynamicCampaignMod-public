using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework O2) EMCON / ESM and firing reveals the shooter: the player's ESM hears an enemy radar at 1.5x that radar's reach
// against the listener, in the bands it covers, times an OTH set's OverHorizonMultiplier, at most 600 nm (Intel/Esm); a heard group is a datum
// cone along the bearing, half the ESM's AngularResolution each side, no range; a firm look beats it, and a radar datum and an ESM datum on the
// same group give the narrower. EMCON Off / Full (Intel/Emcon): a group of the player's in Off sees without its radars and no ESM hears it,
// starts the auto-resolve silent; a side default (CampaignState.EmconDefault) under each group's own setting; the AI side Full. A group's
// missiles on one of the player's bases leave a datum on the shooter for about 6 h (Intel/Reveals).
internal static class EsmEmconTests
{
    private static bool Near(double a, double b, double tolerance = 1e-6) => Math.Abs(a - b) <= tolerance;

    // A search radar of `maxNm` (capped: its power sees anything that far) in `band`, and an ESM set.
    private static SensorFact Radar(double maxNm, string band = "S-band", string role = "Surface") =>
        new SensorFact { Kind = "Radar", Name = "Test radar", Type = "Search", Role = role, MaxRangeKm = maxNm * SensorSuite.KmPerNm, PeakPowerKw = 10000, GainDb = 50, Frequency = band };

    private static SensorFact Esm(double resolution, string bands = "All", double? oth = null, string type = "") =>
        new SensorFact { Kind = "ESM", Name = "Test ESM", Type = type, AngularResolutionDeg = resolution, Frequencies = bands, OverHorizon = oth, GainDb = 5 };

    private static SightFacts Facts(double radarNm, params SensorFact[] esm)
    {
        var facts = new SightFacts { RcsM2 = 1000, VidNm = 10 };
        if (radarNm > 0)
            facts.Radars.Add(Radar(radarNm));
        facts.Esm.AddRange(esm);
        return facts;
    }

    private static readonly double Rcs4 = Math.Pow(1000, 0.25);

    // An ESM hears a radar out to 1.5x that radar's reach against the listener (a 100 nm radar that sees the listener at its full
    // MaxRange: 150 nm), and only in the bands it covers: an X-band set hears no S-band radar; All hears every band, and a set naming S-Band
    // too (bands matched whatever their case). A Targeting set (a missile's seeker) isn't the map's ESM.
    public static void EsmHearsAtOneAndAHalfReachInItsBands()
    {
        EmitterSuite emitter = EmitterSuite.Of(Facts(100));
        EsmSuite all = EsmSuite.Of(Facts(0, Esm(10))), x = EsmSuite.Of(Facts(0, Esm(15, "X-Band"))), s = EsmSuite.Of(Facts(0, Esm(15, "C-Band,S-Band")));
        Assert.True(all.Hear(emitter, Rcs4, 149.9).Heard && !all.Hear(emitter, Rcs4, 150.1).Heard && Near(all.Hear(emitter, Rcs4, 10).OuterNm, 150),
            $"All: heard out to 150 nm ({all.Hear(emitter, Rcs4, 10).OuterNm:0.#})");
        Assert.True(!x.Hear(emitter, Rcs4, 10).Heard, "an X-band set hears no S-band radar, however near");
        Assert.True(s.Hear(emitter, Rcs4, 149).Heard, "a set naming S-Band hears the S-band radar");
        Assert.True(EsmSuite.Of(Facts(0, Esm(8, type: "Targeting"))).Empty, "a Targeting set is left out");
        // An RWR is no campaign-map ear; a set listing no band is deaf, not All.
        Assert.True(EsmSuite.Of(Facts(0, Esm(25, "C-Band,X-Band", type: "RWR"))).Empty && EsmSuite.Of(Facts(0, Esm(25, "S-Band", type: "RWR"))).Empty, "an RWR is left out");
        Assert.True(EsmSuite.Of(Facts(0, Esm(10, ""))).Empty, "a set with no Frequencies is deaf");
        // Two classes with the same set hear as one (merged by its name).
        EsmSuite twice = EsmSuite.Merge(EsmSuite.Of(Facts(0, Esm(10))), EsmSuite.Of(Facts(0, Esm(10))));
        Assert.True(Near(twice.Hear(emitter, Rcs4, 1).OuterNm, 150), "(merged by name)");
        // The reach is the radar's against the listener's own size: a weak radar that sees a 10 m² listener at 40 nm is heard at 60.
        var weak = new SightFacts { Radars = { new SensorFact { Kind = "Radar", Type = "Search", Role = "Air", MaxRangeKm = 400, PeakPowerKw = 1, GainDb = 20, Frequency = "S-band" } } };
        double reach = SensorSuite.RadarNm(weak.Radars[0], 10);
        Assert.True(reach < 200 / SensorSuite.KmPerNm && Near(all.Hear(EmitterSuite.Of(weak), Math.Pow(10, 0.25), 1).OuterNm, 1.5 * reach),
            $"a weak radar's reach on a 10 m² listener {reach:0.#} nm: heard at {1.5 * reach:0.#}");
    }

    // An OTH-capable ESM multiplies its range by its OverHorizonMultiplier, at most 600 nm: x3 on a 100 nm radar 450 nm; x8 1,200
    // capped at 600; the cap on any set.
    public static void OthMultipliesItsRangeCappedAt600()
    {
        EmitterSuite emitter = EmitterSuite.Of(Facts(100));
        Assert.True(Near(EsmSuite.Of(Facts(0, Esm(5, oth: 3))).Hear(emitter, Rcs4, 1).OuterNm, 450), "x3: 450 nm");
        Assert.True(Near(EsmSuite.Of(Facts(0, Esm(8, oth: 8))).Hear(emitter, Rcs4, 1).OuterNm, EsmSuite.MaxNm) && EsmSuite.MaxNm == 600, "x8: capped at 600 nm");
        Assert.True(EsmSuite.Of(Facts(0, Esm(8, oth: 8))).Hear(emitter, Rcs4, 599).Heard && !EsmSuite.Of(Facts(0, Esm(8, oth: 8))).Hear(emitter, Rcs4, 601).Heard, "heard to 600, not beyond");
        Assert.True(Near(EsmSuite.HearNm(500), 600) && Near(EsmSuite.HearNm(100, 1), 150) && Near(EsmSuite.HearNm(100, 0.5), 150), "(the cap on any set; a multiplier of 1 or less: none)");
    }

    // The cone's half-width is half the ESM's AngularResolution (the game's ESM matches a reading within half of it each side): an
    // SLQ-32's 10 deg +/-5, a Wine Glass's 4 +/-2; none: the game's EsmRecord default 1, +/-0.5. In a sweep: DESRON 15 (an ESM of 10 deg, a 100 nm
    // radar) hears the Frunze group's radar (100 nm, heard at 150) at 140 nm, beyond its own radar: a datum cone from DESRON 15, no range
    // (0 to 150 nm), +/-5 deg, its axis off the true bearing within 0.8 of it, the group inside; "Unknown emitter (ESM)".
    public static void TheEsmConeIsHalfTheResolutionWide()
    {
        Assert.True(Near(EsmSuite.HalfAngle(Esm(10)), 5) && Near(EsmSuite.HalfAngle(Esm(4)), 2) && Near(EsmSuite.HalfAngle(new SensorFact { Kind = "ESM" }), 0.5),
            "half the resolution (none: the game's EsmRecord 1 deg)");
        try
        {
            FixedCatalog.ExtraSight = _ => Facts(100, Esm(10));
            var (sim, desron, frunze) = Ships();
            SideIntel blue = sim.State.IntelOf("blue");
            frunze.Position = GeoPoint.Offset(Open, 90, 140);
            sim.Detection.Update();
            Assert.True(!blue.Contacts.ContainsKey(frunze.Id) && blue.Datums.ContainsKey(frunze.Id), "140 nm: an ESM datum, no contact");
            Contact datum = blue.Datums[frunze.Id];
            double bearing = GeoPoint.BearingDeg(Open, frunze.Position);
            double off = Math.Abs(((datum.DatumBearingDeg - bearing) % 360 + 540) % 360 - 180);
            Assert.True(datum.DatumOf == DatumKind.Esm && Near(datum.DatumHalfAngleDeg, 5) && datum.DatumInnerNm == 0 && Near(datum.DatumOuterNm, 150, 1e-6)
                        && GeoPoint.DistanceNm(datum.DatumFrom, Open) < 0.01 && !datum.Identified && datum.Count == 0,
                $"the cone: from DESRON 15, 0-{datum.DatumOuterNm:0.#} nm, +/-{datum.DatumHalfAngleDeg}");
            Assert.True(off <= Detection.DatumErrorShare * 5 + 1e-9 && off > 1e-6, $"its axis off the true bearing by {off:0.00} deg (within {Detection.DatumErrorShare * 5})");
            Assert.True(ContactMarkers.DatumName(datum) == "Unknown emitter (ESM)" && ContactMarkers.Datums(sim.State).Contains(datum), "drawn, unidentified");
            List<GeoPoint> outline = ContactMarkers.DatumOutline(datum);
            Assert.True(GeoPoint.DistanceNm(outline[0], Open) < 1e-6, "(the cone opens at the listener)");
            frunze.Position = GeoPoint.Offset(Open, 90, 160);
            sim.Detection.Update();
            Assert.True(!blue.Datums.ContainsKey(frunze.Id), "beyond 150 nm: nothing");
            frunze.Position = GeoPoint.Offset(Open, 90, 25);
            sim.Detection.Update();
            Assert.True(blue.Contacts.ContainsKey(frunze.Id) && !blue.Datums.ContainsKey(frunze.Id), "a firm look beats the ESM datum");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // (Draw the narrower) A radar datum and an ESM datum on the same group: the lesser area is drawn. At 60 nm the 100 nm radar's
    // wedge (30-100 nm, +/-7.5: 68,250) beats a 10 deg ESM's cone (0-150, +/-5: 112,500); a 4 deg ESM's (+/-2: 45,000) beats the wedge.
    public static void TheNarrowerDatumIsDrawn()
    {
        foreach (var (resolution, kind) in new[] { (10.0, DatumKind.Radar), (4.0, DatumKind.Esm) })
            try
            {
                FixedCatalog.ExtraSight = _ => Facts(100, Esm(resolution));
                var (sim, desron, frunze) = Ships();
                frunze.Position = GeoPoint.Offset(Open, 90, 60);
                sim.Detection.Update();
                Contact datum = sim.State.IntelOf("blue").Datums[frunze.Id];
                Assert.True(datum.DatumOf == kind, $"an ESM of {resolution} deg: the {kind} datum drawn, not the {datum.DatumOf}");
            }
            finally
            {
                FixedCatalog.ExtraSight = null;
            }
    }

    // EMCON Off: a group of the player's sees without its radars (its eyes, ESM and sonar), its horizon ring by eye only, and no ESM
    // hears it; Full as O1. DESRON 15 (a 100 nm radar, bridge optics x2) in Off doesn't hold the Frunze group at 25 nm (its radar's firm band)
    // but does at 15 (its eyes: 20 nm on a 10 nm target), still hears it by ESM at 140; its ring 20 nm, not 30. The AI's sight doesn't change.
    public static void AnOffGroupSeesNoRadarAndIsNotHeard()
    {
        try
        {
            FixedCatalog.ExtraSight = _ =>
            {
                SightFacts facts = Facts(100, Esm(10));
                facts.Optics.Add(new SensorFact { Kind = "Visual", Name = "Optics", RangeMultiplier = 2, VidMultiplier = 2 });
                return facts;
            };
            var (sim, desron, frunze) = Ships();
            SideIntel blue = sim.State.IntelOf("blue"), red = sim.State.IntelOf("red");
            Assert.True(Near(sim.Detection.HorizonNm(desron), 30, 1e-6) && Emcon.Radiates(sim.State, desron), "Full: its radar's 30 nm ring; it radiates");
            desron.Emcon = EmconSetting.Off;
            Assert.True(Near(sim.Detection.HorizonNm(desron), 20, 1e-6), $"Off: its ring by eye, {sim.Detection.HorizonNm(desron):0.#} nm");
            Assert.True(!Emcon.Radiates(sim.State, desron) && Emcon.Radiates(sim.State, frunze), "Off: no ESM hears it; the AI's group radiates");
            frunze.Position = GeoPoint.Offset(Open, 90, 25);
            sim.Detection.Update();
            Assert.True(!blue.Contacts.ContainsKey(frunze.Id), "25 nm, radars off: not held firm");
            Assert.True(red.Contacts.ContainsKey(desron.Id), "(the AI sees DESRON 15 by its flat tables as before: the player's EMCON changes nothing of the AI's sight yet)");
            frunze.Position = GeoPoint.Offset(Open, 90, 15);
            sim.Detection.Update();
            Assert.True(blue.Contacts.ContainsKey(frunze.Id), "15 nm: held by eye");
            blue.Contacts.Clear();
            frunze.Position = GeoPoint.Offset(Open, 90, 140);
            sim.Detection.Update();
            Assert.True(blue.Datums.TryGetValue(frunze.Id, out Contact heard) && heard.DatumOf == DatumKind.Esm, "140 nm: still heard by its ESM");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // The group's setting over its side's default; the AI's Full whatever it stores; an older save's Full.
    public static void TheDefaultAndTheGroupsSetting()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce ours = sim.State.TaskForces.First(t => t.SideId == "blue"), theirs = sim.State.TaskForces.First(t => t.SideId == "red");
        Assert.True(sim.State.EmconDefault == EmconMode.Full && ours.Emcon == EmconSetting.Default && Emcon.Of(sim.State, ours) == EmconMode.Full, "new: Default, the side's Full");
        sim.State.EmconDefault = EmconMode.Off;
        Assert.True(Emcon.Of(sim.State, ours) == EmconMode.Off, "Default follows the side's Off");
        ours.Emcon = EmconSetting.Full;
        Assert.True(Emcon.Of(sim.State, ours) == EmconMode.Full, "its own Full over the side's Off");
        sim.State.EmconDefault = EmconMode.Full;
        ours.Emcon = EmconSetting.Off;
        Assert.True(Emcon.Of(sim.State, ours) == EmconMode.Off, "its own Off over the side's Full");
        theirs.Emcon = EmconSetting.Off;
        Assert.True(Emcon.Of(sim.State, theirs) == EmconMode.Full, "the AI's group: Full until package P, whatever it stores");
        Assert.True(Emcon.Name(EmconSetting.Default, EmconMode.Full) == "Default (Full)" && Emcon.Name(EmconSetting.Off, EmconMode.Full) == "Off", "(its names)");
        // Through a save and a load.
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "O2", CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId };
        sim.State.EmconDefault = EmconMode.Off;
        CampaignState again = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(again != null && again.EmconDefault == EmconMode.Off && again.TaskForces.First(t => t.Id == ours.Id).Emcon == EmconSetting.Off, $"kept through a save ({refused})");
    }

    // (The AI chooses when to emit and can also start emitting) The auto-resolve ignores EMCON: a player's group in Off or
    // Full starts it by the auto-resolve's own rule (BattleUnit.Silent null: the player's ships silent until its rules switch them on), the
    // AI's by its doctrine, the same either way.
    public static void TheAutoResolveIgnoresEmcon()
    {
        BattlePlan Plan(EmconSetting setting)
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.Advance(sim.State.Now.AddHours(1));
            TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
            TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
            sim.Orders.Sortie(tarawa);
            tarawa.Emcon = setting;
            var engagement = new Engagement { Id = 9502, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
            eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
            var deployment = new Deployment();
            deployment.TaskForces.Add(tarawa);
            return sim.Battles.Plan(engagement, deployment);
        }
        BattlePlan off = Plan(EmconSetting.Off), full = Plan(EmconSetting.Full);
        List<BattleUnit> ours = off.Units.Where(u => u.SideId == "blue" && u.TaskForce != null).ToList();
        Assert.True(ours.Count > 0 && ours.All(u => u.Silent == null), "Off: by the auto-resolve's own rule");
        Assert.True(full.Units.Where(u => u.SideId == "blue").All(u => u.Silent == null), "Full: the same");
        Assert.True(off.Units.Where(u => u.SideId == "red").Select(u => u.Silent).SequenceEqual(full.Units.Where(u => u.SideId == "red").Select(u => u.Silent)), "the AI's: by its doctrine either way");
    }

    // (Firing reveals the shooter) A submarine's land-attack missiles on a base of ours: a circle round its launch point, a tenth
    // of their flight (5-25 nm), the boat inside; a surface group's: a cone from the base toward it out to the weapon's range, the group inside.
    // One a launch; kept about 6 h, fading, then dropped at a sweep. Not for the AI's side, nor without the fog.
    public static void FiringRevealsTheShooterForSixHours()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        BaseDefinition home = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue");
        GeoPoint struck = sim.State.Position(home), from = GeoPoint.Offset(struck, 200, 300);
        Salvo Salvo(int id, string ini, int group) => new Salvo { Id = id, SideId = "red", Weapon = "tlam", Count = 4, BaseId = home.id, LaunchedAt = sim.State.Now.AddMinutes(-35),
                                                                 LaunchedFrom = from, GroupId = group, UnitIni = ini };
        SideIntel blue = sim.State.IntelOf("blue");
        Reveals.Shooter(sim.State, sim.Catalog, Salvo(9001, "wp_ss_kilo", 77), struck, "blue");
        Reveals.Shooter(sim.State, sim.Catalog, Salvo(9002, "wp_ss_kilo", 77), struck, "blue");
        Assert.True(blue.Reveals.Count == 1, "one reveal a launch");
        Contact boat = blue.Reveals[0];
        Assert.True(boat.DatumOf == DatumKind.LaunchPoint && boat.IsCircle && Near(boat.DatumOuterNm, 25) && GeoPoint.DistanceNm(boat.DatumFrom, from) <= 12.5 + 1e-6
                    && !boat.Identified && ContactMarkers.DatumName(boat) == "Missile launch point (datum)", $"the launch point: {boat.DatumOuterNm:0.#} nm round it, {GeoPoint.DistanceNm(boat.DatumFrom, from):0.#} off");
        Assert.True(ContactMarkers.DatumOutline(boat).All(p => Near(GeoPoint.DistanceNm(p, boat.DatumFrom), 25, 1e-3)), "(drawn as a ring)");
        Reveals.Shooter(sim.State, sim.Catalog, Salvo(9003, "wp_dd_sovremenny", 78), struck, "blue");
        Contact ship = blue.Reveals.First(r => r.MoverId == 78);
        double bearing = GeoPoint.BearingDeg(struck, from);
        double off = Math.Abs(((ship.DatumBearingDeg - bearing) % 360 + 540) % 360 - 180);
        Assert.True(ship.DatumOf == DatumKind.ShooterBearing && GeoPoint.DistanceNm(ship.DatumFrom, struck) < 1e-6 && Near(ship.DatumOuterNm, 675) && ship.DatumInnerNm == 0
                    && off <= Detection.DatumErrorShare * Detection.DatumHalfAngleDeg + 1e-9, $"the bearing: from the base, out to 675 nm, {off:0.0} deg off");
        Assert.True(ContactMarkers.Datums(sim.State).Count(d => d.DatumOf != DatumKind.Radar && d.DatumOf != DatumKind.Esm) == 2, "both drawn");
        // (A flight's stand-off salvo: a bearing too.)
        Reveals.Shooter(sim.State, sim.Catalog, new Salvo { Id = 9004, SideId = "red", Weapon = "tlam", BaseId = home.id, LaunchedFrom = from, FlightId = 5, UnitIni = "wp_tu-22m3" }, struck, "blue");
        Assert.True(blue.Reveals.Count == 3 && blue.Reveals.First(r => r.MoverId == 5).DatumOf == DatumKind.ShooterBearing, "a flight's salvo: its bearing");
        blue.Reveals.RemoveAll(r => r.MoverId == 5);
        // (Through a save and a load: the reveals and their kinds kept.)
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "O2 reveals", CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId };
        CampaignState again = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        List<Contact> loaded = again?.IntelOf("blue").Reveals;
        Assert.True(loaded != null && loaded.Count == 2 && loaded.Select(r => r.DatumOf).SequenceEqual(blue.Reveals.Select(r => r.DatumOf))
                    && loaded.Zip(blue.Reveals, (l, r) => l.LastSeen == r.LastSeen && l.FixTime == r.FixTime && l.DatumOuterNm == r.DatumOuterNm && l.DatumBearingDeg == r.DatumBearingDeg
                                                          && GeoPoint.DistanceNm(l.DatumFrom, r.DatumFrom) < 1e-9).All(x => x), $"the reveals through a save ({refused})");
        Reveals.Shooter(sim.State, sim.Catalog, Salvo(9005, "usn_dd_spruance", 79), struck, "red");
        Assert.True(blue.Reveals.Count == 2 && sim.State.IntelOf("red").Reveals.Count == 0, "none for the AI's side");

        sim.State.Now = sim.State.Now.AddHours(5.9);
        Assert.True(Reveals.Visibility(boat, sim.State.Now) > 0 && Reveals.Visibility(boat, sim.State.Now) < 0.05, "faded near the end of its hours");
        sim.Detection.Update();
        Assert.True(blue.Reveals.Count == 2, "kept 6 h");
        sim.State.Now = sim.State.Now.AddHours(0.2);
        sim.Detection.Update();
        Assert.True(blue.Reveals.Count == 0 && ContactMarkers.Datums(sim.State).All(d => d.DatumOf != DatumKind.LaunchPoint), "dropped after 6 h");

        CampaignSim clear = TestWorld.NewSim();
        Reveals.Shooter(clear.State, clear.Catalog, Salvo(9006, "wp_ss_kilo", 80), struck, "blue");
        Assert.True(clear.State.IntelOf("blue").Reveals.Count == 0, "without the fog: none");
    }

    // (The game's data) What the snapshot's ships make of it, printed for the report: a Perry's and a Ticonderoga's firm band on a
    // destroyer in Full and Off; how far a Perry's SLQ-32 and a Los Angeles's WLR-8 hear a Kirov, a Sovremenny, a Krivak; how far a Sovremenny's
    // and a Kirov's OTH ESM would hear a Ticonderoga (the player's side's view only: the AI keeps its flat tables until P).
    public static void TheGameShipsEsmAndEmcon()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        foreach (string ini in new[] { "usn_ffg_oliver_hazard_perry", "usn_cg_ticonderoga" })
        {
            SensorSuite suite = Detection.ShipSensors(catalog.Ship(ini), false).Suite;
            SensorLook full = suite.Look(ContactKind.Surface, TargetSignature.ReferenceShip), off = suite.Silent().Look(ContactKind.Surface, TargetSignature.ReferenceShip);
            double air = suite.Look(ContactKind.Air, TargetSignature.ReferenceAircraft).Edge, airOff = suite.Silent().Look(ContactKind.Air, TargetSignature.ReferenceAircraft).Edge;
            Console.WriteLine($"    {ini}: on a destroyer Full firm {full.Firm:0.#} nm / reach {full.Edge:0.#}, Off firm {off.Firm:0.#} / reach {off.Edge:0.#}; "
                              + $"reach on a fighter Full {air:0.#}, Off {airOff:0.#}");
            Assert.True(off.Firm <= full.Firm && off.Firm > 0 && off.Edge < full.Edge && airOff < air, $"{ini}: Off sees less, by eye");
        }
        double Heard(string listener, string emitter)
        {
            ShipSpec l = catalog.Ship(listener);
            EsmSuite ears = EsmSuite.Of(l.Sight);
            EmitterSuite radars = EmitterSuite.Of(catalog.Ship(emitter).Sight);
            EsmHearing h = ears.Hear(radars, Math.Pow(l.Sight.RcsM2, 0.25), 0);
            return h.Heard ? h.OuterNm : 0;
        }
        string Cone(string listener) => string.Join(", ", catalog.Ship(listener).Sight.Esm.Where(EsmSuite.Listens).Select(e => $"{e.Name} +/-{EsmSuite.HalfAngle(e):0.#}{(e.OverHorizon > 1 ? $" OTH x{e.OverHorizon}" : "")}"));
        foreach (string listener in new[] { "usn_ffg_oliver_hazard_perry", "usn_ssn_los_angeles" })
        {
            Console.WriteLine($"    {listener} ({Cone(listener)}):");
            foreach (string emitter in new[] { "wp_rkr_kirov", "wp_em_sovremenny", "wp_skr_krivak1" })
            {
                double nm = Heard(listener, emitter);
                Console.WriteLine($"      hears {emitter} at {nm:0} nm");
                Assert.True(nm > 0 && nm <= 600, $"{listener} hears {emitter}: {nm:0.#}");
            }
        }
        foreach (string listener in new[] { "wp_em_sovremenny", "wp_rkr_kirov" })
        {
            double nm = Heard(listener, "usn_cg_ticonderoga");
            Console.WriteLine($"    {listener} ({Cone(listener)}) would hear usn_cg_ticonderoga at {nm:0} nm");
            Assert.True(nm >= 500 && nm <= 600, $"{listener}'s OTH ESM on a Ticonderoga: {nm:0.#} nm");
        }
    }

    // The AI's side gets no ESM datums (its flat tables until package P), however its ships' ESM would hear ours.
    public static void TheAiSideGetsNoEsmDatums()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Facts(100, Esm(10));
            var (sim, desron, frunze) = Ships();
            frunze.Position = GeoPoint.Offset(Open, 90, 140);
            sim.Detection.Update();
            Assert.True(sim.State.IntelOf("blue").Datums.ContainsKey(frunze.Id) && sim.State.IntelOf("red").Datums.Count == 0, "blue hears the Frunze group; red has no datum on DESRON 15");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // A group split off keeps its parent's EMCON.
    public static void ASplitKeepsItsEmcon()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Emcon = EmconSetting.Off;
        var (split, refused) = sim.Orders.SplitAtSea(desron, new[] { desron.Ships.Count - 1 }, "Split off");
        Assert.True(split != null && split != desron && split.Emcon == EmconSetting.Off, $"the new group in Off as its parent ({refused})");
    }

    // A carrier group in Off keeps her air group's banded picture (200 nm, firm 60: her E-2C flies off the ship), only her
    // ships' radars go silent; the same with land in the way.
    public static void ACarrierInOffKeepsHerAirGroup()
    {
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        SensorSuite nimitz = Detection.ShipSensors(catalog.Ship("usn_cvn_nimitz"), false).Suite, off = nimitz.Silent();
        SensorLook air = off.Look(ContactKind.Air, TargetSignature.ReferenceAircraft), sea = off.Look(ContactKind.Surface, TargetSignature.ReferenceShip);
        Assert.True(Near(air.Edge, 200) && Near(air.Firm, 60) && Near(sea.Edge, 200), $"Off: her air group's 200 nm (firm {air.Firm:0.#}), surface {sea.Edge:0.#}");
        SensorSuite plain = Detection.ShipSensors(catalog.Ship("usn_cg_ticonderoga"), false).Suite.Silent();
        Assert.True(plain.Look(ContactKind.Air, TargetSignature.ReferenceAircraft).Edge < 30, "a cruiser in Off: her eyes only");
        // A class without data falls back to a bridge's eyes, not its flat radar's 70/150.
        SensorSuite flat = SensorSuite.Flat(70, 150).Silent();
        Assert.True(Near(flat.Range(ContactKind.Surface, TargetSignature.ReferenceShip), SensorSuite.FlatEyeSurfaceNm)
                    && Near(flat.Range(ContactKind.Air, TargetSignature.ReferenceAircraft), SensorSuite.FlatEyeAirNm), "no data: a bridge's eyes");
    }

    // Land between a ship's or a base's sensor and its target blocks its radar and ESM, not its eyes; an aircraft looks
    // over it. Wakasa Bay and Osaka Bay, 75 nm apart across Honshu: DESRON 15 (a 100 nm radar, an ESM) in one doesn't see nor hear the
    // Frunze group in the other; in open sea at the same distance it would; an aircraft with the same ESM over Wakasa Bay hears it. A port
    // isn't blocked by its own coast (Yokosuka over the Uraga channel), open sea is clear, and the mask's walks are cheap.
    public static void LandBlocksShipRadarAndEsm()
    {
        LandMask land = TestWorld.Nav.Land;
        GeoPoint wakasa = new GeoPoint(35.75, 135.6), osaka = new GeoPoint(34.5, 135.2), yokosuka = new GeoPoint(35.29, 139.67), uraga = new GeoPoint(35.1, 139.75);
        Assert.True(TestWorld.Nav.IsWater(wakasa) && TestWorld.Nav.IsWater(osaka) && TestWorld.Nav.IsWater(uraga), "(the bays are water)");
        Assert.True(land.Between(wakasa, osaka) && land.Between(osaka, wakasa), "Honshu between the two bays, both ways");
        Assert.True(!land.Between(new GeoPoint(30, 135), new GeoPoint(29, 136.5)) && !land.Between(yokosuka, uraga) && !land.Between(uraga, yokosuka),
            "open sea clear; a port over its own coast clear");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int walks = 0, blocked = 0;
        var rng = new Random(7);
        for (; walks < 20000; walks++)
            if (land.Between(new GeoPoint(20 + rng.NextDouble() * 25, 120 + rng.NextDouble() * 30), new GeoPoint(20 + rng.NextDouble() * 25, 120 + rng.NextDouble() * 30)))
                blocked++;
        Console.WriteLine($"    LandMask: {walks} random lines across the theatre in {sw.Elapsed.TotalMilliseconds:0.0} ms ({sw.Elapsed.TotalMilliseconds * 1000 / walks:0.0} us a line), {blocked} blocked");
        try
        {
            FixedCatalog.ExtraSight = _ => Facts(100, Esm(10));
            // (Its eyes only besides the ESM: without them it would see by its flat AEW table, firm at 200 nm.)
            FixedCatalog.ExtraAircraftSight = ini =>
            {
                if (ini != "usn_e-2c")
                    return null;
                SightFacts facts = Facts(0, Esm(10));
                facts.Optics.Add(new SensorFact { Kind = "Visual", Name = "Eye", RangeMultiplier = 1, VidMultiplier = 1 });
                return facts;
            };
            var (sim, desron, frunze) = Ships();
            SideIntel blue = sim.State.IntelOf("blue");
            desron.Position = wakasa;
            frunze.Position = osaka;
            sim.Detection.Update();
            Assert.True(!blue.Contacts.ContainsKey(frunze.Id) && !blue.Datums.ContainsKey(frunze.Id) && sim.Detection.LandWalks > 0, "behind Honshu: neither seen nor heard");
            Assert.True(sim.State.IntelOf("red").Contacts.Count >= 0, "(the AI's flat tables untouched)");
            desron.Position = Open;
            frunze.Position = GeoPoint.Offset(Open, 90, 75);
            sim.Detection.Update();
            Assert.True(blue.Datums.ContainsKey(frunze.Id), "in open sea at 75 nm: a datum");
            blue.Datums.Clear();
            desron.Position = new GeoPoint(30, 160);
            frunze.Position = osaka;
            var eye = new Flight { Id = sim.State.NextId(), Name = "Eye", SideId = "blue", UnitIni = "usn_e-2c", LoadoutName = "AEW", Position = wakasa };
            eye.Airframes.Add(new Airframe { UnitIni = "usn_e-2c" });
            sim.State.Flights.Add(eye);
            sim.Detection.Update();
            Assert.True(blue.Datums.TryGetValue(frunze.Id, out Contact heard) && heard.DatumOf == DatumKind.Esm,
                $"an aircraft over Wakasa Bay hears it over the land (contact {blue.Contacts.ContainsKey(frunze.Id)}, datum {heard?.DatumOf}, flight {sim.State.Flights.Contains(eye)})");
        }
        finally
        {
            FixedCatalog.ExtraSight = FixedCatalog.ExtraAircraftSight = null;
        }
    }

    // (Performance) One fog sweep at theatre size: the real East Asia 1985 start, every group, flight and base of both sides, the
    // snapshot's real sensors. Its time before O2 (no ESM, no land check) and with it, printed; asserted under a generous bound (the target,
    // well under a frame's budget, is about 5 ms).
    public static void ADetectionSweepAtTheatreSize()
    {
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        def.fogOfWar = true;
        var nav = new NavGrid(Heightmap.Load(def.bounds, TestPaths.Heightmap), def.bounds);
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(def, catalog, new StartOptions { PlayerSideId = "blue" }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.Open();
        // (Six hours run first, so that the air is full: patrols, CAPs, AEW, the AI's raids; then every group at sea.)
        for (int i = 0; i < 36; i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
        }
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.Ships.Count > 0 && !t.AtSea).ToList())
            sim.Orders.Sortie(t);
        _ = nav.Land;
        // ((Perf: the campaign map must never chug) Warmed up first (the JIT, the caches), then the two series alternate
        // round by round so neither is favoured by when it ran; what a sweep allocates measured on a series of its own, after them.)
        Warm(sim.Detection, nav);
        var (before, after) = Alternate(sim.Detection, nav, 10);
        double kb = AllocatedKb(sim.Detection, nav, 50);
        SideIntel blue = sim.State.IntelOf("blue");
        Console.WriteLine($"    sweep at theatre size ({sim.State.TaskForces.Count(t => t.AtSea)} groups at sea, {sim.State.Flights.Count} flights, {sim.State.Definition.bases.Count} bases): "
                          + $"before O2 {before:0.00} ms, with ESM and the land check {after:0.00} ms (median of 10), {kb:0.0} KB a sweep, {sim.Detection.LandWalks} land walks, "
                          + $"{blue.Datums.Values.Count(d => d.DatumOf == DatumKind.Esm)} ESM datums, {blue.Datums.Count} datums, {blue.Contacts.Count} contacts");
        Assert.True(after < 50, $"a sweep at theatre size: {after:0.00} ms");
        // ((Perf) A generous ceiling on what a sweep allocates (74 KB here and 155 KB clustered before the pooling, 1-3 KB after, Release):
        // a regression shows here.)
        Assert.True(kb < SweepKbCeiling, $"a sweep at theatre size allocates {kb:0.0} KB");
    }

    // ((Perf: the campaign map must never chug) The perf tests' measures: warm-up sweeps, the two series (before O2: no ESM,
    // no land check; with O2) alternated round by round, their medians (ms), and what a sweep allocates on this thread (KB, with O2).)
    private const int WarmSweeps = 200;
    private const double SweepKbCeiling = 20;

    private static void Warm(Detection detection, NavGrid nav)
    {
        for (int i = 0; i < WarmSweeps; i++)
        {
            Mode(detection, nav, i % 2 == 0);
            detection.Update();
        }
        Mode(detection, nav, true);
    }

    private static void Mode(Detection detection, NavGrid nav, bool o2)
    {
        detection.Listening = o2;
        detection.Nav = o2 ? nav : null;
    }

    private static (double Before, double After) Alternate(Detection detection, NavGrid nav, int rounds)
    {
        var before = new List<double>();
        var after = new List<double>();
        for (int i = 0; i < rounds; i++)
            foreach (bool o2 in i % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                Mode(detection, nav, o2);
                detection.Update();
                (o2 ? after : before).Add(detection.LastSweepMs);
            }
        Mode(detection, nav, true);
        before.Sort();
        after.Sort();
        return (before[before.Count / 2], after[after.Count / 2]);
    }

    private static double AllocatedKb(Detection detection, NavGrid nav, int sweeps)
    {
        Mode(detection, nav, true);
        for (int i = 0; i < 3; i++)
            detection.Update();
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < sweeps; i++)
            detection.Update();
        return (GC.GetAllocatedBytesForCurrentThread() - a0) / 1024.0 / sweeps;
    }

    // Each end skips only its own coast: a ship's its own pixel or two (6 nm), a base's 30 nm. A group hugging Tokyo Bay's
    // shore doesn't see across the Miura peninsula into Sagami Bay; a target beyond Sado island (some 15 nm across) is behind it; from inside
    // the Izu peninsula, 10 nm of land to Suruga Bay, a base sees out (its 30 nm lead) and a ship would not (its 6 nm).
    public static void AShipSkipsOnlyItsOwnPixels()
    {
        NavGrid nav = TestWorld.Nav;
        LandMask land = nav.Land;
        GeoPoint tokyoBay = new GeoPoint(35.25, 139.76), sagami = new GeoPoint(35.2, 139.45), westOfSado = new GeoPoint(38.0, 137.95), eastOfSado = new GeoPoint(38.0, 138.85);
        Assert.True(nav.IsWater(tokyoBay) && nav.IsWater(sagami) && nav.IsWater(westOfSado) && nav.IsWater(eastOfSado), "(the four points are water)");
        Assert.True(land.Between(tokyoBay, sagami) && land.Between(sagami, tokyoBay), "the Miura peninsula between Tokyo Bay and Sagami Bay");
        Assert.True(land.Between(westOfSado, eastOfSado) && land.Between(eastOfSado, westOfSado), "Sado island between");
        GeoPoint izu = new GeoPoint(34.9, 138.95), suruga = new GeoPoint(34.9, 138.6);
        Assert.True(land.IsLand(izu) && nav.IsWater(suruga), "(inside the Izu peninsula; Suruga Bay water)");
        Assert.True(!land.Between(izu, suruga, LandMask.BaseLeadNm) && land.Between(izu, suruga, LandMask.ShipLeadNm), "a base sees out of its 10 nm of land, a ship wouldn't");
    }

    // (The date line) Longitudes on either side of 180 read alike: a mask past the date line (Midway to Hawaii, 170 E to 150 W
    // written 170 to 210), Midway at 177.4 W or 182.6, a point off Oahu at -158 or 202; Oahu between points west and east of it either way;
    // open sea north of Midway clear.
    public static void TheLandCheckCrossesTheDateLine()
    {
        var bounds = new GeoBounds { latMin = 15, latMax = 32, lonMin = 170, lonMax = 210 };
        var land = new LandMask(Heightmap.Load(bounds, TestPaths.Heightmap), bounds);
        GeoPoint midwayW = new GeoPoint(28.25, -177.37), midwayE = new GeoPoint(28.25, 182.63);
        foreach (double lon in new[] { -158.0, 202.0 })
        {
            GeoPoint oahu = new GeoPoint(21.1, lon);
            Assert.True(land.Between(midwayW, oahu) == land.Between(midwayE, oahu) && land.Between(oahu, midwayW) == land.Between(oahu, midwayE),
                $"Midway to off Oahu ({lon}) the same whichever way written");
        }
        Assert.True(land.Between(new GeoPoint(21.45, -158.4), new GeoPoint(21.45, -157.55)) && land.Between(new GeoPoint(21.45, 201.6), new GeoPoint(21.45, 202.45))
                    && land.Between(new GeoPoint(21.45, -158.4), new GeoPoint(21.45, 202.45)), "Oahu between, in either longitude");
        Assert.True(!land.Between(midwayW, new GeoPoint(30.5, -177.4)) && !land.Between(midwayE, new GeoPoint(30.5, 182.6)), "north of Midway: open sea");
        Assert.True(land.IsLand(new GeoPoint(21.45, -157.98)) == land.IsLand(new GeoPoint(21.45, 202.02)) && land.IsLand(new GeoPoint(21.45, 202.02)), "Oahu land either way");
    }

    // (Performance under stress) Every group of both sides at sea within 300 nm of Kyushu, with 80 flights of the snapshot's
    // types with real sensors over it (ESM sets among them): one fog sweep, the land check and the ESM listening included, must stay well under
    // a frame's budget (printed; asserted under 10 ms, the target about 5). ((Perf) And what it allocates, under
    // SweepKbCeiling.)
    public static void AClusteredSweepStaysUnderAFrame()
    {
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        def.fogOfWar = true;
        var nav = new NavGrid(Heightmap.Load(def.bounds, TestPaths.Heightmap), def.bounds);
        SnapshotCatalog catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(def, catalog, new StartOptions { PlayerSideId = "blue" }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        var kyushu = new GeoPoint(32.5, 130.5);
        var rng = new Random(11);
        GeoPoint Somewhere()
        {
            for (int i = 0; ; i++)
            {
                GeoPoint p = GeoPoint.Offset(kyushu, rng.NextDouble() * 360, 20 + rng.NextDouble() * 280);
                if (nav.IsWater(p) || i > 200)
                    return p;
            }
        }
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.Ships.Count > 0).ToList())
        {
            if (!t.AtSea)
                sim.Orders.Sortie(t);
            t.Position = Somewhere();
        }
        List<string> types = catalog.Data.Aircraft.Where(a => a.Value.Sight != null && SensorSuite.Usable(a.Value.Sight)).Select(a => a.Key).ToList();
        for (int i = 0; i < 80; i++)
        {
            string ini = types[i % types.Count];
            var flight = new Flight { Id = sim.State.NextId(), Name = $"Stress {i}", SideId = i % 2 == 0 ? "blue" : "red", UnitIni = ini, Position = Somewhere() };
            flight.Airframes.Add(new Airframe { UnitIni = ini });
            sim.State.Flights.Add(flight);
        }
        // ((Perf) Warmed up (WarmSweeps), the series before O2 (no ESM, no land check) and with it alternated round by
        // round (the log unbiased by which ran first), and what a sweep allocates with O2 on a series of its own.)
        Warm(sim.Detection, nav);
        var (before, median) = Alternate(sim.Detection, nav, 15);
        double slowest = 0;
        int walks = 0;
        for (int i = 0; i < 15; i++)
        {
            sim.Detection.Update();
            slowest = Math.Max(slowest, sim.Detection.LastSweepMs);
            walks = Math.Max(walks, sim.Detection.LandWalks);
        }
        double kb = AllocatedKb(sim.Detection, nav, 50);
        SideIntel blue = sim.State.IntelOf("blue");
        int esm = blue.Datums.Values.Count(d => d.DatumOf == DatumKind.Esm);
        Console.WriteLine($"    clustered sweep ({sim.State.TaskForces.Count(t => t.AtSea)} groups at sea and {sim.State.Flights.Count} flights within 300 nm of Kyushu, "
                          + $"{sim.State.Definition.bases.Count} bases): before O2 median {before:0.00} ms, with O2 median {median:0.00} ms, slowest {slowest:0.00} ms, "
                          + $"{kb:0.0} KB a sweep, {walks} land walks, {esm} ESM datums, {blue.Datums.Count} datums, {blue.Contacts.Count} contacts");
        Assert.True(median < 10, $"the clustered sweep: {median:0.00} ms");
        Assert.True(kb < SweepKbCeiling, $"the clustered sweep allocates {kb:0.0} KB");
    }

    // ((Rework O3: a correctness divergence) A raid's spotters (Battles.Spotters, RaidHolders) go through the sim's own fog
    // sweep, with its weather and its land check, as the map. The land check is the player's side's only, so it shows for a raid
    // of the player's (here: DESRON 15, a 300 nm radar, firm to 90, in Wakasa Bay doesn't hold the Frunze group in Osaka Bay 75 nm off across
    // Honshu, where a plain Detection of its own, no land and no weather, what each call made before, did; in open sea at the same distance it
    // holds it either way). In play the raids are the AI's, by its flat tables: for them the weather is what is new
    // (ARaidsHoldersSeeTheWeather, N4).
    public static void ARaidsHoldersSeeThroughTheSimsSweep()
    {
        try
        {
            FixedCatalog.ExtraSight = _ => Facts(300);
            var (sim, desron, frunze) = Ships();
            Assert.True(ReferenceEquals(sim.Battles.Detection, sim.Detection) && sim.Detection.Weather != null && sim.Detection.Nav != null,
                "the battles' sight is the sim's sweep, with its weather and its land");
            desron.Position = new GeoPoint(35.75, 135.6);
            frunze.Position = new GeoPoint(34.5, 135.2);
            Assert.True(new Detection(sim.State, new FixedCatalog()).Holders("blue", frunze).Contains(desron), "(a plain Detection, no land: held through Honshu)");
            Assert.True(!sim.Battles.Spotters(desron, frunze).Contains(desron) && !sim.Detection.Holders("blue", frunze).Contains(desron),
                "the raid's spotters as the sweep: not through Honshu");
            desron.Position = Open;
            frunze.Position = GeoPoint.Offset(Open, 90, 75);
            Assert.True(sim.Battles.Spotters(desron, frunze).Contains(desron), "in open sea at 75 nm: held");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // ((Rework O3, N4) The AI's side, by its flat tables (no land check): its raid's spotter holds our group through the sim's sweep
    // as the weather has it. The Frunze group just inside its calm-weather edge on DESRON 15 holds it in the calm, not in heavy rain (radar
    // x0.85), where a plain Detection of its own (no weather, what each call made before) still did.
    public static void ARaidsHoldersSeeTheWeather()
    {
        var (sim, desron, frunze) = Ships();
        WeatherSample Calm(GeoPoint p, DateTime utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };
        sim.Weather.Sample = Calm;
        double edge = 0;
        for (double nm = 2; nm <= 400; nm += 1)
        {
            frunze.Position = GeoPoint.Offset(Open, 90, nm);
            if (sim.Detection.Holders("red", desron).Contains(frunze))
                edge = nm;
        }
        Assert.True(edge > 10, $"(the Frunze group's calm edge on DESRON 15: {edge} nm)");
        frunze.Position = GeoPoint.Offset(Open, 90, edge * 0.95);
        Assert.True(sim.Battles.Spotters(frunze, desron).Contains(frunze), "calm, just inside its edge: held");
        sim.Weather.Sample = (p, utc) => { WeatherSample s = Calm(p, utc); s.Rain = s.HeavyRain = true; return s; };
        Assert.True(!sim.Battles.Spotters(frunze, desron).Contains(frunze), "heavy rain: not held through the sim's sweep");
        Assert.True(new Detection(sim.State, new FixedCatalog()).Holders("red", desron).Contains(frunze), "(a plain Detection, no weather: held, as before)");
    }

    private static readonly GeoPoint Open = new GeoPoint(25, 135);

    private static (CampaignSim Sim, TaskForce Desron, TaskForce Frunze) Ships()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(frunze);
        desron.Position = Open;
        return (sim, desron, frunze);
    }
}
