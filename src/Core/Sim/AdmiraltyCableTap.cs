using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G11, Ivy Bells) The cable tap: one fixed cable a campaign (campaign.json "cableTap"; none in the Black
    // Sea), a submarine of the player's side, not a missile boat, inside a 30 nm ring for 24 hours within 5 days. Then the tap is live for 7 days (IntelReports.TapLive): every enemy landing
    // stage known for certain and top grade, one top-grade report a day, and word of any enemy group sent after one of ours ((P7) only while the
    // enemy is on the old AI: TapTellsChases). Three a war, ten days apart, one running at a time; the staff
    // offers it from CableFirstHours into the war when a boat can reach the cable, and a fleet or theatre post can plan it (the same cap). It pays in what it tells: no points or renown,
    // no penalty, war will alone (a Career post's +10 promotion points, as the rescue's; a captain, whose post has room for one order, has it in that room: never beside another order). Being detected doesn't fail it; the boat that began laying it,
    // lost, does. Not done is a message and a LAPSED row, no paper. The enemy doesn't tap the player's cables until package P.
    internal sealed partial class Admiralty
    {
        public const double CableRingNm = 30, CableHoldHours = 24, CableDays = 5, CableLiveDays = 7, CableGapDays = 10, CableFirstHours = 36;
        public const int CableTapsAWar = 3;

        public const string TapHow = "Send any submarine but a missile boat into the ring with a course (right-click the map: Sail here), and keep her there for 24 hours in all. Leaving stops the count; it goes on when she is back.",
            TapHowNote = "Being detected there does not fail the order; losing the boat does. Waters this close to their home bases are watched.",
            TapRule = "Any submarine but a missile boat. Being detected does not fail the order; losing the boat does.",
            TapTells = "Every enemy landing, gathering, sailed and imminent, for certain. One top-grade report a day.",
            // ((Rework P7) Only while an enemy side is still on the old AI (TapTellsChases).
            TapTellsChaseLine = " Which of your groups an enemy group has been sent after.",
            TapReward = "7 days of top-grade warnings",
            TapNotNow = "Three taps a war, ten days apart, one at a time: none can be begun now.";

        // ((Rework P7) Whether the tap still brings word of enemy groups sent after `sideId`'s: an enemy side
        // with an AI the game master does not run for (before its takeover, "gameMaster": false), as IntelReports.TapProduct writes it.
        internal static bool TapTellsChases(CampaignState state, string sideId)
        {            foreach (string about in state.AiSides.Keys)
                if (about != sideId && !state.IsPlayerSide(about) && !AI.Rhythm.RunsFor(state, about))
                    return true;
            return false;
        }

        // ((Rework P7, package A, A5) Against a side the game master runs the tap obeys a landing's saved roll: an unwarned landing is heard of only
        // when imminent, as without it; what it brings is the warnings at top grade.)
        internal const string TapTellsWarnings = "Every enemy landing we hear of, at top grade and for certain. One top-grade report a day.";

        internal static bool TapObeysTheRoll(CampaignState state, string sideId)
        {
            foreach (string about in state.AiSides.Keys)
                if (about != sideId && !state.IsPlayerSide(about) && AI.Rhythm.RunsFor(state, about))
                    return true;
            return false;
        }

        // What the tap brings, as the order's brief tells it (TapTells, its chase line only while TapTellsChases; TapTellsWarnings against the game
        // master's landings).
        internal static string TapTellsFor(CampaignState state, string sideId) =>
            (TapObeysTheRoll(state, sideId) ? TapTellsWarnings : TapTells) + (TapTellsChases(state, sideId) ? TapTellsChaseLine : "");

        // Two orders that stand apart from the others: no order's room, no penalty, nothing but what they bring.
        internal static bool StandsApart(AdmiraltyOrder order) => order.Kind == OrderKind.Rescue || order.Kind == OrderKind.CableTap;

        private static bool LostQuietly(AdmiraltyOrder order, OrderStatus status) => StandsApart(order) && status == OrderStatus.Lapsed;

        // Taps offered or under way (they take no order's room: Standing leaves them out; a planned one is a phase).
        public IEnumerable<AdmiraltyOrder> TapsOpen => Ours.Where(o => o.Kind == OrderKind.CableTap && Open(o.Status));

        private string TapName => _state.Definition.cableTap?.name ?? "enemy";

        // A boat that can lay it: a submarine, not a missile boat.
        private bool TapBoat(Hull ship) => TapBoat(_catalog, ship);

        // ((Rework G9-5) Also what a sector looks for when a tap is handed down: AI/RegionCommand.)
        internal static bool TapBoat(IUnitCatalog catalog, Hull ship) => catalog.IsSubmarine(ship.UnitIni) && !ship.UnitIni.Contains("_ssbn");

        // Whether another of the war's three can be begun now.
        private bool TapAvailable => _state.CableTap.Used < CableTapsAWar && _state.Now >= _state.CableTap.NextOffer && !TapsOpen.Any();

        private AdmiraltyOrder CableTapOrder(CableTapDefinition cable) => new AdmiraltyOrder
        {
            Kind = OrderKind.CableTap,
            Title = $"Tap the {cable.name} cable",
            Area = new GeoPoint(cable.lat, cable.lon),
            AreaNm = CableRingNm,
            DurationHours = CableDays * 24,
            Required = (int)CableHoldHours,
            HoldShips = 1,
            Briefing = $"A boat of yours is to reach the cable and leave a tap on it. Hold the ring for {CableHoldHours:0} hours and for the next {CableLiveDays:0} days what the cable carries comes to you.",
        };

        // (The watch) The staff's offer, once it can be begun: the gap counts from the offer, whichever way it is answered.
        internal AdmiraltyOrder OfferCableTap(string sideId)
        {
            CableTapDefinition cable = _state.Definition.cableTap;
            if (cable == null || !TapAvailable || (_state.Now - _state.Definition.start).TotalHours < CableFirstHours)
                return null;
            if (InCareer && (!(CareerPost is CommandNode post) || post.Level == CommandLevel.Base))
                return null;
            // ((No two orders at once with one task force) A post with room for one order: the tap only into an empty room (CareerRoom).
            if (InCareer && CareerPost is CommandNode one && OrderRoom(one) == 1 && !CareerRoom(Standing.Where(o => o.SideId == sideId)))
                return null;
            AdmiraltyOrder order = CableTapOrder(cable);
            order.SideId = sideId;
            if (!Fits(order))
                return null;
            _state.CableTap.NextOffer = _state.Now.AddDays(CableGapDays);
            return OfferOrder(order, sideId);
        }

        // The planned one: one phase, no bonus, no penalty.
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? PlannedTap(CableTapDefinition cable)
        {
            (AdmiraltyOperation operation, List<AdmiraltyOrder> phases) = OnePhase($"tap the {cable.name} cable", Lowered(CableTapOrder(cable)));
            operation.BonusPoints = operation.BonusRenown = operation.PenaltyRenown = 0;
            return (operation, phases);
        }

        // The groups of his that can get a boat there and hold it long enough, the nearest first.
        public List<RescueForce> TapReach(AdmiraltyOrder order)
        {
            double left = order.Deadline != default ? (order.Deadline - _state.Now).TotalHours : order.DurationHours;
            double hours = left - Math.Max(0, order.Required - order.Progress);
            var forces = new List<RescueForce>();
            foreach (TaskForce group in _state.TaskForces.Where(t => Counts(order.SideId, t) && t.Convoy == null && t.Ships.Any(TapBoat)))
            {
                double nm = GeoPoint.DistanceNm(group.Position, order.Area);
                if (nm <= order.AreaNm && group.AtSea)
                    forces.Add(new RescueForce { Group = group, Nm = nm, InRing = true });
                else if (hours > 0 && Arrives(group, order.Area, hours))
                    forces.Add(new RescueForce { Group = group, Nm = nm, Hours = nm * RouteFactor / (group.SpeedKnots * Movement.MapFactor(group)) });
            }
            return forces.OrderBy(f => f.Nm).ThenBy(f => f.Group.Id).ToList();
        }

        private int TapBoatsInReach(AdmiraltyOrder order, string sideId)
        {
            string was = order.SideId;
            order.SideId = sideId;
            int boats = TapReach(order).Sum(f => f.Group.Ships.Count(TapBoat));
            order.SideId = was;
            return boats;
        }

        // A boat of his in the ring now, the nearest group's first.
        private Hull TapBoatThere(AdmiraltyOrder order) => TapGroupThere(order)?.Ships.FirstOrDefault(TapBoat);

        private TaskForce TapGroupThere(AdmiraltyOrder order) =>
            _state.TaskForces.Where(t => Counts(order.SideId, t) && t.AtSea && t.Convoy == null && t.Ships.Any(TapBoat) && GeoPoint.DistanceNm(t.Position, order.Area) <= order.AreaNm)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, order.Area)).ThenBy(t => t.Id).FirstOrDefault();

        public string TapWithinReach(AdmiraltyOrder order)
        {
            List<RescueForce> forces = TapReach(order);
            return forces.Count == 0 ? "No submarine of ours can reach it in time."
                : "Within reach: " + string.Join("; ", forces.Take(4).Select(f => f.InRing ? $"{f.Group.Name}, in the ring" : $"{f.Group.Name}, {Math.Max(1, Math.Ceiling(f.Hours)):0} hours")) + ".";
        }

        // Under the order's title on the map.
        public string TapLine(AdmiraltyOrder order)
        {
            // (Whole hours: the map's layer is made again each time this line changes.)
            string done = Math.Floor(Math.Min(order.Progress, order.Required)).ToString("0", CultureInfo.InvariantCulture);
            if (order.Status == OrderStatus.Active && TapGroupThere(order) is TaskForce there)
                return $"{there.Name} in the ring: {done} of {order.Required} h";
            string left = $"{AdmiraltyList.Left(((order.Status == OrderStatus.Active ? order.Deadline : order.OfferLapses) - _state.Now).TotalHours)} left";
            return order.Progress > 0 ? $"{left} · {done} of {order.Required} h held" : $"{left} · no boat in the ring yet";
        }

        public string TapMission(AdmiraltyOrder order)
        {
            string mission = $"Hold a submarine within {order.AreaNm:0} nm of the point for {order.Required} hours within {order.DurationHours / 24:0} days.";
            // (A post with one order's room has the tap in that room: never beside another order (OfferCableTap), so no word of one.)
            return mission;
        }

        public string TapTerms(AdmiraltyOrder order) => CareerOrder(order.SideId)
            ? $"Carried out: +{OrderPoints} promotion points, and {CableLiveDays:0} days of top-grade warnings."
            : $"Carried out: {CableLiveDays:0} days of top-grade warnings. No points or renown.";

        // Laid: live from now.
        private void TapGoesLive()
        {
            _state.CableTap.LiveUntil = _state.Now.AddDays(CableLiveDays);
            _state.CableTap.NextReport = _state.Now;
            _state.CableTap.NoSigns = 0;
        }

        private string TapLiveLine() => $"The tap on the {TapName} cable is live until {TimeText.At(_state.CableTap.LiveUntil)}.";

        // Done: who laid it, until when it is live, and what it brings.
        private string TapDoneWhy(AdmiraltyOrder order)
        {
            DateTime until = _state.Now.AddDays(CableLiveDays);
            string who = _state.TaskForces.FirstOrDefault(t => t.Ships.Any(s => s.Id == order.TapHullId))?.Ships.First(s => s.Id == order.TapHullId).Name ?? "Our boat";
            // ((Rework P7) The word of chases only while an enemy side is on the old AI (TapTellsChases).)
            return $"{who} held the ring for {order.Required} hours and the tap is live until {TimeText.At(until)}. For those {CableLiveDays:0} days: "
                   + (TapObeysTheRoll(_state, order.SideId) ? "every enemy landing we hear of at top grade, " : "every enemy landing known for certain, ")
                   + (TapTellsChases(_state, order.SideId) ? "one top-grade report a day, and word of any enemy group sent after one of ours." : "and one top-grade report a day.");
        }
    }
}
