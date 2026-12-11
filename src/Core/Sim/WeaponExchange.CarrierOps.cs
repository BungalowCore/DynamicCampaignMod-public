using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve 10c) Air operations
    // round the exchange's bands:
    // 1. ASW aircraft find, fly over, drop (not attacking at 40 nm, where it could neither have detected the sub
    //    nor dropped the torpedo). An ASW aircraft attacks a submarine only at its datum (Unit.Datum), once over it: the submarine it
    //    holds with its own sensors this band (its sonobuoys, its dipping sonar, its MAD: one of the hunters in reach that found or hold it,
    //    Sight.Localized; it is over it), else one its side knew where it was as the band began (held, or its launch the band before), flown to
    //    before the band's detection step at its transit speed (FlyToDatums, TransitKnots: its cruise, a helicopter's HelicopterKnots at most)
    //    from where it is (its group's screen; over another datum, from there); what doesn't fit the half hour is flown in the next band
    //    (DatumNm). It searches only where it is, with its own reach (Unit.HuntNm: a dipping sonar's range from the game
    //    data, a buoy pattern's BuoyPatternNm); with no datum, on a barrier flown out along the threat axis against a
    //    side with submarines (Geometry.Patrol), along the leg it flew each band. Over it, it drops from on top whatever the band's range (HuntSub), and its distance from
    //    anything is the submarine's (Geometry.AirNm: the plot and the SAMs alike). A datum lost (sunk, unknown a band) is given up.
    // 2. Carrier flights rearm and strike again. A carrier's aircraft (a wing's,
    //    Unit.Virtual with its Carrier, a ship of the Carrier or CVS role: not a frigate's helicopter, IsCarrier) that went home after it released (a strike, or an ASW attack: Leave) flies home at cruise from its
    //    release point (its carrier's distance from its target less its release), turns round on her deck (the game data's ReadyUpTime to arm
    //    its loadout: an A-6E's Strike 15 min, AntiShip 30, an A-7E's 15, an S-3A's ASW 30, an SH-3H's 15-30; ReadyUp
    //    only, not its CoolDownTime as well, which kept every wave but the helicopters' and A-7Es' out of the battle) and flies out again as far: back in the band that time ends in (Unit.ReturnsAt; Rearm). Then (Returns) it is armed again from her
    //    magazine (what it fired and the sonobuoys it laid, CarrierWings.Cost against what her flights left of it, DeckLeft; a carrier whose
    //    magazine isn't tracked, as its first arming, unchecked) and in the fight from that band, its fuel full again (bingo counted anew), only
    //    while she is afloat and in the fight and there is still something for its loadout (an enemy ship or unit ashore it can hit, an enemy
    //    submarine); else it stays aboard. Lost aircraft never return; a battle over before it is due ends without it. Both sides alike.
    // 3. A carrier group holds at range (it can stay far at bay and not get closer, the player's choice). A
    //    row of ships with a carrier with aircraft (CanHold: a carrier, Unit.IsCarrier, afloat, with an aircraft of her wing in the battle not
    //    lost, aloft or back aboard; not a landing's group nor one with an amphibious ship, Unit.NoHold) holds its launch distance: its groups
    //    don't close (Geometry.Close moves the others, the band's range then between the closing groups, or between them and
    //    the holders). When a whole side holds, the other closes at most its speed x RoundHours a band (the slowest ship
    //    of each group): the band is fought, keyed (ExchangeLog.KeyOf) and framed (BandFrame.Nm) at the real distance it got to, its surface
    //    weapons only where they reach; ((A) its bands done short of the schedule's last range, it fights on while contested, up to
    //    MaxBands: WeaponExchange.BreakOff.cs), and ends sooner as ever (a side gone, broken off). Her aircraft home for good don't end her hold (she stays at bay); her wing all lost does: her group closes again. The player's rows by his order (ViewerOrders.HoldAtRange, default hold), the AI's always; without a viewer (Resolve) the
    //    default. The viewer's frames say which rows can hold and whether they do (BandFrame.Holds).
    internal static partial class WeaponExchange
    {
        // A helicopter's transit speed (kn): the game gives helicopters no SpeedAndRange, so their CruiseKnots is the reader's default (Mach
        // 0.8, 458 kn); an SH-3H's MaxSpeedAtSeaLevel is 120 kn (game 0.9.3, before 144), a Ka-27's about 145: cruise about 120.
        public const double HelicopterKnots = 120;

        // What a carrier's magazine has left once her flights are armed (AirWing), drawn on by a flight armed again (Returns).
        internal sealed class DeckLeft
        {
            public DeckMagazine Deck;
            public double Points;
            public Dictionary<string, int> Stores;
        }

        private static Dictionary<string, int> Sum(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b)
        {
            var sum = new Dictionary<string, int>(a.ToDictionary(e => e.Key, e => e.Value));
            foreach (var e in b)
                sum[e.Key] = (sum.TryGetValue(e.Key, out int n) ? n : 0) + e.Value;
            return sum;
        }

        // An aircraft's type (null: none read).
        private static AircraftSpec TypeOf(Unit aircraft, IUnitCatalog catalog)
        {
            string ini = aircraft.Virtual ? aircraft.AircraftIni : aircraft.Battle?.UnitIni;
            return string.IsNullOrEmpty(ini) ? null : catalog.Aircraft(ini);
        }

        // (1) An aircraft's transit speed: its cruise, a helicopter's HelicopterKnots at most.
        public static double TransitKnots(Unit aircraft, IUnitCatalog catalog)
        {
            AircraftSpec type = TypeOf(aircraft, catalog) ?? new AircraftSpec();
            double knots = Math.Max(1, type.CruiseKnots);
            return aircraft.Helicopter || type.Helicopter ? Math.Min(knots, HelicopterKnots) : knots;
        }

        // (1) An ASW aircraft's datum this band (see the class comment): `held` the enemy submarines its side holds, `own` those it holds with
        // its own sensors (it is over the first of them, and may drop on any: CanDrop), `knots` its transit speed.
        // (1: it searches where it is, with its real sensor reach, and must fly there before localizing what lies
        // beyond) Each ASW aircraft's flight this band, before the detection step (so that it searches where it got to): to its datum, kept
        // while its side still knows where the boat is (held last band, or its launch the band before gave it away: DatumKnown), else to the
        // nearest such boat (from where it is: its group's screen, or the datum it was over), at its transit speed, what doesn't fit the half
        // hour flown in the next band; with none, it searches round its group's screen (Geometry.AirNm). A datum unknown for DatumStaleBands
        // bands is given up. (`held(sideIsPlayer, unit)`: what its side held as the band began: last band's contacts.)
        private static void FlyToDatums(List<Unit> all, int round, string player, Func<bool, Unit, bool> held, Geometry geo, IUnitCatalog catalog, Func<string, WeaponSpec> spec)
        {
            foreach (Unit aircraft in In(all, round).Where(u => u.Kind == Kind.Aircraft && !u.Leaving && (u.Hunter || Has(u, spec, w => w.AswWeapon))).ToList())
            {
                bool ours = aircraft.SideId == player;
                List<Unit> known = In(all, round).Where(s => s.Kind == Kind.Submarine && (s.SideId == player) != ours && !s.Down
                                                             && (held(ours, s) || s.FiredBand == round - 1)).ToList();
                foreach (Unit s in known)
                    if (s == aircraft.Datum)
                        aircraft.DatumBand = round;
                if (aircraft.Datum != null && (aircraft.Datum.Down || aircraft.Datum.Broke || round - aircraft.DatumBand > DatumStaleBands))
                {
                    aircraft.Datum = null;
                    aircraft.DatumNm = 0;
                }
                double knots = TransitKnots(aircraft, catalog);
                if (aircraft.Datum != null)
                {
                    aircraft.DatumNm = TransitLeftNm(aircraft.DatumNm, knots);
                    continue;
                }
                Unit nearest = known.OrderBy(s => geo.Nm(aircraft, s)).ThenBy(s => s.LogId).FirstOrDefault();
                if (nearest == null)
                {
                    // ((A barrier patrol ahead along the threat axis) No datum: on along its barrier, laying its buoys
                    // or dipping there (Geometry.Patrol), its radius from its type and loadout (StrikeRadiusNm).)
                    // (Only against a side with submarines in the battle: in a surface fight its ASW helicopter stays over its ships.)
                    if (!In(all, round).Any(s => s.Kind == Kind.Submarine && (s.SideId == player) != ours && !s.Down))
                    {
                        aircraft.HasStation = false;
                        continue;
                    }
                    AircraftSpec type = TypeOf(aircraft, catalog);
                    double radius = type == null ? double.PositiveInfinity : StrikeRadiusNm(type, aircraft.Loadout);
                    // ((Buoy credit) A dipping helicopter alternates dips (DipMinutes each) and hops of
                    // twice its sonar's reach: it gets that far along in the half hour, and has searched all of it. A buoy-laying aircraft lays
                    // a pattern (BuoyPattern buoys) every BuoyLegNm of its leg while it has buoys: what they cover is searched (LegCover).)
                    double step = knots * AutoResolve.RoundHours;
                    Func<double, double> cover = leg => leg;
                    if (aircraft.Dipping)
                        step = DipLegNm(aircraft.HuntNm, knots);
                    else if (aircraft.BuoySearch)
                        cover = leg => LegCover(aircraft, leg, round, spec);
                    geo.Patrol(aircraft, step, radius, u => held(ours, u), cover);
                    continue;
                }
                double nm = geo.Nm(aircraft, nearest);
                aircraft.Datum = nearest;
                aircraft.DatumBand = round;
                aircraft.DatumNm = TransitLeftNm(nm, knots);
            }
        }

        // (1, buoy credit) A sonobuoy pattern (BuoyPattern buoys, BuoyPatternNm round its middle) searches this much of
        // a barrier leg; a dipping helicopter's dip lasts DipMinutes (the game data gives no dipping time: a proposal, hover, lower, listen,
        // raise).
        public const double BuoyLegNm = 2 * BuoyPatternNm, DipMinutes = 10;

        // A dipping helicopter's progress along its barrier in a half hour: hops of twice its sonar's reach `reachNm` at `knots`, a dip after
        // each (an SH-3H, 10.8 nm, 120 kn: 21.6 nm hops of 10.8 min and 10 min dips, 31 nm a band; a Ka-27, 3.2 nm: 14.7 nm a band).
        public static double DipLegNm(double reachNm, double knots)
        {
            double hop = 2 * Math.Max(0.1, reachNm);
            return AutoResolve.RoundHours / (DipMinutes / 60 + hop / Math.Max(1, knots)) * hop;
        }

        // How much of a barrier leg of `leg` nm a buoy-laying aircraft searches this band: a pattern each BuoyLegNm (the last part one too),
        // BuoyPattern buoys each off its magazine (the biggest stock first, as LayBuoys) while it has them; laid, its band's search is down
        // (BuoyBand: Sight.LayBuoys lays none more). None aboard: none searched. A leg of 0 (on station): left to LayBuoys' one pattern.
        internal static double LegCover(Unit aircraft, double leg, int round, Func<string, WeaponSpec> spec)
        {
            if (leg <= 1e-9)
                return 0;
            List<string> buoys = aircraft.Magazine.Where(m => m.Value > 0 && spec(m.Key)?.Category == AmmoCategory.Sonobuoy)
                .OrderByDescending(m => m.Value).ThenBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Key).ToList();
            int aboard = buoys.Sum(k => aircraft.Magazine[k]);
            if (aboard <= 0)
                return 0;
            int needed = (int)Math.Ceiling(leg / BuoyLegNm - 1e-9);
            int patterns = Math.Min(needed, (int)Math.Ceiling(aboard / (double)BuoyPattern));
            int left = Math.Min(aboard, patterns * BuoyPattern);
            foreach (string key in buoys)
            {
                int take = Math.Min(left, aircraft.Magazine[key]);
                aircraft.Magazine[key] -= take;
                left -= take;
                if (left <= 0)
                    break;
            }
            aircraft.BuoyBand = round;
            return Math.Min(leg, patterns * BuoyLegNm);
        }

        // (1) How many bands an aircraft keeps to a datum its side no longer knows (searching where the boat was) before giving it up.
        public const int DatumStaleBands = 1;

        // (1) In the band's fire, an ASW aircraft holding a submarine with its own sensors (`own`, Sight.Localized: within its search reach of
        // where it is) and not over a datum yet is over the first of them.
        private static void AdoptDatum(Unit aircraft, IReadOnlyList<Unit> own, int round)
        {
            Unit first = own.FirstOrDefault(s => !s.Down);
            if (first != null && (aircraft.Datum == null || aircraft.DatumNm > 1e-9 || aircraft.Datum.Down))
            {
                aircraft.Datum = first;
                aircraft.DatumBand = round;
                aircraft.DatumNm = 0;
            }
        }

        // (1) How far short of a datum `nm` off an aircraft at `knots` still is after a band's flight (0: there in the half hour).
        public static double TransitLeftNm(double nm, double knots) => Math.Max(0, nm - Math.Max(1, knots) * AutoResolve.RoundHours);

        // (1) Whether an ASW aircraft may drop on a submarine this band: over it (its datum, DatumNm 0), or holding it with its own sensors
        // (`own`: in its search area, a few minutes' flight; it drops from on top all the same).
        private static bool CanDrop(Unit aircraft, Unit sub, IReadOnlyList<Unit> own) =>
            aircraft.Datum == sub && aircraft.DatumNm <= 1e-9 || own.Contains(sub);

        // (2) A carrier's aircraft in the exchange: its carrier's unit (null: her ship isn't in it, a linked carrier far off).
        private static Unit CarrierOf(Unit aircraft, List<Unit> all) =>
            aircraft.Carrier == null ? null : all.FirstOrDefault(u => !u.Virtual && u.Battle == aircraft.Carrier);

        // (2) A carrier (the game's Carrier or CVS role: a Kitty Hawk, a Kiev, a Moskva), not a destroyer or a frigate flying its helicopter: the
        // "carrier flights" here.
        private static bool IsCarrier(BattleUnit ship, IUnitCatalog catalog)
        {
            if (ship == null)
                return false;
            try
            {
                ShipSpec spec = catalog.Ship(ship.UnitIni);
                return spec.HasRole("Carrier") || spec.HasRole("CVS");
            }
            catch (Exception)
            {
                return false;
            }
        }

        // (2) What it fired since it was last armed.
        private static IEnumerable<string> FiredThisSortie(Unit aircraft) =>
            aircraft.Fired.Where(f => f.Value > (aircraft.FiredBefore.TryGetValue(f.Key, out int n) ? n : 0)).Select(f => f.Key);

        // (2) The carriers' aircraft that went home after they released: the band each is back (see the class comment). ((0.26, auto-resolve 10d
        // C; the Midway's F-4Js "gone home" never came back) A fighter or a striker of her waves too (an air-to-air or a strike weapon in its
        // load) though it fired nothing, and one home at bingo (Decide, the band after: from LeftBand); once each time home (Unit.Recovered).)
        private static void Rearm(List<Unit> all, int round, IUnitCatalog catalog, Func<string, WeaponSpec> spec, Geometry geo, Arrival arrival)
        {
            foreach (Unit aircraft in all.Where(u => u.Kind == Kind.Aircraft && u.Virtual && u.Carrier != null && u.Left && !u.Down && !u.Recovered && !u.OnDeck
                                                     && u.LeftBand >= 0 && u.LeftBand <= round && u.ReturnsAt < 0).ToList())
            {
                aircraft.Recovered = true;
                List<string> fired = FiredThisSortie(aircraft).ToList();
                bool released = aircraft.Struck || fired.Any(k => spec(k)?.AswWeapon == true);
                bool wave = aircraft.Loaded.Any(w => w.Value > 0 && spec(w.Key) is WeaponSpec s && (Aam(s) || Strike(s)));
                Unit carrier = CarrierOf(aircraft, all);
                if (!released && !wave || carrier != null && (carrier.Down || carrier.Broke || carrier.Leaving) || !IsCarrier(aircraft.Carrier, catalog))
                    continue;
                AircraftSpec type = TypeOf(aircraft, catalog);
                if (type == null)
                    continue;
                double release = fired.Select(k => spec(k)).Where(w => w != null && Strike(w)).Select(ReleaseNm).DefaultIfEmpty(0).Max();
                double leg = Math.Max(0, CarrierNm(aircraft, carrier, all, geo, arrival) - release);
                LoadoutSpec loadout = aircraft.Loadout ?? new LoadoutSpec();
                aircraft.ReturnsAt = ReturnBand(aircraft.LeftBand, leg, TransitKnots(aircraft, catalog), loadout.ReadyUpMinutes);
            }
        }

        // ((10d C) The bands a fresh aircraft's flight out of `legNm` at `knots` takes: none within the half hour.)
        public static int OutBands(double legNm, double knots) => (int)Math.Floor(legNm / Math.Max(1, knots) / AutoResolve.RoundHours + 1e-9);

        // (2) The band a carrier's aircraft that went home after band `round` is back in: home `legNm` at `knots`, `turnaroundMinutes` on her
        // deck, out again as far; it comes in the band that time ends in.
        public static int ReturnBand(int round, double legNm, double knots, double turnaroundMinutes)
        {
            double hours = 2 * legNm / Math.Max(1, knots) + turnaroundMinutes / 60;
            return round + 1 + (int)Math.Floor(hours / AutoResolve.RoundHours + 1e-9);
        }

        // (2) How far its carrier was from what it last attacked: her ship's distance from it (Geometry.Nm); a linked carrier's far off, from
        // where each started (Arrival.From); else the band's range.
        private static double CarrierNm(Unit aircraft, Unit carrier, List<Unit> all, Geometry geo, Arrival arrival)
        {
            Unit target = aircraft.LastTarget;
            if (target != null && carrier != null && target.Kind != Kind.Aircraft)
                return geo.Nm(carrier, target);
            if (target != null && arrival?.From(aircraft) is GeoPoint from && arrival.From(target) is GeoPoint at)
                return GeoPoint.DistanceNm(from, at);
            return geo.Range;
        }

        // (2) The carriers' aircraft due back in band `round` (see the class comment): armed again and in the fight, or aboard for good.
        // ((0.26, auto-resolve 10d C) Armed again, an ASW aircraft with a submarine about, or a striker with no enemy ship about (a shore's
        // defences), is in the fight at once as before; a striker with an enemy ship about, or a fighter (one with air-to-air missiles, with
        // enemy aircraft or ships about), waits rearmed on her deck (Unit.OnDeck) for her next wave or her CAP (Waves).)
        private static void Returns(List<Unit> all, int round, IUnitCatalog catalog, Func<string, WeaponSpec> spec, Dictionary<BattleUnit, DeckLeft> decks, Recorder log,
                                    Geometry geo)
        {
            foreach (Unit aircraft in all.Where(u => u.Kind == Kind.Aircraft && u.ReturnsAt >= 0 && u.ReturnsAt <= round && !u.Down).ToList())
            {
                aircraft.ReturnsAt = -1;
                Unit carrier = CarrierOf(aircraft, all);
                if (carrier != null && (carrier.Down || carrier.Broke || carrier.Leaving))
                    continue;
                // ((C: air pursuit) And the enemy's ships broken off within its strike radius of her: a wave goes after them too.)
                List<Unit> about = Alive(all).Where(u => u.SideId != aircraft.SideId)
                    .Concat(Pursued(all).Where(u => u.SideId != aircraft.SideId && InStrikeRadius(aircraft, u, all, geo, catalog))).ToList();
                bool strikes = aircraft.Loaded.Any(w => w.Value > 0 && spec(w.Key) is WeaponSpec s && Strike(s) && about.Any(t => t.Surface && May(aircraft, s, t)));
                bool hunts = aircraft.Loaded.Any(w => w.Value > 0 && spec(w.Key)?.AswWeapon == true) && about.Any(t => t.Kind == Kind.Submarine);
                bool ships = about.Any(t => t.Kind == Kind.Ship);
                bool covers = !strikes && !hunts && aircraft.Loaded.Any(w => w.Value > 0 && spec(w.Key) is WeaponSpec s && Aam(s))
                              && (ships || about.Any(t => t.Kind == Kind.Aircraft));
                if (!strikes && !hunts && !covers)
                    continue;
                // (Armed from her magazine: what it lacks of its load, the sonobuoys it laid among it.)
                if (decks.TryGetValue(aircraft.Carrier, out DeckLeft deck))
                {
                    WingDraw cost = CarrierWings.Cost(catalog, Lacking(aircraft));
                    if (!CarrierWings.CanArm(deck.Deck, deck.Points, deck.Stores, cost))
                        continue;
                    deck.Points -= cost.Points;
                    foreach (var store in cost.Stores)
                        deck.Stores[store.Key] = (deck.Stores.TryGetValue(store.Key, out int n) ? n : 0) - store.Value;
                }
                aircraft.FiredBefore.Clear();
                foreach (var f in aircraft.Fired)
                    aircraft.FiredBefore[f.Key] = f.Value;
                foreach (var w in aircraft.Loaded)
                    aircraft.Magazine[w.Key] = w.Value;
                if (strikes && ships || covers)
                    aircraft.OnDeck = true;
                else
                    Relaunch(aircraft, round, catalog, log);
            }
        }

        // (2) What an aircraft lacks of its load: what it fired, the sonobuoys it laid among it.
        private static Dictionary<string, int> Lacking(Unit aircraft) =>
            aircraft.Loaded.Where(w => w.Value > (aircraft.Magazine.TryGetValue(w.Key, out int n) ? n : 0))
                .ToDictionary(w => w.Key, w => w.Value - (aircraft.Magazine.TryGetValue(w.Key, out int n) ? n : 0));

        // (10d C) Whether her magazine's remainder (`decks`) can arm what an aircraft lacks: an untracked deck always.
        private static bool CanRearm(Unit aircraft, IUnitCatalog catalog, Dictionary<BattleUnit, DeckLeft> decks) =>
            decks == null || !decks.TryGetValue(aircraft.Carrier, out DeckLeft deck)
            || CarrierWings.CanArm(deck.Deck, deck.Points, deck.Stores, CarrierWings.Cost(catalog, Lacking(aircraft)));

        // (2) A flight off her deck again (Returns): in the fight anew, no datum, (its barrier started again
        // from its group's screen, not at the far station it left); ((10d C) no longer on her deck, to be turned round again when home).
        internal static void NewSortie(Unit aircraft)
        {
            aircraft.Struck = aircraft.Left = aircraft.Leaving = false;
            aircraft.OnDeck = aircraft.Recovered = false;
            aircraft.Datum = null;
            aircraft.DatumNm = 0;
            aircraft.DatumBand = -9;
            aircraft.PatrolNm = aircraft.CoveredNm = 0;
            aircraft.HasStation = false;
            aircraft.StationX = aircraft.StationY = aircraft.LegX = aircraft.LegY = aircraft.CoverX = aircraft.CoverY = 0;
        }

        // (2, 10d C) An aircraft armed again off her deck in the fight from band `round` (its bingo from it), logged Returned.
        private static void Relaunch(Unit aircraft, int round, IUnitCatalog catalog, Recorder log)
        {
            NewSortie(aircraft);
            aircraft.LastTarget = null;
            aircraft.LeftBand = -9;
            aircraft.Sorties++;
            aircraft.JoinsAt = round;
            aircraft.BingoRound = round + BingoBands(aircraft, catalog) - 1;
            log.Log.Event(log.Band, LogEventKind.Returned, aircraft.LogId);
        }

        // (10d C) A fighter's loadout: an air-to-air one (a CAP's, an escort's).
        private static bool FighterLoad(Unit aircraft) => aircraft.Loadout != null && AirRoles.Of(aircraft.Loadout.Name) == AirRole.AirSuperiority;

        // (10d C) A carrier's aircraft of a type in a loadout, made for a wave (not in the exchange until Fight adds it).
        private static Unit WingUnit(Unit carrier, string type, AircraftSpec aircraft, LoadoutSpec loadout)
        {
            var unit = new Unit { SideId = carrier.SideId, Kind = Kind.Aircraft, Virtual = true, Capacity = 1, Value = Scoring.AircraftValue(aircraft), Carrier = carrier.Battle,
                                  AircraftIni = type, Helicopter = aircraft.Helicopter, Loadout = loadout };
            foreach (var weapon in loadout.Weapons)
                unit.Load(weapon.Key, weapon.Value, weapon.Value);
            return Crewed(unit);
        }

        // ((0.26, auto-resolve 10d C: next waves: aircraft back aboard rearm and go
        // together when StrikeReadyShare of returned + fresh strike aircraft are ready, against an enemy still fighting, while her magazine and
        // targets last) Each carrier's deck as band `round` begins, her afloat and in the fight, both sides alike:
        // - her CAP: with enemy aircraft about (or an enemy carrier), fighters rearmed on her deck go up while fewer than her doctrine's
        //   CapReserve of hers are aloft;
        // - her next wave at the enemy's ships her side sees, in the fight or broken off (the air pursuit): her strike aircraft rearmed on her
        //   deck and (`fresh`: the decks fly, not the rest of a battle played in part) those of her wing that haven't flown (CameIn less those
        //   of hers in it, less FighterReserve of a fighter type; WaveLoadout's loadout against ships, armed from what her magazine has left,
        //   not in weather that grounds the type), each only with a ship for its load within its strike radius of her (StrikeRadiusNm; a
        //   bomb-only one only one whose SAMs are out: WingMay). They go together, all of them, once none of her strike aircraft aloft is still
        //   to strike (her last wave done) and they are StrikeReadyShare of hers ready and rearming (Rearm); with EscortRatio escorts a
        //   striker against enemy aircraft (her fighters on her deck, then fresh ones). In the fight from this band, their bingo from it.
        // `launch` false: nothing goes, only whether a wave would go at a ship broken off (`pursuitOnly`, AirPursuit's end of the battle). The
        // fresh aircraft launched are returned to be set up and logged (Fight); those rearmed are logged Returned.
        private static List<Unit> Waves(List<Unit> all, int round, string player, Sight sight, IUnitCatalog catalog, Func<string, WeaponSpec> spec, Geometry geo,
                                        Dictionary<BattleUnit, DeckLeft> decks, Conditions weather, Recorder log, bool fresh, bool launch = true, bool pursuitOnly = false)
        {
            var wave = new List<Unit>();
            foreach (Unit carrier in all.Where(u => u.Kind == Kind.Ship && !u.Virtual && u.IsCarrier && !u.Down && !u.Broke && !u.Leaving && u.Battle != null).ToList())
            {
                bool ours = carrier.SideId == player;
                Doctrine doctrine = carrier.Doctrine ?? Doctrine.Generic;
                List<Unit> mine = all.Where(a => a.Kind == Kind.Aircraft && a.Virtual && a.Carrier == carrier.Battle && !a.Down).ToList();
                bool enemyAir = Alive(all).Any(u => u.SideId != carrier.SideId && (u.Kind == Kind.Aircraft || u.IsCarrier));
                if (launch && !pursuitOnly && enemyAir)
                {
                    int up = mine.Count(a => !a.Left && Fighter(a, spec));
                    foreach (Unit fighter in mine.Where(a => a.OnDeck && FighterLoad(a)).Take(Math.Max(0, doctrine.CapReserve - up)).ToList())
                        Relaunch(fighter, round, catalog, log);
                }
                List<Unit> targets = (pursuitOnly ? new List<Unit>() : In(all, round).Where(t => t.SideId != carrier.SideId && t.Kind == Kind.Ship && sight.Sees(ours, t)).ToList())
                    .Concat(Pursued(all).Where(t => t.SideId != carrier.SideId && sight.Sees(ours, t))).ToList();
                if (targets.Count == 0)
                    continue;
                bool Goes(Unit striker, Unit t) =>
                    striker.Magazine.Any(w => w.Value > 0 && spec(w.Key) is WeaponSpec s && Strike(s) && MayAt(striker, s, t, all, geo))
                    && WingMay(striker, t, striker.Magazine.Where(w => w.Value > 0).Select(w => w.Key), all, geo, spec)
                    && TypeOf(striker, catalog) is AircraftSpec type && geo.Nm(carrier, t) <= StrikeRadiusNm(type, striker.Loadout ?? new LoadoutSpec()) + 1e-9;
                List<Unit> ready = mine.Where(a => a.OnDeck && ShipStrike(a.Loadout, spec) && targets.Any(t => Goes(a, t))).ToList();
                // (Her wing's aircraft that haven't flown, by type: how many her magazine arms now.)
                var unflown = new List<(string Type, AircraftSpec Aircraft, LoadoutSpec Loadout, int Count, int Out)>();
                DeckLeft deck = null;
                ShipSpec shipSpec = carrier.Battle.Hull != null ? Try(() => catalog.Ship(carrier.Battle.UnitIni)) : null;
                if (fresh && shipSpec != null && CarrierWings.Tracked(shipSpec, carrier.Battle.Hull) && decks.TryGetValue(carrier.Battle, out deck))
                    foreach (var (type, count) in CarrierWings.CameIn(shipSpec, carrier.Battle.Hull, carrier.Battle.ParkedReady).Where(g => g.Count > 0))
                    {
                        AircraftSpec aircraft = catalog.Aircraft(type);
                        bool fighterRole = aircraft.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase));
                        int left = count - all.Count(a => a.Virtual && a.Carrier == carrier.Battle && a.AircraftIni == type) - (fighterRole ? doctrine.FighterReserve : 0);
                        LoadoutSpec usual = left > 0 && !aircraft.Helicopter ? AirWingLoadout(aircraft, false, true, false, false, catalog) : null;
                        if (usual == null || !ShipStrike(usual, spec))
                            continue;
                        DeckLeft d = deck;
                        LoadoutSpec loadout = WaveLoadout(aircraft, usual, spec, l => CarrierWings.CanArm(d.Deck, d.Points, d.Stores, CarrierWings.Cost(catalog, l.Weapons)));
                        // (Grounded by the weather (by its type alone): none of it goes, nothing drawn from her
                        // magazine for it.)
                        bool grounded = weather.Grounded(new Unit { Kind = Kind.Aircraft, Virtual = true, Helicopter = aircraft.Helicopter });
                        Unit probe = WingUnit(carrier, type, aircraft, loadout);
                        int armable = targets.Any(t => Goes(probe, t)) ? ArmWave(deck, CarrierWings.Cost(catalog, loadout.Weapons), left, grounded, false) : 0;
                        // (Its flight out: to its release point off the nearest ship for its load, at its transit speed; it
                        // joins in the band that ends in, as a flight back from rearming does (ReturnBand).)
                        double leg = armable > 0 ? Math.Max(0, targets.Where(t => Goes(probe, t)).Min(t => geo.Nm(carrier, t)) - ShipRelease(loadout, spec)) : 0;
                        if (armable > 0)
                            unflown.Add((type, aircraft, loadout, armable, OutBands(leg, TransitKnots(probe, catalog))));
                    }
                int going = ready.Count + unflown.Sum(u => u.Count);
                if (!launch)
                {
                    if (going > 0)
                        return new List<Unit> { carrier };
                    continue;
                }
                int rearming = mine.Count(a => a.ReturnsAt >= 0 && ShipStrike(a.Loadout, spec));
                bool lastDone = !mine.Any(a => !a.Left && Striker(a, spec) && ShipStrike(a.Loadout, spec));
                if (going == 0 || !lastDone || going < doctrine.StrikeReadyShare * (going + rearming) - 1e-9)
                    continue;
                foreach (Unit striker in ready)
                    Relaunch(striker, round, catalog, log);
                int strikers = ready.Count, outBands = 0;
                foreach (var (type, aircraft, loadout, count, flight) in unflown)
                {
                    int armed = ArmWave(deck, CarrierWings.Cost(catalog, loadout.Weapons), count, false, true);
                    if (armed > 0)
                        outBands = Math.Max(outBands, flight);
                    for (int i = 0; i < armed; i++)
                    {
                        Unit unit = WingUnit(carrier, type, aircraft, loadout);
                        JoinsBand(unit, round + flight, catalog);
                        wave.Add(unit);
                    }
                    strikers += armed;
                }
                // (Its escorts against enemy aircraft: her fighters rearmed on her deck, then fresh ones.)
                int escorts = enemyAir ? (int)Math.Ceiling(doctrine.EscortRatio * strikers - 1e-9) : 0;
                foreach (Unit fighter in mine.Where(a => a.OnDeck && FighterLoad(a)).Take(escorts).ToList())
                {
                    Relaunch(fighter, round, catalog, log);
                    escorts--;
                }
                if (escorts > 0 && fresh && shipSpec != null && deck != null)
                    foreach (var (type, count) in CarrierWings.CameIn(shipSpec, carrier.Battle.Hull, carrier.Battle.ParkedReady).Where(g => g.Count > 0))
                    {
                        AircraftSpec aircraft = catalog.Aircraft(type);
                        if (escorts <= 0 || aircraft.Helicopter || !aircraft.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase)))
                            continue;
                        int left = count - all.Count(a => a.Virtual && a.Carrier == carrier.Battle && a.AircraftIni == type) - wave.Count(a => a.AircraftIni == type) - doctrine.FighterReserve;
                        LoadoutSpec cover = AirWingLoadout(aircraft, true, false, false, catalog: catalog);
                        if (left <= 0 || cover == null || AirRoles.Of(cover.Name) != AirRole.AirSuperiority)
                            continue;
                        bool grounded = weather.Grounded(new Unit { Kind = Kind.Aircraft, Virtual = true, Helicopter = false });
                        int armed = ArmWave(deck, CarrierWings.Cost(catalog, cover.Weapons), Math.Min(left, escorts), grounded, true);
                        for (int i = 0; i < armed; i++)
                        {
                            // (With the strike's slowest flight out.)
                            Unit unit = WingUnit(carrier, type, aircraft, cover);
                            JoinsBand(unit, round + outBands, catalog);
                            wave.Add(unit);
                        }
                        escorts -= armed;
                    }
            }
            return wave;
        }

        // (C, 10d C) Whether a carrier's next wave would go at a ship broken off (Waves: the end of the battle's air pursuit).
        private static bool NextWaves(List<Unit> all, int round, string player, Sight sight, IUnitCatalog catalog, Func<string, WeaponSpec> spec,
                                      Geometry geo, Dictionary<BattleUnit, DeckLeft> decks, Conditions weather) =>
            Waves(all, round, player, sight, catalog, spec, geo, decks, weather, null, true, launch: false, pursuitOnly: true).Count > 0;

        // (C) How many of a wave of `wanted` aircraft her magazine (`deck`) arms, `cost` each: none when `grounded`; with `launch`, their loads
        // taken off it (else it is left as it is: only whether one would go).
        internal static int ArmWave(DeckLeft deck, WingDraw cost, int wanted, bool grounded, bool launch)
        {
            if (grounded || wanted <= 0)
                return 0;
            double points = deck.Points;
            var stores = deck.Stores.ToDictionary(e => e.Key, e => e.Value);
            int armed = 0;
            for (; armed < wanted && CarrierWings.CanArm(deck.Deck, points, stores, cost); armed++)
            {
                points -= cost.Points;
                foreach (var store in cost.Stores)
                    stores[store.Key] = (stores.TryGetValue(store.Key, out int n) ? n : 0) - store.Value;
            }
            if (launch && armed > 0)
            {
                deck.Points = points;
                deck.Stores = stores;
            }
            return armed;
        }

        // ((0.26, auto-resolve 10d C) A weapon looked up, null for one the catalogue can't give.)
        private static WeaponSpec WeaponOf(IUnitCatalog catalog, string ammo)
        {
            try
            {
                return catalog.Weapon(ammo);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // (10d C) A loadout's weapons against ships (Strike, anti-ship): whether it has any, and whether they all go over the target (ReleaseNm
        // 0: bombs, rockets, guns, torpedoes, a short missile; "bomb-only"); the longest release of them.
        internal static bool ShipStrike(LoadoutSpec loadout, Func<string, WeaponSpec> spec) =>
            loadout != null && loadout.Weapons.Any(w => w.Value > 0 && spec(w.Key) is WeaponSpec s && Strike(s) && s.Asuw);

        internal static double ShipRelease(LoadoutSpec loadout, Func<string, WeaponSpec> spec) =>
            loadout == null ? 0 : loadout.Weapons.Where(w => w.Value > 0).Select(w => spec(w.Key)).Where(s => s != null && Strike(s) && s.Asuw).Select(ReleaseNm).DefaultIfEmpty(0).Max();

        internal static bool BombOnly(LoadoutSpec loadout, Func<string, WeaponSpec> spec) => ShipStrike(loadout, spec) && ShipRelease(loadout, spec) <= 0;

        // (10d C, 3: a stand-off loadout is chosen when the magazine has one) A carrier's strike aircraft's loadout
        // against ships: its usual one (`usual`, AirWingLoadout's), unless that one is bomb-only: then one of its type's loadouts with a stand-off
        // weapon for ships (released StandOffNm or more from its target, ReleaseNm, from the game data: an A-6E's Harpoons, an A-7E's HARMs or
        // Shrikes; not a Yak-38's AS-7, let go 4 nm out inside the point-defence SAMs) that her magazine can arm (`canArm`), the anti-ship role
        // first, then strike, then SEAD, the longest release first; none, the usual one. (A Walleye is a bomb in the game data: released over
        // its target, as any bomb.)
        public const double StandOffNm = ShortNm;
        internal static LoadoutSpec WaveLoadout(AircraftSpec type, LoadoutSpec usual, Func<string, WeaponSpec> spec, Func<LoadoutSpec, bool> canArm)
        {
            if (usual == null || !BombOnly(usual, spec))
                return usual;
            AirRole[] order = { AirRole.AntiShip, AirRole.Strike, AirRole.Sead };
            return type.Loadouts.Where(l => Array.IndexOf(order, AirRoles.Of(l.Name)) >= 0 && ShipRelease(l, spec) >= StandOffNm - 1e-9 && canArm(l))
                       .OrderBy(l => Array.IndexOf(order, AirRoles.Of(l.Name))).ThenByDescending(l => ShipRelease(l, spec)).FirstOrDefault() ?? usual;
        }

        // (10d C, 3: bomb-only aircraft go at a ship only once its area SAMs are out (sunk, crippled, magazine empty) or
        // it has none) Whether a ship's SAMs are out: no surface unit of its formation that covers it (itself, its group's, broken off with it
        // or not as it is) afloat, her SAM radars not knocked out by an anti-radiation missile (Unit.SamsDown), and not crippled (CrippledShare
        // of her capacity taken: the commander's "crippled", Aim; one damaged less still guides her SAMs at the raiders, SamsHit) still has a ship's SAM round reaching beyond `capNm` (the doctrine's BombSamCapNm: 0,
        // any SAM, as the battle AI's bomb strikes) that reaches it from where she is. A unit ashore: always (as before).
        private static bool SamsOut(Unit target, List<Unit> all, Geometry geo, Func<string, WeaponSpec> spec, double capNm = 0)
        {
            if (target.Kind != Kind.Ship)
                return true;
            return !all.Any(d => d.Surface && !d.Down && !d.Virtual && !d.SamsDown && d.SideId == target.SideId && d.Broke == target.Broke && (d == target || d.Group == target.Group)
                                 && !(d.Capacity > 0 && d.Damage >= CrippledShare * d.Capacity - 1e-9)
                                 && Has(d, spec, w => w.Aaw && w.Missile && !w.AirLaunched && w.RangeNm > capNm + 1e-9 && w.RangeNm >= geo.Nm(d, target) - 1e-9));
        }

        // (10d C, 3) Whether a striker may go at `target` with `weapons` (its strike weapons for it) now: a carrier wing's (not one in flight
        // in a battle left) whose weapons for it all go over the target only once she can't fight back at all (CantFightBack: her SAMs out,
        // no CIWS, no anti-aircraft gun); any other as May has it.
        private static bool WingMay(Unit striker, Unit target, IEnumerable<string> weapons, List<Unit> all, Geometry geo, Func<string, WeaponSpec> spec)
        {
            if (!striker.Virtual || striker.Carrier == null || striker.Aloft || target.Kind != Kind.Ship)
                return true;
            List<WeaponSpec> able = weapons.Select(spec).Where(w => w != null && Strike(w) && MayAt(striker, w, target, all, geo)).ToList();
            return able.Count == 0 || able.Any(w => ReleaseNm(w) > 0)
                   || CantFightBack(target, all, geo, spec, (CarrierOf(striker, all)?.Doctrine ?? Doctrine.Generic).BombSamCapNm);
        }

        // ((10d C: ARMs only where the shooter stays outside her SAM reach) May, and an anti-radiation missile at a ship
        // only where no SAM of her formation (SamsOut's ships: afloat, not silenced, as she is broken off or not) reaches its release point:
        // her own reach within its ReleaseNm, a formation-mate's within that less its distance from her (the release point may lie towards
        // it). The strike loop, Leave's CanStrike and Waves alike; those that can't wait aboard.)
        private static bool MayAt(Unit striker, WeaponSpec weapon, Unit target, List<Unit> all, Geometry geo) =>
            May(striker, weapon, target)
            && !(weapon.AntiRadiation && target.Kind == Kind.Ship
                 && all.Any(d => d.Surface && !d.Down && !d.Virtual && !d.SamsDown && d.SideId == target.SideId && d.Broke == target.Broke
                                 && (d == target || d.Group == target.Group) && d.SamReachNm > ReleaseNm(weapon) - (d == target ? 0 : geo.Nm(d, target)) + 1e-9));

        // ((10d C) For the campaign's "no contact if nothing to fight", Battles.Hurts) Whether an aircraft type in its loadout against ships
        // (`usual`, AirWingLoadout's; WaveLoadout's stand-off swap where `armable`) can hurt a group of ships (each its class and load) as the
        // exchange flies it: a stand-off weapon not anti-radiation (a Harpoon); a helicopter only a missile, an ASW type nothing over a ship;
        // bombs, rockets or guns only where a ship can't fight back (CantFightBack: no CIWS nor anti-aircraft gun, and every SAM of the group
        // within its anti-radiation missiles' release, MayAt, or none). Anti-radiation missiles alone sink nothing.
        internal static bool HurtsShips(AircraftSpec aircraft, LoadoutSpec usual, IReadOnlyList<(ShipSpec Spec, IReadOnlyDictionary<string, int> Ammo)> ships,
                                        IUnitCatalog catalog, Func<LoadoutSpec, bool> armable)
        {
            if (usual == null || ships.Count == 0)
                return false;
            WeaponSpec Spec(string ammo) => WeaponOf(catalog, ammo);
            LoadoutSpec loadout = aircraft.Helicopter ? usual : WaveLoadout(aircraft, usual, Spec, l => armable == null || armable(l));
            List<WeaponSpec> weapons = loadout.Weapons.Where(e => e.Value > 0).Select(e => Spec(e.Key)).Where(w => w != null && w.Asuw && w.PrimaryAsuw).ToList();
            if (aircraft.Helicopter)
                return weapons.Any(w => w.Missile && !w.AntiRadiation);
            if (weapons.Any(w => !w.AntiRadiation && ReleaseNm(w) > 0))
                return true;
            if (AswType(aircraft) || !weapons.Any(w => ReleaseNm(w) <= 0))
                return false;
            double arm = weapons.Where(w => w.AntiRadiation).Select(ReleaseNm).DefaultIfEmpty(0).Max();
            double Reach((ShipSpec Spec, IReadOnlyDictionary<string, int> Ammo) s) =>
                s.Ammo.Where(a => a.Value > 0).Select(a => Spec(a.Key)).Where(w => w != null && w.Aaw && w.Missile && !w.AirLaunched).Select(w => w.RangeNm).DefaultIfEmpty(0).Max();
            return ships.All(s => Reach(s) <= 0 || arm > 0 && Reach(s) <= arm + 1e-9)
                   && ships.Any(s => s.Spec.Ciws <= 0 && !s.Ammo.Any(a => a.Value > 0 && Spec(a.Key) is WeaponSpec w && w.Aaw && w.Category == AmmoCategory.Gun));
        }

        // (10d C) An ASW type: the game's ASW role (an S-3A, a P-3C, an Il-38, a Ka-27).
        internal static bool AswType(AircraftSpec aircraft) => aircraft != null && aircraft.Roles.Any(r => r.Equals("ASW", StringComparison.OrdinalIgnoreCase));

        // (10d C) Whether the plan holds a target for a carrier's bomb-only aircraft as the battle begins: an enemy ship (not a linked group's far
        // off) whose group has no ship with a SAM reaching beyond `capNm` aboard (its class's file) and which has no CIWS nor anti-aircraft gun
        // (CantFightBack's), or an enemy unit ashore. (`armNm`: for anti-radiation missiles let go that far instead, an
        // enemy ship radiating whose best SAM reaches no farther (May).)
        private static bool PlanBombTarget(BattlePlan plan, IUnitCatalog catalog, string sideId, double capNm, Arrival arrival, double armNm = 0)
        {
            if (armNm > 0)
                return plan.Units.Any(u => u.SideId != sideId && u.Kind == BattleUnitKind.Ship && u.Silent != true && !(arrival?.Remote(u) ?? false)
                                           && SamReach(u) > 0 && SamReach(u) <= armNm + 1e-9);
            if (plan.Units.Any(u => u.SideId != sideId && u.Kind == BattleUnitKind.Land))
                return true;
            int GroupOf(BattleUnit u) => u.TaskForce?.Id ?? u.GroupId;
            bool Sams(BattleUnit u)
            {
                ShipSpec ship;
                try
                {
                    ship = catalog.Ship(u.UnitIni);
                }
                catch (Exception)
                {
                    return false;
                }
                IReadOnlyDictionary<string, int> aboard = u.Hull?.Ammo ?? (IReadOnlyDictionary<string, int>)ship.Ammo;
                return aboard.Any(a => a.Value > 0 && WeaponOf(catalog, a.Key) is WeaponSpec w && w.Aaw && w.Missile && !w.AirLaunched && w.RangeNm > capNm + 1e-9);
            }
            List<BattleUnit> ships = plan.Units.Where(u => u.SideId != sideId && u.Kind == BattleUnitKind.Ship && !(arrival?.Remote(u) ?? false)).ToList();
            return ships.Any(s => !ships.Where(o => o == s || GroupOf(o) != 0 && GroupOf(o) == GroupOf(s)).Any(Sams) && !Guns(s));
            bool Guns(BattleUnit u)
            {
                ShipSpec ship = Try(() => catalog.Ship(u.UnitIni));
                return ship == null || ship.Ciws > 0 || (u.Hull?.Ammo ?? (IReadOnlyDictionary<string, int>)ship.Ammo)
                    .Any(a => a.Value > 0 && WeaponOf(catalog, a.Key) is WeaponSpec w && w.Aaw && w.Category == AmmoCategory.Gun);
            }
            double SamReach(BattleUnit u)
            {
                ShipSpec ship = Try(() => catalog.Ship(u.UnitIni));
                return ship == null ? 0 : (u.Hull?.Ammo ?? (IReadOnlyDictionary<string, int>)ship.Ammo)
                    .Where(a => a.Value > 0).Select(a => WeaponOf(catalog, a.Key)).Where(w => w != null && w.Aaw && w.Missile && !w.AirLaunched)
                    .Select(w => w.RangeNm).DefaultIfEmpty(0).Max();
            }
        }

        // ((0.26, auto-resolve 10d C: carriers and their lethality) A
        // carrier's first wave against enemy ships, by her doctrine, not AirWingShare of each type (the Midway flew 10 of 43: 3 F-4J, 3 A-7E,
        // 2 A-6E, 2 S-3A):
        // - her strike aircraft (a fixed-wing type whose loadout against ships, AirWingLoadout's, carries a weapon for them; a multirole one's
        //   too): StrikeWaveShare of each type aboard (US Navy 60 %, Soviet and any other 50 %, one at least), in WaveLoadout's loadout; a
        //   bomb-only one only with a target whose SAMs are out from the start (PlanBombTarget), else it stays aboard (or flies CAP);
        // - with enemy aircraft about, her CapReserve fighters on CAP over her (her fighters first, then a multirole type's, then a fighter-
        //   capable bomb-only one kept aboard: a Yak-38 in its air-to-air loadout) and EscortRatio escorts a striker of the wave (her fighters,
        //   then a multirole type's not in the wave); her FighterReserve aboard as ever; the rest of her fighters aboard for her next waves;
        // - every other type (AEW, ASW aircraft, helicopters) as before: AirWingShare of it in AirWingLoadout's loadout.
        // Armed from her magazine (`arm`) in that order: CAP, the strike, escorts, the rest; one it can't arm stays aboard.
        private static List<Unit> FirstWave(Unit ship, BattleUnit battle, BattlePlan plan, IUnitCatalog catalog, List<(string Aircraft, int Count)> group,
                                            bool enemyAir, bool enemySubs, bool enemyLand, Arrival arrival, Func<LoadoutSpec, bool> canArm, Func<LoadoutSpec, bool> arm,
                                            Func<string, AircraftSpec, LoadoutSpec, Unit> flown)
        {
            Doctrine doctrine = ship.Doctrine ?? Doctrine.Generic;
            WeaponSpec Spec(string ammo) => WeaponOf(catalog, ammo);
            bool bombTarget = PlanBombTarget(plan, catalog, battle.SideId, doctrine.BombSamCapNm, arrival);
            // (A loadout's anti-radiation missiles: a target for them (PlanBombTarget's `armNm`) or its type held.)
            bool ArmTarget(LoadoutSpec l)
            {
                double arm = l.Weapons.Where(w => w.Value > 0).Select(w => Spec(w.Key)).Where(s => s != null && s.AntiRadiation && s.Asuw).Select(ReleaseNm).DefaultIfEmpty(0).Max();
                return arm > 0 && PlanBombTarget(plan, catalog, battle.SideId, doctrine.BombSamCapNm, arrival, arm);
            }
            // (A loadout whose stand-off weapons for ships are all anti-radiation ones: a SEAD loadout, an A-7E's Shrikes.)
            bool ArmOnly(LoadoutSpec l) => l.Weapons.Where(w => w.Value > 0).Select(w => Spec(w.Key)).Where(s => s != null && Strike(s) && s.Asuw && ReleaseNm(s) > 0)
                                               .DefaultIfEmpty(null).All(s => s != null && s.AntiRadiation);
            // (Each type: its aircraft able to fly, its loadout against ships, its air-to-air one, and how many are still aboard.)
            var fighters = new List<(string Type, AircraftSpec Aircraft, LoadoutSpec Cover, int[] Left)>();
            var strikers = new List<(string Type, AircraftSpec Aircraft, LoadoutSpec Strike, LoadoutSpec Cover, bool Held, int[] Left)>();
            var others = new List<(string Type, AircraftSpec Aircraft, LoadoutSpec Loadout, int Count)>();
            foreach (var (type, count) in group.Where(g => g.Count > 0))
            {
                AircraftSpec aircraft = catalog.Aircraft(type);
                bool fighterRole = aircraft.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase));
                int able = fighterRole ? Math.Max(0, count - doctrine.FighterReserve) : count;
                bool bombers = enemyAir && arrival != null && aircraft.Loadouts.Any(l => AirRoles.Intercept(l.Name)) && arrival.Raided(battle);
                LoadoutSpec loadout = AirWingLoadout(aircraft, enemyAir, true, enemySubs, enemyLand, catalog, bombers);
                if (loadout == null || able <= 0)
                    continue;
                LoadoutSpec cover = enemyAir ? AirWingLoadout(aircraft, true, false, false, catalog: catalog, bombers: bombers) : null;
                if (cover != null && AirRoles.Of(cover.Name) != AirRole.AirSuperiority)
                    cover = null;
                if (AirRoles.Of(loadout.Name) == AirRole.AirSuperiority)
                    fighters.Add((type, aircraft, loadout, new[] { able }));
                // ((S-3As stay ASW) A fixed-wing ASW type hunts submarines (its ASW loadout) when the enemy has some,
                // else stays aboard: it never strikes a ship.)
                else if (!aircraft.Helicopter && AswType(aircraft))
                {
                    if (enemySubs && AirWingLoadout(aircraft, false, false, true, catalog: catalog) is LoadoutSpec hunt)
                        others.Add((type, aircraft, hunt, able));
                }
                else if (!aircraft.Helicopter && ShipStrike(loadout, Spec))
                {
                    LoadoutSpec strike = WaveLoadout(aircraft, loadout, Spec, canArm);
                    bool held = BombOnly(strike, Spec) ? !bombTarget : ArmOnly(strike) && !ArmTarget(strike) && !bombTarget;
                    strikers.Add((type, aircraft, strike, cover, held, new[] { able }));
                }
                else
                    others.Add((type, aircraft, loadout, able));
            }
            var wave = new List<Unit>();
            void Fly(string type, AircraftSpec aircraft, LoadoutSpec loadout, int[] left, int n)
            {
                for (int i = 0; i < n && left[0] > 0; i++)
                {
                    left[0]--;
                    if (arm(loadout))
                        wave.Add(flown(type, aircraft, loadout));
                }
            }
            // (Her CAP: fighters, a multirole type's cover, a bomb-only type kept aboard that can fight in the air.)
            int cap = enemyAir ? doctrine.CapReserve : 0;
            var coverers = fighters.Select(f => (f.Type, f.Aircraft, f.Cover, f.Left))
                .Concat(strikers.Where(s => s.Cover != null && Multirole(s.Aircraft)).Select(s => (s.Type, s.Aircraft, s.Cover, s.Left)))
                .Concat(strikers.Where(s => s.Cover != null && s.Held && !Multirole(s.Aircraft)).Select(s => (s.Type, s.Aircraft, s.Cover, s.Left))).ToList();
            foreach (var c in coverers)
            {
                int n = Math.Min(cap, c.Left[0]);
                Fly(c.Type, c.Aircraft, c.Cover, c.Left, n);
                cap -= n;
            }
            int before = wave.Count;
            foreach (var s in strikers.Where(s => !s.Held))
                Fly(s.Type, s.Aircraft, s.Strike, s.Left, Math.Max(1, (int)Math.Ceiling(doctrine.StrikeWaveShare * s.Left[0] - 1e-9)));
            int escorts = enemyAir ? (int)Math.Ceiling(doctrine.EscortRatio * (wave.Count - before) - 1e-9) : 0;
            foreach (var c in coverers.Where(c => fighters.Any(f => f.Left == c.Left) || Multirole(c.Aircraft)))
            {
                int n = Math.Min(escorts, c.Left[0]);
                Fly(c.Type, c.Aircraft, c.Cover, c.Left, n);
                escorts -= n;
            }
            foreach (var o in others)
                Fly(o.Type, o.Aircraft, o.Loadout, new[] { o.Count }, Math.Max(1, (int)Math.Ceiling(o.Count * AirWingShare)));
            return wave;
        }

        // (3) Whether a row of ships can hold at range now (see the class comment): `row` RowOf's.
        internal static bool CanHold(string row, List<Unit> all)
        {
            List<Unit> ships = all.Where(u => u.Kind == Kind.Ship && !u.Virtual && RowOf(u) == row).ToList();
            if (ships.Count == 0 || ships.Any(u => u.NoHold))
                return false;
            foreach (Unit carrier in ships.Where(u => u.IsCarrier && !u.Down && !u.Broke && !u.WingSpent))
                if (all.Any(a => a.Kind == Kind.Aircraft && a.Virtual && a.Carrier == carrier.Battle && !a.Down))
                    return true;
            return false;
        }

        // ((A carrier using her air wing stays at range) Each carrier's WingSpent, every band as her magazine
        // drains (WingHurts): spent, her group closes like any other and its escorts fight.
        private static void MarkWingSpent(List<Unit> all, IUnitCatalog catalog, Func<string, WeaponSpec> spec, Geometry geo,
                                          Dictionary<BattleUnit, DeckLeft> decks, Conditions weather, bool fresh)
        {
            foreach (Unit carrier in all.Where(u => u.Kind == Kind.Ship && !u.Virtual && u.IsCarrier && !u.Down && u.Battle != null))
                carrier.WingSpent = !WingHurts(carrier, all, catalog, spec, geo, decks, weather, fresh);
        }

        // Whether a carrier's wing can still hurt an enemy ship: an aircraft of hers aloft and not yet struck, rearmed on deck, or due back and
        // rearmable, or a wave her magazine arms now (as Waves), with a strike weapon allowed at it (MayAt, WingMay; not anti-radiation alone)
        // within its strike radius of her. No enemy ship in the battle: true (she holds while her aircraft fight).
        private static bool WingHurts(Unit carrier, List<Unit> all, IUnitCatalog catalog, Func<string, WeaponSpec> spec, Geometry geo,
                                      Dictionary<BattleUnit, DeckLeft> decks, Conditions weather, bool fresh)
        {
            List<Unit> targets = all.Where(t => t.SideId != carrier.SideId && t.Kind == Kind.Ship && !t.Virtual && !t.Down).ToList();
            if (targets.Count == 0)
                return true;
            bool Goes(Unit striker, List<string> load, Unit t)
            {
                List<string> weapons = load.Where(k => spec(k) is WeaponSpec s && Strike(s) && !s.AntiRadiation && MayAt(striker, s, t, all, geo)).ToList();
                return weapons.Count > 0 && WingMay(striker, t, weapons, all, geo, spec)
                       && TypeOf(striker, catalog) is AircraftSpec type && geo.Nm(carrier, t) <= StrikeRadiusNm(type, striker.Loadout ?? new LoadoutSpec()) + 1e-9;
            }
            foreach (Unit a in all.Where(a => a.Kind == Kind.Aircraft && a.Virtual && a.Carrier == carrier.Battle && !a.Down))
            {
                IEnumerable<KeyValuePair<string, int>> load;
                if (!a.Left && !a.Struck)
                    load = a.Magazine;
                else if (a.OnDeck || a.ReturnsAt >= 0 && CanRearm(a, catalog, decks))
                    load = a.Loaded;
                else
                    continue;
                List<string> loaded = load.Where(w => w.Value > 0).Select(w => w.Key).ToList();
                if (targets.Any(t => Goes(a, loaded, t)))
                    return true;
            }
            ShipSpec shipSpec = carrier.Battle.Hull != null ? Try(() => catalog.Ship(carrier.Battle.UnitIni)) : null;
            if (!fresh || shipSpec == null || !CarrierWings.Tracked(shipSpec, carrier.Battle.Hull) || decks == null || !decks.TryGetValue(carrier.Battle, out DeckLeft deck))
                return false;
            Doctrine doctrine = carrier.Doctrine ?? Doctrine.Generic;
            foreach (var (type, count) in CarrierWings.CameIn(shipSpec, carrier.Battle.Hull, carrier.Battle.ParkedReady).Where(g => g.Count > 0))
            {
                AircraftSpec aircraft = Try(() => catalog.Aircraft(type));
                if (aircraft == null)
                    continue;
                bool fighterRole = aircraft.Roles.Any(r => r.Equals("Fighter", StringComparison.OrdinalIgnoreCase));
                int left = count - all.Count(a => a.Virtual && a.Carrier == carrier.Battle && a.AircraftIni == type) - (fighterRole ? doctrine.FighterReserve : 0);
                LoadoutSpec usual = left > 0 && !aircraft.Helicopter ? AirWingLoadout(aircraft, false, true, false, false, catalog) : null;
                if (usual == null || !ShipStrike(usual, spec))
                    continue;
                LoadoutSpec loadout = WaveLoadout(aircraft, usual, spec, l => CarrierWings.CanArm(deck.Deck, deck.Points, deck.Stores, CarrierWings.Cost(catalog, l.Weapons)));
                bool grounded = weather.Grounded(new Unit { Kind = Kind.Aircraft, Virtual = true, Helicopter = aircraft.Helicopter });
                Unit probe = WingUnit(carrier, type, aircraft, loadout);
                List<string> weapons = loadout.Weapons.Where(w => w.Value > 0).Select(w => w.Key).ToList();
                if (targets.Any(t => Goes(probe, weapons, t)) && ArmWave(deck, CarrierWings.Cost(catalog, loadout.Weapons), left, grounded, false) > 0)
                    return true;
            }
            return false;
        }

        // (3) Whether a unit's group holds at range this band: its row can, and (the player's) he hasn't ordered it to close.
        private static bool HoldsAtRange(Unit unit, List<Unit> all, string player, ViewerOrders orders)
        {
            if (unit.Kind != Kind.Ship || unit.Virtual)
                return false;
            string row = RowOf(unit);
            return CanHold(row, all) && (unit.SideId != player || orders == null || orders.HoldsAtRange(row));
        }

        // (3) A landing's group and a group with an amphibious ship never hold (they close on their beach): Unit.NoHold, once a battle.
        private static void MarkNoHold(List<Unit> all, BattlePlan plan)
        {
            Landing landing = plan.Engagement.Landing;
            var amphibious = new HashSet<string>(all.Where(u => u.Kind == Kind.Ship && u.Amphibious).Select(RowOf));
            foreach (Unit ship in all.Where(u => u.Kind == Kind.Ship && !u.Virtual))
            {
                int group = ship.Battle?.TaskForce?.Id ?? ship.Battle?.GroupId ?? 0;
                ship.NoHold = amphibious.Contains(RowOf(ship)) || landing != null && group != 0 && group == landing.TaskForceId;
            }
        }

        // (3) The viewer's: each row of ships that can hold at range now, and whether it holds (BandFrame.Holds).
        private static Dictionary<string, bool> HoldRows(List<Unit> all, string player, ViewerOrders orders)
        {
            var rows = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (Unit ship in all.Where(u => u.Kind == Kind.Ship && !u.Virtual && !u.Down))
            {
                string row = RowOf(ship);
                if (!rows.ContainsKey(row) && CanHold(row, all))
                    rows[row] = ship.SideId != player || orders == null || orders.HoldsAtRange(row);
            }
            return rows;
        }
    }
}
