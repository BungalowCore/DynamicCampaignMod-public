using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Map;

namespace DynamicCampaignMod.UI.BottomBar
{
    // ((Rework Q4.1) What the bottom bar asks of the map's orders menu and area tool, from the game (they need the game's map): a test gives its
    // own, so the real view model runs over a real campaign outside the game.)
    internal sealed class BarOrders : IBarOrders
    {
        private readonly CampaignSim _sim;

        public BarOrders(CampaignSim sim) => _sim = sim;

        public bool OrdersAllowed => OrdersMenu.OrdersAllowed();
        public bool CanTakeMission(Mover mover) => OrdersMenu.CanTakeMission(_sim, mover);
        public bool CanBeRefuelled(Flight flight) => OrdersMenu.CanBeRefuelled(_sim, flight);
        public string RulesText(Rules rules) => OrdersMenu.Describe(rules);
        public Mover PickMover => MissionPick.Mover;
        public string PickHint => MissionPick.Hint;
        public int PickVersion => MissionPick.HintVersion;
    }
}
