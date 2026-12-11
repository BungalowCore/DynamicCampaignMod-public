using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Campaign aircraft's fuel in a played battle (0.22: the fuel synced into the battle, aircraft sent home at bingo):
    // - a mission can't set an aircraft's fuel (the game reads RangeInKm only from its save files), so once the battle is up
    //   each campaign aircraft is given the share of its full load its flight has in the campaign (BattleUnit.FuelShare; one off
    //   its field in the battle starts full) as the same share of the game's full range (Game/Battle/BattleSession: StartRange);
    // - its base is never in the battle (0.23: unless within 300 nm, below) and the game sends home at bingo only aircraft with
    //   a home on its map, and destroys those without one when their fuel runs out: once what it has left flies no farther than
    //   its field and its reserve (Bingo, looked at every half second), it turns for home and leaves the battle ((0.25) at its way
    //   home, Leaves; taken out, not lost), the player told ("<flight> returning to base: bingo fuel"); after the battle its
    //   flight goes home on what it has (Battles.Apply).
    // - (0.23, the audit's B1b) what the battle read of each campaign aircraft comes back in one record (FlightExit): why it was
    //   going home, its fuel, where it was last, how it left and whether it ran dry.
    // - (0.23, the audit's B1a) one sent home by the player's Return to base or the game's own flies to its field in the battle,
    //   called off by a new order or waypoint (LookHome, RouteWaypoint), and is out of it ((0.25) at its way home: Leaves).
    // - (0.23: enemy strikers that go home stop holding the player's exit) the AI's strike flights go home the
    //   same way once they have released their strike weapons, their escorts with them (Raids, StrikeDone, EscortsGo).
    // - (0.23) the player told of a flight's joker fuel, about 5 min before bingo (Joker); one
    //   at bingo whose reserve is gone left with enemy fighters 40 to 110 nm off (0.25: none holds it now).
    // - (0.25, battle fixes item 2: an aircraft despawns only when its origin base is not on the map; aircraft from a
    //   carrier never despawn; those whose base is not in the battle fly far, about 300 nm) one with its
    //   home in the battle (a field, its own carrier) lands there, never taken out; one whose home is beyond flies its way home, up
    //   to 300 nm, and is out of the battle only there (Leaves); while it flies there it holds no battle open (NotGoingHome).
    // - (0.23, airbases in the battle) every field of either side within 300 nm is in the battle
    //   (Sim/BattleFields): one homed on a field there has it as its home (FieldHome); one whose field is beyond flies home and
    //   lands at one there only once short (DivertTo); what it is aboard as the battle ends comes back (FlightExit.LandedOn).
    internal static class BattleFuel
    {
        // A little more than the way home and the reserve, for the way flown until the next look and the turn for home.
        public const double MarginNm = 5;

        // (0.22: a CAP ticked in entered at bingo and turned home at once, unwarned) A
        // flight's fuel as it would come into a battle now: its share of a full load, and whether that is bingo already (Bingo's
        // rule, from where it is: the way to the field it would fly home to, its reserve and MarginNm).
        public static (double Share, bool AtBingo) Of(CampaignState state, AirOperations air, Flight flight)
        {
            double share = flight.MaxFuelNm > 0 ? Math.Max(0, Math.Min(1, flight.FuelNm / flight.MaxFuelNm)) : 1;
            // (0.24: a carrier flight's home is her place now; (rework A) the way to where it meets her, as AirOperations.IsBingo: Home.WayNm.)
            Home home = air.DestinationOf(flight);
            bool bingo = home != null && flight.MaxFuelNm > 0
                         && share * flight.MaxFuelNm <= home.WayNm(flight.Position, flight.SpeedKnots) + AirOperations.ReserveNm(flight) + MarginNm;
            return (share, bingo);
        }

        // "fuel 35 %", "fuel 20 % (bingo: will turn home)" (the deployment screen's flight tiles).
        public static string Describe(CampaignState state, AirOperations air, Flight flight)
        {
            var (share, bingo) = Of(state, air, flight);
            return $"fuel {share:P0}" + (bingo ? " (bingo: will turn home)" : "");
        }

        // The game's range to give a campaign aircraft at the battle's start: its share of `maxRange` (the game's full range).
        public static double StartRange(BattleUnit unit, double maxRange) => maxRange * Math.Max(0, Math.Min(1, unit.FuelShare));

        // Whether an aircraft at `at` with `share` of its full load left must go home now: what that flies (at the campaign's
        // cruise) is no more than the way to its field, its reserve and MarginNm. Not one with no field to go to.
        // (0.22.1, players' aircraft lost "out of fuel" on the way home) The way home at `burnFactor` (BurnFactor): the game
        // burns more fuel a mile for the weight an aircraft carries home (tanks, pylons, missiles kept), so jets left too late on
        // the nominal range.
        public static bool Bingo(BattleUnit unit, GeoPoint at, double share, double burnFactor = 1) =>
            unit.Kind == BattleUnitKind.Aircraft && unit.HomeField.HasValue && unit.FullFuelNm > 0
            && share * unit.FullFuelNm <= GeoPoint.DistanceNm(at, unit.HomeField.Value) * Math.Max(1, burnFactor) + unit.ReserveNm + MarginNm;

        // The weight part of the game's fuel burn (Aircraft.UpdateFuelConsumption: 1 + its loadout's mass over its empty mass; the
        // game also weighs speed and height, and caps nothing), at most MaxBurnFactor; 1 when the masses aren't known.
        // (BattleSession applies it only once an aircraft has dropped its strike ordnance: its weight home.)
        public const double MaxBurnFactor = 2;

        public static double BurnFactor(double loadoutMass, double emptyMass) =>
            emptyMass > 0 && loadoutMass > 0 ? Math.Min(MaxBurnFactor, 1 + loadoutMass / emptyMass) : 1;

        // (0.23) Short of home: its reserve gone, what it has flies no farther than the way to its field (at
        // `burnFactor`, as Bingo's) and MarginNm: a field of the battle it reaches is then its home (DivertTo, ManageHome). Not one
        // with no field to go to. ((0.25, battle fixes item 2) It no longer frees one held by enemy fighters: none holds one now,
        // Leaves.)
        public static bool ShortOfHome(BattleUnit unit, GeoPoint at, double share, double burnFactor = 1) =>
            unit.Kind == BattleUnitKind.Aircraft && unit.HomeField.HasValue && unit.FullFuelNm > 0
            && share * unit.FullFuelNm <= GeoPoint.DistanceNm(at, unit.HomeField.Value) * Math.Max(1, burnFactor) + MarginNm;

        // (0.23, airbases in battles; a flight from a field beyond the battle flies home, landing in the battle only if short) The
        // field of its side in the battle a campaign aircraft is to have as its home there (`fields`: the battle's fields standing):
        // the nearest it can reach once its fuel can't get it home (DivertTo), else its own (BattleUnit.HomeTag), else none (null), so
        // that the game's own pick (an aircraft with no home is given the nearest field in its range) lands it at no other field.
        // ((0.25, battle fixes item 3) A carrier's flight none: it lands aboard her only, never at a field, as on the campaign map,
        // CarrierAir; Battles.Apply takes no field landing of hers. Its HomeTag, her ship's, is no field's.)
        // ((Allied battle AI, package 1) A field of its side under its own command in the battle (BattleSides.SameCommand: the player's
        // aircraft the player's fields, an ally's the allies'): the game takes no home of another of its sides, friendly or not.)
        public static string FieldHome(BattleUnit unit, GeoPoint at, double share, IEnumerable<BattleUnit> fields, double burnFactor = 1)
        {
            if (BattleFields.CarrierFlight(unit))
                return null;
            List<BattleUnit> standing = (fields ?? Enumerable.Empty<BattleUnit>()).Where(f => f.Kind == BattleUnitKind.Field && BattleSides.SameCommand(f, unit)).ToList();
            return DivertTo(unit, at, share, standing, burnFactor) ?? (unit.HomeTag != null && standing.Any(f => f.Tag == unit.HomeTag) ? unit.HomeTag : null);
        }

        // Its fuel can't get it home (ShortOfHome: its reserve gone, at `burnFactor`; or it has no field to go home to): the nearest
        // field of its side in `fields` it can reach (the way there at that burn and MarginNm); null when none, or when not short.
        public static string DivertTo(BattleUnit unit, GeoPoint at, double share, IEnumerable<BattleUnit> fields, double burnFactor = 1)
        {
            if (unit.Kind != BattleUnitKind.Aircraft || unit.FullFuelNm <= 0 || unit.HomeField.HasValue && !ShortOfHome(unit, at, share, burnFactor))
                return null;
            return (fields ?? Enumerable.Empty<BattleUnit>())
                .Where(f => f.Kind == BattleUnitKind.Field && BattleSides.SameCommand(f, unit) && Reaches(unit, at, share, f.Position, burnFactor))
                .OrderBy(f => GeoPoint.DistanceNm(at, f.Position)).Select(f => f.Tag).FirstOrDefault();
        }

        // Whether what it has left gets it to a field at `field`: the way there at `burnFactor` and MarginNm (DivertTo's test); true
        // when its fuel isn't known.
        public static bool Reaches(BattleUnit unit, GeoPoint at, double share, GeoPoint field, double burnFactor = 1) =>
            unit.FullFuelNm <= 0 || GeoPoint.DistanceNm(at, field) * Math.Max(1, burnFactor) + MarginNm <= share * unit.FullFuelNm;

        // What the player is told as a flight of theirs makes for a field in the battle short of fuel for its own: "Ripper 1 short
        // of fuel for NAF Atsugi: landing at Kadena AB, to be based there."
        public static string DivertingText(string flight, string field, string home) =>
            $"{flight} short of fuel for {home ?? "its field"}: landing at {field}, to be based there.";

        // (0.23: the joker toast in battle) Joker: within its JokerNm of bingo, not at it yet (Bingo's rule
        // at `burnFactor`). The player is told once a flight, in the battle only, a toast of the game's that never pauses (JokerText).
        // JokerNm: what it burns in about JokerMinutes, at the more of its cruise and its burn on station (Battles.AddFlight, AddSortie).
        public const double JokerMinutes = 5;

        public static double JokerNmOf(AircraftSpec aircraft) =>
            aircraft == null ? 0 : JokerMinutes / 60 * Math.Max(aircraft.CruiseKnots, aircraft.LoiterBurnNmPerHour);

        public static bool Joker(BattleUnit unit, GeoPoint at, double share, double burnFactor = 1) =>
            unit.JokerNm > 0 && unit.FullFuelNm > 0 && !Bingo(unit, at, share, burnFactor) && Bingo(unit, at, share - unit.JokerNm / unit.FullFuelNm, burnFactor);

        // "Ripper 1 joker fuel: about 5 min to bingo" (as the bingo line, "Ripper 1 returning to base: bingo fuel").
        public static string JokerText(string flight) => $"{flight} joker fuel: about {JokerMinutes:0} min to bingo";

        // Why a flight turned for home at bingo (FlightExit.Reason, AirOperations.ReturnToBase's reason).
        public const string BingoReason = "bingo fuel";

        // (0.23, the audit's B1a: every RTB counts, both sides) Why a flight sent home in a battle goes: the
        // player's Return to base (the unit's or formation's menu, the T key), or the game's own (an RTB it gives an aircraft whose
        // field or deck it can't go to).
        public const string OrderedHomeReason = "ordered home", MissionOverReason = "mission over: going home";

        // The game's ReturnToBase state entered with no home to go to: by the T key, the player's, unless the game's order took it
        // there (`orderWasReturnToBase`, its CurrentOrder as it entered) or it is the game's Winchester (weapons expended).
        public static string StateReason(bool winchester, bool orderWasReturnToBase) =>
            winchester || orderWasReturnToBase ? MissionOverReason : OrderedHomeReason;

        // What the player is told as a flight of theirs is sent home, once a flight: the campaign map's line (AirOperations.ReturnToBase),
        // "Ripper 1 returning to NAF Atsugi (ordered home)."; "returning to base" with no field known.
        public static string ReturningText(string flight, string field, string reason) => $"{flight} returning to {field ?? "base"} ({reason}).";

        // The field a campaign aircraft goes home to, by name: the base at its HomeField (an air base first); null when none.
        public const double FieldNameNm = 1;

        public static string FieldName(CampaignState state, BattleUnit unit) =>
            unit.HomeField is GeoPoint home
                ? state.Definition.bases.Select(b => (Base: b, Nm: GeoPoint.DistanceNm(state.Position(b), home))).Where(b => b.Nm <= FieldNameNm)
                    .OrderBy(b => b.Base.kind == BaseKind.AirBase ? 0 : 1).ThenBy(b => b.Nm).Select(b => b.Base.name).FirstOrDefault()
                : null;

        // (0.23, B1a; the audit: "Without the cancel step, an RTB'd flight that is re-tasked vanishes later") What a look at an
        // aircraft sent home finds. One at bingo goes whatever it is told, as before. Otherwise: the waypoint home (HomeWaypoint)
        // all its route has (`firstWaypoint`, RouteWaypoint), it goes on; a new order of the player's (`newOrder`: an attack,
        // refuelling) or another waypoint on its route, it is called off and stays in the battle as any unit. With no waypoint
        // left: within ReachedNm of the one home (reached), set again on the way unless over its field already (it holds there
        // until clear); farther, its waypoints were taken off: called off. (B1a) One on station on its formation's
        // leader (`onLeader`): all of it is the leader's (its route, its order, how far it is from where it was sent), and the
        // leader's own look sets it on the way again; a leader not going home (`leaderGoingHome`: called off, or a formation it
        // was put in) takes it along: called off. What it flies on not given a way home of its own (`ownWay` false: a wingman
        // that flew on its leader and now leads, the leader's route copied, or flies alone) is set on its way; one on station
        // on such a leader goes on (the leader's look sets it on its way).
        public enum HomeLook { Keep, TurnAgain, Cancel }

        public const string HomeWaypoint = "Home";
        public const double ReachedNm = 5;

        public static HomeLook LookHome(string reason, bool newOrder, string firstWaypoint, double nmFromWaypoint, double nmFromField,
                                        bool onLeader = false, bool leaderGoingHome = true, bool ownWay = true)
        {
            if (reason == null || reason == BingoReason)
                return HomeLook.Keep;
            if (onLeader && !leaderGoingHome || newOrder || !string.IsNullOrEmpty(firstWaypoint) && firstWaypoint != HomeWaypoint)
                return HomeLook.Cancel;
            if (!ownWay)
                return onLeader ? HomeLook.Keep : HomeLook.TurnAgain;
            if (!string.IsNullOrEmpty(firstWaypoint))
                return HomeLook.Keep;
            if (nmFromWaypoint > ReachedNm)
                return HomeLook.Cancel;
            return nmFromField > ReachedNm && !onLeader ? HomeLook.TurnAgain : HomeLook.Keep;
        }

        // (B1a) What LookHome reads of a route (its waypoints' names in order, ObjectBase.GetAllWaypointsNames): a
        // waypoint other than the one home, ahead of it or after it (one added after it is a new waypoint too), else the one
        // home, else none (""). A waypoint with no name reads "unnamed".
        public static string RouteWaypoint(IEnumerable<string> names)
        {
            List<string> route = (names ?? Enumerable.Empty<string>()).Select(n => string.IsNullOrEmpty(n) ? "unnamed" : n).ToList();
            return route.FirstOrDefault(n => n != HomeWaypoint) ?? route.FirstOrDefault() ?? "";
        }

        // (0.25, battle fixes item 2: an aircraft despawns only when its origin base is not on the map; aircraft from a
        // carrier never despawn; those whose base is not in the battle fly far, about 300 nm) Whether an
        // aircraft going home (`reason`: at bingo, sent home) is out of the battle now, and how. One whose home is on the battle's map
        // (`homeHere`: a field of the battle, or its own carrier there, Game/Battle/BattleSession's deck home) never is: it lands there
        // by the game's own, aboard as the battle ends (FlightExit.LandedOn). One whose home is beyond flies its way home (the "Home"
        // waypoint, WayHomeNm on at most, the field itself when nearer), seen on the map, and is taken out only once it has reached it
        // (`reachedWayHome`, ReachedWayHome), or failing that once farther than FarNm from every unit of either side (`everyone`: not
        // those going home, which fly off together), or with its fuel all but gone (`runningDry`, RunningDry: so that the game doesn't
        // destroy it as dry and it reads as lost; after the battle its flight goes home on what it has, Battles.Apply). A weapon coming
        // at it holds it (`targeted`). At bingo FlightLeft.Clear, sent home GoneHome; else Stayed. (Before: at bingo out once clear of
        // the fight, MayLeave, sent home once 110 nm from every enemy, GoneHome: both often within seconds.) Both sides.
        public const double WayHomeNm = 300, FarNm = 300;

        public static FlightLeft Leaves(string reason, bool homeHere, bool targeted, bool reachedWayHome, GeoPoint at, IEnumerable<GeoPoint> everyone,
                                        bool runningDry = false)
        {
            if (reason == null || homeHere || targeted)
                return FlightLeft.Stayed;
            if (!reachedWayHome && !Far(at, everyone) && !runningDry)
                return FlightLeft.Stayed;
            return reason == BingoReason ? FlightLeft.Clear : FlightLeft.GoneHome;
        }

        // (Game 0.9) The battle's map has an edge now (the game's play area: its Lambert map, fitted round what the mission places, a
        // quarter again and 100 nm at least beyond the farthest of it). A unit beyond it is put back on it at every frame, so a flight whose
        // way home lies outside never reaches it: it slides along the edge until its fuel is all but gone, and comes home with none. The
        // edge on its way home counts as its way home: EdgeProbe is the point EdgeNm on towards it, which the Game layer asks the game
        // about (BattleSession.AtMapEdge: outside the play area, the flight is at the edge).
        public const double EdgeNm = 5;

        public static GeoPoint EdgeProbe(GeoPoint at, GeoPoint wayHome) => GeoPoint.Offset(at, GeoPoint.BearingDeg(at, wayHome), EdgeNm);

        // At its way home: within ReachedNm of the waypoint it was sent to (`wayHome`; none, not there).
        public static bool ReachedWayHome(GeoPoint at, GeoPoint? wayHome) => wayHome is GeoPoint to && GeoPoint.DistanceNm(at, to) <= ReachedNm;

        // Farther than FarNm from every unit in `everyone`. None at all isn't far: with nothing else in the battle
        // (or only aircraft going home) it flies on to its way home, seen leaving, rather than vanish at once.
        public static bool Far(GeoPoint at, IEnumerable<GeoPoint> everyone)
        {
            List<GeoPoint> units = (everyone ?? Enumerable.Empty<GeoPoint>()).ToList();
            return units.Count > 0 && units.All(u => GeoPoint.DistanceNm(at, u) > FarNm);
        }

        // (5 nm was skipped between two looks at high time compression, the game destroying it dry first) Its fuel
        // all but gone: what it has left (`fuelNm`, at the campaign's cruise burn) flies no farther, at the game's burn for what it
        // carries (`burnFactor`, BurnFactor), than DryNm.
        public static bool RunningDry(double fuelNm, double burnFactor, double dryNm) => fuelNm / Math.Max(1, burnFactor) <= dryNm;

        // How little fuel is "all but gone": MarginNm and twice the way it flies between two looks (`lookSeconds` of real time, at
        // `knots` and the game's `timeCompression`), so that the next look still comes before the game finds it dry.
        public static double DryNm(double knots, double lookSeconds, double timeCompression) =>
            MarginNm + 2 * Math.Max(0, knots) * Math.Max(0, lookSeconds) * Math.Max(1, timeCompression) / 3600;

        // (0.25, battle fixes item 2: the Exit's verdict and its settling still counted them, so a strike going home
        // 30 nm off made "no enemy" a leave that fought it) The units out of the battle as it is left or settled (Readback.OutOfBattle):
        // those taken out of it (`removed`: gone home, a land unit with no land under it) and the aircraft going home (`goingHome`),
        // either side's: neither in the fight nor lost. (Their records, FlightExit, are the campaign's as before.)
        public static HashSet<string> OutOfBattle(IEnumerable<string> removed, IEnumerable<string> goingHome) =>
            new HashSet<string>((removed ?? Enumerable.Empty<string>()).Concat(goingHome ?? Enumerable.Empty<string>()));

        // (0.25, battle fixes item 2; the 0.23 rule kept: enemy strikers that go home stop holding the player's exit)
        // What holds the battle open (the no-enemy prompt, BattleExit.EnemyGone and AircraftAbout): the units in play (`alive`, by tag)
        // but the aircraft going home (`goingHome`), either side's, which stay on the map until they reach their way home (Leaves).
        public static Dictionary<string, GeoPoint> NotGoingHome(IReadOnlyDictionary<string, GeoPoint> alive, ICollection<string> goingHome) =>
            (alive ?? new Dictionary<string, GeoPoint>()).Where(u => goingHome == null || !goingHome.Contains(u.Key)).ToDictionary(u => u.Key, u => u.Value);

        // What the player is told as aircraft of a flight of theirs leave the battle for home (once as some leave, once as its last
        // does): "Ripper 1 has left the battle for home (ordered home): not lost." when all of it left and none was shot down
        // (`whole`), else "1 of Ripper 1 has left the battle for home (bingo fuel): it isn't lost."
        public static string LeftText(string flight, int gone, bool whole, string reason) =>
            whole ? $"{flight} has left the battle for home ({reason}): not lost."
                : $"{gone} of {flight} {(gone == 1 ? "has" : "have")} left the battle for home ({reason}): {(gone == 1 ? "it isn't" : "they aren't")} lost.";

        // (0.23, B1b; F1 D: the game destroys an aircraft with no home on its map when its fuel runs out, Aircraft.OnFixedUpdate, and
        // that read as shot down) A campaign aircraft found destroyed with no fuel left (`share` of its full load, as FuelShareOf
        // reads it): out of fuel, ditched (FlightExit.FuelOut; the loss reason on the battle report, FuelOutText). (("Ditched" had been told for a
        // plane shot down by AA) `hit`: the game's own mark of a kill, ObjectBase._externalDestructionNotified. One with a home on the map isn't
        // destroyed dry by the game and flies on with empty tanks: shot down then, it was shot down.)
        public static bool RanDry(double share, bool hit) => share <= 0 && !hit;

        public const string FuelOutText = "out of fuel, ditched";

        // A campaign aircraft's flight in the battle (R2): a flight by its id; an airfield's sortie (no flight)
        // by its squadron, type and loadout, as its sortie was made.
        public static string FlightKey(BattleUnit unit) =>
            unit.Flight != null ? $"flight {unit.Flight.Id}" : $"sortie {unit.GroupId}:{unit.UnitIni}:{unit.LoadoutName}";

        // (0.23: enemy strikers that go home stop holding the player's exit) The game's strike retreat comes only
        // to aircraft with a home on its map (AirStrike's, from a deck), so the AI's campaign strikes, homeless in a battle, stayed
        // over it after their attack and kept the player there. The mod's own rule, the AI's side only: a raid's flight whose
        // aircraft have released every strike weapon they came in with (StrikeDone) goes home as the game's own sends one
        // (MissionOverReason), and the raid's escorts with it once none of its strikers is still on its strike (EscortsGo); each
        // leaves the battle at its way home ((0.25) Leaves; holding no battle open on the way, NotGoingHome). The AI's aircraft of a battle on a raid, by tag: its strikers, a
        // flight on the AI's Strike or StrikeBase, or one sent at our ships (the game's AntiShip mission: its fields' sorties) or in
        // an anti-ship loadout; the fighters escorting a strike (Escort: at the ships a strike is after, or over the base it
        // strikes, its Point). A raid: the ships struck, the base, else the striker's own flight (FlightKey). The player's never.
        public static Dictionary<string, RaidMember> Raids(CampaignState state, BattlePlan plan)
        {
            var raids = new Dictionary<string, RaidMember>();
            // ((1.0.1 package 7: friendly F-5Es strafed ships with guns after their Bullpups were gone; fighters go home once their
            // anti-ship weapons are spent, no strafing ships with guns) And the allied commanders' aircraft in a Career battle (BattleUnit.Allied: his
            // side, not his command), by their commanders' tasks (CommandTree.Memory): a strike of theirs goes home once its strike weapons are gone, as
            // the enemy's does; guns never count as a strike weapon (StrikeWeapon). The player's own aircraft stay his.)
            foreach (BattleUnit unit in plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && (u.SideId != plan.Engagement.PlayerSideId || u.Allied)))
            {
                AI.SideAiState ai = state.AiSides.TryGetValue(unit.SideId, out AI.SideAiState memory) ? memory : unit.Allied ? state.Command?.Memory as AI.SideAiState : null;
                AI.AirMissionTask task = unit.Flight != null ? ai?.TaskOf(unit.Flight.Id) as AI.AirMissionTask : null;
                string raid = null;
                bool striker = true;
                if (task?.Mission == AI.AirMission.Strike)
                    raid = $"ships {task.TargetId}";
                else if (task?.Mission == AI.AirMission.StrikeBase)
                    raid = $"base {task.BaseId}";
                else if (task?.Mission == AI.AirMission.Escort)
                {
                    striker = false;
                    // (0.23: a stand-off strike's escort sweeps to its launch point, its BaseId the strike's.)
                    string strikes = task.TargetId != 0 ? null
                        : ai.Tasks.OfType<AI.AirMissionTask>().FirstOrDefault(t => t.Mission == AI.AirMission.StrikeBase
                            && (task.BaseId != null ? t.BaseId == task.BaseId : GeoPoint.DistanceNm(t.Point, task.Point) <= EscortOverNm))?.BaseId;
                    raid = task.TargetId != 0 ? $"ships {task.TargetId}" : strikes != null ? $"base {strikes}" : FlightKey(unit);
                }
                else if (unit.MissionType == "AntiShip" || AI.AirRoles.Of(unit.LoadoutName) == AI.AirRole.AntiShip)
                    raid = FlightKey(unit);
                if (raid != null)
                    raids[unit.Tag] = new RaidMember { Raid = raid, Striker = striker };
            }
            return raids;
        }

        // (The units of the group a raid's striker was sent at, by tag: a strike's target task force
        // (RaidMember.Raid "ships {id}"), else a field sortie's (BattleUnit.RaidTargetId), as Battles.MarkTracks finds them. None: empty.
        public static HashSet<string> RaidTargets(BattlePlan plan, BattleUnit striker, RaidMember member)
        {
            const string ships = "ships ";
            int id = member?.Raid != null && member.Raid.StartsWith(ships, StringComparison.Ordinal) && int.TryParse(member.Raid.Substring(ships.Length), out int target) ? target
                : striker.FieldSortie ? striker.RaidTargetId : 0;
            if (id == 0)
                return new HashSet<string>();
            return new HashSet<string>(plan.Units.Where(u => u.SideId != striker.SideId && (((Mover)u.TaskForce ?? u.Flight)?.Id ?? u.GroupId) == id).Select(u => u.Tag));
        }

        // How near a base strike's point an escort's is for it to be that strike's (both the base's position).
        public const double EscortOverNm = 1;

        // A strike weapon: one made for ships or targets ashore (AirRoles.Armed's strike: an anti-radar missile, a bomb, a rocket),
        // not a gun, nor an air-to-air missile with a mode against ships, a sonobuoy or a countermeasure.
        public static bool StrikeWeapon(WeaponSpec weapon) =>
            weapon != null && (weapon.Asuw || weapon.Land) && weapon.Primary != "AAW"
            && weapon.Category != AmmoCategory.Gun && weapon.Category != AmmoCategory.Sonobuoy && weapon.Category != AmmoCategory.Countermeasure;

        // Whether rounds aboard (by ammunition, as the battle counts an aircraft's) hold a strike weapon.
        public static bool CarriesStrike(IUnitCatalog catalog, IReadOnlyDictionary<string, int> rounds) =>
            rounds != null && rounds.Any(r => r.Value > 0 && StrikeWeapon(catalog.Weapon(r.Key)));

        // A raid's flight has done its strike: its aircraft still on it (in flight in the battle, not going home), what each came in
        // with and has aboard now (null: not read yet), none with a strike weapon left, one at least having come in with one (a
        // flight that brought none, or isn't read, isn't sent).
        public static bool StrikeDone(IUnitCatalog catalog, IEnumerable<(IReadOnlyDictionary<string, int> CameWith, IReadOnlyDictionary<string, int> Aboard)> aircraft)
        {
            var read = (aircraft ?? Enumerable.Empty<(IReadOnlyDictionary<string, int>, IReadOnlyDictionary<string, int>)>()).ToList();
            return read.Count > 0 && read.All(a => a.CameWith != null && a.Aboard != null && !CarriesStrike(catalog, a.Aboard))
                   && read.Any(a => CarriesStrike(catalog, a.CameWith));
        }

        // A raid's escorts go home once none of its strikers in the battle's plan (`strikers`) is still on its strike (`striking`:
        // not in the battle yet, or in flight in it and not going home): each gone home, turned for home or shot down. A raid with
        // no striker in the battle (its fighters swept ahead) keeps them.
        public static bool EscortsGo(int strikers, int striking) => strikers > 0 && striking == 0;
    }

    // (0.23) One of the AI's aircraft on a raid in a battle (BattleFuel.Raids): which raid, and whether it strikes or escorts.
    internal sealed class RaidMember
    {
        public string Raid;
        public bool Striker;
    }

    // (0.23, the audit's B1b) How a campaign aircraft left a played battle before its end (FlightExit.Left).
    internal enum FlightLeft
    {
        // In it at its end, turned for home or not (or lost in it).
        Stayed,
        // At bingo, at its way home ((0.25) BattleFuel.Leaves; before, clear of the fight).
        Clear,
        // Sent home (B1a: ordered, or the game's own), at its way home ((0.25) BattleFuel.Leaves; before, 110 nm from every enemy).
        GoneHome,
        // Landed at a field in the battle (its field nearer).
        Landed,
    }

    // (0.23, the audit's B1b) One record per campaign aircraft of a played battle, by tag
    // (BattleExit.Readback.Flights), through BattleExit.Leave into Battles.Apply: in place of 0.22's fuel shares and set of tags
    // gone home at bingo. B1a (the RTB hooks) and B1c (the report's after-battle lines) add to it, not to Leave's or Apply's
    // parameters.
    internal sealed class FlightExit
    {
        // Why it was going home (BattleFuel.BingoReason; B1a: "ordered home", "mission over: going home"), turned for home in the
        // battle or gone; null when it wasn't. Its flight goes home after the battle with it (Battles.Apply).
        public string Reason;
        // The share of its full load it had left as it left the battle, or as the battle ended; null when not read (shot down,
        // aboard a deck).
        public double? FuelShare;
        // Where it was then, in the campaign's longitudes (GeoBounds.Continuous); null when not read.
        public GeoPoint? LastPosition;
        // How it left the battle before its end, if it did.
        public FlightLeft Left;
        // Destroyed with no fuel left (BattleFuel.RanDry).
        public bool FuelOut;
        // (0.23, airbases in battles) The field or ship of its side it is aboard as the battle ends (its tag), landed there;
        // null when none. Landed at that base in the campaign, a ship's refuelled aboard, no fuel charged; lost with it if it was
        // destroyed (Battles.Apply).
        public string LandedOn = null;
        // (0.23: an aircraft relaunched in another loadout read as having fired its whole first one) Launched again from
        // a deck in the battle: the loadout it flew last (null when it wasn't launched again) and what it carries of that loadout's
        // weapons, by ammunition (in flight as the battle ended or as it left, else as it landed last). Its flight carries that on,
        // in place of its share of the flight's loadout less what it fired; a flight all of whose aircraft flying on flew one such
        // loadout takes it, their fuel as read (Battles.ApplyLosses).
        public string Loadout = null;
        public Dictionary<string, int> Carries = null;
    }
}
