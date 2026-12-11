namespace DynamicCampaignMod.Core.State
{
    // (Campaign rework A: ships move 6x faster on the campaign map, the displayed speed unchanged) The campaign map's time
    // scale for ships: every task force (both sides, submarines and convoys too) covers ShipFactor times its speed on the map; aircraft and
    // missiles fly at their own. Kept here, with the state, so that what the state reckons with it (a ship contact's ages and its typical
    // speed: Contact.MapFactor) needs nothing of the simulation; Sim.Movement applies it (Movement.ShipMapFactor, MapFactor, MapKnots).
    // ((F5: ship map speed 3x) 3, 6 before; the knots shown unchanged. What was reckoned from it follows by itself:
    // the AI's transit and chase limits, the Admiralty's slacks, contacts' ages, the retreat's clearance, the lanes' round trips.)
    internal static class MapScale
    {
        public const double ShipFactor = 3;
    }
}
