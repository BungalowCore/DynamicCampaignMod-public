using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Why an AI group breaks away from a battle (BattleOrders.Why).
    internal enum BreakAway
    {
        // Under Avoid contact (TaskForce.Rules).
        AvoidContact,
        // A lone ship sailing somewhere: to join a group (RegroupTask), to port (ReturnTask), or along a course of no task.
        LoneShipInTransit,
        // A convoy: its merchants sail out of the battle with the convoy and scatter their own way (Battles.Scatter); (0.24.3) the
        // scatter off (Battles.ConvoysScatter), they withdraw as one formation. (0.24.1, B2) Its escort doesn't run: it keeps its
        // station in the formation, (0.24.3) an ASW station (MissionWriter: StationRole=ASW), and fights (BattleOrders.IsEscort, Runs).
        Convoy,
        // On its way home: back to base (ReturnTask), a station, chase or landing given up for port (Homeward), a patrol
        // going in to resupply, or a course into port of no task.
        HeadingHome,
        // A scouting sweep (LaneTask Scout): it is there to see, not to fight.
        Scout,
    }

    // (0.23, the audit's battle orders) What an AI group does in a battle, from
    // its campaign task (BattleOrders.Intent): attack groups go for us, station and patrol groups hold, blockade and hunt groups
    // hold until their side detects us and then charge (BattleOrders.Charges), landings hold off their beach; the others sail on
    // or leave. Its way there is on deep water (BattleOrders.Plot).
    internal enum BattleIntent
    {
        // Sent after one of our groups (an InterceptTask): to where that group starts, then searching a box round it, at Ahead Full,
        // its radars on.
        Attack,
        // On station, on patrol, on a box (a lane, a blockade, a hunt, the approaches to a port, a coastal patrol), or with no task
        // and no course: on a racetrack where it starts, across our bearing.
        Hold,
        // Escorting one of its convoys (an EscortTask): to where the convoy starts, then on a racetrack there.
        Escort,
        // Sailing somewhere other than home (a course of no task, called in to a port, to join a group): on along its course, then
        // out of the battle.
        Transit,
        // Breaking away (BattleOrders.Why: under Avoid contact, a convoy, a scout, heading home, a lone ship in transit): out of
        // the battle, away from us.
        Withdraw,
        // A landing (an InvasionTask): to its hold off the beach, a racetrack 5-10 nm off it.
        Land,
    }

    // (0.23: ships must not run aground in the first place) What a trigger of the mission re-routes from where its
    // unit is as it fires (BattleOrders.RerouteOf; Game/Battle/MissionWriter.RerouteOf, by its name): nothing (a group's withdrawal
    // keeps the way it has sailed from the start, a hold its loop), a merchant's scatter, a ship's withdrawal on a way of its own
    // (BattleUnit.Run), a charge; (0.25, audit F07) a group's withdrawal plotted with none of ours known to its side (BattleUnit.Blind),
    // re-aimed away from what its side holds once it fires.
    internal enum TriggerReroute
    {
        None,
        Scatter,
        OwnWay,
        Charge,
        Withdraw,
    }

    // What the AI's units are told in a battle beyond where they go (0.20, after game 0.8.3: only for the AI; retreat
    // only applies to the AI, the player controls his ships), set on the plan once its units are placed (Battles.Plan) and
    // written into the mission by Game/Battle/MissionWriter. The AI's groups that have no business fighting (Why; 0.20.1:
    // lone ships in transit, convoys, groups heading home, scouts, and any under Avoid contact) break away:
    // - their radars and weapons stay the battle AI's to use as it sees fit (forced EMCON doesn't prevent the AI from
    //   going active if it needs to): no doctrine is changed (the game's AutoAttackSurface off would leave a
    //   runner unable to fire back at a ship or a submarine attacking it);
    // - (0.23: ships must not run aground in the first place) they sail out of the battle on deep water from
    //   the start (Plot: Withdraw), and run on that way at flank speed (Retreats) for their group's own anchor at its end (Give),
    //   but only once the AI knows we are there or that it is under attack (the AI decides to retreat only when it
    //   knows it is under attack or knows the enemy is there): the mission's trigger waits for that
    //   (MissionWriter.WriteRetreats; UnderAttackPercent).
    // The player's groups are left to the player; a convoy's merchants run their own way (Battles.Scatter, FleeWay; (0.24.3) the
    // scatter off, together on their leader's way out), (0.24.1, B2) its escort stays in the formation and fights; groups on a
    // mission against us (a chase, a strike's target, a blockade, a landing) stay and fight. (0.23) And where each AI group goes,
    // from its campaign task (Intent, Plot); a way a trigger hands a unit (a scatter, a ship's own way out, a charge) worked out
    // again from where it is as the trigger fires (RerouteOf).
    internal static class BattleOrders
    {
        // "Under attack" once one of them is down to UnderAttackPercent of its integrity in the game (its compartments'). (0.25,
        // audit F35) Of what it came in with: a hull the campaign brings in damaged (CarriedDamage.Hull) starts below 95 %, and would
        // run from the start (UnderAttackAt, rounded down to a whole percent as the mission writes it).
        public const double UnderAttackPercent = 95;

        // (It assumes the hull damage was applied in the battle, BattleSession.ApplyHullDamage. Were it not, a ship whose
        // compartments the game didn't have or whose damage failed to apply, it starts whole and is under attack only further down,
        // at this lower threshold; the trigger's other conditions, a ship of ours detected or a weapon on its way, still fire first.)
        public static double UnderAttackAt(BattleUnit unit)
        {
            double integrity = CarriedDamage.Hull(unit?.Hull?.Damage ?? 0, unit?.Kind == BattleUnitKind.Submarine)?.Integrity ?? 1;
            return Math.Floor(UnderAttackPercent * integrity);
        }

        // Why an AI group breaks away from a battle, from its rules and its AI task; null: it stays and fights.
        public static BreakAway? Why(TaskForce taskForce, AiTask task)
        {
            if (taskForce == null)
                return null;
            if (taskForce.Rules == Rules.AvoidContact)
                return BreakAway.AvoidContact;
            if (taskForce.Convoy != null)
                return BreakAway.Convoy;
            // ((Rework P6, D5: "it fires only in its own defence") A fleet demonstration is there to be seen, as a scout is: it breaks away, its
            // weapons the battle AI's to fire back with.)
            if (task is LaneTask { Kind: LaneTask.Scout or LaneTask.Demonstration })
                return BreakAway.Scout;
            // ((1.0.1, game master takeover, package 3, row 24) Not an idle group the game master sent home (ReturnTask.Idle): it fights as the station's
            // group it would have been before.)
            bool homeward = task is ReturnTask { PortId: null, Idle: false } || task is StationTask { Homeward: true } || task is InterceptTask { Homeward: true }
                            || task is InvasionTask { Homeward: true } || task is PatrolTask { Resupplying: true }
                            || task == null && taskForce.DestinationPortId != null && taskForce.Route.Count > 0;
            if (homeward)
                return BreakAway.HeadingHome;
            if (taskForce.Ships.Count == 1 && (task is RegroupTask || task is ReturnTask || task == null && taskForce.Route.Count > 0))
                return BreakAway.LoneShipInTransit;
            return null;
        }

        // (0.23) What an AI group does in the battle, from its rules and its AI task: one that breaks away (Why) withdraws; a chase
        // attacks, a landing lands, a convoy's escort escorts; one called in to a port, joining a group or on a course of no task
        // is in transit; any other (on station, on patrol, on a box, or no task and no course) holds.
        public static BattleIntent Intent(TaskForce taskForce, AiTask task)
        {
            if (Why(taskForce, task) != null)
                return BattleIntent.Withdraw;
            switch (task)
            {
                case InterceptTask _:
                    return BattleIntent.Attack;
                case InvasionTask _:
                    return BattleIntent.Land;
                case EscortTask _:
                // ((Rework B2) A capital group covering a landing escorts it, as a convoy's escort its convoy: AiTask's CoverLandingTask.Guarded.)
                case CoverLandingTask _:
                    return BattleIntent.Escort;
                case ReturnTask _:
                case RegroupTask _:
                    return BattleIntent.Transit;
                case null:
                    return taskForce?.Route.Count > 0 ? BattleIntent.Transit : BattleIntent.Hold;
                default:
                    return BattleIntent.Hold;
            }
        }

        // (Allied battle AI, package 2) A group's campaign order as the AI task its battle orders read
        // (Why, Intent, Charges, where it is sent: Plot; its picture: BattleAI/BattlePictures.Of). An AI side's group: its side's own
        // task for it, as ever. A group of the player's side keeps its orders elsewhere: what its commander is having it do now (the
        // command tree's memory, CommandTree.Memory: a chase, a trip to port, a move; AI/PlayerCommand) and, with none of those, the
        // mission it sails (TaskForce.Mission: the player's order, its sector's or fleet's job for it, a held or handed operation's;
        // AI/RegionCommand, Sim/AdmiraltyHeld). Each is read as the AI task of the same kind, so that the one function (Intent) gives
        // both sides' groups their battle orders:
        // - chasing an enemy group (CommandChaseTask): an InterceptTask at it (it attacks);
        // - returning to port for fuel, weapons or repairs, or to embark again (a ReturnTask to no port): that task (it withdraws,
        //   heading home); called back into the port it was handed over in (a ReturnTask to that port): that task (in transit);
        // - opening the range, keeping out of sight, back to its area (CommandMoveTask), sailing out of port (CommandSortieTask): none:
        //   in transit along the course that move gave it, else it holds;
        // - Patrol: a PatrolTask (it holds); Hunt: a hunt's LaneTask, Guard base: a port's approaches' LaneTask (it holds, and goes
        //   for what its side finds near);
        // - Escort (a convoy): an EscortTask on it; Cover landing and Follow (the group it sails with: a helper its commander sent to
        //   another group, the player's among them, AI/HelperCommand): a CoverLandingTask on it (it escorts it, as the AI's capital
        //   group its landing);
        // - Invade, Land on a beach: an InvasionTask on that port or beach (it lands);
        // - Cover lane: a CoverLaneTask (it holds);
        // - Return to port: a ReturnTask to no port (it withdraws, heading home);
        // - Rendezvous, Join, Replenish: a RegroupTask (in transit; a lone ship breaks away);
        // - no order at all: none (in transit along its course, heading home when that leads into port, else it holds).
        // Its rules of engagement (Avoid contact) and its being a convoy are the group's own, read by Why as any group's. A stand-in is
        // made for the reading and kept nowhere: nothing of the campaign is changed.
        public static AiTask TaskOf(CampaignState state, TaskForce taskForce)
        {
            if (state == null || taskForce == null)
                return null;
            if (!state.IsPlayerSide(taskForce.SideId))
                return state.AiSides.TryGetValue(taskForce.SideId, out SideAiState ai) ? ai.TaskOf(taskForce.Id) : null;
            int id = taskForce.Id;
            switch (state.Command?.Memory?.TaskOf(id))
            {
                case CommandChaseTask chase:
                    return new InterceptTask { MoverId = id, TargetId = chase.TargetId };
                case ReturnTask home:
                    return home;
                case CommandMoveTask _:
                case CommandSortieTask _:
                    return null;
            }
            GroupMission mission = taskForce.Mission;
            switch (mission?.Kind)
            {
                case MissionKind.Patrol:
                    return new PatrolTask { MoverId = id };
                case MissionKind.Hunt:
                    return new LaneTask { MoverId = id, Kind = LaneTask.Hunt };
                case MissionKind.GuardBase:
                    return new LaneTask { MoverId = id, Kind = LaneTask.Approach };
                case MissionKind.Escort:
                    return new EscortTask { MoverId = id, ConvoyId = mission.TargetId };
                case MissionKind.CoverLanding:
                case MissionKind.Follow:
                    return new CoverLandingTask { MoverId = id, LandingId = mission.TargetId };
                case MissionKind.Invade:
                    return new InvasionTask { MoverId = id, BaseId = mission.BaseId };
                case MissionKind.LandBeach:
                    return new InvasionTask { MoverId = id, CellId = mission.CellId, Beach = mission.Point };
                case MissionKind.CoverLane:
                    return new CoverLaneTask { MoverId = id, SegmentId = mission.SegmentId };
                case MissionKind.ReturnToPort:
                    return new ReturnTask { MoverId = id };
                case MissionKind.Rendezvous:
                case MissionKind.Join:
                case MissionKind.Replenish:
                    return new RegroupTask { MoverId = id, GroupId = mission.TargetId };
                default:
                    return null;
            }
        }

        // (Allied battle AI, package 2) The game's mission for an aircraft's battle AI (BattleUnit.MissionType) by its campaign air
        // mission, the one mapping for the enemy's flights (Battles.MissionOf) and the allies' (AlliedMissionType): a strike on ships
        // AntiShip, fighters (a patrol, an interception, an escort, a cover) AntiAir, a strike on a base AntiGround; none for any other
        // (a search, a spotter, a ferry, a strike on a rail node).
        public static string MissionTypeOf(AirMission mission) =>
            mission switch
            {
                AirMission.Strike => "AntiShip",
                AirMission.Cap or AirMission.Intercept or AirMission.Escort or AirMission.Cover => "AntiAir",
                AirMission.StrikeBase => "AntiGround",
                _ => null,
            };

        // (Allied battle AI, package 2) An allied aircraft's mission type, from its campaign mission as the enemy's flights get theirs
        // from their side's AI task (Battles.MissionOf): its commander's air mission for its flight (the command tree's memory:
        // AI/BaseCommand's patrols, interceptions, strikes, escorts), by MissionTypeOf; else its flight's own mission (the MISSION
        // panel's: a combat air patrol or a cover AntiAir, a strike on a base AntiGround, none for a search, a tanker, a strike on a
        // rail node or a land site, a front's support); else, a flight with none or a field's sortie, by its loadout as the enemy's
        // field sorties (Battles.Plan): fighters AntiAir, an anti-ship loadout AntiShip, none for any other (the enemy's fields send
        // only those two). A flight on its way home has none.
        public static string AlliedMissionType(CampaignState state, BattleUnit aircraft)
        {
            Flight flight = aircraft.Flight;
            if (flight != null)
            {
                if (flight.Returning)
                    return null;
                if (state?.Command?.Memory?.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.MoverId == flight.Id) is AirMissionTask task)
                    return MissionTypeOf(task.Mission);
                switch (flight.Mission?.Kind)
                {
                    case null:
                        break;
                    case MissionKind.Cap:
                    case MissionKind.Cover:
                        return "AntiAir";
                    case MissionKind.StrikeBase:
                        return "AntiGround";
                    default:
                        return null;
                }
            }
            return AirRoles.Of(aircraft.LoadoutName) switch
            {
                AirRole.AirSuperiority => "AntiAir",
                AirRole.AntiShip => "AntiShip",
                _ => null,
            };
        }

        // (0.26, auto-resolve step 5: the AI uses EMCON by its doctrine, silent when hunting or ambushing, submarines
        // always quiet, radiating when escorting or defending) Whether an AI unit starts the
        // auto-resolve silent (BattleUnit.Silent; WeaponExchange's detection step): silent a submarine always, a group sent after one of
        // ours (Attack: an intercept), holding on a blockade, a submarine blockade, a hunt or a port's approaches (an ambush), leaving
        // (Withdraw) or in transit; radiating an escort (a convoy's escort too: its Intent is Escort), a landing, and a group holding on
        // station, on patrol, a coastal patrol, a scout's or a sortie's box, or with no task (defending). Played battles keep their own
        // radars (Radars, the battle AI's Doctrine): this is the auto-resolve's only.
        public static bool Silent(BattleIntent intent, AiTask task, bool submarine) =>
            submarine || intent switch
            {
                BattleIntent.Attack or BattleIntent.Withdraw or BattleIntent.Transit => true,
                BattleIntent.Hold => task is LaneTask { Kind: LaneTask.Blockade or LaneTask.SubBlockade or LaneTask.Hunt or LaneTask.Approach },
                _ => false,
            };

        // (0.23: blockade and hunt groups charge what they detect; surface approach boxes charge like blockades;
        // coastal patrols and all submarine boxes hold and fight what comes by) A holding group that charges once its side
        // detects us: on a blockade, a hunt or the approaches to one of its ports, and not a group of submarines.
        public static bool Charges(TaskForce taskForce, AiTask task, bool submarines) =>
            !submarines && task is LaneTask { Kind: LaneTask.Blockade or LaneTask.Hunt or LaneTask.Approach } && Intent(taskForce, task) == BattleIntent.Hold;

        // (0.23: blockade and hunt groups charge what they detect) It charges once its side has classified one of our ships or
        // submarines (its side's shared picture: the game's UnitClassified) with one of them within ChargeReachNm of where it holds
        // (HoldsAt; GoneNm, what is in the fight with it at all), at ChargeTelegraph to where our nearest ship or submarine starts
        // (ChargeAt, ChargeOf; the mission's trigger: Game/Battle/MissionWriter.WriteCharges), re-aimed as the trigger fires at
        // where its side has the nearest one it knows of (RerouteOf, ChargeTarget).
        public const double ChargeReachNm = BattleExit.GoneNm;
        public const int ChargeTelegraph = AheadFull;

        // Where a unit with battle orders holds: its way's end, else where it starts.
        public static GeoPoint HoldsAt(BattleUnit unit) => unit.Path?.Count > 0 ? unit.Path[unit.Path.Count - 1] : unit.Position;

        // What a charge from `from` goes for: where our ship or submarine nearest it starts (not our aircraft, which ships can't
        // catch, nor our defences ashore or our fields); null: none in the battle.
        public static GeoPoint? ChargeAt(BattlePlan plan, GeoPoint from) => ChargeAt(plan, from, u => u.SideId == plan.Engagement.PlayerSideId);

        // ((Allied battle AI, package 2) `other`: the units it charges at, the other campaign side's: the player's side's for the enemy's
        // groups, the enemy's for an allied group.)
        public static GeoPoint? ChargeAt(BattlePlan plan, GeoPoint from, Func<BattleUnit, bool> other) =>
            plan.Units.Where(u => other(u) && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                .Select(u => (GeoPoint?)u.Position).OrderBy(p => GeoPoint.DistanceNm(p.Value, from)).FirstOrDefault();

        // (Ships must not run aground in the first place) A charge's way on open water (SeaWays, as an attack's)
        // from where `unit` holds (HoldsAt) to `target`: its points after there, and first that point itself when the leg to the next
        // from a point of its loop (wherever on its hold the charge finds it) wouldn't be on open water. Null: no deep way there.
        public static List<GeoPoint> ChargeOf(NavGrid nav, BattleUnit unit, GeoPoint target)
        {
            GeoPoint from = HoldsAt(unit);
            List<GeoPoint> charge = ChargeFrom(nav, from, target);
            if (charge == null)
                return null;
            if ((unit.Loop ?? new List<GeoPoint>()).Any(p => !nav.DeepLine(p, charge[0], NavGrid.OpenWaterDepthM)))
                charge.Insert(0, from);
            return charge;
        }

        // A charge's way on open water from `from` to `target` (SeaWays, as an attack's: Toward, up to WaySlack times the straight
        // line, ExitMostNm at most), the points after `from`; null: no deep way there.
        public static List<GeoPoint> ChargeFrom(NavGrid nav, GeoPoint from, GeoPoint target)
        {
            List<GeoPoint> way = Toward(nav, from, target, NavGrid.OpenWaterDepthM, out bool held);
            return held || way.Count < 2 ? null : way.Skip(1).ToList();
        }

        // The game's telegraph: all stop, ahead slow, half, standard, full.
        public const int AllStop = 0, AheadSlow = 1, AheadHalf = 2, AheadStandard = 3, AheadFull = 4;

        // (0.23, the audit's battle orders) A ship's speed by its group's intent: Ahead Full to
        // attack, else Ahead Standard; a submarine Ahead Slow holding and Ahead Half on its way (quiet).
        public static int TelegraphOf(BattleIntent intent, bool submarine) =>
            submarine ? (intent == BattleIntent.Hold ? AheadSlow : AheadHalf) : intent == BattleIntent.Attack ? AheadFull : AheadStandard;

        // (0.25, battle fixes item 1: the player's submarines start at Ahead Slow, at periscope depth) The speed the player's
        // units start a battle at (they have no battle orders: Plot is the AI's): a submarine Ahead Slow (5 kn for a Los Angeles or a
        // Sturgeon, 3 for a Kilo), quiet, where Ahead Standard (15 kn; the game spawns it at 3/5 of its flank, 19 kn) had it cavitating
        // at periscope depth and heard by the convoy it stalked from the first second; any other unit Ahead Standard, as before.
        public static int PlayerTelegraphOf(BattleUnitKind kind) => kind == BattleUnitKind.Submarine ? AheadSlow : AheadStandard;

        // (0.23) Its speed on its loop: as on its way, but a submarine holding there (any but an attacking one's search box) at
        // Ahead Slow; held on one point (no racetrack fits) where it starts, stopped there (one that sails to it loiters there at the
        // game's own speed: Game/Battle/MissionWriter.Way).
        public static int LoopTelegraphOf(BattleIntent intent, bool submarine, int points) =>
            points == 1 ? AllStop : submarine && intent != BattleIntent.Attack ? AheadSlow : TelegraphOf(intent, submarine);

        // A group that sails a way before its loop takes the loop up once its leader is within OnLoopNm of the way's end (the
        // mission's trigger: Game/Battle/MissionWriter), nearer where the leg from there to the loop would not be on open water
        // (LoopWithinNm: every LoopStepNm of its way checked), MinLoopNm at least.
        public const double OnLoopNm = 3, MinLoopNm = 1, LoopStepNm = 0.25;

        // A holding group's racetrack: HoldHalfNm either side of where it holds.
        public const double HoldHalfNm = 6;
        // A group in transit sails on along its campaign course for TransitCourseNm before it leaves.
        public const double TransitCourseNm = 60;
        // A group leaving the battle goes ClearNm beyond where it counts as gone (BattleExit.EnemyGone: GoneNm from all of ours, and
        // DrawnOffMarginNm farther than it started; its escorts a few miles off it either way).
        public const double ClearNm = 10;
        // Where it leaves is looked for along a bearing ExitStepNm at a time, out to ExitMostNm; a way there, or to where it is sent,
        // may be up to WaySlack times as long as the straight line (SeaWays; DefaultMaxNm at least).
        public const double ExitStepNm = 5, ExitMostNm = 300, WaySlack = 1.5;
        // (0.23: attack groups radiate and search) An attacking group's search box: SearchBoxNm a
        // side, round where the group it was sent after starts.
        public const double SearchBoxNm = 8;
        // (0.23: landings hold 5-10 nm off; a landing sails in to its 5-10 nm hold during
        // the battle, bringing the shore batteries in) A landing's hold: LandNearNm to LandFarNm off the base it lands at, looked for
        // by sea from the base within LandSeaNm.
        public const double LandNearNm = 5, LandFarNm = 10, LandSeaNm = 30;
        private static readonly double[] ExitTurns = { 0, 20, -20, 40, -40, 60, -60, 90, -90, 120, -120, 150, -150, 180 };
        private static readonly double[] HoldHalves = { HoldHalfNm, HoldHalfNm * 2 / 3, HoldHalfNm / 3, HoldHalfNm / 6 };
        private static readonly double[] HoldTurns = { 0, 15, -15, 30, -30, 45, -45, 60, -60, 75, -75, 90 };
        private static readonly double[] BoxSides = { SearchBoxNm, SearchBoxNm * 3 / 4, SearchBoxNm / 2 };
        private static readonly double[] BoxTurns = { 0, 15, -15, 30, -30, 45 };

        // (0.23: ships must not run aground in the first place) The AI's
        // groups' orders in the battle, once every unit is placed (after Battles.Afloat: from where each starts): each ship's intent,
        // charge, telegraph and radars (BattleUnit.Intent, Charges, Telegraph, Radars; Intent, Charges, TelegraphOf; radars on for an
        // attacking group's ships), and a way on open water (SeaWays, WayOf) for its leader at NavGrid.OpenWaterDepthM and for each of
        // its submarines at NavGrid.SubmarineDepthM, from where it starts (a submarine sails alone: its own way, not its leader's).
        // Measured from our units as they start (our tankers aside, as BattleExit.EnemyGone counts them; none: the contact's point).
        // Each unit's Waypoint is the first point of its way (none when that is where it starts), and its LoopTelegraph its speed on
        // its loop (LoopTelegraphOf), its Telegraph from the start when it starts on it (its leader's for the ships following it).
        // (0.23) The mission sails it all (Game/Battle/MissionWriter: the way, then the loop round and round once within its LoopNm
        // of the way's end, LoopWithinNm). A charging group's leader its Charge (ChargeOf, at ChargeAt).
        // (0.23: ships went aground on Kuroshima, which the grid misses) Given the game's own seabed round
        // the battle (`seabed`: Seabed.DepthM), each way checked on it too (SeaWays.Refine), clear by the group's formation (ClearOf), its
        // loop and a landing's hold found clear by it (HoldOn, SearchBox, LandHold), and its ships' stations drawn in to the room the way
        // and loop leave (Stations).
        public static void Plot(BattlePlan plan, CampaignState state, NavGrid nav, Func<GeoPoint, double> seabed = null)
        {
            string player = plan.Engagement.PlayerSideId;
            Plot(plan, state, nav, seabed, u => u.SideId != player, u => u.SideId == player,
                 taskForce => state.AiSides.TryGetValue(taskForce.SideId, out SideAiState ai) ? ai.TaskOf(taskForce.Id) : null, allied: false);
        }

        // (Allied battle AI, package 2) The battle orders of the groups under other commanders on the player's side, as their mission
        // is settled (BattleSides.Settle; never before: an auto-resolved plan has none): what the enemy's groups get (Plot), by the same
        // rules, each from ITS campaign order (TaskOf) and measured from the enemy's units as they start (the units of another
        // campaign side: friend and foe go by campaign side, never from the player's, beside whom they fight): each ship's Intent,
        // Charges, Telegraph and Radars, its leader's and each submarine's way and loop, a charging group's Charge. Not its EMCON in
        // the auto-resolve (BattleUnit.Silent stays the rule's: the auto-resolve is not touched), and no withdrawal (Give: Retreats,
        // Anchor, Run are the mission's classic triggers', which an allied group has none of: Game/Battle/MissionWriter); its way's
        // end is where it leaves (AnchorOf).
        // What the deployment screen gave them goes with it (kept for Release: BattleUnit.Deployed): the first waypoint he set (their
        // way is their orders'), and "dispersed": an allied group sails in formation under its own commander, its ships given their
        // stations (Formations.StationOf) and sailing onto them from where he placed them (OffStation: no teleport).
        // Its aircraft their mission type (AlliedMissionType); where they start and their first waypoint stay as he placed them.
        // The groups' orders in a line each, for the log.
        public static List<string> Allies(BattlePlan plan, CampaignState state, NavGrid nav, Func<GeoPoint, double> seabed = null)
        {
            string player = plan.Engagement.PlayerSideId;
            bool Own(BattleUnit u) => u.Allied && u.SideId == player;
            foreach (BattleUnit unit in plan.Units.Where(u => Own(u) && u.Deployed == null && (u.Kind == BattleUnitKind.Aircraft
                                                             || u.TaskForce != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))))
            {
                unit.Deployed = new DeployedAs { Waypoint = unit.Waypoint, Station = unit.Station, OffStation = unit.OffStation, MissionType = unit.MissionType, Telegraph = unit.Telegraph };
                if (unit.Kind == BattleUnitKind.Aircraft)
                    unit.MissionType = AlliedMissionType(state, unit);
                else if (unit.Kind == BattleUnitKind.Ship && unit.ShipIndex > 0 && unit.Station == null)
                {
                    unit.Station = Formations.StationOf(unit.TaskForce, unit.ShipIndex);
                    unit.OffStation = true;
                    unit.Waypoint = null;
                }
            }
            return Plot(plan, state, nav, seabed, Own, u => u.SideId != player, taskForce => TaskOf(state, taskForce), allied: true);
        }

        // (Allied battle AI, package 2) The allies' battle orders taken off again (Allies), each unit as the plan had made it: before a
        // plan is settled again (BattleSides.Settle) and as a played battle is left (BattleExit.Settle), so that what is fought on
        // after it, and anything else that reads the plan, finds the units of the player's side with no AI orders, as it always did.
        public static void Release(BattlePlan plan)
        {
            if (plan == null)
                return;
            foreach (BattleUnit unit in plan.Units.Where(u => u.Deployed != null))
            {
                unit.Waypoint = unit.Deployed.Waypoint;
                unit.Station = unit.Deployed.Station;
                unit.OffStation = unit.Deployed.OffStation;
                unit.MissionType = unit.Deployed.MissionType;
                unit.Telegraph = unit.Deployed.Telegraph;
                unit.Deployed = null;
                unit.Intent = null;
                unit.Charges = unit.Radars = unit.Blind = false;
                unit.LoopTelegraph = null;
                unit.Path = unit.Loop = unit.Charge = null;
                unit.LoopNm = OnLoopNm;
            }
        }

        // (Allied battle AI, package 2) Plot for the groups of one command: `own` its units, `other` the units they are measured from
        // (the other campaign side's: `ours` and `oursUnits` below are those, named for the enemy's plot, where they are the player's),
        // `taskOf` a group's campaign order as an AI task. `allied`: the allies' plot (Allies): no EMCON for the auto-resolve, and its
        // groups' orders told (else none).
        private static List<string> Plot(BattlePlan plan, CampaignState state, NavGrid nav, Func<GeoPoint, double> seabed, Func<BattleUnit, bool> own,
            Func<BattleUnit, bool> other, Func<TaskForce, AiTask> taskOf, bool allied)
        {
            var told = new List<string>();
            FineWater fine = seabed == null ? null : new FineWater(seabed);
            GeoPoint contact = plan.Engagement.Point;
            List<BattleUnit> oursUnits = plan.Units.Where(other).ToList();
            if (oursUnits.Any(u => !u.Tanker))
                oursUnits.RemoveAll(u => u.Tanker);
            List<GeoPoint> ours = oursUnits.Select(u => u.Position).ToList();
            List<GeoPoint> groups = oursUnits.Where(u => (u.TaskForce != null && u.ShipIndex == 0) || u.Flight != null).Select(u => u.Position).ToList();
            if (ours.Count == 0)
                ours.Add(contact);
            if (groups.Count == 0)
                groups = ours;
            GeoPoint NearestGroup(GeoPoint p) => groups.OrderBy(o => GeoPoint.DistanceNm(o, p)).First();
            // The bearing from `p` to our nearest group (on it: to the contact's point; 0).
            double ToUs(GeoPoint p)
            {
                GeoPoint nearest = NearestGroup(p);
                return GeoPoint.DistanceNm(p, nearest) >= 0.1 ? GeoPoint.BearingDeg(p, nearest)
                    : GeoPoint.DistanceNm(p, contact) >= 0.1 ? GeoPoint.BearingDeg(p, contact) : 0;
            }
            // Where a group (a task force's leader, or a flight) starts, by its campaign id; null: not in the battle.
            GeoPoint? StartOf(int id) => plan.Units.Where(u => u.TaskForce != null ? u.TaskForce.Id == id && u.ShipIndex == 0 : u.Flight?.Id == id)
                .Select(u => (GeoPoint?)u.Position).FirstOrDefault();
            // (0.25, audit F07: enemy convoys turned 180° and ran from a submarine before detecting it; the AI decides to retreat
            // only when it knows it is under attack or knows the enemy is there) What each AI side knows
            // of our groups as the battle starts, where it leaves from: without the fog of war all of them (`groups`); with it, those it
            // holds a contact on (SideIntel), where its contact has them. A group leaving or in transit sails away from those
            // (KnownBearing); none known, its campaign course (as Transit), else for its nearest port, and is re-aimed away from what
            // its side holds once its withdrawal's trigger fires (BattleUnit.Blind, RerouteOf): its way out was plotted away from our
            // hidden submarine from the first second. ((Rework P1) Its units' contacts, the sweep's, under the fog: never its plan's truth,
            // Intel/Knowledge, or F07 comes back.)
            var knownBy = new Dictionary<string, List<GeoPoint>>();
            List<GeoPoint> Known(string sideId)
            {
                if (knownBy.TryGetValue(sideId, out List<GeoPoint> known))
                    return known;
                if (!state.Definition.fogOfWar)
                    return knownBy[sideId] = groups;
                SideIntel intel = state.IntelOf(sideId);
                // ((1.0.1, game master takeover, package 4, row 58) A side whose units sweep thin (Knowledge.Thin): his flights and surface groups
                // where they start, as they are; his submarine groups only where its contacts have them.)
                if (Intel.Knowledge.Thin(state, sideId))
                    return knownBy[sideId] = oursUnits.Where(u => (u.TaskForce != null && u.ShipIndex == 0) || u.Flight != null)
                        .Select(u => u.Kind != BattleUnitKind.Submarine ? (GeoPoint?)u.Position
                                     : intel.Contacts.TryGetValue(u.TaskForce.Id, out Contact c) ? c.Position : (GeoPoint?)null)
                        .Where(p => p != null).Select(p => p.Value).ToList();
                known = oursUnits.Select(u => u.TaskForce != null ? (u.ShipIndex == 0 ? (Mover)u.TaskForce : null) : u.Flight).Where(m => m != null).Distinct()
                    .Select(m => intel.Contacts.TryGetValue(m.Id, out Contact c) ? (GeoPoint?)c.Position : null)
                    .Where(p => p != null).Select(p => p.Value).ToList();
                return knownBy[sideId] = known;
            }

            foreach (IGrouping<TaskForce, BattleUnit> group in plan.Units
                         .Where(u => own(u) && u.TaskForce != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                         .GroupBy(u => u.TaskForce))
            {
                TaskForce taskForce = group.Key;
                AiTask task = taskOf(taskForce);
                BattleIntent intent = Intent(taskForce, task);
                bool submarines = group.All(u => u.Kind == BattleUnitKind.Submarine), charges = Charges(taskForce, task, submarines);
                foreach (BattleUnit unit in group)
                {
                    // (0.24.1, B2) A convoy's escort defends it: it isn't withdrawing with the merchants.
                    unit.Intent = IsEscort(unit) ? BattleIntent.Escort : intent;
                    unit.Charges = charges;
                    unit.Telegraph = TelegraphOf(intent, unit.Kind == BattleUnitKind.Submarine);
                    unit.Radars = intent == BattleIntent.Attack && unit.Kind == BattleUnitKind.Ship;
                    // (0.26, auto-resolve step 5) Its EMCON in the auto-resolve, by its doctrine (Silent).
                    // ((Allied battle AI, package 2) Not an allied unit's: the auto-resolve keeps its own rule for the player's side.)
                    if (!allied)
                        unit.Silent = Silent(unit.Intent.Value, task, unit.Kind == BattleUnitKind.Submarine);
                    unit.Charge = null;
                }
                BattleUnit leader = group.OrderBy(u => u.ShipIndex).First();
                // Where it is sent: the start of the group it is after (not in the battle: our nearest group), of its convoy, its beach.
                GeoPoint? aim = intent == BattleIntent.Attack && task is InterceptTask chase ? StartOf(chase.TargetId) ?? NearestGroup(leader.Position)
                    : intent == BattleIntent.Escort && CoverLandingTask.Guarded(task) is int guarded ? StartOf(guarded)
                    : intent == BattleIntent.Land && task is InvasionTask landing ? landing.Goal(state)
                    : (GeoPoint?)null;
                List<GeoPoint> known = Known(taskForce.SideId);
                // (0.25, audit F07) The bearing to the nearest of ours its side knows of; null: none. On it: without the fog, to the
                // contact's point, as ToUs; with it, 0 (the contact's point lies between it and units of ours it may not know of).
                double? KnownBearing(GeoPoint p) => known.Count == 0 ? (double?)null
                    : known.OrderBy(o => GeoPoint.DistanceNm(o, p)).First() is GeoPoint nearest && GeoPoint.DistanceNm(p, nearest) >= 0.1 ? GeoPoint.BearingDeg(p, nearest)
                    : !state.Definition.fogOfWar && GeoPoint.DistanceNm(p, contact) >= 0.1 ? GeoPoint.BearingDeg(p, contact) : 0;
                foreach (BattleUnit unit in group.Where(u => u == leader || u.Kind == BattleUnitKind.Submarine))
                {
                    int depth = unit.Kind == BattleUnitKind.Submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
                    var fineWay = fine == null ? null : new FineWay(fine, depth, ClearOf(group, unit));
                    double? away = KnownBearing(unit.Position);
                    var (way, loop) = WayOf(nav, intent, taskForce, unit.Position, aim, depth, ours, ToUs, fineWay, away, () => HomeBearing(state, taskForce, unit.Position));
                    unit.Path = way.Skip(1).ToList();
                    unit.Loop = loop;
                    unit.Blind = intent == BattleIntent.Withdraw && away == null && loop == null;
                    GeoPoint first = unit.Path.Count > 0 ? unit.Path[0] : unit.Loop[0];
                    unit.Waypoint = GeoPoint.DistanceNm(first, unit.Position) >= 0.1 ? first : (GeoPoint?)null;
                    // (Its speed on its loop; from the start when it starts on it: a racetrack, or the one point it is at.)
                    unit.LoopTelegraph = loop == null ? (int?)null : LoopTelegraphOf(intent, unit.Kind == BattleUnitKind.Submarine, loop.Count);
                    if (unit.Path.Count == 0 && unit.LoopTelegraph is int on && (loop.Count > 1 || unit.Waypoint == null))
                        unit.Telegraph = on;
                    // (How near its way's end it takes its loop up.)
                    if (unit.Path.Count > 0 && loop?.Count > 1)
                        unit.LoopNm = LoopWithinNm(nav, unit.Position, unit.Path, loop[0], depth, fineWay?.Fits(0), heightmap: fineWay == null);
                }
                // (Its ships start at its telegraph: stopped with it where it starts on a loop of one point, not steaming off their
                // stations at the start.)
                if (leader.Kind == BattleUnitKind.Ship)
                    foreach (BattleUnit follower in group.Where(u => u != leader && u.Kind == BattleUnitKind.Ship))
                        follower.Telegraph = leader.Telegraph;
                // (0.23: blockade and hunt groups charge what they detect) A charging group's leader its charge, its ships
                // following; with none (no ship or submarine of ours in the battle, no deep way there, a submarine leading) it only
                // holds, and counts as a holding group (BattleExit.InTheFight).
                if (charges && leader.Kind == BattleUnitKind.Ship && ChargeAt(plan, HoldsAt(leader), other) is GeoPoint at)
                    leader.Charge = ChargeOf(nav, leader, at);
                if (leader.Charge == null)
                    foreach (BattleUnit unit in group)
                        unit.Charges = false;
                if (fine != null && leader.Kind == BattleUnitKind.Ship)
                    Stations(fine, group.ToList(), leader);
                // ((1.0.1, B27) An enemy group starts on its way's first heading: FaceFirstLeg.)
                if (!allied && leader.Kind == BattleUnitKind.Ship && leader.Waypoint is GeoPoint firstLeg)
                    FaceFirstLeg(plan, nav, fine, group.ToList(), leader, firstLeg);
                if (allied)
                    told.Add($"{leader.GroupName ?? taskForce.Name}: {intent}"
                             + (Why(taskForce, task) is BreakAway why ? $" ({why})" : "") + (leader.Charges ? ", charging what its side finds" : "")
                             + $"; its campaign order: {OrderText(state, taskForce)}");
            }
            return told;
        }

        // (Allied battle AI, package 2) A group of the player's side's campaign order in a few words, for the log (Allies): what its
        // commander has it doing now, else its mission, else none.
        private static string OrderText(CampaignState state, TaskForce taskForce) =>
            state.Command?.Memory?.TaskOf(taskForce.Id) is AiTask now ? now.GetType().Name.Replace("Task", "").Replace("Command", "").ToLowerInvariant()
            : taskForce.Mission != null ? $"mission {taskForce.Mission.Kind}"
            : taskForce.Convoy != null ? "convoy"
            : taskForce.Rules == Rules.AvoidContact ? "none, under Avoid contact"
            : taskForce.Route.Count > 0 ? "none, on a course" : "none";

        // (0.23: wingmen 2 nm out on their leader's beam crossed islets) The room a way on the game's
        // seabed keeps round a group's leader (Plot): its formation's widest station (FormationNm) and StationMarginNm, ClearMostNm at
        // most (wider stations are drawn in: Stations), LoneClearNm at least; a submarine's (it sails alone) LoneClearNm.
        public const double LoneClearNm = 0.5, StationMarginNm = 0.25, ClearMostNm = 4, StationLeastNm = 0.5;

        public static double ClearOf(IEnumerable<BattleUnit> group, BattleUnit unit) =>
            unit.Kind == BattleUnitKind.Submarine ? LoneClearNm : Math.Min(ClearMostNm, Math.Max(LoneClearNm, FormationNm(group, unit) + StationMarginNm));

        // How far its farthest ship keeps station from `leader` (0: none does).
        public static double FormationNm(IEnumerable<BattleUnit> group, BattleUnit leader) =>
            group.Where(u => u != leader && u.Kind == BattleUnitKind.Ship && u.Station.HasValue)
                .Select(u => Math.Sqrt(u.Station.Value.Right * u.Station.Value.Right + u.Station.Value.Ahead * u.Station.Value.Ahead)).DefaultIfEmpty(0).Max();

        // (0.23) Its ships' stations (they turn with the leader, so a station's distance is what counts) drawn in, each
        // in the same proportion, to the room on the game's seabed (FineWater.RoomAlong, water OpenWaterDepthM deep) along the leader's
        // way from where it starts and round its loop, less StationMarginNm; StationLeastNm at least (ships don't sail on top of each
        // other). Left as they are with room enough.
        private static void Stations(FineWater fine, List<BattleUnit> group, BattleUnit leader)
        {
            double radius = FormationNm(group, leader);
            if (radius < 0.01)
                return;
            List<GeoPoint> way = new[] { leader.Position }.Concat(leader.Path ?? new List<GeoPoint>()).ToList();
            double room = fine.RoomAlong(way, NavGrid.OpenWaterDepthM, radius + StationMarginNm);
            if (leader.Loop?.Count > 1)
                room = Math.Min(room, fine.RoomAlong(leader.Loop, NavGrid.OpenWaterDepthM, room, loop: true));
            double allowed = Math.Max(StationLeastNm, room - StationMarginNm);
            if (allowed >= radius - 0.01)
                return;
            double share = allowed / radius;
            foreach (BattleUnit ship in group.Where(u => u != leader && u.Kind == BattleUnitKind.Ship && u.Station.HasValue))
                ship.Station = new Station { Right = Math.Round(ship.Station.Value.Right * share, 2), Ahead = Math.Round(ship.Station.Value.Ahead * share, 2) };
        }

        // ((1.0.1, B27: enemy task forces reformed at battle start, the second missile boat overtaking the first) An enemy
        // group of ships starts headed along its way's first leg (from its leader's start to its Waypoint), its escorts on their stations
        // round it on that heading: its stations turn with the leader (MissionWriter: RotateStationsWithLeader), so a group spawned on its
        // campaign heading and then turned onto its way swung every station round, the escorts racing round the leader to regain them,
        // a tell a merchant group never gave. Its escorts on their stations are placed again on the new heading; one that starts off its
        // station (OffStation) keeps where it is. Only when every escort placed again lands on open water (the grid, and the game's seabed
        // when known) ShipSeparationNm clear of every other group's ship: else the group keeps its heading, as before.
        private static void FaceFirstLeg(BattlePlan plan, NavGrid nav, FineWater fine, List<BattleUnit> group, BattleUnit leader, GeoPoint first)
        {
            if (GeoPoint.DistanceNm(leader.Position, first) < 0.1)
                return;
            double heading = GeoPoint.BearingDeg(leader.Position, first);
            List<BattleUnit> ships = group.Where(u => u != leader && u.Kind == BattleUnitKind.Ship).ToList();
            var placed = ships.Where(u => !u.OffStation && u.Station.HasValue).ToDictionary(u => u, u => Formations.Place(leader.Position, heading, u.Station.Value));
            bool Free(BattleUnit ship, GeoPoint p) =>
                nav.IsOpenWater(p) && (fine == null || fine.Clear(p, NavGrid.OpenWaterDepthM, 0))
                && plan.Units.All(o => o.GroupId == ship.GroupId || o.Kind != BattleUnitKind.Ship && o.Kind != BattleUnitKind.Submarine
                                       || GeoPoint.DistanceNm(o.Position, p) >= Battles.ShipSeparationNm - 1e-6);
            if (!placed.All(e => Free(e.Key, e.Value)))
                return;
            leader.HeadingDeg = heading;
            foreach (BattleUnit ship in ships)
            {
                ship.HeadingDeg = heading;
                if (placed.TryGetValue(ship, out GeoPoint at))
                    ship.Position = at;
            }
        }

        // (0.23) A way's check on the game's seabed (Plot): the water, its depth, and the room its formation needs (ClearOf).
        private sealed class FineWay
        {
            public readonly FineWater Water;
            public readonly int Need;
            public readonly double ClearNm;

            public FineWay(FineWater water, int need, double clearNm)
            {
                Water = water;
                Need = need;
                ClearNm = clearNm;
            }

            public List<GeoPoint> Refine(List<GeoPoint> way) => SeaWays.Refine(way, Water, Need, ClearNm);

            // The room tried in turn for a loop: the formation's, half of it, none (the water under the leader that deep).
            public IEnumerable<double> Ladder => new[] { ClearNm, ClearNm / 2, 0 }.Distinct();

            public Func<GeoPoint, GeoPoint, bool> Fits(double clearNm) => (a, b) => Water.Line(a, b, Need, clearNm);

            public bool Clear(GeoPoint p) => Water.Clear(p, Need, ClearNm);
        }

        // A way from `start` on open water at `depth` by `intent`, `aim` where it is sent (null: nowhere), and the loop it then holds on
        // (null: it leaves the battle):
        // - Attack: to where the group it is after starts (aim), then round a box SearchBoxNm a side there (SearchBox; none fits: a
        //   racetrack, HoldLoop);
        // - Escort: to where its convoy starts (aim), then a racetrack there (HoldLoop);
        // - Land: to its hold off the beach (aim), a racetrack LandNearNm to LandFarNm off it (LandHold);
        // - Transit: on along its campaign course for TransitCourseNm (CourseAhead), then out of the battle (Exit), first on along the
        //   course's last leg;
        // - Withdraw: out of the battle (Exit), first straight away from our nearest group (0.25, audit F07: that its side knows of;
        //   none known, as in transit, else for its nearest port);
        // - out of the battle: to open water beyond max(GoneNm, how far it started + DrawnOffMarginNm) + ClearNm from every one of
        //   `ours`, so it counts as gone there (BattleExit.EnemyGone), with no loop;
        // - Hold, and any of these with nowhere to go or no deep way there (SeaWays held): a racetrack across the bearing of our
        //   nearest group (at sea or in the air, `toUs`), where it starts or its way ends (HoldLoop), out first to the nearest open
        //   water by sea if that is in none. One that starts on its loop has no way beyond its start. Never null.
        // (0.23) With `fine`, the way checked on the game's seabed (FineWay.Refine) before its loop is looked for at
        // its end, and the loop clear on it (HoldOn, SearchBox's `fits`, LandHold).
        // (0.25, audit F07) `away`: the bearing from `start` to the nearest of ours its side knows of (null: none, Plot's KnownBearing);
        // `home`: the bearing to its nearest port (HomeBearing). Leaving or in transit, it goes away from the ones known; with none
        // known (blind), on along its campaign course as in transit, else for its nearest port (with none at all, away from our
        // nearest group, as before), never away from units of ours its side hasn't found.
        private static (List<GeoPoint> Way, List<GeoPoint> Loop) WayOf(NavGrid nav, BattleIntent intent, TaskForce taskForce, GeoPoint start, GeoPoint? aim,
            int depth, List<GeoPoint> ours, Func<GeoPoint, double> toUs, FineWay fine, double? away, Func<double?> home)
        {
            var way = new List<GeoPoint> { start };
            bool held;
            List<GeoPoint> Checked(List<GeoPoint> w) => fine == null ? w : fine.Refine(w);
            List<GeoPoint> Hold(GeoPoint centre) => HoldOn(nav, centre, toUs(centre), depth, fine);
            switch (intent)
            {
                case BattleIntent.Transit:
                case BattleIntent.Withdraw:
                {
                    double need = ExitNeed(ours, start);
                    bool blind = away == null;
                    double on = !blind ? away.Value + 180 : home?.Invoke() ?? toUs(start) + 180;
                    if ((intent == BattleIntent.Transit || blind) && CourseAhead(taskForce, start, out double course) is GeoPoint ahead)
                    {
                        on = course;
                        List<GeoPoint> along = SeaWays.Route(nav, start, ahead, out held, depth);
                        if (!held)
                            way = along;
                    }
                    if (Exit(nav, way[way.Count - 1], on, need, ours, depth) is List<GeoPoint> exit)
                    {
                        way.AddRange(exit.Skip(1));
                        return (Checked(way), null);
                    }
                    break;
                }
                case BattleIntent.Attack when aim is GeoPoint target:
                    way = Toward(nav, start, target, depth, out held);
                    if (!held)
                    {
                        way = Checked(way);
                        GeoPoint end = way[way.Count - 1];
                        double heading = way.Count > 1 ? GeoPoint.BearingDeg(way[way.Count - 2], end) : toUs(end);
                        if (fine == null)
                            return (way, SearchBox(nav, end, heading, depth) ?? Hold(end));
                        // (A racetrack with the formation's room before a box without it.)
                        foreach (double clear in fine.Ladder)
                        {
                            if (SearchBox(nav, end, heading, depth, fine.Fits(clear), heightmap: false) is List<GeoPoint> box)
                                return (way, box);
                            if (HoldLoop(nav, end, toUs(end), depth, fine.Fits(clear), heightmap: false) is { Count: 2 } racetrack)
                                return (way, racetrack);
                        }
                        return (way, new List<GeoPoint> { end });
                    }
                    break;
                case BattleIntent.Escort when aim is GeoPoint convoy:
                    way = Toward(nav, start, convoy, depth, out held);
                    if (!held)
                    {
                        way = Checked(way);
                        return (way, Hold(way[way.Count - 1]));
                    }
                    break;
                case BattleIntent.Land when aim is GeoPoint beach && LandHold(nav, start, beach, depth, fine) is { } land:
                    way = Toward(nav, start, land.Hold, depth, out held);
                    if (!held)
                    {
                        // (Its hold moved off shallows on the game's seabed: a loop where it is now.)
                        way = Checked(way);
                        GeoPoint end = way[way.Count - 1];
                        return (way, GeoPoint.DistanceNm(end, land.Hold) < 0.1 ? land.Loop : Hold(end));
                    }
                    break;
            }
            // (Afloat left it out of open water, or no way led on: out to the nearest by sea first.)
            if (way.Count == 1 && !nav.IsOpenWater(start, depth) && nav.OpenWaterNear(start, SeaWays.SnapNm, depth) is GeoPoint open)
                way = SeaWays.Route(nav, start, open, depth);
            way = Checked(way);
            GeoPoint last = way[way.Count - 1];
            return (way, Hold(last));
        }

        // A holding loop at `centre` (HoldLoop); with `fine`, one clear on the game's seabed (it alone) with the formation's room, else
        // half of it, else none.
        private static List<GeoPoint> HoldOn(NavGrid nav, GeoPoint centre, double toUs, int depth, FineWay fine)
        {
            if (fine == null)
                return HoldLoop(nav, centre, toUs, depth);
            foreach (double clear in fine.Ladder)
            {
                List<GeoPoint> loop = HoldLoop(nav, centre, toUs, depth, fine.Fits(clear), heightmap: false);
                if (loop.Count > 1)
                    return loop;
            }
            return new List<GeoPoint> { centre };
        }

        // The way from `start` to `to` on open water at `depth` (SeaWays: `to` snapped to the nearest open water by sea), up to WaySlack
        // times the straight line (DefaultMaxNm at least) and ExitMostNm at most (a landing met far from its beach: held, it holds).
        private static List<GeoPoint> Toward(NavGrid nav, GeoPoint start, GeoPoint to, int depth, out bool held) =>
            SeaWays.Route(nav, start, to, out held, depth, Math.Max(SeaWays.DefaultMaxNm, Math.Min(GeoPoint.DistanceNm(start, to) * WaySlack, ExitMostNm)));

        // A racetrack across `toUs` (the bearing from it to us) at `centre`: HoldHalfNm either side, open water all along
        // (NavGrid.DeepLine at `depth`) and, given, where `fits` takes the leg; narrower (two thirds, a third, a sixth), then turned up
        // to 90° from across, for one; else `centre` alone (it holds there). (0.23) `heightmap` false: `fits` alone (the game's seabed, finer
        // than the heightmap's open water, which keeps 3 nm off anything shallower).
        public static List<GeoPoint> HoldLoop(NavGrid nav, GeoPoint centre, double toUs, int depth = NavGrid.OpenWaterDepthM, Func<GeoPoint, GeoPoint, bool> fits = null,
            bool heightmap = true)
        {
            foreach (double half in HoldHalves)
                foreach (double turn in HoldTurns)
                {
                    GeoPoint a = GeoPoint.Offset(centre, toUs + 90 + turn, half), b = GeoPoint.Offset(centre, toUs - 90 + turn, half);
                    if ((!heightmap || nav.DeepLine(a, b, depth)) && (fits == null || fits(a, b)))
                        return new List<GeoPoint> { a, b };
                }
            return new List<GeoPoint> { centre };
        }

        // (0.23: attack groups radiate and search) A search box round `centre`, SearchBoxNm a
        // side, square to `heading` (the way it came in), its four corners in turn from ahead on the right, open water all round
        // (NavGrid.DeepLine at `depth`), and from `centre` (its way's end, from where it turns into the box: LoopWithinNm) to the
        // first of them, the first such from ahead on the right; smaller (three quarters, a half), then turned up to 45°, for one;
        // null: none. (0.23) Given, each of those legs where `fits` takes it too (clear on the game's seabed); `heightmap` false, `fits`
        // alone.
        public static List<GeoPoint> SearchBox(NavGrid nav, GeoPoint centre, double heading, int depth = NavGrid.OpenWaterDepthM, Func<GeoPoint, GeoPoint, bool> fits = null,
            bool heightmap = true)
        {
            bool Deep(GeoPoint a, GeoPoint b) => (!heightmap || nav.DeepLine(a, b, depth)) && (fits == null || fits(a, b));
            foreach (double side in BoxSides)
                foreach (double turn in BoxTurns)
                {
                    List<GeoPoint> box = new[] { 45, 135, 225, 315 }.Select(corner => GeoPoint.Offset(centre, heading + turn + corner, side / Math.Sqrt(2))).ToList();
                    if (Enumerable.Range(0, box.Count).All(i => Deep(box[i], box[(i + 1) % box.Count])))
                        for (int first = 0; first < box.Count; first++)
                            if (Deep(centre, box[first]))
                                return box.Skip(first).Concat(box.Take(first)).ToList();
                }
            return null;
        }

        // (0.23: the leg cut off by taking the loop up was never checked for depth; ships must
        // not run aground in the first place) How near its way's end a unit takes its loop up (the mission's
        // trigger: the rest of its way dropped for a leg straight to the loop's first point, `first`): OnLoopNm, but LoopStepNm
        // inside any point of its way (from `start`, every LoopStepNm) within that of the end from where that leg would not be on
        // open water at `depth` (NavGrid.DeepLine: a headland or an island by the way's end). MinLoopNm at least: within it the leg
        // keeps within that of the loop's own leg from the end, which is open water (HoldLoop's racetrack runs through the end,
        // SearchBox's first corner is open from it), so on water `depth` deep, if not always a pixel off shallower (pixel by pixel,
        // a leg a little off a DeepLine may touch a pixel beside shallower water); and the game's loiter keeps one that gets there
        // first within it (a leader that inherited the way, waiting for its trigger: Game/Battle/MissionWriter.WriteHolds).
        // (0.23) Given, that leg where `fits` takes it too (on the game's seabed); `heightmap` false, `fits` alone.
        public static double LoopWithinNm(NavGrid nav, GeoPoint start, List<GeoPoint> path, GeoPoint first, int depth = NavGrid.OpenWaterDepthM,
            Func<GeoPoint, GeoPoint, bool> fits = null, bool heightmap = true)
        {
            List<GeoPoint> way = new[] { start }.Concat(path).ToList();
            GeoPoint end = way[way.Count - 1];
            double within = OnLoopNm;
            for (int i = way.Count - 1; i > 0; i--)
            {
                GeoPoint a = way[i - 1], b = way[i];
                double leg = GeoPoint.DistanceNm(a, b);
                // (No point of the leg within OnLoopNm of the end.)
                if ((GeoPoint.DistanceNm(a, end) + GeoPoint.DistanceNm(b, end) - leg) / 2 >= OnLoopNm)
                    continue;
                int steps = Math.Max(1, (int)Math.Ceiling(leg / LoopStepNm));
                for (int s = 0; s <= steps; s++)
                {
                    var p = new GeoPoint(b.Lat + (a.Lat - b.Lat) * s / steps, b.Lon + (a.Lon - b.Lon) * s / steps);
                    double nm = GeoPoint.DistanceNm(p, end);
                    if (nm < OnLoopNm && nm - LoopStepNm < within && !((!heightmap || nav.DeepLine(p, first, depth)) && (fits == null || fits(p, first))))
                        within = nm - LoopStepNm;
                }
            }
            return Math.Max(MinLoopNm, within);
        }

        // (0.23: landings hold 5-10 nm off; a landing sails in to its 5-10 nm hold)
        // A landing's hold off `beach` (the base it lands at) and its racetrack there, on open water at `depth`, the racetrack
        // LandNearNm to LandFarNm off the beach all along (never nearer), across the beach's bearing (along the coast) when it can be:
        // where it starts when that will do; else the nearest such water to the beach by sea (within LandSeaNm), one where a racetrack
        // fits first. Else (none that near: a base up a river) the nearest open water to the beach by sea, one where a racetrack fits
        // first, the racetrack across the beach's bearing. Null: no open water near the beach at all (it holds where it is: WayOf).
        // (0.23: the Pacific Fleet's landing had held on Kuroshima) Given `fine`, each of these clear on
        // the game's seabed: the hold and its racetrack with the formation's room first, then half of it, then none (FineWay.Ladder);
        // a hold off the beach where no racetrack is clear at all, the campaign's heightmap's alone (WayOf then moves it off shallows).
        private static (GeoPoint Hold, List<GeoPoint> Loop)? LandHold(NavGrid nav, GeoPoint start, GeoPoint beach, int depth, FineWay fine = null)
        {
            bool Off(GeoPoint p)
            {
                double nm = GeoPoint.DistanceNm(p, beach);
                return nm >= LandNearNm - 0.01 && nm <= LandFarNm + 0.01;
            }
            bool OffAllAlong(GeoPoint a, GeoPoint b) =>
                Enumerable.Range(0, 11).All(i => Off(new GeoPoint(a.Lat + (b.Lat - a.Lat) * i / 10, a.Lon + (b.Lon - a.Lon) * i / 10)));
            double Across(GeoPoint p) => GeoPoint.DistanceNm(p, beach) >= 0.1 ? GeoPoint.BearingDeg(p, beach) : 0;
            // (The base on land with no water beside it: from its water point.)
            GeoPoint? NearTheBeach(Func<GeoPoint, bool> free)
            {
                if (nav.OpenWaterNear(beach, LandSeaNm, depth, free) is GeoPoint near)
                    return near;
                if (nav.IsWater(beach) || !nav.TrySnapToSea(beach, out GeoPoint water) || GeoPoint.DistanceNm(beach, water) >= LandSeaNm)
                    return null;
                return nav.OpenWaterNear(water, LandSeaNm - GeoPoint.DistanceNm(beach, water), depth, free);
            }
            // (Each room in turn; null: the campaign's heightmap alone.)
            List<double?> rooms = fine == null ? new List<double?> { null } : fine.Ladder.Select(c => (double?)c).ToList();
            bool Clear(GeoPoint p, double? room) => room == null || fine.Water.Clear(p, fine.Need, room.Value);
            Func<GeoPoint, GeoPoint, bool> Along(double? room) => room == null ? null : fine.Fits(room.Value);
            List<GeoPoint> OffLoopAt(GeoPoint centre, double? room) =>
                HoldLoop(nav, centre, Across(centre), depth, (a, b) => OffAllAlong(a, b) && (room == null || Along(room)(a, b)), heightmap: room == null);
            List<GeoPoint> LoopAt(GeoPoint centre, double? room) => HoldLoop(nav, centre, Across(centre), depth, Along(room), heightmap: room == null);

            foreach (double? room in rooms)
            {
                if (Off(start) && nav.IsOpenWater(start, depth) && Clear(start, room) && OffLoopAt(start, room) is { Count: 2 } here)
                    return (start, here);
                if (NearTheBeach(p => Off(p) && Clear(p, room) && OffLoopAt(p, room).Count == 2) is GeoPoint hold)
                    return (hold, OffLoopAt(hold, room));
            }
            if (NearTheBeach(Off) is GeoPoint off)
                return (off, OffLoopAt(off, null));
            foreach (double? room in rooms)
                if (NearTheBeach(p => Clear(p, room) && LoopAt(p, room).Count == 2) is GeoPoint open)
                    return (open, LoopAt(open, room));
            return NearTheBeach(null) is GeoPoint any ? (any, LoopAt(any, null)) : ((GeoPoint, List<GeoPoint>)?)null;
        }

        // How far from every one of `ours` a way out of the battle from `start` ends (Exit): beyond where it counts as gone
        // (BattleExit.EnemyGone: GoneNm, and DrawnOffMarginNm farther than it started), ClearNm more.
        private static double ExitNeed(List<GeoPoint> ours, GeoPoint start) =>
            Math.Max(BattleExit.GoneNm, ours.Min(o => GeoPoint.DistanceNm(o, start)) + BattleExit.DrawnOffMarginNm) + ClearNm;

        // (0.25, audit F07) The bearing from `from` to the nearest port or naval base its side holds (not one it is at), where a group
        // with no course and none of ours known breaks off for; null: none.
        private static double? HomeBearing(CampaignState state, TaskForce taskForce, GeoPoint from) =>
            state.Definition.bases.Where(b => (b.kind == BaseKind.Port || b.kind == BaseKind.NavalBase) && state.OwnerOf(b.id) == taskForce.SideId)
                .Select(b => state.Position(b)).Where(p => GeoPoint.DistanceNm(from, p) >= 1)
                .OrderBy(p => GeoPoint.DistanceNm(from, p)).Select(p => (double?)GeoPoint.BearingDeg(from, p)).FirstOrDefault();

        // Where its campaign course takes it within TransitCourseNm along it, as from its start (shifted with it: Battles.EnemyStart
        // may have moved it), and that course's last leg's bearing; null with no course.
        private static GeoPoint? CourseAhead(TaskForce taskForce, GeoPoint start, out double bearing)
        {
            bearing = 0;
            GeoPoint at = taskForce.Position;
            double left = TransitCourseNm;
            foreach (RoutePoint point in taskForce.Route)
            {
                double leg = GeoPoint.DistanceNm(at, point.Point);
                if (leg < 0.1)
                    continue;
                bearing = GeoPoint.BearingDeg(at, point.Point);
                if (leg >= left)
                {
                    at = GeoPoint.Offset(at, bearing, left);
                    left = 0;
                    break;
                }
                left -= leg;
                at = point.Point;
            }
            if (TransitCourseNm - left < 1)
                return null;
            return new GeoPoint(at.Lat + start.Lat - taskForce.Position.Lat, at.Lon + start.Lon - taskForce.Position.Lon);
        }

        // The way out of the battle from `from`: to the nearest point along `bearing` (ExitStepNm at a time, out to ExitMostNm) in
        // open water at `depth` and `need` from every one of `ours`, on deep water all the way (SeaWays, not held); turning
        // ExitTurns for one. Null: none.
        private static List<GeoPoint> Exit(NavGrid nav, GeoPoint from, double bearing, double need, List<GeoPoint> ours, int depth)
        {
            foreach (double turn in ExitTurns)
                for (double d = ExitStepNm; d <= ExitMostNm; d += ExitStepNm)
                {
                    GeoPoint p = GeoPoint.Offset(from, bearing + turn, d);
                    if (ours.Any(o => GeoPoint.DistanceNm(o, p) < need) || !nav.IsOpenWater(p, depth))
                        continue;
                    List<GeoPoint> way = SeaWays.Route(nav, from, p, out bool held, depth, Math.Max(SeaWays.DefaultMaxNm, d * WaySlack));
                    if (!held)
                        return way;
                    break;
                }
            return null;
        }

        // A unit of a group that breaks away that runs (its ships and submarines; not a convoy's merchant with a way to scatter on, and
        // (0.24.1, B2) not a convoy's escort: it keeps its station in the formation and fights).
        public static bool Runs(BattleUnit unit, AiTask task) =>
            (unit.Kind == BattleUnitKind.Ship || unit.Kind == BattleUnitKind.Submarine) && unit.FleeWay == null && !IsEscort(unit)
            && Why(unit.TaskForce, task) != null;

        // (0.24.1, B2) Whether a unit is its convoy's escort (the ship of the convoy's EscortId; the others are its merchants).
        public static bool IsEscort(BattleUnit unit) =>
            unit.TaskForce?.Convoy != null && unit.Hull != null && unit.Hull.Id == unit.TaskForce.Convoy.EscortId;

        // (0.24.1, B2) The ships of the other side in the battle: the ones whose detection within Battles.ScatterNm of `merchant` scatters it
        // (MissionWriter.WriteScatter). Not aircraft, nor a base's defences or a field (known to the other side from the start); (0.24.3,
        // no convoy scatter when engaged by a submarine) nor submarines: a convoy under a submarine attack keeps
        // together with its escort. Empty: nothing can scatter it.
        public static List<BattleUnit> ScatterThreats(IEnumerable<BattleUnit> units, BattleUnit merchant) =>
            units.Where(u => u.SideId != merchant.SideId && u.Kind == BattleUnitKind.Ship).ToList();

        // (0.23: ships must not run aground in the first place) The AI's units that break away, once every unit
        // has its way (after Plot): each ship and submarine that runs (Runs) gets Retreats and its group's Anchor, the end of the way
        // out of the battle its leader sails on deep water from the start (Plot, Exit: open water beyond where it counts as gone from
        // every one of ours; a submarine its own way's end): an anchor per running group, not one point for them all 130 nm beyond
        // their middle, the way to it unchecked, which could take every group across the same coast. They run on that way (Game/Battle/
        // MissionWriter.WriteRetreats). A group with no deep way out (it holds where its way ends) doesn't run: it holds. A ship that
        // follows its leader in a convoy that scatters (one of its merchants has a FleeWay: the mission breaks up the formation) has no
        // leader to follow then: its own way to the anchor (Run, RunOf); none, it doesn't run. (0.23) It takes that way on
        // its withdrawal's trigger, whichever comes first: a weapon incoming or damage before the scatter's detection sends it off ahead
        // of the merchants, as the game's own retreat did. (0.24.1, B2) A convoy's escort doesn't run (Runs).
        public static void Give(BattlePlan plan, CampaignState state, NavGrid nav)
        {
            string player = plan.Engagement.PlayerSideId;
            foreach (IGrouping<TaskForce, BattleUnit> group in plan.Units
                         .Where(u => u.SideId != player && u.TaskForce != null && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                         .GroupBy(u => u.TaskForce))
            {
                AiTask task = state.AiSides.TryGetValue(group.Key.SideId, out SideAiState ai) ? ai.TaskOf(group.Key.Id) : null;
                BattleUnit leader = group.OrderBy(u => u.ShipIndex).First();
                bool scatters = group.Any(u => u.FleeWay != null);
                foreach (BattleUnit unit in group.Where(u => Runs(u, task)))
                {
                    // (Its own way: the leader's, a submarine's. A ship follows a leading ship only: the mission's formations are of
                    // ships.)
                    bool own = unit.Path != null;
                    BattleUnit way = own ? unit : leader.Kind == BattleUnitKind.Ship ? leader : null;
                    if (!(way != null && AnchorOf(way) is GeoPoint anchor))
                        continue;
                    List<GeoPoint> run = !own && scatters && unit.Kind == BattleUnitKind.Ship ? RunOf(nav, unit.Position, anchor) : null;
                    if (!own && scatters && run == null)
                        continue;
                    unit.Retreats = true;
                    unit.Anchor = anchor;
                    unit.Run = run;
                }
            }
        }

        // Where a unit with battle orders leaves the battle: its way's end when its way leads out (no loop); null: it holds.
        public static GeoPoint? AnchorOf(BattleUnit unit) => unit.Path?.Count > 0 && unit.Loop == null ? unit.Path[unit.Path.Count - 1] : (GeoPoint?)null;

        // (0.23) A way on open water at `depth` from `from` to `anchor` (SeaWays), up to WaySlack times the straight line and
        // DefaultMaxNm at least (an anchor may lie 300 nm off, beyond SeaWays' own reach): the points after `from`; null: none.
        public static List<GeoPoint> RunOf(NavGrid nav, GeoPoint from, GeoPoint anchor, int depth = NavGrid.OpenWaterDepthM)
        {
            List<GeoPoint> way = SeaWays.Route(nav, from, anchor, out bool held, depth, Math.Max(SeaWays.DefaultMaxNm, GeoPoint.DistanceNm(from, anchor) * WaySlack));
            return held || way.Count < 2 ? null : way.Skip(1).ToList();
        }

        // (0.23: ships must not run aground in the first place) A convoy's merchant's way when it scatters, on
        // open water (SeaWays) from `from`, Battles.FleeNm out away from `threat` (the enemy's middle as the battle starts), up to
        // FleeReachNm long: of the bearings straight away and turned 30° at a time up to 90° either side, the one whose way sails the
        // fewest miles for each mile it gains from `threat` (round an island, or off along a coast, rather than into it), gaining
        // FleeGainShare of FleeNm at least; of those as good, the nearest to straight away. The points after `from`; null: none.
        public const double FleeGainShare = 0.5, FleeReachNm = 2 * Battles.FleeNm;
        private static readonly double[] FleeTurns = { 0, 30, -30, 60, -60, 90, -90 };

        public static List<GeoPoint> FleeWay(NavGrid nav, GeoPoint from, GeoPoint threat)
        {
            double before = GeoPoint.DistanceNm(threat, from), away = before >= 0.1 ? GeoPoint.BearingDeg(threat, from) : 0;
            List<GeoPoint> best = null;
            double fewest = double.MaxValue;
            foreach (double turn in FleeTurns)
            {
                List<GeoPoint> way = SeaWays.Route(nav, from, GeoPoint.Offset(from, away + turn, Battles.FleeNm), out bool held, NavGrid.OpenWaterDepthM, FleeReachNm);
                double gained = GeoPoint.DistanceNm(threat, way[way.Count - 1]) - before;
                if (held || way.Count < 2 || gained < Battles.FleeNm * FleeGainShare)
                    continue;
                double perMile = NavGrid.LengthNm(way) / gained;
                if (perMile < fewest - 1e-9)
                {
                    best = way;
                    fewest = perMile;
                }
            }
            return best?.Skip(1).ToList();
        }

        // (0.23: ships must not run aground in the first place) The mission's ways for a scatter, a ship's own
        // way out and a charge are planned from where the battle starts, and their trigger fires later, the unit elsewhere by then:
        // the game sends it on a straight leg from there for the way's first point, over whatever lies between, and a charge goes for
        // where we started. Once its trigger of `kind` fires (Game/Patches/RerouteTriggerPatch), the way `unit` sails from `now`, where
        // it is then, on open water: a merchant's for the end of its scatter (FleeWay), a ship's on its own way (Run) for its group's
        // anchor (both RunOf: up to WaySlack times the straight line, DefaultMaxNm at least), a charging group's ship's at the nearest
        // of ours its side knows of (ChargeTarget, ChargeFrom). The points after `now`; null: none (no deep way, no target: it keeps
        // the mission's).
        public static List<GeoPoint> RerouteOf(NavGrid nav, BattlePlan plan, BattleUnit unit, TriggerReroute kind, GeoPoint now,
            IReadOnlyDictionary<string, GeoPoint> tracked)
        {
            switch (kind)
            {
                case TriggerReroute.Scatter when unit.FleeWay?.Count > 0:
                    return RunOf(nav, now, unit.FleeWay[unit.FleeWay.Count - 1]);
                case TriggerReroute.OwnWay when unit.Run != null && unit.Anchor is GeoPoint anchor:
                    return RunOf(nav, now, anchor);
                case TriggerReroute.Charge when unit.Charges && ChargeTarget(plan, now, tracked) is GeoPoint target:
                    return ChargeFrom(nav, now, target);
                case TriggerReroute.Withdraw when ReAims(unit) && ChargeTarget(plan, now, tracked) is GeoPoint found:
                    return WithdrawFrom(nav, plan, unit, now, found);
                default:
                    return null;
            }
        }

        // (0.25, audit F07) Whether a unit's way out is re-aimed as its withdrawal's trigger fires: the leading ship of a group leaving
        // the battle whose way was plotted with none of ours known to its side (BattleUnit.Blind). A submarine has no such trigger
        // (MissionWriter.Withdrawals: ships only): it sails its own way, at its own speed, as before.
        public static bool ReAims(BattleUnit unit) => unit.Blind && unit.Kind == BattleUnitKind.Ship && unit.Path != null && unit.Loop == null;

        // (0.25, audit F07) A blind group's way out from `now` once its side has found one of ours (`found`: the nearest of our ships
        // and submarines on its table, ChargeTarget): straight away from it, out of the battle on deep water (Exit: beyond where it
        // counts as gone from every one of ours as they started, as Plot has it); null: none (it keeps the mission's way). Its
        // side's other finds (aircraft of ours, a weapon on its way, damage from a boat it hasn't found) leave it on its way.
        private static List<GeoPoint> WithdrawFrom(NavGrid nav, BattlePlan plan, BattleUnit unit, GeoPoint now, GeoPoint found)
        {
            List<BattleUnit> oursUnits = plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId).ToList();
            if (oursUnits.Any(u => !u.Tanker))
                oursUnits.RemoveAll(u => u.Tanker);
            List<GeoPoint> ours = oursUnits.Select(u => u.Position).DefaultIfEmpty(plan.Engagement.Point).ToList();
            double away = GeoPoint.DistanceNm(found, now) < 0.1 ? GeoPoint.BearingDeg(found, unit.Position) : GeoPoint.BearingDeg(found, now);
            int depth = unit.Kind == BattleUnitKind.Submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
            List<GeoPoint> exit = Exit(nav, now, away, ExitNeed(ours, unit.Position), ours, depth);
            return exit == null || exit.Count < 2 ? null : exit.Skip(1).ToList();
        }

        // (0.25, Battle AI overhaul, package A) The battle AI's way out of the battle from `from` (Core/BattleAI/BattleRoutes): along
        // `bearing` (turned for one, ExitTurns) to open water at `depth` beyond where it counts as gone from every one of `threats` (the
        // enemy as its side knows it: ExitNeed, as Plot's way out from ours), on deep water all the way (Exit). The points after `from`;
        // null: none, or no threat to measure from.
        public static List<GeoPoint> WayOut(NavGrid nav, GeoPoint from, double bearing, List<GeoPoint> threats, int depth = NavGrid.OpenWaterDepthM)
        {
            if (threats == null || threats.Count == 0)
                return null;
            List<GeoPoint> exit = Exit(nav, from, bearing, ExitNeed(threats, from), threats, depth);
            return exit == null || exit.Count < 2 ? null : exit.Skip(1).ToList();
        }

        // (0.23: blockade and hunt groups charge what they detect) Where a charge from `now` goes as its trigger fires: the
        // nearest of our ships and submarines its side holds a live track on, where its side's picture has it (`tracked`, by tag), not
        // our aircraft, which ships can't catch, nor our defences ashore or fields (as ChargeAt); null: none.
        public static GeoPoint? ChargeTarget(BattlePlan plan, GeoPoint now, IReadOnlyDictionary<string, GeoPoint> tracked) =>
            tracked == null ? (GeoPoint?)null
                : plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)
                                        && tracked.ContainsKey(u.Tag))
                    .Select(u => (GeoPoint?)tracked[u.Tag]).OrderBy(p => GeoPoint.DistanceNm(p.Value, now)).FirstOrDefault();
    }
}
