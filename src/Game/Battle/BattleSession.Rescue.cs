using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    // (Rework SAR: SAR rewards in battle) The game's own search and rescue, read for the campaign (Core/Sim/Rescues
    // credits it after the battle). The game's code (0.8.7):
    // - the totals are the game's: each pick-up adds its people to the rescuer's Taskforce._survivorsResqued. The task forces are
    //   made anew with every mission load (SceneCreator: new Taskforce for the player, the enemy and the neutrals; a debrief's Restart too) and
    //   their count starts at the mission ini's "SurvivorsResqued", which only the game's own in-mission saves write (SaveLoadManager), never
    //   our missions (MissionWriter): so the count as the battle is left is the battle's, from 0. Each side's total is the sum of its task
    //   forces' (ReadRescues: the player's Taskforce; the enemy's and its second's). Our watch's own sum differing from it is logged once: the
    //   game's wins;
    // - where rafts come from: a sinking ship's Compartments.SpawnLifeRafts queues 1-12 rafts by displacement, each made by SpawnSingleLifeRaft
    //   (ObjectsManager.createShip of one of its _lifeRafts inis: all_life_raft, all_life_raft_open) in the ship's own Taskforce; an ejected
    //   pilot is a Bomb (ammunition/all_pilot.ini) whose SpawnLifeRaft, on hitting the water, makes all_life_raft_single in the pilot's
    //   Taskforce, its _launchPlatform the aircraft it left. Nothing on the raft remembers what it came from: the spawns are watched (Patches/
    //   RaftRescuePatch: RaftSpawning around those two methods, RaftCreated after createShip) and each raft made meanwhile is noted with its
    //   origin (RaftOrigins: the ship's or aircraft's object id, its crew's, and its campaign tag and ini, aircrew or not). A raft whose spawn
    //   wasn't seen (none should be: every raft of the battle is spawned in it) is a crew of its own, its ini telling aircrew (the single raft)
    //   from a ship's survivors and its Taskforce its side, with no origin (so no commander can be taken from it);
    // - the pick-up: ObjectBase.CheckForRaftPickUp (private, every update of a unit not destroyed; itself gated every _raftPickUpInterval s)
    //   moves the people of the first raft within 0.3 nm of a ship or surfaced submarine (0.15 nm of a helicopter or aircraft below ~75 ft), at
    //   13 kn or less, to it (a helicopter's free cabin at most), and destroys the emptied raft. Its Prefix (BeforePickUp) looks only when the
    //   game's own gate is open (checked first) and the unit could pick up at all: the rafts in reach and their people, the Taskforce's count;
    //   its Postfix (AfterPickUp), when the count rose, finds the raft that lost people (the game takes the first in reach in its list: the
    //   first of ours that lost some) and records the pick-up (Pickups: Core/State/RaftPickup) with whose raft it was and whose the rescuer (the
    //   player's Taskforce or an enemy's; a neutral's raft is not counted), the rescuer's campaign tag (an air wing's helicopter: its ship's,
    //   _homeBase), its crew and origin, and whether it was made under fire (an enemy unit afloat or in the air, not sinking nor a raft, or an
    //   enemy weapon in flight, not a parachuted pilot nor a dropped fuel tank, within Rescues.UnderFireNm of the rescuer);
    // - as the battle is left (ReadRescues, a readback of its own): the totals, the pick-ups and every raft of either side still holding people.
    // Any failure leaves it out for the battle (RescuePart, logged once; RescueFailed from the patches): the game's rescue goes on.
    internal static partial class BattleSession
    {
        private const string RescuePart = "the battle's search and rescue (life rafts picked up, read for the campaign)";

        private sealed class RaftOrigin
        {
            public int Id;
            public string Tag, Ini;
            public bool Aircrew;
        }

        // What a unit's pick-up check found before the game's own ran (BeforePickUp): its Taskforce's count of survivors rescued and the rafts in
        // reach with their people.
        internal sealed class PickupLook
        {
            public int Before;
            public readonly List<(ObjectBase Raft, int People)> Near = new List<(ObjectBase, int)>();
        }

        private static readonly Dictionary<ObjectBase, RaftOrigin> RaftOrigins = new Dictionary<ObjectBase, RaftOrigin>();
        private static readonly List<RaftPickup> Pickups = new List<RaftPickup>();
        // ((1.0.1 package 5, item 14) The survivors of neutral rafts (merchants, fishing boats,
        // airliners: neither side's taskforce) each side picked up in the battle: the game counts them in its own total, which pays the rescue
        // (Rescues.TotalOf); handed on with it as the battle is left (BattleExit.Readback.NeutralRescued*), taken off there, so they earn no points, promotion or citation.)
        internal static int NeutralPickedOurs => _neutralPickedOurs;
        internal static int NeutralPickedTheirs => _neutralPickedTheirs;
        private static int _neutralPickedOurs, _neutralPickedTheirs;
        private static RaftOrigin _raftSpawning;
        // (The feature's game members there, and whether the watch has failed, cached for the battle: the patches' gate touches no game member
        // and hashes no string, ResetRescues.)
        private static bool _rescueMembers, _rescueFailed;
        private static AccessTools.FieldRef<ObjectBase, double> _raftPickUpTime;

        // (The game's reach for a pick-up, 0.3 nm for a ship, 0.15 nm in the air, in its units of 27.56 to the nm; a little more, so a raft the
        // game takes is always among those looked at.)
        private const float RaftReachShip = 0.3f * 27.559496f * 1.2f, RaftReachAir = 0.15f * 27.559496f * 1.2f, RaftSpeedKnots = 13f;

        private static void ResetRescues()
        {
            RaftOrigins.Clear();
            Pickups.Clear();
            _neutralPickedOurs = _neutralPickedTheirs = 0;
            _raftSpawning = null;
            _rescueMembers = GameFacts.Has(GameFacts.Rescue);
            _rescueFailed = false;
        }

        // (Patches/RaftRescuePatch's gate: no game member touched) A campaign battle on, the watch not failed in it, its members there.
        internal static bool RescueOn => _rescueMembers && !_rescueFailed && Active;

        // (Patches/RaftRescuePatch) A failure in a hook: the watch left out for the battle, logged once.
        internal static void RescueFailed(Exception e)
        {
            _rescueFailed = true;
            Failed(RescuePart, e);
        }

        // A raft about to be spawned by `from` (a sinking ship, or the aircraft a pilot left: `aircrew`), until RaftSpawnDone.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void RaftSpawning(ObjectBase from, bool aircrew) =>
            _raftSpawning = new RaftOrigin
            {
                Id = ReferenceEquals(from, null) ? 0 : from.GetInstanceID(),
                Tag = ReferenceEquals(from, null) || string.IsNullOrEmpty(from._campaignTag) ? null : from._campaignTag,
                Ini = ReferenceEquals(from, null) ? null : from._obp?._objectIniName,
                Aircrew = aircrew,
            };

        internal static void RaftSpawnDone() => _raftSpawning = null;

        // A ship made by the game (ObjectsManager.createShip): while a raft is being spawned, that raft, with its origin.
        internal static void RaftCreated(Vessel vessel)
        {
            if (_raftSpawning != null && !ReferenceEquals(vessel, null))
                RaftOrigins[vessel] = _raftSpawning;
        }

        // Before a unit's own pick-up check: null unless the game's gate is open (looked at first), the unit may pick up (allowed, slow enough,
        // of a side of the battle) and a raft is in reach.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static PickupLook BeforePickUp(ObjectBase unit)
        {
            if (ReferenceEquals(unit, null))
                return null;
            _raftPickUpTime ??= AccessTools.FieldRefAccess<ObjectBase, double>("_raftPickUpTime");
            if (GameTime.missionElapsedTime < _raftPickUpTime(unit))
                return null;
            if (!unit.RaftPickUpAllowed.Value || unit._velocityInKnots > RaftSpeedKnots || !InBattle(unit._taskforce))
                return null;
            List<ObjectBase> rafts = Singleton<ObjectsManager>.Instance._listOfAllRafts;
            if (rafts.Count == 0)
                return null;
            float reach = unit is Vessel || unit is Submarine ? RaftReachShip : RaftReachAir;
            UnityEngine.Vector3 at = unit.transform.position;
            PickupLook look = null;
            foreach (ObjectBase raft in rafts)
            {
                if (ReferenceEquals(raft, null) || raft.IsDestroyed)
                    continue;
                UnityEngine.Vector3 p = raft.transform.position;
                p.y = at.y;
                if ((p - at).magnitude > reach)
                    continue;
                look ??= new PickupLook { Before = unit._taskforce._survivorsResqued };
                look.Near.Add((raft, raft._obp.CurrentTransportedOnBoard.Value));
            }
            return look;
        }

        // After it: when its Taskforce's count rose, the raft that lost people, recorded.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void AfterPickUp(ObjectBase unit, PickupLook look)
        {
            if (unit._taskforce._survivorsResqued - look.Before <= 0)
                return;
            foreach (var (raft, before) in look.Near)
            {
                int now = raft._obp.CurrentTransportedOnBoard.Value;
                if (now >= before)
                    continue;
                NotePickup(unit, raft, before - now);
                return;
            }
        }

        private static void NotePickup(ObjectBase rescuer, ObjectBase raft, int people)
        {
            Taskforce raftSide = raft._taskforce;
            if (!InBattle(raftSide))
            {
                // ((Item 14) A neutral raft: counted by who picked it up, to come off the game's total.)
                if (InBattle(rescuer._taskforce))
                {
                    if (Ours(rescuer._taskforce))
                        _neutralPickedOurs += people;
                    else
                        _neutralPickedTheirs += people;
                    Plugin.Log.LogInfo($"Battle: {rescuer._obp?._objectIniName} ({(Ours(rescuer._taskforce) ? "ours" : "the enemy's")}) picked up {people} from a neutral raft ({raft._obp?._objectIniName}): no reward.");
                }
                return;
            }
            // ((Allied battle AI, package 1) Ours: the player's taskforce or the allies' (Ours, BattleSession.Sides). An allied ship's rafts
            // are made in its own taskforce, and an ally's pick-up counts on its own: both our campaign side's.)
            bool rescuerOurs = Ours(rescuer._taskforce), raftOurs = Ours(raftSide);
            RaftOrigins.TryGetValue(raft, out RaftOrigin origin);
            string ini = raft._obp._objectIniName;
            bool underFire = UnderFire(rescuer, rescuerOurs);
            var pickup = new RaftPickup
            {
                RaftId = raft.GetInstanceID(), CrewId = origin != null && origin.Id != 0 ? origin.Id : raft.GetInstanceID(), RaftIni = ini, People = people,
                RaftOurs = raftOurs, RescuerOurs = rescuerOurs, RescuerTag = RescuerTag(rescuer), OriginTag = origin?.Tag, OriginIni = origin?.Ini,
                Aircrew = origin?.Aircrew ?? Rescues.IsAircrewRaft(ini), UnderFire = underFire,
            };
            Pickups.Add(pickup);
            Plugin.Log.LogInfo($"Battle: {rescuer._obp?._objectIniName} ({(rescuerOurs ? "ours" : "the enemy's")}{(pickup.RescuerTag != null ? $", {pickup.RescuerTag}" : "")}) picked up {people} "
                               + $"from {(raftOurs ? "our" : "an enemy")} raft ({ini}, {(pickup.Aircrew ? "aircrew" : "ship's survivors")}"
                               + $"{(origin == null ? ", its origin not seen" : $", from {origin.Ini}{(origin.Tag != null ? $" {origin.Tag}" : "")}")}){(underFire ? ", under fire" : "")}.");
        }

        // The rescuer's campaign tag: its own, else (an air wing's helicopter) its home ship's; null for neither.
        private static string RescuerTag(ObjectBase rescuer)
        {
            if (!string.IsNullOrEmpty(rescuer._campaignTag))
                return rescuer._campaignTag;
            ObjectBase home = rescuer._homeBase;
            return !ReferenceEquals(home, null) && !string.IsNullOrEmpty(home._campaignTag) ? home._campaignTag : null;
        }

        // (A pick-up under fire, defined simply) An enemy weapon in flight (not a parachuted pilot, Paratrooper, nor
        // a dropped fuel tank), or an enemy unit afloat or in the air (not sinking, not a raft), within Rescues.UnderFireNm of the rescuer.
        private static bool UnderFire(ObjectBase rescuer, bool ours)
        {
            bool Hostile(Taskforce side) => side != null && (ours ? Enemy(side) : Ours(side));
            GeoPosition at = rescuer._geoPosition;
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            foreach (WeaponBase weapon in objects._listOfAllWeapons)
            {
                if (ReferenceEquals(weapon, null) || weapon.IsDestroyed || !Hostile(weapon._taskforce)
                    || weapon._ap != null && (weapon._ap._subType == Ammunition.Type.Paratrooper || weapon._ap._subType == Ammunition.Type.Fueltank))
                    continue;
                if (NmBetween(at, weapon._geoPosition) <= Rescues.UnderFireNm)
                    return true;
            }
            foreach (ObjectBase unit in objects._listOfAllUnits)
            {
                if (ReferenceEquals(unit, null) || unit.IsDestroyed || !Hostile(unit._taskforce) || unit._obp == null
                    || unit._obp._unitRoles.Contains(ObjectBaseParameters.UnitRoles.LifeRaft) || unit.Compartments != null && unit.Compartments._isSinking)
                    continue;
                if (NmBetween(at, unit._geoPosition) <= Rescues.UnderFireNm)
                    return true;
            }
            return false;
        }

        // (Leaving the battle) Each side's total as the game counts it (its task forces made with this mission: their counts are the battle's),
        // the pick-ups made, and the rafts of either side still holding people. Our watch's sum against the game's, logged when they differ (the
        // game's total wins).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (List<RaftPickup> Pickups, List<RaftAdrift> Adrift, int? Ours, int? Theirs) ReadRescues()
        {
            int Since(Taskforce side) => side == null ? 0 : Math.Max(0, side._survivorsResqued);
            // ((Allied battle AI, package 1) Our side's total: the player's taskforce's and the allies'.)
            int ours = Since(Globals._playerTaskforce) + Since(AlliedSide()), theirs = Since(Globals._enemyTaskforce);
            // ((Item 14) The game's totals count every raft: the neutral survivors in them go into the readback (NeutralRescued), taken off
            // where the totals are paid (Core/Sim/Rescues.TotalOf); our watch's sum below compared without them.)
            if (_neutralPickedOurs + _neutralPickedTheirs > 0)
                Plugin.Log.LogInfo($"Leaving the battle: {_neutralPickedOurs} neutral survivors picked up by us and {_neutralPickedTheirs} by the enemy: no reward for them.");
            var adrift = new List<RaftAdrift>();
            foreach (ObjectBase raft in Singleton<ObjectsManager>.Instance._listOfAllRafts.ToList())
            {
                if (ReferenceEquals(raft, null) || raft.IsDestroyed || !InBattle(raft._taskforce))
                    continue;
                int people = raft._obp.CurrentTransportedOnBoard.Value;
                if (people <= 0)
                    continue;
                RaftOrigins.TryGetValue(raft, out RaftOrigin origin);
                string ini = raft._obp._objectIniName;
                adrift.Add(new RaftAdrift
                {
                    RaftId = raft.GetInstanceID(), CrewId = origin != null && origin.Id != 0 ? origin.Id : raft.GetInstanceID(), RaftIni = ini, People = people,
                    Ours = Ours(raft._taskforce), OriginTag = origin?.Tag, OriginIni = origin?.Ini, Aircrew = origin?.Aircrew ?? Rescues.IsAircrewRaft(ini),
                });
            }
            int watchedOurs = Pickups.Where(p => p.RescuerOurs).Sum(p => p.People), watchedTheirs = Pickups.Where(p => !p.RescuerOurs).Sum(p => p.People);
            if (watchedOurs != ours - _neutralPickedOurs || watchedTheirs != theirs - _neutralPickedTheirs)
                Plugin.Log.LogInfo($"Leaving the battle: the game counts {ours} survivors picked up by us and {theirs} by the enemy, our watch {watchedOurs} and {watchedTheirs}: "
                                   + "the game's totals are paid.");
            if (ours + theirs + Pickups.Count + adrift.Count > 0)
                Plugin.Log.LogInfo($"Leaving the battle: {ours} survivors picked up by us, {theirs} by the enemy ({Pickups.Count} pick-ups watched, {Pickups.Count(p => p.UnderFire)} under fire, "
                                   + $"{Pickups.Count(p => p.OriginIni == null)} of rafts whose origin wasn't seen); {adrift.Count} rafts adrift "
                                   + $"({adrift.Where(r => r.Ours).Sum(r => r.People)} of ours, {adrift.Where(r => !r.Ours).Sum(r => r.People)} of the enemy's).");
            return (new List<RaftPickup>(Pickups), adrift, ours, theirs);
        }
    }
}
