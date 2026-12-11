using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework O4) Satellites: seeded orbits (KH-11 97.9 deg sun-synchronous x2 for a western side, RORSAT and EORSAT 65 deg
// for a Soviet one), their passes over the theatre worked out once a game day, about 1-2 useful a day per side over a theatre area; the
// player's pass reveals the enemy groups under its swath as firm contacts (a camera's and a radar's identified, an ELINT's located) and updates
// the enemy bases it overflies; a camera is blinded by heavy cloud, a radar isn't; an ELINT hears only radiating groups; the enemy's passes
// are warnings only, nothing stored for the AI. Nothing saved: derived from the game's seed.
internal static class SatelliteTests
{
    private static CampaignState StateOf(string campaignId, int seed)
    {
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign(campaignId));
        return new CampaignState { Definition = def, Now = def.start, GroupSeed = seed };
    }

    private static List<SatellitePass> Passes(CampaignState state, Satellite sat, double days)
    {
        var passes = new List<SatellitePass>();
        SatelliteOrbits.PassesInto(sat, state.Definition.bounds, state.Now, state.Now.AddDays(days), passes);
        return passes;
    }

    // The ground track: its latitude never beyond the inclination's bound (65 deg; a 97.9 deg orbit's 180 - 97.9 = 82.1) and reaching it within
    // a degree in a day; a sun-synchronous KH-11 crosses the equator southbound at the same local solar time every day (its seeded 10:30 +/-
    // 45 min); over the Pacific a pass across the date line is one unbroken line in the theatre's longitudes (past 180), its edges too.
    public static void TheGroundTrackKeepsToItsInclinationAndCrossesTheDateLine()
    {
        CampaignState state = StateOf("east_asia_1985", 7);
        foreach (SideDefinition side in state.Definition.sides)
            foreach (Satellite sat in SatelliteOrbits.SetOf(state, side))
            {
                double bound = sat.InclinationDeg <= 90 ? sat.InclinationDeg : 180 - sat.InclinationDeg, most = 0;
                for (int s = 0; s < 1440 * 2; s++)
                    most = Math.Max(most, Math.Abs(SatelliteOrbits.At(sat, state.Now.AddSeconds(30 * s)).Lat));
                Assert.True(most <= bound + 1e-9 && most >= bound - 1, $"{sat.Id}: its highest latitude {most:0.00}, its bound {bound:0.0}");
            }
        Satellite kh11 = SatelliteOrbits.SetOf(state, state.Definition.Side("blue"))[0];
        var crossings = new List<double>();
        GeoPoint before = SatelliteOrbits.At(kh11, state.Now);
        for (int s = 1; s < 2880 * 3; s++)
        {
            DateTime t = state.Now.AddSeconds(30 * s);
            GeoPoint p = SatelliteOrbits.At(kh11, t);
            if (before.Lat > 0 && p.Lat <= 0)
                crossings.Add(((t.TimeOfDay.TotalHours + p.Lon / 15) % 24 + 24) % 24);
            before = p;
        }
        Assert.True(crossings.Count > 40 && crossings.Max() - crossings.Min() < 0.1 && crossings.All(h => Math.Abs(h - 10.5) <= SatelliteOrbits.Kh11LtanSpreadHours + 0.05),
            $"KH-11's southbound equator crossings at {crossings.Min():0.00}-{crossings.Max():0.00} local ({crossings.Count} in 3 days)");
        List<SatellitePass> passes = SatelliteOrbits.SetOf(state, state.Definition.Side("red")).SelectMany(s => Passes(state, s, 3)).ToList();
        List<SatellitePass> across = passes.Where(p => p.Track.Any(q => q.Lon < 180) && p.Track.Any(q => q.Lon > 180)).ToList();
        Assert.True(across.Count > 0, "(some passes cross the date line)");
        foreach (SatellitePass p in across)
            for (int i = 1; i < p.Track.Count; i++)
                Assert.True(Math.Abs(p.Track[i].Lon - p.Track[i - 1].Lon) < 10 && Math.Abs(p.Left[i].Lon - p.Left[i - 1].Lon) < 10 && Math.Abs(p.Right[i].Lon - p.Right[i - 1].Lon) < 10,
                    $"{p.Name} at {p.Time:HHmm}Z: continuous across 180 ({p.Track[i - 1].Lon:0.0} -> {p.Track[i].Lon:0.0})");
        // The swath's edges half the swath off the centre line, either side.
        SatellitePass one = across[0];
        Assert.True(Math.Abs(GeoPoint.DistanceNm(one.Track[1], one.Left[1]) - one.Satellite.HalfSwathNm) < 0.5 && Math.Abs(GeoPoint.DistanceNm(one.Track[1], one.Right[1]) - one.Satellite.HalfSwathNm) < 0.5,
            "the edges half the swath out");
    }

    // (About 1-2 useful passes a day per side over a theatre area; one KH-11, about 0.7, and the duty's cap) Over each
    // campaign's heart (its opening view, 300 nm round) and two more seas of each, on average over 30 days (a pass useful when its swath reaches
    // into the area): the Soviet side's RORSAT and EORSAT about 1-2 times a day, at most about 2 over the heart (at high latitudes the 65 deg
    // orbits tasked on a share of their revolutions only); the one KH-11 about 0.5-0.8 at mid-latitudes (daylight only), more in the north.
    public static void EachAreaSeesItsPassesADay()
    {
        var areas = new (string Campaign, string Area, double Lat, double Lon)[]
        {
            ("east_asia_1985", "heart (Japan)", 32, 138), ("east_asia_1985", "Sea of Japan", 40, 135), ("east_asia_1985", "East China Sea", 29, 125),
            ("pacific_1985_red_tide", "heart (East China Sea)", 31, 128), ("pacific_1985_red_tide", "Philippine Sea", 18, 130), ("pacific_1985_red_tide", "South China Sea", 14, 114),
            ("atlantic_1972_hold_the_gap", "heart (Faeroes)", 62, -8), ("atlantic_1972_hold_the_gap", "GIUK gap", 63, -15), ("atlantic_1972_hold_the_gap", "Norwegian Sea", 68, 5),
        };
        foreach (var (campaign, area, lat, lon) in areas)
            foreach (int seed in new[] { 11, 12 })
            {
                CampaignState state = StateOf(campaign, seed);
                foreach (SideDefinition side in state.Definition.sides)
                {
                    List<Satellite> set = SatelliteOrbits.SetOf(state, side);
                    double perDay = SatelliteOrbits.UsefulOver(set.SelectMany(s => Passes(state, s, 30)), new GeoPoint(lat, lon)) / 30.0;
                    string what = $"{campaign} {area}, {side.id} ({string.Join("+", set.Select(s => s.Name))}, duty {set[0].Duty:0.00}), seed {seed}";
                    Console.WriteLine($"    {what}: {perDay:0.00} a day");
                    // (The hearts are held to the target by the duty; the other seas within "about"; the KH-11 alone rarer.)
                    if (!SatelliteOrbits.Soviet(side))
                        Assert.InRange(perDay, 0.4, area.StartsWith("heart") ? SatelliteOrbits.SideTargetPerDay + 0.25 : 2.5, what);
                    else if (area.StartsWith("heart"))
                        Assert.InRange(perDay, 1.0, SatelliteOrbits.SideTargetPerDay + 0.25, what);
                    else
                        Assert.InRange(perDay, 0.9, 3.5, what);
                }
            }
    }

    private static readonly GeoPoint Open = new GeoPoint(25, 135);

    // A straight pass of `sat` north over `centre` (track 600 nm each way), ending now.
    private static SatellitePass Over(CampaignSim sim, Satellite sat, GeoPoint centre, bool player)
    {
        var track = Enumerable.Range(-5, 11).Select(i => GeoPoint.Offset(centre, 0, 120 * i)).ToList();
        return SatelliteOrbits.PassAlong(sat, track, sim.State.Now.AddSeconds(-(track.Count - 1) * SatelliteOrbits.StepSeconds), player);
    }

    // (Looking on every revolution: the tests' passes are made by hand, not drawn from its tasked ones.)
    private static Satellite Sat(CampaignSim sim, string name, string sideId)
    {
        Satellite sat = SatelliteOrbits.SetOf(sim.State, sim.State.Definition.Side(sideId)).First(s => s.Name == name);
        sat.Duty = 1;
        return sat;
    }

    // Every ship with a 100 nm search radar (an S-band set), as EsmEmconTests' facts.
    private static SightFacts Radiating(string unitIni) => new SightFacts
    {
        RcsM2 = 1000, VidNm = 10,
        Radars = { new SensorFact { Kind = "Radar", Name = "Test radar", Type = "Search", Role = "Surface", MaxRangeKm = 100 * SensorSuite.KmPerNm, PeakPowerKw = 10000, GainDb = 50, Frequency = "S-band" } },
    };

    private static (CampaignSim Sim, TaskForce Desron, TaskForce Frunze) Ships()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(frunze);
        desron.Position = new GeoPoint(10, 150);
        frunze.Position = Open;
        return (sim, desron, frunze);
    }

    // The player's KH-11 pass: the Frunze group under its swath (60 nm off the track) a firm, identified contact at its position now,
    // "satellite KH-11 pass", its datum dropped; another enemy group 200 nm off (beyond the 100 nm half-swath) not seen; an enemy port under
    // it (Vladivostok) looked at as if inspected now, ships and aircraft included; a notice names both. No raid's spotter (Spotted untouched).
    public static void APassRevealsWhatIsUnderItsSwathOnly()
    {
        var (sim, desron, frunze) = Ships();
        SideIntel blue = sim.State.IntelOf("blue");
        TaskForce other = sim.State.TaskForces.First(t => t.SideId == "red" && t != frunze && !(t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni))));
        sim.Orders.Sortie(other);
        GeoPoint track = GeoPoint.Offset(Open, 270, 60);
        other.Position = GeoPoint.Offset(track, 90, 200);
        blue.Contacts.Remove(frunze.Id);
        blue.Contacts.Remove(other.Id);
        blue.Datums[frunze.Id] = new Contact { MoverId = frunze.Id, DatumOuterNm = 100 };
        Satellite kh11 = Sat(sim, "KH-11", "blue");
        SatelliteWatch.Finding found = sim.Satellites.Reveal(Over(sim, kh11, track, true));
        Assert.True(found.Groups >= 1 && blue.Contacts.TryGetValue(frunze.Id, out Contact c) && c.Identified && c.LastSeen == sim.State.Now
                    && GeoPoint.DistanceNm(c.Position, frunze.Position) < 1e-6 && c.Source == "satellite KH-11 pass" && c.Count == frunze.Ships.Count && !c.IsDatum,
            "the Frunze group: firm, identified, now, where it is");
        Assert.True(!blue.Datums.ContainsKey(frunze.Id) && !ContactMarkers.HeldAsDatum(blue, frunze.Id), "its datum dropped");
        Assert.True(!blue.Contacts.ContainsKey(other.Id), "200 nm off the track: not seen");
        Assert.True(!blue.Spotted.ContainsKey(frunze.Id), "(no raid's spotter)");
        // A port under the track.
        BaseDefinition vlad = sim.State.Definition.Base("vladivostok");
        blue.Bases.Clear();
        found = sim.Satellites.Reveal(Over(sim, kh11, sim.State.Position(vlad), true));
        BaseSighting seen = sim.Invasions.Known("blue", vlad);
        Assert.True(seen != null && seen.At == sim.State.Now && seen.ForcesAt == sim.State.Now && found.Bases.Contains("Vladivostok port"), $"Vladivostok looked at now ({string.Join(", ", found.Bases)})");
        int before = sim.State.Messages.Count;
        sim.Satellites.Report(Over(sim, kh11, sim.State.Position(vlad), true));
        Assert.True(sim.State.Messages.Count == before + 1 && sim.State.Messages.Last().Text.StartsWith("KH-11 pass ") && sim.State.Messages.Last().Text.Contains("Vladivostok port")
                    && sim.State.Messages.Last().Level == MessageLevel.Notice, $"the notice: {sim.State.Messages.LastOrDefault()?.Text}");
    }

    // What each satellite tells of an overflown base: the RORSAT only its ships in port (ShipsAt; no aircraft, no land units;
    // an airfield with no port skipped), the EORSAT only its radar sites (batteries, SAM sites: SitesAt; the ground units kept as they were),
    // the KH-11 everything, aircraft included. A name saying "AB" gets no second "airfield".
    public static void EachSatelliteTellsItsOwnPartOfABase()
    {
        var (sim, desron, frunze) = Ships();
        SideIntel blue = sim.State.IntelOf("blue");
        BaseDefinition vlad = sim.State.Definition.Base("vladivostok");
        GeoPoint at = sim.State.Position(vlad);
        Satellite rorsat = Sat(sim, "RORSAT", "red"), eorsat = Sat(sim, "EORSAT", "red");
        rorsat.SideId = eorsat.SideId = "blue";
        blue.Bases.Clear();
        SatelliteWatch.Finding found = sim.Satellites.Reveal(Over(sim, rorsat, at, true));
        BaseSighting seen = sim.Invasions.Known("blue", vlad);
        int ships = sim.State.TaskForces.Where(t => !t.AtSea && t.SideId == "red" && t.PortId == "vladivostok").Sum(t => t.Ships.Count);
        Assert.True(seen != null && seen.ShipsAt == sim.State.Now && seen.ShipsInPort == ships && seen.ForcesAt == null && !seen.LandSeen && seen.SitesAt == null
                    && found.Bases.Contains("Vladivostok port") && seen.ShipsNewer, $"RORSAT: ships in port only ({seen?.ShipsInPort} of {ships})");
        // A sighting kept: the EORSAT adds the radar sites, the ground units as last seen.
        seen.GroundUnits = 9;
        seen.At = sim.State.Now.AddHours(-5);
        seen.Batteries = seen.SamSites = 0;
        sim.Satellites.Reveal(Over(sim, eorsat, at, true));
        BaseSighting survey = sim.Invasions.Survey(vlad);
        Assert.True(seen.SitesAt == sim.State.Now && seen.GroundUnits == 9 && seen.SitesNewer && seen.ForcesAt == null
                    && seen.Batteries == survey.Batteries && seen.SamSites == survey.SamSites,
            "EORSAT: radar sites only, the ground units kept");
        sim.Satellites.Reveal(Over(sim, Sat(sim, "KH-11", "blue"), at, true));
        Assert.True(seen.ForcesAt == sim.State.Now && seen.At == sim.State.Now && !seen.ShipsNewer && !seen.SitesNewer, "KH-11: everything, aircraft included");
        // An airfield with no port beside it: no radar look.
        BaseDefinition field = sim.State.Definition.bases.First(b => b.side == "red" && b.kind == BaseKind.AirBase && sim.State.Definition.ColocatedPort(b) == null);
        found = sim.Satellites.Reveal(Over(sim, rorsat, sim.State.Position(field), true));
        Assert.True(found.Bases.Count == 0 || !found.Bases.Any(n => n.StartsWith(field.name)), $"RORSAT over {field.name}: skipped");
        Assert.True(SatelliteWatch.PlaceName(new BaseDefinition { name = "Kadena AB", kind = BaseKind.AirBase }) == "Kadena AB"
                    && SatelliteWatch.PlaceName(new BaseDefinition { name = "Khabarovsk", kind = BaseKind.AirBase }) == "Khabarovsk airfield", "(names)");
    }

    // (Cloud cover blinds a camera satellite but not a signals one) Under heavy cloud (Overcast, CloudIndex 7) a KH-11 sees nothing,
    // groups nor ports; broken cloud (index 6) it sees through; a RORSAT sees the same group through the overcast, identified.
    public static void HeavyCloudBlindsTheCameraNotTheRadar()
    {
        var (sim, desron, frunze) = Ships();
        SideIntel blue = sim.State.IntelOf("blue");
        sim.Weather.Sample = (p, utc) => new WeatherSample { CloudIndex = 7, Cloud = 0.95 };
        blue.Contacts.Remove(frunze.Id);
        SatelliteWatch.Finding found = sim.Satellites.Reveal(Over(sim, Sat(sim, "KH-11", "blue"), Open, true));
        Assert.True(found.Groups == 0 && found.Bases.Count == 0 && !blue.Contacts.ContainsKey(frunze.Id), "overcast: the KH-11 sees nothing");
        sim.Weather.Sample = (p, utc) => new WeatherSample { CloudIndex = 6, Cloud = 0.8 };
        sim.Satellites.Reveal(Over(sim, Sat(sim, "KH-11", "blue"), Open, true));
        Assert.True(blue.Contacts.ContainsKey(frunze.Id), "broken cloud: seen");
        blue.Contacts.Remove(frunze.Id);
        sim.Weather.Sample = (p, utc) => new WeatherSample { CloudIndex = 7, Cloud = 0.95 };
        // (A RORSAT flown for the player's side: the kinds are the satellite's, whoever flies it.)
        Satellite rorsat = Sat(sim, "RORSAT", "red");
        rorsat.SideId = "blue";
        sim.Satellites.Reveal(Over(sim, rorsat, Open, true));
        Assert.True(blue.Contacts.TryGetValue(frunze.Id, out Contact c) && c.Identified && c.Source == "satellite RORSAT pass", "overcast: the RORSAT sees it, identified");
    }

    // (EORSAT hears only radiating groups: EMCON Off hides a group) The enemy's EORSAT over a group of the player's: heard in Full,
    // not in Off (the side's default or its own setting); a submarine group never; the RORSAT sees no submerged boat either. The player's
    // EORSAT over the AI's group (always Full): located, not identified.
    public static void TheEorsatDoesntHearAnEmconOffGroup()
    {
        try
        {
            FixedCatalog.ExtraSight = Radiating;
            EorsatHearsOnlyRadiatingGroups();
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    private static void EorsatHearsOnlyRadiatingGroups()
    {
        var (sim, desron, frunze) = Ships();
        Satellite eorsat = Sat(sim, "EORSAT", "red"), rorsat = Sat(sim, "RORSAT", "red");
        desron.Emcon = EmconSetting.Full;
        Assert.True(sim.Satellites.Sees(eorsat, desron), "Full: heard");
        desron.Emcon = EmconSetting.Off;
        Assert.True(!sim.Satellites.Sees(eorsat, desron) && sim.Satellites.Sees(rorsat, desron), "Off: not heard (the radar still sees its hulls)");
        desron.Emcon = EmconSetting.Default;
        sim.State.EmconDefault = EmconMode.Off;
        Assert.True(!sim.Satellites.Sees(eorsat, desron), "Default under the side's Off: not heard");
        sim.State.EmconDefault = EmconMode.Full;
        TaskForce boats = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0 && t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)));
        sim.Orders.Sortie(boats);
        Assert.True(!sim.Satellites.Sees(eorsat, boats) && !sim.Satellites.Sees(rorsat, boats) && !sim.Satellites.Sees(Sat(sim, "KH-11", "blue"), boats), "a submerged boat: none sees it");
        // The player's EORSAT on the AI's group.
        SideIntel blue = sim.State.IntelOf("blue");
        blue.Contacts.Remove(frunze.Id);
        eorsat.SideId = "blue";
        frunze.Emcon = EmconSetting.Off;
        sim.Satellites.Reveal(Over(sim, eorsat, Open, true));
        Assert.True(blue.Contacts.TryGetValue(frunze.Id, out Contact c) && !c.Identified && c.Source == "satellite EORSAT pass", "the AI's group (Full whatever it stores): located, unidentified");
    }

    // (The AI doesn't use what they see until P) An enemy pass over the player's group: the AI's side stores nothing (contacts,
    // datums, bases, spotted as they were), the player gets a routine warning; without a group of theirs under it, no message.
    public static void EnemyPassesGiveTheAiNothing()
    {
        var (sim, desron, frunze) = Ships();
        SideIntel red = sim.State.IntelOf("red");
        string Picture() => string.Join(";", red.Contacts.Select(c => $"{c.Key}@{c.Value.LastSeen:o}")) + "|" + red.Datums.Count + "|" + red.Bases.Count + "|" + red.Spotted.Count;
        string before = Picture();
        int messages = sim.State.Messages.Count;
        sim.Satellites.Report(Over(sim, Sat(sim, "RORSAT", "red"), desron.Position, false));
        Assert.True(Picture() == before, "the AI's picture unchanged");
        Assert.True(sim.State.Messages.Count == messages + 1 && sim.State.Messages.Last().SideId == "blue" && sim.State.Messages.Last().Level == MessageLevel.Routine
                    && sim.State.Messages.Last().Text.StartsWith("Enemy RORSAT pass"), $"a routine warning: {sim.State.Messages.LastOrDefault()?.Text}");
        sim.Satellites.Report(Over(sim, Sat(sim, "RORSAT", "red"), new GeoPoint(-30, 100), false));
        Assert.True(sim.State.Messages.Count == messages + 1 && Picture() == before, "over none of ours: nothing");
        // A day of the sim's own passes: none of the AI's contacts from a satellite.
        sim.Advance(sim.State.Now.AddHours(12));
        Assert.True(red.Contacts.Values.All(c => c.Source == null || !c.Source.StartsWith(SatelliteOrbits.SourcePrefix)), "no satellite contact on the AI's side");
        Assert.True(sim.Satellites.Count > 0, "(the passes worked out)");
    }

    // ((Rework P8, package U, view 9: "the pass reports lose '(EMCON Off hides a group)', ': the enemy may know where it is/they
    // are'") An enemy pass over our group: its Messages line reads "Enemy RORSAT pass 12:05Z over DESRON 15." and "Enemy EORSAT pass 12:05Z heard
    // DESRON 15 radiating.", nothing about EMCON or what the enemy may know.
    public static void EnemyPassReportsMakeNoEmconPromise()
    {
        try
        {
            FixedCatalog.ExtraSight = Radiating;
            var (sim, desron, _) = Ships();
            desron.Emcon = EmconSetting.Full;
            SatellitePass radar = Over(sim, Sat(sim, "RORSAT", "red"), desron.Position, false), elint = Over(sim, Sat(sim, "EORSAT", "red"), desron.Position, false);
            sim.Satellites.Report(radar);
            string over = sim.State.Messages.Last().Text;
            sim.Satellites.Report(elint);
            string heard = sim.State.Messages.Last().Text;
            Assert.True(over == $"Enemy RORSAT pass {radar.Time:HH:mm}Z over {desron.Name}.", over);
            Assert.True(heard == $"Enemy EORSAT pass {elint.Time:HH:mm}Z heard {desron.Name} radiating.", heard);
            foreach (string text in new[] { over, heard })
                Assert.True(!text.Contains("EMCON") && !text.Contains("may know"), $"no promise: {text}");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // (A seeded phase per game; save rule) The same seed gives the same passes; another seed other passes; a loaded game the same
    // (the game's seed saved already: nothing new stored).
    public static void PassesAreSeededPerGame()
    {
        string Key(CampaignState s) => string.Join(";", s.Definition.sides.SelectMany(side => SatelliteOrbits.SetOf(s, side)).SelectMany(sat => Passes(s, sat, 1))
            .Select(p => $"{p.Satellite.Id}:{p.Start:o}:{p.End:o}:{p.Track[0].Lat:0.000},{p.Track[0].Lon:0.000}"));
        string a = Key(StateOf("east_asia_1985", 101)), again = Key(StateOf("east_asia_1985", 101)), b = Key(StateOf("east_asia_1985", 102));
        Assert.True(a.Length > 0 && a == again, "the same seed: the same passes");
        Assert.True(a != b, "another seed: other passes");
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        sim.State.GroupSeed = 4242;
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "O4", CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && Key(loaded) == Key(sim.State), $"a loaded game: the same passes ({refused})");
        Assert.True(!json.Contains("KH-11") && !json.Contains("RORSAT"), "nothing of the satellites saved");
    }

    // (The same satellites in every campaign; the set belongs to the side) Red Tide's player (red, Soviet) flies RORSAT and EORSAT
    // and the enemy (blue) the KH-11s; Hold the Gap's blue the KH-11s; a watch over Red Tide marks the red passes the player's.
    public static void TheSatellitesBelongToTheSide()
    {
        CampaignState redTide = StateOf("pacific_1985_red_tide", 5), gap = StateOf("atlantic_1972_hold_the_gap", 5);
        Assert.True(string.Join(",", SatelliteOrbits.SetOf(redTide, redTide.Definition.Side("red")).Select(s => s.Name)) == "RORSAT,EORSAT"
                    && SatelliteOrbits.SetOf(redTide, redTide.Definition.Side("blue")).All(s => s.Name == "KH-11" && s.Kind == SatelliteKind.Camera), "Red Tide: red RORSAT/EORSAT, blue KH-11s");
        Assert.True(SatelliteOrbits.SetOf(gap, gap.Definition.Side("blue")).Count == 1 && SatelliteOrbits.SetOf(gap, gap.Definition.Side("red")).Any(s => s.Kind == SatelliteKind.Elint), "Hold the Gap: the same set");
        redTide.PlayerSideId = "red";
        var passes = new List<SatellitePass>();
        foreach (SideDefinition side in redTide.Definition.sides)
            foreach (Satellite sat in SatelliteOrbits.SetOf(redTide, side))
                SatelliteOrbits.PassesInto(sat, redTide.Definition.bounds, redTide.Now, redTide.Now.AddDays(1), passes, redTide.IsPlayerSide(sat.SideId));
        Assert.True(passes.Where(p => p.Player).All(p => p.Satellite.SideId == "red") && passes.Any(p => p.Player) && passes.Any(p => !p.Player && p.Name == "KH-11"), "the player's passes are red's");
    }

    // (A satellite's fix ages like any other, O3) Kept over a radar's or an ESM's datum while fresh (30 min for a ship), then the
    // datum takes over as usual; a fix from anything else isn't.
    public static void AFreshSatelliteFixHoldsOverADatum()
    {
        var c = new Contact { Kind = ContactKind.Surface, Source = "satellite KH-11 pass", LastSeen = new DateTime(1985, 6, 1, 12, 0, 0) };
        Assert.True(SatelliteOrbits.HoldsFirm(c, c.LastSeen.AddMinutes(29)) && !SatelliteOrbits.HoldsFirm(c, c.LastSeen.AddMinutes(31)), "fresh 30 min");
        c.Source = "radar, DESRON 15";
        Assert.True(!SatelliteOrbits.HoldsFirm(c, c.LastSeen.AddMinutes(1)), "not a satellite's");
        // In the sweep: the Frunze group 60 nm off DESRON 15 (a 100 nm radar, firm to 30: a datum) just fixed by a pass: kept firm, no datum;
        // 31 min on, the datum again.
        try
        {
            FixedCatalog.ExtraSight = Radiating;
            var (sim, desron, frunze) = Ships();
            desron.Position = GeoPoint.Offset(Open, 270, 60);
            SideIntel blue = sim.State.IntelOf("blue");
            sim.Detection.Update();
            Assert.True(blue.Datums.ContainsKey(frunze.Id), "(60 nm: a datum)");
            sim.Satellites.Reveal(Over(sim, Sat(sim, "KH-11", "blue"), Open, true));
            sim.Detection.Update();
            Assert.True(!blue.Datums.ContainsKey(frunze.Id) && blue.Contacts.ContainsKey(frunze.Id) && !ContactMarkers.HeldAsDatum(blue, frunze.Id), "a fresh fix: no datum hides it");
            sim.State.Now = sim.State.Now.AddMinutes(31);
            sim.Detection.Update();
            Assert.True(ContactMarkers.HeldAsDatum(blue, frunze.Id), "31 min on: the datum again");
        }
        finally
        {
            FixedCatalog.ExtraSight = null;
        }
    }

    // (The map) The layer: redrawn only on the watch's Revision, the Options' "Satellite passes" switch on by default, hidden under the
    // deployment scene; the shown passes each satellite's next and at most one later within 24 h.
    public static void TheMapLayerRedrawsOnlyWhenThePassesChange()
    {
        string ui = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src"));
        string layer = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "UI", "Map", "SatelliteLayer.cs"));
        string campaignUi = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "UI", "CampaignUI.cs"));
        Assert.True(layer.Contains("int revision = _sim.Satellites.Revision;") && layer.Contains("if (revision == _revision)") && layer.Contains("GameGeo.PositionAlong(from, p)"),
            "redrawn on the Revision; drawn across the date line from the track's first point");
        Assert.True(campaignUi.Contains("_satellites.Hidden = _scene != null || !Game.Session.ModOptions.Current.ShowSatellites;") && campaignUi.Contains("_satellites.Detach"), "wired, its switch");
        Assert.True(System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Game", "Session", "ModOptions.cs")).Contains("public bool ShowSatellites;"), "off by default");
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        sim.Satellites.Update();
        var next = new List<SatellitePass>();
        var later = new List<SatellitePass>();
        sim.Satellites.ShownInto(next, later);
        Assert.True(next.Count == 3 && next.Select(p => p.Satellite).Distinct().Count() == 3 && later.Count <= 3
                    && later.All(p => p.Time <= sim.State.Now.AddHours(SatelliteWatch.ShowHours) && next.Any(n => n.Satellite == p.Satellite && n.End < p.End)),
            $"each satellite's next ({next.Count}) and a later one within 24 h ({later.Count})");
        Assert.True(next.Count(p => p.Player) == 1 && next.Where(p => p.Player).All(p => p.Name == "KH-11"), "the player's (blue) KH-11, the enemy's RORSAT and EORSAT");
        int revision = sim.Satellites.Revision;
        sim.State.Now = next.Min(p => p.End).AddSeconds(1);
        sim.Satellites.Update();
        Assert.True(sim.Satellites.Revision > revision, "a pass over: a new revision");
        // The label: "KH-11 14:20Z", "+1d" for a later day.
        SatellitePass any = next[0];
        Assert.True(any.LabelAt(any.Time) == $"{any.Name} {any.Time:HH:mm}Z" && any.LabelAt(any.Time.AddDays(-1)) == $"{any.Name} {any.Time:HH:mm}Z +1d", "the label's day");
        // Without the fog: nothing worked out, nothing shown.
        CampaignSim clear = TestWorld.NewSim();
        clear.Satellites.Update();
        clear.Satellites.ShownInto(next, later);
        Assert.True(next.Count == 0 && later.Count == 0 && clear.Satellites.Count == 0, "no fog: no passes");
    }

    // (The performance rule) Between passes a step costs nothing: Update allocates nothing over a thousand steps once the day's passes
    // are made; the day's computation and a pass's reveal are timed (printed).
    public static void SatellitesCostNothingBetweenPasses()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        sim.Satellites.Update();
        double first = clock.Elapsed.TotalMilliseconds;
        DateTime day = sim.State.Now.Date.AddDays(1);
        sim.State.Now = day.AddMinutes(1);
        clock.Restart();
        sim.Satellites.Update();
        double daily = clock.Elapsed.TotalMilliseconds;
        // Between passes: steps up to just before the next pass ends.
        DateTime next = sim.Satellites[0].End;
        sim.State.Now = next.AddMinutes(-30) > sim.State.Now ? next.AddMinutes(-30) : sim.State.Now;
        sim.Satellites.Update();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            sim.Satellites.Update();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(allocated == 0, $"between passes: {allocated} bytes over 1,000 steps");
        SatellitePass pass = sim.Satellites[0];
        clock.Restart();
        for (int i = 0; i < 100; i++)
            sim.Satellites.Reveal(pass);
        double reveal = clock.Elapsed.TotalMilliseconds / 100;
        Console.WriteLine($"    first update (the sets' duty and a day's passes) {first:0.0} ms; a new day's passes {daily:0.0} ms ({sim.Satellites.Count} passes); a reveal {reveal:0.000} ms");
        Assert.True(daily < 200 && reveal < 5, "cheap enough");
    }
}
