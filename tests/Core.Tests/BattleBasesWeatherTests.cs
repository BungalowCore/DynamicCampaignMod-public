using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using AirMission = DynamicCampaignMod.Core.BattleAI.AirMission;

// (0.25, Battle AI overhaul, package J: strikes on bases, our own SEAD, weather and night, the debrief's enemy intentions)
// On built pictures: the other side's fields struck by doctrine and by what the side knows (the VMF after the
// carrier when a field threatens, the US Navy's alpha strikes when no ship can be struck, the PLAN rarely), sized to the field's known air
// defence; anti-radiation shooters only against radars heard live, from outside their SAMs, drawn from what the strike leaves, their shot
// timed to arrive ahead of the strike's weapons and held when the radar falls silent; the sea state stopping helicopters' dips and missile
// boats' dashes and shortening hunts; submarines and missile boats waiting for darkness; poor visibility sending more searches; and the
// intentions summary from a sample decision log. (The levers: in-game checks. The classic mission: BattleAiTests, unchanged.)
internal static class BattleBasesWeatherTests
{
    private static readonly FixedCatalog Catalog = new FixedCatalog();
    private static readonly GeoPoint Here = AiInBattleTests.FarOut;

    private static WeaponPicture Asm() => new WeaponPicture { Ammo = "asm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 60, SpeedKn = 540, Rounds = 2, Full = 2 };
    private static WeaponPicture Arm(string ammo = "harm", double range = 80, double speed = 2100) =>
        new WeaponPicture { Ammo = ammo, Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = range, SpeedKn = speed, Rounds = 2, Full = 2 };

    private static LoadoutPicture Lo(string name, AirRole role, int ready, WeaponPicture asm = null, WeaponPicture arm = null, int landBombs = 0, double radius = 600) =>
        new LoadoutPicture
        {
            Name = name, Role = role, Ready = ready, StrikeReady = ready, CapReady = ready, AntiShip = asm, Arm = arm, LandBombs = landBombs, Bombs = landBombs,
            RadiusNm = radius, ReadyUpMinutes = 30,
        };

    private static AboardPicture Type(string type, int count, params LoadoutPicture[] loadouts)
    {
        var a = new AboardPicture { Type = type, Count = count };
        a.Loadouts.AddRange(loadouts);
        return a;
    }

    // Strike aircraft: anti-ship missiles and bombs for targets ashore, 12 of them.
    private static AboardPicture Bombers(string type = "wp_tu-22m", int n = 12) =>
        Type(type, n, Lo("AntiShip", AirRole.AntiShip, n, asm: Asm()), Lo("Strike", AirRole.Strike, n, landBombs: 12));

    private static DeckPicture Deck(string tag, string nation, DeckKind kind, params AboardPicture[] aboard)
    {
        var deck = new DeckPicture { Tag = tag, Name = tag, Nation = nation, Kind = kind, Position = Here, Planned = true };
        deck.Aboard.AddRange(aboard);
        return deck;
    }

    private static ContactPicture Ship(string key, double nm, int aaw, ContactRole role = ContactRole.Combatant, double bearing = 90, double samNm = 25, bool emitting = false) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = true, Rating = new AutoResolve.Rating(aaw, 6, 3, 0),
            Role = role, Name = key, ReachNm = 65, AawReachNm = samNm, Emitting = emitting,
        };

    // One of the other side's fields `nm` off on `bearing`: its intel's aircraft seen on it (-1: never looked), that many hours ago.
    private static BasePicture Field(string key, double nm, double bearing = 0, int seen = -1, double hoursAgo = 5) =>
        new BasePicture
        {
            BaseId = key, Name = key, AircraftSeen = seen, SeenHoursAgo = hoursAgo,
            Track = new ContactPicture { Key = key, Kind = TrackKind.Land, Position = GeoPoint.Offset(Here, bearing, nm), Classified = true, Identified = true, Name = key },
        };

    private static ContactPicture Sam(string key, GeoPoint at, bool identified = true, bool emitting = true, double reach = 25, double aaw = 5) =>
        new ContactPicture
        {
            Key = key, Kind = TrackKind.Land, Position = at, Classified = true, Identified = identified, Emitting = emitting, Name = key,
            AawReachNm = identified || emitting ? reach : 0, Aaw = identified || emitting ? aaw : 0,
        };

    private static ContactPicture Striker(string key, GeoPoint at) =>
        new ContactPicture { Key = key, Kind = TrackKind.Air, Position = at, Classified = true, Identified = true, AirStriker = true, Name = key };

    private static BattlePicture Picture(double minutes, IEnumerable<DeckPicture> decks, IEnumerable<BasePicture> fields, params ContactPicture[] contacts)
    {
        var picture = new BattlePicture { SideId = "red", Minutes = minutes };
        picture.Decks.AddRange(decks);
        picture.Bases.AddRange(fields);
        picture.Contacts.AddRange(contacts.Where(c => c.Kind == TrackKind.Surface || c.Kind == TrackKind.Submarine));
        picture.AirTracks.AddRange(contacts.Where(c => c.Kind == TrackKind.Air));
        picture.LandTracks.AddRange(contacts.Where(c => c.Kind == TrackKind.Land));
        return picture;
    }

    private static string Said(IEnumerable<CommandOrder> orders) => string.Join(" | ", orders.Select(o => o.Describe()));

    private static StrikeOrder StrikeOf(IEnumerable<CommandOrder> orders) => orders.OfType<StrikeOrder>().SingleOrDefault();

    // (The data: the game's ARMs, GuidanceType AntiRadiationHoming) A loadout with HARMs is a SEAD weapon, never an anti-ship one; bombs for
    // targets ashore are counted as such.
    public static void AntiRadiationLoadoutsAreSeadWeapons()
    {
        Func<string, LoadoutSpec[]> was = FixedCatalog.ExtraLoadouts;
        try
        {
            FixedCatalog.ExtraLoadouts = unit => unit.Contains("fa-18")
                ? new[]
                {
                    new LoadoutSpec { Name = "SEAD", ReadyUpMinutes = 30, Weapons = { ["harm"] = 2, ["aam"] = 2 }, FuelKg = 5000 },
                    new LoadoutSpec { Name = "Strike", ReadyUpMinutes = 30, Weapons = { ["bomb"] = 8 }, FuelKg = 5000 },
                    new LoadoutSpec { Name = "LandAttack", ReadyUpMinutes = 30, Weapons = { ["slam"] = 2 }, FuelKg = 5000 },
                    new LoadoutSpec { Name = "LandAttackShore", ReadyUpMinutes = 30, Weapons = { ["shoreasm"] = 2 }, FuelKg = 5000 },
                    new LoadoutSpec { Name = "LandAttackMobile", ReadyUpMinutes = 30, Weapons = { ["tlam"] = 2 }, FuelKg = 5000 },
                }
                : new LoadoutSpec[0];
            var read = new AirPictures.DeckRead { Tag = "cv", Name = "cv", Nation = "US", Kind = DeckKind.Carrier, Position = Here };
            var a = new AirPictures.AboardRead { Type = "usn_fa-18", Count = 4 };
            foreach (LoadoutSpec l in Catalog.Aircraft("usn_fa-18").Loadouts)
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = l.Name, Ready = 4, StrikeReady = 4, CapReady = 4 });
            read.Aboard.Add(a);
            DeckPicture deck = AirPictures.Deck(Catalog, read);
            LoadoutPicture sead = deck.Aboard[0].Loadouts.Single(l => l.Name == "SEAD"), strike = deck.Aboard[0].Loadouts.Single(l => l.Name == "Strike");
            Assert.True(sead.Arm?.Ammo == "harm" && sead.Arm.Rounds == 2 && sead.AntiShip == null && sead.MissilesEach == 0 && sead.Role == AirRole.Sead,
                        "the HARM loadout: its ARM, no anti-ship missile");
            Assert.True(strike.LandBombs == 8 && strike.Bombs == 8 && strike.Arm == null, "bombs for targets ashore");
            // (A field's land-attack missile must strike an installation, and not only near the shore.)
            LoadoutPicture Of(string name) => deck.Aboard[0].Loadouts.Single(l => l.Name == name);
            Assert.True(Of("LandAttack").LandMissile?.Ammo == "slam" && Of("LandAttackShore").LandMissile == null && Of("LandAttackMobile").LandMissile == null,
                        "an installation's missile only, not a shore-only one nor one without the installation capability");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = was;
        }
    }

    // (The plan: "Soviet: anti-airfield raids, priority after carriers when a field threatens the fleet; USN: alpha strikes on fields when no
    // fleet target or to suppress land air; PLAN/Coastal: rarely"; "target info only from the side's own knowledge")
    public static void FieldsAreStruckByDoctrineAndWhatTheSideKnows()
    {
        DeckPicture Regiment() => Deck("field", "Soviet", DeckKind.Airfield, Bombers());
        // The VMF: a quiet field (nothing seen on it, nothing over it): never.
        Assert.True(StrikeOf(AirCommander.Plan(Picture(10, new[] { Regiment() }, new[] { Field("kadena", 150) }), new CommanderMemory())) == null, "Soviet: a quiet field is no target");
        // Strike aircraft its table holds over it: a threat, its raid on the field (bombs, the Strike loadout).
        BasePicture used = Field("kadena", 150);
        IReadOnlyList<CommandOrder> raid = AirCommander.Plan(Picture(10, new[] { Regiment() }, new[] { used }, Striker("a6", GeoPoint.Offset(used.Position, 0, 10))), new CommanderMemory());
        StrikeOrder onField = StrikeOf(raid);
        Assert.True(onField != null && onField.TargetKey == "kadena" && onField.Field && !onField.Missile && onField.Loadout == "Strike" && onField.Reason.Contains("threatens the fleet"),
                    $"Soviet: a threatening field struck with bombs ({Said(raid)})");
        // Its intel's aircraft seen on it: a threat; a carrier at the same range still goes first (4 over 3.5); a destroyer doesn't (2).
        StrikeOrder carrier = StrikeOf(AirCommander.Plan(Picture(10, new[] { Regiment() }, new[] { Field("kadena", 150, seen: 24) }, Ship("cv", 150, 5, ContactRole.Carrier)), new CommanderMemory()));
        StrikeOrder field = StrikeOf(AirCommander.Plan(Picture(10, new[] { Regiment() }, new[] { Field("kadena", 150, seen: 24) }, Ship("dd", 150, 3)), new CommanderMemory()));
        Assert.True(carrier?.TargetKey == "cv" && field?.TargetKey == "kadena", $"the carrier first, then the field before a destroyer ({carrier?.Describe()} || {field?.Describe()})");
        // Seen four days ago: no longer known to threaten.
        Assert.True(StrikeOf(AirCommander.Plan(Picture(10, new[] { Regiment() }, new[] { Field("kadena", 150, seen: 24, hoursAgo: 100) }), new CommanderMemory())) == null,
                    "old intel: not a threat");

        // The US Navy: a field in use beyond its 200 nm threat ring (aircraft seen on it) only when no ship can be struck;
        // an empty one (nothing known in use) never; one held with aircraft over it earlier in the battle known in use.
        DeckPicture Carrier() => Deck("cv", "US", DeckKind.Carrier, Bombers("usn_a-6e"));
        StrikeOrder ship = StrikeOf(AirCommander.Plan(Picture(10, new[] { Carrier() }, new[] { Field("vlad", 250, seen: 12) }, Ship("ddg", 250, 3)), new CommanderMemory()));
        StrikeOrder alpha = StrikeOf(AirCommander.Plan(Picture(10, new[] { Carrier() }, new[] { Field("vlad", 250, seen: 12) }), new CommanderMemory()));
        StrikeOrder empty = StrikeOf(AirCommander.Plan(Picture(10, new[] { Carrier() }, new[] { Field("vlad", 250) }), new CommanderMemory()));
        Assert.True(ship?.TargetKey == "ddg" && alpha?.TargetKey == "vlad" && alpha.Field && alpha.Reason.Contains("in use beyond 200 nm") && empty == null,
                    $"USN: the ship first, the field in use once there is none, never an empty one ({ship?.Describe()} || {alpha?.Describe()} || {empty?.Describe()})");
        var seenOver = new CommanderMemory();
        BasePicture vlad = Field("vlad", 250);
        StrikeOf(AirCommander.Plan(Picture(10, new[] { Carrier() }, new[] { vlad }, Ship("ddg", 250, 3), Striker("su24", GeoPoint.Offset(vlad.Position, 90, 10))), seenOver));
        StrikeOrder remembered = StrikeOf(AirCommander.Plan(Picture(11, new[] { Carrier() }, new[] { Field("vlad", 250) }), seenOver));
        Assert.True(remembered?.TargetKey == "vlad" && remembered.Reason.Contains("earlier in the battle"), $"held in use earlier: struck ({remembered?.Describe()})");

        // The PLAN: a threatening field only once no ship can be struck; a quiet one never.
        DeckPicture Plan() => Deck("field", "China", DeckKind.Airfield, Bombers("wp_h-6"));
        StrikeOrder plan1 = StrikeOf(AirCommander.Plan(Picture(10, new[] { Plan() }, new[] { Field("naha", 100, seen: 30) }, Ship("ff", 250, 3)), new CommanderMemory()));
        StrikeOrder plan2 = StrikeOf(AirCommander.Plan(Picture(10, new[] { Plan() }, new[] { Field("naha", 100, seen: 30) }), new CommanderMemory()));
        StrikeOrder plan3 = StrikeOf(AirCommander.Plan(Picture(10, new[] { Plan() }, new[] { Field("naha", 100) }), new CommanderMemory()));
        Assert.True(plan1?.TargetKey == "ff" && plan2?.TargetKey == "naha" && plan3 == null, $"PLAN: rarely ({plan1?.Describe()} || {plan2?.Describe()} || {plan3?.Describe()})");
    }

    // (The plan: "sized to the field's air defence (SAM sites known)") Generic: no SAM site known, the floor of four; two identified SAM sites
    // (AAW 5 each) within 30 nm: ten a point and two a site, 14; an unidentified land track that radiates nothing counts for nothing. The
    // fighters its intel saw there (a quarter of 12) are reckoned over it.
    public static void AFieldStrikeIsSizedToItsKnownAirDefence()
    {
        DeckPicture Decks() => Deck("field", "Generic", DeckKind.Airfield, Bombers(n: 20));
        // (A strike aircraft over each: in use, a threat; no fighter reckoned.)
        BasePicture f0 = Field("f", 150);
        StrikeOrder bare = StrikeOf(AirCommander.Plan(Picture(10, new[] { Decks() }, new[] { f0 }, Striker("a6", GeoPoint.Offset(f0.Position, 0, 10))), new CommanderMemory()));
        Assert.True(bare?.Field == true && bare.Strikers == FieldStrikes.BaseStrikers && Math.Abs(bare.Defence - FieldStrikes.UnknownDefence) < 1e-9, $"no SAM known: four ({bare?.Describe()})");
        BasePicture f = Field("f", 150);
        GeoPoint near = GeoPoint.Offset(f.Position, 90, 8);
        StrikeOrder defended = StrikeOf(AirCommander.Plan(Picture(10, new[] { Decks() }, new[] { f }, Striker("a6", GeoPoint.Offset(f.Position, 0, 10)), Sam("sa1", near), Sam("sa2", GeoPoint.Offset(f.Position, 270, 8)),
                                                                 Sam("x", GeoPoint.Offset(f.Position, 180, 5), identified: false, emitting: false)), new CommanderMemory()));
        Assert.True(defended?.Strikers == 14 && Math.Abs(defended.Defence - 10) < 1e-9 && f.Sams.Count == 2 && f.Track.AawReachNm > 30,
                    $"two SAM sites: 14 strikers, its SAM ring known ({defended?.Describe()})");
        StrikeOrder fighters = StrikeOf(AirCommander.Plan(Picture(10, new[] { Decks() }, new[] { Field("f", 150, seen: 12) }), new CommanderMemory()));
        Assert.True(fighters?.EnemyFighters == 3, $"a quarter of the 12 seen there reckoned fighters ({fighters?.Describe()})");
    }

    // (The plan: "SEAD: anti-radiation shooters launched ahead of the main strike so their missiles arrive just before it (B's TOT with a lead
    // offset), aimed at the radiating emitters the side holds (live ESM/track only)")
    public static void SeadGoesOnlyAgainstRadarsHeardAndFiresAheadOfTheStrike()
    {
        DeckPicture Cv(WeaponPicture arm) => Deck("cv", "US", DeckKind.Carrier, Type("usn_a-6e", 10, Lo("AntiShip", AirRole.AntiShip, 10, asm: Asm())),
                                                 Type("usn_fa-18a", 4, arm == null ? Lo("AirToAir", AirRole.AirSuperiority, 4) : Lo("SEAD", AirRole.Sead, 4, arm: arm)));
        // A cruiser heard on ESM, its SAMs 40 nm: two Hornets with HARMs, holding 50 nm off it (outside its SAMs and 10 nm, inside 0.85 of 80).
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> orders = AirCommander.Plan(Picture(10, new[] { Cv(Arm()) }, new BasePicture[0], Ship("cg", 150, 5, samNm: 40, emitting: true)), memory);
        StrikeOrder strike = StrikeOf(orders);
        ContactPicture cg = Ship("cg", 150, 5, samNm: 40, emitting: true);
        Assert.True(strike != null && strike.Sead.Sum(s => s.Count) == 2 && strike.Sead.All(s => s.Type == "usn_fa-18a" && s.Ammo == "harm" && s.EmitterKey == "cg")
                    && strike.Sead.All(s => Math.Abs(GeoPoint.DistanceNm(s.HoldAt, cg.Position) - 50) < 0.5) && strike.Types.Single() == "usn_a-6e",
                    $"two HARM shooters for the cruiser's radar, 50 nm off ({Said(orders)})");
        // Not heard: no SEAD; Shrikes only (21 nm against 40 nm SAMs): none, told; no ARM aboard at all: told.
        StrikeOrder silent = StrikeOf(AirCommander.Plan(Picture(10, new[] { Cv(Arm()) }, new BasePicture[0], Ship("cg", 150, 5, samNm: 40, emitting: false)), new CommanderMemory()));
        StrikeOrder shrikes = StrikeOf(AirCommander.Plan(Picture(10, new[] { Cv(Arm("shrike", 21, 1000)) }, new BasePicture[0], Ship("cg", 150, 5, samNm: 40, emitting: true)), new CommanderMemory()));
        IReadOnlyList<CommandOrder> none = AirCommander.Plan(Picture(10, new[] { Cv(null) }, new BasePicture[0], Ship("cg", 150, 5, samNm: 40, emitting: true)), new CommanderMemory());
        Assert.True(silent?.Sead.Count == 0 && shrikes?.Sead.Count == 0 && shrikes.Reason.Contains("no ARM aboard reaches")
                    && StrikeOf(none)?.Sead.Count == 0 && none.OfType<AirNote>().Any(n => n.Text.Contains("no anti-radiation loadout")),
                    $"no SEAD: radar silent, Shrikes can't stand off, none aboard ({silent?.Describe()} || {shrikes?.Describe()} || {Said(none)})");

        // Its strike on its way (the leader 62 nm from the cruiser, its Harpoon-like run at 60 nm): its arrival reckoned, no shot yet.
        StrikeMemory made = memory.Air.Strikes[strike.Number];
        GeoPoint hold = strike.Sead[0].HoldAt;
        BattlePicture Look(double minutes, StrikePhase phase, bool heard, double seadNm = 0)
        {
            BattlePicture p = Picture(minutes, new[] { Cv(Arm()) }, new BasePicture[0], Ship("cg", 150, 5, samNm: 40, emitting: heard));
            p.Strikes.Add(new StrikePicture
            {
                Number = strike.Number, TargetKey = "cg", Phase = phase, Aircraft = 5, Missiles = 10, Leader = GeoPoint.Offset(cg.Position, 270, 62), LeaderSpeedKn = 420,
                LaunchNm = 60, Weapon = Asm(),
            });
            GeoPoint at = seadNm > 0 ? GeoPoint.Offset(cg.Position, 270, seadNm) : hold;
            p.Aircraft.Add(new AircraftPicture { Key = "s1", Type = "usn_fa-18a", Mission = AirMission.Sead, Strike = strike.Number, Position = at });
            p.Aircraft.Add(new AircraftPicture { Key = "s2", Type = "usn_fa-18a", Mission = AirMission.Sead, Strike = strike.Number, Position = at });
            return p;
        }
        IReadOnlyList<CommandOrder> transit = AirCommander.Plan(Look(30, StrikePhase.Transit, heard: true), memory);
        double arrival = made.ArrivalMinutes ?? double.NaN;
        Assert.True(!transit.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Fire) && transit.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Hold) && arrival > 33,
                    $"held, its arrival reckoned ({arrival:0.0} min) ({Said(transit)})");
        // Three minutes before the strike's missiles arrive, its run begun: the HARMs fired to arrive a minute ahead of them.
        var silentMemory = Copy(memory);
        IReadOnlyList<CommandOrder> run = AirCommander.Plan(Look(arrival - 3, StrikePhase.Attacking, heard: true), memory);
        SeadOrder fire = run.OfType<SeadOrder>().SingleOrDefault(o => o.Step == SeadStep.Fire);
        double flight = SalvoPlanner.Flight(Arm(), GeoPoint.DistanceNm(hold, cg.Position)) / 60;
        Assert.True(fire != null && fire.Keys.Count == 2 && fire.Ammo == "harm" && Math.Abs(fire.AtMinutes + Doctrine.UsNavy.SeadLeadSeconds / 60 + flight - arrival) < 0.05
                    && fire.AtMinutes >= arrival - 3 - 1e-9, $"fired {Doctrine.UsNavy.SeadLeadSeconds:0} s ahead ({Said(run)})");
        // (The shot not given by the Game layer (the radar silent at its minute): planned again; late
        // (no longer ahead of the strike's weapons) still while the strike is on its run, a first shot too; its retreat, or MaxRetries: none,
        // home.)
        CommanderMemory Dropped(int retries)
        {
            CommanderMemory c = Copy(memory);
            foreach (SeadMemory g in c.Air.Strikes[strike.Number].Sead)
            {
                g.Fired = false;
                g.FiredAt = double.NegativeInfinity;
                g.Retries = retries;
            }
            return c;
        }
        IReadOnlyList<CommandOrder> again = AirCommander.Plan(Look(arrival - 2.5, StrikePhase.Attacking, heard: true), Dropped(1));
        IReadOnlyList<CommandOrder> late = AirCommander.Plan(Look(arrival - 0.5, StrikePhase.Attacking, heard: true), Dropped(1));
        IReadOnlyList<CommandOrder> lateFirst = AirCommander.Plan(Look(arrival + 1, StrikePhase.Attacking, heard: true), Dropped(0));
        IReadOnlyList<CommandOrder> retreating = AirCommander.Plan(Look(arrival + 1, StrikePhase.Retreating, heard: true), Dropped(0));
        IReadOnlyList<CommandOrder> spent = AirCommander.Plan(Look(arrival - 2.5, StrikePhase.Attacking, heard: true), Dropped(SeadPlanner.MaxRetries));
        Assert.True(again.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Fire) && late.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Fire)
                    && lateFirst.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Fire && Math.Abs(o.AtMinutes - (arrival + 1)) < 1e-6)
                    && !retreating.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Fire) && retreating.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Home)
                    && spent.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Home) && !spent.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Fire),
                    $"a dropped shot planned again, late ones within the run, none in the retreat nor for ever ({Said(again)} || {Said(late)} || {Said(lateFirst)} || {Said(retreating)} || {Said(spent)})");
        // The radar silent at that minute: no shot, told once.
        IReadOnlyList<CommandOrder> held = AirCommander.Plan(Look(arrival - 3, StrikePhase.Attacking, heard: false), silentMemory);
        Assert.True(!held.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Fire) && held.OfType<AirNote>().Any(n => n.Text.Contains("holds fire")),
                    $"a silent radar: no shot ({Said(held)})");
        // Fired: home two minutes on; the strike called back: home.
        IReadOnlyList<CommandOrder> after = AirCommander.Plan(Look(arrival + 1, StrikePhase.Attacking, heard: true), memory);
        Assert.True(after.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Home && o.Keys.Count == 2), $"home once fired ({Said(after)})");
        silentMemory.Air.Strikes[strike.Number].Aborted = true;
        IReadOnlyList<CommandOrder> back = AirCommander.Plan(Look(arrival - 2, StrikePhase.Transit, heard: true), silentMemory);
        Assert.True(back.OfType<SeadOrder>().Any(o => o.Step == SeadStep.Home), $"its strike called back: home ({Said(back)})");
    }

    // A commander memory's strikes copied (their SEAD state as it stands), for two outcomes of one look.
    private static CommanderMemory Copy(CommanderMemory memory)
    {
        var copy = new CommanderMemory();
        copy.Air.StrikeCount = memory.Air.StrikeCount;
        foreach (var (number, s) in memory.Air.Strikes)
        {
            var m = new StrikeMemory
            {
                Number = s.Number, TargetKey = s.TargetKey, TargetName = s.TargetName, Loadout = s.Loadout, Since = s.Since, Strikers = s.Strikers, Missile = s.Missile,
                ReadyUpMinutes = s.ReadyUpMinutes, Seen = s.Seen, ArrivalMinutes = s.ArrivalMinutes,
            };
            m.Decks.AddRange(s.Decks);
            foreach (SeadMemory g in s.Sead)
            {
                var c = new SeadMemory
                {
                    EmitterKey = g.EmitterKey, EmitterName = g.EmitterName, Ammo = g.Ammo, Type = g.Type, Count = g.Count, Rounds = g.Rounds, RangeNm = g.RangeNm, SpeedKn = g.SpeedKn,
                    SamReachNm = g.SamReachNm, HoldAt = g.HoldAt, Fired = g.Fired, FiredAt = g.FiredAt, Retries = g.Retries,
                };
                c.Keys.UnionWith(g.Keys);
                m.Sead.Add(c);
            }
            copy.Air.Strikes[number] = m;
        }
        return copy;
    }

    // (The plan: "Weather, night, sea state: ... keep it simple and data-driven") The time to dark by local solar time; the sea's noise and
    // the sky's visibility as factors.
    public static void TheWeatherPictureReadsTheSkyAndTheSea()
    {
        // (The game's own sun (DynamicSky.updateCelestials; dark below -6 deg, the 0.25 sun-light band), by
        // latitude and season, the mission's time as UT on the Greenwich meridian (local solar time, near enough): dusk at 10 N comes at
        // about 18:45 in June, 17:55 in December; at 45 N about 20:25 and 17:05; at 70 N in June never (no night: attack now, null); at 75 N
        // in December it is dark at noon (the polar night: 0).)
        double? Dusk(double lat, int month, int hour) => WeatherPicture.MinutesToDarkAt(new GeoPoint(lat, 0), new DateTime(1985, month, 21, hour, 0, 0, DateTimeKind.Utc));
        bool Near(double? got, double want, double within = 15) => got is double g && Math.Abs(g - want) <= within;
        Assert.True(Near(Dusk(10, 6, 17), 105) && Near(Dusk(10, 12, 17), 55), $"10 N: {Dusk(10, 6, 17)} and {Dusk(10, 12, 17)} min from 17:00");
        // (East of Greenwich, and the campaign's continuous longitudes past 180 (200 = 160 W): the same local
        // dusk, the UT shifted by the longitude (140 E: 9 h 20 min ahead; 200: 13 h 20 min ahead, the day before 160 W's), within the
        // minutes the equation of time and the day's change of declination make.)
        double? DuskAt(double lat, double lon, int month, double localHour)
        {
            var local = new DateTime(1985, month, 21, 0, 0, 0, DateTimeKind.Utc).AddHours(localHour);
            return WeatherPicture.MinutesToDarkAt(new GeoPoint(lat, lon), local.AddHours(-lon / 15));
        }
        Assert.True(Near(DuskAt(45, 140, 6, 17), Dusk(45, 6, 17) ?? -1, 5) && Near(DuskAt(45, 200, 12, 15), Dusk(45, 12, 15) ?? -1, 5)
                    && Near(DuskAt(45, -160, 12, 15), DuskAt(45, 200, 12, 15) ?? -1, 0.01) && DuskAt(10, 140, 6, 20) == 0,
                    $"140 E and 200 (160 W) as at Greenwich, local time: {DuskAt(45, 140, 6, 17)}, {DuskAt(45, 200, 12, 15)}, {DuskAt(45, -160, 12, 15)}, {DuskAt(10, 140, 6, 20)}");
        Assert.True(Near(Dusk(45, 6, 17), 205) && Near(Dusk(45, 12, 15), 125) && Dusk(45, 12, 18) == 0, $"45 N: {Dusk(45, 6, 17)} min in June, {Dusk(45, 12, 15)} in December from 15:00, dark at 18:00");
        Assert.True(Dusk(70, 6, 17) == null && Dusk(75, 12, 12) == 0, $"70 N in June: no night ({Dusk(70, 6, 17)}); 75 N in December: dark at noon ({Dusk(75, 12, 12)})");
        Assert.True(WeatherPicture.SunAltitudeDeg(new GeoPoint(0, 0), new DateTime(1985, 3, 21, 12, 0, 0, DateTimeKind.Utc)) > 85, "the equinox sun overhead at the equator at noon");
        // Night by the game (or the sun already down): no wait; within the window: the wait.
        var soviet = Doctrine.Soviet;
        Assert.True(Darkness.WaitFor(new BattlePicture { Night = true, Weather = new WeatherPicture { MinutesToDark = 30 } }, soviet) == null
                    && Darkness.WaitFor(new BattlePicture { Weather = new WeatherPicture { MinutesToDark = 0 } }, soviet) == null
                    && Darkness.WaitFor(new BattlePicture { Weather = new WeatherPicture { MinutesToDark = null } }, soviet) == null
                    && Darkness.WaitFor(new BattlePicture { Weather = new WeatherPicture { MinutesToDark = 60 } }, soviet) == 60, "dark already, none to come, or within the window");
        var day = new DateTime(1985, 6, 1, 17, 0, 0, DateTimeKind.Utc);
        var rough = new WeatherPicture { SeaState = 6 };
        var fog = new WeatherPicture { Fog = true };
        Assert.True(Math.Abs(rough.SonarFactor - 0.7) < 1e-9 && new WeatherPicture().SonarFactor == 1 && Math.Abs(fog.VisualFactor - 0.4) < 1e-9 && new WeatherPicture().VisualFactor == 1,
                    "sonar 0.7 at sea state 6, sight 0.4 in fog, fair 1");
        var written = new BattleWeather { SeaState = 5, Clouds = "Overcast", Rain = true };
        WeatherPicture read = WeatherPicture.Of(written, 7, null, null, null, new GeoPoint(0, 0), day);
        Assert.True(read.SeaState == 7 && read.Rain && read.Clouds == "Overcast" && read.MinutesToDark is double m && m > 0 && m < 180, "the game's sea state over the mission's");
    }

    // (The plan: "high sea state stops helicopter dipping/ops ... lowers sonar (D's hunt give-up)") The US Navy's helicopters to sea state 6:
    // at 7 none launched and those up called home, the hunt told once; its patrol aircraft go on; hunts given up sooner in a rough sea.
    public static void ARoughSeaGroundsTheHelicoptersAndShortensTheHunt()
    {
        BattlePicture Asw(double minutes, int seaState, bool heloUp)
        {
            var ship = new UnitPicture { Tag = "g1", Name = "g1", Position = GeoPoint.Offset(Here, 90, 10), MaxSpeedKn = 30, Rating = new AutoResolve.Rating(3, 3, 4, 0), Role = ContactRole.Combatant, Sonar = true };
            var group = new GroupPicture { Id = 1, Name = "Group 1", Nation = "US", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = ship.Position, PlanTelegraph = BattleOrders.AheadStandard };
            group.Units.Add(ship);
            var picture = new BattlePicture { SideId = "blue", Minutes = minutes, Weather = new WeatherPicture { SeaState = seaState } };
            picture.Groups.Add(group);
            picture.Contacts.Add(new ContactPicture { Key = "ssn", Kind = TrackKind.Submarine, Position = Here, Classified = true, Name = "ssn" });
            var deck = new DeckPicture { Tag = "dd", Name = "dd", Nation = "US", Kind = DeckKind.Cvs, Position = GeoPoint.Offset(Here, 180, 30) };
            var helo = new AboardPicture { Type = "sh-60", Count = 2, Helicopter = true };
            helo.Loadouts.Add(new LoadoutPicture { Name = "ASW", Ready = 2, Role = AirRole.Asw, RadiusNm = 100 });
            deck.Aboard.Add(helo);
            picture.AswDecks.Add(deck);
            if (heloUp)
                picture.AswAir.Add(new AswAircraftPicture { Key = "h1", Helicopter = true, Hunt = 1, Position = GeoPoint.Offset(Here, 180, 5), Weapons = 2, Mission = AirMission.Hunt });
            return picture;
        }
        var calm = new CommanderMemory();
        BattlePicture fair = Asw(10, 4, false);
        AswCommander.Hunts(fair, calm, Doctrine.UsNavy);
        Assert.True(AswCommander.Air(fair, calm, Doctrine.UsNavy).OfType<AswLaunchOrder>().Any(l => l.Helo), "sea state 4: a helicopter launched");
        var memory = new CommanderMemory();
        BattlePicture rough = Asw(10, 7, true);
        AswCommander.Hunts(rough, memory, Doctrine.UsNavy);
        IReadOnlyList<CommandOrder> air = AswCommander.Air(rough, memory, Doctrine.UsNavy);
        Assert.True(!air.OfType<AswLaunchOrder>().Any(l => l.Helo) && air.OfType<AswHomeOrder>().Any(o => o.Key == "h1") && air.OfType<HuntNote>().Count(n => n.Text.Contains("no helicopters")) == 1,
                    $"sea state 7: none launched, the one up home, told ({Said(air)})");
        IReadOnlyList<CommandOrder> again = AswCommander.Air(Asw(11, 7, false), memory, Doctrine.UsNavy);
        Assert.True(!again.OfType<HuntNote>().Any() && !again.OfType<AswLaunchOrder>().Any(l => l.Helo), "told once");
        Assert.True(Math.Abs(AswCommander.GiveUpMinutes(rough, Doctrine.UsNavy) - Doctrine.UsNavy.HuntGiveUpMinutes * 0.6) < 1e-9, "a hunt given up at 0.6 of its time at sea state 7");
        // (A deck's helicopter AEW (a Sea King AEW) is grounded the same way; told once.)
        IReadOnlyList<CommandOrder> Aew(int seaState)
        {
            var deck = new DeckPicture { Tag = "cvs", Name = "cvs", Nation = "US", Kind = DeckKind.Cvs, Position = Here, Planned = true };
            var sk = new AboardPicture { Type = "sea_king_aew", Count = 2, Helicopter = true };
            sk.Roles.Add("AEW");
            sk.Loadouts.Add(new LoadoutPicture { Name = "AEW", Ready = 2, StrikeReady = 2, CapReady = 2, Role = AirRole.Support, RadiusNm = 150, ReadyUpMinutes = 15 });
            deck.Aboard.Add(sk);
            var picture = new BattlePicture { SideId = "blue", Minutes = 10, DeckOps = true, Weather = new WeatherPicture { SeaState = seaState } };
            picture.Decks.Add(deck);
            return AirCommander.Plan(picture, new CommanderMemory(), Doctrine.UsNavy);
        }
        IReadOnlyList<CommandOrder> calmAew = Aew(4), roughAew = Aew(7);
        Assert.True(calmAew.OfType<DeckLaunchOrder>().Any(o => o.Task == DeckTask.Aew) && !roughAew.OfType<DeckLaunchOrder>().Any(o => o.Task == DeckTask.Aew)
                    && roughAew.OfType<AirNote>().Count(n => n.Text.Contains("sea state 7")) == 1, $"the helicopter AEW grounded at sea state 7 ({Said(calmAew)} || {Said(roughAew)})");
    }

    // (The plan: "high sea state stops ... small-craft dashes; night: subs and missile boats PREFER to attack at night (Soviet/PLAN/Coastal
    // subs and FAC wait for darkness if it comes within a doctrine window and they're unseen)")
    public static void MissileBoatsWaitForDarknessAndStayInInAHeavySea()
    {
        ContactPicture enemy = new ContactPicture
        {
            Key = "ff", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, 50), Classified = true, Identified = true, Rating = new AutoResolve.Rating(4, 4, 3, 0), ReachNm = 65,
            WeaponReachNm = 65, Role = ContactRole.Combatant, Name = "ff",
        };
        GroupPicture Boats()
        {
            UnitPicture Boat(string tag) => new UnitPicture
            {
                Tag = tag, UnitIni = "x_" + tag, Name = tag, Position = Here, MaxSpeedKn = 35, SpeedKn = 10, Rating = new AutoResolve.Rating(1, 3, 0, 0), Role = ContactRole.Combatant, SmallCraft = true,
                Weapons = { new WeaponPicture { Ammo = "ssm", Kind = WeaponKind.AntiShip, AtShips = true, RangeNm = 20, Rounds = 4, Full = 4 } },
            };
            var group = new GroupPicture { Id = 1, Name = "Hauks", Nation = "Norway", Intent = BattleIntent.Hold, Commanded = true, HoldsAt = Here, PlanTelegraph = BattleOrders.AheadStandard, Home = GeoPoint.Offset(Here, 270, 50) };
            group.Units.Add(Boat("a"));
            group.Units.Add(Boat("b"));
            return group;
        }
        IReadOnlyList<CommandOrder> Plan(WeatherPicture weather, bool night = false, params ContactPicture[] air)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = 10, Weather = weather, Night = night };
            picture.Groups.Add(Boats());
            picture.Contacts.Add(enemy);
            picture.AirTracks.AddRange(air);
            return BattleCommander.Plan(picture, null, new CommanderMemory());
        }
        Posture? PostureOf(IEnumerable<CommandOrder> orders) => orders.OfType<PostureOrder>().Select(o => (Posture?)o.To).LastOrDefault();
        IReadOnlyList<CommandOrder> calm = Plan(new WeatherPicture { SeaState = 3 });
        IReadOnlyList<CommandOrder> heavy = Plan(new WeatherPicture { SeaState = 5 });
        Assert.True(PostureOf(calm) == Posture.Close && PostureOf(heavy) != Posture.Close, $"a calm sea: the dash; sea state 5: none ({Said(calm)} || {Said(heavy)})");
        IReadOnlyList<CommandOrder> dusk = Plan(new WeatherPicture { SeaState = 3, MinutesToDark = 60 });
        IReadOnlyList<CommandOrder> afternoon = Plan(new WeatherPicture { SeaState = 3, MinutesToDark = 300 });
        IReadOnlyList<CommandOrder> dark = Plan(new WeatherPicture { SeaState = 3 }, night: true);
        IReadOnlyList<CommandOrder> seen = Plan(new WeatherPicture { SeaState = 3, MinutesToDark = 60 }, false,
                                                 new ContactPicture { Key = "p3", Kind = TrackKind.Air, Position = GeoPoint.Offset(Here, 0, 15), Classified = true, Name = "p3" });
        Assert.True(PostureOf(dusk) != Posture.Close && dusk.OfType<GroupNote>().Any(n => n.Reason.Contains("wait for darkness in 60 min")),
                    $"dark in an hour: they lie in wait ({Said(dusk)})");
        Assert.True(PostureOf(afternoon) == Posture.Close && PostureOf(dark) == Posture.Close && dark.OfType<PostureOrder>().Last().Reason.Contains("darkness")
                    && PostureOf(seen) == Posture.Close, $"dark too far off, night, or seen: the dash ({Said(afternoon)} || {Said(dark)} || {Said(seen)})");
    }

    // A Soviet Kilo, a destroyer 22 nm off beyond its torpedoes' reach (within its 25 nm approach): dark within its 90 min, it holds (it would
    // keep 36 nm off, three times its 12 nm firing range) and waits; dark in over three hours, or a US boat, it goes in as before.
    public static void SubmarinesWaitForDarknessWithinTheirWindow()
    {
        UnitPicture Kilo(string nation) => new UnitPicture
        {
            Tag = "k", Name = "k", UnitIni = "sub", Nation = nation, Position = Here, MaxSpeedKn = 17, SpeedKn = 4, Battery = 0.9, Rating = new AutoResolve.Rating(0, 4, 4, 0),
            Role = ContactRole.Combatant, Intent = BattleIntent.Hold, PlanHold = Here,
            Weapons = { new WeaponPicture { Ammo = "torp", Kind = WeaponKind.Torpedo, AtShips = true, RangeNm = 20, Rounds = 12, Full = 12 } },
        };
        IReadOnlyList<CommandOrder> Plan(string nation, double? dark)
        {
            var picture = new BattlePicture { SideId = "red", Minutes = 10, Weather = new WeatherPicture { MinutesToDark = dark } };
            picture.Submarines.Add(Kilo(nation));
            picture.Contacts.Add(new ContactPicture
            {
                Key = "dd", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, 22), Classified = true, Identified = true, Role = ContactRole.Combatant, Name = "dd",
            });
            return SubCommander.Plan(picture, new CommanderMemory());
        }
        IReadOnlyList<CommandOrder> waits = Plan("Soviet", 60), later = Plan("Soviet", 200), us = Plan("US", 60);
        Assert.True(waits.OfType<SubPostureOrder>().Any(o => o.Reason.Contains("waits for darkness in 60 min") && o.Reason.Contains("keeps 36 nm off")),
                    $"a Kilo waits for the dark ({Said(waits)})");
        Assert.True(!later.OfType<SubPostureOrder>().Any(o => o.Reason.Contains("darkness")) && !us.OfType<SubPostureOrder>().Any(o => o.Reason.Contains("darkness")),
                    $"dark too far off, or a US boat: as before ({Said(later)} || {Said(us)})");
        // (A Soviet SSN already approaching a destroyer 40 nm off: its wait told once, its posture unchanged.)
        var memory = new CommanderMemory();
        IReadOnlyList<CommandOrder> Look(double minutes, double? dark)
        {
            UnitPicture ssn = Kilo("Soviet");
            ssn.Battery = null;
            ssn.MaxSpeedKn = 30;
            var picture = new BattlePicture { SideId = "red", Minutes = minutes, Weather = new WeatherPicture { MinutesToDark = dark } };
            picture.Submarines.Add(ssn);
            picture.Contacts.Add(new ContactPicture
            {
                Key = "dd", Kind = TrackKind.Surface, Position = GeoPoint.Offset(Here, 90, 40), Classified = true, Identified = true, Role = ContactRole.Combatant, Name = "dd",
            });
            return SubCommander.Plan(picture, memory);
        }
        IReadOnlyList<CommandOrder> first = Look(10, 200), second = Look(11, 60), third = Look(12, 59);
        Assert.True(first.OfType<SubPostureOrder>().Any(o => o.To == SubPosture.Approach) && !first.OfType<SubPostureOrder>().Any(o => o.Reason.Contains("darkness"))
                    && second.OfType<SubPostureOrder>().Count(o => o.From == SubPosture.Approach && o.To == SubPosture.Approach && o.Reason.Contains("waits for darkness")) == 1
                    && !third.OfType<SubPostureOrder>().Any(o => o.Reason.Contains("darkness")),
                    $"approaching, then its wait told once ({Said(first)} || {Said(second)} || {Said(third)})");
    }

    // (The plan: "visibility and cloud shorten visual ID and scouting") Two searches up, nothing of the enemy held: in fog a third goes out.
    public static void PoorVisibilitySendsMoreSearches()
    {
        IReadOnlyList<CommandOrder> Plan(WeatherPicture weather)
        {
            var read = new AirPictures.DeckRead { Tag = "f", Name = "f", Nation = "Generic", Kind = DeckKind.Airfield, Position = Here };
            var a = new AirPictures.AboardRead { Type = "wp_tu-95", Count = 4 };
            foreach (LoadoutSpec l in Catalog.Aircraft("wp_tu-95").Loadouts)
                a.Loadouts.Add(new AirPictures.LoadoutRead { Name = l.Name, Ready = 4, StrikeReady = 4, CapReady = 4 });
            read.Aboard.Add(a);
            var picture = new BattlePicture { SideId = "red", Minutes = 40, Weather = weather, Believed = GeoPoint.Offset(Here, 90, 200) };
            picture.Decks.Add(AirPictures.Deck(Catalog, read));
            picture.Aircraft.Add(new AircraftPicture { Key = "s1", Mission = AirMission.Search, Position = Here });
            picture.Aircraft.Add(new AircraftPicture { Key = "s2", Mission = AirMission.Search, Position = Here });
            return AirCommander.Plan(picture, new CommanderMemory(), Doctrine.Generic);
        }
        IReadOnlyList<CommandOrder> clear = Plan(new WeatherPicture()), fog = Plan(new WeatherPicture { Fog = true });
        Assert.True(!clear.OfType<ScoutOrder>().Any() && fog.OfType<ScoutOrder>().Count() == 1 && fog.OfType<ScoutOrder>().Single().Reason.Contains("fog"),
                    $"clear: two are enough; fog: a third ({Said(clear)} || {Said(fog)})");
    }

    // (The plan: "Debrief 'enemy intentions' ... from the decision log, 3-8 lines") A sample log, as the commanders write it (the orders' own
    // Describe), with lines of the mod's that aren't the battle AI's: its biggest salvo and its arrival on the battle's clock, the share
    // fired, its strike with SEAD and what that fired, its torpedo attack, a dash, a wait for darkness, a spotter lost, a withdrawal.
    // ((1.0.1 intentions: only what was seen; enemy movements) Only what the player saw: the salvos as fired (when, how many), no
    // arrival aimed for, no wait for darkness, no reason; a withdrawal with its losses ("Destroyer Division 2 withdrew at 15:42Z, 1 sunk, 42 %
    // lost or knocked out."), never its doctrine nor a cut "...". Nor what may never have been seen: a strike that turned back, a
    // strike's launch time, SEAD aircraft that fired nothing, a weapon's ini name, a spotter; "the enemy", never "the Soviet commander"; a
    // salvo's size "about".)
    public static void TheEnemysIntentionsAreSummarisedFromItsDecisionLog()
    {
        var log = new EnemyIntentions();
        Assert.True(log.Summary(new DateTime(1985, 6, 1, 13, 0, 0)).Count == 0, "nothing tried: no section");
        void Add(double minutes, CommandOrder order, bool air = false) => log.Add($"Battle AI: {minutes:0} min: {(air ? "air: " : "")}{order.Describe()}.");
        log.Add("Battle: the new battle AI commands 3 of the computer's surface groups.");
        Add(70, new SalvoOrder { Number = 1, Doctrine = "Soviet", TargetName = "the Kitty Hawk", Rounds = 36, Needed = 30, ArrivalMinutes = 82, Reason = "the carrier first" });
        Add(71, new SalvoOrder { Number = 2, Doctrine = "Soviet", TargetName = "the Ticonderoga", Rounds = 8, Needed = 8, ArrivalMinutes = 90, Reason = "its escort" });
        log.Add("Battle AI: 76 min: salvo 1 on the Kitty Hawk: Slava fires 16 P-500 (its part).");
        log.Add("Battle AI: 84 min: salvo 2 on the Ticonderoga: Ustinov fires 8 P-500 (its part).");
        var strike = new StrikeOrder
        {
            Number = 1, Doctrine = "Soviet", TargetName = "the Kitty Hawk", Strikers = 12, Loadout = "AntiShip", Missile = true, Missiles = 24, Reason = "Soviet: carrier first by its priority",
        };
        strike.Types.Add("wp_tu-22m3");
        strike.DeckNames.Add("Sovetskaya Gavan");
        strike.Sead.Add(new SeadLaunch { Type = "wp_su-24m", Ammo = "wp_as-11", Count = 2, EmitterName = "the Ticonderoga" });
        Add(65, strike, air: true);
        var fire = new SeadOrder { Strike = 1, Step = SeadStep.Fire, Ammo = "wp_as-11", Rounds = 2, EmitterName = "the Ticonderoga", AtMinutes = 80, StrikeArrivalMinutes = 82, LeadSeconds = 120, Reason = "ahead" };
        fire.Keys.AddRange(new[] { "a", "b" });
        Add(79, fire, air: true);
        var back = new StrikeOrder { Number = 2, Doctrine = "Soviet", TargetName = "the Spruance", Strikers = 8, Loadout = "AntiShip", Missile = true, Missiles = 8, Reason = "r" };
        back.Types.Add("wp_tu-16k");
        back.DeckNames.Add("Sovetskaya Gavan");
        Add(66, back, air: true);
        log.Add("Battle AI: 90 min: air: strike 2 on the Spruance called back (its escort lost).");
        // ((Torpedoes and strikes) Told only once its attack is made: strike 1's run
        // (the battle ended before it was over, no settle note), strike 5's shot at a datum (then its run and its "over" as well: told once);
        // not strike 3, launched and home with no attack made, nor strike 4, never launched.)
        log.Add("Battle AI: 82 min: air: strike 1 on the Kitty Hawk makes its run.");
        foreach (int n in new[] { 3, 4, 5 })
        {
            var more = new StrikeOrder { Number = n, Doctrine = "Soviet", TargetName = "the Knox", Strikers = 4, Loadout = "AntiShip", Missile = true, Missiles = 8, Reason = "r" };
            more.Types.Add("wp_tu-22m3");
            more.DeckNames.Add("Sovetskaya Gavan");
            Add(100 + n, more, air: true);
        }
        log.Add("Battle AI: 130 min: air: strike 3 on the Knox over, no attack made; its target may be struck again from 190 min (Soviet: 60 min to rearm and look again).");
        log.Add("Battle AI: 104 min: air: strike 4 on the Knox not made; its target may be struck again from 164 min (Soviet: 60 min to rearm and look again).");
        Add(120, new StrikeDatumOrder { Number = 5, TargetName = "the Knox", AgeMinutes = 4, RangeNm = 60, Reason = "r" }, air: true);
        log.Add("Battle AI: 121 min: air: strike 5 on the Knox makes its run.");
        log.Add("Battle AI: 140 min: air: strike 5 on the Knox over; its target may be struck again from 200 min (Soviet: 60 min to rearm and look again).");
        Add(40, new TorpedoOrder { Name = "B-401", Shots = 2, Ammo = "53-65K", TargetName = "the Spruance", RangeNm = 3.2, Reason = "within 6 nm" });
        Add(55, new PostureOrder { GroupName = "Osa group", Doctrine = "Soviet", From = Posture.Hold, To = Posture.Close, Reason = "odds 1.20: missile boats 40 nm from home dash in at flank to 16 nm" });
        Add(20, new GroupNote { GroupName = "Tarantul group", Reason = "missile boats 30 nm from home lie in wait for darkness in 60 min (Soviet attacks at night)" });
        var spotter = new ScoutOrder { DeckName = "Kamenny Ruchey", Type = "wp_tu-95rt", Loadout = "Recon", Count = 1, Datum = Here, Orbit = new List<GeoPoint> { Here },
                                       Reason = "Soviet: replaces the wp_tu-95rt spotter, lost (gone from its side's picture: shot down, or out of the battle); 2 lap(s) of its orbit, then home" };
        spotter.Way.Add(GeoPoint.Offset(Here, 0, 50));
        spotter.Way.Add(Here);
        Add(50, spotter, air: true);
        Add(95, new WithdrawOrder { GroupName = "SAG 2", Telegraph = 4, Reason = "its missiles spent; falls back home" });
        Add(162, new WithdrawOrder { GroupName = "Destroyer Division 2", Telegraph = 4,
                                     Reason = "damaged: 42 % of its ships lost or knocked out in this battle (1 sunk) (its doctrine leaves at 40 %)" });
        List<string> lines = log.Summary(new DateTime(1985, 6, 1, 13, 0, 0), ini => ini == "wp_tu-22m3" ? "Tu-22M3" : ini == "wp_tu-95rt" ? "Tu-95RT" : null);
        string all = string.Join(" / ", lines);
        Assert.True(lines.Count >= 3 && lines.Count <= EnemyIntentions.MaxLines, $"3 to 8 lines ({lines.Count}: {all})");
        Assert.True(lines[0] == "The enemy fired a salvo of about 16 missiles at the Kitty Hawk at 14:16Z.", $"its biggest salvo first, as fired ({lines[0]})");
        Assert.True(all.Contains("fired 1 more salvo (about 8 missiles), at the Ticonderoga.")
                    && lines.Contains("It sent a strike of about 12 aircraft at the Kitty Hawk (missiles), anti-radar missiles fired ahead of them at the Ticonderoga's radars at 14:19Z.")
                    && lines.Contains("It sent a strike of about 4 aircraft at the Knox (missiles).") && lines.Count(l => l.Contains("strike of about")) == 2
                    && !all.Contains("more air strike") && !all.Contains("Tu-22M3")
                    && all.Contains("fired about 2 torpedoes in 1 attack, the first at the Spruance at 13:40Z")
                    && lines.Contains("Osa group's missile boats dashed in at flank at 13:55Z.")
                    && lines.Contains("SAG 2 withdrew at 14:35Z.") && lines.Contains("Destroyer Division 2 withdrew at 15:42Z, 1 sunk, 42 % lost or knocked out."),
                    $"its strike, anti-radar shots, attacks, dash and withdrawals ({all})");
        Assert.True(!all.Contains("darkness") && !all.Contains("timed to arrive") && !all.Contains("doctrine") && !all.Contains("..") && !all.Contains("missiles spent"),
                    $"nothing it planned or why ({all})");
        Assert.True(!all.Contains("tu-16") && !all.Contains("turned back") && !all.Contains("14:05Z") && !all.Contains("SEAD") && !all.Contains("wp_")
                    && !all.Contains("spotter") && !all.Contains("Tu-95") && !all.Contains("Soviet") && !all.Contains("commander"),
                    $"nothing perhaps unseen: no strike turned back, launch time, idle SEAD, ini name, spotter nor doctrine ({all})");
        // (A long battle: KeptPerKind of a kind, the biggest salvo and the first attack kept, the newest too.)
        var busy = new EnemyIntentions();
        for (int i = 0; i < 70; i++)
        {
            busy.Add($"Battle AI: {i} min: B-{i}: fires 2 53-65K at the dd{i}, 3.0 nm off (r).");
            busy.Add($"Battle AI: {i} min: " + new SalvoOrder { Number = i + 1, Doctrine = "Soviet", TargetName = $"the dd{i}", Rounds = i == 30 ? 50 : 4, Needed = 4, ArrivalMinutes = i + 5, Reason = "r" }.Describe() + ".");
            busy.Add($"Battle AI: {i} min: salvo {i + 1} on the dd{i}: Slava fires {(i == 30 ? 50 : 4)} P-500 (its part).");
        }
        string kept = string.Join(" / ", busy.Summary(new DateTime(1985, 6, 1, 13, 0, 0)));
        Assert.True(busy.Dropped == 20 && kept.Contains("salvo of about 50 missiles at the dd30") && kept.Contains("in 60 attacks, the first at the dd0"),
                    $"60 a kind, the biggest and the first kept ({busy.Dropped} dropped: {kept})");
        // ((1.0.1 intentions) 40 strikes each noted twice as made (its run, then its "over"): each kept once, none put out.)
        var strikes = new EnemyIntentions();
        for (int i = 1; i <= 40; i++)
        {
            var s = new StrikeOrder { Number = i, Doctrine = "Soviet", TargetName = "the Knox", Strikers = 4, Loadout = "AntiShip", Missile = true, Missiles = 8, Reason = "r" };
            s.Types.Add("wp_tu-22m3");
            s.DeckNames.Add("Sovetskaya Gavan");
            strikes.Add($"Battle AI: {i} min: air: " + s.Describe() + ".");
            strikes.Add($"Battle AI: {i + 1} min: air: strike {i} on the Knox makes its run.");
            strikes.Add($"Battle AI: {i + 20} min: air: strike {i} on the Knox over; its target may be struck again from {i + 80} min (Soviet: 60 min to rearm and look again).");
        }
        Assert.True(strikes.Dropped == 0, $"a strike's attack kept once: none dropped ({strikes.Dropped})");
    }
}
