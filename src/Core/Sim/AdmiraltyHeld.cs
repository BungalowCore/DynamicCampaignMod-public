using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G9: allied AI commanders give each other the same orders and operations down the chain of
    // command, as full AI operations) The operations AI commanders on the player's side run on their own, with the staff's own builders (SeaControlOn, FleetActionOn)
    // and the same phases, deadlines and tests as his (Done, Gone, GoneOutcome). Each Automatic fleet holds one at a time, the next HeldCooldownHours after the last
    // ended, MaxHeldOperations at most at once; its targets lie in its own sectors, outside the player's post, never one he or another fleet is already about.
    //
    // They live in CommandTree.Held, not the Admiralty's lists: every reader of those is about the player's own orders and points (the Orders tab, the fast-forward's
    // stops, the outcome papers, the enemy's intelligence on him), and a held operation pays nothing and is told only in its fleet's sitrep. Their progress is read
    // from the state on their round (ships sunk, a port's owner, warships in the area), so no event of the Admiralty's sees them.
    //
    // A phase under way becomes a job for the sector it lies in (AI/RegionCommand.Jobs): the fleet holds the operation, its sector assigns the groups, the groups
    // sail. The fleet moves task forces into that sector as it does for a threat (Reassign).
    internal sealed partial class Admiralty
    {
        // ((Rework G9) One a fleet, these many on the whole side at once; the wait after one, your own between boards.)
        // ((1.0.1, opCooldown: 24 h, the cap stays 5) The wait 24 hours, no longer the player's board's 48; the cap kept.)
        public const int MaxHeldOperations = 5;
        public const double HeldCooldownHours = 24, HeldRoundMinutes = 10;
        // A raid on the enemy's shipping counts the hours a group of ours is on his lanes, as holding them: what it sinks there comes in through events that
        // read only the player's orders.
        public const double HeldRaidHours = 24;

        private static readonly string[] HeldBlueNames = { "BROADSWORD", "MERIDIAN", "OUTRIDER", "PALISADE", "RAMPART", "SENTRY", "TEMPEST", "VANGUARD", "WAYPOINT", "ZENITH" };
        private static readonly string[] HeldRedNames = { "BEREG", "VERTIKAL", "GORIZONT", "DOZOR", "ZASLON", "IGLA", "KORDON", "LAVINA", "RUBEZH", "SHTORM" };

        // Every HeldRoundMinutes: those under way carried on, then one fleet in turn looks for its next. Nothing at all with no Automatic fleet and none held.
        private void HeldOperations()
        {
            CommandTree tree = _state.Command;
            if (tree == null || !tree.SectorsBuilt || _state.Sectors == null || _state.Now < tree.NextHeldRound)
                return;
            double hours = tree.NextHeldRound == default ? 0 : (_state.Now - tree.NextHeldRound).TotalHours + HeldRoundMinutes / 60;
            tree.NextHeldRound = _state.Now.AddMinutes(HeldRoundMinutes);
            foreach (HeldOperation held in tree.Held.ToList())
                RunHeld(tree, held, hours);
            // ((Rework G9-5) His own operations in a commander's hands: AdmiraltyHanded.)
            HandedRound(tree);
            HeldWarPlan(tree);
            StartHeld(tree);
        }

        // --- The war plan's objectives, below the theatre post -------------------------------------------------------------------------

        // ((Rework G9: the AI theatre takes the war plan) In Career below the theatre post, each of the side's entries come due is taken by the theatre's commander
        // when a free landing group can take its base (the opening landings' among them: they are the plan's first entries, their troops aboard). An entry he has
        // a capture order open on is left to him; one with no landing group waits. Taken in hand, it is marked dealt with, and his board has that base free again.
        private void HeldWarPlan(CommandTree tree)
        {
            var plan = _state.Definition.warPlan;
            if (!InCareer || plan == null || plan.Count == 0 || !(CareerPost is CommandNode post) || post.Level == CommandLevel.Theatre)
                return;
            string player = _state.PlayerSideId;
            for (int i = 0; i < plan.Count; i++)
            {
                WarPlanEntry entry = plan[i];
                if (entry.side != player || _state.WarPlanDealtWith.Contains(entry.Key))
                    continue;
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
                if (Ours.Any(o => (Open(o.Status) || o.Status == OrderStatus.Pending) && o.Kind == OrderKind.CapturePort && o.BaseId == target.id)
                    || tree.Held.Any(h => h.Phases.Any(p => p.BaseId == target.id && p.Kind == OrderKind.CapturePort)))
                    continue;
                // (In a sector post's own sector no other landing goes: it waits for him, or for the sector to change hands.)
                if (post.Level == CommandLevel.Sector && _state.Sectors.SectorAt(_state.Position(target)) == post.SectorId)
                    continue;
                TaskForce landing = LandingFor(_state, Landings, tree, tree.Root.Id, target);
                if (landing == null)
                    continue;
                _state.WarPlanDealtWith.Add(entry.Key);
                var operation = new AdmiraltyOperation { Summary = $"take {target.name}, the war plan's objective." };
                AdmiraltyOrder capture = WarPlanOrder(entry, i, target);
                // (Promised now: the next entry in this pass finds it taken.)
                capture.LandingGroupId = landing.Id;
                RegisterHeld(tree, tree.Root, operation, new List<AdmiraltyOrder> { capture }, OperationTemplate.Amphibious);
            }
        }

        // A free landing group able to take `b`: the holder fleet's (the theatre's: any fleet's), run by its commander, not his post's, with at least the port's garrison in
        // battalions aboard, on no other landing.
        // ((Rework P9, D2) `inherited`: for an operation he inherited at a promotion, its own groups carried on into his post count too.)
        internal static TaskForce LandingFor(CampaignState state, Invasions landings, CommandTree tree, int holderId, BaseDefinition b, Func<TaskForce, bool> usable = null, bool inherited = false) =>
            LandingGroup(state, landings, tree, holderId, GarrisonOf(state, b), state.Position(b), usable, handed: false, inherited);

        // (The port's garrison by its size (minor 2, major 3, depot 5), as the battle ashore counts it, whatever the depot's side.)
        internal static int GarrisonOf(CampaignState state, BaseDefinition b)
        {
            BaseDefinition main = state.Definition.ColocatedPort(b) ?? b;
            return Data.PortAssaultTables.GarrisonBattalions(main.kind, state.IsDepot(main));
        }

        // ((Rework G9-5) A handed landing's group: the holder's (a fleet's, or a sector's own), the port's garrison aboard, for a beach any battalions; his post's own groups may go,
        // as it is his order.)
        internal static TaskForce HandedLanding(CampaignState state, Invasions landings, CommandTree tree, AdmiraltyOperation operation, AdmiraltyOrder phase, Func<TaskForce, bool> usable) =>
            LandingGroup(state, landings, tree, operation.HandedTo, phase.Kind == OrderKind.LandBeach ? 1 : state.Base(phase.BaseId) is BaseDefinition port ? GarrisonOf(state, port) : int.MaxValue,
                phase.Area, usable, handed: true);

        private static TaskForce LandingGroup(CampaignState state, Invasions landings, CommandTree tree, int holderId, int need, GeoPoint at, Func<TaskForce, bool> usable, bool handed,
                                              bool inherited = false)
        {
            bool Landing(MissionKind? kind) => kind == MissionKind.Invade || kind == MissionKind.LandBeach;
            return state.TaskForces
                .Where(t => t.SideId == state.PlayerSideId && t.Convoy == null && !Landing(t.Mission?.Kind) && landings.Battalions(t) >= need
                            && tree.NodeOf(t.Id) is CommandNode node && tree.Automatic(node) && (handed || Counts(tree, node, inherited)) && !Landing(node.Work?.Kind)
                            && (holderId == tree.Root.Id || tree.FleetOf(node)?.Id == holderId || tree.SectorOf(node)?.Id == holderId)
                            && !tree.Held.Any(h => h.Phases.Any(p => p.LandingGroupId == t.Id && (p.Status == OrderStatus.Active || p.Status == OrderStatus.Pending)))
                            && !state.AdmiraltyOrders.Any(p => p.LandingGroupId == t.Id && (p.Status == OrderStatus.Active || p.Status == OrderStatus.Pending))
                            && (usable == null || usable(t)))
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, at)).ThenBy(t => t.Id).FirstOrDefault();
        }

        // --- Starting one ------------------------------------------------------------------------------------------------------------

        private void StartHeld(CommandTree tree)
        {
            if (tree.Held.Count >= MaxHeldOperations)
                return;
            // ((Rework P9, D4: "fleets he inherits finish their operations but start no new ones inside his post") Not a fleet carried on into his post.)
            // ((P9) At the theatre post a fleet carried on plans again once the operation it inherited is over (none of its
            // inherited operations still held: CarriedOnPlansAgain); below the theatre post as before.)
            List<CommandNode> fleets = tree.Fleets.Where(f => tree.Automatic(f) && !(f.CarriedOn && Career.CarryOnRules && Career.CarriedOnStartsNothing && !CarriedOnPlansAgain(tree, f)))
                .OrderBy(f => f.Id).ToList();
            if (fleets.Count == 0)
                return;
            // (One a round: their builders scan bases and orders.)
            CommandNode fleet = fleets[tree.HeldTurn++ % fleets.Count];
            // ((Rework G9-5) Nor while it carries out one of the player's, handed down.)
            if (_state.Now < fleet.NextOperation || tree.Held.Any(h => h.HolderId == fleet.Id) || HoldsHanded(fleet.Id) || CommanderTraits.StanceOf(_state, fleet) == Stance.Defend)
                return;
            // (Sectors its commander runs: one under the player's direct control has no one to give the job to. ((G9) A sector post under this fleet: his
            // sector too, its phases reaching him as orders or dropped, BeginHeld.)
            bool HisSector(CommandNode r) => tree.PlayerNode == r && r.Level == CommandLevel.Sector;
            var waters = new HashSet<string>(tree.SectorsOf(fleet).Where(r => (tree.Inside(r) == tree.Inside(fleet) && tree.Automatic(r) || HisSector(r)) && CommanderTraits.StanceOf(_state, r) != Stance.Defend).Select(r => r.SectorId));
            if (waters.Count == 0)
                return;
            SideView view = _view(_state.PlayerSideId);
            // ((1.0.5, B6: lost bases retaken; the retake comes first, and the player is told it
            // is planned) Career: a lost base of its own in its waters (Invasions.WasOurs, held by the enemy now) that a landing group of the
            // fleet's can take: its amphibious operation now, ahead of the rotation, which keeps its turn (RegisterHeld: `turn` false). The rest
            // as the rotation's own amphibious turn: CaptureOffer's order (its own lost bases first, then the nearest to a naval base of ours),
            // the landing group, the 24 h after the last (NextOperation) and the cap (MaxHeldOperations) above.)
            if (InCareer && RetakeFirst && PlanHeld(view, tree, fleet.Id, waters, OperationTemplate.Amphibious, lostOnly: true) is { } retake)
            {
                RegisterHeld(tree, fleet, retake.Item1, retake.Item2, OperationTemplate.Amphibious, turn: false);
                return;
            }
            // ((1.0.5, C2) No retake planned: the lost bases it has no landing group for, told once.)
            if (InCareer && RetakeFirst)
                NoLandingGroup(view, tree, fleet, waters);
            // (Taking a port is Career's: in Theatre Commander the landings stay the player's.)
            OperationTemplate[] turn = InCareer ? new[] { OperationTemplate.Amphibious, OperationTemplate.SeaControl, OperationTemplate.FleetAction } : new[] { OperationTemplate.SeaControl, OperationTemplate.FleetAction };
            for (int i = 0; i < turn.Length; i++)
            {
                OperationTemplate template = turn[(fleet.OperationsRun + i) % turn.Length];
                if (PlanHeld(view, tree, fleet.Id, waters, template) is { } plan)
                {
                    RegisterHeld(tree, fleet, plan.Item1, plan.Item2, template);
                    return;
                }
            }
            fleet.NextOperation = _state.Now.AddHours(OperationRetryHours);
        }

        // ((P9: at the theatre post a carried-on fleet plans again once its inherited operation has ended) A fleet carried
        // on into his post plans operations of its own again when he holds the theatre post and no operation it inherited (HeldOperation.Inherited,
        // held by it or a node under it) is still under way; a fleet that inherited none plans at once. Below the theatre post never (no fleet is
        // carried on there: his fleet post is his own).)
        internal static bool CarriedOnPlansAgain(CommandTree tree, CommandNode fleet) =>
            PlansAgainAtTheatre && tree.PlayerNode?.Level == CommandLevel.Theatre
            && !tree.Held.Any(h => h.Inherited && tree.Node(h.HolderId) is CommandNode holder && (holder == fleet || tree.FleetOf(holder) == fleet));

        // ((P9; Tests) Off: a carried-on fleet starts nothing, also at the theatre post (the earlier rule).)
        internal static bool PlansAgainAtTheatre = true;

        // ((1.0.5, B6) Tests' switch: the retake first (StartHeld) and the board's (OfferBoard).)
        internal static bool RetakeFirst = true;

        // ((1.0.5, B6) `lostOnly`: an amphibious operation only on a lost base of the side's (StartHeld's retake).)
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? PlanHeld(SideView view, CommandTree tree, int fleetId, HashSet<string> waters, OperationTemplate template, bool lostOnly = false)
        {
            // (Every phase on its own waters, each with water to hold: a sector job needs a point at sea.)
            // (And nothing in a sector post's own sector he couldn't take: the next port, rather than a plan that falls apart as it begins.)
            bool OnOwnWaters(List<AdmiraltyOrder> phases) => phases.All(p =>
            {
                p.SideId = view.SideId;
                return _state.Sectors.SectorAt(p.Area) is string s && waters.Contains(s) && _nav.TrySnapToSea(p.Area, out _) && (!InHisSector(tree, p) || TakesPhase(tree, fleetId, p));
            });
            if (template == OperationTemplate.FleetAction)
            {
                TaskForce enemy = HeldEnemy(view, tree, waters);
                return enemy != null && FleetActionOn(view, enemy) is { } action && OnOwnWaters(action.Item2) ? action : null;
            }
            if (template == OperationTemplate.Amphibious)
            {
                // (Its own lost bases first, as CaptureOffer orders them, then the nearest; only where it has a landing group to do it, and not the war plan's.)
                AdmiraltyOrder capture = CaptureCandidate?.Invoke(view, b => AmphibiousBase(view, tree, waters, b, lostOnly) && LandingFor(_state, Landings, tree, fleetId, b) != null);
                if (capture == null || !(_state.Base(capture.BaseId) is BaseDefinition port))
                    return null;
                var landing = AmphibiousOn(port, capture);
                if (!OnOwnWaters(landing.Item2))
                    return null;
                // (Its group promised through the blockade that comes first.)
                capture.LandingGroupId = LandingFor(_state, Landings, tree, fleetId, port)?.Id ?? 0;
                return landing;
            }
            // (The staff's choice of three nearest, each tried: the barrier half way to a port can lie in another fleet's sea.)
            foreach (BaseDefinition port in HeldPorts(view, tree, waters))
                if (SeaControlOn(view, port) is { } control && OnOwnWaters(control.Item2))
                    return control;
            return null;
        }

        // A base an amphibious operation of the fleet's may take, its landing group aside: in its waters, no order or war plan or other operation on
        // it; `lostOnly`, a lost base of the side's (Invasions.WasOurs).
        private bool AmphibiousBase(SideView view, CommandTree tree, HashSet<string> waters, BaseDefinition b, bool lostOnly) =>
            (!lostOnly || Invasions.WasOurs(b, view.SideId)) && _state.Sectors.SectorAt(_state.Position(b)) is string s && waters.Contains(s)
            && !Ordered(0, b.id) && !WarPlanHolds(b.id) && !tree.Held.Any(h => h.Phases.Any(p => p.BaseId == b.id));

        // ((1.0.5, C2; the rule sheet, item 5: told once) Career, the fleet's turn to plan with no retake
        // planned: each lost base of the side's B6's retake would take (Invasions.CaptureBases: the bases CaptureOffer weighs, whatever the
        // battalions aboard; AmphibiousBase) for which no landing group of the fleet's can (LandingFor), told once a base (CampaignState
        // .NoLandingGroupTold, forgotten once the base is the side's again), the bases of one round in one line: "7th Fleet: no landing group to
        // retake Sasebo, Chinhae or Pusan." With a landing group again, B6's own "planning to retake" line.
        private void NoLandingGroup(SideView view, CommandTree tree, CommandNode fleet, HashSet<string> waters)
        {
            string side = view.SideId;
            _state.NoLandingGroupTold.RemoveWhere(id => _state.OwnerOf(id) == side);
            if (Landings == null)
                return;
            List<BaseDefinition> lost = Landings.CaptureBases(view, b => AmphibiousBase(view, tree, waters, b, lostOnly: true))
                .Where(b => !_state.NoLandingGroupTold.Contains(b.id) && LandingFor(_state, Landings, tree, fleet.Id, b) == null).ToList();
            if (lost.Count == 0)
                return;
            foreach (BaseDefinition b in lost)
                _state.NoLandingGroupTold.Add(b.id);
            List<string> names = lost.Select(b => b.name).ToList();
            string list = names.Count == 1 ? names[0] : $"{string.Join(", ", names.Take(names.Count - 1))} or {names.Last()}";
            _state.Tell(side, $"{fleet.Commander}: no landing group to retake {list}.", MessageKind.Fleet, MessageLevel.Routine, _state.Position(lost[0]));
        }

        // Enemy ports in its own waters, nearest our naval bases first, in reach as the staff's are, not already the object of an order of his or an operation of another fleet's.
        private IEnumerable<BaseDefinition> HeldPorts(SideView view, CommandTree tree, HashSet<string> waters)
        {
            string side = view.SideId;
            List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            if (ours.Count == 0)
                return Enumerable.Empty<BaseDefinition>();
            return _state.Definition.bases
                .Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) is string owner && owner != side
                            && _state.Sectors.SectorAt(_state.Position(b)) is string s && waters.Contains(s)
                            && !Ordered(0, b.id) && !tree.Held.Any(h => h.Phases.Any(p => p.BaseId == b.id)))
                .Select(b => (Base: b, Nm: ours.Min(p => GeoPoint.DistanceNm(p, _state.Position(b)))))
                .Where(x => x.Nm <= BlockadeReachNm)
                .OrderBy(x => x.Nm).ThenBy(x => x.Base.id, StringComparer.Ordinal)
                .Take(3).Select(x => x.Base).ToList();
        }

        // The strongest enemy surface force seen lately in its waters, of MinSortieShips or more, no other's object.
        private TaskForce HeldEnemy(SideView view, CommandTree tree, HashSet<string> waters) =>
            view.Enemies.Where(e => e.Kind == ContactKind.Surface && Commander.Fresh(view, e)
                                    && _state.Sectors.SectorAt(e.Position) is string s && waters.Contains(s))
                .Select(e => _state.TaskForces.FirstOrDefault(t => t.Id == e.MoverId))
                .Where(t => t != null && FleetAtSea(t, view.SideId, MinSortieShips) && !Ordered(t.Id, null) && !tree.Held.Any(h => h.Phases.Any(p => p.TargetId == t.Id)))
                .OrderByDescending(Strength).ThenBy(t => t.Id).FirstOrDefault();

        // ((1.0.5, B6) `turn` false: a retake ahead of the rotation (StartHeld), which keeps its turn.)
        private void RegisterHeld(CommandTree tree, CommandNode fleet, AdmiraltyOperation operation, List<AdmiraltyOrder> phases, OperationTemplate template, bool turn = true)
        {
            string side = _state.PlayerSideId;
            string[] names = CodeNamesOf(_state.Definition.Side(side)) == RedNames ? HeldRedNames : HeldBlueNames;
            int count = tree.HeldNames++;
            operation.Id = tree.NextHeldId++;
            operation.SideId = side;
            operation.Template = template;
            operation.Name = names[count % names.Length] + (count >= names.Length ? $" {count / names.Length + 1}" : "");
            operation.Status = OrderStatus.Active;
            operation.Offered = operation.Issued = _state.Now;
            var held = new HeldOperation { HolderId = fleet.Id, Operation = operation };
            for (int p = 0; p < phases.Count; p++)
            {
                AdmiraltyOrder phase = phases[p];
                phase.Id = tree.NextHeldId++;
                phase.SideId = side;
                phase.OperationId = operation.Id;
                phase.Phase = p + 1;
                phase.Status = OrderStatus.Pending;
                phase.Offered = _state.Now;
                phase.Title = $"{operation.Name} phase {p + 1}: {phase.Title}";
                held.Phases.Add(phase);
                operation.Phases.Add(phase.Id);
            }
            tree.Held.Add(held);
            if (turn)
                fleet.OperationsRun++;
            if (BeginHeld(held, 0))
            {
                fleet.Report.Add($"Operation {operation.Name} begun: {operation.Summary}");
                // ((1.0.5, B6: "you would be told it is planned") A retake told to him wherever the fleet is, once, as it is planned.)
                if (RetakeOf(tree, held) is BaseDefinition lost)
                    _state.Tell(_state.PlayerSideId, $"{fleet.Commander} ({Commanders.TitleOr(_state, fleet)}): planning to retake {lost.name}.", MessageKind.Fleet, MessageLevel.Routine,
                        _state.Position(lost));
            }
            else
                EndHeld(tree, held, fleet, OrderStatus.Cancelled, begun: false);
        }

        // ((1.0.5, B6) A fleet's held operation that is the retake of a lost base of the side's (its port to take: Invasions.WasOurs): that base;
        // null for any other (the theatre's war plan among them).)
        private BaseDefinition RetakeOf(CommandTree tree, HeldOperation held) =>
            held.Operation.Template == OperationTemplate.Amphibious && tree.Node(held.HolderId)?.Level == CommandLevel.Fleet
            && held.Phases.FirstOrDefault(p => p.Kind == OrderKind.CapturePort) is AdmiraltyOrder capture && _state.Base(capture.BaseId) is BaseDefinition b
            && Invasions.WasOurs(b, held.Operation.SideId) ? b : null;

        // The next phase from `from` that isn't moot begun; false when none is left.
        private bool BeginHeld(HeldOperation held, int from)
        {
            for (int i = from; i < held.Phases.Count; i++)
            {
                AdmiraltyOrder phase = held.Phases[i];
                if (phase.Kind == OrderKind.Interdict && phase.OnLanes && !(_state.Base(phase.BaseId) is BaseDefinition port && LaneInto(phase.SideId, port)))
                {
                    phase.Status = OrderStatus.Cancelled;
                    continue;
                }
                held.Current = i;
                Prime(phase);
                // ((Rework G9: a real order when it fits) In his area and within his means: his to carry out. In his own sector and not: nobody else's
                // ships go there, the fleet drops this phase.)
                CommandTree tree = _state.Command;
                bool his = TakesPhase(tree, held.HolderId, phase);
                if (!his && InHisSector(tree, phase))
                {
                    phase.Status = OrderStatus.Cancelled;
                    continue;
                }
                phase.Status = OrderStatus.Active;
                phase.Issued = _state.Now;
                phase.Deadline = _state.Now.AddHours(phase.DurationHours);
                if (his)
                    GivePhase(tree, held, phase);
                else if (phase.OnLanes)
                    phase.Required = (int)HeldRaidHours;
                return true;
            }
            held.Current = held.Phases.Count;
            return false;
        }

        // --- A phase reaching the player ---------------------------------------------------------------------------------------------

        // Career, the fleet above him, the phase in his sector (a task force's, a task group's or a sector post's; an air base can hold none of these phases: Fits),
        // and his post can do it and has room for it.
        private bool TakesPhase(CommandTree tree, int holderId, AdmiraltyOrder phase)
        {
            if (!InCareer || !(CareerPost is CommandNode post) || post.Level is CommandLevel.Fleet or CommandLevel.Theatre || tree.FleetOf(post)?.Id != holderId)
                return false;
            return tree.SectorOf(post)?.SectorId is string sector && _state.Sectors.SectorAt(phase.Area) == sector
                   && Fits(phase) && CareerRoom(Standing.Where(o => o.SideId == phase.SideId))
                   && (phase.Kind != OrderKind.CapturePort || _state.Base(phase.BaseId) is BaseDefinition port && HisLanding(phase.SideId, port, phase.DurationHours));
        }

        // A phase in a sector post's own sector: no other ships go there, so it is his or nobody's.
        private bool InHisSector(CommandTree tree, AdmiraltyOrder phase) =>
            tree.PlayerNode is CommandNode post && post.Level == CommandLevel.Sector && _state.Sectors.SectorAt(phase.Area) == post.SectorId;

        // The phase given to him as an order of his own: as any order of his (OfferOrder: a Captain's under way at once, a higher post's offered, the promotion points), no
        // pay of the side's; the phase waits on it (RunHeld).
        private void GivePhase(CommandTree tree, HeldOperation held, AdmiraltyOrder phase)
        {
            CommandNode holder = tree.Node(held.HolderId);
            var order = new AdmiraltyOrder
            {
                Kind = phase.Kind, Title = phase.Title, Briefing = phase.Briefing, DurationHours = phase.DurationHours, TargetId = phase.TargetId, TargetShips = phase.TargetShips,
                BaseId = phase.BaseId, Area = phase.Area, AreaNm = phase.AreaNm, ThreatArea = phase.ThreatArea, ThreatNm = phase.ThreatNm, Required = phase.Required, OnLanes = phase.OnLanes,
                SegmentId = phase.SegmentId, CellId = phase.CellId, TargetsKnown = phase.TargetsKnown,
                HeldOperationId = held.Operation.Id,
                PartOf = $"Part of Operation {held.Operation.Name}, {holder?.Commander}.",
                PartOfDetail = $"The fleet is to {held.Operation.Summary} This is phase {phase.Phase} of {held.Phases.Count}.",
            };
            order.TargetHulls.AddRange(phase.TargetHulls);
            phase.PlayerOrderId = OfferOrder(order, phase.SideId).Id;
            // (His to do: no group of the fleet's held for it.)
            phase.LandingGroupId = 0;
        }

        // --- Carrying one on ---------------------------------------------------------------------------------------------------------

        private void RunHeld(CommandTree tree, HeldOperation held, double hours)
        {
            CommandNode holder = tree.Node(held.HolderId);
            // (Under direct control, or come under the player's command by a promotion: over, quietly, as Automatic is what makes it the fleet's own.)
            // ((Rework P9, D2: allied operations under way run to their end) Not one under way as its holder came into his post at
            // a promotion (Inherited): it ends only by its own phases.)
            if (holder == null || !tree.Automatic(holder) && !(held.Inherited && Career.CarryOnRules) || !(held.Phase is AdmiraltyOrder phase))
            {
                EndHeld(tree, held, holder, OrderStatus.Cancelled);
                return;
            }
            // (His to do: it goes as his order goes. Refused, withdrawn or gone: the fleet's own ships take it on.)
            if (phase.PlayerOrderId != 0)
            {
                AdmiraltyOrder order = _state.AdmiraltyOrders.FirstOrDefault(o => o.Id == phase.PlayerOrderId);
                if (order != null && (order.Status == OrderStatus.Active || order.Status == OrderStatus.Offered))
                {
                    holder.Doing = $"Operation {held.Operation.Name}, phase {phase.Phase} of {held.Phases.Count}: yours to carry out";
                    return;
                }
                if (order?.Status == OrderStatus.Completed)
                {
                    PhaseDone(tree, held, holder, phase);
                    return;
                }
                if (order?.Status == OrderStatus.Failed)
                {
                    phase.Status = OrderStatus.Failed;
                    EndHeld(tree, held, holder, OrderStatus.Failed);
                    return;
                }
                // (Refused or withdrawn: the phase back to the fleet, from now, a raid as the fleet counts one.)
                phase.PlayerOrderId = 0;
                phase.Deadline = _state.Now.AddHours(phase.DurationHours);
                if (phase.OnLanes)
                    phase.Required = (int)HeldRaidHours;
            }
            // (In his own sector with nobody to do it: refused there, or under way when he was given that sector: dropped, the next phase begun, no failure.)
            if (InHisSector(tree, phase))
            {
                phase.Status = OrderStatus.Cancelled;
                if (!BeginHeld(held, held.Current + 1))
                    EndHeld(tree, held, holder, OrderStatus.Cancelled);
                return;
            }
            if (HoldsArea(phase))
            {
                if (HeldHolding(phase, warships: true) >= HoldNeeded(phase))
                    phase.Progress += hours;
            }
            else if (phase.OnLanes)
            {
                if (HeldHolding(phase, warships: false) > 0)
                    phase.Progress += hours;
            }
            else if (phase.Kind == OrderKind.CapturePort)
            {
                if (_state.OwnerOf(phase.BaseId) == phase.SideId)
                    phase.Progress = 1;
            }
            else if (phase.Kind == OrderKind.FleetAction)
            {
                FollowHullsOf(phase);
                phase.Progress = Sunk(phase.TargetHulls);
                FollowContact(phase);
            }
            holder.Doing = $"Operation {held.Operation.Name}, phase {phase.Phase} of {held.Phases.Count}: {phase.Title.Substring(phase.Title.IndexOf(':') + 2)}";
            if (Done(phase))
                PhaseDone(tree, held, holder, phase);
            else if (_state.Now >= phase.Deadline)
            {
                phase.Status = OrderStatus.Failed;
                EndHeld(tree, held, holder, OrderStatus.Failed);
            }
            else if (Gone(phase))
            {
                OrderStatus outcome = GoneOutcome(phase);
                phase.Status = outcome;
                if (outcome == OrderStatus.Completed)
                    PhaseDone(tree, held, holder, phase);
                else
                    EndHeld(tree, held, holder, outcome);
            }
        }

        // (A fleet action's area, only as far as the side knows: a fresh contact, or no fog at all. The staff's rough fix is for the first look, Prime.)
        private void FollowContact(AdmiraltyOrder phase)
        {
            if (!(_state.TaskForces.FirstOrDefault(t => t.Id == phase.TargetId) is TaskForce target))
                return;
            if (!_state.Definition.fogOfWar)
                phase.Area = target.Position;
            else if (_state.IntelOf(phase.SideId).Contacts.TryGetValue(target.Id, out Contact seen) && (_state.Now - seen.LastSeen).TotalHours <= EstimateContactHours)
                phase.Area = seen.Position;
        }

        private void PhaseDone(CommandTree tree, HeldOperation held, CommandNode holder, AdmiraltyOrder phase)
        {
            phase.Status = OrderStatus.Completed;
            if (BeginHeld(held, held.Current + 1))
            {
                holder.Report.Add($"Operation {held.Operation.Name}: phase {held.Phase.Phase} of {held.Phases.Count} begun");
                // ((1.0.5, C2; the rule sheet, item 4: "finishes a phase") Said wherever the fleet is; not a phase he carried out himself as his order.)
                if (phase.PlayerOrderId == 0 && AlliedSuccesses.HolderOf(tree, holder) is (var fleet, var sector) && fleet != null)
                {
                    string what = PhaseName(phase);
                    AlliedSuccesses.Record(_state, fleet, sector, SuccessKind.Phase,
                        $"Operation {held.Operation.Name}, phase {phase.Phase} of {held.Phases.Count} done{(what.Length > 0 ? $": {what}" : "")}.", phase.Area);
                }
            }
            else
                EndHeld(tree, held, holder, OrderStatus.Completed);
        }

        // The ships (or with `warships` false the groups) of the side's commanders in a phase's area at sea: any of its groups but those of the player's own post.
        // ((Rework P9, D2) An operation he inherited at a promotion counts its own groups too: those run by their commanders though they are his post's now.)
        private int HeldHolding(AdmiraltyOrder phase, bool warships)
        {
            CommandTree tree = _state.Command;
            bool inherited = Career.CarryOnRules && tree.Held.Any(h => h.Inherited && h.Phases.Contains(phase));
            IEnumerable<TaskForce> there = _state.TaskForces.Where(t => t.SideId == phase.SideId && t.AtSea && t.Convoy == null && GeoPoint.DistanceNm(t.Position, phase.Area) <= phase.AreaNm
                                                                        && Counts(tree, tree.NodeOf(t.Id), inherited));
            return warships ? there.Where(Warships).Sum(t => t.Ships.Count(HoldingWarship)) : there.Count();
        }

        // ((Rework P9, D2) A group the side's commanders may use for an operation: not one of his post's, unless the operation is one he inherited
        // (`inherited`) and the group is still run by its commander (carried on with him).)
        internal static bool Counts(CommandTree tree, CommandNode node, bool inherited) =>
            !tree.HisPostsOwn(node) || inherited && Career.CarryOnRules && tree.Automatic(node);

        // ((1.0.5, B6) `begun` false: one that could not begin (RegisterHeld), never told.)
        private void EndHeld(CommandTree tree, HeldOperation held, CommandNode holder, OrderStatus status, bool begun = true)
        {
            tree.Held.Remove(held);
            held.Operation.Status = status;
            foreach (AdmiraltyOrder pending in held.Phases.Where(p => p.Status == OrderStatus.Pending))
                pending.Status = OrderStatus.Cancelled;
            if (holder == null)
                return;
            // ((1.0.5, B6) A retake told as planned that ends without the base: said once, so that the promise is not left hanging. Taken, the
            // capture's own "<base> is ours." speaks.)
            if (begun && RetakeOf(tree, held) is BaseDefinition lost && _state.OwnerOf(lost.id) != held.Operation.SideId)
                _state.Tell(held.Operation.SideId, $"{holder.Commander} ({Commanders.TitleOr(_state, holder)}): the retake of {lost.name} is called off.", MessageKind.Fleet, MessageLevel.Routine,
                    _state.Position(lost));
            // ((1.0.5, C2; the rule sheet, item 4: "finishes ... an operation, or retakes a base") Said wherever the fleet is: "7th Fleet South:
            // Operation ANVIL accomplished. Subic Bay is ours again.")
            if (begun && status == OrderStatus.Completed && AlliedSuccesses.HolderOf(tree, holder) is (var fleet, var sector) && fleet != null)
            {
                BaseDefinition retaken = RetakeOf(tree, held) is BaseDefinition b && _state.OwnerOf(b.id) == held.Operation.SideId ? b : null;
                AlliedSuccesses.Record(_state, fleet, sector, retaken != null ? SuccessKind.Retake : SuccessKind.Operation,
                    $"Operation {held.Operation.Name} accomplished.{(retaken != null ? $" {retaken.name} is ours again." : "")}",
                    retaken != null ? _state.Position(retaken) : held.Phases.Count > 0 ? held.Phases[held.Phases.Count - 1].Area : default);
            }
            holder.NextOperation = _state.Now.AddHours(HeldCooldownHours);
            string word = status == OrderStatus.Completed ? "accomplished" : status == OrderStatus.Failed ? "failed" : "called off";
            holder.Report.Add($"Operation {held.Operation.Name} {word}");
            holder.Doing = $"Operation {held.Operation.Name} {word}";
        }
    }
}
