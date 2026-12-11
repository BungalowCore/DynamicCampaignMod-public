using System;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (1.0.1 package 5, item 13) In the tutorial (campaign.json "tutorial")
    // the player's ammunition never runs out: every base his side holds keeps at least Plenty of every supply class and PlentyFuelT of ship and
    // jet fuel, topped up at each step of the campaign (Supply.Update) and as the campaign is loaded, so no arming, rearming or refit there is
    // refused by stock, whatever another mod does to the aircraft's or ships' files (a lesson blocked at Sinop by an AIM-9M read as a SAM).
    // Nothing in any other campaign; a few bases a step.
    internal static class TutorialStocks
    {
        public const int Plenty = 999;
        public const double PlentyFuelT = 50000;

        public static bool On(CampaignState state) => state?.Definition?.tutorial == true;

        public static void Keep(CampaignState state)
        {
            if (!On(state) || state.PlayerSideId == null)
                return;
            foreach (BaseDefinition b in state.Definition.bases)
            {
                string owner = state.OwnerOf(b.id);
                if (owner == null || !state.IsPlayerSide(owner))
                    continue;
                BaseStock stock = state.StockOf(b.id);
                foreach (SupplyClass c in Enum.GetValues(typeof(SupplyClass)))
                    if (c != SupplyClass.None && stock.AmmoOf(SupplyClasses.Key(c)) < Plenty)
                        stock.Ammo[SupplyClasses.Key(c)] = Plenty;
                stock.ShipFuelT = Math.Max(stock.ShipFuelT, PlentyFuelT);
                stock.JetFuelT = Math.Max(stock.JetFuelT, PlentyFuelT);
            }
        }
    }
}
