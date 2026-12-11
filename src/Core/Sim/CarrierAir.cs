using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.24, carrier flights on the map; alpha-findings F13) A carrier's fighters and E-2Cs on the campaign map,
    // the player's only (the AI's carriers keep fighting with their wings in battle):
    // - the wing's counts stay the truth (Hull.Wing, Sim/CarrierWings); a carrier flight is an ordinary Flight with CarrierHullId and no
    //   squadron: Prepare takes its aircraft off the deck (the count down) and its weapons from the carrier's magazine, TakeOff puts it
    //   over the carrier, LandAboard gives the aircraft back to the deck and what it didn't fire to the magazine, Cancel stands an
    //   arming down. Aboard + Aloft + Lost == Full: aircraft aloft are neither aboard nor lost (CarrierWings.Aloft, Lost);
    // - carriers only (Carrier role: CV, CVN; (0.25, audit F68) and a CVS with jets aboard, a Kiev: IsCarrier); (0.25: all
    //   fixed-wing types launch from a carrier on the map, helicopters stay aboard for battles) every fixed-wing type of her wing
    //   (Eligible: the F-14, F-4J, A-6E, A-7E, S-3A, EA-6B, RA-5C, E-2C, the Kiev's Yak-38s), in every loadout her deck allows (Loadouts:
    //   a VTOL's launch points, her magazine at Prepare), not only fighters and the E-2C as in 0.24; her helicopters stay aboard for
    //   battles. Cover, Search and Fly here for all; Cap for a type with an air-to-air loadout (MayCap: not the E-2C); (0.25: base
    //   strikes from carriers allowed, reversing 0.24) Strike a base as a field's flight (BaseStrikes.Refused: a strike loadout,
    //   its land-attack weapons drawn from her magazine here at Prepare, there and back to her place now; home on her as she sails).
    //   At sea only. Jet fuel is unlimited, the magazine counts; a flight's own fuel and bingo are its own;
    // - the deck cycle: the aircraft launched in the last CycleMinutes (and those arming, who hold their places) are at most CycleOf the
    //   hull: Midway 6, Forrestal, Kitty Hawk and America 8, Enterprise and Nimitz 10; landing isn't limited, but an aircraft landed
    //   aboard is launchable again only after its loadout's cool-down (Hull.Recovering);
    // - the flight's home is its carrier, wherever she is now (the hull's own group: splits and merges move hulls; AirOperations.HomeOf):
    //   bingo is to her place, the flight aims at her again as she sails, and lands aboard within AirOperations.LandingNm. ((Decks
    //   and fields: aircraft fly freely between the two) A course of the player's onto a field of ours lands it there, out
    //   of her wing for good, into the field's squadron of its type (AirOperations.Arrive, LeaveDeck); a field's flight, or another
    //   carrier's, comes aboard by a course onto her deck when she carries its type and has room (Adopt, Room), or by a rebase (Sim/Rebases).
    //   Each pool of stores stays put: no weapons or kit go from a magazine to a field or back. Before, it never landed at a field, nor did
    //   any field's flight land aboard);
    // - a carrier sunk loses her flights aloft at once (LoseFlights); ordered into port she calls them home first and enters only once
    //   all are aboard (PortOrdered, WaitsForRecovery); in a battle her arming flights stand down (StandDown), (0.25, the same
    //   for carriers) her armed, held ones wait ready on her deck in a battle played (Battles.ReadyDeck, SettleDecks; auto-resolved,
    //   stood down too: StandDownReady), and her flights aloft fight with her wherever they are, as she does with any of them
    //   (Battles.Link).
    internal sealed class CarrierAir
    {
        // The deck cycle counts the aircraft launched within this long.
        public const double CycleMinutes = 60;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;

        public CarrierAir(CampaignState state, IUnitCatalog catalog, AirOperations air)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
        }

        // --- Which carriers, which aircraft ----------------------------------------------------------

        // A carrier whose aircraft can fly on the map: a fleet carrier (the Carrier role: CV, CVN) with a wing, or (0.25, audit F68:
        // map AIR OPS for a CVS with fixed-wing aircraft) an aviation cruiser (AviationCruiser: the Kiev class's Yak-38s, combat
        // air patrol on short legs); (0.25: air ops for the Tarawa with its fixed-wing aircraft) an amphibious deck with fixed-wing
        // aircraft (AmphibiousDeck: the Tarawa's AV-8As); never a helicopter ship (a Moskva).
        public static bool IsCarrier(IUnitCatalog catalog, ShipSpec spec, Hull hull) =>
            spec != null && (spec.HasRole("Carrier") && CarrierWings.Tracked(spec, hull) || AviationCruiser(catalog, spec, hull) || AmphibiousDeck(catalog, spec, hull));

        // (0.25) An assault ship whose air group flies fixed-wing aircraft (the Landing role, a CVS deck: the Tarawa's six AV-8As): map
        // AIR OPS for those, her helicopters staying aboard. Not an aviation cruiser: the story's carrier groups leave her out.
        public static bool AmphibiousDeck(IUnitCatalog catalog, ShipSpec spec, Hull hull) =>
            spec != null && catalog != null && spec.HasRole("Landing") && CarrierWings.FliesJets(catalog, spec, hull);

        // (0.25, audit F68) A CVS with fixed-wing aircraft in its air group (CarrierWings.FliesJets: a Kiev, Minsk, Novorossiysk), not an
        // amphibious ship (the Landing role: the Tarawa, an LHA, is an AmphibiousDeck). The Guide's deck rates give the Kiev 8 an
        // hour (CycleOf's default); Red Tide's opening carriers.
        public static bool AviationCruiser(IUnitCatalog catalog, ShipSpec spec, Hull hull) =>
            spec != null && catalog != null && !spec.HasRole("Landing") && CarrierWings.FliesJets(catalog, spec, hull);

        // Aircraft it may launch an hour (the deck cycle): Midway's 6 (a Kitty Hawk hull named Midway: by the hull's name), Forrestal's,
        // Kitty Hawk's and America's 8, Enterprise's and Nimitz's 10; 8 for any other (an Orel; a Kiev, 0.25).
        public const int MidwayCycle = 6, DefaultCycle = 8, NuclearCycle = 10;

        public static int CycleOf(Hull hull)
        {
            string name = hull?.Name ?? "", ini = hull?.UnitIni ?? "";
            if (name.StartsWith("Midway", StringComparison.OrdinalIgnoreCase))
                return MidwayCycle;
            if (ini.Contains("enterprise") || ini.Contains("nimitz"))
                return NuclearCycle;
            return DefaultCycle;
        }

        // Whether a type can launch from a deck on the map: (0.25: all fixed-wing types launch from a carrier on the map,
        // helicopters stay aboard for battles) any fixed-wing aircraft with a loadout to fly; never a helicopter. (0.24: fighters, a
        // loadout for air-to-air, and the E-2C only.)
        public static bool Eligible(IUnitCatalog catalog, string type)
        {
            AircraftSpec spec = type == null ? null : catalog.Aircraft(type);
            return spec != null && !spec.Helicopter && spec.Loadouts.Count > 0;
        }

        public static bool IsAew(AircraftSpec spec) => spec.Roles.Any(r => r.Equals("AEW", StringComparison.OrdinalIgnoreCase));

        // The loadouts it may be armed in: (0.25: every loadout the deck allows) all of its type's (0.24: a fighter's for
        // air-to-air only, the E-2C's own); a VTOL's on this deck by her launch points (below), each by her magazine (Prepare).
        public static List<LoadoutSpec> Loadouts(IUnitCatalog catalog, string type) =>
            Eligible(catalog, type) ? catalog.Aircraft(type).Loadouts.ToList() : new List<LoadoutSpec>();

        // (0.25, item 2) The store categories a loadout needs that her magazine holds none of, full or not (her DeckMagazine's
        // Stores, CarrierWings.Capacity: the AGM-88A's AdvancedARM for an A-6E's, A-7E's or EA-6B's SEADAdvanced): never armed from her
        // deck, whatever she refills (Prepare says so; AIR OPS lists such loadouts last, saying why). None with no magazine counted.
        public static List<string> StoresMissing(IUnitCatalog catalog, ShipSpec deck, Hull hull, LoadoutSpec loadout)
        {
            DeckMagazine full = deck == null || loadout == null ? null : CarrierWings.Capacity(deck, hull);
            if (full == null)
                return new List<string>();
            return CarrierWings.Cost(catalog, loadout.Weapons).Stores.Where(s => s.Value > 0 && (!full.Stores.TryGetValue(s.Key, out int n) || n <= 0))
                .Select(s => s.Key).OrderBy(s => s, StringComparer.Ordinal).ToList();
        }

        // (0.25, item 2) A buddy tanker's loadout (an A-6E's Tanker, its D-704 store: a support loadout named Tanker...): it
        // flies, but nothing refuels from it on the campaign map (Tankers.IsTanker knows the campaign's tankers only); it refuels in a
        // battle played, as the game flies it. Offered, AIR OPS saying so.
        public static bool BuddyTanker(LoadoutSpec loadout) =>
            loadout != null && AirRoles.Of(loadout.Name) == AirRole.Support && loadout.Name.StartsWith("Tanker", StringComparison.OrdinalIgnoreCase);

        // (0.25, audit F68) Those it may be armed in on this deck: a VTOL's only those one of her launch points takes (Vertical; the Kiev's
        // Yak-38: AirToAir vertically, AirToAirLongRange and AirToAirIntercept rolling from her point 7).
        // ((1.0.1 loadouts) Why one is refused: not in service yet (Prepare here and AirOperations').)
        public static string NotInService(LoadoutSpec loadout) => $"The {loadout.Name} loadout is not in service before {loadout.Year}.";

        // ((1.0.1 loadouts) `year`: only those in service by then (LoadoutSpec.InService), for every automatic choice.)
        public static List<LoadoutSpec> Loadouts(IUnitCatalog catalog, string type, ShipSpec deck, int year = int.MaxValue) =>
            Loadouts(catalog, type).Where(l => l.InService(year) && Vertical(deck, catalog.Aircraft(type), l.Name) != null).ToList();

        // (0.25, audit F68) How a VTOL leaves her deck in a loadout, as the game launches it (Data/ShipSpec.VtolVertical, VtolRolling;
        // LaunchTask): true vertically (a vertical point that takes the loadout: the game tries those first, her elevators' points in
        // order), false rolling (STOL: a point for planes or STOL too, any loadout), null not at all. False for any other aircraft, and
        // for a deck whose launch points aren't known (as before 0.25).
        public static bool? Vertical(ShipSpec deck, AircraftSpec aircraft, string loadout)
        {
            if (deck == null || aircraft == null || !aircraft.Vtol || !deck.VtolVertical && !deck.VtolRolling)
                return false;
            if (deck.VtolVertical && (deck.VtolVerticalAny || deck.VtolVerticalLoadouts.Contains(loadout ?? "")))
                return true;
            return deck.VtolRolling ? false : (bool?)null;
        }

        // (0.25, audit F68) A flight's range off this deck in a loadout: its type's, times its VTOL_RangeMultiplier when it takes off
        // vertically (the game's VTOLTakeOff: the Yak-38 0.64, so 320 nm of its 500). Its fuel at take-off (TakeOff: its bingo with it),
        // and a relief's reach (Reliefs.Unreachable).
        public double DeckRangeNm(Hull hull, string type, LoadoutSpec loadout)
        {
            AircraftSpec aircraft = _catalog.Aircraft(type);
            double range = aircraft.RangeNm(loadout);
            return Vertical(hull == null ? null : _catalog.Ship(hull.UnitIni), aircraft, loadout.Name) == true ? range * aircraft.VtolRangeFactor : range;
        }

        // The missions a type flies from a deck (MISSION panel): Cover, Search and Fly here for all; (0.25: CAP for a type with an
        // air-to-air loadout, not the E-2C) Cap for a type with an air-to-air loadout (AirRoles: AirToAir with air-to-air
        // missiles; an F-14, an F-4J, a Yak-38), whichever loadout the flight carries, as a field's flight; not an early-warning type.
        // Strike a base with a strike loadout (BaseStrikes.Refused, as a field's).
        public static bool MayCap(IUnitCatalog catalog, string type) =>
            catalog.Aircraft(type) is AircraftSpec spec && !IsAew(spec) && spec.Loadouts.Any(l => AirRoles.For(l, AirRole.AirSuperiority, catalog));

        // --- Where the carrier is ------------------------------------------------------------------

        // The hull of an id and the group she sails in now (null: none; hulls move between groups, so it is looked at each time).
        public Hull HullOf(int hullId, out TaskForce group)
        {
            group = null;
            if (hullId == 0)
                return null;
            foreach (TaskForce taskForce in _state.TaskForces)
                foreach (Hull hull in taskForce.Ships)
                    if (hull.Id == hullId)
                    {
                        group = taskForce;
                        return hull;
                    }
            return null;
        }

        public TaskForce GroupOf(Hull hull) => hull == null ? null : _state.TaskForces.FirstOrDefault(t => t.Ships.Contains(hull));

        // The carriers of a group (the player's: Prepare allows no other).
        public List<Hull> Carriers(TaskForce group) =>
            group == null ? new List<Hull>() : group.Ships.Where(h => IsCarrier(_catalog, _catalog.Ship(h.UnitIni), h)).ToList();

        // --- Decks and fields ----------------------------------------------------------------------
        // (Decks and fields: aircraft fly freely between the two) Her wing stays counts, a field's squadrons stay airframes;
        // aircraft cross from one book to the other only into the types her class carries, up to her room.

        // Whether her class carries a type: her air group has it (CarrierWings.Full). An F-15C never goes aboard.
        public bool Carries(Hull hull, string type)
        {
            ShipSpec spec = hull == null || type == null ? null : _catalog.Ship(hull.UnitIni);
            if (spec == null)
                return false;
            foreach (var (aircraft, count) in CarrierWings.Full(spec, hull))
                if (aircraft == type && count > 0)
                    return true;
            return false;
        }

        // Her room for a type: the slots of it she has lost or sent away (CarrierWings.LostOf), less the aircraft of it already on a rebase to
        // her, flying or preparing (`except`: the flight asking, not counted against itself); 0 for a type she doesn't carry. (A flight sent
        // aboard by a course is hers at once, counted aloft: CarrierWings.AloftOf.) A click's or a landing's work, never each step.
        public int Room(Hull hull, string type, Flight except = null)
        {
            if (!Carries(hull, type))
                return 0;
            int room = CarrierWings.LostOf(_state, _catalog.Ship(hull.UnitIni), hull, type);
            foreach (Flight f in _state.Flights)
                if (f != except && f.Rebase != null && f.Rebase.ToHullId == hull.Id && f.UnitIni == type)
                    room -= f.Airframes.Count;
            foreach (PendingFlight p in _state.PendingFlights)
                if (p.Rebase != null && p.Rebase.ToHullId == hull.Id && p.UnitIni == type)
                    room -= p.Airframes.Count;
            return Math.Max(0, room);
        }

        // Why `count` aircraft of a type can't come aboard her (not her type, too little room), null when they can. (`except`: the flight asking,
        // its own rebase to her not counted against it.)
        public string BoardRefused(Hull hull, string type, int count, Flight except = null)
        {
            string name = _catalog.DisplayName(type);
            if (!Carries(hull, type))
                return $"{hull.Name} doesn't carry the {name}.";
            int room = Room(hull, type, except);
            return room >= count ? null : room == 0 ? $"{hull.Name} has no room for the {name}." : $"{hull.Name} has room for {room} {name}.";
        }

        // A flight of a field's, or of another carrier's, taken in as hers (a course of the player's onto her deck, Orders.SetCourse): her flight
        // from now on, home on her as she sails, landing aboard into her wing (Recover); counted aloft by her wing at once, so the room is
        // theirs. A field's aircraft leave their squadron now (that field's stores target down for them, as for any that leave it). Each pool
        // stays put: what it carries goes back where it was drawn, a field's stock or the other carrier's magazine.
        public void Adopt(Flight flight, Hull to)
        {
            if (flight.CarrierHullId != 0 || flight.DetachedFromHullId != 0)
                BackToMagazine(flight, flight.CarrierHullId != 0 ? flight.CarrierHullId : flight.DetachedFromHullId);
            else if (_state.Squadron(flight.SquadronId) is Squadron squadron)
            {
                foreach (Airframe a in flight.Airframes)
                    squadron.Airframes.Remove(a);
                Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(flight.UnitIni), flight.Airframes.Count, squadron.BaseId);
                if (_state.OwnerOf(squadron.BaseId) == flight.SideId)
                    Logistics.Return(_state.StockOf(squadron.BaseId), _catalog, flight.Weapons, aircraft: true);
            }
            Disarm(flight);
            // (Flown to her empty: unarmed as a rebase is, never met and seeing nothing until it lands (Flight.Unarmed), whatever it is
            // ordered to do after; a played battle would give it its loadout's weapons.)
            flight.Unarmed = true;
            // (A rebase it was on is over: hers now, counted aloft, not on its way to her too.)
            flight.Rebase = null;
            flight.SquadronId = 0;
            flight.DetachedFromHullId = 0;
            flight.LeftHullId = 0;
            flight.CarrierHullId = to.Id;
            flight.HoldsOverCarrier = false;
            flight.HoldAimedAt = null;
            flight.Returning = false;
        }

        // A flight of hers leaving her wing for good (landing at a field of ours, AirOperations.Arrive; a rebase taking off, Sim/Rebases): no
        // longer aloft from her, so her room for its type opens; what it carries back in her magazine (the pool stays put); a field's flight with
        // no squadron yet, joining the field's squadron of its type as it lands (AirOperations.Land); her hull kept as the deck it left
        // (Flight.LeftHullId: her AIR OPS lists it, the landing names her).
        public void LeaveDeck(Flight flight)
        {
            BackToMagazine(flight, flight.CarrierHullId);
            Disarm(flight);
            flight.LeftHullId = flight.CarrierHullId;
            flight.CarrierHullId = 0;
            flight.SquadronId = 0;
            flight.HoldsOverCarrier = false;
            flight.HoldAimedAt = null;
        }

        // A field's flight landed aboard her as a whole (a rebase's, Sim/Rebases.Board; a land aircraft aboard her as a played battle ends,
        // AirOperations.BoardFromBattle): its aircraft into her wing as counts (CarrierWings.Give, never past her whole wing of the type), cooling
        // down as any landed aboard (Hull.Recovering); out of their squadron if they had one, its field's stores target down for them and what
        // they carry back in that field's stock (each pool stays put: nothing into her magazine); the flight gone. How many she took.
        public int Board(Flight flight, Hull hull)
        {
            string type = flight.UnitIni;
            int n = flight.Airframes.Count;
            if (_state.Squadron(flight.SquadronId) is Squadron squadron)
            {
                foreach (Airframe a in flight.Airframes)
                    squadron.Airframes.Remove(a);
                Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(type), n, squadron.BaseId);
                if (_state.OwnerOf(squadron.BaseId) == flight.SideId)
                    Logistics.Return(_state.StockOf(squadron.BaseId), _catalog, flight.Weapons, aircraft: true);
            }
            // ((Rework P9, C0) An allied fleet's aircraft no longer owed back once in a carrier's wing: AI/AlliedWar.Boarded.)
            AI.AlliedWar.Boarded(_state, flight.Airframes);
            int back = CarrierWings.Give(_catalog.Ship(hull.UnitIni), hull, type, n);
            if (back > 0)
                hull.Recovering.Add(new DeckRecovery { Type = type, Count = back, Until = _state.Now.AddMinutes(_catalog.Aircraft(type).Loadout(flight.LoadoutName).CoolDownMinutes) });
            _state.Flights.Remove(flight);
            return back;
        }

        private void BackToMagazine(Flight flight, int hullId)
        {
            if (HullOf(hullId, out _) is Hull hull)
                CarrierWings.Return(_catalog.Ship(hull.UnitIni), hull, CarrierWings.Cost(_catalog, flight.Weapons));
        }

        private static void Disarm(Flight flight)
        {
            foreach (string weapon in flight.Weapons.Keys.ToList())
                flight.Weapons[weapon] = 0;
        }

        // Where a carrier flight goes home to: her group's place now (and the group, for where she will be: Home.MeetPoint); null with her
        // gone (sunk, or of another side).
        public Home HomeOf(Flight flight) => HomeOf(flight.CarrierHullId, flight.SideId);

        // ((Decks and fields) Any carrier's of a side, as a Home: a rebase's to her, Sim/Rebases.)
        public Home HomeOf(int hullId, string sideId)
        {
            Hull hull = HullOf(hullId, out TaskForce group);
            return hull == null || group.SideId != sideId ? null : new Home { Name = hull.Name, Point = group.Position, HullId = hull.Id, Group = group };
        }

        // (Rework A: returning flights aim ahead at the carrier's intercept point) Where an aircraft at `knots` from `from` meets a
        // group sailing on along its route at its map speed (Movement.MapKnots, 6x her own): lead pursuit, the time to get there worked
        // out again from the point it gives, up to InterceptRounds times (it closes while the aircraft is the faster, a third of the
        // error a round for a jet at 450 kn on a carrier at 6 x 25 kn; PaceRecovery holds her to her real speed for one no faster), her
        // route's end at most (she stops there). Her place now while she holds, or for an aircraft no faster than she sails.
        public const int InterceptRounds = 20;
        public const double InterceptCloseNm = 0.1;

        // ((Decks and fields) `delayHours`: the aircraft leaves that much later (a rebase's preparation, the REBASE
        // list's reach: Sim/Rebases.Choices), she sailing on meanwhile.)
        public static GeoPoint Intercept(TaskForce group, GeoPoint from, double knots, double delayHours = 0)
        {
            double sails = group.Route.Count > 0 ? Movement.MapKnots(group) : 0;
            if (sails <= 0)
                return group.Position;
            GeoPoint at = delayHours > 0 ? Missions.Along(group, sails * delayHours).Point : group.Position;
            if (knots <= sails)
                return at;
            double hours = GeoPoint.DistanceNm(from, at) / knots;
            for (int i = 0; i < InterceptRounds; i++)
            {
                at = Missions.Along(group, sails * (delayHours + hours)).Point;
                double next = GeoPoint.DistanceNm(from, at) / knots;
                if (Math.Abs(next - hours) * knots < InterceptCloseNm)
                    break;
                hours = next;
            }
            return at;
        }

        // (Rework A) A group sails at its real speed (TaskForce.AtRealSpeed: Movement.MapFactor 1) while a flight of one of its carriers
        // coming home to her (Returning) is slower than CatchShare times the group's map speed (6x its speed): a slow type could never catch
        // her (a helicopter at 120 kn, a carrier at 6 x 25 = 150 kn), and its bingo was to a point running away; one not
        // half as fast again took a long chase from astern (an E-2C at 256 kn after a 30 kn carrier, 180 on the map). At 6x again once those
        // are aboard (or gone). Each step before anything moves (Update), both sides.
        public const double CatchShare = 1.5;

        public void PaceRecovery()
        {
            var held = new HashSet<int>();
            foreach (Flight flight in _state.Flights.Where(f => f.CarrierHullId != 0 && f.Returning))
                if (HullOf(flight.CarrierHullId, out TaskForce group) != null && group.SideId == flight.SideId
                    && flight.SpeedKnots < CatchShare * Movement.SpeedOf(group) * Movement.ShipMapFactor)
                    held.Add(group.Id);
            foreach (TaskForce group in _state.TaskForces)
                group.AtRealSpeed = held.Contains(group.Id);
        }

        // --- Counts, for the panel ---------------------------------------------------------------------

        // The flights aloft from a carrier (flying), and those arming on her deck.
        public List<Flight> FlightsAloft(Hull hull) => hull == null ? new List<Flight>() : _state.Flights.Where(f => f.CarrierHullId == hull.Id).ToList();

        public List<PendingFlight> Arming(Hull hull) =>
            hull == null ? new List<PendingFlight>() : _state.PendingFlights.Where(p => p.CarrierHullId == hull.Id).OrderBy(p => p.ReadyAt).ToList();

        // Aircraft of a type landed aboard still cooling down (not launchable).
        public int CoolingDown(Hull hull, string type) => hull.Recovering.Where(r => r.Type == type && r.Until > _state.Now).Sum(r => r.Count);

        // How many of a type she can launch now: those aboard (the arming are not) less those cooling down; none of a type that doesn't
        // fly from a deck.
        public int Launchable(Hull hull, string type)
        {
            ShipSpec spec = hull == null ? null : _catalog.Ship(hull.UnitIni);
            if (!IsCarrier(_catalog, spec, hull) || !Eligible(_catalog, type))
                return 0;
            int aboard = CarrierWings.Aboard(spec, hull).Where(g => g.Aircraft == type).Select(g => g.Count).FirstOrDefault();
            return Math.Max(0, aboard - CoolingDown(hull, type));
        }

        // The launchable types of a carrier's wing, with the counts a panel shows: aboard, launchable, arming, aloft, lost and the whole
        // wing's. Every type of the wing, the ones that stay aboard too (Launchable then 0).
        public sealed class DeckType
        {
            public string Type;
            public bool Flies;
            public int Full, Aboard, Launchable, Cooling, Arming, Flying, Lost;
            public int Aloft => Arming + Flying;
        }

        public List<DeckType> Wing(Hull hull)
        {
            ShipSpec spec = _catalog.Ship(hull.UnitIni);
            var rows = new List<DeckType>();
            if (!CarrierWings.Tracked(spec, hull))
                return rows;
            foreach (var (type, full) in CarrierWings.Full(spec, hull))
                rows.Add(new DeckType
                {
                    Type = type, Flies = Eligible(_catalog, type), Full = full,
                    Aboard = CarrierWings.Aboard(spec, hull).Where(g => g.Aircraft == type).Sum(g => g.Count),
                    Launchable = Launchable(hull, type), Cooling = CoolingDown(hull, type),
                    Arming = _state.PendingFlights.Where(p => p.CarrierHullId == hull.Id && p.UnitIni == type).Sum(p => p.Airframes.Count),
                    Flying = _state.Flights.Where(f => f.CarrierHullId == hull.Id && f.UnitIni == type).Sum(f => f.Airframes.Count),
                    Lost = CarrierWings.LostOf(_state, spec, hull, type),
                });
            return rows;
        }

        // The deck cycle: aircraft launched in the last hour and those arming (who hold their places), against what she may launch an
        // hour; the places left; when the next one is free again (the oldest launch's hour is up), null if it isn't waiting on one.
        public int CycleUsed(Hull hull) =>
            hull.Launches.Where(l => (_state.Now - l.At).TotalMinutes < CycleMinutes).Sum(l => l.Count)
            + _state.PendingFlights.Where(p => p.CarrierHullId == hull.Id).Sum(p => p.Airframes.Count);

        public int CycleLeft(Hull hull) => Math.Max(0, CycleOf(hull) - CycleUsed(hull));

        public DateTime? NextPlace(Hull hull) =>
            hull.Launches.Where(l => (_state.Now - l.At).TotalMinutes < CycleMinutes).Select(l => (DateTime?)l.At.AddMinutes(CycleMinutes)).OrderBy(t => t).FirstOrDefault();

        // Why she can't launch now (null: she can): not the player's, not a fleet carrier, in port.
        // ((Rework P8, package C: they strike from the map) Or one of a side the game master runs for after its takeover
        // (Rhythm.RunsFor): her raids and their spotters, planned only by Commander.DeckLaunch (CommanderDecks), every other launch path being
        // the player's (AIR OPS, his commanders, reliefs, rebases, front support). Never the allied AI, nor a side before its takeover or held.)
        public string LaunchRefused(Hull hull)
        {
            TaskForce group = GroupOf(hull);
            ShipSpec spec = hull == null ? null : _catalog.Ship(hull.UnitIni);
            if (group == null)
                return "That carrier is gone.";
            if (!_state.IsPlayerSide(group.SideId) && !Rhythm.RunsFor(_state, group.SideId) || !IsCarrier(_catalog, spec, hull))
                return $"{hull.Name} doesn't launch aircraft on the map.";
            if (!group.AtSea)
                return $"{hull.Name} is in port: her aircraft launch at sea.";
            return null;
        }

        // --- Arming, launching, landing ------------------------------------------------------------

        // Arm `count` aircraft of a type off a carrier's deck with a loadout, drawing their weapons from her magazine (the weapons as the
        // game's flight deck counts them: points, and accountable rounds by category); they are ready after the loadout's ready-up and
        // take off then if launchWhenReady, else wait for Launch. Null, with the reason, when she is in port, the type or loadout can't fly
        // from a deck, too few are launchable, the deck cycle is full or the magazine is short.
        // ((Decks and fields) `unarmed`: a rebase's (Sim/Rebases), nothing drawn from her magazine; the deck cycle counts it.)
        public PendingFlight Prepare(Hull hull, string type, string loadoutName, int count, string callsign, bool launchWhenReady, out string refused, bool unarmed = false, bool forFront = false)
        {
            // ((Tutorial lessons: grounded until Free play, no Soviet aircraft by any path) None armed
            // off a deck of a side the lessons ground (Lessons.Grounds), as AirOperations.Prepare: the one way every deck flight is made, the AI's
            // air task, a relief's, a rebase's, a front's.) (The lessons asked first, so no other campaign pays for finding her group.)
            if (Lessons.Running(_state) && GroupOf(hull) is TaskForce held && Lessons.Grounds(_state, held.SideId))
            {
                refused = AirOperations.GroundedText;
                return null;
            }
            // ((Rework G10) Aircraft on a front are armed for it alone: Sim/FrontSupports. ((1.0.1 frontSupport) Only those it flies:
            // the rest of her type launch as any, FrontSupports.Reserved; none past them, Busy.)
            int frontHeld = forFront ? 0 : FrontSupports.Reserved(_state, hull, type);
            if (frontHeld > 0 && Launchable(hull, type) <= frontHeld)
            {
                refused = FrontSupports.Busy;
                return null;
            }
            refused = LaunchRefused(hull);
            if (refused != null)
                return null;
            ShipSpec spec = _catalog.Ship(hull.UnitIni);
            if (!Eligible(_catalog, type))
            {
                // (0.25: helicopters stay aboard for battles; 0.24: only her fighters and E-2Cs flew on the map.)
                refused = _catalog.Aircraft(type)?.Helicopter == true
                    ? $"{_catalog.DisplayName(type)} stays aboard {hull.Name}: her helicopters fight in battles only, her fixed-wing aircraft fly on the map."
                    : $"{_catalog.DisplayName(type)} doesn't fly from {hull.Name}'s deck on the map.";
                return null;
            }
            // (0.25, audit F68: those her launch points take.)
            LoadoutSpec loadout = Loadouts(_catalog, type, spec).FirstOrDefault(l => l.Name == loadoutName);
            if (loadout == null)
            {
                refused = $"{_catalog.DisplayName(type)} can't fly {loadoutName} from a deck on the map.";
                return null;
            }
            // ((1.0.1 loadouts) Never one not in service by the campaign's date, whoever arms it (an alert line, a relief's copy,
            // a front support, the AI): AIR OPS and the battle's deck panel list only those.)
            if (!unarmed && !loadout.InService(_state.Now.Year))
            {
                refused = NotInService(loadout);
                return null;
            }
            // (0.25, item 2) A store her magazine never holds: said so, not as a shortage (a 1985 deck's AGM-88As).
            List<string> missing = unarmed ? new List<string>() : StoresMissing(_catalog, spec, hull, loadout);
            if (missing.Count > 0)
            {
                refused = $"{hull.Name}'s magazine holds no {Story.Join(missing)}: her {_catalog.DisplayName(type)} can't be armed in {loadout.Name}.";
                return null;
            }
            int launchable = Launchable(hull, type) - frontHeld;
            if (count < 1 || launchable < count)
            {
                refused = launchable == 0 ? $"No {_catalog.DisplayName(type)} to launch from {hull.Name}."
                    : $"Only {launchable} {_catalog.DisplayName(type)} {(frontHeld > 0 ? "free of her front support" : "to launch from " + hull.Name)}.";
                return null;
            }
            int left = CycleLeft(hull);
            if (left < count)
            {
                DateTime? next = NextPlace(hull);
                refused = $"{hull.Name}'s deck can launch {left} more aircraft this hour ({CycleOf(hull)} an hour)" + (next is DateTime at ? $": the next place is free {TimeText.At(at, _state.Now)}." : ".");
                return null;
            }
            WingDraw cost = null;
            if (!unarmed && !CarrierWings.CanArmAircraft(_catalog, spec, hull, loadout, count, out cost))
            {
                refused = $"{hull.Name}'s magazine can't arm {count} {_catalog.DisplayName(type)} in {loadout.Name}.";
                return null;
            }
            CarrierWings.Take(spec, hull, type, count);
            CarrierWings.Draw(spec, hull, cost);
            DateTime readyAt = _state.Now.AddMinutes(loadout.ReadyUpMinutes);
            var pending = new PendingFlight
            {
                Id = _state.NextId(), Callsign = callsign, CarrierHullId = hull.Id, UnitIni = type, LoadoutName = loadout.Name,
                ReadyAt = readyAt, LaunchWhenReady = launchWhenReady,
            };
            foreach (var weapon in loadout.Weapons.Where(w => w.Value > 0 && !unarmed))
                pending.Weapons[weapon.Key] = weapon.Value * count;
            for (int i = 0; i < count; i++)
                pending.Airframes.Add(new Airframe { Id = _state.NextId(), UnitIni = type, Status = AirframeStatus.Arming, Until = readyAt });
            _state.PendingFlights.Add(pending);
            return pending;
        }

        // Take off now if armed, else as soon as it is (AirOperations.Launch).
        public void Launch(PendingFlight pending) => _air.Launch(pending);

        // Stand the aircraft down: back on the deck at once, their weapons back in the magazine. (Also what AirOperations.Cancel does for
        // one of a carrier's.)
        public void Cancel(PendingFlight pending)
        {
            _state.PendingFlights.Remove(pending);
            Hull hull = HullOf(pending.CarrierHullId, out _);
            if (hull == null)
                return;
            ShipSpec spec = _catalog.Ship(hull.UnitIni);
            CarrierWings.Give(spec, hull, pending.UnitIni, pending.Airframes.Count);
            CarrierWings.Return(spec, hull, CarrierWings.Cost(_catalog, pending.Weapons));
        }

        // ((Audit L32, second case) The inverse of Cancel, for a flight stood down for a battle that then couldn't start (Battles.PutBackStoodDown): its
        // aircraft and weapons off her deck again and the flight pending as it was. False when she or the aircraft are gone. `group`: hers.)
        public bool PutBack(PendingFlight pending, out TaskForce group)
        {
            Hull hull = HullOf(pending.CarrierHullId, out group);
            if (hull == null || _state.PendingFlights.Contains(pending))
                return false;
            ShipSpec spec = _catalog.Ship(hull.UnitIni);
            if (!CarrierWings.Take(spec, hull, pending.UnitIni, pending.Airframes.Count))
                return false;
            CarrierWings.Draw(spec, hull, CarrierWings.Cost(_catalog, pending.Weapons));
            _state.PendingFlights.Add(pending);
            return true;
        }

        // The flight takes off over her place (AirOperations.TakeOff for one of a carrier's); `deferred`: as it got armed, not at the
        // player's own Launch click. She in port meanwhile, the flight is stood down; gone, forgotten.
        public void TakeOff(PendingFlight pending, bool deferred)
        {
            Hull hull = HullOf(pending.CarrierHullId, out TaskForce group);
            if (hull == null)
            {
                _state.PendingFlights.Remove(pending);
                return;
            }
            if (!group.AtSea)
            {
                Cancel(pending);
                _state.Tell(group.SideId, $"{pending.Callsign} stood down: {hull.Name} is in port.", MessageKind.Air, MessageLevel.Notice, group.Position, group.Id);
                return;
            }
            // ((1.0.4) Its order given on the ground no longer possible from where she is now: it stays armed on her deck, held, told once.)
            if (_air.OrderDropped(pending, hull.Name, group.SideId, group.Position, group.Id))
                return;
            AircraftSpec aircraft = _catalog.Aircraft(pending.UnitIni);
            LoadoutSpec loadout = aircraft.Loadout(pending.LoadoutName);
            // (0.25, audit F68: a VTOL's off her deck vertically, DeckRangeNm.)
            double fuel = DeckRangeNm(hull, pending.UnitIni, loadout);
            var flight = new Flight
            {
                Id = _state.NextId(),
                Name = pending.Callsign,
                SideId = group.SideId,
                Nation = Flags.OfAircraft(_state, group.SideId, pending.UnitIni, group.Nation),
                CarrierHullId = hull.Id,
                UnitIni = pending.UnitIni,
                LoadoutName = loadout.Name,
                Position = group.Position,
                SpeedKnots = aircraft.CruiseKnots,
                FuelNm = fuel,
                MaxFuelNm = fuel,
                // (0.25, audit F48) With no orders it holds off her and follows her (AirOperations.HoldOverCarrier); a relief is
                // given its station's patrol at once (Reliefs.Adopt).
                // ((Rework F2) One her task force's commander armed (PendingFlight.Commanded) flies its mission at once: no hold.)
                // ((1.0.4) Nor one with an order given on the ground: it flies it at once, FlyOrder below.)
                HoldsOverCarrier = pending.StationId == 0 && !pending.Commanded && pending.FrontSupportId == 0 && pending.Order == null,
            };
            foreach (Airframe a in pending.Airframes)
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.AircraftAtTakeOff = flight.Airframes.Count;
            foreach (var weapon in pending.Weapons)
                flight.Weapons[weapon.Key] = weapon.Value;
            hull.Launches.Add(new DeckLaunch { At = _state.Now, Count = flight.Airframes.Count });
            _state.PendingFlights.Remove(pending);
            _state.Flights.Add(flight);
            // ((Decks and fields) A rebase: unarmed, on its way, out of her wing for good: Sim/Rebases.TakeOff.)
            if (pending.Rebase != null && _air.Rebases != null)
            {
                flight.HoldsOverCarrier = false;
                _state.Tell(flight.SideId, $"{flight.Name} airborne from {hull.Name}, rebasing to {_air.Rebases.ToName(pending.Rebase)}, unarmed.",
                    MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
                _air.Rebases.TakeOff(flight, pending.Rebase);
                return;
            }
            // ((Rework G10) A squadron on a front: off by itself on its mission, its bombs given to it there.)
            if (pending.FrontSupportId != 0 && _air.Support != null)
            {
                _air.Support.TookOff(flight, pending.FrontSupportId);
                return;
            }
            // ((1.0.4) Its order given on the ground: flown now, one routine line naming it. Not given after all (refused
            // in the air, where the check before take-off passed): it holds off her for orders as any other.)
            if (pending.Order != null)
            {
                if (_air.FlyOrder?.Invoke(flight, pending) is string doing)
                {
                    _state.Tell(flight.SideId, AirOpsList.AirborneOnOrder(flight.Name, hull.Name, loadout.Name, doing, Reliefs.StationText(_state, flight.Mission?.StationId ?? 0)), MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
                    return;
                }
                flight.HoldsOverCarrier = pending.StationId == 0 && !pending.Commanded && pending.FrontSupportId == 0;
            }
            bool notice = deferred && pending.StationId == 0 && !pending.Commanded && _state.IsPlayerSide(flight.SideId);
            // (0.25, audit F48: "holding over the carrier" while it held where it took off, she sailing away.)
            string holding = flight.HoldsOverCarrier ? $": holding {AirOperations.HoldOffNm:0} nm off her, following her, for orders (a course within {AirOperations.SnapToFieldNm:0} nm of her lands it aboard)." : ".";
            // ((1.0.3, A3) A relief's names its station: Reliefs.StationText.)
            string station = Reliefs.StationText(_state, pending.StationId);
            _state.Tell(flight.SideId, $"{flight.Name} airborne from {hull.Name} ({loadout.Name}){holding}" + (station != null ? $" {station}." : ""),
                MessageKind.Air, notice ? MessageLevel.Notice : MessageLevel.Routine, flight.Position, flight.Id).FlightReady = notice;
        }

        // The flight's aircraft landed aboard (AirOperations.LandAboard, which splits off a flight's part): the deck's count up, what it
        // didn't fire back in the magazine, the aircraft cooling down by their loadout's cool-down before they can launch again. Her
        // gone, the flight is just gone.
        public void Recover(Flight flight)
        {
            _state.Flights.Remove(flight);
            Hull hull = HullOf(flight.CarrierHullId, out _);
            if (hull == null)
                return;
            ShipSpec spec = _catalog.Ship(hull.UnitIni);
            LoadoutSpec loadout = _catalog.Aircraft(flight.UnitIni).Loadout(flight.LoadoutName);
            int back = CarrierWings.Give(spec, hull, flight.UnitIni, flight.Airframes.Count);
            // ((Rework G10) A sortie on a front brings back nothing her magazine gave it.)
            if (flight.FrontSupportId != 0)
                flight.Weapons.Clear();
            CarrierWings.Return(spec, hull, CarrierWings.Cost(_catalog, flight.Weapons));
            foreach (Airframe a in flight.Airframes)
                a.Status = AirframeStatus.Maintenance;
            if (back > 0)
                hull.Recovering.Add(new DeckRecovery { Type = flight.UnitIni, Count = back, Until = _state.Now.AddMinutes(loadout.CoolDownMinutes) });
            _state.Tell(flight.SideId, $"{flight.Name} landed aboard {hull.Name}.", MessageKind.Air, MessageLevel.Routine, flight.Position, flight.Id);
        }

        // Each step: launches older than the cycle and cool-downs over forgotten; a flight arming on a carrier now in port stood down.
        public void Update()
        {
            // ((Rework A) A carrier with a slow flight coming home to her at her real speed this step: PaceRecovery.)
            PaceRecovery();
            foreach (PendingFlight pending in _state.PendingFlights.Where(p => p.CarrierHullId != 0).ToList())
                if (HullOf(pending.CarrierHullId, out TaskForce group) == null)
                    _state.PendingFlights.Remove(pending);
                else if (!group.AtSea)
                {
                    Cancel(pending);
                    _state.Tell(group.SideId, $"{pending.Callsign} stood down: {group.Name} is in port.", MessageKind.Air, MessageLevel.Notice, group.Position, group.Id);
                }
            foreach (TaskForce group in _state.TaskForces.Where(t => t.Ships.Any(h => h.Launches.Count > 0 || h.Recovering.Count > 0)))
                foreach (Hull hull in group.Ships)
                {
                    hull.Launches.RemoveAll(l => (_state.Now - l.At).TotalMinutes >= CycleMinutes);
                    hull.Recovering.RemoveAll(r => r.Until <= _state.Now);
                }
            // ((1.0.1: helicopters are always back on every ship) A kept wing's helicopters back aboard
            // (CarrierWings.HelicoptersBack): a flight of hers lost outside a battle, a save from before, a start short. Only hulls whose kept
            // wing is short (Wing set); a plain loop.)
            foreach (TaskForce group in _state.TaskForces)
                foreach (Hull hull in group.Ships)
                    if (hull.Wing != null)
                        CarrierWings.HelicoptersBack(_state, _catalog, _catalog.Ship(hull.UnitIni), hull);
        }

        // --- Battles, losses, port --------------------------------------------------------------------

        // Her arming flights stand down (a battle): back on the deck, their weapons back in the magazine, told. How many aircraft.
        // (0.25, the same for carriers) Not those `kept`: her armed, held flights, ready on her deck in a battle played
        // (Battles.ReadiesOnDeck, ReadyDeck; said once it is launched, Battles.TellReady). `autoResolved`: a battle settled at once
        // (Battles.Plan's, a landing left to its garrison), every one stands down, to fight with her wing. Each named as it was,
        // arming or armed, in one line.
        public int StandDown(TaskForce group, Func<PendingFlight, bool> kept = null, bool autoResolved = false, List<PendingFlight> stoodDown = null)
        {
            var told = new List<string>();
            int aircraft = 0;
            foreach (PendingFlight pending in _state.PendingFlights.Where(p => p.CarrierHullId != 0 && group.Ships.Any(h => h.Id == p.CarrierHullId)).ToList())
            {
                if (!autoResolved && kept?.Invoke(pending) == true)
                    continue;
                aircraft += pending.Airframes.Count;
                told.Add($"{pending.Callsign} ({(pending.ReadyAt <= _state.Now && pending.Airframes.All(a => a.Status != AirframeStatus.Arming) ? "armed" : "arming")})");
                Cancel(pending);
                stoodDown?.Add(pending);
            }
            if (told.Count > 0)
                _state.Tell(group.SideId, $"{group.Name} is in a battle{(autoResolved ? " (auto-resolved)" : "")}: {Story.Join(told)} stood down, aircraft and weapons back aboard"
                                          + (autoResolved ? " to fight with her wing." : "."), MessageKind.Air, MessageLevel.Notice, group.Position, group.Id);
            return aircraft;
        }

        // A carrier sunk: her flights aloft are lost at once (arming ones too), in one line. Null when she had none.
        public string LoseFlights(Hull hull)
        {
            List<Flight> flying = FlightsAloft(hull);
            List<PendingFlight> arming = Arming(hull);
            foreach (Flight flight in flying)
            {
                // (0.25, Batch 10) In the loss log, by her air wing.
                CampaignLogs.AircraftLost(_state, _catalog, flight, flight.Airframes.Count, $"Aloft when {hull.Name} was lost", hull.Name);
                _state.Flights.Remove(flight);
            }
            foreach (PendingFlight pending in arming)
                _state.PendingFlights.Remove(pending);
            if (flying.Count + arming.Count == 0)
                return null;
            string what = Story.Join(flying.Select(f => $"{f.Name} ({f.Airframes.Count} {_catalog.DisplayName(f.UnitIni)})")
                .Concat(arming.Select(p => $"{p.Callsign} ({p.Airframes.Count} {_catalog.DisplayName(p.UnitIni)}, {(p.ReadyAt <= _state.Now ? "armed" : "arming")})")));
            return $"her {flying.Count + arming.Count} flight{(flying.Count + arming.Count == 1 ? "" : "s")} aloft {(flying.Count + arming.Count == 1 ? "is" : "are")} lost with her: {what}";
        }

        // A group is ordered into port: her flights are called home (those arming stood down), told once. True when she has any aloft.
        public bool PortOrdered(TaskForce group)
        {
            bool any = false;
            foreach (Hull hull in Carriers(group))
            {
                foreach (PendingFlight pending in Arming(hull))
                    Cancel(pending);
                foreach (Flight flight in FlightsAloft(hull).Where(f => !f.Returning))
                {
                    any = true;
                    _air.ReturnToBase(flight, $"{group.Name} is entering port");
                }
                any |= FlightsAloft(hull).Count > 0;
            }
            return any;
        }

        // She is at the port she was ordered to but enters it only once every flight is aboard: true while any is aloft (called home
        // again, the player told once that she waits).
        public bool WaitsForRecovery(TaskForce group)
        {
            if (!_state.IsPlayerSide(group.SideId) || !PortOrdered(group))
            {
                _state.WaitTold.Remove(group.Id);
                return false;
            }
            if (_state.WaitTold.Add(group.Id))
                _state.Tell(group.SideId, $"{group.Name} waits off {_state.Base(group.DestinationPortId)?.name ?? "port"} until her aircraft are aboard.",
                    MessageKind.Air, MessageLevel.Notice, group.Position, group.Id);
            return true;
        }
    }
}
