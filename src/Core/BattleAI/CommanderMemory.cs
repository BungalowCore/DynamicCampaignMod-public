using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package A) What a side's commander keeps from one look to the next, for one battle (the Game layer holds
    // it while the battle lasts; nothing of it goes into the campaign's state or saves): each group's posture and since when, its target
    // and where that was last seen, what it was last ordered (so that an order is given again only when it changes), and the groups it
    // has sent at the other side (BattleExit's InTheFight counts them in the fight: Readback.Engaged).
    internal sealed class CommanderMemory
    {
        public readonly Dictionary<int, GroupMemory> Groups = new Dictionary<int, GroupMemory>();
        public readonly HashSet<int> Engaged = new HashSet<int>();
        // (Package B) Its salvos by target (ContactPicture.Key): one massing (its fire held for its shooters still closing) or committed
        // (fired or timed, until its result is looked at); and how many salvos each target has had in the battle.
        public readonly Dictionary<string, TargetSalvo> Salvos = new Dictionary<string, TargetSalvo>();
        public readonly Dictionary<string, int> SalvoCount = new Dictionary<string, int>();
        // The threat each shooter was last turned on, before its group's target (logged once a change).
        public readonly Dictionary<string, string> TurnedOn = new Dictionary<string, string>();
        // (Package C) Its air operations (AirCommander).
        public readonly AirMemory Air = new AirMemory();
        // (Package D) Its submarines, by tag (SubCommander), and its hunts (AswCommander).
        public readonly Dictionary<string, SubMemory> Subs = new Dictionary<string, SubMemory>();
        public readonly AswMemory Asw = new AswMemory();
        // (Package H) Its side plan (SidePlan): the priority target, the main effort, each group's role, its pairs.
        public readonly SideMemory Side = new SideMemory();
        // ((Package I) Its ships sent home damaged and their escorts, by tag (Detachments); its damaged ships already told of (kept with their
        // group: one line each); off: its lever failed (the Game layer's), no ship sent home any more.)
        public readonly Dictionary<string, DetachedShip> Detached = new Dictionary<string, DetachedShip>();
        public readonly HashSet<string> DetachTold = new HashSet<string>();
        public bool DetachOff;
        // ((Package K) Its ships' own jammers as last ordered, by tag (ElectronicWarfare.ShipJams); the last battle minute each group's
        // ships took a jamming strobe (its radars kept on JammedMinutes after: no flicker under a jammer's sweeps).)
        public readonly Dictionary<string, ShipJamMemory> ShipJams = new Dictionary<string, ShipJamMemory>();
        public readonly Dictionary<int, double> JammedAt = new Dictionary<int, double>();
        // ((Allied battle AI, package 3) The player's requests its groups took, by group (AllyRequests: here and never on a BattleUnit,
        // so that nothing of them reaches the plan, BattleExit or the auto-resolve; only the allied commander's memory has any), and his
        // Career flagship in the battle, her tag and her group (AllyRequests.FlagshipOf: the ship a group asked to join him closes on;
        // null: none).)
        public readonly Dictionary<int, AllyRequest> Requests = new Dictionary<int, AllyRequest>();
        public string PlayerFlagship;
        public int PlayerFlagshipGroup;

        public SubMemory SubOf(string tag)
        {
            if (!Subs.TryGetValue(tag, out SubMemory memory))
                Subs[tag] = memory = new SubMemory();
            return memory;
        }

        public GroupMemory Of(int groupId)
        {
            if (!Groups.TryGetValue(groupId, out GroupMemory memory))
                Groups[groupId] = memory = new GroupMemory();
            return memory;
        }

        // (Package B) A committed salvo's shooter has fired its part (`fired`), or can't: no longer holding its fire for it. (A salvo
        // none of whose shooters fired, all of them done, is given up at once, its target no longer held: true then.)
        public bool Launched(string targetKey, string shooterTag, bool fired = true)
        {
            if (targetKey == null || !Salvos.TryGetValue(targetKey, out TargetSalvo salvo))
                return false;
            salvo.Shooters.Remove(shooterTag);
            if (fired)
                salvo.Fired.Add(shooterTag);
            // ((Package L3) A submarine's part not fired: no datum to clear, no result to wait for.)
            else if (salvo.Phase == SalvoPhase.Committed && Subs.TryGetValue(shooterTag, out SubMemory boat) && boat.MissileAssessAt > double.NegativeInfinity)
            {
                boat.Refused();
                boat.MissileAssessAt = double.NegativeInfinity;
            }
            if (salvo.Phase != SalvoPhase.Committed || salvo.Shooters.Count > 0 || salvo.Fired.Count > 0)
                return false;
            Salvos.Remove(targetKey);
            return true;
        }
    }

    // (Package B) Massing: its fire held at the target (and its shooters' anti-ship fire at any ship) while shooters still closing come
    // into range; Committed: a salvo timed (its shooters hold their fire until each fires its part), then in flight until its result is
    // looked at (SalvoPlanner: the doctrine's AssessMinutes after its arrival); the game's own single shots held at the target throughout.
    internal enum SalvoPhase
    {
        Massing,
        Committed,
    }

    internal sealed class TargetSalvo
    {
        public SalvoPhase Phase;
        public string TargetName;
        // The doctrine it was planned by (its AssessMinutes, MassHoldMinutes).
        public Doctrine Doctrine;
        // Since when it masses or was committed; when the committed salvo arrives (battle minutes).
        public double Since, ArrivalMinutes;
        // The shooters holding their fire for it (massing: those ready and those closing; committed: those yet to fire their part).
        public readonly HashSet<string> Shooters = new HashSet<string>();
        // The shooters that fired their part of it (each keeps its reserve for the re-strike: SalvoPlanner.Usable).
        public readonly HashSet<string> Fired = new HashSet<string>();
        // What the last massing line said (logged again only when it changes): rounds ready, rounds closing.
        public int Ready, Coming;
    }

    // (Package C) What the air operations commander keeps from one look to the next, for one battle: its strikes by number (and how many
    // it has made), when each target's last strike ended (its re-strike waits RestrikeMinutes), when its side last held a live track on
    // the enemy's ships and when its last search went out (and how many have, for the fan of their bearings), each deck's CAP as last
    // set, its fighters' intercepts and its escorts' engagements (a pair's leader -> the target), the targets it said it waits on.
    internal sealed class AirMemory
    {
        public readonly Dictionary<int, StrikeMemory> Strikes = new Dictionary<int, StrikeMemory>();
        // ((Reports #9 and #22) Where each campaign raid stands: RaidWatch.)
        public readonly Dictionary<string, RaidMemory> Raids = new Dictionary<string, RaidMemory>();
        public int StrikeCount;
        public readonly Dictionary<string, double> LastStrikeOn = new Dictionary<string, double>();
        public double? LastLive;
        public double LastScoutAt = double.NegativeInfinity;
        public int Searches;
        public readonly Dictionary<string, (double? Bearing, double RadiusNm)> Caps = new Dictionary<string, (double?, double)>();
        public readonly Dictionary<string, string> Intercepts = new Dictionary<string, string>();
        public readonly Dictionary<string, string> EscortsOn = new Dictionary<string, string>();
        public readonly HashSet<string> WaitTold = new HashSet<string>();
        // ((Package L6) The submarines that held their missiles for one of its strikes, by tag: the strike and its target (SalvoPlanner:
        // they join its salvo late rather than not at all; released, with why when left out, once its target's salvo is planned).
        public readonly Dictionary<string, (int Strike, string TargetKey)> BoatsHeld = new Dictionary<string, (int, string)>();
        // ((Package E) Each deck's CAP split axis as last ordered (null: none; AirCommander.CapAxes).)
        public readonly Dictionary<string, double?> CapSplits = new Dictionary<string, double?>();
        // ((Package L2) Each deck's AEW and patrol stations' axes as last ordered (null: the CAP's; AirCommander.RoleAxes); the fighters sent
        // to identify an unknown air contact, by pair (its key), and the search aircraft sent to identify or shadow a ship, by key: the
        // contact's key (AirCommander.Identify).)
        public readonly Dictionary<string, (double? Aew, double? Mpa)> RoleAxes = new Dictionary<string, (double?, double?)>();
        // ((Package L5) The decks whose patrol axis last ordered was "ahead along its course" (its hysteresis: AirCommander.Caps).)
        public readonly HashSet<string> MpaAhead = new HashSet<string>();
        // ((Package L5) Each SEAD group's ARM kinematic reach told (once a group: SeadPlanner.Plan), by strike and emitter.)
        public readonly HashSet<string> SeadReachTold = new HashSet<string>();
        public readonly Dictionary<string, (string Target, double Since)> Identifying = new Dictionary<string, (string, double)>();
        public readonly Dictionary<string, (string Target, double Since)> Investigating = new Dictionary<string, (string, double)>();
        public readonly Dictionary<string, GeoPoint> Shadowing = new Dictionary<string, GeoPoint>();
        // ((Package L2) Each group's last helicopter put out for over-the-horizon targeting (AirCommander.OthHelos): when, for which target, from
        // which deck, of which type (one up at a time a group; the salvo's wait keyed on its target: SalvoPlanner.OthWaiting).)
        public readonly Dictionary<int, (double At, string Target, string DeckTag, string Type)> Oth = new Dictionary<int, (double, string, string, string)>();
        // ((Package F, the carrier ops commander: DeckCommander) The battle minute each of its aircraft was first seen up (a relief is on
        // station once up its transit's time); those it recalled, relieved or after a raid (each once); the last minute a raid was held;
        // its scouts (by key: what each is, where it was, fleeing or not, replaced or not); each deck's plan as last logged.)
        public readonly Dictionary<string, double> FirstSeen = new Dictionary<string, double>();
        public readonly HashSet<string> Recalled = new HashSet<string>();
        // ((Package J) The other side's fields its table has held aircraft over in this battle: known in use.)
        public readonly HashSet<string> FieldsInUse = new HashSet<string>();
        public double RaidAt = double.NegativeInfinity;
        public readonly Dictionary<string, ScoutMemory> Scouts = new Dictionary<string, ScoutMemory>();
        public readonly Dictionary<string, string> DeckTold = new Dictionary<string, string>();
        // (Each deck's loadout mix kept readied as last told (its types and loadouts, not their counts).)
        public readonly Dictionary<string, string> DeckReadyTold = new Dictionary<string, string>();
        // ((Package K) Its scouts' radars as last ordered, by key (ElectronicWarfare.Scouts).)
        public readonly Dictionary<string, ScoutRadarMemory> ScoutRadars = new Dictionary<string, ScoutRadarMemory>();
        // ((Package L4) Its aircraft up at the last look (where, a fighter or not: CapEngagement.NoteLosses); the no-fly rings its fighters'
        // losses made, by the enemy force's or site's key (nm); whether its CAP's refusals were given last look (to clear them once).)
        public readonly Dictionary<string, (GeoPoint At, bool Fighter)> FightersSeen = new Dictionary<string, (GeoPoint, bool)>();
        public readonly Dictionary<string, double> NoFly = new Dictionary<string, double>();
        public bool CapRefusing;

        // Its strikes not over (nor called back).
        public IEnumerable<StrikeMemory> Active => Strikes.Values.Where(s => !s.Ended);
    }

    // (Package C) One of its strikes: its target, when it was ordered, its decks, how many strikers and escorts it sent, whether it was
    // called back or is over, where its escorts were last sent, whether they were sent home.
    internal sealed class StrikeMemory
    {
        public int Number;
        public string TargetKey, TargetName, Loadout;
        public double Since;
        public readonly List<string> Decks = new List<string>();
        public int Strikers, Escorts;
        // (Its loadout's minutes to ready, the longest of its types' (the catalogue's ReadyUpMinutes): with
        // AirCommander.FormUpGraceMinutes, how long it may take to be on its way.)
        public double ReadyUpMinutes = 30;
        // (Its launch progress as last seen (its attack aircraft up, its launches still to come) and the battle
        // minute it last moved: it is called back only after FormUpGraceMinutes with none, not from its order (a big strike from one field
        // launches one aircraft after another for a long time).)
        public int SeenAircraft, SeenToLaunch = -1;
        public double ProgressAt = double.NegativeInfinity;
        public bool Missile, Aborted, Ended, EscortsHome;
        // ((Package L5) Its missiles fired at its target's datum (a poor track at its launch range: AirCommander.Settle), once.)
        public bool DatumFired;
        // ((Allied battle AI, package 2) A missile strike on a ship: its anti-ship missiles as it was
        // planned (AirCommander.Package.AntiShip), for the radius it keeps clear of its friends on its way (AirCommander.RoundsOf).)
        public readonly List<WeaponPicture> Weapons = new List<WeaponPicture>();
        public GeoPoint? EscortAim;
        // Its escorts sent home (each once).
        public readonly HashSet<string> EscortsSent = new HashSet<string>();
        // Seen in the side's picture (the Game layer made it): one never seen after its order's look is taken as not made.
        public bool Seen;
        // ((1.0.1 intentions) Its attack made: seen in its run, or retreating after it (not called back), or fired at its
        // datum (AirCommander.Settle); its settle note says "over" only then, "over, no attack made" otherwise (EnemyIntentions tells only those).
        // (Retreating counts only once its attack state was seen first (AttackSeen: the game's MissileAttack or BombingRun,
        // or its run): the game's own Retreat before it is no attack. Told once as it turns true, "makes its run", so a battle left before
        // the strike is over still tells it.)
        public bool Attacked, AttackSeen;
        // ((Package J) On one of the other side's fields (FieldStrikes); its SEAD shooters by emitter (SeadPlanner), those sent home (each once).)
        public bool Field;
        public double? ArrivalMinutes;
        public readonly List<SeadMemory> Sead = new List<SeadMemory>();
        public readonly HashSet<string> SeadSent = new HashSet<string>();
        // ((Package K) Its stand-off jammers (ElectronicWarfare; null: none planned).)
        public JamMemory Jam;
    }

    // ((Package J, SEAD) One emitter's anti-radiation shooters of a strike: their ARM, how many launched, where they were last sent to hold,
    // whether they have fired (and when), whether the emitter's silence at their shot has been told.)
    internal sealed class SeadMemory
    {
        public string EmitterKey, EmitterName, Ammo, Type;
        public int Count, Rounds;
        public double RangeNm, SpeedKn, SamReachNm;
        public GeoPoint? HoldAt;
        public readonly HashSet<string> Keys = new HashSet<string>();
        public bool Fired, SilentTold;
        public double FiredAt = double.NegativeInfinity;
        // (Its shots the Game layer could not give (the radar silent at the minute, the game taking no task):
        // planned again, SeadPlanner.MaxRetries at most.)
        public int Retries;
    }

    internal sealed class GroupMemory
    {
        // Its posture (null: not looked at yet) and the battle minute it took it (a posture of its plan's, never the commander's: long
        // ago, so that the first reaction isn't held by the dwell).
        public Posture? Posture;
        public double Since = double.NegativeInfinity;
        // Leaving for good (damage, missiles spent, or a group with no business fighting that knows of us): it never turns back.
        public bool Final;
        // Its target (ContactPicture.Key), and where and when (battle minutes) that was last seen.
        public string TargetKey;
        public GeoPoint? TargetAt;
        public double TargetSeen;
        // What it was last ordered: the point it was sent to (a way out: the bearing it left on), its telegraph, its radars (null: left
        // to the game), and the leader the orders went to (a new leader, its predecessor sunk, is given them again).
        public GeoPoint? Aim;
        public double? AwayDeg;
        public int? Telegraph;
        public Emcon? Emcon;
        public string LeaderTag;
        // The battle minute its last way out was ordered (a leader left with neither way nor course is given it again: WithdrawRetryMinutes).
        // ((Package E) Its last way to a point too: one the routing keeps dropping is given again no oftener.)
        public double Ordered = double.NegativeInfinity;
        // ((Package D) Its active sonars as last ordered on a hunt: true, on; null or false, the game's own.)
        public bool? Sonar;
        // ((Package E) The defensive helm: the course it holds against missiles seen coming (null: none), and for which leader; the decoy:
        // its radiating picket (null: none), the threat bearing and distance it was sent out on and when; dashing (the missile-boat dash
        // under way).)
        public double? DefendCourseDeg;
        public string DefendLeader;
        // ((Package E) Its last defensive turn refused by the Game layer (its leader busy: the keel watch, a
        // torpedo evasion, the player): given again at the next look, whatever the bearing.)
        public bool DefendRefused;
        public string DecoyTag;
        public double DecoyBearingDeg, DecoyNm, DecoyAt = double.NegativeInfinity;
        public bool Dashing;
        // ((Package J) Its wait for darkness told (once).)
        public bool NightWaitTold;
        // ((Package H, threat-axis formations: ThreatStations) Its escorts' stations as last ordered (null: the formation's own): the slots,
        // the air and submarine axes they were set on, when, for which leader, its ships and their jobs (StationKey).)
        public List<StationSlot> Stations;
        public double? StationAirDeg, StationSubDeg;
        public double StationAt = double.NegativeInfinity;
        public string StationLeader, StationKey;
        // ((Package I) The factor on its thresholds last logged (CampaignValue.Risk; 1 until one is weighed): logged again once it changes
        // by CampaignValue.LogStep. The damaged carrier or landing ship it covers home (Detachments: the whole group leaves with it; null:
        // none).)
        public double Risk = 1;
        public string Covers;
        // ((Package I) Its lead handed to this ship by a cripple sent home (Detachments): once it leads, its group is sent back on its plan's
        // way or hold under it (BattleCommander.Carry; its mission hold handed over too: BattleSession.HandOverHolds).)
        public string HandedTo;
        // ((Package L2) A landing or a convoy held out of reach of a strong enemy since this battle minute (null: pressing on).)
        public double? HeldOffSince;
        // ((Package L2) A landing turned home for good, why (null: not): its campaign task told after the battle
        // (BattleExit.Readback.TurnedBack).)
        public string TurnedHome;
        // (Since when it has been clear of what held it off (null: not clear, or not held off): the hold-off clock let go
        // only after BattleCommander.HeldClearMinutes clear; the report whose reach it is sailing round (its mover id, null: none) and on
        // which side (+1/-1 of its bearing to it: BattleCommander.Detour).)
        public double? HeldClearSince;
        public int? DetourOf;
        public double DetourSide = 1;
    }

    // ((Package I, damaged ships: Detachments) A ship sent home out of its group: the cripple, or its escort; the pair's other ship; the
    // group it came from. Confirmed: the Game layer has formed the pair (its own formation, its way home): from then on it is out of its
    // group's picture (Detachments.Exclude), no order of the group's reaching it. Ordered: the battle minute it was last ordered (an order
    // not yet carried out is given again every Detachments.RetryMinutes). Returning: an escort ordered back to its group (out of the
    // memory once the Game layer has it in its group's formation again).
    internal sealed class DetachedShip
    {
        public string Tag, Name, PartnerTag;
        public int GroupId;
        public bool Cripple, Confirmed, Returning;
        public double Ordered = double.NegativeInfinity;
        // (The orders given for it so far (Detachments.MaxTries).)
        public int Tries;
    }
}
