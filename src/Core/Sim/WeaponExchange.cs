using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Auto-resolve as a weapon exchange (0.17): the battle is fought in range bands as the two sides close
    // (BandNm: long, medium, short, close; a band a round of AutoResolve.RoundHours), each unit firing only weapons that
    // can reach and can hit what is actually there (WeaponSpec: its file's target types; a ship takes anti-ship weapons,
    // a unit ashore land-attack ones: Hits), from what it really carries (its magazines, its loadout or its flight's share
    // of what is left, less what it fired in a battle fought in part), its rounds counted as fired:
    // - air combat first, both sides at once: aircraft with air-to-air missiles (AamShots a band, Pk) against the
    //   enemy's aircraft, strikers first; those shot down strike nothing;
    // - strikes: aircraft with weapons made to hit ships or targets ashore (Strike: TargetType ASuW, so not an
    //   anti-submarine aircraft's torpedoes) attack once, in the first band fought. The target group's SAMs whose range reaches
    //   past where they let go (ReleaseNm: since 0.23 a stand-off missile from 80 % of its range) engage them first (each
    //   ship SamShotsPerChannel shots for each of its SamChannels (0.26: its SAMs' fire-control channels), from its
    //   [AI] AAW_Capability: a Kirov 10, a Knox 2; two at a raider at most); one coming over the target (bombs, rockets,
    //   torpedoes, short missiles) meets its guns and CIWS too, and two escorts' at EscortShare (Intercepted); those that
    //   get through release everything for that target: missiles go on as incoming missiles, the rest hit or miss (bombs
    //   on a ship that fights back at DefendedBombShare);
    // - surface missiles from ships, submarines and batteries ashore, in the bands their range reaches (Salvo a band):
    //   anti-ship missiles; a SAM's anti-ship mode only close in, once those are gone, above SamReserve of its load;
    // - missile defence: every incoming missile meets the target side's SAMs (up to two, Pk, harder against fast
    //   missiles; again each ship's channels × SamShotsPerChannel a band), then the target's CIWS, its guns (their
    //   KillProbability over a burst), its ECM or chaff;
    // - guns and torpedoes only at short and close range (anti-ship torpedoes; a surface ship's anti-submarine ones,
    //   ASuW second, only with no submarine about); anti-submarine weapons against submarines: aircraft at any range,
    //   ships' ASROC and torpedoes from short range, their rocket launchers and depth charges close in;
    // - damage: a ship sinks once the warheads' Power that hit it reaches its capacity (Capacity: size and armour),
    //   counting the damage it came in with (Hull.Damage, or `damageNow`); an aircraft or submarine hit is lost. What a
    //   surviving ship has taken of its capacity in all is its damage (Outcome.Damage, kept on it: Battles.Apply). A
    //   damaged ship fires smaller salvos and guides fewer SAMs (Unit.Shots: down to half, as its speed).
    // Merchants carry nothing and can't fight back. ((0.26, auto-resolve 10d C) A carrier facing ships flies her doctrine's waves instead:
    // FirstWave, Waves, WeaponExchange.CarrierOps.cs.) A carrier flies AirWingShare of its air group (its game air group,
    // in the loadout the enemy calls for: AirWingLoadout, pure fighters cover, multirole ones strike); those aircraft
    // fight like any other, but aren't campaign units of their own: (0.22: carrier aircraft lost stay lost) a
    // carrier flies the aircraft its wing has aboard, each armed from its magazine (Sim/CarrierWings), and those shot down
    // (Outcome.AirWingLost, by carrier and type) and what the magazine gave (Outcome.WingUsed) are kept on its wing; (0.23)
    // in a battle left, the enemy's aircraft in flight fight as themselves, as aircraft of their carrier (AirborneUnits); (0.23:
    // only on an early leave) after its first half hour no wing flies (`launch`), only those in flight fight. Ground
    // units ashore fight with weapons made from their ratings (LandSam, LandSsm, LandGun: by their reach, Invasions.LandReachNm). Seeded: the same every time. Calibrated
    // against the game's numbers: tests/CalibrationTests.
    // (0.23: late arrivals by flying time) An aircraft that starts beyond the contact's
    // range of the enemy comes into the fight bands late, by its cruise (Arrival), and strikes in the band it arrives in; one
    // too far to arrive before the end isn't in it at all. ("Going home when done") At the end of each band an aircraft whose
    // job is done goes home (Leave), neither a target nor lost; ("self-defence against fighters") a fighter's shots alternate
    // between the enemy's fighters and its strikers, and a striker's own air-to-air missiles are for enemy fighters only.
    // (0.26, auto-resolve step 3: clear bugs, each with its test in AutoResolveStep3Tests) A
    // coastal battery fires the missiles its file carries, used up across battles (BatteryMissiles; Invasions reloads them from the
    // base's stocks a day later); ships' and submarines' anti-submarine weapons only in the bands they reach; an aircraft enemy fighters
    // are on stays in the fight, and fighters keep shooting at lone non-fighters (Leave, the air combat); air-to-air missiles only in the
    // bands they reach (D7); a mixed load's stand-off missiles go first, its bombs only over a target that can't fight back (D1);
    // helicopters hunt submarines first and never bomb ships (D2); one SAM budget a band for raiders and missiles (D4); the lost's fire in
    // Outcome.Fired (D5); a SAM's anti-ship mode never at units ashore (D10). Positions, fire rates from launchers, the damage model and
    // breaking off are later steps.
    // (0.26, auto-resolve step 5) Detection first: each band begins
    // with a detection step per side (WeaponExchange.Detection.cs, Sight), and a weapon goes only at a unit its side holds a contact on
    // (shared within the side): air combat, strikes, missiles, guns, torpedoes and anti-submarine weapons alike, and a ship's SAMs at a
    // raider only once it is seen at its release point (a low-flying striker at 12 nm, unless the side has an AEW aircraft up). A silent
    // side that opens fire unseen on a radiating enemy that held no track on it gets one free band (the enemy fires nothing at it in that
    // band, its defences and fighters at strikers aside); an undetected submarine's first attack can't be answered in its band. The battle's
    // weather keeps helicopters (sea state 7+ or a typhoon) and the decks' aircraft (sea state 8+ or a typhoon) from launching, and cuts
    // detection (Conditions).
    // (0.26, auto-resolve step 7) After every band each side decides whether to fight on:
    // breaking off, a parting band, convoys scattering, bingo, a submarine's pursuit and the salvo reserve's release (WeaponExchange.BreakOff.cs);
    // `fightToEnd` holds the player's side (the auto-resolve window's "Fight to the end").
    internal static partial class WeaponExchange
    {
        // ((0.26, auto-resolve step 6: a band between 40 and 12 nm so that SS-N-14 Silex (27 nm) and ships' SM-1MR
        // (25 nm) can fire) The standard bands, 25 nm added; a battle with real positions starts at its real separation and may open with a
        // stand-off band (Schedule, WeaponExchange.Positions.cs).)
        public static readonly double[] BandNm = { 100, 40, 25, 12, 3 };
        public const double ShortNm = 12;
        // ((0.26, auto-resolve step 8, tuning) SamPk 0.3 -> 0.25 (a site's SAMs at aircraft: L4), TorpedoHit 0.5 -> 0.3 (U1, U3; after the submarine's surprise spread).)
        // ((0.26, auto-resolve 10c) TorpedoHit only for a torpedo of a hand-made spec now: a read one by its guidance, the situation and the
        // target's decoys, TorpedoChance and TorpedoDecoy (WeaponExchange.Countermeasures.cs).)
        public const double AamPk = 0.35, SamPk = 0.25, SamVsMissilePk = 0.3, FastMissileFactor = 0.6, FastKnots = 1200;
        public const double CiwsPk = 0.45, EcmPk = 0.2, BombHit = 0.25, RocketHit = 0.12, GunHit = 0.06, TorpedoHit = 0.3;
        public const double AswHit = 0.25, UnguidedAswHit = 0.12;
        public const int AamShots = 2, SamShotsPerChannel = 2, Salvo = 4, TorpedoSalvo = 2, AswShots = 2, GunBurst = 20, GunDefenceBurst = 30, GunVsAircraftBurst = 10;
        // (0.23: strikers' air-to-air missiles are for self-defence against fighters
        // only, 1 shot a band) A striker's air-to-air missiles a band, at enemy fighters with missiles only.
        public const int SelfDefenceShots = 1;
        // Bombs on a ship that fights back (guns, CIWS, SAMs) are dropped from higher and faster: this share of BombHit.
        // Escorts near the target add their guns and CIWS against raiders over it at EscortShare of their effect (two
        // escorts at most).
        public const double DefendedBombShare = 0.6, EscortShare = 0.5;
        // ((0.26, step 6) A submarine's capacity is SubmarineShare of a ship's of its displacement, no longer a flat 40: Units.) EscortNm: how near
        // the target an escort's guns and CIWS meet a raider over it.
        public const double AirWingShare = 0.25, LandCapacity = 30, EscortNm = 5;
        // Missiles' KillProbability in a battle (Pk); CIWS against an aircraft over its ship; the share of a ship's SAMs
        // it keeps for its defence rather than fire them at ships.
        public const double VsAircraftShare = 0.5, VsMissileShare = 0.4, MaxPk = 0.6, CiwsVsAircraftPk = 0.12, SamReserve = 0.5;
        // The share of missiles a side reckons will get through, when it spreads its fire (Target).
        public const double MissileLeak = 0.5;
        // ((0.26, auto-resolve 10d H: a pair at one radar is fine doctrine; no more are sent once the expected
        // hits silence her) The anti-radiation hits a side's SEAD this band expects on a ship before the next SEAD striker goes for another
        // emitter: claimed to her as released (rounds x MissileLeak); 2, a pair of strikers with two Shrikes each (one hit knocks out all her
        // SAM radars, 10d C (9); a second pair covers the first's losses to her guns and CIWS). Measured on the Midway case, 200 seeds: at 1
        // (one striker a radar) 6.14 sunk, wing losses 0.8 -> 1.8 (F-4Js, to SA-N-3s); at 2, 5.56 sunk,
        // losses 0.9, hits on ships already silenced 20.8 -> 3.4.)
        public const double ArmSilences = 2;
        // ((0.26, auto-resolve step 8, tuning) An air-to-air missile against a fighter (Fighter: one with air-to-air
        // missiles, not striking) hits at this share of its chance: a fighter sees it coming and manoeuvres, a bomber, an MPA or a striker on
        // its run doesn't (benchmarks A2 and A4 against A1, A3 and S1). 1: none.)
        public const double AamVsFighter = 0.44;
        // ((0.26, auto-resolve step 8, tuning) A missile through every defence still hits its target at this chance
        // (benchmark C2's "55-80 % of those reaching a merchant hit": reliability, misses with no ECM). 1: always, as before.)
        public const double MissileHit = 0.7;
        // ((0.26, auto-resolve step 8) An ASW aircraft without a dipping sonar lays this many sonobuoys in a band it searches (Sight.Hunt,
        // BuoySearch): a P-3C's 84 last ten bands, an SH-2F's 15 two.)
        public const int BuoyPattern = 8;
        // (0.23: as in played battles) Where a striker lets go of a missile: at ReleaseShare of its range,
        // at most the first band's 100 nm, never nearer than its minimum (an AS-4 or AS-6 at 100 nm, a Harpoon at 52), in
        // whatever band it strikes; over the target (0) with a missile of 3 nm or less, bombs, rockets or torpedoes. Only SAMs
        // that reach past it fire at the striker; every SAM meets its missiles (Stopped). Before, its range, 30 nm at most: a
        // missile under 37.5 nm lets go nearer now, and one under 3.75 nm inside 3 nm, where the target's guns and CIWS meet the
        // striker as one over it (Intercepted). Every auto-resolved release, at targets ashore too; a base strike on the map
        // releases at BaseStrikes.ReleaseShare (0.9).
        public const double ReleaseShare = 0.8;

        public static double ReleaseNm(WeaponSpec weapon) =>
            weapon.Missile && weapon.RangeNm > 3 ? Math.Max(weapon.MinRangeNm, Math.Min(ReleaseShare * weapon.RangeNm, BandNm[0])) : 0;

        // Weapons made for ground units from their ratings: a SAM battery's missiles, a coastal battery's. (0.22: every SAM
        // reached 20 nm and howitzers fired 50 nm missiles) By the unit's reach
        // (Invasions.LandReachNm): a SAM site's missiles its class's range ("ground-sam-70"), anti-aircraft guns' AaaRangeNm; a
        // coastal missile battery's anti-ship missiles (made for ships now: Primary ASuW, fired in the bands they reach); a gun
        // battery's shells ("ground-gun"), unguided, GunRangeNm, each hitting a moving ship at GroundGunHit.
        public const double GroundGunHit = 0.02;
        public const int GroundGunRounds = 10;
        // ((0.26, auto-resolve step 7b) Their seekers, for the countermeasures: the coastal missile an active radar one (as the period's
        // SS-C-1, SS-N-2C ship-to-shore types) and a site's SAMs a semi-active one, with the period's early ECCM (the RIM-66B's 0.2 / 0.15).)
        private static readonly WeaponSpec LandSsm = new WeaponSpec { Key = "ground-ssm", Category = AmmoCategory.Missile, Asuw = true, Primary = "ASuW", RangeNm = Invasions.MissileRangeNm, SpeedKnots = 600, Power = 40,
                                                                      GuidanceType = 3, AntiChaff = 0.2, AntiJam = 0.15 };
        private static readonly WeaponSpec LandGun = new WeaponSpec { Key = "ground-gun", Category = AmmoCategory.Gun, Asuw = true, Primary = "ASuW", RangeNm = Invasions.GunRangeNm, SpeedKnots = 1500, Power = 10 };
        private static readonly Dictionary<string, WeaponSpec> LandSams = new Dictionary<string, WeaponSpec>();

        // (0.26, auto-resolve step 3, report 3: "one launcher with one missile damages three ships") A coastal missile battery's missiles
        // as its own file carries them (land_units/*.ini, which IUnitCatalog.Ship reads as a ship's): its anti-ship missiles (TargetType
        // ASuW) and how many, a Redut 1 SS-N-3B, a Rubezh 4 SS-N-2C, an HY-2 site 4 HY-2. Before, every battery fought with LandSsm, made
        // from its rating: six 50 nm missiles of Power 40 whatever it carried, full again in every battle. Empty when the file can't be
        // read (a catalogue that knows no such unit throws, the game's gives one with no magazine) or carries no such missile: the battery
        // then fights with LandSsm as before. Not for gun batteries (Invasions.LandGun), which keep their shells.
        public static Dictionary<string, int> BatteryMissiles(IUnitCatalog catalog, string unitIni)
        {
            var missiles = new Dictionary<string, int>();
            ShipSpec spec;
            try
            {
                spec = catalog.Ship(unitIni);
            }
            catch (Exception)
            {
                return missiles;
            }
            foreach (var ammo in spec?.Ammo ?? new Dictionary<string, int>())
            {
                WeaponSpec weapon;
                try
                {
                    weapon = catalog.Weapon(ammo.Key);
                }
                catch (Exception)
                {
                    continue;
                }
                if (ammo.Value > 0 && weapon != null && weapon.Missile && weapon.PrimaryAsuw && weapon.Asuw)
                    missiles[ammo.Key] = ammo.Value;
            }
            return missiles;
        }

        // ((0.26, auto-resolve step 8) A unit ashore's anti-aircraft weapons as its file carries them: its SAMs (TargetType AAW missiles) and,
        // with none, its anti-aircraft guns (AAW guns with a KillProbability); empty when the file can't be read or carries neither.)
        public static Dictionary<string, int> SiteAirDefence(IUnitCatalog catalog, string unitIni)
        {
            var found = new Dictionary<string, int>();
            ShipSpec spec;
            try
            {
                spec = catalog.Ship(unitIni);
            }
            catch (Exception)
            {
                return found;
            }
            var guns = new Dictionary<string, int>();
            foreach (var ammo in spec?.Ammo ?? new Dictionary<string, int>())
            {
                WeaponSpec weapon;
                try
                {
                    weapon = catalog.Weapon(ammo.Key);
                }
                catch (Exception)
                {
                    continue;
                }
                if (ammo.Value <= 0 || weapon == null || !weapon.Aaw)
                    continue;
                if (weapon.Missile)
                    found[ammo.Key] = ammo.Value;
                else if (weapon.Category == AmmoCategory.Gun && weapon.GunKill > 0)
                    guns[ammo.Key] = ammo.Value;
            }
            return found.Count > 0 ? found : guns;
        }

        // A SAM site's (or anti-aircraft guns') missiles of a range, made once.
        private static WeaponSpec LandSam(double rangeNm)
        {
            string key = $"ground-sam-{rangeNm:0}";
            lock (LandSams)
            {
                if (!LandSams.TryGetValue(key, out WeaponSpec spec))
                    LandSams[key] = spec = new WeaponSpec { Key = key, Category = AmmoCategory.Missile, Aaw = true, RangeNm = rangeNm, SpeedKnots = 1500, Power = 10,
                                                            GuidanceType = 2, AntiChaff = 0.2, AntiJam = 0.15 };
                return spec;
            }
        }

        // ((1.0.1 clean-up) Whether a key is one of these made-up ground weapons ("ground-ssm", "ground-gun", "ground-sam-<nm>"): no game
        // weapon, so not one to ask the catalogue about (Recaps.Count).)
        public static bool IsLandWeapon(string ammo) => ammo != null && ammo.StartsWith("ground-", StringComparison.Ordinal);

        // A ground unit's weapon by its key; null for any other.
        private static WeaponSpec LandWeapon(string ammo)
        {
            if (!IsLandWeapon(ammo))
                return null;
            if (ammo == LandSsm.Key)
                return LandSsm;
            if (ammo == LandGun.Key)
                return LandGun;
            return ammo.StartsWith("ground-sam-") && double.TryParse(ammo.Substring("ground-sam-".Length), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double nm)
                ? LandSam(nm) : null;
        }

        internal enum Kind
        {
            Ship,
            Submarine,
            Aircraft,
            Land,
        }

        // ((0.26, step 6) Internal for the commander's tests: AutoResolveStep6Tests.)
        internal sealed class Unit
        {
            public BattleUnit Battle;
            public string SideId;
            // ((Rework M1d) The player's background on its crew (Sim/PlayerCrew.Factor: 1 + a tenth a step, none past Ultra): Skill on
            // every kill chance of its shots, AswSkill on those at a submarine only (the ASW specialist's). 1: none (the enemy's, any other).
            public double Skill = 1, AswSkill = 1;
            public Kind Kind;
            // An air wing's aircraft: fights, but isn't a campaign unit (nothing of it is kept).
            public bool Virtual;
            // (0.23) One in flight in a battle left (`airborne`): in it as itself, not standing for its carrier.
            public bool Aloft;
            // Its carrier and its type (0.22: scored when shot down, AutoResolve.Outcome.AirWingLost).
            public BattleUnit Carrier;
            public string AircraftIni;
            public readonly Dictionary<string, int> Magazine = new Dictionary<string, int>();
            public readonly Dictionary<string, int> Fired = new Dictionary<string, int>();
            // What it carries when full (its load, before anything fired in a battle fought in part).
            public readonly Dictionary<string, int> Loaded = new Dictionary<string, int>();
            public double Capacity, Damage, Value;
            // SAMs it can guide at raiders at once, a band. (0.26, own ratings: the real fire-control channels from the game
            // data, raw) A ship's: the fire-control channels of each SAM type it still has a round of (Channels: Data/Ratings.ChannelsBySam,
            // its loadout's; Ticonderoga 12, Nimitz 24), counted again each band; a battery's, or a ship of a hand-rated catalogue's
            // (SamChannelsOf), FixedChannels. (From its [AI] AAW_Capability before 0.26: half of it rounded up.)
            public Dictionary<string, double> Channels;
            public int FixedChannels;
            // (0.26, Aegis bonus) Its SAMs' Aegis share against missiles (Data/Ratings.AegisBySam: 1 SPY-1, 0.5 SYR-1):
            // no fast-missile cut for them, and their kill chance times 1 + Ratings.AegisFactor x share (at most MaxPk). Null: none.
            public Dictionary<string, double> Aegis;

            public int SamChannels => Channels == null ? FixedChannels
                : (int)Math.Round(Channels.Where(c => Magazine.TryGetValue(c.Key, out int n) && n > 0).Sum(c => c.Value));

            // A damaged ship fights weaker: its salvos and SAM channels down to half at the worst (as its speed).
            public int Shots(int full) => Kind == Kind.Ship && Capacity > 0
                ? Math.Max(1, (int)Math.Round(full * Logistics.DamagedSpeed(Damage / Capacity)))
                : full;

            public void Load(string ammo, int full, int left)
            {
                Loaded[ammo] = full;
                Magazine[ammo] = left;
            }
            public int Ciws;
            public bool Ecm, Down, Struck;
            // (0.26, auto-resolve step 7b: countermeasures from the game data, WeaponExchange.Countermeasures.cs; set by Defences) A ship's
            // CIWS mounts' MissileInterceptChance (%, those above 0; null: a hand-rated spec, the flat CiwsPk as before 0.26), its jammer's
            // JamChance against an attacking weapon (Legacy: a hand-rated spec's Ecm at EcmPk), its chaff rounds left this battle and their
            // SpoofChance; an aircraft's jammer (its own and its pods'), its chaff and flares, and the jamming of its side's escort jammers
            // over it this band (EscortJam; WingEscort: its carrier's wing's EW jammers', which stand off and cover it).
            public List<double> CiwsPct, CiwsAirPct;
            public bool Legacy => CiwsPct == null;
            public double Jam, ChaffSpoof, EscortJam, WingEscort;
            public int ChaffLeft;
            // ((0.26, auto-resolve 10c: torpedo decoys) A ship's noisemakers left this battle and their SpoofChance, and its
            // towed decoy's (Nixie) SpoofChance (ShipSpec; set by Defences, full each battle as its chaff): TorpedoDecoy.
            public int NoisemakersLeft;
            public double NoisemakerSpoof, TowedDecoySpoof;
            // ((0.26, auto-resolve 10c: an AEW aircraft stays at range if it can, EW aircraft jamming likewise) A
            // stand-off aircraft: an AEW aircraft or an escort jammer (its own offensive jammers, OwnJammers: EA-6B, Tu-16P). It stays while its
            // side fights (Leave), out of the enemy's SAMs where it can (Geometry.AirNm: StandOffMarginNm beyond each enemy unit's SamReachNm,
            // the reach of its longest anti-air missile aboard, set by Defences) and behind its side's fighters (no enemy fighter shoots at it
            // while one of them is up).
            public double SamReachNm;
            // (Not while it carries strike weapons it hasn't let go (HoldsStrike, set each band: a SEAD EA-6B's HARMs):
            // it flies in to its release point as any striker.)
            public bool HoldsStrike;
            public bool StandsOff => Kind == Kind.Aircraft && !HoldsStrike && (Aew || OwnJammers != null && OwnJammers.Count > 0);
            // (Step 7b) An escort jammer's jamming over its side's aircraft (EscortJamOf: an EA-6B's ALQ-99 0.45); 0 for any other.
            public double Escorting;
            // ((Like the game) The game's burn-through: its air-search radars (a ship's Facts.Sensors
            // radars of an Air role, an aircraft's radars), an aircraft's RCS and the game's burn-through ratio; an escort's own offensive
            // jammers (OwnJammers); a carrier wing's EW jammers covering it and how far off they stand (WingJammers, WingStandOffNm); and the
            // band's jammers over it (CoverJammers: its side's escorts' and its wing's, CoverStandOffNm), Sight.Reaches' cut.)
            public List<SensorFact> AirRadars, OwnJammers, WingJammers, CoverJammers;
            public double RcsM2 = 10, BurnRatio = 30, WingStandOffNm, CoverStandOffNm;
            // ((0.26, auto-resolve 10d D: the EW section; display only) The EW aircraft of its wing's cover, by type and how many (WingJammers'
            // owners: LogJamming); what its last Through took off a missile's chance (its jammer's and its dispenser's: CounteredBy); its decoy
            // rounds used (ChaffLeft spent: a ship's chaff, an aircraft's dispenser), for the report.
            public List<(string Ini, int Count)> WingJammerTypes;
            public double LastJam, LastSpoof;
            public bool LastFlares;
            public int DecoysUsed;
            // (0.23) The band it comes into the fight in, counted from the first fought (Arrival); and where one in flight in a
            // battle left was read (Airborne.Position), which it comes from.
            public int JoinsAt;
            public GeoPoint? At;
            // (0.23: going home when done) Gone home, its job done (Leave): out of the fight, not lost.
            public bool Left;
            // (0.26, auto-resolve step 3, D2) A helicopter (AircraftSpec.Helicopter): never bombs a warship (May), hunts submarines first
            // (AirWingLoadout).
            public bool Helicopter;
            // (0.26, auto-resolve step 4) Its line in the battle's event log (ExchangeLog.Units).
            public int LogId = -1;
            // (0.26, auto-resolve step 5, the detection step: WeaponExchange.Detection.cs) What it sees with (the flat SensorProfile tables,
            // Intel/Detection.FlatShipSensors, FlatFlightSensors: (Rework O1) the map's real sensors aren't the exchange's);
            // its radars off (EMCON: a ship's by BattleUnit.Silent, a
            // submarine always), and as the band began; its EMCON group (its task force or battle group: switched on together); an AEW
            // aircraft; an attack type (Bomber, not HeavyBomber nor MPA: low when it strikes; a helicopter always low); an ASW hunter
            // (our ASW rating 3 or more) and how near it hunts; a submarine's chance a hunter finds it a band (NoiseChance), a diesel
            // boat (snorkels); a small craft (under SmallCraftT); the band it last fired a weapon at the enemy in, and the band it was last
            // attacked from the air in (raided, or a missile on its way at it); an aircraft's loadout.
            public SensorProfile Sensor;
            public bool Silent, SilentAtStart, Aew, AttackType, Hunter, Diesel, Small;
            // A diesel boat found or attacked: down on its batteries, no more snorkelling.
            public bool Submerged;
            // ((0.26, battle viewer) Ordered silent by the player (ViewerOrders.Radars off): it stays silent, whatever the step 5
            // rules would switch on (Sight.On), until he switches it on again.)
            public bool HeldSilent;
            public int Group;
            public double HuntNm, Noise;
            public int FiredBand = -9, AttackedBand = -9;
            // ((0.26, auto-resolve step 8) The band it first fired at the enemy in (a submarine's surprise band: its spread, ShootTorpedo); a
            // unit ashore that moves (ShipSpec.IsMobile: no installation-only weapon at it); an ASW aircraft that finds submarines only with its
            // sonobuoys (no dipping sonar: BuoySearch), and the band it last laid a pattern in.)
            public int OpenedBand = -9, BuoyBand = -9;
            public bool Mobile, BuoySearch;
            // ((0.26, auto-resolve 10c: no ASW attack from 40 nm, where it could neither have detected the sub nor dropped the
            // torpedo: find, fly over, drop) An ASW aircraft's datum: the submarine it prosecutes (one it holds with its
            // own sensors, Sight.Localized, or a contact of its side it flies to: FlyToDatum), how far it still is from it (0: over it, where it
            // drops from, whatever the band's range; the plot draws it there, FrameUnit.Datum), and the band it last dropped in.
            public Unit Datum;
            public double DatumNm;
            // The band its side last knew where its datum was (held, or a launch that gave it away): FlyToDatums.
            public int OverBand = -9, DatumBand = -9;
            // ((0.26, auto-resolve 10c: a barrier patrol ahead along the threat axis) An ASW aircraft's barrier: how far
            // out from its group's screen along the threat axis it has flown (PatrolNm), and where that puts it on the flat map (Station, set by
            // Geometry.Patrol; none without real places, where only PatrolNm counts).
            public double PatrolNm, StationX, StationY, LegX, LegY;
            public bool HasStation;
            // ((Buoy credit) How far out along its barrier this band's leg is searched (CoveredNm: a buoy
            // pattern every BuoyLegNm while it has buoys, a dipping helicopter's dips along it), and where that ends (CoverX, CoverY); a
            // dipping helicopter (its search by dips, DipMinutes each).
            public double CoveredNm, CoverX, CoverY;
            public bool Dipping;
            // ((0.26, auto-resolve 10c: a carrier flight can rearm and attack again) What it last attacked (a strike's
            // target, an ASW attack's submarine): how far its carrier is from the fight when it flies home to rearm (Rearm); the band it went
            // home in (Leave); a carrier's aircraft gone home to rearm, the band it is back in the fight (-1: none, or home for good); what it
            // had fired when last armed (its earlier sorties: Outcome.WingUsed of one shot down), and its sorties flown again.
            public Unit LastTarget;
            public int LeftBand = -9, ReturnsAt = -1, Sorties;
            // ((0.26, auto-resolve 10d C) A carrier's aircraft gone home and turned round (Rearm: once), and one rearmed on her deck waiting
            // for her next wave (Waves).)
            public bool Recovered, OnDeck;
            // (Her wing can't hurt the enemy's ships this band (MarkWingSpent): her group doesn't hold at range, CanHold.)
            public bool WingSpent;
            // ((0.26, auto-resolve 10d C: Shrikes (and any anti-radiation missile) are SEAD only against ships) A ship
            // an anti-radiation missile hit: her SAM radars out, her SAMs fire no more this battle (SamsAt, SamAtShips) and count as out
            // (SamsOut); her hull untouched.)
            public bool SamsDown;
            // ((0.26, auto-resolve 10d C: S-3As stay ASW) An aircraft of an ASW type: no bomb, rocket or gun of it at a
            // ship (May); set by Defences.)
            public bool AswType;
            // ((0.26, auto-resolve 10c: the carrier at bay) A ship of a landing's group or of one with an amphibious ship: its row never
            // holds at range (CanHold), it closes on its beach.)
            public bool NoHold;
            public readonly Dictionary<string, int> FiredBefore = new Dictionary<string, int>();
            public LoadoutSpec Loadout;
            // (0.26, auto-resolve step 6) Its launchers (its loadout's, Data/LauncherFact; null: none read) and their rounds left this band
            // (NewBand), and the flat rates' left of the weapons on no launcher read, by kind; a merchant (heavyweight torpedoes count double).
            public List<LauncherFact> Launchers;
            public int[] LauncherLeft;
            public readonly Dictionary<string, int> FlatLeft = new Dictionary<string, int>();
            public readonly Dictionary<string, int[]> LauncherIndex = new Dictionary<string, int[]>();
            // What it had aboard as the band began (NewBand): what a doctrine's salvo reserve is a share of.
            public readonly Dictionary<string, int> BandStart = new Dictionary<string, int>();
            // Its weapons' keys, the longest-ranged first (set once a battle: Resolve).
            public List<string> ByRange = new List<string>();
            public bool Merchant;
            // (0.26, auto-resolve step 6: the auto-resolve fires by the same national doctrines as the battle AI) Its navy's
            // doctrine (BattleAI/Doctrine.Of its nation: DoctrineOf); a carrier or an amphibious ship (a doctrine's high-value target: no salvo
            // reserve against a carrier, AllInOnCarrier, TorpedoSalvoHvu).
            public Doctrine Doctrine;
            public bool IsCarrier, Amphibious;
            // (0.26, auto-resolve step 7: breaking off, WeaponExchange.BreakOff.cs) A capital ship (a carrier, or CommanderGroups.CapitalTonnes
            // and more: rule 7's high-value target); its speed this battle (its class's, slowed by its damage: Logistics.DamagedSpeed; who
            // catches whom in a parting band and a pursuit); the damage it came in with; whether it fights on whatever happens (a committed
            // landing's group, a base's defenders) or breaks away from the first band (an AI Withdraw intent, a player's Avoid
            // contact); leaving (its parting band: it only defends, the enemy faster than it may still fire) since the band `LeavingAt`, and out
            // (broke off: no longer in the fight, a target only of an undetected submarine still able to catch it, rule 3a); the band after
            // which an aircraft goes home at bingo; a hit or a weapon at it this band (a convoy scatters); its rating's cache (Rating).
            public bool Capital, Exempt, Withdraws, Leaving, Broke;
            // (Whether it left with its side or its group (rule 1: a side-level break-off, heavy
            // losses; a Withdraw intent; the player's order), not alone (a damaged ship, a submarine evading): the log's BrokeOff
            // Share 1, which alone turns its task force home on the map, Battles.BreakOff.)
            public bool WithSide;
            public double Knots, StartDamage;
            public int LeavingAt = -9, BingoRound = int.MaxValue, ShotAtBand = -9;
            public string RatingKey;
            public (int Aaw, int Asuw, int Asw) RatingNow;

            public bool Surface => Kind == Kind.Ship || Kind == Kind.Land;
        }

        private sealed class Incoming
        {
            public Unit Target;
            public WeaponSpec Weapon;
            // (0.26, auto-resolve step 4) The salvo it is a round of: what stops it, or its hit, is that round's fate.
            public LogSalvo Salvo;
            // ((Rework M1d) Who fired it (its crew's Skill on its hit: Skilled); null for one in flight before the exchange.)
            public Unit Shooter;
        }

        // (0.26, auto-resolve step 4) The event log of one exchange as it is fought (ExchangeLog): the band being fought, and every unit's
        // line. Each weapon fired goes through Fire, which takes it off the magazine and opens its salvo; what becomes of each round is
        // written where it is rolled, without a roll more or less (the outcome is the same as without the log). Lost, damaged and gone home
        // where Resolve marks them.
        private sealed class Recorder
        {
            public readonly ExchangeLog Log = new ExchangeLog();
            // The band's key in the log (ExchangeLog.KeyOf its range); (0.26, step 6) and its place among the bands fought (0 the first: what
            // FiredBand and AttackedBand count in).
            public int Band, Round;

            public void Register(IEnumerable<Unit> units)
            {
                foreach (Unit unit in units.Where(u => u.LogId < 0))
                {
                    BattleUnitKind kind = unit.Kind == Kind.Aircraft ? BattleUnitKind.Aircraft : unit.Kind == Kind.Submarine ? BattleUnitKind.Submarine
                        : unit.Kind == Kind.Land ? BattleUnitKind.Land : BattleUnitKind.Ship;
                    unit.LogId = Log.Add(unit.Virtual ? null : unit.Battle, unit.SideId, kind, unit.Virtual ? unit.AircraftIni : unit.Battle.UnitIni,
                                         unit.Carrier?.Tag, unit.Capacity, unit.Damage).Id;
                }
            }

            // A unit down (once): its loss in the log.
            public void Down(Unit unit)
            {
                if (unit.Down)
                    return;
                unit.Down = true;
                Log.Event(Band, LogEventKind.Lost, unit.LogId);
            }
        }

        // How much warhead Power a ship takes before it sinks: 20 + 20 √(displacement in thousand tonnes), 15 % more for
        // each step of armour (a Knox 60, an Osa 30, a Kirov about 150, a Kitty Hawk about 260).
        public static double Capacity(ShipSpec spec) => (20 + 20 * Math.Sqrt(Math.Max(0.05, spec.DisplacementT) / 1000)) * (1 + 0.15 * spec.Armor);

        // (0.23: a battle left fights on from where its units are, not from 100 nm) `firstBand`: the band it
        // starts in (BandNm's index, 0 the longest); `bands`: how many it fights from there, one at least, to close range at
        // most. Strikes go in the first band fought (a late striker's in the band it arrives in: Arrival); it lasts RoundHours a band
        // fought. By default all Rounds bands, as before.
        // `airborne`: the enemy's aircraft in flight that aren't campaign units, in a battle left (BattleExit.Settle), each
        // with its carrier (null: none afloat, nothing of it kept): they fight as themselves (Units).
        // (0.23) `positions`: where the units are, by tag, when not where the plan starts them (a battle left: Arrival).
        // (0.23: only on an early leave) `launch` false: no ship flies its air wing (AirWing), its aircraft stay aboard; only
        // those in flight fight (a leave's one round after the first half hour, BattleExit.Settle).
        // ((0.26, battle viewer) One shot: the band-by-band run (Fight) to its end with no order between bands, no frame built. Every caller
        // but the viewer's (Start) comes this way; the viewer's run is the same code, so with no order changed it gives the same outcome and
        // the same log (WeaponExchange.Stepping.cs, BattleViewerTests).)
        public static AutoResolve.Outcome Resolve(BattlePlan plan, IUnitCatalog catalog, int seed, IReadOnlyDictionary<string, Dictionary<string, int>> alreadyFired,
                                                  IReadOnlyDictionary<string, double> damageNow = null,
                                                  IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost = null,
                                                  IReadOnlyDictionary<string, WingDraw> wingUsed = null,
                                                  int firstBand = 0, int bands = AutoResolve.Rounds,
                                                  IReadOnlyList<(BattleExit.Airborne Aircraft, BattleUnit Carrier)> airborne = null,
                                                  IReadOnlyDictionary<string, GeoPoint> positions = null, bool launch = true, bool continued = false,
                                                  bool fightToEnd = false) =>
            new ExchangeSteps(Fight(plan, catalog, seed, alreadyFired, damageNow, wingLost, wingUsed, firstBand, bands, airborne, positions, launch, continued,
                                    fightToEnd, null, false), null).Finish();

        // (0.26, battle viewer) The exchange fought band by band (see Resolve's parameters): it yields a frame before the first band (where
        // everyone starts), one after each band fought, before the sides decide whether to fight on (Decide: the player's orders of `orders`
        // taken there, the AI's own decisions at the same moment), and the last, Done, with the outcome. `frames` false (Resolve): the frames
        // between are null, nothing is built for them. The player's radar switches (`orders`) are taken as the next band begins, before its
        // detection step; "fight to the end" is read at each decision.
        private static IEnumerable<BandFrame> Fight(BattlePlan plan, IUnitCatalog catalog, int seed, IReadOnlyDictionary<string, Dictionary<string, int>> alreadyFired,
                                                    IReadOnlyDictionary<string, double> damageNow, IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost,
                                                    IReadOnlyDictionary<string, WingDraw> wingUsed, int firstBand, int bands,
                                                    IReadOnlyList<(BattleExit.Airborne Aircraft, BattleUnit Carrier)> airborne,
                                                    IReadOnlyDictionary<string, GeoPoint> positions, bool launch, bool continued, bool fightToEnd,
                                                    ViewerOrders orders, bool frames)
        {
            var rng = new Random(seed);
            // ((0.26, step 6) Each weapon looked up once a battle: the fire loops ask often.)
            var specs = new Dictionary<string, WeaponSpec>();
            WeaponSpec Spec(string ammo)
            {
                if (ammo == null)
                    return LandWeapon(ammo) ?? catalog.Weapon(ammo);
                if (!specs.TryGetValue(ammo, out WeaponSpec spec))
                    specs[ammo] = spec = LandWeapon(ammo) ?? catalog.Weapon(ammo);
                return spec;
            }
            firstBand = Math.Max(0, Math.Min(BandNm.Length - 1, firstBand));
            // (0.23) Aircraft come in when they can get there (Arrival), and a carrier's are armed against what can: one that
            // can't before the last band fought isn't in it, fires nothing and loses nothing.
            // ((0.26, auto-resolve 10c) With `launch` and `wingLost`: what an enemy deck can still fly at us, for Arrival.Raided.)
            var arrival = new Arrival(plan, catalog, positions, airborne, 1, alreadyFired, launch, wingLost);
            // (0.26, auto-resolve step 6) Where the ships, submarines and units ashore are (Geometry: from the plan's places, or `positions`),
            // and the bands fought (Schedule): from the contact's real separation, or (a battle fought on from a band, a plan without places)
            // the standard bands from `firstBand`.
            var geo = new Geometry(plan, catalog, positions, arrival.Remote);
            geo.PlayerIs(plan.Engagement.PlayerSideId);
            List<double> schedule = Schedule(geo.Separation, firstBand, bands, firstBand > 0 || continued, out bool opening);
            // ((0.26, auto-resolve step 7) An exchange held to fewer bands than its schedule has (`bands`: a battle left early fights its
            // "one round" under fire, BattleExit) fights no band more: no parting band added, no pursuit.)
            bool limited = Schedule(geo.Separation, firstBand, int.MaxValue / 2, firstBand > 0 || continued, out _).Count > schedule.Count;
            arrival.Rounds = schedule.Count;
            // ((0.26, auto-resolve 10c) Each carrier's magazine left once her flights are armed: Rearm.)
            var decks = new Dictionary<BattleUnit, DeckLeft>();
            List<Unit> all = Units(plan, catalog, alreadyFired, wingLost, wingUsed, airborne, arrival, launch, decks, continued);
            foreach (Unit aircraft in all.Where(u => u.Kind == Kind.Aircraft))
                aircraft.JoinsAt = arrival.JoinsAt(aircraft);
            // (0.25) A linked carrier group's ships far off aren't in it (Arrival.Remote); the wing they fly is.
            foreach (Unit ship in all.Where(u => u.Kind != Kind.Aircraft && arrival.Remote(u.Battle)))
                ship.JoinsAt = arrival.Rounds;
            all.RemoveAll(u => u.JoinsAt >= arrival.Rounds);
            // (0.26, auto-resolve step 5: sea state 7+ or a typhoon grounds helicopters, carrier wings stay on deck in a typhoon or
            // sea state 8+) The battle's weather (BattlePlan.Weather; none: calm): grounded aircraft aren't in it, neither fighting nor lost.
            var weather = Conditions.Of(plan.Weather);
            all.RemoveAll(u => u.Kind == Kind.Aircraft && weather.Grounded(u));
            // ((0.26, auto-resolve step 7b) Every unit's countermeasures from the game data: WeaponExchange.Countermeasures.cs.)
            Defences(all, catalog, Spec);
            // (`continued`: the rest of a battle played in part, BattleExit.Settle: its contacts carried over, no EMCON
            // rule imposed, no free band: Sight.)
            Sensors(all, plan, catalog, weather, continued);
            // Ships come into it with the damage they carry (from battles before, or the part of this one fought). ((0.26, step 6) Submarines
            // too: they take damage as ships.)
            foreach (Unit ship in all.Where(u => (u.Kind == Kind.Ship || u.Kind == Kind.Submarine) && u.Battle?.Hull != null))
            {
                double carried = damageNow != null && damageNow.TryGetValue(ship.Battle.Tag, out double d) ? d : ship.Battle.Hull.Damage;
                ship.Damage = Math.Max(0, Math.Min(MaxCarried, carried)) * ship.Capacity;
            }
            geo.Bind(all);
            // ((0.26, auto-resolve 10c: a carrier can stay far at bay and not get closer, the player's
            // choice) A carrier group holds at its launch distance while its aircraft fight (HoldsAtRange: the viewer's order on its row, by
            // default hold; the AI's always), the other groups close band by band (Geometry.Close).)
            geo.Holds = u => HoldsAtRange(u, all, plan.Engagement.PlayerSideId, orders);
            // (0.26, auto-resolve step 7) Each unit's part in breaking off (WeaponExchange.BreakOff.cs): speed, exemption, a group breaking away
            // from the start, bingo; (rule 5) `fightToEnd`: the player's side holds (the auto-resolve window's "Fight to the end").
            PrepareBreakOff(all, plan, catalog, fightToEnd);
            MarkNoHold(all, plan);
            // ((0.26, step 6) Each unit's weapons, the longest-ranged first, once: the fire loops go through them often.)
            foreach (Unit unit in all)
                unit.ByRange = unit.Magazine.Keys.OrderByDescending(k => Spec(k).RangeNm).ThenBy(k => k, StringComparer.Ordinal).ToList();
            var log = new Recorder();
            string player = plan.Engagement.PlayerSideId;
            // ((0.26, auto-resolve 10c) Where each raider's way in starts, for the CAP's reach: RaidFromNm.)
            var raidFrom = new Dictionary<Unit, double>();
            // (0.23) A raid in the battle, either side's: its fighters go home once no striker is still to strike (Leave); without
            // one, a fighter sweep, they fight on. By what aircraft are loaded with, not what they have left: a battle left after the raid
            // released (BattleExit.Settle) still had one.
            bool raid = all.Any(u => u.Kind == Kind.Aircraft && u.Loaded.Any(w => w.Value > 0 && Strike(Spec(w.Key))));
            // (0.26, auto-resolve step 5) What each side sees, band by band (Sight: the detection step).
            var sight = new Sight(all, player, weather, log, Spec, geo, continued);
            // (0.26, auto-resolve step 6: an opening stand-off band at 200 nm, fought only when a side has a spotter seeing the enemy
            // that far and weapons that reach) Not fought otherwise: the battle starts at 100 nm.
            // ((0.26, auto-resolve step 8: air strikes open the battle in the 200 nm opening band) Strike aircraft within
            // their strike radius of a target their side sees that far are weapons that reach too (StrikeRadiusNm); once it is fought, each such
            // striker strikes in it if its flight to its release point fits the half hour at its cruise speed, else one band later (a carrier's
            // wing in the contact, a field's sortie within its radius alike: Opening's `strikes`). (The opening
            // band stays fought when its only strikers release a band later: time passes while they fly in.) Its bingo counted again from the
            // band it now joins in (PrepareBreakOff set it from the band before: JoinsBand).)
            List<(Unit Striker, int JoinsAt)> openingStrikes = null;
            // ((0.26, battle viewer redesign) Where it began and whether the opening band was skipped: the viewer's and the report's words
            // for the bands not fought, ExchangeLog.StartNm.)
            log.Log.StartNm = firstBand > 0 || continued ? null : geo.Separation;
            if (opening && !Opens(all, player, sight, geo, Spec, schedule[0], arrival, catalog, out openingStrikes))
            {
                schedule.RemoveAt(0);
                log.Log.OpeningSkipped = true;
            }
            else if (opening)
                foreach (var (striker, joins) in openingStrikes)
                    JoinsBand(striker, joins, catalog);
            // (0.26, auto-resolve step 4) The battle's event log: every unit in it, with the damage it comes in with.
            log.Register(all);
            // (0.26, auto-resolve step 6) Each side's enemy's biggest threat, what ThreatShare of its fire is kept for (ThreatOf).
            Unit[] threats = { ThreatOf(all, player, true, catalog), ThreatOf(all, player, false, catalog) };

            // (0.26, auto-resolve step 6) The bands each side has held its fire to mass a salvo (MassBands), and each enemy's air defence as a
            // salvo is sized against it (DefenceOf), worked out once.
            int[] massHeld = new int[2];
            var aaw = new Dictionary<Unit, double>();
            double Aaw(Unit unit)
            {
                if (!aaw.TryGetValue(unit, out double a))
                    aaw[unit] = a = unit.Virtual || unit.Battle == null ? 0 : AutoResolve.RatingOf(catalog, unit.Battle).Aaw;
                return a;
            }
            // (The battle AI's SalvoPlanner.Defence: its AAW and its group-mates' at NeighbourShare.)
            double DefenceOf(Unit target) =>
                Aaw(target) + SalvoPlanner.NeighbourShare * all.Where(u => u != target && !u.Down && u.Surface && u.SideId == target.SideId && u.Group == target.Group).Sum(Aaw);

            int fought = 0;
            // ((A) The schedule's last range: a battle whose bands ran out short of it fights on while contested.)
            double lastPlanned = schedule.Count > 0 ? schedule[schedule.Count - 1] : 0;
            var foughtOnAfter = new List<int>();
            // ((A) Whether a hold kept the closers short in the last band that closed (Geometry.HeldShort).)
            bool heldShort = false;
            // ((0.26, auto-resolve step 7) The pursuit bands fought (rule 3c, at most MaxPursuitBands), and which bands are; whether an
            // air-to-air missile has flown (the air fight begun).)
            int pursued = 0;
            var pursuit = new HashSet<int>();
            List<(Unit Sub, Unit Target)> chasers = null;
            bool airFight = false;
            // ((0.26, battle viewer) Where everyone starts, before the first band: the viewer's first picture.)
            MarkWingSpent(all, catalog, Spec, geo, decks, weather, launch && !continued);
            if (frames)
                yield return Frame(all, player, geo, sight, log, -1, schedule.Count > 0 ? schedule[0] : 0, catalog, orders, arrival);
            for (int round = 0; round < schedule.Count; round++)
            {
                // (Her hold as her magazine drains: MarkWingSpent.)
                if (round > 0)
                    MarkWingSpent(all, catalog, Spec, geo, decks, weather, launch && !continued);
                // ((0.26, auto-resolve step 7) A pursuit band: those broken off sail away, the chasing submarines close (Geometry.Chase), at
                // the distance that leaves.)
                if (pursuit.Contains(round))
                    schedule[round] = geo.Chase(chasers);
                double range = schedule[round];
                // (0.26, auto-resolve step 6) The band's positions. ((0.26, auto-resolve 10c: when the other side holds,
                // the closing side moves at most its speed x half an hour a band) Against a side that holds at range the closers may fall short
                // of the band's range: the band is then fought, keyed and shown at their real distance (Geometry.Range), not at the label it
                // was scheduled for.)
                if (!pursuit.Contains(round))
                {
                    // ((A) A parting band repeats the range just fought, nobody closing: whether a hold kept the closers short
                    // stays as the band before had it.)
                    bool parting = round > 0 && Math.Abs(range - schedule[round - 1]) < 1e-9;
                    geo.Close(range);
                    range = schedule[round] = geo.Range;
                    heldShort = parting ? heldShort : geo.HeldShort;
                }
                else
                    heldShort = false;
                fought = round + 1;
                // ((0.26, step 6) The band's key in the log is its range (ExchangeLog.KeyOf); FiredBand and AttackedBand count in bands fought.)
                // ((0.26, step 7) A band fought again at the same range (a parting band) or a pursuit band nearer than the last takes the key
                // after the last: the keys keep the order fought.)
                log.Band = round == 0 ? ExchangeLog.KeyOf(range) : Math.Max(ExchangeLog.KeyOf(range), log.Band + 1);
                log.Round = round;
                log.Log.Bands.Add(log.Band);
                // ((0.26, auto-resolve 10d G) A band whose key can't say its range (one fought as the range opened, a pursuit band farther
                // than the last: its key the last's plus one, "12 nm" for 35): its range kept for the report's timeline, ExchangeLog.Ranges.)
                if (Math.Abs(ExchangeLog.NmOf(log.Band) - range) > 0.5)
                    log.Log.Ranges[log.Band] = range;
                // ((0.26, battle viewer: radars on/off (EMCON) per player group, by the step 5 rules) The player's radar switches
                // given since the last band, before this band's detection step: logged in this band (RadarsOn, RadarsOff).)
                if (orders != null)
                    SwitchRadars(all, player, orders, log);
                // ((0.26, auto-resolve 10c: a carrier flight can rearm and attack again) The carriers' aircraft due back
                // from rearming this band, armed again from their magazines, while there is still something for them here: Returns.)
                Returns(all, round, catalog, Spec, decks, log, geo);
                // ((0.26, auto-resolve 10d C) Each carrier's CAP topped up and her next wave, at the enemy's ships still fighting as well as those
                // broken off, once ready: Waves. Her aircraft that hadn't flown set up for the band and logged here.)
                List<Unit> launched = Waves(all, round, player, sight, catalog, Spec, geo, decks, weather, log, launch && !continued);
                if (launched.Count > 0)
                {
                    Defences(launched, catalog, Spec);
                    Sensors(launched, plan, catalog, weather, continued);
                    foreach (Unit aircraft in launched)
                        aircraft.ByRange = aircraft.Magazine.Keys.OrderByDescending(k => Spec(k).RangeNm).ThenBy(k => k, StringComparer.Ordinal).ToList();
                    all.AddRange(launched);
                    log.Register(launched);
                }
                // (0.26, auto-resolve step 6) Each unit's launchers loaded for the band.
                foreach (Unit unit in In(all, round))
                {
                    NewBand(unit);
                    // (A stand-off aircraft with strike weapons still aboard flies in as a striker (Unit.HoldsStrike).)
                    unit.HoldsStrike = Striker(unit, Spec);
                }
                // ((0.26, step 7b) The escort jamming over each side's aircraft this band.)
                Escorts(In(all, round));
                // ((0.26, auto-resolve 10d D) And told: the EW lines and the report's EW panel (display only).)
                LogJamming(In(all, round), log.Log, log.Band);
                // (0.26, auto-resolve step 5) The band's detection step, both sides, before anything fires: who sees whom (Sight.Seen), the
                // silent units that switch their radars on, and the side held by a free band of the other's (Sight.Holds).
                // ((0.26, auto-resolve 10c) The ASW aircraft's flights this band, to what their side knew as it began,
                // before they search where they got to: FlyToDatums.)
                FlyToDatums(all, round, player, sight.Sees, geo, catalog, Spec);
                sight.Step(round, log.Band, range, rng);
                // ((0.26, auto-resolve step 4) Each hit with its round in the log: applied, or a hit on a target already gone, Overkill.)
                var hits = new List<(Unit Target, double Power, LogRound Round)>();
                var downed = new List<Unit>();
                var incoming = new List<Incoming>();
                // (0.26, auto-resolve step 3, D4) Each surface unit's SAM shots for the band, once: the strikes at its side draw on them first
                // (Intercepted), the missiles that band on what is left (Stopped), ((0.26, step 6, rule 8) then any aircraft in reach, SamsAt).
                // ((0.26, step 6) Its channels x SamShotsPerChannel, at most what its SAM launchers fire in DefenceWindowS: DefenceShots.)
                // ((C: air pursuit) Ships broken off too: they defend themselves against the strikes that pursue them.)
                var samBudget = In(all, round).Concat(Pursued(all)).Where(u => u.Surface).ToDictionary(u => u, u => DefenceShots(u, Spec));

                // Air combat first, both sides at once: air-to-air missiles at the enemy's aircraft, strikers first. What is shot down here
                // strikes nothing. (0.23) Only aircraft that have arrived (In). (0.23: self-defence against fighters) With enemy
                // fighters with missiles there, a fighter's pairs alternate between them and the strikers, the first at a fighter; a striker's
                // own missiles go at those fighters only, SelfDefenceShots a band. (Who is a fighter is taken before either side fires.)
                // (0.26, auto-resolve step 3, D7) Only air-to-air missiles that reach the band's range (AirToAir). (Report 2) Against enemy
                // aircraft none of which is a fighter or a striker (a lone Bear, an unarmed P-3C), a fighter keeps shooting until they are all
                // down or it has nothing left that reaches.
                // (0.26, auto-resolve step 6, rule 5: an aircraft may fire everything it carries in a band, by doctrine: 2
                // AAMs per target (shoot-shoot), at as many targets in reach as it has missiles for) Each fighter fires a pair (AamPair) at each
                // enemy aircraft its side hasn't paired yet this band, as long as it has missiles that reach; a lone non-fighter target, pairs
                // until it is down. The target is picked before the pair flies (before: AamShots singles, the one downed drawn on a hit).
                var shotDown = new List<Unit>();
                List<Unit> air = In(all, round).Where(u => u.Kind == Kind.Aircraft).ToList();
                var armed = new HashSet<Unit>(air.Where(u => Fighter(u, Spec)));
                foreach (bool ours in new[] { true, false })
                {
                    // ((0.26, auto-resolve step 5) Only at aircraft it sees. A side held by the other's free band still defends:
                    // its fighters engage the enemy's strikers alone, nothing else of it fires.)
                    bool held = sight.Holds(ours);
                    // ((0.26, auto-resolve 10c: an AEW aircraft stays at range if it can, EW jammers likewise) A
                    // stand-off aircraft is behind its side's fighters: none of ours fires at it while one of them is up (Screened).)
                    List<Unit> enemyAir = air.Where(u => (u.SideId == player) != ours && sight.Sees(ours, u) && (!held || Striker(u, Spec))
                                                         && !(u.StandsOff && !Striker(u, Spec) && air.Any(f => f.SideId == u.SideId && armed.Contains(f) && !f.Leaving))).ToList();
                    List<Unit> fighters = enemyAir.Where(armed.Contains).ToList(), strikers = enemyAir.Where(a => Striker(a, Spec)).ToList();
                    var paired = new HashSet<Unit>();
                    int pairs = 0;
                    var pairing = new List<Unit>();
                    // ((0.26, auto-resolve step 7) One leaving fires nothing in its parting band: it only defends.)
                    foreach (Unit shooter in air.Where(u => (u.SideId == player) == ours && !u.Leaving))
                    {
                        // ((0.23) One that has struck still fires in self-defence only, as Fighter's comment has it.)
                        bool selfDefence = shooter.Struck || Striker(shooter, Spec);
                        if (held && selfDefence)
                            continue;
                        if (!selfDefence)
                            pairing.Add(shooter);
                        else
                        {
                            for (int shot = 0; shot < (fighters.Count > 0 ? SelfDefenceShots : 0); shot++)
                            {
                                string aam = Best(shooter, Spec, w => AirToAir(w, range));
                                if (aam == null)
                                    break;
                                LogSalvo salvo = Fire(log, shooter, aam, LogPhase.Air);
                                airFight = true;
                                // ((0.26, step 7b: one dispenser round a missile, as the pairs below) The fighter it flies
                                // at picked first, its jammer and dispenser taken off the chance (Through, a round used whether it would
                                // have hit or not), one roll.)
                                Unit downedAircraft = fighters[rng.Next(fighters.Count)];
                                Aimed(salvo, downedAircraft);
                                // ((10d D) The same roll, its chance after; a miss told by what made it (CounteredBy, no roll of its own).)
                                double roll = rng.NextDouble(), chance = Skilled(Pk(Spec(aam), AamPk), shooter) * Through(Spec(aam), downedAircraft) * Evades(armed.Contains(downedAircraft));
                                if (roll < chance)
                                {
                                    shotDown.Add(downedAircraft);
                                    salvo?.Hit(downedAircraft.LogId);
                                }
                                else
                                    salvo?.Miss(1, CounteredBy(downedAircraft, roll, chance));
                            }
                        }
                    }
                    // (The pairs go round the side's fighters, one target each in turn, until no target is left unpaired or no fighter has a
                    // missile that reaches.)
                    bool lone = fighters.Count == 0 && strikers.Count == 0;
                    // ((0.26, auto-resolve step 8: CAP fighters stand at their doctrine CAP station distance from their group
                    // and engage raiders once the raiders are within their air-to-air missile reach of that station, in any band, the opening band
                    // included: the Outer Air Battle) How far a fighter's missile must reach to hit this target: a raider (Striker) at a side with
                    // ships in the fight, from one of that side's fighters, by how near its way in (from the band's range to its release point)
                    // passes the fighter's CAP station (CapReachNm, the doctrine's CapNm); any other, the band's range as before (D7).
                    // ((0.26, auto-resolve 10c: the CAP path from where the raider started) Its way in runs from where it
                    // started (RaidFromNm: a Backfire raid from 300 nm passes the US 150 nm station even when it joins in the 40 nm band), the
                    // band's range when that is farther: before, [band, release] = [40, 100] put the station 50 nm off it and only Phoenixes fired.)
                    bool guarding = Alive(all).Any(u => u.Kind == Kind.Ship && (u.SideId == player) == ours);
                    double Reach(Unit shooter, Unit target) =>
                        guarding && Striker(target, Spec)
                            ? CapReachNm(CapDoctrine(shooter, catalog).CapNm, RaidReleaseNm(target, Spec), Math.Max(range, RaidFromNm(target, all, arrival, raidFrom)))
                            : range;
                    bool Reaches(Unit shooter, Unit target) => Best(shooter, Spec, w => AirToAir(w, Reach(shooter, target))) != null;
                    for (bool any = enemyAir.Count > 0; any;)
                    {
                        any = false;
                        foreach (Unit shooter in pairing)
                        {
                            if (!enemyAir.Any(t => !shotDown.Contains(t) && Reaches(shooter, t)))
                                continue;
                            Unit target;
                            if (lone)
                                target = enemyAir.Where(t => !shotDown.Contains(t) && Reaches(shooter, t)).OrderByDescending(t => t.Value).FirstOrDefault();
                            else
                            {
                                bool fighterFirst = fighters.Count > 0 && (strikers.Count == 0 || pairs % 2 == 0);
                                target = (fighterFirst ? fighters.Concat(strikers) : strikers.Concat(fighters)).Concat(enemyAir)
                                    .FirstOrDefault(t => !shotDown.Contains(t) && !paired.Contains(t) && Reaches(shooter, t));
                            }
                            if (target == null)
                                break;
                            any = true;
                            paired.Add(target);
                            pairs++;
                            for (int m = 0; m < AamPair; m++)
                            {
                                string missile = Best(shooter, Spec, w => AirToAir(w, Reach(shooter, target)));
                                if (missile == null)
                                    break;
                                LogSalvo salvo = Aimed(Fire(log, shooter, missile, LogPhase.Air), target);
                                airFight = true;
                                // ((10d D) The same roll, its chance after; a miss told by what made it: CounteredBy.)
                                double roll = rng.NextDouble(), chance = Skilled(Pk(Spec(missile), AamPk), shooter) * Through(Spec(missile), target) * Evades(armed.Contains(target));
                                if (roll >= chance)
                                    salvo?.Miss(1, CounteredBy(target, roll, chance));
                                else if (shotDown.Contains(target))
                                    salvo?.Results.Add(new LogRound { Fate = RoundFate.Overkill, Target = target.LogId });
                                else
                                {
                                    shotDown.Add(target);
                                    salvo?.Hit(target.LogId);
                                }
                            }
                        }
                    }
                }
                foreach (Unit aircraft in shotDown)
                    log.Down(aircraft);

                // ((0.26, step 6) Whether each side was attacked from the air this band or the last, taken for both before
                // either fires: the side that fires first must not take the other's salvo reserve and massing away in the same band.)
                bool[] attackedBefore = new bool[2];
                foreach (Unit u in In(all, round))
                    if (u.AttackedBand >= round - 1)
                        attackedBefore[u.SideId == player ? 0 : 1] = true;
                foreach (bool ours in new[] { true, false })
                {
                    // ((0.26, auto-resolve step 5) A side held by the other's free band fires nothing at it; it strikes, shoots and hunts only
                    // what it sees, `enemy`: its targeting, a spotter's too, lost from the band after the spotter is.)
                    if (sight.Holds(ours))
                        continue;
                    // ((0.26, auto-resolve step 7) Those leaving fire nothing in their parting band: they only defend (SAMs, guns, CIWS, ECM).)
                    List<Unit> side = In(all, round).Where(u => (u.SideId == player) == ours && !u.Leaving).ToList();
                    List<Unit> enemy = In(all, round).Where(u => (u.SideId == player) != ours && sight.Sees(ours, u)).ToList();
                    List<Unit> enemySurface = enemy.Where(u => u.Surface).ToList();
                    // ((0.26, step 5) What defends against its raiders: every surface unit of theirs in the fight, seen or not; (0.26, step 6,
                    // rule 7) of the target's own formation (its group: Unit.Group), the target itself first.)
                    List<Unit> defenders = In(all, round).Where(u => (u.SideId == player) != ours && u.Surface).ToList();
                    // ((C) A ship broken off, pursued: those of its group broken off with it defend it.)
                    List<Unit> withdrawn = Pursued(all).Where(u => (u.SideId == player) != ours).ToList();
                    List<Unit> Defenders(Unit target) => (target.Broke ? withdrawn : defenders).Where(d => d == target || d.Group == target.Group).ToList();
                    // ((C: air pursuit) The enemy's ships broken off that its side still sees: its strike aircraft still go for them,
                    // AirPursuer.)
                    List<Unit> strikeAt = enemySurface.Concat(Pursued(all).Where(u => (u.SideId == player) != ours && sight.Sees(ours, u))).ToList();
                    List<Unit> enemySubs = enemy.Where(u => u.Kind == Kind.Submarine).ToList();
                    // What the side expects its strikes and salvos this band to do to each target (Aim, Expect); (0.26, step 6) its rounds this
                    // band at ships and units ashore, and those at the enemy's biggest threat (ThreatShare).
                    var pending = new Dictionary<Unit, double>();
                    // ((0.26, auto-resolve 10d H: every SEAD striker in a band picked the same emitter, 24
                    // anti-radiation hits a Midway battle, many on ships already silenced) The anti-radiation hits this band's SEAD strikers
                    // expect on each ship (ArmClaimed: rounds x MissileLeak), apart from `pending` (an ARM does her hull no harm): a SEAD
                    // striker goes for an emitter not yet claimed to ArmSilences.)
                    var armClaims = new Dictionary<Unit, double>();
                    Unit threat = threats[ours ? 0 : 1];
                    int volley = 0, atThreat = 0;
                    // ((0.26, auto-resolve step 8) The submarines that fired their surprise spread this band: ShootTorpedo.)
                    var spreadDone = new HashSet<Unit>();
                    // (Whether it was attacked this band or the last, as the band began (attackedBefore): no salvo reserve then, no holding to
                    // mass.)
                    bool underAttack = attackedBefore[ours ? 0 : 1];
                    void Count(Unit target, int rounds)
                    {
                        volley += rounds;
                        if (target == threat)
                            atThreat += rounds;
                        // ((0.26, auto-resolve step 7) A weapon at it this band: a convoy's merchant attacked, the convoy scatters after it.)
                        target.ShotAtBand = round;
                    }
                    // ((0.26, auto-resolve step 7, rule 4) A unit leaving, in its parting band, is fired at only by an enemy that can catch
                    // it: an aircraft, an undetected submarine (rule 3a), a ship or a submarine faster than it (its speed under its damage).)
                    bool Catches(Unit shooter, Unit target) =>
                        !target.Leaving || shooter.Kind == Kind.Aircraft || shooter.Kind == Kind.Submarine && !sight.Sees(!ours, shooter)
                        || (shooter.Kind == Kind.Ship || shooter.Kind == Kind.Submarine) && shooter.Knots > target.Knots + 1e-9;
                    bool InReach(WeaponSpec w, Unit shooter, Unit target)
                    {
                        double nm = geo.Nm(shooter, target);
                        return w.RangeNm >= nm - 1e-9 && w.MinRangeNm <= nm + 1e-9 && Catches(shooter, target);
                    }
                    // ((0.26, auto-resolve step 7, rule 7) Whether a shooter fires its salvo reserve too this band (worked out once a band): it
                    // is badly damaged (DamagedAlone of its capacity), a capital ship (a carrier, Commander.CapitalTonnes and more) is in its
                    // anti-ship missiles' reach, or the ships in that reach are at least NumerousBeyond (two) more than the doctrine salvos its
                    // launchers make this band (their rounds over the salvo at the most valuable of them): ReserveReleased. (The side-wide
                    // "attacked this band or the last" releases it too: underAttack, step 6, kept for "missiles inbound it can't stop".)
                    var releases = new Dictionary<Unit, bool>();
                    bool Releases(Unit shooter)
                    {
                        if (releases.TryGetValue(shooter, out bool r))
                            return r;
                        return releases[shooter] = ReleasesReserve(shooter);
                    }
                    bool ReleasesReserve(Unit shooter)
                    {
                        bool damaged = shooter.Capacity > 0 && shooter.Kind != Kind.Land && shooter.Damage >= DamagedAlone * shooter.Capacity - 1e-9;
                        var missiles = shooter.Magazine.Where(e => e.Value > 0 && Spec(e.Key) is WeaponSpec w && w.Missile && w.PrimaryAsuw).ToList();
                        List<Unit> reach = enemySurface.Where(t => missiles.Any(e => Hits(Spec(e.Key), t) && InReach(Spec(e.Key), shooter, t))).ToList();
                        List<Unit> ships = reach.Where(t => t.Kind == Kind.Ship).ToList();
                        int rounds = missiles.Where(e => ships.Any(t => Hits(Spec(e.Key), t) && InReach(Spec(e.Key), shooter, t)))
                            .Sum(e => Math.Min(e.Value, Allow(shooter, e.Key, "ssm", Salvo)));
                        Unit first = ships.OrderByDescending(t => t.Value).ThenBy(t => t.Battle?.Tag, StringComparer.Ordinal).FirstOrDefault();
                        Doctrine doctrine = shooter.Doctrine ?? Doctrine.Generic;
                        int salvo = first == null ? 1 : Math.Max(doctrine.MinSalvo, (int)Math.Ceiling(doctrine.SalvoFactor * DefenceOf(first) - 1e-9));
                        return ReserveReleased(damaged, reach.Any(t => t.Capital), ships.Count, rounds, salvo);
                    }

                    // Strikes, with the weapons made for it (Strike): SAMs, then guns and CIWS over the target, at them first (Intercepted).
                    // (0.23) A striker that arrives later, in the band it arrives in.
                    if (strikeAt.Count > 0)
                    {
                        bool CanHit(Unit striker, string ammo) => strikeAt.Any(t => May(striker, Spec(ammo), t));
                        // ((0.26, auto-resolve step 5) From the band it arrives in, or the first after it in which it sees a target: once.)
                        foreach (Unit striker in side.Where(u => u.Kind == Kind.Aircraft && u.JoinsAt <= round && !u.Struck
                                                                 && u.Magazine.Any(w => w.Value > 0 && Strike(Spec(w.Key)) && CanHit(u, w.Key))))
                        {
                            // The raid goes for one target at a time: ((0.26, step 6, rule 6) the commander's, Aim: the most valuable not yet
                            // expected crippled, a share for the biggest threat; all expected crippled, the most valuable not yet as good as sunk,
                            // Target) of those its weapons can hit. ((0.26, D2) A helicopter's bombs not at a ship: May.)
                            List<string> carried = striker.Magazine.Where(w => w.Value > 0 && Strike(Spec(w.Key)) && CanHit(striker, w.Key)).Select(w => w.Key).ToList();
                            // ((0.26, auto-resolve 10d C) A carrier wing's bomb-only striker only at a ship whose SAMs are out (WingMay): none, it
                            // holds off this band.)
                            // ((10d C) An anti-radiation missile only where its shooter stays outside the target's formation's SAMs: MayAt.)
                            List<Unit> aims = strikeAt.Where(t => carried.Any(w => MayAt(striker, Spec(w), t, all, geo)) && WingMay(striker, t, carried, all, geo, Spec)).ToList();
                            // ((0.26, auto-resolve 10d H) A SEAD striker (anti-radiation missiles aboard) at an emitter its side's SEAD this band
                            // hasn't yet claimed enough to silence her (ArmSilences expected hits: a pair of strikers with two Shrikes each);
                            // at one claimed only with another weapon it would let go at her there (a stand-off one, or one over a ship that can't
                            // fight back, as the release below), its ARMs kept aboard; none, it holds off this band (its ARMs for an emitter
                            // still radiating later). (The A-7E's gun is aboard with its Shrikes: by the weapons it would let go, not all of them.)
                            bool Claimed(Unit t) => t.Kind == Kind.Ship && armClaims.TryGetValue(t, out double claimed) && claimed >= ArmSilences - 1e-9;
                            bool sead = carried.Any(w => Spec(w).AntiRadiation);
                            if (sead)
                                aims = aims.Where(t => !Claimed(t) || carried.Any(w => !Spec(w).AntiRadiation && MayAt(striker, Spec(w), t, all, geo)
                                                                                      && (ReleaseNm(Spec(w)) > 0 || CantFightBack(t, all, geo, Spec)))).ToList();
                            if (aims.Count == 0)
                                continue;
                            striker.Struck = true;
                            Unit target = Aim(aims, pending, threat, volley, atThreat, rng) ?? Target(aims, pending, rng);
                            carried = carried.Where(w => MayAt(striker, Spec(w), target, all, geo)).ToList();
                            // ((10d H) At an emitter already claimed, its anti-radiation missiles stay aboard.)
                            if (sead && Claimed(target))
                                carried = carried.Where(w => !Spec(w).AntiRadiation).ToList();
                            // ((0.26, auto-resolve step 5) Attacked from the air: a silent target's group switches its radars on after the band.)
                            target.AttackedBand = round;
                            // ((10c) Its target: how far its carrier is from the fight when it goes home to rearm, Rearm.)
                            striker.LastTarget = target;
                            // Where it lets go (ReleaseNm): a stand-off missile from its range, never nearer than its minimum; over the target
                            // with bombs, rockets or torpedoes, or a missile that short. (0.26, auto-resolve step 3, D1:
                            // stand-off missiles go first, from their own range; the aircraft then goes over the target with its bombs only if
                            // the target's SAMs and guns are knocked out or empty, otherwise it goes home with them) Its stand-off missiles
                            // first, from their own range. Then the rest over the target only when the target can't fight back any more
                            // (DefencesDown); else it turns for home with them (struck: Leave).
                            List<string> standOff = carried.Where(w => ReleaseNm(Spec(w)) > 0).ToList();
                            List<string> over = carried.Where(w => ReleaseNm(Spec(w)) <= 0).ToList();
                            // (Step 3) One roll for all its stand-off missiles, at the farthest of their release points;
                            // the pass over the target with the rest is a second run in and keeps a roll of its own.
                            bool lost = false;
                            if (standOff.Count > 0)
                            {
                                if (Intercepted(striker, target, standOff.Max(w => ReleaseNm(Spec(w))), samBudget, Defenders(target), Spec, rng, log, sight, geo))
                                    lost = true;
                                else
                                    Release(striker, standOff, target);
                            }
                            // ((0.26, auto-resolve 10d C: one rule for bombs over a ship) CantFightBack: as a carrier wing's
                            // bomb-only striker's (WingMay).)
                            if (!lost && over.Count > 0 && (standOff.Count == 0 || CantFightBack(target, all, geo, Spec)))
                            {
                                if (Intercepted(striker, target, 0, samBudget, Defenders(target), Spec, rng, log, sight, geo))
                                    lost = true;
                                else
                                    Release(striker, over, target);
                            }
                            if (lost)
                                downed.Add(striker);
                        }
                    }

                    // A striker's weapons let go at its target (`carried`: those for it): missiles on their way (met by the target side's
                    // SAMs, Stopped), the rest hit or miss at once.
                    void Release(Unit striker, IEnumerable<string> carried, Unit target)
                    {
                        foreach (string ammo in carried)
                        {
                            WeaponSpec spec = Spec(ammo);
                            int rounds = striker.Magazine[ammo];
                            LogSalvo salvo = Aimed(Fire(log, striker, ammo, LogPhase.Strike, rounds), target);
                            Count(target, rounds);
                            double power = spec.Power * HitFactor(spec, target);
                            if (spec.Missile)
                            {
                                incoming.AddRange(Enumerable.Range(0, rounds).Select(_ => new Incoming { Target = target, Weapon = spec, Salvo = salvo, Shooter = striker }));
                                // ((10d C) An anti-radiation missile does a ship's hull no harm: nothing expected of it. ((10d H) Its hits claimed
                                // on her radars instead: armClaims.)
                                if (!(spec.AntiRadiation && target.Kind == Kind.Ship))
                                    Expect(pending, target, rounds * power * MissileLeak);
                                else
                                    armClaims[target] = (armClaims.TryGetValue(target, out double claimed) ? claimed : 0) + rounds * MissileLeak;
                                continue;
                            }
                            // ((0.26, auto-resolve 10c) An air-dropped torpedo by its guidance, the ship alerted (TorpedoChance:
                            // TorpedoDetectedFactor), its decoys against it (TorpedoDecoy).)
                            bool torpedo = spec.Category == AmmoCategory.Torpedo;
                            double chance = spec.Category == AmmoCategory.Rocket ? RocketHit : spec.Category == AmmoCategory.Gun ? GunHit
                                : torpedo ? TorpedoChance(spec, striker, 0, false) : BombHit;
                            if (FightsBack(target, Spec))
                                chance *= DefendedBombShare;
                            // ((Rework M1d) The player's background on its crew.)
                            chance = Skilled(chance, striker, target.Kind == Kind.Submarine);
                            int missed = 0;
                            for (int i = 0; i < rounds; i++)
                                if (torpedo && Decoyed(spec, striker, target, false, salvo, rng))
                                    continue;
                                else if (rng.NextDouble() < chance)
                                {
                                    hits.Add((target, power, salvo?.Hit(target.LogId, power)));
                                    Expect(pending, target, power);
                                }
                                else
                                    missed++;
                            salvo?.Miss(missed);
                        }
                    }

                    // Surface missiles from ships, submarines and batteries ashore, where their range reaches: anti-ship missiles first; a
                    // SAM's anti-ship mode only at short range, when none are left, and never below SamReserve of its load (those SAMs are
                    // what defends the ship). (0.26, auto-resolve step 3) Never inside the missile's minimum (MinRangeNm), as the game's own
                    // launchers hold their fire. (D10) A SAM's anti-ship mode only at ships, never at units ashore.
                    // (0.26, auto-resolve step 6) Each shooter at its own distance to each target (InReach: Geometry.Nm), as many as its
                    // launchers fire in the band (Allow; before, Salvo 4 a band whatever it had). The commander picks the target (Aim: the most
                    // valuable not yet expected crippled, ThreatShare kept for the biggest threat); its navy's doctrine (the battle AI's
                    // SalvoPlanner: doctrine sets salvo size and reserve; rule 6 picks targets) sizes the salvo: MinSalvo, or SalvoFactor
                    // missiles a point of the target's air defence (its AAW and its group-mates' at SalvoPlanner.NeighbourShare: DefenceOf), all
                    // there is at a carrier for an AllInOnCarrier navy; each shooter keeping SalvoReserve of what it has aboard for a second salvo
                    // (none at a carrier, nor when its side was attacked this band or the last). A HoldsFireToMass navy (VMF, PLAN) whose ready
                    // rounds fall short of its salvo holds its fire on that target for up to MassBands bands (its MassHoldMinutes in half-hour
                    // bands, rounded up: one), while it isn't under attack nor firing unseen in a free band of its own, and the next band would bring more missiles within reach (its massed
                    // salvo then flies at once) and the target will still be in the fight for it ((units 0.9.2) Stays: not
                    // leaving now, its side not breaking off after this band); else it fires what it has. The salvo goes round the able shooters one round each in turn. Then the
                    // commander picks again (another salvo at the same target if it isn't expected crippled yet); every target in reach expected
                    // crippled, or nothing left that may fire, it holds its fire.
                    if (enemySurface.Count > 0)
                    {
                        List<Unit> shooters = side.Where(u => u.Kind != Kind.Aircraft).ToList();
                        var closed = new HashSet<Unit>();
                        bool massing = false;
                        for (int salvos = 0; salvos < 200; salvos++)
                        {
                            List<Unit> open = enemySurface.Where(t => !closed.Contains(t) && shooters.Any(s => Usable(s, t) > 0)).ToList();
                            Unit target = open.Count > 0 ? Aim(open, pending, threat, volley, atThreat, rng) : null;
                            if (target == null)
                                break;
                            List<Unit> able = shooters.Where(s => Usable(s, target) > 0).ToList();
                            Doctrine d = able.OrderByDescending(s => s.Value).First().Doctrine ?? Doctrine.Generic;
                            int needed = Math.Max(d.MinSalvo, (int)Math.Ceiling(d.SalvoFactor * DefenceOf(target) - 1e-9));
                            int ready = able.Sum(s => Usable(s, target));
                            if (d.HoldsFireToMass && ready < needed && !underAttack && !sight.Holds(!ours) && massHeld[ours ? 0 : 1] < MassBands(d) && Brings(shooters, target)
                                && Stays(target))
                            {
                                massing = true;
                                closed.Add(target);
                                continue;
                            }
                            int size = target.IsCarrier && d.AllInOnCarrier ? ready : Math.Min(needed, ready);
                            for (int fired = 0; fired < size;)
                            {
                                bool any = false;
                                foreach (Unit shooter in able)
                                {
                                    if (fired >= size)
                                        break;
                                    string ammo = Usable(shooter, target) > 0 ? BestAt(shooter, target) : null;
                                    if (ammo == null)
                                        continue;
                                    Launch(shooter, ammo, target);
                                    fired++;
                                    any = true;
                                }
                                if (!any)
                                    break;
                            }
                        }
                        if (massing)
                            massHeld[ours ? 0 : 1]++;
                        // A SAM's anti-ship mode, by a shooter with no anti-ship missile in reach of anything.
                        foreach (Unit shooter in shooters)
                            while (SamAtShips(shooter))
                            {
                            }
                    }

                    // What a shooter may put into a salvo at a target: of each anti-ship missile reaching it, what its launchers fire this band,
                    // less its doctrine's reserve.
                    int Usable(Unit shooter, Unit target)
                    {
                        int rounds = 0;
                        foreach (var entry in shooter.Magazine)
                        {
                            WeaponSpec w = Spec(entry.Key);
                            if (entry.Value > 0 && w.Missile && w.PrimaryAsuw && Hits(w, target) && InReach(w, shooter, target))
                                rounds += Math.Max(0, Math.Min(Allow(shooter, entry.Key, "ssm", Salvo), entry.Value - Keep(shooter, entry.Key, target)));
                        }
                        return rounds;
                    }

                    // (Of what it had aboard as the band began (Unit.BandStart): a second salvo in the band doesn't eat
                    // into the reserve the first kept.)
                    int Keep(Unit shooter, string ammo, Unit target) =>
                        target.IsCarrier || underAttack || Releases(shooter) ? 0
                        : (int)Math.Floor((shooter.Doctrine ?? Doctrine.Generic).SalvoReserve
                                          * (shooter.BandStart.TryGetValue(ammo, out int start) ? start : shooter.Magazine[ammo]) + 1e-9);

                    // Its longest-ranged anti-ship missile that reaches the target and may still be fired.
                    string BestAt(Unit shooter, Unit target) =>
                        shooter.ByRange.Where(k => shooter.Magazine[k] > 0 && Spec(k) is WeaponSpec w && w.Missile && w.PrimaryAsuw && Hits(w, target) && InReach(w, shooter, target)
                                                    && Allow(shooter, k, "ssm", Salvo) > 0 && shooter.Magazine[k] - Keep(shooter, k, target) > 0)
                            .FirstOrDefault();

                    // Whether the next band brings more of the side's anti-ship missiles within reach of the target.
                    bool Brings(List<Unit> shooters, Unit target)
                    {
                        if (round + 1 >= schedule.Count)
                            return false;
                        double next = schedule[round + 1];
                        return shooters.Any(s => s.Magazine.Any(e => e.Value > 0 && Spec(e.Key) is WeaponSpec w && w.Missile && w.PrimaryAsuw && Hits(w, target)
                                                                     && !InReach(w, s, target) && w.RangeNm >= next - 1e-9 && w.MinRangeNm <= next + 1e-9));
                    }

                    // ((Units 0.9.2: benchmark N1's Kirov group held its SS-N-19 at two Spruances that broke
                    // off, and never fired) Whether the target will still be in the fight for a massed salvo next band: it is not leaving now (in
                    // its parting band), and its side's warships would not break off together after this band by the break-off rule as things
                    // stand when the hold is weighed (WouldBreakOff: a reading, the band's fire may still change it). Not so: the side fires what
                    // it has now. (Asked only when every other condition to hold already holds.)
                    bool Stays(Unit target) =>
                        !target.Leaving && !WouldBreakOff(all, player, !ours, round, sight, Spec, catalog, geo, orders?.FightToEnd ?? fightToEnd, decks);

                    bool SamAtShips(Unit shooter)
                    {
                        // ((10d C) Her SAM radars out to an anti-radiation missile: no SAM of hers flies.)
                        if (shooter.SamsDown)
                            return false;
                        if (enemySurface.Any(t => shooter.Magazine.Any(e => e.Value > 0 && Spec(e.Key) is WeaponSpec w && w.Missile && w.PrimaryAsuw && Hits(w, t) && InReach(w, shooter, t))))
                            return false;
                        foreach (var entry in shooter.Magazine.Where(w => w.Value > 0).OrderByDescending(w => w.Value).ToList())
                        {
                            WeaponSpec w = Spec(entry.Key);
                            if (!w.Missile || w.PrimaryAsuw || !w.Asuw || entry.Value <= shooter.Loaded[entry.Key] * SamReserve || Allow(shooter, entry.Key, "ssm", Salvo) <= 0)
                                continue;
                            List<Unit> inReach = enemySurface.Where(t => t.Kind == Kind.Ship && Hits(w, t) && InReach(w, shooter, t) && geo.Nm(shooter, t) <= ShortNm + 1e-9).ToList();
                            Unit target = inReach.Count > 0 ? Aim(inReach, pending, threat, volley, atThreat, rng) : null;
                            if (target == null)
                                continue;
                            Launch(shooter, entry.Key, target);
                            return true;
                        }
                        return false;
                    }

                    void Launch(Unit shooter, string ammo, Unit target)
                    {
                        LogSalvo salvo = Aimed(Fire(log, shooter, ammo, LogPhase.Missile), target);
                        Take(shooter, ammo, "ssm", Salvo, 1);
                        Count(target, 1);
                        incoming.Add(new Incoming { Target = target, Weapon = Spec(ammo), Salvo = salvo, Shooter = shooter });
                        Expect(pending, target, Spec(ammo).Power * MissileLeak);
                    }

                    // Guns at ships and targets ashore (and gun batteries' at ships: GroundGunHit a round, unguided at a moving ship).
                    // ((0.26, step 6) At those its own distance from them is within its reach, in any band.)
                    if (enemySurface.Count > 0)
                        foreach (Unit shooter in side.Where(u => u.Kind == Kind.Ship || u.Kind == Kind.Land))
                            foreach (var weapon in shooter.Magazine.Where(w => w.Value > 0).ToList())
                            {
                                WeaponSpec spec = Spec(weapon.Key);
                                if (spec.Category != AmmoCategory.Gun)
                                    continue;
                                List<Unit> targets = enemySurface.Where(t => Hits(spec, t) && geo.Nm(shooter, t) <= spec.RangeNm + 1e-9 && Catches(shooter, t)).ToList();
                                if (targets.Count == 0)
                                    continue;
                                // ((0.26, auto-resolve step 8: guns spread their fire like the commander) The burst's rounds
                                // go round by round at the commander's target (Aim: the most valuable not yet expected crippled, its hit chance x
                                // Power expected a round), a salvo for each target; none once every target in reach is expected crippled. Before, the
                                // whole burst at one target by lot (ByValue): an Iowa's 20 rounds at one battery, most of them overkill.)
                                double hit = Skilled(shooter.Kind == Kind.Land ? GroundGunHit : GunHit, shooter);
                                var bursts = new List<(Unit Target, int Rounds)>();
                                for (int i = 0, burst = Math.Min(GunBurst, weapon.Value); i < burst; i++)
                                {
                                    Unit aim = Aim(targets, pending, threat, volley, atThreat, rng);
                                    if (aim == null)
                                        break;
                                    Expect(pending, aim, hit * spec.Power);
                                    // (Each round counted as it is aimed: the threat share sees the burst so far.)
                                    Count(aim, 1);
                                    if (bursts.Count > 0 && bursts[bursts.Count - 1].Target == aim)
                                        bursts[bursts.Count - 1] = (aim, bursts[bursts.Count - 1].Rounds + 1);
                                    else
                                        bursts.Add((aim, 1));
                                }
                                foreach (var (target, rounds) in bursts)
                                {
                                    LogSalvo salvo = Aimed(Fire(log, shooter, weapon.Key, LogPhase.Gun, rounds), target);
                                    int missed = 0;
                                    for (int i = 0; i < rounds; i++)
                                        if (rng.NextDouble() < hit)
                                            hits.Add((target, spec.Power, salvo?.Hit(target.LogId, spec.Power)));
                                        else
                                            missed++;
                                    salvo?.Miss(missed);
                                }
                            }

                    // Torpedoes at ships: anti-ship torpedoes; an anti-submarine one (Mk 46 Mod 5: ASW first) from a surface ship only with no
                    // submarine about (a submarine's Mk 48 is its torpedo for both).
                    // (0.26, auto-resolve step 6, rule 4: torpedoes fire in every band they reach (the 65-76 from 54 nm), not only at
                    // 12/3 nm) In every band, at the ships within the torpedo's reach of the shooter (D8); as many as its tubes fire (Allow; before,
                    // TorpedoSalvo 2 a band), each at the commander's target (Aim, its TorpedoChance of its Power expected, less its decoys' share), a heavyweight's counted at
                    // HitFactor.
                    List<Unit> enemyShips = enemySurface.Where(u => u.Kind == Kind.Ship).ToList();
                    // ((0.26, auto-resolve step 7, rule 3a) And the enemy's ships broken off that its side still holds: an undetected submarine
                    // keeps attacking those it can reach, the parting band doesn't limit it (ShootTorpedo).)
                    List<Unit> brokeShips = all.Where(u => u.Broke && !u.Down && u.Kind == Kind.Ship && (u.SideId == player) != ours && sight.Sees(ours, u)).ToList();
                    if (enemyShips.Count > 0 || brokeShips.Count > 0)
                    {
                        List<Unit> tubes = side.Where(u => u.Kind == Kind.Ship || u.Kind == Kind.Submarine).ToList();
                        for (bool fired = true; fired;)
                        {
                            fired = false;
                            foreach (Unit shooter in tubes)
                                fired |= ShootTorpedo(shooter);
                        }
                    }

                    bool ShootTorpedo(Unit shooter)
                    {
                        // ((0.26, step 8) A submarine's surprise spread is its whole torpedo attack in that band: from the next band it fires as
                        // any other, at the commander's target.)
                        if (spreadDone.Contains(shooter))
                            return false;
                        foreach (string key in shooter.ByRange)
                        {
                            var entry = new KeyValuePair<string, int>(key, shooter.Magazine[key]);
                            if (entry.Value <= 0)
                                continue;
                            WeaponSpec w = Spec(entry.Key);
                            if (!w.Asuw || w.Category != AmmoCategory.Torpedo || !(w.PrimaryAsuw || shooter.Kind == Kind.Submarine || enemySubs.Count == 0)
                                || Allow(shooter, entry.Key, "torpedo", TorpedoSalvo) <= 0)
                                continue;
                            bool unseen = shooter.Kind == Kind.Submarine && !sight.Sees(!ours, shooter);
                            List<Unit> inReach = (unseen ? enemyShips.Concat(brokeShips) : enemyShips)
                                .Where(t => geo.Nm(shooter, t) <= w.RangeNm + 1e-9 && Catches(shooter, t)).ToList();
                            // ((0.26, auto-resolve step 8: in its surprise band a submarine fires a spread at several ships at once,
                            // as many targets as it has tubes ready, about 1-2 torpedoes each, merchants and escorts alike by value, all before
                            // anyone can react; afterwards normal targeting) Once, in the band it first attacks in, unseen: SurpriseSpread.)
                            if (unseen && inReach.Count > 0 && (shooter.OpenedBand < 0 || shooter.OpenedBand == round) && spreadDone.Add(shooter))
                            {
                                int ready = Math.Min(entry.Value, Math.Min(Allow(shooter, entry.Key, "torpedo", TorpedoSalvo), TubesReady(shooter, entry.Key)));
                                List<Unit> marks = inReach.OrderByDescending(t => t.Value).ThenBy(t => t.Battle?.Tag, StringComparer.Ordinal).Take(ready).ToList();
                                // (One each first, the most valuable first; then each topped up, in the same order, to its navy's shot at it:
                                // TorpedoSalvo, 1-2, or TorpedoSalvoHvu at a carrier or an amphibious ship, as the doctrines have it.)
                                Doctrine sd = shooter.Doctrine ?? Doctrine.Generic;
                                var each = marks.Select(_ => 1).ToArray();
                                int spare = ready - marks.Count;
                                for (int m = 0; m < marks.Count && spare > 0; m++)
                                {
                                    int more = Math.Min(spare, Math.Max(1, marks[m].IsCarrier || marks[m].Amphibious ? sd.TorpedoSalvoHvu : sd.TorpedoSalvo) - 1);
                                    each[m] += more;
                                    spare -= more;
                                }
                                for (int m = 0; m < marks.Count; m++)
                                {
                                    int n = each[m];
                                    if (n <= 0)
                                        continue;
                                    Unit mark = marks[m];
                                    LogSalvo shot = Aimed(Fire(log, shooter, entry.Key, LogPhase.Torpedo, n), mark);
                                    Take(shooter, entry.Key, "torpedo", TorpedoSalvo, n);
                                    Count(mark, n);
                                    double hitPower = w.Power * HitFactor(w, mark);
                                    // ((0.26, auto-resolve 10c: guidance x situation) Unseen: by its guidance and distance (TorpedoChance),
                                    // no decoy against it (neither the towed Nixie nor noisemakers: the target isn't alerted, TorpedoDecoy).)
                                    double markChance = TorpedoChance(w, shooter, geo.Nm(shooter, mark), true);
                                    int misses = 0;
                                    for (int i = 0; i < n; i++)
                                    {
                                        Expect(pending, mark, markChance * (1 - EffectiveDecoy(TorpedoDecoy(w, shooter, mark, true).Chance, w)) * hitPower);
                                        if (Decoyed(w, shooter, mark, true, shot, rng))
                                            continue;
                                        if (rng.NextDouble() < markChance)
                                            hits.Add((mark, hitPower, shot?.Hit(mark.LogId, hitPower)));
                                        else
                                            misses++;
                                    }
                                    shot?.Miss(misses);
                                }
                                return true;
                            }
                            Unit target = inReach.Count > 0 ? Aim(inReach, pending, threat, volley, atThreat, rng) : null;
                            if (target == null)
                                continue;
                            // ((0.26, step 6, the doctrines) A submarine fires its navy's TorpedoSalvo a shot, TorpedoSalvoHvu at a carrier or an
                            // amphibious ship (SubCommander's); a surface ship one at a time.)
                            Doctrine d = shooter.Doctrine ?? Doctrine.Generic;
                            int spread = shooter.Kind != Kind.Submarine ? 1 : target.IsCarrier || target.Amphibious ? d.TorpedoSalvoHvu : d.TorpedoSalvo;
                            spread = Math.Max(1, Math.Min(spread, Math.Min(entry.Value, Allow(shooter, entry.Key, "torpedo", TorpedoSalvo))));
                            LogSalvo salvo = Aimed(Fire(log, shooter, entry.Key, LogPhase.Torpedo, spread), target);
                            Take(shooter, entry.Key, "torpedo", TorpedoSalvo, spread);
                            Count(target, spread);
                            double power = w.Power * HitFactor(w, target);
                            // ((0.26, auto-resolve 10c: guidance x situation) By its guidance, the distance and whether the target's side
                            // holds the submarine (TorpedoChance), the target's decoys against it (TorpedoDecoy).)
                            double chance = Skilled(TorpedoChance(w, shooter, geo.Nm(shooter, target), unseen), shooter, target.Kind == Kind.Submarine);
                            int missed = 0;
                            for (int i = 0; i < spread; i++)
                            {
                                Expect(pending, target, chance * (1 - EffectiveDecoy(TorpedoDecoy(w, shooter, target, unseen).Chance, w)) * power);
                                if (Decoyed(w, shooter, target, unseen, salvo, rng))
                                    continue;
                                if (rng.NextDouble() < chance)
                                    hits.Add((target, power, salvo?.Hit(target.LogId, power)));
                                else
                                    missed++;
                            }
                            salvo?.Miss(missed);
                            return true;
                        }
                        return false;
                    }

                    // Anti-submarine weapons at submarines: aircraft at any range (over the submarine); ships and submarines in a band they
                    // reach (0.26, auto-resolve step 3, report 4a), and in the close band those that reach less (depth charges) too.
                    // (0.26, auto-resolve step 6) Each hunter at its own distance to each submarine (Geometry.Nm), as many as its launchers fire
                    // (Allow; an RBU a pattern, its SalvoFireAmount rockets, one roll: before, AswShots 2 a band), each at the commander's
                    // target (Aim: AswHit of its Power expected against the submarine's capacity); a hit damages the boat (Struck), no longer a
                    // kill in itself.
                    // ((0.26, auto-resolve 10c: find, fly over, drop) An ASW aircraft holding a submarine with its own
                    // sensors (within its search reach of where it flew this band, FlyToDatums) is over it (AdoptDatum).)
                    foreach (Unit aircraft in side.Where(u => u.Kind == Kind.Aircraft && Has(u, Spec, w => w.AswWeapon)))
                        AdoptDatum(aircraft, sight.Localized(aircraft), round);
                    if (enemySubs.Count > 0)
                    {
                        List<Unit> hunters = side.Where(u => u.Kind != Kind.Land).ToList();
                        for (bool fired = true; fired;)
                        {
                            fired = false;
                            foreach (Unit hunter in hunters)
                                fired |= HuntSub(hunter);
                        }
                    }

                    bool HuntSub(Unit hunter)
                    {
                        foreach (string key in hunter.ByRange)
                        {
                            var entry = new KeyValuePair<string, int>(key, hunter.Magazine[key]);
                            if (entry.Value <= 0)
                                continue;
                            WeaponSpec w = Spec(entry.Key);
                            if (!w.AswWeapon || Allow(hunter, entry.Key, "asw", AswShots) <= 0)
                                continue;
                            // (In the close band a ship closes over the boat: its weapons reach it within the band's
                            // range too, never farther than its real distance allows.)
                            // ((0.26, step 7) A submarine leaving, only by a hunter that can catch it: Catches.)
                            // ((0.26, auto-resolve 10c) An aircraft only at a submarine it is over (its datum, Unit.Datum)
                            // or holds with its own sensors (CanDrop): it drops from on top, whatever the band's range; before, at any submarine its
                            // side held, from wherever it was.)
                            List<Unit> inReach = enemySubs.Where(s => (hunter.Kind == Kind.Aircraft ? CanDrop(hunter, s, sight.Localized(hunter))
                                                                       : geo.Nm(hunter, s) <= Math.Max(w.RangeNm, range <= 3 ? range : 0) + 1e-9) && Catches(hunter, s)).ToList();
                            Unit sub = inReach.Count > 0 ? Aim(inReach, pending, null, 0, 0, rng) : null;
                            if (sub == null)
                                continue;
                            int pattern = Math.Min(entry.Value, hunter.Launchers?.Where(l => l.Ammo.Contains(entry.Key)).Select(l => l.Salvo).DefaultIfEmpty(1).Max() ?? 1);
                            LogSalvo salvo = Aimed(Fire(log, hunter, entry.Key, LogPhase.Asw, pattern), sub);
                            Take(hunter, entry.Key, "asw", AswShots, pattern);
                            if (hunter.Kind == Kind.Aircraft)
                            {
                                // (Over it as it drops: its datum now.)
                                hunter.Datum = sub;
                                hunter.DatumNm = 0;
                                hunter.OverBand = round;
                                hunter.LastTarget = sub;
                            }
                            // (Attacked: a diesel boat stays down on its batteries.)
                            foreach (Unit boat in enemySubs)
                                boat.AttackedBand = round;
                            bool guided = w.Category == AmmoCategory.Torpedo || w.Missile;
                            // (A torpedo at a boat: its reliability, and the boat's noisemakers first
                            // (TorpedoDecoy: the whole attack decoyed, its rounds logged so).)
                            bool torpedo = w.Category == AmmoCategory.Torpedo;
                            double chance = torpedo ? AswTorpedoChance(w) : guided ? AswHit : UnguidedAswHit;
                            double power = w.Power > 0 ? w.Power : WeaponSpec.UsualPower(w.Category);
                            // ((0.26, step 6: an RBU/ASW-rocket pattern = one salvo attack: one roll with a better hit chance than
                            // a single rocket and the power of several rockets) An unguided pattern of n rockets (the launcher's
                            // SalvoFireAmount: an RBU-6000 12, an RBU-1000 6) is one attack: PatternRockets(n) = √n rockets' worth on the
                            // boat, its chance 1 − (1 − UnguidedAswHit)^√n and its Power √n rockets' (RBU-6000: 36 %, 48.5 against a
                            // Victor III's 34: sunk on a hit).)
                            if (!guided && pattern > 1)
                            {
                                double worth = PatternRockets(pattern);
                                chance = 1 - Math.Pow(1 - UnguidedAswHit, worth);
                                power *= worth;
                            }
                            // ((Rework M1d) The player's background on the hunter's crew, the ASW specialist's at a submarine.)
                            chance = Skilled(chance, hunter, true);
                            Expect(pending, sub, chance * (torpedo ? 1 - EffectiveDecoy(TorpedoDecoy(w, hunter, sub, false).Chance, w) : 1) * power);
                            if (torpedo && Decoyed(w, hunter, sub, false, salvo, rng))
                                salvo?.Miss(pattern - 1);
                            else if (rng.NextDouble() < chance)
                            {
                                hits.Add((sub, power, salvo?.Hit(sub.LogId, power)));
                                salvo?.Miss(pattern - 1);
                            }
                            else
                                salvo?.Miss(pattern);
                            return true;
                        }
                        return false;
                    }
                }

                // Missile defence, the target side's: area SAMs (two at a missile at most), then the target's own CIWS, guns and ECM.
                // ((0.26, D4) From the band's one SAM budget: what the strikes left of it.) ((0.26, auto-resolve step 5) A missile on its way is
                // an attack from the air: its target's group switches its radars on.) ((0.26, step 6, rule 7) Only the target's own formation's
                // SAMs, those that reach it from where their ship is: Stopped.)
                foreach (Incoming missile in incoming)
                    missile.Target.AttackedBand = round;
                foreach (var byTarget in incoming.GroupBy(m => m.Target.SideId))
                {
                    List<Unit> defenders = Alive(all).Where(u => u.SideId == byTarget.Key && u.Surface).ToList();
                    // ((C) A ship broken off, pursued: those broken off with it defend it (they are no longer with the others).)
                    List<Unit> withdrawn = Pursued(all).Where(u => u.SideId == byTarget.Key).ToList();
                    // ((Units 0.9.2) The band's missiles at a ship arrive together: each of her CIWS
                    // mounts engages CiwsEngagementsPerMount of them at most, in the order they come (the band's lot, below).)
                    var engaged = new Dictionary<Unit, int[]>();
                    foreach (Incoming missile in byTarget.OrderBy(_ => rng.Next()))
                    {
                        if (Stopped(missile, samBudget, missile.Target.Broke ? withdrawn : defenders, Spec, rng, log, geo, engaged))
                            continue;
                        if (Skilled(MissileHit, missile.Shooter) < 1 && rng.NextDouble() >= Skilled(MissileHit, missile.Shooter))
                        {
                            missile.Salvo?.Miss();
                            continue;
                        }
                        // ((0.26, auto-resolve 10d C) An anti-radiation missile's hit on a ship knocks out her SAM radars
                        // (Unit.SamsDown), not her hull: a hit in the log, no damage.)
                        if (missile.Weapon.AntiRadiation && missile.Target.Kind == Kind.Ship)
                        {
                            // ((10d D) Her SAM radars knocked out, told once: the report's EW panel.)
                            if (!missile.Target.SamsDown)
                                log.Log.Event(log.Band, LogEventKind.Silenced, missile.Target.LogId);
                            missile.Target.SamsDown = true;
                            missile.Salvo?.Hit(missile.Target.LogId, 0);
                            continue;
                        }
                        double power = missile.Weapon.Power * HitFactor(missile.Weapon, missile.Target);
                        hits.Add((missile.Target, power, missile.Salvo?.Hit(missile.Target.LogId, power)));
                    }
                }

                // (0.26, auto-resolve step 6, rule 8: ships' SAMs engage any aircraft in reach (shadowers, Bears, ASW aircraft,
                // helicopters), one SAM budget a band shared with missile defence) What the band's SAM budget has left fires at the enemy's
                // aircraft its side sees and its SAMs reach (Geometry.Nm: a spotter at its sensor's range, a helicopter at the submarine it
                // hunts ...), the most valuable first, two SAMs at one at most (SamsAt); not at a raider that struck this band (met on its way
                // in already), nor by a side held by a free band.
                foreach (bool ours in new[] { true, false })
                {
                    if (sight.Holds(ours))
                        continue;
                    List<Unit> shooters = In(all, round).Where(u => (u.SideId == player) == ours && u.Surface && samBudget.TryGetValue(u, out int left) && left > 0).ToList();
                    if (shooters.Count == 0)
                        continue;
                    foreach (Unit aircraft in In(all, round).Where(u => u.Kind == Kind.Aircraft && (u.SideId == player) != ours && !u.Struck && !shotDown.Contains(u)
                                                                       && !downed.Contains(u) && sight.Sees(ours, u)).OrderByDescending(u => u.Value).ToList())
                        if (SamsAt(aircraft, shooters, samBudget, Spec, rng, log, geo))
                            downed.Add(aircraft);
                }

                foreach (Unit unit in downed)
                    log.Down(unit);
                // ((0.26, step 4) A hit on a target already down is no hit: Overkill in the log, its Power not taken. Then each unit hit and
                // still afloat, its damage in all.) ((0.26, step 6, rule 9) Damage by chance: Struck.)
                var struck = new List<Unit>();
                foreach (var hit in hits)
                {
                    if (hit.Target.Down)
                    {
                        if (hit.Round != null)
                            hit.Round.Fate = RoundFate.Overkill;
                        continue;
                    }
                    bool lost = Struck(hit.Target, hit.Power, rng);
                    if (!struck.Contains(hit.Target))
                        struck.Add(hit.Target);
                    if (lost)
                        log.Down(hit.Target);
                }
                foreach (Unit unit in struck.Where(u => !u.Down))
                    log.Log.Event(log.Band, LogEventKind.Damaged, unit.LogId, DamageShare(unit));
                // (0.26, auto-resolve step 5, EMCON) Silent groups that fired or were attacked from the air in the band radiate from the next.
                sight.AfterBand(round);
                // (0.23: going home when done) Aircraft whose job is done go home.
                Leave(all, Spec, raid, round, log, geo);
                // ((0.26, auto-resolve 10c) A carrier's aircraft gone home after it released flies home at cruise, turns round on
                // her deck and flies out again: the band it is back (Rearm).)
                Rearm(all, round, catalog, Spec, geo, arrival);
                // Over once a side has nothing left: its campaign units, and (0.23) its aircraft aloft in a battle left
                // (Unit.Aloft; a group of ours and an air wing's strike alone stopped after one band). A wing flown by its carrier here stands
                // for it, and goes with it. Like a campaign unit, one counts whether or not anything can still hit it or be
                // hit by it; (0.23) gone home, it doesn't: a strike that has struck goes home.
                // (0.26, auto-resolve step 7) Breaking off (WeaponExchange.BreakOff.cs): those whose parting band this was are out, convoys
                // attacked scatter, aircraft at bingo go home, each side decides; a whole side leaving has its parting band at this range.
                // ((0.26, battle viewer) The band fought, before the sides decide: the viewer's picture of it. The player's orders given while it
                // plays are taken just below, with the AI's own decisions: "Break off" from the next band (its parting band), "Fight to the end"
                // as it stands now.)
                // ((0.26, auto-resolve 10d G) Where the band's range isn't where the forces really are, what the player holds of them instead:
                // the viewer's banner and columns, the report's timeline (HeldRange).)
                HeldRange(all, player, geo, sight, log, round, range);
                if (frames)
                    yield return Frame(all, player, geo, sight, log, round, range, catalog, orders, arrival);
                if (Decide(all, player, round, sight, Spec, log, orders?.FightToEnd ?? fightToEnd, catalog, airFight, geo, orders, decks) && !limited && fought < MaxBands)
                    schedule.Insert(round + 1, range);
                // ((0.26, step 7) Broken off, a side's units are out: Alive.)
                bool ended = !Alive(all).Any(u => u.SideId == player && (!u.Virtual || u.Aloft)) || !Alive(all).Any(u => u.SideId != player && (!u.Virtual || u.Aloft));
                // (A leaver decided after the last band still has its parting band.)
                // (Not past MaxBands: a battle fought on that long ends with its last band, its leavers out with it.)
                if (!limited && !ended && round == schedule.Count - 1 && schedule.Count < MaxBands && Alive(all).Any(u => u.Leaving))
                    schedule.Add(range);
                // ((A: fight on until decided; the auto resolve is decisive) Its bands done with the last fought
                // short of the schedule's last range (a side holding at range kept the closers from it), still contested: another band at the
                // real distance, the next standard band its aim, MaxBands in all at most (WeaponExchange.BreakOff.cs).
                // (Only where a hold kept the closers short this band (Geometry.HeldShort), never after a pursuit band nor
                // where nobody holds: a band farther than the schedule's last for any other reason (a submarine's chase, the range opened) isn't it.)
                if (!limited && !ended && round == schedule.Count - 1 && schedule.Count < MaxBands && range > lastPlanned + SnapNm && heldShort
                    && !pursuit.Contains(round) && Contested(all, player, Spec))
                {
                    schedule.Add(BandNm.Where(b => b < range - 1e-9).Select(b => (double?)b).FirstOrDefault() ?? BandNm[BandNm.Length - 1]);
                    foughtOnAfter.Add(round);
                }
                if (!limited && (ended || round == schedule.Count - 1))
                {
                    // (0.26, auto-resolve step 7, rule 3c) Over, or its bands done: on while an undetected submarine with torpedoes can
                    // still catch an enemy ship (MaxPursuitBands at most, at the real distance: Geometry.Chase); else it missed its chance.
                    chasers = pursued < MaxPursuitBands && fought < MaxBands ? Chasers(all, player, round, sight, geo, Spec) : null;
                    // ((C: air pursuit) Or while a strike aircraft can still reach a ship broken off with its weapons, MaxBands in
                    // all at most: AirPursuit.)
                    bool aloftOrDue = fought < MaxBands && AirPursuit(all, round, sight, player, Spec, geo, catalog);
                    // ((No contact if nothing to fight, but carrier waves that can still be armed count) None aloft or due back: a
                    // carrier's next wave of aircraft that haven't flown, armed from what her magazine has left (NextWaves).)
                    // (Not in the rest of a battle played in part (`continued`, BattleExit.Settle: its decks fly what the leave gives them, a
                    // quarter of a wing at most), nor where the decks fly nothing, `launch` false.)
                    // ((0.26, auto-resolve 10d C) Or rearmed on her deck; the wave goes as the pursuit band begins, as any other: Waves.)
                    bool waves = launch && !continued && fought < MaxBands && !aloftOrDue && NextWaves(all, round, player, sight, catalog, Spec, geo, decks, weather);
                    bool byAir = aloftOrDue || waves;
                    if (chasers != null && chasers.Count > 0 || byAir)
                    {
                        chasers ??= new List<(Unit Sub, Unit Target)>();
                        if (chasers.Count > 0)
                            pursued++;
                        schedule.RemoveRange(round + 1, schedule.Count - round - 1);
                        schedule.Add(range);
                        pursuit.Add(round + 1);
                        continue;
                    }
                    MissedChances(all, player, round, sight, Spec, log);
                    if (ended)
                        break;
                }
                else if (ended)
                    break;
            }
            // ((0.26, step 7) One still leaving as the bands run out (a limited exchange's last band) is out with it: it broke off.)
            foreach (Unit unit in all.Where(u => u.Leaving && !u.Down && !u.Left).ToList())
                Out(unit, log);

            var outcome = new AutoResolve.Outcome { Hours = Math.Max(1, fought) * AutoResolve.RoundHours, Log = log.Log };
            log.Log.Hours = outcome.Hours;
            outcome.FoughtOnAfter.AddRange(foughtOnAfter);
            outcome.PursuitBands.AddRange(pursuit.Where(r => r < fought).OrderBy(r => r));
            foreach (Unit unit in all.Where(u => !u.Virtual))
            {
                string tag = unit.Battle.Tag;
                // (0.26, auto-resolve step 3, D5) Every unit's fire, the lost's too. Stocks are charged for the survivors only
                // (Battles.ApplyLosses skips the destroyed: their magazine is gone with them).
                if (unit.Fired.Count > 0)
                    outcome.Fired[tag] = new Dictionary<string, int>(unit.Fired);
                if (unit.Down)
                {
                    outcome.Destroyed.Add(tag);
                    continue;
                }
                // ((0.26, step 6) A submarine's damage too, at most MaxCarried: DamageShare.)
                if ((unit.Kind == Kind.Ship || unit.Kind == Kind.Submarine) && unit.Damage > 0)
                    outcome.Damage[tag] = DamageShare(unit);
            }
            // A carrier's aircraft shot down (0.22: carrier air-wing losses count): listed by carrier and type, taken off its
            // wing and scored (Battles.Apply). And what its magazine gave them (ordnance drawn from the carrier's magazine):
            // what each fired, the whole load of one shot down (what the others didn't fire goes back aboard, as the game's flight
            // deck takes it back on landing).
            foreach (Unit aircraft in all.Where(u => u.Virtual && u.Carrier != null))
            {
                if (aircraft.Down)
                    outcome.AirWingLost.Add((aircraft.SideId, aircraft.Carrier.Tag, aircraft.AircraftIni));
                // ((0.26, auto-resolve 10c) One rearmed and shot down: what it fired on its sorties before, and the load it was lost
                // with (Unit.FiredBefore: none for one that flew once, as before).)
                WingDraw cost = CarrierWings.Cost(catalog, aircraft.Down ? Sum(aircraft.FiredBefore, aircraft.Loaded) : aircraft.Fired);
                if (cost.Points <= 0 && cost.Stores.Count == 0)
                    continue;
                if (!outcome.WingUsed.TryGetValue(aircraft.Carrier.Tag, out WingDraw used))
                    outcome.WingUsed[aircraft.Carrier.Tag] = used = new WingDraw();
                used.Add(cost);
            }
            outcome.AircraftLost = all.Count(u => u.Virtual && u.Down);
            // ((0.26, auto-resolve 10d D) Each unit's decoy rounds used, for the report's EW panel.)
            foreach (Unit unit in all.Where(u => u.DecoysUsed > 0 && u.LogId >= 0 && u.LogId < log.Log.Units.Count))
                log.Log.Units[unit.LogId].DecoysUsed = unit.DecoysUsed;
            // ((0.26, battle viewer) The last frame: the outcome, and (for the viewer) where everyone ended.)
            BandFrame last = frames ? Frame(all, player, geo, sight, log, fought - 1, geo.Range, catalog, orders, arrival) : new BandFrame();
            last.Done = true;
            last.Outcome = outcome;
            yield return last;
        }

        // (0.26, auto-resolve step 6) What a unit hit and afloat has taken of its capacity, as the outcome and the log keep it: a ship's or a
        // submarine's at most MaxCarried, a unit ashore's at most all.
        private static double DamageShare(Unit unit) =>
            unit.Capacity <= 0 ? 0 : Math.Min(unit.Kind == Kind.Land ? 1 : MaxCarried, unit.Damage / unit.Capacity);

        // (0.26, auto-resolve step 6: the opening band is fought only when a side has a spotter seeing the enemy that far and
        // weapons that reach) Whether either side, at the opening band's `nm`, sees an enemy ship or unit ashore (Sight.Peek: no roll, nothing
        // logged) that a weapon of one of its units reaches from where it is: a ship's, a submarine's or a battery's anti-ship missile within
        // its reach, or a striker's stand-off missile (one of the battle's aircraft in from the first band).
        // (A look ahead: the groups put back where they were (Geometry.Save, Restore), the band's own Close moves them.)
        // ((0.26, auto-resolve step 8) And strike aircraft within their strike radius (StrikeRadiusNm) of a target their side
        // sees that far: `strikes` gives every striker of the battle the band it strikes in when the opening band is fought (its JoinsAt).)
        private static bool Opens(List<Unit> all, string player, Sight sight, Geometry geo, Func<string, WeaponSpec> spec, double nm, Arrival arrival,
                                  IUnitCatalog catalog, out List<(Unit Striker, int JoinsAt)> strikes)
        {
            double[] before = geo.Save();
            try
            {
                return Opening(all, player, sight, geo, spec, nm, arrival, catalog, out strikes);
            }
            finally
            {
                geo.Restore(before);
            }
        }

        // ((0.26, auto-resolve step 8) An aircraft's strike radius: half its loadout's range (AircraftSpec.RangeNm).)
        public static double StrikeRadiusNm(AircraftSpec aircraft, LoadoutSpec loadout) =>
            (loadout != null ? aircraft.RangeNm(loadout) : aircraft.CruiseRangeNm) / 2;

        // ((0.26, auto-resolve step 8: a strike launched in the opening band releases that band if its flight to the release
        // point fits the half hour at cruise speed, else one band later; land-based strikers within radius join at the opening band on the same
        // flight-time test) The band a striker strikes in when the opening band is fought: its nearest target its side sees, within its strike
        // radius from where it starts (its carrier, its field, where it flies), the flight to its release point (that distance less its longest
        // release at it, ReleaseNm) within cruise speed x AutoResolve.RoundHours: 0; farther (or none in its radius), one band later, never later
        // than it would come by its flight time (Arrival.JoinsAt). Null: not a striker.
        private static int? OpeningBand(Unit aircraft, List<Unit> targets, Func<string, WeaponSpec> spec, Arrival arrival, IUnitCatalog catalog, out bool inRadius)
        {
            inRadius = false;
            if (aircraft.Kind != Kind.Aircraft || !Striker(aircraft, spec) || !(arrival.From(aircraft) is GeoPoint from))
                return null;
            string ini = aircraft.Virtual ? aircraft.AircraftIni : aircraft.Battle?.UnitIni;
            AircraftSpec type = string.IsNullOrEmpty(ini) ? new AircraftSpec() : catalog.Aircraft(ini);
            double radius = StrikeRadiusNm(type, aircraft.Loadout);
            double best = double.MaxValue;
            foreach (Unit target in targets)
            {
                List<WeaponSpec> able = aircraft.Magazine.Where(w => w.Value > 0 && Strike(spec(w.Key)) && May(aircraft, spec(w.Key), target)).Select(w => spec(w.Key)).ToList();
                if (able.Count == 0 || !(arrival.From(target) is GeoPoint at))
                    continue;
                double nm = GeoPoint.DistanceNm(from, at);
                if (nm > radius + 1e-9)
                    continue;
                inRadius = true;
                best = Math.Min(best, Math.Max(0, nm - able.Max(ReleaseNm)));
            }
            // (In the contact already (JoinsAt 0): 0 or 1 by the test; out of its radius, 1. Coming from farther (a field's sortie): 0 or 1 by
            // the test within its radius, never later than its flight time had it; out of it, as before.)
            if (!inRadius)
                return Math.Max(1, aircraft.JoinsAt);
            int band = best <= Math.Max(1, type.CruiseKnots) * AutoResolve.RoundHours + 1e-9 ? 0 : 1;
            return aircraft.JoinsAt == 0 ? band : Math.Min(band, aircraft.JoinsAt);
        }

        private static bool Opening(List<Unit> all, string player, Sight sight, Geometry geo, Func<string, WeaponSpec> spec, double nm, Arrival arrival,
                                    IUnitCatalog catalog, out List<(Unit Striker, int JoinsAt)> strikes)
        {
            strikes = new List<(Unit, int)>();
            geo.Close(nm);
            HashSet<Unit>[] seen = sight.Peek(nm);
            bool opens = false;
            for (int v = 0; v < 2; v++)
            {
                // ((0.26, step 8) And the enemy's units its side holds a fresh campaign track on (BattleUnit.Tracked: the raid was launched on
                // that contact, Battles.MarkTracks): a spotter's sighting too, as the first band fought has it (Sight.See), before the raid is
                // there to see them itself.)
                List<Unit> targets = seen[v].Where(t => t.Surface)
                    .Union(all.Where(t => t.Surface && (t.SideId == player) != (v == 0) && t.Battle?.Tracked == true && !t.Down)).ToList();
                foreach (Unit aircraft in all.Where(u => u.Kind == Kind.Aircraft && (u.SideId == player) == (v == 0)))
                    if (OpeningBand(aircraft, targets, spec, arrival, catalog, out bool inRadius) is int band)
                    {
                        // (A striker within its radius of a seen target is a weapon that reaches; it strikes in the band OpeningBand gives.)
                        strikes.Add((aircraft, band));
                        opens |= inRadius;
                    }
                if (targets.Count == 0)
                    continue;
                foreach (Unit shooter in In(all, 0).Where(u => (u.SideId == player) == (v == 0)))
                {
                    if (shooter.Kind == Kind.Aircraft)
                    {
                        // (A striker OpeningBand couldn't place (no start known): its stand-off missile, as before.)
                        if (!strikes.Any(s => s.Striker == shooter)
                            && targets.Any(t => shooter.Magazine.Any(w => w.Value > 0 && Strike(spec(w.Key)) && ReleaseNm(spec(w.Key)) > 0 && May(shooter, spec(w.Key), t))))
                            opens = true;
                        continue;
                    }
                    if (targets.Any(t => Has(shooter, spec, w => w.Missile && w.PrimaryAsuw && Hits(w, t) && w.RangeNm >= geo.Nm(shooter, t) - 1e-9 && w.MinRangeNm <= geo.Nm(shooter, t) + 1e-9)))
                        opens = true;
                }
            }
            return opens;
        }
        // Weapons still in flight as a battle is left (0.22: leaving a battle no longer voids every enemy missile in
        // flight), each against its target (by tag) among the plan's units, as in a band of the exchange: a
        // missile meets the target side's SAMs (two at most, harder against fast missiles), then the target's CIWS, guns and ECM
        // (Stopped); a torpedo hits by TorpedoChance (the ship alerted) unless its decoys take it (Decoyed), a bomb at BombHit (DefendedBombShare of it on a ship that fights back), a
        // rocket at RocketHit; at a submarine, AswHit (UnguidedAswHit unguided); at an aircraft, an air-to-air missile's Pk. A
        // hit ship takes its warhead's Power (sunk at its capacity, from the damage it carries: `damageNow`, else its hull's); an
        // aircraft or a submarine hit is lost. Outcome.Fired: what the defence fired; `hit`: the tag of each target hit (once
        // a hit). Seeded.
        public static AutoResolve.Outcome InFlight(BattlePlan plan, IUnitCatalog catalog, int seed, IReadOnlyList<(string Ammo, string TargetTag)> weapons,
                                                   IReadOnlyDictionary<string, Dictionary<string, int>> alreadyFired, IReadOnlyDictionary<string, double> damageNow,
                                                   out List<string> hit)
        {
            var rng = new Random(seed);
            hit = new List<string>();
            WeaponSpec Spec(string ammo) => LandWeapon(ammo) ?? catalog.Weapon(ammo) ?? new WeaponSpec { Key = ammo };
            List<Unit> all = Units(plan, catalog, alreadyFired);
            // ((0.26, step 6) Submarines carry their damage too; each unit's formation (Unit.Group) and where it is, for its SAMs' cover.)
            foreach (Unit ship in all.Where(u => (u.Kind == Kind.Ship || u.Kind == Kind.Submarine) && u.Battle?.Hull != null))
            {
                double carried = damageNow != null && damageNow.TryGetValue(ship.Battle.Tag, out double d) ? d : ship.Battle.Hull.Damage;
                ship.Damage = Math.Max(0, Math.Min(MaxCarried, carried)) * ship.Capacity;
            }
            foreach (Unit unit in all)
                unit.Group = unit.Battle?.TaskForce?.Id ?? unit.Battle?.GroupId ?? 0;
            var geo = new Geometry(plan, catalog, null, _ => false);
            geo.PlayerIs(plan.Engagement.PlayerSideId);
            geo.Bind(all);
            geo.Hold(0);
            // ((0.26, step 7b) Their countermeasures, and the escort jamming over the aircraft, as in a band.)
            Defences(all, catalog, Spec);
            Escorts(all);
            var byTag = all.Where(u => !u.Virtual).GroupBy(u => u.Battle.Tag).ToDictionary(g => g.Key, g => g.First());
            var samShots = all.Where(u => u.Surface).GroupBy(u => u.SideId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(u => u, u => DefenceShots(u, Spec)));
            // (0.26, auto-resolve step 4) Its event log: each weapon a salvo of one round with no shooter (ExchangeLog.InFlightBand), what
            // stopped it, or its hit; the defence's SAMs and guns as their own salvos.
            var log = new Recorder { Band = ExchangeLog.InFlightBand };
            log.Register(all);
            log.Log.Bands.Add(ExchangeLog.InFlightBand);
            var struck = new List<Unit>();
            // ((Units 0.9.2) The missiles in flight arrive together, as a band's: CiwsEngagementsPerMount a CIWS mount at most.)
            var engaged = new Dictionary<Unit, int[]>();
            foreach (var (ammo, tag) in weapons.OrderBy(_ => rng.Next()).ToList())
            {
                if (tag == null || !byTag.TryGetValue(tag, out Unit target))
                    continue;
                LogSalvo salvo = log.Log.Salvo(ExchangeLog.InFlightBand, LogPhase.InFlight, -1, ammo, 1);
                // (Whose it is: the other side to its target's, kept on the salvo, whatever becomes of it.)
                salvo.Side = target.SideId == plan.Engagement.PlayerSideId ? plan.Engagement.EnemySideId : plan.Engagement.PlayerSideId;
                if (target.Down)
                {
                    salvo.Results.Add(new LogRound { Fate = RoundFate.Overkill, Target = target.LogId });
                    continue;
                }
                WeaponSpec spec = Spec(ammo);
                bool guided = spec.Missile || spec.Category == AmmoCategory.Torpedo;
                double roll = rng.NextDouble();
                bool hits;
                // ((10d D) A miss at an aircraft told by what made it: CounteredBy.)
                string countered = null;
                if (target.Kind == Kind.Aircraft)
                {
                    double chance = Pk(spec, AamPk) * Through(spec, target);
                    hits = roll < chance;
                    countered = CounteredBy(target, roll, chance);
                }
                else if (target.Kind == Kind.Submarine)
                {
                    // (A torpedo at a boat: its noisemakers, its reliability.)
                    if (spec.Category == AmmoCategory.Torpedo && Decoyed(spec, null, target, false, salvo, rng))
                        continue;
                    hits = roll < (spec.Category == AmmoCategory.Torpedo ? AswTorpedoChance(spec) : guided ? AswHit : UnguidedAswHit);
                }
                else if (spec.Missile)
                {
                    if (!samShots.TryGetValue(target.SideId, out Dictionary<Unit, int> shots))
                        samShots[target.SideId] = shots = new Dictionary<Unit, int>();
                    foreach (Unit sunk in shots.Keys.Where(u => u.Down).ToList())
                        shots[sunk] = 0;
                    hits = !Stopped(new Incoming { Target = target, Weapon = spec, Salvo = salvo }, shots, shots.Keys.ToList(), Spec, rng, log, geo, engaged);
                    if (!hits)
                        continue;
                }
                else if (spec.Category == AmmoCategory.Torpedo)
                {
                    // ((0.26, auto-resolve 10c) A torpedo running as the battle was left: by its guidance, the ship
                    // alerted (its shooter unknown: TorpedoDetectedFactor), its decoys, noisemakers included, against it.)
                    if (Decoyed(spec, null, target, false, salvo, rng))
                        continue;
                    hits = roll < TorpedoChance(spec, null, 0, false);
                }
                else
                {
                    double chance = spec.Category == AmmoCategory.Rocket ? RocketHit : spec.Category == AmmoCategory.Gun ? GunHit : BombHit;
                    hits = roll < chance * (FightsBack(target, Spec) ? DefendedBombShare : 1);
                }
                if (!hits)
                {
                    salvo.Miss(1, countered);
                    continue;
                }
                hit.Add(tag);
                if (target.Kind == Kind.Aircraft)
                {
                    salvo.Hit(target.LogId);
                    log.Down(target);
                    continue;
                }
                // ((0.26, auto-resolve step 6) Damage by chance, a submarine's as a ship's, a heavyweight torpedo's at HitFactor: Struck.)
                double power = (spec.Power > 0 ? spec.Power : WeaponSpec.UsualPower(spec.Category)) * HitFactor(spec, target);
                salvo.Hit(target.LogId, power);
                if (!struck.Contains(target))
                    struck.Add(target);
                if (Struck(target, power, rng))
                    log.Down(target);
            }
            foreach (Unit unit in struck.Where(u => !u.Down))
                log.Log.Event(ExchangeLog.InFlightBand, LogEventKind.Damaged, unit.LogId, DamageShare(unit));
            var outcome = new AutoResolve.Outcome { Hours = 0, Log = log.Log };
            foreach (Unit unit in all.Where(u => !u.Virtual))
            {
                string tag = unit.Battle.Tag;
                // ((0.26, D5) The lost's fire too, as Resolve's.)
                if (unit.Fired.Count > 0)
                    outcome.Fired[tag] = new Dictionary<string, int>(unit.Fired);
                if (unit.Down)
                {
                    outcome.Destroyed.Add(tag);
                    continue;
                }
                if ((unit.Kind == Kind.Ship || unit.Kind == Kind.Submarine) && unit.Damage > 0)
                    outcome.Damage[tag] = DamageShare(unit);
            }
            return outcome;
        }

        // A raider shot down on its way in: by at most two SAMs from the target's group that reach past where it lets go
        // (the target's own first; each ship has its SamChannels a band); then, if it comes over the target (release under
        // 3 nm), by the target's guns and CIWS, and those of two escorts at EscortShare.
        // ((0.26, D4) `samShots`: the band's SAM budget of every surface unit, both sides' (Resolve's samBudget); the group's draw on it.)
        // ((0.26, auto-resolve step 4) `striker`: the raider, its loss a hit of the SAM's, guns' or CIWS's salvo in the log.)
        // ((0.26, auto-resolve step 5) `sight`: the SAMs fire only at a raider the target's side sees at its release point (Sight.SeesRaider:
        // a low flyer from 12 nm unless the side has an AEW aircraft up, a high one by its radars or ESM, a silent group's by eye); one coming
        // over its target is seen there, and met by the guns and CIWS.)
        private static bool Intercepted(Unit striker, Unit target, double release, Dictionary<Unit, int> samShots, List<Unit> group, Func<string, WeaponSpec> spec, Random rng,
                                        Recorder log, Sight sight, Geometry geo)
        {
            if (sight.SeesRaider(striker, target, release) && SamsHit(striker, target, release, samShots, group, spec, rng, log, geo))
                return true;
            // ((0.26, auto-resolve step 8) Over a unit ashore too: its anti-aircraft guns and those of the site's guns near it (a ZSU-57
            // guarding a SAM site), as a ship's.)
            if (release >= 3 || !target.Surface)
                return false;
            sight.Spot(striker, release);
            if (CloseIn(striker, target, 1, spec, rng, log))
                return true;
            // ((0.26, step 6) Escorts near it: within EscortNm.)
            foreach (Unit escort in group.Where(u => u != target && u.Kind == target.Kind && geo.Nm(u, target) <= EscortNm).OrderBy(_ => rng.Next()).Take(2).ToList())
                if (CloseIn(striker, escort, EscortShare, spec, rng, log))
                    return true;
            return false;
        }

        // A ship's guns and CIWS at a raider over it (or over the ship it escorts, at `share` of their effect). ((0.26, step 4) A burst of
        // guns a salvo of its rounds, one of them the kill when it downs the raider; a CIWS's kill a line of its own, ExchangeLog.CiwsKey.)
        private static bool CloseIn(Unit striker, Unit ship, double share, Func<string, WeaponSpec> spec, Random rng, Recorder log)
        {
            string gun = Best(ship, spec, w => w.Aaw && w.Category == AmmoCategory.Gun && w.GunKill > 0);
            if (gun != null)
            {
                LogSalvo burst = Fire(log, ship, gun, LogPhase.AirDefence, GunVsAircraftBurst);
                if (rng.NextDouble() < Burst(spec(gun).GunKill, GunVsAircraftBurst) * share)
                {
                    burst?.Hit(striker.LogId);
                    burst?.Miss(burst.Rounds - 1);
                    return true;
                }
                burst?.Miss(burst.Rounds);
            }
            // ((0.26, auto-resolve step 7b) Each mount by its own AircraftInterceptChance: CiwsVsAircraft.)
            double ciws = CiwsVsAircraft(ship, share);
            if (ciws > 0 && rng.NextDouble() < ciws)
            {
                log.Log.Salvo(log.Band, LogPhase.AirDefence, ship.LogId, ExchangeLog.CiwsKey, 0).Hit(striker.LogId);
                return true;
            }
            return false;
        }

        // Whether a ship fights back against aircraft over it (guns, CIWS or SAMs): its bombs fall less true.
        private static bool FightsBack(Unit target, Func<string, WeaponSpec> spec) => target.Kind == Kind.Ship && AirDefence(target, spec);

        // (0.26, step 3: FightsBack and DefencesDown read a target's air defence two ways) What a unit has to fight
        // an aircraft over it with: a CIWS, or SAMs or anti-aircraft guns aboard (any of its guns that can fire at aircraft, as FightsBack
        // always counted them; CloseIn fires only those with a KillProbability, but a gun without one still puts the bombers off).
        private static bool AirDefence(Unit target, Func<string, WeaponSpec> spec) =>
            target.Ciws > 0 || Has(target, spec, w => w.Aaw && (w.Missile || w.Category == AmmoCategory.Gun));

        // (0.26, auto-resolve step 3, D1: bombs go in only if the target's SAMs and guns are knocked out or empty) Whether a
        // target can no longer fight back against an aircraft over it: sunk or destroyed already, or with no CIWS and nothing left aboard
        // of its SAMs and anti-aircraft guns (a ship or a unit ashore alike). The exchange knocks out no system short of the whole ship, so
        // "knocked out" is the target down. (Taken as the striker comes in: what the band's missiles will do to it is yet to land.)
        // (The same air defence as FightsBack's: AirDefence.)
        private static bool DefencesDown(Unit target, Func<string, WeaponSpec> spec) => target.Down || !AirDefence(target, spec);

        // ((0.26, auto-resolve 10d C: bomb-only aircraft attack only ships that can't fight back at all: SAMs out, and no
        // working CIWS, and no guns that engage aircraft - the D1 rule; one rule for both) Whether a target can no longer fight back against an
        // aircraft over it: a ship down, or with no SAM of her formation reaching her (SamsOut: sunk, crippled, empty, silenced) and no CIWS nor
        // anti-aircraft gun aboard; a unit ashore as DefencesDown. A mixed load's bombs (D1) and a carrier wing's bomb-only striker (WingMay).
        private static bool CantFightBack(Unit target, List<Unit> all, Geometry geo, Func<string, WeaponSpec> spec, double capNm = 0) =>
            target.Kind != Kind.Ship ? DefencesDown(target, spec)
                : target.Down || SamsOut(target, all, geo, spec, capNm) && target.Ciws <= 0 && !Has(target, spec, w => w.Aaw && w.Category == AmmoCategory.Gun);

        // SAMs at a raider on its way in; true if one hit. ((0.26, auto-resolve step 6) Its target's formation's SAMs that reach where it lets
        // go (Geometry.RaiderNm), by their doctrine: SamsAt.)
        private static bool SamsHit(Unit striker, Unit target, double release, Dictionary<Unit, int> samShots, List<Unit> defenders, Func<string, WeaponSpec> spec, Random rng,
                                    Recorder log, Geometry geo) =>
            SamsAt(defenders, target, d => geo.RaiderNm(d, striker, target, release), false, (d, sam) => Pk(spec(sam), SamPk, VsAircraftShare) * Through(spec(sam), striker),
                   samShots, spec, rng, log, LogPhase.AirDefence, striker.LogId, null, atRange: false, aimedAt: striker);

        // (0.26, auto-resolve step 6, rule 8) SAMs at an aircraft in reach that isn't striking (a shadower, a Bear, an ASW aircraft, a
        // helicopter): two at most, from the side's ships whose SAMs reach it (Geometry.Nm), by their doctrine (SamsAt: none of them fires into
        // its reserve for it); true if one hit.
        private static bool SamsAt(Unit aircraft, List<Unit> shooters, Dictionary<Unit, int> samShots, Func<string, WeaponSpec> spec, Random rng, Recorder log, Geometry geo) =>
            SamsAt(shooters, null, d => geo.Nm(d, aircraft), false, (d, sam) => Pk(spec(sam), SamPk, VsAircraftShare) * Through(spec(sam), aircraft), samShots, spec, rng, log, LogPhase.AirDefence,
                   aircraft.LogId, null, aimedAt: aircraft);

        // (0.26, auto-resolve step 6) The SAMs `defenders` fire at one thing coming in (a raider, a missile, an aircraft): `self` (the ship it
        // comes at, null for none) first, then the others by lot, two SAMs at most in all (as before), each from the band's budget (`samShots`)
        // and only a SAM that reaches it from where its ship is (`nm`: rule 7, an area SAM covers its formation-mates within its reach); each
        // ship by its doctrine (Unit.Doctrine, BattleAI/Doctrine): it fires for any but itself only above its SamKeep
        // share of its SAMs (kept for later raids), and two at once (a ripple: SamRipple, or SamRippleVsFast against a `fast` missile) or one,
        // a second only if it missed (shoot-look-shoot). `kill`: a SAM's chance; `victim`: what a hit downs in the log (-1 a missile);
        // `stopped`: what a hit does besides (a missile's round stopped); `atRange`: `nm` is how far the target stays (an aircraft about: the
        // SAM's minimum range holds too), not the reach a SAM needs (a missile coming at a ship, a raider closing through the envelope to
        // where it lets go). True if one hit.
        // ((0.26, step 6: escorts help first: an area-SAM escort engages missiles aimed at a ship it covers before that ship's own
        // short-range SAMs (outer layer first), then the target's own SAMs, then CIWS/guns/ECM) `outerFirst` (missile defence): the
        // defenders by the reach of their longest SAM that covers it (the outer layer first; of equal reach the target itself, then by lot);
        // the two-SAMs cap and each shooter's doctrine as before.)
        private static bool SamsAt(List<Unit> defenders, Unit self, Func<Unit, double> nm, bool fast, Func<Unit, string, double> kill, Dictionary<Unit, int> samShots,
                                   Func<string, WeaponSpec> spec, Random rng, Recorder log, LogPhase phase, int victim, Action<Unit, string> stopped, bool atRange = true,
                                   bool outerFirst = false, Unit aimedAt = null)
        {
            // ((0.26, auto-resolve 10d D) `aimedAt`: the aircraft its SAMs fly at, a miss told by what made it (CounteredBy: its jammer, its
            // flares or chaff); a missile coming in, none.)
            int tries = 0;
            double Outer(Unit d)
            {
                double reach = nm(d);
                string sam = Best(d, spec, w => w.Aaw && w.Missile && w.RangeNm >= reach - 1e-9);
                return sam == null ? -1 : spec(sam).RangeNm;
            }
            // ((0.26, auto-resolve 10d C) Not a ship whose SAM radars an anti-radiation missile knocked out: Unit.SamsDown.)
            IEnumerable<Unit> able = defenders.Where(d => samShots.ContainsKey(d) && !d.SamsDown);
            IOrderedEnumerable<Unit> order = outerFirst ? able.OrderByDescending(Outer).ThenBy(u => u == self ? 0 : 1) : able.OrderBy(u => u == self ? 0 : 1);
            foreach (Unit defender in order.ThenBy(_ => rng.Next()).ToList())
            {
                Doctrine doctrine = defender.Doctrine ?? Doctrine.Generic;
                bool ripple = doctrine.SamRipple || fast && doctrine.SamRippleVsFast;
                while (tries < 2 && samShots[defender] > 0)
                {
                    double reach = nm(defender);
                    string sam = Best(defender, spec, w => w.Aaw && w.Missile && w.RangeNm >= reach - 1e-9 && (!atRange || w.MinRangeNm <= reach + 1e-9));
                    if (sam == null || defender != self && !AboveSamKeep(defender, spec, doctrine))
                        break;
                    int rounds = ripple ? Math.Max(1, Math.Min(2 - tries, Math.Min(samShots[defender], defender.Magazine[sam]))) : 1;
                    samShots[defender] -= rounds;
                    tries += rounds;
                    LogSalvo shot = Fire(log, defender, sam, phase, rounds);
                    bool hit = false;
                    int missed = 0;
                    // ((10d D) The misses by what made them (CounteredBy; the same roll, in the same order: the roll, then its chance).)
                    var countered = new Dictionary<string, int>();
                    for (int i = 0; i < rounds; i++)
                    {
                        if (!hit)
                        {
                            double roll = rng.NextDouble(), chance = Skilled(kill(defender, sam), defender);
                            if (roll < chance)
                            {
                                hit = true;
                                continue;
                            }
                            if (CounteredBy(aimedAt, roll, chance) is string by)
                            {
                                countered[by] = (countered.TryGetValue(by, out int n) ? n : 0) + 1;
                                continue;
                            }
                        }
                        missed++;
                    }
                    if (hit)
                        shot?.Hit(victim);
                    foreach (var by in countered.OrderBy(c => c.Key, StringComparer.Ordinal))
                        shot?.Miss(by.Value, by.Key);
                    if (hit)
                    {
                        shot?.Miss(missed);
                        stopped?.Invoke(defender, sam);
                        return true;
                    }
                    shot?.Miss(missed);
                }
                if (tries >= 2)
                    break;
            }
            return false;
        }

        // Whether a ship has more of its SAMs aboard than its doctrine keeps for later raids (SamKeep of what it came in with).
        private static bool AboveSamKeep(Unit unit, Func<string, WeaponSpec> spec, Doctrine doctrine)
        {
            int aboard = 0, loaded = 0;
            foreach (var w in unit.Magazine)
                if (spec(w.Key) is WeaponSpec s && s.Aaw && s.Missile)
                {
                    aboard += w.Value;
                    loaded += unit.Loaded.TryGetValue(w.Key, out int full) ? full : w.Value;
                }
            return aboard > doctrine.SamKeep * loaded + 1e-9;
        }

        // An incoming missile stopped: by one of the target side's SAMs (at most two tried, harder against fast
        // missiles), else by the target's CIWS, its guns, or its ECM and chaff.
        // ((0.26, D4) `samShots`: the SAM budget the defenders, `defenders`, draw on: the band's, what the strikes left of it.)
        // ((0.26, auto-resolve step 4) What stops it is its round's fate in the log (missile.Salvo): a SAM's, a CIWS's, guns', or decoyed
        // by ECM and chaff; the SAMs and guns fired at it are salvos of their own, each round a hit (one stopped) or a miss.)
        // ((0.26, auto-resolve step 6, rule 7: a ship's area SAMs protect ships of its own formation that sit inside the SAM's reach
        // (from its formation station)) Only the target's own formation's SAMs (its group, Unit.Group), each that reaches the target from
        // where its ship is (Geometry.Nm), by their doctrine: SamsAt. Ships of no task force and no group id are one group of their side, so one
        // SAM formation: a test's plan, a hand-made one.)
        // ((Units 0.9.2) `engaged`: what each CIWS mount has engaged this band, CiwsEngagementsPerMount at most: CiwsStop.)
        private static bool Stopped(Incoming missile, Dictionary<Unit, int> samShots, List<Unit> defenders, Func<string, WeaponSpec> spec, Random rng, Recorder log, Geometry geo,
                                    Dictionary<Unit, int[]> engaged)
        {
            // ((0.26, auto-resolve step 7b) Its speed the terminal one, as the game's scorer takes it: Fast, DefenceKnots.)
            double fast = Fast(missile.Weapon) ? FastMissileFactor : 1;
            // ((0.26, Aegis bonus) An Aegis ship's SAM: no fast-missile cut, its kill chance raised (Unit.Aegis). The engine has no other
            // saturation penalty to waive: two SAMs a missile at most and the band's channel budget are its limits.)
            // ((0.26, auto-resolve step 7b) Then the missile's height against the SAM's altitude envelope, its MissileDefenceBonus and its own
            // jammer: VsMissile. The speed cut the game's (SamSpeed, still waived for an Aegis ship's SAM):
            // above a SAM's MaxAttackVelocity a bigger cost, never a ban, as the game.)
            double Kill(Unit defender, string sam)
            {
                double aegis = defender.Aegis != null && defender.Aegis.TryGetValue(sam, out double share) ? share : 0;
                double chance = aegis > 0 ? Math.Min(MaxPk, Pk(spec(sam), SamVsMissilePk, VsMissileShare) * (1 + Ratings.AegisFactor * aegis))
                    : Pk(spec(sam), SamVsMissilePk, VsMissileShare) * SamSpeed(spec(sam), missile.Weapon);
                return VsMissile(chance, spec(sam), missile.Weapon);
            }
            List<Unit> formation = defenders.Where(d => d == missile.Target || d.Group == missile.Target.Group).ToList();
            if (SamsAt(formation, missile.Target, d => d == missile.Target ? 0 : geo.Nm(d, missile.Target), Fast(missile.Weapon), Kill, samShots, spec, rng, log,
                       LogPhase.MissileDefence, -1, (d, sam) => missile.Salvo?.Stop(RoundFate.ShotDown, d.LogId, sam), atRange: false, outerFirst: true))
                return true;
            Unit target = missile.Target;
            // ((0.26, auto-resolve step 7b) Its CIWS mounts each by their own MissileInterceptChance against this missile (CiwsStop).)
            // ((Units 0.9.2) Those with an engagement to spare this band: CiwsEngagementsPerMount.)
            double ciws = CiwsStop(target, missile.Weapon, fast, engaged);
            if (ciws > 0 && rng.NextDouble() < ciws)
            {
                missile.Salvo?.Stop(RoundFate.Ciws, target.LogId, ExchangeLog.CiwsKey);
                return true;
            }
            string gun = Best(target, spec, w => w.Aaw && w.Category == AmmoCategory.Gun && w.GunKill > 0);
            if (gun != null)
            {
                LogSalvo burst = Fire(log, target, gun, LogPhase.MissileDefence, GunDefenceBurst);
                if (rng.NextDouble() < Burst(spec(gun).GunKill, GunDefenceBurst) * fast)
                {
                    burst?.Hit(-1);
                    burst?.Miss(burst.Rounds - 1);
                    missile.Salvo?.Stop(RoundFate.Guns, target.LogId, gun);
                    return true;
                }
                burst?.Miss(burst.Rounds);
            }
            // ((0.26, auto-resolve step 7b) Its jammer by its own JamChance against this missile's seeker and ECCM (JamChance); a hand-rated
            // ship's Ecm at the flat EcmPk as before. Then its chaff, a round used on a missile chaff can decoy (one with a radar seeker), by
            // its SpoofChance less the missile's AntiCountermeasuresBonus (SpoofChance): a ship out of rounds has none.)
            double jam = target.Legacy ? (target.Ecm ? EcmPk : 0) : Countermeasures.JamChance(missile.Weapon, target.Jam);
            if (jam > 0 && rng.NextDouble() < jam)
            {
                missile.Salvo?.Stop(RoundFate.Decoyed, target.LogId, ExchangeLog.EcmKey);
                return true;
            }
            if (!target.Legacy && target.ChaffLeft > 0 && Countermeasures.Decoyable(missile.Weapon, Countermeasures.ShipChaffVsIr))
            {
                target.ChaffLeft--;
                target.DecoysUsed++;
                double spoof = Countermeasures.SpoofChance(missile.Weapon, target.ChaffSpoof, Countermeasures.ShipChaffVsIr);
                if (spoof > 0 && rng.NextDouble() < spoof)
                {
                    missile.Salvo?.Stop(RoundFate.Decoyed, target.LogId, ExchangeLog.ChaffKey);
                    return true;
                }
            }
            return false;
        }

        // A missile's chance to kill: its file's KillProbability (the game's chance to hit in the best case) times the share
        // that holds in a battle (VsAircraftShare against aircraft, VsMissileShare against missiles), at most MaxPk; else
        // the usual one (`usual`).
        private static double Pk(WeaponSpec weapon, double usual, double share) =>
            weapon.GunKill > 0 ? Math.Min(MaxPk, weapon.GunKill * share) : usual;

        private static double Pk(WeaponSpec weapon, double usual) => Pk(weapon, usual, VsAircraftShare);

        // ((Rework M1d) A unit's crew from the player's background (Sim/PlayerCrew, set on its BattleUnit by Battles.Plan): a ship's or
        // submarine's by its own crew skill (its navy and battles, CrewSkills.Of), anything else's by its nation's baseline; a carrier's (any
        // deck's) aircraft by hers, with her wing's steps. The unit, for its maker's line.)
        internal static Unit Crewed(Unit unit)
        {
            BattleUnit own = unit.Battle, deck = unit.Battle == null ? unit.Carrier : null;
            if (own != null)
            {
                CrewSkill crew = own.Kind == BattleUnitKind.Ship || own.Kind == BattleUnitKind.Submarine ? CrewSkills.Of(own.Nation, own.Hull) : CrewSkills.Baseline(own.Nation);
                unit.Skill = PlayerCrew.Factor(crew, own.CrewSteps);
                unit.AswSkill = PlayerCrew.Factor(crew, own.AswSteps);
            }
            else if (deck != null)
            {
                CrewSkill crew = CrewSkills.Of(deck.Nation, deck.Hull);
                unit.Skill = PlayerCrew.Factor(crew, deck.WingSteps);
                unit.AswSkill = PlayerCrew.Factor(crew, deck.WingAswSteps);
            }
            return unit;
        }

        // A kill chance with the shooter's crew (Unit.Skill; at a submarine its AswSkill too): at most MaxPk where it was below, at most
        // SkilledMost where it was above (a missile's MissileHit), never lower than it was.
        internal static double Skilled(double chance, Unit shooter, bool atSub = false)
        {
            if (shooter == null || chance <= 0)
                return chance;
            double factor = shooter.Skill * (atSub ? shooter.AswSkill : 1);
            return factor == 1 ? chance : Math.Max(chance, Math.Min(chance < MaxPk ? MaxPk : SkilledMost, chance * factor));
        }

        private const double SkilledMost = 0.95;

        // What a strike is flown with: weapons made to hit ships or targets ashore (TargetType ASuW), not a SAM's or a
        // gun's second use, nor an anti-submarine aircraft's torpedoes.
        private static bool Strike(WeaponSpec weapon) => weapon.PrimaryAsuw && (weapon.Asuw || weapon.Land);

        // Whether a weapon can be fired at this target: a ship takes anti-ship weapons, a unit ashore land-attack ones.
        private static bool Hits(WeaponSpec weapon, Unit target) =>
            target.Kind == Kind.Ship ? weapon.Asuw : target.Kind == Kind.Land && weapon.Land && !(weapon.LandInstallationOnly && target.Mobile);

        // (0.26, auto-resolve step 3, D2: helicopters never bomb warships; helicopters with anti-ship missiles may
        // still fire them) Whether a striker may let this weapon go at this target: one it can hit (Hits), and at a ship, a helicopter only
        // its missiles (not its bombs, rockets or torpedoes; merchants count as ships here, the exchange tells them apart by value only).
        // ((0.26, auto-resolve 10d C: Shrikes (and any anti-radiation missile) are SEAD only against ships) An
        // anti-radiation missile (WeaponSpec.AntiRadiation: a Shrike, a HARM, an AS-11) at a ship only while she has SAM radars to home on:
        // SAMs aboard (Unit.SamReachNm) not knocked out (Unit.SamsDown), (her radars on: a silent ship gives it no
        // emitter to home on (Unit.Silent)); (and only where its shooter stays outside her SAMs: her best SAM's reach
        // within the missile's release distance (ReleaseNm). Any striker's, a field's as a carrier's.) ((S-3As stay
        // ASW) An ASW type (Unit.AswType) never lets a bomb, rocket or gun go at a ship (a missile with a release point it may: a P-3C's
        // Harpoons).)
        private static bool May(Unit striker, WeaponSpec weapon, Unit target) =>
            Hits(weapon, target) && !(striker.Helicopter && target.Kind == Kind.Ship && !weapon.Missile)
            && !(striker.AswType && target.Kind == Kind.Ship && ReleaseNm(weapon) <= 0)
            && !(weapon.AntiRadiation && target.Kind == Kind.Ship
                 && (target.SamsDown || target.SamReachNm <= 0 || target.Silent || target.SamReachNm > ReleaseNm(weapon) + 1e-9));

        // The chance a burst of `rounds` stops its target, each round with `kill`.
        private static double Burst(double kill, int rounds) => 1 - Math.Pow(1 - Math.Max(0, kill), rounds);

        // Not down, (0.23) nor gone home (Leave), ((0.26, step 7) nor broken off); aircraft on their way too.
        private static IEnumerable<Unit> Alive(List<Unit> all) => all.Where(u => !u.Down && !u.Left && !u.Broke);

        // ((C: air pursuit) The warships broken off and afloat: still a target of the enemy's strike aircraft (WeaponExchange.BreakOff.cs).
        // Not a convoy's merchants scattered: they keep their own rule.)
        private static IEnumerable<Unit> Pursued(List<Unit> all) => all.Where(u => u.Broke && !u.Down && u.Kind == Kind.Ship && !u.Merchant && !u.Virtual);

        // (0.23) Those in the fight in the `round`th band fought (0 the first): not down nor gone home ((0.26, step 7) nor broken off: one
        // leaving, in its parting band, still is), and arrived (Arrival).
        private static IEnumerable<Unit> In(List<Unit> all, int round) => all.Where(u => !u.Down && !u.Left && !u.Broke && u.JoinsAt <= round);

        private static bool Aam(WeaponSpec weapon) => weapon.Aaw && weapon.Missile;

        // (0.26, auto-resolve step 3, D7) An air-to-air missile that reaches a band `range` nm (its MaxLaunchRange): an AIM-54A (110 nm)
        // from the 100 nm band, an AIM-7M (38 nm) from the 12 nm band (not the 40), an AIM-9M (10 nm) only in the 3 nm band.
        private static bool AirToAir(WeaponSpec weapon, double range) => Aam(weapon) && weapon.RangeNm >= range;

        // ((0.26, auto-resolve step 8) How far a CAP fighter on its station `capNm` from its ships must reach to hit a
        // raider on its way in: the raider comes from the band's range `bandNm` to its release point `releaseNm` (both from the ships, on the
        // threat axis the station is on): nothing when the station is on that way, else the nearer end's distance from it.
        public static double CapReachNm(double capNm, double releaseNm, double bandNm)
        {
            double near = Math.Min(releaseNm, bandNm), far = Math.Max(releaseNm, bandNm);
            return capNm >= near && capNm <= far ? 0 : capNm < near ? near - capNm : capNm - far;
        }

        // ((0.26, auto-resolve 10c) Where a raider's way in starts, for CapReachNm: how far it started (Arrival.From: its
        // place, its carrier, where it was read in a battle left) from the nearest ship of the side it raids, as the plan places them; 0 when
        // either isn't known (a plan without places has them all at one point: the band's range rules, as before). Once a battle (`cache`).
        private static double RaidFromNm(Unit raider, List<Unit> all, Arrival arrival, Dictionary<Unit, double> cache)
        {
            if (cache.TryGetValue(raider, out double nm))
                return nm;
            nm = 0;
            if (arrival.From(raider) is GeoPoint from)
                nm = all.Where(s => s.Kind == Kind.Ship && !s.Virtual && s.SideId != raider.SideId).Select(s => arrival.From(s))
                    .Where(p => p != null).Select(p => GeoPoint.DistanceNm(from, p.Value)).DefaultIfEmpty(0).Min();
            return cache[raider] = nm;
        }

        // A raider's release point from its target: the longest release of the strike weapons it still has (ReleaseNm; over the target, 0).
        private static double RaidReleaseNm(Unit raider, Func<string, WeaponSpec> spec) =>
            raider.Magazine.Where(w => w.Value > 0 && Strike(spec(w.Key))).Select(w => ReleaseNm(spec(w.Key))).DefaultIfEmpty(0).Max();

        // A fighter's navy's doctrine (for its CapNm): its own, else its carrier's (a wing's aircraft), else its unit's nation's (Doctrine.Of).
        private static Doctrine CapDoctrine(Unit fighter, IUnitCatalog catalog)
        {
            if (fighter.Doctrine != null)
                return fighter.Doctrine;
            BattleUnit own = fighter.Virtual ? fighter.Carrier : fighter.Battle;
            ShipSpec spec = null;
            if (fighter.Virtual && own != null)
                try
                {
                    spec = catalog.Ship(own.UnitIni);
                }
                catch (Exception)
                {
                    // (A carrier the catalogue can't read: its nation alone.)
                }
            return DoctrineOf(own, spec);
        }

        // (0.23) A striker: an aircraft with weapons made for a strike aboard (Strike) that hasn't let them go; its own
        // air-to-air missiles are for itself. A fighter: any other aircraft with an air-to-air missile left, not one that has
        // struck (a strike Hornet that released keeps its Sidewinders for itself).
        private static bool Striker(Unit unit, Func<string, WeaponSpec> spec) => unit.Kind == Kind.Aircraft && !unit.Struck && Has(unit, spec, Strike);

        private static bool Fighter(Unit unit, Func<string, WeaponSpec> spec) => unit.Kind == Kind.Aircraft && !unit.Struck && !Striker(unit, spec) && Has(unit, spec, Aam);

        // ((0.26, auto-resolve step 8) An air-to-air missile's chance against an aircraft: AamVsFighter of it against a fighter (one as the band's
        // air combat began, `armed`: never hanging on which side fired first).
        private static double Evades(bool fighter) => fighter ? AamVsFighter : 1;

        // (0.23: an auto-resolved intercept's fighters stayed in the fight, spent, until the enemy's late fighters shot them
        // down, and bombers that had struck stayed targets; going home when done) At the
        // end of each band every aircraft still about (arrived or on its way) whose job is done goes home: out of the fight, neither a
        // target nor lost, what it fired kept. ("Aircraft leave when their job is done (bombers down, or their strike released)")
        // A striker once it has struck, or with nothing there its weapons can hit unless enemy fighters with missiles that have
        // arrived are on it (a raid met on its way: the interceptors chase it); any aircraft with nothing left it could fire at
        // what is there (no air-to-air missile while enemy aircraft are about or on their way, no anti-submarine weapon with an
        // enemy submarine there); in a battle with a raid (`raid`, either side's), a fighter once no striker is still in it: an
        // escort once its strikers are down, struck or gone home, an interceptor once the enemy's are; one chasing a raid on its way,
        // with nothing for it to strike here, turns for home before enemy fighters arrive (in the next band) (the player
        // shoots the bombers and goes home before a field's sorties come). A fighter sweep with no raid fights on. Until none more
        // goes: one gone may leave another with nothing to do. `round`: the band just fought (0 the first).
        // (0.26, auto-resolve step 3, report 2: "an F-14 can't kill a Tu-142": the Bear, with nothing to do, went home after the first
        // band, so two F-14s had one band of shots and fighters a band late never met it) Any aircraft enemy fighters with missiles are on
        // stays in the fight, not only a striker: one that hasn't struck and isn't a fighter itself (a Bear, an Il-38, an E-2C, a
        // helicopter) stays while enemy fighters that have arrived, or arrive next band, are about; they keep shooting at it until it is
        // down or they are dry (Resolve's air combat). A striker as before (fighters that have arrived), and one that has struck goes home.
        // ((0.26, auto-resolve step 4) Each one gone home a line in the log.)
        // ((0.26, auto-resolve 10d C) A carrier wing's bomb-only striker can strike only a ship whose SAMs are out (WingMay).)
        private static void Leave(List<Unit> all, Func<string, WeaponSpec> spec, bool raid, int round, Recorder log, Geometry geo)
        {
            for (bool more = true; more;)
            {
                more = false;
                List<Unit> about = Alive(all).ToList();
                bool CanStrike(Unit striker) => Striker(striker, spec)
                                                && about.Any(t => t.SideId != striker.SideId && t.Surface && striker.Magazine.Any(w => w.Value > 0 && Strike(spec(w.Key)) && MayAt(striker, spec(w.Key), t, all, geo))
                                                                  && WingMay(striker, t, striker.Magazine.Where(w => w.Value > 0).Select(w => w.Key), all, geo, spec));
                bool toStrike = about.Any(CanStrike);
                // (Whether each still holds strike weapons, now: a SEAD jammer that has fired its HARMs stands off again.)
                foreach (Unit flying in about.Where(u => u.Kind == Kind.Aircraft))
                    flying.HoldsStrike = Striker(flying, spec);
                foreach (Unit aircraft in about.Where(u => u.Kind == Kind.Aircraft))
                {
                    bool Enemy(Unit t) => t.SideId != aircraft.SideId;
                    bool hunts = Has(aircraft, spec, w => w.Asw) && about.Any(t => Enemy(t) && t.Kind == Kind.Submarine);
                    bool striker = Striker(aircraft, spec);
                    bool chased = !aircraft.Struck && !Fighter(aircraft, spec)
                                  && about.Any(t => Enemy(t) && Fighter(t, spec) && (t.JoinsAt <= round || !striker && t.JoinsAt == round + 1));
                    bool fights = Fighter(aircraft, spec) && about.Any(t => Enemy(t) && t.Kind == Kind.Aircraft)
                                  && (!raid || toStrike || about.Any(t => !Enemy(t) && Striker(t, spec))
                                      || about.Any(t => Enemy(t) && Striker(t, spec)) && !about.Any(t => Enemy(t) && t.JoinsAt == round + 1 && Fighter(t, spec)));
                    // ((0.26, auto-resolve step 5, over-the-horizon targeting) A spotter stays on station while its side has anti-ship
                    // missiles to guide at enemy ships or units ashore still in the fight: an AEW aircraft, an MPA or recon aircraft, an
                    // ASW aircraft (a surface range of SpotterNm or more: a Tu-95RT, a Ka-25Ts, an E-2C, a P-3); shot down, its targeting
                    // is lost from the next band.)
                    bool spots = aircraft.Sensor.SurfaceNm >= SpotterNm && about.Any(t => Enemy(t) && t.Surface)
                                 && about.Any(t => !Enemy(t) && t.Kind != Kind.Aircraft && Has(t, spec, w => w.Missile && w.PrimaryAsuw));
                    // ((0.26, auto-resolve 10c: benchmark A1's E-2C went home after the first half hour; an AEW aircraft
                    // stays at range if it can, EW aircraft jamming likewise) A stand-off aircraft (Unit.StandsOff) stays while its side
                    // still fights and the enemy is about: an AEW aircraft while anything else of its side is in the fight (its picture is
                    // their detection: Sight, the low flyers ships see only with an AEW up), an escort jammer while other aircraft of its side
                    // are (its jamming covers aircraft only: Escorts).)
                    bool supports = aircraft.StandsOff && about.Any(Enemy)
                                    && about.Any(t => !Enemy(t) && t != aircraft && !t.StandsOff && (aircraft.Aew || t.Kind == Kind.Aircraft));
                    if (CanStrike(aircraft) || chased || hunts || fights || spots || supports)
                        continue;
                    aircraft.Left = true;
                    aircraft.LeftBand = round;
                    log.Log.Event(log.Band, LogEventKind.Left, aircraft.LogId);
                    more = true;
                }
            }
        }

        private static bool Has(Unit unit, Func<string, WeaponSpec> spec, Func<WeaponSpec, bool> use) =>
            unit.Magazine.Any(w => w.Value > 0 && use(spec(w.Key)));

        // The weapon it carries for this use, the longest-ranged first; null when it has none left.
        // ((0.26, step 6) Through Unit.ByRange when it has been set: no sorting each time.)
        private static string Best(Unit unit, Func<string, WeaponSpec> spec, Func<WeaponSpec, bool> use)
        {
            if (unit.ByRange.Count == unit.Magazine.Count && unit.ByRange.Count > 0)
            {
                foreach (string key in unit.ByRange)
                    if (unit.Magazine[key] > 0 && use(spec(key)))
                        return key;
                return null;
            }
            return unit.Magazine.Where(w => w.Value > 0 && use(spec(w.Key))).OrderByDescending(w => spec(w.Key).RangeNm).Select(w => w.Key).FirstOrDefault();
        }

        // ((0.26, battle viewer) The unit an attack's salvo was aimed at (LogSalvo.Aim: the viewer's missile track ends there, whatever became
        // of its rounds); no roll, nothing else changed.)
        private static LogSalvo Aimed(LogSalvo salvo, Unit target)
        {
            if (salvo != null && target != null)
                salvo.Aim = target.LogId;
            return salvo;
        }

        // Rounds fired off a unit's magazine (as many as it has, `rounds` at most), and (0.26, auto-resolve step 4) their salvo in the log,
        // for what becomes of them; null when it had none (nothing fired, nothing logged).
        private static LogSalvo Fire(Recorder log, Unit unit, string ammo, LogPhase phase, int rounds = 1)
        {
            rounds = Math.Min(rounds, unit.Magazine.TryGetValue(ammo, out int left) ? left : 0);
            if (rounds <= 0)
                return null;
            unit.Magazine[ammo] = left - rounds;
            unit.Fired[ammo] = (unit.Fired.TryGetValue(ammo, out int n) ? n : 0) + rounds;
            // ((0.26, auto-resolve step 5) A weapon at the enemy, not a defence's: a datum for a submarine, the shooter given away otherwise
            // (Sight: found the next band), and a silent group's radars on.)
            if (phase != LogPhase.AirDefence && phase != LogPhase.MissileDefence && phase != LogPhase.InFlight)
            {
                unit.FiredBand = log.Round;
                if (unit.OpenedBand < 0)
                    unit.OpenedBand = log.Round;
            }
            return log.Log.Salvo(log.Band, phase, unit.LogId, ammo, rounds);
        }

        // Where a side's strikes and salvos go, as a commander concentrates them: the most valuable target not yet as good
        // as sunk (what it has taken and what is already on its way, Expect, below its capacity), of equals the one hurt
        // most; when all are as good as sunk, one of them, the more valuable the likelier.
        private static Unit Target(List<Unit> targets, Dictionary<Unit, double> pending, Random rng)
        {
            double Hurt(Unit t) => t.Damage + (pending.TryGetValue(t, out double p) ? p : 0);
            // (Among equals, the one already hurt most: finish it off.)
            Unit open = targets.Where(t => Hurt(t) < t.Capacity)
                .OrderByDescending(t => t.Value).ThenByDescending(Hurt).ThenBy(_ => rng.Next()).FirstOrDefault();
            return open ?? ByValue(targets, rng);
        }

        // Damage on its way to a target: hits made, or a missile's Power times the share expected to get through.
        private static void Expect(Dictionary<Unit, double> pending, Unit target, double power) =>
            pending[target] = (pending.TryGetValue(target, out double p) ? p : 0) + power;

        // A target, the more valuable the likelier.
        private static Unit ByValue(List<Unit> targets, Random rng)
        {
            double pick = rng.NextDouble() * targets.Sum(t => Math.Max(1, t.Value));
            foreach (Unit target in targets)
            {
                pick -= Math.Max(1, target.Value);
                if (pick <= 0)
                    return target;
            }
            return targets[targets.Count - 1];
        }

        // The battle's units with what they carry (less what they fired in a battle fought in part), and the carriers'
        // aircraft aloft; (0.23) and the enemy's aircraft in flight in a battle left (`airborne`, AirborneUnits).
        // `arrival`: those armed against only the enemy aircraft that can get there (Facing). (0.23: only on an early leave)
        // Without `launch`, no air wing aloft.
        private static List<Unit> Units(BattlePlan plan, IUnitCatalog catalog, IReadOnlyDictionary<string, Dictionary<string, int>> alreadyFired,
                                        IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost = null, IReadOnlyDictionary<string, WingDraw> wingUsed = null,
                                        IReadOnlyList<(BattleExit.Airborne Aircraft, BattleUnit Carrier)> airborne = null, Arrival arrival = null, bool launch = true,
                                        Dictionary<BattleUnit, DeckLeft> decks = null, bool continued = false)
        {
            List<Unit> aloft = AirborneUnits(plan, catalog, airborne, arrival, launch);
            var units = new List<Unit>();
            // (0.23) Not a field (Sim/BattleFields: a played battle's only, no weapons; not a target here yet).
            foreach (BattleUnit battle in plan.Units.Where(u => u.Kind != BattleUnitKind.Field))
            {
                Dictionary<string, int> spent = alreadyFired != null && alreadyFired.TryGetValue(battle.Tag, out Dictionary<string, int> s) ? s : null;
                int Left(string ammo, int n) => Math.Max(0, n - (spent != null && spent.TryGetValue(ammo, out int f) ? f : 0));
                var unit = new Unit { Battle = battle, SideId = battle.SideId, Value = Scoring.ValueOf(catalog, battle) };
                switch (battle.Kind)
                {
                    case BattleUnitKind.Land:
                        unit.Kind = Kind.Land;
                        unit.Capacity = LandCapacity;
                        var (aaw, asuw) = Invasions.LandRating(battle.UnitIni);
                        var (aawNm, _) = Invasions.LandReachNm(battle.UnitIni);
                        // ((0.26, auto-resolve step 8: SAM sites fire what their file carries, invariant I2) A SAM site's or an
                        // anti-aircraft gun's own weapons, full in each battle as a played battle loads them (SiteAirDefence: an SA-3 site's 32
                        // SA-3, a ZSU-57's 260 57 mm rounds, these over the target it guards: CloseIn); "ground-sam" from its rating only when
                        // the file gives none.)
                        Dictionary<string, int> air = aaw > 0 ? SiteAirDefence(catalog, battle.UnitIni) : null;
                        // ((Rework G10) Silent as it came, its SAM site struck (Battles.DefenceUnit): nothing to fire, there to be destroyed.)
                        int AirLeft(string key, int rounds) => battle.SamsSilent ? 0 : Left(key, rounds);
                        if (air != null && air.Count > 0)
                            foreach (var w in air)
                                unit.Load(w.Key, w.Value, AirLeft(w.Key, w.Value));
                        else if (aaw > 0)
                        {
                            string sam = LandSam(aawNm).Key;
                            unit.Load(sam, aaw * 2, AirLeft(sam, aaw * 2));
                        }
                        Dictionary<string, int> missiles = asuw > 0 && !Invasions.LandGun(battle.UnitIni) ? BatteryMissiles(catalog, battle.UnitIni) : null;
                        // ((Rework G7) Dry as it came, its coastal missile site struck (Battles.DefenceUnit), a gun battery too: nothing to fire, there to be destroyed.)
                        int Asuw(int rounds) => battle.LandDry ? 0 : rounds;
                        if (asuw > 0 && Invasions.LandGun(battle.UnitIni))
                            unit.Load(LandGun.Key, asuw * GroundGunRounds, Left(LandGun.Key, Asuw(asuw * GroundGunRounds)));
                        else if (missiles != null && missiles.Count > 0)
                        {
                            // (0.26, auto-resolve step 3) A coastal battery fires what its file carries (BatteryMissiles: a
                            // Redut 1 SS-N-3B, 248 nm and Power 95, not 6 generic 50 nm missiles of Power 40), less what it fired in
                            // battles before and hasn't reloaded (BattleUnit.LandSpent, Invasions.BatterySpent: used up across
                            // battles) and what it fired in a battle fought in part.
                            foreach (var missile in missiles)
                            {
                                int before = battle.LandSpent != null && battle.LandSpent.TryGetValue(missile.Key, out int s2) ? s2 : 0;
                                unit.Load(missile.Key, missile.Value, Left(missile.Key, Asuw(Math.Max(0, missile.Value - before))));
                            }
                        }
                        else if (asuw > 0)
                            unit.Load(LandSsm.Key, asuw, Left(LandSsm.Key, Asuw(asuw)));
                        unit.FixedChannels = aaw > 0 ? 1 : 0;
                        // ((0.26, step 6) Its navy's doctrine, for its SAMs: its file's flag.)
                        ShipSpec landSpec = null;
                        try
                        {
                            landSpec = catalog.Ship(battle.UnitIni);
                        }
                        catch (Exception)
                        {
                            // (A file the catalogue can't read: the generic doctrine, no launchers, as BatteryMissiles has it.)
                        }
                        unit.Doctrine = DoctrineOf(battle, landSpec);
                        // ((1.0.1 package 7: SAM sites as real as ships' SAMs) A SAM site's real guidance channels (Data/Ratings.ChannelsBySam: its Targeting
                        // radars' WeaponChannels, a self-guided missile's launchers), not one for every site; FixedChannels 1 where its file gives none.
                        bool samMissiles = air != null && air.Keys.Any(k => catalog.Weapon(k)?.Missile == true);
                        if (samMissiles && landSpec != null && Ratings.ChannelsBySam(catalog, landSpec) is Dictionary<string, double> siteChannels && siteChannels.Count > 0)
                            unit.Channels = siteChannels;
                        unit.Mobile = landSpec?.IsMobile == true;
                        // ((0.26, auto-resolve step 6) A battery's launchers, its file's, as a ship's: a Redut's one SS-N-3 rail.)
                        if (landSpec != null && (missiles != null && missiles.Count > 0 || samMissiles))
                            SetLaunchers(unit, landSpec, null);
                        break;
                    case BattleUnitKind.Aircraft:
                        unit.Kind = Kind.Aircraft;
                        unit.Capacity = 1;
                        unit.Helicopter = catalog.Aircraft(battle.UnitIni).Helicopter;
                        unit.Loadout = catalog.Aircraft(battle.UnitIni).Loadout(battle.LoadoutName);
                        foreach (var (ammo, full, left) in AircraftLoad(battle, catalog, spent))
                            unit.Load(ammo, full, left);
                        break;
                    default:
                        ShipSpec spec = catalog.Ship(battle.UnitIni);
                        unit.Kind = battle.Kind == BattleUnitKind.Submarine || catalog.IsSubmarine(battle.UnitIni) ? Kind.Submarine : Kind.Ship;
                        // ((0.26, auto-resolve step 6: submarines get their own capacity and take damage like ships) A submarine's
                        // SubmarineShare of a ship's of its displacement: a Los Angeles 36, a Kilo 27; before, any hit a kill.)
                        unit.Capacity = unit.Kind == Kind.Submarine ? SubmarineShare * Capacity(spec) : Capacity(spec);
                        unit.Merchant = spec.Merchant || Ratings.Merchant(spec);
                        unit.IsCarrier = spec.HasRole("Carrier") || spec.HasRole("CVS");
                        unit.Amphibious = spec.HasRole("Landing");
                        unit.Doctrine = DoctrineOf(battle, spec);
                        // ((Custom weapons, CS-rules R10) A ship with a fit fights her fit's weapons: her launchers with them on their pools'
                        // systems (Data/FitFacts), her full load hers, her SAMs' channels by them. None: as before.)
                        ShipFit fit = battle.Hull?.Fit;
                        SetLaunchers(unit, spec, battle.Hull?.Loadout ?? spec.DefaultLoadout, fit);
                        unit.Ciws = spec.Ciws;
                        unit.Ecm = spec.Ecm;
                        IReadOnlyDictionary<string, int> aboard = battle.Hull != null ? battle.Hull.Ammo : (IReadOnlyDictionary<string, int>)Logistics.FullLoad(spec, new Hull());
                        // (Its load when full: the class's, however much of it is aboard now; (custom weapons) her fit's with one.)
                        IReadOnlyDictionary<string, int> fullLoad = fit == null ? spec.Ammo : Logistics.FullLoad(spec, battle.Hull);
                        foreach (var ammo in aboard)
                            unit.Load(ammo.Key, Math.Max(ammo.Value, fullLoad.TryGetValue(ammo.Key, out int full) ? full : 0), Left(ammo.Key, ammo.Value));
                        if (spec.Facts != null)
                        {
                            unit.Channels = Ratings.ChannelsBySam(catalog, spec, battle.Hull?.Loadout ?? spec.DefaultLoadout, fit);
                            unit.Aegis = Ratings.AegisBySam(catalog, spec, battle.Hull?.Loadout ?? spec.DefaultLoadout, fit);
                        }
                        else
                            unit.FixedChannels = SamChannelsOf(spec, catalog, battle.Hull?.Loadout, fit);
                        if (launch)
                            units.AddRange(AirWing(unit, spec, battle, plan, catalog, wingLost, wingUsed,
                                                   aloft.Any(a => a.SideId != battle.SideId && (arrival == null || arrival.Fights(a))), arrival, decks, continued));
                        break;
                }
                units.Add(Crewed(unit));
            }
            units.AddRange(aloft);
            return units;
        }

        // (0.26, auto-resolve step 6) A unit's navy's doctrine (BattleAI/Doctrine.Of, the battle AI's): its BattleUnit.Nation, else the flag of
        // its variant in its class's file (a test's plan names none), else the generic one.
        private static Doctrine DoctrineOf(BattleUnit battle, ShipSpec spec)
        {
            string nation = battle?.Nation;
            if (string.IsNullOrEmpty(nation) && spec != null)
            {
                string variant = battle?.Hull?.Variant ?? battle?.Variant ?? "Default";
                nation = spec.Flags.Where(f => f.Variant == variant).Select(f => f.Nation).FirstOrDefault()
                         ?? spec.Flags.Select(f => f.Nation).FirstOrDefault();
            }
            return Doctrine.Of(nation);
        }

        // (0.26, auto-resolve step 6) A unit's launchers in a loadout (none given: its class's default), from its facts (Data/LauncherFact):
        // none read (a hand-rated spec, a snapshot of before step 6), null, and its weapons fire at the flat rates (Allow).
        // ((Custom weapons, CS-rules R10) `fit`: her fit's weapons added to their pools' launchers, Data/FitFacts; none: the loadout's own.)
        private static void SetLaunchers(Unit unit, ShipSpec spec, string loadout, ShipFit fit = null)
        {
            if (spec?.Facts?.Launchers == null || !spec.Facts.Launchers.TryGetValue(loadout ?? spec.DefaultLoadout, out List<LauncherFact> launchers)
                && !spec.Facts.Launchers.TryGetValue(spec.DefaultLoadout, out launchers) || launchers == null || launchers.Count == 0)
                return;
            launchers = FitFacts.Launchers(launchers, spec, loadout ?? spec.DefaultLoadout, fit);
            unit.Launchers = launchers;
            unit.LauncherLeft = new int[launchers.Count];
        }

        // An aircraft's load, each weapon full and left: its loadout; a flight that fired some before carries its share of what
        // the flight has left of each weapon (the flight's count, kept at 0 once all are fired), less what it fired in a battle
        // fought in part (`spent`). (The share dealt by its place in the flight, FlightShare: rounded up for each, 4 F-14s with one
        // AIM-54 left had 4.)
        private static IEnumerable<(string Ammo, int Full, int Left)> AircraftLoad(BattleUnit battle, IUnitCatalog catalog, Dictionary<string, int> spent)
        {
            Flight flight = battle.Flight;
            foreach (var weapon in catalog.Aircraft(battle.UnitIni).Loadout(battle.LoadoutName).Weapons)
            {
                int carried = weapon.Value;
                if (flight != null && flight.Weapons.TryGetValue(weapon.Key, out int left))
                    carried = Math.Min(carried, FlightShare(left, flight.Airframes.Count, flight.Airframes.IndexOf(battle.Airframe)));
                yield return (weapon.Key, weapon.Value, Math.Max(0, carried - (spent != null && spent.TryGetValue(weapon.Key, out int fired) ? fired : 0)));
            }
        }

        // An aircraft's share of what its flight of `count` has left of a weapon (`left`), by its place in the flight (`index`; not in
        // it, -1: the least share): `left` dealt out, the first `left` % `count` one more, so the shares add up to `left` (before each is capped at
        // its loadout). Battles.ApplyLosses charges an aircraft lost the same.
        internal static int FlightShare(int left, int count, int index)
        {
            if (left <= 0)
                return 0;
            count = Math.Max(1, count);
            return left / count + (index >= 0 && index < left % count ? 1 : 0);
        }

        // (0.23: enemy carrier aircraft in reach fight as themselves) The enemy's
        // aircraft in flight that aren't campaign units, in a battle left (BattleExit.Settle): each as itself, an aircraft of its
        // carrier's side carrying what it was read with (Airborne.Weapons; not read, the loadout its carrier's wing would fly
        // against this enemy, AirWingLoadout; none, nothing), its carrier the one it belongs to (its losses and what it fires
        // kept on that wing, as a wing's aircraft; none afloat, nothing kept). Already armed: not from the magazine (the battle
        // read its load as aboard). (0.23) Without `launch` the other side's ships fly nothing: armed against what is there (Facing).
        private static List<Unit> AirborneUnits(BattlePlan plan, IUnitCatalog catalog, IReadOnlyList<(BattleExit.Airborne Aircraft, BattleUnit Carrier)> airborne,
                                                Arrival arrival, bool launch)
        {
            var units = new List<Unit>();
            foreach (var (aircraft, carrier) in airborne ?? new List<(BattleExit.Airborne, BattleUnit)>())
            {
                string side = carrier?.SideId ?? plan.Engagement.EnemySideId;
                AircraftSpec spec = string.IsNullOrEmpty(aircraft.UnitIni) ? null : catalog.Aircraft(aircraft.UnitIni);
                var unit = new Unit { SideId = side, Kind = Kind.Aircraft, Virtual = true, Aloft = true, Capacity = 1, Value = spec == null ? 0 : Scoring.AircraftValue(spec),
                                      Carrier = carrier, AircraftIni = aircraft.UnitIni, At = aircraft.Position, Helicopter = spec?.Helicopter == true };
                IEnumerable<KeyValuePair<string, int>> load = aircraft.Weapons;
                if (load == null && spec != null)
                {
                    var (air, ships, subs, land) = Facing(plan, catalog, side, false, arrival, launch);
                    // ((0.26, auto-resolve 10c) As its wing would fly it: the intercept loadout against a bomber raid.)
                    unit.Loadout = AirWingLoadout(spec, air, ships, subs, land, catalog, air && spec.Loadouts.Any(l => AirRoles.Intercept(l.Name)) && arrival != null && arrival.Raided(carrier));
                    load = unit.Loadout?.Weapons;
                }
                foreach (var weapon in (load ?? new Dictionary<string, int>()).Where(w => w.Value > 0))
                    unit.Load(weapon.Key, weapon.Value, weapon.Value);
                units.Add(Crewed(unit));
            }
            return units;
        }

        // (0.23: an auto-resolved intercept fought every enemy fighter within 300 nm at once, a field's MiGs 250 nm off
        // before the bombers were down; late arrivals by flying time, both sides, the
        // player's own field sorties too) The band each aircraft comes into the fight in (Unit.JoinsAt, counted from the first
        // fought): at once if its group is one of the contact's (Engagement.Contacts) or it starts within ArriveNm of the nearest
        // enemy unit; else a band late, and one more for each RoundHours of its cruise (AircraftSpec.CruiseKnots) past that: a
        // MiG-23 sortie 300 nm off (Mach 0.93, 533 kn) comes in the second band, once those in the contact have fought the first.
        // Where each starts: its place in the plan, or in `positions` (a battle left: where it was then, BattleExit.Settle); a
        // carrier's wing aloft at its carrier; one in flight in a battle left where it was read (Unit.At). Ships, submarines and
        // units ashore are there from the start, and so is everything in a plan without places (all at one point, as tests make them).
        // Worked out before anything is armed: a carrier's wing flies against the enemy aircraft that can get there (Facing).
        // (0.23: as in played battles) An aircraft of the plan's whose
        // strike weapons left are all stand-off missiles (StandOff) is in at once too when its flight starts (any aircraft of it)
        // within where it lets them go (ReleaseNm) and Battles.StandOffMarginNm of an enemy they can hit (a ship, a unit ashore): a
        // Backfire raid joining the contact, which a played battle starts 110 nm from our ships (Battles.StandOffStart) to launch
        // its AS-4s from 100, strikes in the first band, not a band late.
        // (0.25) A carrier's group and flights linked into the contact from wherever they are (Battles.Link,
        // Engagement.Linked) are not "of the contact" here: a linked flight comes in by its flying time like any other (an A-6
        // strike 400 nm off, about other business, struck the SAG in the first band), and a linked carrier's wing from where she
        // is. A linked group's ships that start beyond its join range of the contact (ContactRanges.JoinNm, as InReach takes any
        // other group) aren't in the exchange at all (Remote): its ships 250 nm off, brought in by a CAP's contact, fought the
        // enemy's SAG to 3 nm. Their wing still flies from them, and comes in by its flying time.
        private sealed class Arrival
        {
            // The bands fought: one that comes in at or after the last isn't in the battle.
            // ((0.26, step 6) Set again once the bands are known: Resolve.)
            public int Rounds;
            private readonly IUnitCatalog _catalog;
            private readonly IReadOnlyDictionary<string, GeoPoint> _positions;
            private readonly IReadOnlyDictionary<string, Dictionary<string, int>> _fired;
            private readonly string _player;
            private readonly double _reach;
            private readonly List<Mover> _contacts;
            // (0.25) The linked groups' ids, and the linked ships out of the exchange.
            private readonly HashSet<int> _linked;
            private readonly HashSet<BattleUnit> _remote;
            // Where each unit starts and whether it is the player's (not the fields, as in the exchange); a carrier's wing is at it.
            // What a strike takes it for: Ship a surface ship, Land a unit ashore (Hits), else none.
            private readonly List<(bool Ours, GeoPoint At, BattleUnitKind? Struck)> _starts;
            private readonly Dictionary<BattleUnit, List<WeaponSpec>> _standOff = new Dictionary<BattleUnit, List<WeaponSpec>>();
            // Where each flight's aircraft start (its wingmen spread behind its leader).
            private readonly Dictionary<Flight, List<GeoPoint>> _flights;

            public Arrival(BattlePlan plan, IUnitCatalog catalog, IReadOnlyDictionary<string, GeoPoint> positions,
                           IReadOnlyList<(BattleExit.Airborne Aircraft, BattleUnit Carrier)> airborne, int rounds,
                           IReadOnlyDictionary<string, Dictionary<string, int>> alreadyFired = null, bool launch = true,
                           IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost = null)
            {
                Rounds = rounds;
                _catalog = catalog;
                _plan = plan;
                _launch = launch;
                _wingLost = wingLost;
                _positions = positions;
                _fired = alreadyFired;
                _player = plan.Engagement.PlayerSideId;
                _reach = ArriveNm(plan.Engagement);
                _contacts = plan.Engagement.Contacts.ToList();
                _linked = new HashSet<int>(plan.Engagement.Linked);
                ContactRanges ranges = plan.Engagement.Ranges ?? ContactRanges.OpenSea;
                _remote = new HashSet<BattleUnit>(plan.Units.Where(u => (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine) && u.TaskForce != null
                                                                        && _linked.Contains(u.TaskForce.Id)
                                                                        // ((1.0.4 contact rings) A ringed contact's ships' can-join area.)
                                                                        && !Battles.CanJoinAt(plan.Engagement, Start(u), air: false)));
                string enemy = plan.Engagement.EnemySideId;
                BattleUnitKind? Struck(BattleUnit u) => u.Kind == BattleUnitKind.Land || u.Kind == BattleUnitKind.Ship && !catalog.IsSubmarine(u.UnitIni) ? u.Kind : (BattleUnitKind?)null;
                _starts = plan.Units.Where(u => u.Kind != BattleUnitKind.Field && !_remote.Contains(u)).Select(u => (u.SideId == _player, Start(u), Struck(u)))
                    .Concat((airborne ?? new List<(BattleExit.Airborne, BattleUnit)>()).Select(a => ((a.Carrier?.SideId ?? enemy) == _player, a.Aircraft.Position, (BattleUnitKind?)null)))
                    .ToList();
                _flights = plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && u.Flight != null).GroupBy(u => u.Flight)
                    .ToDictionary(g => g.Key, g => g.Select(Start).ToList());
            }

            private GeoPoint Start(BattleUnit unit) => _positions != null && _positions.TryGetValue(unit.Tag, out GeoPoint p) ? p : unit.Position;

            // ((0.26, auto-resolve step 8) Where a unit of the exchange starts: one in flight where it was read, a carrier's wing at its carrier,
            // any other at its place; null when unknown.)
            public GeoPoint? From(Unit unit) =>
                unit.At ?? (unit.Virtual ? (unit.Carrier != null ? Start(unit.Carrier) : (GeoPoint?)null) : unit.Battle != null ? Start(unit.Battle) : (GeoPoint?)null);

            public int JoinsAt(Unit unit) => unit.Virtual
                ? JoinsAt(unit.Carrier, unit.AircraftIni, unit.SideId, unit.At, unit.Aloft)
                : JoinsAt(unit.Battle, unit.Battle.UnitIni, unit.SideId, unit.At, unit.Aloft);

            public bool Fights(Unit unit) => JoinsAt(unit) < Rounds;

            // An aircraft of the plan's, or of a carrier's air group (`own` the carrier).
            public bool Fights(BattleUnit own, string ini) => JoinsAt(own, ini, own.SideId, null, false) < Rounds;

            // `own`: the aircraft's battle unit, or its carrier; `at`: where one in flight in a battle left was read, which it comes from.
            private int JoinsAt(BattleUnit own, string ini, string sideId, GeoPoint? at, bool aloft)
            {
                if (!aloft && own != null && InContact(own))
                    return 0;
                GeoPoint? from = at ?? (own != null ? Start(own) : (GeoPoint?)null);
                if (from == null)
                    return 0;
                bool ours = sideId == _player;
                // ((0.26, auto-resolve step 8: CAP fighters stand at their doctrine CAP station from their group) A
                // fighter of the plan (no strike weapon aboard) over its own side's ships is on their CAP: in the battle from the first band,
                // where its ships are, however far the raid comes from.)
                if (!aloft && own?.Kind == BattleUnitKind.Aircraft && _starts.Any(s => s.Ours == ours && s.Struck == BattleUnitKind.Ship && GeoPoint.DistanceNm(from.Value, s.At) <= _reach + 0.01)
                    && Defender(own))
                    return 0;
                // ((0.26, auto-resolve 10c: a carrier's wing fighters on CAP from the first band against a raid) A
                // carrier's wing fighter (a fighter type, not a multirole one: WingFighter) is on her CAP when she faces an air raid on her
                // group (Raided), in the battle from the first band as a fighter of the plan over its ships is. Before, it came in by its carrier's
                // distance from the nearest enemy: a Backfire raid 300 nm off with nothing nearer kept the F-14s out until the raid had released
                // and gone home. Not a linked carrier's far off (Remote): her CAP covers her own group.)
                if (!aloft && own?.Kind == BattleUnitKind.Ship && !_remote.Contains(own) && WingFighter(ini) && Raided(own))
                    return 0;
                double nearest = _starts.Where(s => s.Ours != ours).Select(s => GeoPoint.DistanceNm(from.Value, s.At)).DefaultIfEmpty(0).Min();
                // ((0.26, step 6) A hundredth of a mile's play: a unit placed at the reach exactly, as a benchmark places one, is within it.)
                if (nearest <= _reach + 0.01)
                    return 0;
                // (0.23) Its flight (as one: a played battle places its leader) within where its stand-off missiles go
                // from (the nearest of them) and the margin of a played battle's start of an enemy they can hit (a hundredth of a
                // mile over: as Battles places it).
                if (!aloft && own?.Kind == BattleUnitKind.Aircraft && StandOff(own) is List<WeaponSpec> missiles && missiles.Count > 0)
                {
                    double within = missiles.Min(ReleaseNm) + Battles.StandOffMarginNm + 0.01;
                    List<GeoPoint> raid = own.Flight != null && _flights.TryGetValue(own.Flight, out List<GeoPoint> starts) ? starts : new List<GeoPoint> { from.Value };
                    if (_starts.Any(s => s.Ours != ours && (s.Struck == BattleUnitKind.Ship ? missiles.Any(w => w.Asuw) : s.Struck == BattleUnitKind.Land && missiles.Any(w => w.Land))
                                         && raid.Any(r => GeoPoint.DistanceNm(r, s.At) <= within)))
                        return 0;
                }
                // (A type not read, as AircraftSpec has it.)
                double knots = (string.IsNullOrEmpty(ini) ? new AircraftSpec() : _catalog.Aircraft(ini)).CruiseKnots;
                return 1 + (int)Math.Floor((nearest - _reach) / (Math.Max(1, knots) * AutoResolve.RoundHours));
            }

            // ((0.26, step 8) An aircraft of the plan with no strike weapon left and an air-to-air missile: a fighter, a CAP over its ships.)
            private bool Defender(BattleUnit aircraft)
            {
                Dictionary<string, int> spent = _fired != null && _fired.TryGetValue(aircraft.Tag, out Dictionary<string, int> s) ? s : null;
                List<WeaponSpec> load = AircraftLoad(aircraft, _catalog, spent).Where(w => w.Left > 0).Select(w => _catalog.Weapon(w.Ammo)).Where(w => w != null).ToList();
                return !load.Any(Strike) && load.Any(Aam);
            }

            // ((0.26, auto-resolve 10c) A ship's air group type that flies CAP: a fighter (the Fighter role, not a multirole one: an F-14, not
            // an F/A-18, whose cover share comes by its distance as before) with an armed air-superiority loadout.)
            private bool WingFighter(string ini)
            {
                if (string.IsNullOrEmpty(ini))
                    return false;
                AircraftSpec type = _catalog.Aircraft(ini);
                return !Multirole(type) && type.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase))
                       && type.Loadouts.Any(l => AirRoles.For(l, AirRole.AirSuperiority, _catalog));
            }

            // ((0.26, auto-resolve 10c) Whether a carrier faces an air raid (a bomber raid): an enemy aircraft of the plan
            // with a strike weapon left (Strike: anti-ship or land attack), or an enemy ship in the exchange whose air group has a fixed-wing type
            // with an armed anti-ship or strike loadout (a carrier's alpha strike), whose nearest ship of hers (from where it starts) is within
            // ArriveNm of her: a raid on her own group, not on a frigate 150 nm off (ALateCapFindsTheRaidGone: her F-14s still come late there).
            // Her wing fighters fly CAP from the first band then (JoinsAt) and take the intercept loadout (AirWingLoadout's `bombers`). Only a
            // raid that comes into the battle (Fights: not one 1,500 nm off that never arrives), and a deck's only when the ships fly their wings
            // (`launch`: a late leave's round flies none), its aircraft lost already off it (`wingLost`). (Enemy strike aircraft already in flight
            // in a battle continued, BattleExit's `airborne`, aren't counted as raiders: they come with no plan unit.) The raiders once a side,
            // the answer once a carrier.)
            private readonly Dictionary<string, List<GeoPoint>> _raiders = new Dictionary<string, List<GeoPoint>>();
            private readonly Dictionary<BattleUnit, bool> _raided = new Dictionary<BattleUnit, bool>();
            // (The sides whose raiders are being worked out: an enemy deck's strike type asked whether it arrives (Fights) never comes back
            // here for a side under way: no loop.)
            private readonly HashSet<string> _raidersUnderWay = new HashSet<string>();
            private BattlePlan _plan;
            private bool _launch;
            private IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> _wingLost;

            public bool Raided(BattleUnit carrier)
            {
                if (carrier == null || _plan == null)
                    return false;
                if (_raided.TryGetValue(carrier, out bool raided))
                    return raided;
                string side = carrier.SideId ?? "";
                if (!_raiders.TryGetValue(side, out List<GeoPoint> raiders))
                {
                    if (!_raidersUnderWay.Add(side))
                        return false;
                    try
                    {
                        _raiders[side] = raiders = _plan.Units.Where(u => u.SideId != carrier.SideId && Raider(u)).Select(Start).ToList();
                    }
                    finally
                    {
                        _raidersUnderWay.Remove(side);
                    }
                }
                bool ours = carrier.SideId == _player;
                GeoPoint at = Start(carrier);
                List<GeoPoint> ships = _starts.Where(s => s.Ours == ours && s.Struck == BattleUnitKind.Ship).Select(s => s.At).ToList();
                raided = ships.Count > 0 && raiders.Any(r => GeoPoint.DistanceNm(ships.OrderBy(s => GeoPoint.DistanceNm(r, s)).First(), at) <= _reach + 0.01);
                _raided[carrier] = raided;
                return raided;
            }

            // An enemy raider of the plan: an aircraft (not a helicopter) with a strike weapon left that comes into the battle; a ship in the
            // exchange whose air group (less what it lost: `wingLost`) has a fixed-wing type with an armed anti-ship or strike loadout that
            // comes, when the ships fly their wings.
            private bool Raider(BattleUnit u)
            {
                if (u.Kind == BattleUnitKind.Aircraft)
                {
                    if (string.IsNullOrEmpty(u.UnitIni) || _catalog.Aircraft(u.UnitIni).Helicopter)
                        return false;
                    Dictionary<string, int> spent = _fired != null && u.Tag != null && _fired.TryGetValue(u.Tag, out Dictionary<string, int> s) ? s : null;
                    return AircraftLoad(u, _catalog, spent).Where(w => w.Left > 0).Select(w => _catalog.Weapon(w.Ammo)).Any(w => w != null && Strike(w))
                           && Fights(u, u.UnitIni);
                }
                if (!_launch || u.Kind != BattleUnitKind.Ship || _remote.Contains(u))
                    return false;
                ShipSpec spec = _catalog.Ship(u.UnitIni);
                IEnumerable<(string Aircraft, int Count)> group = u.Hull != null ? CarrierWings.CameIn(spec, u.Hull, u.ParkedReady) : spec.AirGroupOf(u.Variant);
                return group.Select(g => (g.Aircraft, Count: g.Count - (_wingLost?.Count(l => l.CarrierTag == u.Tag && l.UnitIni == g.Aircraft) ?? 0)))
                    .Where(g => g.Count > 0)
                    .Any(g => _catalog.Aircraft(g.Aircraft) is AircraftSpec t && !t.Helicopter
                              && t.Loadouts.Any(l => AirRoles.For(l, AirRole.AntiShip, _catalog) || AirRoles.For(l, AirRole.Strike, _catalog))
                              && Fights(u, g.Aircraft));
            }

            // (0.23) An aircraft of the plan's strike weapons left (Strike; less what it fired in a battle fought in part)
            // when they are all stand-off missiles (ReleaseNm beyond the target); none with a bomb, rocket, torpedo or short missile
            // among them.
            private List<WeaponSpec> StandOff(BattleUnit aircraft)
            {
                if (_standOff.TryGetValue(aircraft, out List<WeaponSpec> missiles))
                    return missiles;
                Dictionary<string, int> spent = _fired != null && _fired.TryGetValue(aircraft.Tag, out Dictionary<string, int> s) ? s : null;
                List<WeaponSpec> strike = AircraftLoad(aircraft, _catalog, spent).Where(w => w.Left > 0).Select(w => _catalog.Weapon(w.Ammo))
                    .Where(w => w != null && Strike(w)).ToList();
                return _standOff[aircraft] = strike.Any(w => ReleaseNm(w) <= 0) ? new List<WeaponSpec>() : strike;
            }

            // (0.25) A ship of a group linked into the contact from beyond its join range: not in the exchange.
            public bool Remote(BattleUnit unit) => unit != null && _remote.Contains(unit);

            // Of a group in the contact; a stand-in for an unidentified unit (AutoResolve.Assumed), which has no group, by its group's id.
            // (0.25) Not one linked into it (Battles.Link): that comes in by where it is.
            private bool InContact(BattleUnit unit) => ((Mover)unit.TaskForce ?? unit.Flight) is Mover group
                ? _contacts.Contains(group) && !_linked.Contains(group.Id)
                : unit.GroupId != 0 && !_linked.Contains(unit.GroupId) && _contacts.Any(c => c.Id == unit.GroupId);
        }

        // (0.23) How near the enemy an aircraft starts to be in the fight from the first band (Arrival): the contact's range
        // (ContactRanges.ContactNm), 40 nm at least (BandNm[1]): a submarine contact's 25 nm would leave out of a battle left
        // after its first half hour aircraft within 40 nm of the enemy, which BattleExit has fight their round.
        public static double ArriveNm(Engagement engagement) =>
            Math.Max((engagement.Ranges ?? ContactRanges.OpenSea).ContactNm, BandNm[1]);

        // What a side's aircraft meet in the battle: enemy aircraft (in it, or aboard an enemy ship able to fight or strike: carrier
        // against carrier, fighters to cover; a destroyer's helicopter doesn't count; (0.23) or in flight, `aloft`), ships,
        // submarines and units ashore. (0.23) With `arrival`, only enemy aircraft that can get there before the end. (0.23)
        // Without `launch` (Resolve), none aboard a ship: they stay there.
        private static (bool Air, bool Ships, bool Subs, bool Land) Facing(BattlePlan plan, IUnitCatalog catalog, string sideId, bool aloft, Arrival arrival, bool launch = true)
        {
            bool Comes(BattleUnit own, string ini) => arrival == null || arrival.Fights(own, ini);
            bool enemyAir = aloft || plan.Units.Any(u => u.SideId != sideId && (u.Kind == BattleUnitKind.Aircraft && Comes(u, u.UnitIni)
                || launch && u.Kind == BattleUnitKind.Ship && (u.Hull != null ? CarrierWings.CameIn(catalog.Ship(u.UnitIni), u.Hull, u.ParkedReady).Where(g => g.Count > 0)
                                                     : catalog.Ship(u.UnitIni).AirGroupOf(u.Variant)).Any(g => Threat(catalog.Aircraft(g.Aircraft)) && Comes(u, g.Aircraft))));
            // (0.25: not a linked group's ships far off, Arrival.Remote.)
            bool There(BattleUnit u) => arrival == null || !arrival.Remote(u);
            bool enemyShips = plan.Units.Any(u => u.SideId != sideId && u.Kind == BattleUnitKind.Ship && There(u));
            bool enemyLand = plan.Units.Any(u => u.SideId != sideId && u.Kind == BattleUnitKind.Land);
            bool enemySubs = plan.Units.Any(u => u.SideId != sideId && u.Kind == BattleUnitKind.Submarine && There(u));
            return (enemyAir, enemyShips, enemySubs, enemyLand);
        }

        // SAMs a ship guides at raiders at once, a band, full: (0.26, own ratings) the fire-control channels of its loadout's SAMs, raw
        // (Data/Ratings.SamChannels: a Ticonderoga 12, a Kirov 16, a Nimitz 24, a Knox 4); a hand-rated spec's half its HandAaw rounded up
        // (at least one with SAMs), as every ship's was from its [AI] AAW_Capability before 0.26 (a Kirov or a Ticonderoga 5). None
        // without SAMs.
        // ((Custom weapons) `fit`: her fit's SAMs; null as before.)
        public static int SamChannelsOf(ShipSpec spec, IUnitCatalog catalog, string loadout = null, ShipFit fit = null) =>
            (int)Math.Round(Ratings.SamChannels(catalog, spec, loadout, fit: fit));

        // A carrier's (or any ship's) aircraft aloft: AirWingShare of each type of its air group (at least one), each in
        // the loadout the enemy there calls for (AirWingLoadout). (0.22: carrier aircraft lost stay lost, ordnance drawn
        // from the carrier's magazine) A carrier's of the aircraft it has aboard (CarrierWings.Aboard, less `wingLost`
        // in a battle fought in part; none left of a type, none of it fly), each armed from its magazine (less `wingUsed`):
        // one it can't arm stays aboard. (0.23) `enemyAloft`: the enemy's aircraft in flight in a battle left are enemy
        // aircraft too; `arrival`: only those that can get there (Facing).
        // ((0.26, auto-resolve 10d C) A carrier facing enemy ships flies her first wave by her doctrine instead (FirstWave); not in the rest of
        // a battle played in part (`continued`: its decks fly what the leave gives them, as before).)
        private static List<Unit> AirWing(Unit ship, ShipSpec spec, BattleUnit battle, BattlePlan plan, IUnitCatalog catalog,
                                          IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost, IReadOnlyDictionary<string, WingDraw> wingUsed,
                                          bool enemyAloft, Arrival arrival, Dictionary<BattleUnit, DeckLeft> decks = null, bool continued = false)
        {
            var wing = new List<Unit>();
            if (ship.Kind != Kind.Ship)
                return wing;
            Hull hull = battle.Hull;
            bool tracked = CarrierWings.Tracked(spec, hull);
            DeckMagazine deck = tracked ? CarrierWings.Capacity(spec, hull) : null;
            WingDraw used = wingUsed != null && wingUsed.TryGetValue(battle.Tag, out WingDraw u) ? u : null;
            // (0.25: carriers as airfields) Her flights ready on deck (BattleUnit.ParkedReady) aboard, their load in her
            // magazine (CarrierWings.CameIn, ReadyLoad): the auto-resolve window's odds before they stand down; a played battle left
            // early, read against both (BattleSession.Wings), less those still waiting on her deck as it ended (`Waiting`, with their
            // load: they stay armed and held with it, Battles.SettleDecks, so the rest fought here neither flies them nor fires it).
            WingDraw ready = battle.ParkedReady.Count > 0 ? CarrierWings.ReadyLoad(catalog, battle.ParkedReady) : new WingDraw();
            List<ParkedReady> waiting = wingUsed == null ? new List<ParkedReady>() : battle.ParkedReady.Select(r =>
            {
                var part = new ParkedReady { Pending = r.Pending, UnitIni = r.UnitIni, LoadoutName = r.LoadoutName, Squadron = r.Squadron };
                part.Airframes.AddRange(r.Airframes.Take(Math.Max(0, r.Waiting ?? r.Airframes.Count)));
                return part;
            }).Where(p => p.Airframes.Count > 0).ToList();
            WingDraw held = waiting.Count > 0 ? CarrierWings.ReadyLoad(catalog, waiting) : new WingDraw();
            var waitingOf = waiting.GroupBy(p => p.UnitIni).ToDictionary(g => g.Key, g => g.Sum(p => p.Airframes.Count));
            double points = deck == null ? 0 : CarrierWings.PointsOf(spec, hull) + ready.Points - held.Points - (used?.Points ?? 0);
            var stores = deck == null ? new Dictionary<string, int>()
                : deck.Stores.Keys.ToDictionary(k => k, k => CarrierWings.StoreOf(spec, hull, k) + (ready.Stores.TryGetValue(k, out int r) ? r : 0)
                                                               - (held.Stores.TryGetValue(k, out int h) ? h : 0)
                                                               - (used != null && used.Stores.TryGetValue(k, out int n) ? n : 0));
            // ((0.26, auto-resolve 10c: a new wave only if the carrier still has the weapons) What her magazine has
            // left once her flights are armed: what a flight back on her deck is armed again from (Rearm).
            if (deck != null && decks != null)
                decks[battle] = new DeckLeft { Deck = deck, Points = points, Stores = stores };
            List<(string Aircraft, int Count)> group = tracked
                ? CarrierWings.CameIn(spec, hull, battle.ParkedReady).Select(g => (g.Aircraft, g.Count - (waitingOf.TryGetValue(g.Aircraft, out int w) ? w : 0)
                                                                                                     - (wingLost?.Count(l => l.CarrierTag == battle.Tag && l.UnitIni == g.Aircraft) ?? 0))).ToList()
                : spec.AirGroupOf(hull?.Variant ?? battle.Variant, hull?.Name);
            var (enemyAir, enemyShips, enemySubs, enemyLand) = Facing(plan, catalog, battle.SideId, enemyAloft, arrival);
            // (Armed from the magazine: what it can't arm stays aboard.)
            bool CanArm(LoadoutSpec flown) => deck == null || CarrierWings.CanArm(deck, points, stores, CarrierWings.Cost(catalog, flown.Weapons));
            bool Arm(LoadoutSpec flown)
            {
                if (deck == null)
                    return true;
                WingDraw cost = CarrierWings.Cost(catalog, flown.Weapons);
                if (!CarrierWings.CanArm(deck, points, stores, cost))
                    return false;
                points -= cost.Points;
                foreach (var store in cost.Stores)
                    stores[store.Key] = (stores.TryGetValue(store.Key, out int n) ? n : 0) - store.Value;
                if (decks != null && decks.TryGetValue(battle, out DeckLeft left))
                    left.Points = points;
                return true;
            }
            Unit Flown(string type, AircraftSpec aircraft, LoadoutSpec flown)
            {
                var unit = new Unit { SideId = battle.SideId, Kind = Kind.Aircraft, Virtual = true, Capacity = 1, Value = Scoring.AircraftValue(aircraft), Carrier = battle, AircraftIni = type,
                                      Helicopter = aircraft.Helicopter, Loadout = flown };
                foreach (var weapon in flown.Weapons)
                    unit.Load(weapon.Key, weapon.Value, weapon.Value);
                return Crewed(unit);
            }
            if (ship.IsCarrier && enemyShips && !continued)
                return FirstWave(ship, battle, plan, catalog, group, enemyAir, enemySubs, enemyLand, arrival, CanArm, Arm, Flown);
            foreach (var (type, count) in group.Where(g => g.Count > 0))
            {
                AircraftSpec aircraft = catalog.Aircraft(type);
                // ((0.26, auto-resolve 10c) Facing a bomber raid, a type with an intercept loadout flies it (AirWingLoadout's `bombers`).)
                bool bombers = enemyAir && arrival != null && aircraft.Loadouts.Any(l => AirRoles.Intercept(l.Name)) && arrival.Raided(battle);
                LoadoutSpec loadout = AirWingLoadout(aircraft, enemyAir, enemyShips, enemySubs, enemyLand, catalog, bombers);
                if (loadout == null)
                    continue;
                // Multirole aircraft striking while enemy aircraft are about: MultiroleCover of them fly cover instead.
                LoadoutSpec cover = enemyAir && AirRoles.Of(loadout.Name) != AirRole.AirSuperiority ? AirWingLoadout(aircraft, true, false, false, catalog: catalog, bombers: bombers) : null;
                if (cover != null && !Multirole(aircraft))
                    cover = null;
                // ((0.26, auto-resolve step 6, the doctrines: "CapReserve/FighterReserve (fighters kept back)") Its navy's FighterReserve of a
                // fighter type stay aboard (Alert 30: never in the exchange's half-hour bands), and with enemy aircraft about its CapReserve of
                // a multirole type fly cover, never strike (the deck's CAP and interceptors), as many as are aloft at most.)
                Doctrine doctrine = ship.Doctrine ?? Doctrine.Generic;
                int flying = aircraft.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase)) ? Math.Max(0, count - doctrine.FighterReserve) : count;
                if (flying <= 0)
                    continue;
                int aloft = Math.Max(1, (int)Math.Ceiling(flying * AirWingShare)), covering = cover == null ? 0 : Math.Min(aloft, Math.Max((int)Math.Round(aloft * MultiroleCover), doctrine.CapReserve));
                for (int i = 0; i < aloft; i++)
                {
                    LoadoutSpec flown = i < covering ? cover : loadout;
                    if (Arm(flown))
                        wing.Add(Flown(type, aircraft, flown));
                }
            }
            return wing;
        }

        // A share of a carrier's multirole aircraft (Fighter with Bomber or Attack) kept on cover when enemy aircraft are
        // about, the rest striking.
        public const double MultiroleCover = 1.0 / 3;

        private static bool Multirole(AircraftSpec aircraft) =>
            aircraft.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase))
            && aircraft.Roles.Any(r => r.Equals("Bomber", StringComparison.OrdinalIgnoreCase) || r.Equals("Attack", StringComparison.OrdinalIgnoreCase));

        // The loadout an air wing's aircraft flies against this enemy: a pure fighter's (Fighter, neither Bomber nor
        // Attack: an F-14) air-to-air one against aircraft; else an anti-ship one against ships (else a strike one: a
        // multirole F/A-18, F-4 or Harrier strikes), a strike one against targets ashore only (Harpoons hit nothing
        // there); an ASW one against submarines; air-to-air cover against aircraft; none that has no use here.
        // (0.26, auto-resolve step 3, D2: Ka-27s flew a FAB-250 strike at our frigate while our submarine was about:
        // helicopters hunt submarines first and never bomb warships; helicopters with anti-ship missiles may still fire them) A
        // helicopter (AircraftSpec.Helicopter) flies its ASW loadout first when enemy submarines are there; against ships only an anti-ship
        // or strike loadout that carries an anti-ship missile (a Lynx's Sea Skua, told by `catalog`), never bombs; the exchange holds its
        // bombs off warships too (May). Without `catalog` the loadout against ships is picked as before (the battle AI's reach of a ship's
        // aircraft, BattleAI/BattlePictures, which is about played battles).
        // ((0.26, auto-resolve 10c: a carrier wing's fighters facing a bomber raid take their side's long-range intercept
        // loadout where one exists) `bombers`: its side faces an air raid (Arrival.Raided): its air-to-air loadout, a pure fighter's or a
        // multirole one's cover, is its intercept one (AirRoles.Intercept: the game's "AirToAirIntercept", an F-14A's 4 AIM-54A instead of the
        // "AirToAirLongRange" one's single Phoenix, an F-4J's 6 Sparrows), armed, where the type has one; else as before.)
        public static LoadoutSpec AirWingLoadout(AircraftSpec aircraft, bool enemyAir, bool enemyShips, bool enemySubs, bool enemyLand = false, IUnitCatalog catalog = null,
                                                 bool bombers = false)
        {
            bool fighter = !Multirole(aircraft) && aircraft.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase));
            List<LoadoutSpec> armed = aircraft.Loadouts.Where(l => l.Weapons.Values.Sum() > 0).ToList();
            LoadoutSpec intercept = bombers ? armed.FirstOrDefault(l => AirRoles.Intercept(l.Name) && (catalog == null || AirRoles.Armed(l, AirRole.AirSuperiority, catalog))) : null;
            LoadoutSpec For(params AirRole[] roles) =>
                roles.Select(r => r == AirRole.AirSuperiority && intercept != null ? intercept : armed.FirstOrDefault(l => AirRoles.Of(l.Name) == r)).FirstOrDefault(l => l != null);
            bool ShipMissile(string ammo)
            {
                WeaponSpec w;
                try
                {
                    w = catalog.Weapon(ammo);
                }
                catch (Exception)
                {
                    return false;
                }
                return w != null && w.Missile && w.Asuw && w.PrimaryAsuw;
            }
            if (enemyAir && fighter && For(AirRole.AirSuperiority) is LoadoutSpec aaw)
                return aaw;
            if (aircraft.Helicopter && enemySubs && For(AirRole.Asw) is LoadoutSpec hunt)
                return hunt;
            if (enemyShips && aircraft.Helicopter && catalog != null)
            {
                LoadoutSpec missiles = new[] { AirRole.AntiShip, AirRole.Strike }
                    .Select(r => armed.FirstOrDefault(l => AirRoles.Of(l.Name) == r && l.Weapons.Any(w => w.Value > 0 && ShipMissile(w.Key))))
                    .FirstOrDefault(l => l != null);
                if (missiles != null)
                    return missiles;
            }
            else if (enemyShips && For(AirRole.AntiShip, AirRole.Strike) is LoadoutSpec asuw)
                return asuw;
            if (enemyLand && For(AirRole.Strike) is LoadoutSpec strike)
                return strike;
            if (enemySubs && For(AirRole.Asw) is LoadoutSpec asw)
                return asw;
            if (enemyAir && For(AirRole.AirSuperiority) is LoadoutSpec cover)
                return cover;
            return null;
        }

        // An aircraft that is a threat in the air: it has an armed air-to-air, anti-ship or strike loadout (not a
        // helicopter with torpedoes and depth charges only).
        private static bool Threat(AircraftSpec aircraft) =>
            aircraft.Loadouts.Any(l => l.Weapons.Values.Sum() > 0 && AirRoles.Of(l.Name) is AirRole role
                                       && (role == AirRole.AirSuperiority || role == AirRole.AntiShip || role == AirRole.Strike));
    }
}
