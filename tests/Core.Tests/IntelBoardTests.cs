using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework O6) The INTELLIGENCE window's lines (Core/Intel/IntelBoard), what its view model syncs into its rows: strictly
// fog-safe. A contact as last seen (never where its group is now, no picture or name before it is identified, a datum without its group's
// place); a report as written (its truth, Wrong and Guess, never read: the same text and naval message either way); an enemy commander
// never named before we meet him, his dossier's claims shown as true ones; the timetable's warnings for our groups under an enemy pass
// (an ELINT's only for those that radiate); the dossier's record against us; the numbers handed out per key; the CONTACTS tab's next age edge.
internal static class IntelBoardTests
{
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static CampaignSim World(bool traits = false)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        }, commanderTraits: traits);
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static TaskForce RedAtSea(CampaignSim sim, Func<TaskForce, bool> which = null)
    {
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "red" && t.Convoy == null && t.Ships.Count >= 2 && (which == null || which(t)));
        group.PortId = null;
        group.Route.Clear();
        group.Position = new GeoPoint(34.0, 141.0);
        return group;
    }

    // (Strictly fog-safe) A contact on a red group, unidentified: listed where it was seen (the group has sailed 200 nm since), as
    // "Unknown surface contact", no picture, a rough count, its source split, its age; identified: its name AS SEEN (the group renamed since
    // reads as before) and its units; held as a datum: gone from the firm list, its datum listed at the wedge's middle with no name.
    public static void TheContactsBoardShowsOnlyWhatWasSeen()
    {
        CampaignSim sim = World();
        TaskForce red = RedAtSea(sim);
        SideIntel blue = sim.State.IntelOf("blue");
        blue.Contacts.Clear();
        blue.Datums.Clear();
        GeoPoint seenAt = red.Position;
        var contact = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = seenAt, LastSeen = sim.State.Now, Count = red.Ships.Count, Source = "radar, USS Leahy", CourseDeg = 200, SpeedKnots = 18 };
        contact.Remember(red);
        blue.Contacts[red.Id] = contact;
        string trueName = red.Name;
        red.Position = GeoPoint.Offset(seenAt, 90, 200);
        sim.State.Now = sim.State.Now.AddMinutes(70);
        var numbers = new IntelBoard.Numbers();
        numbers.Begin();
        IntelBoard.ContactLine line = IntelBoard.Contacts(sim, numbers).Single(l => l.MoverId == red.Id);
        numbers.Done();
        Assert.True(GeoPoint.DistanceNm(line.At, seenAt) < 1e-6 && GeoPoint.DistanceNm(line.At, red.Position) > 150, "where it was seen, not where it is");
        Assert.True(line.Name == "Unknown surface contact" && !line.Identified && line.Inis.Count == 0 && line.Nation == null, $"unidentified: no name, picture or flag ({line.Name})");
        Assert.True(line.Units == $"~{red.Ships.Count}" && line.What.Contains("unidentified"), $"a rough count ({line.Units}, {line.What})");
        Assert.True(line.SourceHead == "radar" && line.SourceTail == "USS Leahy" && line.Step == AgeStep.Stale && line.Seen == "1 h 10" && !line.InSight, $"its source and age ({line.Seen})");
        Assert.True(line.TrackKnown && line.Track.StartsWith("200°") && line.ReckonTo.HasValue, $"its track and the reckoning hint ({line.Track})");
        Assert.True(line.Commander == "not known" && line.CommanderId == 0, "its commander unknown");
        Assert.True(line.Label == "C-1", line.Label);
        // Identified: as seen.
        contact.Identified = true;
        red.Name = "Renamed Since";
        line = IntelBoard.Contacts(sim).Single(l => l.MoverId == red.Id);
        Assert.True(line.Name == trueName && line.Inis.SequenceEqual(contact.Units) && line.Nation == contact.Nation, $"identified: its name and units as seen ({line.Name})");
        // Held as a datum: only the cone.
        var datum = new Contact
        {
            MoverId = red.Id, Kind = ContactKind.Surface, DatumOf = DatumKind.Radar, DatumFrom = new GeoPoint(30, 138), DatumBearingDeg = 45, DatumInnerNm = 60, DatumOuterNm = 200,
            DatumHalfAngleDeg = 6, LastSeen = sim.State.Now, Source = "radar, USS New Jersey",
        };
        datum.Position = GeoPoint.Offset(datum.DatumFrom, 45, 130);
        blue.Datums[red.Id] = datum;
        Assert.True(IntelBoard.Contacts(sim).All(l => l.MoverId != red.Id), "held as a datum: off the firm list");
        IntelBoard.DatumLine d = IntelBoard.Datums(sim.State, numbers).Single();
        Assert.True(GeoPoint.DistanceNm(d.At, datum.Position) < 1e-6 && GeoPoint.DistanceNm(d.At, red.Position) > 1, "the datum at the wedge's middle, not the group");
        Assert.True(d.Name == "Surface datum" && d.Band == "60-200 nm" && d.Bearing == "045° ±6°" && d.SensorTail == "USS New Jersey" && d.Label == "D-1", $"{d.Name} {d.Band} {d.Bearing} {d.Label}");
        Assert.True(!typeof(IntelBoard.DatumLine).GetFields().Any(f => f.Name == "MoverId"), "no group id on a datum's line");
        // A report's area is the REPORTS tab's, not a datum here.
        blue.ReportAreas.Add(new Contact { MoverId = -9, DatumOf = DatumKind.Report, DatumFrom = seenAt, DatumOuterNm = 60, DatumHalfAngleDeg = 180, LastSeen = sim.State.Now, Source = "C3" });
        Assert.True(IntelBoard.Datums(sim.State).Count == 1, "report areas not among the datums");
    }

    // (NEVER show Wrong or Guess; the wording never gives away whether it is wrong) Every report's line and naval
    // message as written: flipping its truth (Wrong, Guess) changes nothing shown; the line type has no field for it; the grade's colour band
    // and the unverified look by grade alone (D-F or 4-6).
    public static void TheReportsNeverShowWhetherTheyAreRight()
    {
        CampaignSim sim = World(traits: true);
        RedAtSea(sim);
        var made = new List<IntelReport>();
        for (int i = 0; i < 60; i++)
            if (sim.GradedReports.Make("blue", "red", new Random(500 + i), i % 2 == 0 ? "SIGINT" : "HUMINT", grade: (i % 6, 1 + i % 6)) is IntelReport r)
                made.Add(r);
        Assert.True(made.Count > 20 && made.Any(r => r.Wrong), $"(reports made, some wrong: {made.Count})");
        string Shown(IntelReport r)
        {
            IntelBoard.ReportLine line = IntelBoard.Reports(sim.State).Single(l => l.Key == r.Id.ToString());
            IntelBoard.Message m = IntelBoard.MessageOf(sim.State, line);
            return string.Join("|", line.Grade, line.Text, line.KindName, line.SourceName, line.AreaLabel, line.Unverified, line.Band, m.Subject, m.Stamp, m.Footer, string.Join("/", m.Paragraphs));
        }
        foreach (IntelReport r in made)
        {
            string before = Shown(r);
            r.Wrong = !r.Wrong;
            r.Guess = !r.Guess;
            Assert.True(Shown(r) == before, $"report {r.Id} ({r.Grade}): its truth changes nothing shown");
            r.Wrong = !r.Wrong;
            r.Guess = !r.Guess;
            Assert.True(before.Contains(r.Text), "its text as written");
        }
        string[] fields = typeof(IntelBoard.ReportLine).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Select(f => f.Name).ToArray();
        foreach (string hidden in new[] { "Wrong", "Guess", "Vague", "MoverId", "Trait" })
            Assert.True(!fields.Contains(hidden), $"a report's line has no {hidden}");
        Assert.True(IntelBoard.GradeBand("A1") == 0 && IntelBoard.GradeBand("B2") == 0 && IntelBoard.GradeBand("C3") == 1 && IntelBoard.GradeBand("B3") == 1 && IntelBoard.GradeBand("D4") == 2
                    && IntelBoard.GradeBand("F6") == 2, "A-B green, C sand, D-F grey-red");
        Assert.True(!IntelBoard.Unverified("C3") && IntelBoard.Unverified("D2") && IntelBoard.Unverified("B4") && !IntelBoard.Unverified("A1"), "unverified: D-F or 4-6");
        List<IntelBoard.ReportLine> lines = IntelBoard.Reports(sim.State);
        Assert.True(lines.Count == made.Count && lines.Zip(lines.Skip(1), (a, b) => a.At >= b.At).All(x => x), "newest first");
    }

    // (Only met commanders named; the dossier) At the start every enemy fleet and sector reads "commander unknown",
    // no enemy name anywhere on the board, no task force listed (none seen), no dossier; met by a report, the fleet's commander named with his
    // dossier ("?" for each trait unknown, his real count); a false claim shown exactly as a true trait of the same grade would be.
    public static void UnmetCommandersStayUnnamed()
    {
        CampaignSim sim = World(traits: true);
        CampaignState state = sim.State;
        state.IntelReports.Of("blue").Dossiers.Clear();
        state.IntelOf("blue").Contacts.Clear();
        EnemyCommand command = EnemyCommanders.Of(state);
        List<IntelBoard.OrbatLine> lines = IntelBoard.Orbat(state);
        Assert.True(lines.Count > 0 && lines.All(l => l.Line == "commander unknown" && !l.Met && l.PersonId == 0), "every post's commander unknown");
        string all = string.Join("|", lines.Select(l => l.Name + "/" + l.Line));
        foreach (CommanderPerson p in command.Staff.People)
            Assert.True(!all.Contains(p.Name), $"{p.Name}: never named before he is met");
        Assert.True(lines.All(l => l.Kind != EnemyPost.TaskForceKind), "no task force listed before one is seen");
        EnemyPost fleet = command.Posts.First(p => p.Kind == EnemyPost.FleetKind);
        CommanderPerson admiral = EnemyCommanders.PersonOf(state, fleet);
        Assert.True(IntelBoard.DossierOf(state, admiral.Id) == null, "no dossier on one never met");
        // Met by a report: named, his dossier.
        IntelReports.Meet(state, "blue", admiral, "report B2", fleet.Title);
        IntelBoard.OrbatLine line = IntelBoard.Orbat(state).Single(l => l.Key == fleet.Key);
        Assert.True(line.Met && line.Line.Contains(admiral.Name) && line.PersonId == admiral.Id, $"met: named ({line.Line})");
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, admiral.Id);
        int traits = admiral.Traits.Count();
        Assert.True(view != null && view.Name == admiral.Name && view.Unknown == traits && view.Traits.Count(t => !t.Known) == traits && view.Traits.All(t => t.Name == "?"),
            $"his dossier: {traits} traits unknown ('?' each)");
        // A true trait and a false claim, both from C3 reports: shown alike.
        string real = admiral.Traits.First();
        string claim = Commanders.Book(state).traits.Select(t => t.id).First(t => !admiral.Has(t) && Commanders.Book(state).Trait(t)?.kind == Commanders.Book(state).Trait(real)?.kind);
        IntelReports.Learn(state, "blue", admiral, real, "report", "C3", true);
        IntelReports.Learn(state, "blue", admiral, claim, "report", "C3", false);
        view = IntelBoard.DossierOf(state, admiral.Id);
        IntelBoard.TraitCard a = view.Traits.Single(t => t.Name == Commanders.Book(state).Trait(real).name), b = view.Traits.Single(t => t.Name == Commanders.Book(state).Trait(claim).name);
        Assert.True(a.Known && b.Known && a.Kind == b.Kind && a.Evidence.Single().Grade == b.Evidence.Single().Grade && a.Evidence.Single().What == b.Evidence.Single().What,
            $"a claim reads as a true trait ({a.Kind}/{b.Kind})");
        Assert.True(!typeof(IntelBoard.TraitCard).GetFields().Any(f => f.Name == "True"), "no truth on a trait card");
        Assert.True(view.Unknown == Math.Max(0, traits - 2), "the '?' count: his real count less every listed trait");
        // His group identified: listed under the sector we saw it in, its commander unnamed until met.
        TaskForce big = sim.State.TaskForces.First(t => t.SideId == "red" && command.PostOfGroup(t.Id) != null && t.Ships.Count > 0);
        big.PortId = null;
        var seen = new Contact { MoverId = big.Id, Kind = ContactKind.Surface, Identified = true, Position = big.Position, LastSeen = state.Now, Count = big.Ships.Count };
        seen.Remember(big);
        state.IntelOf("blue").Contacts[big.Id] = seen;
        CommanderPerson captain = EnemyCommanders.OfGroup(state, big.Id);
        state.IntelReports.Of("blue").Dossiers.Remove(captain.Id);
        IntelBoard.OrbatLine tf = IntelBoard.Orbat(state).Single(l => l.Key == command.PostOfGroup(big.Id).Key);
        Assert.True(tf.Name == seen.Name && tf.Line.StartsWith("commander unknown") && !tf.Line.Contains(captain.Name), $"its group seen, its commander unnamed ({tf.Line})");
    }

    // (The timetable) An enemy ELINT pass over a group of ours that radiates: listed under it, a warning; the same group in EMCON Off:
    // not under it (an ELINT hears only radiating groups); a radar pass sees it whatever its EMCON; our own pass marked our next. ((Rework P8,
    // package U) The EMCON hint is gone: TheSatellitesTabGivesNoEmconAdvice.)
    public static void TheTimetableWarnsOfEnemyPassesOverUs()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = new GeoPoint(25, 135);
        Satellite eorsat = SatelliteOrbits.SetOf(sim.State, sim.State.Definition.Side("red")).First(s => s.Kind == SatelliteKind.Elint);
        Satellite rorsat = SatelliteOrbits.SetOf(sim.State, sim.State.Definition.Side("red")).First(s => s.Kind == SatelliteKind.Radar);
        Satellite kh11 = SatelliteOrbits.SetOf(sim.State, sim.State.Definition.Side("blue")).First(s => s.Kind == SatelliteKind.Camera);
        SatellitePass Over(Satellite sat, double hours, bool player)
        {
            var track = Enumerable.Range(-5, 11).Select(i => GeoPoint.Offset(desron.Position, 0, 120 * i)).ToList();
            return SatelliteOrbits.PassAlong(sat, track, sim.State.Now.AddHours(hours), player);
        }
        var passes = new List<SatellitePass> { Over(kh11, 0.5, true), Over(eorsat, 1, false), Over(rorsat, 2, false) };
        desron.Emcon = EmconSetting.Full;
        List<IntelBoard.PassLine> lines = IntelBoard.Passes(sim, passes);
        Assert.True(lines.Count == 3 && lines[0].Ours && lines[0].Next && lines[0].KindName == "CAMERA", "our KH-11 first, our next pass");
        IntelBoard.PassLine elint = lines.Single(l => l.Kind == SatelliteKind.Elint);
        Assert.True(elint.Warn && elint.Under.Contains(desron) && elint.Over.Contains(desron.Name), "an ELINT over our radiating group: warned");
        desron.Emcon = EmconSetting.Off;
        lines = IntelBoard.Passes(sim, passes);
        Assert.True(!lines.Single(l => l.Kind == SatelliteKind.Elint).Warn, "EMCON Off: the ELINT hears nothing");
        Assert.True(lines.Single(l => l.Kind == SatelliteKind.Radar).Under.Contains(desron), "a radar pass sees it whatever its EMCON");
        Assert.True(IntelBoard.Passes(sim, passes, hours: 0.25).Count == 0, "only the passes within the window");

        // ((1.0.1) A submarine group of ours under them: not listed submerged; surfaced beside its tender (Detection.Surfaced),
        // under the radar pass (as the satellite sees it), never under the ELINT one.)
        TaskForce boats = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
        sim.Orders.Sortie(boats);
        boats.Position = GeoPoint.Offset(desron.Position, 90, 0.2);
        desron.Emcon = EmconSetting.Full;
        lines = IntelBoard.Passes(sim, passes);
        Assert.True(lines.All(l => !l.Under.Contains(boats)), "submerged: under no pass");
        desron.Mission = new GroupMission { Kind = MissionKind.Replenish, TargetId = boats.Id, Point = boats.Position };
        Assert.True(Detection.Surfaced(boats, sim.State.TaskForces), "(surfaced beside her tender)");
        lines = IntelBoard.Passes(sim, passes);
        Assert.True(lines.Single(l => l.Kind == SatelliteKind.Radar).Under.Contains(boats) && !lines.Single(l => l.Kind == SatelliteKind.Elint).Under.Contains(boats),
                    "surfaced: under the radar pass, not the ELINT's");
    }

    // (The dossier's "record against us") A battle against his group after we met him: one battle, his ships we sank and ours lost
    // in it, counted in our dossier; a commander we never met keeps no record (nothing to show).
    public static void TheDossierCountsTheBattlesFoughtAgainstUs()
    {
        CampaignSim sim = World(traits: true);
        CampaignState state = sim.State;
        TaskForce enemy = state.TaskForces.First(t => t.SideId == "red" && EnemyCommanders.OfGroup(state, t.Id) != null && t.Ships.Count >= 2);
        TaskForce ours = state.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count >= 1);
        CommanderPerson him = EnemyCommanders.OfGroup(state, enemy.Id);
        state.IntelReports.Of("blue").Dossiers.Remove(him.Id);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 77001, Point = enemy.Position, PlayerSideId = "blue", EnemySideId = "red", At = state.Now } };
        Hull escort = enemy.Ships.First(h => h.Id != EnemyCommanders.Of(state).PostOfGroup(enemy.Id).FlagshipHullId);
        plan.Units.Add(new BattleUnit { Tag = "e1", SideId = "red", TaskForce = enemy, Hull = escort, UnitIni = escort.UnitIni, Kind = BattleUnitKind.Ship });
        plan.Units.Add(new BattleUnit { Tag = "o1", SideId = "blue", TaskForce = ours, Hull = ours.Ships[0], UnitIni = ours.Ships[0].UnitIni, Kind = BattleUnitKind.Ship });
        EnemyCommanders.RecordAgainstUs(state, plan, new HashSet<string> { "e1", "o1" });
        Assert.True(!state.IntelReports.Of("blue").Dossiers.TryGetValue(him.Id, out Dossier none) || none.Battles == 0, "never met: no record");
        EnemyCommanders.AfterBattle(state, sim.Catalog, plan, new HashSet<string> { "e1", "o1" });
        Dossier d = state.IntelReports.Of("blue").Dossiers[him.Id];
        Assert.True(d.Met && d.Battles == 1 && d.HisLosses == 1 && d.OurLosses == 1, $"one battle, one of his, one of ours ({d.Battles}/{d.HisLosses}/{d.OurLosses})");
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, him.Id);
        Assert.True(view.Battles == 1 && view.HisLosses == 1 && view.OurLosses == 1 && view.Status == "NOT CAPTURED" && view.CaptureNote.Contains("30 %"), view.CaptureNote);
    }

    // (The performance rule) What the window builds at a counter's change, measured on East Asia under the fog with every red group a
    // contact: all six boards well under a frame's budget (a ceiling only against a gross slip; the figures are printed).
    public static void TheBoardsCostLittle()
    {
        CampaignSim sim = World(traits: true);
        SideIntel blue = sim.State.IntelOf("blue");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "red"))
        {
            var c = new Contact { MoverId = t.Id, Kind = ContactKind.Surface, Position = t.Position, LastSeen = sim.State.Now.AddMinutes(-40), Identified = true, Count = t.Ships.Count, Source = "radar, test" };
            c.Remember(t);
            blue.Contacts[t.Id] = c;
        }
        for (int i = 0; i < 30; i++)
            sim.GradedReports.Make("blue", "red", new Random(i), "SIGINT");
        void All()
        {
            IntelBoard.Contacts(sim);
            IntelBoard.Datums(sim.State);
            IntelBoard.Reports(sim.State);
            IntelBoard.Passes(sim);
            IntelBoard.Orbat(sim.State);
            IntelBoard.Bases(sim);
        }
        All();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        const int runs = 20;
        for (int i = 0; i < runs; i++)
            All();
        double ms = clock.Elapsed.TotalMilliseconds / runs;
        Console.WriteLine($"    the six boards: {ms:0.00} ms ({blue.Contacts.Count} contacts, {sim.State.IntelReports.Of("blue").Reports.Count} reports)");
        Assert.True(ms < 40, $"all six boards built in {ms:0.0} ms");
    }

    // (The order of battle must not correct a wrong report) A fleet's commander "met" only through a report that put him at
    // a sector (a wrong post): listed under that sector, as the report has it; his real fleet reads "commander unknown".
    public static void AWrongPostReportIsNeverCorrected()
    {
        CampaignSim sim = World(traits: true);
        CampaignState state = sim.State;
        state.IntelReports.Of("blue").Dossiers.Clear();
        EnemyCommand command = EnemyCommanders.Of(state);
        EnemyPost fleet = command.Posts.First(p => p.Kind == EnemyPost.FleetKind);
        EnemyPost sector = command.Posts.First(p => p.Kind == EnemyPost.SectorKind && p.SideId == fleet.SideId && EnemyCommanders.PersonOf(state, p) != null);
        CommanderPerson admiral = EnemyCommanders.PersonOf(state, fleet);
        IntelReports.Meet(state, "blue", admiral, "report E5", sector.Title);
        List<IntelBoard.OrbatLine> lines = IntelBoard.Orbat(state);
        IntelBoard.OrbatLine atSector = lines.Single(l => l.Key == sector.Key), atFleet = lines.Single(l => l.Key == fleet.Key);
        Assert.True(atSector.PersonId == admiral.Id && atSector.Line.Contains(admiral.Name), $"listed where the report put him ({atSector.Line})");
        Assert.True(atFleet.Line == "commander unknown" && atFleet.PersonId == 0, $"his real post not given away ({atFleet.Line})");
        Assert.True(lines.Count(l => l.PersonId == admiral.Id) == 1, "listed once");
        Assert.True(IntelBoard.Orbat(state, fleet.SideId).Single(l => l.Key == fleet.Key).Line == "commander unknown", "the side's tab alike");
    }

    // (Numbers must never survive a lost-and-reacquired track) A contact lost and picked up again, even between two
    // refreshes, is a new track with a new number; two salvos of one shooter two S numbers.
    public static void ALostTrackComesBackWithANewNumber()
    {
        CampaignSim sim = World();
        TaskForce red = RedAtSea(sim);
        SideIntel blue = sim.State.IntelOf("blue");
        blue.Contacts.Clear();
        blue.Datums.Clear();
        void Track() => blue.Contacts[red.Id] = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = red.Position, LastSeen = sim.State.Now, Count = 2 };
        var numbers = new IntelBoard.Numbers();
        string Label()
        {
            numbers.Begin();
            string label = IntelBoard.Contacts(sim, numbers).Single(l => l.MoverId == red.Id).Label;
            numbers.Done();
            return label;
        }
        Track();
        string first = Label();
        Assert.True(Label() == first, "the same track keeps its number");
        Track();
        string second = Label();
        Assert.True(second != first, $"lost and picked up between two looks: a new number ({first} then {second})");
        blue.Reveals.Clear();
        for (int i = 0; i < 2; i++)
            blue.Reveals.Add(new Contact
            {
                MoverId = red.Id, Kind = ContactKind.Surface, DatumOf = DatumKind.ShooterBearing, DatumFrom = red.Position, DatumBearingDeg = 90, DatumOuterNm = 200, DatumHalfAngleDeg = 8,
                LastSeen = sim.State.Now, FixTime = sim.State.Now.AddMinutes(-10 * (i + 1)), Position = GeoPoint.Offset(red.Position, 90, 100),
            });
        numbers.Begin();
        List<IntelBoard.DatumLine> datums = IntelBoard.Datums(sim.State, numbers);
        numbers.Done();
        Assert.True(datums.Count == 2 && datums[0].Label != datums[1].Label && datums.All(d => d.Label.StartsWith("S-")), string.Join(",", datums.Select(d => d.Label)));
    }

    // (REPORTS get unread markers and "Mark all read", save-compatible) An older save's (or a new campaign's) reports count as
    // read; new ones unread until marked; the mark saved and loaded.
    public static void ReportsAreUnreadUntilSeen()
    {
        CampaignSim sim = World();
        RedAtSea(sim);
        SideReports blue = sim.State.IntelReports.Of("blue");
        for (int i = 0; i < 3; i++)
            sim.GradedReports.Make("blue", "red", new Random(40 + i), "SIGINT");
        blue.ReadThrough = -1;
        Assert.True(IntelBoard.Unread(sim.State) == 0, "an older save's reports: read");
        int made = 0;
        for (int i = 0; i < 4; i++)
            if (sim.GradedReports.Make("blue", "red", new Random(60 + i), "HUMINT") != null)
                made++;
        Assert.True(made > 0 && IntelBoard.Unread(sim.State) == made, $"new ones unread ({IntelBoard.Unread(sim.State)} of {made})");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "O6", CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && IntelBoard.Unread(loaded) == made, $"saved and loaded unread ({refused})");
        IntelBoard.MarkRead(sim.State);
        Assert.True(IntelBoard.Unread(sim.State) == 0, "marked read");
    }

    // (The dossier shows his superior and a status line, fog-safe from what we last saw) A sector commander's superior is his
    // sector's fleet, its commander the one we met there ("commander unknown" before); a task force commander whose group we hold identified:
    // "At sea, flag in ..." with its age; out of sight, his whereabouts unknown.
    public static void TheDossierTellsHisSuperiorAndWhereHeIs()
    {
        CampaignSim sim = World(traits: true);
        CampaignState state = sim.State;
        state.IntelReports.Of("blue").Dossiers.Clear();
        state.IntelOf("blue").Contacts.Clear();
        EnemyCommand command = EnemyCommanders.Of(state);
        EnemyPost sector = command.Posts.First(p => p.Kind == EnemyPost.SectorKind && EnemyCommanders.PersonOf(state, p) != null);
        EnemyPost fleet = command.Posts.First(p => p.Kind == EnemyPost.FleetKind && p.SideId == sector.SideId && p.FleetId == sector.FleetId);
        CommanderPerson rear = EnemyCommanders.PersonOf(state, sector), vice = EnemyCommanders.PersonOf(state, fleet);
        IntelReports.Meet(state, "blue", rear, "report B2", sector.Title);
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, rear.Id);
        Assert.True(view.Under == $"under {fleet.Title} (commander unknown)", view.Under);
        Assert.True(view.StatusLine.StartsWith("Whereabouts unknown"), view.StatusLine);
        IntelReports.Meet(state, "blue", vice, "report B2", fleet.Title);
        view = IntelBoard.DossierOf(state, rear.Id);
        Assert.True(view.Under.Contains(vice.Name) && view.Under.Contains(fleet.Title), view.Under);
        TaskForce big = state.TaskForces.First(t => t.SideId == "red" && command.PostOfGroup(t.Id) != null && t.Ships.Count > 0);
        big.PortId = null;
        CommanderPerson captain = EnemyCommanders.OfGroup(state, big.Id);
        var seen = new Contact { MoverId = big.Id, Kind = ContactKind.Surface, Identified = true, Position = big.Position, LastSeen = state.Now.AddMinutes(-50), Count = big.Ships.Count };
        seen.Remember(big);
        state.IntelOf("blue").Contacts[big.Id] = seen;
        IntelReports.Meet(state, "blue", captain, "contact", big.Name);
        view = IntelBoard.DossierOf(state, captain.Id, sim.Catalog);
        Assert.True(view.StatusLine.StartsWith("At sea, flag in ") && view.StatusLine.Contains("stale"), view.StatusLine);
    }

    // ((Rework P, T7: known faces come back) A man met at one post and back with another group: the CONTACTS line and the
    // order of battle's line for that group tell one story (neither names him until we meet him at it, both once we have); his dossier's "last
    // heard of", its career line and the order of "Other commanders met" go by when we last learnt of him (Dossier.LearntAt), not the first
    // meeting.
    public static void AKnownFaceBackAtSeaIsOneStoryInThePanel()
    {
        CampaignSim sim = World(traits: true);
        CampaignState state = sim.State;
        state.IntelReports.Of("blue").Dossiers.Clear();
        state.IntelOf("blue").Contacts.Clear();
        EnemyCommand command = EnemyCommanders.Of(state);
        TaskForce big = state.TaskForces.First(t => t.SideId == "red" && command.PostOfGroup(t.Id) is EnemyPost p && p.Kind == EnemyPost.TaskForceKind && t.Ships.Count > 0);
        big.PortId = null;
        CommanderPerson captain = EnemyCommanders.OfGroup(state, big.Id);
        EnemyPost post = command.PostOfGroup(big.Id);
        var seen = new Contact { MoverId = big.Id, Kind = ContactKind.Surface, Identified = true, Position = big.Position, LastSeen = state.Now, Count = big.Ships.Count };
        seen.Remember(big);
        state.IntelOf("blue").Contacts[big.Id] = seen;
        // Met days ago at another post (his old group's): the group's lines name no one yet.
        DateTime first = state.Now;
        IntelReports.Meet(state, "blue", captain, "contact", "Old Group");
        IntelBoard.ContactLine line() => IntelBoard.Contacts(sim).Single(l => l.MoverId == big.Id);
        IntelBoard.OrbatLine orbat() => IntelBoard.Orbat(state).Single(l => l.Key == post.Key);
        Assert.True(line().Commander == "not known" && orbat().Line.StartsWith("commander unknown"), $"met elsewhere: neither line names him ({line().Commander} / {orbat().Line})");
        state.Now = state.Now.AddDays(3);
        seen.LastSeen = state.Now;
        // Met at this group: both name him.
        IntelReports.Meet(state, "blue", captain, "contact", seen.Name);
        Assert.True(line().Commander.Contains(captain.Name) && orbat().Line.Contains(captain.Name), $"met at this group: both name him ({line().Commander} / {orbat().Line})");
        // Out of sight: last heard of when we last learnt of him; his career line from then.
        state.IntelOf("blue").Contacts.Clear();
        IntelBoard.DossierView view = IntelBoard.DossierOf(state, captain.Id, sim.Catalog);
        Assert.True(view.StatusLine == $"Whereabouts unknown · last heard of {TimeText.At(state.Now)}" && view.Met.Contains(TimeText.At(first)),
                    $"last heard of now, first met then: {view.StatusLine} / {view.Met}");
        Assert.True(view.Career[0].Item1 == TimeText.Day(state.Now) + "-", $"his post from when we learnt it: {view.Career[0].Item1}");
        // "Other commanders met": the last learnt first.
        CommanderPerson other = command.Posts.Select(p => EnemyCommanders.PersonOf(state, p)).First(p => p != null && p.Id != captain.Id);
        state.Now = state.Now.AddDays(-2);
        IntelReports.Meet(state, "blue", other, "report B2", "Elsewhere Group");
        state.Now = state.Now.AddDays(2);
        List<IntelBoard.OrbatLine> met = IntelBoard.Orbat(state).Where(l => l.Kind == "met").ToList();
        int mine = met.FindIndex(l => l.PersonId == captain.Id), theirs = met.FindIndex(l => l.PersonId == other.Id);
        Assert.True(mine >= 0 && theirs >= 0 && mine < theirs, $"the last learnt first ({string.Join(", ", met.Select(l => l.Line))})");
    }

    // ((The player's side: a group he met that was renamed while it kept its id) A man met in contact at his group: renamed (its
    // post's title with it) and identified under the new name, the CONTACTS line still names him; a known face met at another group and now at
    // this one is not named here until met here (one story with the order of battle).
    public static void ARenamedGroupStillNamesTheManMetAtIt()
    {
        CampaignSim sim = World(traits: true);
        CampaignState state = sim.State;
        state.IntelReports.Of("blue").Dossiers.Clear();
        state.IntelOf("blue").Contacts.Clear();
        EnemyCommand command = EnemyCommanders.Of(state);
        TaskForce big = state.TaskForces.First(t => t.SideId == "red" && command.PostOfGroup(t.Id) is EnemyPost p && p.Kind == EnemyPost.TaskForceKind && t.Ships.Count > 0);
        big.PortId = null;
        CommanderPerson captain = EnemyCommanders.OfGroup(state, big.Id);
        EnemyPost post = command.PostOfGroup(big.Id);
        var seen = new Contact { MoverId = big.Id, Kind = ContactKind.Surface, Identified = true, Position = big.Position, LastSeen = state.Now, Count = big.Ships.Count };
        seen.Remember(big);
        state.IntelOf("blue").Contacts[big.Id] = seen;
        IntelBoard.ContactLine line() => IntelBoard.Contacts(sim).Single(l => l.MoverId == big.Id);
        IntelReports.Meet(state, "blue", captain, "contact");
        Assert.True(line().Commander.Contains(captain.Name), $"(met in contact at his group: named, {line().Commander})");
        big.Name = post.Title = "Renamed Group";
        seen.Remember(big);
        Assert.True(seen.Name == "Renamed Group" && line().Commander.Contains(captain.Name), $"renamed, it keeps its id: still named ({seen.Name}: {line().Commander})");
        // ((S2) A later report on him claims a post that names no group: he is still named at the renamed group he was met at.)
        IntelReports.Meet(state, "blue", captain, "report", "Commander, Northern Patrol");
        Assert.True(state.IntelReports.Of("blue").Dossiers[captain.Id].PostMoverId == big.Id && line().Commander.Contains(captain.Name),
                    $"a report's claimed post keeps the group he was met at ({state.IntelReports.Of("blue").Dossiers[captain.Id].PostMoverId}: {line().Commander})");
        // A man met only at another group, now at this one: not named here until met here.
        CommanderPerson other = command.Posts.Select(p => EnemyCommanders.PersonOf(state, p)).First(p => p != null && p.Id != captain.Id);
        EnemyPost elsewhere = command.PostOf(other);
        IntelReports.Meet(state, "blue", other, "contact");
        post.PersonId = other.Id;
        elsewhere.PersonId = captain.Id;
        Assert.True(line().Commander == "not known", $"a known face met at another group: not named here yet ({line().Commander})");
    }

    // The ids handed out per key: in order of first sight, kept while listed, a key gone and seen again given a new number; the next age edge
    // of the CONTACTS tab is the soonest contact's next badge change.
    public static void NumbersAndAgeEdgesGiveNothingAway()
    {
        var numbers = new IntelBoard.Numbers();
        numbers.Begin();
        int a = numbers.Of("D", "0/5"), b = numbers.Of("D", "1/7");
        numbers.Done();
        numbers.Begin();
        Assert.True(numbers.Of("D", "1/7") == b && a == 1 && b == 2, "kept while listed");
        numbers.Done();
        numbers.Begin();
        Assert.True(numbers.Of("D", "0/5") == 3, "gone and back: a new number, never its old one");
        Assert.True(numbers.Of("C", "0/5") == 1, "each prefix its own count");
        numbers.Done();
        CampaignSim sim = World();
        SideIntel blue = sim.State.IntelOf("blue");
        blue.Contacts.Clear();
        blue.Datums.Clear();
        Assert.True(IntelBoard.NextAgeChange(sim.State) == DateTime.MaxValue, "nothing held: no edge");
        TaskForce red = RedAtSea(sim);
        blue.Contacts[red.Id] = new Contact { MoverId = red.Id, Kind = ContactKind.Surface, Position = red.Position, LastSeen = sim.State.Now.AddMinutes(-12.5) };
        DateTime next = IntelBoard.NextAgeChange(sim.State);
        Assert.True(next == ContactAge.NextChange(blue.Contacts[red.Id], sim.State.Now) && next > sim.State.Now && next <= sim.State.Now.AddMinutes(1), $"the next badge minute ({next:HH:mm:ss})");
    }
}
