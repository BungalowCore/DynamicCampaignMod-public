using System;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI package L4: the fourth test's freeze, BattleSession.PlaceAirStations) Where the game's own placing of an air station
    // puts it (the game's code, 0.8.6 and, for the CAP stations' fan, 0.9.2: FlightDeck.SetThreatBearingStationPosition: with its threat bearing above 360, "none", the station at
    // (0, h, range) rotating with its leader (275.59 units out for an airfield, a LandUnit); else (0, h, range) turned by the bearing about
    // the vertical, not rotating; h the aircraft's cruise height), and whether a station must be placed again: only when it is not already
    // within KeepUnits of that point, or rotates otherwise. Placing a station is costly in the game (a new waypoint task and its listeners,
    // never all released), so a station already where it should be is left alone.
    internal static class StationPlacing
    {
        // The game's "no threat bearing" (FlightDeck._threatBearing above 360), an airfield's rotating station range (units), and the
        // distance (units, a quarter of a nautical mile) within which a station counts as placed.
        public const double NoBearingAbove = 360, AirfieldRange = 275.59497, KeepUnits = 27.559496 / 4;

        // (Game 0.9) The game now fans a deck's CAP stations out: the first of its formation's CAP stations on the bearing, the next ones
        // turned off it by CapSpreadDeg (the game's FlightDeck.CapStationSpread, 0.9.2: 0, 40, -40, 75, -75, by the station's place among
        // the formation's CAP stations, round again from the sixth), with a threat bearing and without. Until 0.8.7 every CAP station of a
        // deck went to the one point. The mod places each CAP station on a bearing of its own choosing (the deck's, its split axis), so:
        // - with a bearing, the game is handed the bearing less the turn it is about to add (GameBearing): the station stands where the
        //   mod means it to, and Vector is as before;
        // - with none (the rotating stations, where the mod has no bearing to hold), the game's fan stands, and Vector says where it puts
        //   the station (`spreadDeg`), or the station would be placed again at every look: the freeze of package L4.
        private static readonly double[] CapSpread = { 0, 40, -40, 75, -75 };

        // The turn the game gives the CAP station at `capIndex` among its formation's CAP stations (0 for the first, and for one that is no CAP station: -1).
        public static double CapSpreadDeg(int capIndex) => capIndex > 0 ? CapSpread[capIndex % CapSpread.Length] : 0;

        // The threat bearing to hand the game so that, after its turn of `spreadDeg`, the station stands on `bearingDeg`: in 0..360 (above
        // 360 is the game's "none"); "none" stays "none".
        public static double GameBearing(double bearingDeg, double spreadDeg) =>
            bearingDeg > NoBearingAbove ? bearingDeg : ((bearingDeg - spreadDeg) % 360 + 360) % 360;

        // The station's horizontal offset from its leader (x east, z north, units) and whether it rotates with the leader. `spreadDeg`: the
        // game's turn of a CAP station (CapSpreadDeg), which only shows with no threat bearing (see above).
        public static (double X, double Z, bool Rotates) Vector(double bearingDeg, double range, bool airfield, double spreadDeg = 0)
        {
            if (bearingDeg > NoBearingAbove)
            {
                double reach = airfield ? AirfieldRange : range, turn = spreadDeg * Math.PI / 180;
                return (reach * Math.Sin(turn), reach * Math.Cos(turn), true);
            }
            double rad = bearingDeg * Math.PI / 180;
            return (range * Math.Sin(rad), range * Math.Cos(rad), false);
        }

        // (A formation station (a threat-axis slot, a decoy picket) moved to (toX, toZ) with the rotation override `to`:
        // whether it moves at all from (x, z) with `now` (the same override, within KeepUnits: no placing).
        public static bool Moves(double x, double z, (bool, bool) now, double toX, double toZ, (bool, bool) to) =>
            now != to || Math.Sqrt((x - toX) * (x - toX) + (z - toZ) * (z - toZ)) > KeepUnits;

        // (Several Hawkeyes flying in formation is not realistic) Every AEW aircraft of a deck was placed on the one bearing and
        // range, so two on station and a relief flew as one. Each keeps a station of its own: slot 0 on the axis (with no threat axis, the game's own rotating station), the
        // next AewSlotDeg to one side, then to the other, then twice that. A slot is held for as long as its aircraft is up, so one arriving moves none of the others.
        public const double AewSlotDeg = 60;

        public static double AewSlotBearing(double main, int slot)
        {
            if (slot <= 0)
                return main;
            double off = (slot + 1) / 2 * AewSlotDeg * (slot % 2 == 1 ? 1 : -1);
            return (((main > NoBearingAbove ? 0 : main) + off) % 360 + 360) % 360;
        }

        // The lowest slot none of `taken` holds.
        public static int FreeSlot(System.Collections.Generic.IEnumerable<int> taken)
        {
            var used = new System.Collections.Generic.HashSet<int>(taken);
            int slot = 0;
            while (used.Contains(slot))
                slot++;
            return slot;
        }

        // A true-bearing slot north-referenced (its override (on, not rotating)): its offset by the bearing alone, whatever its leader's heading.
        public static (double X, double Z) TrueBearing(double bearingDeg, double range) =>
            (range * Math.Sin(bearingDeg * Math.PI / 180), range * Math.Cos(bearingDeg * Math.PI / 180));

        // ((UnitFormation.PerformConsequetiveTurn and ReturnToFormation re-task a station's unit rotating
        // with its leader whatever the station's override) The rotation a re-task keeps: north-up (not rotating) for one of the mod's own
        // north-up ship stations (`modNorthUp`: a threat-axis slot or decoy picket of the computer's, never an aircraft nor a player's unit)
        // re-tasked to keep station (the game's StationTask "wp", not reachable) relative to its formation's leader; else what was asked
        // (an aircraft's holding pattern on its carrier, "HoldingPattern_n", reachable, among others).
        public const string StationTask = "wp";

        public static bool HeldRotation(bool modNorthUp, bool toItsLeader, string name, bool reachable, bool asked) =>
            modNorthUp && toItsLeader && name == StationTask && !reachable ? false : asked;

        // ((Package L5; the fifth test: "air stations: 11 placed" for a CAP bearing 358 -> 357, 96-290 ms in one frame) Hysteresis: a station
        // within StationTurnDeg of its bearing and StationStepNm of its range is left where it is (its order's own steps, the CAP's
        // CapTurnDeg and CapStepNm, are larger: an order always moves them).
        public const double StationTurnDeg = 8, StationStepNm = 4, UnitsPerNm = 27.559496;

        // Whether a station now at (x, z), its rotation override as given, must be placed again to stand at `want`.
        public static bool Needs(double x, double z, bool overrideEnabled, bool overrideRotates, (double X, double Z, bool Rotates) want)
        {
            if (!overrideEnabled || overrideRotates != want.Rotates)
                return true;
            double off = Math.Sqrt((x - want.X) * (x - want.X) + (z - want.Z) * (z - want.Z));
            if (off <= KeepUnits)
                return false;
            double range = Math.Sqrt(x * x + z * z), wanted = Math.Sqrt(want.X * want.X + want.Z * want.Z);
            if (Math.Abs(range - wanted) >= StationStepNm * UnitsPerNm - 1e-9 || range <= KeepUnits || wanted <= KeepUnits)
                return true;
            double turn = Math.Abs(((Math.Atan2(x, z) - Math.Atan2(want.X, want.Z)) * 180 / Math.PI % 360 + 540) % 360 - 180);
            return turn >= StationTurnDeg - 1e-9;
        }
    }

    // ((Package L5; the fifth test: "air: its orders given" 96-290 ms in one frame, 11 stations placed at once) The placings due, spread
    // over the frames: PerFrame at most a frame (Take), in the order they came, one per key (a newer placing of a station replaces the one
    // waiting, keeping its place in the queue).
    internal sealed class PlacementQueue<TKey, TItem>
    {
        public const int PerFrame = 3;
        private readonly System.Collections.Generic.List<TKey> _order = new System.Collections.Generic.List<TKey>();
        private readonly System.Collections.Generic.Dictionary<TKey, TItem> _items = new System.Collections.Generic.Dictionary<TKey, TItem>();

        public int Count => _order.Count;

        public void Put(TKey key, TItem item)
        {
            if (!_items.ContainsKey(key))
                _order.Add(key);
            _items[key] = item;
        }

        public bool Remove(TKey key)
        {
            if (!_items.Remove(key))
                return false;
            _order.Remove(key);
            return true;
        }

        public void Clear()
        {
            _order.Clear();
            _items.Clear();
        }

        // The first `max` placings waiting (PerFrame by default), taken off the queue.
        public System.Collections.Generic.List<TItem> Take(int max = PerFrame)
        {
            var taken = new System.Collections.Generic.List<TItem>();
            while (taken.Count < max && _order.Count > 0)
            {
                TKey key = _order[0];
                _order.RemoveAt(0);
                taken.Add(_items[key]);
                _items.Remove(key);
            }
            return taken;
        }
    }
}
