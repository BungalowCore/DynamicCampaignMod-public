using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G8; the measure is Cold Waters) A SEAL insertion: a boat runs in to a ring about 5 nm off an
    // enemy coast and stays in it for 5 game minutes while the team goes, then gets out. What it takes, all of it pure:
    // - the ring (RingNear): 4-6 nm off land, in at least 40 m of game water at its centre and 30 m under all of it (the raw figures below: the game doubles
    //   a sea bed shallower than 48 m), within 25 nm of the base so that the base's defences are in the battle (Invasions.BattleDefencesNm). The closest such
    //   spot to the base. The game's sea bed has no shallow band at the coast (the probe's search), so nearly every coastal base has one.
    // - the way out (SeawardOf): a ring 8 nm off to seaward, over water all the way there.
    // - who opposes her (Fill): one or two local patrol craft of that navy and year on lines across the way in, and one helicopter that comes once she is
    //   detected, none of them campaign units; what is really nearby comes in as in any battle (Battles.Plan).
    // - the hold (SealHold). Detection is real only (no scripted reveal), and any detection before the team goes blows it: MissionWriter's triggers.
    internal static class SealInsertions
    {
        public const double RingNm = 1, WayOutNm = 3, WayOutSeawardNm = 8, LeastOffLandNm = 4, MostOffLandNm = 6, MostFromBaseNm = 25;
        // Raw sea bed metres (Seabed.DepthM): 20 plays 40 m, 15 plays 30 m.
        public const double RingCentreDepthM = 20, RingWholeDepthM = 15;
        public const int HoldMinutes = 5, HoldSeconds = HoldMinutes * 60;
        // ((Rework G8, the design's view 4) The rings' names on the battle's map (MissionWriter.Insertion), also what the contact briefing tells the player to look for.)
        public const string RingLabel = "TEAM GOES HERE", WayOutLabel = "WAY OUT";
        // A patrol line either side of its centre at most and at least, seaward of the ring; water a surface craft sails (raw metres).
        private const double PatrolHalfNm = 5, PatrolLeastHalfNm = 1, FirstLineNm = 2, SecondLineNm = 5, SailableDepthM = 6;

        public sealed class Spot
        {
            public GeoPoint Ring, Beach;
            public double ToBaseNm, ToLandNm;
        }

        // The ring off the place at `at`: the closest to it that qualifies (see the class). Null: none (an inland airfield, a narrow gulf).
        public static Spot RingNear(Seabed bed, GeoPoint at)
        {
            int cx = Seabed.PixelX(at.Lon), cy = Seabed.PixelY(at.Lat);
            double cos = Math.Max(0.05, Math.Cos(at.Lat * Math.PI / 180));
            // Half-mile pixels: 25 nm to the base, then 8.5 nm round it for the land.
            const int Reach = 50, Margin = 18;
            int ry = Reach + Margin, rx = (int)Math.Ceiling(ry / cos), reachX = (int)Math.Ceiling(Reach / cos), ringX = (int)Math.Ceiling(2 / cos), landX = (int)Math.Ceiling((Margin - 1) / cos);
            var raw = new double[2 * rx + 1, 2 * ry + 1];
            for (int y = -ry; y <= ry; y++)
                for (int x = -rx; x <= rx; x++)
                    raw[x + rx, y + ry] = bed.DepthM(Seabed.PixelCentre(cx + x, cy + y));
            Spot best = null;
            for (int y = -Reach; y <= Reach; y++)
                for (int x = -reachX; x <= reachX; x++)
                {
                    if (raw[x + rx, y + ry] < RingCentreDepthM)
                        continue;
                    double toBase = Nm(x, y, cos);
                    if (toBase > MostFromBaseNm || best != null && toBase >= best.ToBaseNm)
                        continue;
                    bool whole = true;
                    for (int j = -2; j <= 2 && whole; j++)
                        for (int i = -ringX; i <= ringX; i++)
                            if (Nm(i, j, cos) <= RingNm && raw[x + i + rx, y + j + ry] < RingWholeDepthM)
                            {
                                whole = false;
                                break;
                            }
                    if (!whole)
                        continue;
                    double land = double.MaxValue;
                    int landAtX = 0, landAtY = 0;
                    for (int j = -(Margin - 1); j <= Margin - 1; j++)
                        for (int i = -landX; i <= landX; i++)
                        {
                            if (raw[x + i + rx, y + j + ry] > 0)
                                continue;
                            double nm = Nm(i, j, cos);
                            if (nm < land)
                            {
                                land = nm;
                                landAtX = x + i;
                                landAtY = y + j;
                            }
                        }
                    if (land < LeastOffLandNm || land > MostOffLandNm)
                        continue;
                    best = new Spot { Ring = Seabed.PixelCentre(cx + x, cy + y), Beach = Seabed.PixelCentre(cx + landAtX, cy + landAtY), ToBaseNm = toBase, ToLandNm = land };
                }
            return best;
        }

        private static double Nm(int x, int y, double cos) => Math.Sqrt(y * 0.5 * (y * 0.5) + x * 0.5 * cos * (x * 0.5 * cos));

        // The way out: WayOutSeawardNm from the ring, over water all the way, where it lies farthest from any land (the open sea, not the head of the bay; not by depth:
        // the sea bed has deep pixels in river mouths); of equal distances, the most straight away from the beach.
        public static GeoPoint SeawardOf(Seabed bed, GeoPoint ring, GeoPoint beach)
        {
            double away = GeoPoint.BearingDeg(beach, ring);
            GeoPoint[] ways = new double[] { 0, 30, -30, 60, -60, 90, -90, 120, -120, 150, -150, 180 }
                .Select(turn => GeoPoint.Offset(ring, away + turn, WayOutSeawardNm)).Where(p => Sailable(bed, ring, p)).ToArray();
            return ways.Length == 0 ? GeoPoint.Offset(ring, away, WayOutSeawardNm) : ways.OrderByDescending(p => OffLandNm(bed, p)).First();
        }

        // How far `p` is from land, looked at every half mile out to 8 nm.
        private static double OffLandNm(Seabed bed, GeoPoint p)
        {
            for (double r = 0.5; r <= 8; r += 0.5)
                for (int bearing = 0; bearing < 360; bearing += 30)
                    if (bed.DepthM(GeoPoint.Offset(p, bearing, r)) <= 0)
                        return r;
            return 8.5;
        }

        // Water all the way from `a` to `b`, every half mile.
        private static bool Sailable(Seabed bed, GeoPoint a, GeoPoint b)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(GeoPoint.DistanceNm(a, b) * 2));
            for (int i = 0; i <= steps; i++)
                if (bed.DepthM(new GeoPoint(a.Lat + (b.Lat - a.Lat) * i / steps, a.Lon + (b.Lon - a.Lon) * i / steps)) < SailableDepthM)
                    return false;
            return true;
        }

        // The insertion off `target` for `group`, its ring and way out placed; null where the coast has no ring. (Fill puts in the rest as the battle is planned.)
        public static Insertion Make(CampaignState state, Seabed bed, BaseDefinition target, TaskForce group, int orderId)
        {
            Spot spot = RingNear(bed, state.Position(target));
            return spot == null ? null : new Insertion
            {
                OrderId = orderId, TaskForceId = group.Id, BaseId = target.id, Ring = spot.Ring, Beach = spot.Beach, WayOut = SeawardOf(bed, spot.Ring, spot.Beach),
            };
        }

        // (Battles.Plan, every time it plans the battle: the same each time) What is written into the mission for it.
        public static void Fill(BattlePlan plan, CampaignState state, Seabed bed)
        {
            Insertion job = plan.Engagement.Insertion;
            if (job == null)
                return;
            job.Boats.Clear();
            job.Patrols.Clear();
            job.Helicopter = null;
            List<BattleUnit> boats = plan.Units.Where(u => u.Kind == BattleUnitKind.Submarine && u.TaskForce?.Id == job.TaskForceId).ToList();
            job.Boats.AddRange(boats.Select(u => u.Tag));
            (job.Team, job.RaftVariant, job.RaftLoadout) = TeamOf(boats.FirstOrDefault()?.Nation);
            BaseDefinition target = state.Base(job.BaseId);
            string nation = target == null ? null : state.NationOf(state.OwnerOf(target.id), target.nation);
            int year = plan.Engagement.At.Year;
            IReadOnlyList<string> craft = PatrolCraft(nation, year);
            double seaward = GeoPoint.BearingDeg(job.Ring, job.WayOut);
            int count = 1 + Math.Abs(plan.Engagement.Id % 2);
            for (int i = 0; i < count && bed != null; i++)
            {
                GeoPoint centre = GeoPoint.Offset(job.Ring, seaward, i == 0 ? FirstLineNm : SecondLineNm);
                for (double half = PatrolHalfNm; half >= PatrolLeastHalfNm; half -= 1)
                {
                    GeoPoint start = GeoPoint.Offset(centre, seaward - 90, half), end = GeoPoint.Offset(centre, seaward + 90, half);
                    if (!Sailable(bed, start, end))
                        continue;
                    job.Patrols.Add(new InsertionCraft { UnitIni = craft[i % craft.Count], Start = start, End = end });
                    break;
                }
            }
            if (target != null && HelicopterOf(nation, year) is (string unit, string loadout))
                job.Helicopter = new InsertionCraft { UnitIni = unit, Loadout = loadout, Start = state.Position(target), End = job.Ring };
        }

        // What a boat of `nation` calls its team, and the game's raft for it (all_assault_raft_variants.ini; its crew by Cargo_Commandos*).
        public static (string Team, string Variant, string Loadout) TeamOf(string nation)
        {
            switch (nation)
            {
                case "Soviet":
                    return ("Spetsnaz team", "Variant2", "Commandos_Soviet");
                case "China":
                    return ("reconnaissance team", "Variant2", "Commandos_Soviet");
                case "UK":
                    return ("SBS team", "Variant3", "Commandos_UK");
                case "US":
                    return ("SEAL team", "Variant1", "Commandos");
                default:
                    return ("special forces team", "Variant1", "Commandos");
            }
        }

        // ((Rework G8, the design's view 4) The team of the boat that carries it, by her group's nation ("SEAL team", "Spetsnaz team": TeamOf, as Fill reads it at the
        // battle), else the order's word, as the contact screen names it before the battle is planned.)
        public static string TeamWord(CampaignState state, Insertion job)
        {
            string nation = job == null ? null : state.TaskForces.FirstOrDefault(t => t.Id == job.TaskForceId)?.Nation;
            return !string.IsNullOrEmpty(nation) ? TeamOf(nation).Team : job?.Team ?? TeamOf(null).Team;
        }

        // What the run in is called by its team's word: "SEAL insertion", "Spetsnaz insertion", "special forces insertion".
        public static string InsertionName(string team)
        {
            string word = string.IsNullOrEmpty(team) ? TeamOf(null).Team : team;
            return (word.EndsWith(" team", StringComparison.Ordinal) ? word.Substring(0, word.Length - 5) : word) + " insertion";
        }

        private static bool WarsawPactBuilt(string nation) => nation == "Soviet" || nation == "Poland" || nation == "DDR" || nation == "Bulgaria" || nation == "Egypt" || nation == "Syria";

        // The small craft a coast of `nation` patrols with in `year`, the first first. (No Japanese, Australian or other allied patrol craft in the game: the
        // American gunboat so many allies were given.)
        public static IReadOnlyList<string> PatrolCraft(string nation, int year)
        {
            if (WarsawPactBuilt(nation))
                return year >= 1975 ? new[] { "wp_pt_stenka", "wp_mpk_grisha3" } : new[] { "wp_pt_stenka", "wp_pb_zhuk" };
            if (nation == "China")
                return new[] { "plan_pt_shanghai2", "plan_pt_shanghai2b" };
            return new[] { "usn_pb_pgm-39" };
        }

        // The helicopter that comes for her, its anti-submarine loadout (the game's AvailableLoadouts).
        public static (string Unit, string Loadout)? HelicopterOf(string nation, int year)
        {
            if (WarsawPactBuilt(nation))
                return year >= 1982 ? ("wp_ka-27", "ASW") : ("wp_ka-25", "ASWKiller");
            if (nation == "China")
                return ("pla_z-8", "ASWKiller");
            if (nation == "Japan")
                return ("jmsdf_hss-2", "ASW");
            return ("usn_sh-3h", "ASW");
        }
    }

    // ((Rework G8) The hold, pure: 5 game minutes in the ring, at any speed. Leave and the clock stops, come back and it runs on.) Looked at each half second of
    // the battle (Game/Battle/BattleSession.Seal), the mission's own time counted, so time compression counts too.
    internal sealed class SealHold
    {
        public double HeldSeconds;
        public bool OnStation, InRing, Away, Blown;
        private double _lastAt = -1;
        private int _minutesTold;

        public string Left()
        {
            int left = Math.Max(0, (int)Math.Ceiling(SealInsertions.HoldSeconds - HeldSeconds));
            return $"{left / 60}:{left % 60:00}";
        }

        // At the mission's `at` seconds, a boat in the ring or not, the enemy having found one or not. TeamGoes: the team goes now; Lines: what to tell the player.
        public (bool TeamGoes, List<string> Lines) Look(double at, bool inRing, bool blown)
        {
            var lines = new List<string>();
            double since = _lastAt < 0 ? 0 : Math.Max(0, at - _lastAt);
            _lastAt = at;
            if (Away || Blown)
                return (false, lines);
            if (blown)
            {
                Blown = true;
                return (false, lines);
            }
            if (inRing != InRing)
            {
                InRing = inRing;
                if (OnStation)
                    lines.Add(inRing ? $"Back in the ring: the team's clock runs on, {Left()} to go." : $"The boat has left the ring: the team's clock has stopped with {Left()} to go.");
                else
                    OnStation = inRing;
            }
            if (!inRing)
                return (false, lines);
            HeldSeconds += since;
            if (HeldSeconds >= SealInsertions.HoldSeconds)
            {
                Away = true;
                return (true, lines);
            }
            int minutes = (int)(HeldSeconds / 60);
            if (minutes > _minutesTold)
            {
                _minutesTold = minutes;
                int left = SealInsertions.HoldMinutes - minutes;
                lines.Add($"The team is getting ready: {left} minute{(left == 1 ? "" : "s")} to go.");
            }
            return (false, lines);
        }
    }

    // ((1.0.1 seal: the raft could stall for ever short of its waypoint, which is the land nearest the ring, a pixel's
    // centre inland, and the way out stayed shut) The raft's way in, pure, from what the battle reads at each look (Game/Battle/BattleSession.Seal):
    // ashore within BeachNm of the beach; run up on the coast once it has stalled (no nearer by ProgressNm for StallMinutes) within CoastNm of
    // it; or, whatever holds it, once it has been on its way MostMinutes and stalled too (one still closing, slowly in
    // heavy seas, is never called ashore at sea). The mission's own time, so time compression counts too.
    internal sealed class RaftWatch
    {
        public const double BeachNm = 0.5, CoastNm = 1.5, ProgressNm = 0.05;
        public const int StallMinutes = 3, MostMinutes = 90;
        private double _since = -1, _best = double.MaxValue, _bestAt;

        // At the mission's `at` seconds, the raft `nmToBeach` from the beach: whether the team counts as ashore.
        public bool Ashore(double at, double nmToBeach)
        {
            if (_since < 0)
                _since = _bestAt = at;
            if (nmToBeach <= BeachNm)
                return true;
            if (nmToBeach < _best - ProgressNm)
            {
                _best = nmToBeach;
                _bestAt = at;
            }
            return at - _bestAt >= StallMinutes * 60 && (nmToBeach <= CoastNm || at - _since >= MostMinutes * 60);
        }
    }
}
