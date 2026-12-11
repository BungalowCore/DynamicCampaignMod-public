using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P8, package R2; troop convoys: real reinforcement convoys as groups on the map:
    // each one that arrives strengthens NATO's land front in Germany or Norway, each one sunk does not) The land war's reinforcements that come
    // "byConvoy" (Red Storm Rising's US REFORGER from Norfolk, its North Norway brigades from Halifax), sailed by the game master on its plan
    // (CampaignAI.Update, after the cast, only while the cast runs the side):
    // - every "everyDays" (flat: front supply does not slow it, proposed), "count" divisions in all, a troop convoy is made in port at the
    //   entry's "from" when that port passes the cast's port test (Cast.MakeInPortRefusal: unseen, not starved, no mover of his within 300 nm);
    //   refused, it waits a plan (no other port; he is told), and never comes from nowhere. It sails for the first of "to" its side
    //   holds (none: it waits);
    // - it sails the real sea route (Sim/SupplyTroops), can be found and sunk like any group, is never removed quietly (Cast.RemoveRefusal
    //   refuses every convoy), counts in no share and is no everyday arrival (the rhythm's measure and the cast's strength skip convoys);
    // - arriving, its division is credited at the share of its merchants afloat (LandFronts.ConvoyArrived; LandBattle.Arrive brings it in
    //   where the entry's pool came, no floor); its port fallen, on to the entry's next port, else home with nothing lost (SupplyFleet.OnCaptured);
    // - its last merchant sunk: nothing arrives, the count stays taken, and the player's side reads "The troop convoy for <port> is sunk: the
    //   <unit> does not reach the front." (Battles kind, a notice; nothing else is told of troop convoys).
    // Nothing here per step: a few records looked at once a plan.
    // ((1.0.1 package 5: the game spawns divisions and moves them around, as in HoI4) And every division at sea
    // (FrontState.Voyages, Sim/Fronts/LandBattle.Travel.cs), any side's: its convoy sailed at the land war's hour (RunUnrun: LandFronts.Stepped),
    // watched, sunk told as R2's. The game master's own come ashore at the port they reach (TroopConvoyRecord.Lift, LandBattle.LandLifted), then
    // travel on as any division; their "to" ports all lost, they sail for its side's best front's port (PortFor).)
    internal sealed class TroopConvoys
    {
        private readonly CampaignState _state;
        private readonly Supply _supply;
        private readonly Cast _cast;

        public TroopConvoys(CampaignState state, Supply supply, Cast cast)
        {
            _state = state;
            _supply = supply;
            _cast = cast;
        }

        // (Tests) Convoys made so far.
        internal int Made { get; private set; }

        // ((1.0.1, game master takeover, package 2, row 34) The rhythm, for its capital test (set by CampaignSim; null: no escort group made), and
        // the tests' count of escort groups made with a convoy.)
        internal Rhythm Rhythm { get; set; }
        internal int EscortsMade { get; private set; }

        // The game master's convoys of a side, on its plan (CampaignAI.Update), while it runs the side; each convoy at sea watched.
        public void Run(string sideId)
        {
            if (_state.Fronts == null)
                return;
            // ((Fix: no pool; divisions are made at a standard rate and sent) The game master sails no schedule's convoys any more: a division that must cross the sea goes as any, through the Voyages
            // (RunUnrun). An older save's convoys still at sea are watched until they are in or sunk.)
            foreach (FrontReinforcementState record in _state.Fronts.Reinforcements.Values.ToList())
                if (record.Underway.Count > 0)
                    Watch(record);
        }

        // ((1.0.1 package 5) At each land-war hour stepped (LandFronts.Stepped, wired by CampaignSim; (reload drift) its clock
        // a save keeps, FrontState.SteppedThrough, so a game loaded mid-hour runs it when the game never saved would): the divisions at sea, any
        // side's (Voyages); and the convoys of the sides the game master doesn't run now watched.)
        public void RunUnrun()
        {
            if (_state.Fronts == null || !_state.Fronts.Started)
                return;
            Voyages();
            foreach (SideDefinition side in _state.Definition.sides)
                if (_cast == null || !_cast.Active(side.id))
                    Run(side.id);
        }

        // ((1.0.1 package 5) A division at sea's convoy: its name (Convoy.PoolName) VoyagePrefix and the division's id.)
        public const string VoyagePrefix = "voyage:";

        // The divisions aboard and not yet sailed: their convoy made in port and sailed (Supply.SailTroops, as R2's: four merchants and an
        // escort); none can (no sea route): back ashore at their own port, whole. Those at sea watched: their group gone, or with no merchant
        // left, sunk (a dispersed one is put back ashore first: Supply.Gone): the division lost, told as R2's; its escort alone turns home.
        private void Voyages()
        {
            foreach (DivisionVoyage v in _state.Fronts.Voyages.ToList())
            {
                if (v.Share >= 0)
                    continue;
                if (v.GroupId == 0)
                {
                    // ((Package 5, S1) A sailing refused is tried again VoyageRetryHours later, VoyageTries times, before the
                    // division goes back ashore at its own port: no landing and embarking again every hour.)
                    if (_state.Now < v.SailAfter)
                        continue;
                    BaseDefinition from = _state.Base(v.FromBaseId), to = _state.Base(v.ToBaseId);
                    TaskForce sailed = from == null || to == null ? null : _supply.SailTroops(v.Division.SideId, from, to, VoyagePrefix + v.Division.Id);
                    if (sailed == null)
                    {
                        if (++v.Tries < Sim.LandBattle.VoyageTries && from != null && to != null)
                        {
                            v.SailAfter = _state.Now.AddHours(Sim.LandBattle.VoyageRetryHours);
                            continue;
                        }
                        v.ToBaseId = v.FromBaseId;
                        // ((Fix)Back ashore at its own port: not over a beachhead it never sailed for.)
                        v.BeachCellId = null;
                        v.Share = 1;
                        continue;
                    }
                    Made++;
                    // ((Fix)The game master's escort group, as its schedule's convoys had before the schedules went.)
                    if (_cast != null)
                        Escort(v.Division.SideId, from, sailed);
                    v.GroupId = sailed.Id;
                    v.LastAt = sailed.Position;
                    continue;
                }
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == v.GroupId);
                if (group != null)
                    v.LastAt = group.Position;
                if (group?.Convoy != null && group.Convoy.Merchants(group).Any())
                    continue;
                _state.Fronts.Voyages.Remove(v);
                Sunk(v.Division.SideId, new TroopConvoyRecord { GroupId = v.GroupId, Unit = v.Division.Name, Type = v.Division.Type, ToBaseId = v.ToBaseId, LastAt = v.LastAt });
                if (group?.Convoy != null)
                    _supply.TroopsLost(group);
            }
        }

        // Its convoys at sea looked at: one gone from the map with no record of its arrival, or with no merchant left, was sunk (a dispersed
        // one is struck off by Supply.Gone first); one with only its escort turns home.
        private void Watch(FrontReinforcementState record)
        {
            foreach (TroopConvoyRecord underway in record.Underway.ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == underway.GroupId);
                if (group != null)
                    underway.LastAt = group.Position;
                if (group?.Convoy != null && group.Convoy.Merchants(group).Any())
                    continue;
                record.Underway.Remove(underway);
                Sunk(group?.SideId ?? SideOf(record), underway);
                if (group?.Convoy != null)
                    _supply.TroopsLost(group);
            }
        }

        private string SideOf(FrontReinforcementState record) =>
            _state.Definition.Reinforcements.FirstOrDefault(e => _state.Fronts.Reinforcements.TryGetValue(e.name, out FrontReinforcementState r) && r == record)?.side;

        // Told to the player's side, as a Battles notice, where it went down: where it was
        // last (TroopConvoyRecord.LastAt: its group's place each plan, or as it came in with its escort alone); its port's place only for an
        // older save's record that never had one.
        // ((1.0.1 package 5) The player's own divisions sail too: one of his sunk is told to him the same way.)
        public void Sunk(string sideId, TroopConvoyRecord underway)
        {
            string player = _state.PlayerSideId;
            if (player == null)
                return;
            BaseDefinition port = _state.Base(underway.ToBaseId);
            _state.Tell(player, SunkLine(port?.name ?? underway.ToBaseId, underway.Unit), MessageKind.Battle, MessageLevel.Notice,
                underway.LastAt ?? (port != null ? _state.Position(port) : (Geo.GeoPoint?)null));
        }

        public static string SunkLine(string port, string unit) => $"The troop convoy for {port} is sunk: the {unit} does not reach the front.";

        // ((1.0.1, game master takeover, package 2: a GM escort with each troop convoy it sails (P8 R2)) On a
        // side the game master owns (Rhythm.OwnsSide; elsewhere nothing, as before), each troop convoy it sails gets one escort group made in the
        // same port at once (Cast.Decide in port there, ArrivalPurpose.Escort: the smallest of its surface templates listing "escort", never
        // capital nor patrol craft, of a navy at home there, inside the ship cap; Cast.PlaceInPort), which sails with its convoy (EscortTask:
        // Missions.Escort, over when the convoy is in port or gone) and is the share's no more than any escort (not counted: Rhythm.Attacking).
        // None to be had (no such template at home, the cap): the convoy sails with its own frigate alone, as before.
        private void Escort(string sideId, BaseDefinition port, TaskForce convoy)
        {
            if (Rhythm == null || !Rhythm.OwnsSide(_state, sideId) || !_state.AiSides.TryGetValue(sideId, out SideAiState ai) || ai == null)
                return;
            Rhythm rhythm = Rhythm;
            bool EscortTemplate(GroupTemplateDefinition t) =>
                t.kind != "submarine" && !Rhythm.PatrolTemplate(t) && !rhythm.CapitalTemplate(t) && t.missions != null && t.missions.Contains("escort");
            string region = Rhythm.RegionKey(_state, _state.Position(port));
            Arrival arrival = _cast.Decide(sideId, region == "" ? null : region, ArrivalPurpose.Escort, inPort: true, portId: port.id, allow: EscortTemplate, fit: 0,
                lastResort: false);
            if (arrival == null)
                return;
            TaskForce group = _cast.PlaceInPort(arrival, port);
            if (group == null)
            {
                ai.Arrivals.Remove(arrival);
                return;
            }
            ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
            ai.Tasks.Add(new EscortTask { MoverId = group.Id, ConvoyId = convoy.Id, Id = _state.NextId(), Since = _state.Now });
            EscortsMade++;
        }
    }
}
