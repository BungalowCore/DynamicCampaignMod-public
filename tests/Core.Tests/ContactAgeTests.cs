using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework O3, contact aging made clear) The age steps (ships and submarines fresh < 30 min, stale to 2 h, old to 12 h; aircraft
// fresh < 5 min, stale to 20, old to 60), their fade and badge, "UNCONFIRMED" at 2 h with nothing of the group's true state leaked, the
// dead-reckoning arrow only along a known moving track, and a datum hiding the old firm marker (Core/Intel/ContactAge, ContactMarkers).
internal static class ContactAgeTests
{
    private static readonly GeoPoint OpenSea = new GeoPoint(25, 135);

    private static Contact Aged(DateTime now, ContactKind kind, double minutes, double? course = null, double knots = 0, bool stopped = false) =>
        new Contact { MoverId = 1, Kind = kind, Position = OpenSea, LastSeen = now.AddMinutes(-minutes), CourseDeg = course, SpeedKnots = knots, Stopped = stopped };

    // The steps' edges for a ship's and a submarine's contact and an aircraft's, the opacities by step (100 / 65 / 40 %), and
    // when the shown age next changes (one number a frame for the map).
    public static void AgeStepsChangeAtTheirEdges()
    {
        foreach (ContactKind kind in new[] { ContactKind.Surface, ContactKind.Submarine })
        {
            Assert.True(ContactAge.StepOf(kind, 29.9 / 60) == AgeStep.Fresh && ContactAge.StepOf(kind, 0.5) == AgeStep.Stale, $"{kind}: stale at 30 min");
            Assert.True(ContactAge.StepOf(kind, 1.99) == AgeStep.Stale && ContactAge.StepOf(kind, 2) == AgeStep.Old && ContactAge.StepOf(kind, 11.9) == AgeStep.Old,
                $"{kind}: old at 2 h, until forgotten");
        }
        // (An aircraft's 5 min edge falls inside "in sight" (5.25 min, a sweep held at every sweep never dims): stale from there.)
        Assert.True(ContactAge.StepOf(ContactKind.Air, 5 / 60.0) == AgeStep.Fresh && ContactAge.StepOf(ContactKind.Air, ContactAge.InSightHours) == AgeStep.Stale,
            "air: stale once out of sight, just past 5 min");
        Assert.True(ContactAge.StepOf(ContactKind.Air, 19.9 / 60) == AgeStep.Stale && ContactAge.StepOf(ContactKind.Air, 20 / 60.0) == AgeStep.Old, "air: old at 20 min");
        Assert.True(ContactAge.Opacity(AgeStep.Fresh) == 1 && ContactAge.Opacity(AgeStep.Stale) == 0.65 && ContactAge.Opacity(AgeStep.Old) == 0.35, "100 / 65 / 35 %");
        // (N2) In sight: a sweep's interval plus the longest step a sweep may come late by, and the margin.
        Assert.True(Math.Abs(ContactAge.InSightHours * 60 - (CampaignSim.DetectEveryMinutes + CampaignSim.MaxStepSeconds / 60 + ContactAge.InSightMarginMinutes)) < 1e-9
                    && ContactAge.InSightHours * 60 > CampaignSim.DetectEveryMinutes + CampaignSim.MaxStepSeconds / 60, $"in sight {ContactAge.InSightHours * 60:0.00} min");
        // (N1) UNCONFIRMED by the bucket: from the 2 h bucket on, never before.
        Assert.True(!ContactAge.Unconfirmed(110) && ContactAge.Unconfirmed(120) && ContactAge.Unconfirmed(ContactAge.Bucket(2.0)) && !ContactAge.Unconfirmed(ContactAge.Bucket(1.999)),
            "UNCONFIRMED from the 2 h bucket");
        Assert.True(ContactAge.StepOf(ContactKind.Air, 0) == AgeStep.Fresh && ContactAge.Colour(AgeStep.Fresh) != ContactAge.Colour(AgeStep.Old), "(colours differ)");

        // The badge: to the minute in the fresh half hour, 5 min to the hour, 10 min to 2 h, hours after.
        Assert.True(ContactAge.Badge(ContactAge.Bucket(12 / 60.0)) == "12 min" && ContactAge.Badge(ContactAge.Bucket(47 / 60.0)) == "45 min", "12 min, 45 min");
        Assert.True(ContactAge.Badge(ContactAge.Bucket(100 / 60.0)) == "1 h 40" && ContactAge.Badge(ContactAge.Bucket(1.0)) == "1 h", "1 h 40, 1 h");
        Assert.True(ContactAge.Badge(ContactAge.Bucket(6.7)) == "6 h" && ReferenceEquals(ContactAge.Badge(360), ContactAge.Badge(360)), "6 h, the string kept");

        // The next change: the next bucket's edge, which is each step's edge too.
        DateTime now = new DateTime(1985, 6, 1, 12, 0, 0);
        Contact ship = Aged(now, ContactKind.Surface, 25.5);
        Assert.True(ContactAge.NextChange(ship, now) == ship.LastSeen.AddMinutes(26), "at 25.5 min: next at 26");
        Contact edge = Aged(now, ContactKind.Surface, 29.5);
        Assert.True(ContactAge.NextChange(edge, now) == edge.LastSeen.AddMinutes(30) && ContactAge.StepOf(edge, now.AddMinutes(0.5)) == AgeStep.Stale,
            "the 30 min step edge is a change");
        Contact late = Aged(now, ContactKind.Surface, 150);
        Assert.True(ContactAge.NextChange(late, now) == late.LastSeen.AddMinutes(180), "at 2 h 30: next at 3 h");
        Contact air = Aged(now, ContactKind.Air, 4.5);
        Assert.True(ContactAge.NextChange(air, now) == air.LastSeen.AddMinutes(5) && ContactAge.InSight(air, now) && ContactAge.InSight(air, now.AddMinutes(0.5)),
            "air at 4.5 min: next at the 5 min bucket edge, still in sight");
        Contact held = Aged(now, ContactKind.Air, 5.1);
        Assert.True(ContactAge.NextChange(held, now) == held.LastSeen.AddHours(ContactAge.InSightHours) && !ContactAge.InSight(held, now.AddMinutes(0.2)),
            "at 5.1 min: next at the in-sight edge (5.25), before the 6 min bucket");
    }

    // The map's name, the panel's and the bar's Seen text: in sight the name alone; then its badge; "UNCONFIRMED" from 2 h.
    public static void TheMapLabelCarriesTheAgeBadge()
    {
        var (sim, desron, frunze) = Met(30);
        CampaignState state = sim.State;
        Contact contact = state.IntelOf(state.PlayerSideId).Contacts[frunze.Id];
        DateTime seen = contact.LastSeen;
        Assert.True(ContactMarkers.MapLabel(state, frunze) == "Frunze Group" && ContactAge.SeenText(contact, state.Now) == "in sight", "in sight: the name alone");
        state.Now = seen.AddMinutes(12);
        Assert.True(ContactMarkers.MapLabel(state, frunze) == "Frunze Group · 12 min" && ContactAge.SeenText(contact, state.Now) == "12 min ago", ContactMarkers.MapLabel(state, frunze));
        Assert.True(ReferenceEquals(ContactMarkers.MapLabel(state, frunze), ContactMarkers.MapLabel(state, frunze)), "kept, not made again in the same bucket");
        Assert.True(ContactMarkers.Visibility(state, frunze) == 1, "fresh: full");
        state.Now = seen.AddMinutes(100);
        Assert.True(ContactMarkers.MapLabel(state, frunze) == "Frunze Group · 1 h 40" && ContactMarkers.Visibility(state, frunze) == 0.65, ContactMarkers.MapLabel(state, frunze));
        state.Now = seen.AddHours(6.2);
        Assert.True(ContactMarkers.MapLabel(state, frunze) == "Frunze Group · 6 h · UNCONFIRMED" && ContactAge.SeenText(contact, state.Now) == "6 h ago · UNCONFIRMED"
                    && ContactMarkers.Visibility(state, frunze) == 0.35, ContactMarkers.MapLabel(state, frunze));
        Assert.True(ContactMarkers.MapLabel(state, desron) == desron.Name && ContactMarkers.Visibility(state, desron) == 1, "ours: as it is");
        state.Definition.fogOfWar = false;
        Assert.True(ContactMarkers.MapLabel(state, frunze) == frunze.Name && ContactMarkers.Visibility(state, frunze) == 1, "fog off: nothing changes");
    }

    // (The true state is never leaked) A group unseen 2 h 30 reads the same on the map, its fade, its arrow, the panel and the
    // bar whether it sailed on out of sight, was sunk, or went into port.
    public static void UnconfirmedLeaksNothingOfTheTruth()
    {
        string Read(CampaignSim sim, int id)
        {
            CampaignState state = sim.State;
            var shown = ContactMarkers.Enemies(state).Single(e => e.Contact.MoverId == id);
            bool arrow = ContactAge.Reckoned(shown.Contact, state.Now, sim.Nav, out GeoPoint to);
            return $"{ContactMarkers.MapLabel(state, shown.Group)}|{ContactMarkers.Visibility(state, shown.Group)}|{ContactMarkers.ShownAt(state, shown.Group)}"
                   + $"|{ContactAge.SeenText(shown.Contact, state.Now)}|{ContactAge.SeenColour(shown.Contact, state.Now)}|{arrow}|{to}|{ContactMarkers.OnMap(state, shown.Group)}";
        }
        string Case(Action<CampaignSim, TaskForce> fate)
        {
            var (sim, desron, frunze) = Met(30);
            // A track: seen again 11 min later 5 nm on (a ship's track is held TrackHours / 3, 10 min), then lost far away.
            sim.State.Now = sim.State.Now.AddMinutes(11);
            frunze.Position = GeoPoint.Offset(frunze.Position, 45, 5);
            sim.Detection.Update();
            desron.Position = GeoPoint.Offset(OpenSea, 270, 400);
            fate(sim, frunze);
            sim.State.Now = sim.State.Now.AddHours(2.5);
            sim.Detection.Update();
            return Read(sim, frunze.Id);
        }
        string unseen = Case((sim, f) => f.Position = GeoPoint.Offset(f.Position, 45, 30));
        string sunk = Case((sim, f) => sim.State.TaskForces.Remove(f));
        string docked = Case((sim, f) => f.PortId = "vladivostok");
        Assert.True(unseen.Contains("UNCONFIRMED") && unseen.Contains("|True|"), $"unconfirmed, with its arrow: {unseen}");
        Assert.True(sunk == unseen && docked == unseen, $"the same whatever became of it:\n {unseen}\n {sunk}\n {docked}");
    }

    // (An arrow only, none when there's no track) The arrow runs along the last course at the track's map speed (x3) for
    // its age, capped at its kind's reach, a ship's stopped at the coast; none without a course, stopped, or in sight.
    public static void TheReckoningArrowFollowsOnlyAKnownTrack()
    {
        DateTime now = new DateTime(1985, 6, 1, 12, 0, 0);
        Contact ship = Aged(now, ContactKind.Surface, 60, course: 90, knots: 20);
        Assert.True(ContactAge.Reckoned(ship, now, null, out GeoPoint to), "a track: an arrow");
        Assert.InRange(GeoPoint.DistanceNm(OpenSea, to), 59.5, 60.5, "20 kn x the map's 3 x 1 h = 60 nm");
        Assert.InRange(GeoPoint.BearingDeg(OpenSea, to), 89, 91, "along its course");
        Assert.True(!ContactAge.Reckoned(Aged(now, ContactKind.Surface, 60), now, null, out _), "no course: none");
        Assert.True(!ContactAge.Reckoned(Aged(now, ContactKind.Surface, 60, course: 90, knots: 20, stopped: true), now, null, out _), "stopped: none");
        Assert.True(!ContactAge.Reckoned(Aged(now, ContactKind.Surface, 3, course: 90, knots: 20), now, null, out _), "in sight: none");
        Contact fast = Aged(now, ContactKind.Surface, 60, course: 0, knots: 40);
        Assert.True(ContactAge.Reckoned(fast, now, null, out GeoPoint capped), "(fast)");
        Assert.InRange(GeoPoint.DistanceNm(OpenSea, capped), fast.UncertaintyNm(now) - 0.5, fast.UncertaintyNm(now) + 0.5, "capped at its kind's reach (75 nm an hour)");
        Contact plane = Aged(now, ContactKind.Air, 10, course: 180, knots: 420);
        Assert.True(ContactAge.Reckoned(plane, now, TestWorld.Nav, out GeoPoint flown), "(air)");
        Assert.InRange(GeoPoint.DistanceNm(OpenSea, flown), 69.5, 70.5, "an aircraft's real knots, 10 min: 70 nm");
        // A ship heading for the Kii peninsula stops off its coast; an aircraft on the same course flies on over it.
        var kiiOff = new GeoPoint(33.2, 135.8);
        Contact coast = Aged(now, ContactKind.Surface, 60, course: 0, knots: 20);
        coast.Position = kiiOff;
        Assert.True(TestWorld.Nav.IsWater(kiiOff), "(at sea off Kii)");
        Assert.True(ContactAge.Reckoned(coast, now, TestWorld.Nav, out GeoPoint ashore) && TestWorld.Nav.IsWater(ashore) && GeoPoint.DistanceNm(kiiOff, ashore) < 59,
            $"stopped at the coast ({GeoPoint.DistanceNm(kiiOff, ashore):0} nm)");
    }

    // (A group held as a datum hides its old firm marker) While the player holds the group only as a datum, its old firm
    // contact is neither on the map nor listed (only the cone shows); once the datum goes, the old marker returns as it was, within its 12 h.
    public static void ADatumHidesTheOldMarkerUntilItGoes()
    {
        var (sim, desron, frunze) = Met(30);
        CampaignState state = sim.State;
        SideIntel intel = state.IntelOf(state.PlayerSideId);
        Contact firm = intel.Contacts[frunze.Id];
        Assert.True(ContactMarkers.OnMap(state, frunze) && ContactMarkers.Enemies(state).Any(e => e.Contact == firm), "(firm: shown)");
        intel.Datums[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = frunze.Position, LastSeen = state.Now, DatumFrom = desron.Position, DatumInnerNm = 30, DatumOuterNm = 100, DatumHalfAngleDeg = 6 };
        Assert.True(!ContactMarkers.OnMap(state, frunze) && ContactMarkers.Enemies(state).All(e => e.Contact != firm), "a datum now: the old marker hidden");
        Assert.True(ContactMarkers.Datums(state).Any(d => d.MoverId == frunze.Id) && intel.Contacts.ContainsKey(frunze.Id), "its cone shown; the contact kept");
        intel.Datums.Remove(frunze.Id);
        state.Now = state.Now.AddHours(3);
        Assert.True(ContactMarkers.OnMap(state, frunze) && ContactMarkers.Enemies(state).Single(e => e.Contact == firm).Group == frunze
                    && ContactMarkers.MapLabel(state, frunze).EndsWith("UNCONFIRMED"), "the datum gone: the old marker back, as aged");
    }

    // (O3: a group held as a datum drops its old firm contact everywhere for the player) The contact briefing
    // and a mission's preview leave out a group held as a datum (ContactMarkers.HeldAsDatum, the one predicate), and take it back once the datum
    // goes; the preview also leaves out an air contact past its hour, as the map does (Lapsed).
    public static void ADatumDropsTheContactFromBriefingAndPreview()
    {
        var (sim, desron, frunze) = Met(30);
        CampaignState state = sim.State;
        SideIntel intel = state.IntelOf(state.PlayerSideId);
        var engagement = new Engagement { Id = 7, Point = GeoPoint.Offset(OpenSea, 90, 15), At = state.Now, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea };
        engagement.Contacts.Add(desron);
        engagement.Contacts.Add(frunze);
        string Enemy() => string.Join(" / ", ContactBriefing.Of(sim, engagement).Sections.First(s => s.Title == "ENEMY FORCES").Lines);
        List<GeoPoint> box = new List<GeoPoint> { GeoPoint.Offset(frunze.Position, 315, 30), GeoPoint.Offset(frunze.Position, 45, 30),
                                                  GeoPoint.Offset(frunze.Position, 135, 30), GeoPoint.Offset(frunze.Position, 225, 30) };
        bool Threat(int id) => MissionPreview.ThreatsNear(intel, frunze.Position, now: state.Now).Any(c => c.MoverId == id)
                               && MissionPreview.ThreatsIn(intel, box, state.Now).Any(c => c.MoverId == id);
        Assert.True(Enemy().Contains("surface group") && Threat(frunze.Id), $"(firm: briefed and a threat) {Enemy()}");
        intel.Datums[frunze.Id] = new Contact { MoverId = frunze.Id, Kind = ContactKind.Surface, Position = frunze.Position, LastSeen = state.Now, DatumFrom = desron.Position,
                                                DatumInnerNm = 30, DatumOuterNm = 100, DatumHalfAngleDeg = 6 };
        Assert.True(!Enemy().Contains("surface group") && !Threat(frunze.Id), $"held as a datum: neither briefed nor a threat ({Enemy()})");
        Assert.True(!ContactMarkers.Holds(intel, intel.Contacts[frunze.Id]) && ContactMarkers.PlayerContact(state, frunze.Id) == null, "(the shared predicate)");
        intel.Datums.Remove(frunze.Id);
        Assert.True(Enemy().Contains("surface group") && Threat(frunze.Id), "the datum gone: back");

        var bear = new Contact { MoverId = 990010, Kind = ContactKind.Air, Position = frunze.Position, LastSeen = state.Now.AddHours(-1.5), Count = 2, SideId = "red", Name = "Bear" };
        intel.Contacts[bear.MoverId] = bear;
        Assert.True(!Threat(bear.MoverId) && MissionPreview.ThreatsNear(intel, frunze.Position).Any(c => c.MoverId == bear.MoverId),
            "an air contact past its hour: not a threat in the preview (as the map), still held without the time");
        bear.LastSeen = state.Now.AddMinutes(-30);
        Assert.True(Threat(bear.MoverId), "within its hour: a threat");
    }

    // (The performance rule: no allocations per frame) What the map asks of a contact every frame (its name with the badge, its
    // fade, its next change) allocates nothing once its bucket's string is made; the arrows' redraw work (Core side: the reckoning, a ship's
    // coast walk included) for 60 contacts is timed, printed and bounded.
    public static void TheAgeCostsNothingAFrame()
    {
        var (sim, _, frunze) = Met(30);
        CampaignState state = sim.State;
        Contact contact = state.IntelOf(state.PlayerSideId).Contacts[frunze.Id];
        state.Now = contact.LastSeen.AddMinutes(100);
        double sink = 0;
        void Frame()
        {
            sink += ContactMarkers.MapLabel(state, frunze).Length + ContactMarkers.Visibility(state, frunze) + ContactAge.NextChange(contact, state.Now).Ticks % 7
                    + ContactAge.SeenText(contact, state.Now).Length + (ContactMarkers.OnMap(state, frunze) ? 1 : 0);
        }
        Frame();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
            Frame();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"    10000 frames of a contact's label, fade, next change, Seen text and OnMap: {bytes} bytes allocated");
        Assert.True(bytes == 0, $"nothing allocated a frame ({bytes} bytes over 10000)");

        DateTime now = state.Now;
        var contacts = Enumerable.Range(0, 60).Select(i =>
        {
            Contact c = Aged(now, i % 3 == 0 ? ContactKind.Air : ContactKind.Surface, 20 + i * 7 % 600, course: i * 37 % 360, knots: i % 3 == 0 ? 400 : 18);
            c.Position = new GeoPoint(22 + i % 12, 124 + i % 15);
            return c;
        }).ToList();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int drawn = 0;
        for (int round = 0; round < 10; round++)
            foreach (Contact c in contacts)
                if (ContactAge.Reckoned(c, now, TestWorld.Nav, out _))
                    drawn++;
        double ms = sw.Elapsed.TotalMilliseconds / 10;
        Console.WriteLine($"    a redraw's reckoning for 60 contacts (a third aircraft, ships up to 10 h old, coast walks): {ms:0.000} ms, {drawn / 10} arrows");
        Assert.True(ms < 5 && sink > 0, $"the redraw's reckoning: {ms:0.000} ms");
    }

    // Fog on, the player's DESRON 15 and the enemy's Frunze Group alone at sea, `nm` apart (30 nm: identified), as MapFogTests.
    private static (CampaignSim Sim, TaskForce Desron, TaskForce Frunze) Met(double nm)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.State.IntelOf(sim.State.PlayerSideId).Contacts.Clear();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15"), frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(desron);
        sim.Orders.Sortie(frunze);
        desron.Position = OpenSea;
        frunze.Position = GeoPoint.Offset(OpenSea, 90, nm);
        sim.Detection.Update();
        return (sim, desron, frunze);
    }
}
