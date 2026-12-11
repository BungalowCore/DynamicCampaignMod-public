using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using AirMission = DynamicCampaignMod.Core.BattleAI.AirMission;

// (0.25, Battle AI overhaul, package K: electronic warfare) On built pictures: scouts
// radiating by doctrine apart from their group's EMCON (the Bear-D continuously, the S-3 in sweeps, quiet near a silent group, off going
// home); stand-off jammers planned with a strike from what it leaves aboard, held with it, orbiting beside its axis outside the target's
// SAMs, jamming at the side's own track before the weapons arrive or as the SEAD fires, home with it; strobes as a raid warning and
// bearing-only tracks (a cross-fix of two, a single one at the doctrine's range: never the jammer's true place), the CAP pushed out along
// one only with fighters up; salvos on a track held by ESM alone at the doctrine's share, fired at the ESM fix, radars off until fired;
// ships' own jammers on a raid or a missile, the decoy picket toward the threat, off after, never on a silent ship. (The levers: in-game
// checks. The classic mission: BattleAiTests.TheClassicMissionIsWrittenAsBefore, unchanged: MissionWriter is not touched.)
internal static class BattleEwTests
{
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static AircraftPicture Scout(string key, string type, AirMission mission, GeoPoint at, string home = null) =>
        new AircraftPicture { Key = key, Type = type, Mission = mission, Position = at, Scout = true, HasRadar = true, HomeTag = home };

    private static UnitPicture Unit(string tag, GeoPoint at, bool jammer = false) =>
        new UnitPicture { Tag = tag, Name = tag, Position = at, CourseDeg = 90, SpeedKn = 15, MaxSpeedKn = 30, Rating = new AutoResolve.Rating(4, 6, 3, 0), Role = ContactRole.Combatant, Jammer = jammer };

    private static GroupPicture Group(int id, string nation, params UnitPicture[] units)
    {
        var g = new GroupPicture { Id = id, Name = $"Group {id}", Nation = nation, Intent = BattleIntent.Hold, Commanded = true, HoldsAt = units[0].Position };
        g.Units.AddRange(units);
        return g;
    }

    // An air contact its side has classified: unidentified, at `speed` knots (a fast mover by default).
    private static ContactPicture Air(string key, GeoPoint at, double speed = 450) =>
        new ContactPicture { Key = key, Kind = TrackKind.Air, Position = at, Classified = true, Identified = false, Name = "air contact", SpeedKn = speed };

    // An air contact identified as a helicopter (an ASW one: no striker, fighter nor scout).
    private static ContactPicture Helo(string key, GeoPoint at) =>
        new ContactPicture { Key = key, Kind = TrackKind.Air, Position = at, Classified = true, Identified = true, AirAsw = true, Name = "wp_ka-27", SpeedKn = 120 };

    // (Do scout planes emit to find the target?) Bear-D continuously; the S-3 in the US Navy's sweeps (one minute in five);
    // quiet within 50 nm of its silent carrier group (45 once radiating), off going home; AEW left to the game; none without a radar.
    public static void ScoutsRadiateByDoctrineApartFromTheirGroup()
    {
        // The Bear-D: on at once, the whole time.
        var soviet = new CommanderMemory();
        var orders = new List<CommandOrder>();
        for (int minute = 0; minute <= 6; minute++)
        {
            var p = new BattlePicture { SideId = "red", Minutes = minute };
            p.Aircraft.Add(Scout("bear", "wp_tu-95rt", AirMission.Spotter, Here));
            ElectronicWarfare.Scouts(p, Doctrine.Soviet, soviet, orders);
        }
        Assert.True(orders.OfType<ScoutRadarOrder>().Count() == 1 && orders.OfType<ScoutRadarOrder>().Single().On && orders.OfType<ScoutRadarOrder>().Single().Rule == "continuous",
                    $"the Bear-D radiates the whole time ({Said(orders)})");

        // The S-3: on at 0, off at 1, on again at 5 (a sweep's turn: not logged again).
        var usn = new CommanderMemory();
        var sweeps = new List<(double Minute, ScoutRadarOrder Order)>();
        for (int minute = 0; minute <= 5; minute++)
        {
            var p = new BattlePicture { SideId = "blue", Minutes = minute };
            p.Aircraft.Add(Scout("s3", "usn_s-3a", AirMission.Mpa, Here));
            var o = new List<CommandOrder>();
            ElectronicWarfare.Scouts(p, Doctrine.UsNavy, usn, o);
            sweeps.AddRange(o.OfType<ScoutRadarOrder>().Select(x => ((double)minute, x)));
        }
        Assert.True(sweeps.Count == 3 && sweeps[0].Minute == 0 && sweeps[0].Order.On && !sweeps[0].Order.Quiet && sweeps[1].Minute == 1 && !sweeps[1].Order.On
                    && sweeps[2].Minute == 5 && sweeps[2].Order.On && sweeps[2].Order.Quiet && sweeps[0].Order.Rule == "sweep",
                    $"sweeps of a minute every five ({string.Join(", ", sweeps.Select(s => $"{s.Minute}: {s.Order.Describe()}"))})");

        // Launched from a silent carrier group: off within 50 nm; on (sweeping) beyond; kept on to 45; off inside it; off going home.
        var memory = new CommanderMemory();
        memory.Of(1).Emcon = Emcon.Silent;
        ScoutRadarOrder Look(double minute, double nm, bool leaving = false)
        {
            var p = new BattlePicture { SideId = "blue", Minutes = minute };
            p.Groups.Add(Group(1, "US", Unit("cv1", Here), Unit("dd1", GeoPoint.Offset(Here, 0, 3))));
            AircraftPicture s3 = Scout("s3", "usn_s-3a", AirMission.Search, GeoPoint.Offset(Here, 90, nm), home: "cv1");
            s3.Leaving = leaving;
            p.Aircraft.Add(s3);
            var o = new List<CommandOrder>();
            ElectronicWarfare.Scouts(p, Doctrine.UsNavy, memory, o);
            return o.OfType<ScoutRadarOrder>().SingleOrDefault();
        }
        ScoutRadarOrder near = Look(0, 20), out1 = Look(1, 60), hold = Look(6, 47), inside = Look(7, 44), home = Look(10, 80, leaving: true);
        Assert.True(near != null && !near.On && near.Rule == "quiet" && near.Reason.Contains("silent") && out1 != null && out1.On && out1.Rule == "sweep"
                    && hold == null && inside != null && !inside.On && inside.Rule == "quiet" && home != null && home.Rule == "home",
                    $"quiet near its silent group, radiating beyond, off home ({near?.Describe()} || {out1?.Describe()} || {hold?.Describe()} || {inside?.Describe()} || {home?.Describe()})");
        // The same group radiating: no quiet distance.
        memory.Of(1).Emcon = Emcon.Radiate;
        ScoutRadarOrder free = Look(20, 10);
        Assert.True(free != null && free.On && free.Rule == "sweep", $"its group radiating: it sweeps at once ({free?.Describe()})");

        // (An AEW type flying a search: continuous, as the Bear-D.)
        var aewMemory = new CommanderMemory();
        var aew = new List<CommandOrder>();
        for (int minute = 0; minute <= 3; minute++)
        {
            var p = new BattlePicture { SideId = "blue", Minutes = minute };
            AircraftPicture e2 = Scout("e2s", "usn_e-2c", AirMission.Search, Here);
            e2.AewType = true;
            p.Aircraft.Add(e2);
            ElectronicWarfare.Scouts(p, Doctrine.UsNavy, aewMemory, aew);
        }
        Assert.True(aew.OfType<ScoutRadarOrder>().Count() == 1 && aew.OfType<ScoutRadarOrder>().Single().On && aew.OfType<ScoutRadarOrder>().Single().Rule == "continuous",
                    $"an AEW type on a search radiates the whole time ({Said(aew)})");

        // AEW is the game's own; an aircraft with no search radar gets nothing; the electronic warfare's levers off: nothing.
        var other = new BattlePicture { SideId = "blue", Minutes = 0 };
        other.Aircraft.Add(Scout("e2", "usn_e-2c", AirMission.Aew, Here));
        AircraftPicture blind = Scout("blind", "usn_s-3a", AirMission.Mpa, Here);
        blind.HasRadar = false;
        other.Aircraft.Add(blind);
        var none = new List<CommandOrder>();
        ElectronicWarfare.Scouts(other, Doctrine.UsNavy, new CommanderMemory(), none);
        var off = new BattlePicture { SideId = "red", Minutes = 0, EwOps = false };
        off.Aircraft.Add(Scout("bear", "wp_tu-95rt", AirMission.Spotter, Here));
        ElectronicWarfare.Scouts(off, Doctrine.Soviet, new CommanderMemory(), none);
        Assert.True(none.Count == 0, $"AEW, no radar, levers off: no order ({Said(none)})");

        // From the air commander's plan (with the deck plan's read): its scouts' radar orders come with its other air orders.
        var planned = new BattlePicture { SideId = "red", Minutes = 0, DeckOps = true };
        planned.Aircraft.Add(Scout("bear", "wp_tu-95rt", AirMission.Spotter, Here));
        Assert.True(AirCommander.Plan(planned, new CommanderMemory(), Doctrine.Soviet).OfType<ScoutRadarOrder>().Any(o => o.On), "the air commander plans its scouts' radars");
    }

    private static LoadoutPicture Lo(string name, AirRole role, int ready, WeaponPicture asm = null, double radius = 600) =>
        new LoadoutPicture { Name = name, Role = role, Ready = ready, StrikeReady = ready, CapReady = ready, AntiShip = asm, RadiusNm = radius, ReadyUpMinutes = 30 };

    private static WeaponPicture Asm() => new WeaponPicture { Ammo = "asm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 60, SpeedKn = 540, Rounds = 2, Full = 2 };

    private static DeckPicture Carrier(string nation, int jammers, double jammerRadius = 600)
    {
        var deck = new DeckPicture { Tag = "cv", Name = "cv", Nation = nation, Kind = DeckKind.Carrier, Position = Here, Planned = true };
        var a6 = new AboardPicture { Type = "usn_a-6e", Count = 10 };
        a6.Loadouts.Add(Lo("AntiShip", AirRole.AntiShip, 10, Asm()));
        deck.Aboard.Add(a6);
        if (jammers > 0)
        {
            var ea6 = new AboardPicture { Type = "usn_ea-6b", Count = jammers, Jammer = true };
            ea6.Roles.AddRange(new[] { "EW", "ESM", "SEAD" });
            ea6.Loadouts.Add(Lo("EW", AirRole.Support, jammers, radius: jammerRadius));
            deck.Aboard.Add(ea6);
        }
        return deck;
    }

    private static ContactPicture Cruiser(double nm = 150) =>
        new ContactPicture
        {
            Key = "cg", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, nm), Classified = true, Identified = true, Rating = new AutoResolve.Rating(5, 6, 3, 0),
            Role = ContactRole.Combatant, Name = "cg", ReachNm = 65, AawReachNm = 40,
        };

    private static BattlePicture StrikePicture(double minutes, DeckPicture deck, params ContactPicture[] contacts)
    {
        var p = new BattlePicture { SideId = "blue", Minutes = minutes };
        p.Decks.Add(deck);
        p.Contacts.AddRange(contacts);
        return p;
    }

    // (Several EA-6Bs went against one lone destroyer with no real air defence; now only against SAMs) None against a target identified with no SAM
    // reaching 15 nm, said in the strike's reason; the doctrine's number from 15 nm up, and against a target not identified (the side can't tell what it holds).
    public static void JammersGoOnlyAgainstSams()
    {
        StrikeOrder Strike(double samNm, bool identified)
        {
            ContactPicture target = Cruiser();
            target.AawReachNm = samNm;
            target.Identified = identified;
            return AirCommander.Plan(StrikePicture(10, Carrier("US", 3), target), new CommanderMemory()).OfType<StrikeOrder>().SingleOrDefault();
        }
        StrikeOrder weak = Strike(10, true);
        Assert.True(weak != null && weak.Jammers.Count == 0 && weak.Reason.Contains("no SAM reaching"), $"none against a short-ranged target ({weak?.Describe()})");
        StrikeOrder armed = Strike(15, true);
        Assert.True(armed != null && armed.Jammers.Sum(j => j.Count) == 2, $"from 15 nm up ({armed?.Describe()})");
        StrikeOrder unknown = Strike(0, false);
        Assert.True(unknown != null && unknown.Jammers.Sum(j => j.Count) == 2, $"a target not identified ({unknown?.Describe()})");

        // (What covers it counts, not its own SAM alone: a carrier with short-ranged SAMs and a cruiser beside her takes them; with a weak escort, none; with an
        // escort not identified, the side can't tell. A field with no SAM site seen is an unknown (FieldStrikes), not a field with none.)
        int With(ContactPicture target, params ContactPicture[] others)
        {
            var picture = StrikePicture(10, Carrier("US", 3), others.Prepend(target).ToArray());
            var (launches, _) = ElectronicWarfare.JammersFor(picture, Doctrine.UsNavy, picture.Decks, new[] { "cv" }, target, out JamMemory _);
            return launches.Sum(j => j.Count);
        }
        ContactPicture Ship(string key, double sam, double offNm, bool identified = true)
        {
            ContactPicture ship = Cruiser();
            ship.Key = key;
            ship.Name = key;
            ship.AawReachNm = sam;
            ship.Identified = identified;
            ship.Position = GeoPoint.Offset(ship.Position, 0, offNm);
            return ship;
        }
        Assert.True(With(Ship("cv", 10, 0), Ship("cg", 40, 5)) == 2, "a carrier with a cruiser beside her");
        Assert.True(With(Ship("cv", 10, 0), Ship("ff", 10, 5)) == 0, "a carrier with a weak escort");
        Assert.True(With(Ship("cv", 10, 0), Ship("x", 0, 5, identified: false)) == 2, "an escort not identified");
        Assert.True(With(Ship("cv", 10, 0), Ship("cg", 40, 300)) == 0, "a cruiser far off covers nothing");
        ContactPicture field = Ship("field", 0, 0);
        field.Kind = TrackKind.Land;
        Assert.True(With(field) == 2, "a field with no SAM site seen");
    }

    // (The plan: "stand-off jamming in strike packages (EA-6B ...): planned by C as part of the package, held for, flying a jamming orbit
    // ahead of / beside the raid toward the target's known radars, jamming on at the right time, home with the strike; drawn from F's deck
    // plan (one owner)")
    public static void JammersArePlannedHeldAndFlownWithTheStrike()
    {
        // The US Navy: two EA-6Bs of three with the strike, 50 nm off the cruiser (its SAMs 40 + 10, above the doctrine's 40), held 15 min;
        // taken off the deck's counts (one owner).
        var memory = new CommanderMemory();
        DeckPicture deck = Carrier("US", 3);
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(StrikePicture(10, deck, Cruiser()), memory);
        StrikeOrder strike = orders.OfType<StrikeOrder>().SingleOrDefault();
        JamMemory jam = strike == null ? null : memory.Air.Strikes[strike.Number].Jam;
        Assert.True(strike != null && strike.Jammers.Sum(j => j.Count) == 2 && strike.Jammers.All(j => j.Type == "usn_ea-6b" && j.Loadout == "EW") && strike.JamHoldMinutes == 15
                    && jam != null && Math.Abs(jam.StandOffNm - 50) < 1e-6 && deck.Aboard.Single(a => a.Type == "usn_ea-6b").Count == 1 && strike.Types.Single() == "usn_a-6e"
                    && strike.Reason.Contains("jamming (US Navy)"),
                    $"two EA-6Bs planned with it, 50 nm out, off the deck's counts ({Said(orders)})");
        // The PLAN and the JMSDF fly none (no stand-off jamming); a deck without EW aircraft: none, nothing said.
        StrikeOrder plan = AirCommander.Plan(StrikePicture(10, Carrier("China", 3), Cruiser()), new CommanderMemory()).OfType<StrikeOrder>().SingleOrDefault();
        StrikeOrder bare = AirCommander.Plan(StrikePicture(10, Carrier("US", 0), Cruiser()), new CommanderMemory()).OfType<StrikeOrder>().SingleOrDefault();
        Assert.True(plan != null && plan.Jammers.Count == 0 && bare != null && bare.Jammers.Count == 0 && !bare.Reason.Contains("jamming"),
                    $"no jammers by doctrine or equipment ({plan?.Describe()} || {bare?.Describe()})");
        // Jammers too short-legged for the orbit: none, said.
        StrikeOrder far = AirCommander.Plan(StrikePicture(10, Carrier("US", 3, jammerRadius: 100), Cruiser()), new CommanderMemory()).OfType<StrikeOrder>().SingleOrDefault();
        Assert.True(far != null && far.Jammers.Count == 0 && far.Reason.Contains("no EW aircraft aboard reaches"), $"out of reach: told ({far?.Describe()})");

        // Its hold on deck counted with its ready-up: not called back 60 min on with no launch (30 to ready, 15 held, 15 idle).
        StrikeMemory made = memory.Air.Strikes[strike.Number];
        BattlePicture Look(double minutes, StrikePhase phase, bool jammersUp = true, double leaderNm = 62)
        {
            BattlePicture p = StrikePicture(minutes, Carrier("US", 1), Cruiser());
            p.Strikes.Add(new StrikePicture
            {
                Number = strike.Number, TargetKey = "cg", Phase = phase, Aircraft = phase == StrikePhase.Preparing ? 0 : 6, Missiles = 12,
                Leader = GeoPoint.Offset(Cruiser().Position, 270, leaderNm), LeaderSpeedKn = 420, LaunchNm = 60, Weapon = Asm(),
            });
            if (jammersUp)
                foreach (string key in new[] { "j1", "j2" })
                    p.Aircraft.Add(new AircraftPicture { Key = key, Type = "usn_ea-6b", Mission = AirMission.Jammer, Strike = strike.Number, Position = jam == null ? Here : GeoPoint.Offset(Here, 90, 15), Jammer = true });
            return p;
        }
        IReadOnlyList<CommandOrder> held = AirCommander.Plan(Look(10 + 60, StrikePhase.Preparing, jammersUp: false), memory);
        Assert.True(!held.OfType<StrikeAbortOrder>().Any() && !made.Aborted, $"held for its jammers, not called back ({Said(held)})");
        made.ProgressAt = 10 + 60;

        // Preparing: at their hold (no order); on its way: to their orbits either side of its axis (300 and 240 from the cruiser), not
        // jamming yet; five minutes before its weapons arrive: jamming at the side's own track of the cruiser; not again; home with it.
        IReadOnlyList<CommandOrder> preparing = AirCommander.Plan(Look(71, StrikePhase.Preparing), memory);
        IReadOnlyList<CommandOrder> transit = AirCommander.Plan(Look(72, StrikePhase.Transit, leaderNm: 120), memory);
        JamOrder station = transit.OfType<JamOrder>().SingleOrDefault(o => o.Step == JamStep.Station);
        GeoPoint cg = Cruiser().Position;
        Assert.True(!preparing.OfType<JamOrder>().Any() && station != null && station.Keys.Count == 2
                    && station.Stations.Values.All(s => Math.Abs(GeoPoint.DistanceNm(cg, s) - 50) < 0.5)
                    && station.Stations.Values.Any(s => Math.Abs(GeoPoint.BearingDeg(cg, s) - 300) < 1) && station.Stations.Values.Any(s => Math.Abs(GeoPoint.BearingDeg(cg, s) - 240) < 1)
                    && !transit.OfType<JamOrder>().Any(o => o.Step == JamStep.On),
                    $"to their orbits, not yet jamming (the raid 8.6 min from its launch point) ({Said(transit)})");
        IReadOnlyList<CommandOrder> due = AirCommander.Plan(Look(76, StrikePhase.Transit, leaderNm: 90), memory);
        JamOrder on = due.OfType<JamOrder>().SingleOrDefault(o => o.Step == JamStep.On);
        Assert.True(on != null && on.Keys.Count == 2 && GeoPoint.DistanceNm(on.Aim, cg) < 0.01 && !on.Quiet && on.Reason.Contains("launch point") && !due.OfType<JamOrder>().Any(o => o.Step == JamStep.Station),
                    $"jamming at the side's track {Doctrine.UsNavy.JamLeadMinutes:0} min before its launch point ({Said(due)})");
        IReadOnlyList<CommandOrder> again = AirCommander.Plan(Look(77, StrikePhase.Transit, leaderNm: 88), memory);
        IReadOnlyList<CommandOrder> after = AirCommander.Plan(Look(85, StrikePhase.Retreating), memory);
        Assert.True(!again.OfType<JamOrder>().Any() && after.OfType<JamOrder>().Any(o => o.Step == JamStep.Home && o.Keys.Count == 2),
                    $"not again; home with the strike ({Said(again)} || {Said(after)})");

        // With its SEAD fired (package J's shot), jamming at once, whatever the time.
        var seadMemory = new CommanderMemory();
        StrikeOrder seadStrike = AirCommander.Plan(StrikePicture(10, Carrier("US", 3), Cruiser()), seadMemory).OfType<StrikeOrder>().Single();
        seadMemory.Air.Strikes[seadStrike.Number].Sead.Add(new SeadMemory { EmitterKey = "cg", Count = 2, Fired = true, FiredAt = 30 });
        BattlePicture early = Look(30, StrikePhase.Transit, leaderNm: 150);
        early.Strikes[0].Number = seadStrike.Number;
        foreach (AircraftPicture a in early.Aircraft)
            a.Strike = seadStrike.Number;
        Assert.True(AirCommander.Plan(early, seadMemory).OfType<JamOrder>().Any(o => o.Step == JamStep.On && o.Reason.Contains("SEAD")), "jamming as its SEAD fires");

        // (The EW role alone is no jammer: the KA-3B (EW by role, a tanker with no offensive ECM) isn't one, the EA-6B is.)
        Func<string, string[]> was = FixedCatalog.ExtraRoles;
        try
        {
            FixedCatalog.ExtraRoles = unit => unit.Contains("ka-3b") || unit.Contains("ea-6b") ? new[] { "EW", "ESM" } : new string[0];
            var read = new AirPictures.DeckRead { Tag = "cv", Name = "cv", Nation = "US", Kind = DeckKind.Carrier, Position = Here };
            foreach (string type in new[] { "usn_ka-3b", "usn_ea-6b" })
            {
                var a = new AirPictures.AboardRead { Type = type, Count = 2 };
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = "EW", Ready = 2, StrikeReady = 2, CapReady = 2 });
                read.Aboard.Add(a);
            }
            DeckPicture picture = AirPictures.Deck(new FixedCatalog(), read);
            Assert.True(!picture.Aboard.Single(a => a.Type == "usn_ka-3b").Jammer && picture.Aboard.Single(a => a.Type == "usn_ea-6b").Jammer, "only an EW type with an offensive jammer");
        }
        finally
        {
            FixedCatalog.ExtraRoles = was;
        }
    }

    // (The plan: "when the side's ships/aircraft are jammed (read from the game: jam strobes), treat a strobe as a raid warning, build a
    // bearing-only contact along the strobe (no truth: only the bearing the side sees), and close for burn-through only if doctrine and
    // odds allow")
    public static void StrobesAreARaidWarningAndBearingOnlyTracks()
    {
        GeoPoint jammer = GeoPoint.Offset(Here, 45, 80);
        GeoPoint dd = GeoPoint.Offset(Here, 135, 30);
        BattlePicture Picture(double minutes, bool two, int capUp, string nation = "US")
        {
            var p = new BattlePicture { SideId = "blue", Minutes = minutes };
            var deck = new DeckPicture { Tag = "cv", Name = "cv", Nation = nation, Kind = DeckKind.Carrier, Position = Here, Planned = true };
            var f14 = new AboardPicture { Type = "usn_f-14a", Count = 8, Fighter = true };
            f14.Loadouts.Add(new LoadoutPicture { Name = "AirToAir", Role = AirRole.AirSuperiority, AirToAir = 6, Ready = 8, CapReady = 8, RadiusNm = 400 });
            deck.Aboard.Add(f14);
            p.Decks.Add(deck);
            p.Groups.Add(Group(1, nation, Unit("cv", Here), Unit("dd", dd)));
            p.Strobes.Add(new JamStrobe { Tag = "cv", From = Here, BearingDeg = GeoPoint.BearingDeg(Here, jammer), Minutes = 10 });
            if (two)
                p.Strobes.Add(new JamStrobe { Tag = "dd", From = dd, BearingDeg = GeoPoint.BearingDeg(dd, jammer), Minutes = 10 });
            for (int i = 0; i < capUp; i++)
                p.Aircraft.Add(new AircraftPicture { Key = $"cap{i}", Type = "usn_f-14a", Mission = AirMission.Cap, Fighter = true, Position = Here });
            return p;
        }
        // Two strobes from places 30 nm apart (across the line): a cross-fix at the jammer's place; one alone: a line, its jammer taken 60 nm down it (the
        // doctrine's), not where it truly is (80 nm); strobes four minutes old: nothing.
        List<JamTrack> fixedTracks = ElectronicWarfare.Tracks(Picture(10, true, 0), Doctrine.UsNavy);
        List<JamTrack> line = ElectronicWarfare.Tracks(Picture(10, false, 0), Doctrine.UsNavy);
        List<JamTrack> old = ElectronicWarfare.Tracks(Picture(14, true, 0), Doctrine.UsNavy);
        // (Each bearing measured with its equipment's error (a ship's ESM 1.5 deg at most): the fix within a few miles.)
        Assert.True(fixedTracks.Count == 1 && fixedTracks[0].Fixed && GeoPoint.DistanceNm(fixedTracks[0].Position, jammer) < 8 && fixedTracks[0].Strobes == 2
                    && line.Count == 1 && !line[0].Fixed && Math.Abs(GeoPoint.DistanceNm(Here, line[0].Position) - 60) < 0.1
                    && Math.Abs(line[0].BearingDeg - 45) <= ElectronicWarfare.StrobeErrorShipDeg + 0.5 && old.Count == 0,
                    $"a cross-fix, a line at the doctrine's range, nothing stale ({fixedTracks.Count}, {GeoPoint.DistanceNm(fixedTracks.FirstOrDefault()?.Position ?? Here, jammer):0.0}, {line.FirstOrDefault()?.BearingDeg:0.0}, {old.Count})");
        // ((Ghost fixes) Two jammers, two ships each hearing both: four crossings, two of them ghosts: lines only; a third
        // ship hearing both confirms the two true fixes.)
        GeoPoint second = GeoPoint.Offset(Here, 100, 70), ff = GeoPoint.Offset(Here, 0, 40);
        BattlePicture Two(bool third)
        {
            var p = new BattlePicture { SideId = "blue", Minutes = 10 };
            p.Groups.Add(Group(1, "US", Unit("cv", Here), Unit("dd", dd), Unit("ff", ff)));
            foreach (var (tag, at) in third ? new[] { ("cv", Here), ("dd", dd), ("ff", ff) } : new[] { ("cv", Here), ("dd", dd) })
                foreach (GeoPoint j in new[] { jammer, second })
                    p.Strobes.Add(new JamStrobe { Tag = tag, From = at, BearingDeg = GeoPoint.BearingDeg(at, j), Minutes = 10 });
            return p;
        }
        List<JamTrack> ambiguous = ElectronicWarfare.Tracks(Two(false), Doctrine.UsNavy), confirmed = ElectronicWarfare.Tracks(Two(true), Doctrine.UsNavy);
        Assert.True(ambiguous.Count == 4 && ambiguous.All(t => !t.Fixed)
                    && confirmed.Count(t => t.Fixed) == 2 && confirmed.Where(t => t.Fixed).All(t => Math.Min(GeoPoint.DistanceNm(t.Position, jammer), GeoPoint.DistanceNm(t.Position, second)) < 8),
                    $"no ghost fixes; a third bearing confirms ({string.Join(", ", ambiguous.Select(t => $"{t.BearingDeg:000}{(t.Fixed ? "F" : "")}"))} || {string.Join(", ", confirmed.Select(t => $"{t.BearingDeg:000}{(t.Fixed ? $"F {GeoPoint.DistanceNm(t.Position, jammer):0}/{GeoPoint.DistanceNm(t.Position, second):0}" : "")}"))})");
        // (A scout jammed far from the fleet is no raid warning; a ship's strobe is.)
        var far = new BattlePicture { SideId = "blue", Minutes = 10 };
        far.Groups.Add(Group(1, "US", Unit("cv", Here)));
        far.Strobes.Add(new JamStrobe { Tag = "air:1", Airborne = true, From = GeoPoint.Offset(Here, 0, 300), BearingDeg = 0, Minutes = 10 });
        Assert.True(ElectronicWarfare.Warning(far, Doctrine.UsNavy) == null && ElectronicWarfare.Warning(Picture(10, false, 0), Doctrine.UsNavy) != null,
                    "an aircraft's strobe 300 nm out (beyond the US Navy's 220 nm intercept ring): no raid warning");
        // A raid warning: the deck plan's raid level, with no air contact held.
        var (level, raiders, why) = DeckCommander.Level(Picture(10, false, 0), Doctrine.UsNavy);
        Assert.True(level == AirThreat.Raid && raiders.Count == 0 && why.Contains("jammed"), $"a strobe is a raid warning ({level}: {why})");
        // Burn-through: the CAP out along the strobe with two fighters up (0.8 of the 60 nm); none up: the axis only, held close; the
        // JMSDF holds it close whatever it has up.
        var (b1, r1, w1) = AirCommander.CapOf(Picture(10, false, 2), Doctrine.UsNavy, Picture(10, false, 2).Decks[0]);
        var (b2, r2, w2) = AirCommander.CapOf(Picture(10, false, 0), Doctrine.UsNavy, Picture(10, false, 0).Decks[0]);
        var (b3, r3, w3) = AirCommander.CapOf(Picture(10, false, 4, "Japan"), Doctrine.Japanese, Picture(10, false, 4, "Japan").Decks[0]);
        Assert.True(b1 is double x1 && Math.Abs(x1 - 45) < 2 && r1 > AirCommander.NoThreatCapNm && w1.Contains("burn through")
                    && b2 is double x2 && Math.Abs(x2 - 45) < 2 && r2 <= AirCommander.NoThreatCapNm + 1e-9 && w2.Contains("held close")
                    && b3 is double x3 && Math.Abs(x3 - 45) < 2 && r3 <= AirCommander.NoThreatCapNm + 1e-9 && w3.Contains("no burn-through"),
                    $"burn-through by doctrine and fighters up ({b1:0} {r1:0} {w1} || {b2:0} {r2:0} {w2} || {b3:0} {r3:0} {w3})");
        // Its group, silent while it knows of nothing (the Soviet doctrine), radiates once jammed.
        BattlePicture quiet = Picture(10, false, 0, "Soviet");
        quiet.Strobes.Clear();
        var memory = new CommanderMemory();
        Emcon? before = BattleCommander.Plan(quiet, null, memory).OfType<EmconOrder>().Select(o => (Emcon?)o.Mode).FirstOrDefault();
        BattlePicture jammed = Picture(11, false, 0, "Soviet");
        jammed.Strobes[0].Minutes = 11;
        EmconOrder radiate = BattleCommander.Plan(jammed, null, memory).OfType<EmconOrder>().SingleOrDefault();
        Assert.True(before == Emcon.Silent && radiate?.Mode == Emcon.Radiate && radiate.Reason.Contains("jammed"), $"silent, then jammed: every radar on ({before} || {radiate?.Describe()})");
    }

    // (The plan: "surface groups and subs may plan salvos on ESM-only tracks of radiating enemy ships (datum shots from the ESM fix; the
    // seeker searches), keeping their own radars off until launch (doctrine), integrated with B's salvo planner (ESM track quality =
    // stale-like datum share by doctrine)")
    public static void EsmOnlyTracksAreDatumSalvosWithRadarsOff()
    {
        ContactPicture heard = new ContactPicture
        {
            Key = "ddg", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, 40), Classified = true, Identified = true, Rating = new AutoResolve.Rating(4, 6, 3, 0),
            Role = ContactRole.Combatant, Name = "ddg", ReachNm = 65, Emitting = true, EsmOnly = true, CourseDeg = 270, SpeedKn = 0,
        };
        Assert.True(Math.Abs(SalvoPlanner.Quality(Doctrine.Soviet, heard) - 0.75) < 1e-9 && Math.Abs(SalvoPlanner.Quality(Doctrine.UsNavy, heard) - 0.5) < 1e-9
                    && SalvoPlanner.Quality(Doctrine.Chinese, heard) == 0, "ESM alone: the doctrine's share (the PLAN none)");
        UnitPicture Shooter(string tag)
        {
            UnitPicture u = Unit(tag, Here);
            u.Weapons.Add(new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 65, Rounds = 16, Full = 16, SpeedKn = 540, Launchers = 4, CycleSeconds = 3, DelaySeconds = 10 });
            return u;
        }
        BattlePicture Picture(string nation)
        {
            var p = new BattlePicture { SideId = "red", Minutes = 10 };
            GroupPicture g = Group(1, nation, Shooter("a"), Shooter("b"));
            g.Intent = BattleIntent.Attack;
            p.Groups.Add(g);
            p.Contacts.Add(heard);
            return p;
        }
        var memory = new CommanderMemory();
        SalvoOrder salvo = SalvoPlanner.Plan(Picture("Generic"), memory, Doctrine.Generic).OfType<SalvoOrder>().SingleOrDefault();
        SalvoOrder plan = SalvoPlanner.Plan(Picture("China"), new CommanderMemory(), Doctrine.Chinese).OfType<SalvoOrder>().SingleOrDefault();
        Assert.True(salvo != null && salvo.Esm && salvo.Datum && salvo.Reason.Contains("held by ESM alone") && plan == null,
                    $"a datum salvo at the ESM fix; none for the PLAN ({salvo?.Describe()} || {plan?.Describe()})");
        // Its shooters' radars off until they have fired, then as chosen.
        GroupPicture group = Picture("Generic").Groups[0];
        var (mode, why) = ElectronicWarfare.GroupEmcon(Picture("Generic"), Doctrine.Generic, group, memory, Emcon.Radiate, "radiates to attack", hiding: false);
        // (Never blind to a raid: enemy air within its intercept range, or package A's air search: the air search on.)
        BattlePicture raided = Picture("Generic");
        raided.AirTracks.Add(Air("raid", GeoPoint.Offset(Here, 0, 40)));
        var (withRaid, raidWhy) = ElectronicWarfare.GroupEmcon(raided, Doctrine.Generic, group, memory, Emcon.Radiate, "radiates to attack", hiding: false);
        var (leaving, _) = ElectronicWarfare.GroupEmcon(Picture("Generic"), Doctrine.Generic, group, memory, Emcon.AirSearch, "air search on", hiding: false);
        Assert.True(withRaid == Emcon.AirSearch && raidWhy.Contains("air contact") && leaving == Emcon.AirSearch, $"its air search kept on ({withRaid}: {raidWhy} || {leaving})");
        foreach (string tag in new[] { "a", "b" })
            memory.Launched("ddg", tag);
        var (after, _) = ElectronicWarfare.GroupEmcon(Picture("Generic"), Doctrine.Generic, group, memory, Emcon.Radiate, "radiates to attack", hiding: false);
        Assert.True(mode == Emcon.Silent && why.Contains("radar-off attack") && after == Emcon.Radiate, $"radars off till fired ({mode}: {why} || {after})");
    }

    // (The plan: "switch ships' jammers on by doctrine when a raid/missiles are inbound (side's knowledge) or as part of E's deception (the
    // radiating picket may also jam), off otherwise (jamming gives away position)")
    public static void ShipsJamARaidOrAMissileAndThePicketJamsForItsCarrier()
    {
        var memory = new CommanderMemory();
        var groupMemory = new GroupMemory();
        GroupPicture group = Group(1, "US", Unit("cv", Here), Unit("dd", GeoPoint.Offset(Here, 0, 3), jammer: true));
        List<ShipJamOrder> Look(double minutes, Emcon emcon, string picket, params ContactPicture[] air)
        {
            var p = new BattlePicture { SideId = "blue", Minutes = minutes };
            p.Groups.Add(group);
            p.AirTracks.AddRange(air);
            var o = new List<CommandOrder>();
            ElectronicWarfare.ShipJams(p, Doctrine.UsNavy, group, groupMemory, memory, emcon, picket, o);
            return o.OfType<ShipJamOrder>().ToList();
        }
        GeoPoint raid = GeoPoint.Offset(Here, 90, 40);
        List<ShipJamOrder> on = Look(10, Emcon.Free, null, Air("r", raid));
        List<ShipJamOrder> same = Look(11, Emcon.Free, null, Air("r", GeoPoint.Offset(raid, 270, 2)));
        List<ShipJamOrder> turned = Look(12, Emcon.Free, null, Air("r", GeoPoint.Offset(Here, 110, 30)));
        List<ShipJamOrder> gone1 = Look(13, Emcon.Free, null);
        List<ShipJamOrder> gone2 = Look(14, Emcon.Free, null);
        Assert.True(on.Count == 1 && on[0].On && on[0].Tag == "dd" && !on[0].Quiet && GeoPoint.DistanceNm(on[0].Aim, raid) < 0.01 && same.Count == 0
                    && turned.Count == 1 && turned[0].On && turned[0].Quiet && gone1.Count == 0 && gone2.Count == 1 && !gone2[0].On,
                    $"on a raid within 60 nm, re-aimed quietly, off two minutes after ({string.Join(" | ", on.Concat(same).Concat(turned).Concat(gone1).Concat(gone2).Select(o => o.Describe()))})");
        // A missile seen coming at the group: on; a silent group: never; a raid beyond 60 nm: no.
        group.Units[0].InboundAt = GeoPoint.Offset(Here, 200, 15);
        List<ShipJamOrder> missile = Look(20, Emcon.Radiate, null);
        group.Units[0].InboundAt = null;
        List<ShipJamOrder> silent = Look(21, Emcon.Silent, null, Air("r", raid));
        List<ShipJamOrder> far = Look(30, Emcon.Free, null, Air("r", GeoPoint.Offset(Here, 90, 100)));
        Assert.True(missile.Count == 1 && missile[0].On && missile[0].Reason.Contains("missile") && silent.Count == 1 && !silent[0].On && silent[0].Reason.Contains("silent") && far.Count == 0,
                    $"a missile: on; silent: off; far: nothing ({string.Join(" | ", missile.Concat(silent).Concat(far).Select(o => o.Describe()))})");
        // The decoy picket (the US Navy's DecoyJams): toward the threat with enemy air within 120 nm, its carrier silent, the picket not.
        groupMemory.DecoyTag = "dd";
        groupMemory.DecoyBearingDeg = 90;
        List<ShipJamOrder> decoy = Look(40, Emcon.Silent, "dd", Air("r", GeoPoint.Offset(Here, 90, 100)));
        Assert.True(decoy.Count == 1 && decoy[0].On && decoy[0].Reason.Contains("decoy") && Math.Abs(GeoPoint.BearingDeg(group.Units[1].Position, decoy[0].Aim) - 90) < 1,
                    $"the picket jams toward the threat ({string.Join(" | ", decoy.Select(o => o.Describe()))})");
        // (A lone helicopter or a slow unknown is no reason to jam (and give the ship away); two of them are a
        // raid.)
        var heloMemory = new CommanderMemory();
        var heloGroup = Group(2, "US", Unit("ff", Here, jammer: true));
        List<ShipJamOrder> Helos(params ContactPicture[] air)
        {
            var p = new BattlePicture { SideId = "blue", Minutes = 50 };
            p.Groups.Add(heloGroup);
            p.AirTracks.AddRange(air);
            var o = new List<CommandOrder>();
            ElectronicWarfare.ShipJams(p, Doctrine.UsNavy, heloGroup, new GroupMemory(), heloMemory, Emcon.Free, null, o);
            return o.OfType<ShipJamOrder>().ToList();
        }
        List<ShipJamOrder> lone = Helos(Helo("h1", GeoPoint.Offset(Here, 90, 20)));
        List<ShipJamOrder> slow = Helos(Air("s1", GeoPoint.Offset(Here, 90, 20), speed: 120));
        List<ShipJamOrder> pair = Helos(Helo("h1", GeoPoint.Offset(Here, 90, 20)), Helo("h2", GeoPoint.Offset(Here, 95, 22)));
        Assert.True(lone.Count == 0 && slow.Count == 0 && pair.Count == 1 && pair[0].On && pair[0].Reason.Contains("a raid of 2"),
                    $"no jamming for a lone helicopter or a slow unknown; a pair is a raid ({string.Join(" | ", lone.Concat(slow).Concat(pair).Select(o => o.Describe()))})");
        // The PLAN's ships don't jam; a jammer left on out of every group is switched off.
        var plan = new List<CommandOrder>();
        var p2 = new BattlePicture { SideId = "red", Minutes = 1 };
        p2.Groups.Add(group);
        p2.AirTracks.Add(Air("r", raid));
        ElectronicWarfare.ShipJams(p2, Doctrine.Chinese, group, new GroupMemory(), new CommanderMemory(), Emcon.Free, null, plan);
        var left = new CommanderMemory();
        left.ShipJams["gone"] = new ShipJamMemory { On = true, Aim = raid };
        var gone = new List<CommandOrder>();
        ElectronicWarfare.ShipJamsGone(p2, left, gone);
        Assert.True(plan.Count == 0 && gone.OfType<ShipJamOrder>().Single().On == false, $"the PLAN doesn't jam; a stray jammer off ({Said(plan)} || {Said(gone)})");
    }
}
