using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // One operation of another command's, as the Command tab's list and the map's ring read it.
    internal sealed class OtherOperation
    {
        public HeldOperation Held;
        public AdmiraltyOrder Phase;
        public CommandNode Holder;
        // (Null: a post with nobody named, the theatre's "Theatre command".)
        public CommanderPerson Person;
        public string Fleet, Who, Code, Type, PhaseLine, PhaseShort, Doing, Target, TargetLine, Deadline, DeadlineLine, DeadlineFull, Status, Plate, PlateLine;
        public bool Behind;
    }

    // ((Rework G9-7) What the other commands are doing on their own
    // account (CommandTree.Held: never one he has handed down, which stays his), read only, from the fleet post up: a fleet post, the theatre post, Theatre Commander. Soonest deadline
    // first. Worked out only when the list or the map's ring is looked at (their signatures read integers; this runs on a change or the slow clock), never per frame.
    internal sealed partial class Admiralty
    {
        public const string StatusOnCourse = "ON COURSE", StatusInContact = "IN CONTACT", StatusBehind = "BEHIND";
        // The share of a phase's time left under which one that can't be counted by hours (a port to take, a fleet to bring to battle) is behind.
        public const double BehindShare = 0.25;

        // ((1.0.5) The map's ring and its switch show at every post, as the Situation tab does.
        // Until then (G9-7): only from the fleet post up.)
        public bool SeesOtherOperations => true;

        public IEnumerable<HeldOperation> OthersHeld => HeldByOthers(SeesOtherOperations);

        // ((1.0.5, C3: every post) `shown` false: none.)
        private IEnumerable<HeldOperation> HeldByOthers(bool shown)
        {
            CommandTree tree = _state.Command;
            if (tree == null || !shown)
                return Enumerable.Empty<HeldOperation>();
            int own = tree.PlayerNodeId;
            return tree.Held.Where(h => h.Phase?.Status == OrderStatus.Active && h.HolderId != own);
        }

        public List<OtherOperation> OtherOperations() => OthersHeld.Select(Other).OrderBy(o => o.Phase.Deadline).ThenBy(o => o.Held.Operation.Id).ToList();

        // ((1.0.5, C3) The Situation tab's: at every post.)
        public List<OtherOperation> OtherOperationsAtEveryPost() => HeldByOthers(true).Select(Other).OrderBy(o => o.Phase.Deadline).ThenBy(o => o.Held.Operation.Id).ToList();

        private OtherOperation Other(HeldOperation held)
        {
            CommandTree tree = _state.Command;
            AdmiraltyOrder phase = held.Phase;
            CommandNode holder = tree.Node(held.HolderId);
            bool theatre = holder == null || holder.Level == CommandLevel.Theatre;
            CommanderPerson person = theatre ? null : Commanders.PersonOf(_state, holder);
            double left = Math.Max(0, (phase.Deadline - _state.Now).TotalHours);
            bool behind = PhaseBehind(phase, left), contact = !behind && PhaseInContact(phase);
            string what = Capital(phase.Title.Substring(phase.Title.IndexOf(':') + 2));
            string fleet = theatre ? "Theatre command" : holder.Commander, code = $"Operation {held.Operation.Name}", days = TimeText.Days(Math.Round(left / 24 * 2, MidpointRounding.AwayFromZero) / 2);
            // ((1.0.5, B6) A landing on a lost base of ours named for what it is: "Retake <base>".)
            string kind = held.Operation.Template == OperationTemplate.Amphibious && held.Phases.FirstOrDefault(p => p.Kind == OrderKind.CapturePort) is AdmiraltyOrder capture
                          && _state.Base(capture.BaseId) is BaseDefinition lost && Invasions.WasOurs(lost, held.Operation.SideId)
                ? $"Retake {lost.name}" : OtherType(held.Operation.Template);
            (string target, string targetLine) = TargetOf(held, phase);
            return new OtherOperation
            {
                Held = held, Phase = phase, Holder = holder, Person = person,
                Fleet = fleet,
                Who = theatre ? "The war plan" : person != null ? Commanders.Title(_state, person) : "Vacant",
                Code = code, Type = kind,
                PhaseLine = $"Phase {phase.Phase} of {held.Phases.Count} · {what}",
                PhaseShort = $"{phase.Phase} of {held.Phases.Count} · {what}",
                Doing = PhaseDoing(held, phase),
                Target = target, TargetLine = targetLine,
                Deadline = left < 24 ? $"in {TimeText.Span(left)}" : TimeText.At(phase.Deadline),
                DeadlineLine = left < 24 ? TimeText.At(phase.Deadline) : days,
                DeadlineFull = $"{TimeText.At(phase.Deadline)} · {(left < 24 ? TimeText.Span(left) : days)}",
                Behind = behind,
                Status = behind ? StatusBehind : contact ? StatusInContact : StatusOnCourse,
                Plate = $"{fleet} · {code}",
                PlateLine = phase.Kind == OrderKind.FleetAction ? $"{kind} · phase {phase.Phase} of {held.Phases.Count}" : $"Phase {phase.Phase} of {held.Phases.Count} · {what}",
            };
        }

        private static string OtherType(OperationTemplate template) => template switch
        {
            // (An AI fleet's landing is on a port, never a beach.)
            OperationTemplate.Amphibious => "Take a port",
            OperationTemplate.Barrier => "Barrier",
            _ => Capital(OrderBriefing.TemplateName(template)),
        };

        // A hold or a raid has the hours left to count against what it still needs; anything else is judged by how little of its time is left.
        private bool PhaseBehind(AdmiraltyOrder phase, double left) =>
            HoldsArea(phase) || phase.OnLanes ? phase.Required - phase.Progress > left : left < phase.DurationHours * BehindShare;

        // Its target held by a fresh contact (a fleet action's), else an enemy ship or boat seen lately inside its area.
        private bool PhaseInContact(AdmiraltyOrder phase)
        {
            if (!_state.Definition.fogOfWar)
                return phase.Kind == OrderKind.FleetAction ? _state.TaskForces.Any(t => t.Id == phase.TargetId)
                    : _state.TaskForces.Any(t => !_state.IsPlayerSide(t.SideId) && t.AtSea && GeoPoint.DistanceNm(t.Position, phase.Area) <= phase.AreaNm);
            bool Fresh(Contact c) => (_state.Now - c.LastSeen).TotalHours <= EstimateContactHours;
            var contacts = _state.IntelOf(phase.SideId).Contacts;
            if (phase.Kind == OrderKind.FleetAction && contacts.TryGetValue(phase.TargetId, out Contact target) && Fresh(target))
                return true;
            return contacts.Values.Any(c => c.Kind != ContactKind.Air && Fresh(c) && GeoPoint.DistanceNm(c.Position, phase.Area) <= phase.AreaNm);
        }

        // The progress line: "1 of 3 warships on station, 0 of 24 h held".
        private string PhaseDoing(HeldOperation held, AdmiraltyOrder phase)
        {
            if (phase.PlayerOrderId != 0)
                return "Yours to carry out";
            if (HoldsArea(phase))
                return $"{HeldHolding(phase, warships: true)} of {HoldNeeded(phase)} warships on station, {phase.Progress:0} of {phase.Required} h held";
            if (phase.OnLanes)
            {
                int groups = HeldHolding(phase, warships: false);
                return $"{(groups == 0 ? "No group" : groups == 1 ? "1 group" : $"{groups} groups")} on his lanes, {phase.Progress:0} of {phase.Required} h";
            }
            if (phase.Kind == OrderKind.CapturePort && _state.TaskForces.FirstOrDefault(t => t.Id == phase.LandingGroupId) is TaskForce landing)
                return landing.AtSea ? $"{landing.Name} at sea with {Landings.Battalions(landing)} battalions" : $"{landing.Name} in port, {Landings.Battalions(landing)} battalions aboard";
            if (phase.Kind == OrderKind.CapturePort)
                return "Waiting for a landing group";
            // (A fleet action: the nearest group its sectors have given it, the same job names RegionCommand gives.)
            CommandTree tree = _state.Command;
            string job = $"op:{held.Operation.Id}:{phase.Phase}:";
            TaskForce nearest = tree.Nodes.Where(n => n.Job?.StartsWith(job) == true).Select(n => _state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)).Where(t => t != null)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, phase.Area)).ThenBy(t => t.Id).FirstOrDefault();
            string sunk = phase.Kind == OrderKind.FleetAction && phase.Progress > 0 ? $", {phase.Progress:0} of {phase.Required} sunk" : "";
            if (nearest == null)
                return "No group on it yet" + sunk;
            double nm = GeoPoint.DistanceNm(nearest.Position, phase.Area);
            return (nm <= phase.AreaNm ? $"{nearest.Name} in the area" : $"{nearest.Name} closing, {nm:0} nm to go") + sunk;
        }

        // What it is against: the base of this phase or of a later one of the operation (a barrier on the way to the port it is about), or the enemy's force, named as far as he is known.
        private (string Name, string Line) TargetOf(HeldOperation held, AdmiraltyOrder phase)
        {
            string sea = _state.Command?.SectorAt(_state, phase.Area)?.Commander;
            if (phase.Kind == OrderKind.FleetAction)
            {
                TaskForce force = _state.TaskForces.FirstOrDefault(t => t.Id == phase.TargetId);
                bool known = force != null && Believed(force, phase.SideId).Known;
                string ships = known ? $"{force.Ships.Count} ships" : null;
                return (known ? force.Name : "The enemy's main force", string.Join(", ", new[] { sea, ships }.Where(p => p != null)));
            }
            BaseDefinition port = _state.Base(phase.BaseId) ?? held.Phases.Skip(held.Current).Select(p => _state.Base(p.BaseId)).FirstOrDefault(b => b != null);
            if (port == null)
                return (sea ?? "", "");
            string owner = _state.IsPlayerSide(_state.OwnerOf(port.id)) ? "Our" : Story.Adjective(port.nation);
            return (port.name, $"{owner} {(port.kind == BaseKind.AirBase ? "airfield" : "port")}");
        }
    }
}
