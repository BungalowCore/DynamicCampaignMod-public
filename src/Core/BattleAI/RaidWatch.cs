using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (Bombers circled until the end and never fired) A campaign raid flies to
    // one waypoint with its radars off, and the game's AI fires only at a track its side has classified hostile (AI.IdentifiedAsHostile), so with nothing to classify
    // its target it orbited there. No raid was the commander's (its strikes are the deck-launched ones). Now, at a look:
    // - as it reaches its point (the game has it loitering, or within ArrivedNm), the radars of those aboard that have one come on (a ScoutRadarOrder, held on as a scout's);
    // - FireAfterMinutes later, if the game hasn't begun firing, its missiles go at a datum, as a carrier strike's on a poor track (AirCommander: they may
    //   fire on a poor track if it comes to it): a ship track its own side holds, no older than its doctrine's DatumStrikeMinutes and within its missile's reach,
    //   led along the track's course to the missile's arrival; (one on the group it was sent at first, else by its doctrine's priority
    //   as its ships choose, and only as many missiles as its ships' salvo on it would be). A raid on a base fires at the base, a fixed place. Bombs and rockets have no datum to go at;
    // - HomeAfterShotMinutes after its shot, home (the game's own Winchester or BattleSession.CheckStrikes may send it sooner); with nothing to fire at by GiveUpMinutes
    //   on its point, home with its weapons.
    // Only the side's own tracks (ContactPicture), no cheating. The Game layer reads the raids (BattleSession.ReadRaids) and carries the orders out.
    internal sealed class RaidPicture
    {
        public string Key, Name, Nation;
        public GeoPoint Leader;
        // Its waypoint, and (a raid on a base) the base, its datum.
        public GeoPoint? Waypoint, Base;
        // The game has it loitering past its last waypoint; an engage task or a weapon aligning (the game firing); going home.
        public bool Loitering, Busy, Leaving;
        // Its missile for its target (MissileOf) and how many the raid has aboard; null: bombs, rockets, or none left.
        public int Missiles;
        public WeaponPicture Missile;
        // Those aboard with a working search radar not on now.
        public readonly List<(string Key, string Type)> RadarsOff = new List<(string, string)>();
        // (The units of the group it was sent at (its campaign strike's target, a field sortie's
        // RaidTargetId), by tag: its tracks on them come first. Empty: none known.)
        public readonly HashSet<string> TargetKeys = new HashSet<string>();
    }

    internal sealed class RaidMemory
    {
        public double? ArrivedAt, FiredAt;
        public bool Done;
    }

    // Every aircraft of a raid fires its missiles at a datum.
    internal sealed class RaidDatumOrder : CommandOrder
    {
        public string RaidKey, Name, Ammo, TargetName;
        public GeoPoint Aim;
        public double AgeMinutes, RangeNm;
        // (How many of its missiles go, the raid's aircraft together (the salvo sized as the ships'
        // are, SalvoPlanner.SalvoSize); 0: all aboard (a base).)
        public int Rounds;

        public RaidDatumOrder() => GroupId = -1;

        public override string Describe() => $"{Name} fires {(Rounds > 0 ? $"{Rounds} of " : "")}its {Ammo} at the datum of {TargetName} (its track {AgeMinutes:0} min old), {RangeNm:0} nm off ({Reason})";
    }

    internal sealed class RaidHomeOrder : CommandOrder
    {
        public string RaidKey, Name;

        public RaidHomeOrder() => GroupId = -1;

        public override string Describe() => $"{Name} goes home ({Reason})";
    }

    internal static class RaidWatch
    {
        // (15 min, then home.) ArrivedNm: as a waypoint counts as reached; FireAfterMinutes: its radar's time to find something, and the game's to fire on
        // what its side has classified; HomeAfterShotMinutes: its missiles' time to get away (BattleSession.DatumSeconds for a carrier strike).
        public const double ArrivedNm = 10, FireAfterMinutes = 5, GiveUpMinutes = 15, HomeAfterShotMinutes = 3;

        public static bool OnStation(RaidPicture raid) => raid.Loitering || raid.Waypoint is GeoPoint point && GeoPoint.DistanceNm(raid.Leader, point) <= ArrivedNm + 1e-9;

        public static void Look(BattlePicture picture, Doctrine d, AirMemory air, List<CommandOrder> orders)
        {
            double now = picture.Minutes;
            foreach (RaidPicture raid in picture.Raids.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                if (!air.Raids.TryGetValue(raid.Key, out RaidMemory m))
                    air.Raids[raid.Key] = m = new RaidMemory();
                if (m.Done || raid.Leaving)
                    continue;
                if (m.ArrivedAt == null)
                {
                    if (!OnStation(raid))
                        continue;
                    m.ArrivedAt = now;
                    foreach (var (key, type) in raid.RadarsOff.OrderBy(r => r.Key, StringComparer.Ordinal))
                        orders.Add(new ScoutRadarOrder { Key = key, Type = type, On = true, Rule = "raid", Reason = $"{raid.Name} at its point: radar on to find its target" });
                }
                if (m.FiredAt is double fired)
                {
                    if (now - fired >= HomeAfterShotMinutes - 1e-9)
                    {
                        m.Done = true;
                        orders.Add(new RaidHomeOrder { RaidKey = raid.Key, Name = raid.Name, Reason = "its shot at the datum is away" });
                    }
                    continue;
                }
                if (raid.Busy)
                    continue;
                double waited = now - m.ArrivedAt.Value;
                if (waited >= FireAfterMinutes - 1e-9 && Shot(picture, d, raid) is RaidDatumOrder shot)
                {
                    m.FiredAt = now;
                    orders.Add(shot);
                    continue;
                }
                if (waited >= GiveUpMinutes - 1e-9)
                {
                    m.Done = true;
                    orders.Add(new RaidHomeOrder { RaidKey = raid.Key, Name = raid.Name, Reason = $"nothing to fire at after {GiveUpMinutes:0} min at its point" });
                }
            }
        }

        // Its shot now, if it has one: at its base, or at a ship track its side holds that is fresh enough for its doctrine and within its missile's reach.
        private static RaidDatumOrder Shot(BattlePicture picture, Doctrine d, RaidPicture raid)
        {
            if (raid.Missile == null || raid.Missiles <= 0)
                return null;
            bool InReach(double nm) => nm >= raid.Missile.MinRangeNm - 1e-9 && nm <= raid.Missile.RangeNm + 1e-9;
            if (raid.Base is GeoPoint field)
            {
                double fieldNm = GeoPoint.DistanceNm(raid.Leader, field);
                return !InReach(fieldNm) ? null : new RaidDatumOrder
                {
                    RaidKey = raid.Key, Name = raid.Name, Ammo = raid.Missile.Ammo, TargetName = "its base", Aim = field, RangeNm = fieldNm, Reason = "at its launch point, the game has fired nothing at it",
                };
            }
            // ((A picket on the threat axis had soaked a whole regiment) A track on the group it was sent at
            // first, then by its doctrine's priority over distance as its ships choose (SalvoPlanner.Score), and as many missiles as its
            // ships would fire at that track (SalvoPlanner.SalvoSize), the rest kept.)
            var from = new List<SalvoShooter> { new SalvoShooter { Position = raid.Leader } };
            ContactPicture ship = picture.Contacts
                .Where(c => c.Kind == TrackKind.Surface && c.AgeMinutes <= d.DatumStrikeMinutes + 1e-9 && InReach(GeoPoint.DistanceNm(raid.Leader, c.Position)))
                .OrderByDescending(c => raid.TargetKeys.Contains(c.Key)).ThenByDescending(c => SalvoPlanner.Score(picture, d, c, from))
                .ThenBy(c => GeoPoint.DistanceNm(raid.Leader, c.Position)).ThenBy(c => c.Key, StringComparer.Ordinal).FirstOrDefault();
            if (ship == null)
                return null;
            double nm = GeoPoint.DistanceNm(raid.Leader, ship.Position);
            int rounds = Math.Min(raid.Missiles, SalvoPlanner.SalvoSize(picture, d, ship, poorTrackAllowed: true));
            return new RaidDatumOrder
            {
                RaidKey = raid.Key, Name = raid.Name, Ammo = raid.Missile.Ammo, TargetName = ship.Name ?? ship.Key, Aim = SalvoPlanner.Predict(ship, SalvoPlanner.Flight(raid.Missile, nm) / 60),
                AgeMinutes = ship.AgeMinutes, RangeNm = nm, Rounds = rounds,
                Reason = $"{d.Name}: at its point, the game holds its fire for a classified track; it fires on one up to {d.DatumStrikeMinutes:0} min old, then home",
            };
        }

        // The raid's missile for its target, the one it carries most of: for ships an anti-ship one, for a base one for targets ashore; not an anti-radiation missile (the SEAD's),
        // bombs or rockets (no datum to fire at). Null with none. `aboard`: rounds by ammunition, the raid's aircraft added together.
        public static WeaponPicture MissileOf(IUnitCatalog catalog, IEnumerable<KeyValuePair<string, int>> aboard, bool atBase)
        {
            var best = aboard.Where(a => a.Value > 0).Select(a => (a.Key, Rounds: a.Value, Spec: catalog.Weapon(a.Key)))
                .Where(a => a.Spec != null && a.Spec.Category == AmmoCategory.Missile && !a.Spec.AntiRadiation && (atBase ? a.Spec.Land : a.Spec.Asuw && a.Spec.PrimaryAsuw))
                .OrderByDescending(a => a.Rounds).ThenBy(a => a.Key, StringComparer.Ordinal).FirstOrDefault();
            return best.Spec == null ? null : new WeaponPicture
            {
                Ammo = best.Key, Kind = WeaponKind.AntiShip, AtShips = !atBase, RangeNm = best.Spec.RangeNm, MinRangeNm = best.Spec.MinRangeNm, SpeedKn = best.Spec.SpeedKnots, Rounds = best.Rounds,
            };
        }
    }
}
