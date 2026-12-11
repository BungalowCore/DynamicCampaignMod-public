using System;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // How far a unit sees each kind of target, in nm, by what it is (Detection picks one per unit; 0.19.1):
    // - bases: 100 surface, 200 air, no submarines;
    // - ships: 70 surface, 150 air; submarines 20 (its sonar), 50 for an ASW-rated ship (0.22: Detection.AswRated, the ASW role
    //   or an ASW rating of 5 or more, as the Admiralty's route clearing counts them);
    // - a convoy (0.22): its merchants' and escort's, 70 surface, 150 air, no submarines;
    // - a group with a carrier (0.20): 200 surface and air, as an AWACS; submarines 50;
    // - submarines: 50 surface, 20 air; submarines 20;
    // - aircraft: fighters and any other type 50 surface and air; AWACS (AEW) 200 both; ASW aircraft (an ASW loadout,
    //   helicopters and patrol aircraft alike) 100 both, and submarines 50; reconnaissance and patrol aircraft (MPA)
    //   without an ASW loadout 200 both. Only ASW aircraft, warships and submarines ever see a submarine.
    // 0.22 (submarine detection 50 nm by ASW ships only: ASW-rated ships, carrier groups and ASW aircraft 50, other
    // warships 20; submarines detect ships at 50 nm as before; convoys, their escort and merchants, can't detect
    // submarines): SonarNm, AswShip.
    // (Rework O1: real sensors replace the flat SensorProfile tables) A ship's, a convoy's and an aircraft's surface and
    // air ranges now come from its own game sensors (Suite: Intel/SensorSuite, the target's size and height asked per target, RangeFor with a
    // TargetSignature); SurfaceNm and AirNm are then its reach against the reference destroyer and fighter (TargetSignature.ReferenceShip,
    // ReferenceAircraft: what the map's fog layer draws). The tables above stay: for the bases (100/200), the submarines as sensors
    // and every SubsurfaceNm (submarine detection keeps its flat rules), and as the fallback of a unit whose data gives nothing
    // (Detection.ShipSensors, FlightSensors). A profile without a Suite sees every target at its flat ranges, as before.
    internal readonly struct SensorProfile
    {
        public readonly double SurfaceNm, AirNm, SubsurfaceNm;
        // (Rework O1) Its real sensors (null: the flat ranges above, whatever the target).
        public readonly SensorSuite Suite;

        public SensorProfile(double surfaceNm, double airNm, double subsurfaceNm, SensorSuite suite = null)
        {
            SurfaceNm = surfaceNm;
            AirNm = airNm;
            SubsurfaceNm = subsurfaceNm;
            Suite = suite;
        }

        // (Rework O1) A profile of real sensors: its reach against the reference targets, its flat submarine range.
        public static SensorProfile Of(SensorSuite suite, double subsurfaceNm) => new SensorProfile(
            suite.Range(ContactKind.Surface, TargetSignature.ReferenceShip), suite.Range(ContactKind.Air, TargetSignature.ReferenceAircraft), subsurfaceNm, suite);

        // ((Rework O2, performance) The farthest it sees anything (SensorSuite.MaxNm, its flat ranges): Detection.Best's cull.)
        public double MaxNm => Math.Max(Suite?.MaxNm ?? Math.Max(SurfaceNm, AirNm), SubsurfaceNm);

        // A submarine's own sonar at another, and a warship's not rated for ASW; an ASW-rated ship's, a carrier group's and an ASW
        // aircraft's.
        public const double SubmarineNm = 20, SonarNm = 50;

        public static readonly SensorProfile Base = new SensorProfile(100, 200, 0);
        // ((Rework G7: that base's air sight 200 nm down to 50 nm for 48 h) Its early-warning radar struck: surface unchanged, Sim/LandSites.)
        public static readonly SensorProfile BaseRadarOut = new SensorProfile(100, Sim.LandSites.RadarAirNm, 0);
        // ((+50 nm air sight for the base on the campaign map while one stands) A base with a radar standing, Sim/Invasions.RadarStands.)
        public static readonly SensorProfile BaseWithRadar = new SensorProfile(100, 250, 0);
        public static readonly SensorProfile Ship = new SensorProfile(70, 150, SubmarineNm);
        public static readonly SensorProfile AswShip = new SensorProfile(70, 150, SonarNm);
        public static readonly SensorProfile Convoy = new SensorProfile(70, 150, 0);
        public static readonly SensorProfile Submarine = new SensorProfile(50, 20, SubmarineNm);
        public static readonly SensorProfile Aircraft = new SensorProfile(50, 50, 0);
        public static readonly SensorProfile AewAircraft = new SensorProfile(200, 200, 0);
        public static readonly SensorProfile AswAircraft = new SensorProfile(100, 100, SonarNm);
        public static readonly SensorProfile ReconAircraft = new SensorProfile(200, 200, 0);
        // A group with a carrier (0.20: its fog of war the same as an AWACS's, submarines as any ship's): its air
        // group's eyes, without the flights on the map.
        public static readonly SensorProfile Carrier = new SensorProfile(200, 200, SonarNm);

        public double RangeFor(ContactKind kind) => kind switch
        {
            ContactKind.Air => AirNm,
            ContactKind.Submarine => SubsurfaceNm,
            _ => SurfaceNm,
        };

        // (Rework O1) Its range against `target` seen as `kind`: its real sensors' for a ship or an aircraft, the flat one for a submarine or
        // without a Suite: its reach, the fog's edge.
        public double RangeFor(ContactKind kind, in TargetSignature target) => Look(kind, target).Edge;

        // ((Rework O1) And its firm band and identification range (SensorLook): a flat profile firm all the way, as before.)
        public SensorLook Look(ContactKind kind, in TargetSignature target) =>
            Suite == null || kind == ContactKind.Submarine ? SensorLook.Flat(RangeFor(kind)) : Suite.Look(kind, target);

        // A group sees with its best sensor for each kind of target. ((Rework O1) Its real sensors all together (SensorSuite.Merge), a member
        // without any standing in with its flat ranges as a floor.)
        public static SensorProfile Max(SensorProfile a, SensorProfile b)
        {
            SensorSuite suite = a.Suite == null && b.Suite == null ? null
                : SensorSuite.Merge(a.Suite ?? SensorSuite.Flat(a.SurfaceNm, a.AirNm), b.Suite ?? SensorSuite.Flat(b.SurfaceNm, b.AirNm));
            return new SensorProfile(Math.Max(a.SurfaceNm, b.SurfaceNm), Math.Max(a.AirNm, b.AirNm), Math.Max(a.SubsurfaceNm, b.SubsurfaceNm), suite);
        }
    }
}
