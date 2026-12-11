using System;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.4: a mission given while the flight is still on the ground, arming or already armed, is flown the
// moment it is armed) Sim/Missions.Ground: an order given through a pending flight's stand-in is kept on it and nothing takes off; armed, it
// takes off on it, told in one line, no "holding for orders"; an armed held flight goes at once; Keep relieved begins at take-off; an order
// no longer possible keeps it armed and held, told once; aircraft lost on the ground leave the order to the rest; a runway out keeps it
// waiting with its order; no order for a flight with its job already, nor the AI's; Cancel, Clear the order, a new order; the save; the texts.
// (A carrier's: CarrierAirTests.AnOrderGivenOnDeckFliesFromHer.)
internal static class GroundOrderTests
{
    private const string Fighter = "usaf_f-15c";

    private static CampaignSim NewSim()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static GeoPoint Kadena(CampaignSim sim) => sim.State.Position(sim.State.Base("kadena"));
    private static string KadenaName(CampaignSim sim) => sim.State.Base("kadena").name;
    private static Squadron Eagles(CampaignSim sim) => sim.State.Squadrons.First(s => s.Name == "18th TFW");

    // `count` F-15Cs of Kadena armed (READY: held once armed).
    private static PendingFlight Ready(CampaignSim sim, int count = 2, string callsign = "Eagle 1")
    {
        PendingFlight pending = sim.Air.Prepare(Eagles(sim), Fighter, "AirToAir", count, callsign, launchWhenReady: false, out string refused);
        Assert.True(pending != null, $"(armed: {refused})");
        return pending;
    }

    private static void Minutes(CampaignSim sim, int minutes, int each = 2)
    {
        for (int i = 0; i < minutes; i += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    // On until the pending flight is armed (its ReadyAt passed).
    private static void UntilArmed(CampaignSim sim, PendingFlight pending)
    {
        for (int i = 0; i < 200 && pending.ReadyAt > sim.State.Now; i++)
            Minutes(sim, 2);
        Assert.True(pending.ReadyAt <= sim.State.Now, "(armed)");
    }

    private static Flight Up(CampaignSim sim, string callsign) => sim.State.Flights.SingleOrDefault(f => f.Name == callsign);

    private static int Lines(CampaignSim sim, string start) => sim.State.Messages.Count(m => m.Text.StartsWith(start, StringComparison.Ordinal));

    // Given while it arms: kept on it, it is told to go once armed, nothing takes off, no line; the stand-in counts from the field on a full tank
    // and is never one of the flights.
    public static void AnOrderGivenWhileArmingIsKeptAndNothingTakesOff()
    {
        CampaignSim sim = NewSim();
        PendingFlight pending = Ready(sim);
        Flight standIn = sim.Missions.StandIn(pending);
        Assert.True(standIn != null && standIn.OnGround == pending && standIn.Id == pending.Id && standIn.Name == "Eagle 1" && !sim.State.Flights.Contains(standIn)
                    && sim.State.LiveFlight(standIn), "a stand-in, not one of the flights");
        Assert.True(GeoPoint.DistanceNm(standIn.Position, Kadena(sim)) < 0.01 && standIn.FuelNm == standIn.MaxFuelNm
                    && Math.Abs(standIn.MaxFuelNm - sim.Catalog.Aircraft(Fighter).RangeNm(sim.Catalog.Aircraft(Fighter).Loadout("AirToAir"))) < 1e-6
                    && standIn.Airframes.SequenceEqual(pending.Airframes) && standIn.Weapons.Values.Sum() == pending.Weapons.Values.Sum(), "at its field, a full tank, its aircraft and weapons");
        Assert.True(ReferenceEquals(sim.Missions.StandIn(pending), standIn), "one stand-in while it is pending");
        int messages = sim.State.Messages.Count;
        GeoPoint over = GeoPoint.Offset(Kadena(sim), 90, 150);
        Assert.True(sim.Missions.Cap(standIn, over) == null, "ordered");
        Assert.True(pending.Order != null && pending.Order.Kind == MissionKind.Cap && GeoPoint.DistanceNm(pending.Order.Point, over) < 0.01 && pending.LaunchWhenReady && !pending.OrderRelieved,
                    "kept on the pending flight, to go when armed");
        Assert.True(Up(sim, "Eagle 1") == null && sim.State.PendingFlights.Contains(pending) && sim.State.Messages.Count == messages, "nothing took off, nothing told");
        Assert.True(sim.Missions.StandIn(pending).Mission == pending.Order, "the stand-in carries the order");
    }

    // Armed, it takes off on it and flies the mission, told in one routine line naming it; no "holding over the field" nor "Eagle 1: ..." line.
    public static void ItTakesOffOnItsOrderWhenArmed()
    {
        CampaignSim sim = NewSim();
        PendingFlight pending = Ready(sim);
        GeoPoint over = GeoPoint.Offset(Kadena(sim), 90, 150);
        Assert.True(sim.Missions.Cap(sim.Missions.StandIn(pending), over) == null, "(ordered)");
        for (int i = 0; i < 100 && Up(sim, "Eagle 1") == null; i++)
            Minutes(sim, 2);
        Flight flight = Up(sim, "Eagle 1");
        Assert.True(flight != null && !sim.State.PendingFlights.Contains(pending) && flight.Airframes.Count == 2, "up once armed");
        Assert.True(flight.Mission?.Kind == MissionKind.Cap && GeoPoint.DistanceNm(flight.Mission.Point, over) < 0.01 && flight.Route.Count > 0, "on its combat air patrol");
        SideMessage line = sim.State.Messages.Single(m => m.Text.StartsWith("Eagle 1 airborne from", StringComparison.Ordinal));
        Assert.True(line.Text.StartsWith($"Eagle 1 airborne from {KadenaName(sim)} (AirToAir): on combat air patrol over ", StringComparison.Ordinal) && line.Text.EndsWith(".")
                    && line.Level == MessageLevel.Routine && !line.FlightReady, $"one routine line naming it: {line.Text}");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("holding over the field")) && Lines(sim, "Eagle 1: ") == 0, "no hold, no line of its own");
        Assert.True(sim.Missions.StandIn(pending) == null, "the stand-in gone with its pending flight");
    }

    // An armed, held flight (READY) given a mission takes off at once on it.
    public static void AnArmedHeldFlightTakesOffAtOnce()
    {
        CampaignSim sim = NewSim();
        PendingFlight pending = Ready(sim);
        UntilArmed(sim, pending);
        Minutes(sim, 4);
        Assert.True(Up(sim, "Eagle 1") == null && !pending.LaunchWhenReady, "(armed and held)");
        DateTime at = sim.State.Now;
        Assert.True(sim.Missions.Search(sim.Missions.StandIn(pending), GeoPoint.Offset(Kadena(sim), 45, 120)) == null, "ordered");
        Flight flight = Up(sim, "Eagle 1");
        Assert.True(flight != null && sim.State.Now == at && flight.Mission?.Kind == MissionKind.Search, "up at once, searching");
        Assert.True(!sim.State.PendingFlights.Contains(pending) && pending.Order != null, "(off the ground)");
    }

    // Keep relieved: the tick kept on the order, the station begun as it takes off (not before).
    public static void KeptRelievedBeginsAtTakeOff()
    {
        CampaignSim sim = NewSim();
        PendingFlight pending = Ready(sim);
        Assert.True(sim.Missions.Cap(sim.Missions.StandIn(pending), GeoPoint.Offset(Kadena(sim), 90, 150), relieved: true) == null, "(ordered, relieved)");
        Assert.True(pending.OrderRelieved && sim.State.ReliefStations.Count == 0, "the tick kept, no station yet");
        for (int i = 0; i < 100 && Up(sim, "Eagle 1") == null; i++)
            Minutes(sim, 2);
        Flight flight = Up(sim, "Eagle 1");
        ReliefStation station = sim.State.ReliefStations.SingleOrDefault();
        Assert.True(flight != null && station != null && station.FlightId == flight.Id && flight.Mission.StationId == station.Id && sim.Missions.IsRelieved(flight), "relieved from its take-off");
        // (One line: the take-off names the station, no "kept relieved" line of its own.)
        Assert.True(Lines(sim, "Eagle 1") == 1 && Lines(sim, "Eagle 1: kept relieved") == 0, $"one line: {string.Join(" | ", sim.State.Messages.Where(m => m.Text.StartsWith("Eagle 1")).Select(m => m.Text))}");
        SideMessage up = sim.State.Messages.Single(m => m.Text.StartsWith("Eagle 1 airborne from", StringComparison.Ordinal));
        Assert.True(up.Text.Contains(", relieved. Keep relieved: CAP ") && up.Text.EndsWith("."), $"its station named: {up.Text}");
        // (Beyond a relief's reach the order is refused on the ground as in the air: nothing kept.)
        PendingFlight far = Ready(sim, 2, "Eagle 2");
        string refused = sim.Missions.Cap(sim.Missions.StandIn(far), GeoPoint.Offset(Kadena(sim), 90, 3000), relieved: true);
        Assert.True(refused != null && refused.Contains("can't be kept relieved there") && far.Order == null && !far.LaunchWhenReady, $"refused as in the air: {refused}");
    }

    // Its order no longer possible as it is armed: it stays armed on the ground, held, its order gone, told once.
    public static void AnOrderNoLongerPossibleKeepsItOnTheGround()
    {
        CampaignSim sim = NewSim();
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(Kadena(sim), 0, 80);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        PendingFlight pending = Ready(sim);
        Assert.True(sim.Missions.Cover(sim.Missions.StandIn(pending), group) == null && pending.Order.Kind == MissionKind.Cover, "(ordered to cover it)");
        sim.State.TaskForces.Remove(group);
        UntilArmed(sim, pending);
        Minutes(sim, 10);
        Assert.True(Up(sim, "Eagle 1") == null && sim.State.PendingFlights.Contains(pending) && pending.Airframes.All(a => a.Status == AirframeStatus.Armed), "armed on the ground");
        Assert.True(pending.Order == null && !pending.OrderRelieved && !pending.LaunchWhenReady, "its order gone, held as after READY");
        string text = $"{KadenaName(sim)}: Eagle 1 is armed but can't fly its order: the group it was to cover is gone. It waits for orders (AIR OPS).";
        Assert.True(sim.State.Messages.Count(m => m.Text == text && m.Level == MessageLevel.Notice) == 1, $"told once: {sim.State.Messages.LastOrDefault(m => m.Text.Contains("Eagle 1"))?.Text}");
        Assert.True(!sim.State.Messages.Any(m => m.Text.StartsWith($"{KadenaName(sim)}: Eagle 1 (") && m.Text.Contains("armed, waiting to launch")), "no second notice");
    }

    // Aircraft lost on the ground while it arms (an aircraft taken off it, Battles.LeaveFlight): those left fly the order;
    // with none left the order goes with the flight.
    public static void AircraftLostWhileArmingLeaveTheOrderToTheRest()
    {
        CampaignSim sim = NewSim();
        PendingFlight pending = Ready(sim, 4);
        Assert.True(sim.Missions.Cap(sim.Missions.StandIn(pending), GeoPoint.Offset(Kadena(sim), 90, 150)) == null, "(ordered)");
        var loadout = sim.Catalog.Aircraft(Fighter).Loadout("AirToAir");
        Assert.True(Battles.LeaveFlight(sim.State, pending, pending.Airframes[0], loadout), "(one aircraft gone)");
        Assert.True(sim.Missions.StandIn(pending).Airframes.Count == 3 && pending.Order != null, "the order stays with the three");
        for (int i = 0; i < 100 && Up(sim, "Eagle 1") == null; i++)
            Minutes(sim, 2);
        Flight flight = Up(sim, "Eagle 1");
        Assert.True(flight != null && flight.Airframes.Count == 3 && flight.Mission?.Kind == MissionKind.Cap, "the three fly it");
        PendingFlight lost = Ready(sim, 1, "Eagle 2");
        Assert.True(sim.Missions.Cap(sim.Missions.StandIn(lost), GeoPoint.Offset(Kadena(sim), 90, 150)) == null, "(ordered)");
        Battles.LeaveFlight(sim.State, lost, lost.Airframes[0], loadout);
        Assert.True(!sim.State.PendingFlights.Contains(lost) && sim.Missions.StandIn(lost) == null, "the last gone: the flight and its order with it");
    }

    // A runway out: it waits armed with its order, and goes once the runway is back.
    public static void ARunwayOutKeepsItWaitingWithItsOrder()
    {
        CampaignSim sim = NewSim();
        PendingFlight pending = Ready(sim);
        Assert.True(sim.Missions.Cap(sim.Missions.StandIn(pending), GeoPoint.Offset(Kadena(sim), 90, 150)) == null, "(ordered)");
        sim.State.RunwayDamagedUntil["kadena"] = pending.ReadyAt.AddMinutes(60);
        UntilArmed(sim, pending);
        Minutes(sim, 20);
        Assert.True(Up(sim, "Eagle 1") == null && pending.Order != null && pending.LaunchWhenReady, "waiting, armed, with its order");
        string line = AirOpsList.PendingLine(pending, sim.State.Now, sim.Air.LaunchRefused(pending), "Combat air patrol");
        Assert.True(line.StartsWith("Eagle 1 · AirToAir · Combat air patrol · armed · Runway out until ", StringComparison.Ordinal), $"its row says why: {line}");
        for (int i = 0; i < 60 && Up(sim, "Eagle 1") == null; i++)
            Minutes(sim, 2);
        Assert.True(Up(sim, "Eagle 1")?.Mission?.Kind == MissionKind.Cap, "gone once the runway is back, on its order");
    }

    // No order for a pending flight with its job already, nor for the AI's.
    public static void NoOrderForAFlightWithItsJobOrTheEnemys()
    {
        CampaignSim sim = NewSim();
        GeoPoint over = GeoPoint.Offset(Kadena(sim), 90, 150);
        foreach (var (what, set) in new (string, Action<PendingFlight>)[]
                 {
                     ("a relief's", p => p.StationId = 1), ("an alert line's", p => p.AlertLineId = 1), ("a front support's", p => p.FrontSupportId = 1),
                     ("a rebase's", p => p.Rebase = new RebaseOrder { ToId = "misawa" }), ("a commander's", p => p.Commanded = true),
                 })
        {
            PendingFlight pending = Ready(sim, 1, "Job 1");
            set(pending);
            Flight standIn = sim.Missions.StandIn(pending);
            string refused = sim.Missions.Cap(standIn, over);
            Assert.True(sim.Missions.GroundRefused(pending) != null && refused != null && pending.Order == null && !pending.LaunchWhenReady, $"{what}: refused ({refused})");
            sim.Air.Cancel(pending);
        }
        // (The enemy's, on its field: put there as its own AI would arm it.)
        Squadron theirs = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        string type = theirs.Airframes[0].UnitIni;
        var enemy = new PendingFlight { Id = sim.State.NextId(), Callsign = "Red 1", SquadronId = theirs.Id, UnitIni = type, LoadoutName = sim.Catalog.Aircraft(type).Loadouts[0].Name, ReadyAt = sim.State.Now.AddMinutes(30) };
        enemy.Airframes.Add(theirs.Airframes[0]);
        sim.State.PendingFlights.Add(enemy);
        Assert.True(sim.Missions.GroundRefused(enemy) == "That flight is not ours." && sim.Missions.Cap(sim.Missions.StandIn(enemy), over) != null && enemy.Order == null, "not the enemy's");
    }

    // Cancel stands it down, its stocks back, the order gone with it; Clear the order holds it armed for orders, as after READY; a new order
    // replaces the old.
    public static void CancelClearAndReplace()
    {
        CampaignSim sim = NewSim();
        BaseStock stock = sim.State.StockOf("kadena");
        double fuel = stock.JetFuelT;
        int ammo = stock.Ammo.Values.Sum();
        PendingFlight pending = Ready(sim);
        Assert.True(sim.Missions.Cap(sim.Missions.StandIn(pending), GeoPoint.Offset(Kadena(sim), 90, 150)) == null, "(ordered)");
        sim.Air.Cancel(pending);
        Assert.True(!sim.State.PendingFlights.Contains(pending) && Math.Abs(stock.JetFuelT - fuel) < 1e-6 && stock.Ammo.Values.Sum() == ammo && sim.Missions.StandIn(pending) == null
                    && pending.Airframes.All(a => a.Status == AirframeStatus.Ready), "Cancel: stood down, the stocks back, the order gone with it");

        PendingFlight next = Ready(sim, 2, "Eagle 2");
        Flight standIn = sim.Missions.StandIn(next);
        Assert.True(sim.Missions.Cap(standIn, GeoPoint.Offset(Kadena(sim), 90, 150)) == null, "(ordered)");
        Assert.True(sim.Missions.Search(standIn, GeoPoint.Offset(Kadena(sim), 0, 100), 80) == null && next.Order.Kind == MissionKind.Search && Math.Abs(next.Order.AreaNm - 80) < 1e-9,
                    "a new order replaces it");
        sim.Missions.ClearOrder(standIn);
        Assert.True(next.Order == null && !next.LaunchWhenReady && sim.Missions.StandIn(next).Mission == null, "Clear the order");
        UntilArmed(sim, next);
        Minutes(sim, 6);
        Assert.True(Up(sim, "Eagle 2") == null && sim.State.Messages.Any(m => m.Text.Contains("Eagle 2 (") && m.Text.Contains("armed, waiting to launch")),
                    "held armed for orders, told as after READY");
    }

    // The order kept in a save, and an older save (no Order) loads with none.
    public static void TheOrderIsSaved()
    {
        CampaignSim sim = NewSim();
        PendingFlight pending = Ready(sim);
        GeoPoint over = GeoPoint.Offset(Kadena(sim), 90, 150);
        Assert.True(sim.Missions.Cap(sim.Missions.StandIn(pending), over, relieved: true) == null, "(ordered)");
        PendingFlight plain = Ready(sim, 2, "Eagle 2");
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 25, 12, 0, 0),
            CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        PendingFlight back = loaded.PendingFlights.Single(p => p.Callsign == "Eagle 1");
        Assert.True(back.Order != null && back.Order.Kind == MissionKind.Cap && GeoPoint.DistanceNm(back.Order.Point, over) < 1e-6 && back.OrderRelieved && back.LaunchWhenReady, "the order kept");
        Assert.True(loaded.PendingFlights.Single(p => p.Callsign == "Eagle 2").Order == null, "none on the other");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        sim.Missions.ClearOrder(sim.Missions.StandIn(pending));
        string older = CampaignSave.Write(sim.State, header);
        string stripped = older.Replace(",\"Order\":null", "").Replace(",\"OrderRelieved\":false", "");
        Assert.True(stripped.Length < older.Length, "(an older save's pending flights, without the fields)");
        CampaignState old = CampaignSave.Read(stripped, sim.State.Definition, out _, out refused);
        Assert.True(old != null && old.PendingFlights.Count == sim.State.PendingFlights.Count && old.PendingFlights.All(p => p.Order == null && !p.OrderRelieved), $"an older save loads with none ({refused})");
    }

    // The texts: the row's line, the take-off line, the notice and its reason, the MISSION panel's Now and Takes off.
    public static void TheTexts()
    {
        var now = new DateTime(1985, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var pending = new PendingFlight { Callsign = "Ram 1", LoadoutName = "Strike", ReadyAt = now.AddMinutes(31), LaunchWhenReady = true };
        Assert.True(AirOpsList.PendingLine(pending, now, null, "Strike Shanghai-Dachang AB") == "Ram 1 · Strike · Strike Shanghai-Dachang AB when armed, ready in 31 min",
                    AirOpsList.PendingLine(pending, now, null, "Strike Shanghai-Dachang AB"));
        Assert.True(AirOpsList.PendingLine(pending, now, null) == "Ram 1 · Strike · launches when armed, ready in 31 min", "without an order, as before");
        Assert.True(AirOpsList.AirborneOnOrder("Ram 1", "JASDF Tsuiki", "Strike", "flying to strike Shanghai-Dachang AB") == "Ram 1 airborne from JASDF Tsuiki (Strike): flying to strike Shanghai-Dachang AB.",
                    "the take-off line");
        Assert.True(AirOpsList.OrderDroppedText("JASDF Tsuiki", "Ram 1", "Shanghai-Dachang AB is not the enemy's.")
                    == "JASDF Tsuiki: Ram 1 is armed but can't fly its order: Shanghai-Dachang AB is not the enemy's. It waits for orders (AIR OPS).", "the notice, a name kept");
        Assert.True(AirOpsList.OrderReason("Ram 1", "Ram 1: only one of our groups at sea can be covered.") == "only one of our groups at sea can be covered", "its callsign dropped");
        Assert.True(AirOpsList.OrderReason("Ram 1", "No enemy base left.") == "no enemy base left", "a plain word in lower case");
        Assert.True(AirOpsList.GroundNow("JASDF Tsuiki", now.AddMinutes(31), now) == "Now: Arming at JASDF Tsuiki · ready in 31 min"
                    && AirOpsList.GroundNow("USS Midway", now, now) == "Now: Armed at USS Midway", "the panel's Now line");
        Assert.True(AirOpsList.TakesOffLabel == "Takes off" && AirOpsList.TakesOff(now.AddMinutes(31), now) == "when armed, in 31 min" && AirOpsList.TakesOff(now, now) == "at once",
                    "the preview's Takes off");
        Assert.True(AirOpsList.ClearOrderLabel == "Clear the order" && AirOpsList.ClearOrderTip == "It waits armed on the ground for orders, as after READY."
                    && AirOpsList.MissionTip == "Give it its mission now: it takes off on it as soon as it is armed.", "the button's and the chip's words");
        // (A strike over at once ends after its loadout; a relieved one names its station.)
        Assert.True(AirOpsList.AirborneOnOrder("Ram 1", "JASDF Tsuiki", "Strike", "") == "Ram 1 airborne from JASDF Tsuiki (Strike)." , "nothing to describe: as the plain line");
        Assert.True(AirOpsList.AirborneOnOrder("Hawk 2", "Andersen AFB", "AirToAir", "on combat air patrol over 13.6°N 144.9°E, relieved", "Keep relieved: CAP over Wake Island")
                    == "Hawk 2 airborne from Andersen AFB (AirToAir): on combat air patrol over 13.6°N 144.9°E, relieved. Keep relieved: CAP over Wake Island.", "a relieved one's station");
        Assert.True(AirOpsList.OrderReason("Ram 1", "Capt. Harlan's field is gone. Later.") == "Capt. Harlan's field is gone", "an abbreviation is no sentence's end");
    }

    // (The Notice for each refusal the order paths give, made by the real orders on a real stand-in: each reads as one plain sentence,
    // never its advice ("Untick Keep relieved to fly it once.").
    public static void TheNoticeReadsEachRefusal()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.tankers["usaf_kc-10"] = new TankerDefinition { fuelT = 90 });
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        string at = KadenaName(sim);
        PendingFlight pending = Ready(sim);
        Flight standIn = sim.Missions.StandIn(pending);
        string Notice(string why) => AirOpsList.OrderDroppedText(at, "Eagle 1", why);
        string head = $"{at}: Eagle 1 is armed but can't fly its order: ", tail = ". It waits for orders (AIR OPS).";
        var said = new System.Collections.Generic.List<string>();
        void Reads(string why, string reason, bool exact = true)
        {
            Assert.True(why != null, $"(a refusal for \"{reason}\")");
            string notice = Notice(why);
            said.Add(notice);
            Assert.True(notice.StartsWith(head + reason, StringComparison.Ordinal) && notice.EndsWith(tail, StringComparison.Ordinal) && (!exact || notice == head + reason + tail)
                        && !notice.Contains("Untick") && !notice.Contains("..") && notice.Count(c => c == '.') >= 1, $"{why} → {notice}");
        }
        // Kept relieved beyond a relief's reach (Missions.ReachRefused).
        Reads(sim.Missions.Cap(standIn, GeoPoint.Offset(Kadena(sim), 90, 3000), relieved: true), "it can't be kept relieved there: the patrol is ", exact: false);
        // A strike: its own field (BaseStrikes.Refused: not the enemy's), a loadout that can't strike, a rail node that is none, a land site
        // that is none.
        Reads(sim.Strikes.Refused(standIn, sim.State.Base("kadena")), $"{at} is not the enemy's");
        BaseDefinition enemy = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red");
        Reads(sim.Strikes.Refused(standIn, enemy), "it flies AirToAir: a strike on a base needs a strike loadout (Strike, StrikeHeavy, StrikePrecision, LandAttack)");
        Reads(sim.Strikes.RailRefused(standIn, "nowhere"), "that is no rail target");
        Reads(sim.Strikes.SiteRefused(standIn, 987654), "that is no land site");
        // A group to cover in port, gone (OrderStillRefused's own words).
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(group);
        group.Position = GeoPoint.Offset(Kadena(sim), 0, 80);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        Assert.True(sim.Missions.Cover(standIn, group) == null, "(ordered to cover it)");
        string port = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind != BaseKind.AirBase).id;
        group.PortId = port;
        Assert.True(!group.AtSea, "(in port)");
        Reads(sim.Missions.OrderStillRefused(pending), "DESRON 15 is in port");
        sim.State.TaskForces.Remove(group);
        Reads(sim.Missions.OrderStillRefused(pending), "the group it was to cover is gone");
        // A tanker with nothing to give, on station (Tankers.TankerRefused).
        var tankers = new Squadron { Id = sim.State.NextId(), Name = "Test Tankers", SideId = "blue", BaseId = "kadena" };
        tankers.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_kc-10", Status = AirframeStatus.Ready, TankerFuelT = 0 });
        sim.State.Squadrons.Add(tankers);
        sim.State.StockOf("kadena").JetFuelT += 200;
        PendingFlight dry = sim.Air.Prepare(tankers, "usaf_kc-10", "Default", 1, "Eagle 1", false, out string why1);
        Assert.True(dry != null, $"(the tanker armed: {why1})");
        Reads(sim.Missions.TankerStation(sim.Missions.StandIn(dry), GeoPoint.Offset(Kadena(sim), 90, 150)),
              "it has no fuel to give: a tanker loads on the ground, from its airfield's jet fuel");
        // Its post or the lessons changed since (GroundRefused first).
        dry.AlertLineId = 1;
        dry.Order = new GroupMission { Kind = MissionKind.TankerStation, Point = Kadena(sim) };
        Reads(sim.Missions.OrderStillRefused(dry), "you can no longer order its field or carrier");
        foreach (string notice in said)
            Console.WriteLine($"        {notice}");
    }

    // (A strike on a base ordered on the ground: armed, it takes off on it ("flying to strike ..."); an
    // ARMED held flight given a strike goes at once (the branch that is no relievable patrol's).
    public static void AStrikeOrderedOnTheGroundFliesIt()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = NewSim();
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            wing.BaseId = "kadena";
            Logistics.AddAircraftStores(sim.State.StockOf("kadena"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
            sim.State.StockOf("kadena").JetFuelT += 200;
            PendingFlight pending = sim.Air.Prepare(wing, "usaf_b-52g", "StrikeHeavy", 2, "Buff 1", false, out string why);
            Assert.True(pending != null, $"(armed: {why})");
            Flight standIn = sim.Missions.StandIn(pending);
            BaseDefinition target = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red")
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), Kadena(sim))).FirstOrDefault(b => sim.Strikes.Refused(standIn, b) == null);
            Assert.True(target != null, "(an enemy base in its reach)");
            Assert.True(sim.Missions.StrikeBase(standIn, target) == null && pending.Order?.Kind == MissionKind.StrikeBase && pending.Order.BaseId == target.id && pending.LaunchWhenReady,
                        "ordered on the ground");
            Assert.True(MissionNames.Of(sim, sim.Missions.StandIn(pending)) == $"Strike {target.name}" && Up(sim, "Buff 1") == null, "named as the airborne row names it; nothing up");
            for (int i = 0; i < 100 && Up(sim, "Buff 1") == null; i++)
                Minutes(sim, 2);
            Flight buff = Up(sim, "Buff 1");
            Assert.True(buff != null && (buff.Mission?.Kind == MissionKind.StrikeBase && buff.Mission.BaseId == target.id), "up on its strike");
            SideMessage line = sim.State.Messages.Single(m => m.Text.StartsWith("Buff 1 airborne from", StringComparison.Ordinal));
            Assert.True(line.Text == $"Buff 1 airborne from {KadenaName(sim)} (StrikeHeavy): flying to strike {target.name}.", $"one line: {line.Text}");

            // An armed, held one: off at once.
            PendingFlight held = sim.Air.Prepare(wing, "usaf_b-52g", "StrikeHeavy", 2, "Buff 2", false, out why);
            Assert.True(held != null, $"(armed: {why})");
            UntilArmed(sim, held);
            DateTime now = sim.State.Now;
            Assert.True(sim.Missions.StrikeBase(sim.Missions.StandIn(held), target) == null, "(ordered, armed)");
            Assert.True(Up(sim, "Buff 2")?.Mission?.Kind == MissionKind.StrikeBase && sim.State.Now == now && !sim.State.PendingFlights.Contains(held), "off at once on its strike");
            // (Strike a rail target: only with a land war's rail, which this world has not; StrikeRail goes the same way, Missions.Give.)
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // (A tanker's station ordered on the ground: it takes off with its load and flies to it.)
    public static void ATankerStationOrderedOnTheGround()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.tankers["usaf_kc-10"] = new TankerDefinition { fuelT = 90 });
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        var tankers = new Squadron { Id = sim.State.NextId(), Name = "Test Tankers", SideId = "blue", BaseId = "kadena" };
        tankers.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_kc-10", Status = AirframeStatus.Ready, TankerFuelT = 90 });
        sim.State.Squadrons.Add(tankers);
        sim.State.StockOf("kadena").JetFuelT += 200;
        PendingFlight pending = sim.Air.Prepare(tankers, "usaf_kc-10", "Default", 1, "Shell 1", false, out string why);
        Assert.True(pending != null, $"(armed: {why})");
        Flight standIn = sim.Missions.StandIn(pending);
        Assert.True(standIn.TankerFuelT == 90 && pending.Airframes[0].TankerFuelT == 90, "its load counted, not taken off its aircraft");
        GeoPoint over = GeoPoint.Offset(Kadena(sim), 90, 150);
        Assert.True(sim.Missions.TankerStation(standIn, over) == null && pending.Order?.Kind == MissionKind.TankerStation, "ordered on the ground");
        for (int i = 0; i < 100 && Up(sim, "Shell 1") == null; i++)
            Minutes(sim, 2);
        Flight shell = Up(sim, "Shell 1");
        Assert.True(shell != null && shell.Mission?.Kind == MissionKind.TankerStation && shell.TankerFuelT >= 89 && shell.Route.Count > 0, "up, on its station, its load aboard");
        Assert.True(sim.State.Messages.Single(m => m.Text.StartsWith("Shell 1 airborne from", StringComparison.Ordinal)).Text.Contains(": on tanker station over "), "told");
    }

    // ((Item 2) While the lessons run, an order on the ground follows LAUNCH's own gate (AIR OPS' "launch:<squadron id>"): refused with
    // the lesson's line before the lesson that opens it, given after; the MISSION panel (Career.MayOrder) says the same.
    public static void TheLessonsGateItAsLaunch()
    {
        const string tutorial = "black_sea_1985_tutorial";
        CampaignDefinition definition = GameMasterWorlds.Def(tutorial);
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = "blue", NewRules = true }), GameMasterWorlds.Nav(tutorial), catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        // (The squadron and the lesson whose LAUNCH opens it, found in the lessons' data: VP-11 at Sinop in lesson 5 as written.)
        int steps = Lessons.Data(state).steps.Count, opensAt = 0;
        Squadron squadron = null;
        foreach (Squadron s in state.Squadrons.Where(s => s.SideId == "blue" && s.Airframes.Count > 0))
        {
            for (int step = 1; step <= steps && opensAt == 0; step++)
            {
                state.Lesson.Step = step;
                if (Lessons.Allows(state, "launch:" + s.Id))
                    opensAt = step;
            }
            if (opensAt > 1)
            {
                squadron = s;
                break;
            }
            opensAt = 0;
        }
        Assert.True(squadron != null, "(a squadron a later lesson opens LAUNCH for)");
        string type = squadron.Airframes[0].UnitIni;
        var pending = new PendingFlight { Id = state.NextId(), Callsign = "Lesson 1", SquadronId = squadron.Id, UnitIni = type, LoadoutName = catalog.Aircraft(type).Loadouts[0].Name, ReadyAt = state.Now.AddMinutes(30) };
        pending.Airframes.Add(squadron.Airframes[0]);
        state.PendingFlights.Add(pending);
        string key = "launch:" + squadron.Id;
        state.Lesson.Step = 1;
        Assert.True(!Lessons.Allows(state, key) && sim.Missions.GroundRefused(pending) == Lessons.Refused(state, key) && sim.Missions.GroundRefused(pending) != null
                    && !Career.MayOrder(state, sim.Missions.StandIn(pending)), $"lesson 1: refused with the lesson's line ({sim.Missions.GroundRefused(pending)})");
        state.Lesson.Step = opensAt;
        Assert.True(Lessons.Allows(state, key), $"(lesson {opensAt} opens its LAUNCH)");
        Assert.True(sim.Missions.GroundRefused(pending) == null && Career.MayOrder(state, sim.Missions.StandIn(pending)), $"lesson {opensAt}: open ({sim.Missions.GroundRefused(pending)})");
    }

    // (In Career, a field outside his post, or a carrier outside it: no order on the ground, the line why; his own field's: given.)
    public static void CareerRefusesAFieldOrCarrierOutsideHisPost()
    {
        CampaignSim sim = RhythmTests.EastAsia(Difficulty.Normal, CampaignMode.Career);
        CampaignState state = sim.State;
        state.Command.Sync(state);
        CampaignDefinition d = state.Definition;
        CareerStartDefinition tsuiki = d.careerStarts.Start("pac_tsuiki");
        Assert.True(CareerStarts.Apply(sim, tsuiki, "US", CareerStarts.DefaultPick(d, sim.Catalog, tsuiki, "US", state)) == null, "(the air start taken)");
        state.Command.Sync(state);
        PendingFlight On(Squadron s, int hullId, string type)
        {
            var p = new PendingFlight { Id = state.NextId(), Callsign = "Post 1", SquadronId = s?.Id ?? 0, CarrierHullId = hullId, UnitIni = type, LoadoutName = sim.Catalog.Aircraft(type).Loadouts[0].Name, ReadyAt = state.Now.AddMinutes(30) };
            p.Airframes.Add(s != null ? s.Airframes.First(a => a.UnitIni == type) : new Airframe { Id = state.NextId(), UnitIni = type, Status = AirframeStatus.Arming });
            state.PendingFlights.Add(p);
            return p;
        }
        Squadron own = state.Squadrons.First(s => s.BaseId == "tsuiki" && s.SideId == state.PlayerSideId && s.Airframes.Count > 0);
        PendingFlight his = On(own, 0, own.Airframes[0].UnitIni);
        Assert.True(sim.Missions.GroundRefused(his) == null, $"his own field: given ({sim.Missions.GroundRefused(his)})");
        Squadron away = state.Squadrons.First(s => s.SideId == state.PlayerSideId && s.Airframes.Count > 0 && !Career.CommandsBase(state, s.BaseId));
        PendingFlight outside = On(away, 0, away.Airframes[0].UnitIni);
        string refused = sim.Missions.GroundRefused(outside);
        Assert.True(refused != null && refused.StartsWith("Outside your command: ", StringComparison.Ordinal)
                    && sim.Missions.Cap(sim.Missions.StandIn(outside), GeoPoint.Offset(state.Position(state.Base(away.BaseId)), 90, 100)) != null && outside.Order == null,
                    $"a field outside his post: refused ({refused})");
        TaskForce carrierGroup = state.TaskForces.FirstOrDefault(t => t.SideId == state.PlayerSideId && sim.Deck.Carriers(t).Count > 0 && !Career.Commands(state, t));
        Assert.True(carrierGroup != null, "(a carrier of ours outside his post)");
        Hull carrier = sim.Deck.Carriers(carrierGroup)[0];
        string deckType = sim.Deck.Wing(carrier).FirstOrDefault(w => w.Flies)?.Type ?? "usn_f-14a";
        PendingFlight onDeck = On(null, carrier.Id, deckType);
        string deckRefused = sim.Missions.GroundRefused(onDeck);
        Assert.True(deckRefused != null && deckRefused.StartsWith("Outside your command: ", StringComparison.Ordinal), $"a carrier outside his post: refused ({deckRefused})");
    }
}
