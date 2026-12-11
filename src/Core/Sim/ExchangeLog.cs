using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve step 4: battle reports, salvo by salvo) What an auto-resolved battle did,
    // event by event, as WeaponExchange fights it (AutoResolve.Outcome.Log): every salvo (a weapon fired by one unit in one band, LogSalvo)
    // with what became of each round (LogRound: hit, missed, shot down by whose SAM, killed by a CIWS or guns, decoyed by ECM or chaff, or a
    // hit on a target already gone), every unit lost, damaged or gone home (LogEvent), band by band. Seeded with the exchange: the same seed
    // gives the same log (invariant I7, Canonical). It adds up to the outcome (invariant I8, Check): every unit destroyed, every point of
    // damage, every aircraft of a wing lost and every round fired is in it. In memory only: Battles.Apply keeps a compact copy with the
    // battle's report (State/BattleLog, BattleLogs.Store), rendered when shown.
    // (0.26, auto-resolve step 5) The detection step's events: LogEventKind.Detected (who found whom, which refines the fog of the report,
    // BattleLogs.SightOf), ContactLost and RadarsOn (EMCON). (0.26, auto-resolve step 7) Breaking off: BrokeOff (a unit withdrew, the report's
    // "Withdrew"), Scattered (a convoy's merchants ran) and MissedChance (an undetected submarine that could no longer catch the enemy).

    // The part of the exchange a salvo was fired in (WeaponExchange.Resolve's order within a band; InFlight a weapon still in flight as a
    // played battle was left, BattleExit, which has no shooter).
    internal enum LogPhase
    {
        Air,
        Strike,
        Missile,
        Gun,
        Torpedo,
        Asw,
        // A ship's or a site's defence: SAMs, guns and CIWS at an aircraft coming in (a kill is the aircraft's loss), and at incoming
        // missiles (each one stopped is the incoming round's fate too).
        AirDefence,
        MissileDefence,
        InFlight,
    }

    // What became of one round (or one burst, LogRound.Count).
    internal enum RoundFate
    {
        // On its target: a ship's or a unit ashore's damage (Power), an aircraft's or a submarine's loss; for a defence round, the aircraft
        // or the missile it stopped.
        Hit,
        Missed,
        // An incoming missile stopped by a SAM (By, ByWeapon), a CIWS, guns, or decoyed by ECM and chaff.
        ShotDown,
        Ciws,
        Guns,
        Decoyed,
        // A hit on a target already sunk or destroyed in the band (WeaponExchange applies hits in order): no effect.
        Overkill,
    }

    internal enum LogEventKind
    {
        // Sunk, destroyed, shot down (by the hits or the kill rounds of its band).
        Lost,
        // Afloat after the band's hits: Share, what it has taken of its capacity in all (0-1).
        Damaged,
        // An aircraft gone home, its job done (WeaponExchange.Leave): out of the fight, not lost.
        Left,
        // (0.26, auto-resolve step 5) Unit detected by the other side in the band (WeaponExchange's detection step: at the band's start,
        // or a raider seen as it comes in): Share 1 seen, 2 identified (within the short band's 12 nm, or over its target).
        Detected,
        // (0.26, auto-resolve step 7) Unit broke off after the band (its parting band, if it had one, fought): out of the fight, withdrawn.
        BrokeOff,
        // (0.26, auto-resolve step 5) The other side lost its contact on the unit at the band's start (its spotter gone, a submarine
        // no hunter holds any more): no weapon of that side at it until it is detected again (invariant I4).
        ContactLost,
        // (0.26, auto-resolve step 5, EMCON) A silent unit switched its radars on (detected, fired, attacked from the air, or searching
        // with nothing found by the short band): radiating from then on.
        RadarsOn,
        // (0.26, auto-resolve step 7) A merchant of a convoy attacked in the band: the convoy scattered, its ships out of the fight (an
        // undetected submarine that can catch one may still attack it, rule 3a).
        Scattered,
        // (0.26, auto-resolve step 7, rule 3c) An undetected submarine with torpedoes left that could no longer catch the enemy as the
        // battle ended: it missed its chance.
        MissedChance,
        // (0.26, battle viewer) The player switched the unit's radars off (its group's EMCON order, between bands): silent from that band, by
        // the step 5 rules from then on.
        RadarsOff,
        // ((0.26, auto-resolve 10c: a carrier flight can rearm and attack again) A carrier's aircraft back in the fight
        // after flying home, a turnaround on deck and the flight out again (WeaponExchange.Rearm), armed anew from her magazine.
        Returned,
        // ((0.26, auto-resolve 10d D: the EW section) An anti-radiation hit knocked out a ship's SAM radars (Unit.SamsDown, 10d C): for the
        // report's EW panel, nothing of the battle follows from the line.
        Silenced,
    }

    // A unit of the exchange: a campaign unit (Tag), or an aircraft that isn't one (a carrier's wing aloft, the enemy's aircraft in flight in
    // a battle left: Tag null, CarrierTag its carrier's or null). Capacity and StartDamage in warhead Power (WeaponExchange.Capacity), the
    // damage it came in with.
    internal sealed class LogUnit
    {
        public int Id;
        public string Tag, SideId, UnitIni, CarrierTag;
        public BattleUnitKind Kind;
        public double Capacity, StartDamage;
        public bool Virtual => Tag == null;
        // ((0.26, auto-resolve 10d D) Its decoy rounds used in the battle: a ship's chaff (one a missile that reached it), an aircraft's
        // dispenser rounds (flares and chaff, one a missile fired at it they could decoy). Not in Canonical.
        public int DecoysUsed;
    }

    // ((0.26, auto-resolve 10d D: the EW section; display only, the engine's EW unchanged) A side's escort jamming in a band, as Sight.Reaches
    // met it (WeaponExchange.LogJamming): its escort jammers in the fight (Units, log ids: an EA-6B, a Tu-16P aloft) and the carrier wings'
    // EW aircraft covering from aboard (Wing: type and how many, CarrierWings.CameIn x the doctrine's JammersPerStrike), how far off they
    // stand (StandOffNm, Unit.CoverStandOffNm), and each enemy air radar it cut: that unit, its reach (Sensor.AirNm) and its burn-through
    // range against the strike (JammedReach).
    internal sealed class LogJam
    {
        public int Band;
        public string SideId;
        public readonly List<int> Units = new List<int>();
        public readonly List<(string Ini, int Count)> Wing = new List<(string, int)>();
        public double StandOffNm;
        public readonly List<(int Radar, double NormalNm, double JammedNm)> Radars = new List<(int, double, double)>();
    }

    internal sealed class LogRound
    {
        public RoundFate Fate;
        // Hit: the unit hit (-1 for a defence round's missile stopped); what stopped it (a unit's id and its weapon's key, or CiwsKey, EcmKey).
        public int Target = -1, By = -1;
        public string ByWeapon;
        // Hit on a ship or a unit ashore: the Power it took (applied; Overkill: not).
        public double Power;
        public int Count = 1;
    }

    internal sealed class LogSalvo
    {
        public int Band;
        public LogPhase Phase;
        // The unit that fired (-1: in flight, its shooter unknown here); its weapon's key (CiwsKey for a CIWS, which fires nothing counted).
        public int Shooter;
        public string Weapon;
        public int Rounds;
        // A weapon in flight's (no shooter): the side that fired it, the other to its target's, set where it is
        // logged (WeaponExchange.InFlight); a round stopped or missed has no target to tell it by. Null for a salvo with a shooter.
        public string Side;
        // ((0.26, battle viewer) An attack's target as it was fired (WeaponExchange.Aimed), whatever became of its rounds: where the viewer's
        // track goes; -1 for a defence's salvo, one in flight, or an older log's. Not in Canonical: it adds nothing the rounds don't tell.)
        public int Aim = -1;
        public readonly List<LogRound> Results = new List<LogRound>();
        // ((0.26, battle viewer) The log it is in: a hit or a stop names a unit there, ExchangeLog.Mention.)
        internal ExchangeLog Owner;

        public LogRound Hit(int target, double power = 0)
        {
            var round = new LogRound { Fate = RoundFate.Hit, Target = target, Power = power };
            Results.Add(round);
            Owner?.Mention(target);
            return round;
        }

        // ((0.26, auto-resolve 10d D) `by`: a missile at an aircraft that would have hit but for its countermeasures (WeaponExchange.CounteredBy):
        // ExchangeLog.JamKey (its jammer: DECM, a pod), FlaresKey or ChaffKey (its dispenser's round); null a plain miss.)
        public void Miss(int count = 1, string by = null)
        {
            if (count > 0)
                Results.Add(new LogRound { Fate = RoundFate.Missed, Count = count, ByWeapon = by });
        }

        public void Stop(RoundFate fate, int by, string byWeapon)
        {
            Results.Add(new LogRound { Fate = fate, By = by, ByWeapon = byWeapon });
            Owner?.Mention(by);
        }
    }

    internal sealed class LogEvent
    {
        public int Band;
        public LogEventKind Kind;
        public int Unit;
        public double Share;
    }

    internal sealed class ExchangeLog
    {
        // The pseudo-weapons of what fires nothing counted: a CIWS, ECM and ((0.26, auto-resolve step 7b) a soft kill of its own) chaff.
        public const string CiwsKey = "#ciws", EcmKey = "#ecm", ChaffKey = "#chaff";
        // ((0.26, auto-resolve 10c) A ship's torpedo decoys: its noisemakers, its towed decoy (Nixie); a torpedo they took: Decoyed.)
        public const string NoisemakerKey = "#noisemaker", TowedDecoyKey = "#towed-decoy";
        // ((0.26, auto-resolve 10d D) What made a missile at an aircraft miss that would have hit: its own jammer (DECM, a pod), its
        // dispenser's flares (an IR seeker) or chaff (ChaffKey, a radar seeker): a Missed round's ByWeapon.)
        public const string JamKey = "#jam", FlaresKey = "#flares";
        // The band of the weapons in flight as a played battle was left (WeaponExchange.InFlight).
        public const int InFlightBand = -1;

        // (0.26, auto-resolve step 6: bands at the battle's real separation, a 25 nm band and an opening stand-off band) A band's key is its
        // range: KeyOf(nm) = 10 x (1000 - nm), rounded (200 nm 8000, 100 nm 9000, 12 nm 9880, 3 nm 9970), so the keys of a battle sort in the
        // order fought, InFlightBand first, and two logs merged (Append) keep their bands apart by range. The 4-band engine of 0.26's steps 4
        // and 5 keyed a band by its index in a BandNm of 100/40/12/3: a saved report (State/BattleLog) with keys 0-3 still reads (NmOf).
        public const double KeyFromNm = 1000;
        public static readonly double[] LegacyBandNm = { 100, 40, 12, 3 };

        public static int KeyOf(double nm) => (int)Math.Round(10 * (KeyFromNm - nm));

        // A band's range by its key (NaN for InFlightBand or none known).
        public static double NmOf(int key) =>
            key >= 0 && key < LegacyBandNm.Length ? LegacyBandNm[key] : key >= 1000 ? KeyFromNm - key / 10.0 : double.NaN;

        public readonly List<LogUnit> Units = new List<LogUnit>();
        public readonly List<LogSalvo> Salvos = new List<LogSalvo>();
        public readonly List<LogEvent> Events = new List<LogEvent>();
        // The bands fought (their keys, KeyOf, in order; InFlightBand for the weapons in flight).
        public readonly List<int> Bands = new List<int>();
        public double Hours;
        // ((0.26, battle viewer: the same numbers everywhere, by first detection, stable for the whole battle) Each unit
        // in the order it first came into the log, as it was written (detected, fired, hit, stopped something, lost, damaged, gone, broke
        // off), and whether that first time it was identified (a Detected event of share 2): BattleLogs.Store numbers the unidentified
        // enemies from it (BattleLog.Numbers), so a number given while the battle is fought never changes, in the viewer, the report and the
        // history alike. Not in Canonical (it follows from the order the rest is written in).
        public readonly List<(int Unit, bool Identified)> Mentions = new List<(int, bool)>();
        private readonly HashSet<int> _mentioned = new HashSet<int>();
        // ((0.26, battle viewer redesign: all bands shown even if not fought, a band skipped says why) Where the battle began:
        // the contact's real separation (Geometry.Separation; null without real places, or a battle fought on from a band), and whether
        // the opening stand-off band was tried and not fought (no side saw the other that far with a weapon to reach it). What the viewer's
        // grid and the report's timeline say of the bands not fought; not in Canonical (nothing of the battle follows from them).
        public double? StartNm;
        public bool OpeningSkipped;
        // ((0.26, auto-resolve 10d G: the honest range label) A band whose range isn't where the forces really are (WeaponExchange.HeldRange),
        // by its key: the real distance to the nearest enemy ship, submarine or unit ashore the player's side held after it and that unit
        // (-1, -1: none held). A band not in it reads by its range, as before. Not in Canonical (what is shown, nothing of the battle).
        // ((10d D: the report never reads the unit index) Group: how many ships, submarines or units
        // ashore of that unit's group were in the fight with it, so that the report names "<unit> group" as the viewer's banner does.)
        public readonly Dictionary<int, (double Nm, int Unit, int Group)> Real = new Dictionary<int, (double, int, int)>();
        // ((0.26, auto-resolve 10d G) A band fought at a range its key doesn't say (NmOf: a band fought as the range opened, a pursuit band
        // farther than the last, keyed the last's plus one to keep the order fought), by key: that range. The viewer has it (BandFrame.Nm);
        // the report's timeline reads it from here (BattleLog.Ranges). Not in Canonical.
        public readonly Dictionary<int, double> Ranges = new Dictionary<int, double>();
        // ((0.26, auto-resolve 10d D) Each side's escort jamming, band by band (LogJam), in the order fought. Not in Canonical.
        public readonly List<LogJam> Jams = new List<LogJam>();
        // ((1.0.5, A5: each group for itself) The player's side's task forces run by an AI commander (BattleUnit.OwnCount)
        // that broke off together, by task force id, and why, in the words of the after-battle line (Battles.TellBrokeOff): "after heavy losses"
        // (its own count, WeaponExchange.GroupBreaks, or its whole side's), "outmatched", "with nothing left to fight with", "its convoy gone".
        // The first reason kept. Not in Canonical, not stored with the report (Battles.Retreat reads it as the battle is applied).
        public readonly Dictionary<int, string> GroupsBrokeOff = new Dictionary<int, string>();

        public void Mention(int unit, bool identified = false)
        {
            if (unit >= 0 && _mentioned.Add(unit))
                Mentions.Add((unit, identified));
        }

        public LogUnit Add(BattleUnit battle, string sideId, BattleUnitKind kind, string unitIni, string carrierTag, double capacity, double startDamage)
        {
            var unit = new LogUnit { Id = Units.Count, Tag = battle?.Tag, SideId = sideId, Kind = kind, UnitIni = unitIni, CarrierTag = carrierTag,
                                     Capacity = capacity, StartDamage = startDamage };
            Units.Add(unit);
            return unit;
        }

        public LogSalvo Salvo(int band, LogPhase phase, int shooter, string weapon, int rounds)
        {
            var salvo = new LogSalvo { Band = band, Phase = phase, Shooter = shooter, Weapon = weapon, Rounds = rounds, Owner = this };
            Salvos.Add(salvo);
            Mention(shooter);
            return salvo;
        }

        public void Event(int band, LogEventKind kind, int unit, double share = 0)
        {
            Events.Add(new LogEvent { Band = band, Kind = kind, Unit = unit, Share = share });
            // ((0.26, battle viewer) A contact lost names nobody new; a detection of share 2 identifies.)
            if (kind != LogEventKind.ContactLost)
                Mention(unit, kind == LogEventKind.Detected && share >= 2);
        }

        // Another exchange's log after this one (the groups a battle left fights on, BattleExit.Settle, after its weapons in flight): its
        // campaign units are this one's of the same tag, its other aircraft new ones.
        public void Append(ExchangeLog other)
        {
            if (other == null)
                return;
            var map = new Dictionary<int, int>();
            foreach (LogUnit unit in other.Units)
            {
                LogUnit same = unit.Tag == null ? null : Units.FirstOrDefault(u => u.Tag == unit.Tag);
                if (same == null)
                {
                    same = Add(null, unit.SideId, unit.Kind, unit.UnitIni, unit.CarrierTag, unit.Capacity, unit.StartDamage);
                    same.Tag = unit.Tag;
                }
                map[unit.Id] = same.Id;
            }
            int Map(int id) => id < 0 ? id : map[id];
            // ((0.26, battle viewer) Its units in the order they came into it, after this one's.)
            foreach (var (unit, identified) in other.Mentions)
                Mention(Map(unit), identified);
            foreach (LogSalvo salvo in other.Salvos)
            {
                LogSalvo copy = Salvo(salvo.Band, salvo.Phase, Map(salvo.Shooter), salvo.Weapon, salvo.Rounds);
                copy.Side = salvo.Side;
                copy.Aim = Map(salvo.Aim);
                copy.Results.AddRange(salvo.Results.Select(r => new LogRound { Fate = r.Fate, Target = Map(r.Target), By = Map(r.By), ByWeapon = r.ByWeapon, Power = r.Power, Count = r.Count }));

            }
            foreach (LogEvent e in other.Events)
                Event(e.Band, e.Kind, Map(e.Unit), e.Share);
            foreach (int band in other.Bands.Where(b => !Bands.Contains(b)))
                Bands.Add(band);
            // ((0.26, auto-resolve 10d G) Its bands' real distances, a band of this one's kept.)
            foreach (var real in other.Real.Where(r => !Real.ContainsKey(r.Key)))
                Real[real.Key] = (real.Value.Nm, Map(real.Value.Unit), real.Value.Group);
            foreach (var range in other.Ranges.Where(r => !Ranges.ContainsKey(r.Key)))
                Ranges[range.Key] = range.Value;
            foreach (var gone in other.GroupsBrokeOff.Where(g => !GroupsBrokeOff.ContainsKey(g.Key)))
                GroupsBrokeOff[gone.Key] = gone.Value;
            // ((0.26, auto-resolve 10d D) Its jamming and its units' decoys.)
            foreach (LogJam jam in other.Jams)
            {
                var copy = new LogJam { Band = jam.Band, SideId = jam.SideId, StandOffNm = jam.StandOffNm };
                copy.Units.AddRange(jam.Units.Select(Map));
                copy.Wing.AddRange(jam.Wing);
                copy.Radars.AddRange(jam.Radars.Select(r => (Map(r.Radar), r.NormalNm, r.JammedNm)));
                Jams.Add(copy);
            }
            foreach (LogUnit unit in other.Units)
                Units[map[unit.Id]].DecoysUsed += unit.DecoysUsed;
            // (In the order fought: the weapons in flight, InFlightBand, first; groups fighting on from different bands.)
            Bands.Sort();
            Hours = Math.Max(Hours, other.Hours);
        }

        public LogUnit UnitOf(string tag) => tag == null ? null : Units.FirstOrDefault(u => u.Tag == tag);

        // The log as text, every field (I7: the same seed, the same log).
        public string Canonical()
        {
            var text = new StringBuilder();
            string N(double d) => d.ToString("R", CultureInfo.InvariantCulture);
            foreach (LogUnit u in Units)
                text.Append($"U{u.Id}:{u.Tag}/{u.SideId}/{u.Kind}/{u.UnitIni}/{u.CarrierTag}/{N(u.Capacity)}/{N(u.StartDamage)};");
            foreach (LogSalvo s in Salvos)
            {
                text.Append($"S{s.Band}/{s.Phase}/{s.Shooter}/{s.Side}/{s.Weapon}/{s.Rounds}[");
                foreach (LogRound r in s.Results)
                    text.Append($"{r.Fate}/{r.Target}/{r.By}/{r.ByWeapon}/{N(r.Power)}/{r.Count},");
                text.Append("];");
            }
            foreach (LogEvent e in Events)
                text.Append($"E{e.Band}/{e.Kind}/{e.Unit}/{N(e.Share)};");
            text.Append($"B{string.Join(",", Bands)}/H{N(Hours)}");
            return text.ToString();
        }

        // (Invariant I8: the report adds up to the outcome.) Null when this log accounts for all of `outcome`, else the first breach:
        // - every unit destroyed has its Lost event, and every campaign unit lost is destroyed; an aircraft or a submarine lost has a kill
        //   round on it in that band (an air-to-air or anti-submarine hit, a SAM's, guns' or a CIWS's on a raider, a weapon in flight's); a
        //   ship or a unit ashore lost had taken its capacity by then (what it came in with and the Power of the hits applied to it);
        // - every ship afloat with damage has exactly what it came in with and its hits applied (Outcome.Damage, as a share of capacity), and
        //   none without hits applied is damaged;
        // - every carrier's aircraft lost (Outcome.AirWingLost) is one of its wing's lost here, and Outcome.AircraftLost counts them all;
        // - every round each campaign unit fired (Outcome.Fired) is in a salvo of its, and no salvo has more than it fired.
        // `fired`: the rounds to account for, Outcome.Fired by default (BattleExit's Result counts the battle played too).
        public string Check(AutoResolve.Outcome outcome, IReadOnlyDictionary<string, Dictionary<string, int>> fired = null)
        {
            const double Epsilon = 1e-6;
            var lost = Events.Where(e => e.Kind == LogEventKind.Lost).ToList();
            foreach (string tag in outcome.Destroyed)
                if (!(UnitOf(tag) is LogUnit unit) || !lost.Any(e => e.Unit == unit.Id))
                    return $"{tag} destroyed with no line of its loss";
            foreach (LogEvent e in lost)
            {
                LogUnit unit = Units[e.Unit];
                if (!unit.Virtual && !outcome.Destroyed.Contains(unit.Tag))
                    return $"{unit.Tag} lost in the log, not in the outcome";
                if (lost.Count(l => l.Unit == e.Unit) > 1)
                    return $"{unit.Tag ?? unit.UnitIni} lost twice";
                if (unit.Kind == BattleUnitKind.Aircraft || unit.Kind == BattleUnitKind.Submarine)
                {
                    if (!Salvos.Any(s => s.Band == e.Band && s.Results.Any(r => r.Fate == RoundFate.Hit && r.Target == unit.Id)))
                        return $"{unit.Tag ?? unit.UnitIni} lost in band {e.Band} with no round that hit it";
                }
                // ((0.26, auto-resolve step 6, damage by chance) A ship sinks from WeaponExchange.NeverSinksBelow of its capacity; a unit ashore
                // is destroyed at its capacity.)
                else if (unit.StartDamage + Applied(unit.Id, e.Band) < (unit.Kind == BattleUnitKind.Land ? 1 : WeaponExchange.NeverSinksBelow) * unit.Capacity - Epsilon)
                    return $"{unit.Tag} lost with {unit.StartDamage + Applied(unit.Id, e.Band):0.##} of {unit.Capacity:0.##} damage";
            }
            foreach (LogUnit unit in Units.Where(u => !u.Virtual && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Land)
                                                       && !outcome.Destroyed.Contains(u.Tag)))
            {
                double applied = Applied(unit.Id, int.MaxValue);
                bool damaged = outcome.Damage.TryGetValue(unit.Tag, out double share);
                if (unit.Kind == BattleUnitKind.Land)
                {
                    if (damaged)
                        return $"{unit.Tag} ashore given damage";
                    continue;
                }
                if (!damaged)
                {
                    if (applied > Epsilon)
                        return $"{unit.Tag} hit for {applied:0.##} and not damaged";
                    continue;
                }
                double expected = Math.Min(unit.Kind == BattleUnitKind.Land ? 1 : WeaponExchange.MaxCarried, (unit.StartDamage + applied) / unit.Capacity);
                if (Math.Abs(expected - share) > Epsilon)
                    return $"{unit.Tag} damaged {share:0.####}, its lines add up to {expected:0.####}";
            }
            var wing = lost.Select(e => Units[e.Unit]).Where(u => u.Virtual).ToList();
            if (wing.Count != outcome.AircraftLost)
                return $"{outcome.AircraftLost} wing aircraft lost, {wing.Count} in the log";
            foreach (var group in outcome.AirWingLost.GroupBy(l => (l.CarrierTag, l.UnitIni)))
                if (wing.Count(u => u.CarrierTag == group.Key.CarrierTag && u.UnitIni == group.Key.UnitIni) != group.Count())
                    return $"{group.Count()} {group.Key.UnitIni} of {group.Key.CarrierTag} lost, {wing.Count(u => u.CarrierTag == group.Key.CarrierTag && u.UnitIni == group.Key.UnitIni)} in the log";
            var logged = new Dictionary<(string Tag, string Ammo), int>();
            foreach (LogSalvo salvo in Salvos.Where(s => s.Shooter >= 0 && !Units[s.Shooter].Virtual && s.Rounds > 0))
            {
                var key = (Units[salvo.Shooter].Tag, salvo.Weapon);
                logged[key] = (logged.TryGetValue(key, out int n) ? n : 0) + salvo.Rounds;
            }
            foreach (var (tag, weapons) in fired ?? outcome.Fired)
                foreach (var (ammo, rounds) in weapons)
                    if ((logged.TryGetValue((tag, ammo), out int n) ? n : 0) != rounds)
                        return $"{tag} fired {rounds} {ammo}, {n} in the log";
            foreach (var ((tag, ammo), rounds) in logged)
                if (!((fired ?? outcome.Fired).TryGetValue(tag, out var weapons) && weapons.ContainsKey(ammo)))
                    return $"{tag}: {rounds} {ammo} in the log, none fired";
            foreach (LogSalvo salvo in Salvos)
            {
                int accounted = salvo.Results.Sum(r => r.Count);
                // (A defence salvo's rounds each stop one thing or miss; an attack's each hit, miss or are stopped. A CIWS fires nothing
                // counted: a line for each kill alone.)
                if (salvo.Weapon != CiwsKey && salvo.Phase != LogPhase.InFlight && accounted != salvo.Rounds)
                    return $"a salvo of {salvo.Rounds} {salvo.Weapon} with {accounted} rounds accounted for";
            }
            return null;
        }

        // (0.26, auto-resolve step 5; invariant I4: "nothing fired at an undetected unit, except at a submarine's datum after it fires")
        // Null when every round of an attack or of a defence at a raider that hit a unit was fired by a side holding a contact on it in
        // that band (DetectedBy), else the first breach. (The datum exception is never taken: a submarine's datum raises the chance it is
        // found, +10 points, it is never fired at blind. A round that missed has no target in the log, so the check is of the hits.)
        public string CheckDetection()
        {
            foreach (LogSalvo salvo in Salvos.Where(s => s.Shooter >= 0 && s.Band != InFlightBand && s.Phase != LogPhase.MissileDefence))
                foreach (LogRound round in salvo.Results.Where(r => r.Fate == RoundFate.Hit && r.Target >= 0))
                    if (!DetectedBy(round.Target, salvo.Band))
                        return $"{Units[salvo.Shooter].UnitIni} hit {Units[round.Target].Tag ?? Units[round.Target].UnitIni} with {salvo.Weapon} in band {salvo.Band}, undetected";
            return null;
        }

        // Whether the other side held a contact on a unit in a band: its last Detected or ContactLost event up to that band, in order.
        public bool DetectedBy(int unit, int band)
        {
            bool seen = false;
            foreach (LogEvent e in Events.Where(e => e.Unit == unit && e.Band <= band))
                if (e.Kind == LogEventKind.Detected)
                    seen = true;
                else if (e.Kind == LogEventKind.ContactLost)
                    seen = false;
            return seen;
        }

        // The Power of the hits applied to a unit up to a band (InFlightBand first, then the bands in order).
        private double Applied(int unit, int uptoBand) =>
            Salvos.Where(s => s.Band <= uptoBand).SelectMany(s => s.Results).Where(r => r.Fate == RoundFate.Hit && r.Target == unit).Sum(r => r.Power);
    }
}
