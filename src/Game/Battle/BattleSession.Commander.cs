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
        // --- The battle AI's commander (0.25, Battle AI overhaul, package A) -----------------
        // With the option on (Session.ModOptions.BattleAi, taken as the mission is written: WriteMission), the computer's surface groups
        // (Core/BattleAI/BattlePictures.Commanded: not convoys, nor landings; their submarines are package D's) are driven by a commander
        // every CommanderMinutes of the battle's own clock (MissionTime: time compression counted; at 60x a look every half second of
        // the watcher), for each computer side:
        // 1. its picture (BattlePictures.Of): its own ships as the game has them (where, course and speed, damage, rounds fired since they
        //    came in: StartCounts less Count, its formation's leader, waypoints left, a weapon its side sees coming at it: the game's own
        //    HasObservedIdentifiedInboundWeapon), its ships sunk, and the player's campaign units only as its own plotting table holds them
        //    (ObjectBase.GetMapVehicle(its taskforce): the track's Position, IsClassified, Identified, IsDormant, and its course and speed
        //    from UnityVelocityVector, the table's own estimate; a track never seen live is no contact); no cheating;
        // 2. its orders (BattleCommander.Plan, its memory kept for the battle), given their deep-water ways (BattleRoutes, on the campaign's
        //    grid and the game's seabed round the battle, as the plan's own);
        // 3. each applied to the group's formation leader (its escorts keep their stations) through the game's levers, each in its own
        //    try/catch and gated by its game members (GameFacts.BattleAiHelm, BattleAiEmcon), a lever that fails left out for the battle:
        //    a way (RemoveWaypoints, then SetWaypointTask(WaypointData{_geoposition, _allowFormationManeuver: not on the first leg,
        //    _setTelegraph}) point by point, as a trigger sets the mission's: SetWay; a course of the commander's own let go first, as
        //    the vessel steers by a held course before its waypoints), a course (CourseCommand = SetCourse), a telegraph (setTelegraph:
        //    Vessel.setTelegraph's TelegraphSpeed), the radars (Radars: the game's forced EMCON for silence, AI._excludeFromAIRadarRoutine
        //    and setEMCON as a mission trigger's Force EMCON, which the game breaks for a weapon its side sees coming; lifted to radiate,
        //    the search radars switched on and held on at each look). A group whose helm it takes has its mission's hold triggers disabled
        //    (Trigger.Disabled; MissionWriter.TakesUp), so that its loop doesn't call it back.
        // A leader the keel watch is steering off shallows (a course held, or its turn's way), one the player has taken, or one in its
        // torpedo evasion or baffles-clearing turn keeps that: the order waits for the next look (PendingHelm). Every decision and order is
        // logged ("Battle AI: 12 min: Kirov Group (Soviet): Close -> StandOff, odds 0.60 ..."). Its groups sent at us count in the fight
        // (Readback.SentAtUs, BattleExit.InTheFight). Should the commander fail (CommanderPart) or its helm (HelmLever),
        // the battle falls back to the classic one: the commanded groups' charge and withdrawal triggers, written disabled
        // (MissionWriter), are enabled, and the hold triggers it disabled too (FallBack).
        // (Package B) After its groups' orders, each look plans its side's massed salvos on the same picture and memory (PlanSalvos,
        // BattleSession.Salvo: shots timed on the half-second watcher, the game's single anti-ship shots held meanwhile).
        // (Package C) Between the two, its air operations (PlanAirOps, BattleSession.AirOps: strikes, searches, CAP, escorts, intercepts),
        // for its sides with groups to command and, with them on, its sides with decks in the battle (a field alone); its strikes on their
        // way with anti-ship missiles join the salvos (SalvoPlanner.Plan's `extra`). Should the commander fall back, the air is the game's.
        // (Allied battle AI, package 2) A "side" here and in every partial of the commander is a COMMAND
        // KEY (BattleSession.Sides.CommandKey; Core/Sim/BattleSides.KeyOf): an enemy side's id, or, in a mission written with an allied
        // side, the allied key, for the units of the player's side under other commanders. The commander runs for the allied key as
        // for an enemy's: one more side of the staged look, after the enemy's (WatchCommander), its own memory, its own table
        // (TablesOf: Taskforce3). Its own units are those of its key, its others only units of another campaign side, the player's
        // units its friends (PictureOf; BattlePictures.Of); no partial compares a side itself (BattleSession.Sides: Commands, Foe,
        // AiRun, EnemyUnit). Every order to fire at a target object passes the guard first (MayEngage). An allied group has no classic
        // trigger and no classic battle to fall back to: a failure in the allied side's look gives the allied side alone back to the
        // game's own unit AI (ReleaseAllies), the enemy's commander carrying on. Its lines in the log start "Allied battle AI: ".
        public const double CommanderMinutes = 1;
        private const string CommanderPart = "the battle AI's commander (its side's picture and orders)",
                             HelmLever = "the battle AI's helm (ways, courses, telegraphs)", EmconLever = "the battle AI's radars (EMCON)",
                             HoldsLever = "the battle AI taking a group's helm from its mission's hold triggers",
                             FallBackPart = "the battle AI's fallback to the classic triggers";
        // A unit's velocity vector in a knot (ObjectBase.setVelocityInKnots: _velocityVecInUnity = _velocityInKnots * 0.0076554087 *
        // forward; a track's UnityVelocityVector is its unit's, Vehicle.UpdateFromECS, with the TMA's error on top).
        private const float UnityPerKnot = 0.0076554087f;

        // The groups the battle AI drives in this battle (set as its mission is written with the option on); null: the classic battle.
        private static HashSet<int> _commanded;
        // Each computer side's commander's memory, by side; the battle minute each of our units was last on a side's table live, by side
        // and tag; the groups whose helm it has taken; orders that waited (a leader busy with the keel watch or an evasion), by group; the
        // courses it set, by ship (to let go of its own only); each group's radars as last ordered (held at each look).
        private static readonly Dictionary<string, CommanderMemory> Commanders = new Dictionary<string, CommanderMemory>();
        private static readonly Dictionary<(string Side, string Tag), double> TrackSeen = new Dictionary<(string, string), double>();
        private static readonly HashSet<int> HelmTaken = new HashSet<int>();
        private static readonly Dictionary<int, (string Side, CommandOrder Order)> PendingHelm = new Dictionary<int, (string, CommandOrder)>();
        private static readonly Dictionary<ObjectBase, SetCourse> CommanderCourses = new Dictionary<ObjectBase, SetCourse>();
        private static readonly Dictionary<int, Emcon> EmconHeld = new Dictionary<int, Emcon>();
        // ((Package B) The other side's units as last seen afloat, by tag: a unit just destroyed is still asked for its
        // track, which a side's table keeps until the game drops it (PlottingTable.Update), so the side learns of a sinking from its own
        // table, not from the truth.)
        private static readonly Dictionary<string, ObjectBase> TrackObjects = new Dictionary<string, ObjectBase>();
        // (Our units each side has watched go (destroyed while its track on them was live), by side and tag.)
        private static readonly HashSet<(string Side, string Tag)> WatchedGone = new HashSet<(string, string)>();
        private static float _commanderNext = -1;
        // ((Package E: a helm (waypoint lever) failure now releases only the surface part, not
        // air/subs/ASW) Two ways out: _fellBack, the commander itself threw (its picture or Plan): the whole battle the classic one
        // (FallBack: surface, salvos, air, submarines and ASW); _surfaceReleased, its helm failed: only its surface groups given back to
        // their classic triggers (ReleaseSurface), its air operations, submarines, ASW and the salvos of its submarines going on.)
        private static bool _commanderTold, _fellBack, _surfaceReleased;
        // ((Package E) Groups told their order waits (once a busy spell, as SubBusyTold for a boat).)
        private static readonly HashSet<int> HelmBusyTold = new HashSet<int>();
        // ((Package E, deception) Each decoy's picket by group: its tag, the threat bearing and distance it is out on, its station as it was
        // (to put it back) and the leader heading its station was last placed for.)
        private sealed class Decoy
        {
            public string Tag;
            public double BearingDeg, Nm;
            public ObjectBase Picket, Leader;
            public Vector3 Station;
            public float PlacedFor;
            // ((Package L1) How far out it was placed: DecoyNm, or short of shallows on its bearing (HelmReach).)
            public double PlacedNm;
            // ((Package L4) Its station's rotation override as the formation had it (put back with its station).)
            public (bool Enabled, bool Rotates) Override;
        }

        private static readonly Dictionary<int, Decoy> Decoys = new Dictionary<int, Decoy>();
        private const string DecoyLever = "the battle AI's decoy pickets (a station moved, its radars on)",
                             DefendLever = "the battle AI's defensive helm (a course against missiles seen coming)";

        // Whether this battle's computer groups are the commander's (not once it has fallen back to the classic triggers, nor its helm failed).
        public static bool CommanderOn => _commanded != null && _commanded.Count > 0 && !_fellBack && !_surfaceReleased;

        // ((Package E) The groups its pictures mark commanded: none once its surface part is released.)
        private static ICollection<int> CommandedNow => _surfaceReleased ? new HashSet<int>() : _commanded;

        // (WriteMission) The groups the commander takes: with the option on and its game members there (its picture's and its helm's:
        // without a helm the mission's disabled triggers would leave the groups with nobody to steer them), the plan's commanded groups;
        // else none (null), the classic battle.
        // ((Allied battle AI, package 2) In two steps (WriteMission): whether the battle AI commands this battle (BattleAiFor: what the
        // settling of the allied side needs to know), then, once the plan is settled, the groups it drives (CommandedAfterSettle): the
        // enemy's groups with battle orders, and the allied groups, which have theirs from the settling alone (BattleSides.Settle,
        // BattleOrders.Allies; Core's BattlePictures.Commanded counts both).)
        private static bool BattleAiFor()
        {
            // ((0.25.0, the battle AI's first test) Why it is the classic battle with the option on, told on screen: BattleSession.AiNotices.)
            _classicWhy = null;
            _partsMissing = new List<string>();
            if (!ModOptions.Current.BattleAi)
                return false;
            if (!GameFacts.Has(GameFacts.BattleAiPicture) | !GameFacts.Has(GameFacts.BattleAiHelm))
            {
                NoteClassic(GameFacts.BattleAiMissing);
                return false;
            }
            _partsMissing = GameFacts.BattleAiPartsMissing;
            return true;
        }

        private static HashSet<int> CommandedAfterSettle(BattlePlan plan, bool battleAi) => battleAi ? BattlePictures.Commanded(plan) : null;

        private static void ResetCommander()
        {
            Commanders.Clear();
            ScatteredConvoys.Clear();
            TrackSeen.Clear();
            HelmTaken.Clear();
            PendingHelm.Clear();
            CommanderCourses.Clear();
            EmconHeld.Clear();
            TrackObjects.Clear();
            WatchedGone.Clear();
            HelmBusyTold.Clear();
            Decoys.Clear();
            Restations.Clear();
            // ((Package L4) The re-tasks held to their station's rotation, told once a battle.)
            _rotationsHeld = 0;
            _rotationHeldTold = false;
            DefendPrevious.Clear();
            DefendHeld.Clear();
            DefendBusyTold.Clear();
            DefendLeaderOf.Clear();
            ResetSalvos();
            ResetAirOps();
            ResetSubs();
            ResetAsw();
            ResetDetach();
            ResetEw();
            ResetAiNotices();
            // ((Package L1) Its helm's grid, ways and formations drawn in.)
            ResetHelm();
            // ((Package L3) Its formations' snapshots for the leader watch, its staged look.)
            ResetLeaders();
            // ((Allied battle AI, package 2) The allied commander's release, its guard's one line: afresh with a restart.)
            ResetAllies();
            _lookRun = null;
            _commanderNext = -1;
            _commanderTold = _fellBack = _surfaceReleased = false;
        }

        // The enemy groups the commander has sent at us, for the readback (null: the classic battle, or none). ((Package E)
        // Its submarines' groups too (PlanSubs adds those it sends at us, CommanderMemory.Engaged): a battle with only boats driven
        // has no commanded surface group.)
        // ((Package L2) The landings its commanders turned home for good, why (GroupMemory.TurnedHome): their campaign
        // task gives the beach up (Readback.TurnedBack, Battles.TurnBack). Null: the classic battle.)
        // ((Allied battle AI, package 2) Both from the ENEMY's commanders' memories alone (EnemyMemories), never the allied commander's:
        // what the exit reads as "enemy groups sent at us" (BattleExit.InTheFight) are the enemy's groups, and an allied landing its
        // own commander turned home gives up nothing in the campaign here (its campaign order is its commander's to change, not the
        // battle's: Battles.TurnBack is the enemy AI's task).)
        private static Dictionary<int, string> TurnedBack() =>
            _commanded == null ? null
                : EnemyMemories().SelectMany(m => m.Groups.Where(g => g.Value.TurnedHome != null)).GroupBy(g => g.Key).ToDictionary(g => g.Key, g => g.First().Value.TurnedHome);

        private static HashSet<int> SentAtUs() =>
            _commanded == null ? null : new HashSet<int>(EnemyMemories().SelectMany(m => m.Engaged));

        // The memories of the enemy's commanders: every one but the allied key's.
        private static IEnumerable<CommanderMemory> EnemyMemories() => Commanders.Where(c => !BattleSides.IsAlliedKey(c.Key)).Select(c => c.Value);

        // (The Watcher) A look of the commander's, the classic battle should it fail. ((Package L3: a significant
        // freeze every game minute at time compression) Only started here: its parts run one a frame (CommanderFrame, from the Watcher's
        // Update: a side's picture, then its surface groups, its air, its submarines and ASW, its salvos), so that no frame carries the
        // whole look; each part timed (Stopwatch), one "perf" line a look when they add up to more than PerfLookMs.)
        private static void CommanderLook()
        {
            // ((Package C) Its air operations look too with no surface group of its own to command: a side with decks only.)
            if (!(CommanderOn || AirOpsOn || SubOpsOn || AswOn) || HasFailed(CommanderPart) || !GameFacts.Has(GameFacts.BattleAiPicture))
                return;
            try
            {
                WatchCommander();
            }
            catch (Exception e)
            {
                _lookRun = null;
                Failed(CommanderPart, e);
                FallBack("the commander failed");
            }
        }

        // (Package L3) A look under way: its sides, the one it is at and the stage there, what the stages before handed on, its parts' times.
        private sealed class LookRun
        {
            public double Minutes;
            public NavGrid Nav;
            public Func<GeoPoint, double> Seabed;
            public Dictionary<string, ObjectBase> Alive;
            public List<string> Grouped, Sides;
            public int Side, Stage, Frames;
            public BattlePicture Picture;
            public CommanderMemory Memory;
            public bool Salvos;
            public List<SalvoShooter> Aircraft;
            public double FrameMostMs;
            // ((Allied battle AI, package 2) What the timed parts of the side it is at are named with: "allied " for the allied key's.)
            public string PartTag = "";
            public readonly List<(string Part, double Ms)> Parts = new List<(string, double)>();
            // (Laps within a part (LookLap): what its time is made of; not added to the total.)
            public readonly List<(string Part, double Ms)> Details = new List<(string, double)>();
            public readonly System.Diagnostics.Stopwatch LapClock = new System.Diagnostics.Stopwatch();
        }

        private static LookRun _lookRun;
        // A look's parts adding up to more than PerfLookMs are logged (those over PerfPartMs named); its stages, LookStages a side.
        public const double PerfLookMs = 15, PerfPartMs = 2;
        private const int LookStages = 5;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchCommander()
        {
            // ((Allied battle AI, package 3) A request of the player's the allies took: the allied side's look at once, its own alone (the
            // enemy's looks keep their minute), once the look under way is over: BattleSession.Requests.)
            bool due = MissionTime >= _commanderNext, alliedOnly = !due && _alliedLookAsked && AlliesCommanded;
            if (Plan == null || !(CommanderOn || AirOpsOn || SubOpsOn || AswOn) || _startTime < 0 || !_loadDone || !(due || alliedOnly) || CampaignSession.Sim == null
                || _lookRun != null)
                return;
            _alliedLookAsked = false;
            if (due)
                _commanderNext = MissionTime + (float)(CommanderMinutes * 60);
            if (!((CampaignSession.Sim as CampaignSim)?.Nav is NavGrid nav))
                return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double minutes = (MissionTime - _startTime) / 60.0;
            if (!_commanderTold && CommanderOn)
            {
                _commanderTold = true;
                // ((Allied battle AI, package 2) The enemy's groups in its line, as ever; the allied commander's in its own.)
                List<IGrouping<int, BattleUnit>> driven = Plan.Units.Where(u => _commanded.Contains(u.GroupId)).GroupBy(u => u.GroupId).ToList();
                List<IGrouping<int, BattleUnit>> theirs = driven.Where(g => !BattleSides.IsAlliedKey(CommandKey(g.First()))).ToList();
                // (Not with none of the enemy's (allied surface groups alone: "drives 0 surface group(s) ...: ."); with
                // some, word for word as before.)
                if (theirs.Count > 0)
                    Plugin.Log.LogInfo($"Battle AI: the new commander drives {theirs.Count} surface group(s) of the computer, a look every {CommanderMinutes:0} min of the battle's clock: "
                                       + string.Join(", ", theirs.Select(g => $"{g.First().GroupName} ({Doctrine.Of(g.First().Nation).Name} doctrine)")) + ".");
                if (AlliesCommanded && driven.Count > theirs.Count)
                    Plugin.Log.LogInfo($"{BattleSides.AlliedLogPrefix}the commander of the allied side drives {driven.Count - theirs.Count} surface group(s) of ours under other commanders, "
                                       + "looked at after the enemy's at each look: "
                                       + string.Join(", ", driven.Except(theirs).Select(g => $"{g.First().GroupName} ({Doctrine.Of(g.First().Nation).Name} doctrine)")) + ".");
            }
            Func<GeoPoint, double> seabed = (CampaignSession.Sim as CampaignSim)?.Battles.Seabed?.Around(Plan.Engagement.Point) is Seabed water ? water.DepthM : (Func<GeoPoint, double>)null;
            // ((Package C) The sides with groups it commands, and with its air operations on, those with decks in the battle (carriers and
            // airfields: a side may have no surface group to command, a base's field alone).)
            // ((Allied battle AI, package 2) A side is a command key (CommandKey): each enemy side's id, and, when and only when the
            // mission has an allied side still commanded (AlliesCommanded: written, not given back), the allied key, for the units of
            // ours under other commanders (never the player's own: AiRun). Without an allied side the keys are the campaign sides and
            // the lists are what they were. The enemy's sides are looked at first, the allied key last (Sides' order): the look stays
            // staged, one stage of one side a frame, so the allied side adds LookStages frames to a look and nothing to any frame.)
            bool Commanded(BattleUnit u) => AiRun(u) && (AlliesCommanded || !BattleSides.IsAlliedKey(CommandKey(u)));
            List<string> grouped = CommanderOn
                ? Plan.Units.Where(u => Commanded(u) && _commanded.Contains(u.GroupId)).Select(CommandKey).Distinct().ToList()
                : new List<string>();
            IEnumerable<string> airSides = AirOpsOn
                // ((Reports #9 and #22) Or with a raid alone in the battle: no ship nor field of its side need be here.)
                ? Plan.Units.Where(u => Commanded(u) && (u.Kind == BattleUnitKind.Field || u.Kind == BattleUnitKind.Ship
                                                         || u.Kind == BattleUnitKind.Aircraft && u.MissionType is "AntiShip" or "AntiGround")).Select(CommandKey)
                : Enumerable.Empty<string>();
            // ((Package D) And with its submarines and ASW on, those with submarines, ships or fields in the battle: a side may have boats alone.)
            IEnumerable<string> underwater = SubOpsOn || AswOn
                ? Plan.Units.Where(u => Commanded(u) && (u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Field)).Select(CommandKey)
                : Enumerable.Empty<string>();
            _lookRun = new LookRun
            {
                Minutes = minutes, Nav = nav, Seabed = seabed, Alive = AliveByTag(), Grouped = grouped,
                Sides = grouped.Concat(airSides).Concat(underwater).Distinct().Where(s => !alliedOnly || BattleSides.IsAlliedKey(s)).OrderBy(BattleSides.IsAlliedKey).ToList(),
            };
            _lookRun.Parts.Add(("start", clock.Elapsed.TotalMilliseconds));
        }

        // (The Watcher's Update, each frame) One stage of the look under way.
        private static void CommanderFrame()
        {
            LookRun run = _lookRun;
            if (run == null)
                return;
            if (HasFailed(CommanderPart) || _fellBack || !(CommanderOn || AirOpsOn || SubOpsOn || AswOn) || Plan == null)
            {
                _lookRun = null;
                return;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // ((Allied battle AI, package 2) A stage of the allied side's look: whatever fails in it (thrown, or a part of the commander
            // reporting its failure: Failed) is the allied commander's failure alone. The allied side is given back to the game's own
            // unit AI (ReleaseAllies), its remaining stages skipped, and the look goes on; the enemy's commander never falls back for it.
            // A side already given back in this look (the watcher's half second between two frames) is skipped the same way.)
            bool allied = run.Side < run.Sides.Count && BattleSides.IsAlliedKey(run.Sides[run.Side]);
            if (allied && !AlliesCommanded)
            {
                SkipSide(run);
                allied = false;
            }
            _alliedLook = allied;
            _alliedFailure = null;
            try
            {
                StepLook(run);
            }
            catch (Exception e)
            {
                if (!allied)
                {
                    _alliedLook = false;
                    _lookRun = null;
                    Failed(CommanderPart, e);
                    FallBack("the commander failed");
                    return;
                }
                _alliedFailure ??= (AlliedCommanderPart, e);
            }
            finally
            {
                _alliedLook = false;
            }
            if (allied && _alliedFailure.HasValue)
            {
                var (what, error) = _alliedFailure.Value;
                _alliedFailure = null;
                ReleaseAllies($"{what} failed", error);
                SkipSide(run);
            }
            run.Frames++;
            run.FrameMostMs = Math.Max(run.FrameMostMs, clock.Elapsed.TotalMilliseconds);
            if (_fellBack || run.Side >= run.Sides.Count)
            {
                _lookRun = null;
                if (!_fellBack)
                    LookPerf(run);
            }
        }

        // ((Allied battle AI, package 2) The side the look is at left where it is: on to the next one, from its first stage.)
        private static void SkipSide(LookRun run)
        {
            run.Side++;
            run.Stage = 0;
            run.Picture = null;
            run.Memory = null;
            run.Aircraft = null;
            run.PartTag = "";
        }

        private const string AlliedCommanderPart = "the allied battle AI's commander (the allied side's picture and orders)";

        // A part of the look, timed. ((Allied battle AI, package 2) The allied side's parts under their own names ("allied plan",
        // "allied air": LookRun.PartTag), so that the look's perf line tells the two commanders' costs apart.)
        private static void Timed(LookRun run, string part, Action action)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            run.LapClock.Restart();
            try
            {
                action();
            }
            finally
            {
                run.LapClock.Stop();
                run.Parts.Add((run.PartTag + part, clock.Elapsed.TotalMilliseconds));
            }
        }

        // ((Package L3) Within a timed part of the look under way (PictureOf, PlanAirOps): the time since its last lap, as part.)
        private static void LookLap(string part)
        {
            if (!(_lookRun is LookRun run) || !run.LapClock.IsRunning)
                return;
            run.Details.Add((run.PartTag + part, run.LapClock.Elapsed.TotalMilliseconds));
            run.LapClock.Restart();
        }

        // The stages of a side's look, one a frame: 0 its picture (its strobes, its detachments, its hunts), 1 its surface groups (their
        // orders, ways and holds), 2 its air operations, 3 its submarines and ASW, 4 its salvos. The units afloat read once a look (those
        // destroyed since dropped at each stage).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StepLook(LookRun run)
        {
            if (run.Side >= run.Sides.Count)
                return;
            string side = run.Sides[run.Side];
            double minutes = run.Minutes;
            run.PartTag = BattleSides.IsAlliedKey(side) ? "allied " : "";
            if (run.Stage > 0)
                foreach (string gone in run.Alive.Where(e => (object)e.Value == null || e.Value.IsDestroyed).Select(e => e.Key).ToList())
                    run.Alive.Remove(gone);
            Dictionary<string, ObjectBase> alive = run.Alive;
            switch (run.Stage)
            {
                case 0:
                {
                    // ((Package E) Its launchers read only for a side whose salvos are planned below.)
                    run.Salvos = SalvoSide(side, run.Grouped);
                    run.Aircraft = null;
                    BattlePicture picture = null;
                    Timed(run, BattleSides.IsAlliedKey(side) ? "picture" : $"picture {side}", () => picture = PictureOf(side, minutes, alive, run.Salvos));
                    run.Picture = picture;
                    // ((Package K) Its electronic warfare on or off for its commanders; the strobes its ships and aircraft took (BattleSession.Ew).)
                    picture.EwOps = EwOn;
                    if (picture.EwOps)
                        Timed(run, "strobes", () =>
                        {
                            try { StrobesFor(side, picture, alive, minutes); }
                            catch (Exception e) { Failed(EwLever, e); ReleaseEw("reading its strobes failed"); picture.EwOps = false; picture.Strobes.Clear(); }
                        });
                    // ((Package H) The keel watch's water (the game's terrain, its seabed, the heightmap) for the side plan's points and the escorts'
                    // stations: deep water only. A failed read is no water known there (deep), not the commander's failure.)
                    Func<GeoPoint, double> keel = KeelWater(run.Nav);
                    picture.Water = p => { try { return keel(p); } catch (Exception) { return double.MaxValue; } };
                    if (!Commanders.TryGetValue(side, out CommanderMemory memory))
                        Commanders[side] = memory = new CommanderMemory();
                    run.Memory = memory;
                    // ((Allied battle AI, package 3) The allied side's picture kept for the player's requests between two looks, his
                    // flagship read once: BattleSession.Requests.)
                    if (BattleSides.IsAlliedKey(side))
                        NoteAlliedPicture(picture, memory);
                    // ((Package I) Its ships sent home damaged out of their groups before any of its commanders plans (Detachments: one owner).)
                    Detachments.Exclude(picture, memory);
                    // ((Package D) Its hunts first: the groups they take are sailed by the surface commander below (Posture.Hunt).)
                    if (AswOn)
                        Timed(run, "hunts", () =>
                        {
                            try { PlanHunts(side, picture, memory, minutes); } catch (Exception e) { Failed(AswLever, e); ReleaseAsw("its ASW failed"); }
                        });
                    break;
                }
                case 1:
                {
                    BattlePicture picture = run.Picture;
                    CommanderMemory memory = run.Memory;
                    // ((Package E) Its surface groups while they are its (none once its surface part is released: CommandedNow).)
                    if (CommanderOn)
                    {
                        IReadOnlyList<CommandOrder> planned = null;
                        Timed(run, "plan", () => planned = BattleCommander.Plan(picture, null, memory));
                        // (An order that waited, given again unless a new one moves its group.)
                        var orders = planned.ToList();
                        foreach (var pending in PendingHelm.Where(p => p.Value.Side == side).ToList())
                        {
                            if (!planned.Any(o => o.GroupId == pending.Key && CommandOrders.Moves(o)))
                                orders.Add(pending.Value.Order);
                            PendingHelm.Remove(pending.Key);
                        }
                        var dropped = new List<string>();
                        List<CommandOrder> routed = null;
                        // ((Package L3) Its ways on the campaign's grid; on the game's seabed too (SeaWays.Refine: a fine search on this thread)
                        // only without the helm, which plans every way on the battle's grid off the main thread; and a move within the helm's
                        // window given as its end alone, the helm routing it (no campaign-grid search here).)
                        BattleGrid grid = HelmRoutes ? _helmGrid : null;
                        Func<GeoPoint, bool> direct = grid == null ? null : (Func<GeoPoint, bool>)(p => grid.Covers(p, HelmDirectMarginNm));
                        Timed(run, "routes", () => routed = BattleRoutes.Route(run.Nav, picture, orders, grid != null ? null : run.Seabed, dropped, direct));
                        foreach (string note in dropped)
                            Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {note}.");
                        Timed(run, "apply", () =>
                        {
                            foreach (CommandOrder order in routed)
                            {
                                Apply(side, picture, order, alive, minutes);
                                if (_fellBack || _surfaceReleased)
                                    break;
                            }
                        });
                        // ((1.0.1 aswflank) Its hunts' ships held to their hunt's telegraph in the game's own chase (BattleSession.Asw).)
                        if (AswOn && CommanderOn)
                            try { NoteChaseCaps(side, picture, memory, alive); } catch (Exception e) { Failed(AswLever, e); ReleaseAsw("its ASW failed"); }
                    }
                    if (_fellBack)
                        return;
                    // ((Allied battle AI, package 3) The ships held back weapons tight as the memory has the requests after this plan (a
                    // request ended, a group gone): its own part, never the allied commander's failure. BattleSession.Requests.)
                    if (BattleSides.IsAlliedKey(side) && !_tightFailed)
                        try { RefreshTight(memory); } catch (Exception e) { _tightFailed = true; TightWanted.Clear(); Plugin.Log.LogWarning($"{AlliedPrefix}{TightPart} failed ({e.GetBaseException().Message})."); }
                    Timed(run, "holds", () =>
                    {
                        // (The radars held: what the game's own timers and alert undo between two looks.)
                        if (CommanderOn && !HasFailed(EmconLever) && GameFacts.Has(GameFacts.BattleAiEmcon))
                            try { HoldRadars(picture, alive); } catch (Exception e) { Failed(EmconLever, e); }
                        // ((Package E) Its decoy pickets' stations held on their leaders' headings.)
                        if (CommanderOn && Decoys.Count > 0 && !HasFailed(DecoyLever))
                            try { HoldDecoys(picture, alive); } catch (Exception e) { Failed(DecoyLever, e); ReleaseDecoys(); }
                        // ((Package H) Its escorts' threat-axis stations held on their leaders' headings (BattleSession.Stations).)
                        if (CommanderOn && Restations.Count > 0 && StationsOn)
                            try { HoldStations(); } catch (Exception e) { Failed(StationLever, e); ReleaseStations(); }
                    });
                    break;
                }
                case 2:
                    // ((Package C) Its air operations, on the same picture and memory: its strikes on their way join its salvos below.)
                    if (AirOpsOn)
                        Timed(run, "air", () =>
                        {
                            try { run.Aircraft = PlanAirOps(side, run.Picture, run.Memory, alive, minutes); }
                            catch (Exception e) { Failed(AirOpsLever, e); ReleaseAirOps("its air operations failed"); run.Aircraft = null; }
                        });
                    break;
                case 3:
                    // ((Package D) Its submarines, then its ASW aircraft (their decks read after the air commander's launches: no double tasking).)
                    if (SubOpsOn)
                        Timed(run, "subs", () =>
                        {
                            try { PlanSubs(side, run.Picture, run.Memory, run.Nav, run.Seabed, alive, minutes); } catch (Exception e) { Failed(SubLever, e); ReleaseSubs("its submarines failed"); }
                        });
                    if (AswOn)
                        Timed(run, "asw", () =>
                        {
                            try { PlanAsw(side, run.Picture, run.Memory, alive, minutes); } catch (Exception e) { Failed(AswLever, e); ReleaseAsw("its ASW failed"); }
                        });
                    break;
                case 4:
                    // ((Package B) Its salvos, on the same picture and memory: planned, queued for the half-second watcher, the hold set. Only for a
                    // side with groups it commands, as before package C.)
                    // (((Package D) And a side with submarines alone, its SSGNs having closed to their missiles' reach: SubCommander.))
                    if (run.Salvos && SalvosOn)
                        Timed(run, "salvos", () =>
                        {
                            try { PlanSalvos(side, run.Picture, run.Memory, alive, minutes, run.Aircraft); }
                            catch (Exception e) { Failed(SalvoLever, e); WithdrawIssued("its salvos failed"); ResetSalvos(); }
                        });
                    // ((Allied battle AI, package 2, the third fix round) The allied side's single shots kept clear of the player's units, every
                    // ship and boat of it, its salvos planned or not (BattleSession.Salvo: KeepShotsClear). Never for an enemy's key.)
                    if (BattleSides.IsAlliedKey(side))
                        Timed(run, "kept clear", () =>
                        {
                            try { KeepShotsClear(side, run.Picture, alive); }
                            catch (Exception e) { SalvoClear.Clear(); Failed("keeping the allies' single shots clear", e); }
                        });
                    break;
            }
            if (++run.Stage >= LookStages)
            {
                run.Stage = 0;
                run.Side++;
                run.Picture = null;
                run.Memory = null;
                run.Aircraft = null;
            }
        }

        // ((Package L3) Whether the helm plans the commander's ways on the battle's grid (then BattleRoutes and RouteSub leave the seabed's
        // fine search to it).)
        private static bool HelmRoutes => HelmOn && _helmGrid != null;

        // ((Package L3) A move's ends this far inside the helm's window: given to the helm as its end alone (BattleRoutes' `direct`).)
        private const double HelmDirectMarginNm = 3;

        // One "perf" line for a look whose parts add up to more than PerfLookMs: the parts over PerfPartMs (a side's picture by side).
        private static void LookPerf(LookRun run)
        {
            double total = run.Parts.Sum(p => p.Ms);
            // ((Package L4) The air stations placed at this look and those left where they were (BattleSession.PlaceAirStations).)
            int placed = _stationsPlaced, kept = _stationsKept, shipsPlaced = _shipStationsPlaced, shipsKept = _shipStationsKept, held = _rotationsHeld;
            _stationsPlaced = _stationsKept = _shipStationsPlaced = _shipStationsKept = _rotationsHeld = 0;
            if (total <= PerfLookMs)
                return;
            List<string> details = run.Details.GroupBy(p => p.Part).Select(g => (Part: g.Key, Ms: g.Sum(p => p.Ms))).Where(p => p.Ms > PerfPartMs)
                .OrderByDescending(p => p.Ms).Select(p => $"{p.Part} {p.Ms:0.0}").ToList();
            List<string> parts = run.Parts.GroupBy(p => p.Part).Select(g => (Part: g.Key, Ms: g.Sum(p => p.Ms))).Where(p => p.Ms > PerfPartMs)
                .OrderByDescending(p => p.Ms).Select(p => $"{p.Part} {p.Ms:0.0}").ToList();
            Plugin.Log.LogInfo($"Battle AI: {run.Minutes:0} min: perf: the commander's look {total:0.0} ms over {run.Frames} frame(s) (the most in one {run.FrameMostMs:0.0} ms)"
                               + (parts.Count > 0 ? $": {string.Join(", ", parts)}" : "")
                               + (details.Count > 0 ? $" (within them: {string.Join(", ", details)})" : "")
                               + (placed + kept > 0 ? $"; air stations: {placed} placed, {kept} left where they were" : "")
                               + (shipsPlaced + shipsKept > 0 ? $"; threat-axis and decoy stations: {shipsPlaced} placed, {shipsKept} left where they were" : "")
                               + (held > 0 ? $"; {held} re-task(s) of the game's held to their station's own rotation since the last look" : "") + ".");
        }

        // ((Package E) Whether `side`'s salvos are planned: a side with groups it commands, or (its submarines on) one
        // with submarines of its own in the battle.)
        private static bool SalvoSide(string side, List<string> grouped) =>
            SalvosOn && (grouped.Contains(side) || SubOpsOn && Plan.Units.Any(u => Commands(side, u) && u.Kind == BattleUnitKind.Submarine));

        // The battle's units afloat by tag (ships, submarines, aircraft).
        private static Dictionary<string, ObjectBase> AliveByTag()
        {
            var alive = new Dictionary<string, ObjectBase>();
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            foreach (ObjectBase unit in objects._listOfAllUnits.Concat(objects._listOfAllAircraftObjects))
                if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && !alive.ContainsKey(unit._campaignTag))
                    alive[unit._campaignTag] = unit;
            return alive;
        }

        // The computer side's tables: the battle's enemy taskforces (the mission's Taskforce2; a second one when the game has it).
        // ((Allied battle AI, package 1) By who commands (Core/Sim/BattleSides.KeyOf): the allied key, the allies' taskforce (asked for by
        // no commander yet: package 2). The enemy's commander reads its own table's tracks on every unit of our campaign side, the
        // allies' in Taskforce3 as the player's: a side's plotting table holds a track by the unit, whatever its taskforce
        // (ObjectBase.GetMapVehicle).)
        // ((Allied battle AI, package 2) Asked for by the allied commander now: its own table, Taskforce3's, which holds what its own
        // units see and, shared, what the player's see.)
        private static IEnumerable<Taskforce> TablesOf(string side) =>
            BattleSides.IsAlliedKey(side) ? new[] { AlliedSide() }.Where(t => t != null)
            : side == Plan.Engagement.PlayerSideId ? new[] { Globals._playerTaskforce } : new[] { Globals._enemyTaskforce }.Where(t => t != null);

        // `side`'s picture (1.).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static BattlePicture PictureOf(string side, double minutes, Dictionary<string, ObjectBase> alive, bool salvos = true)
        {
            ICollection<int> commanded = CommandedNow;
            Dictionary<string, double> damages = Damages(Plan);
            var units = new Dictionary<string, BattlePictures.UnitRead>();
            // ((Package B) Its submarines read too: an SSGN joins its salvos, BattlePicture.Submarines; they are in none of its groups.)
            // ((Allied battle AI, package 2) Its own: the units of its key (Commands), never by campaign side.)
            foreach (BattleUnit planned in Plan.Units.Where(u => Commands(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)))
            {
                if (!alive.TryGetValue(planned.Tag, out ObjectBase ship))
                    continue;
                units[planned.Tag] = ReadUnit(planned, ship, damages);
                // ((Package E, the defensive helm) Where the missile it sees coming is, as its side's table has it; for its commanded groups'
                // ships, in its own try.)
                if (units[planned.Tag].Inbound > 0 && planned.Kind == BattleUnitKind.Ship && commanded.Contains(planned.GroupId) && !HasFailed(DefendLever))
                    try { units[planned.Tag].InboundAt = InboundAt(ship); } catch (Exception e) { Failed(DefendLever, e); }
                // ((Package K) Its offensive jammer, for a commanded group's ship (its own lever).)
                if (planned.Kind == BattleUnitKind.Ship && commanded.Contains(planned.GroupId) && EwOn)
                    try { units[planned.Tag].Jammer = HasOffensiveJammer(ship); } catch (Exception e) { Failed(EwLever, e); ReleaseEw("reading its ships' jammers failed"); }
                // ((Package B) Its launchers for the salvos' timing, a submarine's leave to fire: in their own try, BattleSession.Salvo.)
                // (((Package E) Only for a side whose salvos are planned, and a ship or boat that may be one of its
                // shooters: a commanded group's, a submarine.))
                if (salvos && (planned.Kind == BattleUnitKind.Submarine || commanded.Contains(planned.GroupId)))
                    ReadSalvo(ship, planned, units[planned.Tag]);
                // ((Package D) A submarine's battery, depth, water and own table, a ship's sonar: in their own try.)
                // (((Package E) Each under its own lever: a ship's sonar is the ASW's (a failure there releases the
                // ASW, not the submarines), a boat's read the submarines' (skipped while they are the game's).))
                if (ship is Submarine ? SubOpsOn : AswOn)
                    try { ReadUnderwater(ship, side, units[planned.Tag], minutes, alive); }
                    catch (Exception e)
                    {
                        if (ship is Submarine)
                        {
                            Failed(SubLever, e);
                            ReleaseSubs("reading its submarines failed");
                        }
                        else
                        {
                            Failed(AswLever, e);
                            ReleaseAsw("reading its ships' sonars failed");
                        }
                    }
            }
            LookLap("picture: its own ships");
            // Its ships sunk in the battle: seen in it, no longer afloat (not taken out of it).
            var sunk = new HashSet<string>(Plan.Units.Where(u => Commands(side, u) && u.Kind == BattleUnitKind.Ship && Seen.Contains(u.Tag) && !alive.ContainsKey(u.Tag)
                                                                 && !Removed.Contains(u.Tag)).Select(u => u.Tag));
            // ((Allied battle AI, package 2) Its friends afloat, for the allied key alone (an enemy side has none: null, as before): the
            // ships and submarines of its own campaign side under another key, the player's own, read as its own units are (where,
            // course and speed, damage, rounds spent, who leads). It knows them as it knows its own: the two sides share their picture,
            // each with a report of the other's own units. Never among `units` (never commanded), never among `tracks` (never a contact).
            Dictionary<string, BattlePictures.UnitRead> friends = null;
            if (BattleSides.IsAlliedKey(side))
            {
                friends = new Dictionary<string, BattlePictures.UnitRead>();
                foreach (BattleUnit theirs in Plan.Units.Where(u => !Foe(side, u) && !Commands(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)))
                    if (alive.TryGetValue(theirs.Tag, out ObjectBase ship))
                    {
                        friends[theirs.Tag] = ReadUnit(theirs, ship, damages);
                        // (A friend's boat: its depth, for the keep-clear rule (a boat on the surface is one an
                        // anti-ship missile could take: Core/BattleAI/KeepClear).)
                        if (ship is Submarine)
                            friends[theirs.Tag].DepthM = Math.Max(0, -ship.transform.position.y * MetresPerUnity);
                    }
                LookLap("picture: its friends");
            }
            // Its table's tracks on the other side's campaign units: live, or stale once seen live (where it was last).
            var tracks = new Dictionary<string, BattlePictures.TrackRead>();
            // ((Package J) With its air operations on, its table's tracks on the other side's land units and fields too (a field's strike, a
            // SAM site's SEAD), and the radars its side hears (ESM: Vehicle.DetectingSensors, its own table's, under its own fact).)
            bool world = GameFacts.Has(GameFacts.BattleAiWorld);
            // ((Allied battle AI, package 2) The others: units of another CAMPAIGN side alone (Foe). For the allied key that is the enemy's
            // units and never the player's, though they are on its table too (shared); for an enemy's key, every unit of ours, the
            // allies' as the player's, as before.)
            foreach (BattleUnit ours in Plan.Units.Where(u => Foe(side, u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Aircraft
                                                                               || AirOpsOn && (u.Kind == BattleUnitKind.Land || u.Kind == BattleUnitKind.Field))))
            {
                bool heard = false, seenOtherwise = false;
                // ((Package B) A unit destroyed is asked too, by its last reference, for as long as the game leaves it on
                // the table (VehicleForObject: none once its object is gone): the side sees it go off its plot, as its table shows it. A
                // unit taken out of the battle (Removed: gone home, off the map) isn't.)
                if (alive.TryGetValue(ours.Tag, out ObjectBase unit))
                    TrackObjects[ours.Tag] = unit;
                else if (Removed.Contains(ours.Tag) || !TrackObjects.TryGetValue(ours.Tag, out unit) || (object)unit == null)
                    continue;
                BattlePictures.TrackRead best = null;
                foreach (Taskforce table in TablesOf(side))
                {
                    Vehicle track = unit.GetMapVehicle(table);
                    if (track == null)
                        continue;
                    GeoPosition at = track.Position.Value;
                    if (at._latitude == 0 && at._longitude == 0)
                        continue;
                    bool live = !track.IsDormant.Value;
                    var read = new BattlePictures.TrackRead
                    {
                        Position = GameGeo.FromGame(at._latitude, at._longitude), Live = live, Classified = track.IsClassified, Identified = track.Identified.Value,
                    };
                    if (live)
                    {
                        Vector3 v = track.UnityVelocityVector;
                        double knots = new Vector2(v.x, v.z).magnitude / UnityPerKnot;
                        read.SpeedKn = knots;
                        read.CourseDeg = knots < 0.5 ? (double?)null : (Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg + 360) % 360;
                        if (world && !heard && !HasFailed(WorldPart))
                            try { heard = HeardOnEsm(track); } catch (Exception e) { Failed(WorldPart, e); }
                        // ((Package K) Held by any other sensor of its side's (radar, sight, sonar...) on some table: not ESM alone.)
                        if (world && !seenOtherwise && !HasFailed(WorldPart))
                            try { seenOtherwise = SeenOtherwise(track); } catch (Exception e) { Failed(WorldPart, e); }
                    }
                    if (best == null || live && !best.Live || live == best.Live && read.Identified && !best.Identified)
                        best = read;
                }
                if (best == null)
                    continue;
                best.Esm = heard && best.Live;
                best.EsmOnly = best.Esm && !seenOtherwise;
                var key = (side, ours.Tag);
                // ((Package B) Destroyed (no longer afloat, still on its table): with its track live, its side
                // watched it go, no contact from then on (BattlePictures.Of, WatchedGone); with it stale, its side doesn't know yet.)
                best.Destroyed = !alive.ContainsKey(ours.Tag);
                if (best.Destroyed && best.Live)
                    WatchedGone.Add(key);
                if (WatchedGone.Contains(key))
                {
                    best.Destroyed = best.Live = true;
                    tracks[ours.Tag] = best;
                    continue;
                }
                if (best.Live)
                    TrackSeen[key] = minutes;
                // (A track never seen live in this battle: no contact.)
                if (!TrackSeen.TryGetValue(key, out double seen))
                    continue;
                best.SeenMinutes = seen;
                tracks[ours.Tag] = best;
            }
            LookLap("picture: its tables' tracks");
            BattlePicture picture = BattlePictures.Of(Plan, CampaignSession.Sim.State, CampaignSession.Sim.Catalog, side, minutes, units, tracks, commanded, sunk, friends);
            LookLap("picture: built");
            // ((Package J) The battle's weather and the time to dark, as everyone in it sees them (fair by day when not read);
            // and the game's own darkness (SensorUtils.IsTooDarkForVisualOnlySensors, which ReadAir reads again) before any
            // of its commanders plans, so that the surface and submarine commanders see it too, the air operations on or not; its read
            // failing, the sun's altitude by the game's own model.)
            picture.Weather = WeatherNow(minutes, world);
            picture.Night = NightNow() ?? picture.Weather.MinutesToDark == 0;
            // ((Package L2) Its convoys a merchant of which has scattered (NoteScattered): no longer moved.)
            foreach (GroupPicture group in picture.Groups.Where(g => g.Convoy && ScatteredConvoys.Contains(g.Id)))
                group.Scattered = true;
            return picture;
        }

        // (PictureOf) A ship's or a boat's plain read: where it is, its course and speed, its damage, its rounds fired since it came in,
        // whether it leads, whether it has a way, a weapon its side sees coming at it. ((Allied battle AI, package 2) One read for a
        // commander's own units and, for the allied key, its friends'.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static BattlePictures.UnitRead ReadUnit(BattleUnit planned, ObjectBase ship, Dictionary<string, double> damages)
        {
            Dictionary<string, int> spent = null;
            if (StartCounts.TryGetValue(planned.Tag, out Dictionary<string, int> start))
            {
                Dictionary<string, int> now = Count(ship);
                spent = start.Where(e => e.Value - (now.TryGetValue(e.Key, out int left) ? left : 0) > 0)
                    .ToDictionary(e => e.Key, e => e.Value - (now.TryGetValue(e.Key, out int left) ? left : 0));
            }
            return new BattlePictures.UnitRead
            {
                Position = GameGeo.FromGame(ship._geoPosition._latitude, ship._geoPosition._longitude),
                CourseDeg = TrueCourseOf(ship), SpeedKn = ship._velocityInKnots,
                Damage = damages.TryGetValue(planned.Tag, out double damage) ? damage : planned.Hull?.Damage ?? 0,
                // (A course held, the commander's or the keel watch's, counts as a way: with neither it is adrift.)
                Spent = spent, Leads = ship.Formation == null || ship.IsFormationLeader, HasWay = ship.HasWaypoints() || ship.CourseCommand.Value != null,
                // (Only a weapon its own table holds, identified, hostile: the game's own test, which its AI's
                // alert goes by; not every weapon by its true target.)
                Inbound = ship.HasObservedIdentifiedInboundWeapon() ? 1 : 0,
                // ((Allied battle AI, package 2, self-defence) An allied unit's attackers (BattleSession.Salvo:
                // SelfDefenceAttackers); never read for any other unit.)
                AttackedBy = Allies(ship) ? SelfDefenceAttackers(ship) : null,
            };
        }

        // ((Package L2) The convoys a merchant of which has scattered: its scatter trigger fired (Action_UnitDisbandFormation
        // and its own flee way, MissionWriter.WriteScatter; RerouteTriggerPatch then gives it its way from where it is). The commander gives
        // such a convoy no more ways (BattleCommander.Plan: GroupPicture.Scattered), else it would steer a fleeing merchant leading it back.)
        private static readonly HashSet<int> ScatteredConvoys = new HashSet<int>();

        private static void NoteScattered(SeaPower.Trigger trigger)
        {
            foreach (ObjectBase unit in trigger._actionUnits)
                if ((object)unit != null && !string.IsNullOrEmpty(unit._campaignTag) && Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag) is BattleUnit planned
                    && planned.TaskForce?.Convoy != null && ScatteredConvoys.Add(planned.GroupId))
                {
                    // (Its helm's plans dropped too (a search under way landing later would steer a fleeing merchant),
                    // and any move that waited for its leader.)
                    foreach (HelmPlan plan in HelmPlans.Values.Where(p => p.GroupId == planned.GroupId && p.Kind == HelmUse.Leader).ToList())
                        Forget(plan);
                    PendingHelm.Remove(planned.GroupId);
                    Plugin.Log.LogInfo($"{Ai(planned)}{planned.GroupName ?? planned.Tag} scatters ({trigger.Name}): the commander gives it no more ways.");
                }
        }

        // (The game's own darkness under its own fact and part (GameFacts.BattleAiNight, NightPart): missing or failing,
        // null, and the caller takes the sun's altitude by the game's own model instead (WeatherPicture.MinutesToDark 0).)
        private static bool? NightNow()
        {
            if (!GameFacts.Has(GameFacts.BattleAiNight) || HasFailed(NightPart))
                return null;
            try
            {
                return ReadGameNight();
            }
            catch (Exception e)
            {
                Failed(NightPart, e);
                return null;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReadGameNight() => SensorUtils.IsTooDarkForVisualOnlySensors();

        private const string WorldPart = "the battle AI's weather and ESM reads (sea state, fog, rain; radars heard)";
        private const string NightPart = "the battle AI's night read (SensorUtils.IsTooDarkForVisualOnlySensors)";

        // ((Package J) Its side hears the track's radars: ESM among the sensors its table holds it by (the game's own DetectingSensors, which
        // its map's "detected by" shows).)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool HeardOnEsm(Vehicle track) => (track.DetectingSensors & SensorSystem.SensorTypeSet.ESM) != 0;

        // ((Package K) Its side holds the track by another sensor than ESM too (its search or fire-control radar, sight, a seeker, a sonar,
        // MAD): not a track by ESM alone. (Not an active-sonar intercept (ActiveIntercept): hearing the ship's sonar is
        // as passive and bearing-only as ESM, Vehicle.cs grouping it with ESM and passive sonar as giving no range.))
        // ((Package K) `side`'s tables hold `target` live by ESM alone now (no other sensor on any of them); its
        // read failing or not allowed (the world reads' fact): taken as no longer so (a shot at the target, as B's).)
        private static bool HeldByEsmAlone(string side, ObjectBase target)
        {
            if ((object)target == null || !GameFacts.Has(GameFacts.BattleAiWorld) || HasFailed(WorldPart))
                return false;
            try
            {
                bool heard = false;
                foreach (Taskforce table in TablesOf(side))
                    if (target.GetMapVehicle(table) is Vehicle track && !track.IsDormant.Value)
                    {
                        if (SeenOtherwise(track))
                            return false;
                        heard |= HeardOnEsm(track);
                    }
                return heard;
            }
            catch (Exception e)
            {
                Failed(WorldPart, e);
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SeenOtherwise(Vehicle track) =>
            (track.DetectingSensors & ~(SensorSystem.SensorTypeSet.ESM | SensorSystem.SensorTypeSet.ActiveIntercept)) != 0;

        // ((Package J) The weather now: the game's Environment (its sea state, fog, rain, snow; the mission's cloud as written), and the time to
        // dark at the battle's point (the game's sun model from the engagement's start and the battle's clock). A read that fails: the mission's
        // weather as written. (The game computes its sky at the camera's position, RenderPosition.CurrentGeoPosition; this uses the
        // engagement's point: a few minutes' difference in dusk for a camera 100 nm away.)
        private static WeatherPicture WeatherNow(double minutes, bool world)
        {
            int? sea = null;
            bool? fog = null, rain = null, snow = null;
            if (world && !HasFailed(WorldPart))
                try { (sea, fog, rain, snow) = ReadEnvironment(); } catch (Exception e) { Failed(WorldPart, e); }
            return WeatherPicture.Of(Plan.Weather, sea, fog, rain, snow, Plan.Engagement.Point, Plan.Engagement.At.AddMinutes(minutes));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (int?, bool?, bool?, bool?) ReadEnvironment()
        {
            if (!Singleton<SeaPower.Environment>.InstanceExists())
                return (null, null, null, null);
            SeaPower.Environment environment = Singleton<SeaPower.Environment>.Instance;
            return (environment.SeaState, environment.IsFog, environment.IsRaining, environment.IsSnowing);
        }

        // ((Package E, the defensive helm) Where the nearest missile coming at `ship` is, as its side's table holds it identified and hostile
        // (the game's own HasObservedIdentifiedInboundWeapon test, missile by missile): the track's position, never the missile's true one
        // (Core takes its bearing from the group's leader). Null: none (a torpedo is the evasion helm's).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static GeoPoint? InboundAt(ObjectBase ship)
        {
            if (ship._taskforce == null || ship._incomingWeapons == null)
                return null;
            GeoPoint at = GameGeo.FromGame(ship._geoPosition._latitude, ship._geoPosition._longitude);
            double best = double.MaxValue;
            GeoPoint? nearest = null;
            foreach (WeaponBase weapon in ship._incomingWeapons)
            {
                if (weapon == null || weapon.IsDestroyed || !weapon.isLaunched() || weapon is Torpedo)
                    continue;
                // ((Allied battle AI, package 2) An allied ship turns only from a weapon of a side hostile to hers by the game's relation,
                // whatever her table believes of it: never from one of the player's.)
                if (Allies(ship) && !HostileSides(ship._taskforce, weapon._taskforce))
                    continue;
                Vehicle track = weapon.GetMapVehicle(ship._taskforce);
                if (track == null || !track.Identified.Value || track.CurrentRelationship() != RelationsState.Hostile)
                    continue;
                GeoPosition where = track.Position.Value;
                if (where._latitude == 0 && where._longitude == 0)
                    continue;
                GeoPoint seen = GameGeo.FromGame(where._latitude, where._longitude);
                double nm = GeoPoint.DistanceNm(at, seen);
                if (nm < best)
                    (best, nearest) = (nm, seen);
            }
            return nearest;
        }

        // One order applied (3.), logged.
        private static void Apply(string side, BattlePicture picture, CommandOrder order, Dictionary<string, ObjectBase> alive, double minutes)
        {
            GroupPicture group = picture.Group(order.GroupId);
            // ((Package L2) A scattered convoy is never steered (an order that waited from before its scatter dropped).)
            if (group != null && group.Scattered && CommandOrders.Moves(order))
                return;
            alive.TryGetValue(group?.Leader?.Tag ?? "", out ObjectBase leader);
            // ((Package E) A move for a leader still busy is told once a busy spell, not again at each look it waits.)
            string busy = null;
            if (CommandOrders.Moves(order) && (object)leader != null && !HasFailed(HelmLever) && GameFacts.Has(GameFacts.BattleAiHelm))
                try { busy = Busy(leader); } catch (Exception e) { Failed(HelmLever, e); ReleaseSurface("its helm failed"); return; }
            if (busy != null)
            {
                PendingHelm[order.GroupId] = (side, order);
                if (HelmBusyTold.Add(order.GroupId))
                    Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {order.Describe()}; it waits till its leader is free ({busy}).");
                return;
            }
            if (CommandOrders.Moves(order))
                HelmBusyTold.Remove(order.GroupId);
            // ((Package K) A ship's own jammer: its own lever, logged there (a re-aim not), BattleSession.Ew.)
            if (order is ShipJamOrder jam)
            {
                ApplyShipJam(side, jam, alive, minutes);
                return;
            }
            Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {order.Describe()}.");
            // ((Package H) The side plan's roles and pairs: decisions for the log.)
            if (order is PostureOrder || order is RoleOrder || order is PairOrder || order is GroupNote)
                return;
            // ((Package I) A damaged ship sent home, an escort back: their own lever (BattleSession.Detach).)
            if (order is DetachOrder || order is RejoinOrder)
            {
                DetachOrdered(side, group, order, alive, minutes);
                return;
            }
            if (group?.Leader == null || (object)leader == null)
                return;
            // ((Package E) The defensive helm and the decoy, each its own lever.)
            if (order is DefensiveTurnOrder turn)
            {
                if (!HasFailed(DefendLever) && !HasFailed(HelmLever) && GameFacts.Has(GameFacts.BattleAiHelm))
                    try
                    {
                        // (A refused turn told to the commander: given again at its next look.)
                        if (!Defend(leader, turn, minutes, group.Name) && Commanders.TryGetValue(side, out CommanderMemory refused))
                            refused.Of(turn.GroupId).DefendRefused = true;
                    }
                    catch (Exception e) { Failed(DefendLever, e); LetGoOfCourse(leader); }
                return;
            }
            if (order is DecoyOrder decoy)
            {
                if (!HasFailed(DecoyLever))
                    try { PlaceDecoy(group, decoy, alive); } catch (Exception e) { Failed(DecoyLever, e); ReleaseDecoys(); }
                return;
            }
            // ((Package H) Its escorts' threat-axis stations: their own lever.)
            if (order is StationOrder stations)
            {
                StationsOrdered(group, stations, alive);
                return;
            }
            if (order is EmconOrder emcon)
            {
                EmconHeld[order.GroupId] = emcon.Mode;
                if (!HasFailed(EmconLever) && GameFacts.Has(GameFacts.BattleAiEmcon))
                    try { Radars(group, alive, emcon.Mode); } catch (Exception e) { Failed(EmconLever, e); }
                return;
            }
            // ((Package D) A hunting group's active sonars: BattleSession.Asw.)
            if (order is SonarOrder sonar)
            {
                if (AswOn)
                    try { Sonars(group, alive, sonar.Active); } catch (Exception e) { Failed(AswLever, e); ReleaseAsw("its ASW failed"); }
                return;
            }
            if (HasFailed(HelmLever) || !GameFacts.Has(GameFacts.BattleAiHelm))
                return;
            try
            {
                switch (order)
                {
                    // ((Package L1) Each way through the helm: planned on the battle's grid for the formation's width (BattleSession.Helm).)
                    case MoveOrder move:
                        HelmSteer(leader, group.Id, group.Name, move, move.Way, move.Telegraph, boat: false, sentHome: false);
                        break;
                    case WithdrawOrder withdraw:
                        HelmSteer(leader, group.Id, group.Name, withdraw, withdraw.Way, withdraw.Telegraph, boat: false, sentHome: false);
                        break;
                    case ReturnOrder back:
                        HelmSteer(leader, group.Id, group.Name, back, back.Way, back.Telegraph, boat: false, sentHome: false);
                        break;
                    case CourseOrder course:
                        // ((Package E) A new course of its own supersedes the one a defensive turn would put back.)
                        DefendPrevious.Remove(leader);
                        // ((Package L1) Looked along on the battle's grid first: off shallows, the clear course nearest it.)
                        double asked = course.CourseDeg;
                        course.CourseDeg = HelmCourseOrder(leader, group.Name, course.CourseDeg);
                        leader.RemoveWaypoints();
                        var held = new TrueCourseHold((float)course.CourseDeg);
                        leader.CourseCommand.Value = held;
                        CommanderCourses[leader] = held;
                        // ((Package L1) Turned off shallows at once: back on the course asked once that is clear.)
                        HelmAsked(held, asked);
                        leader.setTelegraph(course.Telegraph);
                        break;
                    case TelegraphOrder telegraph:
                        leader.setTelegraph(telegraph.Telegraph);
                        // ((Package L1) A way the helm gives it later (a search landing, a re-plan) at this telegraph.)
                        if (HelmPlans.TryGetValue(leader, out HelmPlan steered))
                            steered.Telegraph = telegraph.Telegraph;
                        break;
                }
            }
            catch (Exception e)
            {
                Failed(HelmLever, e);
                // ((Package E) Only its surface groups given back: its air, submarines and ASW go on.)
                ReleaseSurface("its helm failed");
                return;
            }
            // ((Package L2) A commanded convoy's ships turned together with their leader on its new way, as on its classic withdrawal's
            // (TriggerFired): BattleSession.Convoys.)
            List<GeoPoint> convoyWay = order is MoveOrder m ? m.Way : order is WithdrawOrder w ? w.Way : order is ReturnOrder r ? r.Way : null;
            if (group.Convoy && convoyWay?.Count > 0 && Patches.ConvoyEscortPatch.Ours() && !HasFailed(ConvoyTurnPart))
                try { TurnTogether(leader, convoyWay); } catch (Exception e) { Failed(ConvoyTurnPart, e); }
            if (CommandOrders.Moves(order) && HelmTaken.Add(order.GroupId) && !HasFailed(HoldsLever))
                try { TakeHelm(side, group, minutes); } catch (Exception e) { Failed(HoldsLever, e); }
        }

        // A way for the leader: a course of the commander's own it still holds let go first (the vessel steers by a
        // held course before its waypoints, VesselStates' setRudderBasedOnCourse; neither RemoveWaypoints nor SetWaypointTask clears it),
        // never another's (the keel watch's, a convoy turn's: Busy keeps those), then the way at its telegraph.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Steer(ObjectBase leader, List<GeoPoint> way, int telegraph)
        {
            // ((Package E) A new way supersedes the course a defensive turn would put back. A defensive
            // course it holds is kept over the new way (a move that waited and is given now, after this look's defensive turn, would else
            // cancel it): held again once the way is set.)
            DefendPrevious.Remove(leader);
            SetCourse defending = DefendHeld.TryGetValue(leader, out SetCourse held) && ReferenceEquals(leader.CourseCommand.Value, held) ? held : null;
            if (CommanderCourses.TryGetValue(leader, out SetCourse mine))
            {
                if (ReferenceEquals(leader.CourseCommand.Value, mine))
                    leader.CourseCommand.Value = null;
                CommanderCourses.Remove(leader);
            }
            SetWay(leader, way, telegraph);
            leader.setTelegraph(telegraph);
            if (defending != null)
            {
                leader.CourseCommand.Value = defending;
                CommanderCourses[leader] = defending;
            }
        }

        // Why a leader's helm isn't the commander's now (null: it is): the keel watch steering it off shallows, the player's, a torpedo
        // evasion, a baffles-clearing turn.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string Busy(ObjectBase leader)
        {
            if (leader._playerCommandOverride)
                return "the player has it";
            if (KeelHolds.ContainsKey(leader._campaignTag) || leader.GetCurrentActiveWaypointName() == KeelPoint)
                return "the keel watch is steering it off shallows";
            if (Evasions.ContainsKey(leader))
                return "evading a torpedo";
            if (leader.StateMachine?.CurrentState is global::VesselStates.ClearBafflesTurningBack)
                return "clearing its baffles";
            return null;
        }

        // (EMCON that holds) Every ship of the group's radars as ordered: silent under the game's forced EMCON (as a
        // mission trigger's Force EMCON: AI._excludeFromAIRadarRoutine, which keeps it out of its formation's radar sweeps and its alert's
        // radars unless a weapon its side sees is coming at it, AI.CheckForRaiseAlert, and setEMCON(true), its search radars off); any
        // other mode lifts that first (setEMCON(false)), then its air and surface search radars on (Radiate) or its air search (AirSearch);
        // Free: the game's own as before.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Radars(GroupPicture group, Dictionary<string, ObjectBase> alive, Emcon mode)
        {
            foreach (UnitPicture unit in group.Units)
            {
                if (!alive.TryGetValue(unit.Tag, out ObjectBase ship) || ship._ai == null)
                    continue;
                // ((Package E) A decoy's picket radiates while its group is silent.)
                if (mode == Emcon.Silent && Decoys.TryGetValue(group.Id, out Decoy decoy) && decoy.Tag == unit.Tag)
                {
                    Radiate(ship);
                    continue;
                }
                if (mode == Emcon.Silent)
                {
                    ship._ai._excludeFromAIRadarRoutine = true;
                    ship.setEMCON(emcon: true);
                    continue;
                }
                if (ship._ai._excludeFromAIRadarRoutine)
                {
                    ship._ai._excludeFromAIRadarRoutine = false;
                    ship.setEMCON(emcon: false);
                }
                if (mode == Emcon.Radiate || mode == Emcon.AirSearch)
                    ship.EnableAirSearchRadars();
                if (mode == Emcon.Radiate)
                    ship.EnableSurfaceSearchRadars();
                // ((Package K) AirSearch: its surface search radars off as well (a group leaving, or one firing on an ESM
                // bearing with enemy air near: radar-off on the surface side, its air search kept), but never a radar that is its air search
                // too (in both of the ship's lists: ObjectBaseParameters._airSearchRadars and _surfaceSearchRadars).)
                if (mode == Emcon.AirSearch)
                    SurfaceSearchOff(ship);
            }
        }

        // (Its surface search radars on and working switched off, those that are no air search radar too: SensorSystem.Disable, as the
        // game's own ObjectBase.DisableSurfaceSearchRadars does for every one of them.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SurfaceSearchOff(ObjectBase ship)
        {
            if (ship._obp == null)
                return;
            foreach (SensorSystemRadar radar in ship._obp._surfaceSearchRadars)
                if (radar != null && !radar.Inoperable.Value && radar.IsOn.Value && !ship._obp._airSearchRadars.Contains(radar))
                    radar.Disable();
        }

        // Each look, the radars of the groups radiating held on (the game's own timers and its alert's end, AI.CancelAlert, switch them
        // off between looks; EnableAirSearchRadars and EnableSurfaceSearchRadars only switch on those off); silent ones hold themselves.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldRadars(BattlePicture picture, Dictionary<string, ObjectBase> alive)
        {
            foreach (GroupPicture group in picture.Groups)
                if (EmconHeld.TryGetValue(group.Id, out Emcon mode) && (mode == Emcon.Radiate || mode == Emcon.AirSearch))
                    Radars(group, alive, mode);
        }

        // The group's mission hold triggers disabled (MissionWriter.WriteHolds: "<group> takes up its hold", one per ship that may lead),
        // once its helm is the commander's: the loop would call it back from where the commander sent it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        // (All or none: one failing, those already disabled are enabled again, nothing left half-commanded; the
        // failure is the caller's to log, HoldsLever.)
        // ((Allied battle AI, package 2) An allied group has no such trigger, nor any other of the classic battle's (none is written for
        // it: MissionWriter): GroupTriggers finds none, nothing is disabled, and the line says only whose helm it is now.)
        private static void TakeHelm(string side, GroupPicture group, double minutes)
        {
            var disabled = new List<SeaPower.Trigger>();
            try
            {
                foreach (SeaPower.Trigger trigger in GroupTriggers(group.Id, t => !t.Disabled && t.Name.Contains(MissionWriter.TakesUp)))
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
            Plugin.Log.LogInfo($"{Ai(side)}{minutes:0} min: {group.Name}'s helm is the commander's{(disabled.Count > 0 ? $"; its mission's {disabled.Count} hold trigger(s) disabled" : "")}.");
        }

        // The mission's triggers that send one of a group's ships (Trigger._actionUnits), named, and as `which` keeps.
        // ((Allied battle AI, package 2) The ENEMY's groups' alone (EnemyUnit: of another campaign side than the player's): the classic
        // battle's triggers are written for those and no others, so an allied group, though commanded, has none to find here.)
        private static IEnumerable<SeaPower.Trigger> GroupTriggers(int groupId, Func<SeaPower.Trigger, bool> which)
        {
            var tags = new HashSet<string>(Plan.Units.Where(u => u.GroupId == groupId && EnemyUnit(u)).Select(u => u.Tag));
            return Singleton<MissionManager>.Instance._triggers.Where(t => t != null && t.Name != null && which(t)
                                                                          && t._actionUnits.Any(u => (object)u != null && u._campaignTag != null && tags.Contains(u._campaignTag)))
                .ToList();
        }

        // The commander or its helm failed in the battle: the classic battle from here. The commanded groups' charge
        // and withdrawal triggers, written disabled (MissionWriter.DisabledKey), enabled (a disabled trigger never checked its
        // conditions, Trigger.CheckTrigger: once enabled they are checked from the state of the battle then, so one whose conditions
        // already hold fires at the next check, and sails its way from where its group is now, RerouteTriggerPatch), and the hold
        // triggers the commander disabled enabled again. The courses it set and still held let go (as Steer: by reference, never the
        // keel watch's), so that a trigger's waypoints steer the ship; its radars given back to the game. Once a battle; logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FallBack(string why)
        {
            if (_fellBack || _commanded == null)
                return;
            _fellBack = true;
            // ((0.25.0, the battle AI's first test) Told on screen, once: BattleSession.AiNotices; the parts it takes along not told again.)
            HandedBack(HandBackWholeBattle, why);
            Quietly(HandBackWholeBattle, () =>
            {
                // ((Package B) Its salvos' shots still waiting dropped and its holds released: the game's own fire from here. ((Package E)
                // Its engage tasks given and not yet fired withdrawn first: they would go on firing at the target's true
                // position after its track went stale.))
                WithdrawIssued($"the commander fell back ({why})");
                ResetSalvos();
                // ((Package C) Its air given back to the game: its own strikes and threat bearing, the 0.24.3 carrier searches and fighters.)
                ReleaseAirOps($"the commander fell back ({why})");
                // ((Package D) Its submarines and ASW given back to the game.)
                ReleaseSubs($"the commander fell back ({why})");
                ReleaseAsw($"the commander fell back ({why})");
                GiveBackSurface(why);
            });
            // ((Allied battle AI, package 2) The allied side with it, through the releases above (they give back every commanded side's
            // part): looked at no more, told once in its own line.)
            if (AlliesCommanded)
            {
                _alliesReleased = true;
                // (Its launches after this are swept by the releases above, as every side's (HomeAfterRelease,
                // HomeAswAfterRelease): the allied side's own sweep (AlliesHomeLook) is for its release alone.)
                _alliesHomeDone = true;
                Plugin.Log.LogWarning($"{BattleSides.AlliedLogPrefix}the battle AI fell back ({why}): the allied side with it, under the game's own unit AI from here on the ways its groups have.");
            }
        }

        // ((Package E: a helm failure releases only the surface part, not air/subs/ASW) Its
        // surface groups given back to their classic triggers (GiveBackSurface), its air operations, submarines, ASW and their salvos going
        // on. Once a battle.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseSurface(string why)
        {
            if (_surfaceReleased || _fellBack || _commanded == null)
                return;
            _surfaceReleased = true;
            HandedBack(HandBackSurfacePart, why);
            // ((1.0.1 aswflank) Its groups no longer sailed on hunts: their ships' chase the game's own again.)
            ChaseCaps.Clear();
            // (Its ships' salvo shots dropped (their salvos told they won't fire) and their engage tasks not yet fired withdrawn: its ships
            // are no longer its shooters. Its submarines' stay.)
            foreach (PendingShot pending in PendingShots.Where(p => !(p.Shooter is Submarine)).ToList())
            {
                PendingShots.Remove(pending);
                if (Commanders.TryGetValue(pending.Side, out CommanderMemory memory))
                    memory.Launched(pending.Order.TargetKey, pending.Shot.ShooterTag, fired: false);
            }
            foreach (IssuedShot issued in IssuedShots.Where(i => !(i.Shooter is Submarine)).ToList())
            {
                IssuedShots.Remove(issued);
                try { Withdraw(issued); } catch (Exception e) { Failed("withdrawing a salvo's rounds not yet fired", e); }
            }
            // (Its ships out of the hold too: no longer its shooters (SalvoShooters, SalvoThreats,
            // SalvoHolding) nor in any salvo it keeps (CommanderMemory.Launched, not fired), else a side without submarines, whose salvos
            // are never planned again, would hold their own anti-ship fire for the rest of the battle. HoldsAntiShipFire holds no ship's
            // fire after a surface release either.)
            foreach (ObjectBase ship in SalvoShooters.Keys.Where(s => !(s is Submarine)).ToList())
            {
                SalvoShooters.Remove(ship);
                SalvoThreats.Remove(ship);
            }
            foreach (HashSet<ObjectBase> holding in SalvoHolding.Values)
                holding.RemoveWhere(s => !(s is Submarine));
            // ((Allied battle AI, package 2, the fourth fix round) The allies' single shots stay kept clear (SalvoClear): the surface part's
            // release gives the commander's ships back, not the keep-clear rule; only ReleaseAllies or a fallback ends it.)
            var ships = new HashSet<string>(Plan.Units.Where(u => u.Kind == BattleUnitKind.Ship).Select(u => u.Tag));
            foreach (CommanderMemory memory in Commanders.Values)
                foreach (var salvo in memory.Salvos.ToList())
                    foreach (string tag in salvo.Value.Shooters.Where(ships.Contains).ToList())
                        memory.Launched(salvo.Key, tag, fired: false);
            GiveBackSurface(why);
        }

        // The surface part given back (FallBack, ReleaseSurface): the commanded groups' charge and withdrawal triggers, written disabled, and
        // the hold triggers it disabled enabled; the courses it set and still held let go; its decoys back on station; its radars and the
        // orders waiting given back to the game. Logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void GiveBackSurface(string why)
        {
            // ((Allied battle AI, package 3, the fix rounds) The player's requests to the allies dropped, their ships' weapon status given
            // back: no plan carries them out from here. First, and guarded on its own (BattleSession.Requests: its own try), so that a
            // part below failing cannot leave them standing.)
            try { DropAlliedRequests(why); } catch (Exception) { }
            PendingHelm.Clear();
            EmconHeld.Clear();
            // ((Package K) Its ships' own jammers off (those it turned on).)
            ReleaseShipJams(why);
            DefendPrevious.Clear();
            DefendHeld.Clear();
            DefendBusyTold.Clear();
            DefendLeaderOf.Clear();
            ReleaseDecoys();
            // ((Package H) Its escorts' threat-axis stations put back.)
            ReleaseStations();
            // ((Package L1) Its helm's formations drawn in given back, its carriers' courses on air operations let go.)
            ReleaseHelm(why);
            // (The active sonars its hunts turned on off again: its groups get no sonar order any more.)
            SonarsOff();
            int enabled = 0;
            try
            {
                // ((Allied battle AI, package 2) Every commanded group, the allies' too: an allied group has no trigger to enable
                // (GroupTriggers: the enemy's alone), so it gets its courses let go and its radars back below and sails on along the
                // way it has, under the game's own unit AI.)
                foreach (int group in _commanded)
                    // ((Package I) Never one for the ships it sent home damaged: MayEnableForPairs.)
                    foreach (SeaPower.Trigger trigger in GroupTriggers(group, t => t.Disabled && (t.Name.Contains(MissionWriter.Charging) || t.Name.Contains(MissionWriter.Withdrawing)
                                                                                                   || HelmTaken.Contains(group) && t.Name.Contains(MissionWriter.TakesUp))
                                                                                  && MayEnableForPairs(t)))
                    {
                        trigger.Disabled = false;
                        enabled++;
                    }
                foreach (var held in CommanderCourses.ToList())
                    if (held.Key != null && !held.Key.IsDestroyed && ReferenceEquals(held.Key.CourseCommand.Value, held.Value))
                        held.Key.CourseCommand.Value = null;
                CommanderCourses.Clear();
                Dictionary<string, ObjectBase> alive = AliveByTag();
                foreach (ObjectBase ship in Plan.Units.Where(u => _commanded.Contains(u.GroupId) && alive.ContainsKey(u.Tag)).Select(u => alive[u.Tag]))
                    if (ship._ai != null && ship._ai._excludeFromAIRadarRoutine)
                    {
                        ship._ai._excludeFromAIRadarRoutine = false;
                        ship.setEMCON(emcon: false);
                    }
            }
            catch (Exception e)
            {
                Failed(FallBackPart, e);
            }
            Plugin.Log.LogWarning(_fellBack
                ? $"Battle AI: {why}; the classic battle from here: {enabled} of the mission's charge, withdrawal and hold triggers enabled again."
                : $"Battle AI: {why}; its surface groups are the classic battle's from here ({enabled} of the mission's charge, withdrawal and hold triggers enabled again); "
                  + "its air operations, submarines and ASW go on.");
        }

        // ((Package E, the defensive helm) The commander's courses a defensive turn replaced, by leader: put back when it is let go.)
        private static readonly Dictionary<ObjectBase, SetCourse> DefendPrevious = new Dictionary<ObjectBase, SetCourse>();
        // (The defensive courses it set, by leader.)
        private static readonly Dictionary<ObjectBase, SetCourse> DefendHeld = new Dictionary<ObjectBase, SetCourse>();
        private static readonly HashSet<int> DefendBusyTold = new HashSet<int>();
        // (The leader each group's defensive course was given to: a release, or a turn for a new leader,
        // lets go of that one's, whoever leads now.)
        private static readonly Dictionary<int, ObjectBase> DefendLeaderOf = new Dictionary<int, ObjectBase>();

        // ((Package E, the defensive helm: BattleCommander.Defend) A leader turned on a course held over its way (its waypoints kept: the vessel
        // steers by a held course before them, and goes on along them once it is let go); never one busy (the keel watch, a torpedo evasion,
        // the player: told once a spell); a course of the commander's own it held put back afterwards (LetGoOfCourse).
        [MethodImpl(MethodImplOptions.NoInlining)]
        // (False: a turn refused (its leader busy), for the caller to tell the commander (GroupMemory.DefendRefused:
        // given again at its next look).)
        private static bool Defend(ObjectBase leader, DefensiveTurnOrder turn, double minutes, string name)
        {
            if (DefendLeaderOf.TryGetValue(turn.GroupId, out ObjectBase was) && (turn.Release || !ReferenceEquals(was, leader)))
            {
                LetGoOfCourse(was);
                DefendLeaderOf.Remove(turn.GroupId);
            }
            if (turn.Release)
            {
                DefendBusyTold.Remove(turn.GroupId);
                return true;
            }
            if (Busy(leader) is string busy)
            {
                if (DefendBusyTold.Add(turn.GroupId))
                    Plugin.Log.LogInfo($"{Ai(leader)}{minutes:0} min: {name}'s defensive turn not taken: {busy}; tried again at each look.");
                return false;
            }
            DefendBusyTold.Remove(turn.GroupId);
            // ((Package L1) Looked along on the battle's grid: into shallows, the clear course nearest it within 30°, else refused (given
            // again at the next look).)
            if (!(HelmCourse(leader, turn.CourseDeg, 30) is double clear))
            {
                if (DefendShallowTold.Add(turn.GroupId))
                    Plugin.Log.LogInfo($"{Ai(leader)}{minutes:0} min: {name}'s defensive turn to {turn.CourseDeg:000} not taken: it runs into shallows on the battle's grid, none clear within 30° "
                                       + "(tried again at each look, not logged again this spell).");
                return false;
            }
            DefendShallowTold.Remove(turn.GroupId);
            double asked = turn.CourseDeg;
            if (Math.Abs(clear - turn.CourseDeg) > 0.5)
            {
                Plugin.Log.LogInfo($"{Ai(leader)}{minutes:0} min: {name}'s defensive turn to {turn.CourseDeg:000} runs into shallows: {clear:000} instead.");
                turn.CourseDeg = clear;
            }
            // (A course of the commander's own it held (not a defensive one of before) kept to put back.)
            if (CommanderCourses.TryGetValue(leader, out SetCourse mine) && ReferenceEquals(leader.CourseCommand.Value, mine)
                && !(DefendHeld.TryGetValue(leader, out SetCourse defensive) && ReferenceEquals(mine, defensive)))
                DefendPrevious[leader] = mine;
            var held = new TrueCourseHold((float)turn.CourseDeg);
            leader.CourseCommand.Value = held;
            CommanderCourses[leader] = held;
            DefendHeld[leader] = held;
            DefendLeaderOf[turn.GroupId] = leader;
            // ((Package L1) Turned off shallows at once: back on the turn asked once that is clear.)
            HelmAsked(held, asked);
            return true;
        }

        // A defensive course let go: (only the defensive course itself, still held (a turn never taken,
        // the keel watch's or another course of the commander's left alone)), the course it replaced put back, else none (its way steers it
        // again).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void LetGoOfCourse(ObjectBase leader)
        {
            if ((object)leader == null)
                return;
            DefendPrevious.TryGetValue(leader, out SetCourse before);
            DefendPrevious.Remove(leader);
            bool ours = DefendHeld.TryGetValue(leader, out SetCourse defensive);
            DefendHeld.Remove(leader);
            if (leader.IsDestroyed || !ours || !ReferenceEquals(leader.CourseCommand.Value, defensive))
                return;
            leader.CourseCommand.Value = before;
            if (before != null)
                CommanderCourses[leader] = before;
            else
                CommanderCourses.Remove(leader);
        }

        // ((Package E, deception: BattleCommander.DecoyOf) A carrier group's picket out DecoyNm toward the threat (its formation station moved
        // there, relative to its leader's heading: UnitFormation.ChangeStationPosition, as the convoy turns move theirs) and radiating; or
        // back on its station, its radars as its group's (Radars). Its group silent meanwhile (its EmconOrder).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PlaceDecoy(GroupPicture group, DecoyOrder order, Dictionary<string, ObjectBase> alive)
        {
            if (!order.Active)
            {
                ReleaseDecoy(group.Id);
                if (EmconHeld.TryGetValue(group.Id, out Emcon mode))
                    Radars(group, alive, mode);
                return;
            }
            // ((Package L4) Its north-up station only while the game's re-tasks are held to it: NorthUpOn.)
            if (!NorthUpOn)
                return;
            if (Decoys.TryGetValue(group.Id, out Decoy was) && was.Tag != order.PicketTag)
                ReleaseDecoy(group.Id);
            if (!alive.TryGetValue(order.PicketTag, out ObjectBase picket) || !alive.TryGetValue(group.Leader.Tag, out ObjectBase leader) || picket.Formation == null
                || !(picket.Formation.GetStationForUnit(picket) is SeaPower.Station station))
                return;
            if (!Decoys.TryGetValue(group.Id, out Decoy decoy))
            {
                // ((Package H) A ship the threat-axis stations moved put back on its own first: one picket owner, the formation's station kept.)
                StationOff(group.Id, picket);
                // ((Package L1) Its formation's own station, not one the helm drew in for narrow water.)
                Decoys[group.Id] = decoy = new Decoy
                {
                    Tag = order.PicketTag, Picket = picket, Station = HelmTakeOriginal(picket.Formation, station) ?? station.StationPosition, Override = station.rotationOverride,
                };
            }
            decoy.Leader = leader;
            decoy.BearingDeg = order.BearingDeg;
            decoy.Nm = order.Nm;
            PlaceStation(decoy, station);
            Radiate(picket);
        }

        // Its station on the threat's true bearing, DecoyNm out ((package L1) short of shallows on that bearing: HelmReach). ((Package L4)
        // North-referenced (the station's rotation override (on, not rotating), as the game's own threat-bearing stations:
        // FlightDeck.SetThreatBearingStationPosition), so a turn of its leader needs no new placing; and placed only when it moves
        // (MoveStation: each placing leaves a waypoint task's listeners behind in the game).)
        private static void PlaceStation(Decoy decoy, SeaPower.Station station)
        {
            decoy.PlacedNm = HelmReach(decoy.Leader, decoy.BearingDeg, decoy.Nm);
            double off = GridCourse(decoy.BearingDeg, decoy.Leader._geoPosition) * Math.PI / 180, out_ = decoy.PlacedNm * UnityPerNm;   // (Game 0.9: its true bearing as an angle of the game's grid. BattleSession.Headings.)
            MoveStation(decoy.Picket.Formation, station, new Vector3((float)(Math.Sin(off) * out_), decoy.Station.y, (float)(Math.Cos(off) * out_)), NorthUp);
            decoy.PlacedFor = decoy.Leader.transform.eulerAngles.y;
        }

        // One ship's radars on, out of the forced EMCON (as Radars' Radiate).
        private static void Radiate(ObjectBase ship)
        {
            if (ship._ai == null)
                return;
            if (ship._ai._excludeFromAIRadarRoutine)
            {
                ship._ai._excludeFromAIRadarRoutine = false;
                ship.setEMCON(emcon: false);
            }
            ship.EnableAirSearchRadars();
            ship.EnableSurfaceSearchRadars();
        }

        // Each look: every picket radiating (the group's silence and the game's timers undo it), its station placed again only once the
        // water on its bearing changes ((package L4) north-referenced: no longer at each 15 deg of its leader's turns).

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HoldDecoys(BattlePicture picture, Dictionary<string, ObjectBase> alive)
        {
            foreach (var entry in Decoys.ToList())
            {
                Decoy decoy = entry.Value;
                if ((object)decoy.Picket == null || decoy.Picket.IsDestroyed || (object)decoy.Leader == null || decoy.Leader.IsDestroyed || decoy.Picket.Formation == null)
                {
                    Decoys.Remove(entry.Key);
                    continue;
                }
                Radiate(decoy.Picket);
                // ((Package L1) Once the water on its bearing lets it out farther, or not as far, as its leader moves. (Package L4) Its
                // station north-referenced: a turn of its leader moves nothing; one placed otherwise (before L4) placed once on it.)
                if (decoy.Picket.Formation.GetStationForUnit(decoy.Picket) is SeaPower.Station station
                    && (station.rotationOverride != NorthUp || Math.Abs(HelmReach(decoy.Leader, decoy.BearingDeg, decoy.Nm) - decoy.PlacedNm) >= HelmReachMoveNm))
                    PlaceStation(decoy, station);
            }
        }

        // A decoy's picket back on its station (as it was), out of the decoys.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ReleaseDecoy(int groupId)
        {
            if (!Decoys.TryGetValue(groupId, out Decoy decoy))
                return;
            Decoys.Remove(groupId);
            if ((object)decoy.Picket != null && !decoy.Picket.IsDestroyed && decoy.Picket.Formation?.GetStationForUnit(decoy.Picket) is SeaPower.Station station)
                MoveStation(decoy.Picket.Formation, station, decoy.Station, decoy.Override);
        }

        // Every decoy given up (its lever failed, the surface part given back): each picket back on station in its own try.
        private static void ReleaseDecoys()
        {
            foreach (int group in Decoys.Keys.ToList())
                try { ReleaseDecoy(group); } catch (Exception e) { Failed(DecoyLever, e); Decoys.Remove(group); }
        }
    }
}
