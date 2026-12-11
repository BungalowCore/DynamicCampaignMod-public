using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Game.Mirror;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    // (0.25, Battle AI overhaul, package J: its own anti-radar (SEAD) packages) The levers
    // of Core/BattleAI/SeadPlanner, under package C's air lever (AirOpsLever; the game's code, 0.8.5):
    // - why not the game's own SEAD strike: AirStrikeStates.SEAD's onEnter only logs and its onUpdate is empty (an AirStrike of Type SEAD,
    //   which IsRelevantAttackWeapon arms with AntiRadiationHoming missiles, would fly its Transition and orbit for ever);
    // - a launch (LaunchSead, with its strike's): as an escort, FlightDeckLaunchUnit(type, LaunchTaskParameters{_waypoints: its hold point},
    //   loadout, requireExactLoadout) per aircraft, found on the deck's tasks by its parameters (AirLaunches, AirMission.Sead; AirTasked);
    // - a hold (SeadStep.Hold): RemoveWaypoints + setWaypointTask at the hold point (Loitering orbits there), as the escorts are led;
    // - a shot (SeadStep.Fire): queued (SeadShots) and given at its minute by the half-second watcher (WatchAir: FireSeadShots), only while
    //   its side's own table holds the radar live and heard on ESM (Vehicle.DetectingSensors), each shooter in the air with the ARM aboard:
    //   ObjectBase.InsertEngageTask(ammo, target, Vector3.zero, rounds, GetEngagePriority(target)), as a salvo's live shot (package B: a
    //   player's attack order's engage task, its launchers taking it round by round; the ARM's homing on the radar is the game's own);
    //   the radar not heard then: no shot, told once;
    // - home (SeadStep.Home): SendAirHome (the game's return to base, once).
    // The release (ReleaseAirOps, FallBack): its shots dropped, its shooters home as the escorts (SentHomeOnRelease).
    // ((Package L5; the fifth test: "the A6 performing SEAD were charging the ship and not firing at range") In the game's code (0.8.6): an aircraft
    // with weapons for ships, idle at its hold, is given targets by the game's own auto-engage check (AI.ProcessContacts and
    // AutoAttackOpponentInRange: every hostile within its weapons' reach + 15 nm listed, an engage task inserted on one in reach); an engage
    // task on a ship puts it in EngageSurfaceContact, whose ingress flies at the target until its weapon fires (an ARM only once its seeker
    // hears the radar inside its 60 deg cone and 25 nm: a silent radar, or one out of the cone, and the aircraft flies on into the SAMs). So:
    // - its SEAD and jamming aircraft are kept off the game's own engagements of ships and land units (SeadHeld, from the CAP rules'
    //   filters, Patches/CapEngagePatch): only the commander's shot;
    // - a shot given is watched (GuardSeadShots, each half second): a shooter within SeadPlanner.GuardMarginNm of a known SAM ring, its
    //   task still on, is called off (CeaseFire, jamming kept), sent back to its hold, its shot planned again if no ARM got away (SeadDropped);
    // - its holds at the doctrine's SeadAltitudeFt (a Shrike's kinematic reach is short low down), and each SEAD aircraft's ARM reach
    //   by the game's kinematics read into the picture (ArmKinematicNm) for its hold's distance.
    internal static partial class BattleSession
    {
        private const string SeadWaypoint = "SEAD";

        private sealed class SeadShot
        {
            public string Side, EmitterKey, EmitterName, Ammo;
            public int Strike, Rounds;
            public double AtMinutes;
            public GeoPoint Hold;
            // (Its hold's height (ft): a shooter called off goes back to it there.)
            public double AltitudeFt;
            // ((Package L5) The SAM rings its side knew at its order (its tracks' positions and reach): GuardSeadShots' line.)
            public readonly List<(GeoPoint At, double Nm)> Rings = new List<(GeoPoint, double)>();
            public readonly List<ObjectBase> Shooters = new List<ObjectBase>();
        }

        private static readonly List<SeadShot> SeadShots = new List<SeadShot>();
        private static readonly HashSet<(string Side, int Strike, string Emitter)> SeadTold = new HashSet<(string, int, string)>();
        // ((Package L5) The shots given and still running: each shooter, its radar, its shot, its ARMs aboard when given.)
        private static readonly Dictionary<ObjectBase, (ObjectBase Target, SeadShot Shot, int Aboard)> SeadEngaged = new Dictionary<ObjectBase, (ObjectBase, SeadShot, int)>();

        private static void ResetSead()
        {
            SeadShots.Clear();
            SeadEngaged.Clear();
            SeadTold.Clear();
        }

        // Its SEAD aircraft launched with their strike: how many the decks took.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int LaunchSead(string side, StrikeOrder order, double height, double minutes)
        {
            int launched = 0;
            foreach (SeadLaunch launch in order.Sead)
            {
                if (!DeckObjects.TryGetValue(launch.DeckTag, out ObjectBase deck) || (object)deck == null || deck.IsDestroyed)
                    continue;
                for (int i = 0; i < launch.Count; i++)
                {
                    var ltp = new LaunchTaskParameters();
                    ltp._waypoints.Add(new GeoPosition(launch.HoldAt.Lat, GeoPoint.Lon180(launch.HoldAt.Lon), height));
                    if (!deck.FlightDeckLaunchUnit(launch.Type, ltp, launch.Loadout, requireExactLoadout: true))
                        break;
                    AirLaunches.Add((ltp, side, AirMission.Sead, order.Number, minutes));
                    launched++;
                }
            }
            return launched;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplySead(string side, SeadOrder order, string at, double minutes)
        {
            List<ObjectBase> those = order.Keys.Where(AirObjects.ContainsKey).Select(k => AirObjects[k]).Where(a => (object)a != null && !a.IsDestroyed).ToList();
            switch (order.Step)
            {
                case SeadStep.Hold:
                    // (Told the first time for its radar, followed after; not logged again.)
                    if (SeadTold.Add((side, order.Strike, order.EmitterKey)))
                        Plugin.Log.LogInfo(at + order.Describe() + " (followed as it moves; not logged again).");
                    // ((Package L5) At its doctrine's height (a Shrike's
                    // kinematic reach is the game's MaxRangeRough from the shooter's height and speed: short low down; and its seeker's horizon).)
                    foreach (ObjectBase aircraft in those)
                    {
                        double height = order.AltitudeFt > 0 ? order.AltitudeFt * FeetToHeight : aircraft._geoPosition._height;
                        aircraft.RemoveWaypoints();
                        aircraft.setWaypointTask(new GeoPosition(order.To.Lat, GeoPoint.Lon180(order.To.Lon), height), SeadWaypoint);
                        if (order.AltitudeFt > 0)
                            aircraft.DesiredAltitude.Value = (float)height;
                    }
                    return;
                case SeadStep.Fire:
                {
                    var shot = new SeadShot
                    {
                        Side = side, Strike = order.Strike, EmitterKey = order.EmitterKey, EmitterName = order.EmitterName, Ammo = order.Ammo, Rounds = Math.Max(1, order.Rounds),
                        AtMinutes = order.AtMinutes, Hold = order.To, AltitudeFt = order.AltitudeFt,
                    };
                    shot.Rings.AddRange(order.Rings);
                    shot.Shooters.AddRange(those);
                    SeadShots.Add(shot);
                    Plugin.Log.LogInfo(at + order.Describe() + (those.Count < order.Keys.Count ? $"; {those.Count} of them found" : "") + ".");
                    return;
                }
                default:
                    Plugin.Log.LogInfo(at + order.Describe() + ".");
                    foreach (ObjectBase aircraft in those)
                        SendAirHome(aircraft);
                    return;
            }
        }

        // (The half-second watcher) Its SEAD's shots due: given while its side hears the radar live, else dropped (told).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FireSeadShots(double minutes)
        {
            foreach (SeadShot shot in SeadShots.Where(s => minutes >= s.AtMinutes - 1e-9).ToList())
            {
                SeadShots.Remove(shot);
                string at = $"{Ai(shot.Side)}{minutes:0.0} min: air: strike {shot.Strike}'s SEAD at {shot.EmitterName}'s radars: ";
                if (!TrackObjects.TryGetValue(shot.EmitterKey, out ObjectBase target) || (object)target == null || target.IsDestroyed)
                {
                    Plugin.Log.LogInfo(at + "not fired: its radar is gone.");
                    continue;
                }
                // (Only on a radar its own table holds live and hears now: never the truth.)
                bool heard = false;
                foreach (Taskforce table in TablesOf(shot.Side))
                    if (target.GetMapVehicle(table) is Vehicle track && !track.IsDormant.Value && HeardOnEsm(track))
                    {
                        heard = true;
                        break;
                    }
                if (!heard)
                {
                    Plugin.Log.LogInfo(at + "not fired: its radar not heard now (an ARM homes only on a radar that radiates); planned again should it be heard before the strike arrives.");
                    SeadDropped(shot);
                    continue;
                }
                int given = 0, rounds = 0;
                foreach (ObjectBase aircraft in shot.Shooters.Where(a => (object)a != null && !a.IsDestroyed && a is Aircraft { _isInFlight: true }))
                {
                    int aboard = aircraft.getAmmunitionAmountByName(shot.Ammo);
                    if (aboard <= 0)
                        continue;
                    int n = Math.Min(aboard, shot.Rounds);
                    // ((Allied battle AI, package 2) The last guard: MayEngage.)
                    if (!MayEngage(aircraft, target, $"strike {shot.Strike}'s SEAD shot"))
                        continue;
                    if (aircraft.InsertEngageTask(shot.Ammo, target, Vector3.zero, n, aircraft.GetEngagePriority(target)) == null)
                        continue;
                    SeadEngaged[aircraft] = (target, shot, aboard);
                    given++;
                    rounds += n;
                }
                // ((Package L5) The order given; what each fires is told as its engage task ends (GuardSeadShots).)
                Plugin.Log.LogInfo(at + (given > 0 ? $"{given} aircraft told to fire {rounds} {shot.Ammo}." : "the game took no attack order (out of reach, or no ARM left); planned again at the next look."));
                if (given == 0)
                    SeadDropped(shot);
            }
        }

        // ((Package L5) The half-second watcher, after FireSeadShots: each shot given and still running (its engage task
        // on) whose shooter has come within SeadPlanner.GuardMarginNm of a SAM ring its side knew at the order (its tracks, never the truth:
        // SeadPlanner.GuardCallsOff) with an ARM still aboard of those it was told to fire: called off (CeaseFire, its jamming kept), sent back
        // to its hold, its shot planned again (SeadDropped), told once a strike and radar. A shot over (its task done): what it fired told.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GuardSeadShots(double minutes)
        {
            string Head(SeadShot shot) => $"{Ai(shot.Side)}{minutes:0.0} min: air: strike {shot.Strike}'s SEAD at {shot.EmitterName}'s radars: ";
            foreach (var entry in SeadEngaged.ToList())
            {
                ObjectBase aircraft = entry.Key;
                var (target, shot, aboard) = entry.Value;
                if ((object)aircraft == null || aircraft.IsDestroyed || (object)target == null || target.IsDestroyed
                    || aircraft._currentEngageTasks.Count == 0 && !aircraft.Aligning)
                {
                    SeadEngaged.Remove(aircraft);
                    if ((object)aircraft != null && !aircraft.IsDestroyed)
                    {
                        int fired = Math.Max(0, aboard - aircraft.getAmmunitionAmountByName(shot.Ammo));
                        Plugin.Log.LogInfo(Head(shot) + $"{NameOf(aircraft)} {(fired > 0 ? $"fired {fired} {shot.Ammo} (ARM away)" : $"fired no {shot.Ammo} (its task over)")}.");
                    }
                    continue;
                }
                GeoPoint at = GameGeo.FromGame(aircraft._geoPosition._latitude, aircraft._geoPosition._longitude);
                if (!(SeadPlanner.GuardCallsOff(shot.Rings, at) is double ring))
                    continue;
                SeadEngaged.Remove(aircraft);
                int away = Math.Max(0, aboard - aircraft.getAmmunitionAmountByName(shot.Ammo));
                aircraft.CeaseFire(report: false, clearOrder: true, formationCheck: false, stopJamming: false);
                // (Back to its hold at its doctrine's height, as the hold order put it.)
                double height = shot.AltitudeFt > 0 ? shot.AltitudeFt * FeetToHeight : aircraft._geoPosition._height;
                aircraft.RemoveWaypoints();
                aircraft.setWaypointTask(new GeoPosition(shot.Hold.Lat, GeoPoint.Lon180(shot.Hold.Lon), height), SeadWaypoint);
                if (shot.AltitudeFt > 0)
                    aircraft.DesiredAltitude.Value = (float)height;
                if (SeadTold.Add((shot.Side, -shot.Strike, shot.EmitterKey)))
                    Plugin.Log.LogInfo(Head(shot) + $"{NameOf(aircraft)} called off within {SeadPlanner.GuardMarginNm:0} nm of a known {ring:0} nm SAM ring, "
                                       + $"{away} of its {shot.Ammo} away (the game's ingress flies at the radar until its seeker hears it): back to its hold"
                                       + (away == 0 ? ", its shot planned again." : "."));
                if (away == 0)
                    SeadDropped(shot);
            }
        }

        // ((Package L5; Patches/CapEngagePatch, from FilterCapTargets and FilterCapPossible) A SEAD or jamming aircraft of the commander's:
        // the ships and land units the game's own auto-engage check listed for it taken off (its pick let go unless it is the commander's
        // shot), so that it flies only the commander's hold and shot. False: not one of them.
        private static bool SeadHeld(ObjectBase shooter, AI ai, bool possible)
        {
            if ((object)shooter == null || AirTasked.Count == 0 || !AirOpsOn || !AirTasked.TryGetValue(shooter.GetInstanceID(), out var tasked)
                || tasked.Mission != AirMission.Sead && tasked.Mission != AirMission.Jammer)
                return false;
            ObjectBase given = SeadEngaged.TryGetValue(shooter, out var shot) ? shot.Target : null;
            bool Held(ObjectBase o) => (object)o != null && !o.IsDestroyed && !o.isAirTarget() && o != given;
            if (possible)
            {
                List<ObjectBase> held = ai._possibleTargetsWithPriorities.Keys.Where(Held).ToList();
                foreach (ObjectBase o in held)
                    ai._possibleTargetsWithPriorities.Remove(o);
                return true;
            }
            ai._objectsToDestroyList.RemoveAll(Held);
            if (ai._objectToDestroy is ObjectBase pick && Held(pick))
            {
                ai._objectToDestroy = null;
                if (!Evading(shooter))
                    shooter.CeaseFire(report: false, clearOrder: true, formationCheck: false, stopJamming: false);
            }
            return true;
        }

        // (A shot not given: its group not fired after all (SeadMemory.Fired off), so that the commander plans it
        // again at its next look while the radar is heard and its strike's weapons haven't arrived (SeadPlanner.Plan).)
        private static void SeadDropped(SeadShot shot)
        {
            if (!Commanders.TryGetValue(shot.Side, out CommanderMemory memory) || !memory.Air.Strikes.TryGetValue(shot.Strike, out StrikeMemory strike))
                return;
            foreach (SeadMemory group in strike.Sead.Where(g => g.EmitterKey == shot.EmitterKey && g.Fired))
            {
                group.Fired = false;
                group.FiredAt = double.NegativeInfinity;
                group.Retries++;
            }
        }
    }
}
