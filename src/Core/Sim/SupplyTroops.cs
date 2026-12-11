using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework P8, package R2: troop convoys too, real reinforcement convoys as groups on the map:
    // each one that arrives strengthens NATO's land front in Germany or Norway, each one sunk does not) The troop convoys' ships, made here as
    // the named convoys' are (merchants of the side's convoy classes, its escort class), sailed by the game master (AI/TroopConvoys, which
    // decides when and checks its port is unseen): TroopMerchants merchants and one escort (a convoy record holds one escort), no cargo, no
    // merchant tonnage taken from the pool (PoolT 0), Convoy.PoolName naming its entry. It sails the real sea route like any convoy, can be
    // met, fought and sunk; arriving it lands its division at the share of its merchants afloat (LandFronts.ConvoyArrived writes the credit,
    // instead of the front supply boost a supply convoy gives), then goes home and stands down as any convoy. Its way home is its own port
    // ("from", Halifax is no depot), never rehomed at a load (Rehome) to a depot.
    // ((1.0.1 package 5: with an escort, acting like the old convoy system) So escorted as the supply convoys
    // of 0.19.1-0.25 were, for every side: its own frigate (AddEscort, the nation's campaign.json "escorts" class, EscortAheadNm ahead, home and
    // stood down with it), ConvoyKnots, the sea route, a battle's convoy rules (turn away together, the escort's 12 nm leash); an AI side's
    // convoys on a route hit twice in a week get a warship group of its own (Commander.EscortConvoys, EscortTask), the player's are his to
    // escort. tests/Core.Tests/TroopConvoyEscortTests.)
    internal sealed partial class Supply
    {
        // ((R2, proposed) Four merchants a troop convoy.)
        public const int TroopMerchants = 4;

        // A troop convoy of `sideId` in port at `from`, sailed for `to`, carrying a division of the entry `poolName`. Null when it can't sail
        // (no sea route): nothing is left of it then.
        internal TaskForce SailTroops(string sideId, BaseDefinition from, BaseDefinition to, string poolName)
        {
            string nation = _state.NationOf(sideId, from.nation);
            int number = ++_state.ConvoysSailed;
            var convoy = new TaskForce
            {
                Id = _state.NextId(),
                SideId = sideId,
                Nation = nation,
                PortId = from.id,
                Position = _state.Position(from),
                SpeedKnots = ConvoyKnots,
                InPortSince = _state.Now,
                Convoy = new Convoy { FromBaseId = from.id, ToBaseId = from.id, Ships = TroopMerchants, Phase = ConvoyPhase.InPort, Number = number, PoolName = poolName },
            };
            for (int i = 0; i < TroopMerchants; i++)
                AddMerchant(convoy);
            AddEscort(convoy);
            Name(convoy);
            _state.TaskForces.Add(convoy);
            if (Dispatch(convoy, to, new BaseStock(), fromDepot: false) == null)
                return convoy;
            _state.TaskForces.Remove(convoy);
            return null;
        }

        // (R2) A troop convoy's way on to `to` (its port fallen: the next of its entry's ports), or home with nothing lost (`to` null). True
        // when it has somewhere to go.
        internal bool RerouteTroops(TaskForce convoy, BaseDefinition to)
        {
            Convoy c = convoy.Convoy;
            if (to != null)
            {
                c.ToBaseId = to.id;
                c.Phase = ConvoyPhase.Outbound;
                Name(convoy);
                string refused = (convoy.AtSea ? null : _orders.Sortie(convoy)) ?? _orders.SetCourse(convoy, _state.Position(to), append: false);
                if (refused == null)
                    return true;
            }
            return Home(convoy, keepCargo: false);
        }

        // (R2) A troop convoy whose merchants are all sunk (its escort afloat): home with what is left.
        internal void TroopsLost(TaskForce convoy)
        {
            if (convoy.Convoy.Phase == ConvoyPhase.Outbound)
                Home(convoy, keepCargo: false);
        }

        // (R2) A troop convoy gone from the map. Dispersed (no way on, no way home, no port: not the enemy's doing): its record
        // dropped without a word of sinking and the count it took given back (as SendTroopsOn's turn home), so its division sails again at the
        // next due: nothing is lost quietly. Lost (`lost`: in port when its port fell to the enemy): its record left for AI/TroopConvoys.Watch,
        // which finds the group gone and tells it as sunk, the count taken.
        // ((1.0.1 package 5) A division at sea's convoy dispersed: the division back ashore at its own port, whole (LandBattle.Disembark).)
        private void Gone(TaskForce convoy, bool lost = false)
        {
            if (!lost && convoy?.Convoy?.PoolName is string aboard && aboard.StartsWith(AI.TroopConvoys.VoyagePrefix, System.StringComparison.Ordinal)
                && _state.Fronts.Voyages.FirstOrDefault(v => v.GroupId == convoy.Id && v.Share < 0) is DivisionVoyage voyage)
            {
                voyage.ToBaseId = voyage.FromBaseId;
                // (Back ashore at its own port: not over a beachhead it never reached.)
                voyage.BeachCellId = null;
                voyage.Share = 1;
                return;
            }
            if (lost || !(convoy?.Convoy?.PoolName is string pool) || !_state.Fronts.Reinforcements.TryGetValue(pool, out FrontReinforcementState record))
                return;
            if (record.Underway.RemoveAll(u => u.GroupId == convoy.Id) > 0)
                record.Sailed = System.Math.Max(0, record.Sailed - 1);
        }

        // ((R2) A troop convoy in a port that is neither its destination nor another of its entry's "to" its side holds: sent on
        // for its destination (held), else the next of its entry's ports, else home with nothing lost (RerouteTroops). True: sent on, no
        // arrival.)
        private bool TroopsPutInElsewhere(TaskForce convoy)
        {
            string port = convoy.PortId;
            if (port == null || TroopPort(convoy, port))
                return false;
            Convoy c = convoy.Convoy;
            SendTroopsOn(convoy, _state.Base(c.ToBaseId) is BaseDefinition bound && TroopPort(convoy, bound.id) ? bound : NextTroopPort(convoy, c.ToBaseId));
            return true;
        }

        // (R2) A troop convoy sent on for `next` (RerouteTroops), its record following: bound there now, or turned home with its division to
        // sail again at the next due (the count it took given back).
        private void SendTroopsOn(TaskForce convoy, BaseDefinition next)
        {
            Convoy c = convoy.Convoy;
            if (IsVoyage(c))
            {
                SendVoyageOn(convoy, next);
                return;
            }
            FrontReinforcementState record = _state.Fronts.Reinforcements.TryGetValue(c.PoolName, out FrontReinforcementState r) ? r : null;
            TroopConvoyRecord underway = record?.Underway.FirstOrDefault(u => u.GroupId == convoy.Id);
            RerouteTroops(convoy, next);
            if (c.Phase == ConvoyPhase.Outbound && next != null && c.ToBaseId == next.id)
            {
                if (underway != null)
                    underway.ToBaseId = next.id;
            }
            else if (underway != null && record.Underway.Remove(underway))
                record.Sailed = System.Math.Max(0, record.Sailed - 1);
        }

        // ((1.0.1 package 5, M1) Where a division at sea's convoy sails when the port it was bound for is lost: a port of
        // its side's most important front (LandBattle.VoyagePort; set by CampaignSim), never the one lost (`fallen`). Null: none, it turns home.)
        internal Func<string, string, BaseDefinition> VoyagePortFor { get; set; }

        // A division at sea's convoy (Convoy.PoolName AI/TroopConvoys.VoyagePrefix and the division's id), not one of the game master's R2 ones.
        internal static bool IsVoyage(Convoy c) => c?.PoolName != null && c.PoolName.StartsWith(AI.TroopConvoys.VoyagePrefix, StringComparison.Ordinal);

        // (M1) A division at sea's convoy sent on: for `next` (its destination still held, when it put in elsewhere), else a port of its side's most
        // important front (VoyagePortFor), its voyage following; with none, home, its voyage's port its own, where it comes ashore as the convoy
        // docks (Deliver: Arrived). Never counted sunk (before, NextTroopPort found no entry for it and it docked unseen, told as sunk).
        private void SendVoyageOn(TaskForce convoy, BaseDefinition next)
        {
            Convoy c = convoy.Convoy;
            DivisionVoyage voyage = _state.Fronts?.Voyages.FirstOrDefault(v => v.GroupId == convoy.Id && v.Share < 0);
            BaseDefinition port = next ?? VoyagePortFor?.Invoke(convoy.SideId, c.ToBaseId);
            RerouteTroops(convoy, port);
            if (voyage == null)
                return;
            if (c.Phase == ConvoyPhase.Outbound && port != null && c.ToBaseId == port.id)
                voyage.ToBaseId = port.id;
            else if (voyage.Share < 0)
            {
                voyage.ToBaseId = voyage.FromBaseId;
                voyage.BeachCellId = null;
            }
        }

        // (R2) A port a troop convoy may land its division at: its destination or one of its entry's "to", held by its side.
        private bool TroopPort(TaskForce convoy, string port)
        {
            if (_state.OwnerOf(port) != convoy.SideId)
                return false;
            if (port == convoy.Convoy.ToBaseId)
                return true;
            return _state.Definition.Reinforcement(convoy.Convoy.PoolName)?.to?.Contains(port) == true;
        }

        // (R2) The other ports a troop convoy bound for `fallen` may land at: its entry's "to" its side still holds, in their order.
        internal BaseDefinition NextTroopPort(TaskForce convoy, string fallen)
        {
            FrontReinforcementDefinition entry = _state.Definition.Reinforcement(convoy.Convoy.PoolName);
            return entry?.to?.Where(id => id != fallen).Select(id => _state.Base(id))
                .FirstOrDefault(b => b != null && _state.OwnerOf(b.id) == convoy.SideId && b.kind != BaseKind.AirBase);
        }
    }
}
