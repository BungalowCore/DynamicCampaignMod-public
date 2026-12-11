using System.Collections.Generic;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework P8, package H: the land fronts wait) The fronts the enemy's hold keeps closed (AI/Hold:
    // the tutorial before its lift; AI.Hold.HoldsFront: open, not won, opened by a held side) stand still: on their theatres neither side
    // attacks or walks into the other's ground (Plan: both hold, every attack under way called off), no reinforcement comes (Reinforce), no
    // territorial is raised and no rear division is sent there (Redeploy), none is moved there or from there between the fronts (Transfers).
    // Their divisions recover as any. A front the player opens himself (his landing at Varna: a front of its own, his the opener) is fought as
    // ever once the lessons are over; ((tutorial lessons) while they run it stands still too, and their end
    // opens it with the others, Sim/Lessons.Finish). Worked out once an hour from the few fronts' standings (HeldFronts), nothing per cell.
    internal sealed partial class LandBattle
    {
        private readonly HashSet<int> _heldFronts = new HashSet<int>();

        private void HeldFronts()
        {
            _heldFronts.Clear();
            if (!AI.Hold.On(_state))
                return;
            foreach (LandFrontState front in _state.Fronts.Fronts)
                if (AI.Hold.HoldsFront(_state, front) && _f.Key(front.Id) is LandFronts.FrontKey key)
                    _heldFronts.Add(key.Index);
        }

        // A theatre whose front the hold keeps closed.
        private bool Held(Theatre t) => t != null && _heldFronts.Count > 0 && _heldFronts.Contains(t.Key.Index);

        // (Tests, the log) Whether the front `frontId` stood still at the last hour.
        public bool HeldAtLastHour(string frontId) => _f.Key(frontId) is LandFronts.FrontKey key && _heldFronts.Contains(key.Index);
    }
}
