using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package A) A surface group's posture (BattleCommander):
    // - Transit: on its plan's way (in transit, or leaving the battle unhurried before its side knows of us);
    // - Hold: on its plan's loop (on station, an escort with its convoy); also an attacking group's search box (Search with no target);
    // - Search: an attacking group on its plan's way and box; or, a target lost, at the target's last place;
    // - Close: to its own weapons' range of a target;
    // - StandOff: outside a stronger enemy's reach while its own missiles still reach it, else opening the range;
    // - Shadow: a contact kept within its sensors' range (to identify it; the Soviet tattletale);
    // - Withdraw: out of the battle at flank speed (odds, damage, missiles spent, or a group with no business fighting that knows of us).
    internal enum Posture
    {
        Transit,
        Hold,
        Search,
        Close,
        StandOff,
        Shadow,
        Withdraw,
        // ((Package D) Hunt: an ASW group sent to a submarine's datum by the ASW commander (AswCommander), its active sonars on near it.)
        Hunt,
    }

    // (Package A) What the commander orders a group: plain records the Game layer applies through the game's own levers
    // (BattleSession.Commander), each to the group's formation leader (its escorts keep their stations). Package A's: a way to a point,
    // a way out, back to its plan's hold or way, a course, a telegraph, its radars, and the decision itself (for the log and the take-
    // over). Packages B-D add theirs (Engage, Launch, Strike, Cap, Hunt) as further subclasses: the applier switches on the type.
    internal abstract class CommandOrder
    {
        public int GroupId;
        public string GroupName;
        // Why, as the decision log has it.
        public string Reason;

        public abstract string Describe();
    }

    // The decision: a group's posture changed (the decision log's line).
    internal sealed class PostureOrder : CommandOrder
    {
        public Posture From, To;
        public string Doctrine;

        public override string Describe() => $"{GroupName} ({Doctrine}): {From} -> {To}, {Reason}";
    }

    // To `To` at `Telegraph`; Way: its way there on deep water (BattleRoutes; null until routed).
    internal sealed class MoveOrder : CommandOrder
    {
        public GeoPoint To;
        public int Telegraph;
        public List<GeoPoint> Way;

        public override string Describe() => $"{GroupName}: to {To} at telegraph {Telegraph}{WayText(Way)} ({Reason})";

        internal static string WayText(List<GeoPoint> way) => way == null ? "" : $", {way.Count} points";
    }

    // Out of the battle at `Telegraph`: away from `Threats` (their middle), or home (`Home`, a doctrine that falls back toward its
    // coast); Way: on deep water (BattleRoutes), out to where it counts as gone (BattleOrders.WayOut).
    internal sealed class WithdrawOrder : CommandOrder
    {
        public List<GeoPoint> Threats = new List<GeoPoint>();
        public GeoPoint? Home;
        // Its side's nearest port, whatever its doctrine: where it goes with nothing to run from and no way out of
        // its plan's.
        public GeoPoint? Port;
        // Where its plan's way out ends (none known to run from: it sails that).
        public GeoPoint? ExitAt;
        public int Telegraph;
        public List<GeoPoint> Way;

        public override string Describe() => $"{GroupName}: withdraws at telegraph {Telegraph}{MoveOrder.WayText(Way)} ({Reason})";
    }

    // Back to its plan: to where it holds and round its loop (`Loop` set; one point: there), or on to where its way out ends (`ExitAt`),
    // at `Telegraph`.
    internal sealed class ReturnOrder : CommandOrder
    {
        public GeoPoint? HoldsAt, ExitAt;
        public List<GeoPoint> Loop = new List<GeoPoint>();
        public int Telegraph;
        public List<GeoPoint> Way;

        public override string Describe() => $"{GroupName}: back to its {(Loop.Count > 0 ? "hold" : "way")} at telegraph {Telegraph}{MoveOrder.WayText(Way)} ({Reason})";
    }

    // A course held (BattleRoutes' fallback for a way out with no deep way: the keel watch keeps a course held off shallows).
    internal sealed class CourseOrder : CommandOrder
    {
        public double CourseDeg;
        public int Telegraph;

        public override string Describe() => $"{GroupName}: course {CourseDeg:000} at telegraph {Telegraph} ({Reason})";
    }

    // Its telegraph alone (its way kept).
    internal sealed class TelegraphOrder : CommandOrder
    {
        public int Telegraph;

        public override string Describe() => $"{GroupName}: telegraph {Telegraph} ({Reason})";
    }

    // (Package A) A group's radars: the game's own (Free: its alert and its formation's sweeps), Silent (the game's
    // forced EMCON, AI._excludeFromAIRadarRoutine and setEMCON, as a mission trigger's Force EMCON: the game breaks it for a weapon its
    // side sees coming), Radiate (air and surface search on, held each look), AirSearch (air search on, held each look).
    internal enum Emcon
    {
        Free,
        Silent,
        Radiate,
        AirSearch,
    }

    // Its radars, every ship of it (the Game layer holds the mode each look: BattleSession.Commander).
    internal sealed class EmconOrder : CommandOrder
    {
        public Emcon Mode;

        public override string Describe() =>
            $"{GroupName}: radars {(Mode == Emcon.Silent ? "silent" : Mode == Emcon.Radiate ? "on" : Mode == Emcon.AirSearch ? "air search on" : "to the game")} ({Reason})";
    }

    // (Package D) A hunting group's active sonars, every ship of it: on near the datum, off once it leaves the hunt (only those the commander
    // turned on).
    internal sealed class SonarOrder : CommandOrder
    {
        public bool Active;

        public override string Describe() => $"{GroupName}: active sonars {(Active ? "on" : "off")} ({Reason})";
    }

    // ((Package E, the defensive helm) The group's leader turned to put the missiles seen coming DefensiveOffBowDeg off its bow (a course
    // held over its way, which it keeps: the Game layer sets the course without taking its waypoints), or (Release) that course let go
    // once none is seen coming: back on its way. Not a move: never held for the next look (Busy: the keel watch's, a torpedo evasion's).
    internal sealed class DefensiveTurnOrder : CommandOrder
    {
        public double CourseDeg, ThreatDeg;
        public bool Release;

        public override string Describe() =>
            Release ? $"{GroupName}: lets go of its defensive course, back on its way ({Reason})"
                : $"{GroupName}: turns to {CourseDeg:000}, the missiles coming from {ThreatDeg:000} off its bow ({Reason})";
    }

    // ((Package E, deception) A carrier group's decoy: its picket escort (PicketTag) stationed DecoyNm out toward the threat on BearingDeg,
    // radiating while the rest are silent; or (not Active) back on its station, its radars as its group's.
    internal sealed class DecoyOrder : CommandOrder
    {
        public string PicketTag, PicketName;
        public double BearingDeg, Nm;
        public bool Active;

        public override string Describe() =>
            Active ? $"{GroupName}: {PicketName} out {Nm:0} nm on {BearingDeg:000} as its radiating picket, the rest silent ({Reason})"
                : $"{GroupName}: {PicketName ?? PicketTag} back on its station, no longer a decoy ({Reason})";
    }

    // (Package B, massed salvos: SalvoPlanner) One shooter's part of a salvo: `Rounds` of `Ammo` from it, its engage task given at
    // `LaunchAtMinutes` (battle minutes) so that its rounds, leaving over `RippleSeconds` once `DelaySeconds` have passed (its launchers'
    // pre-launch delay and reaction, a submarine's rise to launch depth), fly `FlightSeconds` to the target where it will be, `RangeNm`
    // off, and arrive round the salvo's arrival (their middle on it).
    internal sealed class SalvoShot
    {
        public string ShooterTag, ShooterName, Ammo;
        public ShooterKind Kind;
        public int Rounds;
        public double LaunchAtMinutes, DelaySeconds, FlightSeconds, RippleSeconds, RangeNm;
        // Its weapon (its flight profile: the Game layer re-times the shot from where its shooter is, SalvoPlanner.LaunchAt), its shooter's
        // own ReadySeconds, and the battle minute it was planned at (the weapon's reload wait runs down from then).
        public WeaponPicture Weapon;
        public double ShooterReadySeconds, PlannedMinutes;
        // ((Package E, imperfect coordination) Its launch off the plan, in seconds (its doctrine's Doctrine.JitterSeconds; in
        // LaunchAtMinutes and kept when the Game layer re-times it, SalvoPlanner.LaunchAt).)
        public double JitterSeconds;

        // When its first and its last round arrive, and the middle of them (battle minutes).
        public double FirstArrivalMinutes => LaunchAtMinutes + (DelaySeconds + FlightSeconds) / 60;
        public double LastArrivalMinutes => FirstArrivalMinutes + RippleSeconds / 60;
        public double MidArrivalMinutes => FirstArrivalMinutes + RippleSeconds / 120;
    }

    // (Package B) A salvo at one target: its shots (SalvoShot), timed so that every missile arrives at `ArrivalMinutes` (within the
    // doctrine's window), or all fired at once (`Now`: its shooters under attack); `Needed` what would swamp the target's air defence
    // (`Defence`, SalvoPlanner.Defence). Side-level: GroupId -1. The Game layer gives each shot's engage task at its time
    // (BattleSession.Salvo, on the half-second watcher).
    internal sealed class SalvoOrder : CommandOrder
    {
        public string TargetKey, TargetName, Doctrine;
        public int Needed, Rounds, Number;
        public double Defence, ArrivalMinutes;
        public bool Now;
        public readonly List<SalvoShot> Shots = new List<SalvoShot>();
        // (Fire control) Where the target will be at the arrival as its side's track has it (the datum a shot is
        // fired at when the track isn't live at its time); planned on a stale track (Datum: its shots go at the datum); what its doctrine
        // puts on a track gone stale (StaleShare of its rounds, up to StaleMinutes since it was last live; 0: none).
        public GeoPoint Aim;
        public bool Datum;
        public double StaleShare, StaleMinutes;
        // ((Package K) Planned on a track held by ESM alone: every shot, while the track is live, at the datum (the ESM fix, the seekers
        // searching), never an engage task on the target itself.)
        public bool Esm;
        // ((Allied battle AI, package 2: self-defence allowed) A salvo at the attacker of its shooters, let go
        // by the keep-clear rule's self-defence exception (KeepClear.SelfDefence): the Game layer asks the same exception as it gives
        // each shot (BattleSession.SalvoHeldClear). False for every other salvo, and always for an enemy side.
        public bool SelfDefence;

        public SalvoOrder() => GroupId = -1;

        public override string Describe() =>
            $"salvo {Number} ({Doctrine}) on {TargetName}: {Rounds} missile{(Rounds == 1 ? "" : "s")} ({Needed} to swamp its air defence), "
            + string.Join(", ", Shots.Select(s => $"{s.ShooterName} {s.Rounds} {s.Ammo} {(Now ? "now" : $"at {s.LaunchAtMinutes:0.0} min")} ({s.RangeNm:0} nm"
                                                  + (Math.Abs(s.JitterSeconds) >= 1 ? $", {s.JitterSeconds:+0;-0} s off the plan" : "") + ")"))
            + (Now ? $", fired at once, arriving from {Shots.Min(s => s.FirstArrivalMinutes):0.0} to {Shots.Max(s => s.LastArrivalMinutes):0.0} min"
                : $", all arriving at {ArrivalMinutes:0.0} min")
            + $" ({Reason})";
    }

    // (Package B) A line of the salvo planner's for the log: holding fire to mass, a target gone, a salvo's result looked at.
    internal sealed class SalvoNote : CommandOrder
    {
        public string TargetKey, Text;

        public SalvoNote() => GroupId = -1;

        public override string Describe() => Reason == null ? Text : $"{Text} ({Reason})";
    }

    // ((Package I, damaged ships: Detachments) A damaged ship sent home: out of its group's formation, with its escort (EscortTag; null:
    // alone) in a formation of its own, home on deep water at `Telegraph` (Way: BattleRoutes, from `From` to `Home`, else away from
    // `Threats`). NewLeaderTag: the ship that leads its group from now, when the cripple led it (the formation's lead handed over first,
    // its way with it). Not a move of its group's (its group's helm is not taken).
    internal sealed class DetachOrder : CommandOrder
    {
        public string CrippleTag, CrippleName, EscortTag, EscortName, NewLeaderTag;
        public GeoPoint From;
        public GeoPoint? Home;
        public List<GeoPoint> Threats = new List<GeoPoint>();
        public int Telegraph;
        public List<GeoPoint> Way;

        public override string Describe() =>
            $"{GroupName}: {CrippleName} sent home{(EscortTag == null ? " alone" : $" with {EscortName}")} at telegraph {Telegraph}{MoveOrder.WayText(Way)} ({Reason})";
    }

    // ((Package I) A damaged ship's escort back to its group: into its group's formation again (LeaderTag's), whose station-keeping sails
    // it back.)
    internal sealed class RejoinOrder : CommandOrder
    {
        public string EscortTag, EscortName, LeaderTag;

        public override string Describe() => $"{GroupName}: {EscortName} back to its group ({Reason})";
    }

    // ((Package I) A line for the log alone: a group's thresholds weighed by its value, a damaged ship kept with its group.)
    internal sealed class GroupNote : CommandOrder
    {
        public override string Describe() => $"{GroupName}: {Reason}";
    }

    internal static class CommandOrders
    {
        // The orders that move a group (a way or a course): the Game layer takes its helm from the mission's triggers then.
        public static bool Moves(CommandOrder order) => order is MoveOrder || order is WithdrawOrder || order is ReturnOrder || order is CourseOrder;

        public static IEnumerable<CommandOrder> Of(IEnumerable<CommandOrder> orders, int groupId) => orders.Where(o => o.GroupId == groupId);
    }
}
