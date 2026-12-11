using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (Allied battle AI, package 2) The allies' fire kept clear of the player's units.
    // The game's seekers do not tell sides apart (game 0.9.3, the game's SeekerBase.isValidTarget refuses only an anti-radiation
    // round's own taskforce, and only command- and wire-guided rounds leave their own taskforce's contacts out), so an anti-ship missile
    // or a homing torpedo released near a friend of another side can take it. The one rule, for every shot the commander plans:
    //
    //   no anti-ship missile is fired, at a target or at a point, and no ASW weapon or torpedo is dropped or fired, when one of the
    //   units of its own campaign side under another commander (BattlePicture.Friends: for the allied commander, the player's) that
    //   the weapon could take lies within a keep-clear radius of the aim (the target's position, or the datum).
    //
    // "Could take":
    // - an anti-ship missile (AntiShip): a surface ship, or a submarine on the surface (SurfacedM: one whose depth was not read counts
    //   as surfaced);
    // - an ASW weapon dropped by an aircraft, a torpedo or a depth charge (Asw): a submarine, at any depth;
    // - a submarine's torpedo (Torpedo): a submarine, and a surface ship when the shot is at a ship or the torpedo also takes ships.
    // The radii: AswNm for ASW weapons and torpedoes; an anti-ship missile's from the round itself (AntiShipRadiusNm).
    // What the game does (game 0.9.3): a cruising missile's terminal phase begins once it is within
    // AmmunitionParameters._terminalApproachDist of its aim (Seapower/Missile.cs: `magnitude < missile._ap._terminalApproachDist`),
    // where its seeker is switched on (`missile._seeker.setActive(active: true)`), and the seeker then takes any echo in its cone
    // within _seekerActiveRange, with no test of the side (Seapower/ActiveRadarSeeker.cs: `_distanceToSensorInUnity >
    // _ap._seekerActiveRange` is all that leaves an echo out, beside its range gate's first seconds). So:
    // - a shot at a TARGET keeps clear the larger of AntiShipNm and the round's seeker switch-on distance plus SeekerMarginNm
    //   (WeaponPicture.SeekerOnNm: [Guidance] TerminalApproachDist, which IS what WeaponPicture.TerminalNm reads, but raw: TerminalNm
    //   is zeroed for a lofting round, whose seeker switches on there all the same): Harpoon and SS-N-22 8 nm, so 10; Tomahawk
    //   anti-ship 14, so 16; AS-6 18, 20; SS-N-9 21, 23; SS-N-19 30, 32; AS-4 32, 34. A round its launcher guides on its way
    //   (MidCourseCorrection radio command or datalink) switches its seeker on within its seeker's range of the aim already
    //   (Seapower/BearingLaunchPrediction.cs: ShouldActivateMissileSeeker), so its switch-on distance is the larger of the two (the
    //   Game layer's readers fold it into SeekerOnNm): SS-N-12 25, so 27; SS-N-3b 50, so 52;
    // - a shot at a POINT (a datum, an ESM fix, a stalled strike's datum shot, a salvo's rest re-issued on a stale track) keeps clear
    //   the larger of that and the round's seeker range (WeaponPicture.SeekerNm: the larger of SeekerActiveRange and
    //   SeekerPassiveRange, as the game's own BearingLaunchPrediction takes a seeker's reach), because a round that finds nothing
    //   at its aim flies on with its seeker open: Harpoon 20, SS-N-9 23 (22), SS-N-12 27 (25), SS-N-19 35, AS-4 40, Tomahawk 50,
    //   SS-N-3b 52 (50), AS-6 160;
    // - a round is never farther from its aim than it was fired from, so its switch-on distance counts up to its reach at most
    //   (a semi-active or command-guided round's file gives 1,000: on from its launch; Sea Skua, reach 13.5: 15.5);
    // - a salvo of mixed rounds keeps its largest radius clear; a shooter's own single shots (KeptClear) its own rounds' largest;
    // - a round whose figures were not read (-1) keeps every friend it could take clear, wherever it is: the shot is held.
    // - (self-defence allowed) one exception: an allied unit under missile attack may fire back at its
    //   attacker, at the attacker itself, when no friend its missile could take lies within the round's switch-on distance of it, no
    //   margin, no floor (SelfDefence, below; the Game layer reads who attacks whom).
    // A commander with no friends in its picture (every enemy side) is never held: every function here answers null for it.
    // (The game's own single anti-ship missile shots of every allied object, ship, boat, aircraft, helicopter
    // or coastal battery, are held at the targets kept clear of its rounds (ShotRadii and KeptClearOf here; the Game layer's sweep,
    // BattleSession.KeepShotsClear, and the salvo hold, HoldsAntiShipFire: every auto-engage choice of an anti-ship missile asks the
    // test it patches, game 0.9.3, AI.SelectLauncherAmmoForAutoEngage.)
    // Not covered: guns; SAMs fired at ships (the game blocks that for the player's ships alone); air-to-air weapons; SEAD's
    // anti-radiation shots (they home on a radar that radiates, named by the guard on its taskforce); bombs and rockets; a campaign
    // raid's datum shot (RaidWatch: the enemy's raids alone); torpedoes and depth charges the game's own AI fires or drops by itself
    // (a boat's own torpedo attack, a ship's ASW weapons); and everything once the allies are given back or the battle falls back,
    // but for the game's own air strikes from an allied deck, which stay held off whatever is given back
    // (BattleSession.ReleaseAirOps, ReleaseAllies: AirStrike's MissileAttack gives engage tasks of its own, which no rule here sees). Nor the commander's own missile strike once its attack run has begun (the game's
    // MissileAttack.BeginAttack): AirCommander no longer calls it back by this rule and its engage tasks bypass the salvo hold, so
    // a friend who comes within the radius during the run is not kept clear; the window is the run's length.
    // An offensive jam order has its own form of the rule (Jam: the jammer's reach and cone).
    // A shot held is told once a spell (KeepClearNote, under the allied commander's prefix) and tried again at each look.
    internal static class KeepClear
    {
        // AntiShipNm: the least an anti-ship missile keeps clear; SeekerMarginNm: what is added to its seeker's switch-on distance.
        public const double AntiShipNm = 10, SeekerMarginNm = 2, AswNm = 3;
        // A boat no deeper than this is on the surface, to a radar seeker.
        public const double SurfacedM = 5;

        // (Allied battle AI, package 2) The radius an anti-ship round keeps clear of its aim (nm), from
        // its seeker's switch-on distance (`seekerOnNm`), its seeker's range (`seekerNm`) and its reach (`reachNm`; 0: not known),
        // at a target or, `atPoint`, at a point (the header's rule). Not read (a negative figure): unbounded, the shot is held
        // whatever the distance.
        public static double AntiShipRadiusNm(double seekerOnNm, double seekerNm, double reachNm, bool atPoint)
        {
            if (!(seekerOnNm >= 0) || !(seekerNm >= 0))
                return double.PositiveInfinity;
            double on = reachNm > 0 ? Math.Min(seekerOnNm, reachNm) : seekerOnNm;
            double radius = Math.Max(AntiShipNm, on + SeekerMarginNm);
            return atPoint ? Math.Max(radius, seekerNm) : radius;
        }

        public static double AntiShipRadiusNm(WeaponPicture weapon, bool atPoint) =>
            weapon == null ? double.PositiveInfinity : AntiShipRadiusNm(weapon.SeekerOnNm, weapon.SeekerNm, weapon.RangeNm, atPoint);

        // Several rounds' (a mixed salvo's, a shooter's own): the largest. None: not read.
        public static double AntiShipRadiusNm(IEnumerable<WeaponPicture> weapons, bool atPoint)
        {
            double radius = -1;
            foreach (WeaponPicture weapon in weapons ?? Enumerable.Empty<WeaponPicture>())
                radius = Math.Max(radius, AntiShipRadiusNm(weapon, atPoint));
            return radius < 0 ? double.PositiveInfinity : radius;
        }

        // ((Allied battle AI, package 2: self-defence allowed) The one exception to the rule for
        // anti-ship missiles: an allied unit under missile attack (UnitPicture.AttackedBy: a hostile anti-ship missile inbound at it
        // now, or within SelfDefenceMinutes, launched by a platform its side holds a track on) may fire back at that attacker, at the
        // attacker itself (a shot at a target with a live track; a point, a datum or an ESM fix, never), when the nearest of the
        // player's units its missile could take is beyond the round's seeker switch-on distance from the attacker
        // (SwitchOnNm: no SeekerMarginNm, no AntiShipNm floor: about 8 nm for a Harpoon, 24 to 32 for the big Soviet missiles). Some
        // risk to the player's ships remains, by design. A round not read: never excepted. Nothing for an enemy side (it
        // has no friends, so nothing of it is ever held to begin with).
        public const double SelfDefenceMinutes = 5;

        // The distance a round switches its seeker on at (capped at its reach, as AntiShipRadiusNm takes it); not read: unbounded.
        public static double SwitchOnNm(WeaponPicture weapon) =>
            weapon == null || !(weapon.SeekerOnNm >= 0) ? double.PositiveInfinity : weapon.RangeNm > 0 ? Math.Min(weapon.SeekerOnNm, weapon.RangeNm) : weapon.SeekerOnNm;

        // Several rounds' (a salvo's, a shooter's own): the largest; none: unbounded.
        public static double SwitchOnNm(IEnumerable<WeaponPicture> weapons)
        {
            double on = -1;
            foreach (WeaponPicture weapon in weapons ?? Enumerable.Empty<WeaponPicture>())
                on = Math.Max(on, SwitchOnNm(weapon));
            return on < 0 ? double.PositiveInfinity : on;
        }

        // The exception asked: null when a shot at `attacker` (where its side holds it) may go in self-defence (no friend its missile
        // could take within `switchOnNm` of it); else the friend that still holds it.
        public static Held SelfDefence(IEnumerable<Friend> friends, GeoPoint attacker, double switchOnNm) => AntiShip(friends, attacker, switchOnNm);

        // Whether `unit` is under missile attack by the contact `key` (its picture's AttackedBy).
        public static bool AttackedBy(UnitPicture unit, string key) => unit?.AttackedBy != null && key != null && unit.AttackedBy.Contains(key);

        // The text the allied commander logs when the exception lets a shot go.
        public static string FiresBack(string attacker, Friend nearest, GeoPoint at) =>
            $"fires back at {attacker} in self-defence: {nearest.Name} is {GeoPoint.DistanceNm(nearest.At, at):0.0} nm from it";

        // The friend its missile could take nearest the attacker (for FiresBack); null: none.
        public static Friend? NearestTakeable(IEnumerable<Friend> friends, GeoPoint at) =>
            (friends ?? Enumerable.Empty<Friend>()).Where(f => !f.Submarine || f.Surfaced).OrderBy(f => GeoPoint.DistanceNm(f.At, at)).Cast<Friend?>().FirstOrDefault();

        // One of the friends' units as the rule needs it: who, where, a submarine or not, on the surface or not.
        internal readonly struct Friend
        {
            public readonly string Name;
            public readonly GeoPoint At;
            public readonly bool Submarine, Surfaced;

            public Friend(string name, GeoPoint at, bool submarine, bool surfaced)
            {
                Name = name;
                At = at;
                Submarine = submarine;
                Surfaced = surfaced;
            }
        }

        // A shot held: the friend nearest the aim that the weapon could take, how far from the aim it is, the radius kept clear.
        internal sealed class Held
        {
            public string Name;
            public double Nm, RadiusNm;
            // "<friend's name> is within N nm of the aim": what a held shot's line says after "holds its fire: " (a jam's: "<friend's
            // name> is in its jammer's cone, N nm off").
            public string Text;
        }

        // (Allied battle AI, package 2) An offensive jam order kept clear of its friends: the game jams every unit
        // within the jammer's reach and cone that is not of the jammer's own taskforce, whatever the relation (game 0.9.3,
        // the game's SensorSystemECM: only `_taskforce == _baseObject._taskforce` and submerged units are left out), so an ally's
        // jammer would blind the player's radars. No jam order is given while a friend's ship, surfaced boat or aircraft aloft lies
        // within the jammer's reach (`reachNm`: its ECM's own, the Game layer's read) and within half its cone (`coneDeg`) plus
        // JamConeMarginDeg of the line from the jammer to its aim. Null: clear (always so with no friends).
        public const double JamConeMarginDeg = 10;
        // ((Allied battle AI, package 2) A jammer held is started again only once every friend is clear of it by
        // JamRestartNm more of reach and JamRestartDeg more of bearing on each side (the Game layer asks Jam with `reachNm` +
        // JamRestartNm and `coneDeg` + 2 x JamRestartDeg): a stand-off jammer on its racetrack, or his CAP at the cone's edge, does not
        // switch it on and off at each leg.)
        public const double JamRestartNm = 2, JamRestartDeg = 5;

        public static Held Jam(IEnumerable<Friend> friends, GeoPoint jammer, GeoPoint aim, double reachNm, double coneDeg)
        {
            double axis = GeoPoint.BearingDeg(jammer, aim), half = Math.Min(180, coneDeg / 2 + JamConeMarginDeg);
            Held nearest = null;
            foreach (Friend friend in friends ?? Enumerable.Empty<Friend>())
            {
                if (friend.Submarine && !friend.Surfaced)
                    continue;
                double nm = GeoPoint.DistanceNm(jammer, friend.At);
                if (nm > reachNm + 1e-9)
                    continue;
                double off = Math.Abs((GeoPoint.BearingDeg(jammer, friend.At) - axis + 540) % 360 - 180);
                if ((nm < 0.5 || off <= half + 1e-9) && (nearest == null || nm < nearest.Nm))
                    nearest = new Held { Name = friend.Name, Nm = nm, RadiusNm = reachNm, Text = $"{friend.Name} is in its jammer's cone, {nm:0} nm off" };
            }
            return nearest;
        }

        // A picture's friends as the rule needs them (none for an enemy side).
        public static List<Friend> FriendsOf(BattlePicture picture) =>
            picture.Friends.SelectMany(f => f.Units.Select(u => new Friend(u.Name ?? f.Name, u.Position, f.Submarine, !f.Submarine || u.DepthM <= SurfacedM + 1e-9))).ToList();

        // The rule, on any friends (the Game layer's fresh positions as a shot is given, BattleSession.Salvo): null: clear.
        // (`radiusNm`: the round's own, AntiShipRadiusNm.)
        public static Held AntiShip(IEnumerable<Friend> friends, GeoPoint aim, double radiusNm) => Near(friends, aim, radiusNm, f => !f.Submarine || f.Surfaced);

        public static Held Asw(IEnumerable<Friend> friends, GeoPoint aim) => Near(friends, aim, AswNm, f => f.Submarine);

        public static Held Torpedo(IEnumerable<Friend> friends, GeoPoint aim, bool takesShips) => Near(friends, aim, AswNm, f => f.Submarine || takesShips);

        // The rule, on a commander's picture (where its shots are planned): null: clear, always so with no friends.
        // (An anti-ship shot's radius from the rounds that would be fired (`weapons`: the largest), at a
        // target or, `atPoint`, at a point; nothing is worked out, nor allocated, for a picture with no friends.)
        public static Held AntiShip(BattlePicture picture, GeoPoint aim, IEnumerable<WeaponPicture> weapons, bool atPoint) =>
            picture.Friends.Count == 0 ? null : AntiShip(FriendsOf(picture), aim, AntiShipRadiusNm(weapons, atPoint));

        public static Held Asw(BattlePicture picture, GeoPoint aim) => picture.Friends.Count == 0 ? null : Asw(FriendsOf(picture), aim);

        public static Held Torpedo(BattlePicture picture, GeoPoint aim, bool takesShips) => picture.Friends.Count == 0 ? null : Torpedo(FriendsOf(picture), aim, takesShips);

        // The surface contacts each of its units may fire no anti-ship missile at now (a friend it could take within the radius of
        // where its side holds them), by the unit's tag, their keys: the Game layer holds the game's own single anti-ship shots of
        // its shooters at those too. (The radius a unit's own: the largest of the anti-ship rounds it has
        // left, at a target; a Kirov's reaches farther than a Krivak's.) Empty with no friends.
        // (Every ship and boat of the picture's own, not only those of the groups the commander drives nor its
        // salvo shooters: a convoy and its escort, a landing, a group leaving (Withdraw: home for fuel, weapons or repairs, avoiding
        // contact, in transit), a ship detached home (Detachments) and a boat clearing its datum or leaving fire under the game's own
        // auto-engage, which the Game layer's hold asks of each, salvo shooter or not: BattleSession.HoldsAntiShipFire.)
        // ((Self-defence) Less the attackers each unit may fire back at (ShotSelfDefence).)
        public static Dictionary<string, List<string>> KeptClear(BattlePicture picture) =>
            picture.Friends.Count == 0 ? new Dictionary<string, List<string>>()
                : KeptClearOf(ShotRadii(picture), picture.Contacts.Where(c => c.Kind == TrackKind.Surface).Select(c => (c.Key, c.Position)), FriendsOf(picture),
                              ShotSelfDefence(picture));

        // ((Self-defence) The switch-on distance each ship and boat of the picture's own fires back with (the
        // largest of the anti-ship rounds it has left), by tag, for the Game layer's half-second refresh. Empty with no friends.)
        public static Dictionary<string, double> ShotSwitchOnNm(BattlePicture picture)
        {
            var on = new Dictionary<string, double>();
            if (picture.Friends.Count == 0)
                return on;
            foreach (UnitPicture unit in picture.Groups.SelectMany(g => g.Units).Concat(picture.Detached).Concat(picture.Submarines))
            {
                List<WeaponPicture> rounds = unit.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.Rounds > 0).ToList();
                if (rounds.Count > 0)
                    on[unit.Tag] = SwitchOnNm(rounds);
            }
            return on;
        }

        // ((Self-defence) For KeptClearOf: the switch-on distance a unit of the picture's own fires back at
        // a contact with (SwitchOnNm of the anti-ship rounds it has left), when that contact is its attacker (AttackedBy) and held
        // live (a track of no age and not ESM alone: a shot at the target, never at a point); else -1 (no exception). Null with no
        // friends.)
        public static Func<string, string, double> ShotSelfDefence(BattlePicture picture)
        {
            if (picture.Friends.Count == 0)
                return null;
            Dictionary<string, UnitPicture> units = picture.Groups.SelectMany(g => g.Units).Concat(picture.Detached).Concat(picture.Submarines)
                .Where(u => u.AttackedBy != null && u.AttackedBy.Count > 0).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            if (units.Count == 0)
                return null;
            var live = new HashSet<string>(picture.Contacts.Where(c => c.AgeMinutes <= 1e-9 && !c.EsmOnly).Select(c => c.Key));
            return (tag, key) => units.TryGetValue(tag, out UnitPicture unit) && AttackedBy(unit, key) && live.Contains(key)
                ? SwitchOnNm(unit.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.Rounds > 0)) : -1;
        }

        // ((Allied battle AI, package 2) The radius each ship and boat of the picture's own keeps clear for its
        // single shots, by tag: the largest of the anti-ship rounds it has left, at a target (none: not listed). Empty with no
        // friends. The Game layer adds every other allied unit able to fire an anti-ship missile through the game's auto-engage
        // (aircraft, helicopters, coastal batteries), each by its own rounds as the game has them (BattleSession.KeepShotsClear).)
        public static Dictionary<string, double> ShotRadii(BattlePicture picture)
        {
            var radii = new Dictionary<string, double>();
            if (picture.Friends.Count == 0)
                return radii;
            foreach (UnitPicture unit in picture.Groups.SelectMany(g => g.Units).Concat(picture.Detached).Concat(picture.Submarines))
            {
                List<WeaponPicture> rounds = unit.Weapons.Where(w => w.Kind == WeaponKind.AntiShip && w.Rounds > 0).ToList();
                if (rounds.Count > 0)
                    radii[unit.Tag] = AntiShipRadiusNm(rounds, atPoint: false);
            }
            return radii;
        }

        // (The rule for single shots, on any shooters and targets (Core's picture at a look, the Game layer's
        // objects every half second): for each shooter, by its radius (`radii`), the targets (`targets`: each with where its side
        // holds it) a friend its missiles could take lies within that radius of; a shooter with none is not listed. Worked out once
        // a radius. Nothing with no friends.)
        // ((Self-defence) `selfDefenceNm`: for a shooter and a target, the switch-on distance it may fire back
        // at that target with (it is its attacker, held live), else negative: a held target is let go when no friend its missile could
        // take lies within that distance of it (SelfDefence); `firesBack` is told each one let go (shooter, target, where it is).)
        public static Dictionary<TShooter, List<TTarget>> KeptClearOf<TShooter, TTarget>(IReadOnlyDictionary<TShooter, double> radii,
            IEnumerable<(TTarget Target, GeoPoint At)> targets, IList<Friend> friends, Func<TShooter, TTarget, double> selfDefenceNm = null,
            Action<TShooter, TTarget, GeoPoint> firesBack = null)
        {
            var kept = new Dictionary<TShooter, List<TTarget>>();
            if (friends == null || friends.Count == 0 || radii.Count == 0)
                return kept;
            List<(TTarget Target, GeoPoint At)> all = targets.ToList();
            var within = new Dictionary<double, List<(TTarget Target, GeoPoint At)>>();
            var keys = new Dictionary<double, List<TTarget>>();
            foreach (KeyValuePair<TShooter, double> shooter in radii)
            {
                if (!within.TryGetValue(shooter.Value, out List<(TTarget Target, GeoPoint At)> held))
                {
                    within[shooter.Value] = held = all.Where(t => AntiShip(friends, t.At, shooter.Value) != null).ToList();
                    keys[shooter.Value] = held.Select(t => t.Target).ToList();
                }
                List<TTarget> mine = keys[shooter.Value];
                if (selfDefenceNm != null)
                    foreach ((TTarget Target, GeoPoint At) t in held)
                        if (selfDefenceNm(shooter.Key, t.Target) is double on && on >= 0 && SelfDefence(friends, t.At, on) == null)
                        {
                            if (ReferenceEquals(mine, keys[shooter.Value]))
                                mine = mine.ToList();
                            mine.Remove(t.Target);
                            firesBack?.Invoke(shooter.Key, t.Target, t.At);
                        }
                if (mine.Count > 0)
                    kept[shooter.Key] = mine;
            }
            return kept;
        }

        private static Held Near(IEnumerable<Friend> friends, GeoPoint aim, double radiusNm, Func<Friend, bool> takes)
        {
            Held nearest = null;
            foreach (Friend friend in friends ?? Enumerable.Empty<Friend>())
            {
                if (!takes(friend))
                    continue;
                double nm = GeoPoint.DistanceNm(friend.At, aim);
                if (nm <= radiusNm + 1e-9 && (nearest == null || nm < nearest.Nm))
                    nearest = new Held
                    {
                        Name = friend.Name, Nm = nm, RadiusNm = radiusNm,
                        // (A round whose seeker's figures were not read: held wherever the friend is.)
                        Text = double.IsInfinity(radiusNm) ? $"{friend.Name} is {nm:0} nm from the aim and its missile's seeker was not read"
                            : $"{friend.Name} is within {radiusNm:0} nm of the aim",
                    };
            }
            return nearest;
        }

        // A held shot told once a spell (`told`: the commander's told-once set; `key`: the shot's), and free to be told again once it
        // is no longer held.
        public static void Tell(HashSet<string> told, string key, List<CommandOrder> orders, string text)
        {
            if (told.Add("keep clear: " + key))
                orders.Add(new KeepClearNote { Text = text });
        }

        public static void Free(HashSet<string> told, string key) => told.Remove("keep clear: " + key);
    }

    // A shot held by the keep-clear rule, for the log ("... holds its fire: <friend's name> is within N nm of the aim").
    internal sealed class KeepClearNote : CommandOrder
    {
        public string Text;

        public KeepClearNote() => GroupId = -1;

        public override string Describe() => Text;
    }
}
