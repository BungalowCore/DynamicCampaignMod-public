using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (1.0.1 package 7: the game master's engagements are toned down the further away they are from
    // port, against sub spam in the Atlantic: significantly reduced without removing them, with a steep drop)
    // The far-sea rule: what the rhythm paces at a group of his falls with that group's distance from the side's nearest supplied naval base
    // (FarNm, measured from his group, once per group a plan in Measure): full within FarFullNm (Cast.OpenOceanNm, 600 nm), falling linearly to
    // FarLeast (a quarter) at FarLeastNm (1,200 nm) and beyond, never 0. It scales his group's counted strength (HisGroup.Counted, its region's
    // Ours), so the everyday share at it and in its region, their tops, the arrivals drawn for them and a peak's factor there; and the lean's
    // counter roll at it (Lean: the Counter odds times it). Surface and submarine alike. The defence of the side's own bases and the defence
    // against his landing (InterceptTask.AgainstLanding) never pass the gate, so never this rule. F7's game master readout shows it per region.
    internal sealed partial class Rhythm
    {
        public const double FarFullNm = Cast.OpenOceanNm, FarLeastNm = 1200, FarLeast = 0.25;

        // The far-sea factor at `nm` from the side's nearest supplied naval base.
        public static double FarFactor(double nm) =>
            nm <= FarFullNm ? 1 : nm >= FarLeastNm ? FarLeast : 1 - (1 - FarLeast) * (nm - FarFullNm) / (FarLeastNm - FarFullNm);

        // The side's naval bases that it holds and that are supplied (Cast.Starved), their places: once a plan. ((S3) None
        // supplied: the naval bases it holds, not a quarter everywhere.)
        private List<GeoPoint> FarHomes(string sideId) => FarHomes(_state, sideId);

        // ((S3) Made once a minute of the game per side (FarCache), not at each question.
        private static List<GeoPoint> FarHomes(CampaignState state, string sideId)
        {
            FarCache cache = FarCaches.GetOrCreateValue(state);
            if (cache.HomesAt != state.Now)
            {
                cache.HomesAt = state.Now;
                cache.Homes.Clear();
            }
            if (cache.Homes.TryGetValue(sideId ?? "", out List<GeoPoint> homes))
                return homes;
            List<BaseDefinition> held = state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == sideId).ToList();
            List<BaseDefinition> supplied = held.Where(b => !Cast.Starved(state, b)).ToList();
            return cache.Homes[sideId ?? ""] = (supplied.Count > 0 ? supplied : held).Select(b => state.Position(b)).ToList();
        }

        // ((S3) Each state's side bases of the minute and the day's rolls by place: never saved, made again as asked.)
        private sealed class FarCache
        {
            public DateTime HomesAt = DateTime.MinValue, RollsDay = DateTime.MinValue;
            public readonly Dictionary<string, List<GeoPoint>> Homes = new Dictionary<string, List<GeoPoint>>();
            public readonly Dictionary<string, bool> Rolls = new Dictionary<string, bool>();
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CampaignState, FarCache> FarCaches =
            new System.Runtime.CompilerServices.ConditionalWeakTable<CampaignState, FarCache>();

        // ((M2) The far-sea factor at a place (a lane's, a blockade's, his group's): its own lookup of the side's bases,
        // for the callers outside Measure (PatrolLanes, Paced's lane boxes, the surprise submarine). 1 with the tests' switch on.
        public static double FarAt(CampaignState state, string sideId, GeoPoint at) =>
            state == null || state.NoFarSea ? 1 : FarFactor(FarNm(at, FarHomes(state, sideId)));

        // ((S2) Whether his groups are counted in the region of `at` this plan (its Ours): there the rhythm's top
        // is already scaled by their far-sea factors (Measure), so lane work there takes no roll nor weight of its own (no double scaling).
        public static bool HisCountedAt(CampaignState state, SideAiState ai, GeoPoint at) =>
            ai != null && ai.Rhythm.Pace.TryGetValue(RegionKey(state, at), out RegionPace p) && p.Ours > 0;

        // Whether work far out at `at` goes today: always within FarFullNm; else on a seeded roll of the day under the far-sea factor (a quarter
        // of the days at FarLeastNm and beyond, never none), the same for the whole day at that place (`what`: the kind of work). ((S3) Kept for
        // the day by place; the seed's text in the invariant culture.)
        public static bool FarRoll(CampaignState state, string sideId, GeoPoint at, string what) => FarRollOn(state, sideId, at, what, state.Now);

        // ((1.0.1, game master takeover, package 2, S1) The same roll as FarRoll would make on `day` (its seed by that day; the far-sea
        // factor as now): a lane raider's week takes its one roll so, on the week's first day (Commander.LaneRaids).
        public static bool FarRollOn(CampaignState state, string sideId, GeoPoint at, string what, DateTime day)
        {
            double far = FarAt(state, sideId, at);
            if (far >= 1)
                return true;
            FarCache cache = FarCaches.GetOrCreateValue(state);
            if (cache.RollsDay != state.Now.Date)
            {
                cache.RollsDay = state.Now.Date;
                cache.Rolls.Clear();
            }
            string key = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}:{1}:{2:0}:{3:0}:{4:yyyyMMdd}", sideId, what, Math.Round(at.Lat), Math.Round(at.Lon), day);
            if (cache.Rolls.TryGetValue(key, out bool goes))
                return goes;
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:far:{key.Substring(key.IndexOf(':') + 1)}"));
            return cache.Rolls[key] = rng.NextDouble() < far;
        }

        // How far `at` lies from the nearest of `homes` (none: as far as can be, the least factor).
        private static double FarNm(GeoPoint at, List<GeoPoint> homes)
        {
            double nearest = double.MaxValue;
            foreach (GeoPoint home in homes)
                nearest = Math.Min(nearest, GeoPoint.DistanceNm(home, at));
            return nearest;
        }

        // A group's factor as measured (an older save's pace, 0: 1).
        public static double FarOf(HisGroup group) => group == null || group.Far <= 0 ? 1 : group.Far;
    }
}
