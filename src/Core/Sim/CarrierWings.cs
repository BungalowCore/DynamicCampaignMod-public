using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Carrier air wings (0.22: carrier air wings had been free, immortal and unlimited; now lost
    // aircraft on carriers stay lost, the carrier replenishes its wing at a depot with a separate button, aircraft
    // on carriers are kept apart from the planes at airbases, ordnance is drawn from the carrier's magazine, the air wing's
    // rating counts in auto-resolve, and carriers are priced by tier):
    // - a carrier (the Carrier or CVS role, with an air group: Tracked) keeps its own wing (Hull.Wing), apart from the
    //   squadrons at airfields: its aircraft by type, from its hull's air group (campaign.json airWings, a named ship's own:
    //   Midway's F-4s); null while whole (a carrier in an older save has its full wing);
    // - battles take their losses off it (Lose): auto-resolved (AutoResolve.Outcome.AirWingLost) and played (BattleSession: the
    //   wing's aircraft found destroyed), through Battles.Apply; a played battle gives the carrier only the aircraft it has
    //   left (Lines: its wing's lines cut down, written as the mission's CustomAirGroup; 0.23: an enemy CVS with fixed-wing
    //   aircraft its wing whole too, striking with what it has, FliesJets);
    // - its aircraft arm from its magazine as the game's flight deck does (ShipSpec.Deck: ammunition points, and accountable
    //   rounds by category): in auto-resolve each aircraft aloft draws its loadout (Cost; one the magazine can't arm stays
    //   aboard), and what it didn't fire comes back unless it is shot down (a WingDraw, through Battles.Apply: Draw); a played
    //   battle starts with what the magazine holds (DeckKeys) and reads back what was used; in a friendly port (or from a
    //   replenishment ship, Sim/Replenishment) it refills from the stocks (Refill: the accountable rounds from their weapons'
    //   supply class, the points from the classes of the wing's other weapons as its loadouts carry them);
    // - in port at a depot of its side the wing is made whole again at ReplaceShare of the catalogue price of each aircraft (the
    //   0.22 N3: replacing an aircraft costs 15% of its unit cost; the whole price before) (Replenish: the
    //   base screen's and the task force panel's Replace lost aircraft, Replenish air wing before 0.22; points per aircraft, the AI's too).
    //   An aircraft the side's catalogue doesn't list costs its value (Scoring.AircraftValue). ((Rework P2: the AI no longer
    //   builds ships or aircraft) The AI's carriers no longer pay for theirs (UpdateAi went): one short goes home to a supplied depot of
    //   its side (CanRefillWing: the AI's test for sending it home) and the game master refills it there (Cast.RefillWings,
    //   through RefillsAt);
    // - its wing's rating, from the aircraft aboard (Rating: AutoResolve.AirWingRating), counts in auto-resolve's ratings and
    //   in the AI's group strength (Commander.Strength).
    internal sealed class CarrierWings
    {
        // A magazine refills from empty in RefillHours in port (a ship's bunkers' time: Logistics.RefuelHours), its accountable
        // rounds StoresPerHour of each category an hour.
        public const double RefillHours = Logistics.RefuelHours;
        public const int StoresPerHour = 12;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Shipyards _shipyards;

        public CarrierWings(CampaignState state, IUnitCatalog catalog, Shipyards shipyards)
        {
            _state = state;
            _catalog = catalog;
            _shipyards = shipyards;
        }

        // --- What a carrier has ----------------------------------------------------------------------------------

        // A hull whose wing is kept: a carrier (the Carrier or CVS role) with an air group. (A destroyer's helicopter is not:
        // it comes back whole, as before.)
        public static bool Tracked(ShipSpec spec, Hull hull) =>
            hull != null && (spec.HasRole("Carrier") || spec.HasRole("CVS")) && Full(spec, hull).Any(g => g.Count > 0);

        // Its whole wing: its hull's air group (ShipSpec.AirGroupOf).
        public static List<(string Aircraft, int Count)> Full(ShipSpec spec, Hull hull) => spec.AirGroupOf(hull?.Variant, hull?.Name);

        // The aircraft aboard now, by type (every type of its whole wing, none left: 0).
        public static List<(string Aircraft, int Count)> Aboard(ShipSpec spec, Hull hull) =>
            Full(spec, hull).Select(g => (g.Aircraft, hull?.Wing != null && hull.Wing.Aircraft.TryGetValue(g.Aircraft, out int n) ? Math.Max(0, Math.Min(g.Count, n)) : g.Count)).ToList();

        // (0.23: the carrier groups had launched only helicopters; partial strikes allowed) A CVS whose air group
        // has fixed-wing aircraft (a Kiev's Yak-38s, however many are left; not a Moskva, which carries helicopters only): the
        // enemy's leads its group in battle (Battles.BattleOrder) and strikes with what it has (Game/Battle/MissionWriter: its wing
        // written, whole too, with the game's AllowPartialAirstrikes).
        public static bool FliesJets(IUnitCatalog catalog, ShipSpec spec, Hull hull) =>
            spec != null && spec.HasRole("CVS") && Full(spec, hull).Any(g => g.Count > 0 && catalog.Aircraft(g.Aircraft) is AircraftSpec a && !a.Helicopter);

        // How many aircraft its deck lacks (0.24: the deck's shortfall, the aircraft aloft from it included, Aloft; Lost is what it has
        // lost). Lines, Tidy, Rating and a played battle's deck go by this and Aboard.
        public static int Missing(ShipSpec spec, Hull hull) => hull?.Wing == null ? 0 : Full(spec, hull).Sum(g => g.Count) - Aboard(spec, hull).Sum(g => g.Count);

        // (0.24, carrier flights on the map; F13) The aircraft of a type (none given: all) aloft from its deck: its
        // flights flying and its flights arming (Flight and PendingFlight.CarrierHullId). Aboard + Aloft + Lost == Full, by type.
        // ((Rework C3) And her aircraft ashore, diverted by her closed deck: on their way (Flight.DetachedFromHullId) or
        // at the field in her wing's detachment (Squadron.DetachedFromHullId: its airframes, flying or arming from there too). They are
        // hers, not lost: nothing replaces them at a depot; they fly back aboard, WeatherEffects.Rejoin.)
        public static int AloftOf(CampaignState state, Hull hull, string type = null) =>
            hull == null || state == null ? 0
            : state.Flights.Where(f => (f.CarrierHullId == hull.Id || f.CarrierHullId == 0 && f.DetachedFromHullId == hull.Id) && (type == null || f.UnitIni == type)).Sum(f => f.Airframes.Count)
              + state.PendingFlights.Where(p => p.CarrierHullId == hull.Id && (type == null || p.UnitIni == type)).Sum(p => p.Airframes.Count)
              + state.Squadrons.Where(q => q.DetachedFromHullId == hull.Id).Sum(q => q.Airframes.Count(a => type == null || a.UnitIni == type));

        // The aircraft its wing has lost for good (shot down, out of fuel, sunk with a flight): what the deck lacks that isn't aloft.
        // What "Replace lost aircraft" replaces, the AI's wing-short and the alert after a battle go by it, never by Missing: aircraft
        // that are only airborne aren't lost.
        public static int Lost(CampaignState state, ShipSpec spec, Hull hull) => Math.Max(0, Missing(spec, hull) - AloftOf(state, hull));

        // The same by type.
        public static int LostOf(CampaignState state, ShipSpec spec, Hull hull, string type)
        {
            int full = Full(spec, hull).Where(g => g.Aircraft == type).Sum(g => g.Count), aboard = Aboard(spec, hull).Where(g => g.Aircraft == type).Sum(g => g.Count);
            return Math.Max(0, full - aboard - AloftOf(state, hull, type));
        }

        // Its magazine when full (null: none, its aircraft arm without counting).
        public static DeckMagazine Capacity(ShipSpec spec, Hull hull) => spec.DeckOf(hull?.Variant);

        // What its magazine holds now: points, and the rounds of a category.
        public static double PointsOf(ShipSpec spec, Hull hull)
        {
            DeckMagazine full = Capacity(spec, hull);
            return full == null ? double.PositiveInfinity : hull?.Wing == null ? full.Points : Math.Max(0, Math.Min(full.Points, hull.Wing.Points));
        }

        public static int StoreOf(ShipSpec spec, Hull hull, string category)
        {
            DeckMagazine full = Capacity(spec, hull);
            int most = full != null && full.Stores.TryGetValue(category ?? "", out int n) ? n : 0;
            return hull?.Wing != null && hull.Wing.Stores.TryGetValue(category ?? "", out int now) ? Math.Max(0, Math.Min(most, now)) : most;
        }

        // ((Audit M04) A plain loop: its lambda cost every ship a closure (Logistics.IsFull, a patrol waiting in port each step).)
        public static bool MagazineFull(ShipSpec spec, Hull hull)
        {
            DeckMagazine full = Capacity(spec, hull);
            if (full == null || hull?.Wing == null)
                return true;
            if (PointsOf(spec, hull) < full.Points - 0.5)
                return false;
            foreach (KeyValuePair<string, int> s in full.Stores)
                if (StoreOf(spec, hull, s.Key) < s.Value)
                    return false;
            return true;
        }

        // The share of its magazine's points it holds (1 with none to count).
        public static double MagazineLevel(ShipSpec spec, Hull hull)
        {
            DeckMagazine full = Capacity(spec, hull);
            return full == null || full.Points <= 0 ? 1 : PointsOf(spec, hull) / full.Points;
        }

        // (0.22, N15, N32) A carrier's wing and magazine in a few words, for a tile or a row:
        // "wing 18/21 · magazine 40 %" (aircraft aboard of its full wing; its magazine's points held), "wing 21/21" with no
        // magazine counted; null for a ship whose wing isn't kept (not a carrier).
        public static string Summary(ShipSpec spec, Hull hull)
        {
            if (spec == null || !Tracked(spec, hull))
                return null;
            int full = Full(spec, hull).Sum(g => g.Count), aboard = Aboard(spec, hull).Sum(g => g.Count);
            return $"wing {aboard}/{full}" + (Capacity(spec, hull) != null ? $" · magazine {MagazineLevel(spec, hull):P0}" : "");
        }

        // (A Kiev's air-dropped torpedoes, an Orel's Ovods, run out before its points) The lowest share it
        // holds of its points and of each accountable category (1 with none to count).
        public static double MagazineLowest(ShipSpec spec, Hull hull)
        {
            DeckMagazine full = Capacity(spec, hull);
            if (full == null)
                return 1;
            return full.Stores.Where(s => s.Value > 0).Select(s => (double)StoreOf(spec, hull, s.Key) / s.Value)
                .Concat(new[] { MagazineLevel(spec, hull) }).Min();
        }

        // Its wing, made from the whole one the first time it changes.
        public static CarrierWing WingOf(ShipSpec spec, Hull hull)
        {
            if (hull.Wing != null)
                return hull.Wing;
            DeckMagazine full = Capacity(spec, hull);
            var wing = new CarrierWing { Points = full?.Points ?? 0 };
            foreach (var (type, count) in Full(spec, hull))
                wing.Aircraft[type] = count;
            foreach (var store in full?.Stores ?? new Dictionary<string, int>())
                wing.Stores[store.Key] = store.Value;
            return hull.Wing = wing;
        }

        // (0.25: the air wing kept at about 50% strength; Constellation the same rule as the Midway, but
        // nearer 40%) A carrier campaign.json starts understrength (its "startingWingStrength", from StateFactory): `share` of each
        // type of her whole wing aboard, rounded (half up), none she flies dropped to 0; her magazine full. The rest is her shortfall
        // (Missing, and Lost: none of it aloft), as any wing short: Replace lost aircraft refills it at a depot at its usual price,
        // her battles fly what she has (Lines), her rating counts what she has (Rating). No loss: nothing is scored or logged (losses
        // are logged only from battles and events, CampaignLogs). Whole (`share` 1), or no wing kept (not Tracked): nothing changes.
        public static void StartShort(ShipSpec spec, Hull hull, double share)
        {
            if (!Tracked(spec, hull) || share >= 1)
                return;
            CarrierWing wing = WingOf(spec, hull);
            foreach (var (type, count) in Full(spec, hull))
                wing.Aircraft[type] = StartCount(count, share);
            Tidy(spec, hull);
        }

        // (Decks and fields) A new carrier of the player's out of the Shipyard (Shipyards.DeliverShip) joins with NewShare of
        // each fixed-wing type of her whole wing aboard, rounded up, never below 1 of a type; (changed) her helicopters all
        // aboard (AircraftSpec.Helicopter); her magazine full. The rest are her open slots (Missing, Lost), filled only by aircraft flown aboard
        // from fields ((1.0.1) lost helicopters no longer: they come back aboard, HelicoptersBack): the player's Replace lost aircraft is gone. The AI's new carriers, and every carrier at the
        // campaign's start, as before (StartShort).
        // ((1.0.3, B6) Now only a carrier ordered in an older save, paid at the old 10 % off: one ordered since comes with the wing bought with
        // her, JoinWith.)
        public const double NewShare = 0.3;

        // ((1.0.3, B6: the air wing set at purchase, not delivery) A new carrier of the player's ordered with her wing
        // (BuildOrder.Wing): each fixed-wing type of her whole wing aboard as ordered (at most her count of it, none of a type not bought), her
        // helicopters all aboard (the 1.0.1 rule), her magazine full; the rest her open slots, filled by aircraft flown aboard from fields as
        // before. What the order holds beyond her wing (her hull's wing not the one previewed when ordered) is returned, type and count, for
        // Shipyards.DeliverShip to give its points back.
        public static List<(string Type, int Count)> JoinWith(IUnitCatalog catalog, ShipSpec spec, Hull hull, IReadOnlyDictionary<string, int> ordered)
        {
            var left = new List<(string, int)>();
            if (!Tracked(spec, hull))
                return left;
            CarrierWing wing = WingOf(spec, hull);
            var taken = new Dictionary<string, int>();
            foreach (var (type, count) in Full(spec, hull))
            {
                if (count <= 0 || taken.ContainsKey(type))
                    continue;
                int n = catalog.Aircraft(type)?.Helicopter == true ? count
                    : ordered != null && ordered.TryGetValue(type, out int want) ? Math.Max(0, Math.Min(count, want)) : 0;
                wing.Aircraft[type] = n;
                taken[type] = n;
            }
            if (ordered != null)
                foreach (var (type, want) in ordered)
                {
                    int over = want - (taken.TryGetValue(type, out int n) ? n : 0);
                    if (over > 0 && catalog.Aircraft(type)?.Helicopter != true)
                        left.Add((type, over));
                }
            Tidy(spec, hull);
            return left;
        }

        public static void JoinShort(IUnitCatalog catalog, ShipSpec spec, Hull hull)
        {
            if (!Tracked(spec, hull))
                return;
            CarrierWing wing = WingOf(spec, hull);
            foreach (var (type, count) in Full(spec, hull))
                wing.Aircraft[type] = count <= 0 ? 0 : catalog.Aircraft(type)?.Helicopter == true ? count : Math.Min(count, Math.Max(1, (int)Math.Ceiling(count * NewShare - 1e-9)));
            Tidy(spec, hull);
        }

        // ((1.0.1: helicopters are always back on every ship) Her helicopters (AircraftSpec.Helicopter)
        // are never lost for good, as a destroyer's never are: each helicopter type back to her whole air group's count, less those aloft from
        // her (AloftOf: still hers). Called after a battle's losses (Battles.ApplyWings) and every step (CarrierAir.Update: a flight lost
        // anywhere else, an older save, a start short), so Missing, Lost and LostOf, the replenish cost and the Replace/Fill lists, AIR OPS and
        // the carriers window, her rating, the AI's CanRefillWing and the allied and game-master refills never count a helicopter as missing,
        // and a decommissioned carrier's helicopters go ashore with her (Aboard). Her fixed-wing aircraft stay as tracked as before. True when
        // any came back.
        public static bool HelicoptersBack(CampaignState state, IUnitCatalog catalog, ShipSpec spec, Hull hull)
        {
            if (hull?.Wing == null || spec == null || catalog == null || !Tracked(spec, hull))
                return false;
            bool back = false;
            foreach (var (type, count) in Full(spec, hull))
            {
                if (count <= 0 || catalog.Aircraft(type)?.Helicopter != true)
                    continue;
                int had = hull.Wing.Aircraft.TryGetValue(type, out int n) ? Math.Max(0, Math.Min(count, n)) : count;
                int target = Math.Max(0, count - AloftOf(state, hull, type));
                if (had < target)
                {
                    hull.Wing.Aircraft[type] = target;
                    back = true;
                }
            }
            if (back)
                Tidy(spec, hull);
            return back;
        }

        // `share` of `count` aircraft of a type, rounded half up, never below 1 of a type she has (nor above `count`).
        public static int StartCount(int count, double share) =>
            count <= 0 ? 0 : Math.Min(count, Math.Max(1, (int)Math.Round(count * share, MidpointRounding.AwayFromZero)));

        // A wing whole again (every aircraft, a full magazine) is forgotten: as a carrier that never fought. (0.24: by the raw counts,
        // Missing: a deck with aircraft aloft is short of them, so it is never taken for whole.)
        public static void Tidy(ShipSpec spec, Hull hull)
        {
            if (hull.Wing != null && Missing(spec, hull) == 0 && MagazineFull(spec, hull))
                hull.Wing = null;
        }

        // ((1.0.1, carrierAir) `n` lost aircraft of a type made good aboard her (the game master's in a supplied port, AI/Cast.RefillWings;
        // an allied AI carrier's one a day at sea, AI/AlliedWar.RefillAlliedWings): her deck's count up. The caller tidies.)
        public static void GiveBack(ShipSpec spec, Hull hull, string type, int n)
        {
            CarrierWing wing = WingOf(spec, hull);
            wing.Aircraft[type] = (wing.Aircraft.TryGetValue(type, out int had) ? had : 0) + n;
        }

        // (0.24, carrier flights on the map) `n` aircraft of a type taken off its deck (to arm, or to launch): the deck's count down.
        // False when it doesn't have them aboard.
        public static bool Take(ShipSpec spec, Hull hull, string type, int n)
        {
            int had = Aboard(spec, hull).Where(g => g.Aircraft == type).Select(g => g.Count).FirstOrDefault();
            if (!Tracked(spec, hull) || n <= 0 || had < n)
                return false;
            WingOf(spec, hull).Aircraft[type] = had - n;
            return true;
        }

        // `n` aircraft of a type back aboard (landed, or an arming stood down), never more than the whole wing has of the type; the
        // inverse of Take. How many it took back.
        public static int Give(ShipSpec spec, Hull hull, string type, int n)
        {
            int full = Full(spec, hull).Where(g => g.Aircraft == type).Sum(g => g.Count);
            int had = Aboard(spec, hull).Where(g => g.Aircraft == type).Select(g => g.Count).FirstOrDefault();
            int back = Math.Max(0, Math.Min(n, full - had));
            if (back > 0)
                WingOf(spec, hull).Aircraft[type] = had + back;
            Tidy(spec, hull);
            return back;
        }

        // What a flight's arming drew from the magazine, or what it didn't fire, back into it (capped at full): the inverse of Draw.
        public static void Return(ShipSpec spec, Hull hull, WingDraw back)
        {
            DeckMagazine full = Capacity(spec, hull);
            if (back == null || !Tracked(spec, hull) || full == null || back.Points <= 0 && back.Stores.Values.All(n => n <= 0))
                return;
            double points = PointsOf(spec, hull);
            var stores = full.Stores.Keys.ToDictionary(k => k, k => StoreOf(spec, hull, k));
            CarrierWing wing = WingOf(spec, hull);
            wing.Points = Math.Min(full.Points, points + Math.Max(0, back.Points));
            foreach (var store in stores)
                wing.Stores[store.Key] = Math.Min(full.Stores[store.Key], store.Value + (back.Stores.TryGetValue(store.Key, out int n) ? Math.Max(0, n) : 0));
            Tidy(spec, hull);
        }

        // Whether its magazine can arm `n` aircraft of a loadout (Cost, CanArm), and what that costs it.
        public static bool CanArmAircraft(IUnitCatalog catalog, ShipSpec spec, Hull hull, LoadoutSpec loadout, int n, out WingDraw cost)
        {
            cost = Cost(catalog, loadout.Weapons.ToDictionary(w => w.Key, w => w.Value * n));
            DeckMagazine full = Capacity(spec, hull);
            return full == null || CanArm(full, PointsOf(spec, hull), full.Stores.Keys.ToDictionary(k => k, k => StoreOf(spec, hull, k)), cost);
        }

        // `n` aircraft of a type lost (shot down, or out of fuel; a carrier sunk takes its wing with it, hull and all). Returns
        // how many it had to lose.
        public static int Lose(ShipSpec spec, Hull hull, string type, int n = 1)
        {
            if (!Tracked(spec, hull) || n <= 0)
                return 0;
            int had = Aboard(spec, hull).Where(g => g.Aircraft == type).Select(g => g.Count).FirstOrDefault();
            if (had <= 0)
                return 0;
            int lost = Math.Min(had, n);
            WingOf(spec, hull).Aircraft[type] = had - lost;
            return lost;
        }

        // What a battle took from its magazine.
        public static void Draw(ShipSpec spec, Hull hull, WingDraw draw)
        {
            if (draw == null || !Tracked(spec, hull) || Capacity(spec, hull) == null || draw.Points <= 0 && draw.Stores.Values.All(n => n <= 0))
                return;
            double points = PointsOf(spec, hull);
            var stores = Capacity(spec, hull).Stores.Keys.ToDictionary(k => k, k => StoreOf(spec, hull, k));
            CarrierWing wing = WingOf(spec, hull);
            wing.Points = Math.Max(0, points - Math.Max(0, draw.Points));
            foreach (var store in stores)
                wing.Stores[store.Key] = Math.Max(0, store.Value - (draw.Stores.TryGetValue(store.Key, out int n) ? Math.Max(0, n) : 0));
        }

        // What weapons cost a magazine: the accountable ones by category, the others their ammunition points.
        public static WingDraw Cost(IUnitCatalog catalog, IEnumerable<KeyValuePair<string, int>> weapons)
        {
            var cost = new WingDraw();
            foreach (var weapon in weapons ?? Enumerable.Empty<KeyValuePair<string, int>>())
            {
                if (weapon.Value <= 0)
                    continue;
                WeaponSpec spec = catalog.Weapon(weapon.Key);
                if (!string.IsNullOrEmpty(spec?.SupplyCategory))
                    cost.Stores[spec.SupplyCategory] = (cost.Stores.TryGetValue(spec.SupplyCategory, out int n) ? n : 0) + weapon.Value;
                else
                    cost.Points += Math.Max(0, spec?.AmmoPoints ?? 0) * weapon.Value;
            }
            return cost;
        }

        // Whether a magazine holding `points` and `stores` can arm `cost` (as the game's flight deck: a loadout needing a category
        // the magazine has none of can't be flown). No magazine: always.
        public static bool CanArm(DeckMagazine full, double points, IReadOnlyDictionary<string, int> stores, WingDraw cost) =>
            full == null || points + 1e-6 >= cost.Points && cost.Stores.All(s => s.Value <= 0 || (stores.TryGetValue(s.Key, out int n) ? n : 0) >= s.Value);

        // Its wing's anti-air, anti-surface and anti-submarine rating alone, on the ships' scale (Data/Ratings.WingRaw): the aircraft
        // aboard aloft at WingShare, each type at its best loadout her magazine can still arm (Armable). (0.26, own ratings: the
        // ammunition rule, a weapon's whole contribution counting while one round is left, in place of 0.22's scaling below a
        // dry level: a loadout counts whole while her magazine arms it, and not once it can't.)
        // (0.25, the same for carriers) `ready`: her armed flights ready on her deck in the battle (BattleUnit.ParkedReady),
        // counted aboard and their load in her magazine (CameIn, ReadyLoad), as she fights once they stand down for an auto-resolve
        // (Battles.StandDownReady): the auto-resolve window's odds, worked out before that, change nothing.
        public static (int Aaw, int Asuw, int Asw) Rating(IUnitCatalog catalog, ShipSpec spec, Hull hull, IEnumerable<ParkedReady> ready = null) =>
            Ratings.ShipScale(Ratings.WingRaw(catalog, CameIn(spec, hull, ready), Armable(catalog, spec, hull, ready)));

        // (0.26, own ratings) The loadouts a carrier's magazine can arm one aircraft with now (CanArm: its points and the rounds of each
        // accountable category, her flights ready on deck's load on top); null (any) for a ship whose wing isn't kept or that has no
        // magazine to count.
        public static Func<LoadoutSpec, bool> Armable(IUnitCatalog catalog, ShipSpec spec, Hull hull, IEnumerable<ParkedReady> ready = null)
        {
            DeckMagazine full = Capacity(spec, hull);
            if (full == null || !Tracked(spec, hull))
                return null;
            WingDraw extra = ready == null ? new WingDraw() : ReadyLoad(catalog, ready);
            double points = PointsOf(spec, hull) + extra.Points;
            var stores = full.Stores.Keys.ToDictionary(k => k, k => StoreOf(spec, hull, k) + (extra.Stores.TryGetValue(k, out int n) ? n : 0));
            return loadout => CanArm(full, points, stores, Cost(catalog, loadout.Weapons));
        }

        // --- A played battle --------------------------------------------------------------------------------------

        // The lines of the wing it flies into a played battle: what the campaign changed (campaign.json airWings, as before),
        // or, its wing short, its lines cut down to the aircraft aboard (AirWings.Reduce: a type with none left has no line);
        // null when the game's own wing is to be flown. (0.23) `whole`: a kept wing's lines while whole too (its hull's, as the game
        // would fly them: an enemy CVS with fixed-wing aircraft, written with the game's AllowPartialAirstrikes, FliesJets).
        // (0.25, the same for carriers) `ready`: her armed flights ready on her deck in the battle (BattleUnit.ParkedReady):
        // aboard in the battle, so her lines are cut down to the aircraft aboard and those (CameIn), never to none of a type she has.
        public static Dictionary<string, string> Lines(ShipSpec spec, Hull hull, bool whole = false, IEnumerable<ParkedReady> ready = null)
        {
            Dictionary<string, string> changed = spec.AirWingLinesOf(hull?.Variant, hull?.Name);
            bool readied = ReadyCounts(ready).Count > 0;
            if (!Tracked(spec, hull) || Missing(spec, hull) == 0 && !readied)
                return changed ?? (whole && Tracked(spec, hull) ? spec.WingLinesOf(hull.Variant, hull.Name) : null);
            Dictionary<string, string> full = spec.WingLinesOf(hull.Variant, hull.Name);
            if (full == null)
                return changed;
            var aboard = new Dictionary<string, int>();
            foreach (var (type, count) in CameIn(spec, hull, ready))
                aboard[type] = count;
            return AirWings.Reduce(full, aboard);
        }

        // (0.25, Battle AI overhaul, package I: wings at their ship's crew) A campaign ship's aircraft
        // that isn't a carrier with a kept wing (a destroyer's or a cruiser's helicopters; Tracked ones are Lines'), as the game's flight
        // deck would load them when the mission sails it as `variant` (MissionWriter: VariantWritten): the variant's own lines when it has
        // CustomAirGroup ones, else the class's [AirGroup] (FlightDeck: a variant without them flies the class's; never the Default
        // variant's, unlike Lines' carriers), the campaign's changes first (a named ship's own). Null: none aboard, or not known (a Random
        // variant of a class whose variants carry their own: the game picks one), when the game's own is flown as before.
        public static Dictionary<string, string> ShipLines(ShipSpec spec, Hull hull, string variant)
        {
            if (spec == null || hull == null || Tracked(spec, hull))
                return null;
            string v = string.IsNullOrEmpty(variant) || variant == "Random" ? null : variant;
            if (hull.Name != null && spec.NamedAirWingLines.TryGetValue(hull.Name, out Dictionary<string, string> named))
                return named;
            Dictionary<string, Dictionary<string, string>> wings = spec.AirWingLines ?? spec.WingLines;
            if (wings == null || v == null && wings.Keys.Any(k => k != ""))
                return null;
            Dictionary<string, string> lines = v != null && wings.TryGetValue(v, out Dictionary<string, string> own) ? own : wings.TryGetValue("", out Dictionary<string, string> group) ? group : null;
            return lines != null && lines.Values.Sum(AirWings.Count) > 0 ? lines : null;
        }

        // (0.25, the same for carriers) The aircraft she brings into a played battle, by type: those aboard and her armed
        // flights ready on her deck (`ready`: BattleUnit.ParkedReady; they are aloft from her deck in the campaign's counts, Take), never
        // more of a type than her whole wing has. What her wing lines are written with (Lines) and what the exit counts her losses
        // from (Game/Battle/BattleSession.Wings: DeckTally.Came).
        public static List<(string Aircraft, int Count)> CameIn(ShipSpec spec, Hull hull, IEnumerable<ParkedReady> ready)
        {
            Dictionary<string, int> extra = ReadyCounts(ready);
            return Aboard(spec, hull).Select(g => (g.Aircraft, Math.Min(Full(spec, hull).Where(f => f.Aircraft == g.Aircraft).Sum(f => f.Count),
                                                                         g.Count + (extra.TryGetValue(g.Aircraft, out int n) ? n : 0)))).ToList();
        }

        private static Dictionary<string, int> ReadyCounts(IEnumerable<ParkedReady> ready)
        {
            var counts = new Dictionary<string, int>();
            foreach (ParkedReady r in ready ?? Enumerable.Empty<ParkedReady>())
                if (r?.UnitIni != null && r.Airframes.Count > 0)
                    counts[r.UnitIni] = (counts.TryGetValue(r.UnitIni, out int n) ? n : 0) + r.Airframes.Count;
            return counts;
        }

        // (0.25, the same for carriers) Her armed flights ready on her deck (`ready`), each under a squadron of her wing
        // lines (`lines`, as Lines writes them: "Squadron6,11|Squadron9,10") with the aircraft for it: the game's ready-up task takes
        // its aircraft from the squadron it names, as many as that squadron has aboard at most (FlightDeck.LoadPreparationTask caps its
        // count at the squadron's Numbers; a squadron it doesn't find, its type's first). The squadrons in their order, a flight shared
        // between two when the first has too few left (two entries, the same flight); with no line for its type, "Default" (the
        // game's first then).
        public static List<ParkedReady> ReadySquadrons(IReadOnlyDictionary<string, string> lines, IEnumerable<ParkedReady> ready)
        {
            var split = new List<ParkedReady>();
            var left = new Dictionary<string, List<(string Name, int[] Left)>>();
            foreach (var line in lines ?? new Dictionary<string, string>())
                left[line.Key] = (line.Value ?? "").Split('|').Select(part => part.Split(','))
                    .Where(f => f.Length > 1 && int.TryParse(f[1].Trim(), out int n) && n > 0)
                    .Select(f => (f[0].Trim(), new[] { int.Parse(f[1].Trim(), CultureInfo.InvariantCulture) })).ToList();
            ParkedReady Part(ParkedReady of, string squadron, IEnumerable<Airframe> airframes)
            {
                var part = new ParkedReady { Pending = of.Pending, UnitIni = of.UnitIni, LoadoutName = of.LoadoutName, Squadron = squadron };
                part.Airframes.AddRange(airframes);
                return part;
            }
            foreach (ParkedReady r in ready ?? Enumerable.Empty<ParkedReady>())
            {
                if (r?.UnitIni == null || r.Airframes.Count == 0)
                    continue;
                if (!left.TryGetValue(r.UnitIni, out var squadrons) || squadrons.Count == 0)
                {
                    split.Add(Part(r, "Default", r.Airframes));
                    continue;
                }
                List<Airframe> rest = r.Airframes.ToList();
                foreach (var (name, room) in squadrons)
                {
                    int k = Math.Min(room[0], rest.Count);
                    if (k <= 0)
                        continue;
                    split.Add(Part(r, name, rest.Take(k)));
                    room[0] -= k;
                    rest = rest.Skip(k).ToList();
                }
                // (More than her lines hold, which Lines never writes: under her first squadron, the game readying as many as it has.)
                if (rest.Count > 0)
                    split.Add(Part(r, squadrons[0].Name, rest));
            }
            return split;
        }

        // (0.25, the same for carriers) What her armed flights ready on her deck carry (`ready`), drawn from her magazine when
        // they were armed (Prepare): their loadouts' cost (Cost), the points rounded up. Put back on top of the magazine her mission is
        // written with (DeckKeys), for their ready-up tasks to take as the mission loads (FlightDeck.createLaunchTask draws a task's
        // loadout from the deck's magazine, none created without enough there: as BattleFields.AddReady for a field's); and counted
        // as hers when what her magazine gave in the battle is read (BattleSession.Wings).
        public static WingDraw ReadyLoad(IUnitCatalog catalog, IEnumerable<ParkedReady> ready)
        {
            var load = new WingDraw();
            foreach (ParkedReady r in ready ?? Enumerable.Empty<ParkedReady>())
                if (r?.UnitIni != null && r.Airframes.Count > 0 && catalog.Aircraft(r.UnitIni) is AircraftSpec spec && spec.Loadouts.Count > 0)
                    load.Add(Cost(catalog, spec.Loadout(r.LoadoutName).Weapons.Select(w => new KeyValuePair<string, int>(w.Key, w.Value * r.Airframes.Count))));
            load.Points = Math.Ceiling(load.Points - 1e-9);
            return load;
        }

        // Its magazine as a mission sets it (the game's own keys: FlightDeck_AmmoCapacity=<now>/<full>, and each accountable
        // category's <name>,<now>/<full>), when it isn't full; none when it is (the game fills it).
        // (0.25, the same for carriers) `ready`: the load of her armed flights ready on her deck (ReadyLoad), on top of what
        // she holds, the full levels raised to hold it (the game's deck takes <now>/<full> as written, LoadFlightDeckMagazine); always
        // written then.
        public static List<(string Key, string Value)> DeckKeys(ShipSpec spec, Hull hull, WingDraw ready = null)
        {
            var keys = new List<(string, string)>();
            DeckMagazine full = Capacity(spec, hull);
            bool readied = ready != null && (ready.Points > 0 || ready.Stores.Values.Any(n => n > 0));
            if (full == null || !Tracked(spec, hull) || MagazineFull(spec, hull) && !readied)
                return keys;
            string F(double v) => Math.Floor(v).ToString("0", CultureInfo.InvariantCulture);
            double now = PointsOf(spec, hull) + (readied ? Math.Max(0, ready.Points) : 0);
            keys.Add(("FlightDeck_AmmoCapacity", $"{F(now)}/{F(Math.Max(full.Points, now))}"));
            int On(string category) => readied && ready.Stores.TryGetValue(category, out int n) ? Math.Max(0, n) : 0;
            List<string> categories = full.Stores.Keys.Concat(readied ? ready.Stores.Where(s => s.Value > 0).Select(s => s.Key) : Enumerable.Empty<string>())
                .Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (categories.Count > 0)
            {
                keys.Add(("FlightDeck_NumberOfAccountableAmmunitionCategories", categories.Count.ToString(CultureInfo.InvariantCulture)));
                for (int i = 0; i < categories.Count; i++)
                {
                    int have = StoreOf(spec, hull, categories[i]) + On(categories[i]);
                    int most = Math.Max(full.Stores.TryGetValue(categories[i], out int n) ? n : 0, have);
                    keys.Add(($"FlightDeck_AccountableAmmunitionCategory_{i + 1}", $"{categories[i]},{have}/{most}"));
                }
            }
            return keys;
        }

        // --- Refilling the magazine -----------------------------------------------------------------------------

        // The supply classes its magazine refills from: each accountable category's (the class of its weapons in the wing's
        // loadouts), and for the points, each class of the wing's other weapons with its share of their points and the points
        // a round of it is worth (as the wing's loadouts carry them, each aircraft type by its count).
        private static (Dictionary<string, (double Share, double PointsPerRound)> Points, Dictionary<string, string> Categories) Mix(IUnitCatalog catalog, ShipSpec spec, Hull hull)
        {
            var points = new Dictionary<string, double>();
            var rounds = new Dictionary<string, double>();
            var categories = new Dictionary<string, string>();
            foreach (var (type, count) in Full(spec, hull))
                foreach (LoadoutSpec loadout in catalog.Aircraft(type).Loadouts)
                    foreach (var weapon in loadout.Weapons.Where(w => w.Value > 0))
                    {
                        WeaponSpec w = catalog.Weapon(weapon.Key);
                        SupplyClass c = SupplyClasses.Of(w, aircraft: true);
                        if (c == SupplyClass.None)
                            continue;
                        string key = SupplyClasses.Key(c);
                        if (!string.IsNullOrEmpty(w.SupplyCategory))
                        {
                            if (!categories.ContainsKey(w.SupplyCategory))
                                categories[w.SupplyCategory] = key;
                            continue;
                        }
                        if (w.AmmoPoints <= 0)
                            continue;
                        points[key] = (points.TryGetValue(key, out double p) ? p : 0) + w.AmmoPoints * weapon.Value * count;
                        rounds[key] = (rounds.TryGetValue(key, out double r) ? r : 0) + weapon.Value * count;
                    }
            double total = points.Values.Sum();
            return (points.Where(p => total > 0 && rounds[p.Key] > 0).ToDictionary(p => p.Key, p => (p.Value / total, p.Value / rounds[p.Key])), categories);
        }

        // What a magazine short of `points` and `stores` (by category) takes to fill, in rounds by supply class (Mix: the points
        // in each class's share at its points a round; a category in its weapons' class). What no class makes up isn't counted:
        // it can't be refilled (it was refilled for nothing).
        private static BaseStock Rounds(IUnitCatalog catalog, ShipSpec spec, Hull hull, double points, IEnumerable<KeyValuePair<string, int>> stores)
        {
            var (mix, categories) = Mix(catalog, spec, hull);
            var rounds = new BaseStock();
            if (points > 0)
                foreach (var entry in mix)
                    rounds.Add(entry.Key, (int)Math.Ceiling(points * entry.Value.Share / entry.Value.PointsPerRound));
            foreach (var store in stores.Where(s => s.Value > 0))
                if (categories.TryGetValue(store.Key, out string supply))
                    rounds.Add(supply, store.Value);
            return rounds;
        }

        // What its magazine lacks, in rounds by supply class (for a port's or a group's needs: AI/AiTask.PortCover).
        public static BaseStock Needs(IUnitCatalog catalog, ShipSpec spec, Hull hull)
        {
            DeckMagazine full = Capacity(spec, hull);
            if (full == null || hull?.Wing == null || !Tracked(spec, hull) || MagazineFull(spec, hull))
                return new BaseStock();
            return Rounds(catalog, spec, hull, full.Points - PointsOf(spec, hull),
                full.Stores.Select(s => new KeyValuePair<string, int>(s.Key, s.Value - StoreOf(spec, hull, s.Key))));
        }

        // (Naval bases held none of the classes a carrier's magazine refills from, only depots did) A whole
        // magazine in rounds by supply class: what a base holds for a carrier based there (Logistics.AddShipStores, its HomeLoads)
        // and for each carrier type its side sails (Logistics.SetUp), so that convoys bring aviation stores to naval bases.
        public static BaseStock WingLoad(IUnitCatalog catalog, ShipSpec spec, Hull hull)
        {
            DeckMagazine full = Capacity(spec, hull);
            return full == null || !Tracked(spec, hull) ? new BaseStock() : Rounds(catalog, spec, hull, full.Points, full.Stores);
        }

        // Whether `stock` holds anything its magazine lacks (only then is a port, or a load, any use to it).
        public static bool CanRefillFrom(IUnitCatalog catalog, ShipSpec spec, Hull hull, BaseStock stock) =>
            stock != null && Needs(catalog, spec, hull).Ammo.Any(n => n.Value > 0 && stock.AmmoOf(n.Key) > 0);

        // An hour's refill of its magazine from `stock` (a port's, or a replenishment ship's load): its points by RefillHours,
        // its accountable rounds StoresPerHour of each, as far as the stock holds the classes they come from (what no class makes
        // up isn't refilled: 0.22). The classes it was short of (Data/SupplyClass keys).
        public static List<string> Refill(IUnitCatalog catalog, ShipSpec spec, Hull hull, BaseStock stock)
        {
            var shortOf = new List<string>();
            DeckMagazine full = Capacity(spec, hull);
            if (full == null || hull?.Wing == null || MagazineFull(spec, hull))
                return shortOf;
            var (mix, categories) = Mix(catalog, spec, hull);
            CarrierWing wing = hull.Wing;
            double now = PointsOf(spec, hull), missing = Math.Min(full.Points - now, full.Points / RefillHours);
            if (missing > 0)
            {
                foreach (var entry in mix)
                {
                    int wanted = (int)Math.Ceiling(missing * entry.Value.Share / entry.Value.PointsPerRound);
                    int take = Math.Min(wanted, stock.AmmoOf(entry.Key));
                    if (take < wanted)
                        shortOf.Add(entry.Key);
                    if (take <= 0)
                        continue;
                    stock.Add(entry.Key, -take);
                    now += take * entry.Value.PointsPerRound;
                }
                wing.Points = Math.Min(full.Points, now);
            }
            foreach (var store in full.Stores)
            {
                int had = StoreOf(spec, hull, store.Key), wanted = Math.Min(StoresPerHour, store.Value - had);
                if (wanted <= 0)
                    continue;
                if (!categories.TryGetValue(store.Key, out string supply))
                    continue;
                int take = Math.Min(wanted, stock.AmmoOf(supply));
                if (take < wanted)
                    shortOf.Add(supply);
                if (take <= 0)
                    continue;
                stock.Add(supply, -take);
                wing.Stores[store.Key] = had + take;
            }
            Tidy(spec, hull);
            return shortOf.Distinct().ToList();
        }

        // Hours until its magazine is full again from `stock` (a port's), at the refill rates: only for what that stock can give
        // (0.22: a port without its classes was promised in 8 hours); 0 when it can give nothing (or none to
        // look at: then at the rates alone).
        public static double HoursToRefill(IUnitCatalog catalog, ShipSpec spec, Hull hull, BaseStock stock = null)
        {
            DeckMagazine full = Capacity(spec, hull);
            if (full == null || hull?.Wing == null || MagazineFull(spec, hull))
                return 0;
            var (mix, categories) = Mix(catalog, spec, hull);
            bool pointsHere = stock == null || mix.Keys.Any(k => stock.AmmoOf(k) > 0);
            double points = full.Points <= 0 || !pointsHere ? 0 : (full.Points - PointsOf(spec, hull)) / (full.Points / RefillHours);
            double stores = full.Stores.Where(s => categories.TryGetValue(s.Key, out string c) && (stock == null || stock.AmmoOf(c) > 0))
                .Select(s => (double)Math.Max(0, s.Value - StoreOf(spec, hull, s.Key)) / StoresPerHour).DefaultIfEmpty(0).Max();
            return Math.Ceiling(Math.Max(points, stores));
        }

        // --- Replenishing the wing --------------------------------------------------------------------------------

        // One aircraft of a type for a side: ReplaceShare of its catalogue entry's price (Shipyards.CostOf), else of its value
        // (0.22, N3: replacing an aircraft costs 15% of its unit cost; a whole wing cost about
        // twelve new carriers, which came with theirs); one point at least. Both sides, the AI's too.
        public const double ReplaceShare = 0.15;

        public int PriceOf(string sideId, string type) => PriceOf(_state, _catalog, sideId, type);

        public static int PriceOf(CampaignState state, IUnitCatalog catalog, string sideId, string type)
        {
            CatalogueEntry entry = state.Definition.catalogue.FirstOrDefault(e => e.side == sideId && e.aircraft && e.unit == type);
            double cost = entry != null && entry.cost > 0 ? entry.cost : Scoring.AircraftValue(catalog.Aircraft(type));
            return Math.Max(1, (int)Math.Round(ReplaceShare * cost));
        }

        // (0.22, N20) Whether a group's carriers can have the aircraft they lost made good: an AI carrier short
        // of its wing goes to a depot only then (AiTask.WingShort), not to shuttle there and back. ((Rework P2: the AI no longer
        // builds ships or aircraft; an enemy carrier short of aircraft goes home as before and is refilled in a
        // supplied port, in place of what CanPayForWing asked of points) Not its points any more: an aircraft lost (not one only aloft, 0.24) and a
        // depot of its side that is supplied (RefillsAt). The refill itself is the game master's (P2's Cast), at such a depot.
        // ((Decks and fields) Never the player's side: his carriers refill only from fields, nothing is bought at a depot, so his
        // commanders don't send a short carrier there (AiTask.NeedsPort, WantsDepot, Commander.Home: they shuttled there and back for ever).)
        // ((Players' side: Moskvas shuttling to Sevastopol for ever in the tutorial) Only where the refill happens: a side the game
        // master runs for, after its takeover (Cast.RefillWings refills nowhere else).)
        public static bool CanRefillWing(CampaignState state, IUnitCatalog catalog, TaskForce taskForce)
        {
            if (state.IsPlayerSide(taskForce.SideId) || !AI.Cast.GameMasterSide(state, taskForce.SideId)
                || !(state.AiSides.TryGetValue(taskForce.SideId, out AI.SideAiState ai) && ai.TakenOver))
                return false;
            bool lost = false;
            foreach (Hull hull in taskForce.Ships)
            {
                ShipSpec spec = catalog.Ship(hull.UnitIni);
                if (!Tracked(spec, hull))
                    continue;
                foreach (var (type, _) in Full(spec, hull))
                    lost |= LostOf(state, spec, hull, type) > 0;
            }
            return lost && state.Definition.bases.Any(b => RefillsAt(state, b, taskForce.SideId));
        }

        // (Rework P2) A depot of the side where an AI carrier's wing is refilled: one it holds and that is supplied, its ship fuel at
        // StarvedFuelShare of its target or more (none set: supplied). (A starved base gets nothing: "its lanes' strain red or its
        // fuel under a quarter of its target": AI/Cast.Starved, both halves; the lanes' read through CampaignState.LanesRed.)
        public const double StarvedFuelShare = 0.25;

        public static bool RefillsAt(CampaignState state, BaseDefinition b, string sideId) =>
            state.IsDepot(b) && state.OwnerOf(b.id) == sideId && !AI.Cast.Starved(state, b);

        // The aircraft a group's carriers lack, and what making them whole costs.
        public (int Aircraft, int Cost) ReplenishCost(TaskForce taskForce)
        {
            int aircraft = 0, cost = 0;
            foreach (Hull hull in taskForce.Ships)
            {
                ShipSpec spec = _catalog.Ship(hull.UnitIni);
                if (!Tracked(spec, hull))
                    continue;
                foreach (var (type, _) in Full(spec, hull))
                {
                    int lost = LostOf(_state, spec, hull, type);
                    aircraft += lost;
                    cost += lost * PriceOf(taskForce.SideId, type);
                }
            }
            return (aircraft, cost);
        }

        // Why a group's carriers can't replenish their wings now (null: they can): in port at a depot of its side, with
        // aircraft lacking and the points for one at least.
        public string ReplenishRefused(TaskForce taskForce)
        {
            if (taskForce == null || !_state.TaskForces.Contains(taskForce))
                return "That group is gone.";
            var (aircraft, cost) = ReplenishCost(taskForce);
            if (aircraft <= 0)
                return $"{taskForce.Name}: its air wings are whole.";
            BaseDefinition port = taskForce.AtSea ? null : _state.Base(taskForce.PortId);
            if (port == null || !_state.IsDepot(port) || _state.OwnerOf(port.id) != taskForce.SideId)
            {
                // (Say where.) The nearest depot of its side.
                BaseDefinition nearest = NearestDepot(taskForce);
                // (0.22, N7: "Replace lost aircraft", Replenish being the replenishment ships'.)
                // (0.25: "missing", not "lost": a carrier may start short of aircraft she never lost, StartShort.)
                return nearest == null ? $"{taskForce.Name}: missing aircraft are replaced in port at a depot, and none is left."
                    : $"{taskForce.Name}: missing aircraft are replaced in port at a depot: the nearest is {nearest.name}, {GeoPoint.DistanceNm(taskForce.Position, _state.Position(nearest)):N0} nm.";
            }
            int cheapest = Lacking(taskForce).Select(x => PriceOf(taskForce.SideId, x.Type)).DefaultIfEmpty(0).Min();
            if (_state.PointsOf(taskForce.SideId) < cheapest)
                return $"Not enough points: {cost} for all {aircraft} aircraft ({cheapest} for one), {_state.PointsOf(taskForce.SideId)} in hand.";
            return null;
        }

        // The depot of its side nearest a group (null: none left).
        public BaseDefinition NearestDepot(TaskForce taskForce) =>
            _shipyards.DepotsOf(taskForce.SideId).OrderBy(d => GeoPoint.DistanceNm(taskForce.Position, _state.Position(d))).FirstOrDefault();

        // Each aircraft a group's carriers lack, by carrier.
        private IEnumerable<(Hull Hull, ShipSpec Spec, string Type)> Lacking(TaskForce taskForce)
        {
            foreach (Hull hull in taskForce.Ships)
            {
                ShipSpec spec = _catalog.Ship(hull.UnitIni);
                if (!Tracked(spec, hull))
                    continue;
                foreach (var (type, _) in Full(spec, hull).OrderByDescending(g => g.Count))
                    for (int i = 0, lost = LostOf(_state, spec, hull, type); i < lost; i++)
                        yield return (hull, spec, type);
            }
        }

        // Its carriers' wings made whole again, as far as the side's points go (each aircraft at PriceOf; the most numerous
        // types first): null when done (told), else why not.
        public string Replenish(TaskForce taskForce)
        {
            if (ReplenishRefused(taskForce) is string refused)
                return refused;
            int paid = 0;
            var bought = new Dictionary<string, int>();
            int lacking = 0;
            foreach (var (hull, spec, type) in Lacking(taskForce).ToList())
            {
                lacking++;
                int price = PriceOf(taskForce.SideId, type);
                if (_state.PointsOf(taskForce.SideId) < price)
                    continue;
                _state.Points[taskForce.SideId] = _state.PointsOf(taskForce.SideId) - price;
                paid += price;
                CarrierWing wing = WingOf(spec, hull);
                wing.Aircraft[type] = (wing.Aircraft.TryGetValue(type, out int n) ? n : 0) + 1;
                bought[type] = (bought.TryGetValue(type, out int b) ? b : 0) + 1;
            }
            foreach (Hull hull in taskForce.Ships)
                if (hull.Wing != null)
                    Tidy(_catalog.Ship(hull.UnitIni), hull);
            int count = bought.Values.Sum();
            string what = string.Join(", ", bought.OrderByDescending(b => b.Value).Select(b => $"{b.Value} {_catalog.DisplayName(b.Key)}"));
            _state.Tell(taskForce.SideId, $"{taskForce.Name}: missing aircraft replaced at {_state.Base(taskForce.PortId).name}, {what} ({paid} points)"
                                          + (count < lacking ? $"; {lacking - count} more when there are the points." : "."),
                MessageKind.Air, MessageLevel.Notice, taskForce.Position, taskForce.Id);
            return null;
        }
    }
}
