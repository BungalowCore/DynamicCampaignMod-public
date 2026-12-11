using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // (0.26, auto-resolve step 7b: countermeasures from the game data) How the game's own figures for
    // jammers, chaff, CIWS and the missiles' counter-countermeasures combine, as the game combines them (game 0.8.6), for the
    // auto-resolve's missile defence (Sim/WeaponExchange.Countermeasures.cs) and the ratings (Ratings.Penetration, its chaff and ECM terms):
    // - a jammer (sensors.ini JamChance of a Defensive or Universal ECM) works on a radar seeker (2 semi-active, 3 active) and a radio-command
    //   missile (0 with MidCourseCorrection 1): JamChance x HomeOnJamShare for a home-on-jam missile (the game's scorer,
    //   PointValueWeaponScorer: jam x HomeOnJamJamMult, then less the AntiJammerBonus), less its AntiJammerBonus, at least JamFloor 0.01
    //   (ECM.tryToJamAttackingWeapon; none at an AntiJammerBonus of 1 or more); IR, anti-radiation, laser and TV seekers ignore it;
    // - chaff (a round's [ECM] SpoofChance) decoys a radar seeker, and an IR one (a ship's chaff too: ShipChaffVsIr; an aircraft's, flares),
    //   its chance less the missile's AntiCountermeasuresBonus, at least 0.01 (SeekerBase.CheckCountermeasureLock);
    // - a CIWS stops a missile by its MissileInterceptChance (the game calibrates its ballistic CIWS on it against a reference missile:
    //   CiwsBallistics, 280 m/s, 700 kg, no evasion) less the game's scorer's speed term from that reference and the missile's
    //   MissileEvasiveness, in points (PointValueWeaponScorer.CiwsRollChance);
    // - a SAM's chance against a missile times the game's speed term (SpeedFactor), its altitude term (AltitudeFactor), 1 - its
    //   MissileDefenceBonus and 1 - its own jammer's chance (Utils.GetInterceptionChance, the one the game calls: CalculateInterceptionChance);
    // - the missile's speed is its TerminalVelocity (WeaponSpec.DefenceKnots), its height its terminal one, as the game's scorer takes them
    //   (ReferenceTargets.ProfileForMissile);
    // - an escort's offensive jamming cuts a radar's detection range to the game's burn-through range (BurnThroughNm, ECM.JamUnit).
    internal static class Countermeasures
    {
        public const double HomeOnJamShare = 0.65;
        // The game's floor on a jam or spoof chance once one is tried (ECM.tryToJamAttackingWeapon, SeekerBase.CheckCountermeasureLock).
        public const double JamFloor = 0.01;
        // The game's scorer's CIWS speed term (PointValueTuning.CiwsSpeedMult, CiwsSmallSizeMult, CiwsSmallTargetMassKg) and the reference
        // the MissileInterceptChance is calibrated on (CiwsBallistics.RefMissileSpeedMs 280 m/s = 544 kn, RefMissileMassKg 700: small).
        public const double CiwsSpeedPoints = 0.7, CiwsSmallSize = 1.2, CiwsSmallKg = 1000, CiwsRefKnots = 544;
        // A CIWS that engages stops at least this (the game's jam and spoof floor, 0.01).
        public const double CiwsFloor = 0.01;
        // A jammer whose file gives no JamChance: the game's EcmRecord default.
        public const double UnknownJam = 0.15;
        // (As the game does) A ship's chaff decoys IR seekers too: the game's ship chaff has an IR signature
        // (IRSignature VeryLarge) and its IR seekers take chaff for a target (SeekerBase.isInRange).
        public const bool ShipChaffVsIr = true;

        // (MaxAttackVelocity is not a limit) The game's speed term on a SAM's chance, exactly
        // (Utils.GetInterceptionChance, its speed bonus on, DM's default): L its MaxAttackVelocity (670 kn without one); from L/2 (670 without
        // one) the cost (min(v, L) - L/2) / 2L, plus (v - L) / L above L, x 0.5 x its InterceptSpeedPenaltyMultiplier, at most 0.5; the chance
        // times 1 - 2 x the cost. A target above L is still engaged (the game only flags it "target too fast"). RIM-66B (1,600 kn, 1.4)
        // against an AS-4 (terminal 1,550 kn) x0.67, an SS-N-22 (1,555) x0.67, an SS-N-12 (1,300) x0.78, a Harpoon x1; SA-N-6 (2,300, 0.75)
        // against 2,400 kn x0.78.
        public static double SpeedFactor(WeaponSpec sam, double knots)
        {
            bool limited = sam.MaxAttackKnots > 0;
            double limit = limited ? sam.MaxAttackKnots : 670, from = limited ? sam.MaxAttackKnots / 2 : 670;
            if (knots <= from)
                return 1;
            double cost = (Math.Min(knots, limited ? sam.MaxAttackKnots : knots) - limit / 2) / (limit * 2);
            if (limited && knots > limit)
                cost += (knots - limit) / limit;
            cost = Math.Min(0.5, 0.5 * sam.SpeedPenalty * cost);
            return 1 - 2 * cost;
        }

        // (As the game does) A radar's detection range (nm) against a target of `rcsM2` covered by `jammers` (offensive or
        // universal ECM, one entry a jammer aboard each escort, standing `standOffNm` from the radar), as the game's ECM.JamUnit (and
        // CombinedJamUnit for several) works it out: the jammers that cover the radar's Frequency band (their Frequencies, "All" for all) put
        // J = sum of PeakPower (W) x 10^(Gain/10) x clamp01(JamEffectiveness - the radar's JamResistance) into it, and it burns through at
        // (ratio x radar PeakPower (W) x 10^(radar Gain/10) x rcs x d^2 / (J x 4 pi))^(1/4) m, d the jammer's distance (m), ratio the game's
        // JamToSignalBurnThroughRatio (30). PositiveInfinity when no jammer covers its band. The game's defaults: a radar's PeakPower 100 kW,
        // an ECM's 1 kW, Gain 0 dB, JamEffectiveness 1, JamResistance 0. An SPS-48 (2,400 kW, 41 dB) against an A-6E (50 m²) under an EA-6B's
        // three ALQ-99 (11 kW, 5 dB) 40 nm off: 11 nm.
        public static double BurnThroughNm(SensorFact radar, IEnumerable<SensorFact> jammers, double rcsM2, double standOffNm, double ratio)
        {
            string band = (radar?.Frequency ?? "").Trim();
            double resistance = radar?.JamResistance ?? 0, power = 0;
            foreach (SensorFact j in jammers ?? Enumerable.Empty<SensorFact>())
            {
                string[] bands = (j.Frequencies ?? "").Split(',').Select(b => b.Trim()).Where(b => b.Length > 0).ToArray();
                bool covers = bands.Length > 0 && (bands[0].Equals("All", StringComparison.OrdinalIgnoreCase)
                                                   || band.Length > 0 && bands.Any(b => b.Equals(band, StringComparison.OrdinalIgnoreCase)));
                if (covers)
                    power += (j.PeakPowerKw ?? 1) * 1000 * Math.Pow(10, (j.GainDb ?? 0) / 10) * Clamp01((j.JamEffectiveness ?? 1) - resistance);
            }
            if (power <= 0 || radar == null)
                return double.PositiveInfinity;
            double d = standOffNm * 1852;
            double meters = Math.Pow(ratio * (radar.PeakPowerKw ?? 100) * 1000 * Math.Pow(10, (radar.GainDb ?? 0) / 10) * Math.Max(rcsM2, 1e-6) * d * d / (power * 4 * Math.PI), 0.25);
            return meters / 1852;
        }

        private static double Clamp01(double x) => x < 0 ? 0 : x > 1 ? 1 : x;

        public static bool Jammable(WeaponSpec missile) =>
            missile.GuidanceType == 2 || missile.GuidanceType == 3 || missile.GuidanceType == 0 && missile.MidCourse == 1;

        public static bool Decoyable(WeaponSpec missile, bool flares) =>
            missile.GuidanceType == 2 || missile.GuidanceType == 3 || flares && missile.GuidanceType == 1;

        // The chance a jammer of JamChance `jam` sends it off: jam (x HomeOnJamShare for a home-on-jam missile) less its AntiJammerBonus, at
        // least JamFloor; 0 without a jammer, for a seeker no jammer works on, or an AntiJammerBonus of 1 or more.
        public static double JamChance(WeaponSpec missile, double jam) =>
            jam <= 0 || !Jammable(missile) || missile.AntiJam >= 0.999 ? 0
            : Math.Min(1, Math.Max(JamFloor, jam * (missile.HomeOnJam ? HomeOnJamShare : 1) - missile.AntiJam));

        // The chance chaff of SpoofChance `spoof` decoys it (`flares`: the rounds decoy IR seekers too): spoof less its AntiCountermeasures-
        // Bonus, at least JamFloor; 0 without chaff, for a seeker chaff doesn't decoy, or a bonus of 1 or more.
        public static double SpoofChance(WeaponSpec missile, double spoof, bool flares) =>
            spoof <= 0 || !Decoyable(missile, flares) || missile.AntiChaff >= 0.999 ? 0 : Math.Min(1, Math.Max(JamFloor, spoof - missile.AntiChaff));

        // One CIWS mount's chance to stop it (a big, slow SS-N-2 a little easier than the reference, an SS-N-22 at 1,555 kn 8 points harder
        // and 45 more for its evasion); CiwsFloor at least, 0 for a mount that engages no missile (MissileInterceptChance 0 or below).
        public static double CiwsChance(double interceptPct, WeaponSpec missile)
        {
            if (interceptPct <= 0)
                return 0;
            double knots = missile.DefenceKnots > 0 ? missile.DefenceKnots : CiwsRefKnots;
            bool small = missile.WeightKg > 0 && missile.WeightKg < CiwsSmallKg;
            double speed = CiwsSpeedPoints * (Math.Sqrt(knots) * (small ? CiwsSmallSize : 1) - Math.Sqrt(CiwsRefKnots) * CiwsSmallSize);
            return Math.Max(CiwsFloor, Math.Min(1, (interceptPct - speed - missile.Evasion) / 100));
        }

        // The game's altitude term on a SAM's chance, exactly as Utils.GetInterceptionChance (the function the game's CalculateInterceptionChance
        // calls; the graded 0.12-below-31-ft table is GetInterceptionChanceClassic's, which nothing calls in 0.8.6): a target below the SAM's
        // MinAttackAltitude by the share f of it is still engaged, at a cost of its InterceptOutOfAltitudePenalty (the ammunition's, else
        // damage.ini's 0.5) x min(sqrt(f) x 0.8 + 0.2, 1); above its MaxAttackAltitude by f2 = min(10 x excess / max, 1) at penalty x
        // sqrt(f2); inside the envelope, below min(3 x min, min + 200 ft), a fifth of the penalty at most, falling to none there; the chance
        // times 1 - 2 x the cost. 1 for a SAM without either limit or a missile of no height read. RIM-66B (50 ft, 0.45): a Harpoon A at
        // 50 ft x0.82, a C at 15 ft x0.22, a D at 7 ft x0.15.
        public static double AltitudeFactor(WeaponSpec sam, double altitudeFt) => AltitudeFactor(sam.MinAttackFt, sam.AltitudePenalty, altitudeFt, sam.MaxAttackFt);

        public static double AltitudeFactor(double minFt, double penalty, double altitudeFt, double maxFt = 0)
        {
            if (penalty <= 0 || altitudeFt <= 0)
                return 1;
            double cost = 0;
            if (minFt > 0 && altitudeFt < minFt)
                cost = penalty * Math.Min(Math.Sqrt(Math.Min((minFt - altitudeFt) / minFt, 1)) * 0.8 + 0.2, 1);
            else if (maxFt > 0 && altitudeFt > maxFt)
                cost = penalty * Math.Sqrt(Math.Min((altitudeFt - maxFt) * 10 / maxFt, 1));
            else if (minFt > 0)
            {
                double top = Math.Min(minFt * 3, minFt + 200);
                cost = altitudeFt < top ? (top - altitudeFt) / (top - minFt) * 0.2 * penalty : 0;
            }
            return Math.Max(0, 1 - 2 * cost);
        }

        // A SAM's factor against a missile: its altitude factor times 1 - the missile's MissileDefenceBonus, (times 1 -
        // the missile's own jammer's chance against the SAM (SelfJam as a jammer of the SAM's seeker: JamChance, the SAM's AntiJammerBonus
        // and home-on-jam counted, as the game's ECM jams any weapon attacking its host)).
        public static double SamFactor(WeaponSpec sam, WeaponSpec missile) =>
            AltitudeFactor(sam, missile.AltitudeFt) * (1 - Math.Max(-1, Math.Min(1, missile.SamDefence))) * (1 - JamChance(sam, missile.SelfJam));

        // The best JamChance of the jammers among `sensors` that jam an attacking weapon (Type Defensive or Universal), UnknownJam for one
        // that gives none; 0 without any.
        public static double DefensiveJam(IEnumerable<SensorFact> sensors) =>
            (sensors ?? Enumerable.Empty<SensorFact>()).Where(s => string.Equals(s.Kind, "ECM", StringComparison.OrdinalIgnoreCase)
                                                                   && (string.Equals(s.Type, "Defensive", StringComparison.OrdinalIgnoreCase)
                                                                       || string.Equals(s.Type, "Universal", StringComparison.OrdinalIgnoreCase)))
                .Select(s => s.JamChance ?? UnknownJam).DefaultIfEmpty(0).Max();

        // --- The ratings' attack side ---------------------------------------------------------------------------------------------

        // (0.26, step 7b, rule 5: "the missile's ACM/AJ/evasiveness/altitude on the attack side") A reference ship's defence a missile is
        // rated against: an area SAM of the period (the RIM-66B's MinAttackAltitude 50 ft and penalty 0.45) at the exchange's SamVsMissilePk
        // 0.3, twice; a Phalanx (40, its speed term left out: Ratings.Ssm counts speed); a jammer of 0.35 (SLQ-17, Start); chaff of 0.4.
        public const double RefSamPk = 0.3, RefSamMinFt = 50, RefSamPenalty = 0.45, RefCiwsPct = 40, RefJam = 0.35, RefChaff = 0.4;
        public const int RefSamShots = 2;
        // The game's scorer's weight of a missile's survivability (PointValueTuning.AsmSurvivabilityEmphasis).
        public const double PenetrationEmphasis = 0.7;

        // The share of anti-ship missiles that get through the reference defence (before speed).
        // (Its own jammer against the reference SAM (semi-active, AntiJammerBonus 0.15, as the RIM-66B), and
        // the reference chaff against an IR seeker too (ShipChaffVsIr).)
        public static double Survival(WeaponSpec w)
        {
            double sam = RefSamPk * AltitudeFactor(RefSamMinFt, RefSamPenalty, w.AltitudeFt) * (1 - Math.Max(-1, Math.Min(1, w.SamDefence)))
                         * (1 - JamChance(RefSam, w.SelfJam));
            double ciws = Math.Max(CiwsFloor, Math.Min(1, (RefCiwsPct - w.Evasion) / 100));
            return Math.Pow(1 - sam, RefSamShots) * (1 - ciws) * (1 - JamChance(w, RefJam)) * (1 - SpoofChance(w, RefChaff, ShipChaffVsIr));
        }

        private static readonly WeaponSpec RefSam = new WeaponSpec { GuidanceType = 2, AntiJam = 0.15, AntiChaff = 0.2 };

        // The Harpoon A's (RGM-84A: active radar, home-on-jam, ACM 0.2, AJ 0.15, 50 ft): what a missile's survival is measured against.
        public static readonly double ReferenceSurvival = Survival(new WeaponSpec
        {
            GuidanceType = 3, AntiChaff = 0.2, AntiJam = 0.15, HomeOnJam = true, AltitudeFt = 50,
        });

        // A missile's penetration on the ratings' attack side: (its survival / the Harpoon A's)^PenetrationEmphasis; 1 for a spec with no
        // countermeasure figures read (a hand-made one: AltitudeFt 0). Harpoon A 1, C 1.54, D 1.90, AS-4 0.77.
        public static double Penetration(WeaponSpec w) =>
            w.AltitudeFt <= 0 ? 1 : Math.Pow(Survival(w) / ReferenceSurvival, PenetrationEmphasis);
    }
}
