using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // What fires a salvo's missiles: a surface ship, a submarine (an SSGN in the battle, package B), an aircraft (package C's strikes).
    internal enum ShooterKind
    {
        Ship,
        Submarine,
        Aircraft,
    }

    // (0.25, Battle AI overhaul, package B) One shooter as the salvo planner weighs it: where it fires from, its anti-ship missiles with
    // rounds left (each weapon's own delay in it: its launchers', a submarine's rise to launch depth), whether a missile is seen coming at
    // it (its group), the seconds before it can start launching beyond that (ReadySeconds: 0 for ships and submarines; packages C and D's
    // to set), whether it may fire at all now (a hunted submarine may not: AI.SafeToFireCruiseMissile), its
    // group's own target (the commander's choice, package A: it fires at that one when it reaches it), and, when it is still closing on
    // `ClosingOn`, in how many minutes it will be in range of it (a ship in its group's Close posture). The hooks for packages C and D:
    // an aircraft package flying to its launch point (ClosingMinutes: its time there; Position: its launch point) or a submarine on its
    // own approach is passed in as one more shooter (SalvoPlanner.Plan's `extra`), and joins the same time-on-target plan.
    internal sealed class SalvoShooter
    {
        public string Tag, Name, Nation;
        public int? GroupId;
        public ShooterKind Kind;
        public GeoPoint Position;
        public readonly List<WeaponPicture> Weapons = new List<WeaponPicture>();
        public bool UnderAttack, MayFire = true;
        // ((Package L6) Why it may not fire (the game's test's part), for the log.)
        public string MayFireWhy;
        // (Set by packages C and D's shooters; 0 for package B's.)
        public double ReadySeconds { get; set; }
        public string Target, ClosingOn;
        public double? ClosingMinutes;
    }

    // (0.25, Battle AI overhaul, package B: massed coordinated strikes; the salvo planner: missiles
    // needed to swamp a target from its AAW (doctrine factor), shooters in range, launch times so the missiles arrive together (missile
    // speeds from the game's ammunition data); InsertEngageTask with salvo sizes; hold fire to mass (doctrine) unless under attack)
    // The game fires its AI's anti-ship missiles one at a time (AI.AutoAttackSalvoSize is 1 for them) until it reckons the target saturated
    // (AI.CheckIfAlreadyHandled): no massed salvo, no time on target. At each look of the commander (after BattleCommander.Plan, its
    // memory shared) the planner gives a side's salvos:
    // 1. Its shooters (Shooters): the ships of its commanded groups that have business fighting (not BattleIntent.Withdraw) and its
    //    submarines in the battle, each with anti-ship missiles left (WeaponKind.AntiShip: not a SAM's surface mode, not a land-attack
    //    missile); a ship whose group closes on a target it doesn't reach yet is "closing" (in range in so many minutes).
    // 2. Its targets: the surface contacts its side has classified (BattleOdds.Targets: its own table's, no cheating), not under a salvo
    //    already, by its doctrine's priority over their distance from its shooters (as BattleCommander's own choice). A shooter goes for
    //    its own group's target when it reaches it (or closes on it), else for the first one it reaches.
    // 3. For each target, what swamps its air defence (Defence: its AAW, its group-mates' within BattleOdds.ClusterNm at half, as the
    //    game's own AI.GroupDefeatsSalvo weighs a group; an unidentified ship as the player's median warship times the doctrine's
    //    UnknownFactor, as BattleOdds) times the doctrine's SalvoFactor, at least its MinSalvo; on a track gone stale (its age up to the
    //    doctrine's SalvoStaleMinutes) only its StaleSalvoShare of that, older ones nothing: a time on target needs fire-control quality.
    //    Each shooter in reach (its missile's range at InRangeShare, to where the target will be when the missile gets there) puts in
    //    what it has but its doctrine's SalvoReserve (nothing kept against a carrier, nor by a group under attack) and what its launchers
    //    can ripple within the doctrine's TotWindowSeconds.
    // 4. Hold or fire: a doctrine that holds its fire to mass (Soviet, Chinese) waits while what is ready is short of the salvo (all of it
    //    at a carrier, AllInOnCarrier) and shooters still closing come into range within MassHoldMinutes of when it began to wait; its
    //    shooters hold their fire meanwhile (the Game layer's hold, BattleSession.Salvo). The others fire when ready, a salvo sized to the
    //    target. Under attack (a missile seen coming at one of its shooters' groups) it fires what is ready now, nothing kept back by the
    //    group under attack, no time on target. Fewer ready than MinSalvo (and than the salvo): it waits for more.
    // 5. Time on target (Schedule): the rounds shared out one by one among the shooters in reach; each shooter's lead (its ReadySeconds,
    //    its launchers' delay, the flight to where the target will be at the arrival, half its ripple) gives its engage task's time, so
    //    that every shooter's missiles arrive round the same moment, the latest leader's task given IssueLeadSeconds after the look.
    // 6. After a salvo, the target is left alone until the doctrine's AssessMinutes after its arrival (the result seen, then a re-strike
    //    if it is still there); a target gone from its side's table (its track dropped: sunk, or lost) frees its shooters for another
    //    at once (Settle). A shooter turns first on a ship threatening it (Threatening), out of any massing; the
    //    flight is the game's leg by leg (Flight); a salvo carries its datum for a stale track (SalvoOrder.Aim, Datum).
    internal static class SalvoPlanner
    {
        // It fires out to InRangeShare of its missile's range (the target's motion, the missile's doglegs); every flight is BoostSeconds
        // longer than its cruise (the boost to it); the latest leader's task is given IssueLeadSeconds after the look (the half-second
        // watcher, the game's HandleEngageTasks); a missile with no speed read flies at DefaultMissileKn (the game's own default, [Guidance]
        // MaxVelocity 540: AmmunitionParameters).
        public const double InRangeShare = 0.95, BoostSeconds = 10, IssueLeadSeconds = 5, DefaultMissileKn = 540;
        // A target's group-mates within BattleOdds.ClusterNm add NeighbourShare of their AAW (the game's AI.GroupDefeatsSalvo: half the
        // missiles to saturate each other ship within 25 nm); a group closing at Ahead Full makes ClosingSpeedShare of its best speed; a
        // target is led along its track up to LeadCapMinutes.
        public const double NeighbourShare = 0.5, ClosingSpeedShare = 0.85, LeadCapMinutes = 30;
        // A ship within SelfDefenceNm of a shooter threatens it whatever its reach (Threatening).
        public const double SelfDefenceNm = 20;

        // `picture`'s side's salvo orders at this look (SalvoOrder, and SalvoNote lines for the log), its salvos kept in `memory` (shared
        // with BattleCommander: its groups' targets and postures). `doctrine` null: by its shooters' nation (the one with most missiles).
        // `extra`: shooters of packages C and D. `canHold` false: the Game layer can't hold the game's own fire (its lever missing), so
        // no doctrine waits to mass (its shooters would dribble meanwhile).
        public static IReadOnlyList<CommandOrder> Plan(BattlePicture picture, CommanderMemory memory, Doctrine doctrine = null,
            IEnumerable<SalvoShooter> extra = null, bool canHold = true)
        {
            var orders = new List<CommandOrder>();
            double now = picture.Minutes;
            List<SalvoShooter> shooters = Shooters(picture, memory).Concat(extra ?? Enumerable.Empty<SalvoShooter>()).ToList();
            Doctrine side = doctrine ?? DoctrineOf(shooters, Doctrine.Of(picture.Groups.FirstOrDefault(g => g.Commanded)?.Nation));
            Settle(picture, memory, side, orders);
            // (A shooter still to fire its part of a committed salvo is that salvo's.)
            var used = new HashSet<string>(memory.Salvos.Values.Where(s => s.Phase == SalvoPhase.Committed).SelectMany(s => s.Shooters));
            List<ContactPicture> targets = BattleOdds.Targets(picture, side)
                .Where(c => !(memory.Salvos.TryGetValue(c.Key, out TargetSalvo s) && s.Phase == SalvoPhase.Committed)).ToList();
            var visited = new HashSet<string>();
            if (shooters.Count > 0)
            {
                var reserved = new Dictionary<string, string>();
                foreach (SalvoShooter s in shooters)
                    if (s.Target != null && targets.FirstOrDefault(c => c.Key == s.Target) is ContactPicture own && (s.ClosingOn == own.Key || WeaponFor(s, own) != null))
                        reserved[s.Tag] = own.Key;
                // ((Never held against what threatens it) A shooter that reaches a ship threatening it closely (PullsOut:
                // within SelfDefenceNm, or an identified ship whose own weapons reach it) turns on the nearest such first, out of any
                // massing for its group's target.)
                // ((Package C) Never an aircraft strike: its run is at its own target, the game's AirStrike's.)
                foreach (SalvoShooter s in shooters.Where(s => !used.Contains(s.Tag) && s.MayFire && s.Kind != ShooterKind.Aircraft))
                {
                    Doctrine own = doctrine ?? DoctrineOf(new[] { s }, side);
                    ContactPicture threat = Threatening(picture, own, s).Where(c => c.Key != s.Target && targets.Contains(c) && PullsOut(s, c) && WeaponFor(s, c) != null)
                        .OrderBy(c => GeoPoint.DistanceNm(s.Position, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
                    if (threat == null)
                    {
                        memory.TurnedOn.Remove(s.Tag);
                        continue;
                    }
                    reserved[s.Tag] = threat.Key;
                    // (Logged when it turns from a target of its group's own; one with none simply goes for it first.)
                    if (s.Target != null && (!memory.TurnedOn.TryGetValue(s.Tag, out string was) || was != threat.Key))
                        orders.Add(new SalvoNote
                        {
                            TargetKey = threat.Key,
                            Text = $"{s.Name} turns on {NameOf(threat)} first, {GeoPoint.DistanceNm(s.Position, threat.Position):0} nm off and able to reach it"
                                   + (s.Target != null && memory.Salvos.TryGetValue(s.Target, out TargetSalvo massing) && massing.Phase == SalvoPhase.Massing ? $", out of the massing on {massing.TargetName}" : ""),
                        });
                    memory.TurnedOn[s.Tag] = threat.Key;
                }
                foreach (ContactPicture target in targets.OrderByDescending(c => Score(picture, side, c, shooters)).ThenBy(c => c.Key, StringComparer.Ordinal))
                {
                    visited.Add(target.Key);
                    // ((Package L5; the fifth test: strike 1, ordered on the Kirov, re-planned as the shooter of a new salvo on the
                    // Sovremennyy, the Krivak and the Udaloy at 30, 31 and 32 min) An aircraft strike is a shooter of its own target's salvo
                    // alone: once that salvo is committed its target is out of `targets` (no reservation made), and its shot, given at once,
                    // leaves the salvo's Shooters (Launched), so nothing else kept it from every other target.)
                    List<SalvoShooter> eligible = shooters.Where(s => !used.Contains(s.Tag) && s.MayFire && (s.Kind != ShooterKind.Aircraft || s.Target == target.Key)
                                                                      && (!reserved.TryGetValue(s.Tag, out string mine) || mine == target.Key)).ToList();
                    PlanAt(picture, memory, doctrine, side, target, eligible, used, canHold, orders);
                }
            }
            // (Massing at a target no longer weighed: its track gone stale past the doctrine's StaleMinutes, or no shooter left.)
            foreach (var entry in memory.Salvos.Where(e => e.Value.Phase == SalvoPhase.Massing && !visited.Contains(e.Key)).ToList())
            {
                memory.Salvos.Remove(entry.Key);
                orders.Add(new SalvoNote { TargetKey = entry.Key, Text = $"gives up massing on {entry.Value.TargetName}: no longer a target it can fire at" });
            }
            ReleaseHeldBoats(picture, memory, shooters, orders);
            return orders;
        }

        // ((Package L6; the sixth test: the SSN "holds its missiles on the Kirov-class for strike 1" at 1 min, then nothing more said of it)
        // The boats that held for a strike let go once its target's salvo is planned (with them, or why not: not safe to fire by the game's
        // own test, out of reach, ...) or the strike is called back or over; free for their own salvos from then.
        private static void ReleaseHeldBoats(BattlePicture picture, CommanderMemory memory, List<SalvoShooter> shooters, List<CommandOrder> orders)
        {
            foreach (var entry in memory.Air.BoatsHeld.ToList())
            {
                string tag = entry.Key, key = entry.Value.TargetKey;
                int number = entry.Value.Strike;
                bool over = !memory.Air.Strikes.TryGetValue(number, out StrikeMemory strike) || strike.Ended || strike.Aborted;
                memory.Salvos.TryGetValue(key, out TargetSalvo salvo);
                bool planned = salvo != null && salvo.Phase == SalvoPhase.Committed;
                if (!over && !planned)
                    continue;
                memory.Air.BoatsHeld.Remove(tag);
                if (planned && (salvo.Shooters.Contains(tag) || salvo.Fired.Contains(tag)) || orders.OfType<SalvoOrder>().Any(o => o.Shots.Any(s => s.ShooterTag == tag)))
                    continue;
                SalvoShooter boat = shooters.FirstOrDefault(s => s.Tag == tag);
                string boatName = boat?.Name ?? picture.Submarines.FirstOrDefault(u => u.Tag == tag)?.Name ?? tag;
                if (over)
                {
                    orders.Add(new SalvoNote { TargetKey = key, Text = $"{boatName} no longer holds its missiles: strike {number} called back or over; free for its own salvos" });
                    continue;
                }
                ContactPicture target = picture.Contacts.FirstOrDefault(c => c.Key == key);
                string name = target != null ? NameOf(target) : salvo.TargetName;
                string why = boat == null ? "it can't fire now (clearing its datum, leaving, or its last salvo's result not yet looked at)"
                    : !boat.MayFire ? $"not safe to fire by the game's own test ({boat.MayFireWhy ?? "hunted, a torpedo on it, or an enemy within 15 nm"})"
                    : memory.TurnedOn.ContainsKey(tag) ? "turned on a ship threatening it"
                    : target == null ? $"{name} gone from its side's plot"
                    : WeaponFor(boat, target) == null ? $"out of its missiles' reach of {name} ({GeoPoint.DistanceNm(boat.Position, target.Position):0} nm off)"
                    : orders.OfType<SalvoOrder>().FirstOrDefault(o => o.TargetKey == key) is SalvoOrder enough && enough.Rounds >= enough.Needed
                        ? $"not needed, the salvo's {enough.Rounds} missiles enough to swamp its air defence ({enough.Needed})"
                    : "its missiles not ready";
                orders.Add(new SalvoNote { TargetKey = key, Text = $"{boatName} left out of strike {number}'s salvo on {name}: {why}; free for its own salvos" });
            }
        }

        // (6.) Its salvos' targets gone from its table: its shooters free at once. (What its side knows, not the truth:
        // the picture's contacts are its own plotting table's tracks, and the game drops a track from it when it ends, and a destroyed
        // unit's from every table (PlottingTable.Update, DeleteVehicleForObject); so it can't tell a sinking from a track lost, and says
        // neither.) A committed salvo's result looked at (AssessMinutes after its arrival): the target may be struck again.
        private static void Settle(BattlePicture picture, CommanderMemory memory, Doctrine side, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            foreach (var entry in memory.Salvos.ToList())
            {
                TargetSalvo salvo = entry.Value;
                Doctrine d = salvo.Doctrine ?? side;
                if (!picture.Contacts.Any(c => c.Key == entry.Key))
                {
                    memory.Salvos.Remove(entry.Key);
                    orders.Add(new SalvoNote
                    {
                        TargetKey = entry.Key,
                        Text = $"{salvo.TargetName} gone from its side's plot (its track dropped: sunk, or lost){(salvo.Phase == SalvoPhase.Massing ? ": its massing given up" : "")}; its shooters re-target",
                    });
                }
                else if (salvo.Phase == SalvoPhase.Committed && now >= salvo.ArrivalMinutes + d.AssessMinutes - 1e-9)
                {
                    memory.Salvos.Remove(entry.Key);
                    orders.Add(new SalvoNote
                    {
                        TargetKey = entry.Key,
                        Text = $"the salvo on {salvo.TargetName} arrived at {salvo.ArrivalMinutes:0.0} min; {d.AssessMinutes:0} min on, the target still on its plot: it may be struck again",
                    });
                }
            }
        }

        // One target's salvo (3. to 5.).
        private static void PlanAt(BattlePicture picture, CommanderMemory memory, Doctrine doctrine, Doctrine side, ContactPicture target,
            List<SalvoShooter> eligible, HashSet<string> used, bool canHold, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            memory.Salvos.TryGetValue(target.Key, out TargetSalvo massing);
            // ((Allied battle AI, package 2) Kept clear of its friends (KeepClear: for the allied commander, the
            // player's ships and surfaced boats): no salvo, at the target or at its datum, while one of them an anti-ship missile could
            // take is within the keep-clear radius of where its side holds the target (below, once its shooters are known) or of the
            // salvo's aim (once it is scheduled). A massing on it is given up, its shooters free for another target; told once a
            // spell, tried again each look.
            // (The radius its rounds' own (`rounds`: the largest of them, KeepClear.AntiShipRadiusNm), at
            // a target or, `atPoint`, at a point: its datum on a stale or ESM-only track. Asked only of a picture with friends: an
            // enemy side has none, is never held, and nothing is built for it here, neither a string nor a list.)
            bool friends = picture.Friends.Count > 0;
            bool HeldClear(GeoPoint aim, string what, IEnumerable<WeaponPicture> rounds, bool atPoint)
            {
                string key = $"salvo {what}: {target.Key}";
                if (!(KeepClear.AntiShip(picture, aim, rounds, atPoint) is KeepClear.Held clear))
                {
                    KeepClear.Free(memory.Air.WaitTold, key);
                    return false;
                }
                if (massing != null)
                    memory.Salvos.Remove(target.Key);
                KeepClear.Tell(memory.Air.WaitTold, key, orders, $"holds its fire on {NameOf(target)}: {clear.Text}{(massing != null ? "; its massing given up" : "")}");
                return true;
            }
            var inReach = new List<Aim>();
            // (A ship closing on its group's target may reach another on its way.)
            foreach (SalvoShooter s in eligible.Where(s => s.ClosingMinutes == null || s.ClosingOn != target.Key))
                if (WeaponFor(s, target) is WeaponPicture w)
                {
                    // ((1.0.1 subharpoon) A boat not yet found keeps its missiles off a force that can hunt it back, not worth giving itself
                    // away for, or a target within its torpedoes' reach (SubCommander.HoldsMissiles); told once a spell.)
                    if (s.Kind == ShooterKind.Submarine && picture.Submarines.FirstOrDefault(b => b.Tag == s.Tag) is UnitPicture boat)
                    {
                        string key = $"boat holds: {s.Tag}: {target.Key}";
                        memory.Subs.TryGetValue(s.Tag, out SubMemory sub);
                        if (SubCommander.HoldsMissiles(picture, Doctrine.Of(boat.Nation), boat, sub, target) is string why)
                        {
                            if (memory.Air.WaitTold.Add(key))
                                orders.Add(new SalvoNote { TargetKey = target.Key, Text = $"{s.Name} holds its missiles: {why}" });
                            continue;
                        }
                        memory.Air.WaitTold.Remove(key);
                    }
                    inReach.Add(new Aim(s, w, 0));
                }
            List<SalvoShooter> closing = eligible.Where(s => s.ClosingOn == target.Key && s.ClosingMinutes != null).ToList();
            void GiveUp(string why)
            {
                if (massing == null)
                    return;
                memory.Salvos.Remove(target.Key);
                orders.Add(new SalvoNote { TargetKey = target.Key, Text = $"gives up massing on {massing.TargetName}: {why}" });
            }
            if (inReach.Count == 0 && closing.Count == 0)
            {
                GiveUp("no shooter left in reach of it or closing on it");
                return;
            }
            Doctrine d = doctrine ?? DoctrineOf(inReach.Select(a => a.Shooter).Concat(closing), side);
            double quality = Quality(d, target);
            // ((Allied battle AI, package 2) Clear at the target, by the rounds that could have a part in
            // its salvo: its shooters' in reach and those closing on it; a track short of fire-control quality is fired at as a point.)
            // ((Self-defence allowed) Held there, it may still fire back at its attacker:
            // the shooters in reach that are under missile attack by this very target (UnitPicture.AttackedBy), at the target itself
            // (a track of fire-control quality: a shot at a point never), when no friend their missiles could take lies within the
            // largest of their rounds' switch-on distances of it (KeepClear.SelfDefence: no margin, no floor). Only those shooters
            // fire; the salvo is marked (SalvoOrder.SelfDefence) and said so (FiresBack). An enemy side has no friends: never here.)
            List<KeepClear.Friend> defenceFriends = null;
            string firesBack = null;
            if (friends)
            {
                List<WeaponPicture> rounds = inReach.Select(a => a.Weapon).Concat(closing.SelectMany(s => s.Weapons)).ToList();
                if (KeepClear.AntiShip(picture, target.Position, rounds, quality < 1) != null && quality >= 1)
                {
                    var attacked = new HashSet<string>(picture.Groups.SelectMany(g => g.Units).Concat(picture.Detached).Concat(picture.Submarines)
                        .Where(u => KeepClear.AttackedBy(u, target.Key)).Select(u => u.Tag));
                    List<Aim> defending = inReach.Where(a => attacked.Contains(a.Shooter.Tag)).ToList();
                    defenceFriends = KeepClear.FriendsOf(picture);
                    if (defending.Count > 0 && KeepClear.SelfDefence(defenceFriends, target.Position, KeepClear.SwitchOnNm(defending.Select(a => a.Weapon))) == null)
                    {
                        inReach = defending;
                        closing = new List<SalvoShooter>();
                        firesBack = KeepClear.NearestTakeable(defenceFriends, target.Position) is KeepClear.Friend nearest
                            ? $"{string.Join(", ", defending.Select(a => a.Shooter.Name).Distinct())} {KeepClear.FiresBack(NameOf(target), nearest, target.Position)}"
                            : null;
                        KeepClear.Free(memory.Air.WaitTold, $"salvo target: {target.Key}");
                    }
                }
                if (firesBack == null && HeldClear(target.Position, "target", rounds, quality < 1))
                    return;
            }
            bool underAttack = inReach.Any(a => a.Shooter.UnderAttack);
            // ((Package L2: a salvo on a stale/ESM track waits for or requests the helicopter's track) A track short of
            // fire-control quality (stale, or ESM alone) with an over-the-horizon helicopter put out for one of its shooters' groups within the
            // doctrine's OthWaitMinutes (AirCommander.OthHelos, this look's or before): its shooters hold for the helicopter's live track (a
            // massing kept on), then its stale rules as before; never while one of them is under attack.)
            if (quality < 1 && !underAttack && OthWaiting(picture, memory, d, inReach.Select(a => a.Shooter).Concat(closing), target.Key) is double waited)
            {
                used.UnionWith(inReach.Select(a => a.Shooter.Tag));
                if (memory.Air.WaitTold.Add($"oth wait: {target.Key}"))
                    orders.Add(new SalvoNote
                    {
                        TargetKey = target.Key,
                        Text = $"holds its salvo on {NameOf(target)} ({(target.AgeMinutes <= 1e-9 ? "held by ESM alone" : $"its track {target.AgeMinutes:0} min stale")}) for its over-the-horizon "
                               + $"helicopter's live track ({waited:0} of {d.OthWaitMinutes:0} min)",
                    });
                return;
            }
            memory.Air.WaitTold.Remove($"oth wait: {target.Key}");
            if (quality <= 0)
            {
                // (Its track gone stale: no salvo on it. A massing goes on within its time, its shooters holding, for the track to be live
                // again: the Soviet tattletale's or the Bear-D's.)
                if (massing != null && now - massing.Since < d.MassHoldMinutes - 1e-9)
                    used.UnionWith(massing.Shooters);
                else
                    GiveUp(target.AgeMinutes <= 1e-9 && target.EsmOnly ? $"held by ESM alone ({d.Name} fires on no ESM bearing alone)" : $"its track stale {target.AgeMinutes:0} min");
                return;
            }
            bool carrier = target.Identified && target.Role == ContactRole.Carrier;
            bool allIn = carrier && d.AllInOnCarrier && quality >= 1;
            double defence = Defence(picture, d, target);
            int needed = Needed(picture, d, target);
            int sized = SalvoSize(picture, d, target);
            bool Keeps(SalvoShooter s) => s.Target != null && s.Target != target.Key && memory.Salvos.TryGetValue(s.Target, out TargetSalvo own)
                                          && own.Phase == SalvoPhase.Committed && own.Fired.Contains(s.Tag);
            // ((Package L3) Submarines firing alone: their whole load, its ripple as long as their tubes take.)
            bool boatsAlone = inReach.Count > 0 && inReach.All(a => a.Shooter.Kind == ShooterKind.Submarine);
            List<Aim> ready = inReach.Select(a => new Aim(a.Shooter, a.Weapon, Usable(a.Shooter, a.Weapon, d, carrier, underAttack || boatsAlone, Keeps(a.Shooter)))).Where(a => a.Rounds > 0).ToList();
            string name = NameOf(target);
            // ((Package C) An aircraft strike on its way can't hold: its missiles go when it gets to its launch point, so a massing doctrine
            // fires with it, what is in reach timed to arrive with its missiles, rather than hold for ships still closing; and a ship whose
            // missiles can't get there by then has no part in it (its rounds left for the next).)
            bool airborne = ready.Any(a => a.Shooter.Kind == ShooterKind.Aircraft);
            // ((Package L6; the sixth test: the SSN held its missiles for strike 1 from 1 min, then had no part in its salvo at 29 min, the
            // strike's arrival too near for its missiles, and never fired) A boat that held its missiles for a strike on this target joins
            // its salvo late rather than not at all: in reach of where the target will be, it fires at once, its missiles arriving behind
            // the strike's.)
            var late = new HashSet<string>(memory.Air.BoatsHeld.Where(e => e.Value.TargetKey == target.Key).Select(e => e.Key));
            if (airborne && !underAttack)
            {
                var (arrival, at) = FixedArrival(ready.Where(a => a.Shooter.Kind == ShooterKind.Aircraft).ToList(), target, now);
                ready = ready.Where(a => a.Shooter.Kind == ShooterKind.Aircraft || Fits(a, arrival, at, now) || JoinsLate(a, late, at)).ToList();
            }
            // ((Package L3; the third test: the SSN's Harpoons went long before the carrier's strike) A missile strike of its side readying for
            // this target (AirMemory: not yet a shooter on its way, within its loadout's ready-up and the form-up grace): its submarines hold
            // their missiles for it, to go with its time on target once it is on its way (the timing above); never one under attack.)
            if (!underAttack && !airborne && ready.Any(a => a.Shooter.Kind == ShooterKind.Submarine)
                && memory.Air.Active.FirstOrDefault(s => s.Missile && !s.Aborted && s.TargetKey == target.Key && now - s.Since < s.ReadyUpMinutes + AirCommander.FormUpGraceMinutes - 1e-9
                                                         // ((Package L5) Only while it readies: one on its way is a shooter above (or never one),
                                                         // and one retreating or over holds nothing: the boat fires on its own.)
                                                         && !(picture.Strikes.FirstOrDefault(p => p.Number == s.Number) is StrikePicture seen && seen.Phase >= StrikePhase.Transit))
                    is StrikeMemory strike)
            {
                List<Aim> boats = ready.Where(a => a.Shooter.Kind == ShooterKind.Submarine).ToList();
                used.UnionWith(boats.Select(a => a.Shooter.Tag));
                // ((Package L6) Kept, to join the strike's salvo (late if it must) once it is on its way.)
                foreach (Aim boat in boats)
                    memory.Air.BoatsHeld[boat.Shooter.Tag] = (strike.Number, target.Key);
                ready = ready.Except(boats).ToList();
                if (memory.Air.WaitTold.Add($"strike wait: {target.Key}: {strike.Number}"))
                    orders.Add(new SalvoNote
                    {
                        TargetKey = target.Key,
                        Text = $"{string.Join(", ", boats.Select(a => a.Shooter.Name))} hold{(boats.Count == 1 ? "s its" : " their")} missiles on {name} for strike {strike.Number}, "
                               + "to arrive with its time on target",
                    });
                if (ready.Count == 0)
                    return;
            }
            int readyRounds = ready.Sum(a => a.Rounds);
            // 4. Holding to mass a full first salvo.
            if (!underAttack && !airborne && canHold && d.HoldsFireToMass && quality >= 1 && (allIn || readyRounds < sized))
            {
                double since = massing?.Since ?? now, left = d.MassHoldMinutes - (now - since);
                List<SalvoShooter> coming = closing.Where(s => s.ClosingMinutes <= left + 1e-9 && !s.UnderAttack).ToList();
                int comingRounds = coming.Sum(s => s.Weapons.Select(w => Usable(s, w, d, carrier, fireNow: false)).DefaultIfEmpty(0).Max());
                if (left > 1e-9 && comingRounds > 0)
                {
                    bool fresh = massing == null;
                    if (fresh)
                        memory.Salvos[target.Key] = massing = new TargetSalvo { Phase = SalvoPhase.Massing, Since = now, TargetName = name, Doctrine = d };
                    massing.Shooters.Clear();
                    massing.Shooters.UnionWith(ready.Select(a => a.Shooter.Tag).Concat(coming.Select(s => s.Tag)));
                    used.UnionWith(massing.Shooters);
                    if (fresh || massing.Ready != readyRounds || massing.Coming != comingRounds)
                        orders.Add(new SalvoNote
                        {
                            TargetKey = target.Key,
                            Text = $"{d.Name}: holds its fire on {name} to mass a full first salvo: {readyRounds} missile{(readyRounds == 1 ? "" : "s")} ready of "
                                   + $"{(allIn ? "everything it has (a carrier)" : $"{sized}")}, {comingRounds} more on {coming.Count} shooter{(coming.Count == 1 ? "" : "s")} closing "
                                   + $"(in range in {coming.Min(s => s.ClosingMinutes.Value):0} min; it waits {left:0} min more at most)",
                        });
                    massing.Ready = readyRounds;
                    massing.Coming = comingRounds;
                    return;
                }
            }
            // ((1.0.1 package 7, a player on 1.0: "Soviet ships fire their anti-ship missiles one at a time ... I think that warrants a full salvo")
            // Short of its MinSalvo (a Soviet ship with three missiles it may use, or one holding a reserve), it gave the target up, and the game's
            // own AI then fired them one at a time (AI.AutoAttackSalvoSize 1), reserve and all. Now what is ready goes as one salvo, timed together;
            // only a massing doctrine still holding for shooters closing (above) waits.)
            if (readyRounds == 0)
            {
                GiveUp("nothing ready to fire");
                return;
            }
            bool shortSalvo = !underAttack && readyRounds < Math.Min(sized, d.MinSalvo);
            // 5. The rounds shared out among the shooters in reach, one by one.
            int want = allIn ? readyRounds : Math.Min(sized, readyRounds);
            List<Aim> order = ready.OrderBy(a => a.Shooter.Tag, StringComparer.Ordinal).ToList();
            var given = order.ToDictionary(a => a, a => 0);
            // ((Package C) An aircraft strike's missiles are all in (the game fires them all), counted first; the ships share the rest.)
            foreach (Aim a in order.Where(a => a.Shooter.Kind == ShooterKind.Aircraft))
            {
                given[a] = a.Rounds;
                want = Math.Max(want, order.Where(x => x.Shooter.Kind == ShooterKind.Aircraft).Sum(x => x.Rounds));
            }
            for (int left = want - given.Values.Sum(); left > 0;)
            {
                bool any = false;
                foreach (Aim a in order)
                    if (left > 0 && given[a] < a.Rounds)
                    {
                        given[a]++;
                        left--;
                        any = true;
                    }
                if (!any)
                    break;
            }
            List<Aim> aims = order.Where(a => given[a] > 0).Select(a => new Aim(a.Shooter, a.Weapon, given[a])).ToList();
            var salvo = new SalvoOrder
            {
                TargetKey = target.Key, TargetName = name, Doctrine = d.Name, Needed = needed, Defence = defence, Now = underAttack,
                Datum = quality < 1, StaleShare = d.StaleSalvoShare, StaleMinutes = d.SalvoStaleMinutes,
                // ((Package K) On ESM alone: at the ESM fix.)
                Esm = target.EsmOnly && target.AgeMinutes <= 1e-9,
            };
            if (!Schedule(salvo, aims, target, now, doctrine, late))
            {
                GiveUp("its shooters out of reach by the time their missiles would arrive");
                return;
            }
            // ((Allied battle AI, package 2) And clear at its aim: where the target is led to at the arrival, the
            // datum its shots go at on a stale or ESM-only track. (By the rounds it fires.))
            // ((Self-defence) A salvo firing back: its aim (where the attacker is led to) asked by the exception too, never at a datum.)
            bool defends = firesBack != null && !salvo.Datum
                           && KeepClear.SelfDefence(defenceFriends, salvo.Aim, KeepClear.SwitchOnNm(aims.Select(a => a.Weapon))) == null;
            if (friends && !defends && HeldClear(salvo.Aim, "aim", aims.Select(a => a.Weapon), salvo.Datum))
                return;
            if (firesBack != null && !salvo.Datum)
            {
                salvo.SelfDefence = true;
                orders.Add(new KeepClearNote { Text = firesBack });
            }
            salvo.Rounds = salvo.Shots.Sum(s => s.Rounds);
            salvo.Number = memory.SalvoCount[target.Key] = (memory.SalvoCount.TryGetValue(target.Key, out int count) ? count : 0) + 1;
            string unknown = target.Identified ? "" : $", unidentified: taken for the median warship x{d.UnknownFactor:0.##}";
            salvo.Reason = $"its air defence {defence:0.#}{unknown} x {FactorOn(target, d.SalvoFactor):0.#} = {needed}"
                           + (quality < 1 ? (target.AgeMinutes <= 1e-9 && target.EsmOnly ? $"; held by ESM alone (heard, not seen): {sized} at most, fired at its ESM fix, the seekers searching"
                                                 : $"; its track {target.AgeMinutes:0} min stale: {sized} at most, fired at its datum") : "")
                           + (allIn ? "; a carrier: everything it has" : carrier ? "; a carrier: nothing kept back"
                               : salvo.Shots.All(s => s.Kind == ShooterKind.Submarine) ? "; a submarine's whole load, nothing kept back"
                               : d.SalvoReserve > 0 ? $"; {d.SalvoReserve:P0} kept back{(underAttack ? " but by a group under attack" : "")}"
                                                      + (salvo.Shots.Any(s => s.Kind == ShooterKind.Submarine) ? " (none by its submarines)" : "") : "")
                           + (underAttack ? "; a missile seen coming: what is ready fired now" : "")
                           + (salvo.Rounds < sized && !allIn ? $"; all it has in reach ({salvo.Rounds} of {sized})" : "")
                           + (shortSalvo ? $"; short of its {d.MinSalvo}, fired together rather than one by one" : "")
                           + (massing != null ? $"; massed for {now - massing.Since:0} min" : "")
                           // ((Package L6) A boat that held for the strike, too late for its time on target.)
                           + string.Concat(salvo.Shots.Where(s => late.Contains(s.ShooterTag) && s.MidArrivalMinutes > salvo.ArrivalMinutes + 0.5)
                                               .Select(s => $"; {s.ShooterName} {s.MidArrivalMinutes - salvo.ArrivalMinutes:0} min behind it (it held its missiles for the strike: fires at once)"));
            var committed = new TargetSalvo { Phase = SalvoPhase.Committed, Since = now, ArrivalMinutes = salvo.ArrivalMinutes, TargetName = name, Doctrine = d };
            committed.Shooters.UnionWith(salvo.Shots.Select(s => s.ShooterTag));
            memory.Salvos[target.Key] = committed;
            used.UnionWith(committed.Shooters);
            // ((Package L3) Its submarines' shots: each clears its datum after its last round, and waits for this salvo's result.)
            foreach (SalvoShot shot in salvo.Shots.Where(s => s.Kind == ShooterKind.Submarine))
                memory.SubOf(shot.ShooterTag).MissileFired(shot.LaunchAtMinutes + shot.RippleSeconds / 60,
                    aims.FirstOrDefault(a => a.Shooter.Tag == shot.ShooterTag)?.Shooter.Position ?? target.Position, name, salvo.ArrivalMinutes + d.AssessMinutes);
            orders.Add(salvo);
        }

        // (5.) Each shooter's engage task timed so that the middle of its rounds arrives at the salvo's arrival: the arrival is when the
        // shooter with the longest lead gets its missiles there if told IssueLeadSeconds after the look, the target led along its track to
        // then (worked out again until it settles); a shooter the target will have left the reach of by then drops out. Fired now (under
        // attack): every task at once, the arrival the latest middle. False: no shooter left.
        // ((Package L6) `late`: the boats that held their missiles for an air strike on the target: in reach, they fire at once when they can't
        // make its time on target.)
        private static bool Schedule(SalvoOrder salvo, List<Aim> aims, ContactPicture target, double now, Doctrine forced = null, ISet<string> late = null)
        {
            double Lead(Aim a, GeoPoint at) => a.Shooter.ReadySeconds + a.Weapon.DelaySeconds + Flight(a.Weapon, GeoPoint.DistanceNm(a.Shooter.Position, at)) + Ripple(a.Weapon, a.Rounds) / 2;
            double issue = salvo.Now ? 0 : IssueLeadSeconds;
            // ((Package C, the plan: "joined to B's time-on-target") An aircraft strike on its way (AirCommander.Shooters) can't wait: its
            // missiles arrive when it gets to its launch point and fires, the game's MissileAttack. So the arrival is its own (the latest of
            // its packages'), the target led to then; a ship or submarine in reach is timed to arrive with it, and one whose missiles can't
            // get there by then (its lead longer than the time left) is left out of this salvo (it fires at the next).)
            List<Aim> fixedAims = salvo.Now ? new List<Aim>() : aims.Where(a => a.Shooter.Kind == ShooterKind.Aircraft).ToList();
            // ((Package E: imperfect coordination) Each ship's or submarine's launch off the plan by its doctrine's
            // jitter (Doctrine.JitterSeconds, seeded by the shooter, the target and the look: the same each time the salvo is planned the
            // same); none when it fires at once under attack, nor for an air strike (its own run, the game's). By the shooter's nation, or
            // the doctrine Plan was given.)
            double Jitter(Aim a) => salvo.Now || a.Shooter.Kind == ShooterKind.Aircraft ? 0
                : (forced ?? Doctrine.Of(a.Shooter.Nation)).JitterSeconds($"{a.Shooter.Tag}|{target.Key}|{now:0.###}");
            if (fixedAims.Count > 0)
            {
                var (fixedArrival, fixedAt) = FixedArrival(fixedAims, target, now);
                foreach (Aim a in aims.Where(a => fixedAims.Contains(a) || Fits(a, fixedArrival, fixedAt, now) || JoinsLate(a, late, fixedAt)))
                {
                    double nm = GeoPoint.DistanceNm(a.Shooter.Position, fixedAt);
                    salvo.Shots.Add(new SalvoShot
                    {
                        ShooterTag = a.Shooter.Tag, ShooterName = a.Shooter.Name, Ammo = a.Weapon.Ammo, Kind = a.Shooter.Kind, Rounds = a.Rounds,
                        DelaySeconds = a.Shooter.ReadySeconds + a.Weapon.DelaySeconds, FlightSeconds = Flight(a.Weapon, nm), RippleSeconds = Ripple(a.Weapon, a.Rounds), RangeNm = nm,
                        LaunchAtMinutes = fixedAims.Contains(a) ? now : Math.Max(now, fixedArrival - (Lead(a, fixedAt) - Jitter(a)) / 60), Weapon = a.Weapon,
                        ShooterReadySeconds = a.Shooter.ReadySeconds, PlannedMinutes = now, JitterSeconds = Jitter(a),
                    });
                }
                salvo.ArrivalMinutes = fixedArrival;
                salvo.Aim = fixedAt;
                return true;
            }
            double arrival = now + (aims.Max(a => Lead(a, Predict(target, Lead(a, target.Position) / 60))) + issue) / 60;
            GeoPoint at = Predict(target, arrival - now);
            for (int pass = 0; pass < 6; pass++)
            {
                aims = aims.Where(a => InReach(a.Weapon, GeoPoint.DistanceNm(a.Shooter.Position, at))).ToList();
                if (aims.Count == 0)
                    return false;
                double next = now + (aims.Max(a => Lead(a, at)) + issue) / 60;
                bool settled = Math.Abs(next - arrival) < 0.25 / 60;
                arrival = next;
                at = Predict(target, arrival - now);
                if (settled)
                    break;
            }
            aims = aims.Where(a => InReach(a.Weapon, GeoPoint.DistanceNm(a.Shooter.Position, at))).ToList();
            if (aims.Count == 0)
                return false;
            foreach (Aim a in aims)
            {
                double nm = GeoPoint.DistanceNm(a.Shooter.Position, at);
                salvo.Shots.Add(new SalvoShot
                {
                    ShooterTag = a.Shooter.Tag, ShooterName = a.Shooter.Name, Ammo = a.Weapon.Ammo, Kind = a.Shooter.Kind, Rounds = a.Rounds,
                    DelaySeconds = a.Shooter.ReadySeconds + a.Weapon.DelaySeconds, FlightSeconds = Flight(a.Weapon, nm), RippleSeconds = Ripple(a.Weapon, a.Rounds), RangeNm = nm,
                    LaunchAtMinutes = salvo.Now ? now : Math.Max(now, arrival - (Lead(a, at) - Jitter(a)) / 60), Weapon = a.Weapon,
                    ShooterReadySeconds = a.Shooter.ReadySeconds, PlannedMinutes = now, JitterSeconds = Jitter(a),
                });
            }
            salvo.ArrivalMinutes = salvo.Now ? salvo.Shots.Max(s => s.MidArrivalMinutes) : arrival;
            salvo.Aim = salvo.Now ? Predict(target, salvo.ArrivalMinutes - now) : at;
            return true;
        }

        // ((Package C) An aim's lead: its shooter's ready time, its weapon's delay, the flight to `at`, half its ripple.)
        private static double LeadSeconds(Aim a, GeoPoint at) =>
            a.Shooter.ReadySeconds + a.Weapon.DelaySeconds + Flight(a.Weapon, GeoPoint.DistanceNm(a.Shooter.Position, at)) + Ripple(a.Weapon, a.Rounds) / 2;

        // ((Package C) The arrival of air strikes on their way (the latest of theirs: they can't wait), and where the target will be then,
        // worked out again until it settles, as Schedule's.)
        private static (double Arrival, GeoPoint At) FixedArrival(List<Aim> aircraft, ContactPicture target, double now)
        {
            double arrival = now + aircraft.Max(a => LeadSeconds(a, Predict(target, LeadSeconds(a, target.Position) / 60))) / 60;
            GeoPoint at = Predict(target, arrival - now);
            for (int pass = 0; pass < 6; pass++)
            {
                double next = now + aircraft.Max(a => LeadSeconds(a, at)) / 60;
                bool settled = Math.Abs(next - arrival) < 0.25 / 60;
                arrival = next;
                at = Predict(target, arrival - now);
                if (settled)
                    break;
            }
            return (arrival, at);
        }

        // ((Package C) Whether a ship or submarine can have its missiles there by an air strike's arrival: in reach of where the target will
        // be, its task given IssueLeadSeconds from now at the latest.)
        private static bool Fits(Aim a, double arrival, GeoPoint at, double now) =>
            InReach(a.Weapon, GeoPoint.DistanceNm(a.Shooter.Position, at)) && now + (LeadSeconds(a, at) + IssueLeadSeconds) / 60 <= arrival + 1e-9;

        // ((Package L6) A boat that held its missiles for the strike, in reach of where the target will be: in its salvo, late if it must.)
        private static bool JoinsLate(Aim a, ISet<string> late, GeoPoint at) =>
            late != null && a.Shooter.Kind == ShooterKind.Submarine && late.Contains(a.Shooter.Tag) && InReach(a.Weapon, GeoPoint.DistanceNm(a.Shooter.Position, at));

        // (1.) Its shooters: its commanded groups' ships with business fighting, then its submarines, each with anti-ship missiles left.
        // A ship whose group closes (Posture.Close) on a target it doesn't reach yet is closing on it: in range in the minutes its group
        // takes at ClosingSpeedShare of its best speed.
        public static List<SalvoShooter> Shooters(BattlePicture picture, CommanderMemory memory)
        {
            var shooters = new List<SalvoShooter>();
            foreach (GroupPicture group in picture.Groups.Where(g => g.Commanded && g.Intent != BattleIntent.Withdraw && g.Units.Count > 0).OrderBy(g => g.Id))
            {
                // ((Allied battle AI, package 3) A group the player asked to hold back plans no salvo: weapons tight, its ships' own fire the
                // game's at what threatens them (AllyRequests.HoldsFire). One he asked to attack a contact has it for its target, whatever
                // its posture (a convoy's or a landing's escort ships too: AllyRequests.TargetOf).)
                if (AllyRequests.HoldsFire(memory, group.Id))
                    continue;
                GroupMemory own = memory.Groups.TryGetValue(group.Id, out GroupMemory m) ? m : null;
                string targetKey = AllyRequests.TargetOf(memory, group.Id) ?? own?.TargetKey;
                ContactPicture target = targetKey == null ? null : picture.Contacts.FirstOrDefault(c => c.Key == targetKey);
                foreach (UnitPicture unit in group.Units)
                {
                    if (!(ShooterOf(unit, ShooterKind.Ship, group.Nation ?? unit.Nation, group.UnderAttack) is SalvoShooter s))
                        continue;
                    s.GroupId = group.Id;
                    s.Target = target?.Key;
                    if (target != null && own?.Posture == Posture.Close && WeaponFor(s, target) == null)
                    {
                        double reach = s.Weapons.Max(w => w.RangeNm * InRangeShare), nm = GeoPoint.DistanceNm(s.Position, target.Position);
                        if (nm > reach)
                        {
                            s.ClosingOn = target.Key;
                            s.ClosingMinutes = (nm - reach) / Math.Max(5, group.SpeedKn * ClosingSpeedShare) * 60;
                        }
                    }
                    shooters.Add(s);
                }
            }
            // ((Package E) Not a boat its submarine commander has clearing a datum or leaving (SubPosture.Evade,
            // Withdraw: SubCommander plans before the salvos), unless a weapon is coming at it: a launch task would pull it up to its launch
            // depth (the launcher's) and start a datum clearing, undoing its deep evasion.)
            // ((Package L3) Nor one whose last missile salvo's result isn't looked at yet (SubMemory.MissileAssessAt): one salvo, then its datum
            // cleared, then another once it knows what the first did.)
            foreach (UnitPicture boat in picture.Submarines)
                if (!(memory.Subs.TryGetValue(boat.Tag, out SubMemory sub) && (sub.Posture == SubPosture.Evade || sub.Posture == SubPosture.Withdraw || picture.Minutes < sub.MissileAssessAt - 1e-9)
                      && boat.Inbound == 0)
                    && ShooterOf(boat, ShooterKind.Submarine, boat.Nation, boat.Inbound > 0) is SalvoShooter s)
                    shooters.Add(s);
            return shooters;
        }

        private static SalvoShooter ShooterOf(UnitPicture unit, ShooterKind kind, string nation, bool underAttack)
        {
            var shooter = new SalvoShooter
            {
                Tag = unit.Tag, Name = unit.Name, Nation = nation, Kind = kind, Position = unit.Position, UnderAttack = underAttack, MayFire = unit.MayFire,
                MayFireWhy = unit.MayFireWhy,
            };
            shooter.Weapons.AddRange(unit.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.AtShips && w.Rounds > 0 && w.RangeNm > 0));
            return shooter.Weapons.Count == 0 ? null : shooter;
        }

        // (What threatens a shooter: the other side's ships its table holds (BattleOdds.Targets) within SelfDefenceNm
        // of it, or able to reach it (their reach and the doctrine's stand-off margin, as BattleOdds.Threats). It is never held from firing
        // at those (BattleSession.HoldsAntiShipFire), and turns on them before its group's target.)
        public static IEnumerable<ContactPicture> Threatening(BattlePicture picture, Doctrine d, SalvoShooter shooter) =>
            BattleOdds.Targets(picture, d).Where(c =>
            {
                double nm = GeoPoint.DistanceNm(shooter.Position, c.Position);
                return nm <= SelfDefenceNm || nm <= BattleOdds.Reach(c, picture) + d.StandOffMarginNm;
            });

        // (The narrower test that turns a shooter on a threat before its group's target (out of a massing): a
        // ship within SelfDefenceNm of it, or one identified whose own weapons reach it (ContactPicture.WeaponReachNm: not a carrier's
        // aircraft, not an unidentified ship's assumed reach). The hold's exemption stays the broad Threatening.)
        public static bool PullsOut(SalvoShooter shooter, ContactPicture threat)
        {
            double nm = GeoPoint.DistanceNm(shooter.Position, threat.Position);
            return nm <= SelfDefenceNm || threat.Identified && threat.WeaponReachNm > 0 && nm <= threat.WeaponReachNm;
        }

        // The targets whose game's single shots its side holds (massing or committed), and the shooters holding all their anti-ship fire
        // (massing for a salvo, or yet to fire their part of one): the Game layer's hold (BattleSession.Salvo).
        public static IEnumerable<string> HeldTargets(CommanderMemory memory) => memory.Salvos.Keys;

        public static IEnumerable<string> Holding(CommanderMemory memory) => memory.Salvos.Values.SelectMany(s => s.Shooters).Distinct();

        // (3.) What it takes to swamp `target`'s air defence: its AAW and its group-mates' (BattleOdds.Cluster) at NeighbourShare, each as
        // its side knows it (identified: its class's; else the stand-in's times UnknownFactor).
        public static double Defence(BattlePicture picture, Doctrine d, ContactPicture target) =>
            Aaw(picture, d, target) + NeighbourShare * BattleOdds.Cluster(picture, d, target).Where(c => c != target).Sum(c => Aaw(picture, d, c));

        private static double Aaw(BattlePicture picture, Doctrine d, ContactPicture contact) =>
            contact.Identified && contact.Rating is AutoResolve.Rating known ? known.Aaw : picture.UnknownSurface.Rating.Aaw * d.UnknownFactor;

        // ((Package L2) The minutes since an over-the-horizon helicopter was put out for `targetKey` by a group of one of `shooters`
        // (AirMemory.Oth; keyed on its target: one put out for another target holds nothing), while within the
        // doctrine's OthWaitMinutes; null: none, or waited long enough.)
        public static double? OthWaiting(BattlePicture picture, CommanderMemory memory, Doctrine d, IEnumerable<SalvoShooter> shooters, string targetKey)
        {
            var tags = new HashSet<string>(shooters.Select(s => s.Tag));
            double? best = null;
            foreach (GroupPicture group in picture.Groups.Where(g => g.Units.Any(u => tags.Contains(u.Tag))))
                if (memory.Air.Oth.TryGetValue(group.Id, out var oth) && oth.Target == targetKey && picture.Minutes - oth.At < d.OthWaitMinutes - 1e-9)
                    best = Math.Min(best ?? double.MaxValue, picture.Minutes - oth.At);
            return best;
        }

        // Its fire-control quality on a track: live 1, gone stale up to SalvoStaleMinutes its StaleSalvoShare, older 0. ((Package K) Live but
        // held by ESM alone (heard, not seen: the table's ESM fix): its doctrine's EsmSalvoShare, fired at that datum, the seekers searching
        // (0: none on ESM alone).)
        public static double Quality(Doctrine d, ContactPicture target) =>
            target.AgeMinutes <= 1e-9 ? (target.EsmOnly ? d.EsmSalvoShare : 1) : target.AgeMinutes <= d.SalvoStaleMinutes + 1e-9 ? d.StaleSalvoShare : 0;

        // The rounds of `weapon` a shooter puts in: all but its doctrine's reserve (none at a carrier, nor under attack), cut to what its
        // launchers ripple within the doctrine's window (not when fired now).
        // (`keepReserve`: it fired into a salvo on its group's own target, still under way; at another target it keeps
        // its reserve, a carrier or not, for the re-strike.)
        public static int Usable(SalvoShooter shooter, WeaponPicture weapon, Doctrine d, bool carrier, bool fireNow, bool keepReserve = false)
        {
            // ((Package C) An aircraft strike puts in all it carries: the game's MissileAttack fires every missile aboard at its target.)
            if (shooter.Kind == ShooterKind.Aircraft)
                return weapon.Rounds;
            // ((Package L3) A submarine's salvo is all it has, none kept back (it then clears its datum, and fires again only once that salvo's
            // result is looked at: Shooters); cut to the ripple window only when it shares the salvo with others (PlanAt: `fireNow` when the
            // boats fire alone, their tubes reloading as they fire).)
            int keep = carrier && !keepReserve || shooter.UnderAttack || shooter.Kind == ShooterKind.Submarine ? 0 : (int)Math.Floor(d.SalvoReserve * weapon.Rounds + 1e-9);
            int rounds = Math.Max(0, weapon.Rounds - keep);
            if (!fireNow)
                while (rounds > 1 && Ripple(weapon, rounds) > RippleWindow(d) + 1e-9)
                    rounds--;
            return rounds;
        }

        // ((Package E) The ripple a shooter may take: the doctrine's window less its launch jitter
        // (Doctrine.EffectiveJitterSeconds, half the window at most: two shooters' launches off by up to that much between them), so the
        // salvo still arrives within its window (ripple + jitter <= window, every doctrine).
        public static double RippleWindow(Doctrine d) => d.TotWindowSeconds - d.EffectiveJitterSeconds;

        // The seconds from its first round to its last, `rounds` of them from its launchers: one each per CycleSeconds, a reload each
        // beyond what is loaded.
        public static double Ripple(WeaponPicture weapon, int rounds)
        {
            if (rounds <= 1)
                return 0;
            int launchers = Math.Max(1, weapon.Launchers);
            double seconds = (Math.Ceiling(rounds / (double)launchers) - 1) * Math.Max(0, weapon.CycleSeconds);
            if (weapon.Loaded >= 0 && rounds > weapon.Loaded)
                seconds += Math.Ceiling((rounds - weapon.Loaded) / (double)launchers) * Math.Max(0, weapon.ReloadSeconds);
            return seconds;
        }

        // (Its flight's seconds to `nm`, leg by leg as the game flies it (Missile's flight waypoints from the target
        // outward; the same legs AmmunitionParameters sums for its _timeToMaxRange): its boost; the last TerminalNm at its terminal speed;
        // out to LoftBeyondNm at its cruise (MaxVelocity: its final flight phase and its sea-skim); beyond that, with a loft, at its loft
        // speed. An SS-N-19 fired at 200 nm: 100 nm at 1,525 kn, 100 at 1,100, 9.4 min (at 1,100 kn all the way it would be 11.1).)
        public static double Flight(WeaponPicture weapon, double nm)
        {
            double cruise = SpeedOf(weapon), terminal = weapon.TerminalSpeedKn > 0 ? weapon.TerminalSpeedKn : cruise;
            double near = Math.Min(nm, Math.Max(0, weapon.TerminalNm));
            double loftFrom = weapon.LoftSpeedKn > 0 ? Math.Max(Math.Max(0, weapon.TerminalNm), weapon.LoftBeyondNm) : double.MaxValue;
            double middle = Math.Max(0, Math.Min(nm, loftFrom) - near), far = Math.Max(0, nm - loftFrom);
            return BoostSeconds + 3600 * (near / terminal + middle / cruise + (far > 0 ? far / weapon.LoftSpeedKn : 0));
        }

        // (Re-timed as its shooter moves) When a shot's engage task is to be given for its rounds' middle to arrive at
        // `arrivalMinutes`, its shooter now `nm` from the aim.
        // (Its delay as it is at `nowMinutes` (default: when it was planned): the weapon's fixed delay, and the
        // longer of the reload wait left (run down since the plan) and a submarine's rise (`riseSeconds`: read again from its depth; else
        // the planned one). A shot with no weapon keeps its planned time.)
        public static double LaunchAt(SalvoShot shot, double arrivalMinutes, double nm, double? nowMinutes = null, double? riseSeconds = null)
        {
            WeaponPicture weapon = shot.Weapon;
            if (weapon == null)
                return shot.LaunchAtMinutes;
            double fixedDelay = weapon.DelaySeconds - Math.Max(weapon.ReloadWaitSeconds, weapon.RiseSeconds);
            double elapsed = Math.Max(0, ((nowMinutes ?? shot.PlannedMinutes) - shot.PlannedMinutes) * 60);
            double wait = Math.Max(riseSeconds ?? weapon.RiseSeconds, Math.Max(0, weapon.ReloadWaitSeconds - elapsed));
            // ((Package E) Its launch error kept: Doctrine.JitterSeconds.)
            return arrivalMinutes - (shot.ShooterReadySeconds + fixedDelay + wait + Flight(weapon, nm) + shot.RippleSeconds / 2 - shot.JitterSeconds) / 60;
        }

        public static double SpeedOf(WeaponPicture weapon) => weapon.SpeedKn > 0 ? weapon.SpeedKn : DefaultMissileKn;

        private static bool InReach(WeaponPicture weapon, double nm) => nm <= weapon.RangeNm * InRangeShare + 1e-9 && nm >= weapon.MinRangeNm - 1e-9;

        // Its weapon for `target`: an anti-ship missile reaching where the target will be when it gets there; the most rounds first, then
        // the fastest. Null: none reaches.
        public static WeaponPicture WeaponFor(SalvoShooter shooter, ContactPicture target)
        {
            WeaponPicture best = null;
            foreach (WeaponPicture weapon in shooter.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.Rounds > 0))
            {
                double seconds = shooter.ReadySeconds + weapon.DelaySeconds + Flight(weapon, GeoPoint.DistanceNm(shooter.Position, target.Position));
                if (!InReach(weapon, GeoPoint.DistanceNm(shooter.Position, Predict(target, seconds / 60))))
                    continue;
                if (best == null || weapon.Rounds > best.Rounds || weapon.Rounds == best.Rounds && SpeedOf(weapon) > SpeedOf(best))
                    best = weapon;
            }
            return best;
        }

        // Where `target` will be `minutes` from now: led along its track's course and speed from where it was last seen (its age counted),
        // LeadCapMinutes at most; with none known, where it was.
        public static GeoPoint Predict(ContactPicture target, double minutes)
        {
            double lead = Math.Min(LeadCapMinutes, Math.Max(0, target.AgeMinutes + minutes));
            return target.CourseDeg is double course && target.SpeedKn is double speed && speed > 0.5 ? GeoPoint.Offset(target.Position, course, speed * lead / 60) : target.Position;
        }

        // Its doctrine's priority over its distance from the nearest shooter (as BattleCommander's target choice).
        // ((Package E) An unidentified ship at a formation's centre inferred a carrier by a doctrine that InfersCarrier.)
        // (Public: a campaign raid's shot chooses its target by it too, RaidWatch.)
        public static double Score(BattlePicture picture, Doctrine d, ContactPicture contact, List<SalvoShooter> shooters) =>
            d.PriorityOf(picture, contact)
            / (1 + shooters.Min(s => GeoPoint.DistanceNm(s.Position, contact.Position)) / BattleCommander.DistanceScaleNm);

        // (3.) What swamps `target`'s air defence (Defence) times the doctrine's SalvoFactor (FactorOn), at least its MinSalvo.
        public static int Needed(BattlePicture picture, Doctrine d, ContactPicture target) =>
            Math.Max(d.MinSalvo, (int)Math.Ceiling(FactorOn(target, d.SalvoFactor) * Defence(picture, d, target) - 1e-9));

        // ((1.0.1 salvosize: eight AS-4s had gone at one Perry) Against a ship its side has identified, at most IdentifiedPerPoint
        // missiles a point of its air defence, a salvo's and a strike's (AirCommander.PackageFor) alike: a doctrine's higher factor (the
        // Soviets' 3) capped there. An unidentified one keeps its doctrine's: its class (and its defence) not known.
        public const double IdentifiedPerPoint = 2;

        public static double FactorOn(ContactPicture target, double factor) => target.Identified ? Math.Min(factor, IdentifiedPerPoint) : factor;

        // (3.) The salvo on `target`: Needed on a live track, its Quality's share of it on a poorer one (one at least); none on a track of
        // quality 0. (Shared with a campaign raid's shot (RaidWatch), which `poorTrackAllowed` fires on such
        // a track all the same (it may fire on a poor track if it comes to it): Needed then, as on a live track.)
        public static int SalvoSize(BattlePicture picture, Doctrine d, ContactPicture target, bool poorTrackAllowed = false)
        {
            int needed = Needed(picture, d, target);
            double quality = Quality(d, target);
            if (quality <= 0)
                return poorTrackAllowed ? needed : 0;
            return quality >= 1 ? needed : Math.Max(1, (int)Math.Ceiling(needed * quality - 1e-9));
        }

        // The doctrine of the shooters' nation (the one with the most missiles among them); none: `fallback`.
        private static Doctrine DoctrineOf(IEnumerable<SalvoShooter> shooters, Doctrine fallback) =>
            shooters.OrderByDescending(s => s.Weapons.Sum(w => w.Rounds)).ThenBy(s => s.Tag, StringComparer.Ordinal).Select(s => s.Nation).FirstOrDefault(n => n != null) is string nation
                ? Doctrine.Of(nation) : fallback;

        private static string NameOf(ContactPicture target) => target.Identified ? $"the {target.Name}" : "a surface contact (unidentified)";

        // A shooter, its weapon at a target, the rounds it puts in.
        private sealed class Aim
        {
            public readonly SalvoShooter Shooter;
            public readonly WeaponPicture Weapon;
            public readonly int Rounds;

            public Aim(SalvoShooter shooter, WeaponPicture weapon, int rounds)
            {
                Shooter = shooter;
                Weapon = weapon;
                Rounds = rounds;
            }
        }
    }
}
