using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve step 7b: countermeasures from the game data) The flat CiwsPk 0.45, EcmPk 0.2 and the fast-missile cut give way to each system's own figures,
    // combined as the game combines them (Data/Countermeasures has the formulas and where in the game's code each comes from):
    // 1. Each CIWS by its own MissileInterceptChance (weapons.ini: Phalanx Mk 15 40, Block 1 50, AK-630 20, AK-230 10; the 25 mm 2M-3's -1
    //    and the machine guns' 0 or -1 engage no missile, as the game's AI skips them), less the game's speed term (at the missile's terminal
    //    speed) and the missile's evasiveness, the best MaxCiwsMounts mounts (as before: two); against an aircraft over its ship by its
    //    AircraftInterceptChance (CiwsVsAircraft). A ship's jammer by its own JamChance (Defensive or Universal); chaff a soft kill of its own,
    //    its SpoofChance, with rounds used up: one a missile that reaches it, from its launchers' load (a Spruance's 70, a ship with a single
    //    VesselChaff round 1): a ship can run out within a battle, and comes into the next full, as a played battle gives it (the campaign
    //    keeps no stock of countermeasures); so does the rest of a battle left early (BattleExit: Resolve and InFlight read the ships' chaff
    //    full again, what they fired before the leave not counted).
    // 2. Seekers: a jammer works on radar seekers and radio-command missiles, chaff on radar and IR seekers (a ship's too, the game's rule:
    //    Countermeasures.ShipChaffVsIr); anti-radiation, laser and TV seekers ignore both, IR ones jamming. A home-on-jam missile is drawn by
    //    the jamming (Countermeasures.JamChance).
    // 3. Aircraft: their own jammers (built-in DECM, an ALQ-119 or Siren pod in the loadout) and their dispensers' rounds (flares against
    //    IR seekers, chaff against radar ones) make SAMs and air-to-air missiles at them miss more: the chance times (1 - jam) x (1 - spoof)
    //    (the game's Missile.CalculateHitChance), a round used on each missile fired at it that the round can decoy (Through, once a missile,
    //    whether it would have hit or not). Escort jammers (the EW role with an offensive jammer: EA-6B, Tu-16P) roll nothing: in the fight,
    //    or a carrier wing's standing off, they cut each enemy radar's detection range against the aircraft they cover to the game's
    //    burn-through range (Countermeasures.BurnThroughNm, Sight.Reaches), so the strike is found, and its SAMs fire, later.
    // 4. The missile's side: AntiCountermeasuresBonus off the spoof chance, AntiJammerBonus off the jam chance, MissileEvasiveness off a
    //    CIWS's, and on a SAM's the game's speed term (Countermeasures.SpeedFactor at its terminal speed; a target above the SAM's
    //    MaxAttackVelocity still engaged, at a bigger cost), its MissileDefenceBonus, its height (the altitude term, below the SAM's floor a
    //    penalty, no ban) and its own jammer (Countermeasures.SamFactor).
    // Not modelled: the pop-up, any SAM "window" beyond the altitude term, seeker gain; nor the jammers' and
    // seekers' frequency bands against missiles (the burn-through takes them into account).
    // A hand-rated ship (a test's catalogue, Facts null), and any unit Defences hasn't set, keeps the flat figures as before (Unit.Legacy:
    // no CiwsPct).
    internal static partial class WeaponExchange
    {
        // At most this many CIWS mounts at one missile (as before 0.26: two).
        public const int MaxCiwsMounts = 2;
        // A SAM's chance against a missile after its altitude and defence factors, at least the game's InterceptChanceFloor (0.05) times the
        // battle's VsMissileShare.
        public const double MissileSamFloor = 0.05 * VsMissileShare;

        // (Answer 7) The chance a ship's CIWS downs an aircraft over it: its best MaxCiwsMounts mounts, each its AircraftInterceptChance (the
        // game's calibration anchor against a reference aircraft: Phalanx 75, AK-630 70, AK-230 45, 25 mm 7), at `share` (an escort's); a
        // hand-rated ship's the flat CiwsVsAircraftPk as before.
        internal static double CiwsVsAircraft(Unit ship, double share)
        {
            if (ship.CiwsAirPct == null)
                return ship.Ciws > 0 ? (1 - Math.Pow(1 - CiwsVsAircraftPk, Math.Min(MaxCiwsMounts, ship.Ciws))) * share : 0;
            double through = 1;
            foreach (double pct in ship.CiwsAirPct.Take(MaxCiwsMounts))
                through *= 1 - Math.Min(1, pct / 100);
            return (1 - through) * share;
        }

        // A missile fast for the flat cuts (guns, a hand-made SAM, a hand-rated ship's CIWS, the doctrine's ripple at fast missiles): above
        // FastKnots at the speed the defence meets it at (its terminal speed: WeaponSpec.DefenceKnots).
        internal static bool Fast(WeaponSpec missile) => missile.DefenceKnots > FastKnots;

        // A SAM's chance against a missile for its speed: the game's speed term at its terminal speed
        // (Countermeasures.SpeedFactor: above the SAM's MaxAttackVelocity a bigger cost, never a ban); the flat FastMissileFactor for a SAM
        // whose figures weren't read (a hand-made spec: SpeedPenalty 0), as before.
        internal static double SamSpeed(WeaponSpec sam, WeaponSpec missile) =>
            sam.SpeedPenalty > 0 ? Countermeasures.SpeedFactor(sam, missile.DefenceKnots) : Fast(missile) ? FastMissileFactor : 1;

        // The chance a ship's CIWS stops a missile: its best MaxCiwsMounts mounts, each its Countermeasures.CiwsChance; a hand-rated ship's
        // (Legacy) the flat CiwsPk on two mounts at most, cut for a fast missile, as before.
        // (CiwsStop, Through, Defences and Escorts internal for the tests: AutoResolveStep7bTests.)
        internal static double CiwsStop(Unit ship, WeaponSpec missile, double fast) => CiwsStop(ship, missile, fast, null);

        // ((Units 0.9.2) The missiles one close-in mount engages, at most, of those reaching its ship in
        // one half-hour band (and of those still in flight when a played battle is left): one mount cannot engage every missile of a big
        // salvo arriving together, and with game 0.9.2's higher close-in chances one mount meeting them all at its full chance stopped far
        // too many. Each missile that gets past the SAMs meets the ship's best MaxCiwsMounts mounts with an engagement to spare and spends
        // one of each it meets (a missile stopped earlier spends none); with none left it meets no close-in gun. The same for both sides;
        // the band's seeded order of the missiles decides which come first. (Measured at 2, 3 and 4. What 4 gives that 3 doesn't: at 3 the
        // two DecisiveBattleTests video-loop tests fail (the first battle is no longer fought past 3 h); L5's "Iowa sunk" was in range at
        // 3 and 4 alike.)
        public const int CiwsEngagementsPerMount = 4;

        // ((Units 0.9.2) `engaged`: what each of the ship's mounts has engaged this band (by mount, in CiwsPct's order; a hand-rated
        // ship's Ciws mounts alike), counted here: the best MaxCiwsMounts of those with an engagement to spare meet the missile, each one
        // engagement more. A rated mount (CiwsPct) with no chance at the missile (chance 0) spends nothing on it; a hand-rated ship's
        // mounts (the legacy path below, the flat CiwsPk x `fast`) spend an engagement on every missile they meet, whatever the chance.
        // Null: no limit, as before (the tests' figures).)
        internal static double CiwsStop(Unit ship, WeaponSpec missile, double fast, Dictionary<Unit, int[]> engaged)
        {
            int mounts = ship.CiwsPct?.Count ?? Math.Max(0, ship.Ciws);
            int[] used = null;
            if (engaged != null && mounts > 0 && !engaged.TryGetValue(ship, out used))
                engaged[ship] = used = new int[mounts];
            IEnumerable<int> free = Enumerable.Range(0, mounts).Where(i => used == null || used[i] < CiwsEngagementsPerMount);
            if (ship.CiwsPct == null)
            {
                List<int> legacy = free.Take(MaxCiwsMounts).ToList();
                foreach (int i in legacy)
                    if (used != null)
                        used[i]++;
                return legacy.Count > 0 ? 1 - Math.Pow(1 - CiwsPk * fast, legacy.Count) : 0;
            }
            double through = 1;
            foreach (int i in free.OrderByDescending(i => Countermeasures.CiwsChance(ship.CiwsPct[i], missile)).ThenBy(i => i).Take(MaxCiwsMounts).ToList())
            {
                double chance = Countermeasures.CiwsChance(ship.CiwsPct[i], missile);
                // (A mount that can't engage this missile (chance 0: the 25 mm's -1, a machine gun) spends nothing on it.)
                if (used != null && chance > 0)
                    used[i]++;
                through *= 1 - chance;
            }
            return 1 - through;
        }

        // A SAM's chance against a missile, its altitude term, MissileDefenceBonus and own jammer applied (Countermeasures.SamFactor; at least
        // MissileSamFloor when they cut it). RIM-66B against a Harpoon A x0.82, a D (7 ft, bonus 0.05) x0.14.
        public static double VsMissile(double chance, WeaponSpec sam, WeaponSpec missile)
        {
            double factor = Countermeasures.SamFactor(sam, missile);
            return factor < 1 ? Math.Max(MissileSamFloor, chance * factor) : chance * factor;
        }

        // The share of a SAM's or air-to-air missile's chance left against an aircraft's countermeasures: (1 - jam) x (1 - spoof), its own
        // jammer's (an escort's cuts detection instead), its dispenser's round used on a missile the round can decoy. 1 for anything but an
        // aircraft.
        internal static double Through(WeaponSpec missile, Unit aircraft)
        {
            if (aircraft == null || aircraft.Kind != Kind.Aircraft)
                return 1;
            double jam = Countermeasures.JamChance(missile, aircraft.Jam);
            double spoof = 0;
            if (aircraft.ChaffLeft > 0 && Countermeasures.Decoyable(missile, true))
            {
                aircraft.ChaffLeft--;
                aircraft.DecoysUsed++;
                spoof = Countermeasures.SpoofChance(missile, aircraft.ChaffSpoof, true);
            }
            // ((10d D) What it took off, for the miss's cause: CounteredBy.)
            aircraft.LastJam = jam;
            aircraft.LastSpoof = spoof;
            aircraft.LastFlares = missile.GuidanceType == 1;
            return (1 - jam) * (1 - spoof);
        }

        // ((0.26, auto-resolve 10d D: the EW section; display only, no roll of its own) Why a missile at an aircraft missed, from the roll it
        // missed with (`roll`) and its chance (`chance`, its last Through in it): it would have hit without the aircraft's countermeasures
        // (roll below chance / ((1 - jam)(1 - spoof))): its dispenser decoyed it if the roll was still below chance / (1 - spoof) (the chance
        // after the jammer alone), flares an IR seeker's (ExchangeLog.FlaresKey), chaff a radar one's (ChaffKey); else its jammer did (JamKey).
        // Null: a hit, a plain miss, or not an aircraft.
        internal static string CounteredBy(Unit target, double roll, double chance)
        {
            if (target == null || target.Kind != Kind.Aircraft || roll < chance || target.LastJam <= 0 && target.LastSpoof <= 0)
                return null;
            string decoy = target.LastFlares ? ExchangeLog.FlaresKey : ExchangeLog.ChaffKey;
            double through = (1 - target.LastJam) * (1 - target.LastSpoof);
            if (through <= 1e-9)
                return target.LastSpoof > 0 ? decoy : ExchangeLog.JamKey;
            if (roll >= chance / through)
                return null;
            return target.LastSpoof < 1 && roll < chance / (1 - target.LastSpoof) ? decoy : ExchangeLog.JamKey;
        }

        // An escort jammer: an aircraft of the EW role with an offensive jammer (as the battle AI's stand-off jammers: AircraftSpec.Jammer,
        // never a helicopter); its best Offensive or Universal JamChance (ALQ-99 0.45, Buket 0.25; Countermeasures.UnknownJam for one whose file
        // gives none), for the fallback against a radar of no figures (Sight.Reaches); 0 for any other.
        public static double EscortJamOf(AircraftSpec aircraft) => OffensiveJammers(aircraft).Select(s => s.JamChance ?? Countermeasures.UnknownJam).DefaultIfEmpty(0).Max();

        // An escort jammer's offensive and universal jammers (an EA-6B's three ALQ-99), none for any other aircraft.
        public static List<SensorFact> OffensiveJammers(AircraftSpec aircraft)
        {
            if (aircraft == null || aircraft.Helicopter || !aircraft.Jammer || !aircraft.Roles.Any(r => r.Equals("EW", StringComparison.OrdinalIgnoreCase)))
                return new List<SensorFact>();
            return aircraft.Sensors.Where(s => string.Equals(s.Kind, "ECM", StringComparison.OrdinalIgnoreCase)
                                               && (string.Equals(s.Type, "Offensive", StringComparison.OrdinalIgnoreCase) || string.Equals(s.Type, "Universal", StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        // A unit's air-search radars for the burn-through: a ship's (Facts.Sensors, Kind Radar, a Role with Air), an aircraft's radars; null
        // when none was read (a hand-rated spec, a unit ashore): Sight.Reaches then falls back to 1 - EscortJam.
        private static List<SensorFact> AirRadarsOf(IEnumerable<SensorFact> sensors, bool any)
        {
            List<SensorFact> radars = (sensors ?? Enumerable.Empty<SensorFact>())
                .Where(s => string.Equals(s.Kind, "Radar", StringComparison.OrdinalIgnoreCase) && (any || (s.Role ?? "").IndexOf("Air", StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            return radars.Count > 0 ? radars : null;
        }

        // Every unit's countermeasures, from its spec (Unit.CiwsPct ...): a ship's CIWS mounts in its loadout (Data/Ratings.SystemsOf), its
        // best defensive jammer (Countermeasures.DefensiveJam), its chaff (ShipSpec.ChaffRounds, ChaffSpoof) and its air radars; a hand-rated
        // ship left Legacy (no CiwsPct). An aircraft's own jammer and dispenser and its loadout's pods' (WeaponSpec.Jam, ChaffRounds), its RCS
        // and radars, an escort's jammers (OwnJammers, Escorting), and a carrier wing's cover by its group's EW jammers: its doctrine's
        // JammersPerStrike of them at most (as many as aboard), standing its JamStandOffNm off (WingJammers, WingStandOffNm, WingEscort). A spec
        // the catalogue can't give: none.
        internal static void Defences(List<Unit> all, IUnitCatalog catalog, Func<string, WeaponSpec> spec)
        {
            var wingCover = new Dictionary<BattleUnit, (List<SensorFact> Jammers, double StandOff, double Jam, List<(string Ini, int Count)> Types)>();
            foreach (Unit unit in all)
            {
                // ((0.26, auto-resolve 10c) How far its SAMs reach, for the stand-off aircraft (Unit.SamReachNm): its longest surface-launched
                // anti-air missile aboard.)
                if (unit.Surface)
                    unit.SamReachNm = unit.Loaded.Where(w => w.Value > 0).Select(w => spec(w.Key))
                        .Where(w => w != null && w.Aaw && w.Missile && !w.AirLaunched).Select(w => w.RangeNm).DefaultIfEmpty(0).Max();
                if ((unit.Kind == Kind.Ship || unit.Kind == Kind.Submarine) && unit.Battle != null)
                {
                    ShipSpec ship = Try(() => catalog.Ship(unit.Battle.UnitIni));
                    if (ship?.Facts == null)
                        continue;
                    string loadout = unit.Battle.Hull?.Loadout ?? ship.DefaultLoadout;
                    unit.CiwsPct = Ratings.SystemsOf(ship, loadout).Where(s => string.Equals(s.Type, "CIWS", StringComparison.OrdinalIgnoreCase))
                        .Select(s => s.MissileIntercept ?? 0).Where(p => p > 0).OrderByDescending(p => p).ToList();
                    // ((Answer 7) Its mounts against aircraft: AircraftInterceptChance above 0, the MissileInterceptChance without one.)
                    unit.CiwsAirPct = Ratings.SystemsOf(ship, loadout).Where(s => string.Equals(s.Type, "CIWS", StringComparison.OrdinalIgnoreCase))
                        .Select(s => s.AircraftIntercept ?? s.MissileIntercept ?? 0).Where(p => p > 0).OrderByDescending(p => p).ToList();
                    unit.Jam = Countermeasures.DefensiveJam(ship.Facts.Sensors);
                    unit.ChaffLeft = ship.ChaffRounds;
                    unit.ChaffSpoof = ship.ChaffSpoof;
                    // ((0.26, auto-resolve 10c) Its torpedo decoys, full each battle as its chaff.)
                    unit.NoisemakersLeft = ship.NoisemakerRounds;
                    unit.NoisemakerSpoof = ship.NoisemakerSpoof;
                    unit.TowedDecoySpoof = ship.TowedDecoySpoof;
                    unit.AirRadars = AirRadarsOf(ship.Facts.Sensors, false);
                }
                else if (unit.Kind == Kind.Aircraft)
                {
                    string ini = unit.AircraftIni ?? unit.Battle?.UnitIni;
                    AircraftSpec aircraft = string.IsNullOrEmpty(ini) ? null : Try(() => catalog.Aircraft(ini));
                    if (aircraft == null)
                        continue;
                    unit.Jam = Countermeasures.DefensiveJam(aircraft.Sensors);
                    unit.ChaffLeft = aircraft.ChaffRounds;
                    unit.ChaffSpoof = aircraft.ChaffSpoof;
                    unit.RcsM2 = aircraft.RcsM2;
                    unit.BurnRatio = aircraft.BurnThroughRatio;
                    unit.AirRadars = AirRadarsOf(aircraft.Sensors, true);
                    foreach (var pod in unit.Loaded.Where(w => w.Value > 0))
                    {
                        WeaponSpec w = spec(pod.Key);
                        unit.Jam = Math.Max(unit.Jam, w.Jam);
                        if (w.ChaffRounds > 0)
                        {
                            unit.ChaffLeft += w.ChaffRounds * pod.Value;
                            unit.ChaffSpoof = Math.Max(unit.ChaffSpoof, w.ChaffSpoof);
                        }
                    }
                    unit.OwnJammers = OffensiveJammers(aircraft);
                    unit.Escorting = EscortJamOf(aircraft);
                    // ((0.26, auto-resolve 10d C) An ASW type (the game's ASW role: an S-3A, a P-3C, an Il-38, a Ka-27): never bombs a ship, May.)
                    unit.AswType = AswType(aircraft);
                    if (unit.Virtual && !unit.Aloft && unit.Carrier != null)
                    {
                        if (!wingCover.TryGetValue(unit.Carrier, out var cover))
                        {
                            BattleUnit carrier = unit.Carrier;
                            ShipSpec deck = Try(() => catalog.Ship(carrier.UnitIni));
                            Doctrine doctrine = DoctrineOf(carrier, deck) ?? Doctrine.Generic;
                            var jammers = new List<SensorFact>();
                            // ((10d D) Their types and how many, for the EW lines: LogJamming.)
                            var types = new List<(string, int)>();
                            double jam = 0;
                            // ((0.26, auto-resolve 10d C: "EA-6Bs fly with the strike" if aboard) Her EW aircraft aboard (CarrierWings.CameIn), not
                            // her whole wing's: a deck with none left covers no wave. Every wave of hers, first or next, rearmed or fresh, is covered.)
                            if (deck != null)
                                foreach (var (type, count) in (CarrierWings.Tracked(deck, carrier.Hull) ? CarrierWings.CameIn(deck, carrier.Hull, carrier.ParkedReady)
                                                                   : deck.AirGroupOf(carrier.Hull?.Variant ?? carrier.Variant, carrier.Hull?.Name)).Where(g => g.Count > 0))
                                {
                                    AircraftSpec ew = Try(() => catalog.Aircraft(type));
                                    List<SensorFact> own = OffensiveJammers(ew);
                                    if (own.Count == 0)
                                        continue;
                                    for (int i = 0; i < Math.Min(count, Math.Max(1, doctrine.JammersPerStrike)); i++)
                                        jammers.AddRange(own);
                                    types.Add((type, Math.Min(count, Math.Max(1, doctrine.JammersPerStrike))));
                                    jam = Math.Max(jam, EscortJamOf(ew));
                                }
                            wingCover[carrier] = cover = (jammers, doctrine.JamStandOffNm, jam, types);
                        }
                        unit.WingJammers = cover.Jammers;
                        unit.WingJammerTypes = cover.Types;
                        unit.WingStandOffNm = cover.StandOff;
                        unit.WingEscort = cover.Jam;
                    }
                }
            }
        }

        // The band's escort jamming over each aircraft (`fighting`: those in the fight, not down, gone home nor broken off, arrived): its
        // side's escort jammers in the fight (each its jammers, standing its side's generic JamStandOffNm off) and its wing's (CoverJammers,
        // CoverStandOffNm, the farther of the two), and the better JamChance of them for the fallback (EscortJam).
        internal static void Escorts(IEnumerable<Unit> fighting)
        {
            List<Unit> air = fighting.Where(u => u.Kind == Kind.Aircraft).ToList();
            var bySide = air.GroupBy(u => u.SideId).ToDictionary(g => g.Key, g => (Jam: g.Max(u => u.Escorting),
                Jammers: g.Where(u => u.OwnJammers != null && u.OwnJammers.Count > 0).SelectMany(u => u.OwnJammers).ToList(),
                StandOff: g.Where(u => u.OwnJammers != null && u.OwnJammers.Count > 0).Select(u => (u.Doctrine ?? Doctrine.Generic).JamStandOffNm).DefaultIfEmpty(0).Max()));
            foreach (Unit aircraft in air)
            {
                var side = bySide[aircraft.SideId];
                aircraft.EscortJam = Math.Max(aircraft.WingEscort, side.Jam);
                aircraft.CoverJammers = side.Jammers.Concat(aircraft.WingJammers ?? new List<SensorFact>()).ToList();
                aircraft.CoverStandOffNm = Math.Max(side.Jammers.Count > 0 ? side.StandOff : 0, aircraft.WingJammers?.Count > 0 ? aircraft.WingStandOffNm : 0);
            }
        }

        // ((0.26, auto-resolve 10d D: the EW section; EW is modelled and now also told; display only) Each
        // side's escort jamming this band, after Escorts, into the log (ExchangeLog.Jams): its escort jammers in the fight, its carriers' EW
        // aircraft covering from aboard (Unit.WingJammerTypes, one carrier once), how far off they stand, and each enemy air radar in the
        // fight radiating (a ship's or a unit ashore's, an AEW aircraft's) that the jamming cuts, its reach (Sensor.AirNm) and its burn-through
        // range against the strike (JammedReach, as Sight.Reaches meets it; the covered aircraft a striker first, then the first by log id).
        // Nothing where no aircraft of the side is covered or no radar is cut.
        internal static void LogJamming(IEnumerable<Unit> fighting, ExchangeLog log, int band)
        {
            List<Unit> units = fighting.ToList();
            foreach (var side in units.Where(u => u.Kind == Kind.Aircraft && u.CoverJammers != null && u.CoverJammers.Count > 0).GroupBy(u => u.SideId).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                Unit covered = side.OrderBy(u => u.HoldsStrike ? 0 : 1).ThenBy(u => u.LogId).First();
                var jam = new LogJam { Band = band, SideId = side.Key, StandOffNm = covered.CoverStandOffNm };
                jam.Units.AddRange(units.Where(u => u.SideId == side.Key && u.Kind == Kind.Aircraft && u.OwnJammers != null && u.OwnJammers.Count > 0).Select(u => u.LogId).OrderBy(id => id));
                foreach (var carrier in side.Where(u => u.WingJammers != null && u.WingJammers.Count > 0 && u.WingJammerTypes != null && u.Carrier != null).GroupBy(u => u.Carrier))
                    foreach (var (ini, count) in carrier.First().WingJammerTypes)
                    {
                        int at = jam.Wing.FindIndex(w => w.Ini == ini);
                        if (at < 0)
                            jam.Wing.Add((ini, count));
                        else
                            jam.Wing[at] = (ini, jam.Wing[at].Count + count);
                    }
                foreach (Unit radar in units.Where(u => u.SideId != side.Key && u.AirRadars != null && u.AirRadars.Count > 0 && !u.Down
                                                        && (u.Kind == Kind.Ship && !u.Silent || u.Kind == Kind.Land || u.Kind == Kind.Aircraft && u.Aew)).OrderBy(u => u.LogId))
                {
                    double normal = radar.Sensor.AirNm, jammed = JammedReach(radar, covered, normal);
                    if (normal > 0 && jammed < normal - 0.5)
                        jam.Radars.Add((radar.LogId, normal, jammed));
                }
                if (jam.Radars.Count > 0)
                    log.Jams.Add(jam);
            }
        }

        // (Sight.Reaches) A viewer's radar reach (nm) against an aircraft its jammers cover: the best of its air radars' burn-through ranges
        // (Countermeasures.BurnThroughNm, the jammers CoverStandOffNm off), at most its own reach `airNm`; a viewer of no radar figures
        // `airNm` x (1 - EscortJam). `airNm` when nothing covers it.
        internal static double JammedReach(Unit viewer, Unit target, double airNm)
        {
            if (target.CoverJammers == null || target.CoverJammers.Count == 0)
                return airNm;
            if (viewer.AirRadars == null)
                return airNm * (1 - target.EscortJam);
            // (Each radar at most its own MaxRange: a K-band gun director no jammer covers reaches its 40 nm, not the ship's search range.)
            double best = viewer.AirRadars.Max(r => Math.Min(Countermeasures.BurnThroughNm(r, target.CoverJammers, target.RcsM2, target.CoverStandOffNm, target.BurnRatio),
                                                             r.MaxRangeKm is double km && km > 0 ? km / 1.852 : double.PositiveInfinity));
            return Math.Min(airNm, best);
        }

        // ((0.26, auto-resolve 10c: a sub that sneaks into range hits most of the time, by the torpedo's guidance x the situation,
        // plus decoys (Nixie on US ships, noisemakers on Soviet ones) and the game data's SeekerReliability x WarheadReliability) A torpedo at a ship, replacing the flat
        // TorpedoHit 0.3 (kept for a hand-made spec, whose file wasn't read: TorpedoRead):
        // - its guidance (TorpedoGuidanceOf): wire-guided homing (MidCourseCorrection 2: Mk 48, TEST-71, SST-4, DM2, Mk 37 mod 1/2) TorpedoWireHit,
        //   homing (GuidanceType 7-10: acoustic or wake: 65-76, 53-65K, USET-80, SET-65, Mk 46) TorpedoHomingHit, straight-running (0: 53-56V,
        //   53-38, Yu-1, Mk 16, Mk 8, TP612) TorpedoStraightHit; times its SeekerReliability and WarheadReliability (Mk 48 0.95 x 0.95, the
        //   Soviet types 0.85 x 0.85; the game's default 1 when the file gives none);
        // - the situation: from an undetected submarine at ShortNm (12 nm) or less x1, farther x TorpedoFarFactor; from a submarine its target's
        //   side holds, a surface ship or an aircraft (the target alerted, evading) x TorpedoDetectedFactor;
        // - the target's decoys (TorpedoDecoy), first, as the game's seeker meets them (SeekerBase.CheckCountermeasureLock): spoofed at the
        //   decoy's SpoofChance less the torpedo's AntiCountermeasuresBonus (and its WireCountermeasureBonus from a submarine on the wire), at
        //   least the game's 0.01; only an acoustic seeker at ships (VesselAttackGuidanceType, else GuidanceType, 7, 8 or 10): a wake homer
        //   (9: 65-76, 53-65K, USET-80 at ships) or a straight-runner ignores them, as the game's WakeSeeker does. (The
        //   towed decoy (Nixie 0.85) and the noisemakers (ADC Mk 1 0.7) alike only when the ship is alerted:
        //   an undetected submarine's torpedoes meet neither.) The best of the two, a noisemaker round used each time it is the one.
        // (Torpedoes at submarines take the same rules.) An anti-submarine torpedo at a boat:
        // its noisemakers (a Los Angeles' ADC Mk 1, a Victor's wp_noisemaker, 0.7) against an acoustic seeker (GuidanceType 7, 8, 10), the boat
        // always alerted (it hears the torpedo coming), and AswTorpedoChance: AswTorpedoHit times the torpedo's reliability.
        public const double TorpedoWireHit = 0.70, TorpedoHomingHit = 0.60, TorpedoStraightHit = 0.35;
        public const double TorpedoFarFactor = 0.75, TorpedoDetectedFactor = 0.6, DecoyFloor = 0.01;
        // (A decoyed torpedo re-acquires its target with ReacquireWire (wire-guided: the
        // operator steers it back onto the bearing, the game's Reattack -> UnderwaterToBearing on the wire) or ReacquireHoming (its circle
        // re-attack, Reattack.cs, after the spoof effect, SeekerBase.CheckCountermeasureLock), each pass meeting the decoy again (a noisemaker
        // used a pass): decoyed in all p(1 - r) / (1 - p r) (EffectiveDecoy). AswTorpedoHit: an anti-submarine torpedo's chance at a boat
        // before its reliability and the boat's noisemakers, re-tuned so that a Mk 46 lands about where AswHit 0.25 had it (about 25 % on
        // target) once decoys, reliability and re-acquisition apply (0.45 / 0.5 / 0.55 measured U4 20 / 23 / 25 %, U5 19 / 22 / 24 %,
        // big-convoy 22 / 25 / 28 %: 0.55); AswHit stays for guided anti-submarine missiles.
        public const double ReacquireWire = 0.8, ReacquireHoming = 0.5, AswTorpedoHit = 0.55;

        // The share of torpedoes the decoys take in all, `pass` the chance of one pass (TorpedoDecoy), with re-acquisition.
        internal static double EffectiveDecoy(double pass, WeaponSpec torpedo)
        {
            double r = torpedo.MidCourse == 2 ? ReacquireWire : ReacquireHoming;
            return pass <= 0 ? 0 : pass * (1 - r) / (1 - pass * r);
        }
        // ((0.26, auto-resolve 10c) How far beyond an enemy unit's SAM reach a stand-off aircraft holds (Unit.StandsOff, Geometry.AirNm).)
        public const double StandOffMarginNm = 5;

        internal enum TorpedoGuidance
        {
            Straight,
            Homing,
            Wire,
        }

        // A torpedo whose file was read (the game's speed penalty is read for every weapon, 0 only on a hand-made spec).
        internal static bool TorpedoRead(WeaponSpec torpedo) => torpedo.SpeedPenalty > 0;

        internal static TorpedoGuidance TorpedoGuidanceOf(WeaponSpec torpedo) =>
            torpedo.GuidanceType == 0 && torpedo.VesselGuidanceType == 0 ? TorpedoGuidance.Straight
            : torpedo.MidCourse == 2 ? TorpedoGuidance.Wire : TorpedoGuidance.Homing;

        // The chance a torpedo that isn't decoyed hits: `shooter` (null: unknown), `nm` its distance from the target, `unseen` whether the
        // target's side holds no contact on it (a submarine's only).
        internal static double TorpedoChance(WeaponSpec torpedo, Unit shooter, double nm, bool unseen)
        {
            if (!TorpedoRead(torpedo))
                return TorpedoHit;
            TorpedoGuidance guidance = TorpedoGuidanceOf(torpedo);
            double chance = guidance == TorpedoGuidance.Wire ? TorpedoWireHit : guidance == TorpedoGuidance.Homing ? TorpedoHomingHit : TorpedoStraightHit;
            chance *= Math.Max(0, Math.Min(1, torpedo.SeekerReliability)) * Math.Max(0, Math.Min(1, torpedo.WarheadReliability));
            bool hidden = shooter != null && shooter.Kind == Kind.Submarine && unseen;
            return chance * (!hidden ? TorpedoDetectedFactor : nm <= ShortNm + 1e-9 ? 1 : TorpedoFarFactor);
        }

        // An anti-submarine torpedo's chance at a boat that isn't decoyed: AswTorpedoHit, times its reliability (a hand-made spec's AswHit alone).
        internal static double AswTorpedoChance(WeaponSpec torpedo) =>
            !TorpedoRead(torpedo) ? AswHit
            : AswTorpedoHit * Math.Max(0, Math.Min(1, torpedo.SeekerReliability)) * Math.Max(0, Math.Min(1, torpedo.WarheadReliability));

        // The chance the target's decoys take this torpedo, and which (its noisemakers or its towed decoy; null: none): see above.
        internal static (double Chance, bool Noisemaker) TorpedoDecoy(WeaponSpec torpedo, Unit shooter, Unit target, bool unseen)
        {
            if (!TorpedoRead(torpedo) || target == null || target.Kind != Kind.Ship && target.Kind != Kind.Submarine)
                return (0, false);
            int seeker = target.Kind == Kind.Ship && torpedo.VesselGuidanceType > 0 ? torpedo.VesselGuidanceType : torpedo.GuidanceType;
            if (seeker != 7 && seeker != 8 && seeker != 10)
                return (0, false);
            bool alerted = target.Kind == Kind.Submarine || !(shooter != null && shooter.Kind == Kind.Submarine && unseen);
            if (!alerted)
                return (0, false);
            double noise = target.NoisemakersLeft > 0 ? target.NoisemakerSpoof : 0;
            double spoof = Math.Max(noise, target.TowedDecoySpoof);
            if (spoof <= 0)
                return (0, false);
            // (On the wire from a submarine, or running as a battle was left (its shooter unknown: a wire-guided one was
            // fired by a submarine or a ship on the wire); a bonus above 0.999 never spoofed, as the game returns before its floor.)
            bool wire = torpedo.MidCourse == 2 && (shooter == null || shooter.Kind == Kind.Submarine);
            double anti = torpedo.AntiChaff + (wire ? torpedo.WireAntiChaff : 0);
            if (anti > 0.999)
                return (0, false);
            return (Math.Max(DecoyFloor, spoof - anti), noise > 0 && noise >= target.TowedDecoySpoof);
        }

        // One torpedo's roll against the target's decoys (TorpedoDecoy): decoyed, its round logged so (by the target, its noisemakers or its
        // towed decoy) and a noisemaker used; else false, nothing rolled when it has none that works.
        private static bool Decoyed(WeaponSpec torpedo, Unit shooter, Unit target, bool unseen, LogSalvo salvo, Random rng)
        {
            var (chance, noisemaker) = TorpedoDecoy(torpedo, shooter, target, unseen);
            if (chance <= 0)
                return false;
            if (noisemaker)
                target.NoisemakersLeft--;
            if (rng.NextDouble() >= chance)
                return false;
            // (Re-acquired: it meets the decoy again; out of noisemakers, or rejected, it goes on.)
            double reacquire = torpedo.MidCourse == 2 ? ReacquireWire : ReacquireHoming;
            while (rng.NextDouble() < reacquire)
            {
                var (again, noisemakerAgain) = TorpedoDecoy(torpedo, shooter, target, unseen);
                if (again <= 0)
                    return false;
                if (noisemakerAgain)
                    target.NoisemakersLeft--;
                if (rng.NextDouble() >= again)
                    return false;
                noisemaker = noisemakerAgain;
            }
            salvo?.Stop(RoundFate.Decoyed, target.LogId, noisemaker ? ExchangeLog.NoisemakerKey : ExchangeLog.TowedDecoyKey);
            return true;
        }

        private static T Try<T>(Func<T> read) where T : class
        {
            try
            {
                return read();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
