using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The Admiralty outcome paper (0.25: a panel pops up when an Admiralty order is complete): how one of the player's orders
    // or operations ended (CampaignState.OrderOutcome, taken as it ended: Admiralty.Paper), told as its briefing was (OrderBriefing,
    // laid out by BriefingPaper): from the side's naval command to its fleet headquarters, the subject what became of it ("ORDER
    // CARRIED OUT - INTERCEPT THE FORCE SENT AGAINST DESRON 15"), then:
    // 1. order: what it was, and since when;
    // 2. result: how it ended and why (an operation's phases in turn);
    // 3. administration: the points and renown it brought or cost (an operation's phases' and its bonus apart), the rank it brought,
    //    and where the side stands now;
    // 4. remarks: the staff's word on it (Voice, seeded from its id).
    // Who speaks is the side's staff (Admiralty.StaffOf: "the Main Naval Staff" for Red Tide's red, "the Admiralty" else); a war-plan
    // order is told as the war plan's objective, with what comes next in the plan.
    internal static class OutcomePaper
    {
        public static Briefing Of(CampaignState state, OrderOutcome outcome) => OrderBriefing.Invariant(() => Build(state, outcome));

        private static Briefing Build(CampaignState state, OrderOutcome o)
        {
            if (o.Captured != null)
                return Captured(state, o);
            var voice = new Voice("outcome", o.Id);
            string staff = Admiralty.StaffOf(state.Definition.Side(o.SideId));
            Briefing b = OrderBriefing.Header(state, o.SideId, $"{Subject(o)} - {o.Title}", o.At, chain: o.Career);
            bool operation = o.OperationId != 0;

            var order = new List<string> { Capital(o.Title) + (operation ? $" ({OrderBriefing.TemplateName(o.Template)})." : ".") };
            if (o.Issued != default)
                order.Add(o.Status == OrderStatus.Lapsed ? $"Offered {TimeText.At(o.Issued)}; not answered." : $"Under way since {TimeText.At(o.Issued)}.");
            b.Add(o.WarPlan ? "WAR PLAN ORDER" : operation ? "OPERATION" : "ORDER", order);

            // ((Rework G10) An operation whose phases say it all has no Why.)
            var result = new List<string> { $"{StatusText(o)}. {o.Why}".TrimEnd() };
            // ((Rework G10) A line of its own under the Why.)
            if (o.ResultNote != null)
                result.Add(o.ResultNote);
            result.AddRange(o.Phases);
            b.Add("RESULT", result);

            var figures = new List<string>();
            // ((Rework G4) In Career: his promotion points only (no renown; the side's points are paid all the same, not shown).)
            // ((Rework G8) A SEAL insertion carried out in part: the team went, the boat was lost.)
            if (o.Part)
                figures.Add("No pay: the boat was lost.");
            else if (o.Career)
                figures.Add(o.CareerPoints > 0 ? $"Promotion points: +{o.CareerPoints}.{(o.RescueWill > 0 ? $" War will +{o.RescueWill.ToString("0.#", CultureInfo.InvariantCulture)}." : "")}"
                    : o.CareerPoints < 0 ? $"Promotion points: {o.CareerPoints}{(o.Status == OrderStatus.Lapsed ? " (left unanswered: refused)" : "")}."
                    : "Nothing earned, nothing lost.");
            else if (operation)
            {
                if (o.PhasePoints > 0 || o.PhaseRenown > 0)
                    figures.Add($"Earned in {(o.Phases.Count == 1 ? "its phase" : "its phases")}: +{o.PhasePoints} points, +{o.PhaseRenown} renown.");
                figures.Add(o.Template == OperationTemplate.CableTap && o.Status == OrderStatus.Completed ? "No points or renown: the intelligence is the reward."
                    : o.Status == OrderStatus.Completed ? $"Its bonus: +{o.Points} points, +{o.Renown} renown."
                    : o.Status == OrderStatus.Failed ? $"Its failure: {Renown(o.Renown)}{(o.Phases.Count == 1 ? "." : "; what its phases earned is kept.")}"
                    : "No bonus, no penalty.");
            }
            else
                figures.Add(o.Kind == OrderKind.CableTap && o.Status == OrderStatus.Completed ? "No points or renown: the intelligence is the reward."
                    : o.Status == OrderStatus.Completed ? $"Earned: +{o.Points} points, +{o.Renown} renown{(o.RescueWill > 0 ? $", war will +{o.RescueWill.ToString("0.#", CultureInfo.InvariantCulture)}" : "")}."
                    : o.Status == OrderStatus.Failed ? $"Cost: {Renown(o.Renown)} (the rank you hold is kept)."
                    : "Nothing earned, nothing lost.");
            if (o.Promotion != null)
                figures.Add(Career.On(state) ? $"Promotion: your renown brings the rank of {o.Promotion}." : "Your renown has opened a new Shipyard tier.");
            b.Add("ADMINISTRATION", figures);

            b.Add("REMARKS", new[] { Remark(state, o, staff, voice) });
            b.Closing = o.Status == OrderStatus.Completed ? voice.Pick("closing", "Well done.", "Congratulations.", "Good work.")
                : o.Status == OrderStatus.Failed ? voice.Pick("closing", "Carry on.", "Do better next time.")
                : "Carry on.";
            return b;
        }

        // ((Rework SAR) An enemy commander taken with his flagship's survivors (Sim/Rescues: OrderOutcome.Captured): from the
        // side's naval command, "PRISONER OF WAR - THE COMMANDER OF ... TAKEN PRISONER", then the capture, his interrogation (package O's dossiers
        // and reports will draw on it: nothing claimed of what he says), the war will it brought.
        private static Briefing Captured(CampaignState state, OrderOutcome o)
        {
            var voice = new Voice("captured", o.Id);
            string staff = Admiralty.StaffOf(state.Definition.Side(o.SideId));
            Briefing b = OrderBriefing.Header(state, o.SideId, $"PRISONER OF WAR - {o.Title}", o.At);
            string place = o.Why != null ? $" {o.Why}" : "";
            b.Add("CAPTURE", new[]
            {
                $"{Capital(o.Captured)} was picked up from the sea with the survivors of {o.CapturedFlagship ?? "his flagship"}{place}.",
                o.CapturedGroup != null ? $"{o.CapturedGroup} has lost its commander; it carries on under its next senior officer." : null,
            });
            b.Add("INTERROGATION", new[]
            {
                voice.Pick("interrogation", "He is held for interrogation by the intelligence staff. What he gives up will come in their reports.",
                           "He has been handed over to the intelligence staff for questioning. Anything of value will follow in their reports."),
            });
            // (The war will's line only under the rules that have it (WarWill.On).)
            if (WarWill.On(state))
                b.Add("ADMINISTRATION", new[] { $"War will: +{Rescues.CommanderWill:0.#} (an enemy commander in our hands)." });
            b.Add("REMARKS", new[] { voice.Pick("remark", $"{Capital(staff)} notes it with satisfaction.", $"{Capital(staff)} congratulates the rescuers.") });
            b.Closing = voice.Pick("closing", "Well done.", "Good work.");
            return b;
        }

        // The paper's subject, before its title.
        private static string Subject(OrderOutcome o)
        {
            if (o.WarPlan)
                return o.Status switch
                {
                    OrderStatus.Completed => "WAR PLAN OBJECTIVE TAKEN",
                    OrderStatus.Failed => "WAR PLAN OBJECTIVE NOT TAKEN",
                    OrderStatus.Lapsed => "WAR PLAN ORDER LAPSED",
                    _ => "WAR PLAN ORDER WITHDRAWN",
                };
            // ((Rework G8) A SEAL insertion carried out in part, planned or not.)
            if (o.Part)
                return "ORDER PARTLY CARRIED OUT";
            if (o.OperationId != 0)
                return o.Status switch
                {
                    OrderStatus.Completed => "OPERATION ACCOMPLISHED",
                    OrderStatus.Failed => "OPERATION FAILED",
                    OrderStatus.Lapsed => "OPERATION OFFER LAPSED",
                    _ => "OPERATION CALLED OFF",
                };
            return o.Status switch
            {
                OrderStatus.Completed => "ORDER CARRIED OUT",
                OrderStatus.Failed => "ORDER FAILED",
                OrderStatus.Lapsed => "OFFER LAPSED",
                _ => "ORDER WITHDRAWN",
            };
        }

        // The heading above the paper (the window's coloured line, as a briefing's kind).
        public static string Heading(OrderOutcome o) => o.Captured != null ? "COMMANDER CAPTURED" : o.Part ? "ORDER PARTLY CARRIED OUT" : o.Status switch
        {
            OrderStatus.Completed => o.OperationId != 0 ? "OPERATION ACCOMPLISHED" : o.WarPlan ? "OBJECTIVE TAKEN" : "ORDER CARRIED OUT",
            OrderStatus.Failed => o.OperationId != 0 ? "OPERATION FAILED" : o.WarPlan ? "OBJECTIVE NOT TAKEN" : "ORDER FAILED",
            OrderStatus.Lapsed => "OFFER LAPSED",
            _ => o.OperationId != 0 ? "OPERATION CALLED OFF" : "ORDER WITHDRAWN",
        };

        // The window's title: who sends it ("Admiralty", "Main Naval Staff").
        public static string WindowTitle(CampaignState state, OrderOutcome o)
        {
            string staff = Admiralty.StaffOf(state.Definition.Side(o.SideId));
            return Capital(staff.StartsWith("the ") ? staff.Substring(4) : staff);
        }

        // ((Rework G8, the design's view 5) An insertion carried out in part: "Carried out in part.")
        private static string StatusText(OrderOutcome o) => o.Part ? "Carried out in part" : o.Status switch
        {
            OrderStatus.Completed => o.OperationId != 0 ? "Accomplished" : "Carried out",
            OrderStatus.Failed => "Failed",
            OrderStatus.Lapsed => "Lapsed",
            _ => o.OperationId != 0 ? "Called off" : "Withdrawn",
        };

        // Renown lost: "-30 renown"; none when there was none to lose.
        private static string Renown(int renown) => renown < 0 ? $"{renown} renown" : "no renown lost";

        // The staff's word: a war-plan order's as the plan's objective, with what comes next; any other's by how it ended.
        private static string Remark(CampaignState state, OrderOutcome o, string staff, Voice voice)
        {
            string Staff = Capital(staff);
            if (o.WarPlan)
            {
                string objective = o.WarPlanName ?? state.Base(o.BaseId)?.name ?? "the objective";
                string place = state.Base(o.BaseId)?.name ?? "the objective";
                switch (o.Status)
                {
                    case OrderStatus.Completed:
                        // (The plan's next entry of the side, not yet dealt with: it follows.)
                        bool more = (state.Definition.warPlan ?? new List<WarPlanEntry>())
                            .Any(e => e.side == o.SideId && !state.WarPlanDealtWith.Contains(e.Key) && state.OwnerOf(e.target) != o.SideId);
                        return $"{Staff} confirms the war plan's objective {objective} met: {place} is ours. "
                               + (more ? "The plan's next objective follows by separate order." : "It was the last objective of the plan as it stands.");
                    case OrderStatus.Failed:
                        return $"The war plan's objective {objective} was not met in the time set. The order will not be issued again; {place} is still ours to take when we can.";
                    case OrderStatus.Lapsed:
                        return o.Moot ? $"{Staff} withdraws the offer: its objective no longer stands. The plan moves on without it."
                            : $"{Staff} had no answer. The plan moves on without it: the order will not be issued again.";
                    default:
                        return $"{Staff} withdraws the order: its objective no longer stands.";
                }
            }
            // ((Rework G8, the design's view 5) The team went, the boat was lost.)
            if (o.Part)
                return $"{Staff} notes the price paid.";
            switch (o.Status)
            {
                case OrderStatus.Completed:
                    return voice.Pick("remark", $"{Staff} notes it with satisfaction.", $"It is entered in your record. {Staff} is pleased.",
                                      $"{Staff} has taken note: the fleet has done what was asked of it.");
                case OrderStatus.Failed:
                    return o.Renown < 0
                        ? voice.Pick("remark", $"{Staff} expected better. The renown lost stands; the rank you hold is kept.",
                                     $"{Staff} has taken note. The rank you hold is kept; the renown lost stands.")
                        : voice.Pick("remark", $"{Staff} expected better.", $"{Staff} has taken note.");
                case OrderStatus.Lapsed:
                    return o.Moot ? $"{Staff} withdraws the offer: what it was about is gone. Nothing is held against you."
                        // (In Career a lapse is a refusal and costs promotion points: its figures say how many.)
                        : $"{Staff} took the silence as a refusal{(o.Career ? "" : ", at no cost")}. Other orders will follow.";
                default:
                    return "No fault of yours: neither credit nor penalty.";
            }
        }

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
