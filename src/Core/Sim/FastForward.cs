using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework E2: player-controlled fast-forward) The player's fast-forward: the FAST-FORWARD button on the top
    // bar runs the campaign "until something needs me", "until a date" (date and hour) or "until the operation is ready" (an Admiralty
    // operation under way), as fast as the simulation can go (Run: steps of CampaignSim.MaxStepSeconds for a slice of real time a frame;
    // the game redraws the map between slices). It stops on the player's stops (FastForwardStops, the Options panel's "Fast-forward
    // stops") and on those that always stop. A contact that matches no stop follows its groups' rules of engagement: under Avoid contact
    // they have tried to break away already (CampaignSim: Battles.AvoidsByItself); one that couldn't, or under any other rules, is
    // auto-resolved here (AutoResolveContact), as the contact screen's Auto-resolve would with its groups as they come (those in contact),
    // and reported only. Outside a fast-forward nothing changes (contacts pause, the Pause-on options as
    // before). What happened on the way is kept in Record, for the "While you were away" report (E3).
    internal sealed class FastForward
    {
        public const double StepSeconds = CampaignSim.MaxStepSeconds;
        // The groups idle or low on ammunition looked at once a game hour (the fuel's warnings are Logistics' own, as told).
        public const double GroupCheckHours = 1;
        // Low on ammunition: the group's worst-armed ship at or under this (Logistics.AmmoLevel), as the fuel's 25 % warning.
        public const double LowAmmo = 0.3;

        private readonly CampaignSim _sim;
        private readonly FastForwardStops _stops;
        private readonly string _player;
        // The operation's phase under way when it began (Target Operation): ready once it is no longer under way.
        private readonly int _phaseOrderId;
        // The groups already idle or low as it began: only a group that becomes so stops it.
        private readonly HashSet<int> _idle = new HashSet<int>(), _lowAmmo = new HashSet<int>();
        private DateTime _nextGroupCheck;
        // (The newest battle report seen, by identity: the list is trimmed to Battles.ReportsKept, so a count goes wrong
        // in a long campaign.)
        private BattleReport _lastReport;

        public readonly FastForwardRecord Record;
        public bool Running { get; private set; }
        public FastForwardTarget Target => Record.Target;
        public DateTime? Until => Record.Until;
        // (The player's flagship's battle is an important battle.) The flagship's group, by mover id; 0 while the campaign has none (a
        // flagship comes with Career mode's commands: until then no battle is important for it).
        // ((Rework F1) Kept on the simulation, the commanders' battles reading the same: CampaignSim.FlagshipId.)
        public int FlagshipId { get => _sim.FlagshipId; set => _sim.FlagshipId = value; }

        private FastForward(CampaignSim sim, FastForwardStops stops, FastForwardTarget target, DateTime? until, AdmiraltyOperation operation)
        {
            _sim = sim;
            _stops = stops ?? new FastForwardStops();
            _player = sim.State.PlayerSideId;
            CampaignState state = sim.State;
            Record = new FastForwardRecord
            {
                Target = target, Until = until, OperationId = operation?.Id ?? 0, OperationName = operation?.Name,
                Started = state.Now, Ended = state.Now, WillChangesFrom = state.WarWill.Dropped + state.WarWill.Changes.Count,
            };
            foreach (SideDefinition side in state.Definition.sides)
                Record.WillAtStart[side.id] = Record.WillAtEnd[side.id] = WarWill.Of(state, side.id);
            if (operation != null)
                _phaseOrderId = ActivePhase(state, operation)?.Id ?? 0;
            _lastReport = state.Reports.LastOrDefault();
            foreach (TaskForce group in OurGroups())
            {
                if (Idle(group))
                    _idle.Add(group.Id);
                if (LowOnAmmo(group))
                    _lowAmmo.Add(group.Id);
            }
            _nextGroupCheck = state.Now.AddHours(GroupCheckHours);
            _seen = new Before(this);
            // ((Rework E3) The sea lanes' abstract attacks, as they happen (not the sinkings' list, trimmed after
            // Lanes.SinkingDays, nor a battle's lane traffic, whose merchants its own report lists).)
            if (sim.Attrition != null)
                sim.Attrition.Attacked += OnLaneAttack;
            // ((Rework F1) The contacts our commanders settle within a step, which never come to Contact.)
            sim.CommanderSettled += OnCommanderSettled;
            Running = true;
        }

        // A fast-forward begun now, or null with why it can't (said to the player): something waits for them already, a date not ahead,
        // an operation not under way.
        public static FastForward Start(CampaignSim sim, FastForwardStops stops, FastForwardTarget target, DateTime? until, int operationId, out string refused)
        {
            refused = CannotStart(sim);
            AdmiraltyOperation operation = null;
            if (refused == null && target == FastForwardTarget.Date && !(until > sim.State.Now))
                refused = "Pick a date and hour ahead of the campaign's clock.";
            if (refused == null && target == FastForwardTarget.Operation)
            {
                operation = RunningOperations(sim.State).FirstOrDefault(o => o.Id == operationId);
                if (operation == null)
                    refused = "That operation is no longer under way.";
            }
            return refused != null ? null : new FastForward(sim, stops, target, target == FastForwardTarget.Date ? until : null, operation);
        }

        // Why the clock can't run on its own now (the campaign screen adds its own: a paper open, the deployment scene, a watched battle).
        public static string CannotStart(CampaignSim sim)
        {
            CampaignState state = sim.State;
            if (state.PendingEngagement != null)
                return "A contact waits for you: settle it first.";
            if (state.PendingMerge != null || sim.Held)
                return "Finish sorting your groups first.";
            if (state.Decided && !state.VictoryShown)
                return "The war is decided.";
            // ((Audit L38) Not once the war is decided: an old save's conquest left its offer standing, with no paper to answer it.)
            if (state.WarWill.Offer != null && !state.Decided)
                return "A peace offer waits for your answer.";
            return null;
        }

        // The player's Admiralty operations under way (a phase active): the "until the operation is ready" choices.
        public static List<AdmiraltyOperation> RunningOperations(CampaignState state) =>
            state.Operations.Where(o => o.SideId == state.PlayerSideId && o.Status == OrderStatus.Active && ActivePhase(state, o) != null).ToList();

        // An operation's phase under way.
        public static AdmiraltyOrder ActivePhase(CampaignState state, AdmiraltyOperation operation) =>
            operation.Phases.Select(id => state.AdmiraltyOrders.FirstOrDefault(o => o.Id == id)).FirstOrDefault(o => o?.Status == OrderStatus.Active);

        // STOP (the banner's button, Space, Esc).
        public void StopByPlayer() => End(FastForwardStop.Player, "You stopped the fast-forward.", null, 0);

        // Steps of StepSeconds until `budgetSeconds` of real time have gone (by `wallClock`; null: no limit, the tests), `maxSteps` have
        // run, or it stops. Returns the steps run. A step that throws ends it (Failed) and the error goes on to the caller.
        public int Run(double budgetSeconds, Func<double> wallClock, int maxSteps = int.MaxValue)
        {
            int run = 0;
            double started = wallClock?.Invoke() ?? 0;
            CampaignState state = _sim.State;
            while (Running && run < maxSteps)
            {
                // (A contact from before the step, set between frames: settled or stopped on as any.)
                if (state.PendingEngagement != null)
                    Contact(state.PendingEngagement);
                if (!Running)
                    break;
                if (_sim.ClockStopped)
                {
                    // (Said what holds it.)
                    PendingMerge merge = state.PendingMerge;
                    Mover met = merge != null ? state.Mover(merge.FromId) ?? state.Mover(merge.IntoId) : null;
                    End(FastForwardStop.ClockHeld, merge != null ? "Two of your groups met to merge: sort their ships out." : "The clock is held: a panel waits for you.",
                        met?.Position, met?.Id ?? 0);
                    break;
                }
                DateTime next = state.Now.AddSeconds(StepSeconds);
                if (Target == FastForwardTarget.Date && Until is DateTime until && next > until)
                    next = until;
                // (The messages are cleared by the campaign screen once a frame, after the run: counted from the start again then.)
                Before before = _seen;
                if (before.Messages > state.Messages.Count)
                    before.Messages = 0;
                try
                {
                    _sim.Advance(next);
                }
                catch (Exception e)
                {
                    Record.Error = e.ToString();
                    End(FastForwardStop.Failed, "The campaign hit an error while fast-forwarding.", null, 0);
                    throw;
                }
                run++;
                After(before);
                if (wallClock != null && wallClock() - started >= budgetSeconds)
                    break;
            }
            return run;
        }

        // What a step is looked at against: the state as the last step left it (or as the run began), so that what changes between two
        // steps (a frame's end) is seen too.
        private Before _seen;

        // ((Audit L21) One kept for the run and taken again after each step in place (Take), in plain loops: a new one a step
        // before, a copy of every base's holder and two sets through LINQ.)
        private sealed class Before
        {
            public int Messages;
            public int Outcomes;
            public readonly HashSet<int> Offered = new HashSet<int>(), Phases = new HashSet<int>();
            public readonly Dictionary<string, string> Owners = new Dictionary<string, string>();

            public Before(FastForward run) => Take(run);

            public void Take(FastForward run)
            {
                CampaignState state = run._sim.State;
                string player = run._player;
                Messages = state.Messages.Count;
                Outcomes = 0;
                foreach (var outcome in state.Outcomes)
                    if (outcome.SideId == player)
                        Outcomes++;
                Offered.Clear();
                Phases.Clear();
                foreach (AdmiraltyOrder o in state.AdmiraltyOrders)
                {
                    if (o.SideId != player)
                        continue;
                    if (o.Status == OrderStatus.Offered)
                        Offered.Add(o.Id);
                    if (o.OperationId != 0 && o.Status == OrderStatus.Active)
                        Phases.Add(o.Id);
                }
                foreach (AdmiraltyOperation o in state.Operations)
                    if (o.SideId == player && o.Status == OrderStatus.Offered)
                        Offered.Add(o.Id);
                Owners.Clear();
                foreach (KeyValuePair<string, string> owner in state.BaseOwner)
                    Owners[owner.Key] = owner.Value;
            }
        }

        // A step looked at. (Its contact first, settled or stopped on, so that a contact matching no stop is never left
        // to the player by another stop of the same step.) Then what the step (and settling its contact: a landing beaten, a base taken)
        // brought, kept (Record), and the first stop it meets, in this order (Look): the war decided, a peace offer or a war-will threshold,
        // a base lost, our landing, the Admiralty, the news marked as stops; then the groups, the run's target.
        private void After(Before before)
        {
            CampaignState state = _sim.State;
            if (Running && state.PendingEngagement != null)
                Contact(state.PendingEngagement);
            Look(before);
            if (Running && state.Now >= _nextGroupCheck)
            {
                _nextGroupCheck = state.Now.AddHours(GroupCheckHours);
                Groups();
            }
            if (Running && Target == FastForwardTarget.Date && Until is DateTime until && state.Now >= until)
                End(FastForwardStop.DateReached, $"{TimeText.At(until)}: the date you chose.", null, 0);
            if (Running && Target == FastForwardTarget.Operation)
                OperationReady();
            _seen.Take(this);
        }

        private readonly List<SideMessage> _news = new List<SideMessage>();
        private static readonly FastForwardStop[] LandingStops = { FastForwardStop.LandingAshore, FastForwardStop.LandingBeaten };

        // What changed since `before`: kept, and stopped on if it is a stop.
        private void Look(Before before)
        {
            CampaignState state = _sim.State;
            Record.Ended = state.Now;
            foreach (SideDefinition side in state.Definition.sides)
                Record.WillAtEnd[side.id] = WarWill.Of(state, side.id);
            // ((L21) The step's news in a kept list, plain loops.)
            List<SideMessage> news = _news;
            news.Clear();
            for (int i = before.Messages; i < state.Messages.Count; i++)
                if (state.IsPlayerSide(state.Messages[i].SideId))
                    news.Add(state.Messages[i]);
            foreach (SideMessage m in news)
                if (m.Level != MessageLevel.Routine || m.Stop != FastForwardStop.None)
                    Record.Messages.Add(m);
            foreach (KeyValuePair<string, string> owner in state.BaseOwner)
                if (!before.Owners.TryGetValue(owner.Key, out string was) || was != owner.Value)
                    Record.BaseChanges.Add(new FastForwardBaseChange { BaseId = owner.Key, From = was, To = owner.Value, At = state.Now });
            KeepReports();

            if (state.Decided && !state.VictoryShown)
                End(FastForwardStop.WarDecided, "The war is decided.", null, 0);
            // (WarEnding: pressure, the talks opening, an offer: the game pauses on them whatever the options say.)
            if (Running && state.WarWill.PauseNow)
            {
                bool offer = state.WarWill.Offer is PeaceOffer o && o.SideId != _player && o.At == state.Now;
                SideMessage said = null;
                for (int i = news.Count - 1; i >= 0 && said == null; i--)
                    if (news[i].Kind == MessageKind.Other && news[i].Level == MessageLevel.Alert)
                        said = news[i];
                End(offer ? FastForwardStop.PeaceOffer : FastForwardStop.WarWillThreshold,
                    said?.Text ?? (offer ? "The enemy offers peace." : "A war-will threshold is crossed."), null, 0);
            }
            string lost = null;
            if (Running)
                foreach (KeyValuePair<string, string> owner in state.BaseOwner)
                    if (before.Owners.TryGetValue(owner.Key, out string was) && was == _player && owner.Value != _player)
                    {
                        lost = owner.Key;
                        break;
                    }
            if (lost != null)
            {
                BaseDefinition b = state.Base(lost);
                End(FastForwardStop.BaseLost, $"{b?.name ?? lost} has fallen to the enemy.", b != null ? state.Position(b) : (GeoPoint?)null, 0);
            }
            // ((L21) Plain loops, no lambdas: a closure over `always` each pass, every step.)
            foreach (FastForwardStop always in LandingStops)
                if (Running && FirstNews(news, always, any: false) is SideMessage landing)
                    End(always, landing.Text, landing.Where, landing.MoverId);
            // ((Rework P7, package D) An enemy warning ALWAYS stops a fast-forward (no new tick box),
            // whatever its switch: a port's imminent landing is filed as BaseThreatened (one stop per message: the kind it is filed under, not
            // whether it stops). Before the Admiralty: its offer follows the report, and one told in the same step is kept in the record, never
            // the stop's reason. After a contact or an important battle the same step brought: he is wanted there first.)
            if (Running && FirstWarning(news) is SideMessage warning)
                StopOn(FirstContactOrBattle(news) ?? warning);
            if (Running)
                Admiralty(before);
            // ((Audit M14) A lane attack's stop waits while its hour's other attacks are still to be made (a few a step,
            // LaneAttrition.AttacksWaiting: minutes), so what they sink is in the record as when they were made in one step.)
            bool waiting = _sim.Attrition?.AttacksWaiting == true;
            if (Running && FirstNews(news, FastForwardStop.None, any: true, holdLane: waiting) is SideMessage stop)
                StopOn(stop);
            else if (Running && waiting && _laneStop == null)
                _laneStop = FirstNews(news, FastForwardStop.LaneAttacked, any: false, holdLane: false, stopsOnly: true);
            if (Running && !waiting && _laneStop != null)
                StopOn(_laneStop);
        }

        // A lane attack's stop held back until its hour's attacks are all made (Look).
        private SideMessage _laneStop;

        // ((Rework P7) A counter-landing's port: its first phase's (the Defend order, AdmiraltyOperations.OfferCounter), or null.)
        private static string CounterPort(CampaignState state, AdmiraltyOperation operation)
        {
            if (operation.Phases.Count == 0)
                return null;
            int first = operation.Phases[0];
            foreach (AdmiraltyOrder o in state.AdmiraltyOrders)
                if (o.Id == first)
                    return o.BaseId;
            return null;
        }

        // ((Rework P7) The step's first enemy warning told to him as an alert (IntelReports.TellWarning), or null.)
        private static SideMessage FirstWarning(List<SideMessage> news)
        {
            foreach (SideMessage m in news)
                if (m.IntelWarning && m.Level == MessageLevel.Alert && m.Stop != FastForwardStop.None)
                    return m;
            return null;
        }

        // ((Rework P7) The step's first contact or important battle his switches stop on, or null.)
        private SideMessage FirstContactOrBattle(List<SideMessage> news)
        {
            foreach (SideMessage m in news)
                if ((m.Stop == FastForwardStop.AnyContact || m.Stop == FastForwardStop.ImportantBattle) && _stops.Stops(m.Stop))
                    return m;
            return null;
        }

        // Ended on a message marked as a stop.
        private void StopOn(SideMessage stop)
        {
            Record.StopGain = stop.Gain;
            Record.StopReport = stop.IntelWarning ? stop.IntelReport : 0;
            // ((Rework P7, package D) A warning's Last stops line its own sentence (IntelWarnings.StopLine); the record keeps the message.)
            End(stop.Stop, stop.Text, stop.Where, stop.MoverId, Intel.IntelWarnings.StopLine(_sim.State, stop));
        }

        // The first of the step's news that is a `stop` stop; with `any`, the first that is any stop the player's options stop on
        // (`holdLane`: not a lane attack's, held back meanwhile); `stopsOnly`: a `stop` stop the player's options stop on.
        private SideMessage FirstNews(List<SideMessage> news, FastForwardStop stop, bool any, bool holdLane = false, bool stopsOnly = false)
        {
            foreach (SideMessage m in news)
            {
                bool hit = any ? m.Stop != FastForwardStop.None && _stops.Stops(m.Stop) && !(holdLane && m.Stop == FastForwardStop.LaneAttacked)
                               : m.Stop == stop && (!stopsOnly || _stops.Stops(m.Stop));
                if (hit)
                    return m;
            }
            return null;
        }

        // (Target Operation) The phase under way as it began is over: the next begins, or the operation has ended.
        private void OperationReady()
        {
            CampaignState state = _sim.State;
            AdmiraltyOrder phase = state.AdmiraltyOrders.FirstOrDefault(o => o.Id == _phaseOrderId);
            if (phase != null && phase.Status == OrderStatus.Active)
                return;
            AdmiraltyOperation operation = state.Operations.FirstOrDefault(o => o.Id == Record.OperationId);
            AdmiraltyOrder next = operation != null && operation.Status == OrderStatus.Active ? ActivePhase(state, operation) : null;
            string name = Record.OperationName ?? "The operation";
            End(FastForwardStop.OperationReady,
                next != null ? $"{name}: phase {phase?.Phase} is over ({Status(phase)}); phase {next.Phase}, {next.Title}, begins."
                             : $"{name}: {(operation == null ? "over" : Status(operation.Status))}.",
                null, 0);
        }

        private static string Status(AdmiraltyOrder order) => order == null ? "over" : Status(order.Status);

        internal static string Status(OrderStatus status) => status switch
        {
            OrderStatus.Completed => "done",
            OrderStatus.Failed => "failed",
            OrderStatus.Cancelled => "called off",
            _ => status.ToString().ToLowerInvariant(),
        };

        // (Admiralty offer or phase.) A new offer (an order or an operation), an operation's next phase begun, or one of our
        // orders or operations ended (its outcome paper waits until the run stops).
        private void Admiralty(Before before)
        {
            CampaignState state = _sim.State;
            if (!_stops.Admiralty)
                return;
            // ((Audit L21) Plain loops: every step of a run, its lambdas over `before` and `phase` cost a closure
            // each call.)
            AdmiraltyOrder offer = null, phase = null;
            foreach (AdmiraltyOrder o in state.AdmiraltyOrders)
            {
                if (o.SideId != _player)
                    continue;
                if (offer == null && o.Status == OrderStatus.Offered && !before.Offered.Contains(o.Id) && o.OperationId == 0
                    && !(o.Kind == OrderKind.DefendBase && Intel.IntelWarnings.LandingWarnedLately(state, o.BaseId)))
                    offer = o;
                if (phase == null && o.OperationId != 0 && o.Status == OrderStatus.Active && !before.Phases.Contains(o.Id))
                    phase = o;
            }
            AdmiraltyOperation operation = null;
            // ((Rework P7, package D, D4: "one stop per message") The Admiralty's offer against a landing (a Defend order, a counter-landing) within
            // IntelWarnings.NoDoubleStopHours of a landing warning told to him does not stop the run again: the warning stopped or paused it.
            // (Only an offer about the warned landing's port, and only if the clock did stop: IntelWarnings.LandingWarnedLately.)
            foreach (AdmiraltyOperation o in state.Operations)
                if (o.SideId == _player && o.Status == OrderStatus.Offered && !before.Offered.Contains(o.Id)
                    && !(o.Template == OperationTemplate.CounterLanding && Intel.IntelWarnings.LandingWarnedLately(state, CounterPort(state, o))))
                {
                    operation = o;
                    break;
                }
            if (operation != null)
            {
                // ((Rework G3) A counter to a landing is no part of a board.)
                int offers = operation.Template == OperationTemplate.CounterLanding ? 1
                    : state.Operations.Count(o => o.SideId == _player && o.Status == OrderStatus.Offered && o.Template != OperationTemplate.CounterLanding);
                End(FastForwardStop.AdmiraltyOffer, offers > 1 ? $"The Admiralty offers {offers} operations." : $"The Admiralty offers operation {operation.Name}.", null, 0);
                return;
            }
            if (offer != null)
            {
                End(FastForwardStop.AdmiraltyOffer, $"The Admiralty offers an order: {offer.Title}.", offer.Area, 0);
                return;
            }
            if (phase != null)
            {
                string name = null;
                foreach (AdmiraltyOperation o in state.Operations)
                    if (o.Id == phase.OperationId)
                    {
                        name = o.Name;
                        break;
                    }
                End(FastForwardStop.AdmiraltyPhase, $"{name ?? "An operation"}: phase {phase.Phase} begins, {phase.Title}.", phase.Area, 0);
                return;
            }
            int ended = 0;
            OrderOutcome last = null;
            foreach (OrderOutcome o in state.Outcomes)
                if (o.SideId == _player)
                {
                    ended++;
                    last = o;
                }
            if (ended > before.Outcomes)
            {
                // ((Rework SAR) An enemy commander captured is no order: its own words.)
                End(FastForwardStop.AdmiraltyPhase, last.Captured != null ? $"{last.Title}." : $"Admiralty: {last.Title}, {Status(last.Status)}.", last.Where, 0);
            }
        }

        // A contact: stopped on (an important battle, any contact, our convoy in it, as the stops say), else settled by its rules: an
        // Avoid contact group that broke away never comes here (CampaignSim); the rest is auto-resolved and reported.
        private void Contact(Engagement engagement)
        {
            CampaignState state = _sim.State;
            string where = _sim.Battles.Where(engagement.Point);
            // ((Rework G8, G8a: played or broken off, never auto-resolved) A SEAL insertion always stops, whatever the stops say.)
            if (engagement.Insertion != null)
            {
                End(FastForwardStop.ImportantBattle, $"Contact {where}: the SEAL insertion off {state.Base(engagement.Insertion.BaseId)?.name ?? "the coast"} waits for you.", engagement.Point,
                    OursIn(engagement)?.Id ?? 0);
                return;
            }
            string important = BattleImportance.Why(BattleImportance.Of(_sim, engagement, FlagshipId));
            // ((Rework M1a) In Career a contact outside the player's command reaches here only when its commanders couldn't
            // settle it (an error, CommandBattles.LastError): it stops, said plainly, for the player to settle it.)
            if (!CommandBattles.PlayersBattle(state, engagement))
            {
                // (Or with a group or a flight of his in reach of it: it stops for his word, join or stay out.)
                List<Mover> mine = CommandBattles.HisInReach(_sim, engagement);
                if (mine.Count > 0)
                    End(FastForwardStop.AnyContact, $"Contact {where}: another command's battle with {mine[0].Name}{(mine.Count > 1 ? $" and {mine.Count - 1} more" : "")} of yours in reach. Join it or stay out.",
                        engagement.Point, mine[0].Id);
                else
                    End(FastForwardStop.AnyContact, $"Contact {where}, outside your command: its commanders could not settle it, settle it yourself.", engagement.Point,
                        OursIn(engagement)?.Id ?? 0);
                return;
            }
            // ((1.0.1 package 5, item 15: the player is asked) Our commanders' contact with a group or flight he runs himself in reach of
            // it (CommandBattles.HisInReach): it stops for his word, join or stay out.)
            if (CommandBattles.Commanders(state, engagement) && CommandBattles.HisInReach(_sim, engagement) is List<Mover> his && his.Count > 0)
            {
                End(FastForwardStop.AnyContact, $"Contact {where}: your commanders' battle with {his[0].Name}{(his.Count > 1 ? $" and {his.Count - 1} more" : "")} of yours in reach. Join it or stay out.",
                    engagement.Point, his[0].Id);
                return;
            }
            // ((Rework F1) Our commanders' contact that they call the player for (CommandBattles: their "Call me for"; one they don't
            // call for was settled in the step itself): it always stops.)
            if (CommandBattles.Commanders(state, engagement) && CommandBattles.Asks(CommandBattles.Call(state, engagement), important != null))
            {
                End(important != null ? FastForwardStop.ImportantBattle : FastForwardStop.AnyContact,
                    $"Contact {where}: the commander calls you{(string.IsNullOrEmpty(important) ? "" : $" ({important})")}.", engagement.Point, OursIn(engagement)?.Id ?? 0);
                return;
            }
            // ((Rework P6, B7: it always stops) The first battle of a game master's keyed landing at a base of his (its approach
            // or its battle ashore, whichever came first: AI.EnemyLandings.FirstBattle), whatever his stops say, in the existing line; its later
            // contacts follow his stops. (Career: a base outside his command's contact never comes here, above.)
            if (AI.EnemyLandings.FirstBattle(state, engagement))
            {
                // ((Package B) Its reason the battle's own (BattleImportance), none named when there is none to say.)
                End(FastForwardStop.ImportantBattle, string.IsNullOrEmpty(important) ? $"Contact {where}: an important battle." : $"Contact {where}: an important battle ({important}).",
                    engagement.Point, OursIn(engagement)?.Id ?? 0);
                return;
            }
            if (important != null && _stops.ImportantBattle)
            {
                // (Decided by what our side hasn't identified: no reason given.)
                End(FastForwardStop.ImportantBattle, important.Length == 0 ? $"Contact {where}: an important battle." : $"Contact {where}: an important battle ({important}).",
                    engagement.Point, OursIn(engagement)?.Id ?? 0);
                return;
            }
            if (_stops.AnyContact)
            {
                End(FastForwardStop.AnyContact, $"Contact {where}.", engagement.Point, OursIn(engagement)?.Id ?? 0);
                return;
            }
            if (_stops.ConvoysAndLanes && engagement.Contacts.FirstOrDefault(m => m.SideId == _player && m is TaskForce t && t.Convoy != null) is Mover convoy)
            {
                End(FastForwardStop.ConvoyAttacked, $"{convoy.Name} is attacked {where}.", engagement.Point, convoy.Id);
                return;
            }
            string settled = AutoResolveContact(engagement);
            if (settled != null)
                Record.Contacts.Add($"{TimeText.At(state.Now)}: contact {where}, {settled}.");
            KeepReports();
        }

        private Mover OursIn(Engagement engagement) => engagement.Contacts.FirstOrDefault(m => m.SideId == _player);

        // The contact settled as the contact screen's Auto-resolve settles it with its groups as they come (ContactDefaults, which the screen
        // uses too: the same deployment, plan, seed, carriers' ready flights stood down, the battle fought to its end and applied); with
        // nothing of ours to deploy, an enemy landing left to the garrison (the screen's "Leave to the garrison"). How it went, or null when it
        // couldn't be settled (the run stops on it: the contact waits for the player, Failed). Its report kept to be marked seen as the run
        // ends (Settled: the "While you were away" report shows it, not the report window one after another).
        private string AutoResolveContact(Engagement engagement)
        {
            CampaignState state = _sim.State;
            try
            {
                Deployment deployment = ContactDefaults.Preset(_sim, engagement);
                // (A defence sortie of none is a row the screen shows at 0: nothing that flies.)
                deployment.Sorties.RemoveAll(s => s.Count <= 0);
                Landing landing = engagement.Landing;
                string how;
                if (ContactDefaults.Empty(deployment))
                {
                    if (landing == null || state.IsPlayerSide(landing.AttackerSideId))
                    {
                        _sim.Battles.Part(engagement);
                        state.PendingEngagement = null;
                        return "no forces of ours in it: they parted";
                    }
                    _sim.Invasions.LeaveToGarrison(engagement);
                    how = "left to the garrison";
                }
                else
                {
                    BattlePlan plan = ContactDefaults.Plan(_sim, engagement, deployment);
                    AutoResolve.Outcome outcome = ContactDefaults.Fight(_sim, plan, ContactDefaults.Seed(engagement));
                    ContactDefaults.Apply(_sim, plan, outcome);
                    how = engagement.AvoidFailed ? "could not break away: auto-resolved" : "auto-resolved";
                }
                if (state.Reports.LastOrDefault(r => r.EngagementId == engagement.Id) is BattleReport report)
                    Record.Settled.Add(report);
                // (Over all the same: a contact left waiting would stop the clock.)
                if (state.PendingEngagement == engagement)
                {
                    _sim.Battles.Part(engagement);
                    state.PendingEngagement = null;
                }
                return how;
            }
            catch (Exception e)
            {
                Record.Error = e.ToString();
                End(FastForwardStop.Failed, $"A contact {_sim.Battles.Where(engagement.Point)} could not be auto-resolved: settle it yourself.", engagement.Point, 0);
                return null;
            }
        }

        // The battle reports of ours made since it began, kept for the report (left unseen: E3's report shows them).
        // (After the last one seen, by identity: one trimmed away by Battles.ReportsKept means every report kept is newer.)
        private void KeepReports()
        {
            List<BattleReport> reports = _sim.State.Reports;
            int from = _lastReport == null ? 0 : reports.LastIndexOf(_lastReport) + 1;
            for (int i = from; i < reports.Count; i++)
                if (reports[i].PlayerSideId == _player && !Record.Battles.Contains(reports[i]))
                    Record.Battles.Add(reports[i]);
            _lastReport = reports.LastOrDefault() ?? _lastReport;
        }

        // Once a game hour (GroupCheckHours), with "a group idle, or low on fuel or ammunition" ticked: one of our task forces at sea newly
        // idle (no course, no mission) or newly low on ammunition. (Fuel: Logistics' own warnings, marked LowFuel.)
        private void Groups()
        {
            if (!_stops.GroupsIdleOrLow)
                return;
            foreach (TaskForce group in OurGroups())
            {
                bool idle = Idle(group), low = LowOnAmmo(group);
                bool newlyIdle = idle && _idle.Add(group.Id), newlyLow = low && _lowAmmo.Add(group.Id);
                if (!idle)
                    _idle.Remove(group.Id);
                if (!low)
                    _lowAmmo.Remove(group.Id);
                if (Running && newlyIdle)
                    End(FastForwardStop.GroupIdle, $"{group.Name} is idle: no course and no mission.", group.Position, group.Id);
                else if (Running && newlyLow)
                    End(FastForwardStop.LowAmmo, $"{group.Name} is low on ammunition.", group.Position, group.Id);
            }
        }

        // ((Audit L36) In Career, those of the player's post only: the others report to their own superiors, M1a.)
        private IEnumerable<TaskForce> OurGroups() =>
            _sim.State.TaskForces.Where(t => t.SideId == _player && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(_sim.State, t)).ToList();

        // (Not one keeping a station of its own: sortied to defend its base against a landing (Defending), waiting at sea
        // for its flights to land (CarrierAir.WaitsForRecovery), or met with another to merge.)
        private bool Idle(TaskForce group)
        {
            CampaignState state = _sim.State;
            return group.Route.Count == 0 && group.Mission == null && !group.LeavingPort(state.Now) && !state.Defending.ContainsKey(group.Id)
                   && !(_sim.Deck?.WaitsForRecovery(group) ?? false) && state.PendingMerge?.FromId != group.Id && state.PendingMerge?.IntoId != group.Id;
        }

        private bool LowOnAmmo(TaskForce group) => _stops.GroupsIdleOrLow && group.Ships.Min(s => _sim.Logistics.AmmoLevel(s)) <= LowAmmo;

        private void End(FastForwardStop why, string text, GeoPoint? where, int moverId, string lastLine = null)
        {
            if (!Running)
                return;
            Running = false;
            Record.Stop = why;
            Record.StopText = text;
            Record.StopWhere = where;
            Record.StopMoverId = moverId;
            Record.Ended = _sim.State.Now;
            // ((Rework M1g-3b) In the Options' Last stops, with the line its banner and report say (the run's own ends are no
            // event's: LastStops.KindOf).)
            LastStops.Record(_sim.State, LastStops.KindOf(why), true, lastLine ?? text, where);
            // (The reports made meanwhile (the battles it settled, base strikes, any other) don't come up one after
            // another as it stops: they are in its record, for the "While you were away" report (E3).)
            KeepReports();
            foreach (BattleReport report in Record.Battles)
                report.Seen = true;
            if (_sim.Attrition != null)
                _sim.Attrition.Attacked -= OnLaneAttack;
            _sim.CommanderSettled -= OnCommanderSettled;
        }

        // ((Rework F1) A contact left to our commanders while it runs: in the record's contacts, as one it settled itself, its report kept.)
        private void OnCommanderSettled(Engagement engagement, string how)
        {
            if (!Running || engagement == null)
                return;
            Record.Contacts.Add($"{TimeText.At(_sim.State.Now)}: contact {_sim.Battles.Where(engagement.Point)}, left to the commander: {how}.");
            if (_sim.State.Reports.LastOrDefault(r => r.EngagementId == engagement.Id) is BattleReport report && !Record.Settled.Contains(report))
                Record.Settled.Add(report);
        }

        // ((Rework E3) The lanes' shipping sunk while it runs: ours by the enemy's attacks, the enemy's by ours (each told to the attacker's
        // side as it happens, LaneAttrition: what we know of his).)
        private void OnLaneAttack(LaneAttack attack)
        {
            if (!Running || attack?.Attacker == null || !(attack.Tonnes > 0))
                return;
            if (attack.Attacker.SideId == _player)
                Record.TheirShippingT += attack.Tonnes;
            else
                Record.OurShippingT += attack.Tonnes;
        }

        // (Called off from outside, not by the player (the campaign screen couldn't lay its banner, the map closed):
        // ended as a failure, with why.
        public void Abandon(string why) => End(FastForwardStop.Failed, why, null, 0);
    }

    internal enum FastForwardTarget
    {
        NeedsMe,
        Date,
        Operation,
    }

    // (Rework E2) The stops the player chooses (the Options panel's "Fast-forward stops", kept in options.json: Game/Session/ModOptions);
    // the defaults below. The rest always stop (Always).
    internal sealed class FastForwardStops
    {
        public bool ImportantBattle = true, Admiralty = true;
        public bool BaseAttacked, Raids, AnyContact, ConvoysAndLanes, GroupsIdleOrLow, Deliveries;
        // (Rework H4: a fast-forward stop for a front moving or a key city falling, and for a base of yours threatened; the
        // defaults: "one of our bases threatened" on, it asks for the ships in port to sail within 24 h; "a front
        // moves" off, frequent in a long land campaign.)
        public bool Fronts, BaseThreatened = true;
        // (Rework F1) One of our commanders' missions done or impossible: it needs orders (on by default).
        public bool CommanderNeedsOrders = true;

        public static bool Always(FastForwardStop stop) => stop switch
        {
            FastForwardStop.WarWillThreshold or FastForwardStop.PeaceOffer or FastForwardStop.BaseLost or FastForwardStop.LandingAshore
                or FastForwardStop.LandingBeaten or FastForwardStop.Award or FastForwardStop.Career or FastForwardStop.DateReached or FastForwardStop.OperationReady or FastForwardStop.WarDecided
                or FastForwardStop.ClockHeld or FastForwardStop.Player or FastForwardStop.Failed or FastForwardStop.OutOfFuel
                // ((Rework P7, package D) An enemy warning: always, no switch.)
                or FastForwardStop.IntelWarning => true,
            _ => false,
        };

        public bool Stops(FastForwardStop stop) => Always(stop) || stop switch
        {
            FastForwardStop.ImportantBattle => ImportantBattle,
            FastForwardStop.AdmiraltyOffer or FastForwardStop.AdmiraltyPhase => Admiralty,
            FastForwardStop.BaseAttacked => BaseAttacked,
            FastForwardStop.RaidInbound => Raids,
            FastForwardStop.AnyContact => AnyContact,
            FastForwardStop.ConvoyAttacked or FastForwardStop.LaneAttacked => ConvoysAndLanes,
            FastForwardStop.GroupIdle or FastForwardStop.LowFuel or FastForwardStop.LowAmmo => GroupsIdleOrLow,
            FastForwardStop.DeliveryArrived => Deliveries,
            FastForwardStop.FrontMoved => Fronts,
            FastForwardStop.BaseThreatened => BaseThreatened,
            FastForwardStop.CommanderNeedsOrders => CommanderNeedsOrders,
            _ => false,
        };
    }

    // (Rework E2) An important battle, which a fast-forward stops on (ON by default): a carrier or capital ship (CapitalTonnes,
    // 20,000 t) on either side, a landing force, the player's flagship, or OurUnits ships and aircraft of ours or more.
    internal static class BattleImportance
    {
        public const int OurUnits = 10;

        // (Judged on the true state; but what our side hasn't identified is never named: EnemyCapitalKnown and
        // EnemyLandingKnown say whether the enemy's are.)
        internal sealed class Facts
        {
            public bool OurCapital, EnemyCapital, EnemyCapitalKnown, Landing, EnemyLanding, EnemyLandingKnown, Flagship;
            public int Ours;
        }

        // Why it is important; "" when it is only for what our side hasn't identified (the stop then says "an important battle" alone);
        // null when it isn't.
        public static string Why(Facts facts)
        {
            if (facts.Flagship)
                return "your flagship";
            if (facts.Landing)
                return "a landing force";
            if (facts.EnemyLanding && facts.EnemyLandingKnown)
                return "an enemy landing force";
            if (facts.OurCapital && facts.EnemyCapital && facts.EnemyCapitalKnown)
                return "carriers or capital ships on both sides";
            if (facts.OurCapital)
                return "one of our carriers or capital ships";
            if (facts.EnemyCapital && facts.EnemyCapitalKnown)
                return "an enemy carrier or capital ship";
            if (facts.Ours >= OurUnits)
                return $"{facts.Ours} of our ships and aircraft";
            if (facts.EnemyCapital || facts.EnemyLanding)
                return "";
            return null;
        }

        // The contact's facts: ours are those the contact screen ticks (Core/Sim/ContactDefaults: in contact; the fast-forward's auto-resolve
        // deploys them); the enemy's those in contact and within reach (all would fight: Battles.Plan). A landing of ours or one at a base
        // of ours (Engagement.Landing) is told by the contact itself; an enemy group with troops aboard met at sea, as an enemy capital ship,
        // is known when our side has it identified (no fog of war: always).
        public static Facts Of(CampaignSim sim, Engagement engagement, int flagshipId = 0)
        {
            string player = engagement.PlayerSideId;
            CampaignState state = sim.State;
            List<Mover> ours = engagement.Contacts.Where(m => m.SideId == player).ToList();
            List<Mover> theirs = engagement.Contacts.Where(m => m.SideId != player).Union(sim.Battles.InReach(engagement, engagement.EnemySideId)).ToList();
            bool Capital(Mover m) => m is TaskForce t && t.Ships.Any(h => IsCapital(sim.Catalog, h));
            bool Lifting(Mover m) => m is TaskForce t && sim.Invasions.Aboard(t).Count > 0;
            bool Identified(Mover m) => !state.Definition.fogOfWar || state.IntelOf(player).Contacts.TryGetValue(m.Id, out Contact c) && c.Identified;
            return new Facts
            {
                OurCapital = ours.Any(Capital),
                EnemyCapital = theirs.Any(Capital),
                EnemyCapitalKnown = theirs.Any(m => Capital(m) && Identified(m)),
                Landing = engagement.Landing != null || ours.Any(Lifting),
                EnemyLanding = theirs.Any(Lifting),
                EnemyLandingKnown = theirs.Any(m => Lifting(m) && Identified(m)),
                Flagship = flagshipId != 0 && ours.Any(m => m.Id == flagshipId),
                Ours = ours.Sum(m => m is TaskForce t ? t.Ships.Count : m is Flight f ? f.Airframes.Count : 0),
            };
        }

        // A carrier (CarrierAir.IsCarrier: a Kiev too; the Carrier and CVS roles) or a ship of CapitalTonnes or more.
        public static bool IsCapital(IUnitCatalog catalog, Hull hull)
        {
            ShipSpec spec = catalog.Ship(hull.UnitIni);
            return spec != null && (spec.HasRole("Carrier") || spec.HasRole("CVS") || CarrierAir.IsCarrier(catalog, spec, hull) || spec.DisplacementT >= AI.Commander.CapitalTonnes);
        }
    }

    // (Rework E2) What a fast-forward went through, for the "While you were away" report (E3): its target, when it began and ended, why it
    // stopped (where, and the group), both sides' war will at its start and end (and the war-will log's changes from WillChangesFrom on),
    // the battle reports of ours made meanwhile (those it auto-resolved left unseen for E3 to show), the contacts it settled, the bases
    // that changed hands, and the player's news (notices, alerts and news marked as stops). Not saved: the report is read as it stops.
    internal sealed class FastForwardRecord
    {
        public FastForwardTarget Target;
        public DateTime? Until;
        public int OperationId;
        public string OperationName;
        public DateTime Started, Ended;
        public FastForwardStop Stop;
        // ((Rework H4) The news it stopped on is good for us: SideMessage.Gain.)
        public bool StopGain;
        public string StopText;
        // ((Rework P7, package U) The warning it stopped on, its report's id (SideMessage.IntelReport); 0: none.)
        public int StopReport;
        public GeoPoint? StopWhere;
        public int StopMoverId;
        public readonly Dictionary<string, double> WillAtStart = new Dictionary<string, double>(), WillAtEnd = new Dictionary<string, double>();
        // (As a sequence number, the war-will log being trimmed to WarWillState.MaxChanges: its changes since the start,
        // WillChanges.)
        public int WillChangesFrom;
        public readonly List<BattleReport> Battles = new List<BattleReport>();
        // Those of Battles it settled itself (auto-resolved, left to the garrison). (All of Battles are marked seen as it stops.)
        public readonly List<BattleReport> Settled = new List<BattleReport>();
        public readonly List<string> Contacts = new List<string>();
        public readonly List<FastForwardBaseChange> BaseChanges = new List<FastForwardBaseChange>();
        public readonly List<SideMessage> Messages = new List<SideMessage>();
        public string Error;
        // ((Rework E3) The sea lanes' shipping sunk by the abstract attacks while it ran (FastForward.OnLaneAttack), tonnes: ours, and the
        // enemy's by our groups.)
        public double OurShippingT, TheirShippingT;

        // The war-will log's changes made since it began (those still kept).
        public List<WarWillChange> WillChanges(CampaignState state)
        {
            int from = Math.Max(0, WillChangesFrom - state.WarWill.Dropped);
            return state.WarWill.Changes.Skip(from).ToList();
        }
    }

    internal sealed class FastForwardBaseChange
    {
        public string BaseId, From, To;
        public DateTime At;
    }
}
