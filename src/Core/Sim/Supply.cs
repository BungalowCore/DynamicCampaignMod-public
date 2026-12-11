using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Supply between bases, the same for both sides (the player's runs by itself too):
    // - depots (campaign.json "depot", while their own side holds them: CampaignState.IsDepot) make
    //   together DepotShare of their side's targets (every base's stock at the start, Logistics) each day, each its fixed
    //   share of it (0.22: each depot a fixed daily production, taking one cuts supply proportionally: campaign.json
    //   "production", a weight against its side's other depots, held or not: ProductionShare; before, those held shared the
    //   whole between them), and each keeps at most its own
    //   target plus DepotDays of that (half of it at the start, when each other base holds a random StartMin-StartMax
    //   of its own). ((Rework N2) 2 % of the targets a day; 4 % before.)
    // - ((Rework N2) No routine convoys any more: what a depot makes reaches its
    //   bases over the supply lanes, pulled by need and carried by its side's merchant tonnage (Sim/Lanes/LaneFlow). What a base lacks
    //   and has on its way (Holdings, Shortfall, WeaponShort: the airlifts' too, Airlift) and what a cargo weighs (TonsOf) stay here.)
    // - a convoy still at sea (a named convoy, for Admiralty orders and fronts later, N4; a test's or a cheat's: Sail) sails under its
    //   side's flag (campaign.json "convoys": the depot nation's merchants, a variant of that nation), in two columns a mile apart,
    //   with a frigate of the depot's EscortAheadNm ahead;
    // - a convoy is a task force like any other: it can be met, fought and sunk (but two convoys make no contact).
    //   A port unloads it on arrival, an island airfield (no port) once it is within ArrivedNm; what arrives is
    //   the cargo less the share of the merchants lost. Then it sails home to its depot, where it stands down into the merchant
    //   pool (SupplyFleet.Dock); a convoy turned away from the enemy (Battles.Avoid) sails on for its destination once clear;
    // - the player's convoys can be held where they are, sent on, or rerouted to another of their bases (Hold,
    //   Resume, Reroute: the Logistics panel), and escorted by a task force (Missions.Escort);
    // - airfields draw from their port each hour, AirfieldShare of their target of each weapon and fuel at most,
    //   while both are held by the same side.
    internal sealed partial class Supply
    {
        public const double DepotShare = 0.02, DepotDays = 10, StartMin = 0.3, StartMax = 0.6;
        public const double ConvoyKnots = 12, ArrivedNm = 20, AirfieldShare = 0.1;
        // ((N2) A merchant in its side's pool: LaneFlow.MerchantTonnageOf, 2 % of the side's need; set by CampaignSim. The
        // 10,000 t a merchant carried before is gone: nothing measures a convoy's cargo any more.)
        public Func<string, double> MerchantTonnage;

        // How low a base may run (a share of its target) before it counts as short (Shortfall, WeaponShort: the airlifts the AI flies
        // by itself, Airlift).
        public static double ShortShare(SupplyPriority priority) =>
            priority == SupplyPriority.High ? 0.9 : priority == SupplyPriority.Low ? 0.4 : 0.7;
        // Convoy formation: merchants in two columns ColumnNm apart, the escort EscortAheadNm ahead.
        public const double ColumnNm = 1, EscortAheadNm = 2;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Orders _orders;

        public Supply(CampaignState state, IUnitCatalog catalog, Orders orders)
        {
            _state = state;
            _catalog = catalog;
            _orders = orders;
        }

        public void Update()
        {
            // ((1.0.1 package 5, item 13: ammunition always available in the tutorial) The tutorial's stocks of his kept full.)
            TutorialStocks.Keep(_state);
            while (_state.Now.Date > _state.ProducedThrough)
            {
                _state.ProducedThrough = _state.ProducedThrough.AddDays(1);
                Produce();
            }
            // ((Rework N2) No convoys planned or refitted any more: the lanes carry the routine supply, LaneFlow.)
            Deliver();
            while (Hour(_state.Now) > _state.AirfieldsSuppliedThrough)
            {
                _state.AirfieldsSuppliedThrough = _state.AirfieldsSuppliedThrough.AddHours(1);
                SupplyAirfields();
            }
        }

        private static DateTime Hour(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);

        // --- Depots ---------------------------------------------------------------------------------------

        public IEnumerable<BaseDefinition> DepotsOf(string sideId) =>
            _state.Definition.bases.Where(b => _state.IsDepot(b) && _state.OwnerOf(b.id) == sideId);

        // At the start (after Logistics.SetUp): depots hold, beyond their own target, all they may keep ((rework N2) DepotDays of
        // the 2 % output: what half of it at 4 % was before); the other bases, at war's outbreak, a random StartMin-StartMax of their
        // target (StartShareOf), so the lanes carry from the first hours.
        public static void SetUp(CampaignState state)
        {
            foreach (SideDefinition side in state.Definition.sides)
            {
                BaseStock target = SideTarget(state, side.id);
                foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) == side.id))
                {
                    if (state.IsDepot(b))
                    {
                        var day = new BaseStock();
                        day.Add(target, ProductionShare(state, b));
                        // ((Rework N2) Full: DepotDays of the halved output, 2 %, the same as half of them held at 4 % before, so the
                        // war opens with the depots' stocks, and the batteries they give, as before.)
                        state.StockOf(b.id).Add(day, DepotShare * DepotDays);
                        continue;
                    }
                    double share = StartShareOf(state, b.id);
                    BaseStock stock = state.StockOf(b.id);
                    foreach (string ammo in stock.Ammo.Keys.ToList())
                        stock.Ammo[ammo] = (int)Math.Floor(stock.Ammo[ammo] * share);
                    stock.ShipFuelT *= share;
                    stock.JetFuelT *= share;
                }
            }
        }

        // What a base holds at war's outbreak, as a share of its target: campaign.json's "startShare" if given; else
        // StartMin-StartMax, the same for a given campaign and base; CapturedStartShare for one the enemy took in the war's
        // first days (campaign.json "captured"; 0.3 before 0.22: 0.55, two batteries, the south too soft).
        public const double CapturedStartShare = 0.55;

        public static double StartShareOf(CampaignState state, string baseId) =>
            state.Definition.Base(baseId)?.startShare > 0 ? state.Definition.Base(baseId).startShare
            : state.Definition.Base(baseId)?.captured == true ? CapturedStartShare : StartMin + (StartMax - StartMin) * new Random(Weather.SeedOf(state.Definition.Seed + "/" + baseId)).NextDouble();

        // A day's production: DepotShare of everything the side's bases should hold, each depot its own share
        // (ProductionShare); each keeps up to its CapacityOf.
        private void Produce()
        {
            foreach (SideDefinition side in _state.Definition.sides)
            {
                foreach (BaseDefinition depot in DepotsOf(side.id))
                {
                    BaseStock day = Share(depot);
                    BaseStock stock = _state.StockOf(depot.id), own = _state.TargetOf(depot.id);
                    foreach (var entry in day.Ammo)
                    {
                        int made = (int)Math.Ceiling(entry.Value * DepotShare);
                        int cap = own.AmmoOf(entry.Key) + (int)(made * DepotDays);
                        stock.Add(entry.Key, Math.Max(0, Math.Min(made, cap - stock.AmmoOf(entry.Key))));
                    }
                    double shipFuel = day.ShipFuelT * DepotShare, jetFuel = day.JetFuelT * DepotShare;
                    stock.ShipFuelT = Math.Max(stock.ShipFuelT, Math.Min(stock.ShipFuelT + shipFuel, own.ShipFuelT + shipFuel * DepotDays));
                    stock.JetFuelT = Math.Max(stock.JetFuelT, Math.Min(stock.JetFuelT + jetFuel, own.JetFuelT + jetFuel * DepotDays));
                }
            }
        }

        // A depot's share of everything its side's bases should hold (a day's production is DepotShare of it).
        private BaseStock Share(BaseDefinition depot)
        {
            var share = new BaseStock();
            share.Add(SideTarget(depot.side), ProductionShare(_state, depot));
            return share;
        }

        // A depot's fixed share of its side's production (0.22): its campaign.json "production" (1 if none) over the weights of
        // all its side's depots in campaign.json, held or not (so one taken cuts the side's production by its share; at the
        // start, every one held, each makes what it made before: an equal share).
        public static double ProductionShare(CampaignState state, BaseDefinition depot)
        {
            double Weight(BaseDefinition b) => b.production > 0 ? b.production : 1;
            double all = state.Definition.bases.Where(b => b.depot && b.side == depot.side).Sum(Weight);
            return all > 0 ? Weight(depot) / all : 0;
        }

        // The most a base keeps, shown as its maximum (0.21: depots were overstocked, so the maximum was raised: a
        // depot showed its own target only): a depot, its target and DepotDays of production on top (Produce's cap);
        // another base, its target.
        public BaseStock CapacityOf(BaseDefinition b)
        {
            BaseStock own = _state.TargetOf(b.id);
            // ((Rework F3b) A fleet base not a depot: SupplyChain.HubShare (2x) its own full stock, the chain's storage, LaneFlow.)
            if (!_state.IsDepot(b) && SupplyChain.IsHub(_state, b))
            {
                BaseStock hub = own.Copy(b.id);
                hub.Add(own, SupplyChain.HubShare - 1);
                return hub;
            }
            if (!_state.IsDepot(b))
                return own;
            BaseStock day = Share(b), capacity = own.Copy(b.id);
            foreach (var entry in day.Ammo)
                capacity.Add(entry.Key, (int)(Math.Ceiling(entry.Value * DepotShare) * DepotDays));
            capacity.ShipFuelT += day.ShipFuelT * DepotShare * DepotDays;
            capacity.JetFuelT += day.JetFuelT * DepotShare * DepotDays;
            return capacity;
        }

        // Everything the side's bases should hold together, what production follows: (0.23.1: production kept as it was)
        // with what halving its naval bases' and ports' weapons took off their targets (CampaignState.PortStockCut), so the
        // depots make as much as before and the smaller ports fill sooner.
        public BaseStock SideTarget(string sideId) => SideTarget(_state, sideId);

        private static BaseStock SideTarget(CampaignState state, string sideId)
        {
            var total = new BaseStock();
            foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) == sideId))
            {
                total.Add(state.TargetOf(b.id));
                if (state.PortStockCut.TryGetValue(b.id, out BaseStock cut))
                    total.Add(cut);
            }
            return total;
        }

        // --- Convoys -------------------------------------------------------------------------------------

        // The side's convoys at sea (FleetOf: in port too).
        public IEnumerable<TaskForce> ConvoysOf(string sideId) => FleetOf(sideId).Where(t => t.AtSea);

        // Where convoys go: the side's ports and naval bases, and airfields that have no port of their own.
        // ((Rework N1) The same for the supply lanes, Sim/Lanes: a lane to each.)
        // ((Audit M03) And an airfield whose port the other side holds (a front took one and not the other, a landing left the field out): it
        // can't draw from that port (SupplyAirfields), so it has a lane of its own.)
        private IEnumerable<BaseDefinition> Destinations(string sideId) => Destinations(_state, sideId);

        public static IEnumerable<BaseDefinition> Destinations(CampaignState state, string sideId) =>
            state.Definition.bases.Where(b => !state.IsDepot(b) && state.OwnerOf(b.id) == sideId
                                              && (b.kind != BaseKind.AirBase || b.port == null || state.OwnerOf(b.port) != sideId));

        // The airfields a base's convoys also bring for (those it supplies), held by the same side.
        private IEnumerable<BaseDefinition> AirfieldsOf(BaseDefinition b) =>
            _state.Definition.bases.Where(a => a.port == b.id && _state.OwnerOf(a.id) == _state.OwnerOf(b.id));

        // What a base should hold and has, for itself and its airfields, counting what is on its way: convoys for it (and,
        // for an airfield, for its port), airlifts for it or its airfields (Airlift).
        internal (BaseStock Target, BaseStock Have) Holdings(BaseDefinition b)
        {
            var target = _state.TargetOf(b.id).Copy();
            var have = _state.StockOf(b.id).Copy();
            List<BaseDefinition> airfields = AirfieldsOf(b).ToList();
            foreach (BaseDefinition airfield in airfields)
            {
                target.Add(_state.TargetOf(airfield.id));
                have.Add(_state.StockOf(airfield.id));
            }
            foreach (TaskForce convoy in _state.TaskForces.Where(t => t.Convoy != null && t.Convoy.Phase == ConvoyPhase.Outbound
                                                                     && (t.Convoy.ToBaseId == b.id || b.kind == BaseKind.AirBase && t.Convoy.ToBaseId == b.port)))
                have.Add(convoy.Convoy.Cargo, convoy.Convoy.Surviving(convoy));
            foreach (AirliftLoad load in _state.Flights.Select(f => f.Airlift).Concat(_state.PendingFlights.Select(p => p.Airlift))
                         .Where(l => l != null && (l.ToBaseId == b.id || airfields.Any(a => a.id == l.ToBaseId))))
                have.Add(load.Cargo);
            return (target, have);
        }

        // What a base and its airfields should hold together.
        public BaseStock TargetWithAirfields(BaseDefinition b) => Holdings(b).Target;

        // A weapon of the base's (or its airfields') under its priority's ShortShare of its target, counting what is on its
        // way (fuel aside: Airlift flies weapons only).
        public bool WeaponShort(BaseDefinition b)
        {
            var (target, have) = Holdings(b);
            double threshold = ShortShare(_state.PriorityOf(b.id));
            return target.Ammo.Any(e => e.Value > 0 && have.AmmoOf(e.Key) < threshold * e.Value);
        }

        // What a base lacks, for itself and its airfields, less what is on its way (by sea, or by air: Airlift); empty when
        // nothing is short (no weapon or fuel under its priority's ShortShare of its target; `always`: whatever it lacks).
        public BaseStock Shortfall(BaseDefinition b, bool always = false)
        {
            var (target, have) = Holdings(b);
            double threshold = ShortShare(_state.PriorityOf(b.id));
            bool Short(double has, double wanted) => wanted > 0 && has < threshold * wanted;
            var lack = new BaseStock { BaseId = b.id };
            if (!always && !target.Ammo.Any(e => Short(have.AmmoOf(e.Key), e.Value)) && !Short(have.ShipFuelT, target.ShipFuelT) && !Short(have.JetFuelT, target.JetFuelT))
                return lack;
            foreach (var entry in target.Ammo)
                lack.Add(entry.Key, Math.Max(0, entry.Value - have.AmmoOf(entry.Key)));
            lack.ShipFuelT = Math.Max(0, target.ShipFuelT - have.ShipFuelT);
            lack.JetFuelT = Math.Max(0, target.JetFuelT - have.JetFuelT);
            return lack;
        }

        // ((Rework N2) Plan, Candidates and Severity gone: no routine convoys sail; the lanes pull by need, Sim/Lanes/LaneFlow. The AI's
        // fallback to another depot went with them: its lanes follow SourceOf as the player's.)

        // --- Cargo -------------------------------------------------------------------------------------------

        // What a cargo weighs (t): fuel, and each round of its supply class's weight (SupplyClasses.TonsPerRound: an anti-ship
        // missile 5 t, a torpedo 1.5, a SAM 1, another missile, bomb or rocket 0.5, a shell, sonobuoy or decoy light).
        public double TonsOf(BaseStock cargo)
        {
            double tons = cargo.ShipFuelT + cargo.JetFuelT;
            foreach (var entry in cargo.Ammo.Where(e => e.Value > 0))
                tons += entry.Value * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(SupplyClasses.KeyFor(_catalog, entry.Key) ?? ""));
            return tons;
        }

        // A convoy of `depot`'s sails for `to` with `cargo` (out of the depot's stock: `fromDepot`): one ready there, else
        // one formed for it (a named convoy; a test's, or a cheat's: its merchants' tonnage out of the side's pool, FormConvoy). Null if it
        // can't sail (no sea route).
        public TaskForce Sail(string sideId, BaseDefinition depot, BaseDefinition to, BaseStock cargo, bool fromDepot = true)
        {
            TaskForce convoy = ConvoysOf(depot).FirstOrDefault(c => c.SideId == sideId && Ready(c)) ?? FormConvoy(depot, sideId);
            if (Dispatch(convoy, to, cargo, fromDepot) == null)
                return convoy;
            // (One that can't sail stands down at once: its tonnage back in the pool, its frigate stood down with it, Dissolve.)
            Dissolve(convoy);
            return null;
        }

        // The merchants a nation's convoys sail and the flag they fly: its own (campaign.json "convoys"), else those
        // of the first of its side's nations that has some, else any merchant under any flag.
        // ((Rework N3) Lane traffic's too: Sim/Lanes/LaneAttrition, LaneTraffic.)
        internal (List<string> Units, string Flag) MerchantsFor(string sideId, string nation)
        {
            Dictionary<string, List<string>> merchants = _state.Definition.convoys.merchants;
            foreach (string n in new[] { nation }.Concat(_state.Definition.Side(sideId)?.nations ?? new List<string>()))
            {
                if (n != null && merchants.TryGetValue(n, out List<string> units) && units.Count > 0)
                    return (units, n);
            }
            return (_state.Definition.traffic.merchants, null);
        }

        // The escort of a nation's convoys: its own, else that of the first of its side's nations that has one.
        internal string EscortFor(string sideId, string nation)
        {
            Dictionary<string, string> escorts = _state.Definition.convoys.escorts;
            foreach (string n in new[] { nation }.Concat(_state.Definition.Side(sideId)?.nations ?? new List<string>()))
            {
                if (n != null && escorts.TryGetValue(n, out string unit) && !string.IsNullOrEmpty(unit))
                    return unit;
            }
            return null;
        }

        // A variant of the merchant flying `flag`, else any (null).
        internal string FlagVariant(string unit, string flag, Random rng)
        {
            if (flag == null)
                return null;
            List<string> variants = _catalog.Ship(unit).Flags.Where(f => f.Nation == flag).Select(f => f.Variant).ToList();
            return variants.Count == 0 ? null : variants[rng.Next(variants.Count)];
        }

        // ((Rework N2) No convoys at sea at the start any more (StartAtSea): the lanes run from the first hour, LaneFlow.)

        // Convoys arriving: on their way out, unloaded (less the lost merchants' share) where they are bound, then home after
        // UnloadHours in port there (at once from an island airfield); on their way home, docked at their depot (SupplyFleet).
        private void Deliver()
        {
            foreach (TaskForce convoy in _state.TaskForces.Where(t => t.Convoy != null && t.Convoy.Phase != ConvoyPhase.InPort).ToList())
            {
                Convoy c = convoy.Convoy;
                if (c.Phase == ConvoyPhase.Returning)
                {
                    if (!convoy.AtSea)
                    {
                        // In port at home: docked; elsewhere (unloading, or put in on the way): home once unloaded.
                        if (convoy.PortId == c.FromBaseId)
                        {
                            // ((Package 5, M1) A division at sea turned home comes ashore at its own port as its convoy docks.)
                            if (IsVoyage(c))
                                Arrived?.Invoke(convoy, c.Surviving(convoy));
                            Dock(convoy);
                        }
                        else if ((_state.Now - convoy.InPortSince).TotalHours >= UnloadHours)
                            Home(convoy, keepCargo: true);
                        continue;
                    }
                    SailOn(convoy);
                    continue;
                }
                BaseDefinition to = _state.Base(c.ToBaseId);
                bool arrived = convoy.PortId != null
                               || (to.kind == BaseKind.AirBase && convoy.Route.Count == 0 && GeoPoint.DistanceNm(convoy.Position, _state.Position(to)) <= ArrivedNm);
                if (!arrived)
                {
                    SailOn(convoy);
                    continue;
                }
                // ((Rework P8, package R2) A troop convoy lands its division only at its own port or another of its entry's its
                // side holds: put in anywhere else on the way, it is sent on (TroopsPutInElsewhere).)
                if (c.Troops && TroopsPutInElsewhere(convoy))
                    continue;
                // Into the port it entered (normally its destination), or the island airfield it reached.
                string unloadAt = convoy.PortId ?? to.id;
                double share = c.Surviving(convoy);
                if (_state.OwnerOf(unloadAt) == convoy.SideId)
                {
                    _state.StockOf(unloadAt).Add(c.Cargo, share);
                    _state.Tell(convoy.SideId, $"{convoy.Name} arrived at {_state.Base(unloadAt).name} with {Describe(Scaled(c.Cargo, share))}.", MessageKind.Supply, MessageLevel.Routine, _state.Position(_state.Base(unloadAt)));
                    c.Cargo.Clear();
                }
                Arrived?.Invoke(convoy, share);
                // Home: after unloading in port there (Returning, in port: above), at once from an island airfield.
                c.Phase = ConvoyPhase.Returning;
                c.ToBaseId = c.FromBaseId;
                Name(convoy);
                if (convoy.AtSea)
                    Home(convoy, keepCargo: true);
            }
        }

        // A convoy at sea with no course left (turned away from the enemy, once clear; or stopped short): on for where it is
        // bound, unless the player holds it. With no way there any more, it is dispersed (gone from the map).
        private void SailOn(TaskForce convoy)
        {
            Convoy c = convoy.Convoy;
            if (convoy.Route.Count > 0 || c.Holding || _state.Disengaged.Any(d => d.WithdrawingId == convoy.Id))
                return;
            if (_orders.SetCourse(convoy, _state.Position(_state.Base(c.ToBaseId)), append: false) != null)
            {
                Gone(convoy);
                _state.TaskForces.Remove(convoy);
                _state.Tell(convoy.SideId, $"{convoy.Name} finds no way on and is dispersed.", MessageKind.Supply, MessageLevel.Notice, convoy.Position);
            }
        }

        // --- The player's convoy manager ------------------------------------------------------------------

        // Hold a convoy of ours where it is (it waits there, stopped, until sent on).
        public string Hold(TaskForce convoy)
        {
            if (convoy?.Convoy == null || !convoy.AtSea)
                return "Only a convoy at sea can be held.";
            convoy.Convoy.Holding = true;
            convoy.Route.Clear();
            convoy.DestinationPortId = null;
            _state.Tell(convoy.SideId, $"{convoy.Name} holds where it is.", MessageKind.Supply, MessageLevel.Routine, convoy.Position, convoy.Id);
            return null;
        }

        // Send a held convoy on to its destination.
        public string Resume(TaskForce convoy)
        {
            if (convoy?.Convoy == null || !convoy.AtSea)
                return "Only a convoy at sea can be sent on.";
            if (convoy.Convoy.Phase == ConvoyPhase.Returning)
            {
                convoy.Convoy.Holding = false;
                if (!Home(convoy, keepCargo: true))
                    return $"{convoy.Name} has no way home left.";
                _state.Tell(convoy.SideId, $"{convoy.Name} sails on.", MessageKind.Supply, MessageLevel.Routine, convoy.Position, convoy.Id);
                return null;
            }
            if (_state.OwnerOf(convoy.Convoy.ToBaseId) != convoy.SideId)
                return $"{_state.Base(convoy.Convoy.ToBaseId).name} is no longer ours: reroute {convoy.Name}.";
            string refused = _orders.SetCourse(convoy, _state.Position(_state.Base(convoy.Convoy.ToBaseId)), append: false);
            if (refused != null)
                return refused;
            convoy.Convoy.Holding = false;
            _state.Tell(convoy.SideId, $"{convoy.Name} sails on.", MessageKind.Supply, MessageLevel.Routine, convoy.Position, convoy.Id);
            return null;
        }

        // Where a convoy of ours can be sent instead: the side's ports and naval bases, depots and airfields without a
        // port, but its own destination; nearest first.
        public List<BaseDefinition> RerouteTargets(TaskForce convoy) =>
            _state.Definition.bases
                .Where(b => b.id != convoy.Convoy.ToBaseId && _state.OwnerOf(b.id) == convoy.SideId && (b.kind != BaseKind.AirBase || b.port == null))
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), convoy.Position))
                .ToList();

        // Send a convoy of ours to another base (with the same cargo): it unloads there instead (then sails home). A convoy on
        // its way home with cargo it turned back with, too; an empty one has nothing to bring.
        public string Reroute(TaskForce convoy, BaseDefinition to)
        {
            if (convoy?.Convoy == null || !convoy.AtSea)
                return "Only a convoy at sea can be rerouted.";
            if (convoy.Convoy.Cargo.IsEmpty)
                return $"{convoy.Name} is empty, on its way home.";
            if (!RerouteTargets(convoy).Contains(to))
                return $"{convoy.Name} can't be sent to {to.name}.";
            string refused = _orders.SetCourse(convoy, _state.Position(to), append: false);
            if (refused != null)
                return refused;
            string from = _state.Base(convoy.Convoy.ToBaseId).name;
            convoy.Convoy.ToBaseId = to.id;
            convoy.Convoy.Holding = false;
            convoy.Convoy.Phase = ConvoyPhase.Outbound;
            Name(convoy);
            _state.Tell(convoy.SideId, $"{convoy.Name}: rerouted from {from} to {to.name}.", MessageKind.Supply, MessageLevel.Routine, convoy.Position, convoy.Id);
            return null;
        }

        // A convoy arrived, with the share of its merchants still afloat (Admiralty), before it sails home.
        public event Action<TaskForce, double> Arrived;

        internal static BaseStock Scaled(BaseStock cargo, double share)
        {
            var scaled = new BaseStock();
            scaled.Add(cargo, share);
            return scaled;
        }

        // "12,000 t of fuel and 340 weapons"
        public static string Describe(BaseStock cargo)
        {
            var parts = new List<string>();
            double fuel = cargo.ShipFuelT + cargo.JetFuelT;
            if (fuel >= 1)
                parts.Add($"{fuel:N0} t of fuel");
            int weapons = cargo.Ammo.Values.Sum();
            if (weapons > 0)
                parts.Add($"{weapons:N0} rounds");
            return parts.Count == 0 ? "nothing" : string.Join(" and ", parts);
        }

        // --- Airfields -------------------------------------------------------------------------------------

        // Each airfield takes from its port what it lacks, AirfieldShare of its target an hour at most; of a class its port
        // also keeps for its ships (its own target: Harpoons, torpedoes, ASW weapons...), only its fair share: while the
        // field is less full of it than the port is (Spare, 0.19.1: the fields drained their ports' ship weapons in hours).
        private void SupplyAirfields()
        {
            foreach (BaseDefinition airfield in _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.port != null))
            {
                if (_state.OwnerOf(airfield.id) != _state.OwnerOf(airfield.port))
                    continue;
                BaseStock stock = _state.StockOf(airfield.id), port = _state.StockOf(airfield.port), target = _state.TargetOf(airfield.id);
                BaseStock portTarget = _state.TargetOf(airfield.port);
                foreach (var entry in target.Ammo)
                {
                    int spare = Spare(port.AmmoOf(entry.Key), portTarget.AmmoOf(entry.Key), stock.AmmoOf(entry.Key), entry.Value);
                    int n = Math.Min(Math.Min(entry.Value - stock.AmmoOf(entry.Key), spare), Math.Max(1, (int)(entry.Value * AirfieldShare)));
                    if (n <= 0)
                        continue;
                    stock.Add(entry.Key, n);
                    port.Add(entry.Key, -n);
                }
                double jet = Math.Min(Math.Min(target.JetFuelT - stock.JetFuelT, port.JetFuelT), target.JetFuelT * AirfieldShare);
                if (jet > 0)
                {
                    stock.JetFuelT += jet;
                    port.JetFuelT -= jet;
                }
            }
        }

        // What a port may give its airfield of a class: all it has if it keeps none for itself (no target of it); else
        // what leaves both equally full (port p of target P, field a of target A: (p A - a P) / (A + P)), none if the
        // field is the fuller.
        public static int Spare(int port, int portTarget, int field, int fieldTarget) =>
            portTarget <= 0 ? port
                : Math.Max(0, (int)Math.Floor(((double)port * fieldTarget - (double)field * portTarget) / (fieldTarget + portTarget)));
    }
}
