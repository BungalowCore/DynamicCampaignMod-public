using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- Identification by doctrine (0.25, Battle AI overhaul, package L2; Core/BattleAI/AirCommander.Identify) ------------------------
        // The air commander's IdentifyOrder: each aircraft's AI given the contact to identify (AI._objectToIdentify). In the game's
        // code (0.8.6, the game's Aircraft): an aircraft enters AircraftStates.IdentifyAirContact (an air contact) or IdentifySurfaceContact (a ship) from
        // its Default state only (a ship's from MaritimePatrol and Loitering too), and a CAP fighter sits in the CAP state while it follows its
        // formation on a CAP station (At(cAP, state_default, !FollowingFormation || role != CAP); from Default the CAP transition is registered
        // first). So a fighter on a formation station is taken off it for the identification: its station's
        // UnitActsIndependently set (FollowingFormation false: the CAP state leaves for Default, which then takes IdentifyAirContact), and given
        // back (false: it returns to its CAP station) on the release. Its station stays the formation's: the carrier ops commander still counts
        // it as a CAP fighter up (its Mission read from its station), so no replacement is launched for it and the deck's other CAP pair stays
        // on its station. The state each aircraft is in is logged once, a look after its order, so that the in-game test shows whether it took.
        // A release with Home sends a search home (SendAirHome); a ShadowOrder gives a search one waypoint (RemoveWaypoints, setWaypointTask).
        // Only the contact we gave is cleared; every station we freed given back on a failure or the air operations' release.
        private const string IdentifyPart = "identifying contacts by doctrine (the battle AI's air commander)";
        private const string ShadowWaypoint = "Shadow";
        // The contact each aircraft was given to identify; the formation station freed for it; when its state is to be logged.
        private static readonly Dictionary<ObjectBase, ObjectBase> IdentifyGiven = new Dictionary<ObjectBase, ObjectBase>();
        private static readonly Dictionary<ObjectBase, SeaPower.Station> IdentifyFreed = new Dictionary<ObjectBase, SeaPower.Station>();
        private static readonly Dictionary<ObjectBase, double> IdentifyCheckAt = new Dictionary<ObjectBase, double>();

        private static void ResetIdentify()
        {
            IdentifyGiven.Clear();
            IdentifyFreed.Clear();
            IdentifyCheckAt.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyIdentify(CommandOrder order, Dictionary<string, ObjectBase> alive, string at, double minutes)
        {
            Plugin.Log.LogInfo(at + order.Describe() + ".");
            ObjectBase Find(string key) => key != null && (AirObjects.TryGetValue(key, out ObjectBase o) || alive.TryGetValue(key, out o)) && (object)o != null && !o.IsDestroyed ? o : null;
            switch (order)
            {
                case IdentifyOrder identify:
                {
                    ObjectBase target = Find(identify.TargetKey);
                    foreach (string key in identify.Keys)
                    {
                        if (!AirObjects.TryGetValue(key, out ObjectBase aircraft) || (object)aircraft == null || aircraft.IsDestroyed || aircraft._ai == null)
                            continue;
                        if (identify.Release)
                        {
                            LetGoIdentify(aircraft);
                            if (identify.Home)
                                SendAirHome(aircraft);
                            continue;
                        }
                        if ((object)target == null)
                            continue;
                        // ((Allied battle AI, package 2) An allied aircraft is sent to identify only a contact of a side hostile to its own
                        // by the game's relation (no contact of the allied commander's is anything else: BattlePictures.Of, Foe): never
                        // out to look one of the player's units over.)
                        if (Allies(aircraft) && !HostileSides(aircraft._taskforce, target._taskforce))
                            continue;
                        // ((Package L3) Never an aircraft at the head of a formation of ships (BattleSession.Leaders puts a ship back there): its
                        // station is the leader's, which nothing may set acting on its own.)
                        if (aircraft.Formation is UnitFormation led && ReferenceEquals(led.GetStationForUnit(aircraft), led.LeaderStation)
                            && led.Stations.Any(s => s?.UnitObject is Vessel || s?.UnitObject is Submarine))
                            continue;
                        // (Off its formation station, a fighter on CAP: its Default state then takes the identification.)
                        if (identify.Air && aircraft.Formation?.GetStationForUnit(aircraft) is SeaPower.Station station && !station.UnitActsIndependently.Value
                            && !IdentifyFreed.ContainsKey(aircraft))
                        {
                            station.UnitActsIndependently.Value = true;
                            IdentifyFreed[aircraft] = station;
                        }
                        aircraft._ai._objectToIdentify = target;
                        IdentifyGiven[aircraft] = target;
                        IdentifyCheckAt[aircraft] = minutes + CommanderMinutes;
                    }
                    return;
                }
                case ShadowOrder shadow:
                {
                    if (!AirObjects.TryGetValue(shadow.Key, out ObjectBase aircraft) || (object)aircraft == null || aircraft.IsDestroyed)
                        return;
                    // (Its identification over: what it was given let go before it shadows.)
                    LetGoIdentify(aircraft);
                    aircraft.RemoveWaypoints();
                    aircraft.setWaypointTask(new GeoPosition(shadow.To.Lat, GeoPoint.Lon180(shadow.To.Lon), aircraft._geoPosition._height), ShadowWaypoint);
                    return;
                }
            }
        }

        // An aircraft's identification let go: the contact we gave cleared (never the game's own), its formation station given back.
        private static void LetGoIdentify(ObjectBase aircraft)
        {
            if (IdentifyGiven.TryGetValue(aircraft, out ObjectBase given))
            {
                if ((object)aircraft != null && !aircraft.IsDestroyed && aircraft._ai != null && (object)aircraft._ai._objectToIdentify == given)
                    aircraft._ai._objectToIdentify = null;
                // (Its chase stopped too: in the game's code (0.8.6), IdentifyAirContact (and IdentifySurfaceContact) end once the
                // aircraft's order is no longer Identify (onFixedUpdate's IsFinished), back to Default and, its station given back below, to its
                // CAP; the order cleared as their own onExit clears it (setOrder(None, null)), only while it is the identification we gave.)
                if ((object)aircraft != null && !aircraft.IsDestroyed && aircraft.CurrentOrder.Value is Order order && order.OrderType == Order.Type.Identify
                    && (order.TargetUnit == null || (object)order.TargetUnit == given))
                    aircraft.setOrder(Order.Type.None, (ObjectBase)null, displayOrderText: false);
                IdentifyGiven.Remove(aircraft);
            }
            IdentifyCheckAt.Remove(aircraft);
            if (IdentifyFreed.TryGetValue(aircraft, out SeaPower.Station station))
            {
                IdentifyFreed.Remove(aircraft);
                if ((object)aircraft != null && !aircraft.IsDestroyed && station != null && ReferenceEquals(aircraft.Formation?.GetStationForUnit(aircraft), station))
                    station.UnitActsIndependently.Value = false;
            }
        }

        // (Each look, after the air orders) The state of each aircraft given a contact a look ago, logged once: IdentifyAirContact (or
        // IdentifySurfaceContact) when it took.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckIdentify(double minutes)
        {
            if (IdentifyCheckAt.Count == 0 || HasFailed(IdentifyPart))
                return;
            try
            {
                foreach (var (aircraft, due) in IdentifyCheckAt.Where(e => e.Value <= minutes + 1e-6).ToList())
                {
                    IdentifyCheckAt.Remove(aircraft);
                    if ((object)aircraft == null || aircraft.IsDestroyed)
                        continue;
                    Plugin.Log.LogInfo($"{Ai(aircraft)}{minutes:0} min: air: {aircraft.getUIDAndName()}, given a contact to identify a look ago, is in state {aircraft.StateMachine?.CurrentStateName ?? "?"}"
                                       + $"{(IdentifyFreed.ContainsKey(aircraft) ? " (off its CAP station)" : "")}.");
                }
            }
            catch (Exception e)
            {
                Failed(IdentifyPart, e);
                ReleaseIdentify();
            }
        }

        // Every identification let go (a failure, the air operations given back): only the contacts we gave, every station we freed back.
        private static void ReleaseIdentify()
        {
            foreach (ObjectBase aircraft in IdentifyGiven.Keys.Concat(IdentifyFreed.Keys).Distinct().ToList())
                try
                {
                    LetGoIdentify(aircraft);
                }
                catch (Exception)
                {
                    // (Never into the game's state: the next.)
                }
            ResetIdentify();
        }
    }
}
