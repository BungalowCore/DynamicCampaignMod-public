using System;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C3) What the weather does on the campaign
    // map, as pure rules on a WeatherSample (the model's, WeatherModel.At): the same for both sides (the same rules for the AI), and the
    // same thresholds the map's effect zones are drawn by (WeatherZones, C2: decks closed red, patrol craft in port amber, fog white), so the
    // map and the rules agree. WeatherEffects applies them each step; nothing here knows the state's groups.
    // - Air operations: a carrier's deck closes in a typhoon (the model's Typhoon flag: 41 kn+ local inside a 64 kn+ tropical cyclone, round
    //   30) or at sea state 8+; a land airfield only in a typhoon. Closed: no launches and no recoveries there.
    // - Ship speed caps by the sea state where the group is, in real knots (the map's 6x, Movement.MapFactor, on top): patrol craft (under
    //   Commander.PatrolCraftTonnes, 1,200 t) 25 kn at sea state 5, 15 at 6, 8 at 7+, and they don't sail from port at 7+; escorts (and
    //   surfaced submarines, small auxiliaries and landing ships) 22 kn at 7, 15 at 8+; capital ships and big auxiliaries (BigAuxiliaryTonnes
    //   and over) 18 kn at 8+; submerged submarines are not slowed. A group sails at its slowest member's cap (WeatherEffects).
    // - Detection (Intel/Detection's sweeps): fog cuts an aircraft's search against ships x0.6 (ship radar unchanged); heavy rain or
    //   thunderstorms cut radar x0.85; sea state 6+ cuts sonar x0.7 and the radar sighting of a submarine at the surface x0.6; ESM never (the
    //   map has no ESM sensor: nothing to cut). Fog and rain are taken at the searcher (its own eyes and radar look through the weather
    //   around it), the sea state at the target (the clutter round a small hull, the sea noise where the boat is).
    internal static class WeatherRules
    {
        // --- Air operations ---------------------------------------------------------------------------------------------------------

        // (The zones' own test, so a deck shown red on the map is closed here.)
        public static bool DeckClosed(in WeatherSample s) => WeatherZones.DecksClosed(s);

        // (Land airfields close only in a typhoon.)
        public static bool FieldClosed(in WeatherSample s) => s.Typhoon;

        // Why it is closed, for a message: "Typhoon Kit", "a typhoon" (no storm named), "sea state 8".
        public static string ClosedBy(in WeatherSample s) =>
            s.Typhoon ? (string.IsNullOrEmpty(s.StormLabel) ? "a typhoon" : s.StormLabel) : $"sea state {s.SeaState}";

        // --- Ships ---------------------------------------------------------------------------------------------------------------------

        // How a hull keeps the sea, for its speed cap. (Rework C3) Patrol craft (Commander.ShipRole.PatrolCraft: under
        // 1,200 t); escorts; capital ships and big auxiliaries; submerged submarines. (The campaign map has no snorkel or surface state for a
        // boat at sea: its submarine groups are submarine contacts, found by sonar alone (Detection.KindOf), i.e. submerged, nuclear and
        // diesel alike, so they are never slowed; a boat alongside its replenishment ship is on the surface (Detection.Surfaced) but holds
        // there, so no cap is needed.) A landing ship or a replenishment ship (Commander's Landing, Auxiliary roles) of BigAuxiliaryTonnes or
        // more is a big auxiliary (an LPD, an LHA, a fleet oiler: 18 kn at sea state 8+), a smaller one an escort's (an LST of 4,000 t); so is
        // a merchant of a convoy by its tonnage.
        internal enum SeaKeeping { PatrolCraft, Escort, Capital, Submerged }

        public const double BigAuxiliaryTonnes = 10000;

        public static SeaKeeping KeepingOf(CampaignState state, IUnitCatalog catalog, Hull ship)
        {
            Commander.ShipRole role = Commander.RoleOf(state, catalog, ship);
            switch (role)
            {
                case Commander.ShipRole.Submarine:
                case Commander.ShipRole.Ballistic:
                    return SeaKeeping.Submerged;
                case Commander.ShipRole.PatrolCraft:
                    return SeaKeeping.PatrolCraft;
                case Commander.ShipRole.Capital:
                    return SeaKeeping.Capital;
                case Commander.ShipRole.Landing:
                case Commander.ShipRole.Auxiliary:
                    return (catalog.Ship(ship.UnitIni)?.DisplacementT ?? 0) >= BigAuxiliaryTonnes ? SeaKeeping.Capital : SeaKeeping.Escort;
                default:
                    return SeaKeeping.Escort;
            }
        }

        // The caps (real knots), by sea state.
        public const double PatrolSs5Kn = 25, PatrolSs6Kn = 15, PatrolSs7Kn = 8, EscortSs7Kn = 22, EscortSs8Kn = 15, CapitalSs8Kn = 18;

        // The most a hull of that keeping may sail at in that sea state; PositiveInfinity: no cap.
        public static double CapKnots(SeaKeeping keeping, int seaState)
        {
            switch (keeping)
            {
                case SeaKeeping.PatrolCraft:
                    return seaState >= 7 ? PatrolSs7Kn : seaState == 6 ? PatrolSs6Kn : seaState == 5 ? PatrolSs5Kn : double.PositiveInfinity;
                case SeaKeeping.Escort:
                    return seaState >= 8 ? EscortSs8Kn : seaState == 7 ? EscortSs7Kn : double.PositiveInfinity;
                case SeaKeeping.Capital:
                    return seaState >= 8 ? CapitalSs8Kn : double.PositiveInfinity;
                default:
                    return double.PositiveInfinity;
            }
        }

        // (Patrol craft don't sail from port at SS7+; the zones' amber, WeatherZones.PatrolInPort.)
        public static bool PatrolCraftStayInPort(in WeatherSample s) => WeatherZones.PatrolInPort(s);

        // --- Detection -----------------------------------------------------------------------------------------------------------------

        public const double FogAirSearch = WeatherZones.FogAirSearch, RainRadar = 0.85, SeaSonar = 0.7, SeaSurfacedRadar = 0.6;
        public const int SonarSeaState = 6;

        // What kind of searcher a sensor is (Detection.Sensor.What): an aircraft (its radar and eyes, sonobuoys for submarines), a
        // submarine (its sonar: what it hears, ships and boats alike), a ship (radar, its hull sonar for submarines), a base (radar).
        internal enum Searcher { Aircraft, Submarine, Ship, Base }

        // The share of a sensor's range left against a target of `kind`: `atSensor` the weather where the searcher is, `atTarget` where the
        // target is; `surfaced`: a submarine seen at the surface (Detection.Surfaced: alongside its replenishment ship), a small radar target.
        // - a submarine contact is found by sonar (any searcher's SubsurfaceNm): x0.7 at sea state 6+ at the target;
        // - a submarine's own ranges are its sonar's (its surface range, ships heard): x0.7 at sea state 6+ at the target; its air range
        //   (the periscope's look) as it is;
        // - any other searcher's surface and air ranges are radar: x0.85 in heavy rain or thunderstorms at the searcher; an aircraft's
        //   surface range (radar and eyes: the identification a search needs) x0.6 in fog there;
        // - a surfaced submarine, by radar: x0.6 at sea state 6+ at it.
        public static double RangeFactor(Searcher searcher, ContactKind kind, in WeatherSample atSensor, in WeatherSample atTarget, bool surfaced = false)
        {
            bool roughAtTarget = atTarget.SeaState >= SonarSeaState;
            if (kind == ContactKind.Submarine)
                return roughAtTarget ? SeaSonar : 1;
            if (searcher == Searcher.Submarine)
                return kind == ContactKind.Surface && roughAtTarget ? SeaSonar : 1;
            double f = 1;
            if (atSensor.HeavyRain || atSensor.Thunderstorm)
                f *= RainRadar;
            if (searcher == Searcher.Aircraft && kind == ContactKind.Surface && atSensor.Fog)
                f *= FogAirSearch;
            if (surfaced && kind == ContactKind.Surface && roughAtTarget)
                f *= SeaSurfacedRadar;
            return f;
        }

        // The part of RangeFactor known from the searcher's weather alone (the map's fog layer: how far each sensor clears the sea, its
        // air and surface ranges; the target's sea state can't be drawn): rain on radar, fog on an aircraft's surface search.
        public static double SensorSideFactor(Searcher searcher, ContactKind kind, in WeatherSample atSensor) =>
            kind == ContactKind.Submarine || searcher == Searcher.Submarine ? 1 : RangeFactor(searcher, kind, atSensor, default);
    }
}
