using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Tankers (0.22 R5: a KC-10 at Tokyo, working the same way
    // as the supply ships but only to refuel aircraft, also buyable as an aircraft under admiral rank):
    // - an aircraft type campaign.json lists under "tankers" (the KC-10A Extender: 90 t to give) carries a load of jet fuel for our
    //   other flights (Airframe.TankerFuelT on the ground, Flight.TankerFuelT in the air), on top of its own tanks (Flight.FuelNm,
    //   from its loadout as any aircraft's), which it never gives away: its own reserve to get home is untouched;
    // - on the ground at a field its side holds, it loads every hour (Load: LoadTPerHour) from the field's jet fuel, never taking
    //   the stock below Replenishment.ReserveShare (half) of what the field should hold, as the replenishment ships do in port; one
    //   that can't load says so once (Waiting; Logistics.LoadTankers), and the air operations panel says so while it waits;
    // - in the air, on the player's order: Refuel <flight> (Missions.Refuel: the right-click menu on another flight of ours, or the
    //   MISSION panel; "Refuel from <tanker>" the other way round sends the tanker) meets it (Missions.Refuel: the flight turns to meet
    //   it, or is caught on its course, Missions.Intercept) and, within MeetNm, fills its tanks
    //   from the load (Give), then holds there; a Tanker station (Missions.TankerStation, the MISSION panel, a click on the map) orbits
    //   a point as a combat air patrol does and, while on station, fills any flight of ours below TopUpShare of its fuel that comes
    //   within ServeNm of the point (on its way out or home), keeping back what it has promised the flights sent to it (0.25, audit
    //   F06: Missions.KeepT);
    // - once its load is given (below EmptyT) it flies home; at its own bingo it goes home as any flight (AirOperations.IsBingo);
    //   what it didn't give comes back with it to its airframes (AirOperations.Land);
    // - any flight of ours takes fuel, whatever its service (the KC-10 has a boom and a drogue: Navy aircraft too); not a transport
    //   (it refuels at the fields it flies to) nor another tanker; carriers' air wings aren't campaign flights (they fly only in battle,
    //   where the game's own aerial refuelling serves them);
    // - in battle (Battles): it isn't drawn into one it isn't in the contact of, makes no sortie off its field into one, and doesn't
    //   keep one going (BattleExit.EnemyGone); its sensors are an ordinary aircraft's (Intel/Detection: SensorProfile.Aircraft);
    // - the AI never orders nor flies one (it orders nothing since P2; AI/Commander.LoadoutFor).
    internal static class Tankers
    {
        // Loading on the ground (t an hour); refuelling alongside within MeetNm (the game's KC-10 SupplyRange, 5 miles); a station
        // serves flights within ServeNm of its point, below TopUpShare of their fuel; a load below EmptyT is empty; less than
        // MinT isn't worth a transfer.
        public const double LoadTPerHour = 60, MeetNm = 5, ServeNm = 20, TopUpShare = 0.9, EmptyT = 0.5, MinT = 0.1;

        // A type's load when full (campaign.json "tankers"), null for one that is no tanker.
        public static TankerDefinition Capacity(CampaignDefinition definition, string unitIni) =>
            definition?.tankers != null && unitIni != null && definition.tankers.TryGetValue(unitIni, out TankerDefinition t) ? t : null;

        public static bool IsTanker(CampaignDefinition definition, string unitIni) => Capacity(definition, unitIni) != null;

        // "62 of 90 t of fuel to give" ("empty" below EmptyT).
        public static string Describe(double loadT, TankerDefinition full) =>
            loadT < EmptyT ? "empty" : $"{loadT:N0}{(full != null ? $" of {full.fuelT:N0}" : "")} t of fuel to give";

        // A flight's fuel in tonnes for each nm of its range: its aircraft's loadout fuel over the range it flies full.
        public static double TonnesPerNm(IUnitCatalog catalog, Flight flight)
        {
            if (flight.MaxFuelNm <= 0 || flight.Airframes.Count == 0)
                return 0;
            LoadoutSpec loadout = catalog.Aircraft(flight.UnitIni).Loadout(flight.LoadoutName);
            return flight.Airframes.Count * loadout.FuelKg / 1000 / flight.MaxFuelNm;
        }

        // What it takes to fill a flight's tanks (t).
        public static double NeedT(IUnitCatalog catalog, Flight flight) => Math.Max(0, flight.MaxFuelNm - flight.FuelNm) * TonnesPerNm(catalog, flight);

        // Why `tanker` can't fly a tanker's mission (not a tanker, nothing to give); null when it can.
        public static string TankerRefused(CampaignState state, Flight tanker)
        {
            if (tanker == null || !IsTanker(state.Definition, tanker.UnitIni))
                return $"{tanker?.Name ?? "That flight"} is no tanker.";
            if (tanker.TankerFuelT < EmptyT)
                return $"{tanker.Name} has no fuel to give: a tanker loads on the ground, from its airfield's jet fuel.";
            return null;
        }

        // Why `receiver` can't take fuel from `tanker` (not another flight of ours in the air, a tanker, a transport); null when it can.
        public static string ReceiverRefused(CampaignState state, Flight tanker, Flight receiver)
        {
            if (receiver == null || receiver == tanker || receiver.SideId != tanker.SideId || !state.Flights.Contains(receiver))
                return $"{tanker.Name}: only another flight of ours in the air can be refuelled.";
            if (IsTanker(state.Definition, receiver.UnitIni))
                return $"{receiver.Name} is a tanker itself.";
            if (Airlift.IsTransport(state.Definition, receiver.UnitIni))
                return $"{receiver.Name} is a transport: it refuels at the fields it flies to.";
            return null;
        }

        // Fills a flight's tanks from the tanker's load, as far as the load goes: the tonnes given. (0.25, audit F06) `keepT` of the load is
        // not given: what the tanker has promised other flights (Missions.KeepT).
        public static double Give(IUnitCatalog catalog, Flight tanker, Flight receiver, double keepT = 0)
        {
            double perNm = TonnesPerNm(catalog, receiver);
            double given = perNm <= 0 ? 0 : Math.Min(NeedT(catalog, receiver), tanker.TankerFuelT - Math.Max(0, keepT));
            if (given < MinT)
                return 0;
            tanker.TankerFuelT = Math.Max(0, tanker.TankerFuelT - given);
            receiver.FuelNm = Math.Min(receiver.MaxFuelNm, receiver.FuelNm + given / perNm);
            return given;
        }

        // An hour's loading on the ground (Logistics.Update): each tanker of a squadron at a field its side holds, not in the air,
        // takes up to LoadTPerHour from the field's jet fuel, up to its load, never taking the stock below ReserveShare of what the
        // field should hold. The tankers that are full now.
        public static List<(Squadron Squadron, Airframe Airframe)> Load(CampaignState state)
        {
            var full = new List<(Squadron, Airframe)>();
            if (state.Definition.tankers == null || state.Definition.tankers.Count == 0)
                return full;
            foreach (Squadron squadron in state.Squadrons.Where(s => state.OwnerOf(s.BaseId) == s.SideId))
                foreach (Airframe airframe in squadron.Airframes.Where(a => a.Status != AirframeStatus.Airborne))
                {
                    TankerDefinition load = Capacity(state.Definition, airframe.UnitIni);
                    if (load == null)
                        continue;
                    BaseStock stock = state.StockOf(squadron.BaseId), target = state.TargetOf(squadron.BaseId);
                    double t = Math.Min(Math.Min(load.fuelT - airframe.TankerFuelT, LoadTPerHour), stock.JetFuelT - Replenishment.ReserveShare * target.JetFuelT);
                    if (t < MinT)
                        continue;
                    stock.JetFuelT -= t;
                    airframe.TankerFuelT += t;
                    if (load.fuelT - airframe.TankerFuelT < MinT)
                    {
                        airframe.TankerFuelT = load.fuelT;
                        full.Add((squadron, airframe));
                    }
                }
            return full;
        }

        // Why a tanker on the ground isn't loading: not full, and its field has no jet fuel to spare above ReserveShare of what it
        // should hold; null when it is loading, full, in the air or at a field not ours. "the field keeps half its jet fuel in
        // reserve (42 % of target)".
        public static string Waiting(CampaignState state, Squadron squadron, Airframe airframe)
        {
            TankerDefinition load = Capacity(state.Definition, airframe.UnitIni);
            if (load == null || airframe.Status == AirframeStatus.Airborne || state.OwnerOf(squadron.BaseId) != squadron.SideId
                || load.fuelT - airframe.TankerFuelT < MinT)
                return null;
            BaseStock stock = state.StockOf(squadron.BaseId), target = state.TargetOf(squadron.BaseId);
            if (stock.JetFuelT - Replenishment.ReserveShare * target.JetFuelT >= MinT)
                return null;
            return $"the field keeps half its jet fuel in reserve ({(target.JetFuelT > 0 ? stock.JetFuelT / target.JetFuelT : 0):P0} of target)";
        }

        // A tanker flight taking off carries its airframes' loads; landing, it gives back what is left to them, shared equally.
        public static void TakeUp(Flight flight)
        {
            flight.TankerFuelT += flight.Airframes.Sum(a => a.TankerFuelT);
            foreach (Airframe a in flight.Airframes)
            {
                a.TankerFuelT = 0;
                a.TankerWaitTold = null;
            }
        }

        // (Each airframe's no more than its type holds.)
        public static void BringBack(CampaignDefinition definition, Flight flight)
        {
            if (flight.Airframes.Count == 0)
                return;
            foreach (Airframe a in flight.Airframes)
                a.TankerFuelT = Math.Min(Capacity(definition, a.UnitIni)?.fuelT ?? 0, a.TankerFuelT + flight.TankerFuelT / flight.Airframes.Count);
            flight.TankerFuelT = 0;
        }
    }
}
