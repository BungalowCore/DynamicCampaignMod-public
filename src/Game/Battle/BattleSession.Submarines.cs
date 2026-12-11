using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The battle AI's submarines (0.25, Battle AI overhaul, package D) ------------------
        // With the battle AI on (_subOps: its option and the game's members, GameFacts.BattleAiSubs), each look of the commander gives each
        // computer side's submarines their orders (Core/BattleAI/SubCommander):
        // 1. the read (ReadUnderwater, in the side's picture): each boat's battery (Submarine.BatterySystem: CapacityLeft of MaxCapacity; none:
        //    a nuclear boat), depth, the water under it (the game's terrain, WaterAt), its OWN table's tracks on our campaign units
        //    (ObjectBase.PlottingTable.VehicleForObject: what it hears itself, submerged off the datalink; live or stale as package A's tracks,
        //    OwnSeen), the targets its own AI has identified for its torpedoes (AI._allowedTargetsForSubmarineTorpedoes, filled by
        //    AI.AIDetection once its own contact is classified and identified), and those it has an engage task on (_currentEngageTasks);
        //    a ship's sonar (ObjectBaseParameters._sonarSystems) for the ASW groups;
        // 2. its orders (ApplySub), each logged ("Battle AI: 14 min: Victor III (submarine, Soviet): Patrol -> Approach, ..."):
        //    - a way (SetWay, as the mission's: RemoveWaypoints then SetWaypointTask, its sprint telegraph on every point as the mission
        //      writes a submarine's) on deep water at NavGrid.SubmarineDepthM (BattleOrders.RunOf, checked on the game's seabed with a lone
        //      boat's room: RouteSub). The game's own state machine sails it (Submarine.initStates: Default -> SelectMovementType -> Sprint
        //      600 s -> Drift 120 s, periscope trips when SafeToGoShallow, its own grounding avoidance, snorkelling below 25 % battery); its
        //      mission's hold and withdrawal triggers for it disabled once its helm is the commander's (TakeSubHelm; all or none), enabled
        //      again on a fallback;
        //    - its helm (SubHelms): the sprint telegraph, set as the game's Sprint state picks its own (Patches/SubHelmPatch: a Postfix on
        //      Submarine.ApplyAiTransitSpeed, which Sprint calls every step; not while a course of the game's own grounding avoidance is
        //      held), and in a contact state (ClassifyContact, IdentifyContact, BuildContactSolution, which steer at the contact's TRUE
        //      position and never close) the commander's helm instead (ContactHelm, a Prefix there: the game's grounding avoidance, then
        //      its way (Submarine.setRudderBasedOnCourse: a held course, else its waypoint), its contact telegraph and depth preset,
        //      Submarine.setPresetDepth); its own AI still classifies and identifies (AI.AIDetection runs outside the states) and still
        //      fires at what comes into range (AI.AutoAttackOpponentInRange);
        //    - a torpedo shot (FireTorpedo): ObjectBase.InsertEngageTask(torpedo, target, Vector3.zero, shots, GetEngagePriority) as a
        //      player's attack order (the AI's own auto-attack goes through the same call, autoAttack set), only on a target its own AI
        //      holds identified (the game's torpedo targets), its side's track live, none already on it.
        // A boat the player has, one in its torpedo evasion or an emergency surfacing keeps that: its way waits for the next look. A failure
        // leaves the lever out for the battle and gives the boats back to the game (ReleaseSubs: no helm, their triggers enabled again,
        // the way they sail kept); so does the commander's fallback. Classic: none of it.
        private const string SubLever = "the battle AI's submarines (their ways, helm and torpedo shots)";
        private const double MetresPerUnity = 220.47265625 * 0.3048;
        private static bool _subOps, _subOpsWritten;

        // ((Package E) Not with the helm patches failed (in an earlier battle too: SubHelmPatch.Works), whose contact
        // states would steer the commander's boats at the truth again.)
        public static bool SubOpsOn => _subOps && _commanded != null && !_fellBack && !HasFailed(SubLever) && GameFacts.Has(GameFacts.BattleAiSubs) && Patches.SubHelmPatch.Works;

        // A boat's helm as last ordered: its sprint telegraph (null: the game's own), the telegraph and depth preset it holds in a contact state.
        private sealed class SubHelm
        {
            public int? Sprint;
            public int Contact, Depth;
        }

        private static readonly Dictionary<ObjectBase, SubHelm> SubHelms = new Dictionary<ObjectBase, SubHelm>();
        // The boats whose mission triggers it disabled (by tag), and those triggers; its orders waiting (a boat busy), by tag; the minute each
        // side's boat last held each of our units live on its own table.
        private static readonly HashSet<string> SubHelmTaken = new HashSet<string>();
        private static readonly List<SeaPower.Trigger> SubTriggersDisabled = new List<SeaPower.Trigger>();
        private static readonly Dictionary<string, SubOrder> SubPending = new Dictionary<string, SubOrder>();
        // (Boats told their way waits (once a busy spell); a hold's box, a side.)
        private static readonly HashSet<string> SubBusyTold = new HashSet<string>();
        private const double HoldBoxNm = 1;
        private static readonly Dictionary<(string Boat, string Tag), double> OwnSeen = new Dictionary<(string, string), double>();
        // ((Package E) The sides told of their submarine commander (once each, not once a battle).)
        private static readonly HashSet<string> SubsTold = new HashSet<string>();

        private static void ResetSubs()
        {
            SubHelms.Clear();
            SubHelmTaken.Clear();
            SubTriggersDisabled.Clear();
            SubPending.Clear();
            SubBusyTold.Clear();
            OwnSeen.Clear();
            SubsTold.Clear();
            _subOps = _subOpsWritten;
        }

        // (Patches/SubHelmPatch) Whether any boat has a helm of the commander's: else the patches return at once.
        public static bool SubHelmsAny => SubHelms.Count > 0;

        // (1.) A boat's (or a ship's) underwater read into `read`.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReadUnderwater(ObjectBase unit, string side, BattlePictures.UnitRead read, double minutes, Dictionary<string, ObjectBase> alive)
        {
            if (!(unit is Submarine boat))
            {
                read.Sonar = unit._obp?._sonarSystems?.Count > 0;
                return;
            }
            BatterySystem battery = boat.BatterySystem;
            read.Battery = battery != null && battery.MaxCapacity > 0 ? Math.Max(0, Math.Min(1, battery.CapacityLeft / battery.MaxCapacity)) : (double?)null;
            read.DepthM = Math.Max(0, -boat.transform.position.y * MetresPerUnity);
            GeoPoint at = GameGeo.FromGame(boat._geoPosition._latitude, boat._geoPosition._longitude);
            read.WaterM = WaterAt(at) ?? 0;
            read.Sonar = true;
            // Its own table's tracks on our campaign units (live, or stale once seen live: where it was last).
            // ((Allied battle AI, package 2) Its others: units of another campaign side alone (Foe), here and below; an allied boat holds
            // no track, target, shot or cover on one of the player's units.)
            var own = new Dictionary<string, BattlePictures.TrackRead>();
            if (boat.PlottingTable != null)
                foreach (BattleUnit ours in Plan.Units.Where(u => Foe(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)))
                {
                    if (!alive.TryGetValue(ours.Tag, out ObjectBase target) && !TrackObjects.TryGetValue(ours.Tag, out target) || (object)target == null || Removed.Contains(ours.Tag))
                        continue;
                    Vehicle track = boat.PlottingTable.VehicleForObject(target);
                    if (track == null)
                        continue;
                    GeoPosition where = track.Position.Value;
                    if (where._latitude == 0 && where._longitude == 0)
                        continue;
                    var key = (boat._campaignTag ?? "", ours.Tag);
                    bool live = !track.IsDormant.Value;
                    if (live)
                        OwnSeen[key] = minutes;
                    if (!OwnSeen.TryGetValue(key, out double seen))
                        continue;
                    var reading = new BattlePictures.TrackRead
                    {
                        Position = GameGeo.FromGame(where._latitude, where._longitude), Live = live, Classified = track.IsClassified, Identified = track.Identified.Value,
                        SeenMinutes = seen, Destroyed = !alive.ContainsKey(ours.Tag),
                    };
                    if (live)
                    {
                        Vector3 v = track.UnityVelocityVector;
                        double knots = new Vector2(v.x, v.z).magnitude / UnityPerKnot;
                        reading.SpeedKn = knots;
                        reading.CourseDeg = knots < 0.5 ? (double?)null : (Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg + 360) % 360;
                    }
                    own[ours.Tag] = reading;
                }
            read.OwnTracks = own;
            // ((Allied battle AI, package 2) For the allied key only what is of a taskforce hostile to the allies' (Foe, by the game's
            // relation): the game's own lists are by its relations already, this keeps them so whatever they hold. An enemy boat's as
            // before.)
            if (boat._ai != null)
                read.OwnIdentified = boat._ai._allowedTargetsForSubmarineTorpedoes.Where(t => (object)t != null && !t.IsDestroyed && !string.IsNullOrEmpty(t._campaignTag) && Foe(side, t))
                    .Select(t => t._campaignTag).ToList();
            read.Engaging = boat._currentEngageTasks.Where(t => t != null && (object)t._targetObject != null && !string.IsNullOrEmpty(t._targetObject._campaignTag) && Foe(side, t._targetObject))
                .Select(t => t._targetObject._campaignTag).ToList();
            // (Torpedoes running at our units (ObjectBase._incomingWeapons, WeaponBase._launchPlatform): its own (the
            // game's auto-attack fires between two looks: Engaging, its datum to clear) or another of its side's (Covered: no shot of its own).
            // Its own weapons and its side's: what it knows it has fired.)
            var engaging = new HashSet<string>(read.Engaging);
            var covered = new HashSet<string>();
            List<Taskforce> tables = TablesOf(side).ToList();
            foreach (BattleUnit ours in Plan.Units.Where(u => Foe(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)))
                if (alive.TryGetValue(ours.Tag, out ObjectBase target) && target._incomingWeapons != null)
                    foreach (WeaponBase weapon in target._incomingWeapons)
                        if (weapon is Torpedo torpedo && !torpedo.IsDestroyed && (object)torpedo._launchPlatform != null)
                        {
                            if (ReferenceEquals(torpedo._launchPlatform, boat))
                                engaging.Add(ours.Tag);
                            else if (tables.Contains(torpedo._launchPlatform._taskforce))
                                covered.Add(ours.Tag);
                        }
            read.Engaging = engaging.ToList();
            read.Covered = covered.ToList();
        }

        // (A torpedo of this boat's own running at `target`.)
        private static bool OwnTorpedoAt(Submarine boat, ObjectBase target) =>
            target._incomingWeapons != null && target._incomingWeapons.Any(w => w is Torpedo t && !t.IsDestroyed && ReferenceEquals(t._launchPlatform, boat));

        // (2.) The side's submarines' orders at this look, applied.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlanSubs(string side, BattlePicture picture, CommanderMemory memory, NavGrid nav, Func<GeoPoint, double> seabed, Dictionary<string, ObjectBase> alive, double minutes)
        {
            if (picture.Submarines.Count == 0)
                return;
            if (SubsTold.Add(side))
            {
                Plugin.Log.LogInfo($"{Ai(side)}the submarine commander runs {picture.Submarines.Count} boat(s) of {side}: "
                                   + string.Join(", ", picture.Submarines.Select(b => $"{b.Name} ({Doctrine.Of(b.Nation).Name}, {(b.Battery == null ? "nuclear" : "diesel")})"))
                                   + "; their contact states sail their way, never at the contact's true position.");
            }
            IReadOnlyList<CommandOrder> planned = SubCommander.Plan(picture, memory);
            var orders = planned.ToList();
            // (A move that waited, given again unless a new one moves its boat.)
            foreach (var pending in SubPending.ToList())
            {
                if (!planned.Any(o => o is SubOrder s && s.Tag == pending.Key && s.Moves) && picture.Submarines.Any(b => b.Tag == pending.Key))
                    orders.Add(pending.Value);
                SubPending.Remove(pending.Key);
            }
            foreach (CommandOrder order in orders)
                ApplySub(picture, memory, order, nav, seabed, alive, minutes);
            // ((Package E) Its boats sent at us count in the fight, as its groups do (SentAtUs, BattleExit): their
            // campaign groups added once a boat approaches, attacks or clears its datum after a shot (SubCommander.SentAtUs).)
            foreach (UnitPicture boat in picture.Submarines)
                if (memory.Subs.TryGetValue(boat.Tag, out SubMemory sub) && SubCommander.SentAtUs(sub)
                    && Plan.Units.FirstOrDefault(u => u.Tag == boat.Tag) is BattleUnit unit)
                    memory.Engaged.Add(unit.GroupId);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplySub(BattlePicture picture, CommanderMemory memory, CommandOrder order, NavGrid nav, Func<GeoPoint, double> seabed, Dictionary<string, ObjectBase> alive,
            double minutes)
        {
            string at = $"{Ai(picture.SideId)}{minutes:0} min: ";
            switch (order)
            {
                case SubPostureOrder posture:
                    Plugin.Log.LogInfo(at + posture.Describe() + ".");
                    return;
                case SubOrder sub:
                {
                    if (!alive.TryGetValue(sub.Tag, out ObjectBase unit) || !(unit is Submarine boat))
                        return;
                    SubHelms[boat] = new SubHelm { Sprint = sub.Sprint, Contact = sub.Contact, Depth = sub.Depth };
                    if (!sub.Moves)
                        return;
                    if (SubBusy(boat) is string busy)
                    {
                        SubPending[sub.Tag] = sub;
                        // (Told once a busy spell.)
                        if (SubBusyTold.Add(sub.Tag))
                            Plugin.Log.LogInfo(at + $"{sub.Name}'s way waits till it is free ({busy}).");
                        return;
                    }
                    SubBusyTold.Remove(sub.Tag);
                    UnitPicture read = picture.Submarines.FirstOrDefault(b => b.Tag == sub.Tag);
                    GeoPoint from = read?.Position ?? GameGeo.FromGame(boat._geoPosition._latitude, boat._geoPosition._longitude);
                    sub.Way = RouteSub(nav, seabed, from, sub);
                    if (sub.Way == null || sub.Way.Count == 0)
                    {
                        Plugin.Log.LogInfo(at + $"{sub.Name}: no deep way for it from {from}; it keeps its way ({sub.Reason}).");
                        return;
                    }
                    // (Its ordered height with each order: 0 here, once it has been moved, is a boat sent to the surface.)
                    Plugin.Log.LogInfo(at + sub.Describe() + $" (ordered height {boat.DesiredAltitude.Value:0.0}).");
                    if (SubHelmTaken.Add(sub.Tag))
                        TakeSubHelm(boat, sub.Name, minutes);
                    // ((Package L1) Through the helm: planned on the battle's grid at a submarine's depth.)
                    HelmSteer(boat, -1, sub.Name, sub, sub.Way, sub.Return ? sub.PlanTelegraph : sub.Sprint ?? BattleOrders.AheadHalf, boat: true, sentHome: false);
                    return;
                }
                case TorpedoOrder shot:
                    // (Not fired: the boat's memory of it given back, no evasion nor re-attack wait for it.)
                    if (!FireTorpedo(shot, alive, at))
                        memory.SubOf(shot.Tag).Refused();
                    return;
                default:
                    Plugin.Log.LogInfo(at + order.Describe() + ".");
                    return;
            }
        }

        // A boat's way: to its aim on deep water (a short hop to a point with water enough, straight), a hold where it is, or back to its plan.
        private static List<GeoPoint> RouteSub(NavGrid nav, Func<GeoPoint, double> seabed, GeoPoint from, SubOrder order)
        {
            // ((Package L3) The seabed's fine search (on the main thread) only without the helm, which plans a boat's way on the battle's grid.)
            List<GeoPoint> Fine(List<GeoPoint> way) =>
                way == null || way.Count == 0 || seabed == null || HelmRoutes ? way : SeaWays.Refine(new[] { from }.Concat(way).ToList(), seabed, NavGrid.SubmarineDepthM, BattleOrders.LoneClearNm).Skip(1).ToList();
            List<GeoPoint> To(GeoPoint to)
            {
                // ((Package L3) Within the helm's window: its end alone, the helm routing it off the main thread (no campaign-grid search here).)
                if (HelmRoutes && _helmGrid is BattleGrid grid && grid.Covers(from, HelmDirectMarginNm) && grid.Covers(to, HelmDirectMarginNm))
                    return new List<GeoPoint> { to };
                List<GeoPoint> way = Fine(BattleOrders.RunOf(nav, from, to, NavGrid.SubmarineDepthM));
                if (way?.Count > 0)
                    return way;
                // (A short hop the grid has no way for, as near a target: straight, with water enough there.)
                return GeoPoint.DistanceNm(from, to) <= 5 && (seabed == null || seabed(to) >= NavGrid.SubmarineDepthM) && (WaterAt(to) ?? NavGrid.SubmarineDepthM) >= NavGrid.SubmarineDepthM
                    ? new List<GeoPoint> { to } : null;
            }
            // (A hold: a small box round where it is (HoldBoxNm a side, its corners in water enough), round and round, so
            // that it keeps quietly on the spot rather than sail on or loiter stopped; none fits: there.)
            if (order.Hold)
            {
                List<GeoPoint> box = new[] { 45.0, 135, 225, 315 }.Select(b => GeoPoint.Offset(from, b, HoldBoxNm / Math.Sqrt(2))).ToList();
                bool fits = box.All(p => (seabed == null || seabed(p) >= NavGrid.SubmarineDepthM) && (WaterAt(p) ?? NavGrid.SubmarineDepthM) >= NavGrid.SubmarineDepthM);
                return fits ? Enumerable.Range(0, BattleRoutes.Laps).SelectMany(_ => box).ToList() : new List<GeoPoint> { from };
            }
            if (order.Return)
            {
                if (order.Loop.Count > 0 && order.HoldsAt is GeoPoint hold)
                {
                    List<GeoPoint> there = GeoPoint.DistanceNm(from, hold) < BattleRoutes.OnItNm ? new List<GeoPoint>() : To(hold);
                    return there == null ? null : order.Loop.Count == 1 ? there.Concat(order.Loop).ToList() : there.Concat(Enumerable.Range(0, BattleRoutes.Laps).SelectMany(_ => order.Loop)).ToList();
                }
                return order.ExitAt is GeoPoint exit ? To(exit) : order.HoldsAt is GeoPoint only ? To(only) : null;
            }
            return order.To is GeoPoint aim ? To(aim) : null;
        }

        // Why a boat's way isn't the commander's now (null: it is): the player's, its torpedo evasion, an emergency surfacing.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string SubBusy(Submarine boat)
        {
            if (boat._playerCommandOverride)
                return "the player has it";
            if (Evasions.ContainsKey(boat) || boat.StateMachine?.CurrentState is global::SubmarineStates.TorpedoEvasion)
                return "evading a torpedo";
            if (boat.StateMachine?.CurrentState is global::SubmarineStates.EmergencySurface)
                return "surfacing in an emergency";
            return null;
        }

        // Its mission's hold and withdrawal triggers for this boat disabled, all or none (as TakeHelm for a group).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TakeSubHelm(Submarine boat, string name, double minutes)
        {
            var disabled = new List<SeaPower.Trigger>();
            try
            {
                foreach (SeaPower.Trigger trigger in Singleton<MissionManager>.Instance._triggers.Where(t => t != null && t.Name != null && !t.Disabled
                                                                                                             && (t.Name.Contains(MissionWriter.TakesUp) || t.Name.Contains(MissionWriter.Withdrawing))
                                                                                                             && t._actionUnits.Any(u => ReferenceEquals(u, boat))).ToList())
                {
                    trigger.Disabled = true;
                    disabled.Add(trigger);
                }
            }
            catch (Exception)
            {
                foreach (SeaPower.Trigger trigger in disabled)
                    trigger.Disabled = false;
                throw;
            }
            SubTriggersDisabled.AddRange(disabled);
            Plugin.Log.LogInfo($"{Ai(boat)}{minutes:0} min: {name}'s helm is the commander's{(disabled.Count > 0 ? $"; its mission's {disabled.Count} hold/withdrawal trigger(s) disabled" : "")}.");
        }

        // A torpedo shot: an engage task on its target, as a player's attack order, only on a target its own AI holds identified (the game's
        // torpedo targets), its side's or its own track on it live, none already queued on it nor a torpedo of its own running at it (the
        // game's auto-attack fires between two looks). True: a shot is on its way (this one, or the game's own already);
        // false: none, the commander's memory of it given back (SubMemory.Refused).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool FireTorpedo(TorpedoOrder shot, Dictionary<string, ObjectBase> alive, string at)
        {
            if (!alive.TryGetValue(shot.Tag, out ObjectBase unit) || !(unit is Submarine boat) || boat._ai == null)
                return false;
            if (alive.TryGetValue(shot.TargetKey, out ObjectBase aimed)
                && (boat._currentEngageTasks.Any(t => t != null && ReferenceEquals(t._targetObject, aimed)) || OwnTorpedoAt(boat, aimed)))
            {
                Plugin.Log.LogInfo(at + shot.Describe() + "; not fired: its own torpedoes already on it (the game's own attack).");
                return true;
            }
            string not = (object)aimed == null ? "its target already gone"
                : !boat._ai._allowedTargetsForSubmarineTorpedoes.Contains(aimed) ? "its target no longer identified by its own sonar"
                : boat.getAmmunitionAmountByName(shot.Ammo) < 1 ? $"no {shot.Ammo} left"
                : null;
            if (not != null)
            {
                Plugin.Log.LogInfo(at + shot.Describe() + $"; not fired: {not}.");
                return false;
            }
            // ((Allied battle AI, package 2) The last guard: MayEngage.)
            if (!MayEngage(boat, aimed, $"{shot.Tag}'s torpedo shot"))
            {
                Plugin.Log.LogInfo(at + shot.Describe() + "; not fired: its target is not of a side hostile to its own.");
                return false;
            }
            // ((Allied battle AI, package 2) An allied boat fires no torpedo with one of the player's submarines, or
            // (its target a ship) one of his ships, within the keep-clear radius of its target, as they are now (Core's rule,
            // KeepClear.Torpedo; the submarine commander asked it of this look's picture already). Never for an enemy's boat.
            // (What it takes as Core counts it (SubCommander.Engage): ships when its target is one, or
            // when the torpedo itself also takes ships (TorpedoTakesShips: the catalogue's WeaponSpec.Asuw, WeaponPicture.AtShips
            // there).))
            if (Allies(boat) && HeldClearTorpedo(AlliedKeyNow, GameGeo.FromGame(aimed._geoPosition._latitude, aimed._geoPosition._longitude),
                                                 takesShips: !(aimed is Submarine) || TorpedoTakesShips(shot.Ammo)) is KeepClear.Held clear)
            {
                Plugin.Log.LogInfo(at + shot.Describe() + $"; holds its fire: {clear.Text}.");
                return false;
            }
            int shots = Math.Max(1, Math.Min(shot.Shots, boat.getAmmunitionAmountByName(shot.Ammo)));
            boat.InsertEngageTask(shot.Ammo, aimed, Vector3.zero, shots, boat.GetEngagePriority(aimed));
            Plugin.Log.LogInfo(at + shot.Describe() + ".");
            return true;
        }

        // (Patches/SubHelmPatch, a Prefix on the contact states' onFixedUpdate, each physics step) A boat of the commander's in a contact state:
        // its way, its contact telegraph and depth, never the contact's true position; true: the state's own step skipped.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool ContactHelm(Submarine boat)
        {
            if ((object)boat == null || boat._playerCommandOverride || !SubHelms.TryGetValue(boat, out SubHelm helm) || !SubOpsOn)
                return false;
            boat.UpdateGroundingAvoidance();
            if (boat.CourseCommand.Value != null || boat.CommandPosition.HasValue)
                boat.setRudderBasedOnCourse();
            else
                boat.setRudderAngle(0);
            if (boat._telegraph != helm.Contact)
                boat.setTelegraph(helm.Contact);
            if (boat._currentPresetDepth != helm.Depth)
                boat.setPresetDepth(helm.Depth);
            return true;
        }

        // (Patches/SubHelmPatch, a Postfix on Submarine.ApplyAiTransitSpeed: the game's Sprint state's speed, each step) A boat of the
        // commander's on a sprint leg: its sprint telegraph; not on a course the game's grounding avoidance holds (it slows it there itself).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void SprintSpeed(Submarine boat)
        {
            if ((object)boat == null || boat._playerCommandOverride || !SubHelms.TryGetValue(boat, out SubHelm helm) || !(helm.Sprint is int sprint)
                || boat.CourseCommand.Value != null || !SubOpsOn)
                return;
            if (boat._telegraph != sprint)
                boat.setTelegraph(sprint);
        }

        // ((Package E) The helm patches failed (Patches/SubHelmPatch.Failed): the boats given back to the game, as a
        // failure of their lever: else the commander would go on sending them while their contact states steer at the contact's true
        // position again.
        public static void SubHelmFailed(Exception e)
        {
            Failed(SubLever, e);
            ReleaseSubs("the submarines' helm in their contact and sprint states failed");
        }

        // The boats given back to the game: no helm of the commander's, their triggers enabled again (the way each sails kept). Once; logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseSubs(string why)
        {
            if (!_subOps)
                return;
            _subOps = false;
            HandedBack(HandBackSubsPart, why);
            SubHelms.Clear();
            SubPending.Clear();
            // ((Package L1) The helm's ways for its boats dropped: no search landing on a boat given back.)
            HelmForgetBoats();
            int enabled = 0;
            try
            {
                foreach (SeaPower.Trigger trigger in SubTriggersDisabled.Where(t => t != null && t.Disabled))
                {
                    trigger.Disabled = false;
                    enabled++;
                }
            }
            catch (Exception e)
            {
                Failed("giving the submarines back to the game", e);
            }
            SubTriggersDisabled.Clear();
            Plugin.Log.LogWarning($"Battle AI: {why}; the submarines are the game's own from here ({enabled} of their mission triggers enabled again).");
        }
    }
}
