using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N5, strikes on depots hit twice: weight >= 200, stock 10 % x min(1, w/1000),
    // output -25 % for 2 days to 75 %) What an air strike on a base does to its supplies, on top of what Sim/BaseStrikes does to its runway,
    // its parked aircraft and its ships in port. The weight w is the strike's (BaseStrikes: the warhead Power of all that got through its SAM
    // sites, the same scale as its FullPower 1000; one 1985 Mk 82 28, a Tomahawk 64, an AGM-86C 70, an AS-4 or SS-N-3 95):
    // - a strike of MinWeight or more counts (a lone fighter's pair of bombs doesn't);
    // - it destroys StockShare(w) of the stock of each base of its place (Invasions.Place: the base and the field or port beside it): up to
    //   StockShareMost (10 %) at w = BaseStrikes.FullPower, less in proportion below. At depots and at the bases their lanes supply alike;
    //   a base's intake from its lane is unchanged (only the stock);
    // - each depot of its place (CampaignState.IsDepot: a depot its own side holds) has its output to every lane it feeds cut by
    //   CutPerStrike (25 %) for CutHours (2 days) from the strike, the strikes stacking up to MostStrikes (75 %): a strike on a depot cut
    //   so far already replaces the cut that ends first (it is extended). LaneFlow carries (1 - cut) of what each of its lanes would carry,
    //   and its lanes' capacity, and so their strain, shows it. Repair is the cuts running out one by one (RepairedAt: the last).
    // (N5) The stock at most StockShareMost a place in a strike window (BaseStrikes.Window, 24 h), as its runway and its
    // parked aircraft: two strikes of 1,000 within it destroy 10 % in all, not 19 % (BaseStrikeWindow.StockHit). 10 % of all its stock, the
    // attacker told the tonnes. Saved in LaneState.DepotDamage, for the holder struck (a capture leaves the damage behind). The AI defends a
    // depot of its own attacked within DefendHours, any attack (Attacked: one shot down or too light too), Commander.DefendDepots.
    internal static class DepotStrikes
    {
        public const double MinWeight = 200, StockShareMost = 0.10, CutPerStrike = 0.25, CutHours = 48, DefendHours = 72;
        public const int MostStrikes = 3;

        public static double CutMost => CutPerStrike * MostStrikes;

        // Whether a strike of this weight counts (stock and output).
        public static bool Counts(double weight) => weight >= MinWeight;

        // The share of a place's stock a strike of this weight destroys: StockShareMost x min(1, w / FullPower), none below MinWeight.
        public static double StockShare(double weight) => Counts(weight) ? StockShareMost * Math.Min(1, weight / BaseStrikes.FullPower) : 0;

        // A depot's damage record that counts now (its holder's), else null.
        public static DepotDamage DamageOf(CampaignState state, string depotId) =>
            depotId != null && state.SeaLanes.DepotDamage.TryGetValue(depotId, out DepotDamage damage) && damage.SideId == state.OwnerOf(depotId) ? damage : null;

        // The strikes whose cut still runs on a depot.
        public static int StrikesOn(CampaignState state, string depotId) => DamageOf(state, depotId)?.Until.Count(u => u > state.Now) ?? 0;

        // A depot's output cut now (0-CutMost).
        public static double CutOf(CampaignState state, string depotId) => Math.Min(CutMost, CutPerStrike * StrikesOn(state, depotId));

        // When a depot's output is whole again (its last cut ends); null when it isn't cut.
        public static DateTime? RepairedAt(CampaignState state, string depotId)
        {
            List<DateTime> running = DamageOf(state, depotId)?.Until.Where(u => u > state.Now).ToList();
            return running == null || running.Count == 0 ? (DateTime?)null : running.Max();
        }

        // A strike that counted on a depot: its cut added (the one ending first replaced at MostStrikes). The cut now. ((Rework G7) `hours`: how long this cut lasts,
        // CutHours unless said; an oil refinery's four days, Sim/LandSites.)
        public static double Hit(CampaignState state, BaseDefinition depot, double hours = CutHours)
        {
            string holder = state.OwnerOf(depot.id);
            if (!state.SeaLanes.DepotDamage.TryGetValue(depot.id, out DepotDamage damage) || damage.SideId != holder)
                state.SeaLanes.DepotDamage[depot.id] = damage = new DepotDamage { SideId = holder };
            damage.Until.RemoveAll(u => u <= state.Now);
            damage.Until.Sort();
            while (damage.Until.Count >= MostStrikes)
                damage.Until.RemoveAt(0);
            damage.Until.Add(state.Now.AddHours(hours));
            damage.LastHit = state.Now;
            return CutOf(state, depot.id);
        }

        // (N5) An attack on a depot that didn't count (shot down to the last, or under MinWeight): no cut, but its
        // LastHit, which starts the AI's defence of it (StruckLately).
        public static void Attacked(CampaignState state, BaseDefinition depot)
        {
            string holder = state.OwnerOf(depot.id);
            if (!state.SeaLanes.DepotDamage.TryGetValue(depot.id, out DepotDamage damage) || damage.SideId != holder)
                state.SeaLanes.DepotDamage[depot.id] = damage = new DepotDamage { SideId = holder };
            damage.LastHit = state.Now;
        }

        // Records that count for nothing any more forgotten: their cuts over and the AI's defence over (DefendHours), or the depot changed
        // hands. (Each step, from LaneFlow.Update: the save keeps only what still matters.)
        public static void Tidy(CampaignState state)
        {
            foreach (var entry in state.SeaLanes.DepotDamage.ToList())
            {
                entry.Value.Until.RemoveAll(u => u <= state.Now);
                if (entry.Value.SideId != state.OwnerOf(entry.Key) || entry.Value.Until.Count == 0 && (state.Now - entry.Value.LastHit).TotalHours >= DefendHours)
                    state.SeaLanes.DepotDamage.Remove(entry.Key);
            }
        }

        // Whether a side's depot was attacked within DefendHours (the AI's defence of it: Commander.DefendDepots).
        public static bool StruckLately(CampaignState state, string depotId) =>
            DamageOf(state, depotId) is DepotDamage damage && damage.LastHit != default && (state.Now - damage.LastHit).TotalHours < DefendHours;

        // A stock's tonnes (its weapons at their supply class's tonnes a round, and its fuel).
        public static double TonnesOf(IUnitCatalog catalog, BaseStock stock) =>
            stock.ShipFuelT + stock.JetFuelT + stock.Ammo.Where(e => e.Value > 0).Sum(e => e.Value * TonsPerRound(catalog, e.Key));

        private static double TonsPerRound(IUnitCatalog catalog, string key) =>
            SupplyClasses.TonsPerRound(SupplyClasses.OfKey(SupplyClasses.KeyFor(catalog, key) ?? ""));

        // `share` of a stock destroyed: its fuel exactly, each weapon's rounds rounded up or down by chance for the fraction (seeded by the
        // strike's draws). The tonnes destroyed.
        public static double Destroy(IUnitCatalog catalog, BaseStock stock, double share, Random rng)
        {
            if (!(share > 0))
                return 0;
            share = Math.Min(1, share);
            double tonnes = 0;
            foreach (string key in stock.Ammo.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
            {
                int have = stock.AmmoOf(key);
                if (have <= 0)
                    continue;
                double exact = have * share;
                int n = Math.Min(have, (int)Math.Floor(exact) + (rng.NextDouble() < exact - Math.Floor(exact) ? 1 : 0));
                if (n <= 0)
                    continue;
                stock.Add(key, -n);
                tonnes += n * TonsPerRound(catalog, key);
            }
            double ship = stock.ShipFuelT * share, jet = stock.JetFuelT * share;
            stock.ShipFuelT -= ship;
            stock.JetFuelT -= jet;
            return tonnes + ship + jet;
        }

        // "DEPOT OUTPUT −50 % until 5 Jun 02:00Z" (the chip on the base screen), or null when its output isn't cut.
        public static string Chip(CampaignState state, BaseDefinition b)
        {
            BaseDefinition depot = DepotOfPlace(state, b);
            return depot != null && RepairedAt(state, depot.id) is DateTime until
                ? $"DEPOT OUTPUT −{CutOf(state, depot.id) * 100:0} % until {TimeText.At(until, state.Now)}" : null;
        }

        // "Yokosuka depot struck: its output −50 % until 5 Jun 02:00Z" (a lane's tooltip, the base screen chip's), or null.
        public static string Cause(CampaignState state, string depotId)
        {
            BaseDefinition depot = state.Base(depotId);
            return depot != null && RepairedAt(state, depotId) is DateTime until
                ? $"{depot.name} depot struck: its output −{CutOf(state, depotId) * 100:0} % until {TimeText.At(until, state.Now)}" : null;
        }

        // The depot of a base's place (it, or the port or field beside it), if any.
        public static BaseDefinition DepotOfPlace(CampaignState state, BaseDefinition b)
        {
            if (b == null)
                return null;
            foreach (BaseDefinition x in new[] { b, state.Definition.ColocatedPort(b), state.Definition.ColocatedAirfield(b) })
                if (x != null && state.IsDepot(x))
                    return x;
            return null;
        }
    }
}
