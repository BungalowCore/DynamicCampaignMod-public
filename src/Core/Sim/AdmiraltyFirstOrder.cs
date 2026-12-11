using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G4b: a Career start's first order is an Admiralty order, with its briefing, instead of
    // a plain Patrol, a custom order based on the start and its context) A start's first order (campaign.json
    // careerStarts.starts[].firstOrder, FirstOrderDefinition), written for its place and situation, its details filled from the situation as
    // the game starts: a hold of a sea area or a defence of a base of ours (any ship of his counts, submarines too: HoldShips 1); an intercept
    // of the nearest enemy surface group, a hunt of the nearest enemy submarine, a cover of the nearest lane segment of ours, within its radius,
    // or a raid on the lanes into an enemy port. Its object missing (no enemy there, no lane), it is a hold of the area instead, with the
    // staff's words for it. Issued as any of a Captain's orders: under way at once, from his superior (OfferOrder), its paper opening by itself.
    internal sealed partial class Admiralty
    {
        // The side's points a first order pays (its promotion points are any order's: OrderPoints).
        public const int FirstOrderPoints = 30;

        // The start's first order, issued; null when it has none, or outside Career, or with no post.
        // (Wherever the start puts it: written for that start, so the Career's area rule (InHisArea) leaves it alone.)
        public AdmiraltyOrder FirstOrder(CareerStartDefinition start)
        {
            _writtenForStart = true;
            try
            {
                return FirstOrderOf(start);
            }
            finally
            {
                _writtenForStart = false;
            }
        }

        private AdmiraltyOrder FirstOrderOf(CareerStartDefinition start)
        {
            FirstOrderDefinition d = start?.firstOrder;
            string side = _state.PlayerSideId;
            if (d == null || !InCareer || CareerPost == null)
                return null;
            GeoPoint at = PlaceOf(d, start);
            AdmiraltyOrder order = Written(d, at, side);
            bool found = order != null;
            // ((1.0.1 aswOrder) A submarine there that no ship of his can hunt (no anti-submarine ship, attack submarine nor helicopter
            // aboard: SubHunter): his ships' want, not its distance, is why (Pegasus hydrofoils off Samar, Alvands in the Strait of Otranto).)
            bool noHunters = found && order.Kind == OrderKind.HuntSubmarine && start.kind != CareerStartKind.Air && !Mine(side).Any(t => t.Ships.Any(SubHunter));
            // (Never one his command can't carry out (Fits, as every Career order): an air start's squadrons are the player's pick, and fighters
            // cover no lane, nor strike a ship, nor reach every group.)
            if (order != null && !Fits(Sided(order, side, d)))
                order = null;
            if (order != null)
            {
                if (!string.IsNullOrWhiteSpace(d.title))
                    order.Title = d.title.Trim();
                if (!string.IsNullOrWhiteSpace(d.briefing))
                    order.Briefing = d.briefing.Trim();
            }
            // (Its object missing or out of reach: a sea start holds the area, else the waters where it starts; an air start, whose aircraft hold
            // nothing, covers the lane of ours nearest its field; none of these fitting, no order yet, told.)
            else
            {
                string why = noHunters ? "An enemy submarine is about, but your ships carry nothing to hunt one with: no anti-submarine weapons and no helicopter aboard."
                    : found ? $"{Capital(Expected(d.kind))} lies beyond your reach for now." : $"The staff expected {Expected(d.kind)} there, and nothing is found now.";
                GeoPoint home = PlaceOf(new FirstOrderDefinition(), start);
                foreach (GeoPoint p in start.kind == CareerStartKind.Air ? new GeoPoint[0] : new[] { at, home })
                {
                    AdmiraltyOrder hold = HoldArea(d, p, $"Hold the waters {_battles.Where(p)}",
                        $"{why} Keep a ship of yours within {d.radiusNm:0} nm of the point for {d.hours:0} hours in all within {d.days:0} days, and report what comes.");
                    if (Fits(Sided(hold, side, d)))
                    {
                        order = hold;
                        break;
                    }
                }
                if (order == null && start.kind == CareerStartKind.Air
                    && Written(new FirstOrderDefinition { kind = "coverLane", radiusNm = double.MaxValue, hours = d.hours, days = d.days }, home, side) is AdmiraltyOrder cover
                    && Fits(Sided(cover, side, d)))
                    order = cover;
                if (order == null)
                {
                    _state.Tell(side, $"No orders from {Career.SuperiorName(_state)} yet: your {(start.kind == CareerStartKind.Air ? "squadrons have" : "command has")} nothing in reach "
                                      + "they can do. Orders follow as the war develops.", MessageKind.Admiralty, MessageLevel.Routine);
                    return null;
                }
            }
            order.DurationHours = Math.Max(1, d.days * 24);
            order.RewardRenown = 0;
            order.PenaltyRenown = 0;
            // ((Review COMMAND-9) The 30 written is what it pays: set after the offer, which doubles every other order's pay.)
            AdmiraltyOrder offered = OfferOrder(order, side);
            offered.RewardPoints = FirstOrderPoints;
            return offered;
        }

        // Where the order is: its own point, else its base, else the start's point or field.
        private GeoPoint PlaceOf(FirstOrderDefinition d, CareerStartDefinition start)
        {
            if (d.lat.HasValue && d.lon.HasValue)
                return new GeoPoint(d.lat.Value, d.lon.Value);
            if (d.@base != null && _state.Base(d.@base) is BaseDefinition b)
                return _state.Position(b);
            if (start.lat.HasValue && start.lon.HasValue)
                return new GeoPoint(start.lat.Value, start.lon.Value);
            return start.@base != null && _state.Base(start.@base) is BaseDefinition field ? _state.Position(field) : default;
        }

        // The written order, its object found; null when it isn't there (the hold instead: FirstOrder).
        private AdmiraltyOrder Written(FirstOrderDefinition d, GeoPoint at, string side)
        {
            switch (d.kind)
            {
                case "hold":
                    return HoldArea(d, at, $"Hold the waters {_battles.Where(at)}", null);
                case "defend":
                    if (!(_state.Base(d.@base) is BaseDefinition ours) || _state.OwnerOf(ours.id) != side)
                        return null;
                    return new AdmiraltyOrder
                    {
                        Kind = OrderKind.DefendBase, Title = $"Defend {ours.name}", BaseId = ours.id, Area = _state.Position(ours), AreaNm = d.radiusNm,
                        Required = (int)Math.Max(1, d.hours), HoldShips = 1,
                    };
                case "intercept":
                case "hunt":
                {
                    bool subs = d.kind == "hunt";
                    TaskForce enemy = _state.TaskForces
                        .Where(t => t.SideId != side && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni)) == subs
                                    && GeoPoint.DistanceNm(t.Position, at) <= d.radiusNm)
                        .OrderBy(t => GeoPoint.DistanceNm(t.Position, at)).ThenBy(t => t.Id).FirstOrDefault();
                    if (enemy == null)
                        return null;
                    return new AdmiraltyOrder
                    {
                        Kind = subs ? OrderKind.HuntSubmarine : OrderKind.Intercept, Title = subs ? "Hunt the enemy submarine" : "Intercept the enemy group",
                        TargetId = enemy.Id, TargetShips = enemy.Ships.Count, Area = Believed(enemy, side).Where, AreaNm = Math.Min(d.radiusNm, 60), Required = 1,
                    };
                }
                case "coverLane":
                {
                    LaneSegment segment = Lanes?.Network.SegmentsOf(side)
                        .Select(s => (Segment: s, Nm: GeoPoint.DistanceNm(s.Mid, at))).Where(x => x.Nm <= d.radiusNm)
                        .OrderBy(x => x.Nm).ThenBy(x => x.Segment.Id, StringComparer.Ordinal).Select(x => x.Segment).FirstOrDefault();
                    if (segment == null || Lanes.StateOf(segment) == null)
                        return null;
                    AdmiraltyOrder cover = CoverLaneOrder(segment);
                    cover.Required = (int)Math.Max(1, d.hours);
                    return cover;
                }
                case "raid":
                    return _state.Base(d.@base) is BaseDefinition port && _state.OwnerOf(port.id) != side ? LaneRaidOn(port, "") : null;
                default:
                    return null;
            }
        }

        // An order given its side and time, for Fits.
        private static AdmiraltyOrder Sided(AdmiraltyOrder order, string side, FirstOrderDefinition d)
        {
            order.SideId = side;
            order.DurationHours = Math.Max(1, d.days * 24);
            return order;
        }

        // A hold of the area round `at`: any ship of his counts (HoldShips 1).
        private AdmiraltyOrder HoldArea(FirstOrderDefinition d, GeoPoint at, string title, string briefing) => new AdmiraltyOrder
        {
            Kind = OrderKind.Barrier, Title = title,
            Briefing = briefing ?? $"Keep a ship of yours within {d.radiusNm:0} nm of the point for {d.hours:0} hours in all within {d.days:0} days.",
            Area = at, AreaNm = d.radiusNm, Required = (int)Math.Max(1, d.hours), HoldShips = 1,
        };

        private static string Expected(string kind) => kind switch
        {
            "intercept" => "an enemy group",
            "hunt" => "an enemy submarine",
            "coverLane" => "one of our lanes to cover",
            "raid" => "enemy shipping",
            "defend" => "our base to guard",
            _ => "a station to keep",
        };

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
