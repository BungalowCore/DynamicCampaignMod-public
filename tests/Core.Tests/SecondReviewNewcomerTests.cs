using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Fixes batch R2 (0.22, with a separate raid pause option): what lives in Core. The raids' own pause box, enemy bases as last seen, the shore defences announced, the
// Admiralty's hold progress, strike reports, the war's running totals, flights' fuel and carriers' wings on tiles, countdowns,
// the Shipyard's Replenishment category.
internal static class SecondReviewNewcomerTests
{
    private static TaskForce Named(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // --- EXTRA: "add a separate raid pause option" -----------------------------------------------------------------------

    // A Raid inbound alert pauses by its own box (PauseChoices.Raids), not the alerts'; other alerts by theirs; contacts always;
    // notices by their kind (new ships with fleet news).
    public static void RaidsPauseByTheirOwnBox()
    {
        var raid = new SideMessage { Kind = MessageKind.Air, Level = MessageLevel.Alert, Raid = true };
        var landing = new SideMessage { Kind = MessageKind.Landing, Level = MessageLevel.Alert };
        var contact = new SideMessage { Kind = MessageKind.Contact, Level = MessageLevel.Alert };
        Assert.True(new PauseChoices().Pauses(raid) && new PauseChoices().Raids && new PauseChoices().Alerts, "both ticked by default: a raid pauses");
        Assert.True(!new PauseChoices { Raids = false }.Pauses(raid) && new PauseChoices { Raids = false }.Pauses(landing), "raids unticked: a raid doesn't, a landing does");
        Assert.True(new PauseChoices { Alerts = false }.Pauses(raid) && !new PauseChoices { Alerts = false }.Pauses(landing), "alerts unticked: a raid still does, a landing doesn't");
        Assert.True(new PauseChoices { Alerts = false, Raids = false }.Pauses(contact), "a contact always");
        var built = new SideMessage { Kind = MessageKind.Production, Level = MessageLevel.Notice };
        var back = new SideMessage { Kind = MessageKind.Air, Level = MessageLevel.Notice };
        Assert.True(!new PauseChoices().Pauses(built) && new PauseChoices { Fleet = true }.Pauses(built) && new PauseChoices { Air = true }.Pauses(back)
                    && !new PauseChoices { Air = true }.Pauses(new SideMessage { Kind = MessageKind.Air, Level = MessageLevel.Routine }),
                    "notices by their kind; routine never");

        // The alert itself is marked as a raid's, and (N1: no "a strike that arrives isn't stopped") says what fires
        // over the base now that its SAM sites do.
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        Squadron bombers = sim.State.Squadrons.First(s => s.Name == "Backfire Regiment");
        sim.Air.Launch(sim.Air.Prepare(bombers, "wp_tu-22m2", "AntiShip", 2, "Raid 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(40));
        Flight flight = sim.State.Flights.First(f => f.Name == "Raid 1");
        flight.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "sasebo", Point = sim.State.Position(sim.State.Base("sasebo")) };
        sim.Strikes.WarnRaids();
        SideMessage told = sim.State.Feed.Last(m => m.Text.StartsWith("Raid inbound"));
        Assert.True(told.Raid && told.Level == MessageLevel.Alert && !told.Text.Contains("isn't stopped") && told.Text.Contains("Send fighters to meet them")
                    && (told.Text.Contains("SAM site") || told.Text.Contains("no SAM site")), told.Text);
        Assert.True(!sim.State.Feed.Where(m => m != told).Any(m => m.Raid), "only the raid's alert is marked");
    }

    // --- N2: enemy bases as last seen ---------------------------------------------------------------------------------------

    // (Forces on the intel screen if friendly forces were within 200 nm of the base.) Under the fog an enemy base is
    // unknown until a group of ours comes within 200 nm (a detection sweep looks at it); what it saw is kept as it was, with
    // when, until the next look; Longtian beside Fuzhou shares the look; a base that changes hands is unknown again; without the
    // fog, as it is.
    public static void EnemyBasesAreKnownAsLastSeen()
    {
        CampaignSim sim = BaseDefenceTests.World();
        sim.State.Definition.fogOfWar = true;
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        BaseDefenceTests.Stock(sim, "fuzhou", 1);
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou"), longtian = sim.State.Definition.Base("longtian");
        TaskForce desron = Named(sim, "DESRON 15");
        Assert.True(sim.Invasions.Known("blue", fuzhou) == null, "never looked at: unknown");

        BaseDefenceTests.Out(sim, desron, "fuzhou", 150);
        sim.State.PendingEngagement = null;
        sim.Advance(sim.State.Now.AddMinutes(10));
        BaseSighting seen = sim.Invasions.Known("blue", fuzhou);
        Assert.True(seen != null && seen.Batteries == 4 && seen.Batteries == sim.Invasions.BatteriesOf(fuzhou).Count
                    && seen.Batteries + seen.SamSites + seen.GroundUnits == sim.Invasions.DefendersOf(fuzhou).Count,
                    $"within 200 nm: seen ({seen?.Describe()})");
        Assert.True(seen.Describe().StartsWith("4 anti-ship batteries, ") && sim.Invasions.Known("blue", longtian) == seen, $"its airfield the same look: {seen.Describe()}");
        // (Land units 200 nm, the rest closer.) Its ships and aircraft not from a group 150 nm off; from a flight within 50 nm.
        Assert.True(seen.ForcesAt == null && seen.DescribeForces() == null, "ships and aircraft not seen from 150 nm");
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Any(a => a.Status == AirframeStatus.Ready));
        Airframe scout = squadron.Airframes.First(a => a.Status == AirframeStatus.Ready);
        scout.Status = AirframeStatus.Airborne;
        var recon = new Flight
        {
            Id = sim.State.NextId(), Name = "Recon 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = scout.UnitIni, LoadoutName = "AirToAir",
            Position = GeoPoint.Offset(sim.State.Position(fuzhou), 90, Invasions.ReconNm + 20), SpeedKnots = 400, FuelNm = 1000, MaxFuelNm = 1000,
        };
        recon.Airframes.Add(scout);
        sim.State.Flights.Add(recon);
        sim.Invasions.LookAtBases("blue");
        Assert.True(seen.ForcesAt == null, "a flight 70 nm off: still not");
        recon.Position = GeoPoint.Offset(sim.State.Position(fuzhou), 90, Invasions.ReconNm - 20);
        sim.Invasions.LookAtBases("blue");
        Assert.True(seen.ForcesAt == sim.State.Now && seen.Aircraft == sim.State.Squadrons.Where(s => s.SideId == "red" && (s.BaseId == "fuzhou" || s.BaseId == "longtian") && s.AirliftOf == null)
                        .Sum(s => s.Airframes.Count(a => a.Status != AirframeStatus.Airborne)), $"a flight within 50 nm: the aircraft there ({seen.DescribeForces()})");
        sim.State.Flights.Remove(recon);
        DateTime at = seen.At, forcesAt = seen.ForcesAt.Value;

        // Away (beyond 200 nm), its stocks down to a battery: still as last seen.
        BaseDefenceTests.Out(sim, desron, "fuzhou", 400);
        BaseDefenceTests.Stock(sim, "fuzhou", 0.3);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Invasions.LookAtBases("blue");
        Assert.True(sim.Invasions.Known("blue", fuzhou).Batteries == 4 && sim.Invasions.Known("blue", fuzhou).At == at && sim.Invasions.BatteriesOf(fuzhou).Count == 1,
                    "out of sight: as it was");
        // Back within 200 nm: seen again.
        BaseDefenceTests.Out(sim, desron, "fuzhou", 150);
        sim.Invasions.LookAtBases("blue");
        Assert.True(sim.Invasions.Known("blue", fuzhou).Batteries == 1 && sim.Invasions.Known("blue", fuzhou).At == sim.State.Now
                    && sim.Invasions.Known("blue", fuzhou).ForcesAt == forcesAt, "a new look: its land units as they are now, its ships and aircraft as the flight saw them");

        // A battle beside it lists its defences ashore: seen (the Intelligence panel agrees with the screens).
        BaseDefenceTests.Stock(sim, "fuzhou", 1);
        sim.State.Now = sim.State.Now.AddHours(1);
        var beside = new Engagement { Id = 9204, Point = GeoPoint.Offset(sim.State.Position(fuzhou), 90, 10), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        sim.Invasions.NoteDefences(beside);
        Assert.True(sim.Invasions.Known("blue", fuzhou).Batteries == 4 && sim.Invasions.Known("blue", fuzhou).At == sim.State.Now, "a battle's screens: seen");

        // Taken: the look was of the old holder's; gone.
        sim.Invasions.Capture(fuzhou, "blue", new List<GroundUnit>());
        sim.Invasions.LookAtBases("blue");
        Assert.True(!sim.State.IntelOf("blue").Bases.ContainsKey("fuzhou"), "a base that changed hands: the look dropped");

        // Without the fog: every enemy base as it is.
        sim.State.Definition.fogOfWar = false;
        BaseDefinition other = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red");
        Assert.True(sim.Invasions.Known("blue", other)?.Batteries == sim.Invasions.BatteriesOf(other).Count, "no fog: known as it is");
    }

    // --- N6: shore defences announced ---------------------------------------------------------------------------------------

    // A battle within 25 nm of Fuzhou: its defences ashore are told on the deployment screen and in the briefing ("Ashore within
    // 25 nm: Fuzhou's defences (...) fight in this battle."); ours beside one of our bases "support us"; none far from land.
    public static void ShoreDefencesInABattleAreAnnounced()
    {
        CampaignSim sim = BaseDefenceTests.World();
        BaseDefenceTests.Stock(sim, "fuzhou", 1);
        TaskForce desron = Named(sim, "DESRON 15");
        BaseDefenceTests.Out(sim, desron, "fuzhou", 15);
        var engagement = new Engagement { Id = 9201, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Ranges = ContactRanges.OpenSea };
        engagement.Contacts.Add(desron);
        var (theirs, ours) = sim.Battles.DefencesAshore(engagement, "blue");
        // ("Ashore in this battle: Fuzhou's defences, 15 nm off (...)."; a field of ours in the air join range brings its SAM sites and guns.)
        Assert.True(theirs != null && theirs.StartsWith("Ashore in this battle: Fuzhou's defences, 15 nm off (4 anti-ship batteries (") && theirs.Contains("SAM site")
                    && (ours == null || ours.StartsWith("Ours ashore in this battle:") && !ours.Contains("ground unit")), $"theirs: {theirs} / ours: {ours}");
        Assert.True(sim.Battles.DefendingBases(engagement).Any(b => b.id == "fuzhou" || b.id == "longtian"), "the same places as the battle's");
        Briefing briefing = ContactBriefing.Of(sim, engagement);
        Assert.True(briefing.Sections.First(s => s.Title == "ENEMY FORCES").Lines.Contains(theirs), "in the briefing's enemy forces");

        BaseDefenceTests.Out(sim, desron, "sasebo", 10);
        var home = new Engagement { Id = 9202, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now, Ranges = ContactRanges.OpenSea };
        home.Contacts.Add(desron);
        var (none, support) = sim.Battles.DefencesAshore(home, "blue");
        Assert.True(none == null && support != null && support.StartsWith("Ours ashore in this battle: Sasebo's defences, 10 nm off") && support.Contains("support us."), $"{none} / {support}");
        Assert.True(ContactBriefing.Of(sim, home).Sections.First(s => s.Title == "FRIENDLY FORCES").Lines.Contains(support), "in the briefing's friendly forces");

        var open = new Engagement { Id = 9203, Point = new GeoPoint(30, 150), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        Assert.True(sim.Battles.DefencesAshore(open, "blue") == (null, null), "nothing ashore in the open sea");
    }

    // --- N10: the Admiralty's hold progress says why it stalls ---------------------------------------------------------------

    public static void HoldProgressSaysHowManyAreThere()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = Named(sim, "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        desron.Position = new GeoPoint(30, 135);
        string type = desron.Ships[0].UnitIni;
        desron.Ships.Clear();
        for (int i = 0; i < 2; i++)
            desron.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = type, Name = $"Picket {i + 1}", Fuel = 1 });
        var order = new AdmiraltyOrder { Id = 9301, SideId = "blue", Kind = OrderKind.Barrier, Area = desron.Position, AreaNm = 30, Required = 24, Status = OrderStatus.Active };
        Assert.True(sim.Admiralty.ProgressOf(order) == $"0 of 24 h on the barrier (counts while {Admiralty.HoldWarships} warships of ours are there: 2 now)", sim.Admiralty.ProgressOf(order));
        order.Progress = 24;
        Assert.True(sim.Admiralty.ProgressOf(order) == "24 of 24 h on the barrier", "done: the rule no longer said");
        var route = new AdmiraltyOrder { Id = 9302, SideId = "blue", Kind = OrderKind.ClearRoute, Area = desron.Position, AreaNm = 30, Required = 6 };
        Assert.True(sim.Admiralty.ProgressOf(route).Contains($"counts while {Admiralty.HoldWarships} anti-submarine ships of ours are there"), sim.Admiralty.ProgressOf(route));
        var sink = new AdmiraltyOrder { Id = 9303, SideId = "blue", Kind = OrderKind.Intercept, Required = 2 };
        Assert.True(!sim.Admiralty.ProgressOf(sink).Contains("counts while"), "not an area to hold");
    }

    // --- N12, N19: strike reports and the war's running totals --------------------------------------------------------------

    // A strike's report has its own header (the base struck and the striker), lists only the SAM sites that fire at it and says
    // what they did; it counts as an air strike in the war's figures, not a battle.
    public static void StrikeReportsHaveTheirOwnHeaderAndCountApart()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = BaseDefenceTests.World();
            BaseDefenceTests.Stock(sim, "longtian", 1);
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            wing.BaseId = "kadena";
            GeoPoint over = GeoPoint.Offset(sim.State.Position(longtian), 90, 3);
            var flight = new Flight
            {
                Id = sim.State.NextId(), Name = "Buff 1", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = "usaf_b-52g",
                LoadoutName = "StrikeHeavy", Position = over, SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200,
            };
            foreach (Airframe a in wing.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(4))
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.Weapons["bomb"] = 12 * flight.Airframes.Count;
            sim.State.Flights.Add(flight);
            int raiders = flight.Airframes.Count, others = sim.Invasions.StoredAt(longtian).Count(d => d.Kind != DefenderKind.Sam);
            Assert.True(sim.Missions.StrikeBase(flight, longtian) == null, "strike ordered");
            BattleReport report = sim.State.Reports.Last();
            Assert.True(report.IsStrike && report.StrikeOn == longtian.name && report.Striker == "blue", $"{report.StrikeOn} by {report.Striker}");
            int sams = sim.Strikes.SamsOver(longtian), downed = raiders - flight.Airframes.Count;
            Assert.True(report.Strike.Contains(downed == 0 ? $"none of the {raiders} aircraft was stopped ({sams} SAM site" : "shot down by its SAM sites ("), report.Strike);
            Assert.True(!report.Strike.Contains("aircraft through"), "no more \"all 4 aircraft through\"");
            // (The base's other stored units listed only when the strike destroyed some of them.)
            bool otherLost = sim.Invasions.StoredAt(longtian).Count(d => d.Kind != DefenderKind.Sam) < others;
            Assert.True(report.Sides["red"].Present.Any(p => p.Contains(" defences")) == otherLost && report.Sides["red"].Present.Any(p => p.Contains(" SAM sites")),
                        $"only the SAM sites listed: {string.Join(", ", report.Sides["red"].Present)}");
            Assert.True(sim.State.War.Strikes == 1 && sim.State.War.Battles == 0 && sim.State.War.OurLosses == downed, $"counted as a strike ({sim.State.War.Strikes}, {sim.State.War.Battles})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // The war's figures keep every report, beyond the 100 kept; an older save's are counted once from those it kept.
    public static void WarTotalsKeepEveryReport()
    {
        CampaignSim sim = TestWorld.NewSim();
        BattleReport Won()
        {
            var report = new BattleReport { PlayerSideId = "blue", Where = "test" };
            report.Sides["blue"] = new SideResult { SideId = "blue", Victory = true };
            report.Sides["red"] = new SideResult { SideId = "red" };
            report.Sides["blue"].Lost.Add("a frigate");
            report.Sides["red"].Lost.Add("a destroyer");
            report.Sides["red"].Lost.Add("a submarine");
            return report;
        }
        int before = sim.State.War.Battles;
        for (int i = 0; i < Battles.ReportsKept + 20; i++)
            Battles.Keep(sim.State, Won());
        BattleReport strike = Won();
        strike.Strike = "Air strike on Longtian: little damage done; none of the 2 aircraft was stopped (no SAM site defends it).";
        Battles.Keep(sim.State, strike);
        Assert.True(sim.State.Reports.Count == Battles.ReportsKept, "only the newest reports kept");
        Assert.True(sim.State.War.Battles == before + Battles.ReportsKept + 20 && sim.State.War.Won >= Battles.ReportsKept + 20 && sim.State.War.Strikes == 1
                    && sim.State.War.TheirLosses >= 2 * (Battles.ReportsKept + 21), $"all counted ({sim.State.War.Battles} battles, {sim.State.War.Strikes} strike)");

        // An older save: no figures yet, counted from its reports kept as the campaign comes up.
        sim.State.War = new WarRecord();
        var again = new CampaignSim(sim.State, sim.Nav, sim.Catalog);
        Assert.True(again.State.War.Counted && again.State.War.Battles == Battles.ReportsKept - 1 && again.State.War.Strikes == 1, $"{again.State.War.Battles} from the reports kept");
    }

    // --- N15: flights' fuel and carriers' wings on the deployment tiles -----------------------------------------------------

    public static void TilesShowFuelAndWings()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Any(a => a.Status == AirframeStatus.Ready));
        BaseDefinition field = sim.State.Base(squadron.BaseId);
        Airframe airframe = squadron.Airframes.First(a => a.Status == AirframeStatus.Ready);
        airframe.Status = AirframeStatus.Airborne;
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Test 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = airframe.UnitIni, LoadoutName = "AirToAir",
            Position = GeoPoint.Offset(sim.State.Position(field), 90, 100), SpeedKnots = 400, FuelNm = 1000, MaxFuelNm = 1000,
        };
        flight.Airframes.Add(airframe);
        sim.State.Flights.Add(flight);
        Assert.True(BattleFuel.Describe(sim.State, sim.Air, flight) == "fuel 100 %", BattleFuel.Describe(sim.State, sim.Air, flight));
        flight.FuelNm = 150;
        Assert.True(BattleFuel.Of(sim.State, sim.Air, flight).AtBingo && BattleFuel.Describe(sim.State, sim.Air, flight) == "fuel 15 % (bingo: will turn home)",
                    BattleFuel.Describe(sim.State, sim.Air, flight));

        // A carrier: "wing 18/21 · magazine 40 %"; another ship: none.
        // (The carrier world, so the summary is really tested.)
        CampaignSim carriers = CarrierWingTests.Sim();
        Hull hawk = CarrierWingTests.KittyHawk(carriers);
        ShipSpec spec = carriers.Catalog.Ship(hawk.UnitIni);
        int full = CarrierWings.Full(spec, hawk).Sum(g => g.Count);
        Assert.True(CarrierWings.Summary(spec, hawk) == $"wing {full}/{full} · magazine 100 %", CarrierWings.Summary(spec, hawk));
        CarrierWings.Lose(spec, hawk, CarrierWings.Full(spec, hawk)[0].Aircraft, 2);
        string wing = CarrierWings.Summary(spec, hawk);
        Assert.True(wing == $"wing {full - 2}/{full} · magazine {CarrierWings.MagazineLevel(spec, hawk):P0}" && CarrierWings.Capacity(spec, hawk) != null, wing);
        Hull frigate = Named(carriers, "DESRON 15").Ships[0];
        Assert.True(CarrierWings.Summary(carriers.Catalog.Ship(frigate.UnitIni), frigate) == null, "no wing on a destroyer");
    }

    // --- N28: countdowns to the minute -------------------------------------------------------------------------------------

    public static void CountdownsReadInHoursAndMinutes()
    {
        Assert.True(TimeText.Span(3.2) == "3 h 12 min" && TimeText.Span(4) == "4 h" && TimeText.Span(0.2) == "12 min" && TimeText.Span(0) == "under a minute" && TimeText.Span(0.01) == "1 min",
                    $"{TimeText.Span(3.2)} / {TimeText.Span(4)} / {TimeText.Span(0.2)} / {TimeText.Span(0)}");
        var now = new DateTime(1985, 6, 4, 9, 48, 0, DateTimeKind.Utc);
        Assert.True(TimeText.Countdown(now, 3.2) == "13:00Z (3 h 12 min)" && TimeText.Countdown(now, 15.2) == "5 Jun 01:00Z (15 h 12 min)" && TimeText.Countdown(now, 0.005) == "now", $"{TimeText.Countdown(now, 3.2)} / {TimeText.Countdown(now, 15.2)}");
    }

    // --- N8: the Shipyard's Replenishment category --------------------------------------------------------------------------

    public static void ReplenishmentShipsHaveTheirOwnCategory()
    {
        Assert.True(UnitCategories.OfShip("AOE", true) == UnitCategories.Replenishment && UnitCategories.OfShip("AOE", false) == "Other ships"
                    && UnitCategories.OfShip("DDG", false) == "Destroyers", "by the campaign's list, not the hull code");
        Assert.True(UnitCategories.OrderOf("Amphibious") < UnitCategories.OrderOf(UnitCategories.Replenishment)
                    && UnitCategories.OrderOf(UnitCategories.Replenishment) < UnitCategories.OrderOf("Other ships"), "after Amphibious, before Other ships");
        CampaignDefinition east = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        Assert.True(new[] { "usn_aoe_sacramento", "usn_ao_t2", "usn_ae_kilauea" }.All(u => Replenishment.Carrier(east, u)), "Sacramento, the T2 oiler and Kilauea");
    }
}
