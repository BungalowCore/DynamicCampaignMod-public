using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G10, stage B) The Air support order: a fought land front (SiteFrontId) that squadrons put on it in AIR OPS (Sim/FrontSupports) must reach on
    // AirDaysNeeded days within its 5 days. A kind of order of its own (OrderKind.AirSupport), offered as a front target in OfferFrontTarget's turn; AirSupportOrder makes it free of any offer, so an operation
    // can take it as a phase. It pays as G7's targets. Its circle goes round the stretch being fought (PlaceOnLine), kept with the line at the watch's pace. A front won or quiet withdraws it (TidySites, Gone).
    internal sealed partial class Admiralty
    {
        public const int AirDaysNeeded = 3;

        // Set by CampaignSim. (Null in a test's Admiralty made alone: no air support.)
        public FrontSupports Support;

        // (The briefing's HOW and the hint under it.)
        public const string AirHow = "In AIR OPS pick a squadron with a strike loadout, press FRONT SUPPORT and choose the front: once, and it flies by itself.";
        public const string AirHowNote = "Enemy fighters can intercept it on the way; over the front, ground fire takes about 1 aircraft in 25 a day. A day costs jet fuel and any aircraft lost, and no bombs from the base's stocks.";
        public const string AirHowCareer = "Only strikes by your own command count. Enemy fighters can intercept it on the way; over the front, ground fire takes about 1 aircraft in 25 a day.";

        // (The order for a front (its enemy, its words, its pay as G7's targets, its circle); null: no line to fly to.)
        internal AdmiraltyOrder AirSupportOrder(string frontId, string sideId)
        {
            LandFronts war = LandWar;
            List<LandCell> line = Support?.Line(frontId);
            if (war == null || line == null || line.Count == 0)
                return null;
            string name = LandSites.FrontPhrase(war.FrontName(frontId));
            var order = new AdmiraltyOrder
            {
                Kind = OrderKind.AirSupport,
                StrikeTarget = LandTargetKind.AirSupport,
                SideId = sideId,
                Title = $"Air support on the {name}",
                DurationHours = LandStrikeDays * 24,
                Required = AirDaysNeeded,
                RewardPoints = 50,
                RewardRenown = 40,
                PenaltyRenown = 15,
                StrikeChip = $"Serves the {name}",
                StrikeWhy = $"The {name} is being fought, and your aircraft reach it.",
                SiteName = name,
                SiteType = "air support",
                SiteFrontId = frontId,
                SiteHolder = war.Sides.FirstOrDefault(s => s != sideId),
                SiteEffect = $"{FrontEffects.AirFull} strike aircraft on the front take {100 * FrontEffects.AirMost:0} % off the enemy's attack and defence there; fewer count pro rata, so 4 take {100 * FrontEffects.AirShare(4):0} %. Squadrons add up, to {FrontEffects.AirFull}.",
                Briefing = $"Put a strike squadron on the {name} from AIR OPS. It launches by itself each day, flies to the front, bombs, comes home and re-arms. The order is done after {AirDaysNeeded} days on which aircraft reached the front, within {LandStrikeDays:0} days.",
            };
            PlaceOnLine(order, line);
            return order;
        }

        // The order for a front offered to the side (null: no line to fly to).
        public AdmiraltyOrder OfferAirSupportOn(string sideId, string frontId) => AirSupportOrder(frontId, sideId) is AdmiraltyOrder order ? OfferOrder(order, sideId) : null;

        // ((Tutorial lessons 11 to 14: lesson 12's FRONT SUPPORT needs an order on the front, Begin) The player's order on `frontId`, under
        // way at once with no offer and no paper, as RaiseInsertion's `offer: false`: no pace, no tie. Null order and why not: no land war, not a fought
        // front, one already open on it, no line to fly to.
        public (AdmiraltyOrder Order, string Refused) RaiseAirSupport(string frontId)
        {
            string side = _state.PlayerSideId;
            if (LandWar == null || Support == null)
                return (null, "No land war in this campaign.");
            if (!FrontStillFought(frontId))
                return (null, "That front is not being fought.");
            if (AirOrdered(frontId))
                return (null, "An air support order is open on that front already.");
            if (!(AirSupportOrder(frontId, side) is AdmiraltyOrder order))
                return (null, "That front has no line to fly to.");
            order.Id = _state.NextId();
            order.Status = OrderStatus.Offered;
            order.Offered = _state.Now;
            order.OfferLapses = _state.Now.AddHours(OfferHours);
            order.RewardPoints *= RewardMultiplier;
            order.RewardRenown *= RewardMultiplier;
            _state.AdmiraltyOrders.Add(order);
            Activate(order);
            _state.Tell(side, $"Orders: {order.Title}, due {TimeText.At(order.Deadline, _state.Now)} (Admiralty panel).", MessageKind.Admiralty, MessageLevel.Notice, order.Area);
            return (order, null);
        }

        // (("A front is no point") Its mark on the line, at the middle of the stretch being fought; the ring round all of it.)
        private static void PlaceOnLine(AdmiraltyOrder order, List<LandCell> line)
        {
            double lat = line.Average(c => c.Centre.Lat), lon = line.Average(c => c.Centre.Lon);
            var middle = new GeoPoint(lat, lon);
            order.Area = line.OrderBy(c => GeoPoint.DistanceNm(c.Centre, middle)).First().Centre;
            order.AreaNm = Math.Max(LandSites.AreaNm, line.Max(c => Math.Abs(c.Centre.Lat - order.Area.Lat)) * 60 + AirRingSlackNm);
            order.AreaEastNm = Math.Max(order.AreaNm, line.Max(c => Math.Abs(c.Centre.Lon - order.Area.Lon)) * 60 * Math.Cos(order.Area.Lat * Math.PI / 180) + AirRingSlackNm);
        }

        private const double AirRingSlackNm = 12;

        // The running orders' circles kept with the line, at the watch's pace.
        internal void PlaceAirOrders()
        {
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                if (order.IsAirSupport && Open(order.Status) && Support?.Line(order.SiteFrontId) is List<LandCell> line && line.Count > 0)
                    PlaceOnLine(order, line);
        }

        // ((Offered as a front target; effects of the same kind don't stack) One for a fought front his command reaches, not while one is open on it or its aircraft still count there.
        private bool OfferAirSupport(string sideId, SiteSearch search, HashSet<string> lately)
        {
            foreach (string front in search.Fought.OrderBy(f => Seed($"air:{Ours.Count(o => o.IsAirSupport)}:{f}")))
            {
                if (Ours.Any(o => o.IsAirSupport && o.SiteFrontId == front && (Open(o.Status) || o.Status == OrderStatus.Pending)) || Support.AircraftOver(sideId, front) > 0)
                    continue;
                AdmiraltyOrder order = AirSupportOrder(front, sideId);
                if (order == null || lately.Contains(order.SiteName) || !Fits(order))
                    continue;
                OfferOrder(order, sideId);
                _state.NextAdmiraltyOrder = _state.Now.AddHours(IntelEveryHours);
                return true;
            }
            return false;
        }

        // What of the side's can reach it now, as a strike's (his command's in Career).
        private StrikeReach AirReachOf(AdmiraltyOrder order) => Support == null ? new StrikeReach()
            : Support.ReachOf(order.SiteFrontId, order.SideId, t => Counts(order.SideId, t), q => !CareerOrder(order.SideId) || Career.CommandsSquadron(_state, q));

        // Whether anything of the side's (his command's in Career) could fly to it at all, whatever its aircraft are doing now: a phase as it begins (FrontSupports.CouldReach).
        private bool AirCouldReach(AdmiraltyOrder order) => Support != null
            && Support.CouldReach(order.SiteFrontId, order.SideId, t => Counts(order.SideId, t), q => !CareerOrder(order.SideId) || Career.CommandsSquadron(_state, q));

        // The paper's RESULT: "Aircraft reached the front on 3 days: 9, 10 and 11 Jun. While 8 flew, the enemy's attack and defence there were 30 % lower."
        private string AirDoneWhy(AdmiraltyOrder order)
        {
            List<DateTime> days = order.AirDays.OrderBy(d => d).ToList();
            string on = Story.Join(days.Select((d, i) => i < days.Count - 1 && days[i + 1].Month == d.Month ? d.Day.ToString(CultureInfo.InvariantCulture) : d.ToString("d MMM", CultureInfo.InvariantCulture)));
            return $"Aircraft reached the front on {days.Count} days: {on}. While {order.AirMost} flew, the enemy's attack and defence there were {100 * FrontEffects.AirShare(order.AirMost):0} % lower.";
        }

        // Its line under the RESULT: "Lost: 1 F-1 to ground fire."; null: none.
        private string AirResultLine(AdmiraltyOrder order) => order.AirLost.Count == 0 ? null
            : $"Lost: {Story.Join(order.AirLost.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => $"{l.Value} {_catalog.DisplayName(l.Key)}"))} to ground fire.";

        // Time run out: "aircraft at the front on 2 days of 3".
        private static string AirStanding(AdmiraltyOrder order) => order.Progress < 1 ? "no aircraft at the front"
            : $"aircraft at the front on {order.Progress:0} day{(order.Progress == 1 ? "" : "s")} of {order.Required}";
    }
}
