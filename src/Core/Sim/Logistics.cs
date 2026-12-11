using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Logistics: what bases hold, and what ships and aircraft take from it.
    // - Stocks are by supply class (0.18, Data/SupplyClass: air-to-air missiles, torpedoes, heavy shells...), not by
    //   weapon: a round of a class arms any weapon of that class, whatever its nation, so a captured base's stocks arm
    //   the captor's ships and aircraft. Ships' and aircraft's own loads stay by weapon; what they take from a stock or
    //   give back to it counts in its class. Weapons of no class (drop tanks, pods, containers) need no stock.
    // - Full stocks (a base's target): a naval base holds HomeLoads full loads of every ship based there and one load of
    //   every ship type its side sails, plus fuel; a port a load of each ship type of its nation and fuel (0.21), and (0.22 R4) of its allies' types based near it (PortTypes); an air base weapons for SortiesPerLoadout
    //   sorties of each loadout of the aircraft based there, and aviation fuel, plus (BaselineAircraft) those of a
    //   typical squadron of its side, so a field with no aircraft at the start can arm those that come.
    // - Ships: a task force in a friendly port, once berthed (BerthHours), refuels and rearms from the port's
    //   stocks every hour: fuel in RefuelHours from dry, HeavyRoundsPerHour missiles, torpedoes and the like
    //   per ship (a cruiser from empty takes a day), GunRoundsPerHour of each gun ammunition. At sea ships
    //   burn fuel over their endurance (nuclear ships none); warned at 50, 25 and 10 %; with a ship's bunkers
    //   dry the task force limps at LimpKnots. (0.22) A carrier's magazine for its aircraft refills there too
    //   (CarrierWings.Refill); a replenishment ship loads from the port's stock, and at sea gives another group what it lacks
    //   at the same rates (Sim/Replenishment, ReplenishAtSea).
    // - Aircraft: arming takes the loadout's weapons and fuel from the base (AirOperations); weapons not
    //   fired go into the stocks where the flight lands.
    // - Battles spend real rounds (Battles.Apply).
    // - What each base holds at the start is its target; supply convoys (Supply) bring it back up to that. An air
    //   base's target follows its aircraft: it moves with those that rebase (MoveAircraftStores; their fly-away kit
    //   comes with them from the old field's stock, MoveKit), shrinks with
    //   those lost (DropAircraftStores), and grows with those delivered, which bring their stores with them
    //   (Shipyards). (A ship's stores stay in the target of the naval base it started at, or was built at.)
    internal sealed class Logistics
    {
        public const double BerthHours = 2;
        public const double RefuelHours = 8;
        public const int HeavyRoundsPerHour = 6;
        public const int GunRoundsPerHour = 1000;
        public const double LimpKnots = 5;
        private static readonly double[] FuelWarnings = { 0.5, 0.25, 0.1 };

        // How deep stocks are (0.16: 5 sorties an aircraft, 3 reloads a ship; before, 2 and 2).
        public const int HomeLoads = 3;
        public const int SortiesPerLoadout = 5;
        // (0.23.1: port stocks halved) the share of their weapons naval bases and ports (not depots) start with and keep (SetUp).
        public const double StockShare = 0.5;
        private const int FuelSorties = 20;
        public const double NavalBaseFuelT = 20000, PortFuelT = 5000, HomeBunkers = 3;
        private const double AirBaseJetFuelT = 500;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;

        public Logistics(CampaignState state, IUnitCatalog catalog)
        {
            _state = state;
            _catalog = catalog;
        }

        // --- Start ------------------------------------------------------------------------------------

        public static void SetUp(CampaignState state, IUnitCatalog catalog)
        {
            state.ReplenishedThrough = Hour(state.Now);
            foreach (TaskForce taskForce in state.TaskForces)
                foreach (Hull ship in taskForce.Ships)
                    Fill(ship, catalog.Ship(ship.UnitIni));

            foreach (BaseDefinition b in state.Definition.bases)
            {
                BaseStock stock = state.StockOf(b.id);
                stock.ShipFuelT = b.kind == BaseKind.NavalBase ? NavalBaseFuelT : b.kind == BaseKind.Port ? PortFuelT : 0;
                stock.JetFuelT = b.kind == BaseKind.AirBase ? AirBaseJetFuelT : 0;
                if (b.kind == BaseKind.AirBase)
                    continue;
                // One load of every ship type its side sails at a naval base (allies rearm at each other's: 0.21, flags now the
                // ships' own), of every type of its nation at a port (0.21: minor ports also hold weapon stocks),
                // and (0.22 R4: Soviet ships replenish in Chinese ports and vice versa) of its allies' types based
                // near it (PortTypes); ships based at a naval base add their own (AddShipStores).
                foreach (string type in PortTypes(state, b, b.side, allies: true))
                    AddLoad(stock, catalog, catalog.Ship(type).Ammo, 1);
                // (A naval base's carrier magazines: below, whole.)
            }
            // (0.25, audit F05: only the groups in port counted, so those that start at sea, "at", added nothing to their home's stocks,
            // its target or the side's production: two thirds of Red Tide's red fleet, and Pacific 1985's Midway group, DESRON 15 and the
            // RAN group) Every ship's stores at its home (Hull.HomeId, its force's base; else its group's port), at sea or not, as
            // AddWingStores counts them. (An older save keeps the targets it has.)
            foreach (TaskForce taskForce in state.TaskForces.Where(t => t.Convoy == null))
                foreach (Hull ship in taskForce.Ships)
                {
                    if (!((ship.HomeId ?? taskForce.PortId) is string homeId) || !(state.Base(homeId) is BaseDefinition home))
                        continue;
                    AddShipStores(state.StockOf(homeId), catalog, catalog.Ship(ship.UnitIni), home.kind == BaseKind.NavalBase, hull: ship);
                }
            state.WingStores = true;
            state.AlliedPortStores = true;
            foreach (Squadron squadron in state.Squadrons)
            {
                BaseStock stock = state.StockOf(squadron.BaseId);
                foreach (var type in squadron.Airframes.GroupBy(a => a.UnitIni))
                    AddAircraftStores(stock, catalog, catalog.Aircraft(type.Key), type.Count());
            }
            AddAirfieldBaselines(state, catalog, state.Stocks);
            foreach (BaseDefinition b in state.Definition.bases)
                foreach (var store in b.stores ?? new Dictionary<string, int>())
                    state.StockOf(b.id).Add(store.Key, store.Value);
            // (0.23.1: port stocks halved; the 0.23 audit's NEW-1: a naval base held 200+ SAMs and 100+ anti-ship missiles,
            // so convoys didn't matter) a naval base's or port's weapons, not a depot's (its stock follows production) nor an
            // airfield's, StockShare of the above (rounded up: a class of one round kept), both sides; fuel as it was. What it takes
            // off is kept (PortStockCut): the depots still make as much as before (production kept as it was; Supply.SideTarget).
            foreach (BaseDefinition b in state.Definition.bases.Where(b => !state.IsDepot(b) && (b.kind == BaseKind.NavalBase || b.kind == BaseKind.Port)))
            {
                BaseStock stock = state.StockOf(b.id), cut = new BaseStock { BaseId = b.id };
                foreach (string ammo in stock.Ammo.Keys.ToList())
                {
                    int kept = (int)Math.Ceiling(stock.Ammo[ammo] * StockShare);
                    cut.Add(ammo, stock.Ammo[ammo] - kept);
                    stock.Ammo[ammo] = kept;
                }
                state.PortStockCut[b.id] = cut;
            }
            // (0.22: a carrier's magazine could refill only at a depot) and a carrier type's magazine at a naval
            // base, in the classes it refills from (CarrierWings.WingLoad): whole (0.23.1: one magazine halved, a carrier could never
            // fill up there).
            foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase))
                state.StockOf(b.id).Add(WingLoads(state, catalog, b.side));
            state.StocksByClass = true;
            // What each base holds now is what it should hold: supply (convoys) brings it back up to that.
            foreach (BaseDefinition b in state.Definition.bases)
                state.Targets[b.id] = state.StockOf(b.id).Copy();
            state.ProducedThrough = state.Now.Date;
            state.ConvoysPlannedAt = state.Now;
            state.AirfieldsSuppliedThrough = Hour(state.Now);
        }

        // What a base holds for a ship based there: HomeLoads of its weapons at a naval base, and HomeBunkers of
        // fuel. (For the starting stocks, and a new ship's target.)
        // (`loadout`: the ship's own, when it was built with another than its class's default.)
        // (0.22: a carrier's HomeLoads of its magazine too, in the classes it refills from: CarrierWings.WingLoad; `hull`, the ship.)
        public static void AddShipStores(BaseStock stock, IUnitCatalog catalog, ShipSpec spec, bool navalBase, string loadout = null, Hull hull = null)
        {
            if (navalBase)
            {
                // ((Custom weapons, CS-rules R5, R7) A ship with a fit: her own full load. Without one, as before.)
                AddLoad(stock, catalog, hull?.Fit != null ? Fits.FullLoad(spec, loadout ?? hull.Loadout, hull.Fit) : spec.AmmoFor(loadout), HomeLoads);
                if (hull != null)
                    stock.Add(CarrierWings.WingLoad(catalog, spec, hull), HomeLoads);
            }
            stock.ShipFuelT += spec.FuelT * HomeBunkers;
        }

        // The ship types of `sideId` a base holds a load of each of (SetUp): at a naval base every one its side sails; at a port
        // those of its own nation (the group's flag) and (0.22 R4: Soviet ships replenish in Chinese ports and vice
        // versa; `allies`) its allies' (the side's other nations') whose ship's home (Hull.HomeId, else its group's port) is within
        // AlliedPortNm of it: the ships based or routinely calling there, not the whole fleet's every type (stocks kept sane: a
        // Soviet missile boat at Fuzhou rearms there, a Kirov at Vladivostok doesn't make Zhanjiang hold its missiles).
        // `allies` false: the allies' alone (an older save's port gains them, AddAlliedPortStores).
        public const double AlliedPortNm = 1000;

        private static IEnumerable<string> PortTypes(CampaignState state, BaseDefinition b, string sideId, bool allies)
        {
            GeoPoint at = state.Position(b);
            bool Near(Hull ship, TaskForce group) =>
                (ship.HomeId ?? group.PortId ?? group.SailedFrom) is string home && state.Base(home) is BaseDefinition h && GeoPoint.DistanceNm(state.Position(h), at) <= AlliedPortNm;
            var ships = state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null).SelectMany(t => t.Ships.Select(s => (Ship: s, Group: t))).ToList();
            if (b.kind == BaseKind.NavalBase)
                return allies ? ships.Select(x => x.Ship.UnitIni).Distinct() : Enumerable.Empty<string>();
            var own = new HashSet<string>(ships.Where(x => x.Group.Nation == b.nation).Select(x => x.Ship.UnitIni));
            IEnumerable<string> near = ships.Where(x => x.Group.Nation != b.nation && Near(x.Ship, x.Group)).Select(x => x.Ship.UnitIni).Where(u => !own.Contains(u));
            return (allies ? own.Concat(near) : near).Distinct();
        }

        // (0.22 R4) An older save's ports (AlliedPortStores false): their targets gain a load of each of their holder's allied types
        // based near them (PortTypes), once; convoys bring them.
        public static void AddAlliedPortStores(CampaignState state, IUnitCatalog catalog)
        {
            if (state.AlliedPortStores)
                return;
            foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.Port && state.OwnerOf(b.id) != null))
                foreach (string type in PortTypes(state, b, state.OwnerOf(b.id), allies: false))
                    AddLoad(TargetFor(state, b.id), catalog, catalog.Ship(type).Ammo, 1);
            state.AlliedPortStores = true;
        }

        // A magazine of each carrier type a side sails (one hull of each, as its wing is), for each of its naval bases.
        private static BaseStock WingLoads(CampaignState state, IUnitCatalog catalog, string sideId)
        {
            var all = new BaseStock();
            foreach (Hull hull in state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null).SelectMany(t => t.Ships)
                         .GroupBy(s => s.UnitIni).Select(g => g.First()))
                all.Add(CarrierWings.WingLoad(catalog, catalog.Ship(hull.UnitIni), hull));
            return all;
        }

        // (0.22) An older save's targets gain what SetUp now gives (WingStores false): each naval base a magazine of each carrier
        // type its holder sails, and HomeLoads of the magazine of each carrier based there (its home, else its port); convoys
        // bring them.
        public static void AddWingStores(CampaignState state, IUnitCatalog catalog)
        {
            if (state.WingStores)
                return;
            foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) != null))
            {
                BaseStock target = TargetFor(state, b.id);
                target.Add(WingLoads(state, catalog, state.OwnerOf(b.id)));
                foreach (Hull hull in state.TaskForces.Where(t => t.SideId == state.OwnerOf(b.id)).SelectMany(t => t.Ships.Select(s => (Ship: s, Group: t)))
                             .Where(x => (x.Ship.HomeId ?? x.Group.PortId) == b.id).Select(x => x.Ship))
                    target.Add(CarrierWings.WingLoad(catalog, catalog.Ship(hull.UnitIni), hull), HomeLoads);
            }
            state.WingStores = true;
        }

        // What an air base holds for `count` aircraft of a type: SortiesPerLoadout sorties of each loadout's
        // weapons, and aviation fuel for FuelSorties sorties. (A class several loadouts carry, air-to-air missiles say,
        // counts for each of them, so there is more of it than SortiesPerLoadout sorties' worth: about 5.)
        public static void AddAircraftStores(BaseStock stock, IUnitCatalog catalog, AircraftSpec aircraft, int count)
        {
            foreach (LoadoutSpec loadout in aircraft.Loadouts)
                AddLoad(stock, catalog, loadout.Weapons, count * SortiesPerLoadout, aircraft: true);
            if (aircraft.Loadouts.Count > 0)
                stock.JetFuelT += count * FuelSorties * aircraft.Loadouts.Max(l => l.FuelKg) / 1000;
        }

        // An air base's floor (0.18: some air bases had no weapons in stock): the stores of
        // BaselineAircraft aircraft of its side's mix at the start, whether or not any are based there, beyond its own
        // aircraft's. Without it a field with no squadron at the start (Ching Chuan Kang) had nothing to arm the aircraft
        // that came, and supply never brought any.
        public const int BaselineAircraft = 12;

        // A typical squadron of the side: BaselineAircraft aircraft's stores, of the mean of the side's combat aircraft
        // (not transports, whose fuel would swell every field's).
        public static BaseStock TypicalSquadron(CampaignState state, IUnitCatalog catalog, string sideId)
        {
            var all = new BaseStock();
            int aircraft = 0;
            foreach (Squadron squadron in state.Squadrons.Where(s => s.SideId == sideId))
                foreach (var type in squadron.Airframes.GroupBy(a => a.UnitIni).Where(t => !Airlift.IsTransport(state.Definition, t.Key) && !Tankers.IsTanker(state.Definition, t.Key)))
                {
                    AddAircraftStores(all, catalog, catalog.Aircraft(type.Key), type.Count());
                    aircraft += type.Count();
                }
            var typical = new BaseStock();
            if (aircraft > 0)
                typical.Add(all, (double)BaselineAircraft / aircraft);
            return typical;
        }

        // Each air base's floor added to `stocks` (the starting stocks, or an older save's targets), for its owner.
        private static void AddAirfieldBaselines(CampaignState state, IUnitCatalog catalog, Dictionary<string, BaseStock> stocks)
        {
            var typical = new Dictionary<string, BaseStock>();
            foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind == BaseKind.AirBase))
            {
                string side = state.OwnerOf(b.id);
                if (side == null)
                    continue;
                if (!typical.TryGetValue(side, out BaseStock squadron))
                    typical[side] = squadron = TypicalSquadron(state, catalog, side);
                if (!stocks.TryGetValue(b.id, out BaseStock stock))
                    stocks[b.id] = stock = new BaseStock { BaseId = b.id };
                stock.Add(squadron);
            }
        }

        // An older save's stocks, targets and cargoes (by weapon) by supply class (their rounds summed into their weapon's
        // class; weapons of no class dropped), and each air base's floor added to its target (supply brings it).
        public static void ToClasses(CampaignState state, IUnitCatalog catalog)
        {
            if (state.StocksByClass)
                return;
            var stocks = state.Stocks.Values.Concat(state.Targets.Values)
                .Concat(state.TaskForces.Where(t => t.Convoy != null).Select(t => t.Convoy.Cargo))
                .Concat(state.Flights.Select(f => f.Airlift).Concat(state.PendingFlights.Select(p => p.Airlift)).Where(l => l != null)
                    .SelectMany(l => new[] { l.Cargo }.Concat(l.From.Values)));
            foreach (BaseStock stock in stocks)
            {
                var rounds = stock.Ammo.ToList();
                stock.Ammo.Clear();
                foreach (var entry in rounds)
                    if (SupplyClasses.KeyFor(catalog, entry.Key) is string key)
                        stock.Add(key, entry.Value);
            }
            AddAirfieldBaselines(state, catalog, state.Targets);
            state.StocksByClass = true;
        }

        // Aircraft changing base (a flight that stays where it landed, squadrons withdrawing from a captured base) take
        // what their base should hold for them along: the old field's target shrinks by their stores (never below
        // nothing), the new one's grows, so supply follows the aircraft.
        public static void MoveAircraftStores(CampaignState state, IUnitCatalog catalog, AircraftSpec aircraft, int count, string fromId, string toId)
        {
            if (count <= 0 || fromId == toId)
                return;
            DropAircraftStores(state, catalog, aircraft, count, fromId);
            AddAircraftStores(TargetFor(state, toId), catalog, aircraft, count);
        }

        // A flight that stays at another field brings its fly-away kit, as squadrons deployed with theirs (0.17):
        // KitSorties sorties of each loadout's weapons and aviation fuel for as many, taken from the old field's stocks
        // and, as far as they fall short, from its port's (`alsoFromId`, which feeds it: Supply.SupplyAirfields), as far as
        // they go. Supply brings the rest. Without it a rebased squadron had nothing to arm with until a convoy came, and
        // launched no aircraft into a battle. What the kit held (by supply class).
        public const int KitSorties = 2;

        public static Dictionary<string, int> MoveKit(CampaignState state, IUnitCatalog catalog, AircraftSpec aircraft, int count, string fromId, string toId, string alsoFromId = null)
        {
            var moved = new Dictionary<string, int>();
            if (count <= 0 || fromId == toId || aircraft.Loadouts.Count == 0)
                return moved;
            BaseStock to = state.StockOf(toId);
            var sources = new List<BaseStock> { state.StockOf(fromId) };
            if (alsoFromId != null && alsoFromId != toId && alsoFromId != fromId)
                sources.Add(state.StockOf(alsoFromId));
            var kit = new BaseStock();
            foreach (LoadoutSpec loadout in aircraft.Loadouts)
                AddLoad(kit, catalog, loadout.Weapons, count * KitSorties, aircraft: true);
            double fuelT = count * KitSorties * aircraft.Loadouts.Max(l => l.FuelKg) / 1000;
            foreach (BaseStock from in sources)
            {
                foreach (var supply in kit.Ammo.ToList())
                {
                    int n = Math.Min(supply.Value, from.AmmoOf(supply.Key));
                    if (n <= 0)
                        continue;
                    from.Add(supply.Key, -n);
                    to.Add(supply.Key, n);
                    kit.Add(supply.Key, -n);
                    moved[supply.Key] = (moved.TryGetValue(supply.Key, out int had) ? had : 0) + n;
                }
                double fuel = Math.Min(from.JetFuelT, fuelT);
                from.JetFuelT -= fuel;
                to.JetFuelT += fuel;
                fuelT -= fuel;
            }
            return moved;
        }

        // ((Rework M1c) A squadron moved whole to another field at a Career air start (Sim/CareerStarts): its whole stores
        // (AddAircraftStores' worth for `count` aircraft) go with it from the old field's stock, as far as the stock holds them, ammunition and jet
        // fuel; the targets move apart (MoveAircraftStores).)
        public static void MoveStores(CampaignState state, IUnitCatalog catalog, AircraftSpec aircraft, int count, string fromId, string toId)
        {
            if (count <= 0 || fromId == toId || aircraft == null)
                return;
            var stores = new BaseStock();
            AddAircraftStores(stores, catalog, aircraft, count);
            BaseStock from = state.StockOf(fromId), to = state.StockOf(toId);
            foreach (var supply in stores.Ammo.ToList())
            {
                int n = Math.Min(supply.Value, from.AmmoOf(supply.Key));
                if (n <= 0)
                    continue;
                from.Add(supply.Key, -n);
                to.Add(supply.Key, n);
            }
            double fuel = Math.Min(from.JetFuelT, stores.JetFuelT);
            from.JetFuelT -= fuel;
            to.JetFuelT += fuel;
        }

        // Aircraft lost: their field no longer needs to hold their stores (its target shrinks, never below nothing;
        // what is in stock stays there, for replacements), so losses and replacements don't pile up targets.
        public static void DropAircraftStores(CampaignState state, IUnitCatalog catalog, AircraftSpec aircraft, int count, string baseId)
        {
            if (count <= 0 || baseId == null || !state.Targets.TryGetValue(baseId, out BaseStock target))
                return;
            var stores = new BaseStock();
            AddAircraftStores(stores, catalog, aircraft, count);
            foreach (var supply in stores.Ammo)
                target.Add(supply.Key, -Math.Min(supply.Value, target.AmmoOf(supply.Key)));
            target.JetFuelT = Math.Max(0, target.JetFuelT - stores.JetFuelT);
        }

        // A base's target, made if it has none yet.
        public static BaseStock TargetFor(CampaignState state, string baseId) =>
            state.Targets.TryGetValue(baseId, out BaseStock target) ? target : state.Targets[baseId] = new BaseStock { BaseId = baseId };

        // A ship's full load: its loadout's (the class default unless it was built with another). ((Custom weapons, CS-rules R7) With a fit stored, her
        // fit's rounds plus her loadout's standard guns and countermeasures (Fits.FullLoad); without one, the spec's own dictionary as before.)
        public static Dictionary<string, int> FullLoad(ShipSpec spec, Hull ship) => ship.Fit == null ? spec.AmmoFor(ship.Loadout) : Fits.FullLoad(spec, ship.Loadout, ship.Fit);

        public static void Fill(Hull ship, ShipSpec spec)
        {
            ship.Fuel = 1;
            ship.Ammo.Clear();
            foreach (var entry in FullLoad(spec, ship))
                ship.Ammo[entry.Key] = entry.Value;
        }

        // Weapons (by their own key) `loads` times into a stock, by class.
        private static void AddLoad(BaseStock stock, IUnitCatalog catalog, IEnumerable<KeyValuePair<string, int>> load, int loads, bool aircraft = false)
        {
            foreach (var supply in SupplyClasses.ByClass(catalog, load, aircraft))
                stock.Add(supply.Key, supply.Value * loads);
        }

        private static DateTime Hour(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);

        // --- Readiness --------------------------------------------------------------------------------

        // How armed a ship is: the mean share left of each of its weapons (missiles, torpedoes and the like; gun
        // ammunition only for ships that have nothing else), so thousands of shells don't hide the missiles.
        public double AmmoLevel(Hull ship)
        {
            ShipSpec spec = _catalog.Ship(ship.UnitIni);
            // ((Custom weapons) Asked once: a ship with a fit makes it anew.)
            Dictionary<string, int> full = FullLoad(spec, ship);
            List<KeyValuePair<string, int>> weapons = full.Where(e => e.Value > 0 && !IsGun(e.Key)).ToList();
            if (weapons.Count == 0)
                weapons = full.Where(e => e.Value > 0).ToList();
            return weapons.Count == 0 ? 1 : weapons.Average(e => Math.Min(1.0, (double)Aboard(ship, e.Key) / e.Value));
        }

        private bool IsGun(string ammo) => _catalog.AmmoCategory(ammo) == AmmoCategory.Gun;

        // Hours until a task force in port is refuelled and rearmed at the supply rates (stocks allowing).
        // ((1.0.3, B7) `flowing`: only what its port has some of (the fuel and the classes WaitingFor doesn't name).
        public double HoursToSupply(TaskForce taskForce, bool flowing = false)
        {
            double hours = 0;
            BaseStock stock = flowing && !taskForce.AtSea ? _state.StockOf(taskForce.PortId) : null;
            bool Flows(string ammo) => stock == null || SupplyClasses.KeyFor(_catalog, ammo) is not string supply || stock.AmmoOf(supply) > 0;
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = _catalog.Ship(ship.UnitIni);
                double fuel = spec.Nuclear || spec.FuelT <= 0 || stock != null && stock.ShipFuelT <= 0 ? 0 : (1 - ship.Fuel) * RefuelHours;
                Dictionary<string, int> full = FullLoad(spec, ship);
                int heavy = full.Where(e => !IsGun(e.Key) && Flows(e.Key)).Sum(e => Math.Max(0, e.Value - Aboard(ship, e.Key)));
                int gun = full.Where(e => IsGun(e.Key) && Flows(e.Key)).Select(e => Math.Max(0, e.Value - Aboard(ship, e.Key))).DefaultIfEmpty(0).Max();
                hours = Math.Max(hours, Math.Max(fuel, Math.Max(Math.Ceiling(heavy / (double)HeavyRoundsPerHour), Math.Ceiling(gun / (double)GunRoundsPerHour))));
                // (0.22) A carrier's magazine for its aircraft (CarrierWings).
                hours = Math.Max(hours, CarrierWings.HoursToRefill(_catalog, spec, ship, taskForce.AtSea ? null : _state.StockOf(taskForce.PortId)));
            }
            if (hours > 0 && !taskForce.AtSea)
                hours += Math.Max(0, BerthHours - (_state.Now - taskForce.InPortSince).TotalHours);
            return hours;
        }

        // ((1.0.3, B7: the resupply timer showed 4 h for every fleet, and stayed there) What a group in a port of its side
        // still lacks and the port holds none of, as the panels name it ("fuel, anti-ship missiles"); null: nothing (at sea, full, or the port
        // has some of all it lacks). Its supply timer can't run down on those, so the readouts say it waits for stock instead of the hours.
        // A carrier's aircraft magazine aside (CarrierWings.HoursToRefill already reads the stock).
        public string WaitingFor(TaskForce taskForce)
        {
            if (taskForce == null || taskForce.AtSea || taskForce.PortId == null || _state.OwnerOf(taskForce.PortId) != taskForce.SideId)
                return null;
            BaseStock stock = _state.StockOf(taskForce.PortId);
            if (stock == null)
                return null;
            var none = new List<string>();
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = _catalog.Ship(ship.UnitIni);
                if (spec == null)
                    continue;
                if (!spec.Nuclear && spec.FuelT > 0 && ship.Fuel < 1 - 1e-9 && stock.ShipFuelT <= 0 && !none.Contains("fuel"))
                    none.Add("fuel");
                foreach (KeyValuePair<string, int> entry in FullLoad(spec, ship))
                {
                    if (entry.Value - Aboard(ship, entry.Key) <= 0)
                        continue;
                    string supply = SupplyClasses.KeyFor(_catalog, entry.Key);
                    string name = supply == null ? null : SupplyClasses.Lower(SupplyClasses.OfKey(supply));
                    if (name != null && stock.AmmoOf(supply) <= 0 && !none.Contains(name))
                        none.Add(name);
                }
            }
            return none.Count == 0 ? null : string.Join(", ", none);
        }

        // ((1.0.3, B7) What a group's supply readouts say (DETAILS' Supplies and In port lines, the base's group card): "ready", "supplying,
        // about 6 h more", or what it waits for: "waiting for stock (no fuel)"; with the hours of what still flows when
        // something does: "supplying, about 3 h more; waiting for stock (no anti-ship missiles)".)
        public string SupplyState(TaskForce taskForce)
        {
            double hours = HoursToSupply(taskForce);
            if (hours <= 0)
                return "ready";
            string waiting = WaitingFor(taskForce);
            if (waiting == null)
                return $"supplying, about {Math.Ceiling(hours):0} h more";
            double flowing = HoursToSupply(taskForce, flowing: true);
            return flowing > 0 ? $"supplying, about {Math.Ceiling(flowing):0} h more; waiting for stock (no {waiting})" : $"waiting for stock (no {waiting})";
        }

        public static int Aboard(Hull ship, string ammo) => ship.Ammo.TryGetValue(ammo, out int n) ? n : 0;

        // (0.23, players: a Coontz came into a battle with the game's 8 Harpoons, the campaign counting 2 when another mod shipped
        // its own weapons.ini) What a ship brings into a battle (`carried`, by ammunition, as the battle counts it) beyond its
        // campaign stock: each ammunition it has more of than aboard (none kept: 0), countermeasures aside (never in stock). Only
        // the stock is charged for what it fires (Battles.ApplyLosses), so the rest would be free: logged (Game/Battle/BattleSession).
        public static List<(string Ammo, int Carried, int Stock)> CarriedBeyondStock(IUnitCatalog catalog, Hull ship, IReadOnlyDictionary<string, int> carried) =>
            carried.Where(e => e.Value > Aboard(ship, e.Key) && catalog.AmmoCategory(e.Key) != AmmoCategory.Countermeasure)
                .OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => (e.Key, e.Value, Aboard(ship, e.Key))).ToList();

        public bool IsFull(Hull ship) => IsFull(ship, null, inPort: true);

        // (0.22: a port without a carrier's magazine classes was promised to fill it) A carrier's magazine
        // counts as full where it can't be refilled: from `from` (a replenishment ship's load) when given, else (`inPort`) from
        // the stock of the port its group is in; at sea with neither, as it is.
        // ((Audit M04) Plain loops: a patrol waiting in port looks at it for each ship every step (AiTask.ReadyToSail); its lambdas
        // over `ship` cost every call a closure.)
        public bool IsFull(Hull ship, BaseStock from, bool inPort = false)
        {
            ShipSpec spec = _catalog.Ship(ship.UnitIni);
            if (!(spec.Nuclear || spec.FuelT <= 0 || ship.Fuel >= 0.999))
                return false;
            foreach (KeyValuePair<string, int> e in FullLoad(spec, ship))
                if (Aboard(ship, e.Key) < e.Value)
                    return false;
            if (CarrierWings.MagazineFull(spec, ship))
                return true;
            if (from == null && inPort)
                foreach (TaskForce group in _state.TaskForces)
                    if (group.Ships.Contains(ship))
                    {
                        if (!group.AtSea)
                            from = _state.StockOf(group.PortId);
                        break;
                    }
            return from != null && !CarrierWings.CanRefillFrom(_catalog, spec, ship, from);
        }

        // ((M04) A plain loop: NeedsPort's first look.)
        public static double FuelLevel(TaskForce taskForce)
        {
            if (taskForce.Ships.Count == 0)
                return 1;
            double least = double.MaxValue;
            foreach (Hull s in taskForce.Ships)
                least = Math.Min(least, s.Fuel);
            return least;
        }

        // How full a stock is against what it should hold (`target`): the mean share of each weapon class and fuel the target
        // has, each at most 1; 1 when it should hold nothing. (The Logistics panel's level; 0.22, a base's coastal batteries,
        // Invasions.Batteries.)
        public static double Level(BaseStock stock, BaseStock target)
        {
            var shares = target.Ammo.Where(e => e.Value > 0).Select(e => Math.Min(1.0, (double)stock.AmmoOf(e.Key) / e.Value)).ToList();
            if (target.ShipFuelT > 0)
                shares.Add(Math.Min(1, stock.ShipFuelT / target.ShipFuelT));
            if (target.JetFuelT > 0)
                shares.Add(Math.Min(1, stock.JetFuelT / target.JetFuelT));
            return shares.Count == 0 ? 1 : shares.Average();
        }

        public static bool OutOfFuel(TaskForce taskForce) => taskForce.Ships.Any(s => s.Fuel <= 0);

        // The pace of the slowest ship (Ahead Standard, slower when damaged: DamagedSpeed), a convoy's never above
        // Supply.ConvoyKnots, or limping when a ship is out of fuel.
        // ((1.0.1 rq-speed) At its telegraph step (TaskForce.Telegraph, Standard unless the player set another): StepKnots.)
        public static double SpeedOf(TaskForce taskForce, IUnitCatalog catalog)
        {
            if (taskForce.Ships.Count == 0)
                return 0;
            double speed = StepKnots(taskForce, catalog, taskForce.Convoy != null ? SpeedStep.Standard : taskForce.Telegraph);
            if (taskForce.Convoy != null)
                speed = Math.Min(speed, Supply.ConvoyKnots);
            return OutOfFuel(taskForce) ? Math.Min(speed, LimpKnots) : speed;
        }

        // ((1.0.1 rq-speed) Its slowest ship's knots at a telegraph step (the game's table for that step, ITelegraphSteps;
        // Ahead Standard where the catalog has no steps), slower when damaged; and that ship, the one that sets the pace (DETAILS' switch).
        public static double StepKnots(TaskForce taskForce, IUnitCatalog catalog, SpeedStep step) => Pacer(taskForce, catalog, step).Knots;

        public static (Hull Ship, double Knots) Pacer(TaskForce taskForce, IUnitCatalog catalog, SpeedStep step)
        {
            Hull slowest = null;
            double least = 0;
            foreach (Hull ship in taskForce.Ships)
            {
                double knots = (step != SpeedStep.Standard && catalog is ITelegraphSteps steps ? steps.ShipStepKnots(ship.UnitIni, step) : catalog.ShipSpeedKnots(ship.UnitIni))
                               * DamagedSpeed(ship.Damage);
                if (slowest == null || knots < least)
                    (slowest, least) = (ship, knots);
            }
            return (slowest, least);
        }

        // ((1.0.1 rq-speed: Full burns 1.8x and Flank 3x fuel per mile, Half and Standard unchanged) The fuel a mile at its step.
        // ((1.0.1: no Flank speed on the campaign map, Ahead Full costs 3x the fuel) Full 3x, no Flank on the map.)
        public const double FullBurn = 3;
        public static double BurnFactor(TaskForce taskForce) =>
            taskForce.Convoy != null ? 1 : taskForce.Telegraph == SpeedStep.Full ? FullBurn : 1;

        // ((1.0.1 rq-speed) Whether the player sets its step: a group of his command (Career.Commands) on Direct control, not a convoy.)
        public static bool PlayerSetsSpeed(CampaignState state, TaskForce taskForce) =>
            taskForce.Convoy == null && !taskForce.HiddenSub && Career.Commands(state, taskForce)
            && !(state.Command?.NodeOf(taskForce.Id) is CommandNode node && state.Command.Automatic(node));

        // ((1.0.1 rq-speed: the step is the player's alone; the AI's groups sail as before) Each step: a group with a step other than Standard
        // that the player no longer runs (handed to a commander, out of his command after a promotion) sails at Standard again. One enum
        // compare a group; the rest only for one with a step.
        public void KeepSpeedSteps()
        {
            foreach (TaskForce taskForce in _state.TaskForces)
                if (taskForce.Telegraph != SpeedStep.Standard && !PlayerSetsSpeed(_state, taskForce))
                {
                    taskForce.Telegraph = SpeedStep.Standard;
                    taskForce.SpeedKnots = SpeedOf(taskForce);
                }
        }

        // --- Damage and repairs (0.17) ----------------------------------------------------------------
        // A ship hit but afloat keeps its damage (Hull.Damage, the share of what it could take) from battle to battle: it
        // sails slower (half its speed at the worst) and starts its next battle damaged (Battles, AutoResolve). In a
        // friendly port, once berthed, it is repaired RepairPerDayNavalBase a day at a naval base (a dockyard), else
        // RepairPerDayPort.
        public const double RepairPerDayNavalBase = 0.2, RepairPerDayPort = 0.07;
        // The AI's convoys mend this much faster (0.19: its convoys made good faster, to make it harder).
        public const double AiConvoyRepair = 2;

        public static double DamagedSpeed(double damage) => 1 - 0.5 * Math.Max(0, Math.Min(1, damage));

        private void Repair(TaskForce taskForce)
        {
            // ((Rework G7) Its dry dock struck: repairs here stop, Sim/LandSites.)
            if (LandSites.RepairsStoppedUntil(_state, taskForce.PortId) != null)
                return;
            double perHour = (_state.Base(taskForce.PortId).kind == BaseKind.NavalBase ? RepairPerDayNavalBase : RepairPerDayPort) / 24
                             * (taskForce.Convoy != null && !_state.IsPlayerSide(taskForce.SideId) ? AiConvoyRepair : 1);
            List<Hull> damaged = taskForce.Ships.Where(s => s.Damage > 0).ToList();
            if (damaged.Count == 0)
                return;
            foreach (Hull ship in damaged)
            {
                ship.Damage = Math.Max(0, ship.Damage - perHour);
                if (ship.Damage <= 0)
                    _state.Tell(taskForce.SideId, $"{ship.Name} repaired at {_state.Base(taskForce.PortId).name}.", MessageKind.Fleet, MessageLevel.Routine, taskForce.Position, taskForce.Id);
            }
            // Faster as it is repaired, hour by hour.
            taskForce.SpeedKnots = SpeedOf(taskForce);
        }

        // Hours until the most damaged ship of a task force is repaired where it is (in port; none at sea).
        public double HoursToRepair(TaskForce taskForce)
        {
            // ((Audit M04) A plain loop: AiTask.ReadyToSail's, every step for a patrol waiting in port.)
            double worst = 0;
            foreach (Hull s in taskForce.Ships)
                worst = Math.Max(worst, s.Damage);
            if (worst <= 0 || taskForce.AtSea)
                return 0;
            double perDay = _state.Base(taskForce.PortId).kind == BaseKind.NavalBase ? RepairPerDayNavalBase : RepairPerDayPort;
            // ((Rework G7) And the time its dry dock is out.)
            double stopped = LandSites.RepairsStoppedUntil(_state, taskForce.PortId) is DateTime until ? (until - _state.Now).TotalHours : 0;
            return worst / perDay * 24 + stopped + Math.Max(0, BerthHours - (_state.Now - taskForce.InPortSince).TotalHours);
        }

        private double SpeedOf(TaskForce taskForce) => SpeedOf(taskForce, _catalog);

        // --- At sea -----------------------------------------------------------------------------------

        // Convoys carry their own fuel for the trip (Supply). (0.22: +50 % endurance on invasion and
        // escort tasks for the AI, an abstract underway replenishment) The AI's groups on an invasion (the landing group, its
        // escorts with it) or escorting a convoy burn UnderwayShare of it; (rework B2) a capital group covering a landing too
        // (AI.CoverLandingTask: it sailed inside the landing group before, with the same share).
        public const double UnderwayShare = 2.0 / 3;

        public void Burn(TaskForce taskForce, double movedNm)
        {
            if (movedNm <= 0 || taskForce.Convoy != null)
                return;
            if (_state.AiSides.TryGetValue(taskForce.SideId, out AI.SideAiState ai) && ai.TaskOf(taskForce.Id) is AI.InvasionTask or AI.EscortTask or AI.CoverLandingTask)
                movedNm *= UnderwayShare;
            // ((1.0.1 rq-speed) Full burns more a mile.)
            movedNm *= BurnFactor(taskForce);
            bool wasOut = OutOfFuel(taskForce);
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = _catalog.Ship(ship.UnitIni);
                if (!spec.Nuclear && spec.EnduranceNm > 0)
                    ship.Fuel = Math.Max(0, ship.Fuel - movedNm / spec.EnduranceNm);
            }
            double lowest = FuelLevel(taskForce);
            // ((Audit L36) In Career, a group of ours outside the player's post: routine lines, no stop (it reports to its own superiors, M1a).)
            // (Asked only when a line is told: Burn runs every step for every group.)
            bool His() => !_state.IsPlayerSide(taskForce.SideId) || Career.Commands(_state, taskForce);
            foreach (double level in FuelWarnings)
            {
                if (lowest <= level && taskForce.FuelWarned > level)
                {
                    bool his = His();
                    taskForce.FuelWarned = level;
                    Hull ship = taskForce.Ships.OrderBy(s => s.Fuel).First();
                    // ((Rework E2) At 25 % and below, the fast-forward's "low on fuel" stop.)
                    SideMessage told = _state.Tell(taskForce.SideId, $"{taskForce.Name}: fuel down to {level:P0} ({ship.Name}).", MessageKind.Fleet, level > 0.3 || !his ? MessageLevel.Routine : MessageLevel.Notice, taskForce.Position, taskForce.Id);
                    if (level <= 0.3 && his)
                        told.Stops(FastForwardStop.LowFuel);
                }
            }
            if (!wasOut && OutOfFuel(taskForce))
            {
                taskForce.SpeedKnots = SpeedOf(taskForce);
                bool his = His();
                SideMessage told = _state.Tell(taskForce.SideId, $"{taskForce.Name} is out of fuel: limping at {LimpKnots:0} kn.", MessageKind.Fleet, his ? MessageLevel.Notice : MessageLevel.Routine, taskForce.Position, taskForce.Id);
                // (Its own stop, always on: not the "groups idle or low" switch's low fuel.)
                if (his)
                    told.Stops(FastForwardStop.OutOfFuel);
            }
        }

        // --- In port ----------------------------------------------------------------------------------

        // Every whole hour, each task force berthed in a friendly port takes its hour's share of fuel and weapons, and of
        // repairs (a convoy's ships too, while it unloads).
        // (0.22) And replenishment ships (Sim/Replenishment): loading in port, and giving another group of ours at sea what it
        // lacks (ReplenishAtSea).
        public void Update()
        {
            while (Hour(_state.Now) > _state.ReplenishedThrough)
            {
                _state.ReplenishedThrough = _state.ReplenishedThrough.AddHours(1);
                List<TaskForce> berthed = _state.TaskForces.Where(t => !t.AtSea && _state.OwnerOf(t.PortId) == t.SideId
                                                                       && (_state.ReplenishedThrough - t.InPortSince).TotalHours >= BerthHours).ToList();
                Dictionary<TaskForce, Allowance> shares = Shares(berthed);
                // ((1.0.3, B7: a carrier group listed first took the next group's share for its wing) Every group's ships
                // first, each within its share of a short port; then, from what is left, the carriers' aircraft magazines and the replenishment
                // ships' loads (as before when the port has plenty).
                var shortOf = new Dictionary<TaskForce, List<string>>();
                foreach (TaskForce taskForce in berthed.Where(t => t.Convoy == null))
                    shortOf[taskForce] = ReplenishShips(taskForce, shares.TryGetValue(taskForce, out Allowance share) ? share : null);
                foreach (TaskForce taskForce in berthed)
                {
                    if (taskForce.Convoy == null)
                    {
                        if (shortOf[taskForce] is List<string> lacked)
                            ReplenishRest(taskForce, lacked);
                        LoadReplenishment(taskForce);
                    }
                    Repair(taskForce);
                }
                // (Ships in refit in port, an hour nearer done: Sim/Refits.)
                Refits.Hour(_state, _catalog);
                foreach (TaskForce taskForce in _state.TaskForces.Where(t => t.AtSea && t.Mission?.Kind == MissionKind.Replenish).ToList())
                    ReplenishAtSea(taskForce);
                LoadTankers();
            }
        }

        // (0.22 R5: the KC-10 works the same way as the supply ships) Tankers on the ground: an hour's loading from
        // their field's jet fuel (Sim/Tankers.Load), each told once full; one that can't load what it lacks, the field at its
        // reserve, told once (a notice; again if the field or why changes, Airframe.TankerWaitTold), as the replenishment ships are.
        private void LoadTankers()
        {
            if (_state.Definition.tankers == null || _state.Definition.tankers.Count == 0)
                return;
            foreach (var (squadron, airframe) in Tankers.Load(_state))
            {
                airframe.TankerWaitTold = null;
                if (_state.IsPlayerSide(squadron.SideId))
                    _state.Tell(squadron.SideId, $"{_catalog.DisplayName(airframe.UnitIni)} of {squadron.Name} loaded at {_state.Base(squadron.BaseId).name}: "
                                                 + $"{Tankers.Describe(airframe.TankerFuelT, Tankers.Capacity(_state.Definition, airframe.UnitIni))}.",
                        MessageKind.Air, MessageLevel.Routine, _state.Position(_state.Base(squadron.BaseId)));
            }
            foreach (Squadron squadron in _state.Squadrons.Where(s => _state.IsPlayerSide(s.SideId)))
                foreach (Airframe airframe in squadron.Airframes.Where(a => Tankers.IsTanker(_state.Definition, a.UnitIni)))
                {
                    string why = Tankers.Waiting(_state, squadron, airframe);
                    // (Told once a stay: cleared once it is full, or as it takes off, Tankers.TakeUp.)
                    string told = $"{squadron.BaseId}|reserve";
                    if (why == null || told == airframe.TankerWaitTold)
                        continue;
                    airframe.TankerWaitTold = told;
                    BaseDefinition field = _state.Base(squadron.BaseId);
                    _state.Tell(squadron.SideId, $"{_catalog.DisplayName(airframe.UnitIni)} of {squadron.Name} can't load at {field.name}: {why}. "
                                                 + "It loads once supply brings the field above half.",
                        MessageKind.Supply, MessageLevel.Notice, _state.Position(field));
                }
        }

        // A group's replenishment ships' hour of loading in port (Replenishment.Load), each told once it is done.
        private void LoadReplenishment(TaskForce taskForce)
        {
            if (!taskForce.Ships.Any(s => Sim.Replenishment.Carrier(_state.Definition, s.UnitIni)))
                return;
            var (_, done) = Sim.Replenishment.Load(_state, taskForce);
            foreach (Hull ship in done)
                _state.Tell(taskForce.SideId, $"{ship.Name} loaded at {_state.Base(taskForce.PortId).name}: "
                                              + $"{Sim.Replenishment.Describe(ship.Cargo, Sim.Replenishment.Capacity(_state.Definition, ship.UnitIni))}.",
                    MessageKind.Supply, MessageLevel.Routine, taskForce.Position, taskForce.Id);
            // (0.22 R4: a warning when the supply ships won't take from the port) One that can't load what it lacks, the
            // port at its reserve: its player told once a visit (a notice; again if why changes, or after it sails and comes back).
            if (!_state.IsPlayerSide(taskForce.SideId))
                return;
            foreach (Hull ship in Sim.Replenishment.ShipsOf(_state.Definition, taskForce))
            {
                string why = Sim.Replenishment.Waiting(_state, taskForce, ship);
                string told = why == null ? null : $"{taskForce.PortId}|{(why.Contains("fuel") ? "fuel" : "")}|{(why.Contains("weapons") ? "weapons" : "")}";
                if (told == null || told == ship.CargoWaitTold)
                    continue;
                ship.CargoWaitTold = told;
                BaseDefinition port = _state.Base(taskForce.PortId);
                _state.Tell(taskForce.SideId, $"{ship.Name} can't load at {port.name}: {why}. "
                                              + (_state.IsDepot(port) ? "It loads once production and the sea lanes bring it above half." : "It loads once its sea lane brings it above half, or at a depot."),
                    MessageKind.Supply, MessageLevel.Notice, taskForce.Position, taskForce.Id);
            }
        }

        // (0.22: replenishment ships give to fleets at sea, like merge/follow) A group on a Replenish mission, alongside the
        // other (within Missions.MeetNm): an hour of what its ships lack, from its replenishment ships' loads in turn, as a port
        // gives it (SupplyShips). Done when they are full or the loads gave nothing more: the mission is over, told; it holds there.
        private void ReplenishAtSea(TaskForce taskForce)
        {
            TaskForce other = _state.Mover(taskForce.Mission.TargetId) as TaskForce;
            if (other == null || !other.AtSea || !_state.TaskForces.Contains(other)
                || Geo.GeoPoint.DistanceNm(taskForce.Position, other.Position) > Missions.MeetNm)
                return;
            List<Hull> tenders = Sim.Replenishment.ShipsOf(_state.Definition, taskForce).Where(s => s.Cargo != null && !s.Cargo.IsEmpty).ToList();
            bool gave = false;
            var shortOf = new List<string>();
            if (!other.Ships.All(IsFull))
                foreach (Hull tender in tenders)
                {
                    string before = Signature(tender.Cargo);
                    SupplyShips(other, tender.Cargo, shortOf);
                    gave |= Signature(tender.Cargo) != before;
                    if (other.Ships.All(IsFull))
                        break;
                }
            if (gave && !other.Ships.All(IsFull))
                return;
            string why = other.Ships.All(IsFull) ? $"{other.Name} is refuelled and rearmed" : $"nothing more {other.Name} needs aboard";
            string left = string.Join("; ", Sim.Replenishment.ShipsOf(_state.Definition, taskForce)
                .Select(s => $"{s.Name}: {Sim.Replenishment.Describe(s.Cargo, Sim.Replenishment.Capacity(_state.Definition, s.UnitIni))}"));
            // ((Rework F1) Its order done: under the player's direct control, the "needs orders" stop; run by its commander, routine.)
            SideMessage done = _state.Tell(taskForce.SideId, $"{taskForce.Name} has replenished {other.Name} ({why}); holding. Left aboard: {left}.",
                MessageKind.Fleet, _state.Command?.Automatic(taskForce.Id) == true ? MessageLevel.Routine : MessageLevel.Notice, taskForce.Position, taskForce.Id);
            if (CommandTree.DirectlyCommanded(_state, taskForce))
                done.Stops(FastForwardStop.CommanderNeedsOrders);
            taskForce.Mission = null;
            taskForce.Route.Clear();
            taskForce.DestinationPortId = null;
        }

        private static string Signature(BaseStock stock) =>
            $"{stock.ShipFuelT:0.##}|{string.Join(",", stock.Ammo.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}:{e.Value}"))}";

        // ((1.0.3, B7; players: a second group in a short port stayed at 0 % while the first took all) A group's share of its port's stock for
        // the hour, where the port can't give every group there all it would take: fuel (t) and rounds by supply class, null for what is not
        // short (taken freely, as before).
        internal sealed class Allowance
        {
            public double? FuelT;
            public readonly Dictionary<string, int> Ammo = new Dictionary<string, int>();
        }

        // The most a group could take in an hour of each thing from a port with plenty (SupplyShips' rates): fuel (t) and rounds by supply class.
        // ((B7) Each class as if it were the only one short: a ship's HeavyRoundsPerHour go to her other classes when one
        // runs out, so her want of a class is her shortfall of it up to the whole hour's heavy rounds, not what is left of them after the biggest
        // shortfall.) Its carriers' aircraft magazines and replenishment ships aside: they draw after every group's ships (Update).
        private (double FuelT, Dictionary<string, int> Ammo) HourWant(TaskForce taskForce)
        {
            double fuel = 0;
            var ammo = new Dictionary<string, int>();
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = _catalog.Ship(ship.UnitIni);
                if (spec == null)
                    continue;
                if (!spec.Nuclear && spec.FuelT > 0 && ship.Fuel < 1)
                    fuel += Math.Min((1 - ship.Fuel) * spec.FuelT, spec.FuelT / RefuelHours);
                var heavy = new Dictionary<string, int>();
                foreach (var entry in FullLoad(spec, ship))
                {
                    int missing = entry.Value - Aboard(ship, entry.Key);
                    string supply = SupplyClasses.KeyFor(_catalog, entry.Key);
                    if (missing <= 0 || supply == null)
                        continue;
                    if (IsGun(entry.Key))
                        ammo[supply] = (ammo.TryGetValue(supply, out int n) ? n : 0) + Math.Min(missing, GunRoundsPerHour);
                    else
                        heavy[supply] = (heavy.TryGetValue(supply, out int h) ? h : 0) + missing;
                }
                foreach (var e in heavy)
                    ammo[e.Key] = (ammo.TryGetValue(e.Key, out int n) ? n : 0) + Math.Min(e.Value, HeavyRoundsPerHour);
            }
            return (fuel, ammo);
        }

        // ((1.0.3, B7: a short stock shared pro rata between the groups in port, not first come takes all) The groups berthed in one
        // port that need supply this hour, two or more: of each thing the port holds less of than they would take together, each group's share
        // in proportion to what it would take (rounded down, the rounds left over one each to those with most still wanted). One group in a port,
        // or a port with plenty: none (no Allowance), as before.
        private Dictionary<TaskForce, Allowance> Shares(List<TaskForce> berthed)
        {
            var shares = new Dictionary<TaskForce, Allowance>();
            foreach (IGrouping<string, TaskForce> port in berthed.Where(t => t.Convoy == null && !t.Ships.All(IsFull)).GroupBy(t => t.PortId))
            {
                List<TaskForce> groups = port.ToList();
                if (groups.Count < 2 || !(_state.StockOf(port.Key) is BaseStock stock))
                    continue;
                var wants = groups.ToDictionary(g => g, HourWant);
                double fuelWanted = wants.Values.Sum(w => w.FuelT);
                if (fuelWanted > stock.ShipFuelT + 1e-9)
                    foreach (TaskForce g in groups)
                        Of(g).FuelT = Math.Max(0, stock.ShipFuelT) * wants[g].FuelT / fuelWanted;
                foreach (string supply in wants.Values.SelectMany(w => w.Ammo.Keys).Distinct().ToList())
                {
                    int Want(TaskForce g) => wants[g].Ammo.TryGetValue(supply, out int n) ? n : 0;
                    int wanted = groups.Sum(Want), have = Math.Max(0, stock.AmmoOf(supply));
                    if (wanted <= have)
                        continue;
                    int given = 0;
                    foreach (TaskForce g in groups)
                    {
                        int share = (int)Math.Floor((double)have * Want(g) / wanted);
                        Of(g).Ammo[supply] = share;
                        given += share;
                    }
                    foreach (TaskForce g in groups.OrderByDescending(g => Want(g) - Of(g).Ammo[supply]).ThenBy(g => g.Id))
                    {
                        if (given >= have)
                            break;
                        if (Want(g) <= Of(g).Ammo[supply])
                            continue;
                        Of(g).Ammo[supply]++;
                        given++;
                    }
                }
            }
            return shares;

            Allowance Of(TaskForce g) => shares.TryGetValue(g, out Allowance a) ? a : shares[g] = new Allowance();
        }

        // A group's ships' hour from its port, within its share (null: as much as there is); what the port was short of, null when the group
        // was full already (nothing to do: ReplenishRest skips it).
        private List<string> ReplenishShips(TaskForce taskForce, Allowance share)
        {
            if (taskForce.Ships.All(IsFull))
                return null;
            var shortOf = new List<string>();
            SupplyShips(taskForce, _state.StockOf(taskForce.PortId), shortOf, share, wings: false);
            return shortOf;
        }

        // ((1.0.3, B7) Then, after every group's ships: its carriers' aircraft magazines from what the port has left
        // (CarrierWings.Refill), and its player told what the port lacked or that it is done.
        private void ReplenishRest(TaskForce taskForce, List<string> shortOf)
        {
            BaseStock stock = _state.StockOf(taskForce.PortId);
            foreach (Hull ship in taskForce.Ships)
                foreach (string supply in CarrierWings.Refill(_catalog, _catalog.Ship(ship.UnitIni), ship, stock))
                    shortOf.Add(SupplyClasses.Lower(SupplyClasses.OfKey(supply)));

            string port = _state.Base(taskForce.PortId).name;
            List<string> news = shortOf.Distinct().Where(s => taskForce.ShortagesReported.Add(s)).ToList();
            if (news.Count > 0)
                _state.Tell(taskForce.SideId, $"{port} can't fully supply {taskForce.Name}: no {string.Join(", ", news.Take(4))}{(news.Count > 4 ? $" and {news.Count - 4} more" : "")} in stock.", MessageKind.Supply, MessageLevel.Notice, taskForce.Position, taskForce.Id);
            if (taskForce.Ships.All(IsFull))
                _state.Tell(taskForce.SideId, $"{taskForce.Name} refuelled and rearmed at {port}.", MessageKind.Fleet, MessageLevel.Routine, taskForce.Position, taskForce.Id);
        }

        // An hour's fuel and weapons for a group's ships from `stock` (a port's, or a replenishment ship's load at sea, 0.22): fuel
        // in RefuelHours from dry, HeavyRoundsPerHour missiles, torpedoes and the like a ship, GunRoundsPerHour of each gun
        // ammunition, and (0.22) a carrier's magazine for its aircraft (CarrierWings.Refill); what the stock was short of into
        // `shortOf` (as the panels name it).
        // ((1.0.3, B7) `share`: the group's share of a short port's stock this hour (Shares), null: as much as there is; `wings` false: the
        // carriers' aircraft magazines left for later (in port: ReplenishRest, after every group's ships).)
        private void SupplyShips(TaskForce taskForce, BaseStock stock, List<string> shortOf, Allowance share = null, bool wings = true)
        {
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = _catalog.Ship(ship.UnitIni);
                if (!spec.Nuclear && spec.FuelT > 0 && ship.Fuel < 1)
                {
                    double take = Math.Min(Math.Min((1 - ship.Fuel) * spec.FuelT, spec.FuelT / RefuelHours), stock.ShipFuelT);
                    if (share?.FuelT is double allowed)
                    {
                        take = Math.Max(0, Math.Min(take, allowed));
                        share.FuelT = allowed - take;
                    }
                    ship.Fuel = Math.Min(1, ship.Fuel + take / spec.FuelT);
                    stock.ShipFuelT -= take;
                    if (stock.ShipFuelT <= 0 && take <= 0)
                        shortOf.Add("fuel");
                }
                else if (spec.FuelT <= 0)
                {
                    ship.Fuel = 1;
                }
                // Missiles, torpedoes and the like a few an hour (the biggest shortfall first); shells by the
                // thousand; each from the stock of its class (a weapon of no class, a pod, needs none).
                int heavy = HeavyRoundsPerHour;
                foreach (var entry in FullLoad(spec, ship).OrderByDescending(e => e.Value - Aboard(ship, e.Key)))
                {
                    int missing = entry.Value - Aboard(ship, entry.Key);
                    if (missing <= 0)
                        continue;
                    bool gun = IsGun(entry.Key);
                    string supply = SupplyClasses.KeyFor(_catalog, entry.Key);
                    int inStock = supply == null ? int.MaxValue : stock.AmmoOf(supply);
                    // ((1.0.3, B7) Its share of a short class, Shares.)
                    int allowed = supply != null && share != null && share.Ammo.TryGetValue(supply, out int left) ? left : int.MaxValue;
                    int take = Math.Min(Math.Min(Math.Min(missing, gun ? GunRoundsPerHour : heavy), inStock), allowed);
                    if (inStock <= 0)
                        shortOf.Add(SupplyClasses.Lower(SupplyClasses.OfKey(supply)));
                    if (take <= 0)
                        continue;
                    ship.Ammo[entry.Key] = Aboard(ship, entry.Key) + take;
                    if (allowed != int.MaxValue)
                        share.Ammo[supply] = allowed - take;
                    if (supply != null)
                        stock.Add(supply, -take);
                    if (!gun)
                        heavy -= take;
                }
                // (0.22: ordnance drawn from the carrier's magazine) Its aircraft's magazine refills from the same stock.
                if (wings)
                    foreach (string supply in CarrierWings.Refill(_catalog, spec, ship, stock))
                        shortOf.Add(SupplyClasses.Lower(SupplyClasses.OfKey(supply)));
            }

            taskForce.SpeedKnots = SpeedOf(taskForce);
            taskForce.FuelWarned = FuelLevel(taskForce);
        }

        // --- Aircraft ---------------------------------------------------------------------------------

        // What `count` aircraft need from their base to fly a loadout (by weapon: what the flight carries), and what the
        // base is short of (by supply class; null: none).
        public (Dictionary<string, int> Weapons, double FuelT, string Short) Needs(string baseId, LoadoutSpec loadout, int count) =>
            Needs(_state.StockOf(baseId), loadout, count);

        // The same against a given stock (a field's stock less what other sorties there already take).
        public (Dictionary<string, int> Weapons, double FuelT, string Short) Needs(BaseStock stock, LoadoutSpec loadout, int count)
        {
            var weapons = loadout.Weapons.ToDictionary(w => w.Key, w => w.Value * count);
            double fuel = count * loadout.FuelKg / 1000;
            var lacking = SupplyClasses.ByClass(_catalog, weapons, aircraft: true).Where(w => stock.AmmoOf(w.Key) < w.Value)
                .Select(w => $"{SupplyClasses.Lower(SupplyClasses.OfKey(w.Key))}: {stock.AmmoOf(w.Key)} of {w.Value}").ToList();
            if (stock.JetFuelT < fuel)
                lacking.Add($"aviation fuel: {stock.JetFuelT:N0} of {fuel:N0} t");
            return (weapons, fuel, lacking.Count == 0 ? null : string.Join(", ", lacking));
        }

        // How many of `wanted` aircraft the base can arm with a loadout.
        public int CanArm(string baseId, LoadoutSpec loadout, int wanted) => CanArm(_state.StockOf(baseId), _catalog, loadout, wanted);

        // Sorties from one field share its stock: each takes its weapons and fuel from a copy of it (Reserve) before the
        // next is counted (the deployment screen's rows, Battles.AddSortie).
        public static void Reserve(BaseStock stock, IUnitCatalog catalog, LoadoutSpec loadout, int count)
        {
            if (count <= 0)
                return;
            foreach (var supply in SupplyClasses.ByClass(catalog, loadout.Weapons, aircraft: true).Where(w => w.Value > 0))
                stock.Add(supply.Key, -Math.Min(stock.AmmoOf(supply.Key), supply.Value * count));
            stock.JetFuelT = Math.Max(0, stock.JetFuelT - count * loadout.FuelKg / 1000);
        }

        public static int CanArm(BaseStock stock, IUnitCatalog catalog, LoadoutSpec loadout, int wanted)
        {
            int n = wanted;
            foreach (var supply in SupplyClasses.ByClass(catalog, loadout.Weapons, aircraft: true).Where(w => w.Value > 0))
                n = Math.Min(n, stock.AmmoOf(supply.Key) / supply.Value);
            if (loadout.FuelKg > 0)
                n = Math.Min(n, (int)(stock.JetFuelT / (loadout.FuelKg / 1000)));
            return Math.Max(0, n);
        }

        // Weapons (by their own key) taken from a stock, or given back to it, by class. ((Item 13) An aircraft's: every caller here arms or
        // disarms aircraft Take always; Return when `aircraft`, its ship callers (refits, dated weapons) false.)
        public static void Take(BaseStock stock, IUnitCatalog catalog, IEnumerable<KeyValuePair<string, int>> weapons, double fuelT)
        {
            foreach (var supply in SupplyClasses.ByClass(catalog, weapons, aircraft: true))
                stock.Add(supply.Key, -supply.Value);
            stock.JetFuelT = Math.Max(0, stock.JetFuelT - fuelT);
        }

        public static void Return(BaseStock stock, IUnitCatalog catalog, IEnumerable<KeyValuePair<string, int>> weapons, double fuelT = 0, bool aircraft = false)
        {
            foreach (var supply in SupplyClasses.ByClass(catalog, weapons, aircraft))
                stock.Add(supply.Key, supply.Value);
            stock.JetFuelT += fuelT;
        }
    }
}
