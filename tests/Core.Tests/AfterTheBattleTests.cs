using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, flights home in a battle: what became of our flights on the battle's report
// (BattleReport.AfterBattle), a diversion and "based there now" told as Notices (and the far-RTB rule: one sent home whose fuel
// can't get it home diverts to the nearest field it can reach and is based there, told on the report), the joker toast's
// threshold (BattleFuel.Joker) and the emergency leave (BattleFuel.MayLeave's shortOfHome; (0.25, battle fixes item 2) gone with
// MayLeave: nothing holds a flight at bingo now, it leaves at its way home, BattleFuel.Leaves; ShortOfHome stays, for diversions).
internal static class AfterTheBattleTests
{
    // `count` F/A-18As of Atsugi's squadron at `at` with `fuelNm` of their 1,500 nm, in a battle of their own; the AI off, and of
    // blue's air bases only NAF Atsugi and Misawa left (no other field of ours within 600 nm of FarOut).
    private static (CampaignSim Sim, Flight Flight, BattlePlan Plan) World(GeoPoint at, double fuelNm = 1200, int count = 2, Action<CampaignSim> before = null)
    {
        CampaignSim sim = TestWorld.NewSim(c => c.tankers["usaf_kc-10"] = new TankerDefinition { fuelT = 90 });
        sim.State.AiSides.Clear();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.id != "atsugi" && b.id != "misawa" && sim.State.OwnerOf(b.id) == "blue").ToList())
            sim.State.BaseOwner[b.id] = "red";
        Squadron home = sim.State.Squadrons.First(s => s.BaseId == "atsugi");
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Ripper 1", SideId = "blue", Nation = "US", SquadronId = home.Id, UnitIni = "usn_fa-18a", LoadoutName = "AirToAir",
            Position = at, SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = fuelNm,
        };
        for (int i = 0; i < count; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            home.Airframes.Add(airframe);
            flight.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(flight);
        before?.Invoke(sim);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.Add(flight);
        return (sim, flight, sim.Battles.Plan(engagement, deployment));
    }

    private static readonly GeoPoint FarOut = new GeoPoint(30.0, 150.0);

    private static GeoPoint FieldOf(CampaignSim sim, string id) => sim.State.Position(sim.State.Base(id));

    private static List<string> Ours(CampaignSim sim, string flight = "Ripper 1") => sim.State.Reports.Last().AfterBattle.Where(l => l.StartsWith(flight)).ToList();

    // Our flight ordered home 100 nm east of Misawa with 300 nm, short of NAF Atsugi and its reserve: it diverts to Misawa, the
    // report says so ("based there once it lands"), and the line told is a Notice (a routine line before). It lands there, based
    // there now: a Notice too, its aircraft Misawa's. With fuel enough for Atsugi: home, a routine line, nothing on the report.
    public static void ADiversionIsOnTheReportAndANotice()
    {
        CampaignSim sim = TestWorld.NewSim();
        GeoPoint offMisawa = GeoPoint.Offset(FieldOf(sim, "misawa"), 90, 100);
        var (s, flight, plan) = World(offMisawa);
        sim = s;
        string misawa = sim.State.Base("misawa").name, atsugi = sim.State.Base("atsugi").name;
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: plan.Units.Where(u => u.Flight == flight)
            .ToDictionary(u => u.Tag, u => new FlightExit { Reason = BattleFuel.OrderedHomeReason, FuelShare = 0.2, LastPosition = offMisawa, Left = FlightLeft.GoneHome }));
        Assert.True(flight.LandingBaseId == "misawa", $"(diverted to Misawa: {flight.LandingBaseId})");
        List<string> lines = Ours(sim);
        Assert.True(lines.Count == 1 && lines[0] == $"Ripper 1 diverted to {misawa}, short of fuel for {atsugi}: based there once it lands.",
                    $"on the report: {string.Join(" | ", sim.State.Reports.Last().AfterBattle)}");
        SideMessage told = sim.State.Feed.LastOrDefault(m => m.Text.StartsWith("Ripper 1 returning to"));
        Assert.True(told?.Text == $"Ripper 1 returning to {misawa} (ordered home, diverted: short of fuel for {atsugi})." && told.Level == MessageLevel.Notice,
                    $"a Notice: {told?.Text} ({told?.Level})");
        for (int i = 0; i < 60 && sim.State.Flights.Contains(flight); i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            TestWorld.Pass(sim);
        }
        SideMessage landed = sim.State.Feed.LastOrDefault(m => m.Text.StartsWith($"Ripper 1 landed at {misawa}"));
        Assert.True(landed != null && landed.Text.StartsWith($"Ripper 1 landed at {misawa}, based there now") && landed.Level == MessageLevel.Notice
                    && sim.State.Squadrons.Any(q => q.BaseId == "misawa" && flight.Airframes.All(a => q.Airframes.Contains(a))),
                    $"landed, based there now, a Notice: {landed?.Text} ({landed?.Level})");

        (sim, flight, plan) = World(GeoPoint.Offset(FieldOf(sim, "atsugi"), 135, 200));
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: plan.Units.Where(u => u.Flight == flight)
            .ToDictionary(u => u.Tag, u => new FlightExit { Reason = BattleFuel.OrderedHomeReason, FuelShare = 0.6, Left = FlightLeft.GoneHome }));
        told = sim.State.Feed.LastOrDefault(m => m.Text.StartsWith("Ripper 1 returning to"));
        Assert.True(flight.LandingBaseId == "atsugi" && told?.Level == MessageLevel.Routine && Ours(sim).Count == 0,
                    $"home: a routine line, nothing on the report ({told?.Text}, {told?.Level}; {string.Join(" | ", Ours(sim))})");
        // (Its squadron's own field: no "based there".)
        Assert.True(AirOperations.DivertedText("Ripper 1", "NAF Atsugi", "Misawa AB", based: false) == "Ripper 1 diverted to NAF Atsugi, short of fuel for Misawa AB.",
                    AirOperations.DivertedText("Ripper 1", "NAF Atsugi", "Misawa AB", based: false));
    }

    // A flight of ours wiped out in the battle is on the report, those run dry named (a flight gone from the map with no word); one
    // that lost an aircraft to fuel and flies on, that too; one shot down in part, nothing more than its losses.
    public static void FlightsWipedOutOrRunDryAreOnTheReport()
    {
        GeoPoint at = GeoPoint.Offset(new GeoPoint(35.45, 139.45), 135, 300);
        foreach (int dry in new[] { 0, 1, 2 })
        {
            var (sim, flight, plan) = World(at);
            List<BattleUnit> ours = plan.Units.Where(u => u.Flight == flight).ToList();
            sim.Battles.Apply(plan, new HashSet<string>(ours.Select(u => u.Tag)), 1, flights: ours.Select((u, i) => (u, i))
                .ToDictionary(x => x.u.Tag, x => new FlightExit { FuelOut = x.i < dry }));
            string type = sim.Catalog.DisplayName("usn_fa-18a");
            string expected = $"Ripper 1 was wiped out in the battle: 2 {type} lost" + (dry == 0 ? "." : dry == 1 ? " (1 out of fuel, ditched)." : " (all out of fuel, ditched).");
            Assert.True(!sim.State.Flights.Contains(flight) && Ours(sim).SequenceEqual(new[] { expected }), $"{dry} run dry: {string.Join(" | ", Ours(sim))}");
        }

        var (sim2, flight2, plan2) = World(at);
        List<BattleUnit> pair = plan2.Units.Where(u => u.Flight == flight2).ToList();
        sim2.Battles.Apply(plan2, new HashSet<string> { pair[0].Tag }, 1, flights: new Dictionary<string, FlightExit>
        {
            [pair[0].Tag] = new FlightExit { FuelOut = true },
            [pair[1].Tag] = new FlightExit { FuelShare = 0.6 },
        });
        Assert.True(flight2.Airframes.Count == 1 && Ours(sim2).SequenceEqual(new[] { $"Ripper 1: 1 {sim2.Catalog.DisplayName("usn_fa-18a")} ran out of fuel in the battle and ditched." }),
                    $"one ran dry, the other flies on: {string.Join(" | ", Ours(sim2))}");

        (sim2, flight2, plan2) = World(at);
        pair = plan2.Units.Where(u => u.Flight == flight2).ToList();
        sim2.Battles.Apply(plan2, new HashSet<string> { pair[0].Tag }, 1, flights: new Dictionary<string, FlightExit> { [pair[1].Tag] = new FlightExit { FuelShare = 0.6 } });
        Assert.True(flight2.Airframes.Count == 1 && Ours(sim2).Count == 0, $"one shot down: only on the losses ({string.Join(" | ", Ours(sim2))})");
    }

    // Far out in the Pacific (no field of ours within 600 nm) with 300 nm, at bingo: never lost, it flies home; with a
    // KC-10 holding 150 nm towards home, it refuels them on their way home, on the report. The enemy's flight isn't lost either.
    public static void LossesAfterTheBattleAndTankersAreOnTheReport()
    {
        foreach (bool tanker in new[] { false, true })
        {
            Flight bandit = null;
            var (sim, flight, plan) = World(FarOut, count: 4, before: s =>
            {
                if (tanker)
                {
                    var squadron = new Squadron { Id = s.State.NextId(), Name = "9th ARS Detachment", SideId = "blue", BaseId = "atsugi" };
                    var airframe = new Airframe { Id = s.State.NextId(), UnitIni = "usaf_kc-10", Status = AirframeStatus.Airborne };
                    squadron.Airframes.Add(airframe);
                    s.State.Squadrons.Add(squadron);
                    AircraftSpec spec = s.Catalog.Aircraft("usaf_kc-10");
                    var kc10 = new Flight
                    {
                        Id = s.State.NextId(), Name = "Shell 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = "usaf_kc-10", LoadoutName = "Default",
                        Position = GeoPoint.Offset(FarOut, GeoPoint.BearingDeg(FarOut, FieldOf(s, "atsugi")), 150), SpeedKnots = spec.CruiseKnots,
                        FuelNm = spec.CruiseRangeNm, MaxFuelNm = spec.CruiseRangeNm, TankerFuelT = 74,
                    };
                    kc10.Airframes.Add(airframe);
                    s.State.Flights.Add(kc10);
                    return;
                }
                Squadron reds = s.State.Squadrons.First(q => q.Name == "Backfire Regiment");
                bandit = new Flight
                {
                    Id = s.State.NextId(), Name = "Bandit 1", SideId = "red", Nation = "Soviet", SquadronId = reds.Id, UnitIni = "wp_tu-22m2",
                    LoadoutName = "AntiShip", Position = GeoPoint.Offset(FarOut, 90, 5), SpeedKnots = 500, MaxFuelNm = 1500, FuelNm = 1000,
                };
                foreach (Airframe a in reds.Airframes.Where(a => a.Status == AirframeStatus.Ready && a.UnitIni == "wp_tu-22m2").Take(2).ToList())
                {
                    a.Status = AirframeStatus.Airborne;
                    bandit.Airframes.Add(a);
                }
                s.State.Flights.Add(bandit);
            });
            Assert.True(tanker || plan.Units.Count(u => u.Flight == bandit) == 2, "(the enemy's flight in the battle)");
            sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: plan.Units.Where(u => u.Flight != null && !u.Tanker)
                .ToDictionary(u => u.Tag, u => new FlightExit { Reason = BattleFuel.BingoReason, FuelShare = 300.0 / 1500, Left = FlightLeft.Clear }));
            List<string> all = sim.State.Reports.Last().AfterBattle;
            // ((Aircraft can't run out of fuel on the campaign map: sent home, they always reach a base)
            // None lost: with no tanker, home to the nearest field all the same, nothing on the report.)
            Assert.True(Ours(sim).SequenceEqual(tanker ? new[] { "Ripper 1 was short of fuel for any field: a tanker of ours refuels it on its way home." } : new string[0])
                        && sim.State.Flights.Contains(flight) && flight.Returning,
                        $"{(tanker ? "a tanker" : "none")}: {string.Join(" | ", all)}");
            Assert.True(!all.Any(l => l.StartsWith("The enemy lost")) && (tanker || sim.State.Flights.Contains(bandit)), $"the enemy's none lost either: {string.Join(" | ", all)}");
        }
    }

    // The lines are saved with the report; an older save's reports have none (the golden 0.22.1 save: SaveTests).
    public static void AfterTheBattleLinesAreSaved()
    {
        CampaignSim sim = TestWorld.NewSim();
        var (s, flight, plan) = World(GeoPoint.Offset(FieldOf(sim, "misawa"), 90, 100));
        s.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: plan.Units.Where(u => u.Flight == flight)
            .ToDictionary(u => u.Tag, u => new FlightExit { Reason = BattleFuel.OrderedHomeReason, FuelShare = 0.2 }));
        List<string> lines = s.State.Reports.Last().AfterBattle.ToList();
        var header = new CampaignSave.Header { CampaignId = s.State.Definition.Id, CampaignName = s.State.Definition.name, Name = "Test", PlayerSideId = s.State.PlayerSideId };
        string saved = CampaignSave.Write(s.State, header);
        CampaignState loaded = CampaignSave.Read(saved, s.State.Definition, out _, out string refused);
        Assert.True(lines.Count > 0 && loaded != null && loaded.Reports.Last().AfterBattle.SequenceEqual(lines) && CampaignSave.Write(loaded, header) == saved,
                    $"saved and loaded: {string.Join(" | ", loaded?.Reports.Last().AfterBattle ?? new List<string>())} ({refused})");
    }

    // Joker: within about 5 minutes' flying of bingo (JokerNm: the more of its cruise and its burn on station), not at bingo. 300 nm
    // from its field, a reserve of 80 nm of a full 1,000 nm: bingo at 38.5 %, joker from 38.5 % to 42.5 % with 40 nm. None with no
    // joker set or no field. Each aircraft of a flight and of a sortie gets its type's.
    public static void JokerComesAboutFiveMinutesBeforeBingo()
    {
        var home = new GeoPoint(30, 140);
        GeoPoint at = GeoPoint.Offset(home, 270, 300);
        var unit = new BattleUnit { Kind = BattleUnitKind.Aircraft, FullFuelNm = 1000, ReserveNm = 80, HomeField = home, JokerNm = 40 };
        Assert.True(!BattleFuel.Joker(unit, at, 0.43) && BattleFuel.Joker(unit, at, 0.42) && BattleFuel.Joker(unit, at, 0.39), "joker from 42.5 %");
        Assert.True(!BattleFuel.Joker(unit, at, 0.38) && BattleFuel.Bingo(unit, at, 0.38), "at bingo: no longer joker");
        Assert.True(!BattleFuel.Joker(unit, at, 0.53) && BattleFuel.Joker(unit, at, 0.53, burnFactor: 1.4) && !BattleFuel.Joker(unit, at, 0.55, burnFactor: 1.4),
                    "the way home at the game's burn, as bingo's (420 nm: joker from 54.5 %)");
        unit.JokerNm = 0;
        Assert.True(!BattleFuel.Joker(unit, at, 0.40), "no joker set: none");
        unit.JokerNm = 40;
        unit.HomeField = null;
        Assert.True(!BattleFuel.Joker(unit, at, 0.40), "no field: none");
        var spec = new AircraftSpec { CruiseKnots = 480, LoiterKnots = 300, LoiterRangeFactor = 0.6 };
        Assert.True(Math.Abs(BattleFuel.JokerNmOf(spec) - 500.0 * 5 / 60) < 1e-9 && BattleFuel.JokerNmOf(null) == 0, $"5 min of its burn on station: {BattleFuel.JokerNmOf(spec):0.0} nm");
        Assert.True(BattleFuel.JokerText("Ripper 1") == "Ripper 1 joker fuel: about 5 min to bingo", BattleFuel.JokerText("Ripper 1"));

        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = sim.State.Squadrons.First(q => q.Name == "18th TFW"), UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        var (_, flight, plan) = World(GeoPoint.Offset(FieldOf(sim, "atsugi"), 135, 200));
        BattlePlan sortie = sim.Battles.Plan(new Engagement { Id = 3301, Point = new GeoPoint(30.0, 135.0), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now }, deployment);
        Assert.True(plan.Units.Where(u => u.Flight == flight).All(u => Math.Abs(u.JokerNm - BattleFuel.JokerNmOf(sim.Catalog.Aircraft("usn_fa-18a"))) < 1e-9 && u.JokerNm > 0)
                    && sortie.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == "blue").Count(u => u.JokerNm == BattleFuel.JokerNmOf(sim.Catalog.Aircraft("usaf_f-15c")) && u.JokerNm > 0) == 2,
                    "a flight's and a sortie's");
    }

    // Short of home (a field of the battle it reaches is then its home, DivertTo): its reserve gone, the way and 5 nm left. 300 nm
    // from its field with 30 % of 1,000 nm, not with 31 %; at the game's burn for its weight as bingo's; never with no field. ((0.25)
    // The emergency leave it gave, enemy fighters 40 to 110 nm off no longer holding it, went with every hold but a weapon's.)
    public static void ShortOfHomeIsItsWayAndNoReserve()
    {
        var home = new GeoPoint(30, 140);
        var unit = new BattleUnit { Kind = BattleUnitKind.Aircraft, FullFuelNm = 1000, ReserveNm = 80, HomeField = home };
        GeoPoint out300 = GeoPoint.Offset(home, 270, 300);
        Assert.True(BattleFuel.ShortOfHome(unit, out300, 0.30) && !BattleFuel.ShortOfHome(unit, out300, 0.31) && BattleFuel.Bingo(unit, out300, 0.31),
                    "its way and 5 nm: short; 310 nm: at bingo, not short");
        Assert.True(BattleFuel.ShortOfHome(unit, out300, 0.45, burnFactor: 1.5) && !BattleFuel.ShortOfHome(unit, out300, 0.46, burnFactor: 1.5), "at the game's burn");
        unit.HomeField = null;
        Assert.True(!BattleFuel.ShortOfHome(unit, out300, 0.01), "no field: never");
    }

    // The Guide says so: the joker toast, and what the report and the Notices tell of diverted flights; ((0.25) not the emergency
    // leave, gone).
    public static void TheGuideStatesJokerAndDiversions()
    {
        string guide = GuideText.Code();
        Assert.True(guide.Contains("joker fuel, about 5 min to bingo") && guide.Contains("never pauses"), "the joker");
        Assert.True(!guide.Contains("only enemy fighters within 40 nm hold it") && !guide.Contains("enemy fighters 40 to 110 nm off no longer hold them"), "the emergency leave gone");
        Assert.True(guide.Contains("based there once it lands") && guide.Contains("AFTER THE BATTLE") && guide.Contains("a notice"), "diversions on the report and as notices");
    }
}
