using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve step 7)
    // Breaking off. After every band (the first included) each side decides whether to fight on (Decide):
    // - a side's warships (its ships, merchants aside, and its submarines but one still undetected with torpedoes left, rule 3a) break off
    //   together when it is badly outmatched (its strength in the fight, by our live ratings in the categories the enemy presents,
    //   below OutmatchedShare of what it sees of the enemy, an unfound submarine not counted; only once
    //   it is in the fight, InTheFight: fired, fired at, or within the enemy's reach this band), when it has lost HeavyLossShare of its
    //   warships' value in this battle (sunk, and the damage taken this battle on those afloat), when nothing it has left can hurt any
    //   kind of enemy unit it sees (range not counted; not while an unfound enemy submarine able to catch it hunts it, rule 3c), and
    //   when its mission is done (a convoy's side once none of its merchants is left in the fight);
    // - ((1.0.5, A5: each group for itself) while its side fights on, a group of the player's side run by an AI
    //   commander (BattleUnit.OwnCount: Career's commanders outside his post, Theatre Commander's Automatic nodes) breaks off by itself once it
    //   has lost HeavyLossShare of its own warships' value (GroupBreaks, the heavy-losses sum on its own ships); "badly outmatched" stays its side's
    //   count (a small escort of a strong side is not sent home for being weaker than the whole enemy). The side's own counts still take in
    //   every unit it brought, a group gone included (its losses counted, its strength no longer); his own groups and the enemy as before;
    //   held by "fight to the end" like the rest of his side;
    // - alone: a ship at DamagedAlone of her capacity (where hits begin to sink her), her group fighting on; a submarine after a band in
    //   which it fired when the enemy holds it or its torpedoes are gone, or once damaged in this battle; fighters badly outmatched in
    //   the air (their side's air AAW against the enemy aircraft's, once the air fight has begun: an air-to-air missile fired);
    // - from the first band: a group breaking away on the map (an AI Withdraw intent, a player's Avoid contact rule) only defends in the
    //   first band and is out after it; a submarine with that intent never attacks (benchmark D1's "ordered to evade");
    // - a convoy (a side's merchants of one group) scatters after the band one of them is attacked in, at once: hit that band, then out;
    // - aircraft go home at Winchester (Leave, as before) and at bingo (bands on station from their fuel, BingoBands);
    // - never: a committed landing's group (a beach battle's landing task force, escorts included) and a base's defenders (its units
    //   ashore, the groups that sortied from its port); with "fight to the end" (the auto-resolve window, `fightToEnd`) the player's side
    //   holds against all of it but the convoy's scatter, Winchester and bingo.
    // One parting band (rule 4): a unit that breaks off only defends in the next band (Unit.Leaving: SAMs, guns, CIWS, ECM, fighters at
    // strikers) and fires nothing; an enemy faster than it (each ship's own speed, slowed by its damage) and in reach may still fire at it,
    // an aircraft always, an undetected submarine always (rule 3a); a whole side breaking off has it at the range just fought (no closing:
    // the band repeated), both sides at once none, a leaver no enemy could catch none; then it is out (Unit.Broke, the log's BrokeOff:
    // "Withdrew" in the report). Out, it sails away at its speed (Geometry.Close) and stays a target of an undetected submarine that can catch
    // it (rule 3a). Pursuit (rule 3c): once the battle would end, or its bands are done, it goes on while an undetected submarine with
    // torpedoes can still catch an enemy ship (faster than its group, or within its torpedoes' reach after the group's half hour away), at
    // most MaxPursuitBands bands at the real distance; then the report says the submarine missed its chance (MissedChance).
    // On the campaign map the groups that broke off withdraw (Battles.BreakOff, rule 6); (only those that
    // left with their side or group (Unit.WithSide, the log's BrokeOff Share 1): a lone damaged ship or an evading submarine
    // retires alone, its task force fights on and a landing isn't called off for it.)
    // ((Auto resolve is decisive, no endless loop) Two more ways the battle goes on:
    // - A, fight on until decided: against a side that holds at range (a carrier group, WeaponExchange.CarrierOps.cs 3) the closers may not
    //   reach the last band of the schedule in its bands; a battle whose last band was fought short of it, nobody out, either side still
    //   able to hurt the other (CanHurt, range not counted; or a carrier's wave due back), fights on a band at a time at the real distance,
    //   the next standard band its aim (Geometry.Close: still at most the closers' speed x half an hour), up to MaxBands in all (8 h);
    // - C, air pursuit (as rule 3c for submarines): a ship that broke off stays a target of the enemy's strike aircraft while one can still
    //   reach it with weapons: aloft with strike weapons it hasn't used (its bingo as ever), or a carrier's wave due back whose carrier is
    //   within its strike radius (StrikeRadiusNm) of the ship (AirPursuer). Once the battle would end (a side all out, or its bands done) it
    //   goes on with pursuit bands (those broken off sail away, Geometry.Flee) while such an aircraft is left, MaxBands in all at most;
    //   strikes then go at the broken-off ships too, whose own SAMs and guns defend them.
    internal static partial class WeaponExchange
    {
        public const double OutmatchedShare = 0.5, HeavyLossShare = 0.4, DamagedAlone = NeverSinksBelow;
        public const int MaxPursuitBands = 4;
        // (A, C: cap 8 h / 16 bands) The bands a battle fights at most when it fights on to a decision or pursues by air.
        public const int MaxBands = 16;
        // (Rule 7) Whether a shooter fires its salvo reserve too: badly damaged (DamagedAlone of its capacity), a capital ship in its
        // anti-ship missiles' reach, or the targets numerous: at least NumerousBeyond (two) enemy ships in
        // that reach beyond those the doctrine salvos (`salvo` rounds each) its launchers' `rounds` this band can cover (one ship it can't
        // make a full salvo at is not numerous). (Resolve's ReleasesReserve gives the figures; the side-wide "attacked this band or the last"
        // releases it besides.)
        public const int NumerousBeyond = 2;

        public static bool ReserveReleased(bool badlyDamaged, bool capitalInReach, int shipsInReach, int rounds, int salvo) =>
            badlyDamaged || capitalInReach || shipsInReach - Math.Max(0, rounds) / Math.Max(1, salvo) >= NumerousBeyond;

        // Each unit's part in breaking off, once before the first band (its damage already set): its capital-ship mark, speed, start damage,
        // exemption, a group breaking away, and an aircraft's bingo.
        // ((0.26, auto-resolve step 8) An aircraft set to join in another band (an opening-band strike): its bingo counted
        // from that band, as PrepareBreakOff counts it.)
        internal static void JoinsBand(Unit aircraft, int band, IUnitCatalog catalog)
        {
            aircraft.JoinsAt = band;
            aircraft.BingoRound = band + BingoBands(aircraft, catalog) - 1;
        }

        private static void PrepareBreakOff(List<Unit> all, BattlePlan plan, IUnitCatalog catalog, bool fightToEnd)
        {
            string player = plan.Engagement.PlayerSideId;
            Landing landing = plan.Engagement.Landing;
            var sortied = new HashSet<int>(landing?.Sortied ?? new List<int>());
            foreach (Unit unit in all)
            {
                unit.StartDamage = unit.Damage;
                bool held = fightToEnd && unit.SideId == player;
                if (unit.Kind == Kind.Land)
                {
                    unit.Exempt = true;
                    continue;
                }
                if (unit.Kind == Kind.Aircraft)
                {
                    unit.BingoRound = unit.JoinsAt + BingoBands(unit, catalog) - 1;
                    continue;
                }
                ShipSpec spec = catalog.Ship(unit.Battle.UnitIni);
                unit.Capital = unit.IsCarrier || spec.DisplacementT >= AI.Commander.CapitalTonnes;
                unit.Knots = Speed(unit, catalog);
                int group = unit.Battle.TaskForce?.Id ?? unit.Battle.GroupId;
                unit.Exempt = landing != null && (landing.Beach && group != 0 && group == landing.TaskForceId || group != 0 && sortied.Contains(group));
                // ((AI convoys behave like the player's) Not a convoy's ship (a merchant, or of a convoy's task
                // force, which the AI's orders give a Withdraw intent, BattleOrders.Why): a convoy scatters only once attacked, its escorts fight
                // on until the merchants are gone or they break off by the side's rules.)
                bool convoy = unit.Merchant || unit.Battle.TaskForce?.Convoy != null;
                unit.Withdraws = !unit.Exempt && !held && !convoy
                                 && (unit.Battle.Intent == BattleIntent.Withdraw || unit.SideId == player && unit.Battle.TaskForce?.Rules == Rules.AvoidContact);
                if (unit.Withdraws)
                {
                    unit.Leaving = true;
                    unit.LeavingAt = -1;
                    unit.WithSide = true;
                }
            }
        }

        // A ship's or a submarine's speed now: its class's, slowed by its damage (Logistics.DamagedSpeed, as on the map).
        private static double Speed(Unit unit, IUnitCatalog catalog) =>
            catalog.ShipSpeedKnots(unit.Battle.UnitIni) * Logistics.DamagedSpeed(unit.Capacity > 0 ? unit.Damage / unit.Capacity : 0);

        // An aircraft's bands on station: its fuel (its flight's share of a full load, FuelShare x FullFuelNm; none given, or a carrier's
        // wing, full: the type's range in its loadout) less its reserve and the way home to its field (a carrier's wing is at home), over what
        // it burns a band loitering (AircraftSpec.LoiterBurnNmPerHour x RoundHours); one at least.
        public static int BingoBands(double fuelNm, double reserveNm, double homeNm, double loiterBurnNmPerHour) =>
            Math.Max(1, (int)Math.Floor((fuelNm - reserveNm - homeNm) / (Math.Max(1, loiterBurnNmPerHour) * AutoResolve.RoundHours) + 1e-9));

        private static int BingoBands(Unit unit, IUnitCatalog catalog)
        {
            string ini = unit.Virtual ? unit.AircraftIni : unit.Battle?.UnitIni;
            if (string.IsNullOrEmpty(ini))
                return int.MaxValue / 2;
            AircraftSpec spec = catalog.Aircraft(ini);
            LoadoutSpec loadout = unit.Loadout ?? (spec.Loadouts.Count > 0 ? spec.Loadout(unit.Battle?.LoadoutName) : null);
            double full = !unit.Virtual && unit.Battle.FullFuelNm > 0 ? unit.Battle.FullFuelNm : loadout != null ? spec.RangeNm(loadout) : spec.CruiseRangeNm;
            if (unit.Virtual)
                return BingoBands(full, 0, 0, spec.LoiterBurnNmPerHour);
            BattleUnit b = unit.Battle;
            double home = b.HomeField is GeoPoint field ? GeoPoint.DistanceNm(b.Position, field) : 0;
            return BingoBands(Math.Max(0, Math.Min(1, b.FuelShare)) * full, b.ReserveNm, home, spec.LoiterBurnNmPerHour);
        }

        // A unit's live rating, our own (the exchange's hull alone: a carrier's aircraft fight for themselves), each weapon counted while
        // it has a round of it (Data/Ratings' "has"), damage not counted; kept until another of its weapons runs dry. Units ashore by their
        // hand-made table (Invasions.LandRating).
        private static (int Aaw, int Asuw, int Asw) RatingNow(Unit unit, IUnitCatalog catalog)
        {
            int empty = unit.Magazine.Count(m => m.Value <= 0);
            string key = empty.ToString();
            if (unit.RatingKey == key)
                return unit.RatingNow;
            bool Has(string ammo) => !unit.Magazine.TryGetValue(ammo, out int n) || n > 0;
            (int, int, int) rating;
            switch (unit.Kind)
            {
                case Kind.Land:
                {
                    var (aaw, asuw) = Invasions.LandRating(unit.Battle.UnitIni);
                    // ((Rework G10) A silenced SAM site counts for nothing against aircraft here either.)
                    rating = (unit.Battle.SamsSilent ? 0 : aaw, asuw, 0);
                    break;
                }
                case Kind.Aircraft:
                {
                    string ini = unit.Virtual ? unit.AircraftIni : unit.Battle?.UnitIni;
                    AircraftSpec spec = string.IsNullOrEmpty(ini) ? null : catalog.Aircraft(ini);
                    LoadoutSpec loadout = spec == null ? null : unit.Loadout ?? (spec.Loadouts.Count > 0 ? spec.Loadout(unit.Battle?.LoadoutName) : null);
                    rating = loadout == null ? (0, 0, 0) : Ratings.Aircraft(catalog, spec, loadout, Has);
                    break;
                }
                default:
                {
                    ShipSpec spec = catalog.Ship(unit.Battle.UnitIni);
                    // ((Custom weapons, CS-rules R10) Her fit's weapons, when she has one.)
                    rating = Ratings.Ship(catalog, spec, unit.Battle.Hull?.Loadout ?? spec.DefaultLoadout, Has, fit: unit.Battle.Hull?.Fit);
                    break;
                }
            }
            unit.RatingKey = key;
            unit.RatingNow = rating;
            return rating;
        }

        // ((0.26, auto-resolve 10d C) The ratings of a side's carrier aircraft due back from rearming (Rearm) or rearmed on her deck for her next
        // wave (Unit.OnDeck), their carrier afloat and in the fight: their type's in their loadout, full; (one due back
        // only if her magazine (`decks`: what it has left, DeckLeft) can still arm what it lacks of its load, as Returns will.)
        private static IEnumerable<(int Aaw, int Asuw, int Asw)> WingAboard(List<Unit> all, string player, bool ours, IUnitCatalog catalog,
                                                                         Dictionary<BattleUnit, DeckLeft> decks = null) =>
            all.Where(a => a.Kind == Kind.Aircraft && a.Virtual && a.Carrier != null && !a.Down && (a.ReturnsAt >= 0 || a.OnDeck) && (a.SideId == player) == ours
                           && CarrierOf(a, all) is Unit c && !c.Down && !c.Broke && !c.Leaving && TypeOf(a, catalog) != null && a.Loadout != null
                           && (a.OnDeck || CanRearm(a, catalog, decks)))
                .Select(a => Ratings.Aircraft(catalog, TypeOf(a, catalog), a.Loadout));

        // A rating summed over the categories the other side presents: anti-air against aircraft, anti-surface against ships or units
        // ashore, anti-submarine against submarines.
        private static int Against((int Aaw, int Asuw, int Asw) r, bool air, bool surface, bool subs) =>
            (air ? r.Aaw : 0) + (surface ? r.Asuw : 0) + (subs ? r.Asw : 0);

        // A unit's anti-ship torpedo that reaches farthest, with a round left: its reach (0: none).
        private static double TorpedoReach(Unit unit, Func<string, WeaponSpec> spec)
        {
            double best = 0;
            foreach (var m in unit.Magazine)
                if (m.Value > 0 && spec(m.Key) is WeaponSpec w && w.Asuw && w.Category == AmmoCategory.Torpedo)
                    best = Math.Max(best, w.RangeNm);
            return best;
        }

        // (Rule 3c) Whether a submarine can still catch a ship: faster than her group (its slowest ship afloat, under damage; a ship out
        // of the fight alone), or within its torpedoes' reach once she has sailed away half an hour.
        private static bool CanChase(Unit sub, Unit target, List<Unit> all, Geometry geo, Func<string, WeaponSpec> spec)
        {
            double reach = TorpedoReach(sub, spec);
            if (reach <= 0 || target.Down || target.Kind != Kind.Ship)
                return false;
            double speed = target.Broke ? target.Knots
                : all.Where(u => u.Kind == Kind.Ship && !u.Down && !u.Broke && u.SideId == target.SideId && u.Group == target.Group).Select(u => u.Knots).DefaultIfEmpty(target.Knots).Min();
            return sub.Knots > speed + 1e-9 || geo.Nm(sub, target) - speed * AutoResolve.RoundHours <= reach + 1e-9;
        }

        // (Rule 3c) The undetected submarines still able to catch an enemy ship (in the fight or out of it), each with the nearest it can.
        private static List<(Unit Sub, Unit Target)> Chasers(List<Unit> all, string player, int round, Sight sight, Geometry geo, Func<string, WeaponSpec> spec)
        {
            var chase = new List<(Unit, Unit)>();
            foreach (Unit sub in In(all, round).Where(u => u.Kind == Kind.Submarine && !u.Leaving && !u.Withdraws))
            {
                bool ours = sub.SideId == player;
                if (sight.Sees(!ours, sub))
                    continue;
                // (Only a quarry its side holds a contact on: a submarine with no contact hunts nobody, rule 3c.)
                Unit nearest = all.Where(t => t.Kind == Kind.Ship && !t.Down && !t.Virtual && (t.SideId == player) != ours && t.JoinsAt <= round && sight.Sees(ours, t)
                                              && CanChase(sub, t, all, geo, spec))
                    .OrderBy(t => geo.Nm(sub, t)).ThenBy(t => t.Battle.Tag, StringComparer.Ordinal).FirstOrDefault();
                if (nearest != null)
                    chase.Add((sub, nearest));
            }
            return chase;
        }

        // (Rule 3c) As the battle ends: each undetected submarine with torpedoes left, an enemy ship its side holds a contact on still afloat,
        // missed its chance (logged); (one that held no contact hunted nobody: nothing said).
        private static void MissedChances(List<Unit> all, string player, int round, Sight sight, Func<string, WeaponSpec> spec, Recorder log)
        {
            foreach (Unit sub in In(all, round).Where(u => u.Kind == Kind.Submarine && !u.Leaving && !u.Withdraws))
            {
                bool ours = sub.SideId == player;
                if (!sight.Sees(!ours, sub) && TorpedoReach(sub, spec) > 0
                    && all.Any(t => t.Kind == Kind.Ship && !t.Down && !t.Virtual && (t.SideId == player) != ours && sight.Sees(ours, t)))
                    log.Log.Event(log.Band, LogEventKind.MissedChance, sub.LogId);
            }
        }

        // A: whether the battle is still contested as its bands run out: a unit of either side in the fight (not leaving) has a
        // weapon for one of the other's (CanHurt, range not counted), or a carrier's wave is due back while both sides are still in it.
        private static bool Contested(List<Unit> all, string player, Func<string, WeaponSpec> spec)
        {
            List<Unit> alive = Alive(all).Where(u => !u.Leaving).ToList();
            if (alive.Any(u => alive.Any(t => (t.SideId == player) != (u.SideId == player) && CanHurt(u, t, spec))))
                return true;
            return all.Any(a => a.Kind == Kind.Aircraft && !a.Down && a.ReturnsAt >= 0 && alive.Any(t => (t.SideId == player) != (a.SideId == player)));
        }

        // (C: air pursuit) Whether an aircraft can still strike a ship broken off (see the class comment): aloft, its strike weapons
        // for it unused and short of bingo; or a carrier's wave due back (Rearm) with them in its load, her within its strike radius of the ship.
        private static bool AirPursuer(Unit aircraft, Unit target, List<Unit> all, int round, Func<string, WeaponSpec> spec, Geometry geo, IUnitCatalog catalog)
        {
            if (aircraft.Kind != Kind.Aircraft || aircraft.Down || aircraft.SideId == target.SideId)
                return false;
            if (!aircraft.Left && aircraft.ReturnsAt < 0)
                return !aircraft.Struck && round < aircraft.BingoRound
                       && aircraft.Magazine.Any(w => w.Value > 0 && spec(w.Key) is WeaponSpec s && Strike(s) && May(aircraft, s, target));
            return aircraft.ReturnsAt >= 0 && aircraft.Loaded.Any(w => w.Value > 0 && spec(w.Key) is WeaponSpec s && Strike(s) && May(aircraft, s, target))
                   && InStrikeRadius(aircraft, target, all, geo, catalog);
        }

        // (C) Whether a carrier's aircraft can reach `target` from her: her afloat and in the fight, the ship within its strike radius of her.
        private static bool InStrikeRadius(Unit aircraft, Unit target, List<Unit> all, Geometry geo, IUnitCatalog catalog)
        {
            Unit carrier = CarrierOf(aircraft, all);
            AircraftSpec type = TypeOf(aircraft, catalog);
            if (carrier == null || carrier.Down || carrier.Broke || carrier.Leaving || type == null)
                return false;
            return geo.Nm(carrier, target) <= StrikeRadiusNm(type, aircraft.Loadout ?? new LoadoutSpec()) + 1e-9;
        }

        // (C) Whether some aircraft can still strike a ship broken off that its side sees: a pursuit band to fight.
        private static bool AirPursuit(List<Unit> all, int round, Sight sight, string player, Func<string, WeaponSpec> spec, Geometry geo, IUnitCatalog catalog) =>
            Pursued(all).Any(t => all.Any(a => a.Kind == Kind.Aircraft && sight.Sees(a.SideId == player, t) && AirPursuer(a, t, all, round, spec, geo, catalog)));

        // Whether a unit has a round left of a weapon that can hurt this target (range not counted: the bands close). An aircraft's
        // strike weapons only while it hasn't struck.
        // (("Outmatched" only once the side is in the fight) `nm`: and reaching it from that far this band,
        // its weapon's RangeNm (an aircraft's strike weapons and anti-submarine ones always: it flies there); null: range not counted.)
        private static bool CanHurt(Unit unit, Unit target, Func<string, WeaponSpec> spec, double? nm = null)
        {
            bool Reach(WeaponSpec w) => nm == null || w.RangeNm >= nm.Value - 1e-9;
            switch (target.Kind)
            {
                case Kind.Aircraft:
                    return Has(unit, spec, w => w.Aaw && (w.Missile || w.Category == AmmoCategory.Gun) && Reach(w));
                case Kind.Submarine:
                    return unit.Kind != Kind.Land && Has(unit, spec, w => w.AswWeapon && (unit.Kind == Kind.Aircraft || Reach(w)));
                default:
                    if (unit.Kind == Kind.Aircraft)
                        return !unit.Struck && Has(unit, spec, w => Strike(w) && May(unit, w, target));
                    return Has(unit, spec, w => Hits(w, target) && Reach(w));
            }
        }

        // (Outmatched only counts once the side is in the fight: it has fired or been fired at, or the
        // enemy can reach it this band.) Whether a side (`ours`: the player's) is in the fight: one of its units has fired a weapon at the
        // enemy (FiredBand), been fired at or hit (ShotAtBand, AttackedBand, damage taken in this battle, lost), or a seen enemy unit in the
        // fight has a weapon that reaches one of its units from where it is this band (CanHurt at Geometry.Nm). A weaker side still out of
        // reach closes and fires before it may break off for being outmatched.
        private static bool InTheFight(List<Unit> all, string player, bool ours, List<Unit> seen, Func<string, WeaponSpec> spec, Geometry geo, int round)
        {
            List<Unit> side = all.Where(u => (u.SideId == player) == ours && u.JoinsAt <= round).ToList();
            if (side.Any(u => u.FiredBand >= 0 || u.ShotAtBand >= 0 || u.AttackedBand >= 0 || u.Down || u.Damage > u.StartDamage + 1e-9))
                return true;
            return seen.Any(e => side.Where(u => !u.Down && !u.Left && !u.Broke).Any(u => CanHurt(e, u, spec, geo.Nm(e, u))));
        }

        // A unit breaking off: leaving from this band (its parting band the next).
        private static void StartLeaving(Unit unit, int round)
        {
            if (unit.Leaving || unit.Broke || unit.Down || unit.Left)
                return;
            unit.Leaving = true;
            unit.LeavingAt = round;
        }

        // A unit out of the fight: broke off (an aircraft gone home with it), logged: Withdrew, a merchant Scattered.
        private static void Out(Unit unit, Recorder log)
        {
            unit.Leaving = false;
            if (unit.Kind == Kind.Aircraft)
                unit.Left = true;
            else
                unit.Broke = true;
            // (Share 1: with its side or group, 0: alone.)
            log.Log.Event(log.Band, unit.Merchant ? LogEventKind.Scattered : LogEventKind.BrokeOff, unit.LogId, unit.WithSide ? 1 : 0);
        }

        // After the band `round` (see the class comment): the leavers whose parting band it was are out; the convoys attacked scatter; aircraft
        // at bingo go home; each side decides. `airFight`: an air-to-air missile has been fired in the battle. Returns whether a side-level
        // break-off left a whole side leaving (its parting band then repeats the range just fought).
        // ((0.26, battle viewer: Break off takes effect from the next band) `orders`: the player's, given while the band played
        // (ViewerOrders.BreakOff, BreakOffSide): the units of the rows ordered off leave as a decision of this moment would have them (their
        // parting band the next, by the rules above: no parting band if no enemy can catch them or both sides break off at once; a whole side
        // leaving has it at the range just fought), whatever "fight to the end" or an exemption says (the player's own order); units ashore
        // never move. An aircraft of such a row not yet in the fight turns back (Left: gone home).
        private static bool Decide(List<Unit> all, string player, int round, Sight sight, Func<string, WeaponSpec> spec, Recorder log, bool fightToEnd,
                                   IUnitCatalog catalog, bool airFight, Geometry geo, ViewerOrders orders = null, Dictionary<BattleUnit, DeckLeft> decks = null)
        {
            foreach (Unit unit in all.Where(u => u.Leaving && !u.Down && u.LeavingAt < round).ToList())
                Out(unit, log);
            foreach (Unit unit in all.Where(u => (u.Kind == Kind.Ship || u.Kind == Kind.Submarine) && !u.Down && u.Battle != null))
                unit.Knots = Speed(unit, catalog);
            // A convoy attacked this band scatters: every merchant of its group out (hit this band already).
            // (The one attacked may have gone down with it.)
            var attacked = new HashSet<(string, int)>(all.Where(u => u.Merchant && u.ShotAtBand == round).Select(u => (u.SideId, u.Group)));
            foreach (Unit merchant in In(all, round).Where(u => u.Merchant && !u.Leaving && attacked.Contains((u.SideId, u.Group))).ToList())
                Out(merchant, log);
            // Bingo: home. ((0.26, auto-resolve 10d C) A carrier's aircraft turned round on her deck after it: Rearm, the band it went home in.)
            foreach (Unit aircraft in Alive(all).Where(u => u.Kind == Kind.Aircraft && u.JoinsAt <= round && round >= u.BingoRound).ToList())
            {
                aircraft.Left = true;
                aircraft.LeftBand = round;
                aircraft.Leaving = false;
                log.Log.Event(log.Band, LogEventKind.Left, aircraft.LogId);
            }
            var fresh = new List<Unit>();
            bool[] sideBreak = new bool[2];
            for (int v = 0; v < 2; v++)
            {
                bool ours = v == 0;
                bool held = fightToEnd && ours;
                List<Unit> mine = In(all, round).Where(u => (u.SideId == player) == ours && !u.Leaving).ToList();
                // ((I6) The enemy as it stood after the band: one the other side's decision has just set leaving still counts, whichever side
                // decides first.)
                List<Unit> seen = In(all, round).Where(u => (u.SideId == player) != ours && (!u.Leaving || u.LeavingAt == round) && sight.Sees(ours, u)).ToList();
                void Go(Unit u, bool withSide = false)
                {
                    if (u.Leaving || u.Broke)
                        return;
                    StartLeaving(u, round);
                    u.WithSide = withSide;
                    fresh.Add(u);
                }
                // ((0.26, battle viewer) The player's orders first: they hold whatever "fight to the end" says.)
                if (ours && orders != null && orders.AnyBreakOff)
                {
                    foreach (Unit u in mine.Where(u => u.Kind != Kind.Land && orders.Leaves(RowOf(u))).ToList())
                        Go(u, true);
                    foreach (Unit u in all.Where(u => u.Kind == Kind.Aircraft && u.SideId == player && u.JoinsAt > round && !u.Down && !u.Left && orders.Leaves(RowOf(u))).ToList())
                    {
                        u.Left = true;
                        log.Log.Event(log.Band, LogEventKind.Left, u.LogId);
                    }
                }
                if (held)
                    continue;
                // Fighters outmatched in the air, once the air fight has begun.
                if (airFight)
                {
                    int ownAir = mine.Where(u => u.Kind == Kind.Aircraft).Sum(u => RatingNow(u, catalog).Aaw);
                    int theirAir = seen.Where(u => u.Kind == Kind.Aircraft).Sum(u => RatingNow(u, catalog).Aaw);
                    if (theirAir > 0 && ownAir < OutmatchedShare * theirAir - 1e-9)
                        foreach (Unit fighter in mine.Where(u => Fighter(u, spec)))
                            Go(fighter);
                }
                // Submarines evading.
                foreach (Unit sub in mine.Where(u => u.Kind == Kind.Submarine && !u.Exempt))
                    if (sub.Damage > sub.StartDamage + 1e-9 || sub.FiredBand == round && (sight.Sees(!ours, sub) || TorpedoReach(sub, spec) <= 0))
                        Go(sub);
                // A damaged ship alone.
                foreach (Unit ship in mine.Where(u => u.Kind == Kind.Ship && !u.Merchant && !u.Exempt && u.Capacity > 0))
                    if (ship.Damage >= DamagedAlone * ship.Capacity - 1e-9)
                        Go(ship);
                // (Rule 1) The side's warships together.
                List<Unit> warships = mine.Where(u => (u.Kind == Kind.Ship && !u.Merchant || u.Kind == Kind.Submarine) && !u.Exempt && !u.Leaving).ToList();
                if (warships.Count == 0)
                    continue;
                bool Stays(Unit u) => u.Kind == Kind.Submarine && !sight.Sees(!ours, u) && TorpedoReach(u, spec) > 0;
                string why = SideBreaksWhy(all, player, ours, mine, seen, sight, spec, catalog, geo, round, decks);
                if (why == null)
                {
                    // ((1.0.5, A5: each group for itself) The side fights on: each of the player's side's groups run
                    // by an AI commander (BattleUnit.OwnCount) that has lost HeavyLossShare of its own warships' value breaks off by itself, as
                    // its side would (its parting band, its submarine still unfound with torpedoes staying); the rest fight on.
                    if (ours && EachGroupForItself)
                        foreach (var group in warships.Where(u => u.Battle?.OwnCount == true && u.Battle.TaskForce != null).GroupBy(u => u.Battle.TaskForce.Id).ToList())
                            if (GroupBreaks(all, player, group.Key))
                            {
                                log.Log.GroupsBrokeOff.TryAdd(group.Key, LossesWhy);
                                foreach (Unit u in group.Where(u => !Stays(u)))
                                    Go(u, true);
                            }
                    continue;
                }
                sideBreak[v] = true;
                // ((1.0.5, A5) The groups run by an AI commander among them: why, for the after-battle line.)
                if (ours)
                    foreach (Unit u in warships.Where(u => u.Battle?.OwnCount == true && u.Battle.TaskForce != null))
                        log.Log.GroupsBrokeOff.TryAdd(u.Battle.TaskForce.Id, why);
                foreach (Unit u in warships)
                    if (!Stays(u))
                        Go(u, true);
            }
            // No parting band when both sides break off at once, nor for a leaver no enemy could catch: (an
            // aircraft with something that can hurt it, an undetected submarine with torpedoes after a ship its side holds, a ship or submarine
            // faster than it with something that can hurt it).
            foreach (Unit u in fresh)
            {
                bool ours = u.SideId == player;
                bool both = sideBreak[0] && sideBreak[1];
                bool caught = In(all, round).Any(e => (e.SideId == player) != ours && !e.Leaving
                                                       && (e.Kind == Kind.Aircraft && CanHurt(e, u, spec)
                                                           || e.Kind == Kind.Submarine && !sight.Sees(ours, e) && u.Kind == Kind.Ship && TorpedoReach(e, spec) > 0 && sight.Sees(!ours, u)
                                                           || (e.Kind == Kind.Ship || e.Kind == Kind.Submarine) && e.Knots > u.Knots + 1e-9 && CanHurt(e, u, spec)));
                if (both || !caught)
                    Out(u, log);
            }
            // A whole side leaving: its parting band at the range just fought.
            for (int v = 0; v < 2; v++)
            {
                List<Unit> side = In(all, round).Where(u => (u.SideId == player) == (v == 0) && (!u.Virtual || u.Aloft)).ToList();
                if (side.Count > 0 && side.All(u => u.Leaving) && side.Any(u => u.LeavingAt == round))
                    return true;
            }
            return false;
        }

        // ((Units 0.9.2) Whether a side's warships would break off together after the band `round` as things stand
        // when asked: Decide's rule 1 (SideBreaks) on the same lists, not when "fight to the end" holds the side or it has no warship free to
        // leave. A reading of the rule, not a certainty: the band's fire may still change it (losses on either side, magazines spent). (The
        // massing hold's test that its target will still be there: WeaponExchange.cs, Stays.)
        private static bool WouldBreakOff(List<Unit> all, string player, bool ours, int round, Sight sight, Func<string, WeaponSpec> spec,
                                          IUnitCatalog catalog, Geometry geo, bool fightToEnd, Dictionary<BattleUnit, DeckLeft> decks = null)
        {
            if (fightToEnd && ours)
                return false;
            List<Unit> mine = In(all, round).Where(u => (u.SideId == player) == ours && !u.Leaving).ToList();
            if (!mine.Any(u => (u.Kind == Kind.Ship && !u.Merchant || u.Kind == Kind.Submarine) && !u.Exempt))
                return false;
            List<Unit> seen = In(all, round).Where(u => (u.SideId == player) != ours && (!u.Leaving || u.LeavingAt == round) && sight.Sees(ours, u)).ToList();
            return SideBreaks(all, player, ours, mine, seen, sight, spec, catalog, geo, round, decks);
        }

        // (Rule 1) Whether a side's warships break off together.
        private static bool SideBreaks(List<Unit> all, string player, bool ours, List<Unit> mine, List<Unit> seen, Sight sight, Func<string, WeaponSpec> spec,
                                       IUnitCatalog catalog, Geometry geo, int round, Dictionary<BattleUnit, DeckLeft> decks = null) =>
            SideBreaksWhy(all, player, ours, mine, seen, sight, spec, catalog, geo, round, decks) != null;

        // ((1.0.5, A5) The tests' switch for "each group for itself" (AlliedBreakOffTests turn it off to see the battle as before); always on in
        // the game.)
        internal static bool EachGroupForItself = true;

        // ((1.0.5, A5) The after-battle line's words for each of rule 1's tests (ExchangeLog.GroupsBrokeOff).)
        internal const string OutmatchedWhy = "outmatched", LossesWhy = "after heavy losses", NothingLeftWhy = "with nothing left to fight with", ConvoyGoneWhy = "its convoy gone";

        // ((1.0.5, A5: each group for itself) The heavy-losses count for one group of the player's side run by an AI commander
        // (BattleUnit.OwnCount, task force `groupId`): it has lost HeavyLossShare of its own warships' value as the battle began (sunk, and the
        // damage taken this battle on those afloat), the same sum as its side's (HeavyLosses).
        private static bool GroupBreaks(List<Unit> all, string player, int groupId) =>
            HeavyLosses(all.Where(u => u.SideId == player && !u.Virtual && (u.Kind == Kind.Ship && !u.Merchant || u.Kind == Kind.Submarine)
                                       && u.Battle?.OwnCount == true && u.Battle.TaskForce?.Id == groupId).ToList());

        // Heavy losses of these warships: HeavyLossShare of their value as the battle began, sunk, and the damage taken this battle on those afloat.
        private static bool HeavyLosses(List<Unit> warships)
        {
            double start = warships.Sum(u => u.Value);
            double lost = warships.Sum(u => u.Down ? u.Value : u.Capacity > 0 ? u.Value * Math.Min(1, Math.Max(0, (u.Damage - u.StartDamage) / u.Capacity)) : 0);
            return start > 0 && lost >= HeavyLossShare * start - 1e-9;
        }

        // (Rule 1) Which of rule 1's tests breaks a side's warships off together (its words: OutmatchedWhy...), null: none.
        private static string SideBreaksWhy(List<Unit> all, string player, bool ours, List<Unit> mine, List<Unit> seen, Sight sight, Func<string, WeaponSpec> spec,
                                            IUnitCatalog catalog, Geometry geo, int round, Dictionary<BattleUnit, DeckLeft> decks = null)
        {
            // Badly outmatched: each side in the categories the other presents (the enemy as seen; our submarines only if it found them).
            bool theyAir = seen.Any(u => u.Kind == Kind.Aircraft), theySurface = seen.Any(u => u.Surface), theySubs = seen.Any(u => u.Kind == Kind.Submarine);
            bool weAir = mine.Any(u => u.Kind == Kind.Aircraft), weSurface = mine.Any(u => u.Surface), weSubs = mine.Any(u => u.Kind == Kind.Submarine && sight.Sees(!ours, u));
            int own = mine.Sum(u => Against(RatingNow(u, catalog), theyAir, theySurface, theySubs));
            int theirs = seen.Sum(u => Against(RatingNow(u, catalog), weAir, weSurface, weSubs));
            // ((0.26, auto-resolve 10d C; the Midway's A-6Es "never came back": her side counted only her hull once her wave was home, broke off
            // as outmatched, and a carrier that broke off flies nothing more) And her carrier's aircraft due back from rearming or rearmed on her
            // deck for her next wave, by their full load (WingAboard).
            own += WingAboard(all, player, ours, catalog, decks).Sum(r => Against(r, theyAir, theySurface, theySubs));
            // (Only once the side is in the fight: InTheFight.)
            if (theirs > 0 && own < OutmatchedShare * theirs - 1e-9 && InTheFight(all, player, ours, seen, spec, geo, round))
                return OutmatchedWhy;
            // Heavy losses: of its warships' value as the battle began.
            if (HeavyLosses(all.Where(u => (u.SideId == player) == ours && !u.Virtual && (u.Kind == Kind.Ship && !u.Merchant || u.Kind == Kind.Submarine)).ToList()))
                return LossesWhy;
            // Nothing left that can hurt what it sees, unless an unfound enemy submarine able to catch it hunts it (rule 3c).
            if (seen.Count > 0 && !mine.Any(u => seen.Any(t => CanHurt(u, t, spec)))
                && !In(all, round).Any(s => s.Kind == Kind.Submarine && (s.SideId == player) != ours && !sight.Sees(ours, s) && (!s.Leaving || s.LeavingAt == round)
                                            && mine.Any(t => sight.Sees(!ours, t) && CanChase(s, t, all, geo, spec))))
                return NothingLeftWhy;
            // A convoy's side: once none of its merchants is left in the fight, its escorts' work is done. ((Rework N3: lane traffic
            // costs the pool only, not the result) Not a lane's traffic drawn into the battle, Convoy.LaneKey: its merchants gone end no one's fight.)
            bool Guarded(Unit u) => (u.SideId == player) == ours && u.Merchant && !u.Virtual && u.Battle?.TaskForce?.Convoy?.LaneKey == null;
            if (all.Any(Guarded) && !all.Any(u => Guarded(u) && !u.Down && !u.Broke))
                return ConvoyGoneWhy;
            return null;
        }
    }
}
