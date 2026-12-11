using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O1: real sensors replace the flat SensorProfile tables, one model for both sides) How far a unit class
    // sees a ship or an aircraft on the campaign map, from its own game sensors (Data/SightFacts, read once a class by the game adapter),
    // worked out once a class (Of: cached on its SightFacts) and asked per target in the fog's sweep (Range: no file read there). The game's own
    // model (the game's code, 0.8.7: SensorSystemRadar.GetRange, RadarCalculator.createRadarEcho, SensorSystemVisual.GetRange), without what the
    // campaign map can't know:
    // - a radar (sensors.ini Type Search or DirectedSearch; fire-control radars, Type Targeting, left out as the game's search leaves them) sees
    //   the targets of its Role (Air, Surface, AirAndSurface; none: nothing) out to min(MaxRange, R(rcs)), R the game's radar equation
    //   (RadarCalculator.BaseMaxDetectionRangeMeter): R = (PeakPower(W) x G^2 x lambda^2 x rcs / (Pmin(W) x (4 pi)^3))^(1/4), G = 10^(Gain/10),
    //   lambda the game's wavelength of its Frequency band (Globals._waveLengthsForFrequencyBands: S-band 0.0999 m, UHF 0.461 ...), Pmin the
    //   game's MinDetectableReturnPowerRadar (sensors.ini [RCS], 2E-14 kW), rcs the target's [SensorData] RCS in m² (the game's maxRCS: it
    //   looks "ignoring aspect", GetRange). So range goes with rcs^(1/4) up to the radar's MaxRange, where it stops: no reference RCS is
    //   scaled against, MaxRange is the cap the game puts on the equation. An SPS-49 (280 kW, 39 dB, UHF, 250 nm): a fighter (SemiSmall, 10 m²)
    //   at 95 nm, a Tu-95 (300 m²) at 222 nm, any ship of 3,000 m² or more at its full 250 nm. No radar horizon, no
    //   jamming, no aspect, no crew; the weather's cut is Detection's (WeatherRules.RangeFactor), as before;
    // - altitude (campaign flights carry none; by mission profile, Detection.LowLevel): a flight is High (HighAltitudeM, transit,
    //   CAP, AEW, patrol) or Low (LowAltitudeM, a strike or anti-ship raid in its last LowLevelNm to its aim). As the game: a radar whose
    //   MinAltitude is above the target's height, or whose MaxAltitude is below it, doesn't see it (a Snoop Plate's 100 m top, an SPS-29's
    //   150 m floor). A low target besides: a ship's or a base's radar against the sea's clutter, x LowLevelFactor of its SubClutterVisibility
    //   (the mapping: 0.5 with none (no MTI) rising linearly to 0.95 at ClutterFullDb, 40 dB, and above: an SPS-49's 40 dB 0.95, an
    //   SPS-48's 35 dB 0.89, a Top Sail's none 0.5); an aircraft's radar looking down on it, x its LookDownMultiplier (the game's own figure
    //   for "a target on the sea's background": an AWG-9 0.85, an APQ-120 0.1; 1 when none), as an aircraft's radar on ships;
    // - eyes (the unit's Visual sensors: bridge optics, periscopes, cockpits, cameras) see a target out to its VisualIdentificationRange x
    //   their MaxRangeMultiplier (an Optics' 2.2), at most the game's absolute VisualCapNm (15 nm) x it; an aircraft's eyes on a ship or a
    //   low flyer x their LookDownMultiplier;
    // - a unit sees with its best sensor for the target, and a group with the best of its units (Merge, SensorProfile.Max);
    // - a floor (FloorSurfaceNm, FloorAirNm) for what isn't a sensor of its own: a carrier's air group (SensorProfile.Carrier, "as an AWACS",
    //   0.20), and a unit whose data gives nothing (Flat: its SensorProfile table, the fallback).
    // (The first build put ships at 160-324 nm of each other.) That range is the edge of the fog; a radar holds a firm
    // contact only within FirmShare (30 %) of it, beyond it a datum (Look: Edge, Firm, Identify; Detection.Datum). A low flyer gives a ship's
    // radar no datum. Eyes and flat floors stay firm all their range.
    internal sealed class SensorSuite
    {
        public const double KmPerNm = 1.852;
        // (A low-level altitude of 50-100 m.) A low flyer's height and a high one's (25,000 ft), and how far out from its
        // aim a strike comes down.
        public const double LowAltitudeM = 50, HighAltitudeM = 7600, LowLevelNm = 50;
        // LowLevelFactor: ClutterFloor with no MTI, + ClutterSpan at ClutterFullDb of SubClutterVisibility and more.
        public const double ClutterFloor = 0.5, ClutterSpan = 0.45, ClutterFullDb = 40;
        // The game's farthest look of eyes before their multiplier (SensorSystemVisual.MaxRangeInMeters, 413.39 units of 67.2 m: 27,780 m).
        public const double VisualCapNm = 27780 / 1852.0;
        // The game's MinDetectableReturnPowerRadar default (RCSValues), when the facts give none.
        public const double GameMinReturnKw = 2e-14;

        // One search radar, worked out once: its equation's factor (nm per m² to the 1/4: R = K x rcs^(1/4)), its MaxRange, what it looks at,
        // its altitude window, its factor against a low flyer and (an aircraft's) against a ship.
        private sealed class Radar
        {
            public double K, CapNm, MinAltM, MaxAltM, LowFactor, SurfaceFactor;
            public bool Air, Surface, Airborne;

            public double Nm(in TargetSignature t) => Math.Min(CapNm, K * t.Rcs4);
        }

        // (Rework O1: a radar's reach is the edge of the fog; only its inner 30 % gives a firm track) The share of a radar's
        // reach inside which it holds a firm contact (exact, identifiable); beyond it, out to the reach, a datum (Detection.Datum).
        public const double FirmShare = 0.3;

        // One visual sensor: its MaxRangeMultiplier, and its factor (an aircraft's LookDownMultiplier) on a ship or a low flyer.
        private sealed class Optic
        {
            public double RangeMultiplier, DownFactor;
        }

        private readonly Radar[] _radars;
        private readonly Optic[] _optics;
        // A flat table's floor (a unit without data: firm all the way, as before) and a radar's floor (a carrier's air group, her E-2C's eyes:
        // banded as any radar).
        public readonly double FloorSurfaceNm, FloorAirNm, BandSurfaceNm, BandAirNm;

        private SensorSuite(Radar[] radars, Optic[] optics, double floorSurfaceNm, double floorAirNm, double bandSurfaceNm = 0, double bandAirNm = 0)
        {
            _radars = radars;
            _optics = optics;
            FloorSurfaceNm = floorSurfaceNm;
            FloorAirNm = floorAirNm;
            BandSurfaceNm = bandSurfaceNm;
            BandAirNm = bandAirNm;
            double most = Math.Max(Math.Max(floorSurfaceNm, floorAirNm), Math.Max(bandSurfaceNm, bandAirNm));
            foreach (Radar r in radars)
                most = Math.Max(most, r.CapNm);
            foreach (Optic o in optics)
                most = Math.Max(most, VisualCapNm * o.RangeMultiplier);
            MaxNm = most;
        }

        // ((Rework O2, performance) The farthest it sees anything, whatever the target and the weather (every factor is 1 or
        // less): the fog's sweep skips a target beyond it before working out a look (Detection.Best).)
        public readonly double MaxNm;

        // Whether it has a radar that sees aircraft, or any radar at all (Detection: a tanker without one sees as a fighter).
        // ((Perf) Plain loops, no LINQ: the horizon ring asks each second.)
        public bool HasAirRadar
        {
            get
            {
                foreach (Radar r in _radars)
                    if (r.Air)
                        return true;
                return false;
            }
        }

        public bool HasRadar => _radars.Length > 0;
        // (Rework O1, the selected unit's horizon ring) A radar that sees ships (Detection.HorizonNm).
        public bool HasSurfaceRadar
        {
            get
            {
                foreach (Radar r in _radars)
                    if (r.Surface)
                        return true;
                return BandSurfaceNm > 0;
            }
        }

        // A search radar the suite takes: Type Search or DirectedSearch, a Role it knows.
        public static bool IsSearch(SensorFact r) =>
            r != null && (Is(r.Type, "Search") || Is(r.Type, "DirectedSearch")) && (Is(r.Role, "Air") || Is(r.Role, "Surface") || Is(r.Role, "AirAndSurface"));

        // Whether a class's facts give it sensors of its own (a search radar or eyes); none (or no facts read): its SensorProfile table stands in.
        // ((Perf: the campaign map must never chug) Asked for every flight at each fog sweep (Of): its eyes first, then its
        // radars in a plain loop, no LINQ.)
        public static bool Usable(SightFacts facts)
        {
            if (facts == null)
                return false;
            if (facts.Optics.Count > 0)
                return true;
            foreach (SensorFact r in facts.Radars)
                if (IsSearch(r))
                    return true;
            return false;
        }

        // A class's suite, worked out once and kept on its facts (`airborne`: an aircraft's, whose radars and eyes look down on ships and low
        // flyers). Null when not Usable.
        public static SensorSuite Of(SightFacts facts, bool airborne)
        {
            if (!Usable(facts))
                return null;
            if (facts.Suite is SensorSuite cached && facts.SuiteAirborne == airborne)
                return cached;
            double minReturn = facts.MinReturnKw > 0 ? facts.MinReturnKw : GameMinReturnKw;
            Radar[] radars = facts.Radars.Where(IsSearch).Select(r => new Radar
            {
                K = RadarFactor(r, minReturn),
                CapNm = (r.MaxRangeKm ?? 25) / KmPerNm,
                Air = Is(r.Role, "Air") || Is(r.Role, "AirAndSurface"),
                Surface = Is(r.Role, "Surface") || Is(r.Role, "AirAndSurface"),
                MinAltM = r.MinAltitudeM ?? 0,
                MaxAltM = r.MaxAltitudeM ?? 30480,
                LowFactor = airborne ? Clamp01(r.LookDown ?? 1) : LowLevelFactor(r.SubClutterDb),
                SurfaceFactor = airborne ? Clamp01(r.LookDown ?? 1) : 1,
                Airborne = airborne,
            }).ToArray();
            Optic[] optics = facts.Optics.Select(o => new Optic
            {
                RangeMultiplier = Math.Max(o.RangeMultiplier ?? 1, o.VidMultiplier ?? 1),
                DownFactor = airborne ? Clamp01(o.LookDown ?? 1) : 1,
            }).ToArray();
            var suite = new SensorSuite(radars, optics, 0, 0);
            facts.Suite = suite;
            facts.SuiteAirborne = airborne;
            return suite;
        }

        // A unit with no sensors of its own read: its table's ranges, whatever the target (the fallback).
        public static SensorSuite Flat(double surfaceNm, double airNm) => new SensorSuite(Array.Empty<Radar>(), Array.Empty<Optic>(), surfaceNm, airNm);

        // (Rework O2: Off, all the group's radars off, it sees by eyes, ESM and sonar) The same suite with its ships' radars
        // off (EMCON Off; and its look with land in the way, Detection's land check): its eyes kept; a carrier's
        // air-group floor kept too (her E-2C flies off the ship, its radar over any land: banded, WithFloor, as the auto-resolve's E-2C up); a
        // flat table's floor (a class without data, whose floor stands for its radar) cut to a bridge's eyes (FlatEyeSurfaceNm, FlatEyeAirNm).
        // (ESM and sonar aren't the suite's: Intel/EsmSuite, SensorProfile.SubsurfaceNm.)
        public SensorSuite Silent() =>
            new SensorSuite(Array.Empty<Radar>(), _optics, Math.Min(FloorSurfaceNm, FlatEyeSurfaceNm), Math.Min(FloorAirNm, FlatEyeAirNm), BandSurfaceNm, BandAirNm);

        // A bridge's eyes without data: the game's Optics (MaxRangeMultiplier 2.2) on the reference destroyer (10 nm) and
        // fighter (6 nm).
        public const double FlatEyeSurfaceNm = 22, FlatEyeAirNm = 13.2;

        // The same suite with a radar's floor under it (a carrier's air group: SensorProfile.Carrier; banded).
        public SensorSuite WithFloor(double surfaceNm, double airNm) =>
            new SensorSuite(_radars, _optics, FloorSurfaceNm, FloorAirNm, Math.Max(BandSurfaceNm, surfaceNm), Math.Max(BandAirNm, airNm));

        // A group's: every sensor of both (the best of them for each target is the best of the two), the higher floors.
        public static SensorSuite Merge(SensorSuite a, SensorSuite b)
        {
            if (a == null || ReferenceEquals(a, b))
                return b;
            if (b == null)
                return a;
            return new SensorSuite(a._radars.Concat(b._radars).Distinct().ToArray(), a._optics.Concat(b._optics).Distinct().ToArray(),
                Math.Max(a.FloorSurfaceNm, b.FloorSurfaceNm), Math.Max(a.FloorAirNm, b.FloorAirNm), Math.Max(a.BandSurfaceNm, b.BandSurfaceNm), Math.Max(a.BandAirNm, b.BandAirNm));
        }

        // How far it sees `target` as a contact of `kind` at all (Surface or Air; a submarine's are the flat SubsurfaceNm, never asked here):
        // its reach, the edge of the fog (Look.Edge).
        public double Range(ContactKind kind, in TargetSignature target) => Look(kind, target).Edge;

        // (Rework O1) What it makes of `target` seen as `kind`, the best of its sensors for each:
        // - Edge: how far it sees it at all, the fog's edge;
        // - Firm: how far it holds a firm contact on it: a radar FirmShare of its range (beyond, out to its range, a datum), eyes and a flat
        //   table's floor all their range (firm as before); a low flyer gives a ship's or a base's radar no datum (its Edge only its firm band,
        //   cut by the clutter as built), an aircraft's radar looks down on it as on any target (LookDownMultiplier, banded);
        // - Identify: how far it tells what it is: a radar within its firm band; eyes within half their range and no farther than the target's
        //   VisualIdentificationRange; a flat floor within half its range (Detection.IdentifyShare, as before).
        public SensorLook Look(ContactKind kind, in TargetSignature target)
        {
            bool air = kind == ContactKind.Air;
            double flat = air ? FloorAirNm : FloorSurfaceNm, band = air ? BandAirNm : BandSurfaceNm;
            double edge = Math.Max(flat, band), firm = Math.Max(flat, FirmShare * band), identify = Math.Max(Detection.IdentifyShare * flat, FirmShare * band);
            double height = target.Low ? LowAltitudeM : HighAltitudeM;
            foreach (Radar r in _radars)
            {
                double nm;
                bool datum = true;
                if (air)
                {
                    if (!r.Air || height < r.MinAltM || r.MaxAltM >= 0 && height > r.MaxAltM)
                        continue;
                    nm = r.Nm(target) * (target.Low ? r.LowFactor : 1);
                    datum = !target.Low || r.Airborne;
                }
                else
                {
                    if (!r.Surface)
                        continue;
                    nm = r.Nm(target) * r.SurfaceFactor;
                }
                edge = Math.Max(edge, datum ? nm : FirmShare * nm);
                firm = Math.Max(firm, FirmShare * nm);
                identify = Math.Max(identify, FirmShare * nm);
            }
            double sight = Math.Min(Math.Max(target.VidNm, 0), VisualCapNm);
            foreach (Optic o in _optics)
            {
                double nm = sight * o.RangeMultiplier * (!air || target.Low ? o.DownFactor : 1);
                edge = Math.Max(edge, nm);
                firm = Math.Max(firm, nm);
                identify = Math.Max(identify, Math.Min(Detection.IdentifyShare * nm, Math.Max(target.VidNm, 0)));
            }
            return new SensorLook(edge, firm, identify);
        }

        // The game's radar equation for `r` against `rcsM2`, capped at its MaxRange (nm): RadarCalculator.BaseMaxDetectionRangeMeter, then
        // GetRange's min with MaxRange. Its PeakPower 100 kW, Gain 0 dB and MaxRange 25 km when none (RadarRecord's defaults).
        public static double RadarNm(SensorFact r, double rcsM2, double minReturnKw = GameMinReturnKw) =>
            Math.Min((r.MaxRangeKm ?? 25) / KmPerNm, RadarFactor(r, minReturnKw > 0 ? minReturnKw : GameMinReturnKw) * Math.Pow(Math.Max(rcsM2, 0), 0.25));

        // R / rcs^(1/4), nm: (P x 1000 x G^2 x lambda^2 / (Pmin x 1000 x (4 pi)^3))^(1/4) / 1852.
        internal static double RadarFactor(SensorFact r, double minReturnKw)
        {
            double gain = Math.Pow(10, (r.GainDb ?? 0) / 10), lambda = WaveLengthM(r.Frequency);
            double meters = Math.Pow((r.PeakPowerKw ?? 100) * 1000 * gain * gain * lambda * lambda / (minReturnKw * 1000 * Math.Pow(4 * Math.PI, 3)), 0.25);
            return meters / 1852;
        }

        // A radar's factor against a low flyer over the sea: ClutterFloor without MTI (no SubClutterVisibility), rising linearly to
        // ClutterFloor + ClutterSpan at ClutterFullDb and above.
        public static double LowLevelFactor(double? subClutterDb) =>
            ClutterFloor + ClutterSpan * Clamp01((subClutterDb ?? 0) / ClutterFullDb);

        // The game's wavelength (m) of a Frequency band (Globals._waveLengthsForFrequencyBands; an unknown band its Undefined, 0.03 m).
        public static double WaveLengthM(string band) => (band ?? "").Trim().ToLowerInvariant() switch
        {
            "vhf-band" => 1.4989623,
            "uhf-band" => 0.46121916,
            "l-band" => 0.19986163,
            "s-band" => 0.099930815,
            "c-band" => 0.049965408,
            "x-band" => 0.033310276,
            "ku-band" => 0.019986162,
            "k-band" => 0.011991698,
            "ka-band" => 0.0085654985,
            _ => 0.029979244,
        };

        private static double Clamp01(double x) => x < 0 ? 0 : x > 1 ? 1 : x;

        private static bool Is(string a, string b) => string.Equals((a ?? "").Trim(), b, StringComparison.OrdinalIgnoreCase);
    }

    // (Rework O1) What a unit's sensors make of a target (SensorSuite.Look, SensorProfile.Look): seen out to Edge (the fog's
    // edge), firm (exact, identifiable) within Firm, identified within Identify; between Firm and Edge a datum (Detection.Datum).
    internal readonly struct SensorLook
    {
        public readonly double Edge, Firm, Identify;

        public SensorLook(double edge, double firm, double identify)
        {
            Edge = edge;
            Firm = firm;
            Identify = identify;
        }

        // A flat range (a base's, a submarine's, a unit's without data): firm all the way, identified within half of it, as before O1.
        public static SensorLook Flat(double nm) => new SensorLook(nm, nm, Detection.IdentifyShare * nm);

        public SensorLook Times(double factor) => new SensorLook(Edge * factor, Firm * factor, Identify * factor);
    }

    // (Rework O1) How a target looks to the sensors of SensorSuite: its radar cross-section (m², the biggest ship's of a group), its
    // VisualIdentificationRange (nm, the biggest of the group's) and whether it flies low (Detection.LowLevel).
    internal readonly struct TargetSignature
    {
        public readonly double RcsM2, VidNm;
        public readonly bool Low;
        // RcsM2^(1/4), what the radar equation takes (worked out once a target, not once a radar).
        public readonly double Rcs4;

        public TargetSignature(double rcsM2, double vidNm, bool low = false)
        {
            RcsM2 = Math.Max(rcsM2, 0);
            VidNm = vidNm;
            Low = low;
            Rcs4 = Math.Pow(RcsM2, 0.25);
        }

        // The size the fog layer draws a sensor's reach for (SensorProfile.SurfaceNm, AirNm), and what a target without data counts as:
        // a destroyer (sensors.ini SemiLarge, 1,000 m², "Destroyers / Small cruisers"; the game's 10 nm identification) and a fighter flying
        // high (SemiSmall, 10 m², "typical fighter sized aircraft"; 6 nm, an F-14's). A missile in flight (the enemy's stand-off salvos,
        // Detection.SeeSalvos): Small, 1 m² ("larger missiles such as SS-N-3 Shaddock"), high, 1 nm.
        public static readonly TargetSignature ReferenceShip = new TargetSignature(1000, 10);
        public static readonly TargetSignature ReferenceAircraft = new TargetSignature(10, 6);
        public static readonly TargetSignature Missile = new TargetSignature(1, 1);
        // (Rework O1: the selected unit's horizon ring) The air target a flight's ring is drawn for when it has no radar that sees
        // ships: a bomber-sized aircraft (sensors.ini Medium, 100 m²), high (Detection.HorizonNm; ships' and other flights' rings: ReferenceShip).
        public static readonly TargetSignature HorizonAir = new TargetSignature(100, 9);

        public static TargetSignature Reference(ContactKind kind) => kind == ContactKind.Air ? ReferenceAircraft : ReferenceShip;
    }
}
