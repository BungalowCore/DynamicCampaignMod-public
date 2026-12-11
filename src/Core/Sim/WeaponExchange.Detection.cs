using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve step 5: detection first) The
    // exchange's detection step. Each band begins with it, for both sides (Sight.Step); a unit can be fired at only once its side holds a
    // contact on it, shared within the side (1985 data links), and a contact is held only while something of the side still sees it
    // (its spotter shot down: lost from the next band; missiles already on their way fly on). The ranges are the campaign map's own
    // (Intel/SensorProfile, picked as the map picks them: Intel/Detection.ShipSensors, FlightSensors), so map and auto-resolve agree; the
    // map itself is unchanged. ((Rework O1) No longer: the map sees by each unit's real sensors, the exchange keeps these
    // flat tables (Detection.FlatShipSensors, FlatFlightSensors); the two differ on purpose until a later pass.) The band's range (BandNm)
    // is the distance between the sides. A unit of a group a
    // raid was sent at on a fresh campaign contact (BattleUnit.Tracked, Battles.MarkTracks: under an hour old) is seen by the raid's side in
    // the first band fought, whatever its sensors. Otherwise a unit is seen:
    // - ashore: always (a base's defences stand where the campaign knows them);
    // - a ship: by a radiating unit of the side whose surface range reaches (ships 70, a carrier group, an AEW aircraft or an MPA 200,
    //   any other aircraft 50, a submarine's own 50 by its passive sonar and periscope, a base's 100); by ESM, when it radiates itself,
    //   at EsmFactor x its own range (a ship 225: its air search radar's 150: 1.5 x its SensorProfile range); by eye at
    //   VisualNm (12, the short band) and nearer; and the band after it fires a weapon at the side (its launch gives it away);
    // - an aircraft: by a radiating unit's air range (ships 150, an AEW 200, fighters 50); a low flyer (a helicopter, an attack type
    //   striking: Bomber, not HeavyBomber nor MPA, an A-6, A-7, F/A-18, Su-24, Su-17, Harrier) by ships and units ashore only at 12 nm
    //   unless the side has an AEW aircraft up; by ESM when it radiates (AEW aircraft and fighters); by eye at 12 nm;
    // - a submarine: only by ASW hunters (our ASW rating 3 or more, UnitRatings: hull alone for a ship, its loadout for an aircraft),
    //   ships' and submarines' sonar only in the 12 and 3 nm bands (ShipSonarNm), ASW aircraft and helicopters at 50 nm (AirSonarNm),
    //   each hunter in reach finding it a band with its NoiseChance (+DatumBonus the band after it fired), one roll a band for all of
    //   them (1 - the product of their misses); a diesel boat snorkelling found besides by radar or ESM (a ship or an aircraft of the
    //   side whose surface range reaches) at SnorkelChance a band, until found or attacked (then down on its batteries: Unit.Submerged).
    //   Held while a hunter is in reach; else found again or lost.
    // EMCON: a unit radiates or is silent. A submarine is always quiet, a unit ashore always radiates, an aircraft radiates when it is
    // an AEW aircraft or a fighter; a ship by BattleUnit.Silent (an AI unit's by its doctrine, BattleOrders.Silent; none given, the
    // player's silent, the AI's radiating). A silent ship sees ships and aircraft by ESM and by eye only. A silent group (its task force,
    // else its side's units of no group) switches its radars on (RadarsOn in the log), radiating from then on and seeing at its own
    // range, when it is detected (at once, the band's step taken again), when it fires or is attacked from the air (a raid or missiles
    // on their way at it: from the next band), and when its side has found nothing passively by the short band (it searches actively).
    // "Shoots first" (one free band) A side that opens fire in a band on an enemy that held no track on any of it before that
    // band gets the whole band: the enemy fires nothing in it but its defence (SAMs, guns, CIWS, and its fighters at the side's
    // strikers), when the shooters are ships silent as the band began, unseen by that radiating enemy in the band (an ESM fix;
    // cancelled when the enemy detects them in that same band, a fresh campaign track included). Both at once:
    // neither. A submarine's surprise is its own attack only: unfound, nothing is fired at it that band. A battle continued after being
    // left early (`continued`) carries its contacts over and has no free band. Weather (Conditions, the battle's own: Sim/Weather): fog
    // cuts the detection of aircraft and the eye by FogCut (a third); sea state 5-6 cuts sonar, snorkel spotting and the detection of
    // small craft by SeaCut (a third), sea state 7+ or a typhoon by StormCut (a half) and keeps helicopters on their decks; sea state 8+
    // or a typhoon keeps every deck's aircraft aboard (launches only: flights in the air fight on).
    internal static partial class WeaponExchange
    {
        public const double VisualNm = ShortNm, EsmFactor = 1.5, ShipSonarNm = ShortNm, AirSonarNm = SensorProfile.SonarNm;
        // ((0.26, auto-resolve 10c) A sonobuoy pattern's search reach round where it is laid: the game's buoys hear 4 km
        // (SSQ-41 LOFAR, SSQ-47) to 10 km (SSQ-53 DIFAR, sensors.ini PassiveRange), BuoyPattern 8 of them laid about two ranges apart round the
        // point: about 10 nm. (Before: AirSonarNm, 50 nm round its ships.)
        public const double BuoyPatternNm = 10, KmPerNm = 1.852;
        // (A base chance of 20 % a band for each ASW hunter within sonar range, with a strong spread by BaseNoise: Kilo about
        // 10 %, Los Angeles 13, Victor III 20, Foxtrot 30, Romeo 40) NoiseChance: HuntChance at ReferenceNoise (130 dB, the Victor III),
        // doubled every NoiseDoublingDb louder, halved every 10 quieter, between MinFind and MaxFind: Kilo (120 dB) 10 %, Los Angeles (124)
        // 13.2 %, Victor III (130) 20 %, Foxtrot (134) 26.4 %, the 1972 Romeo wp_ss_romeo (136) 30.3 %, the 1985 campaigns' Romeo
        // plan_ss_romeo (140) 40 %. (A least-squares fit of log2 through the five anchors gives 9.7 dB a doubling: 10 kept.) A hull whose
        // BaseNoise wasn't read (a test's catalogue) at the reference.
        public const double HuntChance = 0.20, ReferenceNoise = 130, NoiseDoublingDb = 10, MinFind = 0.02, MaxFind = 0.8;
        // +10 points on each hunter's chance the band after a submarine fires (a datum); a snorkelling diesel boat (Foxtrot,
        // Romeo, Kilo: not nuclear) found by radar or ESM about one band in three.
        public const double DatumBonus = 0.10, SnorkelChance = 1.0 / 3;
        // Weather (moderate): fog or sea state 5-6 cut what they affect by about a third, sea state 7+ or a typhoon by half.
        public const double FogCut = 2.0 / 3, SeaCut = 2.0 / 3, StormCut = 0.5;
        public const int RoughSea = 5, HeavySea = 7, DeckSea = 8;
        // A small craft (its detection cut in heavy seas): under this displacement (t): patrol boats and missile boats, not frigates.
        public const double SmallCraftT = 1000;
        // A spotter (WeaponExchange.Leave): an aircraft that sees ships this far or farther (AEW, MPA, recon and ASW aircraft).
        public const double SpotterNm = 100;

        // A submarine's chance to be found by one hunter in a band (before the datum and the weather), from its [SensorData] BaseNoise.
        public static double NoiseChance(double? baseNoise) =>
            Math.Max(MinFind, Math.Min(MaxFind, HuntChance * Math.Pow(2, ((baseNoise ?? ReferenceNoise) - ReferenceNoise) / NoiseDoublingDb)));

        // The chance `hunters` in reach find a submarine in a band: each its NoiseChance (`noise`), DatumBonus more the band after it fired
        // (`datum`), at most MaxFind, times the sea's cut (`sea`), one roll for all (1 - the product of their misses).
        public static double FindChance(double noise, bool datum, double sea, int hunters) =>
            hunters <= 0 ? 0 : 1 - Math.Pow(1 - Math.Min(MaxFind, noise + (datum ? DatumBonus : 0)) * sea, hunters);

        // The battle's weather as the detection step reads it (BattlePlan.Weather; none: calm).
        private readonly struct Conditions
        {
            public readonly bool Fog, Rough, Heavy, DecksClosed;

            private Conditions(bool fog, bool rough, bool heavy, bool decksClosed)
            {
                Fog = fog;
                Rough = rough;
                Heavy = heavy;
                DecksClosed = decksClosed;
            }

            public static Conditions Of(BattleWeather w) => w == null ? default
                : new Conditions(w.Fog, w.SeaState >= RoughSea && w.SeaState < HeavySea && !w.Typhoon, w.SeaState >= HeavySea || w.Typhoon, w.SeaState >= DeckSea || w.Typhoon);

            // Sonar, snorkel spotting, small craft: cut by heavy seas.
            public double Sea => Heavy ? StormCut : Rough ? SeaCut : 1;
            // The detection of aircraft and the eye: cut by fog.
            public double Air => Fog ? FogCut : 1;
            public bool HelicoptersDown => Heavy;

            // An aircraft the weather keeps on its deck: one a ship would launch (an air wing's or a destroyer's, Unit.Virtual, not one in
            // flight in a battle left), a helicopter in sea state 7+ or a typhoon, any in sea state 8+ or a typhoon. (Closed
            // decks stop launches only.) Flights already in the air, the plan's own or read in flight, fight on.
            public bool Grounded(Unit aircraft) => Grounds(aircraft.Helicopter, aircraft.Virtual && !aircraft.Aloft);

            public bool Grounds(bool helicopter, bool launched) => launched && (HelicoptersDown && helicopter || DecksClosed);
        }

        // Whether the weather keeps an aircraft on its deck (Conditions.Grounded): a helicopter or not, one a ship would launch.
        public static bool Grounded(BattleWeather weather, bool helicopter, bool launched) => Conditions.Of(weather).Grounds(helicopter, launched);

        // Each unit's sensors, EMCON and what makes it a hunter or quarry, once before the first band.
        // (`continued`: the rest of a battle played in part, BattleExit.Settle: no EMCON rule imposed, a ship radiating unless its own
        // BattleUnit.Silent says otherwise, since the played part's radars aren't read back.)
        private static void Sensors(List<Unit> all, BattlePlan plan, IUnitCatalog catalog, Conditions weather, bool continued = false)
        {
            string player = plan.Engagement.PlayerSideId;
            foreach (Unit unit in all)
            {
                // (Its EMCON group: its task force or battle group; units of none, its side's as one.)
                unit.Group = unit.Battle?.TaskForce?.Id ?? unit.Battle?.GroupId ?? 0;
                switch (unit.Kind)
                {
                    case Kind.Land:
                        unit.Sensor = unit.Battle?.RadarOut == true ? SensorProfile.BaseRadarOut : SensorProfile.Base;
                        break;
                    case Kind.Aircraft:
                    {
                        string ini = unit.Virtual ? unit.AircraftIni : unit.Battle.UnitIni;
                        AircraftSpec spec = string.IsNullOrEmpty(ini) ? new AircraftSpec() : catalog.Aircraft(ini);
                        string loadout = unit.Loadout?.Name ?? unit.Battle?.LoadoutName;
                        // ((Rework O1: the auto-resolve keeps the flat tables) The flat tables as before O1, not the map's real
                        // sensors: map and auto-resolve differ on purpose until a later pass; its tests and approved benchmarks unchanged.)
                        unit.Sensor = Detection.FlatFlightSensors(spec, loadout, unit.Battle?.Tanker == true);
                        unit.Aew = Detection.Aew(spec, loadout);
                        bool Is(string role) => spec.Roles.Any(r => r.Equals(role, StringComparison.OrdinalIgnoreCase));
                        // (Not a reconnaissance bomber either: a MiG-25RB flies high.)
                        unit.AttackType = Is("Bomber") && !Is("HeavyBomber") && !Is("MPA") && !Is("Recon");
                        int asw = unit.Loadout != null ? Ratings.Aircraft(catalog, spec, unit.Loadout).Asw : Is("ASW") && unit.Magazine.Any(w => w.Value > 0) ? Ratings.RoleLeast : 0;
                        unit.Hunter = asw >= Ratings.RoleLeast;
                        unit.HuntNm = AirSonarNm;
                        // ((0.26, auto-resolve step 8: sonobuoys are the search) Without a dipping sonar it finds a submarine only
                        // with its sonobuoys: Hunt. A hand-made spec, whose sensors weren't read, searches as before.)
                        unit.BuoySearch = spec.Sensors.Count > 0 && !spec.Sensors.Any(s => string.Equals(s.Kind, "Sonar", StringComparison.OrdinalIgnoreCase)
                                                                 && string.Equals(s.Type, "Dipping", StringComparison.OrdinalIgnoreCase));
                        // ((0.26, auto-resolve 10c: no attack on a sub from a range it could not have been detected at) Its own
                        // search reach round where it is (its group's screen, or the datum it flew to: FlyToDatums), from the game data: a
                        // dipping sonar's range (its sensors.ini Active/PassiveRange: an SH-3H's AQS-13E 20 km, 10.8 nm); a sonobuoy search
                        // BuoyPatternNm; a hand-made spec (no sensors read) AirSonarNm round its ships, as before.)
                        double dipKm = spec.Sensors.Where(s => string.Equals(s.Kind, "Sonar", StringComparison.OrdinalIgnoreCase) && string.Equals(s.Type, "Dipping", StringComparison.OrdinalIgnoreCase))
                            .Select(s => Math.Max(s.ActiveKm ?? 0, s.PassiveKm ?? 0)).DefaultIfEmpty(0).Max();
                        unit.HuntNm = spec.Sensors.Count == 0 ? AirSonarNm : dipKm > 0 ? dipKm / KmPerNm : BuoyPatternNm;
                        unit.Dipping = dipKm > 0;
                        break;
                    }
                    default:
                    {
                        ShipSpec spec = catalog.Ship(unit.Battle.UnitIni);
                        bool sub = unit.Kind == Kind.Submarine;
                        // ((Rework O1) The flat tables, as an aircraft's above: map and auto-resolve differ on purpose until a later pass.)
                        unit.Sensor = !sub && weather.DecksClosed && spec.HasRole("Carrier") ? SensorProfile.Ship : Detection.FlatShipSensors(spec, sub);
                        // (A carrier's 200 nm are her air group's eyes, the map's "as an AWACS" (SensorProfile.Carrier, 0.20): her E-2C up,
                        // which radiates and sees whatever the ships' EMCON, and counts as an AEW aircraft up. Not with her decks closed.)
                        unit.Aew = !sub && !weather.DecksClosed && spec.HasRole("Carrier");
                        unit.Silent = sub || (unit.Battle.Silent ?? (!continued && unit.SideId == player));
                        unit.Hunter = !spec.Merchant && !Ratings.Merchant(spec) && UnitRatings.HullOnly(catalog, spec.IniName, unit.Battle.Hull?.Loadout).Asw >= Ratings.RoleLeast;
                        unit.HuntNm = ShipSonarNm;
                        unit.Small = !sub && spec.DisplacementT > 0 && spec.DisplacementT < SmallCraftT;
                        if (sub)
                        {
                            unit.Noise = NoiseChance(spec.Facts?.BaseNoise);
                            unit.Diesel = !spec.Nuclear;
                        }
                        break;
                    }
                }
            }
        }

        // What each side sees, band by band, and its EMCON (see the class comment above). Index 0 the player's side, 1 the enemy's.
        private sealed class Sight
        {
            private readonly List<Unit> _all;
            private readonly string _player;
            private readonly Conditions _weather;
            private readonly Recorder _log;
            private readonly Func<string, WeaponSpec> _spec;
            // Contacts held this band; ever held before it (the free band's test); submarines held (by sonar or a snorkel sighting).
            private readonly HashSet<Unit>[] _seen = { new HashSet<Unit>(), new HashSet<Unit>() };
            private readonly HashSet<Unit>[] _ever = { new HashSet<Unit>(), new HashSet<Unit>() };
            private readonly HashSet<Unit>[] _subs = { new HashSet<Unit>(), new HashSet<Unit>() };
            private readonly bool[] _holds = new bool[2];
            // ((0.26, auto-resolve 10c: find, fly over, drop) Each ASW aircraft's submarine held this band by its own
            // sensors (its sonobuoys, its dipping sonar, its MAD: one of the hunters in reach that found it or hold it, Hunt): Localized.)
            private readonly Dictionary<Unit, List<Unit>> _localized = new Dictionary<Unit, List<Unit>>();
            private readonly List<Unit>[] _viewers = { new List<Unit>(), new List<Unit>() };
            private readonly bool[] _aew = new bool[2];
            // ((0.26, step 6) The band's place among those fought (what FiredBand counts in) and its key in the log; where everyone is.)
            private int _key, _round;
            private double _range;
            private readonly Geometry _geo;
            // (Step 5) The rest of a battle played in part (BattleExit.Settle): the played part's contacts carried
            // over (every unit of the other side held throughout; a submarine while a hunter is in reach), and no free band.
            private readonly bool _continued;

            public Sight(List<Unit> all, string player, Conditions weather, Recorder log, Func<string, WeaponSpec> spec, Geometry geo, bool continued = false)
            {
                _geo = geo;
                _continued = continued;
                _all = all;
                _player = player;
                _weather = weather;
                _log = log;
                _spec = spec;
                if (continued)
                    for (int v = 0; v < 2; v++)
                        _subs[v].UnionWith(all.Where(u => u.Kind == Kind.Submarine && SideOf(u) != v));
            }

            private int SideOf(Unit u) => u.SideId == _player ? 0 : 1;

            private static int Index(bool ours) => ours ? 0 : 1;

            // Whether the side (`ours`: the player's) holds a contact on a unit this band.
            public bool Sees(bool ours, Unit unit) => _seen[Index(ours)].Contains(unit);

            // Whether the side is held by the other's free band this band (it fires nothing at it).
            public bool Holds(bool ours) => _holds[Index(ours)];

            // Whether a unit radiates: ashore always, a submarine never, an aircraft an AEW one or a fighter, a ship unless silent.
            private bool Radiates(Unit u) => u.Kind switch
            {
                Kind.Land => true,
                Kind.Submarine => false,
                Kind.Aircraft => u.Aew || Fighter(u, _spec),
                _ => !u.Silent || u.Aew,
            };

            // Whether its own sensors look actively (a silent ship's don't: ESM and the eye only, a carrier's air group aside); a
            // submarine's are passive anyway.
            private static bool Looks(Unit u) => u.Kind != Kind.Ship || !u.Silent || u.Aew;

            // A low flyer: a helicopter, or an attack type on a strike (coming in, or going home from it).
            private bool Low(Unit u) => u.Kind == Kind.Aircraft && (u.Helicopter || u.AttackType && (u.Struck || Striker(u, _spec)));

            private static double Emits(Unit u) => Math.Max(u.Sensor.SurfaceNm, u.Sensor.AirNm);

            // The band's detection step.
            // ((0.26, step 6) `round`: the band's place among those fought; `key`: its key in the log.)
            public void Step(int round, int key, double range, Random rng)
            {
                _key = key;
                _round = round;
                _range = range;
                for (int v = 0; v < 2; v++)
                {
                    _viewers[v].Clear();
                    _viewers[v].AddRange(In(_all, round).Where(u => SideOf(u) == v));
                }
                foreach (Unit u in _all)
                    u.SilentAtStart = u.Silent;
                bool[] radiating = { _viewers[0].Any(Radiates), _viewers[1].Any(Radiates) };
                _localized.Clear();
                // Submarines: rolled once a band.
                for (int v = 0; v < 2; v++)
                    Hunt(v, rng);
                var seen = new[] { See(0), See(1) };
                // (What each side found before any radar was switched on this band: the free band's shooters fire on that alone.)
                var passive = new[] { seen[0], seen[1] };
                // EMCON: a silent group detected switches on; a side that has found nothing passively by the short band searches actively.
                bool switched = false;
                for (int v = 0; v < 2; v++)
                {
                    foreach (Unit u in _viewers[v].Where(u => u.Kind == Kind.Ship && u.Silent && seen[1 - v].Contains(u)).ToList())
                        switched |= On(u);
                    if (range <= ShortNm && seen[v].Count == 0)
                        foreach (Unit u in _viewers[v].Where(u => u.Kind == Kind.Ship && u.Silent).ToList())
                            switched |= On(u);
                }
                if (switched)
                    seen = new[] { See(0), See(1) };
                // ((0.26, auto-resolve step 7, rule 3a) A ship broken off that the side held is held still as it sails away: an undetected
                // submarine of the side keeps attacking it while it can catch it. One out of the fight is no contact gained or lost.)
                for (int v = 0; v < 2; v++)
                    foreach (Unit u in _seen[v].Where(u => u.Broke && !u.Down && u.Kind == Kind.Ship))
                        seen[v].Add(u);
                // The log: contacts gained (a ship, a unit ashore or an aircraft identified within the short band; a submarine stays an
                // unidentified contact) and lost.
                for (int v = 0; v < 2; v++)
                {
                    foreach (Unit u in seen[v].Where(u => !_seen[v].Contains(u)))
                    {
                        _log.Log.Event(_key, LogEventKind.Detected, u.LogId, range <= ShortNm && u.Kind != Kind.Submarine ? 2 : 1);
                        // (A diesel boat found stays down on its batteries: no more snorkelling.)
                        if (u.Kind == Kind.Submarine)
                            u.Submerged = true;
                    }
                    foreach (Unit u in _seen[v].Where(u => !seen[v].Contains(u) && !u.Down && !u.Left && !u.Broke))
                        _log.Log.Event(_key, LogEventKind.ContactLost, u.LogId);
                }
                // The free band: a silent group that opens fire unseen on an enemy that held no track on it before this band.
                // ((b) A submarine's surprise is its own attack only, the target unable to counter-attack it
                // that band since it isn't found, the rest fought normally: no free band of its own; (d) the free band is cancelled when the
                // radiating enemy detects the silent group in that same band: then both fire normally.) Never in a battle continued.
                for (int e = 0; e < 2; e++)
                {
                    int s = 1 - e;
                    _holds[e] = false;
                    // ((0.26, auto-resolve step 7) Nor in a parting band: no free band while anyone is leaving.)
                    if (_continued || !radiating[e] || _ever[e].Any(u => SideOf(u) == s) || seen[s].Count == 0 || _all.Any(u => u.Leaving && !u.Down))
                        continue;
                    // (The shooters from silence: the side's ships silent as the band began and still unseen by the enemy, on what they
                    // found before switching anything on (an ESM fix, or the eye). Its fighters, which radiate, give no free band; nor does a
                    // silent group that sees only because it was found and switched on, nor a fresh campaign track on it (Tracked: seen).)
                    List<Unit> silent = _viewers[s].Where(u => u.Kind == Kind.Ship && u.SilentAtStart && !seen[e].Contains(u)).ToList();
                    _holds[e] = silent.Count > 0 && OpensFire(silent, passive[s], range, round);
                }
                if (_holds[0] && _holds[1])
                    _holds[0] = _holds[1] = false;
                for (int v = 0; v < 2; v++)
                {
                    _seen[v] = seen[v];
                    _ever[v].UnionWith(seen[v]);
                }
            }

            // Its radars on, and its group's (once): logged.
            // ((0.26, battle viewer: the player's order holds) Never a ship the player ordered silent (Unit.HeldSilent):
            // it stays silent, seen or not, until he switches it on; the rule is for groups without a player's order.)
            private bool On(Unit unit)
            {
                if (!unit.Silent || unit.Kind != Kind.Ship || unit.HeldSilent)
                    return false;
                bool any = false;
                foreach (Unit u in _all.Where(u => u.Kind == Kind.Ship && u.Silent && !u.HeldSilent && u.SideId == unit.SideId && u.Group == unit.Group && !u.Down))
                {
                    u.Silent = false;
                    any = true;
                    _log.Log.Event(_key, LogEventKind.RadarsOn, u.LogId);
                }
                return any;
            }

            // After the band: silent groups that fired or were attacked from the air switch on (radiating from the next band).
            public void AfterBand(int round)
            {
                foreach (Unit u in _all.Where(u => u.Kind == Kind.Ship && u.Silent && !u.Down && (u.FiredBand == round || u.AttackedBand == round)).ToList())
                    On(u);
            }

            // The submarines side `v` holds this band: kept while a hunter is in reach, else rolled for (each hunter's chance, the
            // datum, the sea; a diesel's snorkel).
            // ((0.26, step 6) Each hunter at its own distance to the boat, Geometry.Nm.)
            private void Hunt(int v, Random rng)
            {
                double sea = _weather.Sea;
                var held = new HashSet<Unit>();
                foreach (Unit sub in _viewers[1 - v].Where(u => u.Kind == Kind.Submarine))
                {
                    List<Unit> hunters = _viewers[v].Where(h => h.Hunter && _geo.Nm(h, sub) <= h.HuntNm + 1e-9).ToList();
                    if (_subs[v].Contains(sub) && hunters.Count > 0)
                    {
                        held.Add(sub);
                        Localize(hunters, sub);
                        continue;
                    }
                    // ((0.26, auto-resolve step 8: an ASW aircraft finds submarines by dropping sonobuoys: each search band uses a
                    // pattern of its buoys; with no buoys left it cannot find a submarine; helicopters with dipping sonar don't need buoys)
                    // An aircraft searching without a dipping sonar (BuoySearch) lays BuoyPattern of its sonobuoys (fewer if that is all it
                    // has) once in each band it searches; with none aboard it finds nothing (it still holds a contact its buoys made).)
                    hunters = hunters.Where(h => !(h.Kind == Kind.Aircraft && h.BuoySearch) || LayBuoys(h)).ToList();
                    bool found = hunters.Count > 0 && rng.NextDouble() < FindChance(sub.Noise, sub.FiredBand == _round - 1, sea, hunters.Count);
                    if (found)
                        Localize(hunters, sub);
                    // (A diesel boat snorkels about one band in three, until it has been found or
                    // attacked: then it stays down on its batteries for the rest of the battle (Unit.Submerged).)
                    if (!found && sub.Diesel && !sub.Submerged && sub.AttackedBand < 0 && _viewers[v].Any(u => (u.Kind == Kind.Ship || u.Kind == Kind.Aircraft) && u.Sensor.SurfaceNm >= _geo.Nm(u, sub) - 1e-9))
                        found = rng.NextDouble() < SnorkelChance * sea;
                    if (found)
                        held.Add(sub);
                }
                _subs[v] = held;
            }

            // ((0.26, auto-resolve 10c) The aircraft among `hunters` hold `sub` with their own sensors this band (each
            // submarine they found or hold, in the order found); a snorkel sighting by radar is its side's contact only.)
            private void Localize(List<Unit> hunters, Unit sub)
            {
                foreach (Unit h in hunters)
                    if (h.Kind == Kind.Aircraft)
                    {
                        if (!_localized.TryGetValue(h, out List<Unit> subs))
                            _localized[h] = subs = new List<Unit>();
                        subs.Add(sub);
                    }
            }

            // The submarines an ASW aircraft holds with its own sensors this band (empty: none).
            public IReadOnlyList<Unit> Localized(Unit aircraft) => _localized.TryGetValue(aircraft, out List<Unit> subs) ? subs : (IReadOnlyList<Unit>)Array.Empty<Unit>();

            // (Step 8) Whether a buoy-searching aircraft has its pattern down this band: laid now (BuoyPattern of its sonobuoys, the biggest
            // stock first, off its magazine: not counted as fired at the enemy, no datum nor give-away) or earlier in the band; false with none.
            private bool LayBuoys(Unit aircraft)
            {
                if (aircraft.BuoyBand == _round)
                    return true;
                List<string> buoys = aircraft.Magazine.Where(m => m.Value > 0 && _spec(m.Key)?.Category == AmmoCategory.Sonobuoy)
                    .OrderByDescending(m => m.Value).ThenBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Key).ToList();
                if (buoys.Count == 0)
                    return false;
                int left = BuoyPattern;
                foreach (string key in buoys)
                {
                    int take = Math.Min(left, aircraft.Magazine[key]);
                    aircraft.Magazine[key] -= take;
                    left -= take;
                    if (left <= 0)
                        break;
                }
                aircraft.BuoyBand = _round;
                return true;
            }

            // What side `v` sees at `nm`: its submarines held, and every other enemy unit its sensors reach.
            private HashSet<Unit> See(int v)
            {
                _aew[v] = _viewers[v].Any(u => u.Aew);
                var seen = new HashSet<Unit>(_subs[v]);
                // (A fresh campaign track a raid was sent on, BattleUnit.Tracked: held in the first band fought,
                // whatever the sensors; then as they see it.)
                foreach (Unit target in _viewers[1 - v].Where(u => u.Kind != Kind.Submarine))
                    if (_viewers[v].Count > 0 && (_continued || _round == 0 && target.Battle?.Tracked == true) || Reaches(v, target, u => _geo.Nm(u, target)))
                        seen.Add(target);
                return seen;
            }

            // (0.26, auto-resolve step 6, the opening band) What each side would see at the band's start (its submarines aside), with no roll
            // and nothing logged: Resolve.Opens.
            public HashSet<Unit>[] Peek(double range)
            {
                _round = 0;
                _range = range;
                for (int v = 0; v < 2; v++)
                {
                    _viewers[v].Clear();
                    _viewers[v].AddRange(In(_all, 0).Where(u => SideOf(u) == v));
                }
                return new[] { See(0), See(1) };
            }

            // Whether side `v`'s sensors reach a ship, an aircraft or a unit ashore (no roll). ((0.26, step 6) Each viewer at its own distance
            // from it, `nm` (Geometry.Nm; a raider's from where it lets go): before, the band's range for all.)
            private bool Reaches(int v, Unit target, Func<Unit, double> nm)
            {
                List<Unit> viewers = _viewers[v];
                if (viewers.Count == 0)
                    return false;
                if (target.Kind == Kind.Land)
                    return true;
                double nearest = viewers.Min(nm) - 1e-9;
                // ESM on a radiating unit; a launch the band before gives the shooter away.
                if (Radiates(target) && EsmFactor * Emits(target) >= nearest || target.FiredBand == _round - 1)
                    return true;
                if (target.Kind == Kind.Aircraft)
                {
                    bool low = Low(target) && !_aew[v];
                    foreach (Unit u in viewers)
                    {
                        // ((0.26, auto-resolve step 7b: like the game) Escort jammers over it cut a radar's reach to
                        // the game's burn-through range (WeaponExchange.JammedReach); the eye's not: the fallback below.)
                        double reach = Looks(u) ? JammedReach(u, target, u.Sensor.AirNm) : VisualNm;
                        if (low && u.Surface)
                            reach = Math.Min(reach, ShortNm);
                        if (reach * _weather.Air >= nm(u) - 1e-9)
                            return true;
                    }
                    return VisualNm * _weather.Air >= nearest;
                }
                double small = target.Small ? _weather.Sea : 1;
                foreach (Unit u in viewers)
                    if (Looks(u) && u.Sensor.SurfaceNm * small >= nm(u) - 1e-9)
                        return true;
                return VisualNm * _weather.Air * small >= nearest;
            }

            // A raider coming in, as its target's side sees it where it lets go (`release` nm from `target`): seen there (a contact gained,
            // logged), or already held; the SAMs fire only then. ((0.26, step 6) Each viewer at its own distance from that point:
            // Geometry.RaiderNm.)
            public bool SeesRaider(Unit striker, Unit target, double release)
            {
                int v = 1 - SideOf(striker);
                if (_seen[v].Contains(striker))
                    return true;
                if (!Reaches(v, striker, u => _geo.RaiderNm(u, striker, target, release)))
                    return false;
                Spot(striker, release);
                return true;
            }

            // A raider over its target: seen there (by eye), a contact gained and logged.
            public void Spot(Unit striker, double release)
            {
                int v = 1 - SideOf(striker);
                if (_seen[v].Add(striker))
                {
                    _ever[v].Add(striker);
                    _log.Log.Event(_key, LogEventKind.Detected, striker.LogId, release <= ShortNm ? 2 : 1);
                }
            }

            // Whether `shooters` can open fire in the band (`range` nm) on what their side sees (`targets`): a missile, a strike, an
            // air-to-air missile, a torpedo, a gun or an anti-submarine weapon that reaches one of them, as the band's phases would fire.
            // ((0.26, step 6) Each at its own distance from each target, Geometry.Nm, torpedoes and guns in any band they reach.)
            private bool OpensFire(IEnumerable<Unit> shooters, HashSet<Unit> targets, double range, int round)
            {
                Func<string, WeaponSpec> spec = _spec;
                bool InReach(WeaponSpec w, Unit s, Unit t) => w.RangeNm >= _geo.Nm(s, t) - 1e-9 && w.MinRangeNm <= _geo.Nm(s, t) + 1e-9;
                foreach (Unit s in shooters)
                {
                    if (s.Kind == Kind.Aircraft)
                    {
                        if (!s.Struck && targets.Any(t => t.Surface && s.Magazine.Any(w => w.Value > 0 && Strike(spec(w.Key)) && May(s, spec(w.Key), t))))
                            return true;
                        if (targets.Any(t => t.Kind == Kind.Aircraft) && Best(s, spec, w => AirToAir(w, range)) != null)
                            return true;
                        if (targets.Any(t => t.Kind == Kind.Submarine) && Has(s, spec, w => w.AswWeapon))
                            return true;
                        continue;
                    }
                    if (targets.Any(t => t.Surface && Has(s, spec, w => w.Missile && w.PrimaryAsuw && InReach(w, s, t) && Hits(w, t))))
                        return true;
                    if (s.Kind != Kind.Land && targets.Any(t => t.Kind == Kind.Ship && Has(s, spec, w => w.Asuw && w.Category == AmmoCategory.Torpedo && w.RangeNm >= _geo.Nm(s, t) - 1e-9)))
                        return true;
                    if (s.Kind != Kind.Submarine && targets.Any(t => t.Surface && Has(s, spec, w => w.Category == AmmoCategory.Gun && w.RangeNm >= _geo.Nm(s, t) - 1e-9 && Hits(w, t))))
                        return true;
                    if (s.Kind != Kind.Land && targets.Any(t => t.Kind == Kind.Submarine && Has(s, spec, w => w.AswWeapon && (range <= 3 || w.RangeNm >= _geo.Nm(s, t) - 1e-9))))
                        return true;
                }
                return false;
            }
        }
    }
}
