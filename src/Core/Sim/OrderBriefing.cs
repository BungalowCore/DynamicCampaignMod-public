using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // An Admiralty order or operation as the game's briefings are (0.17: a briefing for the Admiralty orders, paper
    // on the left, the live map on the right): the message header (from the side's naval command, `command` in
    // campaign.json, to its fleet headquarters, `hq`), then:
    // 1. situation: what the Admiralty learnt and from where (an intelligence-driven order: its report, rough as it came),
    //    else what the operation is about;
    // 2. mission: what to do;
    // 3. execution: an operation's phases in turn (each with its time); an order's time and the area it is about;
    // 4. administration: what it brings, what failing costs;
    // 5. command and signal: how to answer, and until when (an offer), or how far along it is (under way).
    // Told as a story (0.19.1: more storytelling in the briefing, for immersion; Story): the Admiralty's
    // assessment of the report and what is at stake (a base to defend: how near the enemy would be to the next of ours;
    // a convoy: where it is bound), the war so far (bases lost and taken, our last action), the commander's intent, the
    // weather in the area, where to replenish, and a closing. Its words vary with the order (Voice, seeded from its id).
    internal static class OrderBriefing
    {
        public static Briefing Of(CampaignSim sim, AdmiraltyOrder order) => Invariant(() => Build(sim, order));

        public static Briefing Of(CampaignSim sim, AdmiraltyOperation operation) => Invariant(() => Build(sim, operation));

        // Built in the invariant culture (numbers the game's way), the thread's restored after.
        internal static Briefing Invariant(Func<Briefing> build)
        {
            CultureInfo culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                return build();
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }

        private static Briefing Header(CampaignSim sim, string sideId, string subject, DateTime at) => Header(sim.State, sideId, subject, at, chain: true);

        // (0.25) From the state alone: the outcome paper's too (OutcomePaper).
        // ((Rework G4: signed by the direct superior) `chain`: in Career an order's paper, or its outcome's, comes from his superior
        // to him at his post (Career.OrderHeading); without it, the side's naval command to its headquarters.)
        internal static Briefing Header(CampaignState state, string sideId, string subject, DateTime at, bool chain = false)
        {
            SideDefinition side = state.Definition.Side(sideId);
            (string From, string To)? heading = chain && state.IsPlayerSide(sideId) ? Career.OrderHeading(state) : null;
            return new Briefing
            {
                From = heading?.From?.ToUpperInvariant() ?? (!string.IsNullOrWhiteSpace(side?.command) ? side.command.ToUpperInvariant() : "ADMIRALTY"),
                To = heading?.To?.ToUpperInvariant() ?? (!string.IsNullOrWhiteSpace(side?.hq) ? side.hq.ToUpperInvariant() : $"COMMANDER, {(side?.name ?? sideId).ToUpperInvariant()}"),
                Info = "FILE",
                Subject = subject.ToUpperInvariant(),
                DateTimeGroup = ContactBriefing.Dtg(at),
                // ((Rework M1g-2) The naval message's heading: the side's navy, the time sent.)
                Department = SideNavy(state, sideId),
                Classification = NavalMessage.Secret,
                At = at,
            };
        }

        // ((Rework M1g-2) The department printed on a side's papers: its first nation's navy (NavalMessage.Department); null without one.)
        internal static string SideNavy(CampaignState state, string sideId)
        {
            string nation = state?.Definition?.Side(sideId)?.nations?.FirstOrDefault();
            if (nation == null)
                return null;
            NavyDefinition navy = PlayerCommander.NavyOf(state.Definition, nation);
            return NavalMessage.Department(navy?.id, navy?.name);
        }

        private static Briefing Build(CampaignSim sim, AdmiraltyOrder order)
        {
            CampaignState state = sim.State;
            bool defensive = Admiralty.CategoryOf(order.Kind) == OrderCategory.Defensive;
            var voice = new Voice("order", order.Id);
            bool rescue = order.Kind == OrderKind.Rescue, tap = order.Kind == OrderKind.CableTap, seal = order.Kind == OrderKind.SealInsertion;
            Briefing b = Header(sim, order.SideId, $"{(defensive && !rescue ? "WARNING ORDER" : "OPORDER")} - {order.Title}", order.Offered);
            string mission = order.Briefing ?? "";
            BaseDefinition defended = order.Kind == OrderKind.DefendBase && order.BaseId != null ? state.Base(order.BaseId) : null;
            var situation = new List<string>();
            // ((Rework G9) A phase of his fleet's operation reaching him: which, and where it stands.)
            if (order.PartOf != null)
            {
                situation.Add(order.PartOf);
                situation.Add(order.PartOfDetail);
            }
            else if (order.IntelReport != null)
            {
                // The report opens the order's text: the situation; the rest is the mission.
                if (mission.StartsWith(order.IntelReport))
                    mission = mission.Substring(order.IntelReport.Length).Trim();
                situation.Add(order.IntelReport);
                situation.Add($"Source: {SourceOf(order.IntelSource)}.");
                situation.Add(Assessment(sim, order, voice));
            }
            // ((Rework G10) Air support: the front, and why.)
            else if (order.IsAirSupport)
            {
                situation.Add($"{Capital(Admiralty.StaffOf(state.Definition.Side(order.SideId)))} asks for aircraft over the {order.SiteName}.");
                situation.Add(order.StrikeWhy);
            }
            // ((Rework G7) A strike: named by its target (Battles.Where would read "0 nm from Kadena AB"), why the staff
            // offers it, and only what has been seen of it.)
            else if (order.Kind == OrderKind.LandStrike)
            {
                situation.Add($"{Capital(Admiralty.StaffOf(state.Definition.Side(order.SideId)))} sees an opening at {sim.Admiralty.StrikeOpeningAt(order)}.");
                situation.Add(order.StrikeWhy);
                situation.Add(sim.Admiralty.StrikeSeen(order));
            }
            // ((Rework G11, CSAR) A rescue: who is in the water, and who was last seen near them.)
            else if (rescue)
                situation.AddRange(sim.Admiralty.RescueSituation(order));
            // ((Rework G11, Ivy Bells) The campaign's own sentence on its cable.)
            else if (tap)
                situation.Add(state.Definition.cableTap?.story ?? "The enemy's cable can be tapped.");
            // ((Rework G8) A SEAL insertion: why the staff asks for it there, and where the team can go in.)
            else if (seal)
            {
                if (order.StrikeWhy != null)
                    situation.Add(order.StrikeWhy);
                situation.Add($"A {order.SealTeam} can go in about 5 nm off the coast near {state.Base(order.BaseId)?.name}, unseen if the boat is.");
            }
            else
                situation.Add($"{(defensive ? "Our forces are called on to act" : "The Admiralty sees an opening")} {sim.Battles.Where(order.Area)}.");
            // ((Rework G7) A strike's SITUATION is its three lines: the opening, why, what has been seen.)
            if (order.Kind != OrderKind.LandStrike && !order.IsAirSupport && !rescue && !tap && !seal)
            {
                situation.Add(Story.Stakes(state, defended, order.SideId, voice));
                situation.AddRange(Story.SoFar(state, order.SideId, voice, exceptBaseId: order.BaseId));
            }
            b.Add("SITUATION", situation);
            if (order.Kind == OrderKind.LandStrike || order.IsAirSupport)
                mission = sim.Admiralty.StrikeMission(order, state.Base(order.BaseId)?.name);
            else if (rescue)
                mission = sim.Admiralty.RescueMission(order);
            else if (tap)
                mission = sim.Admiralty.TapMission(order);
            else if (seal)
                mission = sim.Admiralty.SealMission(order);
            // ((Rework G8) An insertion's intent names the staff's target there.)
            b.Add("MISSION", new[] { mission, $"Commander's intent: {(order.Kind == OrderKind.LandStrike ? Intent(order.StrikeTarget, voice) : seal && order.SiteName != null ? $"eyes ashore, and the {order.SiteName} out of the war for a while." : Intent(order.Kind, voice))}" });
            var execution = new List<string> { rescue ? $"They last {Rescues.RescueHours:0} hours from the end of the battle: the time already gone is not given back." : Time(order) };
            // ((Rework G7) What can reach it and how to fly it, in place of an area to be in.)
            if (order.Kind == OrderKind.LandStrike || order.IsAirSupport)
            {
                execution.Add(sim.Admiralty.StrikeWithinReach(order));
                execution.Add(Admiralty.StrikeHowOf(order));
            }
            // ((Rework G11, CSAR) Who can reach them, in place of an area to be in.)
            else if (rescue)
                execution.Insert(0, sim.Admiralty.RescueWithinReach(order));
            else if (tap)
            {
                execution.Add(sim.Admiralty.TapWithinReach(order));
                execution.Add(Admiralty.TapRule);
            }
            // ((Rework G8) Who can reach it, the rule, the target, and what the team brings.)
            else if (seal)
            {
                execution.Add(sim.Admiralty.SealWithinReach(order));
                execution.Add(Admiralty.SealRule);
                execution.Add(sim.Admiralty.SealTargetLine(order));
                execution.Add(Admiralty.SealTells);
            }
            else if (order.Kind == OrderKind.CoverConvoy && order.TargetId != 0)
                execution.Add("Area: along the convoy's route, with it.");
            // (A lane to cover: what counts, in place of an area to be in (the circle alone counts nothing).)
            else if (order.Kind == OrderKind.CoverLane)
                execution.Add(sim.Admiralty.CoverLaneCounts(order));
            else if (defended != null)
                execution.Add($"Area: {defended.name} and its approaches, within {order.AreaNm:0} nm.");
            else if (order.AreaNm > 0)
                execution.Add($"Area: within {order.AreaNm:0} nm of a point {sim.Battles.Where(order.Area)}.");
            if (order.ThreatNm > 0)
                execution.Add($"Threat reported within {order.ThreatNm:0} nm of a point {sim.Battles.Where(order.ThreatArea)}.");
            // The weather there when the order was given (the battles' own: Weather.At, the game's weather model; rework C1).
            if (HasArea(order))
                execution.Add($"Weather in the area at {order.Offered:HHmm}Z: {Weather.At(state, order.Area, order.Offered).Describe()}.");
            execution.AddRange(LentShip(state, order.OperationId != 0 ? order.OperationId : order.Id, order.OperationId != 0 ? "operation" : "order"));
            b.Add("EXECUTION", execution);
            var administration = new List<string> { Career.On(state) ? Admiralty.CareerTerms(state, operation: false, offered: order.Status == OrderStatus.Offered)
                : Reward(order.RewardPoints, order.RewardRenown, order.PenaltyRenown, order.Kind == OrderKind.LandStrike || order.IsAirSupport ? "Carried out" : "Done") };
            if (order.PartOf != null)
                administration.Add("If you fail it, the fleet's operation fails.");
            administration.Add(Replenish(state, order, voice));
            b.Add("ADMINISTRATION", rescue ? new List<string> { sim.Admiralty.RescueTerms(order), "Not reached: no penalty." } : tap ? new List<string> { sim.Admiralty.TapTerms(order), "Not done: no penalty." } : administration);
            b.Add("COMMAND AND SIGNAL", new[] { Answer(sim, order.Status, order.OfferLapses, () => sim.Admiralty.ProgressOf(order), free: rescue || tap) });
            b.Closing = rescue ? voice.Pick("closing", "Bring them home.", "Get them out of the water.")
                : defensive ? voice.Pick("closing", "Good luck.", "Hold them.", "Good luck and good hunting.")
                                  : voice.Pick("closing", "Good hunting.", "Good luck.", "Good hunting and good luck.");
            return b;
        }

        private static Briefing Build(CampaignSim sim, AdmiraltyOperation operation)
        {
            var voice = new Voice("operation", operation.Id);
            Briefing b = Header(sim, operation.SideId, $"OPORDER - OPERATION {operation.Name} ({TemplateName(operation.Template)})", operation.Offered);
            List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
            b.Add("SITUATION", new[] { $"The Admiralty orders Operation {operation.Name}: {operation.Summary}" }.Concat(operation.Warning != null ? new[] { $"Staff warning: {operation.Warning}" } : new string[0]).Concat(Story.SoFar(sim.State, operation.SideId, voice)));
            b.Add("MISSION", new[]
            {
                phases.Count == 1 ? $"Carry out Operation {operation.Name}."
                    // ((Rework G7) An optional first phase said so.)
                    : phases.Any(p => p.Optional) ? $"Carry out Operation {operation.Name}, its {phases.Count} phases in turn. If its strike phase fails or runs out of time the landing goes on, only that phase's reward lost; any other phase failed fails the operation."
                    : $"Carry out Operation {operation.Name}, its {phases.Count} phases in turn. A phase failed fails the operation.",
                // ((1.0.1 orders) A counter offered without its hold (AdmiraltyOperations.OfferCounter, Career): its intent the landing's alone.)
                $"Commander's intent: {(phases.Any(p => p.Kind == OrderKind.LandBeach) ? voice.Pick("intent", "a new front opened from the sea. Each phase prepares the landing; none is to cost the assault ships.", "the beachhead made on our terms.") : operation.Template == OperationTemplate.LandStrike && phases.Count > 0 ? Intent(phases[0].StrikeTarget, voice) : operation.Template == OperationTemplate.FrontSupport && phases.Count == 1 ? Intent(OrderKind.AirSupport, voice) : operation.Template == OperationTemplate.CounterLanding && phases.Count == 1 ? "the assault ships sunk before they reach the beach." : Intent(operation.Template, voice))}",
            });
            b.Add("EXECUTION", phases.Select(p => $"Phase {p.Phase}: {Capital(p.Title.Substring(p.Title.IndexOf(':') + 1).Trim())}. {p.Briefing} {Time(p)}"
                                                  + (p.Status != OrderStatus.Pending && p.Status != OrderStatus.Offered ? $" ({StatusOf(p.Status)})" : ""))
                                  .Concat(LentShip(sim.State, operation.Id, "operation")));
            // ((Rework G11, Ivy Bells) A planned tap: what it brings, no cost.)
            if (operation.Template == OperationTemplate.CableTap)
                b.Add("ADMINISTRATION", new[] { sim.Admiralty.TapTerms(phases.First()), "Not done: no penalty." });
            else if (Career.On(sim.State))
                b.Add("ADMINISTRATION", new[] { Admiralty.CareerTerms(sim.State, operation: true, offered: operation.Status == OrderStatus.Offered,
                    counter: operation.Template == OperationTemplate.CounterLanding) });
            else
                b.Add("ADMINISTRATION", phases.Select(p => $"Phase {p.Phase}: +{p.RewardPoints} points, +{p.RewardRenown} renown.")
                    .Append($"{(phases.Count == 1 ? "Done" : "All phases done")}: +{operation.BonusPoints} points, +{operation.BonusRenown} renown more. Failure: -{operation.PenaltyRenown} renown."));
            AdmiraltyOrder current = phases.FirstOrDefault(p => p.Status == OrderStatus.Active);
            b.Add("COMMAND AND SIGNAL", new[] { Answer(sim, operation.Status, operation.OfferLapses, () => current != null ? $"Phase {current.Phase}: {sim.Admiralty.ProgressOf(current)}" : "") });
            b.Closing = voice.Pick("closing", "Good hunting.", "Good luck.", "Good hunting and good luck.");
            return b;
        }

        // ((Rework G6) In Career, the ship lent for this order or operation, when one is
        // (Hull.LoanedFor): where she is and that she is his to order, then his superior's line.
        private static IEnumerable<string> LentShip(CampaignState state, int ownerId, string what)
        {
            if (!Career.On(state))
                yield break;
            foreach (TaskForce group in state.TaskForces)
                foreach (Hull hull in group.Ships)
                {
                    if (hull.LoanedFor != ownerId)
                        continue;
                    string full = Hull.ShortName(hull.Name), code = hull.Name.Length > full.Length ? hull.Name.Substring(full.Length).Trim().Replace('-', ' ') : null;
                    string[] words = full.Split(' ');
                    string bare = words.Length > 1 && words[0].All(char.IsUpper) ? string.Join(" ", words.Skip(1)) : full;
                    string where = !group.AtSea && state.Base(group.PortId) is BaseDefinition port ? $"at {port.name}" : "at sea";
                    yield return $"Attached for this {what}: {full.ToUpperInvariant()}{(code != null ? $" ({code})" : "")}, now {where}, yours to order from receipt.";
                    yield return $"I can spare you the {bare} for this one; she goes back when it is done.";
                }
        }

        // An order has an area when it was given one (not the default point at 0, 0).
        private static bool HasArea(AdmiraltyOrder order) => order.Area.Lat != 0 || order.Area.Lon != 0;

        // The Admiralty's reading of its report: what the enemy is likely about, and, for a convoy, what it carries and
        // where to (the convoy is ours: known).
        private static string Assessment(CampaignSim sim, AdmiraltyOrder order, Voice voice)
        {
            switch (order.Kind)
            {
                case OrderKind.Intercept:
                    return "Assessment: " + voice.Pick("assessment", "the enemy means to strike before we can concentrate.",
                                                       "a raid in strength. It will not linger once seen.", "the enemy is feeling for our weak points.");
                case OrderKind.CoverConvoy:
                    string to = sim.State.TaskForces.FirstOrDefault(t => t.Id == order.TargetId)?.Convoy is Convoy convoy ? sim.State.Base(convoy.ToBaseId)?.name : null;
                    return to == null ? "Assessment: the enemy is after our supply." : voice.Pick("assessment",
                        $"Assessment: the enemy is after our supply. The convoy carries fuel and weapons for {to}, and {to} depends on it.",
                        $"Assessment: the convoy is the target. What it carries keeps {to} in the war.");
                case OrderKind.DefendBase:
                    return "Assessment: " + voice.Pick("assessment", "the assault is imminent.", "an assault in strength. Expect it to be pressed home.");
                case OrderKind.Shadow:
                    return "Assessment: " + voice.Pick("assessment", "purpose unknown. We must know where the enemy goes before it strikes.", "the force is moving with a purpose we have yet to read.");
                // ((Rework N4) On the lanes, and Cover lane: AdmiraltyLanes.)
                case OrderKind.Interdict when order.OnLanes:
                    return "Assessment: " + voice.Pick("assessment", "the port lives on the shipping of these lanes.", "every ton sunk on these lanes is a ton the port goes without.");
                case OrderKind.Interdict:
                    return "Assessment: " + voice.Pick("assessment", "the enemy's forward bases live on these convoys.", "cut this run and the enemy's forward bases go short.");
                case OrderKind.CoverLane:
                    return "Assessment: " + voice.Pick("assessment", "the enemy is working our shipping on this lane; every day it stays cut, the bases behind it go short.",
                                                       "a raider on our lane. Left alone, it will strangle the bases it feeds.");
                case OrderKind.HuntSubmarine:
                    return "Assessment: " + voice.Pick("assessment", "left alone, it will find our convoys.", "a submarine on our lanes ties down escorts we need elsewhere.");
                default:
                    return null;
            }
        }

        // The commander's intent: what matters most in the order.
        private static string Intent(OrderKind kind, Voice voice) => kind switch
        {
            OrderKind.Intercept => voice.Pick("intent", "meet the enemy well forward and break up the attack before it reaches its target.",
                                              "the enemy force turned back or sunk before it can strike."),
            OrderKind.CoverConvoy => voice.Pick("intent", "the convoy arrives. The escort's first duty is the merchant ships, not the hunt.",
                                                "the merchant ships brought in. Do not be drawn off them."),
            OrderKind.HuntSubmarine => voice.Pick("intent", "keep the submarine down and moving until it can be killed.", "a submarine kept down is a submarine not attacking; sink it if you can."),
            OrderKind.Interdict => voice.Pick("intent", "the merchant ships. The escort only as far as it stands in the way.", "the enemy's supply cut. Every hull sunk counts."),
            OrderKind.Blockade => voice.Pick("intent", "nothing goes in or out.", "the port closed to the enemy for as long as we hold the station."),
            OrderKind.CapturePort => voice.Pick("intent", "the port taken, the troops ashore with as few losses as the task allows.", "the port in our hands, the assault ships kept afloat."),
            OrderKind.DefendBase => voice.Pick("intent", "the assault ships sunk at sea, before a man gets ashore.", "the base held. The landing is to be broken up at sea."),
            OrderKind.Shadow => voice.Pick("intent", "see without being drawn into a fight. Report; engage only if the chance is too good to miss.",
                                           "keep the enemy in sight and keep us informed."),
            OrderKind.Barrier => voice.Pick("intent", "nothing passes the line unseen.", "the line held, and every contact on it reported."),
            OrderKind.ClearRoute => voice.Pick("intent", "the route swept clear ahead of the convoy.", "no submarine left in the convoy's path."),
            // ((Rework N4) Cover lane: AdmiraltyLanes.)
            OrderKind.CoverLane => voice.Pick("intent", "the lane kept open: a force on station over the shipping until the threat is gone.", "the merchant traffic protected where it is most exposed."),
            OrderKind.PrepareBeach => voice.Pick("intent", "the approaches to the beach ours before the landing ships come in.", "the waters off the beach held, so the landing meets no surprise at sea."),
            OrderKind.LandBeach => voice.Pick("intent", "the troops ashore and the beachhead established, with as few losses as the task allows.", "a beachhead that holds, the assault ships kept afloat."),
            OrderKind.LandStrike => Intent(LandTargetKind.Airfield, voice),
            OrderKind.AirSupport => voice.Pick("intent", "the enemy on that front weakened for as long as the aircraft keep coming.", "aircraft over the front, day after day, until it tells on the ground."),
            OrderKind.Rescue => voice.Pick("intent", "our people out of the water.", "every crew we can reach brought home."),
            OrderKind.CableTap => voice.Pick("intent", "the tap laid and the boat away.", "the cable tapped, unseen if it can be."),
            OrderKind.SealInsertion => voice.Pick("intent", "the team ashore and the boat away.", "eyes ashore, and their target out of the war for a while."),
            _ => voice.Pick("intent", "the enemy's main force brought to battle and its capital ships sunk.", "a decisive action, on our terms."),
        };

        // ((Rework G7) A land strike's, by what it is about.)
        private static string Intent(LandTargetKind target, Voice voice) => target switch
        {
            LandTargetKind.Depot => voice.Pick("intent", "the depot's output cut, and what it feeds left short.", "the depot hit hard enough that its lanes run thin."),
            LandTargetKind.Port => voice.Pick("intent", "the port's stocks burnt, so that what sails from it sails short.", "the stocks on the quays destroyed."),
            // ((Rework G7) A land site: what a hit does is said above; here only how.)
            >= LandTargetKind.CorpsHeadquarters => voice.Pick("intent", "one blow heavy enough to count, while the site can still be found.", "the site hit once and hit hard, then home."),
            _ => voice.Pick("intent", "the runway broken, what flies from it held on the ground.", "the field out of the fight for a day or more."),
        };

        private static string Intent(OperationTemplate template, Voice voice) => template switch
        {
            OperationTemplate.SeaControl => voice.Pick("intent", "these waters made ours: enemy warships kept out, enemy shipping stopped.", "command of the sea in the area, held."),
            OperationTemplate.Amphibious => voice.Pick("intent", "the port taken. Each phase prepares the landing; none is to cost the assault ships.", "the landing made on our terms."),
            OperationTemplate.ConvoyRun => voice.Pick("intent", "the convoy in, with as many merchant ships as can be saved.", "the supply delivered. Everything else serves that."),
            OperationTemplate.CounterLanding => voice.Pick("intent", "the landing broken up at sea, then the base held against whatever gets through.", "the assault ships sunk before they reach the beach."),
            OperationTemplate.Blockade => Intent(OrderKind.Blockade, voice),
            OperationTemplate.Barrier => Intent(OrderKind.Barrier, voice),
            OperationTemplate.LaneRaid => Intent(OrderKind.Interdict, voice),
            OperationTemplate.AswArea => voice.Pick("intent", "the area swept clear of submarines and kept so.", "no submarine left free to work these waters."),
            OperationTemplate.LandStrike => Intent(LandTargetKind.Airfield, voice),
            OperationTemplate.FrontSupport => voice.Pick("intent", "the enemy on that front cut off from his railhead, then worn down from the air.", "the front relieved: his rail broken first, aircraft over his line after."),
            OperationTemplate.CableTap => Intent(OrderKind.CableTap, voice),
            OperationTemplate.SealInsertion => Intent(OrderKind.SealInsertion, voice),
            _ => voice.Pick("intent", "find the enemy's main force and bring it to battle on our terms.", "a fleet action the enemy cannot refuse."),
        };

        // Where to replenish: the nearest harbour of ours to the order's area.
        private static string Replenish(CampaignState state, AdmiraltyOrder order, Voice voice)
        {
            if (!HasArea(order))
                return null;
            var (harbour, nm) = Story.Nearest(state, order.Area, x => x.kind != BaseKind.AirBase && state.OwnerOf(x.id) == order.SideId);
            if (harbour == null)
                return null;
            // ((Rework G7) A strike's reads the same, whichever voice the order drew.)
            string from = $"Replenishment: {harbour.name}, {nm:0} nm from the area.";
            return nm < Story.SamePlaceNm ? $"Replenishment: {harbour.name}, in the area."
                : order.Kind == OrderKind.LandStrike || order.IsAirSupport ? from : voice.Pick("replenish", from, $"Nearest harbour of ours: {harbour.name}, {nm:0} nm.");
        }

        private static string Time(AdmiraltyOrder order)
        {
            double days = order.DurationHours / 24;
            string span = days >= 2 ? $"{days:0} days" : $"{order.DurationHours:0} hours";
            return order.Status == OrderStatus.Active ? $"Due {TimeText.At(order.Deadline)}." : $"Time: up to {span} from its start.";
        }

        // ((Rework G7, the naval message) A strike's: "Carried out: +100 points, +80 renown.")
        private static string Reward(int points, int renown, int penalty, string done = "Done") =>
            $"{done}: +{points} points, +{renown} renown." + (penalty > 0 ? $" Failed: -{penalty} renown." : "");

        // ((Rework G4) In Career a refusal costs promotion points: said with the answer.)
        // ((Rework G11, CSAR) `free`: declining costs nothing, so no word of refusing.)
        private static string Answer(CampaignSim sim, OrderStatus status, DateTime lapses, Func<string> progress, bool free = false) => status switch
        {
            OrderStatus.Offered when Career.On(sim.State) && !free => $"Acknowledge: accept, decline, or answer later from the Admiralty panel, before {TimeText.At(lapses)}. Declined or left unanswered, it counts as refused.",
            // ((Rework G4) A Captain's, issued under way.)
            OrderStatus.Active when Career.PlayerNode(sim.State) is CommandNode post && !Admiralty.MayRefuse(post)
                => $"Under way on receipt: not an offer, not to be declined. Acknowledge. {progress()}",
            OrderStatus.Offered => $"Acknowledge: accept, decline, or answer later from the Admiralty panel, before {TimeText.At(lapses)}.",
            OrderStatus.Active => $"Under way. {progress()}",
            _ => StatusOf(status) + ".",
        };

        private static string StatusOf(OrderStatus status) => status switch
        {
            OrderStatus.Completed => "Done",
            OrderStatus.Failed => "Failed",
            OrderStatus.Declined => "Declined",
            OrderStatus.Lapsed => "Lapsed",
            OrderStatus.Cancelled => "Withdrawn",
            OrderStatus.Active => "Under way",
            OrderStatus.Pending => "To come",
            _ => "Offered",
        };

        // The source as a briefing names it, with how far it is to be trusted.
        private static string SourceOf(string source) => source switch
        {
            "our sensors" => "our own sensors, reliable",
            "agent" => "agent report, usually reliable",
            "satellite" => "satellite reconnaissance, fairly reliable",
            "SOSUS" => "SOSUS, position approximate",
            "signals" => "signals intelligence, unconfirmed",
            _ => source ?? "unknown",
        };

        public static string TemplateName(OperationTemplate template) => template switch
        {
            OperationTemplate.SeaControl => "sea control",
            OperationTemplate.Amphibious => "amphibious",
            OperationTemplate.ConvoyRun => "convoy run",
            OperationTemplate.CounterLanding => "counter-landing",
            // ((Rework G5) The planner's one-phase types.)
            OperationTemplate.Blockade => "blockade",
            OperationTemplate.Barrier => "barrier",
            OperationTemplate.LaneRaid => "lane raid",
            OperationTemplate.AswArea => "submarine hunt",
            // (Rework G7)
            OperationTemplate.LandStrike => "land strike",
            // (Rework G10)
            OperationTemplate.FrontSupport => "front support",
            OperationTemplate.CableTap => "cable tap",
            OperationTemplate.SealInsertion => "SEAL insertion",
            _ => "fleet action",
        };

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
