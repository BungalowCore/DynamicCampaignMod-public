using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G11) The rescue order, on the campaign map. A battle at sea the player's side lost, or
    // left under fire, that left crews in the water (Rescues.LeftBehind; at least RescueMinCrews) brings an order to get to them: any ship or submarine of ours inside a
    // ring of RescueRingNm for RescueStayHours, before they are lost RescueHours after the battle (the clock runs from the battle's end: accepting late adds no time). At most
    // one at a time, none within RescueGapDays of the last: never one after every battle ("that would make it spam"), and only if something of ours can get there in time.
    // It stands apart from the other orders' room (Standing leaves it out) and pays what saving them is worth: half the aircraft's price a crew, a flat sum a ship's
    // crew, at most RescueMostPoints, OwnCrewWill a crew. Nothing is lost by declining or failing: the crews simply are (Lapsed, a message and a LOST row, no paper). A Career
    // captain gets it on top of his present order, under way on receipt, +10 promotion points if saved; an air base's post never gets one. A battle in the ring doesn't
    // end it. The side AI flies no rescues until package P; the in-battle rescue stays Rescues.AfterBattle's.
    internal sealed partial class Admiralty
    {
        // Rescues offered or under way (they take no order's room: Standing leaves them out).
        public IEnumerable<AdmiraltyOrder> RescuesOpen => Ours.Where(o => o.Kind == OrderKind.Rescue && Open(o.Status));

        // A battle applied (OnBattle): the rescue it calls for, if any.
        internal AdmiraltyOrder OfferRescue(BattlePlan plan, ICollection<string> destroyed)
        {
            string player = plan.Engagement?.PlayerSideId ?? _state.PlayerSideId;
            // ((Rework G8) None while the tutorial's lesson holds the offers: CampaignState.OffersHeld.) ((Lessons 7 to 10) Nor while the lessons run:
            // the one switch, HoldsOffers.)
            if (plan.Engagement == null || !_state.IsPlayerSide(player) || _state.Now < _state.NextRescue || RescuesOpen.Any() || HoldsOffers)
                return null;
            if (InCareer && (!(CareerPost is CommandNode post) || post.Level == CommandLevel.Base))
                return null;
            if (!(_state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id) is BattleReport report) || report.IsStrike
                || !Rescues.EnemyHolds(report, true, plan.LeftUnderFire))
                return null;
            // (A battle at sea: not one ashore at a port or a beach, whatever water is near it.)
            if (plan.Engagement.Landing?.Ashore == true)
                return null;
            GeoPoint at = plan.Engagement.Point;
            // (A contact's point is midway between the two sides (Battles), and can fall on an island they were either side of: the nearest sea, if it isn't far.)
            if (_nav != null)
            {
                GeoPoint water = _nav.AtSea(at);
                if (!_nav.IsNavigable(water) || GeoPoint.DistanceNm(at, water) > Rescues.RescueSnapNm)
                    return null;
                at = water;
            }
            List<RescueCrew> crews = Rescues.LeftBehind(_state, _catalog, plan, destroyed, report.AutoResolved, player);
            if (crews.Count < Rescues.RescueMinCrews)
                return null;
            string place = Rescues.SeaAt(_state.Definition, at) is string sea ? $"in {sea}" : _battles.Where(at);
            DateTime lost = _state.Now.AddHours(Rescues.RescueHours);
            var order = new AdmiraltyOrder
            {
                Kind = OrderKind.Rescue,
                SideId = player,
                Title = $"Rescue the crews {place}",
                RescuePlace = place,
                Area = at,
                AreaNm = Rescues.RescueRingNm,
                DurationHours = Rescues.RescueHours,
                Required = (int)Rescues.RescueStayHours,
                HoldShips = 1,
                OfferLapses = lost,
                Briefing = $"{Rescues.CrewsWord(crews.Count)} {(crews.Count == 1 ? "is" : "are")} adrift where the battle was fought. Bring any ship or submarine into the ring and keep it there for "
                           + $"{Rescues.RescueStayHours:0} hours before they are lost.",
            };
            order.RescueCrews.AddRange(crews);
            if (!Fits(order))
                return null;
            OfferOrder(order, player);
            // (After OfferOrder, which doubles a template's pay and sets its own time: the pay is the crews' own, and the clock theirs.)
            order.RewardPoints = Rescues.RescuePay(crews);
            order.RewardRenown = Rescues.RescueRenown(order.RewardPoints);
            order.OfferLapses = lost;
            if (order.Status == OrderStatus.Active)
                order.Deadline = lost;
            _state.NextRescue = _state.Now.AddDays(Rescues.RescueGapDays);
            return order;
        }

        // A group of ours that can get to the crews in time and still stay long enough, or is already there.
        internal sealed class RescueForce
        {
            public TaskForce Group;
            public double Nm, Hours;
            public bool InRing;
        }

        // Those that can: in Theatre Commander any group of his side's, in Career his command's (a convoy can't), the nearest first.
        public List<RescueForce> RescueReach(AdmiraltyOrder order)
        {
            double hours = (order.OfferLapses - _state.Now).TotalHours - Math.Max(0, order.Required - order.Progress);
            var forces = new List<RescueForce>();
            foreach (TaskForce group in _state.TaskForces.Where(t => Counts(order.SideId, t) && t.Convoy == null && t.Ships.Count > 0))
            {
                double nm = GeoPoint.DistanceNm(group.Position, order.Area);
                if (nm <= order.AreaNm && group.AtSea)
                    forces.Add(new RescueForce { Group = group, Nm = nm, InRing = true });
                else if (hours > 0 && Arrives(group, order.Area, hours))
                    forces.Add(new RescueForce { Group = group, Nm = nm, Hours = nm * RouteFactor / (group.SpeedKnots * Movement.MapFactor(group)) });
            }
            return forces.OrderBy(f => f.Nm).ThenBy(f => f.Group.Id).ToList();
        }

        // "Within reach: DESRON 15, 3 hours; SUBRON 7, 8 hours."
        public string RescueWithinReach(AdmiraltyOrder order)
        {
            List<RescueForce> forces = RescueReach(order);
            return forces.Count == 0 ? "Nothing of ours can reach them in time."
                : "Within reach: " + string.Join("; ", forces.Take(4).Select(f => f.InRing ? $"{f.Group.Name}, in the ring" : $"{f.Group.Name}, {Math.Max(1, Math.Ceiling(f.Hours)):0} hours")) + ".";
        }

        // Under the order's title on the map: its time, or who is in the ring.
        public string RescueLine(AdmiraltyOrder order)
        {
            string done = Math.Min(order.Progress, order.Required).ToString("0.#", CultureInfo.InvariantCulture);
            TaskForce there = order.Status == OrderStatus.Active
                ? _state.TaskForces.Where(t => Counts(order.SideId, t) && t.AtSea && t.Convoy == null && GeoPoint.DistanceNm(t.Position, order.Area) <= order.AreaNm)
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, order.Area)).ThenBy(t => t.Id).FirstOrDefault()
                : null;
            if (there != null)
                return $"{there.Name} in the ring: {done} of {order.Required} h";
            string left = $"{AdmiraltyList.Left((order.OfferLapses - _state.Now).TotalHours)} left";
            return order.Progress > 0 ? $"{left} · {done} of {order.Required} h held" : $"{left} · nobody in the ring yet";
        }

        // The nearest enemy the side knows of near the crews, as a phrase ("Sovremenny group, 2 h ago, 80 nm north"), or null: from its own picture only.
        public string RescueEnemySeen(AdmiraltyOrder order)
        {
            if (_view == null || !(_view(order.SideId).EnemiesWithin(order.Area, Rescues.RescueEnemyNm).FirstOrDefault(e => e.Kind != ContactKind.Air) is KnownEnemy enemy))
                return null;
            string name = enemy.Identified && _state.IntelOf(order.SideId).Contacts.TryGetValue(enemy.MoverId, out Contact contact) && contact.Name != null ? contact.Name
                : enemy.Identified ? _state.Mover(enemy.MoverId)?.Name ?? "An enemy group" : "An enemy group";
            double hours = (_state.Now - enemy.Seen).TotalHours, nm = GeoPoint.DistanceNm(order.Area, enemy.Position);
            string age = hours < 1 ? "just now" : $"{hours:0} h ago";
            return $"{name}, {age}, {nm:0} nm {Rescues.CompassWord(GeoPoint.BearingDeg(order.Area, enemy.Position))}";
        }

        // The naval message's SITUATION.
        public List<string> RescueSituation(AdmiraltyOrder order)
        {
            var lines = new List<string> { $"The battle {order.RescuePlace} has left {Rescues.CrewsText(order.RescueCrews)} in the water." };
            string seen = RescueEnemySeen(order);
            lines.Add(seen != null ? $"Nearest enemy we know of: {seen} of them." : "No enemy has been seen near them since.");
            return lines;
        }

        // Its MISSION: what must happen (a Career captain's: on top of what he is doing).
        public string RescueMission(AdmiraltyOrder order)
        {
            string mission = $"Bring any ship or submarine {(CareerOrder(order.SideId) ? "of yours " : "")}within {order.AreaNm:0} nm of them and hold there for {order.Required} hours, before {TimeText.At(order.OfferLapses)}.";
            return CareerOrder(order.SideId) && CareerPost is CommandNode post && !MayRefuse(post) ? $"{mission} This comes on top of your present order, which stands. Use your judgement." : mission;
        }

        // Its ADMINISTRATION's first line.
        public string RescueTerms(AdmiraltyOrder order)
        {
            string will = WarWill.On(_state) ? $", war will +{Rescues.RescueWill(order.RescueCrews.Count).ToString("0.#", CultureInfo.InvariantCulture)}" : "";
            return CareerOrder(order.SideId) ? $"Carried out: +{OrderPoints} promotion points{will}." : $"Carried out: +{order.RewardPoints} points, +{order.RewardRenown} renown{will}.";
        }

        // Done: who got to them, and which crews they picked up.
        private string RescueDoneWhy(AdmiraltyOrder order)
        {
            string who = _state.TaskForces.Where(t => Counts(order.SideId, t) && t.AtSea && t.Convoy == null && GeoPoint.DistanceNm(t.Position, order.Area) <= order.AreaNm)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, order.Area)).ThenBy(t => t.Id).FirstOrDefault()?.Name ?? "Our ships";
            return $"{who} picked up {Rescues.CrewsText(order.RescueCrews)}.";
        }

        // Carried out: the war will the saved crews bring.
        private void RescueWillPaid(AdmiraltyOrder order)
        {
            if (WarWill.On(_state))
                WarWill.Rescue(_state, order.SideId, Rescues.RescueWill(order.RescueCrews.Count), $"Search and rescue {order.RescuePlace}: {Rescues.CrewsWord(order.RescueCrews.Count).ToLowerInvariant()} saved");
        }

        public const string RescueHow = "Send any ship or submarine into the ring with a course (right-click the map: Sail here). It must stay 2 hours in all: leaving stops the count, and it goes on when she is back.",
            RescueHowNote = "The force that beat you may still be close. Being seen there brings a battle by the usual contact rules, and the order goes on after it.";
    }
}
