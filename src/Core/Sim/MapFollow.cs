using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // What the campaign map keeps centred on (Follow): a group of ours at sea or a flight of ours in the air, until something else is
    // picked on the map, a panel opens (the screen says so: Stop) or it is gone. Out of CampaignUI so that a test can reach it.
    internal sealed class MapFollow
    {
        private readonly CampaignState _state;

        public MapFollow(CampaignState state) => _state = state;

        public Mover Followed { get; private set; }

        public bool Following(Mover mover) => mover != null && ReferenceEquals(Followed, mover);

        // Still there to be followed: a group at sea, a flight in the air (landed, or lost, it is gone from the flights).
        public bool OnTheMap(Mover mover) =>
            mover is TaskForce group ? group.AtSea && _state.TaskForces.Contains(group) : mover is Flight flight && _state.Flights.Contains(flight);

        // (0.25, audit F01) Ours only: following an enemy convoy kept the map on its true position, contact or none. False, stopped, when it can't be.
        public bool Start(Mover mover)
        {
            Followed = mover != null && OnTheMap(mover) && _state.IsPlayerSide(mover.SideId) ? mover : null;
            return Followed != null;
        }

        public void Stop() => Followed = null;

        // Something picked on the map (`any`: not just nothing): no longer following, unless it is what is followed.
        public void SelectionChanged(bool any, Mover selected)
        {
            if (any && !ReferenceEquals(selected, Followed))
                Followed = null;
        }

        // Each frame: where to centre the map; false, stopped, once it is gone.
        public bool Where(out GeoPoint at)
        {
            at = default;
            if (Followed == null)
                return false;
            if (!OnTheMap(Followed))
            {
                Followed = null;
                return false;
            }
            at = Followed.Position;
            return true;
        }
    }
}
