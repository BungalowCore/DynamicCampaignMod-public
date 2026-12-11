using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework F2b) What the player keeps of a base when its commander runs it, pure:
    // - the reserve (the player's choice): per base, DefaultReserve of its full stock (CampaignState.
    //   TargetOf) of each weapon and of aviation fuel, never armed below by its commander (Usable, Affords: AI/BaseCommand plans and arms by
    //   them; the player's own launches, alert lines and reliefs draw on the whole stock as before);
    // - his own settings (a supply slider or priority set by the player is kept even on Automatic, shown with a lock, until he hands
    //   that setting back to the commander): the weapons and fuel sliders (LaneFlow.SetLimits) and the supply priority, each locked once the
    //   player sets it (PlayerSetsLimits, PlayerSetsPriority: the Logistics panel's steppers and buttons), handed back by LetCommanderSet. On
    //   Automatic, its commander sets the unlocked ones by threat (AI/BaseCommand.Settings: the priority as the side AI's Prioritise, the
    //   sliders by it, SliderFor).
    internal static class BaseOrders
    {
        public const double DefaultReserve = 0.25, ReserveStep = 0.05;
        public const string Weapons = "weapons", Fuel = "fuel", Priority = "priority";
        // (It sets the unlocked sliders by threat: High 100 %, Medium 75 %, Low 50 %) What its commander asks of the
        // lane for a base at each priority: threatened or staging (High) all it can hold, the others MiddleShare, the far rear RearShare.
        public const double MiddleShare = 0.75, RearShare = 0.5;

        public static CommandNode NodeOf(CampaignState state, string baseId) => state.Command?.NodeOfBase(baseId);

        public static double ReserveOf(CampaignState state, string baseId) => NodeOf(state, baseId)?.Reserve ?? 0;

        // The reserve set (0 to 1, by ReserveStep), for the base's node; false with none.
        public static bool SetReserve(CampaignState state, string baseId, double share)
        {
            CommandNode node = NodeOf(state, baseId);
            if (node == null)
                return false;
            node.Reserve = Math.Max(0, Math.Min(1, Math.Round(share / ReserveStep) * ReserveStep));
            node.OutTold.Clear();
            return true;
        }

        // What its commander may arm aircraft from: the base's stock less the reserve (each weapon class's share of its full stock, rounded up;
        // aviation fuel's), never below nothing. A class its full stock doesn't list keeps no reserve.
        public static BaseStock Usable(CampaignState state, string baseId)
        {
            BaseStock stock = state.StockOf(baseId);
            double share = ReserveOf(state, baseId);
            if (share <= 0)
                return stock;
            BaseStock full = state.TargetOf(baseId);
            var usable = new BaseStock { BaseId = baseId, ShipFuelT = Math.Max(0, stock.ShipFuelT - share * full.ShipFuelT), JetFuelT = Math.Max(0, stock.JetFuelT - share * full.JetFuelT) };
            foreach (var ammo in stock.Ammo)
                usable.Ammo[ammo.Key] = Math.Max(0, ammo.Value - (int)Math.Ceiling(share * full.AmmoOf(ammo.Key)));
            return usable;
        }

        // Whether its commander may arm `count` of a type in a loadout at the base without going below the reserve.
        public static bool Affords(CampaignState state, IUnitCatalog catalog, string baseId, string unitIni, string loadoutName, int count)
        {
            LoadoutSpec loadout = catalog.Aircraft(unitIni)?.Loadout(loadoutName);
            return loadout != null && Logistics.CanArm(Usable(state, baseId), catalog, loadout, count) >= count;
        }

        // --- The player's own settings ---------------------------------------------------------------------------

        public static bool Locked(CampaignState state, string baseId, string setting) => NodeOf(state, baseId)?.Locked.Contains(setting) == true;

        private static void Lock(CampaignState state, string baseId, string setting)
        {
            if (NodeOf(state, baseId) is CommandNode node && !node.Locked.Contains(setting))
                node.Locked.Add(setting);
        }

        // The player moves a slider: set (LaneFlow.SetLimits), and each one he changed is his now. Null, or why not.
        public static string PlayerSetsLimits(CampaignState state, LaneFlow flow, string baseId, double weapons, double fuel)
        {
            SupplyLimits was = flow.LimitsOf(baseId);
            string refused = flow.SetLimits(baseId, weapons, fuel);
            if (refused != null)
                return refused;
            if (Math.Abs(was.Weapons - weapons) > 1e-9)
                Lock(state, baseId, Weapons);
            if (Math.Abs(was.Fuel - fuel) > 1e-9)
                Lock(state, baseId, Fuel);
            return null;
        }

        // The player picks the supply priority: set, and his.
        public static void PlayerSetsPriority(CampaignState state, LaneFlow flow, string baseId, SupplyPriority priority)
        {
            state.SupplyPriorities[baseId] = priority;
            Lock(state, baseId, Priority);
            flow?.Invalidate();
        }

        // ("Let the commander set it") A setting handed back: its commander sets it again at its next round (while on Automatic).
        public static void LetCommanderSet(CampaignState state, string baseId, string setting) => NodeOf(state, baseId)?.Locked.Remove(setting);

        // The slider its commander sets for a base at a priority: High 100 %, Medium MiddleShare, Low RearShare.
        public static double SliderFor(SupplyPriority priority) => priority switch
        {
            SupplyPriority.High => 1,
            SupplyPriority.Low => RearShare,
            _ => MiddleShare,
        };

        public static string Describe(string setting) => setting switch
        {
            Weapons => "Weapons asked",
            Fuel => "Fuel asked",
            _ => "Supply priority",
        };

        public static IEnumerable<string> Settings => new[] { Weapons, Fuel, Priority };

        // ("Shown with a lock") The Logistics panel's line under a base's sliders: "Locked, set by you: weapons asked, supply priority. ..." while
        // its commander runs it, "Set by you: ..." under the player's direct control; null with none of his.
        public static string LockNote(CampaignState state, string baseId)
        {
            CommandNode node = NodeOf(state, baseId);
            if (node == null || node.Locked.Count == 0)
                return null;
            string which = string.Join(", ", Settings.Where(node.Locked.Contains).Select(s => Describe(s).ToLowerInvariant()));
            return state.Command.Automatic(node)
                ? $"Locked, set by you: {which}. Its commander sets the rest; the base's Command tab hands them back."
                : $"Set by you: {which} (kept when its commander runs the base).";
        }
    }
}
