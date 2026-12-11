using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve 10c) ASW aircraft find, fly over and drop;
// carrier flights rearm and strike again; a carrier group holds at range. On the 1985 snapshot (SnapshotCatalog), seeded.
internal static class AutoResolve10dTests
{
    private static SnapshotCatalog _catalog;
    private static SnapshotCatalog Catalog => _catalog ??= SnapshotCatalog.Load(1985);
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private const string B = "blue", R = "red";
    private static readonly GeoPoint Here = new GeoPoint(20, 130);

    // A plan at places: each group (its id) at a bearing and distance from Here, every ship radiating, nations set.
    private static BattlePlan AtSea(string player, params (string Side, int Group, double Bearing, double Nm, string[] Ships)[] groups)
    {
        var builder = new PlanBuilder(Catalog, player);
        foreach (var g in groups)
            foreach (string ini in g.Ships)
            {
                builder.Ships(g.Side, ini);
                BattleUnit unit = builder.Plan.Units[builder.Plan.Units.Count - 1];
                unit.GroupId = g.Group;
                unit.Position = g.Nm <= 0 ? Here : GeoPoint.Offset(Here, g.Bearing, g.Nm);
                unit.Nation = g.Side == B ? "US" : "USSR";
            }
        return builder.Plan;
    }

    // A Kitty Hawk and a Ticonderoga `nm` off a shore held by an SA-8 launcher, two ZSU-57s and sixteen T-72s (units ashore never break off,
    // nor can they hurt the ships: a long battle for her strike flights), `hull` her own if given.
    private static BattlePlan Ashore(double nm, Action<Hull> hull = null) =>
        new PlanBuilder(Catalog).Ships(B, "usn_cv_kitty_hawk", 1, hull).Ships(B, "usn_cg_ticonderoga").Land(R, "wp_sa-8_launcher").Land(R, "wp_zsu-57", 2).Land(R, "wp_mbt_t-72a", 16)
            .With(p =>
            {
                foreach (BattleUnit u in p.Units)
                {
                    u.GroupId = u.SideId == B ? 1 : 2;
                    u.Position = u.SideId == B ? Here : GeoPoint.Offset(Here, 90, nm);
                    u.Nation = u.SideId == B ? "US" : "USSR";
                }
            }).Plan;

    // Frames of a watched run to its end.
    private static List<BandFrame> Watch(BattlePlan plan, int seed, ViewerOrders orders = null)
    {
        ExchangeSteps steps = WeaponExchange.Start(plan, Catalog, seed, orders ?? new ViewerOrders());
        var frames = new List<BandFrame>();
        while (!steps.Done)
            frames.Add(steps.Next());
        return frames;
    }

    // --- 1. ASW aircraft find, fly over, drop ---------------------------------------------------------------------------------------

    // The big convoy battle (a P-3C over 12 merchants and 4 escorts with their helicopters, 3 submarines 20-40 nm ahead): every ASW attack by
    // an aircraft is made from on top of the submarine (the aircraft's datum after the band is the last submarine it dropped on, 0 nm from it,
    // Dropped), and no aircraft is said to have dropped without an attack of its own in the band.
    public static void AswAircraftDropFromOnTopOfTheSubmarine()
    {
        BattlePlan plan = Big("big-convoy");
        int drops = 0;
        for (int seed = 0; seed < 30; seed++)
        {
            List<BandFrame> frames = Watch(plan, seed);
            for (int i = 1; i < frames.Count; i++)
            {
                BandFrame before = frames[i - 1], frame = frames[i];
                // (The last frame, Done, pictures the last band again: nothing fought since the frame before.)
                if (frame.Round < 0 || frame.Done && frame.Round == before.Round)
                    continue;
                List<LogSalvo> band = frame.Log.Salvos.Skip(before.Salvos).Take(frame.Salvos - before.Salvos).ToList();
                foreach (FrameUnit air in frame.Units.Where(u => u.Kind == BattleUnitKind.Aircraft))
                {
                    List<LogSalvo> asw = band.Where(s => s.Phase == LogPhase.Asw && s.Shooter == air.LogId).ToList();
                    Assert.True(asw.Count > 0 == air.Dropped, $"seed {seed}, band {frame.Round}: aircraft {air.LogId} dropped {air.Dropped} with {asw.Count} attacks");
                    if (asw.Count == 0)
                        continue;
                    drops += asw.Count;
                    Assert.True(air.Datum == asw.Last().Aim && air.DatumNm == 0 && frame.Log.Units[air.Datum].Kind == BattleUnitKind.Submarine,
                                $"seed {seed}, band {frame.Round}: aircraft {air.LogId} over {air.Datum} ({air.DatumNm} nm), its last attack at {asw.Last().Aim}");
                }
            }
        }
        Assert.True(drops > 100, $"ASW attacks by aircraft: {drops}");
    }

    // A datum a side holds but the aircraft doesn't: flown to at its transit speed (a helicopter's 120 kn at most: the game gives helicopters no
    // cruise speed, the reader's default is Mach 0.8), what doesn't fit the half hour flown in the next band.
    public static void ADatumTakesItsFlightTime()
    {
        WeaponExchange.Unit Air(string ini) => new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, Virtual = true, AircraftIni = ini, Helicopter = Catalog.Aircraft(ini).Helicopter };
        Assert.True(WeaponExchange.TransitKnots(Air("usn_sh-3h"), Catalog) == WeaponExchange.HelicopterKnots, "an SH-3H transits at 120 kn");
        Assert.True(Math.Abs(WeaponExchange.TransitKnots(Air("usn_s-3a"), Catalog) - 350.676) < 1e-6, "an S-3A at its cruise");
        Assert.True(WeaponExchange.TransitLeftNm(100, 120) == 40 && WeaponExchange.TransitLeftNm(100, 350.676) == 0, "100 nm: a helicopter 40 short after the half hour, an S-3A there");
    }

    // (The buoy credit.) A buoy-laying aircraft searches a pattern's 20 nm of its barrier leg for each 8
    // buoys while they last: 24 buoys over a 100 nm leg search 60 nm and leave none; a dipping helicopter makes 2 x its sonar's reach a hop
    // with a 10 min dip after each (an SH-3H, 10.8 nm at 120 kn: about 31 nm a half hour; a Ka-27, 3.2 nm: about 14.7).
    public static void BuoysAndDipsSearchTheirLeg()
    {
        LoadoutSpec asw = Catalog.Aircraft("usn_s-3a").Loadouts.First(l => l.Name == "ASW");
        string buoy = asw.Weapons.Keys.First(k => Catalog.Weapon(k)?.Category == AmmoCategory.Sonobuoy);
        var s3 = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, Virtual = true, AircraftIni = "usn_s-3a" };
        s3.Load(buoy, 24, 24);
        double covered = WeaponExchange.LegCover(s3, 100, 0, Catalog.Weapon);
        Assert.True(Math.Abs(covered - 60) < 1e-9 && s3.Magazine[buoy] == 0, $"24 buoys over 100 nm: {covered:0.#} nm searched, {s3.Magazine[buoy]} left");
        s3.Magazine[buoy] = 40;
        Assert.True(Math.Abs(WeaponExchange.LegCover(s3, 30, 1, Catalog.Weapon) - 30) < 1e-9 && s3.Magazine[buoy] == 24, "a 30 nm leg: two patterns, 16 buoys");
        Assert.True(Math.Abs(WeaponExchange.DipLegNm(10.8, 120) - 31.0) < 0.2 && Math.Abs(WeaponExchange.DipLegNm(3.24, 120) - 14.7) < 0.2,
                    $"dips: {WeaponExchange.DipLegNm(10.8, 120):0.0} and {WeaponExchange.DipLegNm(3.24, 120):0.0} nm a band");
    }

    // A flight armed again on her deck starts its barrier anew from its group's screen: no datum, no station,
    // nothing flown out.
    public static void ARearmedFlightStartsItsBarrierAnew()
    {
        var s3 = new WeaponExchange.Unit
        {
            Kind = WeaponExchange.Kind.Aircraft, Virtual = true, AircraftIni = "usn_s-3a", Left = true, Struck = true, PatrolNm = 80, CoveredNm = 60, HasStation = true,
            StationX = 80, StationY = 3, LegX = 40, LegY = 1, Datum = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Submarine }, DatumNm = 12, DatumBand = 3,
        };
        WeaponExchange.NewSortie(s3);
        Assert.True(!s3.Left && !s3.Struck && s3.Datum == null && s3.DatumNm == 0 && s3.DatumBand == -9 && s3.PatrolNm == 0 && s3.CoveredNm == 0 && !s3.HasStation
                    && s3.StationX == 0 && s3.LegX == 0, "its barrier reset");
    }

    // (A barrier patrol AHEAD along the threat axis.) An ASW aircraft searches where it is with
    // its own reach (a buoy pattern's 10 nm, a dipping sonar's range), on a barrier out along the threat axis: a Victor III (nuclear: no
    // snorkel to see by radar) 30 nm off a lone Kitty Hawk on the side the enemy comes from (a Kirov group 100 nm east) is found in the first
    // band in some runs; the same boat 30 nm the other way (west) never is (before, every ASW aircraft searched 50 nm round its ships).
    public static void AnAswAircraftSearchesOnItsBarrierAhead()
    {
        int Found(double bearing)
        {
            BattlePlan plan = AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk" }), (R, 2, 90, 100, new[] { "wp_rkr_kirov", "wp_em_sovremenny" }),
                                    (R, 3, bearing, 30, new[] { "wp_ssn_victor3" }));
            int found = 0;
            for (int seed = 0; seed < 30; seed++)
            {
                ExchangeLog log = AutoResolve.Resolve(plan, Catalog, seed).Log;
                int boat = log.Units.FindIndex(u => u.UnitIni == "wp_ssn_victor3");
                if (log.Events.Any(e => e.Kind == LogEventKind.Detected && e.Unit == boat && e.Band == log.Bands[0]))
                    found++;
            }
            return found;
        }
        int ahead = Found(90), behind = Found(270);
        Assert.True(ahead > 0 && behind == 0, $"found in the first band: on the threat axis in {ahead} of 30, behind the carrier in {behind}");
    }

    // The big carrier battle's SSGNs 80 nm off: the S-3As' barrier (350 kn: there in a quarter of an hour) finds them,
    // the SH-3Hs (120 kn: 60 nm a half hour) never attack in the first band.
    public static void SsgnsAreHuntedOnTheBarrier()
    {
        BattlePlan plan = Big("big-carrier");
        int attacks = 0;
        for (int seed = 0; seed < 30; seed++)
        {
            ExchangeLog log = AutoResolve.Resolve(plan, Catalog, seed).Log;
            foreach (LogSalvo s in log.Salvos.Where(s => s.Phase == LogPhase.Asw && s.Shooter >= 0 && log.Units[s.Shooter].Kind == BattleUnitKind.Aircraft))
            {
                Assert.True(s.Band != log.Bands[0] || log.Units[s.Shooter].UnitIni != "usn_sh-3h", $"seed {seed}: an SH-3H's attack 80 nm out in the first band");
                attacks++;
            }
        }
        Assert.True(attacks > 0, "ASW attacks at the SSGNs");
    }

    // --- 2. Carrier flights rearm and strike again ------------------------------------------------------------------------------------

    // Back in the band its flight home, its turnaround on deck (the game's ReadyUpTime only) and its flight out end in.
    public static void TheReturnBandCountsFlightAndTurnaround()
    {
        LoadoutSpec strike = Catalog.Aircraft("usn_a-7e").Loadouts.First(l => l.Name == "Strike");
        Assert.True(strike.ReadyUpMinutes == 15, $"the A-7E's Strike ready-up: {strike.ReadyUpMinutes}");
        // (Home 100 nm and out again at 458 kn, 0.44 h, and 15 min on deck: 0.69 h, a half hour and a part: back in the second band on.)
        Assert.True(WeaponExchange.ReturnBand(0, 100, 458.4, 15) == 2, $"{WeaponExchange.ReturnBand(0, 100, 458.4, 15)}");
        // (A helicopter 30 nm from its carrier at HelicopterKnots, 120: 0.5 h there and back, 30 min on deck: one hour, two bands on.)
        Assert.True(WeaponExchange.ReturnBand(2, 30, WeaponExchange.HelicopterKnots, 30) == 5, $"a helicopter: {WeaponExchange.ReturnBand(2, 30, WeaponExchange.HelicopterKnots, 30)}");
        var sh3 = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, Virtual = true, AircraftIni = "usn_sh-3h", Helicopter = true };
        Assert.True(WeaponExchange.TransitKnots(sh3, Catalog) == WeaponExchange.HelicopterKnots, "the helicopter's flight home at its transit speed, not the reader's 458 kn");
    }

    // A Kitty Hawk and a Ticonderoga 45 nm off a defended shore (Ashore): her strike flights that released come back armed again (a Returned
    // event no sooner than their flight and ready-up allow) and strike again; an aircraft shot down never comes back.
    public static void CarrierFlightsRearmAndStrikeAgain()
    {
        int returned = 0, again = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(Ashore(45), Catalog, seed);
            ExchangeLog log = o.Log;
            int Index(int band) => log.Bands.IndexOf(band);
            foreach (LogEvent back in log.Events.Where(e => e.Kind == LogEventKind.Returned))
            {
                returned++;
                LogUnit unit = log.Units[back.Unit];
                Assert.True(unit.Virtual && unit.CarrierTag != null, $"only a carrier's aircraft rearms: {unit.UnitIni}");
                Assert.True(!log.Events.Any(e => e.Unit == back.Unit && e.Kind == LogEventKind.Lost && Index(e.Band) < Index(back.Band)), "a lost aircraft never returns");
                LogEvent home = log.Events.Where(e => e.Unit == back.Unit && e.Kind == LogEventKind.Left && Index(e.Band) < Index(back.Band)).LastOrDefault();
                Assert.True(home != null, "back after it went home");
                int readyUp = Catalog.Aircraft(unit.UnitIni).Loadouts.Where(l => log.Salvos.Any(s => s.Shooter == back.Unit && l.Weapons.ContainsKey(s.Weapon))).Min(l => l.ReadyUpMinutes);
                int least = 1 + (int)Math.Floor(readyUp / 30.0 + 1e-9);
                Assert.True(Index(back.Band) - Index(home.Band) >= least, $"seed {seed}: {unit.UnitIni} home in band {Index(home.Band)}, back in {Index(back.Band)} (at least {least} later)");
                if (log.Salvos.Any(s => s.Shooter == back.Unit && s.Phase == LogPhase.Strike && Index(s.Band) >= Index(back.Band)))
                    again++;
            }
        }
        Assert.True(returned > 40 && again > 40, $"flights back {returned}, striking again {again}");
    }

    // Armed again only from what her magazine has left: with exactly what her first flights take aboard (her wing's magazine set to it), no
    // flight comes back; with her full magazine, the same seeds see flights back.
    public static void ARearmNeedsTheMagazine()
    {
        ShipSpec kittyHawk = Catalog.Ship("usn_cv_kitty_hawk");
        BattlePlan Plan(Action<Hull> wing) => Ashore(45, wing);
        // (Her first flights' loads: the first picture's weapons of her aircraft.)
        BandFrame start = Watch(Plan(null), 0).First();
        WingDraw first = CarrierWings.Cost(Catalog, start.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Aircraft).SelectMany(u => u.Left)
                                                 .GroupBy(w => w.Weapon).ToDictionary(g => g.Key, g => g.Sum(w => w.Rounds)));
        Assert.True(CarrierWings.Capacity(kittyHawk, new Hull()) != null, "the Kitty Hawk's magazine is tracked");
        int full = 0, spent = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            full += AutoResolve.Resolve(Plan(h => { }), Catalog, seed).Log.Events.Count(e => e.Kind == LogEventKind.Returned);
            spent += AutoResolve.Resolve(Plan(h =>
            {
                h.Wing = new CarrierWing { Points = first.Points };
                foreach (var g in kittyHawk.AirGroupOf(h.Variant))
                    h.Wing.Aircraft[g.Aircraft] = g.Count;
                foreach (var s in first.Stores)
                    h.Wing.Stores[s.Key] = s.Value;
            }), Catalog, seed).Log.Events.Count(e => e.Kind == LogEventKind.Returned);
        }
        Assert.True(full > 0 && spent == 0, $"flights back: full magazine {full}, only the first loads aboard {spent}");
    }

    // --- 3. The carrier at bay ---------------------------------------------------------------------------------------------------------

    private static (double X, double Y) Centre(BandFrame frame, Func<FrameUnit, bool> which)
    {
        List<FrameUnit> units = frame.Units.Where(u => u.Kind == BattleUnitKind.Ship && which(u)).ToList();
        return (units.Average(u => u.X), units.Average(u => u.Y));
    }

    private static double Apart((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // The carrier's place on a frame (the plot's: a ship where it is).
    private static (double X, double Y) Carrier(BandFrame frame) =>
        frame.Units.Where(u => u.Kind == BattleUnitKind.Ship && frame.Log.Units[u.LogId].UnitIni == "usn_cv_kitty_hawk").Select(u => (u.X, u.Y)).First();

    private static bool CarrierFights(BandFrame frame) =>
        frame.Units.Any(u => u.State == FrameState.Fighting && frame.Log.Units[u.LogId].UnitIni == "usn_cv_kitty_hawk");

    // A carrier group (Kitty Hawk, Ticonderoga) and a SAG of ours 10 nm ahead (2 Spruance, a Perry) against 3 Udaloy and a Krivak II 150 nm off: the
    // carrier's row can hold (BandFrame.Holds) and by default holds at its launch distance while the SAG closes; ordered to close
    // (ViewerOrders.HoldAtRange false), it closes with the others. The SAG's row can't hold. ((0.26, auto-resolve 10d C) Her wing at a fifth:
    // her whole wing's first wave now decides it before the SAG has closed.)
    public static void ACarrierGroupHoldsAtRangeByDefault()
    {
        BattlePlan Plan() => DecisiveBattleTests.Short(AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga" }), (B, 2, 90, 10, new[] { "usn_dd_spruance", "usn_dd_spruance", "usn_ffg_oliver_hazard_perry" }),
                                                          (R, 3, 90, 150, new[] { "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak2" })), 0.2);
        string carrierRow = "blue/g1", sagRow = "blue/g2";
        int checkedRuns = 0;
        for (int seed = 0; seed < 10; seed++)
        {
            List<BandFrame> held = Watch(Plan(), seed);
            Assert.True(held[0].Holds.TryGetValue(carrierRow, out bool holding) && holding && !held[0].Holds.ContainsKey(sagRow), "the carrier's row can hold and holds; the SAG's can't");
            double sagStart = Apart(Centre(held[0], u => u.Row == sagRow && u.State == FrameState.Fighting), Centre(held[0], u => !u.Ours));
            foreach (BandFrame f in held.Where(f => f.Round >= 0 && CarrierFights(f) && f.Holds.ContainsKey(carrierRow)))
                Assert.True(Apart(Carrier(f), Carrier(held[0])) < 0.01, $"seed {seed}, band {f.Round}: the carrier held its place ({Apart(Carrier(f), Carrier(held[0])):0.0} nm off it)");
            BandFrame later = held.LastOrDefault(f => f.Round >= 1 && f.Units.Any(u => u.Row == sagRow && u.State == FrameState.Fighting)
                                                      && f.Units.Any(u => !u.Ours && u.Kind == BattleUnitKind.Ship && u.State == FrameState.Fighting));
            if (later == null)
                continue;
            checkedRuns++;
            Assert.True(Apart(Centre(later, u => u.Row == sagRow && u.State == FrameState.Fighting), Centre(later, u => !u.Ours && u.State == FrameState.Fighting)) < sagStart - 20, "the SAG closed");
        }
        Assert.True(checkedRuns >= 5, $"{checkedRuns} runs past the first band");
        // (Ordered to close: from the 100 nm band on it closes with its SAG; the opening band is fought where they are.)
        int closed = 0;
        for (int seed = 0; seed < 10; seed++)
        {
            var orders = new ViewerOrders();
            orders.HoldAtRange(carrierRow, false);
            List<BandFrame> closing = Watch(Plan(), seed, orders);
            Assert.True(!closing[0].Holds[carrierRow], "ordered to close: the row can hold, doesn't");
            if (closing.FirstOrDefault(f => f.Round >= 1 && CarrierFights(f)) is BandFrame moved && Apart(Carrier(moved), Carrier(closing[0])) > 5)
                closed++;
        }
        Assert.True(closed >= 3, $"ordered to close, it closed ({closed} runs)");
    }

    // A carrier group alone (Kitty Hawk, Ticonderoga) holding 150 nm off a SAG (3 Udaloy, a Krivak II): the Soviets close at most their
    // slowest ship's speed x half an hour a band (a carrier holding 150 nm off stays out of reach for hours), each band fought and
    // labelled at the real distance it got to (the log's band, the frame's Nm), never jumping to 100 / 40 / 25 nm; with the carrier ordered to
    // close, the bands are the standard ones again.
    public static void AHoldingSideIsClosedOnlyAtTheClosersSpeed()
    {
        // ((C: air pursuit) The band the Soviets were all out in (broken off or sunk): the pursuit bands after it, their ships
        // sailing away, are keyed one after the last as ever (ExchangeLog.KeyOf), not at a distance anyone closes.)
        int AllOut(ExchangeLog log) => Enumerable.Range(0, log.Units.Count).Where(id => log.Units[id].SideId == R && log.Units[id].Kind == BattleUnitKind.Ship)
            .Select(id => log.Events.Where(e => e.Unit == id && (e.Kind == LogEventKind.BrokeOff || e.Kind == LogEventKind.Lost)).Select(e => e.Band).DefaultIfEmpty(int.MaxValue).Min())
            .DefaultIfEmpty(int.MaxValue).Max();
        BattlePlan Plan() => AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga" }), (R, 3, 90, 150, new[] { "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_bpk_udaloy", "wp_skr_krivak2" }));
        double step = Math.Min(Catalog.ShipSpeedKnots("wp_bpk_udaloy"), Catalog.ShipSpeedKnots("wp_skr_krivak2")) * AutoResolve.RoundHours;
        int bands = 0;
        for (int seed = 0; seed < 10; seed++)
        {
            List<BandFrame> frames = Watch(Plan(), seed);
            int allOut = AllOut(frames.Last().Log);
            // (Nor a pursuit band: the range there opens as those broken off sail away, Geometry.Chase.)
            List<int> pursuit = frames.Last().Outcome.PursuitBands;
            List<BandFrame> fought = frames.Where(f => f.Round >= 0 && !f.Done && f.Key <= allOut && !pursuit.Contains(f.Round)
                                                       && f.Holds.TryGetValue("blue/g1", out bool h) && h).ToList();
            for (int i = 0; i < fought.Count; i++)
            {
                bands++;
                // (The log's keys are tenths of a mile, a band at the same distance as the last one tenth nearer: ExchangeLog.KeyOf. ((A)
                // A band fought on to a decision where the range opened (the nearest Soviet ship sunk or gone, the rest farther back) is keyed
                // one after the last, as ever: its frame shows the real distance.)
                bool opened = i > 0 && fought[i].Nm > fought.Take(i).Min(f => f.Nm) + 0.05;
                Assert.True(opened ? fought[i].Key > fought[i - 1].Key : Math.Abs(fought[i].Nm - ExchangeLog.NmOf(fought[i].Key)) < 0.5,
                            $"seed {seed}: the frame's {fought[i].Nm:0.0} nm is the log's band {ExchangeLog.NmOf(fought[i].Key):0.0}");
                if (opened)
                    continue;
                Assert.True(fought[i].Nm >= 150 - step * (i + 1) - 1, $"seed {seed}, band {i}: {fought[i].Nm:0.0} nm, closer than {step:0.0} nm a band allows");
            }
        }
        Assert.True(bands >= 15, $"{bands} bands fought held");
        var orders = new ViewerOrders();
        orders.HoldAtRange("blue/g1", false);
        AutoResolve.Outcome closing = WeaponExchange.Start(Plan(), Catalog, 0, orders).Finish();
        // ((10d H: the SEAD spread changed seed 0's run, the Soviets breaking off after the first band) Each band a standard one, or the band
        // before's range again: a side's parting band, keyed a tenth nearer (ExchangeLog.KeyOf).)
        List<double> nms = closing.Log.Bands.Where(k => k <= AllOut(closing.Log)).Select(ExchangeLog.NmOf).ToList();
        Assert.True(Enumerable.Range(1, Math.Max(0, nms.Count - 1)).All(i => WeaponExchange.BandNm.Any(b => Math.Abs(b - nms[i]) < 0.5) || Math.Abs(nms[i] - nms[i - 1]) < 0.5),
                    $"ordered to close: the standard bands ({string.Join(", ", closing.Log.Bands.Select(ExchangeLog.NmOf))})");
    }

    // The AI's carrier holds too (the same battle, red commanded by the player: blue's carrier is the AI's); Resolve (no viewer) holds as the
    // viewer's default: the same log. A group with an amphibious ship never holds (it closes on its beach).
    public static void TheAisCarrierHoldsAndAnAmphibiousGroupDoesnt()
    {
        BattlePlan Plan(string player) => AtSea(player, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga" }), (R, 3, 90, 150, new[] { "wp_skr_krivak2", "wp_skr_krivak2", "wp_skr_krivak2" }));
        List<BandFrame> ai = Watch(Plan(R), 2);
        Assert.True(ai[0].Holds.TryGetValue("blue/g1", out bool h) && h, "the AI's carrier group holds");
        foreach (BandFrame f in ai.Where(f => f.Round >= 0 && CarrierFights(f) && f.Holds.ContainsKey("blue/g1")))
            Assert.True(Apart(Carrier(f), Carrier(ai[0])) < 0.01, "and stays where it launched");
        Assert.True(ai.Count(f => f.Round >= 0 && CarrierFights(f)) >= 2, "it fought two bands at least");
        for (int seed = 0; seed < 5; seed++)
            Assert.True(AutoResolve.Resolve(Plan(B), Catalog, seed).Log.Canonical() == WeaponExchange.Start(Plan(B), Catalog, seed, new ViewerOrders()).Finish().Log.Canonical(),
                        $"seed {seed}: Resolve holds as the viewer's default");
        BattlePlan amphibious = AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_lpd_austin" }), (R, 3, 90, 150, new[] { "wp_rkr_kirov" }));
        Assert.True(!Watch(amphibious, 0)[0].Holds.ContainsKey("blue/g1"), "a group with an amphibious ship can't hold");
    }

    // --- 10d C. Carrier strikes and their lethality ------------------------------------------------------------------------------------

    // (Shrikes, and any anti-radiation missile, are SEAD only against ships.) Two EA-6Bs of the plan (a field's
    // or anyone's, not a carrier wing's) with HARMs against a Krivak II: a HARM that hits does her hull no harm and her SAMs fire no more
    // after that band; against a Luda (no SAM, no radar to home on) no HARM flies.
    public static void AntiRadiationMissilesSilenceSamsNotHulls()
    {
        int silenced = 0;
        for (int seed = 0; seed < 30; seed++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(new PlanBuilder(Catalog).Aircraft(B, "usn_ea-6b", 2, "SEADAdvanced").Ships(R, "wp_skr_krivak2").Plan, Catalog, seed);
            ExchangeLog log = o.Log;
            int krivak = log.Units.FindIndex(u => u.UnitIni == "wp_skr_krivak2");
            int Index(int band) => log.Bands.IndexOf(band);
            List<LogSalvo> harms = log.Salvos.Where(s => s.Weapon == "usn_agm-88a" && s.Results.Any(r => r.Fate == RoundFate.Hit && r.Target == krivak)).ToList();
            if (harms.Count == 0)
                continue;
            silenced++;
            int band = harms.Min(s => Index(s.Band));
            Assert.True(harms.SelectMany(s => s.Results).Where(r => r.Fate == RoundFate.Hit).All(r => r.Power == 0) && !o.Damage.ContainsKey(log.Units[krivak].Tag)
                        && !o.Destroyed.Contains(log.Units[krivak].Tag), $"seed {seed}: the HARMs' hits did her hull no harm");
            Assert.True(!log.Salvos.Any(s => s.Shooter == krivak && Index(s.Band) > band && Catalog.Weapon(s.Weapon) is WeaponSpec w && w.Aaw && w.Missile),
                        $"seed {seed}: her SAMs fired after the HARM hit in band {band}");
        }
        Assert.True(silenced > 5, $"HARM hits on the Krivak in {silenced} of 30");
        for (int seed = 0; seed < 10; seed++)
            Assert.True(!AutoResolve.Resolve(new PlanBuilder(Catalog).Aircraft(B, "usn_ea-6b", 2, "SEADAdvanced").Ships(R, "plan_dd_luda1").Plan, Catalog, seed)
                            .Log.Salvos.Any(s => s.Weapon == "usn_agm-88a"), $"seed {seed}: a HARM at a Luda");
    }

    // The Midway battle: CVBG Midway (a Kitty Hawk named Midway CV-41, the campaign's wing, F-4Js for her F-14As, at
    // half strength: 43 aircraft; a Leahy, an Adams, two Knox) and two Japanese submarines 30 nm ahead, against a Chinese group (Luda, Yukan,
    // Jianghu II, Jiangdong) 143 nm west and a Kiev group (Kiev, Kara, Udaloy, Krivak II, two Ivan Rogov) 160 nm off: the video's "nothing
    // of ours sunk", so the Kiev's eight SS-N-12 spent. `player` the side the player has.
    internal static BattlePlan Midway(string player = B)
    {
        ShipSpec kittyHawk = Catalog.Ship("usn_cv_kitty_hawk");
        if (!kittyHawk.NamedAirGroups.ContainsKey("Midway CV-41"))
            kittyHawk.NamedAirGroups["Midway CV-41"] = kittyHawk.AirGroupOf(null).Select(g => g.Aircraft == "usn_f-14a" ? ("usn_f-4j", g.Count) : g).ToList();
        var builder = new PlanBuilder(Catalog, player);
        void Add(string side, int group, double bearing, double nm, string nation, string ini, Action<Hull> hull = null)
        {
            builder.Ships(side, ini, 1, hull);
            BattleUnit unit = builder.Plan.Units[builder.Plan.Units.Count - 1];
            unit.GroupId = group;
            unit.Position = nm <= 0 ? Here : GeoPoint.Offset(Here, bearing, nm);
            unit.Nation = nation;
        }
        Add(B, 1, 0, 0, "US", "usn_cv_kitty_hawk", h =>
        {
            h.Name = "Midway CV-41";
            CarrierWings.StartShort(kittyHawk, h, 0.5);
        });
        foreach (string ini in new[] { "usn_cg_leahy", "usn_ddg_adams_late", "usn_ff_knox_84", "usn_ff_knox_84" })
            Add(B, 1, 0, 0, "US", ini);
        Add(B, 2, 270, 30, "Japan", "jmsdf_ss_yushio");
        Add(B, 2, 270, 32, "Japan", "jmsdf_ss_uzushio");
        foreach (string ini in new[] { "plan_dd_luda1", "plan_lst_yukan", "plan_ff_jianghu2", "plan_ffg_jiangdong" })
            Add(R, 3, 270, 143, "China", ini);
        foreach (string ini in new[] { "wp_takr_kiev", "wp_bpk_kara", "wp_bpk_udaloy", "wp_skr_krivak2", "wp_bdk_ivan_rogov", "wp_bdk_ivan_rogov" })
            Add(R, 4, 275, 160, "USSR", ini, ini == "wp_takr_kiev" ? h => h.Ammo["wp_ss-n-12"] = 0 : (Action<Hull>)null);
        return builder.Plan;
    }

    // A side's carrier aircraft of a type on a frame, and a frame's unit's type.
    private static string IniOf(BandFrame frame, FrameUnit u) => frame.Log.Units[u.LogId].UnitIni;

    private static int Aloft(BandFrame frame, string side, string ini) =>
        frame.Units.Count(u => u.Kind == BattleUnitKind.Aircraft && frame.Log.Units[u.LogId].SideId == side && frame.Log.Units[u.LogId].Virtual && IniOf(frame, u) == ini);

    // The Midway's first wave is the US Navy's 60 % of her strike aircraft, not a quarter of each type: of her 10 A-7Es 6 (a SEAD loadout's
    // Shrikes: their Strike loadout is bomb-only) and of her 6 A-6Es 4 (Harpoons): 10 of the 16 able to strike, 60 % a type. Her 9 F-4Js (11
    // less the 2 kept aboard) fly as fighters, 4 on CAP and 5 escorts, with air-to-air missiles only; no S-3A (an ASW type: it never
    // strikes ships). The Kiev's first wave, against three Okean spy ships (no SAM, no gun), is the Soviets' 50 %: 8 of her 16 Yak-38s,
    // bombs; against the Midway's group (SAMs, guns) none strikes (her CAP's 2 fly).
    // (Game 0.9.3: until then 3 of the 5 F-4Js not on CAP struck with Shrikes and 2 escorted. The F-4J's SEAD loadout lost its
    // 2 Shrikes (now 12 Rockeye, 4 Sparrow, 4 Sidewinder), so she has no stand-off loadout for her F-4Js; bomb-only, they are held from a
    // strike at ships with SAMs and fly as fighters instead.)
    public static void TheFirstWaveIsTheDoctrinesShare()
    {
        BandFrame start = Watch(Midway(), 0)[0];
        int a7 = Aloft(start, B, "usn_a-7e"), a6 = Aloft(start, B, "usn_a-6e"), f4 = Aloft(start, B, "usn_f-4j"), s3 = Aloft(start, B, "usn_s-3a");
        Assert.True(a7 == 6 && a6 == 4 && f4 == 9 && s3 == 0, $"the Midway's first wave: {a7} A-7E, {a6} A-6E, {f4} F-4J, {s3} S-3A");
        int striking = start.Units.Count(u => start.Log.Units[u.LogId].SideId == B && start.Log.Units[u.LogId].Virtual
                                              && u.Left.Any(w => Catalog.Weapon(w.Weapon) is WeaponSpec s && s.PrimaryAsuw && s.Asuw));
        Assert.True(striking == 10, $"(game 0.9.3) 10 of her 16 strike aircraft able to strike (62 %) strike first, no F-4J: {striking}");
        Assert.True(start.Units.Where(u => start.Log.Units[u.LogId].SideId == B && IniOf(start, u) == "usn_f-4j").All(u => u.Left.All(w => Catalog.Weapon(w.Weapon).Aaw)),
                    "(game 0.9.3) her F-4Js aloft carry air-to-air missiles only (CAP and escorts)");
        int yaks = Aloft(start, R, "wp_yak-38");
        Assert.True(yaks == 2 && start.Units.Where(u => IniOf(start, u) == "wp_yak-38").All(u => !u.Left.Any(w => Catalog.Weapon(w.Weapon).PrimaryAsuw)),
                    $"the Kiev's facing SAMs: her CAP's 2 Yak-38s alone ({yaks})");
        // ((Bombs only at a ship that can't fight back at all) Three Okean spy ships: no SAM, no gun, no CIWS.)
        BattlePlan okeans = AtSea(R, (R, 1, 0, 0, new[] { "wp_takr_kiev" }), (B, 2, 90, 100, new[] { "wp_agi_okean", "wp_agi_okean", "wp_agi_okean" }));
        okeans.Units[0].Hull = new Hull { Id = -1, UnitIni = "wp_takr_kiev", Name = "Kiev" };
        Logistics.Fill(okeans.Units[0].Hull, Catalog.Ship("wp_takr_kiev"));
        BandFrame kiev = Watch(okeans, 0)[0];
        int bombers = kiev.Units.Count(u => IniOf(kiev, u) == "wp_yak-38" && u.Left.Any(w => Catalog.Weapon(w.Weapon).PrimaryAsuw));
        Assert.True(Aloft(kiev, R, "wp_yak-38") == 8 && bombers == 8, $"the Kiev's first wave at the Okeans: {bombers} of 16 Yak-38s bombing");
    }

    // Her next waves: the aircraft back aboard rearmed and those not yet flown go together, against the enemy still fighting (a strike after
    // her first at a ship that hadn't broken off), in most runs; the A-6Es that struck come back and strike again (the video's "gone home"
    // never came back: her side, its wing aboard not counted, broke off as outmatched while they rearmed); aircraft that hadn't flown join a
    // later wave.
    public static void HerNextWavesStrikeAnEnemyStillFighting()
    {
        int still = 0, again = 0, fresh = 0;
        BattlePlan plan = Midway();
        for (int seed = 0; seed < 20; seed++)
        {
            List<BandFrame> frames = Watch(plan, seed);
            ExchangeLog log = frames.Last().Log;
            var first = new HashSet<int>(frames[0].Units.Select(u => u.LogId));
            int Index(int band) => log.Bands.IndexOf(band);
            List<LogSalvo> strikes = log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && log.Units[s.Shooter].Virtual && log.Units[s.Shooter].SideId == B).ToList();
            int opening = strikes.Select(s => Index(s.Band)).DefaultIfEmpty(-1).Min();
            if (strikes.Any(s => Index(s.Band) > opening && s.Aim >= 0
                                 && !log.Events.Any(e => e.Unit == s.Aim && e.Kind == LogEventKind.BrokeOff && Index(e.Band) < Index(s.Band))))
                still++;
            if (Enumerable.Range(0, log.Units.Count).Any(id => log.Units[id].UnitIni == "usn_a-6e" && log.Events.FirstOrDefault(e => e.Unit == id && e.Kind == LogEventKind.Returned) is LogEvent back
                                                               && strikes.Any(s => s.Shooter == id && Index(s.Band) >= Index(back.Band))))
                again++;
            if (strikes.Any(s => !first.Contains(s.Shooter)))
                fresh++;
        }
        Assert.True(still >= 15 && again >= 15 && fresh >= 15, $"of 20: a later wave at a ship still fighting {still}, A-6Es back and striking again {again}, aircraft not flown before striking {fresh}");
    }

    // ((Bombs only at a ship that can't fight back at all; S-3As stay ASW) No bomb, rocket or gun at a ship with a CIWS
    // or an anti-aircraft gun (none here: every ship has guns), no S-3A against ships.) Before:
    // Bomb-only aircraft (bombs, rockets, guns only for ships: the S-3A's, the Yak-38's) go at a ship only once its SAMs are out: no carrier
    // aircraft lets such a weapon go at a ship while a ship of its group, afloat and not crippled, still has a SAM round reaching it (from
    // where she is that band; her rounds as the band began) and her SAM radars on (no anti-radiation hit on her in an earlier band:
    // Silenced); the S-3As bomb SAM-free ships in some runs (once the Jiangdong is gone or silenced).
    public static void BombOnlyAircraftWaitForTheSams()
    {
        int bombs = 0;
        BattlePlan plan = Midway();
        for (int seed = 0; seed < 20; seed++)
        {
            List<BandFrame> frames = Watch(plan, seed);
            for (int i = 1; i < frames.Count; i++)
            {
                BandFrame before = frames[i - 1], frame = frames[i];
                if (frame.Round < 0 || frame.Done && frame.Round == before.Round)
                    continue;
                foreach (LogSalvo s in frame.Log.Salvos.Skip(before.Salvos).Take(frame.Salvos - before.Salvos)
                             .Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && frame.Log.Units[s.Shooter].Virtual && frame.Log.Units[s.Shooter].CarrierTag != null))
                {
                    if (WeaponExchange.ReleaseNm(Catalog.Weapon(s.Weapon)) > 0 || s.Aim < 0 || frame.Log.Units[s.Aim].Kind != BattleUnitKind.Ship)
                        continue;
                    bombs++;
                    FrameUnit target = frame.Units.First(u => u.LogId == s.Aim);
                    // (And none at a ship with a CIWS or an anti-aircraft gun.)
                    ShipSpec hull = Catalog.Ship(frame.Log.Units[s.Aim].UnitIni);
                    Assert.True(hull.Ciws <= 0 && !hull.Ammo.Keys.Any(k => Catalog.Weapon(k) is WeaponSpec g && g.Aaw && g.Category == AmmoCategory.Gun),
                                $"seed {seed}: {s.Weapon} over {frame.Log.Units[s.Aim].UnitIni}, which has guns or a CIWS");
                    foreach (FrameUnit d in before.Units.Where(u => u.Row == target.Row && u.State != FrameState.Lost && u.Damage < 0.99
                                                                    && !Silenced(frame.Log, u.LogId, frame.Log.Bands.IndexOf(s.Band))))
                    {
                        FrameUnit at = frame.Units.First(u => u.LogId == d.LogId);
                        double nm = Math.Sqrt((at.X - target.X) * (at.X - target.X) + (at.Y - target.Y) * (at.Y - target.Y));
                        bool sams = d.Left.Any(w => Catalog.Weapon(w.Weapon) is WeaponSpec x && x.Aaw && x.Missile && !x.AirLaunched && x.RangeNm >= nm - 0.01);
                        Assert.True(!sams, $"seed {seed}, band {frame.Round}: {frame.Log.Units[s.Shooter].UnitIni}'s {s.Weapon} at {frame.Log.Units[s.Aim].UnitIni}, "
                                           + $"covered by {frame.Log.Units[d.LogId].UnitIni}'s SAMs {nm:0.0} nm off");
                    }
                }
            }
        }
        // (Every ship here has guns: no bomb goes over one; the S-3As (ASW) never fly against ships.)
        Assert.True(bombs == 0, $"bombs over ships that can fight back: {bombs}");
        Assert.True(Watch(plan, 0).Last().Log.Units.All(u => u.UnitIni != "usn_s-3a"), "an S-3A flew against ships");
    }

    // Whether an anti-radiation missile hit unit `id` in a band before the `band`th fought: her SAM radars out (WeaponExchange.Unit.SamsDown).
    private static bool Silenced(ExchangeLog log, int id, int band) =>
        log.Salvos.Any(s => log.Bands.IndexOf(s.Band) < band && s.Phase == LogPhase.Strike && Catalog.Weapon(s.Weapon)?.AntiRadiation == true
                            && s.Results.Any(r => r.Fate == RoundFate.Hit && r.Target == id));

    // (Bombs only at a ship that can't fight back at all.) A group whose only SAM ship an anti-
    // radiation missile silenced counts as SAMs out: a Kitty Hawk with only her 10 A-7Es (SEAD: Shrikes and Rockeyes) against a Krivak II
    // (SA-N-4, 5 nm: within a Shrike's 17.6 nm release) and three Okean spy ships (no gun, no CIWS) 100 nm off. The Shrikes silence the
    // Krivak; the Rockeyes then go at the Okeans while she is still afloat, never before, and never at the Krivak (her guns).
    public static void ASilencedSamShipLetsTheBombersIn()
    {
        int after = 0;
        ShipSpec kittyHawk = Catalog.Ship("usn_cv_kitty_hawk");
        for (int seed = 0; seed < 20; seed++)
        {
            BattlePlan plan = DecisiveBattleTests.Short(AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk" }),
                                                              (R, 2, 90, 100, new[] { "wp_skr_krivak2", "wp_agi_okean", "wp_agi_okean", "wp_agi_okean" })), 1);
            CarrierWing wing = CarrierWings.WingOf(kittyHawk, plan.Units[0].Hull);
            foreach (string type in wing.Aircraft.Keys.ToList())
                wing.Aircraft[type] = type == "usn_a-7e" ? 10 : 0;
            ExchangeLog log = AutoResolve.Resolve(plan, Catalog, seed).Log;
            int krivak = log.Units.FindIndex(u => u.UnitIni == "wp_skr_krivak2");
            int Index(int band) => log.Bands.IndexOf(band);
            int lost = log.Events.Where(e => e.Unit == krivak && e.Kind == LogEventKind.Lost).Select(e => Index(e.Band)).DefaultIfEmpty(int.MaxValue).Min();
            foreach (LogSalvo s in log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && log.Units[s.Shooter].Virtual && s.Aim >= 0
                                                         && WeaponExchange.ReleaseNm(Catalog.Weapon(s.Weapon)) <= 0))
            {
                int band = Index(s.Band);
                Assert.True(s.Aim != krivak && (band > lost || Silenced(log, krivak, band)),
                            $"seed {seed}, band {band}: {log.Units[s.Shooter].UnitIni}'s {s.Weapon} at {log.Units[s.Aim].UnitIni}, the Krivak's SAMs working or at her guns");
                if (band <= lost)
                    after++;
            }
        }
        Assert.True(after > 0, $"bomb runs with the Krivak silenced and afloat: {after}");
    }

    // (The side-swap pattern, benchmark invariant I6) The Midway case with the player on the other side: the Chinese and Soviet ships sunk
    // move by no more than three standard errors (0.5 at least).
    public static void TheMidwayCaseIsTheSameWhicheverSideThePlayerHas()
    {
        (double Mean, double Se) Sunk(string player)
        {
            BattlePlan plan = Midway(player);
            List<double> runs = Enumerable.Range(0, 60).Select(seed => (double)plan.Units.Count(u => u.SideId == R && AutoResolve.Resolve(plan, Catalog, seed).Destroyed.Contains(u.Tag))).ToList();
            double mean = runs.Average();
            return (mean, Math.Sqrt(runs.Sum(x => (x - mean) * (x - mean)) / (runs.Count - 1) / runs.Count));
        }
        var (blue, seBlue) = Sunk(B);
        var (red, seRed) = Sunk(R);
        Assert.True(Math.Abs(blue - red) <= Math.Max(0.5, 3 * Math.Sqrt(seBlue * seBlue + seRed * seRed)), $"red ships sunk: the player blue {blue:0.00}, red {red:0.00}");
    }

    // --- 10d G. The honest range label ------------------------------------------------------------------------------------------------

    // The video's forces with the Chinese surface group as two Kilos 60 nm west (unseen closers): the Midway and the Kiev hold, the Kilos and
    // our two submarines close on each other out of sight, so the band's range (theirs, 28, 25, 12 ... nm) is no distance the player sees.
    internal static BattlePlan MidwayAndKilos()
    {
        BattlePlan plan = Midway();
        var builder = new PlanBuilder(Catalog, B);
        builder.Ships(R, "wp_ss_kilo", 2);
        foreach (BattleUnit kilo in builder.Plan.Units)
        {
            kilo.GroupId = 3;
            kilo.Position = GeoPoint.Offset(Here, 270, 60);
            kilo.Nation = "USSR";
        }
        plan.Units.RemoveAll(u => u.GroupId == 3);
        plan.Units.AddRange(builder.Plan.Units);
        return plan;
    }

    // The number a banner's title or a column's head gives ("Phase 4 of up to 6: stand-off range, 128 nm from ...": 128); NaN for none.
    private static double NmIn(string text)
    {
        int at = text.IndexOf(" nm", StringComparison.Ordinal);
        int from = at;
        while (from > 0 && char.IsDigit(text[from - 1]))
            from--;
        return at > 0 && from < at ? double.Parse(text.Substring(from, at - from), CultureInfo.InvariantCulture) : double.NaN;
    }

    // ((10d G; the Midway battle: "Phase 4 of up to 6: medium range, 25 nm" and the columns "12 nm", "3 nm", "3 nm again"
    // while the forces were ~135 nm apart) In every band the banner's title, its column and the report's timeline read the real distance from
    // our ships, submarines and units ashore to the nearest enemy one the player holds (within SnapNm and the rounding), never the band's
    // range while that is elsewhere: in this case often (the Kilos' 28, 25, 12 nm while the Kiev group is held 110-130 nm off). What they name
    // is an enemy held (never an aircraft, never one unseen: while the banner holds, before the band's contacts show, "the nearest enemy
    // held"); "no contact held" only with none held.
    public static void TheRangeLabelReadsWhereTheForcesAre()
    {
        int far = 0, bands = 0;
        BattlePlan plan = MidwayAndKilos();
        for (int seed = 0; seed < 10; seed++)
        {
            var viewer = new BattleViewer(WeaponExchange.Start(plan, Catalog, seed, new ViewerOrders()), plan, Catalog, null);
            viewer.Skip();
            ExchangeLog log = viewer.Log;
            for (int i = 1; i < viewer.Frames.Count; i++)
            {
                BandFrame f = viewer.Frames[i], before = viewer.Frames[i - 1];
                if (f.Done)
                    continue;
                bands++;
                // (As fought: in the fight, broken off too, not lost before the band; an enemy held, or lost in it as the player held it.)
                bool Was(FrameUnit u) => u.Kind != BattleUnitKind.Aircraft && u.State != FrameState.Coming && u.State != FrameState.Home
                                         && !(before.Units.FirstOrDefault(b => b.LogId == u.LogId)?.State == FrameState.Lost);
                List<FrameUnit> ours = f.Units.Where(u => u.Ours && Was(u)).ToList();
                List<FrameUnit> held = f.Units.Where(u => !u.Ours && Was(u) && (u.Contact || u.State == FrameState.Lost && log.DetectedBy(u.LogId, f.Key))).ToList();
                double heldNm = ours.Count == 0 || held.Count == 0 ? double.NaN
                    : held.Min(e => ours.Min(o => Math.Sqrt((o.X - e.X) * (o.X - e.X) + (o.Y - e.Y) * (o.Y - e.Y))));
                viewer.Replay(i);
                string holding = viewer.Banner().Title;
                viewer.Tick(BattleViewer.HoldSeconds + 0.1);
                string title = viewer.Banner().Title;
                double shown = NmIn(title);
                if (log.Real.TryGetValue(f.Key, out var real))
                {
                    Assert.True(real.Nm < 0 ? double.IsNaN(heldNm) && title.EndsWith(": no contact held", StringComparison.Ordinal)
                                    : real.Unit >= 0 && f.Units.Any(u => u.LogId == real.Unit && !u.Ours && u.Kind != BattleUnitKind.Aircraft)
                                      && held.Any(u => u.LogId == real.Unit) && Math.Abs(real.Nm - heldNm) < 0.01,
                                $"seed {seed} band {i}: {title}, the nearest held {heldNm:0.0} nm");
                    // (While the banner holds, an enemy the plot doesn't show yet is not named.)
                    if (real.Nm >= 0 && !viewer.Frames.Take(i).Any(p => p.Units.Any(u => u.LogId == real.Unit && u.Contact)))
                        Assert.True(holding.EndsWith(" from the nearest enemy held", StringComparison.Ordinal), $"seed {seed} band {i}, holding: {holding}");
                }
                if (!double.IsNaN(heldNm))
                {
                    Assert.True(Math.Abs(shown - heldNm) <= WeaponExchange.SnapNm + 0.5, $"seed {seed} band {i}: \"{title}\" with the nearest enemy held {heldNm:0.0} nm off");
                    if (Math.Abs(f.Nm - heldNm) > 20)
                        far++;
                }
                BattleLogs.BandColumn column = viewer.Columns().Single(c => c.Fought && c.Key == f.Key);
                Assert.True(title.EndsWith(": no contact held", StringComparison.Ordinal) ? column.Head == "no contact" : NmIn(column.Head) == shown,
                            $"seed {seed} band {i}: the column {column.Head} under \"{title}\"");
            }
            // (The report's timeline as the viewer's columns, the bands at the same distances.)
            var report = new BattleReport { PlayerSideId = B, AutoResolved = true, Fog = true, Log = BattleLogs.Store(viewer.Outcome.Log, plan, Catalog, null) };
            List<string> timeline = BattleLogs.Timeline(report).Columns.Select(c => c.Head).ToList(), columns = viewer.Columns().Select(c => c.Head).ToList();
            Assert.True(timeline.SequenceEqual(columns), $"seed {seed}: the timeline {string.Join(" / ", timeline)}, the viewer {string.Join(" / ", columns)}");
        }
        Assert.True(far >= 10, $"bands whose range was 20 nm or more from the nearest enemy held: {far} of {bands}");
    }

    // ((10d G) "No contact held": a band whose range isn't where the forces are, with no enemy ship, submarine or unit ashore held, reads so on
    // the banner, its column, the status line and (stored) the report's timeline and band table; the report's summary says it at the last.)
    public static void NoContactHeldReadsSo()
    {
        BattlePlan plan = MidwayAndKilos();
        var viewer = new BattleViewer(WeaponExchange.Start(plan, Catalog, 0, new ViewerOrders()), plan, Catalog, null);
        viewer.Skip();
        int last = viewer.Frames.Count - 2;
        BandFrame f = viewer.Frames[last];
        viewer.Log.Real[f.Key] = (-1, -1, 0);
        viewer.Replay(last);
        viewer.Tick(BattleViewer.HoldSeconds + 0.1);
        BattleLogs.BandColumn column = viewer.Columns().Single(c => c.Fought && c.Key == f.Key);
        Assert.True(viewer.Banner().Title == $"Phase {f.Round + 1} of up to {f.Round + 1}: no contact held" || viewer.Banner().Title.EndsWith(": no contact held", StringComparison.Ordinal),
                    $"the banner: {viewer.Banner().Title}");
        Assert.True(column.Head == "no contact" && column.Title == "No contact held" && column.Real && viewer.Status() == $"Half hour {f.Round + 1}: no contact held",
                    $"the column {column.Head} / {column.Title}, the status {viewer.Status()}");
        var report = new BattleReport { PlayerSideId = B, AutoResolved = true, Fog = true, Log = BattleLogs.Store(viewer.Outcome.Log, plan, Catalog, null) };
        Assert.True(report.Log.Real.Contains($"{f.Key};-1;-1;0"), $"stored: {string.Join(" ", report.Log.Real)}");
        Assert.True(BattleLogs.Timeline(report).Columns.Single(c => c.Fought && c.Key == f.Key).Head == "no contact"
                    && BattleLogs.Render(report).Tables.Any(t => t.Title == "No contact held")
                    && BattleLogs.Render(report).Summary[0].EndsWith(" and no contact held at the last.", StringComparison.Ordinal),
                    $"the report: {BattleLogs.Render(report).Summary[0]}");
    }

    // ((10d G) A report saved before (no real distances, no ranges kept): every band by its key's range, as then; the summary "fought from
    // ... in to ...".)
    public static void AReportSavedBeforeReadsByItsBands()
    {
        BattlePlan plan = MidwayAndKilos();
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, Catalog, 0);
        BattleLog stored = BattleLogs.Store(outcome.Log, plan, Catalog, null);
        Assert.True(stored.Real.Count > 0, "this battle has bands at their real distance");
        stored.Real.Clear();
        stored.Ranges.Clear();
        var report = new BattleReport { PlayerSideId = B, AutoResolved = true, Fog = true, Log = stored };
        List<BattleLogs.BandColumn> columns = BattleLogs.Timeline(report).Columns.Where(c => c.Fought).ToList();
        Assert.True(columns.All(c => !c.Real && c.Head == $"{ExchangeLog.NmOf(c.Key):0} nm") && BattleLogs.Render(report).Summary[0].StartsWith("Auto-resolved: fought from ", StringComparison.Ordinal),
                    $"{string.Join(" / ", columns.Select(c => c.Head))}; {BattleLogs.Render(report).Summary[0]}");
    }

    // ((10d D: the report reads the unit index stored in BattleLog.Real) The report's band tables
    // and its timeline's tips name the nearest enemy held as the viewer's banner does: "128 nm from Prj.1143 «Krechet» group, stand-off range".
    public static void TheReportNamesTheNearestHeld()
    {
        BattlePlan plan = MidwayAndKilos();
        var report = new BattleReport { PlayerSideId = B, AutoResolved = true, Fog = true, Log = BattleLogs.Store(AutoResolve.Resolve(plan, Catalog, 4).Log, plan, Catalog, null) };
        List<string> titles = BattleLogs.Render(report).Tables.Select(t => t.Title).ToList();
        List<BattleLogs.BandColumn> real = BattleLogs.Timeline(report).Columns.Where(c => c.Real && c.Note == "nearest held").ToList();
        Assert.True(titles.Any(t => t.Contains(" nm from ") && t.Contains(" group, ")) && real.Count > 0 && real.All(c => c.Tip.Contains(": ") && c.Tip.EndsWith(" group", StringComparison.Ordinal) || !c.Tip.Contains(" group")),
                    $"{string.Join(" / ", titles)}; {string.Join(" / ", real.Select(c => c.Tip))}");
    }

    // --- 10d D. The EW section ---------------------------------------------------------------------------------------------------------

    // Four Tu-16Ks and a Tu-16P (red, an escort jammer, 0.25) 150 nm east of a Leahy and an Adams (blue, the player).
    private static BattlePlan Badgers()
    {
        BattlePlan plan = new PlanBuilder(Catalog).Aircraft(R, "wp_tu-16k", 4, "Strike").Aircraft(R, "wp_tu-16p", 1, Catalog.Aircraft("wp_tu-16p").Loadouts.First().Name)
            .Ships(B, "usn_cg_leahy").Ships(B, "usn_ddg_adams_late").Plan;
        foreach (BattleUnit u in plan.Units)
            u.Position = u.SideId == B ? Here : GeoPoint.Offset(Here, 90, 150);
        return plan;
    }

    private static BattleReport Report(BattlePlan plan, int seed, bool unseen) =>
        new BattleReport { PlayerSideId = plan.Engagement.PlayerSideId, AutoResolved = true, Fog = true,
                           Log = BattleLogs.Store(AutoResolve.Resolve(plan, Catalog, seed).Log, plan, Catalog, unseen ? _ => Scoring.Sight.Unseen : (Func<BattleUnit, Scoring.Sight>)null) };

    // ((10d D: EW is modelled and told) The jamming in the feed, either side's, as it starts: the Midway's
    // EA-6Bs ("2 × EA-6B jamming from 40 nm: <ship>'s radar finds the strike at N nm, not M", N below M) and the Badgers' Tu-16P under the fog
    // ("Enemy jamming from 40 nm (a jammer with Unidentified flight 1 (5 aircraft))", never its type unseen: "Leahy-class's radar finds the
    // raid at N nm, not M"); one of the key moments; in the viewer's events too, as the band begins.
    public static void TheFeedTellsTheJamming()
    {
        int ours = 0, theirs = 0;
        for (int seed = 0; seed < 5; seed++)
        {
            BattleReport midway = Report(Midway(), seed, false);
            List<BattleLogs.FeedCard> jams = BattleLogs.Feed(midway).Where(c => c.Kind == BattleLogs.FeedKind.Jamming).ToList();
            foreach (BattleLogs.FeedCard card in jams)
            {
                double found = NmIn(card.Result), normal = double.Parse(card.Result.Split(new[] { ", not " }, StringSplitOptions.None)[1].Split(';')[0], CultureInfo.InvariantCulture);
                Assert.True(card.Ours && card.Title.StartsWith("2 × EA-6B jamming from ", StringComparison.Ordinal) && card.Result.Contains("'s radar finds the strike at ") && found < normal,
                            $"seed {seed}: {card.Text}");
                ours++;
            }
            // (A key moment, but never in place of one of our losses: those of the four heaviest kept.)
            List<BattleLogs.FeedCard> feed = BattleLogs.Feed(midway), moments = BattleLogs.KeyMoments(midway);
            List<BattleLogs.FeedCard> heaviest = feed.Where(c => c.Weight >= 10 && c.Kind != BattleLogs.FeedKind.Jamming).OrderByDescending(c => c.Weight).ThenBy(c => feed.IndexOf(c)).Take(4).ToList();
            Assert.True(heaviest.Where(c => c.Edge == BattleLogs.FeedEdge.Loss).All(c => moments.Any(m => m.Text == c.Text)) && moments.Count <= 4
                        && (jams.Count == 0 || moments.Any(c => c.Kind == BattleLogs.FeedKind.Jamming) || heaviest.Count == 4 && heaviest[3].Edge == BattleLogs.FeedEdge.Loss),
                        $"seed {seed}: the key moments {string.Join(" / ", moments.Select(m => m.Title))}");
            BattleReport badgers = Report(Badgers(), seed, true);
            foreach (BattleLogs.FeedCard card in BattleLogs.Feed(badgers).Where(c => c.Kind == BattleLogs.FeedKind.Jamming))
            {
                Assert.True(!card.Ours && card.Title.StartsWith("Enemy jamming from ", StringComparison.Ordinal) && card.Title.Contains("a jammer with Unidentified flight")
                            && !card.Text.Contains("Tu-16") && card.Result.Contains("-class's radar finds the raid at "), $"seed {seed}: {card.Text}");
                theirs++;
            }
        }
        Assert.True(ours >= 5 && theirs >= 5, $"EA-6B cards {ours}, Tu-16P cards {theirs}");
        // (The viewer's events: the jamming with the band's contacts.)
        BattlePlan plan = Midway();
        var viewer = new BattleViewer(WeaponExchange.Start(plan, Catalog, 0, new ViewerOrders()), plan, Catalog, null);
        viewer.Skip();
        Assert.True(viewer.Feed().Any(c => c.Kind == BattleLogs.FeedKind.Jamming && c.Title.Contains("EA-6B")), "the viewer's events tell the jamming");
    }

    // ((10d D) A miss by what made it, from the roll it missed with, no roll of its own: under the hit chance a hit; below the chance after
    // the jammer alone, its dispenser (flares against an IR seeker); below the chance without either, its jammer; above, a plain miss. And the
    // feed's and the tables' counts add up: the "missed (...)" ones never more than those missed, the outcome digest unchanged
    // (WeaponExchangeTests.DefaultOverloadEqualsOldPath) and the running tally (BattleViewerTests.TheRunningTallyAddsUp).
    public static void AMissIsToldByItsCountermeasure()
    {
        var aircraft = new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft, LastJam = 0.5, LastSpoof = 0.5, LastFlares = true };
        Assert.True(WeaponExchange.CounteredBy(aircraft, 0.2, 0.25) == null && WeaponExchange.CounteredBy(aircraft, 0.3, 0.25) == ExchangeLog.FlaresKey
                    && WeaponExchange.CounteredBy(aircraft, 0.7, 0.25) == ExchangeLog.JamKey && WeaponExchange.CounteredBy(new WeaponExchange.Unit { Kind = WeaponExchange.Kind.Aircraft }, 0.7, 0.25) == null,
                    "hit, flares, jammer, a plain miss");
        int told = 0, runs = 0;
        foreach (BattlePlan plan in new[] { Midway(), Badgers() })
            for (int seed = 0; seed < 30; seed++)
            {
                BattleReport report = Report(plan, seed, false);
                foreach (BattleLogs.FeedCard card in BattleLogs.Feed(report).Where(c => c.Kind == BattleLogs.FeedKind.Attack))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(card.Stopped, @"(\d+) missed \(([^)]*)\)");
                    if (!m.Success)
                        continue;
                    int inside = System.Text.RegularExpressions.Regex.Matches(m.Groups[2].Value, @"(\d+) ").Cast<System.Text.RegularExpressions.Match>().Sum(x => int.Parse(x.Groups[1].Value, CultureInfo.InvariantCulture));
                    Assert.True(inside <= int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) && card.Missed == int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), $"{card.Text}");
                    told++;
                }
                if (BattleLogs.Feed(report).Any(c => c.Text.Contains("jammed") || c.Text.Contains("decoyed by")))
                    runs++;
            }
        // ((1.0, unit data of game 0.9.x; the close-in mount limit) Seeds 0-29, not 0-4: no such card fell in those
        // ten battles any more. Measured again on game 0.9.3 data: 8 cards told, 46 of 60 runs telling any; the bars are half
        // the cards and two thirds of the runs. "told" is the bar that guards the behaviour (a miss named by its countermeasure, its
        // counts adding up); "runs" only says the feed still tells of jamming or decoys at all.)
        Assert.True(told >= 4 && runs >= 40, $"misses told by their countermeasure: {told}; runs telling any: {runs} of 60");
    }

    // ((10d D) The action report's EW panel: the Midway's side its EA-6Bs and their stand-off, the enemy radars they cut (reach and
    // burn-through), the SAM radars her anti-radiation missiles knocked out; the Badgers' side (under the fog) its jammer with their flight,
    // ours the countermeasures that stopped their missiles.)
    public static void TheEwPanelTellsEachSide()
    {
        BattleLogs.EwView midway = BattleLogs.Ew(Report(Midway(), 0, false));
        BattleLogs.EwSide ours = midway.Sides.FirstOrDefault(s => s.Ours);
        Assert.True(midway.Missing == null && ours != null && ours.Title == "Our side" && ours.Lines.Any(l => l.StartsWith("Jamming: 2 × EA-6B from 40 nm, ", StringComparison.Ordinal))
                    && ours.Lines.Any(l => l.StartsWith("Enemy radars cut: ", StringComparison.Ordinal)) && ours.Lines.Any(l => l.StartsWith("SAM radars knocked out by anti-radiation missiles: ", StringComparison.Ordinal))
                    && ours.Radars.Count > 0 && ours.Radars.All(r => System.Text.RegularExpressions.Regex.IsMatch(r, @": \d+ nm, jammed \d+ nm$")),
                    $"the Midway's: {string.Join(" | ", midway.Sides.SelectMany(s => s.Lines.Concat(s.Radars)))}");
        // ((The fog) Under the fog, only radars our side located are named, the rest "N unlocated radars"; the enemy's
        // countermeasures only what our missiles met, never its rounds used.)
        BattleReport fogged = Report(Midway(), 0, true);
        BattleLogs.EwView foggy = BattleLogs.Ew(fogged);
        List<(string Name, bool Known)> names = BattleLogs.Names(fogged);
        var located = new HashSet<string>(fogged.Log.Events.Select(e => e.Split(';')).Where(f => f[1] == "S").Select(f => names[int.Parse(f[2], CultureInfo.InvariantCulture)].Name));
        List<string> radars = foggy.Sides.Where(s => s.Ours).SelectMany(s => s.Radars).ToList();
        Assert.True(radars.Count > 0 && radars.All(r => System.Text.RegularExpressions.Regex.IsMatch(r, @"^\d+ unlocated radars?$")
                                                        || located.Contains(System.Text.RegularExpressions.Regex.Replace(r.Substring(0, r.LastIndexOf(": ", StringComparison.Ordinal)), @"^\d+ × ", "")))
                    && foggy.Sides.Where(s => !s.Ours).SelectMany(s => s.Lines).All(l => !l.Contains("rounds")), $"under the fog: {string.Join(" | ", foggy.Sides.SelectMany(s => s.Lines.Concat(s.Radars)))}");
        BattleLogs.EwView badgers = BattleLogs.Ew(Report(Badgers(), 0, true));
        BattleLogs.EwSide enemy = badgers.Sides.FirstOrDefault(s => !s.Ours), mine = badgers.Sides.FirstOrDefault(s => s.Ours);
        Assert.True(enemy != null && enemy.Lines.Any(l => l.StartsWith("Jamming: a jammer with Unidentified flight 1 (5 aircraft) from 40 nm", StringComparison.Ordinal))
                    && enemy.Radars.Any(r => r.StartsWith("Leahy-class: ", StringComparison.Ordinal)) && mine != null && mine.Lines.Any(l => l.StartsWith("Countermeasures: missiles at ships ", StringComparison.Ordinal)),
                    $"the Badgers': {string.Join(" | ", badgers.Sides.SelectMany(s => s.Lines.Concat(s.Radars)))}");
    }

    // ((10d D) A report saved before the EW was kept (BattleLog.Ew false, no jamming or decoy lines; its Real lines of three fields): "No EW
    // data", no jamming card, the rest as before (a line of three fields names the unit alone).
    public static void AnOldReportHasNoEwData()
    {
        BattleReport report = Report(Midway(), 0, false);
        report.Log.Ew = false;
        report.Log.Jams.Clear();
        report.Log.Decoys.Clear();
        Assert.True(BattleLogs.Ew(report).Missing.StartsWith("No EW data", StringComparison.Ordinal) && BattleLogs.Ew(report).Sides.Count == 0
                    && !BattleLogs.Feed(report).Any(c => c.Kind == BattleLogs.FeedKind.Jamming), "no EW data, no jamming card");
        var old = new BattleLog();
        old.Real.Add("9000;128.5;3");
        Assert.True(BattleLogs.RealOf(old)[9000] == (128.5, 3, 1) && BattleLogs.Ew(new BattleReport { PlayerSideId = B, AutoResolved = true, Log = old }).Missing.StartsWith("No EW data", StringComparison.Ordinal),
                    "an old line: the unit alone");
    }

    // --- 10d E. Aircraft symbols -------------------------------------------------------------------------------------------------------

    // ((10d E: aircraft closer together and smaller, so they do not clutter the battle view) An aircraft's symbol
    // half a unit's; a flight's aircraft packed round its lead AirStepPx (4 px) apart, each beside another of its row about that far at most
    // (a second ring's neighbours 2 x 8 x sin 15° = 4.14 px); one label a flight (on its lead), even with its row opened.
    public static void AFlightIsSmallPackedAndLabelledOnce()
    {
        Assert.True(BattleViewer.AirScale == BattleViewer.UnitScale / 2 && BattleViewer.AirStepPx == 4 && BattleViewer.AirSymbolPx == BattleViewer.SymbolPx / 2,
                    "an aircraft's symbol half a unit's, 4 px apart");
        BattlePlan plan = Midway();
        int flights = 0;
        foreach (int seed in new[] { 0, 1 })
        {
            var viewer = new BattleViewer(WeaponExchange.Start(plan, Catalog, seed, new ViewerOrders()), plan, Catalog, null);
            while (!viewer.Ended)
            {
                viewer.Tick(1.5);
                foreach (string row in viewer.Current.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Aircraft).Select(u => viewer.RowKey(u)).Distinct().Take(2).ToList())
                    viewer.Expanded.Add(row);
                foreach (double k in new[] { 0.6, 6.0 })
                {
                    List<BattleViewer.Mark> air = viewer.Marks(k).Where(m => m.Kind == BattleUnitKind.Aircraft).ToList();
                    foreach (var row in air.GroupBy(m => m.Row).Where(g => g.Count() > 1))
                    {
                        List<BattleViewer.Mark> marks = row.ToList();
                        double Px(BattleViewer.Mark a, BattleViewer.Mark b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) * k;
                        // (Each unlabelled aircraft packed beside another of its flight; a label only on a flight's lead or a lone aircraft
                        // (its flight's name), never an aircraft's own name, its row opened or not.)
                        foreach (BattleViewer.Mark m in marks.Where(m => m.Label.Length == 0))
                            Assert.True(marks.Any(o => o != m && Px(m, o) <= 1.05 * BattleViewer.AirStepPx),
                                        $"seed {seed} at {k} px/nm: {m.Key} of {row.Key} {marks.Where(o => o != m).Min(o => Px(m, o)):0.0} px from the nearest of its flight");
                        Assert.True(!marks.Any(m => !m.Leads && m.Label.Length > 0 && m.Label == viewer.Name(m.LogId))
                                    && (marks.All(m => !m.Leads) || marks.Count(m => m.Label.Length > 0) < marks.Count),
                                    $"seed {seed} at {k} px/nm: {row.Key}'s labels: {string.Join(" / ", marks.Select(m => m.Label))}");
                        flights++;
                    }
                }
            }
        }
        Assert.True(flights > 20, $"{flights} flights of several aircraft looked at");
    }

    // --- 10d H. SEAD spread over the emitters ------------------------------------------------------------------------------------------

    // ((10d H: every SEAD striker in a band picked the same emitter, many hits on ships already silenced) In a
    // band, the anti-radiation missiles at one ship stop once those already at her claim ArmSilences expected hits (rounds x MissileLeak): the
    // last salvo at her the only one past it. And the SEAD goes at more than one emitter in a band in most runs that have two in reach.
    public static void SeadSpreadsOverTheEmitters()
    {
        BattlePlan plan = Midway();
        int spread = 0, runs = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            ExchangeLog log = AutoResolve.Resolve(plan, Catalog, seed).Log;
            var arms = log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && s.Aim >= 0 && log.Units[s.Aim].Kind == BattleUnitKind.Ship
                                             && Catalog.Weapon(s.Weapon).AntiRadiation).ToList();
            foreach (var at in arms.GroupBy(s => (s.Band, s.Aim, log.Units[s.Shooter].SideId)))
            {
                List<LogSalvo> salvos = at.ToList();
                double claimed = salvos.Take(salvos.Count - 1).Sum(s => s.Rounds * WeaponExchange.MissileLeak);
                Assert.True(claimed < WeaponExchange.ArmSilences - 1e-9,
                            $"seed {seed}: {salvos.Count} anti-radiation salvos at {log.Units[at.Key.Aim].UnitIni} in one band ({string.Join(", ", salvos.Select(s => s.Rounds))} rounds)");
            }
            var bySide = arms.GroupBy(s => (s.Band, log.Units[s.Shooter].SideId)).ToList();
            if (bySide.Any(b => b.Select(s => s.Aim).Distinct().Count() > 1))
                spread++;
            if (arms.Count > 0)
                runs++;
        }
        Assert.True(runs >= 15 && spread >= runs / 2, $"of {runs} runs with SEAD, {spread} with two emitters or more in one band");
    }

    // The Midway case, 200 seeds (MIDWAY=1): what she sinks (and how many after they broke off: the air pursuit), her wing's sorties and
    // losses, its anti-radiation hits. Prints only.
    public static void MeasureTheMidwayCase()
    {
        if (Environment.GetEnvironmentVariable("MIDWAY") != "1")
            return;
        BattlePlan plan = Midway();
        double sunk = 0, pursued = 0, strikes = 0, returned = 0, lost = 0, hours = 0, carrier = 0, arms = 0, armRounds = 0, wasted = 0, quiet = 0;
        var byType = new Dictionary<string, (int Sorties, int Lost)>(StringComparer.Ordinal);
        var killers = new Dictionary<string, int>(StringComparer.Ordinal);
        const int runs = 200;
        for (int seed = 0; seed < runs; seed++)
        {
            AutoResolve.Outcome o = AutoResolve.Resolve(plan, Catalog, seed);
            sunk += plan.Units.Count(u => u.SideId == R && o.Destroyed.Contains(u.Tag));
            ExchangeLog log = o.Log;
            int Index(int band) => log.Bands.IndexOf(band);
            pursued += Enumerable.Range(0, log.Units.Count).Count(id => log.Units[id].SideId == R && !log.Units[id].Virtual
                && log.Events.FirstOrDefault(e => e.Unit == id && e.Kind == LogEventKind.Lost) is LogEvent down
                && log.Events.Any(e => e.Unit == id && e.Kind == LogEventKind.BrokeOff && Index(e.Band) < Index(down.Band)));
            arms += log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && log.Units[s.Shooter].SideId == B && Catalog.Weapon(s.Weapon).AntiRadiation)
                .Sum(s => s.Results.Count(r => r.Fate == RoundFate.Hit));
            // ((10d H) The anti-radiation rounds fired; of their hits, those on a ship one had already silenced (that band or before); the
            // ships silenced.)
            var silenced = new HashSet<int>();
            foreach (LogSalvo s in log.Salvos.Where(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && log.Units[s.Shooter].SideId == B && Catalog.Weapon(s.Weapon).AntiRadiation))
            {
                armRounds += s.Rounds;
                foreach (LogRound r in s.Results.Where(r => r.Fate == RoundFate.Hit))
                    if (!silenced.Add(r.Target))
                        wasted++;
            }
            quiet += silenced.Count;
            strikes += o.Log.Salvos.Count(s => s.Phase == LogPhase.Strike && s.Shooter >= 0 && o.Log.Units[s.Shooter].Virtual && o.Log.Units[s.Shooter].SideId == B);
            returned += o.Log.Events.Count(e => e.Kind == LogEventKind.Returned && o.Log.Units[e.Unit].SideId == B);
            lost += o.AirWingLost.Count(l => l.SideId == B);
            hours += o.Hours;
            carrier += o.Destroyed.Contains(plan.Units[0].Tag) ? 1 : 0;
            // (Her wing by type: sorties (each unit's first flight and each return), losses, and what downed each: the hit's weapon.)
            for (int id = 0; id < log.Units.Count; id++)
            {
                LogUnit u = log.Units[id];
                if (!u.Virtual || u.SideId != B)
                    continue;
                byType.TryGetValue(u.UnitIni, out var t);
                t.Sorties += 1 + log.Events.Count(e => e.Unit == id && e.Kind == LogEventKind.Returned);
                if (log.Events.Any(e => e.Unit == id && e.Kind == LogEventKind.Lost))
                {
                    t.Lost++;
                    string by = log.Salvos.Where(s => s.Results.Any(r => r.Fate == RoundFate.Hit && r.Target == id)).Select(s => s.Weapon).LastOrDefault() ?? "?";
                    killers[by] = (killers.TryGetValue(by, out int k) ? k : 0) + 1;
                }
                byType[u.UnitIni] = t;
            }
        }
        Console.WriteLine($"Midway case, {runs} seeds: enemy ships sunk {sunk / runs:0.00} of 10 ({pursued / runs:0.00} after they broke off), anti-radiation hits {arms / runs:0.0}, wing strike salvos {strikes / runs:0.0}, sorties again {returned / runs:0.0}, "
                          + $"wing aircraft lost {lost / runs:0.0}, Midway sunk {100 * carrier / runs:0} %, {hours / runs:0.0} h");
        Console.WriteLine($"  anti-radiation: {armRounds / runs:0.0} rounds, {arms / runs:0.0} hits, {wasted / runs:0.0} on a ship already silenced, {quiet / runs:0.00} ships silenced");
        foreach (var t in byType.OrderBy(t => t.Key, StringComparer.Ordinal))
            Console.WriteLine($"  {t.Key}: sorties {t.Value.Sorties / (double)runs:0.0}, lost {t.Value.Lost / (double)runs:0.00} ({100.0 * t.Value.Lost / Math.Max(1, t.Value.Sorties):0} % of sorties)");
        Console.WriteLine("  downed by: " + string.Join(", ", killers.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value / (double)runs:0.00}")));
    }

    private static BattlePlan Big(string id)
    {
        BattlePlan plan = BigBattles.Build(BigBattles.Of(id), Pacific, Catalog, new DateTime(1985, 6, 1), out string refused);
        Assert.True(refused == null, $"{id} built: {refused}");
        return plan;
    }

    // The four big battles of the test menu, 1,000 seeds each (BIG=1; BIGRUNS=n for fewer): each side's losses as the menu tallies them
    // (SideTally), and the figures these decisions move (ASW aircraft attacks, wing strikes, waves flown again, hours). Prints only.
    public static void MeasureBigBattles()
    {
        if (Environment.GetEnvironmentVariable("BANDS") == "1")
            foreach (int seed in new[] { 66, 0, 1, 2, 3 })
            {
                AutoResolve.Outcome o = AutoResolve.Resolve(Big("big-carrier"), Catalog, seed);
                Console.WriteLine($"big-carrier seed {seed}: {string.Join(", ", o.Log.Bands.Select(b => ExchangeLog.NmOf(b).ToString("0.0", CultureInfo.InvariantCulture)))} ({o.Hours} h)");
            }
        if (Environment.GetEnvironmentVariable("BIG") != "1")
            return;
        int runs = int.TryParse(Environment.GetEnvironmentVariable("BIGRUNS"), out int n) ? n : 1000;
        // (And three carrier battles where these decisions may bite: a carrier group's strikes against a SAG 150 nm off; a carrier group with a
        // SAG of its own ahead, holding at range while the SAG closes; a carrier 45 nm off a defended shore, a long battle, rearming between
        // waves.)
        var battles = BigBattles.All.Select(b => (b.Id, Plan: (Func<BattlePlan>)(() => Big(b.Id)))).ToList();
        battles.Add(("carrier-vs-sag", () => AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga", "usn_dd_spruance", "usn_dd_spruance" }),
                                                    (R, 2, 90, 150, new[] { "wp_rkr_kirov", "wp_rkr_slava", "wp_em_sovremenny", "wp_em_sovremenny" }))));
        battles.Add(("carrier-and-sag", () => AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk", "usn_cg_ticonderoga" }), (B, 2, 90, 10, new[] { "usn_dd_spruance", "usn_dd_spruance", "usn_ffg_oliver_hazard_perry" }),
                                                     (R, 3, 90, 150, new[] { "wp_rkr_kirov", "wp_em_sovremenny", "wp_bpk_udaloy" }))));
        battles.Add(("carrier-ashore", () => Ashore(45)));
        foreach (var battle in battles)
        {
            BattlePlan plan = battle.Plan();
            var sides = new[] { plan.Engagement.PlayerSideId, plan.Engagement.EnemySideId }.Select(s => new SideTally(plan, Catalog, s)).ToArray();
            double aswAir = 0, aswAirHits = 0, wingStrikes = 0, returned = 0, hours = 0, carrierHit = 0, carrierSunk = 0;
            BattleUnit carrier = plan.Units.FirstOrDefault(u => u.Kind == BattleUnitKind.Ship && Catalog.Ship(u.UnitIni).HasRole("Carrier"));
            for (int seed = 0; seed < runs; seed++)
            {
                AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, Catalog, seed);
                foreach (SideTally side in sides)
                    side.Add(outcome);
                ExchangeLog log = outcome.Log;
                foreach (LogSalvo s in log.Salvos.Where(s => s.Shooter >= 0 && log.Units[s.Shooter].Kind == BattleUnitKind.Aircraft))
                {
                    if (s.Phase == LogPhase.Asw)
                    {
                        aswAir++;
                        aswAirHits += s.Results.Count(r => r.Fate == RoundFate.Hit);
                    }
                    else if (s.Phase == LogPhase.Strike && log.Units[s.Shooter].Virtual)
                        wingStrikes++;
                }
                returned += log.Events.Count(e => e.Kind.ToString() == "Returned");
                hours += outcome.Hours;
                if (carrier != null)
                {
                    carrierSunk += outcome.Destroyed.Contains(carrier.Tag) ? 1 : 0;
                    carrierHit += outcome.Destroyed.Contains(carrier.Tag) || outcome.Damage.ContainsKey(carrier.Tag) ? 1 : 0;
                }
            }
            string F(double v) => (v / runs).ToString("0.000", CultureInfo.InvariantCulture);
            Console.WriteLine($"=== {battle.Id} ({runs} seeds)");
            foreach (SideTally side in sides)
                foreach (string line in side.Stats(side.SideId, side.SideId == plan.Engagement.PlayerSideId).Lines)
                    Console.WriteLine($"  {side.SideId}: {line}");
            Console.WriteLine($"  ASW aircraft attacks a run: {F(aswAir)}, their hits: {F(aswAirHits)}");
            Console.WriteLine($"  wing strike salvos a run: {F(wingStrikes)}; waves flown again a run: {F(returned)}; hours: {F(hours)}");
            if (carrier != null)
                Console.WriteLine($"  carrier hit: {100 * carrierHit / runs:0.0} %, sunk: {100 * carrierSunk / runs:0.0} %");
        }
    }

    // (Rework C3: one rule for the decks, the map's and the auto-resolve's, both sides) A lone Kitty Hawk 100 nm from a
    // Kirov group: at sea state 5 her wing flies (fixed-wing aircraft of hers in the battle); at sea state 8, or in a typhoon, none of them
    // launches (WeaponExchange.Conditions.DecksClosed: sea state 8+ or a typhoon, the same thresholds as WeatherRules.DeckClosed and the map's
    // zones), while the Kirov's own weapons still fly.
    public static void AClosedDeckLaunchesNothingInTheAutoResolve()
    {
        foreach (var (sea, typhoon) in new[] { (5, false), (8, false), (6, true) })
        {
            BattlePlan plan = AtSea(B, (B, 1, 0, 0, new[] { "usn_cv_kitty_hawk" }), (R, 2, 90, 100, new[] { "wp_rkr_kirov" }));
            plan.Weather = new BattleWeather { SeaState = sea, Typhoon = typhoon, Clouds = "Overcast", WindFrom = "N", WindKnots = 40 };
            int flew = 0;
            for (int seed = 0; seed < 5; seed++)
            {
                ExchangeLog log = AutoResolve.Resolve(plan, Catalog, seed, launch: true).Log;
                if (log.Units.Any(u => u.Virtual && u.SideId == B && Catalog.Aircraft(u.UnitIni) is AircraftSpec a && !a.Helicopter))
                    flew++;
            }
            bool closed = sea >= 8 || typhoon;
            Assert.True(closed ? flew == 0 : flew == 5, $"sea state {sea}{(typhoon ? ", typhoon" : "")}: her wing flew in {flew} of 5");
            Assert.True(WeatherRules.DeckClosed(new WeatherSample { SeaState = sea, Typhoon = typhoon }) == closed, "the map's rule agrees");
        }
    }
}
