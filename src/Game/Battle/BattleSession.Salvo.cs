using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Patches;
using DynamicCampaignMod.Game.Session;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The battle AI's massed salvos (0.25, Battle AI overhaul, package B) -----------------
        // The game fires its AI's anti-ship missiles one at a time (AI.AutoAttackSalvoSize: 1 for them) until AI.CheckIfAlreadyHandled
        // reckons the target saturated. With the commander on, each of its looks (WatchCommander) plans its side's salvos after its
        // groups' orders (Core/BattleAI/SalvoPlanner, the same memory) and:
        // 1. reads each shooter's launchers for its anti-ship missiles (LaunchersOf: ObjectBase.GetWeaponSystemsForAmmunition, each
        //    operable WeaponSystem holding the round: WeaponSystem.getLoadedAmmoCount / getMagazineAmmoCount; its WeaponParameters'
        //    _fireRatePerMinute, _preLaunchDelay, _maxReactiontime (WeaponSystemLauncher's FirerateDelay and PreLaunchDelay before a launch,
        //    ObjectBase.HandleEngageTasks' random _engageDelay up to _maxReactiontime) and _magazineReloadTime; the
        //    game's own ReactionTime.Acquisition for its launcher and the reload left before the first one is ready, as the AI's own
        //    AI.FastestLauncherReadyTime counts them; the round's flight profile, AmmunitionParameters' _maxVelocityInKnots,
        //    _terminalVelocityInKnots within _terminalApproachDistMiles (none with _terminalLoft), _maxLoftVelocityInKnots beyond
        //    _seaSkimmingStartDistToTargetUnity / _finalFlightPhaseDistToTarget when it lofts (_maxLoftAltUnity), the legs Missile's flight
        //    waypoints fly; a submarine also how far it must rise to its missiles' launch depth (AmmunitionParameters._maxDepthUnity: the
        //    launcher sets its depth then, WeaponSystemLauncher) and whether it may fire now (the game's own AI.SafeToFireCruiseMissile);
        // 2. queues each salvo's shots, each re-timed at every half-second watcher (SalvoLook) from where its shooter is now
        //    (SalvoPlanner.LaunchAt), and given at its time (a shooter that sees a missile coming at it gives its part at once), after
        //    checking its rounds and, a submarine, that it is still safe to fire; then, by what its side's table holds of the target
        //    (no cheating):
        //    - live (a track not dormant): an engage task on the target, as a player's attack order gives one
        //      (ObjectBase.InsertEngageTask(ammo, target, Vector3.zero, rounds, GetEngagePriority(target)): not an auto-attack, so the
        //      doctrine's RemoveEngageTaskAfter doesn't age it; its launchers take it round by round, HandleEngageTasks);
        //    - gone stale within the doctrine's SalvoStaleMinutes, and its doctrine fires at a stale track (StaleSalvoShare): a task at the
        //      datum, the target's predicted position at the arrival, as the player's bearing-only attack gives one (AttackTask's
        //      EngageTask(ammo, position, ...); the missile flies to the aim point with its seeker's wide field of view and searches,
        //      WeaponBase.CommonLaunchSettings), that share of its rounds;
        //    - else its part held, and a salvo none of whose parts fired given up at once, its target no longer held;
        //    an engage task on the target whose track goes stale before all its rounds have left is withdrawn and its rest fired at the
        //    datum (or not at all), as the launcher would otherwise aim at the target's true position for as long as the table keeps even a
        //    dormant track (WeaponSystemLauncher: GetMapVehicle not null); a submarine's task starts its datum clearing as the game's own
        //    volleys do (Submarine._pendingClearDatum, _clearDatumSawMissileTask, _clearDatumPendingSince, _clearDatumFrom: AI.cs's
        //    AutoAttackOpponentInRange, FireTaskforceCuedMissiles, FireSubmarineMissileVolley) and, the target not among its own contacts
        //    (AI._internalContacts), needs the datalink (EngageTask._requiresDatalink, as FireTaskforceCuedMissiles);
        // 3. holds the game's own single anti-ship shots of its shooters at the targets it holds (massing, or a salvo timed or in flight),
        //    and of the shooters holding for a salvo at any ship but those threatening them (HoldsAntiShipFire, asked by
        //    Patches/SalvoHoldPatch), never their self-defence (SAMs, guns, CIWS, torpedoes are never held; a shooter seeing a missile come
        //    at it, a ship threatening it or within 20 nm of it, a submarine's defensive target, isn't held);
        // 4. withdraws, once a salvo's result is looked at (or its target is gone), its rounds not yet fired (late: a launcher reloading):
        //    by the engage task's _uid, as the game's WeaponSystem.ReturnEngageTask re-queues a task taken back under that same uid (its
        //    _alignmentUID): every queued task of that uid (RemoveEngageTask), every launcher executing it (EndEngageTask) but one already
        //    in its launch (_cantInterruptEngage).
        // Every planned salvo, hold and shot is logged ("Battle AI: 14.5 min: salvo 1 on the Kitty Hawk: Kirov fires 10 SS-N-19 ...").
        // Gated by GameFacts.BattleAiSalvo (and BattleAiSalvoHold for the hold: without it no doctrine masses); a failure leaves the lever
        // out for the battle (SalvoLever), its holds released, the commander and the game's own fire going on. Classic: none of it.
        private const string SalvoLever = "the battle AI's massed salvos (timed engage tasks, the hold of single shots)";
        // A submarine rises to its missiles' launch depth at about RiseMetresPerSecond (an estimate: the game's own depth change isn't a
        // fixed rate); an engage task takes IssueSeconds to be taken by a launcher (the game's HandleEngageTasks, each frame); a launcher's
        // cycle is MinCycleSeconds at least; a ship within SelfDefenceNm of a shooter is never held (SalvoPlanner.SelfDefenceNm).
        private const double RiseMetresPerSecond = 1, IssueSeconds = 2, MinCycleSeconds = 1;
        // Feet in a Unity unit (the game's depths and heights: 220.47 ft); Unity units in a nautical mile (the game's 27.559496).
        private const double FeetPerUnity = 220.47265625, UnityPerNm = 27.559496;

        // A shot waiting for its time: its side, salvo, target (tag and name, the game's unit), shooter (its unit), when (mission seconds).
        private sealed class PendingShot
        {
            public string Side;
            public SalvoOrder Order;
            public ObjectBase Shooter, Target;
            public SalvoShot Shot;
            public float AtMission;
        }

        // An engage task the commander gave (its uid; at the target, or at a datum), to withdraw once its salvo is settled, or to fire at
        // the datum once its track goes stale.
        private sealed class IssuedShot
        {
            public string Side;
            public SalvoOrder Order;
            public ObjectBase Shooter, Target;
            public string Ammo;
            public int Uid;
            public bool AtDatum;
        }

        private static readonly List<PendingShot> PendingShots = new List<PendingShot>();
        private static readonly List<IssuedShot> IssuedShots = new List<IssuedShot>();
        // The hold: each computer side's shooters (unit -> side), the targets it holds, the shooters holding all their anti-ship fire, and
        // what threatens each shooter (never held at those).
        private static readonly Dictionary<ObjectBase, string> SalvoShooters = new Dictionary<ObjectBase, string>();
        private static readonly Dictionary<string, HashSet<ObjectBase>> SalvoHeld = new Dictionary<string, HashSet<ObjectBase>>();
        private static readonly Dictionary<string, HashSet<ObjectBase>> SalvoHolding = new Dictionary<string, HashSet<ObjectBase>>();
        private static readonly Dictionary<ObjectBase, HashSet<ObjectBase>> SalvoThreats = new Dictionary<ObjectBase, HashSet<ObjectBase>>();
        // ((1.0.1 subharpoon) Each of a side's boats and the targets it keeps its missiles off (SubCommander.MissileHolds), set at each look.)
        private static readonly Dictionary<ObjectBase, HashSet<ObjectBase>> BoatMissilesHeld = new Dictionary<ObjectBase, HashSet<ObjectBase>>();
        // ((Allied battle AI, package 2) The targets a shooter fires no anti-ship missile at now, one of its
        // side's friends within the keep-clear radius of them (Core/BattleAI/KeepClear.KeptClear, at each look): its own single shots
        // at those are held too, self-defence or not. (By shooter: the radius is its own anti-ship
        // rounds' largest.) No entry for an enemy side's shooters (it has no friends).)
        // (For every allied ship and boat KeptClear names, salvo shooter or not (a convoy's escort, a group
        // leaving, a boat clearing its datum fire under the game's own auto-engage too), set at each allied look (KeepShotsClear) and
        // asked by the hold before its salvo-shooter gates; emptied when the allies are given back. Never an entry while no allied side
        // is looked at, so the hold and its patch are as before in every other battle.
        // (And every other allied object that fires anti-ship missiles through the game's auto-engage
        // (aircraft and helicopters, coastal batteries), worked out anew every half second on where the player's units are then
        // (ShotsClearLook): replaced whole, never edited, so the hold always reads one consistent set.))
        private static Dictionary<ObjectBase, List<ObjectBase>> SalvoClear = new Dictionary<ObjectBase, List<ObjectBase>>();
        // (What the half-second refresh works from, set at each allied look: each allied shooter's radius
        // (Core's for its ships and boats, KeepClear.ShotRadii; the rest by their own rounds, AntiShipClearNm), and the surface targets
        // its side holds with where it held them then.)
        private static readonly Dictionary<ObjectBase, double> ShotRadii = new Dictionary<ObjectBase, double>();
        private static readonly List<(ObjectBase Target, GeoPoint At)> ShotTargets = new List<(ObjectBase, GeoPoint)>();
        // (The targets ShotTargets lists, for the hold to tell a target the set has weighed (held or clear)
        // from one its side took after the look (decided on the spot: HeldOnTheSpot).)
        private static readonly HashSet<ObjectBase> ShotKnown = new HashSet<ObjectBase>();
        private static bool _shotsClearFailed, _shotSpotFailed;

        // (Patches/SalvoHoldPatch) (Any allied unit's single shots kept clear: the cheap test beside SalvoHoldsAny.
        // (Or any allied shooter weighed (ShotRadii): a new contact is decided on the spot.))
        public static bool KeepsShotsClear => SalvoClear.Count > 0 || ShotRadii.Count > 0;
        private static bool _salvoHoldTold;
        // The destroyed targets whose salvo was not fired, by side, already logged.
        private static readonly HashSet<(string, string)> SalvoDeadTold = new HashSet<(string, string)>();

        // (Patches/SalvoHoldPatch) Anything held at all: the cheap test first, at every one of the AI's anti-ship choices.
        // ((Package E) On SalvosOn, not CommanderOn: a side with submarines and no commanded surface group plans
        // salvos too (WatchCommander), so its holds and its shots at their times must run.)
        public static bool SalvoHoldsAny => SalvoShooters.Count > 0 && SalvosOn;

        // ((Package E) The salvos run in a battle the commander drives (its groups, its submarines), not once it has fallen back, their lever
        // there and not failed.)
        public static bool SalvosOn => _commanded != null && !_fellBack && !HasFailed(SalvoLever) && GameFacts.Has(GameFacts.BattleAiSalvo);

        // ((Package E) Its engage tasks given and not yet fired withdrawn (a fallback, the salvos' lever failing):
        // left, they would go on firing at the target's true position after its track went stale (the stale-track watch no longer runs).
        // Each in its own try.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WithdrawIssued(string why)
        {
            int withdrawn = 0;
            foreach (IssuedShot issued in IssuedShots.ToList())
                try { withdrawn += Withdraw(issued); } catch (Exception e) { Failed("withdrawing a salvo's rounds not yet fired", e); }
            IssuedShots.Clear();
            if (withdrawn > 0)
                Plugin.Log.LogInfo($"Battle AI: {why}: {withdrawn} round(s) of its salvos not yet fired withdrawn.");
        }

        private static void ResetSalvos()
        {
            PendingShots.Clear();
            IssuedShots.Clear();
            SalvoShooters.Clear();
            SalvoHeld.Clear();
            SalvoHolding.Clear();
            SalvoThreats.Clear();
            BoatMissilesHeld.Clear();
            SalvoClear.Clear();
            ShotRadii.Clear();
            ShotTargets.Clear();
            ShotKnown.Clear();
            ShotSwitchOn.Clear();
            AttackersSeen.Clear();
            FiringBack.Clear();
            _shotsClearFailed = _shotSpotFailed = false;
            SalvoDeadTold.Clear();
            _salvoHoldTold = false;
            // ((Package C) The salvos timed on air strikes.)
            AirSalvos.Clear();
        }

        // (Patches/SalvoHoldPatch, for an anti-ship missile) Whether `shooter`'s automatic anti-ship shot at `target` is held: one of a
        // computer side's salvo shooters, at a target its commander holds, or holding for a salvo and the target a ship that doesn't
        // threaten it (SalvoPlanner.Threatening, or within SelfDefenceNm); never when it sees a missile coming at it, nor a submarine's
        // defensive target (self-defence).
        public static bool HoldsAntiShipFire(ObjectBase shooter, ObjectBase target)
        {
            if ((object)shooter == null || (object)target == null)
                return false;
            // ((Allied battle AI, package 2) A target kept clear of its friends: held whatever else (it still has
            // its SAMs, guns and every other target). Never for an enemy side: its shooters have no set.
            // (Asked first, of any allied ship or boat (SalvoClear: not only its salvo shooters), before the
            // salvo hold's own gates; not once the battle has fallen back or the allies are given back (their sets emptied then too).
            // (Of any allied object: an aircraft, a helicopter or a coastal battery as well.)))
            // (A target its side took after the look (not in ShotKnown): decided on the spot, by the shooter's
            // radius, where the allied table holds the target and where the player's units are now (HeldOnTheSpot), not left free for
            // up to a look.)
            if ((SalvoClear.Count > 0 || ShotRadii.Count > 0) && !_fellBack && !_alliesReleased)
            {
                if (SalvoClear.TryGetValue(shooter, out List<ObjectBase> clear) && clear.Contains(target))
                    return true;
                if (ShotRadii.TryGetValue(shooter, out double radius) && !ShotKnown.Contains(target) && HeldOnTheSpot(shooter, target, radius))
                    return true;
            }
            if (!SalvoHoldsAny || !SalvoShooters.TryGetValue(shooter, out string side))
                return false;
            // ((Package E) Its surface part given back (ReleaseSurface): a ship's fire is the game's own again.)
            if (_surfaceReleased && !(shooter is Submarine))
                return false;
            bool held = SalvoHeld.TryGetValue(side, out HashSet<ObjectBase> targets) && targets.Contains(target);
            // ((1.0.1 subharpoon) A boat not yet found keeping its missiles off this target (SubCommander.HoldsMissiles): the game's own
            // submarine missile fire at it held too (its defensive targets never: below).)
            if (!held && shooter is Submarine && BoatMissilesHeld.TryGetValue(shooter, out HashSet<ObjectBase> off) && off.Contains(target))
                held = true;
            if (!held && SalvoHolding.TryGetValue(side, out HashSet<ObjectBase> holding) && holding.Contains(shooter) && target is Vessel)
                held = !(SalvoThreats.TryGetValue(shooter, out HashSet<ObjectBase> threats) && threats.Contains(target))
                       && (target.transform.position - shooter.transform.position).magnitude > SalvoPlanner.SelfDefenceNm * UnityPerNm;
            if (!held || shooter.HasObservedIdentifiedInboundWeapon())
                return false;
            return !(shooter is Submarine && shooter._ai != null && shooter._ai._defensiveMissileTargets.Contains(target));
        }

        // (WatchCommander, after its groups' orders) `side`'s salvos at this look: planned, logged, queued; late rounds withdrawn; the
        // hold set from them.
        [MethodImpl(MethodImplOptions.NoInlining)]
        // ((Package C) `aircraft`: the side's air strikes on their way, as shooters: AirCommander.Shooters.)
        private static void PlanSalvos(string side, BattlePicture picture, CommanderMemory memory, Dictionary<string, ObjectBase> alive, double minutes,
            IEnumerable<SalvoShooter> aircraft = null)
        {
            bool canHold = GameFacts.Has(GameFacts.BattleAiSalvoHold) && SalvoHoldPatch.Works;
            if (!canHold && !_salvoHoldTold)
            {
                _salvoHoldTold = true;
                Plugin.Log.LogWarning("Battle AI: the game's single anti-ship shots can't be held; salvos are fired when ready, none massed.");
            }
            foreach (CommandOrder order in SalvoPlanner.Plan(picture, memory, null, aircraft, canHold))
            {
                Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {order.Describe()}.");
                if (!(order is SalvoOrder salvo))
                    continue;
                // (A target still on its side's plot but already destroyed, which the game's own fire skips too: nothing fired, its
                // shooters free; the salvo kept as committed, so that it isn't planned again each look until its track is dropped.)
                if (!alive.TryGetValue(salvo.TargetKey, out ObjectBase target))
                {
                    if (memory.Salvos.TryGetValue(salvo.TargetKey, out TargetSalvo dead))
                        dead.Shooters.Clear();
                    // (Its side's genuine uncertainty (a stale track of a ship it didn't see go): logged once.)
                    if (SalvoDeadTold.Add((side, salvo.TargetKey)))
                        Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: salvo {salvo.Number} on {salvo.TargetName} not fired: the target is already destroyed "
                                           + "(its side's track on it stale: it doesn't know; not logged again).");
                    continue;
                }
                foreach (SalvoShot shot in salvo.Shots)
                {
                    // ((Package C) An air strike's part: its strike fires on its own; the salvo's arrival is its own from here.)
                    if (shot.Kind == ShooterKind.Aircraft)
                    {
                        AirShot(side, salvo, shot, memory, minutes);
                        continue;
                    }
                    if (!alive.TryGetValue(shot.ShooterTag, out ObjectBase shooter))
                    {
                        memory.Launched(salvo.TargetKey, shot.ShooterTag, fired: false);
                        continue;
                    }
                    PendingShots.Add(new PendingShot
                    {
                        Side = side, Order = salvo, Shooter = shooter, Target = target, Shot = shot, AtMission = _startTime + (float)(shot.LaunchAtMinutes * 60),
                    });
                }
            }
            // (Shots of a salvo settled before their time, its target gone: dropped. Rounds of a salvo settled not yet fired: withdrawn.)
            PendingShots.RemoveAll(p => p.Side == side && !memory.Salvos.ContainsKey(p.Order.TargetKey));
            int withdrawn = 0;
            foreach (IssuedShot issued in IssuedShots.Where(i => i.Side == side && !memory.Salvos.ContainsKey(i.Order.TargetKey)).ToList())
            {
                IssuedShots.Remove(issued);
                withdrawn += Withdraw(issued);
            }
            if (withdrawn > 0)
                Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {withdrawn} round(s) of salvos settled not yet fired withdrawn (late rounds don't trickle in).");
            HoldsOf(side, picture, memory, alive);
        }

        // The hold of `side` from its memory: its shooters, the targets it holds, the shooters holding, what threatens each.
        private static void HoldsOf(string side, BattlePicture picture, CommanderMemory memory, Dictionary<string, ObjectBase> alive)
        {
            foreach (ObjectBase unit in SalvoShooters.Where(s => s.Value == side).Select(s => s.Key).ToList())
            {
                SalvoShooters.Remove(unit);
                SalvoThreats.Remove(unit);
                BoatMissilesHeld.Remove(unit);
            }
            foreach (SalvoShooter shooter in SalvoPlanner.Shooters(picture, memory))
                if (alive.TryGetValue(shooter.Tag, out ObjectBase unit))
                {
                    SalvoShooters[unit] = side;
                    SalvoThreats[unit] = new HashSet<ObjectBase>(SalvoPlanner.Threatening(picture, Doctrine.Of(shooter.Nation), shooter)
                                                                     .Where(c => alive.ContainsKey(c.Key)).Select(c => alive[c.Key]));
                }
            // ((1.0.1 subharpoon) Its boats' missiles kept off the targets they hold them from (only a salvo shooter's are asked: SalvoShooters).)
            foreach (var (boat, target) in SubCommander.MissileHolds(picture, memory))
                if (alive.TryGetValue(boat, out ObjectBase unit) && alive.TryGetValue(target, out ObjectBase held) && SalvoShooters.ContainsKey(unit))
                {
                    if (!BoatMissilesHeld.TryGetValue(unit, out HashSet<ObjectBase> off))
                        BoatMissilesHeld[unit] = off = new HashSet<ObjectBase>();
                    off.Add(held);
                }
            SalvoHeld[side] = new HashSet<ObjectBase>(SalvoPlanner.HeldTargets(memory).Where(alive.ContainsKey).Select(t => alive[t]));
            SalvoHolding[side] = new HashSet<ObjectBase>(SalvoPlanner.Holding(memory).Where(alive.ContainsKey).Select(t => alive[t]));
        }

        // ((Allied battle AI, package 2) The allied look's targets kept clear of the player's
        // units, by unit (KeepClear.KeptClear: every allied ship and boat, each by its own rounds' radius), for the hold of the game's
        // own single anti-ship shots (HoldsAntiShipFire): set anew at each allied look (WatchCommander's salvo stage, whether its
        // salvos are planned or not). Nothing is done for any other key, and nothing without the hold's lever (its game member and
        // patch). A failure is the allied commander's (Failed: ReleaseAllies).
        // (A sweep, not one kind more: the shooters are Core's ships and boats (KeepClear.ShotRadii, by the
        // catalogue's rounds) and every other object of the allied taskforce with an anti-ship missile aboard, whatever it is
        // (ShotsClearSweep: aircraft and helicopters, aloft or not yet, coastal missile batteries, a ship or boat Core's picture does
        // not hold), each by its own rounds; the targets every surface contact its side holds. Kept until the allies are given back
        // or the battle falls back, the surface part's release notwithstanding (it does not hold the allies' fire). Then refreshed
        // every half second on where the player's units are (ShotsClearLook).)
        private static void KeepShotsClear(string side, BattlePicture picture, Dictionary<string, ObjectBase> alive)
        {
            if (!Core.Sim.BattleSides.IsAlliedKey(side))
                return;
            SalvoClear = new Dictionary<ObjectBase, List<ObjectBase>>();
            ShotRadii.Clear();
            ShotSwitchOn.Clear();
            ShotTargets.Clear();
            ShotKnown.Clear();
            if (_fellBack || _alliesReleased || picture.Friends.Count == 0 || !GameFacts.Has(GameFacts.BattleAiSalvoHold) || !SalvoHoldPatch.Works)
                return;
            foreach (KeyValuePair<string, double> radius in KeepClear.ShotRadii(picture))
                if (alive.TryGetValue(radius.Key, out ObjectBase unit) && (object)unit != null && !unit.IsDestroyed)
                    ShotRadii[unit] = radius.Value;
            // ((Self-defence) And the switch-on distance each fires back with.)
            foreach (KeyValuePair<string, double> on in KeepClear.ShotSwitchOnNm(picture))
                if (alive.TryGetValue(on.Key, out ObjectBase unit) && (object)unit != null && ShotRadii.ContainsKey(unit))
                    ShotSwitchOn[unit] = on.Value;
            ShotsClearSweep();
            foreach (ContactPicture contact in picture.Contacts)
                if (contact.Kind == TrackKind.Surface && alive.TryGetValue(contact.Key, out ObjectBase target) && (object)target != null)
                {
                    ShotTargets.Add((target, contact.Position));
                    ShotKnown.Add(target);
                }
            RefreshShotsClear();
        }

        // ((Allied battle AI, package 2) A target the allied side took after the look, asked of by the hold
        // (HoldsAntiShipFire): held when one of the player's ships or surfaced boats lies within the shooter's radius (`radiusNm`, its
        // ShotRadii) of where the allied table holds it (else where it is), by Core's rule (KeepClear.AntiShip) on where his units are
        // now (FriendsNow, read once a quarter second). Chosen over rebuilding the targets every half second: it is asked only for a
        // shooter weighing a target the look has not, between two looks, and costs a table lookup and a few distances. Whatever the
        // target (a land unit too: the safe side). Its own failure: held (the safe side), told once.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        // ((Self-defence) Unless `shooter` may fire back at it: FiresBackAt.)
        private static bool HeldOnTheSpot(ObjectBase shooter, ObjectBase target, double radiusNm)
        {
            try
            {
                if (!(AlliedKeyNow is string allied))
                    return false;
                GeoPoint at = TablePosition(allied, target) is GeoPosition held ? GameGeo.FromGame(held._latitude, held._longitude)
                    : GameGeo.FromGame(target._geoPosition._latitude, target._geoPosition._longitude);
                List<KeepClear.Friend> friends = FriendsNow(allied);
                if (KeepClear.AntiShip(friends, at, radiusNm) == null)
                    return false;
                return !(ShotSwitchOn.TryGetValue(shooter, out double on) && FiresBackAt(shooter, target, at, on, friends));
            }
            catch (Exception e)
            {
                if (!_shotSpotFailed)
                    Plugin.Log.LogWarning($"{AlliedPrefix}weighing a new target for its single shots failed ({e.GetBaseException().Message}): such shots are held.");
                _shotSpotFailed = true;
                return true;
            }
        }

        // (Every other object of the allied taskforce that can fire an anti-ship missile through the game's own
        // auto-engage (AI.AutoAttackOpponentInRange for ships, boats, land units and, without the mission's ExperimentalAircraftAI,
        // which the mod never writes, aircraft and helicopters too: SelectLauncherAmmoForAutoEngage asks the patched test,
        // the game's code, 0.9.3): every unit and aircraft the game has (ObjectsManager), not only those with a campaign
        // tag, with an anti-ship missile aboard (the patch's own test: Ammunition.Type.Missile, _targetType ASuW, rounds left): its
        // radius the largest of its rounds' at a target, by their own parameters (AntiShipClearNm). Aircraft on deck too: they are
        // held before they are up.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ShotsClearSweep()
        {
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            foreach (ObjectBase unit in objects._listOfAllUnits.Concat(objects._listOfAllAircraftObjects))
            {
                if ((object)unit == null || unit.IsDestroyed || ShotRadii.ContainsKey(unit) || !Allies(unit))
                    continue;
                double radius = -1, on = -1;
                foreach (KeyValuePair<string, int> aboard in unit.AmmunitionAmountDictionary)
                    if (aboard.Value > 0 && unit.getAmmunitionByName(aboard.Key)?._ap is AmmunitionParameters ap
                        && ap._type == Ammunition.Type.Missile && ap._targetType == Ammunition.Target.ASuW)
                    {
                        radius = Math.Max(radius, AntiShipClearNm(unit, aboard.Key, atPoint: false));
                        on = Math.Max(on, SwitchOnClearNm(unit, aboard.Key));
                    }
                if (radius >= 0)
                {
                    ShotRadii[unit] = radius;
                    ShotSwitchOn[unit] = on;
                }
            }
        }

        // (The single shots' sets worked out anew (Core's rule, KeepClear.KeptClearOf) on where the player's ships
        // and surfaced boats are now (FriendsNow) and where the allied table holds each target now (TablePosition; else where it was at
        // the look): a new dictionary swapped in whole. A few small lists every half second, in a battle with allies alone.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RefreshShotsClear()
        {
            if (ShotRadii.Count == 0 || !(AlliedKeyNow is string allied))
            {
                if (SalvoClear.Count > 0)
                    SalvoClear = new Dictionary<ObjectBase, List<ObjectBase>>();
                return;
            }
            IEnumerable<(ObjectBase Target, GeoPoint At)> targets = ShotTargets.Where(t => (object)t.Target != null && !t.Target.IsDestroyed)
                .Select(t => TablePosition(allied, t.Target) is GeoPosition at ? (t.Target, GameGeo.FromGame(at._latitude, at._longitude)) : t);
            // ((Self-defence) Less the attackers a shooter under missile attack may fire back at (Core's
            // exception, KeepClear.SelfDefence, in KeptClearOf: FireBackNm here), each told once a spell (FiringBack).)
            List<KeepClear.Friend> friends = FriendsNow(allied);
            var firing = new HashSet<(ObjectBase, ObjectBase)>();
            SalvoClear = KeepClear.KeptClearOf(ShotRadii, targets, friends, FireBackNm,
                (shooter, target, at) => firing.Add((shooter, target)));
            // (A spell: from the first shot let go until the attacker is no longer its attacker.)
            FiringBack.RemoveWhere(p => !AttackedBy(p.Item1, p.Item2));
            foreach ((ObjectBase shooter, ObjectBase target) in firing)
                if (FiringBack.Add((shooter, target)) && KeepClear.NearestTakeable(friends, TargetAt(allied, target)) is KeepClear.Friend nearest)
                    Plugin.Log.LogInfo($"{Ai(shooter)}{BattleHours() * 60:0} min: {NameOf(shooter)} {KeepClear.FiresBack(NameOf(target), nearest, TargetAt(allied, target))}.");
        }

        // ---- Self-defence (Allied battle AI, package 2: self-defence allowed) ----------------------
        // The one exception to the keep-clear rule for anti-ship missiles (Core/BattleAI/KeepClear.SelfDefence): an allied unit under
        // missile attack may fire back at its attacker when the nearest of the player's units its missile could take is beyond that
        // round's seeker switch-on distance from it. As the Game layer reads it:
        // - "under missile attack": a hostile anti-ship missile (Missile, its _ap._targetType ASuW, launched from a taskforce Hostile to
        //   the allies by the game's relation) in the unit's ObjectBase._incomingWeapons (the game's list of weapons whose target it is,
        //   GameMain.addIncomingWeapon), while the unit itself sees a weapon coming (HasObservedIdentifiedInboundWeapon: both, the safe
        //   side), now or within KeepClear.SelfDefenceMinutes of the last such read (AttackersSeen);
        // - "its attacker": that missile's WeaponBase._launchPlatform, alive, not an aircraft (an anti-ship missile cannot take one: in
        //   practice a ship, a boat on the surface, a coastal battery), not submerged, held on the allied table (TablePosition), and
        //   never another contact;
        // - a shot at the attacker itself only, its track live and not by ESM alone (TrackOf, HeldByEsmAlone): never at a point;
        // - the distance: the round's switch-on distance as the game has it (SeekerOnNm, capped at its reach; the shooter's largest),
        //   no margin, no floor. A round not read: never excepted.
        // Read only for allied units: an enemy's never comes here (nothing of it is held).
        private static readonly Dictionary<ObjectBase, Dictionary<ObjectBase, float>> AttackersSeen = new Dictionary<ObjectBase, Dictionary<ObjectBase, float>>();
        private static readonly Dictionary<ObjectBase, double> ShotSwitchOn = new Dictionary<ObjectBase, double>();
        private static readonly HashSet<(ObjectBase, ObjectBase)> FiringBack = new HashSet<(ObjectBase, ObjectBase)>();

        // Its attackers read now (each with the time last read).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteAttackers(ObjectBase unit)
        {
            if ((object)unit == null || unit.IsDestroyed || unit._incomingWeapons == null || unit._incomingWeapons.Count == 0 || !unit.HasObservedIdentifiedInboundWeapon())
                return;
            Taskforce allies = AlliedSide();
            foreach (WeaponBase weapon in unit._incomingWeapons)
                if (weapon is Missile missile && (object)missile != null && !missile.IsDestroyed && missile._ap != null && missile._ap._targetType == Ammunition.Target.ASuW
                    && missile._launchPlatform is ObjectBase launcher && (object)launcher != null && !launcher.IsDestroyed && HostileSides(allies, launcher._taskforce))
                {
                    if (!AttackersSeen.TryGetValue(unit, out Dictionary<ObjectBase, float> seen))
                        AttackersSeen[unit] = seen = new Dictionary<ObjectBase, float>();
                    seen[launcher] = MissionTime;
                }
        }

        // Whether `attacker` is `unit`'s attacker by the rules above (read now first).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool AttackedBy(ObjectBase unit, ObjectBase attacker)
        {
            NoteAttackers(unit);
            return IsAttacker(unit, attacker);
        }

        // ((1.0.1, Jake285's log: the allied commander handed back at the first missile on an allied ship, "Collection was modified")
        // The same rule on what was read, writing nothing: safe inside a walk over a unit's attackers (NoteAttackers writes the time of
        // each read into that same dictionary).)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsAttacker(ObjectBase unit, ObjectBase attacker) =>
            AttackersSeen.TryGetValue(unit, out Dictionary<ObjectBase, float> seen) && (object)attacker != null && seen.TryGetValue(attacker, out float at)
            && MissionTime - at <= KeepClear.SelfDefenceMinutes * 60 + 1e-3 && !attacker.IsDestroyed && !attacker.IsAirUnit && !attacker.isSubmerged()
            && AlliedKeyNow is string allied && TablePosition(allied, attacker) != null;

        // (ReadUnit, for the allied commander's picture) An allied unit's attackers by campaign tag; null: none. (Read once, then the
        // keys copied and checked with the pure rule, IsAttacker.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<string> SelfDefenceAttackers(ObjectBase unit)
        {
            NoteAttackers(unit);
            if (!AttackersSeen.TryGetValue(unit, out Dictionary<ObjectBase, float> seen))
                return null;
            List<string> tags = seen.Keys.ToList().Where(a => !string.IsNullOrEmpty(a._campaignTag) && IsAttacker(unit, a)).Select(a => a._campaignTag).ToList();
            return tags.Count > 0 ? tags : null;
        }

        // A shot at its attacker the shooter may fire back with (live, not ESM alone): the switch-on distance; else -1.
        private static double FireBackNm(ObjectBase shooter, ObjectBase target) =>
            ShotSwitchOn.TryGetValue(shooter, out double on) && AlliedKeyNow is string allied && AttackedBy(shooter, target)
            && TrackOf(allied, target, 0).Live && !HeldByEsmAlone(allied, target) ? on : -1;

        // The exception asked of a shot at `target` (where its side holds it, `at`): true when it may go; told once a spell.
        private static bool FiresBackAt(ObjectBase shooter, ObjectBase target, GeoPoint at, double switchOnNm, List<KeepClear.Friend> friends)
        {
            // (The larger of the round's and the shooter's own switch-on distances: the stricter.)
            double own = FireBackNm(shooter, target);
            if (!(own >= 0) || KeepClear.SelfDefence(friends, at, Math.Max(switchOnNm, own)) != null)
                return false;
            if (FiringBack.Add((shooter, target)) && KeepClear.NearestTakeable(friends, at) is KeepClear.Friend nearest)
                Plugin.Log.LogInfo($"{Ai(shooter)}{BattleHours() * 60:0} min: {NameOf(shooter)} {KeepClear.FiresBack(NameOf(target), nearest, at)}.");
            return true;
        }

        // Where the allied table holds `target` (else where it is).
        private static GeoPoint TargetAt(string allied, ObjectBase target) =>
            TablePosition(allied, target) is GeoPosition held ? GameGeo.FromGame(held._latitude, held._longitude)
                : GameGeo.FromGame(target._geoPosition._latitude, target._geoPosition._longitude);

        // A round's switch-on distance as the game has it (SeekerOnNm, capped at its reach); not readable: unbounded (never excepted).
        private static double SwitchOnClearNm(ObjectBase shooter, string ammo)
        {
            try
            {
                return ReadSwitchOnNm(shooter, ammo) ?? double.PositiveInfinity;
            }
            catch (Exception)
            {
                return double.PositiveInfinity;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double? ReadSwitchOnNm(ObjectBase shooter, string ammo)
        {
            AmmunitionParameters ap = (object)shooter == null || ammo == null ? null : shooter.getAmmunitionByName(ammo)?._ap;
            if (ap == null)
                return null;
            double on = SeekerOnNm(ap);
            return ap._maxLaunchRangeInMiles > 0 ? Math.Min(on, ap._maxLaunchRangeInMiles) : on;
        }

        // ((The Watcher, every half second) The allies' single shots kept clear refreshed. Its own failure keeps
        // the set of the last look or refresh (the safe side), told once.)
        private static void ShotsClearLook()
        {
            if (ShotRadii.Count == 0 || _fellBack || _alliesReleased)
                return;
            try
            {
                RefreshShotsClear();
            }
            catch (Exception e)
            {
                if (!_shotsClearFailed)
                    Plugin.Log.LogWarning($"{AlliedPrefix}refreshing its single shots kept clear failed ({e.GetBaseException().Message}): the last look's set is kept.");
                _shotsClearFailed = true;
            }
        }

        // (The Watcher, every half second) The salvos' shots at their times, their tasks on tracks gone stale.
        private static void SalvoLook()
        {
            // ((Allied battle AI, package 2) The allies' single shots kept clear, first: whatever the salvos.)
            ShotsClearLook();
            if (!SalvosOn || PendingShots.Count == 0 && IssuedShots.Count == 0)
                return;
            try
            {
                WatchSalvos();
            }
            catch (Exception e)
            {
                Failed(SalvoLever, e);
                WithdrawIssued("its salvos failed");
                ResetSalvos();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchSalvos()
        {
            if (_startTime < 0)
                return;
            double minutes = (MissionTime - _startTime) / 60.0;
            foreach (PendingShot pending in PendingShots.ToList())
            {
                bool gone = (object)pending.Shooter == null || pending.Shooter.IsDestroyed;
                if (!gone && !pending.Order.Now)
                {
                    // (Re-timed from where its shooter is now: a ship closing on or opening from the aim.)
                    double nm = GeoPoint.DistanceNm(GameGeo.FromGame(pending.Shooter._geoPosition._latitude, pending.Shooter._geoPosition._longitude), pending.Order.Aim);
                    // (Its reload wait run down since the plan, a submarine's rise read again from its depth.)
                    double? rise = pending.Shooter is Submarine ? RiseOf(pending.Shooter, pending.Shooter.getAmmunitionByName(pending.Shot.Ammo)?._ap) : (double?)null;
                    pending.AtMission = _startTime + (float)(SalvoPlanner.LaunchAt(pending.Shot, pending.Order.ArrivalMinutes, nm, minutes, rise) * 60);
                }
                bool due = MissionTime >= pending.AtMission, urgent = !gone && !due && pending.Shooter.HasObservedIdentifiedInboundWeapon();
                if (!gone && !due && !urgent)
                    continue;
                PendingShots.Remove(pending);
                bool fired = Fire(pending, minutes, gone, urgent);
                if (Commanders.TryGetValue(pending.Side, out CommanderMemory memory))
                {
                    if (memory.Launched(pending.Order.TargetKey, pending.Shot.ShooterTag, fired))
                    {
                        // (A salvo that can't fire at all holds nothing.)
                        if (SalvoHeld.TryGetValue(pending.Side, out HashSet<ObjectBase> held))
                            held.Remove(pending.Target);
                        Plugin.Log.LogInfo($"{Ai(pending.Side)}{minutes:0.0} min: salvo {pending.Order.Number} on {pending.Order.TargetName}: no part of it could fire; its hold released.");
                    }
                    if (SalvoHolding.TryGetValue(pending.Side, out HashSet<ObjectBase> holding) && !SalvoPlanner.Holding(memory).Contains(pending.Shot.ShooterTag))
                        holding.Remove(pending.Shooter);
                }
            }
            // ((Allied battle AI, package 2) An allied task's rounds not yet fired are taken back once one of
            // the player's units comes within the keep-clear radius of its aim: a task given clear goes on feeding slow launchers for
            // minutes (the planner does not visit a target under a committed salvo). The same rule as when it was given
            // (SalvoHeldClear, on where his units are now), at a target or at a datum alike; the rounds in flight are the game's. The
            // salvo is planned again by the normal path once its result has been looked at. Never for an enemy side: no task of its
            // is even looked at here.)
            if (AlliedKeyNow is string allied)
                foreach (IssuedShot issued in IssuedShots.Where(i => i.Side == allied).ToList())
                {
                    if ((object)issued.Shooter == null || issued.Shooter.IsDestroyed
                        || !(SalvoHeldClear(issued.Side, issued.Order, issued.Shooter, issued.AtDatum ? null : issued.Target, issued.Ammo) is KeepClear.Held clear))
                        continue;
                    IssuedShots.Remove(issued);
                    int rest = Withdraw(issued);
                    if (rest > 0)
                        Plugin.Log.LogInfo($"{Ai(issued.Side)}{minutes:0.0} min: salvo {issued.Order.Number} on {issued.Order.TargetName}: the {rest} round(s) {issued.Shooter._campaignTag} "
                                           + $"hadn't fired yet withdrawn, holds its fire: {clear.Text}.");
                }
            // (A task on the target whose track has gone stale: its rounds not yet fired go at the datum, or not at all.)
            foreach (IssuedShot issued in IssuedShots.Where(i => !i.AtDatum).ToList())
            {
                if ((object)issued.Target == null || issued.Target.IsDestroyed || (object)issued.Shooter == null || issued.Shooter.IsDestroyed)
                    continue;
                var (live, age) = TrackOf(issued.Side, issued.Target, minutes);
                if (live)
                    continue;
                IssuedShots.Remove(issued);
                int rest = Withdraw(issued);
                if (rest == 0)
                    continue;
                int datum = issued.Order.StaleShare > 0 && age <= issued.Order.StaleMinutes ? Math.Max(1, (int)Math.Ceiling(rest * issued.Order.StaleShare - 1e-9)) : 0;
                // ((Allied battle AI, package 2) The re-issue at the datum asks the keep-clear rule as every shot does
                // (Issue: SalvoHeldClear, on where the player's units are now): held, the rounds stay aboard.)
                string refused = datum > 0 ? Issue(issued.Side, issued.Order, issued.Shooter, null, issued.Ammo, datum) : null;
                Plugin.Log.LogInfo($"{Ai(issued.Side)}{minutes:0.0} min: salvo {issued.Order.Number} on {issued.Order.TargetName}: its track gone stale, "
                                   + (refused != null ? $"the {rest} round(s) {issued.Shooter._campaignTag} hadn't fired yet held: {refused}."
                                       : datum > 0 ? $"{datum} of the {rest} round(s) {issued.Shooter._campaignTag} hadn't fired yet go at its datum." : $"the {rest} round(s) {issued.Shooter._campaignTag} hadn't fired yet held."));
            }
        }

        // One shot given (2.), or why not, logged: true when it was given.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Fire(PendingShot pending, double minutes, bool gone, bool urgent)
        {
            SalvoShot shot = pending.Shot;
            SalvoOrder order = pending.Order;
            string what = $"{Ai(pending.Side)}{minutes:0.0} min: salvo {order.Number} on {order.TargetName}: {shot.ShooterName}";
            ObjectBase shooter = pending.Shooter, target = pending.Target;
            int left = gone ? 0 : shooter.getAmmunitionAmountByName(shot.Ammo);
            var (live, age) = gone ? (false, double.MaxValue) : TrackOf(pending.Side, target, minutes);
            // ((Package K) A salvo planned on a track held by ESM alone goes at its datum (the ESM fix) while the track is live and still held
            // by ESM alone, the seekers searching: never an engage task on the target itself. (Its radar or
            // another sensor of its side's having it live by then: a shot at the target, B's live rule.))
            bool esm = order.Esm && live && HeldByEsmAlone(pending.Side, target);
            bool datum = esm || !live && order.StaleShare > 0 && age <= order.StaleMinutes;
            double nm = gone ? 0 : GeoPoint.DistanceNm(GameGeo.FromGame(shooter._geoPosition._latitude, shooter._geoPosition._longitude), order.Aim);
            string why = gone ? "sunk before its time" : left < 1 ? $"no {shot.Ammo} left"
                : !live && !datum ? (age == double.MaxValue ? "its side's plot no longer holds the target" : $"its side's track on the target {age:0} min stale")
                : shot.Weapon != null && nm > shot.Weapon.RangeNm ? $"the aim {nm:0} nm off, out of its reach"
                : shooter is Submarine && shooter._ai != null && !shooter._ai.SafeToFireCruiseMissile() ? "hunted, not safe to fire (the game's own test)" : null;
            if (why != null)
            {
                Plugin.Log.LogInfo($"{what} holds its part: {why}.");
                return false;
            }
            // (A live track: the target; else its datum, its doctrine's share of the rounds when the salvo was planned on a live one.)
            int rounds = Math.Min(shot.Rounds, left);
            if (datum && !order.Datum)
                rounds = Math.Max(1, (int)Math.Ceiling(rounds * order.StaleShare - 1e-9));
            // ((Allied battle AI, package 2) Refused by Issue: the keep-clear rule (one of the player's units an anti-ship missile could take
            // within its radius of the aim, as they are now, minutes after the salvo was planned), or the last guard (MayEngage, a shot at
            // the target itself): its part held, the salvo planned again at the next look.)
            if (Issue(pending.Side, order, shooter, datum ? null : target, shot.Ammo, rounds) is string refused)
            {
                Plugin.Log.LogInfo($"{what} holds its part: {refused}.");
                return false;
            }
            Plugin.Log.LogInfo($"{what} fires {rounds} {shot.Ammo}{(esm ? " at its ESM fix (held by ESM alone)" : datum ? $" at its datum (its track {age:0.#} min stale)" : "")}{(urgent ? " now, a missile seen coming at it" : "")}, "
                               + $"{nm:0} nm, planned to arrive at {order.ArrivalMinutes:0.0} min.");
            return true;
        }

        // An engage task given: at `target` (a live track), or with none at the salvo's datum (a bearing-only shot); a submarine's datum
        // clearing started and, the target not among its own contacts, its task needing the datalink.
        // ((Allied battle AI, package 2) Why it was refused, null: given. Refused by the keep-clear rule (SalvoHeldClear: at the target or
        // at the datum alike, the one way every salvo's missiles are released: a shot at its time, a datum or ESM-fix shot, the rest
        // of a salvo re-issued at its datum), or, a shot at the target itself, by the last guard (MayEngage: a target not of a side
        // hostile to the shooter's). Neither ever for an enemy side without allies in the battle; the keep-clear rule never for an
        // enemy side at all. A task the game makes none of is, as before, given and not kept.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Issue(string side, SalvoOrder order, ObjectBase shooter, ObjectBase target, string ammo, int rounds)
        {
            if (SalvoHeldClear(side, order, shooter, target, ammo) is KeepClear.Held clear)
                return $"holds its fire: {clear.Text}";
            EngageTask task;
            if (target != null)
            {
                if (!MayEngage(shooter, target, $"salvo {order.Number} on {order.TargetName}"))
                    return "its target is not of a side hostile to its own";
                task = shooter.InsertEngageTask(ammo, target, Vector3.zero, rounds, shooter.GetEngagePriority(target));
            }
            else
            {
                Vector3 aim = Utils.longLatToLocalV3(GameGeo.Position(order.Aim), Globals._currentCenterTile);
                aim.y = 0;
                task = shooter.InsertEngageTask(ammo, null, aim, rounds);
            }
            if (task == null)
                return null;
            if (shooter is Submarine submarine)
            {
                if (target != null && submarine._ai != null && !submarine._ai._internalContacts.ContainsKey(target))
                    task._requiresDatalink = true;
                if (!submarine._pendingClearDatum)
                {
                    submarine._pendingClearDatum = true;
                    submarine._clearDatumSawMissileTask = false;
                    submarine._clearDatumPendingSince = GameTime.missionElapsedTime;
                    submarine._clearDatumFrom = submarine.transform.position;
                }
            }
            IssuedShots.Add(new IssuedShot { Side = side, Order = order, Shooter = shooter, Target = target, Ammo = ammo, Uid = task._uid, AtDatum = target == null });
            return null;
        }

        // ((Allied battle AI, package 2) Core's keep-clear rule as a salvo's missiles are released
        // (Core/BattleAI/KeepClear.AntiShip, on where the player's ships and surfaced boats are now: FriendsNow): at the salvo's aim (where
        // its target is led to at the arrival, its datum), and, a shot at the target itself, at where its side's table holds the target.
        // Null: clear; always for an enemy side.
        // (The radius the round's own (AntiShipClearNm: `ammo` aboard `shooter`, its parameters as the game
        // has them): a shot at the target, its seeker's switch-on distance and a margin; a shot at a point (no `target`: a datum, an
        // ESM fix, a stale track's re-issue), its seeker's range too.))
        private static KeepClear.Held SalvoHeldClear(string side, SalvoOrder order, ObjectBase shooter, ObjectBase target, string ammo)
        {
            if (side == null || side != AlliedKeyNow)
                return null;
            double radiusNm = AntiShipClearNm(shooter, ammo, atPoint: (object)target == null);
            KeepClear.Held held = HeldClearAntiShip(side, order.Aim, radiusNm);
            if (held == null && (object)target != null && TablePosition(side, target) is GeoPosition at)
                held = HeldClearAntiShip(side, GameGeo.FromGame(at._latitude, at._longitude), radiusNm);
            // ((Self-defence) A salvo Core let go in self-defence (SalvoOrder.SelfDefence), a shot at its
            // attacker itself (never at a point): the exception asked again of this shooter and round, at the salvo's aim and where
            // the allied table holds the attacker, on where the player's units are now (FiresBackAt, told once a spell).)
            if (held != null && order.SelfDefence && (object)target != null)
            {
                List<KeepClear.Friend> friends = FriendsNow(side);
                double on = SwitchOnClearNm(shooter, ammo);
                if (KeepClear.SelfDefence(friends, order.Aim, Math.Max(on, ShotSwitchOn.TryGetValue(shooter, out double own) ? own : on)) == null
                    && FiresBackAt(shooter, target, TargetAt(side, target), on, friends))
                    return null;
            }
            return held;
        }

        // (4.) A task's rounds not yet fired withdrawn, by its uid (a task a launcher has taken back is re-queued under it): the queued
        // tasks of that uid, its rounds counted; every launcher executing it but one in its launch, a round each. The rounds withdrawn.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Withdraw(IssuedShot issued)
        {
            ObjectBase shooter = issued.Shooter;
            if ((object)shooter == null || shooter.IsDestroyed)
                return 0;
            int rounds = 0;
            foreach (EngageTask task in shooter._currentEngageTasks.Where(t => t != null && t._uid == issued.Uid).ToList())
            {
                rounds += Math.Max(0, task._shotsToFire);
                shooter.RemoveEngageTask(task);
            }
            if (shooter._obp?._weaponSystems != null)
                foreach (WeaponSystem system in shooter._obp._weaponSystems)
                    if (system != null && system._executingEngageTask && system._alignmentUID == issued.Uid && !system._cantInterruptEngage)
                    {
                        system.EndEngageTask();
                        rounds++;
                    }
            return rounds;
        }

        // What `side`'s tables hold of `target` now: live (a track not dormant), else how many minutes since it was last live at a look
        // (TrackSeen); MaxValue: no track on its tables at all.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (bool Live, double Age) TrackOf(string side, ObjectBase target, double minutes)
        {
            bool held = false;
            foreach (Taskforce table in TablesOf(side))
                if (target.GetMapVehicle(table) is Vehicle track)
                {
                    if (!track.IsDormant.Value)
                        return (true, 0);
                    held = true;
                }
            return held && target._campaignTag != null && TrackSeen.TryGetValue((side, target._campaignTag), out double seen) ? (false, Math.Max(0, minutes - seen)) : (false, double.MaxValue);
        }

        // (1.) A unit's launchers for its anti-ship missiles (`ammo`: its campaign loadout's, BattlePictures.WeaponOf AntiShip), as the game
        // has them now, with each round's flight profile; a submarine's rise to each missile's launch depth in its delay.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, BattlePictures.LauncherRead> LaunchersOf(ObjectBase unit, IEnumerable<string> ammo)
        {
            var reads = new Dictionary<string, BattlePictures.LauncherRead>();
            foreach (string name in ammo)
            {
                AmmunitionParameters ap = unit.getAmmunitionByName(name)?._ap;
                List<WeaponSystem> systems = ap == null ? null : unit.GetWeaponSystemsForAmmunition(name, copyList: false);
                if (systems == null || ap._type != Ammunition.Type.Missile)
                    continue;
                int launchers = 0, loaded = 0;
                double cycle = 0, reload = 0, delay = 0, ready = double.MaxValue;
                foreach (WeaponSystem system in systems)
                {
                    if (system == null || system._vwp == null || system.Inoperable.Value)
                        continue;
                    int inIt = system.getLoadedAmmoCount(name), stored = system.getMagazineAmmoCount(name);
                    if (inIt + stored <= 0)
                        continue;
                    launchers++;
                    loaded += inIt;
                    WeaponParameters vwp = system._vwp;
                    // (Each round taken: its pre-launch delay, the reaction drawn up to _maxReactiontime, the acquisition, ReactionTime's.)
                    double react = vwp._preLaunchDelay + vwp._maxReactiontime / 2.0 + ReactionTime.Acquisition(unit, vwp);
                    cycle = Math.Max(cycle, Math.Max(vwp._fireRatePerMinute > 0 ? 60.0 / vwp._fireRatePerMinute : 0, react));
                    reload = Math.Max(reload, vwp._magazineReloadTime);
                    delay = Math.Max(delay, react);
                    // (The first launcher ready, as AI.FastestLauncherReadyTime: a reloading one when its reload is done.)
                    ready = Math.Min(ready, system._isReloading ? Math.Max(0, system._remainingReloadTime) : 0);
                }
                if (launchers == 0)
                    continue;
                double rise = RiseOf(unit, ap), wait = ready == double.MaxValue ? 0 : ready;
                bool lofts = ap._maxLoftAltUnity > 0;
                reads[name] = new BattlePictures.LauncherRead
                {
                    Launchers = launchers, Loaded = loaded, CycleSeconds = Math.Max(MinCycleSeconds, cycle), ReloadSeconds = reload,
                    DelaySeconds = IssueSeconds + Math.Max(rise, wait) + delay, SpeedKn = ap._maxVelocityInKnots,
                    ReloadWaitSeconds = wait, RiseSeconds = rise,
                    TerminalSpeedKn = ap._terminalVelocityInKnots, TerminalNm = ap._terminalLoft ? 0 : Math.Min(10000, ap._terminalApproachDistMiles),
                    LoftSpeedKn = lofts ? ap._maxLoftVelocityInKnots : 0,
                    LoftBeyondNm = lofts ? Math.Max(ap._seaSkimmingStartDistToTargetUnity / UnityPerNm, ap._finalFlightPhaseDistToTarget) : 0,
                };
            }
            return reads;
        }

        // A submarine's rise to `ap`'s launch depth from where it is now (0: not a submarine, or already shallow enough).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double RiseOf(ObjectBase unit, AmmunitionParameters ap)
        {
            if (!(unit is Submarine) || ap == null)
                return 0;
            double depthFt = -unit.transform.position.y * FeetPerUnity, launchFt = ap._maxDepthUnity * FeetPerUnity;
            return Math.Max(0, depthFt - launchFt) * 0.3048 / RiseMetresPerSecond;
        }

        // (PictureOf) A unit's salvo reads, in their own try: its launchers, and a submarine's leave to fire. A failure leaves the salvos
        // out for the battle (the picture, and the commander, go on without them).
        private static void ReadSalvo(ObjectBase unit, BattleUnit planned, BattlePictures.UnitRead read)
        {
            if (HasFailed(SalvoLever) || !GameFacts.Has(GameFacts.BattleAiSalvo))
                return;
            try
            {
                Core.Data.IUnitCatalog catalog = CampaignSession.Sim.Catalog;
                IReadOnlyDictionary<string, int> aboard = planned.Hull?.Ammo ?? catalog.Ship(planned.UnitIni).Ammo;
                List<string> ammo = aboard.Where(e => e.Value > 0).Select(e => e.Key).Where(a => BattlePictures.WeaponOf(catalog, a)?.Kind == WeaponKind.AntiShip).ToList();
                if (!ammo.Any())
                    return;
                read.Launchers = LaunchersOf(unit, ammo);
                if (unit is Submarine && unit._ai != null)
                {
                    read.MayFire = SafeToFire(unit);
                    if (!read.MayFire)
                        read.MayFireWhy = UnsafeWhy(unit);
                }
            }
            catch (Exception e)
            {
                Failed(SalvoLever, e);
                WithdrawIssued("reading its launchers failed");
                ResetSalvos();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SafeToFire(ObjectBase unit) => unit._ai.SafeToFireCruiseMissile();

        // ((Package L6; the sixth test: the SSN held for strike 1 never fired, the log saying nothing) Which part of the game's
        // AI.SafeToFireCruiseMissile failed (the game's code, 0.8.6: enemies investigating it, a torpedo on it, or the nearest enemy it holds, or
        // that investigates it, within 15 nm), for the log; null: not read (its read in a method and a try of its own: the salvos go on).
        private static string UnsafeWhy(ObjectBase unit)
        {
            try
            {
                return UnsafeRead(unit);
            }
            catch (Exception)
            {
                return null;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string UnsafeRead(ObjectBase unit)
        {
            AI ai = unit._ai;
            int investigating = ai._enemiesInvestigatingThisUnit.Count;
            if (investigating > 0)
                return $"{investigating} of the enemy investigating it";
            if (unit.ThreatingTorpedo != null)
                return "a torpedo coming at it";
            return $"an enemy {ai.NearestThreatDistanceNM():0.#} nm off (the game's 15 nm)";
        }
    }
}
