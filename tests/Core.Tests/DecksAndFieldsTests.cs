using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Decks and fields: aircraft fly freely between the two) A carrier's wing stays counts, a field's squadrons stay airframes, and
// aircraft cross between them: deck to field (out of her wing for good, into the field's squadron of the type, her slots open); field or deck to a
// carrier (only her types, up to her room, one leg, steering for her; out of reach, in port or sunk: the nearest field, told); no kit either way;
// the course orders onto a field and onto her deck; unarmed and never met; the player's carriers refill only from fields, a new one joins with 30 %
// of her wing and costs 10 % less.
internal static class DecksAndFieldsTests
{
    private const string Tomcat = "usn_f-14a", Eagle = "usaf_f-15c";
    private static readonly GeoPoint Sea = new GeoPoint(27.5, 125.0);

    // CVBG Kitty Hawk at sea in the East China Sea, the AI quiet, calm weather, the fields of ours fuelled.
    private static (CampaignSim Sim, TaskForce Group, Hull Hawk) World()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.AiSides.Clear();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue"))
            sim.State.StockOf(b.id).JetFuelT = 5000;
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.Position = Sea;
        group.LeavingPortUntil = default;
        group.Route.Clear();
        return (sim, group, group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk"));
    }

    // A second carrier of ours at sea, `nm` east of Kitty Hawk.
    private static (TaskForce Group, Hull Hull) Constellation(CampaignSim sim, TaskForce near, double nm = 60)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = "CVBG Constellation", SideId = "blue", Nation = near.Nation, Position = GeoPoint.Offset(near.Position, 90, nm), SpeedKnots = 20 };
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = "usn_cv_kitty_hawk", Name = "USS Constellation" };
        Logistics.Fill(hull, sim.Catalog.Ship(hull.UnitIni));
        group.Ships.Add(hull);
        sim.State.TaskForces.Add(group);
        return (group, hull);
    }

    // A squadron of `count` ready aircraft of a type at a field of ours.
    private static Squadron AtField(CampaignSim sim, string baseId, string type = Tomcat, int count = 6)
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = "Field Sqn", SideId = "blue", BaseId = baseId };
        for (int i = 0; i < count; i++)
            squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = type, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(squadron);
        return squadron;
    }

    private static void Minutes(CampaignSim sim, int minutes, int each = 2)
    {
        for (int i = 0; i < minutes; i += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    private static int AboardOf(CampaignSim sim, Hull hull, string type = Tomcat) =>
        CarrierWings.Aboard(sim.Catalog.Ship(hull.UnitIni), hull).Where(g => g.Aircraft == type).Sum(g => g.Count);

    private static int LostOf(CampaignSim sim, Hull hull, string type = Tomcat) => CarrierWings.LostOf(sim.State, sim.Catalog.Ship(hull.UnitIni), hull, type);

    private static Dictionary<string, int> Ammo(BaseStock stock) => stock.Ammo.ToDictionary(a => a.Key, a => a.Value);

    private static bool Same(Dictionary<string, int> a, BaseStock now) => a.Count == now.Ammo.Count && a.All(x => now.AmmoOf(x.Key) == x.Value);

    private static Flight Flying(CampaignSim sim, string name, int minutes = 60)
    {
        for (int i = 0; i < minutes && !sim.State.Flights.Any(f => f.Name == name); i += 2)
            Minutes(sim, 2);
        Flight flight = sim.State.Flights.FirstOrDefault(f => f.Name == name);
        Assert.True(flight != null, $"{name} airborne: {string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains(name)).Select(m => m.Text))}");
        return flight;
    }

    private static string Fine(CampaignSim sim) => string.Join("; ", StateInvariants.Check(sim.State));

    // Deck to field: from her deck's cycle, nothing from her magazine; up, out of her wing for good (a field's flight with no squadron, its
    // slots open for any of the type); landed, the field's squadron of the type, no kit with them; told by her name.
    public static void DeckToFieldJoinsTheFieldAndOpensHerSlots()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        double points = CarrierWings.PointsOf(spec, hawk);
        Rebases.Choice kadena = sim.Rebases.Choices(hawk, Tomcat, 4).First(c => c.Field?.id == "kadena");
        Assert.True(kadena.NoWay == null && kadena.Way == "direct", $"Kadena from her deck: {kadena.NoWay ?? kadena.Way}");
        var stock = Ammo(sim.State.StockOf("kadena"));
        PendingFlight pending = sim.Rebases.Send(hawk, Tomcat, 4, "Tomcat 9", "kadena", out string refused);
        Assert.True(pending != null && pending.CarrierHullId == hawk.Id && pending.Weapons.Count == 0, $"sent from her deck: {refused}");
        Assert.True(CarrierWings.PointsOf(spec, hawk) == points && sim.Deck.CycleUsed(hawk) == 4, "nothing from her magazine; four places of the hour's cycle");
        Flight flight = Flying(sim, "Tomcat 9");
        Assert.True(flight != null && flight.CarrierHullId == 0 && flight.SquadronId == 0 && flight.Unarmed && flight.LeftHullId == hawk.Id, "up, out of her wing, unarmed");
        Assert.True(LostOf(sim, hawk) == 4 && sim.Deck.Room(hawk, Tomcat) == 4, "her four slots open");
        Assert.True(Fine(sim) == "", $"the state holds: {Fine(sim)}");
        Minutes(sim, 60);
        Assert.True(!sim.State.Flights.Contains(flight), "landed");
        Squadron there = sim.State.Squadrons.Single(s => s.BaseId == "kadena" && s.Airframes.Count(a => a.UnitIni == Tomcat) == 4);
        Assert.True(there.DetachedFromHullId == 0 && !there.Name.Contains("air wing det."), $"a plain field squadron: {there.Name}");
        Assert.True(Same(stock, sim.State.StockOf("kadena")), "no kit came with them");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Tomcat 9 landed at") && m.Text.Contains($"out of {hawk.Name}'s wing") && m.Text.Contains(there.Name)), "told");
        Assert.True(LostOf(sim, hawk) == 4 && Fine(sim) == "", $"her slots stay open; the state holds: {Fine(sim)}");
    }

    // Field to carrier: her room for the type (her slots lost or sent away); more than that refused; up to it, aboard into her wing as counts,
    // out of their squadron, nothing of the field's stock nor of her magazine moved.
    public static void FieldToCarrierLandsIntoHerWingUpToHerRoom()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        CarrierWings.Lose(spec, hawk, Tomcat, 3);
        Squadron squadron = AtField(sim, "kadena");
        Rebases.Choice her = sim.Rebases.Choices(squadron, Tomcat, 4).First(c => c.Carrier == hawk);
        Assert.True(her.NoWay == null && her.Room == 3 && her.Way == Rebases.SteerForHer && her.Key == Rebases.CarrierKey(hawk), $"her row: {her.NoWay} room {her.Room}");
        Assert.True(sim.Rebases.Send(squadron, Tomcat, 4, "Viper 4", her.Key, out string refused) == null && refused == $"{hawk.Name} has room for 3 {sim.Catalog.DisplayName(Tomcat)}", $"four refused: {refused}");
        var stock = Ammo(sim.State.StockOf("kadena"));
        double points = CarrierWings.PointsOf(spec, hawk);
        Assert.True(sim.Rebases.Send(squadron, Tomcat, 3, "Viper 4", her.Key, out refused) != null, $"three sent: {refused}");
        Assert.True(sim.Deck.Room(hawk, Tomcat) == 0, "her room taken by the three on their way");
        Flight flight = Flying(sim, "Viper 4");
        Assert.True(flight?.Rebase?.ToHullId == hawk.Id && sim.Rebases.Line(flight).StartsWith($"to {hawk.Name} · steering for her"), $"steering for her: {(flight == null ? "" : sim.Rebases.Line(flight))}");
        Minutes(sim, 90);
        Assert.True(!sim.State.Flights.Contains(flight) && AboardOf(sim, hawk) == 24 && LostOf(sim, hawk) == 0, $"aboard: {AboardOf(sim, hawk)} of 24");
        Assert.True(squadron.Airframes.Count == 3, "out of their squadron");
        Assert.True(Math.Abs(CarrierWings.PointsOf(spec, hawk) - points) < 1e-6 && Same(stock, sim.State.StockOf("kadena")), "no kit into her magazine, none from the field");
        Assert.True(sim.State.Messages.Any(m => m.Text == $"Viper 4 landed aboard {hawk.Name}: 3 {sim.Catalog.DisplayName(Tomcat)} join her wing."), "told");
        Assert.True(hawk.Recovering.Any(r => r.Type == Tomcat && r.Count == 3), "cooling down as any landed aboard");
        Assert.True(Fine(sim) == "", $"the state holds: {Fine(sim)}");
    }

    // Greyed: not her type, no room, beyond one leg; each refused by Send too.
    public static void NotHerTypeNoRoomAndBeyondOneLegAreRefused()
    {
        var (sim, group, hawk) = World();
        Squadron eagles = AtField(sim, "kadena", Eagle);
        Rebases.Choice eagle = sim.Rebases.Choices(eagles, Eagle, 2).First(c => c.Carrier == hawk);
        PendingFlight sent = sim.Rebases.Send(eagles, Eagle, 2, "Eagle 1", eagle.Key, out string refused);
        Assert.True(eagle.NoWay == Rebases.NotHerType && sent == null && refused.Contains("not her type"),
                    $"an F-15C never goes aboard: {eagle.NoWay} / {refused}");
        Squadron tomcats = AtField(sim, "kadena");
        Assert.True(sim.Rebases.Choices(tomcats, Tomcat, 2).First(c => c.Carrier == hawk).NoWay == Rebases.NoRoom, "her wing whole: no room");
        CarrierWings.Lose(sim.Catalog.Ship(hawk.UnitIni), hawk, Tomcat, 2);
        double leg = sim.Rebases.LegNm(Tomcat);
        group.Position = GeoPoint.Offset(sim.State.Position(sim.State.Base("kadena")), 160, leg + 150);
        Rebases.Choice far = sim.Rebases.Choices(tomcats, Tomcat, 2).First(c => c.Carrier == hawk);
        Assert.True(far.NoWay == Rebases.BeyondOneLeg && sim.Rebases.Send(tomcats, Tomcat, 2, "Cat 1", far.Key, out refused) == null, $"one leg only: {far.NoWay} ({far.Nm:0} nm, {leg:0} a leg)");
        // A helicopter of hers, her in port: her deck's REBASE refused with why.
        Assert.True(sim.Rebases.Refused(hawk, "usn_sh-3h") is string heli && heli.Contains("battles only"), "her helicopters: battles only");
        group.PortId = "yokosuka";
        Assert.True(sim.Rebases.Refused(hawk, Tomcat) is string port && port.Contains("her aircraft launch at sea"), "in port: at sea only");
    }

    // She sails on: the flight is aimed again at where it meets her, and lands aboard.
    public static void TheFlightReaimsAsSheMoves()
    {
        var (sim, group, hawk) = World();
        CarrierWings.Lose(sim.Catalog.Ship(hawk.UnitIni), hawk, Tomcat, 2);
        Squadron squadron = AtField(sim, "kadena");
        Assert.True(sim.Rebases.Send(squadron, Tomcat, 2, "Viper 5", Rebases.CarrierKey(hawk), out string refused) != null, refused);
        Flight flight = Flying(sim, "Viper 5");
        GeoPoint first = flight.Rebase.AimedAt.Value;
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(group.Position, 270, 200), append: false, enterPort: false) == null, "she sails west");
        Minutes(sim, (int)Missions.ReplanMinutes + 4);
        Assert.True(flight.Rebase != null && GeoPoint.DistanceNm(flight.Rebase.AimedAt.Value, first) > 1 && flight.Route.Count == 1
                    && GeoPoint.DistanceNm(flight.Route[0].Point, flight.Rebase.AimedAt.Value) < 0.01, "aimed again at where it meets her");
        Minutes(sim, 120);
        Assert.True(!sim.State.Flights.Contains(flight) && AboardOf(sim, hawk) == 24, "aboard");
    }

    // She goes into port, or is sunk, or sails out of its reach: the nearest field of ours, a Notice.
    public static void SheGoesIntoPortOrIsLostAndItLandsAtTheNearestField()
    {
        var (sim, group, hawk) = World();
        CarrierWings.Lose(sim.Catalog.Ship(hawk.UnitIni), hawk, Tomcat, 4);
        Squadron squadron = AtField(sim, "kadena");
        Assert.True(sim.Rebases.Send(squadron, Tomcat, 2, "Viper 6", Rebases.CarrierKey(hawk), out string refused) != null, refused);
        Flight flight = Flying(sim, "Viper 6");
        group.PortId = "yokosuka";
        Minutes(sim, 2);
        Assert.True(flight.Rebase == null && flight.Returning && flight.LandingBaseId != null, "to a field");
        Assert.True(sim.State.Messages.Any(m => m.Level == MessageLevel.Notice && m.Text.StartsWith("Viper 6 can't reach") && m.Text.Contains("went into port")), "told");
        group.PortId = null;
        // Sunk (gone from her group): told by the name she was sent to.
        Assert.True(sim.Rebases.Send(squadron, Tomcat, 2, "Viper 7", Rebases.CarrierKey(hawk), out refused) != null, refused);
        Flight second = Flying(sim, "Viper 7");
        string name = hawk.Name;
        group.Ships.Remove(hawk);
        Minutes(sim, 2);
        Assert.True(second.Rebase == null && second.Returning && sim.State.Messages.Any(m => m.Text.StartsWith($"Viper 7 can't reach {name} ({name} is gone)")), "her gone: to a field");
        Minutes(sim, 120);
        Assert.True(sim.State.Squadrons.Where(s => s.SideId == "blue").Sum(s => s.Airframes.Count(a => a.UnitIni == Tomcat)) == 6 && Fine(sim) == "", $"all six at fields: {Fine(sim)}");
    }

    // Deck to deck: into the other carrier's open slots of the type; the first's open now.
    public static void DeckToDeckGoesIntoHerRoom()
    {
        var (sim, group, hawk) = World();
        var (other, conny) = Constellation(sim, group);
        CarrierWings.Lose(sim.Catalog.Ship(conny.UnitIni), conny, Tomcat, 2);
        List<Rebases.Choice> choices = sim.Rebases.Choices(hawk, Tomcat, 2);
        Assert.True(choices.Any(c => c.Carrier == conny && c.NoWay == null && c.Room == 2) && !choices.Any(c => c.Carrier == hawk), "the other carrier, not herself");
        Assert.True(sim.Rebases.Send(hawk, Tomcat, 2, "Tomcat 7", Rebases.CarrierKey(conny), out string refused) != null, refused);
        Minutes(sim, 90);
        Assert.True(AboardOf(sim, conny) == 24 && LostOf(sim, hawk) == 2 && !sim.State.Flights.Any(f => f.Name == "Tomcat 7"), $"aboard the Constellation ({AboardOf(sim, conny)}); Kitty Hawk's two slots open");
        Assert.True(Fine(sim) == "", $"the state holds: {Fine(sim)}");
    }

    // The course orders: a deck flight's course onto a field lands it there and it joins the field, its weapons back in her magazine; a field
    // flight's onto her deck lands it aboard (one of her types, room for it), its weapons back in its field's stock; else refused with why.
    public static void CourseOrdersOntoAFieldAndOntoHerDeck()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        double points = CarrierWings.PointsOf(spec, hawk);
        Assert.True(sim.Deck.Prepare(hawk, Tomcat, "AirToAir", 2, "Tomcat 1", launchWhenReady: true, out string refused) != null, refused);
        Flight deck = Flying(sim, "Tomcat 1");
        GeoPoint kadena = sim.State.Position(sim.State.Base("kadena"));
        // (Not any course onto a field: one that isn't the player's own (an automatic withdrawal's) refused, as before.)
        string other = sim.Orders.SetCourse(deck, kadena, append: false);
        Assert.True(other != null && other.Contains("only aboard her") && deck.CarrierHullId == hawk.Id && deck.LandingBaseId == null, $"not the player's own course: refused ({other})");
        Assert.True(sim.Missions.Course(deck, GeoPoint.Offset(kadena, 0, 8), append: false) == null && sim.Air.DestinationOf(deck)?.BaseId == "kadena", "a course onto Kadena taken");
        Minutes(sim, 60);
        Assert.True(!sim.State.Flights.Contains(deck) && sim.State.Squadrons.Any(s => s.BaseId == "kadena" && s.Airframes.Count(a => a.UnitIni == Tomcat) == 2), "landed and joined the field");
        Assert.True(Math.Abs(CarrierWings.PointsOf(spec, hawk) - points) < 1e-6 && LostOf(sim, hawk) == 2, "its missiles back in her magazine; her two slots open");

        Squadron field = AtField(sim, "kadena", count: 4);
        sim.State.StockOf("kadena").Add("aam", 100);
        Assert.True(sim.Air.Prepare(field, Tomcat, "AirToAir", 2, "Cat 3", launchWhenReady: true, out refused) != null, refused);
        Flight cat = Flying(sim, "Cat 3");
        int rounds = sim.State.StockOf("kadena").Ammo.Values.Sum();
        Assert.True(sim.Missions.Course(cat, GeoPoint.Offset(group.Position, 0, 3), append: false) == null && cat.CarrierHullId == hawk.Id && cat.Returning, "a course onto her deck: hers, home on her");
        // (Flown to her empty: unarmed, so no mission, never met, whatever it is told next.)
        Assert.True(cat.Unarmed && sim.Air.Homebound(cat), "unarmed, never met");
        Assert.True(sim.Missions.Course(cat, GeoPoint.Offset(group.Position, 180, 120), append: false) == null && !cat.Returning && sim.Air.Homebound(cat)
                    && sim.Missions.Cap(cat, GeoPoint.Offset(group.Position, 180, 100)) != null, "a course away from her: still never met, no patrol");
        Assert.True(sim.Missions.Course(cat, GeoPoint.Offset(group.Position, 0, 3), append: false) == null, "and back onto her deck");
        Assert.True(field.Airframes.Count == 2 && sim.State.StockOf("kadena").Ammo.Values.Sum() > rounds && cat.Weapons.Values.All(n => n == 0),
                    $"out of its squadron ({field.Airframes.Count}), its weapons back in the field's stock ({rounds} → {sim.State.StockOf("kadena").Ammo.Values.Sum()})");
        Minutes(sim, 90);
        Assert.True(!sim.State.Flights.Contains(cat) && AboardOf(sim, hawk) == 24, "aboard");

        Squadron eagles = AtField(sim, "kadena", Eagle, 2);
        Assert.True(sim.Air.Prepare(eagles, Eagle, "AirToAir", 2, "Eagle 2", launchWhenReady: true, out refused) != null, refused);
        Flight eagle = Flying(sim, "Eagle 2");
        string no = sim.Missions.Course(eagle, GeoPoint.Offset(group.Position, 0, 3), append: false);
        Assert.True(no != null && no.Contains("doesn't carry the") && eagle.CarrierHullId == 0, $"an F-15C refused: {no}");
        Assert.True(sim.Air.Prepare(field, Tomcat, "AirToAir", 2, "Cat 4", launchWhenReady: true, out refused) != null, refused);
        Flight full = Flying(sim, "Cat 4");
        no = sim.Missions.Course(full, GeoPoint.Offset(group.Position, 0, 3), append: false);
        Assert.True(no != null && no.Contains("has no room") && full.CarrierHullId == 0, $"her wing whole: refused: {no}");
        Assert.True(Fine(sim) == "", $"the state holds: {Fine(sim)}");
    }

    // Still unarmed and never met, to a carrier as to a field; a save keeps her as its end.
    public static void ARebaseToACarrierIsUnarmedNeverMetAndSaved()
    {
        var (sim, group, hawk) = World();
        CarrierWings.Lose(sim.Catalog.Ship(hawk.UnitIni), hawk, Tomcat, 2);
        Squadron squadron = AtField(sim, "kadena");
        Assert.True(sim.Rebases.Send(squadron, Tomcat, 2, "Viper 8", Rebases.CarrierKey(hawk), out string refused) != null, refused);
        Flight flight = Flying(sim, "Viper 8");
        Assert.True(flight.Unarmed && flight.Weapons.Values.All(n => n == 0) && sim.Air.Homebound(flight), "unarmed, never met");
        var engagement = new Engagement { Id = sim.State.NextId(), Point = GeoPoint.Offset(flight.Position, 90, 60), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        Assert.True(!sim.Battles.InReach(engagement, "blue").Contains(flight), "in no battle's reach");
        Assert.True(sim.Air.DestinationOf(flight)?.HullId == hawk.Id, "bound for her");
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, PlayerSideId = sim.State.PlayerSideId, CampaignTime = sim.State.Now }),
            sim.State.Definition, out _, out refused);
        Flight back = loaded?.Flights.First(f => f.Id == flight.Id);
        Assert.True(back?.Rebase != null && back.Rebase.ToHullId == hawk.Id && back.Rebase.ToName == hawk.Name && back.Rebase.AimedAt.HasValue, $"saved: {refused}");
    }

    // A carrier's flight lands at a field only on the player's own course onto it: an automatic withdrawal's course onto a field is
    // refused as before (Battles.Withdraw then takes another), and a course that merely ends over a field leaves it hers.
    public static void OnlyThePlayersOwnCourseLandsADeckFlightAshore()
    {
        var (sim, group, hawk) = World();
        Assert.True(sim.Deck.Prepare(hawk, Tomcat, "AirToAir", 2, "Tomcat 2", launchWhenReady: true, out string refused) != null, refused);
        Flight flight = Flying(sim, "Tomcat 2");
        GeoPoint kadena = sim.State.Position(sim.State.Base("kadena"));
        flight.Position = GeoPoint.Offset(kadena, 270, 30);
        Assert.True(sim.Orders.SetCourse(flight, GeoPoint.Offset(kadena, 90, 3), append: false, enterPort: false) != null, "a withdrawal's course onto Kadena refused");
        flight.HoldsOverCarrier = false;
        flight.Route.Clear();
        flight.Route.Add(new RoutePoint { Point = kadena, IsWaypoint = true });
        Minutes(sim, 10);
        Assert.True(sim.State.Flights.Contains(flight) && flight.CarrierHullId == hawk.Id && LostOf(sim, hawk) == 0, "over Kadena on a course not his onto it: still hers, not landed");
    }

    // A deck's rebase stranded on its way (its carrier gone into port) still names the deck it left as it lands.
    public static void AStrandedDeckRebaseStillNamesHerOnLanding()
    {
        var (sim, group, hawk) = World();
        var (other, conny) = Constellation(sim, group, 150);
        CarrierWings.Lose(sim.Catalog.Ship(conny.UnitIni), conny, Tomcat, 2);
        Assert.True(sim.Rebases.Send(hawk, Tomcat, 2, "Tomcat 8", Rebases.CarrierKey(conny), out string refused) != null, refused);
        Flight flight = Flying(sim, "Tomcat 8");
        other.PortId = "yokosuka";
        Minutes(sim, 120);
        Assert.True(!sim.State.Flights.Contains(flight) && sim.State.Messages.Any(m => m.Text.StartsWith("Tomcat 8 landed at") && m.Text.Contains($"out of {hawk.Name}'s wing")),
                    $"landed ashore, named: {string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains("Tomcat 8")).Select(m => m.Text))}");
        Assert.True(Fine(sim) == "", $"the state holds: {Fine(sim)}");
    }

    // The player's carrier short of her wing (a new one at 30 %) is no reason for his commanders to take her to a depot (nothing is
    // bought there for him any more: they shuttled there and back); the AI's, as before.
    public static void ThePlayersShortCarrierIsSentToNoDepot()
    {
        var (sim, group, hawk) = World();
        CarrierWings.JoinShort(sim.Catalog, sim.Catalog.Ship(hawk.UnitIni), hawk);
        sim.State.Points["blue"] = 100000;
        Assert.True(DynamicCampaignMod.Core.AI.AiTask.WingShort(sim.Catalog, group), "(short)");
        Assert.True(!CarrierWings.CanRefillWing(sim.State, sim.Catalog, group)
                    && DynamicCampaignMod.Core.AI.AiTask.NeedsPort(sim.State, sim.Catalog, group) != DynamicCampaignMod.Core.AI.AiTask.WingShortReason, "the player's: no depot for her wing");
        group.SideId = "red";
        // ((Rework P2) The AI's refilled at a supplied depot by the game master, not paid for: where its side has one. The fixture gives red no
        // depot (this failed since "the economy goes"): CarrierWingTests.AiCarriersGoToADepot and CastTests.AShortCarrierIsRefilledAtASuppliedDepot
        // make Vladivostok one.)
        bool depot = sim.State.Definition.bases.Any(b => CarrierWings.RefillsAt(sim.State, b, "red"));
        Assert.True(CarrierWings.CanRefillWing(sim.State, sim.Catalog, group) == depot, $"the AI's refilled where a supplied depot of its side is ({depot})");
    }

    // The REBASE list's reach to a carrier sailing away: to where it meets her after its preparation, its reserve kept; one that
    // is within a leg now but runs out of it is beyond one leg, and the miles and arrival are that way's.
    public static void TheListsReachFollowsACarrierSailingAway()
    {
        var (sim, group, hawk) = World();
        CarrierWings.Lose(sim.Catalog.Ship(hawk.UnitIni), hawk, Tomcat, 2);
        Squadron squadron = AtField(sim, "kadena");
        GeoPoint kadena = sim.State.Position(sim.State.Base("kadena"));
        double leg = sim.Rebases.LegNm(Tomcat);
        group.Position = GeoPoint.Offset(kadena, 110, leg - 60);
        Rebases.Choice still = sim.Rebases.Choices(squadron, Tomcat, 2).First(c => c.Carrier == hawk);
        Assert.True(still.NoWay == null && Math.Abs(still.Nm - (leg - 60)) < 1, $"holding: within a leg ({still.Nm:0} of {leg:0} nm)");
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(kadena, 110, leg + 150), append: false, enterPort: false) == null, "(she sails away)");
        Rebases.Choice away = sim.Rebases.Choices(squadron, Tomcat, 2).First(c => c.Carrier == hawk);
        Assert.True(away.Nm > still.Nm + 30 && away.NoWay == Rebases.BeyondOneLeg, $"sailing away: {away.Nm:0} nm to where it meets her, {away.NoWay}");
        group.Position = GeoPoint.Offset(kadena, 110, 200);
        sim.Orders.SetCourse(group, GeoPoint.Offset(kadena, 110, 600), append: false, enterPort: false);
        Rebases.Choice near = sim.Rebases.Choices(squadron, Tomcat, 2).First(c => c.Carrier == hawk);
        double prep = sim.Rebases.LoadoutOf(Tomcat).ReadyUpMinutes / 60.0;
        Assert.True(near.NoWay == null && near.Nm > 200 + 1 && Math.Abs(near.Hours - (prep + near.Nm / sim.Catalog.Aircraft(Tomcat).CruiseKnots)) < 1e-6, $"near: {near.Nm:0} nm, {near.Hours:0.00} h");
    }

    // In a battle played: a land aircraft of one of her types keeps a carrier of its side with room as its home (MayBoard, DeckHome `boards`);
    // without room, of another side, or a field's sortie with no flight, none as before; her own flights as before. (The game side, OwnDecks and
    // the after-battle landing, is tested in the game.)
    public static void InABattleALandAircraftMayKeepHerAsItsHome()
    {
        var nimitz = new BattleUnit { Tag = "nimitz", SideId = "blue", Kind = BattleUnitKind.Ship, Hull = new Hull { Id = 501 } };
        var enemy = new BattleUnit { Tag = "kiev", SideId = "red", Kind = BattleUnitKind.Ship, Hull = new Hull { Id = 503 } };
        var hornet = new BattleUnit { Tag = "f18", SideId = "blue", Kind = BattleUnitKind.Aircraft, Flight = new Flight { Id = 1 } };
        var tomcat = new BattleUnit { Tag = "f14", SideId = "blue", Kind = BattleUnitKind.Aircraft, Flight = new Flight { Id = 2, CarrierHullId = 502 } };
        var sortie = new BattleUnit { Tag = "f15", SideId = "blue", Kind = BattleUnitKind.Aircraft };
        Assert.True(BattleFields.MayBoard(hornet, nimitz, 2, "blue") && !BattleFields.MayBoard(hornet, nimitz, 0, "blue") && !BattleFields.MayBoard(hornet, enemy, 2, "blue")
                    && !BattleFields.MayBoard(sortie, nimitz, 2, "blue") && !BattleFields.MayBoard(tomcat, nimitz, 2, "blue"), "one of her types, room, our side, a land flight's");
        // (The player's alone: the AI's land aircraft never keep the AI's carrier.)
        var mig = new BattleUnit { Tag = "mig", SideId = "red", Kind = BattleUnitKind.Aircraft, Flight = new Flight { Id = 3 } };
        Assert.True(!BattleFields.MayBoard(mig, enemy, 2, "blue") && BattleFields.MayBoard(mig, enemy, 2, "red"), "the AI's: never while the player is blue");
        Assert.True(BattleFields.DeckHome(hornet, nimitz, onShip: true, ownCarrierHere: false, boards: true) == BattleFields.DeckChange.Keep
                    && BattleFields.DeckHome(hornet, nimitz, true, false) == BattleFields.DeckChange.Unbase
                    && BattleFields.DeckHome(hornet, nimitz, true, false, deckWorks: false, boards: true) == BattleFields.DeckChange.Unbase, "kept with room, her deck working");
        Assert.True(BattleFields.DeckHome(tomcat, nimitz, true, true, boards: true) == BattleFields.DeckChange.ToOwn, "a carrier's flight still given her own");
    }

    // The player's carriers refill only from fields: no Replace lost aircraft on his screens (UI tests); a new carrier of his
    // from the Shipyard joins with 30 % of each fixed-wing type, rounded up, at least one, (changed) all her helicopters, and costs 10 %
    // less, her build time as before. ((1.0.3, B6: the wing set at purchase, empty carriers 50 % off) She now costs
    // Shipyards.CarrierDiscount, 50 %, less; the 30 % stays for an order of an older save (no BuildOrder.Wing, as this one).)
    public static void ANewCarrierJoinsWithAThirdOfHerWingAndCostsLess()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        // (Her class with six SH-3H helicopters too, this spec only: (changed) they come whole.)
        spec.AirGroup.Add(("usn_sh-3h", 6));
        var fresh = new Hull { Id = sim.State.NextShipId(), UnitIni = hawk.UnitIni, Name = "USS New" };
        CarrierWings.JoinShort(sim.Catalog, spec, fresh);
        Assert.True(CarrierWings.Aboard(spec, fresh).Single(g => g.Aircraft == "usn_sh-3h").Count == 6 && sim.Catalog.Aircraft("usn_sh-3h").Helicopter, "all six helicopters");
        foreach (var (type, count) in CarrierWings.Full(spec, fresh))
        {
            int aboard = CarrierWings.Aboard(spec, fresh).Where(g => g.Aircraft == type).Sum(g => g.Count);
            Assert.True(aboard == (sim.Catalog.Aircraft(type).Helicopter ? count : Math.Max(1, (int)Math.Ceiling(count * 0.3))), $"{type}: {aboard} of {count}");
        }
        Assert.True(CarrierWings.MagazineFull(spec, fresh), "her magazine full");
        CatalogueEntry entry = sim.State.Definition.catalogue.FirstOrDefault(e => e.side == "blue" && !e.aircraft && !e.ground && e.unit == hawk.UnitIni)
                               ?? new CatalogueEntry { side = "blue", unit = hawk.UnitIni, cost = 1000 };
        int full = Shipyards.CostOf(sim.Catalog, entry);
        Assert.True(sim.Shipyards.CostOf(entry) == (int)Math.Round(full * 0.5), $"50 % less: {sim.Shipyards.CostOf(entry)} of {full}");
        var red = new CatalogueEntry { side = "red", unit = hawk.UnitIni, cost = entry.cost };
        Assert.True(sim.Shipyards.CostOf(red) == Shipyards.CostOf(sim.Catalog, red), "the AI's at full price");
        // ((Custom weapons, prices as the game's, P1) Her fit of the year 50 over the game's "Default": her price is her value plus 50,
        // the player's 10 % off that; the AI's the same price in full.)
        var dearer = new CustomWeaponsTests.Bare(sim.Catalog, (unit, s) =>
        {
            if (unit == hawk.UnitIni)
                s.LoadoutCost[s.DefaultLoadout] = 50;
        });
        var yards = new Shipyards(sim.State, dearer);
        var unpriced = new CatalogueEntry { side = "blue", unit = hawk.UnitIni };
        int game = (int)Math.Round(Scoring.ShipValue(spec) + 50);
        Assert.True(Shipyards.CostOf(dearer, unpriced) == game && yards.CostOf(unpriced) == (int)Math.Round(game * 0.5)
                    && yards.CostOf(new CatalogueEntry { side = "red", unit = hawk.UnitIni }) == game, $"her fit's price: {Shipyards.CostOf(dearer, unpriced)}, {yards.CostOf(unpriced)} for {game}");
        var order = new BuildOrder { Id = sim.State.NextId(), SideId = "blue", UnitIni = hawk.UnitIni, Count = 1, Started = sim.State.Now, Days = 0 };
        sim.State.BuildOrders.Add(order);
        string port = sim.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == "blue").id;
        Assert.True(sim.Shipyards.Deliver(order, port) is null, "delivered");
        Hull built = sim.State.TaskForces.SelectMany(t => t.Ships).Last(h => h.UnitIni == hawk.UnitIni);
        Assert.True(built != hawk && AboardOf(sim, built) == (int)Math.Ceiling(24 * 0.3) && LostOf(sim, built) == 24 - (int)Math.Ceiling(24 * 0.3), $"built short: {AboardOf(sim, built)} Tomcats");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("Her helicopters join whole, her fixed-wing aircraft at") && m.Text.Contains("fly the rest aboard from a field")), "told");
    }
}
