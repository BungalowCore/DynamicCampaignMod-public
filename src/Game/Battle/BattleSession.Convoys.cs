using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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
        // --- Enemy convoys in battle (0.25, battle fixes item 1: the merchants turn away as a group and the escort
        // hunts the sub, on a leash at 12 nm) -------------------------------------------------------------------------------
        // The AI's convoys (their formation: MissionWriter, Loose, RotateStationsWithLeader; its escort on the game's ASW station), watched
        // by their formation's own update (Patches/ConvoyEscortPatch, every ConvoyLookSeconds of the battle's clock; their side's ASW
        // assignment as the game makes it), in our battles only (GameFacts.Convoys), each part failing alone (logged once, left out):
        // - Turning together (TurnTogether, LookTurn; Core/Sim/ConvoyHelm). As its leader is re-aimed away from what its side found
        //   (TriggerFired, Withdraw: the first leg written with no formation wheel), a turn of ConvoyHelm.TogetherDeg or more: each
        //   station rotated back by the turn (UnitFormation.ChangeStationPosition: with its leader turned, Station.GeoPosition puts it
        //   where its ship already is, no station flipped to the far side of the leader), and each ship keeping its station (in
        //   VesselStates.MovingInFormation) given its leader's heading, live, as a course of its own (LeaderHeading: the state steers a
        //   CourseCommand before any station keeping, MovingInFormation.cs:52-56, so never the full astern of a station behind it,
        //   99-109): all turn as their leader does, the same way. Each let go to keep its station once it and its leader have turned
        //   (ConvoyHelm.Look); held slower than its leader while its station is behind it and near (the game would back it); let go
        //   anyway after ConvoyHelm.TurnMostSeconds, or once the game has set a course of its own or it has left the station keeping (a
        //   hunt, a torpedo evaded). Not the game's wheel (UnitFormation.PerformConsequetiveTurn): it ends a ship's turn as soon as its
        //   station bears within 30° of its bow, and at once on the outer side (MovingInFormation.cs:80-91), into the same scramble.
        //   A ship away from its station (the escort hunting, sprinting) has its station rotated alone, and comes back to it; so does
        //   one already on a course (the keel watch's, the game's: ConvoyHelm.TakesIntoTurn). A turn is never left
        //   behind: let go when its leader is gone (WatchConvoy), from the battle's watcher when its formation is disbanded, its leader
        //   changed or its time up (ExpireTurns), and every ship held let go on any failure here or in the patches (ReleaseTurns).
        //   An AI convoy's leader turned off shallows by the keel watch turns its ships together the same way.
        // - The escort's leash (Leash; ConvoyHelm.Hunts). After the game's ASW assignment (UnitFormation.CheckASWAssignment: a submarine
        //   on its side's table within 30 nm, to its ASW station's ship), and at each look: a hunt for a submarine (AI._contactsToInvestigate)
        //   kept only while the escort and the submarine (where they are, as the game's assignment measures them) are within
        //   ConvoyHelm.LeashNm of the convoy's leader, else dropped (Drop: the contact, and what it would classify, identify or attack,
        //   so that its ClassifySubmergedContact sprint at flank ends) and the escort sent back to its station; no new hunt till it is
        //   back within ConvoyHelm.RehuntNm. An assignment undone is given to the nearest other submarine within the leash (the game's
        //   loop gives the escort one at a time). Each hunt taken up and dropped logged.
        // - The escort's stuck course: the game's baffles-clearing turn (VesselStates.ClearBafflesTurningBack, after a sprint and drift
        //   about its station) holds a course of its own (its heading +180 without a towed array, its heading with one) that nothing
        //   lets go, and the states after it steer it (MovingInFormation, Default). Noted as the turn begins, let go once the escort has
        //   left it (that state reads it each step, with no check for none: never let go there). An escort keeping its station with no
        //   waypoint (the listening state after it drops them, and the game only gives a Default station's ship its station back,
        //   UnitFormation.OnUpdate) is given its station back (ReturnToFormation).
        private const float ConvoyLookSeconds = 1;
        // A nautical mile in the game's units (its 27.559496 per nm: Utils, the 30 nm of CheckASWAssignment = 826.78).
        private const float GameUnitsPerNm = 27.559496f, AswReachNm = 30;
        private const string ConvoyTurnPart = "turning an enemy convoy together", ConvoyLeashPart = "keeping an enemy convoy's escort on its leash",
                             ConvoyBafflesPart = "letting an enemy convoy's escort's baffles course go",
                             ConvoyExpiryPart = "letting an enemy convoy's turn together go when it is over";

        // An AI convoy's formation: its name, its escort (null: none), when it is next looked at, its escort's leash and baffles
        // course, its turn under way (null: none).
        private sealed class ConvoyWatch
        {
            public UnitFormation Formation;
            public string Name, EscortName;
            public ObjectBase Escort;
            public float NextLook;
            public bool Returning;
            public ICourseCommand BafflesCourse;
            public int BafflesLetGo;
            public ConvoyTurn Turn;
            public readonly HashSet<ObjectBase> Hunting = new HashSet<ObjectBase>();
        }

        // A turn together: its leader, when it began, the course it was sent for, and the ships holding their leader's heading.
        private sealed class ConvoyTurn
        {
            public ObjectBase Leader;
            public float Started;
            public double Course, TurnDeg;
            public readonly Dictionary<ObjectBase, LeaderHeading> Holding = new Dictionary<ObjectBase, LeaderHeading>();
        }

        // A course that is the leader's heading, read each time the game steers by it (the last one read once the leader is gone).
        private sealed class LeaderHeading : ICourseCommand
        {
            public ObjectBase Leader;
            public float Last;

            public float GetDemandedCourse(ObjectBase obj)
            {
                try
                {
                    if (Leader != null && !Leader.IsDestroyed)
                        Last = Leader.transform.eulerAngles.y;
                }
                catch (Exception)
                {
                    // (Never into the game's state: the last heading.)
                }
                return Last;
            }
        }

        // Each formation looked at (null: not an AI convoy's), and the AI convoys' ships by tag (once the battle's plan is up).
        private static readonly Dictionary<UnitFormation, ConvoyWatch> Convoys = new Dictionary<UnitFormation, ConvoyWatch>();
        private static Dictionary<string, BattleUnit> _convoyShips;

        private static void ResetConvoys()
        {
            // (Any ship still held let go: a restart of the same scene keeps nothing, but no turn is left behind either way.)
            try { ReleaseTurns(); } catch (Exception) { }
            Convoys.Clear();
            _convoyShips = null;
        }

        // An AI convoy's formation's watch; null: not one (known only once the mission's load is over: its units tagged and in it).
        private static ConvoyWatch ConvoyOf(UnitFormation formation)
        {
            if (formation == null)
                return null;
            if (Convoys.TryGetValue(formation, out ConvoyWatch known))
                return known;
            if (Plan == null || !_loadDone)
                return null;
            // ((Allied battle AI, package 2) The convoys the computer runs (AiRun): the enemy's, and an allied convoy, whose ships turn
            // together and whose escort hunts on its leash exactly as an enemy convoy's. Never the player's own convoy.)
            if (_convoyShips == null)
                _convoyShips = Plan.Units.Where(u => AiRun(u) && u.Kind == BattleUnitKind.Ship && u.TaskForce?.Convoy != null)
                    .GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            ConvoyWatch watch = null;
            foreach (SeaPower.Station station in formation.Stations)
            {
                ObjectBase unit = station?.UnitObject;
                if (unit == null || string.IsNullOrEmpty(unit._campaignTag) || !_convoyShips.TryGetValue(unit._campaignTag, out BattleUnit planned))
                    continue;
                watch = watch ?? new ConvoyWatch { Formation = formation, Name = planned.GroupName ?? planned.Tag };
                if (BattleOrders.IsEscort(planned))
                {
                    watch.Escort = unit;
                    watch.EscortName = $"{planned.Hull?.Name ?? planned.Tag} ({planned.Tag})";
                }
            }
            Convoys[formation] = watch;
            return watch;
        }

        private static float NmBetween(ObjectBase a, ObjectBase b) => (a.transform.position - b.transform.position).magnitude / GameUnitsPerNm;

        // Each look at an AI convoy's formation (its own update, after it: Patches/ConvoyEscortPatch).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WatchConvoy(UnitFormation formation)
        {
            if (Plan == null || !_loadDone || !(ConvoyOf(formation) is ConvoyWatch watch) || MissionTime < watch.NextLook)
                return;
            watch.NextLook = MissionTime + ConvoyLookSeconds;
            ObjectBase leader = formation.LeaderStation?.UnitObject;
            // (No leader left: a turn under way is let go, not left holding a heading no one steers.)
            if (leader == null || leader.IsDestroyed)
            {
                if (watch.Turn != null)
                    try { LetTurnGo(watch); } catch (Exception e) { Failed(ConvoyTurnPart, e); }
                return;
            }
            if (watch.Turn != null && !HasFailed(ConvoyTurnPart))
                try { LookTurn(watch, leader); } catch (Exception e) { ReleaseTurns(); Failed(ConvoyTurnPart, e); }
            if (watch.Escort == null || watch.Escort.IsDestroyed || watch.Escort.Formation != formation)
                return;
            if (!HasFailed(ConvoyLeashPart))
                try { Leash(watch, leader, assigned: false); } catch (Exception e) { Failed(ConvoyLeashPart, e); }
            if (!HasFailed(ConvoyBafflesPart))
                try { LetBafflesGo(watch); } catch (Exception e) { Failed(ConvoyBafflesPart, e); }
        }

        // After the game's ASW assignment of an AI convoy's formation (Patches/ConvoyEscortPatch).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void LeashAssignments(UnitFormation formation)
        {
            if (Plan == null || !_loadDone || HasFailed(ConvoyLeashPart) || !(ConvoyOf(formation) is ConvoyWatch watch)
                || watch.Escort == null || watch.Escort.IsDestroyed || watch.Escort.Formation != formation)
                return;
            ObjectBase leader = formation.LeaderStation?.UnitObject;
            if (leader == null || leader.IsDestroyed)
                return;
            try { Leash(watch, leader, assigned: true); } catch (Exception e) { Failed(ConvoyLeashPart, e); }
        }

        // An AI convoy's escort starting its baffles-clearing turn (Patches/ConvoyEscortPatch): the course the state has just set noted.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void BafflesTurning(Vessel vessel)
        {
            if (Plan == null || !_loadDone || (object)vessel == null || HasFailed(ConvoyBafflesPart))
                return;
            foreach (ConvoyWatch watch in Convoys.Values)
                if (watch != null && ReferenceEquals(watch.Escort, vessel))
                {
                    watch.BafflesCourse = vessel.CourseCommand.Value;
                    return;
                }
        }

        // The escort's hunts kept on the leash (`assigned`: right after the game's assignment, which a drop undoes in the same frame).
        private static void Leash(ConvoyWatch watch, ObjectBase leader, bool assigned)
        {
            ObjectBase escort = watch.Escort;
            List<ObjectBase> contacts = escort._ai._contactsToInvestigate;
            string Named(ObjectBase submarine) => string.IsNullOrEmpty(submarine._campaignTag) ? submarine.name : submarine._campaignTag;
            float escortNm = NmBetween(escort, leader);
            watch.Returning = ConvoyHelm.StillReturning(watch.Returning, escortNm);
            bool dropped = false;
            for (int i = contacts.Count - 1; i >= 0; i--)
            {
                if (!(contacts[i] is Submarine submarine) || submarine == null || submarine.IsDestroyed)
                    continue;
                // ((Allied battle AI, package 2) An allied convoy's escort never hunts a submarine that is not of a side hostile to its own:
                // the game's ASW assignment takes every submarine on its side's table (UnitFormation.CheckASWAssignment has no test of
                // the relation), and the allied table holds the player's boats too (shared). Dropped at once, untold: no hunt began.)
                if (Allies(escort) && !HostileSides(escort._taskforce, submarine._taskforce))
                {
                    Drop(escort, submarine);
                    watch.Hunting.Remove(submarine);
                    continue;
                }
                float contactNm = NmBetween(submarine, leader);
                if (ConvoyHelm.Hunts(escortNm, contactNm, watch.Returning))
                {
                    if (watch.Hunting.Add(submarine))
                        Plugin.Log.LogInfo($"Battle: {watch.Name}: its escort {watch.EscortName} hunts {Named(submarine)}, {contactNm:0.0} nm from the convoy "
                                           + $"(itself {escortNm:0.0} nm), {BattleHours() * 60:0} min in.");
                    continue;
                }
                Drop(escort, submarine);
                dropped = true;
                if (watch.Hunting.Remove(submarine) || !assigned)
                    Plugin.Log.LogInfo($"Battle: {watch.Name}: its escort {watch.EscortName} drops its hunt for {Named(submarine)}, {contactNm:0.0} nm from "
                                       + $"the convoy (itself {escortNm:0.0} nm; leash {ConvoyHelm.LeashNm:0} nm): back to its station, {BattleHours() * 60:0} min in.");
            }
            if (dropped)
            {
                watch.Returning = ConvoyHelm.StillReturning(true, escortNm);
                escort._performingFormationTurn = false;
                escort._performingOuterTurn = false;
                if (assigned && contacts.Count == 0)
                    Reassign(watch, leader, escortNm);
            }
            // (Back at its station keeping with no waypoint: its station given back.)
            if (contacts.Count == 0 && escort.StateMachine?.CurrentState is global::VesselStates.MovingInFormation && !escort.HasWaypoints())
                watch.Formation.ReturnToFormation(escort);
        }

        // A hunt dropped: the contact, and what the escort would classify, identify or attack of it.
        private static void Drop(ObjectBase escort, ObjectBase submarine)
        {
            escort._ai._contactsToInvestigate.Remove(submarine);
            submarine._ai?._enemiesInvestigatingThisUnit.Remove(escort);
            if (escort._ai._objectToClassify == submarine)
                escort._ai._objectToClassify = null;
            if (escort._ai._objectToIdentify == submarine)
                escort._ai._objectToIdentify = null;
            if (escort._ai._objectToAttack == submarine)
                escort._ai._objectToAttack = null;
        }

        // The nearest other submarine on its side's table that no one investigates, within the game's 30 nm of the escort and on the
        // leash, given to it as the game's assignment would.
        private static void Reassign(ConvoyWatch watch, ObjectBase leader, float escortNm)
        {
            ObjectBase escort = watch.Escort;
            Taskforce side = watch.Formation._taskforce;
            if (side?.PlottingTable == null)
                return;
            Submarine best = null;
            float bestNm = float.MaxValue;
            foreach (var entry in side.PlottingTable.LocalVehicles)
            {
                if (!(entry.Key is Submarine submarine) || submarine == null || submarine.IsDestroyed || submarine._ai == null || submarine._ai._enemiesInvestigatingThisUnit.Count > 0)
                    continue;
                // ((Allied battle AI, package 2) Never a friend's boat for an allied escort (as Leash): only one of a side hostile to it.)
                if (Allies(escort) && !HostileSides(escort._taskforce, submarine._taskforce))
                    continue;
                float nm = NmBetween(escort, submarine);
                if (nm <= AswReachNm && nm < bestNm && ConvoyHelm.Hunts(escortNm, NmBetween(submarine, leader), watch.Returning))
                {
                    best = submarine;
                    bestNm = nm;
                }
            }
            if (best == null)
                return;
            escort._ai._contactsToInvestigate.Add(best);
            best._ai._enemiesInvestigatingThisUnit.Add(escort);
        }

        // The baffles-clearing course let go once the escort has left that turn.
        private static void LetBafflesGo(ConvoyWatch watch)
        {
            ObjectBase escort = watch.Escort;
            if (watch.BafflesCourse == null || escort.StateMachine?.CurrentState is global::VesselStates.ClearBafflesTurningBack)
                return;
            if (ReferenceEquals(escort.CourseCommand.Value, watch.BafflesCourse))
            {
                escort.CourseCommand.Value = null;
                if (++watch.BafflesLetGo == 1)
                    Plugin.Log.LogInfo($"Battle: {watch.Name}: its escort {watch.EscortName}'s baffles-clearing course let go, {BattleHours() * 60:0} min in (each time, not logged again).");
            }
            watch.BafflesCourse = null;
        }

        // An AI convoy's leader re-aimed along `way` (TriggerFired, Withdraw): its ships turned together when the turn is
        // ConvoyHelm.TogetherDeg or more.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TurnTogether(ObjectBase leader, List<GeoPoint> way)
        {
            if (way == null || way.Count == 0 || HasFailed(ConvoyTurnPart) || !Patches.ConvoyEscortPatch.Ours()
                || !(leader.Formation is UnitFormation formation) || formation.LeaderStation?.UnitObject != leader || !(ConvoyOf(formation) is ConvoyWatch watch))
                return;
            try
            {
                double heading = TrueCourseOf(leader);
                double course = GeoPoint.BearingDeg(GameGeo.FromGame(leader._geoPosition._latitude, leader._geoPosition._longitude), way[0]);
                if (!ConvoyHelm.TurnsTogether(heading, course))
                    return;
                LetTurnGo(watch);
                double turnDeg = ConvoyHelm.Off(course - heading);
                // (On the watch before any ship is held, so that a failure part way lets go of those already held.)
                var turn = new ConvoyTurn { Leader = leader, Started = MissionTime, Course = course, TurnDeg = turnDeg };
                watch.Turn = turn;
                int away = 0, steered = 0;
                foreach (SeaPower.Station station in formation.Stations.ToList())
                {
                    ObjectBase ship = station?.UnitObject;
                    if (station == formation.LeaderStation || ship == null || ship.IsDestroyed || ship.IsAirUnit || station.UnitActsIndependently.Value)
                        continue;
                    Vector3 was = station.StationPosition;
                    var (right, ahead) = ConvoyHelm.StationAfter(was.x, was.z, turnDeg);
                    var after = new Vector3((float)right, was.y, (float)ahead);
                    bool keeping = ship.StateMachine?.CurrentState is global::VesselStates.MovingInFormation;
                    if (!keeping)
                    {
                        // (Away from it: hunting, sprinting about it. Its station alone, which it comes back to.)
                        station.StationPosition = after;
                        away++;
                        continue;
                    }
                    formation.ChangeStationPosition(station, after);
                    // (Not one on a course of the keel watch's, or of the game's: its station alone, as it steers.)
                    if (!ConvoyHelm.TakesIntoTurn(keeping, ship.CourseCommand.Value != null || KeelHolds.ContainsKey(ship._campaignTag ?? "")))
                    {
                        steered++;
                        continue;
                    }
                    // (Out of any wheel of the game's: the hold steers it, as Leash leaves the escort.)
                    ship._performingFormationTurn = false;
                    ship._performingOuterTurn = false;
                    var held = new LeaderHeading { Leader = leader, Last = (float)heading };
                    ship.CourseCommand.Value = held;
                    turn.Holding[ship] = held;
                }
                Plugin.Log.LogInfo($"Battle: {watch.Name} turns together {turnDeg:+0;-0} deg for {course:000}, {BattleHours() * 60:0} min in: {turn.Holding.Count} ships on their "
                                   + $"leader's heading, stations kept{(away > 0 ? $" ({away} away from its station)" : "")}{(steered > 0 ? $" ({steered} on a course of its own)" : "")}.");
                if (turn.Holding.Count == 0)
                    watch.Turn = null;
            }
            catch (Exception e)
            {
                ReleaseTurns();
                Failed(ConvoyTurnPart, e);
            }
        }

        // (Every ship of every turn under way let go (a failure here or in the patches, the battle's end): its
        // course nulled while it is still ours, never left holding a heading for the rest of the battle. Each ship on its own.)
        public static void ReleaseTurns()
        {
            foreach (ConvoyWatch watch in Convoys.Values.ToList())
                if (watch?.Turn != null)
                    LetTurnGo(watch);
        }

        // (From the battle's watcher, whatever the formations' updates do: a turn whose formation is disbanded
        // (its update no longer called), whose leader is gone, or that has run past ConvoyHelm.TurnMostSeconds is let go.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExpireTurns()
        {
            foreach (ConvoyWatch watch in Convoys.Values.ToList())
            {
                if (watch?.Turn == null)
                    continue;
                ObjectBase leader = watch.Formation.LeaderStation?.UnitObject;
                if (ConvoyHelm.TurnEnds(watch.Formation._isDisbanded, leader == null || leader.IsDestroyed || !ReferenceEquals(leader, watch.Turn.Leader),
                                        MissionTime - watch.Turn.Started))
                    LetTurnGo(watch);
            }
        }

        // A turn under way, at a look: each ship holding its leader's heading let go (ConvoyHelm.Look), held slower, or kept on.
        private static void LookTurn(ConvoyWatch watch, ObjectBase leader)
        {
            ConvoyTurn turn = watch.Turn;
            // (A new leader, the old one sunk: its heading is no one's to hold.)
            if (!ReferenceEquals(turn.Leader, leader))
            {
                LetTurnGo(watch);
                return;
            }
            GeoPoint at = GameGeo.FromGame(leader._geoPosition._latitude, leader._geoPosition._longitude);
            double course = turn.Course;
            if (leader.CommandPosition is GeoPosition sent)
            {
                GeoPoint to = GameGeo.FromGame(sent._latitude, sent._longitude);
                if (GeoPoint.DistanceNm(at, to) >= 0.1)
                    course = GeoPoint.BearingDeg(at, to);
            }
            double leaderHeading = TrueCourseOf(leader), seconds = MissionTime - turn.Started;
            foreach (var entry in turn.Holding.ToList())
            {
                ObjectBase ship = entry.Key;
                if (ship == null || ship.IsDestroyed || !ReferenceEquals(ship.CourseCommand.Value, entry.Value))
                {
                    turn.Holding.Remove(ship);
                    continue;
                }
                // (Off its station keeping: a hunt, a torpedo evaded. The baffles turn sets its own course, so it isn't ours there.)
                SeaPower.Station station = watch.Formation.GetStationForUnit(ship);
                if (station == null || !(ship.StateMachine?.CurrentState is global::VesselStates.MovingInFormation))
                {
                    ship.CourseCommand.Value = null;
                    turn.Holding.Remove(ship);
                    continue;
                }
                GeoPosition where = station.GeoPosition;
                GeoPoint here = GameGeo.FromGame(ship._geoPosition._latitude, ship._geoPosition._longitude), post = GameGeo.FromGame(where._latitude, where._longitude);
                double stationNm = GeoPoint.DistanceNm(here, post);
                double shipCourse = TrueCourseOf(ship), bearing = stationNm >= 0.01 ? GeoPoint.BearingDeg(here, post) : shipCourse;
                switch (ConvoyHelm.Look(leaderHeading, course, shipCourse, bearing, stationNm, seconds))
                {
                    case TurnHold.LetGo:
                        ship.CourseCommand.Value = null;
                        turn.Holding.Remove(ship);
                        break;
                    case TurnHold.Slow:
                        ship.SetSpeedCommand(new ConstantSpeed(Math.Max(1f, leader._velocityInKnots - (float)ConvoyHelm.SlowerKn), ship));
                        break;
                }
            }
            if (turn.Holding.Count == 0)
            {
                watch.Turn = null;
                Plugin.Log.LogInfo($"Battle: {watch.Name} has turned together ({seconds:0} s): its ships keep their stations again.");
            }
        }

        // Every ship of a turn let go (a new turn, a new leader, a failure, the turn over), each on its own: one failing doesn't keep
        // the others held. The turn is off the watch first, whatever happens.
        private static void LetTurnGo(ConvoyWatch watch)
        {
            ConvoyTurn turn = watch.Turn;
            watch.Turn = null;
            if (turn == null)
                return;
            foreach (var entry in turn.Holding.ToList())
            {
                try
                {
                    if (entry.Key != null && !entry.Key.IsDestroyed && ReferenceEquals(entry.Key.CourseCommand.Value, entry.Value))
                        entry.Key.CourseCommand.Value = null;
                }
                catch (Exception e)
                {
                    Failed($"letting a ship of {watch.Name} go from its turn", e);
                }
            }
            turn.Holding.Clear();
        }

        // --- The player's submarines at their Ahead Slow speed as they spawn (0.25, battle fixes item 1: the player's
        // submarines start at Ahead Slow, at periscope depth) ---------------------------------------------------------------------
        // The game spawns a mission's submarine at its telegraph's fifth of its flank speed (SceneCreator.SetAdditionalParameters:
        // telegraph x max / 5; a Los Angeles at Ahead Slow 6.4 kn, where its Ahead Slow is 5), not at its telegraph's speed as its own
        // spawners do (DM, CivilianRoute: SP._telegraphVelocities[telegraph + 1], times the surface coefficient surfaced). Each of the
        // player's campaign submarines (MissionWriter: Ahead Slow, BattleOrders.PlayerTelegraphOf) is set to its telegraph's speed as
        // it spawns (Patches/BattleTagPatch, once tagged). The AI's are left as the game spawns them (Ahead Slow or Half, BattleOrders.
        // TelegraphOf: a Victor III at Ahead Half spawns at 12.4 kn for its 10, slowing in a minute).
        // ((Allied battle AI, package 1) An ally's boat is the AI's: left as the game spawns it, as the enemy's.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void StartSpeed(ObjectBase unit)
        {
            if (Plan == null || !(unit is Submarine submarine) || string.IsNullOrEmpty(submarine._campaignTag)
                || !Plan.Units.Any(u => u.Tag == submarine._campaignTag && Players(u) && u.Kind == BattleUnitKind.Submarine))
                return;
            float[] speeds = submarine.SP?._telegraphVelocities;
            int telegraph = submarine._telegraph;
            if (speeds == null || telegraph < 0 || telegraph + 1 >= speeds.Length)
                return;
            float knots = speeds[telegraph + 1] * (submarine.IsSubmerged.Value ? 1 : submarine.SP._surfaceCoefficient), spawned = submarine._velocityInKnots;
            submarine._velocityInKnots = knots;
            submarine._velocityInUnity = knots * 0.0076554087f;
            Plugin.Log.LogInfo($"Battle: {submarine._campaignTag} ({submarine._obp?._objectIniName}) starts at its telegraph {telegraph}'s {knots:0.#} kn (spawned at {spawned:0.#}).");
        }
    }
}
