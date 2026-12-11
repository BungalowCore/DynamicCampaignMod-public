using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The campaign's raids at their points (Core/BattleAI/RaidWatch) ------------------------------------
        // Each AI raid's strikers (BattleFuel.Raids, as CheckStrikes sends them home) read at the air commander's look, a flight at a time, and its orders carried out: its radars
        // through the scouts' lever (ScoutRadarOrder, held on), its shot as a carrier strike's datum shot (an engage task at a position, the player's bearing-only attack:
        // ObjectBase.InsertEngageTask(ammo, null, position, rounds)), home by the mod's own sending. Under the air commander's lever: a failure there hands the air back.
        private static readonly Dictionary<string, List<ObjectBase>> RaidAircraft = new Dictionary<string, List<ObjectBase>>();
        private static bool _raidsFailed;
        // (StationPlacing.FreeSlot: each AEW aircraft's station slot, PlaceAirStations.)
        private static readonly Dictionary<ObjectBase, int> AewSlots = new Dictionary<ObjectBase, int>();

        // A failure here leaves the raids to the game's AI for the battle, logged once; never the air commander's whole lever.
        private static void RaidPart(Action part, string what)
        {
            if (_raidsFailed)
                return;
            try
            {
                part();
            }
            catch (Exception e)
            {
                _raidsFailed = true;
                Plugin.Log.LogWarning($"Battle AI: the raids' {what} failed ({e}); they are left to the game's AI for this battle.");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadRaids(string side, BattlePicture picture)
        {
            if (!(CampaignSession.Sim is CampaignSim sim))
                return;
            // (Not kept: CheckStrikes makes and tells of its own.)
            Dictionary<string, RaidMember> raids = _raids ?? BattleFuel.Raids(sim.State, Plan);
            foreach (IGrouping<string, BattleUnit> flight in Plan.Units
                         // ((Allied battle AI, package 2) Its own raids (Commands). The campaign's raids are the ENEMY's alone (BattleFuel.Raids:
                         // the enemy AI's strike tasks), so the allied key finds none here: an allied strike flight flies its game mission
                         // type under the game's AI and goes home at its bingo, as every campaign flight does.)
                         // ((1.0.1 package 7) BattleFuel.Raids now holds the allied strikes too, for CheckStrikes' Winchester only: not watched here.)
                         .Where(u => Commands(side, u) && !u.Allied && u.Kind == BattleUnitKind.Aircraft && raids.TryGetValue(u.Tag, out RaidMember member) && member.Striker).GroupBy(FlightKey))
            {
                List<ObjectBase> up = flight.Select(u => AirObjects.TryGetValue(u.Tag, out ObjectBase aircraft) ? aircraft : null).Where(a => (object)a != null && !a.IsDestroyed).ToList();
                if (up.Count == 0)
                {
                    RaidAircraft.Remove(flight.Key);
                    continue;
                }
                RaidAircraft[flight.Key] = up;
                ObjectBase leader = FliesOn(up[0]);
                BattleUnit first = flight.First();
                var aboard = new Dictionary<string, int>();
                foreach (ObjectBase aircraft in up)
                    foreach (KeyValuePair<string, int> rounds in Count(aircraft))
                        aboard[rounds.Key] = (aboard.TryGetValue(rounds.Key, out int had) ? had : 0) + rounds.Value;
                WeaponPicture missile = RaidWatch.MissileOf(sim.Catalog, aboard, atBase: first.RaidBase != null);
                var raid = new RaidPicture
                {
                    Key = flight.Key, Name = first.GroupName ?? flight.Key, Nation = first.Nation, Leader = GameGeo.FromGame(leader._geoPosition._latitude, leader._geoPosition._longitude),
                    Waypoint = first.Waypoint, Base = first.RaidBase, Loitering = leader.StateMachine?.CurrentStateName == "Loitering", Busy = up.Any(a => a._currentEngageTasks.Count > 0 || a.Aligning),
                    Leaving = GoingOut(leader), Missile = missile, Missiles = missile?.Rounds ?? 0,
                };
                // (The group it was sent at, its tracks on it first.)
                raid.TargetKeys.UnionWith(BattleFuel.RaidTargets(Plan, first, raids[first.Tag]));
                foreach (ObjectBase aircraft in up)
                    if (aircraft._obp != null && aircraft._obp._airSearchRadars.Concat(aircraft._obp._surfaceSearchRadars).Any(r => r != null && !r.Inoperable.Value) && !RadarOnNow(aircraft))
                        raid.RadarsOff.Add((AirKey(aircraft), aircraft._obp._objectIniName));
                // (Going home, however it was sent: the radars the raid's point put on, silent again, no longer held on against the game's AI.)
                if (raid.Leaving)
                    foreach (ObjectBase aircraft in up)
                        if (ScoutRadarHeld.TryGetValue(aircraft.GetInstanceID(), out var held) && held.On)
                            ScoutRadarHeld[aircraft.GetInstanceID()] = (aircraft, false);
                picture.Raids.Add(raid);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FireRaidDatum(RaidDatumOrder shot, string at)
        {
            if (!RaidAircraft.TryGetValue(shot.RaidKey, out List<ObjectBase> up))
            {
                Plugin.Log.LogInfo(at + shot.Describe() + ": the raid is gone.");
                return;
            }
            Vector3 aim = Utils.longLatToLocalV3(GameGeo.Position(shot.Aim), Globals._currentCenterTile);
            aim.y = 0;
            int fired = 0, shooters = 0;
            foreach (ObjectBase aircraft in up.Where(a => (object)a != null && !a.IsDestroyed && a is Aircraft { _isInFlight: true }))
            {
                // (The salvo's size in all (shot.Rounds; 0: all aboard), the first aircraft first.)
                int aboard = aircraft.getAmmunitionAmountByName(shot.Ammo);
                int rounds = shot.Rounds > 0 ? Math.Min(aboard, shot.Rounds - fired) : aboard;
                if (rounds <= 0 || aircraft.InsertEngageTask(shot.Ammo, null, aim, rounds) == null)
                    continue;
                fired += rounds;
                shooters++;
            }
            Plugin.Log.LogInfo(at + shot.Describe() + $": {fired} away from {shooters} aircraft.");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SendRaidHome(RaidHomeOrder home, string at)
        {
            if (!RaidAircraft.TryGetValue(home.RaidKey, out List<ObjectBase> up) || !CanSendHome())
            {
                Plugin.Log.LogInfo(at + home.Describe() + ": not sent (the raid is gone, or the mod can't send it).");
                return;
            }
            List<ObjectBase> flying = up.Where(a => (object)a != null && !a.IsDestroyed).ToList();
            // (Those still holding a shot at their datum cease fire first, as a carrier strike's do.)
            foreach (ObjectBase aircraft in flying.Where(a => a._currentEngageTasks.Count > 0 || a.Aligning))
                aircraft.CeaseFire(report: false, clearOrder: true, formationCheck: false);
            bool sent = SendHome(flying, BattleFuel.MissionOverReason, "the battle AI, its raid over");
            Plugin.Log.LogInfo(at + home.Describe() + (sent ? "." : ": not sent (not one the mod can send, or not turned)."));
        }
    }
}
