using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (1.0.4: current saves are cleared of the supply issues caused by excessive submarine numbers and an AI
    // that didn't cover its lanes and didn't buy tonnage) A save from before 1.0.4 (LaneState.SupplyRepaired false), repaired once as it loads,
    // for the player's side, one rule for every campaign and both ways to play:
    // - its merchant fleet set to what its lanes need, when under it (his "Back to 100 %"; LaneFlow.Refill), free;
    // - each base it holds brought to StockShare (half, his "At least half") of its full stock (its target), weapon by weapon, ship fuel and
    //   aviation fuel; a limit he set under that (LaneFlow.LimitsOf) is kept; nothing above half is touched, the lanes bring the rest;
    // - every enemy submarine group at sea more than Cast.OpenOceanNm (600 nm) from each naval base its side holds taken off the map (his "All
    //   of them"; Cast.Withdraw: none in a contact waiting for him, named by an Admiralty order, or with a salvo in flight), at no cost or
    //   gain to anyone: no loss logged, no war will, no award;
    // - the record of his side's shipping sunk on the lanes forgotten (it weighs on their quality for Lanes.SinkingDays: with the boats gone
    //   the lanes recover at their own drift, Lanes.DriftPerHour).
    // Told to him in one line. Not in the tutorial's lessons (CampaignState.Lesson), nor with no player (the flag is set all the same).
    internal static class SupplyRepair
    {
        public const double StockShare = 0.5;
        // (For the tests: off, an older save loads as it was saved.)
        internal static bool On = true;

        // What was done, as told (null: nothing needed, or not a save to repair).
        public static string Run(CampaignState state, IUnitCatalog catalog, LaneFlow flow, Cast cast)
        {
            LaneState lanes = state.SeaLanes;
            if (lanes == null || lanes.SupplyRepaired)
                return null;
            lanes.SupplyRepaired = true;
            if (!On || !(state.PlayerSideId is string player) || state.Lesson != null)
                return null;
            var done = new List<string>();
            if (flow.Refill(player))
                done.Add("the merchant fleet is back at 100 % of what the lanes need");
            int bases = state.Definition.bases.Count(b => state.OwnerOf(b.id) == player && Restock(state, flow, b));
            if (bases > 0)
                done.Add($"{bases} base{(bases == 1 ? "" : "s")} restocked to {StockShare:P0} of {(bases == 1 ? "its" : "their")} full stock");
            int boats = cast == null ? 0 : FarSubmarines(state, catalog, player).Count(cast.Withdraw);
            if (boats > 0)
                done.Add($"{boats} enemy submarine group{(boats == 1 ? "" : "s")} far out in the ocean withdrawn");
            lanes.Sinkings.RemoveAll(s => s.SideId == player);
            flow.Invalidate();
            if (done.Count == 0)
                return null;
            string text = "Supply put right for a campaign begun before 1.0.4: " + string.Join("; ", done) + ".";
            state.Tell(player, text, MessageKind.Supply, MessageLevel.Notice);
            return text;
        }

        // A base's stock raised to StockShare of its target where under it (a limit of its holder under that kept). Whether anything rose.
        private static bool Restock(CampaignState state, LaneFlow flow, BaseDefinition b)
        {
            BaseStock target = state.TargetOf(b.id), stock = state.StockOf(b.id);
            SupplyLimits limits = flow.LimitsOf(b.id);
            double weapons = Math.Min(StockShare, limits.Weapons), fuel = Math.Min(StockShare, limits.Fuel);
            bool rose = false;
            foreach (var entry in target.Ammo)
            {
                int want = (int)Math.Ceiling(entry.Value * weapons - 1e-9);
                if (stock.AmmoOf(entry.Key) < want)
                {
                    stock.Ammo[entry.Key] = want;
                    rose = true;
                }
            }
            if (stock.ShipFuelT < target.ShipFuelT * fuel - 1e-6)
            {
                stock.ShipFuelT = target.ShipFuelT * fuel;
                rose = true;
            }
            if (stock.JetFuelT < target.JetFuelT * fuel - 1e-6)
            {
                stock.JetFuelT = target.JetFuelT * fuel;
                rose = true;
            }
            return rose;
        }

        // The enemy's submarine groups at sea far from every naval base their side holds, by id.
        internal static List<TaskForce> FarSubmarines(CampaignState state, IUnitCatalog catalog, string player)
        {
            var navalBases = new Dictionary<string, List<GeoPoint>>();
            List<GeoPoint> BasesOf(string side)
            {
                if (!navalBases.TryGetValue(side, out List<GeoPoint> points))
                    navalBases[side] = points = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == side)
                        .Select(state.Position).ToList();
                return points;
            }
            return state.TaskForces
                .Where(t => t.SideId != null && t.SideId != player && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(s => catalog.IsSubmarine(s.UnitIni))
                            && BasesOf(t.SideId).All(p => GeoPoint.DistanceNm(t.Position, p) > Cast.OpenOceanNm))
                .OrderBy(t => t.Id).ToList();
        }
    }
}
