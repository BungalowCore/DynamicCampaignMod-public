using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The war plan (0.25: the opening is guided by staff orders, but the player is free: Red Tide's Main Naval Staff issues
    // Taiwan, Okinawa, Korea, the Philippines, then SE Asia as orders, each with renown): campaign.json "warPlan", the player's side's
    // entries in order, each a capture order on its own (OrderKind.CapturePort, AdmiraltyOrder.WarPlan) offered as any order is
    // (Accept, Decline, Later; it lapses after OfferHours unanswered; done when the base falls to the player: OnCaptured). An entry is
    // offered once its "hours" from the start have passed, or as soon as the entry before it (come due) has fallen to the player,
    // whichever is first; one whose base is already the player's when it comes due is passed over, unsaid; one whose base another
    // capture order is open on (an operation's capture phase) waits, unmarked, until that one closes (a raid or blockade on the
    // port doesn't hold it back). Each entry comes once: declined, lapsed or failed, it isn't offered again. Its orders don't
    // count against the intelligence orders' room (AdmiraltyIntel.Watch), nor wait for one another: two may be open at once;
    // the Amphibious operation leaves the plan's bases to it (WarPlanHolds), and takes the next base free instead.
    // (0.25, audit F50) An entry dealt with is kept by its key (WarPlanEntry.Key: side, target and name), not by its place in the list,
    // which a campaign.json update may change under a save (the definition is read again on loading); an older save's are made keys
    // as it loads (KeyWarPlan). An entry an update adds is offered when it comes due, as in a new campaign.
    // (0.25, audit F65) An entry's order still on offer when the player takes its base anyway is done and paid all the same (OnCaptured):
    // the staff's objective was met; it no longer lapses unpaid.
    // ((DATA-3) An entry's base taken before its order came is paid as done at the capture (WarPlanTakenEarly); "passed
    // over, unsaid" is left for a base that never had to be taken.)
    internal sealed partial class Admiralty
    {
        private void WarPlan()
        {
            var plan = _state.Definition.warPlan;
            if (plan == null || plan.Count == 0)
                return;
            string player = _state.PlayerSideId;
            for (int i = 0; i < plan.Count; i++)
            {
                WarPlanEntry entry = plan[i];
                if (_state.WarPlanDealtWith.Contains(entry.Key) || entry.side != player)
                    continue;
                // (The one before it of the player's plan: come due already and fallen to the player since, or none.)
                int before = i - 1;
                while (before >= 0 && plan[before].side != player)
                    before--;
                bool fell = before >= 0 && _state.WarPlanDealtWith.Contains(plan[before].Key) && _state.OwnerOf(plan[before].target) == player;
                if (_state.Now < _state.Definition.start.AddHours(entry.hours) && !fell)
                    continue;
                BaseDefinition target = _state.Base(entry.target);
                if (target == null || _state.OwnerOf(target.id) == player || _state.OwnerOf(target.id) == null)
                {
                    _state.WarPlanDealtWith.Add(entry.Key);
                    continue;
                }
                // (Another capture order open on its base, an operation's phase pending or under way, and both would
                // pay for one capture. Only a capture: a raid on shipping bound there or a blockade of it doesn't hold the plan back.)
                if (Ours.Any(o => (Open(o.Status) || o.Status == OrderStatus.Pending) && o.Kind == OrderKind.CapturePort && o.BaseId == entry.target))
                    continue;
                _state.WarPlanDealtWith.Add(entry.Key);
                OfferOrder(WarPlanOrder(entry, i, target), player);
            }
        }

        // ((Taking a target before its order came paid nothing, and the rule rewarded waiting offshore) A base the
        // player's side takes that an entry of its plan not yet offered aims at: the entry's order is written and done at once, paid as any
        // (its paper says why), so that the next entry comes after it. Not while another capture order is open on the base (that one pays:
        // OnCaptured), nor below the theatre post in Career (the plan is the theatre's: WarPlanSupport).
        private void WarPlanTakenEarly(BaseDefinition b, string sideId)
        {
            var plan = _state.Definition.warPlan;
            if (plan == null || b == null || sideId != _state.PlayerSideId || InCareer && CareerPost?.Level != CommandLevel.Theatre)
                return;
            int i = plan.FindIndex(e => e.side == sideId && e.target == b.id && !_state.WarPlanDealtWith.Contains(e.Key));
            if (i < 0 || Ours.Any(o => (Open(o.Status) || o.Status == OrderStatus.Pending) && o.Kind == OrderKind.CapturePort && o.BaseId == b.id))
                return;
            WarPlanEntry entry = plan[i];
            _state.WarPlanDealtWith.Add(entry.Key);
            // (As OfferOrder files it, with no offer told: it is done at once.)
            AdmiraltyOrder order = WarPlanOrder(entry, i, b);
            order.Id = _state.NextId();
            order.SideId = sideId;
            order.Status = OrderStatus.Offered;
            order.Offered = _state.Now;
            order.OfferLapses = _state.Now.AddHours(OfferHours);
            order.RewardPoints *= RewardMultiplier;
            order.RewardRenown *= RewardMultiplier;
            _state.AdmiraltyOrders.Add(order);
            CareerPartAt(order, b);
            Activate(order);
            order.Progress = 1;
            Complete(order, $"{b.name} was taken before the war plan called for it; the objective is met all the same.");
            if (_state.Outcomes.LastOrDefault(o => o.OrderId == order.Id) is OrderOutcome taken)
                taken.Issued = default;
        }

        // A base the player's war plan has yet to offer (its entry not come due, or waiting on another order) or whose war-plan order is
        // offered or under way: the Amphibious operation leaves it to the plan (both would pay for one capture).
        private bool WarPlanHolds(string baseId)
        {
            if ((_state.Definition.warPlan ?? Enumerable.Empty<WarPlanEntry>())
                .Any(e => e.side == _state.PlayerSideId && e.target == baseId && !_state.WarPlanDealtWith.Contains(e.Key)))
                return true;
            return Ours.Any(o => o.WarPlan != 0 && o.BaseId == baseId && Open(o.Status));
        }

        // (0.25, audit F50) An older save's war plan (WarPlanDone, by index into "warPlan"; its orders with no WarPlanKey) made keys, once
        // as it loads (CampaignSim). An order's entry is the one of its side for its base (by its index when two are), so its key holds
        // even if the list changed since. An index with no such order was an entry passed over, its base already the player's when it
        // came due: the entry of the player's side nearest that index whose base the player holds, not dealt with
        // yet; with none, the list's entry at that index as it is now (nothing better is known).
        internal static void KeyWarPlan(CampaignState state)
        {
            List<WarPlanEntry> plan = state.Definition.warPlan ?? new List<WarPlanEntry>();
            WarPlanEntry EntryOf(AdmiraltyOrder order)
            {
                List<WarPlanEntry> forBase = plan.Where(e => e.side == order.SideId && e.target == order.BaseId).ToList();
                int index = order.WarPlan - 1;
                return index >= 0 && index < plan.Count && forBase.Contains(plan[index]) ? plan[index] : forBase.FirstOrDefault();
            }
            foreach (AdmiraltyOrder order in state.AdmiraltyOrders.Where(o => o.WarPlan != 0 && o.WarPlanKey == null))
                order.WarPlanKey = EntryOf(order)?.Key ?? $"{order.SideId}/{order.BaseId}/";
            // (The indices with an order first: their entries are known, and aren't taken for one passed over.)
            var passedOver = new List<int>();
            foreach (int index in state.WarPlanDone)
            {
                if (state.AdmiraltyOrders.FirstOrDefault(o => o.WarPlan == index + 1)?.WarPlanKey is string key)
                    state.WarPlanDealtWith.Add(key);
                else
                    passedOver.Add(index);
            }
            string player = state.PlayerSideId;
            foreach (int index in passedOver.OrderBy(i => i))
            {
                WarPlanEntry held = plan.Select((e, i) => (Entry: e, At: i))
                    .Where(x => x.Entry.side == player && state.OwnerOf(x.Entry.target) == player && !state.WarPlanDealtWith.Contains(x.Entry.Key))
                    .OrderBy(x => Math.Abs(x.At - index)).Select(x => x.Entry).FirstOrDefault();
                string key = held?.Key ?? (index >= 0 && index < plan.Count ? plan[index].Key : null);
                if (key != null)
                    state.WarPlanDealtWith.Add(key);
            }
            state.WarPlanDone.Clear();
        }

        // An entry's capture order, as Invasions.CaptureOffer words one.
        private AdmiraltyOrder WarPlanOrder(WarPlanEntry entry, int index, BaseDefinition target)
        {
            string phase = string.IsNullOrWhiteSpace(entry.name) ? target.name : entry.name.Trim();
            // ((Rework G3b) Any battalions, and the battle ashore takes it, as CaptureOffer words it.)
            string how = $"Take it from the sea: a group carrying battalions (its landing ships' lift; the more, the better its odds ashore) within {Invasions.InvadeNm:0} nm "
                  + $"of it (select it and right-click the port: Invade) within {entry.days:0} days. Its battalions fight ashore against its defenders: it is ours once every "
                  + "one of them is destroyed. How and when is yours to decide.";
            return new AdmiraltyOrder
            {
                Kind = OrderKind.CapturePort,
                WarPlan = index + 1,
                WarPlanKey = entry.Key,
                Title = $"War plan, {phase}: take {target.name}",
                Briefing = $"The war plan's next objective is {target.name}{(target.depot ? ", a depot" : "")}. {how}",
                DurationHours = entry.days * 24,
                BaseId = target.id,
                Area = _state.Position(target),
                AreaNm = BlockadeNm,
                Required = 1,
                RewardPoints = entry.points,
                RewardRenown = entry.renown,
                PenaltyRenown = entry.penalty,
            };
        }
    }
}
