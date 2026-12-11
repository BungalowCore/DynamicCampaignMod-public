using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Data
{
    // (Rework O1: real sensors replace the flat SensorProfile tables) What a unit class sees with and how it is seen, as
    // the game adapter reads it from the game's files (Game/Units/RatingFactsReader.Sight: the unit ini's [SensorSystemN] of Type Radar and
    // Visual with their systems/sensors.ini entries, its [SensorData]; tools/UnitSnapshot writes the same into the tests' snapshot). Raw
    // facts; the campaign map's ranges are made from them in Core (Intel/SensorSuite), once per class (Suite), never in the fog's sweep.
    // - Radars: every radar of the unit (search, directed search and fire control alike: SensorSuite takes the search ones), with the
    //   burn-through figures (PeakPower, Gain, Frequency) its radar equation needs and its MinAltitude, MaxAltitude, SubClutterVisibility and
    //   LookDownMultiplier;
    // - Optics: its visual sensors (bridge optics, periscopes, cockpit eyes, cameras): their VIDRangeMultiplier, MaxRangeMultiplier and
    //   LookDownMultiplier (from sensors.ini, the unit's own section over it; a [SensorSystemN] with no SystemName is the game's plain eye, 1 and 1);
    // - RcsM2: its radar cross-section as the game's SensorData reads it ([SensorData] RCS, a number or a name of sensors.ini's [RCS] table:
    //   Large 10,000, SemiLarge 1,000 ...; the game's Medium, 100, when none);
    // - VidNm: its [SensorData] VisualIdentificationRange (nm; the game's 10 when none): how far eyes identify it, and see it times their
    //   MaxRangeMultiplier;
    // - MinReturnKw: the game's MinDetectableReturnPowerRadar (sensors.ini [RCS], 2E-14 kW): the floor of every radar's equation.
    // - (Rework O2) Esm: its ESM sets ([SensorSystemN] of Type ESM with their sensors.ini entries: Type, Gain, AngularResolution,
    //   Frequencies, OverHorizonMultiplier), what it hears enemy radars with (Intel/Esm). Empty in a snapshot written before O2.
    // Null on a spec (ShipSpec.Sight, AircraftSpec.Sight) when nothing was read: a hand-made test spec, or a snapshot written before O1. A
    // spec with neither a search radar nor optics (SensorSuite.Usable) falls back to its SensorProfile table (Detection), logged once a class
    // by the adapter.
    internal sealed class SightFacts
    {
        public List<SensorFact> Radars = new List<SensorFact>();
        public List<SensorFact> Optics = new List<SensorFact>();
        public List<SensorFact> Esm = new List<SensorFact>();
        public double RcsM2 = 100, VidNm = 10, MinReturnKw = 2e-14;

        // (Intel/SensorSuite.Of: worked out once a class, on first use; not data, so not in the snapshot: FieldsOnly writes public fields.)
        internal object Suite;
        internal bool SuiteAirborne;
        // ((Rework O1) A carrier's suite with her air group's floor under it, worked out once too: Detection.ShipSensors.)
        internal object CarrierSuite;
        // ((Rework O2) Its ears (Intel/EsmSuite.Of) and its search radars as emitters (Intel/EmitterSuite.Of), each worked out once too.)
        internal object Ears, Emitters;
    }
}
