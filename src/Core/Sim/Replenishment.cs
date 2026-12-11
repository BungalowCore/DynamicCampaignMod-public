using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Replenishment ships (0.22: conventional groups were on a 5,000 nm leash; replenishment ships
    // take from a base's stockpile and give to fleets at sea like merge/follow; the player manages everything,
    // fuel and ammunition, player only):
    // - a class campaign.json lists under "replenishment" (the US Navy's Sacramento AOE, the T2 oiler, the Kilauea AE) carries
    //   a load for other ships (Hull.Cargo): fuel and weapons up to its fuelT and ammoT (weapons weighed as supply weighs
    //   them, Data/SupplyClass); bought in the Shipyard panel like any ship;
    // - in a friendly port, once berthed, it loads every hour (Load: LoadTPerHour of each) from the port's stock, never
    //   taking it below ReserveShare of what the base should hold; its weapons in the mix the port has to spare;
    // - at sea, on the player's order ("Replenish <group>", the right-click menu on another of our groups at sea, as Follow
    //   and Merge: Missions.Replenish), its group sails to the other and keeps alongside (Missions.AlongsideNm); within
    //   Missions.MeetNm, every hour, its ships give the other's what they lack, as a port would (Logistics.SupplyShips, from the
    //   loads: fuel, weapons, and carriers' magazines, Sim/CarrierWings), until they are full or its loads have nothing they
    //   need; then the mission is over (told) and it holds there for orders;
    // - the AI never orders nor uses one (its economy went with P2; the game master's arrivals are drawn from the templates, AI/Cast).
    internal static class Replenishment
    {
        public const double ReserveShare = 0.5, LoadTPerHour = 1000;

        // A class's load when full (campaign.json "replenishment"), null for one that is no replenishment ship.
        public static ReplenishmentDefinition Capacity(CampaignDefinition definition, string unitIni) =>
            definition?.replenishment != null && unitIni != null && definition.replenishment.TryGetValue(unitIni, out ReplenishmentDefinition r) ? r : null;

        public static bool Carrier(CampaignDefinition definition, string unitIni) => Capacity(definition, unitIni) != null;

        // A group's replenishment ships.
        public static List<Hull> ShipsOf(CampaignDefinition definition, TaskForce taskForce) =>
            taskForce.Ships.Where(s => Carrier(definition, s.UnitIni)).ToList();

        // The weight of a load's weapons (t).
        public static double AmmoTonnes(BaseStock cargo) =>
            cargo == null ? 0 : cargo.Ammo.Where(e => e.Value > 0).Sum(e => e.Value * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key)));

        // Whether a group's replenishment ships carry anything at all.
        public static bool Loaded(CampaignDefinition definition, TaskForce taskForce) =>
            ShipsOf(definition, taskForce).Any(s => s.Cargo != null && !s.Cargo.IsEmpty);

        // "12,400 t of fuel, 1,350 t of weapons (40 surface-to-air missiles, ...)" (empty: "empty").
        public static string Describe(BaseStock cargo, ReplenishmentDefinition full)
        {
            if (cargo == null || cargo.IsEmpty)
                return "empty";
            var parts = new List<string>();
            if (full == null || full.fuelT > 0)
                parts.Add($"{cargo.ShipFuelT:N0}{(full != null ? $" of {full.fuelT:N0}" : "")} t of fuel");
            if (full == null || full.ammoT > 0)
            {
                List<string> rounds = cargo.Ammo.Where(e => e.Value > 0).OrderByDescending(e => e.Value * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key)))
                    .Take(4).Select(e => $"{e.Value:N0} {SupplyClasses.Lower(SupplyClasses.OfKey(e.Key))}").ToList();
                parts.Add($"{AmmoTonnes(cargo):N0}{(full != null ? $" of {full.ammoT:N0}" : "")} t of weapons" + (rounds.Count > 0 ? $" ({string.Join(", ", rounds)})" : ""));
            }
            return string.Join(", ", parts);
        }

        // An hour's loading in port (Logistics.Update, once berthed): each of the group's replenishment ships takes from the
        // port's stock up to its load, LoadTPerHour of fuel and as much of weapons at most, never taking the stock below
        // ReserveShare of what the base should hold; its weapons in proportion to what the port has to spare of each class (by
        // weight). Whether anything was loaded, and the ships that finished loading (now full, or the port has no more to spare).
        public static (bool Loaded, List<Hull> Done) Load(CampaignState state, TaskForce taskForce)
        {
            var done = new List<Hull>();
            bool any = false;
            if (taskForce.AtSea || state.OwnerOf(taskForce.PortId) != taskForce.SideId)
                return (false, done);
            BaseStock stock = state.StockOf(taskForce.PortId), target = state.TargetOf(taskForce.PortId);
            foreach (Hull ship in ShipsOf(state.Definition, taskForce))
            {
                ReplenishmentDefinition full = Capacity(state.Definition, ship.UnitIni);
                ship.Cargo = ship.Cargo ?? new BaseStock();
                bool loaded = false;
                double fuel = Math.Min(Math.Min(full.fuelT - ship.Cargo.ShipFuelT, LoadTPerHour), stock.ShipFuelT - ReserveShare * target.ShipFuelT);
                if (fuel >= 1)
                {
                    stock.ShipFuelT -= fuel;
                    ship.Cargo.ShipFuelT += fuel;
                    loaded = true;
                }
                double room = Math.Min(full.ammoT - AmmoTonnes(ship.Cargo), LoadTPerHour);
                List<(string Key, int Rounds)> spare = Spare(stock, target);
                if (room > 0 && spare.Count > 0)
                {
                    double spareT = spare.Sum(e => e.Rounds * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key)));
                    double share = Math.Min(1, room / spareT);
                    foreach (var (key, rounds) in spare)
                    {
                        int take = (int)Math.Floor(rounds * share);
                        if (take <= 0)
                            continue;
                        stock.Add(key, -take);
                        ship.Cargo.Add(key, take);
                        room -= take * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(key));
                        loaded = true;
                    }
                    // (What the shares' rounding left: whole rounds that still fit, the lightest first.)
                    foreach (var (key, _) in Spare(stock, target).OrderBy(e => SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key))))
                    {
                        double weight = SupplyClasses.TonsPerRound(SupplyClasses.OfKey(key));
                        int take = Math.Min(Spare(stock, target).Where(e => e.Key == key).Select(e => e.Rounds).FirstOrDefault(), (int)Math.Floor(room / weight + 1e-9));
                        if (take <= 0)
                            continue;
                        stock.Add(key, -take);
                        ship.Cargo.Add(key, take);
                        room -= take * weight;
                        loaded = true;
                    }
                }
                any |= loaded;
                if (loaded && !Room(state, ship, stock, target))
                    done.Add(ship);
            }
            return (any, done);
        }

        // (0.22 R4: a few supply ships for the blue side, two at Darwin and one at Pearl) A replenishment ship's whole load,
        // for one that starts loaded (campaign.json "cargo": "full", StateFactory): its class's fuelT of fuel, and its ammoT of
        // weapons in the mix of one load of each ship type its side sails (by supply class, weighed as supply weighs them; not the
        // replenishment ships' own), whole rounds.
        public static BaseStock Full(CampaignState state, IUnitCatalog catalog, Hull ship)
        {
            ReplenishmentDefinition full = Capacity(state.Definition, ship.UnitIni);
            var cargo = new BaseStock { ShipFuelT = full?.fuelT ?? 0 };
            string side = state.TaskForces.FirstOrDefault(t => t.Ships.Contains(ship))?.SideId;
            if (full == null || full.ammoT <= 0 || side == null)
                return cargo;
            var mix = new BaseStock();
            foreach (string type in state.TaskForces.Where(t => t.SideId == side && t.Convoy == null).SelectMany(t => t.Ships).Select(s => s.UnitIni)
                         .Distinct().Where(u => !Carrier(state.Definition, u)))
                foreach (var supply in SupplyClasses.ByClass(catalog, catalog.Ship(type).Ammo))
                    mix.Add(supply.Key, supply.Value);
            double mixT = AmmoTonnes(mix);
            if (mixT <= 0)
                return cargo;
            double share = full.ammoT / mixT;
            foreach (var entry in mix.Ammo.Where(e => e.Value > 0).ToList())
                if ((int)Math.Floor(entry.Value * share) is int rounds && rounds > 0)
                    cargo.Add(entry.Key, rounds);
            return cargo;
        }

        // (0.22 R4: a warning when the supply ships won't take from the port) Why a replenishment ship of a group in port
        // isn't loading: not full, and the port has nothing to spare above ReserveShare of what it should hold of what it lacks
        // (its fuel, its weapons, or both); null when it is loading, full, or at sea. "the port keeps half its stock in reserve
        // (fuel 42 % of target, weapons 38 %)".
        public static string Waiting(CampaignState state, TaskForce taskForce, Hull ship)
        {
            ReplenishmentDefinition full = Capacity(state.Definition, ship.UnitIni);
            // (Once berthed, as it loads: Logistics.BerthHours.)
            if (full == null || taskForce.AtSea || state.OwnerOf(taskForce.PortId) != taskForce.SideId || (state.Now - taskForce.InPortSince).TotalHours < Logistics.BerthHours)
                return null;
            BaseStock stock = state.StockOf(taskForce.PortId), target = state.TargetOf(taskForce.PortId);
            BaseStock cargo = ship.Cargo ?? new BaseStock();
            bool wantsFuel = full.fuelT - cargo.ShipFuelT >= 1, wantsAmmo = full.ammoT - AmmoTonnes(cargo) > 1e-6;
            bool fuelHeld = wantsFuel && stock.ShipFuelT - ReserveShare * target.ShipFuelT < 1;
            bool ammoHeld = wantsAmmo && !Spare(stock, target).Any(e => SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key)) <= full.ammoT - AmmoTonnes(cargo) + 1e-9);
            // (Held for one, loading the other: still loading.)
            if (!fuelHeld && !ammoHeld || fuelHeld && wantsAmmo && !ammoHeld || ammoHeld && wantsFuel && !fuelHeld)
                return null;
            double targetT = target.Ammo.Where(e => SupplyClasses.IsClassKey(e.Key) && e.Value > 0).Sum(e => e.Value * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key)));
            double heldT = target.Ammo.Where(e => SupplyClasses.IsClassKey(e.Key) && e.Value > 0)
                .Sum(e => Math.Min(stock.AmmoOf(e.Key), e.Value) * SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key)));
            var shares = new List<string>();
            if (fuelHeld)
                shares.Add($"fuel {(target.ShipFuelT > 0 ? stock.ShipFuelT / target.ShipFuelT : 0):P0} of target");
            if (ammoHeld)
                shares.Add($"weapons {(targetT > 0 ? heldT / targetT : 0):P0}{(fuelHeld ? "" : " of target")}");
            return $"the port keeps half its stock in reserve ({string.Join(", ", shares)})";
        }

        // What a port can spare of each supply class: what it holds above ReserveShare of what it should hold.
        private static List<(string Key, int Rounds)> Spare(BaseStock stock, BaseStock target) =>
            stock.Ammo.Where(e => SupplyClasses.IsClassKey(e.Key))
                .Select(e => (e.Key, Math.Max(0, e.Value - (int)Math.Ceiling(ReserveShare * target.AmmoOf(e.Key)))))
                .Where(e => e.Item2 > 0).ToList();

        // Whether the port has more to spare that the ship has room for (fuel; a round of a class it can spare that still fits).
        private static bool Room(CampaignState state, Hull ship, BaseStock stock, BaseStock target)
        {
            ReplenishmentDefinition full = Capacity(state.Definition, ship.UnitIni);
            bool fuel = full.fuelT - ship.Cargo.ShipFuelT >= 1 && stock.ShipFuelT - ReserveShare * target.ShipFuelT >= 1;
            double room = full.ammoT - AmmoTonnes(ship.Cargo);
            bool ammo = Spare(stock, target).Any(e => SupplyClasses.TonsPerRound(SupplyClasses.OfKey(e.Key)) <= room + 1e-9);
            return fuel || ammo;
        }
    }
}
