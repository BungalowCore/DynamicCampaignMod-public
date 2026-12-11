using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P8, package C: they strike from the map; she sends her own search aircraft
// first as the raid's spotter, which can be shot down; strikes only) The game master's carriers as raid sources (AI/CommanderDecks): on
// Pacific 1985: Red Tide played as red, blue taken over by the game master, CVBG Midway at sea (A-6E, A-7E, S-3A, E-2C, RA-5C aboard); and on
// East Asia 1985 played as blue, red's Minsk Group (her Yak-38s).
internal static class CarrierRaidTests
{
    private const string Red = "red", Blue = "blue";

    // Red Tide played as red, blue taken over now, every group of both in port, no flight up; blue's squadrons gone unless `squadrons`; the clock
    // at 21:00 of its first day (after every kind's earliest strike: Commander.EarliestStrikeLatestHours).
    internal static CampaignSim BlueMaster(bool squadrons = false, bool takenOver = true)
    {
        CampaignSim sim = GameMasterWorlds.Start("pacific_1985_red_tide", Red);
        Assert.True(sim.State.PlayerSideId == Red, $"(red played: {sim.State.PlayerSideId})");
        sim.State.Intel.Clear();
        SideAiState blue = sim.AI.Memory(Blue);
        blue.TakenOver = takenOver;
        blue.TakeoverAt = sim.State.Now;
        blue.TakeoverStrength = sim.AI.Cast.SideStrength(Blue);
        // (Not taken over: the cast's run, which takes over at a plan round, held off for the test, as TimedAttackTests does.)
        if (!takenOver)
            blue.CastThrough = sim.State.Now.AddDays(10);
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.AtSea).ToList())
            GameMasterWorlds.Home(sim, t);
        sim.State.Flights.Clear();
        sim.State.PendingFlights.Clear();
        if (!squadrons)
            sim.State.Squadrons.RemoveAll(s => s.SideId == Blue);
        sim.State.Now = sim.State.Now.Date.AddHours(21);
        return sim;
    }

    internal static SideAiState Ai(CampaignSim sim, string side = Blue) => sim.AI.Memory(side);

    internal static void PlanAt(CampaignSim sim, DateTime when, string side = Blue)
    {
        sim.State.Now = when;
        Ai(sim, side).NextPlan = when;
        sim.AI.Update();
    }

    // The plan at `when`, `held` held by a spotter of `side`'s at that moment (SideIntel.Spotted is a time: one set before is stale by then).
    private static void PlanHeld(CampaignSim sim, DateTime when, string side, params TaskForce[] held)
    {
        sim.State.Now = when;
        foreach (TaskForce group in held)
            Spot(sim, group, side);
        PlanAt(sim, when, side);
    }

    // Ten minutes on, a contact dropped unfought (each test watches its flight, not a battle).
    private static void Step(CampaignSim sim, double minutes = 10)
    {
        sim.Advance(sim.State.Now.AddMinutes(minutes));
        sim.State.PendingEngagement = null;
        sim.State.PendingMerge = null;
        sim.Held = false;
    }

    internal static Hull CarrierOf(CampaignSim sim, TaskForce group) =>
        group.Ships.First(h => CarrierAir.IsCarrier(sim.Catalog, sim.Catalog.Ship(h.UnitIni), h));

    // A point on open water `nm` from `from`, the first bearing from `first` on (in 15-degree steps) that is, and `also` holds.
    internal static GeoPoint OpenFrom(CampaignSim sim, GeoPoint from, double nm, int first = 0, Func<GeoPoint, bool> also = null)
    {
        for (int i = 0; i < 24; i++)
        {
            GeoPoint p = GeoPoint.Offset(from, first + 15 * i, nm);
            if (sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && (also == null || also(p)))
                return p;
        }
        throw new InvalidOperationException($"no open water {nm} nm from {from}");
    }

    internal static bool ClearOfBases(CampaignSim sim, GeoPoint p, double nm) =>
        sim.State.Definition.bases.All(b => GeoPoint.DistanceNm(sim.State.Position(b), p) > nm);

    private static bool ClearOfBlue(CampaignSim sim, GeoPoint p, double nm) =>
        sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == Blue).All(b => GeoPoint.DistanceNm(sim.State.Position(b), p) > nm);

    // A side's surface groups, strongest first (no carrier, no submarines, four ships or more): worth a raid (Commander.Worth).
    private static List<TaskForce> RedGroups(CampaignSim sim, string side = Red) =>
        sim.State.TaskForces.Where(t => t.SideId == side && t.Convoy == null && t.Ships.Count >= 4 && !sim.Catalog.IsSubmarine(t.Ships[0].UnitIni)
                                        && !t.Ships.Any(h => CarrierAir.IsCarrier(sim.Catalog, sim.Catalog.Ship(h.UnitIni), h)))
            .OrderByDescending(t => Commander.StrengthOf(sim.Catalog, t)).ThenBy(t => t.Id).ToList();

    // Midway at sea in the Philippine Sea, clear of every base by 350 nm, and red's strongest surface group `nm` from her (clear of blue's bases
    // by 150 nm: a raid of blue's there is not a defending one), each with no route.
    internal static (TaskForce Midway, TaskForce His) Scene(CampaignSim sim, double nm = 250, int nth = 0)
    {
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", OpenFrom(sim, sim.State.Position(sim.State.Base("yokosuka")), 600, 150, p => ClearOfBases(sim, p, 350)));
        TaskForce his = RhythmTests.AtSea(sim, RedGroups(sim)[nth].Name, OpenFrom(sim, midway.Position, nm, 90 * nth, p => ClearOfBlue(sim, p, 150)));
        return (midway, his);
    }

    private static void Spot(CampaignSim sim, TaskForce group, string by = Blue) => sim.State.IntelOf(by).Spotted[group.Id] = sim.State.Now;

    private static List<AirMissionTask> Air(CampaignSim sim, string side = Blue) => Ai(sim, side).Tasks.OfType<AirMissionTask>().ToList();

    private static List<AirMissionTask> Decked(CampaignSim sim, string side = Blue) => Air(sim, side).Where(t => t.CarrierHullId != 0).ToList();

    private static string Describe(CampaignSim sim, string side = Blue) =>
        string.Join(" | ", Air(sim, side).Select(t => $"{t.Describe(sim.State)} hull {t.CarrierHullId} sq {t.SquadronId} at {t.TargetId}/{t.BaseId}"));

    // Her raid at `his` planned now and stepped until its flight is up (null: none).
    private static (AirMissionTask Raid, Flight Up) RaidUp(CampaignSim sim, TaskForce his, Hull carrier)
    {
        Spot(sim, his);
        PlanAt(sim, sim.State.Now);
        AirMissionTask raid = Air(sim).FirstOrDefault(t => t.Mission == AirMission.Strike && t.TargetId == his.Id && t.CarrierHullId == carrier.Id);
        if (raid == null)
            return (null, null);
        for (int i = 0; i < 18 && raid.MoverId == 0; i++)
            Step(sim);
        return (raid, sim.State.Flights.FirstOrDefault(f => f.Id == raid.MoverId));
    }

    // --- C1: a raid from her deck ----------------------------------------------------------------------------------------------------

    // (C1) Midway at sea, no field of blue's in reach, red's group 250 nm from her held by a spotter of blue's: at the plan a raid at it off her
    // deck in an anti-ship loadout, counted as the day's fleet strike, no escort off her deck (fighters come from fields only); it arms on her deck
    // and takes off from her: a flight of blue's from Midway on the map. With the deck branch switched off (Commander.DeckRaids) none.
    public static void AnEnemyCarrierInReachRaidsHisTaskForce()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim);
        Hull carrier = CarrierOf(sim, midway);
        var (raid, up) = RaidUp(sim, his, carrier);
        Assert.True(raid != null && raid.SquadronId == 0, $"a raid at {his.Name} off {carrier.Name}'s deck ({Describe(sim)})");
        Assert.True(AirRoles.For(sim.Catalog.Aircraft(raid.UnitIni).Loadout(raid.LoadoutName), AirRole.AntiShip, sim.Catalog), $"an anti-ship loadout ({raid.UnitIni} {raid.LoadoutName})");
        Assert.True(Ai(sim).StrikesToday.TryGetValue(Commander.FleetStrike, out DayStrikes fleet) && fleet.Flown == 1, "counted as the day's fleet strike");
        Assert.True(!Air(sim).Any(t => t.Mission == AirMission.Escort && t.CarrierHullId != 0), "no escort off her deck");
        Assert.True(up != null && up.SideId == Blue && up.CarrierHullId == carrier.Id && up.SquadronId == 0, $"her raid up from her deck ({string.Join(", ", sim.State.Flights.Select(f => $"{f.Name} {f.SideId} {f.CarrierHullId}"))}; {Describe(sim)})");

        CampaignSim off = BlueMaster();
        var (_, hisOff) = Scene(off);
        Commander.DeckRaids = false;
        try
        {
            Spot(off, hisOff);
            PlanAt(off, off.State.Now);
            Assert.True(Decked(off).Count == 0 && off.AI.Rhythm.RaidHours(Blue, hisOff.Position) == null, $"switched off: nothing off her deck ({Describe(off)})");
        }
        finally
        {
            Commander.DeckRaids = true;
        }
    }

    // (C1: "at his task forces and bases") Midway 300 nm off Yelizovo (red's field on Kamchatka, its squadrons there): a strike on it off her
    // deck, a strike loadout with weapons for targets ashore, the day's base strike counted.
    public static void AnEnemyCarrierStrikesHisBase()
    {
        CampaignSim sim = BlueMaster();
        GeoPoint field = sim.State.Position(sim.State.Base("yelizovo"));
        Assert.True(sim.State.Squadrons.Any(s => s.BaseId == "yelizovo" && s.Airframes.Count > 0), "(red's aircraft at Yelizovo)");
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", OpenFrom(sim, field, 300, 90, p => ClearOfBlue(sim, p, 300)));
        Hull carrier = CarrierOf(sim, midway);
        PlanAt(sim, sim.State.Now);
        // (Yelizovo or the naval base beside it, Petropavlovsk, with his groups in it: StrikeBases' own order.)
        AirMissionTask strike = Air(sim).FirstOrDefault(t => t.Mission == AirMission.StrikeBase && sim.State.OwnerOf(t.BaseId) == Red
                                                             && GeoPoint.DistanceNm(sim.State.Position(sim.State.Base(t.BaseId)), field) < 50);
        Assert.True(strike != null && strike.CarrierHullId == carrier.Id, $"a strike on Kamchatka's bases off her deck ({Describe(sim)})");
        LoadoutSpec loadout = sim.Catalog.Aircraft(strike.UnitIni).Loadout(strike.LoadoutName);
        Assert.True(BaseStrikes.StrikeLoadout(loadout.Name) && loadout.Weapons.Any(w => w.Value > 0 && sim.Catalog.Weapon(w.Key)?.Land == true), $"a strike loadout ({strike.UnitIni} {loadout.Name})");
        Assert.True(Ai(sim).StrikesToday.TryGetValue(Commander.BaseStrike, out DayStrikes bases) && bases.Flown == 1, "counted as the day's base strike");
    }

    // (C2: "no new raid is added to the day: a carrier only widens where a raid can come from") Two of red's groups held by spotters, both in her
    // reach: one fleet strike on the first day, plans every half hour to midnight (the 4 h gap lifted each time) bring no second; the next day's
    // once its earliest time is past. A peak in their region gives one more that day, as at a field.
    public static void CarrierRaidsKeepTheDailyLimit()
    {
        CampaignSim sim = BlueMaster();
        var (midway, first) = Scene(sim);
        TaskForce second = RhythmTests.AtSea(sim, RedGroups(sim)[1].Name, OpenFrom(sim, midway.Position, 250, 200, p => ClearOfBlue(sim, p, 150) && GeoPoint.DistanceNm(p, first.Position) > 100));
        SideAiState ai = Ai(sim);
        // (Each raid planned counted once; one not yet up is dropped after its plan, as if flown, so that it holds no places of her deck cycle.)
        var raids = new HashSet<int>();
        void Plan(DateTime when)
        {
            ai.LastStrike = default;
            PlanHeld(sim, when, Blue, first, second);
            foreach (AirMissionTask t in Air(sim).Where(t => t.Mission == AirMission.Strike && (t.TargetId == first.Id || t.TargetId == second.Id)))
                raids.Add(t.Id);
            ai.Tasks.RemoveAll(t => t is AirMissionTask { MoverId: 0 });
            foreach (PendingFlight p in sim.State.PendingFlights.Where(p => p.CarrierHullId != 0).ToList())
                sim.Deck.Cancel(p);
        }
        DateTime day = sim.State.Now;
        for (int i = 0; i < 6; i++)
            Plan(day.AddMinutes(30 * i));
        // (The day's one, and the game master's extras where they fall: a peak in their region, the lean's extra raid, Rhythm.ExtraStrikes, as at
        // a field.)
        int extra = Math.Max(Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, first.Position), Rhythm.ExtraStrikes(sim.State, ai, Commander.FleetStrike, second.Position));
        int flown = ai.StrikesToday[Commander.FleetStrike].Flown;
        Assert.True(raids.Count >= 1 && raids.Count == flown && raids.Count <= Commander.StrikesADay + extra,
                    $"the first day's fleet strikes each counted, within the day's ({raids.Count} raids, {flown} counted, {Commander.StrikesADay} + {extra} allowed)");
        int firstDay = raids.Count;
        // (Late the next day: past its earliest time and each group's 24 h since it was struck.)
        DateTime next = day.AddDays(1).AddHours(2.6);
        Assert.True(next.Date == day.Date.AddDays(1) && next > sim.AI.Commander.EarliestStrike(Blue, Commander.FleetStrike, next), "(the next day, its time come)");
        Plan(next);
        Assert.True(raids.Count == firstDay + 1 && ai.StrikesToday[Commander.FleetStrike].Flown == 1, $"the next day's at {next:HH:mm} ({raids.Count - firstDay})");
    }

    // (C1, "fields first") Blue's squadrons kept and red's group in reach of a field's anti-ship aircraft and of Midway: the raid is the field's
    // (Commander.Launch's own pick); her deck flies only where no field reaches.
    public static void AFieldFliesFirstWhereOneReaches()
    {
        CampaignSim sim = BlueMaster(squadrons: true);
        Squadron striker = sim.State.Squadrons.Where(s => s.SideId == Blue && sim.State.Base(s.BaseId)?.kind == BaseKind.AirBase
                                                           && s.Airframes.Any(a => a.Status == AirframeStatus.Ready && sim.Catalog.Aircraft(a.UnitIni).Loadouts.Any(l => AirRoles.For(l, AirRole.AntiShip, sim.Catalog))))
            .OrderBy(s => s.Id).First();
        GeoPoint field = sim.State.Position(sim.State.Base(striker.BaseId));
        TaskForce his = RhythmTests.AtSea(sim, RedGroups(sim)[0].Name, OpenFrom(sim, field, 200, 0, p => ClearOfBlue(sim, p, 150)));
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", OpenFrom(sim, his.Position, 200, 0, p => ClearOfBlue(sim, p, 120)));
        Spot(sim, his);
        PlanAt(sim, sim.State.Now);
        AirMissionTask raid = Air(sim).FirstOrDefault(t => t.Mission == AirMission.Strike && t.TargetId == his.Id);
        Assert.True(raid != null && raid.CarrierHullId == 0 && raid.SquadronId != 0, $"the field's raid, not hers ({Describe(sim)})");
        Assert.True(Decked(sim).Count == 0, "nothing off her deck");
    }

    // (C1) Her reach counts as a field's for the game master's planners: Rhythm.RaidHours (her place, the loadout's ready-up and the flight at
    // the type's cruise), FieldReaches and RaidToBeHad (a timed attack's raid arm, the lean's raid, the cripple's) where no field reaches; none
    // with her deck branch off, none past her aircraft's reach, none before the takeover.
    public static void ACarrierRaidCountsForRaidToBeHad()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim, 250);
        Rhythm rhythm = sim.AI.Rhythm;
        double? hours = rhythm.RaidHours(Blue, his.Position);
        Assert.True(hours is double h && h > 0 && h < 3 && rhythm.FieldReaches(Blue, his.Position) && rhythm.RaidToBeHad(Blue, Ai(sim), his),
                    $"her raid to be had at 250 nm ({hours})");
        Assert.True(rhythm.RaidHours(Blue, OpenFrom(sim, midway.Position, 1500, 0)) == null, "none 1,500 nm off her");
        sim.State.Now = sim.State.Now.AddMinutes(1);
        Commander.DeckRaids = false;
        try
        {
            Assert.True(rhythm.RaidHours(Blue, his.Position) == null && !rhythm.RaidToBeHad(Blue, Ai(sim), his), "switched off: none");
        }
        finally
        {
            Commander.DeckRaids = true;
        }
        CampaignSim before = BlueMaster(takenOver: false);
        var (_, hisBefore) = Scene(before, 250);
        Assert.True(before.AI.Rhythm.RaidHours(Blue, hisBefore.Position) == null, "none before the takeover");
    }

    // (My calls: "may be a combined attack's raid arm as an airfield is") Red's timed attack at Midway (East Asia played as blue), red's fields
    // emptied and its Minsk Group kept 60 nm off where he will be at the contact (the contact's time learnt from the same scene run once
    // before, the run being seeded; then from the attack's own ContactDue): the attack forms with its raid (RaidToBeHad: her Yak-38s), and at the
    // last plan in time the raid flies off her deck, outside every raid limit as a field's.
    // ((1.0.4, the statistics study's tuning: Rhythm.OpenOceanTurn, the submarines' arrivals in open ocean cut again to 1/4)
    // The scene has always leaned on the day's arrival at him: the Minsk Group, nearest him, is sent as the attack's surface arm, Keep strips
    // her tasks each plan, and the arrival drawn at the first plan is the arm that keeps the attack at two. In open ocean that arrival now
    // comes on one call in four, so the scene runs with the rule off: the deck's raid is what it shows.)
    public static void ACarrierFillsATimedAttacksAirArm()
    {
        bool rule = Rhythm.OpenOceanRuleOn;
        Rhythm.OpenOceanRuleOn = false;
        try
        {
            CarrierFillsATimedAttacksAirArm();
        }
        finally
        {
            Rhythm.OpenOceanRuleOn = rule;
        }
    }

    private static void CarrierFillsATimedAttacksAirArm()
    {
        double? learnt = null;
        for (int pass = 0; pass < 2; pass++)
        {
            TimedAttackTests.Scene s = TimedAttackTests.Arms(TimedAttackTests.Sea("CVBG Midway"), 1, boat: false);
            CampaignSim sim = s.Sim;
            SideAiState ai = TimedAttackTests.Ai(sim);
            sim.State.Squadrons.RemoveAll(q => q.SideId == Red);
            TaskForce minsk = RhythmTests.Group(sim, "Minsk Group");
            ai.Tasks.RemoveAll(t => t.MoverId == minsk.Id);
            Hull kiev = CarrierOf(sim, minsk);
            TimedAttack a = null;
            DateTime formed = default;
            // (Off where he will be at the contact: Rhythm.Reckoned, as AttackRaid asks RaidHours there.)
            void Keep()
            {
                double ahead = a != null && a.ContactDue != default ? (a.ContactDue - sim.State.Now).TotalHours
                    : learnt is double l && formed != default ? (formed.AddHours(l) - sim.State.Now).TotalHours : 0;
                RhythmTests.AtSea(sim, minsk.Name, OpenFrom(sim, Rhythm.Reckoned(s.His, Math.Max(0, ahead)), 60, (int)GeoPoint.BearingDeg(s.End, s.Start)));
                ai.Tasks.RemoveAll(t => t.MoverId == minsk.Id && !(t is AirMissionTask));
            }
            Keep();
            a = TimedAttackTests.Attack(s);
            formed = sim.State.Now;
            Assert.True(a.Raid, $"the attack formed with its raid: her Yak-38s ({a.RaidWhy})");
            int fleetFlown = ai.StrikesToday.TryGetValue(Commander.FleetStrike, out DayStrikes f0) ? f0.Flown : 0;
            DateTime start = sim.State.Now;
            InterceptTask arm = Rhythm.ArmTasks(ai, a).Single();
            for (int i = 1; i <= 16 && a.RaidFlown == default && a.Raid && (pass == 1 || a.ContactDue == default); i++)
            {
                if (arm.HoldAt is GeoPoint hold)
                    s.Surface[0].Position = hold;
                sim.State.Now = start.AddMinutes(30 * i);
                Keep();
                TimedAttackTests.PlanAt(sim, sim.State.Now);
            }
            if (pass == 0)
            {
                Assert.True(a.ContactDue != default, $"(the contact reckoned in the first run: {a.Why}; raid {a.Raid} {a.RaidWhy}, arm tasks {Rhythm.ArmTasks(ai, a).Count}, "
                                                     + $"arrivals for it {ai.Arrivals.Count(x => x.AttackId == a.Id)}, left {a.Left.Count}, formed {a.FormedAt:ddHHmm}, now {sim.State.Now:ddHHmm})");
                learnt = (a.ContactDue - formed).TotalHours;
                continue;
            }
            Check(s, sim, ai, a, minsk, kiev, start, fleetFlown);
        }
    }

    private static void Check(TimedAttackTests.Scene s, CampaignSim sim, SideAiState ai, TimedAttack a, TaskForce minsk, Hull kiev, DateTime start, int fleetFlown)
    {
        double left = Math.Max(0, (a.ContactDue - sim.State.Now).TotalHours);
        Assert.True(a.RaidFlown != default, $"the raid flew ({a.RaidWhy}; contact {a.ContactDue} at {sim.State.Now}; Minsk at sea {minsk.AtSea} {GeoPoint.DistanceNm(minsk.Position, Rhythm.Reckoned(s.His, left)):0} nm off his reckoned place, "
                                            + $"decks {Commander.RaidDecks(sim.State, sim.Catalog, sim.Deck, sim.Weather, Red).Count()}, reach there {sim.AI.Rhythm.RaidHours(Red, Rhythm.Reckoned(s.His, left))}; {Describe(sim, Red)})");
        AirMissionTask raid = Air(sim, Red).FirstOrDefault(t => t.Mission == AirMission.Strike && t.TargetId == s.His.Id);
        Assert.True(raid != null && raid.CarrierHullId == kiev.Id && raid.UnitIni == "wp_yak-38", $"off {kiev.Name}'s deck ({Describe(sim, Red)})");
        int fleetNow = ai.StrikesToday.TryGetValue(Commander.FleetStrike, out DayStrikes f1) && f1.Day == start.Date ? f1.Flown : fleetFlown;
        Assert.True(fleetNow == fleetFlown, "outside the day's limits, as a field's");
    }

    // East Asia played as blue (red's game master taken over), red's fields emptied, Minsk Group at sea in red's waters 250 nm from every base,
    // blue's strongest surface group 120 nm from her: within her Yak-38s' reach (a third of their 500 nm rolling off her deck).
    private static (CampaignSim Sim, TaskForce Minsk, TaskForce His) KievScene()
    {
        CampaignSim sim = RhythmTests.EastAsia();
        sim.State.Now = sim.State.Now.Date.AddHours(21);
        sim.State.Squadrons.RemoveAll(q => q.SideId == Red);
        TaskForce minsk = RhythmTests.Group(sim, "Minsk Group");
        RhythmTests.Ai(sim).Tasks.RemoveAll(t => t.MoverId == minsk.Id);
        GeoPoint at = RhythmTests.RedWaters(sim, clearNm: 250).At;
        RhythmTests.AtSea(sim, minsk.Name, at);
        TaskForce his = RhythmTests.AtSea(sim, RedGroups(sim, Blue)[0].Name, OpenFrom(sim, at, 120, 0));
        return (sim, minsk, his);
    }

    // (C1: "a Kiev with jets included") Minsk Group 120 nm from blue's group held by a spotter: a raid of her Yak-38s in their anti-ship loadout off
    // her deck.
    public static void AKievRaidsWithHerYaks()
    {
        var (sim, minsk, his) = KievScene();
        Hull kiev = CarrierOf(sim, minsk);
        PlanHeld(sim, sim.State.Now, Red, his);
        AirMissionTask raid = Air(sim, Red).FirstOrDefault(t => t.Mission == AirMission.Strike && t.TargetId == his.Id);
        Assert.True(raid != null && raid.CarrierHullId == kiev.Id && raid.UnitIni == "wp_yak-38" && AirRoles.Of(raid.LoadoutName) == AirRole.AntiShip,
                    $"her Yak-38s at {his.Name} ({Describe(sim, Red)}; reach {sim.AI.Rhythm.RaidHours(Red, his.Position)})");
    }

    // ("Strikes only (no patrols on the map)") Midway at sea a day, red's groups about her, held and not: every mission off her deck is a raid or
    // its spotter; never a search, a patrol, cover, an interception or an escort (the escort StrikeAt asks for is a field's or none). With the
    // mission filter off, her escort flies off her deck.
    public static void ACarrierNeverFliesASearchOrPatrol()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim);
        TaskForce second = RhythmTests.AtSea(sim, RedGroups(sim)[1].Name, OpenFrom(sim, midway.Position, 300, 200, p => ClearOfBlue(sim, p, 150)));
        var seen = new HashSet<string>();
        DateTime start = sim.State.Now;
        for (int i = 0; i < 48; i++)
        {
            if (i % 6 == 0)
                Spot(sim, his);
            PlanAt(sim, start.AddMinutes(30 * i));
            foreach (AirMissionTask t in Decked(sim))
                seen.Add(t.Mission.ToString());
        }
        Assert.True(seen.Contains("Strike"), $"(her raids: {string.Join(",", seen)})");
        Assert.True(seen.All(m => m is "Strike" or "StrikeBase" or "Spot"), $"only raids and spotters off her deck: {string.Join(",", seen)}");

        // (Commander.Launch asked as its callers ask it, a probe, no field's squadron left: only a raid or a spotter may come off her deck.)
        CampaignSim ask = BlueMaster();
        var (_, target) = Scene(ask);
        PlanAt(ask, ask.State.Now);
        var launch = typeof(Commander).GetMethod("Launch", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        SideView view = ask.AI.View(Blue);
        bool Asks(AirRole role, AirMission mission) =>
            (bool)launch.Invoke(ask.AI.Commander, new object[] { view, Ai(ask), role, target.Position, 2, mission, target.Id, false, null, null, 0, null, true });
        Assert.True(Asks(AirRole.AntiShip, AirMission.Strike) && Asks(AirRole.Recon, AirMission.Spot), "(a raid and a spotter may)");
        foreach (var (role, mission) in new[] { (AirRole.AirSuperiority, AirMission.Escort), (AirRole.AirSuperiority, AirMission.Cap), (AirRole.AirSuperiority, AirMission.Intercept),
                                               (AirRole.AirSuperiority, AirMission.Cover), (AirRole.Asw, AirMission.Search), (AirRole.Recon, AirMission.Search) })
            Assert.True(!Asks(role, mission), $"no {mission} ({role}) off her deck");
    }

    // (B1: "she sends her own search aircraft first as the raid's spotter") Red's group 250 nm from Midway held by nothing of blue's: a spotter off
    // her deck (her S-3A, a patrol type; with no recon or patrol type aboard her E-2C), no raid yet; once it holds him the raid follows. A carrier
    // with neither (a Kiev's Yak-38s only): no spotter and no raid.
    public static void HerSearchAircraftSpotsWhenNothingSeesHim()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim);
        Hull carrier = CarrierOf(sim, midway);
        PlanAt(sim, sim.State.Now);
        AirMissionTask spotter = Air(sim).FirstOrDefault(t => t.Mission == AirMission.Spot && t.TargetId == his.Id);
        Assert.True(spotter != null && spotter.CarrierHullId == carrier.Id && !Air(sim).Any(t => t.Mission == AirMission.Strike && t.TargetId == his.Id),
                    $"her spotter first, no raid ({Describe(sim)})");
        AircraftSpec type = sim.Catalog.Aircraft(spotter.UnitIni);
        Assert.True(AirRoles.Of(spotter.LoadoutName) == AirRole.Recon || type.Roles.Contains("MPA"), $"a recon or patrol type of her wing ({spotter.UnitIni} {spotter.LoadoutName})");
        Ai(sim).LastStrike = default;
        PlanHeld(sim, sim.State.Now.AddMinutes(30), Blue, his);
        Assert.True(Air(sim).Any(t => t.Mission == AirMission.Strike && t.TargetId == his.Id && t.CarrierHullId == carrier.Id), $"held, the raid follows ({Describe(sim)})");

        // (No recon or patrol type launchable aboard: her E-2C.)
        CampaignSim aew = BlueMaster();
        var (midway2, his2) = Scene(aew);
        Hull carrier2 = CarrierOf(aew, midway2);
        ShipSpec spec = aew.Catalog.Ship(carrier2.UnitIni);
        foreach (CarrierAir.DeckType w in aew.Deck.Wing(carrier2).Where(w => w.Launchable > 0 && aew.Catalog.Aircraft(w.Type) is AircraftSpec a
                                                                              && (a.Roles.Contains("MPA") || a.Loadouts.Any(l => AirRoles.Of(l.Name) == AirRole.Recon))))
            CarrierWings.Take(spec, carrier2, w.Type, w.Launchable);
        PlanAt(aew, aew.State.Now);
        AirMissionTask e2 = Air(aew).FirstOrDefault(t => t.Mission == AirMission.Spot && t.TargetId == his2.Id);
        Assert.True(e2 != null && e2.CarrierHullId == carrier2.Id && CarrierAir.IsAew(aew.Catalog.Aircraft(e2.UnitIni)), $"her E-2C as the spotter ({Describe(aew)})");

        // (A Kiev: nothing to spot with.)
        var (kiev, _, blueGroup) = KievScene();
        PlanAt(kiev, kiev.State.Now, Red);
        Assert.True(!Air(kiev, Red).Any(t => t.TargetId == blueGroup.Id && t.CarrierHullId != 0), $"a Kiev: no spotter, no raid ({Describe(kiev, Red)})");
    }

    // (B1: "a real flight on the map he can detect and shoot down") Her spotter up: a flight of blue's on the map, not unarmed, shadowing him; it
    // makes no contact of its own (Battles.PassingBy, as a field's spotter), but in her raid's battle with him it is one of blue's aircraft in the
    // fight (Battles.JoinsTheFight: its raid's target in the contact), so his fighters and missiles can shoot it down there; the battle fought,
    // what it lost comes off her wing. Her carrier comes into that battle too, wherever she is (the rule for both sides).
    public static void HerSpotterCanBeShotDown()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim, 200);
        Hull carrier = CarrierOf(sim, midway);
        ShipSpec deck = sim.Catalog.Ship(carrier.UnitIni);
        PlanAt(sim, sim.State.Now);
        AirMissionTask spotter = Air(sim).First(t => t.Mission == AirMission.Spot && t.TargetId == his.Id);
        for (int i = 0; i < 18 && spotter.MoverId == 0; i++)
            Step(sim);
        Flight eye = sim.State.Flights.FirstOrDefault(f => f.Id == spotter.MoverId);
        Assert.True(eye != null && eye.SideId == Blue && eye.CarrierHullId == carrier.Id && !eye.Unarmed, $"her spotter on the map ({spotter.MoverId}; {Describe(sim)})");
        var (raid, strike) = RaidUp(sim, his, carrier);
        Assert.True(strike != null && sim.State.Flights.Contains(eye), $"(her raid up behind her spotter: {Describe(sim)})");
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Midpoint(his.Position, strike.Position), At = sim.State.Now, PlayerSideId = Red, EnemySideId = Blue };
        engagement.Ranges = sim.Battles.RangesAt(engagement.Point);
        engagement.Contacts.Add(his);
        engagement.Contacts.Add(strike);
        List<Mover> blue = sim.Battles.InReach(engagement, Blue);
        Assert.True(blue.Contains(eye) && blue.Contains(strike) && blue.Contains(midway), $"her spotter, her raid and she in its battle ({string.Join(", ", blue.Select(m => m.Name))})");
        var deployment = new Deployment();
        deployment.TaskForces.Add(his);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(plan.Units.Any(u => u.Flight == eye && u.SideId == Blue), "her spotter one of blue's aircraft in the fight");
        var before = new Dictionary<string, int> { [eye.UnitIni] = CarrierWings.LostOf(sim.State, deck, carrier, eye.UnitIni), [strike.UnitIni] = CarrierWings.LostOf(sim.State, deck, carrier, strike.UnitIni) };
        var took = new Dictionary<Flight, int> { [eye] = eye.Airframes.Count, [strike] = strike.Airframes.Count };
        ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(engagement)));
        foreach (Flight f in took.Keys)
        {
            int down = took[f] - (sim.State.Flights.Contains(f) ? f.Airframes.Count : 0);
            int lost = CarrierWings.LostOf(sim.State, deck, carrier, f.UnitIni) - before[f.UnitIni];
            Assert.True(lost >= down, $"{f.Name}: what was shot down came off her wing ({down} down, her {f.UnitIni} lost {before[f.UnitIni]} -> +{lost})");
        }
    }

    // --- C3: the weather and her deck ----------------------------------------------------------------------------------------------

    // (C3: "weather (package W) and a closed deck stop her launches as they stop his") Sea state 8 over Midway: no raid and no spotter off her
    // deck, red's group held all the same; the deck open again (sea state 4), the raid. With the deck test switched off, a raid planned under
    // the closed deck (it would wait armed: AirOperations.LaunchRefused).
    public static void AClosedDeckLaunchesNothing()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim);
        GeoPoint deck = midway.Position;
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, deck) < 60 ? new WeatherSample { Point = p, Utc = utc, SeaState = 8 } : new WeatherSample { Point = p, Utc = utc };
        PlanHeld(sim, sim.State.Now, Blue, his);
        Assert.True(sim.Weather.DeckClosed(midway) && Decked(sim).Count == 0, $"her deck closed: nothing off it ({Describe(sim)})");
        sim.Weather.Sample = (p, utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 4 };
        midway.Position = deck;
        Ai(sim).Tasks.RemoveAll(t => t.MoverId == midway.Id);
        Ai(sim).LastStrike = default;
        PlanHeld(sim, sim.State.Now.AddMinutes(30), Blue, his);
        Assert.True(Air(sim).Any(t => t.Mission == AirMission.Strike && t.TargetId == his.Id && t.CarrierHullId != 0), $"open again: her raid ({Describe(sim)})");
    }

    // (C3, the weather recall both sides already have: WeatherEffects.CarrierFlight) Her raid up and her deck closing behind it: recalled to her,
    // holding off her (no landing on the closed deck); open again, it lands aboard.
    public static void HerRaidIsRecalledWhenHerDeckCloses()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim, 400);
        Hull carrier = CarrierOf(sim, midway);
        var (raid, up) = RaidUp(sim, his, carrier);
        Assert.True(up != null, $"(her raid up: {Describe(sim)})");
        sim.Weather.Sample = (p, utc) => GeoPoint.DistanceNm(p, midway.Position) < 60 ? new WeatherSample { Point = p, Utc = utc, SeaState = 8 } : new WeatherSample { Point = p, Utc = utc };
        Step(sim);
        Assert.True(up.Returning && up.WeatherRecalled, $"recalled to her ({up.ReturnReason})");
        for (int i = 0; i < 6; i++)
            Step(sim);
        Assert.True(sim.State.Flights.Contains(up) && up.CarrierHullId == carrier.Id, $"holding off her closed deck, not landed ({up.ReturnReason})");
        sim.Weather.Sample = (p, utc) => new WeatherSample { Point = p, Utc = utc };
        DateTime opened = sim.State.Now;
        // (The game's steps of a minute at most, CampaignSim.MaxStepSeconds: at ten-minute steps a flight chasing her as she sails home at 6x
        // her speed reaches each meet point while she is 8 nm on, beyond AirOperations.LandingNm.)
        for (int i = 0; i < 300 && sim.State.Flights.Contains(up); i++)
            Step(sim, 1);
        Assert.True(!sim.State.Flights.Contains(up) && up.CarrierHullId == carrier.Id && !sim.State.Squadrons.Any(q => q.DetachedFromHullId == carrier.Id),
                    $"landed aboard her once it opened ({(sim.State.Flights.Contains(up) ? $"still up, {GeoPoint.DistanceNm(up.Position, midway.Position):0} nm off, {up.ReturnReason}, returning {up.Returning} route {up.Route.Count} "
                                                                                          + $"end {(up.Route.Count > 0 ? GeoPoint.DistanceNm(up.Route[^1].Point, midway.Position) : -1):0.0} nm off her, closed {sim.Weather.DeckClosed(midway)}, recalled {up.WeatherRecalled}, holds {up.HoldsOverCarrier}, "
                                                                                          + $"her route {midway.Route.Count} at sea {midway.AtSea}, mission {up.Mission?.Kind}, disengaged {sim.State.Disengaged.Any(d => d.WithdrawingId == up.Id)}, "
                                                                                          + $"speed {up.SpeedKnots:0} kn, hers {Movement.MapKnots(midway):0} kn on the map, real {midway.AtRealSpeed}, fuel {up.FuelNm:0}, now {sim.State.Now:HH:mm} from {opened:HH:mm}, "
                                                                                          + $"fought {string.Join(",", sim.State.Fought.Select(f => $"{f.A}-{f.B}"))} disengaged {string.Join(",", sim.State.Disengaged.Select(d => $"{d.A}-{d.B}/{d.WithdrawingId}"))} up {up.Id} her {midway.Id}" : "gone")})");
    }

    // (C1: "not in a fight") Midway withdrawing from a contact (Battles.Withdraw's disengagement): nothing off her deck meanwhile.
    public static void AWithdrawingCarrierLaunchesNothing()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim);
        sim.State.Disengaged.Add(new Disengagement { A = midway.Id, B = his.Id, Until = sim.State.Now.AddHours(2), WithdrawingId = midway.Id, WithdrawTo = midway.Position });
        Spot(sim, his);
        PlanAt(sim, sim.State.Now);
        Assert.True(Decked(sim).Count == 0, $"withdrawing: nothing off her deck ({Describe(sim)})");
    }

    // --- C0's paths ----------------------------------------------------------------------------------------------------------------

    // (C0: the deck cycle) A raid and a base strike off her deck in one plan never take more places than her deck cycle (CarrierAir.CycleOf:
    // Midway's 6 an hour), arming or planned.
    public static void TheDeckCycleHolds()
    {
        CampaignSim sim = BlueMaster();
        GeoPoint field = sim.State.Position(sim.State.Base("yelizovo"));
        TaskForce midway = RhythmTests.AtSea(sim, "CVBG Midway", OpenFrom(sim, field, 300, 90, p => ClearOfBlue(sim, p, 300)));
        Hull carrier = CarrierOf(sim, midway);
        TaskForce his = RhythmTests.AtSea(sim, RedGroups(sim)[0].Name, OpenFrom(sim, midway.Position, 200, 180, p => ClearOfBlue(sim, p, 150)));
        Spot(sim, his);
        PlanAt(sim, sim.State.Now);
        int planned = Decked(sim).Where(t => !t.Launched).Sum(t => t.Count) + sim.State.PendingFlights.Where(p => p.CarrierHullId == carrier.Id).Sum(p => p.Airframes.Count);
        Assert.True(Decked(sim).Count >= 1 && planned <= CarrierAir.CycleOf(carrier), $"within her cycle: {planned} of {CarrierAir.CycleOf(carrier)} ({Describe(sim)})");
        Step(sim);
        Assert.True(sim.Deck.CycleUsed(carrier) <= CarrierAir.CycleOf(carrier), $"arming within her cycle ({sim.Deck.CycleUsed(carrier)})");
    }

    // (C0: home on her) Her raid up, Midway sailing on 300 nm; the raid called home: it flies to where she is and lands aboard, her wing whole
    // again (nothing lost, nothing aloft), the mission over.
    public static void TheRaidLandsBackAboardAsSheSails()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim, 350);
        Hull carrier = CarrierOf(sim, midway);
        int full = sim.Deck.Wing(carrier).Sum(w => w.Full), lost = sim.Deck.Wing(carrier).Sum(w => w.Lost);
        var (raid, up) = RaidUp(sim, his, carrier);
        Assert.True(up != null, $"(her raid up: {Describe(sim)})");
        sim.Orders.SetCourse(midway, OpenFrom(sim, midway.Position, 300, 270), append: false, enterPort: false);
        Step(sim);
        sim.Air.ReturnToBase(up, "test");
        for (int i = 0; i < 60 && sim.State.Flights.Contains(up); i++)
            Step(sim);
        // ((1.0.1, game master takeover, package 3) What is still aloft is only another mission of hers flown since (the timed attack the game
        // master forms at him with its own raid, as its idle groups now go home free for the share): every aircraft of hers aboard or in a flight
        // of hers up, none lost.)
        int upNow = sim.State.Flights.Where(f => f.CarrierHullId == carrier.Id).Sum(f => f.Airframes.Count);
        Assert.True(!sim.State.Flights.Contains(up) && sim.Deck.Wing(carrier).Sum(w => w.Aloft) == upNow && sim.Deck.Wing(carrier).Sum(w => w.Lost) == lost,
                    $"landed aboard her, her wing whole ({sim.Deck.Wing(carrier).Sum(w => w.Aboard)} of {full} aboard, {upNow} up on another mission; {Describe(sim)})");
        PlanAt(sim, sim.State.Now.AddMinutes(30));
        Assert.True(!Air(sim).Contains(raid), "its mission over");
    }

    // (C0: lost with her) Her raid up and Midway sunk (her group gone): the flight is lost, its mission with it.
    public static void HerFlightsAreLostWithHer()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim, 350);
        Hull carrier = CarrierOf(sim, midway);
        var (raid, up) = RaidUp(sim, his, carrier);
        Assert.True(up != null, $"(her raid up: {Describe(sim)})");
        string told = sim.Deck.LoseFlights(carrier);
        sim.State.TaskForces.Remove(midway);
        Step(sim);
        Assert.True(told != null && !sim.State.Flights.Any(f => f.CarrierHullId == carrier.Id) && !Air(sim).Contains(raid), $"lost with her ({told})");
    }

    // (C0: a battle) Her raid arming on her deck when Midway is in a battle: stood down (CarrierAir.StandDown, both sides), the aircraft and their
    // weapons back aboard, the mission dropped at its next look (its pending flight gone), never up.
    public static void HerArmingRaidStandsDownInABattle()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim);
        Hull carrier = CarrierOf(sim, midway);
        Spot(sim, his);
        PlanAt(sim, sim.State.Now);
        AirMissionTask raid = Air(sim).First(t => t.Mission == AirMission.Strike && t.CarrierHullId == carrier.Id);
        var context = new AiContext { State = sim.State, Air = sim.Air, Orders = sim.Orders, Catalog = sim.Catalog, Ai = Ai(sim) };
        raid.Execute(context);
        Assert.True(raid.Launched && sim.State.PendingFlights.Any(p => p.Id == raid.PendingId), "(arming on her deck)");
        int aboard = sim.Deck.Wing(carrier).Sum(w => w.Aboard);
        sim.Deck.StandDown(midway);
        Assert.True(!sim.State.PendingFlights.Any(p => p.CarrierHullId == carrier.Id) && sim.Deck.Wing(carrier).Sum(w => w.Aboard) == aboard + raid.Count, "stood down, back aboard");
        Assert.True(!raid.Execute(context), "its mission dropped");
    }

    // (C0: her course) A raid's or spotter's course near her deck is flown clear of it (AirMissionTask.DeckClear, as the player's commanders'),
    // not taken as "land aboard" by Orders.SetCourse; a field's enemy flight's course as before.
    public static void HerFlightsCourseClearsHerDeck()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim, 350);
        Hull carrier = CarrierOf(sim, midway);
        var (_, up) = RaidUp(sim, his, carrier);
        Assert.True(up != null, $"(her raid up: {Describe(sim)})");
        var context = new AiContext { State = sim.State, Air = sim.Air, Orders = sim.Orders, Catalog = sim.Catalog };
        GeoPoint near = GeoPoint.Offset(midway.Position, 45, 3);
        GeoPoint clear = AirMissionTask.DeckClear(context, up, near);
        Assert.True(GeoPoint.DistanceNm(clear, midway.Position) > AirOperations.SnapToFieldNm, $"flown clear of her deck ({GeoPoint.DistanceNm(clear, midway.Position):0.0} nm)");
    }

    // (C0: in port) Her raid up and Midway sent into Yokosuka: she enters, and her flight lands aboard her there; nothing left aloft.
    public static void HerRaidLandsAboardHerInPort()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim, 350);
        Hull carrier = CarrierOf(sim, midway);
        var (_, up) = RaidUp(sim, his, carrier);
        Assert.True(up != null, $"(her raid up: {Describe(sim)})");
        midway.Position = OpenFrom(sim, sim.State.Position(sim.State.Base("yokosuka")), 40, 150);
        midway.Route.Clear();
        GameMasterWorlds.Home(sim, midway);
        sim.Air.ReturnToBase(up, "test");
        for (int i = 0; i < 80 && sim.State.Flights.Contains(up); i++)
            Step(sim);
        Assert.True(!sim.State.Flights.Contains(up) && sim.Deck.Wing(carrier).Sum(w => w.Aloft) == 0, $"landed aboard her in port ({up.Position}, {GeoPoint.DistanceNm(up.Position, midway.Position):0} nm)");
    }

    // (C0: who) Never for the player's commanders or the allied AI, never before the takeover: blue's carrier refuses a launch before (CarrierAir.
    // LaunchRefused) and nothing goes off her deck at its plan; after the takeover she may; the player's carriers as before (his own, his
    // commanders' FlyDeck) and never the game master's (Rhythm.RunsFor of his side false).
    public static void NeverForThePlayersCommandersOrTheAlliedAI()
    {
        CampaignSim sim = BlueMaster(takenOver: false);
        var (midway, his) = Scene(sim);
        Hull carrier = CarrierOf(sim, midway);
        Spot(sim, his);
        Assert.True(sim.Deck.LaunchRefused(carrier) != null, "before the takeover she launches nothing on the map");
        PlanAt(sim, sim.State.Now);
        Assert.True(Decked(sim).Count == 0, $"nothing off her deck before the takeover ({Describe(sim)})");
        Ai(sim).TakenOver = true;
        Assert.True(sim.Deck.LaunchRefused(carrier) == null, "taken over, she may");
        TaskForce mine = sim.State.TaskForces.First(t => t.SideId == Red && t.Ships.Any(h => CarrierAir.IsCarrier(sim.Catalog, sim.Catalog.Ship(h.UnitIni), h)));
        mine = RhythmTests.AtSea(sim, mine.Name, OpenFrom(sim, his.Position, 100, 0));
        Assert.True(sim.Deck.LaunchRefused(CarrierOf(sim, mine)) == null && !Rhythm.RunsFor(sim.State, Red), $"his own carrier as before ({mine.Name}); his side never the game master's");

        // (A campaign whose enemy is not the game master's ("gameMaster": false, today's AI): never, taken over or not.)
        CampaignSim old = GameMasterWorlds.Start("pacific_1985_red_tide", Red, d => d.ai.gameMaster = false);
        old.AI.Memory(Blue).TakenOver = true;
        old.State.Now = old.State.Now.Date.AddHours(21);
        old.State.Squadrons.RemoveAll(s => s.SideId == Blue);
        foreach (TaskForce t in old.State.TaskForces.Where(t => t.AtSea).ToList())
            GameMasterWorlds.Home(old, t);
        var (oldMidway, oldHis) = Scene(old);
        PlanHeld(old, old.State.Now, Blue, oldHis);
        Assert.True(old.Deck.LaunchRefused(CarrierOf(old, oldMidway)) != null && Decked(old).Count == 0, $"today's AI: nothing off her deck ({Describe(old)})");
    }

    // (Save and reload) Her raid planned, saved and loaded into a new game: the raid arms off her deck and takes off from her as it would have.
    public static void ACarrierRaidCrossesASave()
    {
        CampaignSim sim = BlueMaster();
        var (midway, his) = Scene(sim);
        Hull carrier = CarrierOf(sim, midway);
        Spot(sim, his);
        PlanAt(sim, sim.State.Now);
        AirMissionTask raid = Air(sim).First(t => t.Mission == AirMission.Strike && t.CarrierHullId == carrier.Id);
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.id });
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        var again = new CampaignSim(loaded, GameMasterWorlds.Nav("pacific_1985_red_tide"), sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        AirMissionTask kept = again.AI.Memory(Blue).Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Id == raid.Id);
        Assert.True(kept != null && kept.CarrierHullId == carrier.Id && kept.Callsign == raid.Callsign, "the raid kept, off her deck");
        for (int i = 0; i < 18 && kept.MoverId == 0; i++)
            Step(again);
        Flight up = again.State.Flights.FirstOrDefault(f => f.Id == kept.MoverId);
        Assert.True(up != null && up.CarrierHullId == carrier.Id && up.SideId == Blue, $"up from her deck after the load ({Describe(again)})");
    }
}
