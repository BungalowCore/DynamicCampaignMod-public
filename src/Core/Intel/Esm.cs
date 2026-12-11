using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O2: ESM hears a radar at 1.5x that radar's reach, only in the bands the ESM covers; ESM gives a datum cone along
    // the bearing, its half-width from the ESM's AngularResolution, no range; OTH-capable ESM multiplies its range by its OverHorizonMultiplier,
    // capped at 600 nm) The campaign map's ESM, for the player's side only (the AI keeps its flat tables until package P, Detection.Sensors):
    // - a listener's ears (EsmSuite, worked out once a class from its game ESM sets, Data/SightFacts.Esm; a group's the sum of its classes'):
    //   each full ESM / ELINT set (Type none; an aircraft's or a ship's RWR, Type RWR, is a warning receiver
    //   and no campaign-map ear, and a Targeting one, an anti-radiation missile's or a missile's fire-control ESM such as the RJZ-925G, is a
    //   weapon's seeker, left out as the game's ESM tracks it apart, ESMParameters._isTargeting), its bands (Frequencies: a list of bands, or
    //   All; none listed: deaf, as the game's loadFrequenciesForESM finds no band in it), its bearing's half-width and its
    //   OverHorizonMultiplier;
    // - an emitter's radars (EmitterSuite, once a class): its search radars (SensorSuite.IsSearch: what the game's search sweeps with; its
    //   fire-control radars are on only when it fires), each with its band (Frequency) and its radar equation's factor (SensorSuite.RadarFactor);
    // - an ESM set hears a radar of a band it covers out to HearFactor (1.5, the auto-resolve's factor) x that radar's reach against the
    //   listener: the game's radar equation for the listener's own size (its group's biggest RCS, Detection.SignatureOf), capped at the radar's
    //   MaxRange, whatever the radar's role or the listener's height (the simplest defensible reading of "that radar's reach as O1 computes it
    //   against the listener": the range at which the emitter would see the listener, the ESM hearing half as far again); an OTH-capable set
    //   (OverHorizonMultiplier written in its sensors.ini entry, above 1) that range times its multiplier; every range at most MaxNm (600 nm).
    //   The game's EsmRecord gives a set without the key an implicit 1.3, the factor its radar line-of-sight test stretches the
    //   horizon by (UnitSensorCache.UnitsHaveRadarlLOS); the campaign map has no horizon, so only a multiplier the data writes
    //   counts here, and the plain sets hear at 1.5x. Radio waves aren't cut by the weather (the radar equation already is the emitter's); the
    //   ears hear in every direction; land between a ship's ears and a ship emitting blocks them (Detection: the land check);
    // - the bearing's half-width is half the game's AngularResolution: the game's ESM matches a new reading to an old one within half the
    //   resolution each side (ESM.cs: `_angularResolutionDegrees * pi/180 / 2`), so AngularResolution is the whole bucket (an SLQ-32's 10:
    //   +/-5 deg; a Wine Glass's 4: +/-2). A set with none: the game's EsmRecord default, 1 deg (+/-0.5).
    // Precomputed once a class (cached on its SightFacts) and once a group's make-up (Detection), never read from a file in the sweep; the
    // bands normalised once (Band), so the sweep's Covers is an array look-up.
    internal sealed class EsmSuite
    {
        // The share of a radar's reach an ESM hears it out to, and the farthest any ESM hears (an OTH set's included).
        public const double HearFactor = 1.5, MaxNm = 600;
        // An ESM set with no AngularResolution: the game's EsmRecord default (1 deg).
        public const double DefaultResolutionDeg = 1;

        private sealed class Ear
        {
            public string Name;
            public double HalfAngleDeg, Oth;
            public bool All;
            public string[] Bands;

            // (`band` normalised already: EmitterSuite.Emitter.Band.)
            public bool Covers(string band) => All || Array.IndexOf(Bands, band) >= 0;
        }

        private readonly Ear[] _ears;

        private EsmSuite(Ear[] ears) => _ears = ears;

        public static readonly EsmSuite None = new EsmSuite(Array.Empty<Ear>());

        public bool Empty => _ears.Length == 0;

        // An ESM set the campaign map's ESM takes: a full ESM / ELINT set, not an RWR nor a weapon's Targeting one.
        public static bool Listens(SensorFact esm)
        {
            string type = (esm?.Type ?? "").Trim();
            return esm != null && !type.Equals("Targeting", StringComparison.OrdinalIgnoreCase) && !type.Equals("RWR", StringComparison.OrdinalIgnoreCase);
        }

        // A class's ears, worked out once and kept on its facts (None: no facts, or no ESM set it takes).
        public static EsmSuite Of(SightFacts facts)
        {
            if (facts == null)
                return None;
            if (facts.Ears is EsmSuite cached)
                return cached;
            Ear[] ears = facts.Esm.Where(Listens).Select(e =>
            {
                string[] bands = (e.Frequencies ?? "").Split(',').Select(Band).Where(b => b.Length > 0).ToArray();
                return new Ear
                {
                    Name = e.Name ?? "",
                    HalfAngleDeg = HalfAngle(e),
                    Oth = e.OverHorizon is double m && m > 1 ? m : 1,
                    All = bands.Contains("all"),
                    Bands = bands,
                };
            }).Where(ear => ear.All || ear.Bands.Length > 0).ToArray();
            var suite = ears.Length == 0 ? None : new EsmSuite(ears);
            facts.Ears = suite;
            return suite;
        }

        // A group's: every set of both, each set (by its sensors.ini name) once: two classes carrying an SLQ-32 hear as one.
        public static EsmSuite Merge(EsmSuite a, EsmSuite b)
        {
            if (a == null || a.Empty || ReferenceEquals(a, b))
                return b ?? None;
            if (b == null || b.Empty)
                return a;
            return new EsmSuite(a._ears.Concat(b._ears).GroupBy(e => e.Name).Select(g => g.First()).ToArray());
        }

        // (The land check, Detection.Listen) Whether any of its sets could hear anything at `distanceNm` at all: within MaxNm.
        public static bool InReach(double distanceNm) => distanceNm <= MaxNm;

        // The bearing's half-width of an ESM set (degrees): half its AngularResolution (see above).
        public static double HalfAngle(SensorFact esm) => (esm?.AngularResolutionDeg is double r && r > 0 ? r : DefaultResolutionDeg) / 2;

        // How far an ESM set of `oth` hears a radar whose reach against the listener is `reachNm`: HearFactor x it, x the set's
        // OverHorizonMultiplier when above 1, at most MaxNm.
        public static double HearNm(double reachNm, double oth = 1) => Math.Min(MaxNm, HearFactor * Math.Max(0, reachNm) * (oth > 1 ? oth : 1));

        // Whether these ears hear `emitters` at `distanceNm`, the listener's size `listenerRcs4` (its RCS to the 1/4); with what: the
        // ESM set that gives the narrowest cone (the least area, half-width x range², of the sets that hear it), its half-width and its range
        // on the radars it covers (the cone's outer edge). Nothing heard: Heard false.
        public EsmHearing Hear(EmitterSuite emitters, double listenerRcs4, double distanceNm)
        {
            var best = new EsmHearing();
            if (emitters == null || emitters.Empty || Empty)
                return best;
            double area = double.MaxValue;
            foreach (Ear ear in _ears)
            {
                double range = 0;
                foreach (EmitterSuite.Emitter radar in emitters.Radars)
                    if (ear.Covers(radar.Band))
                        range = Math.Max(range, HearNm(radar.ReachNm(listenerRcs4), ear.Oth));
                if (range <= 0 || distanceNm > range)
                    continue;
                double a = ear.HalfAngleDeg * range * range;
                if (a < area)
                {
                    area = a;
                    best = new EsmHearing(true, ear.HalfAngleDeg, range);
                }
            }
            return best;
        }

        // "S-band", "UHF-Band" as one key ("s-band", "uhf-band"); "All" as "all".
        internal static string Band(string band) => (band ?? "").Trim().ToLowerInvariant();
    }

    // (Rework O2) What an ESM made of an emitter (EsmSuite.Hear): heard or not, the cone's half-width (deg) and its outer edge (nm).
    internal readonly struct EsmHearing
    {
        public readonly bool Heard;
        public readonly double HalfAngleDeg, OuterNm;

        public EsmHearing(bool heard, double halfAngleDeg, double outerNm)
        {
            Heard = heard;
            HalfAngleDeg = halfAngleDeg;
            OuterNm = outerNm;
        }

        // The cone's size, to weigh it against a radar's datum wedge (Detection: the narrower, the more informative, is drawn).
        public double Area => HalfAngleDeg * OuterNm * OuterNm;
    }

    // (Rework O2) A unit's search radars as an ESM hears them (see EsmSuite): each its band and its radar equation's factor and cap, worked out
    // once a class (cached on its SightFacts) and summed for a group (Detection). A class without search radars (a submarine, a merchant
    // without data) emits nothing.
    internal sealed class EmitterSuite
    {
        internal sealed class Emitter
        {
            public double K, CapNm;
            public string Band;

            // Its reach against a target of rcs^(1/4) `rcs4` (nm): the radar equation capped at MaxRange (SensorSuite.RadarNm).
            public double ReachNm(double rcs4) => Math.Min(CapNm, K * rcs4);
        }

        internal readonly Emitter[] Radars;

        private EmitterSuite(Emitter[] radars) => Radars = radars;

        public static readonly EmitterSuite None = new EmitterSuite(Array.Empty<Emitter>());

        public bool Empty => Radars.Length == 0;

        public static EmitterSuite Of(SightFacts facts)
        {
            if (facts == null)
                return None;
            if (facts.Emitters is EmitterSuite cached)
                return cached;
            double minReturn = facts.MinReturnKw > 0 ? facts.MinReturnKw : SensorSuite.GameMinReturnKw;
            Emitter[] radars = facts.Radars.Where(SensorSuite.IsSearch).Select(r => new Emitter
            {
                K = SensorSuite.RadarFactor(r, minReturn),
                CapNm = (r.MaxRangeKm ?? 25) / SensorSuite.KmPerNm,
                Band = EsmSuite.Band(r.Frequency),
            }).ToArray();
            var suite = radars.Length == 0 ? None : new EmitterSuite(radars);
            facts.Emitters = suite;
            return suite;
        }

        public static EmitterSuite Merge(EmitterSuite a, EmitterSuite b)
        {
            if (a == null || a.Empty || ReferenceEquals(a, b))
                return b ?? None;
            if (b == null || b.Empty)
                return a;
            return new EmitterSuite(a.Radars.Concat(b.Radars).Distinct().ToArray());
        }
    }
}
