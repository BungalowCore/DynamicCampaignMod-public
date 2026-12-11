using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The enemy carriers' air in a battle (0.24.3: before, a carrier did not try to intercept and sent a
        // scout only once) --------------------------------------------------------------------------------------------------------
        // The game lets the mod launch from a deck during a battle and give the aircraft their waypoints (ObjectBase.FlightDeckLaunchUnit
        // with a LaunchTaskParameters whose _waypoints Spawn.onExit gives the aircraft as it leaves the deck: the game's own AI launches
        // its CAP and MPA the same way, AI.CheckMPALaunch), and to order an aircraft to attack a contact as the player's attack does
        // (Order.setOrder, Type.Attack: an engage task, which the aircraft's MoveToEngage state flies at the target while it is beyond
        // shot range). So:
        // - searches (WatchCarrierSearches): an enemy carrier that sent a pair at the battle's start (BattlePlan.Searches: its side held
        //   no contact on our groups then) sends a new pair from its deck every CarrierSearch.EveryMinutes of battle time, as long as its
        //   side's plotting table holds no live track on any of our groups, each on another bearing off the believed one
        //   (CarrierSearch.FanDeg), with the aircraft its deck holds now (CarrierSearch.Pick). They are the deck's own aircraft as any
        //   other launched from it (WatchWings); out and back like the pair at the start. A launch the game refuses is tried again later;
        // - fighters (WatchCarrierFighters): every CarrierFightersEverySeconds, an aircraft of ours its side's table holds identified
        //   (a live track) within CarrierInterceptNm of an enemy carrier is the target of that carrier's airborne fighters (aircraft
        //   homed on it with air-to-air missiles aboard, not its search pairs, not one going home or short of fuel or weapons), one
        //   target to a pair (a leader and its wingmen), the nearest to the pair not already taken. A pair whose target is gone, lost or
        //   beyond CarrierInterceptNm is let go: its attack called off if it is still the mod's, so that the game's own CAP carries on;
        //   one the game itself has engaged with something else is left to it.
        // Never fails the battle (CarrierSearchPart, CarrierFightersPart, logged once each); without the game's members (GameFacts.CarrierAir) the game's own carrier AI.
        public const double CarrierInterceptNm = 100;
        private const float CarrierFightersEverySeconds = 30, CarrierSearchLookSeconds = 10, CarrierSearchRetrySeconds = 300, StartPairsNoticedSeconds = 30;

        // One enemy carrier searching: its start pair's plan (the believed position), when its last pair went out (battle seconds), how
        // many have gone (the start's counts), when a launch the game refused is tried again.
        private sealed class SearchingCarrier
        {
            public BattleUnit Carrier;
            public WingSearch First;
            public float LastAt, RetryAt;
            public int Pairs = 1;
            public bool Told;
        }

        private static Dictionary<string, SearchingCarrier> _searching;
        private static float _searchLookAt, _fightersLookAt;
        // The instance ids of the aircraft that are search pairs: the pairs written at the start, the ones launched from a deck since.
        private static readonly HashSet<int> SearchAircraft = new HashSet<int>();
        // How many of the start pairs are noted per carrier (by campaign tag), and whether that was told in the log.
        private static readonly Dictionary<string, int> StartNoted = new Dictionary<string, int>();
        private static bool StartTold;
        // The launch parameters handed to the game for a search pair, to find the aircraft they become on the deck's tasks.
        private static readonly List<(LaunchTaskParameters Ltp, string CarrierTag)> SearchLaunches = new List<(LaunchTaskParameters, string)>();
        // The fighters the mod has given a target (by instance id): the target, and the carrier they fly from.
        private static readonly Dictionary<int, (ObjectBase Fighter, ObjectBase Target, string CarrierTag)> Ordered = new Dictionary<int, (ObjectBase, ObjectBase, string)>();
        // The orders told in the log (a fighter and its target, once: the game turning it away and the mod ordering it again is not told each time).
        private static readonly HashSet<(int Fighter, int Target)> OrderTold = new HashSet<(int, int)>();

        private static void ResetCarrierAir()
        {
            _searching = null;
            _searchLookAt = _fightersLookAt = 0;
            SearchAircraft.Clear();
            StartNoted.Clear();
            StartTold = false;
            SearchLaunches.Clear();
            Ordered.Clear();
            OrderTold.Clear();
        }

        // The enemy carriers the mod sends search pairs from: those that sent one at the start.
        private static Dictionary<string, SearchingCarrier> SearchingCarriers()
        {
            var found = new Dictionary<string, SearchingCarrier>();
            if (Plan == null || CampaignSession.Sim == null)
                return found;
            foreach (WingSearch first in Plan.Searches)
                if (!found.ContainsKey(first.CarrierTag) && Plan.Units.FirstOrDefault(u => u.Tag == first.CarrierTag) is BattleUnit carrier)
                    found[first.CarrierTag] = new SearchingCarrier { Carrier = carrier, First = first, Pairs = first.Written ? 1 : 0,
                        // (A carrier that wrote none: a pair as soon as it loses us.)
                        LastAt = first.Written ? _startTime : _startTime - (float)CarrierSearch.EveryMinutes * 60 };
            return found;
        }

        // The carriers of the battle's enemy as the game has them, by campaign tag.
        // ((Allied battle AI, package 2) The enemy's alone, on purpose: the 0.24.3 search pairs and carrier fighters below are the
        // classic battle's and the released air's stand-ins for the ENEMY's carriers against our aircraft (Plan.Searches holds the
        // enemy's pairs alone, the fighters' targets are "ours"). An allied carrier has the air commander (BattleSession.AirOps, by its
        // key) while it runs and the game's own carrier AI when it does not; it has no start pair and needs no stand-in.)
        private static Dictionary<string, ObjectBase> EnemyDecks()
        {
            var decks = new Dictionary<string, ObjectBase>();
            if (Plan == null)
                return decks;
            HashSet<string> tags = Carriers().Where(c => c.Value.SideId == Plan.Engagement.EnemySideId).Select(c => c.Key).ToHashSet();
            foreach (ObjectBase ship in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (ship != null && !ship.IsDestroyed && !string.IsNullOrEmpty(ship._campaignTag) && tags.Contains(ship._campaignTag) && ship._obp?._flightDeck != null)
                    decks[ship._campaignTag] = ship;
            return decks;
        }

        // At each look: the pairs written at the start noted (in the battle's first StartPairsNoticedSeconds: untagged aircraft homed on an
        // enemy carrier that are in the air, and no more than the pairs written for it, those of the start pairs' type first), the pairs launched
        // since found on the decks' tasks. (0.24.3: the game's AI readies its CAP on the deck at the start, homed on the carrier and
        // listed with the rest; those were marked as search aircraft for good and never ordered to intercept.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteSearchAircraft()
        {
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            if (MissionTime - _startTime < StartPairsNoticedSeconds)
            {
                foreach (var carrier in Plan.Searches.Where(s => s.Written).GroupBy(s => s.CarrierTag))
                {
                    int limit = carrier.Sum(s => s.Count);
                    HashSet<string> types = carrier.Select(s => s.UnitIni).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    StartNoted.TryGetValue(carrier.Key, out int noted);
                    if (noted >= limit)
                        continue;
                    var candidates = objects._listOfAllAircraftObjects
                        .Where(a => a != null && !a.IsDestroyed && a is Aircraft { _isInFlight: true } && string.IsNullOrEmpty(a._flightDeckState) && string.IsNullOrEmpty(a._campaignTag)
                                    && a._homeBase != null && a._homeBase._campaignTag == carrier.Key && !SearchAircraft.Contains(a.GetInstanceID()))
                        .OrderBy(a => types.Contains(a._obp?._objectIniName ?? "") ? 0 : 1).ToList();
                    foreach (ObjectBase aircraft in candidates.Take(limit - noted))
                    {
                        SearchAircraft.Add(aircraft.GetInstanceID());
                        noted++;
                    }
                    StartNoted[carrier.Key] = noted;
                }
            }
            else if (!StartTold)
            {
                StartTold = true;
                foreach (var carrier in Plan.Searches.Where(s => s.Written).GroupBy(s => s.CarrierTag))
                {
                    StartNoted.TryGetValue(carrier.Key, out int noted);
                    Plugin.Log.LogInfo($"Carrier search: {carrier.Key} start pair noted: {noted} aircraft in the air of the {carrier.Sum(s => s.Count)} written ({string.Join(", ", carrier.Select(s => s.UnitIni).Distinct())}); "
                                       + "any other aircraft of that carrier is a fighter the intercept may order.");
                }
            }
            if (SearchLaunches.Count == 0)
                return;
            foreach (ObjectBase ship in EnemyDecks().Values)
            {
                FlightDeck deck = ship._obp._flightDeck;
                foreach (FlightDeckTask task in deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd))
                    if (task != null && task._ltp != null && task.Vehicle != null && SearchLaunches.Any(l => l.Ltp == task._ltp))
                        SearchAircraft.Add(task.Vehicle.GetInstanceID());
            }
        }

        // Whether the carrier's side holds a live track on any of our groups in the battle: its plotting table has one of our ships,
        // submarines or aircraft (campaign units of the plan), gone stale or not (Vehicle.IsDormant: the game's own "Track stale").
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ContactHeld(ObjectBase carrier, Dictionary<string, ObjectBase> ours)
        {
            foreach (ObjectBase unit in ours.Values)
            {
                Vehicle track = unit.GetMapVehicle(carrier._taskforce);
                if (track != null && !track.IsDormant.Value)
                    return true;
            }
            return false;
        }

        // Our campaign units afloat and aloft, by tag.
        private static Dictionary<string, ObjectBase> OurGroups()
        {
            var tags = new HashSet<string>(Plan.Units.Where(u => u.SideId == Plan.Engagement.PlayerSideId
                                                                  && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Aircraft))
                                               .Select(u => u.Tag));
            var found = new Dictionary<string, ObjectBase>();
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            foreach (ObjectBase unit in objects._listOfAllUnits.Concat(objects._listOfAllAircraftObjects))
                if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && tags.Contains(unit._campaignTag) && !found.ContainsKey(unit._campaignTag))
                    found[unit._campaignTag] = unit;
            return found;
        }

        // Item 11: a new search pair every CarrierSearch.EveryMinutes while the carrier's side holds no contact.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchCarrierSearches()
        {
            if (Plan == null || _startTime < 0 || !_loadDone || Plan.Searches.Count == 0 || CampaignSession.Sim == null)
                return;
            NoteSearchAircraft();
            // ((0.25, Battle AI overhaul, package C) With the battle AI's air operations on, its searches are the commander's
            // (AirCommander.Scout, BattleSession.AirOps): no pair from here, so none launched twice. The start pairs are still noted above,
            // searchers to the commander too.)
            if (AirOpsOn || MissionTime < _searchLookAt)
                return;
            _searchLookAt = MissionTime + CarrierSearchLookSeconds;
            _searching = _searching ?? SearchingCarriers();
            if (_searching.Count == 0)
                return;
            Dictionary<string, ObjectBase> decks = EnemyDecks();
            Dictionary<string, ObjectBase> ours = null;
            foreach (SearchingCarrier watch in _searching.Values)
            {
                if (MissionTime < watch.RetryAt || !decks.TryGetValue(watch.Carrier.Tag, out ObjectBase ship)
                    || !CarrierSearch.Due((MissionTime - watch.LastAt) / 60.0, contactHeld: false))
                    continue;
                ours = ours ?? OurGroups();
                if (!CarrierSearch.Due((MissionTime - watch.LastAt) / 60.0, ContactHeld(ship, ours)))
                    continue;
                LaunchPair(watch, ship);
            }
        }

        // A pair from the deck: the type and loadout CarrierSearch.Pick takes from what it holds now, out on the next bearing of the fan and
        // back, the game's launch of each given its waypoints. Refused (nothing able aboard, the game won't launch), it is tried again
        // after CarrierSearchRetrySeconds; the first refusal told.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LaunchPair(SearchingCarrier watch, ObjectBase ship)
        {
            Core.Data.IUnitCatalog catalog = CampaignSession.Sim.Catalog;
            FlightDeck deck = ship._obp._flightDeck;
            string name = watch.Carrier.Hull?.Name ?? watch.Carrier.Tag;
            // ((Package L2) Its radar helicopters too (a Ka-25T, a LAMPS: CarrierSearch.Pick ranks them after the fixed-wing searchers, before
            // the fighters).)
            List<(string Type, int Count)> aboard = deck._vehiclesOnBoard
                .Where(v => v != null && (v._objectType == ObjectBase.ObjectType.Aircraft || v._objectType == ObjectBase.ObjectType.Helicopter) && v.Numbers > 0)
                .Select(v => (v._fileName, v.Numbers)).ToList();
            void Refused(string why)
            {
                watch.RetryAt = MissionTime + CarrierSearchRetrySeconds;
                if (!watch.Told)
                    Plugin.Log.LogInfo($"Carrier search: {name} sends no pair now ({why}); tried again every {CarrierSearchRetrySeconds / 60:0} min.");
                watch.Told = true;
            }
            if (!(CarrierSearch.Pick(catalog, aboard) is var (type, loadout, count)))
            {
                Refused("no aircraft aboard able to search");
                return;
            }
            Core.Data.AircraftSpec aircraft = catalog.Aircraft(type);
            double range = aircraft.RangeNm(aircraft.Loadout(loadout));
            GeoPoint at = GameGeo.FromGame(ship._geoPosition._latitude, ship._geoPosition._longitude);
            double fan = CarrierSearch.FanDeg(watch.Pairs);
            List<GeoPoint> way = CarrierSearch.Way(at, watch.First.Believed, range, fan);
            double height = (aircraft.Helicopter ? CarrierSearch.HeloAltitudeFt : CarrierSearch.AltitudeFt) * FeetToHeight;
            int launched = 0;
            for (int i = 0; i < count; i++)
            {
                var ltp = new LaunchTaskParameters();
                foreach (GeoPoint p in way)
                    ltp._waypoints.Add(new GeoPosition(p.Lat, GeoPoint.Lon180(p.Lon), height));
                if (!ship.FlightDeckLaunchUnit(type, ltp, loadout, requireExactLoadout: true))
                    break;
                SearchLaunches.Add((ltp, watch.Carrier.Tag));
                launched++;
            }
            if (launched == 0)
            {
                Refused($"the game would not launch a {type} in {loadout}");
                return;
            }
            watch.Pairs++;
            watch.LastAt = MissionTime;
            watch.Told = false;
            Plugin.Log.LogInfo($"Carrier search: {name} (no contact on us) launches {launched} {type} ({loadout}) as pair {watch.Pairs} of the battle, bearing {GeoPoint.BearingDeg(at, way[0]):0} deg "
                               + $"({fan:+0;-0;0} off the believed one), {GeoPoint.DistanceNm(at, way[0]):0} nm out, {(MissionTime - _startTime) / 60:0} min into the battle.");
        }

        // Item 12: the carriers' fighters on our aircraft their side has identified within CarrierInterceptNm.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchCarrierFighters()
        {
            // ((0.25, Battle AI overhaul, package C) With the battle AI's air operations on, its fighters' intercepts are the commander's
            // (AirCommander.Intercepts, BattleSession.AirOps), of fields and carriers alike: never two orders on one fighter.)
            if (Plan == null || _startTime < 0 || !_loadDone || MissionTime < _fightersLookAt || AirOpsOn)
                return;
            _fightersLookAt = MissionTime + CarrierFightersEverySeconds;
            Dictionary<string, ObjectBase> decks = EnemyDecks();
            if (decks.Count == 0)
                return;
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            List<ObjectBase> flying = objects._listOfAllAircraftObjects.Where(a => a != null && !a.IsDestroyed && a is Aircraft { _isInFlight: true }).ToList();
            // ((Allied battle AI, package 1) Ours: the player's aircraft and the allies', the enemy's fighters go for either.)
            List<ObjectBase> ours = flying.Where(a => Ours(a._taskforce)).ToList();
            foreach (var (tag, ship) in decks)
            {
                // Our aircraft this carrier's side holds identified (a live track), near enough.
                var targets = new List<(ObjectBase Target, double Nm)>();
                foreach (ObjectBase target in ours)
                {
                    Vehicle track = target.GetMapVehicle(ship._taskforce);
                    double nm = NmBetween(ship._geoPosition, target._geoPosition);
                    if (track != null && track.Identified.Value && !track.IsDormant.Value && nm <= CarrierInterceptNm)
                        targets.Add((target, nm));
                }
                // Its fighters up: homed on it, air-to-air missiles aboard, not a search pair, not heading home or out of fuel or weapons.
                List<ObjectBase> fighters = flying.Where(f => f._homeBase == ship && !SearchAircraft.Contains(f.GetInstanceID()) && Fighting(f)).ToList();
                // Let go those whose target is no longer one: gone, lost, beyond the range, or the fighter itself gone home, short of fuel or
                // weapons, or given another order by the game; its attack order called off if it is still the mod's (the game's own, with
                // its tasks, as it calls off an attack: CeaseFire), so that the game's CAP carries on.
                foreach (var entry in Ordered.Where(o => o.Value.CarrierTag == tag).ToList())
                {
                    var (fighter, given, _) = entry.Value;
                    bool mine = !fighter.IsDestroyed && AttackOn(fighter, given);
                    bool keeps = mine && !given.IsDestroyed && fighters.Contains(fighter) && targets.Any(t => t.Target == given);
                    if (keeps)
                        continue;
                    Ordered.Remove(entry.Key);
                    if (fighter.IsDestroyed)
                        continue;
                    string why = targets.Count == 0 ? $"no aircraft of ours identified within {CarrierInterceptNm:0} nm"
                        : !fighters.Contains(fighter) ? "it is going home, or short of fuel or weapons"
                        : !mine ? "the game has turned it to something else"
                        : "that target is gone, lost or too far";
                    if (mine)
                        fighter.CeaseFire(report: false, clearOrder: true, formationCheck: false);
                    Plugin.Log.LogInfo($"Carrier air: {NameOf(ship)}'s {NameOf(fighter)} let go of {NameOf(given)} ({why}).");
                }
                if (targets.Count == 0 || fighters.Count == 0)
                    continue;
                // One target to a pair (a leader and its wingmen): a pair holding one keeps it; the others take the nearest not taken.
                var taken = new HashSet<ObjectBase>(Ordered.Values.Where(o => o.CarrierTag == tag).Select(o => o.Target));
                var pairs = fighters.GroupBy(f => FliesOn(f).GetInstanceID()).ToList();
                foreach (var pair in pairs.OrderBy(p => targets.Min(t => NmBetween(p.First()._geoPosition, t.Target._geoPosition))))
                {
                    List<ObjectBase> members = pair.ToList();
                    // Busy with something the game gave it (its own target, an engagement of its own): left to it.
                    if (members.Any(f => !Ordered.ContainsKey(f.GetInstanceID()) && (f._ai._objectToDestroy != null || f._currentEngageTasks.Count > 0)))
                        continue;
                    ObjectBase given = members.Select(f => Ordered.TryGetValue(f.GetInstanceID(), out var o) ? o.Target : null).FirstOrDefault(t => t != null && !t.IsDestroyed);
                    ObjectBase target = given ?? targets.Where(t => !taken.Contains(t.Target)).OrderBy(t => NmBetween(members[0]._geoPosition, t.Target._geoPosition)).Select(t => t.Target).FirstOrDefault()
                                        ?? targets.OrderBy(t => NmBetween(members[0]._geoPosition, t.Target._geoPosition)).First().Target;
                    taken.Add(target);
                    var ordered = new List<ObjectBase>();
                    foreach (ObjectBase f in members)
                    {
                        // Already on it with its task standing (or aligning a weapon on it): left; else ordered, or ordered again once the game has
                        // dropped its engage task before it came in range.
                        bool standing = Ordered.ContainsKey(f.GetInstanceID()) && AttackOn(f, target) && (f._currentEngageTasks.Count > 0 || f.Aligning);
                        if (standing)
                            continue;
                        if (!AttackOrder(f, target))
                            continue;
                        Ordered[f.GetInstanceID()] = (f, target, tag);
                        // (The game dropping the task and the mod ordering it again is not told each time.)
                        if (OrderTold.Add((f.GetInstanceID(), target.GetInstanceID())))
                            ordered.Add(f);
                    }
                    if (ordered.Count > 0)
                        Plugin.Log.LogInfo($"Carrier air: {NameOf(ship)} orders {ordered.Count} fighter(s) ({string.Join(", ", ordered.Select(f => f._obp?._objectIniName ?? "?").Distinct())}) "
                                           + $"to attack {NameOf(target)}, identified {targets.First(t => t.Target == target).Nm:0} nm from it; {(MissionTime - _startTime) / 60:0} min into the battle.");
                }
            }
        }

        // The game's attack order on an aircraft, as the player's gives it (Order.setOrder, Type.Attack: an engage task with the ammunition
        // selected, which the aircraft's MoveToEngage state flies at the target while it is beyond shot range, and its AI fires from range):
        // the game's own pick of ammunition for the target (ObjectBase.GetDefaultAmmunitionForEngage). False when it has none for it or the
        // game does not take the order. The aircraft's AI target (AI._objectToDestroy) is left alone: the game drops a chase of a target far
        // beyond range that the aircraft is not closing on (AI.ShouldAbandonAirChase) before its engage task is made, which a fighter turned
        // away from the target at the moment of the order would be.
        // ((Allied battle AI, package 2) The one way the mod orders an aircraft to attack a unit (the commander's intercepts, its CAP's
        // wingmen, its ASW aircraft on a submarine, the 0.24.3 carrier fighters): the last guard here, MayEngage (never an order on a
        // unit that is not of a side hostile to the aircraft's; without an allied side it refuses nothing).)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool AttackOrder(ObjectBase fighter, ObjectBase target)
        {
            if (!MayEngage(fighter, target, "an attack order"))
                return false;
            string ammunition = fighter.GetDefaultAmmunitionForEngage(target, ignoreSituationalRestrictions: true);
            if (string.IsNullOrEmpty(ammunition) || ammunition == "none")
                return false;
            fighter._selectedAmmunitionForEngage = ammunition;
            fighter.setOrder(Order.Type.Attack, target, displayOrderText: false);
            return AttackOn(fighter, target);
        }

        // Whether the aircraft's order is to attack `target`.
        private static bool AttackOn(ObjectBase fighter, ObjectBase target) =>
            fighter.CurrentOrder.Value is Order order && order.OrderType == Order.Type.Attack && order.TargetUnit == target;

        // A fighter the carrier's side may order: an aircraft with air-to-air missiles, flying, not on its way home, nor leaving, landing or
        // launching (the game's own states for bingo fuel, no weapons left and return to base; a deck state), nor sent home by the mod.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Fighting(ObjectBase fighter)
        {
            if (!AirToAir(fighter) || !string.IsNullOrEmpty(fighter._flightDeckState) || fighter.CurrentOrder.Value?.OrderType == Order.Type.ReturnToBase)
                return false;
            string state = fighter.StateMachine?.CurrentStateName;
            if (state == "BingoFuel" || state == "Winchester" || state == "ReturnToBase" || state == "Destroyed")
                return false;
            return string.IsNullOrEmpty(fighter._campaignTag) || !GoingHome.Contains(fighter._campaignTag);
        }

        private static string NameOf(ObjectBase unit) => unit.getUIDAndName();
    }
}
