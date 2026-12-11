using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P4, package B-b: his operation reinforced plus the peak; if he stays in port, both; each 0.9x) His operation and his port, on the plan clock only, for a side the game master runs for after its takeover
    // (Rhythm.Run's sides; the commander's passes of a side RunsFor, never ForPlayer):
    // - His accepted operation reinforced (B6, Reinforce): an Admiralty operation of his, Active, accepted (Issued) within ReinforceHours, not
    //   handed to a commander of his side (HandedTo 0; a held one is not in the list at all) is marked once (RhythmState.Reinforced). Its target
    //   is the place of the last of its phases that has one (Admiralty.PlaceOf); the port the side's supplied port at or nearest that place in its
    //   sea within ReinforceNm. Once per port per Back period: up to ReinforceGroups arrivals in port (ArrivalPurpose.Reinforce, apart from the
    //   share), that port first, then the side's other supplied ports within ReinforceNm of the place, nearest first, through the port test, no
    //   last resort, none in Back's quiet (Cast.Refusal); the first due a seeded ReinforceFirstHours after he accepted, the second Rhythm.
    //   EverydayGapHours after it; each fitted on its own to the band's top times his strongest group at sea or in port (in Career his command's),
    //   never capital, never patrol craft. Not placed by Issued + ReinforceHours: dropped. Placed, their use ("arrived lately") lasts while the
    //   operation is Active (Use).
    // - The peak at his phase (B7): a peak planned for "his offensive" keeps the operation (Peak.OperationId: of his Active ones not handed, the
    //   latest accepted) or the landing (Peak.LandingId). At its due time, while that operation is Active or the landing at sea, it is aimed at
    //   the region of the place of its phase under way (the landing's port or point), not where his strongest force is; nothing of his at sea
    //   there: put off a day, at most PhasePutOffMost times for it (Peak.PhasePutOff), then it follows him as built (K2).
    // - The doorstep peak (B8): RhythmState.NoneAtSeaSince (Measure: since the first plan with no group of his at sea, convoys not counted; in
    //   Career none of his command's). With it DoorstepHours or more back, a peak that would be put off for want of him at sea, or not planned at
    //   all, falls on his port holding the most warship strength (Peak.Doorstep; his command's in Career): its region his port's, its own path
    //   (Commander's Doorstep pass: a submarine box off the port, a raider on his busiest trunk near it, the peak's two base strikes at that
    //   port, no scout first), sized by that port's strength (PortStrength), counted and gated in his port's region (DoorstepCounted).
    internal sealed partial class Rhythm
    {
        // ((B6; "Numbers chosen by the plan" 8) How long after he accepts an operation its reinforcement may still come, how far from its target
        // place a port may take it, the first's seeded hours after he accepted, how many groups at most. (B7, 9) How often a peak at his phase is
        // put off for want of him at sea there. (B8, 6) How long nothing of his at sea makes a doorstep peak.)
        public const double ReinforceHours = 24, ReinforceNm = Cast.ArriveClearNm, DoorstepHours = 48;
        public static readonly (double Least, double Most) ReinforceFirstHours = (6, 18);
        public const int ReinforceGroups = 2, PhasePutOffMost = 2;

        // --- B6: his accepted operation reinforced ----------------------------------------------------------------------------------

        // (B6, see the class) Once a plan: the side's records past their hours dropped, its reinforcements not placed in time dropped, each new
        // operation of his marked and, where its port has had none this Back period, reinforced.
        private void Reinforce(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            double back = Of(_state).BackHours;
            // (Kept while its arrivals may come and their use as arrived lately may last: ReinforceHours and the Back hours after.)
            r.Reinforced.RemoveAll(x => (_state.Now - x.At).TotalHours >= ReinforceHours + back);
            // (Not placed by Issued + ReinforceHours, or its record gone: dropped.)
            ai.Arrivals.RemoveAll(a => a.GroupId == 0 && a.Purpose == ArrivalPurpose.Reinforce
                                       && !(ReinforcementOf(r, a.Id) is Reinforcement x && _state.Now < x.Until));
            foreach (AdmiraltyOperation op in _state.Operations)
            {
                if (!HisAccepted(op) || r.Reinforced.Any(x => x.OperationId == op.Id))
                    continue;
                GeoPoint? place = TargetPlace(op);
                BaseDefinition port = place is GeoPoint p ? ReinforcePort(sideId, p) : null;
                // ((Common: "No P4 rule ... reinforces in a region in its quiet") Not marked while its port's region is quiet: tried again at the
                // next plan within its hours.)
                if (port != null && Quiet(_state, ai, RegionKey(_state, _state.Position(port))))
                    continue;
                var record = new Reinforcement { OperationId = op.Id, PortId = port?.id, At = _state.Now, Until = op.Issued.AddHours(ReinforceHours) };
                r.Reinforced.Add(record);
                // (Once per port per Back period: accepting, dropping and accepting again brings nothing new.)
                if (port == null || r.Reinforced.Any(x => x != record && x.PortId == port.id && x.ArrivalIds.Count > 0 && (_state.Now - x.At).TotalHours < back))
                    continue;
                double cap = Of(_state).High * StrongestOfHis();
                if (cap <= 0)
                    continue;
                // ((P9) In Career with a post his operations are his command's: keyed by when it was issued, not its id (ids are
                // numbered side-wide, the allies' new ships and groups included), and its arrivals drawn on his command's own numbering.)
                bool his = HisPost && Cast.HisOwnNumbering;
                var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:reinforce:{(his ? "h" + op.Issued.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) : op.Id.ToString(CultureInfo.InvariantCulture))}:{_state.Now:yyyyMMddHHmm}"));
                DateTime due = op.Issued.AddMinutes(Math.Round(60 * (ReinforceFirstHours.Least + (ReinforceFirstHours.Most - ReinforceFirstHours.Least) * rng.NextDouble())));
                bool Allowed(GroupTemplateDefinition t) => !CapitalTemplate(t) && !PatrolTemplate(t);
                for (int n = 0; n < ReinforceGroups; n++)
                {
                    if (n > 0)
                        due = due.AddMinutes(Math.Round(60 * (EverydayGapHours.Least + (EverydayGapHours.Most - EverydayGapHours.Least) * rng.NextDouble())));
                    // (Each fitted on its own to the band's top times his strongest group: each 0.9x.)
                    Arrival arrival = _cast.Decide(sideId, null, ArrivalPurpose.Reinforce, goal: place, inPort: true, due: due < _state.Now ? _state.Now : due,
                                                   allow: Allowed, maxStrength: cap, fit: cap, portId: port.id, his: his);
                    if (arrival != null)
                        record.ArrivalIds.Add(arrival.Id);
                }
            }
        }

        // An operation of his he has accepted lately: Active, Issued within ReinforceHours, not handed to a commander (My calls: "in Career,
        // operations handed to or held by allies are not his"; a held one, HeldOperation, is not in CampaignState.Operations).
        private bool HisAccepted(AdmiraltyOperation op) =>
            op.Status == OrderStatus.Active && _state.IsPlayerSide(op.SideId) && op.HandedTo == 0 && op.Issued != default
            && _state.Now >= op.Issued && (_state.Now - op.Issued).TotalHours < ReinforceHours;

        // (B6: "Its place is its target: the last of its phases with a place") Null: none of its phases has a place.
        internal GeoPoint? TargetPlace(AdmiraltyOperation op)
        {
            GeoPoint? place = null;
            foreach (int id in op.Phases)
                if (_state.AdmiraltyOrders.FirstOrDefault(o => o.Id == id) is AdmiraltyOrder phase && Admiralty.PlaceOf(_state, phase) is GeoPoint at)
                    place = at;
            return place;
        }

        // (B6) The side's supplied port at or nearest `place` in its sea (Cast.NearestPortTo), within ReinforceNm of it; null: none.
        internal BaseDefinition ReinforcePort(string sideId, GeoPoint place) =>
            _cast.NearestPortTo(sideId, place) is BaseDefinition b && GeoPoint.DistanceNm(_state.Position(b), place) <= ReinforceNm ? b : null;

        // ((P9) Career with a post (below the theatre or at it): what these passes aim at is his command's.)
        private bool HisPost => Career.On(_state) && _state.Command is CommandTree c && c.HasPost && c.PlayerNode != null;

        // His strongest group at sea or in port (Commander's measure; convoys not counted), in Career his command's.
        private double StrongestOfHis()
        {
            CommandTree tree = Career.On(_state) && _state.Command is CommandTree t && t.HasPost && t.PlayerNode != null ? t : null;
            double best = 0;
            foreach (TaskForce g in _state.TaskForces)
                if (g.Convoy == null && g.Ships.Count > 0 && _state.IsPlayerSide(g.SideId) && (tree == null || tree.NodeOf(g.Id) is CommandNode node && tree.Inside(node)))
                    best = Math.Max(best, Commander.StrengthOf(_catalog, g));
            return best;
        }

        internal static Reinforcement ReinforcementOf(RhythmState r, int arrivalId) => r.Reinforced.FirstOrDefault(x => x.ArrivalIds.Contains(arrivalId));

        // ((B6: "'arrived within the Back hours' is their use while the operation is Active; dropped or cancelled, that use ends") Whether
        // `arrival`'s use as one arrived lately still holds: any other arrival's always; a reinforcement's while its operation is Active.)
        private bool ArrivedUseHolds(SideAiState ai, Arrival arrival) =>
            arrival.Purpose != ArrivalPurpose.Reinforce
            || ReinforcementOf(ai.Rhythm, arrival.Id) is Reinforcement x && _state.Operations.FirstOrDefault(o => o.Id == x.OperationId)?.Status == OrderStatus.Active;

        // --- B7: the peak at his phase ----------------------------------------------------------------------------------------------

        // (B7) The operation (of his Active ones not handed, the latest accepted) or, with none, the landing of his at sea a peak for "his
        // offensive" is planned for; (0, 0): none.
        internal (int OperationId, int LandingId) HisOffensive()
        {
            AdmiraltyOperation op = _state.Operations.Where(o => o.Status == OrderStatus.Active && _state.IsPlayerSide(o.SideId) && o.HandedTo == 0)
                .OrderByDescending(o => o.Issued).ThenByDescending(o => o.Id).FirstOrDefault();
            if (op != null)
                return (op.Id, 0);
            // ((P4, the player's side: his command first) In Career his own command's landing first
            // (as StrongestOfHis reads his command), then an ally's.)
            CommandTree tree = Career.On(_state) && _state.Command is CommandTree t0 && t0.HasPost && t0.PlayerNode != null ? t0 : null;
            TaskForce landing = _state.TaskForces.Where(t => _state.IsPlayerSide(t.SideId) && t.AtSea && t.Mission?.Kind is MissionKind.Invade or MissionKind.LandBeach)
                .OrderBy(t => tree != null && tree.NodeOf(t.Id) is CommandNode node && tree.Inside(node) ? 0 : 1).ThenBy(t => t.Id).FirstOrDefault();
            return (0, landing?.Id ?? 0);
        }

        // (B7) Where the peak's operation is now: the place of its phase under way (else its target), while it is Active; the landing's port
        // (else its point) while it is at sea on its landing. Null: neither, or no place.
        internal GeoPoint? PhasePlace(Peak peak)
        {
            if (peak.OperationId != 0)
            {
                if (!(_state.Operations.FirstOrDefault(o => o.Id == peak.OperationId) is AdmiraltyOperation op) || op.Status != OrderStatus.Active)
                    return null;
                return Admiralty.PhaseUnderWay(_state, op) is AdmiraltyOrder phase && Admiralty.PlaceOf(_state, phase) is GeoPoint at ? at : TargetPlace(op);
            }
            if (peak.LandingId != 0)
            {
                if (!(_state.Mover(peak.LandingId) is TaskForce landing) || !landing.AtSea || !(landing.Mission?.Kind is MissionKind.Invade or MissionKind.LandBeach))
                    return null;
                return landing.Mission.BaseId != null && _state.Base(landing.Mission.BaseId) is BaseDefinition b ? _state.Position(b) : landing.Mission.Point;
            }
            return null;
        }

        // The region `region` measured with his groups at sea in it (his command's in Career), else null.
        private RegionPace HisAtSea(RhythmState r, string region)
        {
            bool post = Career.On(_state) && _state.Command is CommandTree tree && tree.HasPost && tree.PlayerNode != null;
            return r.Pace.TryGetValue(region ?? "", out RegionPace p) && (post ? p.Mine : p.Ours) > 0 ? p : null;
        }

        // --- B8: the doorstep ---------------------------------------------------------------------------------------------------------

        // ((B8: "After 2 days with nothing of his at sea") Whether nothing of his has been at sea DoorstepHours or more.)
        private bool LongInPort(RhythmState r) => r.NoneAtSeaSince != default && (_state.Now - r.NoneAtSeaSince).TotalHours >= DoorstepHours - 1e-6;

        // (B8) His port holding the most warship strength (his groups in port there, convoys not counted; in Career his command's), ties by id;
        // null: none.
        internal BaseDefinition DoorstepPort()
        {
            var strength = new SortedDictionary<string, double>(StringComparer.Ordinal);
            foreach (TaskForce t in HisInPort(null))
                strength[t.PortId] = (strength.TryGetValue(t.PortId, out double was) ? was : 0) + Commander.StrengthOf(_catalog, t);
            string best = strength.Where(s => s.Value > 0).OrderByDescending(s => s.Value).Select(s => s.Key).FirstOrDefault();
            return best == null ? null : _state.Base(best);
        }

        // (B8: "sized by that port's strength") The warship strength of his groups in `portId` (his command's in Career).
        internal double PortStrength(string portId) => HisInPort(portId).Sum(t => Commander.StrengthOf(_catalog, t));

        private IEnumerable<TaskForce> HisInPort(string portId)
        {
            CommandTree tree = Career.On(_state) && _state.Command is CommandTree c && c.HasPost && c.PlayerNode != null ? c : null;
            foreach (TaskForce t in _state.TaskForces)
                if (!t.AtSea && t.PortId != null && (portId == null || t.PortId == portId) && t.Convoy == null && t.Ships.Count > 0 && _state.IsPlayerSide(t.SideId)
                    && _state.IsPlayerSide(_state.OwnerOf(t.PortId)) && Warships(t) && (tree == null || tree.NodeOf(t.Id) is CommandNode node && tree.Inside(node)))
                    yield return t;
        }

        // (B8: "each a free group in reach first, else an arrival (ArrivalPurpose.Peak with Arrival.Box naming its box) placed by the sea test as
        // any; each fitted to half the peak's factor times the warship strength in that port") The doorstep peak's arrival for `box` near `goal`:
        // the raider (`raider`) a light surface group of four ships or fewer, else (and the harbour's box) a submarine group, never capital nor
        // patrol craft, under `cap`; of the peak's region (his port's: counted there). Null: none can be had.
        internal Arrival DoorstepArrival(string sideId, SideAiState ai, Peak peak, bool raider, GeoPoint goal, string box, double cap)
        {
            string region = string.IsNullOrEmpty(peak.Region) ? null : peak.Region;
            bool Boat(GroupTemplateDefinition t) => !CapitalTemplate(t) && !PatrolTemplate(t) && t.kind == "submarine";
            bool Light(GroupTemplateDefinition t) => !CapitalTemplate(t) && !PatrolTemplate(t) && t.kind != "submarine" && t.Least <= Commander.LightRaidShips;
            Arrival arrival = null;
            if (raider)
            {
                arrival = _cast.Decide(sideId, region, ArrivalPurpose.Peak, goal: goal, allow: Light, maxStrength: cap, fit: cap, his: HisPost);
                // (Drawn larger than a light group: none, the submarine instead.)
                if (arrival != null && arrival.Classes.Count > Commander.LightRaidShips)
                {
                    ai.Arrivals.Remove(arrival);
                    arrival = null;
                }
            }
            // ((1.0.4: submarines are never part of a peak) No submarine for a doorstep peak while NoPeakSubmarines is on.)
            if (arrival == null && !NoPeakSubmarines)
                arrival = _cast.Decide(sideId, region, ArrivalPurpose.Peak, "submarine", goal, allow: Boat, maxStrength: cap, fit: cap, his: HisPost);
            if (arrival != null)
                arrival.Box = box;
            return arrival;
        }
    }

    // (Rework P4, B6) One operation of his seen accepted (RhythmState.Reinforced): its id, the port reinforced for it (null: none within reach),
    // when marked, until when its arrivals may be placed (Issued + Rhythm.ReinforceHours), the arrivals decided for it (none: the port had its
    // reinforcement this Back period, or none could be drawn). Kept ReinforceHours plus the Back hours.
    internal sealed class Reinforcement
    {
        public int OperationId;
        public string PortId;
        public DateTime At, Until;
        public readonly List<int> ArrivalIds = new List<int>();
    }
}
