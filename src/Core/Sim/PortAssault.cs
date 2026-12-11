using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework I4) The battle ashore at a port, its pure parts (Invasions.Ashore has
    // the flow; Data/PortAssaultTables the vehicles):
    // - WHERE THEY STAND (Place; the troops are ashore from the start of the battle, the game having no landing): on the
    //   game's own DEM (Geo/Seabed, 1/120° a pixel, some half a mile; the campaign's heightmap where it has none), as the I-1 to I-4 test
    //   missions were written: the garrison on land pixels round the port (GarrisonNm out, further while short of room), the landing force
    //   on land pixels round a beach (its anchor) BeachFromNm to BeachToNm from the port on the side the landing comes from (on
    //   the sea side of the garrison), a coast pixel, with a dry straight drive to the port preferred (the game's land units drive
    //   straight lines and stop at the water), never within ApartNm of the garrison's ring. A pixel is land at LandM up, inland with its eight
    //   neighbours InlandM up (half a mile from the water at worst); two units a pixel, PairNm apart. Pure: tested on made-up heights and on
    //   the real DEM (PortAssaultTests).
    // - THE GROUND EXCHANGE (Ground; auto-resolve plays the same rules: the naval exchange, then a ground exchange of the same
    //   units with naval gunfire support): after the auto-resolve's naval exchange (WeaponExchange, every unit of the battle in it, the
    //   land units among them), the land units still standing on both sides fight GroundRounds rounds at most: each fires once a round,
    //   hitting with KillPerPoint its ground rating (PortAssaultTables.GroundRating), times its side's gunfire support (1 + the support,
    //   Invasions' SupportPerAsuw a point of the anti-surface ratings of its side's surviving gun-armed ships in the battle, closing in to
    //   support, Invasions.Support; SupportCap at most) and, the defender's, DugIn; a hit destroys one of the other side's land units still standing, at random (seeded: the same
    //   battle, the same outcome). Over when one side has none left, or after GroundRounds (the attack then stalls: no capture).
    // - WHAT IS LEFT (StrengthAfter, Formations; the number of divisions follows the strength of the landing; 5
    //   surviving battalions make one division): a battalion's strength the share of its vehicles' ratings still standing (of what it
    //   fielded, times what it had before); under BrokenShare it is gone. Every 5 surviving battalions (Invasions.PortBattalions) make a
    //   division, the rest a brigade, each at its battalions' mean strength.
    internal static class PortAssault
    {
        public const double GarrisonNm = 1.2, BeachFromNm = 2.2, BeachToNm = 4.5, BeachIdealNm = 3, LandingNm = 1.5, MostNm = 3.5, ApartNm = 0.6;
        public const double LandM = 2, InlandM = 1, HighestM = 250, PairNm = 0.15, DryStepNm = 0.1, CloserNm = 0.3;
        public const int GroundRounds = 10;
        // (The odds, PortAssaultTests: 5 US Marine battalions take a minor port's 2 battalions and batteries nearly always; a naval base's 3 two
        // times in five unsupported, three in five with an amphibious group's own guns (+13 %), more than four in five with two gun escorts
        // (+40 %); 2 battalions never; 15 a depot's 5 always.)
        public const double KillPerPoint = 0.08, MostKill = 0.6, DugIn = 1.7, BrokenShare = 0.2;

        // Where a battle's land units ashore stand: the garrison's spots, the landing's, the beach they hold, and for each landing spot
        // whether its straight drive to the port is dry (then its waypoint, Aims).
        internal sealed class Placed
        {
            public readonly List<GeoPoint> Garrison = new List<GeoPoint>(), Landing = new List<GeoPoint>();
            public GeoPoint Beach;
            public bool BeachFound;
            public readonly List<GeoPoint?> Aims = new List<GeoPoint?>();
        }

        // (See the class) `heightM`: the ground's height at a point (metres; below 0 the sea); `port`; `from`: where the landing comes from
        // (its group's place at sea); how many of each. ((A landing from the Black Sea at Istanbul stood on the Asian
        // shore, the garrison in Europe; for the ports in the chunks the game stamps only) `dryToGarrison`: where the port's own
        // point is water (a harbour's), a beach's dry drive is judged to the garrison's ground (its spot nearest the port) instead of to that
        // point, which no beach reaches dry: one across the water from the garrison keeps its penalty.)
        public static Placed Place(Func<GeoPoint, double> heightM, GeoPoint port, GeoPoint from, int garrison, int landing, bool dryToGarrison = false)
        {
            var placed = new Placed();
            var cache = new Dictionary<(int, int), double>();
            double H(int x, int y)
            {
                if (!cache.TryGetValue((x, y), out double h))
                    cache[(x, y)] = h = heightM(Seabed.PixelCentre(x, y));
                return h;
            }
            bool Land(int x, int y) => H(x, y) >= LandM && H(x, y) <= HighestM;
            bool Inland(int x, int y)
            {
                if (!Land(x, y))
                    return false;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (H(x + dx, y + dy) < InlandM)
                            return false;
                return true;
            }
            // The land pixels round a point within `nm` (inland ones, or any land), nearest first, those `keep` refuses left out.
            List<(int X, int Y, GeoPoint P)> Pixels(GeoPoint around, double nm, bool inland, Func<GeoPoint, bool> keep)
            {
                int cx = Seabed.PixelX(around.Lon), cy = Seabed.PixelY(around.Lat);
                int ry = (int)Math.Ceiling(nm / 60 / Seabed.PixelDeg) + 1, rx = (int)Math.Ceiling(ry / Math.Max(0.2, Math.Cos(around.Lat * Math.PI / 180)));
                var found = new List<(int, int, GeoPoint, double)>();
                for (int y = cy - ry; y <= cy + ry; y++)
                    for (int x = cx - rx; x <= cx + rx; x++)
                    {
                        GeoPoint p = Seabed.PixelCentre(x, y);
                        double d = GeoPoint.DistanceNm(around, p);
                        if (d <= nm && (inland ? Inland(x, y) : Land(x, y)) && (keep == null || keep(p)))
                            found.Add((x, y, p, d));
                    }
                return found.OrderBy(f => f.Item4).ThenBy(f => f.Item2).ThenBy(f => f.Item1).Select(f => (f.Item1, f.Item2, f.Item3)).ToList();
            }
            // `count` spots round a point, two a pixel: inland pixels within `nm`, further out while short (to MostNm), then any land.
            List<GeoPoint> Spots(GeoPoint around, double nm, int count, Func<GeoPoint, bool> keep)
            {
                var spots = new List<GeoPoint>();
                if (count <= 0)
                    return spots;
                double dLat = PairNm / 2 / 60;
                foreach (bool inland in new[] { true, false })
                    for (double r = nm; r <= MostNm + 1e-9 && spots.Count < count; r += 0.5)
                    {
                        spots.Clear();
                        foreach (var (_, _, p) in Pixels(around, r, inland, keep))
                        {
                            spots.Add(new GeoPoint(p.Lat + dLat, p.Lon));
                            if (spots.Count < count)
                                spots.Add(new GeoPoint(p.Lat - dLat, p.Lon));
                            if (spots.Count >= count)
                                break;
                        }
                        if (spots.Count >= count)
                            return spots;
                    }
                return spots;
            }
            bool Dry(GeoPoint a, GeoPoint b)
            {
                int steps = Math.Max(1, (int)(GeoPoint.DistanceNm(a, b) / DryStepNm));
                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    if (heightM(new GeoPoint(a.Lat + (b.Lat - a.Lat) * t, a.Lon + (b.Lon - a.Lon) * t)) < InlandM)
                        return false;
                }
                return true;
            }

            placed.Garrison.AddRange(Spots(port, GarrisonNm, garrison, null));
            double ring = placed.Garrison.Count == 0 ? GarrisonNm : placed.Garrison.Max(p => GeoPoint.DistanceNm(port, p));
            // The beach: a coast pixel (land with water within two pixels) in the ring, best on the landing's side, BeachIdealNm out, with a
            // dry drive to the port.
            double towards = GeoPoint.DistanceNm(port, from) < 0.1 ? 0 : GeoPoint.BearingDeg(port, from);
            GeoPoint dryEnd = dryToGarrison && placed.Garrison.Count > 0 && heightM(port) < InlandM ? placed.Garrison[0] : port;
            bool Beach(double fromNm, out GeoPoint found)
            {
                found = port;
                bool any = false;
                double best = double.MaxValue;
                foreach (var (x, y, p) in Pixels(port, BeachToNm, inland: false, keep: q => GeoPoint.DistanceNm(port, q) >= fromNm))
                {
                    bool coast = false;
                    for (int dy = -2; dy <= 2 && !coast; dy++)
                        for (int dx = -2; dx <= 2 && !coast; dx++)
                            coast = H(x + dx, y + dy) < 0;
                    if (!coast)
                        continue;
                    double off = Math.Abs(((GeoPoint.BearingDeg(port, p) - towards) % 360 + 540) % 360 - 180);
                    double score = off / 90 + Math.Abs(GeoPoint.DistanceNm(port, p) - BeachIdealNm) / BeachIdealNm + (Dry(p, dryEnd) ? 0 : 2);
                    if (score < best - 1e-9)
                    {
                        best = score;
                        found = p;
                        any = true;
                    }
                }
                return any;
            }
            placed.BeachFound = Beach(Math.Max(BeachFromNm, ring + ApartNm), out GeoPoint first);
            placed.Beach = placed.BeachFound ? first : default;
            GeoPoint beach = placed.BeachFound ? placed.Beach : port;
            double clear = ring + ApartNm;
            placed.Landing.AddRange(Spots(beach, LandingNm, landing, q => GeoPoint.DistanceNm(port, q) >= clear));
            // ((Audit M17) An atoll (Wake, Kwajalein, Midway: 8-15 land pixels, the garrison on nearly all of them) left most of the landing
            // aboard (2-6 of 22 ashore), and those ashore lost alone. Short of room: the beach anywhere beyond the garrison's ring (no
            // BeachFromNm floor, nor ApartNm), its spots there first, else on any land round it, the garrison's too; then still short, more
            // stacked east and west across each spot's pixel. Every vehicle ashore while the place has any land room at all.)
            if (placed.Landing.Count < landing)
            {
                bool moved = Beach(ring, out GeoPoint second);
                GeoPoint near = moved ? second : beach;
                List<GeoPoint> more = Spots(near, LandingNm, landing, q => GeoPoint.DistanceNm(port, q) >= ring);
                if (more.Count < landing)
                {
                    List<GeoPoint> any = Spots(near, LandingNm, landing, null);
                    if (any.Count > more.Count)
                        more = any;
                }
                // (A pixel the garrison holds has its two north and south of the centre, PairNm apart, where Spots
                // puts these too (any land; a ring-edge pixel of an odd garrison's last one even beyond the ring): there the landers stand on
                // the centre's line instead, PairNm/2 east and west, PairNm/2 from the defenders at least; the stacking below, off these,
                // never comes nearer them either.)
                // (No further east or west than 4/5 of the pixel's half-width (`reachDeg`), the pixel narrower than
                // PairNm far north.)
                const double reachDeg = 0.4 / 120;
                var held = new HashSet<(int, int)>();
                foreach (GeoPoint g in placed.Garrison)
                    held.Add((Seabed.PixelX(g.Lon), Seabed.PixelY(g.Lat)));
                for (int i = 0; i < more.Count; i++)
                {
                    int x = Seabed.PixelX(more[i].Lon), y = Seabed.PixelY(more[i].Lat);
                    if (!held.Contains((x, y)))
                        continue;
                    GeoPoint c = Seabed.PixelCentre(x, y);
                    double eastDeg = Math.Min(PairNm / 2 / 60 / Math.Max(0.2, Math.Cos(c.Lat * Math.PI / 180)), reachDeg);
                    more[i] = new GeoPoint(c.Lat, c.Lon + eastDeg * (more[i].Lat > c.Lat ? 1 : -1));
                }
                if (more.Count > placed.Landing.Count)
                {
                    if (moved)
                    {
                        placed.Beach = beach = near;
                        placed.BeachFound = true;
                    }
                    placed.Landing.Clear();
                    placed.Landing.AddRange(more);
                }
                // (Within the spot's pixel, the DEM read by pixel: east and west of it in steps of PairNm/4, no further than 4/5 of the pixel's
                // half-width from its centre (narrower the farther from the equator); never on a point already
                // taken (two spots' steps meet: no two vehicles spawned on one point) nor within PairNm/2 of a defender. Those still without
                // room stay aboard.)
                int spots = placed.Landing.Count;
                for (int k = 1; spots > 0 && placed.Landing.Count < landing && k * PairNm / 4 / 60 <= 2 * reachDeg; k++)
                    for (int j = 0; j < spots && placed.Landing.Count < landing; j++)
                    {
                        GeoPoint s = placed.Landing[j];
                        GeoPoint c = Seabed.PixelCentre(Seabed.PixelX(s.Lon), Seabed.PixelY(s.Lat));
                        for (int sign = 1; sign >= -1 && placed.Landing.Count < landing; sign -= 2)
                        {
                            var p = new GeoPoint(s.Lat, s.Lon + sign * k * PairNm / 4 / 60 / Math.Max(0.2, Math.Cos(s.Lat * Math.PI / 180)));
                            if (Math.Abs(p.Lon - c.Lon) > reachDeg)
                                continue;
                            bool taken = false;
                            for (int q = 0; q < placed.Landing.Count && !taken; q++)
                                taken = GeoPoint.DistanceNm(placed.Landing[q], p) < PairNm / 8;
                            for (int q = 0; q < placed.Garrison.Count && !taken; q++)
                                taken = GeoPoint.DistanceNm(placed.Garrison[q], p) < PairNm / 2 * 0.9;
                            if (!taken)
                                placed.Landing.Add(p);
                        }
                    }
            }
            // Each one's waypoint (at four ports none had one, and unordered they never closed): towards the port, as far
            // out from it as the unit is from the beach (spread over the garrison) where the drive there is dry all the way; else the
            // farthest dry point straight towards that, the port or any of the garrison's spots, whichever ends nearest the port; none only
            // when no straight drive gets it CloserNm nearer.
            var targets = new List<GeoPoint> { port };
            targets.AddRange(placed.Garrison.Where((_, i) => i % 3 == 0));
            foreach (GeoPoint at in placed.Landing)
            {
                var aim = new GeoPoint(port.Lat + (at.Lat - beach.Lat) * 0.5, port.Lon + (at.Lon - beach.Lon) * 0.5);
                if (heightM(aim) >= InlandM && Dry(at, aim))
                {
                    placed.Aims.Add(aim);
                    continue;
                }
                GeoPoint? best2 = null;
                double nearest = GeoPoint.DistanceNm(at, port) - CloserNm;
                // (And a fan of straight drives off the bearing to the port, 15° apart to 90° either side: a headland's way round.)
                double toPort = GeoPoint.BearingDeg(at, port), far = GeoPoint.DistanceNm(at, port);
                IEnumerable<GeoPoint> fan = Enumerable.Range(-6, 13).Where(k => k != 0).Select(k => GeoPoint.Offset(at, toPort + 15 * k, far));
                foreach (GeoPoint target in new[] { aim }.Concat(targets).Concat(fan))
                {
                    GeoPoint reach = Reach(at, target);
                    double d = GeoPoint.DistanceNm(reach, port);
                    if (d < nearest)
                    {
                        nearest = d;
                        best2 = reach;
                    }
                }
                placed.Aims.Add(best2);
            }
            return placed;

            // The farthest point of the straight drive from `a` towards `b` still dry all the way (`a` itself with none).
            GeoPoint Reach(GeoPoint a, GeoPoint b)
            {
                int steps = Math.Max(1, (int)(GeoPoint.DistanceNm(a, b) / DryStepNm));
                GeoPoint last = a;
                for (int i = 1; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    var p = new GeoPoint(a.Lat + (b.Lat - a.Lat) * t, a.Lon + (b.Lon - a.Lon) * t);
                    if (heightM(p) < InlandM)
                        break;
                    last = p;
                }
                return last;
            }
        }

        // A land unit in the ground exchange: its battle unit's tag, side (attacker or not), rating; whether it still stands.
        internal sealed class Fighter
        {
            public string Tag;
            public bool Attacker;
            public double Rating;
            public bool Standing = true;
        }

        // (See the class) The ground exchange: `fighters` both sides' land units still standing after the naval exchange, `attackSupport` and
        // `defenceSupport` each side's gunfire support (0 to SupportCap); seeded. The tags destroyed in it, and whether the attacker has
        // taken the ground (none of the defender's left, some of its own).
        public static (HashSet<string> Destroyed, bool Taken, int Rounds) Ground(IReadOnlyList<Fighter> fighters, double attackSupport, double defenceSupport, int seed)
        {
            var destroyed = new HashSet<string>(StringComparer.Ordinal);
            var rng = new Random(seed);
            int rounds = 0;
            for (; rounds < GroundRounds; rounds++)
            {
                List<Fighter> attackers = fighters.Where(f => f.Standing && f.Attacker).ToList(), defenders = fighters.Where(f => f.Standing && !f.Attacker).ToList();
                if (attackers.Count == 0 || defenders.Count == 0)
                    break;
                var hitAttackers = new HashSet<Fighter>();
                var hitDefenders = new HashSet<Fighter>();
                void Fire(List<Fighter> shooters, List<Fighter> targets, double times, HashSet<Fighter> hit)
                {
                    foreach (Fighter shooter in shooters)
                        if (rng.NextDouble() < Math.Min(MostKill, shooter.Rating * KillPerPoint * times))
                            hit.Add(targets[rng.Next(targets.Count)]);
                }
                Fire(attackers, defenders, 1 + attackSupport, hitDefenders);
                Fire(defenders, attackers, DugIn * (1 + defenceSupport), hitAttackers);
                foreach (Fighter f in hitAttackers.Concat(hitDefenders))
                {
                    f.Standing = false;
                    destroyed.Add(f.Tag);
                }
            }
            bool taken = fighters.Any(f => f.Standing && f.Attacker) && !fighters.Any(f => f.Standing && !f.Attacker);
            return (destroyed, taken, rounds);
        }

        // A side's gunfire support from its supporting ships' anti-surface ratings (their sum: Invasions.Support): Invasions' rule, capped.
        public static double Support(double asuw) => Math.Min(Invasions.SupportCap, Invasions.SupportPerAsuw * Math.Max(0, asuw));

        // A battalion's strength after the battle: `before` (0-1) times the share of its fielded vehicles' ratings still standing; 0 once
        // under BrokenShare.
        public static double StrengthAfter(double before, IEnumerable<(string Unit, bool Standing)> fielded)
        {
            var units = fielded.ToList();
            double full = units.Sum(u => PortAssaultTables.GroundRating(u.Unit)), left = units.Where(u => u.Standing).Sum(u => PortAssaultTables.GroundRating(u.Unit));
            double strength = full <= 0 ? 0 : before * left / full;
            return strength < BrokenShare ? 0 : strength;
        }

        // How many of a battalion's vehicles it fields at `strength` (0-1): its share of them, one at least.
        public static int Fielded(int vehicles, double strength) => Math.Max(1, Math.Min(vehicles, (int)Math.Round(vehicles * strength, MidpointRounding.AwayFromZero)));

        // (5 surviving battalions make one division, a full port landing one, a depot landing three; under 5,
        // a brigade) What the survivors' battalions make ashore, counted by battalion, not by strength: each `divisionBattalions` of them (in
        // their order) a division, the rest (fewer) a brigade; each formation at the mean strength of its battalions (%),
        // a brigade's weighed by its size too, its battalions out of `divisionBattalions` (a 1-battalion brigade at 100 % is 20 %, not a
        // 4-battalion one's 80 %). `strengths`: the surviving battalions' (0-1; those at 0, broken, left out). Empty with none.
        public static List<(bool Brigade, double Strength)> Formations(IReadOnlyList<double> strengths, int divisionBattalions)
        {
            var formations = new List<(bool, double)>();
            List<double> left = strengths.Where(s => s > 0).ToList();
            if (left.Count == 0 || divisionBattalions <= 0)
                return formations;
            for (int i = 0; i < left.Count; i += divisionBattalions)
            {
                List<double> these = left.Skip(i).Take(divisionBattalions).ToList();
                bool brigade = these.Count < divisionBattalions;
                formations.Add((brigade, Math.Min(100, 100 * these.Average() * (brigade ? (double)these.Count / divisionBattalions : 1))));
            }
            return formations;
        }
    }
}
