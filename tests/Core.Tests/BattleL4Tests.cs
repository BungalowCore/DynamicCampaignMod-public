using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (0.25, Battle AI package L4, in "Your Soviet SAG vs a US carrier group": a freeze growing with the battle's minutes,
// "air: its CAP stations held" 21 ms at 4 min to 1050 ms at 28; the AI sent one fighter at a time to intercept a helicopter even
// though it was within the enemy's air defence) Air stations placed only when they change (never again and again at every look); the CAP and
// interceptors kept out of the enemy's known SAM rings and off low-value targets, a no-fly ring after a loss, wingmen joining a lead, and
// a lone ASW helicopter far off no raid.
internal static class BattleL4Tests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;
    private static readonly FixedCatalog Catalog = new FixedCatalog();
    private const double UnitPerNm = 27.559496;

    // A formation's air stations as the game holds them (x, z, its rotation override), and how often each was placed: the game's own
    // placing (FlightDeck.SetThreatBearingStationPosition) as StationPlacing.Vector has it.
    private sealed class FakeStation
    {
        public double X, Z;
        public bool Enabled, Rotates;
        public int Placed;
    }

    private static int Hold(List<FakeStation> stations, double bearing, double range)
    {
        int placed = 0;
        foreach (FakeStation s in stations)
        {
            var want = StationPlacing.Vector(bearing, range, airfield: false);
            if (!StationPlacing.Needs(s.X, s.Z, s.Enabled, s.Rotates, want))
                continue;
            (s.X, s.Z, s.Enabled, s.Rotates) = (want.X, want.Z, true, want.Rotates);
            s.Placed++;
            placed++;
        }
        return placed;
    }

    // 1. (The freeze) Ten stations of a carrier's CAP, AEW and patrol aircraft held for 60 looks on one bearing: placed at the first look
    // only, then left where they are (the game's placing never repeated); a CAP the game launches since (Spawn's SetupCAPLaunch: at a
    // fraction of the radius) placed once; a new bearing or radius: each placed once more; its rotating stations (no threat bearing) too.
    // And the decision itself costs nothing to speak of: 200 stations over 2,000 looks well under 100 ms, flat from the first looks to the last.
    public static void AirStationsArePlacedOnlyWhenTheyChange()
    {
        var east = StationPlacing.Vector(90, 100, airfield: false);
        Assert.True(Math.Abs(east.X - 100) < 1e-6 && Math.Abs(east.Z) < 1e-6 && !east.Rotates, $"bearing 090: east of its leader ({east})");
        var none = StationPlacing.Vector(1000, 100, airfield: true);
        Assert.True(none.Rotates && Math.Abs(none.Z - StationPlacing.AirfieldRange) < 1e-6, "no threat bearing: rotating; an airfield's at its fixed range");

        List<FakeStation> stations = Enumerable.Range(0, 10).Select(_ => new FakeStation()).ToList();
        double range = 59 * UnitPerNm;
        Assert.True(Hold(stations, 360, range) == 10, "the first look: all ten placed");
        for (int look = 2; look <= 60; look++)
            Assert.True(Hold(stations, 360, range) == 0, $"look {look}: none placed again (nothing changed)");
        stations.Add(new FakeStation { X = 0, Z = range * 0.6, Enabled = true, Rotates = false });
        Assert.True(Hold(stations, 360, range) == 1, "a CAP the game placed at a fraction of the radius: put out to it, once");
        Assert.True(Hold(stations, 0.1, range) == 0, "a bearing a tenth of a degree off: within a quarter mile, left alone");
        Assert.True(Hold(stations, 10, range) == 11 && Hold(stations, 10, range) == 0, "a new bearing: each placed once, then left");
        Assert.True(Hold(stations, 10, 48 * UnitPerNm) == 11, "a new radius: each placed once");
        Assert.True(Hold(stations, 1000, range) == 11 && Hold(stations, 1000, range) == 0, "no threat bearing: its rotating stations placed once");
        Assert.True(stations.All(s => s.Placed <= 6), "no station placed more often than its changes");

        List<FakeStation> wing = Enumerable.Range(0, 200).Select(_ => new FakeStation()).ToList();
        Hold(wing, 45, range);
        var clock = Stopwatch.StartNew();
        double firstMs = 0;
        for (int look = 0; look < 2000; look++)
        {
            Assert.True(Hold(wing, 45, range) == 0, "nothing placed while nothing changes");
            if (look == 99)
                firstMs = clock.Elapsed.TotalMilliseconds;
        }
        double ms = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"    [perf] 200 stations x 2000 looks: {ms:0.0} ms ({ms / 2000 * 1000:0.0} us a look; the first 100 looks {firstMs:0.0} ms)");
        Assert.True(ms < 100, $"200 stations over 2,000 looks in {ms:0.0} ms (under 100)");
        Assert.True(ms / 20 < Math.Max(firstMs, 1) * 3, $"flat: the average 100 looks ({ms / 20:0.0} ms) no dearer than the first ({firstMs:0.0} ms)");
    }

    // The game's own placing since 0.9 (the game's FlightDeck.SetThreatBearingStationPosition, 0.9.2): the station's place among its
    // formation's CAP stations turns it off the bearing by 0, 40, -40, 75, -75 degrees; with no threat bearing (above 360) the station rotates
    // with its leader, turned by the same.
    private static (double X, double Z, bool Rotates) GamePlaces(double threatBearing, double range, int capIndex)
    {
        double spread = capIndex > 0 ? new double[] { 0, 40, -40, 75, -75 }[capIndex % 5] : 0;
        double deg = threatBearing > 360 ? spread : threatBearing + spread;
        return (range * Math.Sin(deg * Math.PI / 180), range * Math.Cos(deg * Math.PI / 180), threatBearing > 360);
    }

    // (Game 0.9) A deck's CAP of six held for 60 looks on one bearing, placed by the game's own placing with its new fan: each station is
    // placed once and stands on the mod's bearing, not 40 or 75 degrees off it (the game handed the bearing less its turn); with no threat
    // bearing the game's fan stands and each is still placed once. As the mod was before this (the bearing handed over as it is, the fan
    // unknown to it), every station after the first was placed again at every look: the freeze of package L4 back.
    public static void CapStationsArePlacedOnceUnderTheGamesFan()
    {
        double range = 59 * UnitPerNm;
        Assert.True(StationPlacing.CapSpreadDeg(-1) == 0 && StationPlacing.CapSpreadDeg(0) == 0 && StationPlacing.CapSpreadDeg(1) == 40 && StationPlacing.CapSpreadDeg(2) == -40
                    && StationPlacing.CapSpreadDeg(3) == 75 && StationPlacing.CapSpreadDeg(4) == -75 && StationPlacing.CapSpreadDeg(5) == 0 && StationPlacing.CapSpreadDeg(6) == 40,
                    "the game's fan by the station's place among the CAP stations; none for the first, nor for one that is no CAP station");
        Assert.True(Math.Abs(StationPlacing.GameBearing(10, 40) - 330) < 1e-9 && Math.Abs(StationPlacing.GameBearing(350, -75) - 65) < 1e-9
                    && StationPlacing.GameBearing(1000, 40) == 1000 && StationPlacing.GameBearing(360, 0) == 0,
                    "the bearing handed to the game: less its turn, kept in 0..360 (above is the game's 'none'); 'none' stays 'none'");

        int Look(List<FakeStation> stations, double bearing, bool cancel)
        {
            int placed = 0;
            for (int i = 0; i < stations.Count; i++)
            {
                FakeStation s = stations[i];
                double spread = StationPlacing.CapSpreadDeg(i);
                if (!StationPlacing.Needs(s.X, s.Z, s.Enabled, s.Rotates, StationPlacing.Vector(bearing, range, airfield: false, cancel ? spread : 0)))
                    continue;
                var at = GamePlaces(cancel ? StationPlacing.GameBearing(bearing, spread) : bearing, range, i);
                (s.X, s.Z, s.Enabled, s.Rotates) = (at.X, at.Z, true, at.Rotates);
                s.Placed++;
                placed++;
            }
            return placed;
        }

        List<FakeStation> cap = Enumerable.Range(0, 6).Select(_ => new FakeStation()).ToList();
        Assert.True(Look(cap, 45, cancel: true) == 6, "the first look: all six placed");
        for (int look = 2; look <= 60; look++)
            Assert.True(Look(cap, 45, cancel: true) == 0, $"look {look}: none placed again");
        var on = StationPlacing.Vector(45, range, airfield: false);
        Assert.True(cap.All(s => Math.Abs(s.X - on.X) < 1e-6 && Math.Abs(s.Z - on.Z) < 1e-6 && !s.Rotates), "each stands on the mod's bearing, the game's fan cancelled");
        Assert.True(Look(cap, 1000, cancel: true) == 6 && Look(cap, 1000, cancel: true) == 0, "no threat bearing: each placed once, then left");
        Assert.True(cap.All(s => s.Rotates) && Math.Abs(cap[0].X) < 1e-6 && cap[1].X > range * 0.6 && cap[2].X < -range * 0.6,
                    "no threat bearing: the game's fan stands (the first ahead, the second to starboard, the third to port)");

        List<FakeStation> before = Enumerable.Range(0, 6).Select(_ => new FakeStation()).ToList();
        Look(before, 45, cancel: false);
        Assert.True(Look(before, 45, cancel: false) == 4 && Look(before, 45, cancel: false) == 4,
                    "as it was: the four fanned stations placed again at every look (the first and the sixth, turned by nothing, left alone)");
    }

    private static DeckPicture Deck(string tag, GeoPoint at)
    {
        var read = new AirPictures.DeckRead { Tag = tag, Name = tag, Nation = "US", Kind = DeckKind.Carrier, Position = at };
        var a = new AirPictures.AboardRead { Type = "usn_f-14", Count = 10 };
        foreach (var loadout in Catalog.Aircraft("usn_f-14").Loadouts)
            a.Loadouts.Add(new AirPictures.LoadoutRead { Name = loadout.Name, Ready = 10, StrikeReady = 10, CapReady = 10 });
        read.Aboard.Add(a);
        return AirPictures.Deck(Catalog, read);
    }

    private static ContactPicture Air(string key, GeoPoint at, bool fighter = false, bool striker = false, bool asw = false) =>
        new ContactPicture { Key = key, Kind = TrackKind.Air, Position = at, Classified = true, Identified = true, AirFighter = fighter, AirStriker = striker, AirAsw = asw, Name = key };

    private static ContactPicture Sag(string key, GeoPoint at, double sam) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = at, Classified = true, Identified = true, Role = ContactRole.Combatant, Name = key, AawReachNm = sam, CourseDeg = 0, SpeedKn = 0,
        };

    private static UnitPicture Ship(string tag, GeoPoint at) =>
        new UnitPicture
        {
            Tag = tag, Name = tag, UnitIni = "test", Position = at, CourseDeg = 0, SpeedKn = 15, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(4, 6, 3, 0), Role = ContactRole.Combatant,
        };

    private static BattlePicture Picture(double minutes, IEnumerable<ContactPicture> contacts, IEnumerable<ContactPicture> air, int pairs = 2)
    {
        var picture = new BattlePicture { SideId = "blue", Minutes = minutes };
        picture.Decks.Add(Deck("cv", Here));
        var group = new GroupPicture { Id = 1, Name = "Carrier group", Nation = "US", Intent = BattleIntent.Attack, Commanded = true, HoldsAt = Here };
        group.Units.Add(Ship("cg", GeoPoint.Offset(Here, 270, 2)));
        picture.Groups.Add(group);
        picture.Contacts.AddRange(contacts);
        picture.AirTracks.AddRange(air);
        foreach (int p in Enumerable.Range(0, pairs))
            foreach (int w in Enumerable.Range(0, 2))
                picture.Aircraft.Add(new AircraftPicture
                {
                    Key = $"f{p}{w}", PairKey = $"pair{p}", Type = "usn_f-14", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 40, 0),
                });
        return picture;
    }

    // 2. (The fourth test: F/A-18s fed one by one at the player's Ka-27 over its Kirov) A Kirov 100 nm north, its SAMs 50 nm: an ASW
    // helicopter over it refused (low value, and in its ring); a fighter 20 nm from it refused (inside 50 + 10 nm), no intercept sent;
    // one 70 nm from it (30 nm from the carrier) met; a striker inside the ring of a force 60 nm off but within 40 nm of the carrier: a
    // raid on the fleet, met. The refusals given to the Game layer while any, once more with none, then nothing.
    public static void CapStaysOutOfKnownSamRingsAndOffLowValueTargets()
    {
        Doctrine us = Doctrine.Of("US");
        GeoPoint kirovAt = GeoPoint.Offset(Here, 0, 100);
        ContactPicture kirov = Sag("kirov", kirovAt, 50);
        ContactPicture helix = Air("helix", GeoPoint.Offset(kirovAt, 180, 5), asw: true);
        ContactPicture flanker = Air("flanker", GeoPoint.Offset(kirovAt, 180, 20), fighter: true);
        ContactPicture outside = Air("outside", GeoPoint.Offset(kirovAt, 180, 70), fighter: true);
        var memory = new CommanderMemory();
        BattlePicture picture = Picture(5, new[] { kirov }, new[] { helix, flanker, outside });
        Assert.True(CapEngagement.Refusal(picture, us, memory.Air, helix)?.StartsWith("an ASW aircraft") == true, "the Ka-27 over its own ships: low value");
        Assert.True(CapEngagement.Refusal(picture, us, memory.Air, flanker)?.Contains("inside the kirov's air defence") == true,
                    $"a fighter 20 nm from the Kirov: inside its air defence ({CapEngagement.Refusal(picture, us, memory.Air, flanker)})");
        Assert.True(CapEngagement.Refusal(picture, us, memory.Air, outside) == null, "a fighter 70 nm from it: fair game");
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(picture, memory);
        List<InterceptOrder> intercepts = orders.OfType<InterceptOrder>().ToList();
        Assert.True(intercepts.Count == 1 && intercepts[0].TargetKey == "outside", $"one intercept, on the fighter outside the ring ({string.Join(" | ", intercepts.Select(i => i.Describe()))})");
        CapRulesOrder rules = orders.OfType<CapRulesOrder>().SingleOrDefault();
        Assert.True(rules != null && rules.Refused.Select(r => r.Key).SequenceEqual(new[] { "flanker", "helix" }), "the refusals given: the fighter in the ring and the helicopter");

        GeoPoint nearAt = GeoPoint.Offset(Here, 0, 60);
        ContactPicture raider = Air("raider", GeoPoint.Offset(Here, 0, 30), striker: true);
        BattlePicture close = Picture(5, new[] { Sag("udaloy", nearAt, 50) }, new[] { raider });
        Assert.True(CapEngagement.Refusal(close, us, new AirMemory(), raider) == null, "a striker 30 nm from the carrier, inside a ring: a raid on the fleet, met");

        var clearing = new CommanderMemory();
        Assert.True(AirCommander.Plan(Picture(5, new[] { kirov }, new[] { flanker }), clearing).OfType<CapRulesOrder>().Single().Refused.Count == 1, "refused while it is in the ring");
        Assert.True(AirCommander.Plan(Picture(6, new[] { kirov }, new ContactPicture[0]), clearing).OfType<CapRulesOrder>().Single().Refused.Count == 0, "gone: cleared once");
        Assert.True(!AirCommander.Plan(Picture(7, new[] { kirov }, new ContactPicture[0]), clearing).OfType<CapRulesOrder>().Any(), "then nothing");
        Assert.True(!AirCommander.Plan(Picture(5, new ContactPicture[0], new[] { Air("bandit", GeoPoint.Offset(Here, 0, 60), fighter: true) }), new CommanderMemory())
                    .OfType<CapRulesOrder>().Any(), "no ring and no low-value target: no refusals given at all");
    }

    // 3. (Losses to a SAM ring) A fighter last seen 55 nm from the Kirov (its SAMs 50) gone at the next look: a no-fly ring of 65 nm
    // around it from then on (a fighter 62 nm from it now refused, 61 before), told once; a fighter gone next to its carrier (landed) and
    // a helicopter gone far off make none.
    public static void ALossToASamRingMakesItANoFlyRing()
    {
        Doctrine us = Doctrine.Of("US");
        GeoPoint kirovAt = GeoPoint.Offset(Here, 0, 120);
        ContactPicture kirov = Sag("kirov", kirovAt, 50);
        ContactPicture at62 = Air("at62", GeoPoint.Offset(kirovAt, 180, 62), fighter: true);
        var memory = new CommanderMemory();
        BattlePicture before = Picture(10, new[] { kirov }, new[] { at62 }, pairs: 1);
        before.Aircraft.Add(new AircraftPicture { Key = "lost", Type = "usn_f-14", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(kirovAt, 180, 55) });
        before.Aircraft.Add(new AircraftPicture { Key = "landed", Type = "usn_f-14", HomeTag = "cv", Mission = AirMission.Cap, Fighter = true, Position = GeoPoint.Offset(Here, 0, 3) });
        Assert.True(CapEngagement.Refusal(before, us, memory.Air, at62) == null, "62 nm from it: outside its 60 nm ring before");
        AirCommander.Plan(before, memory);
        Assert.True(memory.Air.NoFly.Count == 0, "nothing lost yet");
        // (Gone but not shot down (despawned, landed elsewhere): no ring, wherever it was.)
        var despawned = new CommanderMemory();
        AirCommander.Plan(before, despawned);
        AirCommander.Plan(Picture(11, new[] { kirov }, new[] { at62 }, pairs: 1), despawned);
        Assert.True(despawned.Air.NoFly.Count == 0, "gone 55 nm from the Kirov but not shot down (not in AirLost): no ring");
        BattlePicture after = Picture(11, new[] { kirov }, new[] { at62 }, pairs: 1);
        after.AirLost.Add("lost");
        after.AirLost.Add("landed");
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(after, memory);
        Assert.True(memory.Air.NoFly.TryGetValue("kirov", out double ring) && Math.Abs(ring - 65) < 0.5, $"a no-fly ring of 65 nm round it ({ring:0.0})");
        Assert.True(orders.OfType<AirNote>().Count(n => n.Text.Contains("no-fly ring")) == 1, "told once");
        Assert.True(CapEngagement.Refusal(after, us, memory.Air, at62) != null, "a fighter 62 nm from it now refused");
        Assert.True(!AirCommander.Plan(Picture(12, new[] { kirov }, new[] { at62 }, pairs: 1), memory).OfType<AirNote>().Any(n => n.Text.Contains("no-fly ring")),
                    "not told again");
    }

    // 5. (The threat-axis escorts' and the decoy picket's stations, re-placed at each 15 deg of their leader's turns,
    // each placing a leak in the game) A true-bearing slot north-referenced stands still through a full circle of its leader's turns (no
    // placing), where one in its leader's frame would move at every 15 deg; placed again only when the water lets it out farther, its
    // override changed, or it is put back on its own station.
    public static void ThreatAxisStationsStayPutThroughTurns()
    {
        (bool, bool) northUp = (true, false), formation = (false, false);
        double range = 12 * UnitPerNm;
        var at = StationPlacing.TrueBearing(60, range);
        int placings = 0, leaderFrame = 0;
        (double X, double Z) framePlaced = (0, 0);
        for (int heading = 0; heading < 360; heading += 5)
        {
            var want = StationPlacing.TrueBearing(60, range);
            if (StationPlacing.Moves(at.X, at.Z, northUp, want.X, want.Z, northUp))
                placings++;
            var frame = StationPlacing.TrueBearing(60 - heading, range);
            if (StationPlacing.Moves(framePlaced.X, framePlaced.Z, formation, frame.X, frame.Z, formation))
            {
                leaderFrame++;
                framePlaced = frame;
            }
        }
        Assert.True(placings == 0, $"north-referenced: no placing through a full turn ({placings})");
        Assert.True(leaderFrame >= 70, $"in its leader's frame it would move at each turn ({leaderFrame})");
        var farther = StationPlacing.TrueBearing(60, 14 * UnitPerNm);
        Assert.True(StationPlacing.Moves(at.X, at.Z, northUp, farther.X, farther.Z, northUp), "the water lets it 2 nm farther out: placed");
        Assert.True(StationPlacing.Moves(at.X, at.Z, formation, at.X, at.Z, northUp), "its override changed (placed before L4 in the leader's frame): placed once");
        Assert.True(!StationPlacing.Moves(at.X, at.Z, northUp, at.X + 1, at.Z - 1, northUp), "within a quarter mile: left");
        // (The game's PerformConsequetiveTurn and ReturnToFormation re-task it rotating with its leader: held north-up.)
        // (The mod's own north-up ship stations alone, and their station-keeping re-task alone.)
        Assert.True(!StationPlacing.HeldRotation(modNorthUp: true, toItsLeader: true, "wp", reachable: false, asked: true),
                    "the game's station-keeping re-task of one of the mod's north-up ship stations: held north-up");
        Assert.True(StationPlacing.HeldRotation(modNorthUp: true, toItsLeader: true, "HoldingPattern_1", reachable: true, asked: true),
                    "a holding pattern (reachable, its own name): as asked");
        Assert.True(StationPlacing.HeldRotation(modNorthUp: true, toItsLeader: true, "wp", reachable: true, asked: true), "a reachable task: as asked");
        Assert.True(StationPlacing.HeldRotation(modNorthUp: false, toItsLeader: true, "HoldingPattern_1", reachable: true, asked: true),
                    "an aircraft on its carrier's threat-bearing station (not the mod's north-up ship station), in its holding pattern: untouched");
        Assert.True(StationPlacing.HeldRotation(modNorthUp: false, toItsLeader: true, "wp", reachable: false, asked: true),
                    "a player's unit, or any station not the mod's: untouched");
        Assert.True(StationPlacing.HeldRotation(modNorthUp: true, toItsLeader: false, "wp", reachable: false, asked: true), "relative to another unit than its leader: as asked");
        Assert.True(!StationPlacing.HeldRotation(modNorthUp: false, toItsLeader: true, "wp", reachable: false, asked: false), "asked not rotating: not rotating");
    }

    // 4. (Pairs) The wingman: the nearest free fighter within 60 nm of the lead; none within: none (the lead lets go). And (the deck's "a
    // raid" at 22-26 min) a lone Ka-27 100 nm off, over its own ships, is no raid.
    public static void WingmenJoinTheirLeadAndALoneHelicopterIsNoRaid()
    {
        GeoPoint lead = Here;
        var free = new[] { ("far", GeoPoint.Offset(Here, 90, 80)), ("near", GeoPoint.Offset(Here, 0, 12)), ("nearer", GeoPoint.Offset(Here, 180, 8)) };
        Assert.True(CapEngagement.Wingman(lead, free) == "nearer", "the nearest free fighter joins");
        Assert.True(CapEngagement.Wingman(lead, new[] { ("far", GeoPoint.Offset(Here, 90, 80)) }) == null, "none within 60 nm: none");

        GeoPoint kirovAt = GeoPoint.Offset(Here, 0, 100);
        BattlePicture picture = Picture(22, new[] { Sag("kirov", kirovAt, 50) }, new[] { Air("helix", GeoPoint.Offset(kirovAt, 180, 3), asw: true) });
        var (level, raiders, why) = DeckCommander.Level(picture, Doctrine.Of("US"));
        Assert.True(level != AirThreat.Raid && raiders.Count == 0, $"a lone ASW helicopter 100 nm off: no raid ({DeckCommander.Describe(level)}: {why})");
        BattlePicture near = Picture(22, new ContactPicture[0], new[] { Air("helix", GeoPoint.Offset(Here, 270, 10), asw: true) });
        Assert.True(DeckCommander.Level(near, Doctrine.Of("US")).Level == AirThreat.Raid, "one 10 nm from its ships, hunting them: a raid");
    }

    // (An enemy aircraft seen lately (not live) raises the decks' threat posture only within StaleAirFactor x the doctrine's
    // InterceptNm: of its ships for the side's level, of each deck for that deck (a second deck far off stays quiet).
    public static void AFarAirContactPutsNoDeckOnAlert()
    {
        Doctrine us = Doctrine.Of("US");
        double reach = us.InterceptNm * DeckCommander.StaleAirFactor;
        ContactPicture Seen(double nm)
        {
            ContactPicture c = Air("bear", GeoPoint.Offset(Here, 0, nm));
            c.AgeMinutes = us.StaleMinutes / 2;
            return c;
        }
        Assert.True(DeckCommander.Level(Picture(30, new ContactPicture[0], new[] { Seen(reach + 50) }), us).Level == AirThreat.Quiet, "beyond the multiple: quiet");
        Assert.True(DeckCommander.Level(Picture(30, new ContactPicture[0], new[] { Seen(reach - 50) }), us).Level == AirThreat.Threat, "within it: the enemy known");

        BattlePicture two = Picture(30, new ContactPicture[0], new[] { Seen(reach - 50) });
        two.Decks.Add(Deck("cv2", GeoPoint.Offset(Here, 180, reach * 2)));
        foreach (DeckPicture deck in two.Decks)
            deck.Planned = true;
        var notes = DeckCommander.Plan(two, new CommanderMemory().Air, us).OfType<AirNote>().Select(n => n.Text).ToList();
        Assert.True(notes.Any(t => t.StartsWith("deck plan: cv2: quiet") && t.Contains("can't reach it")) && notes.Any(t => t.StartsWith("deck plan: cv: the enemy known")),
                    $"the far deck quiet, the near one not ({string.Join(" | ", notes)})");
    }
}
