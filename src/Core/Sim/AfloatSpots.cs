using System;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25, audit F34: ships spawned on top of each other and collided or capsized) Where the battle's afloat check
    // (Game/Battle/BattleSession.CheckAfloat) puts a ship that starts in water too shallow for it, on the game's own terrain: the
    // nearest point deep enough within SearchNm, ApartNm clear of every other ship (where it is or was moved to); else astern of its
    // group's leader (the game side's, by the same test); else farther, to WideNm, still ApartNm clear; else, a packed harbour, the
    // nearest TightNm clear; else none (left where placed). Never on top of another ship: the last way out before took any deep
    // point however close to another, and grounded neighbours went to the same first one. The rings (0.1 nm, 24 bearings) start on
    // a bearing of the ship's own (Bearing), so neighbours don't scan the same points in the same order. Pure: the game side
    // gives its terrain (`deep`) and the other ships (`apart`, the distance to the nearest).
    internal static class AfloatSpots
    {
        public const double SearchNm = 3, ApartNm = 0.3, WideNm = 6, TightNm = 0.2, RingNm = 0.1;
        private const int Bearings = 24;

        public enum Way
        {
            Near,
            Beside,
            Far,
            Tight,
            Left,
        }

        // The rings' first bearing: every other ship of a group half a step (7.5°) round.
        public static double Bearing(int shipIndex) => Math.Abs(shipIndex) % 2 * (360.0 / Bearings / 2);

        // The nearest point beyond `fromNm` and within `toNm` of `from` that `fits` (rings of RingNm, Bearings bearings from
        // `bearing`), or null.
        public static GeoPoint? Nearest(GeoPoint from, double fromNm, double toNm, double bearing, Func<GeoPoint, bool> fits)
        {
            for (int ring = 1; fromNm + ring * RingNm <= toNm + 1e-6; ring++)
            {
                double r = fromNm + ring * RingNm;
                for (int k = 0; k < Bearings; k++)
                {
                    GeoPoint p = GeoPoint.Offset(from, bearing + k * 360.0 / Bearings, r);
                    p = new GeoPoint(p.Lat, GeoPoint.Lon180(p.Lon));
                    if (fits(p))
                        return p;
                }
            }
            return null;
        }

        // Where a grounded ship goes, and which way it was found. `deep`: enough water there for it; `apart`: how far the
        // nearest other ship is from there (nm); `besideLeader`: a point astern of its leader passing the clearance test it is
        // given, or null (none: no leader afloat).
        public static (GeoPoint? To, Way Way) Find(GeoPoint at, int shipIndex, Func<GeoPoint, bool> deep, Func<GeoPoint, double> apart,
                                                   Func<Func<GeoPoint, bool>, GeoPoint?> besideLeader)
        {
            double bearing = Bearing(shipIndex);
            bool Clear(GeoPoint p) => apart(p) >= ApartNm;
            if (Nearest(at, 0, SearchNm, bearing, p => deep(p) && Clear(p)) is GeoPoint near)
                return (near, Way.Near);
            if (besideLeader?.Invoke(Clear) is GeoPoint beside)
                return (beside, Way.Beside);
            if (Nearest(at, SearchNm, WideNm, bearing, p => deep(p) && Clear(p)) is GeoPoint far)
                return (far, Way.Far);
            if (Nearest(at, 0, WideNm, bearing, p => deep(p) && apart(p) >= TightNm) is GeoPoint tight)
                return (tight, Way.Tight);
            return (null, Way.Left);
        }
    }
}
