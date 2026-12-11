using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The convoys still sailed (0.19: convoys come back and are reused; (rework N2) the routine ones retired, the supply lanes
    // carry what the depots make, Sim/Lanes/LaneFlow): a named convoy (Admiralty orders and fronts, N4; a test's or a cheat's, Sail) is
    // MerchantsPerConvoy merchants out of its side's merchant pool (MerchantTonnage each: LaneFlow.MerchantTonnageOf, 2 % of the side's
    // need) and its own escort frigate, new (0.19.1: part of a convoy by default, not from a pool: campaign.json convoys "escorts" by
    // nation; none if its nation has none).
    // - It sails, unloads at the base (UnloadHours in port there), then sails home (Returning) and stands down there (Dock): its
    //   merchants afloat back into the pool, its cargo, if it brought any back, into the depot's stock; its frigate goes with it (N2:
    //   no reserve of frigates at the depots; one an order gave it would stay, N4).
    // - Its destination taken on the way: it turns home with its cargo (the player can still reroute it). Its depot taken:
    //   those in port there are lost; those at sea make the nearest depot of their side their home. (0.25, audit F53) Its side's
    //   last depot gone: they wait in the nearest port of their side (their cargo unloaded there) until a depot is theirs again,
    //   then sail for it (Wait); before, they vanished unsaid.
    // - Each base's supply comes from its "supplyFrom" depot (campaign.json), else the nearest; the player may choose
    //   another (SetSource: the Logistics panel). ((Rework N2) The AI's fallback to another depot is gone with the routine convoys.)
    // - ((Rework N2) Gone: the depots' standing fleets (FormFleets), their refits (Refit, ReadyAt) and the AI's convoys formed again,
    //   the player's convoys bought (BuyConvoyAt: merchant tonnage is bought instead, LaneFlow.BuyTonnage). An older save's routine
    //   convoys are dissolved as it loads: LaneFlow.Start, through Dissolve.)
    internal sealed partial class Supply
    {
        public const int MerchantsPerConvoy = 3, DefaultConvoys = 8;
        public const double UnloadHours = 6, ReadyDamage = 0.05;

        // The convoys a depot's standing fleet had before rework N2 (campaign.json "convoys"): what an older save's dissolved fleet is
        // measured against (LaneFlow.Start).
        public static int ConvoysAt(BaseDefinition depot) => depot.convoys > 0 ? depot.convoys : DefaultConvoys;

        // A depot's whole standing fleet before rework N2: its own and those bought there.
        public int ConvoysWanted(BaseDefinition depot) => ConvoysAt(depot) + (_state.ConvoysBought.TryGetValue(depot.id, out int bought) ? bought : 0);

        // --- At load ------------------------------------------------------------------------------------------

        // Every load (a new campaign, or a save): convoys whose home is no depot of their side any more seen to (Rehome). (0.19.0's escort
        // timers and frigate pools dropped, CampaignState.EscortsDue and DepotEscorts: kept in saves, emptied here, as before rework N2.)
        public void AtLoad()
        {
            _state.DepotEscorts.Clear();
            _state.EscortsDue.Clear();
            Rehome();
            // ((1.0.1 package 5, item 13) The tutorial's stocks of his full from the first look at AIR OPS: TutorialStocks.)
            TutorialStocks.Keep(_state);
        }

        // Convoys whose home is no depot of their side's any more though their side still holds it (a depot campaign.json no
        // longer has: 0.19.1, Kure's in a 0.19.0 save; a depot taken is seen to as it falls, OnCaptured): the nearest
        // depot of their side is their home; in port, they sail for it; on their way home, they turn for it.
        private void Rehome()
        {
            // ((Rework P8, package R2) Never a troop convoy: its home is the port it sailed from (Halifax is no depot), SupplyTroops.)
            foreach (TaskForce convoy in _state.TaskForces.Where(t => t.Convoy != null && !t.Convoy.Troops).ToList())
            {
                BaseDefinition home = _state.Base(convoy.Convoy.FromBaseId);
                if (home == null || _state.IsDepot(home) || _state.OwnerOf(home.id) != convoy.SideId)
                    continue;
                BaseDefinition depot = DepotsOf(convoy.SideId).OrderBy(d => GeoPoint.DistanceNm(_state.Position(d), convoy.Position)).FirstOrDefault();
                if (depot == null)
                    continue;
                convoy.Convoy.FromBaseId = depot.id;
                if (convoy.Convoy.Phase != ConvoyPhase.Outbound)
                    Home(convoy, keepCargo: true);
                else
                    Name(convoy);
            }
        }

        // A convoy of the depot's, in port there, at full strength: its merchants (their tonnage out of the side's merchant pool, as much
        // as it has: LaneState.TakeTonnage) and a new frigate.
        private TaskForce FormConvoy(BaseDefinition depot, string sideId)
        {
            string nation = _state.NationOf(sideId, depot.nation);
            int number = ++_state.ConvoysSailed;
            var convoy = new TaskForce
            {
                Id = _state.NextId(),
                SideId = sideId,
                Nation = nation,
                PortId = depot.id,
                Position = _state.Position(depot),
                SpeedKnots = ConvoyKnots,
                InPortSince = _state.Now,
                Convoy = new Convoy { FromBaseId = depot.id, ToBaseId = depot.id, Ships = MerchantsPerConvoy, Phase = ConvoyPhase.InPort, Number = number, RefitDue = default },
            };
            for (int i = 0; i < MerchantsPerConvoy; i++)
                AddMerchant(convoy);
            convoy.Convoy.PoolT = _state.SeaLanes?.TakeTonnage(sideId, MerchantsPerConvoy * (MerchantTonnage?.Invoke(sideId) ?? 0)) ?? 0;
            AddEscort(convoy);
            Name(convoy);
            _state.TaskForces.Add(convoy);
            return convoy;
        }

        // Its frigate (a new one, or one replacing a loss), of its nation's escort class (campaign.json convoys "escorts"),
        // full, on station ahead. False if its nation has none.
        private bool AddEscort(TaskForce convoy)
        {
            string unit = EscortFor(convoy.SideId, convoy.Nation);
            if (unit == null)
                return false;
            // ((Rework A4) A generic name, as its merchants': no historical name of the class's list nor the
            // game's named hulls (they used up the lists at the start), and no class limit counts it (ClassLimits). Convoys are to leave
            // the campaign map.)
            var escort = new Hull { Id = _state.NextShipId(), UnitIni = unit, Name = $"{_catalog.DisplayName(unit)} (convoy {convoy.Convoy.Number} escort)" };
            Logistics.Fill(escort, _catalog.Ship(unit));
            convoy.Ships.Add(escort);
            convoy.Convoy.EscortId = escort.Id;
            Restation(convoy);
            return true;
        }

        // Its frigate gone (sunk), and its nation has one to give it.
        private bool EscortMissing(TaskForce convoy) =>
            !convoy.Ships.Any(s => s.Id == convoy.Convoy.EscortId) && EscortFor(convoy.SideId, convoy.Nation) != null;

        // How many of its ships it lacks: merchants, and its frigate.
        private int Missing(TaskForce convoy) =>
            Math.Max(0, convoy.Convoy.Ships - convoy.Convoy.Merchants(convoy).Count()) + (EscortMissing(convoy) ? 1 : 0);

        // A merchant more (a new one, or one replacing a loss), under the flag of the convoy's nation, in its column.
        private void AddMerchant(TaskForce convoy)
        {
            var (merchants, flag) = MerchantsFor(convoy.SideId, convoy.Nation);
            int number = convoy.Convoy.Number, i = convoy.Ships.Count(s => s.Id != convoy.Convoy.EscortId);
            var rng = new Random(unchecked(number * 7919 + i * 104729 + (int)_state.Now.Ticks + Weather.SeedOf(convoy.SideId)));
            string unit = merchants.Count > 0 ? merchants[(number * 7 + i * 3 + rng.Next(merchants.Count)) % merchants.Count] : "civ_ms_freighter_a";
            var hull = new Hull { Id = _state.NextShipId(), UnitIni = unit, Variant = FlagVariant(unit, flag, rng), Name = $"{_catalog.DisplayName(unit)} (convoy {number})", Fuel = 1 };
            convoy.Ships.Add(hull);
            Restation(convoy);
        }

        // Merchants in two columns ColumnNm apart behind the leader, the frigate EscortAheadNm ahead.
        private static void Restation(TaskForce convoy)
        {
            convoy.Stations.Clear();
            List<Hull> merchants = convoy.Convoy.Merchants(convoy).ToList();
            for (int i = 1; i < merchants.Count; i++)
                convoy.Stations[merchants[i].Id] = new Station { Right = ColumnNm * (i % 2), Ahead = -ColumnNm * (i / 2) };
            if (convoy.Convoy.EscortId != 0 && convoy.Ships.Any(s => s.Id == convoy.Convoy.EscortId))
                convoy.Stations[convoy.Convoy.EscortId] = new Station { Right = ColumnNm / 2, Ahead = EscortAheadNm };
            // The leader is the first ship: a merchant, the frigate on station ahead of it.
            Hull escort = convoy.Ships.FirstOrDefault(s => s.Id == convoy.Convoy.EscortId);
            if (escort != null && convoy.Ships[0] == escort && convoy.Ships.Count > 1)
            {
                convoy.Ships.Remove(escort);
                convoy.Ships.Add(escort);
            }
        }

        // The side's convoys, wherever they are (at sea, or in port at their depots).
        public IEnumerable<TaskForce> FleetOf(string sideId) => _state.TaskForces.Where(t => t.Convoy != null && t.SideId == sideId);

        // A depot's convoys (at home or at sea).
        public List<TaskForce> ConvoysOf(BaseDefinition depot) =>
            _state.TaskForces.Where(t => t.Convoy != null && t.Convoy.FromBaseId == depot.id && t.SideId == _state.OwnerOf(depot.id)).ToList();

        // In port at home, at full strength (its frigate too), mended: free to sail.
        public bool Ready(TaskForce convoy) =>
            convoy.Convoy?.Phase == ConvoyPhase.InPort && convoy.PortId == convoy.Convoy.FromBaseId
            && Missing(convoy) == 0 && convoy.Ships.All(s => s.Damage <= ReadyDamage);

        // --- Where a base's convoys come from ------------------------------------------------------------------

        // The depot a base's convoys come from: the player's choice, else campaign.json's "supplyFrom", else the nearest
        // depot of its side (while each is a depot of its holder's; null: none left).
        public BaseDefinition SourceOf(BaseDefinition b) => SourceOf(_state, b);

        // ((Rework N1) The same for the supply lanes, Sim/Lanes: a lane from it.) ((Rework N4) The AI's choice too, a cut lane rerouted:
        // AI/Commander.Reroute, in the same SupplySources; a base's choice dropped when it changes hands, OnCaptured.) A choice counts only
        // for the side that made it (CampaignState.SupplySourceSides; none recorded, an older save's: the player's).
        // ((Rework F3b) Under the depot chain (Sim/Lanes/SupplyChain): a port or airfield its fleet base, the fleet base its fleet's
        // depot (its holder's choice for it first); the rule below only outside the chain.)
        public static BaseDefinition SourceOf(CampaignState state, BaseDefinition b)
        {
            if (SupplyChain.TrySource(state, b, choices: true, out BaseDefinition chained))
                return chained;
            string sideId = state.OwnerOf(b.id);
            bool Serves(BaseDefinition d) => d != null && state.IsDepot(d) && state.OwnerOf(d.id) == sideId;
            if (state.SupplySources.TryGetValue(b.id, out string chosen) && ChoiceOf(state, b.id) == sideId && Serves(state.Base(chosen)))
                return state.Base(chosen);
            return DefaultSourceOf(state, b);
        }

        // (Rework N4) The side whose choice a base's chosen source is: recorded, else (an older save's, when only the player chose) the
        // player's side.
        public static string ChoiceOf(CampaignState state, string baseId) =>
            state.SupplySourceSides.TryGetValue(baseId, out string side) ? side : state.PlayerSideId;

        // (Rework N4) Choices that count for no one now dropped as a save loads: a base held by another side than the
        // one that chose (an older save's choice for a base the AI holds), or a depot that no longer serves it.
        public static void TidySources(CampaignState state)
        {
            foreach (string id in state.SupplySources.Keys.ToList())
            {
                BaseDefinition b = state.Base(id), depot = state.Base(state.SupplySources[id]);
                string holder = b == null ? null : state.OwnerOf(b.id);
                // ((Rework F3b) And an older save's choice for a port or airfield the chain now feeds from its fleet base: dropped.)
                if (holder != null && ChoiceOf(state, id) == holder && depot != null && state.IsDepot(depot) && state.OwnerOf(depot.id) == holder
                    && SupplyChain.ChoosesDepot(state, b))
                    continue;
                state.SupplySources.Remove(id);
                state.SupplySourceSides.Remove(id);
            }
            foreach (string id in state.SupplySourceSides.Keys.Where(k => !state.SupplySources.ContainsKey(k)).ToList())
                state.SupplySourceSides.Remove(id);
        }

        // Campaign.json's "supplyFrom" for a base, else the nearest depot of its holder (null: none left): its source but
        // for the player's choice (which the enemy's AI can't know: Commander.Lanes).
        // ((Rework F3b) Under the chain, its fleet base, or for the fleet base its fleet's depot by campaign.json, no choice counted.)
        public static BaseDefinition DefaultSourceOf(CampaignState state, BaseDefinition b)
        {
            if (SupplyChain.TrySource(state, b, choices: false, out BaseDefinition chained))
                return chained;
            string sideId = state.OwnerOf(b.id);
            bool Serves(BaseDefinition d) => d != null && state.IsDepot(d) && state.OwnerOf(d.id) == sideId;
            if (b.supplyFrom != null && Serves(state.Base(b.supplyFrom)))
                return state.Base(b.supplyFrom);
            GeoPoint at = state.Position(b);
            return state.Definition.bases.Where(Serves).OrderBy(d => GeoPoint.DistanceNm(state.Position(d), at)).FirstOrDefault();
        }

        // (F17) Called when a base's depot changed (SetSource): its lane drawn again at once and its first delivery from the new
        // depot set 48 h on (CampaignSim: LaneFlow.SourceChanged).
        public Action<BaseDefinition> SourceChanged;

        // The player's choice of depot for a base (null: back to the default). Null, or why not.
        public string SetSource(BaseDefinition b, BaseDefinition depot)
        {
            string sideId = _state.OwnerOf(b.id);
            // ((Rework F3b, strict) A port or airfield in the chain draws from its fleet base, always: only a fleet base's depot (or a
            // base outside the chain) is chosen.)
            if (!SupplyChain.ChoosesDepot(_state, b))
                return $"{b.name} draws its supplies from its fleet base, {SourceOf(b)?.name ?? "none left"}.";
            BaseDefinition was = SourceOf(b);
            if (depot == null)
            {
                _state.SupplySources.Remove(b.id);
                _state.SupplySourceSides.Remove(b.id);
            }
            else
            {
                if (!_state.IsDepot(depot) || _state.OwnerOf(depot.id) != sideId)
                    return $"{depot.name} is not a depot of ours.";
                _state.SupplySources[b.id] = depot.id;
                _state.SupplySourceSides[b.id] = sideId;
            }
            if (SourceOf(b) != was)
                SourceChanged?.Invoke(b);
            return null;
        }

        // --- Sailing, unloading, coming home -----------------------------------------------------------------

        // A convoy ready at its depot sails for `to` with `cargo` (taken out of the depot's stock: `fromDepot`, given back if
        // it can't sail), with its frigate. Null when it sails, else why not.
        private string Dispatch(TaskForce convoy, BaseDefinition to, BaseStock cargo, bool fromDepot)
        {
            BaseDefinition depot = _state.Base(convoy.Convoy.FromBaseId);
            convoy.Convoy.Cargo.Clear();
            convoy.Convoy.Cargo.Add(cargo);
            convoy.Convoy.ToBaseId = to.id;
            convoy.Convoy.Phase = ConvoyPhase.Outbound;
            convoy.Convoy.Holding = false;
            string refused = _orders.Sortie(convoy) ?? _orders.SetCourse(convoy, _state.Position(to), append: false);
            if (refused != null)
            {
                // Back in port as it was (the sortie took it to sea).
                convoy.PortId = depot.id;
                convoy.Position = _state.Position(depot);
                convoy.Route.Clear();
                convoy.Convoy.Cargo.Clear();
                convoy.Convoy.ToBaseId = depot.id;
                convoy.Convoy.Phase = ConvoyPhase.InPort;
                if (fromDepot)
                    _state.StockOf(depot.id).Add(cargo);
                return refused;
            }
            Name(convoy);
            return null;
        }

        // Home: to its depot (the nearest of its side's if its own is no longer theirs; gone when none is), with what it
        // still carries (`keepCargo`: turned back before unloading). (0.25, audit F53) With no depot of its side left, it waits in the
        // nearest port of its side instead (Wait); one waiting sails for a depot as soon as there is one again. False when it is gone.
        private bool Home(TaskForce convoy, bool keepCargo)
        {
            Convoy c = convoy.Convoy;
            BaseDefinition home = _state.Base(c.FromBaseId);
            // ((Rework P8, package R2) A troop convoy's home is the port it sailed from while its side holds it, a depot or not.)
            if (!(_state.IsDepot(home) || c.Troops && home != null && home.kind != BaseKind.AirBase) || _state.OwnerOf(home.id) != convoy.SideId)
            {
                home = DepotsOf(convoy.SideId).OrderBy(d => GeoPoint.DistanceNm(_state.Position(d), convoy.Position)).FirstOrDefault();
                if (home == null)
                    return Wait(convoy);
                c.FromBaseId = home.id;
            }
            bool waited = c.Waiting;
            c.Waiting = false;
            if (!keepCargo)
                c.Cargo.Clear();
            c.ToBaseId = home.id;
            c.Phase = ConvoyPhase.Returning;
            c.Holding = false;
            Name(convoy);
            if (convoy.PortId == home.id)
            {
                Dock(convoy);
                return true;
            }
            string refused = (convoy.AtSea ? null : _orders.Sortie(convoy)) ?? _orders.SetCourse(convoy, _state.Position(home), append: false);
            if (refused != null)
            {
                Gone(convoy);
                _state.TaskForces.Remove(convoy);
                _state.Tell(convoy.SideId, $"{convoy.Name} can't find its way home ({refused}) and is dispersed.", MessageKind.Supply, MessageLevel.Notice, convoy.Position);
                return false;
            }
            if (waited)
                _state.Tell(convoy.SideId, $"{convoy.Name}: {home.name} is a depot of ours again; the convoy sails for it, to rejoin its fleet.",
                    MessageKind.Supply, MessageLevel.Notice, convoy.Position, convoy.Id);
            return true;
        }

        // (0.25, audit F53: a convoy whose side has lost its last depot waits in the nearest friendly port until a depot is
        // retaken, instead of vanishing unsaid with its merchants, frigate and cargo) No depot of its side left: in a port of its side
        // (a port or naval base) it waits there, its cargo, if it still has any, unloaded into that port's stock (where our ships can
        // use it: no depot is left to take it back to); at sea, or in a port no longer ours, it makes for the nearest port of its
        // side it can reach. It counts as on its way home (Returning, Convoy.Waiting; ToBaseId the port), and sails for a depot as
        // soon as its side holds one again (Home: on the capture, OnCaptured, or while it waits, Deliver). Told once, and again
        // when it makes for another port (its port lost on the way). With no port of its side it can reach, it is dispersed.
        private bool Wait(TaskForce convoy)
        {
            Convoy c = convoy.Convoy;
            bool told = c.Waiting;
            string bound = c.ToBaseId;
            c.Waiting = true;
            c.Phase = ConvoyPhase.Returning;
            c.Holding = false;
            BaseDefinition here = convoy.AtSea ? null : _state.Base(convoy.PortId);
            if (here != null && here.kind != BaseKind.AirBase && _state.OwnerOf(here.id) == convoy.SideId)
            {
                c.ToBaseId = here.id;
                string unloaded = null;
                if (!c.Cargo.IsEmpty)
                {
                    double share = c.Surviving(convoy);
                    _state.StockOf(here.id).Add(c.Cargo, share);
                    unloaded = Describe(Scaled(c.Cargo, share));
                    c.Cargo.Clear();
                }
                Name(convoy);
                if (!told || bound != here.id || unloaded != null)
                    _state.Tell(convoy.SideId, $"{convoy.Name}: no depot of ours is left; it waits at {here.name}" + (unloaded != null ? $", where it unloaded {unloaded}" : "")
                                               + ", until one is ours again.", MessageKind.Supply, MessageLevel.Notice, _state.Position(here), convoy.Id);
                return true;
            }
            string stuck = convoy.AtSea ? null : _orders.Sortie(convoy);
            if (stuck == null)
            {
                foreach (BaseDefinition port in _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == convoy.SideId)
                             .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), convoy.Position)))
                {
                    if (_orders.SetCourse(convoy, _state.Position(port), append: false) != null)
                        continue;
                    c.ToBaseId = port.id;
                    Name(convoy);
                    if (!told || bound != port.id)
                        _state.Tell(convoy.SideId, $"{convoy.Name}: no depot of ours is left; it makes for {port.name}"
                                                   + (c.Cargo.IsEmpty ? "" : ", to unload its cargo there,") + " and waits there until one is ours again.",
                            MessageKind.Supply, MessageLevel.Notice, convoy.Position, convoy.Id);
                    return true;
                }
            }
            Gone(convoy);
            _state.TaskForces.Remove(convoy);
            _state.Tell(convoy.SideId, $"{convoy.Name}: no depot of ours is left, and no port of ours it can reach; it is dispersed.",
                MessageKind.Supply, MessageLevel.Notice, convoy.Position);
            return false;
        }

        // In port at home ((rework N2) no standing fleets any more): it stands down there (Dissolve), its merchants afloat back in the
        // merchant pool (the tonnage it took, less its sunk merchants' share), its cargo, if it brought any back, into the depot's stock, its
        // frigate stood down with it.
        private void Dock(TaskForce convoy)
        {
            string name = convoy.Name.Split(':')[0];
            BaseDefinition depot = _state.Base(convoy.Convoy.FromBaseId);
            var (merchants, _) = Dissolve(convoy);
            _state.Tell(convoy.SideId, $"{name} is home at {depot?.name} and stands down: {merchants} merchant{(merchants == 1 ? "" : "s")} back in the merchant fleet.",
                MessageKind.Supply, MessageLevel.Routine, depot != null ? _state.Position(depot) : convoy.Position);
        }

        // A convoy dissolved where it is (at home, Dock; an older save's routine convoys, LaneFlow.Start): off the map; its cargo (its
        // surviving merchants' share) into its depot's stock, else the nearest depot of its side, else the nearest port of its side
        // (lost if none); the tonnage it took out of its side's pool (Convoy.PoolT; none for an older save's) back, less its sunk merchants'
        // share; its frigate stood down with it. Returns the merchants afloat and where the cargo went (null: nowhere).
        public (int Merchants, BaseDefinition To) Dissolve(TaskForce convoy)
        {
            Convoy c = convoy.Convoy;
            bool Ours(BaseDefinition b) => b != null && _state.OwnerOf(b.id) == convoy.SideId;
            BaseDefinition depot = _state.Base(c.FromBaseId) is BaseDefinition home && _state.IsDepot(home) && Ours(home) ? home
                : DepotsOf(convoy.SideId).OrderBy(d => GeoPoint.DistanceNm(_state.Position(d), convoy.Position)).FirstOrDefault();
            BaseDefinition to = depot ?? _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && Ours(b))
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), convoy.Position)).FirstOrDefault();
            if (to != null && !c.Cargo.IsEmpty)
                _state.StockOf(to.id).Add(c.Cargo, c.Surviving(convoy));
            c.Cargo.Clear();
            int merchants = c.Merchants(convoy).Count();
            _state.SeaLanes?.AddTonnage(convoy.SideId, c.PoolT * c.Surviving(convoy));
            // ((N2) Its frigate goes with it: no reserve at the depots; not a loss (no war will, nothing in the loss log), and
            // its record, if it had one, gone from the log's honours with it.)
            if (convoy.Ships.FirstOrDefault(s => s.Id == c.EscortId) is Hull escort)
                _state.Log?.Honours.Remove(CampaignLogs.KeyOf(escort));
            _state.TaskForces.Remove(convoy);
            return (merchants, to);
        }

        // "Convoy 12: Pearl Harbor to Apra Harbor" on its way out, "Convoy 12: Apra Harbor to Pearl Harbor" home, "Convoy 12
        // (Pearl Harbor)" in port.
        private void Name(TaskForce convoy)
        {
            Convoy c = convoy.Convoy;
            string home = _state.Base(c.FromBaseId)?.name, to = _state.Base(c.ToBaseId)?.name;
            string from = c.Phase == ConvoyPhase.Returning && convoy.PortId != null ? _state.Base(convoy.PortId)?.name : null;
            // (0.25, audit F53) Waiting for a depot (Wait): "Convoy 12 (waiting at Darwin)", "Convoy 12: to Darwin, no depot left".
            if (c.Waiting)
            {
                convoy.Name = from != null ? $"Convoy {c.Number} (waiting at {from})" : $"Convoy {c.Number}: to {to}, no depot left";
                return;
            }
            convoy.Name = c.Phase switch
            {
                ConvoyPhase.InPort => $"Convoy {c.Number} ({home})",
                ConvoyPhase.Returning => from != null ? $"Convoy {c.Number}: {from} to {home}" : $"Convoy {c.Number}: home to {home}",
                _ => $"Convoy {c.Number}: {home} to {to}",
            };
        }

        // --- A base changing hands ----------------------------------------------------------------------------

        // A base taken (Invasions.Captured): the loser's convoys bound there turn home with their cargo; those of a depot taken
        // are lost in port, and at sea make the nearest depot of their side home. (0.25, audit F53) The loser's last depot gone, they
        // wait in a port of their side instead (Wait; one waiting in the port taken, or making for it, finds another); a depot
        // retaken, the captor's convoys waiting sail for it at once (Home).
        public void OnCaptured(BaseDefinition target, string captor)
        {
            var place = new HashSet<string> { target.id };
            BaseDefinition other = _state.Definition.ColocatedAirfield(target) ?? _state.Definition.ColocatedPort(target);
            if (other != null)
                place.Add(other.id);
            // ((Rework N4) Its supply source chosen by its old holder, the player's or the AI's (SourceOf), dropped: the captor's is its own.)
            foreach (string id in place)
            {
                _state.SupplySources.Remove(id);
                _state.SupplySourceSides.Remove(id);
                // ((F17) Its old holder's first delivery waiting from a new depot too: the captor's lane runs as any new one.)
                _state.SeaLanes?.SourceChanged.Remove(id);
                _state.SeaLanes?.SourceChangedTo.Remove(id);
            }
            foreach (TaskForce convoy in _state.TaskForces.Where(t => t.Convoy != null && t.SideId != captor).ToList())
            {
                Convoy c = convoy.Convoy;
                if (place.Contains(c.FromBaseId) && !convoy.AtSea && place.Contains(convoy.PortId))
                {
                    // (0.25, Batch 10) Its ships in the loss log, when ours.
                    foreach (Hull ship in convoy.Ships)
                        CampaignLogs.ShipLost(_state, _catalog, convoy, ship, $"Lost in port when {target.name} fell", target.name);
                    Gone(convoy, lost: true);
                    _state.TaskForces.Remove(convoy);
                    _state.Tell(convoy.SideId, $"{convoy.Name} was lost in port at {target.name}.", MessageKind.Supply, MessageLevel.Notice, _state.Position(target));
                    continue;
                }
                if (!convoy.AtSea && place.Contains(convoy.PortId))
                {
                    // Unloading there (or waiting there for a depot): it puts to sea for home at once.
                    Home(convoy, keepCargo: true);
                    continue;
                }
                if (c.Waiting)
                {
                    // Making for the port taken, to wait there: for another (Home, as there is still no depot; or a depot, if one is).
                    if (place.Contains(c.ToBaseId))
                        Home(convoy, keepCargo: true);
                    continue;
                }
                // ((Rework P8, package R2; my call, told to him: "a convoy whose destination has fallen reroutes or turns home") A troop convoy
                // bound for the port taken: on for the next of its entry's ports its side holds, else home with nothing lost, its division to
                // sail again at the next due (the count it took given back).
                if (c.Troops && c.Phase == ConvoyPhase.Outbound && place.Contains(c.ToBaseId))
                {
                    SendTroopsOn(convoy, NextTroopPort(convoy, c.ToBaseId));
                    continue;
                }
                if (c.Phase == ConvoyPhase.Outbound && place.Contains(c.ToBaseId))
                {
                    string name = convoy.Name;
                    // (Waiting: told by Wait.)
                    if (Home(convoy, keepCargo: true) && !c.Waiting)
                        _state.Tell(convoy.SideId, $"{name}: {target.name} has fallen; turning back for {_state.Base(c.FromBaseId).name} with its cargo.",
                            MessageKind.Supply, MessageLevel.Notice, convoy.Position, convoy.Id);
                }
                else if (place.Contains(c.FromBaseId) && (c.Phase == ConvoyPhase.Returning || convoy.AtSea))
                {
                    // At sea: the nearest depot of its side becomes its home (Home, on its way back; now, if it is heading there).
                    if (c.Phase == ConvoyPhase.Returning)
                        Home(convoy, keepCargo: true);
                    else if (DepotsOf(convoy.SideId).OrderBy(d => GeoPoint.DistanceNm(_state.Position(d), convoy.Position)).FirstOrDefault() is BaseDefinition home)
                    {
                        // (0.25, audit F49: it kept "Convoy 7: Cam Ranh Bay to Tsoying" until it unloaded, unsaid) Renamed, and told.
                        string name = convoy.Name;
                        c.FromBaseId = home.id;
                        Name(convoy);
                        _state.Tell(convoy.SideId, $"{name}: {target.name} has fallen; {home.name} is the convoy's depot now, where it goes home once it has unloaded.",
                            MessageKind.Supply, MessageLevel.Routine, convoy.Position, convoy.Id);
                    }
                    else
                        _state.Tell(convoy.SideId, $"{convoy.Name}: {target.name} has fallen and no depot of ours is left; once it has unloaded, the convoy waits in port until one is ours again.",
                            MessageKind.Supply, MessageLevel.Notice, convoy.Position, convoy.Id);
                }
            }
            // A depot of the captor's again (its own, retaken): its convoys waiting for one sail for the nearest now.
            if (place.Any(id => _state.IsDepot(_state.Base(id))))
                foreach (TaskForce convoy in _state.TaskForces.Where(t => t.Convoy != null && t.Convoy.Waiting && t.SideId == captor).ToList())
                    Home(convoy, keepCargo: true);
            foreach (string id in place)
            {
                // (A base's supply limits were its old holder's: gone with it, LaneFlow.LimitsOf.)
                _state.SeaLanes?.Limits.Remove(id);
            }
        }
    }
}
