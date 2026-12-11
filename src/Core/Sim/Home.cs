using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.24: carrier flights on the map; alpha-findings F13's verification) Where a flight goes home to: a field of its side
    // (BaseId; its position is fixed) or its carrier's deck (HullId, a Hull.Id; its position is where the carrier's group is now,
    // so a flight bound for it aims again as that moves: AirOperations.UpdateFlight). The one thing every LandingBaseId,
    // DestinationField and HomeField user goes through (AirOperations.HomeOf, DestinationOf), so that none is left that takes a
    // carrier for a field and dereferences a base that isn't there. Null where a flight has nowhere to go (no field of its side left,
    // its carrier gone).
    internal sealed class Home
    {
        public string Name;
        public GeoPoint Point;
        // The field's id; null for a carrier.
        public string BaseId;
        // The carrier's Hull.Id; 0 for a field.
        public int HullId;
        // (Rework A) The carrier's group (null for a field): she sails 6x her speed on the map (Movement.MapKnots), so the way home to her
        // is to where she will be when the flight gets there (MeetPoint), not to where she is now.
        public TaskForce Group;

        public bool IsCarrier => HullId != 0;

        // From `from` to where she is now (Point): the landing check (AirOperations.Arrive: within LandingNm of her now) and the map.
        public double DistanceNm(GeoPoint from) => GeoPoint.DistanceNm(from, Point);

        // (Rework A: aim ahead at the carrier's intercept point) Where an aircraft at `knots` from `from` meets her (CarrierAir.Intercept:
        // lead pursuit along her course at her map speed); a field's place for a field.
        public GeoPoint MeetPoint(GeoPoint from, double knots) => Group == null ? Point : CarrierAir.Intercept(Group, from, knots);

        // The way home flown (bingo, the fuel after a battle, a relief's turn home): to the meeting point.
        public double WayNm(GeoPoint from, double knots) => GeoPoint.DistanceNm(from, MeetPoint(from, knots));
    }
}
